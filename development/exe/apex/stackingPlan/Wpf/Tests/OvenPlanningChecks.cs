using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;

namespace ApexStackPlan.Wpf
{
    internal static class OvenPlanningChecks
    {
        private static void Check(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidDataException(message);
            }
        }
        private static OvenPlannedBasket Projected(int length)
        {
            return new OvenPlannedBasket { Profiles = new List<OvenProfileGroup> { new OvenProfileGroup { Length = length } } };
        }
        // Independent decision table from ovL.cpp/ovS.cpp: predicates then
        // ordered trials. Indexes below are physical stack numbers minus one.
        private static int LegacyTarget(int[] n, bool longProfile)
        {
            var candidates = new List<int>();
            if (n[5] == 0)
            {
                candidates.AddRange(new[] { 4, 3 });
            }

            if (n[4] == 0)
            {
                candidates.AddRange(new[] { 2, 1 });
            }

            if (n[2] == 0 && n[3] == 0 && n[0] < 3 && n[1] < 3)
            {
                candidates.Add(6);
            }

            if (n[0] == 0 && n[1] == 0)
            {
                candidates.Add(5);
            }

            return candidates.FirstOrDefault(stack => n[stack - 1] < 4 && (!longProfile || stack >= 5));
        }
        private static BasketSnapshot Basket(int id = 1)
        {
            return new BasketSnapshot
            {
                Number = id,
                IsPlanned = true,
                PlanSequence = id,
                Profiles = new List<ProfileSnapshot> {
                new ProfileSnapshot { ProductionId = 1, So = "100-1-1", Die = 1001, DrawnPieces = 3, Quantity = 3, IsProfileOutline = true, Color = "#006400", Outline = Geometry.Parse("M-500,120 L-450,120 L-450,170 L-500,170 Z M-490,130 L-490,160 L-460,160 L-460,130 Z") }
            }
            };
        }
        private static List<ProductionOrder> Orders(int length)
        {
            return new List<ProductionOrder> { new ProductionOrder { Id = 1, Press = 1, So = "100-1-1", Die = 1001, LengthMm = length, DrawingColor = "#4C86C6",
            QueueSource = new QueueProductionRow { Id = 1, So = "100-1-1", Die = 1001, Press = 1, Status = 0, Sequence = 10 } } };
        }
        private static OvenInventory Empty()
        {
            return new OvenInventory { Known = true, Positions = new[] { 100, 110, 120, 130, 140, 150 }, CapturedUtc = DateTime.UtcNow };
        }
        internal static async Task VerifyAsync(string imagePath)
        {
            for (int combination = 0; combination < 15625; combination++)
            {
                int rest = combination;
                var counts = new int[6];
                for (int i = 0; i < 6; i++)
                {
                    counts[i] = rest % 5;
                    rest /= 5;
                }
                foreach (bool longProfile in new[] { false, true })
                {
                    var batch = new OvenBatch();
                    for (int i = 0; i < 6; i++)
                    {
                        for (int j = 0; j < counts[i]; j++)
                        {
                            batch.Stacks[i].Occupied.Add(new OvenOccupiedBasket());
                        }
                    }

                    int expected = LegacyTarget(counts, longProfile);
                    bool added = batch.Add(Projected(longProfile ? 7366 : 7365));
                    int actual = batch.Stacks.Where(stack => stack.Planned.Count > 0).Select(stack => stack.Number).FirstOrDefault();
                    Check(added == (expected > 0) && actual == expected, "Oven placement differs from the legacy decision table.");
                }
            }
            var source = new PlanSnapshot { Baskets = Enumerable.Range(1, 17).Select(Basket).ToList() };
            var doubleOrders = Orders(7365);
            doubleOrders[0].DoubleLength = true;
            var plan = OvenPlanningEngine.Build(source, doubleOrders, null, Empty());
            Check(plan.PlannedCount == 17 && plan.Batches.Count == 2 && plan.Batches[0].Stacks.Take(4).All(stack => stack.Count == 4)
                && plan.Batches[1].Stacks[3].Planned.Count == 1, "Short baskets did not fill 4,3,2,1 before advancing to a future batch.");
            source.Baskets = Enumerable.Range(1, 9).Select(Basket).ToList();
            plan = OvenPlanningEngine.Build(source, Orders(7366), null, Empty());
            Check(plan.Batches.Count == 2 && plan.Batches[0].Stacks[5].Count == 4 && plan.Batches[0].Stacks[4].Count == 4 && plan.Batches[0].Stacks.Take(4).All(stack => stack.Count == 0), "Long baskets were not restricted to four per center stack.");
            var occupied = Empty();
            occupied.Baskets.Add(new OvenOccupiedBasket { BasketId = 7, Number = 115, Stack = 4 });
            source.Baskets = new List<BasketSnapshot> { Basket() };
            var original = source.Baskets[0].Profiles[0];
            original.Outline = original.Outline.CloneCurrentValue();
            var bounds = original.Outline.Bounds;
            plan = OvenPlanningEngine.Build(source, Orders(7365), null, occupied);
            Check(plan.Batches[0].Stacks[3].Count == 2 && plan.Batches[0].Stacks[3].Occupied[0].Number == 115, "Existing entrance occupancy was lost or replaced.");
            var group = plan.Batches[0].Stacks[3].Planned[0].Profiles[0];
            Check(group.Color == "#4C86C6" && group.Quantity == 3 && group.Outline.IsFrozen && !original.Outline.IsFrozen && original.Outline.Bounds == bounds && original.Color == "#006400", "Oven drawing mutated basket geometry/colors or ignored original order colors.");
            original.ProductionId = 0;
            source.Baskets[0].SourceBasketId = 115;
            plan = OvenPlanningEngine.Build(source, new List<ProductionOrder>(), new[] { new RecordedLayer { So = original.So, Die = original.Die, Basket = 115, LengthMm = 8000 } }, Empty());
            Check(plan.Batches[0].Stacks[5].Count == 1 && plan.Batches[0].Stacks[5].Planned[0].Profiles[0].QueueRow == null, "Historical current-basket length fallback or read-only identity failed.");
            source.Baskets = new List<BasketSnapshot> { Basket(1), Basket(2) };
            plan = OvenPlanningEngine.Build(source, new List<ProductionOrder>(), null, Empty());
            Check(plan.PlannedCount == 0 && plan.Unassigned.Count == 2, "Unknown length or a later blocked basket was silently dropped/assigned.");
            var unavailable = Empty();
            unavailable.Known = false;
            unavailable.Notice = "Unavailable entrance";
            plan = OvenPlanningEngine.Build(source, Orders(6000), null, unavailable);
            Check(plan.Batches[0].Blocked && plan.Batches[0].Stacks.All(stack => stack.Planned.Count == 0) && plan.Batches[1].Stacks[3].Count == 2 && plan.Notice != null, "Unknown occupancy was treated as a known empty entrance.");
            var conflict = Empty();
            for (int i = 0; i < 5; i++)
            {
                conflict.Baskets.Add(new OvenOccupiedBasket { Stack = 4, BasketId = i + 1 });
            }

            plan = OvenPlanningEngine.Build(source, Orders(6000), null, conflict);
            Check(plan.Batches[0].Blocked && plan.Batches[0].Stacks[3].Count == 5 && plan.Batches[1].Stacks[3].Planned.Count == 2, "An overfull entrance accepted more baskets or hid its occupancy.");
            var data = new OvenPlanningData
            {
                Production = new LiveProductionData { RefreshedAt = DateTime.Now, Future = new FutureSchedule() },
                Inventory = occupied,
                Plan = OvenPlanningEngine.Build(new PlanSnapshot { Baskets = Enumerable.Range(1, 9).Select(Basket).ToList() }, Orders(7366), null, occupied)
            };
            var window = new OvenPlanningWindow(1, token => Task.FromResult(data), () => false, (a, b) => Task.CompletedTask);
            await window.RefreshAsync();
            App.RenderContent((System.Windows.FrameworkElement)window.Content, 1320, 820, imagePath + ".ovens.png");
            window.Invalidate("Fixture source change.");
            await window.RefreshAsync();
            Check(!window.Drawing.CanReorder, "Invalidated oven planning retained queue write access.");
            window.Close();
        }
        internal static async Task VerifyInventoryAsync(string source, OperatorSession user)
        {
            var builder = new SqlConnectionStringBuilder(source);
            if (builder.DataSource != @"(localdb)\MSSQLLocalDB" || !builder.InitialCatalog.StartsWith("ApexStackPlanSaveChecks_", StringComparison.Ordinal))
            {
                throw new InvalidDataException("Oven database checks require the isolated fixture.");
            }

            using (var connection = new SqlConnection(source))
            {
                await connection.OpenAsync();
                using (var command = new SqlCommand("INSERT dbo.positions(pid,posNumber,posIndex,basketTableId,description,locked,targetNumber,targetIndex) VALUES(1001,100,1,7,'front left',1,0,0),(1002,110,1,0,'front right',1,0,0),(1003,120,1,0,'rear left',1,0,0),(1004,130,1,8,'rear right',1,0,0),(1005,140,1,0,'front center',1,0,0),(1006,150,1,0,'rear center',1,0,0)", connection))
                {
                    await command.ExecuteNonQueryAsync();
                }
            }
            var repository = new OvenInventoryRepository(source);
            int[] positions = { 100, 110, 120, 130, 140, 150 };
            var loaded = await repository.LoadAsync(positions, CancellationToken.None);
            Check(loaded.Known && loaded.Baskets.Count == 2 && loaded.Baskets[0].BasketId == 7 && loaded.Baskets[0].Number == 115 && loaded.Baskets[1].Stack == 4, "Entrance inventory lost physical ID/number/stack mapping.");
            var missing = await repository.LoadAsync(new[] { 100, 110, 120, 130, 140, 99999 }, CancellationToken.None);
            Check(!missing.Known && missing.Notice != null, "Missing crane positions were treated as empty slots.");
            var queue = new ProductionQueueStore(source, user);
            var rows = await queue.LoadAsync(1, 0);
            var from = rows.Last();
            var before = rows.First();
            int amount = from.InBaskets;
            await queue.MoveBeforeAsync(from.Copy(), before.Copy(), false);
            var reordered = await queue.LoadAsync(1, 0);
            Check(reordered[0].Id == from.Id && reordered[0].InBaskets == amount, "Oven drag/drop queue operation reset quantities or failed to insert before its target.");
            bool conflict = false;
            try
            {
                await queue.MoveBeforeAsync(from.Copy(), before.Copy(), false);
            }
            catch (EditConflictException) { conflict = true; }
            Check(conflict, "An old oven view overwrote a concurrently changed sequence.");
        }
    }
}
