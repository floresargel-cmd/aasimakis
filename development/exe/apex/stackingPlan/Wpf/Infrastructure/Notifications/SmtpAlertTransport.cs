using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Mail;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    internal static class SmtpAlertTransport
    {
        internal static async Task SendAsync(AlertEmailSettings settings, string body, byte[] screenshot, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var message = settings.CreateMessage(body, screenshot);
            var client = new SmtpClient(settings.Host, settings.Port) { EnableSsl = settings.Ssl, UseDefaultCredentials = false, DeliveryMethod = SmtpDeliveryMethod.Network, Timeout = 15000 };
            Task delivery = null;
            try
            {
                delivery = client.SendMailAsync(message);
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    var deadline = Task.Delay(TimeSpan.FromSeconds(15), timeout.Token);
                    if (await Task.WhenAny(delivery, deadline).ConfigureAwait(false) != delivery)
                    {
                        // Cancellation in SmtpClient can race connection startup. Do not wait on
                        // the server or on its cleanup before releasing the operator workflow.
                        var unfinished = delivery;
                        var pendingClient = client;
                        var pendingMessage = message;
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                pendingClient.SendAsyncCancel();
                            }
                            catch { }
                            try
                            {
                                await unfinished.ConfigureAwait(false);
                            }
                            catch { }
                            try
                            {
                                pendingClient.Dispose();
                            }
                            catch { }
                            pendingMessage.Dispose();
                        });
                        client = null;
                        message = null;
                        token.ThrowIfCancellationRequested();
                        throw new TimeoutException("SMTP submission timed out; delivery is unknown.");
                    }
                    timeout.Cancel();
                    await delivery.ConfigureAwait(false);
                }
            }
            finally
            {
                client?.Dispose();
                message?.Dispose();
            }
        }
    }
}
