using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml;

namespace ApexStackPlan.Wpf
{
    internal static class LoggingChecks
    {
        internal static void Verify()
        {
            string folder = Path.Combine(Path.GetTempPath(), "ApexLoggingChecks_" + Guid.NewGuid().ToString("N"));
            string settings = Path.Combine(folder, "App.config");
            string environmentKey = "APEX_LOG_TEST_" + Guid.NewGuid().ToString("N");
            try
            {
                Directory.CreateDirectory(folder);
                DateTime time = new DateTime(2026, 12, 3, 23, 59, 59);
                string daily = Path.Combine(folder, "daily");
                var logger = new FileLogger(daily, () => time, Path.Combine(folder, "fallback"));
                Check(logger.Write("INFO", "Application started."), "Initial log write failed.");
                Check(logger.Write("WARN", "First line\r\nSecond line"), "Warning log write failed.");
                string first = Path.Combine(daily, "2026-12-03.log");
                var lines = File.ReadAllLines(first);
                Check(lines.Length == 2 && lines[0] == "2026-12-03 23:59:59 [INFO] Application started."
                    && lines[1].Contains("[WARN] First line  | Second line"), "Legacy format or single-line escaping failed.");
                time = time.AddSeconds(1);
                Check(logger.Write("ERROR", "Failure."), "Rollover write failed.");
                string second = Path.Combine(daily, "2026-12-04.log");
                Parallel.For(0, 100, i => Check(logger.Write("INFO", "Concurrent " + i), "Concurrent log write failed."));
                lines = File.ReadAllLines(second);
                Check(lines.Length == 101 && lines.Distinct().Count() == 101 && lines[0].Contains("[ERROR] Failure."), "Concurrent entries were lost or interleaved.");
                Check(File.ReadAllLines(first).Length == 2, "Daily rollover modified the previous log.");

                // A file in place of a directory reproduces an unavailable sink without ACL changes.
                string blocked = Path.Combine(folder, "blocked");
                File.WriteAllText(blocked, "fixture");
                string fallback = Path.Combine(folder, "fallback");
                logger = new FileLogger(blocked, () => time, fallback);
                Check(logger.Write("ERROR", "Retained after fallback."), "Unavailable sink did not fall back.");
                lines = File.ReadAllLines(Path.Combine(fallback, "2026-12-04.log"));
                Check(lines.Length == 2 && lines[0].Contains("[WARN]") && lines[1].Contains("[ERROR] Retained after fallback."), "Fallback lost the warning or original message.");
                Check(!new FileLogger(blocked, () => time, blocked).Write("INFO", "Unavailable"), "A failed log write should return without interrupting the caller.");
                Check(FileLogger.ResolveDirectory("") == Path.GetFullPath(FileLogger.DefaultDirectory), "Blank setting must retain the legacy executable/logs default.");
                Check(FileLogger.ResolveDirectory("relative-logs") == Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "relative-logs"), "Relative log paths must use the executable directory.");

                // Exercise the real App.config reader and global runtime/alert integration.
                string configured = Path.Combine(folder, "configured & logs");
                Environment.SetEnvironmentVariable(environmentKey, configured);
                var xml = new XmlDocument();
                xml.LoadXml("<configuration><appSettings /></configuration>");
                var entry = xml.CreateElement("add");
                entry.SetAttribute("key", "Logging/LogDirectory");
                entry.SetAttribute("value", "%" + environmentKey + "%");
                xml.DocumentElement.FirstChild.AppendChild(entry);
                xml.Save(settings);
                ApplicationLog.Configure(settings);
                ApplicationLog.Info("Configured runtime logging.");
                ApplicationLog.Warning("Configured warning.");
                try { throw new InvalidOperationException("Password=fixture-secret", new Exception("fixture-secret")); }
                catch (Exception error) { ApplicationLog.Error("Configured failure.", error); }
                using (var alerts = new OperatorAlertService(settings, null, Path.Combine(folder, "alerts")))
                {
                    alerts.Report("fixture", "Warning", 1, "Forwarded operator warning.");
                    alerts.Resolve("fixture", 1);
                }
                string content = File.ReadAllText(Directory.GetFiles(configured, "*.log").Single());
                Check(content.Contains("[INFO] Configured runtime logging.") && content.Contains("[WARN] Configured warning.")
                    && content.Contains("[ERROR] Configured failure.") && content.Contains("InvalidOperationException")
                    && !content.Contains("fixture-secret"), "Configured logging or safe exception diagnostics failed.");
                Check(content.Contains("[WARN]") && content.Contains("Forwarded operator warning.") && content.Contains("Resolved"), "Operator alert/recovery integration failed.");
            }
            finally
            {
                Environment.SetEnvironmentVariable(environmentKey, null);
                ApplicationLog.Configure(ProductionConnectionSettings.FindSettingsFile());
                string full = Path.GetFullPath(folder);
                if (!string.Equals(Path.GetDirectoryName(full).TrimEnd(Path.DirectorySeparatorChar), Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
                    || !Path.GetFileName(full).StartsWith("ApexLoggingChecks_", StringComparison.Ordinal))
                {
                    throw new InvalidDataException("Unexpected logging fixture cleanup target.");
                }
                if (Directory.Exists(full)) { Directory.Delete(full, true); }
            }
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) { throw new InvalidDataException(message); }
        }
    }
}
