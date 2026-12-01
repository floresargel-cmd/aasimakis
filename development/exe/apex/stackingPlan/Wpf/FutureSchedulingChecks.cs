using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;

namespace ApexStackPlan.Wpf
{
    internal static class FutureSchedulingChecks
    {
        private static void Check(bool value, string message) { if (!value) throw new InvalidDataException(message); }
        private static ProductionOrder Order(string so, int quantity, double density = 15)
        { return new ProductionOrder { So = so, Die = 101, Required = quantity, LengthMm = 1000, LinearDensity = density, TemperType = 1 }; }
        private static PlanSnapshot Empty() { return new PlanSnapshot { SchemaVersion = 1, Baskets = new List<BasketSnapshot>() }; }
        private static FutureSchedule Build(LayoutRules rules, ProfileDrawing profile, ProductionOrder[] orders, Dictionary<string, string> routes = null, PlanSnapshot recorded = null)
        {
            if (routes == null) routes = orders.Select(order => DetackerRouting.ItemKey(order.So)).Distinct().ToDictionary(key => key, key => "HCA");
            return new FutureBasketScheduler(rules).Build(orders, new Dictionary<int, ProfileDrawing> { { 101, profile } }, recorded ?? Empty(), routes, DateTime.Now, CancellationToken.None);
        }
        internal static void Verify()
        {
            var profile = LayoutChecks.Profile(new[] { new Point(0, 0), new Point(20, 0), new Point(20, 10), new Point(0, 10) });
            profile.Spacers[0] = true; profile.Spacers[1] = true;
            var rules = new LayoutRules { LayerWidth = 100, MaxBasketWeight = 100, SpacerWeight = 2.6, MaxBaskets = 20 };
            var order = Order("100-1-1", 5);
            var result = Build(rules, profile, new[] { order });
            Check(result.Plan.Baskets.Count == 1 && order.FuturePlanned == 5 && result.UnplannedPieces == 0, "Legacy five-piece weight fixture differs.");
            Check(Math.Abs(result.Plan.Baskets[0].WeightKg - 85.4) < 1e-8, "Spacer weight must be counted once per populated layer.");
            Check(result.Plan.Baskets[0].LayoutLayers.Count == 2, "Weight/width fallback must advance to a second layer.");
            order = Order("100-1-1", 10); result = Build(rules, profile, new[] { order });
            Check(result.Plan.Baskets.Count == 2 && order.FuturePlanned == 9 && result.UnplannedPieces == 1, "The legacy partial-remainder behavior must be reported exactly.");
            Check(result.Plan.Baskets.All(basket => basket.WeightKg <= rules.MaxBasketWeight + 1e-8), "A future basket exceeds the configured weight limit.");
            rules.MaxBaskets = 1; order = Order("100-1-1", 10); result = Build(rules, profile, new[] { order });
            Check(result.Plan.Baskets.Count == 1 && order.FuturePlanned == 5 && result.UnplannedPieces == 5, "Basket-count truncation must retain unscheduled demand.");
            rules.MaxBaskets = 20; order = Order("100-1-1", 6); order.DoubleLength = true;
            result = Build(rules, profile, new[] { order });
            Check(order.FuturePlanned == 6 && Math.Abs(result.Plan.Baskets[0].WeightKg - 95.2) < 1e-8, "Double length must affect both unit weight and piece conversion.");
            order = Order("100-1-1", 10); order.Stacked = 5; result = Build(rules, profile, new[] { order });
            Check(order.FuturePlanned == 5, "Already stacked pieces must not be planned again.");
            order = Order("100-1-1", 1, 101); result = Build(rules, profile, new[] { order });
            Check(result.Plan.Baskets.Count == 0 && result.UnplannedPieces == 1, "An overweight profile must block scheduling without phantom baskets.");
            order = Order("100-1-1", 1, 0); result = Build(rules, profile, new[] { order });
            Check(result.UnplannedPieces == 1 && result.Notice.Contains("linear density"), "Missing weight metadata must block scheduling visibly.");
            var first = Order("100-1-1", 1, 1); var second = Order("200-1-1", 1, 1); second.OnNextBasket = true;
            result = Build(rules, profile, new[] { first, second });
            Check(result.Plan.Baskets.Count == 2, "Different SOs must honor the next-basket flag.");
            second = Order("100-2-1", 1, 1); second.OnNextBasket = true;
            result = Build(rules, profile, new[] { first, second });
            Check(result.Plan.Baskets.Count == 1, "Same-base SO items must retain the legacy next-basket exemption.");
            second = Order("200-1-1", 1, 1); second.TemperType = 2;
            result = Build(rules, profile, new[] { first, second });
            Check(result.Plan.Baskets.Count == 2, "Different temper groups must start another basket.");
            second = Order("100-2-1", 1, 1);
            result = Build(rules, profile, new[] { first, second }, new Dictionary<string, string> { { "100-1", "HCA" }, { "100-2", "HCB" } });
            Check(result.Plan.Baskets.Count == 2, "Different destinations must split even within one SO.");
            result = Build(rules, profile, new[] { first, second }, new Dictionary<string, string>());
            Check(result.Plan.Baskets.Count == 2, "Unknown destinations may not combine different SO items.");
            second = Order("100-1-2", 1, 1); second.OnNextLayer = true;
            result = Build(rules, profile, new[] { first, second });
            Check(result.Plan.Baskets.Count == 1 && result.Plan.Baskets[0].LayoutLayers.Count == 2 && result.Plan.Baskets[0].LayoutLayers[1].Comb == 0,
                "An explicit next-layer request must preserve the legacy non-forced-support comb rule.");
            var engine = new LegacyLayoutEngine(rules); var layer = engine.CreateLayer(1, profile, null);
            var placed = engine.AddProfiles(layer, 101, profile, 1); layer.ProfileWeightKg = 15;
            var seed = new BasketSnapshot { Number = 77, WeightAvailable = true, LayoutLayers = new List<LayerPlacement> { layer },
                Profiles = new List<ProfileSnapshot> { new ProfileSnapshot { So = "100-1-1", Die = 101, Quantity = 1, DrawnPieces = 1, IsRecorded = true, IsProfileOutline = true,
                    Layer = 1, Outline = placed.Outline, KnownBounds = placed.Bounds, Color = "#4183CB" } } };
            var recorded = Empty(); recorded.Baskets.Add(seed);
            order = Order("100-1-1", 5); order.Stacked = 1;
            result = Build(rules, profile, new[] { order }, null, recorded);
            Check(result.Plan.Baskets[0].SourceBasketId == 77 && order.FuturePlanned == 3 && result.UnplannedPieces == 1, "Current-basket continuation differs from the legacy remainder pass.");
            Check(layer.Count == 1 && Math.Abs(layer.ProfileWeightKg - 15) < 1e-8, "Scheduling may not mutate recorded basket state.");
            Check(DetackerRouting.Destination("paint", "", "000") == "HCB" && DetackerRouting.Destination("", "", "000") == "HCA"
                && DetackerRouting.Destination("", "", null) == "Unknown", "Destination forecasting differs from the legacy rule.");
        }
    }
}
