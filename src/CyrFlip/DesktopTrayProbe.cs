using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using static CyrFlip.WindowInterop;

namespace CyrFlip
{
    /// <summary>
    /// Live Win32, MSAA, and COM UIA3 discovery behind <c>window list --all</c>, <c>window wait --dialog</c>,
    /// <c>tray list</c>, and <c>tray open</c> (ticket CYRFLP-0230). Works on both Windows 10 / classic taskbars
    /// (<c>ToolbarWindow32</c> via <c>TB_GETBUTTON</c> + <c>TRAYDATA</c> with MSAA fallback) and Windows 11 XAML
    /// Island taskbars (COM <c>CUIAutomation</c> over <c>Shell_TrayWnd</c> and <c>TopLevelWindowForOverflowXamlIsland</c>),
    /// with zero extra runtime dependencies.
    /// </summary>
    internal static partial class DesktopTrayProbe
    {
        private const int MaxDialogTextChars = 4000;
        private const int MaxUiaVisited = 400;
        private const int MaxUiaDepth = 10;
        private const uint TbSendTimeoutMs = 250;

        // MSAA object roles (oleacc.h) used to distinguish untitled WinForms/WPF menus, tooltips, and dialogs.
        internal const int RoleAlert = 8;
        internal const int RoleMenuPopup = 11;
        internal const int RoleTooltip = 13;
        internal const int RoleDialog = 18;

        // COM UIA3 constants (UIAutomationClient.h).
        private const int UiaBoundingRectanglePropertyId = 30001;
        private const int UiaControlTypePropertyId = 30003;
        private const int UiaNamePropertyId = 30005;
        private const int UiaAutomationIdPropertyId = 30011;
        private const int UiaClassNamePropertyId = 30012;
        private const int UiaHelpTextPropertyId = 30013;
        private const int UiaIsOffscreenPropertyId = 30022;
        private const int UiaButtonControlTypeId = 50000;
        private const int UiaMenuControlTypeId = 50009;
        private const int UiaMenuItemControlTypeId = 50011;
        private const int UiaToolTipControlTypeId = 50022;

        private static readonly Guid IID_IAccessible = new Guid("618736e0-3c3d-11cf-810c-00aa00389b71");
        private static readonly Guid CLSID_CUIAutomation = new Guid("ff48dba4-60ef-4201-aa87-54103eef594e");

        private static readonly HashSet<string> IgnoredChromeClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "SysShadow",
            "MSCTFIME UI",
            "Default IME",
            "EdgeUiInputTopWndClass",
            "Shell_Dim",
            "ApplicationManager_ImmersiveShellWindow",
        };

        private static readonly HashSet<string> SystemDialogButtonIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Close",
            "Minimize",
            "Maximize",
            "Restore",
            "System",
        };

        // ------------------------------------------------------------------ Full window enumeration

        /// <summary>
        /// Every visible, uncloaked top-level window on the desktop - including untitled menus, tooltips, pop-ups,
        /// and owned dialogs - with classification, owner relationship, and modal-blocking flag.
        /// </summary>
        internal static List<DesktopWindowDetail> AllVisibleWindows(uint? pidFilter = null, string? programFilter = null)
        {
            Screen[] screens = Screen.AllScreens;
            var raw = new List<RawWindow>();
            var visibleDisabledPids = new HashSet<uint>();
            var titlesByHandle = new Dictionary<IntPtr, string>();
            var pidsByHandle = new Dictionary<IntPtr, uint>();
            var enabledByHandle = new Dictionary<IntPtr, bool>();
            var visibleHandles = new HashSet<IntPtr>();

            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd)) return true;
                if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                    return true;

                string cls = ClassOf(hwnd);
                if (cls.Length > 0 && IgnoredChromeClasses.Contains(cls)) return true;

                GetWindowThreadProcessId(hwnd, out uint pid);
                string title = TextOf(hwnd);
                bool enabled = IsWindowEnabled(hwnd);

                visibleHandles.Add(hwnd);
                titlesByHandle[hwnd] = title;
                pidsByHandle[hwnd] = pid;
                enabledByHandle[hwnd] = enabled;
                if (!enabled && pid != 0) visibleDisabledPids.Add(pid);

                if (pidFilter.HasValue && pid != pidFilter.Value) return true;

                string program = pid == 0 ? "" : (RemoteDesktop.TryGetProcessBaseName(pid) ?? "");
                if (!string.IsNullOrEmpty(programFilter)
                    && program.IndexOf(programFilter!, StringComparison.OrdinalIgnoreCase) < 0)
                    return true;

                bool minimized = IsIconic(hwnd);
                if (!TryBounds(hwnd, minimized, out int x, out int y, out int width, out int height))
                    return true;

                int style = GetWindowLong(hwnd, GWL_STYLE);
                int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
                IntPtr owner = GetWindow(hwnd, GW_OWNER);
                int screenIndex = ScreenOf(hwnd, screens, out bool primary);

                raw.Add(new RawWindow(hwnd, pid, title, program, cls, x, y, width, height, minimized,
                    screenIndex, primary, style, exStyle, enabled, owner));
                return true;
            }, IntPtr.Zero);

            var result = new List<DesktopWindowDetail>(raw.Count);
            foreach (RawWindow w in raw)
            {
                bool hasOwner = w.Owner != IntPtr.Zero;
                uint ownerPid = 0;
                bool ownerVisible = false;
                bool ownerEnabled = true;
                string? ownerTitle = null;
                if (hasOwner)
                {
                    if (!pidsByHandle.TryGetValue(w.Owner, out ownerPid))
                        GetWindowThreadProcessId(w.Owner, out ownerPid);
                    ownerVisible = visibleHandles.Contains(w.Owner) || IsWindowVisible(w.Owner);
                    ownerEnabled = enabledByHandle.TryGetValue(w.Owner, out bool oe) ? oe : IsWindowEnabled(w.Owner);
                    if (!titlesByHandle.TryGetValue(w.Owner, out string? ot))
                        ot = TextOf(w.Owner);
                    if (!string.IsNullOrEmpty(ot)) ownerTitle = ot;
                }

                bool sameProcessOwner = hasOwner && ownerPid != 0 && ownerPid == w.Pid;
                bool blocksOwner = sameProcessOwner && ownerVisible && !ownerEnabled && w.Enabled;
                bool otherSamePidDisabled = w.Pid != 0 && visibleDisabledPids.Contains(w.Pid) && w.Enabled;
                bool topmost = (w.ExStyle & WS_EX_TOPMOST) != 0;

                int? accRole = null;
                if (WindowKindClassifier.NeedsRoleProbe(w.ClassName, w.Title, w.Style, w.ExStyle))
                {
                    accRole = ProbeAccessibleRole(w.Handle);
                    if (accRole != RoleMenuPopup && accRole != RoleTooltip
                        && accRole != RoleDialog && accRole != RoleAlert
                        && w.ClassName.StartsWith("HwndWrapper[", StringComparison.OrdinalIgnoreCase))
                    {
                        accRole = ProbeWpfPopupRole(w.Handle) ?? accRole;
                    }
                }

                string kind = WindowKindClassifier.Classify(
                    w.ClassName, w.Title, w.Style, w.ExStyle,
                    sameProcessOwner, blocksOwner, otherSamePidDisabled, accRole);

                var info = new DesktopWindowInfo(w.Handle, w.Pid, w.Title, w.Program,
                    w.X, w.Y, w.Width, w.Height, w.Minimized, w.Screen, w.PrimaryScreen);
                result.Add(new DesktopWindowDetail(info, w.ClassName, kind, topmost, w.Enabled,
                    w.Owner, ownerTitle, blocksOwner));
            }
            return result;
        }

        // ------------------------------------------------------------------ Dialog text extraction

        /// <summary>
        /// Reads visible non-password body text and button names from a dialog or message box.
        /// Never reads or returns password field values.
        /// </summary>
        internal static string ReadDialogText(IntPtr window, CancellationToken token, out string[] buttons)
        {
            buttons = Array.Empty<string>();
            if (window == IntPtr.Zero || !IsWindow(window) || CyrFlipContext.IsWindowElevated(window))
                return "";

            string windowTitle = TextOf(window).Trim();
            var lines = new List<string>();
            var seenLines = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var foundButtons = new List<string>();
            var seenButtons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            WindowReadResult read = WindowUiaReader.ReadWindow(window, token);
            if (read.Status == WindowReadStatus.Ok)
            {
                foreach (WindowControlInfo c in read.Controls)
                {
                    if (c.IsPassword) continue;
                    string name = (c.Name ?? "").Trim();
                    string value = (c.Value ?? "").Trim();

                    if (string.Equals(c.Kind, "button", StringComparison.OrdinalIgnoreCase))
                    {
                        if (name.Length > 0
                            && (string.IsNullOrEmpty(c.AutomationId) || !SystemDialogButtonIds.Contains(c.AutomationId!))
                            && seenButtons.Add(name))
                        {
                            foundButtons.Add(name);
                        }
                        continue;
                    }

                    if (string.Equals(c.Kind, "text", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(c.Kind, "document", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(c.Kind, "heading", StringComparison.OrdinalIgnoreCase))
                    {
                        string piece = value.Length > 0 ? value : name;
                        if (piece.Length > 0
                            && !(c.Depth <= 1 && string.Equals(piece, windowTitle, StringComparison.OrdinalIgnoreCase))
                            && seenLines.Add(piece))
                        {
                            lines.Add(piece);
                        }
                    }
                }
            }

            // Classic Win32 #32770 MessageBox fallback when UIA returned no text or buttons.
            if (lines.Count == 0 && !token.IsCancellationRequested)
            {
                EnumChildWindows(window, (child, _) =>
                {
                    if (!IsWindowVisible(child)) return true;
                    string cls = ClassOf(child);
                    int style = GetWindowLong(child, GWL_STYLE);
                    if ((style & ES_PASSWORD) != 0) return true;

                    if (string.Equals(cls, "Static", StringComparison.OrdinalIgnoreCase))
                    {
                        string t = TextOf(child).Trim();
                        if (t.Length > 0 && seenLines.Add(t)) lines.Add(t);
                    }
                    else if (string.Equals(cls, "Button", StringComparison.OrdinalIgnoreCase) && foundButtons.Count == 0)
                    {
                        string b = TextOf(child).Replace("&", "").Trim();
                        if (b.Length > 0 && seenButtons.Add(b)) foundButtons.Add(b);
                    }
                    return true;
                }, IntPtr.Zero);
            }

            buttons = foundButtons.ToArray();
            string joined = string.Join("\n", lines);
            return AppCommandsWindowInspect.ClipText(joined, MaxDialogTextChars);
        }

        // ------------------------------------------------------------------ Tray icon discovery (Win10 + Win11)

        /// <summary>
        /// Lists notification-area icons across both Windows 10 / classic taskbars (<c>ToolbarWindow32</c>) and
        /// Windows 11 XAML taskbars (<c>Shell_TrayWnd</c> + <c>TopLevelWindowForOverflowXamlIsland</c>), including
        /// hidden overflow icons.
        /// </summary>
        internal static List<TrayIconInfo> TrayIcons()
        {
            var icons = new List<TrayIconInfo>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            bool foundVisibleClassic = false;
            bool foundOverflowClassic = false;

            foreach (KeyValuePair<IntPtr, bool> bar in FindClassicTrayToolbars())
            {
                List<TrayIconInfo> batch = ReadToolbarByMemory(bar.Key, bar.Value);
                if (batch.Count == 0)
                    batch = ReadToolbarByMsaa(bar.Key, bar.Value);

                foreach (TrayIconInfo item in batch)
                {
                    if (AddUnique(icons, seen, item))
                    {
                        if (item.Hidden) foundOverflowClassic = true;
                        else foundVisibleClassic = true;
                    }
                }
            }

            // Stock Windows 11 22H2+ XAML taskbar replaces ToolbarWindow32 with XAML Islands.
            IntPtr xamlOverflow = FindTopWindowByClass("TopLevelWindowForOverflowXamlIsland");
            if (!foundVisibleClassic || xamlOverflow != IntPtr.Zero)
            {
                if (!foundVisibleClassic)
                {
                    IntPtr tray = TaskbarWindow();
                    if (tray != IntPtr.Zero)
                    {
                        foreach (TrayIconInfo item in ReadXamlTrayIcons(tray, hidden: false))
                            AddUnique(icons, seen, item);
                    }
                }
                if (!foundOverflowClassic && xamlOverflow != IntPtr.Zero && IsWindowVisible(xamlOverflow))
                {
                    foreach (TrayIconInfo item in ReadXamlTrayIcons(xamlOverflow, hidden: true))
                        AddUnique(icons, seen, item);
                }
            }

            if (!foundVisibleClassic && !foundOverflowClassic)
                MergeRegistered(icons, ReadRegisteredIcons());

            return icons;
        }

        internal static IntPtr TaskbarWindow() => FindTopWindowByClass("Shell_TrayWnd");

        internal static IntPtr OverflowWindow()
        {
            IntPtr win11 = FindTopWindowByClass("TopLevelWindowForOverflowXamlIsland");
            if (win11 != IntPtr.Zero && IsWindowVisible(win11)) return win11;
            IntPtr win10 = FindTopWindowByClass("NotifyIconOverflowWindow");
            if (win10 != IntPtr.Zero && IsWindowVisible(win10)) return win10;
            return IntPtr.Zero;
        }

        internal static bool IsTaskbarOrOverflowWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            string cls = ClassOf(hwnd);
            if (string.Equals(cls, "Shell_TrayWnd", StringComparison.OrdinalIgnoreCase)
                || string.Equals(cls, "Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase)
                || string.Equals(cls, "NotifyIconOverflowWindow", StringComparison.OrdinalIgnoreCase)
                || string.Equals(cls, "TopLevelWindowForOverflowXamlIsland", StringComparison.OrdinalIgnoreCase)
                || string.Equals(cls, "Xaml_WindowedPopupClass", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            IntPtr taskbar = TaskbarWindow();
            if (taskbar != IntPtr.Zero)
            {
                GetWindowThreadProcessId(taskbar, out uint tbPid);
                GetWindowThreadProcessId(hwnd, out uint fgPid);
                if (tbPid != 0 && fgPid == tbPid && cls.IndexOf("Tray", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        /// <summary>Locates the hidden-icons overflow chevron button on Windows 10 or Windows 11.</summary>
        internal static TrayChevronInfo? FindOverflowChevron()
        {
            IntPtr taskbar = TaskbarWindow();
            if (taskbar == IntPtr.Zero) return null;

            // Windows 10 / classic taskbar: visible Button child inside TrayNotifyWnd.
            IntPtr notify = FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
            if (notify != IntPtr.Zero)
            {
                TrayChevronInfo? classic = null;
                EnumChildWindows(notify, (child, _) =>
                {
                    if (!IsWindowVisible(child)) return true;
                    if (!string.Equals(ClassOf(child), "Button", StringComparison.OrdinalIgnoreCase)) return true;
                    if (GetWindowRect(child, out RECT r) && r.Right > r.Left && r.Bottom > r.Top)
                    {
                        classic = new TrayChevronInfo(taskbar, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
                        return false;
                    }
                    return true;
                }, IntPtr.Zero);
                if (classic != null) return classic;
            }

            // Windows 11 XAML taskbar: COM UIA3 lookup for SystemTray chevron / overflow button.
            return FindXamlOverflowChevron(taskbar);
        }

        // ------------------------------------------------------------------ Classic ToolbarWindow32 helpers

        private static List<KeyValuePair<IntPtr, bool>> FindClassicTrayToolbars()
        {
            var bars = new List<KeyValuePair<IntPtr, bool>>();
            EnumWindows((host, _) =>
            {
                string cls = ClassOf(host);
                if (string.Equals(cls, "Shell_TrayWnd", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(cls, "Shell_SecondaryTrayWnd", StringComparison.OrdinalIgnoreCase))
                {
                    IntPtr notify = FindWindowEx(host, IntPtr.Zero, "TrayNotifyWnd", null);
                    IntPtr scope = notify != IntPtr.Zero ? notify : host;
                    EnumChildWindows(scope, (child, _) =>
                    {
                        if (string.Equals(ClassOf(child), "ToolbarWindow32", StringComparison.OrdinalIgnoreCase)
                            && IsWindowVisible(child))
                        {
                            bars.Add(new KeyValuePair<IntPtr, bool>(child, false));
                        }
                        return true;
                    }, IntPtr.Zero);
                }
                else if (string.Equals(cls, "NotifyIconOverflowWindow", StringComparison.OrdinalIgnoreCase))
                {
                    EnumChildWindows(host, (child, _) =>
                    {
                        if (string.Equals(ClassOf(child), "ToolbarWindow32", StringComparison.OrdinalIgnoreCase))
                            bars.Add(new KeyValuePair<IntPtr, bool>(child, true));
                        return true;
                    }, IntPtr.Zero);
                }
                return true;
            }, IntPtr.Zero);
            return bars;
        }

        private static List<TrayIconInfo> ReadToolbarByMemory(IntPtr toolbar, bool overflow)
        {
            var icons = new List<TrayIconInfo>();
            if (IsHungAppWindow(toolbar)) return icons;

            if (SendMessageTimeout(toolbar, TB_BUTTONCOUNT, IntPtr.Zero, IntPtr.Zero,
                    SMTO_ABORTIFHUNG, TbSendTimeoutMs, out IntPtr countPtr) == IntPtr.Zero)
                return icons;
            int count = countPtr.ToInt32();
            if (count <= 0 || count > 256) return icons;

            GetWindowThreadProcessId(toolbar, out uint explorerPid);
            if (explorerPid == 0) return icons;

            IntPtr proc = OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_READ | PROCESS_QUERY_LIMITED_INFORMATION, false, explorerPid);
            if (proc == IntPtr.Zero) return icons;

            IntPtr remote = IntPtr.Zero;
            try
            {
                if (!SameBitness(proc)) return icons;

                bool is64 = IntPtr.Size == 8;
                int tbSize = is64 ? 32 : 20;
                int dwDataOffset = is64 ? 16 : 12;
                int iStringOffset = is64 ? 24 : 16;
                int rectSize = Marshal.SizeOf(typeof(RECT));

                remote = VirtualAllocEx(proc, IntPtr.Zero, (UIntPtr)4096, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
                if (remote == IntPtr.Zero) return icons;

                var tbBuf = new byte[tbSize];
                var tdBuf = new byte[16];
                var rectBuf = new byte[rectSize];
                var textBuf = new byte[1024];
                bool toolbarVisible = IsWindowVisible(toolbar);

                for (int i = 0; i < count; i++)
                {
                    if (SendMessageTimeout(toolbar, TB_GETBUTTON, (IntPtr)i, remote,
                            SMTO_ABORTIFHUNG, TbSendTimeoutMs, out IntPtr ok) == IntPtr.Zero || ok == IntPtr.Zero)
                        continue;
                    if (!ReadProcessMemory(proc, remote, tbBuf, (UIntPtr)tbSize, out _))
                        continue;

                    byte fsState = tbBuf[8];
                    if ((fsState & TBSTATE_HIDDEN) != 0) continue;

                    IntPtr dwData = is64
                        ? (IntPtr)BitConverter.ToInt64(tbBuf, dwDataOffset)
                        : (IntPtr)BitConverter.ToInt32(tbBuf, dwDataOffset);
                    IntPtr iString = is64
                        ? (IntPtr)BitConverter.ToInt64(tbBuf, iStringOffset)
                        : (IntPtr)BitConverter.ToInt32(tbBuf, iStringOffset);

                    uint ownerPid = 0;
                    if (dwData != IntPtr.Zero && ReadProcessMemory(proc, dwData, tdBuf, (UIntPtr)(is64 ? 8 : 4), out _))
                    {
                        IntPtr ownerHwnd = is64
                            ? (IntPtr)BitConverter.ToInt64(tdBuf, 0)
                            : (IntPtr)BitConverter.ToInt32(tdBuf, 0);
                        if (ownerHwnd != IntPtr.Zero) GetWindowThreadProcessId(ownerHwnd, out ownerPid);
                    }

                    string tooltip = "";
                    if (iString.ToInt64() > 0xFFFF && ReadProcessMemory(proc, iString, textBuf, (UIntPtr)textBuf.Length, out _))
                    {
                        tooltip = Encoding.Unicode.GetString(textBuf);
                        int nul = tooltip.IndexOf('\0');
                        if (nul >= 0) tooltip = tooltip.Substring(0, nul);
                        tooltip = tooltip.Trim();
                    }

                    if (tooltip.Length == 0 && ownerPid == 0) continue;

                    int x = 0, y = 0, w = 0, h = 0;
                    if (toolbarVisible
                        && SendMessageTimeout(toolbar, TB_GETITEMRECT, (IntPtr)i, remote,
                            SMTO_ABORTIFHUNG, TbSendTimeoutMs, out IntPtr rOk) != IntPtr.Zero
                        && rOk != IntPtr.Zero
                        && ReadProcessMemory(proc, remote, rectBuf, (UIntPtr)rectSize, out _))
                    {
                        int left = BitConverter.ToInt32(rectBuf, 0);
                        int top = BitConverter.ToInt32(rectBuf, 4);
                        int right = BitConverter.ToInt32(rectBuf, 8);
                        int bottom = BitConverter.ToInt32(rectBuf, 12);
                        int rw = right - left;
                        int rh = bottom - top;
                        if (rw > 0 && rh > 0)
                        {
                            var pt = new POINT { X = left, Y = top };
                            if (ClientToScreen(toolbar, ref pt))
                            {
                                x = pt.X;
                                y = pt.Y;
                                w = rw;
                                h = rh;
                            }
                        }
                    }

                    string program = ownerPid == 0 ? "" : (RemoteDesktop.TryGetProcessBaseName(ownerPid) ?? "");
                    icons.Add(new TrayIconInfo(tooltip, program, ownerPid, overflow, x, y, w, h));
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                LauncherLog.Log("TrayProbe toolbar memory read failed: " + ex.GetType().Name);
            }
            finally
            {
                if (remote != IntPtr.Zero) VirtualFreeEx(proc, remote, UIntPtr.Zero, MEM_RELEASE);
                CloseHandle(proc);
            }

            return icons;
        }

#if NETFRAMEWORK
        [HandleProcessCorruptedStateExceptions, SecurityCritical]
#endif
        private static List<TrayIconInfo> ReadToolbarByMsaa(IntPtr toolbar, bool overflow)
        {
            var icons = new List<TrayIconInfo>();
            object? raw = null;
            try
            {
                Guid iid = IID_IAccessible;
                if (AccessibleObjectFromWindow(toolbar, OBJID_CLIENT, ref iid, out IntPtr pAcc) != 0 || pAcc == IntPtr.Zero)
                    return icons;
                raw = Marshal.GetObjectForIUnknown(pAcc);
                Marshal.Release(pAcc);
                if (raw is not IAccessibleTray acc) return icons;
                if (acc.get_accChildCount(out int count) != 0 || count <= 0) return icons;

                bool visible = IsWindowVisible(toolbar);
                for (int i = 1; i <= count; i++)
                {
                    if (acc.get_accName(i, out string name) != 0 || string.IsNullOrWhiteSpace(name))
                        continue;
                    int x = 0, y = 0, w = 0, h = 0;
                    if (acc.accLocation(out int lx, out int ly, out int lw, out int lh, i) == 0 && lw > 0 && lh > 0)
                    {
                        if (visible)
                        {
                            x = lx; y = ly; w = lw; h = lh;
                        }
                    }
                    else if (visible)
                    {
                        continue;
                    }
                    icons.Add(new TrayIconInfo(name.Trim(), "", 0, overflow, x, y, w, h));
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                LauncherLog.Log("TrayProbe MSAA read failed: " + ex.GetType().Name);
            }
            finally
            {
                ReleaseCom(raw);
            }
            return icons;
        }

        // ------------------------------------------------------------------ Windows 11 XAML UIA3 helpers

#if NETFRAMEWORK
        [HandleProcessCorruptedStateExceptions, SecurityCritical]
#endif
        private static List<TrayIconInfo> ReadXamlTrayIcons(IntPtr rootHwnd, bool hidden)
        {
            var icons = new List<TrayIconInfo>();
            IUIAutomationTray? uia = null;
            IUIAutomationElementTray? root = null;
            IUIAutomationTreeWalkerTray? walker = null;
            try
            {
                uia = CreateUia();
                if (uia == null) return icons;
                if (uia.ElementFromHandle(rootHwnd, out IntPtr pRoot) != 0 || pRoot == IntPtr.Zero) return icons;
                root = WrapCom<IUIAutomationElementTray>(pRoot);
                if (root == null) return icons;
                if (uia.get_ControlViewWalker(out IntPtr pWalker) != 0 || pWalker == IntPtr.Zero) return icons;
                walker = WrapCom<IUIAutomationTreeWalkerTray>(pWalker);
                if (walker == null) return icons;

                var stack = new Stack<KeyValuePair<IUIAutomationElementTray, int>>();
                PushUiaChildren(walker, root, 0, stack);
                int visited = 0;
                while (stack.Count > 0 && visited < MaxUiaVisited)
                {
                    KeyValuePair<IUIAutomationElementTray, int> item = stack.Pop();
                    visited++;
                    IUIAutomationElementTray el = item.Key;
                    try
                    {
                        string cls = UiaString(el, UiaClassNamePropertyId);
                        string aid = UiaString(el, UiaAutomationIdPropertyId);
                        int controlType = UiaInt(el, UiaControlTypePropertyId);

                        // Skip Start, app list, search, widgets, clock, control center, and chevron subtrees.
                        if (!hidden && IsNonTrayTaskbarBranch(cls, aid))
                            continue;

                        if (controlType == UiaButtonControlTypeId && IsXamlTrayIconButton(cls, aid, hidden))
                        {
                            string name = UiaString(el, UiaNamePropertyId);
                            if (name.Length == 0) name = UiaString(el, UiaHelpTextPropertyId);
                            if (name.Length > 0 && !IsChevronElement(cls, aid, name))
                            {
                                bool offscreen = UiaBool(el, UiaIsOffscreenPropertyId);
                                int x = 0, y = 0, w = 0, h = 0;
                                if (!offscreen && TryUiaRect(el, out int rx, out int ry, out int rw, out int rh))
                                {
                                    x = rx; y = ry; w = rw; h = rh;
                                }
                                uint pid = TryExtractNotifyIconPid(aid);
                                string program = pid == 0 ? "" : (RemoteDesktop.TryGetProcessBaseName(pid) ?? "");
                                icons.Add(new TrayIconInfo(name, program, pid, hidden, x, y, w, h));
                            }
                            continue;
                        }

                        if (item.Value < MaxUiaDepth)
                            PushUiaChildren(walker, el, item.Value + 1, stack);
                    }
                    finally
                    {
                        ReleaseCom(el);
                    }
                }
                while (stack.Count > 0) ReleaseCom(stack.Pop().Key);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                LauncherLog.Log("TrayProbe XAML UIA read failed: " + ex.GetType().Name);
            }
            finally
            {
                ReleaseCom(walker);
                ReleaseCom(root);
                ReleaseCom(uia);
            }
            return icons;
        }

#if NETFRAMEWORK
        [HandleProcessCorruptedStateExceptions, SecurityCritical]
#endif
        private static TrayChevronInfo? FindXamlOverflowChevron(IntPtr taskbar)
        {
            IUIAutomationTray? uia = null;
            IUIAutomationElementTray? root = null;
            IUIAutomationTreeWalkerTray? walker = null;
            var fallbackCandidates = new List<TrayChevronInfo>();
            bool hasNotifyRect = false;
            RECT notifyRect = default;
            IntPtr notify = FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
            if (notify != IntPtr.Zero && GetWindowRect(notify, out notifyRect)
                && notifyRect.Right > notifyRect.Left && notifyRect.Bottom > notifyRect.Top)
            {
                hasNotifyRect = true;
            }
            const int WsExLayoutRtl = 0x00400000;
            bool rtl = (GetWindowLong(taskbar, GWL_EXSTYLE) & WsExLayoutRtl) != 0;
            int? firstNotifyEdge = null;
            try
            {
                uia = CreateUia();
                if (uia == null) return null;
                if (uia.ElementFromHandle(taskbar, out IntPtr pRoot) != 0 || pRoot == IntPtr.Zero) return null;
                root = WrapCom<IUIAutomationElementTray>(pRoot);
                if (root == null) return null;
                if (uia.get_ControlViewWalker(out IntPtr pWalker) != 0 || pWalker == IntPtr.Zero) return null;
                walker = WrapCom<IUIAutomationTreeWalkerTray>(pWalker);
                if (walker == null) return null;

                var stack = new Stack<KeyValuePair<IUIAutomationElementTray, int>>();
                PushUiaChildren(walker, root, 0, stack);
                int visited = 0;
                while (stack.Count > 0 && visited < MaxUiaVisited)
                {
                    KeyValuePair<IUIAutomationElementTray, int> item = stack.Pop();
                    visited++;
                    IUIAutomationElementTray el = item.Key;
                    try
                    {
                        string cls = UiaString(el, UiaClassNamePropertyId);
                        string aid = UiaString(el, UiaAutomationIdPropertyId);
                        int controlType = UiaInt(el, UiaControlTypePropertyId);
                        if (IsNonTrayTaskbarBranch(cls, aid)) continue;

                        if (controlType == UiaButtonControlTypeId)
                        {
                            string name = UiaString(el, UiaNamePropertyId);
                            if (IsChevronElement(cls, aid, name)
                                && TryUiaRect(el, out int rx, out int ry, out int rw, out int rh))
                            {
                                while (stack.Count > 0) ReleaseCom(stack.Pop().Key);
                                return new TrayChevronInfo(taskbar, rx, ry, rw, rh);
                            }

                            // Language-independent Windows 11 XAML fallback: on non-English locales the chevron's
                            // accessible Name is localized, while its class/AutomationId stay SystemTray.NormalButton
                            // + SystemTrayIcon at the leading edge of TrayNotifyWnd (ahead of NotifyItemIcon buttons).
                            if (aid.StartsWith("NotifyItemIcon", StringComparison.OrdinalIgnoreCase)
                                && TryUiaRect(el, out int nx, out int ny, out int nw, out int nh))
                            {
                                int edge = rtl ? nx + nw : nx;
                                if (!firstNotifyEdge.HasValue || (rtl ? edge > firstNotifyEdge.Value : edge < firstNotifyEdge.Value))
                                    firstNotifyEdge = edge;
                            }
                            else if (string.Equals(cls, "SystemTray.NormalButton", StringComparison.OrdinalIgnoreCase)
                                && string.Equals(aid, "SystemTrayIcon", StringComparison.OrdinalIgnoreCase)
                                && !UiaBool(el, UiaIsOffscreenPropertyId)
                                && TryUiaRect(el, out int fx, out int fy, out int fw, out int fh))
                            {
                                fallbackCandidates.Add(new TrayChevronInfo(taskbar, fx, fy, fw, fh));
                            }
                        }

                        if (item.Value < MaxUiaDepth)
                            PushUiaChildren(walker, el, item.Value + 1, stack);
                    }
                    finally
                    {
                        ReleaseCom(el);
                    }
                }
                while (stack.Count > 0) ReleaseCom(stack.Pop().Key);

                if (fallbackCandidates.Count > 0)
                {
                    TrayChevronInfo? best = null;
                    foreach (TrayChevronInfo c in fallbackCandidates)
                    {
                        if (hasNotifyRect)
                        {
                            int lead = rtl ? c.X + c.Width : c.X;
                            int notifyLead = rtl ? notifyRect.Right : notifyRect.Left;
                            if (c.X + c.Width <= notifyRect.Left - 4 || c.X >= notifyRect.Right + 4) continue;
                            if (Math.Abs(lead - notifyLead) <= 4)
                                return c;
                        }
                        if (firstNotifyEdge.HasValue)
                        {
                            bool beforeNotify = rtl
                                ? c.X >= firstNotifyEdge.Value - 4
                                : c.X + c.Width <= firstNotifyEdge.Value + 4;
                            if (!beforeNotify) continue;
                        }
                        if (best == null || (rtl ? c.X + c.Width > best.X + best.Width : c.X < best.X))
                            best = c;
                    }
                    if (best != null) return best;
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                LauncherLog.Log("TrayProbe XAML chevron read failed: " + ex.GetType().Name);
            }
            finally
            {
                ReleaseCom(walker);
                ReleaseCom(root);
                ReleaseCom(uia);
            }
            return null;
        }

        private static bool IsNonTrayTaskbarBranch(string cls, string aid)
            => cls.IndexOf("TaskList", StringComparison.OrdinalIgnoreCase) >= 0
               || cls.IndexOf("MSTask", StringComparison.OrdinalIgnoreCase) >= 0
               || string.Equals(aid, "StartButton", StringComparison.OrdinalIgnoreCase)
               || string.Equals(aid, "SearchButton", StringComparison.OrdinalIgnoreCase)
               || string.Equals(aid, "WidgetsButton", StringComparison.OrdinalIgnoreCase)
               || string.Equals(aid, "TaskViewButton", StringComparison.OrdinalIgnoreCase);

        private static bool IsXamlTrayIconButton(string cls, string aid, bool hidden)
        {
            if (hidden) return true;
            if (cls.IndexOf("NotifyIcon", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (aid.StartsWith("NotifyItemIcon", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(cls, "SystemTray.NormalButton", StringComparison.OrdinalIgnoreCase)
                && aid.IndexOf("Notify", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            return false;
        }

        private static bool IsChevronElement(string cls, string aid, string name)
            => cls.IndexOf("Chevron", StringComparison.OrdinalIgnoreCase) >= 0
               || cls.IndexOf("ShowHiddenIcons", StringComparison.OrdinalIgnoreCase) >= 0
               || string.Equals(aid, "NotifyIconOverflowButton", StringComparison.OrdinalIgnoreCase)
               || (string.Equals(aid, "SystemTrayIcon", StringComparison.OrdinalIgnoreCase)
                   && (cls.IndexOf("Chevron", StringComparison.OrdinalIgnoreCase) >= 0
                       || name.IndexOf("hidden", StringComparison.OrdinalIgnoreCase) >= 0
                       || name.IndexOf("chevron", StringComparison.OrdinalIgnoreCase) >= 0));

        private static uint TryExtractNotifyIconPid(string aid)
        {
            // Some Windows 11 builds embed no PID; never guess an arbitrary number.
            return 0;
        }

        private static void PushUiaChildren(IUIAutomationTreeWalkerTray walker, IUIAutomationElementTray parent,
            int depth, Stack<KeyValuePair<IUIAutomationElementTray, int>> stack)
        {
            var children = new List<IUIAutomationElementTray>();
            try
            {
                IntPtr pParent = Marshal.GetIUnknownForObject(parent);
                try
                {
                    if (walker.GetFirstChildElement(pParent, out IntPtr pChild) != 0 || pChild == IntPtr.Zero)
                        return;
                    int count = 0;
                    while (pChild != IntPtr.Zero && count < 100)
                    {
                        IUIAutomationElementTray? child = WrapCom<IUIAutomationElementTray>(pChild);
                        if (child == null) break;
                        children.Add(child);
                        count++;
                        IntPtr pCur = Marshal.GetIUnknownForObject(child);
                        try
                        {
                            if (walker.GetNextSiblingElement(pCur, out IntPtr pNext) != 0) pNext = IntPtr.Zero;
                            pChild = pNext;
                        }
                        finally { Marshal.Release(pCur); }
                    }
                }
                finally { Marshal.Release(pParent); }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                LauncherLog.Log("TrayProbe UIA child walk failed: " + ex.GetType().Name);
            }

            for (int i = children.Count - 1; i >= 0; i--)
                stack.Push(new KeyValuePair<IUIAutomationElementTray, int>(children[i], depth));
        }

        private static IUIAutomationTray? CreateUia()
        {
            try
            {
                Type? t = Type.GetTypeFromCLSID(CLSID_CUIAutomation, throwOnError: false);
                return t == null ? null : Activator.CreateInstance(t) as IUIAutomationTray;
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                LauncherLog.Log("TrayProbe CUIAutomation unavailable: " + ex.GetType().Name);
                return null;
            }
        }

        private static string UiaString(IUIAutomationElementTray el, int propId)
        {
            try
            {
                return el.GetCurrentPropertyValue(propId, out object? val) == 0 && val is string s ? s.Trim() : "";
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                return "";
            }
        }

        private static int UiaInt(IUIAutomationElementTray el, int propId)
        {
            try
            {
                return el.GetCurrentPropertyValue(propId, out object? val) == 0 && val is int n ? n : 0;
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                return 0;
            }
        }

        private static bool UiaBool(IUIAutomationElementTray el, int propId)
        {
            try
            {
                return el.GetCurrentPropertyValue(propId, out object? val) == 0 && val is bool b && b;
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                return false;
            }
        }

        private static bool TryUiaRect(IUIAutomationElementTray el, out int x, out int y, out int w, out int h)
        {
            x = 0; y = 0; w = 0; h = 0;
            try
            {
                if (el.GetCurrentPropertyValue(UiaBoundingRectanglePropertyId, out object? val) != 0)
                    return false;
                if (val is double[] arr && arr.Length >= 4
                    && !double.IsNaN(arr[0]) && !double.IsNaN(arr[1])
                    && !double.IsNaN(arr[2]) && !double.IsNaN(arr[3])
                    && arr[2] > 0 && arr[3] > 0)
                {
                    x = (int)Math.Round(arr[0]);
                    y = (int)Math.Round(arr[1]);
                    w = (int)Math.Round(arr[2]);
                    h = (int)Math.Round(arr[3]);
                    return w > 0 && h > 0;
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                return false;
            }
            return false;
        }

        // ------------------------------------------------------------------ Shared low-level helpers

#if NETFRAMEWORK
        [HandleProcessCorruptedStateExceptions, SecurityCritical]
#endif
        private static int? ProbeAccessibleRole(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || IsHungAppWindow(hwnd)) return null;
            object? raw = null;
            try
            {
                Guid iid = IID_IAccessible;
                if (AccessibleObjectFromWindow(hwnd, OBJID_CLIENT, ref iid, out IntPtr pAcc) != 0 || pAcc == IntPtr.Zero)
                    return null;
                raw = Marshal.GetObjectForIUnknown(pAcc);
                Marshal.Release(pAcc);
                if (raw is IAccessibleTray acc && acc.get_accRole(0, out object? role) == 0 && role is int r)
                    return r;
                return null;
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                return null;
            }
            finally
            {
                ReleaseCom(raw);
            }
        }

#if NETFRAMEWORK
        [HandleProcessCorruptedStateExceptions, SecurityCritical]
#endif
        private static int? ProbeWpfPopupRole(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || IsHungAppWindow(hwnd)) return null;
            IUIAutomationTray? uia = null;
            IUIAutomationElementTray? root = null;
            IUIAutomationTreeWalkerTray? walker = null;
            try
            {
                uia = CreateUia();
                if (uia == null) return null;
                if (uia.ElementFromHandle(hwnd, out IntPtr pRoot) != 0 || pRoot == IntPtr.Zero) return null;
                root = WrapCom<IUIAutomationElementTray>(pRoot);
                if (root == null) return null;

                int rootType = UiaInt(root, UiaControlTypePropertyId);
                if (rootType == UiaMenuControlTypeId || rootType == UiaMenuItemControlTypeId) return RoleMenuPopup;
                if (rootType == UiaToolTipControlTypeId) return RoleTooltip;

                if (uia.get_ControlViewWalker(out IntPtr pWalker) != 0 || pWalker == IntPtr.Zero) return null;
                walker = WrapCom<IUIAutomationTreeWalkerTray>(pWalker);
                if (walker == null) return null;

                var stack = new Stack<KeyValuePair<IUIAutomationElementTray, int>>();
                PushUiaChildren(walker, root, 1, stack);
                int visited = 0;
                while (stack.Count > 0 && visited < 12)
                {
                    KeyValuePair<IUIAutomationElementTray, int> item = stack.Pop();
                    visited++;
                    IUIAutomationElementTray el = item.Key;
                    try
                    {
                        int ct = UiaInt(el, UiaControlTypePropertyId);
                        if (ct == UiaMenuControlTypeId || ct == UiaMenuItemControlTypeId)
                        {
                            while (stack.Count > 0) ReleaseCom(stack.Pop().Key);
                            return RoleMenuPopup;
                        }
                        if (ct == UiaToolTipControlTypeId)
                        {
                            while (stack.Count > 0) ReleaseCom(stack.Pop().Key);
                            return RoleTooltip;
                        }
                        if (item.Value < 3)
                            PushUiaChildren(walker, el, item.Value + 1, stack);
                    }
                    finally
                    {
                        ReleaseCom(el);
                    }
                }
                while (stack.Count > 0) ReleaseCom(stack.Pop().Key);
                return null;
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                return null;
            }
            finally
            {
                ReleaseCom(walker);
                ReleaseCom(root);
                ReleaseCom(uia);
            }
        }

        private static bool SameBitness(IntPtr remoteProcess)
        {
            if (!Environment.Is64BitOperatingSystem) return true;
            if (!IsWow64Process(remoteProcess, out bool remoteIsWow64)) return false;
            bool selfIsWow64 = !Environment.Is64BitProcess;
            return selfIsWow64 == remoteIsWow64;
        }

        private static bool AddUnique(List<TrayIconInfo> list, HashSet<string> seen, TrayIconInfo item)
        {
            string key = (item.Hidden ? "1" : "0") + "|" + item.Pid + "|" + item.Tooltip;
            if (!seen.Add(key)) return false;
            list.Add(item);
            return true;
        }

        private static IntPtr FindTopWindowByClass(string className)
        {
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, _) =>
            {
                if (string.Equals(ClassOf(h), className, StringComparison.OrdinalIgnoreCase))
                {
                    found = h;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        private static string ClassOf(IntPtr hwnd)
        {
            var sb = new StringBuilder(256);
            GetClassName(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        private static string TextOf(IntPtr hwnd)
        {
            var sb = new StringBuilder(512);
            GetWindowText(hwnd, sb, sb.Capacity);
            return sb.ToString();
        }

        private static bool TryBounds(IntPtr hwnd, bool minimized, out int x, out int y, out int width, out int height)
        {
            if (!minimized)
            {
                RECT rect;
                if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out rect, Marshal.SizeOf(typeof(RECT))) != 0
                    && !GetWindowRect(hwnd, out rect))
                {
                    x = 0; y = 0; width = 0; height = 0;
                    return false;
                }
                x = rect.Left;
                y = rect.Top;
                width = rect.Right - rect.Left;
                height = rect.Bottom - rect.Top;
                return width > 0 && height > 0;
            }

            var placement = new WINDOWPLACEMENT { length = Marshal.SizeOf(typeof(WINDOWPLACEMENT)) };
            if (GetWindowPlacement(hwnd, ref placement))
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
            return true;
        }

        private static int ScreenOf(IntPtr hwnd, Screen[] screens, out bool primary)
        {
            primary = false;
            try
            {
                Screen owner = Screen.FromHandle(hwnd);
                for (int i = 0; i < screens.Length; i++)
                {
                    if (string.Equals(screens[i].DeviceName, owner.DeviceName, StringComparison.Ordinal))
                    {
                        primary = screens[i].Primary;
                        return i + 1;
                    }
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                return 0;
            }
            return 0;
        }

        private static T? WrapCom<T>(IntPtr p) where T : class
        {
            if (p == IntPtr.Zero) return null;
            object o = Marshal.GetObjectForIUnknown(p);
            Marshal.Release(p);
            if (o is T typed) return typed;
            ReleaseCom(o);
            return null;
        }

        private static void ReleaseCom(object? rcw)
        {
            if (rcw == null) return;
            try
            {
                if (Marshal.IsComObject(rcw)) Marshal.ReleaseComObject(rcw);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                LauncherLog.Log("TrayProbe COM release failed: " + ex.GetType().Name);
            }
        }

        private readonly struct RawWindow
        {
            public RawWindow(IntPtr handle, uint pid, string title, string program, string className,
                int x, int y, int width, int height, bool minimized, int screen, bool primaryScreen,
                int style, int exStyle, bool enabled, IntPtr owner)
            {
                Handle = handle; Pid = pid; Title = title; Program = program; ClassName = className;
                X = x; Y = y; Width = width; Height = height; Minimized = minimized;
                Screen = screen; PrimaryScreen = primaryScreen;
                Style = style; ExStyle = exStyle; Enabled = enabled; Owner = owner;
            }

            public IntPtr Handle { get; }
            public uint Pid { get; }
            public string Title { get; }
            public string Program { get; }
            public string ClassName { get; }
            public int X { get; }
            public int Y { get; }
            public int Width { get; }
            public int Height { get; }
            public bool Minimized { get; }
            public int Screen { get; }
            public bool PrimaryScreen { get; }
            public int Style { get; }
            public int ExStyle { get; }
            public bool Enabled { get; }
            public IntPtr Owner { get; }
        }

        // ---- Minimal COM declarations (vtable slot order per oleacc.h and UIAutomationClient.h) ----

        [ComImport, Guid("618736e0-3c3d-11cf-810c-00aa00389b71"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAccessibleTray
        {
            [PreserveSig] int _GetTypeInfoCount();                                                         // IDispatch 1
            [PreserveSig] int _GetTypeInfo();                                                              // IDispatch 2
            [PreserveSig] int _GetIDsOfNames();                                                            // IDispatch 3
            [PreserveSig] int _Invoke();                                                                   // IDispatch 4
            [PreserveSig] int _get_accParent(out IntPtr parent);                                           // 5
            [PreserveSig] int get_accChildCount(out int count);                                            // 6
            [PreserveSig] int _get_accChild([MarshalAs(UnmanagedType.Struct)] object child, out IntPtr disp); // 7
            [PreserveSig] int get_accName([MarshalAs(UnmanagedType.Struct)] object child, [MarshalAs(UnmanagedType.BStr)] out string name); // 8
            [PreserveSig] int _get_accValue([MarshalAs(UnmanagedType.Struct)] object child, [MarshalAs(UnmanagedType.BStr)] out string value); // 9
            [PreserveSig] int _get_accDescription([MarshalAs(UnmanagedType.Struct)] object child, [MarshalAs(UnmanagedType.BStr)] out string desc); // 10
            [PreserveSig] int get_accRole([MarshalAs(UnmanagedType.Struct)] object child, [MarshalAs(UnmanagedType.Struct)] out object? role); // 11
            [PreserveSig] int _get_accState([MarshalAs(UnmanagedType.Struct)] object child, [MarshalAs(UnmanagedType.Struct)] out object? state); // 12
            [PreserveSig] int _get_accHelp([MarshalAs(UnmanagedType.Struct)] object child, [MarshalAs(UnmanagedType.BStr)] out string help); // 13
            [PreserveSig] int _get_accHelpTopic([MarshalAs(UnmanagedType.BStr)] out string file, [MarshalAs(UnmanagedType.Struct)] object child, out int topic); // 14
            [PreserveSig] int _get_accKeyboardShortcut([MarshalAs(UnmanagedType.Struct)] object child, [MarshalAs(UnmanagedType.BStr)] out string shortcut); // 15
            [PreserveSig] int _get_accFocus([MarshalAs(UnmanagedType.Struct)] out object? child);          // 16
            [PreserveSig] int _get_accSelection([MarshalAs(UnmanagedType.Struct)] out object? child);      // 17
            [PreserveSig] int _get_accDefaultAction([MarshalAs(UnmanagedType.Struct)] object child, [MarshalAs(UnmanagedType.BStr)] out string action); // 18
            [PreserveSig] int _accSelect(int flags, [MarshalAs(UnmanagedType.Struct)] object child);       // 19
            [PreserveSig] int accLocation(out int left, out int top, out int width, out int height, [MarshalAs(UnmanagedType.Struct)] object child); // 20
        }

        [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IUIAutomationTray
        {
            [PreserveSig] int _CompareElements(IntPtr a, IntPtr b, out int areSame);                       // 1
            [PreserveSig] int _CompareRuntimeIds(IntPtr a, IntPtr b, out int areSame);                     // 2
            [PreserveSig] int _GetRootElement(out IntPtr root);                                            // 3
            [PreserveSig] int ElementFromHandle(IntPtr hwnd, out IntPtr element);                          // 4
            [PreserveSig] int _ElementFromPoint(long pt, out IntPtr element);                              // 5
            [PreserveSig] int _GetFocusedElement(out IntPtr element);                                      // 6
            [PreserveSig] int _GetRootElementBuildCache(IntPtr cacheRequest, out IntPtr root);             // 7
            [PreserveSig] int _ElementFromHandleBuildCache(IntPtr hwnd, IntPtr cacheReq, out IntPtr element); // 8
            [PreserveSig] int _ElementFromPointBuildCache(long pt, IntPtr cacheReq, out IntPtr element);   // 9
            [PreserveSig] int _GetFocusedElementBuildCache(IntPtr cacheRequest, out IntPtr element);       // 10
            [PreserveSig] int _CreateTreeWalker(IntPtr condition, out IntPtr walker);                      // 11
            [PreserveSig] int get_ControlViewWalker(out IntPtr walker);                                    // 12
        }

        [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IUIAutomationElementTray
        {
            [PreserveSig] int _SetFocus();                                                                 // 1
            [PreserveSig] int _GetRuntimeId(out IntPtr runtimeId);                                         // 2
            [PreserveSig] int _FindFirst(int scope, IntPtr condition, out IntPtr found);                   // 3
            [PreserveSig] int _FindAll(int scope, IntPtr condition, out IntPtr found);                     // 4
            [PreserveSig] int _FindFirstBuildCache(int scope, IntPtr cond, IntPtr req, out IntPtr found);  // 5
            [PreserveSig] int _FindAllBuildCache(int scope, IntPtr cond, IntPtr req, out IntPtr found);    // 6
            [PreserveSig] int _BuildUpdatedCache(IntPtr req, out IntPtr updated);                          // 7
            [PreserveSig] int GetCurrentPropertyValue(int propertyId, [MarshalAs(UnmanagedType.Struct)] out object? value); // 8
        }

        [ComImport, Guid("4042c624-389c-4afc-a630-9df854a541fc"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IUIAutomationTreeWalkerTray
        {
            [PreserveSig] int _GetParentElement(IntPtr element, out IntPtr parent);                        // 1
            [PreserveSig] int GetFirstChildElement(IntPtr element, out IntPtr first);                      // 2
            [PreserveSig] int _GetLastChildElement(IntPtr element, out IntPtr last);                       // 3
            [PreserveSig] int GetNextSiblingElement(IntPtr element, out IntPtr next);                      // 4
        }
    }
}
