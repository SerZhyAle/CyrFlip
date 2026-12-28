using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using CyrFlip;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>
    /// The five verbs of the layout and text group (ticket S0109): <c>layout list</c>, <c>layout current</c>,
    /// <c>layout switch</c>, <c>text convert</c>, <c>text flip-case</c>. Each handler is a pure function, so they run
    /// over a fake host (<see cref="ILayoutCommandHost"/>: entries, the active layout, CapsLock, the requests it was
    /// asked for) and over a converter with a fixed layout list - no keyboard, no window, no registry. The cases that
    /// need a running tray copy (a real switch in Notepad, a browser and a console, the elevated window, a cold
    /// <c>layout list</c> beside a live one) are <c>tools/uitest/Test-AppCommands.ps1</c>'s and the release's.
    /// </summary>
    public class AppCommandsLayoutTextTests
    {
        private static string T(string en) => en;

        private static LayoutEntry E(long hkl, string klid, string code, string label)
            => new LayoutEntry(new IntPtr(hkl), klid, code, label);

        private static LayoutEntry Us() => E(0x04090409, "00000409", "EN", "US");
        private static LayoutEntry Ru() => E(0x04190419, "00000419", "RU", "Russian");
        private static LayoutEntry De() => E(0x04070407, "00000407", "DE", "German");
        private static LayoutEntry Dvorak() => E(0x00010409, "00010409", "EN", "United States-Dvorak");

        private sealed class FakeHost : ILayoutCommandHost
        {
            public List<LayoutEntry> Installed = new List<LayoutEntry>();
            public LayoutEntry? ActiveEntry;
            public bool Caps = false;   // the knob a test turns; read through CapsLockOn
            public SwitchOutcome? Forced;
            public readonly List<IntPtr> Requests = new List<IntPtr>();
            public int AfterSwitchCalls;

            public IReadOnlyList<LayoutEntry> Entries() => Installed;
            public LayoutEntry? Active() => ActiveEntry;
            public bool CapsLockOn() => Caps;
            public SwitchOutcome Switch(IntPtr hkl)
            {
                Requests.Add(hkl);
                return Forced ?? SwitchOutcome.Requested;
            }
            public void AfterSwitch() => AfterSwitchCalls++;
        }

        private static FakeHost Host(LayoutEntry? active, params LayoutEntry[] installed)
            => new FakeHost { Installed = installed.ToList(), ActiveEntry = active };

        /// <summary>A command line through the shipped parser, so a case the parser refuses cannot be built by mistake.</summary>
        private static AppCommandInvocation Inv(params string[] args)
        {
            AppCommandLineResult parsed = AppCommandLine.Parse(args);
            Assert.Equal(AppCommandLineKind.Command, parsed.Kind);
            return parsed.Invocation!;
        }

        /// <summary>An invocation built past the parser, for what only the verb's own guard can see.</summary>
        private static AppCommandInvocation Raw(string verb, params string[] nameValuePairs)
        {
            var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < nameValuePairs.Length; i += 2) options[nameValuePairs[i]] = nameValuePairs[i + 1];
            return new AppCommandInvocation(AppCommandManifest.Shipped.Find(verb)!, new string[0], options);
        }

        private static AppCommandResponse Switch(FakeHost host, string to)
            => AppCommandsLayoutText.LayoutSwitch(Inv("layout", "switch", "--to", to), host, T);

        /// <summary>The seam that makes the table fallback deterministic: no layout is installed as far as the converter knows.</summary>
        private static string TableOnly(string text, string source, string target, bool symbols)
            => KeyboardLayoutConverter.Convert(text, source, target, symbols, true, _ => IntPtr.Zero);

        private static AppCommandResponse Convert(IReadOnlyList<LayoutEntry> installed, params string[] options)
            => AppCommandsLayoutText.TextConvert(Inv(new[] { "text", "convert" }.Concat(options).ToArray()), installed, TableOnly, T);

        private static AppCommandResponse Flip(params string[] options)
            => AppCommandsLayoutText.TextFlipCase(Inv(new[] { "text", "flip-case" }.Concat(options).ToArray()), T);

        private static Dictionary<string, object> Item(object entry) => Assert.IsType<Dictionary<string, object>>(entry);

        // ------------------------------------------------------------------ the manifest and the parser

        [Fact]
        public void TheFiveVerbsAreInTheManifestWithTheirRiskAndColdStart()
        {
            var expected = new (string Name, string Risk, string Cold)[]
            {
                ("layout list", "safe", "oneshot"),
                ("layout current", "safe", "refuse"),
                ("layout switch", "writes-user-data", "refuse"),
                ("text convert", "safe", "oneshot"),
                ("text flip-case", "safe", "oneshot"),
            };
            foreach (var (name, risk, cold) in expected)
            {
                AppCommandSpec spec = AppCommandManifest.Shipped.Find(name)!;
                Assert.NotNull(spec);
                Assert.Equal(risk, spec.Risk);
                Assert.Equal(cold, spec.ColdStart);
                Assert.NotNull(spec.Arg("json"));
                Assert.NotNull(spec.Arg("result"));
                Assert.False(spec.HasLegacyAlias);
                Assert.Equal("always", spec.Forward);
            }
        }

        [Fact]
        public void TheOptionsOfTheVerbsAreTheOnesTheDraftNamed()
        {
            Assert.True(AppCommandManifest.Shipped.Find("layout switch")!.Arg("to")!.Required);
            AppCommandSpec convert = AppCommandManifest.Shipped.Find("text convert")!;
            Assert.False(convert.Arg("text")!.Required);
            Assert.False(convert.Arg("in")!.Required);
            Assert.Equal("path", convert.Arg("in")!.Kind);
            Assert.False(convert.Arg("out")!.Required);
            Assert.Equal("path", convert.Arg("out")!.Kind);
            Assert.Equal("enum", convert.Arg("format")!.Kind);
            Assert.Equal(new[] { "lines", "json" }, convert.Arg("format")!.Values);
            Assert.Equal("bool", convert.Arg("overwrite")!.Kind);
            Assert.Contains(convert.OneOf, g => g.SequenceEqual(new[] { "text", "in" }));
            Assert.True(convert.Arg("from")!.Required);
            Assert.True(convert.Arg("to")!.Required);
            Assert.False(convert.Arg("symbols")!.Required);
            // The base parser's bool takes no next word, so "--symbols false" needs a value-taking kind.
            Assert.Equal("enum", convert.Arg("symbols")!.Kind);
            Assert.Equal(new[] { "true", "false" }, convert.Arg("symbols")!.Values);

            AppCommandSpec flip = AppCommandManifest.Shipped.Find("text flip-case")!;
            Assert.False(flip.Arg("text")!.Required);
            Assert.False(flip.Arg("in")!.Required);
            Assert.Equal("path", flip.Arg("in")!.Kind);
            Assert.False(flip.Arg("out")!.Required);
            Assert.Equal("path", flip.Arg("out")!.Kind);
            Assert.Equal("enum", flip.Arg("format")!.Kind);
            Assert.Equal(new[] { "lines", "json" }, flip.Arg("format")!.Values);
            Assert.Equal("bool", flip.Arg("overwrite")!.Kind);
            Assert.Contains(flip.OneOf, g => g.SequenceEqual(new[] { "text", "in" }));
        }

        [Theory]
        [InlineData("layout|list")]
        [InlineData("layout|list|--result|out.json")]
        [InlineData("layout|current|--json")]
        [InlineData("LAYOUT|SWITCH|--to|next")]
        [InlineData("layout|switch|--to=ru|--result|out.json")]
        [InlineData("text|convert|--text|ghbdtn|--from|en|--to|ru")]
        [InlineData("text|convert|--text|ghbdtn|--from|en|--to|ru|--symbols|false|--result|t.json")]
        [InlineData("text|convert|--text|ghbdtn|--from|en|--to|ru|--symbols=FALSE")]
        [InlineData("text|convert|--text|ghbdtn|--from|en|--to|ru|--symbols|true")]
        [InlineData("text|convert|--in|names.txt|--out|fixed.txt|--from|en|--to|ru")]
        [InlineData("text|convert|--in|names.json|--out|fixed.json|--format|json|--overwrite|--from|en|--to|ru")]
        [InlineData("text|flip-case|--text|hELLO")]
        [InlineData("text|flip-case|--in|names.txt|--out|fixed.txt|--format|lines|--overwrite")]
        public void GoodOptionsAreACommand(string line)
            => Assert.Equal(AppCommandLineKind.Command, AppCommandLine.Parse(line.Split('|')).Kind);

        [Theory]
        [InlineData("layout|switch")]
        [InlineData("layout|switch|--to")]
        [InlineData("layout|list|--to|en")]
        [InlineData("layout|current|extra")]
        [InlineData("text|convert|--text|a|--from|en")]
        [InlineData("text|convert|--text|a|--to|ru")]
        [InlineData("text|convert|--from|en|--to|ru")]
        [InlineData("text|convert|--text|a|--in|b.txt|--out|c.txt|--from|en|--to|ru")]
        [InlineData("text|convert|--text|a|--from|en|--to|ru|--symbols|maybe")]
        [InlineData("text|convert|--text|a|--from|en|--to|ru|--symbols")]
        [InlineData("text|convert|--in|a.txt|--out|b.txt|--format|csv|--from|en|--to|ru")]
        [InlineData("text|flip-case")]
        [InlineData("text|flip-case|--text|a|--in|b.txt|--out|c.txt")]
        [InlineData("text|flip-case|--text|a|--from|en")]
        [InlineData("text|flip-case|--in|a.txt|--out|b.txt|--format|xml")]
        public void AnythingElseIsRefusedAsABadArgument(string line)
        {
            AppCommandLineResult parsed = AppCommandLine.Parse(line.Split('|'));
            Assert.Equal(AppCommandLineKind.Refused, parsed.Kind);
            Assert.Equal(AppCommandReasons.BadArgument, parsed.Reason);
        }

        [Fact]
        public void TheParsersBoundIsTighterThanTheVerbsAndStopsATextFirst()
        {
            Assert.Equal(AppCommandLineKind.Command,
                AppCommandLine.Parse(new[] { "text", "flip-case", "--text", new string('a', 32768) }).Kind);
            AppCommandLineResult over = AppCommandLine.Parse(new[] { "text", "flip-case", "--text", new string('a', 32769) });
            Assert.Equal(AppCommandLineKind.Refused, over.Kind);
            Assert.Equal(AppCommandReasons.TooLarge, over.Reason);
        }

        [Fact]
        public void LayoutSwitchIsRefusedByTheClassGateWhileTheSettingIsOffWhateverItsValueIs()
        {
            // The gate runs before the handler, so a bad --to is 12, not 10, while other programs may not ask.
            AppCommandInvocation bad = Inv("layout", "switch", "--to", "banana");
            AppCommandResponse? refused = AppCommandVerbs.RiskGate(bad.Spec, false, false, T);
            Assert.NotNull(refused);
            Assert.Equal(AppCommandReasons.SwitchOff, refused!.Reason);
            Assert.Equal(12, refused.ExitCode);
            Assert.Null(AppCommandVerbs.RiskGate(bad.Spec, true, false, T));
            foreach (string safe in new[] { "layout list", "layout current", "text convert", "text flip-case" })
                Assert.Null(AppCommandVerbs.RiskGate(AppCommandManifest.Shipped.Find(safe)!, false, false, T));
        }

        // ------------------------------------------------------------------ layout list

        [Fact]
        public void ListAnswersEveryLayoutInWindowsOrderWithItsKlidCodeAndLabel()
        {
            AppCommandResponse r = AppCommandsLayoutText.LayoutList(new[] { Dvorak(), Ru(), Us() }, Ru(), running: true, T);

            Assert.Equal(0, r.ExitCode);
            Assert.Equal("done", r.Status);
            Assert.Equal(3, r.Data!["count"]);
            object[] layouts = Assert.IsType<object[]>(r.Data["layouts"]);
            Assert.Equal(new[] { "00010409", "00000419", "00000409" }, layouts.Select(l => (string)Item(l)["klid"]));
            Assert.Equal(new[] { "EN", "RU", "EN" }, layouts.Select(l => (string)Item(l)["code"]));
            Assert.Equal(new[] { "United States-Dvorak", "Russian", "US" }, layouts.Select(l => (string)Item(l)["label"]));
        }

        [Fact]
        public void InTheRunningCopyExactlyOneLayoutIsCurrent()
        {
            AppCommandResponse r = AppCommandsLayoutText.LayoutList(new[] { Us(), Ru(), De() }, Ru(), running: true, T);
            object[] layouts = Assert.IsType<object[]>(r.Data!["layouts"]);
            Assert.Equal(new[] { false, true, false }, layouts.Select(l => (bool)Item(l)["current"]));
        }

        [Fact]
        public void WithNoWindowToReadCurrentIsFalseEverywhereButStillThere()
        {
            AppCommandResponse r = AppCommandsLayoutText.LayoutList(new[] { Us(), Ru() }, null, running: true, T);
            object[] layouts = Assert.IsType<object[]>(r.Data!["layouts"]);
            Assert.All(layouts, l => Assert.Equal(false, Item(l)["current"]));
        }

        [Fact]
        public void InAOneShotProcessThereIsNoCurrentAtAll()
        {
            AppCommandResponse r = AppCommandsLayoutText.LayoutList(new[] { Us(), Ru() }, null, running: false, T);
            Assert.Equal(0, r.ExitCode);
            object[] layouts = Assert.IsType<object[]>(r.Data!["layouts"]);
            Assert.All(layouts, l => Assert.False(Item(l).ContainsKey("current")));
            Assert.Equal(2, r.Data["count"]);
        }

        [Fact]
        public void TheSameEntriesListTheSameInTheInstanceAndInAOneShotProcess()
        {
            LayoutEntry[] installed = { Us(), Ru(), Dvorak() };
            AppCommandResponse instance = AppCommandsLayoutText.LayoutList(installed, Us(), running: true, T);
            AppCommandResponse oneShot = AppCommandsLayoutText.LayoutList(installed, null, running: false, T);
            string[] Klids(AppCommandResponse r) => ((object[])r.Data!["layouts"]).Select(l => (string)Item(l)["klid"]).ToArray();
            Assert.Equal(Klids(instance), Klids(oneShot));
        }

        [Fact]
        public void NoLayoutsAtAllIsAFailureNeverAnEmptyList()
        {
            AppCommandResponse r = AppCommandsLayoutText.LayoutList(new LayoutEntry[0], null, running: false, T);
            Assert.Equal(1, r.ExitCode);
            Assert.Equal("failed", r.Status);
            Assert.Null(r.Data);
        }

        [Fact]
        public void TheLiveEntriesFollowGetKeyboardLayoutListInItsOrder()
        {
            IReadOnlyList<LayoutEntry> entries = IndicatorLayoutHost.InstalledEntries();
            IntPtr[] installed = KeyboardLayoutConverter.InstalledLayouts();
            Assert.NotEmpty(entries);
            Assert.True(entries.Count <= installed.Length);
            // An entry is skipped only when no KLID could be worked out; the rest keep Windows' order.
            Assert.Equal(entries.Select(e => e.Hkl), installed.Where(h => LayoutIdentity.KlidForHkl(h).Length > 0));
            Assert.All(entries, e =>
            {
                Assert.Equal(8, e.Klid.Length);
                Assert.Equal(e.Klid, e.Klid.ToUpperInvariant());
                Assert.NotEmpty(e.Code);
                Assert.NotNull(e.Label);
            });
        }

        // ------------------------------------------------------------------ layout current

        [Fact]
        public void CurrentAnswersTheCodeTheKlidAndTheCapsLockOfTheWindow()
        {
            AppCommandResponse on = AppCommandsLayoutText.LayoutCurrent(Ru(), true, T);
            Assert.Equal(0, on.ExitCode);
            Assert.Equal("RU", on.Data!["code"]);
            Assert.Equal("00000419", on.Data["klid"]);
            Assert.Equal(true, on.Data["capsLock"]);
            AppCommandResponse off = AppCommandsLayoutText.LayoutCurrent(Us(), false, T);
            Assert.Equal("EN", off.Data!["code"]);
            Assert.Equal(false, off.Data["capsLock"]);
        }

        [Fact]
        public void CurrentWithNoUsableWindowIsElevenTargetMissing()
        {
            AppCommandResponse r = AppCommandsLayoutText.LayoutCurrent(null, false, T);
            Assert.Equal(11, r.ExitCode);
            Assert.Equal(AppCommandReasons.TargetMissing, r.Reason);
            Assert.Null(r.Data);
        }

        // ------------------------------------------------------------------ layout switch

        [Fact]
        public void SwitchByCodeAsksForThatLayoutAndTheMarkerIsPolledAfter()
        {
            FakeHost host = Host(Us(), Us(), Ru());
            AppCommandResponse r = Switch(host, "ru");

            Assert.Equal(0, r.ExitCode);
            Assert.Equal(new[] { Ru().Hkl }, host.Requests);
            Assert.Equal("00000419", r.Data!["klid"]);
            Assert.Equal("RU", r.Data["code"]);
            Assert.Equal(true, r.Data["switched"]);
            Assert.Equal(1, host.AfterSwitchCalls);
        }

        [Fact]
        public void SwitchByKlidIsExactAndTakesAnAlternateLayout()
        {
            FakeHost host = Host(Ru(), Us(), Ru(), Dvorak());
            AppCommandResponse r = Switch(host, "00010409");

            Assert.Equal(new[] { Dvorak().Hkl }, host.Requests);
            Assert.Equal("00010409", r.Data!["klid"]);
            Assert.Equal("EN", r.Data["code"]);
            Assert.Equal(true, r.Data["switched"]);
        }

        [Fact]
        public void ACodeThatTwoInstalledLayoutsCarryTakesTheFirstInWindowsOrder()
        {
            FakeHost dvorakFirst = Host(Ru(), Dvorak(), Ru(), Us());
            Switch(dvorakFirst, "en");
            Assert.Equal(new[] { Dvorak().Hkl }, dvorakFirst.Requests);

            FakeHost usFirst = Host(Ru(), Us(), Ru(), Dvorak());
            Switch(usFirst, "EN");
            Assert.Equal(new[] { Us().Hkl }, usFirst.Requests);
        }

        [Fact]
        public void NextIsTheTrayClicksRotationAndWrapsAtTheEnd()
        {
            LayoutEntry[] installed = { Us(), Ru(), De() };
            FakeHost fromUs = Host(Us(), installed);
            Assert.Equal("00000419", Switch(fromUs, "next").Data!["klid"]);
            Assert.Equal(new[] { Ru().Hkl }, fromUs.Requests);

            FakeHost fromDe = Host(De(), installed);
            Assert.Equal("00000409", Switch(fromDe, "NEXT").Data!["klid"]);
            Assert.Equal(new[] { Us().Hkl }, fromDe.Requests);
        }

        [Fact]
        public void NextFromALayoutNotInTheListGoesToTheFirstOne()
        {
            FakeHost host = Host(Dvorak(), Us(), Ru());
            Switch(host, "next");
            Assert.Equal(new[] { Us().Hkl }, host.Requests);
        }

        [Fact]
        public void NextWithOneLayoutAnswersZeroNotSwitchedAndAsksForNothing()
        {
            // Nothing failed, and a command has no screen to say it on: answered, with the only layout.
            FakeHost host = Host(null, Us());
            AppCommandResponse r = Switch(host, "next");

            Assert.Equal(0, r.ExitCode);
            Assert.Equal(false, r.Data!["switched"]);
            Assert.Equal("00000409", r.Data["klid"]);
            Assert.Equal("EN", r.Data["code"]);
            Assert.Empty(host.Requests);
            Assert.Equal(0, host.AfterSwitchCalls);
        }

        [Fact]
        public void AskingForTheLayoutTheWindowAlreadyHasPostsNothingAndSaysSwitchedFalse()
        {
            FakeHost host = Host(Us(), Us(), Ru());
            AppCommandResponse byCode = Switch(host, "en");
            AppCommandResponse byKlid = Switch(host, "00000409");

            Assert.Equal(0, byCode.ExitCode);
            Assert.Equal(false, byCode.Data!["switched"]);
            Assert.Equal(0, byKlid.ExitCode);
            Assert.Equal(false, byKlid.Data!["switched"]);
            Assert.Empty(host.Requests);
            Assert.Equal(0, host.AfterSwitchCalls);
        }

        [Fact]
        public void AHostThatFindsTheLayoutAlreadyThereAnswersTheSameWay()
        {
            FakeHost host = Host(Us(), Us(), Ru());
            host.Forced = SwitchOutcome.AlreadyActive;
            AppCommandResponse r = Switch(host, "ru");
            Assert.Equal(0, r.ExitCode);
            Assert.Equal(false, r.Data!["switched"]);
            Assert.Equal(0, host.AfterSwitchCalls);
        }

        [Fact]
        public void AWellFormedLayoutThatIsNotInstalledIsElevenTargetMissingAndNothingIsRequested()
        {
            FakeHost host = Host(Us(), Us(), Ru());
            // A KLID Windows can name, a curated code, and a culture that is not curated.
            foreach (string value in new[] { "0000040A", "de", "nl" })
            {
                AppCommandResponse r = Switch(host, value);
                Assert.Equal(11, r.ExitCode);
                Assert.Equal(AppCommandReasons.TargetMissing, r.Reason);
            }
            Assert.Empty(host.Requests);
            Assert.Equal(0, host.AfterSwitchCalls);
        }

        [Fact]
        public void AValueThatNamesNothingIsTenBadArgument()
        {
            FakeHost host = Host(Us(), Us(), Ru());
            foreach (string value in new[] { "zz", "banana", "00000000", "FFFFFFFF", "e", "en-US" })
            {
                AppCommandResponse r = Switch(host, value);
                Assert.Equal(10, r.ExitCode);
                Assert.Equal(AppCommandReasons.BadArgument, r.Reason);
            }
            Assert.Empty(host.Requests);
        }

        [Fact]
        public void AnEmptyValueIsTenToo()
        {
            // Past the parser: --to= parses as an empty string, which names nothing.
            FakeHost host = Host(Us(), Us(), Ru());
            AppCommandResponse r = AppCommandsLayoutText.LayoutSwitch(Raw("layout switch", "to", ""), host, T);
            Assert.Equal(10, r.ExitCode);
            Assert.Equal(AppCommandReasons.BadArgument, r.Reason);
        }

        [Fact]
        public void WithNoUsableWindowSwitchIsElevenTargetMissing()
        {
            FakeHost host = Host(null, Us(), Ru());
            foreach (string value in new[] { "ru", "00000419", "next" })
            {
                AppCommandResponse r = Switch(host, value);
                Assert.Equal(11, r.ExitCode);
                Assert.Equal(AppCommandReasons.TargetMissing, r.Reason);
            }
            Assert.Empty(host.Requests);
        }

        [Fact]
        public void AHostWhoseWindowVanishedMeanwhileIsElevenToo()
        {
            FakeHost host = Host(Us(), Us(), Ru());
            host.Forced = SwitchOutcome.NoWindow;
            AppCommandResponse r = Switch(host, "ru");
            Assert.Equal(11, r.ExitCode);
            Assert.Equal(AppCommandReasons.TargetMissing, r.Reason);
            Assert.Equal(0, host.AfterSwitchCalls);
        }

        [Fact]
        public void AMessageEchoesOnlyTheLayoutValueTheCallerTypedAndNeverALineBreak()
        {
            FakeHost host = Host(Us(), Us(), Ru());
            // Eight hexadecimal digits is a KLID Windows can name (language 0x0407): named but absent, so the value is echoed.
            AppCommandResponse r = Switch(host, "00000407");
            Assert.Contains("00000407", r.Message);

            AppCommandResponse convert = AppCommandsLayoutText.TextConvert(
                Raw("text convert", "text", "a", "from", "de", "to", "fr"), new[] { Us() }, TableOnly, T);
            Assert.Equal(10, convert.ExitCode);
            Assert.DoesNotContain("\n", convert.Message);
        }

        // ------------------------------------------------------------------ text convert

        [Fact]
        public void ConvertTurnsGhbdtnIntoPrivetAndBackThroughTheTable()
        {
            AppCommandResponse forward = Convert(new[] { Us(), Ru() }, "--text", "ghbdtn", "--from", "en", "--to", "ru");
            Assert.Equal(0, forward.ExitCode);
            Assert.Equal("привет", forward.Data!["text"]);
            Assert.Equal(true, forward.Data["changed"]);

            AppCommandResponse back = Convert(new[] { Us(), Ru() }, "--text", "привет", "--from", "ru", "--to", "en");
            Assert.Equal("ghbdtn", back.Data!["text"]);
            Assert.Equal(true, back.Data["changed"]);
        }

        [Fact]
        public void TheSeededPairConvertsOnAMachineWithoutTheRussianKeyboard()
        {
            // No Russian layout installed: by code the language falls back to its curated primary KLID, by KLID it is exact,
            // and the pair is the one the product has a table for.
            AppCommandResponse byCode = Convert(new[] { Us() }, "--text", "ghbdtn", "--from", "en", "--to", "ru");
            Assert.Equal("привет", byCode.Data!["text"]);
            AppCommandResponse byKlid = Convert(new LayoutEntry[0], "--text", "ghbdtn", "--from", "00000409", "--to", "00000419");
            Assert.Equal("привет", byKlid.Data!["text"]);
        }

        [Fact]
        public void SymbolsIsTrueWhenAbsentAndFalseWhenAsked()
        {
            LayoutEntry[] installed = { Us(), Ru() };
            Assert.Equal(".привет", Convert(installed, "--text", "/ghbdtn", "--from", "en", "--to", "ru").Data!["text"]);
            Assert.Equal(".привет", Convert(installed, "--text", "/ghbdtn", "--from", "en", "--to", "ru", "--symbols", "true").Data!["text"]);
            Assert.Equal("/привет", Convert(installed, "--text", "/ghbdtn", "--from", "en", "--to", "ru", "--symbols", "false").Data!["text"]);
        }

        [Fact]
        public void MixedTextIsFixedPerCharacterInOnePress()
        {
            AppCommandResponse r = Convert(new[] { Us(), Ru() }, "--text", "ghbdtnпривет", "--from", "en", "--to", "ru");
            Assert.Equal("приветghbdtn", r.Data!["text"]);
        }

        [Fact]
        public void ATextWithNoCounterpartComesBackUnchangedWithChangedFalse()
        {
            AppCommandResponse r = Convert(new[] { Us(), Ru() }, "--text", "123", "--from", "en", "--to", "ru");
            Assert.Equal(0, r.ExitCode);
            Assert.Equal("123", r.Data!["text"]);
            Assert.Equal(false, r.Data["changed"]);
        }

        [Fact]
        public void ACharacterOutsideTheBasicPlanePassesThroughUnchanged()
        {
            AppCommandResponse r = Convert(new[] { Us(), Ru() }, "--text", "\U0001F600ghbdtn", "--from", "en", "--to", "ru");
            Assert.Equal("\U0001F600привет", r.Data!["text"]);
        }

        [Fact]
        public void ALayoutThatIsNotInstalledAndHasNoTableIsTenAndNamesTheValue()
        {
            LayoutEntry[] installed = { Us(), Ru() };

            AppCommandResponse from = Convert(installed, "--text", "a", "--from", "de", "--to", "en");
            Assert.Equal(10, from.ExitCode);
            Assert.Equal(AppCommandReasons.BadArgument, from.Reason);
            Assert.Contains("\"de\"", from.Message);

            AppCommandResponse to = Convert(installed, "--text", "a", "--from", "en", "--to", "de");
            Assert.Equal(10, to.ExitCode);
            Assert.Contains("\"de\"", to.Message);

            AppCommandResponse klid = Convert(installed, "--text", "a", "--from", "00000409", "--to", "0000040C");
            Assert.Equal(10, klid.ExitCode);
            Assert.Contains("0000040C", klid.Message);

            // A culture that is not curated is named but absent: 10 as well, with the same words.
            AppCommandResponse culture = Convert(installed, "--text", "a", "--from", "nl", "--to", "en");
            Assert.Equal(10, culture.ExitCode);
            Assert.Contains("\"nl\"", culture.Message);
        }

        [Fact]
        public void AnInstalledPairThatIsNotTheBuiltInOneConvertsThroughTheInjectedConverter()
        {
            // Both layouts are installed, so the handler lets the converter work; what it does is the converter's own
            // (the live Win32 path is KeyboardLayoutConverterTests'). Here the converter is a probe.
            string? seenFrom = null, seenTo = null; bool? seenSymbols = null;
            AppCommandResponse r = AppCommandsLayoutText.TextConvert(
                Inv("text", "convert", "--text", "abc", "--from", "de", "--to", "fr", "--symbols", "false"),
                new[] { De(), E(0x040C040C, "0000040C", "FR", "French") },
                (text, source, target, symbols) => { seenFrom = source; seenTo = target; seenSymbols = symbols; return text.ToUpperInvariant(); },
                T);

            Assert.Equal(0, r.ExitCode);
            Assert.Equal("ABC", r.Data!["text"]);
            Assert.Equal(true, r.Data["changed"]);
            Assert.Equal("00000407", seenFrom);
            Assert.Equal("0000040C", seenTo);
            Assert.Equal(false, seenSymbols);
        }

        [Fact]
        public void AnUnnamedSymbolsOptionReachesTheConverterAsTrue()
        {
            bool? seen = null;
            AppCommandsLayoutText.TextConvert(
                Inv("text", "convert", "--text", "abc", "--from", "en", "--to", "ru"),
                new[] { Us(), Ru() }, (text, source, target, symbols) => { seen = symbols; return text; }, T);
            Assert.Equal(true, seen);
        }

        [Fact]
        public void TheSameLayoutOnBothSidesIsTen()
        {
            LayoutEntry[] installed = { Us(), Ru() };
            Assert.Equal(10, Convert(installed, "--text", "a", "--from", "en", "--to", "en").ExitCode);
            Assert.Equal(10, Convert(installed, "--text", "a", "--from", "en", "--to", "00000409").ExitCode);
            Assert.Equal(10, Convert(installed, "--text", "a", "--from", "00000419", "--to", "RU").ExitCode);
            // Two codes resolving to one layout are one layout, even when only the curated KLID stands behind them.
            Assert.Equal(10, Convert(new LayoutEntry[0], "--text", "a", "--from", "ru", "--to", "00000419").ExitCode);
            Assert.Equal(AppCommandReasons.BadArgument, Convert(installed, "--text", "a", "--from", "en", "--to", "en").Reason);
        }

        [Fact]
        public void AValueThatNamesNothingOrIsNextIsTenOnEitherSide()
        {
            LayoutEntry[] installed = { Us(), Ru() };
            foreach (string bad in new[] { "banana", "zz", "next", "00000000", "FFFFFFFF", "" })
            {
                AppCommandResponse from = AppCommandsLayoutText.TextConvert(
                    Raw("text convert", "text", "a", "from", bad, "to", "ru"), installed, TableOnly, T);
                Assert.Equal(10, from.ExitCode);
                Assert.Equal(AppCommandReasons.BadArgument, from.Reason);
                AppCommandResponse to = AppCommandsLayoutText.TextConvert(
                    Raw("text convert", "text", "a", "from", "en", "to", bad), installed, TableOnly, T);
                Assert.Equal(10, to.ExitCode);
            }
        }

        // ------------------------------------------------------------------ text flip-case

        [Fact]
        public void FlipCaseTurnsHelloIntoHelloWithChangedTrue()
        {
            AppCommandResponse r = Flip("--text", "hELLO");
            Assert.Equal(0, r.ExitCode);
            Assert.Equal("Hello", r.Data!["text"]);
            Assert.Equal(true, r.Data["changed"]);
            Assert.Equal("пРИВЕТ", Flip("--text", "Привет").Data!["text"]);
            Assert.Equal("Ab1 Вг", Flip("--text", "aB1 вГ").Data!["text"]);
        }

        [Fact]
        public void ATextWithNoCasedLetterComesBackUnchangedWithChangedFalse()
        {
            AppCommandResponse r = Flip("--text", "123 !?");
            Assert.Equal(0, r.ExitCode);
            Assert.Equal("123 !?", r.Data!["text"]);
            Assert.Equal(false, r.Data["changed"]);
        }

        // ------------------------------------------------------------------ the bounds of a text

        [Fact]
        public void AnEmptyTextOrNoTextIsTenOnBothTextVerbs()
        {
            foreach (AppCommandResponse r in new[]
            {
                AppCommandsLayoutText.TextFlipCase(Raw("text flip-case", "text", ""), T),
                AppCommandsLayoutText.TextFlipCase(Raw("text flip-case"), T),
                AppCommandsLayoutText.TextConvert(Raw("text convert", "text", "", "from", "en", "to", "ru"), new[] { Us(), Ru() }, TableOnly, T),
                AppCommandsLayoutText.TextConvert(Raw("text convert", "from", "en", "to", "ru"), new[] { Us(), Ru() }, TableOnly, T),
            })
            {
                Assert.Equal(10, r.ExitCode);
                Assert.Equal(AppCommandReasons.BadArgument, r.Reason);
            }
        }

        [Fact]
        public void TheVerbsOwnLimitIsThirtyTwoThousandSevenHundredSixtyEightCharacters()
        {
            string atLimit = new string('1', AppCommandsLayoutText.MaxTextChars);
            Assert.Equal(0, AppCommandsLayoutText.TextFlipCase(Raw("text flip-case", "text", new string('a', AppCommandsLayoutText.MaxTextChars)), T).ExitCode);
            AppCommandResponse convert = AppCommandsLayoutText.TextConvert(
                Raw("text convert", "text", atLimit, "from", "en", "to", "ru"), new[] { Us(), Ru() }, TableOnly, T);
            Assert.Equal(0, convert.ExitCode);
            Assert.Equal(false, convert.Data!["changed"]);

            string over = new string('a', AppCommandsLayoutText.MaxTextChars + 1);
            AppCommandResponse flip = AppCommandsLayoutText.TextFlipCase(Raw("text flip-case", "text", over), T);
            Assert.Equal(10, flip.ExitCode);
            Assert.Equal(AppCommandReasons.TooLarge, flip.Reason);
            AppCommandResponse tooMuch = AppCommandsLayoutText.TextConvert(
                Raw("text convert", "text", over, "from", "en", "to", "ru"), new[] { Us(), Ru() }, TableOnly, T);
            Assert.Equal(10, tooMuch.ExitCode);
            Assert.Equal(AppCommandReasons.TooLarge, tooMuch.Reason);
        }

        [Fact]
        public void AConversionThatGrowsPastOneAnswerLineIsRefusedNotCutAndNotLeftUnreadable()
        {
            // 32768 Latin letters are 32768 bytes - the parser takes them - and the same keys in Cyrillic are 65536:
            // more than the 64 KiB line a caller reads. Refused with its own reason, in both the instance and a one-shot.
            string latin = new string('g', 32768);
            Assert.Equal(AppCommandLineKind.Command, AppCommandLine.Parse(new[] { "text", "convert", "--text", latin, "--from", "en", "--to", "ru" }).Kind);
            AppCommandResponse r = AppCommandsLayoutText.TextConvert(
                Raw("text convert", "text", latin, "from", "en", "to", "ru"), new[] { Us(), Ru() }, TableOnly, T);
            Assert.Equal(10, r.ExitCode);
            Assert.Equal(AppCommandReasons.TooLarge, r.Reason);
            Assert.Null(r.Data);

            // Half of it fits, and the answer line stays under the bound the caller reads.
            AppCommandResponse half = AppCommandsLayoutText.TextConvert(
                Raw("text convert", "text", new string('g', 16384), "from", "en", "to", "ru"), new[] { Us(), Ru() }, TableOnly, T);
            Assert.Equal(0, half.ExitCode);
            Assert.True(System.Text.Encoding.UTF8.GetByteCount(AppCommandProtocol.Serialize(half)) <= AppCommandLine.MaxRequestBytes);
        }

        [Fact]
        public void NoMessageCarriesTheCallersText()
        {
            const string marker = "SECRET-MARKER-4711";
            AppCommandResponse[] answers =
            {
                Flip("--text", marker),
                Convert(new[] { Us(), Ru() }, "--text", marker, "--from", "en", "--to", "ru"),
                Convert(new[] { Us(), Ru() }, "--text", marker, "--from", "de", "--to", "en"),
                Convert(new[] { Us(), Ru() }, "--text", marker, "--from", "en", "--to", "en"),
            };
            Assert.All(answers, a => Assert.DoesNotContain(marker, a.Message));
        }

        // ------------------------------------------------------------------ batch file form (CYRFLP-0265)

        private sealed class FakeBatchFs : ITextBatchFileSystem
        {
            public readonly HashSet<string> Dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, byte[]> Files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            public long? ForcedLength;
            public Exception? OnRead;
            public Exception? OnWrite;
            public bool FailMoveNoReplace;

            public FakeBatchFs(params string[] dirs)
            {
                foreach (string d in dirs) Dirs.Add(d.TrimEnd('\\'));
            }

            public void PutText(string path, string text, bool bom = false)
            {
                byte[] body = new UTF8Encoding(false).GetBytes(text);
                if (bom)
                {
                    byte[] withBom = new byte[body.Length + 3];
                    withBom[0] = 0xEF; withBom[1] = 0xBB; withBom[2] = 0xBF;
                    Buffer.BlockCopy(body, 0, withBom, 3, body.Length);
                    Files[path] = withBom;
                }
                else Files[path] = body;
            }

            public string ReadUtf8(string path) => new UTF8Encoding(false, true).GetString(Files[path]);

            public bool DirectoryExists(string path) => Dirs.Contains(path.TrimEnd('\\'));
            public void CreateDirectory(string path) => Dirs.Add(path.TrimEnd('\\'));
            public bool FileExists(string path) => Files.ContainsKey(path) || DirectoryExists(path);
            public long FileLength(string path)
            {
                if (OnRead != null) throw OnRead;
                return ForcedLength ?? Files[path].LongLength;
            }
            public byte[] ReadAllBytes(string path)
            {
                if (OnRead != null) throw OnRead;
                return Files[path];
            }
            public void WriteAllBytes(string path, byte[] bytes)
            {
                if (OnWrite != null) throw OnWrite;
                Files[path] = bytes;
            }
            public bool MoveNoReplace(string from, string to)
            {
                if (FailMoveNoReplace || Files.ContainsKey(to)) return false;
                Files[to] = Files[from];
                Files.Remove(from);
                return true;
            }
            public bool MoveReplace(string from, string to)
            {
                if (OnWrite != null) throw OnWrite;
                Files[to] = Files[from];
                Files.Remove(from);
                return true;
            }
            public void DeleteFile(string path) => Files.Remove(path);
        }

        private static AppCommandResponse ConvertBatch(FakeBatchFs fs, string workingDir, IReadOnlyList<LayoutEntry> installed,
            params string[] options)
            => AppCommandsLayoutText.TextConvert(Inv(new[] { "text", "convert" }.Concat(options).ToArray()),
                installed, workingDir, TableOnly, fs, T);

        private static AppCommandResponse FlipBatch(FakeBatchFs fs, string workingDir, params string[] options)
            => AppCommandsLayoutText.TextFlipCase(Inv(new[] { "text", "flip-case" }.Concat(options).ToArray()),
                workingDir, fs, T);

        [Fact]
        public void ConvertBatchTwoHundredLinesPreservesExactInputOrder()
        {
            var fs = new FakeBatchFs(@"C:\work");
            var lines = Enumerable.Range(1, 200).Select(i => i % 2 == 0 ? "ghbdtn_" + i : "vbh_" + i).ToArray();
            fs.PutText(@"C:\work\in.txt", string.Join("\r\n", lines) + "\r\n");

            AppCommandResponse r = ConvertBatch(fs, @"C:\work", new[] { Us(), Ru() },
                "--in", "in.txt", "--out", "out.txt", "--from", "en", "--to", "ru");

            Assert.Equal(0, r.ExitCode);
            Assert.Equal("done", r.Status);
            Assert.Equal(@"C:\work\out.txt", r.Data!["path"]);
            Assert.Equal("lines", r.Data["format"]);
            Assert.Equal(200, r.Data["count"]);
            Assert.Equal(200, r.Data["changedCount"]);
            Assert.Equal(true, r.Data["changed"]);

            string written = fs.ReadUtf8(@"C:\work\out.txt");
            Assert.EndsWith("\n", written);
            string[] actual = written.TrimEnd('\n').Split('\n');
            Assert.Equal(200, actual.Length);
            for (int i = 0; i < 200; i++)
                Assert.Equal((i + 1) % 2 == 0 ? "привет_" + (i + 1) : "мир_" + (i + 1), actual[i]);
        }

        [Fact]
        public void ConvertBatchTwoHundredJsonItemsPreservesExactInputOrder()
        {
            var fs = new FakeBatchFs(@"C:\work");
            string[] inputs = Enumerable.Range(1, 200).Select(i => "ghbdtn " + i).ToArray();
            fs.PutText(@"C:\work\names.json", new JavaScriptSerializer().Serialize(inputs), bom: true);

            AppCommandResponse r = ConvertBatch(fs, @"C:\work", new[] { Us() },
                "--in", @"C:\work\names.json", "--out", @"C:\work\fixed.json", "--from", "en", "--to", "ru");

            Assert.Equal(0, r.ExitCode);
            Assert.Equal("json", r.Data!["format"]);
            Assert.Equal(200, r.Data["count"]);
            Assert.Equal(200, r.Data["changedCount"]);
            Assert.Equal(true, r.Data["changed"]);

            object[] output = Assert.IsType<object[]>(new JavaScriptSerializer().DeserializeObject(fs.ReadUtf8(@"C:\work\fixed.json")));
            Assert.Equal(200, output.Length);
            for (int i = 0; i < 200; i++)
                Assert.Equal("привет " + (i + 1), (string)output[i]);
        }

        [Fact]
        public void FlipCaseBatchTwoHundredLinesAndJsonPreservesOrderAndChangedCounts()
        {
            var fs = new FakeBatchFs(@"C:\work");
            var lines = Enumerable.Range(1, 200).Select(i => i % 10 == 0 ? "123_" + i : "hELLO_" + i).ToArray();
            fs.PutText(@"C:\work\in.txt", string.Join("\n", lines) + "\n");

            AppCommandResponse linesResp = FlipBatch(fs, @"C:\work", "--in", "in.txt", "--out", "out.txt");
            Assert.Equal(0, linesResp.ExitCode);
            Assert.Equal(200, linesResp.Data!["count"]);
            Assert.Equal(180, linesResp.Data["changedCount"]);
            Assert.Equal(true, linesResp.Data["changed"]);
            string[] outLines = fs.ReadUtf8(@"C:\work\out.txt").TrimEnd('\n').Split('\n');
            Assert.Equal(200, outLines.Length);
            Assert.Equal("Hello_1", outLines[0]);
            Assert.Equal("123_10", outLines[9]);

            fs.PutText(@"C:\work\items.tmp", "[\"123\",\"456\"]");
            AppCommandResponse jsonResp = FlipBatch(fs, @"C:\work", "--in", "items.tmp", "--out", "out.tmp", "--format", "json");
            Assert.Equal(0, jsonResp.ExitCode);
            Assert.Equal("json", jsonResp.Data!["format"]);
            Assert.Equal(2, jsonResp.Data["count"]);
            Assert.Equal(0, jsonResp.Data["changedCount"]);
            Assert.Equal(false, jsonResp.Data["changed"]);
            Assert.Equal("[\"123\",\"456\"]", fs.ReadUtf8(@"C:\work\out.tmp"));
        }

        [Fact]
        public void LinesModePreservesInteriorBlankLinesBomBracketFilenamesAndSymbolsFlag()
        {
            var fs = new FakeBatchFs(@"C:\work");
            fs.PutText(@"C:\work\names.txt", "[2026] /ghbdtn\r\n\r\n123\r\n", bom: true);

            AppCommandResponse r = ConvertBatch(fs, @"C:\work", new[] { Us(), Ru() },
                "--in", @"C:\work\names.txt", "--out", @"C:\work\out.txt", "--from", "en", "--to", "ru", "--symbols", "false");

            Assert.Equal(0, r.ExitCode);
            Assert.Equal(3, r.Data!["count"]);
            Assert.Equal(1, r.Data["changedCount"]);
            string[] outLines = fs.ReadUtf8(@"C:\work\out.txt").Split(new[] { '\n' }, StringSplitOptions.None);
            // Trailing newline yields 4 parts with final empty slot; the 3 results keep exact indices.
            Assert.Equal(4, outLines.Length);
            Assert.Equal("х2026ъ /привет", outLines[0]);
            Assert.Equal("", outLines[1]);
            Assert.Equal("123", outLines[2]);
            Assert.Equal("", outLines[3]);
        }

        [Fact]
        public void BatchConverterResolvesLayoutsOncePerBatchCall()
        {
            var fs = new FakeBatchFs(@"C:\work");
            fs.PutText(@"C:\work\in.txt", "ghbdtn\nvbh\njryj\n");
            int factoryCalls = 0;

            AppCommandResponse r = AppCommandsLayoutText.TextConvert(
                Inv("text", "convert", "--in", @"C:\work\in.txt", "--out", @"C:\work\out.txt", "--from", "en", "--to", "ru"),
                new[] { Us(), Ru() }, @"C:\work",
                (from, to, symbols) =>
                {
                    factoryCalls++;
                    return KeyboardLayoutConverter.CreateConverter(from, to, symbols, _ => IntPtr.Zero);
                },
                fs, T);

            Assert.Equal(0, r.ExitCode);
            Assert.Equal(1, factoryCalls);
            Assert.Equal("привет\nмир\nокно\n", fs.ReadUtf8(@"C:\work\out.txt"));
        }

        [Fact]
        public void BatchOverwriteReplacesExistingFileIncludingInPlace()
        {
            var fs = new FakeBatchFs(@"C:\work");
            fs.PutText(@"C:\work\same.txt", "ghbdtn\n");

            AppCommandResponse exists = ConvertBatch(fs, @"C:\work", new[] { Us(), Ru() },
                "--in", "same.txt", "--out", "same.txt", "--from", "en", "--to", "ru");
            Assert.Equal(11, exists.ExitCode);
            Assert.Equal(AppCommandReasons.Exists, exists.Reason);
            Assert.Equal("ghbdtn\n", fs.ReadUtf8(@"C:\work\same.txt"));

            AppCommandResponse replaced = ConvertBatch(fs, @"C:\work", new[] { Us(), Ru() },
                "--in", "same.txt", "--out", "same.txt", "--overwrite", "--from", "en", "--to", "ru");
            Assert.Equal(0, replaced.ExitCode);
            Assert.Equal("привет\n", fs.ReadUtf8(@"C:\work\same.txt"));
        }

        [Fact]
        public void BatchErrorCasesFollowTheExitCodeContractAndNeverLeakPathsOrText()
        {
            var fs = new FakeBatchFs(@"C:\work");
            const string secretPath = @"C:\work\SECRET-PATH-99.txt";
            const string secretText = "SECRET-LINE-99";
            fs.PutText(secretPath, secretText + "\n");

            // Mixing --text with batch-only options is 10.
            Assert.Equal(10, ConvertBatch(fs, @"C:\work", new[] { Us(), Ru() }, "--text", "a", "--out", "o.txt", "--from", "en", "--to", "ru").ExitCode);
            Assert.Equal(10, ConvertBatch(fs, @"C:\work", new[] { Us(), Ru() }, "--text", "a", "--format", "lines", "--from", "en", "--to", "ru").ExitCode);
            Assert.Equal(10, ConvertBatch(fs, @"C:\work", new[] { Us(), Ru() }, "--text", "a", "--overwrite", "--from", "en", "--to", "ru").ExitCode);
            Assert.Equal(10, FlipBatch(fs, @"C:\work", "--text", "a", "--out", "o.txt").ExitCode);

            // --in without --out is 10.
            Assert.Equal(10, ConvertBatch(fs, @"C:\work", new[] { Us(), Ru() }, "--in", secretPath, "--from", "en", "--to", "ru").ExitCode);
            Assert.Equal(10, FlipBatch(fs, @"C:\work", "--in", secretPath).ExitCode);

            // Bad --in or --out path (or folder --out) is 10.
            Assert.Equal(10, FlipBatch(fs, @"C:\work", "--in", @"C:\work\bad*name.txt", "--out", @"C:\work\o.txt").ExitCode);
            Assert.Equal(10, FlipBatch(fs, @"C:\work", "--in", secretPath, "--out", @"C:\work\").ExitCode);
            Assert.Equal(10, FlipBatch(fs, @"C:\work", "--in", secretPath, "--out", @"C:\work\CON.txt").ExitCode);

            // Missing --in or directory --in or missing --out folder is 11 target-missing.
            AppCommandResponse missingIn = FlipBatch(fs, @"C:\work", "--in", @"C:\work\SECRET-MISSING.txt", "--out", @"C:\work\o.txt");
            Assert.Equal(11, missingIn.ExitCode);
            Assert.Equal(AppCommandReasons.TargetMissing, missingIn.Reason);
            Assert.DoesNotContain("SECRET-MISSING", missingIn.Message);

            fs.Dirs.Add(@"C:\work\adir");
            Assert.Equal(11, FlipBatch(fs, @"C:\work", "--in", @"C:\work\adir", "--out", @"C:\work\o.txt").ExitCode);

            AppCommandResponse missingOutDir = FlipBatch(fs, @"C:\work", "--in", secretPath, "--out", @"C:\missing-dir\o.txt");
            Assert.Equal(11, missingOutDir.ExitCode);
            Assert.Equal(AppCommandReasons.TargetMissing, missingOutDir.Reason);
            Assert.DoesNotContain("missing-dir", missingOutDir.Message);

            // Empty lines file or empty JSON array is 10.
            fs.PutText(@"C:\work\empty.txt", "");
            Assert.Equal(10, FlipBatch(fs, @"C:\work", "--in", "empty.txt", "--out", "o.txt").ExitCode);
            fs.PutText(@"C:\work\empty.json", "[]");
            Assert.Equal(10, FlipBatch(fs, @"C:\work", "--in", "empty.json", "--out", "o.json").ExitCode);

            // Invalid UTF-8 or invalid JSON / non-string JSON element is 10.
            fs.Files[@"C:\work\bad-utf8.txt"] = new byte[] { 0xFF, 0xFE, 0xFD };
            Assert.Equal(10, FlipBatch(fs, @"C:\work", "--in", "bad-utf8.txt", "--out", "o.txt").ExitCode);
            fs.PutText(@"C:\work\bad.json", "{\"not\":\"array\"}");
            Assert.Equal(10, FlipBatch(fs, @"C:\work", "--in", "bad.json", "--out", "o.json").ExitCode);
            fs.PutText(@"C:\work\mixed.json", "[\"ok\", 42]");
            Assert.Equal(10, FlipBatch(fs, @"C:\work", "--in", "mixed.json", "--out", "o.json").ExitCode);
            fs.PutText(@"C:\work\null.json", "[\"ok\", null]");
            Assert.Equal(10, FlipBatch(fs, @"C:\work", "--in", "null.json", "--out", "o.json").ExitCode);

            // Oversize file / overlong item is 10 too-large.
            fs.ForcedLength = AppCommandsLayoutText.MaxBatchInputBytes + 1;
            AppCommandResponse tooBig = FlipBatch(fs, @"C:\work", "--in", secretPath, "--out", "o.txt");
            Assert.Equal(10, tooBig.ExitCode);
            Assert.Equal(AppCommandReasons.TooLarge, tooBig.Reason);
            fs.ForcedLength = null;

            fs.PutText(@"C:\work\longline.txt", new string('a', AppCommandsLayoutText.MaxTextChars + 1) + "\n");
            AppCommandResponse longLine = FlipBatch(fs, @"C:\work", "--in", "longline.txt", "--out", "o.txt");
            Assert.Equal(10, longLine.ExitCode);
            Assert.Equal(AppCommandReasons.TooLarge, longLine.Reason);

            // Read IO error is 14 io-error.
            fs.OnRead = new IOException("locked");
            AppCommandResponse readFail = FlipBatch(fs, @"C:\work", "--in", secretPath, "--out", "o.txt");
            Assert.Equal(14, readFail.ExitCode);
            Assert.Equal(AppCommandReasons.IoError, readFail.Reason);
            Assert.DoesNotContain("SECRET-PATH-99", readFail.Message);
            fs.OnRead = null;

            // Disk full on write is 13 no-space; generic write IO error is 14 io-error.
            fs.OnWrite = new IOException("full", unchecked((int)0x80070070));
            AppCommandResponse diskFull = FlipBatch(fs, @"C:\work", "--in", secretPath, "--out", "o.txt");
            Assert.Equal(13, diskFull.ExitCode);
            Assert.Equal(AppCommandReasons.NoSpace, diskFull.Reason);

            fs.OnWrite = new IOException("denied");
            AppCommandResponse writeFail = FlipBatch(fs, @"C:\work", "--in", secretPath, "--out", "o.txt");
            Assert.Equal(14, writeFail.ExitCode);
            Assert.Equal(AppCommandReasons.IoError, writeFail.Reason);
            Assert.DoesNotContain("SECRET-PATH-99", writeFail.Message);
            Assert.DoesNotContain(secretText, writeFail.Message);
        }
    }
}
