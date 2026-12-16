using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CyrFlip;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>
    /// The looking verbs run in the caller's own process (ticket CYRFLP-0224, APP-COMMANDS 0.7 section 11): the manifest
    /// marks exactly them <c>forward: never</c>, the dispatcher runs them over this process's hosts whatever the rule-13
    /// setting says, the one option that changes something (<c>screenshot full --clipboard</c>) still asks the setting,
    /// and their <c>app-commands.log</c> line goes straight to the file beside a running copy's writer. Scripted hosts and
    /// an in-memory file system only - no real screen, window or clipboard; the live walk with and without a running copy
    /// is the release's.
    /// </summary>
    public class AppCommandsLookingTests
    {
        private static readonly DateTime Start = new DateTime(2026, 12, 15, 21, 0, 0, DateTimeKind.Local);

        private static string T(string en) => en;

        private static AppCommandInvocation Inv(params string[] args)
        {
            AppCommandLineResult parsed = AppCommandLine.Parse(args);
            Assert.True(parsed.Kind == AppCommandLineKind.Command, "the parser refused: " + parsed.Message);
            return parsed.Invocation!;
        }

        private sealed class FakePicture : ICapturedPicture
        {
            public int Width => 40;
            public int Height => 30;
            public int Disposed;
            public byte[] EncodePng() => ScreenshotSaverCommandTests.TinyPng();
            public byte[] EncodeDib() => new byte[] { 1, 2, 3 };
            public void Dispose() => Disposed++;
        }

        private sealed class FakeScreens : IScreenshotExtrasCommandHost
        {
            public readonly ScreenshotSaverCommandTests.CommandFs Fs = new ScreenshotSaverCommandTests.CommandFs();
            public readonly FakePicture Picture = new FakePicture();
            public readonly List<SelectionWindow> Windows = new List<SelectionWindow>();
            public int FullStarts, WindowStarts, ClipboardWrites, Counted;

            public FakeScreens()
            {
                Saver = new ScreenshotSaver(Fs, () => null, () => null, TimeSpan.FromSeconds(5));
            }

            public ScreenshotSaver Saver { get; }
            public CaptureStart StartRegion(Action<CaptureResult> done) => throw new InvalidOperationException("region is never run here");
            public CaptureStart StartFull(Action<CaptureResult> done)
            {
                FullStarts++;
                done(new CaptureResult(Picture, Start));
                return CaptureStart.Started;
            }
            public void CancelRegion() { }
            public bool PutOnClipboard(byte[] png, byte[] dib) { ClipboardWrites++; return true; }
            public void CountScreenshot() => Counted++;
            public void Compact() { }
            public Task DelayAsync(int milliseconds, CancellationToken token) => Task.CompletedTask;
            public Task<TResult> RunOnUi<TResult>(Func<TResult> work) => Task.FromResult(work());
            public bool IsRemote(string path) => false;
            public IReadOnlyList<SelectionWindow> TopLevelWindows() => Windows;
            public bool AnnotateEnabled => false;
            public bool IsCaptureBusy => false;
            public CaptureStart StartWindow(IntPtr window, Action<CaptureResult> done, bool clientOnly = false)
            {
                WindowStarts++;
                done(new CaptureResult(Picture, Start));
                return CaptureStart.Started;
            }
            public CaptureStart StartWindowCovered(IntPtr window, Action<CaptureResult> done, bool clientOnly = false) => StartWindow(window, done, clientOnly);
            public WindowReadResult ReadWindowControls(IntPtr window, CancellationToken token)
                => WindowReadResult.Ok(Array.Empty<WindowControlInfo>(), false);
            public CaptureStart StartWindowRegion(IntPtr window, Rectangle controlScreenRect, Action<CaptureResult> done, bool clientOnly = false) => StartWindow(window, done, clientOnly);
            public CaptureStart StartWindowRegionCovered(IntPtr window, Rectangle controlScreenRect, Action<CaptureResult> done, bool clientOnly = false) => StartWindow(window, done, clientOnly);
            public CaptureStart StartRegionAnnotate(Action<CaptureResult> done, Action<bool> editing) => throw new InvalidOperationException("annotate is never run here");
            public void CancelAnnotateRun() { }
        }

        private sealed class FakeDesktop : IWindowInspectCommandHost
        {
            public readonly List<DesktopWindowInfo> Windows = new List<DesktopWindowInfo>();
            public readonly List<WindowControlInfo> Controls = new List<WindowControlInfo>();
            public IReadOnlyList<DesktopWindowInfo> VisibleWindows() => Windows.ToList();
            public bool IsWindowReady(IntPtr window) => true;
            public bool IsWindowElevated(IntPtr window) => false;
            public WindowReadResult ReadWindow(IntPtr window, CancellationToken token) => WindowReadResult.Ok(Controls, false);
            public long ElapsedMs() => 0;
            public Task DelayAsync(int milliseconds, CancellationToken token) => Task.CompletedTask;
        }

        /// <summary>The setting reader that fails the test when it is asked: a looking verb without a changing option never asks.</summary>
        private static bool NeverAsked() => throw new InvalidOperationException("the setting was read for a verb that only looks");

        // ------------------------------------------------------------------ the manifest

        [Fact]
        public void ExactlyTheLookingVerbsRunInTheCallersOwnProcess()
        {
            AppCommandManifest m = AppCommandManifest.Shipped;
            string[] inProcess = m.Commands.Where(c => c.Forward == "never" && !c.IsSafe).Select(c => c.Name).OrderBy(n => n).ToArray();
            Assert.Equal(AppCommandsLooking.Verbs.OrderBy(n => n).ToArray(), inProcess);
            foreach (string verb in AppCommandsLooking.Verbs)
            {
                AppCommandSpec spec = m.Find(verb)!;
                // APP-COMMANDS 0.7 section 11 item 1: oneshot, done, and the honest class - never downgraded to safe.
                Assert.Equal("oneshot", spec.ColdStart);
                Assert.Equal("done", spec.Wait);
                Assert.Equal("reads-user-data", spec.Risk);
                Assert.Null(spec.RemoteConfirm);
            }
            // The overlay a person answers and the command from another device stay with the running copy.
            foreach (string gated in new[] { "screenshot region", "device screenshot" })
            {
                Assert.False(AppCommandsLooking.IsLookingVerb(gated), gated);
                Assert.Equal("always", m.Find(gated)!.Forward);
            }
        }

        // ------------------------------------------------------------------ the dispatcher

        [Fact]
        public void WindowListAnswersWithTheSettingOffAndNeverAsksIt()
        {
            var desktop = new FakeDesktop();
            desktop.Windows.Add(new DesktopWindowInfo(new IntPtr(7), 4012, "Untitled - Notepad", "notepad", 0, 0, 640, 480, false, 1, true));

            AppCommandResponse r = AppCommandsLooking.Run(Inv("window", "list"), @"C:\work", new FakeScreens(), desktop, NeverAsked, T);

            Assert.Equal(0, r.ExitCode);
            Assert.Equal(1, r.Data!["count"]);
        }

        [Fact]
        public void ScreenshotFullWritesTheCallersFileWithTheSettingOff()
        {
            var screens = new FakeScreens();

            AppCommandResponse r = AppCommandsLooking.Run(Inv("screenshot", "full", "--out", @"C:\work\all.png"), @"C:\work",
                screens, new FakeDesktop(), NeverAsked, T);

            Assert.Equal(0, r.ExitCode);
            Assert.Equal(1, screens.FullStarts);
            Assert.True(screens.Fs.Files.ContainsKey(@"C:\work\all.png"));
            Assert.Equal(0, screens.ClipboardWrites);
        }

        [Fact]
        public void ScreenshotFullWithTheClipboardIsRefusedWhileTheSettingIsOffAndCapturesNothing()
        {
            var screens = new FakeScreens();
            int asked = 0;

            AppCommandResponse r = AppCommandsLooking.Run(Inv("screenshot", "full", "--out", @"C:\work\all.png", "--clipboard"),
                @"C:\work", screens, new FakeDesktop(), () => { asked++; return false; }, T);

            Assert.Equal(1, asked);
            Assert.Equal(12, r.ExitCode);
            Assert.Equal(AppCommandReasons.SwitchOff, r.Reason);
            Assert.Contains(AppCommandVerbs.SettingCaption, r.Message);
            Assert.Equal(0, screens.FullStarts);
            Assert.Empty(screens.Fs.Files);
        }

        [Fact]
        public void ScreenshotFullWithTheClipboardRunsWhileTheSettingIsOn()
        {
            var screens = new FakeScreens();

            AppCommandResponse r = AppCommandsLooking.Run(Inv("screenshot", "full", "--out", @"C:\work\all.png", "--clipboard", "true"),
                @"C:\work", screens, new FakeDesktop(), () => true, T);

            Assert.Equal(0, r.ExitCode);
            Assert.Equal(1, screens.ClipboardWrites);
        }

        [Fact]
        public void AnExplicitClipboardFalseIsNoChangeAndDoesNotAskTheSetting()
        {
            AppCommandResponse r = AppCommandsLooking.Run(Inv("screenshot", "full", "--out", @"C:\work\all.png", "--clipboard", "false"),
                @"C:\work", new FakeScreens(), new FakeDesktop(), NeverAsked, T);

            Assert.Equal(0, r.ExitCode);
        }

        [Fact]
        public void ScreenshotWindowCapturesTheNamedWindowWithTheSettingOff()
        {
            var screens = new FakeScreens();
            screens.Windows.Add(new SelectionWindow(new IntPtr(9), 512, "Untitled - Notepad"));

            AppCommandResponse r = AppCommandsLooking.Run(Inv("screenshot", "window", "--window-title", "notepad", "--out", @"C:\work\w.png"),
                @"C:\work", screens, new FakeDesktop(), NeverAsked, T);

            Assert.Equal(0, r.ExitCode);
            Assert.Equal(1, screens.WindowStarts);
            Assert.True(screens.Fs.Files.ContainsKey(@"C:\work\w.png"));
        }

        [Fact]
        public void WindowReadInTheCallersProcessNeverCarriesAPasswordValue()
        {
            var desktop = new FakeDesktop();
            desktop.Windows.Add(new DesktopWindowInfo(new IntPtr(7), 4012, "Sign in", "app", 0, 0, 640, 480, false, 1, true));
            desktop.Controls.Add(new WindowControlInfo("password", "Password", 0, true, true, "TopSecret123!", null, null, 1, 2, 100, 20, false));

            AppCommandResponse r = AppCommandsLooking.Run(Inv("window", "read", "--window-title", "sign in"), @"C:\work",
                new FakeScreens(), desktop, NeverAsked, T);

            Assert.Equal(0, r.ExitCode);
            Assert.DoesNotContain("TopSecret123!", AppCommandProtocol.Serialize(r));
        }

        [Fact]
        public void AVerbThatDoesNotOnlyLookIsNeverRunHere()
        {
            AppCommandResponse r = AppCommandsLooking.Run(Inv("status"), @"C:\work", new FakeScreens(), new FakeDesktop(), NeverAsked, T);

            Assert.Equal(10, r.ExitCode);
            Assert.Equal(AppCommandReasons.UnknownVerb, r.Reason);
        }

        // ------------------------------------------------------------------ the one-shot host

        [Fact]
        public async Task TheOneShotHostHasNoUiThreadNothingBusyAndNoOverlay()
        {
            var host = new OneShotScreenshotHost();

            Assert.False(host.IsCaptureBusy);
            Assert.False(host.AnnotateEnabled);
            Assert.Equal(CaptureStart.OverlayFailed, host.StartRegion(_ => throw new InvalidOperationException()));
            Assert.Equal(CaptureStart.OverlayFailed, host.StartRegionAnnotate(_ => { }, _ => { }));
            Assert.Equal(42, await host.RunOnUi(() => 42));
            Task<int> faulted = host.RunOnUi<int>(() => throw new InvalidOperationException("boom"));
            Assert.True(faulted.IsFaulted);
            await Assert.ThrowsAsync<InvalidOperationException>(() => faulted);
        }

        // ------------------------------------------------------------------ the log (APP-COMMANDS 0.7 section 11 item 3)

        [Fact]
        public async Task TheDirectLineWaitsOutAnotherWriterAndIsNotLost()
        {
            string dir = Path.Combine(Path.GetTempPath(), "cyrflip-looking-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(dir, AppCommandsLog.FileName);
            try
            {
                Assert.True(DiagnosticLog.AppendNow(path, "first"));
                // The running copy's drain holds the file as its only writer for a moment.
                var held = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
                Task release = Task.Run(() => { Thread.Sleep(60); held.Dispose(); });
                bool written = DiagnosticLog.AppendNow(path, "second");
                await release;

                Assert.True(written);
                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                Assert.Equal(new[] { "first", "second" }, lines);
                byte[] bytes = File.ReadAllBytes(path);
                // One BOM, at the start - the file stays what File.AppendAllText made of it.
                Assert.Equal(3, Encoding.UTF8.GetPreamble().Length);
                Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());
                Assert.NotEqual(0xEF, bytes[3]);
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
            }
        }

        [Fact]
        public void TheLineNamesTheVerbTheCallerAndTheOutcomeAndNothingTheCallerTyped()
        {
            AppCommandResponse outcome = AppCommandResponse.Done("Saved the capture.", new Dictionary<string, object>
            {
                ["path"] = @"C:\Users\someone\secret-plan.png", ["width"] = 40, ["height"] = 30,
            });

            string line = AppCommandsLog.Line(Start, "screenshot window", "cli", 4321, outcome);

            Assert.Equal("2026-12-15 21:00:00 - screenshot window origin=cli pid=4321 status=done exit=0", line);
            Assert.DoesNotContain("secret-plan", line);
        }

        [Fact]
        public void TheCallingProcessIsAProcessId()
        {
            uint parent = WindowInterop.ParentProcessIdOrSelf();
            Assert.True(parent > 0);
        }
    }
}
