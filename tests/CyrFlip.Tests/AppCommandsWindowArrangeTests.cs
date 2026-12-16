using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using CyrFlip;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>
    /// The six arranging verbs of ticket CYRFLP-0226 over a scripted desktop: the manifest rows, the window naming and its
    /// refusals, the state verbs and their <c>changed</c> flag, <c>front</c> as one plain request that Windows may refuse,
    /// <c>place</c>'s argument rules, screens and sizes (outer and inner) with the size a window keeps, and <c>close</c>'s three
    /// endings; and the pure geometry arithmetic. No real window is touched.
    /// </summary>
    public class AppCommandsWindowArrangeTests
    {
        private static string T(string en) => en;

        private const uint AppPid = 4012;
        private static readonly string[] Verbs =
        {
            "window front", "window restore", "window minimize", "window maximize", "window place", "window close",
        };

        /// <summary>Content area = frame minus this much, as a window with a caption and thin borders has it.</summary>
        private const int NonClientWidth = 16;
        private const int NonClientHeight = 39;

        private sealed class FakeArrangeHost : IWindowArrangeCommandHost
        {
            public readonly List<DesktopWindowInfo> Windows = new List<DesktopWindowInfo>();
            public readonly HashSet<IntPtr> ElevatedHandles = new HashSet<IntPtr>();
            public readonly List<ScreenArea> ScreenList = new List<ScreenArea>();
            public readonly List<string> Calls = new List<string>();
            public readonly List<PlaceTarget> Placed = new List<PlaceTarget>();
            public WindowGeometry? Geometry = Geo(WindowShowState.Normal, 100, 100, 800, 600);
            /// <summary>When true a state change leaves the window as it is - Windows refused it.</summary>
            public bool RefuseState;
            public FrontResult FrontAnswer = FrontResult.Brought;
            /// <summary>Overrides what a placement does; the default honours the target exactly.</summary>
            public Func<PlaceTarget, WindowGeometry, WindowGeometry>? PlaceBehavior;
            public CloseOutcome Closing = new CloseOutcome(true, 120, null);
            public int CloseWaitAsked;

            public IReadOnlyList<DesktopWindowInfo> VisibleWindows() => Windows.ToList();

            public bool IsWindowElevated(IntPtr window) => ElevatedHandles.Contains(window);

            public IReadOnlyList<ScreenArea> Screens() => ScreenList.ToList();

            public WindowGeometry? Measure(IntPtr window)
            {
                Calls.Add("measure");
                return Geometry;
            }

            public WindowGeometry? SetState(IntPtr window, WindowShowRequest request)
            {
                Calls.Add("state:" + request);
                if (Geometry == null) return null;
                if (RefuseState) return Geometry;
                WindowShowState state = request == WindowShowRequest.Minimize ? WindowShowState.Minimized
                    : request == WindowShowRequest.Maximize ? WindowShowState.Maximized : WindowShowState.Normal;
                Geometry = new WindowGeometry(state, Geometry.Frame, state == WindowShowState.Minimized ? 0 : Geometry.InnerWidth,
                    state == WindowShowState.Minimized ? 0 : Geometry.InnerHeight, Geometry.Screen);
                return Geometry;
            }

            public FrontResult BringToFront(IntPtr window)
            {
                Calls.Add("front");
                return FrontAnswer;
            }

            public WindowGeometry? Place(IntPtr window, PlaceTarget target, CancellationToken token)
            {
                Calls.Add("place");
                Placed.Add(target);
                if (Geometry == null) return null;
                if (PlaceBehavior != null)
                {
                    Geometry = PlaceBehavior(target, Geometry);
                    return Geometry;
                }
                PixelRect frame = WindowArrangeMath.WantedFrame(target, Geometry);
                Geometry = new WindowGeometry(WindowShowState.Normal, frame, frame.Width - NonClientWidth,
                    frame.Height - NonClientHeight, Geometry.Screen);
                return Geometry;
            }

            public CloseOutcome Close(IntPtr window, int timeoutMs, CancellationToken token)
            {
                Calls.Add("close");
                CloseWaitAsked = timeoutMs;
                return Closing;
            }
        }

        private static WindowGeometry Geo(WindowShowState state, int x, int y, int width, int height, int screen = 1)
            => new WindowGeometry(state, new PixelRect(x, y, width, height),
                state == WindowShowState.Minimized ? 0 : width - NonClientWidth,
                state == WindowShowState.Minimized ? 0 : height - NonClientHeight, screen);

        private static DesktopWindowInfo Win(long handle, uint pid, string title, string program = "notepad", bool minimized = false)
            => new DesktopWindowInfo(new IntPtr(handle), pid, title, program, 10, 20, 800, 600, minimized, 1, true);

        private static AppCommandInvocation Inv(params string[] args)
        {
            AppCommandLineResult parsed = AppCommandLine.Parse(args);
            Assert.True(parsed.Kind == AppCommandLineKind.Command, "the parser refused: " + parsed.Message);
            return parsed.Invocation!;
        }

        private static string[] Line(string verb, params string[] rest)
            => verb.Split(' ').Concat(rest).ToArray();

        private static FakeArrangeHost Desktop()
        {
            var host = new FakeArrangeHost();
            host.Windows.Add(Win(100, AppPid, "Untitled - Notepad"));
            host.Windows.Add(Win(200, AppPid + 1, "Settings", "cyrflip"));
            host.ScreenList.Add(new ScreenArea(1, new PixelRect(0, 0, 1920, 1080)));
            host.ScreenList.Add(new ScreenArea(2, new PixelRect(1920, 0, 2560, 1440)));
            return host;
        }

        private static AppCommandResponse Run(FakeArrangeHost host, string verb, params string[] options)
        {
            AppCommandInvocation invocation = Inv(Line(verb, new[] { "--program", "notepad" }.Concat(options).ToArray()));
            WindowArrangeAction action = AppCommandsWindowArrange.ActionOf(verb)!.Value;
            return AppCommandsWindowArrange.Run(invocation, action, host, T, CancellationToken.None);
        }

        // ------------------------------------------------------------------ manifest, parser, gate

        [Fact]
        public void TheManifestDeclaresTheSixVerbsBehindTheSetting()
        {
            AppCommandManifest m = AppCommandManifest.Shipped;
            foreach (string name in Verbs)
            {
                AppCommandSpec spec = m.Find(name)!;
                Assert.NotNull(spec);
                // APP-COMMANDS rule 13: acting inside another program is writes-user-data, and it stays gated.
                Assert.Equal("writes-user-data", spec.Risk);
                Assert.Equal("always", spec.Forward);
                Assert.Equal("refuse", spec.ColdStart);
                Assert.Equal("done", spec.Wait);
                Assert.False(spec.Interactive);
                Assert.Null(spec.RemoteConfirm);
                Assert.Equal("int", spec.Arg("window-pid")!.Kind);
                Assert.Equal("string", spec.Arg("window-title")!.Kind);
                Assert.Equal("string", spec.Arg("program")!.Kind);
                Assert.False(AppCommandsLooking.IsLookingVerb(name), name);
                Assert.NotNull(AppCommandsWindowArrange.ActionOf(name));
                Assert.Equal(name, "window " + AppCommandsWindowArrange.WordOf(AppCommandsWindowArrange.ActionOf(name)!.Value));
            }
            foreach (string size in new[] { "x", "y", "width", "height", "inner-width", "inner-height", "screen" })
                Assert.Equal("int", m.Find("window place")!.Arg(size)!.Kind);
            Assert.Equal("int", m.Find("window close")!.Arg("timeout-ms")!.Kind);
            Assert.False(m.Find("window close")!.Idempotent);
            Assert.True(m.Find("window place")!.Idempotent);
            // The three looking verbs of the family are not arranging verbs.
            foreach (string looking in new[] { "window list", "window wait", "window read" })
                Assert.Null(AppCommandsWindowArrange.ActionOf(looking));
        }

        [Fact]
        public void TheParserRefusesAWordWhereANumberIsExpected()
        {
            Assert.Equal(AppCommandReasons.BadArgument,
                AppCommandLine.Parse(new[] { "window", "place", "--program", "notepad", "--width", "wide" }).Reason);
            Assert.Equal(AppCommandReasons.BadArgument,
                AppCommandLine.Parse(new[] { "window", "close", "--program", "notepad", "--timeout-ms", "soon" }).Reason);
            // A negative coordinate is a value, not an option.
            Assert.Equal(AppCommandLineKind.Command,
                AppCommandLine.Parse(new[] { "window", "place", "--program", "notepad", "--x", "-1920" }).Kind);
        }

        [Fact]
        public void EveryVerbIsRefusedWhileTheSettingIsOff()
        {
            foreach (string name in Verbs)
            {
                AppCommandResponse? refused = AppCommandVerbs.RiskGate(AppCommandManifest.Shipped.Find(name)!, settingOn: false, legacy: false, T);
                Assert.NotNull(refused);
                Assert.Equal(AppCommandExit.Permission, refused!.ExitCode);
                Assert.Equal(AppCommandReasons.SwitchOff, refused.Reason);
            }
        }

        // ------------------------------------------------------------------ naming the window

        [Fact]
        public void NoWindowNamedIsAUsageError()
        {
            FakeArrangeHost host = Desktop();
            AppCommandInvocation invocation = Inv("window", "minimize");
            AppCommandResponse r = AppCommandsWindowArrange.Run(invocation, WindowArrangeAction.Minimize, host, T, CancellationToken.None);
            Assert.Equal(AppCommandExit.Usage, r.ExitCode);
            Assert.Equal(AppCommandReasons.BadArgument, r.Reason);
            Assert.Empty(host.Calls);
        }

        [Fact]
        public void NoMatchIsTargetMissingAndTwoMatchesAreUsage()
        {
            FakeArrangeHost host = Desktop();
            AppCommandResponse none = AppCommandsWindowArrange.Run(Inv("window", "restore", "--program", "calc"),
                WindowArrangeAction.Restore, host, T, CancellationToken.None);
            Assert.Equal(AppCommandExit.NotReady, none.ExitCode);
            Assert.Equal(AppCommandReasons.TargetMissing, none.Reason);

            host.Windows.Add(Win(300, AppPid + 2, "Another - Notepad"));
            AppCommandResponse two = Run(host, "window restore");
            Assert.Equal(AppCommandExit.Usage, two.ExitCode);
            Assert.Equal(AppCommandReasons.BadArgument, two.Reason);
            Assert.DoesNotContain("state:Normal", host.Calls);
        }

        [Fact]
        public void AnAdministratorWindowIsRefusedBeforeAnyChange()
        {
            FakeArrangeHost host = Desktop();
            host.ElevatedHandles.Add(new IntPtr(100));
            foreach (string verb in Verbs)
            {
                host.Calls.Clear();
                AppCommandResponse r = Run(host, verb, verb == "window place" ? new[] { "--x", "0" } : new string[0]);
                Assert.Equal(AppCommandExit.Permission, r.ExitCode);
                Assert.Equal(AppCommandReasons.Elevation, r.Reason);
                Assert.Empty(host.Calls);
            }
        }

        [Fact]
        public void CyrFlipsOwnWindowIsAllowed()
        {
            // The help pictures size CyrFlip's own Settings window: nothing here can turn on a switch only the person may.
            FakeArrangeHost host = Desktop();
            AppCommandResponse r = AppCommandsWindowArrange.Run(Inv("window", "minimize", "--program", "cyrflip"),
                WindowArrangeAction.Minimize, host, T, CancellationToken.None);
            Assert.Equal(AppCommandExit.Done, r.ExitCode);
        }

        // ------------------------------------------------------------------ restore, minimize, maximize

        [Fact]
        public void MinimizeMaximizeAndRestoreReportTheStateReached()
        {
            FakeArrangeHost host = Desktop();
            AppCommandResponse min = Run(host, "window minimize");
            Assert.Equal(AppCommandExit.Done, min.ExitCode);
            Assert.Equal("minimized", min.Data!["state"]);
            Assert.Equal(true, min.Data["changed"]);
            Assert.Equal("minimize", min.Data["action"]);
            Assert.Equal("Untitled - Notepad", min.Data["title"]);
            Assert.Equal("notepad", min.Data["program"]);
            Assert.Equal(unchecked((int)AppPid), min.Data["pid"]);
            Assert.Contains("state:Minimize", host.Calls);

            AppCommandResponse restored = Run(host, "window restore");
            Assert.Equal(AppCommandExit.Done, restored.ExitCode);
            Assert.Equal("normal", restored.Data!["state"]);
            Assert.Equal(true, restored.Data["changed"]);
            Assert.Contains("state:Normal", host.Calls);

            AppCommandResponse max = Run(host, "window maximize");
            Assert.Equal("maximized", max.Data!["state"]);
            Assert.Equal(true, max.Data["changed"]);
        }

        [Fact]
        public void AWindowAlreadyInTheAskedStateIsLeftAloneAndSaysSo()
        {
            FakeArrangeHost host = Desktop();
            AppCommandResponse r = Run(host, "window restore");
            Assert.Equal(AppCommandExit.Done, r.ExitCode);
            Assert.Equal(false, r.Data!["changed"]);
            Assert.Equal("normal", r.Data["state"]);
            Assert.DoesNotContain("state:Normal", host.Calls);

            host.Geometry = Geo(WindowShowState.Minimized, 100, 100, 800, 600);
            AppCommandResponse again = Run(host, "window minimize");
            Assert.Equal(false, again.Data!["changed"]);
            Assert.DoesNotContain("state:Minimize", host.Calls);
        }

        [Fact]
        public void AStateWindowsRefusedIsAFailureThatStillCarriesTheState()
        {
            FakeArrangeHost host = Desktop();
            host.RefuseState = true;
            AppCommandResponse r = Run(host, "window maximize");
            Assert.Equal(AppCommandExit.Failed, r.ExitCode);
            Assert.Equal(AppCommandReasons.Error, r.Reason);
            Assert.Equal("normal", r.Data!["state"]);
            Assert.Equal(false, r.Data["changed"]);
        }

        [Fact]
        public void AWindowThatVanishedDuringTheCommandIsTargetMissing()
        {
            FakeArrangeHost host = Desktop();
            host.Geometry = null;
            AppCommandResponse r = Run(host, "window minimize");
            Assert.Equal(AppCommandExit.NotReady, r.ExitCode);
            Assert.Equal(AppCommandReasons.TargetMissing, r.Reason);
        }

        // ------------------------------------------------------------------ front

        [Fact]
        public void FrontMakesOnePlainRequestAndSaysWhatItGot()
        {
            FakeArrangeHost host = Desktop();
            AppCommandResponse r = Run(host, "window front");
            Assert.Equal(AppCommandExit.Done, r.ExitCode);
            Assert.Equal(true, r.Data!["foreground"]);
            Assert.Equal(false, r.Data["restored"]);
            Assert.Equal(true, r.Data["changed"]);
            Assert.Equal(1, host.Calls.Count(c => c == "front"));
            Assert.DoesNotContain(host.Calls, c => c.StartsWith("state:", StringComparison.Ordinal));

            host.FrontAnswer = FrontResult.AlreadyForeground;
            AppCommandResponse already = Run(host, "window front");
            Assert.Equal(AppCommandExit.Done, already.ExitCode);
            Assert.Equal(false, already.Data!["changed"]);
            Assert.Equal(true, already.Data["foreground"]);
        }

        [Fact]
        public void FrontRestoresAMinimizedWindowFirst()
        {
            FakeArrangeHost host = Desktop();
            host.Geometry = Geo(WindowShowState.Minimized, 100, 100, 800, 600);
            AppCommandResponse r = Run(host, "window front");
            Assert.Equal(AppCommandExit.Done, r.ExitCode);
            Assert.Equal(true, r.Data!["restored"]);
            Assert.Equal("normal", r.Data["state"]);
            int unminimize = host.Calls.IndexOf("state:Unminimize");
            Assert.True(unminimize >= 0 && unminimize < host.Calls.IndexOf("front"));
        }

        [Fact]
        public void WhenWindowsRefusesTheFrontTheAnswerSaysSoAndNothingIsForced()
        {
            FakeArrangeHost host = Desktop();
            host.Geometry = Geo(WindowShowState.Minimized, 100, 100, 800, 600);
            host.FrontAnswer = FrontResult.Refused;
            AppCommandResponse r = Run(host, "window front");
            Assert.Equal(AppCommandExit.NotReady, r.ExitCode);
            Assert.Equal(AppCommandReasons.WindowNotForeground, r.Reason);
            Assert.Equal(false, r.Data!["foreground"]);
            Assert.Equal(true, r.Data["restored"]);
            Assert.Equal(1, host.Calls.Count(c => c == "front"));
        }

        [Fact]
        public void FrontOfAWindowThatStaysMinimizedFails()
        {
            FakeArrangeHost host = Desktop();
            host.Geometry = Geo(WindowShowState.Minimized, 100, 100, 800, 600);
            host.RefuseState = true;
            AppCommandResponse r = Run(host, "window front");
            Assert.Equal(AppCommandExit.Failed, r.ExitCode);
            Assert.DoesNotContain("front", host.Calls);
        }

        // ------------------------------------------------------------------ place: arguments

        [Fact]
        public void PlaceNeedsSomethingToDo()
        {
            FakeArrangeHost host = Desktop();
            AppCommandResponse r = Run(host, "window place");
            Assert.Equal(AppCommandExit.Usage, r.ExitCode);
            Assert.Equal(AppCommandReasons.BadArgument, r.Reason);
            Assert.Empty(host.Calls);
        }

        [Fact]
        public void AnOuterSizeAndAnInnerSizeNeverMix()
        {
            FakeArrangeHost host = Desktop();
            AppCommandResponse r = Run(host, "window place", "--width", "1000", "--inner-height", "700");
            Assert.Equal(AppCommandExit.Usage, r.ExitCode);
            Assert.Equal(AppCommandReasons.BadArgument, r.Reason);
            Assert.Empty(host.Calls);
        }

        [Theory]
        [InlineData("--width", "0")]
        [InlineData("--height", "-5")]
        [InlineData("--inner-width", "40000")]
        [InlineData("--x", "99999")]
        [InlineData("--screen", "0")]
        public void ANumberOutOfRangeIsUsageAndNamesTheRange(string option, string value)
        {
            FakeArrangeHost host = Desktop();
            AppCommandResponse r = Run(host, "window place", option, value);
            Assert.Equal(AppCommandExit.Usage, r.ExitCode);
            Assert.Equal(AppCommandReasons.BadArgument, r.Reason);
            Assert.Contains(option, r.Message);
            Assert.Empty(host.Calls);
        }

        [Fact]
        public void AScreenThePcDoesNotHaveIsUsageAndSaysHowManyThereAre()
        {
            FakeArrangeHost host = Desktop();
            AppCommandResponse r = Run(host, "window place", "--screen", "3");
            Assert.Equal(AppCommandExit.Usage, r.ExitCode);
            Assert.Equal(AppCommandReasons.BadArgument, r.Reason);
            Assert.Contains("from 1 to 2", r.Message);
            Assert.DoesNotContain("place", host.Calls);
        }

        // ------------------------------------------------------------------ place: the work

        [Fact]
        public void PlaceGivesTheOuterSizeAndSaysWhereTheWindowIs()
        {
            FakeArrangeHost host = Desktop();
            AppCommandResponse r = Run(host, "window place", "--x", "-1920", "--y", "50", "--width", "1000", "--height", "700");
            Assert.Equal(AppCommandExit.Done, r.ExitCode);
            PlaceTarget asked = Assert.Single(host.Placed);
            Assert.False(asked.Inner);
            Assert.Equal(-1920, asked.X);
            Assert.Equal(50, asked.Y);
            Assert.Equal(1000, asked.Width);
            Assert.Equal(700, asked.Height);
            Assert.Equal(-1920, r.Data!["x"]);
            Assert.Equal(1000, r.Data["width"]);
            Assert.Equal(700, r.Data["height"]);
            Assert.Equal(1000 - NonClientWidth, r.Data["innerWidth"]);
            Assert.Equal(true, r.Data["changed"]);
            Assert.Equal(false, r.Data["restored"]);
        }

        [Fact]
        public void PlaceGivesTheInnerSizeSoThePictureOfTheContentIsExact()
        {
            FakeArrangeHost host = Desktop();
            AppCommandResponse r = Run(host, "window place", "--inner-width", "1366", "--inner-height", "768");
            Assert.Equal(AppCommandExit.Done, r.ExitCode);
            PlaceTarget asked = Assert.Single(host.Placed);
            Assert.True(asked.Inner);
            Assert.Null(asked.X);
            Assert.Equal(1366, asked.Width);
            Assert.Equal(768, asked.Height);
            Assert.Equal(1366, r.Data!["innerWidth"]);
            Assert.Equal(768, r.Data["innerHeight"]);
            Assert.Equal(1366 + NonClientWidth, r.Data["width"]);
        }

        [Fact]
        public void AScreenTurnsOffsetsIntoDesktopPixelsAndDefaultsToItsTopLeft()
        {
            FakeArrangeHost host = Desktop();
            AppCommandResponse withOffset = Run(host, "window place", "--screen", "2", "--x", "10", "--y", "20");
            Assert.Equal(AppCommandExit.Done, withOffset.ExitCode);
            Assert.Equal(1930, host.Placed[0].X);
            Assert.Equal(20, host.Placed[0].Y);

            AppCommandResponse bare = Run(host, "window place", "--screen", "2");
            Assert.Equal(AppCommandExit.Done, bare.ExitCode);
            Assert.Equal(1920, host.Placed[1].X);
            Assert.Equal(0, host.Placed[1].Y);
            Assert.Null(host.Placed[1].Width);
        }

        [Fact]
        public void PlaceRestoresAMinimizedWindowFirst()
        {
            FakeArrangeHost host = Desktop();
            host.Geometry = Geo(WindowShowState.Minimized, 100, 100, 800, 600);
            AppCommandResponse r = Run(host, "window place", "--width", "900");
            Assert.Equal(AppCommandExit.Done, r.ExitCode);
            Assert.Equal(true, r.Data!["restored"]);
            Assert.True(host.Calls.IndexOf("state:Normal") < host.Calls.IndexOf("place"));
            Assert.Equal("normal", r.Data["state"]);
        }

        [Fact]
        public void ASizeTheWindowKeepsIsSizeRefusedWithTheSizeReached()
        {
            FakeArrangeHost host = Desktop();
            // A window whose smallest frame is 500 by 400: it gives in down to that and no further.
            host.PlaceBehavior = (target, current) =>
            {
                PixelRect wanted = WindowArrangeMath.WantedFrame(target, current);
                int width = Math.Max(500, wanted.Width);
                int height = Math.Max(400, wanted.Height);
                return new WindowGeometry(WindowShowState.Normal, new PixelRect(wanted.X, wanted.Y, width, height),
                    width - NonClientWidth, height - NonClientHeight, current.Screen);
            };
            AppCommandResponse r = Run(host, "window place", "--width", "200", "--height", "100");
            Assert.Equal(AppCommandExit.Failed, r.ExitCode);
            Assert.Equal(AppCommandReasons.SizeRefused, r.Reason);
            Assert.Contains("500 by 400", r.Message);
            Assert.Equal(500, r.Data!["width"]);
            Assert.Equal(400, r.Data["height"]);
        }

        [Fact]
        public void AnInnerSizeTheWindowKeepsIsReportedInContentPixels()
        {
            FakeArrangeHost host = Desktop();
            host.PlaceBehavior = (target, current) =>
            {
                PixelRect wanted = WindowArrangeMath.WantedFrame(target, current);
                int width = Math.Max(520, wanted.Width);
                return new WindowGeometry(WindowShowState.Normal, new PixelRect(wanted.X, wanted.Y, width, wanted.Height),
                    width - NonClientWidth, wanted.Height - NonClientHeight, current.Screen);
            };
            AppCommandResponse r = Run(host, "window place", "--inner-width", "300", "--inner-height", "300");
            Assert.Equal(AppCommandReasons.SizeRefused, r.Reason);
            Assert.Contains("504 by 300", r.Message);
            Assert.Equal(504, r.Data!["innerWidth"]);
        }

        [Fact]
        public void AMoveNeedsNoSizeAndKeepsTheRest()
        {
            FakeArrangeHost host = Desktop();
            AppCommandResponse r = Run(host, "window place", "--x", "300");
            Assert.Equal(AppCommandExit.Done, r.ExitCode);
            Assert.Equal(300, r.Data!["x"]);
            Assert.Equal(100, r.Data["y"]);
            Assert.Equal(800, r.Data["width"]);
        }

        // ------------------------------------------------------------------ close

        [Fact]
        public void CloseThatEndsWithTheWindowGoneIsDone()
        {
            FakeArrangeHost host = Desktop();
            AppCommandResponse r = Run(host, "window close");
            Assert.Equal(AppCommandExit.Done, r.ExitCode);
            Assert.Equal(true, r.Data!["closed"]);
            Assert.Equal(120, r.Data["elapsedMs"]);
            Assert.Equal("close", r.Data["action"]);
            Assert.False(r.Data.ContainsKey("dialog"));
            Assert.Equal(AppCommandsWindowArrange.DefaultCloseWaitMs, host.CloseWaitAsked);
        }

        [Fact]
        public void CloseTakesItsWaitFromTheOptionAndRefusesOneOutOfRange()
        {
            FakeArrangeHost host = Desktop();
            Run(host, "window close", "--timeout-ms", "8000");
            Assert.Equal(8000, host.CloseWaitAsked);

            host.Calls.Clear();
            AppCommandResponse tooShort = Run(host, "window close", "--timeout-ms", "50");
            Assert.Equal(AppCommandExit.Usage, tooShort.ExitCode);
            AppCommandResponse tooLong = Run(host, "window close", "--timeout-ms", "120001");
            Assert.Equal(AppCommandExit.Usage, tooLong.ExitCode);
            Assert.Empty(host.Calls);
        }

        [Fact]
        public void ADialogTheProgramOpenedIsNamedAndNeverAnswered()
        {
            FakeArrangeHost host = Desktop();
            host.Closing = new CloseOutcome(false, 410, "Notepad");
            AppCommandResponse r = Run(host, "window close");
            Assert.Equal(AppCommandExit.NotReady, r.ExitCode);
            Assert.Equal(AppCommandReasons.DialogOpen, r.Reason);
            Assert.Equal(false, r.Data!["closed"]);
            Assert.Equal("Notepad", r.Data["dialog"]);
            Assert.Contains("\"Notepad\"", r.Message);
            // The only thing asked of the host is the close itself: no key, no click, nothing ended.
            Assert.DoesNotContain(host.Calls, c => c.StartsWith("state:", StringComparison.Ordinal) || c == "front" || c == "place");
        }

        [Fact]
        public void AWindowStillOpenWithNoDialogWhenTheTimeRunsOutIsATimeout()
        {
            FakeArrangeHost host = Desktop();
            host.Closing = new CloseOutcome(false, 5000, null);
            AppCommandResponse r = Run(host, "window close");
            Assert.Equal(AppCommandExit.NotProven, r.ExitCode);
            Assert.Equal(AppCommandReasons.Timeout, r.Reason);
            Assert.Equal(false, r.Data!["closed"]);
            Assert.False(r.Data.ContainsKey("dialog"));
        }

        // ------------------------------------------------------------------ the arithmetic

        [Fact]
        public void TheWindowRectangleIsTheFrameWithItsInvisibleBordersAddedBack()
        {
            // A window with 7-pixel invisible resize borders left, right and below, none above (the Windows 10/11 shape).
            var frame = new PixelRect(100, 100, 800, 600);
            var windowRect = new PixelRect(93, 100, 814, 607);
            PixelRect rect = WindowArrangeMath.WindowRectFor(new PixelRect(200, 50, 1000, 700), windowRect, frame);
            Assert.Equal(193, rect.X);
            Assert.Equal(50, rect.Y);
            Assert.Equal(1014, rect.Width);
            Assert.Equal(707, rect.Height);

            // No invisible borders: the rectangle is the frame.
            PixelRect plain = WindowArrangeMath.WindowRectFor(new PixelRect(5, 6, 700, 500), frame, frame);
            Assert.Equal(5, plain.X);
            Assert.Equal(700, plain.Width);
        }

        [Fact]
        public void AnInnerSizeAddsTheFrameTheWindowHasAroundItsContent()
        {
            WindowGeometry current = Geo(WindowShowState.Normal, 10, 20, 816, 639);
            Assert.Equal(800, current.InnerWidth);
            PixelRect frame = WindowArrangeMath.WantedFrame(new PlaceTarget { Inner = true, Width = 1366, Height = 768 }, current);
            Assert.Equal(1382, frame.Width);
            Assert.Equal(807, frame.Height);
            Assert.Equal(10, frame.X);
            Assert.Equal(20, frame.Y);

            // One dimension given: the other keeps the window's own.
            PixelRect widthOnly = WindowArrangeMath.WantedFrame(new PlaceTarget { Width = 900 }, current);
            Assert.Equal(900, widthOnly.Width);
            Assert.Equal(639, widthOnly.Height);
        }

        [Fact]
        public void ReachedMeansEveryAskedMemberHolds()
        {
            WindowGeometry now = Geo(WindowShowState.Normal, 10, 20, 816, 639);
            Assert.True(WindowArrangeMath.SizeReached(new PlaceTarget { Width = 816 }, now));
            Assert.False(WindowArrangeMath.SizeReached(new PlaceTarget { Width = 816, Height = 600 }, now));
            Assert.True(WindowArrangeMath.SizeReached(new PlaceTarget { Inner = true, Width = 800, Height = 600 }, now));
            Assert.False(WindowArrangeMath.SizeReached(new PlaceTarget { Inner = true, Width = 816 }, now));
            Assert.True(WindowArrangeMath.SizeReached(new PlaceTarget { X = 5 }, now));
            Assert.True(WindowArrangeMath.PositionReached(new PlaceTarget { X = 10, Y = 20 }, now));
            Assert.False(WindowArrangeMath.PositionReached(new PlaceTarget { X = 11 }, now));
            Assert.True(WindowArrangeMath.PositionReached(new PlaceTarget { Width = 3 }, now));
        }

        [Fact]
        public void AScreenOffsetBecomesDesktopPixels()
        {
            var screen = new ScreenArea(2, new PixelRect(-1280, 40, 1280, 1024));
            PlaceTarget moved = WindowArrangeMath.OnScreen(new PlaceTarget { X = 30, Width = 640, Inner = true }, screen);
            Assert.Equal(-1250, moved.X);
            Assert.Equal(40, moved.Y);
            Assert.Equal(640, moved.Width);
            Assert.True(moved.Inner);
            Assert.Null(moved.Height);
        }
    }
}
