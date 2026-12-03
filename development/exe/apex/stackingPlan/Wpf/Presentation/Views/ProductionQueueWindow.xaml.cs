using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace ApexStackPlan.Wpf
{
    public partial class ProductionQueueWindow : Window, IOperatorDatabaseAlerts
    {
        public event Action<Exception> DatabaseFailed;
        public event Action DatabaseRecovered;
        private readonly ProductionQueueStore store;
        private readonly OperatorSession user;
        private readonly int press;
        private bool busy;
        private bool requireReload;
        private QueueProductionRow selected;
        internal bool Changed
        {
            get; private set;
        }
        internal ProductionQueueWindow(string connectionString, OperatorSession user, int press, string temperSource = null)
        {
            this.user = user;
            this.press = press;
            store = new ProductionQueueStore(connectionString, user, temperSource);
            InitializeComponent();
            QueueTitle.Text = "Production queue · Press " + press + " · " + user.Name;
            PreviewKeyDown += async (sender, args) =>
            {
                var action = OperatorShortcuts.Resolve(args);
                if (args.IsRepeat && action != OperatorAction.None)
                {
                    args.Handled = true;
                    return;
                }
                if (action == OperatorAction.Help || action == OperatorAction.About)
                {
                    args.Handled = true;
                    OperatorHelpWindow.ShowFor(this, action == OperatorAction.About);
                    return;
                }
                if (action != OperatorAction.Refresh && action != OperatorAction.Earlier && action != OperatorAction.Later && action != OperatorAction.Next && action != OperatorAction.Delete && action != OperatorAction.Virtual)
                {
                    return;
                }

                args.Handled = true;
                if (busy || !RequireCleanTyping())
                {
                    return;
                }

                if (action == OperatorAction.Refresh)
                {
                    await RefreshRows();
                }
                else if (action == OperatorAction.Earlier)
                {
                    MoveUp(this, null);
                }
                else if (action == OperatorAction.Later)
                {
                    MoveDown(this, null);
                }
                else if (action == OperatorAction.Delete)
                {
                    DeleteSelected(this, null);
                }
                else if (action == OperatorAction.Next && selected != null)
                {
                    if (MessageBox.Show(this, "Make " + selected.So + " (die " + selected.Die + ") the next unstarted job?", "Mark as next", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
                    {
                        MarkNext(this, null);
                    }
                }
                else if (action == OperatorAction.Virtual)
                {
                    var dialog = new VirtualProductionWindow(press) { Owner = this };
                    if (dialog.ShowDialog() == true)
                    {
                        await Write(() => store.CreateVirtualAsync(press, dialog.Die));
                    }
                }
            };
            Loaded += async (sender, args) => await RefreshRows();
            Closing += (sender, args) => { if (busy) { args.Cancel = true; } };
        }
        private async Task<bool> RefreshRows()
        {
            if (store == null || busy || StatusFilter == null)
            {
                return false;
            }

            busy = true;
            IsEnabled = false;
            try
            {
                int status = int.Parse((string)((ComboBoxItem)StatusFilter.SelectedItem).Tag);
                int selectedId = selected?.Id ?? 0;
                TemperInput.ItemsSource = await store.LoadTempersAsync();
                QueueRows.ItemsSource = await store.LoadAsync(press, status);
                DatabaseRecovered?.Invoke();
                QueueStatus.Text = "Loaded " + QueueRows.Items.Count + " rows (up to 500). Select a row to edit.";
                requireReload = false;
                if (QueueRows.Items.Count > 0)
                {
                    QueueRows.SelectedItem = QueueRows.Items.Cast<QueueProductionRow>().FirstOrDefault(row => row.Id == selectedId) ?? QueueRows.Items[0];
                }

                SelectOrder(QueueRows, null);
                return true;
            }
            catch (Exception error) { Error(error); return false; }
            finally { busy = false; IsEnabled = true; }
        }
        private void SelectOrder(object sender, SelectionChangedEventArgs e)
        {
            selected = QueueRows.SelectedItem as QueueProductionRow;
            if (selected == null)
            {
                SaveOrderButton.IsEnabled = false;
                UpButton.IsEnabled = false;
                DownButton.IsEnabled = false;
                NextButton.IsEnabled = false;
                DeleteButton.IsEnabled = false;
                return;
            }
            SelectedTitle.Text = "SO " + selected.So + " · Die " + selected.Die + " · " + (selected.IsVirtual ? "Virtual production" : "Imported production");
            StatusInput.SelectedItem = StatusInput.Items.Cast<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == selected.Status.ToString());
            foreach (ComboBoxItem item in StatusInput.Items)
            {
                item.IsEnabled = (string)item.Tag == "0" || ((string)item.Tag == "1" && user.Has(OperatorRole.Press)) || ((string)item.Tag == "2" && user.Has(OperatorRole.Stacker));
            }

            TotalInput.Text = selected.Total.ToString();
            BasketInput.Text = selected.InBaskets.ToString();
            TemperInput.SelectedItem = selected.Temper;
            LengthInput.Text = selected.Length.ToString();
            DensityInput.Text = selected.Density.ToString("0.00", CultureInfo.CurrentCulture);
            DoubleInput.IsChecked = LegacyProductionRules.IsDouble(selected.DoubleLengthCode, selected.Length);
            TotalInput.IsEnabled = user.Has(OperatorRole.Office | OperatorRole.Stacker);
            BasketInput.IsEnabled = user.Has(OperatorRole.Stacker);
            TemperInput.IsEnabled = LengthInput.IsEnabled = DensityInput.IsEnabled = selected.IsVirtual && user.Has(OperatorRole.Office);
            DoubleInput.IsEnabled = user.Has(OperatorRole.Office);
            SaveOrderButton.IsEnabled = true;
            UpButton.IsEnabled = DownButton.IsEnabled = NextButton.IsEnabled = selected.Status == 0;
            DeleteButton.IsEnabled = !requireReload && ProductionQueueStore.CanDelete(selected);
        }
        private void Error(Exception error)
        {
            DatabaseFailed?.Invoke(error);
            QueueStatus.Text = error is UnauthorizedAccessException || error is EditConflictException || error is InvalidDataException ? error.Message
                : "The operation could not be confirmed. Refresh before retrying; your current input is retained.";
        }
        private async Task Write(Func<Task> action)
        {
            if (busy)
            {
                return;
            }

            if (requireReload)
            {
                QueueStatus.Text = "Refresh the queue before making another change.";
                return;
            }
            busy = true;
            IsEnabled = false;
            bool success = false;
            try
            {
                await action();
                DatabaseRecovered?.Invoke();
                Changed = true;
                success = true;
                requireReload = true;
            }
            catch (Exception error) { Error(error); if (!(error is UnauthorizedAccessException) && !(error is InvalidDataException) && !(error is EditConflictException)) { requireReload = true; Changed = true; } }
            finally { busy = false; IsEnabled = true; }
            if (success)
            {
                QueueStatus.Text = await RefreshRows() ? "Saved · Production queue refreshed." : "Saved · Reload failed. Refresh the queue before editing again.";
            }
        }
        private async void SaveOrder(object sender, RoutedEventArgs e)
        {
            if (selected == null)
            {
                return;
            }

            int total, baskets, length;
            double density;
            if (!int.TryParse(TotalInput.Text, out total) || !int.TryParse(BasketInput.Text, out baskets) || !int.TryParse(LengthInput.Text, out length)
                || !double.TryParse(DensityInput.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out density) || StatusInput.SelectedItem == null)
            {
                QueueStatus.Text = "Enter valid numbers and select a status.";
                return;
            }
            var desired = selected.Copy();
            desired.Total = total;
            desired.InBaskets = baskets;
            desired.Length = length;
            if (DensityInput.IsEnabled && DensityInput.Text != selected.Density.ToString("0.00", CultureInfo.CurrentCulture))
            {
                desired.Density = Math.Round(density, 2, MidpointRounding.AwayFromZero);
            }

            desired.Temper = TemperInput.IsEnabled && TemperInput.SelectedItem != null ? Convert.ToString(TemperInput.SelectedItem).Trim() : selected.Temper;
            desired.Status = int.Parse((string)((ComboBoxItem)StatusInput.SelectedItem).Tag);
            // Preserve legacy unknown/import codes unless the operator changes the checkbox.
            if ((DoubleInput.IsChecked == true) != (LegacyProductionRules.IsDouble(selected.DoubleLengthCode, selected.Length)))
            {
                desired.DoubleLengthCode = DoubleInput.IsChecked == true ? 2 : 1;
            }

            await Write(() => store.SaveAsync(selected, desired));
        }
        private async void MoveUp(object sender, RoutedEventArgs e)
        {
            if (!RequireCleanTyping())
            {
                return;
            }

            int index = QueueRows.SelectedIndex;
            if (selected != null && index > 0)
            {
                var target = QueueRows.Items[index - 1] as QueueProductionRow;
                await Write(() => store.MoveBeforeAsync(selected, target, false));
            }
        }
        private async void MoveDown(object sender, RoutedEventArgs e)
        {
            if (!RequireCleanTyping())
            {
                return;
            }

            int index = QueueRows.SelectedIndex;
            if (selected != null && index + 1 < QueueRows.Items.Count)
            {
                var next = QueueRows.Items[index + 1] as QueueProductionRow;
                var target = selected;
                await Write(() => store.MoveBeforeAsync(next, target, false));
            }
        }
        private async void MarkNext(object sender, RoutedEventArgs e)
        {
            if (selected != null && RequireCleanTyping())
            {
                await Write(() => store.MoveBeforeAsync(selected, null, true));
            }
        }
        private async void CreateVirtual(object sender, RoutedEventArgs e)
        {
            if (!RequireCleanTyping())
            {
                return;
            }

            int die;
            if (!int.TryParse(NewDieInput.Text, out die))
            {
                QueueStatus.Text = "Enter a valid die number.";
                return;
            }
            await Write(() => store.CreateVirtualAsync(press, die));
        }
        internal bool RequireCleanTyping()
        {
            if (selected == null)
            {
                return true;
            }

            bool dirty = TotalInput.Text.Trim() != selected.Total.ToString() || BasketInput.Text.Trim() != selected.InBaskets.ToString()
                || (TemperInput.SelectedItem != null && Convert.ToString(TemperInput.SelectedItem).Trim() != selected.Temper) || LengthInput.Text.Trim() != selected.Length.ToString()
                || DensityInput.Text.Trim() != selected.Density.ToString("0.00", CultureInfo.CurrentCulture)
                || (DoubleInput.IsChecked == true) != (LegacyProductionRules.IsDouble(selected.DoubleLengthCode, selected.Length))
                || (StatusInput.SelectedItem as ComboBoxItem)?.Tag as string != selected.Status.ToString();
            if (dirty)
            {
                QueueStatus.Text = "Save order changes, or use Refresh to discard typed values, before changing the queue.";
            }

            return !dirty;
        }
        private async void DeleteSelected(object sender, RoutedEventArgs args)
        {
            if (busy || requireReload || !RequireCleanTyping() || !ProductionQueueStore.CanDelete(selected))
            {
                return;
            }

            var expected = selected.Copy();
            if (!OperatorDialogs.ConfirmDeletion(this, expected))
            {
                return;
            }

            string outcome = null;
            await Write(async () => { outcome = await ProductionDeletion.DeleteAsync(store, user, expected); });
            if (outcome != null)
            {
                QueueStatus.Text = outcome + (requireReload ? " Refresh is required before another change." : " Queue refreshed.");
            }
        }
        private void ShowHelp(object sender, RoutedEventArgs args)
        {
            OperatorHelpWindow.ShowFor(this);
        }
        private void LengthChanged(object sender, RoutedEventArgs e)
        {
            int length;
            if (selected?.IsVirtual == true && LengthInput.IsEnabled && int.TryParse(LengthInput.Text, out length) && length != selected.Length)
            {
                DoubleInput.IsChecked = length < 3352.8;
            }
        }
        private async void Reload(object sender, RoutedEventArgs e)
        {
            await RefreshRows();
        }
        private async void FilterChanged(object sender, SelectionChangedEventArgs e)
        {
            if (IsLoaded)
            {
                await RefreshRows();
            }
        }
    }
}
