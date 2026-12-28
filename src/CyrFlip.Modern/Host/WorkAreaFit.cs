using System;
using System.Drawing;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Interop;
using System.Windows.Threading;

namespace CyrFlip.Modern.Host
{
    /// <summary>
    /// Keeps a kit window inside the work area of its monitor on a small or narrow effective screen
    /// (CYRFLP-0485, CYRFLP-0498): a minimum size larger than the screen is lowered to it before initial
    /// placement, on load, on DPI changes, and after host scale changes, then the bounds are clamped and
    /// the window's own scrolling/wrapping takes what no longer fits.
    /// </summary>
    internal static class WorkAreaFit
    {
        internal readonly struct FitResult
        {
            internal FitResult(double minWidth, double minHeight, Rectangle clampedBounds)
            {
                MinWidth = minWidth;
                MinHeight = minHeight;
                ClampedBounds = clampedBounds;
            }

            internal double MinWidth { get; }
            internal double MinHeight { get; }
            internal Rectangle ClampedBounds { get; }
        }

        private const int WmEnterSizeMove = 0x0231;
        private const int WmExitSizeMove = 0x0232;

        internal static void Attach(Window window)
        {
            bool closed = false;
            bool movingAcrossDpi = false;
            void FitLater() => window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (!closed) Fit(window);
            }));

            window.SourceInitialized += (_, _) =>
            {
                if (closed) return;
                LowerMinimum(window);
                // A drag keeps its own copy of the window size and can restore it after the DPI-change fit,
                // so a move loop that crossed DPI is fitted once more when it ends (CYRFLP-0528).
                HwndSource.FromHwnd(ToolWindowHostBridge.GetHandle(window))?.AddHook(
                    (IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                    {
                        if (msg == WmEnterSizeMove)
                        {
                            movingAcrossDpi = false;
                        }
                        else if (msg == WmExitSizeMove && movingAcrossDpi)
                        {
                            movingAcrossDpi = false;
                            FitLater();
                        }
                        return IntPtr.Zero;
                    });
            };
            window.Loaded += (_, _) =>
            {
                if (!closed) Fit(window);
            };
            // WPF raises DpiChanged BEFORE it applies the rectangle Windows suggests, so a fit made here
            // would be overwritten with the old logical width (CYRFLP-0528): fit after it.
            window.DpiChanged += (_, _) =>
            {
                movingAcrossDpi = true;
                FitLater();
            };

            CyrFlipKitHost? host = KitBootstrap.CurrentHost;
            if (host != null)
            {
                EventHandler onScaleChanged = (_, _) => FitLater();
                host.ScaleChanged += onScaleChanged;
                window.Closed += (_, _) =>
                {
                    closed = true;
                    host.ScaleChanged -= onScaleChanged;
                };
            }
            else
            {
                window.Closed += (_, _) => closed = true;
            }
        }

        internal static FitResult ComputeFit(
            double currentMinWidth,
            double currentMinHeight,
            Rectangle bounds,
            Rectangle workArea,
            double dpiScaleX,
            double dpiScaleY)
        {
            if (workArea.Width <= 0 || workArea.Height <= 0 || dpiScaleX <= 0 || dpiScaleY <= 0)
                return new FitResult(currentMinWidth, currentMinHeight, bounds);

            double maxLogicalW = workArea.Width / dpiScaleX;
            double maxLogicalH = workArea.Height / dpiScaleY;
            double minW = double.IsFinite(currentMinWidth) ? Math.Min(currentMinWidth, maxLogicalW) : currentMinWidth;
            double minH = double.IsFinite(currentMinHeight) ? Math.Min(currentMinHeight, maxLogicalH) : currentMinHeight;
            Rectangle clamped = ScreenPlacement.Clamp(bounds, new[] { workArea });
            return new FitResult(minW, minH, clamped);
        }

        private static bool TryGetMetrics(Window window, out Rectangle area, out double sx, out double sy)
        {
            area = Rectangle.Empty;
            sx = 0;
            sy = 0;
            if (window.WindowState != System.Windows.WindowState.Normal) return false;
            IntPtr hwnd = ToolWindowHostBridge.GetHandle(window);
            if (hwnd == IntPtr.Zero) return false;
            area = Screen.FromHandle(hwnd).WorkingArea;
            if (area.Width <= 0 || area.Height <= 0) return false;
            (sx, sy) = ToolWindowHostBridge.GetDpiScale(window);
            return sx > 0 && sy > 0;
        }

        private static void LowerMinimum(Window window)
        {
            if (!TryGetMetrics(window, out Rectangle area, out double sx, out double sy)) return;
            double maxLogicalW = area.Width / sx;
            double maxLogicalH = area.Height / sy;
            if (double.IsFinite(window.MinWidth) && window.MinWidth > maxLogicalW)
                window.MinWidth = maxLogicalW;
            if (double.IsFinite(window.MinHeight) && window.MinHeight > maxLogicalH)
                window.MinHeight = maxLogicalH;
        }

        private static void Fit(Window window)
        {
            if (!TryGetMetrics(window, out Rectangle area, out double sx, out double sy)) return;
            Rectangle bounds = ToolWindowHostBridge.GetPhysicalBounds(window);
            FitResult fit = ComputeFit(window.MinWidth, window.MinHeight, bounds, area, sx, sy);
            if (double.IsFinite(window.MinWidth) && fit.MinWidth < window.MinWidth)
                window.MinWidth = fit.MinWidth;
            if (double.IsFinite(window.MinHeight) && fit.MinHeight < window.MinHeight)
                window.MinHeight = fit.MinHeight;

            Rectangle clamped = fit.ClampedBounds;
            if (clamped == bounds) return;
            if (clamped.Size != bounds.Size)
            {
                window.SizeToContent = SizeToContent.Manual;
                window.Width = clamped.Width / sx;
                window.Height = clamped.Height / sy;
            }
            window.Left = clamped.Left / sx;
            window.Top = clamped.Top / sy;
        }
    }
}
