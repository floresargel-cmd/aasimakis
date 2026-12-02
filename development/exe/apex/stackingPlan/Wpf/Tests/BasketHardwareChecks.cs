using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;

namespace ApexStackPlan.Wpf
{
    internal static class BasketHardwareChecks
    {
        private static void Check(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidDataException(message);
            }
        }
        internal static void Verify()
        {
            var testBasket = new BasketSnapshot
            {
                IsPlanned = true,
                PlanSequence = 1,
                LayoutRules = new LayoutRules(),
                Profiles = new System.Collections.Generic.List<ProfileSnapshot> {
                new ProfileSnapshot { So = "100-1-1", Die = 1, Layer = 1, Quantity = 10, DrawnPieces = 10, UnitWeightKg = 3.89 },
                new ProfileSnapshot { So = "200-1-1", Die = 2, Layer = 2, Quantity = 10, DrawnPieces = 10, UnitWeightKg = 3.89 }
            }
            };
            var testPlan = new PlanSnapshot { Baskets = new System.Collections.Generic.List<BasketSnapshot> { testBasket } };
            BasketDisplayLabels.Attach(testPlan, new[] {
                new RecordedLayer { So = "100-1-1", Die = 1, Basket = 115, Layer = 1, Quantity = 10 },
                new RecordedLayer { So = "200-1-1", Die = 2, Basket = 115, Layer = 1, Quantity = 24 }
            });
            var equal = BasketDisplayLabels.ForLayer(testBasket, 1);
            var mismatch = BasketDisplayLabels.ForLayer(testBasket, 2);
            Check(equal.Quantity.Contains("(10)") && mismatch.Quantity.Contains("(24)") && mismatch.Weight.StartsWith("(")
                && mismatch.Weight.Contains((24 * 3.89).ToString("N1")), "Recorded quantity/weight parentheses must survive equal counts and SO layer-number resets.");
            Check(testBasket.DrawingTitle == "Basket 115", "The physical basket number must appear in the drawing.");
            testBasket.PlanSequence = 2;
            Check(!BasketDisplayLabels.ForLayer(testBasket, 2).Quantity.Contains("("), "Later future baskets must not reuse first-basket recorded quantities.");
            var hardware = BasketHardwareDrawing.Outline;
            // Measured from the 252 model-space LINE entities in the original
            // DXF (its HEADER extents are stale and must not control placement).
            var bounds = hardware.Bounds;
            Check(Math.Abs(bounds.Left + 733.1) < 0.001 && Math.Abs(bounds.Right - 733.1) < 0.001
                && Math.Abs(bounds.Top) < 0.001 && Math.Abs(bounds.Bottom - 889.641016) < 0.001,
                "Basket hardware bounds differ from the original DXF coordinate system: " + bounds);
            var contents = ((GeometryGroup)((GeometryGroup)hardware).Children[0]).Children;
            Check(contents.Count == 252, "The bundled basket must retain all 252 original hardware lines.");
            foreach (var line in contents)
            {
                Check(line is LineGeometry, "Unexpected basket hardware entity.");
            }

            Check(hardware.IsFrozen && ReferenceEquals(hardware, BasketHardwareDrawing.Outline), "Hardware must be cached and immutable across basket refreshes.");
            const string shifted = "0\nSECTION\n2\nENTITIES\n0\nLINE\n10\n-20\n20\n40\n11\n0\n21\n70\n0\nENDSEC\n0\nEOF\n";
            Geometry frame, profile;
            using (var reader = new StringReader(shifted))
            {
                frame = DxfProfileStore.Read(reader, 0, CancellationToken.None, false, 20, false);
            }

            using (var reader = new StringReader(shifted))
            {
                profile = DxfProfileStore.Read(reader, 0, CancellationToken.None, false, 20, true);
            }

            Check(frame.Bounds == new Rect(-20, 0, 20, 30) && profile.Bounds == new Rect(0, 0, 20, 30),
                "Hardware must preserve X and zero Y without changing profile normalization.");
        }
    }
}
