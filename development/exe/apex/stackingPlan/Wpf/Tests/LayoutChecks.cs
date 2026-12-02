using System;
using System.IO;
using System.Windows;
using System.Windows.Media;

namespace ApexStackPlan.Wpf
{
    internal static class LayoutChecks
    {
        internal static ProfileDrawing Profile(Point[] vertices, double spacing = 0)
        {
            var shape = new GeometryGroup();
            for (int i = 0; i < vertices.Length; i++)
            {
                shape.Children.Add(new LineGeometry(vertices[i], vertices[(i + 1) % vertices.Length]));
            }

            shape.Freeze();
            return new ProfileDrawing
            {
                Outline = shape,
                ContactGeometry = shape,
                Spacing = spacing,
                SelfOverlap = LegacyLayoutEngine.ContactOverlap(shape, LegacyLayoutEngine.Translate(shape, shape.Bounds.Width, 0))
            };
        }
        private static void Check(bool value, string description)
        {
            if (!value)
            {
                throw new InvalidDataException(description);
            }
        }
        internal static void Verify()
        {
            var rectangle = Profile(new[] { new Point(0, 0), new Point(20, 0), new Point(20, 10), new Point(0, 10) });
            var interlock = Profile(new[] { new Point(0, 0), new Point(10, 0), new Point(30, 20), new Point(20, 20) });
            // Exact independent outputs from Tests/LegacyNestingReference.cpp (Qt).
            Check(Math.Abs(rectangle.SelfOverlap - (-0.0234375)) < 1e-9, "Rectangle contact search differs from the Qt reference.");
            Check(Math.Abs(interlock.SelfOverlap - 19.9912109375) < 1e-9, "Interlocking contact search differs from the Qt reference.");
            var rules = new LayoutRules { LayerWidth = 100 };
            var engine = new LegacyLayoutEngine(rules);
            var first = engine.CreateLayer(1, rectangle, null);
            Check(first.Comb == 0 && Math.Abs(first.BaseHeight - 117.48) < 1e-9, "First spacer layer differs from legacy.");
            engine.AddProfiles(first, 1, rectangle, 1);
            var second = engine.CreateLayer(2, rectangle, first);
            Check(second.Comb == 2 && second.BaseHeight == 167.5, "A layer with insufficient support must move to the next comb.");
            engine.AddProfiles(second, 1, rectangle, 1);
            var third = engine.CreateLayer(3, rectangle, second);
            Check(third.Comb == 3 && third.BaseHeight == 217.5, "Once on combs, subsequent layers must stay on combs.");
            rectangle.InComb = true;
            Check(engine.CreateLayer(1, rectangle, null).Comb == 1, "Saved inComb must select the first available comb.");
            rules.FirstLayerHeight = 117.5;
            Check(engine.CreateLayer(1, rectangle, null).Comb == 2, "A comb at exactly the current height must be skipped.");
            rules.FirstLayerHeight = 117.48;
            rectangle.InComb = false;
            var supported = engine.CreateLayer(1, rectangle, null);
            var placed = engine.AddProfiles(supported, 1, rectangle, 50);
            Check(placed.Drawn == 4, "The legacy contact-search clearance must limit this exact-width layer to four profiles.");
            Check(Math.Abs(placed.Bounds.Width - placed.Outline.Bounds.Width) < 1e-8 && Math.Abs(placed.Bounds.X - placed.Outline.Bounds.X) < 1e-8,
                "Cached placement bounds must match WPF geometry bounds.");
            rectangle.Spacers[3] = true;
            var spacerLayer = engine.CreateLayer(1, rectangle, null);
            engine.AddProfiles(spacerLayer, 1, rectangle, 1);
            Check(spacerLayer.Spacers[3] && !spacerLayer.Spacers[2], "Saved spacer slots must remain unchanged.");
            Check(engine.CreateLayer(2, rectangle, supported).Comb == 0, "A sufficiently supported layer must remain on spacers.");
            Check(engine.AddProfiles(supported, 2, rectangle, 1).Drawn == 0, "Different dies may not share a legacy layer.");
            rules.MaxCombs = 1;
            Check(engine.CreateLayer(3, rectangle, second).Notice != null, "The maximum comb count must be enforced.");
            rules.MaxCombs = 13;
            rules.MaxHeight = 117.48 + 19.2 + 10;
            Check(engine.CreateLayer(1, rectangle, null).Notice != null, "The strict basket height boundary must match legacy.");
            rules.MaxHeight = 750;
            rectangle.Spacing = 2;
            var spaced = engine.CreateLayer(1, rectangle, null);
            Check(engine.AddProfiles(spaced, 1, rectangle, 50).Drawn == 4, "Saved spacing must reduce capacity.");
            var nested = engine.CreateLayer(1, interlock, null);
            Check(engine.AddProfiles(nested, 3, interlock, 50).Drawn > 3, "Nesting must increase capacity beyond bounding-box repetition.");
        }
    }
}
