using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ApexStackPlan.Wpf.Infrastructure.Data;

namespace ApexStackPlan.Wpf
{
    internal static class DestinationChangeChecks
    {
        private static void Check(bool value, string message)
        {
            if (!value) { throw new InvalidDataException(message); }
        }
        private static DestinationChangeState State(int number = 78)
        {
            return new DestinationChangeState { BasketId = number, BasketNumber = number, FillGeneration = 100,
                Item = "100-1", Destination = "HCA", Held = true, StartConfirmed = true };
        }
        internal static void Verify()
        {
            Check(DestinationChangeHold.ItemIdentity("virtual-a") != DestinationChangeHold.ItemIdentity("virtual-b")
                && DestinationChangeHold.ItemIdentity("100-1-2") == "100-1", "Order identity normalization");
            var state = State();
            Check(DestinationChangeHold.EvaluatePlan(state, 78, "100-1", "HCA", "200-1", "HCB", true).Blocked,
                "Migrating a legacy hold must preserve it when basket 78 is still the current plan assignment.");
            var released = DestinationChangeHold.EvaluatePlan(state, 0, "", "Unknown", "200-1", "HCB", true);
            Check(!released.Blocked && !state.Held && state.BasketNumber == 0 && state.PlanBased,
                "Basket 78 must not hold a fresh unassigned stacking plan, even if inventory still reports 78.");
            state = State();
            var missing = DestinationChangeHold.EvaluatePlan(state, 0, "", "Unknown", "200-1", "Unknown", true);
            Check(missing.Blocked && missing.RequiredBasketNumber == 0 && missing.PromptKey.Length == 0 && !state.Held,
                "Missing routing must have its own message after releasing a stale basket hold.");
            state = new DestinationChangeState();
            for (int number = 84; number <= 86; number++)
            {
                Check(!DestinationChangeHold.EvaluatePlan(state, number, "100-1", "HCA", "100-1", "HCA", true).Blocked
                    && state.BasketNumber == number, "One order must track each assigned basket in the current stacking plan.");
            }
            var hold = DestinationChangeHold.EvaluatePlan(state, 86, "100-1", "HCA", "200-1", "HCB", true);
            Check(hold.Blocked && hold.RequiredBasketNumber == 86 && state.Held, "The destination hold must follow current plan basket 86.");
            Check(DestinationChangeHold.EvaluatePlan(state, 86, "100-1", "HCA", "200-1", "HCB", true).Blocked,
                "Refresh must preserve a hold while the plan still continues basket 86.");
            Check(DestinationChangeHold.EvaluatePlan(state, 86, "100-1", "HCA", "100-1", "HCA", true).Blocked,
                "Reordering an unchanged assigned basket must not acknowledge a hold.");
            Check(!DestinationChangeHold.EvaluatePlan(state, 87, "200-1", "HCB", "200-1", "HCB", true).Blocked && !state.Held,
                "A fresh assigned basket must release the previous plan's hold.");
            state = new DestinationChangeState { BasketNumber = 86, Item = "100-1", Destination = "HCA" };
            Check(!DestinationChangeHold.EvaluatePlan(state, 86, "100-1", "HCA", "200-1", "HCB", false).Blocked && !state.Held,
                "Looking ahead must not latch a hold before an order is active or explicitly requested.");
            var data = PlanData(1, new QueueProductionRow { Id = 1, So = "200-1-1", Press = 1 }, null, 0, 0);
            data.Future.Plan.Baskets[0].Number = 1;
            data.Future.Plan.Baskets[0].ReportedBasketId = 78;
            Check(DestinationChangeStore.CurrentPlanBasketNumber(data) == 0,
                "Future basket 1 and historical label basket 78 must not be mistaken for a current assigned basket.");
            data.PreviewContext.CurrentJob = "";
            Check(DestinationChangeStore.StartedOrder(data) == null, "A pending queue head is not active work.");
            data.PreviewContext.CurrentJob = "999-1-1";
            Check(DestinationChangeStore.StartedOrder(data).Id == 0, "Active saw orders outside the queue remain independently tracked.");
            data.Future.Plan.Baskets = new List<BasketSnapshot> {
                new BasketSnapshot { Profiles = new List<ProfileSnapshot> { new ProfileSnapshot { So = "100-1-1", DrawnPieces = 1 } } },
                new BasketSnapshot { Profiles = new List<ProfileSnapshot> { new ProfileSnapshot { So = "200-1-1", DrawnPieces = 1 } } } };
            data.PreviewContext.Destinations["100-1"] = "HCA";
            data.PreviewContext.Destinations["200-1"] = "HCB";
            Check(DestinationChangeStore.PublishableBaskets(data).Length == 1, "Different destinations must stay out of the second PLC command bank.");
            data.PreviewContext.Destinations["200-1"] = "HCA";
            Check(DestinationChangeStore.PublishableBaskets(data).Length == 2, "Same-route future banks remain available.");
        }
        private static LiveProductionData PlanData(int press, QueueProductionRow active, QueueProductionRow next, int sourceBasket, int stacked)
        {
            var orders = new List<ProductionOrder> { new ProductionOrder { Id = active.Id, So = active.So, Die = active.Die,
                Press = press, Sequence = active.Sequence, Required = 200, Stacked = stacked, QueueSource = active.Copy() } };
            if (next != null) { orders.Add(new ProductionOrder { Id = next.Id, So = next.So, Die = next.Die,
                Press = press, Sequence = next.Sequence, Required = 200, QueueSource = next.Copy() }); }
            return new LiveProductionData {
                RefreshedAt = DateTime.Now, Orders = orders,
                RecordedBaskets = new PlanSnapshot { Baskets = new List<BasketSnapshot>() },
                Future = new FutureSchedule { Plan = new PlanSnapshot { Baskets = new List<BasketSnapshot> {
                    new BasketSnapshot { Number = -1, SourceBasketId = sourceBasket, IsPlanned = true, Profiles = new List<ProfileSnapshot>() } } } },
                PreviewContext = new ProductionPreviewContext { Press = press, CurrentJob = active.So,
                    Destinations = new Dictionary<string, string> { { DetackerRouting.ItemKey(active.So), "HCA" },
                        { next == null ? "100-1" : DetackerRouting.ItemKey(next.So), "HCB" } } }
            };
        }
        private static async Task Execute(string source, string sql)
        {
            using (var connection = new SqlConnection(source))
            {
                await connection.OpenAsync();
                using (var command = new SqlCommand(sql, connection)) { await command.ExecuteNonQueryAsync(); }
            }
        }
        private static async Task<int> Scalar(string source, string sql)
        {
            using (var connection = new SqlConnection(source))
            {
                await connection.OpenAsync();
                using (var command = new SqlCommand(sql, connection)) { return Convert.ToInt32(await command.ExecuteScalarAsync()); }
            }
        }
        internal static async Task VerifyDatabaseAsync(string source, OperatorSession user)
        {
            var builder = new SqlConnectionStringBuilder(source);
            Check(builder.DataSource == @"(localdb)\MSSQLLocalDB"
                && builder.InitialCatalog.StartsWith("ApexStackPlanSaveChecks_", StringComparison.Ordinal), "Destination checks require isolated LocalDB.");
            await Execute(source, @"CREATE TABLE dbo.WpfDestinationChangeState(
PressNumber int NOT NULL PRIMARY KEY,BasketId int NOT NULL,BasketNumber int NOT NULL,FillGeneration int NOT NULL,
ItemKey varchar(80) NOT NULL,Destination varchar(10) NOT NULL,Held bit NOT NULL,UpdatedAtUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME());");
            await VerifyPressAsync(source, user, 1);
            await VerifyPressAsync(source, user, 2);
        }
        private static async Task VerifyPressAsync(string source, OperatorSession user, int press)
        {
            var queue = new ProductionQueueStore(source, user);
            var store = new DestinationChangeStore(source, source, user);
            string firstSo = (8100 + press) + "-1-1", nextSo = (8200 + press) + "-1-1";
            int position = press == 1 ? 900 : 910;
            try
            {
                await Execute(source, $@"INSERT dbo.epicsProduction2(soNum,die,pressNum,productionOrder,status,totalQuantity,quantityInBaskets,length,linearDencity)
VALUES('{firstSo}',9101,{press},80,0,200,0,3658,0.1),('{nextSo}',9102,{press},81,0,200,0,3658,0.1);
IF NOT EXISTS(SELECT 1 FROM dbo.baskets WHERE pid=78) INSERT dbo.baskets VALUES(78,78,1,100);
UPDATE dbo.positions SET basketTableId=78,locked=1,targetNumber=0,targetIndex=0 WHERE posNumber={position};");
                var rows = await queue.LoadAsync(press, 0);
                var active = rows.Single(row => row.So == firstSo);
                var next = rows.Single(row => row.So == nextSo);
                var data = PlanData(press, active, next, 0, 0);
                Check(!(await store.EvaluateAsync(press, data, CancellationToken.None)).Blocked, "An unassigned current plan must not depend on crane position 78.");
                Check(await Scalar(source, "SELECT CASE WHEN COL_LENGTH('dbo.WpfDestinationChangeState','StartConfirmed') IS NOT NULL AND COL_LENGTH('dbo.WpfDestinationChangeState','PlanBased') IS NOT NULL THEN 1 ELSE 0 END") == 1,
                    "Existing destination state schema must upgrade for plan-based holds.");
                await Execute(source, $@"UPDATE dbo.WpfDestinationChangeState SET BasketId=78,BasketNumber=78,FillGeneration=100,
ItemKey='97494-7',Destination='HCB',Held=1,StartConfirmed=1,PlanBased=0 WHERE PressNumber={press};");
                // Keep 78 in recorded history and physical inventory; only the CURRENT plan matters.
                data.RecordedBaskets.Baskets.Add(new BasketSnapshot { Number = 78, Profiles = new List<ProfileSnapshot> {
                    new ProfileSnapshot { So = "97494-7-1", Die = 9100, Quantity = 10 } } });
                Check(!(await store.EvaluateAsync(press, data, CancellationToken.None)).Blocked
                    && await Scalar(source, $"SELECT COUNT(*) FROM dbo.WpfDestinationChangeState WHERE PressNumber={press} AND Held=0 AND BasketNumber=0 AND PlanBased=1") == 1,
                    "A confirmed legacy hold on 78 must clear when the current plan is unassigned, despite historical/physical basket 78.");
                for (int number = 84; number <= 86; number++)
                {
                    int stacked = (number - 83) * 40;
                    await Execute(source, $@"INSERT dbo.LayerSummary(pressnum,basket_id,Ln_basket,layer,sonum,dienumber,total_pcs)
VALUES({press},{number},0,{number},'{firstSo}',9101,40);
UPDATE dbo.epicsProduction2 SET quantityInBaskets={stacked} WHERE pressNum={press} AND soNum='{firstSo}';");
                    active = (await queue.LoadAsync(press, 0)).Single(row => row.So == firstSo);
                    var recorded = data.RecordedBaskets.Baskets.ToList();
                    recorded.Add(new BasketSnapshot { Number = number, Profiles = new List<ProfileSnapshot> {
                        new ProfileSnapshot { So = firstSo, Die = 9101, Quantity = 40, DrawnPieces = 40 } } });
                    data = PlanData(press, active, next, number, stacked);
                    data.RecordedBaskets.Baskets = recorded;
                    Check(!(await store.EvaluateAsync(press, data, CancellationToken.None)).Blocked
                        && await Scalar(source, $"SELECT COUNT(*) FROM dbo.WpfDestinationChangeState WHERE PressNumber={press} AND BasketNumber={number} AND Held=0") == 1,
                        "A multi-basket order must follow the current plan's assigned basket, independently of the crane's unchanged basket 78.");
                }
                data.PreviewContext.CurrentJob = nextSo;
                var hold = await store.EvaluateAsync(press, data, CancellationToken.None);
                Check(hold.Blocked && hold.RequiredBasketNumber == 86, "The next destination must be blocked while current plan basket 86 is continued.");
                store = new DestinationChangeStore(source, source, user);
                Check((await store.EvaluateAsync(press, data, CancellationToken.None)).RequiredBasketNumber == 86, "Restart must preserve a hold belonging to the current plan.");
                data.Future.Plan.Baskets[0].Number = -2;
                data.Future.Plan.Baskets[0].ReportedBasketId = 87;
                Check((await store.EvaluateAsync(press, data, CancellationToken.None)).Blocked, "Tab sequence and historical labels cannot release an assigned current basket.");
                var started = next.Copy(); started.Status = 1;
                bool denied = false;
                try { await queue.SaveAsync(next, started); } catch (InvalidDataException) { denied = true; }
                Check(denied, "A current-plan destination hold must reject starting the conflicting order.");
                int quantities = await Scalar(source, "SELECT ISNULL(SUM(quantityInBaskets),0) FROM dbo.epicsProduction2");
                int receipts = await Scalar(source, "SELECT COUNT(*) FROM dbo.WpfBasketReadyReceipts");
                // A preview or stale snapshot must not clear the current basket's hold.
                data.Future.Plan.Baskets[0].SourceBasketId = 0;
                var future = data.Future;
                data.Future = null;
                denied = false;
                try { await store.EvaluateAsync(press, data, CancellationToken.None); } catch (InvalidDataException) { denied = true; }
                Check(denied, "Unavailable plans must not be treated as unassigned replacement baskets.");
                data.Future = future;
                data.HasPreviewEdits = true;
                denied = false;
                try { await store.EvaluateAsync(press, data, CancellationToken.None); } catch (InvalidDataException) { denied = true; }
                Check(denied, "Preview plans cannot clear persisted holds.");
                data.HasPreviewEdits = false; data.RefreshedAt = DateTime.Now.AddMinutes(-1);
                denied = false;
                try { await store.EvaluateAsync(press, data, CancellationToken.None); } catch (InvalidDataException) { denied = true; }
                Check(denied && await Scalar(source, $"SELECT COUNT(*) FROM dbo.WpfDestinationChangeState WHERE PressNumber={press} AND Held=1") == 1,
                    "Stale plans cannot clear persisted holds.");
                data.RefreshedAt = DateTime.Now;
                data.PreviewContext.Destinations[DetackerRouting.ItemKey(nextSo)] = "Unknown";
                var unknown = await store.EvaluateAsync(press, data, CancellationToken.None);
                Check(unknown.Blocked && unknown.RequiredBasketNumber == 0 && unknown.PromptKey.Length == 0,
                    "An absent old basket with unknown new routing must report missing destination data, not an old basket conflict.");
                data.PreviewContext.Destinations[DetackerRouting.ItemKey(nextSo)] = "HCB";
                Check(!(await store.EvaluateAsync(press, data, CancellationToken.None)).Blocked, "A fresh unassigned plan releases the old assigned-basket hold.");
                await queue.SaveAsync(next, started);
                Check(await Scalar(source, $"SELECT status FROM dbo.epicsProduction2 WHERE pressNum={press} AND soNum='{nextSo}'") == 1,
                    "A cleared unassigned plan must not retain a hidden old-destination restriction on starting the next order.");
                await Execute(source, $"UPDATE dbo.epicsProduction2 SET status=0 WHERE pressNum={press} AND soNum='{nextSo}'");
                // Assigned replacement is also recognized from the plan, without crane movement or Ready.
                data.Future.Plan.Baskets[0].SourceBasketId = 87;
                data.RecordedBaskets.Baskets.Add(new BasketSnapshot { Number = 87, Profiles = new List<ProfileSnapshot> {
                    new ProfileSnapshot { So = nextSo, Die = 9102, Quantity = 1 } } });
                Check(!(await store.EvaluateAsync(press, data, CancellationToken.None)).Blocked,
                    "A new recorded assignment in the current plan must establish the new destination baseline.");
                await Execute(source, $"UPDATE dbo.epicsProduction2 SET status=1 WHERE pressNum={press} AND soNum='{nextSo}'");
                data.Orders[1].QueueSource.Status = 1;
                Check(!(await store.EvaluateAsync(press, data, CancellationToken.None)).Blocked,
                    "A captured active On-press order must remain valid for plan-based destination checks.");
                Check(await Scalar(source, $"SELECT basketTableId FROM dbo.positions WHERE posNumber={position}") == 78
                    && await Scalar(source, "SELECT ISNULL(SUM(quantityInBaskets),0) FROM dbo.epicsProduction2") == quantities
                    && await Scalar(source, "SELECT COUNT(*) FROM dbo.WpfBasketReadyReceipts") == receipts,
                    "Plan reconciliation must not change crane inventory, production quantities, or Ready receipts.");
            }
            finally
            {
                await Execute(source, $@"DELETE dbo.WpfDestinationChangeState WHERE PressNumber={press};
UPDATE dbo.positions SET basketTableId={(press == 1 ? 7 : 8)} WHERE posNumber={position};
DELETE dbo.LayerSummary WHERE pressnum={press} AND sonum='{firstSo}';
DELETE dbo.epicsProduction2 WHERE pressNum={press} AND soNum IN ('{firstSo}','{nextSo}');
DELETE dbo.baskets WHERE pid=78;");
            }
        }
    }
}
