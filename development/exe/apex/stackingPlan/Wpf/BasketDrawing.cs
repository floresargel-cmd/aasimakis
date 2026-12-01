using System;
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
        public event Action<ProfileSnapshot> ProfileSelected;
        public BasketSnapshot Basket { get { return basket; } set {
            bool sameBasket = basket != null && value != null && basket.Number == value.Number && basket.IsSchematic == value.IsSchematic;
            basket = value; if (sameBasket) InvalidateVisual(); else Reset();
        } }

        public BasketDrawing()
        {
            ClipToBounds = true;
            MouseWheel += (s, e) => { zoom = Math.Max(0.5, Math.Min(8, zoom * (e.Delta > 0 ? 1.15 : 1 / 1.15))); InvalidateVisual(); e.Handled = true; };
            MouseDown += (s, e) => {
                if (e.ChangedButton == MouseButton.Middle) { dragStart = e.GetPosition(this); panStart = pan; CaptureMouse(); }
                else if (e.ChangedButton == MouseButton.Left && basket != null && transform.HasInverse) {
                    var inverse = transform; inverse.Invert(); var point = inverse.Transform(e.GetPosition(this));
                    for (int i = basket.Profiles.Count - 1; i >= 0; i--)
                        if (basket.Profiles[i].Outline.FillContains(point) || basket.Profiles[i].Outline.StrokeContains(new Pen(Brushes.Black, 4 / Math.Abs(transform.M11)), point)
                            || (basket.Profiles[i].IsProfileOutline && basket.Profiles[i].DrawingBounds.Contains(point))) {
                            ProfileSelected?.Invoke(basket.Profiles[i]); break;
                        }
                }
            };
            MouseMove += (s, e) => { if (IsMouseCaptured) { var delta = e.GetPosition(this) - dragStart; pan = panStart + delta; InvalidateVisual(); } };
            MouseUp += (s, e) => { if (e.ChangedButton == MouseButton.Middle) ReleaseMouseCapture(); };
        }

        public void Reset() { zoom = 1; pan = new Point(); InvalidateVisual(); }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            dc.DrawRectangle(Brushes.White, null, new Rect(RenderSize));
            if (basket == null || ActualWidth < 1 || ActualHeight < 1) return;
            var bounds = Rect.Empty;
            foreach (var profile in basket.Profiles) bounds.Union(profile.DrawingBounds);
            var hardware = basket.IsSchematic && basket.LayoutRules == null ? null : BasketHardwareDrawing.Outline;
            if (hardware != null) bounds.Union(hardware.Bounds);
            if (bounds.IsEmpty) return;
            if (basket.LayoutRules != null)
                bounds.Union(new Rect(-basket.LayoutRules.SpacerWidth / 2 - 40, basket.LayoutRules.FirstLayerHeight - 20,
                    basket.LayoutRules.SpacerWidth + 80, Math.Max(1, basket.LayoutRules.MaxHeight - basket.LayoutRules.FirstLayerHeight + 40)));
            double labelSpace = basket.IsSchematic || basket.IsRecorded || basket.IsPlanned ? 130 : 0;
            bool showWeight = basket.WeightAvailable && basket.LayoutLayers != null;
            double weightSpace = showWeight ? 90 : 0;
            var scale = Math.Min(Math.Max(1, ActualWidth - labelSpace - weightSpace - 64) / Math.Max(1, bounds.Width), Math.Max(1, ActualHeight - 64) / Math.Max(1, bounds.Height)) * zoom;
            // Qt's basket view has a flipped Y axis. Preserve the same orientation.
            transform = new Matrix(scale, 0, 0, -scale,
                (ActualWidth + labelSpace - weightSpace) / 2 - (bounds.Left + bounds.Width / 2) * scale + pan.X,
                ActualHeight / 2 + (bounds.Top + bounds.Height / 2) * scale + pan.Y);
            dc.PushTransform(new MatrixTransform(transform));
            if (hardware != null)
                dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromRgb(85, 96, 112)), 0.85 / scale), hardware);
            if (basket.LayoutRules != null && basket.LayoutLayers != null)
            {
                var rules = basket.LayoutRules;
                var steel = new Pen(new SolidColorBrush(Color.FromRgb(181, 194, 211)), 0.8 / scale);
                double[] slots = { -600, -435, -270, -105, 60, 225, 390, 550 };
                foreach (var layer in basket.LayoutLayers)
                {
                    if (layer.Notice != null) continue;
                    dc.DrawRectangle(null, steel, new Rect(-rules.SpacerWidth / 2, layer.BaseHeight + 1.5, rules.SpacerWidth - 3, Math.Max(1, rules.SpacerThickness - 3)));
                    for (int slot = 0; slot < 8; slot++)
                        dc.DrawRectangle(layer.Spacers[slot] ? (layer.Comb > 0 ? new SolidColorBrush(Color.FromRgb(150, 150, 175)) : Brushes.Crimson) : null,
                            steel, new Rect(slots[slot], layer.BaseHeight + 1.5, 50, Math.Max(1, rules.SpacerThickness - 3)));
                }
            }
            if (basket.LayerSeparators != null)
                foreach (double y in basket.LayerSeparators)
                    dc.DrawLine(new Pen(new SolidColorBrush(Color.FromRgb(206, 216, 229)), 1 / scale), new Point(bounds.Left - 10, y), new Point(bounds.Right + 10, y));
            foreach (var profile in basket.Profiles)
            {
                if (profile.ColorRuns != null && profile.ColorRuns.Count > 0)
                    foreach (var run in profile.ColorRuns) dc.DrawGeometry(null, new Pen(run.Brush, 0.9 / scale), run.Outline);
                else dc.DrawGeometry(profile.IsProfileOutline || !basket.IsSchematic ? null : profile.Brush, new Pen(profile.Brush, 0.9 / scale), profile.Outline);
            }
            dc.Pop();
            if (hardware != null)
            {
                var title = new FormattedText(basket.DrawingTitle, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), 16, new SolidColorBrush(Color.FromRgb(40, 65, 95)), VisualTreeHelper.GetDpi(this).PixelsPerDip);
                var anchor = transform.Transform(new Point(hardware.Bounds.Left + hardware.Bounds.Width / 2, hardware.Bounds.Bottom - 75));
                dc.DrawText(title, new Point(anchor.X - title.Width / 2, anchor.Y - title.Height / 2));
            }
            if (basket.IsSchematic || basket.IsRecorded || basket.IsPlanned)
            {
                double lastY = double.NegativeInfinity;
                var rows = basket.Profiles.GroupBy(profile => profile.Layer).Select(group => new {
                    Group = group, Y = transform.Transform(new Point(group.First().DrawingBounds.Left, group.First().DrawingBounds.Top + group.First().DrawingBounds.Height / 2)).Y
                }).Where(row => row.Y >= 10 && row.Y <= ActualHeight - 10).OrderBy(row => row.Y).ToList();
                double labelGap = Math.Min(18, Math.Max(12, (ActualHeight - 20) / Math.Max(1, rows.Count)));
                for (int rowIndex = 0; rowIndex < rows.Count; rowIndex++)
                {
                    var layer = rows[rowIndex].Group;
                    double y = Math.Max(lastY + labelGap, Math.Min(rows[rowIndex].Y, ActualHeight - 10 - (rows.Count - 1 - rowIndex) * labelGap));
                    var display = BasketDisplayLabels.ForLayer(basket, layer.Key);
                    int comb = layer.First().CombNumber;
                    string quantity = display.Quantity;
                    string caption = string.Format("L{0}{1} · {2} pcs", layer.Key, comb > 0 ? " / C" + comb : "", quantity);
                    var label = new FormattedText(caption,
                        CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, (Brush)new BrushConverter().ConvertFromString(display.Color), VisualTreeHelper.GetDpi(this).PixelsPerDip);
                    dc.DrawText(label, new Point(10, y - label.Height / 2)); lastY = y;
                    if (showWeight)
                    {
                        var placement = basket.LayoutLayers.FirstOrDefault(item => item.Layer == layer.Key);
                        if (placement != null)
                        {
                            double weight = placement.ProfileWeightKg + placement.Spacers.Count(value => value) * basket.LayoutRules.SpacerWeight;
                            var weightLabel = new FormattedText(display.Weight ?? weight.ToString("N1", CultureInfo.CurrentCulture) + " kg", CultureInfo.CurrentCulture,
                                FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, (Brush)new BrushConverter().ConvertFromString(display.Color), VisualTreeHelper.GetDpi(this).PixelsPerDip);
                            dc.DrawText(weightLabel, new Point(ActualWidth - 80, y - weightLabel.Height / 2));
                        }
                    }
                }
            }
        }
    }
}
