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
    internal sealed class AlertEmailSettings
    {
        internal bool Enabled, Ssl;
        internal int Port = 25, IntervalMinutes = 60;
        internal string Host, From, To, Prefix;
        internal static AlertEmailSettings Load(string filename)
        {
            var values = ProductionConnectionSettings.ReadValues(filename);
            Func<string, string, string> get = (key, fallback) => values.ContainsKey("/" + key) ? values["/" + key] : fallback;
            int port, interval;
            return new AlertEmailSettings
            {
                Enabled = string.Equals(get("EnableErrorEmailNotification", "false"), "true", StringComparison.OrdinalIgnoreCase),
                Host = get("SmtpHost", ""),
                From = get("SmtpFrom", ""),
                To = get("SmtpTo", ""),
                Prefix = get("SmtpSubjectPrefix", "[StackPlan Error]"),
                Port = int.TryParse(get("SmtpPort", "25"), out port) && port > 0 && port <= 65535 ? port : 25,
                IntervalMinutes = int.TryParse(get("ErrorEmailIntervalMinutes", "60"), out interval) && interval > 0 ? interval : 60,
                Ssl = string.Equals(get("SmtpEnableSsl", "false"), "true", StringComparison.OrdinalIgnoreCase)
            };
        }
        internal void Validate()
        {
            if (string.IsNullOrWhiteSpace(Host) || string.IsNullOrWhiteSpace(From) || string.IsNullOrWhiteSpace(To))
            {
                throw new InvalidDataException();
            }

            using (var message = CreateMessage("Configuration validation", null))
            {
            }
        }
        internal MailMessage CreateMessage(string body, byte[] screenshot)
        {
            var message = new MailMessage();
            try
            {
                message.From = new MailAddress(From);
                foreach (string address in To.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    message.To.Add(new MailAddress(address.Trim()));
                }

                if (message.To.Count == 0)
                {
                    throw new InvalidDataException();
                }

                message.Subject = Prefix.Replace("\r", "").Replace("\n", "") + " " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                message.Body = body;
                message.BodyEncoding = Encoding.UTF8;
                message.SubjectEncoding = Encoding.UTF8;
                if (screenshot != null)
                {
                    message.Attachments.Add(new Attachment(new MemoryStream(screenshot, false), "StackPlan.png", "image/png"));
                }

                return message;
            }
            catch { message.Dispose(); throw; }
        }
    }
}
