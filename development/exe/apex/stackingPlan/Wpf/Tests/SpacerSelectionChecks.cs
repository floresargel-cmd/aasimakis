using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;

namespace ApexStackPlan.Wpf
{
    internal static class SpacerSelectionChecks
    {
        private static void Check(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidDataException(message);
            }
        }
        private static string Slots(bool[] values)
        {
            return string.Join(",", Enumerable.Range(1, 8).Where(slot => values[slot - 1]));
        }
        internal static void Verify()
        {
            foreach (int length in new[] { 1, 2999, 3000, 4109 })
            {
                Check(Slots(LegacySpacerSelection.Calculate(length, false)) == "3,4,6", "Short single-length spacer pattern differs from pp.cpp.");
            }

            foreach (int length in new[] { 4110, 5749 })
            {
                Check(Slots(LegacySpacerSelection.Calculate(length, false)) == "2,4,5,7", "Middle single-length spacer boundary differs from pp.cpp.");
            }

            foreach (int length in new[] { 5750, 12000 })
            {
                Check(Slots(LegacySpacerSelection.Calculate(length, false)) == "1,3,6,8", "Long single-length spacer boundary differs from pp.cpp.");
            }

            Check(Slots(LegacySpacerSelection.Calculate(2999, true)) == "2,3,6,7"
                && Slots(LegacySpacerSelection.Calculate(3000, true)) == "1,2,4,5,8", "Double-length spacer threshold must use the undoubled cut length.");
            Check(!LegacySpacerSelection.Calculate(0, false).Any(value => value), "Unknown length must not invent spacer positions.");
            var profile = LayoutChecks.Profile(new[] { new Point(0, 0), new Point(20, 0), new Point(20, 10), new Point(0, 10) });
            profile.Spacers[4] = true;
            profile.InComb = true;
            var saved = LegacySpacerSelection.ForOrder(profile, 6000, true);
            Check(Slots(saved.Spacers) == "5" && saved.InComb, "Saved selections and in-comb mode must be retained.");
            saved.Spacers[0] = true;
            Check(!profile.Spacers[0], "Resolved spacers must not mutate shared die metadata.");
            profile.Spacers[4] = false;
            profile.InComb = false;
            var orders = new[] {
                new ProductionOrder { So = "100-1-1", Die = 101, Required = 2, LengthMm = 2999, DoubleLength = true, LinearDensity = 1 / 5.998 },
                new ProductionOrder { So = "100-1-2", Die = 101, Required = 1, LengthMm = 6000, LinearDensity = 1 / 6.0 }
            };
            var drawings = new Dictionary<int, ProfileDrawing> { { 101, profile } };
            var rules = new LayoutRules { LayerWidth = 1000, MaxBasketWeight = 1000 };
            var empty = new PlanSnapshot { SchemaVersion = 1, Baskets = new List<BasketSnapshot>() };
            var future = new FutureBasketScheduler(rules).Build(orders, drawings, empty, new Dictionary<string, string> { { "100-1", "HCA" } }, DateTime.Now, CancellationToken.None);
            Check(future.UnplannedPieces == 0 && future.Plan.Baskets.Count == 1, "Automatic spacer scheduling lost demand.");
            var basket = future.Plan.Baskets[0];
            Check(basket.LayoutLayers.Count == 1 && Slots(basket.LayoutLayers[0].Spacers) == "1,2,3,6,7,8", "Same-die orders must resolve independently and union their spacer slots.");
            // Both densities display as 0.17 in the old app's two-decimal control.
            Check(Math.Abs(basket.WeightKg - (2.999 * 0.17 * 2 + 6.0 * 0.17 + 6 * 2.6)) < 1e-8, "Automatic spacer union must contribute once per layer to basket weight, using legacy density precision.");
            Check(!profile.Spacers.Any(value => value), "Planning must not save automatic spacers on the shared die.");
            var recorded = NestedRecordedLayout.Build(new[] { new RecordedLayer { Basket = 1, Layer = 1, So = "100-1-1", Die = 101, Quantity = 1, LengthMm = 4110, LinearDensity = 1 } }, DateTime.Now, drawings, rules);
            Check(Slots(recorded.Baskets[0].LayoutLayers[0].Spacers) == "2,4,5,7", "Recorded reconstruction must apply the same automatic selection.");
            rules.MaxBasketWeight = 5;
            future = new FutureBasketScheduler(rules).Build(orders, drawings, empty, new Dictionary<string, string>(), DateTime.Now, CancellationToken.None);
            Check(future.Plan.Baskets.Count == 0 && future.UnplannedPieces == 3, "Automatic spacer weight must block an overweight first placement.");
        }
    }
}
