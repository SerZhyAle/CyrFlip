using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CyrFlip
{
    /// <summary>
    /// Live Win32 desktop inspection and covered window capture behind <c>window list</c>, <c>window wait</c>, and
    /// <c>screenshot window --covered</c> (ticket CYRFLP-0203). Runs on pool threads so the UI/keyboard-hook thread
    /// never blocks on another process's window or a PrintWindow render.
    /// </summary>
    internal sealed partial class CyrFlipContext
    {
        private Task<AppCommandResponse> RunWindowInspectCommand(AppCommandInvocation invocation)
        {
            int bound = invocation.Spec.TimeoutMs > 0 ? invocation.Spec.TimeoutMs : 10000;
            var cancel = new CancellationTokenSource(Math.Max(1000, bound - 1000));
            CancellationToken token = cancel.Token;
            var host = new WindowInspectCommandHost();
            Func<string, string> translate = T;
            Task<AppCommandResponse> work;
            switch (invocation.Spec.Name)
            {
                case "window list":
                    work = Task.Run(() => AppCommandsWindowInspect.WindowList(invocation, host, translate));
                    break;
                case "window wait":
                    work = Task.Run(() => AppCommandsWindowInspect.WindowWait(invocation, host, translate, token));
                    break;
                default:
                    work = Task.Run(() => AppCommandsWindowInspect.WindowRead(invocation, host, translate, token));
                    break;
            }
            work.ContinueWith(_ => cancel.Dispose(), TaskScheduler.Default);
            return work;
        }

        /// <summary>The live desktop behind the window inspection verbs - the running copy's and, since CYRFLP-0224, the caller's own process's.</summary>
        internal sealed class WindowInspectCommandHost : IWindowInspectCommandHost, IWindowFrameSource, IWindowAllSource, ITrayInspectHost
        {
            private readonly Stopwatch _clock = Stopwatch.StartNew();
            private bool _onScreenOnly;

            /// <summary>
            /// The window's own drawing, so another window over it cannot keep it "changing"; a window that refuses that
            /// is compared on screen from then on, since the two kinds of picture never match each other.
            /// </summary>
            public PixelImage? Frame(IntPtr window)
            {
                Bitmap? cropped = null;
                try
                {
                    if (!_onScreenOnly)
                    {
                        if (CaptureWindowCovered(window, out cropped, out _) == CaptureStart.Started)
                            return PixelImage.FromBitmap(cropped!);
                        cropped?.Dispose();
                        cropped = null;
                        _onScreenOnly = true;
                    }
                    return CaptureWindowOnScreen(window, out cropped, out _) == CaptureStart.Started
                        ? PixelImage.FromBitmap(cropped!)
                        : null;
                }
                finally { cropped?.Dispose(); }
            }

            public IReadOnlyList<DesktopWindowInfo> VisibleWindows() => CyrFlipContext.VisibleWindows();

            public IReadOnlyList<DesktopWindowDetail> AllVisibleWindows(uint? pidFilter = null, string? programFilter = null)
                => DesktopTrayProbe.AllVisibleWindows(pidFilter, programFilter);

            public string ReadDialogText(IntPtr window, CancellationToken token, out string[] buttons)
                => DesktopTrayProbe.ReadDialogText(window, token, out buttons);

            public IReadOnlyList<TrayIconInfo> TrayIcons() => DesktopTrayProbe.TrayIcons();

            public bool IsWindowReady(IntPtr window) => CyrFlipContext.IsWindowReady(window);

            public bool IsWindowElevated(IntPtr window) => CyrFlipContext.IsWindowElevated(window);

            public WindowReadResult ReadWindow(IntPtr window, CancellationToken token)
                => WindowUiaReader.ReadWindow(window, token);

            public long ElapsedMs() => _clock.ElapsedMilliseconds;

            public Task DelayAsync(int milliseconds, CancellationToken token) => Task.Delay(milliseconds, token);
        }

        internal static List<DesktopWindowInfo> VisibleWindows()
        {
            Screen[] screens = Screen.AllScreens;
            var windows = new List<DesktopWindowInfo>();
            WindowInterop.EnumWindows((hwnd, _) =>
            {
                if (!WindowInterop.IsWindowVisible(hwnd)) return true;
                if (WindowInterop.DwmGetWindowAttribute(hwnd, WindowInterop.DWMWA_CLOAKED,
                        out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                    return true;

                var titleBuf = new StringBuilder(512);
                WindowInterop.GetWindowText(hwnd, titleBuf, titleBuf.Capacity);
                if (titleBuf.Length == 0) return true;

                WindowInterop.GetWindowThreadProcessId(hwnd, out uint pid);
                bool minimized = WindowInterop.IsIconic(hwnd);
                int x, y, width, height;
                if (!minimized)
                {
                    WindowInterop.RECT rect;
                    if (WindowInterop.DwmGetWindowAttribute(hwnd, WindowInterop.DWMWA_EXTENDED_FRAME_BOUNDS,
                            out rect, Marshal.SizeOf(typeof(WindowInterop.RECT))) != 0
                        && !WindowInterop.GetWindowRect(hwnd, out rect))
                        return true;
                    x = rect.Left;
                    y = rect.Top;
                    width = rect.Right - rect.Left;
                    height = rect.Bottom - rect.Top;
                    if (width <= 0 || height <= 0) return true;
                }
                else
                {
                    var placement = new WindowInterop.WINDOWPLACEMENT
                    {
                        length = Marshal.SizeOf(typeof(WindowInterop.WINDOWPLACEMENT)),
                    };
                    if (WindowInterop.GetWindowPlacement(hwnd, ref placement))
                    {
                        x = placement.rcNormalPosition.Left;
                        y = placement.rcNormalPosition.Top;
                        width = Math.Max(0, placement.rcNormalPosition.Right - placement.rcNormalPosition.Left);
                        height = Math.Max(0, placement.rcNormalPosition.Bottom - placement.rcNormalPosition.Top);
                    }
                    else
                    {
                        x = 0; y = 0; width = 0; height = 0;
                    }
                }

                int screenIndex = 0;
                bool primary = false;
                try
                {
                    Screen owner = Screen.FromHandle(hwnd);
                    for (int i = 0; i < screens.Length; i++)
                    {
                        if (string.Equals(screens[i].DeviceName, owner.DeviceName, StringComparison.Ordinal))
                        {
                            screenIndex = i + 1;
                            primary = screens[i].Primary;
                            break;
                        }
                    }
                }
                catch
                {
                    // A monitor list can change mid-walk; leave screen=0 rather than dropping the window.
                }

                string program = pid == 0 ? "" : (RemoteDesktop.TryGetProcessBaseName(pid) ?? "");
                windows.Add(new DesktopWindowInfo(hwnd, pid, titleBuf.ToString(), program,
                    x, y, width, height, minimized, screenIndex, primary));
                return true;
            }, IntPtr.Zero);
            return windows;
        }

        internal static bool IsWindowReady(IntPtr window)
        {
            if (!WindowInterop.IsWindow(window) || !WindowInterop.IsWindowVisible(window) || WindowInterop.IsIconic(window))
                return false;
            if (WindowInterop.IsHungAppWindow(window)) return false;

            IntPtr answered = WindowInterop.SendMessageTimeout(window, WindowInterop.WM_NULL,
                IntPtr.Zero, IntPtr.Zero, WindowInterop.SMTO_ABORTIFHUNG, 250, out _);
            if (answered != IntPtr.Zero) return true;

            int err = Marshal.GetLastWin32Error();
            if (err == WindowInterop.ERROR_ACCESS_DENIED)
                return !WindowInterop.IsHungAppWindow(window);
            return false;
        }

        internal static bool IsWindowElevated(IntPtr window)
        {
            if (IsCurrentProcessElevated()) return false;
            WindowInterop.GetWindowThreadProcessId(window, out uint pid);
            if (pid == 0) return false;

            IntPtr proc = IntPtr.Zero;
            IntPtr token = IntPtr.Zero;
            try
            {
                proc = WindowInterop.OpenProcess(WindowInterop.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (proc == IntPtr.Zero)
                    return Marshal.GetLastWin32Error() == WindowInterop.ERROR_ACCESS_DENIED;
                if (!WindowInterop.OpenProcessToken(proc, WindowInterop.TOKEN_QUERY, out token))
                    return Marshal.GetLastWin32Error() == WindowInterop.ERROR_ACCESS_DENIED;
                if (WindowInterop.GetTokenInformation(token, WindowInterop.TokenElevation,
                        out int elevated, sizeof(int), out _))
                    return elevated != 0;
                return false;
            }
            finally
            {
                if (token != IntPtr.Zero) WindowInterop.CloseHandle(token);
                if (proc != IntPtr.Zero) WindowInterop.CloseHandle(proc);
            }
        }

        private static bool IsCurrentProcessElevated()
        {
            IntPtr token = IntPtr.Zero;
            try
            {
                if (!WindowInterop.OpenProcessToken(WindowInterop.GetCurrentProcess(), WindowInterop.TOKEN_QUERY, out token))
                    return false;
                if (WindowInterop.GetTokenInformation(token, WindowInterop.TokenElevation,
                        out int elevated, sizeof(int), out _))
                    return elevated != 0;
                return false;
            }
            finally
            {
                if (token != IntPtr.Zero) WindowInterop.CloseHandle(token);
            }
        }

        internal static bool TryWindowMonitorDpi(IntPtr window, out uint dpi)
        {
            dpi = 0;
            IntPtr monitor = WindowInterop.MonitorFromWindow(window, WindowInterop.MONITOR_DEFAULTTONEAREST);
            if (monitor != IntPtr.Zero
                && WindowInterop.GetDpiForMonitor(monitor, WindowInterop.MDT_EFFECTIVE_DPI, out uint effective, out _) == 0
                && effective > 0)
            {
                dpi = effective;
                return true;
            }
            return false;
        }

        internal static uint WindowMonitorDpi(IntPtr window)
            => TryWindowMonitorDpi(window, out uint dpi) ? dpi : 96u;

        /// <summary>
        /// Physical pixels per pixel the window draws (tickets CYRFLP-0231, CYRFLP-0239): 1 unless Windows
        /// DPI-virtualizes the window (<c>GetDpiForWindow</c> differs from the monitor's effective DPI).
        /// </summary>
        internal static double WindowRenderFactor(IntPtr window)
        {
            uint own;
            try { own = WindowInterop.GetDpiForWindow(window); }
            catch (EntryPointNotFoundException) { return 1.0; }
            if (own == 0 || !TryWindowMonitorDpi(window, out uint monitorDpi)) return 1.0;
            return WindowCaptureAnalysis.RenderFactor(monitorDpi, own);
        }

        private static bool TryLogicalWindowSize(IntPtr window, out int width, out int height)
        {
            width = 0;
            height = 0;
            IntPtr context;
            int awareness;
            try
            {
                context = WindowInterop.GetWindowDpiAwarenessContext(window);
                if (context == IntPtr.Zero) return false;
                awareness = WindowInterop.GetAwarenessFromDpiAwarenessContext(context);
            }
            catch (EntryPointNotFoundException) { return false; }

            if (awareness == 2) return false;

            IntPtr previous = WindowInterop.SetThreadDpiAwarenessContext(context);
            if (previous == IntPtr.Zero) return false;
            try
            {
                if (!WindowInterop.GetWindowRect(window, out WindowInterop.RECT lr))
                    return false;
                int lw = lr.Right - lr.Left;
                int lh = lr.Bottom - lr.Top;
                if (lw <= 0 || lh <= 0) return false;
                width = lw;
                height = lh;
                return true;
            }
            finally
            {
                WindowInterop.SetThreadDpiAwarenessContext(previous);
            }
        }

        private CaptureStart BeginCoveredWindowCapture(IntPtr window, out Bitmap? cropped, out DateTime started,
            Rectangle? controlScreenRect = null, bool clientOnly = false)
        {
            cropped = null;
            started = DateTime.Now;
            if (_disposed || CaptureBusy) return CaptureStart.Busy;
            return CaptureWindowCovered(window, out cropped, out started, controlScreenRect, clientOnly: clientOnly);
        }

        /// <summary>
        /// The covered window render without the running copy's busy state (tickets CYRFLP-0224, CYRFLP-0236, CYRFLP-0239):
        /// <c>PrintWindow</c> over a canary-filled surface, scaled up automatically when Windows DPI-virtualizes the target
        /// window, and cropped to the DWM frame, client area (<paramref name="clientOnly"/>), or named control.
        /// The running copy calls it after its busy check; the caller's own process (<c>forward: never</c>, APP-COMMANDS 0.7
        /// section 11) calls it directly. Any thread but the keyboard hook's.
        /// </summary>
        internal static CaptureStart CaptureWindowCovered(IntPtr window, out Bitmap? cropped, out DateTime started,
            Rectangle? controlScreenRect = null, bool clientOnly = false)
        {
            cropped = null;
            started = DateTime.Now;
            if (!WindowInterop.IsWindow(window) || !WindowInterop.IsWindowVisible(window) || WindowInterop.IsIconic(window))
                return CaptureStart.WindowHidden;
            if (WindowInterop.DwmGetWindowAttribute(window, WindowInterop.DWMWA_CLOAKED,
                    out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return CaptureStart.WindowHidden;

            if (WindowInterop.GetWindowDisplayAffinity(window, out uint affinity) && affinity != 0)
                return CaptureStart.CoveredRefused;

            if (!WindowInterop.GetWindowRect(window, out WindowInterop.RECT wr))
                return CaptureStart.WindowHidden;
            int w = wr.Right - wr.Left;
            int h = wr.Bottom - wr.Top;
            if (w <= 0 || h <= 0) return CaptureStart.WindowHidden;
            if (w > WindowCaptureAnalysis.MaxCoveredSide || h > WindowCaptureAnalysis.MaxCoveredSide)
                return CaptureStart.GrabFailed;

            double renderFactor = WindowRenderFactor(window);
            bool virtualized = WindowCaptureAnalysis.IsVirtualized(renderFactor);
            int logicalW = 0;
            int logicalH = 0;
            if (virtualized)
                TryLogicalWindowSize(window, out logicalW, out logicalH);
            Size rawSize = WindowCaptureAnalysis.RawRenderSize(w, h, renderFactor, logicalW, logicalH);
            if (rawSize.IsEmpty) return CaptureStart.GrabFailed;

            started = DateTime.Now;
            Bitmap? raw = null;
            try
            {
                raw = new Bitmap(rawSize.Width, rawSize.Height, PixelFormat.Format32bppRgb);
                using (Graphics g = Graphics.FromImage(raw))
                {
                    // Canary fill detects windows that accept PrintWindow without painting any pixel.
                    g.Clear(WindowCaptureAnalysis.CoveredCanaryColor);
                    IntPtr hdc = g.GetHdc();
                    bool ok;
                    try
                    {
                        ok = WindowInterop.PrintWindow(window, hdc, WindowInterop.PW_RENDERFULLCONTENT);
                    }
                    finally
                    {
                        g.ReleaseHdc(hdc);
                    }
                    if (!ok)
                        return IsWindowElevated(window) ? CaptureStart.WindowElevated : CaptureStart.CoveredRefused;
                }

                CoveredFrameState state = WindowCaptureAnalysis.AnalyzeBitmap(raw, 255, 0, 255);
                if (state != CoveredFrameState.Ok)
                    return IsWindowElevated(window) ? CaptureStart.WindowElevated : CaptureStart.CoveredRefused;

                // A right-to-left window hands PrintWindow its surface before Windows mirrors it (ticket CYRFLP-0231).
                if ((WindowInterop.GetWindowLong(window, WindowInterop.GWL_EXSTYLE) & 0x00400000 /* WS_EX_LAYOUTRTL */) != 0)
                    raw.RotateFlip(RotateFlipType.RotateNoneFlipX);

                if (raw.Width != w || raw.Height != h)
                {
                    var stretched = new Bitmap(w, h, PixelFormat.Format32bppRgb);
                    using (Graphics g = Graphics.FromImage(stretched))
                    using (var wrap = new ImageAttributes())
                    {
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                        wrap.SetWrapMode(System.Drawing.Drawing2D.WrapMode.TileFlipXY);
                        g.DrawImage(raw, new Rectangle(0, 0, w, h), 0, 0, raw.Width, raw.Height,
                            GraphicsUnit.Pixel, wrap);
                    }
                    raw.Dispose();
                    raw = stretched;
                }

                var winRect = new Rectangle(wr.Left, wr.Top, w, h);
                Rectangle crop;
                if (clientOnly)
                {
                    Rectangle clientScreen = WindowClientScreenRect(window);
                    crop = controlScreenRect.HasValue
                        ? WindowCaptureAnalysis.ControlCropInWindow(winRect, clientScreen, controlScreenRect.Value)
                        : WindowCaptureAnalysis.ClientCropInWindow(winRect, clientScreen);
                    if (crop.Width <= 0 || crop.Height <= 0)
                        return controlScreenRect.HasValue ? CaptureStart.ControlOffscreen : CaptureStart.WindowHidden;
                }
                else
                {
                    WindowInterop.RECT dwmRect;
                    Rectangle ext = WindowInterop.DwmGetWindowAttribute(window, WindowInterop.DWMWA_EXTENDED_FRAME_BOUNDS,
                        out dwmRect, Marshal.SizeOf(typeof(WindowInterop.RECT))) == 0
                        ? new Rectangle(dwmRect.Left, dwmRect.Top, dwmRect.Right - dwmRect.Left, dwmRect.Bottom - dwmRect.Top)
                        : Rectangle.Empty;
                    crop = controlScreenRect.HasValue
                        ? WindowCaptureAnalysis.ControlCropInWindow(winRect, ext, controlScreenRect.Value)
                        : WindowCaptureAnalysis.FrameCropInWindow(winRect, ext);
                    if (crop.Width <= 0 || crop.Height <= 0)
                        return CaptureStart.ControlOffscreen;
                }
                cropped = ScreenCapture.Crop(raw, new Rectangle(0, 0, w, h), crop);
                return CaptureStart.Started;
            }
            catch
            {
                cropped?.Dispose();
                cropped = null;
                return CaptureStart.GrabFailed;
            }
            finally
            {
                raw?.Dispose();
            }
        }
    }
}
