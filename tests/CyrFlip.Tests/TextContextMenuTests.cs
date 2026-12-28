using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using CyrFlip;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>
    /// The text context menu as a pure function of its state: what appears, what is greyed, and what
    /// takes its separator with it when the module behind it is off. As with the tray submenu, the
    /// load-bearing rebuild is the <b>second</b> one - the first starts from an empty collection and
    /// can never fail.
    /// </summary>
    public class TextContextMenuTests
    {
        private static void OnUiThread(Action body)
        {
            Exception? failure = null;
            var thread = new Thread(() => { try { body(); } catch (Exception ex) { failure = ex; } });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) throw new Exception("UI thread failed: " + failure, failure);
        }

        private static TextContextMenuState FullState(SelectionState selection) => new TextContextMenuState
        {
            Selection = selection,
            ClipboardHasText = true,
            Conversions = new List<TextMenuRow> { new TextMenuRow("EN ⇄ RU", "Ctrl+Shift+F12", "conv-1") },
            Translations = new List<TextMenuRow> { new TextMenuRow("English", "Ctrl+Shift+F9", "tr-1") },
            CaseShortcut = "Ctrl+Shift+F11",
            ShowLauncher = true,
            ShowHistory = true,
        };

        private static void Build(ContextMenuStrip menu, TextContextMenuState state,
            Action<ClipboardHandler.EditCommand>? edit = null, Action<LaunchTarget>? launch = null,
            Action<string>? convert = null, Action? caseFlip = null, Action<string>? translateRow = null,
            Action? saveToNotes = null,
            Action? history = null, Action? settings = null, bool launcherItems = true)
            => TextContextMenu.Rebuild(menu, state, ru => ru,
                edit ?? (_ => { }), launch ?? (_ => { }), convert ?? (_ => { }), caseFlip ?? (() => { }),
                translateRow ?? (_ => { }), saveToNotes ?? (() => { }),
                launcherItems
                    ? parent => LauncherTrayMenu.Rebuild(parent,
                        new List<LauncherScenario> { new LauncherScenario { Name = "Calc", Path = "calc.exe" } },
                        _ => { }, () => { }, null, ru => ru)
                    : (Action<ToolStripMenuItem>?)null,
                history ?? (() => { }), settings ?? (() => { }));

        private static string[] Captions(ContextMenuStrip menu)
            => menu.Items.Cast<ToolStripItem>()
                .Select(i => i is ToolStripSeparator ? "---" : i.Text).ToArray();

        private static ToolStripItem Item(ContextMenuStrip menu, string caption)
            => menu.Items.Cast<ToolStripItem>().First(i => i.Text == caption);

        [Fact]
        public void EverythingOnGivesEditCommandsFirstAndSettingsLast()
        {
            OnUiThread(() =>
            {
                using var menu = new ContextMenuStrip();
                Build(menu, FullState(SelectionState.Present));

                Assert.Equal(new[]
                {
                    "Copy", "Cut", "Paste",
                    "---",
                    "EN ⇄ RU", "Case flip", "Translate into English",
                    "---",
                    "Quick launch", "Clipboard history",
                    "---",
                    "Settings",
                }, Captions(menu));
            });
        }

        [Fact]
        public void RepeatedRebuildsDoNotThrowAndLeaveNoStaleItems()
        {
            OnUiThread(() =>
            {
                using var menu = new ContextMenuStrip();
                for (int pass = 0; pass < 3; pass++)
                    Build(menu, FullState(SelectionState.Present));

                Assert.Equal(12, menu.Items.Count); // one menu's worth after three passes
            });
        }

        [Fact]
        public void WithoutASelectionTheTextCommandsAreGreyedNotHidden()
        {
            OnUiThread(() =>
            {
                using var menu = new ContextMenuStrip();
                Build(menu, FullState(SelectionState.Absent));

                Assert.False(Item(menu, "Copy").Enabled);
                Assert.False(Item(menu, "Cut").Enabled);
                Assert.False(Item(menu, "EN ⇄ RU").Enabled);
                Assert.False(Item(menu, "Case flip").Enabled);
                Assert.False(Item(menu, "Translate into English").Enabled);

                // Present, just unavailable - and the rest of the menu is unaffected.
                Assert.Equal(12, menu.Items.Count);
                Assert.True(Item(menu, "Paste").Enabled);
                Assert.True(Item(menu, "Clipboard history").Enabled);
                Assert.True(Item(menu, "Settings").Enabled);
            });
        }

        /// <summary>
        /// The deliberate fail-open rule: no source could tell whether anything is selected, so the
        /// commands stay live. A greyed command next to a live selection is the failure the user sees;
        /// a command that runs and quietly does nothing is what every CyrFlip operation already does.
        /// </summary>
        [Fact]
        public void UnknownSelectionEnablesEverything()
        {
            OnUiThread(() =>
            {
                using var menu = new ContextMenuStrip();
                Build(menu, FullState(SelectionState.Unknown));

                Assert.True(Item(menu, "Copy").Enabled);
                Assert.True(Item(menu, "Cut").Enabled);
                Assert.True(Item(menu, "EN ⇄ RU").Enabled);
                Assert.True(Item(menu, "Case flip").Enabled);
                Assert.True(Item(menu, "Translate into English").Enabled);
            });
        }

        [Fact]
        public void PasteFollowsTheClipboardNotTheSelection()
        {
            OnUiThread(() =>
            {
                using var withText = new ContextMenuStrip();
                TextContextMenuState state = FullState(SelectionState.Absent);
                Build(withText, state);
                Assert.True(Item(withText, "Paste").Enabled);

                using var empty = new ContextMenuStrip();
                state.ClipboardHasText = false;
                state.Selection = SelectionState.Present;
                Build(empty, state);
                Assert.False(Item(empty, "Paste").Enabled);
            });
        }

        [Fact]
        public void DisabledModulesLeaveNoItemsAndNoDanglingSeparator()
        {
            OnUiThread(() =>
            {
                using var menu = new ContextMenuStrip();
                Build(menu, new TextContextMenuState
                {
                    Selection = SelectionState.Present,
                    ClipboardHasText = true,
                    CaseShortcut = "Ctrl+Shift+F11",
                    // no conversion rows, no translation rows, launcher and history both off
                }, launcherItems: false);

                Assert.Equal(new[]
                {
                    "Copy", "Cut", "Paste",
                    "---",
                    "Case flip",
                    "---",
                    "Settings",
                }, Captions(menu));
            });
        }

        /// <summary>
        /// The quick-notes command follows both rules of this menu at once: absent while the module
        /// is off, and - once on - greyed rather than hidden when there is nothing selected. It is
        /// the last thing in the group that acts on the selection, so it must not displace the case
        /// flip or the translation rows above it.
        /// </summary>
        [Fact]
        public void TheQuickNotesCommandIsAbsentWhileTheModuleIsOff()
        {
            OnUiThread(() =>
            {
                using var menu = new ContextMenuStrip();
                Build(menu, FullState(SelectionState.Present));   // ShowQuickNotes defaults to false

                Assert.DoesNotContain("Save the selection to quick notes", Captions(menu));
            });
        }

        [Fact]
        public void TheQuickNotesCommandClosesTheSelectionGroupAndIsGreyedWithoutOne()
        {
            OnUiThread(() =>
            {
                using var menu = new ContextMenuStrip();
                TextContextMenuState state = FullState(SelectionState.Absent);
                state.ShowQuickNotes = true;
                bool saved = false;
                Build(menu, state, saveToNotes: () => saved = true);

                string[] captions = Captions(menu);
                int notes = Array.IndexOf(captions, "Save the selection to quick notes");
                Assert.True(notes >= 0, "the command is there while the module is on");
                Assert.Equal(notes - 1, Array.IndexOf(captions, "Translate into English"));

                ToolStripItem item = Item(menu, "Save the selection to quick notes");
                Assert.False(item.Enabled);   // greyed, not hidden - nothing is selected

                // Enabled with a selection, and it runs the action it was handed.
                using var live = new ContextMenuStrip();
                TextContextMenuState present = FullState(SelectionState.Present);
                present.ShowQuickNotes = true;
                Build(live, present, saveToNotes: () => saved = true);
                ToolStripItem liveItem = Item(live, "Save the selection to quick notes");
                Assert.True(liveItem.Enabled);
                liveItem.PerformClick();
                Assert.True(saved);
            });
        }

        [Fact]
        public void TranslationRowsAppearOnlyWhenTheTableHasThem()
        {
            OnUiThread(() =>
            {
                using var menu = new ContextMenuStrip();
                TextContextMenuState state = FullState(SelectionState.Present);
                state.Translations = new List<TextMenuRow>();
                Build(menu, state);

                Assert.DoesNotContain(Captions(menu), c => c.StartsWith("Translate"));
                Assert.Contains("EN ⇄ RU", Captions(menu));
            });
        }

        [Fact]
        public void EachRowRunsItsOwnProfileNotTheLastOne()
        {
            OnUiThread(() =>
            {
                using var menu = new ContextMenuStrip();
                var converted = new List<string>();
                var translated = new List<string>();
                TextContextMenuState state = FullState(SelectionState.Present);
                state.Conversions = new List<TextMenuRow>
                {
                    new TextMenuRow("EN ⇄ RU", "Ctrl+Shift+F12", "conv-1"),
                    new TextMenuRow("EN ⇄ UK", "Alt+Shift+F12", "conv-2"),
                };
                state.Translations = new List<TextMenuRow>
                {
                    new TextMenuRow("English", "", "tr-1"),
                    new TextMenuRow("Deutsch", "", "tr-2"),
                };
                Build(menu, state, convert: converted.Add, translateRow: translated.Add);

                Item(menu, "EN ⇄ RU").PerformClick();
                Item(menu, "EN ⇄ UK").PerformClick();
                Item(menu, "Translate into English").PerformClick();
                Item(menu, "Translate into Deutsch").PerformClick();

                Assert.Equal(new[] { "conv-1", "conv-2" }, converted);
                Assert.Equal(new[] { "tr-1", "tr-2" }, translated);
            });
        }

        [Fact]
        public void EditCommandsAreWiredToTheirOwnCommand()
        {
            OnUiThread(() =>
            {
                using var menu = new ContextMenuStrip();
                var sent = new List<ClipboardHandler.EditCommand>();
                Build(menu, FullState(SelectionState.Present), edit: sent.Add);

                Item(menu, "Copy").PerformClick();
                Item(menu, "Cut").PerformClick();
                Item(menu, "Paste").PerformClick();

                Assert.Equal(new[]
                {
                    ClipboardHandler.EditCommand.Copy,
                    ClipboardHandler.EditCommand.Cut,
                    ClipboardHandler.EditCommand.Paste,
                }, sent);
            });
        }

        [Fact]
        public void ChordsAreShownBesideTheCommandsTheyTrigger()
        {
            OnUiThread(() =>
            {
                using var menu = new ContextMenuStrip();
                Build(menu, FullState(SelectionState.Present));

                Assert.Equal("Ctrl+C", ((ToolStripMenuItem)Item(menu, "Copy")).ShortcutKeyDisplayString);
                Assert.Equal("Ctrl+Shift+F12", ((ToolStripMenuItem)Item(menu, "EN ⇄ RU")).ShortcutKeyDisplayString);
                Assert.Equal("Ctrl+Shift+F11", ((ToolStripMenuItem)Item(menu, "Case flip")).ShortcutKeyDisplayString);
            });
        }

        /// <summary>A row whose chord is empty (or switched off) must not print an empty gap.</summary>
        [Fact]
        public void ARowWithoutAChordShowsNoShortcutColumn()
        {
            OnUiThread(() =>
            {
                using var menu = new ContextMenuStrip();
                TextContextMenuState state = FullState(SelectionState.Present);
                state.CaseShortcut = "";
                Build(menu, state);

                var item = (ToolStripMenuItem)Item(menu, "Case flip");
                Assert.True(string.IsNullOrEmpty(item.ShortcutKeyDisplayString));
            });
        }

        [Fact]
        public void LauncherSubmenuCarriesTheSameListAsTheTray()
        {
            OnUiThread(() =>
            {
                using var menu = new ContextMenuStrip();
                Build(menu, FullState(SelectionState.Present));

                var launcher = (ToolStripMenuItem)Item(menu, "Quick launch");
                Assert.Equal(new[] { "Calc", "---", "Manage scenarios..." },
                    launcher.DropDownItems.Cast<ToolStripItem>()
                        .Select(i => i is ToolStripSeparator ? "---" : i.Text).ToArray());
            });
        }

        [Fact]
        public void HistoryAndSettingsRunTheirActions()
        {
            OnUiThread(() =>
            {
                using var menu = new ContextMenuStrip();
                int historyShown = 0, settingsShown = 0;
                Build(menu, FullState(SelectionState.Present),
                    history: () => historyShown++, settings: () => settingsShown++);

                Item(menu, "Clipboard history").PerformClick();
                Item(menu, "Settings").PerformClick();

                Assert.Equal(1, historyShown);
                Assert.Equal(1, settingsShown);
            });
        }

        // ---- "Open what I selected" -------------------------------------------------------

        /// <summary>
        /// The launch item is the one entry that is <b>absent</b> rather than greyed when it does not
        /// apply: it can only exist once the selection has been read and parsed, and over ordinary
        /// prose - the common case - there is nothing to name.
        /// </summary>
        // ---- "How much is selected" -------------------------------------------------------

        /// <summary>
        /// The two report lines are <b>not commands</b>: a label reports CanSelect = false, so it
        /// never highlights, never takes the keyboard and cannot be clicked.
        ///
        /// They go <b>last</b>, and the first item stays Copy. The menu opens under the pointer, so
        /// whatever is at the top is what the hand is already on - that place belongs to the command
        /// everyone reaches for, not to a caption nobody aims at.
        /// </summary>
        [Fact]
        public void TheSelectionSizeIsPrintedLastAndCannotBeClicked()
        {
            OnUiThread(() =>
            {
                using var menu = new ContextMenuStrip();
                TextContextMenuState state = FullState(SelectionState.Present);
                state.SelectionLines = 3;
                state.SelectionChars = 128;
                Build(menu, state);

                Assert.Equal("Copy", Captions(menu)[0]);
                Assert.Equal(new[] { "Settings", "---", "Lines selected: 3", "Characters: 128" },
                    Captions(menu).Skip(Captions(menu).Length - 4).ToArray());
                Assert.False(Item(menu, "Lines selected: 3").CanSelect);
                Assert.False(Item(menu, "Characters: 128").CanSelect);
            });
        }

        /// <summary>
        /// The selection could not be read - which is routine, and exactly the case where the
        /// commands below still work. A confident "0 characters" over a live selection would be
        /// worse than saying nothing.
        /// </summary>
        [Fact]
        public void NothingIsPrintedWhenTheSelectionCouldNotBeRead()
        {
            OnUiThread(() =>
            {
                using var menu = new ContextMenuStrip();
                Build(menu, FullState(SelectionState.Present)); // no counts set

                Assert.DoesNotContain(Captions(menu), c => c.StartsWith("Lines selected"));
                Assert.Equal("Settings", Captions(menu)[Captions(menu).Length - 1]); // no dangling separator
            });
        }

        [Fact]
        public void ACappedReadIsReportedAsAtLeast()
        {
            OnUiThread(() =>
            {
                using var menu = new ContextMenuStrip();
                TextContextMenuState state = FullState(SelectionState.Present);
                state.SelectionLines = 900;
                state.SelectionChars = 65536;
                state.SelectionTruncated = true;
                Build(menu, state);

                Assert.Contains("Lines selected: 900+", Captions(menu));
                Assert.Contains("Characters: 65536+", Captions(menu));
            });
        }

        [Fact]
        public void NoLaunchTargetMeansNoLaunchItemAndNoExtraSeparator()
        {
            OnUiThread(() =>
            {
                using var menu = new ContextMenuStrip();
                Build(menu, FullState(SelectionState.Present));

                Assert.DoesNotContain(Captions(menu), c => c.StartsWith("Open “"));
                Assert.Equal(12, menu.Items.Count);
            });
        }

        [Fact]
        public void ALaunchTargetSitsRightUnderCopyCutPaste()
        {
            OnUiThread(() =>
            {
                using var menu = new ContextMenuStrip();
                TextContextMenuState state = FullState(SelectionState.Present);
                state.Launch = new LaunchTarget("https://example.com/", "example.com", LaunchKind.Url);
                Build(menu, state);

                Assert.Equal(new[]
                {
                    "Copy", "Cut", "Paste",
                    "---",
                    "Open “example.com”",
                    "---",
                    "EN ⇄ RU", "Case flip", "Translate into English",
                    "---",
                    "Quick launch", "Clipboard history",
                    "---",
                    "Settings",
                }, Captions(menu));
            });
        }

        /// <summary>
        /// S0008 LS-5: an "&amp;" in a link is text, not a mnemonic - unescaped, "?a=1&amp;b=2" would
        /// lose its ampersand in the caption, and the caption is what the user checks before opening.
        /// </summary>
        [Fact]
        public void AnAmpersandInTheTargetIsShownNotEatenAsAMnemonic()
        {
            OnUiThread(() =>
            {
                using var menu = new ContextMenuStrip();
                TextContextMenuState state = FullState(SelectionState.Present);
                state.Launch = new LaunchTarget("https://example.com/?a=1&b=2", "example.com/?a=1&b=2", LaunchKind.Url);
                Build(menu, state);

                Assert.Contains("Open “example.com/?a=1&&b=2”", Captions(menu));
            });
        }

        [Fact]
        public void TheLaunchItemHandsBackTheTargetItNamed()
        {
            OnUiThread(() =>
            {
                using var menu = new ContextMenuStrip();
                var launched = new List<string>();
                TextContextMenuState state = FullState(SelectionState.Present);
                var target = new LaunchTarget(@"C:\tools\setup.exe", "setup.exe", LaunchKind.Program);
                state.Launch = target;
                Build(menu, state, launch: t => launched.Add(t.Target + "|" + t.Kind));

                Item(menu, "Open “setup.exe”").PerformClick();

                Assert.Equal(new[] { @"C:\tools\setup.exe|Program" }, launched);
            });
        }

        /// <summary>
        /// A selection CyrFlip could read is a selection that exists, so the item is live even where
        /// the probe's verdict was the fail-open Unknown - and it never greys with the others.
        /// </summary>
        [Fact]
        public void TheLaunchItemIsEnabledWhateverTheProbeConcluded()
        {
            OnUiThread(() =>
            {
                foreach (SelectionState state in new[]
                    { SelectionState.Present, SelectionState.Unknown, SelectionState.Absent })
                {
                    using var menu = new ContextMenuStrip();
                    TextContextMenuState menuState = FullState(state);
                    menuState.Launch = new LaunchTarget("https://example.com/", "example.com", LaunchKind.Url);
                    Build(menu, menuState);

                    Assert.True(Item(menu, "Open “example.com”").Enabled);
                }
            });
        }

        [Fact]
        public void ApplyProfileScalesFontPaddingSeparatorsSubmenuAndTouchTargets()
        {
            OnUiThread(() =>
            {
                using var baseFont = new Font("Segoe UI", 9f);
                using var menu = new ContextMenuStrip();
                Font? ownedFont = null;
                try
                {
                    TextContextMenuState state = FullState(SelectionState.Present);
                    state.SelectionLines = 2;
                    state.SelectionChars = 43;
                    Build(menu, state);

                    ToolStripMenuItem copy = (ToolStripMenuItem)Item(menu, "Copy");
                    ToolStripMenuItem launcher = (ToolStripMenuItem)Item(menu, "Quick launch");
                    ToolStripSeparator sep = menu.Items.OfType<ToolStripSeparator>().First();
                    ToolStripLabel stats = (ToolStripLabel)Item(menu, "Lines selected: 2");

                    TextContextMenu.ApplyProfile(menu, UiMetrics.Pointer, baseFont, ref ownedFont);
                    Assert.Null(ownedFont);
                    Assert.Equal(new Size(16, 16), menu.ImageScalingSize);
                    int baseItemHeight = copy.GetPreferredSize(Size.Empty).Height;
                    int baseStatsHeight = stats.GetPreferredSize(Size.Empty).Height;
                    int baseSepHeight = sep.GetPreferredSize(Size.Empty).Height;

                    UiMetrics compact = UiProfiles.Metrics(UiInput.Pointer, 75, 100);
                    TextContextMenu.ApplyProfile(menu, compact, baseFont, ref ownedFont);
                    Assert.NotNull(ownedFont);
                    Assert.Equal(UiProfiles.FontPoints(9f, compact), menu.Font.SizeInPoints, 1);
                    Assert.Equal(new Size(12, 12), menu.ImageScalingSize);
                    Assert.True(sep.Height < baseSepHeight, $"sep {sep.Height} vs {baseSepHeight}");
                    Assert.True(copy.GetPreferredSize(Size.Empty).Height < baseItemHeight);
                    Assert.Equal(menu.Font.SizeInPoints, launcher.DropDown.Font.SizeInPoints, 1);

                    UiMetrics large = UiProfiles.Metrics(UiInput.Pointer, 200, 200);
                    TextContextMenu.ApplyProfile(menu, large, baseFont, ref ownedFont);
                    Assert.Equal(UiProfiles.FontPoints(9f, large), menu.Font.SizeInPoints, 1);
                    Assert.Equal(new Size(32, 32), menu.ImageScalingSize);
                    Assert.True(sep.Height > baseSepHeight, $"sep {sep.Height} vs {baseSepHeight}");
                    Assert.True(copy.GetPreferredSize(Size.Empty).Height > baseItemHeight * 2);
                    Assert.True(stats.GetPreferredSize(Size.Empty).Height > baseStatsHeight * 2);
                    Assert.Equal(menu.Font.SizeInPoints, launcher.DropDown.Font.SizeInPoints, 1);
                    Assert.True(launcher.DropDownItems[0].GetPreferredSize(Size.Empty).Height > baseItemHeight * 2);

                    UiMetrics touch = UiProfiles.Metrics(UiInput.Touch, 100, 100);
                    int touchTarget = touch.Device(menu, touch.Target);
                    TextContextMenu.ApplyProfile(menu, touch, baseFont, ref ownedFont);
                    Assert.Equal(9f, menu.Font.SizeInPoints, 1);
                    Assert.True(copy.GetPreferredSize(Size.Empty).Height >= touchTarget);
                    Assert.True(launcher.DropDownItems[0].GetPreferredSize(Size.Empty).Height >= touchTarget);
                    Assert.True(stats.GetPreferredSize(Size.Empty).Height < touchTarget);

                    TextContextMenu.ApplyProfile(menu, UiMetrics.Pointer, baseFont, ref ownedFont);
                    Assert.Equal(9f, menu.Font.SizeInPoints, 1);
                    Assert.Equal(new Size(16, 16), menu.ImageScalingSize);
                    Assert.True(sep.AutoSize);
                    Assert.Equal(new Padding(0, 1, 0, 1), copy.Padding);
                    Assert.Equal(9f, launcher.DropDown.Font.SizeInPoints, 1);
                    Assert.Equal(new Size(16, 16), launcher.DropDown.ImageScalingSize);
                }
                finally
                {
                    ownedFont?.Dispose();
                }
            });
        }
        [Fact]
        public void TopMostContextMenuStripDeclaresTopMostExStyleAndRebuilds()
        {
            OnUiThread(() =>
            {
                using var menu = new TopMostContextMenuStrip();
                var prop = typeof(ContextMenuStrip).GetProperty(
                    "CreateParams",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                Assert.NotNull(prop);
                var cp = Assert.IsType<CreateParams>(prop!.GetValue(menu));
                Assert.True((cp.ExStyle & WindowInterop.WS_EX_TOPMOST) != 0,
                    $"Expected WS_EX_TOPMOST in CreateParams.ExStyle, got 0x{cp.ExStyle:X8}");

                Build(menu, FullState(SelectionState.Present));
                Assert.Equal(12, menu.Items.Count);
            });
        }
    }
}
