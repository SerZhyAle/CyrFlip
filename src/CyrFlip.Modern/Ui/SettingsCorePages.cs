#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Sza.UiKit.Model;

namespace CyrFlip.Modern.Ui
{
    /// <summary>
    /// The area names a core page reports through <see cref="SettingsShellSession.Commit"/> or
    /// <see cref="SettingsShellSession.Request"/>; slice 5 (CYRFLP-0173) maps each to the context handler the WinForms
    /// window calls for the same control. Ticket CYRFLP-0170.
    /// </summary>
    internal static class SettingsAreas
    {
        // Requests: the value is carried, the config is not edited by the page.
        internal const string Autostart = "autostart";                 // bool  -> SetAutostartFromSettings
        internal const string KeepAwake = "keep-awake";                // bool  -> keep-awake tray item
        internal const string KeepScreen = "keep-screen";              // bool  -> keep-screen tray item
        internal const string KeepAwakeTimerStart = "keep-awake-timer-start"; // (int Minutes, bool KeepScreen) -> BeginKeepAwakeSession
        internal const string KeepAwakeTimerStop = "keep-awake-timer-stop";   // null -> CancelKeepAwakeSession
        internal const string UiLanguage = "ui-language";              // string language name -> SetUiLanguage
        internal const string Transfer = "settings-transfer";          // "export" | "import" | "restore"
        internal const string CaseEnabled = "case-enabled";            // bool  -> SetCaseHotkeyEnabled
        internal const string CaseHotkeyEdit = "case-hotkey-edit";     // null  -> OnSetCaseHotkey
        internal const string TextMenuHotkeyEdit = "text-menu-hotkey-edit";   // null -> OnSetTextMenuHotkey
        internal const string SymbolsHotkeyEdit = "symbols-hotkey-edit";      // null -> OnSetSymbolsHotkey
        internal const string SymbolsOpen = "symbols-open";                   // null -> ToggleSymbols
        internal const string HistoryEnabled = "history-enabled";             // bool -> _historyEnabledItem.Checked
        internal const string HistoryPaused = "history-paused";               // bool -> _historyPauseItem.Checked
        internal const string HistoryStartup = "history-startup";             // bool -> SetHistoryStartup
        internal const string HistoryOpacity = "history-opacity";             // int  -> SetHistoryOpacity
        internal const string HistoryHotkeyEnabled = "history-hotkey-enabled"; // bool -> SetHistoryHotkeyEnabled
        internal const string HistoryHotkeyEdit = "history-hotkey-edit";      // null -> OnSetHistoryHotkey
        internal const string HistorySearch = "history-search";               // null -> ShowHistorySearch
        internal const string HistoryClear = "history-clear";                 // null -> ClearHistory
        internal const string ExchangeFile = "exchange-file";                 // bool isImport -> RunExchange(owner, isImport)
        internal const string QuickNotesHotkeyEdit = "quick-notes-hotkey-edit"; // null -> OnSetQuickNotesHotkey
        internal const string QuickNotesOpen = "quick-notes-open";            // null -> ShowQuickNotes(startNew: false)
        internal const string QuickNotesClear = "quick-notes-clear";          // null -> ClearQuickNotes
        internal const string QuickNotesSyncNow = "quick-notes-sync-now";     // null -> StartNotesSync
        internal const string TranslateBackgroundNotice = "translate-background-notice"; // string -> ShowInfoBalloon(6000, text)
        internal const string ScreenshotHotkeyEdit = "screenshot-hotkey-edit"; // null -> OnSetScreenshotHotkey
        internal const string ScreenshotFullHotkeyEdit = "screenshot-full-hotkey-edit"; // null -> OnSetScreenshotFullHotkey
        internal const string ScreenshotAnnotateAreaHotkeyEdit = "screenshot-annotate-area-hotkey-edit"; // null -> OnSetScreenshotAnnotateAreaHotkey
        internal const string ScreenshotFullAnnotateHotkeyEdit = "screenshot-full-annotate-hotkey-edit"; // null -> OnSetScreenshotFullAnnotateHotkey
        internal const string ScreenshotFolderHotkeyEdit = "screenshot-folder-hotkey-edit"; // null -> OnSetScreenshotFolderHotkey
        internal const string ScreenshotFolderOpen = "screenshot-folder-open"; // null -> OpenScreenshotFolder
        internal const string ScreenshotCaptureRegion = "screenshot-capture-region"; // null -> StartRegionCaptureDeferred
        internal const string ScreenshotCaptureFull = "screenshot-capture-full"; // null -> StartFullCaptureDeferred
        internal const string ScreenshotAnnotateRegion = "screenshot-annotate-region"; // null -> StartRegionCaptureDeferred(annotate: true)
        internal const string ScreenshotAnnotateFull = "screenshot-annotate-full"; // null -> StartFullCaptureDeferred(annotate: true)
        internal const string LauncherEnabled = "launcher-enabled";           // bool -> SetLauncherEnabled
        internal const string LauncherScenarios = "launcher-scenarios";       // null -> RefreshLauncherSurfaces + _backup?.NotifyChanged()
        internal const string TrafficLightHotkeyEdit = "traffic-light-hotkey-edit"; // null -> OnSetTrafficLightHotkey
        internal const string TrafficLightTargets = "traffic-light-targets";  // null -> OnTrafficLightTargetsChanged
        internal const string TrafficLightResult = "traffic-light-result";    // null -> ShowTrafficLightResult
        internal const string TrafficLightOpen = "traffic-light-open";        // null -> ShowTrafficLight(takeFocus: true)
        internal const string TrafficLightCheckAll = "traffic-light-check-all"; // null -> _trafficScheduler?.RequestAll()
        internal const string TrafficLightHistory = "traffic-light-history";  // string ("open"|"folder"|"clear") -> OnTrafficLightHistoryRequested
        internal const string ExchangeSendHotkeyEdit = "exchange-send-hotkey-edit"; // null -> OnSetExchangeSendHotkey
        internal const string ExchangeGetHotkeyEdit = "exchange-get-hotkey-edit"; // null -> OnSetExchangeGetHotkey
        internal const string ScheduledHotkeyEdit = "scheduled-hotkey-edit"; // null -> OnSetScheduledHotkey
        internal const string ScheduledManagerOpen = "scheduled-manager-open"; // null -> ShowScheduledManager
        internal const string ScheduledJournalOpen = "scheduled-journal-open"; // null -> ShowScheduledJournal
        internal const string ScheduledRemoteOpen = "scheduled-remote-open";   // null -> ShowScheduledRemote
        internal const string ScheduledServiceState = "scheduled-service-state"; // null -> RefreshSettingsState (any thread)
        internal const string ExchangeFolderOpen = "exchange-folder-open";    // null -> ExchangeClipboardFolderOpenRequested
        internal const string SettingsStandard = "settings-standard";         // (ExchangeAccountEntry Entry, bool Save, IReadOnlyList<string> Groups) -> RunSettingsStandard
        internal const string RemoteCommandsListen = "remote-commands-listen"; // bool -> SetRemoteListening(on, fromSettings: true)
        internal const string RemoteAccessMode = "remote-access-mode"; // string -> SetRemoteAccessMode(mode)
        internal const string ExchangeAccountSignedIn = "exchange-account-signed-in"; // ExchangeAccountEntry -> OnExchangeAccountSignedIn
        internal const string ExternalControlOpen = "external-control-open";  // null -> ShowExternalControl
        internal const string HotkeysEnabled = "hotkeys-enabled";             // bool -> SetHotkeysEnabled
        internal const string DeferRdp = "defer-rdp";                         // bool -> SetDeferToRemoteDesktop
        internal const string ChordsEdited = "chords-edited";                 // null -> OnChordsEdited
        internal const string Welcome = "welcome";                            // null -> Defer(ShowWelcome)
        internal const string DiagnoseCaret = "diagnose-caret";               // null -> OnDiagnoseCaret

        // Queries: live state/counts or context actions returning a value.
        internal const string HistoryCount = "history-count";                 // null -> int? _getHistoryCount?.Invoke()
        internal const string QuickNotesCount = "quick-notes-count";          // null -> int? _getQuickNotesCount?.Invoke()
        internal const string QuickNotesExport = "quick-notes-export";        // (string Path, bool IncludeMetadata) -> string
        internal const string QuickNotesSyncStatus = "quick-notes-sync-status"; // null -> string? NotesSyncStatusText?.Invoke()
        internal const string LauncherStore = "launcher-store";               // null -> LauncherScenarioStore? _launcherStore
        internal const string TrafficLightSnapshot = "traffic-light-snapshot"; // null -> List<TrafficLightTile>
        internal const string TrafficLightCheck = "traffic-light-check";      // null -> Func<TrafficLightTarget, CancellationToken, Task<ProbeOutcome>>

        // Commits: the page wrote the config value; the context saves and refreshes the area.
        internal const string Cursor = "cursor";                       // EnableCursorChange
        internal const string Caret = "caret";                         // EnableCaretOverlay
        internal const string Dot = "dot";                             // CaretDotMode
        internal const string MarkerSize = "marker-size";              // CursorSize
        internal const string LanguageSwitch = "language-switch";      // EnableLanguageSwitch
        internal const string CapsAfter = "caps-after";                // FlipCapsLockAfter
        internal const string ConvertSymbols = "convert-symbols";      // ConvertSymbols
        internal const string LastWordFallback = "last-word-fallback"; // FixLastWordWhenNoSelection
        internal const string HistoryDirectPaste = "history-direct-paste"; // ClipboardHistoryDirectPaste
        internal const string Conversions = "conversion-profiles";     // LayoutConversionProfiles
        internal const string ExternalCommands = "external-commands";  // EnableExternalCommands
        internal const string SettingsBackup = "settings-backup";      // SettingsBackupEnabled
        internal const string Theme = "theme";                         // Theme (applied by the page)
        internal const string UiProfile = "ui-profile";                // UiInputProfile, UiInterfaceScale, UiTextScale
        internal const string SystemState = "system-backups";          // InputLayoutsBackup, LanguageHotkeysBackup, InputMethodOverrideWritten
        internal const string TextMenu = "text-menu";                  // EnableContextMenu, ContextMenuChord, EnableTextMenuHotkey
        internal const string Symbols = "symbols";                     // EnableSymbols, EnableSymbolsHotkey, SymbolsHideTypable
        internal const string Translate = "translate";                 // EnableTranslate, TranslateEndpoint, TranslateModel, TranslateAutoStartServer, TranslateKeepAliveMinutes, TranslateTimeoutSeconds, TranslateProfiles, TranslateCopyResult, TranslatePasteResult, TranslateShowSource, TranslateWindowTimeout
        internal const string QuickNotes = "quick-notes";              // EnableQuickNotes, EnableQuickNotesHotkey, QuickNotesWordWrap, QuickNotesLineNumbers, QuickNotesSync, QuickNotesSyncEntry
        internal const string Graphics = "graphics";                   // EnableScreenshotHotkey, ScreenshotSaveEnabled, ScreenshotFolder, EnableScreenshotFolderHotkey, EnableScreenshotFullHotkey, EnableScreenshotAnnotate, EnableScreenshotAnnotateAreaHotkey, EnableScreenshotFullAnnotateHotkey
        internal const string Scheduled = "scheduled";                 // ScheduledWorkerEnabled, EnableScheduledManagerHotkey (CYRFLP-0254)
        internal const string TrafficLight = "traffic-light";          // EnableTrafficLight, EnableTrafficLightHotkey, TrafficLightShowAtStart, TrafficLightPinned, TrafficLightTileSize, TrafficLightColumns, TrafficLightWindowTransparency, TrafficLightTargets
        internal const string ExchangeClipboard = "exchange-clipboard"; // EnableExchangeClipboard, ExchangeClipboardAccounts, EnableExchangeClipboardSendHotkey, EnableExchangeClipboardGetHotkey, ExchangeClipboardReceivedFolder
    }

    /// <summary>
    /// The four core settings pages on the kit shell (Stage D2b slice 2, CYRFLP-0170): General, Indicators,
    /// "Windows languages" and "Text correction", ported row for row from the WinForms <c>SettingsForm</c>. Captions
    /// are the WinForms English source strings, so <see cref="Localization"/> gives the same 13-language text.
    /// </summary>
    internal static class SettingsCorePages
    {
        private static bool _registered;

        internal static void EnsureRegistered()
        {
            if (_registered) return;
            _registered = true;
            SettingsShell.Register(SettingsPageKey.General, General);
            SettingsShell.Register(SettingsPageKey.Indicators, Indicators);
            SettingsShell.Register(SettingsPageKey.WindowsLanguages, s => new WindowsLanguagesPage(s).Build());
            SettingsShell.Register(SettingsPageKey.Conversions, s => new ConversionsPage(s).Build());
        }

        internal static InfoSetting Note(SettingsShellSession s, string id, string english, Tone tone = Tone.Neutral)
            => new InfoSetting(id, "") { Value = () => s.T(english), Tone = () => tone };

        internal static ActionSetting Button(SettingsShellSession s, string id, string caption, string glyph, string description,
            Func<CommandContext, Task> run, Func<bool>? canRun = null)
            => new ActionSetting(id, "")
            {
                Description = s.T(description),
                Commands = new[]
                {
                    new KitCommand(id, s.T(caption), run) { Glyph = glyph, CanRun = canRun == null ? null! : _ => canRun() },
                },
            };

        internal static void Warn(SettingsShellSession s, IntPtr owner, string message)
            => ConfirmDialogSpec.Show(owner, s.Config.UiLanguage, message, 0, 48, false);

        internal static bool Fail(SettingsShellSession s, IntPtr owner, string message, bool canRetry)
            => ConfirmDialogSpec.ShowFailure(owner, s.Config.UiLanguage, message, canRetry, OpenLogFolder) == "retry";

        internal static bool Ask(SettingsShellSession s, IntPtr owner, string message, bool danger, int icon = 48)
            => ConfirmDialogSpec.Show(owner, s.Config.UiLanguage, message, 4, icon, danger) == "yes";

        private static void OpenLogFolder()
        {
            try { using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + System.IO.Path.GetDirectoryName(DiagnosticLog.Path("settings-file.log")) + "\"") { UseShellExecute = true })) { } }
            catch { /* the shell refused: nothing this button can do */ }
        }

        private static async Task AddToDefenderExclusionsAsync(SettingsShellSession s, IntPtr owner)
        {
            IReadOnlyList<string> paths = DefenderExclusion.CollectPaths();
            if (paths.Count == 0)
            {
                Warn(s, owner, s.T("Could not find CyrFlip's executable file to add to Windows Defender exclusions."));
                return;
            }

            string prompt = Localization.Format(s.T,
                "Add these files to Windows Defender exclusions?\n\n{0}\n\nWindows will ask for administrator permission.",
                string.Join("\n", paths));
            if (!Ask(s, owner, prompt, danger: false, icon: 32)) return;

            DefenderExclusionResult result = await DefenderExclusion.AddAsync(paths);
            switch (result.Status)
            {
                case DefenderExclusionStatus.Added:
                    ConfirmDialogSpec.Show(owner, s.Config.UiLanguage, s.T("CyrFlip was added to Windows Defender exclusions."), 0, 64, false);
                    break;
                case DefenderExclusionStatus.Cancelled:
                    break;
                case DefenderExclusionStatus.NoPaths:
                    Warn(s, owner, s.T("Could not find CyrFlip's executable file to add to Windows Defender exclusions."));
                    break;
                default:
                    string msg = string.IsNullOrWhiteSpace(result.ErrorDetail)
                        ? s.T("Could not add CyrFlip to Windows Defender exclusions. Check that Windows Defender is active and not restricted by system policy.")
                        : Localization.Format(s.T, "Could not add CyrFlip to Windows Defender exclusions:\n{0}", result.ErrorDetail!);
                    Warn(s, owner, msg);
                    break;
            }
        }

        // ---- General ----

        private static SettingsPage General(SettingsShellSession s)
        {
            var language = new ChoiceSetting("setting.ui-language", s.T("Interface language:"))
            {
                Description = s.T("Choose the CyrFlip interface language. The choice is saved and also applies to the tray menu."),
                Style = ChoiceStyle.DropDown,
                Apply = ApplyMode.AtOnce,
                Choices = () => Localization.Names.Select(n => new ChoiceItem(n, n)).ToArray(),
                Read = () => Localization.Names[Localization.IndexOf(s.Config.UiLanguage)],
                Write = name => s.Request(SettingsAreas.UiLanguage, name),
            };
            var theme = new ChoiceSetting("setting.theme", s.T("Theme:"))
            {
                Description = s.T("“Same as Windows” - CyrFlip is light or dark with Windows and follows it when it switches, without a restart. Windows contrast themes always take precedence over this setting. The layout marker at the cursor and caret does not change with the theme: its colour names the layout."),
                Style = ChoiceStyle.DropDown,
                Apply = ApplyMode.AtOnce,
                Choices = () => new[] { ThemeMode.System, ThemeMode.Light, ThemeMode.Dark }
                    .Select(m => new ChoiceItem(ThemeModes.Token(m), s.T(m == ThemeMode.Light ? "Light" : m == ThemeMode.Dark ? "Dark" : "Same as Windows"))).ToArray(),
                Read = () => ThemeModes.Token(ThemeModes.Parse(s.Config.Theme)),
                Write = token =>
                {
                    ThemeMode mode = ThemeModes.Parse(token);
                    s.Commit(SettingsAreas.Theme, c => c.Theme = ThemeModes.Token(mode));
                    ThemeManager.SetMode(mode);
                },
            };
            var input = new ChoiceSetting("setting.ui-input", s.T("Input:"))
            {
                Description = s.T("Touch screen makes every control large enough for a finger. CyrFlip never switches this on its own."),
                Style = ChoiceStyle.DropDown,
                Apply = ApplyMode.AtOnce,
                Choices = () => new[] { UiInput.Pointer, UiInput.Touch }
                    .Select(i => new ChoiceItem(UiProfiles.Token(i), s.T(i == UiInput.Touch ? "Touch screen" : "Mouse and keyboard"))).ToArray(),
                Read = () => UiProfiles.Token(UiProfiles.ParseInput(s.Config.UiInputProfile)),
                Write = token => ApplyProfile(s, c => c.UiInputProfile = UiProfiles.Token(UiProfiles.ParseInput(token))),
            };
            var interfaceScale = PercentChoice(s, "setting.ui-interface-scale", "Interface size:",
                "Scales text, icons, checkboxes, spacing and click targets together in every CyrFlip window. Applied at once.",
                UiProfiles.InterfaceSteps, () => UiProfiles.NormalizeInterface(s.Config.UiInterfaceScale),
                p => ApplyProfile(s, c => c.UiInterfaceScale = UiProfiles.NormalizeInterface(p)));
            var textScale = PercentChoice(s, "setting.ui-text-scale", "Text size:",
                "Enlarges text only, on top of the interface size; windows grow to fit it. Applied at once.",
                UiProfiles.TextSteps, () => UiProfiles.NormalizeText(s.Config.UiTextScale),
                p => ApplyProfile(s, c => c.UiTextScale = UiProfiles.NormalizeText(p)));

            var startup = new List<SettingBase>
            {
                new BoolSetting("setting.autostart", s.T("Start CyrFlip with Windows"))
                {
                    Description = s.T(Autostart.ManagedByWindows
                        ? "Windows itself owns autostart for the Microsoft Store build. The checkbox shows the current state, and clicking it opens Settings ▸ Apps ▸ Startup, where autostart is turned on or off."
                        : "Adds CyrFlip to startup for the current Windows user only. It starts in the background and appears in the notification area at the next sign-in."),
                    Apply = ApplyMode.AtOnce,
                    Read = () => Autostart.IsEnabled,
                    Write = value => s.Request(SettingsAreas.Autostart, value),
                },
            };
            if (!AppShortcuts.ManagedByWindows)
            {
                startup.Add(ShortcutOption(s, ShortcutPlace.StartMenu, "setting.shortcut-start-menu", "CyrFlip shortcut in the Start menu",
                    "CyrFlip has no installer, so it creates its Start menu and desktop shortcuts itself on the first run. If you move the program's folder, the shortcuts follow it on the next start."));
                startup.Add(ShortcutOption(s, ShortcutPlace.Desktop, "setting.shortcut-desktop", "CyrFlip shortcut on the desktop",
                    "A shortcut you delete is never recreated by CyrFlip on its own - only this checkbox brings it back."));
            }
            bool defenderBusy = false;
            startup.Add(Button(s, "setting.defender-exclusion", "Add to Windows Defender exclusions...", AppGlyphs.Add,
                "Adds CyrFlip's executable files to Windows Defender exclusions so real-time scanning does not slow down or block the app. Windows will ask for administrator permission.",
                async ctx =>
                {
                    if (defenderBusy) return;
                    defenderBusy = true;
                    try { await AddToDefenderExclusionsAsync(s, ctx.Session.OwnerHandle); }
                    finally { defenderBusy = false; }
                },
                () => !defenderBusy));

            SettingGroup commands = s.Group("general/commands", "Commands from other programs",
                s.Option("setting.external-commands", "Let other programs ask CyrFlip to work with my files, screen, clipboard or the network",
                    "Off by default. When on, scripts may ask CyrFlip to use your files, screen, clipboard or the network.",
                    SettingsAreas.ExternalCommands, c => c.EnableExternalCommands, (c, v) => c.EnableExternalCommands = v));
            commands.HeaderCommands = new[] { s.GuideCommand("commands") };

            ActionSetting restoreSettings = SettingsDependencies.Gate(
                Button(s, "group.transfer", "Restore settings before import...", AppGlyphs.Undo, "",
                    _ => { s.Request(SettingsAreas.Transfer, "restore"); return Task.CompletedTask; },
                    () => SettingsSnapshot.Newest(SettingsSnapshot.Folder) != null),
                () => SettingsSnapshot.Newest(SettingsSnapshot.Folder) != null,
                () => SettingsDependencies.NothingToRestoreBeforeImport(s, SettingsSnapshot.Newest(SettingsSnapshot.Folder) != null));

            SettingGroup transfer = s.Group("general/transfer", "Settings transfer",
                Button(s, "setting.export", "Export settings...", AppGlyphs.Export, "",
                    _ => { s.Request(SettingsAreas.Transfer, "export"); return Task.CompletedTask; }),
                Button(s, "setting.import", "Import settings...", AppGlyphs.Import, "",
                    _ => { s.Request(SettingsAreas.Transfer, "import"); return Task.CompletedTask; }),
                restoreSettings,
                s.Option("setting.settings-backup", "Keep a settings backup in Documents",
                    "While on, CyrFlip keeps a rolling backup of every setting in Documents\\CyrFlip\\Backups - the three newest are kept. The backup survives a Microsoft Store reinstall: a fresh install finds it and offers to restore. The file carries your hosts, sites and scenarios - keep it private.",
                    SettingsAreas.SettingsBackup, c => c.SettingsBackupEnabled, (c, v) => c.SettingsBackupEnabled = v),
                new InfoSetting("setting.backup-state", "")
                {
                    Value = () => SettingsBackup.NewestBackupTime() is { } last
                        ? Localization.Format(s.T, "Last backup: {0}", last.ToString("g"))
                        : s.T("No backup yet"),
                },
                Button(s, "setting.backup-folder", "Open backups folder", AppGlyphs.Folder,
                    "The backups are plain settings files named by date. Open the folder to copy one or to take it to another computer.",
                    _ => { OpenBackupsFolder(); return Task.CompletedTask; }));
            transfer.HeaderCommands = new[] { s.GuideCommand("settings-transfer") };

            bool timedKeepScreen = true;
            string customMinutes = "60";
            string? customMinutesError = null;
            bool tempBusy = false;

            async Task ChooseTempFolderAsync(CommandContext ctx)
            {
                if (tempBusy) return;
                IntPtr owner = ctx.Session.OwnerHandle;
                TempFolderState current = TempFolderManager.ReadCurrent();
                var dialog = new Microsoft.Win32.OpenFolderDialog
                {
                    Title = s.T("Temporary files folder (TEMP)"),
                };
                if (!string.IsNullOrWhiteSpace(current.EffectivePath) && System.IO.Directory.Exists(current.EffectivePath))
                    dialog.InitialDirectory = current.EffectivePath;
                if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FolderName)) return;

                TempFolderResult validation = TempFolderManager.ValidatePath(dialog.FolderName);
                if (!validation.Succeeded)
                {
                    Warn(s, owner, s.T(TempFolderManager.ErrorKey(validation.Status)));
                    return;
                }
                if (!current.HasMismatch
                    && TempFolderManager.PathsEqual(current.EffectivePath, validation.Path)
                    && System.IO.Directory.Exists(validation.Path))
                {
                    return;
                }

                string prompt = Localization.Format(s.T,
                    "Set Windows user TEMP and TMP to this folder?\n\n{0}\n\nNew programs will use it right away. Running programs keep the previous folder until restarted, and existing files are left untouched.",
                    validation.Path);
                if (!Ask(s, owner, prompt, danger: false, icon: 32)) return;

                tempBusy = true;
                try
                {
                    TempFolderResult result = await TempFolderManager.SetFolderAsync(validation.Path);
                    if (result.Status == TempFolderStatus.Changed)
                    {
                        ConfirmDialogSpec.Show(owner, s.Config.UiLanguage,
                            Localization.Format(s.T,
                                "Windows user TEMP and TMP now point to:\n{0}\n\nNew programs will use it right away; already running programs keep the previous folder until restarted.",
                                result.Path), 0, 64, false);
                    }
                    else if (result.Status == TempFolderStatus.Reset)
                    {
                        ConfirmDialogSpec.Show(owner, s.Config.UiLanguage,
                            Localization.Format(s.T,
                                "Windows user TEMP and TMP were reset to the default folder:\n{0}",
                                result.Path), 0, 64, false);
                    }
                    else if (result.Status != TempFolderStatus.Unchanged)
                    {
                        Warn(s, owner, s.T(TempFolderManager.ErrorKey(result.Status)));
                    }
                }
                finally
                {
                    tempBusy = false;
                    await SettingsToolPages.Refresh(ctx.Session);
                }
            }

            async Task ResetTempFolderAsync(CommandContext ctx)
            {
                if (tempBusy) return;
                IntPtr owner = ctx.Session.OwnerHandle;
                TempFolderState current = TempFolderManager.ReadCurrent();
                if (current.IsDefault) return;

                string prompt = Localization.Format(s.T,
                    "Reset Windows user TEMP and TMP to the default folder?\n\n{0}\n\nNew programs will use it right away. Running programs keep the previous folder until restarted, and existing files are left untouched.",
                    current.DefaultExpandedPath);
                if (!Ask(s, owner, prompt, danger: false, icon: 32)) return;

                tempBusy = true;
                try
                {
                    TempFolderResult result = await TempFolderManager.ResetToDefaultAsync();
                    if (result.Status == TempFolderStatus.Reset)
                    {
                        ConfirmDialogSpec.Show(owner, s.Config.UiLanguage,
                            Localization.Format(s.T,
                                "Windows user TEMP and TMP were reset to the default folder:\n{0}",
                                result.Path), 0, 64, false);
                    }
                    else
                    {
                        Warn(s, owner, s.T(TempFolderManager.ErrorKey(result.Status)));
                    }
                }
                finally
                {
                    tempBusy = false;
                    await SettingsToolPages.Refresh(ctx.Session);
                }
            }

            var tempRows = new List<SettingBase>
            {
                new InfoSetting("setting.temp-folder", s.T("Temporary files folder (TEMP)"))
                {
                    Description = s.T("Windows user TEMP and TMP folder used by programs for temporary files. Moving it to a fast drive can speed up apps and reduce wear on the system drive. New programs use the new folder right away; already running programs keep the previous folder until restarted, and existing files are left untouched."),
                    Value = () => TempFolderManager.ReadCurrent().EffectivePath,
                    LtrValue = true,
                    IsData = true,
                },
            };
            if (PackageInfo.IsPackaged)
            {
                tempRows.Add(Note(s, "setting.temp-folder-store-warning",
                    "The Microsoft Store build runs in a container, so Windows may redirect the registry write into the package. If new programs still use the old TEMP folder, set it in Windows environment variables.",
                    Tone.Warning));
            }
            tempRows.Add(new ActionSetting("setting.temp-folder-actions", "")
            {
                Commands = new[]
                {
                    new KitCommand("choose", s.T("Choose folder..."), ChooseTempFolderAsync)
                    {
                        Glyph = AppGlyphs.ChooseFolder,
                        CanRun = _ => !tempBusy,
                    },
                    new KitCommand("open", s.T("Open folder"), _ => { TempFolderManager.OpenFolder(); return Task.CompletedTask; })
                    {
                        Glyph = AppGlyphs.Folder,
                    },
                    new KitCommand("reset", s.T("Reset to default"), ResetTempFolderAsync)
                    {
                        Glyph = AppGlyphs.Reset,
                        CanRun = _ => !tempBusy && !TempFolderManager.ReadCurrent().IsDefault,
                    },
                },
            });

            return new SettingsPage
            {
                Commands = s.PageGuideCommands(SettingsPageKey.General),
                Groups = new[]
                {
                    s.Group("general/language", "Language and theme", language, theme),
                    s.Group("general/display", "Size and input", input, interfaceScale, textScale),
                    s.Group("general/startup", "Startup", startup.ToArray()),
                    s.Group("general/power", "Power and screen",
                        new BoolSetting("setting.keep-system-awake", s.T("Keep the computer awake"))
                        {
                            Description = s.T("While on, Windows will not sleep or hibernate on idle - handy for long downloads, copies or renders. The state is saved: a switch left on keeps the computer awake after a restart too - CyrFlip will not watch your battery for you."),
                            Apply = ApplyMode.AtOnce,
                            Read = () => s.Config.KeepSystemAwake,
                            Write = value => s.Request(SettingsAreas.KeepAwake, value),
                        },
                        new BoolSetting("setting.keep-screen-on", s.T("Keep the screen on (like video)"))
                        {
                            Description = s.T("The screen does not turn off or lock on idle, just like while watching a video. It does not override a password lock (Win+L or a security policy). The state is saved: a switch left on keeps the screen alive after a restart too."),
                            Apply = ApplyMode.AtOnce,
                            Read = () => s.Config.KeepScreenOn,
                            Write = value => s.Request(SettingsAreas.KeepScreen, value),
                        },
                        new InfoSetting("setting.keep-awake-timer-status", s.T("Timed keep-awake"))
                        {
                            Value = () => KeepAwake.IsSessionActive()
                                ? Localization.Format(s.T, "Awake for {0} min left", KeepAwake.RemainingMinutes())
                                : s.T("Timer off"),
                            Tone = () => KeepAwake.IsSessionActive() ? Tone.Info : Tone.Neutral,
                        },
                        new ChoiceSetting("setting.keep-awake-timer-scope", s.T("Timer scope:"))
                        {
                            Style = ChoiceStyle.DropDown,
                            Apply = ApplyMode.AtOnce,
                            Choices = () => new[]
                            {
                                new ChoiceItem("both", s.T("PC and screen")),
                                new ChoiceItem("system", s.T("PC only")),
                            },
                            Read = () => timedKeepScreen ? "both" : "system",
                            Write = v => timedKeepScreen = !string.Equals(v, "system", StringComparison.Ordinal),
                        },
                        new ActionSetting("setting.keep-awake-timer-presets", s.T("Quick timer"))
                        {
                            Commands = new[]
                            {
                                new KitCommand("keepawake.timer.30m", s.T("30 minutes"), _ =>
                                {
                                    customMinutesError = null;
                                    s.Request(SettingsAreas.KeepAwakeTimerStart, (30, timedKeepScreen));
                                    return Task.CompletedTask;
                                }),
                                new KitCommand("keepawake.timer.1h", s.T("1 hour"), _ =>
                                {
                                    customMinutesError = null;
                                    s.Request(SettingsAreas.KeepAwakeTimerStart, (60, timedKeepScreen));
                                    return Task.CompletedTask;
                                }),
                                new KitCommand("keepawake.timer.2h", s.T("2 hours"), _ =>
                                {
                                    customMinutesError = null;
                                    s.Request(SettingsAreas.KeepAwakeTimerStart, (120, timedKeepScreen));
                                    return Task.CompletedTask;
                                }),
                                new KitCommand("keepawake.timer.stop", s.T("Stop timer"), _ =>
                                {
                                    s.Request(SettingsAreas.KeepAwakeTimerStop, null);
                                    return Task.CompletedTask;
                                })
                                {
                                    CanRun = _ => KeepAwake.IsSessionActive(),
                                },
                            },
                        },
                        new TextSetting("setting.keep-awake-timer-custom", s.T("Custom duration (minutes):"))
                        {
                            Description = s.T("Session-only (1-480 minutes). Restores your saved switches when the timer ends."),
                            Apply = ApplyMode.AtOnce,
                            LtrValue = true,
                            Read = () => customMinutes,
                            Write = v =>
                            {
                                customMinutes = (v ?? "").Trim();
                                customMinutesError = KeepAwake.TryParseTimerMinutes(customMinutes, out _)
                                    ? null
                                    : s.T("Enter a duration from 1 to 480 minutes.");
                            },
                        },
                        new InfoSetting("setting.keep-awake-timer-error", "")
                        {
                            Value = () => customMinutesError ?? "",
                            Tone = () => string.IsNullOrEmpty(customMinutesError) ? Tone.Neutral : Tone.Warning,
                        },
                        Button(s, "setting.keep-awake-timer-start", "Start timer", AppGlyphs.Confirm, "",
                            _ =>
                            {
                                if (KeepAwake.TryParseTimerMinutes(customMinutes, out int parsed))
                                {
                                    customMinutesError = null;
                                    s.Request(SettingsAreas.KeepAwakeTimerStart, (parsed, timedKeepScreen));
                                }
                                else
                                {
                                    customMinutesError = s.T("Enter a duration from 1 to 480 minutes.");
                                }
                                return Task.CompletedTask;
                            })),
                    s.Group("general/temp", "Temporary files (TEMP)", tempRows.ToArray()),
                    commands,
                    transfer,
                },
            };
        }

        private static ChoiceSetting PercentChoice(SettingsShellSession s, string id, string caption, string description,
            int[] steps, Func<int> read, Action<int> write)
            => new ChoiceSetting(id, s.T(caption))
            {
                Description = s.T(description),
                Style = ChoiceStyle.DropDown,
                Apply = ApplyMode.AtOnce,
                Choices = () => steps.Select(p => new ChoiceItem(p.ToString(CultureInfo.InvariantCulture), p.ToString(CultureInfo.InvariantCulture) + "%")).ToArray(),
                Read = () => read().ToString(CultureInfo.InvariantCulture),
                Write = text => { if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int p)) write(p); },
            };

        /// <summary>The size profile is applied to every open window at once (UI-SIZING section 2 rule 1), as in WinForms.</summary>
        private static void ApplyProfile(SettingsShellSession s, Action<AppConfig> edit)
        {
            s.Commit(SettingsAreas.UiProfile, edit);
            UiProfileManager.Set(UiProfiles.ParseInput(s.Config.UiInputProfile), s.Config.UiInterfaceScale, s.Config.UiTextScale);
        }

        private static BoolSetting ShortcutOption(SettingsShellSession s, ShortcutPlace place, string id, string caption, string description)
            => new BoolSetting(id, s.T(caption))
            {
                Description = s.T(description),
                Apply = ApplyMode.AtOnce,
                Read = () => AppShortcuts.Exists(place),
                Write = wanted => SetShortcut(s, place, wanted),
            };

        /// <summary>Create or delete the link; a failure is said with its cause and offers a retry.</summary>
        private static void SetShortcut(SettingsShellSession s, ShortcutPlace place, bool wanted)
        {
            while (true)
            {
                Exception? failure = null;
                try { AppShortcuts.Set(place, wanted); }
                catch (Exception ex) { failure = ex; }
                if (failure == null) return;
                if (!Fail(s, IntPtr.Zero, Localization.Format(s.T, "Could not change the shortcut: {0}", FailureCause.Describe(failure, s.T)), true)) return;
            }
        }

        private static void OpenBackupsFolder()
        {
            try
            {
                string folder = SettingsBackup.DefaultFolder;
                if (!System.IO.Directory.Exists(folder))
                    folder = System.IO.Path.GetDirectoryName(folder.TrimEnd('\\', '/')) ?? folder;
                using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true })) { }
            }
            catch { /* the shell refused: nothing this button can do */ }
        }

        // ---- Indicators ----

        private static SettingsPage Indicators(SettingsShellSession s)
        {
            var size = new SliderSetting("setting.marker-size", s.T("Marker size:"))
            {
                Description = s.T("Size of the marker beside the caret and on the text mouse pointer. It also follows the display scaling, and the mouse pointer follows the pointer size from Windows accessibility settings too. Applied immediately."),
                Apply = ApplyMode.AtOnce,
                Minimum = 0,
                Maximum = MarkerSize.Presets.Length - 1,
                TickEvery = 1,
                ValueText = step => s.T(step <= 0 ? "Small" : step == 1 ? "Medium" : "Large"),
                Read = () => MarkerSize.NearestPreset(s.Config.CursorSize),
                Write = step => s.Commit(SettingsAreas.MarkerSize, c => c.CursorSize = MarkerSize.Presets[Math.Max(0, Math.Min(MarkerSize.Presets.Length - 1, step))]),
            };
            // Only "Indicators" has loose rows (S0062): WinForms gathers them into the auto group "indicators/preferences".
            return new SettingsPage
            {
                Commands = s.PageGuideCommands(SettingsPageKey.Indicators),
                Groups = new[]
                {
                    s.Group("indicators/preferences", "Options",
                        s.Option("setting.cursor-marker", "Show layout on the text mouse cursor",
                            "Replaces the standard text cursor with a cursor carrying a small language marker. The normal mouse arrow is unchanged.",
                            SettingsAreas.Cursor, c => c.EnableCursorChange, (c, v) => c.EnableCursorChange = v),
                        s.Option("setting.caret-marker", "Show layout label near the caret",
                            "Draws a small marker beside the blinking caret. It works in apps that expose the caret position to Windows.",
                            SettingsAreas.Caret, c => c.EnableCaretOverlay, (c, v) => c.EnableCaretOverlay = v),
                        s.Option("setting.dot-mode", "Compact dot instead of language letters",
                            "Shows a compact colour dot beside the caret instead of the language letters - handy if the letters distract you.",
                            SettingsAreas.Dot, c => c.CaretDotMode, (c, v) => c.CaretDotMode = v),
                        size),
                },
            };
        }
    }

    /// <summary>"Windows languages": layouts, the cycle chord and the direct per-language shortcuts, written to Windows.</summary>
    internal sealed class WindowsLanguagesPage
    {
        private readonly SettingsShellSession _s;
        private readonly ValueRows _rows = new ValueRows();
        private List<InputLayouts.Installed> _installedLayouts = new List<InputLayouts.Installed>();
        private bool _layoutNoticeShown, _hotkeyNoticeShown;

        internal WindowsLanguagesPage(SettingsShellSession session) => _s = session;

        private string T(string english) => _s.T(english);

        internal SettingsPage Build()
        {
            var layouts = new SettingGroup("languages/layouts", T("Keyboard layouts"))
            {
                Collapsible = true,
                InitiallyOpen = true,
                DynamicRows = LayoutRows,
            };
            var toggle = _s.Group("languages/toggle", "Cycle switch",
                new ChoiceSetting("setting.toggle-chord", T("Chord to cycle languages:"))
                {
                    Description = T("One chord cycles through the installed languages. This is the built-in Windows setting (Alt+Shift, Ctrl+Shift or «`»); «—» turns cycling off."),
                    Style = ChoiceStyle.DropDown,
                    Apply = ApplyMode.AtOnce,
                    Choices = () => LanguageHotkeys.ToggleCodes.Select(c => new ChoiceItem(c, LanguageHotkeys.ToggleLabel(c))).ToArray(),
                    Read = LanguageHotkeys.ToggleCode,
                    Write = ApplyToggle,
                });
            var hotkeys = new SettingGroup("languages/hotkeys", T("Direct per-language shortcuts"))
            {
                Collapsible = true,
                InitiallyOpen = true,
                DynamicRows = HotkeyRows,
            };
            var windowsRows = new List<SettingBase>();
            if (PackageInfo.IsPackaged)
                windowsRows.Add(SettingsCorePages.Note(_s, "languages.store-warning",
                    "The Microsoft Store build runs in a container, so Windows may redirect the registry write into the package. If a layout or shortcut is not picked up even after signing out and back in, set it in the Windows settings using the button below.", Tone.Warning));
            windowsRows.Add(SettingsCorePages.Button(_s, "languages.open-windows", "Open Windows settings", AppGlyphs.Settings,
                "Opens the Windows settings, where a display language (the translation of Windows itself) is installed.",
                ctx => { OpenAddress(ctx.Session.OwnerHandle, "ms-settings:keyboard"); return Task.CompletedTask; }));

            return new SettingsPage
            {
                Commands = _s.PageGuideCommands(SettingsPageKey.WindowsLanguages),
                Groups = new[] { layouts, toggle, hotkeys, _s.Group("languages/windows", "Windows settings", windowsRows.ToArray()) },
            };
        }

        private SettingBase[] LayoutRows()
        {
            var rows = new List<SettingBase>();
            _installedLayouts = InputLayouts.ListInstalled();
            for (int i = 0; i < _installedLayouts.Count; i++)
            {
                InputLayouts.Installed layout = _installedLayouts[i];
                string klid = layout.Klid;
                string plain = layout.LanguageName + (layout.DisplayName.Length > 0 ? " - " + layout.DisplayName : "");
                string name = layout.IsDefault ? Localization.Format(T, "{0} (default)", plain) : plain;
                // Include default state in the id so the "(default)" caption refreshes when another layout becomes default.
                string rowId = "layout." + klid + (layout.IsDefault ? ".default" : "");
                SettingBase row = _rows.Row(rowId, new ValueRowState(name, "", Tone.Neutral)
                {
                    ToolTip = klid,
                    Commands = new[]
                    {
                        new KitCommand("up", T("Move up"), ctx => Run(ctx, () => MoveLayout(ctx.Session.OwnerHandle, klid, -1, ctx.Session)))
                        { Glyph = AppGlyphs.MoveUp, HideCaption = true, CanRun = _ => CanMoveLayout(klid, -1) },
                        new KitCommand("down", T("Move down"), ctx => Run(ctx, () => MoveLayout(ctx.Session.OwnerHandle, klid, +1, ctx.Session)))
                        { Glyph = AppGlyphs.MoveDown, HideCaption = true, CanRun = _ => CanMoveLayout(klid, +1) },
                        new KitCommand("default", T("Set default"), ctx => Run(ctx, () => MakeDefault(ctx.Session.OwnerHandle, klid, ctx.Session)))
                        { Glyph = AppGlyphs.Pin, CanRun = _ => FindLayout(klid) is { IsDefault: false } },
                        new KitCommand("delete", T("Delete"), ctx => Run(ctx, () =>
                        {
                            InputLayouts.Installed? live = FindLayout(klid);
                            if (live != null) RemoveLayout(ctx.Session.OwnerHandle, live, ctx.Session);
                        }))
                        { Glyph = AppGlyphs.Delete, CanRun = _ => _installedLayouts.Count > 1 },
                    },
                });
                row.Keywords = new[] { name, klid };
                rows.Add(row);
            }
            rows.Add(SettingsCorePages.Note(_s, "languages.order-note", "The arrows reorder the layouts within one language. The order of the languages themselves belongs to Windows, which restores it at sign-in - change it in the Windows settings."));
            rows.Add(SettingsCorePages.Note(_s, "languages.shipped-note", "The layouts already ship with Windows - nothing is downloaded."));
            // One command per row: the kit measures a multi-command row as one line, so long captions that
            // wrap (uk, it) were drawn under the "Restore layouts" row (CYRFLP-0507).
            rows.Add(new ActionSetting("languages.layout-commands", "")
            {
                Commands = new[]
                {
                    new KitCommand("add", T("Add layout..."), ctx => Run(ctx, () => AddLayout(ctx.Session.OwnerHandle, ctx.Session))) { Glyph = AppGlyphs.Add },
                },
            });
            rows.Add(new ActionSetting("languages.popular-commands", "")
            {
                Commands = new[]
                {
                    new KitCommand("popular", T("Add popular languages"), ctx => Run(ctx, () => AddPopular(ctx.Session.OwnerHandle, ctx.Session))) { Glyph = AppGlyphs.Add },
                },
            });
            rows.Add(SettingsDependencies.Gate(
                SettingsCorePages.Button(_s, "languages.restore-layouts", "Restore layouts", AppGlyphs.Undo, "",
                    ctx => Run(ctx, () => RestoreLayouts(ctx.Session.OwnerHandle, ctx.Session)),
                    () => _s.Config.InputLayoutsBackup.Length > 0),
                () => _s.Config.InputLayoutsBackup.Length > 0,
                () => SettingsDependencies.NothingToRestore(_s, _s.Config.InputLayoutsBackup.Length > 0)));
            rows.Add(SettingsCorePages.Note(_s, "languages.popular-note", "English, Chinese, Hindi, Spanish, French, Arabic, Bengali, Portuguese, Russian, Urdu, German, Italian and Ukrainian. For popular variants (for example US International and Spanish Latin American), use «Add layout...»."));
            return rows.ToArray();
        }

        private InputLayouts.Installed? FindLayout(string klid)
        {
            foreach (InputLayouts.Installed layout in _installedLayouts)
                if (string.Equals(layout.Klid, klid, StringComparison.OrdinalIgnoreCase)) return layout;
            return null;
        }

        private bool CanMoveLayout(string klid, int delta)
        {
            for (int i = 0; i < _installedLayouts.Count; i++)
                if (string.Equals(_installedLayouts[i].Klid, klid, StringComparison.OrdinalIgnoreCase))
                    return InputLayouts.CanMove(_installedLayouts, i, delta);
            return false;
        }

        private static string LanguageLabel(IntPtr hkl)
        {
            string layout = LanguageHotkeys.LayoutName(hkl);
            return LanguageHotkeys.LanguageName(hkl) + (layout.Length > 0 ? " - " + layout : "");
        }

        private SettingBase[] HotkeyRows()
        {
            var rows = new List<SettingBase>
            {
                SettingsCorePages.Note(_s, "languages.hotkeys-note", "Windows itself handles these shortcuts: they work even when CyrFlip is closed. You choose the combination yourself - unlike the built-in dialog, it is not limited to Ctrl+Shift+digit."),
            };
            List<LanguageHotkeys.Entry> entries = LanguageHotkeys.ReadAll();
            var installed = new List<IntPtr>(LanguageHotkeys.InstalledLayouts());
            foreach (IntPtr hkl in installed)
            {
                IntPtr target = hkl;
                LanguageHotkeys.Entry? entry = entries.Find(e => LanguageHotkeys.HklEquals(e.TargetHkl, target));
                rows.Add(_rows.Row("language-hotkey." + LanguageHotkeys.HklText(hkl), new ValueRowState(
                    LanguageLabel(hkl),
                    entry != null ? entry.Display : T("Not assigned"), entry != null ? Tone.Info : Tone.Neutral)
                {
                    LtrValue = entry != null,
                    ToolTip = LanguageHotkeys.HklText(hkl),
                    Commands = new[]
                    {
                        new KitCommand("assign", T("Assign..."), ctx => Run(ctx, () => AssignHotkey(ctx.Session.OwnerHandle, target, ctx.Session))) { Glyph = AppGlyphs.Edit },
                        new KitCommand("clear", T("Clear"), ctx => Run(ctx, () => ClearHotkey(ctx.Session.OwnerHandle, target, ctx.Session)))
                        { Glyph = AppGlyphs.ClearInput, CanRun = _ => entry != null },
                    },
                }));
            }
            // Assignments pointing at a layout that is no longer installed are surfaced for removal, not deleted.
            foreach (LanguageHotkeys.Entry entry in entries)
            {
                if (installed.Exists(hkl => LanguageHotkeys.HklEquals(hkl, entry.TargetHkl))) continue;
                int id = entry.Id;
                rows.Add(_rows.Row("language-hotkey.orphan." + id.ToString(CultureInfo.InvariantCulture), new ValueRowState(
                    Localization.IsolateName(_s.Config.UiLanguage, LanguageHotkeys.LanguageName(entry.TargetHkl)) + " " + T("(not installed)"), entry.Display, Tone.Warning)
                {
                    LtrValue = true,
                    Detail = T("This is a leftover Windows shortcut for a layout that is not installed, so deleting it is safe."),
                    ToolTip = LanguageHotkeys.HklText(entry.TargetHkl),
                    Commands = new[]
                    {
                        new KitCommand("delete", T("Delete"), ctx => Run(ctx, () => RemoveOrphan(ctx.Session.OwnerHandle, id, ctx.Session))) { Glyph = AppGlyphs.Delete },
                    },
                }));
            }
            rows.Add(SettingsDependencies.Gate(
                SettingsCorePages.Button(_s, "languages.restore-hotkeys", "Restore shortcuts", AppGlyphs.Undo,
                    "Returns the Windows language shortcuts to the state they were in before CyrFlip first changed them.",
                    ctx => Run(ctx, () => RestoreHotkeys(ctx.Session.OwnerHandle)), () => _s.Config.LanguageHotkeysBackup.Length > 0),
                () => _s.Config.LanguageHotkeysBackup.Length > 0,
                () => SettingsDependencies.NothingToRestore(_s, _s.Config.LanguageHotkeysBackup.Length > 0)));
            return rows.ToArray();
        }

        private static async Task Run(CommandContext ctx, Action action)
        {
            action();
            if (ctx.Session != null) await ctx.Session.RefreshAsync();
        }

        private static void RefreshNow(IPageSession? session)
        {
            if (session != null) _ = session.RefreshAsync();
        }

        /// <summary>Capture the pre-CyrFlip state of both Windows stores once, before the first write (S0007 WL-3).</summary>
        private bool EnsureSystemBackups(IntPtr owner, IPageSession? session = null)
        {
            AppConfig config = _s.Config;
            if (config.IsUnreadable("*"))
            {
                SettingsCorePages.Fail(_s, owner, T("Some CyrFlip settings could not be read and were left as they are."), false);
                return false;
            }
            bool needLayouts = config.InputLayoutsBackup.Length == 0 && !config.IsUnreadable("InputLayoutsBackup");
            bool needHotkeys = config.LanguageHotkeysBackup.Length == 0 && !config.IsUnreadable("LanguageHotkeysBackup");
            if (!needLayouts && !needHotkeys) return true;
            (string Layouts, string Hotkeys) taken = BusyDialog.Run(null, config.UiLanguage, () =>
                (needLayouts ? InputLayouts.BackupAll() : "", needHotkeys ? LanguageHotkeys.BackupAll() : ""));
            bool ok = (!needLayouts || taken.Layouts.Length > 0) && (!needHotkeys || taken.Hotkeys.Length > 0);
            if ((needLayouts && taken.Layouts.Length > 0) || (needHotkeys && taken.Hotkeys.Length > 0))
            {
                _s.Commit(SettingsAreas.SystemState, c =>
                {
                    if (needLayouts) c.InputLayoutsBackup = taken.Layouts;
                    if (needHotkeys) c.LanguageHotkeysBackup = taken.Hotkeys;
                });
                RefreshNow(session);
            }
            if (!ok) SettingsCorePages.Fail(_s, owner, T("The original state of the Windows settings could not be saved - CyrFlip changed nothing."), false);
            return ok;
        }

        /// <summary>Says why a layout edit wrote nothing; true when it went through, null when the user asked to retry.</summary>
        private bool? Report(IntPtr owner, InputLayouts.EditResult result)
        {
            switch (result)
            {
                case InputLayouts.EditResult.Ok:
                    return true;
                case InputLayouts.EditResult.Failed:
                    return SettingsCorePages.Fail(_s, owner, FailureCause.Describe(InputLayouts.LastFailure, _s.Config.UiLanguage), true) ? null : false;
                case InputLayouts.EditResult.LastLayout:
                    SettingsCorePages.Warn(_s, owner, T("Windows must keep at least one layout - this one cannot be removed."));
                    return false;
                case InputLayouts.EditResult.ManagedByWindows:
                    SettingsCorePages.Warn(_s, owner, T("This is an input method (IME) that Windows manages: removed here, it would come back at the next sign-in. Remove it in the Windows «Language & region» settings."));
                    return false;
                case InputLayouts.EditResult.CrossLanguage:
                    return false;
                default:
                    return SettingsCorePages.Fail(_s, owner, T("The Windows layout list could not be read in full - CyrFlip changed nothing."), true) ? null : false;
            }
        }

        /// <summary>Runs one layout write with the failure's Retry repeating the write; true when it went through.</summary>
        private bool Write(IntPtr owner, Func<InputLayouts.EditResult> write)
        {
            while (true)
            {
                bool? done = Report(owner, write());
                if (done.HasValue) return done.Value;
            }
        }

        private void MoveLayout(IntPtr owner, string klid, int delta, IPageSession? session)
        {
            if (!EnsureSystemBackups(owner, session)) return;
            Write(owner, () => InputLayouts.Move(klid, delta));
            LanguageHotkeys.ApplyToWindows();
        }

        private void MakeDefault(IntPtr owner, string klid, IPageSession? session)
        {
            if (!EnsureSystemBackups(owner, session)) return;
            string? writtenOverride = null;
            if (Write(owner, () => InputLayouts.MakeDefault(klid, out writtenOverride)) && writtenOverride != null)
            {
                string value = writtenOverride;
                _s.Commit(SettingsAreas.SystemState, c => c.InputMethodOverrideWritten = value);
            }
            LanguageHotkeys.ApplyToWindows();
        }

        private void AddLayout(IntPtr owner, IPageSession? session)
        {
            var installed = new HashSet<string>(InputLayouts.ListInstalled().Select(i => i.Klid), StringComparer.OrdinalIgnoreCase);
            string? klid = LayoutPickerDialogSpec.Show(owner, _s.Config.UiLanguage, InputLayouts.ListAvailable(), installed);
            if (klid == null || !EnsureSystemBackups(owner, session)) return;
            if (!Write(owner, () => InputLayouts.Add(klid))) return;
            LanguageHotkeys.ApplyToWindows();
            NotifyLayoutChangeOnce(owner, session);
        }

        /// <summary>"Add popular languages": plan first, name the layouts, write in one job, count after (S0060 P7-h).</summary>
        private void AddPopular(IntPtr owner, IPageSession? session)
        {
            while (true)
            {
                string language = _s.Config.UiLanguage;
                PopularLayoutPlan plan = BusyDialog.Run(null, language, () => PopularLayoutPlan.Build(
                    InputLayouts.ListInstalled().Select(l => l.Klid), InputLayouts.ListAvailable(), WorldLayouts.Popular));
                if (plan.ToAdd.Count == 0)
                {
                    ConfirmDialogSpec.Show(owner, language, T("Nothing to add: the popular layouts are already installed."), 0, 64, false);
                    return;
                }
                string names = string.Join("\n", plan.ToAdd.Select(l => l.LanguageName + (l.DisplayName.Length > 0 ? " - " + l.DisplayName : "")));
                if (!SettingsCorePages.Ask(_s, owner, Localization.Format(T, "Add {0} keyboard layouts to Windows?", plan.ToAdd.Count) + "\n\n" + names, false, 32))
                    return;
                if (!EnsureSystemBackups(owner, session)) return;
                (int Added, InputLayouts.EditResult Stopped) outcome = BusyDialog.Run(null, language, () =>
                {
                    int done = 0;
                    foreach (InputLayouts.Available layout in plan.ToAdd)
                    {
                        InputLayouts.EditResult result = InputLayouts.Add(layout.Klid);
                        if (result != InputLayouts.EditResult.Ok) return (done, result);
                        done++;
                    }
                    return (done, InputLayouts.EditResult.Ok);
                });
                LanguageHotkeys.ApplyToWindows();
                if (outcome.Stopped != InputLayouts.EditResult.Ok)
                {
                    if (Report(owner, outcome.Stopped) == null) continue;   // the retry plans again and goes on with the rest
                    return;
                }
                RefreshNow(session);
                string summary = Localization.Format(T, "Added: {0}. Skipped: {1}.", outcome.Added, plan.Skipped);
                if (outcome.Added > 0 && !_layoutNoticeShown)
                {
                    _layoutNoticeShown = true;
                    summary += "\n\n" + T("The change has been applied to the Windows layouts. It usually takes effect immediately; if something looks off, sign out of Windows and back in.");
                }
                ConfirmDialogSpec.Show(owner, language, summary, 0, 64, false);
                return;
            }
        }

        private void RemoveLayout(IntPtr owner, InputLayouts.Installed layout, IPageSession? session)
        {
            if (layout.ManagedByWindows) { Report(owner, InputLayouts.EditResult.ManagedByWindows); return; }
            if (!SettingsCorePages.Ask(_s, owner, Localization.Format(T, "Remove the «{0}» layout from Windows?", layout.LanguageName + " - " + layout.DisplayName), true))
                return;
            if (!EnsureSystemBackups(owner, session)) return;
            if (!Write(owner, () => InputLayouts.Remove(layout.Klid))) return;
            LanguageHotkeys.ApplyToWindows();
            NotifyLayoutChangeOnce(owner, session);
        }

        private void RestoreLayouts(IntPtr owner, IPageSession? session)
        {
            if (_s.Config.InputLayoutsBackup.Length == 0) return;
            if (!SettingsCorePages.Ask(_s, owner, T("Restore the Windows layouts to their original state?"), true)) return;
            while (!InputLayouts.RestoreAll(_s.Config.InputLayoutsBackup, _s.Config.InputMethodOverrideWritten))
            {
                string message = InputLayouts.LastFailure != null ? FailureCause.Describe(InputLayouts.LastFailure, _s.Config.UiLanguage)
                    : T("The backup could not be read - nothing was changed.");
                if (!SettingsCorePages.Fail(_s, owner, message, true)) return;
            }
            _s.Commit(SettingsAreas.SystemState, c => c.InputMethodOverrideWritten = "");
            LanguageHotkeys.ApplyToWindows();
            NotifyLayoutChangeOnce(owner, session);
        }

        private void NotifyLayoutChangeOnce(IntPtr owner, IPageSession? session)
        {
            RefreshNow(session);
            if (_layoutNoticeShown) return;
            _layoutNoticeShown = true;
            ConfirmDialogSpec.Show(owner, _s.Config.UiLanguage, T("The change has been applied to the Windows layouts. It usually takes effect immediately; if something looks off, sign out of Windows and back in."), 0, 64, false);
        }

        private void ApplyToggle(string code)
        {
            while (true)
            {
                if (!EnsureSystemBackups(IntPtr.Zero)) return;
                bool applied = LanguageHotkeys.SetToggle(code);
                LanguageHotkeys.ApplyToWindows();
                if (applied) return;
                if (!SettingsCorePages.Fail(_s, IntPtr.Zero, FailureCause.Describe(LanguageHotkeys.LastFailure, _s.Config.UiLanguage), true)) return;
            }
        }

        private void ClearHotkey(IntPtr owner, IntPtr hkl, IPageSession? session)
        {
            if (!EnsureSystemBackups(owner, session)) return;
            LanguageHotkeys.Clear(hkl);
            LanguageHotkeys.ApplyToWindows();
        }

        private void RemoveOrphan(IntPtr owner, int id, IPageSession? session)
        {
            // Ask first, back up after the answer (S0060 U-L1).
            if (!SettingsCorePages.Ask(_s, owner, T("Delete saved shortcut for the uninstalled layout?"), true)) return;
            if (!EnsureSystemBackups(owner, session)) return;
            LanguageHotkeys.Remove(id);
            LanguageHotkeys.ApplyToWindows();
        }

        private void AssignHotkey(IntPtr owner, IntPtr hkl, IPageSession? session)
        {
            while (true)
            {
                LanguageHotkeys.Entry? current = LanguageHotkeys.FindFor(hkl);
                string title = Localization.Format(T, "Shortcut for switching to {0}", LanguageLabel(hkl));
                string? captured = HotkeyDialogSpec.Show(owner, current?.Display ?? "", title, _s.Config.UiLanguage);
                // TryParse, never Parse: an unreadable chord must not reach Windows' hotkey store (S0004 KC-2).
                if (captured == null || !Hotkey.TryParse(captured, out Hotkey chord)) return;

                ChordRegistry registry = ChordRegistry.Build(_s.Config, _s.LauncherScenarios(), LanguageHotkeys.ReadAll());
                ChordOwner? taken = registry.CyrFlipOwnerOf(chord, ChordKind.WindowsLanguage);
                if (taken != null)
                {
                    SettingsCorePages.Warn(_s, owner, Localization.Format(T, "The {0} combination is already used by the CyrFlip hotkey «{1}» - Windows would never receive it.",
                        chord.Display, ChordRegistry.Label(taken, _s.Config.UiLanguage, _s.LayoutName)));
                    return;
                }
                if (!EnsureSystemBackups(owner, session)) return;

                switch (LanguageHotkeys.Assign(hkl, chord, out string conflict))
                {
                    case LanguageHotkeys.AssignStatus.ChordTaken:
                        SettingsCorePages.Warn(_s, owner, Localization.Format(T, "The {0} combination is already assigned to «{1}».", chord.Display, conflict));
                        return;
                    case LanguageHotkeys.AssignStatus.NoFreeSlot:
                        SettingsCorePages.Warn(_s, owner, T("Windows has no free slots left for language shortcuts."));
                        return;
                    case LanguageHotkeys.AssignStatus.Failed:
                        if (SettingsCorePages.Fail(_s, owner, T("Could not write the shortcut to the Windows registry."), true)) continue;
                        return;
                }
                LanguageHotkeys.ApplyToWindows();
                RefreshNow(session);
                if (!_hotkeyNoticeShown)
                {
                    _hotkeyNoticeShown = true;
                    ConfirmDialogSpec.Show(owner, _s.Config.UiLanguage, T("The shortcut has been written to the Windows settings - the system will handle it, not CyrFlip. If it does not work right away, sign out of Windows and back in."), 0, 64, false);
                }
                return;
            }
        }

        private void RestoreHotkeys(IntPtr owner)
        {
            if (_s.Config.LanguageHotkeysBackup.Length == 0) return;
            if (!SettingsCorePages.Ask(_s, owner, T("Restore the Windows language shortcuts to their original state?"), true)) return;
            if (!LanguageHotkeys.RestoreAll(_s.Config.LanguageHotkeysBackup))
                SettingsCorePages.Fail(_s, owner, T("The backup could not be read - nothing was changed."), false);
        }

        private void OpenAddress(IntPtr owner, string target)
        {
            while (true)
            {
                try { using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true })) { } return; }
                catch (Exception ex)
                {
                    if (!SettingsCorePages.Fail(_s, owner, Localization.Format(T, "Could not open the address: {0}", FailureCause.Describe(ex, T)) + "\n\n" + target, true)) return;
                }
            }
        }
    }

    /// <summary>"Text correction": the conversion table, the layout after conversion, punctuation and the case fix.</summary>
    internal sealed class ConversionsPage
    {
        private readonly SettingsShellSession _s;
        private readonly ValueRows _rows = new ValueRows();

        internal ConversionsPage(SettingsShellSession session) => _s = session;

        private string T(string english) => _s.T(english);

        internal SettingsPage Build()
        {
            var table = new SettingGroup("conversions/table", T("Layout table"))
            {
                Collapsible = true,
                InitiallyOpen = true,
                DynamicRows = TableRows,
            };
            string HotkeysOffReason() => SettingsDependencies.WhileOff(_s, _s.Config.EnableHotkeys, "Listen for global hotkeys");
            var caseEnabled = SettingsDependencies.Gate(
                new BoolSetting("setting.case-fix-enabled", T("Case flip"))
                {
                    Description = T("Swaps upper and lower case in the selection; useful after accidentally enabling CapsLock."),
                    Apply = ApplyMode.AtOnce,
                    Read = () => _s.Config.EnableCaseHotkey,
                    Write = value => _s.Request(SettingsAreas.CaseEnabled, value),
                },
                () => _s.Config.EnableHotkeys,
                HotkeysOffReason);
            var caseHotkey = SettingsDependencies.Gate(
                new ShortcutSetting("setting.case-fix-chord", T("Shortcut"))
                {
                    Description = "",
                    Keywords = new[] { T("Case flip"), "CapsLock" },
                    Apply = ApplyMode.AtOnce,
                    Read = () => _s.Config.CaseHotkey,
                    // Pass the captured chord straight to OnSetCaseHotkey; null (from Hotkeys overview) opens the capture dialog.
                    Write = chord => _s.Request(SettingsAreas.CaseHotkeyEdit, chord),
                    Format = HotkeySpecHelper.FormatKeyChord,
                    Check = v => HotkeySpecHelper.ValidateChord(v, _s.Config.UiLanguage, allowEmpty: false),
                    CaptureChanged = HotkeySpecHelper.SetInlineCaptureSuspended,
                    Display = v => string.IsNullOrEmpty(v) ? T("Not assigned") : v,
                },
                () => _s.Config.EnableHotkeys,
                HotkeysOffReason);
            return new SettingsPage
            {
                Commands = _s.PageGuideCommands(SettingsPageKey.Conversions),
                Groups = new[]
                {
                    table,
                    _s.Group("conversions/after", "After conversion",
                        _s.Option("setting.layout-after-convert", "Change layout after converting text",
                            "After a conversion, switches the active window to the layout the text now reads in, so you can carry on typing right away.",
                            SettingsAreas.LanguageSwitch, c => c.EnableLanguageSwitch, (c, v) => c.EnableLanguageSwitch = v)),
                    _s.Group("conversions/symbols", "Punctuation",
                        _s.Option("setting.convert-symbols", "Convert punctuation along with the text",
                            "A key that gives a symbol rather than a letter in both layouts says nothing about the layout it was pressed in: the Russian key behind «/» carries a full stop, and the «/» of the numeric keypad is the same everywhere and cannot be told from the ordinary one once the text is copied. While this is ticked, such symbols are converted along with the text - the way CyrFlip has always behaved. Clear it if you type them on purpose more often: «/ghbdtn» then keeps its slash instead of starting with a full stop. Symbols whose key carries a letter in the other layout (the comma, the brackets) are converted either way.",
                            SettingsAreas.ConvertSymbols, c => c.ConvertSymbols, (c, v) => c.ConvertSymbols = v)),
                    _s.Group("conversions/case", "Letter case",
                        caseEnabled,
                        caseHotkey,
                        _s.Option("setting.caps-sync", "Synchronize CapsLock after case correction",
                            "Changes the physical CapsLock state after case correction, so subsequent keystrokes match the corrected text.",
                            SettingsAreas.CapsAfter, c => c.FlipCapsLockAfter, (c, v) => c.FlipCapsLockAfter = v)),
                    _s.Group("conversions/last-word", "Last typed word",
                        _s.Option("setting.last-word-fallback", "When nothing is selected, fix the last typed word before the cursor",
                            "When you press a layout-conversion or case-fix shortcut with no selection, CyrFlip selects the single word immediately before the cursor, converts it in place, and restores your clipboard. Manual selections still take priority; terminals, read-only fields, empty fields, and positions right after spaces or punctuation are skipped.",
                            SettingsAreas.LastWordFallback, c => c.FixLastWordWhenNoSelection, (c, v) => c.FixLastWordWhenNoSelection = v)),
                },
            };
        }

        private SettingBase[] TableRows()
        {
            var rows = new List<SettingBase>
            {
                SettingsCorePages.Note(_s, "conversions.table-note", "A table of conversions: as many layout pairs as you like, each with its own hotkey. The EN ⇄ RU row on Ctrl+Shift+F12 is created on the first run - you can edit or delete it like any other. Every pair works both ways: when the second layout of the pair is active, the same shortcut converts back. Text is converted by the physical keys of the chosen layouts."),
            };
            List<LayoutConversionProfile> profiles = _s.Config.LayoutConversionProfiles;
            foreach (LayoutConversionProfile profile in profiles.ToArray())
            {
                LayoutConversionProfile row = profile;
                string pair = _s.LayoutName(row.SourceKlid) + " ⇄ " + _s.LayoutName(row.TargetKlid);
                rows.Add(_rows.Row("conversion." + row.Id, new ValueRowState(pair,
                    row.Hotkey.Length > 0 ? row.Hotkey : T("Not assigned"),
                    row.Enabled && row.Hotkey.Length > 0 ? Tone.Info : Tone.Neutral)
                {
                    LtrValue = row.Hotkey.Length > 0,
                    On = row.Enabled,
                    Toggle = ctx => Run(ctx, () => SetEnabled(row, !row.Enabled)),
                    Commands = new[]
                    {
                        new KitCommand("edit", T("Edit..."), ctx => Run(ctx, () => Edit(ctx.Session.OwnerHandle, row))) { Glyph = AppGlyphs.Edit },
                        new KitCommand("delete", T("Delete"), ctx => Run(ctx, () => Remove(ctx.Session.OwnerHandle, row))) { Glyph = AppGlyphs.Delete },
                    },
                }));
            }
            if (profiles.Count == 0)
                rows.Add(SettingsCorePages.Note(_s, "conversions.empty", "The table is empty - no shortcut converts text right now."));
            rows.Add(SettingsCorePages.Button(_s, "conversions.add", "Add conversion...", AppGlyphs.Add, "",
                ctx => Run(ctx, () => Edit(ctx.Session.OwnerHandle, null))));
            rows.Add(SettingsCorePages.Note(_s, "conversions.installed-note", "Only layouts installed in Windows work here - add the ones you need on the «Windows languages» tab. One shortcut cannot be shared by two CyrFlip actions."));
            return rows.ToArray();
        }

        private static async Task Run(CommandContext ctx, Action action)
        {
            action();
            if (ctx.Session != null) await ctx.Session.RefreshAsync();
        }

        private bool ChordIsFree(Hotkey chord, string? id, bool askAboutWindows = true)
            => ChordGuard.IsFree(null, ChordRegistry.Build(_s.Config, _s.LauncherScenarios(), LanguageHotkeys.ReadAll()),
                chord, ChordKind.Conversion, id, _s.Config.UiLanguage, _s.LayoutName, askAboutWindows);

        private void SetEnabled(LayoutConversionProfile profile, bool enabled)
        {
            // Switching a row back on is checked like assigning it (S0004 KC-6).
            if (enabled && Hotkey.TryParse(profile.Hotkey, out Hotkey chord) && !ChordIsFree(chord, profile.Id, askAboutWindows: false))
                return;
            _s.Commit(SettingsAreas.Conversions, _ => profile.Enabled = enabled);
        }

        private void Remove(IntPtr owner, LayoutConversionProfile profile)
        {
            string pair = _s.LayoutName(profile.SourceKlid) + " ⇄ " + _s.LayoutName(profile.TargetKlid);
            if (!SettingsCorePages.Ask(_s, owner, Localization.Format(T, "Delete the conversion row \"{0}\"? This cannot be undone.", pair), true))
                return;
            _s.Commit(SettingsAreas.Conversions, c => c.LayoutConversionProfiles.Remove(profile));
        }

        private void Edit(IntPtr owner, LayoutConversionProfile? existing)
        {
            List<InputLayouts.Installed> layouts = InputLayouts.ListInstalled();
            if (layouts.Count < 2) { SettingsCorePages.Warn(_s, owner, T("Install at least two layouts to create a conversion.")); return; }
            LayoutConversionProfile? profile = LayoutConversionDialogSpec.Show(owner, layouts, existing, _s.Config.UiLanguage);
            if (profile == null) return;
            if (!Hotkey.TryParse(profile.Hotkey, out Hotkey chord) || !ChordIsFree(chord, existing?.Id ?? profile.Id)) return;
            _s.Commit(SettingsAreas.Conversions, c =>
            {
                if (existing == null) { c.LayoutConversionProfiles.Add(profile); return; }
                int index = c.LayoutConversionProfiles.IndexOf(existing);
                if (index >= 0) c.LayoutConversionProfiles[index] = profile;
            });
        }
    }
}
#endif
