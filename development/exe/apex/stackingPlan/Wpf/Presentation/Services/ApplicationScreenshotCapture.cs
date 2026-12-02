using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ApexStackPlan.Wpf
{
    internal static class ApplicationScreenshotCapture
    {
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
