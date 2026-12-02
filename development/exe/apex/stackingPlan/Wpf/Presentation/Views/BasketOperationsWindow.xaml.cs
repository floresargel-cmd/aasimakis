using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace ApexStackPlan.Wpf
{
    public partial class BasketOperationsWindow : Window, IOperatorDatabaseAlerts
    {
        public event Action<Exception> DatabaseFailed;
        public event Action DatabaseRecovered;
        private readonly BasketOperationsStore store;
        private readonly BasketSnapshot plan;
        private readonly IReadOnlyList<ProductionOrder> orders;
        private readonly LayoutRules rules;
        private readonly int press;
        private BasketOperationSnapshot snapshot;
        private BasketOperationRequest pending;
        private bool busy;
        private readonly StackerFeedback equipmentFeedback;
        internal bool Changed
        {
            get; private set;
        }
        internal BasketOperationsWindow(BasketOperationsStore store, BasketSnapshot plan, IReadOnlyList<ProductionOrder> orders, LayoutRules rules, int press, StackerFeedback equipmentFeedback = null)
        {
            this.store = store;
            this.plan = plan;
            this.orders = orders;
            this.rules = rules;
            this.press = press;
            this.equipmentFeedback = equipmentFeedback;
            InitializeComponent();
            OperatorHelpWindow.AttachTo(this);
            Heading.Text = "Basket operations · Press " + press;
            EquipmentFeedbackButton.IsEnabled = equipmentFeedback != null;
            PlanReference.Text = "Selected drawing: " + plan.DrawingTitle + ". Choose the physical basket from the equipment inventory.";
            Loaded += async (sender, args) => await InitializeAsync();
            Closing += (sender, args) => { if (busy) { args.Cancel = true; } };
            BasketChoice.SelectionChanged += (sender, args) =>
            {
                if (snapshot != null && (BasketChoice.SelectedItem as BasketInventoryItem)?.Id != snapshot.Basket.Id)
                {
                    SaveLayoutButton.IsEnabled = false;
                    ReadyButton.IsEnabled = false;
                    StatusMessage.Text = "Load the newly selected basket before saving.";
                }
            };
        }
        internal async Task InitializeAsync()
        {
            if (busy)
            {
                return;
            }

            busy = true;
            IsEnabled = false;
            try
            {
                var inventory = await store.LoadInventoryAsync();
                BasketChoice.ItemsSource = inventory;
                BasketChoice.SelectedItem = inventory.FirstOrDefault(row => row.PositionNumber == (press == 1 ? 900 : 910));
                StatusMessage.Text = BasketChoice.SelectedItem == null ? "No basket is currently reported in this press's stacker. Select and load the physical basket." : "Load the physical basket to review its saved layout and quantity defaults.";
            }
            catch (Exception error) { ShowError(error); }
            finally { busy = false; IsEnabled = true; }
            if (BasketChoice.SelectedItem != null)
            {
                await LoadSelectedAsync();
            }
        }
        private void ShowError(Exception error)
        {
            DatabaseFailed?.Invoke(error);
            StatusMessage.Text = error is UnauthorizedAccessException || error is EditConflictException || error is InvalidDataException ? error.Message : "The basket operation could not be confirmed. Your entries are retained.";
        }
        private async Task LoadSelectedAsync()
        {
            if (busy || pending != null)
            {
                return;
            }

            var selected = BasketChoice.SelectedItem as BasketInventoryItem;
            if (selected == null)
            {
                StatusMessage.Text = "Select a physical basket first.";
                return;
            }
            busy = true;
            IsEnabled = false;
            try
            {
                snapshot = await store.LoadAsync(selected, press, plan, orders);
                DatabaseRecovered?.Invoke();
                LayerGrid.ItemsSource = snapshot.Layers;
                QuantityGrid.ItemsSource = snapshot.Quantities;
                LocationInfo.Text = snapshot.Basket.Display + (snapshot.Basket.Locked == 1 ? " · Unlocked" : " · Locked/unknown lock state");
                StatusMessage.Text = snapshot.UnresolvedOrders > 0 ? "Some drawn profiles have no current production order; Ready is unavailable. Spacer settings can still be reviewed."
                    : snapshot.PendingFeedAvailable ? "Quantities use pending production data when available; review the actual counts." : "The pending quantity feed is unavailable. Review the calculated quantity defaults against the actual basket.";
                bool available = snapshot.Basket.Locked == 1 && snapshot.Basket.TargetNumber == 0 && snapshot.Basket.TargetIndex == 0
                    && snapshot.Basket.PositionNumber != (press == 1 ? 910 : 900);
                SaveLayoutButton.IsEnabled = available;
                ReadyButton.IsEnabled = available && snapshot.CompletionAllowed && snapshot.UnresolvedOrders == 0 && snapshot.Quantities.Count > 0 && snapshot.Basket.PositionNumber == (press == 1 ? 900 : 910);
                if (!available)
                {
                    StatusMessage.Text = "This basket is locked, has a pending move, or is assigned to the other press. Saving is unavailable; reload after its equipment state changes.";
                }
                else if (!snapshot.CompletionAllowed)
                {
                    StatusMessage.Text += " Ready requires the first planned basket with no more than 20 layers.";
                }
                else if (snapshot.Basket.PositionNumber != (press == 1 ? 900 : 910))
                {
                    StatusMessage.Text += " Ready is available only for the basket in this press's stacker.";
                }
            }
            catch (Exception error) { snapshot = null; SaveLayoutButton.IsEnabled = false; ReadyButton.IsEnabled = false; ShowError(error); }
            finally { busy = false; IsEnabled = true; }
        }
        private void UseCalculatedLayout(object sender, RoutedEventArgs e)
        {
            if (snapshot == null || busy || pending != null)
            {
                return;
            }

            var rows = new List<BasketLayerSettings>();
            for (int i = 1; i <= 20; i++)
            {
                var layer = plan.LayoutLayers?.FirstOrDefault(row => row.Layer == i);
                rows.Add(BasketLayerSettings.Create(i, layer?.Comb > 0, layer?.Spacers ?? new bool[8]));
            }
            LayerGrid.ItemsSource = rows;
        }
        private void ClearLayout(object sender, RoutedEventArgs e)
        {
            if (snapshot != null && !busy && pending == null)
            {
                LayerGrid.ItemsSource = Enumerable.Range(1, 20).Select(i => BasketLayerSettings.Create(i, false, new bool[8])).ToList();
            }
        }
        private void UseEquipmentFeedback(object sender, RoutedEventArgs e)
        {
            if (snapshot == null || busy || pending != null || equipmentFeedback == null)
            {
                return;
            }

            if (snapshot.Basket.PositionNumber != (press == 1 ? 900 : 910) || DateTime.UtcNow - equipmentFeedback.CapturedUtc > TimeSpan.FromSeconds(15))
            {
                StatusMessage.Text = "Return to equipment feedback and reopen the basket form to capture fresh settings for this press's stacker basket.";
                return;
            }
            LayerGrid.ItemsSource = equipmentFeedback.Layers().Concat(Enumerable.Range(16, 5).Select(i => BasketLayerSettings.Create(i, false, new bool[8]))).ToList();
            StatusMessage.Text = "Imported observed XOUT settings captured at " + equipmentFeedback.CapturedUtc.ToLocalTime().ToString("HH:mm:ss") + ". Review against the physical basket before saving. The legacy mapping provides 15 layers.";
        }
        private async Task Save(bool complete)
        {
            if (busy || snapshot == null)
            {
                return;
            }

            LayerGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            LayerGrid.CommitEdit(DataGridEditingUnit.Row, true);
            QuantityGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            QuantityGrid.CommitEdit(DataGridEditingUnit.Row, true);
            if (System.Windows.Media.VisualTreeHelper.GetChildrenCount(QuantityGrid) > 0 && HasValidationError(QuantityGrid))
            {
                StatusMessage.Text = "Correct the quantity entries before saving.";
                return;
            }
            var request = pending ?? new BasketOperationRequest
            {
                Snapshot = snapshot,
                Complete = complete,
                MaxWeight = rules.MaxBasketWeight,
                SpacerWeight = rules.SpacerWeight,
                Layers = LayerGrid.Items.Cast<BasketLayerSettings>().Select(row => row.Copy()).ToList(),
                Quantities = QuantityGrid.Items.Cast<BasketQuantityEntry>().Select(row => row.Copy()).ToList()
            };
            try
            {
                request.Validate();
            }
            catch (Exception error) { ShowError(error); return; }
            busy = true;
            IsEnabled = false;
            try
            {
                bool written = await store.SaveAsync(request);
                DatabaseRecovered?.Invoke();
                pending = null;
                Changed = true;
                StatusMessage.Text = written ? request.Complete ? "Basket ready confirmed. Layout and production quantities were saved." : "Basket spacer layout saved. No production quantities were added."
                    : "This confirmation is already reflected in the database. No quantities were added again.";
                if (request.Complete)
                {
                    ReadyButton.IsEnabled = false;
                    SaveLayoutButton.IsEnabled = false;
                    LayerGrid.IsReadOnly = true;
                    QuantityGrid.IsReadOnly = true;
                    LoadButton.IsEnabled = false;
                    BasketChoice.IsEnabled = false;
                }
                else
                {
                    snapshot = await store.LoadAsync(snapshot.Basket, press, plan, orders);
                    LayerGrid.ItemsSource = snapshot.Layers;
                    QuantityGrid.ItemsSource = snapshot.Quantities;
                    if (!request.Layers.Any(row => row.Active))
                    {
                        StatusMessage.Text = "The saved spacer override was cleared. Calculated defaults are now shown for review. No quantities were added.";
                    }
                }
            }
            catch (UnauthorizedAccessException error) { ShowError(error); }
            catch (EditConflictException error) { ShowError(error); }
            catch (InvalidDataException error) { ShowError(error); }
            catch (Exception error)
            {
                DatabaseFailed?.Invoke(error);
                pending = request;
                Changed = true;
                LayerGrid.IsReadOnly = true;
                QuantityGrid.IsReadOnly = true;
                BasketChoice.IsEnabled = false;
                LoadButton.IsEnabled = false;
                SaveLayoutButton.IsEnabled = !request.Complete;
                ReadyButton.IsEnabled = request.Complete;
                StatusMessage.Text = "Save could not be confirmed. Entries are locked for a safe check/retry of the same request. Click the same save action to check or retry; quantities will not be added again if its requested state is already present.";
            }
            finally { busy = false; IsEnabled = true; }
        }
        private static bool HasValidationError(DependencyObject root)
        {
            if (Validation.GetHasError(root))
            {
                return true;
            }

            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            {
                if (HasValidationError(System.Windows.Media.VisualTreeHelper.GetChild(root, i)))
                {
                    return true;
                }
            }

            return false;
        }
        private async void LoadBasket(object sender, RoutedEventArgs e)
        {
            await LoadSelectedAsync();
        }
        private async void SaveLayout(object sender, RoutedEventArgs e)
        {
            await Save(false);
        }
        private async void ConfirmReady(object sender, RoutedEventArgs e)
        {
            await Save(true);
        }
    }
}
