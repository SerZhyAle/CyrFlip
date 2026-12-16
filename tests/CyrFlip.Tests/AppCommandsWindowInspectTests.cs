using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CyrFlip;
using Xunit;

namespace CyrFlip.Tests
{
    public class AppCommandsWindowInspectTests
    {
        private static string T(string en) => en;

        private sealed class FakeInspectHost : IWindowInspectCommandHost
        {
            public readonly List<DesktopWindowInfo> Windows = new List<DesktopWindowInfo>();
            public readonly HashSet<IntPtr> ReadyHandles = new HashSet<IntPtr>();
            public readonly HashSet<IntPtr> ElevatedHandles = new HashSet<IntPtr>();
            public readonly Dictionary<IntPtr, List<WindowControlInfo>> ControlsByHandle =
                new Dictionary<IntPtr, List<WindowControlInfo>>();
            public WindowReadStatus? ReadStatusOverride;
            public bool ReadTraversalTruncated;
            public long ClockMs;
            public int Polls;
            public Action<int>? OnPoll;

            public IReadOnlyList<DesktopWindowInfo> VisibleWindows()
            {
                Polls++;
                OnPoll?.Invoke(Polls);
                return Windows.ToList();
            }

            public bool IsWindowReady(IntPtr window) => ReadyHandles.Contains(window);

            public bool IsWindowElevated(IntPtr window) => ElevatedHandles.Contains(window);

            public WindowReadResult ReadWindow(IntPtr window, CancellationToken token)
            {
                if (token.IsCancellationRequested) return WindowReadResult.Fail(WindowReadStatus.TimedOut);
                if (ReadStatusOverride.HasValue && ReadStatusOverride.Value != WindowReadStatus.Ok)
                    return WindowReadResult.Fail(ReadStatusOverride.Value);
                return ControlsByHandle.TryGetValue(window, out List<WindowControlInfo>? list)
                    ? WindowReadResult.Ok(list, ReadTraversalTruncated)
                    : WindowReadResult.Ok(Array.Empty<WindowControlInfo>(), ReadTraversalTruncated);
            }

            public long ElapsedMs() => ClockMs;

            public Task DelayAsync(int milliseconds, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                ClockMs += milliseconds;
                return Task.CompletedTask;
            }
        }

        private static WindowControlInfo Ctrl(string kind, string name, int depth = 0, bool enabled = true,
            bool isPassword = false, string? value = null, string? state = null, string? automationId = null,
            int x = 10, int y = 20, int w = 100, int h = 24, bool offscreen = false)
            => new WindowControlInfo(kind, name, depth, enabled, isPassword, value, state, automationId,
                x, y, w, h, offscreen);

        private static DesktopWindowInfo Win(long handle, uint pid, string title, string program,
            int x = 10, int y = 20, int w = 800, int h = 600,
            bool minimized = false, int screen = 1, bool primary = true)
            => new DesktopWindowInfo(new IntPtr(handle), pid, title, program, x, y, w, h, minimized, screen, primary);

        private static AppCommandInvocation Inv(params string[] args)
        {
            AppCommandLineResult parsed = AppCommandLine.Parse(args);
            Assert.True(parsed.Kind == AppCommandLineKind.Command, "the parser refused: " + parsed.Message);
            return parsed.Invocation!;
        }

        // ------------------------------------------------------------------ manifest and parser

        [Fact]
        public void TheManifestDeclaresWindowListAndWindowWait()
        {
            AppCommandSpec? list = AppCommandManifest.Shipped.Find("window list");
            Assert.NotNull(list);
            Assert.Equal("reads-user-data", list!.Risk);
            // CYRFLP-0224, APP-COMMANDS 0.7 section 11: a looking verb runs in the caller's own process.
            Assert.Equal("oneshot", list.ColdStart);
            Assert.Equal("never", list.Forward);
            Assert.Equal("done", list.Wait);
            Assert.Equal(5000, list.TimeoutMs);
            Assert.True(list.Idempotent);
            Assert.Equal("int", list.Arg("window-pid")!.Kind);
            Assert.Equal("string", list.Arg("window-title")!.Kind);
            Assert.Equal("string", list.Arg("program")!.Kind);

            AppCommandSpec? wait = AppCommandManifest.Shipped.Find("window wait");
            Assert.NotNull(wait);
            Assert.Equal("reads-user-data", wait!.Risk);
            Assert.Equal("oneshot", wait.ColdStart);
            Assert.Equal("never", wait.Forward);
            Assert.Equal("done", wait.Wait);
            Assert.Equal(130000, wait.TimeoutMs);
            Assert.True(wait.Idempotent);
            Assert.Equal("int", wait.Arg("window-pid")!.Kind);
            Assert.Equal("string", wait.Arg("window-title")!.Kind);
            Assert.Equal("string", wait.Arg("program")!.Kind);
            Assert.Equal("int", wait.Arg("timeout-ms")!.Kind);
        }

        [Fact]
        public void TheParserRefusesUnknownOptionsAndBadNumbers()
        {
            Assert.Equal(AppCommandReasons.BadArgument,
                AppCommandLine.Parse(new[] { "window", "list", "--bogus" }).Reason);
            Assert.Equal(AppCommandReasons.BadArgument,
                AppCommandLine.Parse(new[] { "window", "list", "--window-pid", "abc" }).Reason);
            Assert.Equal(AppCommandReasons.BadArgument,
                AppCommandLine.Parse(new[] { "window", "wait", "--timeout-ms", "fast" }).Reason);
        }

        [Fact]
        public void TheRiskGateBlocksBothVerbsWhileTheSettingIsOff()
        {
            AppCommandSpec list = AppCommandManifest.Shipped.Find("window list")!;
            AppCommandSpec wait = AppCommandManifest.Shipped.Find("window wait")!;

            AppCommandResponse? refusedList = AppCommandVerbs.RiskGate(list, settingOn: false, legacy: false, T);
            Assert.NotNull(refusedList);
            Assert.Equal(12, refusedList!.ExitCode);
            Assert.Equal(AppCommandReasons.SwitchOff, refusedList.Reason);

            AppCommandResponse? refusedWait = AppCommandVerbs.RiskGate(wait, settingOn: false, legacy: false, T);
            Assert.NotNull(refusedWait);
            Assert.Equal(12, refusedWait!.ExitCode);
            Assert.Equal(AppCommandReasons.SwitchOff, refusedWait.Reason);

            Assert.Null(AppCommandVerbs.RiskGate(list, settingOn: true, legacy: false, T));
            Assert.Null(AppCommandVerbs.RiskGate(wait, settingOn: true, legacy: false, T));
        }

        // ------------------------------------------------------------------ window list

        [Fact]
        public void WindowListReturnsFullGeometryAndFilters()
        {
            var host = new FakeInspectHost();
            host.Windows.Add(Win(1, 100, "Settings - CyrFlip", "CyrFlip", 50, 60, 900, 700, false, 1, true));
            host.Windows.Add(Win(2, 200, "Untitled - Notepad", "notepad", 100, 120, 640, 480, true, 2, false));
            host.Windows.Add(Win(3, 200, "Find", "notepad", 150, 160, 300, 200, false, 2, false));

            AppCommandResponse all = AppCommandsWindowInspect.WindowList(Inv("window", "list"), host, T);
            Assert.Equal("done", all.Status);
            Assert.Equal(0, all.ExitCode);
            Assert.Equal(3, all.Data!["count"]);
            Assert.Equal(3, all.Data["total"]);
            Assert.Equal(false, all.Data["truncated"]);

            var list = (object[])all.Data["windows"];
            Assert.Equal(3, list.Length);
            var second = (Dictionary<string, object>)list[1];
            Assert.Equal("Untitled - Notepad", second["title"]);
            Assert.Equal("notepad", second["program"]);
            Assert.Equal(200, second["pid"]);
            Assert.Equal(100, second["x"]);
            Assert.Equal(120, second["y"]);
            Assert.Equal(640, second["width"]);
            Assert.Equal(480, second["height"]);
            Assert.Equal(true, second["minimized"]);
            Assert.Equal(2, second["screen"]);
            Assert.Equal(false, second["primaryScreen"]);

            AppCommandResponse byProgramAndTitle = AppCommandsWindowInspect.WindowList(
                Inv("window", "list", "--program", "NOTE", "--window-title", "untitled"), host, T);
            Assert.Equal(1, byProgramAndTitle.Data!["count"]);
            Assert.Equal(1, byProgramAndTitle.Data["total"]);

            AppCommandResponse empty = AppCommandsWindowInspect.WindowList(
                Inv("window", "list", "--window-pid", "99999"), host, T);
            Assert.Equal(0, empty.ExitCode);
            Assert.Equal(0, empty.Data!["count"]);
            Assert.Equal(0, empty.Data["total"]);
            Assert.Equal(false, empty.Data["truncated"]);
        }

        [Fact]
        public void WindowListTruncatesAtResponseBoundAndRefusesInvalidFilters()
        {
            var host = new FakeInspectHost();
            string longTitle = new string('W', 250);
            for (int i = 1; i <= 250; i++)
                host.Windows.Add(Win(i, (uint)(1000 + i), longTitle + " " + i, "prog", screen: 1, primary: true));

            AppCommandResponse res = AppCommandsWindowInspect.WindowList(Inv("window", "list"), host, T);
            Assert.Equal(0, res.ExitCode);
            Assert.Equal(true, res.Data!["truncated"]);
            int count = (int)res.Data["count"];
            Assert.True(count > 0 && count < 250);
            Assert.Equal(250, res.Data["total"]);

            AppCommandResponse badPid = AppCommandsWindowInspect.WindowList(
                Inv("window", "list", "--window-pid", "0"), host, T);
            Assert.Equal(10, badPid.ExitCode);
            Assert.Equal(AppCommandReasons.BadArgument, badPid.Reason);

            AppCommandResponse blankTitle = AppCommandsWindowInspect.WindowList(
                Inv("window", "list", "--window-title", "   "), host, T);
            Assert.Equal(10, blankTitle.ExitCode);

            AppCommandResponse blankProgram = AppCommandsWindowInspect.WindowList(
                Inv("window", "list", "--program", "   "), host, T);
            Assert.Equal(10, blankProgram.ExitCode);
        }

        // ------------------------------------------------------------------ window wait

        [Fact]
        public async Task WindowWaitSucceedsWhenWindowAppearsAndBecomesReady()
        {
            int savedPoll = AppCommandsWindowInspect.PollIntervalMs;
            AppCommandsWindowInspect.PollIntervalMs = 25;
            try
            {
                var host = new FakeInspectHost();
                // Poll 1: absent; Poll 2: minimized; Poll 3: visible but not ready; Poll 4: ready.
                host.OnPoll = poll =>
                {
                    host.Windows.Clear();
                    if (poll == 2)
                        host.Windows.Add(Win(42, 700, "Demo Window", "demo", minimized: true));
                    else if (poll >= 3)
                        host.Windows.Add(Win(42, 700, "Demo Window", "demo", minimized: false));
                    if (poll >= 4)
                        host.ReadyHandles.Add(new IntPtr(42));
                };

                AppCommandResponse res = await AppCommandsWindowInspect.WindowWait(
                    Inv("window", "wait", "--program", "demo", "--timeout-ms", "1000"), host, T, CancellationToken.None);

                Assert.Equal("done", res.Status);
                Assert.Equal(0, res.ExitCode);
                Assert.Equal("Demo Window", res.Data!["title"]);
                Assert.Equal(700, res.Data["pid"]);
                Assert.True((int)res.Data["elapsedMs"] > 0);
                Assert.Equal(4, host.Polls);
            }
            finally
            {
                AppCommandsWindowInspect.PollIntervalMs = savedPoll;
            }
        }

        [Fact]
        public async Task WindowWaitAnswersTargetMissingOnTimeoutAndTimeoutOnCancelledToken()
        {
            int savedPoll = AppCommandsWindowInspect.PollIntervalMs;
            AppCommandsWindowInspect.PollIntervalMs = 50;
            try
            {
                var host = new FakeInspectHost();
                AppCommandResponse missed = await AppCommandsWindowInspect.WindowWait(
                    Inv("window", "wait", "--window-title", "NeverAppears", "--timeout-ms", "150"),
                    host, T, CancellationToken.None);

                Assert.Equal("failed", missed.Status);
                Assert.Equal(11, missed.ExitCode);
                Assert.Equal(AppCommandReasons.TargetMissing, missed.Reason);
                Assert.DoesNotContain("NeverAppears", missed.Message);

                using var cts = new CancellationTokenSource();
                cts.Cancel();
                AppCommandResponse cancelled = await AppCommandsWindowInspect.WindowWait(
                    Inv("window", "wait", "--window-title", "Anything"), host, T, cts.Token);
                Assert.Equal(2, cancelled.ExitCode);
                Assert.Equal(AppCommandReasons.Timeout, cancelled.Reason);
            }
            finally
            {
                AppCommandsWindowInspect.PollIntervalMs = savedPoll;
            }
        }

        [Fact]
        public async Task WindowWaitRefusesMissingFiltersAndOutOfRangeTimeout()
        {
            var host = new FakeInspectHost();
            AppCommandResponse noFilter = await AppCommandsWindowInspect.WindowWait(Inv("window", "wait"), host, T, CancellationToken.None);
            Assert.Equal(10, noFilter.ExitCode);
            Assert.Equal(AppCommandReasons.BadArgument, noFilter.Reason);

            AppCommandResponse tooSmall = await AppCommandsWindowInspect.WindowWait(
                Inv("window", "wait", "--program", "app", "--timeout-ms", "50"), host, T, CancellationToken.None);
            Assert.Equal(10, tooSmall.ExitCode);

            AppCommandResponse tooLarge = await AppCommandsWindowInspect.WindowWait(
                Inv("window", "wait", "--program", "app", "--timeout-ms", "120001"), host, T, CancellationToken.None);
            Assert.Equal(10, tooLarge.ExitCode);
        }

        // ------------------------------------------------------------------ covered capture pixel & crop helpers

        [Fact]
        public void WindowCaptureAnalysisDetectsUntouchedBlackAndRenderedFrames()
        {
            byte[] canary = { 255, 0, 255, 255, 255, 0, 255, 255 };
            Assert.Equal(CoveredFrameState.Untouched, WindowCaptureAnalysis.AnalyzePixels(canary, 2, 1, 255, 0, 255));

            byte[] black = { 0, 0, 0, 255, 0, 0, 0, 255 };
            Assert.Equal(CoveredFrameState.AllBlack, WindowCaptureAnalysis.AnalyzePixels(black, 2, 1, 255, 0, 255));

            byte[] painted = { 255, 0, 255, 255, 12, 34, 56, 255 };
            Assert.Equal(CoveredFrameState.Ok, WindowCaptureAnalysis.AnalyzePixels(painted, 2, 1, 255, 0, 255));
        }

        [Fact]
        public void FrameCropInWindowCropsDwmBordersAndFallsBackSafely()
        {
            var winRect = new Rectangle(100, 200, 814, 607);
            var dwmRect = new Rectangle(107, 200, 800, 600);
            Rectangle crop = WindowCaptureAnalysis.FrameCropInWindow(winRect, dwmRect);
            Assert.Equal(new Rectangle(7, 0, 800, 600), crop);

            Rectangle fallback = WindowCaptureAnalysis.FrameCropInWindow(winRect, Rectangle.Empty);
            Assert.Equal(new Rectangle(0, 0, 814, 607), fallback);

            Rectangle disjoint = WindowCaptureAnalysis.FrameCropInWindow(winRect, new Rectangle(2000, 2000, 100, 100));
            Assert.Equal(new Rectangle(0, 0, 814, 607), disjoint);
        }

        [Fact]
        public void RenderFactorComputesRatioForDpiVirtualizedWindowsAndFallsBackOnUnknownDpi()
        {
            Assert.Equal(1.0, WindowCaptureAnalysis.RenderFactor(96, 96), 4);
            Assert.Equal(1.75, WindowCaptureAnalysis.RenderFactor(168, 96), 4);
            Assert.Equal(1.5, WindowCaptureAnalysis.RenderFactor(144, 96), 4);
            Assert.Equal(96.0 / 144.0, WindowCaptureAnalysis.RenderFactor(96, 144), 4);
            Assert.Equal(1.0, WindowCaptureAnalysis.RenderFactor(0, 96), 4);
            Assert.Equal(1.0, WindowCaptureAnalysis.RenderFactor(168, 0), 4);

            Assert.False(WindowCaptureAnalysis.IsVirtualized(1.0));
            Assert.False(WindowCaptureAnalysis.IsVirtualized(0.0));
            Assert.False(WindowCaptureAnalysis.IsVirtualized(double.NaN));
            Assert.False(WindowCaptureAnalysis.IsVirtualized(double.PositiveInfinity));
            Assert.True(WindowCaptureAnalysis.IsVirtualized(1.75));
            Assert.True(WindowCaptureAnalysis.IsVirtualized(96.0 / 144.0));
        }

        [Fact]
        public void RawRenderSizeScalesVirtualizedWindowsPrefersCloseLogicalSizeAndGuardsBounds()
        {
            Assert.Equal(new Size(800, 600), WindowCaptureAnalysis.RawRenderSize(800, 600, 1.0));
            Assert.Equal(new Size(400, 300), WindowCaptureAnalysis.RawRenderSize(700, 525, 1.75));
            // 1 px rounding drift in physical bounds: exact logical size wins when within 2 px.
            Assert.Equal(new Size(400, 300), WindowCaptureAnalysis.RawRenderSize(701, 524, 1.75, 400, 300));
            // Discrepant logical size (e.g., stale or unrelated rect) falls back to scaled estimate.
            Assert.Equal(new Size(400, 300), WindowCaptureAnalysis.RawRenderSize(700, 525, 1.75, 200, 150));
            // System-aware window moved to a lower-DPI monitor (downscaled by Windows).
            Assert.Equal(new Size(1200, 900), WindowCaptureAnalysis.RawRenderSize(800, 600, 96.0 / 144.0));
            // Downscale exceeding MaxCoveredSide or invalid physical bounds is refused cleanly.
            Assert.Equal(Size.Empty, WindowCaptureAnalysis.RawRenderSize(12000, 12000, 96.0 / 144.0));
            Assert.Equal(Size.Empty, WindowCaptureAnalysis.RawRenderSize(0, 100, 1.75));
            Assert.Equal(Size.Empty, WindowCaptureAnalysis.RawRenderSize(17000, 100, 1.75));
        }

        // ------------------------------------------------------------------ window read & control matching (CYRFLP-0204)

        [Fact]
        public void TheManifestDeclaresWindowReadAndTheRunningCopysGateStillHoldsAForwardedRequest()
        {
            AppCommandSpec? read = AppCommandManifest.Shipped.Find("window read");
            Assert.NotNull(read);
            Assert.Equal("reads-user-data", read!.Risk);
            // CYRFLP-0224: the caller's own process runs it (AppCommandsLookingTests); the gate below is what the
            // running copy still answers a request an older second process forwarded.
            Assert.Equal("oneshot", read.ColdStart);
            Assert.Equal("never", read.Forward);
            Assert.Equal("done", read.Wait);
            Assert.Equal(15000, read.TimeoutMs);
            Assert.True(read.Idempotent);
            Assert.Null(read.RemoteConfirm);
            Assert.Equal("int", read.Arg("window-pid")!.Kind);
            Assert.Equal("string", read.Arg("window-title")!.Kind);
            Assert.Equal("string", read.Arg("program")!.Kind);

            AppCommandResponse? refused = AppCommandVerbs.RiskGate(read, settingOn: false, legacy: false, T);
            Assert.NotNull(refused);
            Assert.Equal(12, refused!.ExitCode);
            Assert.Equal(AppCommandReasons.SwitchOff, refused.Reason);
            Assert.Null(AppCommandVerbs.RiskGate(read, settingOn: true, legacy: false, T));
        }

        [Fact]
        public void WindowReadReturnsControlsInReadingOrderAndRedactsPasswordValues()
        {
            var host = new FakeInspectHost();
            host.Windows.Add(Win(10, 4012, "Settings - CyrFlip", "CyrFlip", 0, 0, 900, 700));
            host.ControlsByHandle[new IntPtr(10)] = new List<WindowControlInfo>
            {
                Ctrl("heading", "General", depth: 0, x: 20, y: 30, w: 200, h: 28),
                Ctrl("checkbox", "Start with Windows", depth: 1, state: "on", automationId: "chkAutostart", x: 24, y: 70, w: 220, h: 24),
                Ctrl("switch", "Enable commands", depth: 1, state: "off", x: 24, y: 100, w: 200, h: 24),
                Ctrl("button", "Save", depth: 1, enabled: true, x: 24, y: 140, w: 90, h: 30),
                Ctrl("password", "Account password", depth: 1, isPassword: true, value: "TopSecret123!", x: 24, y: 180, w: 200, h: 26),
            };

            AppCommandResponse res = AppCommandsWindowInspect.WindowRead(
                Inv("window", "read", "--window-title", "Settings"), host, T, CancellationToken.None);

            Assert.Equal("done", res.Status);
            Assert.Equal(0, res.ExitCode);
            Assert.Equal("Settings - CyrFlip", res.Data!["title"]);
            Assert.Equal("CyrFlip", res.Data["program"]);
            Assert.Equal(4012, res.Data["pid"]);
            Assert.Equal(5, res.Data["count"]);
            Assert.Equal(5, res.Data["total"]);
            Assert.Equal(false, res.Data["truncated"]);

            var list = (object[])res.Data["controls"];
            Assert.Equal(5, list.Length);
            var heading = (Dictionary<string, object>)list[0];
            Assert.Equal("heading", heading["kind"]);
            Assert.Equal("General", heading["name"]);
            var chk = (Dictionary<string, object>)list[1];
            Assert.Equal("on", chk["state"]);
            Assert.Equal("chkAutostart", chk["automationId"]);
            var pwd = (Dictionary<string, object>)list[4];
            Assert.Equal("password", pwd["kind"]);
            Assert.Equal("Account password", pwd["name"]);
            Assert.Equal(true, pwd["password"]);
            Assert.False(pwd.ContainsKey("value"));

            string json = AppCommandProtocol.Serialize(res);
            Assert.DoesNotContain("TopSecret123!", json);
        }

        [Fact]
        public void WindowReadHandlesFiltersMinimizedElevatedFailedCancelledAndTruncation()
        {
            var host = new FakeInspectHost();
            host.Windows.Add(Win(1, 100, "Alpha One", "appA"));
            host.Windows.Add(Win(2, 100, "Alpha Two", "appA"));
            host.Windows.Add(Win(3, 200, "Minimized Win", "hiddenapp", minimized: true));
            host.Windows.Add(Win(4, 300, "Admin Win", "adminapp"));
            host.ElevatedHandles.Add(new IntPtr(4));

            Assert.Equal(10, AppCommandsWindowInspect.WindowRead(Inv("window", "read"), host, T, CancellationToken.None).ExitCode);
            Assert.Equal(10, AppCommandsWindowInspect.WindowRead(Inv("window", "read", "--program", "appA"), host, T, CancellationToken.None).ExitCode);

            AppCommandResponse missing = AppCommandsWindowInspect.WindowRead(
                Inv("window", "read", "--program", "nobody"), host, T, CancellationToken.None);
            Assert.Equal(11, missing.ExitCode);
            Assert.Equal(AppCommandReasons.TargetMissing, missing.Reason);

            AppCommandResponse min = AppCommandsWindowInspect.WindowRead(
                Inv("window", "read", "--program", "hiddenapp"), host, T, CancellationToken.None);
            Assert.Equal(11, min.ExitCode);
            Assert.Equal(AppCommandReasons.TargetMissing, min.Reason);

            AppCommandResponse admin = AppCommandsWindowInspect.WindowRead(
                Inv("window", "read", "--program", "adminapp"), host, T, CancellationToken.None);
            Assert.Equal(12, admin.ExitCode);
            Assert.Equal(AppCommandReasons.Elevation, admin.Reason);

            host.ReadStatusOverride = WindowReadStatus.ReadFailed;
            AppCommandResponse failed = AppCommandsWindowInspect.WindowRead(
                Inv("window", "read", "--window-title", "Alpha One"), host, T, CancellationToken.None);
            Assert.Equal(1, failed.ExitCode);
            Assert.Equal(AppCommandReasons.Error, failed.Reason);

            using var cts = new CancellationTokenSource();
            cts.Cancel();
            AppCommandResponse timedOut = AppCommandsWindowInspect.WindowRead(
                Inv("window", "read", "--window-title", "Alpha One"), host, T, cts.Token);
            Assert.Equal(2, timedOut.ExitCode);
            Assert.Equal(AppCommandReasons.Timeout, timedOut.Reason);

            host.ReadStatusOverride = null;
            var many = new List<WindowControlInfo>();
            string text200 = new string('C', 200);
            for (int i = 0; i < 400; i++)
                many.Add(Ctrl("text", text200 + " " + i, automationId: "id_" + i));
            host.ControlsByHandle[new IntPtr(1)] = many;

            AppCommandResponse truncated = AppCommandsWindowInspect.WindowRead(
                Inv("window", "read", "--window-title", "Alpha One"), host, T, CancellationToken.None);
            Assert.Equal(0, truncated.ExitCode);
            Assert.Equal(true, truncated.Data!["truncated"]);
            int returnedCount = (int)truncated.Data["count"];
            Assert.True(returnedCount > 0 && returnedCount < 400);
            Assert.Equal(400, truncated.Data["total"]);
        }

        [Fact]
        public void WindowControlMatcherPrioritizesExactCollapsesContainersAndRejectsAmbiguity()
        {
            var controls = new List<WindowControlInfo>
            {
                Ctrl("button", "Save", depth: 1, automationId: "btnSave", x: 10, y: 10, w: 100, h: 32),
                Ctrl("text", "Save", depth: 2, x: 20, y: 15, w: 60, h: 20),
                Ctrl("button", "Save As", depth: 1, automationId: "btnSaveAs", x: 120, y: 10, w: 100, h: 32),
                Ctrl("group", "Exchange server", depth: 1, automationId: "grpExchange", x: 10, y: 60, w: 300, h: 120),
                Ctrl("checkbox", "Offscreen Check", depth: 1, x: 10, y: 200, w: 120, h: 24, offscreen: true),
                Ctrl("button", "Apply", depth: 1, x: 10, y: 240, w: 80, h: 28),
                Ctrl("button", "Apply", depth: 1, x: 100, y: 240, w: 80, h: 28),
            };

            // Exact match collapses outer button + inner text label into the outer button.
            WindowControlMatch save = WindowControlMatcher.Match(controls, "Save");
            Assert.Equal(WindowControlMatchKind.Matched, save.Kind);
            Assert.Equal("button", save.Control!.Kind);
            Assert.Equal(new Rectangle(10, 10, 100, 32), save.Control.Bounds);

            // Exact AutomationId fallback.
            WindowControlMatch byId = WindowControlMatcher.Match(controls, "grpExchange");
            Assert.Equal(WindowControlMatchKind.Matched, byId.Kind);
            Assert.Equal("Exchange server", byId.Control!.Name);

            // Unrelated duplicates stay ambiguous.
            WindowControlMatch apply = WindowControlMatcher.Match(controls, "Apply");
            Assert.Equal(WindowControlMatchKind.Ambiguous, apply.Kind);

            // Offscreen-only control is reported distinct from missing.
            WindowControlMatch off = WindowControlMatcher.Match(controls, "Offscreen Check");
            Assert.Equal(WindowControlMatchKind.OffscreenOnly, off.Kind);

            WindowControlMatch none = WindowControlMatcher.Match(controls, "DoesNotExist");
            Assert.Equal(WindowControlMatchKind.None, none.Kind);
        }

        [Fact]
        public void ControlCropHelpersComputeOnScreenAndInWindowRectangles()
        {
            var winScreen = new Rectangle(100, 200, 800, 600);
            var control = new Rectangle(120, 240, 200, 80);
            Assert.Equal(control, WindowCaptureAnalysis.ControlCropOnScreen(winScreen, control));

            var partiallyOutside = new Rectangle(850, 240, 100, 80);
            Assert.Equal(new Rectangle(850, 240, 50, 80),
                WindowCaptureAnalysis.ControlCropOnScreen(winScreen, partiallyOutside));

            Assert.Equal(Rectangle.Empty,
                WindowCaptureAnalysis.ControlCropOnScreen(winScreen, new Rectangle(1000, 200, 50, 50)));

            var rawWin = new Rectangle(93, 200, 814, 607);
            var dwmExt = new Rectangle(100, 200, 800, 600);
            Assert.Equal(new Rectangle(27, 40, 200, 80),
                WindowCaptureAnalysis.ControlCropInWindow(rawWin, dwmExt, control));
            Assert.Equal(Rectangle.Empty,
                WindowCaptureAnalysis.ControlCropInWindow(rawWin, dwmExt, new Rectangle(1200, 300, 40, 40)));
        }
    }
}
