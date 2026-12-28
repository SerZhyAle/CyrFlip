#if !NETFRAMEWORK
using System;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading;
using Sza.FileEngineKit;

namespace CyrFlip.Modern.Host
{
    /// <summary>
    /// CyrFlip's bulk file tasks over the shared FileDO client (<c>WINDOWS-FILE-ENGINE</c> 0.1, CYRFLP-0581). The kit
    /// finds <c>filedo.exe</c> (an installed copy first, then CyrFlip's carried one), reads its manifest, isolates its
    /// state and history and judges the answer; this class only names the operations and turns the outcome into what
    /// the callers already understand.
    ///
    /// <para><c>true</c> - FileDO did it. <c>false</c> - the engine is missing, blocked or did not answer, so the
    /// caller does it in process. An exception - FileDO answered and the operation itself failed (file in use, disk
    /// full, access denied); it is never tried a second time (rule 16), and its type and <c>HResult</c> are the ones
    /// .NET would have thrown, so <see cref="FailureCause"/> words it.</para>
    ///
    /// <para>One process per call and no resident session (rule 8): these tasks are rare, and a tray program should
    /// not keep a second process alive for them.</para>
    /// </summary>
    internal sealed class FileEngineOps : ICarriedFileOperations
    {
        internal const string AppEnvPrefix = "CYRFLIP";
        internal const string LogFileName = "filedo-ops.log";
        internal const int HrFileExists = unchecked((int)0x80070050);
        internal const int HrSharingViolation = unchecked((int)0x80070020);
        internal const int HrDiskFull = unchecked((int)0x80070070);

        private const int StopGraceMs = 1000;
        private const long SlowestBytesPerSecond = 5L * 1024 * 1024;
        private static readonly TimeSpan DefaultBaseBudget = TimeSpan.FromSeconds(30);

        private readonly FileEngineClient _client;
        private readonly FileEngineDiscoveryOptions _discovery;
        private readonly Func<string> _stateDir;
        private readonly Func<bool> _folderProtectionOn;
        private readonly Action<string> _log;
        private readonly TimeSpan _baseBudget;

        internal static FileEngineOps Shared { get; } = new FileEngineOps(
            null, null, () => Path.Combine(DataFolder.Current, "filedo-state"), ControlledFolderAccessOn, LogDiagnostic);

        internal FileEngineOps(IFileEngineDiscoveryEnvironment? environment, IFileEngineProcessTransport? transport,
            Func<string> stateDir, Func<bool> folderProtectionOn, Action<string> log, TimeSpan? baseBudget = null)
        {
            _discovery = new FileEngineDiscoveryOptions { AppEnvPrefix = AppEnvPrefix, MinCliVersion = "1.0" };
            _client = new FileEngineClient(
                new FileEngineClientOptions { DiscoveryOptions = _discovery, PreferTierB = false },
                new FileEngineDiscovery(environment), transport);
            _stateDir = stateDir;
            _folderProtectionOn = folderProtectionOn;
            _log = log;
            _baseBudget = baseBudget ?? DefaultBaseBudget;
        }

        public bool IsAvailable => _client.Discovery.Resolve(_discovery).Resolved;

        public bool TryCopyFile(string sourcePath, string destinationPath, bool overwrite)
        {
            string src = Path.GetFullPath(sourcePath);
            string dst = Path.GetFullPath(destinationPath);
            if (!CanWrite(src, dst, overwrite)) return false;

            bool existed = File.Exists(dst);
            FileEngineExecutionResult? result = Run("copy", new[] { src, dst },
                overwrite ? new[] { "--replace", "--permanent" } : new[] { "--permanent" },
                BudgetFor(src), finished: () => !existed && File.Exists(dst));
            if (result == null) return false;
            // A target of the same size and time counts as "already there": answered Done, nothing written.
            return !result.Succeeded || result.Counts.CopiedFiles + result.Counts.ReplacedFiles > 0;
        }

        public bool TryMoveFile(string sourcePath, string destinationPath, bool overwrite)
        {
            string src = Path.GetFullPath(sourcePath);
            string dst = Path.GetFullPath(destinationPath);
            if (!CanWrite(src, dst, overwrite)) return false;

            return Run("move", new[] { src, dst },
                overwrite ? new[] { "--replace", "--yes", "--permanent" } : new[] { "--yes", "--permanent" },
                BudgetFor(src), finished: () => File.Exists(dst) && !File.Exists(src)) != null;
        }

        public bool TryDeleteFile(string path)
        {
            string full = Path.GetFullPath(path);
            if (!Directory.Exists(Path.GetDirectoryName(full))) return false;
            if (!File.Exists(full)) return true;
            return Run("delete", new[] { full }, new[] { "--yes", "--permanent" }, _baseBudget,
                finished: () => !File.Exists(full)) != null;
        }

        public bool TryDeleteDirectory(string path, bool recursive)
        {
            string full = Path.GetFullPath(path);
            if (!Directory.Exists(full)) return false;
            return Run("delete", new[] { full },
                recursive ? new[] { "--yes", "--permanent" } : new[] { "--yes", "--permanent", "--empty-only" },
                _baseBudget, finished: () => !Directory.Exists(full)) != null;
        }

        public bool TryCreateZipFromDirectory(string sourceDirectory, string archivePath)
        {
            string source = Path.GetFullPath(sourceDirectory);
            string archive = Path.GetFullPath(archivePath);
            string? parent = Path.GetDirectoryName(archive);
            if (!Directory.Exists(source) || string.IsNullOrEmpty(parent)) return false;
            Directory.CreateDirectory(parent);

            if (!File.Exists(archive)) return Pack(source, archive);

            // FileDO never packs over an existing file: pack beside it, then swap.
            string fresh = Path.Combine(parent, ".cyrflip-archive-" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                if (!Pack(source, fresh)) return false;
                File.Move(fresh, archive, overwrite: true);
                return true;
            }
            finally
            {
                try { File.Delete(fresh); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    _log("archive temp cleanup failed " + ex.GetType().Name);
                }
            }
        }

        private bool Pack(string source, string archive)
            => Run("archive", new[] { source, "to", archive }, Array.Empty<string>(), _baseBudget,
                finished: () => File.Exists(archive)) != null;

        /// <summary>A missing source or folder and a taken name are .NET's own exceptions: the in-process call throws them.</summary>
        private static bool CanWrite(string src, string dst, bool overwrite)
            => File.Exists(src) && Directory.Exists(Path.GetDirectoryName(dst)) && (overwrite || !File.Exists(dst));

        private TimeSpan BudgetFor(string src)
            => _baseBudget + TimeSpan.FromSeconds(new FileInfo(src).Length / SlowestBytesPerSecond);

        /// <summary>
        /// The answer of a run that settled the operation, or null when the caller has to do it in process. After the
        /// time limit <paramref name="finished"/> tells a run that ended just too late from one that did nothing:
        /// FileDO publishes a file whole or not at all, so either answer is safe.
        /// </summary>
        private FileEngineExecutionResult? Run(string verb, string[] operands, string[] options, TimeSpan budget, Func<bool> finished)
        {
            using var limit = new CancellationTokenSource(budget);
            FileEngineExecutionResult result = _client.Run(new FileEngineRunOptions
            {
                OperationName = verb,
                Arguments = new[] { verb }.Concat(operands).Concat(options).ToArray(),
                RequiredOptions = options,
                Isolation = new FileEngineIsolationOptions { ProductName = "CyrFlip", StateDirectory = _stateDir() },
                StopGraceMs = StopGraceMs,
            }, cancellationToken: limit.Token, isMutatingOperation: true);
            if (result.Succeeded) return result;

            _log(result.FormatSafeDiagnosticLog() + " token=" + result.DiagnosticToken);
            if (limit.IsCancellationRequested) return finished() ? result : null;
            if (result.ShouldFallback || IsEngineRefusal(result)) return null;
            throw Failure(result);
        }

        /// <summary>
        /// Refusals that say something about the engine, not about the operation. A bad argument is a call this copy
        /// does not take. Under Controlled Folder Access Windows may allow CyrFlip and not <c>filedo.exe</c>, and
        /// denies it with "access denied" or "not found" (rule 17); without that protection both are real failures.
        /// </summary>
        private bool IsEngineRefusal(FileEngineExecutionResult result)
            => result.OutcomeKind == FileEngineOutcomeKind.BadArgument
                || ((result.OutcomeKind == FileEngineOutcomeKind.AccessDenied
                     || result.OutcomeKind == FileEngineOutcomeKind.TargetMissing) && _folderProtectionOn());

        /// <summary>The exception .NET throws for the same failure. The text is a token: people read <see cref="FailureCause"/>.</summary>
        private static Exception Failure(FileEngineExecutionResult result)
        {
            string token = "file-engine:" + result.OutcomeKind;
            if (result.Counts.KeptFiles > 0) return new IOException(token, HrFileExists);
            switch (result.OutcomeKind)
            {
                case FileEngineOutcomeKind.AccessDenied: return new UnauthorizedAccessException(token);
                case FileEngineOutcomeKind.TargetMissing: return new FileNotFoundException(token);
                case FileEngineOutcomeKind.VolumeFull: return new IOException(token, HrDiskFull);
                case FileEngineOutcomeKind.AlreadyExists: return new IOException(token, HrFileExists);
                case FileEngineOutcomeKind.FileInUse:
                case FileEngineOutcomeKind.ContainerBusy: return new IOException(token, HrSharingViolation);
                default: return new IOException(token);
            }
        }

        private static bool ControlledFolderAccessOn()
        {
            const string tail = @"Microsoft\Windows Defender\Windows Defender Exploit Guard\Controlled Folder Access";
            foreach (string root in new[] { @"SOFTWARE\Policies\", @"SOFTWARE\" })
            {
                try
                {
                    using IRuntimeRegistryKey? key = RuntimeRegistry.Machine.OpenSubKey(root + tail);
                    // 1 blocks; 2 only audits, 3 and 4 concern disk sectors.
                    if (key?.GetValue("EnableControlledFolderAccess") is int mode) return mode == 1;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException)
                {
                    // Unreadable is the same as not set.
                }
            }
            return false;
        }

        private static void LogDiagnostic(string message)
        {
            try
            {
                DiagnosticLog.Append(DiagnosticLog.Path(LogFileName),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + message);
            }
            catch (Exception)
            {
                // A log that cannot be written must not stop the file operation.
            }
        }
    }
}
#endif
