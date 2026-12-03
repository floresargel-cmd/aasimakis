using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Threading;

namespace ApexStackPlan.Wpf
{
    internal static class LiveRefreshScheduleChecks
    {
        private static void Check(bool value, string message)
        {
            if (!value)
            {
                throw new InvalidDataException(message);
            }
        }
        private static void Invoke(MainWindow window, string method)
        {
            typeof(MainWindow).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window, null);
        }
        private static void Set(MainWindow window, string field, object value)
        {
            typeof(MainWindow).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(window, value);
        }
        private static object Get(MainWindow window, string field)
        {
            return typeof(MainWindow).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
        }
        internal static void Verify(string imagePath)
        {
            var time = new DateTime(2026, 12, 2, 23, 59, 30, DateTimeKind.Utc);
            var schedule = new LiveRefreshSchedule();
            Check(schedule.Format(time, false, false, false).EndsWith("Next: —"), "Offline mode must not advertise a refresh deadline.");
            schedule.Start(time, 120);
            Check(schedule.NextUtc == time.AddSeconds(120), "120-second next refresh deadline");
            Check(schedule.Format(time, true, false, false).EndsWith("Next: " + time.AddSeconds(120).ToLocalTime().ToString("HH:mm:ss")), "Next display and midnight rollover");
            Check(schedule.Format(time.AddSeconds(121), true, false, false).EndsWith("Next: Due"), "A delayed dispatcher must not display a past timestamp as a future refresh.");
            schedule.Pause();
            Check(schedule.NextUtc == null && schedule.Format(time, true, false, false).EndsWith("Next: Paused"), "Editing pause clears the deadline");
            Check(schedule.Format(time, true, true, false).EndsWith("Next: Refreshing"), "In-progress refresh status");
            Check(schedule.Format(time, true, false, true).EndsWith("Next: Connecting"), "Startup connection status");
            schedule.Start(time.AddSeconds(45), 120);
            Check(schedule.NextUtc == time.AddSeconds(165), "Schedule must resume from completed refresh/save, not an obsolete deadline.");

            string filename = Path.Combine(Path.GetTempPath(), "ApexRefresh_" + Guid.NewGuid().ToString("N") + ".config");
            MainWindow window = null;
            try
            {
                string prefix = "<configuration><appSettings><add key=\"Environment/UseLocalDb\" value=\"true\"/><add key=\"Database.Main.Local/Server\" value=\"fixture-not-connected\"/><add key=\"Database.Main.Local/Database\" value=\"fixture\"/>";
                Action<string, string> configure = (header, refresh) => File.WriteAllText(filename, prefix + "<add key=\"StackPlan/MainTimerSeconds\" value=\"" + header + "\"/><add key=\"StackPlan/DbCheckSeconds\" value=\"" + refresh + "\"/></appSettings></configuration>");
                configure("2", "120");
                var settings = ProductionConnectionSettings.Load(filename);
                Check(settings.RefreshSeconds == 120 && settings.DbCheckSeconds == 120 && settings.HeaderRefreshSeconds == 2, "Header interval must not become the production-refresh interval.");
                configure("0", "-1");
                var invalid = ProductionConnectionSettings.Load(filename);
                Check(invalid.RefreshSeconds == 1 && invalid.HeaderRefreshSeconds == 60, "Legacy invalid timer defaults");
                configure("2", "600");
                Check(ProductionConnectionSettings.Load(filename).RefreshSeconds == 600, "Configured refreshes longer than five minutes must not be silently shortened.");

                // Exercise actual timer/header wiring without connecting any repository,
                // starting a production worker, signing in, sending mail or accessing SQL.
                window = new MainWindow();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Set(window, "liveSettings", settings);
                Set(window, "liveSession", new CancellationTokenSource());
                Invoke(window, "ResumeLiveRefresh");
                var timer = (DispatcherTimer)Get(window, "refreshTimer");
                var liveSchedule = (LiveRefreshSchedule)Get(window, "refreshSchedule");
                var deadline = liveSchedule.NextUtc;
                Check(timer.IsEnabled && timer.Interval == TimeSpan.FromSeconds(120) && deadline.HasValue && (deadline.Value - DateTime.UtcNow).TotalSeconds > 118, "Actual WPF timer must use the advertised 120-second schedule.");
                Invoke(window, "ResumeLiveRefresh");
                Check(liveSchedule.NextUtc == deadline, "Status updates must not keep postponing the timer.");
                var refreshMethod = typeof(MainWindow).GetMethod("RefreshLiveAsync", BindingFlags.Instance | BindingFlags.NonPublic);
                Set(window, "refreshing", true);
                var overlapping = (System.Threading.Tasks.Task)refreshMethod.Invoke(window, new object[] { false, false });
                Check(overlapping.IsCompleted && liveSchedule.NextUtc == deadline, "An overlapping refresh must not alter the current schedule.");
                Set(window, "refreshing", false);
                // With no repository attached, this exercises the caught failure/retry
                // path synchronously without opening a database connection.
                var failed = (System.Threading.Tasks.Task)refreshMethod.Invoke(window, new object[] { false, false });
                Check(failed.IsCompleted, "Fixture refresh unexpectedly started external work.");
                failed.GetAwaiter().GetResult();
                Check(timer.IsEnabled && liveSchedule.NextUtc.HasValue && (liveSchedule.NextUtc.Value - DateTime.UtcNow).TotalSeconds > 118,
                    "A failed/manual refresh must reschedule an actual retry and advertise its deadline.");
                App.RenderPreview(window, imagePath + ".refresh-schedule.png");
                Invoke(window, "PauseLiveRefresh");
                Check(!timer.IsEnabled && !liveSchedule.NextUtc.HasValue && window.ClockLabel.Text.EndsWith("Next: Paused"), "Paused UI timer and header diverged.");
                Set(window, "savingEdits", true);
                Invoke(window, "ResumeLiveRefresh");
                Check(!timer.IsEnabled && !liveSchedule.NextUtc.HasValue, "Saving must not resume scheduled loads.");
                Set(window, "savingEdits", false);
                Set(window, "refreshing", true);
                Invoke(window, "UpdateRefreshClock");
                Check(window.ClockLabel.Text.EndsWith("Next: Refreshing"), "Actual busy header");
                Set(window, "refreshing", false);
                Invoke(window, "ResumeLiveRefresh");
                Check(timer.IsEnabled && liveSchedule.NextUtc.HasValue, "Timer did not resume after refresh.");
                Invoke(window, "StopLive");
                Check(!timer.IsEnabled && !liveSchedule.NextUtc.HasValue && window.ClockLabel.Text.EndsWith("Next: —"), "Disconnect retained a scheduled refresh.");
            }
            finally { window?.Close(); File.Delete(filename); }
        }
    }
}
