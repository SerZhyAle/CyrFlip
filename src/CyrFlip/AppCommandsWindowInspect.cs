using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CyrFlip
{
    /// <summary>
    /// One visible, titled top-level window on the desktop as <c>window list</c> and <c>window wait</c> report it
    /// (ticket CYRFLP-0203). Geometry is in physical screen pixels; for minimized windows it carries the restored bounds.
    /// </summary>
    internal sealed class DesktopWindowInfo
    {
        public DesktopWindowInfo(IntPtr handle, uint pid, string title, string program,
            int x, int y, int width, int height, bool minimized, int screen, bool primaryScreen)
        {
            Handle = handle;
            Pid = pid;
            Title = title;
            Program = program;
            X = x;
            Y = y;
            Width = width;
            Height = height;
            Minimized = minimized;
            Screen = screen;
            PrimaryScreen = primaryScreen;
        }

        public IntPtr Handle { get; }
        public uint Pid { get; }
        public string Title { get; }
        public string Program { get; }
        public int X { get; }
        public int Y { get; }
        public int Width { get; }
        public int Height { get; }
        public bool Minimized { get; }
        public int Screen { get; }
        public bool PrimaryScreen { get; }

        internal Dictionary<string, object> ToMap(string title) => new Dictionary<string, object>
        {
            ["title"] = title,
            ["program"] = Program,
            ["pid"] = unchecked((int)Pid),
            ["x"] = X,
            ["y"] = Y,
            ["width"] = Width,
            ["height"] = Height,
            ["minimized"] = Minimized,
            ["screen"] = Screen,
            ["primaryScreen"] = PrimaryScreen,
        };
    }

    /// <summary>Outcome of reading a window's UI Automation control tree (ticket CYRFLP-0204).</summary>
    internal enum WindowReadStatus
    {
        Ok,
        WindowHidden,
        WindowElevated,
        ReadFailed,
        TimedOut,
    }

    /// <summary>
    /// One control or group reported by <c>window read</c> and matched by <c>screenshot window --control</c>
    /// (ticket CYRFLP-0204). Password fields carry <see cref="IsPassword"/> = true and <see cref="Value"/> = null
    /// regardless of constructor inputs so secret text can never cross into any response.
    /// </summary>
    internal sealed class WindowControlInfo
    {
        public WindowControlInfo(string kind, string name, int depth, bool enabled, bool isPassword,
            string? value, string? state, string? automationId,
            int x, int y, int width, int height, bool offscreen)
        {
            Kind = kind ?? "";
            Name = name ?? "";
            Depth = depth;
            Enabled = enabled;
            IsPassword = isPassword;
            Value = isPassword ? null : value;
            State = state;
            AutomationId = automationId;
            X = x;
            Y = y;
            Width = width;
            Height = height;
            Offscreen = offscreen;
        }

        public string Kind { get; }
        public string Name { get; }
        public int Depth { get; }
        public bool Enabled { get; }
        public bool IsPassword { get; }
        public string? Value { get; }
        public string? State { get; }
        public string? AutomationId { get; }
        public int X { get; }
        public int Y { get; }
        public int Width { get; }
        public int Height { get; }
        public bool Offscreen { get; }

        public Rectangle Bounds => new Rectangle(X, Y, Width, Height);
        public bool HasBounds => Width > 0 && Height > 0;

        internal Dictionary<string, object> ToMap(string name, string? value, string? automationId)
        {
            var map = new Dictionary<string, object>
            {
                ["kind"] = Kind,
                ["name"] = name,
                ["depth"] = Depth,
                ["enabled"] = Enabled,
            };
            if (IsPassword)
            {
                map["password"] = true;
            }
            else if (!string.IsNullOrEmpty(value))
            {
                map["value"] = value!;
            }
            if (!string.IsNullOrEmpty(State)) map["state"] = State!;
            if (!string.IsNullOrEmpty(automationId)) map["automationId"] = automationId!;
            if (Offscreen) map["offscreen"] = true;
            if (HasBounds)
            {
                map["x"] = X;
                map["y"] = Y;
                map["width"] = Width;
                map["height"] = Height;
            }
            return map;
        }
    }

    /// <summary>Result of reading UI Automation controls from one window (ticket CYRFLP-0204).</summary>
    internal sealed class WindowReadResult
    {
        private WindowReadResult(WindowReadStatus status, IReadOnlyList<WindowControlInfo> controls, bool traversalTruncated)
        {
            Status = status;
            Controls = controls;
            TraversalTruncated = traversalTruncated;
        }

        public WindowReadStatus Status { get; }
        public IReadOnlyList<WindowControlInfo> Controls { get; }
        public bool TraversalTruncated { get; }

        public static WindowReadResult Ok(IReadOnlyList<WindowControlInfo> controls, bool traversalTruncated = false)
            => new WindowReadResult(WindowReadStatus.Ok, controls, traversalTruncated);

        public static WindowReadResult Fail(WindowReadStatus status)
            => new WindowReadResult(status, Array.Empty<WindowControlInfo>(), false);
    }

    internal enum WindowControlMatchKind
    {
        None,
        OffscreenOnly,
        Ambiguous,
        Matched,
    }

    internal sealed class WindowControlMatch
    {
        private WindowControlMatch(WindowControlMatchKind kind, WindowControlInfo? control)
        {
            Kind = kind;
            Control = control;
        }

        public WindowControlMatchKind Kind { get; }
        public WindowControlInfo? Control { get; }

        public static WindowControlMatch None() => new WindowControlMatch(WindowControlMatchKind.None, null);
        public static WindowControlMatch OffscreenOnly() => new WindowControlMatch(WindowControlMatchKind.OffscreenOnly, null);
        public static WindowControlMatch Ambiguous() => new WindowControlMatch(WindowControlMatchKind.Ambiguous, null);
        public static WindowControlMatch Found(WindowControlInfo control) => new WindowControlMatch(WindowControlMatchKind.Matched, control);
    }

    /// <summary>
    /// Pure control/group matcher for <c>screenshot window --control</c> (ticket CYRFLP-0204): matches visible
    /// bounded controls in priority order (exact Name, exact AutomationId, substring Name) and collapses a
    /// container whose inner label shares the same text.
    /// </summary>
    internal static class WindowControlMatcher
    {
        private const int ContainerTolerancePx = 2;

        internal static WindowControlMatch Match(IReadOnlyList<WindowControlInfo> controls, string query)
        {
            string trimmed = (query ?? "").Trim();
            if (trimmed.Length == 0) return WindowControlMatch.None();

            var visible = new List<WindowControlInfo>();
            foreach (WindowControlInfo c in controls)
            {
                if (c.HasBounds && !c.Offscreen) visible.Add(c);
            }

            List<WindowControlInfo> tier = FindMatches(visible, trimmed, byNameExact: true, byAutomationId: false);
            if (tier.Count == 0) tier = FindMatches(visible, trimmed, byNameExact: false, byAutomationId: true);
            if (tier.Count == 0) tier = FindMatches(visible, trimmed, byNameExact: false, byAutomationId: false);

            if (tier.Count == 1) return WindowControlMatch.Found(tier[0]);
            if (tier.Count > 1)
            {
                WindowControlInfo? collapsed = TryCollapseContainer(tier);
                return collapsed != null ? WindowControlMatch.Found(collapsed) : WindowControlMatch.Ambiguous();
            }

            foreach (WindowControlInfo c in controls)
            {
                if (MatchesExactName(c, trimmed) || MatchesAutomationId(c, trimmed) || MatchesSubstringName(c, trimmed))
                    return WindowControlMatch.OffscreenOnly();
            }
            return WindowControlMatch.None();
        }

        private static List<WindowControlInfo> FindMatches(List<WindowControlInfo> source, string query,
            bool byNameExact, bool byAutomationId)
        {
            var matches = new List<WindowControlInfo>();
            foreach (WindowControlInfo c in source)
            {
                bool hit = byNameExact
                    ? MatchesExactName(c, query)
                    : (byAutomationId ? MatchesAutomationId(c, query) : MatchesSubstringName(c, query));
                if (hit) matches.Add(c);
            }
            return matches;
        }

        private static bool MatchesExactName(WindowControlInfo c, string query)
            => c.Name.Length > 0 && string.Equals(c.Name.Trim(), query, StringComparison.OrdinalIgnoreCase);

        private static bool MatchesAutomationId(WindowControlInfo c, string query)
            => !string.IsNullOrEmpty(c.AutomationId)
               && string.Equals(c.AutomationId!.Trim(), query, StringComparison.OrdinalIgnoreCase);

        private static bool MatchesSubstringName(WindowControlInfo c, string query)
            => c.Name.Length > 0 && c.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;

        private static WindowControlInfo? TryCollapseContainer(List<WindowControlInfo> matches)
        {
            List<WindowControlInfo> ordered = matches.OrderBy(c => c.Depth).ToList();
            WindowControlInfo outer = ordered[0];
            Rectangle outerBounds = outer.Bounds;
            for (int i = 1; i < ordered.Count; i++)
            {
                WindowControlInfo inner = ordered[i];
                if (inner.Depth <= outer.Depth) return null;
                if (!ContainsWithTolerance(outerBounds, inner.Bounds, ContainerTolerancePx)) return null;
            }
            return outer;
        }

        private static bool ContainsWithTolerance(Rectangle outer, Rectangle inner, int tolerance)
            => inner.Left >= outer.Left - tolerance
               && inner.Top >= outer.Top - tolerance
               && inner.Right <= outer.Right + tolerance
               && inner.Bottom <= outer.Bottom + tolerance;
    }

    /// <summary>
    /// What <c>window list</c>, <c>window wait</c>, and <c>window read</c> need from the desktop (tickets CYRFLP-0203,
    /// CYRFLP-0204): visible top-level windows, readiness and elevation probes, UIA reading, a monotonic clock, and an
    /// async delay. Tests supply a scripted fake.
    /// </summary>
    internal interface IWindowInspectCommandHost
    {
        IReadOnlyList<DesktopWindowInfo> VisibleWindows();
        bool IsWindowReady(IntPtr window);
        bool IsWindowElevated(IntPtr window);
        WindowReadResult ReadWindow(IntPtr window, CancellationToken token);
        long ElapsedMs();
        Task DelayAsync(int milliseconds, CancellationToken token);
    }

    /// <summary>
    /// The pictures <c>window wait --still-ms</c> compares (ticket CYRFLP-0228), beside the inspection host so the
    /// hosts that never look at pixels stay as they are. Null when the window cannot be pictured now.
    /// </summary>
    internal interface IWindowFrameSource
    {
        PixelImage? Frame(IntPtr window);
    }

    /// <summary>Outcome of inspecting pixels returned by <c>PrintWindow</c> over a canary-filled surface.</summary>
    internal enum CoveredFrameState
    {
        Ok,
        Untouched,
        AllBlack,
    }

    /// <summary>
    /// Pure pixel and rectangle helpers for <c>screenshot window --covered</c> (ticket CYRFLP-0203), so the canary /
    /// black-frame detection and DWM extended-frame cropping are unit-tested without Win32 windows.
    /// </summary>
    internal static class WindowCaptureAnalysis
    {
        internal static Color CoveredCanaryColor => Color.FromArgb(255, 0, 255);

        internal static CoveredFrameState AnalyzePixels(byte[] bgra, int width, int height,
            byte canaryB, byte canaryG, byte canaryR)
            => AnalyzePixels(bgra, width, height, width * 4, canaryB, canaryG, canaryR);

        internal static CoveredFrameState AnalyzePixels(byte[] bgra, int width, int height, int stride,
            byte canaryB, byte canaryG, byte canaryR)
        {
            if (width <= 0 || height <= 0 || stride < width * 4 || bgra.Length < (height - 1) * stride + width * 4)
                return CoveredFrameState.Untouched;

            bool allCanary = true;
            bool allBlack = true;
            for (int y = 0; y < height; y++)
            {
                int row = y * stride;
                for (int x = 0; x < width; x++)
                {
                    int offset = row + x * 4;
                    byte b = bgra[offset];
                    byte g = bgra[offset + 1];
                    byte r = bgra[offset + 2];
                    if (b != canaryB || g != canaryG || r != canaryR) allCanary = false;
                    if (b != 0 || g != 0 || r != 0) allBlack = false;
                    if (!allCanary && !allBlack) return CoveredFrameState.Ok;
                }
            }
            if (allCanary) return CoveredFrameState.Untouched;
            if (allBlack) return CoveredFrameState.AllBlack;
            return CoveredFrameState.Ok;
        }

        internal static CoveredFrameState AnalyzeBitmap(Bitmap bitmap, byte canaryB, byte canaryG, byte canaryR)
        {
            int width = bitmap.Width;
            int height = bitmap.Height;
            if (width <= 0 || height <= 0) return CoveredFrameState.Untouched;

            BitmapData data = bitmap.LockBits(new Rectangle(0, 0, width, height),
                ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try
            {
                int stride = Math.Abs(data.Stride);
                var bytes = new byte[stride * height];
                if (data.Stride > 0)
                {
                    Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
                }
                else
                {
                    for (int y = 0; y < height; y++)
                        Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), bytes, y * stride, stride);
                }
                return AnalyzePixels(bytes, width, height, stride, canaryB, canaryG, canaryR);
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
        }

        /// <summary>
        /// Computes the DWM extended frame rectangle relative to <paramref name="windowRect"/>'s origin
        /// (0, 0), clamped to the captured bitmap; falls back to the full <paramref name="windowRect"/> size.
        /// </summary>
        internal static Rectangle FrameCropInWindow(Rectangle windowRect, Rectangle extendedFrameBounds)
        {
            if (windowRect.Width <= 0 || windowRect.Height <= 0) return Rectangle.Empty;
            var full = new Rectangle(0, 0, windowRect.Width, windowRect.Height);
            if (extendedFrameBounds.Width <= 0 || extendedFrameBounds.Height <= 0) return full;
            Rectangle overlap = Rectangle.Intersect(windowRect, extendedFrameBounds);
            if (overlap.Width <= 0 || overlap.Height <= 0) return full;
            overlap.Offset(-windowRect.X, -windowRect.Y);
            overlap.Intersect(full);
            return overlap.Width > 0 && overlap.Height > 0 ? overlap : full;
        }

        /// <summary>
        /// Computes the window's client-area rectangle relative to <paramref name="windowRect"/>'s origin (0, 0),
        /// clamped to the captured bitmap (ticket CYRFLP-0236). Returns <see cref="Rectangle.Empty"/> when the client
        /// area is empty or does not overlap <paramref name="windowRect"/>.
        /// </summary>
        internal static Rectangle ClientCropInWindow(Rectangle windowRect, Rectangle clientScreenRect)
        {
            if (windowRect.Width <= 0 || windowRect.Height <= 0
                || clientScreenRect.Width <= 0 || clientScreenRect.Height <= 0)
                return Rectangle.Empty;
            Rectangle overlap = Rectangle.Intersect(windowRect, clientScreenRect);
            if (overlap.Width <= 0 || overlap.Height <= 0) return Rectangle.Empty;
            overlap.Offset(-windowRect.X, -windowRect.Y);
            overlap.Intersect(new Rectangle(0, 0, windowRect.Width, windowRect.Height));
            return overlap.Width > 0 && overlap.Height > 0 ? overlap : Rectangle.Empty;
        }

        /// <summary>
        /// Crops a control's screen-coordinate bounding rectangle to the window's visible on-screen rectangle
        /// (ticket CYRFLP-0204). Returns <see cref="Rectangle.Empty"/> when the two do not overlap.
        /// </summary>
        internal static Rectangle ControlCropOnScreen(Rectangle windowOnScreen, Rectangle controlScreenRect)
        {
            if (windowOnScreen.Width <= 0 || windowOnScreen.Height <= 0
                || controlScreenRect.Width <= 0 || controlScreenRect.Height <= 0)
                return Rectangle.Empty;
            Rectangle overlap = Rectangle.Intersect(windowOnScreen, controlScreenRect);
            return overlap.Width > 0 && overlap.Height > 0 ? overlap : Rectangle.Empty;
        }

        internal const int MaxCoveredSide = 16384;

        /// <summary>
        /// Physical pixels per pixel the window draws (tickets CYRFLP-0231, CYRFLP-0239): 1 unless Windows
        /// DPI-virtualizes the window (<paramref name="monitorDpi"/> differs from <paramref name="windowDpi"/>).
        /// </summary>
        internal static double RenderFactor(uint monitorDpi, uint windowDpi)
        {
            if (monitorDpi == 0 || windowDpi == 0 || monitorDpi == windowDpi) return 1.0;
            return monitorDpi / (double)windowDpi;
        }

        internal static bool IsVirtualized(double renderFactor)
            => !double.IsNaN(renderFactor) && !double.IsInfinity(renderFactor)
                && renderFactor > 0.0 && Math.Abs(renderFactor - 1.0) > 0.01;

        /// <summary>
        /// Computes the logical surface size to hand to <c>PrintWindow</c> for a window whose physical bounds are
        /// <paramref name="physicalWidth"/> x <paramref name="physicalHeight"/> (ticket CYRFLP-0239). Prefers the
        /// window's own logical dimensions when they agree with the ratio estimate within 2 px so rounding drift on
        /// scaled displays does not clip or leave a magenta border.
        /// </summary>
        internal static Size RawRenderSize(int physicalWidth, int physicalHeight, double renderFactor,
            int logicalWidth = 0, int logicalHeight = 0)
        {
            if (physicalWidth <= 0 || physicalHeight <= 0
                || physicalWidth > MaxCoveredSide || physicalHeight > MaxCoveredSide)
                return Size.Empty;

            if (!IsVirtualized(renderFactor))
                return new Size(physicalWidth, physicalHeight);

            double scaledW = physicalWidth / renderFactor;
            double scaledH = physicalHeight / renderFactor;
            if (scaledW > MaxCoveredSide || scaledH > MaxCoveredSide)
                return Size.Empty;

            int estW = Math.Max(1, (int)Math.Round(scaledW));
            int estH = Math.Max(1, (int)Math.Round(scaledH));
            int rawW = logicalWidth > 0 && Math.Abs(logicalWidth - estW) <= 2 ? logicalWidth : estW;
            int rawH = logicalHeight > 0 && Math.Abs(logicalHeight - estH) <= 2 ? logicalHeight : estH;
            if (rawW <= 0 || rawH <= 0 || rawW > MaxCoveredSide || rawH > MaxCoveredSide)
                return Size.Empty;

            return new Size(rawW, rawH);
        }

        /// <summary>
        /// Computes a control's crop rectangle inside a <c>PrintWindow</c> bitmap captured for <paramref name="windowRect"/>,
        /// clamped to the DWM extended frame bounds (ticket CYRFLP-0204).
        /// </summary>
        internal static Rectangle ControlCropInWindow(Rectangle windowRect, Rectangle extendedFrameBounds,
            Rectangle controlScreenRect)
        {
            if (controlScreenRect.Width <= 0 || controlScreenRect.Height <= 0) return Rectangle.Empty;
            Rectangle frame = FrameCropInWindow(windowRect, extendedFrameBounds);
            if (frame.Width <= 0 || frame.Height <= 0) return Rectangle.Empty;
            Rectangle local = controlScreenRect;
            local.Offset(-windowRect.X, -windowRect.Y);
            Rectangle overlap = Rectangle.Intersect(frame, local);
            return overlap.Width > 0 && overlap.Height > 0 ? overlap : Rectangle.Empty;
        }
    }

    /// <summary>
    /// <c>window list</c>, <c>window wait</c>, and <c>window read</c> (tickets CYRFLP-0203, CYRFLP-0204, APP-COMMANDS):
    /// inspect open top-level windows, wait until a window appears and responds, and read UI Automation controls.
    /// </summary>
    internal static class AppCommandsWindowInspect
    {
        public const int MaxResponseBytes = 48 * 1024;
        public const int MaxTitleChars = 256;
        public const int MaxNameChars = 256;
        public const int MaxValueChars = 256;
        public const int MaxAutomationIdChars = 128;
        public const int MinWaitTimeoutMs = 100;
        public const int MaxWaitTimeoutMs = 120000;
        public const int DefaultWaitTimeoutMs = 10000;
        public const int MinStillMs = 100;
        public const int MaxStillMs = 10000;
        private static readonly AsyncLocal<int?> PollIntervalOverride = new AsyncLocal<int?>();

        /// <summary>An async-local override so parallel unit tests can poll without 100 ms waits.</summary>
        internal static int PollIntervalMs
        {
            get => PollIntervalOverride.Value ?? 100;
            set => PollIntervalOverride.Value = value;
        }

        private const int EnvelopeOverheadBytes = 512;

        public static AppCommandResponse WindowList(AppCommandInvocation invocation,
            IWindowInspectCommandHost host, Func<string, string> T)
        {
            try
            {
                if (!TryParseFilters(invocation, requireAtLeastOne: false, T,
                        out uint? pidFilter, out string? titleFilter, out string? programFilter, out AppCommandResponse? refusal))
                    return refusal!;
                if (!TryParseKindOption(invocation, T, out string? kindFilter, out refusal))
                    return refusal!;

                bool includeAll = invocation.Flag("all");
                if (includeAll || kindFilter != null)
                    return WindowListDetailed(host, pidFilter, titleFilter, programFilter, kindFilter, includeAll, T);

                IReadOnlyList<DesktopWindowInfo> all = host.VisibleWindows();
                var matched = new List<DesktopWindowInfo>();
                foreach (DesktopWindowInfo w in all)
                {
                    if (Matches(w, pidFilter, titleFilter, programFilter)) matched.Add(w);
                }

                var returned = new List<object>();
                var json = new System.Web.Script.Serialization.JavaScriptSerializer();
                int used = EnvelopeOverheadBytes;
                bool truncated = false;

                foreach (DesktopWindowInfo w in matched)
                {
                    Dictionary<string, object> entry = w.ToMap(ClipTitle(w.Title));
                    int entryBytes = Encoding.UTF8.GetByteCount(json.Serialize(entry)) + 1;
                    if (returned.Count > 0 && used + entryBytes > MaxResponseBytes)
                    {
                        truncated = true;
                        break;
                    }
                    returned.Add(entry);
                    used += entryBytes;
                }

                var data = new Dictionary<string, object>
                {
                    ["count"] = returned.Count,
                    ["total"] = matched.Count,
                    ["truncated"] = truncated,
                    ["windows"] = returned.ToArray(),
                };
                string message = truncated
                    ? Localization.Format(T, "Listed {0} of {1} visible windows (the answer limit was reached).", returned.Count, matched.Count)
                    : Localization.Format(T, "Listed {0} visible windows.", returned.Count);
                return AppCommandResponse.Done(AppCommandsInspection.ListMessage(message, data,
                    ("windows", new[] { "title", "program", "pid", "minimized" })), data);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                AppCommandsLog.Log("window list", "internal", 0,
                    AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed, ex.GetType().Name));
                return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                    T("The command failed. The log bundle on the About page has the details."));
            }
        }

        private static AppCommandResponse WindowListDetailed(IWindowInspectCommandHost host,
            uint? pidFilter, string? titleFilter, string? programFilter, string? kindFilter,
            bool includeAll, Func<string, string> T)
        {
            IReadOnlyList<DesktopWindowDetail> all = AllDetailsOf(host, pidFilter, programFilter);
            var matched = new List<DesktopWindowDetail>();
            foreach (DesktopWindowDetail d in all)
            {
                if (!Matches(d.Window, pidFilter, titleFilter, programFilter)) continue;
                if (kindFilter != null && !string.Equals(d.Kind, kindFilter, StringComparison.OrdinalIgnoreCase)) continue;
                matched.Add(d);
            }

            var returned = new List<object>();
            var json = new System.Web.Script.Serialization.JavaScriptSerializer();
            int used = EnvelopeOverheadBytes;
            bool truncated = false;

            foreach (DesktopWindowDetail d in matched)
            {
                string? ownerTitle = d.OwnerTitle != null ? ClipTitle(d.OwnerTitle) : null;
                Dictionary<string, object> entry = d.ToDetailedMap(ClipTitle(d.Window.Title), ownerTitle);
                int entryBytes = Encoding.UTF8.GetByteCount(json.Serialize(entry)) + 1;
                if (returned.Count > 0 && used + entryBytes > MaxResponseBytes)
                {
                    truncated = true;
                    break;
                }
                returned.Add(entry);
                used += entryBytes;
            }

            var data = new Dictionary<string, object>
            {
                ["count"] = returned.Count,
                ["total"] = matched.Count,
                ["truncated"] = truncated,
                ["windows"] = returned.ToArray(),
            };

            if (includeAll && host is ITrayInspectHost trayHost)
            {
                var trayReturned = new List<object>();
                foreach (TrayIconInfo icon in trayHost.TrayIcons())
                {
                    if (!AppCommandsTray.MatchesTrayIcon(icon, pidFilter, programFilter, tooltipFilter: null, hiddenFilter: null))
                        continue;
                    Dictionary<string, object> entry = icon.ToMap(ClipText(icon.Tooltip, AppCommandsTray.MaxTooltipChars));
                    int entryBytes = Encoding.UTF8.GetByteCount(json.Serialize(entry)) + 1;
                    if (used + entryBytes > MaxResponseBytes)
                    {
                        truncated = true;
                        break;
                    }
                    trayReturned.Add(entry);
                    used += entryBytes;
                }
                data["truncated"] = truncated;
                data["trayIconCount"] = trayReturned.Count;
                data["trayIcons"] = trayReturned.ToArray();
            }

            string message = truncated
                ? Localization.Format(T, "Listed {0} of {1} visible windows (the answer limit was reached).", returned.Count, matched.Count)
                : Localization.Format(T, "Listed {0} visible windows.", returned.Count);
            return AppCommandResponse.Done(AppCommandsInspection.ListMessage(message, data,
                ("windows", new[] { "title", "kind", "program", "pid", "minimized" }),
                ("trayIcons", new[] { "tooltip", "program", "pid", "hidden" })), data);
        }

        public static async Task<AppCommandResponse> WindowWait(AppCommandInvocation invocation,
            IWindowInspectCommandHost host, Func<string, string> T, CancellationToken token)
        {
            try
            {
                if (!TryParseFilters(invocation, requireAtLeastOne: true, T,
                        out uint? pidFilter, out string? titleFilter, out string? programFilter, out AppCommandResponse? refusal))
                    return refusal!;

                int timeoutMs = DefaultWaitTimeoutMs;
                string? rawTimeout = invocation.Option("timeout-ms");
                if (rawTimeout != null
                    && !(int.TryParse(rawTimeout.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out timeoutMs)
                         && timeoutMs >= MinWaitTimeoutMs && timeoutMs <= MaxWaitTimeoutMs))
                {
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        Localization.Format(T, "The timeout must be a whole number of milliseconds from {0} to {1}.",
                            MinWaitTimeoutMs, MaxWaitTimeoutMs));
                }

                int stillMs = 0;
                string? rawStill = invocation.Option("still-ms");
                if (rawStill != null
                    && !(int.TryParse(rawStill.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out stillMs)
                         && stillMs >= MinStillMs && stillMs <= MaxStillMs))
                {
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        Localization.Format(T, "The option {0} takes a whole number from {1} to {2}.", "--still-ms", MinStillMs, MaxStillMs));
                }
                var frames = host as IWindowFrameSource;
                if (stillMs > 0 && frames == null)
                    return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                        T("The window could not be captured."));

                bool dialogOnly = invocation.Flag("dialog");
                var allSource = host as IWindowAllSource;

                long start = host.ElapsedMs();
                bool appeared = false;
                while (true)
                {
                    if (token.IsCancellationRequested)
                        return AppCommandResponse.Failed(AppCommandReasons.Timeout, AppCommandExit.NotProven,
                            T("CyrFlip did not answer in time. It may still be working."));

                    if (dialogOnly)
                    {
                        IReadOnlyList<DesktopWindowDetail> all = AllDetailsOf(host, pidFilter, programFilter);
                        foreach (DesktopWindowDetail d in all)
                        {
                            DesktopWindowInfo w = d.Window;
                            if (!string.Equals(d.Kind, WindowKindClassifier.Dialog, StringComparison.OrdinalIgnoreCase)) continue;
                            if (!Matches(w, pidFilter, titleFilter, programFilter)) continue;
                            if (w.Minimized || w.Width <= 0 || w.Height <= 0) continue;
                            if (!host.IsWindowReady(w.Handle)) continue;

                            long? stillFor = null;
                            if (stillMs > 0)
                            {
                                appeared = true;
                                stillFor = await WaitStill(w.Handle, host, frames!, stillMs, start + timeoutMs, token).ConfigureAwait(false);
                                if (stillFor == null) break;
                            }

                            long elapsed = Math.Max(0, host.ElapsedMs() - start);
                            string[] buttons = Array.Empty<string>();
                            string dialogText = allSource != null
                                ? allSource.ReadDialogText(w.Handle, token, out buttons)
                                : "";
                            string? ownerTitle = d.OwnerTitle != null ? ClipTitle(d.OwnerTitle) : null;
                            Dictionary<string, object> data = d.ToDetailedMap(ClipTitle(w.Title), ownerTitle);
                            data["elapsedMs"] = (int)Math.Min(int.MaxValue, elapsed);
                            if (stillFor != null) data["stillMs"] = (int)Math.Min(int.MaxValue, stillFor.Value);
                            data["text"] = dialogText;
                            data["buttons"] = buttons;
                            return AppCommandResponse.Done(T("The dialog is ready."), data);
                        }
                    }
                    else
                    {
                        IReadOnlyList<DesktopWindowInfo> all = host.VisibleWindows();
                        foreach (DesktopWindowInfo w in all)
                        {
                            if (!Matches(w, pidFilter, titleFilter, programFilter)) continue;
                            if (w.Minimized || w.Width <= 0 || w.Height <= 0) continue;
                            if (!host.IsWindowReady(w.Handle)) continue;

                            long? stillFor = null;
                            if (stillMs > 0)
                            {
                                appeared = true;
                                stillFor = await WaitStill(w.Handle, host, frames!, stillMs, start + timeoutMs, token).ConfigureAwait(false);
                                // Gone, or never still until the deadline: the loop below says which.
                                if (stillFor == null) break;
                            }

                            long elapsed = Math.Max(0, host.ElapsedMs() - start);
                            Dictionary<string, object> data = w.ToMap(ClipTitle(w.Title));
                            data["elapsedMs"] = (int)Math.Min(int.MaxValue, elapsed);
                            if (stillFor != null) data["stillMs"] = (int)Math.Min(int.MaxValue, stillFor.Value);
                            return AppCommandResponse.Done(T("The window is ready."), data);
                        }
                    }

                    long spent = Math.Max(0, host.ElapsedMs() - start);
                    long remaining = timeoutMs - spent;
                    if (remaining <= 0)
                    {
                        if (appeared)
                            return AppCommandResponse.Failed(AppCommandReasons.NotReached, AppCommandExit.NotReady,
                                Localization.Format(T, "The window kept changing and did not stay still for {0} ms.", stillMs));
                        return AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                            dialogOnly ? T("No dialog for the named program appeared in time.") : T("The named window did not appear in time."));
                    }

                    int step = (int)Math.Min(Math.Max(1, PollIntervalMs), remaining);
                    try
                    {
                        await host.DelayAsync(step, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return AppCommandResponse.Failed(AppCommandReasons.Timeout, AppCommandExit.NotProven,
                            T("CyrFlip did not answer in time. It may still be working."));
                    }
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                    T("The command failed. The log bundle on the About page has the details."));
            }
        }

        /// <summary>
        /// Looks at the window again and again until its picture has not changed for <paramref name="stillMs"/> (a text
        /// cursor blinking is no change), and answers how long it has been still. Null when the window went away or the
        /// <paramref name="deadline"/> passed first. A frame that could not be taken proves nothing and starts the count anew.
        /// </summary>
        private static async Task<long?> WaitStill(IntPtr window, IWindowInspectCommandHost host, IWindowFrameSource frames,
            int stillMs, long deadline, CancellationToken token)
        {
            PixelImage? previous = frames.Frame(window);
            long since = host.ElapsedMs();
            while (!token.IsCancellationRequested)
            {
                long now = host.ElapsedMs();
                if (previous != null && now - since >= stillMs) return now - since;
                if (now >= deadline) return null;

                try { await host.DelayAsync((int)Math.Max(1, Math.Min(PollIntervalMs, deadline - now)), token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return null; }

                if (!host.VisibleWindows().Any(w => w.Handle == window && !w.Minimized)) return null;
                PixelImage? next = frames.Frame(window);
                if (next == null || previous == null || PictureOps.Changed(previous, next)) since = host.ElapsedMs();
                previous = next;
            }
            return null;
        }

        public static AppCommandResponse WindowRead(AppCommandInvocation invocation,
            IWindowInspectCommandHost host, Func<string, string> T, CancellationToken token)
        {
            try
            {
                if (!TrySelectForReading(invocation, host, T, token, out DesktopWindowInfo target, out AppCommandResponse? refusal))
                    return refusal!;

                WindowReadResult read = host.ReadWindow(target.Handle, token);
                AppCommandResponse? unread = ReadRefusal(read.Status, T);
                if (unread != null) return unread;

                string title = ClipTitle(target.Title);
                var json = new System.Web.Script.Serialization.JavaScriptSerializer();
                var returned = new List<object>();
                int used = EnvelopeOverheadBytes + Encoding.UTF8.GetByteCount(title) + Encoding.UTF8.GetByteCount(target.Program);
                bool boundHit = false;

                foreach (WindowControlInfo c in read.Controls)
                {
                    string name = ClipText(c.Name, MaxNameChars);
                    string? value = c.Value != null ? ClipText(c.Value, MaxValueChars) : null;
                    string? automationId = c.AutomationId != null ? ClipText(c.AutomationId, MaxAutomationIdChars) : null;
                    Dictionary<string, object> entry = c.ToMap(name, value, automationId);
                    int entryBytes = Encoding.UTF8.GetByteCount(json.Serialize(entry)) + 1;
                    if (returned.Count > 0 && used + entryBytes > MaxResponseBytes)
                    {
                        boundHit = true;
                        break;
                    }
                    returned.Add(entry);
                    used += entryBytes;
                }

                bool truncated = boundHit || read.TraversalTruncated;
                var data = new Dictionary<string, object>
                {
                    ["title"] = title,
                    ["program"] = target.Program,
                    ["pid"] = unchecked((int)target.Pid),
                    ["count"] = returned.Count,
                    ["total"] = read.Controls.Count,
                    ["truncated"] = truncated,
                    ["controls"] = returned.ToArray(),
                };
                string message = truncated
                    ? Localization.Format(T, "Read {0} of {1} controls from the window (the answer limit was reached).",
                        returned.Count, read.Controls.Count)
                    : Localization.Format(T, "Read {0} controls from the window.", returned.Count);
                return AppCommandResponse.Done(message, data);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                AppCommandsLog.Log("window read", "internal", 0,
                    AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed, ex.GetType().Name));
                return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                    T("The command failed. The log bundle on the About page has the details."));
            }
        }

        /// <summary>
        /// The one window <c>window read</c> and <c>window audit-layout</c> (ticket CYRFLP-0231) read: named by handle,
        /// kind or the window options, exactly one, on screen and not above the caller's own rights.
        /// </summary>
        internal static bool TrySelectForReading(AppCommandInvocation invocation, IWindowInspectCommandHost host,
            Func<string, string> T, CancellationToken token, out DesktopWindowInfo target, out AppCommandResponse? refusal)
        {
            target = null!;
            if (!TryParseHandleOption(invocation, T, out IntPtr? handleFilter, out refusal)) return false;
            if (!TryParseKindOption(invocation, T, out string? kindFilter, out refusal)) return false;
            if (!TryParseFilters(invocation, requireAtLeastOne: !handleFilter.HasValue, T,
                    out uint? pidFilter, out string? titleFilter, out string? programFilter, out refusal))
                return false;

            if (token.IsCancellationRequested)
            {
                refusal = AppCommandResponse.Failed(AppCommandReasons.Timeout, AppCommandExit.NotProven,
                    T("CyrFlip did not answer in time. It may still be working."));
                return false;
            }

            var matched = new List<DesktopWindowInfo>();
            if (handleFilter.HasValue || kindFilter != null)
            {
                foreach (DesktopWindowDetail d in AllDetailsOf(host, pidFilter, programFilter))
                {
                    if (handleFilter.HasValue && d.Window.Handle != handleFilter.Value) continue;
                    if (kindFilter != null && !string.Equals(d.Kind, kindFilter, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!Matches(d.Window, pidFilter, titleFilter, programFilter)) continue;
                    matched.Add(d.Window);
                }
            }
            else
            {
                IReadOnlyList<DesktopWindowInfo> all = host.VisibleWindows();
                foreach (DesktopWindowInfo w in all)
                {
                    if (Matches(w, pidFilter, titleFilter, programFilter)) matched.Add(w);
                }
            }

            if (matched.Count == 0)
                refusal = AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                    T("No open window matches. Check the pid, program name, or give a longer part of the window's title."));
            else if (matched.Count > 1)
                refusal = AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    T("More than one open window matches. Combine --window-pid, --program, or a longer part of --window-title so only one window is meant."));
            else if (matched[0].Minimized)
                refusal = ReadRefusal(WindowReadStatus.WindowHidden, T);
            else if (host.IsWindowElevated(matched[0].Handle))
                refusal = ReadRefusal(WindowReadStatus.WindowElevated, T);
            else
            {
                target = matched[0];
                return true;
            }
            return false;
        }

        /// <summary>What a window that could not be read answers; null when it was read.</summary>
        internal static AppCommandResponse? ReadRefusal(WindowReadStatus status, Func<string, string> T)
        {
            switch (status)
            {
                case WindowReadStatus.WindowHidden:
                    return AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                        T("The named window is minimized, so CyrFlip cannot read its controls. Restore it, then run the command again."));
                case WindowReadStatus.WindowElevated:
                    return AppCommandResponse.Refused(AppCommandReasons.Elevation, AppCommandExit.Permission,
                        T("The named window runs as administrator, so CyrFlip cannot read its controls. Run CyrFlip as administrator, then try again."));
                case WindowReadStatus.TimedOut:
                    return AppCommandResponse.Failed(AppCommandReasons.Timeout, AppCommandExit.NotProven,
                        T("CyrFlip did not answer in time. It may still be working."));
                case WindowReadStatus.ReadFailed:
                    return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                        T("The named window's controls could not be read."));
                default:
                    return null;
            }
        }

        /// <summary>The window options every verb that names a window shares (also <c>control *</c>, ticket CYRFLP-0225).</summary>
        internal static bool TryParseFilters(AppCommandInvocation invocation, bool requireAtLeastOne,
            Func<string, string> T, out uint? pidFilter, out string? titleFilter, out string? programFilter,
            out AppCommandResponse? refusal)
        {
            pidFilter = null;
            titleFilter = null;
            programFilter = null;
            refusal = null;

            string? pidText = invocation.Option("window-pid");
            string? titleText = invocation.Option("window-title");
            string? programText = invocation.Option("program");

            if (requireAtLeastOne && pidText == null && titleText == null && programText == null)
            {
                refusal = AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    T("Name the window with --window-pid, --window-title, --program, or a combination."));
                return false;
            }

            if (pidText != null)
            {
                if (!uint.TryParse(pidText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out uint pid) || pid == 0)
                {
                    refusal = AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("The value of --window-pid is not a whole number. Give the number the program reports as its process id."));
                    return false;
                }
                pidFilter = pid;
            }

            if (titleText != null)
            {
                string trimmed = titleText.Trim();
                if (trimmed.Length == 0)
                {
                    refusal = AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("Give at least one word of the window's title with --window-title."));
                    return false;
                }
                titleFilter = trimmed;
            }

            if (programText != null)
            {
                string trimmed = programText.Trim();
                if (trimmed.Length == 0)
                {
                    refusal = AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("Give at least one word of the program name with --program."));
                    return false;
                }
                programFilter = trimmed;
            }

            return true;
        }

        internal static bool TryParseHandleOption(AppCommandInvocation invocation, Func<string, string> T,
            out IntPtr? handleFilter, out AppCommandResponse? refusal)
        {
            handleFilter = null;
            refusal = null;
            string? raw = invocation.Option("window-handle");
            if (raw == null) return true;
            if (!DesktopWindowDetail.TryParseHandle(raw, out IntPtr handle))
            {
                refusal = AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    T("The value of --window-handle is not a window handle. Use a handle reported by \"window list --all\" or \"tray open\"."));
                return false;
            }
            handleFilter = handle;
            return true;
        }

        internal static bool TryParseKindOption(AppCommandInvocation invocation, Func<string, string> T,
            out string? kindFilter, out AppCommandResponse? refusal)
        {
            kindFilter = null;
            refusal = null;
            string? raw = invocation.Option("kind");
            if (raw == null) return true;
            string? normalized = WindowKindClassifier.NormalizeKind(raw);
            if (normalized == null)
            {
                refusal = AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    T("The option --kind must be main, dialog, menu, tooltip, or popup."));
                return false;
            }
            kindFilter = normalized;
            return true;
        }

        internal static IReadOnlyList<DesktopWindowDetail> AllDetailsOf(object host, uint? pidFilter, string? programFilter)
        {
            if (host is IWindowAllSource allSource)
                return allSource.AllVisibleWindows(pidFilter, programFilter);
            IReadOnlyList<DesktopWindowInfo> basic = host is IWindowInspectCommandHost inspect
                ? inspect.VisibleWindows()
                : (host is IControlCommandHost control ? control.VisibleWindows() : Array.Empty<DesktopWindowInfo>());
            var wrapped = new List<DesktopWindowDetail>(basic.Count);
            foreach (DesktopWindowInfo w in basic)
                wrapped.Add(new DesktopWindowDetail(w, "", WindowKindClassifier.Main, topmost: false, enabled: true,
                    IntPtr.Zero, ownerTitle: null, blocksOwner: false));
            return wrapped;
        }

        internal static bool Matches(DesktopWindowInfo w, uint? pidFilter, string? titleFilter, string? programFilter)
        {
            if (pidFilter.HasValue && w.Pid != pidFilter.Value) return false;
            if (titleFilter != null && w.Title.IndexOf(titleFilter, StringComparison.OrdinalIgnoreCase) < 0) return false;
            if (programFilter != null && w.Program.IndexOf(programFilter, StringComparison.OrdinalIgnoreCase) < 0) return false;
            return true;
        }

        internal static string ClipTitle(string title) => ClipText(title, MaxTitleChars);

        internal static string ClipText(string text, int maxChars)
        {
            if (text.Length <= maxChars) return text;
            int cut = maxChars;
            if (cut > 0 && char.IsHighSurrogate(text[cut - 1])) cut--;
            return text.Substring(0, Math.Max(0, cut));
        }
    }
}
