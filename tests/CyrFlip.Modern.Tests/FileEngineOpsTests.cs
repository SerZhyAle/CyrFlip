using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using CyrFlip.Modern.Host;
using Sza.FileEngineKit;
using Xunit;

namespace CyrFlip.Modern.Tests
{
    /// <summary>
    /// CYRFLP-0581: the FileDO client adapter over a fake engine - which failures fall back to in-process code and
    /// which are the operation's own (WINDOWS-FILE-ENGINE rule 16, E3), isolation (E4) - and the routing of the bulk
    /// tasks (<see cref="SupportBundle"/>, <see cref="DataFolderMigration"/>, <see cref="SettingsSnapshot"/>).
    /// </summary>
    public sealed class FileEngineOpsTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "CyrFlipFileEngine-" + Guid.NewGuid().ToString("N"));
        private readonly List<string> _logs = new List<string>();
        private readonly FakeEngine _engine = new FakeEngine();
        private bool _folderProtection;

        private const string Manifest = @"{ ""schemaVersion"": 1, ""cliVersion"": ""1.2"", ""commands"": [],
            ""families"": [{ ""name"": ""target-first"", ""operations"": [
                { ""name"": ""copy"",    ""options"": [""--replace"", ""--permanent"", ""--json"", ""nohist""] },
                { ""name"": ""move"",    ""options"": [""--replace"", ""--yes"", ""--permanent"", ""--json"", ""nohist""] },
                { ""name"": ""delete"",  ""options"": [""--yes"", ""--permanent"", ""--empty-only"", ""--json"", ""nohist""] },
                { ""name"": ""archive"", ""options"": [""to"", ""--json"", ""nohist""] }
            ] }] }";

        /// <summary>One carried FileDO in a pretend application folder, and a transport that answers for it.</summary>
        private sealed class FakeEngine : IFileEngineDiscoveryEnvironment, IFileEngineProcessTransport
        {
            public const string AppDir = @"C:\CyrFlip";
            public bool Present = true;
            public bool Disabled;
            public string ManifestJson = Manifest;
            public int Probes;
            public List<FileEngineProcessRequest> Requests { get; } = new List<FileEngineProcessRequest>();
            public Func<FileEngineProcessRequest, CancellationToken, FileEngineProcessOutput>? Answer;

            public string GetEnvironmentVariable(string name) => Disabled && name == "CYRFLIP_FILEDO_DISABLE" ? "1" : "";
            public bool FileExists(string path) => Present && path.StartsWith(AppDir + @"\filedo\", StringComparison.OrdinalIgnoreCase);
            public DateTime GetLastWriteTimeUtc(string path) => DateTime.UnixEpoch;
            public string ResolveFinalPath(string path) => path;
            public IReadOnlyList<FileEngineInstallRecord> ReadInstallRecords() => Array.Empty<FileEngineInstallRecord>();
            public string ReadRegisteredApplicationCommand(string exeName) => "";
            public IReadOnlyList<string> GetPathDirectories() => Array.Empty<string>();
            public string GetRealApplicationDirectory() => AppDir;
            public FileEngineProbeOutput ProbeManifest(string exePath, int timeoutMs)
            {
                Probes++;
                return new FileEngineProbeOutput { Started = true, ExitCode = 0, StandardOutput = ManifestJson };
            }

            public FileEngineProcessOutput Execute(FileEngineProcessRequest request, CancellationToken cancellationToken)
            {
                Requests.Add(request);
                return Answer != null ? Answer(request, cancellationToken) : DoIt(request);
            }

            private static FileEngineProcessOutput DoIt(FileEngineProcessRequest request)
            {
                IReadOnlyList<string> a = request.Arguments;
                bool replace = a.Contains("--replace");
                switch (a[0])
                {
                    case "copy": File.Copy(a[1], a[2], replace); break;
                    case "move": File.Move(a[1], a[2], replace); break;
                    case "delete":
                        if (File.Exists(a[1])) File.Delete(a[1]);
                        else Directory.Delete(a[1], !a.Contains("--empty-only"));
                        break;
                    case "archive": ZipFile.CreateFromDirectory(a[1], a[3]); break;
                }
                return Says(0, "done", "Done", "", "\"copiedFiles\":1");
            }

            public static FileEngineProcessOutput Says(int exit, string status, string verdict, string reason, string numbers = "")
                => new FileEngineProcessOutput
                {
                    Started = true,
                    ExitCode = exit,
                    StandardOutput = "{\"schemaVersion\":1,\"command\":\"x\",\"status\":\"" + status + "\",\"verdict\":\"" + verdict
                        + "\",\"exitCode\":" + exit + ",\"reason\":\"" + reason + "\",\"message\":\"RAW ENGINE TEXT\",\"numbers\":{" + numbers + "}}",
                };
        }

        public FileEngineOpsTests() => Directory.CreateDirectory(_root);

        public void Dispose()
        {
            try { Directory.Delete(_root, true); } catch { }
        }

        private FileEngineOps Ops(TimeSpan? budget = null) => new FileEngineOps(_engine, _engine,
            () => Path.Combine(_root, "state"), () => _folderProtection, _logs.Add, budget);

        private string NewFile(string name, string text = "payload")
        {
            string path = Path.Combine(_root, name);
            File.WriteAllText(path, text);
            return path;
        }

        [Fact]
        public void EveryOperationRunsIsolatedAndTheManifestIsReadOnce()
        {
            string src = NewFile("a.txt");
            string dst = Path.Combine(_root, "b.txt");
            string moved = Path.Combine(_root, "c.txt");
            string pack = Path.Combine(_root, "pack");
            string empty = Path.Combine(_root, "empty");
            string zip = Path.Combine(_root, "out.zip");
            Directory.CreateDirectory(pack);
            Directory.CreateDirectory(empty);
            File.WriteAllText(Path.Combine(pack, "report.txt"), "report");
            FileEngineOps ops = Ops();

            Assert.True(ops.TryCopyFile(src, dst, overwrite: true));
            Assert.True(ops.TryMoveFile(dst, moved, overwrite: false));
            Assert.True(ops.TryDeleteFile(moved));
            Assert.True(ops.TryDeleteDirectory(empty, recursive: false));
            Assert.True(ops.TryCreateZipFromDirectory(pack, zip));
            Assert.True(ops.TryCreateZipFromDirectory(pack, zip)); // over an existing file: pack beside, then swap

            Assert.Equal(1, _engine.Probes);
            Assert.All(_engine.Requests, r =>
            {
                Assert.Equal(Path.Combine(_root, "state"), r.EnvironmentVariables["FILEDO_STATE_DIR"]);
                Assert.Contains("nohist", r.Arguments);
                Assert.Contains("--json", r.Arguments);
            });
            Assert.Contains("--replace", _engine.Requests[0].Arguments);
            Assert.DoesNotContain("--replace", _engine.Requests[1].Arguments);
            Assert.Contains("--empty-only", _engine.Requests[3].Arguments);
            Assert.Empty(_logs);
            Assert.Empty(Directory.GetFiles(_root, ".cyrflip-archive-*"));
        }

        [Theory]
        [InlineData("disabled")]
        [InlineData("missing")]
        [InlineData("verb")]
        [InlineData("start")]
        [InlineData("garbage")]
        [InlineData("crash")]
        [InlineData("bad-argument")]
        public void AnEngineThatCannotBeUsedLeavesTheWorkToTheCaller(string how)
        {
            string src = NewFile("a.txt");
            string dst = Path.Combine(_root, "b.txt");
            switch (how)
            {
                case "disabled": _engine.Disabled = true; break;
                case "missing": _engine.Present = false; break;
                case "verb": _engine.ManifestJson = Manifest.Replace("\"copy\"", "\"other\""); break;
                case "start": _engine.Answer = (_, _) => new FileEngineProcessOutput { Started = false, FailureToken = "start-failed" }; break;
                case "garbage": _engine.Answer = (_, _) => new FileEngineProcessOutput { Started = true, ExitCode = 0, StandardOutput = "not json" }; break;
                case "crash": _engine.Answer = (_, _) => new FileEngineProcessOutput { Started = true, ExitCode = -1073741819 }; break;
                default: _engine.Answer = (_, _) => FakeEngine.Says(10, "refused", "Not proven", "bad-argument"); break;
            }

            Assert.False(Ops().TryCopyFile(src, dst, overwrite: true));
            using (CarriedFileOps.UseForTest(Ops()))
                CarriedFileOps.CopyFile(src, dst, overwrite: true);
            Assert.Equal("payload", File.ReadAllText(dst));
            Assert.All(_logs, line => Assert.DoesNotContain(_root, line, StringComparison.OrdinalIgnoreCase));
            Assert.All(_logs, line => Assert.DoesNotContain("RAW", line));
        }

        [Theory]
        [InlineData(2, "file-in-use", "", "The file is in use by another program.")]
        [InlineData(13, "volume-full", "", "The disk is full - free some space.")]
        [InlineData(12, "permission", "", "Access to file or folder is denied.")]
        [InlineData(2, "incomplete", "\"keptFiles\":1", "Disk read or write error.")]
        [InlineData(1, "defect", "", "Disk read or write error.")]
        public void AFailureOfTheOperationIsShownInPlainWordsAndNotTriedAgain(int exit, string reason, string numbers, string words)
        {
            string src = NewFile("a.txt");
            string dst = Path.Combine(_root, "b.txt");
            _engine.Answer = (_, _) => FakeEngine.Says(exit, "not-proven", exit == 1 ? "Failed" : "Not proven", reason, numbers);

            Exception? failure;
            using (CarriedFileOps.UseForTest(Ops()))
                failure = Record.Exception(() => CarriedFileOps.CopyFile(src, dst, overwrite: true));

            Assert.NotNull(failure);
            Assert.False(File.Exists(dst));
            Assert.Single(_engine.Requests);
            Assert.Equal(words, FailureCause.Describe(failure, (Func<string, string>?)null));
            Assert.DoesNotContain("RAW", failure!.Message);
        }

        [Fact]
        public void UnderControlledFolderAccessADeniedEngineLeavesTheWorkToTheCaller()
        {
            string src = NewFile("a.txt");
            string dst = Path.Combine(_root, "b.txt");
            _engine.Answer = (_, _) => FakeEngine.Says(12, "refused", "Not proven", "permission");

            Assert.Throws<UnauthorizedAccessException>(() => Ops().TryCopyFile(src, dst, overwrite: true));
            _folderProtection = true;
            Assert.False(Ops().TryCopyFile(src, dst, overwrite: true));
        }

        [Fact]
        public void ACopyThatWroteNothingIsNotTakenAsDone()
        {
            string src = NewFile("a.txt", "new");
            string dst = NewFile("b.txt", "old");
            _engine.Answer = (_, _) => FakeEngine.Says(0, "done", "Done", "", "\"alreadyThereFiles\":1,\"copiedFiles\":0");

            using (CarriedFileOps.UseForTest(Ops()))
                CarriedFileOps.CopyFile(src, dst, overwrite: true);
            Assert.Equal("new", File.ReadAllText(dst));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AfterTheTimeLimitTheDiskSaysWhetherTheMoveHappened(bool happened)
        {
            string src = NewFile("a.txt");
            string dst = Path.Combine(_root, "b.txt");
            _engine.Answer = (request, token) =>
            {
                token.WaitHandle.WaitOne(TimeSpan.FromSeconds(10));
                if (happened) File.Move(request.Arguments[1], request.Arguments[2]);
                return new FileEngineProcessOutput { Started = true, ExitCode = 16, StopRequested = true, TerminatedByJobObject = true };
            };

            Assert.Equal(happened, Ops(TimeSpan.FromMilliseconds(50)).TryMoveFile(src, dst, overwrite: false));
        }

        [Fact]
        public void AFolderThatIsNotEmptyIsKept()
        {
            string dir = Path.Combine(_root, "nonempty");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "keep.txt"), "keep");
            _engine.Answer = (_, _) => FakeEngine.Says(10, "refused", "Not proven", "conflict");

            Assert.Throws<IOException>(() => Ops().TryDeleteDirectory(dir, recursive: false));
            Assert.Contains("--empty-only", _engine.Requests.Single().Arguments);
        }

        [Fact]
        public void AReceivedFileIsSavedThroughTheEngineOrInProcess()
        {
            string src = NewFile("received.bin");
            string first = Path.Combine(_root, "1.tmp");
            string second = Path.Combine(_root, "2.tmp");

            using (CarriedFileOps.UseForTest(Ops())) AppCommandsClipboardExchange.CopyFile(src, first);
            Assert.Single(_engine.Requests);
            _engine.Disabled = true;
            using (CarriedFileOps.UseForTest(Ops())) AppCommandsClipboardExchange.CopyFile(src, second);

            Assert.Equal(File.ReadAllBytes(src), File.ReadAllBytes(first));
            Assert.Equal(File.ReadAllBytes(src), File.ReadAllBytes(second));
        }

        [Fact]
        public void AFullDiskWhilePackingTheSupportBundleReachesTheCaller()
        {
            string logs = Path.Combine(_root, "full-logs");
            string reports = Path.Combine(_root, "full-reports");
            Directory.CreateDirectory(logs);
            _engine.Answer = (_, _) => FakeEngine.Says(13, "not-proven", "Not proven", "volume-full");

            using (CarriedFileOps.UseForTest(Ops()))
            {
                IOException ex = Assert.Throws<IOException>(() => SupportBundle.Create(logs, reports, "REPORT", "26.12.28.1200",
                    new DateTime(2026, 12, 28, 12, 0, 1)));
                Assert.Equal(FileEngineOps.HrDiskFull, ex.HResult);
            }
            Assert.Empty(Directory.GetFileSystemEntries(reports));
        }

        private sealed class RecordingOps : ICarriedFileOperations
        {
            public bool Succeed { get; set; } = true;
            public List<string> Calls { get; } = new List<string>();
            public bool IsAvailable => true;

            public bool TryCopyFile(string sourcePath, string destinationPath, bool overwrite)
            {
                Calls.Add("copy");
                if (!Succeed) return false;
                File.Copy(sourcePath, destinationPath, overwrite);
                return true;
            }

            public bool TryMoveFile(string sourcePath, string destinationPath, bool overwrite)
            {
                Calls.Add("move");
                if (!Succeed) return false;
                File.Move(sourcePath, destinationPath, overwrite);
                return true;
            }

            public bool TryDeleteFile(string path)
            {
                Calls.Add("delete-file");
                if (!Succeed) return false;
                if (File.Exists(path)) File.Delete(path);
                return true;
            }

            public bool TryDeleteDirectory(string path, bool recursive)
            {
                Calls.Add("delete-dir");
                if (!Succeed) return false;
                Directory.Delete(path, recursive);
                return true;
            }

            public bool TryCreateZipFromDirectory(string sourceDirectory, string archivePath)
            {
                Calls.Add("archive");
                if (!Succeed) return false;
                if (File.Exists(archivePath)) File.Delete(archivePath);
                ZipFile.CreateFromDirectory(sourceDirectory, archivePath);
                return true;
            }
        }

        [Fact]
        public void SupportBundleRoutesArchiveAndPruneThroughCarriedOpsAndFallsBackCleanly()
        {
            string logsDir = Path.Combine(_root, "sb-logs");
            string reportsDir = Path.Combine(_root, "sb-reports");
            Directory.CreateDirectory(logsDir);
            File.WriteAllText(Path.Combine(logsDir, "translate.log"), "ok\n");
            File.WriteAllText(Path.Combine(logsDir, "clipboard-history.log"), "TOP-SECRET\n");

            var ops = new RecordingOps { Succeed = true };
            using (CarriedFileOps.UseForTest(ops))
            {
                SupportBundle.Result r1 = SupportBundle.Create(logsDir, reportsDir, "REPORT", "26.12.19.1200",
                    new DateTime(2026, 12, 19, 12, 0, 1), keepArchives: 1);
                SupportBundle.Result r2 = SupportBundle.Create(logsDir, reportsDir, "REPORT", "26.12.19.1200",
                    new DateTime(2026, 12, 19, 12, 0, 2), keepArchives: 1);
                Assert.True(File.Exists(r2.ArchivePath));
                Assert.False(File.Exists(r1.ArchivePath));
                using (ZipArchive z = ZipFile.OpenRead(r2.ArchivePath))
                {
                    var names = z.Entries.Select(e => e.FullName).ToArray();
                    Assert.Contains(SupportBundle.ReportName, names);
                    Assert.Contains("translate.log", names);
                    Assert.DoesNotContain("clipboard-history.log", names);
                }
            }
            Assert.Contains("archive", ops.Calls);
            Assert.Contains("delete-file", ops.Calls);

            // Fallback path when FileDO declines/fails
            ops.Calls.Clear();
            ops.Succeed = false;
            using (CarriedFileOps.UseForTest(ops))
            {
                SupportBundle.Result r3 = SupportBundle.Create(logsDir, reportsDir, "REPORT-FALLBACK", "26.12.19.1200",
                    new DateTime(2026, 12, 19, 12, 0, 3), keepArchives: 1);
                Assert.True(File.Exists(r3.ArchivePath));
                using (ZipArchive z = ZipFile.OpenRead(r3.ArchivePath))
                    Assert.Contains(SupportBundle.ReportName, z.Entries.Select(e => e.FullName));
            }
            Assert.Contains("archive", ops.Calls);
        }

        [Fact]
        public void DataFolderMigrationAndSettingsSnapshotRouteThroughCarriedOps()
        {
            string legacy = Path.Combine(_root, "legacy");
            string current = Path.Combine(_root, "current");
            Directory.CreateDirectory(Path.Combine(legacy, DataFolderMigration.ReportsFolderName));
            File.WriteAllText(Path.Combine(legacy, "launcher.log"), "old log");
            File.WriteAllText(Path.Combine(legacy, DataFolderMigration.ReportsFolderName, "r1.zip"), "zip");

            var ops = new RecordingOps { Succeed = true };
            using (CarriedFileOps.UseForTest(ops))
            {
                DataFolderMigration.Result m = new DataFolderMigration(legacy, current, _ => true, null, new DateTime(2026, 12, 19)).Run();
                Assert.True(m.Complete);
                Assert.Equal(1, m.LogsDeleted);
                Assert.Equal(1, m.ReportsMoved);
                Assert.True(File.Exists(Path.Combine(current, DataFolderMigration.ReportsFolderName, "r1.zip")));
            }
            Assert.Contains("move", ops.Calls);
            Assert.Contains("delete-file", ops.Calls);
            Assert.Contains("delete-dir", ops.Calls);

            // SettingsSnapshot CreateScenarios + rollback + Prune
            ops.Calls.Clear();
            string snapRoot = Path.Combine(_root, "snaps");
            string scenariosDir = Path.Combine(_root, "scenarios");
            Directory.CreateDirectory(scenariosDir);
            File.WriteAllText(Path.Combine(scenariosDir, "s1.xml"), "<Scenario />");
            var store = new LauncherScenarioStore(scenariosDir);

            using (CarriedFileOps.UseForTest(ops))
            {
                Action undo = SettingsSnapshot.CreateScenarios(snapRoot, store);
                File.WriteAllText(Path.Combine(scenariosDir, "s2.xml"), "<Scenario />");
                undo();
                Assert.True(File.Exists(Path.Combine(scenariosDir, "s1.xml")));
                Assert.False(File.Exists(Path.Combine(scenariosDir, "s2.xml")));

                // Create 4 scenario snapshot dirs to trigger Prune (keeps 3)
                for (int i = 1; i <= 4; i++)
                    Directory.CreateDirectory(Path.Combine(snapRoot, "scenarios-before-import-26-12-19_120" + i));
                SettingsSnapshot.Prune(snapRoot);
                Assert.Equal(3, Directory.GetDirectories(snapRoot, "scenarios-before-import-*").Length);
            }
            Assert.Contains("copy", ops.Calls);
            Assert.Contains("delete-file", ops.Calls);
            Assert.Contains("delete-dir", ops.Calls);
        }
    }
}
