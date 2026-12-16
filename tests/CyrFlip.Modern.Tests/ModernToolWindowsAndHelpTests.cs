using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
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
        public void TrayMenuBuilderRespectsOptionalModuleVisibility()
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
                HotkeysOverviewText = "Hotkeys",
                HelpText = "Help",
                SettingsText = "Settings...",
                ExitText = "Exit",
            };
            IReadOnlyList<KitCommand> offCmds = TrayMenuBuilder.BuildCommands(offSnap, new TrayMenuActions());
            Assert.DoesNotContain(offCmds, c => c.Id == "tray.quicknotes");
            Assert.DoesNotContain(offCmds, c => c.Id == "tray.launcher");
            Assert.DoesNotContain(offCmds, c => c.Id == "tray.trafficlight");
            Assert.Contains(offCmds, c => c.Id == "tray.settings");
            Assert.Contains(offCmds, c => c.Id == "tray.exit");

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
            KitCommand launcher = Assert.Single(onCmds, c => c.Id == "tray.launcher");
            Assert.NotNull(launcher.Submenu);
            Assert.Equal(2, launcher.Submenu!().Length);
            Assert.Contains(onCmds, c => c.Id == "tray.quicknotes");
        }

        [Fact]
        public void RemoteControl015ManifestAndOnboardingHold()
        {
            AppCommandManifest manifest = AppCommandManifest.Shipped;
            Assert.Equal("1.18", manifest.CliVersion);
            AppCommandSpec? exchangeStatus = manifest.Find("exchange status");
            Assert.NotNull(exchangeStatus);
            Assert.Equal("safe", exchangeStatus!.Risk);
            Assert.Equal(RemoteControl.ConfirmGrant, exchangeStatus.RemoteConfirm);

            // Share, resource, broadcast, schedule, and device exec are omitted by CyrFlip.
            foreach (string omitted in new[] { "share list", "broadcast list", "schedule list", "device exec" })
                Assert.Null(manifest.Find(omitted));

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
