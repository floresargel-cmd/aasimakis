using System;
using System.Data.SqlClient;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ApexStackPlan.Wpf.Tests;

namespace ApexStackPlan.Wpf
{
    public partial class App : System.Windows.Application
    {
        protected override async void OnStartup(StartupEventArgs e)
        {
            ApplicationLog.Configure(ProductionConnectionSettings.FindSettingsFile());
            ApplicationLog.Info("Application starting; version " + typeof(App).Assembly.GetName().Version + ".");
            DispatcherUnhandledException += (sender, args) => ApplicationLog.Error("Unhandled UI exception.", args.Exception);
            AppDomain.CurrentDomain.UnhandledException += (sender, args) => ApplicationLog.Error("Unhandled application exception; terminating=" + args.IsTerminating + ".", args.ExceptionObject as Exception);
            System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (sender, args) => ApplicationLog.Error("Unobserved background task exception.", args.Exception);
            base.OnStartup(e);
            if (e.Args.Length == 2 && e.Args[0] == "--verify-alerts")
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                try
                {
                    await OperatorAlertChecks.VerifyAsync(e.Args[1]);
                    Shutdown(0);
                }
                catch (Exception error) { File.WriteAllText(e.Args[1], "FAIL: " + error); Shutdown(1); }
                return;
            }
            if (e.Args.Length == 3 && e.Args[0] == "--verify-auto-login")
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                try
                {
                    var settings = ProductionConnectionSettings.Load(e.Args[1]);
                    var user = settings.AutoLoginEnabled ? await OperatorSession.LoginAutomaticallyAsync(settings.ConnectionString, settings.StartupLoginName, CancellationToken.None) : null;
                    File.WriteAllText(e.Args[2], "PASS: startup account lookup; " + (user == null ? "automatic login disabled" : "user " + user.Name + "; roles " + user.Roles)
                        + ". Read-only account lookup; no background processing, production saves or equipment commands started.");
                    Shutdown(0);
                }
                catch (Exception error) { File.WriteAllText(e.Args[2], "FAIL: " + error.GetType().Name); Shutdown(1); }
                return;
            }
            if (e.Args.Length == 3 && e.Args[0] == "--verify-settings")
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                try
                {
                    var settings = ProductionConnectionSettings.Load(e.Args[1]);
                    var store = new PlanningSettingsStore(settings.ConnectionString, null, settings.QueueLimit, settings.ArcAngleForLine);
                    var snapshot = await store.LoadAsync(CancellationToken.None);
                    var effective = PlanningSettingsStore.Effective(snapshot, settings.QueueLimit, settings.ArcAngleForLine);
                    bool limitColumn;
                    using (var connection = new SqlConnection(settings.ConnectionString))
                    {
                        await connection.OpenAsync();
                        using (var command = new SqlCommand("SELECT CASE WHEN COL_LENGTH('dbo.users','maxNoOfProfilesToLoad') IS NULL THEN 0 ELSE 1 END", connection))
                        {
                            limitColumn = Convert.ToInt32(await command.ExecuteScalarAsync()) == 1;
                        }
                    }
                    var window = new PlanningSettingsWindow(store, false, settings.QueueLimit, settings.ArcAngleForLine);
                    await window.LoadAsync();
                    RenderContent((FrameworkElement)window.Content, 610, 580, e.Args[2] + ".png");
                    window.Close();
                    File.WriteAllText(e.Args[2], "PASS: read-only planning settings; support " + effective.MinimumSupport + "; arc angle " + effective.ArcAngle + "; unsigned profile limit " + effective.ProfileLimit + "; account preference column " + limitColumn + ". " + effective.Notice + " No production writes executed.");
                    Shutdown(0);
                }
                catch (Exception error) { File.WriteAllText(e.Args[2], "FAIL: " + error.GetType().Name + (error is SqlException ? " SQL error " + ((SqlException)error).Number : error is InvalidDataException ? " " + error.Message : "")); Shutdown(1); }
                return;
            }
            if (e.Args.Length == 4 && e.Args[0] == "--verify-ovens")
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                try
                {
                    var settings = ProductionConnectionSettings.Load(e.Args[1]);
                    int press = int.Parse(e.Args[2]);
                    var data = await new OvenPlanningRepository(settings, press).LoadAsync(CancellationToken.None);
                    var window = new OvenPlanningWindow(press, token => System.Threading.Tasks.Task.FromResult(data), () => false, (a, b) => System.Threading.Tasks.Task.CompletedTask);
                    await window.RefreshAsync();
                    RenderContent((FrameworkElement)window.Content, 1320, 820, e.Args[3] + ".png");
                    window.Close();
                    File.WriteAllText(e.Args[3], "PASS: read-only oven planning. Press " + press + "; positions " + string.Join(",", data.Inventory.Positions) + "; occupancy known " + data.Inventory.Known
                        + "; observed baskets " + data.Inventory.Baskets.Count + "; planned " + data.Plan.PlannedCount + "; batches " + data.Plan.Batches.Count + "; unassigned baskets " + data.Plan.Unassigned.Count + ". " + data.Plan.Notice + " No production writes executed.");
                    Shutdown(0);
                }
                catch (Exception error) { File.WriteAllText(e.Args[3], "FAIL: " + error.GetType().Name + (error is SqlException ? " SQL error " + ((SqlException)error).Number : error is InvalidDataException ? " " + error.Message : "")); Shutdown(1); }
                return;
            }
            if (e.Args.Length == 2 && e.Args[0] == "--verify-plc")
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                try
                {
                    await StackerPlcChecks.VerifyAsync();
                    File.WriteAllText(e.Args[1], "PASS: destination-hold automatic continuation, fresh-plan capture and Stop cancellation; loopback PLC simulator; INT/DINT, direct/routed CIP, fragmented packets, legacy spacer/comb mapping, read-only connect, both command banks, independent XOUT feedback, stale-data rejection, lost/rejected acknowledgements, partial writes, readback mismatch, sender-context validation, automatic changed-plan publishing, empty-bank clearing, heartbeat during slow loads, source expiry, revoked permissions, cancellation/restart and no replay after uncertain automatic writes. No production equipment accessed.");
                    Shutdown(0);
                }
                catch (Exception error) { File.WriteAllText(e.Args[1], "FAIL: " + error); Shutdown(1); }
                return;
            }
            if (e.Args.Length == 4 && e.Args[0] == "--verify-basket-read")
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                try
                {
                    var settings = ProductionConnectionSettings.Load(e.Args[1]);
                    int press = int.Parse(e.Args[2]);
                    var repository = new LiveProductionRepository(settings);
                    var data = await repository.LoadAsync(press, CancellationToken.None);
                    var store = new BasketOperationsStore(settings.ConnectionString, settings.TemperConnectionString, null);
                    var inventory = await store.LoadInventoryAsync();
                    var selected = inventory.Find(row => row.PositionNumber == (press == 1 ? 900 : 910)) ?? inventory.Find(row => row.PositionId > 0 && row.Locked == 1);
                    if (selected == null || data.Future.Plan.Baskets.Count == 0)
                    {
                        throw new InvalidDataException("No positioned basket or current plan is available for verification.");
                    }

                    var state = await store.LoadAsync(selected, press, data.Future.Plan.Baskets[0], data.Orders);
                    File.WriteAllText(e.Args[3], "PASS: read-only basket operations. Press " + press + "; inventory " + inventory.Count + "; " + selected.Display
                        + "; saved layout signature length " + state.OriginalSpacerSignature.Length + "; production rows " + state.Quantities.Count + "; unresolved " + state.UnresolvedOrders + "; pending feed " + state.PendingFeedAvailable + ". No writes executed.");
                    Shutdown(0);
                }
                catch (Exception error) { File.WriteAllText(e.Args[3], "FAIL: " + error.GetType().Name + (error is SqlException ? " SQL error " + ((SqlException)error).Number : " " + error.Message)); Shutdown(1); }
                return;
            }
            if (e.Args.Length == 3 && e.Args[0] == "--verify-basket-schema")
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                try
                {
                    var settings = ProductionConnectionSettings.Load(e.Args[1]);
                    using (var report = new StreamWriter(e.Args[2]))
                    {
                        foreach (var source in new[] { settings.ConnectionString, settings.TemperConnectionString })
                        {
                            using (var connection = new SqlConnection(source))
                            {
                                await connection.OpenAsync();
                                report.WriteLine("Database: " + connection.Database);
                                using (var command = new SqlCommand("SELECT o.name,c.name,TYPE_NAME(c.user_type_id) FROM sys.objects o JOIN sys.columns c ON c.object_id=o.object_id WHERE o.name IN ('positions','basketSpacers','PEBaskets','baskets') ORDER BY o.name,c.column_id", connection))
                                using (var reader = await command.ExecuteReaderAsync())
                                {
                                    while (await reader.ReadAsync())
                                    {
                                        report.WriteLine(reader.GetString(0) + "." + reader.GetString(1) + " " + reader.GetString(2));
                                    }
                                }

                                if (connection.Database == new SqlConnectionStringBuilder(settings.TemperConnectionString).InitialCatalog)
                                {
                                    using (var command = new SqlCommand("SELECT pid,posNumber,posIndex,basketTableId,description FROM dbo.positions WHERE pid IN(101,201) OR description LIKE '%stack%' OR description LIKE '%press%'", connection))
                                    using (var reader = await command.ExecuteReaderAsync())
                                    {
                                        while (await reader.ReadAsync())
                                        {
                                            report.WriteLine("Position " + reader.GetValue(0) + " / " + reader.GetValue(1) + ":" + reader.GetValue(2) + " basket " + reader.GetValue(3) + " " + Convert.ToString(reader.GetValue(4)).Trim());
                                        }
                                    }
                                }
                            }
                        }
                    }

                    Shutdown(0);
                }
                catch (Exception error) { File.WriteAllText(e.Args[2], "FAIL: " + error.GetType().Name + (error is SqlException ? " SQL error " + ((SqlException)error).Number : "")); Shutdown(1); }
                return;
            }
            if (e.Args.Length == 2 && e.Args[0] == "--verify-db-saves")
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                try
                {
                    await DatabaseSaveChecks.VerifyDatabaseAsync();
                    File.WriteAllText(e.Args[1], "PASS: current stacking-plan destination checks on both presses, stale basket-78 reconciliation with unchanged crane inventory, multi-basket assignments, unknown-route handling, state schema upgrade, preview/stale rejection, durable current-plan holds and on-press blocking; release into a fresh assigned/unassigned plan without Ready or quantity changes; actual SQL deadlock/lock-timeout retries, exactly-once transaction effects, rollback/cancellation, shared unit-of-work repositories, legacy ERP/history synchronization, billet yield, new-die defaults, temper validation, sync rollback/press isolation, Ready density precision, inline edit parity, atomic production/profile/flag saves, Double/length spacer recalculation, manual spacer override preservation, profile/order saves, automatic spacer persistence, missing rows, retry, field-level conflict checks, transaction rollback, identity/status checks, login/role validation, status and quantity changes, virtual jobs, queue ordering, press isolation, cancellation, physical basket identity, layer/comb saves, ready quantities, per-load duplicate prevention, equipment-state conflicts, weight limits, atomic basket rollback, periodic initial-job activation, pending-request normalization, processor ownership, press isolation, rollback/cancellation, retained notification refreshes, oven inventory identity mapping, transactional oven queue reordering, shared planning settings, per-account profile limits, field-level settings conflicts, missing rows, notifications, settings rollback and production deletion with stale-row/session checks, press/history isolation, retry and trigger/notification rollback.");
                    Shutdown(0);
                }
                catch (Exception error) { File.WriteAllText(e.Args[1], "FAIL: " + error.GetType().Name + (error is SqlException ? " SQL error " + ((SqlException)error).Number : " " + error.Message)); Shutdown(1); }
                return;
            }
            if (e.Args.Length == 4 && e.Args[0] == "--verify-live")
            {
                try
                {
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    var settings = ProductionConnectionSettings.Load(e.Args[1]);
                    var repository = new LiveProductionRepository(settings);
                    var result = await repository.LoadAsync(int.Parse(e.Args[2]), CancellationToken.None);
                    double loadSeconds = watch.Elapsed.TotalSeconds;
                    string initialTimings = result.LoadTimings;
                    var refreshWatch = System.Diagnostics.Stopwatch.StartNew();
                    result = await repository.LoadAsync(int.Parse(e.Args[2]), CancellationToken.None);
                    double refreshSeconds = refreshWatch.Elapsed.TotalSeconds;
                    if (result.Future == null)
                    {
                        throw new InvalidDataException("Future schedule was not produced.");
                    }

                    int unplanned = 0;
                    foreach (var order in result.Orders)
                    {
                        unplanned += order.FutureUnplanned;
                    }

                    if (unplanned != result.Future.UnplannedPieces)
                    {
                        throw new InvalidDataException("Unscheduled quantities do not balance.");
                    }

                    foreach (var basket in result.Future.Plan.Baskets)
                    {
                        if (!basket.WeightAvailable || basket.WeightKg > basket.WeightLimitKg + 1e-7 || basket.WeightKg < 0 || double.IsNaN(basket.WeightKg))
                        {
                            throw new InvalidDataException("A planned basket violates its weight limit.");
                        }
                    }

                    using (var contacts = new StreamWriter(e.Args[3] + ".contacts.txt"))
                    {
                        foreach (var drawing in repository.LastDrawings)
                        {
                            if (drawing.Value.Outline != null)
                            {
                                LegacyLayoutEngine.WriteReference(contacts, drawing.Key, drawing.Value);
                            }
                        }
                    }

                    var window = new MainWindow();
                    window.AttachPreviewRepository(repository);
                    window.PressSelector.SelectedIndex = int.Parse(e.Args[2]) - 1;
                    window.SetPlan(new PlanSnapshot { Baskets = new System.Collections.Generic.List<BasketSnapshot>() }, "Connecting");
                    window.DisplayLiveResult(result, settings.EnvironmentLabel + " · Press " + e.Args[2], settings.RefreshSeconds);
                    RenderPreview(window, e.Args[3] + ".png");
                    if (result.Orders.Count > 0 && result.Orders[0].DetailsDraft != null)
                    {
                        var draft = result.Orders[0].DetailsDraft;
                        draft.IsExpanded = true;
                        RenderPreview(window, e.Args[3] + ".details.png");
                        var detailFrame = new System.Windows.Controls.Border { Background = Brushes.White, Padding = new Thickness(12), Child = new ProductionDetailsPanel { DataContext = draft } };
                        RenderContent(detailFrame, 320, 1050, e.Args[3] + ".details-panel.png");
                        draft.IsExpanded = false;
                    }
                    window.SelectLiveView(false);
                    RenderPreview(window, e.Args[3] + ".recorded.png");
                    window.SelectLiveView(true);
                    bool checkedEditing = false;
                    if (result.Orders.Count > 0)
                    {
                        window.ProductionQueue.SelectedIndex = 0;
                        var order = result.Orders[0];
                        var editor = window.CreateProfileEditor(order);
                        double original;
                        double.TryParse(editor.RotationInput.Text, out original);
                        editor.RotationInput.Text = (original <= 165 ? original + 15 : original - 15).ToString(System.Globalization.CultureInfo.CurrentCulture);
                        if (!editor.TryReadSettings())
                        {
                            throw new InvalidDataException("The live preview editor rejected valid input.");
                        }

                        RenderEditorPreview(editor, e.Args[3] + ".editor.png");
                        if (!await window.ApplyPreviewAsync(new PreviewEdits().With(order, editor.Profile, editor.Flags)))
                        {
                            throw new InvalidDataException("The live preview edit could not be applied.");
                        }

                        RenderPreview(window, e.Args[3] + ".edited.png");
                        if (!await window.ApplyPreviewAsync(new PreviewEdits()))
                        {
                            throw new InvalidDataException("The live preview reset failed.");
                        }

                        editor.Close();
                        checkedEditing = true;
                    }
                    File.WriteAllText(e.Args[3], string.Format("PASS: live read-only query. Press {0}; scheduled orders {1}; recorded baskets {2}; refreshed {3:yyyy-MM-dd HH:mm:ss}. {4}. Initial load/layout {5:F2}s; cached refresh {6:F2}s; total including rendering {7:F2}s.", e.Args[2], result.Orders.Count, result.RecordedBaskets.Baskets.Count, result.RefreshedAt, result.DrawingSummary, loadSeconds, refreshSeconds, watch.Elapsed.TotalSeconds));
                    File.AppendAllText(e.Args[3], "\nInitial: " + initialTimings + "\nCached: " + result.LoadTimings);
                    int combLayers = 0;
                    foreach (var basket in result.RecordedBaskets.Baskets)
                    {
                        if (basket.LayoutLayers != null)
                        {
                            combLayers += basket.LayoutLayers.FindAll(layer => layer.Comb > 0 && layer.Notice == null).Count;
                        }
                    }

                    File.AppendAllText(e.Args[3], "\nCalculated comb-supported layers: " + combLayers);
                    if (result.Future != null)
                    {
                        File.AppendAllText(e.Args[3], "\nPlanned baskets: " + result.Future.Plan.Baskets.Count + "; unscheduled pieces: " + result.Future.UnplannedPieces + ". " + result.Future.Notice);
                    }

                    File.AppendAllText(e.Args[3], "\nLocal preview edit/reset: " + (checkedEditing ? "PASS" : "no queued order to edit"));
                    Shutdown(0);
                }
                catch (Exception error)
                {
                    var sql = error as SqlException;
                    File.WriteAllText(e.Args[3], "FAIL: " + error.GetType().Name + (sql == null ? "" : " SQL error " + sql.Number));
                    if (error is InvalidDataException)
                    {
                        File.WriteAllText(e.Args[3] + ".diagnostic.txt", error.Message + "\n" + error.StackTrace);
                    }

                    Shutdown(1);
                }
                return;
            }
            if (e.Args.Length == 2 && e.Args[0] == "--verify")
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown;
                try
                {
                    var plan = PlanSnapshot.Sample();
                    VerifyDxf();
                    await TransactionResilienceChecks.VerifyAsync();
                    await ArchitectureChecks.VerifyAsync();
                    DestinationChangeChecks.Verify();
                    LegacyProductionParityChecks.Verify();
                    LiveRefreshScheduleChecks.Verify(e.Args[1]);
                    PlanningSettingsChecks.VerifyGeometry();
                    OperatorActionChecks.Verify(e.Args[1]);
                    DeploymentChecks.Verify();
                    LoggingChecks.Verify();
                    LayoutChecks.Verify();
                    FutureSchedulingChecks.Verify();
                    SpacerSelectionChecks.Verify();
                    BasketHardwareChecks.Verify();
                    BasketViewportChecks.Verify(e.Args[1]);
                    BasketWeightWarningChecks.Verify(e.Args[1]);
                    DrawingColorChecks.Verify();
                    DatabaseSaveChecks.VerifyPlan();
                    await PreviewEditingChecks.VerifyAsync(e.Args[1]);
                    await OvenPlanningChecks.VerifyAsync(e.Args[1]);
                    var recorded = LiveProductionRepository.BuildRecordedPlan(new[] {
                        new RecordedLayer { Basket = 10, Layer = 1, So = "100-1-1", Die = 30, Quantity = 12 },
                        new RecordedLayer { Basket = 10, Layer = 1, So = "200-1-1", Die = 31, Quantity = 8 },
                        new RecordedLayer { Basket = 10, Layer = 2, So = "100-1-1", Die = 30, Quantity = 0 }
                    }, DateTime.Now);
                    if (recorded.Baskets.Count != 1 || recorded.Baskets[0].Profiles.Count != 2 || !recorded.Baskets[0].IsSchematic ||
                        recorded.Baskets[0].Profiles[0].Quantity != 12 || recorded.Baskets[0].Profiles[0].Outline.Bounds.Right >= recorded.Baskets[0].Profiles[1].Outline.Bounds.Left)
                    {
                        throw new InvalidDataException("Recorded layer grouping, quantities or segment placement failed.");
                    }

                    if (LiveProductionRepository.BuildRecordedPlan(new RecordedLayer[0], DateTime.Now).Baskets.Count != 0)
                    {
                        throw new InvalidDataException("Empty production results were not handled.");
                    }

                    plan.Baskets[0].Profiles[0].LengthMm = 7341;
                    using (var stream = new MemoryStream())
                    {
                        var serializer = new DataContractJsonSerializer(typeof(PlanSnapshot));
                        serializer.WriteObject(stream, plan);
                        stream.Position = 0;
                        var restored = (PlanSnapshot)serializer.ReadObject(stream);
                        restored.Validate();
                        if (restored.Baskets.Count != 3 || restored.Baskets[0].Profiles.Count != 72 || restored.Baskets[0].MaxProfileLengthMm != 7341)
                        {
                            throw new InvalidDataException("Snapshot round trip failed.");
                        }
                    }
                    plan.SchemaVersion = 2;
                    bool rejected = false;
                    try
                    {
                        plan.Validate();
                    }
                    catch (InvalidDataException) { rejected = true; }
                    if (!rejected)
                    {
                        throw new InvalidDataException("Invalid schema was accepted.");
                    }

                    var window = new MainWindow();
                    if (window.ProductionQueue.Items.Count != 2)
                    {
                        throw new InvalidDataException("Snapshot production cards were not grouped by SO and die.");
                    }

                    window.ProductionQueue.SelectedIndex = 1;
                    if (window.Drawing.Basket.Number != 3)
                    {
                        throw new InvalidDataException("Selecting a production card did not select its basket.");
                    }

                    window.Baskets.SelectedIndex = 2;
                    if (window.Drawing.Basket.Number != 3)
                    {
                        throw new InvalidDataException("Basket selection failed.");
                    }

                    window.Baskets.SelectedIndex = 0;
                    if (!window.Drawing.Basket.Profiles[0].Outline.FillContains(new Point(2, 2)) ||
                        window.Drawing.Basket.Profiles[0].Outline.FillContains(new Point(10, 10)))
                    {
                        throw new InvalidDataException("Profile fill rule or hollow section was lost.");
                    }

                    RenderPreview(window, e.Args[1]);
                    RenderContent((FrameworkElement)window.Content, 1050, 700, e.Args[1] + ".compact.png");
                    File.WriteAllText(e.Args[1] + ".result.txt", "PASS: stacking-plan destination holds, stale-basket reconciliation and PLC-bank separation; MVC/MVVM controller/repository contracts, dashboard bindings, transaction-scope isolation, bounded retry/backoff, uncertain-commit protection, Qt length-based unset-Double defaults, billet arithmetic, multiplicity range/overflow, configured INFO/WARN/ERROR logging, daily rollover, concurrent writes and sink fallback, proportional basket fitting and compact operator layouts, legacy refresh interval mapping, Now/Next timer deadlines, pause/resume/retry/overlap handling, future scheduling, weight/spacer budgets, current-basket continuation, double length, temper/destination/manual splits, unscheduled-demand accounting, legacy nesting/comb limits, automatic spacer selection, original basket hardware DXF, flat 3D polylines with non-planar/mesh rejection, local profile/spacer editing, in-flight press-switch cancellation and genuine worker fault propagation, edit/reset isolation, legacy order/per-profile drawing colors, expandable order details, 31,250 legacy oven placement cases, oven capacity/length/occupancy handling, settings validation, arc-aware geometry caching, operator shortcut/text-edit isolation, virtual-die validation, deletion audit escaping, offline help search and WPF rendering.");
                    Shutdown(0);
                }
                catch (Exception error) { File.WriteAllText(e.Args[1] + ".result.txt", error.ToString()); Shutdown(1); }
                return;
            }
            var main = new MainWindow();
            MainWindow = main;
            main.Show();
            if (e.Args.Length == 1)
            {
                main.LoadSnapshot(e.Args[0]);
            }
            else if (e.Args.Length == 0)
            {
                await main.ConnectOnStartupAsync();
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            ApplicationLog.Info("Application stopped; exit code " + e.ApplicationExitCode + ".");
            base.OnExit(e);
        }

        internal static void RenderPreview(MainWindow window, string filename)
        {
            RenderContent((FrameworkElement)window.Content, 1280, 900, filename);
        }
        internal static void RenderEditorPreview(ProfileEditorWindow window, string filename)
        {
            RenderContent((FrameworkElement)window.Content, 520, 800, filename);
        }

        internal static void RenderContent(FrameworkElement content, int width, int height, string filename)
        {
            content.Measure(new Size(width, height));
            content.Arrange(new Rect(0, 0, width, height));
            content.UpdateLayout();
            content.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            content.Measure(new Size(width, height));
            content.Arrange(new Rect(0, 0, width, height));
            content.UpdateLayout();
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(content);
            var pixels = new byte[width * height * 4];
            bitmap.CopyPixels(pixels, width * 4, 0);
            if (Array.FindIndex(pixels, value => value != 0) < 0)
            {
                throw new InvalidDataException("The preview rendered an empty image.");
            }

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var output = File.Create(filename))
            {
                encoder.Save(output);
            }
        }

        private static void VerifyDxf()
        {
            string folder = Path.Combine(Path.GetTempPath(), "apex-dxf-check-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(folder, "100"));
            string file = Path.Combine(folder, "100", "101.dxf");
            try
            {
                File.WriteAllText(file, "0\nSECTION\n2\nENTITIES\n0\nLINE\n10\n0\n20\n0\n11\n20\n21\n0\n0\nARC\n10\n20\n20\n5\n40\n5\n50\n270\n51\n90\n0\nLINE\n10\n20\n20\n10\n11\n0\n21\n10\n0\nLINE\n10\n0\n20\n10\n11\n0\n21\n0\n0\nENDSEC\n0\nEOF\n");
                var store = new DxfProfileStore(folder);
                var drawing = store.Load(101, 0, 2, 1, CancellationToken.None);
                if (drawing.Outline == null || Math.Abs(drawing.Outline.Bounds.Width - 25) > 0.1 || Math.Abs(drawing.Outline.Bounds.Height - 10) > 0.1)
                {
                    throw new InvalidDataException("DXF lines or wrapped arcs were not read correctly.");
                }

                var rotated = store.Load(101, 90, 2, 1, CancellationToken.None);
                if (rotated.Outline == null || Math.Abs(rotated.Outline.Bounds.Width - 10) > 0.1 || Math.Abs(rotated.Outline.Bounds.Height - 25) > 0.1)
                {
                    throw new InvalidDataException("Saved DXF rotation was not applied.");
                }

                if (!ReferenceEquals(drawing.Outline, store.Load(101, 0, 2, 1, CancellationToken.None).Outline))
                {
                    throw new InvalidDataException("DXF cache did not reuse unchanged drawings.");
                }

                var loaded = LiveProductionRepository.BuildRecordedPlan(new[] { new RecordedLayer { Basket = 1, Layer = 1, So = "1-1-1", Die = 101, Quantity = 3 } }, DateTime.Now,
                    new System.Collections.Generic.Dictionary<int, ProfileDrawing> { { 101, drawing } });
                if (loaded.Baskets[0].IsSchematic || !loaded.Baskets[0].Profiles[0].IsProfileOutline || loaded.Baskets[0].Profiles[0].DrawnPieces <= 3)
                {
                    throw new InvalidDataException("Repeated profile outlines or saved spacing were lost.");
                }

                if (store.Load(102, 0, 0, 1, CancellationToken.None).Outline != null)
                {
                    throw new InvalidDataException("Missing DXF was presented as a profile.");
                }

                File.WriteAllText(file, "0\nSECTION\n2\nENTITIES\n0\nCIRCLE\n10\n5\n20\n5\n40\n5\n0\nENDSEC\n0\nEOF\n");
                var circle = DxfProfileStore.Read(file, 0, CancellationToken.None);
                if (Math.Abs(circle.Bounds.Width - 10) > 0.01 || Math.Abs(circle.Bounds.Height - 10) > 0.01)
                {
                    throw new InvalidDataException("DXF circles were lost.");
                }

                File.WriteAllText(file, "0\nSECTION\n2\nENTITIES\n0\nELLIPSE\n10\n0\n20\n0\n11\n10\n21\n0\n40\n0.5\n41\n0\n42\n6.283185307179586\n0\nENDSEC\n0\nEOF\n");
                var ellipse = DxfProfileStore.Read(file, 0, CancellationToken.None);
                if (Math.Abs(ellipse.Bounds.Width - 20) > 0.01 || Math.Abs(ellipse.Bounds.Height - 10) > 0.01)
                {
                    throw new InvalidDataException("DXF ellipses were lost.");
                }

                File.WriteAllText(file, "0\nSECTION\n2\nENTITIES\n0\nPOLYLINE\n70\n1\n0\nVERTEX\n10\n0\n20\n0\n0\nVERTEX\n10\n10\n20\n0\n0\nVERTEX\n10\n0\n20\n10\n0\nSEQEND\n0\nENDSEC\n0\nEOF\n");
                var polyline = DxfProfileStore.Read(file, 0, CancellationToken.None);
                if (Math.Abs(polyline.Bounds.Width - 10) > 0.01 || Math.Abs(polyline.Bounds.Height - 10) > 0.01)
                {
                    throw new InvalidDataException("Legacy DXF polylines were lost.");
                }

                Func<int, double, double, string> spatial = (flags, firstZ, lastZ) =>
                    "0\nSECTION\n2\nENTITIES\n0\nPOLYLINE\n70\n" + flags + "\n230\n-1\n"
                    + "0\nVERTEX\n70\n32\n10\n0\n20\n0\n30\n" + firstZ.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + "\n0\nVERTEX\n70\n32\n10\n20\n20\n0\n30\n" + firstZ.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + "\n0\nVERTEX\n70\n32\n10\n0\n20\n10\n30\n" + lastZ.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + "\n0\nSEQEND\n0\nENDSEC\n0\nEOF\n";
                foreach (double z in new[] { 0.0, 7.0 })
                {
                    File.WriteAllText(file, spatial(9, z, z));
                    var flat3d = DxfProfileStore.Read(file, 0, CancellationToken.None);
                    var rotated3d = DxfProfileStore.Read(file, 90, CancellationToken.None);
                    if (Math.Abs(flat3d.Bounds.Width - 20) > 0.01 || Math.Abs(flat3d.Bounds.Height - 10) > 0.01
                        || Math.Abs(rotated3d.Bounds.Width - 10) > 0.01 || Math.Abs(rotated3d.Bounds.Height - 20) > 0.01
                        || !flat3d.StrokeContains(new Pen(Brushes.Black, 0.1), new Point(0, 10)))
                    {
                        throw new InvalidDataException("Flat 3D polylines lost their XY geometry, rotation or world-coordinate orientation.");
                    }
                }
                File.WriteAllText(file, spatial(8, 0, 0));
                var open3d = DxfProfileStore.Read(file, 0, CancellationToken.None);
                if (open3d.StrokeContains(new Pen(Brushes.Black, 0.1), new Point(0, 5)))
                {
                    throw new InvalidDataException("An open flat 3D polyline gained an artificial closing segment.");
                }
                foreach (string unsupported in new[] { spatial(9, 0, 1), spatial(16, 0, 0), spatial(64, 0, 0), spatial(10, 0, 0),
                    spatial(9, 0, 0).Replace("70\n32", "70\n128"), spatial(9, 0, 0).Replace("70\n32", "70\n32\n42\n1") })
                {
                    File.WriteAllText(file, unsupported);
                    bool rejected = false;
                    try { DxfProfileStore.Read(file, 0, CancellationToken.None); }
                    catch (NotSupportedException) { rejected = true; }
                    if (!rejected) { throw new InvalidDataException("Non-planar or mesh DXF geometry was flattened into an incorrect profile."); }
                }

                File.WriteAllText(file, "0\nSECTION\n2\nENTITIES\n0\nLWPOLYLINE\n70\n0\n10\n0\n20\n0\n42\n1\n10\n10\n20\n0\n0\nENDSEC\n0\nEOF\n");
                var bulge = DxfProfileStore.Read(file, 0, CancellationToken.None);
                if (Math.Abs(bulge.Bounds.Width - 10) > 0.01 || Math.Abs(bulge.Bounds.Height - 5) > 0.01)
                {
                    throw new InvalidDataException("DXF polyline bulges were lost.");
                }

                File.WriteAllText(file, "0\nSECTION\n2\nENTITIES\n0\nSPLINE\n0\nENDSEC\n0\nEOF\n");
                if (store.Load(101, 0, 0, 1, CancellationToken.None).Outline != null)
                {
                    throw new InvalidDataException("Unsupported DXF was presented as a complete profile.");
                }
            }
            finally
            {
                // Delete only the exact temporary files this check created.
                File.Delete(file);
                Directory.Delete(Path.Combine(folder, "100"));
                Directory.Delete(folder);
            }
        }

    }
}
