using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>
    /// Pure unit tests for the five <c>record *</c> verbs, <see cref="RecordingMath"/>, and
    /// <see cref="AnimatedGifEncoder"/> (ticket CYRFLP-0229) over a scripted fake <see cref="IRecordCommandHost"/>.
    /// </summary>
    public class AppCommandsRecordTests
    {
        private static readonly string Repo = Path.GetFullPath(Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", ".."));

        private static readonly string[] Verbs =
        {
            "record start", "record stop", "record status", "record window", "record region",
        };

        private sealed class FakeFileSystem : IScreenshotFileSystem
        {
            public HashSet<string> Directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public HashSet<string> Files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            public bool DirectoryExists(string path) => Directories.Contains(path);
            public void CreateDirectory(string path) => Directories.Add(path);
            public bool FileExists(string path) => Files.Contains(path) || Directories.Contains(path);
            public void WriteAllBytes(string path, byte[] bytes) => Files.Add(path);
            public bool MoveNoReplace(string from, string to)
            {
                if (Files.Contains(to)) return false;
                Files.Add(to);
                return true;
            }
            public bool MoveReplace(string from, string to)
            {
                Files.Add(to);
                return true;
            }
            public void DeleteFile(string path) => Files.Remove(path);
        }

        private sealed class FakeRecordHost : IRecordCommandHost
        {
            public FakeFileSystem Fs { get; } = new FakeFileSystem();
            public ScreenshotSaver Saver { get; }
            public List<DesktopWindowInfo> Windows { get; } = new List<DesktopWindowInfo>();
            public HashSet<IntPtr> Elevated { get; } = new HashSet<IntPtr>();
            public bool Busy;
            public RecordingStartPlan? StartedPlan;
            public RecordStatusSnapshot StatusToReturn = new RecordStatusSnapshot { State = RecordingLifecycleState.Idle };
            public RecordSessionOutcome? WaitOutcome;
            public RecordSessionOutcome? StopOutcome;

            public FakeRecordHost()
            {
                Fs.Directories.Add(@"C:\out");
                // No test here is about the budget; a short one lets a loaded full run decide the outcome.
                Saver = new ScreenshotSaver(Fs, () => @"C:\shots", () => @"C:\dl", TimeSpan.FromSeconds(60));
            }

            public bool IsRemote(string path) => LaunchTargets.IsRemotePath(path);
            public IReadOnlyList<DesktopWindowInfo> VisibleWindows() => Windows;
            public bool IsWindowElevated(IntPtr window) => Elevated.Contains(window);

            public bool TryStartRecording(RecordingStartPlan plan, out string busyMessage)
            {
                if (Busy)
                {
                    busyMessage = "busy";
                    return false;
                }
                StartedPlan = plan;
                busyMessage = "";
                return true;
            }

            public RecordStatusSnapshot GetStatus() => StatusToReturn;

            public Task<RecordSessionOutcome?> StopRecordingAsync(CancellationToken token)
                => Task.FromResult(StopOutcome);

            public Task<RecordSessionOutcome?> WaitRecordingAsync(CancellationToken token)
                => Task.FromResult(WaitOutcome);
        }

        private static AppCommandResponse Run(FakeRecordHost host, params string[] args)
        {
            AppCommandLineResult parsed = AppCommandLine.Parse(args);
            Assert.Equal(AppCommandLineKind.Command, parsed.Kind);
            RecordAction? action = AppCommandsRecord.ActionOf(parsed.Invocation!.Spec.Name);
            Assert.NotNull(action);
            return AppCommandsRecord.Run(parsed.Invocation!, action!.Value, @"C:\out", host, s => s, CancellationToken.None)
                .GetAwaiter().GetResult();
        }

        private static DesktopWindowInfo Notepad(IntPtr hwnd, bool minimized = false)
            => new DesktopWindowInfo(hwnd, 101, "Untitled - Notepad", "notepad", 100, 100, 800, 600, minimized, 1, true);

        // ------------------------------------------------------------------ RecordingMath

        [Fact]
        public void TryParseRegionValidatesShapeAndMinimumSize()
        {
            Assert.True(RecordingMath.TryParseRegion("10, 20, 640, 480", out Rectangle r));
            Assert.Equal(new Rectangle(10, 20, 640, 480), r);

            Assert.True(RecordingMath.TryParseRegion("-100,0,16,16", out Rectangle neg));
            Assert.Equal(new Rectangle(-100, 0, 16, 16), neg);

            Assert.False(RecordingMath.TryParseRegion("10,20,15,480", out _));
            Assert.False(RecordingMath.TryParseRegion("10,20,640", out _));
            Assert.False(RecordingMath.TryParseRegion("10,20,abc,480", out _));
            Assert.False(RecordingMath.TryParseRegion("", out _));
        }

        [Fact]
        public void TryResolveFormatAndPosterWorkStrictly()
        {
            Assert.True(RecordingMath.TryResolveFormat(@"C:\out\a.mp4", null, out RecordingFormat f1, out bool c1));
            Assert.Equal(RecordingFormat.Mp4, f1);
            Assert.False(c1);

            Assert.True(RecordingMath.TryResolveFormat(@"C:\out\a.gif", "gif", out RecordingFormat f2, out bool c2));
            Assert.Equal(RecordingFormat.Gif, f2);
            Assert.False(c2);

            Assert.False(RecordingMath.TryResolveFormat(@"C:\out\a.mp4", "gif", out _, out bool c3));
            Assert.True(c3);

            Assert.False(RecordingMath.TryResolveFormat(@"C:\out\a.avi", null, out _, out bool c4));
            Assert.False(c4);

            Assert.True(RecordingMath.TryResolvePosterFormat(@"C:\out\p.jpg", out bool jpg));
            Assert.True(jpg);
            Assert.True(RecordingMath.TryResolvePosterFormat(@"C:\out\p.JPEG", out bool jpeg));
            Assert.True(jpeg);
            Assert.True(RecordingMath.TryResolvePosterFormat(@"C:\out\p.png", out bool png));
            Assert.False(png);
            Assert.False(RecordingMath.TryResolvePosterFormat(@"C:\out\p.bmp", out _));
        }

        [Fact]
        public void ComputeCanvasSizeEnforcesMp4EvenMin64AndNoUpscale()
        {
            Assert.Equal(new Size(64, 64), RecordingMath.ComputeCanvasSize(20, 30, null, RecordingFormat.Mp4));
            Assert.Equal(new Size(102, 100), RecordingMath.ComputeCanvasSize(101, 99, null, RecordingFormat.Mp4));
            Assert.Equal(new Size(640, 360), RecordingMath.ComputeCanvasSize(1280, 720, 640, RecordingFormat.Mp4));
            // Never enlarges beyond source width.
            Assert.Equal(new Size(320, 240), RecordingMath.ComputeCanvasSize(320, 240, 1280, RecordingFormat.Mp4));
            Assert.Equal(new Size(21, 16), RecordingMath.ComputeCanvasSize(21, 12, null, RecordingFormat.Gif));
        }

        [Fact]
        public void LetterboxAndDotPlacementClampCorrectly()
        {
            Rectangle fit = RecordingMath.ComputeLetterboxRect(40, 20, 64, 64);
            Assert.Equal(new Rectangle(0, 16, 64, 32), fit);

            Point dot = RecordingMath.DotPosition(new Rectangle(1000, 0, 500, 300), 14, new Rectangle(0, 0, 1200, 800));
            Assert.InRange(dot.X, 0, 1200 - 14);
            Assert.InRange(dot.Y, 0, 800 - 14);

            Point clamped = RecordingMath.DotPosition(new Rectangle(1250, -50, 200, 100), 14, new Rectangle(0, 0, 1200, 800));
            Assert.Equal(1200 - 14, clamped.X);
            Assert.Equal(0, clamped.Y);
        }

        [Fact]
        public void BgraToNv12ProducesAccurateStudioRangeYuv()
        {
            // 2x2 uniform pure red (B=0, G=0, R=255)
            byte[] red = new byte[16];
            for (int i = 0; i < 4; i++) { red[i * 4 + 2] = 255; red[i * 4 + 3] = 255; }
            var nv12 = new byte[6];
            RecordingMath.BgraToNv12(red, 8, 2, 2, nv12);
            // Expected BT.601 studio: Y=82, U=90, V=240
            Assert.InRange(nv12[0], 81, 83);
            Assert.InRange(nv12[4], 89, 91);
            Assert.Equal(240, nv12[5]);

            // 2x2 black -> Y=16, U=128, V=128
            byte[] black = new byte[16];
            RecordingMath.BgraToNv12(black, 8, 2, 2, nv12);
            Assert.Equal(16, nv12[0]);
            Assert.Equal(128, nv12[4]);
            Assert.Equal(128, nv12[5]);

            // 2x2 white -> Y=235, U=128, V=128
            byte[] white = Enumerable.Repeat((byte)255, 16).ToArray();
            RecordingMath.BgraToNv12(white, 8, 2, 2, nv12);
            Assert.Equal(235, nv12[0]);
            Assert.Equal(128, nv12[4]);
            Assert.Equal(128, nv12[5]);
        }

        [Fact]
        public void ScaleBgraDownscalesCleanly()
        {
            var src = new byte[4 * 4 * 4];
            for (int i = 0; i < 16; i++) { src[i * 4] = 100; src[i * 4 + 1] = 150; src[i * 4 + 2] = 200; src[i * 4 + 3] = 255; }
            byte[] dst = RecordingMath.ScaleBgra(src, 4, 4, 2, 2);
            Assert.Equal(2 * 2 * 4, dst.Length);
            Assert.Equal(100, dst[0]);
            Assert.Equal(150, dst[1]);
            Assert.Equal(200, dst[2]);
        }

        // ------------------------------------------------------------------ AnimatedGifEncoder

        [Fact]
        public void AnimatedGifEncoderWritesDecodableMultiFrameGifAndRespectsMaxBytes()
        {
            const int w = 64, h = 64;
            var frames = new List<GifFrame>();
            for (int f = 0; f < 8; f++)
            {
                var bgra = new byte[w * h * 4];
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int idx = (y * w + x) * 4;
                        bool stripe = ((x + f * 7) / 8 + (y / 8)) % 2 == 0;
                        bgra[idx] = stripe ? (byte)(20 + f * 25) : (byte)220;
                        bgra[idx + 1] = stripe ? (byte)180 : (byte)(40 + f * 20);
                        bgra[idx + 2] = (byte)((x * 4 + y * 2) & 0xFF);
                        bgra[idx + 3] = 255;
                    }
                frames.Add(new GifFrame(bgra, w, h, 10));
            }

            Assert.True(AnimatedGifEncoder.EncodeWithinLimit(frames, null, out byte[] full, out int fw, out int fh, out int fc));
            Assert.Equal(w, fw);
            Assert.Equal(h, fh);
            Assert.Equal(8, fc);
            Assert.Equal("GIF89a", Encoding.ASCII.GetString(full, 0, 6));
            Assert.Contains("NETSCAPE2.0", Encoding.ASCII.GetString(full));
            Assert.Equal(0x3B, full[full.Length - 1]);

            using (var ms = new MemoryStream(full))
            using (var img = Image.FromStream(ms))
            {
                Assert.Equal(w, img.Width);
                Assert.Equal(h, img.Height);
                Assert.Equal(8, img.GetFrameCount(FrameDimension.Time));
            }

            // Tight maxBytes limit succeeds via reduction ladder and strictly obeys the cap.
            int cap = Math.Max(400, full.Length / 2);
            Assert.True(AnimatedGifEncoder.EncodeWithinLimit(frames, cap, out byte[] limited, out _, out _, out _));
            Assert.True(limited.Length <= cap);

            // Impossible tiny limit returns false cleanly.
            Assert.False(AnimatedGifEncoder.EncodeWithinLimit(frames, 64, out _, out _, out _, out _));
        }

        // ------------------------------------------------------------------ AppCommandsRecord

        [Fact]
        public void PointerDefaultsToTrueAndAcceptsExplicitFalse()
        {
            var host = new FakeRecordHost();
            host.Windows.Add(Notepad(new IntPtr(10)));

            AppCommandResponse started = Run(host, "record", "start", "--program", "notepad", "--out", @"C:\out\demo.mp4");
            Assert.Equal(0, started.ExitCode);
            Assert.Equal("accepted", started.Status);
            Assert.True(host.StartedPlan!.Pointer);
            Assert.Equal(RecordingMath.DefaultMp4Fps, host.StartedPlan.Fps);

            var host2 = new FakeRecordHost();
            host2.Windows.Add(Notepad(new IntPtr(10)));
            AppCommandResponse startedNoPtr = Run(host2, "record", "start", "--program", "notepad", "--pointer", "false", "--out", @"C:\out\demo.mp4");
            Assert.Equal(0, startedNoPtr.ExitCode);
            Assert.False(host2.StartedPlan!.Pointer);
        }

        [Fact]
        public void ValidationRejectsConflictsAndBadRanges()
        {
            var host = new FakeRecordHost();
            host.Windows.Add(Notepad(new IntPtr(10)));

            // Missing target
            Assert.Equal(10, Run(host, "record", "start", "--out", @"C:\out\a.mp4").ExitCode);
            // Both window and region
            Assert.Equal(10, Run(host, "record", "start", "--program", "notepad", "--region", "0,0,100,100", "--out", @"C:\out\a.mp4").ExitCode);
            // Bad region
            Assert.Equal(10, Run(host, "record", "region", "--region", "0,0,8,8", "--seconds", "3", "--out", @"C:\out\a.mp4").ExitCode);
            // --max-bytes on MP4 refused
            Assert.Equal(10, Run(host, "record", "window", "--program", "notepad", "--seconds", "3", "--max-bytes", "50000", "--out", @"C:\out\a.mp4").ExitCode);
            // --covered / --client-only on region refused
            Assert.Equal(10, Run(host, "record", "start", "--region", "0,0,100,100", "--covered", "--out", @"C:\out\a.mp4").ExitCode);
            Assert.Equal(10, Run(host, "record", "start", "--region", "0,0,100,100", "--client-only", "--out", @"C:\out\a.mp4").ExitCode);
            // Extension / --format conflict
            Assert.Equal(10, Run(host, "record", "start", "--region", "0,0,100,100", "--format", "gif", "--out", @"C:\out\a.mp4").ExitCode);
            // Bad --poster extension
            Assert.Equal(10, Run(host, "record", "start", "--region", "0,0,100,100", "--poster", @"C:\out\p.bmp", "--out", @"C:\out\a.mp4").ExitCode);
            // Out of range fps / seconds / width
            Assert.Equal(10, Run(host, "record", "region", "--region", "0,0,100,100", "--seconds", "301", "--out", @"C:\out\a.mp4").ExitCode);
            Assert.Equal(10, Run(host, "record", "region", "--region", "0,0,100,100", "--seconds", "3", "--fps", "60", "--out", @"C:\out\a.mp4").ExitCode);
            Assert.Equal(10, Run(host, "record", "region", "--region", "0,0,100,100", "--seconds", "3", "--width", "32", "--out", @"C:\out\a.mp4").ExitCode);
        }

        [Fact]
        public void OutDisciplineAndNeverEchoesPaths()
        {
            var host = new FakeRecordHost();
            host.Fs.Files.Add(@"C:\out\existing.mp4");

            AppCommandResponse missingDir = Run(host, "record", "region", "--region", "0,0,100,100", "--seconds", "2", "--out", @"C:\secret-folder\a.mp4");
            Assert.Equal(11, missingDir.ExitCode);
            Assert.Equal(AppCommandReasons.TargetMissing, missingDir.Reason);
            Assert.DoesNotContain("secret-folder", missingDir.Message);

            AppCommandResponse exists = Run(host, "record", "region", "--region", "0,0,100,100", "--seconds", "2", "--out", @"C:\out\existing.mp4");
            Assert.Equal(11, exists.ExitCode);
            Assert.Equal(AppCommandReasons.Exists, exists.Reason);
            Assert.DoesNotContain("existing.mp4", exists.Message);

            AppCommandResponse folder = Run(host, "record", "region", "--region", "0,0,100,100", "--seconds", "2", "--out", @"C:\out\");
            Assert.Equal(10, folder.ExitCode);
            Assert.Equal(AppCommandReasons.BadArgument, folder.Reason);

            host.WaitOutcome = new RecordSessionOutcome
            {
                Kind = RecordOutcomeKind.Success,
                SavedTo = @"C:\out\existing.mp4",
                DurationMs = 2000,
                SizeBytes = 12345,
                Frames = 30,
                Width = 100,
                Height = 100,
                Format = RecordingFormat.Mp4,
                StoppedReason = RecordingStoppedReason.Completed,
            };
            AppCommandResponse overwritten = Run(host, "record", "region", "--region", "0,0,100,100", "--seconds", "2", "--out", @"C:\out\existing.mp4", "--overwrite");
            Assert.Equal(0, overwritten.ExitCode);
        }

        [Fact]
        public void WindowMatchingAndElevationAndBusyAreHandled()
        {
            var host = new FakeRecordHost();

            // 0 matches -> 11 target-missing
            AppCommandResponse none = Run(host, "record", "window", "--program", "notepad", "--seconds", "2", "--out", @"C:\out\a.mp4");
            Assert.Equal(11, none.ExitCode);
            Assert.Equal(AppCommandReasons.TargetMissing, none.Reason);

            // >1 matches -> 10 bad-argument
            host.Windows.Add(Notepad(new IntPtr(1)));
            host.Windows.Add(Notepad(new IntPtr(2)));
            Assert.Equal(10, Run(host, "record", "window", "--program", "notepad", "--seconds", "2", "--out", @"C:\out\a.mp4").ExitCode);

            // Minimized -> 11 target-missing
            host.Windows.Clear();
            host.Windows.Add(Notepad(new IntPtr(1), minimized: true));
            Assert.Equal(11, Run(host, "record", "window", "--program", "notepad", "--seconds", "2", "--out", @"C:\out\a.mp4").ExitCode);

            // Elevated + --covered -> 12 elevation
            host.Windows.Clear();
            host.Windows.Add(Notepad(new IntPtr(1), minimized: false));
            host.Elevated.Add(new IntPtr(1));
            AppCommandResponse elev = Run(host, "record", "window", "--program", "notepad", "--covered", "--seconds", "2", "--out", @"C:\out\a.mp4");
            Assert.Equal(12, elev.ExitCode);
            Assert.Equal(AppCommandReasons.Elevation, elev.Reason);

            // Busy -> 11 busy
            host.Elevated.Clear();
            host.Busy = true;
            AppCommandResponse busy = Run(host, "record", "window", "--program", "notepad", "--seconds", "2", "--out", @"C:\out\a.mp4");
            Assert.Equal(11, busy.ExitCode);
            Assert.Equal(AppCommandReasons.Busy, busy.Reason);
        }

        [Fact]
        public void DiskFullPreservesPartialDataWithExit13()
        {
            var host = new FakeRecordHost();
            host.Windows.Add(Notepad(new IntPtr(10)));
            host.WaitOutcome = new RecordSessionOutcome
            {
                Kind = RecordOutcomeKind.DiskFull,
                SavedTo = @"C:\out\demo.mp4",
                DurationMs = 3100,
                SizeBytes = 98765,
                Frames = 46,
                Width = 800,
                Height = 600,
                Format = RecordingFormat.Mp4,
                StoppedReason = RecordingStoppedReason.DiskFull,
                Partial = true,
            };

            AppCommandResponse res = Run(host, "record", "window", "--program", "notepad", "--seconds", "10", "--out", @"C:\out\demo.mp4");
            Assert.Equal(13, res.ExitCode);
            Assert.Equal(AppCommandReasons.NoSpace, res.Reason);
            Assert.NotNull(res.Data);
            Assert.Equal(@"C:\out\demo.mp4", res.Data!["savedTo"]);
            Assert.Equal(3100, res.Data["durationMs"]);
            Assert.Equal(98765L, res.Data["sizeBytes"]);
            Assert.Equal("disk-full", res.Data["stoppedReason"]);
            Assert.Equal(true, res.Data["partial"]);
        }

        [Fact]
        public void StopAndStatusReflectRecordingLifecycle()
        {
            var host = new FakeRecordHost();

            AppCommandResponse idleStatus = Run(host, "record", "status");
            Assert.Equal(0, idleStatus.ExitCode);
            Assert.Equal(false, idleStatus.Data!["recording"]);
            Assert.Equal("idle", idleStatus.Data["state"]);

            AppCommandResponse idleStop = Run(host, "record", "stop");
            Assert.Equal(11, idleStop.ExitCode);
            Assert.Equal(AppCommandReasons.TargetMissing, idleStop.Reason);

            host.StatusToReturn = new RecordStatusSnapshot
            {
                State = RecordingLifecycleState.Recording,
                RecordingId = "rec-1",
                TargetKind = RecordingTargetKind.Window,
                Format = RecordingFormat.Gif,
                Fps = 10,
                Width = 640,
                Height = 480,
                Frames = 25,
                ElapsedMs = 2500,
                OutputPath = @"C:\out\clip.gif",
            };
            AppCommandResponse activeStatus = Run(host, "record", "status");
            Assert.Equal(0, activeStatus.ExitCode);
            Assert.Equal(true, activeStatus.Data!["recording"]);
            Assert.Equal("recording", activeStatus.Data["state"]);
            Assert.Equal(25, activeStatus.Data["frames"]);

            host.StopOutcome = new RecordSessionOutcome
            {
                Kind = RecordOutcomeKind.Success,
                SavedTo = @"C:\out\clip.gif",
                DurationMs = 2500,
                SizeBytes = 54321,
                Frames = 25,
                Width = 640,
                Height = 480,
                Format = RecordingFormat.Gif,
                StoppedReason = RecordingStoppedReason.StoppedEarly,
            };
            AppCommandResponse stopped = Run(host, "record", "stop");
            Assert.Equal(0, stopped.ExitCode);
            Assert.Equal("stopped", stopped.Data!["stoppedReason"]);
            Assert.Equal(54321L, stopped.Data["sizeBytes"]);
        }

        // ------------------------------------------------------------------ Manifest

        [Fact]
        public void ManifestDeclaresAllFiveRecordVerbsAtVersion114WithoutRemote()
        {
            AppCommandManifest m = AppCommandManifest.Shipped;
            Assert.Equal("1.27", m.CliVersion);
            string rawJson = File.ReadAllText(Path.Combine(Repo, "docs", "cli-commands.json"));
            Assert.Contains("\"cliVersion\": \"1.27\"", rawJson);

            foreach (string verb in Verbs)
            {
                AppCommandSpec? spec = m.Find(verb);
                Assert.NotNull(spec);
                Assert.Equal("refuse", spec!.ColdStart);
                Assert.Equal("always", spec.Forward);
                Assert.Null(spec.RemoteConfirm);
                Assert.Equal("1.14", spec.Since);

                if (verb == "record stop" || verb == "record status")
                    Assert.Equal("safe", spec.Risk);
                else
                    Assert.Equal("reads-user-data", spec.Risk);

                if (verb == "record start")
                    Assert.Equal("accepted", spec.Wait);
                else
                    Assert.Equal("done", spec.Wait);
            }
        }
    }
}
