using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace CyrFlip
{
    /// <summary>What an <c>input *</c> verb sends into a named window (ticket CYRFLP-0227, APP-COMMANDS 0.8 section 12).</summary>
    internal enum InputAction
    {
        Keys,
        Text,
        Click,
        Hover,
        Scroll,
        Drag,
    }

    internal enum InputMouseButton
    {
        Left,
        Right,
        Middle,
    }

    internal enum InputTextMode
    {
        Unicode,
        LayoutKeys,
    }

    internal enum InputScrollAxis
    {
        Vertical,
        Horizontal,
    }

    /// <summary>Live person-wins state shared with the keyboard and mouse hooks while an <c>input *</c> command runs.</summary>
    internal enum InputGuardState
    {
        Active = 0,
        Cancelled = 1,
        InterruptedByPerson = 2,
    }

    /// <summary>
    /// Thread-safe person-wins guard (APP-COMMANDS 0.8 section 12.4): physical <c>Esc</c> stops input at once with
    /// <c>cancelled</c> (and is swallowed), while any other physical key or pointer move/click/wheel yields at once with
    /// <c>interrupted-by-person</c> and passes through untouched.
    /// </summary>
    internal sealed class InputGuard : IDisposable
    {
        internal const int PhysicalMoveThresholdPx = 4;
        private const uint VkEscape = 0x1B;

        private int _state = (int)InputGuardState.Active;
        private int _swallowEscapeUp;
        private int _hasOrigin;
        private int _originX;
        private int _originY;
        private readonly ManualResetEventSlim _stopped = new ManualResetEventSlim(false);

        public InputGuardState State => (InputGuardState)Volatile.Read(ref _state);

        /// <summary>Seeds the starting cursor position so even the first physical move beyond the threshold is detected.</summary>
        public void SeedMouseOrigin(int x, int y)
        {
            Volatile.Write(ref _originX, x);
            Volatile.Write(ref _originY, y);
            Volatile.Write(ref _hasOrigin, 1);
        }

        /// <summary>
        /// Called from the low-level keyboard hook for physical (non-injected) events.
        /// Returns <c>true</c> only when the event should be swallowed (<c>Esc</c> cancelling active input).
        /// </summary>
        public bool OnPhysicalKey(uint vkCode, bool down)
        {
            if (vkCode == VkEscape)
            {
                if (down)
                {
                    if (Interlocked.CompareExchange(ref _state, (int)InputGuardState.Cancelled, (int)InputGuardState.Active)
                        == (int)InputGuardState.Active)
                    {
                        Volatile.Write(ref _swallowEscapeUp, 1);
                        _stopped.Set();
                        return true;
                    }
                    return false;
                }
                if (Interlocked.Exchange(ref _swallowEscapeUp, 0) == 1)
                    return true;
                return false;
            }

            if (Interlocked.CompareExchange(ref _state, (int)InputGuardState.InterruptedByPerson, (int)InputGuardState.Active)
                == (int)InputGuardState.Active)
            {
                _stopped.Set();
            }
            return false;
        }

        /// <summary>Called from the temporary low-level mouse hook for physical (non-injected) pointer events.</summary>
        public void OnPhysicalMouse(int message, int x, int y)
        {
            if (message == WindowInterop.WM_MOUSEMOVE)
            {
                if (Interlocked.CompareExchange(ref _hasOrigin, 1, 0) == 0)
                {
                    Volatile.Write(ref _originX, x);
                    Volatile.Write(ref _originY, y);
                    return;
                }
                int dx = Math.Abs(x - Volatile.Read(ref _originX));
                int dy = Math.Abs(y - Volatile.Read(ref _originY));
                if (dx < PhysicalMoveThresholdPx && dy < PhysicalMoveThresholdPx)
                    return;
            }

            if (Interlocked.CompareExchange(ref _state, (int)InputGuardState.InterruptedByPerson, (int)InputGuardState.Active)
                == (int)InputGuardState.Active)
            {
                _stopped.Set();
            }
        }

        /// <summary>Waits up to <paramref name="delayMs"/> while aborting immediately on guard trip or cancellation.</summary>
        public void WaitDelay(int delayMs, CancellationToken token)
        {
            if (delayMs <= 0 || State != InputGuardState.Active || token.IsCancellationRequested)
                return;
            try
            {
                _stopped.Wait(delayMs, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
        }

        public void Dispose()
        {
            _stopped.Set();
            _stopped.Dispose();
        }
    }

    /// <summary>Live input session holding the visible cancel banner and physical input hooks for one command.</summary>
    internal interface IInputSession : IDisposable
    {
        InputGuard Guard { get; }
    }

    /// <summary>
    /// Desktop seam for the six <c>input *</c> verbs (ticket CYRFLP-0227). Production uses <see cref="WindowInputEngine"/>
    /// and the UI-thread session in <see cref="CyrFlipContext"/>; unit tests supply a scripted fake.
    /// </summary>
    internal interface IWindowInputCommandHost
    {
        IReadOnlyList<DesktopWindowInfo> VisibleWindows();
        bool IsWindowElevated(IntPtr window);
        bool IsSecureDesktopActive();
        uint OwnProcessId { get; }
        WindowGeometry? Measure(IntPtr window);
        WindowGeometry? Unminimize(IntPtr window);
        FrontResult BringToFront(IntPtr window);
        IntPtr ForegroundWindow();
        WindowReadResult ReadControls(IntPtr window, CancellationToken token);
        bool IsFocusedPasswordField(IntPtr window);
        bool IsPointPasswordField(int screenX, int screenY);
        IInputSession BeginSession(IntPtr targetWindow);
        bool SendKeyEvent(int vk, bool up, bool allowAppChords);
        bool SendUnicodeChar(char ch);
        bool TryMapLayoutKey(IntPtr window, char ch, out int vk, out bool shift, out bool ctrl, out bool alt);
        bool SendMouseMove(int screenX, int screenY);
        bool SendMouseButton(InputMouseButton button, bool up);
        bool SendMouseWheel(InputScrollAxis axis, int steps);
        void WaitStep(InputGuard guard, int delayMs, CancellationToken token);
    }

    /// <summary>Pure geometry math for virtual-desktop pointer coordinates and smooth drag interpolation.</summary>
    internal static class WindowInputMath
    {
        /// <summary>
        /// Maps physical pixel coordinates (<paramref name="screenX"/>, <paramref name="screenY"/>) onto the normalized
        /// <c>[0, 65535]</c> range expected by <c>SendInput</c> with <c>MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK</c>.
        /// </summary>
        internal static (int dx, int dy) ToVirtualDesktopAbsolute(int screenX, int screenY,
            int virtLeft, int virtTop, int virtWidth, int virtHeight)
        {
            int w = Math.Max(1, virtWidth);
            int h = Math.Max(1, virtHeight);
            long dx = (long)Math.Floor(((screenX - virtLeft) + 0.5) * 65536.0 / w);
            long dy = (long)Math.Floor(((screenY - virtTop) + 0.5) * 65536.0 / h);
            int clampedX = (int)Math.Max(0, Math.Min(65535, dx));
            int clampedY = (int)Math.Max(0, Math.Min(65535, dy));
            return (clampedX, clampedY);
        }

        /// <summary>Builds <paramref name="steps"/> interpolated screen coordinates ending at (<paramref name="toX"/>, <paramref name="toY"/>).</summary>
        internal static IReadOnlyList<(int x, int y)> InterpolateDrag(int fromX, int fromY, int toX, int toY, int steps)
        {
            int count = Math.Max(1, steps);
            var points = new List<(int x, int y)>(count);
            for (int i = 1; i <= count; i++)
            {
                if (i == count)
                {
                    points.Add((toX, toY));
                }
                else
                {
                    int x = fromX + (int)Math.Round((toX - fromX) * (double)i / count);
                    int y = fromY + (int)Math.Round((toY - fromY) * (double)i / count);
                    points.Add((x, y));
                }
            }
            return points;
        }
    }

    /// <summary>
    /// Pure handlers for <c>input keys</c>, <c>input text</c>, <c>input click</c>, <c>input hover</c>, <c>input scroll</c>,
    /// and <c>input drag</c> (ticket CYRFLP-0227, APP-COMMANDS 0.8 section 12). Never injects blind input, verifies
    /// foreground ownership before every single event, refuses password fields/elevated/secure-desktop/own windows,
    /// yields at once to <c>Esc</c> or physical person input, and never logs or echoes typed text.
    /// </summary>
    internal static class AppCommandsInput
    {
        internal const int MaxTextChars = 4000;
        internal const int DefaultTextDelayMs = 10;
        internal const int MaxTextDelayMs = 500;
        internal const int DefaultHoverHoldMs = 600;
        internal const int MaxHoverHoldMs = 5000;
        internal const int MaxScrollDelta = 50;
        internal const int DefaultDragSteps = 12;
        internal const int MinDragSteps = 2;
        internal const int MaxDragSteps = 50;
        private const int DragStepDelayMs = 12;
        private const int HoverSliceMs = 50;
        private const int ClickSettleMs = 30;

        private const int VkShift = 0x10;
        private const int VkControl = 0x11;
        private const int VkMenu = 0x12;
        private const int VkLWin = 0x5B;
        private const int VkReturn = 0x0D;
        private const int VkTab = 0x09;

        private static readonly string[] Words =
        {
            "keys", "text", "click", "hover", "scroll", "drag",
        };

        internal static InputAction? ActionOf(string verb)
        {
            const string prefix = "input ";
            if (verb == null || !verb.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
            int index = Array.IndexOf(Words, verb.Substring(prefix.Length).ToLowerInvariant());
            return index >= 0 ? (InputAction)index : (InputAction?)null;
        }

        internal static string WordOf(InputAction action) => Words[(int)action];

        private sealed class PointTargetSpec
        {
            public string? Control { get; set; }
            public string? Kind { get; set; }
            public int? X { get; set; }
            public int? Y { get; set; }
            public bool HasAny => Control != null || X.HasValue || Y.HasValue;
        }

        private sealed class ParsedInputRequest
        {
            public Hotkey? Keys { get; set; }
            public string? Text { get; set; }
            public InputTextMode TextMode { get; set; } = InputTextMode.Unicode;
            public int TextDelayMs { get; set; } = DefaultTextDelayMs;
            public InputMouseButton Button { get; set; } = InputMouseButton.Left;
            public bool DoubleClick { get; set; }
            public int HoldMs { get; set; } = DefaultHoverHoldMs;
            public InputScrollAxis ScrollAxis { get; set; } = InputScrollAxis.Vertical;
            public int ScrollDelta { get; set; }
            public int DragSteps { get; set; } = DefaultDragSteps;
            public PointTargetSpec PrimaryTarget { get; set; } = new PointTargetSpec();
            public PointTargetSpec ToTarget { get; set; } = new PointTargetSpec();
        }

        private sealed class ResolvedPoint
        {
            public ResolvedPoint(int screenX, int screenY, int windowX, int windowY, string? controlName)
            {
                ScreenX = screenX;
                ScreenY = screenY;
                WindowX = windowX;
                WindowY = windowY;
                ControlName = controlName;
            }

            public int ScreenX { get; }
            public int ScreenY { get; }
            public int WindowX { get; }
            public int WindowY { get; }
            public string? ControlName { get; }
        }

        public static AppCommandResponse Run(AppCommandInvocation invocation, InputAction action,
            IWindowInputCommandHost host, Func<string, string> T, CancellationToken token)
        {
            try
            {
                if (!AppCommandsWindowInspect.TryParseFilters(invocation, requireAtLeastOne: true, T,
                        out uint? pidFilter, out string? titleFilter, out string? programFilter, out AppCommandResponse? refusal))
                    return refusal!;

                if (!TryParseOptions(invocation, action, T, out ParsedInputRequest? parsed, out refusal))
                    return refusal!;

                if (host.IsSecureDesktopActive())
                    return SecureDesktopRefused(T);

                List<DesktopWindowInfo> matched = host.VisibleWindows()
                    .Where(w => AppCommandsWindowInspect.Matches(w, pidFilter, titleFilter, programFilter))
                    .ToList();
                if (matched.Count == 0)
                    return AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                        T("No open window matches. Check the pid, program name, or give a longer part of the window's title."));
                if (matched.Count > 1)
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("More than one open window matches. Combine --window-pid, --program, or a longer part of --window-title so only one window is meant."));

                DesktopWindowInfo target = matched[0];
                if (target.Pid == host.OwnProcessId)
                    return AppCommandResponse.Refused(AppCommandReasons.OwnWindow, AppCommandExit.Permission,
                        T("The named window is CyrFlip's own. CyrFlip never injects input directly into its own windows."));
                if (host.IsWindowElevated(target.Handle))
                    return AppCommandResponse.Refused(AppCommandReasons.Elevation, AppCommandExit.Permission,
                        T("The named window runs as administrator, so CyrFlip cannot send input to it. Run CyrFlip as administrator, then try again."));

                WindowGeometry? geometry = host.Measure(target.Handle);
                if (geometry == null)
                    return WindowGone(T);
                if (geometry.State == WindowShowState.Minimized)
                {
                    geometry = host.Unminimize(target.Handle);
                    if (geometry == null) return WindowGone(T);
                    if (geometry.State == WindowShowState.Minimized)
                        return AppCommandResponse.Failed(AppCommandReasons.WindowNotForeground, AppCommandExit.NotReady,
                            T("The named window stayed minimized, so CyrFlip could not send input to it."));
                }

                if (token.IsCancellationRequested) return TimedOut(T);
                if (host.IsSecureDesktopActive()) return SecureDesktopRefused(T);

                FrontResult front = host.BringToFront(target.Handle);
                if (front == FrontResult.Refused)
                    return AppCommandResponse.Failed(AppCommandReasons.WindowNotForeground, AppCommandExit.NotReady,
                        Localization.Format(T, "Windows did not let \"{0}\" come to the front, and CyrFlip does not send blind input.", Shown(target)));

                geometry = host.Measure(target.Handle);
                if (geometry == null) return WindowGone(T);

                IReadOnlyList<WindowControlInfo>? cachedControls = null;
                ResolvedPoint? primaryPoint = null;
                ResolvedPoint? dragEndPoint = null;

                if (parsed!.PrimaryTarget.HasAny)
                {
                    if (!TryResolvePoint(target, geometry, parsed.PrimaryTarget, host, T, token,
                            ref cachedControls, out primaryPoint, out refusal))
                        return refusal!;
                }
                else if (action == InputAction.Scroll)
                {
                    int cx = geometry.Frame.Width / 2;
                    int cy = geometry.Frame.Height / 2;
                    int sx = geometry.Frame.X + cx;
                    int sy = geometry.Frame.Y + cy;
                    if (host.IsPointPasswordField(sx, sy))
                        return PasswordRefused(T);
                    primaryPoint = new ResolvedPoint(sx, sy, cx, cy, null);
                }

                if (action == InputAction.Drag)
                {
                    if (!TryResolvePoint(target, geometry, parsed.ToTarget, host, T, token,
                            ref cachedControls, out dragEndPoint, out refusal))
                        return refusal!;
                }

                if ((action == InputAction.Keys || action == InputAction.Text) && primaryPoint == null)
                {
                    if (host.IsFocusedPasswordField(target.Handle))
                        return PasswordRefused(T);
                }

                using IInputSession session = host.BeginSession(target.Handle);
                switch (action)
                {
                    case InputAction.Keys:
                        return ExecuteKeys(target, parsed, primaryPoint, host, session.Guard, T, token);
                    case InputAction.Text:
                        return ExecuteText(target, parsed, primaryPoint, host, session.Guard, T, token);
                    case InputAction.Click:
                        return ExecuteClick(target, parsed, primaryPoint!, host, session.Guard, T, token);
                    case InputAction.Hover:
                        return ExecuteHover(target, parsed, primaryPoint!, host, session.Guard, T, token);
                    case InputAction.Scroll:
                        return ExecuteScroll(target, parsed, primaryPoint!, host, session.Guard, T, token);
                    default:
                        return ExecuteDrag(target, parsed, primaryPoint!, dragEndPoint!, host, session.Guard, T, token);
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                AppCommandsLog.Log("input " + WordOf(action), "internal", 0,
                    AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed, ex.GetType().Name));
                return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                    T("The command failed. The log bundle on the About page has the details."));
            }
        }

        // ------------------------------------------------------------------ argument parsing

        private static bool TryParseOptions(AppCommandInvocation invocation, InputAction action, Func<string, string> T,
            out ParsedInputRequest? parsed, out AppCommandResponse? refusal)
        {
            parsed = null;
            refusal = null;
            var request = new ParsedInputRequest();

            switch (action)
            {
                case InputAction.Keys:
                {
                    string rawKeys = invocation.Option("keys") ?? "";
                    if (!Hotkey.TryParse(rawKeys, out Hotkey chord))
                    {
                        refusal = AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                            T("Give a valid key or combination with --keys (for example Ctrl+A or Ctrl+Shift+F12)."));
                        return false;
                    }
                    request.Keys = chord;
                    if (!TryParsePointSpec(invocation, "control", "kind", "x", "y", required: false, T, out PointTargetSpec pt, out refusal))
                        return false;
                    request.PrimaryTarget = pt;
                    break;
                }
                case InputAction.Text:
                {
                    string? text = invocation.Option("text");
                    if (string.IsNullOrEmpty(text))
                    {
                        refusal = AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                            T("Give non-empty text to type with --text."));
                        return false;
                    }
                    if (text!.Length > MaxTextChars)
                    {
                        refusal = AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                            Localization.Format(T, "Text for --text may be at most {0} characters.", MaxTextChars));
                        return false;
                    }
                    request.Text = text;
                    string mode = (invocation.Option("mode") ?? "unicode").Trim().ToLowerInvariant();
                    request.TextMode = mode == "layout-keys" ? InputTextMode.LayoutKeys : InputTextMode.Unicode;
                    if (!TryIntOption(invocation, "delay-ms", 0, MaxTextDelayMs, DefaultTextDelayMs, T, out int delayMs, out refusal))
                        return false;
                    request.TextDelayMs = delayMs;
                    if (!TryParsePointSpec(invocation, "control", "kind", "x", "y", required: false, T, out PointTargetSpec pt, out refusal))
                        return false;
                    request.PrimaryTarget = pt;
                    break;
                }
                case InputAction.Click:
                {
                    if (!TryParseButton(invocation.Option("button"), T, out InputMouseButton btn, out refusal))
                        return false;
                    request.Button = btn;
                    request.DoubleClick = invocation.Flag("double");
                    if (!TryParsePointSpec(invocation, "control", "kind", "x", "y", required: true, T, out PointTargetSpec pt, out refusal))
                        return false;
                    request.PrimaryTarget = pt;
                    break;
                }
                case InputAction.Hover:
                {
                    if (!TryIntOption(invocation, "hold-ms", 0, MaxHoverHoldMs, DefaultHoverHoldMs, T, out int holdMs, out refusal))
                        return false;
                    request.HoldMs = holdMs;
                    if (!TryParsePointSpec(invocation, "control", "kind", "x", "y", required: true, T, out PointTargetSpec pt, out refusal))
                        return false;
                    request.PrimaryTarget = pt;
                    break;
                }
                case InputAction.Scroll:
                {
                    string axis = (invocation.Option("axis") ?? "vertical").Trim().ToLowerInvariant();
                    request.ScrollAxis = axis == "horizontal" ? InputScrollAxis.Horizontal : InputScrollAxis.Vertical;
                    if (!TryIntOption(invocation, "delta", -MaxScrollDelta, MaxScrollDelta, 0, T, out int delta, out refusal))
                        return false;
                    if (delta == 0)
                    {
                        refusal = AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                            T("Give a non-zero --delta number of wheel steps (for example -3 or 3)."));
                        return false;
                    }
                    request.ScrollDelta = delta;
                    if (!TryParsePointSpec(invocation, "control", "kind", "x", "y", required: false, T, out PointTargetSpec pt, out refusal))
                        return false;
                    request.PrimaryTarget = pt;
                    break;
                }
                case InputAction.Drag:
                {
                    if (!TryParseButton(invocation.Option("button"), T, out InputMouseButton btn, out refusal))
                        return false;
                    request.Button = btn;
                    if (!TryIntOption(invocation, "steps", MinDragSteps, MaxDragSteps, DefaultDragSteps, T, out int steps, out refusal))
                        return false;
                    request.DragSteps = steps;
                    if (!TryParsePointSpec(invocation, "from-control", "from-kind", "from-x", "from-y", required: true, T, out PointTargetSpec fromPt, out refusal))
                        return false;
                    if (!TryParsePointSpec(invocation, "to-control", "to-kind", "to-x", "to-y", required: true, T, out PointTargetSpec toPt, out refusal))
                        return false;
                    request.PrimaryTarget = fromPt;
                    request.ToTarget = toPt;
                    break;
                }
            }

            parsed = request;
            return true;
        }

        private static bool TryParseButton(string? raw, Func<string, string> T,
            out InputMouseButton button, out AppCommandResponse? refusal)
        {
            refusal = null;
            string token = (raw ?? "left").Trim().ToLowerInvariant();
            switch (token)
            {
                case "left": button = InputMouseButton.Left; return true;
                case "right": button = InputMouseButton.Right; return true;
                case "middle": button = InputMouseButton.Middle; return true;
                default:
                    button = InputMouseButton.Left;
                    refusal = AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("The mouse button must be left, right, or middle."));
                    return false;
            }
        }

        private static bool TryIntOption(AppCommandInvocation invocation, string name, int min, int max, int fallback,
            Func<string, string> T, out int value, out AppCommandResponse? refusal)
        {
            refusal = null;
            value = fallback;
            string? raw = invocation.Option(name);
            if (raw == null) return true;
            if (int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
                && parsed >= min && parsed <= max)
            {
                value = parsed;
                return true;
            }
            refusal = AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                Localization.Format(T, "The value of --{0} must be a whole number from {1} to {2}.", name, min, max));
            return false;
        }

        private static bool TryParsePointSpec(AppCommandInvocation invocation,
            string controlOpt, string kindOpt, string xOpt, string yOpt, bool required, Func<string, string> T,
            out PointTargetSpec spec, out AppCommandResponse? refusal)
        {
            spec = new PointTargetSpec();
            refusal = null;
            string? control = invocation.Option(controlOpt);
            string? kind = invocation.Option(kindOpt);
            string? rawX = invocation.Option(xOpt);
            string? rawY = invocation.Option(yOpt);

            if (control != null && string.IsNullOrWhiteSpace(control))
            {
                refusal = AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    Localization.Format(T, "Give a control id or name with --{0}.", controlOpt));
                return false;
            }
            if (kind != null && control == null)
            {
                refusal = AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    Localization.Format(T, "--{0} goes only with --{1}.", kindOpt, controlOpt));
                return false;
            }
            if (kind != null && string.IsNullOrWhiteSpace(kind))
            {
                refusal = AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    Localization.Format(T, "Give a non-empty kind with --{0}.", kindOpt));
                return false;
            }

            bool hasCoord = rawX != null || rawY != null;
            if (control != null && hasCoord)
            {
                refusal = AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    Localization.Format(T, "Give either --{0} or --{1}/--{2}, not both.", controlOpt, xOpt, yOpt));
                return false;
            }
            if ((rawX != null) != (rawY != null))
            {
                refusal = AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    Localization.Format(T, "Give both --{0} and --{1} together.", xOpt, yOpt));
                return false;
            }
            if (required && control == null && !hasCoord)
            {
                refusal = AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    Localization.Format(T, "Give a target using --{0} or --{1} and --{2}.", controlOpt, xOpt, yOpt));
                return false;
            }

            if (hasCoord)
            {
                if (!int.TryParse(rawX!.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int x)
                    || !int.TryParse(rawY!.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int y)
                    || x < 0 || y < 0 || x > WindowArrangeMath.MaxPixels || y > WindowArrangeMath.MaxPixels)
                {
                    refusal = AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        Localization.Format(T, "Give non-negative whole window pixel coordinates for --{0} and --{1}.", xOpt, yOpt));
                    return false;
                }
                spec.X = x;
                spec.Y = y;
            }
            else if (control != null)
            {
                spec.Control = control.Trim();
                spec.Kind = kind?.Trim();
            }

            return true;
        }

        // ------------------------------------------------------------------ target resolution

        private static bool TryResolvePoint(DesktopWindowInfo target, WindowGeometry geometry, PointTargetSpec spec,
            IWindowInputCommandHost host, Func<string, string> T, CancellationToken token,
            ref IReadOnlyList<WindowControlInfo>? cachedControls, out ResolvedPoint? point, out AppCommandResponse? refusal)
        {
            point = null;
            refusal = null;

            if (spec.X.HasValue && spec.Y.HasValue)
            {
                int wx = spec.X.Value;
                int wy = spec.Y.Value;
                if (wx < 0 || wy < 0 || wx >= geometry.Frame.Width || wy >= geometry.Frame.Height)
                {
                    refusal = AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        Localization.Format(T, "Point ({0}, {1}) is outside the window frame ({2} by {3}).",
                            wx, wy, geometry.Frame.Width, geometry.Frame.Height));
                    return false;
                }
                int sx = geometry.Frame.X + wx;
                int sy = geometry.Frame.Y + wy;
                if (host.IsPointPasswordField(sx, sy))
                {
                    refusal = PasswordRefused(T);
                    return false;
                }
                point = new ResolvedPoint(sx, sy, wx, wy, null);
                return true;
            }

            if (cachedControls == null)
            {
                WindowReadResult read = host.ReadControls(target.Handle, token);
                if (read.Status == WindowReadStatus.WindowElevated)
                {
                    refusal = AppCommandResponse.Refused(AppCommandReasons.Elevation, AppCommandExit.Permission,
                        T("The named window runs as administrator, so CyrFlip cannot send input to it. Run CyrFlip as administrator, then try again."));
                    return false;
                }
                if (read.Status == WindowReadStatus.TimedOut)
                {
                    refusal = TimedOut(T);
                    return false;
                }
                if (read.Status == WindowReadStatus.WindowHidden)
                {
                    refusal = WindowGone(T);
                    return false;
                }
                if (read.Status != WindowReadStatus.Ok)
                {
                    refusal = AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                        T("The named window's controls could not be read."));
                    return false;
                }
                cachedControls = read.Controls;
            }

            IReadOnlyList<WindowControlInfo> controls = cachedControls;
            List<int> hits = ControlMatcher.Find(controls, spec.Control!, spec.Kind);
            if (hits.Count == 0)
            {
                List<int> closest = ControlMatcher.Closest(controls, spec.Control!, spec.Kind);
                string message = closest.Count > 0
                    ? Localization.Format(T, "No control matched. Closest: {0}.", ControlMatcher.ShowList(controls, closest))
                    : T("No control matched. Run \"window read\" on that window to see its control ids and names.");
                refusal = AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady, message);
                return false;
            }
            if (hits.Count > 1)
            {
                List<int> visible = hits.Where(i => controls[i].HasBounds && !controls[i].Offscreen).ToList();
                if (visible.Count > 0) hits = visible;
            }
            if (hits.Count > 1)
            {
                refusal = AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    Localization.Format(T, "More than one control matches: {0}. Give its automation id, or add --kind.",
                        ControlMatcher.ShowList(controls, hits)));
                return false;
            }

            WindowControlInfo control = controls[hits[0]];
            if (control.IsPassword)
            {
                refusal = PasswordRefused(T);
                return false;
            }
            if (!control.HasBounds || control.Offscreen)
            {
                refusal = AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                    T("The named control has no visible position on screen right now."));
                return false;
            }

            int screenX = control.X + control.Width / 2;
            int screenY = control.Y + control.Height / 2;
            if (host.IsPointPasswordField(screenX, screenY))
            {
                refusal = PasswordRefused(T);
                return false;
            }
            point = new ResolvedPoint(screenX, screenY, screenX - geometry.Frame.X, screenY - geometry.Frame.Y,
                string.IsNullOrEmpty(control.Name) ? control.AutomationId : control.Name);
            return true;
        }

        // ------------------------------------------------------------------ per-event safety gate

        private static AppCommandResponse? CheckBeforeEvent(IntPtr targetHandle, IWindowInputCommandHost host,
            InputGuard guard, CancellationToken token, Func<string, string> T, int completed, int total)
        {
            InputGuardState state = guard.State;
            if (state == InputGuardState.Cancelled)
            {
                AppCommandResponse cancelled = AppCommandResponse.Failed(AppCommandReasons.Cancelled, AppCommandExit.Cancelled,
                    T("Stopped: Esc was pressed."));
                cancelled.Data = ProgressData(completed, total);
                return cancelled;
            }
            if (state == InputGuardState.InterruptedByPerson)
            {
                AppCommandResponse interrupted = AppCommandResponse.Failed(AppCommandReasons.InterruptedByPerson, AppCommandExit.Cancelled,
                    T("Interrupted by the person."));
                interrupted.Data = ProgressData(completed, total);
                return interrupted;
            }
            if (token.IsCancellationRequested)
            {
                AppCommandResponse timedOut = TimedOut(T);
                timedOut.Data = ProgressData(completed, total);
                return timedOut;
            }
            if (host.IsSecureDesktopActive())
                return SecureDesktopRefused(T);
            if (host.ForegroundWindow() != targetHandle)
            {
                AppCommandResponse lost = AppCommandResponse.Failed(AppCommandReasons.WindowNotForeground, AppCommandExit.NotReady,
                    T("Another window took the focus before input finished, so CyrFlip stopped."));
                lost.Data = ProgressData(completed, total);
                return lost;
            }
            return null;
        }

        private static Dictionary<string, object> ProgressData(int completed, int total) => new Dictionary<string, object>
        {
            ["completed"] = completed,
            ["total"] = total,
        };

        // ------------------------------------------------------------------ focus helper (optional target click before keys/text)

        private static AppCommandResponse? FocusPointBeforeKeyboard(DesktopWindowInfo target, ResolvedPoint point,
            IWindowInputCommandHost host, InputGuard guard, CancellationToken token, Func<string, string> T)
        {
            AppCommandResponse? gate = CheckBeforeEvent(target.Handle, host, guard, token, T, 0, 1);
            if (gate != null) return gate;
            if (!host.SendMouseMove(point.ScreenX, point.ScreenY))
                return InjectFailed(T);

            gate = CheckBeforeEvent(target.Handle, host, guard, token, T, 0, 1);
            if (gate != null) return gate;
            if (!host.SendMouseButton(InputMouseButton.Left, up: false))
                return InjectFailed(T);

            try
            {
                gate = CheckBeforeEvent(target.Handle, host, guard, token, T, 0, 1);
                if (gate != null) return gate;
            }
            finally
            {
                host.SendMouseButton(InputMouseButton.Left, up: true);
            }

            host.WaitStep(guard, ClickSettleMs, token);
            gate = CheckBeforeEvent(target.Handle, host, guard, token, T, 0, 1);
            if (gate != null) return gate;

            if (host.IsFocusedPasswordField(target.Handle))
                return PasswordRefused(T);
            return null;
        }

        // ------------------------------------------------------------------ verbs

        private static AppCommandResponse ExecuteKeys(DesktopWindowInfo target, ParsedInputRequest parsed, ResolvedPoint? point,
            IWindowInputCommandHost host, InputGuard guard, Func<string, string> T, CancellationToken token)
        {
            if (point != null)
            {
                AppCommandResponse? focusFail = FocusPointBeforeKeyboard(target, point, host, guard, token, T);
                if (focusFail != null) return focusFail;
            }

            Hotkey chord = parsed.Keys!.Value;
            var modifiers = new List<int>(4);
            if (chord.Ctrl) modifiers.Add(VkControl);
            if (chord.Shift) modifiers.Add(VkShift);
            if (chord.Alt) modifiers.Add(VkMenu);
            if (chord.Win) modifiers.Add(VkLWin);

            int totalEvents = modifiers.Count * 2 + 2;
            int sentEvents = 0;
            var heldModifiers = new List<int>(4);
            bool triggerDown = false;

            try
            {
                foreach (int modVk in modifiers)
                {
                    AppCommandResponse? gate = CheckBeforeEvent(target.Handle, host, guard, token, T, sentEvents, totalEvents);
                    if (gate != null) return gate;
                    if (!host.SendKeyEvent(modVk, up: false, allowAppChords: true))
                        return InjectFailed(T);
                    heldModifiers.Add(modVk);
                    sentEvents++;
                }

                AppCommandResponse? downGate = CheckBeforeEvent(target.Handle, host, guard, token, T, sentEvents, totalEvents);
                if (downGate != null) return downGate;
                if (!host.SendKeyEvent(chord.Vk, up: false, allowAppChords: true))
                    return InjectFailed(T);
                triggerDown = true;
                sentEvents++;

                AppCommandResponse? upGate = CheckBeforeEvent(target.Handle, host, guard, token, T, sentEvents, totalEvents);
                if (upGate != null) return upGate;
                if (!host.SendKeyEvent(chord.Vk, up: true, allowAppChords: true))
                    return InjectFailed(T);
                triggerDown = false;
                sentEvents++;

                for (int i = heldModifiers.Count - 1; i >= 0; i--)
                {
                    int modVk = heldModifiers[i];
                    AppCommandResponse? relGate = CheckBeforeEvent(target.Handle, host, guard, token, T, sentEvents, totalEvents);
                    if (relGate != null) return relGate;
                    if (!host.SendKeyEvent(modVk, up: true, allowAppChords: true))
                        return InjectFailed(T);
                    heldModifiers.RemoveAt(i);
                    sentEvents++;
                }
            }
            finally
            {
                if (triggerDown)
                    host.SendKeyEvent(chord.Vk, up: true, allowAppChords: false);
                for (int i = heldModifiers.Count - 1; i >= 0; i--)
                    host.SendKeyEvent(heldModifiers[i], up: true, allowAppChords: false);
            }

            Dictionary<string, object> data = WindowData(target, "keys");
            data["keys"] = chord.Display;
            return AppCommandResponse.Done(
                Localization.Format(T, "Sent {0} to \"{1}\".", chord.Display, Shown(target)),
                data);
        }

        private static AppCommandResponse ExecuteText(DesktopWindowInfo target, ParsedInputRequest parsed, ResolvedPoint? point,
            IWindowInputCommandHost host, InputGuard guard, Func<string, string> T, CancellationToken token)
        {
            if (point != null)
            {
                AppCommandResponse? focusFail = FocusPointBeforeKeyboard(target, point, host, guard, token, T);
                if (focusFail != null) return focusFail;
            }

            string text = parsed.Text!;
            int totalChars = text.Length;
            int sentChars = 0;

            for (int i = 0; i < text.Length; i++)
            {
                AppCommandResponse? gate = CheckBeforeEvent(target.Handle, host, guard, token, T, sentChars, totalChars);
                if (gate != null) return gate;

                char ch = text[i];
                if (ch == '\r')
                {
                    if (!TapSpecialKey(target.Handle, VkReturn, host, guard, token, T, sentChars, totalChars, out AppCommandResponse? err))
                        return err!;
                    sentChars++;
                    if (i + 1 < text.Length && text[i + 1] == '\n')
                    {
                        i++;
                        sentChars++;
                    }
                }
                else if (ch == '\n')
                {
                    if (!TapSpecialKey(target.Handle, VkReturn, host, guard, token, T, sentChars, totalChars, out AppCommandResponse? err))
                        return err!;
                    sentChars++;
                }
                else if (ch == '\t')
                {
                    if (!TapSpecialKey(target.Handle, VkTab, host, guard, token, T, sentChars, totalChars, out AppCommandResponse? err))
                        return err!;
                    sentChars++;
                }
                else if (parsed.TextMode == InputTextMode.Unicode)
                {
                    if (!host.SendUnicodeChar(ch))
                        return InjectFailed(T);
                    sentChars++;
                }
                else
                {
                    if (!host.TryMapLayoutKey(target.Handle, ch, out int vk, out bool shift, out bool ctrl, out bool alt))
                    {
                        AppCommandResponse unmapped = AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                            T("The target window's active keyboard layout has no key for one of the characters."));
                        unmapped.Data = ProgressData(sentChars, totalChars);
                        return unmapped;
                    }
                    if (!TapLayoutKey(target.Handle, vk, shift, ctrl, alt, host, guard, token, T, sentChars, totalChars, out AppCommandResponse? err))
                        return err!;
                    sentChars++;
                }

                if (parsed.TextDelayMs > 0 && i + 1 < text.Length)
                    host.WaitStep(guard, parsed.TextDelayMs, token);
            }

            AppCommandResponse? endGate = CheckBeforeEvent(target.Handle, host, guard, token, T, sentChars, totalChars);
            if (endGate != null) return endGate;

            Dictionary<string, object> data = WindowData(target, "text");
            data["characters"] = sentChars;
            data["mode"] = parsed.TextMode == InputTextMode.LayoutKeys ? "layout-keys" : "unicode";
            return AppCommandResponse.Done(
                Localization.Format(T, "Typed {0} character(s) into \"{1}\".", sentChars, Shown(target)),
                data);
        }

        private static bool TapSpecialKey(IntPtr targetHandle, int vk, IWindowInputCommandHost host, InputGuard guard,
            CancellationToken token, Func<string, string> T, int sentChars, int totalChars, out AppCommandResponse? failure)
        {
            failure = null;
            bool down = false;
            try
            {
                if (!host.SendKeyEvent(vk, up: false, allowAppChords: false))
                {
                    failure = InjectFailed(T);
                    return false;
                }
                down = true;
                failure = CheckBeforeEvent(targetHandle, host, guard, token, T, sentChars, totalChars);
                if (failure != null) return false;
                if (!host.SendKeyEvent(vk, up: true, allowAppChords: false))
                {
                    failure = InjectFailed(T);
                    return false;
                }
                down = false;
                return true;
            }
            finally
            {
                if (down) host.SendKeyEvent(vk, up: true, allowAppChords: false);
            }
        }

        private static bool TapLayoutKey(IntPtr targetHandle, int vk, bool shift, bool ctrl, bool alt,
            IWindowInputCommandHost host, InputGuard guard, CancellationToken token, Func<string, string> T,
            int sentChars, int totalChars, out AppCommandResponse? failure)
        {
            failure = null;
            var mods = new List<int>(3);
            if (ctrl) mods.Add(VkControl);
            if (alt) mods.Add(VkMenu);
            if (shift) mods.Add(VkShift);

            var held = new List<int>(3);
            bool keyDown = false;
            try
            {
                foreach (int modVk in mods)
                {
                    failure = CheckBeforeEvent(targetHandle, host, guard, token, T, sentChars, totalChars);
                    if (failure != null) return false;
                    if (!host.SendKeyEvent(modVk, up: false, allowAppChords: false))
                    {
                        failure = InjectFailed(T);
                        return false;
                    }
                    held.Add(modVk);
                }

                failure = CheckBeforeEvent(targetHandle, host, guard, token, T, sentChars, totalChars);
                if (failure != null) return false;
                if (!host.SendKeyEvent(vk, up: false, allowAppChords: false))
                {
                    failure = InjectFailed(T);
                    return false;
                }
                keyDown = true;

                failure = CheckBeforeEvent(targetHandle, host, guard, token, T, sentChars, totalChars);
                if (failure != null) return false;
                if (!host.SendKeyEvent(vk, up: true, allowAppChords: false))
                {
                    failure = InjectFailed(T);
                    return false;
                }
                keyDown = false;

                for (int i = held.Count - 1; i >= 0; i--)
                {
                    int modVk = held[i];
                    failure = CheckBeforeEvent(targetHandle, host, guard, token, T, sentChars, totalChars);
                    if (failure != null) return false;
                    if (!host.SendKeyEvent(modVk, up: true, allowAppChords: false))
                    {
                        failure = InjectFailed(T);
                        return false;
                    }
                    held.RemoveAt(i);
                }
                return true;
            }
            finally
            {
                if (keyDown) host.SendKeyEvent(vk, up: true, allowAppChords: false);
                for (int i = held.Count - 1; i >= 0; i--)
                    host.SendKeyEvent(held[i], up: true, allowAppChords: false);
            }
        }

        private static AppCommandResponse ExecuteClick(DesktopWindowInfo target, ParsedInputRequest parsed, ResolvedPoint point,
            IWindowInputCommandHost host, InputGuard guard, Func<string, string> T, CancellationToken token)
        {
            int clicks = parsed.DoubleClick ? 2 : 1;
            int totalSteps = 1 + clicks * 2;
            int completed = 0;

            AppCommandResponse? gate = CheckBeforeEvent(target.Handle, host, guard, token, T, completed, totalSteps);
            if (gate != null) return gate;
            if (!host.SendMouseMove(point.ScreenX, point.ScreenY))
                return InjectFailed(T);
            completed++;

            for (int c = 0; c < clicks; c++)
            {
                bool buttonDown = false;
                try
                {
                    gate = CheckBeforeEvent(target.Handle, host, guard, token, T, completed, totalSteps);
                    if (gate != null) return gate;
                    if (!host.SendMouseButton(parsed.Button, up: false))
                        return InjectFailed(T);
                    buttonDown = true;
                    completed++;

                    gate = CheckBeforeEvent(target.Handle, host, guard, token, T, completed, totalSteps);
                    if (gate != null) return gate;
                    if (!host.SendMouseButton(parsed.Button, up: true))
                        return InjectFailed(T);
                    buttonDown = false;
                    completed++;
                }
                finally
                {
                    if (buttonDown)
                        host.SendMouseButton(parsed.Button, up: true);
                }

                if (c + 1 < clicks)
                    host.WaitStep(guard, ClickSettleMs, token);
            }

            Dictionary<string, object> data = WindowData(target, "click");
            data["button"] = ButtonWord(parsed.Button);
            data["double"] = parsed.DoubleClick;
            data["x"] = point.WindowX;
            data["y"] = point.WindowY;
            data["screenX"] = point.ScreenX;
            data["screenY"] = point.ScreenY;
            if (!string.IsNullOrEmpty(point.ControlName)) data["control"] = point.ControlName!;
            return AppCommandResponse.Done(
                Localization.Format(T, "Clicked in \"{0}\" at ({1}, {2}).", Shown(target), point.WindowX, point.WindowY),
                data);
        }

        private static AppCommandResponse ExecuteHover(DesktopWindowInfo target, ParsedInputRequest parsed, ResolvedPoint point,
            IWindowInputCommandHost host, InputGuard guard, Func<string, string> T, CancellationToken token)
        {
            AppCommandResponse? gate = CheckBeforeEvent(target.Handle, host, guard, token, T, 0, 1);
            if (gate != null) return gate;
            if (!host.SendMouseMove(point.ScreenX, point.ScreenY))
                return InjectFailed(T);

            int remaining = parsed.HoldMs;
            while (remaining > 0)
            {
                int slice = Math.Min(HoverSliceMs, remaining);
                host.WaitStep(guard, slice, token);
                gate = CheckBeforeEvent(target.Handle, host, guard, token, T, 1, 1);
                if (gate != null) return gate;
                remaining -= slice;
            }

            gate = CheckBeforeEvent(target.Handle, host, guard, token, T, 1, 1);
            if (gate != null) return gate;

            Dictionary<string, object> data = WindowData(target, "hover");
            data["holdMs"] = parsed.HoldMs;
            data["x"] = point.WindowX;
            data["y"] = point.WindowY;
            data["screenX"] = point.ScreenX;
            data["screenY"] = point.ScreenY;
            if (!string.IsNullOrEmpty(point.ControlName)) data["control"] = point.ControlName!;
            return AppCommandResponse.Done(
                Localization.Format(T, "Hovered in \"{0}\" at ({1}, {2}).", Shown(target), point.WindowX, point.WindowY),
                data);
        }

        private static AppCommandResponse ExecuteScroll(DesktopWindowInfo target, ParsedInputRequest parsed, ResolvedPoint point,
            IWindowInputCommandHost host, InputGuard guard, Func<string, string> T, CancellationToken token)
        {
            int totalSteps = Math.Abs(parsed.ScrollDelta) + 1;
            int completed = 0;

            AppCommandResponse? gate = CheckBeforeEvent(target.Handle, host, guard, token, T, completed, totalSteps);
            if (gate != null) return gate;
            if (!host.SendMouseMove(point.ScreenX, point.ScreenY))
                return InjectFailed(T);
            completed++;

            int sign = parsed.ScrollDelta > 0 ? 1 : -1;
            int count = Math.Abs(parsed.ScrollDelta);
            for (int i = 0; i < count; i++)
            {
                gate = CheckBeforeEvent(target.Handle, host, guard, token, T, completed, totalSteps);
                if (gate != null) return gate;
                if (!host.SendMouseWheel(parsed.ScrollAxis, sign))
                    return InjectFailed(T);
                completed++;
            }

            Dictionary<string, object> data = WindowData(target, "scroll");
            data["axis"] = parsed.ScrollAxis == InputScrollAxis.Horizontal ? "horizontal" : "vertical";
            data["delta"] = parsed.ScrollDelta;
            data["x"] = point.WindowX;
            data["y"] = point.WindowY;
            data["screenX"] = point.ScreenX;
            data["screenY"] = point.ScreenY;
            if (!string.IsNullOrEmpty(point.ControlName)) data["control"] = point.ControlName!;
            return AppCommandResponse.Done(
                Localization.Format(T, "Scrolled {0} step(s) in \"{1}\".", parsed.ScrollDelta, Shown(target)),
                data);
        }

        private static AppCommandResponse ExecuteDrag(DesktopWindowInfo target, ParsedInputRequest parsed,
            ResolvedPoint fromPoint, ResolvedPoint toPoint,
            IWindowInputCommandHost host, InputGuard guard, Func<string, string> T, CancellationToken token)
        {
            IReadOnlyList<(int x, int y)> path = WindowInputMath.InterpolateDrag(
                fromPoint.ScreenX, fromPoint.ScreenY, toPoint.ScreenX, toPoint.ScreenY, parsed.DragSteps);
            int totalSteps = 3 + path.Count;
            int completed = 0;
            bool buttonDown = false;

            try
            {
                AppCommandResponse? gate = CheckBeforeEvent(target.Handle, host, guard, token, T, completed, totalSteps);
                if (gate != null) return gate;
                if (!host.SendMouseMove(fromPoint.ScreenX, fromPoint.ScreenY))
                    return InjectFailed(T);
                completed++;

                gate = CheckBeforeEvent(target.Handle, host, guard, token, T, completed, totalSteps);
                if (gate != null) return gate;
                if (!host.SendMouseButton(parsed.Button, up: false))
                    return InjectFailed(T);
                buttonDown = true;
                completed++;

                foreach ((int sx, int sy) in path)
                {
                    host.WaitStep(guard, DragStepDelayMs, token);
                    gate = CheckBeforeEvent(target.Handle, host, guard, token, T, completed, totalSteps);
                    if (gate != null) return gate;
                    if (!host.SendMouseMove(sx, sy))
                        return InjectFailed(T);
                    completed++;
                }

                gate = CheckBeforeEvent(target.Handle, host, guard, token, T, completed, totalSteps);
                if (gate != null) return gate;
                if (!host.SendMouseButton(parsed.Button, up: true))
                    return InjectFailed(T);
                buttonDown = false;
                completed++;
            }
            finally
            {
                if (buttonDown)
                    host.SendMouseButton(parsed.Button, up: true);
            }

            Dictionary<string, object> data = WindowData(target, "drag");
            data["button"] = ButtonWord(parsed.Button);
            data["steps"] = parsed.DragSteps;
            data["fromX"] = fromPoint.WindowX;
            data["fromY"] = fromPoint.WindowY;
            data["toX"] = toPoint.WindowX;
            data["toY"] = toPoint.WindowY;
            return AppCommandResponse.Done(
                Localization.Format(T, "Dragged in \"{0}\" from ({1}, {2}) to ({3}, {4}).",
                    Shown(target), fromPoint.WindowX, fromPoint.WindowY, toPoint.WindowX, toPoint.WindowY),
                data);
        }

        // ------------------------------------------------------------------ helpers & refusals

        private static string ButtonWord(InputMouseButton button)
        {
            switch (button)
            {
                case InputMouseButton.Right: return "right";
                case InputMouseButton.Middle: return "middle";
                default: return "left";
            }
        }

        private static Dictionary<string, object> WindowData(DesktopWindowInfo target, string action) => new Dictionary<string, object>
        {
            ["title"] = target.Title,
            ["program"] = target.Program,
            ["pid"] = unchecked((int)target.Pid),
            ["action"] = action,
        };

        private static string Shown(DesktopWindowInfo target)
            => string.IsNullOrWhiteSpace(target.Title) ? target.Program : target.Title;

        private static AppCommandResponse WindowGone(Func<string, string> T)
            => AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                T("The named window closed before CyrFlip could send input."));

        private static AppCommandResponse SecureDesktopRefused(Func<string, string> T)
            => AppCommandResponse.Refused(AppCommandReasons.SecureDesktop, AppCommandExit.Permission,
                T("A sign-in, lock, or elevation screen is active, so CyrFlip cannot send input."));

        private static AppCommandResponse PasswordRefused(Func<string, string> T)
            => AppCommandResponse.Refused(AppCommandReasons.PasswordField, AppCommandExit.Permission,
                T("CyrFlip never sends input into a password field."));

        private static AppCommandResponse TimedOut(Func<string, string> T)
            => AppCommandResponse.Failed(AppCommandReasons.Timeout, AppCommandExit.NotProven,
                T("CyrFlip did not answer in time. It may still be working."));

        private static AppCommandResponse InjectFailed(Func<string, string> T)
            => AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                T("Windows did not accept the input."));
    }
}
