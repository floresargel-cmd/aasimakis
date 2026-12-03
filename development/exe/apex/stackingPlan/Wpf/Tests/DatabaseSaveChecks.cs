using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    internal static class DatabaseSaveChecks
    {
        private static void Check(bool value, string message)
        {
            if (!value)
            {
                throw new InvalidDataException(message);
            }
        }
        internal static void VerifyPlan()
        {
            var context = Context();
            var profile = context.Metadata[101].Copy();
            profile.Angle = 90;
            profile.AutomaticSpacers = true;
            var edits = new PreviewEdits().With(context.Orders[0], profile, new OrderPreviewSettings { NextLayer = true, NextBasket = true }, context);
            var batch = DatabaseEditBatch.Create(edits, 1);
            Check(batch.Profiles.Count == 1 && batch.Orders.Count == 1 && Convert.ToInt32(batch.Profiles[0].Desired["sp1"]) == 1,
                "Automatic spacers must be persisted as the selected order's actual slots.");
            context.Metadata[101].Angle = 10;
            var again = edits.With(context.Orders[0], profile, new OrderPreviewSettings { NextLayer = true }, context);
            Check(again.OriginalProfiles[101].Angle == 0, "Refresh or repeated edits must not replace the original concurrency baseline.");
            profile.AutomaticSpacers = false;
            profile.Spacers = new bool[8];
            bool rejected = false;
            try
            {
                DatabaseEditBatch.Create(edits.With(context.Orders[0], profile, new OrderPreviewSettings(), context), 1);
            }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected, "An explicit empty spacer preview cannot round-trip through the legacy schema.");
            rejected = false;
            try
            {
                DatabaseEditBatch.Create(edits, 2);
            }
            catch (InvalidDataException) { rejected = true; }
            Check(rejected, "Placement changes must not cross presses.");
        }
        private static ProductionPreviewContext Context()
        {
            var original = new ProfilePreviewSettings();
            original.Spacers[2] = true;
            return new ProductionPreviewContext
            {
                Press = 1,
                Metadata = new Dictionary<int, ProfilePreviewSettings> { { 101, original } },
                Orders = new List<ProductionOrder> { new ProductionOrder { Id = 1, Press = 1, So = "100-1-1", Die = 101, LengthMm = 6000 } }
            };
        }
        private static async Task Execute(string connectionString, string sql)
        {
            using (var connection = new SqlConnection(connectionString))
            {
                await connection.OpenAsync();
                using (var command = new SqlCommand(sql, connection) { CommandTimeout = 20 })
                {
                    await command.ExecuteNonQueryAsync();
                }
            }
        }
        private static async Task<int> Scalar(string connectionString, string sql)
        {
            using (var connection = new SqlConnection(connectionString))
            {
                await connection.OpenAsync();
                using (var command = new SqlCommand(sql, connection))
                {
                    return Convert.ToInt32(await command.ExecuteScalarAsync());
                }
            }
        }
        internal static async Task VerifyDatabaseAsync()
        {
            VerifyPlan();
            // This fixture never accepts a production connection string.
            string database = "ApexStackPlanSaveChecks_" + Guid.NewGuid().ToString("N");
            var builder = new SqlConnectionStringBuilder
            {
                DataSource = @"(localdb)\MSSQLLocalDB",
                InitialCatalog = "master",
                IntegratedSecurity = true,
                ConnectTimeout = 30,
                Pooling = false
            };
            string master = builder.ConnectionString;
            bool created = false;
            try
            {
                await Execute(master, "CREATE DATABASE [" + database + "]");
                created = true;
                builder.InitialCatalog = database;
                string test = builder.ConnectionString;
                await Execute(test, @"CREATE TABLE dbo.profileCode(die int NOT NULL PRIMARY KEY,angle float NULL,interProfileSpace int NULL,multiplicity int NULL,inComb int NULL,
sp1 int NULL,sp2 int NULL,sp3 int NULL,sp4 int NULL,sp5 int NULL,sp6 int NULL,sp7 int NULL,sp8 int NULL);
CREATE TABLE dbo.temperTypes(temper varchar(16) PRIMARY KEY,temperType int); INSERT dbo.temperTypes VALUES('T1',0),('T5',1),('T6',1),('T7',1);
CREATE TABLE dbo.epicsProduction2(tid int NOT NULL IDENTITY(100,1) PRIMARY KEY,soNum nvarchar(80),die int,pressNum int,status int,onNextLayer int,onNextBasket int,length int,doubleLength int,totalQuantity int,productionOrder int DEFAULT 10,quantityInBaskets int DEFAULT 0,temper varchar(16) DEFAULT 'T1',linearDencity real DEFAULT 0.1,isVirtual int DEFAULT 0,scheduleDate varchar(12),scheduleShift char(1),profileSpacing real,inComb int,billetsNo float DEFAULT 0,billetLength float DEFAULT 0,billetButtLength float DEFAULT 0,scrapFrontLength float DEFAULT 0,scrapRearLength float DEFAULT 0,runOutLength float DEFAULT 0,dieMultiplicity float DEFAULT 0); CREATE TABLE dbo.users(tid int PRIMARY KEY,login char(30),password char(30),office int,press int,stacker int,needsUpdate int DEFAULT 0); INSERT dbo.users(tid,login,password,office,press,stacker) VALUES(1,'save-check','fixture-only',1,1,1),(2,'office','fixture-only',1,0,0),(3,'press','fixture-only',0,1,0),(4,'stacker','fixture-only',0,0,1),(5,'viewer','fixture-only',0,0,0);
INSERT dbo.profileCode VALUES(101,0,0,1,0,0,0,1,0,0,0,0,0);
SET IDENTITY_INSERT dbo.epicsProduction2 ON; INSERT dbo.epicsProduction2(tid,soNum,die,pressNum,status,onNextLayer,onNextBasket,length,doubleLength,totalQuantity) VALUES(1,'100-1-1',101,1,0,0,0,6000,1,99); SET IDENTITY_INSERT dbo.epicsProduction2 OFF;");
                var context = Context();
                var profile = context.Metadata[101].Copy();
                profile.Angle = 90;
                profile.Spacing = 5;
                profile.Multiplicity = 2;
                profile.InComb = true;
                profile.AutomaticSpacers = true;
                var edits = new PreviewEdits().With(context.Orders[0], profile, new OrderPreviewSettings { NextLayer = true, NextBasket = true }, context);
                var batch = DatabaseEditBatch.Create(edits, 1);
                var user = await OperatorSession.LoginAsync(test, "save-check", "fixture-only", CancellationToken.None);
                await AutomaticLoginChecks.VerifyAsync(test);
                var store = new ProductionEditStore(test, user);
                await store.SaveAsync(batch, CancellationToken.None);
                Check(await Scalar(test, "SELECT COUNT(*) FROM profileCode WHERE die=101 AND angle=90 AND interProfileSpace=5 AND multiplicity=2 AND inComb=1 AND sp1=1 AND sp2=0 AND sp3=1 AND sp4=0 AND sp5=0 AND sp6=1 AND sp7=0 AND sp8=1") == 1, "Profile fields did not persist exactly.");
                Check(await Scalar(test, "SELECT COUNT(*) FROM epicsProduction2 WHERE tid=1 AND onNextLayer=1 AND onNextBasket=1 AND totalQuantity=99") == 1, "Order flags were not persisted independently of quantities.");
                await store.SaveAsync(batch, CancellationToken.None); // Desired-value retry.
                Check(await Scalar(test, "SELECT COUNT(*) FROM profileCode") == 1, "Retry inserted an extra profile row.");

                await Execute(test, "UPDATE profileCode SET angle=0,interProfileSpace=12; UPDATE epicsProduction2 SET onNextLayer=0,onNextBasket=0");
                profile = context.Metadata[101].Copy();
                profile.Angle = 45;
                edits = new PreviewEdits().With(context.Orders[0], profile, new OrderPreviewSettings(), context);
                await store.SaveAsync(DatabaseEditBatch.Create(edits, 1), CancellationToken.None);
                Check(await Scalar(test, "SELECT interProfileSpace FROM profileCode WHERE die=101") == 12, "Save overwrote another operator's unrelated spacing change.");

                // First row is updated before the second conflicts: everything must roll back.
                await Execute(test, "UPDATE profileCode SET angle=0; INSERT profileCode VALUES(102,30,0,1,0,0,0,1,0,0,0,0,0)");
                context.Metadata[102] = context.Metadata[101].Copy();
                var other = new ProductionOrder { Id = 2, Press = 1, So = "200-1-1", Die = 102, LengthMm = 6000 };
                context.Orders.Add(other);
                profile = context.Metadata[101].Copy();
                profile.Angle = 45;
                edits = new PreviewEdits().With(context.Orders[0], profile, new OrderPreviewSettings(), context).With(other, profile, new OrderPreviewSettings(), context);
                bool conflict = false;
                try
                {
                    await store.SaveAsync(DatabaseEditBatch.Create(edits, 1), CancellationToken.None);
                }
                catch (EditConflictException) { conflict = true; }
                Check(conflict && await Scalar(test, "SELECT CAST(angle AS int) FROM profileCode WHERE die=101") == 0, "Conflicting saves must roll back prior profile updates.");

                // Missing rows are created with the exact legacy columns.
                context.Metadata.Remove(102);
                await Execute(test, "DELETE profileCode WHERE die=102; SET IDENTITY_INSERT dbo.epicsProduction2 ON; INSERT epicsProduction2(tid,soNum,die,pressNum,status,onNextLayer,onNextBasket,length,doubleLength,totalQuantity) VALUES(2,'200-1-1',102,1,0,0,0,6000,1,17); SET IDENTITY_INSERT dbo.epicsProduction2 OFF");
                edits = new PreviewEdits().With(other, profile, new OrderPreviewSettings { NextLayer = true }, context);
                await store.SaveAsync(DatabaseEditBatch.Create(edits, 1), CancellationToken.None);
                Check(await Scalar(test, "SELECT COUNT(*) FROM profileCode WHERE die=102 AND angle=45") == 1, "Missing profile row was not inserted.");

                // Wrong press, replaced identity and completed jobs cannot receive flags.
                foreach (string alteration in new[] { "pressNum=2", "soNum='999-1-1'", "status=2" })
                {
                    await Execute(test, "UPDATE epicsProduction2 SET pressNum=1,soNum='200-1-1',status=0,onNextLayer=0 WHERE tid=2; UPDATE epicsProduction2 SET " + alteration + " WHERE tid=2");
                    conflict = false;
                    try
                    {
                        await store.SaveAsync(DatabaseEditBatch.Create(edits, 1), CancellationToken.None);
                    }
                    catch (EditConflictException) { conflict = true; }
                    Check(conflict && await Scalar(test, "SELECT onNextLayer FROM epicsProduction2 WHERE tid=2") == 0, "A changed production identity or status was not rejected.");
                }
                await Execute(test, "UPDATE epicsProduction2 SET status=0,length=6500 WHERE tid=1; UPDATE profileCode SET angle=0 WHERE die=101");
                profile.AutomaticSpacers = true;
                edits = new PreviewEdits().With(context.Orders[0], profile, new OrderPreviewSettings(), context);
                conflict = false;
                try
                {
                    await store.SaveAsync(DatabaseEditBatch.Create(edits, 1), CancellationToken.None);
                }
                catch (EditConflictException) { conflict = true; }
                Check(conflict, "Automatic spacer saves must reject changed order lengths.");
                await Execute(test, "UPDATE epicsProduction2 SET length=6000,pressNum=2,onNextLayer=0 WHERE tid=1; UPDATE profileCode SET angle=0 WHERE die=101");
                profile.AutomaticSpacers = false;
                profile.Spacers[2] = true;
                edits = new PreviewEdits().With(context.Orders[0], profile, new OrderPreviewSettings { NextLayer = true }, context);
                conflict = false;
                try
                {
                    await store.SaveAsync(DatabaseEditBatch.Create(edits, 1), CancellationToken.None);
                }
                catch (EditConflictException) { conflict = true; }
                Check(conflict && await Scalar(test, "SELECT CAST(angle AS int) FROM profileCode WHERE die=101") == 0,
                    "An order conflict must roll back profile changes made earlier in the transaction.");
                var cancelled = new CancellationTokenSource();
                cancelled.Cancel();
                bool stopped = false;
                try
                {
                    await store.SaveAsync(batch, cancelled.Token);
                }
                catch (OperationCanceledException) { stopped = true; }
                cancelled.Dispose();
                Check(stopped, "Cancelled save was not stopped.");
                await ApexStackPlan.Wpf.Tests.TransactionResilienceChecks.VerifyDatabaseAsync(test);
                await QueueAccessChecks.VerifyAsync(test, user);
                await BasketOperationsChecks.VerifyAsync(test, user);
                await DestinationChangeChecks.VerifyDatabaseAsync(test, user);
                await EquipmentCommandLease.VerifyAsync(test);
                await BackgroundProductionChecks.VerifyAsync(test, user);
                await LegacyProductionParityChecks.VerifyDatabaseAsync(test, user);
                await OvenPlanningChecks.VerifyInventoryAsync(test, user);
                await PlanningSettingsChecks.VerifyDatabaseAsync(test, user);
                await OperatorActionChecks.VerifyDatabaseAsync(test, user);
            }
            finally
            {
                if (created)
                {
                    if (!database.StartsWith("ApexStackPlanSaveChecks_", StringComparison.Ordinal) || database.Length != 56 || database.Skip(24).Any(character => !Uri.IsHexDigit(character)))
                    {
                        throw new InvalidDataException("Unexpected test database cleanup target.");
                    }

                    await Execute(master, "ALTER DATABASE [" + database + "] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [" + database + "]");
                }
            }
        }
    }
}
