using System;
using System.IO;

namespace ApexStackPlan.Wpf
{
    internal static class DeploymentChecks
    {
        internal static void Verify()
        {
            string folder = Path.Combine(Path.GetTempPath(), "ApexDeploymentChecks_" + Guid.NewGuid().ToString("N"));
            string executable = Path.Combine(folder, "bin"), local = Path.Combine(folder, "local"), common = Path.Combine(folder, "common");
            string machineFile = Path.Combine(common, "APEX", "StackingPlan", "app.ini"), userFile = Path.Combine(local, "ApexStackPlan.Wpf", "app.ini"), adjacent = Path.Combine(executable, "app.ini");
            try
            {
                Directory.CreateDirectory(executable);
                Directory.CreateDirectory(Path.GetDirectoryName(machineFile));
                Directory.CreateDirectory(Path.GetDirectoryName(userFile));
                File.WriteAllText(adjacent, "fixture adjacent");
                Check(ProductionConnectionSettings.FindSettingsFile(executable, local, common) == adjacent);
                File.WriteAllText(machineFile, "fixture machine");
                Check(ProductionConnectionSettings.FindSettingsFile(executable, local, common) == machineFile);
                File.WriteAllText(userFile, "fixture user");
                Check(ProductionConnectionSettings.FindSettingsFile(executable, local, common) == userFile);
                File.Delete(userFile);
                Check(ProductionConnectionSettings.FindSettingsFile(executable, local, common) == machineFile);
                File.Delete(machineFile);
                File.Delete(adjacent);
                File.WriteAllText(adjacent + ".example", "not configured");
                Check(ProductionConnectionSettings.FindSettingsFile(executable, local, common) == null);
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
                throw new InvalidDataException("Deployment settings discovery precedence failed.");
            }
        }
    }
}
