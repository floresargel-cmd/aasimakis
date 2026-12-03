using System;
using ApexStackPlan.Wpf.Infrastructure.Data;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    internal sealed class StackerCommandPlan
    {
        private readonly int[] first, second;
        internal int Press
        {
            get; private set;
        }
        internal DateTime CapturedUtc
        {
            get; private set;
        }
        internal string Caption
        {
            get; private set;
        }
        internal int[] First
        {
            get
            {
                return (int[])first.Clone();
            }
        }
        internal int[] Second
        {
            get
            {
                return (int[])second.Clone();
            }
        }
        private StackerCommandPlan(int press, DateTime capturedUtc, BasketSnapshot[] baskets)
        {
            if (press != 1 && press != 2)
            {
                throw new InvalidDataException("Invalid equipment press.");
            }

            Press = press;
            CapturedUtc = capturedUtc;
            first = StackerPlcSession.Encode(baskets.ElementAtOrDefault(0));
            second = StackerPlcSession.Encode(baskets.ElementAtOrDefault(1));
            Caption = baskets.Length == 0 ? "Empty production plan · clear both command banks" : string.Join(" · ", baskets.Take(2).Select(basket => basket.DrawingTitle));
        }
        internal static StackerCommandPlan Capture(int press, DateTime capturedUtc, BasketSnapshot[] baskets)
        {
            return new StackerCommandPlan(press, capturedUtc, baskets);
        }
        internal bool SameCommands(StackerCommandPlan other)
        {
            return other != null && Press == other.Press && first.SequenceEqual(other.first) && second.SequenceEqual(other.second);
        }
    }

    // Loads database plans independently of the UI preview. A load runs between
    // ticks so slow SQL/layout work cannot block equipment polling/heartbeat.
    internal sealed class AutomaticPlanPublisher : IDisposable
    {
        private sealed class LoadResult
        {
            internal StackerCommandPlan Plan; internal Exception Error;
        }
        private readonly StackerPlcSession session;
        private readonly int press;
        private readonly Func<Task> authorize, acquire;
        private readonly Action release;
        private readonly Func<CancellationToken, Task<StackerCommandPlan>> load;
        private readonly Func<DateTime> utcNow;
        private readonly TimeSpan interval, maximumAge;
        private CancellationTokenSource lifetime;
        private Task<LoadResult> pending;
        private DateTime nextLoad, lastAuthorization;
        private bool processing;
        private int generation;
        internal bool Armed
        {
            get; private set;
        }
        internal bool DestinationHeld
        {
            get; private set;
        }
        internal string DestinationHoldMessage { get; private set; } = "";
        internal StackerCommandPlan CurrentPlan
        {
            get; private set;
        }
        internal int PublishCount
        {
            get; private set;
        }
        internal AutomaticPlanPublisher(StackerPlcSession session, int press, int refreshSeconds, Func<Task> authorize, Func<Task> acquire,
            Action release, Func<CancellationToken, Task<StackerCommandPlan>> load, Func<DateTime> utcNow = null)
        {
            this.session = session;
            this.press = press;
            this.authorize = authorize;
            this.acquire = acquire;
            this.release = release;
            this.load = load;
            this.utcNow = utcNow ?? (() => DateTime.UtcNow);
            interval = TimeSpan.FromSeconds(Math.Max(2, refreshSeconds));
            maximumAge = TimeSpan.FromSeconds(Math.Max(15, refreshSeconds * 3 + 5));
        }
        private void Check(int run)
        {
            if (run != generation || lifetime == null || lifetime.IsCancellationRequested)
            {
                throw new OperationCanceledException("Automatic publishing was stopped.");
            }
        }
        private void Validate(StackerCommandPlan plan)
        {
            if (plan == null || plan.Press != press || plan.CapturedUtc > utcNow().AddSeconds(5) || utcNow() - plan.CapturedUtc > maximumAge)
            {
                throw new InvalidDataException("The production plan is stale or belongs to another press. Automatic publishing stopped.");
            }
        }
        private async Task<LoadResult> CaptureAsync(CancellationToken token)
        {
            try
            {
                return new LoadResult { Plan = await load(token) };
            }
            catch (Exception error) { return new LoadResult { Error = error }; }
        }
        internal async Task StartAsync()
        {
            if (processing)
            {
                throw new InvalidDataException("An equipment operation is still running.");
            }

            if (Armed)
            {
                return;
            }

            processing = true;
            lifetime = new CancellationTokenSource();
            int run = ++generation;
            try
            {
                await PublishFreshAsync(run);
            }
            catch (Exception error) { HandleFailure(error); }
            finally { processing = false; }
        }
        private async Task PublishFreshAsync(int run)
        {
            await authorize();
            Check(run);
            await acquire();
            Check(run);
            var result = await CaptureAsync(lifetime.Token);
            Check(run);
            if (result.Error != null)
            {
                throw new InvalidDataException("Production could not be refreshed. Automatic publishing was not started.", result.Error);
            }

            Validate(result.Plan);
            await authorize();
            Check(run);
            await session.PollAsync();
            Check(run);
            Validate(result.Plan);
            await session.PublishAsync(result.Plan.First, result.Plan.Second, lifetime.Token);
            Check(run);
            CurrentPlan = result.Plan;
            PublishCount++;
            Armed = true;
            lastAuthorization = utcNow();
            nextLoad = utcNow() + interval;
            DestinationHeld = false;
            DestinationHoldMessage = "";
        }

        internal void HoldForDestination(string message)
        {
            if (!Armed && (!processing || lifetime == null))
            {
                return;
            }
            if (DestinationHeld)
            {
                DestinationHoldMessage = message;
                return;
            }
            PauseForDestination(message);
        }

        private void PauseForDestination(string message)
        {
            generation++;
            lifetime?.Cancel();
            lifetime?.Dispose();
            lifetime = new CancellationTokenSource();
            Armed = true;
            DestinationHeld = true;
            DestinationHoldMessage = message;
            CurrentPlan = null;
            pending = null;
            session.StopPublishing();
            release();
            nextLoad = utcNow().AddSeconds(2);
        }

        private void HandleFailure(Exception error)
        {
            if (DestinationHeld && error is OperationCanceledException)
            {
                return;
            }
            for (Exception cause = error; cause != null; cause = cause.InnerException)
            {
                if (cause is DestinationChangeBlockedException)
                {
                    PauseForDestination(cause.Message);
                    return;
                }
            }
            Stop();
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        }

        internal async Task TickAsync()
        {
            if (!Armed || processing)
            {
                return;
            }

            processing = true;
            int run = generation;
            try
            {
                if (DestinationHeld)
                {
                    if (utcNow() < nextLoad)
                    {
                        return;
                    }
                    nextLoad = utcNow().AddSeconds(2);
                    await PublishFreshAsync(run);
                    return;
                }
                if (pending != null && pending.IsCompleted)
                {
                    var result = await pending;
                    pending = null;
                    Check(run);
                    if (result.Error != null)
                    {
                        throw new InvalidDataException("Production refresh failed. Automatic publishing and heartbeat stopped; refresh and start again.", result.Error);
                    }

                    Validate(result.Plan);
                    await authorize();
                    Check(run);
                    lastAuthorization = utcNow();
                    if (!result.Plan.SameCommands(CurrentPlan))
                    {
                        await session.PollAsync();
                        Check(run);
                        Validate(result.Plan);
                        await session.PublishAsync(result.Plan.First, result.Plan.Second, lifetime.Token);
                        Check(run);
                        PublishCount++;
                    }
                    CurrentPlan = result.Plan;
                }
                Validate(CurrentPlan);
                if (utcNow() - lastAuthorization >= TimeSpan.FromSeconds(5))
                {
                    await authorize();
                    Check(run);
                    lastAuthorization = utcNow();
                    await session.PollAsync();
                    Check(run);
                }
                Validate(CurrentPlan);
                await session.HeartbeatAsync();
                Check(run);
                if (pending == null && utcNow() >= nextLoad)
                {
                    nextLoad = utcNow() + interval;
                    pending = CaptureAsync(lifetime.Token);
                }
            }
            catch (Exception error) { HandleFailure(error); }
            finally { processing = false; }
        }
        internal void Stop()
        {
            generation++;
            Armed = false;
            DestinationHeld = false;
            DestinationHoldMessage = "";
            lifetime?.Cancel();
            lifetime?.Dispose();
            lifetime = null;
            // CaptureAsync observes errors even when a cancelled/abandoned load
            // completes later. Such a result can never enter another generation.
            pending = null;
            CurrentPlan = null;
            session.StopPublishing();
            release();
        }
        public void Dispose()
        {
            Stop();
        }
    }
}
