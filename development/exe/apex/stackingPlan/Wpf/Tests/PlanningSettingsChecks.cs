using System;
using System.Data.SqlClient;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    internal static class PlanningSettingsChecks
    {
        private static void Check(bool value, string message)
        {
            if (!value)
            {
                throw new InvalidDataException(message);
            }
        }
        private static async Task Execute(string source, string sql)
        {
            using (var connection = new SqlConnection(source))
            {
                await connection.OpenAsync();
                using (var command = new SqlCommand(sql, connection))
                {
                    await command.ExecuteNonQueryAsync();
                }
            }
        }
        private static async Task<string> Scalar(string source, string sql)
        {
            using (var connection = new SqlConnection(source))
            {
                await connection.OpenAsync();
                using (var command = new SqlCommand(sql, connection))
                {
                    return Convert.ToString(await command.ExecuteScalarAsync());
                }
            }
        }
        private static PlanningSettingsValues Values(int support = 75, double arc = 22.5, int limit = 12)
        {
            return new PlanningSettingsValues { MinimumSupport = support, ArcAngle = arc, ProfileLimit = limit };
        }
        private static async Task Conflict(Func<Task> action)
        {
            bool failed = false;
            try
            {
                await action();
            }
            catch (EditConflictException) { failed = true; }
            Check(failed, "A concurrent changed-field update was overwritten.");
        }
        internal static void VerifyGeometry()
        {
            foreach (var invalid in new[] { Values(65), Values(91), Values(75, 9.99), Values(75, 45.01), Values(75, double.NaN), Values(75, 20.001), Values(75, 20, -1) })
            {
                bool rejected = false;
                try
                {
                    invalid.Validate();
                }
                catch (InvalidDataException) { rejected = true; }
                Check(rejected, "Invalid planning settings were accepted.");
            }
            Values(66, 10, 0).Validate();
            Values(90, 45, int.MaxValue).Validate();
            string root = Path.Combine(Path.GetTempPath(), "ApexSettingsDrawings_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(Path.Combine(root, "1000"));
                File.WriteAllText(Path.Combine(root, "1000", "1001.dxf"), "0\nSECTION\n2\nENTITIES\n0\nCIRCLE\n10\n5\n20\n5\n40\n5\n0\nENDSEC\n0\nEOF\n");
                var store = new DxfProfileStore(root);
                var fine = store.LoadAtArc(1001, 0, 0, 1, CancellationToken.None, 10);
                var coarse = store.LoadAtArc(1001, 0, 0, 1, CancellationToken.None, 45);
                var restored = store.LoadAtArc(1001, 0, 0, 1, CancellationToken.None, 10);
                Check(fine.Outline != null && coarse.Outline != null && fine.Outline.GetFlattenedPathGeometry().Figures.Count > coarse.Outline.GetFlattenedPathGeometry().Figures.Count
                    && !ReferenceEquals(fine.Outline, coarse.Outline) && ReferenceEquals(fine.Outline, restored.Outline), "Arc precision changes did not select a different immutable drawing/cache entry.");
            }
            finally
            {
                string full = Path.GetFullPath(root);
                if (Path.GetDirectoryName(full).TrimEnd(Path.DirectorySeparatorChar) != Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar) || !Path.GetFileName(full).StartsWith("ApexSettingsDrawings_", StringComparison.Ordinal))
                {
                    throw new InvalidDataException("Unexpected settings drawing fixture cleanup target.");
                }

                if (Directory.Exists(full))
                {
                    Directory.Delete(full, true);
                }
            }
        }
        internal static async Task VerifyDatabaseAsync(string source, OperatorSession user)
        {
            var builder = new SqlConnectionStringBuilder(source);
            if (builder.DataSource != @"(localdb)\MSSQLLocalDB" || !builder.InitialCatalog.StartsWith("ApexStackPlanSaveChecks_", StringComparison.Ordinal))
            {
                throw new InvalidDataException("Settings checks require the isolated LocalDB fixture.");
            }

            await Execute(source, "CREATE TABLE dbo.settings(tid int IDENTITY PRIMARY KEY,name varchar(50),value varchar(50)); INSERT dbo.settings(name,value) VALUES('namelayerMinSuportLength','70'),('arcAngleForLine','20'); ALTER TABLE dbo.users ADD maxNoOfProfilesToLoad int NULL");
            await Execute(source, "UPDATE dbo.users SET maxNoOfProfilesToLoad=10,needsUpdate=0; UPDATE dbo.users SET maxNoOfProfilesToLoad=20 WHERE tid=1");
            var store = new PlanningSettingsStore(source, user);
            var original = await store.LoadAsync(CancellationToken.None);
            Check(await store.SaveAsync(original, Values(), CancellationToken.None), "Settings did not save.");
            Check(await Scalar(source, "SELECT value FROM dbo.settings WHERE name='namelayerMinSuportLength'") == "75"
                && await Scalar(source, "SELECT value FROM dbo.settings WHERE name='arcAngleForLine'") == "22.5"
                && await Scalar(source, "SELECT maxNoOfProfilesToLoad FROM dbo.users WHERE tid=1") == "12"
                && await Scalar(source, "SELECT COUNT(*) FROM dbo.users WHERE tid<>1 AND maxNoOfProfilesToLoad=10") == "4", "Settings values or the account-only limit were persisted incorrectly.");
            Check(await Scalar(source, "SELECT COUNT(*) FROM dbo.users WHERE needsUpdate=1") == "5", "Other clients were not notified.");
            await Execute(source, "UPDATE dbo.users SET needsUpdate=0");
            Check(!await store.SaveAsync(original, Values(), CancellationToken.None) && await Scalar(source, "SELECT SUM(needsUpdate) FROM dbo.users") == "0", "A desired-value retry rewrote settings or notifications.");
            original = await store.LoadAsync(CancellationToken.None);
            await Execute(source, "UPDATE dbo.settings SET value='39' WHERE name='arcAngleForLine'");
            await store.SaveAsync(original, Values(80), CancellationToken.None);
            Check(await Scalar(source, "SELECT value FROM dbo.settings WHERE name='arcAngleForLine'") == "39", "An untouched setting changed by another operator was overwritten.");
            original = await store.LoadAsync(CancellationToken.None);
            await Execute(source, "UPDATE dbo.settings SET value='41' WHERE name='arcAngleForLine'; UPDATE dbo.users SET needsUpdate=0");
            await Conflict(() => store.SaveAsync(original, Values(85, 42, 99), CancellationToken.None));
            Check(await Scalar(source, "SELECT value FROM dbo.settings WHERE name='namelayerMinSuportLength'") == "80" && await Scalar(source, "SELECT maxNoOfProfilesToLoad FROM dbo.users WHERE tid=1") == "12"
                && await Scalar(source, "SELECT SUM(needsUpdate) FROM dbo.users") == "0", "An arc conflict left partial settings/account changes.");
            original = await store.LoadAsync(CancellationToken.None);
            await Execute(source, "UPDATE dbo.users SET maxNoOfProfilesToLoad=15 WHERE tid=1");
            await Conflict(() => store.SaveAsync(original, Values(86, 42, 20), CancellationToken.None));
            Check(await Scalar(source, "SELECT value FROM dbo.settings WHERE name='namelayerMinSuportLength'") == "80" && await Scalar(source, "SELECT value FROM dbo.settings WHERE name='arcAngleForLine'") == "41", "An account conflict left partial shared settings.");
            original = await store.LoadAsync(CancellationToken.None);
            await store.SaveAsync(original, Values(80, 41, 0), CancellationToken.None);
            var all = await store.LoadAsync(CancellationToken.None);
            var effective = PlanningSettingsStore.Effective(all, 20, 20);
            Check(effective.ProfileLimit == 0 && effective.SqlLimit == int.MaxValue && all.Values(20, 20).ProfileLimit == 0, "Zero did not mean all in the UI and SQL queue limit.");
            await Execute(source, "UPDATE dbo.users SET maxNoOfProfilesToLoad=2147483647 WHERE tid=1");
            all = await store.LoadAsync(CancellationToken.None);
            Check(all.Values(20, 20).ProfileLimit == 0, "Legacy unlimited profile limits were not normalized.");
            await store.SaveAsync(all, Values(80, 41, int.MaxValue), CancellationToken.None);
            await Execute(source, "UPDATE dbo.settings SET value='20.123' WHERE name='arcAngleForLine'");
            original = await store.LoadAsync(CancellationToken.None);
            await store.SaveAsync(original, Values(80, 20.12, 7), CancellationToken.None);
            Check(await Scalar(source, "SELECT value FROM dbo.settings WHERE name='arcAngleForLine'") == "20.123", "Display precision rewrote an untouched setting.");
            await Execute(source, "DELETE dbo.settings WHERE name='arcAngleForLine'");
            original = await store.LoadAsync(CancellationToken.None);
            await store.SaveAsync(original, Values(80, 20, 7), CancellationToken.None);
            await store.SaveAsync(original, Values(80, 20, 7), CancellationToken.None);
            Check(await Scalar(source, "SELECT COUNT(*) FROM dbo.settings WHERE name='arcAngleForLine'") == "1", "Missing-row retries inserted duplicate settings.");
            await Execute(source, "INSERT dbo.settings(name,value) VALUES(' arcAngleForLine','20')");
            bool duplicate = false;
            try
            {
                await store.LoadAsync(CancellationToken.None);
            }
            catch (InvalidDataException) { duplicate = true; }
            Check(duplicate, "Duplicate planning entries were silently selected.");
            await Execute(source, "DELETE dbo.settings WHERE name LIKE ' %'");
            original = await store.LoadAsync(CancellationToken.None);
            using (var cancellation = new CancellationTokenSource())
            {
                cancellation.Cancel();
                bool stopped = false;
                try
                {
                    await store.SaveAsync(original, Values(90, 45, 1), cancellation.Token);
                }
                catch (OperationCanceledException) { stopped = true; }
                Check(stopped && await Scalar(source, "SELECT value FROM dbo.settings WHERE name='namelayerMinSuportLength'") == "80", "Cancelled settings were saved.");
            }
            await Execute(source, "UPDATE dbo.users SET login='revoked-settings' WHERE tid=1");
            bool denied = false;
            try
            {
                await store.SaveAsync(original, Values(90, 45, 1), CancellationToken.None);
            }
            catch (UnauthorizedAccessException) { denied = true; }
            Check(denied, "An invalidated application session saved settings.");
            await Execute(source, "UPDATE dbo.users SET login='save-check' WHERE tid=1");
            var unsigned = new PlanningSettingsStore(source, null);
            denied = false;
            try
            {
                await unsigned.SaveAsync(await unsigned.LoadAsync(CancellationToken.None), Values(), CancellationToken.None);
            }
            catch (UnauthorizedAccessException) { denied = true; }
            Check(denied, "An unsigned user saved shared settings.");
            var viewer = await OperatorSession.LoginAsync(source, "viewer", "fixture-only", CancellationToken.None);
            var viewerStore = new PlanningSettingsStore(source, viewer);
            await viewerStore.SaveAsync(await viewerStore.LoadAsync(CancellationToken.None), Values(80, 20, 11), CancellationToken.None);
            Check(await Scalar(source, "SELECT maxNoOfProfilesToLoad FROM dbo.users WHERE tid=5") == "11" && await Scalar(source, "SELECT maxNoOfProfilesToLoad FROM dbo.users WHERE tid=1") == "7", "Legacy authenticated settings access modified a different account.");
            var window = new PlanningSettingsWindow(store, true, 20, 20);
            await window.LoadAsync();
            App.RenderContent((System.Windows.FrameworkElement)window.Content, 610, 580, Path.Combine(Path.GetTempPath(), "apex-wpf-planning-settings.png"));
            window.Close();
            var readOnly = new PlanningSettingsWindow(unsigned, false, 20, 20);
            await readOnly.LoadAsync();
            Check(!readOnly.SaveButton.IsEnabled && readOnly.Support.IsReadOnly && readOnly.Limit.IsReadOnly, "Unsigned settings were editable.");
            readOnly.Close();
            await Execute(source, "ALTER TABLE dbo.users DROP COLUMN maxNoOfProfilesToLoad");
            original = await store.LoadAsync(CancellationToken.None);
            Check(!original.HasLimitColumn, "Missing account preference schema was not detected.");
            await store.SaveAsync(original, Values(88, 20, 20), CancellationToken.None);
            bool missing = false;
            try
            {
                await store.SaveAsync(original, Values(88, 20, 3), CancellationToken.None);
            }
            catch (InvalidDataException) { missing = true; }
            Check(missing, "A missing account-limit column silently accepted an account change.");
        }
    }
}
