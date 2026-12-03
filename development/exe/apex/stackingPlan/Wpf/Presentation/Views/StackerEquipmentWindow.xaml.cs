using System;
using ApexStackPlan.Wpf.Infrastructure.Data;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace ApexStackPlan.Wpf
{
    public partial class StackerEquipmentWindow : Window
    {
        private readonly StackerPlcSettings settings;
        private readonly Func<Task> authorize;
        private readonly Func<Task> verifyPlan;
        private readonly Func<StackerFeedback, Task> basketOperations;
        private readonly int[] first, second;
        private readonly Func<CancellationToken, Task<StackerCommandPlan>> loadProduction;
        private readonly Func<Task> acquireOwnership;
        private readonly Action releaseOwnership;
        private readonly int refreshSeconds;
        private readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(750) };
        private StackerPlcSession session;
        private bool busy, closed;
        private bool invalidated;
        private bool _destinationHeld;
        private DateTime _nextDestinationCheck;
        private AutomaticPlanPublisher automatic;
        private CancellationTokenSource manualPublish;
        internal event Action<string> EquipmentStatusChanged;
        internal event Action Faulted;
        internal event Action Recovered;
        internal bool AutomaticActive
        {
            get
            {
                return automatic?.Armed == true;
            }
        }
        private DateTime lastAuthorization;
        internal StackerEquipmentWindow(StackerPlcSettings settings, BasketSnapshot[] plan, Func<Task> authorize, Func<Task> verifyPlan, Func<StackerFeedback, Task> basketOperations,
            Func<CancellationToken, Task<StackerCommandPlan>> loadProduction = null, Func<Task> acquireOwnership = null, Action releaseOwnership = null, int refreshSeconds = 5)
        {
            InitializeComponent();
            OperatorHelpWindow.AttachTo(this);
            this.settings = settings;
            this.authorize = authorize;
            this.verifyPlan = verifyPlan;
            this.basketOperations = basketOperations;
            FeedbackGrid.AutoGeneratingColumn += (sender, args) =>
            {
                var checkbox = args.Column as System.Windows.Controls.DataGridCheckBoxColumn;
                if (checkbox != null)
                {
                    checkbox.ElementStyle = (Style)FindResource("HmiGridCheckBox");
                }
            };
            this.loadProduction = loadProduction;
            this.acquireOwnership = acquireOwnership;
            this.releaseOwnership = releaseOwnership ?? (() => { });
            this.refreshSeconds = refreshSeconds;
            Endpoint.Text = "Press " + settings.Press + " · " + settings.Host + ":" + settings.Port + " · XIN / XOUT · " + (settings.Enabled ? "Configured" : "Disabled in App.config");
            try
            {
                first = StackerPlcSession.Encode(plan.ElementAtOrDefault(0));
                second = StackerPlcSession.Encode(plan.ElementAtOrDefault(1));
                CommandSummary.Text = "Reviewed first two planned baskets: " + string.Join(" · ", plan.Take(2).Select(basket => basket.DrawingTitle)) + ". Command banks: XIN[1–16] and XIN[21–36].";
                if (plan.Length == 0)
                {
                    first = null;
                    second = null;
                    CommandSummary.Text = "No stacking plan is available to send.";
                }
            }
            catch (InvalidDataException error) { first = null; second = null; CommandSummary.Text = error.Message; }
            timer.Tick += async (sender, args) => await PollAsync();
            Closed += (sender, args) => { closed = true; Stop(); };
            PreviewKeyDown += (sender, args) => { if (args.Key == System.Windows.Input.Key.Escape) { args.Handled = true; Close(); } };
            Closing += (sender, args) => { if (busy && !invalidated) { args.Cancel = true; Status.Text = "Waiting for the equipment request to finish…"; } };
        }
        private void Stop()
        {
            timer.Stop();
            manualPublish?.Cancel();
            automatic?.Dispose();
            automatic = null;
            session?.Dispose();
            session = null;
            releaseOwnership();
            SendButton.IsEnabled = false;
            BasketButton.IsEnabled = false;
            AutomaticButton.IsEnabled = false;
            StopPublishingButton.IsEnabled = false;
            FeedbackGrid.ItemsSource = null;
            FeedbackTime.Text = "No live equipment feedback.";
            EquipmentStatusChanged?.Invoke("Equipment · Disconnected");
            AutomaticStatus.Text = "Automatic mode is off. Reconnect and start explicitly to resume publishing.";
        }
        internal void Invalidate(string reason)
        {
            invalidated = true;
            Stop();
            ConnectButton.IsEnabled = false;
            Status.Text = reason + " Close equipment and reopen it for the current live session.";
        }
        internal void HoldForDestination(string message)
        {
            _destinationHeld = true;
            manualPublish?.Cancel();
            automatic?.HoldForDestination(message);
            session?.StopPublishing();
            releaseOwnership();
            AutomaticStatus.Text = "Destination change - waiting for a replacement physical basket. Existing automatic mode will continue when verified.";
            Status.Foreground = System.Windows.Media.Brushes.DarkRed;
            Status.Text = message;
            EquipmentStatusChanged?.Invoke("Equipment · Destination hold");
            SendButton.IsEnabled = false;
            AutomaticButton.IsEnabled = false;
        }

        internal void ObserveDestinationStatus(DestinationChangeStatus status)
        {
            _destinationHeld = status.Blocked;
            if (_destinationHeld)
            {
                SendButton.IsEnabled = false;
                AutomaticButton.IsEnabled = false;
            }
            else if (session?.Feedback != null)
            {
                Show(session.Feedback);
            }
        }

        private void Error(Exception error)
        {
            for (var cause = error; cause != null; cause = cause.InnerException)
            {
                if (cause is DestinationChangeBlockedException)
                {
                    HoldForDestination(cause.Message);
                    return;
                }
            }
            ApplicationLog.Error("Equipment connection or command failed; Press " + settings.Press + ".", error);
            Faulted?.Invoke();
            Stop();
            Status.Foreground = System.Windows.Media.Brushes.DarkRed;
            Status.Text = error is InvalidDataException || error is UnauthorizedAccessException ? error.Message : "Equipment connection failed or the result is unknown. Inspect equipment state before another send.";
        }
        private void HandleStoppedOperation()
        {
            if (invalidated)
            {
                return;
            }

            releaseOwnership();
            if (session?.Healthy == true)
            {
                Status.Text = "Publishing stopped. Monitoring continues.";
                Show(session.Feedback);
            }
            else
            {
                Error(new InvalidDataException("Publishing was interrupted. Reconnect and inspect equipment for a partially applied command before sending again."));
            }
        }
        private async void Connect(object sender, RoutedEventArgs args)
        {
            await ConnectAsync();
        }
        internal async Task ConnectAsync()
        {
            if (busy || invalidated)
            {
                return;
            }

            Stop();
            busy = true;
            try
            {
                session = new StackerPlcSession(settings);
                var observed = await session.ConnectAsync(settings);
                if (closed || invalidated)
                {
                    return;
                }

                if (authorize != null && loadProduction != null && acquireOwnership != null)
                {
                    automatic = new AutomaticPlanPublisher(session, settings.Press, refreshSeconds, authorize, acquireOwnership, releaseOwnership, loadProduction);
                }

                Show(observed);
                Status.Foreground = System.Windows.Media.Brushes.DarkGreen;
                ApplicationLog.Info("Equipment connected for monitoring; Press " + settings.Press + ".");
                Status.Text = "Connected · Read-only feedback. No commands sent.";
                timer.Start();
            }
            catch (Exception error) { Error(error); }
            finally { busy = false; }
        }
        private void Disconnect(object sender, RoutedEventArgs args)
        {
            if (!busy)
            {
                Stop();
                ApplicationLog.Info("Equipment disconnected; command heartbeat stopped; Press " + settings.Press + ".");
                Status.Text = "Disconnected. Command heartbeat stopped.";
            }
        }
        private void Show(StackerFeedback observed)
        {
            Recovered?.Invoke();
            var displayedWords = automatic?.CurrentPlan?.First ?? first;
            FeedbackGrid.ItemsSource = observed.Layers().Select(row => new
            {
                Layer = row.Layer,
                OnComb = row.InComb,
                Spacer1 = row.Sp1,
                Spacer2 = row.Sp2,
                Spacer3 = row.Sp3,
                Spacer4 = row.Sp4,
                Spacer5 = row.Sp5,
                Spacer6 = row.Sp6,
                Spacer7 = row.Sp7,
                Spacer8 = row.Sp8,
                FeedbackWord = observed.Output[row.Layer],
                InputWord = observed.Input[row.Layer],
                PlanWord = displayedWords == null ? "—" : displayedWords[row.Layer - 1].ToString()
            }).ToList();
            FeedbackTime.Text = "Last equipment read · " + observed.CapturedUtc.ToLocalTime().ToString("HH:mm:ss") + " · Feedback comb mask " + observed.Output[16] + " · Input comb mask " + observed.Input[16];
            bool destinationHeld = _destinationHeld || automatic?.DestinationHeld == true;
            SendButton.IsEnabled = !destinationHeld && authorize != null && first != null && session?.Healthy == true && !AutomaticActive;
            AutomaticButton.IsEnabled = !destinationHeld && automatic != null && session?.Healthy == true && !AutomaticActive;
            StopPublishingButton.IsEnabled = session?.Publishing == true || AutomaticActive;
            BasketButton.IsEnabled = basketOperations != null && session?.Healthy == true;
            EquipmentStatusChanged?.Invoke(destinationHeld ? "Equipment · Destination hold" : AutomaticActive ? "Equipment · Automatic publishing" : session?.Publishing == true ? "Equipment · Manual command active" : "Equipment · Monitoring");
        }
        private async Task PollAsync()
        {
            if (busy || session == null)
            {
                return;
            }

            busy = true;
            var activeSession = session;
            try
            {
                var observed = await activeSession.PollAsync();
                if (closed || invalidated || session != activeSession)
                {
                    return;
                }

                if (AutomaticActive)
                {
                    bool wasHeld = automatic.DestinationHeld;
                    await automatic.TickAsync();
                    if (wasHeld && !automatic.DestinationHeld)
                    {
                        Status.Foreground = System.Windows.Media.Brushes.DarkGreen;
                        Status.Text = "Physical basket replacement verified. Automatic production continued with a fresh plan.";
                    }
                    observed = session.Feedback;
                    _destinationHeld = automatic.DestinationHeld;
                    AutomaticStatus.Text = automatic.DestinationHeld ? automatic.DestinationHoldMessage : "Automatic publishing · " + automatic.CurrentPlan.Caption + " · Database capture " + automatic.CurrentPlan.CapturedUtc.ToLocalTime().ToString("HH:mm:ss") + " · " + automatic.PublishCount + " plans sent";
                }
                else if (_destinationHeld && authorize != null && DateTime.UtcNow >= _nextDestinationCheck)
                {
                    _nextDestinationCheck = DateTime.UtcNow.AddSeconds(2);
                    await authorize();
                    _destinationHeld = false;
                    Status.Text = "Basket change verified. Monitoring continues.";
                }
                else if (session.Publishing && DateTime.UtcNow - lastAuthorization >= TimeSpan.FromSeconds(5))
                {
                    await authorize();
                    lastAuthorization = DateTime.UtcNow;
                    await session.HeartbeatAsync();
                }
                Show(observed);
            }
            catch (OperationCanceledException) { HandleStoppedOperation(); }
            catch (Exception error) { Error(error); }
            finally { busy = false; }
        }
        private async void Send(object sender, RoutedEventArgs args)
        {
            if (busy || _destinationHeld || session == null || first == null || authorize == null || AutomaticActive)
            {
                return;
            }

            busy = true;
            SendButton.IsEnabled = false;
            var operation = manualPublish = new CancellationTokenSource();
            try
            {
                StopPublishingButton.IsEnabled = true;
                await authorize();
                await verifyPlan();
                lastAuthorization = DateTime.UtcNow;
                operation.Token.ThrowIfCancellationRequested();
                await session.PollAsync();
                operation.Token.ThrowIfCancellationRequested();
                await session.PublishAsync(first, second, operation.Token);
                ApplicationLog.Info("Manual equipment command acknowledged and read back; Press " + settings.Press + ".");
                Show(session.Feedback);
                Status.Foreground = System.Windows.Media.Brushes.DarkGreen;
                Status.Text = "PLC write acknowledged · Both command banks match XIN readback. XOUT equipment feedback continues below. Heartbeat is active while this window remains connected.";
            }
            catch (OperationCanceledException) { HandleStoppedOperation(); }
            catch (Exception error) { Error(error); }
            finally { manualPublish = null; operation.Dispose(); busy = false; }
        }
        private async void StartAutomatic(object sender, RoutedEventArgs args)
        {
            await StartAutomaticAsync();
        }
        internal async Task StartAutomaticAsync()
        {
            if (busy || _destinationHeld || automatic == null || invalidated)
            {
                return;
            }

            busy = true;
            try
            {
                StopPublishingButton.IsEnabled = true;
                Status.Text = "Starting automatic publishing from current database production…";
                await automatic.StartAsync();
                ApplicationLog.Info("Automatic equipment publishing started; Press " + settings.Press + ".");
                Show(session.Feedback);
                Status.Foreground = System.Windows.Media.Brushes.DarkGreen;
                _destinationHeld = automatic.DestinationHeld;
                AutomaticStatus.Text = automatic.DestinationHeld ? automatic.DestinationHoldMessage : "Automatic publishing active · Every " + refreshSeconds + "s · " + automatic.CurrentPlan.Caption;
                Status.Text = automatic.DestinationHeld ? "Waiting for a different stationary physical basket. No Ready confirmation is required." : "Initial production plan acknowledged and read back. Refreshed database plans will publish automatically; local previews are excluded.";
            }
            catch (OperationCanceledException) { HandleStoppedOperation(); }
            catch (Exception error) { Error(error); }
            finally { busy = false; }
        }
        private void StopPublishing(object sender, RoutedEventArgs args)
        {
            // Cancellation also invalidates a database load that is still running.
            // A PLC write already sent cannot be undone by this action.
            manualPublish?.Cancel();
            automatic?.Stop();
            session?.StopPublishing();
            releaseOwnership();
            ApplicationLog.Info("Automatic equipment publishing stopped; Press " + settings.Press + ".");
            AutomaticStatus.Text = "Automatic publishing stopped. Command heartbeat stopped.";
            Status.Text = "Stored PLC command values were retained. Monitoring continues; starting automatic mode requires a fresh database plan.";
            if (session?.Healthy == true)
            {
                Show(session.Feedback);
            }
        }
        private void CloseEquipment(object sender, RoutedEventArgs args)
        {
            Close();
        }
        private async void BasketOperations(object sender, RoutedEventArgs args)
        {
            if (busy || session?.Feedback == null || basketOperations == null)
            {
                return;
            }
            // Capture observed settings for explicit import. The database dialog
            // independently validates physical inventory and production counters.
            try
            {
                await basketOperations(session.Feedback);
            }
            catch (Exception error) { Error(error); }
        }
    }
}
