using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace ApexStackPlan.Wpf
{
    public partial class OvenPlanningWindow : Window, IOperatorDatabaseAlerts
    {
        public event Action<Exception> DatabaseFailed;
        public event Action DatabaseRecovered;
        private readonly Func<CancellationToken, Task<OvenPlanningData>> load;
        private readonly Func<bool> canEdit;
        private readonly Func<OvenProfileGroup, OvenProfileGroup, Task> reorder;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        private bool busy, invalidated, stale = true;
        private string operationNotice;
        internal bool Saving
        {
            get; private set;
        }
        internal OvenPlanningWindow(int press, Func<CancellationToken, Task<OvenPlanningData>> load, Func<bool> canEdit, Func<OvenProfileGroup, OvenProfileGroup, Task> reorder)
        {
            InitializeComponent();
            OperatorHelpWindow.AttachTo(this);
            this.load = load;
            this.canEdit = canEdit;
            this.reorder = reorder;
            Heading.Text = "Oven planning · Press " + press;
            Loaded += async (sender, args) => { await RefreshAsync(); if (!invalidated) { timer.Start(); } };
            timer.Tick += async (sender, args) => await RefreshAsync();
            Closing += (sender, args) => { if (Saving) { args.Cancel = true; Status.Text = "Finishing the production queue change…"; } };
            Closed += (sender, args) => { timer.Stop(); lifetime.Cancel(); };
            PreviewKeyDown += async (sender, args) => { if (args.Key == System.Windows.Input.Key.F5) { args.Handled = true; await RefreshAsync(); } };
            Drawing.ProfileSelected += profile => { Drawing.Selected = profile; SelectionDetails.Text = profile.Caption + " · " + profile.Details; };
            Drawing.OrderDropped += async (source, target) => await ReorderAsync(source, target);
        }
        internal void UpdatePermissions()
        {
            Drawing.CanReorder = !invalidated && !stale && !Saving && !busy && canEdit();
            ReorderHint.Text = Drawing.CanReorder ? "Drag an order's profiles onto another order to insert it before that order. Scroll to zoom; middle-drag to pan."
                : busy ? "Refreshing saved production and occupancy…" : "Queue changes require a live application sign-in and saved/reset profile edits. Scroll to zoom; middle-drag to pan.";
        }
        internal void Invalidate(string reason)
        {
            invalidated = true;
            stale = true;
            timer.Stop();
            lifetime.Cancel();
            RefreshButton.IsEnabled = false;
            Status.Text = reason + " Close and reopen oven planning for the current production source.";
            UpdatePermissions();
        }
        internal async Task RefreshAsync()
        {
            if (busy || Saving || invalidated || Drawing.IsDragging)
            {
                return;
            }

            busy = true;
            RefreshButton.IsEnabled = false;
            UpdatePermissions();
            try
            {
                var next = await load(lifetime.Token);
                if (invalidated || lifetime.IsCancellationRequested)
                {
                    return;
                }

                Drawing.Plan = next.Plan;
                stale = false;
                DatabaseRecovered?.Invoke();
                var groups = next.Plan.Batches.SelectMany(batch => batch.Stacks).SelectMany(stack => stack.Planned).SelectMany(basket => basket.Profiles)
                    .GroupBy(group => new { group.ProductionId, group.So, group.Die }).Select(group => new OvenProfileGroup
                    {
                        ProductionId = group.Key.ProductionId,
                        So = group.Key.So,
                        Die = group.Key.Die,
                        Length = group.First().Length,
                        Quantity = group.Sum(row => row.Quantity),
                        QueueRow = group.First().QueueRow,
                        IncompleteOutline = group.Any(row => row.IncompleteOutline)
                    }).ToList();
                int selected = (Orders.SelectedItem as OvenProfileGroup)?.ProductionId ?? 0;
                Orders.ItemsSource = groups;
                Orders.SelectedItem = groups.FirstOrDefault(group => selected > 0 && group.ProductionId == selected);
                SourceLabel.Text = "Saved production · " + next.Production.RefreshedAt.ToString("yyyy-MM-dd HH:mm:ss") + " · Entrance read " + next.Inventory.CapturedUtc.ToLocalTime().ToString("HH:mm:ss") + " · Positions " + string.Join(", ", next.Inventory.Positions ?? new int[0]);
                Status.Text = next.Plan.PlannedCount + " planned baskets · " + next.Inventory.Baskets.Count + " observed entrance baskets" + (next.Inventory.Known ? "" : " (incomplete)") + " · " + (next.Plan.Batches.Count - 1) + " future batches"
                    + (next.Plan.Notice == null ? "" : " · " + next.Plan.Notice) + (operationNotice == null ? "" : " · " + operationNotice);
                Unassigned.Text = string.Join("\n", next.Plan.Unassigned.Select(basket => basket.Caption + ": " + basket.InvalidReason));
                if (next.Production.Future.UnplannedPieces > 0)
                {
                    Unassigned.Text += "\nProduction scheduler: " + next.Production.Future.UnplannedPieces + " pieces remain unplanned.";
                }

                if (groups.Any(group => group.IncompleteOutline))
                {
                    Unassigned.Text += "\nSome profile drawings are unavailable. Placement uses known cut lengths; missing outlines are not invented.";
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { DatabaseFailed?.Invoke(error); stale = true; Status.Text = (error is InvalidDataException ? error.Message : "Oven planning could not refresh. Previous data is stale; queue changes are disabled.") + (operationNotice == null ? "" : " " + operationNotice); }
            finally { busy = false; RefreshButton.IsEnabled = !invalidated; UpdatePermissions(); }
        }
        private async Task ReorderAsync(OvenProfileGroup source, OvenProfileGroup target)
        {
            if (Saving || busy || stale || invalidated || !canEdit() || source.QueueRow == null || target.QueueRow == null)
            {
                return;
            }

            Saving = true;
            UpdatePermissions();
            string notice = null;
            try
            {
                if (MessageBox.Show(this, "Insert " + source.So + " (die " + source.Die + ") before " + target.So + "?", "Change production sequence", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                {
                    return;
                }

                if (invalidated || !canEdit())
                {
                    return;
                }

                await reorder(source, target);
                stale = true;
                notice = "Queue order saved.";
                Status.Text = "Queue order saved. Recalculating oven placement…";
            }
            catch (Exception error) { DatabaseFailed?.Invoke(error); stale = true; notice = error is EditConflictException || error is UnauthorizedAccessException || error is InvalidDataException ? error.Message : "Queue change could not be confirmed. Inspect the refreshed saved sequence before trying again."; Status.Text = notice; }
            finally { Saving = false; UpdatePermissions(); }
            operationNotice = notice;
            await RefreshAsync();
        }
        private async void Refresh(object sender, RoutedEventArgs args)
        {
            await RefreshAsync();
        }
        private void Fit(object sender, RoutedEventArgs args)
        {
            Drawing.Reset();
        }
        private void SelectOrder(object sender, SelectionChangedEventArgs args)
        {
            if (Orders.SelectedItem is OvenProfileGroup group)
            {
                Drawing.Selected = group;
                SelectionDetails.Text = group.Caption + " · " + group.Details;
            }
        }
    }
}
