using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ApexStackPlan.Wpf
{
    internal static class OperatorAlertChecks
    {
        private static void Check(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException(message);
            }
        }
        internal static async Task VerifyAsync(string report)
        {
            string directory = Path.Combine(Path.GetTempPath(), "ApexAlertChecks-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            string ini = Path.Combine(directory, "App.config");
            DateTime utc = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);
            int sends = 0;
            Action<bool> configure = enabled => File.WriteAllText(ini, "<configuration><appSettings><add key=\"EnableErrorEmailNotification\" value=\"" + enabled.ToString().ToLowerInvariant() + "\"/><add key=\"ErrorEmailIntervalMinutes\" value=\"60\"/><add key=\"SmtpHost\" value=\"127.0.0.1\"/><add key=\"SmtpFrom\" value=\"sender@example.invalid\"/><add key=\"SmtpTo\" value=\"one@example.invalid, two@example.invalid\"/><add key=\"SmtpSubjectPrefix\" value=\"[StackPlan Error]\"/></appSettings></configuration>");
            Func<AlertEmailSettings, string, byte[], CancellationToken, Task> fake = (settings, body, image, token) => { sends++; return Task.CompletedTask; };
            try
            {
                configure(true);
                var settings = AlertEmailSettings.Load(ini);
                Check(settings.IntervalMinutes == 60 && settings.Port == 25 && !settings.Ssl, "App.config defaults");
                using (var message = settings.CreateMessage("fixture", null))
                {
                    Check(message.To.Count == 2, "Existing comma-separated recipients");
                }

                using (var service = new OperatorAlertService(ini, null, directory, () => utc, fake))
                {
                    service.Report("a", "Info", 1, "Reference");
                    service.Report("w", "Warning", 1, "Warning");
                    await service.Pending;
                    Check(sends == 0, "Only errors email");
                    service.Report("a", "Error", 1, "Placement error");
                    await service.Pending;
                    Check(sends == 1 && service.History.Count == 2, "Escalation and first send");
                    service.Report("a", "Error", 1, "Placement error");
                    await service.Pending;
                    Check(service.History.Count == 2 && sends == 1, "Deduplication");
                    service.Acknowledge();
                    Check(service.History.All(a => a.Acknowledged && a.Active), "Acknowledge retains active fault");
                    utc = utc.AddMinutes(59);
                    service.Report("b", "Error", 2, "Other press error");
                    await service.Pending;
                    Check(sends == 1, "Global interval across presses/errors");
                    utc = utc.AddMinutes(1);
                    service.Report("b", "Error", 2, "Other press error");
                    await service.Pending;
                    Check(sends == 2, "Exact 60 minute reminder");
                    service.Resolve("a", 1);
                    service.Report("a", "Error", 1, "Placement error");
                    await service.Pending;
                    Check(service.History.Count(a => a.Key == "a") == 2, "Resolved recurrence creates history");
                }
                using (var restarted = new OperatorAlertService(ini, null, directory, () => utc, fake))
                {
                    restarted.Report("c", "Error", 1, "Restarted");
                    await restarted.Pending;
                    Check(sends == 2, "Interval survives restart");
                }
                configure(false);
                utc = utc.AddHours(1);
                using (var disabled = new OperatorAlertService(ini, null, directory, () => utc, fake))
                {
                    disabled.Report("c", "Error", 1, "Disabled");
                    await disabled.Pending;
                    Check(sends == 2 && disabled.History[0].Email.Contains("Disabled"), "Disabled configuration");
                }
                configure(true);
                using (var failed = new OperatorAlertService(ini, null, directory, () => utc, (a, b, c, d) => { sends++; throw new IOException("private SMTP details"); }))
                {
                    failed.Report("c", "Error", 1, "Failure");
                    await failed.Pending;
                    failed.Report("c", "Error", 1, "Failure");
                    await failed.Pending;
                    Check(sends == 3 && !failed.History[0].Email.Contains("private") && failed.History[0].Email.Contains("failed"), "Failures consume interval and sanitize diagnostics");
                }
                var content = new Border { Background = Brushes.MistyRose, Width = 400, Height = 150, Child = new TextBlock { Text = "ERROR · Live basket space exceeded · Basket 115", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10) } };
                content.Measure(new Size(400, 150));
                content.Arrange(new Rect(0, 0, 400, 150));
                content.UpdateLayout();
                byte[] screenshot = ApplicationScreenshotCapture.Capture(content);
                Check(screenshot != null && screenshot.Length > 100, "Main content PNG screenshot");
                File.WriteAllBytes(report + ".png", screenshot);
                var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                try
                {
                    settings.Port = ((IPEndPoint)listener.LocalEndpoint).Port;
                    var receiver = ReceiveAsync(listener, false);
                    await SmtpAlertTransport.SendAsync(settings, "Loopback only error fixture", screenshot, CancellationToken.None);
                    string mime = await receiver;
                    Check(mime.Contains("StackPlan.png") && mime.Contains("image/png") && (mime.Contains("Loopback only error fixture") || mime.Contains(Convert.ToBase64String(Encoding.UTF8.GetBytes("Loopback only error fixture")))), "Actual SMTP MIME body and screenshot");
                    var rejecting = ReceiveAsync(listener, true);
                    bool rejected = false;
                    try
                    {
                        await SmtpAlertTransport.SendAsync(settings, "Rejected fixture", null, CancellationToken.None);
                    }
                    catch (System.Net.Mail.SmtpException) { rejected = true; }
                    await rejecting;
                    Check(rejected, "SMTP rejection is observable");
                    using (var cancel = new CancellationTokenSource())
                    {
                        var sending = SmtpAlertTransport.SendAsync(settings, "Cancellation fixture", null, cancel.Token);
                        using (var stalled = await listener.AcceptTcpClientAsync())
                        {
                            cancel.Cancel();
                            bool cancelled = false;
                            try
                            {
                                await sending;
                            }
                            catch (Exception) { cancelled = true; }
                            Check(cancelled, "Stalled SMTP send can be cancelled");
                        }
                    }
                }
                finally { listener.Stop(); }
                var current = new ProfileSnapshot { So = "SO1", Die = 1, Quantity = 10, LivePlacementFailed = true };
                var data = new LiveProductionData { Orders = new List<ProductionOrder> { new ProductionOrder { So = "SO1", Die = 1 } }, RecordedBaskets = new PlanSnapshot { Baskets = new List<BasketSnapshot> { new BasketSnapshot { Number = 115, Profiles = new List<ProfileSnapshot> { current, new ProfileSnapshot { So = "SO0", Die = 2, Quantity = 5 } } }, new BasketSnapshot { Number = 114, Profiles = new List<ProfileSnapshot> { new ProfileSnapshot { So = "OLD", Die = 3, LivePlacementFailed = true } } } } } };
                var alerts = LiveOperatorAlerts.Build(data).ToArray();
                Check(alerts.Length == 2 && alerts.Count(a => a.Severity == "Error") == 1 && alerts.All(a => !a.Message.Contains("114")), "Current real basket only and previous reference");
                data.HasPreviewEdits = true;
                Check(!LiveOperatorAlerts.Build(data).Any(), "No email alerts from draft previews");
                data.HasPreviewEdits = false;
                current.LivePlacementFailed = false;
                Check(LiveOperatorAlerts.Build(data).All(a => a.Severity != "Error"), "Capacity recovery");
                var loadedBasket = data.RecordedBaskets.Baskets[0];
                loadedBasket.IsRecorded = true;
                loadedBasket.WeightAvailable = true;
                loadedBasket.WeightLimitKg = 1750;
                loadedBasket.WeightKg = 2000; // The layout total must not control this alert.
                current.IsRecorded = true;
                current.UnitWeightKg = 175;
                var overweightKey = "layout/overweight/115";
                Check(!LiveOperatorAlerts.Build(data).Any(a => a.Key == overweightKey), "Exactly-at-limit loaded contents must not alert, even with an overweight planned total.");
                current.Quantity = 11;
                loadedBasket.WeightKg = 100;
                var overweightAlert = LiveOperatorAlerts.Build(data).Single(a => a.Key == overweightKey);
                Check(overweightAlert.Severity == "Error" && overweightAlert.Message.Contains(BasketWeightWarning.Message(loadedBasket)), "Overweight alert and basket banner must use the same loaded-weight calculation and message.");
                Check(ReferenceEquals(overweightAlert.EvidenceBasket, loadedBasket), "Overweight evidence must be the recorded basket used to calculate the alert.");
                await VerifyMatchingAttachmentAsync(ini, directory, utc, overweightAlert, report);
                data.PreviewContext = new ProductionPreviewContext { CurrentBasketId = 114 };
                Check(!LiveOperatorAlerts.Build(data).Any(a => a.Key == overweightKey), "A historical SO/die match must not raise overweight for the active physical basket.");
                data.PreviewContext.CurrentBasketId = 115;
                Check(LiveOperatorAlerts.Build(data).Any(a => a.Key == overweightKey), "Active physical basket overweight must be reported.");
                using (var service = new OperatorAlertService(ini, null, directory, () => utc, fake))
                {
                    service.ReplaceScope("layout/", 1, LiveOperatorAlerts.Build(data));
                    await service.Pending;
                    service.ReplaceScope("layout/", 1, LiveOperatorAlerts.Build(data));
                    await service.Pending;
                    Check(service.History.Count(a => a.Key == overweightKey) == 1, "Repeated loaded overweight must retain one active alert.");
                    current.Quantity = 10;
                    service.ReplaceScope("layout/", 1, LiveOperatorAlerts.Build(data));
                    Check(service.History.Single(a => a.Key == overweightKey).Active == false, "Loaded overweight alert must resolve when the loaded weight returns to the limit.");
                }
                current.Quantity = 11;
                current.UnitWeightKg = 0;
                Check(!LiveOperatorAlerts.Build(data).Any(a => a.Key == overweightKey), "Unknown loaded weight must not fabricate an overweight alert.");
                current.UnitWeightKg = 175;
                data.HasPreviewEdits = true;
                Check(!LiveOperatorAlerts.Build(data).Any(), "Draft loaded overweight must not issue alerts.");
                data.HasPreviewEdits = false;
                var drawing = new ProfileDrawing { Outline = new RectangleGeometry(new Rect(0, 0, 100, 20)), ContactGeometry = new RectangleGeometry(new Rect(0, 0, 100, 20)) };
                var rows = new[] { new RecordedLayer { Basket = 115, Layer = 1, So = "SO1", Die = 1, Quantity = 10, LengthMm = 1000, LinearDensity = 1 } };
                var rules = new LayoutRules { LayerWidth = 50 };
                var layout = NestedRecordedLayout.Build(rows, utc, new Dictionary<int, ProfileDrawing> { { 1, drawing } }, rules);
                Check(layout.Baskets[0].Profiles[0].LivePlacementFailed, "Actual failed placement raises capacity diagnostic");
                layout = NestedRecordedLayout.Build(rows, utc, new Dictionary<int, ProfileDrawing>(), rules);
                Check(!layout.Baskets[0].Profiles[0].LivePlacementFailed, "Missing drawing is not a confirmed capacity error");
                rows[0].LinearDensity = 0;
                layout = NestedRecordedLayout.Build(rows, utc, new Dictionary<int, ProfileDrawing> { { 1, drawing } }, rules);
                Check(!layout.Baskets[0].Profiles[0].LivePlacementFailed, "Unknown weight does not fabricate capacity error");
                bool limited;
                var line = new LineGeometry(new Point(0, 0), new Point(10, 0));
                LegacyLayoutEngine.ContactOverlap(line, new LineGeometry(new Point(0, 100), new Point(10, 100)), out limited);
                Check(limited, "Spacing safety diagnostic");
                using (var service = new OperatorAlertService(ini, null, directory, () => utc, fake))
                {
                    service.Report("fixture", "Warning", 1, "Reference alert for operator review");
                    var window = new OperatorAlertsWindow(service);
                    App.RenderContent((FrameworkElement)window.Content, 950, 500, report + ".history.png");
                    window.Close();
                }
                var main = new MainWindow();
                using (var service = new OperatorAlertService(ini, null, directory, () => utc, fake))
                {
                    main.UseOperatorAlerts(service);
                    service.Report("fixture", "Error", 1, "Live basket space exceeded · Real Basket ID 115 · SO 97508-2-1 · Profile 6593 · Layer 4 · Live Qty 24.");
                    await service.Pending;
                    var banner = (FrameworkElement)main.FindName("AlertBanner");
                    Check(banner.Visibility == Visibility.Visible, "Main banner visible");
                    App.RenderContent((FrameworkElement)main.Content, 1500, 900, report + ".main.png");
                    service.Acknowledge();
                    Check(banner.Visibility == Visibility.Visible, "Acknowledgement does not hide active fault");
                    service.Resolve("fixture", 1);
                    Check(banner.Visibility == Visibility.Collapsed, "Main banner clears on recovery");
                }
                main.Close();
                File.WriteAllText(report, "PASS: matching event body/PNG with recorded basket, press, timestamp and overweight message despite a different selected basket and a later alert update; App.config email keys and recipients; error-only email; exact 60-minute global throttle across presses and restarts; failed-send throttling; disabled config; sanitized failure status; deduplication, acknowledgement, resolution/recurrence; current real basket capacity/reference alerts; preview isolation; spacing safety diagnostic; actual loopback SMTP delivery, PNG attachment, SMTP rejection and stalled-send cancellation; main-banner acknowledgement/recovery and alert-history rendering. No production database, PLC or configured email server accessed.");
            }
            finally { Directory.Delete(directory, true); }
        }
        private static async Task VerifyMatchingAttachmentAsync(string config, string directory, DateTime utc, OperatorAlert source, string report)
        {
            var main = new MainWindow();
            var selected = main.Drawing.Basket;
            Check(!ReferenceEquals(selected, source.EvidenceBasket), "Fixture must display a different basket from the error.");
            // Include visible profile geometry in the independent recorded-basket report.
            int layer = 0;
            foreach (var profile in source.EvidenceBasket.Profiles)
            {
                profile.Layer = ++layer;
                profile.Outline = new RectangleGeometry(new Rect(-500, 140 + layer * 80, 1000, 60));
                profile.Outline.Freeze();
                profile.Brush = Brushes.Green;
                profile.DrawnPieces = profile.Quantity;
                profile.IsProfileOutline = true;
            }
            var captured = new TaskCompletionSource<bool>();
            var release = new TaskCompletionSource<bool>();
            OperatorAlert notification = null;
            byte[] attachment = null;
            string submittedBody = null;
            byte[] submittedImage = null;
            Exception captureError = null;
            using (var service = new OperatorAlertService(config, alert =>
            {
                try
                {
                    notification = alert;
                    var view = (Grid)ApplicationScreenshotCapture.CreateAlertView(alert, (FrameworkElement)main.Content);
                    var header = (TextBlock)view.Children[0];
                    var drawing = view.Children.OfType<BasketDrawing>().Single();
                    Check(ReferenceEquals(drawing.Basket, source.EvidenceBasket) && header.Text.Contains(source.Message)
                        && header.Text.Contains("Press: 1") && header.Text.Contains(alert.Time.ToString("yyyy-MM-dd HH:mm:ss")),
                        "The image must show the exact reported basket, press, time and message.");
                    attachment = ApplicationScreenshotCapture.CaptureAlert(alert, (FrameworkElement)main.Content);
                    File.WriteAllBytes(report + ".matching-attachment.png", attachment);
                    return attachment;
                }
                catch (Exception error) { captureError = error; throw; }
            }, Path.Combine(directory, "matching"), () => utc, async (settings, body, image, token) =>
            {
                captured.SetResult(true);
                await release.Task;
                submittedBody = body;
                submittedImage = image;
            }))
            {
                service.ReplaceScope("layout/", 1, new[] { source });
                await captured.Task;
                if (captureError != null) { throw new InvalidOperationException("Matching alert capture failed.", captureError); }
                Check(notification != null && attachment != null && attachment.Length > 100, "A matching PNG must be captured before SMTP delivery starts.");
                service.Report(source.Key, "Error", 2, "Another press refreshed while sending");
                service.Report(source.Key, "Error", 1, "Basket weight changed while sending");
                release.SetResult(true);
                await service.Pending;
                Check(submittedBody.Contains(source.Message) && submittedBody.Contains("Press: 1")
                    && submittedBody.Contains(notification.Time.ToString("yyyy-MM-dd HH:mm:ss"))
                    && !submittedBody.Contains("while sending") && submittedImage.SequenceEqual(attachment),
                    "Asynchronous delivery must keep the original event body and matching image together.");
                Check(ReferenceEquals(main.Drawing.Basket, selected), "Capturing evidence must preserve the operator's selected basket.");
                var unavailable = (Grid)ApplicationScreenshotCapture.CreateAlertView(new OperatorAlert { Press = 2, Time = utc, Message = "Other press" });
                Check(!unavailable.Children.OfType<BasketDrawing>().Any()
                    && unavailable.Children.OfType<TextBlock>().Any(text => text.Text.Contains("unavailable")),
                    "Missing evidence must not substitute another press's basket.");
            }
            main.Close();
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                var settings = AlertEmailSettings.Load(config);
                settings.Port = ((IPEndPoint)listener.LocalEndpoint).Port;
                var receiver = ReceiveAsync(listener, false);
                await SmtpAlertTransport.SendAsync(settings, submittedBody, submittedImage, CancellationToken.None);
                string mime = await receiver;
                Check(mime.Contains("StackPlan.png") && mime.Replace("\r", "").Replace("\n", "").Contains(Convert.ToBase64String(attachment)),
                    "The actual SMTP attachment must contain the exact PNG captured for this alert.");
            }
            finally { listener.Stop(); }
        }
        private static async Task<string> ReceiveAsync(TcpListener listener, bool reject)
        {
            using (var client = await listener.AcceptTcpClientAsync())
            using (var stream = client.GetStream())
            using (var reader = new StreamReader(stream, Encoding.ASCII))
            using (var writer = new StreamWriter(stream, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true })
            {
                await writer.WriteLineAsync("220 localhost fixture");
                var data = new StringBuilder();
                bool body = false;
                while (true)
                {
                    string line = await reader.ReadLineAsync();
                    if (line == null)
                    {
                        break;
                    }

                    if (body)
                    {
                        if (line == ".")
                        {
                            body = false;
                            await writer.WriteLineAsync("250 accepted");
                        }
                        else
                        {
                            data.AppendLine(line);
                        }

                        continue;
                    }
                    if (line.StartsWith("EHLO") || line.StartsWith("HELO"))
                    {
                        await writer.WriteLineAsync("250 localhost");
                    }
                    else if (line.StartsWith("RCPT") && reject)
                    {
                        await writer.WriteLineAsync("550 rejected fixture");
                        break;
                    }
                    else if (line == "DATA")
                    {
                        body = true;
                        await writer.WriteLineAsync("354 send data");
                    }
                    else if (line == "QUIT")
                    {
                        await writer.WriteLineAsync("221 bye");
                        break;
                    }
                    else
                    {
                        await writer.WriteLineAsync("250 ok");
                    }
                }
                return data.ToString();
            }
        }
    }
}
