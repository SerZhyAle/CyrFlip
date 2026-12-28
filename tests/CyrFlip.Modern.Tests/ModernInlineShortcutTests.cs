using System;
using System.Collections.Generic;
using System.Linq;
using CyrFlip.Modern.Ui;
using Sza.UiKit.Model;
using Xunit;

namespace CyrFlip.Modern.Tests
{
    [CollectionDefinition("ShortcutCapture", DisableParallelization = true)]
    public sealed class ShortcutCaptureCollection { }

    [Collection("ShortcutCapture")]
    public class ModernInlineShortcutTests
    {
        private static readonly (string SettingId, string ExpectedArea)[] ExpectedInlineRows =
        {
            ("setting.case-fix-chord", SettingsAreas.CaseHotkeyEdit),
            ("setting.keyboard-menu-hotkey", SettingsAreas.TextMenuHotkeyEdit),
            ("setting.symbols-hotkey", SettingsAreas.SymbolsHotkeyEdit),
            ("setting.history-hotkey", SettingsAreas.HistoryHotkeyEdit),
            ("setting.quick-notes-hotkey", SettingsAreas.QuickNotesHotkeyEdit),
            ("setting.screenshot-hotkey", SettingsAreas.ScreenshotHotkeyEdit),
            ("setting.screenshot-folder-hotkey", SettingsAreas.ScreenshotFolderHotkeyEdit),
            ("setting.screenshot-full-hotkey", SettingsAreas.ScreenshotFullHotkeyEdit),
            ("setting.screenshot-annotate-area-hotkey", SettingsAreas.ScreenshotAnnotateAreaHotkeyEdit),
            ("setting.screenshot-full-annotate-hotkey", SettingsAreas.ScreenshotFullAnnotateHotkeyEdit),
            ("setting.scheduled-hotkey", SettingsAreas.ScheduledHotkeyEdit),
            ("setting.traffic-light-hotkey", SettingsAreas.TrafficLightHotkeyEdit),
            ("setting.exchange-clipboard-send-hotkey", SettingsAreas.ExchangeSendHotkeyEdit),
            ("setting.exchange-clipboard-get-hotkey", SettingsAreas.ExchangeGetHotkeyEdit),
        };

        [Fact]
        public void All14InlineShortcutRowsPassCapturedChordAndDefineCheck()
        {
            using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
            var config = new AppConfig { UiLanguage = "Russian" };
            var requests = new List<(string Area, object? Value)>();
            var session = new SettingsShellSession(config, _ => { }, (area, value) => requests.Add((area, value)));

            var rowsById = new Dictionary<string, ShortcutSetting>(StringComparer.Ordinal);
            foreach (PageNode node in SettingsShell.Spec(session).Tree().Sections.SelectMany(s => s.Entries).OfType<PageNode>())
            {
                var page = (SettingsPage)node.Content!();
                foreach (ShortcutSetting row in page.Groups.SelectMany(g => g.Rows ?? Array.Empty<SettingBase>()).OfType<ShortcutSetting>())
                    rowsById[row.Id] = row;
            }

            Assert.Equal(ExpectedInlineRows.Length, rowsById.Count);
            string expectedEmptyError = Localization.Translate("Russian", "Set a shortcut first.");
            string oldCaption = Localization.Translate("Russian", "New shortcut (a modifier is required):");

            KeyboardHook.SuspendChords = false;
            try
            {
                foreach ((string settingId, string expectedArea) in ExpectedInlineRows)
                {
                    Assert.True(rowsById.TryGetValue(settingId, out ShortcutSetting? row), $"Missing inline ShortcutSetting '{settingId}'.");
                    Assert.NotNull(row!.Check);
                    Assert.Equal(expectedEmptyError, row.Check!(""));
                    Assert.NotEqual(oldCaption, row.Check!(""));

                    Assert.NotNull(row.CaptureChanged);
                    row.CaptureChanged!(true);
                    Assert.True(KeyboardHook.SuspendChords, $"CaptureChanged(true) did not suspend chords for '{settingId}'.");
                    row.CaptureChanged!(false);
                    Assert.False(KeyboardHook.SuspendChords, $"CaptureChanged(false) did not resume chords for '{settingId}'.");

                    requests.Clear();
                    string captured = "Ctrl+Shift+F9";
                    row.Write(captured);
                    (string area, object? value) = Assert.Single(requests);
                    Assert.Equal(expectedArea, area);
                    Assert.Equal(captured, value);
                }
            }
            finally
            {
                KeyboardHook.SuspendChords = false;
            }
        }

        [Fact]
        public void EveryInlineShortcutRowLeavesTheExplanationToItsSwitchAndStaysSearchable()
        {
            using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
            foreach (string language in Localization.Names)
            {
                var session = new SettingsShellSession(new AppConfig { UiLanguage = language }, _ => { }, (_, _) => { });
                int seen = 0;
                foreach (PageNode node in SettingsShell.Spec(session).Tree().Sections.SelectMany(s => s.Entries).OfType<PageNode>())
                {
                    var page = (SettingsPage)node.Content!();
                    SettingBase[] rows = page.Groups.SelectMany(g => g.Rows ?? Array.Empty<SettingBase>()).ToArray();
                    foreach (ShortcutSetting row in rows.OfType<ShortcutSetting>())
                    {
                        seen++;
                        Assert.Equal(Localization.Translate(language, "Shortcut"), row.Caption);
                        Assert.True(string.IsNullOrEmpty(row.Description), $"{language}: {row.Id} repeats an explanation.");
                        string[] switchKeywords = row.Keywords!
                            .Where(k => k != "CapsLock" && !(row.Id == "setting.traffic-light-hotkey" && k == Localization.Translate(language, "Availability traffic light")))
                            .ToArray();
                        string switchCaption = Assert.Single(switchKeywords);
                        Assert.Contains(rows.OfType<BoolSetting>(), t => t.Caption == switchCaption && !string.IsNullOrWhiteSpace(t.Description));
                        if (row.Id == "setting.traffic-light-hotkey")
                            Assert.Contains(Localization.Translate(language, "Availability traffic light"), row.Keywords!);
                    }
                }
                Assert.Equal(ExpectedInlineRows.Length, seen);
            }
        }

        [Fact]
        public void TryApplyDirectChordAppliesValidAndRefusesClashesOrInvalidWithoutLosingState()
        {
            string saved = "Ctrl+Shift+F11";
            int refreshCalls = 0;
            int applyCalls = 0;

            bool ok = CyrFlipContext.TryApplyDirectChord(
                "Ctrl+Shift+F9",
                _ => true,
                chord => { applyCalls++; saved = chord.Display; },
                () => refreshCalls++);

            Assert.True(ok);
            Assert.Equal("Ctrl+Shift+F9", saved);
            Assert.Equal(1, applyCalls);
            Assert.Equal(0, refreshCalls);

            bool clash = CyrFlipContext.TryApplyDirectChord(
                "Ctrl+Shift+F12",
                _ => false,
                chord => { applyCalls++; saved = chord.Display; },
                () => refreshCalls++);

            Assert.False(clash);
            Assert.Equal("Ctrl+Shift+F9", saved);
            Assert.Equal(1, applyCalls);
            Assert.Equal(1, refreshCalls);

            bool unparsed = CyrFlipContext.TryApplyDirectChord(
                "Ctrl+Hyper+F9",
                _ => true,
                chord => { applyCalls++; saved = chord.Display; },
                () => refreshCalls++);

            Assert.False(unparsed);
            Assert.Equal("Ctrl+Shift+F9", saved);
            Assert.Equal(1, applyCalls);
            Assert.Equal(2, refreshCalls);

            bool empty = CyrFlipContext.TryApplyDirectChord(
                "   ",
                _ => true,
                chord => { applyCalls++; saved = chord.Display; },
                () => refreshCalls++);

            Assert.False(empty);
            Assert.Equal("Ctrl+Shift+F9", saved);
            Assert.Equal(1, applyCalls);
            Assert.Equal(3, refreshCalls);
        }

        [Fact]
        public void ValidateChordEmptyReturnsLocalizedSetShortcutFirstAcrossAllLanguages()
        {
            foreach (string lang in Localization.Names)
            {
                string expected = Localization.Translate(lang, "Set a shortcut first.");
                string fieldCaption = Localization.Translate(lang, "New shortcut (a modifier is required):");

                string actual = HotkeySpecHelper.ValidateChord("", lang, allowEmpty: false);
                Assert.False(string.IsNullOrWhiteSpace(actual));
                Assert.Equal(expected, actual);
                Assert.NotEqual(fieldCaption, actual);

                Assert.Equal("", HotkeySpecHelper.ValidateChord("", lang, allowEmpty: true));
            }
        }

        [Fact]
        public void SuspendChordsScopeRefCountsNestedScopesAndHandlesDoubleDispose()
        {
            KeyboardHook.SuspendChords = false;
            try
            {
                using (IDisposable outer = HotkeySpecHelper.SuspendChordsScope())
                {
                    Assert.True(KeyboardHook.SuspendChords);
                    IDisposable inner = HotkeySpecHelper.SuspendChordsScope();
                    Assert.True(KeyboardHook.SuspendChords);

                    inner.Dispose();
                    Assert.True(KeyboardHook.SuspendChords);

                    // Disposing the inner scope a second time must not decrement the outer scope's count.
                    inner.Dispose();
                    Assert.True(KeyboardHook.SuspendChords);

                    outer.Dispose();
                    Assert.False(KeyboardHook.SuspendChords);
                }
                Assert.False(KeyboardHook.SuspendChords);
            }
            finally
            {
                KeyboardHook.SuspendChords = false;
            }
        }

        [Fact]
        public void FormatKeyChordDistinguishesNumpadEnterFromEnter()
        {
            var numpadEnter = new KeyChord { VirtualKey = 0x0D, Control = true, Shift = true, Extended = true };
            var mainEnter = new KeyChord { VirtualKey = 0x0D, Control = true, Shift = true, Extended = false };

            Assert.Equal("Ctrl+Shift+NumpadEnter", HotkeySpecHelper.FormatKeyChord(numpadEnter));
            Assert.Equal("Ctrl+Shift+Enter", HotkeySpecHelper.FormatKeyChord(mainEnter));
        }
    }
}
