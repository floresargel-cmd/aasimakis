using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ApexStackPlan.Wpf
{
    internal static class BasketWeightWarningChecks
    {
        private static void Check(bool value, string message)
        {
            if (!value)
            {
                throw new InvalidDataException(message);
            }
        }
        private static BasketSnapshot Basket(double weight)
        {
            return new BasketSnapshot
            {
                Number = 115,
                SourceBasketId = 115,
                PlanSequence = 1,
                IsPlanned = true,
                WeightAvailable = true,
                WeightKg = weight,
                WeightLimitKg = 1750,
                LayoutRules = new LayoutRules(),
                LayoutLayers = new List<LayerPlacement> { new LayerPlacement { Layer = 1, BaseHeight = 117.5, ProfileHeight = 70, ProfileWeightKg = weight } },
                Profiles = new List<ProfileSnapshot> { new ProfileSnapshot { IsRecorded=true, So="overweight-visual-fixture", Die=101, Layer=1, Quantity=1, DrawnPieces=1, UnitWeightKg=weight,
                    Color="#0099DD", IsProfileOutline=true, Geometry="M -600,140 L 550,140 550,210 -600,210 Z" } }
            };
        }
        private static PlanSnapshot Plan(BasketSnapshot basket)
        {
            var plan = new PlanSnapshot { SchemaVersion = 1, CapturedAt = "Visual verification fixture", Baskets = new List<BasketSnapshot> { basket } };
            plan.Validate();
            return plan;
        }
        private static bool HasWarningBackground(BasketDrawing drawing)
        {
            int width = (int)drawing.ActualWidth, height = (int)drawing.ActualHeight;
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(drawing);
            var pixels = new byte[width * height * 4];
            bitmap.CopyPixels(pixels, width * 4, 0);
            int count = 0;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                if (pixels[i] == 242 && pixels[i + 1] == 244 && pixels[i + 2] == 255 && pixels[i + 3] == 255)
                {
                    count++;
                }
            }

            return count > 500;
        }
        internal static void Verify(string path)
        {
            Check(!BasketWeightWarning.IsOverweight(null), "Empty selection raised an overweight warning.");
            foreach (double weight in new[] { 0.0, 1749.9, 1750, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
            {
                Check(!Basket(weight).IsOverweight, "Below/equal/unknown weight raised an overweight warning.");
            }

            var over = Basket(1800);
            Check(over.IsOverweight && BasketWeightWarning.Message(over).Contains("OVERWEIGHT"), "Known overweight basket was not flagged.");
            over.WeightKg = 1700;
            Check(over.IsOverweight && BasketWeightWarning.Message(over).Contains("loaded " + 1800.0.ToString("N1")), "Loaded overweight must be detected even when the planned layout total is below the limit.");
            var plannedOnly = Basket(1700);
            plannedOnly.WeightKg = 1900;
            Check(!plannedOnly.IsOverweight, "A planned total above the limit must not trigger a loaded-weight warning.");
            plannedOnly.Profiles[0].IsRecorded = false;
            Check(!plannedOnly.IsOverweight, "An entirely future basket must not trigger a loaded-weight warning.");
            var withSpacers = Basket(1750);
            withSpacers.IsPlanned = false;
            withSpacers.IsRecorded = true;
            withSpacers.LayoutLayers[0].Spacers[0] = true;
            Check(withSpacers.IsOverweight, "Recorded loaded spacers must count toward the overweight threshold.");
            foreach (double limit in new[] { 0.0, -1, double.NaN, double.PositiveInfinity })
            {
                var invalid = Basket(1800);
                invalid.WeightLimitKg = limit;
                Check(!invalid.IsOverweight, "Invalid limit fabricated an overweight warning.");
            }
            var unknown = Basket(1800);
            unknown.WeightAvailable = false;
            Check(!unknown.IsOverweight, "Unknown basket weight was presented as confirmed overweight.");
            var window = new MainWindow();
            try
            {
                window.SetPlan(Plan(over), "Overweight visual fixture");
                App.RenderPreview(window, path + ".overweight.png");
                Check(window.BasketWeightWarningText.Visibility == Visibility.Visible && window.BasketWeightWarningText.Text == BasketWeightWarning.Message(over), "Overweight message was not visible.");
                Check(ReferenceEquals(window.BasketSummary.Foreground, BasketWeightWarning.TextBrush), "Basket weight text did not turn red.");
                Check(HasWarningBackground(window.Drawing) && BasketWeightWarning.Background.IsFrozen, "The drawing did not render its cached warning background.");
                var tab = window.Baskets.ItemContainerGenerator.ContainerFromItem(over) as ListBoxItem;
                var chrome = tab?.Template.FindName("Chrome", tab) as Border;
                Check(chrome != null && ((SolidColorBrush)chrome.Background).Color == Color.FromRgb(255, 235, 232), "Overweight basket tab was not marked.");
                App.RenderContent((FrameworkElement)window.Content, 1050, 700, path + ".overweight-compact.png");
                Check(window.BasketWeightWarningText.ActualWidth > 0 && window.BasketWeightWarningText.ActualHeight > 0 && window.BasketViewport.ScrollableHeight < 1, "Compact warning displaced the basket out of its viewport.");
                var normal = Basket(1750);
                normal.WeightKg = 1900;
                window.SetPlan(Plan(normal), "At-limit visual fixture");
                App.RenderPreview(window, path + ".weight-restored.png");
                Check(window.BasketWeightWarningText.Visibility == Visibility.Collapsed && window.BasketWeightWarningText.Text.Length == 0 && !HasWarningBackground(window.Drawing), "Warning remained after refreshed basket returned to its limit.");
                Check(!ReferenceEquals(window.BasketSummary.Foreground, BasketWeightWarning.TextBrush), "Normal weight text remained red.");
                window.SetPlan(Plan(unknown), "Unknown-weight visual fixture");
                App.RenderPreview(window, path + ".weight-unknown.png");
                Check(window.BasketWeightWarningText.Visibility == Visibility.Collapsed && !HasWarningBackground(window.Drawing), "Unknown weight retained a stale warning.");
                window.SetPlan(new PlanSnapshot { Baskets = new List<BasketSnapshot>() }, "Empty visual fixture");
                Check(window.BasketWeightWarningText.Visibility == Visibility.Collapsed, "Empty basket selection retained the warning.");
            }
            finally { window.Close(); }
        }
    }
}
