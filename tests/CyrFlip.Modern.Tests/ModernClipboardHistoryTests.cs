using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CyrFlip.Modern.Host;
using CyrFlip.Modern.Ui;
using Sza.UiKit.Controls;
using Sza.UiKit.Model;
using Sza.UiKit.Shell;
using Xunit;

namespace CyrFlip.Modern.Tests
{
    public sealed class ModernClipboardHistoryTests
    {
        [Fact]
        public async Task SearchWindowView_filters_by_pinned_and_program_and_clears_filters_from_empty_state()
        {
            string dir = Path.Combine(Path.GetTempPath(), "CyrFlipModernHist-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                using var service = new ClipboardHistoryService(enabled: false, paused: false, dir);
                service.Import(new[]
                {
                    new ExchangeClipboardItem
                    {
                        Uuid = ClipboardHistoryService.Hash("git status"),
                        Text = "git status",
                        CopiedAtUtc = DateTime.UtcNow.AddMinutes(-1),
                        Pinned = true,
                        SourceApp = "Code",
                    },
                    new ExchangeClipboardItem
                    {
                        Uuid = ClipboardHistoryService.Hash("https://example.com"),
                        Text = "https://example.com",
                        CopiedAtUtc = DateTime.UtcNow.AddMinutes(-2),
                        Pinned = false,
                        SourceApp = "chrome",
                    },
                    new ExchangeClipboardItem
                    {
                        Uuid = ClipboardHistoryService.Hash("draft reply"),
                        Text = "draft reply",
                        CopiedAtUtc = DateTime.UtcNow.AddMinutes(-3),
                        Pinned = false,
                        SourceApp = "notepad",
                    },
                });

                using var view = ClipboardHistorySearchWindowView.CreateHeadlessForTest(service, "English");
                ListPage page = view.BuildPage();

                SettingBase[] rows = page.Above![0].Rows!;
                BoolSetting pinned = rows.OfType<BoolSetting>().Single(r => r.Id == "search.pinned-only");
                ChoiceSetting program = rows.OfType<ChoiceSetting>().Single(r => r.Id == "search.program");
                var list = (ListSpec<ClipboardHistoryEntry>)page.List!;

                ChoiceItem[] choices = program.Choices!();
                Assert.Equal(new[] { "All programs", "chrome", "Code", "notepad" }, choices.Select(c => c.Text).ToArray());

                IReadOnlyList<ClipboardHistoryEntry> initial = await list.Load!(default);
                Assert.Equal(3, initial.Count);

                // Toggling Pinned only narrows immediately without typing 3 characters.
                pinned.Write!(true);
                IReadOnlyList<ClipboardHistoryEntry> onlyPinned = await list.Load!(default);
                Assert.Single(onlyPinned);
                Assert.Equal("git status", onlyPinned[0].Text);
                // A pinned row carries the pin mark, an unpinned one does not.
                Assert.Equal(AppGlyphs.Pin, list.Columns[0].Glyph!(onlyPinned[0]));
                Assert.All(initial.Where(e => !e.IsPinned), e => Assert.Null(list.Columns[0].Glyph!(e)));

                // Combining Pinned only + Program=notepad yields empty state with one-click Clear filters.
                program.Write!("notepad");
                IReadOnlyList<ClipboardHistoryEntry> empty = await list.Load!(default);
                Assert.Empty(empty);

                EmptyState emptyState = list.Empty!();
                Assert.Equal("No entries match the active filters.", emptyState.Text);
                Assert.NotNull(emptyState.Command);
                // Said once: the hint line above the list stays blank.
                InfoSetting hint = view.BuildPage().Above![0].Rows!.OfType<InfoSetting>().Single();
                Assert.Equal("", hint.Value!());
                Assert.Equal("Clear filters", emptyState.Command!.Caption);

                await emptyState.Command.Run!(new CommandContext(Array.Empty<string>(), Array.Empty<object>(), null));
                Assert.False(pinned.Read!());
                Assert.Equal("All programs", choices.Single(c => c.Id == program.Read!()).Text);

                IReadOnlyList<ClipboardHistoryEntry> restored = await list.Load!(default);
                Assert.Equal(3, restored.Count);
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void SearchWindowView_direct_paste_setting_switches_default_command_and_rank()
        {
            string dir = Path.Combine(Path.GetTempPath(), "CyrFlipModernHistMode-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                using var service = new ClipboardHistoryService(enabled: false, paused: false, dir);
                bool directPaste = false;
                using var view = ClipboardHistorySearchWindowView.CreateHeadlessForTest(
                    service, "English", directPasteEnabled: () => directPaste);

                ListPage copyDefault = view.BuildPage();
                var copyList = (ListSpec<ClipboardHistoryEntry>)copyDefault.List!;
                Assert.Equal("restore", copyList.DefaultCommand);
                KitCommand restoreCmd = copyList.Commands!.Single(c => c.Id == "restore");
                KitCommand pasteCmd = copyList.Commands!.Single(c => c.Id == "paste-now");
                Assert.Equal(CommandRank.Primary, restoreCmd.Rank);
                Assert.Equal(CommandRank.Normal, pasteCmd.Rank);
                Assert.Equal("Shift+Enter", pasteCmd.Shortcut);

                directPaste = true;
                ListPage pasteDefault = view.BuildPage();
                var pasteList = (ListSpec<ClipboardHistoryEntry>)pasteDefault.List!;
                Assert.Equal("paste-now", pasteList.DefaultCommand);
                Assert.Equal(CommandRank.Normal, pasteList.Commands!.Single(c => c.Id == "restore").Rank);
                Assert.Equal(CommandRank.Primary, pasteList.Commands!.Single(c => c.Id == "paste-now").Rank);
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void ClipboardSettingsPage_includes_direct_paste_toggle_in_all_13_languages()
        {
            using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
            var config = new AppConfig();
            foreach (string language in Localization.Names)
            {
                config.UiLanguage = language;
                var session = new SettingsShellSession(config, _ => { });
                WindowSpec spec = SettingsShell.Spec(session);
                PageNode clipboardNode = spec.Tree().Sections
                    .SelectMany(s => s.Entries)
                    .OfType<PageNode>()
                    .Single(p => p.Id == SettingsPageKey.Clipboard.ToString());

                var page = (SettingsPage)clipboardNode.Content!();
                SettingGroup windowGroup = page.Groups!.Single(g => g.Id == "clipboard/window");
                BoolSetting toggle = windowGroup.Rows!.OfType<BoolSetting>().Single(r => r.Id == "setting.history-direct-paste");

                Assert.False(string.IsNullOrWhiteSpace(toggle.Caption), language);
                Assert.False(string.IsNullOrWhiteSpace(toggle.Description), language);
                Assert.False(toggle.Read!());
                Assert.False(toggle.EnabledWhen!());
                config.EnableClipboardHistory = true;
                Assert.True(toggle.EnabledWhen!());
                config.EnableClipboardHistory = false;

                // The search and clear buttons follow the history switch.
                ActionSetting[] buttons = page.Groups!.SelectMany(g => g.Rows!).OfType<ActionSetting>()
                    .Where(r => r.Id == "setting.history-search" || r.Id == "setting.history-clear").ToArray();
                Assert.Equal(2, buttons.Length);
                Assert.All(buttons, b => Assert.False(b.EnabledWhen!(), language));
                // The reason is said once per group (CYRFLP-0345): "Clearing" has only this button.
                ActionSetting clearButton = buttons.Single(b => b.Id == "setting.history-clear");
                Assert.False(string.IsNullOrWhiteSpace(clearButton.DisabledReason!()), language);
            }
        }

        [Fact]
        public void SearchDownNavigation_focuses_and_selects_first_matching_row_not_column_header()
        {
            ModernTestHelpers.RunOnSta(() =>
            {
                string dir = Path.Combine(Path.GetTempPath(), "CyrFlipModernHistNav-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    string firstUuid = ClipboardHistoryService.Hash("CYRFLP187_ENTRY");
                    string secondUuid = ClipboardHistoryService.Hash("SECOND_ENTRY");
                    using var service = new ClipboardHistoryService(enabled: false, paused: false, dir);
                    service.Import(new[]
                    {
                        new ExchangeClipboardItem
                        {
                            Uuid = firstUuid,
                            Text = "CYRFLP187_ENTRY",
                            CopiedAtUtc = DateTime.UtcNow.AddMinutes(-1),
                            SourceApp = "notepad",
                        },
                        new ExchangeClipboardItem
                        {
                            Uuid = secondUuid,
                            Text = "SECOND_ENTRY",
                            CopiedAtUtc = DateTime.UtcNow.AddMinutes(-2),
                            SourceApp = "notepad",
                        },
                    });

                    using var view = ClipboardHistorySearchWindowView.CreateHeadlessForTest(service, "English");
                    CyrFlipKitHost host = KitBootstrap.Ensure(language: "English");
                    var spec = new WindowSpec(
                        "clipboard-history-search-window",
                        () => "Search history",
                        () => NavTree.Single(new PageNode("clipboard-history-search", "Search history", AppGlyphs.Search)
                        {
                            Content = view.BuildPage,
                        }))
                    {
                        Kind = WindowKind.SinglePage,
                    };
                    var window = new KitWindow(spec, host)
                    {
                        ShowInTaskbar = false,
                        ShowActivated = false,
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = -30000,
                        Top = -30000,
                    };
                    try
                    {
                        window.Show();
                        KitBootstrap.FlushRender();
                        window.UpdateLayout();

                        KitList kitList = FindVisualChildren<KitList>(window).Single();
                        ListBox listBox = FindVisualChildren<ListBox>(kitList).Single();
                        Button? headerButton = FindVisualChildren<Button>(kitList)
                            .FirstOrDefault(b => AutomationProperties.GetAutomationId(b)?.StartsWith("header:", StringComparison.Ordinal) == true);
                        Button? closeButton = FindVisualChildren<Button>(window)
                            .FirstOrDefault(b => string.Equals(AutomationProperties.GetAutomationId(b), "close", StringComparison.Ordinal));

                        Assert.Empty(kitList.Selection.Keys);

                        Assert.True(ToolWindowHostBridge.FocusSearchResultRow(kitList, firstUuid));
                        KitBootstrap.FlushRender();
                        window.UpdateLayout();

                        Assert.Equal(new[] { firstUuid }, kitList.Selection.Keys);
                        Assert.Equal(firstUuid, kitList.Selection.CursorKey);

                        IInputElement? focused = FocusManager.GetFocusedElement(window);
                        var focusedItem = Assert.IsAssignableFrom<ListBoxItem>(focused);
                        Assert.Equal(firstUuid, AutomationProperties.GetAutomationId(focusedItem));

                        Assert.True(ToolWindowHostBridge.IsFocusInsideListBody(focusedItem, kitList, listBox));
                        if (headerButton != null)
                            Assert.False(ToolWindowHostBridge.IsFocusInsideListBody(headerButton, kitList, listBox));
                        if (closeButton != null)
                            Assert.False(ToolWindowHostBridge.IsFocusInsideListBody(closeButton, kitList, listBox));
                    }
                    finally
                    {
                        window.Close();
                    }
                }
                finally
                {
                    try { Directory.Delete(dir, recursive: true); } catch { }
                }
            });
        }

        [Fact]
        public void SearchEnter_and_focus_sync_resolve_focused_row_without_overwriting_existing_selection()
        {
            ModernTestHelpers.RunOnSta(() =>
            {
                string dir = Path.Combine(Path.GetTempPath(), "CyrFlipModernHistSync-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                try
                {
                    string firstUuid = ClipboardHistoryService.Hash("CYRFLP187_ENTRY");
                    string secondUuid = ClipboardHistoryService.Hash("SECOND_ENTRY");
                    using var service = new ClipboardHistoryService(enabled: false, paused: false, dir);
                    service.Import(new[]
                    {
                        new ExchangeClipboardItem
                        {
                            Uuid = firstUuid,
                            Text = "CYRFLP187_ENTRY",
                            CopiedAtUtc = DateTime.UtcNow.AddMinutes(-1),
                            SourceApp = "notepad",
                        },
                        new ExchangeClipboardItem
                        {
                            Uuid = secondUuid,
                            Text = "SECOND_ENTRY",
                            CopiedAtUtc = DateTime.UtcNow.AddMinutes(-2),
                            SourceApp = "notepad",
                        },
                    });

                    using var view = ClipboardHistorySearchWindowView.CreateHeadlessForTest(service, "English");
                    CyrFlipKitHost host = KitBootstrap.Ensure(language: "English");
                    var spec = new WindowSpec(
                        "clipboard-history-search-window",
                        () => "Search history",
                        () => NavTree.Single(new PageNode("clipboard-history-search", "Search history", AppGlyphs.Search)
                        {
                            Content = view.BuildPage,
                        }))
                    {
                        Kind = WindowKind.SinglePage,
                    };
                    var window = new KitWindow(spec, host)
                    {
                        ShowInTaskbar = false,
                        ShowActivated = false,
                        WindowStartupLocation = WindowStartupLocation.Manual,
                        Left = -30000,
                        Top = -30000,
                    };
                    try
                    {
                        window.Show();
                        KitBootstrap.FlushRender();
                        window.UpdateLayout();

                        KitList kitList = FindVisualChildren<KitList>(window).Single();
                        ListBox listBox = FindVisualChildren<ListBox>(kitList).Single();
                        var firstRowContainer = Assert.IsAssignableFrom<ListBoxItem>(listBox.ItemContainerGenerator.ContainerFromIndex(0));

                        Assert.Empty(kitList.Selection.Keys);
                        Assert.Null(kitList.Selection.CursorKey);
                        Assert.Equal(firstUuid, ToolWindowHostBridge.TryGetFocusedListRowKey(firstRowContainer, listBox));
                        Assert.Equal(
                            firstUuid,
                            ToolWindowHostBridge.ResolveSearchEnterKey(kitList, listBox, firstRowContainer, ModifierKeys.None, () => firstUuid));

                        Assert.True(ToolWindowHostBridge.SyncFocusedListItemSelection(kitList, firstRowContainer));
                        Assert.Equal(new[] { firstUuid }, kitList.Selection.Keys);
                        Assert.Equal(firstUuid, kitList.Selection.CursorKey);

                        kitList.Selection.Clear();
                        Assert.Empty(kitList.Selection.Keys);
                        Assert.Equal(
                            firstUuid,
                            ToolWindowHostBridge.ResolveSearchEnterKey(kitList, listBox, firstRowContainer, ModifierKeys.None, () => secondUuid));

                        kitList.Selection.Select(new[] { secondUuid });
                        Assert.False(ToolWindowHostBridge.SyncFocusedListItemSelection(kitList, firstRowContainer));
                        Assert.Equal(new[] { secondUuid }, kitList.Selection.Keys);
                        Assert.Equal(
                            secondUuid,
                            ToolWindowHostBridge.ResolveSearchEnterKey(kitList, listBox, firstRowContainer, ModifierKeys.None, () => firstUuid));
                    }
                    finally
                    {
                        window.Close();
                    }
                }
                finally
                {
                    try { Directory.Delete(dir, recursive: true); } catch { }
                }
            });
        }

        private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
        {
            var queue = new Queue<DependencyObject>();
            queue.Enqueue(root);
            while (queue.Count > 0)
            {
                DependencyObject current = queue.Dequeue();
                int count = VisualTreeHelper.GetChildrenCount(current);
                for (int i = 0; i < count; i++)
                {
                    DependencyObject child = VisualTreeHelper.GetChild(current, i);
                    if (child is T typed) yield return typed;
                    queue.Enqueue(child);
                }
            }
        }
    }
}
