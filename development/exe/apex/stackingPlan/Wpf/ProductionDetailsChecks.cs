using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    internal static class ProductionDetailsChecks
    {
        private static void Check(bool value, string message) { if (!value) throw new InvalidDataException(message); }
        internal static void VerifyDraft(OperatorSession admin, OperatorSession stacker, OperatorSession press)
        {
            var source = new QueueProductionRow { Id = 1, So = "100-1-1", Die = 1101, Press = 1, Total = 15, InBaskets = 3,
                IsVirtual = true, Length = 6000, Density = 0.146123, Temper = "T6", DoubleLengthCode = 1 };
            var order = new ProductionOrder { Id = 1, So = source.So, Die = source.Die, Press = 1, LengthMm = source.Length, LinearDensity = source.Density,
                Required = 15, Stacked = 3, Temper = source.Temper, QueueSource = source };
            var settings = new ProfilePreviewSettings { AutomaticSpacers = true };
            var draft = new ProductionDetailsDraft(order, settings);
            Check(!draft.IsDirty && draft.RemainingText == "12", "Details must open without staging an edit.");
            draft.SetPermissions(admin, true, true);
            Check(draft.CanEditTotal && draft.CanEditAcross && draft.CanEditVirtual && draft.CanEditProfile && draft.CanSaveProduction, "Combined roles did not enable the matching detail controls.");
            draft.SetPermissions(stacker, true, true);
            Check(!draft.CanEditTotal && draft.CanEditAcross && !draft.CanEditVirtual && !draft.CanEditProfile && draft.CanSaveProduction, "Stacker details permissions differ from the legacy controls.");
            draft.SetPermissions(press, true, true);
            Check(!draft.CanSaveProduction && !draft.CanEditProfile && !draft.CanEditDouble, "Press-only users gained unrelated production edits.");
            draft.SetPermissions(null, true, false);
            Check(draft.CanEditProfile && !draft.CanSaveProduction && !draft.CanEditTotal, "Offline details must allow local profile previews but not database writes.");
            draft.AcrossText = "20";
            Check(draft.ProductionDirty && draft.RemainingCaption == "Over Produce Quantity" && draft.RemainingText == "5", "Overproduction quantity display failed.");
            QueueProductionRow desired;
            Check(draft.ReadProduction(out desired) && desired.InBaskets == 20 && desired.Density == source.Density, "Editing a counter must not round and rewrite an untouched die weight.");
            draft.AngleText = "NaN"; ProfilePreviewSettings profile; OrderPreviewSettings flags;
            Check(!draft.ReadProfile(out profile, out flags), "Invalid inline profile values were accepted.");
            draft.AngleText = "90"; draft.NextBasket = true;
            Check(draft.NextLayer && draft.ReadProfile(out profile, out flags) && profile.Angle == 90 && flags.NextLayer, "Inline next-basket/profile controls were not connected.");
            draft.AutomaticSpacers = false; draft.Spacer1 = draft.Spacer2 = draft.Spacer3 = draft.Spacer4 = draft.Spacer5 = draft.Spacer6 = draft.Spacer7 = draft.Spacer8 = false;
            Check(draft.ReadProfile(out profile, out flags) && !profile.Spacers.Any(value => value), "Manual empty spacer previews were lost.");
            draft.LengthText = "2999"; draft.DoubleLength = true;
            Check(draft.CalculateSpacers() && draft.ReadProfile(out profile, out flags) && !profile.AutomaticSpacers
                && profile.Spacers.SequenceEqual(new[] { false, true, true, false, false, true, true, false }),
                "Calculate spacers must use the displayed cut length/double mode and leave editable positions.");
            draft.LengthText = "0";
            Check(!draft.CalculateSpacers() && draft.Spacer2 && draft.Spacer3 && draft.Spacer6 && draft.Spacer7, "An invalid calculation must preserve the selected slots.");
            draft.SetPermissions(press, true, true); draft.LengthText = "6000";
            Check(!draft.CalculateSpacers(), "A user without profile permissions calculated new spacer positions.");
            Check(source.InBaskets == 3 && source.Density == 0.146123, "Typing in details changed captured database values.");
        }

        internal static async Task VerifyHostAsync(MainWindow window, LiveProductionData result, string imagePath)
        {
            var order = result.Orders[0];
            var first = result.Future.Plan.Baskets[0]; first.ReportedBasketId = 88;
            result.PreviewContext.LabelRows = new List<RecordedLayer> { new RecordedLayer { Basket = 88, So = order.So, Die = order.Die, Layer = 1, Quantity = 3 } };
            var recordedProfile = first.Profiles[0].CopyForLayout(); recordedProfile.IsRecorded = true; recordedProfile.Quantity = 7;
            result.RecordedBaskets = new PlanSnapshot { Baskets = new List<BasketSnapshot> { new BasketSnapshot { Number = 77, IsRecorded = true,
                Profiles = new List<ProfileSnapshot> { recordedProfile }, LayoutRules = result.PreviewContext.Rules } } };
            window.SelectLiveView(true);
            window.DisplayLiveResult(result, "Order details fixture", 5);
            var draft = result.Orders[0].DetailsDraft; draft.IsExpanded = true;
            Check(draft.CurrentBasketText == "3", "Selected planned basket must show its recorded quantity, not planned pieces.");
            window.SelectLiveView(false); Check(result.Orders[0].DetailsDraft.CurrentBasketText == "7", "Selecting a recorded basket did not update the per-order basket count.");
            window.SelectLiveView(true); draft = result.Orders[0].DetailsDraft;
            draft.AngleText = "45";
            var fresh = new LiveProductionData { Orders = result.Orders.Select(value => value.Copy()).ToList(), RecordedBaskets = result.RecordedBaskets,
                Future = result.Future, PreviewContext = result.PreviewContext, RefreshedAt = DateTime.Now, DrawingSummary = result.DrawingSummary };
            window.DisplayLiveResult(fresh, "Order details fixture", 5);
            Check(ReferenceEquals(draft, fresh.Orders[0].DetailsDraft) && draft.AngleText == "45" && draft.IsExpanded, "Refresh replaced typed details or collapsed the panel.");
            Check(await window.ApplyDetailsProfileAsync(draft) && !draft.ProfileDirty, "Inline profile preview did not recalculate.");
            window.DiscardDetailsTyping(draft);
            var current = window.ProductionQueue.Items.Cast<ProductionOrder>().First(value => value.Id == order.Id && value.So == order.So);
            Check(current.DetailsDraft.AngleText == "45" && !current.DetailsDraft.IsDirty, "Discarding typing must retain an already applied preview.");
            current.DetailsDraft.IsExpanded = true;
            App.RenderPreview(window, imagePath + ".details.png");
            var panel = new ProductionDetailsPanel { DataContext = current.DetailsDraft };
            var frame = new System.Windows.Controls.Border { Background = System.Windows.Media.Brushes.White, Padding = new System.Windows.Thickness(12), Child = panel };
            App.RenderContent(frame, 320, 1050, imagePath + ".details-panel.png");
            Check(!await window.SaveDetailsProductionAsync(current.DetailsDraft), "An unsigned/offline details panel wrote production values.");
        }
    }
}
