using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace ApexStackPlan.Wpf
{
    public sealed class OvenDrawing : FrameworkElement
    {
        private sealed class Hit
        {
            internal Geometry Shape; internal OvenProfileGroup Group;
        }
        private sealed class DragOrder
        {
            internal Guid Scope; internal long Version; internal OvenProfileGroup Group;
        }
        private readonly Guid scope = Guid.NewGuid();
        private readonly List<Hit> hits = new List<Hit>();
        private const string DragFormat = "ApexStackPlan.Wpf.OvenOrder";
        private Matrix view;
        private double zoom = 1;
        private Point pan, down, panStart;
        private OvenProfileGroup pressed, selected, hover;
        private OvenPlan plan;
        private long version;
        internal bool CanReorder, IsDragging;
        internal event Action<OvenProfileGroup> ProfileSelected;
        internal event Action<OvenProfileGroup, OvenProfileGroup> OrderDropped;
        internal OvenPlan Plan
        {
            get
            {
                return plan;
            }
            set
            {
                plan = value;
                version++;
                hits.Clear();
                InvalidateVisual();
            }
        }
        internal OvenProfileGroup Selected
        {
            set
            {
                selected = value;
                InvalidateVisual();
            }
        }
        public OvenDrawing()
        {
            ClipToBounds = true;
            AllowDrop = true;
            MouseWheel += (sender, args) => { zoom = Math.Max(0.4, Math.Min(12, zoom * (args.Delta > 0 ? 1.2 : 1 / 1.2))); InvalidateVisual(); args.Handled = true; };
            MouseDown += (sender, args) =>
            {
                down = args.GetPosition(this);
                if (args.ChangedButton == MouseButton.Middle)
                {
                    panStart = pan;
                    CaptureMouse();
                }
                else if (args.ChangedButton == MouseButton.Left)
                {
                    pressed = At(down);
                    if (pressed != null)
                    {
                        selected = pressed;
                        ProfileSelected?.Invoke(pressed);
                        InvalidateVisual();
                    }
                }
            };
            MouseUp += (sender, args) => { pressed = null; if (args.ChangedButton == MouseButton.Middle) { ReleaseMouseCapture(); } };
            MouseMove += (sender, args) =>
            {
                Point point = args.GetPosition(this);
                if (IsMouseCaptured)
                {
                    pan = panStart + (point - down);
                    InvalidateVisual();
                    return;
                }
                var next = At(point);
                if (!Same(next, hover))
                {
                    hover = next;
                    InvalidateVisual();
                }
                if (CanReorder && pressed?.QueueRow?.Status == 0 && args.LeftButton == MouseButtonState.Pressed && !IsDragging
                    && (point - down).Length >= SystemParameters.MinimumHorizontalDragDistance)
                {
                    var payload = new DragOrder { Scope = scope, Version = version, Group = pressed };
                    IsDragging = true;
                    try
                    {
                        DragDrop.DoDragDrop(this, new DataObject(DragFormat, payload), DragDropEffects.Move);
                    }
                    finally { IsDragging = false; pressed = null; }
                }
            };
            MouseLeave += (sender, args) => { hover = null; InvalidateVisual(); };
            DragOver += (sender, args) => { args.Effects = ValidDrop(args, out _, out _) ? DragDropEffects.Move : DragDropEffects.None; args.Handled = true; };
            Drop += (sender, args) =>
            {
                if (ValidDrop(args, out var source, out var target))
                {
                    OrderDropped?.Invoke(source, target);
                }

                args.Handled = true;
            };
        }
        private bool ValidDrop(DragEventArgs args, out OvenProfileGroup source, out OvenProfileGroup target)
        {
            source = null;
            target = At(args.GetPosition(this));
            var data = args.Data.GetDataPresent(DragFormat) ? args.Data.GetData(DragFormat) as DragOrder : null;
            if (!CanReorder || data == null || data.Scope != scope || data.Version != version || target?.QueueRow?.Status != 0 || data.Group.QueueRow?.Status != 0
                || target.ProductionId <= 0 || target.ProductionId == data.Group.ProductionId || target.QueueRow.Press != data.Group.QueueRow.Press)
            {
                return false;
            }

            source = data.Group;
            return true;
        }
        private static bool Same(OvenProfileGroup a, OvenProfileGroup b)
        {
            return a == null || b == null ? ReferenceEquals(a, b) : a.ProductionId > 0 ? a.ProductionId == b.ProductionId : a.So == b.So && a.Die == b.Die;
        }
        private OvenProfileGroup At(Point point)
        {
            if (!view.HasInverse)
            {
                return null;
            }

            var inverse = view;
            inverse.Invert();
            point = inverse.Transform(point);
            for (int i = hits.Count - 1; i >= 0; i--)
            {
                if (hits[i].Shape.StrokeContains(new Pen(Brushes.Black, 7 / Math.Max(0.001, view.M11)), point) || hits[i].Shape.FillContains(point))
                {
                    return hits[i].Group;
                }
            }

            return null;
        }
        public void Reset()
        {
            zoom = 1;
            pan = new Point();
            InvalidateVisual();
        }
        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(RenderSize));
            hits.Clear();
            if (plan == null || ActualWidth < 1 || ActualHeight < 1)
            {
                return;
            }

            double width = Math.Max(3000, plan.Batches.Count * 3200 - 200);
            double scale = Math.Min(Math.Max(1, ActualWidth - 36) / width, Math.Max(1, ActualHeight - 45) / 6900) * zoom;
            // The old oven view uses positive Y, unlike the flipped basket canvas.
            view = new Matrix(scale, 0, 0, scale, (ActualWidth - width * scale) / 2 + pan.X, 30 + pan.Y);
            dc.PushTransform(new MatrixTransform(view));
            foreach (var batch in plan.Batches)
            {
                double x = batch.Number * 3200;
                dc.DrawRectangle(batch.Entrance ? new SolidColorBrush(Color.FromRgb(243, 246, 250)) : Brushes.White,
                    new Pen(batch.Blocked ? Brushes.DarkOrange : new SolidColorBrush(Color.FromRgb(150, 174, 202)), 1 / scale), new Rect(x, 0, 3000, 6500));
                Label(dc, batch.Entrance ? "Current entrance" + (batch.Blocked ? " · Review" : "") : "Future batch " + batch.Number, x + 80, -280, scale, 2700, Brushes.DarkSlateBlue);
                foreach (var stack in batch.Stacks)
                {
                    double center = x + (stack.Number == 1 || stack.Number == 3 ? 750 : stack.Number == 2 || stack.Number == 4 ? 2250 : 1500);
                    double y = stack.Number == 3 || stack.Number == 4 || stack.Number == 6 ? 3300 : 0;
                    int level = 0;
                    foreach (var occupied in stack.Occupied)
                    {
                        Frame(dc, center, y + level * 750, scale, new SolidColorBrush(Color.FromRgb(124, 84, 63)));
                        Label(dc, "S" + stack.Number + " · " + (occupied.Number > 0 ? "Basket " + occupied.Number : "Inventory " + occupied.BasketId), center - 630, y + level * 750 + 720, scale, 1260, Brushes.SaddleBrown);
                        level++;
                    }
                    foreach (var basket in stack.Planned)
                    {
                        double baseY = y + level * 750;
                        Frame(dc, center, baseY, scale, new SolidColorBrush(Color.FromRgb(143, 155, 170)));
                        foreach (var profile in basket.Profiles)
                        {
                            var outline = new GeometryGroup { Transform = new TranslateTransform(center, baseY) };
                            outline.Children.Add(profile.Outline);
                            outline.Freeze();
                            var color = (Color)ColorConverter.ConvertFromString(profile.Color);
                            if (Same(profile, selected) || Same(profile, hover))
                            {
                                color = Color.FromRgb((byte)(color.R / 2), (byte)(color.G / 2), (byte)(color.B / 2));
                            }

                            dc.DrawGeometry(null, new Pen(new SolidColorBrush(color), (Same(profile, selected) ? 1.7 : 0.9) / scale), outline);
                            if (profile.Long && !outline.Bounds.IsEmpty)
                            {
                                dc.DrawRectangle(null, new Pen(Brushes.Firebrick, 1.2 / scale), outline.Bounds);
                            }

                            hits.Add(new Hit { Shape = outline, Group = profile });
                        }
                        Label(dc, basket.Caption, center - 630, baseY + 720, scale, 1260, Brushes.SteelBlue);
                        level++;
                    }
                }
            }
            dc.Pop();
        }
        private static void Frame(DrawingContext dc, double x, double y, double scale, Brush brush)
        {
            dc.PushTransform(new TranslateTransform(x, y));
            dc.DrawGeometry(null, new Pen(brush, 0.7 / scale), BasketHardwareDrawing.Outline);
            dc.Pop();
        }
        private void Label(DrawingContext dc, string text, double x, double y, double scale, double width, Brush brush)
        {
            var label = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11 / scale, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip)
            {
                MaxTextWidth = Math.Max(1, width),
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis
            };
            dc.DrawText(label, new Point(x, y));
        }
    }
}
