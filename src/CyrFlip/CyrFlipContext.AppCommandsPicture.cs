using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;

namespace CyrFlip
{
    /// <summary>
    /// The live side of the picture verbs (ticket CYRFLP-0228) and of <c>window wait --still-ms</c>: the window list and
    /// the capture cores the window and screenshot verbs already use, and Windows' text recognition. It runs in the
    /// caller's own process and, for <c>window wait</c>, in the running copy - on pool threads either way.
    /// </summary>
    internal sealed partial class CyrFlipContext
    {
        internal sealed class PictureCommandHost : IPictureCommandHost
        {
            public ScreenshotSaver Saver { get; } = new ScreenshotSaver();

            public IReadOnlyList<DesktopWindowInfo> VisibleWindows() => CyrFlipContext.VisibleWindows();

            public CaptureStart CaptureWindow(IntPtr window, bool covered, out PixelImage? picture, out Point origin)
            {
                picture = null;
                origin = Point.Empty;
                Bitmap? cropped = null;
                try
                {
                    CaptureStart start = covered
                        ? CaptureWindowCovered(window, out cropped, out _)
                        : CaptureWindowOnScreen(window, out cropped, out _);
                    if (start != CaptureStart.Started) return start;
                    picture = PixelImage.FromBitmap(cropped!);
                    if (!covered) origin = ClippedOrigin(window);
                    return start;
                }
                finally { cropped?.Dispose(); }
            }

            public IReadOnlyList<string> OcrLanguages() => WindowsOcr.Languages();

            public int OcrMaxSide() => WindowsOcr.MaxImageDimension();

            public List<OcrLine> Recognize(PixelImage picture, string language, CancellationToken token)
                => WindowsOcr.Recognize(picture, language, token);

            /// <summary>
            /// How far the on-screen picture's corner lies inside the window's visible frame: 0,0 unless the window reaches
            /// past the left or top edge of the screens, where the picture starts at the edge.
            /// </summary>
            internal static Point ClippedOrigin(IntPtr window)
            {
                WindowInterop.RECT frame;
                if (WindowInterop.DwmGetWindowAttribute(window, WindowInterop.DWMWA_EXTENDED_FRAME_BOUNDS,
                        out frame, Marshal.SizeOf(typeof(WindowInterop.RECT))) != 0
                    && !WindowInterop.GetWindowRect(window, out frame))
                    return Point.Empty;
                Rectangle screen = ScreenCapture.VirtualScreen;
                return new Point(Math.Max(0, screen.X - frame.Left), Math.Max(0, screen.Y - frame.Top));
            }
        }
    }
}
