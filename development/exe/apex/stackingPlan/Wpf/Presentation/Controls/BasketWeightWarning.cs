using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace ApexStackPlan.Wpf
{
    internal static class BasketWeightWarning
    {
        internal static readonly Brush TextBrush = FrozenBrush(180, 35, 24);
        internal static readonly Brush HeaderBrush = FrozenBrush(255, 235, 232);
        internal static readonly Brush BorderBrush = FrozenBrush(217, 146, 137);
        private static readonly Lazy<Brush> background = new Lazy<Brush>(CreateBackground);
        internal static Brush Background
        {
            get
            {
                return background.Value;
            }
        }
        private static Brush FrozenBrush(byte red, byte green, byte blue)
        {
            var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
            brush.Freeze();
            return brush;
        }
        private static bool Finite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }
        internal static bool IsOverweight(BasketSnapshot basket)
        {
            return basket != null && basket.WeightAvailable && Finite(basket.WeightKg) && Finite(basket.WeightLimitKg) && basket.WeightLimitKg > 0 && basket.WeightKg > basket.WeightLimitKg;
        }
        internal static string Message(BasketSnapshot basket)
        {
            if (!IsOverweight(basket))
            {
                return "";
            }

            double excess = basket.WeightKg - basket.WeightLimitKg;
            return string.Format(CultureInfo.CurrentCulture, "OVERWEIGHT · Calculated {0:N1} kg · Limit {1:N1} kg · Over by {2}",
                basket.WeightKg, basket.WeightLimitKg, excess < 0.1 ? "< 0.1 kg" : excess.ToString("N1", CultureInfo.CurrentCulture) + " kg");
        }
        private static Brush CreateBackground()
        {
            var tile = new DrawingGroup();
            using (var dc = tile.Open())
            {
                dc.DrawRectangle(FrozenBrush(255, 244, 242), null, new Rect(0, 0, 360, 220));
                var watermark = new FormattedText("MAX WEIGHT", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), 32, FrozenBrush(235, 202, 197), 1);
                dc.PushTransform(new RotateTransform(-25, 180, 110));
                dc.DrawText(watermark, new Point(180 - watermark.Width / 2, 110 - watermark.Height / 2));
                dc.Pop();
            }
            tile.Freeze();
            var brush = new DrawingBrush(tile) { TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, 360, 220), Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top };
            brush.Freeze();
            return brush;
        }
    }
}
