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
                Check(defaultDrawing.FillPanel && !defaultDrawing.FillWidth && defaultViewport.ScrollableHeight < 1, "Default panel fit must show the complete basket without scrolling.");
                Check(defaultBounds.Top >= 0 && defaultBounds.Bottom <= defaultViewport.ViewportHeight && defaultBounds.Left >= 0 && defaultBounds.Right <= defaultViewport.ViewportWidth,
                    "Default fit clipped the basket frame.");
                Check(Math.Abs(defaultDrawing.ViewTransform.M11 + defaultDrawing.ViewTransform.M22) < 0.000001,
                    "Default basket fit must preserve profile proportions.");
                Check(defaultBounds.Width >= defaultViewport.ViewportWidth - 245 || defaultBounds.Height >= defaultViewport.ViewportHeight - 17,
                    "Default basket fit did not use the available area.");
                CheckAnnotations(defaultDrawing, defaultBounds);
                var panelCenter = new Point(original.Left + original.Width / 2, original.Top + original.Height / 2);
                Check(ReferenceEquals(defaultDrawing.ProfileAt(defaultDrawing.ViewTransform.Transform(panelCenter)), profile), "Default-view selection did not match the profile.");
                // Effective WPF sizes for operator displays using larger Windows text/DPI scaling.
                foreach (var size in new[] { new Size(1280, 680), new Size(1067, 590) })
                {
                    App.RenderContent((FrameworkElement)window.Content, (int)size.Width, (int)size.Height, path + ".operator-" + size.Width + ".png");
                    var frame = new MatrixTransform(defaultDrawing.ViewTransform).TransformBounds(BasketHardwareDrawing.Outline.Bounds);
                    Check(defaultViewport.ViewportHeight >= (size.Width >= 1200 ? 330 : 240),
                        "Operator layout did not reserve enough height for the basket.");
                    Check(defaultViewport.ScrollableHeight < 1 && frame.Left >= 0 && frame.Right <= defaultViewport.ViewportWidth
                        && frame.Top >= 0 && frame.Bottom <= defaultViewport.ViewportHeight,
                        "Operator layout clipped the complete basket.");
                    Check(Math.Abs(defaultDrawing.ViewTransform.M11 + defaultDrawing.ViewTransform.M22) < 0.000001,
                        "Operator layout distorted the profile aspect ratio.");
                    CheckAnnotations(defaultDrawing, frame);
                    var screenPoint = defaultDrawing.ViewTransform.Transform(panelCenter);
                    Check(ReferenceEquals(defaultDrawing.ProfileAt(screenPoint), profile), "Operator-layout profile hit testing is incorrect.");
                    var footer = window.EquipmentStatusButton.TranslatePoint(new Point(), (FrameworkElement)window.Content);
                    Check(footer.Y + window.EquipmentStatusButton.ActualHeight <= size.Height,
                        "Operator layout clipped the bottom status controls.");
                }
                Check(window.FindName("DestinationHoldBanner") == null, "Destination conflicts must not occupy basket layout space.");
                window.AlertBanner.Visibility = Visibility.Visible;
                window.ViewModel.AlertBannerTextText = "ERROR · Production refresh is unavailable; displayed data may be stale.";
                App.RenderContent((FrameworkElement)window.Content, 1067, 590, path + ".operator-alerts.png");
                Check(defaultViewport.ViewportHeight >= 150 && defaultViewport.ScrollableHeight < 1,
                    "Operator alerts displaced the basket out of view.");
                window.AlertBanner.Visibility = Visibility.Collapsed;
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
                App.RenderContent((FrameworkElement)window.Content, 1800, 900, path + ".fit-all.png");
                Check(viewport.ScrollableHeight < 1 && viewport.VerticalOffset < 1 && drawing.ViewTransform.M11 < widthMatrix.M11, "Fit all did not restore the full basket overview.");
                Check(Math.Abs(drawing.ViewTransform.M11 + drawing.ViewTransform.M22) < 0.000001, "Proportional overview stretched the profile.");
                CheckAnnotations(drawing, new MatrixTransform(drawing.ViewTransform).TransformBounds(BasketHardwareDrawing.Outline.Bounds));
                Check(ReferenceEquals(drawing.ProfileAt(drawing.ViewTransform.Transform(center)), profile), "Overview profile selection no longer matched geometry.");
                drawing.FitToWidth();
                App.RenderContent((FrameworkElement)window.Content, 1050, 700, path + ".fill-compact.png");
                Check(viewport.VerticalOffset >= viewport.ScrollableHeight - 1 && profile.DrawingBounds == original, "Resize/reset changed geometry or lost the loaded layers.");
            }
            finally { window.Close(); }
            VerifyPressDisplays(path);
            VerifyDenseLabels(path);
        }
        private static void VerifyDenseLabels(string path)
        {
            var basket = new BasketSnapshot { Number = 15, IsPlanned = true, WeightAvailable = true,
                LayoutRules = new LayoutRules(), Profiles = new List<ProfileSnapshot>(), LayoutLayers = new List<LayerPlacement>() };
            for (int layer = 1; layer <= 11; layer++)
            {
                double bottom = 130 + (layer - 1) * 28;
                basket.Profiles.Add(new ProfileSnapshot { So = "dense-label-fixture", Die = 101, Layer = layer, CombNumber = layer,
                    Quantity = 28, DrawnPieces = 30, Color = "#0099DD", IsProfileOutline = true,
                    Outline = new RectangleGeometry(new Rect(-550, bottom, 1100, 20)) });
                basket.LayoutLayers.Add(new LayerPlacement { Layer = layer, BaseHeight = bottom - 19.2, ProfileWeightKg = 177.5 });
            }
            var plan = new PlanSnapshot { SchemaVersion = 1, CapturedAt = "Dense layer labels", Baskets = new List<BasketSnapshot> { basket } };
            plan.Validate();
            var drawing = new BasketDrawing { Basket = basket };
            double smallFont = 0;
            foreach (int height in new[] { 220, 500 })
            {
                App.RenderContent(drawing, 950, height, path + ".dense-labels-" + height + ".png");
                Check(drawing.LayerAnnotations.Count == 11, "Automatic font sizing must retain all eleven layer labels.");
                foreach (var label in drawing.LayerAnnotations)
                {
                    Check(label.QuantityText.StartsWith("L" + label.Layer + " · ") && !label.QuantityText.Contains("/ C"),
                        "Layer captions must retain layer/quantity information and omit C1, C2, etc.");
                    Check(Math.Abs(label.QuantityBounds.Top + label.QuantityBounds.Height / 2 - label.AnchorY) < 0.1
                        && Math.Abs(label.WeightBounds.Top + label.WeightBounds.Height / 2 - label.AnchorY) < 0.1,
                        "Quantity and weight labels must stay level with the corresponding layer instead of fanning outward.");
                    Check(label.QuantityBounds.Left >= 0 && label.WeightBounds.Right <= drawing.ActualWidth,
                        "Automatically sized layer labels must fit the drawing's side margins.");
                }
                for (int i = 1; i < drawing.LayerAnnotations.Count; i++)
                {
                    Check(!drawing.LayerAnnotations[i - 1].QuantityBounds.IntersectsWith(drawing.LayerAnnotations[i].QuantityBounds)
                        && !drawing.LayerAnnotations[i - 1].WeightBounds.IntersectsWith(drawing.LayerAnnotations[i].WeightBounds),
                        "Automatically sized labels must not overlap on a short viewport.");
                }
                if (height == 220)
                {
                    smallFont = drawing.LayerAnnotations[0].FontSize;
                    Check(smallFont < 12, "A dense short basket must reduce the annotation font automatically.");
                }
                else { Check(drawing.LayerAnnotations[0].FontSize > smallFont, "Labels must grow again when the drawing has more space."); }
            }
        }
        private static void VerifyPressDisplays(string path)
        {
            var basket = new BasketSnapshot
            {
                Number = 56,
                IsPlanned = true,
                WeightAvailable = true,
                LayoutRules = new LayoutRules(),
                Profiles = new List<ProfileSnapshot>(),
                LayoutLayers = new List<LayerPlacement>()
            };
            for (int layer = 1; layer <= 6; layer++)
            {
                double bottom = 130 + (layer - 1) * 80;
                var shapes = new GeometryGroup();
                for (int column = 0; column < 23; column++)
                {
                    shapes.Children.Add(new RectangleGeometry(new Rect(-560 + column * 48, bottom, 42, 45)));
                }
                shapes.Freeze();
                basket.Profiles.Add(new ProfileSnapshot
                {
                    So = "press-display-fixture", Die = 3273, Layer = layer, CombNumber = layer * 2 - 1,
                    Quantity = 23, DrawnPieces = 23, UnitWeightKg = 9.05,
                    Color = "#0099DD", IsProfileOutline = true, Outline = shapes
                });
                basket.LayoutLayers.Add(new LayerPlacement { Layer = layer, BaseHeight = bottom - 19.2, ProfileWeightKg = 208.15 });
            }
            var plan = new PlanSnapshot { SchemaVersion = 1, CapturedAt = "Press display fixture", Baskets = new List<BasketSnapshot> { basket } };
            plan.Validate();
            var window = new MainWindow();
            window.SetPlan(plan, "Press display fixture");
            try
            {
                Check(window.WindowState == WindowState.Maximized, "The operator window must open within the screen's maximized work area.");
                // Native screen sizes, followed by content areas allowing 72 pixels
                // for the Windows taskbar and title bar on each press.
                foreach (var size in new[] { new Size(1360, 768), new Size(1152, 864), new Size(1360, 696), new Size(1152, 792) })
                {
                    App.RenderContent((FrameworkElement)window.Content, (int)size.Width, (int)size.Height,
                        path + ".press-" + size.Width + "x" + size.Height + ".png");
                    var drawing = window.Drawing;
                    var viewport = window.BasketViewport;
                    var matrix = drawing.ViewTransform;
                    var frame = new MatrixTransform(matrix).TransformBounds(BasketHardwareDrawing.Outline.Bounds);
                    Check(matrix.M11 > 0 && Math.Abs(matrix.M11 + matrix.M22) < 0.000001 && matrix.M12 == 0 && matrix.M21 == 0,
                        "Press display fit stretched or compressed the basket proportions at " + size + ".");
                    Check(drawing.FillPanel && viewport.ScrollableHeight < 1 && viewport.ScrollableWidth < 1
                        && frame.Left >= 0 && frame.Right <= viewport.ViewportWidth && frame.Top >= 0 && frame.Bottom <= viewport.ViewportHeight,
                        "Press display fit clipped the basket at " + size + ".");
                    Check(drawing.LayerAnnotations.Count == 6, "Press display fit lost a basket layer label.");
                    foreach (var annotation in drawing.LayerAnnotations)
                    {
                        Check(annotation.QuantityBounds.Left >= 0 && annotation.WeightBounds.Right <= drawing.ActualWidth
                            && annotation.QuantityBounds.Top >= 0 && annotation.QuantityBounds.Bottom <= drawing.ActualHeight
                            && annotation.WeightBounds.Top >= 0 && annotation.WeightBounds.Bottom <= drawing.ActualHeight,
                            "Press display fit clipped a layer label.");
                    }
                    for (int index = 1; index < drawing.LayerAnnotations.Count; index++)
                    {
                        Check(!drawing.LayerAnnotations[index - 1].QuantityBounds.IntersectsWith(drawing.LayerAnnotations[index].QuantityBounds)
                            && !drawing.LayerAnnotations[index - 1].WeightBounds.IntersectsWith(drawing.LayerAnnotations[index].WeightBounds),
                            "Press display fit overlapped adjacent layer labels.");
                    }
                    var profileBounds = basket.Profiles[0].DrawingBounds;
                    var projected = new MatrixTransform(matrix).TransformBounds(profileBounds);
                    Check(Math.Abs(projected.Width / projected.Height - profileBounds.Width / profileBounds.Height) < 0.000001,
                        "Press display fit changed the profile aspect ratio.");
                }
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
