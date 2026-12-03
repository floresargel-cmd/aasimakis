using System;
using System.IO;

namespace ApexStackPlan.Wpf
{
    internal static class DeploymentChecks
    {
        internal static void Verify()
        {
            string folder = Path.Combine(Path.GetTempPath(), "ApexDeploymentChecks_" + Guid.NewGuid().ToString("N"));
            string adjacent = Path.Combine(folder, "App.config");
            try
            {
                Directory.CreateDirectory(folder);
                Check(ProductionConnectionSettings.FindSettingsFile() == AppDomain.CurrentDomain.SetupInformation.ConfigurationFile);
                string legacy = Path.Combine(folder, "app.ini");
                File.WriteAllText(legacy, "[Database.Main.Remote]\nServer=fixture.invalid\nDatabase=fixture\n[Drawings]\nRootDirectory=\\\\fixture\\drawings\n");
                var xml = new System.Xml.XmlDocument();
                xml.LoadXml("<configuration><appSettings /></configuration>");
                foreach (var pair in ProductionConnectionSettings.ReadValues(legacy))
                {
                    var entry = xml.CreateElement("add");
                    entry.SetAttribute("key", pair.Key.TrimStart('/'));
                    entry.SetAttribute("value", pair.Value);
                    xml.DocumentElement.FirstChild.AppendChild(entry);
                }
                Action<string, string> add = (key, value) =>
                {
                    var entry = xml.CreateElement("add"); entry.SetAttribute("key", key); entry.SetAttribute("value", value);
                    xml.DocumentElement.FirstChild.AppendChild(entry);
                };
                add("SmtpHost", "fixture.invalid"); add("SmtpSubjectPrefix", "A & B <test>");
                add("EnableErrorEmailNotification", "true"); add("StackPlan/MaxWeightOfBasketCrane1", "1600");
                add("Runtime/AutoLogin", "false"); add("Runtime/LoginName", "viewer");
                add("StackPlan/MainTimerSeconds", "2"); add("StackPlan/DbCheckSeconds", "120");
                add("Wpf.Plc/Enabled", "false");
                xml.Save(adjacent);
                var configured = ProductionConnectionSettings.Load(adjacent);
                Check(configured.DrawingDirectory == ProductionConnectionSettings.Load(legacy).DrawingDirectory);
                Check(!configured.AutoLoginEnabled && configured.StartupLoginName == "viewer");
                Check(configured.HeaderRefreshSeconds == 2 && configured.RefreshSeconds == 120);
                Check(configured.LayoutForPress(1).MaxBasketWeight == 1600 && !configured.Plc.Enabled);
                var email = AlertEmailSettings.Load(adjacent);
                Check(email.Enabled && email.Host == "fixture.invalid" && email.Prefix == "A & B <test>");
                // Mapped files must be read afresh, including email settings.
                xml.DocumentElement.FirstChild.LastChild.Attributes["value"].Value = "true";
                xml.Save(adjacent);
                Check(ProductionConnectionSettings.Load(adjacent).Plc.Enabled);
                File.WriteAllText(adjacent, "<configuration><appSettings>");
                bool rejected = false;
                try { ProductionConnectionSettings.Load(adjacent); }
                catch (System.Configuration.ConfigurationErrorsException) { rejected = true; }
                Check(rejected);
                adjacent = legacy;
                string profile = "[Database.Main.Remote]\nServer=fixture.invalid\nDatabase=fixture\n";
                File.WriteAllText(adjacent, profile);
                var settings = ProductionConnectionSettings.Load(adjacent);
                Check(settings.AutoLoginEnabled && settings.StartupLoginName == "admin");
                File.WriteAllText(adjacent, profile + "[Runtime]\nAutoLogin=false\nLoginName=viewer\n");
                settings = ProductionConnectionSettings.Load(adjacent);
                Check(!settings.AutoLoginEnabled && settings.StartupLoginName == "viewer");
                File.WriteAllText(adjacent, profile + "[Runtime]\nLoginName=\n");
                Check(ProductionConnectionSettings.Load(adjacent).StartupLoginName == "admin");
            }
            finally
            {
                string full = Path.GetFullPath(folder);
                if (!string.Equals(Path.GetDirectoryName(full).TrimEnd(Path.DirectorySeparatorChar), Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
                    || !Path.GetFileName(full).StartsWith("ApexDeploymentChecks_", StringComparison.Ordinal))
                {
                    throw new InvalidDataException("Unexpected deployment fixture cleanup target.");
                }

                if (Directory.Exists(full))
                {
                    Directory.Delete(full, true);
                }
            }
        }
        private static void Check(bool value)
        {
            if (!value)
            {
                throw new InvalidDataException("Application configuration checks failed.");
            }
        }
    }
}
