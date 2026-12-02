using System;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace ApexStackPlan.Wpf
{
    internal static class OperatorActionChecks
    {
        private static void Check(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidDataException(message);
            }
        }
        internal static void Verify(string imagePath)
        {
            var control = ModifierKeys.Control;
            foreach (var pair in new[] { Tuple.Create(Key.Left, OperatorAction.Earlier), Tuple.Create(Key.Right, OperatorAction.Later),
                Tuple.Create(Key.Delete, OperatorAction.Delete), Tuple.Create(Key.N, OperatorAction.Next), Tuple.Create(Key.C, OperatorAction.Equipment) })
            {
                Check(OperatorShortcuts.Resolve(pair.Item1, control, false, false) == pair.Item2, "Missing operator shortcut.");
                Check(OperatorShortcuts.Resolve(pair.Item1, control, true, false) == OperatorAction.None, "Operator shortcut intercepted text editing.");
                Check(OperatorShortcuts.Resolve(pair.Item1, control | ModifierKeys.Alt, false, false) == OperatorAction.None, "AltGr intercepted.");
            }
            Check(OperatorShortcuts.Resolve(Key.C, control, false, true) == OperatorAction.None, "Grid copy intercepted.");
            Check(OperatorShortcuts.Resolve(Key.Q, control, true, false) == OperatorAction.About, "Legacy About shortcut missing.");
            Check(OperatorShortcuts.Resolve(Key.O, control, false, false) == OperatorAction.Settings && OperatorShortcuts.Resolve(Key.P, control, false, false) == OperatorAction.Ovens, "Settings/oven shortcut missing.");
            Check(OperatorShortcuts.Resolve(Key.F1, ModifierKeys.None, true, false) == OperatorAction.Help, "Help unavailable in text entry.");
            foreach (var modifier in new[] { ModifierKeys.None, control })
            {
                Check(OperatorShortcuts.Resolve(Key.F5, modifier, false, false) == OperatorAction.Refresh, "Refresh shortcut missing.");
            }

            foreach (var key in new[] { Key.Add, Key.OemPlus })
            {
                foreach (var modifier in new[] { control, control | ModifierKeys.Shift })
                {
                    Check(OperatorShortcuts.Resolve(key, modifier, false, false) == OperatorAction.Virtual, "Virtual creation shortcut missing.");
                }
            }

            Check(VirtualProductionWindow.ParseDie("1001") == 1001 && VirtualProductionWindow.ParseDie(int.MaxValue.ToString()) == int.MaxValue, "Die bounds changed.");
            foreach (string invalid in new[] { "1000", "-1", "abc", "2147483648", "" })
            {
                bool rejected = false;
                try
                {
                    VirtualProductionWindow.ParseDie(invalid);
                }
                catch (InvalidDataException) { rejected = true; }
                Check(rejected, "Invalid virtual die accepted.");
            }
            string folder = Path.Combine(Path.GetTempPath(), "ApexOperatorChecks_" + Guid.NewGuid().ToString("N"));
            try
            {
                Check(ProductionDeletion.Log("fixture\noperator", new QueueProductionRow { Id = 1, Press = 1, Die = 1001, So = "SO\nquoted\"" }, "Requested", folder), "Audit write failed.");
                string[] lines = File.ReadAllLines(Directory.GetFiles(folder).Single());
                Check(lines.Length == 1 && lines[0].Contains("Requested") && lines[0].Contains("\\n"), "Audit line escaping failed.");
                Check(!ProductionDeletion.Log("fixture", new QueueProductionRow(), "test", "relative-audit-path"), "Relative audit path accepted.");
            }
            finally
            {
                string full = Path.GetFullPath(folder);
                if (!string.Equals(Path.GetDirectoryName(full).TrimEnd(Path.DirectorySeparatorChar), Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)
                    || !Path.GetFileName(full).StartsWith("ApexOperatorChecks_", StringComparison.Ordinal))
                {
                    throw new InvalidDataException("Unexpected audit fixture cleanup target.");
                }

                if (Directory.Exists(full))
                {
                    Directory.Delete(full, true);
                }
            }
            var help = new OperatorHelpWindow();
            App.RenderContent((FrameworkElement)help.Content, 950, 700, imagePath + ".help.png");
            help.SearchInput.Text = "Ctrl+Delete";
            Check(help.Find(), "Bundled help search failed.");
            help.SearchInput.Text = "missing-help-token-7d2a";
            Check(!help.Find(), "Help search falsely matched.");
            help.Close();
            var dialog = new VirtualProductionWindow(1);
            App.RenderContent((FrameworkElement)dialog.Content, 440, 250, imagePath + ".virtual.png");
            dialog.Close();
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
        private static async Task<int> Count(string source, string sql)
        {
            using (var connection = new SqlConnection(source))
            {
                await connection.OpenAsync();
                using (var command = new SqlCommand(sql, connection))
                {
                    return Convert.ToInt32(await command.ExecuteScalarAsync());
                }
            }
        }
        internal static async Task VerifyDatabaseAsync(string source, OperatorSession user)
        {
            var builder = new SqlConnectionStringBuilder(source);
            if (builder.DataSource != @"(localdb)\MSSQLLocalDB" || !builder.InitialCatalog.StartsWith("ApexStackPlanSaveChecks_", StringComparison.Ordinal))
            {
                throw new InvalidDataException("Deletion tests require an isolated fixture.");
            }

            await Execute(source, @"DELETE dbo.epicsProduction2; SET IDENTITY_INSERT dbo.epicsProduction2 ON;
INSERT dbo.epicsProduction2(tid,soNum,die,pressNum,status,onNextLayer,onNextBasket,length,doubleLength,totalQuantity,quantityInBaskets,productionOrder)
VALUES(1,'fixture-order',101,1,0,0,0,6000,0,99,0,10),(2,'fixture-order',101,2,0,0,0,6000,0,99,0,10),
(3,'initial',101,1,-1,0,0,6000,0,99,0,20),(4,'started',101,1,1,0,0,6000,0,99,0,30),
(5,'counted',101,1,0,0,0,6000,0,99,1,40),(6,'finished',101,1,2,0,0,6000,0,99,0,50);
SET IDENTITY_INSERT dbo.epicsProduction2 OFF; UPDATE dbo.users SET needsUpdate=0;");
            var store = new ProductionQueueStore(source, user);
            var original = (await store.LoadAsync(1, -99)).Single(row => row.Id == 1);
            var queueWindow = new ProductionQueueWindow(source, user, 1);
            queueWindow.TemperInput.ItemsSource = await store.LoadTempersAsync();
            queueWindow.QueueRows.ItemsSource = await store.LoadAsync(1, -99);
            queueWindow.QueueRows.SelectedIndex = 0;
            Check(queueWindow.DeleteButton.IsEnabled && queueWindow.RequireCleanTyping(), "Unstarted order UI blocked deletion.");
            queueWindow.TotalInput.Text = "100";
            Check(!queueWindow.RequireCleanTyping(), "Typed order changes did not block a queue mutation.");
            queueWindow.TotalInput.Text = "99";
            queueWindow.QueueRows.SelectedItem = queueWindow.QueueRows.Items.Cast<QueueProductionRow>().Single(row => row.Id == 3);
            Check(queueWindow.DeleteButton.IsEnabled && queueWindow.RequireCleanTyping(), "Initial-order deletion UI blocked.");
            App.RenderContent((FrameworkElement)queueWindow.Content, 1120, 820, Path.Combine(Path.GetTempPath(), "apex-wpf-delete-order.png"));
            queueWindow.Close();
            foreach (var row in (await store.LoadAsync(1, -99)).Where(row => row.Id >= 4))
            {
                Check(!ProductionQueueStore.CanDelete(row), "Started/counted order eligible for deletion.");
                bool rejected = false;
                try
                {
                    await store.DeleteAsync(row);
                }
                catch (InvalidDataException) { rejected = true; }
                Check(rejected, "Protected order deleted.");
            }
            foreach (string alteration in new[] { "soNum='changed'", "die=102", "pressNum=2", "status=1", "quantityInBaskets=1", "productionOrder=11", "onNextLayer=1", "onNextBasket=1", "totalQuantity=100", "length=6100", "doubleLength=2", "linearDencity=0.5", "isVirtual=1" })
            {
                await Execute(source, "UPDATE dbo.epicsProduction2 SET " + alteration + " WHERE tid=1");
                bool rejected = false;
                try
                {
                    await store.DeleteAsync(original);
                }
                catch (EditConflictException) { rejected = true; }
                Check(rejected && await Count(source, "SELECT COUNT(*) FROM dbo.epicsProduction2 WHERE tid=1") == 1, "Stale deletion accepted: " + alteration);
                await Execute(source, "UPDATE dbo.epicsProduction2 SET soNum='fixture-order',die=101,pressNum=1,status=0,quantityInBaskets=0,productionOrder=10,onNextLayer=0,onNextBasket=0,totalQuantity=99,length=6000,doubleLength=0,linearDencity=0.1,isVirtual=0 WHERE tid=1");
            }
            await Execute(source, "CREATE TRIGGER dbo.fixtureDeleteNotifyFailure ON dbo.users AFTER UPDATE AS THROW 51000,'fixture notification failure',1");
            bool rolledBack = false;
            try
            {
                await store.DeleteAsync(original);
            }
            catch (SqlException) { rolledBack = true; }
            await Execute(source, "DROP TRIGGER dbo.fixtureDeleteNotifyFailure");
            Check(rolledBack && await Count(source, "SELECT COUNT(*) FROM dbo.epicsProduction2 WHERE tid=1") == 1 && await Count(source, "SELECT COUNT(*) FROM dbo.users WHERE needsUpdate<>0") == 0, "Deletion and notification were not atomic.");
            await Execute(source, "CREATE TRIGGER dbo.fixtureRetainProduction ON dbo.epicsProduction2 INSTEAD OF DELETE AS BEGIN SET NOCOUNT ON; END");
            bool retained = false;
            try
            {
                await store.DeleteAsync(original);
            }
            catch (EditConflictException) { retained = true; }
            await Execute(source, "DROP TRIGGER dbo.fixtureRetainProduction");
            Check(retained && await Count(source, "SELECT COUNT(*) FROM dbo.epicsProduction2 WHERE tid=1") == 1, "Database-retained order reported as deleted.");
            int profiles = await Count(source, "SELECT COUNT(*) FROM dbo.profileCode"), history = await Count(source, "SELECT COUNT(*) FROM dbo.LayerSummary");
            Check(await store.DeleteAsync(original), "Scheduled deletion failed.");
            Check(!await store.DeleteAsync(original), "Missing-row retry was not idempotent.");
            Check(await Count(source, "SELECT COUNT(*) FROM dbo.epicsProduction2") == 5 && await Count(source, "SELECT COUNT(*) FROM dbo.epicsProduction2 WHERE tid=2 AND pressNum=2") == 1, "Deletion crossed order/press identity.");
            Check(await Count(source, "SELECT COUNT(*) FROM dbo.profileCode") == profiles && await Count(source, "SELECT COUNT(*) FROM dbo.LayerSummary") == history, "Deletion changed profile/history.");
            Check(await Count(source, "SELECT COUNT(*) FROM dbo.users WHERE needsUpdate=0") == 0, "Deletion did not notify existing clients.");
            var viewer = await OperatorSession.LoginAsync(source, "viewer", "fixture-only", CancellationToken.None);
            var viewerStore = new ProductionQueueStore(source, viewer);
            Check(await viewerStore.DeleteAsync((await viewerStore.LoadAsync(1, -1)).Single()), "Legacy authenticated scheduling access changed.");
            var otherPress = (await viewerStore.LoadAsync(2, 0)).Single();
            await Execute(source, "UPDATE dbo.users SET login='revoked-fixture' WHERE tid=5");
            bool revoked = false;
            try
            {
                await viewerStore.DeleteAsync(otherPress);
            }
            catch (UnauthorizedAccessException) { revoked = true; }
            Check(revoked && await Count(source, "SELECT COUNT(*) FROM dbo.epicsProduction2 WHERE tid=2") == 1, "Invalidated session could delete production.");
            await Execute(source, "UPDATE dbo.users SET login='viewer' WHERE tid=5");
            bool unsigned = false;
            try
            {
                new ProductionQueueStore(source, null);
            }
            catch (UnauthorizedAccessException) { unsigned = true; }
            Check(unsigned, "Unsigned deletion permitted.");
        }
    }
}
