#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Sza.UiKit.Model;

namespace CyrFlip.Modern.Ui
{
    internal sealed class TrayMenuScenarioSnapshot
    {
        public string Name { get; set; } = "";
        public string? Shortcut { get; set; }
        public LauncherScenario Scenario { get; set; } = null!;
    }

    internal sealed class TrayMenuSnapshot
    {
        public string ShowHistoryText { get; set; } = "";
        public string? HistoryShortcut { get; set; }
        public string HistoryEnabledText { get; set; } = "";
        public bool HistoryEnabled { get; set; }
        public string HistoryPauseText { get; set; } = "";
        public bool HistoryPaused { get; set; }

        public string CursorText { get; set; } = "";
        public bool CursorEnabled { get; set; }
        public string CaretText { get; set; } = "";
        public bool CaretEnabled { get; set; }
        public string DotModeText { get; set; } = "";
        public bool DotModeEnabled { get; set; }

        public string KeepAwakeText { get; set; } = "";
        public bool KeepSystemAwake { get; set; }
        public string KeepScreenText { get; set; } = "";
        public bool KeepScreenOn { get; set; }
        public string KeepAwakeTimedTitle { get; set; } = "";
        public string KeepAwake30MinText { get; set; } = "";
        public string KeepAwake1HourText { get; set; } = "";
        public string KeepAwake2HoursText { get; set; } = "";
        public string KeepAwakeCustomText { get; set; } = "";
        public bool KeepAwakeTimerActive { get; set; }
        public string KeepAwakeTimerStatusText { get; set; } = "";
        public string KeepAwakeStopTimerText { get; set; } = "";

        public bool LauncherVisible { get; set; }
        public string LauncherTitle { get; set; } = "";
        public IReadOnlyList<TrayMenuScenarioSnapshot> LauncherScenarios { get; set; } = Array.Empty<TrayMenuScenarioSnapshot>();
        public string ManageScenariosText { get; set; } = "";
        public string? ImportOneClickText { get; set; }

        public bool TranslateVisible { get; set; }
        public string TranslateText { get; set; } = "";

        public bool QuickNotesVisible { get; set; }
        public string QuickNotesText { get; set; } = "";
        public string? QuickNotesShortcut { get; set; }

        public bool SymbolsVisible { get; set; }
        public string SymbolsText { get; set; } = "";
        public string? SymbolsShortcut { get; set; }

        public bool TrafficLightVisible { get; set; }
        public string TrafficLightText { get; set; } = "";
        public string? TrafficLightShortcut { get; set; }

        public bool ExchangeVisible { get; set; }
        public string ExchangeSendText { get; set; } = "";
        public string? ExchangeSendShortcut { get; set; }
        public string ExchangeGetText { get; set; } = "";
        public string? ExchangeGetShortcut { get; set; }
        public bool ExchangeCancelVisible { get; set; }
        public string ExchangeCancelText { get; set; } = "";

        public bool ScheduledVisible { get; set; }
        public string ScheduledManagerText { get; set; } = "";
        public string? ScheduledManagerShortcut { get; set; }
        public string ScheduledJournalText { get; set; } = "";

        public string ScreenshotRegionText { get; set; } = "";
        public string? ScreenshotRegionShortcut { get; set; }
        public string ScreenshotFullText { get; set; } = "";
        public string? ScreenshotFullShortcut { get; set; }

        public string HotkeysEnabledText { get; set; } = "";
        public bool HotkeysEnabled { get; set; }
        public string HotkeysOverviewText { get; set; } = "";
        public string HelpText { get; set; } = "";
        public string SettingsText { get; set; } = "";
        public string ExitText { get; set; } = "";

        /// <summary>Height the root menu may take, in DIP; 0 means no limit (CYRFLP-0504).</summary>
        public double MaxMenuHeight { get; set; }
        public string IndicatorsGroupText { get; set; } = "";
        public string KeepAwakeGroupText { get; set; } = "";
        public string ScreenshotsGroupText { get; set; } = "";
    }

    internal sealed class TrayMenuActions
    {
        public Action ToggleHistoryWindow { get; set; } = () => { };
        public Action ToggleHistoryEnabled { get; set; } = () => { };
        public Action ToggleHistoryPause { get; set; } = () => { };
        public Action ToggleCursor { get; set; } = () => { };
        public Action ToggleCaret { get; set; } = () => { };
        public Action ToggleDotMode { get; set; } = () => { };
        public Action ToggleKeepAwake { get; set; } = () => { };
        public Action ToggleKeepScreen { get; set; } = () => { };
        public Action<int> StartKeepAwakeTimer { get; set; } = _ => { };
        public Action ShowKeepAwakeCustomDialog { get; set; } = () => { };
        public Action StopKeepAwakeTimer { get; set; } = () => { };
        public Action<LauncherScenario> RunScenario { get; set; } = _ => { };
        public Action OpenSettings { get; set; } = () => { };
        public Action? ImportOneClick { get; set; }
        public Action TranslateClipboard { get; set; } = () => { };
        public Action ShowQuickNotes { get; set; } = () => { };
        public Action ToggleSymbols { get; set; } = () => { };
        public Action ShowTrafficLight { get; set; } = () => { };
        public Action ExchangeSend { get; set; } = () => { };
        public Action ExchangeGet { get; set; } = () => { };
        public Action ExchangeCancel { get; set; } = () => { };
        public Action ShowScheduledManager { get; set; } = () => { };
        public Action ShowScheduledJournal { get; set; } = () => { };
        public Action ScreenshotRegion { get; set; } = () => { };
        public Action ScreenshotFull { get; set; } = () => { };
        public Action ToggleHotkeysEnabled { get; set; } = () => { };
        public Action ShowHotkeysPopup { get; set; } = () => { };
        public Action OpenHelp { get; set; } = () => { };
        public Action Exit { get; set; } = () => { };
    }

    /// <summary>
    /// Declarative <see cref="KitCommand"/> tree for <see cref="Sza.UiKit.Shell.KitTrayIcon"/>.
    /// </summary>
    internal static class TrayMenuBuilder
    {
        public static IReadOnlyList<KitCommand> BuildCommands(TrayMenuSnapshot snap, TrayMenuActions actions)
        {
            var list = new List<KitCommand>();
            if (snap.HistoryEnabled)
                list.Add(Cmd("tray.history.show", snap.ShowHistoryText, actions.ToggleHistoryWindow, shortcut: snap.HistoryShortcut));
            list.AddRange(new[]
            {
                Cmd("tray.history.enable", snap.HistoryEnabledText, actions.ToggleHistoryEnabled, isChecked: () => snap.HistoryEnabled),
                Cmd("tray.history.pause", snap.HistoryPauseText, actions.ToggleHistoryPause,
                    isChecked: () => snap.HistoryPaused, canRun: _ => snap.HistoryEnabled),

                Cmd("tray.cursor", snap.CursorText, actions.ToggleCursor, isChecked: () => snap.CursorEnabled, startsGroup: true),
                Cmd("tray.caret", snap.CaretText, actions.ToggleCaret, isChecked: () => snap.CaretEnabled),
                Cmd("tray.dot", snap.DotModeText, actions.ToggleDotMode,
                    isChecked: () => snap.DotModeEnabled, canRun: _ => snap.CaretEnabled),

                Cmd("tray.keepawake", snap.KeepAwakeText, actions.ToggleKeepAwake, isChecked: () => snap.KeepSystemAwake, startsGroup: true),
                Cmd("tray.keepscreen", snap.KeepScreenText, actions.ToggleKeepScreen, isChecked: () => snap.KeepScreenOn),
                new KitCommand("tray.keepawake.timed", snap.KeepAwakeTimedTitle, _ => Task.CompletedTask)
                {
                    Submenu = () => BuildKeepAwakeTimedSubmenu(snap, actions),
                },
            });

            if (snap.KeepAwakeTimerActive)
            {
                list.Add(Cmd("tray.keepawake.status", snap.KeepAwakeTimerStatusText, () => { }, canRun: _ => false));
                list.Add(Cmd("tray.keepawake.stop", snap.KeepAwakeStopTimerText, actions.StopKeepAwakeTimer));
            }

            bool needGroup = true;
            void AddModuleItem(KitCommand cmd)
            {
                cmd.StartsGroup = needGroup;
                needGroup = false;
                list.Add(cmd);
            }

            if (snap.LauncherVisible)
            {
                var launcher = new KitCommand("tray.launcher", snap.LauncherTitle, _ => Task.CompletedTask)
                {
                    Submenu = () => BuildLauncherSubmenu(snap, actions),
                };
                AddModuleItem(launcher);
            }
            if (snap.TranslateVisible)
                AddModuleItem(Cmd("tray.translate", snap.TranslateText, actions.TranslateClipboard));
            if (snap.QuickNotesVisible)
                AddModuleItem(Cmd("tray.quicknotes", snap.QuickNotesText, actions.ShowQuickNotes, shortcut: snap.QuickNotesShortcut));
            if (snap.SymbolsVisible)
                AddModuleItem(Cmd("tray.symbols", snap.SymbolsText, actions.ToggleSymbols, shortcut: snap.SymbolsShortcut));
            if (snap.TrafficLightVisible)
                AddModuleItem(Cmd("tray.trafficlight", snap.TrafficLightText, actions.ShowTrafficLight, shortcut: snap.TrafficLightShortcut));
            if (snap.ExchangeVisible)
            {
                AddModuleItem(Cmd("tray.exchange.send", snap.ExchangeSendText, actions.ExchangeSend, shortcut: snap.ExchangeSendShortcut));
                AddModuleItem(Cmd("tray.exchange.get", snap.ExchangeGetText, actions.ExchangeGet, shortcut: snap.ExchangeGetShortcut));
            }
            if (snap.ExchangeCancelVisible)
                AddModuleItem(Cmd("tray.exchange.cancel", snap.ExchangeCancelText, actions.ExchangeCancel));
            if (snap.ScheduledVisible)
            {
                AddModuleItem(Cmd("tray.scheduled.manager", snap.ScheduledManagerText, actions.ShowScheduledManager, shortcut: snap.ScheduledManagerShortcut));
                AddModuleItem(Cmd("tray.scheduled.journal", snap.ScheduledJournalText, actions.ShowScheduledJournal));
            }

            AddModuleItem(Cmd("tray.screenshot.region", snap.ScreenshotRegionText, actions.ScreenshotRegion, shortcut: snap.ScreenshotRegionShortcut));
            list.Add(Cmd("tray.screenshot.full", snap.ScreenshotFullText, actions.ScreenshotFull, shortcut: snap.ScreenshotFullShortcut));
            list.Add(Cmd("tray.hotkeys.enable", snap.HotkeysEnabledText, actions.ToggleHotkeysEnabled, isChecked: () => snap.HotkeysEnabled));
            list.Add(Cmd("tray.hotkeys", snap.HotkeysOverviewText, actions.ShowHotkeysPopup));
            list.Add(Cmd("tray.help", snap.HelpText, actions.OpenHelp));
            list.Add(Cmd("tray.settings", snap.SettingsText, actions.OpenSettings));
            list.Add(Cmd("tray.exit", snap.ExitText, actions.Exit, startsGroup: true));

            FitHeight(list, snap);
            return list;
        }

        // Estimated kit menu metrics in DIP: a row measured 24 at 200% (rounded up), a separator, the frame.
        private const double RowHeight = 25;
        private const double SeparatorHeight = 2;
        private const double FrameHeight = 8;

        internal static double EstimateHeight(IReadOnlyList<KitCommand> list)
        {
            double height = FrameHeight;
            for (int i = 0; i < list.Count; i++)
                height += RowHeight + (i > 0 && list[i].StartsGroup ? SeparatorHeight : 0);
            return height;
        }

        /// <summary>
        /// The kit menu scrolls past the work area and hides Settings and Exit, so whole groups move into
        /// submenus, one at a time, until the root menu fits (CYRFLP-0504).
        /// </summary>
        private static void FitHeight(List<KitCommand> list, TrayMenuSnapshot snap)
        {
            if (snap.MaxMenuHeight <= 0) return;
            var folds = new (string Id, string Caption, string[] Prefixes)[]
            {
                ("tray.group.keepawake", snap.KeepAwakeGroupText, new[] { "tray.keepawake", "tray.keepscreen" }),
                ("tray.group.indicators", snap.IndicatorsGroupText, new[] { "tray.cursor", "tray.caret", "tray.dot" }),
                ("tray.group.history", snap.HistoryEnabledText, new[] { "tray.history." }),
                ("tray.group.screenshots", snap.ScreenshotsGroupText, new[] { "tray.screenshot." }),
            };
            foreach (var fold in folds)
            {
                if (EstimateHeight(list) <= snap.MaxMenuHeight) return;
                Predicate<KitCommand> member = c => Array.Exists(fold.Prefixes, p => c.Id.StartsWith(p, StringComparison.Ordinal));
                int first = list.FindIndex(member);
                if (first < 0) continue;

                var children = new List<KitCommand>();
                foreach (KitCommand command in list.FindAll(member))
                {
                    // The timed entries join this submenu directly instead of nesting a second one.
                    if (command.Id == "tray.keepawake.timed" && command.Submenu != null)
                    {
                        KitCommand[] timed = command.Submenu();
                        timed[0].StartsGroup = true;
                        children.AddRange(timed);
                    }
                    else children.Add(command);
                }

                bool startsGroup = list[first].StartsGroup;
                list[first].StartsGroup = false;
                KitCommand[] items = children.ToArray();
                var parent = new KitCommand(fold.Id, fold.Caption, _ => Task.CompletedTask)
                {
                    Submenu = () => items,
                };
                parent.StartsGroup = startsGroup;
                list.RemoveAll(member);
                list.Insert(first, parent);
            }
        }

        private static KitCommand[] BuildKeepAwakeTimedSubmenu(TrayMenuSnapshot snap, TrayMenuActions actions)
        {
            return new[]
            {
                Cmd("tray.keepawake.timed.30m", snap.KeepAwake30MinText, () => actions.StartKeepAwakeTimer(30)),
                Cmd("tray.keepawake.timed.1h", snap.KeepAwake1HourText, () => actions.StartKeepAwakeTimer(60)),
                Cmd("tray.keepawake.timed.2h", snap.KeepAwake2HoursText, () => actions.StartKeepAwakeTimer(120)),
                Cmd("tray.keepawake.timed.custom", snap.KeepAwakeCustomText, actions.ShowKeepAwakeCustomDialog, startsGroup: true),
            };
        }

        private static KitCommand[] BuildLauncherSubmenu(TrayMenuSnapshot snap, TrayMenuActions actions)
        {
            var items = new List<KitCommand>();
            for (int i = 0; i < snap.LauncherScenarios.Count; i++)
            {
                TrayMenuScenarioSnapshot entry = snap.LauncherScenarios[i];
                LauncherScenario captured = entry.Scenario;
                items.Add(Cmd("tray.launcher.run." + i, entry.Name, () => actions.RunScenario(captured), shortcut: entry.Shortcut));
            }

            var manage = Cmd("tray.launcher.manage", snap.ManageScenariosText, actions.OpenSettings);
            manage.StartsGroup = snap.LauncherScenarios.Count > 0;
            items.Add(manage);

            if (!string.IsNullOrEmpty(snap.ImportOneClickText) && actions.ImportOneClick != null)
                items.Add(Cmd("tray.launcher.import", snap.ImportOneClickText!, actions.ImportOneClick));

            return items.ToArray();
        }

        private static KitCommand Cmd(
            string id,
            string caption,
            Action action,
            string? shortcut = null,
            Func<bool>? isChecked = null,
            Func<CommandContext, bool>? canRun = null,
            bool startsGroup = false)
        {
            var cmd = new KitCommand(id, caption, _ =>
            {
                action();
                return Task.CompletedTask;
            });
            if (!string.IsNullOrEmpty(shortcut)) cmd.Shortcut = shortcut;
            if (isChecked != null) cmd.Checked = isChecked;
            if (canRun != null) cmd.CanRun = canRun;
            if (startsGroup) cmd.StartsGroup = true;
            return cmd;
        }
    }
}
#endif
