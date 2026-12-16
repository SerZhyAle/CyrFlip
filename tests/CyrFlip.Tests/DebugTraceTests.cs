using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using CyrFlip;
using Xunit;

namespace CyrFlip.Tests
{
    [Collection(DiagnosticLogCollection.Name)]
    public sealed class DebugTraceTests : IDisposable
    {
        private static readonly string RepoRoot = Path.GetFullPath(Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", ".."));

        private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "CyrFlipDebugTraceTests-" + Guid.NewGuid().ToString("N"));

        public DebugTraceTests() => Directory.CreateDirectory(_tempDir);

        public void Dispose()
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }

        [Fact]
        public void ReleaseBuildHasDebugTraceDisabledAndNoMetadata()
        {
            Assert.False(DebugTrace.IsEnabled);

            Assembly appAssembly = typeof(DebugTrace).Assembly;
            AssemblyMetadataAttribute[] metadata = appAssembly
                .GetCustomAttributes<AssemblyMetadataAttribute>()
                .Where(a => string.Equals(a.Key, "CyrFlip.DebugTrace", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            Assert.Empty(metadata);

            AssemblyInformationalVersionAttribute? info = appAssembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>();
            if (info != null)
            {
                Assert.DoesNotContain("debug-trace", info.InformationalVersion, StringComparison.OrdinalIgnoreCase);
            }
        }

        [Fact]
        public void DebugTraceLogIsExcludedFromSupportBundle()
        {
            Assert.Contains(DebugTrace.FileName, SupportBundle.ExcludedFiles);
            Assert.DoesNotContain(DebugTrace.FileName, SupportBundle.LogFiles);

            string logs = Path.Combine(_tempDir, "logs");
            string reports = Path.Combine(_tempDir, "reports");
            Directory.CreateDirectory(logs);
            File.WriteAllText(Path.Combine(logs, "launcher.log"), "2026-12-03 06:00:00 - launch ok\n");
            File.WriteAllText(Path.Combine(logs, DebugTrace.FileName), "SECRET-DEBUG-TRACE-LINE\n");

            SupportBundle.Result result = SupportBundle.Create(
                logs, reports, "REPORT", "26.12.3.0600", new DateTime(2026, 12, 3, 6, 0, 0));

            Assert.DoesNotContain(DebugTrace.FileName, result.Entries.Select(e => e.Name));
            using (ZipArchive zip = ZipFile.OpenRead(result.ArchivePath))
            {
                Assert.DoesNotContain(DebugTrace.FileName, zip.Entries.Select(e => e.FullName));
                foreach (ZipArchiveEntry entry in zip.Entries)
                {
                    using (var reader = new StreamReader(entry.Open()))
                    {
                        Assert.DoesNotContain("SECRET-DEBUG-TRACE-LINE", reader.ReadToEnd());
                    }
                }
            }
        }

        [Fact]
        public void HookDurationStatsAggregatesBucketsAndDrains()
        {
            var stats = new HookDurationStats();
            long t2Ms = (Stopwatch.Frequency * 2) / 1000 + 1;
            long t6Ms = (Stopwatch.Frequency * 6) / 1000 + 1;
            long t12Ms = (Stopwatch.Frequency * 12) / 1000 + 1;
            long t25Ms = (Stopwatch.Frequency * 25) / 1000 + 1;

            stats.Record(t2Ms, 0, secondary: false, isButton: true, swallowed: true);
            stats.Record(t6Ms, t12Ms, secondary: true, isButton: true, swallowed: false);
            stats.Record(t25Ms, t2Ms, secondary: false, isButton: false, swallowed: false);

            string formatted = stats.Summarize("kbd", "injected");
            Assert.Contains("hook-kbd count=3 injected=1 btn=2 swallowed=1", formatted);
            Assert.Contains("work>=1ms=3 work>=5ms=2 work>=20ms=1 next>=10ms=1", formatted);

            Assert.Equal(string.Empty, stats.Summarize("kbd", "injected"));
        }

        [Fact]
        public void CaretQueryStatsTracksPerSourceAndDrains()
        {
            var stats = new CaretQueryStats();
            long t3Ms = (Stopwatch.Frequency * 3) / 1000 + 1;
            long t1Ms = Stopwatch.Frequency / 1000 + 1;

            stats.Record(CaretQueryStats.SlotWin32, hit: false, t1Ms);
            stats.Record(CaretQueryStats.SlotIa2, hit: true, t3Ms);
            stats.Record(CaretQueryStats.SlotHung, hit: false, t1Ms);

            string summary = stats.DrainAndFormat();
            Assert.StartsWith("caret-stats ", summary);
            Assert.Contains("win32=1/0(", summary);
            Assert.Contains("ia2=1/1(", summary);
            Assert.Contains("hung=1/0(", summary);

            Assert.Equal(string.Empty, stats.DrainAndFormat());
        }

        [Fact]
        public void LayoutPollStatsAggregatesAndDrains()
        {
            var stats = new LayoutPollStats();
            long t6Ms = (Stopwatch.Frequency * 6) / 1000 + 1;
            long t1Ms = Stopwatch.Frequency / 1000 + 1;

            stats.Record(t1Ms, changed: false);
            stats.Record(t6Ms, changed: true);

            string summary = stats.DrainAndFormat();
            Assert.Contains("layout-poll count=2 changes=1", summary);
            Assert.Contains("ge5ms=1", summary);
            Assert.Equal(string.Empty, stats.DrainAndFormat());
        }

        [Fact]
        public void UiBreadcrumbRingTracksActiveAndRecentScopes()
        {
            var ring = new UiBreadcrumbRing();
            long t0 = Stopwatch.GetTimestamp();
            long t1 = t0 + (Stopwatch.Frequency * 5) / 1000;

            ring.Enter("ScopeA", t0);
            string active = ring.Describe(t1);
            Assert.Contains("active=ScopeA(", active);

            ring.Exit("ScopeA", t0, t1);
            string idle = ring.Describe(t1);
            Assert.StartsWith("active=idle recent=[ScopeA:", idle);
        }

        [Fact]
        public void StallMonitorAlertScheduleEscalatesWithoutFlooding()
        {
            Assert.False(DebugTraceStallMonitor.ShouldAlertStall(149.9, 0));
            Assert.True(DebugTraceStallMonitor.ShouldAlertStall(150.0, 0));

            Assert.False(DebugTraceStallMonitor.ShouldAlertStall(499.9, 1));
            Assert.True(DebugTraceStallMonitor.ShouldAlertStall(500.0, 1));

            Assert.False(DebugTraceStallMonitor.ShouldAlertStall(1499.9, 2));
            Assert.True(DebugTraceStallMonitor.ShouldAlertStall(1500.0, 2));

            Assert.False(DebugTraceStallMonitor.ShouldAlertStall(4999.9, 3));
            Assert.True(DebugTraceStallMonitor.ShouldAlertStall(5000.0, 3));
            Assert.False(DebugTraceStallMonitor.ShouldAlertStall(9999.9, 4));
            Assert.True(DebugTraceStallMonitor.ShouldAlertStall(10000.0, 4));
        }

        [Fact]
        public void DebugTraceWriterQueuesDropsRotatesAndFormatsFullTimestamp()
        {
            string stamp = DebugTrace.Stamp(new DateTime(2026, 12, 3, 6, 30, 15, 42));
            Assert.Equal("2026-12-03 06:30:15.042", stamp);

            var gate = new ManualResetEventSlim(false);
            var entered = new ManualResetEventSlim(false);
            var captured = new List<string>();
            string fakePath = Path.Combine(_tempDir, "sink.log");

            // The writer's own thread is held in the sink with line-1 before the queue (capacity 2) is filled, so the
            // drop does not depend on when that thread wakes - the 2-core release runner of 26.12.7.1150 woke it late.
            // The waits are generous: each returns as soon as its condition holds.
            using (var writer = new DebugTrace.DebugTraceWriter(
                fakePath,
                maxBytes: 4096,
                keepBytes: 2048,
                capacity: 2,
                sink: (_, lines) =>
                {
                    entered.Set();
                    gate.Wait(TimeSpan.FromSeconds(30));
                    lock (captured) captured.AddRange(lines);
                }))
            {
                writer.Enqueue("line-1");
                Assert.True(entered.Wait(TimeSpan.FromSeconds(30)));
                writer.Enqueue("line-2");
                writer.Enqueue("line-3");
                writer.Enqueue("line-4-dropped");
                Assert.True(writer.DroppedCount >= 1);

                gate.Set();
                Assert.True(writer.Flush(TimeSpan.FromSeconds(30)));
            }

            Assert.Contains(captured, l => l.StartsWith("[Diag] DEBUG TRACE DROPPED | dropped_lines=", StringComparison.Ordinal));
            Assert.Contains("line-1", captured);
            Assert.Contains("line-2", captured);

            string filePath = Path.Combine(_tempDir, "rotate.log");
            using (var fileWriter = new DebugTrace.DebugTraceWriter(filePath, maxBytes: 1024, keepBytes: 512, capacity: 256))
            {
                string payload = new string('a', 120);
                for (int i = 0; i < 30; i++) fileWriter.Enqueue(stamp + " - " + payload);
                Assert.True(fileWriter.Flush(TimeSpan.FromSeconds(30)));
            }
            Assert.True(File.Exists(filePath));
            Assert.True(new FileInfo(filePath).Length > 0);
        }

        [Fact]
        public void DiagnosticLogWrappersEmitFullDateAndTime()
        {
            string tag = "dt-" + Guid.NewGuid().ToString("N");

            TrayLog.Log(tag);
            ClipboardFlipLog.Log(tag);
            ClipboardHistoryLog.Log(tag);
            QuickNotesLog.Log(tag);
            ScreenshotLog.Log(tag);
            TextMenuLog.Log(tag);
            TrafficLightLog.Fault(tag);
            ExchangeClipboardLog.Log(tag, "text", 12, 0, "ok");

            Assert.True(DiagnosticLog.Flush(TimeSpan.FromSeconds(10)));

            var fullStamp = new Regex(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3} - ", RegexOptions.Compiled);
            string[] files =
            {
                TrayLog.FileName,
                ClipboardFlipLog.FileName,
                ClipboardHistoryLog.FileName,
                QuickNotesLog.FileName,
                ScreenshotLog.FileName,
                "context-menu.log",
                TrafficLightLog.FileName,
                ExchangeClipboardLog.FileName,
            };

            foreach (string file in files)
            {
                string fullPath = DiagnosticLog.Path(file);
                Assert.True(File.Exists(fullPath), "Missing log file: " + file);
                string[] lines = File.ReadAllLines(fullPath);
                string? matching = lines.LastOrDefault(l => l.IndexOf(tag, StringComparison.Ordinal) >= 0);
                Assert.False(string.IsNullOrEmpty(matching), "Probe tag missing in " + file);
                Assert.Matches(fullStamp, matching!);
            }
        }

        [Fact]
        public void BuildAndReleaseScriptsEnforceDebugTraceIsolation()
        {
            string csproj = File.ReadAllText(Path.Combine(RepoRoot, "src", "CyrFlip", "CyrFlip.csproj"));
            Assert.Contains("Condition=\"'$(Configuration)' == 'DebugTrace'\"", csproj);
            Assert.Contains("CYRFLIP_DEBUG_TRACE", csproj);
            Assert.Contains("<InformationalVersion>$(Version)+debug-trace</InformationalVersion>", csproj);
            Assert.Contains("AssemblyMetadata Include=\"CyrFlip.DebugTrace\"", csproj);

            string buildPs1 = File.ReadAllText(Path.Combine(RepoRoot, "build.ps1"));
            Assert.Contains("$DeployDebug", buildPs1);
            Assert.Contains("$NoDebugTrace", buildPs1);
            Assert.Contains("SingleFile-DebugTrace", buildPs1);

            string releasePs1 = File.ReadAllText(Path.Combine(RepoRoot, "release.ps1"));
            Assert.Contains("debug-trace", releasePs1);

            string releaseYml = File.ReadAllText(Path.Combine(RepoRoot, ".github", "workflows", "release.yml"));
            Assert.Contains("debug-trace", releaseYml);

            string msixPs1 = File.ReadAllText(Path.Combine(RepoRoot, "publishing", "msix", "build-msix.ps1"));
            Assert.Contains("debug-trace", msixPs1);
        }
    }
}
