using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace CyrFlip.Tests
{
    public sealed class ClipboardHistoryDirectPasteTests
    {
        private sealed class FakeDirectPastePlatform : IDirectPastePlatform
        {
            public bool WindowAvailable = true;
            public bool WindowAvailableAfterSettle = true;
            public bool WindowElevated;
            public IntPtr Foreground;
            public IntPtr ForegroundAfterActivate;
            public int ActivatePollsBeforeForeground = 1;
            public bool FocusLostDuringSettle;
            public bool PasteReturnsTrue = true;

            public int ActivateCalls;
            public int PasteCalls;
            public int TotalSleepMs;
            private int _pollChecks;

            public bool IsWindowAvailable(IntPtr window)
                => TotalSleepMs >= ClipboardHistoryDirectPaste.PrePasteSettleMs && ActivateCalls > 0 && Foreground == window
                    ? WindowAvailableAfterSettle
                    : WindowAvailable;

            public bool IsWindowElevated(IntPtr window) => WindowElevated;

            public void ActivateWindow(IntPtr window)
            {
                ActivateCalls++;
                if (ActivatePollsBeforeForeground == 0)
                    Foreground = ForegroundAfterActivate;
            }

            public IntPtr GetForegroundWindow()
            {
                if (FocusLostDuringSettle && TotalSleepMs >= ClipboardHistoryDirectPaste.PrePasteSettleMs)
                    return IntPtr.Zero;
                return Foreground;
            }

            public bool SendPasteChord()
            {
                PasteCalls++;
                return PasteReturnsTrue;
            }

            public void Sleep(int milliseconds)
            {
                TotalSleepMs += milliseconds;
                if (ActivateCalls > 0 && Foreground != ForegroundAfterActivate)
                {
                    _pollChecks++;
                    if (_pollChecks >= ActivatePollsBeforeForeground)
                        Foreground = ForegroundAfterActivate;
                }
            }
        }

        [Fact]
        public void PinnedOnly_filters_immediately_without_three_characters()
        {
            var entries = new[]
            {
                new ClipboardHistoryEntry { Uuid = "1", Text = "pinned alpha", IsPinned = true, SourceApp = "Code" },
                new ClipboardHistoryEntry { Uuid = "2", Text = "plain beta", IsPinned = false, SourceApp = "Code" },
                new ClipboardHistoryEntry { Uuid = "3", Text = "pinned gamma", IsPinned = true, SourceApp = "chrome" },
            };

            ClipboardHistoryEntry[] result = ClipboardHistorySearch.FilterEntries(
                entries, new ClipboardHistoryFilter("", pinnedOnly: true, sourceApp: ""));

            Assert.Equal(new[] { "1", "3" }, result.Select(e => e.Uuid).ToArray());
        }

        [Fact]
        public void Program_filter_narrows_case_insensitively_without_text_query()
        {
            var entries = new[]
            {
                new ClipboardHistoryEntry { Uuid = "1", Text = "one", SourceApp = "Chrome" },
                new ClipboardHistoryEntry { Uuid = "2", Text = "two", SourceApp = "notepad" },
                new ClipboardHistoryEntry { Uuid = "3", Text = "three", SourceApp = "chrome" },
                new ClipboardHistoryEntry { Uuid = "4", Text = "four", SourceApp = "" },
            };

            ClipboardHistoryEntry[] result = ClipboardHistorySearch.FilterEntries(
                entries, new ClipboardHistoryFilter("", pinnedOnly: false, sourceApp: "CHROME"));

            Assert.Equal(new[] { "1", "3" }, result.Select(e => e.Uuid).ToArray());
        }

        [Fact]
        public void Combined_query_pinned_and_program_filters_apply_together()
        {
            var entries = new[]
            {
                new ClipboardHistoryEntry { Uuid = "1", Text = "git status", IsPinned = true, SourceApp = "Code" },
                new ClipboardHistoryEntry { Uuid = "2", Text = "git log", IsPinned = false, SourceApp = "Code" },
                new ClipboardHistoryEntry { Uuid = "3", Text = "git diff", IsPinned = true, SourceApp = "WindowsTerminal" },
            };

            ClipboardHistoryEntry[] result = ClipboardHistorySearch.FilterEntries(
                entries, new ClipboardHistoryFilter("gi", pinnedOnly: true, sourceApp: "Code"));

            Assert.Equal(new[] { "1" }, result.Select(e => e.Uuid).ToArray());
        }

        [Fact]
        public void DistinctSourceApps_returns_sorted_unique_non_empty_programs()
        {
            var entries = new[]
            {
                new ClipboardHistoryEntry { SourceApp = "notepad" },
                new ClipboardHistoryEntry { SourceApp = "" },
                new ClipboardHistoryEntry { SourceApp = "   " },
                new ClipboardHistoryEntry { SourceApp = "Chrome" },
                new ClipboardHistoryEntry { SourceApp = "chrome" },
                new ClipboardHistoryEntry { SourceApp = "Code" },
            };

            string[] apps = ClipboardHistorySearch.DistinctSourceApps(entries);

            Assert.Equal(new[] { "Chrome", "Code", "notepad" }, apps);
        }

        [Fact]
        public void Empty_filter_returns_all_entries_preserving_order()
        {
            var entries = new[]
            {
                new ClipboardHistoryEntry { Uuid = "1", Text = "a", IsPinned = true, SourceApp = "Code" },
                new ClipboardHistoryEntry { Uuid = "2", Text = "b", IsPinned = false, SourceApp = "" },
            };

            var filter = new ClipboardHistoryFilter("", false, "");
            Assert.False(filter.IsFiltered);
            Assert.False(filter.HasStructuredFilter);
            Assert.Equal(new[] { "1", "2" }, ClipboardHistorySearch.FilterEntries(entries, filter).Select(e => e.Uuid).ToArray());
        }

        [Fact]
        public void Pastes_directly_after_activating_and_settling_previous_window()
        {
            IntPtr target = new IntPtr(0x1234);
            var platform = new FakeDirectPastePlatform
            {
                Foreground = new IntPtr(0x9999),
                ForegroundAfterActivate = target,
                ActivatePollsBeforeForeground = 2,
            };

            DirectPasteOutcome outcome = ClipboardHistoryDirectPaste.PasteToWindow(target, platform);

            Assert.Equal(DirectPasteOutcome.Pasted, outcome);
            Assert.Equal(1, platform.ActivateCalls);
            Assert.Equal(1, platform.PasteCalls);
            Assert.Null(ClipboardHistoryDirectPaste.FallbackNoticeKey(outcome));
        }

        [Fact]
        public void Returns_TargetUnavailable_when_target_is_zero_or_closed()
        {
            var platform = new FakeDirectPastePlatform { WindowAvailable = false };

            Assert.Equal(DirectPasteOutcome.TargetUnavailable, ClipboardHistoryDirectPaste.PasteToWindow(IntPtr.Zero, platform));
            Assert.Equal(DirectPasteOutcome.TargetUnavailable, ClipboardHistoryDirectPaste.PasteToWindow(new IntPtr(0x1234), platform));
            Assert.Equal(0, platform.ActivateCalls);
            Assert.Equal(0, platform.PasteCalls);
        }

        [Fact]
        public void Returns_TargetElevated_without_activating_or_sending_keys()
        {
            var platform = new FakeDirectPastePlatform { WindowElevated = true };

            DirectPasteOutcome outcome = ClipboardHistoryDirectPaste.PasteToWindow(new IntPtr(0x1234), platform);

            Assert.Equal(DirectPasteOutcome.TargetElevated, outcome);
            Assert.Equal(0, platform.ActivateCalls);
            Assert.Equal(0, platform.PasteCalls);
        }

        [Fact]
        public void Returns_FocusRefused_when_target_never_takes_foreground_without_sending_keys()
        {
            IntPtr target = new IntPtr(0x1234);
            var platform = new FakeDirectPastePlatform
            {
                Foreground = new IntPtr(0x9999),
                ForegroundAfterActivate = new IntPtr(0x8888),
            };

            DirectPasteOutcome outcome = ClipboardHistoryDirectPaste.PasteToWindow(target, platform);

            Assert.Equal(DirectPasteOutcome.FocusRefused, outcome);
            Assert.Equal(1, platform.ActivateCalls);
            Assert.Equal(0, platform.PasteCalls);
        }

        [Fact]
        public void Returns_FocusRefused_when_focus_moves_during_pre_paste_settle()
        {
            IntPtr target = new IntPtr(0x1234);
            var platform = new FakeDirectPastePlatform
            {
                Foreground = target,
                ForegroundAfterActivate = target,
                FocusLostDuringSettle = true,
            };

            DirectPasteOutcome outcome = ClipboardHistoryDirectPaste.PasteToWindow(target, platform);

            Assert.Equal(DirectPasteOutcome.FocusRefused, outcome);
            Assert.Equal(0, platform.PasteCalls);
        }

        [Fact]
        public void Returns_PasteBlocked_when_SendInput_is_blocked()
        {
            IntPtr target = new IntPtr(0x1234);
            var platform = new FakeDirectPastePlatform
            {
                Foreground = target,
                ForegroundAfterActivate = target,
                PasteReturnsTrue = false,
            };

            DirectPasteOutcome outcome = ClipboardHistoryDirectPaste.PasteToWindow(target, platform);

            Assert.Equal(DirectPasteOutcome.PasteBlocked, outcome);
            Assert.Equal(1, platform.PasteCalls);
        }

        [Fact]
        public void Every_fallback_notice_key_is_localized_in_all_13_languages()
        {
            var table = Localization.All.ToDictionary(e => e.Key, e => e.Value);
            foreach (DirectPasteOutcome outcome in new[]
            {
                DirectPasteOutcome.TargetUnavailable,
                DirectPasteOutcome.TargetElevated,
                DirectPasteOutcome.FocusRefused,
                DirectPasteOutcome.PasteBlocked,
                DirectPasteOutcome.Busy,
            })
            {
                string? key = ClipboardHistoryDirectPaste.FallbackNoticeKey(outcome);
                Assert.False(string.IsNullOrWhiteSpace(key));
                Assert.True(table.ContainsKey(key!), key);
                Assert.Equal(Localization.Names.Length, table[key!].Length);
                Assert.All(table[key!], text => Assert.False(string.IsNullOrWhiteSpace(text)));
            }
        }

        [Fact]
        public void ClipboardHistoryDirectPaste_defaults_to_false_and_roundtrips_registry_and_settings_file()
        {
            var fresh = new AppConfig();
            Assert.False(fresh.ClipboardHistoryDirectPaste);

            var key = new MemoryConfigKey();
            fresh.ClipboardHistoryDirectPaste = true;
            fresh.SaveTo(key);
            Assert.Equal(1, key.Values["ClipboardHistoryDirectPaste"]);
            Assert.True(AppConfig.LoadFrom(key, out _).ClipboardHistoryDirectPaste);

            string json = SettingsFileWriter.Write(fresh, DateTime.UtcNow, "26.12.13.2200", Array.Empty<string>());
            Assert.Contains("\"ClipboardHistoryDirectPaste\": true", json);
            var doc = SettingsFileReader.Read(Encoding.UTF8.GetBytes(json));
            var plan = SettingsImportPlan.Build(new AppConfig(), doc);
            Assert.True(plan.Candidate.ClipboardHistoryDirectPaste);

            string fixtures = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Fixtures", "SettingsFile");
            Assert.False(SettingsFileReader.ReadFile(Path.Combine(fixtures, "golden-v1.json")).Values.ContainsKey("ClipboardHistoryDirectPaste"));
            Assert.True(SettingsFileReader.ReadFile(Path.Combine(fixtures, "golden-v2.json")).Values.ContainsKey("ClipboardHistoryDirectPaste"));
        }
    }
}
