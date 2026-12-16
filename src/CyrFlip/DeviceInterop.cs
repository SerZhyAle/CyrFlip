using System;
using System.Diagnostics;
#if NETFRAMEWORK
using System.Runtime.ExceptionServices;
#endif
using System.Runtime.InteropServices;
#if NETFRAMEWORK
using System.Security;
#endif
using System.Text;
using Microsoft.Win32;

namespace CyrFlip
{
    /// <summary>
    /// The OS seam of the Windows <c>device *</c> verbs (REMOTE-CONTROL rule 19, its Windows column, ticket
    /// CYRFLP-0156): Core Audio's endpoint volume, the media keys, the workstation lock, monitor power, suspend,
    /// a non-forced shutdown or restart, the power status, the input desktop and WMI brightness. Everything is a
    /// Windows component - no NuGet/runtime dependency is added, so the single exe still ships to winget and the
    /// Store. The Core Audio interfaces are hand-declared COM like <see cref="UiaCaretCom"/>'s: no new dependency,
    /// and the vtable order is pinned by declaring every method up to the one called - <c>GetDefaultAudioEndpoint</c>
    /// is <see cref="IMMDeviceEnumerator"/> slot 4 (after IUnknown's three) and the volume members sit at
    /// <see cref="IAudioEndpointVolume"/> slots 5, 7, 12 and 13.
    ///
    /// <para><b>Strictly non-forced power</b> (canon invariant 9, rule 22): no <c>EWX_FORCE</c>, no
    /// <c>EWX_FORCEIFHUNG</c>, no forced suspend, ever - a refusal is the honest answer. Calls are wrapped with
    /// <see cref="HandleProcessCorruptedStateExceptionsAttribute"/> so a vtable mishap degrades to a failed
    /// answer rather than a crash.</para>
    /// </summary>
    internal static class DeviceInterop
    {
        // ---- Core Audio (mmdeviceapi) ----

        private static readonly Guid CLSID_MMDeviceEnumerator = new Guid("bcde0395-e52f-467c-8e3d-c4579291692e");
        private static readonly Guid IID_IMMDeviceEnumerator = new Guid("a95664d2-9614-4f35-a746-de8db63617e6");
        private static readonly Guid IID_IAudioEndpointVolume = new Guid("5cdf2c82-841e-4546-8722-964d8c21ad08");
        private const int CLSCTX_ALL = 23;
        private const int ERender = 0, EMultimedia = 1;
        private const int ERROR_NOT_FOUND = unchecked((int)0x80070490);

        /// <summary>The endpoint volume of the default render device, or null when Core Audio answers nothing.</summary>
#if NETFRAMEWORK
        [HandleProcessCorruptedStateExceptions, SecurityCritical]
#endif
        internal static IAudioEndpointVolume? EndpointVolume()
        {
            try
            {
                Type? type = Type.GetTypeFromCLSID(CLSID_MMDeviceEnumerator, throwOnError: false);
                if (type == null) return null;
                var raw = Activator.CreateInstance(type);
                if (raw == null) return null;
                var untyped = (IMMDeviceEnumerator)raw;
                if (untyped.GetDefaultAudioEndpoint(ERender, EMultimedia, out IntPtr device) != 0) return null;
                var mmDevice = Marshal.GetObjectForIUnknown(device) as IMMDevice;
                if (mmDevice == null) return null;
                Guid iid = IID_IAudioEndpointVolume;
                if (mmDevice.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out IntPtr endpoint) != 0) return null;
                return Marshal.GetObjectForIUnknown(endpoint) as IAudioEndpointVolume;
            }
            catch
            {
                return null; // a COM vtable mishap or a missing service: the verb answers failed, never crashes
            }
        }

        /// <summary>The master volume 0 to 100 and the mute state; false when the endpoint cannot be read.</summary>
#if NETFRAMEWORK
        [HandleProcessCorruptedStateExceptions, SecurityCritical]
#endif
        internal static bool TryGetVolume(out int level, out bool muted)
        {
            level = 0; muted = false;
            IAudioEndpointVolume? endpoint = EndpointVolume();
            if (endpoint == null) return false;
            return endpoint.GetMasterVolumeLevelScalar(out float scalar) == 0
                   && endpoint.GetMute(out int mute) == 0
                   && TryVolume(scalar, mute, out level, out muted);
        }

        /// <summary>Sets the master volume (absolute) and/or the mute state; false when the endpoint refuses.</summary>
#if NETFRAMEWORK
        [HandleProcessCorruptedStateExceptions, SecurityCritical]
#endif
        internal static bool TrySetVolume(int? level, int? delta, bool? mute, out int newLevel, out bool newMuted)
        {
            newLevel = 0; newMuted = false;
            IAudioEndpointVolume? endpoint = EndpointVolume();
            if (endpoint == null) return false;
            if (endpoint.GetMasterVolumeLevelScalar(out float currentScalar) != 0 || endpoint.GetMute(out int currentMute) != 0)
                return false;
            if (!TryVolume(currentScalar, currentMute, out int current, out bool currentMuted)) return false;
            int target = level ?? (delta.HasValue ? current + delta.Value : current);
            if (target < 0) target = 0;
            if (target > 100) target = 100;
            if (target != current && endpoint.SetMasterVolumeLevelScalar(target / 100f, Guid.Empty) != 0) return false;
            bool targetMute = mute ?? currentMuted;
            if (targetMute != currentMuted && endpoint.SetMute(targetMute, Guid.Empty) != 0) return false;
            newLevel = target;
            newMuted = targetMute;
            return true;
        }

        private static bool TryVolume(float scalar, int mute, out int level, out bool muted)
        {
            level = (int)Math.Round(scalar * 100);
            if (level < 0) level = 0;
            if (level > 100) level = 100;
            muted = mute != 0;
            return true;
        }

        // ---- the media keys ----

        /// <summary>Presses one media key (rule 19: <c>VK_MEDIA_*</c>, no elevation).</summary>
        internal static void MediaKey(byte vk)
        {
            keybd_event(vk, 0, 0, IntPtr.Zero);
            keybd_event(vk, 0, KEYEVENTF_KEYUP, IntPtr.Zero);
        }

        internal const byte VkMediaPlayPause = 0xB3, VkMediaNextTrack = 0xB0, VkMediaPreviousTrack = 0xB1, VkMediaStop = 0xB2;

        // ---- the workstation and the screen ----

        /// <summary>Locks the session (rule 19: <c>LockWorkStation</c>).</summary>
        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool LockWorkStation();

        /// <summary><c>SC_MONITORPOWER</c> to every top-level window: <paramref name="state"/> 2 turns the screens off.</summary>
        internal static bool MonitorPower(int state)
        {
            SendMessageTimeout(new IntPtr(0xFFFF), WM_SYSCOMMAND, (IntPtr)SC_MONITORPOWER, (IntPtr)state, SMTO_ABORTIFHUNG, 2000, out IntPtr _);
            return Marshal.GetLastWin32Error() == 0;
        }

        /// <summary>Whether the session is locked, read from the input desktop: while it is, only the secure desktop is open to us.</summary>
        internal static bool SessionLocked()
        {
            IntPtr desktop = OpenInputDesktop(0, false, DESKTOP_READOBJECTS);
            if (desktop != IntPtr.Zero)
            {
                CloseDesktop(desktop);
                return false;
            }
            return true;
        }

        /// <summary>Whether a screen answers the power question; true when the driver keeps its state to itself.</summary>
        internal static bool ScreenOn()
        {
            for (int display = 1; display <= 4; display++)
            {
                IntPtr handle = CreateFile("\\\\.\\DISPLAY" + display.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                if (handle == new IntPtr(-1)) continue;
                try
                {
                    if (GetDevicePowerState(handle, out bool on)) return on;
                }
                finally { CloseHandle(handle); }
            }
            return true;
        }

        // ---- suspend, restart and shutdown ----

        /// <summary>
        /// Suspends the machine (rule 22: <c>SetSuspendState(bHibernate, bForce = FALSE, bWakeupEventsDisabled = FALSE)</c>
        /// - never forced, an OS refusal is the caller's to answer).
        /// </summary>
        [DllImport("powrprof.dll", SetLastError = true)]
        internal static extern bool SetSuspendState(bool hibernate, bool force, bool wakeupEventDisabled);

        /// <summary>Whether the machine can suspend (rule 22: capability first, answer failed when denied).</summary>
        [DllImport("powrprof.dll")]
        internal static extern bool IsPwrSuspendAllowed();

        /// <summary>Whether hibernation is enabled on this machine (rule 22: capability first).</summary>
        [DllImport("powrprof.dll")]
        internal static extern bool IsPwrHibernateAllowed();

        /// <summary>
        /// Shuts down or restarts the session (rule 22: <c>ExitWindowsEx</c> with no force flag of any kind - an
        /// application with unsaved work vetoes, and that veto is the honest answer).
        /// </summary>
        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool ExitWindowsEx(int flags, IntPtr reason);

        internal const int EwxShutdown = 0x00000001, EwxRestartWindows = 0x00000002, EwxPowerOff = 0x00000008;

        /// <summary>
        /// Last-application shutdown priority inside Windows' <c>0x100</c>..`0x1FF` range (REMOTE-CONTROL 0.17 rule 22),
        /// so ordinary applications (<c>0x280</c>) are queried and closed before CyrFlip observes <c>WM_ENDSESSION</c>.
        /// </summary>
        internal const uint ShutdownLevelLastApp = 0x100u;

        /// <summary>Requests a last-application shutdown level in <c>0x100..0x1FF</c> before ending the session (rule 22).</summary>
        internal static bool TrySetLastAppShutdownLevel(uint level = ShutdownLevelLastApp)
        {
            if (level < 0x100u || level > 0x1FFu) return false;
            return SetProcessShutdownParameters(level, 0u);
        }

        /// <summary>
        /// Inspects top-level windows for an active <c>ShutdownBlockReasonCreate</c> registration owned by another
        /// process (REMOTE-CONTROL 0.17 rule 22 <c>data.blockedBy</c>); returns null when Windows reports no blocker.
        /// </summary>
        internal static string? QueryShutdownBlocker()
        {
            int selfPid = Process.GetCurrentProcess().Id;
            string? blocker = null;
            try
            {
                EnumWindows((hwnd, _) =>
                {
                    GetWindowThreadProcessId(hwnd, out uint pid);
                    if (pid == 0 || pid == (uint)selfPid) return true;
                    uint count = 0;
                    if (!ShutdownBlockReasonQuery(hwnd, null, ref count)) return true;
                    string? name = ResolveWindowProgramName(hwnd, (int)pid);
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        blocker = name;
                        return false;
                    }
                    return true;
                }, IntPtr.Zero);
            }
            catch
            {
                return null;
            }
            return blocker;
        }

        private static string? ResolveWindowProgramName(IntPtr hwnd, int pid)
        {
            try
            {
                using Process proc = Process.GetProcessById(pid);
                string procName = proc.ProcessName;
                if (!string.IsNullOrWhiteSpace(procName))
                    return RemoteCommandsLog.Clean(procName, 120);
            }
            catch
            {
                // Access denied or exited process - fall back to window title below.
            }
            var sb = new StringBuilder(256);
            int len = GetWindowText(hwnd, sb, sb.Capacity);
            if (len > 0)
            {
                string title = RemoteCommandsLog.Clean(sb.ToString(), 120);
                if (title != "?") return title;
            }
            return null;
        }

        /// <summary>
        /// Reads Windows' Winlogon auto-sign-in configuration to classify <c>device restart</c> return state
        /// (REMOTE-CONTROL 0.17 rules 7 and 22): <c>by-itself</c>, <c>after-sign-in</c>, or null when unreadable.
        /// </summary>
        internal static string? DetectRestartReturns()
        {
            try
            {
                using RegistryKey? key = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon", writable: false);
                if (key == null) return null;
                string? autoAdmin = key.GetValue("AutoAdminLogon") as string;
                string? defaultUser = key.GetValue("DefaultUserName") as string;
                int? autoCount = TryParseNullableInt(key.GetValue("AutoLogonCount"));
                return ClassifyRestartReturns(autoAdmin, defaultUser, autoCount);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Pure classification of Winlogon auto-sign-in values into <c>by-itself</c> or <c>after-sign-in</c>.</summary>
        internal static string ClassifyRestartReturns(string? autoAdminLogon, string? defaultUserName, int? autoLogonCount)
        {
            bool autoEnabled = string.Equals(autoAdminLogon?.Trim(), "1", StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(defaultUserName)
                && (!autoLogonCount.HasValue || autoLogonCount.Value > 0);
            return autoEnabled ? RemoteControl.RestartReturnsByItself : RemoteControl.RestartReturnsAfterSignIn;
        }

        private static int? TryParseNullableInt(object? raw)
        {
            if (raw == null) return null;
            if (raw is int i) return i;
            if (raw is long l && l >= int.MinValue && l <= int.MaxValue) return (int)l;
            if (raw is string s && int.TryParse(s.Trim(), System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out int parsed)) return parsed;
            return null;
        }

        /// <summary>Enables the shutdown privilege for this process, the one <c>ExitWindowsEx</c> needs; false when the OS refuses it.</summary>
        internal static bool TryEnableShutdownPrivilege()
        {
            if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out IntPtr token)) return false;
            try
            {
                if (!LookupPrivilegeValue(null, SE_SHUTDOWN_NAME, out long luid)) return false;
                var state = new TOKEN_PRIVILEGES { PrivilegeCount = 1 };
                state.Privilege.Attributes = SE_PRIVILEGE_ENABLED;
                state.Privilege.Luid = luid;
                return AdjustTokenPrivileges(token, false, ref state, 0, IntPtr.Zero, IntPtr.Zero) && Marshal.GetLastWin32Error() == 0;
            }
            finally { CloseHandle(token); }
        }

        // ---- the power status ----

        /// <summary>The battery percent 0 to 100, or -1 with no battery; and whether it is charging.</summary>
        internal static void Battery(out int percent, out bool charging)
        {
            var status = new SYSTEM_POWER_STATUS();
            if (GetSystemPowerStatus(ref status))
            {
                percent = status.BatteryLifePercent is >= 0 and <= 100 ? status.BatteryLifePercent : -1;
                charging = status.ACLineStatus == 1 || (status.BatteryFlag & 8) != 0;
            }
            else { percent = -1; charging = false; }
        }

        /// <summary>How long since the last input of a person on this device, in seconds (the countdown's person-present test).</summary>
        internal static int IdleSeconds()
        {
            var info = new LASTINPUTINFO { cbSize = Marshal.SizeOf(typeof(LASTINPUTINFO)) };
            return GetLastInputInfo(ref info) ? (int)(unchecked((uint)Environment.TickCount - info.dwTime) / 1000u) : 0;
        }

        /// <summary>How long Windows has been running, in seconds.</summary>
        internal static long UptimeSeconds()
        {
            try { return (long)(StopwatchTicks() / (double)System.Diagnostics.Stopwatch.Frequency); }
            catch (EntryPointNotFoundException) { return 0; }
        }

        private static long StopwatchTicks() => System.Diagnostics.Stopwatch.GetTimestamp();

        // ---- the display brightness ----

        /// <summary>
        /// Sets the built-in display's brightness through the driver's own WMI method (rule 19: <c>WmiSetBrightness</c>
        /// where supported). False when the machine has no such method or it refuses - the verb answers failed.
        /// </summary>
        internal static bool TrySetBrightness(int level)
        {
            try
            {
#if NETFRAMEWORK
                using var searcher = new System.Management.ManagementObjectSearcher(@"root\wmi",
                    "SELECT * FROM WmiMonitorBrightnessMethods");
                foreach (System.Management.ManagementBaseObject raw in searcher.Get())
                {
                    using (raw)
                    {
                        if (!(raw is System.Management.ManagementObject item)) continue;
                        item.InvokeMethod("WmiSetBrightness", new object[] { (byte)0, (byte)level });
                        return true;
                    }
                }
                return false;
#else
                Type? locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator", throwOnError: false);
                if (locatorType == null) return false;
                object? locator = Activator.CreateInstance(locatorType);
                if (locator == null) return false;
                try
                {
                    object? services = locatorType.InvokeMember("ConnectServer", System.Reflection.BindingFlags.InvokeMethod,
                        null, locator, new object[] { ".", @"root\wmi" });
                    if (services == null) return false;
                    try
                    {
                        object? items = services.GetType().InvokeMember("ExecQuery", System.Reflection.BindingFlags.InvokeMethod,
                            null, services, new object[] { "SELECT * FROM WmiMonitorBrightnessMethods" });
                        if (!(items is System.Collections.IEnumerable enumerable)) return false;
                        try
                        {
                            foreach (object item in enumerable)
                            {
                                try
                                {
                                    item.GetType().InvokeMember("WmiSetBrightness", System.Reflection.BindingFlags.InvokeMethod,
                                        null, item, new object[] { (byte)0, (byte)level });
                                    return true;
                                }
                                finally
                                {
                                    if (Marshal.IsComObject(item)) Marshal.ReleaseComObject(item);
                                }
                            }
                        }
                        finally
                        {
                            if (Marshal.IsComObject(items)) Marshal.ReleaseComObject(items);
                        }
                    }
                    finally
                    {
                        if (Marshal.IsComObject(services)) Marshal.ReleaseComObject(services);
                    }
                }
                finally
                {
                    if (Marshal.IsComObject(locator)) Marshal.ReleaseComObject(locator);
                }
                return false;
#endif
            }
            catch
            {
                return false; // no WMI, no method, a driver that refuses: the honest answer is failed
            }
        }

        // ---- the declarations ----

        [ComImport, Guid("a95664d2-9614-4f35-a746-de8db63617e6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IMMDeviceEnumerator
        {
            /// <summary>Slot 3. Not called; pinned so the next slot is where the header says.</summary>
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
            /// <summary>Slot 4: the default device of one direction and role.</summary>
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IntPtr device);
        }

        [ComImport, Guid("d666063f-1587-4e43-81f1-b948e807363f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IMMDevice
        {
            /// <summary>Slot 3: the interface <paramref name="iid"/> names, on this device.</summary>
            [PreserveSig] int Activate(ref Guid iid, int clsctx, IntPtr activationParams, out IntPtr instance);
        }

        /// <summary>
        /// <c>IAudioEndpointVolume</c> with every method of the header in its order; only the four the verbs need are
        /// typed beyond a placeholder signature, so a reorder cannot pass silently.
        /// </summary>
        [ComImport, Guid("5cdf2c82-841e-4546-8722-964d8c21ad08"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IAudioEndpointVolume
        {
            // 1..4: RegisterControlChangeNotify, UnregisterControlChangeNotify, GetChannelCount, SetMasterVolumeLevel
            [PreserveSig] int RegisterControlChangeNotify(IntPtr client);
            [PreserveSig] int UnregisterControlChangeNotify(IntPtr client);
            [PreserveSig] int GetChannelCount(out int channels);
            [PreserveSig] int SetMasterVolumeLevel(float level, Guid context);
            /// <summary>Slot 5.</summary>
            [PreserveSig] int SetMasterVolumeLevelScalar(float level, Guid context);
            // 6..11: GetMasterVolumeLevel, GetMasterVolumeLevelScalar, SetChannelVolumeLevel, SetChannelVolumeLevelScalar,
            //        GetChannelVolumeLevel, GetChannelVolumeLevelScalar
            [PreserveSig] int GetMasterVolumeLevel(out float level);
            /// <summary>Slot 7.</summary>
            [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
            [PreserveSig] int SetChannelVolumeLevel(int channel, float level, Guid context);
            [PreserveSig] int SetChannelVolumeLevelScalar(int channel, float level, Guid context);
            [PreserveSig] int GetChannelVolumeLevel(int channel, out float level);
            [PreserveSig] int GetChannelVolumeLevelScalar(int channel, out float level);
            /// <summary>Slot 12.</summary>
            [PreserveSig] int SetMute(bool mute, Guid context);
            /// <summary>Slot 13.</summary>
            [PreserveSig] int GetMute(out int mute);
            // 14..18: GetVolumeStepInfo, VolumeStepUp, VolumeStepDown, QueryHardwareSupport, GetVolumeRange
            [PreserveSig] int GetVolumeStepInfo(out int step, out int stepCount);
            [PreserveSig] int VolumeStepUp(Guid context);
            [PreserveSig] int VolumeStepDown(Guid context);
            [PreserveSig] int QueryHardwareSupport(out int support);
            [PreserveSig] int GetVolumeRange(out float min, out float max, out float increment);
        }

        [DllImport("user32.dll")]
        private static extern void keybd_event(byte vk, byte scan, int flags, IntPtr extra);
        private const int KEYEVENTF_KEYUP = 0x0002;

        private const int WM_SYSCOMMAND = 0x0112, SC_MONITORPOWER = 0xF170, SMTO_ABORTIFHUNG = 0x0002;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(IntPtr window, int message, IntPtr wParam, IntPtr lParam, int flags, int timeout, out IntPtr result);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr OpenInputDesktop(int flags, bool inherit, int access);
        private const int DESKTOP_READOBJECTS = 0x0001;
        [DllImport("user32.dll")]
        private static extern bool CloseDesktop(IntPtr desktop);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateFile(string name, int access, int share, IntPtr security, int creation, int flags, IntPtr template);
        private const int GENERIC_READ = unchecked((int)0x80000000);
        private const int FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3;
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetDevicePowerState(IntPtr handle, out bool on);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        [StructLayout(LayoutKind.Sequential)]
        private struct LASTINPUTINFO { public int cbSize; public uint dwTime; }
        [DllImport("user32.dll")]
        private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus;
            public byte BatteryFlag;
            public byte BatteryLifePercent;
            public byte Reserved1;
            public int BatteryLifeTime;
            public int BatteryFullLifeTime;
        }
        [DllImport("kernel32.dll")]
        private static extern bool GetSystemPowerStatus(ref SYSTEM_POWER_STATUS status);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool SetProcessShutdownParameters(uint level, uint flags);

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool ShutdownBlockReasonQuery(IntPtr hwnd, StringBuilder? buffer, ref uint count);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int maxCount);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr process, int access, out IntPtr token);
        private const int TOKEN_ADJUST_PRIVILEGES = 0x0020, TOKEN_QUERY = 0x0008, SE_PRIVILEGE_ENABLED = 0x00000002;
        private const string SE_SHUTDOWN_NAME = "SeShutdownPrivilege";
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool LookupPrivilegeValue(string? system, string name, out long luid);
        [StructLayout(LayoutKind.Sequential)]
        private struct TOKEN_PRIVILEGES
        {
            public int PrivilegeCount;
            public LUID_AND_ATTRIBUTES Privilege;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct LUID_AND_ATTRIBUTES { public long Luid; public int Attributes; }
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TOKEN_PRIVILEGES newState, int bufferLength, IntPtr previous, IntPtr returnLength);
    }
}
