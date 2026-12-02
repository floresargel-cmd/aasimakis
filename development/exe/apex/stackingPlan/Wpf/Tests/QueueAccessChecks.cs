using System;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    internal static class QueueAccessChecks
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
        private static async Task<int> Scalar(string source, string sql)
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
        private static async Task Denied(Func<Task> action, string message)
        {
            bool denied = false;
            try
            {
                await action();
            }
            catch (UnauthorizedAccessException) { denied = true; }
            Check(denied, message);
        }
        internal static async Task VerifyAsync(string source, OperatorSession admin)
        {
            await Denied(async () => { await OperatorSession.LoginAsync(source, "save-check", "incorrect", CancellationToken.None); }, "Incorrect password was accepted.");
            await Denied(async () => { await OperatorSession.LoginAsync(source, "' OR 1=1--", "fixture-only", CancellationToken.None); }, "Login input was not treated as a parameter.");
            var office = await OperatorSession.LoginAsync(source, "office", "fixture-only", CancellationToken.None);
            var press = await OperatorSession.LoginAsync(source, "press", "fixture-only", CancellationToken.None);
            var stacker = await OperatorSession.LoginAsync(source, "stacker", "fixture-only", CancellationToken.None);
            ProductionDetailsChecks.VerifyDraft(admin, stacker, press);
            await ProductionDetailsSaveChecks.VerifyAsync(source, admin, press);
            Check(office.Has(OperatorRole.Office) && !office.Has(OperatorRole.Press), "Login did not retain the exact role bits.");
            await Execute(source, @"DELETE dbo.epicsProduction2; DELETE dbo.profileCode;
INSERT dbo.epicsProduction2(soNum,die,pressNum,productionOrder,status,totalQuantity,quantityInBaskets,temper,length,linearDencity,doubleLength,isVirtual,onNextLayer,onNextBasket)
VALUES('100-1-1',1101,1,10,0,10,0,'T1',6000,0.1,1,1,0,0),('200-1-1',1102,1,20,0,20,0,'T1',6000,0.1,1,1,0,0),
('300-1-1',1103,1,30,0,30,0,'T1',6000,0.1,1,0,0,0),('400-1-1',1104,2,10,0,40,0,'T1',6000,0.1,1,1,0,0);
UPDATE dbo.users SET needsUpdate=0;");
            var store = new ProductionQueueStore(source, admin);
            var rows = await store.LoadAsync(1, 0);
            Check(rows.Count == 3 && rows.All(row => row.Press == 1), "Queue load did not isolate the press.");
            var original = rows[0];
            var changed = original.Copy();
            changed.Status = 1;
            await Denied(() => new ProductionQueueStore(source, office).SaveAsync(original, changed), "Office-only user could mark production on press.");
            await new ProductionQueueStore(source, press).SaveAsync(original, changed);
            rows = await store.LoadAsync(1, 1);
            Check(rows.Count == 1, "On-press status did not persist.");
            original = rows[0];
            changed = original.Copy();
            changed.Status = 2;
            await Denied(() => new ProductionQueueStore(source, press).SaveAsync(original, changed), "Press-only user could finish production.");
            await new ProductionQueueStore(source, stacker).SaveAsync(original, changed);
            original = (await store.LoadAsync(1, 2))[0];
            changed = original.Copy();
            changed.Status = 0;
            await store.SaveAsync(original, changed);
            original = (await store.LoadAsync(1, 0))[0];
            changed = original.Copy();
            changed.Total = 15;
            await Denied(() => new ProductionQueueStore(source, office).SaveAsync(original, changed), "Total quantity did not require Office and Stacker together.");
            await store.SaveAsync(original, changed);
            original = (await store.LoadAsync(1, 0))[0];
            changed = original.Copy();
            changed.InBaskets = 3;
            await new ProductionQueueStore(source, stacker).SaveAsync(original, changed);
            original = (await store.LoadAsync(1, 0))[0];
            changed = original.Copy();
            changed.Length = 5000;
            changed.Density = 0.2;
            changed.Temper = "T6";
            changed.DoubleLengthCode = 2;
            await new ProductionQueueStore(source, office).SaveAsync(original, changed);
            Check(await Scalar(source, "SELECT COUNT(*) FROM profileCode WHERE die=1101 AND sp1=1 AND sp2=1 AND sp4=1 AND sp5=1 AND sp8=1") == 1,
                "Changing double length must recalculate saved spacer positions like the old app.");
            var imported = (await store.LoadAsync(1, 0)).Single(row => row.Die == 1103);
            var invalid = imported.Copy();
            invalid.Length = 7000;
            await Denied(() => store.SaveAsync(imported, invalid), "Imported length was editable.");
            original = (await store.LoadAsync(1, 0)).Single(row => row.Die == 1101);
            changed = original.Copy();
            changed.Temper = "T5";
            await Execute(source, "UPDATE dbo.users SET office=0 WHERE login='office'");
            await Denied(() => new ProductionQueueStore(source, office).SaveAsync(original, changed), "Role revocation was not checked when saving.");
            await Execute(source, "UPDATE dbo.users SET office=1 WHERE login='office'");
            await Execute(source, "UPDATE dbo.epicsProduction2 SET temper='T7' WHERE die=1101");
            bool conflict = false;
            try
            {
                await store.SaveAsync(original, changed);
            }
            catch (EditConflictException) { conflict = true; }
            Check(conflict, "Concurrent field changes were overwritten.");
            rows = await store.LoadAsync(1, 0);
            await store.MoveBeforeAsync(rows[2], rows[1], false);
            rows = await store.LoadAsync(1, 0);
            Check(rows.Select(row => row.Die).SequenceEqual(new[] { 1101, 1103, 1102 }), "Queue move did not retain the intended order.");
            await store.MoveBeforeAsync(rows[2], null, true);
            rows = await store.LoadAsync(1, 0);
            var nextRow = rows.First(row => row.InBaskets == 0);
            Check(nextRow.Die == 1102 && !nextRow.NextLayer && !nextRow.NextBasket && nextRow.DoubleLengthCode == 0 && rows[0].Die == 1101,
                "Mark as next did not apply the original normalization atomically.");
            conflict = false;
            try
            {
                await store.MoveBeforeAsync(rows.Single(row => row.Die == 1101), null, true);
            }
            catch (EditConflictException) { conflict = true; }
            Check(conflict, "An already stacked order could be marked next.");
            await store.CreateVirtualAsync(1, 2001);
            var virtualRow = (await store.LoadAsync(1, 0)).Single(row => row.Die == 2001);
            Check(virtualRow.IsVirtual && virtualRow.Total == 1 && virtualRow.Length == 6000 && virtualRow.Press == 1 && virtualRow.So == "null", "Virtual defaults or press scope differ from the migrated behavior.");
            Check(await Scalar(source, "SELECT productionOrder FROM dbo.epicsProduction2 WHERE pressNum=2") == 10, "Queue operations changed the other press.");
            Check(await Scalar(source, "SELECT COUNT(*) FROM dbo.users WHERE needsUpdate=1") == 5, "Saved changes did not notify existing clients.");
            var window = new ProductionQueueWindow(source, admin, 1);
            window.TemperInput.ItemsSource = await store.LoadTempersAsync();
            window.QueueRows.ItemsSource = await store.LoadAsync(1, 0);
            window.QueueRows.SelectedIndex = 0;
            App.RenderContent((System.Windows.FrameworkElement)window.Content, 1120, 820, Path.Combine(Path.GetTempPath(), "apex-wpf-production-queue.png"));
            window.Close();
            var login = new LoginWindow(source);
            App.RenderContent((System.Windows.FrameworkElement)login.Content, 420, 370, Path.Combine(Path.GetTempPath(), "apex-wpf-login.png"));
            login.Close();
        }
    }
}
