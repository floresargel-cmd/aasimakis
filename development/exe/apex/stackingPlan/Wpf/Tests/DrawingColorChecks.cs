using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;

namespace ApexStackPlan.Wpf
{
    internal static class DrawingColorChecks
    {
        private static void Check(bool value, string message)
        {
            if (!value)
            {
                throw new InvalidDataException(message);
            }
        }
        private static string[] Colors(BasketSnapshot basket)
        {
            return basket.Profiles.SelectMany(profile => profile.ColorRuns).SelectMany(run => Enumerable.Repeat(run.Color, run.PhysicalCount)).ToArray();
        }
        private static ProfileSnapshot Group(LegacyLayoutEngine engine, LayerPlacement layer, ProfileDrawing drawing, int count, int multiplier = 1, int id = 1, string so = "100-1-1")
        {
            var placed = engine.AddProfiles(layer, 101, drawing, count);
            return new ProfileSnapshot
            {
                So = so,
                Die = 101,
                Layer = 1,
                ProductionId = id,
                Quantity = placed.Drawn * multiplier,
                DrawnPieces = placed.Drawn * multiplier,
                PhysicalProfileCount = placed.Drawn,
                PhysicalMultiplicity = multiplier,
                IsProfileOutline = true,
                Outline = placed.Outline,
                KnownBounds = placed.Bounds,
                Color = "#112233"
            };
        }
        internal static void Verify()
        {
            Check(LegacyDrawingColors.OrderColor(0) == "#1D8BD1" && LegacyDrawingColors.OrderColor(1) == "#8FBC8B"
                && LegacyDrawingColors.OrderColor(26) == "#FF6500" && LegacyDrawingColors.OrderColor(27) == "#000000"
                && LegacyDrawingColors.OrderColor(28) == "#1D8BD1", "The legacy 28-color queue cycle differs.");
            var drawing = LayoutChecks.Profile(new[] { new Point(0, 0), new Point(20, 0), new Point(20, 10), new Point(0, 10) });
            var rules = new LayoutRules { LayerWidth = 500 };
            var engine = new LegacyLayoutEngine(rules);
            var layer = engine.CreateLayer(1, drawing, null);
            var first = Group(engine, layer, drawing, 2);
            var second = Group(engine, layer, drawing, 3);
            var originalOutline = second.Outline;
            var originalBounds = second.DrawingBounds;
            var basket = new BasketSnapshot { IsPlanned = true, PlanSequence = 1, Profiles = new List<ProfileSnapshot> { first, second }, LayoutRules = rules };
            var plan = new PlanSnapshot { Baskets = new List<BasketSnapshot> { basket } };
            var orders = new[] { new ProductionOrder { Id = 1, So = "100-1-1", Die = 101 }, new ProductionOrder { Id = 2, So = "200-1-1", Die = 101 } };
            var reported = new RecordedLayer { Basket = 115, Layer = 1, So = "100-1-1", Die = 101, Quantity = 3 };
            BasketDisplayLabels.Attach(plan, new[] { reported });
            LegacyDrawingColors.Apply(plan, orders);
            Check(Colors(basket).SequenceEqual(new[] { "#006400", "#006400", "#006400", "#1D8BD1", "#1D8BD1" }),
                "Excess profiles must retain original colors, including a split across placement batches.");
            Check(second.ColorRuns.Count == 2 && second.ColorRuns.All(run => run.Outline.IsFrozen && run.Brush.IsFrozen), "Color runs must be immutable and compact.");
            Check(ReferenceEquals(originalOutline, second.Outline) && originalBounds == second.DrawingBounds, "Coloring changed nesting or selection geometry.");
            reported.Quantity = 5;
            LegacyDrawingColors.Apply(plan, orders);
            Check(Colors(basket).All(color => color == "#CCAA00"), "Exact matches must be gold.");
            reported.Quantity = 7;
            LegacyDrawingColors.Apply(plan, orders);
            Check(Colors(basket).All(color => color == "#8B0000"), "A drawn shortfall must be dark red.");
            reported.Quantity = 0;
            LegacyDrawingColors.Apply(plan, orders);
            Check(Colors(basket).All(color => color == "#1D8BD1"), "Zero recorded quantity must retain the order color.");
            first.PhysicalMultiplicity = second.PhysicalMultiplicity = 4;
            first.DrawnPieces = 8;
            second.DrawnPieces = 12;
            reported.Quantity = 5;
            LegacyDrawingColors.Apply(plan, orders);
            Check(Colors(basket).Take(2).All(color => color == "#006400") && Colors(basket).Skip(2).All(color => color == "#1D8BD1"),
                "Multiplicity plus double length must round the recorded physical portion upward.");
            basket.PlanSequence = 2;
            LegacyDrawingColors.Apply(plan, orders);
            Check(Colors(basket).All(color => color == "#1D8BD1"), "Later future baskets must keep their original colors.");
            var other = Group(engine, layer, drawing, 1, 1, 2, "200-1-1");
            basket.Profiles.Add(other);
            LegacyDrawingColors.Apply(plan, orders);
            Check(other.ColorRuns.Single().Color == "#8FBC8B", "Two orders with the same die must use different queue colors.");
            var seed = first.CopyForLayout();
            seed.IsRecorded = true;
            seed.Quantity = 5;
            seed.Color = "#334455";
            var copy = seed.CopyForLayout();
            copy.ProductionId = 0;
            var seeded = new BasketSnapshot { IsPlanned = true, PlanSequence = 1, Profiles = new List<ProfileSnapshot> { copy }, LayoutRules = rules };
            LegacyDrawingColors.Apply(new PlanSnapshot { Baskets = new List<BasketSnapshot> { seeded } }, orders);
            Check(seed.Color == "#334455" && !ReferenceEquals(seed, copy), "Recoloring a seeded basket must not change recorded history objects.");
            foreach (int multiplier in new[] { 1, 2, 3, 4, 6 })
            {
                for (int actual = 0; actual <= 30; actual++)
                {
                    for (int index = 0; index < 8; index++)
                    {
                        long drawn = 8 * multiplier;
                        string expected = actual <= 0 ? "#123456" : drawn == actual ? "#CCAA00" : drawn < actual ? "#8B0000"
                            : index < (int)Math.Ceiling((double)actual / multiplier) ? "#006400" : "#123456";
                        Check(LegacyDrawingColors.ProfileColor("#123456", drawn, actual, index, multiplier) == expected, "Legacy per-profile color boundary differs.");
                    }
                }
            }
        }
    }
}
