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
            if (!value)
            {
                throw new InvalidDataException(message);
            }
        }
        private static DestinationChangeState State()
        {
            return new DestinationChangeState { BasketId = 7, BasketNumber = 115, FillGeneration = 100, Item = "100-1", Destination = "HCA" };
        }
        internal static void Verify()
        {
            Check(DestinationChangeHold.ItemIdentity("virtual-a") != DestinationChangeHold.ItemIdentity("virtual-b")
                && DestinationChangeHold.ItemIdentity("100-1-2") == "100-1", "Unparseable/virtual SO identities must not collapse together.");
            var state = State();
            Check(!DestinationChangeHold.Evaluate(state, 7, 115, 100, true, "200-1", "HCA").Blocked, "Same destination should continue.");
            state = State();
            var hold = DestinationChangeHold.Evaluate(state, 7, 115, 100, true, "200-1", "HCB");
            Check(hold.Blocked && state.Held && hold.RequiredBasketNumber == 115, "Destination change must latch with old basket identity.");
            Check(DestinationChangeHold.Evaluate(state, 7, 115, 101, true, "200-1", "HCB").Blocked, "Same physical basket or generation change cannot release hold.");
            Check(DestinationChangeHold.Evaluate(state, 0, 0, 0, false, "200-1", "HCB").Blocked, "Missing physical basket cannot release hold.");
            Check(DestinationChangeHold.Evaluate(state, 9, 117, 300, false, "200-1", "HCB").Blocked, "Moving/unverified basket cannot release hold.");
            Check(DestinationChangeHold.Evaluate(state, 7, 115, 100, true, "100-1", "HCA").Blocked, "Reordering cannot acknowledge a latched hold.");
            Check(!DestinationChangeHold.Evaluate(state, 9, 117, 300, true, "200-1", "HCB").Blocked && !state.Held && state.BasketId == 9,
                "Stationary replacement must release hold without Ready confirmation.");
            state = State();
            Check(DestinationChangeHold.Evaluate(state, 7, 115, 100, true, "100-1", "HCB").Blocked, "Known route change within one item must hold.");
            state = State();
            state.Destination = "Unknown";
            Check(!DestinationChangeHold.Evaluate(state, 7, 115, 100, true, "100-1", "Unknown").Blocked, "Same unknown item may continue.");
            Check(DestinationChangeHold.Evaluate(state, 7, 115, 100, true, "200-1", "Unknown").Blocked, "Different unknown item must hold.");
            state = State();
            Check(!DestinationChangeHold.Evaluate(state, 9, 117, 300, true, "", "Unknown").Blocked && state.Item == "",
                "A verified replacement with an empty queue starts a fresh baseline without requiring Ready.");
            var data = Data(1, new QueueProductionRow { Id = 1, So = "200-1-1", Press = 1, Sequence = 10 });
            data.Future = new FutureSchedule
            {
                Plan = new PlanSnapshot
                {
                    Baskets = new List<BasketSnapshot> {
                new BasketSnapshot { Profiles = new List<ProfileSnapshot> { new ProfileSnapshot { So = "100-1-1", DrawnPieces = 1 } } },
                new BasketSnapshot { Profiles = new List<ProfileSnapshot> { new ProfileSnapshot { So = "200-1-1", DrawnPieces = 1 } } } }
                }
            };
            Check(DestinationChangeStore.PublishableBaskets(data).Length == 1, "Different route must not enter PLC bank two.");
            data.PreviewContext.Destinations["200-1"] = "HCA";
            Check(DestinationChangeStore.PublishableBaskets(data).Length == 2, "Same-route future bank should remain available.");
        }

        private static LiveProductionData Data(int press, QueueProductionRow row)
        {
            return new LiveProductionData
            {
                RefreshedAt = DateTime.Now,
                Orders = new List<ProductionOrder> { new ProductionOrder { Id = row.Id, So = row.So, Die = row.Die, Press = press, Sequence = row.Sequence, Required = 20, QueueSource = row.Copy() } },
                RecordedBaskets = new PlanSnapshot
                {
                    Baskets = new List<BasketSnapshot> { new BasketSnapshot { Number = 115,
                    Profiles = new List<ProfileSnapshot> { new ProfileSnapshot { So = "100-1-1", Die = 1101, Quantity = 1, DrawnPieces = 1 } } } }
                },
                PreviewContext = new ProductionPreviewContext { Press = press, Destinations = new Dictionary<string, string> { { "100-1", "HCA" }, { "200-1", "HCB" } } }
            };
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
        internal static async Task VerifyDatabaseAsync(string source, OperatorSession user)
        {
            var queue = new ProductionQueueStore(source, user);
            var row = (await queue.LoadAsync(1, 0)).First(r => r.So == "200-1-1");
            var data = Data(1, row);
            await Execute(source, "UPDATE dbo.baskets SET secFilled=900 WHERE pid=7; UPDATE dbo.positions SET basketTableId=7,locked=1,targetNumber=0,targetIndex=0 WHERE posNumber=900; DELETE dbo.WpfBasketReadyReceipts WHERE BasketId=7 AND FillGeneration=900;");
            var store = new DestinationChangeStore(source, source, user);
            var status = await store.EvaluateAsync(1, data, CancellationToken.None);
            Check(status.Blocked && status.RequiredBasketNumber == 115, "Bootstrap from actual recorded basket must hold a different next order.");
            Check((await new DestinationChangeStore(source, source, user).EvaluateAsync(1, data, CancellationToken.None)).Blocked, "Restart must preserve hold.");
            var changed = row.Copy();
            changed.Status = 1;
            bool denied = false;
            try
            {
                await queue.SaveAsync(row, changed);
            }
            catch (InvalidDataException) { denied = true; }
            Check(denied, "On-press transition must reject a persisted destination hold.");
            Check(!await store.HasReleaseEvidenceAsync(1, CancellationToken.None), "Same physical basket must remain blocked.");
            int quantitiesBefore = await Scalar(source, "SELECT ISNULL(SUM(quantityInBaskets),0) FROM dbo.epicsProduction2");
            int receiptsBefore = await Scalar(source, "SELECT COUNT(*) FROM dbo.WpfBasketReadyReceipts");
            await Execute(source, "UPDATE dbo.positions SET basketTableId=NULL WHERE posNumber=900");
            Check(!await store.HasReleaseEvidenceAsync(1, CancellationToken.None), "Empty position cannot release hold.");
            Check((await store.EvaluateAsync(1, data, CancellationToken.None)).Blocked, "Missing basket must keep the persisted hold.");
            await Execute(source, "UPDATE dbo.positions SET basketTableId=9,targetNumber=400 WHERE posNumber=900");
            Check((await store.EvaluateAsync(1, data, CancellationToken.None)).Blocked, "Pending move cannot release hold.");
            Check(!await store.HasReleaseEvidenceAsync(1, CancellationToken.None), "Background polling must reject moving replacements.");
            await Execute(source, "UPDATE dbo.positions SET targetNumber=0,locked=2 WHERE posNumber=900");
            Check(!await store.HasReleaseEvidenceAsync(1, CancellationToken.None), "Locked replacement cannot release hold.");
            await Execute(source, "UPDATE dbo.positions SET locked=1 WHERE posNumber=900; EXEC sys.sp_rename 'dbo.WpfBasketReadyReceipts','DestinationReceiptBackup'");
            try
            {
                Check(await store.HasReleaseEvidenceAsync(1, CancellationToken.None), "Replacement polling must work without any Ready receipt table.");
                Check(!(await store.EvaluateAsync(1, data, CancellationToken.None)).Blocked, "Stationary replacement must release persisted hold without Ready.");
            }
            finally
            {
                await Execute(source, "EXEC sys.sp_rename 'dbo.DestinationReceiptBackup','WpfBasketReadyReceipts'");
            }
            Check(await Scalar(source, "SELECT ISNULL(SUM(quantityInBaskets),0) FROM dbo.epicsProduction2") == quantitiesBefore,
                "Automatic hold release must not add production quantities.");
            Check(await Scalar(source, "SELECT COUNT(*) FROM dbo.WpfBasketReadyReceipts") == receiptsBefore,
                "Automatic hold release must not create a Ready confirmation.");
            // UI rendering never opens a connection or dismisses the persisted hold.
            var window = new MainWindow();
            window.DestinationHoldText.Text = status.Message;
            window.DestinationHoldBanner.Visibility = System.Windows.Visibility.Visible;
            App.RenderContent((System.Windows.FrameworkElement)window.Content, 1500, 950, Path.Combine(Path.GetTempPath(), "apex-destination-hold.png"));
            window.Close();
            data.HasPreviewEdits = true;
            denied = false;
            try
            {
                await store.EvaluateAsync(1, data, CancellationToken.None);
            }
            catch (InvalidDataException) { denied = true; }
            Check(denied, "Preview data cannot clear holds.");
            data.HasPreviewEdits = false;
            data.RefreshedAt = DateTime.Now.AddMinutes(-1);
            denied = false;
            try
            {
                await store.EvaluateAsync(1, data, CancellationToken.None);
            }
            catch (InvalidDataException) { denied = true; }
            Check(denied, "Stale data cannot clear holds.");
            await Execute(source, "DELETE dbo.WpfDestinationChangeState; UPDATE dbo.positions SET basketTableId=7 WHERE posNumber=900;");
        }
    }
}
