using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CyrFlip
{
    /// <summary>Outcome of attempting to add CyrFlip to Windows Defender exclusions.</summary>
    internal enum DefenderExclusionStatus
    {
        Added,
        Cancelled,
        Failed,
        NoPaths,
    }

    /// <summary>Result of a Windows Defender exclusion request.</summary>
    internal sealed class DefenderExclusionResult
    {
        public DefenderExclusionResult(DefenderExclusionStatus status, IReadOnlyList<string> paths, string? errorDetail = null)
        {
            Status = status;
            Paths = paths ?? Array.Empty<string>();
            ErrorDetail = errorDetail;
        }

        public DefenderExclusionStatus Status { get; }
        public IReadOnlyList<string> Paths { get; }
        public string? ErrorDetail { get; }
    }

    /// <summary>Low-level process outcome returned by the injectable runner seam.</summary>
    internal sealed class DefenderProcessResult
    {
        public DefenderProcessResult(int exitCode, bool cancelled, string? errorDetail = null)
        {
            ExitCode = exitCode;
            Cancelled = cancelled;
            ErrorDetail = errorDetail;
        }

        public int ExitCode { get; }
        public bool Cancelled { get; }
        public string? ErrorDetail { get; }
    }

    /// <summary>
    /// Adds CyrFlip's own executable files to Windows Defender exclusions via an explicitly
    /// user-initiated elevated Windows PowerShell 5.1 <c>Add-MpPreference -ExclusionPath</c> call.
    /// Excludes only CyrFlip's own binaries (never the parent directory, which may be a shared
    /// portable folder such as Downloads or Desktop).
    /// </summary>
    internal static class DefenderExclusion
    {
        private const int ErrorCancelled = 1223;
        private const int DefaultTimeoutMs = 30000;
        private const int MaxErrorDetailChars = 500;
        private const string LogFileName = "defender-exclusion.log";

        /// <summary>
        /// Collects CyrFlip's own existing executable paths to exclude: the resolved running
        /// executable, the original symlink path if different, sibling <c>cyrflip.com</c>, and
        /// carried <c>filedo\filedo.exe</c> when its <c>filedo.carried</c> marker is present.
        /// </summary>
        internal static IReadOnlyList<string> CollectPaths(
            string? executablePath = null,
            Func<string, bool>? fileExists = null,
            Func<string, string?>? resolveFinalPath = null)
        {
            Func<string, bool> exists = fileExists ?? File.Exists;
            Func<string, string?> resolve = resolveFinalPath ?? ResolveFinalPath;

            string? rawExe = executablePath ?? DefaultExecutablePath();
            if (string.IsNullOrWhiteSpace(rawExe)) return Array.Empty<string>();

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new List<string>();

            void TryAdd(string? candidate)
            {
                if (string.IsNullOrWhiteSpace(candidate)) return;
                string normalized;
                try { normalized = Path.GetFullPath(candidate!.Trim()); }
                catch { return; }
                if (!IsSafePath(normalized)) return;
                if (!exists(normalized)) return;
                if (seen.Add(normalized)) result.Add(normalized);
            }

            string? resolvedExe = null;
            try { resolvedExe = resolve(rawExe!); }
            catch { resolvedExe = null; }

            if (!string.IsNullOrWhiteSpace(resolvedExe))
                TryAdd(resolvedExe);
            TryAdd(rawExe);

            string? primary = result.Count > 0 ? result[0] : null;
            if (!string.IsNullOrEmpty(primary))
            {
                string? dir = Path.GetDirectoryName(primary);
                if (!string.IsNullOrEmpty(dir))
                {
                    TryAdd(Path.Combine(dir!, "cyrflip.com"));

                    string carriedDir = Path.Combine(dir!, "filedo");
                    string carriedMarker = Path.Combine(carriedDir, "filedo.carried");
                    string carriedExe = Path.Combine(carriedDir, "filedo.exe");
                    if (exists(carriedMarker))
                        TryAdd(carriedExe);
                }
            }

            return result;
        }

        /// <summary>Builds the PowerShell script that invokes <c>Add-MpPreference -ExclusionPath</c>.</summary>
        internal static string BuildPowerShellScript(IReadOnlyList<string> paths, string? errorFilePath = null)
        {
            if (paths == null || paths.Count == 0)
                throw new ArgumentException("At least one path is required.", nameof(paths));

            var quotedPaths = new string[paths.Count];
            for (int i = 0; i < paths.Count; i++)
            {
                string p = paths[i];
                if (!IsSafePath(p))
                    throw new ArgumentException("Path must be a rooted file path without control characters.", nameof(paths));
                quotedPaths[i] = QuotePowerShellLiteral(p);
            }

            var sb = new StringBuilder();
            sb.Append("$ErrorActionPreference = 'Stop'\n");
            sb.Append("try {\n");
            sb.Append("    Add-MpPreference -ExclusionPath @(");
            sb.Append(string.Join(", ", quotedPaths));
            sb.Append(")\n");
            sb.Append("} catch {\n");
            if (!string.IsNullOrWhiteSpace(errorFilePath))
            {
                if (!IsSafePath(errorFilePath!))
                    throw new ArgumentException("Error file path must be a rooted file path without control characters.", nameof(errorFilePath));
                string quotedErr = QuotePowerShellLiteral(errorFilePath!);
                sb.Append("    try { [System.IO.File]::WriteAllText(");
                sb.Append(quotedErr);
                sb.Append(", $_.ToString(), [System.Text.Encoding]::UTF8) } catch { }\n");
            }
            sb.Append("    exit 1\n");
            sb.Append("}\n");
            return sb.ToString();
        }

        /// <summary>Encodes a PowerShell script as UTF-16LE Base64 for <c>-EncodedCommand</c>.</summary>
        internal static string EncodeCommand(string script)
        {
            if (script == null) throw new ArgumentNullException(nameof(script));
            return Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        }

        /// <summary>Resolves Windows PowerShell 5.1 under System32 to avoid PATH hijacking.</summary>
        internal static string ResolvePowerShellPath(Func<string, bool>? fileExists = null)
        {
            Func<string, bool> exists = fileExists ?? File.Exists;
            string systemDir = Environment.GetFolderPath(Environment.SpecialFolder.System);
            if (!string.IsNullOrEmpty(systemDir))
            {
                string candidate = Path.Combine(systemDir, "WindowsPowerShell", "v1.0", "powershell.exe");
                if (exists(candidate)) return candidate;
            }
            return "powershell.exe";
        }

        /// <summary>Builds an elevated <see cref="ProcessStartInfo"/> running the encoded Defender command.</summary>
        internal static ProcessStartInfo BuildStartInfo(
            IReadOnlyList<string> paths,
            string? errorFilePath = null,
            Func<string, bool>? fileExists = null)
        {
            string script = BuildPowerShellScript(paths, errorFilePath);
            string encoded = EncodeCommand(script);
            return new ProcessStartInfo
            {
                FileName = ResolvePowerShellPath(fileExists),
                Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded,
                Verb = "runas",
                UseShellExecute = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                CreateNoWindow = true,
            };
        }

        /// <summary>Runs the elevated Defender exclusion request asynchronously off the UI thread.</summary>
        internal static Task<DefenderExclusionResult> AddAsync(
            IReadOnlyList<string> paths,
            Func<ProcessStartInfo, DefenderProcessResult>? runner = null,
            Action<string>? log = null)
            => Task.Run(() => Add(paths, runner, log));

        /// <summary>Runs the elevated Defender exclusion request synchronously (call from a worker thread).</summary>
        internal static DefenderExclusionResult Add(
            IReadOnlyList<string> paths,
            Func<ProcessStartInfo, DefenderProcessResult>? runner = null,
            Action<string>? log = null)
        {
            Action<string> writeLog = log ?? LogDiagnostic;
            if (paths == null || paths.Count == 0)
            {
                writeLog("status=no-paths count=0");
                return new DefenderExclusionResult(DefenderExclusionStatus.NoPaths, Array.Empty<string>());
            }

            string? errorFile = null;
            try
            {
                if (runner == null)
                    errorFile = Path.Combine(Path.GetTempPath(), "cyrflip-defender-" + Guid.NewGuid().ToString("N") + ".txt");

                ProcessStartInfo psi = BuildStartInfo(paths, errorFile);
                DefenderProcessResult proc = (runner ?? RunElevatedProcess)(psi);
                if (proc.Cancelled)
                {
                    writeLog($"status=cancelled count={paths.Count}");
                    return new DefenderExclusionResult(DefenderExclusionStatus.Cancelled, paths);
                }

                if (proc.ExitCode == 0)
                {
                    writeLog($"status=added count={paths.Count} exit=0");
                    return new DefenderExclusionResult(DefenderExclusionStatus.Added, paths);
                }

                string? detail = proc.ErrorDetail;
                if (string.IsNullOrWhiteSpace(detail) && errorFile != null)
                    detail = ReadErrorFile(errorFile);

                writeLog($"status=failed count={paths.Count} exit={proc.ExitCode}");
                return new DefenderExclusionResult(DefenderExclusionStatus.Failed, paths, detail);
            }
            catch (Exception ex)
            {
                writeLog($"status=failed count={paths.Count} exception={ex.GetType().Name}");
                return new DefenderExclusionResult(DefenderExclusionStatus.Failed, paths);
            }
            finally
            {
                if (errorFile != null)
                {
                    try { if (File.Exists(errorFile)) File.Delete(errorFile); }
                    catch { /* best-effort temp cleanup */ }
                }
            }
        }

        internal static bool IsSafePath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            string p = path!;
            for (int i = 0; i < p.Length; i++)
            {
                char c = p[i];
                if (c == '\0' || c == '\r' || c == '\n') return false;
            }
            try { return Path.IsPathRooted(p); }
            catch { return false; }
        }

        private static string QuotePowerShellLiteral(string value)
            => "'" + value.Replace("'", "''") + "'";

        private static string? DefaultExecutablePath()
        {
#if !NETFRAMEWORK
            if (!string.IsNullOrWhiteSpace(Environment.ProcessPath))
                return Environment.ProcessPath;
#endif
            return Application.ExecutablePath;
        }

        private static string? ResolveFinalPath(string path)
        {
#if !NETFRAMEWORK
            try
            {
                FileSystemInfo? target = new FileInfo(path).ResolveLinkTarget(returnFinalTarget: true);
                return target?.FullName ?? path;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException)
            {
                return path;
            }
#else
            return path;
#endif
        }

        private static DefenderProcessResult RunElevatedProcess(ProcessStartInfo psi)
        {
            try
            {
                using Process? process = Process.Start(psi);
                if (process == null)
                    return new DefenderProcessResult(-1, cancelled: false, errorDetail: null);
                if (!process.WaitForExit(DefaultTimeoutMs))
                {
                    try { process.Kill(); }
                    catch { /* already exited or unelevated kill refused; timeout result is returned */ }
                    return new DefenderProcessResult(-1, cancelled: false, errorDetail: null);
                }
                return new DefenderProcessResult(process.ExitCode, cancelled: false, errorDetail: null);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
            {
                return new DefenderProcessResult(ErrorCancelled, cancelled: true, errorDetail: null);
            }
        }

        private static string? ReadErrorFile(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                string text = File.ReadAllText(path, Encoding.UTF8).Trim();
                if (text.Length == 0) return null;
                if (text.Length > MaxErrorDetailChars)
                    text = text.Substring(0, MaxErrorDetailChars).TrimEnd();
                return text;
            }
            catch
            {
                return null;
            }
        }

        private static void LogDiagnostic(string message)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + message;
            DiagnosticLog.Append(DiagnosticLog.Path(LogFileName), line);
        }
    }
}
