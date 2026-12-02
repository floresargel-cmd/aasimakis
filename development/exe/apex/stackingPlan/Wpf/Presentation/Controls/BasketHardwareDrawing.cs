using System;
using System.IO;
using System.Threading;
using System.Windows.Media;

namespace ApexStackPlan.Wpf
{
    internal static class BasketHardwareDrawing
    {
        private static readonly Lazy<Geometry> outline = new Lazy<Geometry>(Load);
        internal static Geometry Outline
        {
            get
            {
                return outline.Value;
            }
        }

        private static Geometry Load()
        {
            // Same source as Qt's :/dxfs/basketSide.dxf. Preserve X coordinates
            // and place the drawing's minimum Y at zero, as dxf.cpp does.
            using (var stream = typeof(BasketHardwareDrawing).Assembly.GetManifestResourceStream("ApexStackPlan.Wpf.basketSide.dxf"))
            {
                if (stream == null)
                {
                    throw new InvalidDataException("The bundled basket hardware drawing is missing.");
                }

                using (var reader = new StreamReader(stream))
                {
                    return DxfProfileStore.Read(reader, 0, CancellationToken.None, false, 20, false);
                }
            }
        }
    }
}
