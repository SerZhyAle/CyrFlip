using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace CyrFlip
{
    /// <summary>
    /// Snapshot of the user's original Windows look captured before <c>screen look</c> makes any temporary change
    /// (ticket CYRFLP-0232). Persisted atomically to disk before applying changes so a timer expiry, clean exit,
    /// <c>screen restore</c>, or next CyrFlip start after a crash or power cut restores the exact earlier look.
    /// </summary>
    internal sealed class DesktopLookBaseline
    {
        public int SchemaVersion { get; set; } = 1;
        public bool AppsUseLightThemeExisted { get; set; }
        public int AppsUseLightTheme { get; set; } = 1;
        public bool SystemUsesLightThemeExisted { get; set; }
        public int SystemUsesLightTheme { get; set; } = 1;
        public bool HighContrast { get; set; }
        public uint HighContrastFlags { get; set; }
        public string? HighContrastScheme { get; set; }
        public bool ClientAreaAnimation { get; set; } = true;
        public int MinAnimate { get; set; } = 1;
        public string CreatedUtc { get; set; } = "";
        public string ExpiresUtc { get; set; } = "";

        internal Dictionary<string, object> ToMap()
        {
            var map = new Dictionary<string, object>
            {
                ["schemaVersion"] = SchemaVersion,
                ["appsUseLightThemeExisted"] = AppsUseLightThemeExisted,
                ["appsUseLightTheme"] = AppsUseLightTheme,
                ["systemUsesLightThemeExisted"] = SystemUsesLightThemeExisted,
                ["systemUsesLightTheme"] = SystemUsesLightTheme,
                ["highContrast"] = HighContrast,
                ["highContrastFlags"] = unchecked((int)HighContrastFlags),
                ["clientAreaAnimation"] = ClientAreaAnimation,
                ["minAnimate"] = MinAnimate,
                ["createdUtc"] = CreatedUtc,
                ["expiresUtc"] = ExpiresUtc,
            };
            if (!string.IsNullOrEmpty(HighContrastScheme))
                map["highContrastScheme"] = HighContrastScheme!;
            return map;
        }

        internal static DesktopLookBaseline? FromMap(Dictionary<string, object>? map)
        {
            if (map == null) return null;
            int schema = Int(map, "schemaVersion", 0);
            if (schema != 1) return null;
            return new DesktopLookBaseline
            {
                SchemaVersion = schema,
                AppsUseLightThemeExisted = Bool(map, "appsUseLightThemeExisted", true),
                AppsUseLightTheme = Int(map, "appsUseLightTheme", 1),
                SystemUsesLightThemeExisted = Bool(map, "systemUsesLightThemeExisted", true),
                SystemUsesLightTheme = Int(map, "systemUsesLightTheme", 1),
                HighContrast = Bool(map, "highContrast", false),
                HighContrastFlags = unchecked((uint)Int(map, "highContrastFlags", 0)),
                HighContrastScheme = StrOrNull(map, "highContrastScheme"),
                ClientAreaAnimation = Bool(map, "clientAreaAnimation", true),
                MinAnimate = Int(map, "minAnimate", 1),
                CreatedUtc = Str(map, "createdUtc"),
                ExpiresUtc = Str(map, "expiresUtc"),
            };
        }

        private static int Int(Dictionary<string, object> map, string key, int fallback)
            => map.TryGetValue(key, out object? v) && v is int n ? n : fallback;

        private static bool Bool(Dictionary<string, object> map, string key, bool fallback)
            => map.TryGetValue(key, out object? v) && v is bool b ? b : fallback;

        private static string Str(Dictionary<string, object> map, string key)
            => map.TryGetValue(key, out object? v) && v is string s ? s : "";

        private static string? StrOrNull(Dictionary<string, object> map, string key)
            => map.TryGetValue(key, out object? v) && v is string s && s.Length > 0 ? s : null;
    }

    /// <summary>Requested temporary desktop look changes for <c>screen look</c> (ticket CYRFLP-0232).</summary>
    internal sealed class DesktopLookRequest
    {
        public DesktopLookRequest(bool? appsLight, bool? systemLight, bool? highContrast, bool? animations, int minutes)
        {
            AppsLight = appsLight;
            SystemLight = systemLight;
            HighContrast = highContrast;
            Animations = animations;
            Minutes = minutes;
        }

        public bool? AppsLight { get; }
        public bool? SystemLight { get; }
        public bool? HighContrast { get; }
        public bool? Animations { get; }
        public int Minutes { get; }

        public bool HasAnyChange => AppsLight.HasValue || SystemLight.HasValue || HighContrast.HasValue || Animations.HasValue;

        public string[] ChangedKeys()
        {
            var keys = new List<string>(4);
            if (AppsLight.HasValue) keys.Add("appsTheme");
            if (SystemLight.HasValue) keys.Add("systemTheme");
            if (HighContrast.HasValue) keys.Add("highContrast");
            if (Animations.HasValue) keys.Add("animations");
            return keys.ToArray();
        }
    }

    /// <summary>
    /// OS seam for reading, applying, and restoring desktop appearance settings (ticket CYRFLP-0232).
    /// Tests inject an in-memory fake so unit tests never touch the user's real Windows theme or registry.
    /// </summary>
    internal interface IDesktopLookPlatform
    {
        DesktopLookBaseline CaptureBaseline(DateTime createdUtc, DateTime expiresUtc);
        DesktopLookState ReadLiveState();
        void Apply(DesktopLookRequest request);
        void Restore(DesktopLookBaseline baseline);
    }

    /// <summary>
    /// Atomic file store for the crash-recovery desktop look baseline (<c>desktop-look-restore.json</c> inside
    /// <see cref="DataFolder.Current"/>). Written before any OS setting is modified and removed once restored.
    /// </summary>
    internal sealed class DesktopLookStore
    {
        public const string FileName = "desktop-look-restore.json";
        internal const string PersonalizeSubKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

        public static readonly DesktopLookStore Default = new DesktopLookStore(Path.Combine(DataFolder.Current, FileName));

        public DesktopLookStore(string filePath)
        {
            FilePath = filePath;
        }

        public string FilePath { get; }

        public bool Exists => File.Exists(FilePath);

        public bool TryRead(out DesktopLookBaseline? baseline)
        {
            baseline = null;
            try
            {
                if (!File.Exists(FilePath)) return false;
                string raw = File.ReadAllText(FilePath, Encoding.UTF8);
                var map = new JavaScriptSerializer().DeserializeObject(raw) as Dictionary<string, object>;
                baseline = DesktopLookBaseline.FromMap(map);
                return baseline != null;
            }
            catch
            {
                return false;
            }
        }

        public void Write(DesktopLookBaseline baseline)
        {
            string? dir = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir!);
            string json = new JavaScriptSerializer().Serialize(baseline.ToMap());
            string temp = FilePath + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
            try
            {
                File.WriteAllText(temp, json, new UTF8Encoding(false));
                if (File.Exists(FilePath)) File.Replace(temp, FilePath, null);
                else File.Move(temp, FilePath);
            }
            catch
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { /* best-effort temp cleanup; write error is rethrown */ }
                throw;
            }
        }

        public void Delete()
        {
            try { if (File.Exists(FilePath)) File.Delete(FilePath); } catch { /* best-effort restore-file removal */ }
        }
    }

    /// <summary>
    /// Live Win32 desktop look driver (ticket CYRFLP-0232): edits only <c>AppsUseLightTheme</c>,
    /// <c>SystemUsesLightTheme</c>, <c>SPI_SETHIGHCONTRAST</c>, <c>SPI_SETCLIENTAREAANIMATION</c>, and
    /// <c>SPI_SETANIMATION</c>. Never touches scaling, resolution, wallpaper, or taskbar layout.
    /// </summary>
    internal sealed class WindowsDesktopLookPlatform : IDesktopLookPlatform
    {
        public static readonly WindowsDesktopLookPlatform Instance = new WindowsDesktopLookPlatform();

        public DesktopLookBaseline CaptureBaseline(DateTime createdUtc, DateTime expiresUtc)
        {
            ReadPersonalizeValue("AppsUseLightTheme", out bool appsExisted, out int appsValue);
            ReadPersonalizeValue("SystemUsesLightTheme", out bool sysExisted, out int sysValue);
            ReadHighContrastInfo(out bool hcOn, out uint hcFlags, out string? hcScheme);
            bool clientAnim = ScreenInfoProbe.ReadClientAreaAnimation();
            int minAnim = ReadMinAnimate();

            return new DesktopLookBaseline
            {
                SchemaVersion = 1,
                AppsUseLightThemeExisted = appsExisted,
                AppsUseLightTheme = appsValue,
                SystemUsesLightThemeExisted = sysExisted,
                SystemUsesLightTheme = sysValue,
                HighContrast = hcOn,
                HighContrastFlags = hcFlags,
                HighContrastScheme = hcScheme,
                ClientAreaAnimation = clientAnim,
                MinAnimate = minAnim,
                CreatedUtc = CyrFlipExchangeWriter.Date(createdUtc),
                ExpiresUtc = CyrFlipExchangeWriter.Date(expiresUtc),
            };
        }

        public DesktopLookState ReadLiveState() => ScreenInfoProbe.ReadDesktopLookState();

        public void Apply(DesktopLookRequest request)
        {
            bool themeChanged = false;
            if (request.AppsLight.HasValue || request.SystemLight.HasValue)
            {
                using RegistryKey key = Registry.CurrentUser.CreateSubKey(DesktopLookStore.PersonalizeSubKey)
                    ?? throw new InvalidOperationException("Cannot open Themes\\Personalize registry key.");
                if (request.AppsLight.HasValue)
                {
                    key.SetValue("AppsUseLightTheme", request.AppsLight.Value ? 1 : 0, RegistryValueKind.DWord);
                    themeChanged = true;
                }
                if (request.SystemLight.HasValue)
                {
                    key.SetValue("SystemUsesLightTheme", request.SystemLight.Value ? 1 : 0, RegistryValueKind.DWord);
                    themeChanged = true;
                }
            }

            if (themeChanged) BroadcastImmersiveColorSet();

            if (request.HighContrast.HasValue)
                ApplyHighContrast(request.HighContrast.Value, preservedFlags: null, scheme: null);

            if (request.Animations.HasValue)
                ApplyAnimations(request.Animations.Value, request.Animations.Value ? 1 : 0);
        }

        public void Restore(DesktopLookBaseline baseline)
        {
            bool themeChanged = false;
            using (RegistryKey? key = Registry.CurrentUser.CreateSubKey(DesktopLookStore.PersonalizeSubKey))
            {
                if (key != null)
                {
                    themeChanged |= RestorePersonalizeValue(key, "AppsUseLightTheme",
                        baseline.AppsUseLightThemeExisted, baseline.AppsUseLightTheme);
                    themeChanged |= RestorePersonalizeValue(key, "SystemUsesLightTheme",
                        baseline.SystemUsesLightThemeExisted, baseline.SystemUsesLightTheme);
                }
            }
            if (themeChanged) BroadcastImmersiveColorSet();

            ReadHighContrastInfo(out bool liveHc, out _, out _);
            if (liveHc != baseline.HighContrast)
            {
                ApplyHighContrast(baseline.HighContrast, baseline.HighContrastFlags,
                    baseline.HighContrast ? baseline.HighContrastScheme : null);
            }

            bool liveClientAnim = ScreenInfoProbe.ReadClientAreaAnimation();
            int liveMinAnim = ReadMinAnimate();
            if (liveClientAnim != baseline.ClientAreaAnimation || liveMinAnim != baseline.MinAnimate)
            {
                ApplyAnimations(baseline.ClientAreaAnimation, baseline.MinAnimate);
            }
        }

        private static bool RestorePersonalizeValue(RegistryKey key, string name, bool existed, int originalValue)
        {
            object? current = key.GetValue(name);
            if (existed)
            {
                if (current != null && Convert.ToInt32(current) == originalValue) return false;
                key.SetValue(name, originalValue, RegistryValueKind.DWord);
                return true;
            }
            if (current == null) return false;
            key.DeleteValue(name, throwOnMissingValue: false);
            return true;
        }

        private static void ReadPersonalizeValue(string name, out bool existed, out int value)
        {
            existed = false;
            value = 1;
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(DesktopLookStore.PersonalizeSubKey);
                object? raw = key?.GetValue(name);
                if (raw != null)
                {
                    existed = true;
                    value = Convert.ToInt32(raw);
                }
            }
            catch { /* fallback to default light theme when registry unreadable */ }
        }

        private static void ReadHighContrastInfo(out bool enabled, out uint flags, out string? scheme)
        {
            enabled = false;
            flags = 0;
            scheme = null;
            try
            {
                var info = new WindowInterop.HIGHCONTRAST
                {
                    cbSize = (uint)Marshal.SizeOf(typeof(WindowInterop.HIGHCONTRAST)),
                };
                if (WindowInterop.SystemParametersInfo(WindowInterop.SPI_GETHIGHCONTRAST, info.cbSize, ref info, 0))
                {
                    flags = info.dwFlags;
                    enabled = (info.dwFlags & WindowInterop.HCF_HIGHCONTRASTON) != 0;
                    if (info.lpszDefaultScheme != IntPtr.Zero)
                        scheme = Marshal.PtrToStringUni(info.lpszDefaultScheme);
                }
            }
            catch { /* fallback to high-contrast off when SPI query throws */ }
        }

        private static void ApplyHighContrast(bool enable, uint? preservedFlags, string? scheme)
        {
            ReadHighContrastInfo(out bool currentOn, out uint currentFlags, out _);
            if (currentOn == enable && string.IsNullOrEmpty(scheme)) return;

            uint baseFlags = preservedFlags ?? currentFlags;
            uint targetFlags = enable
                ? (baseFlags | WindowInterop.HCF_HIGHCONTRASTON)
                : (baseFlags & ~WindowInterop.HCF_HIGHCONTRASTON);

            IntPtr schemePtr = IntPtr.Zero;
            try
            {
                if (enable && !string.IsNullOrEmpty(scheme))
                    schemePtr = Marshal.StringToHGlobalUni(scheme!);

                var info = new WindowInterop.HIGHCONTRAST
                {
                    cbSize = (uint)Marshal.SizeOf(typeof(WindowInterop.HIGHCONTRAST)),
                    dwFlags = targetFlags,
                    lpszDefaultScheme = schemePtr,
                };
                WindowInterop.SystemParametersInfo(WindowInterop.SPI_SETHIGHCONTRAST, info.cbSize, ref info,
                    WindowInterop.SPIF_UPDATEINIFILE | WindowInterop.SPIF_SENDCHANGE);
            }
            finally
            {
                if (schemePtr != IntPtr.Zero) Marshal.FreeHGlobal(schemePtr);
            }
        }

        private static int ReadMinAnimate()
        {
            try
            {
                var info = new WindowInterop.ANIMATIONINFO
                {
                    cbSize = (uint)Marshal.SizeOf(typeof(WindowInterop.ANIMATIONINFO)),
                };
                if (WindowInterop.SystemParametersInfo(WindowInterop.SPI_GETANIMATION, info.cbSize, ref info, 0))
                    return info.iMinAnimate;
            }
            catch { /* fallback to animations on when SPI query throws */ }
            return 1;
        }

        private static void ApplyAnimations(bool clientAreaEnabled, int minAnimate)
        {
            // Win32 quirk: SPI_SETCLIENTAREAANIMATION passes the BOOL value directly as pvParam (IntPtr), never a pointer.
            WindowInterop.SystemParametersInfo(WindowInterop.SPI_SETCLIENTAREAANIMATION, 0,
                clientAreaEnabled ? new IntPtr(1) : IntPtr.Zero,
                WindowInterop.SPIF_UPDATEINIFILE | WindowInterop.SPIF_SENDCHANGE);

            var anim = new WindowInterop.ANIMATIONINFO
            {
                cbSize = (uint)Marshal.SizeOf(typeof(WindowInterop.ANIMATIONINFO)),
                iMinAnimate = minAnimate,
            };
            WindowInterop.SystemParametersInfo(WindowInterop.SPI_SETANIMATION, anim.cbSize, ref anim,
                WindowInterop.SPIF_UPDATEINIFILE | WindowInterop.SPIF_SENDCHANGE);
        }

        private static void BroadcastImmersiveColorSet()
        {
            WindowInterop.SendMessageTimeoutString(WindowInterop.HWND_BROADCAST, WindowInterop.WM_SETTINGCHANGE,
                IntPtr.Zero, "ImmersiveColorSet", WindowInterop.SMTO_ABORTIFHUNG, 5000, out _);
        }
    }

    /// <summary>Result of applying a temporary desktop look.</summary>
    internal sealed class ScreenLookOutcome
    {
        public ScreenLookOutcome(DesktopLookState liveState, DateTime expiresUtc, string[] changedKeys)
        {
            LiveState = liveState;
            ExpiresUtc = expiresUtc;
            ChangedKeys = changedKeys;
        }

        public DesktopLookState LiveState { get; }
        public DateTime ExpiresUtc { get; }
        public string[] ChangedKeys { get; }
    }

    /// <summary>Result of restoring (or checking for) a temporary desktop look.</summary>
    internal sealed class ScreenRestoreOutcome
    {
        public ScreenRestoreOutcome(bool restored, DesktopLookState liveState)
        {
            Restored = restored;
            LiveState = liveState;
        }

        public bool Restored { get; }
        public DesktopLookState LiveState { get; }
    }

    /// <summary>
    /// Pure coordinator for temporary desktop look sessions (ticket CYRFLP-0232): guarantees write-ahead baseline
    /// persistence before any OS setting changes, preserves the original user baseline across chained <c>screen look</c>
    /// calls, and restores + cleans up atomically on timer expiry, <c>screen restore</c>, clean exit, or crash recovery.
    /// </summary>
    internal sealed class DesktopLookManager
    {
        private readonly object _gate = new object();
        private readonly DesktopLookStore _store;
        private readonly IDesktopLookPlatform _platform;

        public DesktopLookManager(DesktopLookStore store, IDesktopLookPlatform platform)
        {
            _store = store;
            _platform = platform;
        }

        public static DesktopLookManager CreateDefault()
            => new DesktopLookManager(DesktopLookStore.Default, WindowsDesktopLookPlatform.Instance);

        public ScreenLookOutcome ApplyTemporary(DesktopLookRequest request, DateTime nowUtc)
        {
            lock (_gate)
            {
                DateTime expiresUtc = nowUtc.AddMinutes(request.Minutes);
                DesktopLookBaseline baseline;
                if (_store.TryRead(out DesktopLookBaseline? existing) && existing != null)
                {
                    // Chained screen look: keep the user's true original baseline and extend/update the expiry only.
                    baseline = existing;
                    baseline.ExpiresUtc = CyrFlipExchangeWriter.Date(expiresUtc);
                }
                else
                {
                    baseline = _platform.CaptureBaseline(nowUtc, expiresUtc);
                }

                // Write-ahead: if persisting the restore record fails, touch no Windows setting at all.
                _store.Write(baseline);
                _platform.Apply(request);
                return new ScreenLookOutcome(_platform.ReadLiveState(), expiresUtc, request.ChangedKeys());
            }
        }

        public ScreenRestoreOutcome RestoreIfPending()
        {
            lock (_gate)
            {
                if (!_store.TryRead(out DesktopLookBaseline? baseline) || baseline == null)
                    return new ScreenRestoreOutcome(false, _platform.ReadLiveState());

                _platform.Restore(baseline);
                _store.Delete();
                return new ScreenRestoreOutcome(true, _platform.ReadLiveState());
            }
        }

        public bool TryGetPendingExpiry(out DateTime expiresUtc)
        {
            expiresUtc = default;
            lock (_gate)
            {
                if (!_store.TryRead(out DesktopLookBaseline? baseline) || baseline == null) return false;
                return DateTime.TryParse(baseline.ExpiresUtc, CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out expiresUtc);
            }
        }

        /// <summary>Best-effort process-exit / crash-handler restore on the default store; never throws.</summary>
        public static bool RestoreDefaultIfPendingQuietly()
        {
            try
            {
                if (!DesktopLookStore.Default.Exists) return false;
                return CreateDefault().RestoreIfPending().Restored;
            }
            catch (Exception ex)
            {
                LauncherLog.Log("screen-look: restore failed: " + ex.GetType().Name);
                return false;
            }
        }
    }
}
