using System;
using System.Data.SqlClient;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    internal static class BackgroundProductionChecks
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
        private static Task<string> State(string source, int press)
        {
            return Scalar(source, "SELECT CAST((SELECT tid,status,productionOrder,quantityInBaskets,doubleLength,onNextLayer,onNextBasket,soNum,totalQuantity FROM dbo.epicsProduction2 WHERE pressNum=" + press + " ORDER BY tid FOR XML RAW,TYPE) AS nvarchar(max))");
        }
        private static Task Seed(string source)
        {
            return Execute(source, @"DELETE dbo.epicsProduction2; UPDATE dbo.users SET needsUpdate=0;
SET IDENTITY_INSERT dbo.epicsProduction2 ON;
INSERT dbo.epicsProduction2(tid,soNum,die,pressNum,productionOrder,status,quantityInBaskets,doubleLength,onNextLayer,onNextBasket,totalQuantity,length,linearDencity,temper) VALUES
(1,'first',201,1,10,0,0,2,1,1,51,6000,0.5,'T6'),
(2,'tie',202,1,10,0,0,2,1,1,52,6000,0.5,'T6'),
(3,'next',203,1,30,-2,0,2,1,1,53,6000,0.5,'T6'),
(4,'started',204,1,2,0,7,2,1,1,54,6000,0.5,'T6'),
(5,'initial',205,1,40,-1,9,2,1,1,55,6000,0.5,'T6'),
(6,'other-next',206,2,50,-2,0,2,1,1,56,6000,0.5,'T6'),
(7,'other-initial',207,2,60,-1,15,2,1,1,57,6000,0.5,'T6'),
(8,'finished',208,1,3,2,14,2,1,1,58,6000,0.5,'T6'),
(9,'on-press',209,1,4,1,16,2,1,1,59,6000,0.5,'T6'),
(10,'unknown-press',210,3,5,-1,0,2,1,1,60,6000,0.5,'T6');
SET IDENTITY_INSERT dbo.epicsProduction2 OFF;");
        }
        internal static async Task VerifyAsync(string source, OperatorSession user)
        {
            var builder = new SqlConnectionStringBuilder(source);
            if (builder.DataSource != @"(localdb)\MSSQLLocalDB" || !builder.InitialCatalog.StartsWith("ApexStackPlanSaveChecks_", StringComparison.Ordinal))
            {
                throw new InvalidDataException("Background processing checks require their isolated LocalDB fixture.");
            }

            var processor = new BackgroundProductionProcessor(source, user, false);
            await Seed(source);
            string other = await State(source, 2), unknown = await State(source, 3);
            string profileCount = await Scalar(source, "SELECT COUNT(*) FROM dbo.profileCode"), historyCount = await Scalar(source, "SELECT COUNT(*) FROM dbo.LayerSummary");
            var result = await processor.ProcessAsync(1, CancellationToken.None);
            Check(result.Activated == 1 && result.Reordered == 1 && result.RefreshRequired && result.Notice == null, "Initial and pending requests were not processed together.");
            Check(await Scalar(source, "SELECT COUNT(*) FROM dbo.epicsProduction2 WHERE (tid=3 AND productionOrder=10 AND status=0 AND doubleLength=0 AND onNextLayer=0 AND onNextBasket=0 AND quantityInBaskets=0) OR (tid=1 AND productionOrder=11) OR (tid=2 AND productionOrder=12)") == "3", "Next-job order or stable tie order differs from the expected queue.");
            Check(await Scalar(source, "SELECT COUNT(*) FROM dbo.epicsProduction2 WHERE tid=5 AND status=0 AND quantityInBaskets=0 AND doubleLength=0 AND onNextLayer=0 AND onNextBasket=0 AND totalQuantity=55 AND length=6000 AND temper='T6'") == "1", "Initial activation did not reset exactly the legacy fields.");
            Check(await Scalar(source, "SELECT COUNT(*) FROM dbo.epicsProduction2 WHERE (tid=4 AND quantityInBaskets=7 AND productionOrder=2) OR (tid=8 AND status=2 AND quantityInBaskets=14) OR (tid=9 AND status=1 AND quantityInBaskets=16)") == "3", "Started, finished or on-press jobs were changed.");
            Check(await State(source, 2) == other && await State(source, 3) == unknown, "Background processing crossed press boundaries.");
            Check(await Scalar(source, "SELECT needsUpdate FROM dbo.users WHERE tid=1") == "0" && await Scalar(source, "SELECT COUNT(*) FROM dbo.users WHERE tid<>1 AND needsUpdate=1") == "4", "Notification consumption affected other application users.");
            Check(await Scalar(source, "SELECT COUNT(*) FROM dbo.profileCode") == profileCount && await Scalar(source, "SELECT COUNT(*) FROM dbo.LayerSummary") == historyCount, "Periodic scheduling changed profile settings or machine history.");
            await Execute(source, "UPDATE dbo.users SET needsUpdate=0");
            string first = await State(source, 1);
            result = await processor.ProcessAsync(1, CancellationToken.None);
            Check(result.Activated == 0 && result.Reordered == 0 && !result.RefreshRequired && await State(source, 1) == first && await Scalar(source, "SELECT SUM(needsUpdate) FROM dbo.users") == "0", "A retry repeated normalization or broadcast an empty change.");
            await processor.ProcessAsync(2, CancellationToken.None);
            Check(await State(source, 1) == first, "Press 2 processing changed Press 1.");
            await Seed(source);
            await Execute(source, "UPDATE dbo.epicsProduction2 SET status=-2 WHERE tid=1");
            result = await processor.ProcessAsync(1, CancellationToken.None);
            Check(result.Reordered == 0 && result.Activated == 1 && result.Notice != null && await Scalar(source, "SELECT COUNT(*) FROM dbo.epicsProduction2 WHERE pressNum=1 AND status=-2") == "2", "Ambiguous next-job requests were arbitrarily resolved or blocked independent initialization.");
            await Seed(source);
            await Execute(source, "UPDATE dbo.epicsProduction2 SET quantityInBaskets=2 WHERE tid=3");
            result = await processor.ProcessAsync(1, CancellationToken.None);
            Check(result.Reordered == 0 && result.Notice != null && await Scalar(source, "SELECT quantityInBaskets FROM dbo.epicsProduction2 WHERE tid=3 AND status=-2") == "2", "An already-started pending job was reset.");
            await Seed(source);
            await Execute(source, "UPDATE dbo.epicsProduction2 SET productionOrder=2147483647 WHERE tid IN(1,2,3)");
            first = await State(source, 1);
            bool rejected = false;
            try
            {
                await processor.ProcessAsync(1, CancellationToken.None);
            }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected && await State(source, 1) == first, "Sequence overflow did not roll back the whole processing pass.");
            await Seed(source);
            first = await State(source, 1);
            await Execute(source, "CREATE TRIGGER dbo.FailBackgroundInitial ON dbo.epicsProduction2 AFTER UPDATE AS BEGIN IF EXISTS(SELECT 1 FROM inserted WHERE tid=5) THROW 50014,'Fixture initialization failure',1; END");
            bool failed = false;
            try
            {
                await processor.ProcessAsync(1, CancellationToken.None);
            }
            catch (SqlException) { failed = true; }
            Check(failed && await State(source, 1) == first && await Scalar(source, "SELECT SUM(needsUpdate) FROM dbo.users") == "0", "A failure after reordering left partial queue state or notifications.");
            using (var uncertain = new BackgroundProductionWorker(processor, 1, CancellationToken.None))
            {
                try
                {
                    await uncertain.TickAsync();
                }
                catch (SqlException) { }
                Check(uncertain.NeedsRefresh, "A processing failure lost the required reconciliation refresh.");
            }
            await Execute(source, "DROP TRIGGER dbo.FailBackgroundInitial");
            await Execute(source, "CREATE TRIGGER dbo.DelayBackgroundInitial ON dbo.epicsProduction2 AFTER UPDATE AS BEGIN IF EXISTS(SELECT 1 FROM inserted WHERE tid=5) WAITFOR DELAY '00:00:02'; END");
            using (var cancelled = new CancellationTokenSource())
            {
                cancelled.CancelAfter(200);
                bool stopped = false;
                try
                {
                    await processor.ProcessAsync(1, cancelled.Token);
                }
                catch (Exception error) when (error is OperationCanceledException || (error is SqlException && cancelled.IsCancellationRequested)) { stopped = true; }
                Check(stopped && await State(source, 1) == first, "Cancellation during initialization committed an earlier reorder.");
            }
            await Execute(source, "DROP TRIGGER dbo.DelayBackgroundInitial");
            using (var ownership = new SqlConnection(source))
            {
                await ownership.OpenAsync();
                using (var transaction = ownership.BeginTransaction())
                {
                    using (var command = new SqlCommand("DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource='ApexStackPlan.Wpf.ProductionProcessor',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=0; SELECT @r", ownership, transaction))
                    {
                        Check(Convert.ToInt32(await command.ExecuteScalarAsync()) >= 0, "Fixture could not hold processor ownership.");
                    }

                    result = await processor.ProcessAsync(1, CancellationToken.None);
                    Check(result.Busy && result.Activated == 0 && result.Reordered == 0, "A second processor ignored active ownership.");
                    transaction.Rollback();
                }
            }
            var concurrent = await Task.WhenAll(processor.ProcessAsync(1, CancellationToken.None), processor.ProcessAsync(1, CancellationToken.None));
            Check(concurrent[0].Activated + concurrent[1].Activated == 1 && concurrent[0].Reordered + concurrent[1].Reordered == 1, "Concurrent processors applied requests more than once.");
            await Seed(source);
            var viewer = await OperatorSession.LoginAsync(source, "viewer", "fixture-only", CancellationToken.None);
            result = await new BackgroundProductionProcessor(source, viewer, false).ProcessAsync(1, CancellationToken.None);
            Check(result.Activated == 1 && result.Reordered == 1, "Legacy unguarded scheduling actions acquired an invented privileged role requirement.");
            await Seed(source);
            await Execute(source, "UPDATE dbo.users SET login='removed-fixture' WHERE tid=1");
            first = await State(source, 1);
            bool denied = false;
            try
            {
                await processor.ProcessAsync(1, CancellationToken.None);
            }
            catch (UnauthorizedAccessException) { denied = true; }
            Check(denied && await State(source, 1) == first, "An invalid application session processed requests.");
            await Execute(source, "UPDATE dbo.users SET login='save-check' WHERE tid=1");
            using (var worker = new BackgroundProductionWorker(processor, 1, CancellationToken.None))
            {
                await worker.TickAsync();
                Check(worker.NeedsRefresh && worker.Revision == 1, "A processed notification did not retain a pending UI reload.");
                worker.AcknowledgeRefresh(0);
                Check(worker.NeedsRefresh, "An older UI refresh consumed a newer revision.");
                worker.AcknowledgeRefresh(1);
                Check(!worker.NeedsRefresh, "A successful current UI reload did not acknowledge its revision.");
                await Execute(source, "UPDATE dbo.users SET needsUpdate=1 WHERE tid=1");
                await worker.TickAsync();
                worker.AcknowledgeRefresh(1);
                Check(worker.NeedsRefresh && worker.Revision == 2, "A later notification was lost after a previous refresh.");
                worker.AcknowledgeRefresh(2);
                worker.Dispose();
                Check(await worker.TickAsync() == null, "A stopped worker resumed processing.");
            }
            await Seed(source);
            using (var blocker = new SqlConnection(source))
            {
                await blocker.OpenAsync();
                using (var transaction = blocker.BeginTransaction())
                {
                    using (var command = new SqlCommand("UPDATE dbo.epicsProduction2 SET productionOrder=productionOrder WHERE tid=3", blocker, transaction))
                    {
                        await command.ExecuteNonQueryAsync();
                    }

                    using (var cancellation = new CancellationTokenSource())
                    using (var worker = new BackgroundProductionWorker(processor, 1, cancellation.Token))
                    {
                        var active = worker.TickAsync();
                        Check(await worker.TickAsync() == null, "Worker ticks overlapped while processing was in flight.");
                        cancellation.CancelAfter(100);
                        bool stopped = false;
                        try
                        {
                            await active;
                        }
                        catch (OperationCanceledException) { stopped = true; }
                        Check(stopped, "Source cancellation failed to stop the blocked worker.");
                    }
                    transaction.Rollback();
                }
            }
            Check(await Scalar(source, "SELECT status FROM dbo.epicsProduction2 WHERE tid=3") == "-2", "Cancelled worker changed its pending request.");
        }
    }
}
