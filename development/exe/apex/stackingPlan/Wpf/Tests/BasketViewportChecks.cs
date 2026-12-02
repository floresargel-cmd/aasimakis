using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;

namespace ApexStackPlan.Wpf
{
    internal static class BasketViewportChecks
    {
        private static void Check(bool value, string message)
        {
            if (!value)
            {
                throw new InvalidDataException(message);
            }
        }
        internal static void Verify(string path)
        {
            var profile = new ProfileSnapshot
            {
                So = "viewport-fixture",
                Die = 101,
                Layer = 1,
                Quantity = 1,
                DrawnPieces = 1,
                Color = "#0099DD",
                IsProfileOutline = true,
                Geometry = "M -500,130 L -450,130 -450,175 -500,175 Z"
            };
            var second = new ProfileSnapshot
            {
                So = "viewport-fixture-2",
                Die = 102,
                Layer = 2,
                Quantity = 1,
                DrawnPieces = 1,
                Color = "#0099DD",
                IsProfileOutline = true,
                Geometry = "M -500,177 L -450,177 -450,185 -500,185 Z"
            };
            var basket = new BasketSnapshot
            {
                Number = 115,
                IsPlanned = true,
                WeightAvailable = true,
                LayoutRules = new LayoutRules(),
                Profiles = new List<ProfileSnapshot> { profile, second },
                LayoutLayers = new List<LayerPlacement> { new LayerPlacement { Layer = 1, BaseHeight = 110, ProfileWeightKg = 5 }, new LayerPlacement { Layer = 2, BaseHeight = 160, ProfileWeightKg = 6 } }
            };
            var plan = new PlanSnapshot { SchemaVersion = 1, CapturedAt = "Viewport fixture", Baskets = new List<BasketSnapshot> { basket } };
            plan.Validate();
            Rect original = profile.DrawingBounds;
            var window = new MainWindow();
            window.SetPlan(plan, "Viewport fixture");
            try
            {
                App.RenderContent((FrameworkElement)window.Content, 1800, 900, path + ".default-fit.png");
                var defaultDrawing = window.Drawing;
                var defaultViewport = window.BasketViewport;
                var defaultBounds = new MatrixTransform(defaultDrawing.ViewTransform).TransformBounds(BasketHardwareDrawing.Outline.Bounds);
                Check(defaultDrawing.FillPanel && !defaultDrawing.FillWidth && window.FillPanelButton.IsChecked == true && defaultViewport.ScrollableHeight < 1, "Default panel fit must show the complete basket without scrolling.");
                Check(defaultBounds.Top >= 0 && defaultBounds.Bottom <= defaultViewport.ViewportHeight && defaultBounds.Left >= 0 && defaultBounds.Right <= defaultViewport.ViewportWidth,
                    "Default fit clipped the basket frame.");
                Check(defaultBounds.Width >= defaultViewport.ViewportWidth - 245 && Math.Abs(defaultDrawing.ViewTransform.M11 + defaultDrawing.ViewTransform.M22) > 0.01, "Panel fit did not use the available width and height.");
                Check(defaultBounds.Height >= defaultViewport.ViewportHeight - 17, "Default fit left unnecessary vertical padding.");
                CheckAnnotations(defaultDrawing, defaultBounds);
                var panelCenter = new Point(original.Left + original.Width / 2, original.Top + original.Height / 2);
                Check(ReferenceEquals(defaultDrawing.ProfileAt(defaultDrawing.ViewTransform.Transform(panelCenter)), profile), "Stretched-view selection did not match the profile.");
                profile.Quantity = profile.DrawnPieces = int.MaxValue;
                profile.CombNumber = 13;
                defaultDrawing.Basket = basket;
                App.RenderContent((FrameworkElement)window.Content, 1800, 900, path + ".long-label.png");
                var wideLabelFrame = new MatrixTransform(defaultDrawing.ViewTransform).TransformBounds(BasketHardwareDrawing.Outline.Bounds);
                CheckAnnotations(defaultDrawing, wideLabelFrame);
                foreach (var annotation in defaultDrawing.LayerAnnotations)
                {
                    Check(annotation.QuantityBounds.Left >= 0 && annotation.WeightBounds.Right <= defaultDrawing.ActualWidth, "Long layer quantities were clipped.");
                }

                profile.Quantity = profile.DrawnPieces = 1;
                profile.CombNumber = 0;
                defaultDrawing.FitToWidth();
                window.FillWidthButton.IsChecked = true;
                App.RenderContent((FrameworkElement)window.Content, 1800, 900, path + ".fill-width.png");
                var drawing = window.Drawing;
                var viewport = window.BasketViewport;
                var widthMatrix = drawing.ViewTransform;
                Check(drawing.FillWidth && viewport.ScrollableHeight > 10, "Wide basket was still constrained by viewport height.");
                Check(Math.Abs(widthMatrix.M11 + widthMatrix.M22) < 0.000001 && widthMatrix.M12 == 0 && widthMatrix.M21 == 0, "Width fit distorted profile proportions.");
                var hardware = new MatrixTransform(widthMatrix).TransformBounds(BasketHardwareDrawing.Outline.Bounds);
                Check(hardware.Left >= 0 && hardware.Right <= drawing.ActualWidth && hardware.Top >= 0 && hardware.Bottom <= drawing.ActualHeight, "Basket hardware was lost outside scrollable content.");
                Check(viewport.VerticalOffset >= viewport.ScrollableHeight - 1, "Initial width fit did not show the loaded layers.");
                var center = new Point(original.Left + original.Width / 2, original.Top + original.Height / 2);
                Check(ReferenceEquals(drawing.ProfileAt(widthMatrix.Transform(center)), profile), "Profile selection no longer matched enlarged geometry.");
                viewport.ScrollToVerticalOffset(viewport.ScrollableHeight / 3);
                viewport.UpdateLayout();
                double offset = viewport.VerticalOffset;
                drawing.Basket = basket;
                App.RenderContent((FrameworkElement)window.Content, 1800, 900, path + ".scrolled.png");
                Check(Math.Abs(viewport.VerticalOffset - offset) < 1, "Refreshing the same basket reset manual scrolling.");
                drawing.FitAll();
                window.FitAllButton.IsChecked = true;
                App.RenderContent((FrameworkElement)window.Content, 1800, 900, path + ".fit-all.png");
                Check(viewport.ScrollableHeight < 1 && viewport.VerticalOffset < 1 && drawing.ViewTransform.M11 < widthMatrix.M11, "Fit all did not restore the full basket overview.");
                Check(Math.Abs(drawing.ViewTransform.M11 + drawing.ViewTransform.M22) < 0.000001, "Proportional overview stretched the profile.");
                CheckAnnotations(drawing, new MatrixTransform(drawing.ViewTransform).TransformBounds(BasketHardwareDrawing.Outline.Bounds));
                Check(ReferenceEquals(drawing.ProfileAt(drawing.ViewTransform.Transform(center)), profile), "Overview profile selection no longer matched geometry.");
                drawing.FitToWidth();
                window.FillWidthButton.IsChecked = true;
                App.RenderContent((FrameworkElement)window.Content, 1050, 700, path + ".fill-compact.png");
                Check(viewport.VerticalOffset >= viewport.ScrollableHeight - 1 && profile.DrawingBounds == original, "Resize/reset changed geometry or lost the loaded layers.");
            }
            finally { window.Close(); }
        }
        private static void CheckAnnotations(BasketDrawing drawing, Rect frame)
        {
            Check(drawing.LayerAnnotations.Count == 2, "A layer annotation was lost.");
            foreach (var annotation in drawing.LayerAnnotations)
            {
                Check(Math.Abs(frame.Left - annotation.QuantityBounds.Right - 12) < 0.1 && Math.Abs(annotation.WeightBounds.Left - frame.Right - 12) < 0.1,
                    "Layer annotations are not beside the basket frame.");
                Check(annotation.QuantityBounds.Top >= 0 && annotation.QuantityBounds.Bottom <= drawing.ActualHeight && annotation.WeightBounds.Top >= 0 && annotation.WeightBounds.Bottom <= drawing.ActualHeight,
                    "Layer labels were clipped.");
                double worldCenter = annotation.Layer == 1 ? 152.5 : 181;
                Check(Math.Abs(annotation.AnchorY - drawing.ViewTransform.Transform(new Point(-500, worldCenter)).Y) < 0.1, "Layer leader points to the wrong level.");
            }
            Check(!drawing.LayerAnnotations[0].QuantityBounds.IntersectsWith(drawing.LayerAnnotations[1].QuantityBounds), "Adjacent layer labels overlap.");
        }
    }
}
