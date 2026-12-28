using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using CyrFlip.Modern.Host;
using CyrFlip.Modern.Ui;
using Sza.UiKit.Model;
using Xunit;

namespace CyrFlip.Modern.Tests
{
    public class ModernToolWindowsAndHelpTests
    {
        private static readonly string[] ToolWindowNames =
        {
            "CyrFlip.QuickNotesWindow",
            "CyrFlip.ClipboardHistoryWindow",
            "CyrFlip.ClipboardHistorySearchWindow",
            "CyrFlip.SymbolsWindow",
            "CyrFlip.TrafficLightWindow",
            "CyrFlip.TranslationResultWindow",
            "CyrFlip.ExternalControlWindow",
            "CyrFlip.ScreenshotToolbar",
        };

        [Fact]
        public void All8ToolWindowsMatchHelpMapAndEmbedUiKitWebCss()
        {
            Assembly modern = typeof(CyrFlipKitHost).Assembly;
            var mapTypes = ContextHelp.Inventory.surfaces
                .Where(s => !string.IsNullOrEmpty(s.type))
                .ToDictionary(s => s.type, StringComparer.Ordinal);

            foreach (string fullName in ToolWindowNames)
            {
                Assert.NotNull(modern.GetType(fullName, throwOnError: false));
                Assert.True(mapTypes.ContainsKey(fullName), $"Missing help-map.json row for {fullName}");
            }

            Assert.Equal("uk/quick-notes-window.html", ContextHelp.Resolve("quick-notes-window", "Українська"));
            Assert.Equal("en/settings-exchangeserver.html", ContextHelp.Resolve("external-control-window", "English"));

            string[] resources = modern.GetManifestResourceNames();
            Assert.Contains("CyrFlip.help/uikit/tokens.css", resources);
            Assert.Contains("CyrFlip.help/uikit/glyphs.css", resources);
            Assert.Contains("CyrFlip.help/uikit/sza-uikit.css", resources);
        }

        [Fact]
        public void HelpCacheRootUsesDataFolderForPackagedAndUnpackagedPaths()
        {
            const string localAppData = @"C:\Users\a\AppData\Local";
            const string family = "SZA.CyrFlip_fdk7e19xt9z9j";

            Assert.Equal(Path.Combine(DataFolder.Current, "Help"), ContextHelp.DefaultCacheRoot);
            Assert.Equal(@"C:\Users\a\AppData\Local\CyrFlip\Help",
                ContextHelp.DefaultCacheRootFor(packaged: false, localAppData, family));
            Assert.Equal(@"C:\Users\a\AppData\Local\Packages\SZA.CyrFlip_fdk7e19xt9z9j\LocalCache\Local\CyrFlip\Help",
                ContextHelp.DefaultCacheRootFor(packaged: true, localAppData, family));
            Assert.Equal(@"C:\Users\a\AppData\Local\CyrFlip\Help",
                ContextHelp.DefaultCacheRootFor(packaged: true, localAppData, ""));
            Assert.Equal("en/settings-graphics.html", ContextHelp.Resolve("settings.Graphics", "English"));
        }

        /// <summary>
        /// A modeless WPF window on the WinForms loop takes no typed text until the host hooks it up (2026-12-12: no text
        /// box of the 64-bit edition accepted a character). A window made with <c>new KitWindow</c> bypasses the kit's own call.
        /// </summary>
        [Fact]
        public void EveryModelessKitWindowIsHookedUpForTypedText()
        {
            string source = Path.Combine(ModernTestHelpers.RepoRoot(), "src", "CyrFlip.Modern");
            string host = File.ReadAllText(Path.Combine(source, "Host", "CyrFlipKitHost.cs"));
            Assert.Contains("ElementHost.EnableModelessKeyboardInterop(window)", host);

            int created = 0;
            foreach (string file in new[] { "Ui", "Host" }
                .SelectMany(d => Directory.GetFiles(Path.Combine(source, d), "*.cs", SearchOption.AllDirectories)))
            {
                string text = File.ReadAllText(file);
                int windows = text.Split(new[] { "new KitWindow(" }, StringSplitOptions.None).Length - 1;
                int hooked = text.Split(new[] { "host.EnableModelessKeyboard(" }, StringSplitOptions.None).Length - 1;
                Assert.True(windows == hooked, $"{Path.GetFileName(file)}: {windows} KitWindow created, {hooked} hooked up for typed text");
                created += windows;
            }
            Assert.True(created >= 2);
        }

        [Fact]
        public async Task TrayMenuBuilderRespectsOptionalModuleVisibility()
        {
            var offSnap = new TrayMenuSnapshot
            {
                ShowHistoryText = "Show clipboard",
                HistoryEnabledText = "Enable history",
                HistoryPauseText = "Pause",
                CursorText = "Cursor",
                CaretText = "Caret",
                DotModeText = "Dot",
                KeepAwakeText = "Keep awake",
                KeepScreenText = "Keep screen",
                ScreenshotRegionText = "Region",
                ScreenshotFullText = "Full",
                HotkeysEnabledText = "Hotkeys enabled",
                HotkeysEnabled = false,
                HotkeysOverviewText = "Hotkeys",
                HelpText = "Help",
                SettingsText = "Settings...",
                ExitText = "Exit",
            };
            bool toggledHotkeys = false;
            var actions = new TrayMenuActions { ToggleHotkeysEnabled = () => toggledHotkeys = true };
            IReadOnlyList<KitCommand> offCmds = TrayMenuBuilder.BuildCommands(offSnap, actions);
            KitCommand hotkeysEnableOff = Assert.Single(offCmds, c => c.Id == "tray.hotkeys.enable");
            Assert.Equal("Hotkeys enabled", hotkeysEnableOff.Caption);
            Assert.NotNull(hotkeysEnableOff.Checked);
            Assert.False(hotkeysEnableOff.Checked!());
            await hotkeysEnableOff.Run(new Sza.UiKit.Model.CommandContext(null!, null!, null!));
            Assert.True(toggledHotkeys);
            Assert.DoesNotContain(offCmds, c => c.Id == "tray.history.show");
            Assert.Contains(offCmds, c => c.Id == "tray.history.enable");
            Assert.DoesNotContain(offCmds, c => c.Id == "tray.quicknotes");
            Assert.DoesNotContain(offCmds, c => c.Id == "tray.launcher");
            Assert.DoesNotContain(offCmds, c => c.Id == "tray.trafficlight");
            Assert.Contains(offCmds, c => c.Id == "tray.settings");
            Assert.Contains(offCmds, c => c.Id == "tray.exit");

            offSnap.HotkeysEnabled = true;
            offSnap.HistoryEnabled = true;
            offSnap.HistoryShortcut = "Ctrl+Shift+F10";
            offSnap.QuickNotesVisible = true;
            offSnap.QuickNotesText = "Quick notes";
            offSnap.LauncherVisible = true;
            offSnap.LauncherTitle = "Quick launch";
            offSnap.ManageScenariosText = "Manage...";
            offSnap.LauncherScenarios = new[]
            {
                new TrayMenuScenarioSnapshot { Name = "Calc", Shortcut = "Ctrl+Alt+1", Scenario = new LauncherScenario { Name = "Calc" } },
            };
            IReadOnlyList<KitCommand> onCmds = TrayMenuBuilder.BuildCommands(offSnap, new TrayMenuActions());
            KitCommand hotkeysEnableOn = Assert.Single(onCmds, c => c.Id == "tray.hotkeys.enable");
            Assert.True(hotkeysEnableOn.Checked!());
            KitCommand showHistory = Assert.Single(onCmds, c => c.Id == "tray.history.show");
            Assert.Equal("Ctrl+Shift+F10", showHistory.Shortcut);
            KitCommand launcher = Assert.Single(onCmds, c => c.Id == "tray.launcher");
            Assert.NotNull(launcher.Submenu);
            KitCommand[] launcherItems = launcher.Submenu!();
            Assert.Equal(2, launcherItems.Length);
            Assert.Equal("Ctrl+Alt+1", launcherItems[0].Shortcut);
            Assert.Contains(onCmds, c => c.Id == "tray.quicknotes");
        }

        [Fact]
        public void TrayMenuFoldsGroupsUntilItFitsTheWorkArea()
        {
            var snap = new TrayMenuSnapshot
            {
                HistoryEnabled = true,
                LauncherVisible = true,
                TranslateVisible = true,
                QuickNotesVisible = true,
                SymbolsVisible = true,
                TrafficLightVisible = true,
                ExchangeVisible = true,
                ExchangeCancelVisible = true,
                ScheduledVisible = true,
                KeepAwakeTimerActive = true,
            };
            var actions = new TrayMenuActions();
            Assert.DoesNotContain(TrayMenuBuilder.BuildCommands(snap, actions), c => c.Id.StartsWith("tray.group."));

            snap.MaxMenuHeight = 492; // 1080p at 200%: a 984 px work area
            IReadOnlyList<KitCommand> fitted = TrayMenuBuilder.BuildCommands(snap, actions);
            Assert.True(TrayMenuBuilder.EstimateHeight(fitted) <= snap.MaxMenuHeight);
            foreach (string id in new[] { "tray.help", "tray.settings", "tray.exit" })
                Assert.Contains(fitted, c => c.Id == id);
            KitCommand keepAwake = Assert.Single(fitted, c => c.Id == "tray.group.keepawake");
            Assert.Contains(keepAwake.Submenu!(), c => c.Id == "tray.keepawake.timed.30m");
            Assert.DoesNotContain(keepAwake.Submenu!(), c => c.Submenu != null);
        }

        [Fact]
        public void RemoteControl015ManifestAndOnboardingHold()
        {
            AppCommandManifest manifest = AppCommandManifest.Shipped;
            Assert.Equal("1.27", manifest.CliVersion);
            AppCommandSpec? exchangeStatus = manifest.Find("exchange status");
            Assert.NotNull(exchangeStatus);
            Assert.Equal("safe", exchangeStatus!.Risk);
            Assert.Equal(RemoteControl.ConfirmGrant, exchangeStatus.RemoteConfirm);

            // Share, resource, broadcast, and device exec are omitted by CyrFlip.
            foreach (string omitted in new[] { "share list", "broadcast list", "device exec" })
                Assert.Null(manifest.Find(omitted));
            // The schedule verbs are local commands (1.19); no other device may ask for them by this name.
            Assert.True(string.IsNullOrEmpty(manifest.Find("schedule list")!.RemoteConfirm));

            foreach (string peerVerb in new[]
            {
                "exchange status", "share list", "resource list", "share add", "share remove",
                "broadcast list", "broadcast stop", "schedule list", "schedule history",
                "schedule run", "schedule add", "schedule remove",
            })
            {
                Assert.True(RemoteControlWords.HasSummary(peerVerb), peerVerb);
            }

            var state = new RemoteControlOnboardingState { FirstAsked = true, RefusalOffered = true };
            state.InitialGrantEntries.Add("e1");
            state.SeenEntries.Add("e2");
            state.SeenDevices.Add("e2|d1");
            state.OfferedDevices.Add("e2|d1");
            RemoteControlOnboardingState roundTripped = RemoteControlOnboardingState.Parse(state.Serialize());
            Assert.True(roundTripped.FirstAsked);
            Assert.True(roundTripped.RefusalOffered);
            Assert.Contains("e1", roundTripped.InitialGrantEntries);
            Assert.Contains("e2", roundTripped.SeenEntries);
            Assert.Contains("e2|d1", roundTripped.SeenDevices);
            Assert.Contains("e2|d1", roundTripped.OfferedDevices);
        }

        [Fact]
        public void ExternalControlWindowViewShowsLastSeenForControllerOnlyOfflineDevice()
        {
            long ticks = new DateTime(2026, 12, 11, 17, 7, 0, DateTimeKind.Utc).Ticks;
            var viewModel = new RemoteCommandsView
            {
                Listening = true,
                Entries =
                {
                    new RemoteCommandsEntryView
                    {
                        EntryId = "e1",
                        Label = "alice @ nas.example.org",
                        ServerCommand = true,
                        State = RemoteStreamState.Online,
                        Devices =
                        {
                            new RemoteCommandsDeviceView
                            {
                                DeviceId = "web-1",
                                Name = "Browser",
                                Product = "fms-web",
                                Online = false,
                                LastSeenUtcTicks = ticks,
                                CommandCapable = false,
                            },
                            new RemoteCommandsDeviceView
                            {
                                DeviceId = "win-1",
                                Name = "Desktop",
                                Product = "fms-windows",
                                Online = false,
                                LastSeenUtcTicks = ticks,
                                CommandCapable = true,
                            },
                        },
                    },
                },
                Targets =
                {
                    new RemoteTargetRowView
                    {
                        EntryId = "e1",
                        Label = "alice @ nas.example.org",
                        Device = new RemoteController.RemoteTargetDevice
                        {
                            DeviceId = "win-1",
                            Name = "Desktop",
                            Product = "fms-windows",
                            Online = false,
                            LastSeenUtcTicks = ticks,
                        },
                    },
                },
            };

            var config = new AppConfig { UiLanguage = "English", ExternalControlView = "this" };
            using var view = ExternalControlWindowView.CreateHeadlessForTest(config, "English", () => viewModel);
            SettingsPage page = view.BuildPage();
            SettingGroup t3 = page.Groups.Single(g => g.Id == "t3");
            ChoiceSetting t3Picker = t3.DynamicRows!().OfType<ChoiceSetting>().Single(r => r.Id == "t3-for");
            ChoiceItem[] t3Choices = t3Picker.Choices!();
            ChoiceItem webChoice = t3Choices.Single(c => c.Id.EndsWith("|web-1", StringComparison.Ordinal));
            ChoiceItem winChoice = t3Choices.Single(c => c.Id.EndsWith("|win-1", StringComparison.Ordinal));

            Assert.Equal(new[] { "all-devices", "device.1", "device.2" }, t3Choices.Select(c => c.AutomationId));
            ChoiceTableSetting table = t3.DynamicRows!().OfType<ChoiceTableSetting>().Single();
            ChoiceTableData tableData = table.Read!();
            Assert.Equal("col-command", tableData.CaptionHeadingAutomationId);
            Assert.Equal(new[] { "col-none", "col-ask", "col-always" }, tableData.Columns.Select(c => c.AutomationId));
            Assert.Equal(new[] { "none", "ask", "always" }, tableData.Columns.Select(c => c.Id));
            ChoiceTableGroup safe = tableData.Groups.Single(group => group.Id == "safe");
            ChoiceTableRow basics = safe.Rows.Single(row => row.Id == "row-basics");
            Assert.Equal("cell.class-safe", safe.CellIdPrefix);
            Assert.Equal("row.row-basics", basics.AutomationId);
            Assert.Equal("cell.row-basics", basics.CellIdPrefix);

            Assert.Contains("Last seen ", webChoice.Text);
            Assert.DoesNotContain("Offline since ", webChoice.Text);
            Assert.Contains("Offline since ", winChoice.Text);

            SettingGroup c1 = page.Groups.Single(g => g.Id == "c1");
            ChoiceSetting picker = c1.DynamicRows!().OfType<ChoiceSetting>().Single();
            ChoiceItem[] c1Items = picker.Choices!();
            Assert.Contains("Offline since ", c1Items[0].Text);
            Assert.Equal("device.1", c1Items[0].AutomationId);
            Assert.False(c1Items[0].IsEnabled);
        }

        [Fact]
        public void TranslationPopupColumnFillsTheWindowWithoutCommands()
        {
            ModernTestHelpers.RunOnSta(() =>
            {
                using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
                using var window = new TranslationResultWindow(new AppConfig { UiLanguage = "English" }, "English");

                // No command offered: nothing in the grid is wide enough to stretch the column by itself.
                window.ShowMessage("x", offerSettings: false, offerRetry: false);

                var grid = window.Controls.OfType<System.Windows.Forms.TableLayoutPanel>().Single();
                window.PerformLayout();
                grid.PerformLayout();

                Assert.Equal(grid.ClientSize.Width - grid.Padding.Horizontal, grid.GetColumnWidths().Single());
            });
        }

        [Fact]
        public void TranslationPopupHelpButtonSharesHeaderRowWithoutOuterGutter()
        {
            ModernTestHelpers.RunOnSta(() =>
            {
                using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
                foreach (string language in new[] { "English", "العربية" })
                {
                    using var window = new TranslationResultWindow(new AppConfig { UiLanguage = language }, language);
                    window.CreateControl();
                    ContextHelpUi.Attach(window);

                    var grid = window.Controls.OfType<System.Windows.Forms.TableLayoutPanel>().Single();
                    window.PerformLayout();
                    grid.PerformLayout();

                    Assert.Equal(1, grid.ColumnCount);
                    Assert.Equal(grid.ClientSize.Width - grid.Padding.Horizontal, grid.GetColumnWidths().Single());

                    var headerRow = (System.Windows.Forms.TableLayoutPanel)grid.GetControlFromPosition(0, 0)!;
                    Assert.Equal(2, headerRow.ColumnCount);
                    var helpButton = Assert.IsType<System.Windows.Forms.Button>(headerRow.GetControlFromPosition(1, 0));
                    Assert.Equal("contextHelp", helpButton.Name);
                    Assert.True(helpButton.Width >= 44 && helpButton.Height >= 44);
                    Assert.NotNull(headerRow.GetControlFromPosition(0, 0));

                    var ncActivate = System.Windows.Forms.Message.Create(window.Handle, 0x0086, IntPtr.Zero, IntPtr.Zero);
                    var args = new object[] { ncActivate };
                    typeof(TranslationResultWindow)
                        .GetMethod("WndProc", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly)!
                        .Invoke(window, args);
                    Assert.Equal(new IntPtr(1), ((System.Windows.Forms.Message)args[0]).Result);
                }
            });
        }

        [Fact]
        public void TranslationPopupNamesTextBoxesAndClearsInitialSelection()
        {
            ModernTestHelpers.RunOnSta(() =>
            {
                using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
                var config = new AppConfig { UiLanguage = "English", TranslateShowSource = true };
                using var window = new TranslationResultWindow(config, "English");

                var source = (System.Windows.Forms.TextBox)typeof(TranslationResultWindow)
                    .GetField("_source", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                    .GetValue(window)!;
                var result = (System.Windows.Forms.TextBox)typeof(TranslationResultWindow)
                    .GetField("_result", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                    .GetValue(window)!;

                Assert.Equal("Source", source.AccessibleName);
                Assert.Equal("Result", result.AccessibleName);

                source.Text = "Ghbdtm vbh,\r\nsecond line";
                source.SelectAll();
                window.ShowResult("Hello world,\r\nsecond line", "English", canPaste: true);
                Assert.Equal(0, source.SelectionLength);
                Assert.Equal(0, result.SelectionLength);

                source.SelectAll();
                result.SelectAll();
                window.ShowMessage("Error message", offerSettings: false, offerRetry: false);
                Assert.Equal(0, source.SelectionLength);
                Assert.Equal(0, result.SelectionLength);

                window.ApplyLanguage("Русский");
                Assert.Equal("Источник", source.AccessibleName);
                Assert.Equal("Результат", result.AccessibleName);
            });
        }

        [Fact]
        public void ScreenshotToolbarHelpButtonIsCompactFlatAndVerticallyCentered()
        {
            ModernTestHelpers.RunOnSta(() =>
            {
                using var toolbar = new ScreenshotToolbar(AnnotationTool.Rectangle, System.Drawing.Color.Red, s => s);
                var row = Assert.IsType<System.Windows.Forms.FlowLayoutPanel>(toolbar.Controls[0]);
                row.PerformLayout();

                System.Windows.Forms.Button help = Assert.Single(
                    row.Controls.OfType<System.Windows.Forms.Button>(),
                    b => b.Name == "contextHelp");
                System.Windows.Forms.Button ok = row.Controls.OfType<System.Windows.Forms.Button>()
                    .Single(b => b.Text == "OK");

                Assert.Equal(System.Windows.Forms.FlatStyle.Flat, help.FlatStyle);
                Assert.False(help.UseVisualStyleBackColor);
                Assert.Equal(ThemePalette.Light.Border, help.FlatAppearance.BorderColor);
                Assert.Equal(ok.Margin.Top, help.Margin.Top);
                Assert.Equal(ok.Margin.Bottom, help.Margin.Bottom);

                int expectedEdge = Math.Max(26, ok.PreferredSize.Height);
                Assert.Equal(expectedEdge, help.Height);
                Assert.Equal(expectedEdge, help.Width);
                Assert.True(help.Height <= Math.Max(29, ok.PreferredSize.Height), $"help height {help.Height} exceeded compact button height");

                var midlines = row.Controls.Cast<System.Windows.Forms.Control>()
                    .Select(c => c.Top + c.Height / 2.0)
                    .ToList();
                Assert.True(midlines.Max() - midlines.Min() <= 1.0,
                    $"row midlines spread too wide: min={midlines.Min()}, max={midlines.Max()}");

                toolbar.RaiseUiProfileApplied(new UiMetrics(touch: false, interfaceScale: 1.0, textScale: 1.0));
                row.PerformLayout();
                Assert.Equal(Math.Max(26, ok.PreferredSize.Height), help.Height);

                toolbar.RaiseUiProfileApplied(new UiMetrics(touch: true, interfaceScale: 1.0, textScale: 1.0));
                row.PerformLayout();
                Assert.Equal(Math.Max(48, ok.PreferredSize.Height), help.Height);
            });
        }

        [UiSweepFact]
        public void ToolWindowsConstructOffscreen()
        {
            ModernTestHelpers.RunOnSta(() =>
            {
                using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
                string tempDir = Path.Combine(Path.GetTempPath(), "CyrFlipModernToolSweep-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDir);
                try
                {
                    var config = new AppConfig { UiLanguage = "English" };
                    using var history = new ClipboardHistoryService(enabled: false, paused: false, tempDir);
                    using var notes = new QuickNotesService(new QuickNotesStore(Path.Combine(tempDir, "notes.log")), loadNow: false);

                    using var historyWin = new ClipboardHistoryWindow(history, config, () => { });
                    using var searchWin = new ClipboardHistorySearchWindow(history, "English");
                    using var notesWin = new QuickNotesWindow(notes, config, () => { }, () => { });
                    using var symbolsWin = new SymbolsWindow(config, "English", (_, _) => { });
                    using var translateWin = new TranslationResultWindow(config, "English");
                    using var externalWin = new ExternalControlWindow(config, "English", () => new RemoteCommandsView());
                    using var trafficWin = new TrafficLightWindow(config, new TrafficLightBoardActions(), "English");
                    using var toolbar = new ScreenshotToolbar(AnnotationTool.Rectangle, System.Drawing.Color.Red, s => s);

                    Assert.False(historyWin.IsDisposed);
                    Assert.False(searchWin.IsDisposed);
                    Assert.False(notesWin.IsDisposed);
                    Assert.False(symbolsWin.IsDisposed);
                    Assert.False(translateWin.IsDisposed);
                    Assert.False(externalWin.IsDisposed);
                    Assert.False(trafficWin.IsDisposed);
                    Assert.NotNull(toolbar);
                }
                finally
                {
                    try { Directory.Delete(tempDir, recursive: true); } catch { }
                }
            });
        }
    }
}
