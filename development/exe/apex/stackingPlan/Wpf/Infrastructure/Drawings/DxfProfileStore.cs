using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;

namespace ApexStackPlan.Wpf
{
    public sealed class ProfileDrawing
    {
        public Geometry Outline
        {
            get; set;
        }
        public Geometry Preview
        {
            get; set;
        }
        public string Status
        {
            get; set;
        }
        public double Spacing
        {
            get; set;
        }
        public int Multiplicity { get; set; } = 1;
        public bool InComb
        {
            get; set;
        }
        public bool[] Spacers { get; set; } = new bool[8];
        public bool ExplicitSpacers
        {
            get; set;
        }
        public Geometry ContactGeometry
        {
            get; set;
        }
        public double SelfOverlap
        {
            get; set;
        }
        internal bool CalculationSafetyLimit
        {
            get; set;
        }
    }

    // Managed DXF reader: all geometry is rendered by WPF, without a Qt dependency.
    public sealed class DxfProfileStore
    {
        private sealed class Cached
        {
            public DateTime Stamp; public long Length; public ProfileDrawing Drawing;
        }
        private readonly string directory;
        private readonly double arcStep;
        private readonly Dictionary<string, Cached> cache = new Dictionary<string, Cached>();
        public DxfProfileStore(string directory, double arcStep = 20)
        {
            this.directory = directory;
            this.arcStep = arcStep;
        }

        public ProfileDrawing Load(int die, double angle, double spacing, int multiplicity, CancellationToken token)
        {
            return LoadAtArc(die, angle, spacing, multiplicity, token, arcStep);
        }

        internal ProfileDrawing LoadAtArc(int die, double angle, double spacing, int multiplicity, CancellationToken token, double arcAngle)
        {
            string path = Path.Combine(directory, (die / 100 * 100).ToString(CultureInfo.InvariantCulture), die + ".dxf");
            string key = path + ":" + angle.ToString("R", CultureInfo.InvariantCulture) + ":" + arcAngle.ToString("R", CultureInfo.InvariantCulture);
            try
            {
                lock (cache)
                {
                    token.ThrowIfCancellationRequested();
                    var info = new FileInfo(path);
                    if (!info.Exists)
                    {
                        return new ProfileDrawing { Status = "DXF file not found" };
                    }

                    Cached existing;
                    if (!cache.TryGetValue(key, out existing) || existing.Stamp != info.LastWriteTimeUtc || existing.Length != info.Length)
                    {
                        var outline = Read(path, angle, token, true, arcAngle);
                        var contact = outline;
                        var preview = outline.Clone();
                        preview.Transform = new ScaleTransform(1, -1);
                        preview.Freeze();
                        bool limited;
                        double overlap = LegacyLayoutEngine.ContactOverlap(contact, LegacyLayoutEngine.Translate(contact, outline.Bounds.Width, 0), out limited);
                        existing = new Cached
                        {
                            Stamp = info.LastWriteTimeUtc,
                            Length = info.Length,
                            Drawing = new ProfileDrawing
                            {
                                Outline = outline,
                                Preview = preview,
                                ContactGeometry = contact,
                                SelfOverlap = overlap,
                                CalculationSafetyLimit = limited,
                                Status = "DXF profile"
                            }
                        };
                        cache[key] = existing;
                    }
                    return new ProfileDrawing
                    {
                        Outline = existing.Drawing.Outline,
                        Preview = existing.Drawing.Preview,
                        ContactGeometry = existing.Drawing.ContactGeometry,
                        SelfOverlap = existing.Drawing.SelfOverlap,
                        CalculationSafetyLimit = existing.Drawing.CalculationSafetyLimit,
                        Status = existing.Drawing.Status,
                        Spacing = Math.Max(0, spacing),
                        Multiplicity = Math.Max(1, multiplicity)
                    };
                }
            }
            catch (IOException) { return new ProfileDrawing { Status = "DXF could not be read" }; }
            catch (UnauthorizedAccessException) { return new ProfileDrawing { Status = "DXF folder is not accessible" }; }
            catch (NotSupportedException) { return new ProfileDrawing { Status = "DXF contains unsupported geometry" }; }
            catch (FormatException) { return new ProfileDrawing { Status = "DXF geometry is invalid" }; }
            catch (InvalidDataException) { return new ProfileDrawing { Status = "DXF geometry is invalid" }; }
            catch (ArgumentException) { return new ProfileDrawing { Status = "DXF geometry is invalid" }; }
        }

        public static Geometry Read(string filename, double rotation, CancellationToken token, bool legacyFacets = false, double arcStep = 20)
        {
            if (new FileInfo(filename).Length > 20 * 1024 * 1024)
            {
                throw new InvalidDataException("DXF file is too large.");
            }

            using (var reader = new StreamReader(filename))
            {
                return Read(reader, rotation, token, legacyFacets, arcStep, true);
            }
        }

        internal static Geometry Read(TextReader reader, double rotation, CancellationToken token, bool legacyFacets, double arcStep, bool normalizeX)
        {
            var group = new GeometryGroup { FillRule = FillRule.EvenOdd };
            string section = "";
            List<Pair> entity = null;
            List<Pair> polyline = null;
            bool spatialPolyline = false;
            double? polylineZ = null;
            Action<List<Pair>> flush = current =>
            {
                string type = current[0].Value;
                if (type == "POLYLINE")
                {
                    if (polyline != null) { throw new InvalidDataException("DXF polyline has no closing sequence."); }
                    int flags = (int)Get(current, 70);
                    spatialPolyline = (flags & 8) != 0;
                    polylineZ = null;
                    if ((flags & (16 | 64)) != 0 || (spatialPolyline && (flags & (2 | 4)) != 0))
                    {
                        throw new NotSupportedException("DXF meshes and fitted 3D polylines are not profile outlines.");
                    }

                    polyline = current.Where(pair => pair.Code == 0 || pair.Code == 70 || pair.Code == 67 || pair.Code == 230).ToList();
                }
                else if (type == "VERTEX" && polyline != null)
                {
                    if (spatialPolyline)
                    {
                        double z = Get(current, 30);
                        if ((polylineZ.HasValue && Math.Abs(z - polylineZ.Value) > 0.000001)
                            || ((int)Get(current, 70) & (64 | 128)) != 0 || Math.Abs(Get(current, 42)) > 0.000000001)
                        {
                            throw new NotSupportedException("Only straight 3D polyline vertices in one XY-parallel plane are supported.");
                        }
                        polylineZ = polylineZ ?? z;
                    }
                    polyline.Add(new Pair(10, Get(current, 10).ToString("R", CultureInfo.InvariantCulture)));
                    polyline.Add(new Pair(20, Get(current, 20).ToString("R", CultureInfo.InvariantCulture)));
                    polyline.Add(new Pair(42, Get(current, 42).ToString("R", CultureInfo.InvariantCulture)));
                }
                else if (type == "SEQEND" && polyline != null)
                {
                    if (Get(polyline, 67) != 1)
                    {
                        var shape = Polyline(polyline);
                        // 3D polyline vertices are already world coordinates; 2D vertices use OCS.
                        if (!spatialPolyline && Get(polyline, 230, 1) < 0)
                        {
                            shape.Transform = new ScaleTransform(-1, 1);
                        }

                        group.Children.Add(shape);
                    }
                    polyline = null;
                }
                else
                {
                    if (polyline != null)
                    {
                        throw new InvalidDataException("DXF polyline has no closing sequence.");
                    }

                    Append(group, current, legacyFacets, arcStep);
                }
            };
            {
                string code;
                while ((code = reader.ReadLine()) != null)
                {
                    token.ThrowIfCancellationRequested();
                    string value = reader.ReadLine();
                    int number;
                    if (value == null || !int.TryParse(code.Trim(), out number))
                    {
                        throw new InvalidDataException("Invalid DXF group code.");
                    }

                    value = value.Trim();
                    if (number == 0)
                    {
                        if (entity != null)
                        {
                            flush(entity);
                        }

                        entity = null;
                        if (value == "ENDSEC")
                        {
                            section = "";
                        }

                        if (section == "ENTITIES")
                        {
                            entity = new List<Pair> { new Pair(0, value) };
                        }
                    }
                    else if (number == 2 && value == "ENTITIES")
                    {
                        section = "ENTITIES";
                    }

                    if (entity != null && number != 0)
                    {
                        entity.Add(new Pair(number, value));
                    }
                }
                if (entity != null)
                {
                    flush(entity);
                }

                if (polyline != null)
                {
                    throw new InvalidDataException("DXF polyline has no closing sequence.");
                }
            }
            if (group.Children.Count == 0)
            {
                throw new InvalidDataException("DXF has no supported profile entities.");
            }

            group.Transform = new RotateTransform(rotation);
            var rotated = group.Bounds;
            if (rotated.IsEmpty || rotated.Width <= 0 || rotated.Height <= 0 || double.IsInfinity(rotated.Width) || double.IsInfinity(rotated.Height))
            {
                throw new InvalidDataException("DXF has invalid bounds.");
            }

            var normalized = new GeometryGroup();
            normalized.Children.Add(group);
            normalized.Transform = new TranslateTransform(normalizeX ? -rotated.Left : 0, -rotated.Top);
            normalized.Freeze();
            if (!legacyFacets)
            {
                return normalized;
            }

            var flattened = normalized.GetFlattenedPathGeometry(0.001, ToleranceType.Absolute);
            if (flattened.Bounds.IsEmpty)
            {
                return normalized;
            }

            flattened.Freeze();
            return flattened;
        }

        private struct Pair
        {
            public int Code; public string Value; public Pair(int code, string value)
            {
                Code = code;
                Value = value;
            }
        }
        private static double Get(List<Pair> entity, int code, double fallback = 0)
        {
            var value = entity.FirstOrDefault(pair => pair.Code == code).Value;
            if (value == null)
            {
                return fallback;
            }

            double result;
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result) || double.IsNaN(result) || double.IsInfinity(result))
            {
                throw new InvalidDataException("Invalid DXF coordinate.");
            }

            return result;
        }
        private static Point PointAt(List<Pair> entity, int x, int y)
        {
            return new Point(Get(entity, x), Get(entity, y));
        }

        private static void Append(GeometryGroup group, List<Pair> entity, bool legacyFacets, double arcStep)
        {
            string type = entity[0].Value;
            // Paper-space and annotation entities are not profile outlines.
            if (Get(entity, 67) == 1)
            {
                return;
            }

            Geometry shape = null;
            if (type == "LINE")
            {
                shape = new LineGeometry(PointAt(entity, 10, 20), PointAt(entity, 11, 21));
            }
            else if (type == "ARC" || type == "CIRCLE")
            {
                double radius = Get(entity, 40);
                if (radius <= 0)
                {
                    throw new InvalidDataException("Invalid DXF radius.");
                }

                shape = Ellipse(PointAt(entity, 10, 20), new Vector(radius, 0), 1,
                    type == "CIRCLE" ? 0 : Get(entity, 50) * Math.PI / 180,
                    type == "CIRCLE" ? 2 * Math.PI : Get(entity, 51) * Math.PI / 180, legacyFacets, arcStep);
            }
            else if (type == "ELLIPSE")
            {
                shape = Ellipse(PointAt(entity, 10, 20), new Vector(Get(entity, 11), Get(entity, 21)), Get(entity, 40, 1), Get(entity, 41), Get(entity, 42, 2 * Math.PI), legacyFacets, arcStep);
            }
            else if (type == "LWPOLYLINE")
            {
                shape = Polyline(entity);
            }
            else if (type == "SPLINE" || type == "INSERT" || type == "POLYLINE" || type == "SOLID" || type == "3DFACE")
            {
                throw new NotSupportedException("Unsupported DXF entity: " + type);
            }

            if (shape == null)
            {
                return;
            }

            if (type != "LINE" && Get(entity, 230, 1) < 0)
            {
                shape.Transform = new ScaleTransform(-1, 1);
            }

            group.Children.Add(shape);
        }

        private static Geometry Ellipse(Point center, Vector major, double ratio, double start, double end, bool legacyFacets = false, double arcStep = 20)
        {
            double radius = major.Length;
            if (radius <= 0 || ratio <= 0)
            {
                throw new InvalidDataException("Invalid DXF ellipse.");
            }

            double sweep = end - start;
            if (sweep <= 1e-10)
            {
                sweep %= Math.PI * 2;
                if (sweep <= 1e-10)
                {
                    sweep += Math.PI * 2;
                }
            }
            sweep = Math.Min(Math.PI * 2, sweep);
            double rotation = Math.Atan2(major.Y, major.X);
            Func<double, Point> point = angle => center + new Vector(radius * Math.Cos(angle) * Math.Cos(rotation) - radius * ratio * Math.Sin(angle) * Math.Sin(rotation),
                radius * Math.Cos(angle) * Math.Sin(rotation) + radius * ratio * Math.Sin(angle) * Math.Cos(rotation));
            if (legacyFacets)
            {
                double step = Math.Min(Math.Max(0.01, arcStep) * Math.PI / 180, 0.33333 * sweep);
                var result = new GeometryGroup();
                Point previous = point(start);
                for (double angle = start + step; angle + step - 0.001 < start + sweep; angle += step)
                {
                    Point next = point(angle);
                    result.Children.Add(new LineGeometry(previous, next));
                    previous = next;
                }
                result.Children.Add(new LineGeometry(previous, point(start + sweep)));
                return result;
            }
            var figure = new PathFigure { StartPoint = point(start), IsFilled = false };
            int pieces = sweep >= Math.PI * 2 - 1e-8 ? 2 : 1;
            for (int i = 1; i <= pieces; i++)
            {
                figure.Segments.Add(new ArcSegment(point(start + sweep * i / pieces), new Size(radius, radius * ratio), rotation * 180 / Math.PI,
                sweep / pieces > Math.PI, SweepDirection.Clockwise, true));
            }

            return new PathGeometry(new[] { figure });
        }

        private static Geometry Polyline(List<Pair> entity)
        {
            var vertices = new List<Point>();
            var bulges = new List<double>();
            double x = 0, y = 0, bulge = 0;
            bool started = false;
            foreach (var pair in entity.Skip(1))
            {
                if (pair.Code == 10)
                {
                    if (started)
                    {
                        vertices.Add(new Point(x, y));
                        bulges.Add(bulge);
                    }
                    x = double.Parse(pair.Value, CultureInfo.InvariantCulture);
                    y = 0;
                    bulge = 0;
                    started = true;
                }
                else if (pair.Code == 20)
                {
                    y = double.Parse(pair.Value, CultureInfo.InvariantCulture);
                }
                else if (pair.Code == 42)
                {
                    bulge = double.Parse(pair.Value, CultureInfo.InvariantCulture);
                }
            }
            if (started)
            {
                vertices.Add(new Point(x, y));
                bulges.Add(bulge);
            }
            if (vertices.Count < 2)
            {
                throw new InvalidDataException("Invalid DXF polyline.");
            }

            bool closed = ((int)Get(entity, 70) & 1) != 0;
            var figure = new PathFigure { StartPoint = vertices[0], IsClosed = closed, IsFilled = true };
            for (int i = 0; i < (closed ? vertices.Count : vertices.Count - 1); i++)
            {
                var next = vertices[(i + 1) % vertices.Count];
                double b = bulges[i];
                if (Math.Abs(b) < 1e-10)
                {
                    figure.Segments.Add(new LineSegment(next, true));
                }
                else
                {
                    double radius = (next - vertices[i]).Length * (1 + b * b) / (4 * Math.Abs(b));
                    figure.Segments.Add(new ArcSegment(next, new Size(radius, radius), 0, Math.Abs(b) > 1, b > 0 ? SweepDirection.Clockwise : SweepDirection.Counterclockwise, true));
                }
            }
            return new PathGeometry(new[] { figure });
        }
    }
}
