#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Sza.ScheduledKit;

namespace CyrFlip.Modern.Host
{
    /// <summary>
    /// CyrFlip's side of the scheduled kit's host seam (CYRFLP-0253, SCHEDULED-OPERATIONS 0.2). The library names no
    /// type of this program; what it needs comes through here. Installed once at startup, before any session exists.
    /// The callbacks <see cref="TrayStateChanged"/> and <see cref="NotifyError"/> may arrive on a worker thread: they
    /// only hand the value to the delegates the context gives, which post to the UI thread and return.
    /// </summary>
    internal sealed class CyrFlipScheduledHost : DefaultScheduledKitHost
    {
        /// <summary>The stable product id of the election and change marks (SIBLING-INVOCATION rule 1).</summary>
        internal const string ProductId = "SerZhyAle.CyrFlip";
        /// <summary>The kit's own named settings, under CyrFlip's hive and apart from <c>AppConfig</c>'s values.</summary>
        internal const string SettingsKeyPath = @"Software\CyrFlip\Scheduled";
        /// <summary>FMS_Win's shared registry coordinates for SFTP/SMB resources (CYRFLP-0256); engine settings stay on <see cref="SettingsKeyPath"/> and the default pair.</summary>
        internal const string SharedResourceApplication = "SZA";
        internal const string SharedResourceSection = "FastMediaSorter";
        internal const string LogFileName = "scheduled.log";
        private const string AppSettingsKeyPath = @"Software\CyrFlip";
        private const int KeyRead = 0x20019;
        private const int KeyWrite = 0x20006;

        [DllImport("advapi32.dll", ExactSpelling = true)]
        private static extern int RegOpenCurrentUser(int samDesired, out SafeRegistryHandle phkResult);

        private static RegistryKey? OpenServiceUserHive(bool writable)
        {
            SafeRegistryHandle? handle = null;
            int result = RegOpenCurrentUser(writable ? KeyRead | KeyWrite : KeyRead, out handle);
            if (result != 0 || handle == null || handle.IsInvalid)
            {
                handle?.Dispose();
                return null;
            }
            return RegistryKey.FromHandle(handle);
        }

        internal static bool ReadWorkerEnabledForService()
        {
            try
            {
                object? raw;
                if (ScheduledServiceRuntime.IsServiceProcess)
                {
                    using RegistryKey? hive = OpenServiceUserHive(writable: false);
                    using RegistryKey? key = hive?.OpenSubKey(AppSettingsKeyPath);
                    raw = key?.GetValue("ScheduledWorkerEnabled");
                }
                else
                {
                    using IRuntimeRegistryKey? key = RuntimeRegistry.User.OpenSubKey(AppSettingsKeyPath);
                    raw = key?.GetValue("ScheduledWorkerEnabled");
                }
                return raw is int i
                    ? i != 0
                    : (raw != null && int.TryParse(raw.ToString(), out int parsed) && parsed != 0);
            }
            catch
            {
                return false;
            }
        }

        private readonly Func<bool> _workerEnabled;
        private readonly Func<string?> _uiLanguage;
        private readonly Action<ScheduledTrayState> _trayState;
        private readonly Action<string> _error;
        private readonly FileDoFinder _fileDo;

        internal CyrFlipScheduledHost(Func<bool> workerEnabled, Func<string?> uiLanguage,
            Action<ScheduledTrayState> trayState, Action<string> error, FileDoFinder? fileDo = null)
        {
            _fileDo = fileDo ?? FileDoFinder.Shared;
            _workerEnabled = workerEnabled;
            _uiLanguage = uiLanguage;
            _trayState = trayState;
            _error = error;
        }

        public override void Log(string line)
        {
            try { DiagnosticLog.Append(DiagnosticLog.Path(LogFileName), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + line); }
            catch { /* a log line never takes the scheduler down */ }
        }

        public override string UiLanguage => Localization.CodeOf(_uiLanguage());

        public override string? ReadSetting(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (ScheduledServiceRuntime.IsServiceProcess)
            {
                using RegistryKey? hive = OpenServiceUserHive(writable: false);
                using RegistryKey? key = hive?.OpenSubKey(SettingsKeyPath);
                return key?.GetValue(name) as string;
            }
            using (IRuntimeRegistryKey? key = RuntimeRegistry.User.OpenSubKey(SettingsKeyPath))
                return key?.GetValue(name) as string;
        }

        public override void WriteSetting(string name, string value)
        {
            if (string.IsNullOrEmpty(name)) return;
            if (ScheduledServiceRuntime.IsServiceProcess)
            {
                using RegistryKey? hive = OpenServiceUserHive(writable: true);
                using RegistryKey? key = hive?.CreateSubKey(SettingsKeyPath);
                key?.SetValue(name, value ?? "", RegistryValueKind.String);
                return;
            }
            using IRuntimeRegistryKey key2 = RuntimeRegistry.User.CreateSubKey(SettingsKeyPath);
            key2.SetValue(name, value ?? "", RegistryValueKind.String);
        }

        public override string ProductName => "CyrFlip";

        public override string ResourceRegistryApplication => SharedResourceApplication;

        public override string ResourceRegistrySection => SharedResourceSection;

        public override void TrayStateChanged(ScheduledTrayState state) => _trayState(state);

        public override void NotifyError(string title, string text)
        {
            if (!string.IsNullOrWhiteSpace(text)) _error(text);
        }

        /// <summary>
        /// Every scheduled feature follows the one switch <c>ScheduledWorkerEnabled</c>: off, the session never
        /// starts and reads nothing (C15). The exchange side (Drive, remote schedule) is not offered here yet.
        /// </summary>
        public override bool FeatureOffered(string feature)
        {
            switch ((feature ?? "").ToLowerInvariant())
            {
                case "scheduled":
                case "backup":
                case "fill":
                    return _workerEnabled();
                default:
                    return false;
            }
        }

        /// <summary>Where FileDO is (CYRFLP-0255, <see cref="FileDoFinder"/>). Off, FileDO is not looked for at all.</summary>
        public override IReadOnlyList<string> FileDoSearchPlaces()
            => _workerEnabled() ? _fileDo.SearchPlaces() : Array.Empty<string>();

        public override bool AutostartEnabled
        {
            get
            {
                try { return Autostart.IsEnabled; }
                catch { return false; }
            }
        }
    }
}
#endif
