using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace CyrFlip
{
    /// <summary>
    /// One connected monitor as <c>screen list</c> reports it (ticket CYRFLP-0232): 1-based screen index matching
    /// <c>window list</c> and <c>window place --screen</c>, GDI device name (<c>\\.\DISPLAY1</c>), physical bounds,
    /// work area without the taskbar, primary flag, effective DPI, and scaling percentages.
    /// </summary>
    internal sealed class ScreenDisplayInfo
    {
        public ScreenDisplayInfo(int screen, string device, bool primary,
            int x, int y, int width, int height,
            int workX, int workY, int workWidth, int workHeight,
            int dpi, int scalePercent, int? recommendedScalePercent = null, int? maxScalePercent = null)
        {
            Screen = screen;
            Device = device ?? "";
            Primary = primary;
            X = x;
            Y = y;
            Width = width;
            Height = height;
            WorkX = workX;
            WorkY = workY;
            WorkWidth = workWidth;
            WorkHeight = workHeight;
            Dpi = dpi;
            ScalePercent = scalePercent;
            RecommendedScalePercent = recommendedScalePercent;
            MaxScalePercent = maxScalePercent;
        }

        public int Screen { get; }
        public string Device { get; }
        public bool Primary { get; }
        public int X { get; }
        public int Y { get; }
        public int Width { get; }
        public int Height { get; }
        public int WorkX { get; }
        public int WorkY { get; }
        public int WorkWidth { get; }
        public int WorkHeight { get; }
        public int Dpi { get; }
        public int ScalePercent { get; }
        public int? RecommendedScalePercent { get; }
        public int? MaxScalePercent { get; }

        internal Dictionary<string, object> ToMap()
        {
            var map = new Dictionary<string, object>
            {
                ["screen"] = Screen,
                ["device"] = Device,
                ["primary"] = Primary,
                ["x"] = X,
                ["y"] = Y,
                ["width"] = Width,
                ["height"] = Height,
                ["workArea"] = new Dictionary<string, object>
                {
                    ["x"] = WorkX,
                    ["y"] = WorkY,
                    ["width"] = WorkWidth,
                    ["height"] = WorkHeight,
                },
                ["dpi"] = Dpi,
                ["scalePercent"] = ScalePercent,
            };
            if (RecommendedScalePercent.HasValue) map["recommendedScalePercent"] = RecommendedScalePercent.Value;
            if (MaxScalePercent.HasValue) map["maxScalePercent"] = MaxScalePercent.Value;
            return map;
        }
    }

    /// <summary>Live Windows desktop visual state reported by <c>screen list</c>, <c>screen look</c>, and <c>screen restore</c>.</summary>
    internal sealed class DesktopLookState
    {
        public DesktopLookState(bool appsLight, bool systemLight, bool highContrast, bool animations)
        {
            AppsLight = appsLight;
            SystemLight = systemLight;
            HighContrast = highContrast;
            Animations = animations;
        }

        public bool AppsLight { get; }
        public bool SystemLight { get; }
        public bool HighContrast { get; }
        public bool Animations { get; }

        public string AppsTheme => AppsLight ? "light" : "dark";
        public string SystemTheme => SystemLight ? "light" : "dark";
    }

    /// <summary>All screens, virtual desktop rectangle, and live Windows visual look (ticket CYRFLP-0232).</summary>
    internal sealed class ScreenSnapshot
    {
        public ScreenSnapshot(IReadOnlyList<ScreenDisplayInfo> screens,
            int virtualX, int virtualY, int virtualWidth, int virtualHeight,
            DesktopLookState look, bool temporaryLookActive, string? temporaryLookExpiresUtc)
        {
            Screens = screens;
            VirtualX = virtualX;
            VirtualY = virtualY;
            VirtualWidth = virtualWidth;
            VirtualHeight = virtualHeight;
            Look = look;
            TemporaryLookActive = temporaryLookActive;
            TemporaryLookExpiresUtc = temporaryLookExpiresUtc;
        }

        public IReadOnlyList<ScreenDisplayInfo> Screens { get; }
        public int VirtualX { get; }
        public int VirtualY { get; }
        public int VirtualWidth { get; }
        public int VirtualHeight { get; }
        public DesktopLookState Look { get; }
        public bool TemporaryLookActive { get; }
        public string? TemporaryLookExpiresUtc { get; }
    }

    /// <summary>
    /// Live Win32 reader behind <c>screen list</c> (ticket CYRFLP-0232): queries connected monitors in
    /// <see cref="Screen.AllScreens"/> order (so 1-based screen numbers match <c>window list</c> and
    /// <c>window place --screen</c>), effective DPI via <c>GetDpiForMonitor</c>, optional recommended/max scale via
    /// guarded DisplayConfig lookup, and live Windows theme, high-contrast, and animation settings. Read-only.
    /// </summary>
    internal static class ScreenInfoProbe
    {
        private static readonly int[] StandardScalePercents =
        {
            100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500,
        };

        /// <summary>Pure helper mapping DisplayConfig relative DPI offsets into recommended and max scale percentages.</summary>
        internal static bool TryDecodeScaleOffsets(int minScaleRel, int curScaleRel, int maxScaleRel,
            out int currentPercent, out int recommendedPercent, out int maxPercent)
        {
            currentPercent = 0;
            recommendedPercent = 0;
            maxPercent = 0;
            if (minScaleRel > 0 || maxScaleRel < minScaleRel) return false;
            int recIdx = -minScaleRel;
            int curIdx = recIdx + curScaleRel;
            int maxIdx = recIdx + maxScaleRel;
            if (recIdx < 0 || recIdx >= StandardScalePercents.Length) return false;
            if (curIdx < 0 || curIdx >= StandardScalePercents.Length) return false;
            if (maxIdx < 0 || maxIdx >= StandardScalePercents.Length) return false;
            recommendedPercent = StandardScalePercents[recIdx];
            currentPercent = StandardScalePercents[curIdx];
            maxPercent = StandardScalePercents[maxIdx];
            return true;
        }

        /// <summary>Reads all monitors, virtual desktop bounds, and live desktop look state.</summary>
        public static ScreenSnapshot ReadSnapshot(string? restoreFilePath = null)
        {
            Dictionary<string, IntPtr> monitorsByDevice = MapMonitorsByDevice();
            Dictionary<string, (int recommended, int max)> scaleHints = QueryDisplayScaleHints();

            Screen[] all = Screen.AllScreens;
            var displays = new List<ScreenDisplayInfo>(all.Length);
            for (int i = 0; i < all.Length; i++)
            {
                Screen screen = all[i];
                Rectangle b = screen.Bounds;
                Rectangle w = screen.WorkingArea;
                string device = screen.DeviceName ?? "";
                IntPtr hmon = IntPtr.Zero;
                if (device.Length > 0) monitorsByDevice.TryGetValue(device, out hmon);
                if (hmon == IntPtr.Zero)
                {
                    hmon = WindowInterop.MonitorFromPoint(
                        new WindowInterop.POINT { X = b.X + b.Width / 2, Y = b.Y + b.Height / 2 },
                        WindowInterop.MONITOR_DEFAULTTONEAREST);
                }

                int dpi = 96;
                if (hmon != IntPtr.Zero
                    && WindowInterop.GetDpiForMonitor(hmon, WindowInterop.MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0
                    && dpiX > 0)
                {
                    dpi = unchecked((int)dpiX);
                }
                int scalePercent = Math.Max(1, (int)Math.Round(dpi * 100.0 / 96.0));

                int? rec = null;
                int? max = null;
                if (device.Length > 0 && scaleHints.TryGetValue(device, out (int recommended, int max) hint))
                {
                    rec = hint.recommended;
                    max = hint.max;
                }

                displays.Add(new ScreenDisplayInfo(
                    i + 1, device, screen.Primary,
                    b.X, b.Y, b.Width, b.Height,
                    w.X, w.Y, w.Width, w.Height,
                    dpi, scalePercent, rec, max));
            }

            Rectangle virt = SystemInformation.VirtualScreen;
            DesktopLookState look = ReadDesktopLookState();
            DesktopLookStore store = restoreFilePath == null ? DesktopLookStore.Default : new DesktopLookStore(restoreFilePath);
            bool active = store.TryRead(out DesktopLookBaseline? pending) && pending != null;
            return new ScreenSnapshot(displays, virt.X, virt.Y, virt.Width, virt.Height, look, active,
                active ? pending!.ExpiresUtc : null);
        }

        /// <summary>Reads current Windows apps theme, system theme, high contrast, and client-area animations.</summary>
        public static DesktopLookState ReadDesktopLookState()
        {
            bool appsLight = ReadPersonalizeLight("AppsUseLightTheme");
            bool systemLight = ReadPersonalizeLight("SystemUsesLightTheme");
            bool highContrast = ThemeManager.SystemHighContrast();
            bool animations = ReadClientAreaAnimation();
            return new DesktopLookState(appsLight, systemLight, highContrast, animations);
        }

        internal static bool ReadPersonalizeLight(string valueName)
        {
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(DesktopLookStore.PersonalizeSubKey);
                object? value = key?.GetValue(valueName);
                return value == null || Convert.ToInt32(value) != 0;
            }
            catch
            {
                return true;
            }
        }

        internal static bool ReadClientAreaAnimation()
        {
            try
            {
                int enabled = 1;
                if (WindowInterop.SystemParametersInfo(WindowInterop.SPI_GETCLIENTAREAANIMATION, 0, ref enabled, 0))
                    return enabled != 0;
            }
            catch { /* fallback to animations enabled when SPI query throws */ }
            return true;
        }

        private static Dictionary<string, IntPtr> MapMonitorsByDevice()
        {
            var map = new Dictionary<string, IntPtr>(StringComparer.OrdinalIgnoreCase);
            try
            {
                WindowInterop.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero,
                    (IntPtr hMonitor, IntPtr _, ref WindowInterop.RECT _, IntPtr _) =>
                    {
                        var info = new WindowInterop.MONITORINFOEX
                        {
                            cbSize = Marshal.SizeOf(typeof(WindowInterop.MONITORINFOEX)),
                            szDevice = "",
                        };
                        if (WindowInterop.GetMonitorInfo(hMonitor, ref info) && !string.IsNullOrEmpty(info.szDevice))
                            map[info.szDevice] = hMonitor;
                        return true;
                    }, IntPtr.Zero);
            }
            catch { /* fallback to MonitorFromPoint */ }
            return map;
        }

        private static Dictionary<string, (int recommended, int max)> QueryDisplayScaleHints()
        {
            var hints = new Dictionary<string, (int recommended, int max)>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (WindowInterop.GetDisplayConfigBufferSizes(WindowInterop.QDC_ONLY_ACTIVE_PATHS,
                        out uint pathCount, out uint modeCount) != 0 || pathCount == 0)
                    return hints;

                var paths = new WindowInterop.DISPLAYCONFIG_PATH_INFO[pathCount];
                var modes = new WindowInterop.DISPLAYCONFIG_MODE_INFO[modeCount];
                if (WindowInterop.QueryDisplayConfig(WindowInterop.QDC_ONLY_ACTIVE_PATHS,
                        ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) != 0)
                    return hints;

                for (int i = 0; i < pathCount; i++)
                {
                    WindowInterop.DISPLAYCONFIG_PATH_SOURCE_INFO src = paths[i].sourceInfo;
                    var nameReq = new WindowInterop.DISPLAYCONFIG_SOURCE_DEVICE_NAME
                    {
                        header = new WindowInterop.DISPLAYCONFIG_DEVICE_INFO_HEADER
                        {
                            type = WindowInterop.DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME,
                            size = (uint)Marshal.SizeOf(typeof(WindowInterop.DISPLAYCONFIG_SOURCE_DEVICE_NAME)),
                            adapterId = src.adapterId,
                            id = src.id,
                        },
                        viewGdiDeviceName = "",
                    };
                    if (WindowInterop.DisplayConfigGetDeviceInfo(ref nameReq) != 0
                        || string.IsNullOrEmpty(nameReq.viewGdiDeviceName))
                        continue;

                    if (hints.ContainsKey(nameReq.viewGdiDeviceName)) continue;

                    var dpiReq = new WindowInterop.DISPLAYCONFIG_SOURCE_DPI_SCALE_GET
                    {
                        header = new WindowInterop.DISPLAYCONFIG_DEVICE_INFO_HEADER
                        {
                            type = WindowInterop.DISPLAYCONFIG_DEVICE_INFO_GET_DPI_SCALE,
                            size = (uint)Marshal.SizeOf(typeof(WindowInterop.DISPLAYCONFIG_SOURCE_DPI_SCALE_GET)),
                            adapterId = src.adapterId,
                            id = src.id,
                        },
                    };
                    if (WindowInterop.DisplayConfigGetDeviceInfo(ref dpiReq) == 0
                        && TryDecodeScaleOffsets(dpiReq.minScaleRel, dpiReq.curScaleRel, dpiReq.maxScaleRel,
                            out _, out int rec, out int max))
                    {
                        hints[nameReq.viewGdiDeviceName] = (rec, max);
                    }
                }
            }
            catch
            {
                // Undocumented DisplayConfig DPI query is best-effort; GetDpiForMonitor stays authoritative.
            }
            return hints;
        }
    }
}
