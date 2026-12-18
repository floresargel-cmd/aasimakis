using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ApexStackPlan.Wpf
{
    internal sealed class LayerDisplayLabel
    {
        public string Quantity;
        public string Weight;
        public string Color = "#0066CC";
    }
    internal static class BasketDisplayLabels
    {
        internal static long ActualQuantity(BasketSnapshot basket, int layer, IEnumerable<ProfileSnapshot> group)
        {
            var profiles = group.ToList();
            if (profiles.Count == 0 || (!basket.IsRecorded && !(basket.IsPlanned && basket.PlanSequence == 1)))
            {
                return 0;
            }

            List<RecordedLayer> reports = null;
            basket.ReportedLayers?.TryGetValue(layer, out reports);
            var first = profiles[0];
            var report = reports?.FirstOrDefault(row => row.So == first.So && row.Die == first.Die);
            return report != null ? report.Quantity : profiles.Where(profile => profile.IsRecorded).Sum(profile => (long)profile.Quantity);
        }
        internal static void Attach(PlanSnapshot plan, IEnumerable<RecordedLayer> rows)
        {
            var first = plan.Baskets.FirstOrDefault(basket => basket.IsPlanned && basket.PlanSequence == 1);
            if (first == null)
            {
                return;
            }

            var recorded = rows.ToList();
            first.ReportedLayers = new Dictionary<int, List<RecordedLayer>>();
            foreach (var order in first.Profiles.GroupBy(profile => new { profile.So, profile.Die }))
            {
                var latest = recorded.FirstOrDefault(row => row.So == order.Key.So && row.Die == order.Key.Die && row.Basket > 0);
                if (first.ReportedBasketId == 0 && latest != null)
                {
                    first.ReportedBasketId = latest.Basket;
                }

                int ordinal = 0;
                bool hasRecordedLayers = order.Any(profile => profile.IsRecorded);
                foreach (int layer in order.Select(profile => profile.Layer).Distinct().OrderBy(value => value))
                {
                    ordinal++;
                    // Reconstructed loads use physical layer order across all SOs.
                    // Future additions must not inherit a recorded comparison.
                    if (hasRecordedLayers && !order.Any(profile => profile.Layer == layer && profile.IsRecorded))
                    {
                        continue;
                    }
                    var actual = recorded.FirstOrDefault(row => row.So == order.Key.So && row.Die == order.Key.Die
                        && row.Layer == (hasRecordedLayers ? layer : ordinal));
                    if (actual == null || actual.Quantity <= 0)
                    {
                        continue;
                    }

                    List<RecordedLayer> matches;
                    if (!first.ReportedLayers.TryGetValue(layer, out matches))
                    {
                        first.ReportedLayers[layer] = matches = new List<RecordedLayer>();
                    }

                    matches.Add(actual);
                    if (first.ReportedBasketId == 0)
                    {
                        first.ReportedBasketId = actual.Basket;
                    }
                }
            }
        }

        internal static LayerDisplayLabel ForLayer(BasketSnapshot basket, int layer)
        {
            var result = new LayerDisplayLabel();
            var quantities = new List<string>();
            double weight = 0;
            bool bracketWeight = false, weightKnown = true;
            bool firstGroup = true;
            foreach (var group in basket.Profiles.Where(profile => profile.Layer == layer).GroupBy(profile => new { profile.So, profile.Die }))
            {
                long drawn = group.Sum(profile => (long)(basket.LayoutRules != null ? profile.DrawnPieces : profile.Quantity));
                drawn += basket.CapacityReferences?.Where(reference => reference.Layer == layer
                    && reference.So == group.Key.So && reference.Die == group.Key.Die).Sum(reference => (long)reference.Pieces) ?? 0;
                long actual = ActualQuantity(basket, layer, group);
                bool useActual = actual > 0 && (basket.IsRecorded || (basket.IsPlanned && basket.PlanSequence == 1));
                quantities.Add(drawn.ToString("N0", CultureInfo.CurrentCulture) + (useActual ? " (" + actual.ToString("N0", CultureInfo.CurrentCulture) + ")" : ""));
                if (firstGroup)
                {
                    result.Color = useActual ? (drawn == actual ? "#CCAA00" : drawn > actual ? "#006400" : "#8B0000") : group.First().Color ?? "#0066CC";
                    if (basket.UseRecordedPieceColors) { result.Color = useActual ? "#006400" : "#1D8BD1"; }
                }

                firstGroup = false;
                bracketWeight |= useActual;
                double unit = group.First().DisplayUnitWeightKg > 0 ? group.First().DisplayUnitWeightKg : group.First().UnitWeightKg;
                if (unit <= 0)
                {
                    weightKnown = false;
                }

                weight += (useActual ? actual : drawn) * unit;
            }
            result.Quantity = string.Join(" + ", quantities);
            if (weightKnown)
            {
                result.Weight = (bracketWeight ? "(" : "") + weight.ToString("N1", CultureInfo.CurrentCulture) + " kg" + (bracketWeight ? ")" : "");
            }

            return result;
        }
    }
}
