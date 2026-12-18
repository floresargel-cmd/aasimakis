using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ApexStackPlan.Wpf
{
    internal static class ApplicationScreenshotCapture
    {
        internal static FrameworkElement CreateAlertView(OperatorAlert alert, FrameworkElement applicationContent = null)
        {
            var panel = new Grid { Width = 1400, Height = 950, Background = Brushes.White };
            panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            panel.RowDefinitions.Add(new RowDefinition());
            var header = new TextBlock
            {
                Text = "Production Stacking Plan WPF\nTime: " + alert.Time.ToString("yyyy-MM-dd HH:mm:ss")
                    + " · Workstation: " + Environment.MachineName + " · Press: " + alert.Press + "\n" + alert.Message,
                FontSize = 20, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(20),
                Foreground = alert.Severity == "Error" ? Brushes.DarkRed : Brushes.Black
            };
            panel.Children.Add(header);
            FrameworkElement evidence;
            if (alert.EvidenceBasket != null)
            {
                // Render the recorded basket that raised the event, independently
                // of the selected future basket, view mode, zoom or UI refresh.
                evidence = new BasketDrawing { Basket = alert.EvidenceBasket, Margin = new Thickness(12) };
            }
            else if (applicationContent != null && applicationContent.ActualWidth > 0 && applicationContent.ActualHeight > 0)
            {
                applicationContent.UpdateLayout();
                evidence = new Border { Background = new VisualBrush(applicationContent) { Stretch = Stretch.Uniform } };
            }
            else
            {
                evidence = new TextBlock { Text = "Application view unavailable for this press.", Margin = new Thickness(20), FontSize = 18 };
            }
            Grid.SetRow(evidence, 1);
            panel.Children.Add(evidence);
            return panel;
        }
        internal static byte[] CaptureAlert(OperatorAlert alert, FrameworkElement applicationContent = null)
        {
            var view = CreateAlertView(alert, applicationContent);
            view.Measure(new Size(view.Width, view.Height));
            view.Arrange(new Rect(0, 0, view.Width, view.Height));
            view.UpdateLayout();
            return Capture(view);
        }
        internal static byte[] Capture(FrameworkElement content)
        {
            double width = content.ActualWidth, height = content.ActualHeight;
            if (width <= 0 || height <= 0)
            {
                return null;
            }

            double scale = Math.Min(1, Math.Min(1600 / width, 1000 / height));
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
            {
                context.DrawRectangle(new VisualBrush(content), null, new Rect(0, 0, width * scale, height * scale));
            }

            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale), 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = new MemoryStream())
            {
                encoder.Save(stream);
                return stream.ToArray();
            }
        }
    }
}
