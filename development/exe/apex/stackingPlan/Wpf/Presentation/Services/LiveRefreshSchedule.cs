using System;

namespace ApexStackPlan.Wpf
{
    // This deadline is set by the same operations that start/stop the UI timer.
    internal sealed class LiveRefreshSchedule
    {
        internal DateTime? NextUtc
        {
            get; private set;
        }
        internal void Start(DateTime utcNow, int seconds)
        {
            NextUtc = utcNow.AddSeconds(seconds);
        }
        internal void Pause()
        {
            NextUtc = null;
        }
        internal string Format(DateTime utcNow, bool connected, bool refreshing, bool connecting)
        {
            string next = !connected ? "—" : refreshing ? "Refreshing" : connecting ? "Connecting"
                : !NextUtc.HasValue ? "Paused" : NextUtc.Value <= utcNow ? "Due" : NextUtc.Value.ToLocalTime().ToString("HH:mm:ss");
            return "Now: " + utcNow.ToLocalTime().ToString("HH:mm:ss") + " | Next: " + next;
        }
    }
}
