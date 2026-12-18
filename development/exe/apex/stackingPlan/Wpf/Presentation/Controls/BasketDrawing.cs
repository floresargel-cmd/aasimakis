using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace ApexStackPlan.Wpf
{
    public sealed class BasketDrawing : FrameworkElement
    {
        private BasketSnapshot basket;
        private Matrix transform;
        private double zoom = 1;
        private Point pan;
        private Point dragStart;
        private Point panStart;
        public static readonly DependencyProperty ViewportHeightProperty = DependencyProperty.Register("ViewportHeight", typeof(double), typeof(BasketDrawing), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure));
        public double ViewportHeight
        {
            get
            {
                return (double)GetValue(ViewportHeightProperty);
            }
            set
            {
                SetValue(ViewportHeightProperty, value);
            }
        }
        public bool FillWidth
        {
            get; private set;
        }
        public bool FillPanel { get; private set; } = true;
        internal Matrix ViewTransform
        {
            get
            {
                return transform;
            }
        }
        internal sealed class LayerAnnotation
        {
            internal int Layer;
            internal double AnchorY;
            internal double FontSize;
            internal string QuantityText;
            internal Rect QuantityBounds, WeightBounds;
        }
        internal readonly List<LayerAnnotation> LayerAnnotations = new List<LayerAnnotation>();
        public event EventHandler ViewReset;
        public event Action<ProfileSnapshot> ProfileSelected;
        public BasketSnapshot Basket
        {
            get
            {
                return basket;
            }
            set
            {
                bool sameBasket = basket != null && value != null && basket.Number == value.Number && basket.IsSchematic == value.IsSchematic;
                basket = value;
                InvalidateMeasure();
                if (sameBasket)
                {
                    InvalidateVisual();
                }
                else
                {
                    Reset();
                }
            }
        }

        public BasketDrawing()
        {
            ClipToBounds = true;
            MouseWheel += (s, e) => { if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) { return; } zoom = Math.Max(0.5, Math.Min(8, zoom * (e.Delta > 0 ? 1.15 : 1 / 1.15))); InvalidateVisual(); e.Handled = true; };
            MouseDown += (s, e) =>
            {
                if (e.ChangedButton == MouseButton.Middle)
                {
                    dragStart = e.GetPosition(this);
                    panStart = pan;
                    CaptureMouse();
                }
                else if (e.ChangedButton == MouseButton.Left)
                {
                    var profile = ProfileAt(e.GetPosition(this));
                    if (profile != null)
                    {
                        ProfileSelected?.Invoke(profile);
                    }
                }
            };
            MouseMove += (s, e) => { if (IsMouseCaptured) { var delta = e.GetPosition(this) - dragStart; pan = panStart + delta; InvalidateVisual(); } };
            MouseUp += (s, e) => { if (e.ChangedButton == MouseButton.Middle) { ReleaseMouseCapture(); } };
        }

        public void Reset()
        {
            zoom = 1;
            pan = new Point();
            InvalidateMeasure();
            InvalidateVisual();
            ViewReset?.Invoke(this, EventArgs.Empty);
        }
        public void FitToWidth()
        {
            FillPanel = false;
            FillWidth = true;
            Reset();
        }
        public void FitAll()
        {
            FillPanel = false;
            FillWidth = false;
            Reset();
        }
        public void FitPanel()
        {
            FillPanel = true;
            FillWidth = false;
            Reset();
        }
        internal ProfileSnapshot ProfileAt(Point screenPoint)
        {
            if (basket == null || !transform.HasInverse)
            {
                return null;
            }

            var inverse = transform;
            inverse.Invert();
            var point = inverse.Transform(screenPoint);
            for (int i = basket.Profiles.Count - 1; i >= 0; i--)
            {
                if (basket.Profiles[i].Outline.FillContains(point) || basket.Profiles[i].Outline.StrokeContains(new Pen(Brushes.Black, 4 / Math.Min(Math.Abs(transform.M11), Math.Abs(transform.M22))), point)
                    || (basket.Profiles[i].IsProfileOutline && basket.Profiles[i].DrawingBounds.Contains(point)))
                {
                    return basket.Profiles[i];
                }
            }

            return null;
        }

        private Rect DrawingBounds()
        {
            var bounds = Rect.Empty;
            if (basket == null)
            {
                return bounds;
            }

            foreach (var profile in basket.Profiles)
            {
                bounds.Union(profile.DrawingBounds);
            }
            if (basket.CapacityReferences != null)
            {
                foreach (var reference in basket.CapacityReferences) { bounds.Union(reference.Bounds); }
            }

            if (!basket.IsSchematic || basket.LayoutRules != null)
            {
                bounds.Union(BasketHardwareDrawing.Outline.Bounds);
            }

            if (!bounds.IsEmpty && basket.LayoutRules != null)
            {
                bounds.Union(new Rect(-basket.LayoutRules.SpacerWidth / 2 - 40, basket.LayoutRules.FirstLayerHeight - 20,
                    basket.LayoutRules.SpacerWidth + 80, Math.Max(1, basket.LayoutRules.MaxHeight - basket.LayoutRules.FirstLayerHeight + 40)));
            }

            return bounds;
        }
        private static string QuantityLabel(int layer, string quantity)
        {
            return string.Format("L{0} · {1} pcs", layer, quantity);
        }
        private double AnnotationWidth(string text)
        {
            return new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, Brushes.Black, VisualTreeHelper.GetDpi(this).PixelsPerDip).Width;
        }
        private double LabelSpace
        {
            get
            {
                if (basket == null || !(basket.IsSchematic || basket.IsRecorded || basket.IsPlanned))
                {
                    return 0;
                }

                double width = 90;
                foreach (var group in basket.Profiles.GroupBy(profile => profile.Layer))
                {
                    width = Math.Max(width, AnnotationWidth(QuantityLabel(group.Key, BasketDisplayLabels.ForLayer(basket, group.Key).Quantity)));
                }
                return width + 20;
            }
        }
        private double WeightSpace
        {
            get
            {
                if (basket == null || !basket.WeightAvailable || basket.LayoutLayers == null)
                {
                    return 0;
                }

                double width = 50;
                foreach (var group in basket.Profiles.GroupBy(profile => profile.Layer))
                {
                    var layer = basket.LayoutLayers.FirstOrDefault(item => item.Layer == group.Key);
                    if (layer == null)
                    {
                        continue;
                    }

                    var weight = BasketDisplayLabels.ForLayer(basket, group.Key).Weight ?? (layer.ProfileWeightKg + layer.Spacers.Count(value => value) * basket.LayoutRules.SpacerWeight).ToString("N1", CultureInfo.CurrentCulture) + " kg";
                    width = Math.Max(width, AnnotationWidth(weight));
                }
                return width + 20;
            }
        }
        protected override Size MeasureOverride(Size availableSize)
        {
            double width = double.IsInfinity(availableSize.Width) ? 800 : Math.Max(1, availableSize.Width);
            double height = ViewportHeight > 0 ? ViewportHeight : double.IsInfinity(availableSize.Height) ? 1 : Math.Max(1, availableSize.Height);
            var bounds = DrawingBounds();
            if (FillWidth && !bounds.IsEmpty)
            {
                double scale = Math.Max(1, width - LabelSpace - WeightSpace - 24) / Math.Max(1, bounds.Width);
                height = Math.Max(height, bounds.Height * scale + 16);
            }
            return new Size(width, height);
        }

        private static void DrawProjected(DrawingContext dc, Transform projection, Brush fill, Brush stroke, double thickness, Geometry geometry)
        {
            // Transform geometry, not the pen: schematic stretching keeps a crisp constant screen stroke.
            var projected = new GeometryGroup
            {
                Transform = projection,
                FillRule = geometry is GeometryGroup group ? group.FillRule : geometry is PathGeometry path ? path.FillRule : geometry is StreamGeometry stream ? stream.FillRule : FillRule.EvenOdd
            };
            projected.Children.Add(geometry);
            dc.DrawGeometry(fill, new Pen(stroke, thickness), projected);
        }
        private void DrawLayerAnnotations(DrawingContext dc, Rect frame, bool showWeight)
        {
            var rows = basket.Profiles.GroupBy(profile => profile.Layer).Select(group =>
            {
                var layerBounds = Rect.Empty;
                foreach (var profile in group)
                {
                    layerBounds.Union(profile.DrawingBounds);
                }

                return new
                {
                    Group = group,
                    Y = transform.Transform(new Point(layerBounds.Left, layerBounds.Top + layerBounds.Height / 2)).Y
                };
            }).Where(row => row.Y >= 10 && row.Y <= ActualHeight - 10).OrderBy(row => row.Y).ToList();
            if (rows.Count == 0)
            {
                return;
            }

            var guide = new Pen(new SolidColorBrush(Color.FromRgb(154, 171, 186)), 0.7);
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            double height = Math.Min(24, 2 * Math.Min(rows[0].Y - 1, ActualHeight - 1 - rows[rows.Count - 1].Y));
            for (int i = 1; i < rows.Count; i++)
            {
                height = Math.Min(height, rows[i].Y - rows[i - 1].Y - 1.5);
            }
            // Keep annotations level with their profiles. Shrink both columns to fit
            // the closest layer spacing and the available side margins instead of
            // spreading labels vertically and drawing long diagonal leader lines.
            double fontSize = 12;
            foreach (var row in rows)
            {
                var display = BasketDisplayLabels.ForLayer(basket, row.Group.Key);
                var quantity = new FormattedText(QuantityLabel(row.Group.Key, display.Quantity),
                    CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, Brushes.Black, dpi);
                fontSize = Math.Min(fontSize, 12 * Math.Min(Math.Max(0.1, height) / quantity.Height,
                    Math.Max(1, frame.Left - 20) / Math.Max(1, quantity.Width)));
                var placement = showWeight ? basket.LayoutLayers.FirstOrDefault(item => item.Layer == row.Group.Key) : null;
                if (placement != null)
                {
                    var weight = new FormattedText(display.Weight ?? (placement.ProfileWeightKg
                        + placement.Spacers.Count(value => value) * basket.LayoutRules.SpacerWeight).ToString("N1", CultureInfo.CurrentCulture) + " kg",
                        CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, Brushes.Black, dpi);
                    fontSize = Math.Min(fontSize, 12 * Math.Min(Math.Max(0.1, height) / weight.Height,
                        Math.Max(1, ActualWidth - frame.Right - 20) / Math.Max(1, weight.Width)));
                }
            }
            fontSize = Math.Max(0.1, fontSize);
            for (int i = 0; i < rows.Count; i++)
            {
                var layer = rows[i].Group;
                double y = rows[i].Y;
                var display = BasketDisplayLabels.ForLayer(basket, layer.Key);
                var brush = (Brush)new BrushConverter().ConvertFromString(display.Color);
                string quantityText = QuantityLabel(layer.Key, display.Quantity);
                var label = new FormattedText(quantityText,
                    CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), fontSize, brush, dpi);
                double x = Math.Max(8, frame.Left - 12 - label.Width);
                var annotation = new LayerAnnotation
                {
                    Layer = layer.Key,
                    FontSize = fontSize,
                    QuantityText = quantityText,
                    AnchorY = rows[i].Y,
                    QuantityBounds = new Rect(x, y - label.Height / 2, label.Width, label.Height),
                    WeightBounds = Rect.Empty
                };
                dc.DrawLine(guide, new Point(x + label.Width + 3, y), new Point(frame.Left - 2, rows[i].Y));
                dc.DrawText(label, annotation.QuantityBounds.TopLeft);
                if (showWeight)
                {
                    var placement = basket.LayoutLayers.FirstOrDefault(item => item.Layer == layer.Key);
                    if (placement != null)
                    {
                        double weight = placement.ProfileWeightKg + placement.Spacers.Count(value => value) * basket.LayoutRules.SpacerWeight;
                        var weightLabel = new FormattedText(display.Weight ?? weight.ToString("N1", CultureInfo.CurrentCulture) + " kg",
                            CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), fontSize, brush, dpi);
                        double weightX = Math.Min(ActualWidth - 8 - weightLabel.Width, frame.Right + 12);
                        annotation.WeightBounds = new Rect(weightX, y - weightLabel.Height / 2, weightLabel.Width, weightLabel.Height);
                        dc.DrawLine(guide, new Point(frame.Right + 2, rows[i].Y), new Point(weightX - 3, y));
                        dc.DrawText(weightLabel, annotation.WeightBounds.TopLeft);
                    }
                }
                LayerAnnotations.Add(annotation);
            }
        }
        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            LayerAnnotations.Clear();
            dc.DrawRectangle(BasketWeightWarning.IsOverweight(basket) ? BasketWeightWarning.Background : Brushes.WhiteSmoke, null, new Rect(RenderSize));
            if (basket == null || ActualWidth < 1 || ActualHeight < 1)
            {
                return;
            }

            var bounds = DrawingBounds();
            var hardware = basket.IsSchematic && basket.LayoutRules == null ? null : BasketHardwareDrawing.Outline;
            if (bounds.IsEmpty)
            {
                return;
            }

            double labelSpace = LabelSpace;
            bool showWeight = basket.WeightAvailable && basket.LayoutLayers != null;
            double weightSpace = WeightSpace;
            double scaleX = Math.Max(1, ActualWidth - labelSpace - weightSpace - 24) / Math.Max(1, bounds.Width);
            double scaleY = Math.Max(1, ActualHeight - 16) / Math.Max(1, bounds.Height);
            // Fit the entire basket with one scale so profiles and hardware retain
            // their proportions on short/high-DPI operator displays.
            scaleX = scaleY = Math.Min(scaleX, scaleY);

            scaleX *= zoom;
            scaleY *= zoom;
            // Qt's basket view has a flipped Y axis. Preserve the same orientation.
            transform = new Matrix(scaleX, 0, 0, -scaleY,
                (ActualWidth + labelSpace - weightSpace) / 2 - (bounds.Left + bounds.Width / 2) * scaleX + pan.X,
                ActualHeight / 2 + (bounds.Top + bounds.Height / 2) * scaleY + pan.Y);
            var projection = new MatrixTransform(transform);
            projection.Freeze();
            if (hardware != null)
            {
                DrawProjected(dc, projection, null, new SolidColorBrush(Color.FromRgb(85, 96, 112)), 0.85, hardware);
            }

            if (basket.LayoutRules != null && basket.LayoutLayers != null)
            {
                var rules = basket.LayoutRules;
                var steel = new SolidColorBrush(Color.FromRgb(181, 194, 211));
                double[] slots = { -600, -435, -270, -105, 60, 225, 390, 550 };
                foreach (var layer in basket.LayoutLayers)
                {
                    if (layer.Notice != null)
                    {
                        continue;
                    }

                    var saved = basket.SavedHardware?.FirstOrDefault(row => row.Layer == layer.Layer);
                    bool[] spacerSlots = saved != null ? saved.Slots : basket.SavedHardware != null ? new bool[8] : layer.Spacers;
                    bool onComb = saved != null ? saved.InComb : basket.SavedHardware == null && layer.Comb > 0;
                    DrawProjected(dc, projection, null, steel, 0.8, new RectangleGeometry(new Rect(-rules.SpacerWidth / 2, layer.BaseHeight + 1.5, rules.SpacerWidth - 3, Math.Max(1, rules.SpacerThickness - 3))));
                    for (int slot = 0; slot < 8; slot++)
                    {
                        DrawProjected(dc, projection, spacerSlots[slot] ? (onComb ? new SolidColorBrush(Color.FromRgb(150, 150, 175)) : Brushes.Crimson) : null,
                            steel, 0.8, new RectangleGeometry(new Rect(slots[slot], layer.BaseHeight + 1.5, 50, Math.Max(1, rules.SpacerThickness - 3))));
                    }
                }
            }
            if (basket.LayerSeparators != null)
            {
                foreach (double y in basket.LayerSeparators)
                {
                    dc.DrawLine(new Pen(new SolidColorBrush(Color.FromRgb(206, 216, 229)), 1), transform.Transform(new Point(bounds.Left - 10, y)), transform.Transform(new Point(bounds.Right + 10, y)));
                }
            }

            if (basket.CapacityReferences != null)
            {
                foreach (var reference in basket.CapacityReferences)
                {
                    DrawProjected(dc, projection, null, LegacyDrawingColors.BrushFor("#1D8BD1"), 0.9, reference.Outline);
                }
            }
            foreach (var profile in basket.Profiles)
            {
                if (profile.ColorRuns != null && profile.ColorRuns.Count > 0)
                {
                    foreach (var run in profile.ColorRuns)
                    {
                        DrawProjected(dc, projection, null, run.Brush, 0.9, run.Outline);
                    }
                }
                else
                {
                    DrawProjected(dc, projection, profile.IsProfileOutline || !basket.IsSchematic ? null : profile.Brush, profile.Brush, 0.9, profile.Outline);
                }
            }
            if (hardware != null)
            {
                var title = new FormattedText(basket.DrawingTitle, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), 16, new SolidColorBrush(Color.FromRgb(40, 65, 95)), VisualTreeHelper.GetDpi(this).PixelsPerDip);
                var anchor = transform.Transform(new Point(hardware.Bounds.Left + hardware.Bounds.Width / 2, hardware.Bounds.Bottom - 75));
                dc.DrawText(title, new Point(anchor.X - title.Width / 2, anchor.Y - title.Height / 2));
            }
            if (basket.IsSchematic || basket.IsRecorded || basket.IsPlanned)
            {
                DrawLayerAnnotations(dc, projection.TransformBounds(hardware == null ? bounds : hardware.Bounds), showWeight);
            }
        }
    }
}
