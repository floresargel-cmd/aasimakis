using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace ApexStackPlan.Wpf
{
    internal static class PreviewEditingChecks
    {
        private static void Check(bool value, string message)
        {
            if (!value)
            {
                throw new InvalidDataException(message);
            }
        }
        internal static async Task VerifyAsync(string imagePath)
        {
            string directory = Path.Combine(Path.GetTempPath(), "apex-preview-check-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(directory, "100"));
            try
            {
                string dxf = Path.Combine(directory, "100", "101.dxf");
                File.WriteAllText(dxf, "0\nSECTION\n2\nENTITIES\n0\nLWPOLYLINE\n70\n1\n10\n0\n20\n0\n10\n20\n20\n0\n10\n20\n20\n10\n10\n0\n20\n10\n0\nENDSEC\n0\nEOF\n");
                string ini = Path.Combine(directory, "test.ini");
                File.WriteAllText(ini, "[Database.Main.Remote]\nServer=unused\nDatabase=unused\n[Drawings]\nRootDirectory=\"" + directory.Replace("\\", "\\\\") + "\"\n");
                var repository = new LiveProductionRepository(ProductionConnectionSettings.Load(ini));
                var first = new ProductionOrder { Id = 1, So = "100-1-1", Die = 101, Required = 12, LengthMm = 6000, LinearDensity = 1 / 6.0 };
                var second = new ProductionOrder { Id = 2, So = "200-1-1", Die = 101, Required = 6, LengthMm = 6000, LinearDensity = 1 / 6.0 };
                var context = new ProductionPreviewContext
                {
                    Orders = new List<ProductionOrder> { first, second },
                    Layers = new List<RecordedLayer> { new RecordedLayer { Basket = 77, Layer = 1, So = "300-1-1", Die = 101, Quantity = 1, LengthMm = 6000, LinearDensity = 1 / 6.0 } },
                    Metadata = new Dictionary<int, ProfilePreviewSettings> { { 101, new ProfilePreviewSettings() } },
                    Destinations = new Dictionary<string, string> { { "100-1", "HCA" }, { "200-1", "HCA" }, { "300-1", "HCA" } },
                    Rules = new LayoutRules { LayerWidth = 100, MaxBasketWeight = 500 },
                    CapturedAt = DateTime.Now
                };
                var baseline = await repository.RecalculateAsync(context, new PreviewEdits(), CancellationToken.None);
                Check(baseline.Orders.All(order => order.Destination == "HCA"), "Queue cards must use the scheduler's destination mapping.");
                context.Destinations["100-1"] = "HCB";
                context.Destinations.Remove("200-1");
                var destinations = await repository.RecalculateAsync(context, new PreviewEdits(), CancellationToken.None);
                Check(destinations.Orders[0].Destination == "HCB" && destinations.Orders[1].Destination == "Unknown"
                    && baseline.Orders.All(order => order.Destination == "HCA") && first.Destination == "Unknown",
                    "Destination refresh must follow each order's sales item, handle missing routes and preserve captured orders.");
                context.Destinations["100-1"] = context.Destinations["200-1"] = "HCA";
                var recordedBounds = baseline.RecordedBaskets.Baskets[0].Profiles[0].DrawingBounds;
                var window = new MainWindow();
                window.AttachPreviewRepository(repository);
                window.DisplayLiveResult(baseline, "Editing fixture", 5);
                window.ProductionQueue.SelectedIndex = 1;
                Check(window.EditProfileMenuItem.IsEnabled, "Selecting a production order must enable preview editing.");
                var editor = window.CreateProfileEditor(baseline.Orders[1]);
                editor.RotationInput.Text = "NaN";
                Check(!editor.TryReadSettings(), "The editor must reject non-finite rotation.");
                editor.RotationInput.Text = "90";
                editor.SpacingInput.Text = "-1";
                Check(!editor.TryReadSettings(), "The editor must reject negative spacing.");
                editor.SpacingInput.Text = "3";
                editor.MultiplicityInput.Text = "0";
                Check(!editor.TryReadSettings(), "The editor must reject zero multiplicity.");
                editor.MultiplicityInput.Text = "2";
                editor.InCombInput.IsChecked = true;
                editor.AutomaticInput.IsChecked = false;
                foreach (CheckBox box in editor.SpacerInputs.Children)
                {
                    box.IsChecked = false;
                }

                editor.NextBasketInput.IsChecked = true;
                editor.NextLayerInput.IsChecked = true;
                Check(editor.TryReadSettings(), "Valid preview settings were rejected.");
                App.RenderEditorPreview(editor, imagePath + ".editor.png");
                var edits = new PreviewEdits().With(second, editor.Profile, editor.Flags);
                Check(await window.ApplyPreviewAsync(edits), "The preview edit did not recalculate.");
                App.RenderPreview(window, imagePath + ".edited.png");
                Check(window.ModeLabel.Text == "LOCAL PREVIEW" && window.ResetPreviewMenuItem.IsEnabled, "Local edits must be clearly labeled and resettable.");
                var edited = await repository.RecalculateAsync(context, edits, CancellationToken.None);
                Check(edited.Future.Plan.Baskets.Count >= 2 && edited.Orders[1].OnNextBasket && edited.Orders[1].OnNextLayer && !edited.Orders[0].OnNextBasket,
                    "Order placement flags must remain specific to the selected order.");
                Check(edited.Orders.All(order => Math.Abs(order.PreviewGeometry.Bounds.Width - 10) < 0.01), "Rotation must apply to every queued order of the edited die.");
                Check(edited.Future.Plan.Baskets.All(basket => basket.LayoutLayers.All(layer => !layer.Spacers.Any(value => value) && layer.Comb > 0)),
                    "An explicit empty manual spacer selection must not revert to automatic selection, and comb mode must apply.");
                Check(edited.RecordedBaskets.Baskets[0].Profiles[0].DrawingBounds == recordedBounds, "Preview edits must not alter the recorded production view.");
                Check(!first.FuturePlanned.HasValue && !second.OnNextBasket && context.Metadata[101].Angle == 0,
                    "Recalculation must not mutate captured production values.");
                var replacement = context.Orders.Select(order => order.Copy()).ToList();
                replacement[0].Stacked = 2;
                var refreshed = new ProductionPreviewContext
                {
                    Orders = replacement,
                    Layers = context.Layers,
                    Metadata = context.Metadata,
                    Destinations = context.Destinations,
                    Rules = context.Rules,
                    CapturedAt = DateTime.Now
                };
                var afterRefresh = await repository.RecalculateAsync(refreshed, edits, CancellationToken.None);
                Check(afterRefresh.HasPreviewEdits && afterRefresh.Orders[0].Stacked == 2 && afterRefresh.Orders[1].OnNextBasket,
                    "Refresh must combine updated quantities with existing local edits.");
                var invalid = new PreviewEdits();
                invalid.Profiles[101] = new ProfilePreviewSettings { Angle = double.PositiveInfinity };
                var shown = window.Drawing.Basket;
                Check(!await window.ApplyPreviewAsync(invalid) && ReferenceEquals(shown, window.Drawing.Basket), "Invalid edits must retain the previous plan.");
                Check(await window.ApplyPreviewAsync(new PreviewEdits()) && !window.ResetPreviewMenuItem.IsEnabled && window.ModeLabel.Text == "LIVE DATA",
                    "Reset must restore captured production settings.");
                var restored = await repository.RecalculateAsync(context, new PreviewEdits(), CancellationToken.None);
                Check(restored.Future.Plan.Baskets[0].WeightKg == baseline.Future.Plan.Baskets[0].WeightKg
                    && restored.Future.Plan.Baskets[0].Profiles[0].DrawingBounds == baseline.Future.Plan.Baskets[0].Profiles[0].DrawingBounds,
                    "Reset changed the baseline plan.");
                window.ViewModel.ModeLabelText = "OFFLINE";
                Check(await window.ApplyPreviewAsync(edits) && window.ModeLabel.Text == "OFFLINE PREVIEW", "Editing disconnected data must retain the offline label.");
                window.SelectLiveView(false);
                Check(window.ModeLabel.Text == "OFFLINE PREVIEW", "Switching views must retain the offline label.");
                var cancelled = new CancellationTokenSource();
                cancelled.Cancel();
                bool stopped = false;
                try
                {
                    await repository.RecalculateAsync(context, edits, cancelled.Token);
                }
                catch (OperationCanceledException) { stopped = true; }
                cancelled.Dispose();
                Check(stopped, "Cancelled preview calculation must not finish.");
                using (var switchCancellation = new CancellationTokenSource())
                using (var started = new ManualResetEventSlim())
                using (var release = new ManualResetEventSlim())
                {
                    var calculation = LiveProductionRepository.RunCalculationAsync(() =>
                    {
                        started.Set();
                        release.Wait();
                        // Cancel at the same recorded-basket checkpoint shown by the debugger.
                        return NestedRecordedLayout.Build(context.Layers, context.CapturedAt,
                            new Dictionary<int, ProfileDrawing>(), context.Rules, switchCancellation.Token);
                    }, switchCancellation.Token);
                    try
                    {
                        Check(await Task.Run(() => started.Wait(TimeSpan.FromSeconds(10))), "Layout worker did not start.");
                        switchCancellation.Cancel();
                        release.Set();
                        bool cancelledInFlight = false;
                        try { await calculation; }
                        catch (OperationCanceledException) { cancelledInFlight = true; }
                        Check(cancelledInFlight && calculation.IsCanceled && !calculation.IsFaulted,
                            "Press-switch cancellation must produce a cancelled task, not a failed worker or partial layout.");
                    }
                    finally { release.Set(); }
                }
                var failedCalculation = LiveProductionRepository.RunCalculationAsync<int>(
                    () => { throw new InvalidDataException("Calculation failure fixture"); }, CancellationToken.None);
                bool failed = false;
                try { await failedCalculation; }
                catch (InvalidDataException) { failed = true; }
                Check(failed && failedCalculation.IsFaulted, "Real calculation errors must still propagate as failures.");
                await ProductionDetailsChecks.VerifyHostAsync(window, baseline, imagePath);
                await VerifyCompletedCurrentAsync(repository, imagePath);
                await VerifyActiveBasketAsync(repository);
                editor.Close();
                window.Close();
            }
            finally
            {
                string expected = Path.Combine(Path.GetTempPath(), "apex-preview-check-");
                if (!Path.GetFullPath(directory).StartsWith(expected, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("Unexpected preview fixture cleanup path.");
                }

                Directory.Delete(directory, true);
            }
        }

        private static async Task VerifyActiveBasketAsync(LiveProductionRepository repository)
        {
            var order = new ProductionOrder { Id = 1, Press = 1, IsCurrentJob = true, So = "97597-1-1", Die = 101,
                Required = 30, Stacked = 28, LengthMm = 5537, LinearDensity = 0.1 };
            var row = new RecordedLayer { Basket = 94, SawJobId = 100, Layer = 1, So = order.So, Die = 101,
                Quantity = 28, LengthMm = order.LengthMm, LinearDensity = order.LinearDensity };
            var context = new ProductionPreviewContext {
                Orders = new List<ProductionOrder> { order }, Layers = new List<RecordedLayer> { row },
                LabelRows = new List<RecordedLayer> { row }, CurrentJob = order.So, CurrentSawJobId = 200,
                Metadata = new Dictionary<int, ProfilePreviewSettings> { { 101, new ProfilePreviewSettings() } },
                Destinations = new Dictionary<string, string> { { "97597-1", "HCA" } },
                Rules = new LayoutRules { LayerWidth = 1100, MaxBasketWeight = 1750 }, CapturedAt = DateTime.Now
            };
            Func<PreviewEdits, Task<LiveProductionData>> calculate = preview => repository.RecalculateAsync(context, preview, CancellationToken.None);
            Action<LiveProductionData> unassigned = result => {
                var basket = result.Future.Plan.Baskets[0];
                Check(basket.SourceBasketId == 0 && basket.ReportedBasketId == 0 && basket.DrawingTitle == "Unassigned Basket"
                    && basket.Profiles.All(profile => !profile.IsRecorded) && result.Orders[0].FuturePlanned == 2,
                    "Historical matches must not seed, label or add recorded contents to the active plan.");
                Check(result.RecordedBaskets.Baskets.Single().Number == 94 && result.Orders[0].Stacked == 28,
                    "Historical basket access and recorded order totals must remain available.");
            };
            unassigned(await calculate(new PreviewEdits())); // Active job has no LAYER basket.
            context.CurrentBasketId = 94;
            var carried = await calculate(new PreviewEdits());
            Check(carried.Future.Plan.Baskets[0].SourceBasketId == 94
                && carried.Future.Plan.Baskets[0].Profiles.Any(profile => profile.IsRecorded),
                "The active basket must retain contents from an earlier saw-job instance.");
            row.So = "97596-1-1";
            context.Destinations["97596-1"] = "HCA";
            carried = await calculate(new PreviewEdits());
            var carriedBasket = carried.Future.Plan.Baskets[0];
            Check(carriedBasket.SourceBasketId == 94
                && carriedBasket.Profiles.First().IsRecorded && carriedBasket.Profiles.First().So == row.So
                && carriedBasket.Profiles.Any(profile => !profile.IsRecorded && profile.So == order.So)
                && carried.Orders[0].FuturePlanned == 2,
                "A different recorded SO must remain in the active basket before adding current production.");
            var rotated = new PreviewEdits();
            rotated.Profiles[101] = new ProfilePreviewSettings { Angle = 90 };
            var edited = await calculate(rotated);
            Check(edited.Future.Plan.Baskets[0].SourceBasketId == 94
                && edited.Future.Plan.Baskets[0].Profiles.Any(profile => profile.IsRecorded && profile.So == row.So),
                "Preview edits must preserve the active basket's different SO.");
            row.So = order.So;
            row.SawJobId = 200;
            var continued = await calculate(new PreviewEdits());
            Check(continued.Future.Plan.Baskets[0].SourceBasketId == 94
                && continued.Future.Plan.Baskets[0].Profiles.Any(profile => profile.IsRecorded)
                && continued.Orders[0].FuturePlanned == 2, "A basket belonging to the active saw job must still be continued.");
            Check(continued.Future.Plan.Baskets[0].Profiles.Where(profile => profile.IsRecorded).Sum(profile => profile.PhysicalProfileCount) == 28
                && continued.Future.Plan.Baskets[0].Profiles.Where(profile => !profile.IsRecorded).All(profile => profile.Layer == 2)
                && continued.RecordedBaskets.Baskets[0].Profiles[0].PhysicalProfileCount == 28
                && continued.Future.Plan.Baskets[0].UseRecordedPieceColors
                && continued.Orders[0].PlannedLocations.Contains("Current basket 94: L2 +2 pcs")
                && continued.Future.Plan.Baskets[0].CapacityReferences.Sum(reference => reference.Pieces) > 0,
                "Repository continuation must show actual placements, all future additions and their basket/layer assignment.");
            context.CurrentBasketId = 95;
            unassigned(await calculate(new PreviewEdits())); // Active basket has not reached LayerSummary yet.
            context.CurrentBasketId = 0;
            var edits = new PreviewEdits();
            edits.Profiles[101] = new ProfilePreviewSettings { Angle = 90 };
            unassigned(await calculate(edits));
            context.CurrentSawJobId = 0;
            unassigned(await calculate(new PreviewEdits())); // Missing saw-job identity must fail closed.
        }

        private static async Task VerifyCompletedCurrentAsync(LiveProductionRepository repository, string imagePath)
        {
            var current = new ProductionOrder { Id = 8, Press = 1, IsCurrentJob = true, So = "97585-1-1", Die = 101,
                Required = 180, SawRequired = 165, Stacked = 180, LengthMm = 3658, LinearDensity = 0.1 };
            var next = new ProductionOrder { Id = 9, Press = 1, So = "97589-1-1", Die = 101,
                Required = 10, LengthMm = 3658, LinearDensity = 0.1 };
            var context = new ProductionPreviewContext
            {
                Orders = new List<ProductionOrder> { current, next },
                Layers = new[] { 46, 38, 46, 38, 12 }.Select((quantity, index) => new RecordedLayer {
                    Basket = 86, Layer = index + 1, So = current.So, Die = 101, Quantity = quantity,
                    LengthMm = 3658, LinearDensity = 0.1 }).ToList(),
                Metadata = new Dictionary<int, ProfilePreviewSettings> { { 101, new ProfilePreviewSettings() } },
                Destinations = new Dictionary<string, string> { { "97585-1", "HCA" }, { "97589-1", "HCA" } },
                Rules = new LayoutRules { LayerWidth = 1100, MaxBasketWeight = 1750 }, CapturedAt = DateTime.Now
            };
            var result = await repository.RecalculateAsync(context, new PreviewEdits(), CancellationToken.None);
            var active = result.Orders[0];
            Check(active.IsCurrentJob && active.RecordedBasketNumber == 86 && active.Excess == 15 && active.Remaining == 0
                && active.FuturePlanned == 0 && result.Orders[1].FuturePlanned == 10 && result.Future.UnplannedPieces == 0,
                "An overproduced active job must retain its basket and saw excess without scheduling its pieces again.");
            var window = new MainWindow();
            try
            {
                window.DisplayLiveResult(result, "Overproduced current job fixture", 120);
                Check(window.RecordedViewButton.IsChecked == true && window.Drawing.Basket.Number == 86
                    && ((ProductionOrder)window.ProductionQueue.SelectedItem).So == current.So,
                    "The completed current job must initially show its recorded basket.");
                window.SelectLiveView(true);
                window.DisplayLiveResult(result, "Refresh fixture", 120);
                Check(window.FutureViewButton.IsChecked == true, "Refresh must preserve an operator's choice of future view.");
                window.ProductionQueue.SelectedIndex = 1;
                window.SelectLiveView(false);
                window.ProductionQueue.SelectedIndex = 0;
                App.RenderPreview(window, imagePath + ".overproduced.png");
                current.SawRequired = null;
                current.Required = 165;
                Check(current.Excess == 15 && current.ExcessSummary.Contains("required quantity"), "Unavailable saw targets must use a clearly labeled required-quantity fallback.");
                current.Stacked = 160;
                Check(current.Excess == 0 && current.Remaining == 5, "Incomplete quantities must never produce negative excess.");
            }
            finally { window.Close(); }
        }
    }
}
