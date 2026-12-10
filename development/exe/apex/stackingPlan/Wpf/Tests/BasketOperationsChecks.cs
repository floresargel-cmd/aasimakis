using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    internal static class BasketOperationsChecks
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
        private static BasketOperationRequest Request(BasketOperationSnapshot state, bool complete = true)
        {
            return new BasketOperationRequest { Snapshot = state, Complete = complete, MaxWeight = 1000, SpacerWeight = 2.6, Layers = state.Layers.Select(row => row.Copy()).ToList(), Quantities = state.Quantities.Select(row => row.Copy()).ToList() };
        }
        private static async Task Conflict(Func<Task> action, string message)
        {
            bool conflict = false;
            try
            {
                await action();
            }
            catch (EditConflictException) { conflict = true; }
            Check(conflict, message);
        }
        internal static async Task VerifyAsync(string source, OperatorSession user)
        {
            await Execute(source, @"CREATE TABLE dbo.baskets(pid int PRIMARY KEY,number int,type int,secFilled int);
CREATE TABLE dbo.positions(pid int PRIMARY KEY,posNumber int,posIndex int,basketTableId int,locked int,targetNumber int,targetIndex int,description char(60));
CREATE TABLE dbo.basketSpacers(tid int IDENTITY PRIMARY KEY,basket int,layer int,inComb int,sp1 int,sp2 int,sp3 int,sp4 int,sp5 int,sp6 int,sp7 int,sp8 int);
CREATE TABLE dbo.PEBaskets(tid int IDENTITY PRIMARY KEY,soNum varchar(80),basketID int,processed int,quantity int);
CREATE TABLE dbo.LayerSummary(id int IDENTITY PRIMARY KEY,pressnum int,basket_id int,Ln_basket int,layer int,sonum varchar(80),dienumber int,total_pcs int,sawjob int);
INSERT dbo.baskets VALUES(7,115,1,100),(8,116,1,200),(9,117,1,300),(10,118,2,0);
INSERT dbo.positions VALUES(99,900,1,7,1,0,0,'in stacker'),(220,910,1,8,1,0,0,'in stacker 2'),(50,400,1,9,1,0,0,'before stacker');
INSERT dbo.basketSpacers VALUES(8,1,0,0,0,0,0,0,0,0,1);");
            var queue = new ProductionQueueStore(source, user);
            var rows = await queue.LoadAsync(1, 0);
            var a = rows.Single(row => row.Die == 1101);
            var b = rows.Single(row => row.Die == 1102);
            await Execute(source, "INSERT dbo.PEBaskets(soNum,basketID,processed,quantity) VALUES('100-1-1',7,0,5),('100-1-1',7,0,9),('100-1-1',7,1,30),('100-1-1',9,0,40)");
            var orders = new[] {
                new ProductionOrder { Id = a.Id, So = a.So, Die = a.Die, Press = 1 }, new ProductionOrder { Id = b.Id, So = b.So, Die = b.Die, Press = 1 }
            };
            var plan = new BasketSnapshot
            {
                IsPlanned = true,
                PlanSequence = 1,
                ReportedBasketId = 115,
                LayoutRules = new LayoutRules(),
                Profiles = new List<ProfileSnapshot> { new ProfileSnapshot { ProductionId = a.Id, So = a.So, Die = a.Die, Quantity = 4, DrawnPieces = 4 },
                    new ProfileSnapshot { ProductionId = b.Id, So = b.So, Die = b.Die, Quantity = 6, DrawnPieces = 6 } },
                LayoutLayers = new List<LayerPlacement> { new LayerPlacement { Layer = 1, Spacers = new[] { true, false, true, false, false, false, false, false } },
                    new LayerPlacement { Layer = 2, Comb = 1, Spacers = new[] { false, true, false, false, false, false, false, false } } }
            };
            var store = new BasketOperationsStore(source, source, user);
            var inventory = await store.LoadInventoryAsync();
            Check(inventory.Count == 3, "Scrap baskets must not be included in production inventory.");
            var selected = inventory.Single(row => row.Id == 7);
            Check(selected.Number == 115 && selected.PositionNumber == 900 && selected.Locked == 1, "Basket number/ID mapping or legacy unlock enum was lost.");
            var state = await store.LoadAsync(selected, 1, plan, orders);
            Check(state.Layers.Count == 20 && state.Quantities[0].QuantityToAdd == 5 && state.Quantities[0].QuantitySource == "Pending production feed" && state.Quantities[1].QuantityToAdd == 6,
                "Ready defaults must use the first unprocessed pending quantity when present and calculated quantity otherwise.");
            Check(await store.SaveAsync(Request(state, false)), "Spacer layout save failed.");
            Check(await Scalar(source, "SELECT COUNT(*) FROM dbo.basketSpacers WHERE basket=7") == 2
                && await Scalar(source, "SELECT COUNT(*) FROM dbo.basketSpacers WHERE basket=115") == 0
                && await Scalar(source, "SELECT COUNT(*) FROM dbo.basketSpacers WHERE basket=8") == 1, "Spacer save used the physical number instead of the database ID or touched another basket.");
            Check(await Scalar(source, "SELECT quantityInBaskets FROM dbo.epicsProduction2 WHERE die=1101") == a.InBaskets, "Saving a layout added production quantities.");
            var ready = Request(state);
            Check(await store.SaveAsync(ready), "Ready did not save its quantities.");
            Check(await Scalar(source, "SELECT quantityInBaskets FROM dbo.epicsProduction2 WHERE die=1101") == a.InBaskets + 5
                && await Scalar(source, "SELECT quantityInBaskets FROM dbo.epicsProduction2 WHERE die=1102") == b.InBaskets + 6, "Ready quantities were not credited exactly once.");
            Check(!await store.SaveAsync(ready), "A same-request retry credited the basket again.");
            state = await store.LoadAsync(selected, 1, plan, orders);
            Check(!await store.SaveAsync(Request(state)), "Reopening the same physical load bypassed its completion receipt.");
            var changed = Request(state);
            changed.Quantities[0].QuantityToAdd++;
            await Conflict(() => store.SaveAsync(changed), "A changed confirmation credited an already completed physical load.");
            Check(await Scalar(source, "SELECT COUNT(*) FROM dbo.WpfBasketReadyReceipts WHERE BasketId=7 AND BasketNumber=115") == 1
                && await Scalar(source, "SELECT COUNT(*) FROM dbo.LayerSummary") == 0, "Completion receipt was missing or operator confirmation invented machine layer history.");
            await Execute(source, "UPDATE dbo.baskets SET secFilled=101 WHERE pid=7");
            state = await store.LoadAsync(selected, 1, plan, orders);
            Check(await store.SaveAsync(Request(state)), "A new physical fill generation could not be completed.");
            Check(await Scalar(source, "SELECT COUNT(*) FROM dbo.WpfBasketReadyReceipts WHERE BasketId=7") == 2, "Distinct physical loads did not get distinct receipts.");
            var office = await OperatorSession.LoginAsync(source, "office", "fixture-only", CancellationToken.None);
            bool denied = false;
            try
            {
                await new BasketOperationsStore(source, source, office).SaveAsync(Request(state, false));
            }
            catch (UnauthorizedAccessException) { denied = true; }
            Check(denied, "A user without Stacker permission saved basket operations.");
            await Execute(source, "UPDATE dbo.users SET stacker=0 WHERE login='save-check'");
            denied = false;
            try
            {
                await store.SaveAsync(Request(state, false));
            }
            catch (UnauthorizedAccessException) { denied = true; }
            Check(denied, "Revoked Stacker permissions were not rechecked.");
            await Execute(source, "UPDATE dbo.users SET stacker=1 WHERE login='save-check'");

            state = await store.LoadAsync(selected, 1, plan, orders);
            await Execute(source, "UPDATE dbo.positions SET targetNumber=400 WHERE basketTableId=7");
            await Conflict(() => store.SaveAsync(Request(state, false)), "A pending basket move was ignored.");
            await Execute(source, "UPDATE dbo.positions SET targetNumber=0,locked=2 WHERE basketTableId=7");
            var locked = await store.LoadAsync(selected, 1, plan, orders);
            await Conflict(() => store.SaveAsync(Request(locked, false)), "Legacy lock value 2 was treated as unlocked.");
            await Execute(source, "UPDATE dbo.positions SET locked=1 WHERE basketTableId=7");
            state = await store.LoadAsync(selected, 1, plan, orders);
            await Execute(source, "INSERT dbo.LayerSummary(pressnum,basket_id,Ln_basket,layer,sonum,dienumber,total_pcs) VALUES(1,115,0,1,'100-1-1',1101,1)");
            await Conflict(() => store.SaveAsync(Request(state, false)), "A changed recorded basket load was ignored.");
            var other = await store.LoadAsync(inventory.Single(row => row.Id == 8), 1, plan, orders);
            await Conflict(() => store.SaveAsync(Request(other, false)), "The other press's physical stacker was changed.");

            // An error on the second order must undo layout replacement, the
            // first order increment, and its completion receipt together.
            await Execute(source, "UPDATE dbo.baskets SET secFilled=102 WHERE pid=7");
            state = await store.LoadAsync(selected, 1, plan, orders);
            var rollback = Request(state);
            rollback.Layers[0].Sp8 = true;
            int before = await Scalar(source, "SELECT quantityInBaskets FROM dbo.epicsProduction2 WHERE die=1101");
            await Execute(source, "CREATE TRIGGER dbo.FailBasketQuantity ON dbo.epicsProduction2 AFTER UPDATE AS BEGIN IF UPDATE(quantityInBaskets) AND EXISTS(SELECT 1 FROM inserted WHERE tid=" + b.Id + ") THROW 50012,'Fixture rollback',1; END");
            bool failed = false;
            try
            {
                await store.SaveAsync(rollback);
            }
            catch (SqlException) { failed = true; }
            Check(failed && await Scalar(source, "SELECT quantityInBaskets FROM dbo.epicsProduction2 WHERE die=1101") == before
                && await Scalar(source, "SELECT sp8 FROM dbo.basketSpacers WHERE basket=7 AND layer=1") == 0
                && await Scalar(source, "SELECT COUNT(*) FROM dbo.WpfBasketReadyReceipts WHERE FillGeneration=102") == 0, "A failed confirmation left partial quantities, settings or a receipt.");
            await Execute(source, "DROP TRIGGER dbo.FailBasketQuantity");
            var overlay = await store.LoadSavedHardwareAsync(new[] { 115, 116 });
            Check(overlay.ContainsKey(115) && overlay[115].Count == 2 && overlay[115][1].InComb, "Saved hardware did not reload by the physical basket number.");
            var invalid = Request(state);
            invalid.MaxWeight = 0.1;
            bool rejected = false;
            try
            {
                invalid.Validate();
            }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected, "Overweight confirmation was accepted.");
            invalid = Request(state, false);
            invalid.Layers[1] = BasketLayerSettings.Create(2, false, new bool[8]);
            invalid.Layers[2].Sp1 = true;
            rejected = false;
            try
            {
                invalid.Validate();
            }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected, "A gap in active basket layers was accepted.");
            var window = new BasketOperationsWindow(store, plan, orders, new LayoutRules { MaxBasketWeight = 1000 }, 1);
            await window.InitializeAsync();
            App.RenderContent((System.Windows.FrameworkElement)window.Content, 1080, 850, Path.Combine(Path.GetTempPath(), "apex-wpf-basket-operations.png"));
            window.Close();
            await Execute(source, "UPDATE dbo.epicsProduction2 SET linearDencity=0.2594 WHERE die=1101");
            var rounded = await store.LoadAsync(selected, 1, plan, orders);
            var roundedRow = rounded.Quantities.First(row => row.Die == 1101);
            Check(Math.Abs(roundedRow.WeightPerPiece - 0.001 * roundedRow.Original.Length * 0.26 / roundedRow.Multiplicity) < 1e-8,
                "Ready validation must use the same two-decimal density as the basket drawing.");
        }
    }
}
