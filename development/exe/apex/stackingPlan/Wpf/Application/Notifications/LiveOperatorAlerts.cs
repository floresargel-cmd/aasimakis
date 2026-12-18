using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ApexStackPlan.Wpf
{
    internal static class LiveOperatorAlerts
    {
        internal static IEnumerable<OperatorAlert> Build(LiveProductionData data)
        {
            if (data.HasPreviewEdits)
            {
                yield break;
            }

            var first = data.Orders.FirstOrDefault();
            var basket = first == null ? null : data.RecordedBaskets.Baskets.FirstOrDefault(b => b.Number > 0 && b.Profiles.Any(p => p.So == first.So && p.Die == first.Die));
            var liveProfiles = basket?.Profiles ?? new List<ProfileSnapshot>();
            var futureProfiles = data.Future?.Plan?.Baskets.SelectMany(b => b.Profiles) ?? Enumerable.Empty<ProfileSnapshot>();
            foreach (int die in (data.DrawingSafetyLimits ?? new List<int>()).Concat(liveProfiles.Concat(futureProfiles).Where(p => p.CalculationSafetyLimit).Select(p => p.Die)).Distinct())
            {
                yield return new OperatorAlert { Key = "layout/spacing/" + die, Severity = "Error",
                    EvidenceBasket = basket != null && basket.Profiles.Any(p => p.Die == die) ? basket
                        : data.Future?.Plan?.Baskets.FirstOrDefault(b => b.Profiles.Any(p => p.Die == die)),
                    Message = "Drawing/profile spacing calculation exceeded the legacy safety limit · Profile " + die + ". Inspect the profile drawing and spacing." };
            }

            var loadedBasket = data.PreviewContext != null
                ? data.RecordedBaskets.Baskets.FirstOrDefault(b => b.Number > 0 && b.Number == data.PreviewContext.CurrentBasketId)
                : basket;
            if (BasketWeightWarning.IsOverweight(loadedBasket))
            {
                yield return new OperatorAlert
                {
                    Key = "layout/overweight/" + loadedBasket.Number,
                    Severity = "Error",
                    EvidenceBasket = loadedBasket,
                    Message = "Real Basket ID " + loadedBasket.Number + " · " + BasketWeightWarning.Message(loadedBasket)
                };
            }

            if (basket == null)
            {
                yield break;
            }

            foreach (var profile in basket.Profiles.Where(p => p.LivePlacementFailed))
            {
                yield return new OperatorAlert
                {
                    Key = "layout/capacity/" + basket.Number + "/" + profile.So + "/" + profile.Die + "/" + profile.Layer,
                    Severity = "Error",
                    EvidenceBasket = basket,
                    Message = "Live basket space exceeded · Real Basket ID " + basket.Number + " · SO " + profile.So + " · Profile " + profile.Die + " · Layer " + profile.Layer + " · Live Qty " + profile.Quantity
                    + ". Recorded quantities are retained; inspect the actual basket before continuing."
                };
            }

            foreach (var previous in basket.Profiles.Where(p => p.So != first.So || p.Die != first.Die).GroupBy(p => new { p.So, p.Die }))
            {
                yield return new OperatorAlert
                {
                    Key = "layout/reference/" + basket.Number + "/" + previous.Key.So + "/" + previous.Key.Die,
                    Severity = "Info",
                    Message = "Previous profile is drawn for operator layout reference · Real Basket ID " + basket.Number + " · Previous SO " + previous.Key.So + " · Profile " + previous.Key.Die + " · Quantity " + previous.Sum(p => p.Quantity) + "."
                };
            }
        }
    }
}
