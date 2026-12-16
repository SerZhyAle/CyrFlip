using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CyrFlip;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>
    /// Unit tests for the screen facts and temporary desktop look verbs (ticket CYRFLP-0232, <c>cliVersion</c> 1.17):
    /// <c>screen list</c>, <c>screen look</c>, and <c>screen restore</c>. Runs purely over fakes and temp files,
    /// never mutating the developer's real Windows theme, high contrast, or animations.
    /// </summary>
    public class AppCommandsScreenTests
    {
        private static string T(string en) => en;

        private static AppCommandInvocation Inv(params string[] args)
        {
            AppCommandLineResult parsed = AppCommandLine.Parse(args);
            Assert.Equal(AppCommandLineKind.Command, parsed.Kind);
            return parsed.Invocation!;
        }

        private sealed class FakeScreenListHost : IScreenListCommandHost
        {
            public ScreenSnapshot Snapshot { get; set; }

            public FakeScreenListHost(ScreenSnapshot snapshot) { Snapshot = snapshot; }

            public ScreenSnapshot ReadSnapshot() => Snapshot;
        }

        private sealed class FakeDesktopLookPlatform : IDesktopLookPlatform
        {
            public bool AppsExisted { get; set; } = true;
            public int AppsValue { get; set; } = 1;
            public bool SystemExisted { get; set; } = true;
            public int SystemValue { get; set; } = 1;
            public bool HighContrast { get; set; }
            public uint HighContrastFlags { get; set; } = 0x0002;
            public string? HighContrastScheme { get; set; }
            public bool Animations { get; set; } = true;
            public int MinAnimate { get; set; } = 1;

            public int CaptureCalls { get; private set; }
            public int ApplyCalls { get; private set; }
            public int RestoreCalls { get; private set; }
            public bool ThrowOnApply { get; set; }

            public DesktopLookBaseline CaptureBaseline(DateTime createdUtc, DateTime expiresUtc)
            {
                CaptureCalls++;
                return new DesktopLookBaseline
                {
                    SchemaVersion = 1,
                    AppsUseLightThemeExisted = AppsExisted,
                    AppsUseLightTheme = AppsValue,
                    SystemUsesLightThemeExisted = SystemExisted,
                    SystemUsesLightTheme = SystemValue,
                    HighContrast = HighContrast,
                    HighContrastFlags = HighContrastFlags,
                    HighContrastScheme = HighContrastScheme,
                    ClientAreaAnimation = Animations,
                    MinAnimate = MinAnimate,
                    CreatedUtc = CyrFlipExchangeWriter.Date(createdUtc),
                    ExpiresUtc = CyrFlipExchangeWriter.Date(expiresUtc),
                };
            }

            public DesktopLookState ReadLiveState()
                => new DesktopLookState(AppsExisted ? AppsValue != 0 : true, SystemExisted ? SystemValue != 0 : true,
                    HighContrast, Animations);

            public void Apply(DesktopLookRequest request)
            {
                ApplyCalls++;
                if (ThrowOnApply) throw new InvalidOperationException("simulated apply fault");
                if (request.AppsLight.HasValue) { AppsExisted = true; AppsValue = request.AppsLight.Value ? 1 : 0; }
                if (request.SystemLight.HasValue) { SystemExisted = true; SystemValue = request.SystemLight.Value ? 1 : 0; }
                if (request.HighContrast.HasValue) HighContrast = request.HighContrast.Value;
                if (request.Animations.HasValue) { Animations = request.Animations.Value; MinAnimate = request.Animations.Value ? 1 : 0; }
            }

            public void Restore(DesktopLookBaseline baseline)
            {
                RestoreCalls++;
                AppsExisted = baseline.AppsUseLightThemeExisted;
                AppsValue = baseline.AppsUseLightTheme;
                SystemExisted = baseline.SystemUsesLightThemeExisted;
                SystemValue = baseline.SystemUsesLightTheme;
                HighContrast = baseline.HighContrast;
                HighContrastFlags = baseline.HighContrastFlags;
                HighContrastScheme = baseline.HighContrastScheme;
                Animations = baseline.ClientAreaAnimation;
                MinAnimate = baseline.MinAnimate;
            }
        }

        private sealed class ManagerHost : IScreenLookCommandHost
        {
            private readonly DesktopLookManager _manager;
            private readonly Func<DateTime> _clock;
            public string LastNotice { get; private set; } = "";

            public ManagerHost(DesktopLookManager manager, Func<DateTime> clock)
            {
                _manager = manager;
                _clock = clock;
            }

            public ScreenLookOutcome ApplyTemporaryLook(DesktopLookRequest request, string noticeSummary)
            {
                LastNotice = noticeSummary;
                return _manager.ApplyTemporary(request, _clock());
            }

            public ScreenRestoreOutcome RestoreDesktopLook() => _manager.RestoreIfPending();
        }

        private sealed class StubScreens : IScreenshotExtrasCommandHost
        {
            public ScreenshotSaver Saver { get; } = new ScreenshotSaver();
            public CaptureStart StartRegion(Action<CaptureResult> done) => CaptureStart.OverlayFailed;
            public CaptureStart StartFull(Action<CaptureResult> done) => CaptureStart.GrabFailed;
            public void CancelRegion() { }
            public bool PutOnClipboard(byte[] png, byte[] dib) => false;
            public void CountScreenshot() { }
            public void Compact() { }
            public Task DelayAsync(int milliseconds, CancellationToken token) => Task.CompletedTask;
            public Task<TVal> RunOnUi<TVal>(Func<TVal> work) => Task.FromResult(work());
            public bool IsRemote(string path) => false;
            public IReadOnlyList<SelectionWindow> TopLevelWindows() => Array.Empty<SelectionWindow>();
            public bool AnnotateEnabled => false;
            public bool IsCaptureBusy => false;
            public CaptureStart StartWindow(IntPtr window, Action<CaptureResult> done, bool clientOnly = false) => CaptureStart.GrabFailed;
            public CaptureStart StartWindowCovered(IntPtr window, Action<CaptureResult> done, bool clientOnly = false) => CaptureStart.GrabFailed;
            public WindowReadResult ReadWindowControls(IntPtr window, CancellationToken token) => WindowReadResult.Fail(WindowReadStatus.ReadFailed);
            public CaptureStart StartWindowRegion(IntPtr window, System.Drawing.Rectangle r, Action<CaptureResult> done, bool clientOnly = false) => CaptureStart.GrabFailed;
            public CaptureStart StartWindowRegionCovered(IntPtr window, System.Drawing.Rectangle r, Action<CaptureResult> done, bool clientOnly = false) => CaptureStart.GrabFailed;
            public CaptureStart StartRegionAnnotate(Action<CaptureResult> done, Action<bool> editing) => CaptureStart.OverlayFailed;
            public void CancelAnnotateRun() { }
        }

        private sealed class StubWindows : IWindowInspectCommandHost
        {
            public IReadOnlyList<DesktopWindowInfo> VisibleWindows() => Array.Empty<DesktopWindowInfo>();
            public bool IsWindowReady(IntPtr window) => true;
            public bool IsWindowElevated(IntPtr window) => false;
            public WindowReadResult ReadWindow(IntPtr window, CancellationToken token) => WindowReadResult.Ok(Array.Empty<WindowControlInfo>());
            public long ElapsedMs() => 0;
            public Task DelayAsync(int milliseconds, CancellationToken token) => Task.CompletedTask;
        }

        // ------------------------------------------------------------------ manifest

        [Fact]
        public void ManifestDeclaresAllThreeScreenVerbsWithHonestRiskAndNoRemote()
        {
            AppCommandManifest m = AppCommandManifest.Shipped;
            Assert.Equal("1.18", m.CliVersion);

            AppCommandSpec list = m.Find("screen list")!;
            Assert.NotNull(list);
            Assert.Equal("reads-user-data", list.Risk);
            Assert.Equal("oneshot", list.ColdStart);
            Assert.Equal("never", list.Forward);
            Assert.Equal("done", list.Wait);
            Assert.True(list.Idempotent);
            Assert.False(list.Interactive);
            Assert.Null(list.RemoteConfirm);
            Assert.Equal("1.17", list.Since);
            Assert.True(AppCommandsLooking.IsLookingVerb("screen list"));

            AppCommandSpec look = m.Find("screen look")!;
            Assert.NotNull(look);
            Assert.Equal("writes-user-data", look.Risk);
            Assert.Equal("refuse", look.ColdStart);
            Assert.Equal("always", look.Forward);
            Assert.Equal("done", look.Wait);
            Assert.False(look.Idempotent);
            Assert.False(look.Interactive);
            Assert.Null(look.RemoteConfirm);
            Assert.Equal("1.17", look.Since);
            Assert.False(AppCommandsLooking.IsLookingVerb("screen look"));

            AppCommandSpec restore = m.Find("screen restore")!;
            Assert.NotNull(restore);
            Assert.Equal("writes-user-data", restore.Risk);
            Assert.Equal("oneshot", restore.ColdStart);
            Assert.Equal("always", restore.Forward);
            Assert.Equal("done", restore.Wait);
            Assert.True(restore.Idempotent);
            Assert.False(restore.Interactive);
            Assert.Null(restore.RemoteConfirm);
            Assert.Equal("1.17", restore.Since);
            Assert.False(AppCommandsLooking.IsLookingVerb("screen restore"));
        }

        // ------------------------------------------------------------------ screen list

        [Fact]
        public void ScreenListReturnsTwoMonitorsScalingWorkAreaAndDesktopLook()
        {
            var snap = new ScreenSnapshot(
                new[]
                {
                    new ScreenDisplayInfo(1, @"\\.\DISPLAY1", true, 0, 0, 2560, 1440, 0, 0, 2560, 1392, 144, 150, 125, 300),
                    new ScreenDisplayInfo(2, @"\\.\DISPLAY2", false, 2560, 0, 1920, 1080, 2560, 0, 1920, 1040, 96, 100, 100, 175),
                },
                0, 0, 4480, 1440,
                new DesktopLookState(appsLight: false, systemLight: true, highContrast: false, animations: false),
                temporaryLookActive: true,
                temporaryLookExpiresUtc: "2026-12-16T01:05:00Z");

            AppCommandResponse r = AppCommandsScreen.ScreenList(Inv("screen", "list"), new FakeScreenListHost(snap), T);

            Assert.Equal(AppCommandExit.Done, r.ExitCode);
            Assert.Equal("done", r.Status);
            Assert.Equal(2, r.Data!["count"]);
            Assert.Equal("dark", r.Data["appsTheme"]);
            Assert.Equal("light", r.Data["systemTheme"]);
            Assert.Equal(false, r.Data["highContrast"]);
            Assert.Equal(false, r.Data["animations"]);
            Assert.Equal(true, r.Data["temporaryLookActive"]);
            Assert.Equal("2026-12-16T01:05:00Z", r.Data["temporaryLookExpiresUtc"]);

            var screens = Assert.IsType<object[]>(r.Data["screens"]);
            Assert.Equal(2, screens.Length);
            var first = Assert.IsType<Dictionary<string, object>>(screens[0]);
            Assert.Equal(1, first["screen"]);
            Assert.Equal(@"\\.\DISPLAY1", first["device"]);
            Assert.Equal(true, first["primary"]);
            Assert.Equal(2560, first["width"]);
            Assert.Equal(1440, first["height"]);
            Assert.Equal(144, first["dpi"]);
            Assert.Equal(150, first["scalePercent"]);
            Assert.Equal(125, first["recommendedScalePercent"]);
            Assert.Equal(300, first["maxScalePercent"]);
            var work = Assert.IsType<Dictionary<string, object>>(first["workArea"]);
            Assert.Equal(1392, work["height"]);
        }

        [Fact]
        public void ScreenListRunsInLookingDispatcherWithoutAskingSetting()
        {
            var snap = new ScreenSnapshot(
                new[] { new ScreenDisplayInfo(1, @"\\.\DISPLAY1", true, 0, 0, 1920, 1080, 0, 0, 1920, 1040, 96, 100) },
                0, 0, 1920, 1080,
                new DesktopLookState(true, true, false, true),
                false, null);

            AppCommandResponse r = AppCommandsLooking.Run(
                Inv("screen", "list"), @"C:\work", new StubScreens(), new StubWindows(),
                () => throw new InvalidOperationException("looking verb must not ask rule-13 switch"),
                T, screenList: new FakeScreenListHost(snap));

            Assert.Equal(0, r.ExitCode);
            Assert.Equal(1, r.Data!["count"]);
            Assert.False(r.Data.ContainsKey("temporaryLookExpiresUtc"));
        }

        [Fact]
        public void ScreenInfoProbeDecodesStandardDisplayConfigScaleOffsets()
        {
            Assert.True(ScreenInfoProbe.TryDecodeScaleOffsets(-2, 0, 4, out int cur, out int rec, out int max));
            Assert.Equal(150, cur);
            Assert.Equal(150, rec);
            Assert.Equal(250, max);

            Assert.True(ScreenInfoProbe.TryDecodeScaleOffsets(-2, 0, 5, out cur, out rec, out max));
            Assert.Equal(150, cur);
            Assert.Equal(150, rec);
            Assert.Equal(300, max);

            Assert.True(ScreenInfoProbe.TryDecodeScaleOffsets(-1, 1, 2, out cur, out rec, out max));
            Assert.Equal(150, cur);
            Assert.Equal(125, rec);
            Assert.Equal(175, max);

            Assert.False(ScreenInfoProbe.TryDecodeScaleOffsets(1, 0, 2, out _, out _, out _));
            Assert.False(ScreenInfoProbe.TryDecodeScaleOffsets(-20, 0, 0, out _, out _, out _));
        }

        // ------------------------------------------------------------------ screen look & restore

        [Theory]
        [InlineData("screen|look|--theme|dark|--minutes|0")]
        [InlineData("screen|look|--theme|dark|--minutes|241")]
        [InlineData("screen|look|--minutes|5")]
        [InlineData("screen|look|--theme|dark|--apps-theme|light|--minutes|5")]
        [InlineData("screen|look|--theme|dark|--system-theme|light|--minutes|5")]
        public void ScreenLookRefusesInvalidArgumentsWithoutTouchingPlatform(string line)
        {
            string dir = TempDir();
            try
            {
                var platform = new FakeDesktopLookPlatform();
                var store = new DesktopLookStore(Path.Combine(dir, DesktopLookStore.FileName));
                var host = new ManagerHost(new DesktopLookManager(store, platform), () => new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc));

                AppCommandResponse r = AppCommandsScreen.ScreenLook(Inv(line.Split('|')), host, T);

                Assert.Equal(AppCommandExit.Usage, r.ExitCode);
                Assert.Equal(AppCommandReasons.BadArgument, r.Reason);
                Assert.Equal(0, platform.ApplyCalls);
                Assert.False(store.Exists);
            }
            finally { Cleanup(dir); }
        }

        [Fact]
        public void ScreenLookRequiresMinutesOptionAtParser()
        {
            AppCommandLineResult r = AppCommandLine.Parse(new[] { "screen", "look", "--theme", "dark" });
            Assert.Equal(AppCommandLineKind.Refused, r.Kind);
            Assert.Equal(AppCommandReasons.BadArgument, r.Reason);
        }

        [Fact]
        public void ScreenLookSavesBaselineWriteAheadAppliesAndRestoresCleanly()
        {
            string dir = TempDir();
            try
            {
                var now = new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc);
                var platform = new FakeDesktopLookPlatform
                {
                    AppsExisted = false,
                    AppsValue = 1,
                    SystemExisted = true,
                    SystemValue = 1,
                    HighContrast = false,
                    Animations = true,
                    MinAnimate = 1,
                };
                var store = new DesktopLookStore(Path.Combine(dir, DesktopLookStore.FileName));
                var manager = new DesktopLookManager(store, platform);
                var host = new ManagerHost(manager, () => now);

                AppCommandResponse applied = AppCommandsScreen.ScreenLook(
                    Inv("screen", "look", "--theme", "dark", "--animations", "false", "--minutes", "240"), host, T);

                Assert.Equal(AppCommandExit.Done, applied.ExitCode);
                Assert.True(store.Exists);
                Assert.Equal("dark", applied.Data!["appsTheme"]);
                Assert.Equal("dark", applied.Data["systemTheme"]);
                Assert.Equal(false, applied.Data["animations"]);
                Assert.Equal(240, applied.Data["minutes"]);
                Assert.Equal("2026-12-16T14:00:00Z", applied.Data["expiresUtc"]);
                Assert.Contains("dark", host.LastNotice);
                Assert.Contains("animations off", host.LastNotice);

                // Restore puts original baseline back (including absent AppsUseLightTheme) and removes the file.
                AppCommandResponse restored = AppCommandsScreen.ScreenRestore(host, T);
                Assert.Equal(AppCommandExit.Done, restored.ExitCode);
                Assert.Equal(true, restored.Data!["restored"]);
                Assert.Equal("light", restored.Data["appsTheme"]);
                Assert.Equal("light", restored.Data["systemTheme"]);
                Assert.Equal(true, restored.Data["animations"]);
                Assert.False(platform.AppsExisted);
                Assert.True(platform.SystemExisted);
                Assert.Equal(1, platform.SystemValue);
                Assert.Equal(1, platform.MinAnimate);
                Assert.False(store.Exists);

                // Second restore is idempotent.
                AppCommandResponse second = AppCommandsScreen.ScreenRestore(host, T);
                Assert.Equal(AppCommandExit.Done, second.ExitCode);
                Assert.Equal(false, second.Data!["restored"]);
                Assert.Equal(1, platform.RestoreCalls);
            }
            finally { Cleanup(dir); }
        }

        [Fact]
        public void ChainedScreenLookCallsPreserveOriginalUserBaseline()
        {
            string dir = TempDir();
            try
            {
                var t1 = new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc);
                var t2 = t1.AddMinutes(2);
                var platform = new FakeDesktopLookPlatform { AppsValue = 1, SystemValue = 1, HighContrast = false, Animations = true };
                var store = new DesktopLookStore(Path.Combine(dir, DesktopLookStore.FileName));
                var manager = new DesktopLookManager(store, platform);

                manager.ApplyTemporary(new DesktopLookRequest(appsLight: false, systemLight: false, highContrast: null, animations: null, minutes: 5), t1);
                Assert.Equal(1, platform.CaptureCalls);

                // Second call while temporary look is active must NOT overwrite the original light baseline with dark.
                manager.ApplyTemporary(new DesktopLookRequest(appsLight: null, systemLight: null, highContrast: true, animations: false, minutes: 10), t2);
                Assert.Equal(1, platform.CaptureCalls);
                Assert.True(manager.TryGetPendingExpiry(out DateTime expiry));
                Assert.Equal(t2.AddMinutes(10), expiry);

                // Simulated crash: build a brand-new manager over the same persisted file and run startup recovery.
                var afterRestart = new DesktopLookManager(store, platform);
                ScreenRestoreOutcome recovered = afterRestart.RestoreIfPending();
                Assert.True(recovered.Restored);
                Assert.Equal("light", recovered.LiveState.AppsTheme);
                Assert.Equal("light", recovered.LiveState.SystemTheme);
                Assert.False(recovered.LiveState.HighContrast);
                Assert.True(recovered.LiveState.Animations);
                Assert.False(store.Exists);
            }
            finally { Cleanup(dir); }
        }

        [Fact]
        public void CommandLogRecordsCountsAndRestoredTokenWithoutExpiresUtc()
        {
            var listOutcome = AppCommandResponse.Done("Found 2 screens.", new Dictionary<string, object> { ["count"] = 2 });
            string listLine = AppCommandsLog.Line(DateTime.Now, "screen list", "cli", 100, listOutcome);
            Assert.Contains("screen list origin=cli pid=100 status=done exit=0 count=2", listLine);

            var lookOutcome = AppCommandResponse.Done("ok", new Dictionary<string, object>
            {
                ["minutes"] = 5,
                ["expiresUtc"] = "2026-12-16T10:05:00Z",
                ["appsTheme"] = "dark",
            });
            string lookLine = AppCommandsLog.Line(DateTime.Now, "screen look", "cli", 101, lookOutcome);
            Assert.DoesNotContain("2026-12-16T10:05:00Z", lookLine);

            var restoreOutcome = AppCommandResponse.Done("ok", new Dictionary<string, object> { ["restored"] = true });
            string restoreLine = AppCommandsLog.Line(DateTime.Now, "screen restore", "cli", 102, restoreOutcome);
            Assert.Contains("restored=true", restoreLine);
        }

        private static string TempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "CyrFlipScreenTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void Cleanup(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }
}
