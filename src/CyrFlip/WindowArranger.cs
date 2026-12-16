using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace CyrFlip
{
    /// <summary>
    /// The Windows side of the arranging verbs (ticket CYRFLP-0226): measures a window the way <c>window list</c> does,
    /// changes its show state, asks for the front with one plain request, moves and sizes it, and closes it politely.
    /// It never forces anything: no <c>AttachThreadInput</c>, no always-on-top flash, no process is ended. It runs on the
    /// pool, never on the UI thread, and a window whose program is hung is not touched.
    /// </summary>
    internal static class WindowArranger
    {
        /// <summary>How long a state change may take before the window is measured as it is.</summary>
        internal const int StateSettleMs = 1000;
        /// <summary>How long Windows gets to make a window the foreground window after the one request (as the selection verbs wait).</summary>
        internal const int FrontSettleMs = 1500;
        /// <summary>A window that re-wraps its menu or rescales on another monitor needs more than one pass; three are enough.</summary>
        internal const int MaxPlacePasses = 3;
        private const int PollMs = 25;
        private const int StableGapMs = 40;
        private const int StableMaxMs = 500;
        /// <summary>A dialog must stay open this long before a close answers that it is waiting - a program may confirm and close in a moment.</summary>
        internal const int DialogGraceMs = 300;
        private const int CloseSliceMs = 50;

        public static IReadOnlyList<ScreenArea> Screens()
        {
            Screen[] all = Screen.AllScreens;
            var list = new List<ScreenArea>(all.Length);
            for (int i = 0; i < all.Length; i++)
            {
                System.Drawing.Rectangle b = all[i].Bounds;
                list.Add(new ScreenArea(i + 1, new PixelRect(b.X, b.Y, b.Width, b.Height)));
            }
            return list;
        }

        /// <summary>The number <c>window list</c> gives the screen the window is on (1 is the first); 0 when it cannot be told.</summary>
        internal static int ScreenOf(IntPtr window)
        {
            try
            {
                Screen[] screens = Screen.AllScreens;
                Screen owner = Screen.FromHandle(window);
                for (int i = 0; i < screens.Length; i++)
                    if (string.Equals(screens[i].DeviceName, owner.DeviceName, StringComparison.Ordinal)) return i + 1;
            }
            catch
            {
                // A monitor list can change mid-call; an unknown screen is better than a failed answer.
            }
            return 0;
        }

        private static bool TryRects(IntPtr window, out PixelRect windowRect, out PixelRect frame)
        {
            windowRect = default;
            frame = default;
            if (!WindowInterop.GetWindowRect(window, out WindowInterop.RECT w)) return false;
            windowRect = PixelRect.FromEdges(w.Left, w.Top, w.Right, w.Bottom);
            WindowInterop.RECT f;
            if (WindowInterop.DwmGetWindowAttribute(window, WindowInterop.DWMWA_EXTENDED_FRAME_BOUNDS,
                    out f, Marshal.SizeOf(typeof(WindowInterop.RECT))) != 0)
                f = w;
            frame = PixelRect.FromEdges(f.Left, f.Top, f.Right, f.Bottom);
            return true;
        }

        /// <summary>The window as it is right now - the frame <c>window list</c> reports, the content area, the state, the screen; null when it is gone.</summary>
        public static WindowGeometry? Measure(IntPtr window)
        {
            if (!WindowInterop.IsWindow(window)) return null;
            bool minimized = WindowInterop.IsIconic(window);
            WindowShowState state = minimized ? WindowShowState.Minimized
                : WindowInterop.IsZoomed(window) ? WindowShowState.Maximized : WindowShowState.Normal;
            PixelRect frame;
            int innerWidth = 0, innerHeight = 0;
            if (minimized)
            {
                var placement = new WindowInterop.WINDOWPLACEMENT { length = Marshal.SizeOf(typeof(WindowInterop.WINDOWPLACEMENT)) };
                if (!WindowInterop.GetWindowPlacement(window, ref placement)) return null;
                WindowInterop.RECT n = placement.rcNormalPosition;
                frame = PixelRect.FromEdges(n.Left, n.Top, n.Right, n.Bottom);
            }
            else
            {
                if (!TryRects(window, out _, out frame)) return null;
                if (WindowInterop.GetClientRect(window, out WindowInterop.RECT client))
                {
                    innerWidth = Math.Max(0, client.Right - client.Left);
                    innerHeight = Math.Max(0, client.Bottom - client.Top);
                }
            }
            return new WindowGeometry(state, frame, innerWidth, innerHeight, ScreenOf(window));
        }

        private static bool Same(WindowGeometry a, WindowGeometry b)
            => a.State == b.State && a.Frame.X == b.Frame.X && a.Frame.Y == b.Frame.Y
            && a.Frame.Width == b.Frame.Width && a.Frame.Height == b.Frame.Height
            && a.InnerWidth == b.InnerWidth && a.InnerHeight == b.InnerHeight;

        /// <summary>The window once two looks a moment apart agree: a minimize or a restore animates, and a half-way frame is not an answer.</summary>
        private static WindowGeometry? StableMeasure(IntPtr window)
        {
            WindowGeometry? last = Measure(window);
            var clock = Stopwatch.StartNew();
            while (last != null && clock.ElapsedMilliseconds < StableMaxMs)
            {
                Thread.Sleep(StableGapMs);
                WindowGeometry? next = Measure(window);
                if (next == null) return null;
                if (Same(last, next)) return next;
                last = next;
            }
            return last;
        }

        private static bool StateHolds(IntPtr window, WindowShowRequest request)
        {
            bool minimized = WindowInterop.IsIconic(window);
            switch (request)
            {
                case WindowShowRequest.Minimize: return minimized;
                case WindowShowRequest.Maximize: return !minimized && WindowInterop.IsZoomed(window);
                case WindowShowRequest.Unminimize: return !minimized;
                default: return !minimized && !WindowInterop.IsZoomed(window);
            }
        }

        public static WindowGeometry? SetState(IntPtr window, WindowShowRequest request)
        {
            if (!WindowInterop.IsWindow(window)) return null;
            if (WindowInterop.IsHungAppWindow(window)) return Measure(window);

            // A window minimized from maximized comes back maximized: Normal may take a second restore.
            int attempts = request == WindowShowRequest.Normal ? 2 : 1;
            for (int attempt = 0; attempt < attempts && !StateHolds(window, request); attempt++)
            {
                int command = request == WindowShowRequest.Minimize ? WindowInterop.SW_MINIMIZE
                    : request == WindowShowRequest.Maximize ? WindowInterop.SW_MAXIMIZE : WindowInterop.SW_RESTORE;
                WindowInterop.ShowWindow(window, command);
                var clock = Stopwatch.StartNew();
                while (!StateHolds(window, request) && clock.ElapsedMilliseconds < StateSettleMs)
                {
                    if (!WindowInterop.IsWindow(window)) return null;
                    Thread.Sleep(PollMs);
                }
                if (request != WindowShowRequest.Normal) break;
            }
            return StableMeasure(window);
        }

        /// <summary>
        /// One ordinary <c>SetForegroundWindow</c>, then a look at whether Windows made the window the foreground window. Windows
        /// grants it only to the foreground process, the receiver of the last input or a process the foreground one allowed, and
        /// refuses silently; this answers the refusal instead of forcing around it (the owner's decision of 2026-12-15).
        /// </summary>
        public static FrontResult BringToFront(IntPtr window)
        {
            if (WindowInterop.GetForegroundWindow() == window) return FrontResult.AlreadyForeground;
            WindowInterop.SetForegroundWindow(window);
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < FrontSettleMs)
            {
                if (WindowInterop.GetForegroundWindow() == window) return FrontResult.Brought;
                Thread.Sleep(PollMs);
            }
            return WindowInterop.GetForegroundWindow() == window ? FrontResult.Brought : FrontResult.Refused;
        }

        /// <summary>
        /// Moves and sizes a normal window. Each pass derives the rectangle Windows moves from the visible frame or the content
        /// area asked for (<see cref="WindowArrangeMath"/>) and measures again; it stops when the target holds, when a pass
        /// changed nothing - the window keeps what it has - or after <see cref="MaxPlacePasses"/> passes.
        /// </summary>
        public static WindowGeometry? Place(IntPtr window, PlaceTarget target, CancellationToken token)
        {
            if (!WindowInterop.IsWindow(window)) return null;
            WindowGeometry? now = StableMeasure(window);
            if (WindowInterop.IsHungAppWindow(window)) return now;
            WindowGeometry? previous = null;
            for (int pass = 0; pass < MaxPlacePasses && now != null; pass++)
            {
                if (token.IsCancellationRequested) break;
                if (WindowArrangeMath.SizeReached(target, now) && WindowArrangeMath.PositionReached(target, now)) break;
                if (previous != null && Same(previous, now)) break;
                if (!TryRects(window, out PixelRect windowRect, out PixelRect frame)) break;
                PixelRect rect = WindowArrangeMath.WindowRectFor(WindowArrangeMath.WantedFrame(target, now), windowRect, frame);
                if (rect.Width <= 0 || rect.Height <= 0) break;
                previous = now;
                WindowInterop.SetWindowPos(window, IntPtr.Zero, rect.X, rect.Y, rect.Width, rect.Height,
                    WindowInterop.SWP_NOZORDER | WindowInterop.SWP_NOACTIVATE);
                now = StableMeasure(window);
            }
            return now;
        }

        /// <summary>
        /// What a click on the close button sends - <c>WM_SYSCOMMAND</c> with <c>SC_CLOSE</c>, posted so a program that is slow
        /// to answer cannot hold the caller - then a wait until the window is gone or hidden. A window of the same program that
        /// stays open over it (owned by it, or the window itself disabled behind one) is the program asking; it is named and
        /// never answered, and the program is never ended.
        /// </summary>
        public static CloseOutcome Close(IntPtr window, int timeoutMs, CancellationToken token)
        {
            var clock = Stopwatch.StartNew();
            if (!WindowInterop.IsWindow(window)) return new CloseOutcome(true, 0, null);
            WindowInterop.GetWindowThreadProcessId(window, out uint pid);
            WindowInterop.PostMessage(window, WindowInterop.WM_SYSCOMMAND, (IntPtr)WindowInterop.SC_CLOSE, IntPtr.Zero);

            long dialogSince = -1;
            string? dialog = null;
            while (true)
            {
                if (!WindowInterop.IsWindow(window) || !WindowInterop.IsWindowVisible(window))
                    return new CloseOutcome(true, clock.ElapsedMilliseconds, null);
                dialog = FindDialog(window, pid);
                long elapsed = clock.ElapsedMilliseconds;
                if (dialog != null)
                {
                    if (dialogSince < 0) dialogSince = elapsed;
                    else if (elapsed - dialogSince >= DialogGraceMs) return new CloseOutcome(false, elapsed, dialog);
                }
                else
                {
                    dialogSince = -1;
                }
                if (elapsed >= timeoutMs || token.IsCancellationRequested) return new CloseOutcome(false, elapsed, dialog);
                Thread.Sleep(CloseSliceMs);
            }
        }

        /// <summary>The title of a visible, titled window of the same program that is owned by <paramref name="window"/> or that has it disabled behind it.</summary>
        private static string? FindDialog(IntPtr window, uint pid)
        {
            bool blocked = !WindowInterop.IsWindowEnabled(window);
            string? found = null;
            WindowInterop.EnumWindows((candidate, _) =>
            {
                if (candidate == window || !WindowInterop.IsWindowVisible(candidate)) return true;
                WindowInterop.GetWindowThreadProcessId(candidate, out uint owner);
                if (owner != pid) return true;
                var title = new StringBuilder(512);
                WindowInterop.GetWindowText(candidate, title, title.Capacity);
                if (title.Length == 0) return true;
                if (blocked || WindowInterop.GetWindow(candidate, WindowInterop.GW_OWNER) == window)
                {
                    found = title.ToString();
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }
    }
}
