using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using static CyrFlip.WindowInterop;

namespace CyrFlip
{
    /// <summary>A live icon found through Windows' own icon registry, with the rectangle the shell reports for it.</summary>
    internal sealed class RegisteredTrayIcon
    {
        public RegisteredTrayIcon(string tooltip, string program, uint pid, bool promoted, int left, int top, int right, int bottom)
        {
            Tooltip = tooltip;
            Program = program;
            Pid = pid;
            Promoted = promoted;
            Left = left;
            Top = top;
            Right = right;
            Bottom = bottom;
        }

        public string Tooltip { get; }
        public string Program { get; }
        public uint Pid { get; }
        public bool Promoted { get; }
        public int Left { get; }
        public int Top { get; }
        public int Right { get; }
        public int Bottom { get; }
    }

    /// <summary>One row of Windows' icon registry, as read.</summary>
    internal sealed class TrayRegistryRow
    {
        public TrayRegistryRow(string path, uint uid, Guid guid, bool promoted, string tooltip)
        {
            Path = path;
            Uid = uid;
            Guid = guid;
            Promoted = promoted;
            Tooltip = tooltip;
        }

        public string Path { get; }
        public uint Uid { get; }
        public Guid Guid { get; }
        public bool Promoted { get; }
        public string Tooltip { get; }
    }

    /// <summary>
    /// The Windows 11 XAML taskbar builds no element for an icon while the hidden-icons flyout is closed, so UI
    /// Automation cannot see it (CYRFLP-0332). Windows keeps every icon it has seen under
    /// <c>HKCU\Control Panel\NotifyIconSettings</c>, and <c>Shell_NotifyIconGetRect</c> answers only for one that
    /// is there now. Reading both opens nothing and clicks nothing.
    /// </summary>
    internal static partial class DesktopTrayProbe
    {
        private const string NotifyIconSettingsKey = @"Control Panel\NotifyIconSettings";

        /// <summary>
        /// Gives each XAML entry that has no process its program and pid, and adds the live icons UI Automation
        /// did not show as hidden ones without bounds.
        /// </summary>
        internal static void MergeRegistered(List<TrayIconInfo> icons, IReadOnlyList<RegisteredTrayIcon> registered)
        {
            foreach (RegisteredTrayIcon r in registered)
            {
                bool hasRegisteredRect = r.Right > r.Left && r.Bottom > r.Top;
                int cx = r.Left + (r.Right - r.Left) / 2;
                int cy = r.Top + (r.Bottom - r.Top) / 2;
                int index = hasRegisteredRect
                    ? icons.FindIndex(i => i.Pid == 0 && i.HasBounds
                        && cx >= i.X && cx < i.X + i.Width && cy >= i.Y && cy < i.Y + i.Height)
                    : -1;
                if (index < 0)
                    index = icons.FindIndex(i => i.Pid == 0 && string.Equals(i.Tooltip, r.Tooltip, StringComparison.OrdinalIgnoreCase));
                if (index < 0)
                    index = icons.FindIndex(i => i.Pid == 0 && r.Program.Length > 0
                        && i.Tooltip.StartsWith(r.Program, StringComparison.OrdinalIgnoreCase));

                if (index >= 0)
                {
                    TrayIconInfo seen = icons[index];
                    icons[index] = new TrayIconInfo(seen.Tooltip, r.Program, r.Pid, seen.Hidden,
                        seen.X, seen.Y, seen.Width, seen.Height);
                }
                else if (!r.Promoted
                    && !(hasRegisteredRect && icons.Exists(i => i.Pid == r.Pid && i.HasBounds
                        && cx >= i.X && cx < i.X + i.Width && cy >= i.Y && cy < i.Y + i.Height)))
                {
                    // A promoted icon sits on the taskbar; never report it as hidden.
                    icons.Add(new TrayIconInfo(r.Tooltip, r.Program, r.Pid, hidden: true, 0, 0, 0, 0));
                }
            }
        }

        private static List<RegisteredTrayIcon> ReadRegisteredIcons()
        {
            var icons = new List<RegisteredTrayIcon>();
            try
            {
                using RegistryKey? root = Registry.CurrentUser.OpenSubKey(NotifyIconSettingsKey);
                if (root == null) return icons;

                var rows = new List<TrayRegistryRow>();
                foreach (string name in root.GetSubKeyNames())
                {
                    using RegistryKey? key = root.OpenSubKey(name);
                    if (key?.GetValue("ExecutablePath") is not string path || path.Length == 0) continue;

                    Guid guid = Guid.Empty;
                    if (key.GetValue("IconGuid") is string rawGuid) Guid.TryParse(rawGuid, out guid);
                    object? rawUid = key.GetValue("UID");
                    if (guid == Guid.Empty && rawUid == null) continue;
                    uint uid = rawUid == null ? 0 : unchecked((uint)Convert.ToInt64(rawUid, CultureInfo.InvariantCulture));
                    bool promoted = key.GetValue("IsPromoted") is int p && p != 0;
                    string tooltip = (key.GetValue("InitialTooltip") as string ?? "").Trim();
                    rows.Add(new TrayRegistryRow(path, uid, guid, promoted, tooltip));
                }

                var windowsByPid = new Dictionary<uint, List<IntPtr>>();
                icons = MatchRegisteredRows(rows, ProcessesByName, ExpandKnownFolder,
                    (uint pid, uint uid, Guid guid, out RECT rect) => TryLiveIconRect(pid, uid, guid, windowsByPid, out rect));
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                LauncherLog.Log("TrayProbe icon registry read failed: " + ex.GetType().Name);
            }
            return icons;
        }

        /// <summary>Asks the shell whether the icon is there now, and where.</summary>
        internal delegate bool LiveIconProbe(uint pid, uint uid, Guid guid, out RECT rect);

        /// <summary>
        /// A registry row counts only for a process running the very file the row names: Windows keeps one row per
        /// path an exe ever ran from, and the live window's UID answers for all of them (CYRFLP-0449).
        /// </summary>
        internal static List<RegisteredTrayIcon> MatchRegisteredRows(IReadOnlyList<TrayRegistryRow> rows,
            Func<string, IReadOnlyList<KeyValuePair<uint, string?>>> processesByName,
            Func<Guid, string?> knownFolder, LiveIconProbe probe)
        {
            var icons = new List<RegisteredTrayIcon>();
            var seen = new HashSet<(uint, uint, Guid)>();
            foreach (TrayRegistryRow row in rows)
            {
                string path = ResolveRowPath(row.Path, knownFolder);
                string fileName = Path.GetFileNameWithoutExtension(path);
                foreach (KeyValuePair<uint, string?> process in processesByName(fileName))
                {
                    uint pid = process.Key;
                    // An image path Windows will not tell is not proof of a stale row; the key set still dedupes.
                    if (process.Value != null && !string.Equals(process.Value, path, StringComparison.OrdinalIgnoreCase)) continue;
                    var key = (pid, row.Guid == Guid.Empty ? row.Uid : 0u, row.Guid);
                    if (seen.Contains(key) || !probe(pid, row.Uid, row.Guid, out RECT rect)) continue;

                    seen.Add(key);
                    string program = process.Value != null ? Path.GetFileNameWithoutExtension(process.Value) : fileName;
                    icons.Add(new RegisteredTrayIcon(row.Tooltip.Length > 0 ? row.Tooltip : program, program, pid,
                        row.Promoted, rect.Left, rect.Top, rect.Right, rect.Bottom));
                    break;
                }
            }
            return icons;
        }

        /// <summary>Windows writes a path under a known folder as <c>{folder-guid}\rest</c>.</summary>
        internal static string ResolveRowPath(string path, Func<Guid, string?> knownFolder)
        {
            int close = path.IndexOf('}');
            if (close < 0 || path[0] != '{' || !Guid.TryParse(path.Substring(0, close + 1), out Guid id)) return path;
            string? folder = knownFolder(id);
            return folder == null ? path : folder.TrimEnd('\\') + path.Substring(close + 1);
        }

        private static string? ExpandKnownFolder(Guid id)
        {
            const uint KF_FLAG_DONT_VERIFY = 0x4000;
            if (SHGetKnownFolderPath(id, KF_FLAG_DONT_VERIFY, IntPtr.Zero, out IntPtr ptr) != 0) return null;
            try { return Marshal.PtrToStringUni(ptr); }
            finally { Marshal.FreeCoTaskMem(ptr); }
        }

        private static IReadOnlyList<KeyValuePair<uint, string?>> ProcessesByName(string name)
        {
            var found = new List<KeyValuePair<uint, string?>>();
            foreach (Process process in Process.GetProcessesByName(name))
            {
                uint pid;
                using (process) pid = unchecked((uint)process.Id);
                found.Add(new KeyValuePair<uint, string?>(pid, TryGetImagePath(pid)));
            }
            return found;
        }

        private static string? TryGetImagePath(uint pid)
        {
            IntPtr handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (handle == IntPtr.Zero) return null;
            try
            {
                var buffer = new StringBuilder(1024);
                uint size = (uint)buffer.Capacity;
                return QueryFullProcessImageName(handle, 0, buffer, ref size) ? buffer.ToString() : null;
            }
            finally { CloseHandle(handle); }
        }

        private static bool TryLiveIconRect(uint pid, uint uid, Guid guid,
            Dictionary<uint, List<IntPtr>> windowsByPid, out RECT rect)
        {
            var id = new NOTIFYICONIDENTIFIER { cbSize = Marshal.SizeOf(typeof(NOTIFYICONIDENTIFIER)) };
            if (guid != Guid.Empty)
            {
                id.guidItem = guid;
                return Shell_NotifyIconGetRect(ref id, out rect) >= 0;
            }

            if (!windowsByPid.TryGetValue(pid, out List<IntPtr>? windows))
                windowsByPid[pid] = windows = WindowsOfProcess(pid);
            foreach (IntPtr window in windows)
            {
                id.hWnd = window;
                id.uID = uid;
                if (Shell_NotifyIconGetRect(ref id, out rect) >= 0) return true;
            }
            rect = default;
            return false;
        }

        /// <summary>Top-level and message-only windows: a tray icon's owner may be either.</summary>
        private static List<IntPtr> WindowsOfProcess(uint pid)
        {
            var windows = new List<IntPtr>();
            EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out uint owner);
                if (owner == pid) windows.Add(h);
                return true;
            }, IntPtr.Zero);

            var messageOnly = new IntPtr(-3); // HWND_MESSAGE
            IntPtr child = IntPtr.Zero;
            while ((child = FindWindowEx(messageOnly, child, null, null)) != IntPtr.Zero)
            {
                GetWindowThreadProcessId(child, out uint owner);
                if (owner == pid) windows.Add(child);
            }
            return windows;
        }
    }
}
