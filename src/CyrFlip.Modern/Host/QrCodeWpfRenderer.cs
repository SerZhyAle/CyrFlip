#if !NETFRAMEWORK
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CyrFlip.Modern.Host
{
    /// <summary>
    /// Zero-dependency WPF <see cref="BitmapSource"/> renderer over <see cref="QrCodeMatrix"/> and
    /// crisp nearest-neighbor <see cref="Image"/> factory for <c>Sza.UiKit</c> link screens (CYRFLP-0604).
    /// </summary>
    internal static class QrCodeWpfRenderer
    {
        public static BitmapSource Render(QrCodeMatrix matrix, int modulePixels = 4, int quietZone = QrCodeMatrix.QuietZone)
        {
            if (matrix == null) throw new ArgumentNullException(nameof(matrix));
            byte[] pixels = matrix.RenderBgra32(modulePixels, quietZone, out int w, out int h);
            BitmapSource source = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
            source.Freeze();
            return source;
        }

        public static BitmapSource RenderText(string text, int targetPixels = 220)
        {
            QrCodeMatrix matrix = QrCodeMatrix.Encode(text ?? "", QrErrorCorrectionLevel.Medium);
            int totalModules = matrix.Size + QrCodeMatrix.QuietZone * 2;
            int modulePixels = Math.Max(2, targetPixels > 0 ? targetPixels / totalModules : 4);
            return Render(matrix, modulePixels, QrCodeMatrix.QuietZone);
        }

        /// <summary>Creates a crisp nearest-neighbor WPF <see cref="Image"/> hosting the current QR bitmap.</summary>
        public static FrameworkElement CreateQrImageControl(Func<QrCodeMatrix?> getMatrix, double displayEdge = 220)
        {
            var image = new Image
            {
                Width = displayEdge,
                Height = displayEdge,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Left,
                SnapsToDevicePixels = true,
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.NearestNeighbor);
            QrCodeMatrix? matrix = getMatrix();
            if (matrix != null)
            {
                int totalModules = matrix.Size + QrCodeMatrix.QuietZone * 2;
                int modulePixels = Math.Max(2, (int)Math.Floor(displayEdge / totalModules));
                image.Source = Render(matrix, modulePixels, QrCodeMatrix.QuietZone);
            }
            return image;
        }
    }
}
#endif
