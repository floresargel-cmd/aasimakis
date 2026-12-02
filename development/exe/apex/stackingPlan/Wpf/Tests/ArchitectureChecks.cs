using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ApexStackPlan.Wpf.Application;
using ApexStackPlan.Wpf.Presentation.ViewModels;

namespace ApexStackPlan.Wpf.Tests
{
    internal static class ArchitectureChecks
    {
        private sealed class FakeRepository : IProductionWriteRepository
        {
            internal int Calls;
            internal QueueProductionRow Original, Desired;
            internal DatabaseEditBatch Batch;
            public Task SaveAsync(QueueProductionRow original, QueueProductionRow desired, DatabaseEditBatch additionalEdits, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Calls++;
                Original = original;
                Desired = desired;
                Batch = additionalEdits;
                return Task.CompletedTask;
            }
        }

        internal static async Task VerifyAsync()
        {
            var model = new DashboardViewModel();
            int changes = 0;
            model.PropertyChanged += (sender, args) => { if (args.PropertyName == nameof(DashboardViewModel.ClockLabelText)) { changes++; } };
            model.ClockLabelText = "Now: 12:00:00 | Next: 12:02:00";
            model.ClockLabelText = model.ClockLabelText;
            Check(changes == 1, "View model must notify bindings exactly once for a changed property.");

            var repository = new FakeRepository();
            var controller = new ProductionController(repository, OperatorRole.Office | OperatorRole.Stacker);
            var original = new QueueProductionRow { Id = 1, So = "fixture", Die = 1, Press = 1, Status = 0, Total = 10, Length = 6000, Density = 0.2, DoubleLengthCode = 1 };
            var desired = original.Copy();
            desired.Total = 12;
            await controller.SaveAsync(original, desired, null, CancellationToken.None);
            Check(repository.Calls == 1 && repository.Desired.Total == 12 && !ReferenceEquals(repository.Original, original) && !ReferenceEquals(repository.Desired, desired), "Controller must coordinate repository writes through its contract and captured values.");
            bool denied = false;
            try
            {
                await new ProductionController(repository, OperatorRole.Press).SaveAsync(original, desired, null, CancellationToken.None);
            }
            catch (UnauthorizedAccessException) { denied = true; }
            Check(denied && repository.Calls == 1, "Application validation must precede persistence.");
            using (var cancellation = new CancellationTokenSource())
            {
                cancellation.Cancel();
                bool stopped = false;
                try
                {
                    await controller.SaveAsync(original, desired, null, cancellation.Token);
                }
                catch (OperationCanceledException) { stopped = true; }
                Check(stopped && repository.Calls == 1, "Controller cancellation must not call persistence.");
            }
            var batch = new DatabaseEditBatch();
            batch.Profiles.Add(new ProfileDatabaseEdit
            {
                Die = 1,
                Original = new System.Collections.Generic.Dictionary<string, object> { { "angle", 0.0 } },
                Desired = new System.Collections.Generic.Dictionary<string, object> { { "angle", 30.0 } }
            });
            await controller.SaveAsync(original, desired, batch, CancellationToken.None);
            batch.Profiles[0].Desired["angle"] = 90.0;
            Check(!ReferenceEquals(batch, repository.Batch) && Convert.ToDouble(repository.Batch.Profiles[0].Desired["angle"]) == 30.0,
                "Retries must use captured edit values instead of mutable view-model dictionaries.");
            var window = new MainWindow();
            window.ViewModel.ClockLabelText = "Now: 12:00:00 | Next: 12:02:00";
            window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            window.ClockLabel.GetBindingExpression(System.Windows.Controls.TextBlock.TextProperty)?.UpdateTarget();
            Check(ReferenceEquals(window.DataContext, window.ViewModel) && window.ClockLabel.Text == window.ViewModel.ClockLabelText,
                "Dashboard binding state: window=" + ReferenceEquals(window.DataContext, window.ViewModel)
                + "; label=" + ReferenceEquals(window.ClockLabel.DataContext, window.ViewModel)
                + "; binding=" + window.ClockLabel.GetBindingExpression(System.Windows.Controls.TextBlock.TextProperty)?.Status
                + "; actual=" + window.ClockLabel.Text + "; expected=" + window.ViewModel.ClockLabelText);
            window.Close();
        }

        private static void Check(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidDataException(message);
            }
        }
    }
}
