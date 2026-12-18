using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    internal sealed class OperatorAlertService : IDisposable
    {
        private readonly string filename, directory;
        private readonly Func<OperatorAlert, byte[]> capture;
        private readonly Func<DateTime> now;
        private readonly Func<AlertEmailSettings, string, byte[], CancellationToken, Task> send;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private bool sending, disposed;
        internal readonly List<OperatorAlert> History = new List<OperatorAlert>();
        internal event Action Changed;
        internal Task Pending { get; private set; } = Task.CompletedTask;
        internal OperatorAlertService(string filename, Func<OperatorAlert, byte[]> capture, string directory = null, Func<DateTime> now = null,
            Func<AlertEmailSettings, string, byte[], CancellationToken, Task> send = null)
        {
            this.filename = filename;
            this.capture = capture;
            this.now = now ?? (() => DateTime.UtcNow);
            this.send = send ?? SmtpAlertTransport.SendAsync;
            this.directory = directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ApexStackPlan.Wpf", "Alerts");
        }
        internal void Report(string key, string severity, int press, string message, BasketSnapshot evidenceBasket = null)
        {
            if (disposed)
            {
                return;
            }

            var alert = History.FirstOrDefault(item => item.Active && item.Key == key && item.Press == press);
            bool changed = alert == null || alert.Message != message || alert.Severity != severity;
            if (alert == null)
            {
                alert = new OperatorAlert { Key = key, Press = press, Active = true, Time = now().ToLocalTime(), Email = "Not requested" };
                History.Insert(0, alert);
            }
            if (changed)
            {
                alert.Message = message;
                alert.Severity = severity;
                alert.Acknowledged = false;
                Log(alert);
            }
            alert.EvidenceBasket = evidenceBasket;
            if (History.Count > 500)
            {
                History.RemoveAt(History.Count - 1);
            }

            Changed?.Invoke();
            if (severity == "Error" && !sending)
            {
                Pending = NotifyAsync(alert);
            }
        }
        internal void Resolve(string key, int press)
        {
            foreach (var item in History.Where(item => item.Active && item.Key == key && item.Press == press))
            {
                item.Active = false;
                Log(item);
            }
            Changed?.Invoke();
        }
        internal void ReplaceScope(string prefix, int press, IEnumerable<OperatorAlert> current)
        {
            var list = current.ToList();
            foreach (string key in History.Where(item => item.Active && item.Press == press && item.Key.StartsWith(prefix, StringComparison.Ordinal)).Select(item => item.Key).Distinct().ToArray())
            {
                if (!list.Any(item => item.Key == key))
                {
                    Resolve(key, press);
                }
            }

            foreach (var item in list)
            {
                Report(item.Key, item.Severity, press, item.Message, item.EvidenceBasket);
            }
        }
        internal void Acknowledge(OperatorAlert selected = null)
        {
            foreach (var item in History.Where(item => item.Active && (selected == null || item == selected)))
            {
                item.Acknowledged = true;
                Log(item);
            }
            Changed?.Invoke();
        }
        private void Log(OperatorAlert alert)
        {
            string level = !alert.Active || alert.Acknowledged ? "INFO" : alert.Severity == "Error" ? "ERROR" : alert.Severity == "Warning" ? "WARN" : "INFO";
            ApplicationLog.Write(level, alert.Details);
            try
            {
                Directory.CreateDirectory(directory);
                File.AppendAllText(Path.Combine(directory, now().ToString("yyyy-MM-dd") + ".log"), alert.Details.Replace("\r", "").Replace("\n", " | ") + Environment.NewLine, Encoding.UTF8);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        private bool ClaimInterval(int minutes)
        {
            Directory.CreateDirectory(directory);
            // Exclusive access also throttles separate application instances and restarts.
            using (var file = new FileStream(Path.Combine(directory, "email-throttle.txt"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                string text;
                using (var reader = new StreamReader(file, Encoding.UTF8, false, 1024, true))
                {
                    text = reader.ReadToEnd();
                }

                long ticks;
                var utc = now();
                if (long.TryParse(text, out ticks) && ticks > 0 && ticks <= DateTime.MaxValue.Ticks && utc.Ticks - ticks < TimeSpan.FromMinutes(minutes).Ticks)
                {
                    return false;
                }

                file.Position = 0;
                file.SetLength(0);
                using (var writer = new StreamWriter(file, Encoding.UTF8, 1024, true))
                {
                    writer.Write(utc.Ticks);
                    writer.Flush();
                }
                file.Flush(true);
                return true;
            }
        }
        private async Task NotifyAsync(OperatorAlert alert)
        {
            sending = true;
            string previousStatus = alert.Email;
            try
            {
                AlertEmailSettings settings;
                try
                {
                    settings = AlertEmailSettings.Load(filename);
                    if (!settings.Enabled)
                    {
                        alert.Email = "Disabled in App.config";
                        return;
                    }
                    settings.Validate();
                }
                catch { alert.Email = "Not sent · Check email settings in App.config"; return; }
                try
                {
                    if (!ClaimInterval(settings.IntervalMinutes))
                    {
                        if (!alert.Email.StartsWith("Submitted") && !alert.Email.StartsWith("Delivery failed"))
                        {
                            alert.Email = "Suppressed · " + settings.IntervalMinutes + "-minute email interval";
                        }

                        return;
                    }
                }
                catch { alert.Email = "Not sent · Email interval lock unavailable"; return; }
                // Capture the event before rendering or starting background delivery.
                // Later refreshes and selection changes cannot change this email.
                var notification = new OperatorAlert { Key = alert.Key, Severity = alert.Severity, Press = alert.Press,
                    Message = alert.Message, Time = now().ToLocalTime(), EvidenceBasket = alert.EvidenceBasket };
                byte[] screenshot = null;
                try
                {
                    screenshot = capture?.Invoke(notification);
                }
                catch { }
                string body = "Production Stacking Plan WPF\nTime: " + notification.Time.ToString("yyyy-MM-dd HH:mm:ss") + "\nWorkstation: " + Environment.MachineName
                    + "\nPress: " + notification.Press + "\n" + notification.Message + (screenshot == null ? "\nApplication screenshot unavailable." : "");
                alert.Email = "Sending…";
                Changed?.Invoke();
                await Task.Run(() => send(settings, body, screenshot, lifetime.Token));
                alert.Email = "Submitted to SMTP server · " + now().ToLocalTime().ToString("HH:mm:ss");
            }
            catch (OperationCanceledException) { alert.Email = "Cancelled · Delivery may be unknown"; }
            catch { alert.Email = "Delivery failed or unknown · Check SMTP service; next attempt after the configured interval"; }
            finally
            {
                sending = false;
                if (previousStatus != alert.Email)
                {
                    Log(alert);
                }

                if (!disposed)
                {
                    Changed?.Invoke();
                }
            }
        }


        public void Dispose()
        {
            disposed = true;
            lifetime.Cancel();
        }
    }
}
