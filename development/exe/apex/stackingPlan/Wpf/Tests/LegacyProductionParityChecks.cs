using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    internal static class LegacyProductionParityChecks
    {
        private static void Check(bool condition, string message)
        {
            if (!condition)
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
        internal static void Verify()
        {
            Check(LegacyProductionRules.IsDouble(0, 3352) && !LegacyProductionRules.IsDouble(0, 3353)
                && !LegacyProductionRules.IsDouble(0, 6706) && LegacyProductionRules.IsDouble(2, 6706)
                && !LegacyProductionRules.IsDouble(1, 3000) && !LegacyProductionRules.IsDouble(99, 6706),
                "Qt Double defaults must use the length only when no explicit Single/Double value is saved.");
            Check(LegacyProductionRules.BilletQuantity(10, 6000, 1000, 1000, 1000, 12000, 2, 3000, 0.5) == 2172, "Legacy billet quantity requires two truncations.");
            Check(LegacyProductionRules.BilletQuantity(0, 6000, 0, 0, 0, 12000, 2, 3000, 0.5) == null
                && LegacyProductionRules.BilletQuantity(10, 6000, 0, 0, 0, 0, 2, 3000, 0.5) == 0, "Missing billet inputs and zero run-out fallback");
            new ProfilePreviewSettings { Multiplicity = 1001 }.Validate();
            new ProfilePreviewSettings { Multiplicity = int.MaxValue }.Validate();
            bool overflow = false;
            try
            {
                LegacyProductionRules.Multiplier(int.MaxValue, true);
            }
            catch (InvalidDataException) { overflow = true; }
            Check(overflow, "Large multiplicities must report overflow instead of corrupting quantities.");
            var order = new ProductionOrder { Id = 1, Die = 1, So = "100-1-1", Press = 1, LengthMm = 6000, QueueSource = new QueueProductionRow { Id = 1, Die = 1, So = "100-1-1", Press = 1, Length = 6000, DoubleLengthCode = 0 } };
            var profile = new ProfilePreviewSettings { Spacing = 7, InComb = true, AutomaticSpacers = true };
            var draft = new ProductionDetailsDraft(order, profile);
            QueueProductionRow desired;
            Check(!draft.DoubleLength && draft.ReadProduction(out desired) && desired.DoubleLengthCode == 0, "Opening an unset Double row must show the legacy state without silently rewriting it.");
            foreach (var sample in new[] { Tuple.Create(0, 6706, false), Tuple.Create(0, 3000, true), Tuple.Create(2, 6706, true), Tuple.Create(1, 3000, false) })
            {
                var row = order.QueueSource.Copy();
                row.DoubleLengthCode = sample.Item1; row.Length = sample.Item2;
                var displayed = order.Copy(); displayed.QueueSource = row; displayed.LengthMm = row.Length;
                var initial = new ProductionDetailsDraft(displayed, profile);
                Check(initial.DoubleLength == sample.Item3 && !initial.IsDirty && initial.ReadProduction(out desired)
                    && desired.DoubleLengthCode == row.DoubleLengthCode,
                    "Initial Double state must follow Qt without converting a default into a saved override.");
            }
            var context = new ProductionPreviewContext { Orders = new List<ProductionOrder> { order }, Metadata = new Dictionary<int, ProfilePreviewSettings> { { 1, profile } }, MissingProfileDies = new HashSet<int> { 1 } };
            var edit = new PreviewEdits().With(order, profile, new OrderPreviewSettings(), context);
            Check(edit.OriginalProfiles[1] == null && DatabaseEditBatch.Create(edit, 1).Profiles[0].Desired["interProfileSpace"].Equals(7), "Imported defaults for an absent die must retain a missing-row concurrency baseline.");
            draft.SelectedTemper = null;
            Check(!draft.IsDirty, "An unselected temper lookup must not silently clear the stored temper.");
            draft.AngleText = "12.126";
            ProfilePreviewSettings roundedProfile;
            OrderPreviewSettings flags;
            Check(draft.ReadProfile(out roundedProfile, out flags) && roundedProfile.Angle == 12.13, "Edited angle must use the legacy two-decimal control precision.");
            var untouched = new ProductionDetailsDraft(order, new ProfilePreviewSettings { Angle = 12.126 });
            untouched.SpacingText = "8";
            Check(untouched.ReadProfile(out roundedProfile, out flags) && roundedProfile.Angle == 12.126, "An unrelated edit must not round and rewrite an untouched stored angle.");
        }
        internal static async Task VerifyDatabaseAsync(string source, OperatorSession user)
        {
            var builder = new SqlConnectionStringBuilder(source);
            if (builder.DataSource != @"(localdb)\MSSQLLocalDB" || !builder.InitialCatalog.StartsWith("ApexStackPlanSaveChecks_", StringComparison.Ordinal))
            {
                throw new InvalidDataException("Parity checks require isolated LocalDB.");
            }

            await Execute(source, @"CREATE TABLE dbo.ParityErpQuantities(SONum int,SOItemNum int,deptNum varchar(10),RunPc int);
INSERT dbo.ParityErpQuantities VALUES(700,1,'ORDER',150),(700,2,'ORDER',900),(800,1,'ORDER',700);
DELETE dbo.epicsProduction2; DELETE dbo.LayerSummary; DELETE dbo.profileCode;
INSERT dbo.epicsProduction2(soNum,die,pressNum,productionOrder,status,totalQuantity,quantityInBaskets,length,linearDencity,doubleLength,profileSpacing,inComb)
VALUES('700-1-1',7001,1,1,0,1,0,6502,0.2594,0,7,1),('700-2-1',7002,1,2,0,1,0,3000,0.5,1,3,0),
('800-1-1',8001,2,1,0,1,17,6000,0.5,1,0,0),('virtual',7003,1,3,0,42,8,6000,0.5,1,4,0),('finished',7004,1,4,2,43,9,6000,0.5,1,0,0);
UPDATE dbo.epicsProduction2 SET billetsNo=10,billetLength=6000,billetButtLength=1000,scrapFrontLength=1000,scrapRearLength=1000,runOutLength=12000,dieMultiplicity=2 WHERE die=7002;
INSERT dbo.LayerSummary(pressnum,basket_id,Ln_basket,layer,sonum,dienumber,total_pcs) VALUES(1,115,0,1,'700-1-1',7001,25),(1,116,0,1,'700-1-1',7001,7);
UPDATE dbo.users SET needsUpdate=0;");
            var processor = new BackgroundProductionProcessor(source, user, true, "dbo.ParityErpQuantities");
            var result = await processor.ProcessAsync(1, CancellationToken.None);
            Check(result.Synchronized > 0 && result.RefreshRequired, "Synchronized counters must trigger refresh notifications.");
            Check(await Scalar(source, "SELECT COUNT(*) FROM dbo.epicsProduction2 WHERE die=7001 AND totalQuantity=150 AND quantityInBaskets=32") == 1, "ERP/recorded counter synchronization");
            Check(await Scalar(source, "SELECT totalQuantity FROM dbo.epicsProduction2 WHERE die=7002") == 2172, "Billet quantity must override ERP quantity exactly like pp.cpp.");
            Check(await Scalar(source, "SELECT totalQuantity FROM dbo.epicsProduction2 WHERE die=8001") == 1
                && await Scalar(source, "SELECT quantityInBaskets FROM dbo.epicsProduction2 WHERE die=8001") == 17
                && await Scalar(source, "SELECT totalQuantity FROM dbo.epicsProduction2 WHERE die=7004") == 43, "Synchronization must not write another press or finished orders.");
            Check(await Scalar(source, "SELECT totalQuantity FROM dbo.epicsProduction2 WHERE die=7003") == 42, "Missing ERP rows must not null out virtual totals.");
            Check(await Scalar(source, "SELECT COUNT(*) FROM dbo.profileCode WHERE die=7001 AND interProfileSpace=7 AND inComb=1 AND multiplicity=1") == 1, "New die imported defaults were lost.");
            await Execute(source, "UPDATE dbo.profileCode SET interProfileSpace=9,inComb=0 WHERE die=7001");
            result = await processor.ProcessAsync(1, CancellationToken.None);
            Check(result.Synchronized == 0 && await Scalar(source, "SELECT interProfileSpace FROM dbo.profileCode WHERE die=7001") == 9, "Repeated sync must preserve operator defaults and avoid empty changes.");
            int projected = await Scalar(source, "SELECT " + LegacyProductionProjection.QuantitySql + " FROM dbo.epicsProduction2 ep OUTER APPLY(SELECT TOP(1) RunPc FROM dbo.ParityErpQuantities WHERE SONum=700 AND SOItemNum=2) src WHERE die=7002");
            Check(projected == 2172, "Read-only projection and persisted billet calculation differ.");
            // SQL REAL inputs must be promoted to double before arithmetic, as in
            // pp.cpp; truncating intermediate run counts is intentional.
            await Execute(source, "UPDATE dbo.epicsProduction2 SET billetsNo=10,billetLength=6000,billetButtLength=1000,scrapFrontLength=1000,scrapRearLength=1000,runOutLength=12000,dieMultiplicity=2,linearDencity=0.2594 WHERE die=7002");
            projected = await Scalar(source, "SELECT " + LegacyProductionProjection.QuantitySql + " FROM dbo.epicsProduction2 ep OUTER APPLY(SELECT TOP(1) RunPc FROM dbo.ParityErpQuantities WHERE SONum=700 AND SOItemNum=2) src WHERE die=7002");
            Check(projected == LegacyProductionRules.BilletQuantity(10, 6000, 1000, 1000, 1000, 12000, 2, 3000, (double)(float)0.2594), "SQL and legacy double-precision billet arithmetic differ.");
            var queue = new ProductionQueueStore(source, user);
            var row = (await queue.LoadAsync(1, 0)).First();
            var desired = row.Copy();
            desired.Temper = "TYPO";
            bool rejected = false;
            try
            {
                await queue.SaveAsync(row, desired);
            }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected, "Unknown temper was persisted.");
            var choices = await queue.LoadTempersAsync();
            Check(choices.Contains("T6") && !choices.Contains("TYPO"), "Configured temper list");
            await Execute(source, "UPDATE dbo.ParityErpQuantities SET RunPc=151 WHERE SONum=700 AND SOItemNum=1; DELETE dbo.profileCode WHERE die=7001;");
            await Execute(source, "CREATE TRIGGER dbo.RejectParityDefault ON dbo.profileCode AFTER INSERT AS BEGIN IF EXISTS(SELECT 1 FROM inserted WHERE die=7001) THROW 51000,'fixture rejection',1; END");
            rejected = false;
            try
            {
                await processor.ProcessAsync(1, CancellationToken.None);
            }
            catch (SqlException) { rejected = true; }
            finally { await Execute(source, "DROP TRIGGER dbo.RejectParityDefault"); }
            Check(rejected && await Scalar(source, "SELECT totalQuantity FROM dbo.epicsProduction2 WHERE die=7001") == 150, "Failure creating defaults must roll back preceding counter updates.");
            using (var cancellation = new CancellationTokenSource())
            {
                cancellation.Cancel();
                bool stopped = false;
                try
                {
                    await processor.ProcessAsync(1, cancellation.Token);
                }
                catch (OperationCanceledException) { stopped = true; }
                Check(stopped, "Cancelled synchronization continued.");
            }
            await VerifyCurrentJobReadAsync(source);
        }
        private static async Task<List<string>> ReadQueueAsync(string source, string currentJob, int limit = 20)
        {
            var jobs = new List<string>();
            using (var connection = new SqlConnection(source))
            {
                await connection.OpenAsync();
                using (var command = new SqlCommand(LiveProductionRepository.QueueSql.Replace("Epics.foy.SOItemDept", "dbo.ParityErpQuantities"), connection))
                {
                    command.Parameters.AddWithValue("@press", 1);
                    command.Parameters.AddWithValue("@currentJob", currentJob);
                    command.Parameters.AddWithValue("@queueLimit", limit);
                    using (var reader = await command.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync()) { jobs.Add(reader.GetString(2)); }
                    }
                }
            }
            return jobs;
        }

        private static async Task VerifyCurrentJobReadAsync(string source)
        {
            await Execute(source, @"CREATE TABLE dbo.ParitySawJobs(ID int,SONUM int,SOITEMNUM int,LOT int,START_DT datetime,STOP_DT datetime);
CREATE TABLE dbo.ParityLayers(ID int,SAW_JOB_ID int,BASKET_ID int);
INSERT dbo.ParitySawJobs VALUES(100,97597,1,1,'20261209','20261209'),(200,97597,1,1,'20261210',NULL);
INSERT dbo.ParityLayers VALUES(1,100,94);");
            var active = await ReadActiveSawJobAsync(source);
            Check(active.SequenceEqual(new[] { 200, 0 }), "A restarted order must not inherit the earlier saw-job instance's basket.");
            await Execute(source, "INSERT dbo.ParityLayers VALUES(2,200,95),(3,200,96),(4,100,94)");
            active = await ReadActiveSawJobAsync(source);
            Check(active.SequenceEqual(new[] { 200, 96 }), "Only the latest LAYER basket for the active saw-job ID may be current.");
            await Execute(source, "UPDATE dbo.ParitySawJobs SET STOP_DT='20261210' WHERE ID=200");
            Check((await ReadActiveSawJobAsync(source)).Length == 0, "Stopped saw jobs must not establish a current basket.");
            await Execute(source, "DROP TABLE dbo.ParityLayers; DROP TABLE dbo.ParitySawJobs;");
            await Execute(source, @"DELETE dbo.epicsProduction2; DELETE dbo.LayerSummary; DELETE dbo.ParityErpQuantities;
INSERT dbo.epicsProduction2(soNum,die,pressNum,productionOrder,status,totalQuantity,length,linearDencity)
VALUES('97585-1-1',6508,1,8,0,165,3658,0.1),('97589-1-1',4865,1,9,0,192,3658,0.1),
('finished',1,1,10,0,1,3658,0.1),('other-press',2,2,10,0,10,3658,0.1),
('97585-1-1',6508,1,8,0,165,3658,0.1),('',3,1,11,0,0,3658,0.1);
INSERT dbo.LayerSummary(pressnum,basket_id,Ln_basket,layer,sonum,dienumber,total_pcs)
VALUES(1,86,0,1160,'97585-1-1',6508,46),(1,86,1,1161,'97585-1-1',6508,38),
(1,86,2,1162,'97585-1-1',6508,46),(1,86,3,1163,'97585-1-1',6508,38),
(1,86,4,1164,'97585-1-1',6508,12),(1,90,0,1165,'finished',1,1);");
            var jobs = await ReadQueueAsync(source, "97585-1-1");
            Check(jobs.SequenceEqual(new[] { "97585-1-1", "97589-1-1" }),
                "An overproduced current job must appear once before future work; finished jobs and other presses must stay excluded.");
            Check((await ReadQueueAsync(source, "97585-1-1", 1)).Single() == "97585-1-1", "Queue limits must retain the active job.");
            await Execute(source, "UPDATE dbo.epicsProduction2 SET status=1 WHERE soNum='97585-1-1'");
            Check((await ReadQueueAsync(source, "97585-1-1")).First() == "97585-1-1", "The active saw job must survive a different stored status.");
            await Execute(source, "UPDATE dbo.epicsProduction2 SET totalQuantity=180 WHERE soNum='97585-1-1'");
            Check((await ReadQueueAsync(source, "97585-1-1")).First() == "97585-1-1", "An exactly completed current job must remain visible.");
            Check((await ReadQueueAsync(source, "")).SequenceEqual(new[] { "97589-1-1" }), "Missing saw data must not retain completed or blank jobs.");
            Check((await ReadQueueAsync(source, "97589-1-1")).SequenceEqual(new[] { "97589-1-1" }), "Changing current job must release the old completed job.");
            await Execute(source, "UPDATE dbo.LayerSummary SET sawjob=100 WHERE basket_id=86");
            // The active basket must load even outside the configured recent-basket limit.
            using (var connection = new SqlConnection(source))
            {
                await connection.OpenAsync();
                using (var command = new SqlCommand(LiveProductionRepository.RecordedSql, connection))
                {
                    command.Parameters.AddWithValue("@press", 1);
                    command.Parameters.AddWithValue("@currentJob", "97585-1-1");
                    command.Parameters.AddWithValue("@currentSawJobId", 100);
                    command.Parameters.AddWithValue("@currentBasketId", 86);
                    command.Parameters.AddWithValue("@basketLimit", 1);
                    using (var reader = await command.ExecuteReaderAsync())
                    {
                        int activePieces = 0, activeLayers = 0;
                        while (await reader.ReadAsync())
                        {
                            if (reader.GetInt32(0) == 86) { activePieces += reader.GetInt32(4); activeLayers++; }
                        }
                        Check(activePieces == 180 && activeLayers == 5, "The active recorded basket must retain all five layers and 180 pieces beyond the recent-basket limit.");
                        await reader.NextResultAsync();
                        int labels = 0;
                        while (await reader.ReadAsync())
                        {
                            if (reader.GetString(2) == "97585-1-1") { labels += reader.GetInt32(4); }
                        }
                        Check(labels == 180, "Recorded labels must include the active job even with a different stored status.");
                    }
                }
            }
            await VerifySharedBasketReadAsync(source);
        }

        private static async Task VerifySharedBasketReadAsync(string source)
        {
            var builder = new SqlConnectionStringBuilder(source);
            if (builder.DataSource != @"(localdb)\MSSQLLocalDB" || !builder.InitialCatalog.StartsWith("ApexStackPlanSaveChecks_", StringComparison.Ordinal))
            {
                throw new InvalidDataException("Shared basket checks require isolated LocalDB.");
            }
            await Execute(source, @"DELETE dbo.LayerSummary; DELETE dbo.epicsProduction2;
INSERT dbo.epicsProduction2(soNum,die,pressNum,productionOrder,status,totalQuantity,length,linearDencity)
VALUES('97622-1-2',5663,1,12,1,62,3620,0.5),('97636-1-2',6647,1,13,0,56,3620,0.5);
INSERT dbo.LayerSummary(pressnum,basket_id,Ln_basket,layer,sonum,dienumber,total_pcs,sawjob)
VALUES(1,89,0,1037,'old-load',5520,51,36459),(1,89,1,1038,'old-load',5520,54,36459),
(1,88,0,1100,'separator',1,1,36560),
(1,89,0,1046,'97622-1-2',5663,18,36561),(1,89,0,1046,'97622-1-2',5663,16,36561),
(1,89,1,1047,'97622-1-2',5663,14,36561),(1,89,2,1048,'97622-1-2',5663,12,36561),
(1,89,0,1049,'97636-1-2',6647,14,36562),(1,89,1,1050,'97636-1-2',6647,14,36562),
(1,89,2,1051,'97636-1-2',6647,0,36562),(2,89,0,2000,'other-press',1,99,36563),
(1,90,0,1165,'later-basket',1,1,36564);");
            var rows = new List<RecordedLayer>();
            using (var connection = new SqlConnection(source))
            {
                await connection.OpenAsync();
                using (var command = new SqlCommand(LiveProductionRepository.RecordedSql, connection))
                {
                    command.Parameters.AddWithValue("@press", 1);
                    command.Parameters.AddWithValue("@currentJob", "97636-1-2");
                    command.Parameters.AddWithValue("@currentBasketId", 89);
                    command.Parameters.AddWithValue("@basketLimit", 1);
                    using (var reader = await command.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync())
                        {
                            if (reader.GetInt32(0) != 89) { continue; }
                            rows.Add(new RecordedLayer { Basket = reader.GetInt32(0), Layer = reader.GetInt32(1),
                                So = reader.GetString(2), Die = reader.GetInt32(3), Quantity = reader.GetInt32(4),
                                LengthMm = reader.GetInt32(6), LinearDensity = Convert.ToDouble(reader.GetValue(7)),
                                SawJobId = reader.GetInt32(8) });
                        }
                    }
                }
            }
            Check(rows.Select(row => row.Layer).SequenceEqual(new[] { 1, 2, 3, 4, 5 })
                && rows.Select(row => row.Quantity).SequenceEqual(new[] { 16, 14, 12, 14, 14 }),
                "A shared basket must retain both jobs in physical layer order, use the latest revision and exclude old loads, empty layers and other presses.");
            var drawing = LayoutChecks.Profile(new[] { new System.Windows.Point(0, 0), new System.Windows.Point(20, 0),
                new System.Windows.Point(20, 10), new System.Windows.Point(0, 10) });
            var rules = new LayoutRules { LayerWidth = 1000 };
            var drawings = new Dictionary<int, ProfileDrawing> { { 5663, drawing }, { 6647, drawing } };
            var plan = NestedRecordedLayout.Build(rows, DateTime.Now, drawings, rules, fillToCapacity: false);
            var basket = plan.Baskets.Single();
            Check(basket.LayoutLayers.Count == 5 && basket.Profiles.Sum(profile => profile.DrawnPieces) == 70
                && basket.Profiles.Take(3).All(profile => profile.So == "97622-1-2")
                && basket.LayoutLayers.Zip(basket.LayoutLayers.Skip(1), (lower, upper) => lower.BaseHeight < upper.BaseHeight).All(value => value),
                "Both jobs must draw on separate, vertically ordered layers.");
            basket.IsPlanned = true;
            basket.PlanSequence = 1;
            basket.Profiles.Add(new ProfileSnapshot { So = "97636-1-2", Die = 6647, Layer = 6, Quantity = 14 });
            BasketDisplayLabels.Attach(plan, rows);
            Check(basket.ReportedLayers[4].Single().Quantity == 14 && basket.ReportedLayers[5].Single().Quantity == 14
                && !basket.ReportedLayers.ContainsKey(6),
                "Current-job comparisons must follow its physical layers without leaking onto future additions.");
        }

        private static async Task<int[]> ReadActiveSawJobAsync(string source)
        {
            string sql = LiveProductionRepository.ActiveSawJobSql(1)
                .Replace("[SAE01PRESS01].[apex].[dbo].[SAW_JOB]", "dbo.ParitySawJobs")
                .Replace("[SAE01PRESS01].[apex].[dbo].[LAYER]", "dbo.ParityLayers");
            using (var connection = new SqlConnection(source))
            {
                await connection.OpenAsync();
                using (var command = new SqlCommand(sql, connection))
                using (var reader = await command.ExecuteReaderAsync())
                {
                    return await reader.ReadAsync() ? new[] { reader.GetInt32(1), reader.GetInt32(2) } : new int[0];
                }
            }
        }
    }
}
