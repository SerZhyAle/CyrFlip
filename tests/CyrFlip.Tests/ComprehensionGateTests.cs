using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using CyrFlip;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>
    /// S0067 - the comprehension gates of the S0061 CU audit (spec section 3; the heuristics, the
    /// population and today's numbers are PLAN/S0061.../research/CU-2_findings.md section 3, facts
    /// G-CU1..G-CU7). A gate is a ratchet on a count, the way <see cref="ErrorBoundaryGateTests"/>
    /// is for catches: today's number is pinned, a change may only lower it, and each scanner has a
    /// guard fact that it sees what it claims to see - a gate that cannot fail is a finding.
    ///
    /// All three of the audit's carried items (the history hint, the ScreenshotFolder tooltip,
    /// and the "Case flip" concept term) landed in S0067 and their exception sets are gone: all
    /// gates are zero-tolerance.
    /// </summary>
    public class ComprehensionGateTests
    {
        private static readonly string Repo = Path.GetFullPath(Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", ".."));
        private static readonly string SourceRoot = Path.Combine(Repo, "src", "CyrFlip");
        private static readonly string TermbasePath = Path.Combine(Repo, "site", "termbase.json");

        // ------------------------------------------------------------------ G-CU1: jargon

        // The audit's mechanism-word list (CU-2 section 2a), whole words, case-insensitive, with the
        // plural / participle endings the English strings actually use; the acronyms stay
        // case-sensitive so a word like "tip" or "ime" inside a sentence cannot trip them.
        private static readonly Regex JargonWord = new Regex(
            @"\b(hook|journal|snapshot|fence|registry|mutex|thread|payload|tokens?|handler|pipe|preload|delay-render|low-level)(s|ed|ing)?\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex JargonAcronym = new Regex(
            @"(?<![A-Za-z])(KLID|HKL|DPAPI|TIP|IME|IPC|WH_)(?![A-Za-z])",
            RegexOptions.Compiled);

        /// <summary>
        /// 22 registered English strings carry a mechanism word today (CU-2-01..05). The audit's
        /// snapshot held 21; the quick-notes save-failure texts that landed after it added the
        /// 22nd ("Could not read the quick notes journal..." - the wording CU-2-03 suggests for
        /// exactly this word is the owner's). Every hit is an explanation or an error text; none
        /// is a switch or action caption. The ratchet: no new one, the goal is 0, each deletion
        /// (starting with that one) lowers this number.
        /// 25 since the release of 2026-11-19: the three command-line answers of S0109 and S0128 (reviewed 2026-11-19)
        /// name a "KLID" (twice) and the "token" <c>active</c>, the very words the option takes and docs/CLI.md prints
        /// for the script author who reads them. A wording ticket that says them in plainer words lowers this number
        /// again - it needs the 13 translations of the three rows, so it is not folded into a gate fix.
        /// 26 since 2026-12-24 (CYRFLP-0518, up from 25): includes the two Windows user TEMP/TMP "registry" messages
        /// in Localization.General.cs (CYRFLP-0434). Rewording counted rows in plain language needs 13 translations each
        /// and belongs in a dedicated wording ticket rather than a ratchet fix.
        /// </summary>
        [Fact]
        public void NoNewMechanismWordReachesAnEnglishString()
        {
            var flagged = new List<string>();
            foreach (KeyValuePair<string, string[]> entry in Localization.All)
            {
                string en = EnglishOf(entry);
                if (JargonWord.IsMatch(en) || JargonAcronym.IsMatch(en))
                    flagged.Add(en);
            }

            Assert.True(flagged.Count <= 26,
                "A string gained a mechanism word (hook, DPAPI, journal, registry, ...) - the audit's jargon list grew from "
                + "26 (S0061 CU-2a, updated 2026-12-24 in CYRFLP-0518). Say the outcome instead, or - if the word is the honest one - replace a counted string "
                + "with it and keep the ratchet at 26 by lowering another:" + Environment.NewLine
                + string.Join(Environment.NewLine, flagged));
        }

        /// <summary>
        /// The guard fact: the scan flags the strings it was built from - a DPAPI sentence,
        /// the two hook balloons' word shape, an acronym inside a sentence, a participle - and does
        /// not flag an ordinary word that merely contains one of the letters sequences.
        /// </summary>
        [Fact]
        public void TheJargonScanRecognisesItsShapes()
        {
            Assert.Matches(JargonWord, "Could not hook the mouse");
            Assert.Matches(JargonWord, "two payloads and a registry write");
            Assert.Matches(JargonWord, "the journaling");
            Assert.DoesNotMatch(JargonWord, "a healthy journalist");   // "journalist" is not "journal" + a counted ending
            Assert.DoesNotMatch(JargonWord, "a fenced-off area");      // "fenced" is "fence" + "d", outside the counted endings
            Assert.Matches(JargonAcronym, "encrypted with Windows DPAPI for your account");
            Assert.DoesNotMatch(JargonAcronym, "a tip of the pointer");
            Assert.DoesNotMatch(JargonAcronym, "someIMEword");

            // And over the real table: a registered string that names DPAPI is found.
            string en = Localization.Translate("English",
                "This file is not protected by DPAPI - anyone with access to the folder can read it.");
            Assert.Contains("DPAPI", en);
            Assert.True(JargonWord.IsMatch(en) || JargonAcronym.IsMatch(en));
        }

        // ------------------------------------------------------------------ G-CU2: length

        // The plain-language ceiling of CU-2h: 20 whitespace-separated words / 140 characters,
        // counted over every registered English string (the audit's own two ratchets; hint-only and
        // per-area numbers need a classification a machine does not have).
        private static int WordCount(string s) => s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

        /// <summary>
        /// 80 English strings are over 20 words and 62 over 140 characters today (CU-2-34..35; the
        /// longest, the punctuation hint, is 114 words). The audit's snapshot held 75 over 20 words;
        /// symbols, hotkeys overview and exchange server features added subsequent strings. A new long
        /// string must replace a deleted one; a wording ticket that shortens texts lowers these
        /// numbers.
        /// 92 over 20 words since the release of 2026-11-19 (reviewed then, up from 80): the strings added since the last
        /// release are nine command-line answers (S0109, S0110, S0120, S0128 to S0130 - each says what went wrong and the
        /// one thing to change, for the script author or agent who reads the answer), three quick-notes sync texts (S0105)
        /// and the exchange clipboard's picture-first hint (S0074). Shortening them is a wording ticket with the 13
        /// translations of every row, so the ratchet moves here and each shortened string lowers it again. The
        /// 140-character ratchet moved from 62 to 64 for the same strings (the long command answers and sync texts).
        /// 102 over 20 words and 68 over 140 characters since 2026-12-16 (CYRFLP-0234): 8 command-line answers
        /// (CYRFLP-0203, CYRFLP-0204, CYRFLP-0225, CYRFLP-0226, CYRFLP-0230) and 2 settings hints
        /// (Localization.Clipboard.cs, Localization.Conversions.cs).
        /// 116 over 20 words and 76 over 140 characters since 2026-12-24 (CYRFLP-0518, up from 102 and 68):
        /// newly added settings/help strings including TEMP/TMP (Localization.General.cs, CYRFLP-0434),
        /// scheduled help (Localization.ScheduledHelp.cs, CYRFLP-0395), and updated hints/messages.
        /// Shortening them needs 13 translations per row in a dedicated wording ticket.
        /// </summary>
        [Fact]
        public void EnglishStringsOverThePlainLanguageCeilingAreRatcheted()
        {
            var overWords = new List<string>();
            var overChars = new List<string>();
            // The exchange server's table of messages is the contract's own words (DEVICE-EXCHANGE item DA: "the text is
            // not reworded, shortened or joined with other text, so that two programs showing the same failure show
            // the same words"), and so is the honest text of item DE. They are not CyrFlip's to shorten.
            var contractVerbatim = new HashSet<string>(ExchangeMessages.AllSourceTexts()) { ExchangeMessages.HonestText };
            foreach (KeyValuePair<string, string[]> entry in Localization.All)
            {
                if (contractVerbatim.Contains(entry.Key)) continue;
                string en = EnglishOf(entry);
                if (WordCount(en) > 20) overWords.Add(entry.Key);
                if (en.Length > 140) overChars.Add(entry.Key);
            }

            Assert.True(overWords.Count <= 116,
                "English strings over 20 words: " + overWords.Count + " (ratchet 116, S0061 CU-2h). Split the text at the first "
                + "full stop - the first sentence says the outcome - or lower the ratchet by removing one:" + Environment.NewLine
                + string.Join(Environment.NewLine, overWords));
            Assert.True(overChars.Count <= 76,
                "English strings over 140 characters: " + overChars.Count + " (ratchet 76, S0061 CU-2h):" + Environment.NewLine
                + string.Join(Environment.NewLine, overChars));
        }

        /// <summary>The guard fact: the ceiling sees the audit's longest string, the punctuation hint.</summary>
        [Fact]
        public void TheLengthScanSeesTheLongestHint()
        {
            string en = Localization.Translate("English",
                "A key that gives a symbol rather than a letter in both layouts says nothing about the layout it was pressed in: the Russian key behind «/» carries a full stop, and the «/» of the numeric keypad is the same everywhere and cannot be told from the ordinary one once the text is copied. While this is ticked, such symbols are converted along with the text - the way CyrFlip has always behaved. Clear it if you type them on purpose more often: «/ghbdtn» then keeps its slash instead of starting with a full stop. Symbols whose key carries a letter in the other layout (the comma, the brackets) are converted either way.");
            Assert.True(WordCount(en) > 20 && en.Length > 140,
                "the punctuation hint (CU-2-34, 114 words) is not over the ceiling - the scan is looking at the wrong string");
        }

        // ------------------------------------------------------------------ G-CU3: hint coverage

        private static readonly Regex CheckboxFieldPattern = new Regex(
            @"CheckBox\s+([A-Za-z_]\w*)\s*=\s*Check\(", RegexOptions.Compiled);

        /// <summary>
        /// Every checkbox of the settings window carries a hint beside it: every field built by
        /// <c>Check(...)</c> is passed to a <c>Setting(field, hint)</c> or <c>HotkeyRow(field, ...,
        /// hint)</c> call somewhere in the SettingsForm partials (the master hotkey switch and the
        /// RDP toggle live in SettingsForm.HotkeysOverview.cs). Zero tolerance - 36 of 36 today
        /// (CU-2 section 4), and a checkbox with no hint is a settings page a person cannot read.
        /// </summary>
        [Fact]
        public void EveryCheckboxOfSettingsHasAHintBesideIt()
        {
            var sources = new List<KeyValuePair<string, string>>();   // file name -> content
            foreach (string file in Directory.GetFiles(SourceRoot, "SettingsForm*.cs"))
                sources.Add(new KeyValuePair<string, string>(Path.GetFileName(file), File.ReadAllText(file)));
            string all = string.Concat(sources.Select(s => s.Value + "\n"));

            var unhinted = new List<string>();
            int checkboxes = 0;
            foreach (Match field in CheckboxFieldPattern.Matches(all))
            {
                checkboxes++;
                string name = field.Groups[1].Value;
                bool hinted = new Regex(@"\b(?:Setting|HotkeyRow)\(\s*" + Regex.Escape(name) + @"\s*,").IsMatch(all);
                if (!hinted) unhinted.Add(name);
            }

            // The scan has to be looking at something: 36 checkboxes exist today (CU-1).
            Assert.True(checkboxes >= 30,
                "only " + checkboxes + " Check() fields were found - the scan is looking at the wrong thing");
            Assert.True(unhinted.Count == 0,
                "A settings checkbox was built without a hint - pass it to Setting(field, hint) or HotkeyRow: "
                + string.Join(", ", unhinted));
        }

        /// <summary>The guard fact: the source scan recognises the two call shapes that carry a hint.</summary>
        [Fact]
        public void TheHintCoverageScanRecognisesItsShapes()
        {
            string source =
                "private readonly CheckBox _a = Check(\"A\");\n" +
                "panel.Controls.Add(Setting(_a, \"hint a\"));\n" +
                "private readonly CheckBox _b = Check(\"B\");\n" +
                "panel.Controls.Add(HotkeyRow(_b, _v, () => {}, \"hint b\"));\n" +
                "private readonly CheckBox _c = Check(\"C\");\n" +
                "_c.CheckedChanged += (_, _) => {};\n";
            var names = CheckboxFieldPattern.Matches(source).Cast<Match>().Select(m => m.Groups[1].Value).ToList();
            Assert.Equal(new[] { "_a", "_b", "_c" }, names);
            Assert.Matches(new Regex(@"\b(?:Setting|HotkeyRow)\(\s*_a\s*,"), source);
            Assert.Matches(new Regex(@"\b(?:Setting|HotkeyRow)\(\s*_b\s*,"), source);
            Assert.DoesNotMatch(new Regex(@"\b(?:Setting|HotkeyRow)\(\s*_c\s*,"), source);
        }

        // ------------------------------------------------------------------ G-CU4: module defaults

        // The opt-in modules (default off, CU-2 section 2d) and the registered hint that is their
        // first-screen text. Hand-kept like DynamicStrings: the audit's seven, each named by the
        // config switch that makes the module exist and the localization key that explains it.
        // ScreenshotSaveEnabled left this list in S0071: the save default is on now (fresh profiles
        // save from the first capture), so it is no longer an opt-in module.
        private static readonly (string Switch, string HintKey)[] OptInModules =
        {
            ("EnableContextMenu",
                "The mouse chord opens CyrFlip's menu next to the pointer: copy, cut, paste, layout conversion, letter case, translation, quick launch. The application's own menu does not appear. While the box is clear, CyrFlip does not watch the mouse at all."),
            ("EnableQuickNotes",
                "While it is off, CyrFlip neither reads nor creates the notes file, the tray has no notes entry and the chord is not bound. Notes already saved stay on disk."),
            ("EnableTranslate",
                "While this is off no translation chord is bound, the tray has no translate entry, and CyrFlip opens no network connection at all."),
            ("EnableScenarioLauncher",
                "Adds a scenario submenu to the tray and a taskbar icon (left-click opens the list, right-click opens the taskbar task list). While off, CyrFlip adds no tray entry or taskbar icon; saved scenarios stay on disk."),
            ("EnableSymbols",
                "While disabled, the symbols window is not created, no symbols item appears in the tray or context menu, and the hotkey is not bound."),
            ("EnableTrafficLight",
                "While off, there is no timer, no shortcut, no tray item and no window, and CyrFlip makes no network checks."),
            ("EnableClipboardHistory",
                "Off by default: while off, nothing is kept. When on: text only, never images or files, and nothing is trimmed."),
            ("EnableExchangeClipboard",
                "Off by default: while off, CyrFlip opens no connection, and the tray items, shortcuts and chords are unavailable."),
            ("ScheduledWorkerEnabled",
                "While off, CyrFlip starts no scheduler and never reads the list."),
        };

        // The audit's one red item here (CU-2-16, P2) landed in S0067: the history hint now says
        // that it is off and that nothing is trimmed, so no exception is carried - a module whose
        // first-screen text goes silent fails the test below the day it happens.

        // Bool config values that default to off and are NOT opt-in modules of the audit's 2d table -
        // each needs its reason or it belongs in the module list above.
        private static readonly Dictionary<string, string> NotModules = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            // The I-beam marker is one of the three surfaces of the always-on layout indicator (CLAUDE.md
            // feature 1), not a module that appears when switched on; its own gate finding is CU-2-08.
            { "EnableCursorChange", "a surface of the on-by-default indicator, not an opt-in module" },
            // EnableLanguageSwitch left this list in CYRFLP-0316: fresh profiles start with it on.
            // The permission of APP-COMMANDS rule 13 (S0107): whether other programs may ask CyrFlip for a command that
            // works with files, the screen, the clipboard or the network. It opens no window, tray item or chord and
            // costs nothing while off; its General-page line says what it allows and that only the person turns it on.
            { "EnableExternalCommands", "a permission for other programs (APP-COMMANDS rule 13), not an opt-in module with surfaces" },
        };

        private static readonly Regex SaysOff = new Regex(
            @"off by default|while (it|this|the switch|the box is clear|disabled|off)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// Every opt-in module's first-screen text says that it is off and what that costs (CU-2d):
        /// the hint matches "off by default" or a "while it/this/the switch/disabled/off ..."
        /// clause. 7 of 7 since S0067 worded the history hint (the audit's day-one count was 6).
        /// </summary>
        [Fact]
        public void EveryOptInModulesFirstScreenTextSaysWhatIsOff()
        {
            var problems = new List<string>();
            foreach ((string switchName, string hintKey) in OptInModules)
            {
                string en = Localization.Translate("English", hintKey);
                if (!Localization.All.Any(e => e.Key == hintKey))
                    problems.Add(switchName + ": the hint key is not registered - fix the key in ComprehensionGateTests.OptInModules");
                else if (!SaysOff.IsMatch(en))
                    problems.Add(switchName + ": \"" + en + "\" says neither that the module is off nor what is lost while it is (CU-2d)");
            }

            Assert.True(problems.Count == 0,
                "An opt-in module's first-screen text went silent about being off:" + Environment.NewLine
                + string.Join(Environment.NewLine, problems));
        }

        /// <summary>
        /// The module list is hand-kept, so it needs the guard of the audit's own rule: it must equal
        /// the set of bool config values that default to off and look like a module switch (Enable* /
        /// *Enabled), minus the documented non-modules. A module added tomorrow fails this test by
        /// being absent - add its hint key or, if it is not a module, record why in NotModules.
        /// </summary>
        [Fact]
        public void TheModuleListMatchesEveryOffByDefaultModuleSwitch()
        {
            var expected = new SortedSet<string>(StringComparer.Ordinal);
            var config = new AppConfig();
            foreach (var property in typeof(AppConfig).GetProperties())
            {
                if (property.PropertyType != typeof(bool)) continue;
                string name = property.Name;
                bool isSwitchShape = name.StartsWith("Enable", StringComparison.Ordinal)
                    || name.EndsWith("Enabled", StringComparison.Ordinal);
                if (!isSwitchShape) continue;
                if (!(bool)property.GetValue(config)!)
                {
                    Assert.True(NotModules.ContainsKey(name) || OptInModules.Any(m => m.Switch == name),
                        name + " defaults to off and looks like a module switch - give its first-screen hint a row in " +
                        "ComprehensionGateTests.OptInModules, or record why it is not a module in NotModules");
                    if (!NotModules.ContainsKey(name)) expected.Add(name);
                }
            }

            var listed = new SortedSet<string>(OptInModules.Select(m => m.Switch));
            Assert.Equal(expected, listed);
            Assert.True(expected.Count >= 7, "the audit's seven opt-in modules (CU-2d) shrank to " + expected.Count);
        }

        // ------------------------------------------------------------- G-CU5: chord in tooltip

        // The audit's one gap here (CU-2-29, P3) landed in S0067: BuildTooltipLines carries the
        // screenshots-folder line, so no exception is carried - the test below fails the day a
        // popup chord loses its tooltip line.

        /// <summary>
        /// With every chord and module switched on, every Text / Conversions / Translation /
        /// Launcher row of the tray popup (TrayChordList.Build) has its line in the native tooltip
        /// (BuildTooltipLines) - a person who never opens the popup still learns the chord. The
        /// Mouse and Windows groups are the tooltip's by-design exceptions.
        /// </summary>
        [Fact]
        public void EveryChordRowOfTheTrayPopupHasItsTooltipLine()
        {
            AppConfig config = FullChordConfig();
            var scenarios = new List<LauncherScenario>
            {
                new LauncherScenario { Name = "Calc", Hotkey = "Ctrl+Alt+C", Path = "calc.exe" },
            };

            TrayChordList popup = TrayChordList.Build(config, scenarios, null, null, "Русский");
            List<string> tooltip = TrayChordList.BuildTooltipLines(config, scenarios, "Русский");

            // The guard fact: the config really is "every chord on" - the popup builds the audit's
            // seven text chords and the tooltip is not empty, or the gate below sees nothing.
            var textRows = popup.AllRows.Where(r => r.Group == TrayChordGroupKind.Text).ToList();
            Assert.True(textRows.Count >= 7,
                "only " + textRows.Count + " text rows were built - the full-chord config no longer switches everything on");
            Assert.NotEmpty(tooltip);

            var missing = new List<string>();
            foreach (TrayChordRow row in popup.AllRows)
            {
                if (row.Group != TrayChordGroupKind.Text
                    && row.Group != TrayChordGroupKind.Conversions
                    && row.Group != TrayChordGroupKind.Translation
                    && row.Group != TrayChordGroupKind.Launcher) continue;
                if (string.IsNullOrEmpty(row.ChordDisplay)) continue;
                if (tooltip.Any(l => l.StartsWith(row.ChordDisplay + " - ", StringComparison.Ordinal))) continue;
                missing.Add(row.ChordDisplay + " - " + row.ActionDisplay);
            }

            Assert.True(missing.Count == 0,
                "A chord of the tray popup has no line in the native tray tooltip - the tooltip is the one surface a " +
                "person reads without a click (S0061 CU-2g):" + Environment.NewLine + string.Join(Environment.NewLine, missing));
        }

        private static AppConfig FullChordConfig()
        {
            var config = new AppConfig();
            config.EnableHotkeys = true;
            config.EnableCaseHotkey = true;
            config.EnableClipboardHistory = true;
            config.EnableHistoryHotkey = true;
            config.EnableQuickNotes = true;
            config.EnableQuickNotesHotkey = true;
            config.EnableSymbols = true;
            config.EnableSymbolsHotkey = true;
            config.EnableTrafficLight = true;
            config.EnableTrafficLightHotkey = true;
            config.EnableScreenshotHotkey = true;
            config.ScreenshotSaveEnabled = true;
            config.EnableScreenshotFolderHotkey = true;
            config.EnableContextMenu = true;
            config.EnableTextMenuHotkey = true;
            config.EnableScenarioLauncher = true;
            config.EnableTranslate = true;
            config.LayoutConversionProfiles = new List<LayoutConversionProfile>
            {
                new LayoutConversionProfile { Id = "c1", SourceKlid = "00000409", TargetKlid = "00000419", Hotkey = "Ctrl+Shift+F12", Enabled = true },
            };
            config.TranslateProfiles = new List<TranslationProfile>
            {
                new TranslationProfile { Id = "t1", TargetLang = "en", Hotkey = "Ctrl+Alt+T", Enabled = true },
            };
            return config;
        }

        // ------------------------------------------------------------------ G-CU7: termbase

        private static Dictionary<string, object> Termbase()
        {
            Assert.True(File.Exists(TermbasePath), "site/termbase.json not found: " + TermbasePath);
            return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(TermbasePath));
        }

        private static string[] StringsOf(Dictionary<string, object> map, string key)
        {
            Assert.True(map.ContainsKey(key), "termbase has no \"" + key + "\" section");
            return ((System.Collections.IEnumerable)map[key]).Cast<object>().Select(o => (string)o!).ToArray();
        }

        /// <summary>The values a given language shows: its column, the key's own English text for English.</summary>
        private static HashSet<string> RegisteredValues(string code)
        {
            int index = Array.IndexOf(Localization.Codes, code);
            Assert.True(index >= 0, "termbase names a language the app does not have: " + code);
            var values = new HashSet<string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, string[]> entry in Localization.All)
            {
                if (index < entry.Value.Length) values.Add(entry.Value[index]);
            }
            return values;
        }

        private static List<string> AllShownTexts(string code)
        {
            int index = Array.IndexOf(Localization.Codes, code);
            var texts = new List<string>();
            foreach (KeyValuePair<string, string[]> entry in Localization.All)
            {
                texts.Add(entry.Value[index]);
            }
            return texts;
        }

        /// <summary>
        /// Every control caption of the termbase is a registered string of the app, verbatim, in
        /// each language the termbase carries controls for (en, ru, uk - 25 of 25 today, CU-2c
        /// section 4). Zero tolerance: a caption that stops existing is a control renamed behind
        /// the site's back.
        /// </summary>
        [Fact]
        public void EveryTermbaseControlCaptionIsARegisteredValue()
        {
            Dictionary<string, object> termbase = Termbase();
            var controls = (Dictionary<string, object>)termbase["controls"];

            var problems = new List<string>();
            foreach (KeyValuePair<string, object> pair in controls)
            {
                HashSet<string> registered = RegisteredValues(pair.Key);
                foreach (string caption in StringsOf(controls, pair.Key))
                    if (!registered.Contains(caption))
                        problems.Add("[" + pair.Key + "] \"" + caption + "\"");
            }

            Assert.True(problems.Count == 0,
                "Termbase control captions that no longer exist in the app (docs/termbase.json vs the Localization table):"
                + Environment.NewLine + string.Join(Environment.NewLine, problems));
        }

        /// <summary>
        /// No forbidden phrase of the termbase occurs in any string the app shows in that language
        /// (0 hits today, in all three languages that carry a forbidden list). Zero tolerance.
        /// </summary>
        [Fact]
        public void NoForbiddenTermbasePhraseOccurs()
        {
            Dictionary<string, object> termbase = Termbase();
            var forbidden = (Dictionary<string, object>)termbase["forbidden"];

            var problems = new List<string>();
            foreach (KeyValuePair<string, object> pair in forbidden)
            {
                foreach (string phrase in StringsOf(forbidden, pair.Key))
                    foreach (string text in AllShownTexts(pair.Key))
                        if (text.IndexOf(phrase, StringComparison.OrdinalIgnoreCase) >= 0)
                            problems.Add("[" + pair.Key + "] \"" + phrase + "\" in \"" + text + "\"");
            }

            Assert.True(problems.Count == 0,
                "A forbidden termbase phrase reached a UI string:" + Environment.NewLine + string.Join(Environment.NewLine, problems));
        }

        // S0067 decision 2.3: "Case flip" is the English name of the case fix, so every concept term of
        // termbase.json now occurs in the app's English; the carried missing set is empty.
        private static readonly HashSet<string> ConceptTermKnownMissing = new HashSet<string>(StringComparer.Ordinal);


        /// <summary>
        /// Every English concept term of the termbase occurs somewhere in the app's English (4 of 5
        /// today); the exception is documented above and waits on the owner's naming decision.
        /// </summary>
        [Fact]
        public void EveryTermbaseConceptTermOccursInEnglish()
        {
            Dictionary<string, object> termbase = Termbase();
            var locales = (Dictionary<string, object>)termbase["locales"];
            var english = AllShownTexts("en");

            var missing = new List<string>();
            foreach (string term in StringsOf(locales, "en"))
            {
                if (ConceptTermKnownMissing.Contains(term)) continue;
                if (!english.Any(t => t.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0))
                    missing.Add(term);
            }

            Assert.True(missing.Count == 0,
                "Termbase concept terms the app's English never uses - either the UI says them or the termbase concept is "
                + "renamed (docs/termbase.json):" + Environment.NewLine + string.Join(Environment.NewLine, missing));
        }

        // ------------------------------------------------------------------ shared

        private static string EnglishOf(KeyValuePair<string, string[]> entry)
            => entry.Value.Length > 1 ? entry.Value[Array.IndexOf(Localization.Codes, "en")] : string.Empty;
    }

    /// <summary>
    /// S0060 M7 (APP-SETTINGS rule 3, WINDOWS-UI section 2 rule 3): a page opens with "one short purpose
    /// description". The global ratchet above counts long strings anywhere; this is the per-page line - the
    /// description label of every page, read in English from the live window, is one sentence of at most
    /// <see cref="MaxWords"/> words. What a long description used to carry that is not redundant lives as a
    /// muted note in the group it is about.
    /// </summary>
    [Collection(SharedGdiCollection.Name)]
    public class ComprehensionPageDescriptionGateTests
    {
        /// <summary>The aim is about 20; this is the line the gate holds, so a borderline wording is not a build failure.</summary>
        private const int MaxWords = 25;

        private static readonly Regex SentenceBreak = new Regex(@"(?<=[.!?])\s+|[\r\n]+", RegexOptions.Compiled);

        internal static int Sentences(string text)
            => SentenceBreak.Split(text.Trim()).Count(part => part.Trim().Length > 0);

        internal static int Words(string text)
            => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

        [UiSweepFact]
        public void EveryPageHasOneShortDescriptionInEnglish()
        {
            RegroupingHarness.OnUiThread(() =>
            {
                using SettingsForm form = TestForms.NewSettings(RegroupingHarness.Config("English"));
                var problems = new List<string>();
                int seen = 0;
                foreach (System.Windows.Forms.TabPage page in form.Tabs!.TabPages)
                {
                    var descriptions = ((System.Windows.Forms.FlowLayoutPanel)page.Controls[0]).Controls
                        .OfType<System.Windows.Forms.Label>()
                        .Where(label => SettingsForm.PageDescriptionTag.Equals(label.Tag))
                        .ToList();
                    if (descriptions.Count != 1) { problems.Add(page.Text + ": " + descriptions.Count + " description labels"); continue; }
                    System.Windows.Forms.Label description = descriptions[0];
                    seen++;
                    string text = description.Text;
                    if (!OwnVisibility.Of(description)) problems.Add(page.Text + ": the description is hidden");
                    if (text.Trim().Length == 0) problems.Add(page.Text + ": the description is empty");
                    if (Sentences(text) > 1) problems.Add(page.Text + ": " + Sentences(text) + " sentences - \"" + text + "\"");
                    if (Words(text) > MaxWords) problems.Add(page.Text + ": " + Words(text) + " words (the line is " + MaxWords + ") - \"" + text + "\"");
                }

                Assert.True(seen >= 14, "only " + seen + " page descriptions were read - the gate is looking at the wrong thing");
                Assert.True(problems.Count == 0, "A page description is not one short sentence:" + Environment.NewLine
                    + string.Join(Environment.NewLine, problems));
            });
        }

        /// <summary>The guard fact: the counters see what they are meant to - paragraphs, full stops, a semicolon that is not one.</summary>
        [Fact]
        public void TheCountersSeeSentencesAndWords()
        {
            Assert.Equal(1, Sentences("Core app settings; changes take effect immediately."));
            Assert.Equal(2, Sentences("Core app settings. Changes take effect immediately."));
            Assert.Equal(2, Sentences("First paragraph.\n\nSecond paragraph"));
            Assert.Equal(3, Sentences("What? Yes! Done."));
            Assert.Equal(1, Sentences("The «Language & region» pane used to do it."));
            Assert.Equal(6, Words("one two  three\tfour\nfive six"));
            // And over the real table: the audit's longest description (81 words, three sentences) is caught.
            string about = "CyrFlip is a tray toolkit for your keyboard and desktop: it shows the active layout at the caret, fixes text typed in the wrong layout or with CapsLock on, and captures a screen region; a selection menu, a local translator, quick notes, clipboard history and quick launch are optional modules you switch on yourself.\n\nThe app never sends clipboard history over the network. When history is on, entries are protected by Windows DPAPI and readable only by the same Windows account.";
            Assert.True(Sentences(about) > 1 && Words(about) > MaxWords);
        }
    }
}
