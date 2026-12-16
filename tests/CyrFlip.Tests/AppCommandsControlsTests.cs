using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CyrFlip;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>
    /// The control verbs of ticket CYRFLP-0225 over a scripted desktop: the manifest rows, the window and control matching
    /// (automation id first, then the whole name, never a part of it), every refusal and its reason, the answer's shape,
    /// and <c>control wait</c>'s four conditions on a fake clock. No real window and no UI Automation are touched.
    /// </summary>
    public class AppCommandsControlsTests
    {
        private static string T(string en) => en;

        private const uint AppPid = 4012;
        private const uint OwnPid = 777;
        private static readonly string[] ActionVerbs =
        {
            "control press", "control choose", "control tick", "control untick",
            "control set-text", "control expand", "control collapse", "control scroll-to",
        };

        private sealed class FakeControlHost : IControlCommandHost
        {
            public readonly List<DesktopWindowInfo> Windows = new List<DesktopWindowInfo>();
            public readonly HashSet<IntPtr> ElevatedHandles = new HashSet<IntPtr>();
            public readonly List<WindowControlInfo> Controls = new List<WindowControlInfo>();
            public readonly Dictionary<int, ControlAbilities> Abilities = new Dictionary<int, ControlAbilities>();
            public readonly List<Tuple<int, ControlAction, string?>> Acts = new List<Tuple<int, ControlAction, string?>>();
            public WindowReadStatus ReadStatus = WindowReadStatus.Ok;
            public ControlActOutcome Outcome = ControlActOutcome.Done("invoked");
            public WindowControlInfo? After;
            public int Reads;
            public int Describes;

            public uint OwnProcessId => OwnPid;

            public IReadOnlyList<DesktopWindowInfo> VisibleWindows() => Windows.ToList();

            public bool IsWindowElevated(IntPtr window) => ElevatedHandles.Contains(window);

            public ControlTree ReadControls(IntPtr window, CancellationToken token)
            {
                Reads++;
                if (ReadStatus != WindowReadStatus.Ok) return ControlTree.Fail(ReadStatus);
                return new ControlTree(WindowReadResult.Ok(Controls.ToList()), Controls.Select((c, i) => (object?)i).ToList());
            }

            public ControlAbilities AbilitiesOf(ControlTree tree, int index)
                => Abilities.TryGetValue(index, out ControlAbilities a) ? a : ControlAbilities.None;

            public ControlActOutcome Act(ControlTree tree, int index, ControlAction action, string? text, CancellationToken token)
            {
                Acts.Add(Tuple.Create(index, action, text));
                return Outcome;
            }

            public WindowControlInfo? Describe(ControlTree tree, int index)
            {
                Describes++;
                return After ?? tree.Controls[index];
            }
        }

        private sealed class FakeWaitHost : IWindowInspectCommandHost
        {
            public readonly List<DesktopWindowInfo> Windows = new List<DesktopWindowInfo>();
            public readonly HashSet<IntPtr> ElevatedHandles = new HashSet<IntPtr>();
            public List<WindowControlInfo> Controls = new List<WindowControlInfo>();
            public WindowReadStatus ReadStatus = WindowReadStatus.Ok;
            public Action<int>? OnPoll;
            public long ClockMs;
            public int Polls;

            public IReadOnlyList<DesktopWindowInfo> VisibleWindows()
            {
                Polls++;
                OnPoll?.Invoke(Polls);
                return Windows.ToList();
            }

            public bool IsWindowReady(IntPtr window) => true;

            public bool IsWindowElevated(IntPtr window) => ElevatedHandles.Contains(window);

            public WindowReadResult ReadWindow(IntPtr window, CancellationToken token)
                => ReadStatus != WindowReadStatus.Ok ? WindowReadResult.Fail(ReadStatus) : WindowReadResult.Ok(Controls.ToList());

            public long ElapsedMs() => ClockMs;

            public Task DelayAsync(int milliseconds, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                ClockMs += milliseconds;
                return Task.CompletedTask;
            }
        }

        private static WindowControlInfo Ctrl(string kind, string name, string? automationId = null, bool enabled = true,
            string? state = null, string? value = null, bool isPassword = false, bool offscreen = false, int depth = 1)
            => new WindowControlInfo(kind, name, depth, enabled, isPassword, value, state, automationId, 10, 20, 80, 24, offscreen);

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

        private static FakeControlHost Options(params WindowControlInfo[] controls)
        {
            var host = new FakeControlHost();
            host.Windows.Add(Win(100, AppPid, "Options"));
            host.Windows.Add(Win(200, AppPid + 1, "Untitled - Editor"));
            host.Controls.AddRange(controls);
            return host;
        }

        private static AppCommandResponse Run(FakeControlHost host, ControlAction action, params string[] options)
        {
            string verb = "control " + AppCommandsControls.WordOf(action);
            AppCommandInvocation invocation = Inv(Line(verb, new[] { "--window-title", "Options" }.Concat(options).ToArray()));
            return AppCommandsControls.Act(invocation, action, host, T, CancellationToken.None);
        }

        private static Dictionary<string, object> ControlOf(AppCommandResponse r)
            => (Dictionary<string, object>)r.Data!["control"];

        // ------------------------------------------------------------------ manifest, parser, gate

        [Fact]
        public void TheManifestDeclaresTheEightActionsBehindTheSettingAndTheWaitAsALookingVerb()
        {
            AppCommandManifest m = AppCommandManifest.Shipped;
            foreach (string name in ActionVerbs)
            {
                AppCommandSpec spec = m.Find(name)!;
                Assert.NotNull(spec);
                // APP-COMMANDS rule 13: acting inside another program is writes-user-data; 0.7 section 11 keeps it gated.
                Assert.Equal("writes-user-data", spec.Risk);
                Assert.Equal("always", spec.Forward);
                Assert.Equal("refuse", spec.ColdStart);
                Assert.Equal("done", spec.Wait);
                Assert.False(spec.Interactive);
                Assert.Null(spec.RemoteConfirm);
                Assert.True(spec.Arg("control")!.Required);
                Assert.Equal("int", spec.Arg("window-pid")!.Kind);
                Assert.Equal("string", spec.Arg("window-title")!.Kind);
                Assert.Equal("string", spec.Arg("program")!.Kind);
                Assert.Equal("string", spec.Arg("kind")!.Kind);
                Assert.False(AppCommandsLooking.IsLookingVerb(name), name);
                Assert.Equal(name, "control " + AppCommandsControls.WordOf(AppCommandsControls.ActionOf(name)!.Value));
            }
            Assert.False(m.Find("control press")!.Idempotent);
            Assert.True(m.Find("control set-text")!.Arg("text")!.Required);

            AppCommandSpec wait = m.Find("control wait")!;
            Assert.Equal("reads-user-data", wait.Risk);
            Assert.Equal("never", wait.Forward);
            Assert.Equal("oneshot", wait.ColdStart);
            Assert.True(wait.Idempotent);
            Assert.Equal(new[] { "appear", "gone", "enabled", "text" }, wait.Arg("until")!.Values.ToArray());
            Assert.True(AppCommandsLooking.IsLookingVerb("control wait"));
            Assert.Null(AppCommandsControls.ActionOf("control wait"));
        }

        [Fact]
        public void TheParserRefusesAMissingControlAndAnUnknownCondition()
        {
            Assert.Equal(AppCommandReasons.BadArgument,
                AppCommandLine.Parse(new[] { "control", "press", "--window-title", "Options" }).Reason);
            Assert.Equal(AppCommandReasons.BadArgument,
                AppCommandLine.Parse(new[] { "control", "set-text", "--window-title", "Options", "--control", "Name" }).Reason);
            Assert.Equal(AppCommandReasons.BadArgument,
                AppCommandLine.Parse(new[] { "control", "wait", "--window-title", "Options", "--control", "OK", "--until", "soon" }).Reason);
        }

        [Fact]
        public void EveryActionIsRefusedWhileTheSettingIsOff()
        {
            foreach (string name in ActionVerbs)
            {
                AppCommandResponse? refused = AppCommandVerbs.RiskGate(AppCommandManifest.Shipped.Find(name)!, settingOn: false, legacy: false, T);
                Assert.NotNull(refused);
                Assert.Equal(AppCommandExit.Permission, refused!.ExitCode);
                Assert.Equal(AppCommandReasons.SwitchOff, refused.Reason);
            }
        }

        // ------------------------------------------------------------------ the window

        [Fact]
        public void TheWindowIsNamedOnceAndNeverCyrFlipsOwnMinimizedOrAboveTheCaller()
        {
            FakeControlHost none = Options(Ctrl("button", "OK"));
            AppCommandResponse missing = AppCommandsControls.Act(
                Inv("control", "press", "--window-title", "Nowhere", "--control", "OK"), ControlAction.Press, none, T, CancellationToken.None);
            Assert.Equal(AppCommandExit.NotReady, missing.ExitCode);
            Assert.Equal(AppCommandReasons.TargetMissing, missing.Reason);

            FakeControlHost two = Options(Ctrl("button", "OK"));
            two.Windows.Add(Win(300, AppPid + 2, "Options (2)"));
            AppCommandResponse ambiguous = Run(two, ControlAction.Press, "--control", "OK");
            Assert.Equal(AppCommandExit.Usage, ambiguous.ExitCode);

            FakeControlHost own = new FakeControlHost();
            own.Windows.Add(Win(100, OwnPid, "Options"));
            own.Controls.Add(Ctrl("checkbox", "Listen to commands from my other devices"));
            AppCommandResponse ours = Run(own, ControlAction.Tick, "--control", "Listen to commands from my other devices");
            Assert.Equal(AppCommandExit.Permission, ours.ExitCode);
            Assert.Equal(AppCommandReasons.OwnWindow, ours.Reason);
            Assert.Equal(0, own.Reads);

            FakeControlHost minimized = new FakeControlHost();
            minimized.Windows.Add(Win(100, AppPid, "Options", minimized: true));
            AppCommandResponse down = Run(minimized, ControlAction.Press, "--control", "OK");
            Assert.Equal(AppCommandExit.NotReady, down.ExitCode);
            Assert.Equal(0, minimized.Reads);

            FakeControlHost elevated = Options(Ctrl("button", "OK"));
            elevated.ElevatedHandles.Add(new IntPtr(100));
            AppCommandResponse admin = Run(elevated, ControlAction.Press, "--control", "OK");
            Assert.Equal(AppCommandExit.Permission, admin.ExitCode);
            Assert.Equal(AppCommandReasons.Elevation, admin.Reason);

            FakeControlHost unreadable = Options(Ctrl("button", "OK"));
            unreadable.ReadStatus = WindowReadStatus.ReadFailed;
            Assert.Equal(AppCommandExit.Failed, Run(unreadable, ControlAction.Press, "--control", "OK").ExitCode);
            Assert.Empty(unreadable.Acts);
        }

        // ------------------------------------------------------------------ the control

        [Fact]
        public void TheAutomationIdIsTriedBeforeTheName()
        {
            FakeControlHost host = Options(Ctrl("button", "OK", automationId: "cancelButton"), Ctrl("button", "Cancel", automationId: "ok"));
            host.Abilities[0] = ControlAbilities.Invoke;
            host.Abilities[1] = ControlAbilities.Invoke;
            AppCommandResponse r = Run(host, ControlAction.Press, "--control", "OK");
            Assert.Equal(AppCommandExit.Done, r.ExitCode);
            Assert.Equal(1, host.Acts.Single().Item1);
        }

        [Fact]
        public void TheWholeNameMatchesWithoutRegardToCaseButAPartNeverSelectsAControl()
        {
            FakeControlHost whole = Options(Ctrl("button", "  Save  "));
            whole.Abilities[0] = ControlAbilities.Invoke;
            Assert.Equal(AppCommandExit.Done, Run(whole, ControlAction.Press, "--control", "SAVE").ExitCode);

            FakeControlHost part = Options(Ctrl("button", "Save"), Ctrl("button", "Save as.."));
            part.Abilities[0] = ControlAbilities.Invoke;
            AppCommandResponse r = Run(part, ControlAction.Press, "--control", "Sav");
            Assert.Equal(AppCommandExit.NotReady, r.ExitCode);
            Assert.Equal(AppCommandReasons.TargetMissing, r.Reason);
            Assert.Contains("button \"Save\"", r.Message);
            Assert.Contains("button \"Save as..\"", r.Message);
            Assert.Empty(part.Acts);

            FakeControlHost nothingNear = Options(Ctrl("button", "OK"));
            AppCommandResponse hint = Run(nothingNear, ControlAction.Press, "--control", "Apply");
            Assert.Equal(AppCommandReasons.TargetMissing, hint.Reason);
            Assert.Contains("window read", hint.Message);
        }

        [Fact]
        public void KindTellsApartControlsThatShareAName()
        {
            FakeControlHost host = Options(Ctrl("list-item", "Bold"), Ctrl("checkbox", "Bold", state: "off"));
            host.Abilities[0] = ControlAbilities.Select;
            host.Abilities[1] = ControlAbilities.Toggle;
            AppCommandResponse r = Run(host, ControlAction.Tick, "--control", "Bold", "--kind", "CheckBox");
            Assert.Equal(AppCommandExit.Done, r.ExitCode);
            Assert.Equal(1, host.Acts.Single().Item1);
        }

        [Fact]
        public void SeveralMatchesNarrowToTheVisibleOnesThenToTheOnesThatCanDoTheAction()
        {
            FakeControlHost visible = Options(Ctrl("list-item", "Report", offscreen: true), Ctrl("list-item", "Report"));
            visible.Abilities[0] = ControlAbilities.Select;
            visible.Abilities[1] = ControlAbilities.Select;
            Assert.Equal(AppCommandExit.Done, Run(visible, ControlAction.Choose, "--control", "Report").ExitCode);
            Assert.Equal(1, visible.Acts.Single().Item1);

            // A WPF button and the text inside it carry one name; only the button can be pressed.
            FakeControlHost able = Options(Ctrl("button", "Next", depth: 2), Ctrl("text", "Next", depth: 3));
            able.Abilities[0] = ControlAbilities.Invoke;
            Assert.Equal(AppCommandExit.Done, Run(able, ControlAction.Press, "--control", "Next").ExitCode);
            Assert.Equal(0, able.Acts.Single().Item1);

            FakeControlHost two = Options(Ctrl("button", "OK", automationId: "a"), Ctrl("button", "OK", automationId: "b"));
            two.Abilities[0] = ControlAbilities.Invoke;
            two.Abilities[1] = ControlAbilities.Invoke;
            AppCommandResponse r = Run(two, ControlAction.Press, "--control", "OK");
            Assert.Equal(AppCommandExit.Usage, r.ExitCode);
            Assert.Equal(AppCommandReasons.BadArgument, r.Reason);
            Assert.Contains("(id a)", r.Message);
            Assert.Contains("(id b)", r.Message);
            Assert.Empty(two.Acts);
        }

        [Fact]
        public void APasswordFieldIsNeverFilled()
        {
            FakeControlHost host = Options(Ctrl("password", "Password", isPassword: true));
            host.Abilities[0] = ControlAbilities.Value;
            AppCommandResponse r = Run(host, ControlAction.SetText, "--control", "Password", "--text", "hunter2");
            Assert.Equal(AppCommandExit.Permission, r.ExitCode);
            Assert.Equal(AppCommandReasons.PasswordField, r.Reason);
            Assert.Empty(host.Acts);
            Assert.DoesNotContain("hunter2", r.Message);
        }

        [Fact]
        public void AControlThatCannotDoTheActionSaysWhatItCanDo()
        {
            FakeControlHost button = Options(Ctrl("button", "OK"));
            button.Abilities[0] = ControlAbilities.Invoke | ControlAbilities.ScrollIntoView;
            AppCommandResponse r = Run(button, ControlAction.SetText, "--control", "OK", "--text", "x");
            Assert.Equal(AppCommandExit.Usage, r.ExitCode);
            Assert.Equal(AppCommandReasons.ActionUnsupported, r.Reason);
            Assert.Contains("press, scroll-to", r.Message);
            Assert.Empty(button.Acts);

            FakeControlHost label = Options(Ctrl("text", "Status"));
            AppCommandResponse none = Run(label, ControlAction.Press, "--control", "Status");
            Assert.Equal(AppCommandReasons.ActionUnsupported, none.Reason);
            Assert.Contains("none of the control commands", none.Message);
        }

        [Fact]
        public void PressIsWhatAClickDoesAndTickSelectsARadioButton()
        {
            Assert.True(AppCommandsControls.Supports(ControlAction.Press, ControlAbilities.Select, "tab"));
            Assert.True(AppCommandsControls.Supports(ControlAction.Press, ControlAbilities.Toggle, "checkbox"));
            Assert.True(AppCommandsControls.Supports(ControlAction.Tick, ControlAbilities.Select, "radio"));
            Assert.False(AppCommandsControls.Supports(ControlAction.Tick, ControlAbilities.Select, "list-item"));
            Assert.False(AppCommandsControls.Supports(ControlAction.Untick, ControlAbilities.Select, "radio"));
            Assert.False(AppCommandsControls.Supports(ControlAction.Choose, ControlAbilities.Invoke, "menu-item"));
        }

        [Fact]
        public void ADisabledControlIsNotUsedButCanStillBeScrolledIntoView()
        {
            FakeControlHost host = Options(Ctrl("button", "Next", enabled: false));
            host.Abilities[0] = ControlAbilities.Invoke | ControlAbilities.ScrollIntoView;
            AppCommandResponse r = Run(host, ControlAction.Press, "--control", "Next");
            Assert.Equal(AppCommandExit.NotReady, r.ExitCode);
            Assert.Equal(AppCommandReasons.ControlDisabled, r.Reason);
            Assert.Empty(host.Acts);

            host.Outcome = ControlActOutcome.Done("scrolled");
            Assert.Equal(AppCommandExit.Done, Run(host, ControlAction.ScrollTo, "--control", "Next").ExitCode);
            Assert.Equal(ControlAction.ScrollTo, host.Acts.Single().Item2);
        }

        // The theories take the verb word and plain numbers: a public test method cannot name an internal type.
        [Theory]
        [InlineData("tick", "checkbox", "on")]
        [InlineData("tick", "radio", "selected")]
        [InlineData("untick", "checkbox", "off")]
        [InlineData("choose", "tab", "selected")]
        [InlineData("expand", "tree-item", "expanded")]
        [InlineData("collapse", "combobox", "collapsed")]
        public void AControlAlreadyInTheAskedStateIsLeftAsItIs(string word, string kind, string state)
        {
            ControlAction action = AppCommandsControls.ActionOf("control " + word)!.Value;
            FakeControlHost host = Options(Ctrl(kind, "Target", state: state));
            host.Abilities[0] = ControlAbilities.Toggle | ControlAbilities.Select | ControlAbilities.ExpandCollapse;
            AppCommandResponse r = Run(host, action, "--control", "Target");
            Assert.Equal(AppCommandExit.Done, r.ExitCode);
            Assert.False((bool)r.Data!["changed"]);
            Assert.Equal("none", r.Data["did"]);
            Assert.Empty(host.Acts);
        }

        [Fact]
        public void ADoneActionSaysWhatWasDoneAndHowTheControlLooksAfterwards()
        {
            FakeControlHost host = Options(Ctrl("checkbox", "Match case", automationId: "matchCase", state: "off"));
            host.Abilities[0] = ControlAbilities.Toggle;
            host.Outcome = ControlActOutcome.Done("toggled");
            host.After = Ctrl("checkbox", "Match case", automationId: "matchCase", state: "on");
            AppCommandResponse r = Run(host, ControlAction.Tick, "--control", "matchCase");
            Assert.Equal(AppCommandExit.Done, r.ExitCode);
            Assert.Equal("Ticked \"Match case\".", r.Message);
            Assert.Equal("Options", r.Data!["title"]);
            Assert.Equal((int)AppPid, r.Data["pid"]);
            Assert.Equal("tick", r.Data["action"]);
            Assert.Equal("toggled", r.Data["did"]);
            Assert.True((bool)r.Data["changed"]);
            Assert.True((bool)r.Data["settled"]);
            Assert.Equal("on", ControlOf(r)["state"]);
            Assert.Equal("matchCase", ControlOf(r)["automationId"]);
            Assert.False(ControlOf(r).ContainsKey("x"));
        }

        [Fact]
        public void SetTextHandsTheTextOverExactlyEvenWhenEmpty()
        {
            FakeControlHost host = Options(Ctrl("edit", "Find what:", value: "old"));
            host.Abilities[0] = ControlAbilities.Value;
            host.Outcome = ControlActOutcome.Done("set");
            Assert.Equal(AppCommandExit.Done, Run(host, ControlAction.SetText, "--control", "Find what:", "--text", "  colour ").ExitCode);
            Assert.Equal("  colour ", host.Acts[0].Item3);
            Assert.Equal(AppCommandExit.Done, Run(host, ControlAction.SetText, "--control", "Find what:", "--text", "").ExitCode);
            Assert.Equal("", host.Acts[1].Item3);
        }

        [Fact]
        public void AProgramThatKeepsTheCallIsAnsweredAsDoneButNotSettled()
        {
            FakeControlHost host = Options(Ctrl("button", "Browse.."));
            host.Abilities[0] = ControlAbilities.Invoke;
            host.Outcome = ControlActOutcome.Done("invoked", settled: false);
            AppCommandResponse r = Run(host, ControlAction.Press, "--control", "Browse..");
            Assert.Equal(AppCommandExit.Done, r.ExitCode);
            Assert.False((bool)r.Data!["settled"]);
            Assert.False(r.Data.ContainsKey("control"));
            Assert.Equal(0, host.Describes);
            Assert.Contains("dialog", r.Message);
        }

        [Theory]
        [InlineData((int)ControlActStatus.Gone, AppCommandExit.NotReady, AppCommandReasons.TargetMissing)]
        [InlineData((int)ControlActStatus.Disabled, AppCommandExit.NotReady, AppCommandReasons.ControlDisabled)]
        [InlineData((int)ControlActStatus.Unsupported, AppCommandExit.Usage, AppCommandReasons.ActionUnsupported)]
        [InlineData((int)ControlActStatus.Failed, AppCommandExit.Failed, AppCommandReasons.Error)]
        [InlineData((int)ControlActStatus.TimedOut, AppCommandExit.NotProven, AppCommandReasons.Timeout)]
        public void AnActionTheControlRefusesIsAnsweredByItsReason(int status, int exit, string reason)
        {
            FakeControlHost host = Options(Ctrl("button", "OK"));
            host.Abilities[0] = ControlAbilities.Invoke;
            host.Outcome = ControlActOutcome.Not((ControlActStatus)status);
            AppCommandResponse r = Run(host, ControlAction.Press, "--control", "OK");
            Assert.Equal(exit, r.ExitCode);
            Assert.Equal(reason, r.Reason);
        }

        [Fact]
        public void TheAnswerNeverCarriesAPasswordFieldsValue()
        {
            var secret = new WindowControlInfo("password", "PIN", 1, true, true, "1234", null, "pin", 0, 0, 10, 10, false);
            Dictionary<string, object> map = AppCommandsControls.ControlMap(secret);
            Assert.True((bool)map["password"]);
            Assert.False(map.ContainsKey("value"));
        }

        // ------------------------------------------------------------------ control wait

        private static FakeWaitHost Desk(params WindowControlInfo[] controls)
        {
            var host = new FakeWaitHost();
            host.Windows.Add(Win(100, AppPid, "Setup"));
            host.Controls = controls.ToList();
            return host;
        }

        private static AppCommandResponse Wait(FakeWaitHost host, params string[] options)
            => AppCommandsControls.Wait(Inv(Line("control wait", new[] { "--window-title", "Setup" }.Concat(options).ToArray())),
                host, T, CancellationToken.None).GetAwaiter().GetResult();

        [Fact]
        public void WaitEndsWhenTheControlAppearsAndSaysHowLongItTook()
        {
            FakeWaitHost host = Desk();
            host.OnPoll = n => { if (n == 3) host.Controls = new List<WindowControlInfo> { Ctrl("button", "Finish") }; };
            AppCommandResponse r = Wait(host, "--control", "Finish", "--until", "appear");
            Assert.Equal(AppCommandExit.Done, r.ExitCode);
            Assert.True((bool)r.Data!["seen"]);
            Assert.Equal("appear", r.Data["until"]);
            Assert.Equal(200, r.Data["elapsedMs"]);
        }

        [Fact]
        public void WaitForGoneCountsAClosedWindowAsGone()
        {
            FakeWaitHost host = Desk(Ctrl("text", "Copying files"));
            host.OnPoll = n => { if (n == 2) host.Windows.Clear(); };
            AppCommandResponse r = Wait(host, "--control", "Copying files", "--until", "gone");
            Assert.Equal(AppCommandExit.Done, r.ExitCode);
            Assert.False((bool)r.Data!["seen"]);
            Assert.Equal("", r.Data["title"]);
        }

        [Fact]
        public void WaitForEnabledEndsAMomentAfterTheButtonIsEnabled()
        {
            FakeWaitHost host = Desk(Ctrl("button", "Next", enabled: false));
            host.OnPoll = n => { if (n == 31) host.Controls = new List<WindowControlInfo> { Ctrl("button", "Next") }; };
            AppCommandResponse r = Wait(host, "--control", "Next", "--until", "enabled", "--timeout-ms", "5000");
            Assert.Equal(AppCommandExit.Done, r.ExitCode);
            Assert.Equal(3000, r.Data!["elapsedMs"]);
            Assert.True((bool)ControlOf(r)["enabled"]);
        }

        [Fact]
        public void WaitForTextLooksAtTheValueAndTheNameWithoutRegardToCase()
        {
            FakeWaitHost value = Desk(Ctrl("edit", "Status", value: "Ready to install"));
            Assert.Equal(AppCommandExit.Done, Wait(value, "--control", "Status", "--until", "text", "--text", "READY").ExitCode);

            FakeWaitHost name = Desk(Ctrl("text", "Done: 12 files", automationId: "statusLine"));
            Assert.Equal(AppCommandExit.Done, Wait(name, "--control", "statusLine", "--until", "text", "--text", "12 files").ExitCode);
        }

        [Fact]
        public void AWaitThatRunsOutSaysWhatItSawLast()
        {
            FakeWaitHost host = Desk(Ctrl("button", "Next", enabled: false));
            AppCommandResponse r = Wait(host, "--control", "Next", "--until", "enabled", "--timeout-ms", "300");
            Assert.Equal(AppCommandExit.NotReady, r.ExitCode);
            Assert.Equal(AppCommandReasons.NotReached, r.Reason);
            Assert.Equal("The control was still disabled when the time ran out.", r.Message);
            Assert.True((bool)r.Data!["seen"]);
            Assert.False((bool)ControlOf(r)["enabled"]);

            FakeWaitHost empty = Desk();
            AppCommandResponse never = Wait(empty, "--control", "Finish", "--until", "appear", "--timeout-ms", "100");
            Assert.Equal(AppCommandReasons.NotReached, never.Reason);
            Assert.False((bool)never.Data!["seen"]);
        }

        [Fact]
        public void WaitRefusesAMissingOrMisplacedTextAndATimeoutOutOfRange()
        {
            FakeWaitHost host = Desk(Ctrl("button", "OK"));
            Assert.Equal(AppCommandExit.Usage, Wait(host, "--control", "OK", "--until", "text").ExitCode);
            Assert.Equal(AppCommandExit.Usage, Wait(host, "--control", "OK", "--until", "appear", "--text", "OK").ExitCode);
            Assert.Equal(AppCommandExit.Usage, Wait(host, "--control", "OK", "--until", "appear", "--timeout-ms", "50").ExitCode);
            Assert.Equal(0, host.Polls);
        }

        [Fact]
        public void WaitAnswersAtOnceForTwoWindowsAnElevatedOneTwoControlsOrAPasswordText()
        {
            FakeWaitHost windows = Desk(Ctrl("button", "OK"));
            windows.Windows.Add(Win(200, AppPid + 1, "Setup (2)"));
            Assert.Equal(AppCommandExit.Usage, Wait(windows, "--control", "OK", "--until", "appear").ExitCode);

            FakeWaitHost admin = Desk(Ctrl("button", "OK"));
            admin.ElevatedHandles.Add(new IntPtr(100));
            AppCommandResponse elevated = Wait(admin, "--control", "OK", "--until", "appear");
            Assert.Equal(AppCommandExit.Permission, elevated.ExitCode);
            Assert.Equal(AppCommandReasons.Elevation, elevated.Reason);

            FakeWaitHost twins = Desk(Ctrl("button", "OK", automationId: "a"), Ctrl("button", "OK", automationId: "b"));
            Assert.Equal(AppCommandExit.Usage, Wait(twins, "--control", "OK", "--until", "enabled").ExitCode);
            Assert.Equal(AppCommandExit.Done, Wait(twins, "--control", "OK", "--until", "appear").ExitCode);

            FakeWaitHost secret = Desk(new WindowControlInfo("password", "Password", 1, true, true, "x", null, null, 0, 0, 10, 10, false));
            AppCommandResponse refused = Wait(secret, "--control", "Password", "--until", "text", "--text", "x");
            Assert.Equal(AppCommandExit.Permission, refused.ExitCode);
            Assert.Equal(AppCommandReasons.PasswordField, refused.Reason);
        }

        [Fact]
        public void WaitKeepsWaitingOnAMinimizedWindow()
        {
            var host = new FakeWaitHost();
            host.Windows.Add(Win(100, AppPid, "Setup", minimized: true));
            host.Controls = new List<WindowControlInfo> { Ctrl("button", "OK") };
            host.OnPoll = n =>
            {
                if (n == 4)
                {
                    host.Windows.Clear();
                    host.Windows.Add(Win(100, AppPid, "Setup"));
                }
            };
            AppCommandResponse r = Wait(host, "--control", "OK", "--until", "gone", "--timeout-ms", "1000");
            // Minimized proves nothing either way; restored, the control is still there, so gone never holds.
            Assert.Equal(AppCommandReasons.NotReached, r.Reason);
            Assert.True(host.Polls > 4);
        }
    }
}
