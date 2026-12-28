using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using CyrFlip.Modern.Host;
using CyrFlip.Modern.Ui;
using Sza.UiKit.Controls;
using Sza.UiKit.Model;
using Sza.UiKit.Shell;
using Xunit;

namespace CyrFlip.Modern.Tests
{
    public sealed class ModernLauncherListPolishTests
    {
        private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        [Fact]
        public void LauncherPageHidesDuplicateScenariosHeadingAndCondensesEnableCopy()
        {
            var config = new AppConfig { UiLanguage = "Русский", EnableScenarioLauncher = true };
            var session = new SettingsShellSession(config, _ => { });
            SettingsPage page = new LauncherPage(session).Build();

            SettingGroup enableGroup = page.Groups.Single(g => g.Id == "launcher/enable");
            SettingBase[] enableRows = enableGroup.Rows.ToArray();
            Assert.Equal(2, enableRows.Length);
            Assert.Equal("setting.launcher-enabled", enableRows[0].Id);
            Assert.Equal("launcher.shortcut-note", enableRows[1].Id);

            var master = Assert.IsType<BoolSetting>(enableRows[0]);
            Assert.DoesNotContain("Jump List", master.Description, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("список задач на панели задач", master.Description, StringComparison.Ordinal);

            SettingGroup scenariosGroup = page.Groups.Single(g => g.Id == "launcher/scenarios");
            ListSetting listSetting = scenariosGroup.Rows.OfType<ListSetting>().Single(r => r.Id == "setting.launcher-list");
            Assert.True(listSetting.SearchOnlyCaption);
            Assert.Equal("Сценарии", listSetting.Caption);

            const string descKey = "Adds a scenario submenu to the tray and a taskbar icon (left-click opens the list, right-click opens the taskbar task list). While off, CyrFlip adds no tray entry or taskbar icon; saved scenarios stay on disk.";
            foreach (string lang in Localization.Names)
            {
                Assert.False(string.IsNullOrWhiteSpace(Localization.Translate(lang, descKey)));
                Assert.False(string.IsNullOrWhiteSpace(Localization.Translate(lang, "{0} of {1}")));
            }
            Assert.Equal("1 из 4", Localization.Format("Русский", "{0} of {1}", 1, 4));
            Assert.DoesNotContain("Jump List",
                Localization.Translate("Русский", "The scenario was not found - open CyrFlip to refresh the Jump List."),
                StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void EmptyLauncherListKeepsColumnHeadersVisible()
        {
            ModernTestHelpers.RunOnSta(() =>
            {
                using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
                string tempDir = Path.Combine(Path.GetTempPath(), "cyrflip-test-empty-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDir);
                try
                {
                    var store = new LauncherScenarioStore(tempDir);
                    store.Reload();
                    var config = new AppConfig { UiLanguage = "Русский", EnableScenarioLauncher = true };
                    CyrFlipKitHost host = KitBootstrap.Ensure(config);
                    var session = new SettingsShellSession(config, _ => { }, launcherStore: store);
                    KitWindow window = OpenOffscreenSettingsWindow(session, host);
                    try
                    {
                        window.Navigate(nameof(SettingsPageKey.Launcher), null!);
                        KitBootstrap.FlushRender();
                        window.UpdateLayout();

                        KitList list = FindLauncherList(window);
                        WaitUntilLoaded(list);
                        Assert.Equal("Empty", GetCoreProp(list, "State")?.ToString());

                        var headerHost = typeof(KitList).GetField("_headerHost", AnyInstance)?.GetValue(list) as ContentControl;
                        Assert.NotNull(headerHost);
                        Assert.Equal(Visibility.Visible, headerHost!.Visibility);
                    }
                    finally
                    {
                        window.Close();
                    }
                }
                finally
                {
                    try { Directory.Delete(tempDir, recursive: true); } catch { }
                }
            });
        }

        [Fact]
        public void LauncherListFilterShowsMatchCounterAndClearsOnButtonClick()
        {
            ModernTestHelpers.RunOnSta(() =>
            {
                using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
                string tempDir = Path.Combine(Path.GetTempPath(), "cyrflip-test-filter-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDir);
                try
                {
                    var store = new LauncherScenarioStore(tempDir);
                    store.Reload();
                    foreach (string name in new[] { "Alpha", "Beta", "Gamma", "Delta" })
                        Assert.Null(store.Add(new LauncherScenario { Name = name, Path = "notepad.exe" }));

                    var config = new AppConfig { UiLanguage = "Русский", EnableScenarioLauncher = true };
                    CyrFlipKitHost host = KitBootstrap.Ensure(config);
                    var session = new SettingsShellSession(config, _ => { }, launcherStore: store);
                    KitWindow window = OpenOffscreenSettingsWindow(session, host);
                    try
                    {
                        window.Navigate(nameof(SettingsPageKey.Launcher), null!);
                        KitBootstrap.FlushRender();
                        window.UpdateLayout();

                        KitList list = FindLauncherList(window);
                        WaitUntilLoaded(list);
                        Assert.Equal(4, GetCoreProp(list, "LoadedCount"));

                        TextBlock countText = FindOfType<TextBlock>(list)
                            .Single(tb => tb.Name == LauncherListEnhancements.MatchCountElementName);
                        Button clearButton = FindOfType<Button>(list)
                            .Single(b => b.Name == LauncherListEnhancements.ClearButtonElementName);

                        Assert.Equal(Visibility.Collapsed, countText.Visibility);
                        Assert.Equal(Visibility.Collapsed, clearButton.Visibility);
                        Assert.Equal("Очистить", AutomationProperties.GetName(clearButton));

                        // Apply a filter matching 1 of 4 items.
                        SetFilterText(list, "Beta");
                        KitBootstrap.FlushRender();
                        Assert.Equal(1, GetCoreProp(list, "MatchedCount"));
                        Assert.Equal(Visibility.Visible, countText.Visibility);
                        Assert.Equal("1 из 4", countText.Text);
                        Assert.Equal(Visibility.Visible, clearButton.Visibility);

                        // Filter yielding 0 matches still keeps headers visible and shows "0 из 4".
                        SetFilterText(list, "NoSuchScenario");
                        KitBootstrap.FlushRender();
                        Assert.Equal("NoMatch", GetCoreProp(list, "State")?.ToString());
                        Assert.Equal("0 из 4", countText.Text);
                        var headerHost = typeof(KitList).GetField("_headerHost", AnyInstance)?.GetValue(list) as ContentControl;
                        Assert.NotNull(headerHost);
                        Assert.Equal(Visibility.Visible, headerHost!.Visibility);

                        // Clicking the clear button resets the filter immediately.
                        clearButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        KitBootstrap.FlushRender();
                        Assert.Equal("", GetFilterText(list));
                        Assert.Equal(4, GetCoreProp(list, "MatchedCount"));
                        Assert.Equal(Visibility.Collapsed, countText.Visibility);
                        Assert.Equal(Visibility.Collapsed, clearButton.Visibility);
                    }
                    finally
                    {
                        window.Close();
                    }
                }
                finally
                {
                    try { Directory.Delete(tempDir, recursive: true); } catch { }
                }
            });
        }

        private static KitList FindLauncherList(KitWindow window)
        {
            PropertyInfo? specProp = typeof(KitList).GetProperty("Spec", AnyInstance);
            return FindOfType<KitList>(window)
                .Single(l => string.Equals((specProp?.GetValue(l) as ListSpec)?.Id, LauncherListEnhancements.TargetListId, StringComparison.Ordinal));
        }

        private static object? GetCoreProp(KitList list, string propertyName)
        {
            object? core = typeof(KitList).GetProperty("Core", AnyInstance)?.GetValue(list);
            return core?.GetType().GetProperty(propertyName, AnyInstance)?.GetValue(core);
        }

        private static void WaitUntilLoaded(KitList list)
        {
            for (int i = 0; i < 40; i++)
            {
                KitBootstrap.FlushRender();
                if (!string.Equals(GetCoreProp(list, "State")?.ToString(), "Loading", StringComparison.Ordinal))
                    return;
                System.Threading.Thread.Sleep(15);
            }
        }

        private static void SetFilterText(KitList list, string text)
        {
            object? toolRow = typeof(KitList).GetProperty("ToolRow", AnyInstance)?.GetValue(list);
            Assert.NotNull(toolRow);
            MethodInfo? method = toolRow!.GetType().GetMethod("SetFilterTextForTest", AnyInstance);
            Assert.NotNull(method);
            method!.Invoke(toolRow, new object[] { text });
            MethodInfo? tick = toolRow.GetType().GetMethod("OnFilterTimerTick", AnyInstance);
            tick?.Invoke(toolRow, new object?[] { toolRow, EventArgs.Empty });
        }

        private static string GetFilterText(KitList list)
        {
            object? toolRow = typeof(KitList).GetProperty("ToolRow", AnyInstance)?.GetValue(list);
            return toolRow?.GetType().GetProperty("FilterText", AnyInstance)?.GetValue(toolRow) as string ?? "";
        }

        private static KitWindow OpenOffscreenSettingsWindow(SettingsShellSession session, CyrFlipKitHost host)
        {
            var window = new KitWindow(SettingsShell.Spec(session), host)
            {
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -30000,
                Top = -30000,
            };
            ToolWindowHostBridge.AttachHideGroupRowCounts(window);
            LauncherListEnhancements.Attach(window);
            window.Show();
            return window;
        }

        private static IEnumerable<T> FindOfType<T>(DependencyObject root) where T : DependencyObject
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
