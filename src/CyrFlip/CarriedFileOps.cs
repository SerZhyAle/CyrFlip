using System;
using System.IO;
using System.Threading;

namespace CyrFlip
{
    /// <summary>
    /// Internal seam for user-visible bulk file operations routed through <c>filedo.exe</c> on x64
    /// (<c>WINDOWS-FILE-ENGINE</c>, CYRFLP-0262, CYRFLP-0581). Each method returns <c>true</c> when FileDO completed
    /// the operation and <c>false</c> when the caller does it with in-process .NET I/O: the engine is missing,
    /// blocked, too old or gave no usable answer, or this is the x86 build. A failure of the operation itself
    /// (file in use, disk full, access denied) is thrown like .NET throws it and is not tried again.
    /// </summary>
    internal interface ICarriedFileOperations
    {
        bool IsAvailable { get; }
        bool TryCopyFile(string sourcePath, string destinationPath, bool overwrite);
        bool TryMoveFile(string sourcePath, string destinationPath, bool overwrite);
        bool TryDeleteFile(string path);
        bool TryDeleteDirectory(string path, bool recursive);
        bool TryCreateZipFromDirectory(string sourceDirectory, string archivePath);
    }

    /// <summary>
    /// Shared dispatcher for CyrFlip's user-visible bulk file operations (support bundle archive/export/prune,
    /// data-folder migration, settings backup/snapshot copy and prune, a received file saved by a command). On the
    /// <c>.NET 10</c> x64 mainline it delegates to <c>CyrFlip.Modern.Host.FileEngineOps</c>; on the <c>net48</c> x86
    /// maintenance edition, and whenever the engine cannot be used, it runs the same work in process.
    /// </summary>
    internal static class CarriedFileOps
    {
        private sealed class OverrideState
        {
            public readonly ICarriedFileOperations? Engine;
            public OverrideState(ICarriedFileOperations? engine) => Engine = engine;
        }

        private static readonly AsyncLocal<OverrideState?> TestOverride = new AsyncLocal<OverrideState?>();

        private sealed class Scope : IDisposable
        {
            private readonly OverrideState? _previous;
            private bool _disposed;

            public Scope(OverrideState? previous) => _previous = previous;

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                TestOverride.Value = _previous;
            }
        }

        /// <summary>Replaces the active engine for the current async execution flow (unit-test isolation).</summary>
        internal static IDisposable UseForTest(ICarriedFileOperations? engine)
        {
            OverrideState? previous = TestOverride.Value;
            TestOverride.Value = new OverrideState(engine);
            return new Scope(previous);
        }

        private static ICarriedFileOperations? Active
        {
            get
            {
                OverrideState? overridden = TestOverride.Value;
                if (overridden != null) return overridden.Engine;
#if !NETFRAMEWORK
                return CyrFlip.Modern.Host.FileEngineOps.Shared;
#else
                return null;
#endif
            }
        }

        internal static bool IsAvailable => Active?.IsAvailable == true;

        /// <summary>For a caller whose in-process copy is not <see cref="File.Copy(string, string)"/>: false means it runs its own.</summary>
        internal static bool TryCopyNewFile(string sourcePath, string destinationPath)
            => Active?.TryCopyFile(sourcePath, destinationPath, overwrite: false) == true;

        internal static void CopyFile(string sourcePath, string destinationPath, bool overwrite)
        {
            ICarriedFileOperations? engine = Active;
            if (engine != null && engine.TryCopyFile(sourcePath, destinationPath, overwrite))
                return;
            File.Copy(sourcePath, destinationPath, overwrite);
        }

        internal static void MoveFile(string sourcePath, string destinationPath, bool overwrite = false)
        {
            ICarriedFileOperations? engine = Active;
            if (engine != null && engine.TryMoveFile(sourcePath, destinationPath, overwrite))
                return;
#if !NETFRAMEWORK
            File.Move(sourcePath, destinationPath, overwrite);
#else
            if (overwrite && File.Exists(destinationPath))
                File.Delete(destinationPath);
            File.Move(sourcePath, destinationPath);
#endif
        }

        internal static void DeleteFile(string path)
        {
            ICarriedFileOperations? engine = Active;
            if (engine != null && engine.TryDeleteFile(path))
                return;
            File.Delete(path);
        }

        internal static void DeleteDirectory(string path, bool recursive)
        {
            ICarriedFileOperations? engine = Active;
            if (engine != null && engine.TryDeleteDirectory(path, recursive))
                return;
            Directory.Delete(path, recursive);
        }

        internal static bool TryCreateZipFromDirectory(string sourceDirectory, string archivePath)
        {
            ICarriedFileOperations? engine = Active;
            return engine != null && engine.TryCreateZipFromDirectory(sourceDirectory, archivePath);
        }
    }
}
