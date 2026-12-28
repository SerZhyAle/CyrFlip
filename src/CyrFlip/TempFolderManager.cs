using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace CyrFlip
{
    /// <summary>Snapshot of the current Windows user TEMP and TMP environment settings.</summary>
    internal sealed class TempFolderState
    {
        public TempFolderState(
            string? rawTemp,
            string? rawTmp,
            string expandedTemp,
            string expandedTmp,
            string effectivePath,
            string defaultExpandedPath,
            bool isDefault,
            bool hasMismatch)
        {
            RawTemp = rawTemp;
            RawTmp = rawTmp;
            ExpandedTemp = expandedTemp;
            ExpandedTmp = expandedTmp;
            EffectivePath = effectivePath;
            DefaultExpandedPath = defaultExpandedPath;
            IsDefault = isDefault;
            HasMismatch = hasMismatch;
        }

        public string? RawTemp { get; }
        public string? RawTmp { get; }
        public string ExpandedTemp { get; }
        public string ExpandedTmp { get; }
        public string EffectivePath { get; }
        public string DefaultExpandedPath { get; }
        public bool IsDefault { get; }
        public bool HasMismatch { get; }
    }

    /// <summary>Outcome of validating, changing, or resetting the Windows user TEMP folder.</summary>
    internal enum TempFolderStatus
    {
        Changed,
        Reset,
        Unchanged,
        InvalidPath,
        NetworkOrDevicePath,
        DriveRootNotAllowed,
        PathTooLong,
        DriveNotFound,
        DriveReadOnly,
        NotWritable,
        RegistryFailed,
    }

    /// <summary>Result of a path validation or apply operation on the Windows user TEMP folder.</summary>
    internal sealed class TempFolderResult
    {
        public TempFolderResult(TempFolderStatus status, string path = "")
        {
            Status = status;
            Path = path ?? "";
        }

        public TempFolderStatus Status { get; }
        public string Path { get; }
        public bool Succeeded => Status == TempFolderStatus.Changed
            || Status == TempFolderStatus.Reset
            || Status == TempFolderStatus.Unchanged;
    }

    /// <summary>Injectable seam for reading and writing HKCU\Environment and broadcasting WM_SETTINGCHANGE.</summary>
    internal interface ITempEnvironmentStore
    {
        (string? Value, RegistryValueKind Kind) ReadUserVariable(string name);
        void WriteUserVariable(string name, string value, RegistryValueKind kind);
        void DeleteUserVariable(string name);
        void SetProcessVariable(string name, string value);
        string ExpandVariables(string value);
        string GetUserProfilePath();
        void BroadcastEnvironmentChange();
    }

    /// <summary>Injectable seam for drive checks and live write probing before modifying the registry.</summary>
    internal interface ITempFolderProbe
    {
        bool DriveExists(string root);
        DriveType GetDriveType(string root);
        bool DirectoryExists(string path);
        void EnsureWritable(string path);
    }

    /// <summary>
    /// Reads, validates, updates, opens, and resets the current Windows user's <c>TEMP</c> and <c>TMP</c>
    /// environment variables under <c>HKCU\Environment</c> (ticket CYRFLP-0434). Validates the target path
    /// and verifies write access before changing the registry, leaves existing temporary files untouched,
    /// updates the current process environment, and broadcasts <c>WM_SETTINGCHANGE</c> (<c>"Environment"</c>)
    /// so newly started applications pick up the change immediately without signing out.
    /// </summary>
    internal static class TempFolderManager
    {
        internal const string EnvironmentSubKey = "Environment";
        internal const string TempVariableName = "TEMP";
        internal const string TmpVariableName = "TMP";
        internal const string DefaultRawPath = @"%USERPROFILE%\AppData\Local\Temp";
        internal const int MaxCustomPathLength = 180;
        private const string LogFileName = "temp-folder.log";
        private const uint BroadcastTimeoutMs = 5000;

        private static readonly string[] ReservedDeviceNames =
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        };

        /// <summary>Reads the current user TEMP/TMP values from HKCU\Environment.</summary>
        internal static TempFolderState ReadCurrent(ITempEnvironmentStore? store = null)
        {
            ITempEnvironmentStore env = store ?? WindowsTempEnvironmentStore.Instance;
            string defaultExpanded = NormalizeOrEmpty(ResolveDefaultExpanded(env));

            (string? rawTemp, _) = SafeRead(env, TempVariableName);
            (string? rawTmp, _) = SafeRead(env, TmpVariableName);

            string expandedTemp = ExpandAndNormalize(env, rawTemp);
            string expandedTmp = ExpandAndNormalize(env, rawTmp);

            string effective = expandedTemp.Length > 0
                ? expandedTemp
                : expandedTmp.Length > 0
                    ? expandedTmp
                    : defaultExpanded;

            bool isDefault = expandedTemp.Length > 0
                && expandedTmp.Length > 0
                && PathsEqual(expandedTemp, defaultExpanded)
                && PathsEqual(expandedTmp, defaultExpanded);

            bool hasMismatch = expandedTemp.Length > 0
                && expandedTmp.Length > 0
                && !PathsEqual(expandedTemp, expandedTmp);

            return new TempFolderState(
                rawTemp,
                rawTmp,
                expandedTemp,
                expandedTmp,
                effective,
                defaultExpanded,
                isDefault,
                hasMismatch);
        }

        /// <summary>
        /// Validates a user-selected candidate folder before touching the filesystem or registry.
        /// Rejects relative paths, UNC/device paths, bare drive roots, invalid or reserved segments,
        /// overly long paths, missing drives, and read-only/network drives.
        /// </summary>
        internal static TempFolderResult ValidatePath(string? rawPath, ITempFolderProbe? probe = null)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
                return new TempFolderResult(TempFolderStatus.InvalidPath);

            string trimmed = rawPath!.Trim();
            if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) || trimmed.StartsWith("//", StringComparison.Ordinal))
                return new TempFolderResult(TempFolderStatus.NetworkOrDevicePath);

            if (HasForbiddenChars(trimmed))
                return new TempFolderResult(TempFolderStatus.InvalidPath);

            if (trimmed.Length < 3 || !IsAsciiLetter(trimmed[0]) || trimmed[1] != ':' || (trimmed[2] != '\\' && trimmed[2] != '/'))
                return new TempFolderResult(TempFolderStatus.InvalidPath);

            if (trimmed.IndexOf(':', 2) >= 0)
                return new TempFolderResult(TempFolderStatus.InvalidPath);

            string full;
            try { full = Path.GetFullPath(trimmed); }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException || ex is SecurityException)
            {
                return new TempFolderResult(ex is PathTooLongException ? TempFolderStatus.PathTooLong : TempFolderStatus.InvalidPath);
            }

            string normalized = TrimTrailingSeparators(full);
            string? root = Path.GetPathRoot(normalized);
            if (string.IsNullOrEmpty(root))
                return new TempFolderResult(TempFolderStatus.InvalidPath);

            if (string.Equals(normalized.TrimEnd('\\'), root!.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                return new TempFolderResult(TempFolderStatus.DriveRootNotAllowed, normalized);

            if (HasInvalidSegments(normalized, root!))
                return new TempFolderResult(TempFolderStatus.InvalidPath, normalized);

            if (normalized.Length > MaxCustomPathLength)
                return new TempFolderResult(TempFolderStatus.PathTooLong, normalized);

            ITempFolderProbe fs = probe ?? WindowsTempFolderProbe.Instance;
            if (!fs.DriveExists(root!))
                return new TempFolderResult(TempFolderStatus.DriveNotFound, normalized);

            DriveType driveType = fs.GetDriveType(root!);
            if (driveType == DriveType.NoRootDirectory)
                return new TempFolderResult(TempFolderStatus.DriveNotFound, normalized);
            if (driveType == DriveType.Network)
                return new TempFolderResult(TempFolderStatus.NetworkOrDevicePath, normalized);
            if (driveType == DriveType.CDRom)
                return new TempFolderResult(TempFolderStatus.DriveReadOnly, normalized);

            return new TempFolderResult(TempFolderStatus.Changed, normalized);
        }

        /// <summary>
        /// Validates, creates/write-probes, and applies a custom TEMP/TMP folder synchronously.
        /// Choosing the standard default folder delegates to <see cref="ResetToDefault"/> so Windows'
        /// <c>REG_EXPAND_SZ</c> default value is preserved.
        /// </summary>
        internal static TempFolderResult SetFolder(
            string? rawPath,
            ITempEnvironmentStore? store = null,
            ITempFolderProbe? probe = null,
            Action<string>? log = null)
        {
            ITempEnvironmentStore env = store ?? WindowsTempEnvironmentStore.Instance;
            ITempFolderProbe fs = probe ?? WindowsTempFolderProbe.Instance;
            Action<string> writeLog = log ?? DefaultLog;

            TempFolderResult validation = ValidatePath(rawPath, fs);
            if (!validation.Succeeded)
            {
                writeLog("temp-folder: validate rejected status=" + validation.Status);
                return validation;
            }

            string target = validation.Path;
            TempFolderState current = ReadCurrent(env);
            if (PathsEqual(target, current.DefaultExpandedPath))
                return ResetToDefault(env, fs, writeLog);

            if (!current.HasMismatch
                && current.ExpandedTemp.Length > 0
                && PathsEqual(current.ExpandedTemp, target)
                && fs.DirectoryExists(target))
            {
                return new TempFolderResult(TempFolderStatus.Unchanged, target);
            }

            if (!TryEnsureWritable(fs, target, writeLog))
                return new TempFolderResult(TempFolderStatus.NotWritable, target);

            if (!TryWritePair(env, target, RegistryValueKind.String, target, writeLog))
                return new TempFolderResult(TempFolderStatus.RegistryFailed, target);

            writeLog("temp-folder: changed ok");
            return new TempFolderResult(TempFolderStatus.Changed, target);
        }

        /// <summary>Runs <see cref="SetFolder"/> on a thread-pool worker so WM_SETTINGCHANGE never stalls the UI/hook thread.</summary>
        internal static Task<TempFolderResult> SetFolderAsync(
            string? rawPath,
            ITempEnvironmentStore? store = null,
            ITempFolderProbe? probe = null,
            Action<string>? log = null)
            => Task.Run(() => SetFolder(rawPath, store, probe, log));

        /// <summary>
        /// Restores both <c>TEMP</c> and <c>TMP</c> in <c>HKCU\Environment</c> to Windows' default
        /// <c>%USERPROFILE%\AppData\Local\Temp</c> (<c>REG_EXPAND_SZ</c>).
        /// </summary>
        internal static TempFolderResult ResetToDefault(
            ITempEnvironmentStore? store = null,
            ITempFolderProbe? probe = null,
            Action<string>? log = null)
        {
            ITempEnvironmentStore env = store ?? WindowsTempEnvironmentStore.Instance;
            ITempFolderProbe fs = probe ?? WindowsTempFolderProbe.Instance;
            Action<string> writeLog = log ?? DefaultLog;

            string defaultExpanded = NormalizeOrEmpty(ResolveDefaultExpanded(env));
            if (defaultExpanded.Length == 0)
            {
                writeLog("temp-folder: reset failed empty-default");
                return new TempFolderResult(TempFolderStatus.InvalidPath);
            }

            if (!TryEnsureWritable(fs, defaultExpanded, writeLog))
                return new TempFolderResult(TempFolderStatus.NotWritable, defaultExpanded);

            if (!TryWritePair(env, DefaultRawPath, RegistryValueKind.ExpandString, defaultExpanded, writeLog))
                return new TempFolderResult(TempFolderStatus.RegistryFailed, defaultExpanded);

            writeLog("temp-folder: reset ok");
            return new TempFolderResult(TempFolderStatus.Reset, defaultExpanded);
        }

        /// <summary>Runs <see cref="ResetToDefault"/> on a thread-pool worker so WM_SETTINGCHANGE never stalls the UI/hook thread.</summary>
        internal static Task<TempFolderResult> ResetToDefaultAsync(
            ITempEnvironmentStore? store = null,
            ITempFolderProbe? probe = null,
            Action<string>? log = null)
            => Task.Run(() => ResetToDefault(store, probe, log));

        /// <summary>Opens the current effective TEMP folder in Windows Explorer (falling back to its parent if absent).</summary>
        internal static void OpenFolder(ITempEnvironmentStore? store = null)
        {
            try
            {
                string folder = ReadCurrent(store).EffectivePath;
                if (string.IsNullOrWhiteSpace(folder)) return;
                if (!Directory.Exists(folder))
                {
                    string? parent = Path.GetDirectoryName(folder.TrimEnd('\\', '/'));
                    if (!string.IsNullOrWhiteSpace(parent) && Directory.Exists(parent))
                        folder = parent!;
                }
                using (Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true })) { }
            }
            catch { /* shell refused or folder vanished: nothing this button can do */ }
        }

        internal static bool PathsEqual(string? left, string? right)
        {
            if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;
            return string.Equals(
                TrimTrailingSeparators(left!.Trim()),
                TrimTrailingSeparators(right!.Trim()),
                StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Returns the registered English localization key describing a non-success <see cref="TempFolderStatus"/>.</summary>
        internal static string ErrorKey(TempFolderStatus status)
        {
            switch (status)
            {
                case TempFolderStatus.NetworkOrDevicePath:
                    return "Network shares and device paths cannot be used for the TEMP folder. Choose a local drive.";
                case TempFolderStatus.DriveRootNotAllowed:
                    return "Choose a subfolder rather than the root of a drive (for example, D:\\Temp).";
                case TempFolderStatus.PathTooLong:
                    return "The folder path is too long for TEMP (maximum 180 characters). Choose a shorter path.";
                case TempFolderStatus.DriveReadOnly:
                case TempFolderStatus.NotWritable:
                    return "The chosen drive or folder is not writable. Choose another local folder or check folder permissions.";
                case TempFolderStatus.RegistryFailed:
                    return "Could not update Windows user TEMP and TMP in the registry. Check your account permissions and try again.";
                default:
                    return "Choose a local folder on an existing drive (for example, D:\\Temp).";
            }
        }

        private static bool TryEnsureWritable(ITempFolderProbe fs, string path, Action<string> writeLog)
        {
            try
            {
                fs.EnsureWritable(path);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is SecurityException || ex is ArgumentException)
            {
                writeLog("temp-folder: probe failed type=" + ex.GetType().Name);
                return false;
            }
        }

        private static bool TryWritePair(
            ITempEnvironmentStore env,
            string registryValue,
            RegistryValueKind registryKind,
            string expandedPath,
            Action<string> writeLog)
        {
            (string? previousTemp, RegistryValueKind previousTempKind) = SafeRead(env, TempVariableName);
            bool tempWritten = false;
            try
            {
                env.WriteUserVariable(TempVariableName, registryValue, registryKind);
                tempWritten = true;
                env.WriteUserVariable(TmpVariableName, registryValue, registryKind);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is SecurityException || ex is IOException || ex is ArgumentException)
            {
                writeLog("temp-folder: registry write failed type=" + ex.GetType().Name);
                if (tempWritten)
                {
                    try
                    {
                        if (previousTemp == null) env.DeleteUserVariable(TempVariableName);
                        else env.WriteUserVariable(TempVariableName, previousTemp, previousTempKind);
                    }
                    catch { /* best-effort rollback after partial registry failure */ }
                }
                return false;
            }

            try
            {
                env.SetProcessVariable(TempVariableName, expandedPath);
                env.SetProcessVariable(TmpVariableName, expandedPath);
            }
            catch (Exception ex) when (ex is SecurityException || ex is ArgumentException)
            {
                writeLog("temp-folder: process env update skipped type=" + ex.GetType().Name);
            }

            try { env.BroadcastEnvironmentChange(); }
            catch (Exception ex)
            {
                writeLog("temp-folder: broadcast failed type=" + ex.GetType().Name);
            }

            return true;
        }

        private static (string? Value, RegistryValueKind Kind) SafeRead(ITempEnvironmentStore env, string name)
        {
            try { return env.ReadUserVariable(name); }
            catch (Exception ex) when (ex is UnauthorizedAccessException || ex is SecurityException || ex is IOException)
            {
                return (null, RegistryValueKind.Unknown);
            }
        }

        private static string ResolveDefaultExpanded(ITempEnvironmentStore env)
        {
            string expanded = env.ExpandVariables(DefaultRawPath);
            if (!string.IsNullOrWhiteSpace(expanded) && expanded.IndexOf('%') < 0)
                return expanded;
            string profile = env.GetUserProfilePath();
            return string.IsNullOrWhiteSpace(profile) ? "" : Path.Combine(profile, "AppData", "Local", "Temp");
        }

        private static string ExpandAndNormalize(ITempEnvironmentStore env, string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string expanded = env.ExpandVariables(raw!.Trim());
            return NormalizeOrEmpty(expanded);
        }

        private static string NormalizeOrEmpty(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            string trimmed = path!.Trim();
            try { return TrimTrailingSeparators(Path.GetFullPath(trimmed)); }
            catch { return TrimTrailingSeparators(trimmed); }
        }

        private static string TrimTrailingSeparators(string path)
        {
            string trimmed = path.TrimEnd('\\', '/');
            if (trimmed.Length == 2 && IsAsciiLetter(trimmed[0]) && trimmed[1] == ':')
                return trimmed + @"\";
            return trimmed;
        }

        private static bool IsAsciiLetter(char c) => (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');

        private static bool HasForbiddenChars(string path)
        {
            char[] invalid = Path.GetInvalidPathChars();
            for (int i = 0; i < path.Length; i++)
            {
                char c = path[i];
                if (c < 0x20 || c == '%' || c == '*' || c == '?' || c == '"' || c == '<' || c == '>' || c == '|')
                    return true;
                for (int j = 0; j < invalid.Length; j++)
                    if (c == invalid[j]) return true;
            }
            return false;
        }

        private static bool HasInvalidSegments(string normalized, string root)
        {
            string rest = normalized.Substring(root.Length);
            if (rest.Length == 0) return true;
            string[] segments = rest.Split('\\');
            for (int i = 0; i < segments.Length; i++)
            {
                string seg = segments[i];
                if (seg.Length == 0) return true;
                if (seg[seg.Length - 1] == ' ' || seg[seg.Length - 1] == '.') return true;
                string stem = seg;
                int dot = stem.IndexOf('.');
                if (dot >= 0) stem = stem.Substring(0, dot);
                for (int j = 0; j < ReservedDeviceNames.Length; j++)
                    if (string.Equals(stem, ReservedDeviceNames[j], StringComparison.OrdinalIgnoreCase))
                        return true;
            }
            return false;
        }

        private static void DefaultLog(string line) => DiagnosticLog.Append(DiagnosticLog.Path(LogFileName), line);

        private sealed class WindowsTempEnvironmentStore : ITempEnvironmentStore
        {
            internal static readonly WindowsTempEnvironmentStore Instance = new WindowsTempEnvironmentStore();

            public (string? Value, RegistryValueKind Kind) ReadUserVariable(string name)
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(EnvironmentSubKey, writable: false);
                if (key == null) return (null, RegistryValueKind.Unknown);
                object? raw = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (raw == null) return (null, RegistryValueKind.Unknown);
                RegistryValueKind kind = key.GetValueKind(name);
                return (raw as string ?? Convert.ToString(raw), kind);
            }

            public void WriteUserVariable(string name, string value, RegistryValueKind kind)
            {
                using RegistryKey key = Registry.CurrentUser.CreateSubKey(EnvironmentSubKey, writable: true)
                    ?? throw new IOException("Could not open HKCU\\Environment.");
                key.SetValue(name, value, kind);
            }

            public void DeleteUserVariable(string name)
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(EnvironmentSubKey, writable: true);
                key?.DeleteValue(name, throwOnMissingValue: false);
            }

            public void SetProcessVariable(string name, string value)
                => Environment.SetEnvironmentVariable(name, value, EnvironmentVariableTarget.Process);

            public string ExpandVariables(string value) => Environment.ExpandEnvironmentVariables(value);

            public string GetUserProfilePath()
                => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            public void BroadcastEnvironmentChange()
            {
                WindowInterop.SendMessageTimeoutString(
                    WindowInterop.HWND_BROADCAST,
                    WindowInterop.WM_SETTINGCHANGE,
                    IntPtr.Zero,
                    "Environment",
                    WindowInterop.SMTO_ABORTIFHUNG,
                    BroadcastTimeoutMs,
                    out _);
            }
        }

        private sealed class WindowsTempFolderProbe : ITempFolderProbe
        {
            internal static readonly WindowsTempFolderProbe Instance = new WindowsTempFolderProbe();

            public bool DriveExists(string root) => Directory.Exists(root);

            public DriveType GetDriveType(string root)
            {
                try { return new DriveInfo(root).DriveType; }
                catch { return DriveType.Unknown; }
            }

            public bool DirectoryExists(string path) => Directory.Exists(path);

            public void EnsureWritable(string path)
            {
                Directory.CreateDirectory(path);
                string probeFile = Path.Combine(path, ".cyrflip-temp-probe-" + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    using (var stream = new FileStream(probeFile, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        stream.WriteByte(0x54);
                        stream.Flush();
                    }
                }
                finally
                {
                    try { if (File.Exists(probeFile)) File.Delete(probeFile); }
                    catch { /* probe cleanup failed after write check */ }
                }
            }
        }
    }
}
