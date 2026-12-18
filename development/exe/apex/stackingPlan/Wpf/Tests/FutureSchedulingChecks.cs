using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ApexStackPlan.Wpf
{
    internal static class FutureSchedulingChecks
    {
        private static void Check(bool value, string message)
        {
            if (!value)
            {
                throw new InvalidDataException(message);
            }
        }
        private static ProductionOrder Order(string so, int quantity, double density = 15)
        {
            return new ProductionOrder { So = so, Die = 101, Required = quantity, LengthMm = 1000, LinearDensity = density, TemperType = 1 };
        }
        private static PlanSnapshot Empty()
        {
            return new PlanSnapshot { SchemaVersion = 1, Baskets = new List<BasketSnapshot>() };
        }
        private static FutureSchedule Build(LayoutRules rules, ProfileDrawing profile, ProductionOrder[] orders, Dictionary<string, string> routes = null, PlanSnapshot recorded = null)
        {
            if (routes == null)
            {
                routes = orders.Select(order => DetackerRouting.ItemKey(order.So)).Distinct().ToDictionary(key => key, key => "HCA");
            }

            return new FutureBasketScheduler(rules).Build(orders, new Dictionary<int, ProfileDrawing> { { 101, profile } }, recorded ?? Empty(), routes, DateTime.Now, CancellationToken.None);
        }
        internal static void Verify()
        {
            VerifyRecordedWidthOverflow();
            VerifyRecordedPartialLayers(4);
            VerifyRecordedPartialLayers(6);
            VerifyRemaining83Pieces();
            // Basket 115: same raw SQL REAL values and physical counts as the
            // legacy screenshot. Qt calculates from the two-decimal widget value.
            double density2789 = (double)(float)0.2594, density3233 = (double)(float)0.529;
            double legacyWeight = 150 * (0.001 * 6502 * 0.26) + 5 * (0.001 * 7341 * 0.53 * 2) + 17 * 2.6;
            double migratedWeight = 150 * FutureBasketScheduler.PieceWeight(6502, density2789, false)
                + 5 * FutureBasketScheduler.PieceWeight(7341, density3233, true) + 17 * 2.6;
            Check(Math.Abs(migratedWeight - legacyWeight) < 1e-9 && migratedWeight.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) == "336.7",
                "Basket 115 must use the legacy two-decimal die weight for its total, not raw SQL density.");
            Check(Math.Abs(FutureBasketScheduler.PieceWeight(1000, 0.104, false) - 0.1) < 1e-9
                && FutureBasketScheduler.PieceWeight(1000, 0, false) == 0, "Legacy density precision must preserve unknown metadata validation.");
            var profile = LayoutChecks.Profile(new[] { new Point(0, 0), new Point(20, 0), new Point(20, 10), new Point(0, 10) });
            var boundaryOrder = Order("900-1-1", 2, density2789);
            var boundary = Build(new LayoutRules { LayerWidth = 100, MaxBasketWeight = 0.5199, SpacerWeight = 0, MaxBaskets = 1 }, profile, new[] { boundaryOrder });
            Check(boundaryOrder.FuturePlanned == 1 && boundary.UnplannedPieces == 1 && Math.Abs(boundary.Plan.Baskets[0].WeightKg - 0.26) < 1e-9,
                "Weight limits must use the same rounded die weight as the displayed legacy basket total.");
            profile.Spacers[0] = true;
            profile.Spacers[1] = true;
            var rules = new LayoutRules { LayerWidth = 100, MaxBasketWeight = 100, SpacerWeight = 2.6, MaxBaskets = 20 };
            var order = Order("100-1-1", 5);
            var result = Build(rules, profile, new[] { order });
            Check(result.Plan.Baskets.Count == 1 && order.FuturePlanned == 5 && result.UnplannedPieces == 0, "Legacy five-piece weight fixture differs.");
            Check(Math.Abs(result.Plan.Baskets[0].WeightKg - 85.4) < 1e-8, "Spacer weight must be counted once per populated layer.");
            Check(result.Plan.Baskets[0].LoadedWeightKg == 0 && result.Plan.Baskets[0].Summary.Contains("Total incl. planned"),
                "An entirely future basket must show zero loaded weight separately from its planned total.");
            var partial = new BasketSnapshot
            {
                IsPlanned = true, LayoutRules = rules, LoadedSpacerCount = 2, WeightKg = 100,
                Profiles = new List<ProfileSnapshot> {
                    new ProfileSnapshot { IsRecorded = true, So = "100-1-1", Die = 101, Layer = 1, Quantity = 1, DrawnPieces = 8, PhysicalMultiplicity = 4, UnitWeightKg = 12 },
                    new ProfileSnapshot { IsRecorded = true, So = "100-1-1", Die = 101, Layer = 1, Quantity = 2, DrawnPieces = 4, PhysicalMultiplicity = 4, UnitWeightKg = 12 },
                    new ProfileSnapshot { Layer = 2, Quantity = 20, UnitWeightKg = 99 } }
            };
            Check(Math.Abs(partial.LoadedWeightKg.Value - 17.2) < 1e-8 && partial.WeightKg == 100,
                "Loaded weight must use recorded quantities, round physical multiplicity/Double once per group, and exclude planned profiles/spacers.");
            partial.SavedHardware = new List<BasketLayerSettings> {
                new BasketLayerSettings { Layer = 1, Sp1 = true }, new BasketLayerSettings { Layer = 2, Sp1 = true, Sp2 = true } };
            Check(Math.Abs(partial.LoadedWeightKg.Value - 14.6) < 1e-8, "Saved spacers must override inferred spacers only for loaded layers.");
            partial.Profiles[0].UnitWeightKg = 0;
            Check(!partial.LoadedWeightKg.HasValue && partial.Summary.Contains("loaded unavailable"), "Missing recorded weight metadata must not appear as zero loaded weight.");
            var recordedWeight = NestedRecordedLayout.Build(new[] {
                new RecordedLayer { Basket = 64, So = "100-1-1", Die = 101, Layer = 1, Quantity = 3, LengthMm = 1000, LinearDensity = 15 }
            }, DateTime.Now, new Dictionary<int, ProfileDrawing> { { 101, profile } }, rules).Baskets.Single();
            double expectedLoaded = 45 + recordedWeight.LayoutLayers.Sum(placement => placement.Spacers.Count(value => value)) * rules.SpacerWeight;
            Check(Math.Abs(recordedWeight.WeightKg - expectedLoaded) < 1e-8 && Math.Abs(recordedWeight.LoadedWeightKg.Value - expectedLoaded) < 1e-8
                && recordedWeight.Summary.Contains("Calc. loaded " + expectedLoaded.ToString("N1") + " kg")
                && recordedWeight.Summary.Contains("3 recorded pieces"),
                "Recorded capacity outlines must not inflate either recorded basket weight or its header.");
            recordedWeight.Profiles[0].UnitWeightKg = 0;
            Check(recordedWeight.Summary.Contains("Calc. loaded unavailable"), "Recorded basket summaries must identify unavailable loaded weight.");
            Check(result.Plan.Baskets[0].MaxProfileLengthMm == 1000 && result.Plan.Baskets[0].Summary.Contains("1000.0 mm max"), "Scheduled profile length did not reach the basket summary.");
            var lengthBasket = new BasketSnapshot
            {
                LayoutRules = rules,
                IsPlanned = true,
                Profiles = new List<ProfileSnapshot> {
                new ProfileSnapshot { LengthMm = 6502, Quantity = 2, DrawnPieces = 2 },
                new ProfileSnapshot { LengthMm = 7341, Quantity = 2, DrawnPieces = 2, PhysicalMultiplicity = 2 },
                new ProfileSnapshot { LengthMm = 9000, Quantity = 1, DrawnPieces = 0 } }
            };
            Check(lengthBasket.MaxProfileLengthMm == 7341 && lengthBasket.Summary.Contains("7341.0 mm max"), "Maximum length must use placed cut lengths, without doubling or counting unplaced profiles.");
            Check(new BasketSnapshot { Profiles = new List<ProfileSnapshot>() }.MaxProfileLengthMm == 0, "An empty basket must not invent a maximum length.");
            Check(result.Plan.Baskets[0].LayoutLayers.Count == 2, "Weight/width fallback must advance to a second layer.");
            order = Order("100-1-1", 10);
            result = Build(rules, profile, new[] { order });
            Check(result.Plan.Baskets.Count == 2 && order.FuturePlanned == 10 && result.UnplannedPieces == 0, "Partial layers must not leave schedulable remaining pieces unplanned.");
            Check(result.Plan.Baskets.All(basket => basket.WeightKg <= rules.MaxBasketWeight + 1e-8), "A future basket exceeds the configured weight limit.");
            rules.MaxBaskets = 1;
            order = Order("100-1-1", 10);
            result = Build(rules, profile, new[] { order });
            Check(result.Plan.Baskets.Count == 1 && order.FuturePlanned == 5 && result.UnplannedPieces == 5, "Basket-count truncation must retain unscheduled demand.");
            rules.MaxBaskets = 20;
            order = Order("100-1-1", 6);
            order.DoubleLength = true;
            result = Build(rules, profile, new[] { order });
            Check(order.FuturePlanned == 6 && Math.Abs(result.Plan.Baskets[0].WeightKg - 95.2) < 1e-8, "Double length must affect both unit weight and piece conversion.");
            order = Order("100-1-1", 5);
            order.DoubleLength = true;
            result = Build(rules, profile, new[] { order });
            Check(order.FuturePlanned == 5 && result.UnplannedPieces == 0
                && result.Plan.Baskets.SelectMany(b => b.Profiles).Sum(p => p.Quantity) == 5
                && Math.Abs(result.Plan.Baskets[0].WeightKg - 95.2) < 1e-8,
                "Physical rounding must reserve full placement weight without inflating the remaining production quantity.");
            order = Order("100-1-1", 10);
            order.Stacked = 5;
            result = Build(rules, profile, new[] { order });
            Check(order.FuturePlanned == 5, "Already stacked pieces must not be planned again.");
            order = Order("100-1-1", 1, 101);
            result = Build(rules, profile, new[] { order });
            Check(result.Plan.Baskets.Count == 0 && result.UnplannedPieces == 1, "An overweight profile must block scheduling without phantom baskets.");
            order = Order("100-1-1", 1, 0);
            result = Build(rules, profile, new[] { order });
            Check(result.UnplannedPieces == 1 && result.Notice.Contains("linear density"), "Missing weight metadata must block scheduling visibly.");
            var first = Order("100-1-1", 1, 1);
            var second = Order("200-1-1", 1, 1);
            second.OnNextBasket = true;
            result = Build(rules, profile, new[] { first, second });
            Check(result.Plan.Baskets.Count == 2, "Different SOs must honor the next-basket flag.");
            second = Order("100-2-1", 1, 1);
            second.OnNextBasket = true;
            result = Build(rules, profile, new[] { first, second });
            Check(result.Plan.Baskets.Count == 1, "Same-base SO items must retain the legacy next-basket exemption.");
            second = Order("200-1-1", 1, 1);
            second.TemperType = 2;
            result = Build(rules, profile, new[] { first, second });
            Check(result.Plan.Baskets.Count == 2, "Different temper groups must start another basket.");
            second = Order("100-2-1", 1, 1);
            result = Build(rules, profile, new[] { first, second }, new Dictionary<string, string> { { "100-1", "HCA" }, { "100-2", "HCB" } });
            Check(result.Plan.Baskets.Count == 2, "Different destinations must split even within one SO.");
            result = Build(rules, profile, new[] { first, second }, new Dictionary<string, string>());
            Check(result.Plan.Baskets.Count == 2, "Unknown destinations may not combine different SO items.");
            second = Order("100-1-2", 1, 1);
            second.OnNextLayer = true;
            result = Build(rules, profile, new[] { first, second });
            Check(result.Plan.Baskets.Count == 1 && result.Plan.Baskets[0].LayoutLayers.Count == 2 && result.Plan.Baskets[0].LayoutLayers[1].Comb == 0,
                "An explicit next-layer request must preserve the legacy non-forced-support comb rule.");
            var engine = new LegacyLayoutEngine(rules);
            var layer = engine.CreateLayer(1, profile, null);
            var placed = engine.AddProfiles(layer, 101, profile, 1);
            layer.ProfileWeightKg = 15;
            var seed = new BasketSnapshot
            {
                Number = 77,
                WeightAvailable = true,
                LayoutLayers = new List<LayerPlacement> { layer },
                Profiles = new List<ProfileSnapshot> { new ProfileSnapshot { So = "100-1-1", Die = 101, Quantity = 1, DrawnPieces = 1, IsRecorded = true, IsProfileOutline = true,
                    Layer = 1, UnitWeightKg = 15, Outline = placed.Outline, KnownBounds = placed.Bounds, Color = "#4183CB" } }
            };
            var recorded = Empty();
            recorded.Baskets.Add(seed);
            order = Order("100-1-1", 5);
            order.Stacked = 1;
            result = Build(rules, profile, new[] { order }, null, recorded);
            Check(result.Plan.Baskets[0].SourceBasketId == 77 && order.FuturePlanned == 4 && result.UnplannedPieces == 0, "Current-basket continuation differs from the legacy remainder pass.");
            Check(layer.Count == 1 && Math.Abs(layer.ProfileWeightKg - 15) < 1e-8, "Scheduling may not mutate recorded basket state.");
            Check(Math.Abs(result.Plan.Baskets[0].LoadedWeightKg.Value - 20.2) < 1e-8
                && result.Plan.Baskets[0].WeightKg > result.Plan.Baskets[0].LoadedWeightKg.Value,
                "Continuing a current basket must retain loaded spacer weight separately from additions to its plan.");
            // Qt checks the first order's next-basket flag before loading live
            // layers, while its basket is empty. WPF must continue that load too.
            order.OnNextBasket = true;
            result = Build(rules, profile, new[] { order }, null, recorded);
            Check(result.Plan.Baskets.Count == 1 && result.Plan.Baskets[0].SourceBasketId == 77
                && result.Plan.Baskets[0].Profiles.Where(value => !value.IsRecorded).Sum(value => value.Quantity) == 4
                && order.FuturePlanned == 4 && result.UnplannedPieces == 0,
                "The first order's next-basket flag must not split new production from its recorded basket.");
            order.OnNextLayer = true;
            result = Build(rules, profile, new[] { order }, null, recorded);
            Check(result.Plan.Baskets.Count == 1 && result.Plan.Baskets[0].SourceBasketId == 77
                && result.Plan.Baskets[0].Profiles.Any(value => !value.IsRecorded && value.Layer == 2)
                && order.FuturePlanned > 0,
                "Combined next-basket and next-layer flags must continue the current basket on a new layer.");
            second = Order("200-1-1", 1, 1);
            second.OnNextBasket = true;
            result = Build(rules, profile, new[] { order, second }, null, recorded);
            Check(result.Plan.Baskets.Count == 2 && result.Plan.Baskets[0].SourceBasketId == 77
                && result.Plan.Baskets[0].Profiles.Any(value => !value.IsRecorded && value.So == order.So)
                && result.Plan.Baskets[1].Profiles.Any(value => !value.IsRecorded && value.So == second.So),
                "A later different SO must still honor its next-basket flag after current-basket continuation.");
            Check(layer.Count == 1 && Math.Abs(layer.ProfileWeightKg - 15) < 1e-8,
                "Next-basket continuation may not mutate recorded basket state.");
            Check(DetackerRouting.Destination("paint", "", "000") == "HCB" && DetackerRouting.Destination("", "", "000") == "HCA"
                && DetackerRouting.Destination("", "", null) == "Unknown", "Destination forecasting differs from the legacy rule.");
        }

        private static void VerifyRecordedPartialLayers(int layerCount)
        {
            // Basket 120: four real layers of 13. Filling earlier layers for a
            // preview used to exhaust 1,750 kg and suppress the fourth layer.
            var profile = LayoutChecks.Profile(new[] { new Point(0, 0), new Point(20, 0), new Point(20, 82.55), new Point(0, 82.55) });
            var rules = new LayoutRules { LayerWidth = 1045, MaxBasketWeight = 1750 };
            var drawings = new Dictionary<int, ProfileDrawing> { { 5016, profile } };
            var rows = Enumerable.Range(1, layerCount).Select(layer => new RecordedLayer {
                Basket = 120, Layer = layer, So = "97637-2-1", Die = 5016,
                Quantity = 13, LengthMm = 7620, LinearDensity = 1.76
            }).ToList();
            var order = new ProductionOrder { Id = 1, So = "97637-2-1", Die = 5016,
                Required = 200, Stacked = 13 * layerCount, LengthMm = 7620, LinearDensity = 1.76 };
            var recorded = NestedRecordedLayout.Build(rows, DateTime.Now, drawings, rules);
            var preview = recorded.Baskets.Single();
            LegacyDrawingColors.Apply(recorded, new[] { order });
            double expectedWeight = 13 * layerCount * FutureBasketScheduler.PieceWeight(7620, 1.76, false)
                + preview.LayoutLayers.Sum(layer => layer.Spacers.Count(value => value)) * rules.SpacerWeight;
            Check(preview.Profiles.Count == layerCount && preview.Profiles.All(p => p.Quantity == 13 && p.DrawnPieces == 52 && !p.LivePlacementFailed)
                && string.IsNullOrEmpty(preview.LayoutNotice) && Math.Abs(preview.WeightKg - expectedWeight) < 1e-8,
                "All four recorded layers must survive capacity preview without phantom weight or a false placement failure.");
            Check(preview.Profiles.All(p => p.ColorRuns.Where(run => run.Color == "#006400").Sum(run => run.PhysicalCount) == 13)
                && Enumerable.Range(1, layerCount).All(layer => BasketDisplayLabels.ForLayer(preview, layer).Quantity == "52 (13)"),
                "Recorded basket 120 must color all 13 actual profiles on each capacity-preview layer.");

            var seed = NestedRecordedLayout.Build(rows, DateTime.Now, drawings, rules, fillToCapacity: false);
            Check(seed.Baskets.Single().Profiles.All(p => p.PhysicalProfileCount == 13 && p.DrawnPieces == 13),
                "The scheduling seed must occupy only the space of recorded pieces.");
            Check(seed.Baskets.Single().LayoutLayers.All(layer => layer.Comb == 0 && layer.Notice == null)
                && seed.Baskets.Single().LayoutLayers.Select(layer => layer.BaseHeight).SequenceEqual(preview.LayoutLayers.Select(layer => layer.BaseHeight)),
                "Actual partial-layer reconstruction must not invent support combs and falsely exceed the basket height.");
            var result = new FutureBasketScheduler(rules).Build(new[] { order }, drawings, seed,
                new Dictionary<string, string> { { "97637-2", "HCA" } }, DateTime.Now, CancellationToken.None);
            var current = result.Plan.Baskets.First();
            BasketDisplayLabels.Attach(result.Plan, rows.Where(row => row.Basket == current.SourceBasketId));
            LegacyDrawingColors.Apply(result.Plan, new[] { order });
            Check(current.SourceBasketId == 120 && current.DrawingTitle == "Basket 120"
                && current.Profiles.Where(p => p.IsRecorded).Sum(p => p.Quantity) == 13 * layerCount
                && result.Plan.Baskets.SelectMany(b => b.Profiles).Any(p => !p.IsRecorded)
                && Math.Abs(current.LoadedWeightKg.Value - expectedWeight) < 1e-8
                && result.Plan.Baskets.All(b => b.WeightKg <= rules.MaxBasketWeight)
                && !result.Notice.Contains("cannot be continued"),
                "Basket 120 must retain its actual load and keep future production separate from reference gaps within the real weight budget.");
            Check(Enumerable.Range(1, layerCount).All(layer => current.Profiles.Where(p => p.Layer == layer)
                .SelectMany(p => p.ColorRuns).Where(run => run.Color == (current.Profiles.Any(p => !p.IsRecorded && p.Layer == layer) ? "#006400" : "#CCAA00"))
                .Sum(run => run.PhysicalCount) == 13),
                "The continued basket must color each layer's actual 13 pieces independently of planned additions.");
            Check(!LiveOperatorAlerts.Build(new LiveProductionData { Orders = new List<ProductionOrder> { order },
                RecordedBaskets = recorded, Future = result }).Any(alert => alert.Key.StartsWith("layout/capacity/")),
                "Basket 120 must not emit a false live space exceeded alert.");

            current.UseRecordedPieceColors = true;
            LegacyDrawingColors.Apply(result.Plan, new[] { order });
            Check(current.Profiles.SelectMany(p => p.ColorRuns).Where(run => run.Color == "#006400").Sum(run => run.PhysicalCount) == 13 * layerCount
                && current.Profiles.SelectMany(p => p.ColorRuns).Where(run => run.Color == "#1D8BD1").Sum(run => run.PhysicalCount)
                    == current.Profiles.Where(p => !p.IsRecorded).Sum(p => p.DrawnPieces),
                "Every green outline must be recorded and every blue outline must be a scheduled addition, with no unused capacity outlines.");
            var actual = seed.Baskets.Single();
            actual.UseRecordedPieceColors = true;
            LegacyDrawingColors.Apply(seed, new[] { order });
            Check(actual.Profiles.Count == layerCount && actual.Profiles.All(p => p.DrawnPieces == 13
                && p.ColorRuns.All(run => run.Color == "#006400")),
                "Previously recorded basket must draw every actual layer without planned capacity outlines.");
            var visual = new BasketDrawing { Basket = current };
            visual.Measure(new Size(900, 650));
            visual.Arrange(new Rect(0, 0, 900, 650));
            new RenderTargetBitmap(900, 650, 96, 96, PixelFormats.Pbgra32).Render(visual);
            Check(ReferenceEquals(visual.Basket, current)
                && visual.LayerAnnotations.Count == current.Profiles.Select(p => p.Layer).Distinct().Count(),
                "Stacking-plan rendering must include every scheduled layer, including layers above the recorded load.");
            visual.Basket = actual;
            visual.Measure(new Size(900, 650));
            visual.Arrange(new Rect(0, 0, 900, 650));
            visual.UpdateLayout();
            new RenderTargetBitmap(900, 650, 96, 96, PixelFormats.Pbgra32).Render(visual);
            Check(visual.LayerAnnotations.Count == layerCount && visual.LayerAnnotations.All(label => label.QuantityText.Contains("13 (13)")),
                "Switching to recorded view must restore all actual layer annotations.");

            rules.MaxBasketWeight = 500;
            var overweight = NestedRecordedLayout.Build(rows, DateTime.Now, drawings, rules, fillToCapacity: false).Baskets.Single();
            Check(overweight.Profiles.All(p => p.DrawnPieces == 13 && !p.LivePlacementFailed)
                && BasketWeightWarning.IsOverweight(overweight),
                "A real overweight load must stay visible and retain its separate weight warning.");
        }

        private static void VerifyRemaining83Pieces()
        {
            var profile = LayoutChecks.Profile(new[] { new Point(0, 0), new Point(20, 0), new Point(20, 82.55), new Point(0, 82.55) });
            var rules = new LayoutRules { LayerWidth = 1045, MaxBasketWeight = 1750 };
            var rows = Enumerable.Range(1, 3).Select(layer => new RecordedLayer {
                Basket = 70, Layer = layer, So = "97637-2-1", Die = 5016, Quantity = 13,
                LengthMm = 7620, LinearDensity = 1.76
            }).ToList();
            var drawings = new Dictionary<int, ProfileDrawing> { { 5016, profile } };
            var recorded = NestedRecordedLayout.Build(rows, DateTime.Now, drawings, rules, fillToCapacity: false);
            var order = new ProductionOrder { Id = 1, So = "97637-2-1", Die = 5016, Required = 200,
                Stacked = 117, LengthMm = 7620, LinearDensity = 1.76 };
            var routes = new Dictionary<string, string> { { "97637-2", "HCA" } };
            var result = new FutureBasketScheduler(rules).Build(new[] { order }, drawings, recorded, routes, DateTime.Now, CancellationToken.None);
            var current = result.Plan.Baskets.Single();
            current.UseRecordedPieceColors = true;
            BasketDisplayLabels.Attach(result.Plan, rows);
            LegacyDrawingColors.Apply(result.Plan, new[] { order });
            Check(order.FuturePlanned == 83 && result.UnplannedPieces == 0 && current.SourceBasketId == 70
                && current.Profiles.Where(p => !p.IsRecorded && p.Layer == 4).Sum(p => p.Quantity) == 52
                && current.Profiles.Where(p => !p.IsRecorded && p.Layer == 5).Sum(p => p.Quantity) == 31
                && order.PlannedLocations == "Current basket 70: L4 +52, L5 +31 pcs",
                "The full remaining 83 pieces must be placed on separate future layers, excluding the lower blue gaps.");
            Check(current.CapacityReferences.Sum(reference => reference.Pieces) == 117
                && current.Profiles.SelectMany(p => p.ColorRuns).Where(run => run.Color == "#006400").Sum(run => run.PhysicalCount) == 39
                && current.Profiles.SelectMany(p => p.ColorRuns).Where(run => run.Color == "#1D8BD1").Sum(run => run.PhysicalCount) == 83
                && current.Profiles.Sum(p => p.Quantity) == 122
                && recorded.Baskets.Single().Profiles.Sum(p => p.Quantity) == 39
                && recorded.Baskets.Single().LayoutLayers.All(layer => layer.Count == 13),
                "The 117 reference gap pieces must not enter the 83 planned pieces, actual load or recorded history.");
            var visual = new BasketDrawing { Basket = current };
            visual.Measure(new Size(900, 650));
            visual.Arrange(new Rect(0, 0, 900, 650));
            new RenderTargetBitmap(900, 650, 96, 96, PixelFormats.Pbgra32).Render(visual);
            Check(visual.LayerAnnotations.Count == 5
                && visual.LayerAnnotations.Any(label => label.Layer == 1 && label.QuantityText.Contains("52 (13)"))
                && visual.LayerAnnotations.Any(label => label.Layer == 5 && label.QuantityText.Contains("31 pcs")),
                "Recorded rows must show full reference capacity while separate future rows show the complete remaining quantity.");
            var referenceBounds = current.CapacityReferences[0].Bounds;
            var referenceCenter = new Point(referenceBounds.X + referenceBounds.Width / 2, referenceBounds.Y + referenceBounds.Height / 2);
            Check(visual.ProfileAt(visual.ViewTransform.Transform(referenceCenter)) == null,
                "A reference gap must not be selectable as a recorded or planned production profile.");

            rows.Add(new RecordedLayer { Basket = 70, Layer = 4, So = order.So, Die = order.Die,
                Quantity = 10, LengthMm = 7620, LinearDensity = 1.76 });
            recorded = NestedRecordedLayout.Build(rows, DateTime.Now, drawings, rules, fillToCapacity: false);
            order.Stacked = 127;
            result = new FutureBasketScheduler(rules).Build(new[] { order }, drawings, recorded, routes, DateTime.Now, CancellationToken.None);
            current = result.Plan.Baskets.Single();
            Check(order.FuturePlanned == 73 && result.UnplannedPieces == 0
                && current.CapacityReferences.Sum(reference => reference.Pieces) == 159
                && current.Profiles.Where(p => !p.IsRecorded && p.Layer == 5).Sum(p => p.Quantity) == 52
                && current.Profiles.Where(p => !p.IsRecorded && p.Layer == 6).Sum(p => p.Quantity) == 21
                && current.Profiles.Where(p => !p.IsRecorded).All(p => p.Layer > 4)
                && recorded.Baskets.Single().Profiles.Sum(p => p.Quantity) == 49,
                "The full remaining 73 must occupy future layers 5/6; the 159 blue gap references must remain excluded.");

            double loaded = recorded.Baskets.Single().WeightKg;
            rules.MaxBasketWeight = loaded + 5 * FutureBasketScheduler.PieceWeight(7620, 1.76, false) + 4 * rules.SpacerWeight + 0.001;
            result = new FutureBasketScheduler(rules).Build(new[] { order }, drawings, recorded, routes, DateTime.Now, CancellationToken.None);
            current = result.Plan.Baskets.First();
            Check(current.Profiles.Where(p => !p.IsRecorded).Sum(p => p.Quantity) == 5
                && result.Plan.Baskets.SelectMany(b => b.Profiles).Where(p => !p.IsRecorded).Sum(p => p.Quantity) == 73
                && result.Plan.Baskets.All(b => b.WeightKg <= rules.MaxBasketWeight + 1e-7)
                && recorded.Baskets.Single().WeightKg == loaded,
                "Reference gaps must not consume weight, and future pieces must spill to later baskets without being lost or duplicated.");
        }
        private static void VerifyRecordedWidthOverflow()
        {
            var profile = LayoutChecks.Profile(new[] { new Point(0, 0), new Point(20, 0), new Point(20, 10), new Point(0, 10) });
            var rules = new LayoutRules { LayerWidth = 321, SpacerWeight = 0, MaxBasketWeight = 1000 };
            var rows = Enumerable.Range(1, 5).Select(layer => new RecordedLayer {
                Basket = 43, Layer = layer, So = "100-1-1", Die = 101,
                Quantity = layer == 1 ? 20 : 16, LengthMm = 1000, LinearDensity = 1
            }).ToList();
            var drawings = new Dictionary<int, ProfileDrawing> { { 101, profile } };
            var recorded = NestedRecordedLayout.Build(rows, DateTime.Now, drawings, rules);
            var seed = recorded.Baskets.Single();
            Check(seed.Profiles[0].DrawnPieces == 16 && seed.Profiles[0].Quantity == 20
                && seed.Profiles[0].RecordedWidthOverflow && !string.IsNullOrEmpty(seed.LayoutNotice),
                "An overfilled recorded layer must retain all 20 pieces and a typed width warning while drawing only 16.");
            Check(Math.Abs(seed.WeightKg - 84) < 1e-8 && Math.Abs(seed.LoadedWeightKg.Value - 84) < 1e-8,
                "All 84 recorded pieces, including undrawn excess, must contribute to basket weight.");
            var order = Order("100-1-1", 100, 1);
            order.Stacked = 84; // The repository already includes excess in the stacked total.
            var result = Build(rules, profile, new[] { order }, null, recorded);
            var current = result.Plan.Baskets.Single();
            BasketDisplayLabels.Attach(result.Plan, rows);
            LegacyDrawingColors.Apply(result.Plan, new[] { order });
            var label = BasketDisplayLabels.ForLayer(current, 1);
            Check(current.SourceBasketId == 43 && current.DrawingTitle == "Basket 43"
                && current.Profiles.Where(value => value.IsRecorded).Sum(value => value.Quantity) == 84
                && order.FuturePlanned == 16 && result.UnplannedPieces == 0,
                "The active basket must retain recorded excess and schedule remaining demand exactly once.");
            Check(current.Profiles.Where(value => !value.IsRecorded).All(value => value.Layer > 5)
                && Math.Abs(current.WeightKg - 100) < 1e-8 && Math.Abs(current.LoadedWeightKg.Value - 84) < 1e-8,
                "Future layers must follow recorded layers and include excess weight in their total.");
            Check(label.Quantity == "16 (20)" && label.Color == "#8B0000"
                && current.Profiles.First().ColorRuns.All(run => run.Color == "#8B0000")
                && !result.Notice.Contains("cannot be continued"),
                "Continuing a width mismatch must preserve the red recorded-count warning.");
            Check(seed.LayoutLayers[0].UsedWidth < rules.LayerWidth && Math.Abs(seed.WeightKg - 84) < 1e-8,
                "Planning must not mutate recorded geometry or weight.");

            // Excess weight leaves room for eight, rather than twelve, new pieces.
            rules.MaxBasketWeight = 92;
            result = Build(rules, profile, new[] { order }, null, recorded);
            Check(result.Plan.Baskets[0].SourceBasketId == 43
                && result.Plan.Baskets[0].Profiles.Where(value => !value.IsRecorded).Sum(value => value.Quantity) == 8
                && Math.Abs(result.Plan.Baskets[0].WeightKg - 92) < 1e-8
                && result.Plan.Baskets.Count == 2 && order.FuturePlanned == 16,
                "Undrawn excess must consume weight capacity before future production spills to another basket.");
            rules.MaxBasketWeight = 80;
            result = Build(rules, profile, new[] { order }, null, recorded);
            Check(result.Plan.Baskets[0].SourceBasketId == 43
                && result.Plan.Baskets[0].Profiles.All(value => value.IsRecorded)
                && result.Plan.Baskets.Count == 2,
                "An already overweight recorded basket must remain visible, with new production placed elsewhere.");

            // Rounding is in physical profiles, including multiplicity and Double.
            rules.MaxBasketWeight = 1000;
            profile.Multiplicity = 2;
            rows = new List<RecordedLayer> { new RecordedLayer {
                Basket = 43, Layer = 1, So = "100-1-1", Die = 101, Quantity = 81,
                LengthMm = 1000, LinearDensity = 1, DoubleLength = true
            } };
            recorded = NestedRecordedLayout.Build(rows, DateTime.Now, drawings, rules);
            order = Order("100-1-1", 85, 1);
            order.Stacked = 81;
            order.DoubleLength = true;
            result = Build(rules, profile, new[] { order }, null, recorded);
            current = result.Plan.Baskets.Single();
            Check(current.SourceBasketId == 43 && current.Profiles[0].DrawnPieces == 64
                && current.Profiles[0].Quantity == 81 && order.FuturePlanned == 4
                && Math.Abs(current.LoadedWeightKg.Value - 42) < 1e-8 && Math.Abs(current.WeightKg - 44) < 1e-8
                && current.Profiles.Last().Layer == 2,
                "Undrawn excess must respect physical multiplicity and Double without double-counting remaining demand.");

            // A width warning must not hide unrelated failures.
            var failed = recorded.Baskets.Single();
            failed.LayoutLayers[0].Notice = "No comb remains within the configured limit.";
            result = Build(rules, profile, new[] { order }, null, recorded);
            Check(result.Plan.Baskets.All(basket => basket.SourceBasketId == 0) && result.Notice.Contains("cannot be continued"),
                "Comb/height failures must still block continuation even when a width warning is also present.");
            failed.LayoutLayers[0].Notice = null;
            failed.WeightAvailable = false;
            result = Build(rules, profile, new[] { order }, null, recorded);
            Check(result.Plan.Baskets.All(basket => basket.SourceBasketId == 0) && result.Notice.Contains("cannot be continued"),
                "Unknown recorded weight must still block continuation.");
        }
    }
}
