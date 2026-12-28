using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using CyrFlip;
using Sza.ClipboardGuard;
using Xunit;

namespace CyrFlip.Tests
{
    public sealed class LastWordFallbackTests
    {
        private sealed class FakeHost : ILastWordFallbackHost
        {
            public IntPtr Foreground { get; set; } = new IntPtr(0x1234);
            public IntPtr ForegroundAfterSelect { get; set; }
            public bool Terminal { get; set; }
            public bool ReadOnly { get; set; }
            public ClipboardHandler.CaptureResult NextCaptureResult { get; set; } = ClipboardHandler.CaptureResult.Captured;
            public ClipboardCaptureRead NextRead { get; set; } = new ClipboardCaptureRead { Text = "ghbdtn", Locale = 0x0409 };
            public IntPtr CaptureForeground { get; set; }
            public int SelectCalls { get; private set; }
            public List<int> Backward { get; } = new List<int>();
            public string? Reselected { get; set; }
            public int CollapseCalls { get; private set; }
            public int CaptureCalls { get; private set; }
            public int SleepCalls { get; private set; }
            public List<string> Logs { get; } = new List<string>();

            public IntPtr ForegroundWindow() => Foreground;
            public bool IsTerminalTarget(IntPtr foreground) => Terminal;
            public bool IsReadOnlyTarget(IntPtr foreground) => ReadOnly;

            public void SelectBackward(int characters) => Backward.Add(characters);

            public void SelectToLineStart()
            {
                SelectCalls++;
                if (ForegroundAfterSelect != IntPtr.Zero)
                    Foreground = ForegroundAfterSelect;
            }

            public void CollapseSelectionToCaret(IntPtr expectedForeground) => CollapseCalls++;

            public ClipboardHandler.CaptureResult CaptureWordSelection(
                int maxChars, out ClipboardCaptureRead read, out IntPtr captureForeground)
            {
                CaptureCalls++;
                read = NextRead;
                if (Backward.Count > 0 && Reselected != null) read.Text = Reselected;
                captureForeground = CaptureForeground == IntPtr.Zero ? Foreground : CaptureForeground;
                return NextCaptureResult;
            }

            public void Sleep(int ms) => SleepCalls++;
            public void Log(string message) => Logs.Add(message);
        }

        [Fact]
        public void IsEligibleWord_accepts_single_words_and_rejects_spaces_and_trailing_punctuation()
        {
            Assert.True(LastWordFallback.IsEligibleWord("ghbdtn"));
            Assert.True(LastWordFallback.IsEligibleWord("\u043F\u0420\u0418\u0412\u0415\u0422")); // Cyrillic mixed case
            Assert.True(LastWordFallback.IsEligibleWord("don't"));
            Assert.True(LastWordFallback.IsEligibleWord("well-known"));
            Assert.True(LastWordFallback.IsEligibleWord("word2"));
            Assert.True(LastWordFallback.IsEligibleWord("\u0928\u092E\u0938\u094D\u0924\u0947")); // Devanagari with combining marks

            Assert.False(LastWordFallback.IsEligibleWord(null));
            Assert.False(LastWordFallback.IsEligibleWord(""));
            Assert.False(LastWordFallback.IsEligibleWord(" "));
            Assert.False(LastWordFallback.IsEligibleWord("ghbdtn "));
            Assert.False(LastWordFallback.IsEligibleWord(" ghbdtn"));
            Assert.False(LastWordFallback.IsEligibleWord("hello world"));
            Assert.False(LastWordFallback.IsEligibleWord("ghbdtn\r\n"));
            Assert.False(LastWordFallback.IsEligibleWord("..."));
            Assert.False(LastWordFallback.IsEligibleWord("12345"));
            Assert.False(LastWordFallback.IsEligibleWord("ghbdtn,"));
            Assert.False(LastWordFallback.IsEligibleWord("ghbdtn."));
            Assert.False(LastWordFallback.IsEligibleWord("ghbdtn!"));
            Assert.False(LastWordFallback.IsEligibleWord(new string('a', LastWordFallback.MaxWordChars + 1)));
        }

        [Fact]
        public void IsTerminalTarget_identifies_terminals_and_allows_ordinary_editors()
        {
            Assert.True(LastWordFallback.IsTerminalTarget("WindowsTerminal", null));
            Assert.True(LastWordFallback.IsTerminalTarget("cmd", null));
            Assert.True(LastWordFallback.IsTerminalTarget("pwsh", null));
            Assert.True(LastWordFallback.IsTerminalTarget(null, "ConsoleWindowClass"));
            Assert.True(LastWordFallback.IsTerminalTarget(null, "CASCADIA_HOSTING_WINDOW_CLASS"));
            Assert.True(LastWordFallback.IsTerminalTarget("alacritty", null));

            Assert.False(LastWordFallback.IsTerminalTarget("notepad", "Edit"));
            Assert.False(LastWordFallback.IsTerminalTarget("chrome", "Chrome_WidgetWin_1"));
            Assert.False(LastWordFallback.IsTerminalTarget("Code", "Chrome_WidgetWin_1"));
            Assert.False(LastWordFallback.IsTerminalTarget(null, null));
        }

        [Fact]
        public void IsReadOnlyEditStyle_detects_readonly_edits_and_disabled_controls()
        {
            Assert.True(LastWordFallback.IsReadOnlyEditStyle("Edit", LastWordFallback.ES_READONLY));
            Assert.True(LastWordFallback.IsReadOnlyEditStyle("RichEditD2DPT", LastWordFallback.ES_READONLY));
            Assert.True(LastWordFallback.IsReadOnlyEditStyle("Static", LastWordFallback.WS_DISABLED));

            Assert.False(LastWordFallback.IsReadOnlyEditStyle("Edit", 0));
            Assert.False(LastWordFallback.IsReadOnlyEditStyle("Chrome_WidgetWin_1", LastWordFallback.ES_READONLY));
        }

        [Fact]
        public void TryCapture_skips_before_sending_keys_on_terminal_readonly_or_focus_change()
        {
            var terminalHost = new FakeHost { Terminal = true };
            Assert.Equal(ClipboardHandler.CaptureResult.NoSelection,
                LastWordFallback.TryCapture(terminalHost.Foreground, terminalHost, out _, out bool terminalSelected, out LastWordSkipReason terminalReason));
            Assert.False(terminalSelected);
            Assert.Equal(LastWordSkipReason.TerminalTarget, terminalReason);
            Assert.Equal(0, terminalHost.SelectCalls);
            Assert.Equal(0, terminalHost.CollapseCalls);

            var readOnlyHost = new FakeHost { ReadOnly = true };
            Assert.Equal(ClipboardHandler.CaptureResult.NoSelection,
                LastWordFallback.TryCapture(readOnlyHost.Foreground, readOnlyHost, out _, out bool readOnlySelected, out LastWordSkipReason readOnlyReason));
            Assert.False(readOnlySelected);
            Assert.Equal(LastWordSkipReason.ReadOnlyTarget, readOnlyReason);
            Assert.Equal(0, readOnlyHost.SelectCalls);

            var movedHost = new FakeHost { Foreground = new IntPtr(0x9999) };
            Assert.Equal(ClipboardHandler.CaptureResult.Cancelled,
                LastWordFallback.TryCapture(new IntPtr(0x1234), movedHost, out _, out bool movedSelected, out LastWordSkipReason movedReason));
            Assert.False(movedSelected);
            Assert.Equal(LastWordSkipReason.FocusChanged, movedReason);
            Assert.Equal(0, movedHost.SelectCalls);
        }

        [Fact]
        public void TryCapture_collapses_only_when_probe_selected_ineligible_or_overlong_text()
        {
            var trailingSpaceHost = new FakeHost
            {
                NextRead = new ClipboardCaptureRead { Text = "hello " },
            };
            Assert.Equal(ClipboardHandler.CaptureResult.NoSelection,
                LastWordFallback.TryCapture(trailingSpaceHost.Foreground, trailingSpaceHost, out ClipboardCaptureRead spaceRead, out bool spaceSelected, out LastWordSkipReason spaceReason));
            Assert.False(spaceSelected);
            Assert.Equal(LastWordSkipReason.NotEligibleWord, spaceReason);
            Assert.Equal(string.Empty, spaceRead.Text);
            Assert.Equal(1, trailingSpaceHost.SelectCalls);
            Assert.Equal(1, trailingSpaceHost.CollapseCalls);

            var tooLargeHost = new FakeHost
            {
                NextCaptureResult = ClipboardHandler.CaptureResult.TooLarge,
            };
            Assert.Equal(ClipboardHandler.CaptureResult.NoSelection,
                LastWordFallback.TryCapture(tooLargeHost.Foreground, tooLargeHost, out _, out bool largeSelected, out LastWordSkipReason largeReason));
            Assert.False(largeSelected);
            Assert.Equal(LastWordSkipReason.TooLong, largeReason);
            Assert.Equal(1, tooLargeHost.CollapseCalls);

            var emptyHost = new FakeHost
            {
                NextCaptureResult = ClipboardHandler.CaptureResult.NoSelection,
            };
            Assert.Equal(ClipboardHandler.CaptureResult.NoSelection,
                LastWordFallback.TryCapture(emptyHost.Foreground, emptyHost, out _, out bool emptySelected, out LastWordSkipReason emptyReason));
            Assert.False(emptySelected);
            Assert.Equal(LastWordSkipReason.NoWordSelected, emptyReason);
            Assert.Equal(0, emptyHost.CollapseCalls);

            var focusLostDuringSelect = new FakeHost
            {
                ForegroundAfterSelect = new IntPtr(0x5678),
            };
            Assert.Equal(ClipboardHandler.CaptureResult.Cancelled,
                LastWordFallback.TryCapture(new IntPtr(0x1234), focusLostDuringSelect, out _, out bool lostSelected, out LastWordSkipReason lostReason));
            Assert.False(lostSelected);
            Assert.Equal(LastWordSkipReason.FocusChanged, lostReason);
            Assert.Equal(0, focusLostDuringSelect.CaptureCalls);
            Assert.Equal(0, focusLostDuringSelect.CollapseCalls);
        }

        [Fact]
        public void TryCapture_captures_valid_word_without_collapsing()
        {
            var host = new FakeHost
            {
                NextRead = new ClipboardCaptureRead { Text = "ghbdtn", Locale = 0x0409 },
            };

            ClipboardHandler.CaptureResult result = LastWordFallback.TryCapture(
                host.Foreground, host, out ClipboardCaptureRead read, out bool selected, out LastWordSkipReason reason);

            Assert.Equal(ClipboardHandler.CaptureResult.Captured, result);
            Assert.True(selected);
            Assert.Equal(LastWordSkipReason.None, reason);
            Assert.Equal("ghbdtn", read.Text);
            Assert.Equal(1, host.SelectCalls);
            Assert.Equal(1, host.SleepCalls);
            Assert.Equal(1, host.CaptureCalls);
            Assert.Equal(0, host.CollapseCalls);
        }

        [Theory]
        [InlineData("gj,tlf", "gj,tlf")]
        [InlineData("say cgfcb,j", "cgfcb,j")]
        [InlineData("one\u00A0,tp", ",tp")]
        public void TryCapture_takes_everything_back_to_the_previous_whitespace(string line, string word)
        {
            var host = new FakeHost { NextRead = new ClipboardCaptureRead { Text = line }, Reselected = word };

            ClipboardHandler.CaptureResult result = LastWordFallback.TryCapture(
                host.Foreground, host, out ClipboardCaptureRead read, out bool selected, out _);

            Assert.Equal(ClipboardHandler.CaptureResult.Captured, result);
            Assert.True(selected);
            Assert.Equal(word, read.Text);
            Assert.Equal(line == word ? Array.Empty<int>() : new[] { word.Length }, host.Backward);
            Assert.Equal(line == word ? 0 : 1, host.CollapseCalls);
        }

        [Fact]
        public void TryCapture_does_nothing_when_the_reselection_is_only_part_of_the_word()
        {
            var host = new FakeHost { NextRead = new ClipboardCaptureRead { Text = "say gj,tlf" }, Reselected = "tlf" };

            ClipboardHandler.CaptureResult result = LastWordFallback.TryCapture(
                host.Foreground, host, out ClipboardCaptureRead read, out bool selected, out LastWordSkipReason reason);

            Assert.Equal(ClipboardHandler.CaptureResult.NoSelection, result);
            Assert.False(selected);
            Assert.Equal(string.Empty, read.Text);
            Assert.Equal(LastWordSkipReason.NotEligibleWord, reason);
            Assert.Equal(2, host.CollapseCalls);
        }

        [Fact]
        public void FixLastWordWhenNoSelection_defaults_to_false_and_roundtrips_registry_and_settings_file()
        {
            var fresh = new AppConfig();
            Assert.False(fresh.FixLastWordWhenNoSelection);

            var key = new MemoryConfigKey();
            fresh.FixLastWordWhenNoSelection = true;
            fresh.SaveTo(key);
            Assert.Equal(1, key.Values["FixLastWordWhenNoSelection"]);
            Assert.True(AppConfig.LoadFrom(key, out _).FixLastWordWhenNoSelection);

            string json = SettingsFileWriter.Write(fresh, DateTime.UtcNow, "26.12.13.2235", Array.Empty<string>());
            Assert.Contains("\"FixLastWordWhenNoSelection\": true", json);
            var doc = SettingsFileReader.Read(Encoding.UTF8.GetBytes(json));
            var plan = SettingsImportPlan.Build(new AppConfig(), doc);
            Assert.True(plan.Candidate.FixLastWordWhenNoSelection);

            string fixtures = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Fixtures", "SettingsFile");
            Assert.False(SettingsFileReader.ReadFile(Path.Combine(fixtures, "golden-v1.json")).Values.ContainsKey("FixLastWordWhenNoSelection"));
            Assert.True(SettingsFileReader.ReadFile(Path.Combine(fixtures, "golden-v2.json")).Values.ContainsKey("FixLastWordWhenNoSelection"));
        }
    }
}
