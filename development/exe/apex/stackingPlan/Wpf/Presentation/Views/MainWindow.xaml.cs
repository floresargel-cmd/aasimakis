using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ApexStackPlan.Wpf.Application;
using ApexStackPlan.Wpf.Infrastructure.Data;
using ApexStackPlan.Wpf.Presentation.ViewModels;
using Microsoft.Win32;

namespace ApexStackPlan.Wpf
{
    public partial class MainWindow : Window
    {
        private readonly DispatcherTimer refreshTimer = new DispatcherTimer();
        private readonly LiveRefreshSchedule refreshSchedule = new LiveRefreshSchedule();
        private readonly DispatcherTimer productionTimer = new DispatcherTimer();
        private BackgroundProductionWorker productionWorker;
        private DestinationChangeStatus _destinationHold;
        private string _destinationPromptKey = "";
        private async Task<DestinationChangeStatus> CheckDestinationAsync(ProductionConnectionSettings settings, OperatorSession user,
            int press, LiveProductionData data, CancellationToken token, bool prompt, bool startingOrder = false)
        {
            DestinationChangeStatus status;
            try
            {
                status = await new DestinationChangeStore(settings.ConnectionString, settings.TemperConnectionString, user).EvaluateAsync(press, data, token, startingOrder);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error)
            {
                status = new DestinationChangeStatus
                {
                    Blocked = true,
                    Message = error is System.IO.InvalidDataException || error is EditConflictException
                    ? error.Message : "Destination interlock unavailable. Publishing is blocked until physical basket replacement can be verified."
                };
            }
            if (liveSettings == settings && SelectedPress == press && operatorUser == user && !token.IsCancellationRequested)
            {
                _destinationHold = status;
                equipmentWindow?.ObserveDestinationStatus(status);
                if (status.Blocked && prompt)
                {
                    equipmentWindow?.HoldForDestination(status.Message);
                }
                if (!status.Blocked)
                {
                    _destinationPromptKey = "";
                }
                // Notify once per conflict, including conflicts first detected while publishing.
                if (status.Blocked && (prompt || startingOrder) && status.PromptKey.Length > 0
                    && _destinationPromptKey != press + "/" + status.PromptKey)
                {
                    _destinationPromptKey = press + "/" + status.PromptKey;
                    MessageBox.Show(this, "Two destinations cannot share the same basket.\n\n" + status.Message,
                        "Destination conflict - change basket", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            return status;
        }

        private readonly DispatcherTimer clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private CancellationTokenSource liveSession;
        private LiveProductionRepository liveRepository;
        private ProductionConnectionSettings liveSettings;
        private bool refreshing;
        private bool applyingPlan;
        private bool applyingQueue;
        private bool applyingLiveContent;
        private DateTime? lastRefresh;
        private LiveProductionData displayedLive;
        private string liveSource;
        private PreviewEdits previewEdits = new PreviewEdits();
        private bool previewBusy;
        private CancellationTokenSource previewCalculation;
        private int displayedRefreshSeconds = 5;
        private bool savingEdits;
        private bool saveNeedsRefresh;
        private OperatorSession operatorUser;
        private StackerEquipmentWindow equipmentWindow;
        private OvenPlanningWindow ovenWindow;
        private bool settingsEditorOpen;
        private bool operatorActionBusy;
        private bool automaticLoginBusy;
        private bool scrollToBasketLayers;
        private OperatorAlertService alerts;
        private OperatorAlertsWindow alertsWindow;

        internal void UseOperatorAlerts(OperatorAlertService service)
        {
            alertsWindow?.Close();
            alerts?.Dispose();
            alerts = service;
            if (alerts != null)
            {
                alerts.Changed += UpdateAlerts;
            }

            UpdateAlerts();
        }
        private void OpenAlerts(object sender, RoutedEventArgs e)
        {
            if (alerts == null)
            {
                MessageBox.Show(this, "Connect live to enable operator alerts and configured error emails.", "Operator alerts");
                return;
            }
            if (alertsWindow != null)
            {
                alertsWindow.Activate();
                return;
            }
            alertsWindow = new OperatorAlertsWindow(alerts) { Owner = this };
            alertsWindow.Closed += (s, a) => alertsWindow = null;
            alertsWindow.Show();
        }
        private void AttachDatabaseAlerts(IOperatorDatabaseAlerts source, string key, int press)
        {
            var service = alerts;
            source.DatabaseFailed += error =>
            {
                if (error is OperationCanceledException || error is UnauthorizedAccessException || error is System.IO.InvalidDataException || error is EditConflictException)
                {
                    return;
                }

                ApplicationLog.Error("Operator database operation failed; Press " + press + ".", error);
                service?.Report("operator/" + key, "Error", press, key + " database operation failed or could not be confirmed. Refresh and inspect saved values before retrying.");
            };
            source.DatabaseRecovered += () => service?.Resolve("operator/" + key, press);
        }
        private void UpdateAlerts()
        {
            var active = alerts == null ? new OperatorAlert[0] : alerts.History.Where(item => item.Active && item.Press == SelectedPress).OrderByDescending(item => item.Severity == "Error").ToArray();
            AlertsButton.Content = "Alerts · " + active.Length;
            AlertBanner.Visibility = active.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            _viewModel.AlertBannerTextText = active.Length == 0 ? "" : active[0].Severity.ToUpperInvariant() + " · " + active[0].Message + (active.Length > 1 ? " · " + (active.Length - 1) + " more · Open Alerts" : "");
            bool error = active.Any(item => item.Severity == "Error");
            AlertBanner.Background = error ? System.Windows.Media.Brushes.MistyRose : System.Windows.Media.Brushes.AliceBlue;
            AlertBanner.BorderBrush = error ? System.Windows.Media.Brushes.Firebrick : System.Windows.Media.Brushes.SteelBlue;
            AlertBannerText.Foreground = error ? System.Windows.Media.Brushes.DarkRed : System.Windows.Media.Brushes.DarkBlue;
        }

        private readonly IApplicationServices _services;
        private readonly DashboardViewModel _viewModel = new DashboardViewModel();
        internal DashboardViewModel ViewModel => _viewModel;

        public MainWindow() : this(ApplicationServices.Default) { }

        internal MainWindow(IApplicationServices services)
        {
            _services = services ?? throw new ArgumentNullException(nameof(services));
            InitializeComponent();
            DataContext = _viewModel;
            Drawing.ViewReset += (sender, args) => { scrollToBasketLayers = true; };
            _viewModel.OperatorLabelText = "User · Not signed in";
            UpdateRefreshClock();
            clockTimer.Tick += (sender, args) => UpdateRefreshClock();
            clockTimer.Start();
            PreviewKeyDown += async (sender, args) => { var action = OperatorShortcuts.Resolve(args); if (action != OperatorAction.None) { args.Handled = true; if (!args.IsRepeat) { await ExecuteOperatorAction(action); } } };
            Drawing.ProfileSelected += profile => _viewModel.DetailsText = string.Format("SO {0} · Die {1} · Layer {2} · {3} {4}", profile.So, profile.Die, profile.Layer, profile.IsRecorded ? "Recorded pieces" : Drawing.Basket?.IsPlanned == true ? "Planned pieces" : "Drawn profiles", profile.Quantity)
                + (Drawing.Basket?.LayoutRules != null ? string.Format(" · Drawn {0} · {1}", profile.DrawnPieces, profile.CombNumber > 0 ? "Calculated comb C" + profile.CombNumber : "Spacer stack") : "")
                + (string.IsNullOrEmpty(profile.LayoutNotice) ? "" : " · " + profile.LayoutNotice);
            Drawing.ProfileSelected += profile =>
            {
                var match = ProductionQueue.Items.Cast<ProductionOrder>().FirstOrDefault(order => order.So == profile.So && order.Die == profile.Die);
                if (match != null)
                {
                    ProductionQueue.SelectedItem = match;
                }
            };
            refreshTimer.Tick += async (sender, args) => await RefreshLiveAsync();
            productionTimer.Tick += async (sender, args) => await ProcessBackgroundAsync();
            Closed += (sender, args) => { previewCalculation?.Cancel(); StopLive(); clockTimer.Stop(); };
            Closing += (sender, args) => { if (settingsEditorOpen) { args.Cancel = true; _viewModel.ConnectionStatusText = "Close planning settings before closing the application."; } else if (savingEdits || ovenWindow?.Saving == true) { args.Cancel = true; _viewModel.ConnectionStatusText = "Finishing the database save…"; } else { equipmentWindow?.Invalidate("Application closing."); ovenWindow?.Invalidate("Application closing."); } };
            SetPlan(PlanSnapshot.Sample(), "WPF preview");
        }
        public void SetPlan(PlanSnapshot plan, string source)
        {
            int? selected = (Baskets.SelectedItem as BasketSnapshot)?.Number;
            applyingPlan = true;
            Baskets.ItemsSource = plan.Baskets;
            Baskets.SelectedItem = plan.Baskets.FirstOrDefault(basket => basket.Number == selected) ?? plan.Baskets.FirstOrDefault();
            applyingPlan = false;
            SelectBasket(Baskets, null);
            if (plan.Baskets.Count == 0)
            {
                Drawing.Basket = null;
                _viewModel.DetailsText = "No basket layouts are available for this view.";
            }
            _viewModel.SourceLabelText = source + " · " + plan.CapturedAt;
            _viewModel.ModeLabelText = plan.CapturedAt == "Sample data" ? "SAMPLE" : "SNAPSHOT";
            _viewModel.QueueSubtitleText = plan.CapturedAt == "Sample data" ? "Profiles in sample plan" : "Profiles in loaded snapshot";
            if (!applyingLiveContent)
            {
                SetQueue(plan.Baskets.SelectMany(basket => basket.Profiles).GroupBy(profile => new { profile.So, profile.Die }).Select(group => new ProductionOrder
                {
                    So = group.Key.So,
                    Die = group.Key.Die,
                    Required = group.Sum(profile => profile.Quantity),
                    IsSnapshot = true,
                    PreviewGeometry = group.First().Outline,
                    DrawingColor = group.First().Color,
                    Temper = "SNAPSHOT"
                }));
            }
        }
        public void LoadSnapshot(string filename)
        {
            try
            {
                var plan = PlanSnapshot.Load(filename);
                StopLive();
                ClearLiveViews();
                SetPlan(plan, System.IO.Path.GetFileName(filename));
                _viewModel.ViewHintText = "Snapshot view · Wheel to zoom · Shift+wheel to scroll · Middle-drag to pan · Click a profile for details";
            }
            catch (Exception error) { MessageBox.Show(this, "The snapshot could not be opened.\n" + error.Message, "Open snapshot", MessageBoxButton.OK, MessageBoxImage.Warning); }
        }
        private void OpenSnapshot(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Filter = "Basket plan (*.json)|*.json", CheckFileExists = true };
            if (dialog.ShowDialog(this) == true)
            {
                LoadSnapshot(dialog.FileName);
            }
        }
        private void ShowSample(object sender, RoutedEventArgs e)
        {
            StopLive();
            ClearLiveViews();
            SetPlan(PlanSnapshot.Sample(), "WPF preview");
            _viewModel.ViewHintText = "Sample data · Wheel to zoom · Shift+wheel to scroll · Middle-drag to pan · Click a profile for details";
        }
        private void ScrollBasket(object sender, ScrollChangedEventArgs e)
        {
            if (!Drawing.FillWidth || BasketViewport.ViewportHeight <= 0)
            {
                return;
            }

            double previousRange = e.ExtentHeight - e.ExtentHeightChange - (e.ViewportHeight - e.ViewportHeightChange);
            bool wasAtBottom = e.VerticalOffset - e.VerticalChange >= previousRange - 1;
            if (scrollToBasketLayers || ((e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0) && wasAtBottom))
            {
                scrollToBasketLayers = false;
                BasketViewport.ScrollToBottom();
            }
        }
        private void SelectBasket(object sender, SelectionChangedEventArgs e)
        {
            if (applyingPlan)
            {
                return;
            }

            var basket = Baskets.SelectedItem as BasketSnapshot;
            Drawing.Basket = basket;
            _viewModel.BasketTitleText = basket?.Title ?? "No basket selected";
            _viewModel.BasketSummaryText = basket?.Summary ?? "";
            bool overweight = BasketWeightWarning.IsOverweight(basket);
            _viewModel.BasketWeightWarningTextText = BasketWeightWarning.Message(basket);
            BasketWeightWarningText.Visibility = overweight ? Visibility.Visible : Visibility.Collapsed;
            BasketWeightWarningText.Foreground = BasketWeightWarning.TextBrush;
            BasketSummary.Foreground = overweight ? BasketWeightWarning.TextBrush : (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString("#344B60");
            BasketWeightHeader.Background = overweight ? BasketWeightWarning.HeaderBrush : (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString("#E7EDF2");
            BasketWeightHeader.BorderBrush = overweight ? BasketWeightWarning.BorderBrush : System.Windows.Media.Brushes.Transparent;
            _viewModel.BasketSubtitleText = basket != null && basket.IsSchematic ? "Some drawings unavailable · layout incomplete" : basket?.LayoutRules != null ? "Calculated stacking layout" : basket != null && basket.IsRecorded ? "Recorded production · Profile outlines" : "Profile outlines · snapshot";
            _viewModel.DetailsText = string.IsNullOrEmpty(basket?.LayoutNotice) ? "Select a profile in the drawing." : basket.LayoutNotice;
            BasketSummary.ToolTip = basket?.LayoutNotice;
            if (basket?.SavedHardware != null)
            {
                _viewModel.BasketSubtitleText = "Calculated profile positions · Current saved basket spacers";
            }
            if (basket?.IsPlanned == true && basket.UseRecordedPieceColors)
            {
                _viewModel.BasketSubtitleText = "Recorded + planned layers";
                _viewModel.DetailsText = "Green: recorded · Blue gaps: capacity reference only (not counted) · Future layers: "
                    + basket.Profiles.Where(profile => !profile.IsRecorded).Sum(profile => (long)profile.Quantity).ToString("N0")
                    + " planned pieces in this basket."
                    + (string.IsNullOrEmpty(basket.LayoutNotice) ? "" : " " + basket.LayoutNotice);
            }
            else if (basket?.IsRecorded == true)
            {
                _viewModel.BasketSubtitleText = "Actual recorded layers";
            }

            if (e != null && basket != null)
            {
                Baskets.ScrollIntoView(basket);
            }

            UpdateDetailsBasketQuantities();
            UpdateEditorActions();
        }

        private void SetQueue(IEnumerable<ProductionOrder> orders)
        {
            var selected = ProductionQueue.SelectedItem as ProductionOrder;
            var previous = ProductionQueue.Items.Cast<ProductionOrder>().Where(order => order.DetailsDraft != null)
                .ToDictionary(order => PreviewEdits.Key(order), order => order.DetailsDraft);
            var items = orders.ToList();
            foreach (var order in items.Where(order => !order.IsSnapshot && displayedLive?.PreviewContext != null))
            {
                ProductionDetailsDraft old;
                order.DetailsDraft = previous.TryGetValue(PreviewEdits.Key(order), out old) && old.IsDirty ? old : CreateDetailsDraft(order, old?.IsExpanded == true);
                if (previewEdits.Any && old != null && !string.IsNullOrEmpty(old.Error))
                {
                    order.DetailsDraft.Error = old.Error;
                }
            }
            applyingQueue = true;
            ProductionQueue.ItemsSource = items;
            ProductionQueue.SelectedItem = items.FirstOrDefault(order => selected != null && order.So == selected.So && order.Die == selected.Die);
            applyingQueue = false;
            _viewModel.QueueCountText = items.Count.ToString();
            UpdateEditorActions();
            UpdateDetailsBasketQuantities();
        }

        private void ChooseProductionOrder(object sender, SelectionChangedEventArgs e)
        {
            if (applyingQueue)
            {
                return;
            }

            var order = ProductionQueue.SelectedItem as ProductionOrder;
            UpdateEditorActions();
            if (order == null)
            {
                return;
            }

            if (order.DetailsDraft != null && !order.IsSnapshot)
            {
                order.DetailsDraft.IsExpanded = true;
            }

            var basket = Baskets.Items.Cast<BasketSnapshot>().FirstOrDefault(item => item.Profiles.Any(profile => profile.So == order.So && profile.Die == order.Die));
            if (basket == null && order.HasRecordedBasket && displayedLive != null)
            {
                SelectLiveView(false);
                basket = Baskets.Items.Cast<BasketSnapshot>().FirstOrDefault(item => item.Number == order.RecordedBasketNumber);
            }
            if (basket != null)
            {
                Baskets.SelectedItem = basket;
            }

            _viewModel.DetailsText = string.Format("SO {0} · Die {1} · {2}", order.So, order.Die,
                order.IsSnapshot ? "Exported snapshot profiles" : string.Format("Required {0:N0} · Stacked {1:N0} · Remaining {2:N0} · {3}", order.Required, order.Stacked, order.Remaining, order.ExcessSummary));
        }

        private void ShowOrderRecordedBasket(object sender, RoutedEventArgs e)
        {
            var order = (sender as FrameworkElement)?.DataContext as ProductionOrder;
            if (displayedLive == null || order?.HasRecordedBasket != true) { return; }
            SelectLiveView(false);
            ProductionQueue.SelectedItem = order;
            Baskets.SelectedItem = Baskets.Items.Cast<BasketSnapshot>().FirstOrDefault(basket => basket.Number == order.RecordedBasketNumber);
        }

        private void ChoosePress(object sender, RoutedEventArgs e)
        {
            PressSelector.SelectedIndex = int.Parse((string)((RadioButton)sender).Tag);
        }
        private void ShowOptions(object sender, RoutedEventArgs e)
        {
            var button = (Button)sender;
            button.ContextMenu.PlacementTarget = button;
            button.ContextMenu.IsOpen = true;
        }
        private void OpenDroppedFile(object sender, DragEventArgs e)
        {
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files != null && files.Length == 1)
            {
                LoadSnapshot(files[0]);
            }
        }

        private int SelectedPress
        {
            get
            {
                return int.Parse((string)((ComboBoxItem)PressSelector.SelectedItem).Tag);
            }
        }

        private async void ToggleLive(object sender, RoutedEventArgs e)
        {
            if (liveSession != null)
            {
                StopLive();
                return;
            }
            await ConnectLiveAsync(true);
        }

        internal async Task ConnectOnStartupAsync()
        {
            SetPlan(new PlanSnapshot { Baskets = new List<BasketSnapshot>() }, "Connecting");
            _viewModel.ModeLabelText = "CONNECTING";
            await ConnectLiveAsync(false);
        }

        private async Task ConnectLiveAsync(bool promptForSettings)
        {
            if (automaticLoginBusy)
            {
                return;
            }

            string filename = ProductionConnectionSettings.FindSettingsFile();
            if (filename == null)
            {
                if (!promptForSettings)
                {
                    ClearLiveViews();
                    SetPlan(new PlanSnapshot { Baskets = new List<BasketSnapshot>() }, "Production settings unavailable");
                    _viewModel.ModeLabelText = "OFFLINE";
                    ApplicationLog.Warning("Application configuration was not found; starting offline.");
                    _viewModel.ConnectionStatusText = "App.config was not found. Use Connect live to select the production settings.";
                    return;
                }
                var dialog = new OpenFileDialog { Filter = "Application configuration (*.config)|*.config|Legacy INI settings (*.ini)|*.ini", CheckFileExists = true };
                if (dialog.ShowDialog(this) != true)
                {
                    return;
                }

                filename = dialog.FileName;
            }
            try
            {
                ApplicationLog.Configure(filename);
                ApplicationLog.Info("Loading production connection settings.");
                liveSettings = ProductionConnectionSettings.Load(filename);
                UseOperatorAlerts(new OperatorAlertService(filename, alert => ApplicationScreenshotCapture.CaptureAlert(alert,
                    SelectedPress == alert.Press ? (FrameworkElement)Content : null)));
                operatorUser = null;
                PressSelector.SelectedIndex = liveSettings.Press - 1;
                liveRepository = new LiveProductionRepository(liveSettings);
                liveSession = new CancellationTokenSource();
                ClearLiveViews();
                lastRefresh = null;
                LiveButton.Content = "Disconnect";
                QueuePanel.Visibility = Visibility.Visible;
                ProductionQueue.ItemsSource = null;
                SetPlan(new PlanSnapshot { Baskets = new List<BasketSnapshot>() }, "Connecting");
                _viewModel.ModeLabelText = "CONNECTING";
                _viewModel.ViewHintText = "Loading recorded baskets and profile drawings…";
                refreshTimer.Interval = TimeSpan.FromSeconds(liveSettings.RefreshSeconds);
                clockTimer.Interval = TimeSpan.FromSeconds(liveSettings.HeaderRefreshSeconds);
                var connectedSession = liveSession;
                if (!await SignInAutomaticallyAsync())
                {
                    return;
                }

                if (operatorUser != null)
                {
                    StartBackgroundProcessing();
                }

                ResumeLiveRefresh();
                await RefreshLiveAsync();
                if (liveSession == connectedSession && operatorUser != null)
                {
                    await ProcessBackgroundAsync();
                }
                else if (liveSession == connectedSession && liveSettings.AutoLoginEnabled)
                {
                    _viewModel.DetailsText = "Automatic sign-in was unavailable. Use Sign in to select an application account.";
                }
            }
            catch (Exception error) { ApplicationLog.Error("Production connection setup failed.", error); StopLive(); _viewModel.ModeLabelText = "OFFLINE"; _viewModel.ConnectionStatusText = "Could not read production settings. Check the selected App.config file."; }
        }

        private async Task<bool> SignInAutomaticallyAsync()
        {
            if (!liveSettings.AutoLoginEnabled)
            {
                return true;
            }

            var context = liveSession;
            var settings = liveSettings;
            var token = context.Token;
            automaticLoginBusy = true;
            UpdateEditorActions();
            _viewModel.ConnectionStatusText = "Signing in the startup operator…";
            try
            {
                var user = await OperatorSession.LoginAutomaticallyAsync(settings.ConnectionString, settings.StartupLoginName, token);
                if (liveSession != context || liveSettings != settings || token.IsCancellationRequested)
                {
                    return false;
                }

                operatorUser = user;
                settings.BindOperator(user.Id);
                ApplicationLog.Info("Startup operator signed in; account ID " + user.Id + ".");
                return true;
            }
            catch (OperationCanceledException) { return false; }
            catch (Exception error)
            {
                ApplicationLog.Warning("Automatic operator sign-in unavailable.", error);
                if (liveSession != context || liveSettings != settings)
                {
                    return false;
                }

                _viewModel.DetailsText = "Automatic sign-in was unavailable. Use Sign in to select an application account.";
                return true;
            }
            finally { automaticLoginBusy = false; UpdateEditorActions(); }
        }

        private async void ChangePress(object sender, SelectionChangedEventArgs e)
        {
            if (Press1Button != null && Press2Button != null)
            {
                Press1Button.IsChecked = PressSelector.SelectedIndex == 0;
                Press2Button.IsChecked = PressSelector.SelectedIndex == 1;
                _viewModel.ActivePressLabelText = "Active · Press " + (PressSelector.SelectedIndex + 1);
            }
            if (liveSession == null || Drawing == null)
            {
                return;
            }

            UpdateAlerts();
            equipmentWindow?.Invalidate("The selected press changed.");
            ovenWindow?.Invalidate("The selected press changed.");
            StopBackgroundProcessing();
            liveSession.Cancel();
            liveSession.Dispose();
            liveSession = new CancellationTokenSource();
            lastRefresh = null;
            ProductionQueue.ItemsSource = null;
            ClearLiveViews();
            SetPlan(new PlanSnapshot { Baskets = new List<BasketSnapshot>() }, "Changing press");
            _viewModel.ModeLabelText = "CONNECTING";
            var changedSession = liveSession;
            await RefreshLiveAsync();
            if (liveSession == changedSession)
            {
                StartBackgroundProcessing();
            }
        }

        private void UpdateRefreshClock()
        {
            _viewModel.ClockLabelText = refreshSchedule.Format(DateTime.UtcNow, liveSession != null, refreshing, automaticLoginBusy);
        }
        private void PauseLiveRefresh()
        {
            refreshTimer.Stop();
            refreshSchedule.Pause();
            UpdateRefreshClock();
        }
        private void ResumeLiveRefresh()
        {
            if (liveSession == null || liveSettings == null || refreshing || previewBusy || savingEdits || settingsEditorOpen || automaticLoginBusy || operatorActionBusy
                || DetailDrafts().Any(draft => draft.IsDirty) || ProductionDetailsPanel.FieldHasFocus())
            {
                PauseLiveRefresh();
                return;
            }
            if (!refreshTimer.IsEnabled)
            {
                refreshTimer.Interval = TimeSpan.FromSeconds(liveSettings.RefreshSeconds);
                refreshSchedule.Start(DateTime.UtcNow, liveSettings.RefreshSeconds);
                refreshTimer.Start();
            }
            UpdateRefreshClock();
        }

        private async void RefreshLive(object sender, RoutedEventArgs e)
        {
            await RefreshLiveAsync();
        }

        private async Task RefreshLiveAsync(bool force = false, bool processProduction = true)
        {
            if (liveSession == null || refreshing || previewBusy || savingEdits || settingsEditorOpen || automaticLoginBusy)
            {
                return;
            }

            if (!force && (DetailDrafts().Any(draft => draft.IsDirty) || ProductionDetailsPanel.FieldHasFocus()))
            {
                PauseLiveRefresh();
                _viewModel.ConnectionStatusText = "Editing order details · Apply, save or discard to resume live refresh.";
                return;
            }
            var session = liveSession;
            int preferenceUser = liveSettings.OperatorId;
            var processing = productionWorker;
            long processingRevision = processing?.Revision ?? 0;
            int press = SelectedPress;
            refreshing = true;
            PauseLiveRefresh();
            RefreshButton.IsEnabled = false;
            UpdateEditorActions();
            _viewModel.ConnectionStatusText = "Refreshing Press " + press + "…";
            try
            {
                if (processProduction && processing != null)
                {
                    await processing.TickAsync();
                    processingRevision = processing.Revision;
                    if (liveSession != session || session.IsCancellationRequested)
                    {
                        return;
                    }
                }
                var result = await liveRepository.LoadAsync(press, session.Token, previewEdits);
                if (liveSession != session || session.IsCancellationRequested || liveSettings.OperatorId != preferenceUser)
                {
                    return;
                }

                if (operatorUser != null && !result.HasPreviewEdits)
                {
                    await CheckDestinationAsync(liveSettings, operatorUser, press, result, session.Token, true);
                    if (liveSession != session || session.IsCancellationRequested)
                    {
                        return;
                    }
                }
                ApplicationLog.Info("Production refresh completed; Press " + press + "; scheduled orders " + result.Orders.Count + ".");
                DisplayLiveResult(result, liveSettings.EnvironmentLabel + " · Press " + press, liveSettings.RefreshSeconds);
                alerts?.Resolve("database", press);
                if (!result.HasPreviewEdits)
                {
                    alerts?.ReplaceScope("layout/", press, LiveOperatorAlerts.Build(result));
                }

                saveNeedsRefresh = false;
                lastRefresh = result.RefreshedAt;
                if (productionWorker == processing)
                {
                    processing?.AcknowledgeRefresh(processingRevision);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (liveSession != session)
                {
                    return;
                }

                var sql = error as SqlException;
                // Never put raw provider messages or connection strings in the UI.
                string reason = sql == null ? "data could not be loaded" : "database error " + sql.Number;
                _viewModel.ConnectionStatusText = (saveNeedsRefresh ? "Edits saved · Awaiting refresh" : lastRefresh.HasValue ? "STALE · Last update " + lastRefresh.Value.ToString("HH:mm:ss") : "Not connected") + " · " + reason + " · Retrying automatically";
                ConnectionStatus.Foreground = System.Windows.Media.Brushes.DarkRed;
                ApplicationLog.Error("Production refresh failed; Press " + press + ".", error);
                alerts?.Report("database", "Error", press, "Production refresh failed · " + reason + ". Displayed data may be stale; retrying automatically.");
            }
            finally
            {
                refreshing = false;
                RefreshButton.IsEnabled = liveSession != null;
                UpdateEditorActions();
                if (liveSession != null && liveSession != session)
                {
                    _ = Dispatcher.BeginInvoke(new Action(async () => await RefreshLiveAsync()));
                }
                else
                {
                    ResumeLiveRefresh();
                }
            }
        }

        internal void DisplayLiveResult(LiveProductionData result, string source, int refreshSeconds)
        {
            var previousCurrent = displayedLive?.Orders.FirstOrDefault(order => order.IsCurrentJob);
            var current = result.Orders.FirstOrDefault(order => order.IsCurrentJob);
            bool showCompletedCurrent = current != null && current.Remaining == 0 && current.HasRecordedBasket
                && (previousCurrent == null || previousCurrent.So != current.So || previousCurrent.Die != current.Die || previousCurrent.Remaining > 0);
            displayedRefreshSeconds = refreshSeconds;
            QueuePanel.Visibility = Visibility.Visible;
            displayedLive = result;
            liveSource = source;
            if (showCompletedCurrent)
            {
                FutureViewButton.IsChecked = false;
                RecordedViewButton.IsChecked = true;
            }
            FutureViewButton.IsEnabled = true;
            RecordedViewButton.IsEnabled = true;
            ShowLiveContent();
            if (showCompletedCurrent)
            {
                ProductionQueue.SelectedItem = current;
                Baskets.SelectedItem = result.RecordedBaskets.Baskets.FirstOrDefault(basket => basket.Number == current.RecordedBasketNumber);
            }
            _viewModel.ModeLabelText = result.HasPreviewEdits ? "LOCAL PREVIEW" : "LIVE DATA";
            _viewModel.ConnectionStatusText = string.Format("Updated {0:HH:mm:ss} · {1} scheduled orders · Every {2}s", result.RefreshedAt, result.Orders.Count, refreshSeconds);
            if (result.Future != null && result.Future.UnplannedPieces > 0)
            {
                _viewModel.ConnectionStatusText += " · " + result.Future.UnplannedPieces.ToString("N0") + " unscheduled pieces";
            }

            if (result.HasPreviewEdits)
            {
                _viewModel.ConnectionStatusText += " · Local preview edits · Not saved";
            }

            ConnectionStatus.Foreground = result.Future != null && result.Future.UnplannedPieces > 0 ? System.Windows.Media.Brushes.DarkOrange : System.Windows.Media.Brushes.DarkGreen;
        }

        private void ClearLiveViews()
        {
            previewCalculation?.Cancel();
            previewEdits = new PreviewEdits();
            saveNeedsRefresh = false;
            displayedLive = null;
            _destinationHold = null;
            _destinationPromptKey = "";
            FutureViewButton.IsEnabled = false;
            RecordedViewButton.IsEnabled = false;
            FutureViewButton.IsChecked = true;
            UpdateEditorActions();
        }
        private void ChangeBasketView(object sender, RoutedEventArgs e)
        {
            ShowLiveContent();
        }
        internal void SelectLiveView(bool future)
        {
            FutureViewButton.IsChecked = future;
            RecordedViewButton.IsChecked = !future;
            ShowLiveContent();
        }
        private void ShowLiveContent()
        {
            if (displayedLive == null)
            {
                return;
            }

            bool offline = liveSession == null && _viewModel.ModeLabelText.StartsWith("OFFLINE");
            bool future = FutureViewButton.IsChecked == true && displayedLive.Future != null;
            applyingLiveContent = true;
            try
            {
                SetPlan(future ? displayedLive.Future.Plan : displayedLive.RecordedBaskets, liveSource);
            }
            finally { applyingLiveContent = false; }
            SetQueue(displayedLive.Orders);
            _viewModel.QueueSubtitleText = "Current and scheduled production · Press " + SelectedPress;
            _viewModel.ModeLabelText = offline ? (displayedLive.HasPreviewEdits ? "OFFLINE PREVIEW" : "OFFLINE")
                : displayedLive.HasPreviewEdits ? "LOCAL PREVIEW" : "LIVE DATA";
            _viewModel.ViewHintText = future ? "Calculated stacking plan · " + (string.IsNullOrEmpty(displayedLive.Future.Notice) ? "Nesting, comb and basket weight limits applied" : displayedLive.Future.Notice)
                : displayedLive.DrawingSummary + " · Calculated layout · Labels: drawn (recorded) pieces";
            ViewHint.ToolTip = _viewModel.ViewHintText;
            if (future && !string.IsNullOrEmpty(displayedLive.Future.Notice))
            {
                _viewModel.DetailsText = displayedLive.Future.Notice;
            }

            if (displayedLive.HasPreviewEdits)
            {
                _viewModel.ViewHintText += future ? " · Local edits are not saved" : " · Recorded view uses production settings";
            }

            if (displayedLive.PreviewContext?.HardwareNotice != null)
            {
                _viewModel.ViewHintText += " · " + displayedLive.PreviewContext.HardwareNotice;
            }

            ViewHint.ToolTip = _viewModel.ViewHintText;
            UpdateEditorActions();
        }

        private void UpdateEditorActions()
        {
            ovenWindow?.UpdatePermissions();
            if (EditProfileMenuItem == null)
            {
                return;
            }

            bool ready = displayedLive?.PreviewContext != null && liveRepository != null && !refreshing && !previewBusy && !savingEdits && !saveNeedsRefresh && !operatorActionBusy;
            EditProfileMenuItem.IsEnabled = ready && ProductionQueue.SelectedItem is ProductionOrder && (operatorUser == null || operatorUser.Has(OperatorRole.Office));
            ResetPreviewMenuItem.IsEnabled = ready && (previewEdits.Any || DetailDrafts().Any(draft => draft.IsDirty));
            SaveEditsMenuItem.IsEnabled = ready && liveSession != null && previewEdits.Any && operatorUser?.Has(OperatorRole.Office) == true;
            bool unappliedProfiles = DetailDrafts().Any(draft => draft.ProfileDirty);
            EditProfileMenuItem.IsEnabled &= !unappliedProfiles;
            SaveEditsMenuItem.IsEnabled &= !unappliedProfiles;
            OperatorSignInButton.IsEnabled = liveSession != null && !refreshing && !previewBusy && !savingEdits && !automaticLoginBusy;
            Press1Button.IsEnabled = Press2Button.IsEnabled = !automaticLoginBusy;
            OperatorSignInButton.Content = operatorUser == null ? "Sign in" : "Sign out";
            ManageQueueMenuItem.IsEnabled = ready && liveSession != null && operatorUser != null;
            ManageQueueMenuItem.IsEnabled &= !DetailDrafts().Any(draft => draft.IsDirty);
            bool actionsReady = ready && liveSession != null && operatorUser != null && !previewEdits.Any && !DetailDrafts().Any(draft => draft.IsDirty);
            OperatorActionsMenu.IsEnabled = actionsReady;
            var selected = (ProductionQueue.SelectedItem as ProductionOrder)?.QueueSource;
            MoveEarlierItem.IsEnabled = MoveLaterItem.IsEnabled = selected?.Status == 0;
            MarkNextItem.IsEnabled = selected?.Status == 0 && selected.InBaskets == 0;
            DeleteOrderItem.IsEnabled = ProductionQueueStore.CanDelete(selected);
            BasketOperationsMenuItem.IsEnabled = ready && liveSession != null && operatorUser?.Has(OperatorRole.Stacker) == true && (Drawing.Basket != null || _destinationHold?.RequiredBasketNumber > 0)
                && !previewEdits.Any && !DetailDrafts().Any(draft => draft.IsDirty);
            BasketOperationsMenuItem.ToolTip = "Sign in with Stacker permission and save or reset pending edits to manage the physical basket.";
            _viewModel.OperatorLabelText = operatorUser == null ? "User · Not signed in" : "User · " + operatorUser.Name;
            foreach (var draft in DetailDrafts())
            {
                draft.SetPermissions(operatorUser, ready, liveSession != null);
            }

            SaveEditsMenuItem.ToolTip = "Save all pending profile settings and placement flags to the connected production database.";
            EditProfileMenuItem.ToolTip = ready ? "Select a production card or profile, then edit its preview."
                : "Connect live to edit a calculated production preview.";
        }

        internal void AttachPreviewRepository(LiveProductionRepository repository)
        {
            liveRepository = repository;
            UpdateEditorActions();
        }

        private List<ProductionDetailsDraft> DetailDrafts()
        {
            return ProductionQueue?.Items.Cast<ProductionOrder>().Where(order => order.DetailsDraft != null).Select(order => order.DetailsDraft).ToList() ?? new List<ProductionDetailsDraft>();
        }

        private ProductionDetailsDraft CreateDetailsDraft(ProductionOrder order, bool expanded)
        {
            ProfilePreviewSettings profile;
            if (!previewEdits.Profiles.TryGetValue(order.Die, out profile))
            {
                if (displayedLive?.PreviewContext == null || !displayedLive.PreviewContext.Metadata.TryGetValue(order.Die, out profile))
                {
                    profile = new ProfilePreviewSettings();
                }

                profile = profile.Copy();
                profile.AutomaticSpacers = !profile.Spacers.Any(value => value);
            }
            var draft = new ProductionDetailsDraft(order, profile) { IsExpanded = expanded, TemperChoices = displayedLive.PreviewContext.TemperChoices ?? new List<string> { order.Temper ?? "" } };
            draft.Edited += DetailsDraftEdited;
            return draft;
        }
        private void DetailsDraftEdited(object sender, EventArgs e)
        {
            if (!DetailDrafts().Contains(sender as ProductionDetailsDraft))
            {
                return;
            }

            if (DetailDrafts().Any(draft => draft.IsDirty))
            {
                PauseLiveRefresh();
                _viewModel.ConnectionStatusText = liveSession != null && operatorUser != null ? "Editing order details · Leave the text fields or press Enter to save automatically." : "Typing in order details · Apply or discard the local preview to resume refresh.";
            }
            else if (liveSession != null && !savingEdits && !previewBusy)
            {
                ResumeLiveRefresh();
            }

            UpdateEditorActions();
        }
        internal void DetailsFocusChanged()
        {
            if (ProductionDetailsPanel.FieldHasFocus())
            {
                PauseLiveRefresh();
            }
            else if (liveSession != null && !DetailDrafts().Any(draft => draft.IsDirty) && !savingEdits && !previewBusy)
            {
                ResumeLiveRefresh();
            }
        }
        private void UpdateDetailsBasketQuantities()
        {
            var basket = Drawing?.Basket;
            foreach (var draft in DetailDrafts())
            {
                long quantity = 0;
                if (basket?.IsRecorded == true)
                {
                    quantity = basket.Profiles.Where(profile => profile.So == draft.Order.So && profile.Die == draft.Order.Die && profile.IsRecorded).Sum(profile => (long)profile.Quantity);
                }
                else if (basket != null && displayedLive?.PreviewContext != null)
                {
                    int id = basket.SourceBasketId > 0 ? basket.SourceBasketId : basket.ReportedBasketId;
                    var records = displayedLive.PreviewContext.LabelRows ?? displayedLive.PreviewContext.Layers;
                    if (id > 0 && records != null)
                    {
                        quantity = records.Where(row => row.Basket == id && row.So == draft.Order.So && row.Die == draft.Order.Die).Sum(row => (long)Math.Max(0, row.Quantity));
                    }
                }
                draft.CurrentBasketText = quantity.ToString(System.Globalization.CultureInfo.CurrentCulture);
                draft.BasketCaption = basket == null ? "Select a basket · Recorded quantity" : basket.DrawingTitle + " · Recorded quantity";
            }
        }
        internal void DiscardDetailsTyping(ProductionDetailsDraft draft)
        {
            var order = ProductionQueue.Items.Cast<ProductionOrder>().FirstOrDefault(value => value.DetailsDraft == draft);
            if (order == null)
            {
                return;
            }

            draft.Edited -= DetailsDraftEdited;
            order.DetailsDraft = CreateDetailsDraft(order, draft.IsExpanded);
            UpdateDetailsBasketQuantities();
            UpdateEditorActions();
            if (liveSession != null && !DetailDrafts().Any(value => value.IsDirty))
            {
                ResumeLiveRefresh();
            }
        }
        internal async Task<bool> ApplyDetailsProfileAsync(ProductionDetailsDraft draft)
        {
            if (!draft.CanEditProfile || displayedLive?.PreviewContext == null)
            {
                return false;
            }

            ProfilePreviewSettings profile;
            OrderPreviewSettings flags;
            if (!draft.ReadProfile(out profile, out flags))
            {
                return false;
            }

            try
            {
                var proposed = previewEdits.With(draft.Order, profile, flags, displayedLive.PreviewContext);
                bool applied = await ApplyPreviewAsync(proposed);
                if (applied)
                {
                    draft.ProfileApplied();
                    draft.Error = "";
                }
                else
                {
                    draft.Error = "Profile preview was not applied. " + _viewModel.DetailsText;
                }

                return applied;
            }
            catch (Exception error) { draft.Error = error is System.IO.InvalidDataException ? error.Message : "Profile preview could not be applied. Your typed values are retained."; return false; }
        }
        internal async Task<bool> SaveDetailsProductionAsync(ProductionDetailsDraft draft)
        {
            if (liveSession == null || liveSettings == null || operatorUser == null || refreshing || previewBusy || savingEdits || saveNeedsRefresh || !draft.CanSaveProduction)
            {
                draft.Error = "Connect and sign in with the required permissions to save production values.";
                return false;
            }
            if (DetailDrafts().Any(value => value.ProfileDirty) || previewEdits.Any)
            {
                draft.Error = "Apply and save, or discard, the profile changes before saving production values.";
                return false;
            }
            if (!draft.ProductionDirty)
            {
                draft.Error = "No production values have changed.";
                return false;
            }
            QueueProductionRow desired;
            if (!draft.ReadProduction(out desired))
            {
                return false;
            }

            try
            {
                _services.CreateProductionController(liveSettings, operatorUser).Validate(draft.OriginalProduction, desired);
            }
            catch (Exception error) { draft.Error = error.Message; return false; }
            savingEdits = true;
            PauseLiveRefresh();
            IsEnabled = false;
            UpdateEditorActions();
            bool committed = false;
            try
            {
                await _services.CreateProductionController(liveSettings, operatorUser).SaveAsync(draft.OriginalProduction, desired, null, liveSession.Token);
                alerts?.Resolve("save", SelectedPress);
                committed = true;
                saveNeedsRefresh = true;
                draft.ProductionSaved();
                draft.Error = "Production values saved.";
                _viewModel.ModeLabelText = "SAVED · REFRESH PENDING";
            }
            catch (UnauthorizedAccessException error) { operatorUser = null; draft.Error = error.Message + " Sign in again; typed values are retained."; }
            catch (EditConflictException error) { draft.Error = error.Message + " Typed values are retained."; }
            catch (Exception) { alerts?.Report("save", "Error", SelectedPress, "An operator database save could not be confirmed. Refresh and inspect saved values before retrying."); draft.Error = "Save could not be confirmed. Typed values are retained. Discard typing and refresh before retrying."; }
            finally { savingEdits = false; IsEnabled = true; UpdateEditorActions(); }
            if (committed)
            {
                await RefreshLiveAsync(true);
            }

            if (liveSession != null && !DetailDrafts().Any(value => value.IsDirty))
            {
                ResumeLiveRefresh();
            }

            return committed;
        }

        internal async Task<bool> CommitDetailsOnEditAsync(ProductionDetailsDraft draft)
        {
            if (draft == null || !draft.IsDirty || draft.AutomaticSaveBlocked || liveSession == null || operatorUser == null || liveSettings == null
                || refreshing || previewBusy || savingEdits || saveNeedsRefresh || settingsEditorOpen || !DetailDrafts().Contains(draft))
            {
                return false;
            }

            if (previewEdits.Any)
            {
                draft.Error = "Save or reset the existing profile preview before automatically saving inline changes.";
                return false;
            }
            QueueProductionRow desired;
            DatabaseEditBatch batch;
            try
            {
                if (!draft.ReadLiveEdit(displayedLive.PreviewContext, SelectedPress, out desired, out batch))
                {
                    return false;
                }

                _services.CreateProductionController(liveSettings, operatorUser).Validate(draft.OriginalProduction, desired);
            }
            catch (Exception error) { draft.Error = error is System.IO.InvalidDataException || error is UnauthorizedAccessException ? error.Message : "The edited values could not be validated."; return false; }
            bool committed = false;
            savingEdits = true;
            PauseLiveRefresh();
            IsEnabled = false;
            UpdateEditorActions();
            try
            {
                await _services.CreateProductionController(liveSettings, operatorUser).SaveAsync(draft.OriginalProduction, desired, batch, liveSession.Token);
                draft.ProfileApplied();
                draft.ProductionSaved();
                draft.Error = "Changes saved.";
                alerts?.Resolve("save", SelectedPress);
                saveNeedsRefresh = true;
                committed = true;
            }
            catch (UnauthorizedAccessException error) { draft.AutomaticSaveBlocked = true; operatorUser = null; draft.Error = error.Message + " Sign in again; edited values are retained."; }
            catch (EditConflictException error) { draft.AutomaticSaveBlocked = true; draft.Error = error.Message + " Edited values are retained. Discard and refresh before retrying."; }
            catch (Exception)
            {
                draft.AutomaticSaveBlocked = true;
                draft.Error = "Save could not be confirmed. Edited values are retained; inspect saved data before retrying.";
                alerts?.Report("save", "Error", SelectedPress, "An inline operator edit could not be confirmed. Inspect saved values before retrying.");
            }
            finally { savingEdits = false; IsEnabled = true; UpdateEditorActions(); }
            if (committed)
            {
                await RefreshLiveAsync(true);
            }

            if (liveSession != null && !DetailDrafts().Any(value => value.IsDirty))
            {
                ResumeLiveRefresh();
            }

            return committed;
        }

        internal ProfileEditorWindow CreateProfileEditor(ProductionOrder order)
        {
            ProfilePreviewSettings profile;
            if (!previewEdits.Profiles.TryGetValue(order.Die, out profile))
            {
                if (!displayedLive.PreviewContext.Metadata.TryGetValue(order.Die, out profile))
                {
                    profile = new ProfilePreviewSettings();
                }

                profile = profile.Copy();
                profile.AutomaticSpacers = !profile.Spacers.Any(value => value);
            }
            return new ProfileEditorWindow(order, profile);
        }

        private async void EditSelectedProfile(object sender, RoutedEventArgs e)
        {
            var order = ProductionQueue.SelectedItem as ProductionOrder;
            if (order == null || displayedLive?.PreviewContext == null || refreshing || previewBusy || savingEdits || saveNeedsRefresh)
            {
                return;
            }

            PauseLiveRefresh();
            try
            {
                var dialog = CreateProfileEditor(order);
                dialog.Owner = this;
                if (dialog.ShowDialog() == true)
                {
                    await ApplyPreviewAsync(previewEdits.With(order, dialog.Profile, dialog.Flags, displayedLive.PreviewContext));
                }
            }
            finally
            {
                if (liveSession != null)
                {
                    ResumeLiveRefresh();
                }
            }
        }

        private async void ResetPreviewEdits(object sender, RoutedEventArgs e)
        {
            foreach (var order in ProductionQueue.Items.Cast<ProductionOrder>().Where(order => order.DetailsDraft != null))
            {
                order.DetailsDraft = CreateDetailsDraft(order, order.DetailsDraft.IsExpanded);
            }

            await ApplyPreviewAsync(new PreviewEdits());
        }

        internal async Task<bool> ApplyPreviewAsync(PreviewEdits proposed)
        {
            if (displayedLive?.PreviewContext == null || liveRepository == null || refreshing || previewBusy || savingEdits || saveNeedsRefresh)
            {
                return false;
            }

            var context = displayedLive.PreviewContext;
            var repository = liveRepository;
            var calculation = new CancellationTokenSource();
            previewCalculation = calculation;
            previewBusy = true;
            PauseLiveRefresh();
            RefreshButton.IsEnabled = false;
            UpdateEditorActions();
            _viewModel.ConnectionStatusText = "Recalculating local preview…";
            bool offline = _viewModel.ModeLabelText.StartsWith("OFFLINE");
            try
            {
                var result = await repository.RecalculateAsync(context, proposed, calculation.Token);
                if (calculation.IsCancellationRequested || displayedLive?.PreviewContext != context || liveRepository != repository)
                {
                    return false;
                }

                offline = offline || (liveSession == null && _viewModel.ModeLabelText.StartsWith("OFFLINE"));
                previewEdits = proposed;
                FutureViewButton.IsChecked = true;
                RecordedViewButton.IsChecked = false;
                DisplayLiveResult(result, liveSource, displayedRefreshSeconds);
                if (ProductionQueue.SelectedItem != null)
                {
                    ChooseProductionOrder(ProductionQueue, null);
                }

                if (offline)
                {
                    _viewModel.ModeLabelText = proposed.Any ? "OFFLINE PREVIEW" : "OFFLINE";
                    _viewModel.ConnectionStatusText += " · Disconnected";
                }
                return true;
            }
            catch (OperationCanceledException) { return false; }
            catch (Exception error)
            {
                if (displayedLive?.PreviewContext == context)
                {
                    _viewModel.DetailsText = error is System.IO.InvalidDataException ? error.Message : "The preview could not be recalculated. The previous plan and edits are retained.";
                    _viewModel.ConnectionStatusText = "Preview was not applied · Previous plan retained";
                    ConnectionStatus.Foreground = System.Windows.Media.Brushes.DarkRed;
                }
                return false;
            }
            finally
            {
                if (previewCalculation == calculation)
                {
                    previewCalculation = null;
                }

                calculation.Dispose();
                previewBusy = false;
                RefreshButton.IsEnabled = liveSession != null;
                UpdateEditorActions();
                if (liveSession != null)
                {
                    ResumeLiveRefresh();
                }
            }
        }

        private async void SaveProductionEdits(object sender, RoutedEventArgs e)
        {
            if (liveSession == null || liveSettings == null || !previewEdits.Any || refreshing || previewBusy || savingEdits || saveNeedsRefresh)
            {
                return;
            }

            if (DetailDrafts().Any(draft => draft.ProfileDirty))
            {
                _viewModel.DetailsText = "Apply or discard typed profile changes before saving.";
                return;
            }
            if (operatorUser?.Has(OperatorRole.Office) != true)
            {
                _viewModel.DetailsText = "Sign in with Office permissions to save profile settings.";
                return;
            }
            DatabaseEditBatch batch;
            try
            {
                batch = DatabaseEditBatch.Create(previewEdits, SelectedPress);
            }
            catch (System.IO.InvalidDataException error) { _viewModel.DetailsText = error.Message; foreach (var draft in DetailDrafts()) { draft.Error = error.Message; } return; }
            savingEdits = true;
            PauseLiveRefresh();
            UpdateEditorActions();
            RefreshButton.IsEnabled = false;
            Press1Button.IsEnabled = false;
            Press2Button.IsEnabled = false;
            LiveButton.IsEnabled = false;
            // Keep press/source fixed until the save and commit have completed.
            IsEnabled = false;
            _viewModel.ConnectionStatusText = "Saving " + batch.Profiles.Count + " profile settings and " + batch.Orders.Count + " production placement changes…";
            bool committed = false;
            try
            {
                await _services.CreateProfileEditController(liveSettings, operatorUser).SaveAsync(batch, liveSession.Token);
                committed = true;
                previewEdits = new PreviewEdits();
                saveNeedsRefresh = true;
                _viewModel.ModeLabelText = "SAVED · REFRESH PENDING";
                _viewModel.ConnectionStatusText = "Edits saved · Refreshing production data…";
            }
            catch (EditConflictException error)
            {
                _viewModel.DetailsText = error.Message;
                foreach (var draft in DetailDrafts())
                {
                    draft.Error = error.Message;
                }

                _viewModel.ConnectionStatusText = "Save conflict · Edits retained · Reset and reopen after refreshing";
                ConnectionStatus.Foreground = System.Windows.Media.Brushes.DarkRed;
            }
            catch (UnauthorizedAccessException error)
            {
                operatorUser = null;
                _viewModel.DetailsText = error.Message + " Sign in again before retrying; edits are retained.";
                foreach (var draft in DetailDrafts())
                {
                    draft.Error = _viewModel.DetailsText;
                }

                _viewModel.ConnectionStatusText = "Save blocked · Sign in again · Edits retained";
                ConnectionStatus.Foreground = System.Windows.Media.Brushes.DarkRed;
            }
            catch (Exception error)
            {
                var sql = error as SqlException;
                alerts?.Report("save", "Error", SelectedPress, "An operator database save could not be confirmed. Refresh and inspect saved values before retrying.");
                _viewModel.DetailsText = "Save could not be confirmed. Edits are retained. Refresh or retry; repeated saves check the desired values before updating.";
                foreach (var draft in DetailDrafts())
                {
                    draft.Error = _viewModel.DetailsText;
                }

                _viewModel.ConnectionStatusText = "Save not confirmed" + (sql == null ? "" : " · Database error " + sql.Number) + " · Edits retained";
                ConnectionStatus.Foreground = System.Windows.Media.Brushes.DarkRed;
            }
            finally
            {
                savingEdits = false;
                IsEnabled = true;
                RefreshButton.IsEnabled = liveSession != null;
                Press1Button.IsEnabled = true;
                Press2Button.IsEnabled = true;
                LiveButton.IsEnabled = true;
                UpdateEditorActions();
            }
            if (committed)
            {
                alerts?.Resolve("save", SelectedPress);
                await RefreshLiveAsync(true);
                if (!saveNeedsRefresh)
                {
                    _viewModel.ConnectionStatusText += " · Edits saved";
                }
            }
            if (liveSession != null)
            {
                ResumeLiveRefresh();
            }
        }

        private async void SignInOperator(object sender, RoutedEventArgs e)
        {
            if (liveSession == null || liveSettings == null || refreshing || previewBusy || savingEdits || automaticLoginBusy)
            {
                return;
            }

            if (operatorUser != null)
            {
                equipmentWindow?.Invalidate("The operator signed out.");
                StopBackgroundProcessing();
                operatorUser = null;
                liveSettings.BindOperator(0);
                UpdateEditorActions();
                await RefreshLiveAsync();
                return;
            }
            PauseLiveRefresh();
            try
            {
                var dialog = new LoginWindow(liveSettings.ConnectionString) { Owner = this };
                if (dialog.ShowDialog() == true)
                {
                    equipmentWindow?.Invalidate("The operator changed.");
                    operatorUser = dialog.Session;
                    liveSettings.BindOperator(operatorUser.Id);
                    StartBackgroundProcessing();
                    await ProcessBackgroundAsync();
                    await RefreshLiveAsync();
                }
                UpdateEditorActions();
            }
            finally
            {
                if (liveSession != null)
                {
                    ResumeLiveRefresh();
                }
            }
            await Task.CompletedTask;
        }
        private async void ManageProductionQueue(object sender, RoutedEventArgs e)
        {
            if (operatorUser == null || liveSession == null || refreshing || previewBusy || savingEdits || saveNeedsRefresh)
            {
                return;
            }

            if (previewEdits.Any)
            {
                _viewModel.DetailsText = "Save or reset the pending preview edits before managing the production queue.";
                return;
            }
            if (DetailDrafts().Any(draft => draft.IsDirty))
            {
                _viewModel.DetailsText = "Apply, save or discard typed details before managing the production queue.";
                return;
            }
            PauseLiveRefresh();
            try
            {
                var dialog = new ProductionQueueWindow(liveSettings.ConnectionString, operatorUser, SelectedPress, liveSettings.TemperConnectionString) { Owner = this };
                AttachDatabaseAlerts(dialog, "Production queue", SelectedPress);
                dialog.ShowDialog();
                if (dialog.Changed)
                {
                    await RefreshLiveAsync();
                }
            }
            finally
            {
                if (liveSession != null)
                {
                    ResumeLiveRefresh();
                }
            }
        }

        private async void OpenBasketOperations(object sender, RoutedEventArgs e)
        {
            if (liveSession == null || liveSettings == null || operatorUser?.Has(OperatorRole.Stacker) != true || displayedLive == null || (Drawing.Basket == null && !(_destinationHold?.RequiredBasketNumber > 0)) || refreshing || previewBusy || savingEdits || saveNeedsRefresh)
            {
                return;
            }

            if (previewEdits.Any || DetailDrafts().Any(draft => draft.IsDirty))
            {
                _viewModel.DetailsText = "Save, apply or discard pending edits before opening basket operations.";
                return;
            }
            PauseLiveRefresh();
            try
            {
                var store = new BasketOperationsStore(liveSettings.ConnectionString, liveSettings.TemperConnectionString, operatorUser);
                var readyPlan = DestinationChangeStore.ReadyPlan(displayedLive, _destinationHold, Drawing.Basket);
                var readyOrders = _destinationHold?.RequiredBasketNumber > 0 ? await store.LoadReadyOrderReferencesAsync(SelectedPress) : displayedLive.Orders;
                var dialog = new BasketOperationsWindow(store, readyPlan, readyOrders, liveSettings.LayoutForPress(SelectedPress), SelectedPress) { Owner = this };
                AttachDatabaseAlerts(dialog, "Basket operations", SelectedPress);
                dialog.ShowDialog();
                if (dialog.Changed)
                {
                    await RefreshLiveAsync(true);
                }
            }
            catch (Exception error) { _viewModel.DetailsText = error is System.IO.InvalidDataException || error is UnauthorizedAccessException ? error.Message : "Basket operations could not be opened. Check the crane database connection and access permissions."; }
            finally
            {
                UpdateEditorActions();
                if (liveSession != null)
                {
                    ResumeLiveRefresh();
                }
            }
        }

        private async void RunOperatorMenuAction(object sender, RoutedEventArgs args)
        {
            if (sender is FrameworkElement item && Enum.TryParse((string)item.Tag, out OperatorAction action))
            {
                await ExecuteOperatorAction(action);
            }
        }
        private async Task ExecuteOperatorAction(OperatorAction action)
        {
            if (action == OperatorAction.Help || action == OperatorAction.About)
            {
                OperatorHelpWindow.ShowFor(this, action == OperatorAction.About);
                return;
            }
            if (action == OperatorAction.Refresh)
            {
                await RefreshLiveAsync();
                return;
            }
            if (action == OperatorAction.Settings)
            {
                OpenPlanningSettings(this, null);
                return;
            }
            if (action == OperatorAction.Ovens)
            {
                OpenOvenPlanning(this, null);
                return;
            }
            if (action == OperatorAction.Equipment)
            {
                OpenStackerEquipment(this, null);
                return;
            }
            if (operatorActionBusy || refreshing || savingEdits || previewBusy || settingsEditorOpen)
            {
                _viewModel.DetailsText = "Finish the current operation before changing production.";
                return;
            }
            if (liveSession == null || liveSettings == null || operatorUser == null || displayedLive == null || saveNeedsRefresh)
            {
                _viewModel.DetailsText = "Connect live, sign in and refresh before changing production.";
                return;
            }
            if (previewEdits.Any || DetailDrafts().Any(draft => draft.IsDirty))
            {
                _viewModel.DetailsText = "Save/reset pending edits before changing production.";
                return;
            }
            var context = liveSession;
            var settings = liveSettings;
            var user = operatorUser;
            int press = SelectedPress;
            var rows = ProductionQueue.Items.Cast<ProductionOrder>().ToList();
            var selection = ProductionQueue.SelectedItem as ProductionOrder;
            var expected = selection?.QueueSource?.Copy();
            string outcome = null;
            bool attempted = false;
            operatorActionBusy = true;
            UpdateEditorActions();
            try
            {
                int die = 0;
                QueueProductionRow source = null, target = null;
                if (action == OperatorAction.Virtual)
                {
                    var dialog = new VirtualProductionWindow(press) { Owner = this };
                    if (dialog.ShowDialog() != true)
                    {
                        return;
                    }

                    die = dialog.Die;
                }
                else
                {
                    if (expected == null || expected.Press != press || selection.IsSnapshot)
                    {
                        _viewModel.DetailsText = "Select a live production order first.";
                        return;
                    }
                    if (action == OperatorAction.Delete)
                    {
                        if (!ProductionQueueStore.CanDelete(expected))
                        {
                            _viewModel.DetailsText = "Only initial/scheduled orders with zero basket quantity can be deleted.";
                            return;
                        }
                        if (!OperatorDialogs.ConfirmDeletion(this, expected))
                        {
                            return;
                        }
                    }
                    else if (action == OperatorAction.Next)
                    {
                        if (expected.Status != 0 || expected.InBaskets != 0)
                        {
                            _viewModel.DetailsText = "Mark as next requires a scheduled order with no quantity in baskets.";
                            return;
                        }
                        if (MessageBox.Show(this, "Make " + expected.So + " (die " + expected.Die + ") the next unstarted job?\nIts double-length and next-layer/next-basket flags will reset.", "Mark production as next", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                        {
                            return;
                        }
                    }
                    else
                    {
                        int index = rows.IndexOf(selection);
                        int adjacent = index + (action == OperatorAction.Earlier ? -1 : 1);
                        if (expected.Status != 0 || adjacent < 0 || adjacent >= rows.Count || rows[adjacent].QueueSource?.Status != 0)
                        {
                            _viewModel.DetailsText = "There is no adjacent scheduled order in that direction.";
                            return;
                        }
                        source = action == OperatorAction.Earlier ? expected : rows[adjacent].QueueSource.Copy();
                        target = action == OperatorAction.Earlier ? rows[adjacent].QueueSource.Copy() : expected;
                    }
                }
                if (liveSession != context || liveSettings != settings || operatorUser != user || SelectedPress != press)
                {
                    _viewModel.DetailsText = "The production context changed. Refresh before trying again.";
                    return;
                }
                PauseLiveRefresh();
                savingEdits = true;
                IsEnabled = false;
                attempted = true;
                var store = new ProductionQueueStore(settings.ConnectionString, user);
                if (action == OperatorAction.Delete)
                {
                    outcome = await ProductionDeletion.DeleteAsync(store, user, expected);
                }
                else if (action == OperatorAction.Virtual)
                {
                    await store.CreateVirtualAsync(press, die);
                    outcome = "Virtual production created for die " + die + ".";
                }
                else if (action == OperatorAction.Next)
                {
                    await store.MoveBeforeAsync(expected, null, true);
                    outcome = "Production order marked as next.";
                }
                else
                {
                    await store.MoveBeforeAsync(source, target, false);
                    outcome = "Production order moved " + (action == OperatorAction.Earlier ? "earlier." : "later.");
                }
                alerts?.Resolve("operator/Production queue", press);
            }
            catch (Exception error)
            {
                outcome = error is EditConflictException || error is UnauthorizedAccessException || error is System.IO.InvalidDataException ? error.Message : "The production change could not be confirmed. Inspect the refreshed queue before trying again.";
                if (!(error is EditConflictException) && !(error is UnauthorizedAccessException) && !(error is System.IO.InvalidDataException))
                {
                    saveNeedsRefresh = true;
                    alerts?.Report("operator/Production queue", "Error", press, "A production queue change could not be confirmed. Inspect the refreshed saved queue before retrying.");
                }
            }
            finally
            {
                savingEdits = false;
                IsEnabled = true;
                try
                {
                    if (attempted && liveSession == context)
                    {
                        await RefreshLiveAsync(true);
                        if (selection != null && action != OperatorAction.Delete)
                        {
                            ProductionQueue.SelectedItem = ProductionQueue.Items.Cast<ProductionOrder>().FirstOrDefault(order => order.Id == selection.Id);
                        }

                        if (outcome != null)
                        {
                            _viewModel.DetailsText = outcome + (saveNeedsRefresh ? " Refresh is still required." : "");
                        }
                    }
                    else if (outcome != null)
                    {
                        _viewModel.DetailsText = outcome;
                    }
                }
                finally
                {
                    operatorActionBusy = false;
                    UpdateEditorActions();
                    if (liveSession != null)
                    {
                        ResumeLiveRefresh();
                    }
                }
            }
        }

        private async void OpenPlanningSettings(object sender, RoutedEventArgs e)
        {
            if (liveSession == null || liveSettings == null || refreshing || previewBusy || savingEdits || settingsEditorOpen)
            {
                _viewModel.DetailsText = "Connect live and finish the current operation before opening planning settings.";
                return;
            }
            if (previewEdits.Any || DetailDrafts().Any(draft => draft.IsDirty))
            {
                _viewModel.DetailsText = "Save/reset pending edits before changing planning settings.";
                return;
            }
            PauseLiveRefresh();
            settingsEditorOpen = true;
            try
            {
                var store = new PlanningSettingsStore(liveSettings.ConnectionString, operatorUser, liveSettings.QueueLimit, liveSettings.ArcAngleForLine);
                var window = new PlanningSettingsWindow(store, operatorUser != null, liveSettings.QueueLimit, liveSettings.ArcAngleForLine) { Owner = this };
                AttachDatabaseAlerts(window, "Planning settings", SelectedPress);
                window.ShowDialog();
                settingsEditorOpen = false;
                if (window.Changed)
                {
                    await RefreshLiveAsync(true);
                }
            }
            catch (Exception) { _viewModel.DetailsText = "Planning settings could not be opened."; }
            finally
            {
                settingsEditorOpen = false;
                if (liveSession != null)
                {
                    ResumeLiveRefresh();
                }
            }
        }

        private void OpenOvenPlanning(object sender, RoutedEventArgs e)
        {
            if (ovenWindow != null)
            {
                if (ovenWindow.WindowState == WindowState.Minimized)
                {
                    ovenWindow.WindowState = WindowState.Normal;
                }

                ovenWindow.Activate();
                return;
            }
            if (liveSession == null || liveSettings == null)
            {
                _viewModel.DetailsText = "Connect live to open oven planning.";
                return;
            }
            var context = liveSession;
            var settings = liveSettings;
            int press = SelectedPress;
            var sourceToken = context.Token;
            try
            {
                var repository = new OvenPlanningRepository(settings, press);
                Action checkContext = () => { if (liveSession != context || liveSettings != settings || SelectedPress != press || sourceToken.IsCancellationRequested) { throw new InvalidOperationException("The production source changed."); } };
                Func<CancellationToken, Task<OvenPlanningData>> load = async token =>
                {
                    checkContext();
                    using (var linked = CancellationTokenSource.CreateLinkedTokenSource(token, sourceToken))
                    {
                        var data = await repository.LoadAsync(linked.Token);
                        linked.Token.ThrowIfCancellationRequested();
                        checkContext();
                        return data;
                    }
                };
                Func<bool> canEdit = () => liveSession == context && SelectedPress == press && operatorUser != null && !previewEdits.Any && !DetailDrafts().Any(draft => draft.IsDirty) && !savingEdits && !previewBusy && !saveNeedsRefresh;
                Func<OvenProfileGroup, OvenProfileGroup, Task> reorder = async (source, target) =>
                {
                    checkContext();
                    if (!canEdit())
                    {
                        throw new UnauthorizedAccessException("Sign in and save/reset pending edits before changing the oven production sequence.");
                    }

                    if (source.QueueRow == null || target.QueueRow == null || source.QueueRow.Press != press || target.QueueRow.Press != press)
                    {
                        throw new System.IO.InvalidDataException("Both orders must belong to this press's captured queue.");
                    }

                    savingEdits = true;
                    IsEnabled = false;
                    UpdateEditorActions();
                    try
                    {
                        await new ProductionQueueStore(settings.ConnectionString, operatorUser).MoveBeforeAsync(source.QueueRow, target.QueueRow, false);
                    }
                    finally { savingEdits = false; IsEnabled = true; UpdateEditorActions(); }
                    if (liveSession == context)
                    {
                        await RefreshLiveAsync();
                    }
                };
                var window = new OvenPlanningWindow(press, load, canEdit, reorder) { Owner = this };
                ovenWindow = window;
                AttachDatabaseAlerts(window, "Oven planning", press);
                window.Closed += (closedSender, args) => { if (ovenWindow == window) { ovenWindow = null; } };
                window.Show();
            }
            catch (Exception error) { _viewModel.DetailsText = error is System.IO.InvalidDataException ? error.Message : "Oven planning could not be opened."; }
        }

        private void OpenStackerEquipment(object sender, RoutedEventArgs e)
        {
            if (equipmentWindow != null)
            {
                if (equipmentWindow.WindowState == WindowState.Minimized)
                {
                    equipmentWindow.WindowState = WindowState.Normal;
                }

                equipmentWindow.Activate();
                return;
            }
            if (liveSession == null || liveSettings == null || displayedLive == null || refreshing || savingEdits || previewBusy || saveNeedsRefresh)
            {
                _viewModel.DetailsText = "Connect to live production and finish pending operations before opening equipment.";
                return;
            }
            if (previewEdits.Any || DetailDrafts().Any(draft => draft.IsDirty))
            {
                _viewModel.DetailsText = "Save or reset pending edits before opening equipment.";
                return;
            }
            if (liveSettings.Plc.Press != SelectedPress)
            {
                _viewModel.DetailsText = "The configured PLC belongs to Press " + liveSettings.Plc.Press + ". Select that press before opening equipment.";
                return;
            }
            var sourceSession = liveSession;
            var sourceSettings = liveSettings;
            int sourcePress = SelectedPress;
            var sourceUser = operatorUser;
            var sourceToken = sourceSession.Token;
            var equipmentLease = new EquipmentCommandLease(sourceSettings.ConnectionString, sourceSettings.Plc.Host + ":" + sourceSettings.Plc.Port);
            try
            {
                var reviewed = DestinationChangeStore.PublishableBaskets(displayedLive);
                var repository = new LiveProductionRepository(sourceSettings);
                var loads = new SemaphoreSlim(1);
                Action checkContext = () =>
                {
                    if (liveSession != sourceSession || liveSettings != sourceSettings || SelectedPress != sourcePress || sourceToken.IsCancellationRequested || operatorUser != sourceUser)
                    {
                        throw new UnauthorizedAccessException("The equipment source, press or operator changed. Reopen equipment for the current live session.");
                    }
                };
                Func<CancellationToken, Task<LiveProductionData>> loadData = async token =>
                {
                    checkContext();
                    using (var linked = CancellationTokenSource.CreateLinkedTokenSource(sourceToken, token))
                    {
                        await loads.WaitAsync(linked.Token);
                        try
                        {
                            var data = await repository.LoadAsync(sourcePress, linked.Token);
                            checkContext();
                            return data;
                        }
                        finally { loads.Release(); }
                    }
                };
                Func<Task> authorize = async () =>
                {
                    checkContext();
                    if (sourceUser == null)
                    {
                        throw new UnauthorizedAccessException("Sign in with Stacker permission before sending equipment commands.");
                    }

                    await _services.AuthorizeStackerAsync(sourceSettings, sourceUser, sourceToken);
                    checkContext();
                    await equipmentLease.CheckAsync();
                };
                Func<Task> authorizePublishing = async () =>
                {
                    await authorize();
                    var data = await loadData(sourceToken);
                    var hold = await CheckDestinationAsync(sourceSettings, sourceUser, sourcePress, data, sourceToken, false, true);
                    if (hold.Blocked)
                    {
                        throw new DestinationChangeBlockedException(hold.Message);
                    }
                };
                Func<Task> verifyPlan = async () =>
                {
                    var current = await loadData(CancellationToken.None);
                    var hold = await CheckDestinationAsync(sourceSettings, sourceUser, sourcePress, current, sourceToken, false, true);
                    if (hold.Blocked)
                    {
                        throw new DestinationChangeBlockedException(hold.Message);
                    }
                    for (int i = 0; i < 2; i++)
                    {
                        if (!StackerPlcSession.Encode(reviewed.ElementAtOrDefault(i)).SequenceEqual(StackerPlcSession.Encode(DestinationChangeStore.PublishableBaskets(current).ElementAtOrDefault(i))))
                        {
                            throw new System.IO.InvalidDataException("The calculated equipment plan changed. Close equipment, refresh production, and review the updated plan before sending.");
                        }
                    }

                    await equipmentLease.AcquireAsync();
                };
                Func<CancellationToken, Task<StackerCommandPlan>> loadPlan = async token =>
                {
                    var data = await loadData(token);
                    if (data.HasPreviewEdits)
                    {
                        throw new System.IO.InvalidDataException("Local preview plans cannot be published.");
                    }

                    var hold = await CheckDestinationAsync(sourceSettings, sourceUser, sourcePress, data, token, false, true);
                    if (hold.Blocked)
                    {
                        throw new DestinationChangeBlockedException(hold.Message);
                    }
                    return StackerCommandPlan.Capture(sourcePress, data.RefreshedAt.ToUniversalTime(), DestinationChangeStore.PublishableBaskets(data));
                };
                StackerEquipmentWindow equipment = null;
                Func<StackerFeedback, Task> basketOperation = async feedback =>
                {
                    await authorize();
                    var data = await loadData(CancellationToken.None);
                    var store = new BasketOperationsStore(sourceSettings.ConnectionString, sourceSettings.TemperConnectionString, sourceUser);
                    var hold = await CheckDestinationAsync(sourceSettings, sourceUser, sourcePress, data, sourceToken, false);
                    var readyPlan = DestinationChangeStore.ReadyPlan(data, hold, data.Future.Plan.Baskets.FirstOrDefault());
                    if (readyPlan == null)
                    {
                        throw new System.IO.InvalidDataException("No current basket plan is available.");
                    }
                    var readyOrders = hold.RequiredBasketNumber > 0 ? await store.LoadReadyOrderReferencesAsync(sourcePress) : data.Orders;
                    var dialog = new BasketOperationsWindow(store, readyPlan, readyOrders, sourceSettings.LayoutForPress(sourcePress), sourcePress, feedback) { Owner = equipment };
                    AttachDatabaseAlerts(dialog, "Basket operations", sourcePress);
                    dialog.ShowDialog();
                    if (dialog.Changed)
                    {
                        await RefreshLiveAsync(true);
                    }
                };
                equipment = new StackerEquipmentWindow(sourceSettings.Plc, reviewed, sourceUser?.Has(OperatorRole.Stacker) == true ? authorizePublishing : null,
                    verifyPlan, sourceUser?.Has(OperatorRole.Stacker) == true ? basketOperation : null, loadPlan, equipmentLease.AcquireAsync, equipmentLease.Dispose, sourceSettings.RefreshSeconds)
                {
                    Owner = this
                };
                equipmentWindow = equipment;
                equipment.Faulted += () => alerts?.Report("equipment", "Error", SelectedPress, "Equipment connection or acknowledgement failed. The command result may be unknown; inspect equipment before sending again.");
                equipment.Recovered += () => alerts?.Resolve("equipment", SelectedPress);
                equipment.EquipmentStatusChanged += status => { EquipmentStatusButton.Content = status; };
                equipment.Closed += (closedSender, args) => { equipmentLease.Dispose(); if (equipmentWindow == equipment) { equipmentWindow = null; } EquipmentStatusButton.Content = "Equipment · Disconnected"; };
                equipment.Show();
            }
            catch (Exception error) { _viewModel.DetailsText = error is System.IO.InvalidDataException || error is UnauthorizedAccessException ? error.Message : "Equipment diagnostics could not be opened."; }
            finally { if (equipmentWindow == null) { equipmentLease.Dispose(); } UpdateEditorActions(); }
        }

        private void StopLive()
        {
            if (liveSession != null) { ApplicationLog.Info("Production connection stopped."); }
            alertsWindow?.Close();
            alerts?.Dispose();
            alerts = null;
            UpdateAlerts();
            liveSettings?.BindOperator(0);
            ovenWindow?.Invalidate("The production connection was stopped.");
            StopBackgroundProcessing();
            equipmentWindow?.Invalidate("The production connection was stopped.");
            PauseLiveRefresh();
            operatorUser = null;
            var session = liveSession;
            liveSession = null;
            UpdateRefreshClock();
            if (session != null)
            {
                session.Cancel();
                session.Dispose();
            }
            LiveButton.Content = "Connect live";
            RefreshButton.IsEnabled = false;
            _viewModel.ConnectionStatusText = "Disconnected · Displayed data is not refreshing.";
            if (_viewModel.ModeLabelText == "LIVE DATA" || _viewModel.ModeLabelText == "CONNECTING" || _viewModel.ModeLabelText == "LOCAL PREVIEW")
            {
                _viewModel.ModeLabelText = displayedLive?.HasPreviewEdits == true ? "OFFLINE PREVIEW" : "OFFLINE";
            }

            ConnectionStatus.Foreground = System.Windows.Media.Brushes.DimGray;
            UpdateEditorActions();
        }

        private void StopBackgroundProcessing()
        {
            if (productionWorker != null) { ApplicationLog.Info("Background production processing stopped."); }
            productionTimer.Stop();
            productionWorker?.Dispose();
            productionWorker = null;
            _viewModel.BackgroundStatusText = "Background production · Sign in to process requests";
        }
        private void StartBackgroundProcessing()
        {
            StopBackgroundProcessing();
            if (liveSession == null || liveSettings == null || operatorUser == null)
            {
                return;
            }

            productionWorker = new BackgroundProductionWorker(_services.CreateBackgroundProcessor(liveSettings, operatorUser), SelectedPress, liveSession.Token);
            productionTimer.Interval = TimeSpan.FromSeconds(liveSettings.DbCheckSeconds);
            productionTimer.Start();
            ApplicationLog.Info("Background production processing started; Press " + SelectedPress + ".");
            _viewModel.BackgroundStatusText = "Background production · Active · Press " + SelectedPress;
        }
        private async Task ProcessBackgroundAsync()
        {
            var worker = productionWorker;
            if (worker == null)
            {
                return;
            }

            try
            {
                var result = await worker.TickAsync();
                if (productionWorker != worker || result == null)
                {
                    return;
                }

                alerts?.Resolve("processing", SelectedPress);
                alerts?.ReplaceScope("processing-notice/", SelectedPress, result.Notice == null ? new OperatorAlert[0] : new[] { new OperatorAlert { Key = "processing-notice/pending", Severity = "Warning", Message = result.Notice } });
                productionTimer.Interval = TimeSpan.FromSeconds(liveSettings.DbCheckSeconds);
                _viewModel.BackgroundStatusText = result.Busy ? "Background production · Another processor is active; waiting"
                    : result.Notice != null ? "Background production · " + result.Notice
                    : "Background production · Active · Press " + SelectedPress + (result.Activated + result.Reordered > 0 ? " · Initialized " + result.Activated + " · Next-job requests " + result.Reordered : "");
                if (result.Synchronized > 0)
                {
                    _viewModel.BackgroundStatusText += " · Synchronized " + result.Synchronized + " counters/defaults";
                }

                if (result.Activated + result.Reordered + result.Synchronized > 0) { ApplicationLog.Info(_viewModel.BackgroundStatusText); }
                BackgroundStatus.ToolTip = _viewModel.BackgroundStatusText;
                if (worker.NeedsRefresh && !refreshing && !savingEdits && !previewBusy)
                {
                    await RefreshLiveAsync(false, false);
                }
            }
            catch (OperationCanceledException) { }
            catch (UnauthorizedAccessException)
            {
                if (productionWorker != worker)
                {
                    return;
                }

                StopBackgroundProcessing();
                equipmentWindow?.Invalidate("Application authentication is no longer valid.");
                operatorUser = null;
                liveSettings?.BindOperator(0);
                _viewModel.BackgroundStatusText = "Background production stopped · Sign in again";
                UpdateEditorActions();
            }
            catch (Exception error)
            {
                if (productionWorker != worker)
                {
                    return;
                }

                productionTimer.Interval = TimeSpan.FromSeconds(Math.Max(5, liveSettings.DbCheckSeconds));
                _viewModel.BackgroundStatusText = "Background production · Could not confirm processing; retrying" + (error is SqlException ? " · SQL error " + ((SqlException)error).Number : "");
                BackgroundStatus.ToolTip = _viewModel.BackgroundStatusText;
                ApplicationLog.Error("Background production processing failed; Press " + SelectedPress + ".", error);
                alerts?.Report("processing", "Error", SelectedPress, _viewModel.BackgroundStatusText);
            }
        }
    }
}
