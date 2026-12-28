#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Win32;
using Sza.FileEngineKit;

namespace CyrFlip.Modern.Host
{
    /// <summary>
    /// Finds an installed FileDO the way SIBLING-INVOCATION rule 2 orders it (CYRFLP-0255): the install record, the
    /// installer's <c>Applications\filedo.exe</c> command, then PATH and WinGet Links. CyrFlip offers no path setting.
    /// CyrFlip's own carried copy is used when no installed one is at least as new (WINDOWS-FILE-ENGINE rule 4).
    /// Of several copies the highest <c>cliVersion</c> answering <c>commands --json</c> wins. It only reads (rule 5),
    /// and starts a process only to compare two or more copies, once per file and file time (rule 4). The calls,
    /// events and verdicts of a run are the scheduled kit's; this class only says where <c>filedo.exe</c> is.
    /// </summary>
    internal sealed class FileDoFinder
    {
        internal const string ProductId = "SerZhyAle.FileDO";
        internal const string CliExe = "filedo.exe";
        internal const string RecordKeyPath = WindowsSiblingRecordStore.RecordRoot + @"\" + ProductId;
        internal const string ApplicationsKeyPath = @"Software\Classes\Applications\" + CliExe + @"\shell\open\command";
        internal const string SubfolderName = "filedo";
        internal const string CarriedMarkerName = "filedo.carried";
        internal const string DisableEnvVar = "CYRFLIP_FILEDO_DISABLE";
        internal const string ExeOverrideEnvVar = "CYRFLIP_FILEDO_EXE";
        private const int ProbeTimeoutMs = 3000;

        private readonly Func<IRuntimeRegistryKey> _user;
        private readonly Func<IRuntimeRegistryKey> _machine;
        private readonly Func<IEnumerable<string>> _pathDirectories;
        private readonly Func<string, bool> _fileExists;
        private readonly Func<string, DateTime> _fileTime;
        private readonly Func<string, string?> _probeCliVersion;
        private readonly Func<string?> _carriedExe;
        private readonly ISiblingRecordStore _recordStore;
        private readonly object _sync = new object();
        private readonly Dictionary<string, (DateTime Time, Version? Version)> _versions =
            new Dictionary<string, (DateTime, Version?)>(StringComparer.OrdinalIgnoreCase);

        internal FileDoFinder(Func<IRuntimeRegistryKey> user, Func<IRuntimeRegistryKey> machine,
            Func<IEnumerable<string>> pathDirectories, Func<string, bool> fileExists,
            Func<string, DateTime> fileTime, Func<string, string?> probeCliVersion,
            Func<string?>? carriedExe = null,
            ISiblingRecordStore? recordStore = null)
        {
            _user = user;
            _machine = machine;
            _pathDirectories = pathDirectories;
            _fileExists = fileExists;
            _fileTime = fileTime;
            _probeCliVersion = probeCliVersion;
            _carriedExe = carriedExe ?? (() => null);
            _recordStore = recordStore ?? new WindowsSiblingRecordStore();
        }

        /// <summary>The finder over this PC, shared by the scheduled host and the settings page.</summary>
        internal static FileDoFinder Shared { get; } = new FileDoFinder(
            () => RuntimeRegistry.User, () => RuntimeRegistry.Machine,
            MachinePathDirectories, File.Exists, File.GetLastWriteTimeUtc, ProbeCliVersion,
            ResolveCarriedExe,
            new WindowsSiblingRecordStore());

        /// <summary>True when CyrFlip's carried copy or any installed copy exists. Never starts a process.</summary>
        internal bool Installed => ResolveOwnCarried() != null || Candidates().Count > 0;

        /// <summary>The copy to start, "" when none exists.</summary>
        internal string Find()
        {
            List<string> found = Ordered();
            return found.Count == 0 ? "" : found[0];
        }

        /// <summary>The folders for the kit's host seam, most preferred first.</summary>
        internal IReadOnlyList<string> SearchPlaces()
            => Ordered().ConvertAll(exe => Path.GetDirectoryName(exe)!);

        /// <summary>
        /// Every usable copy, most preferred first (WINDOWS-FILE-ENGINE rule 4): the newest installed one, unless
        /// CyrFlip's carried copy is newer or the installed one does not answer. A copy named by the test switch
        /// always comes first.
        /// </summary>
        private List<string> Ordered()
        {
            List<string> found = Candidates();
            int winner = Winner(found);
            if (winner > 0)
            {
                string first = found[winner];
                found.RemoveAt(winner);
                found.Insert(0, first);
            }

            string? carried = ResolveOwnCarried();
            if (carried == null) return found;
            found.RemoveAll(exe => string.Equals(exe, carried, StringComparison.OrdinalIgnoreCase));
            bool pinned = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ExeOverrideEnvVar));
            Version? installed = pinned || found.Count == 0 ? null : VersionOf(found[0]);
            bool installedFirst = installed != null && !(VersionOf(carried) > installed);
            found.Insert(installedFirst ? 1 : 0, carried);
            return found;
        }

        private string? ResolveOwnCarried()
        {
            string? path = _carriedExe();
            return path != null && IsExisting(path) ? path : null;
        }

        /// <summary>Resolves the real folder of this executable, following any winget portable symlink first.</summary>
        internal static string ResolveRealAppDirectory()
        {
            try
            {
                string? processPath = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(processPath) && File.Exists(processPath))
                {
                    FileSystemInfo? target = new FileInfo(processPath).ResolveLinkTarget(returnFinalTarget: true);
                    string realPath = target?.FullName ?? processPath;
                    string? dir = Path.GetDirectoryName(realPath);
                    if (!string.IsNullOrEmpty(dir)) return dir;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException)
            {
                // Fall back to AppContext.BaseDirectory below.
            }
            return AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        /// <summary>The absolute path of the carried <c>filedo.exe</c> (or of the one the test switch names), <c>null</c> when absent or disabled.</summary>
        internal static string? ResolveCarriedExe()
        {
            string? disabled = Environment.GetEnvironmentVariable(DisableEnvVar);
            if (string.Equals(disabled, "1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(disabled, "true", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            string? overridden = Environment.GetEnvironmentVariable(ExeOverrideEnvVar);
            if (!string.IsNullOrWhiteSpace(overridden))
            {
                string fullOverride = Path.GetFullPath(overridden.Trim());
                return File.Exists(fullOverride) ? fullOverride : null;
            }

            string candidate = Path.Combine(ResolveRealAppDirectory(), SubfolderName, CliExe);
            return File.Exists(candidate) ? candidate : null;
        }

        /// <summary>True when a sibling <c>filedo.carried</c> marker sits beside <paramref name="exePath"/> (SIBLING-INVOCATION 0.3 rule 7).</summary>
        internal static bool HasCarriedMarker(string exePath, Func<string, bool>? fileExists = null)
        {
            if (string.IsNullOrWhiteSpace(exePath)) return false;
            string? dir = Path.GetDirectoryName(exePath);
            if (string.IsNullOrEmpty(dir)) return false;
            Func<string, bool> exists = fileExists ?? File.Exists;
            return exists(Path.Combine(dir, CarriedMarkerName));
        }

        /// <summary>Every existing installed copy, absolute and distinct, in the order of SIBLING-INVOCATION rule 2.
        /// External copies marked with <c>filedo.carried</c> are private to another host and skipped (rule 7).</summary>
        private List<string> Candidates()
        {
            var found = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Rule 1 + rule 7: a record whose Exe does not exist or has a .carried sibling is stale and says nothing.
            // The record may name another of FileDO's programs; the kit drives the command-line one beside it.
            string recorded = _recordStore.Read(ProductId)?.Exe ?? "";
            if (IsExisting(recorded) && !HasCarriedMarker(recorded, _fileExists))
                AddFrom(Path.GetDirectoryName(recorded), found, seen);

            foreach (Func<IRuntimeRegistryKey> root in new[] { _user, _machine })
            {
                string command = CommandExe(ReadString(root, ApplicationsKeyPath, ""));
                if (IsExisting(command)
                    && string.Equals(Path.GetFileName(command), CliExe, StringComparison.OrdinalIgnoreCase)
                    && !HasCarriedMarker(command, _fileExists))
                    AddFrom(Path.GetDirectoryName(command), found, seen);
            }

            foreach (string directory in _pathDirectories()) AddFrom(directory, found, seen);
            return found;
        }

        private bool IsExisting(string path)
            => path.Length > 0 && Path.IsPathFullyQualified(path) && _fileExists(path);

        private void AddFrom(string? directory, List<string> found, HashSet<string> seen)
        {
            string trimmed = (directory ?? "").Trim().Trim('"');
            if (trimmed.Length == 0 || !Path.IsPathFullyQualified(trimmed)) return;
            string exe = Path.Combine(trimmed, CliExe);
            if (_fileExists(exe) && !HasCarriedMarker(exe, _fileExists) && seen.Add(exe))
                found.Add(exe);
        }

        private int Winner(List<string> found)
        {
            if (found.Count < 2) return 0;
            int winner = 0;
            Version? best = null;
            for (int i = 0; i < found.Count; i++)
            {
                Version? version = VersionOf(found[i]);
                // Ties and copies that do not answer keep the order of rule 2.
                if (version == null || (best != null && version <= best)) continue;
                best = version;
                winner = i;
            }
            return winner;
        }

        private Version? VersionOf(string exe)
        {
            lock (_sync)
            {
                DateTime time;
                try { time = _fileTime(exe); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return null; }
                if (_versions.TryGetValue(exe, out var cached) && cached.Time == time) return cached.Version;

                Version? version = Version.TryParse(_probeCliVersion(exe), out Version? parsed) ? parsed : null;
                _versions[exe] = (time, version);
                return version;
            }
        }

        private static string ReadString(Func<IRuntimeRegistryKey> root, string path, string name)
        {
            try
            {
                using IRuntimeRegistryKey? key = root().OpenSubKey(path);
                return key?.GetValue(name) as string ?? "";
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException)
            {
                return ""; // an unreadable key is the same as an absent one: the later steps still apply
            }
        }

        /// <summary>The program of a shell <c>open\command</c> line: the quoted head, or everything up to ".exe".</summary>
        private static string CommandExe(string command)
        {
            string line = command.Trim();
            if (line.Length == 0) return "";
            if (line[0] == '"')
            {
                int end = line.IndexOf('"', 1);
                return end < 0 ? "" : line.Substring(1, end - 1);
            }
            int exe = line.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            return exe < 0 ? "" : line.Substring(0, exe + 4);
        }

        /// <summary>This process's PATH, then the user's and the machine's as stored now (an install made while CyrFlip
        /// runs changes only those), then the two WinGet Links folders.</summary>
        private static IEnumerable<string> MachinePathDirectories()
        {
            foreach (EnvironmentVariableTarget target in new[]
                { EnvironmentVariableTarget.Process, EnvironmentVariableTarget.User, EnvironmentVariableTarget.Machine })
            {
                string path;
                try { path = Environment.GetEnvironmentVariable("PATH", target) ?? ""; }
                catch (SecurityException) { continue; }
                foreach (string directory in path.Split(';', StringSplitOptions.RemoveEmptyEntries)) yield return directory;
            }
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links");
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WinGet", "Links");
        }

        /// <summary><c>filedo.exe commands --json</c>'s <c>cliVersion</c>; null when the copy does not answer in time.</summary>
        private static string? ProbeCliVersion(string exe)
        {
            try
            {
                var start = new ProcessStartInfo(exe)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardInput = true,
                };
                start.ArgumentList.Add("commands");
                start.ArgumentList.Add("--json");
                using Process? process = Process.Start(start);
                if (process == null) return null;
                process.StandardInput.Close();
                Task<string> output = process.StandardOutput.ReadToEndAsync();
                if (!process.WaitForExit(ProbeTimeoutMs) || !output.Wait(ProbeTimeoutMs))
                {
                    process.Kill(entireProcessTree: true);
                    return null;
                }
                using JsonDocument manifest = JsonDocument.Parse(output.Result);
                return manifest.RootElement.ValueKind == JsonValueKind.Object
                    && manifest.RootElement.TryGetProperty("cliVersion", out JsonElement version)
                    && version.ValueKind == JsonValueKind.String ? version.GetString() : null;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException
                || ex is IOException || ex is JsonException || ex is AggregateException)
            {
                return null;
            }
        }
    }
}
#endif
