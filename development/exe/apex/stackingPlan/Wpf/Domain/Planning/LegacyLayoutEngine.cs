using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace ApexStackPlan.Wpf
{
    public sealed class LayoutRules
    {
        public double LayerWidth = 1175;
        public double FirstLayerHeight = 117.48;
        public double SpacerThickness = 19.2;
        public double SpacerWidth = 1350;
        public double MaxHeight = 750;
        public double MinimumSupportPercent = 75;
        public int MaxCombs = 13;
        public double MaxBasketWeight = 1750;
        public double SpacerWeight = 2.6;
        public int MaxBaskets = 8;
        public double[] CombHeights = { 117.5, 167.5, 217.5, 267.5, 317.5, 367.5, 417.5, 467.5, 517.5, 567.5, 617.5, 667.5 };

        public int NextComb(double height)
        {
            for (int i = 0; i < CombHeights.Length; i++)
            {
                if (CombHeights[i] > height)
                {
                    return i + 1;
                }
            }

            return 13;
        }
        public double CombHeight(int comb)
        {
            return comb >= 1 && comb <= 12 ? CombHeights[comb - 1] : CombHeights[11] + 1000;
        }
    }

    public sealed class LayerPlacement
    {
        public int Layer
        {
            get; set;
        }
        public int Comb
        {
            get; set;
        }
        public double BaseHeight
        {
            get; set;
        }
        public double ProfileHeight
        {
            get; set;
        }
        public bool[] Spacers { get; set; } = new bool[8];
        public string Notice
        {
            get; set;
        }
        internal double UsedWidth, FlatSupport, HighestProfile;
        internal int Die, Count;
        internal ProfileDrawing LastProfile;
        internal double LastX, LastY;
        public double ProfileWeightKg
        {
            get; set;
        }
        public double TotalHeight(double thickness)
        {
            return BaseHeight + thickness + ProfileHeight;
        }
        public bool CanSupport(LayoutRules rules)
        {
            return Count == 0 || FlatSupport >= 0.01 * rules.MinimumSupportPercent * rules.LayerWidth;
        }
    }

    public sealed class PlacementResult
    {
        internal bool WidthLimited { get; set; }
        internal bool CalculationSafetyLimit
        {
            get; set;
        }
        public Geometry Outline
        {
            get; set;
        }
        public int Drawn
        {
            get; set;
        }
        public string Notice
        {
            get; set;
        }
        public Rect Bounds
        {
            get; set;
        }
    }

    public sealed class LegacyLayoutEngine
    {
        private readonly LayoutRules rules;
        public LegacyLayoutEngine(LayoutRules rules)
        {
            this.rules = rules;
        }

        // Port of ppG.h::getMinXDistanceOfPaths, including its three-step
        // coarse search, 50 refinements, 0.1 mm stop and zero fallback.
        public static double ContactOverlap(Geometry first, Geometry second)
        {
            bool ignored;
            return ContactOverlap(first, second, out ignored);
        }

        internal static double ContactOverlap(Geometry first, Geometry second, out bool safetyLimit)
        {
            safetyLimit = false;
            var firstLines = Segments(first);
            var secondLines = new SegmentIndex(Segments(second));
            double maxDistance = Math.Max(first.Bounds.Width, second.Bounds.Width);
            double step = 0.5 * Math.Min(first.Bounds.Width, second.Bounds.Width);
            if (step <= 0 || double.IsInfinity(step) || double.IsNaN(step))
            {
                return 0;
            }

            double stepDistance;
            bool found = false;
            int safety = 0;
            for (stepDistance = -1; stepDistance < maxDistance + step + 2; stepDistance += step)
            {
                if (++safety > 3)
                {
                    safetyLimit = true;
                    return 0;
                }
                if (Intersects(firstLines, secondLines, -stepDistance))
                {
                    break;
                }

                found = true;
            }
            if (!found)
            {
                return 0;
            }

            double high = stepDistance, low = stepDistance - step, valid = 0, previous = 0;
            for (int i = 0; i < 50; i++)
            {
                double distance = 0.5 * (high + low);
                if (Intersects(firstLines, secondLines, -distance))
                {
                    high = distance;
                }
                else
                {
                    low = distance;
                    valid = distance;
                    if (i != 0 && Math.Abs(valid - previous) < 0.1)
                    {
                        break;
                    }

                    previous = valid;
                }
            }
            return valid;
        }
        private struct Segment
        {
            public Point A, B; public double Left, Right, Top, Bottom;
        }
        private sealed class SegmentIndex
        {
            public readonly List<Segment> Lines;
            public readonly List<int>[] Rows = new List<int>[32];
            public readonly int[] Seen;
            public readonly double MinY, MaxY, Step;
            public int Stamp;
            public SegmentIndex(List<Segment> lines)
            {
                Lines = lines;
                Seen = new int[lines.Count];
                MinY = double.PositiveInfinity;
                MaxY = double.NegativeInfinity;
                foreach (var line in lines)
                {
                    MinY = Math.Min(MinY, line.Top);
                    MaxY = Math.Max(MaxY, line.Bottom);
                }
                Step = Math.Max(1e-6, (MaxY - MinY) / Rows.Length);
                for (int i = 0; i < Rows.Length; i++)
                {
                    Rows[i] = new List<int>();
                }

                for (int i = 0; i < lines.Count; i++)
                {
                    for (int row = Row(lines[i].Top); row <= Row(lines[i].Bottom); row++)
                    {
                        Rows[row].Add(i);
                    }
                }
            }
            public int Row(double y)
            {
                return Math.Max(0, Math.Min(Rows.Length - 1, (int)((y - MinY) / Step)));
            }
        }
        private static List<Segment> Segments(Geometry geometry)
        {
            var path = geometry.GetFlattenedPathGeometry(0.001, ToleranceType.Absolute);
            var transform = path.Transform == null ? Matrix.Identity : path.Transform.Value;
            var lines = new List<Segment>();
            Action<Point, Point> add = (a, b) => { a = transform.Transform(a); b = transform.Transform(b); lines.Add(new Segment { A = a, B = b, Left = Math.Min(a.X, b.X), Right = Math.Max(a.X, b.X), Top = Math.Min(a.Y, b.Y), Bottom = Math.Max(a.Y, b.Y) }); };
            foreach (var figure in path.Figures)
            {
                Point previous = figure.StartPoint;
                foreach (var segment in figure.Segments)
                {
                    var line = segment as LineSegment;
                    if (line != null)
                    {
                        add(previous, line.Point);
                        previous = line.Point;
                    }
                    var polyline = segment as PolyLineSegment;
                    if (polyline != null)
                    {
                        foreach (Point point in polyline.Points)
                        {
                            add(previous, point);
                            previous = point;
                        }
                    }
                }
                if (figure.IsClosed)
                {
                    add(previous, figure.StartPoint);
                }
            }
            return lines;
        }
        private static double Cross(Point a, Point b, Point c)
        {
            return (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        }
        private static bool Intersects(List<Segment> first, SegmentIndex second, double x)
        {
            foreach (var a in first)
            {
                if (a.Bottom < second.MinY || a.Top > second.MaxY)
                {
                    continue;
                }

                int stamp = ++second.Stamp;
                for (int row = second.Row(a.Top); row <= second.Row(a.Bottom); row++)
                {
                    foreach (int index in second.Rows[row])
                    {
                        if (second.Seen[index] == stamp)
                        {
                            continue;
                        }

                        second.Seen[index] = stamp;
                        var b = second.Lines[index];
                        if (a.Right < b.Left + x || b.Right + x < a.Left || a.Bottom < b.Top || b.Bottom < a.Top)
                        {
                            continue;
                        }

                        var start = new Point(b.A.X + x, b.A.Y);
                        var end = new Point(b.B.X + x, b.B.Y);
                        double ab1 = Cross(a.A, a.B, start), ab2 = Cross(a.A, a.B, end), ba1 = Cross(start, end, a.A), ba2 = Cross(start, end, a.B);
                        if (((ab1 <= 1e-9 && ab2 >= -1e-9) || (ab2 <= 1e-9 && ab1 >= -1e-9)) &&
                            ((ba1 <= 1e-9 && ba2 >= -1e-9) || (ba2 <= 1e-9 && ba1 >= -1e-9)))
                        {
                            return true;
                        }
                    }
                }
            }
            return false;
        }
        internal static Geometry Translate(Geometry source, double x, double y)
        {
            var result = new GeometryGroup { Transform = new TranslateTransform(x, y) };
            result.Children.Add(source);
            result.Freeze();
            return result;
        }

        internal static void WriteReference(System.IO.TextWriter writer, int die, ProfileDrawing profile)
        {
            var lines = Segments(profile.ContactGeometry);
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            writer.Write(die + " " + profile.SelfOverlap.ToString("R", culture) + " " + profile.Outline.Bounds.Width.ToString("R", culture) + " " + lines.Count);
            foreach (var line in lines)
            {
                writer.Write(" " + line.A.X.ToString("R", culture) + " " + line.A.Y.ToString("R", culture) + " " + line.B.X.ToString("R", culture) + " " + line.B.Y.ToString("R", culture));
            }

            writer.WriteLine();
        }

        public int PlannedLayerQuantity(ProfileDrawing profile, int multiplicity)
        {
            double width = Math.Min(500, profile.Outline.Bounds.Width);
            double effective = width - Math.Max(0, profile.SelfOverlap) + profile.Spacing;
            if (effective <= 0)
            {
                effective = width + profile.Spacing;
            }

            int occurrences = effective > 0 ? (int)Math.Floor(rules.LayerWidth / effective) : 0;
            return LegacyProductionRules.Product(Math.Max(1, multiplicity), Math.Max(1, occurrences));
        }

        public LayerPlacement CreateLayer(int number, ProfileDrawing profile, LayerPlacement previous, bool forceForSupport = true)
        {
            double height = previous == null ? rules.FirstLayerHeight : previous.TotalHeight(rules.SpacerThickness);
            bool onComb = profile.InComb || (previous != null && (previous.Comb > 0 || (forceForSupport && !previous.CanSupport(rules))));
            int comb = onComb ? rules.NextComb(height) : 0;
            double baseHeight = comb > 0 ? rules.CombHeight(comb) : height;
            double profileHeight = Math.Min(300, profile.Outline.Bounds.Height);
            var layer = new LayerPlacement { Layer = number, BaseHeight = baseHeight, Comb = comb };
            if (previous != null && previous.Notice != null && previous.Count == 0)
            {
                layer.Notice = "Previous layer placement is unavailable; comb inference cannot continue.";
                return layer;
            }
            if (comb > rules.MaxCombs)
            {
                layer.Notice = "No comb remains within the configured limit.";
            }
            else if ((comb > 0 ? baseHeight + profileHeight : baseHeight + rules.SpacerThickness + profileHeight) >= rules.MaxHeight)
            {
                layer.Notice = "The recorded layer exceeds the legacy basket height limit.";
            }

            return layer;
        }

        public PlacementResult AddProfiles(LayerPlacement layer, int die, ProfileDrawing profile, int requested)
        {
            var result = new PlacementResult { CalculationSafetyLimit = profile.CalculationSafetyLimit };
            if (layer.Notice != null)
            {
                result.Notice = layer.Notice;
                return result;
            }
            if (layer.Count > 0 && layer.Die != die)
            {
                result.Notice = "The legacy layout does not mix different dies in one layer.";
                return result;
            }
            var profileBounds = profile.Outline.Bounds;
            double width = Math.Min(500, profileBounds.Width), height = Math.Min(300, profileBounds.Height);
            if (layer.BaseHeight + rules.SpacerThickness + height > rules.MaxHeight)
            {
                result.Notice = "Profile height exceeds the legacy basket limit.";
                return result;
            }
            var placed = new GeometryGroup();
            var placedBounds = Rect.Empty;
            for (int i = 0; i < Math.Min(requested, 5000); i++)
            {
                double checkOffset = layer.Count > 0 ? Math.Max(0, profile.SelfOverlap) : 0;
                double effective = width - checkOffset + profile.Spacing;
                if (effective <= 0)
                {
                    effective = width + profile.Spacing;
                }

                if (layer.UsedWidth + effective > rules.LayerWidth)
                {
                    result.WidthLimited = true;
                    break;
                }

                double x = layer.UsedWidth - rules.LayerWidth / 2 - profileBounds.Left;
                double y = layer.BaseHeight + rules.SpacerThickness + profileBounds.Height - profileBounds.Bottom;
                double offset = 0;
                if (layer.Count > 0)
                {
                    bool sameContact = ReferenceEquals(layer.LastProfile.Outline, profile.Outline) && Math.Abs(y - layer.LastY) < 1e-9;
                    bool limited = false;
                    offset = i == 0 && !sameContact ? ContactOverlap(Translate(layer.LastProfile.ContactGeometry, layer.LastX, layer.LastY), Translate(profile.ContactGeometry, x, y), out limited) : profile.SelfOverlap;
                    result.CalculationSafetyLimit |= limited;
                    offset -= Math.Max(profile.Spacing, layer.LastProfile.Spacing);
                }
                x -= offset;
                placed.Children.Add(Translate(profile.Outline, x, y));
                placedBounds.Union(new Rect(profileBounds.X + x, profileBounds.Y + y, profileBounds.Width, profileBounds.Height));
                layer.LastProfile = profile;
                layer.LastX = x;
                layer.LastY = y;
                layer.UsedWidth += width - offset;
                layer.ProfileHeight = Math.Max(layer.ProfileHeight, height);
                if (height > layer.HighestProfile + 1)
                {
                    layer.FlatSupport = 0;
                    layer.HighestProfile = height;
                }
                if (Math.Abs(height - layer.HighestProfile) < 1)
                {
                    layer.FlatSupport += width;
                }

                layer.Count++;
                layer.Die = die;
                result.Drawn++;
                for (int slot = 0; slot < 8; slot++)
                {
                    layer.Spacers[slot] |= profile.Spacers[slot];
                }
            }
            if (result.Drawn > 0)
            {
                placed.Freeze();
                result.Outline = placed;
                result.Bounds = placedBounds;
            }
            if (result.Drawn < requested)
            {
                result.Notice = "The requested drawing count is limited by the legacy layer width.";
            }

            return result;
        }
    }
}
