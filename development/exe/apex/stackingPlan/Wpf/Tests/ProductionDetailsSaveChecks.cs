using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    internal static class ProductionDetailsSaveChecks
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
        private static ProductionDetailsDraft Draft(QueueProductionRow row, ProfilePreviewSettings profile, OperatorSession user, out ProductionPreviewContext context)
        {
            var order = new ProductionOrder
            {
                Id = row.Id,
                So = row.So,
                Die = row.Die,
                Press = row.Press,
                LengthMm = row.Length,
                LinearDensity = row.Density,
                DoubleLength = row.DoubleLengthCode == 2,
                Required = row.Total,
                Stacked = row.InBaskets,
                QueueSource = row,
                OnNextBasket = row.NextBasket,
                OnNextLayer = row.NextLayer
            };
            context = new ProductionPreviewContext { Press = 1, Orders = new List<ProductionOrder> { order }, Metadata = new Dictionary<int, ProfilePreviewSettings> { { row.Die, profile.Copy() } } };
            var draft = new ProductionDetailsDraft(order, profile);
            draft.SetPermissions(user, true, true);
            return draft;
        }
        internal static async Task VerifyAsync(string source, OperatorSession admin, OperatorSession press)
        {
            await Execute(source, @"DELETE dbo.epicsProduction2; DELETE dbo.profileCode;
INSERT dbo.epicsProduction2(soNum,die,pressNum,productionOrder,status,totalQuantity,quantityInBaskets,temper,length,linearDencity,doubleLength,isVirtual,onNextLayer,onNextBasket)
VALUES('INLINE',9911,1,10,0,100,0,'T6',6000,0.2,1,1,0,0);
INSERT dbo.profileCode(die,angle,interProfileSpace,multiplicity,inComb,sp1,sp2,sp3,sp4,sp5,sp6,sp7,sp8) VALUES(9911,0,0,1,0,1,0,1,0,0,1,0,1);");
            var store = new ProductionQueueStore(source, admin);
            var profile = new ProfilePreviewSettings { Spacers = LegacySpacerSelection.Calculate(6000, false) };
            var row = (await store.LoadAsync(1, 0)).Single();
            ProductionPreviewContext context;
            var draft = Draft(row, profile, admin, out context);
            draft.DoubleLength = true;
            QueueProductionRow desired;
            DatabaseEditBatch batch;
            Check(draft.ReadLiveEdit(context, 1, out desired, out batch), "Double edit validation");
            await store.SaveAsync(row, desired, batch);
            Check(await Scalar(source, "SELECT doubleLength FROM dbo.epicsProduction2 WHERE die=9911") == 2
                && await Scalar(source, "SELECT sp1+sp2+sp4+sp5+sp8 FROM dbo.profileCode WHERE die=9911") == 5
                && await Scalar(source, "SELECT sp3+sp6+sp7 FROM dbo.profileCode WHERE die=9911") == 0, "Double and recalculated spacers did not persist together.");
            row = (await store.LoadAsync(1, 0)).Single();
            profile.Spacers = LegacySpacerSelection.Calculate(6000, true);
            draft = Draft(row, profile, admin, out context);
            draft.AngleText = "45";
            draft.SpacingText = "7";
            draft.MultiplicityText = "2";
            draft.InComb = true;
            draft.NextBasket = true;
            Check(draft.ReadLiveEdit(context, 1, out desired, out batch), "Profile and placement edit validation");
            await store.SaveAsync(row, desired, batch);
            Check(await Scalar(source, "SELECT COUNT(*) FROM dbo.profileCode WHERE die=9911 AND angle=45 AND interProfileSpace=7 AND multiplicity=2 AND inComb=1") == 1
                && await Scalar(source, "SELECT onNextBasket+onNextLayer FROM dbo.epicsProduction2 WHERE die=9911") == 2, "Profile-only and next-basket edits were lost when production counters were unchanged.");
            profile.Angle = 45;
            profile.Spacing = 7;
            profile.Multiplicity = 2;
            profile.InComb = true;
            row = (await store.LoadAsync(1, 0)).Single();
            draft = Draft(row, profile, admin, out context);
            draft.DoubleLength = false;
            draft.Spacer1 = false;
            draft.Spacer2 = true;
            Check(draft.ReadLiveEdit(context, 1, out desired, out batch), "Manual slot override validation");
            await store.SaveAsync(row, desired, batch);
            Check(await Scalar(source, "SELECT sp1 FROM dbo.profileCode WHERE die=9911") == 0 && await Scalar(source, "SELECT sp2 FROM dbo.profileCode WHERE die=9911") == 1, "Default double recalculation overwrote a later manual spacer edit.");
            profile.Spacers = new[] { false, true, true, false, false, true, false, true };
            row = (await store.LoadAsync(1, 0)).Single();
            draft = Draft(row, profile, admin, out context);
            draft.TotalText = "125";
            draft.AngleText = "90";
            Check(draft.ReadLiveEdit(context, 1, out desired, out batch), "Combined edit validation");
            await Execute(source, "UPDATE dbo.profileCode SET angle=30 WHERE die=9911");
            bool conflict = false;
            try
            {
                await store.SaveAsync(row, desired, batch);
            }
            catch (EditConflictException) { conflict = true; }
            Check(conflict && await Scalar(source, "SELECT totalQuantity FROM dbo.epicsProduction2 WHERE die=9911") == 100, "A profile conflict partially saved production values.");
            profile.Angle = 30;
            draft = Draft(row, profile, admin, out context);
            draft.TotalText = "999";
            draft.AngleText = "60";
            Check(draft.ReadLiveEdit(context, 1, out desired, out batch), "Rollback edit validation");
            await Execute(source, "CREATE TRIGGER dbo.InlineEditReject ON dbo.epicsProduction2 AFTER UPDATE AS BEGIN IF EXISTS(SELECT 1 FROM inserted WHERE totalQuantity=999) THROW 51000,'fixture rejection',1; END");
            bool rejected = false;
            try
            {
                await store.SaveAsync(row, desired, batch);
            }
            catch (SqlException) { rejected = true; }
            finally { await Execute(source, "DROP TRIGGER dbo.InlineEditReject"); }
            Check(rejected && await Scalar(source, "SELECT CAST(angle AS int) FROM dbo.profileCode WHERE die=9911") == 30
                && await Scalar(source, "SELECT totalQuantity FROM dbo.epicsProduction2 WHERE die=9911") == 100, "A failed production update did not roll back the profile changes.");
            draft = Draft(row, profile, admin, out context);
            draft.AngleText = "70";
            Check(draft.ReadLiveEdit(context, 1, out desired, out batch), "Permission edit validation");
            bool denied = false;
            try
            {
                await new ProductionQueueStore(source, press).SaveAsync(row, desired, batch);
            }
            catch (UnauthorizedAccessException) { denied = true; }
            Check(denied && await Scalar(source, "SELECT CAST(angle AS int) FROM dbo.profileCode WHERE die=9911") == 30, "Inline save bypassed Office permission.");
            draft = Draft(row, profile, admin, out context);
            draft.LengthText = "2999";
            Check(draft.DoubleLength && draft.ReadLiveEdit(context, 1, out desired, out batch), "Length edit did not choose double length.");
            await store.SaveAsync(row, desired, batch);
            Check(await Scalar(source, "SELECT COUNT(*) FROM dbo.epicsProduction2 WHERE die=9911 AND length=2999 AND doubleLength=2") == 1
                && await Scalar(source, "SELECT sp2+sp3+sp6+sp7 FROM dbo.profileCode WHERE die=9911") == 4
                && await Scalar(source, "SELECT sp1+sp4+sp5+sp8 FROM dbo.profileCode WHERE die=9911") == 0, "Length, inferred Double and spacer positions did not persist atomically.");
        }
    }
}
