using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ApexStackPlan.Wpf
{
    public partial class MainWindow : Window
    {
        private readonly DispatcherTimer refreshTimer = new DispatcherTimer();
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

        public MainWindow()
        {
            InitializeComponent();
            OperatorLabel.Text = "User · Not signed in";
            ClockLabel.Text = "Now · " + DateTime.Now.ToString("HH:mm:ss");
            clockTimer.Tick += (sender, args) => ClockLabel.Text = "Now · " + DateTime.Now.ToString("HH:mm:ss");
            clockTimer.Start();
            Drawing.ProfileSelected += profile => Details.Text = string.Format("SO {0} · Die {1} · Layer {2} · {3} {4}", profile.So, profile.Die, profile.Layer, profile.IsRecorded ? "Recorded pieces" : Drawing.Basket?.IsPlanned == true ? "Planned pieces" : "Drawn profiles", profile.Quantity)
                + (Drawing.Basket?.LayoutRules != null ? string.Format(" · Drawn {0} · {1}", profile.DrawnPieces, profile.CombNumber > 0 ? "Calculated comb C" + profile.CombNumber : "Spacer stack") : "")
                + (string.IsNullOrEmpty(profile.LayoutNotice) ? "" : " · " + profile.LayoutNotice);
            Drawing.ProfileSelected += profile => {
                var match = ProductionQueue.Items.Cast<ProductionOrder>().FirstOrDefault(order => order.So == profile.So && order.Die == profile.Die);
                if (match != null) ProductionQueue.SelectedItem = match;
            };
            refreshTimer.Tick += async (sender, args) => await RefreshLiveAsync();
            Closed += (sender, args) => { previewCalculation?.Cancel(); StopLive(); clockTimer.Stop(); };
            Closing += (sender, args) => { if (savingEdits) { args.Cancel = true; ConnectionStatus.Text = "Finishing the database save…"; } };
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
            if (plan.Baskets.Count == 0) { Drawing.Basket = null; Details.Text = "No basket layouts are available for this view."; }
            SourceLabel.Text = source + " · " + plan.CapturedAt;
            ModeLabel.Text = plan.CapturedAt == "Sample data" ? "SAMPLE" : "SNAPSHOT";
            QueueSubtitle.Text = plan.CapturedAt == "Sample data" ? "Profiles in sample plan" : "Profiles in loaded snapshot";
            if (!applyingLiveContent) SetQueue(plan.Baskets.SelectMany(basket => basket.Profiles).GroupBy(profile => new { profile.So, profile.Die }).Select(group => new ProductionOrder {
                So = group.Key.So, Die = group.Key.Die, Required = group.Sum(profile => profile.Quantity),
                IsSnapshot = true, PreviewGeometry = group.First().Outline, DrawingColor = group.First().Color, Temper = "SNAPSHOT"
            }));
        }
        public void LoadSnapshot(string filename)
        {
            try { var plan = PlanSnapshot.Load(filename); StopLive(); ClearLiveViews(); SetPlan(plan, System.IO.Path.GetFileName(filename)); ViewHint.Text = "Snapshot view · Scroll to zoom · Middle-drag to pan · Click a profile for details"; }
            catch (Exception error) { MessageBox.Show(this, "The snapshot could not be opened.\n" + error.Message, "Open snapshot", MessageBoxButton.OK, MessageBoxImage.Warning); }
        }
        private void OpenSnapshot(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Filter = "Basket plan (*.json)|*.json", CheckFileExists = true };
            if (dialog.ShowDialog(this) == true) LoadSnapshot(dialog.FileName);
        }
        private void ShowSample(object sender, RoutedEventArgs e) { StopLive(); ClearLiveViews(); SetPlan(PlanSnapshot.Sample(), "WPF preview"); ViewHint.Text = "Sample data · Scroll to zoom · Middle-drag to pan · Click a profile for details"; }
        private void FitBasket(object sender, RoutedEventArgs e) { Drawing.Reset(); }
        private void SelectBasket(object sender, SelectionChangedEventArgs e)
        {
            if (applyingPlan) return;
            var basket = Baskets.SelectedItem as BasketSnapshot;
            Drawing.Basket = basket;
            BasketTitle.Text = basket?.Title ?? "No basket selected";
            BasketSummary.Text = basket?.Summary ?? "";
            BasketSubtitle.Text = basket != null && basket.IsSchematic ? "Some drawings unavailable · layout incomplete" : basket?.LayoutRules != null ? "Legacy nesting · calculated comb placement" : basket != null && basket.IsRecorded ? "Recorded profiles · DXF outlines" : "Profile outlines · snapshot";
            Details.Text = string.IsNullOrEmpty(basket?.LayoutNotice) ? "Select a profile in the drawing." : basket.LayoutNotice;
            BasketSummary.ToolTip = basket?.LayoutNotice;
            if (e != null && basket != null) Baskets.ScrollIntoView(basket);
            UpdateDetailsBasketQuantities();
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
                if (previewEdits.Any && old != null && !string.IsNullOrEmpty(old.Error)) order.DetailsDraft.Error = old.Error;
            }
            applyingQueue = true;
            ProductionQueue.ItemsSource = items;
            ProductionQueue.SelectedItem = items.FirstOrDefault(order => selected != null && order.So == selected.So && order.Die == selected.Die);
            applyingQueue = false;
            QueueCount.Text = items.Count.ToString();
            UpdateEditorActions();
            UpdateDetailsBasketQuantities();
        }

        private void ChooseProductionOrder(object sender, SelectionChangedEventArgs e)
        {
            if (applyingQueue) return;
            var order = ProductionQueue.SelectedItem as ProductionOrder;
            UpdateEditorActions();
            if (order == null) return;
            var basket = Baskets.Items.Cast<BasketSnapshot>().FirstOrDefault(item => item.Profiles.Any(profile => profile.So == order.So && profile.Die == order.Die));
            if (basket != null) Baskets.SelectedItem = basket;
            Details.Text = string.Format("SO {0} · Die {1} · {2}", order.So, order.Die,
                order.IsSnapshot ? "Exported snapshot profiles" : string.Format("Required {0:N0} · Stacked {1:N0} · Remaining {2:N0}", order.Required, order.Stacked, order.Remaining));
        }

        private void ChoosePress(object sender, RoutedEventArgs e) { PressSelector.SelectedIndex = int.Parse((string)((RadioButton)sender).Tag); }
        private void ShowOptions(object sender, RoutedEventArgs e) { var button = (Button)sender; button.ContextMenu.PlacementTarget = button; button.ContextMenu.IsOpen = true; }
        private void OpenDroppedFile(object sender, DragEventArgs e)
        {
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files != null && files.Length == 1) LoadSnapshot(files[0]);
        }

        private int SelectedPress { get { return int.Parse((string)((ComboBoxItem)PressSelector.SelectedItem).Tag); } }

        private async void ToggleLive(object sender, RoutedEventArgs e)
        {
            if (liveSession != null) { StopLive(); return; }
            string filename = ProductionConnectionSettings.FindSettingsFile();
            if (filename == null)
            {
                var dialog = new OpenFileDialog { Filter = "Application settings (app.ini)|app.ini|INI settings (*.ini)|*.ini", CheckFileExists = true };
                if (dialog.ShowDialog(this) != true) return;
                filename = dialog.FileName;
            }
            try
            {
                liveSettings = ProductionConnectionSettings.Load(filename);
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
                ModeLabel.Text = "CONNECTING";
                ViewHint.Text = "Loading recorded baskets and profile drawings…";
                refreshTimer.Interval = TimeSpan.FromSeconds(liveSettings.RefreshSeconds);
                refreshTimer.Start();
                await RefreshLiveAsync();
            }
            catch (Exception) { StopLive(); ConnectionStatus.Text = "Could not read production settings. Check the selected app.ini file."; }
        }

        private async void ChangePress(object sender, SelectionChangedEventArgs e)
        {
            if (Press1Button != null && Press2Button != null)
            {
                Press1Button.IsChecked = PressSelector.SelectedIndex == 0;
                Press2Button.IsChecked = PressSelector.SelectedIndex == 1;
                ActivePressLabel.Text = "Active · Press " + (PressSelector.SelectedIndex + 1);
            }
            if (liveSession == null || Drawing == null) return;
            liveSession.Cancel(); liveSession.Dispose(); liveSession = new CancellationTokenSource();
            lastRefresh = null; ProductionQueue.ItemsSource = null;
            ClearLiveViews();
            SetPlan(new PlanSnapshot { Baskets = new List<BasketSnapshot>() }, "Changing press");
            ModeLabel.Text = "CONNECTING";
            await RefreshLiveAsync();
        }

        private async void RefreshLive(object sender, RoutedEventArgs e) { await RefreshLiveAsync(); }

        private async Task RefreshLiveAsync(bool force = false)
        {
            if (liveSession == null || refreshing || previewBusy || savingEdits) return;
            if (!force && (DetailDrafts().Any(draft => draft.IsDirty) || ProductionDetailsPanel.FieldHasFocus())) { refreshTimer.Stop(); ConnectionStatus.Text = "Editing order details · Apply, save or discard to resume live refresh."; return; }
            var session = liveSession;
            int press = SelectedPress;
            refreshing = true; RefreshButton.IsEnabled = false;
            UpdateEditorActions();
            ConnectionStatus.Text = "Refreshing Press " + press + "…";
            try
            {
                var result = await liveRepository.LoadAsync(press, session.Token, previewEdits);
                if (liveSession != session || session.IsCancellationRequested) return;
                DisplayLiveResult(result, liveSettings.EnvironmentLabel + " · Press " + press, liveSettings.RefreshSeconds);
                saveNeedsRefresh = false;
                lastRefresh = result.RefreshedAt;
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (liveSession != session) return;
                var sql = error as SqlException;
                // Never put raw provider messages or connection strings in the UI.
                string reason = sql == null ? "data could not be loaded" : "database error " + sql.Number;
                ConnectionStatus.Text = (saveNeedsRefresh ? "Edits saved · Awaiting refresh" : lastRefresh.HasValue ? "STALE · Last update " + lastRefresh.Value.ToString("HH:mm:ss") : "Not connected") + " · " + reason + " · Retrying automatically";
                ConnectionStatus.Foreground = System.Windows.Media.Brushes.DarkRed;
            }
            finally { refreshing = false; RefreshButton.IsEnabled = liveSession != null; UpdateEditorActions(); }
        }

        internal void DisplayLiveResult(LiveProductionData result, string source, int refreshSeconds)
        {
            displayedRefreshSeconds = refreshSeconds;
            QueuePanel.Visibility = Visibility.Visible;
            displayedLive = result; liveSource = source;
            FutureViewButton.IsEnabled = true; RecordedViewButton.IsEnabled = true;
            ShowLiveContent();
            ModeLabel.Text = result.HasPreviewEdits ? "LOCAL PREVIEW" : "LIVE DATA";
            ConnectionStatus.Text = string.Format("Updated {0:HH:mm:ss} · {1} scheduled orders · Every {2}s", result.RefreshedAt, result.Orders.Count, refreshSeconds);
            if (result.Future != null && result.Future.UnplannedPieces > 0) ConnectionStatus.Text += " · " + result.Future.UnplannedPieces.ToString("N0") + " unscheduled pieces";
            if (result.HasPreviewEdits) ConnectionStatus.Text += " · Local preview edits · Not saved";
            ConnectionStatus.Foreground = result.Future != null && result.Future.UnplannedPieces > 0 ? System.Windows.Media.Brushes.DarkOrange : System.Windows.Media.Brushes.DarkGreen;
        }

        private void ClearLiveViews() {
            previewCalculation?.Cancel(); previewEdits = new PreviewEdits();
            saveNeedsRefresh = false;
            displayedLive = null; FutureViewButton.IsEnabled = false; RecordedViewButton.IsEnabled = false; FutureViewButton.IsChecked = true; UpdateEditorActions();
        }
        private void ChangeBasketView(object sender, RoutedEventArgs e) { ShowLiveContent(); }
        internal void SelectLiveView(bool future) { FutureViewButton.IsChecked = future; RecordedViewButton.IsChecked = !future; ShowLiveContent(); }
        private void ShowLiveContent()
        {
            if (displayedLive == null) return;
            bool offline = liveSession == null && ModeLabel.Text.StartsWith("OFFLINE");
            bool future = FutureViewButton.IsChecked == true && displayedLive.Future != null;
            applyingLiveContent = true;
            try { SetPlan(future ? displayedLive.Future.Plan : displayedLive.RecordedBaskets, liveSource); }
            finally { applyingLiveContent = false; }
            SetQueue(displayedLive.Orders); QueueSubtitle.Text = "Scheduled production · Press " + SelectedPress;
            ModeLabel.Text = offline ? (displayedLive.HasPreviewEdits ? "OFFLINE PREVIEW" : "OFFLINE")
                : displayedLive.HasPreviewEdits ? "LOCAL PREVIEW" : "LIVE DATA";
            ViewHint.Text = future ? "Calculated stacking plan · " + (string.IsNullOrEmpty(displayedLive.Future.Notice) ? "Nesting, comb and basket weight limits applied" : displayedLive.Future.Notice)
                : displayedLive.DrawingSummary + " · Calculated layout · Labels: drawn (recorded) pieces · C = comb";
            ViewHint.ToolTip = ViewHint.Text;
            if (future && !string.IsNullOrEmpty(displayedLive.Future.Notice)) Details.Text = displayedLive.Future.Notice;
            if (displayedLive.HasPreviewEdits) ViewHint.Text += future ? " · Local edits are not saved" : " · Recorded view uses production settings";
            ViewHint.ToolTip = ViewHint.Text;
            UpdateEditorActions();
        }

        private void UpdateEditorActions()
        {
            if (EditProfileButton == null) return;
            bool ready = displayedLive?.PreviewContext != null && liveRepository != null && !refreshing && !previewBusy && !savingEdits && !saveNeedsRefresh;
            EditProfileButton.IsEnabled = ready && ProductionQueue.SelectedItem is ProductionOrder && (operatorUser == null || operatorUser.Has(OperatorRole.Office));
            ResetPreviewButton.IsEnabled = ready && (previewEdits.Any || DetailDrafts().Any(draft => draft.IsDirty));
            SaveEditsButton.IsEnabled = ready && liveSession != null && previewEdits.Any && operatorUser?.Has(OperatorRole.Office) == true;
            bool unappliedProfiles = DetailDrafts().Any(draft => draft.ProfileDirty);
            EditProfileButton.IsEnabled &= !unappliedProfiles;
            SaveEditsButton.IsEnabled &= !unappliedProfiles;
            OperatorSignInButton.IsEnabled = liveSession != null && !refreshing && !previewBusy && !savingEdits;
            OperatorSignInButton.Content = operatorUser == null ? "Sign in" : "Sign out";
            ManageQueueButton.IsEnabled = ready && liveSession != null && operatorUser != null;
            ManageQueueButton.IsEnabled &= !DetailDrafts().Any(draft => draft.IsDirty);
            OperatorLabel.Text = operatorUser == null ? "User · Not signed in" : "User · " + operatorUser.Name;
            foreach (var draft in DetailDrafts()) draft.SetPermissions(operatorUser, ready, liveSession != null);
            SaveEditsButton.ToolTip = "Save all pending profile settings and placement flags to the connected production database.";
            EditProfileButton.ToolTip = ready ? "Select a production card or profile, then edit its preview."
                : "Connect live to edit a calculated production preview.";
        }

        internal void AttachPreviewRepository(LiveProductionRepository repository) { liveRepository = repository; UpdateEditorActions(); }

        private List<ProductionDetailsDraft> DetailDrafts()
        { return ProductionQueue?.Items.Cast<ProductionOrder>().Where(order => order.DetailsDraft != null).Select(order => order.DetailsDraft).ToList() ?? new List<ProductionDetailsDraft>(); }

        private ProductionDetailsDraft CreateDetailsDraft(ProductionOrder order, bool expanded)
        {
            ProfilePreviewSettings profile;
            if (!previewEdits.Profiles.TryGetValue(order.Die, out profile))
            {
                if (displayedLive?.PreviewContext == null || !displayedLive.PreviewContext.Metadata.TryGetValue(order.Die, out profile)) profile = new ProfilePreviewSettings();
                profile = profile.Copy(); profile.AutomaticSpacers = !profile.Spacers.Any(value => value);
            }
            var draft = new ProductionDetailsDraft(order, profile) { IsExpanded = expanded };
            draft.Edited += DetailsDraftEdited;
            return draft;
        }
        private void DetailsDraftEdited(object sender, EventArgs e)
        {
            if (!DetailDrafts().Contains(sender as ProductionDetailsDraft)) return;
            if (DetailDrafts().Any(draft => draft.IsDirty)) {
                refreshTimer.Stop();
                ConnectionStatus.Text = "Typing in order details · Live refresh paused until changes are applied, saved or discarded.";
            }
            else if (liveSession != null && !savingEdits && !previewBusy) refreshTimer.Start();
            UpdateEditorActions();
        }
        internal void DetailsFocusChanged()
        {
            if (ProductionDetailsPanel.FieldHasFocus()) refreshTimer.Stop();
            else if (liveSession != null && !DetailDrafts().Any(draft => draft.IsDirty) && !savingEdits && !previewBusy) refreshTimer.Start();
        }
        private void UpdateDetailsBasketQuantities()
        {
            var basket = Drawing?.Basket;
            foreach (var draft in DetailDrafts())
            {
                long quantity = 0;
                if (basket?.IsRecorded == true)
                    quantity = basket.Profiles.Where(profile => profile.So == draft.Order.So && profile.Die == draft.Order.Die && profile.IsRecorded).Sum(profile => (long)profile.Quantity);
                else if (basket != null && displayedLive?.PreviewContext != null)
                {
                    int id = basket.SourceBasketId > 0 ? basket.SourceBasketId : basket.ReportedBasketId;
                    var records = displayedLive.PreviewContext.LabelRows ?? displayedLive.PreviewContext.Layers;
                    if (id > 0 && records != null) quantity = records.Where(row => row.Basket == id && row.So == draft.Order.So && row.Die == draft.Order.Die).Sum(row => (long)Math.Max(0, row.Quantity));
                }
                draft.CurrentBasketText = quantity.ToString(System.Globalization.CultureInfo.CurrentCulture);
                draft.BasketCaption = basket == null ? "Select a basket · Recorded quantity" : basket.DrawingTitle + " · Recorded quantity";
            }
        }
        internal void DiscardDetailsTyping(ProductionDetailsDraft draft)
        {
            var order = ProductionQueue.Items.Cast<ProductionOrder>().FirstOrDefault(value => value.DetailsDraft == draft);
            if (order == null) return;
            draft.Edited -= DetailsDraftEdited;
            order.DetailsDraft = CreateDetailsDraft(order, draft.IsExpanded);
            UpdateDetailsBasketQuantities(); UpdateEditorActions();
            if (liveSession != null && !DetailDrafts().Any(value => value.IsDirty)) refreshTimer.Start();
        }
        internal async Task<bool> ApplyDetailsProfileAsync(ProductionDetailsDraft draft)
        {
            if (!draft.CanEditProfile || displayedLive?.PreviewContext == null) return false;
            ProfilePreviewSettings profile; OrderPreviewSettings flags;
            if (!draft.ReadProfile(out profile, out flags)) return false;
            try {
                var proposed = previewEdits.With(draft.Order, profile, flags, displayedLive.PreviewContext);
                bool applied = await ApplyPreviewAsync(proposed);
                if (applied) { draft.ProfileApplied(); draft.Error = ""; }
                else draft.Error = "Profile preview was not applied. " + Details.Text;
                return applied;
            }
            catch (Exception error) { draft.Error = error is System.IO.InvalidDataException ? error.Message : "Profile preview could not be applied. Your typed values are retained."; return false; }
        }
        internal async Task<bool> SaveDetailsProductionAsync(ProductionDetailsDraft draft)
        {
            if (liveSession == null || liveSettings == null || operatorUser == null || refreshing || previewBusy || savingEdits || saveNeedsRefresh || !draft.CanSaveProduction) {
                draft.Error = "Connect and sign in with the required permissions to save production values."; return false;
            }
            if (DetailDrafts().Any(value => value.ProfileDirty) || previewEdits.Any) { draft.Error = "Apply and save, or discard, the profile changes before saving production values."; return false; }
            if (!draft.ProductionDirty) { draft.Error = "No production values have changed."; return false; }
            QueueProductionRow desired;
            if (!draft.ReadProduction(out desired)) return false;
            try { ProductionQueueStore.ValidateChanges(draft.OriginalProduction, desired, operatorUser.Roles); }
            catch (Exception error) { draft.Error = error.Message; return false; }
            savingEdits = true; refreshTimer.Stop(); IsEnabled = false; UpdateEditorActions();
            bool committed = false;
            try {
                await new ProductionQueueStore(liveSettings.ConnectionString, operatorUser).SaveAsync(draft.OriginalProduction, desired);
                committed = true; saveNeedsRefresh = true; draft.ProductionSaved(); draft.Error = "Production values saved.";
                ModeLabel.Text = "SAVED · REFRESH PENDING";
            }
            catch (UnauthorizedAccessException error) { operatorUser = null; draft.Error = error.Message + " Sign in again; typed values are retained."; }
            catch (EditConflictException error) { draft.Error = error.Message + " Typed values are retained."; }
            catch (Exception) { draft.Error = "Save could not be confirmed. Typed values are retained. Discard typing and refresh before retrying."; }
            finally { savingEdits = false; IsEnabled = true; UpdateEditorActions(); }
            if (committed) await RefreshLiveAsync(true);
            if (liveSession != null && !DetailDrafts().Any(value => value.IsDirty)) refreshTimer.Start();
            return committed;
        }

        internal ProfileEditorWindow CreateProfileEditor(ProductionOrder order)
        {
            ProfilePreviewSettings profile;
            if (!previewEdits.Profiles.TryGetValue(order.Die, out profile))
            {
                if (!displayedLive.PreviewContext.Metadata.TryGetValue(order.Die, out profile)) profile = new ProfilePreviewSettings();
                profile = profile.Copy(); profile.AutomaticSpacers = !profile.Spacers.Any(value => value);
            }
            return new ProfileEditorWindow(order, profile);
        }

        private async void EditSelectedProfile(object sender, RoutedEventArgs e)
        {
            var order = ProductionQueue.SelectedItem as ProductionOrder;
            if (order == null || displayedLive?.PreviewContext == null || refreshing || previewBusy || savingEdits || saveNeedsRefresh) return;
            refreshTimer.Stop();
            try
            {
                var dialog = CreateProfileEditor(order); dialog.Owner = this;
                if (dialog.ShowDialog() == true)
                    await ApplyPreviewAsync(previewEdits.With(order, dialog.Profile, dialog.Flags, displayedLive.PreviewContext));
            }
            finally { if (liveSession != null) refreshTimer.Start(); }
        }

        private async void ResetPreviewEdits(object sender, RoutedEventArgs e) {
            foreach (var order in ProductionQueue.Items.Cast<ProductionOrder>().Where(order => order.DetailsDraft != null)) order.DetailsDraft = CreateDetailsDraft(order, order.DetailsDraft.IsExpanded);
            await ApplyPreviewAsync(new PreviewEdits());
        }

        internal async Task<bool> ApplyPreviewAsync(PreviewEdits proposed)
        {
            if (displayedLive?.PreviewContext == null || liveRepository == null || refreshing || previewBusy || savingEdits || saveNeedsRefresh) return false;
            var context = displayedLive.PreviewContext;
            var repository = liveRepository;
            var calculation = new CancellationTokenSource(); previewCalculation = calculation;
            previewBusy = true; refreshTimer.Stop(); RefreshButton.IsEnabled = false; UpdateEditorActions();
            ConnectionStatus.Text = "Recalculating local preview…";
            bool offline = ModeLabel.Text.StartsWith("OFFLINE");
            try
            {
                var result = await repository.RecalculateAsync(context, proposed, calculation.Token);
                if (calculation.IsCancellationRequested || displayedLive?.PreviewContext != context || liveRepository != repository) return false;
                offline = offline || (liveSession == null && ModeLabel.Text.StartsWith("OFFLINE"));
                previewEdits = proposed;
                FutureViewButton.IsChecked = true; RecordedViewButton.IsChecked = false;
                DisplayLiveResult(result, liveSource, displayedRefreshSeconds);
                if (ProductionQueue.SelectedItem != null) ChooseProductionOrder(ProductionQueue, null);
                if (offline) { ModeLabel.Text = proposed.Any ? "OFFLINE PREVIEW" : "OFFLINE"; ConnectionStatus.Text += " · Disconnected"; }
                return true;
            }
            catch (OperationCanceledException) { return false; }
            catch (Exception error)
            {
                if (displayedLive?.PreviewContext == context)
                {
                    Details.Text = error is System.IO.InvalidDataException ? error.Message : "The preview could not be recalculated. The previous plan and edits are retained.";
                    ConnectionStatus.Text = "Preview was not applied · Previous plan retained";
                    ConnectionStatus.Foreground = System.Windows.Media.Brushes.DarkRed;
                }
                return false;
            }
            finally
            {
                if (previewCalculation == calculation) previewCalculation = null;
                calculation.Dispose(); previewBusy = false;
                RefreshButton.IsEnabled = liveSession != null; UpdateEditorActions();
                if (liveSession != null) refreshTimer.Start();
            }
        }

        private async void SaveProductionEdits(object sender, RoutedEventArgs e)
        {
            if (liveSession == null || liveSettings == null || !previewEdits.Any || refreshing || previewBusy || savingEdits || saveNeedsRefresh) return;
            if (DetailDrafts().Any(draft => draft.ProfileDirty)) { Details.Text = "Apply or discard typed profile changes before saving."; return; }
            if (operatorUser?.Has(OperatorRole.Office) != true) { Details.Text = "Sign in with Office permissions to save profile settings."; return; }
            DatabaseEditBatch batch;
            try { batch = DatabaseEditBatch.Create(previewEdits, SelectedPress); }
            catch (System.IO.InvalidDataException error) { Details.Text = error.Message; foreach (var draft in DetailDrafts()) draft.Error = error.Message; return; }
            savingEdits = true; refreshTimer.Stop(); UpdateEditorActions();
            RefreshButton.IsEnabled = false; Press1Button.IsEnabled = false; Press2Button.IsEnabled = false; LiveButton.IsEnabled = false;
            // Keep press/source fixed until the save and commit have completed.
            IsEnabled = false;
            ConnectionStatus.Text = "Saving " + batch.Profiles.Count + " profile settings and " + batch.Orders.Count + " production placement changes…";
            bool committed = false;
            try
            {
                await new ProductionEditStore(liveSettings.ConnectionString, operatorUser).SaveAsync(batch, CancellationToken.None);
                committed = true;
                previewEdits = new PreviewEdits(); saveNeedsRefresh = true;
                ModeLabel.Text = "SAVED · REFRESH PENDING";
                ConnectionStatus.Text = "Edits saved · Refreshing production data…";
            }
            catch (EditConflictException error)
            {
                Details.Text = error.Message;
                foreach (var draft in DetailDrafts()) draft.Error = error.Message;
                ConnectionStatus.Text = "Save conflict · Edits retained · Reset and reopen after refreshing";
                ConnectionStatus.Foreground = System.Windows.Media.Brushes.DarkRed;
            }
            catch (UnauthorizedAccessException error)
            {
                operatorUser = null;
                Details.Text = error.Message + " Sign in again before retrying; edits are retained.";
                foreach (var draft in DetailDrafts()) draft.Error = Details.Text;
                ConnectionStatus.Text = "Save blocked · Sign in again · Edits retained";
                ConnectionStatus.Foreground = System.Windows.Media.Brushes.DarkRed;
            }
            catch (Exception error)
            {
                var sql = error as SqlException;
                Details.Text = "Save could not be confirmed. Edits are retained. Refresh or retry; repeated saves check the desired values before updating.";
                foreach (var draft in DetailDrafts()) draft.Error = Details.Text;
                ConnectionStatus.Text = "Save not confirmed" + (sql == null ? "" : " · Database error " + sql.Number) + " · Edits retained";
                ConnectionStatus.Foreground = System.Windows.Media.Brushes.DarkRed;
            }
            finally
            {
                savingEdits = false; IsEnabled = true;
                RefreshButton.IsEnabled = liveSession != null; Press1Button.IsEnabled = true; Press2Button.IsEnabled = true; LiveButton.IsEnabled = true;
                UpdateEditorActions();
            }
            if (committed)
            {
                await RefreshLiveAsync(true);
                if (!saveNeedsRefresh) ConnectionStatus.Text += " · Edits saved";
            }
            if (liveSession != null) refreshTimer.Start();
        }

        private async void SignInOperator(object sender, RoutedEventArgs e)
        {
            if (liveSession == null || liveSettings == null || refreshing || previewBusy || savingEdits) return;
            if (operatorUser != null) { operatorUser = null; UpdateEditorActions(); return; }
            refreshTimer.Stop();
            try {
                var dialog = new LoginWindow(liveSettings.ConnectionString) { Owner = this };
                if (dialog.ShowDialog() == true) operatorUser = dialog.Session;
                UpdateEditorActions();
            }
            finally { if (liveSession != null) refreshTimer.Start(); }
            await Task.CompletedTask;
        }
        private async void ManageProductionQueue(object sender, RoutedEventArgs e)
        {
            if (operatorUser == null || liveSession == null || refreshing || previewBusy || savingEdits || saveNeedsRefresh) return;
            if (previewEdits.Any) { Details.Text = "Save or reset the pending preview edits before managing the production queue."; return; }
            if (DetailDrafts().Any(draft => draft.IsDirty)) { Details.Text = "Apply, save or discard typed details before managing the production queue."; return; }
            refreshTimer.Stop();
            try {
                var dialog = new ProductionQueueWindow(liveSettings.ConnectionString, operatorUser, SelectedPress) { Owner = this };
                dialog.ShowDialog();
                if (dialog.Changed) await RefreshLiveAsync();
            }
            finally { if (liveSession != null) refreshTimer.Start(); }
        }

        private void StopLive()
        {
            refreshTimer.Stop();
            operatorUser = null;
            var session = liveSession; liveSession = null;
            if (session != null) { session.Cancel(); session.Dispose(); }
            LiveButton.Content = "Connect live"; RefreshButton.IsEnabled = false;
            ConnectionStatus.Text = "Disconnected · Displayed data is not refreshing.";
            if (ModeLabel.Text == "LIVE DATA" || ModeLabel.Text == "CONNECTING" || ModeLabel.Text == "LOCAL PREVIEW") ModeLabel.Text = displayedLive?.HasPreviewEdits == true ? "OFFLINE PREVIEW" : "OFFLINE";
            ConnectionStatus.Foreground = System.Windows.Media.Brushes.DimGray;
            UpdateEditorActions();
        }
    }
}
