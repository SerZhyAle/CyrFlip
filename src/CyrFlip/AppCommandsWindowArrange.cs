using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace CyrFlip
{
    /// <summary>What a <c>window *</c> arranging verb does to the window it names (ticket CYRFLP-0226).</summary>
    internal enum WindowArrangeAction
    {
        Front,
        Restore,
        Minimize,
        Maximize,
        Place,
        Close,
    }

    /// <summary>The show state of a window as the arranging verbs report it.</summary>
    internal enum WindowShowState
    {
        Normal,
        Minimized,
        Maximized,
    }

    /// <summary>What the live side is asked to do with a window's show state.</summary>
    internal enum WindowShowRequest
    {
        /// <summary>Back to the normal state - from minimized through maximized if the window was maximized before.</summary>
        Normal,
        /// <summary>Only out of the taskbar: the state the window had before it was minimized (what <c>front</c> needs).</summary>
        Unminimize,
        Minimize,
        Maximize,
    }

    /// <summary>The answer of the one plain request to bring a window to the front.</summary>
    internal enum FrontResult
    {
        /// <summary>The window already was the foreground window; nothing was asked of Windows.</summary>
        AlreadyForeground,
        /// <summary>Windows made it the foreground window.</summary>
        Brought,
        /// <summary>Windows would not, and nothing else is tried.</summary>
        Refused,
    }

    /// <summary>An integer rectangle in physical desktop pixels - the pixels <c>window list</c> reports.</summary>
    internal readonly struct PixelRect
    {
        public PixelRect(int x, int y, int width, int height)
        {
            X = x;
            Y = y;
            Width = width;
            Height = height;
        }

        public int X { get; }
        public int Y { get; }
        public int Width { get; }
        public int Height { get; }
        public int Right => X + Width;
        public int Bottom => Y + Height;

        public static PixelRect FromEdges(int left, int top, int right, int bottom)
            => new PixelRect(left, top, right - left, bottom - top);
    }

    /// <summary>One screen as <c>window list</c> numbers them: <c>Number</c> 1 is the first of <c>Screen.AllScreens</c>.</summary>
    internal sealed class ScreenArea
    {
        public ScreenArea(int number, PixelRect bounds)
        {
            Number = number;
            Bounds = bounds;
        }

        public int Number { get; }
        public PixelRect Bounds { get; }
    }

    /// <summary>
    /// Where a window is and how big, measured the way the verbs promise it: <c>Frame</c> is the visible frame (the
    /// rectangle <c>window list</c> reports; for a minimized window the place it will be restored to), <c>InnerWidth</c> and
    /// <c>InnerHeight</c> the content area Windows reports (0 while minimized).
    /// </summary>
    internal sealed class WindowGeometry
    {
        public WindowGeometry(WindowShowState state, PixelRect frame, int innerWidth, int innerHeight, int screen)
        {
            State = state;
            Frame = frame;
            InnerWidth = innerWidth;
            InnerHeight = innerHeight;
            Screen = screen;
        }

        public WindowShowState State { get; }
        public PixelRect Frame { get; }
        public int InnerWidth { get; }
        public int InnerHeight { get; }
        public int Screen { get; }
    }

    /// <summary>
    /// What <c>window place</c> asks for, in desktop pixels: a missing member keeps the window's own value. <c>Width</c> and
    /// <c>Height</c> are the visible frame, or - with <c>Inner</c> - the content area.
    /// </summary>
    internal sealed class PlaceTarget
    {
        public int? X { get; set; }
        public int? Y { get; set; }
        public int? Width { get; set; }
        public int? Height { get; set; }
        public bool Inner { get; set; }
    }

    /// <summary>What a polite close came to: gone or hidden, the wait it took, and the dialog the program opened instead.</summary>
    internal sealed class CloseOutcome
    {
        public CloseOutcome(bool gone, long elapsedMs, string? dialogTitle)
        {
            Gone = gone;
            ElapsedMs = elapsedMs;
            DialogTitle = dialogTitle;
        }

        public bool Gone { get; }
        public long ElapsedMs { get; }
        /// <summary>The title of a window of the same program that is open over the window; null when there is none.</summary>
        public string? DialogTitle { get; }
    }

    /// <summary>
    /// What the six arranging verbs need from the desktop (ticket CYRFLP-0226): the window list and the elevation probe the
    /// window family shares, the screens, one measurement, the state changes, the one plain request for the front, the
    /// placement and the polite close. Tests supply a scripted fake.
    /// </summary>
    internal interface IWindowArrangeCommandHost
    {
        IReadOnlyList<DesktopWindowInfo> VisibleWindows();
        bool IsWindowElevated(IntPtr window);
        /// <summary>The screens in <c>window list</c>'s order; the first is screen 1.</summary>
        IReadOnlyList<ScreenArea> Screens();
        /// <summary>The window as it is now; null when it is gone.</summary>
        WindowGeometry? Measure(IntPtr window);
        /// <summary>Changes the show state and waits for Windows to settle; the window as it is afterwards, null when it is gone.</summary>
        WindowGeometry? SetState(IntPtr window, WindowShowRequest request);
        /// <summary>One plain request to bring the window to the front, then a short look; never a trick.</summary>
        FrontResult BringToFront(IntPtr window);
        /// <summary>Moves and sizes a normal window until the target holds or stops changing; the window as it is afterwards, null when it is gone.</summary>
        WindowGeometry? Place(IntPtr window, PlaceTarget target, CancellationToken token);
        /// <summary>Asks the window to close as its close button does and waits for it to be gone, hidden, or held by a dialog.</summary>
        CloseOutcome Close(IntPtr window, int timeoutMs, CancellationToken token);
    }

    /// <summary>
    /// The pure arithmetic of <c>window place</c> (ticket CYRFLP-0226). A window has three rectangles that differ by a few
    /// pixels: the one Windows moves (<c>GetWindowRect</c>, with invisible resize borders), the visible frame
    /// <c>window list</c> reports, and the content area. The verbs promise the last two, so the first is derived from them.
    /// </summary>
    internal static class WindowArrangeMath
    {
        /// <summary>The largest coordinate or size a request may carry - Windows keeps window geometry in 16 bits.</summary>
        internal const int MaxPixels = 32767;

        /// <summary>
        /// The frame the window should have: the target's own members, the rest from <paramref name="current"/>. An inner
        /// size adds the frame the window has now around its content, which is what a re-wrapped menu can change - the live
        /// side measures again and repeats.
        /// </summary>
        internal static PixelRect WantedFrame(PlaceTarget target, WindowGeometry current)
        {
            int x = target.X ?? current.Frame.X;
            int y = target.Y ?? current.Frame.Y;
            int width = current.Frame.Width;
            int height = current.Frame.Height;
            if (target.Inner)
            {
                if (target.Width.HasValue) width = target.Width.Value + (current.Frame.Width - current.InnerWidth);
                if (target.Height.HasValue) height = target.Height.Value + (current.Frame.Height - current.InnerHeight);
            }
            else
            {
                if (target.Width.HasValue) width = target.Width.Value;
                if (target.Height.HasValue) height = target.Height.Value;
            }
            return new PixelRect(x, y, width, height);
        }

        /// <summary>
        /// The rectangle to hand to <c>SetWindowPos</c> so that the visible frame becomes <paramref name="wantedFrame"/>:
        /// the invisible borders between the window rectangle and the frame are measured on the window as it is and added back.
        /// </summary>
        internal static PixelRect WindowRectFor(PixelRect wantedFrame, PixelRect windowRect, PixelRect frame)
        {
            int left = frame.X - windowRect.X;
            int top = frame.Y - windowRect.Y;
            int right = windowRect.Right - frame.Right;
            int bottom = windowRect.Bottom - frame.Bottom;
            return new PixelRect(wantedFrame.X - left, wantedFrame.Y - top,
                wantedFrame.Width + left + right, wantedFrame.Height + top + bottom);
        }

        /// <summary>Whether the window has the size the target asks for (a member the target leaves out always holds).</summary>
        internal static bool SizeReached(PlaceTarget target, WindowGeometry now)
        {
            int width = target.Inner ? now.InnerWidth : now.Frame.Width;
            int height = target.Inner ? now.InnerHeight : now.Frame.Height;
            return (!target.Width.HasValue || width == target.Width.Value)
                && (!target.Height.HasValue || height == target.Height.Value);
        }

        /// <summary>Whether the window's visible frame starts where the target asks for.</summary>
        internal static bool PositionReached(PlaceTarget target, WindowGeometry now)
            => (!target.X.HasValue || now.Frame.X == target.X.Value)
            && (!target.Y.HasValue || now.Frame.Y == target.Y.Value);

        /// <summary>The target with an offset from a screen turned into desktop pixels (omitted members count as 0 there).</summary>
        internal static PlaceTarget OnScreen(PlaceTarget target, ScreenArea screen)
            => new PlaceTarget
            {
                X = screen.Bounds.X + (target.X ?? 0),
                Y = screen.Bounds.Y + (target.Y ?? 0),
                Width = target.Width,
                Height = target.Height,
                Inner = target.Inner,
            };
    }

    /// <summary>
    /// The six arranging verbs of ticket CYRFLP-0226 as pure handlers over <see cref="IWindowArrangeCommandHost"/>:
    /// <c>window front</c>, <c>restore</c>, <c>minimize</c>, <c>maximize</c>, <c>place</c> and <c>close</c>. Each names exactly
    /// one window the way the window family does, refuses one that runs as administrator, and answers the state it reached.
    /// CyrFlip's own windows are allowed: moving, sizing or closing a window cannot turn on a switch only the person may.
    /// </summary>
    internal static class AppCommandsWindowArrange
    {
        internal const int DefaultCloseWaitMs = 5000;
        internal const int MinCloseWaitMs = 100;
        internal const int MaxCloseWaitMs = 120000;

        /// <summary>The action a verb name stands for; null for every other verb (including the looking <c>window</c> verbs).</summary>
        internal static WindowArrangeAction? ActionOf(string verb)
        {
            switch (verb)
            {
                case "window front": return WindowArrangeAction.Front;
                case "window restore": return WindowArrangeAction.Restore;
                case "window minimize": return WindowArrangeAction.Minimize;
                case "window maximize": return WindowArrangeAction.Maximize;
                case "window place": return WindowArrangeAction.Place;
                case "window close": return WindowArrangeAction.Close;
                default: return null;
            }
        }

        internal static string WordOf(WindowArrangeAction action) => action.ToString().ToLowerInvariant();

        internal static string StateWord(WindowShowState state)
        {
            switch (state)
            {
                case WindowShowState.Minimized: return "minimized";
                case WindowShowState.Maximized: return "maximized";
                default: return "normal";
            }
        }

        public static AppCommandResponse Run(AppCommandInvocation invocation, WindowArrangeAction action,
            IWindowArrangeCommandHost host, Func<string, string> T, CancellationToken token)
        {
            try
            {
                // Everything the caller typed is read before any window is looked at.
                PlaceTarget? placeTarget = null;
                int? screenNumber = null;
                int closeWaitMs = DefaultCloseWaitMs;
                AppCommandResponse? refusal;
                if (!AppCommandsWindowInspect.TryParseFilters(invocation, requireAtLeastOne: true, T,
                        out uint? pidFilter, out string? titleFilter, out string? programFilter, out refusal))
                    return refusal!;
                if (action == WindowArrangeAction.Place
                    && !TryParsePlace(invocation, T, out placeTarget, out screenNumber, out refusal))
                    return refusal!;
                if (action == WindowArrangeAction.Close
                    && !TryParseCloseWait(invocation, T, out closeWaitMs, out refusal))
                    return refusal!;

                // The window: exactly one, and not above the caller.
                List<DesktopWindowInfo> matched = host.VisibleWindows()
                    .Where(w => AppCommandsWindowInspect.Matches(w, pidFilter, titleFilter, programFilter)).ToList();
                if (matched.Count == 0) return NoWindow(T);
                if (matched.Count > 1)
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("More than one open window matches. Combine --window-pid, --program, or a longer part of --window-title so only one window is meant."));
                DesktopWindowInfo target = matched[0];
                if (host.IsWindowElevated(target.Handle))
                    return AppCommandResponse.Refused(AppCommandReasons.Elevation, AppCommandExit.Permission,
                        T("The named window runs as administrator, so CyrFlip cannot arrange it. Run CyrFlip as administrator, then try again."));
                if (token.IsCancellationRequested) return TimedOut(T);

                switch (action)
                {
                    case WindowArrangeAction.Front: return Front(target, host, T);
                    case WindowArrangeAction.Place: return Place(target, placeTarget!, screenNumber, host, T, token);
                    case WindowArrangeAction.Close: return Close(target, closeWaitMs, host, T, token);
                    default: return ChangeState(target, action, host, T);
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                AppCommandsLog.Log("window " + WordOf(action), "internal", 0,
                    AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed, ex.GetType().Name));
                return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                    T("The command failed. The log bundle on the About page has the details."));
            }
        }

        // ------------------------------------------------------------------ the state verbs

        private static AppCommandResponse ChangeState(DesktopWindowInfo target, WindowArrangeAction action,
            IWindowArrangeCommandHost host, Func<string, string> T)
        {
            WindowShowState wanted = action == WindowArrangeAction.Minimize ? WindowShowState.Minimized
                : action == WindowArrangeAction.Maximize ? WindowShowState.Maximized : WindowShowState.Normal;
            WindowGeometry? before = host.Measure(target.Handle);
            if (before == null) return NoWindow(T);
            string shown = Shown(target);
            if (before.State == wanted)
                return AppCommandResponse.Done(Localization.Format(T, "Nothing changed: \"{0}\" already was so.", shown),
                    Answer(target, action, before, changed: false));

            WindowShowRequest request = action == WindowArrangeAction.Minimize ? WindowShowRequest.Minimize
                : action == WindowArrangeAction.Maximize ? WindowShowRequest.Maximize : WindowShowRequest.Normal;
            WindowGeometry? after = host.SetState(target.Handle, request);
            if (after == null) return NoWindow(T);
            if (after.State != wanted) return NotDone(target, action, after, T);
            string sentence = action == WindowArrangeAction.Minimize ? "Minimized \"{0}\"."
                : action == WindowArrangeAction.Maximize ? "Maximized \"{0}\"." : "Restored \"{0}\".";
            return AppCommandResponse.Done(Localization.Format(T, sentence, shown), Answer(target, action, after, changed: true));
        }

        // ------------------------------------------------------------------ front

        private static AppCommandResponse Front(DesktopWindowInfo target, IWindowArrangeCommandHost host, Func<string, string> T)
        {
            WindowGeometry? geometry = host.Measure(target.Handle);
            if (geometry == null) return NoWindow(T);
            string shown = Shown(target);
            bool restored = false;
            if (geometry.State == WindowShowState.Minimized)
            {
                geometry = host.SetState(target.Handle, WindowShowRequest.Unminimize);
                if (geometry == null) return NoWindow(T);
                if (geometry.State == WindowShowState.Minimized) return NotDone(target, WindowArrangeAction.Front, geometry, T);
                restored = true;
            }

            FrontResult result = host.BringToFront(target.Handle);
            Dictionary<string, object> data = Answer(target, WindowArrangeAction.Front, geometry, changed: restored || result == FrontResult.Brought);
            data["restored"] = restored;
            data["foreground"] = result != FrontResult.Refused;
            if (result == FrontResult.Refused)
            {
                AppCommandResponse refused = AppCommandResponse.Failed(AppCommandReasons.WindowNotForeground, AppCommandExit.NotReady,
                    Localization.Format(T, "Windows did not let \"{0}\" come to the front, and CyrFlip does not force it.", shown));
                refused.Data = data;
                return refused;
            }
            if (result == FrontResult.AlreadyForeground && !restored)
                return AppCommandResponse.Done(Localization.Format(T, "Nothing changed: \"{0}\" already was so.", shown), data);
            return AppCommandResponse.Done(Localization.Format(T, "Brought \"{0}\" to the front.", shown), data);
        }

        // ------------------------------------------------------------------ place

        private static AppCommandResponse Place(DesktopWindowInfo target, PlaceTarget asked, int? screenNumber,
            IWindowArrangeCommandHost host, Func<string, string> T, CancellationToken token)
        {
            PlaceTarget wanted = asked;
            if (screenNumber.HasValue)
            {
                IReadOnlyList<ScreenArea> screens = host.Screens();
                ScreenArea? screen = screens.FirstOrDefault(s => s.Number == screenNumber.Value);
                if (screen == null)
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        Localization.Format(T, "The value of --{0} must be a whole number from {1} to {2}.", "screen", 1, Math.Max(1, screens.Count)));
                wanted = WindowArrangeMath.OnScreen(asked, screen);
            }

            WindowGeometry? current = host.Measure(target.Handle);
            if (current == null) return NoWindow(T);
            bool restored = false;
            if (current.State != WindowShowState.Normal)
            {
                current = host.SetState(target.Handle, WindowShowRequest.Normal);
                if (current == null) return NoWindow(T);
                if (current.State != WindowShowState.Normal) return NotDone(target, WindowArrangeAction.Place, current, T);
                restored = true;
            }

            if (token.IsCancellationRequested) return TimedOut(T);
            WindowGeometry? now = host.Place(target.Handle, wanted, token);
            if (now == null) return NoWindow(T);
            string shown = Shown(target);
            bool changed = restored || now.Frame.X != current.Frame.X || now.Frame.Y != current.Frame.Y
                || now.Frame.Width != current.Frame.Width || now.Frame.Height != current.Frame.Height;
            Dictionary<string, object> data = Answer(target, WindowArrangeAction.Place, now, changed);
            data["restored"] = restored;

            if (!WindowArrangeMath.SizeReached(wanted, now))
            {
                int width = wanted.Inner ? now.InnerWidth : now.Frame.Width;
                int height = wanted.Inner ? now.InnerHeight : now.Frame.Height;
                AppCommandResponse kept = AppCommandResponse.Failed(AppCommandReasons.SizeRefused, AppCommandExit.Failed,
                    Localization.Format(T, "\"{0}\" kept a size of {1} by {2} instead of the one asked. A window may have a smallest or a largest size of its own.",
                        shown, width, height));
                kept.Data = data;
                return kept;
            }
            if (!WindowArrangeMath.PositionReached(wanted, now))
                return NotDone(target, WindowArrangeAction.Place, now, T);

            return AppCommandResponse.Done(Localization.Format(T, "Placed \"{0}\" at {1}, {2}: frame {3} by {4}, content {5} by {6}.",
                shown, now.Frame.X, now.Frame.Y, now.Frame.Width, now.Frame.Height, now.InnerWidth, now.InnerHeight), data);
        }

        /// <summary>
        /// The <c>window place</c> options: whole numbers in range, an outer size or an inner size but never both, a screen
        /// number, and at least one thing to do.
        /// </summary>
        internal static bool TryParsePlace(AppCommandInvocation invocation, Func<string, string> T,
            out PlaceTarget? target, out int? screen, out AppCommandResponse? refusal)
        {
            target = null;
            screen = null;
            refusal = null;
            int limit = WindowArrangeMath.MaxPixels;
            if (!TryNumber(invocation, "x", -limit, limit, T, out int? x, out refusal)) return false;
            if (!TryNumber(invocation, "y", -limit, limit, T, out int? y, out refusal)) return false;
            if (!TryNumber(invocation, "width", 1, limit, T, out int? width, out refusal)) return false;
            if (!TryNumber(invocation, "height", 1, limit, T, out int? height, out refusal)) return false;
            if (!TryNumber(invocation, "inner-width", 1, limit, T, out int? innerWidth, out refusal)) return false;
            if (!TryNumber(invocation, "inner-height", 1, limit, T, out int? innerHeight, out refusal)) return false;
            // The screen's upper bound is the host's to know; here a number is only required to be positive.
            if (!TryNumber(invocation, "screen", 1, limit, T, out int? screenNumber, out refusal)) return false;

            bool outer = width.HasValue || height.HasValue;
            bool inner = innerWidth.HasValue || innerHeight.HasValue;
            if (outer && inner)
            {
                refusal = AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    T("Give the size either as --width and --height or as --inner-width and --inner-height, not both."));
                return false;
            }
            if (!x.HasValue && !y.HasValue && !outer && !inner && !screenNumber.HasValue)
            {
                refusal = AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    T("Give something to place: --x, --y, --width, --height, --inner-width, --inner-height or --screen."));
                return false;
            }

            target = new PlaceTarget
            {
                X = x,
                Y = y,
                Width = inner ? innerWidth : width,
                Height = inner ? innerHeight : height,
                Inner = inner,
            };
            screen = screenNumber;
            return true;
        }

        private static bool TryNumber(AppCommandInvocation invocation, string name, int min, int max,
            Func<string, string> T, out int? value, out AppCommandResponse? refusal)
        {
            value = null;
            refusal = null;
            string? text = invocation.Option(name);
            if (text == null) return true;
            if (int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int number)
                && number >= min && number <= max)
            {
                value = number;
                return true;
            }
            refusal = AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                Localization.Format(T, "The value of --{0} must be a whole number from {1} to {2}.", name, min, max));
            return false;
        }

        // ------------------------------------------------------------------ close

        private static bool TryParseCloseWait(AppCommandInvocation invocation, Func<string, string> T,
            out int waitMs, out AppCommandResponse? refusal)
        {
            waitMs = DefaultCloseWaitMs;
            if (!TryNumber(invocation, "timeout-ms", MinCloseWaitMs, MaxCloseWaitMs, T, out int? value, out refusal)) return false;
            if (value.HasValue) waitMs = value.Value;
            return true;
        }

        private static AppCommandResponse Close(DesktopWindowInfo target, int waitMs, IWindowArrangeCommandHost host,
            Func<string, string> T, CancellationToken token)
        {
            CloseOutcome outcome = host.Close(target.Handle, waitMs, token);
            string shown = Shown(target);
            var data = new Dictionary<string, object>
            {
                ["title"] = AppCommandsWindowInspect.ClipTitle(target.Title),
                ["program"] = target.Program,
                ["pid"] = unchecked((int)target.Pid),
                ["action"] = "close",
                ["closed"] = outcome.Gone,
                ["elapsedMs"] = (int)Math.Min(int.MaxValue, outcome.ElapsedMs),
            };
            if (outcome.Gone)
                return AppCommandResponse.Done(Localization.Format(T, "Closed \"{0}\".", shown), data);

            if (!string.IsNullOrEmpty(outcome.DialogTitle))
            {
                string dialog = AppCommandsWindowInspect.ClipTitle(outcome.DialogTitle!);
                data["dialog"] = dialog;
                AppCommandResponse asked = AppCommandResponse.Failed(AppCommandReasons.DialogOpen, AppCommandExit.NotReady,
                    Localization.Format(T, "\"{0}\" did not close: its program opened \"{1}\" and waits for an answer. Nothing was lost - answer it in the program.",
                        shown, AppCommandsWindowInspect.ClipText(dialog, 80)));
                asked.Data = data;
                return asked;
            }

            AppCommandResponse still = AppCommandResponse.Failed(AppCommandReasons.Timeout, AppCommandExit.NotProven,
                Localization.Format(T, "\"{0}\" was still open when the time ran out. Its program may be busy.", shown));
            still.Data = data;
            return still;
        }

        // ------------------------------------------------------------------ answers

        private static Dictionary<string, object> Answer(DesktopWindowInfo window, WindowArrangeAction action,
            WindowGeometry geometry, bool changed)
            => new Dictionary<string, object>
            {
                ["title"] = AppCommandsWindowInspect.ClipTitle(window.Title),
                ["program"] = window.Program,
                ["pid"] = unchecked((int)window.Pid),
                ["action"] = WordOf(action),
                ["state"] = StateWord(geometry.State),
                ["changed"] = changed,
                ["x"] = geometry.Frame.X,
                ["y"] = geometry.Frame.Y,
                ["width"] = geometry.Frame.Width,
                ["height"] = geometry.Frame.Height,
                ["innerWidth"] = geometry.InnerWidth,
                ["innerHeight"] = geometry.InnerHeight,
                ["screen"] = geometry.Screen,
            };

        private static string Shown(DesktopWindowInfo window) => AppCommandsWindowInspect.ClipText(window.Title, 80);

        private static AppCommandResponse NotDone(DesktopWindowInfo window, WindowArrangeAction action,
            WindowGeometry geometry, Func<string, string> T)
        {
            AppCommandResponse failed = AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                Localization.Format(T, "Windows did not do that with \"{0}\".", Shown(window)));
            failed.Data = Answer(window, action, geometry, changed: false);
            return failed;
        }

        private static AppCommandResponse NoWindow(Func<string, string> T)
            => AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                T("No open window matches. Check the pid, program name, or give a longer part of the window's title."));

        private static AppCommandResponse TimedOut(Func<string, string> T)
            => AppCommandResponse.Failed(AppCommandReasons.Timeout, AppCommandExit.NotProven,
                T("CyrFlip did not answer in time. It may still be working."));
    }
}
