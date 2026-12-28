using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;

namespace CyrFlip
{
    /// <summary>
    /// Pure classification of top-level visible windows into <c>main</c>, <c>dialog</c>, <c>menu</c>,
    /// <c>tooltip</c>, and <c>popup</c> for <c>window list --all</c>, <c>window wait --dialog</c>, and
    /// <c>window read --kind</c> (ticket CYRFLP-0230).
    /// </summary>
    internal static class WindowKindClassifier
    {
        public const string Main = "main";
        public const string Dialog = "dialog";
        public const string Menu = "menu";
        public const string Tooltip = "tooltip";
        public const string Popup = "popup";

        internal static readonly string[] AllKinds = { Main, Dialog, Menu, Tooltip, Popup };

        internal static string? NormalizeKind(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string trimmed = raw!.Trim().ToLowerInvariant();
            foreach (string kind in AllKinds)
                if (kind == trimmed) return kind;
            return null;
        }

        /// <summary>
        /// True when a Win32 class name alone cannot distinguish a popup menu or tooltip from a generic popup
        /// (for example WinForms <c>ContextMenuStrip</c> or WPF <c>Popup</c>) so an MSAA role check is worthwhile.
        /// </summary>
        internal static bool NeedsRoleProbe(string className, string title, int style, int exStyle)
        {
            if (!string.IsNullOrEmpty(title)) return false;
            if (IsKnownClass(className)) return false;
            bool isPopup = (style & WindowInterop.WS_POPUP) != 0;
            bool isTool = (exStyle & WindowInterop.WS_EX_TOOLWINDOW) != 0;
            return isPopup || isTool;
        }

        internal static string Classify(string className, string title, int style, int exStyle,
            bool sameProcessOwner, bool blocksOwner, bool otherSamePidDisabled, int? accRole)
        {
            string cls = className ?? "";

            if (IsTooltipClass(cls)) return Tooltip;
            if (IsMenuClass(cls)) return Menu;

            if (accRole.HasValue)
            {
                if (accRole.Value == DesktopTrayProbe.RoleMenuPopup) return Menu;
                if (accRole.Value == DesktopTrayProbe.RoleTooltip) return Tooltip;
                if (accRole.Value == DesktopTrayProbe.RoleDialog || accRole.Value == DesktopTrayProbe.RoleAlert) return Dialog;
            }

            if (string.Equals(cls, "#32770", StringComparison.OrdinalIgnoreCase)) return Dialog;

            bool hasTitle = !string.IsNullOrWhiteSpace(title);
            bool hasCaption = (style & WindowInterop.WS_CAPTION) == WindowInterop.WS_CAPTION;
            bool hasDialogFrame = (exStyle & WindowInterop.WS_EX_DLGMODALFRAME) != 0;
            bool isPopup = (style & WindowInterop.WS_POPUP) != 0;
            bool isTool = (exStyle & WindowInterop.WS_EX_TOOLWINDOW) != 0;
            bool isNoActivate = (exStyle & WindowInterop.WS_EX_NOACTIVATE) != 0;

            if (blocksOwner) return Dialog;
            if (hasDialogFrame && !isTool) return Dialog;
            if (sameProcessOwner && (hasCaption || hasTitle) && !isTool && !isNoActivate) return Dialog;
            if (otherSamePidDisabled && hasTitle && !isTool && !isNoActivate) return Dialog;

            if (isPopup || isTool || isNoActivate || !hasTitle) return Popup;
            return Main;
        }

        private static bool IsTooltipClass(string cls)
            => string.Equals(cls, "tooltips_class32", StringComparison.OrdinalIgnoreCase)
               || cls.IndexOf("tooltip", StringComparison.OrdinalIgnoreCase) >= 0;

        private static bool IsMenuClass(string cls)
            => string.Equals(cls, "#32768", StringComparison.OrdinalIgnoreCase)
               || string.Equals(cls, "ComboLBox", StringComparison.OrdinalIgnoreCase)
               || cls.IndexOf("DropDown", StringComparison.OrdinalIgnoreCase) >= 0
               || cls.IndexOf("PopupMenu", StringComparison.OrdinalIgnoreCase) >= 0;

        private static bool IsKnownClass(string cls)
            => IsTooltipClass(cls) || IsMenuClass(cls) || string.Equals(cls, "#32770", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Full window entry reported by <c>window list --all</c> and used by <c>window wait --dialog</c> /
    /// <c>window read --window-handle</c> (ticket CYRFLP-0230).
    /// </summary>
    internal sealed class DesktopWindowDetail
    {
        public DesktopWindowDetail(DesktopWindowInfo window, string className, string kind,
            bool topmost, bool enabled, IntPtr ownerHandle, string? ownerTitle, bool blocksOwner)
        {
            Window = window;
            ClassName = className ?? "";
            Kind = kind ?? WindowKindClassifier.Main;
            Topmost = topmost;
            Enabled = enabled;
            OwnerHandle = ownerHandle;
            OwnerTitle = string.IsNullOrEmpty(ownerTitle) ? null : ownerTitle;
            BlocksOwner = blocksOwner;
        }

        public DesktopWindowInfo Window { get; }
        public string ClassName { get; }
        public string Kind { get; }
        public bool Topmost { get; }
        public bool Enabled { get; }
        public IntPtr OwnerHandle { get; }
        public string? OwnerTitle { get; }
        public bool BlocksOwner { get; }

        internal static string FormatHandle(IntPtr handle)
            => "0x" + handle.ToInt64().ToString("X", CultureInfo.InvariantCulture);

        internal static bool TryParseHandle(string? raw, out IntPtr handle)
        {
            handle = IntPtr.Zero;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string s = raw!.Trim();
            long value;
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                if (!long.TryParse(s.Substring(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value) || value <= 0)
                    return false;
            }
            else if (!long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) || value <= 0)
            {
                return false;
            }
            handle = new IntPtr(value);
            return true;
        }

        internal Dictionary<string, object> ToDetailedMap(string title, string? ownerTitle)
        {
            Dictionary<string, object> map = Window.ToMap(title);
            map["handle"] = FormatHandle(Window.Handle);
            if (ClassName.Length > 0) map["className"] = ClassName;
            map["kind"] = Kind;
            map["topmost"] = Topmost;
            map["enabled"] = Enabled;
            if (OwnerHandle != IntPtr.Zero) map["ownerHandle"] = FormatHandle(OwnerHandle);
            if (!string.IsNullOrEmpty(ownerTitle)) map["ownerTitle"] = ownerTitle!;
            map["blocksOwner"] = BlocksOwner;
            return map;
        }
    }

    /// <summary>One notification-area icon as <c>tray list</c> and <c>tray open</c> see it (ticket CYRFLP-0230).</summary>
    internal sealed class TrayIconInfo
    {
        public TrayIconInfo(string tooltip, string program, uint pid, bool hidden, int x, int y, int width, int height)
        {
            Tooltip = tooltip ?? "";
            Program = program ?? "";
            Pid = pid;
            Hidden = hidden;
            X = x;
            Y = y;
            Width = width;
            Height = height;
        }

        public string Tooltip { get; }
        public string Program { get; }
        public uint Pid { get; }
        public bool Hidden { get; }
        public int X { get; }
        public int Y { get; }
        public int Width { get; }
        public int Height { get; }

        public bool HasBounds => Width > 0 && Height > 0;

        internal Dictionary<string, object> ToMap(string tooltip) => new Dictionary<string, object>
        {
            ["tooltip"] = tooltip,
            ["program"] = Program,
            ["pid"] = unchecked((int)Pid),
            ["hidden"] = Hidden,
            ["x"] = X,
            ["y"] = Y,
            ["width"] = Width,
            ["height"] = Height,
        };
    }

    /// <summary>Screen bounds of the hidden-icons overflow chevron button on the taskbar.</summary>
    internal sealed class TrayChevronInfo
    {
        public TrayChevronInfo(IntPtr hostWindow, int x, int y, int width, int height)
        {
            HostWindow = hostWindow;
            X = x;
            Y = y;
            Width = width;
            Height = height;
        }

        public IntPtr HostWindow { get; }
        public int X { get; }
        public int Y { get; }
        public int Width { get; }
        public int Height { get; }
        public bool HasBounds => Width > 0 && Height > 0;
    }

    /// <summary>
    /// Optional extended window source implemented beside <see cref="IWindowInspectCommandHost"/> and
    /// <see cref="IControlCommandHost"/> so existing fakes stay unchanged (ticket CYRFLP-0230).
    /// </summary>
    internal interface IWindowAllSource
    {
        IReadOnlyList<DesktopWindowDetail> AllVisibleWindows(uint? pidFilter = null, string? programFilter = null);
        string ReadDialogText(IntPtr window, CancellationToken token, out string[] buttons);
    }

    /// <summary>Read-only tray icon seam for <c>tray list</c> and <c>window list --all</c> (ticket CYRFLP-0230).</summary>
    internal interface ITrayInspectHost
    {
        IReadOnlyList<TrayIconInfo> TrayIcons();
    }

    /// <summary>
    /// Running-copy desktop and real-input seam for <c>tray open</c> (ticket CYRFLP-0230, under CYRFLP-0227 rules).
    /// Unit tests supply a scripted fake.
    /// </summary>
    internal interface ITrayOpenHost
    {
        IReadOnlyList<TrayIconInfo> TrayIcons();
        bool IsSecureDesktopActive();
        bool IsWindowElevated(IntPtr window);
        IntPtr TaskbarWindow();
        IntPtr OverflowWindow();
        TrayChevronInfo? FindOverflowChevron();
        FrontResult BringToFront(IntPtr window);
        IntPtr ForegroundWindow();
        bool IsTaskbarOrOverflowWindow(IntPtr window);
        IInputSession BeginSession(IntPtr anchorWindow);
        bool SendMouseMove(int screenX, int screenY);
        bool SendMouseButton(InputMouseButton button, bool up);
        void WaitStep(InputGuard guard, int delayMs, CancellationToken token);
        IReadOnlyList<DesktopWindowDetail> AllVisibleWindows(uint? pidFilter = null, string? programFilter = null);
        long ElapsedMs();
    }

    /// <summary>
    /// Pure handlers for <c>tray list</c> (looking verb, <c>forward: never</c>) and <c>tray open</c>
    /// (real taskbar input behind the rule-13 switch under CYRFLP-0227 safety rules) (ticket CYRFLP-0230).
    /// </summary>
    internal static class AppCommandsTray
    {
        public const int MaxResponseBytes = 48 * 1024;
        public const int MaxTooltipChars = 256;
        private const int EnvelopeOverheadBytes = 512;
        private const int MaxCandidates = 5;
        private const int MaxCandidateTooltipChars = 60;

        internal static int OverflowOpenTimeoutMs = 1500;
        internal static int OverflowPollMs = 40;
        internal static int MenuSettleMs = 400;
        internal static int MenuPollMs = 40;
        internal static int ClickSettleMs = 30;
        internal static int DoubleClickGapMs = 60;

        // ------------------------------------------------------------------ tray list

        public static AppCommandResponse TrayList(AppCommandInvocation invocation,
            ITrayInspectHost host, Func<string, string> T)
        {
            try
            {
                if (!TryParseTrayFilters(invocation, requireAtLeastOne: false, allowHidden: true, T,
                        out uint? pidFilter, out string? programFilter, out string? tooltipFilter, out bool? hiddenFilter,
                        out AppCommandResponse? refusal))
                    return refusal!;

                IReadOnlyList<TrayIconInfo> all = host.TrayIcons();
                var matched = new List<TrayIconInfo>();
                foreach (TrayIconInfo icon in all)
                {
                    if (MatchesTrayIcon(icon, pidFilter, programFilter, tooltipFilter, hiddenFilter))
                        matched.Add(icon);
                }

                var returned = new List<object>();
                var json = new System.Web.Script.Serialization.JavaScriptSerializer();
                int used = EnvelopeOverheadBytes;
                bool truncated = false;

                foreach (TrayIconInfo icon in matched)
                {
                    Dictionary<string, object> entry = icon.ToMap(AppCommandsWindowInspect.ClipText(icon.Tooltip, MaxTooltipChars));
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
                    ["icons"] = returned.ToArray(),
                };
                string message = truncated
                    ? Localization.Format(T, "Listed {0} of {1} tray icons (the answer limit was reached).", returned.Count, matched.Count)
                    : Localization.Format(T, "Listed {0} tray icons.", returned.Count);
                return AppCommandResponse.Done(AppCommandsInspection.ListMessage(message, data,
                    ("icons", new[] { "tooltip", "program", "pid", "hidden" })), data);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                AppCommandsLog.Log("tray list", "internal", 0,
                    AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed, ex.GetType().Name));
                return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                    T("The command failed. The log bundle on the About page has the details."));
            }
        }

        // ------------------------------------------------------------------ tray open

        public static AppCommandResponse TrayOpen(AppCommandInvocation invocation,
            ITrayOpenHost host, Func<string, string> T, CancellationToken token)
        {
            try
            {
                if (!TryParseTrayFilters(invocation, requireAtLeastOne: true, allowHidden: false, T,
                        out uint? pidFilter, out string? programFilter, out string? tooltipFilter, out _,
                        out AppCommandResponse? refusal))
                    return refusal!;

                string rawButton = (invocation.Option("button") ?? "right").Trim().ToLowerInvariant();
                if (rawButton != "left" && rawButton != "right")
                {
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("The option --button must be left or right."));
                }
                bool doubleClick = invocation.Flag("double");
                if (doubleClick && rawButton != "left")
                {
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("Double click with --double is only supported for --button left."));
                }

                if (host.IsSecureDesktopActive())
                {
                    return AppCommandResponse.Refused(AppCommandReasons.SecureDesktop, AppCommandExit.Permission,
                        T("A sign-in, lock, or elevation screen is active, so CyrFlip cannot send input."));
                }

                IntPtr taskbar = host.TaskbarWindow();
                if (taskbar == IntPtr.Zero)
                {
                    return AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                        T("The Windows taskbar could not be found."));
                }
                if (host.IsWindowElevated(taskbar))
                {
                    return AppCommandResponse.Refused(AppCommandReasons.Elevation, AppCommandExit.Permission,
                        T("The Windows taskbar runs as administrator, so CyrFlip cannot click its icons. Run CyrFlip as administrator, then try again."));
                }

                List<TrayIconInfo> matched = FindMatchingIcons(host.TrayIcons(), pidFilter, programFilter, tooltipFilter);
                if (matched.Count == 0)
                {
                    return AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                        T("No notification-area icon matches. Run \"tray list\" to see the icons and their tooltips."));
                }
                if (matched.Count > 1)
                {
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        Localization.Format(T,
                            "More than one notification-area icon matches: {0}. Combine --window-pid, --program, or a longer part of --tooltip so only one icon is meant.",
                            FormatCandidates(matched)));
                }

                TrayIconInfo target = matched[0];
                bool overflowOpened = false;
                InputMouseButton button = rawButton == "left" ? InputMouseButton.Left : InputMouseButton.Right;

                var menusBefore = new HashSet<IntPtr>();
                foreach (DesktopWindowDetail w in host.AllVisibleWindows())
                {
                    if (string.Equals(w.Kind, WindowKindClassifier.Menu, StringComparison.OrdinalIgnoreCase))
                        menusBefore.Add(w.Window.Handle);
                }

                using IInputSession session = host.BeginSession(taskbar);
                InputGuard guard = session.Guard;
                InputMouseButton? heldButton = null;
                try
                {
                    // Hidden overflow icon: automatically click the chevron and wait for the overflow flyout to open.
                    if (target.Hidden || !target.HasBounds)
                    {
                        IntPtr overflowWin = host.OverflowWindow();
                        if (overflowWin == IntPtr.Zero || !target.HasBounds)
                        {
                            TrayChevronInfo? chevron = host.FindOverflowChevron();
                            if (chevron == null || !chevron.HasBounds)
                            {
                                return AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                                    T("The hidden icons button on the taskbar could not be found."));
                            }

                            AppCommandResponse? pre = CheckInputReady(host, guard, token, requireTaskbarForeground: false, T);
                            if (pre != null) return pre;

                            if (!host.IsTaskbarOrOverflowWindow(host.ForegroundWindow()))
                            {
                                if (host.BringToFront(chevron.HostWindow) == FrontResult.Refused)
                                {
                                    return AppCommandResponse.Failed(AppCommandReasons.WindowNotForeground, AppCommandExit.NotReady,
                                        T("Windows did not give the taskbar the focus, so CyrFlip stopped before clicking."));
                                }
                            }

                            int cx = chevron.X + chevron.Width / 2;
                            int cy = chevron.Y + chevron.Height / 2;
                            AppCommandResponse? chevronErr = ClickPointGuarded(host, guard, token, cx, cy,
                                InputMouseButton.Left, doubleClick: false, requireTaskbarForeground: true, T, ref heldButton);
                            if (chevronErr != null) return chevronErr;
                            overflowOpened = true;

                            // Poll until the overflow flyout is visible and the icon has real on-screen bounds.
                            long waitStart = host.ElapsedMs();
                            TrayIconInfo? refreshed = null;
                            while (true)
                            {
                                AppCommandResponse? check = CheckInputReady(host, guard, token, requireTaskbarForeground: false, T);
                                if (check != null) return check;

                                List<TrayIconInfo> again = FindMatchingIcons(host.TrayIcons(), pidFilter, programFilter, tooltipFilter);
                                if (again.Count == 1 && again[0].HasBounds)
                                {
                                    refreshed = again[0];
                                    break;
                                }

                                if (host.ElapsedMs() - waitStart >= OverflowOpenTimeoutMs) break;
                                host.WaitStep(guard, OverflowPollMs, token);
                            }

                            if (refreshed == null || !refreshed.HasBounds)
                            {
                                return AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                                    T("The hidden icons area did not show the matching icon in time."));
                            }
                            target = refreshed;
                        }
                    }

                    IntPtr clickHost = target.Hidden ? host.OverflowWindow() : taskbar;
                    if (clickHost == IntPtr.Zero) clickHost = taskbar;

                    AppCommandResponse? readyErr = CheckInputReady(host, guard, token, requireTaskbarForeground: false, T);
                    if (readyErr != null) return readyErr;

                    if (!host.IsTaskbarOrOverflowWindow(host.ForegroundWindow()))
                    {
                        if (host.BringToFront(clickHost) == FrontResult.Refused)
                        {
                            return AppCommandResponse.Failed(AppCommandReasons.WindowNotForeground, AppCommandExit.NotReady,
                                T("Windows did not give the taskbar the focus, so CyrFlip stopped before clicking."));
                        }
                    }

                    int tx = target.X + target.Width / 2;
                    int ty = target.Y + target.Height / 2;
                    AppCommandResponse? clickErr = ClickPointGuarded(host, guard, token, tx, ty,
                        button, doubleClick, requireTaskbarForeground: true, T, ref heldButton);
                    if (clickErr != null) return clickErr;

                    // Wait briefly for a tray menu to appear (especially on right click).
                    DesktopWindowDetail? openedMenu = WaitForOpenedMenu(host, guard, token, target, menusBefore,
                        button == InputMouseButton.Right ? MenuSettleMs : Math.Min(120, MenuSettleMs));

                    var data = new Dictionary<string, object>
                    {
                        ["tooltip"] = AppCommandsWindowInspect.ClipText(target.Tooltip, MaxTooltipChars),
                        ["program"] = target.Program,
                        ["pid"] = unchecked((int)target.Pid),
                        ["hidden"] = target.Hidden,
                        ["overflowOpened"] = overflowOpened,
                        ["button"] = rawButton,
                        ["doubleClick"] = doubleClick,
                        ["x"] = tx,
                        ["y"] = ty,
                    };
                    if (openedMenu != null)
                    {
                        data["menuOpen"] = true;
                        data["menuHandle"] = DesktopWindowDetail.FormatHandle(openedMenu.Window.Handle);
                        data["menuPid"] = unchecked((int)openedMenu.Window.Pid);
                        if (!string.IsNullOrEmpty(openedMenu.Window.Title))
                            data["menuTitle"] = AppCommandsWindowInspect.ClipTitle(openedMenu.Window.Title);
                    }
                    else
                    {
                        data["menuOpen"] = false;
                    }

                    string msg = button == InputMouseButton.Right
                        ? T("Clicked the notification-area icon with the right button.")
                        : (doubleClick
                            ? T("Double-clicked the notification-area icon.")
                            : T("Clicked the notification-area icon."));
                    return AppCommandResponse.Done(msg, data);
                }
                finally
                {
                    if (heldButton.HasValue)
                        host.SendMouseButton(heldButton.Value, up: true);
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                AppCommandsLog.Log("tray open", "internal", 0,
                    AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed, ex.GetType().Name));
                return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                    T("The command failed. The log bundle on the About page has the details."));
            }
        }

        // ------------------------------------------------------------------ Helpers

        internal static bool MatchesTrayIcon(TrayIconInfo icon, uint? pidFilter, string? programFilter,
            string? tooltipFilter, bool? hiddenFilter)
        {
            if (pidFilter.HasValue && icon.Pid != pidFilter.Value) return false;
            if (programFilter != null && icon.Program.IndexOf(programFilter, StringComparison.OrdinalIgnoreCase) < 0)
                return false;
            if (tooltipFilter != null && icon.Tooltip.IndexOf(tooltipFilter, StringComparison.OrdinalIgnoreCase) < 0)
                return false;
            if (hiddenFilter.HasValue && icon.Hidden != hiddenFilter.Value) return false;
            return true;
        }

        private static List<TrayIconInfo> FindMatchingIcons(IReadOnlyList<TrayIconInfo> all,
            uint? pidFilter, string? programFilter, string? tooltipFilter)
        {
            var matched = new List<TrayIconInfo>();
            foreach (TrayIconInfo icon in all)
            {
                if (MatchesTrayIcon(icon, pidFilter, programFilter, tooltipFilter, hiddenFilter: null))
                    matched.Add(icon);
            }
            return matched;
        }

        internal static string FormatCandidates(IReadOnlyList<TrayIconInfo> icons)
        {
            var parts = new List<string>(Math.Min(icons.Count, MaxCandidates) + 1);
            for (int i = 0; i < icons.Count && i < MaxCandidates; i++)
            {
                TrayIconInfo icon = icons[i];
                string tip = AppCommandsWindowInspect.ClipText(
                    icon.Tooltip.Replace('\r', ' ').Replace('\n', ' ').Trim(), MaxCandidateTooltipChars);
                var details = new List<string>(3);
                if (!string.IsNullOrEmpty(icon.Program)) details.Add(icon.Program);
                if (icon.Pid != 0) details.Add("pid " + icon.Pid.ToString(CultureInfo.InvariantCulture));
                details.Add(icon.Hidden ? "hidden" : "visible");
                string label = tip.Length > 0 ? "\"" + tip + "\"" : "(no tooltip)";
                parts.Add(label + " (" + string.Join(", ", details) + ")");
            }
            if (icons.Count > MaxCandidates)
                parts.Add("+" + (icons.Count - MaxCandidates).ToString(CultureInfo.InvariantCulture));
            return string.Join("; ", parts);
        }

        private static bool TryParseTrayFilters(AppCommandInvocation invocation, bool requireAtLeastOne, bool allowHidden,
            Func<string, string> T, out uint? pidFilter, out string? programFilter, out string? tooltipFilter,
            out bool? hiddenFilter, out AppCommandResponse? refusal)
        {
            pidFilter = null;
            programFilter = null;
            tooltipFilter = null;
            hiddenFilter = null;
            refusal = null;

            string? pidText = invocation.Option("window-pid");
            string? programText = invocation.Option("program");
            string? tooltipText = invocation.Option("tooltip");
            string? hiddenText = allowHidden ? invocation.Option("hidden") : null;

            if (requireAtLeastOne && pidText == null && programText == null && tooltipText == null)
            {
                refusal = AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    T("Name the tray icon with --window-pid, --program, --tooltip, or a combination."));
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

            if (tooltipText != null)
            {
                string trimmed = tooltipText.Trim();
                if (trimmed.Length == 0)
                {
                    refusal = AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("Give at least one word of the icon's tooltip with --tooltip."));
                    return false;
                }
                tooltipFilter = trimmed;
            }

            if (hiddenText != null)
            {
                if (!bool.TryParse(hiddenText.Trim(), out bool h))
                {
                    refusal = AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("The option --hidden must be true or false."));
                    return false;
                }
                hiddenFilter = h;
            }

            return true;
        }

        private static AppCommandResponse? ClickPointGuarded(ITrayOpenHost host, InputGuard guard, CancellationToken token,
            int screenX, int screenY, InputMouseButton button, bool doubleClick, bool requireTaskbarForeground,
            Func<string, string> T, ref InputMouseButton? heldButton)
        {
            AppCommandResponse? err = CheckInputReady(host, guard, token, requireTaskbarForeground, T);
            if (err != null) return err;
            if (!host.SendMouseMove(screenX, screenY))
                return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                    T("Windows did not accept the input."));
            host.WaitStep(guard, ClickSettleMs, token);

            int clicks = doubleClick ? 2 : 1;
            for (int c = 0; c < clicks; c++)
            {
                err = CheckInputReady(host, guard, token, requireTaskbarForeground && c == 0, T);
                if (err != null) return err;
                if (!host.SendMouseButton(button, up: false))
                    return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                        T("Windows did not accept the input."));
                heldButton = button;

                host.WaitStep(guard, ClickSettleMs, token);

                err = CheckInputReady(host, guard, token, requireTaskbarForeground: false, T);
                if (err != null) return err;
                if (!host.SendMouseButton(button, up: true))
                    return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                        T("Windows did not accept the input."));
                heldButton = null;

                if (c < clicks - 1)
                    host.WaitStep(guard, DoubleClickGapMs, token);
            }
            return null;
        }

        private static AppCommandResponse? CheckInputReady(ITrayOpenHost host, InputGuard guard, CancellationToken token,
            bool requireTaskbarForeground, Func<string, string> T)
        {
            if (guard.State == InputGuardState.Cancelled)
                return AppCommandResponse.Failed(AppCommandReasons.Cancelled, AppCommandExit.Cancelled,
                    T("Stopped: Esc was pressed."));
            if (guard.State == InputGuardState.InterruptedByPerson)
                return AppCommandResponse.Failed(AppCommandReasons.InterruptedByPerson, AppCommandExit.Cancelled,
                    T("Interrupted by the person."));
            if (token.IsCancellationRequested)
                return AppCommandResponse.Failed(AppCommandReasons.Timeout, AppCommandExit.NotProven,
                    T("CyrFlip did not answer in time. It may still be working."));
            if (host.IsSecureDesktopActive())
                return AppCommandResponse.Refused(AppCommandReasons.SecureDesktop, AppCommandExit.Permission,
                    T("A sign-in, lock, or elevation screen is active, so CyrFlip cannot send input."));
            if (requireTaskbarForeground && !host.IsTaskbarOrOverflowWindow(host.ForegroundWindow()))
                return AppCommandResponse.Failed(AppCommandReasons.WindowNotForeground, AppCommandExit.NotReady,
                    T("Windows did not give the taskbar the focus, so CyrFlip stopped before clicking."));
            return null;
        }

        private static DesktopWindowDetail? WaitForOpenedMenu(ITrayOpenHost host, InputGuard guard, CancellationToken token,
            TrayIconInfo target, HashSet<IntPtr> menusBefore, int maxWaitMs)
        {
            long start = host.ElapsedMs();
            while (guard.State == InputGuardState.Active && !token.IsCancellationRequested)
            {
                IReadOnlyList<DesktopWindowDetail> windows = host.AllVisibleWindows();
                DesktopWindowDetail? fallback = null;
                foreach (DesktopWindowDetail w in windows)
                {
                    if (!string.Equals(w.Kind, WindowKindClassifier.Menu, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (menusBefore.Contains(w.Window.Handle)) continue;
                    if (target.Pid != 0 && w.Window.Pid == target.Pid) return w;
                    if (!string.IsNullOrEmpty(target.Program)
                        && string.Equals(w.Window.Program, target.Program, StringComparison.OrdinalIgnoreCase))
                        return w;
                    if (fallback == null) fallback = w;
                }
                if (fallback != null) return fallback;
                if (host.ElapsedMs() - start >= maxWaitMs) break;
                host.WaitStep(guard, MenuPollMs, token);
            }
            return null;
        }
    }
}
