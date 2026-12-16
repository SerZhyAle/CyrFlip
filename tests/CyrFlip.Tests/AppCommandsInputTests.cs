using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>
    /// Pure unit tests for the six real-input verbs (ticket CYRFLP-0227, APP-COMMANDS 0.8 section 12)
    /// over a scripted fake <see cref="IWindowInputCommandHost"/>. No real input is injected.
    /// </summary>
    public class AppCommandsInputTests
    {
        private static readonly string Repo = Path.GetFullPath(Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", ".."));

        private static readonly string[] Verbs =
        {
            "input keys", "input text", "input click", "input hover", "input scroll", "input drag",
        };

        private sealed class FakeSession : IInputSession
        {
            public FakeSession(InputGuard guard)
            {
                Guard = guard;
            }

            public InputGuard Guard { get; }
            public bool Disposed { get; private set; }

            public void Dispose()
            {
                Disposed = true;
            }
        }

        private sealed class FakeInputHost : IWindowInputCommandHost
        {
            public List<DesktopWindowInfo> Windows = new List<DesktopWindowInfo>();
            public HashSet<IntPtr> ElevatedWindows = new HashSet<IntPtr>();
            public bool SecureDesktop;
            public uint SelfPid = 4242;
            public Dictionary<IntPtr, WindowGeometry> Geometries = new Dictionary<IntPtr, WindowGeometry>();
            public WindowGeometry? UnminimizeResult;
            public FrontResult FrontAnswer = FrontResult.Brought;
            public IntPtr CurrentForeground;
            public WindowReadResult ReadResult = WindowReadResult.Ok(Array.Empty<WindowControlInfo>(), false);
            public bool FocusedPassword;
            public Func<int, int, bool>? PointPasswordProbe;
            public InputGuard Guard = new InputGuard();
            public FakeSession? LastSession;

            public List<string> Events = new List<string>();
            public Action<int, FakeInputHost>? BeforeEventCallback;
            public Func<char, (bool ok, int vk, bool shift, bool ctrl, bool alt)>? LayoutMapper;
            public int SentEventCount;

            public IReadOnlyList<DesktopWindowInfo> VisibleWindows() => Windows;
            public bool IsWindowElevated(IntPtr window) => ElevatedWindows.Contains(window);
            public bool IsSecureDesktopActive() => SecureDesktop;
            public uint OwnProcessId => SelfPid;

            public WindowGeometry? Measure(IntPtr window)
                => Geometries.TryGetValue(window, out WindowGeometry? g) ? g : null;

            public WindowGeometry? Unminimize(IntPtr window)
            {
                if (UnminimizeResult != null)
                {
                    Geometries[window] = UnminimizeResult;
                    return UnminimizeResult;
                }
                return Measure(window);
            }

            public FrontResult BringToFront(IntPtr window)
            {
                if (FrontAnswer != FrontResult.Refused)
                    CurrentForeground = window;
                return FrontAnswer;
            }

            public IntPtr ForegroundWindow() => CurrentForeground;

            public WindowReadResult ReadControls(IntPtr window, CancellationToken token) => ReadResult;

            public bool IsFocusedPasswordField(IntPtr window) => FocusedPassword;

            public bool IsPointPasswordField(int screenX, int screenY)
                => PointPasswordProbe != null && PointPasswordProbe(screenX, screenY);

            public IInputSession BeginSession(IntPtr targetWindow)
            {
                LastSession = new FakeSession(Guard);
                return LastSession;
            }

            public bool SendKeyEvent(int vk, bool up, bool allowAppChords)
            {
                SentEventCount++;
                BeforeEventCallback?.Invoke(SentEventCount, this);
                Events.Add($"key:{vk:X2}:{(up ? "up" : "down")}:{(allowAppChords ? "app" : "plain")}");
                return true;
            }

            public bool SendUnicodeChar(char ch)
            {
                SentEventCount++;
                BeforeEventCallback?.Invoke(SentEventCount, this);
                Events.Add($"unicode:{ch}");
                return true;
            }

            public bool TryMapLayoutKey(IntPtr window, char ch, out int vk, out bool shift, out bool ctrl, out bool alt)
            {
                if (LayoutMapper != null)
                {
                    (bool ok, int mVk, bool mShift, bool mCtrl, bool mAlt) = LayoutMapper(ch);
                    vk = mVk; shift = mShift; ctrl = mCtrl; alt = mAlt;
                    return ok;
                }
                vk = char.ToUpperInvariant(ch);
                shift = char.IsUpper(ch);
                ctrl = false;
                alt = false;
                return ch >= ' ' && ch <= '~';
            }

            public bool SendMouseMove(int screenX, int screenY)
            {
                SentEventCount++;
                BeforeEventCallback?.Invoke(SentEventCount, this);
                Events.Add($"move:{screenX},{screenY}");
                return true;
            }

            public bool SendMouseButton(InputMouseButton button, bool up)
            {
                SentEventCount++;
                BeforeEventCallback?.Invoke(SentEventCount, this);
                Events.Add($"btn:{button}:{(up ? "up" : "down")}");
                return true;
            }

            public bool SendMouseWheel(InputScrollAxis axis, int steps)
            {
                SentEventCount++;
                BeforeEventCallback?.Invoke(SentEventCount, this);
                Events.Add($"wheel:{axis}:{steps}");
                return true;
            }

            public void WaitStep(InputGuard guard, int delayMs, CancellationToken token)
            {
                Events.Add($"wait:{delayMs}");
            }
        }

        private static FakeInputHost HostWithNotepad(out IntPtr hwnd)
        {
            hwnd = new IntPtr(101);
            var host = new FakeInputHost();
            host.Windows.Add(new DesktopWindowInfo(hwnd, 500, "Untitled - Notepad", "notepad",
                100, 200, 800, 600, minimized: false, screen: 1, primaryScreen: true));
            host.Geometries[hwnd] = new WindowGeometry(
                WindowShowState.Normal, new PixelRect(100, 200, 800, 600), 780, 560, 1);
            return host;
        }

        private static AppCommandResponse Run(FakeInputHost host, string commandLine)
        {
            AppCommandLineResult parsed = AppCommandLine.Parse(commandLine.Split('|'));
            Assert.Equal(AppCommandLineKind.Command, parsed.Kind);
            InputAction? action = AppCommandsInput.ActionOf(parsed.Invocation!.Spec.Name);
            Assert.NotNull(action);
            return AppCommandsInput.Run(parsed.Invocation!, action!.Value, host, s => s, CancellationToken.None);
        }

        // ------------------------------------------------------------------ manifest

        [Fact]
        public void ManifestDeclaresAllSixInputVerbsUnderAppCommands08()
        {
            AppCommandManifest m = AppCommandManifest.Shipped;
            Assert.Equal("1.18", m.CliVersion);
            string rawJson = File.ReadAllText(Path.Combine(Repo, "docs", "cli-commands.json"));

            foreach (string verb in Verbs)
            {
                AppCommandSpec? spec = m.Find(verb);
                Assert.NotNull(spec);
                Assert.Equal("writes-user-data", spec!.Risk);
                Assert.Equal("refuse", spec.ColdStart);
                Assert.Equal("always", spec.Forward);
                Assert.Equal("done", spec.Wait);
                Assert.Null(spec.RemoteConfirm);
                Assert.False(spec.Interactive);

                int idx = rawJson.IndexOf("\"name\": \"" + verb + "\"", StringComparison.Ordinal);
                Assert.True(idx >= 0, verb + " missing in json");
                string slice = rawJson.Substring(idx, Math.Min(600, rawJson.Length - idx));
                Assert.Contains("\"target\": \"focused-window\"", slice);
            }
        }

        // ------------------------------------------------------------------ window & target matching

        [Fact]
        public void WindowMatchingHandlesZeroMultipleAndMissingFilters()
        {
            FakeInputHost empty = new FakeInputHost();
            AppCommandResponse zero = Run(empty, "input|keys|--program|notepad|--keys|Ctrl+A");
            Assert.Equal(AppCommandExit.NotReady, zero.ExitCode);
            Assert.Equal(AppCommandReasons.TargetMissing, zero.Reason);

            FakeInputHost two = HostWithNotepad(out _);
            two.Windows.Add(new DesktopWindowInfo(new IntPtr(102), 501, "Second - Notepad", "notepad",
                200, 200, 800, 600, minimized: false, screen: 1, primaryScreen: true));
            AppCommandResponse multi = Run(two, "input|keys|--program|notepad|--keys|Ctrl+A");
            Assert.Equal(AppCommandExit.Usage, multi.ExitCode);
            Assert.Equal(AppCommandReasons.BadArgument, multi.Reason);

            AppCommandResponse noFilter = Run(two, "input|keys|--keys|Ctrl+A");
            Assert.Equal(AppCommandExit.Usage, noFilter.ExitCode);
            Assert.Equal(AppCommandReasons.BadArgument, noFilter.Reason);
        }

        [Theory]
        [InlineData("input|click|--program|notepad")]
        [InlineData("input|click|--program|notepad|--control|OK|--x|10|--y|10")]
        [InlineData("input|click|--program|notepad|--x|10")]
        [InlineData("input|click|--program|notepad|--kind|button|--x|10|--y|10")]
        [InlineData("input|click|--program|notepad|--x|900|--y|10")]
        [InlineData("input|drag|--program|notepad|--from-x|10|--from-y|10")]
        [InlineData("input|keys|--program|notepad|--keys|Ctrl+BogusKey")]
        [InlineData("input|scroll|--program|notepad|--delta|0")]
        [InlineData("input|text|--program|notepad|--text|")]
        public void BadArgumentsAndOutOfFrameCoordinatesReturnUsage10(string commandLine)
        {
            FakeInputHost host = HostWithNotepad(out _);
            AppCommandResponse r = Run(host, commandLine);
            Assert.Equal(AppCommandExit.Usage, r.ExitCode);
            Assert.Equal(AppCommandReasons.BadArgument, r.Reason);
            Assert.Empty(host.Events);
        }

        // ------------------------------------------------------------------ forbidden targets (exit 12)

        [Fact]
        public void ForbiddenTargetsAreAlwaysRefusedWithExit12()
        {
            // Secure desktop
            FakeInputHost secHost = HostWithNotepad(out _);
            secHost.SecureDesktop = true;
            AppCommandResponse sec = Run(secHost, "input|keys|--program|notepad|--keys|Ctrl+A");
            Assert.Equal(AppCommandExit.Permission, sec.ExitCode);
            Assert.Equal(AppCommandReasons.SecureDesktop, sec.Reason);
            Assert.Empty(secHost.Events);

            // Elevation
            FakeInputHost elevHost = HostWithNotepad(out IntPtr hwnd);
            elevHost.ElevatedWindows.Add(hwnd);
            AppCommandResponse elev = Run(elevHost, "input|click|--program|notepad|--x|10|--y|10");
            Assert.Equal(AppCommandExit.Permission, elev.ExitCode);
            Assert.Equal(AppCommandReasons.Elevation, elev.Reason);
            Assert.Empty(elevHost.Events);

            // Own window
            FakeInputHost ownHost = HostWithNotepad(out _);
            ownHost.SelfPid = 500;
            AppCommandResponse own = Run(ownHost, "input|text|--program|notepad|--text|abc");
            Assert.Equal(AppCommandExit.Permission, own.ExitCode);
            Assert.Equal(AppCommandReasons.OwnWindow, own.Reason);
            Assert.Empty(ownHost.Events);

            // Focused password field
            FakeInputHost pwdFocusHost = HostWithNotepad(out _);
            pwdFocusHost.FocusedPassword = true;
            AppCommandResponse pwdFocus = Run(pwdFocusHost, "input|text|--program|notepad|--text|secret123");
            Assert.Equal(AppCommandExit.Permission, pwdFocus.ExitCode);
            Assert.Equal(AppCommandReasons.PasswordField, pwdFocus.Reason);
            Assert.Empty(pwdFocusHost.Events);

            // Password control targeted by --control
            FakeInputHost pwdCtrlHost = HostWithNotepad(out _);
            pwdCtrlHost.ReadResult = WindowReadResult.Ok(new[]
            {
                new WindowControlInfo("password", "Password", 1, true, isPassword: true, null, null, "pwdBox", 150, 250, 100, 25, false),
            }, false);
            AppCommandResponse pwdCtrl = Run(pwdCtrlHost, "input|click|--program|notepad|--control|pwdBox");
            Assert.Equal(AppCommandExit.Permission, pwdCtrl.ExitCode);
            Assert.Equal(AppCommandReasons.PasswordField, pwdCtrl.Reason);
            Assert.Empty(pwdCtrlHost.Events);

            // Password field under --x/--y point
            FakeInputHost pwdPtHost = HostWithNotepad(out _);
            pwdPtHost.PointPasswordProbe = (sx, sy) => sx == 150 && sy == 260;
            AppCommandResponse pwdPt = Run(pwdPtHost, "input|click|--program|notepad|--x|50|--y|60");
            Assert.Equal(AppCommandExit.Permission, pwdPt.ExitCode);
            Assert.Equal(AppCommandReasons.PasswordField, pwdPt.Reason);
            Assert.Empty(pwdPtHost.Events);
        }

        // ------------------------------------------------------------------ foreground proof & interruption

        [Fact]
        public void ForegroundRefusalBeforeStartReturnsWindowNotForeground()
        {
            FakeInputHost host = HostWithNotepad(out _);
            host.FrontAnswer = FrontResult.Refused;
            AppCommandResponse r = Run(host, "input|keys|--program|notepad|--keys|Ctrl+A");
            Assert.Equal(AppCommandExit.NotReady, r.ExitCode);
            Assert.Equal(AppCommandReasons.WindowNotForeground, r.Reason);
            Assert.Empty(host.Events);
        }

        [Fact]
        public void FocusLossMidSequenceStopsImmediatelyReleasesModifiersAndRedactsText()
        {
            FakeInputHost host = HostWithNotepad(out _);
            host.BeforeEventCallback = (count, h) =>
            {
                if (count == 2) h.CurrentForeground = new IntPtr(999);
            };
            AppCommandResponse r = Run(host, "input|text|--program|notepad|--text|TopSecretPassphrase");
            Assert.Equal(AppCommandExit.NotReady, r.ExitCode);
            Assert.Equal(AppCommandReasons.WindowNotForeground, r.Reason);
            Assert.Equal(2, r.Data!["completed"]);
            Assert.Equal(19, r.Data!["total"]);
            Assert.DoesNotContain("TopSecretPassphrase", r.Message, StringComparison.Ordinal);
            Assert.False(r.Data.ContainsKey("text"));
            Assert.True(host.LastSession!.Disposed);
        }

        [Fact]
        public void EscCancellationStopsMidSequenceAndReturnsCancelled16()
        {
            FakeInputHost host = HostWithNotepad(out _);
            host.BeforeEventCallback = (count, h) =>
            {
                if (count == 2) Assert.True(h.Guard.OnPhysicalKey(0x1B, down: true));
            };
            AppCommandResponse r = Run(host, "input|text|--program|notepad|--text|HelloWorld");
            Assert.Equal(AppCommandExit.Cancelled, r.ExitCode);
            Assert.Equal(AppCommandReasons.Cancelled, r.Reason);
            Assert.Equal("Stopped", AppCommandProtocol.VerdictFor(r.Status, r.ExitCode));
            Assert.Equal(2, r.Data!["completed"]);
            Assert.DoesNotContain("HelloWorld", r.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void PersonMouseMoveMidDragStopsReleasesHeldButtonAndReturnsInterruptedByPerson16()
        {
            FakeInputHost host = HostWithNotepad(out _);
            host.Guard.SeedMouseOrigin(500, 500);
            host.BeforeEventCallback = (count, h) =>
            {
                if (count == 4) h.Guard.OnPhysicalMouse(WindowInterop.WM_MOUSEMOVE, 512, 500);
            };
            AppCommandResponse r = Run(host, "input|drag|--program|notepad|--from-x|10|--from-y|10|--to-x|100|--to-y|100|--steps|5");
            Assert.Equal(AppCommandExit.Cancelled, r.ExitCode);
            Assert.Equal(AppCommandReasons.InterruptedByPerson, r.Reason);
            Assert.Equal("Stopped", AppCommandProtocol.VerdictFor(r.Status, r.ExitCode));
            // Button must have been released cleanly in finally even after interruption.
            Assert.Equal("btn:Left:up", host.Events.Last());
        }

        [Fact]
        public void InputGuardDistinguishesEscFromOtherKeysAndMouseThreshold()
        {
            using var guard = new InputGuard();
            guard.SeedMouseOrigin(100, 100);
            guard.OnPhysicalMouse(WindowInterop.WM_MOUSEMOVE, 102, 101);
            Assert.Equal(InputGuardState.Active, guard.State);

            guard.OnPhysicalMouse(WindowInterop.WM_MOUSEMOVE, 105, 100);
            Assert.Equal(InputGuardState.InterruptedByPerson, guard.State);

            using var keyGuard = new InputGuard();
            Assert.False(keyGuard.OnPhysicalKey(0x41, down: true)); // 'A' passes through and interrupts
            Assert.Equal(InputGuardState.InterruptedByPerson, keyGuard.State);

            using var escGuard = new InputGuard();
            Assert.True(escGuard.OnPhysicalKey(0x1B, down: true));  // Esc swallowed and cancels
            Assert.True(escGuard.OnPhysicalKey(0x1B, down: false)); // matching Esc up swallowed
            Assert.Equal(InputGuardState.Cancelled, escGuard.State);
        }

        // ------------------------------------------------------------------ verbs & math

        [Fact]
        public void InputKeysAndBothTextModesEmitExpectedEventsAndRedactedResponses()
        {
            FakeInputHost keysHost = HostWithNotepad(out _);
            AppCommandResponse keysResp = Run(keysHost, "input|keys|--program|notepad|--keys|Ctrl+Shift+F12");
            Assert.Equal(AppCommandExit.Done, keysResp.ExitCode);
            Assert.Equal("Ctrl+Shift+F12", keysResp.Data!["keys"]);
            Assert.Equal(new[]
            {
                "key:11:down:app", "key:10:down:app", "key:7B:down:app",
                "key:7B:up:app", "key:10:up:app", "key:11:up:app",
            }, keysHost.Events);

            // Unicode text mode
            FakeInputHost uniHost = HostWithNotepad(out _);
            AppCommandResponse uniResp = Run(uniHost, "input|text|--program|notepad|--text|Hi!\n");
            Assert.Equal(AppCommandExit.Done, uniResp.ExitCode);
            Assert.Equal(4, uniResp.Data!["characters"]);
            Assert.Equal("unicode", uniResp.Data!["mode"]);
            Assert.DoesNotContain("Hi!", uniResp.Message, StringComparison.Ordinal);

            // Layout-keys mode
            FakeInputHost layHost = HostWithNotepad(out _);
            layHost.LayoutMapper = ch => ch == 'a' ? (true, 0x41, false, false, false) : (false, 0, false, false, false);
            AppCommandResponse layOk = Run(layHost, "input|text|--program|notepad|--text|a|--mode|layout-keys");
            Assert.Equal(AppCommandExit.Done, layOk.ExitCode);
            Assert.Equal("layout-keys", layOk.Data!["mode"]);
            Assert.Equal(new[] { "key:41:down:plain", "key:41:up:plain" }, layHost.Events);

            FakeInputHost layFailHost = HostWithNotepad(out _);
            layFailHost.LayoutMapper = _ => (false, 0, false, false, false);
            AppCommandResponse layFail = Run(layFailHost, "input|text|--program|notepad|--text|ф|--mode|layout-keys");
            Assert.Equal(AppCommandExit.Failed, layFail.ExitCode);
        }

        [Fact]
        public void PointerVerbsResolveControlPointsAndSendExpectedEvents()
        {
            FakeInputHost host = HostWithNotepad(out _);
            host.ReadResult = WindowReadResult.Ok(new[]
            {
                new WindowControlInfo("button", "Save", 1, true, isPassword: false, null, null, "btnSave", 140, 260, 80, 40, false),
            }, false);

            AppCommandResponse clickResp = Run(host, "input|click|--program|notepad|--control|btnSave|--button|right|--double");
            Assert.Equal(AppCommandExit.Done, clickResp.ExitCode);
            Assert.Equal("Save", clickResp.Data!["control"]);
            Assert.Equal(180, clickResp.Data!["screenX"]);
            Assert.Equal(280, clickResp.Data!["screenY"]);
            Assert.Contains("move:180,280", host.Events);
            Assert.Equal(2, host.Events.Count(e => e == "btn:Right:down"));
            Assert.Equal(2, host.Events.Count(e => e == "btn:Right:up"));

            FakeInputHost hoverHost = HostWithNotepad(out _);
            AppCommandResponse hoverResp = Run(hoverHost, "input|hover|--program|notepad|--x|50|--y|60|--hold-ms|120");
            Assert.Equal(AppCommandExit.Done, hoverResp.ExitCode);
            Assert.Equal(150, hoverResp.Data!["screenX"]);
            Assert.Equal(260, hoverResp.Data!["screenY"]);
            Assert.Contains("move:150,260", hoverHost.Events);

            FakeInputHost scrollHost = HostWithNotepad(out _);
            AppCommandResponse scrollResp = Run(scrollHost, "input|scroll|--program|notepad|--delta|-2|--axis|horizontal");
            Assert.Equal(AppCommandExit.Done, scrollResp.ExitCode);
            Assert.Equal(2, scrollHost.Events.Count(e => e == "wheel:Horizontal:-1"));
        }

        [Fact]
        public void WindowInputMathHandlesMultiMonitorAndDragPaths()
        {
            // Left monitor starts at (-1920, 0), total virtual width 3840 x 1080
            (int dx, int dy) = WindowInputMath.ToVirtualDesktopAbsolute(-1920, 0, -1920, 0, 3840, 1080);
            Assert.InRange(dx, 0, 32);
            Assert.InRange(dy, 0, 64);

            (int dxMax, int dyMax) = WindowInputMath.ToVirtualDesktopAbsolute(1919, 1079, -1920, 0, 3840, 1080);
            Assert.InRange(dxMax, 65450, 65535);
            Assert.InRange(dyMax, 65450, 65535);

            IReadOnlyList<(int x, int y)> path = WindowInputMath.InterpolateDrag(10, 20, 110, 220, 4);
            Assert.Equal(4, path.Count);
            Assert.Equal((110, 220), path[3]);
        }

        [Fact]
        public void CommandLogAndResponseNeverLeakTypedTextOrWindowTitle()
        {
            FakeInputHost host = HostWithNotepad(out _);
            AppCommandResponse r = Run(host, "input|text|--program|notepad|--text|MySecretPasswordValue");
            string logLine = AppCommandsLog.Line(new DateTime(2026, 12, 15, 22, 0, 0), "input text", "cli", 1234, r);
            Assert.DoesNotContain("MySecretPasswordValue", logLine, StringComparison.Ordinal);
            Assert.DoesNotContain("Untitled", logLine, StringComparison.Ordinal);
            Assert.DoesNotContain("MySecretPasswordValue", AppCommandProtocol.Serialize(r), StringComparison.Ordinal);
        }
    }
}
