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
            Assert.Equal("1.4", manifest.CliVersion);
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
