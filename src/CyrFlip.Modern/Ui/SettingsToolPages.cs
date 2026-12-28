#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Sza.UiKit.Model;

namespace CyrFlip.Modern.Ui
{
    /// <summary>
    /// The four tool settings pages on the kit shell (Stage D2b slice 4, CYRFLP-0172): Graphics ("Screenshots"),
    /// Launcher ("Quick launch"), TrafficLight and ExchangeServer (including the External control group of
    /// <c>SettingsForm.RemoteCommands.cs</c>), ported row for row from WinForms <c>SettingsForm</c>. Captions use the
    /// WinForms English source strings so <see cref="Localization"/> provides all 13 languages; opt-in features stay
    /// off by default and page creation performs no I/O.
    /// </summary>
    internal static class SettingsToolPages
    {
        private static bool _registered;
        private static readonly ConditionalWeakTable<SettingsShellSession, TrafficLightPage> TrafficLightPages =
            new ConditionalWeakTable<SettingsShellSession, TrafficLightPage>();

        internal static void EnsureRegistered()
        {
            if (_registered) return;
            _registered = true;
            SettingsShell.Register(SettingsPageKey.Graphics, Graphics);
            SettingsShell.Register(SettingsPageKey.Launcher, s => new LauncherPage(s).Build());
            SettingsShell.Register(SettingsPageKey.TrafficLight, s => TrafficLightPages.GetValue(s, static session => new TrafficLightPage(session)).Build());
            SettingsShell.Register(SettingsPageKey.ExchangeServer, s => new ExchangeServerPage(s).Build());
        }

        internal static Task Refresh(IPageSession? session)
            => session != null ? session.RefreshAsync() : Task.CompletedTask;

        // ---- Graphics (Screenshots) ----

        private static SettingsPage Graphics(SettingsShellSession s)
        {
            string SaveOffReason() => SettingsTextFeaturePages.WhileOffReason(s, s.Config.ScreenshotSaveEnabled, "Also save captures to a folder");
            string AnnotateOffReason() => SettingsTextFeaturePages.WhileOffReason(s, s.Config.EnableScreenshotAnnotate, "Draw on screen captures");

            TSetting GateSave<TSetting>(TSetting row) where TSetting : SettingBase
            {
                row.EnabledWhen = () => s.Config.ScreenshotSaveEnabled;
                row.DisabledReason = SaveOffReason;
                return row;
            }

            TSetting GateAnnotate<TSetting>(TSetting row) where TSetting : SettingBase
            {
                row.EnabledWhen = () => s.Config.EnableScreenshotAnnotate;
                row.DisabledReason = AnnotateOffReason;
                return row;
            }

            static string ScreenshotFolderShown(AppConfig config)
            {
                try { return new ScreenshotSaver().DisplayFolder(config.ScreenshotFolder) ?? ""; }
                catch { return config.ScreenshotFolder; }
            }

            async Task ChooseScreenshotFolderAsync(CommandContext ctx)
            {
                var dialog = new Microsoft.Win32.OpenFolderDialog
                {
                    Title = s.T("Folder for screenshots"),
                };
                string shown = ScreenshotFolderShown(s.Config);
                if (!string.IsNullOrWhiteSpace(shown) && Directory.Exists(shown))
                    dialog.InitialDirectory = shown;
                if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FolderName)) return;

                string? standard = new ScreenshotSaver().DisplayFolder("");
                string chosen = dialog.FolderName;
                s.Commit(SettingsAreas.Graphics, c => c.ScreenshotFolder =
                    standard != null && string.Equals(chosen.TrimEnd('\\'), standard.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                        ? "" : chosen);
                await Refresh(ctx.Session);
            }

            var regionChordEnabled = s.Option("group.graphics-capture",
                "Screen region capture",
                "The screen freezes, you drag a rectangle with the mouse, and the picture is on the clipboard at once. Esc or the right button cancels. One chord cannot belong to two CyrFlip actions.",
                SettingsAreas.Graphics, c => c.EnableScreenshotHotkey, (c, v) => c.EnableScreenshotHotkey = v);

            var regionHotkey = new ShortcutSetting("setting.screenshot-hotkey", s.T("Shortcut"))
            {
                Description = "",
                Keywords = new[] { s.T("Screen region capture") },
                Apply = ApplyMode.AtOnce,
                Read = () => s.Config.ScreenshotHotkey,
                Write = chord => s.Request(SettingsAreas.ScreenshotHotkeyEdit, chord),
                Format = HotkeySpecHelper.FormatKeyChord,
                Check = v => HotkeySpecHelper.ValidateChord(v, s.Config.UiLanguage, allowEmpty: false),
                CaptureChanged = HotkeySpecHelper.SetInlineCaptureSuspended,
                Display = v => string.IsNullOrEmpty(v) ? s.T("Not assigned") : v,
            };

            var regionCaptureBtn = SettingsCorePages.Button(s, "setting.screenshot-capture", "Capture a region", AppGlyphs.Screenshot,
                "The same as the tray menu item. Only the chord catches a tooltip or an open menu: a click on the tray closes them.",
                _ => { s.Request(SettingsAreas.ScreenshotCaptureRegion, null); return Task.CompletedTask; });

            var saveSwitch = s.Option("setting.screenshot-save",
                "Also save captures to a folder",
                "On by default: a capture also becomes a PNG in the folder below, so it survives the clipboard. Switch this off to use the clipboard only.",
                SettingsAreas.Graphics, c => c.ScreenshotSaveEnabled, (c, v) => c.ScreenshotSaveEnabled = v);

            var folderInfo = GateSave(new InfoSetting("setting.screenshot-folder", s.T("Folder for screenshots"))
            {
                Description = s.T("The saved pictures go here; by default it is the Windows Screenshots folder."),
                Value = () => ScreenshotFolderShown(s.Config),
                LtrValue = true,
                IsData = true,
            });

            var folderActions = GateSave(new ActionSetting("setting.screenshot-folder-actions", "")
            {
                Commands = new[]
                {
                    new KitCommand("choose", s.T("Choose folder..."), ChooseScreenshotFolderAsync)
                    { Glyph = AppGlyphs.ChooseFolder, CanRun = _ => s.Config.ScreenshotSaveEnabled },
                    new KitCommand("open", s.T("Open folder"), _ => { s.Request(SettingsAreas.ScreenshotFolderOpen, null); return Task.CompletedTask; })
                    { Glyph = AppGlyphs.Folder, CanRun = _ => s.Config.ScreenshotSaveEnabled },
                },
            });

            var folderChordEnabled = GateSave(s.Option("setting.screenshot-folder-chord",
                "Open the screenshots folder",
                "Works while saving captures to a folder is on. It opens the folder CyrFlip writes the captures into. One chord cannot be given to two CyrFlip actions.",
                SettingsAreas.Graphics, c => c.EnableScreenshotFolderHotkey, (c, v) => c.EnableScreenshotFolderHotkey = v));

            var folderHotkey = GateSave(new ShortcutSetting("setting.screenshot-folder-hotkey", s.T("Shortcut"))
            {
                Description = "",
                Keywords = new[] { s.T("Open the screenshots folder") },
                Apply = ApplyMode.AtOnce,
                Read = () => s.Config.ScreenshotFolderHotkey,
                Write = chord => s.Request(SettingsAreas.ScreenshotFolderHotkeyEdit, chord),
                Format = HotkeySpecHelper.FormatKeyChord,
                Check = v => HotkeySpecHelper.ValidateChord(v, s.Config.UiLanguage, allowEmpty: false),
                CaptureChanged = HotkeySpecHelper.SetInlineCaptureSuspended,
                Display = v => string.IsNullOrEmpty(v) ? s.T("Not assigned") : v,
            });

            var fullChordEnabled = s.Option("group.graphics-full",
                "Full screen capture",
                "One press: every display is captured as one picture, straight to the clipboard. Nothing freezes on the screen.",
                SettingsAreas.Graphics, c => c.EnableScreenshotFullHotkey, (c, v) => c.EnableScreenshotFullHotkey = v);

            var fullHotkey = new ShortcutSetting("setting.screenshot-full-hotkey", s.T("Shortcut"))
            {
                Description = "",
                Keywords = new[] { s.T("Full screen capture") },
                Apply = ApplyMode.AtOnce,
                Read = () => s.Config.ScreenshotFullHotkey,
                Write = chord => s.Request(SettingsAreas.ScreenshotFullHotkeyEdit, chord),
                Format = HotkeySpecHelper.FormatKeyChord,
                Check = v => HotkeySpecHelper.ValidateChord(v, s.Config.UiLanguage, allowEmpty: false),
                CaptureChanged = HotkeySpecHelper.SetInlineCaptureSuspended,
                Display = v => string.IsNullOrEmpty(v) ? s.T("Not assigned") : v,
            };

            var fullCaptureBtn = SettingsCorePages.Button(s, "setting.screenshot-full-capture", "Capture everything", AppGlyphs.Screenshot,
                "The same as the tray menu item \"Full screen capture\".",
                _ => { s.Request(SettingsAreas.ScreenshotCaptureFull, null); return Task.CompletedTask; });

            var annotateEnabled = s.Option("setting.screenshot-annotate",
                "Draw on screen captures",
                "Draw on the frozen capture: shapes and arrows, pen, highlighter, mosaic or blur to hide details, text callouts and numbered step badges.",
                SettingsAreas.Graphics, c => c.EnableScreenshotAnnotate, (c, v) => c.EnableScreenshotAnnotate = v);

            var annotateAreaChordEnabled = GateAnnotate(s.Option("group.graphics-annotate",
                "Area capture with drawing",
                "Capture a selected region and draw on it. One chord cannot belong to two CyrFlip actions.",
                SettingsAreas.Graphics, c => c.EnableScreenshotAnnotateAreaHotkey, (c, v) => c.EnableScreenshotAnnotateAreaHotkey = v));

            var annotateAreaHotkey = GateAnnotate(new ShortcutSetting("setting.screenshot-annotate-area-hotkey", s.T("Shortcut"))
            {
                Description = "",
                Keywords = new[] { s.T("Area capture with drawing") },
                Apply = ApplyMode.AtOnce,
                Read = () => s.Config.ScreenshotAnnotateAreaHotkey,
                Write = chord => s.Request(SettingsAreas.ScreenshotAnnotateAreaHotkeyEdit, chord),
                Format = HotkeySpecHelper.FormatKeyChord,
                Check = v => HotkeySpecHelper.ValidateChord(v, s.Config.UiLanguage, allowEmpty: false),
                CaptureChanged = HotkeySpecHelper.SetInlineCaptureSuspended,
                Display = v => string.IsNullOrEmpty(v) ? s.T("Not assigned") : v,
            });

            var annotateFullChordEnabled = GateAnnotate(s.Option("setting.screenshot-full-annotate-chord",
                "Full screen capture with drawing",
                "Capture every display as one picture and draw on it. One chord cannot belong to two CyrFlip actions.",
                SettingsAreas.Graphics, c => c.EnableScreenshotFullAnnotateHotkey, (c, v) => c.EnableScreenshotFullAnnotateHotkey = v));

            var annotateFullHotkey = GateAnnotate(new ShortcutSetting("setting.screenshot-full-annotate-hotkey", s.T("Shortcut"))
            {
                Description = "",
                Keywords = new[] { s.T("Full screen capture with drawing") },
                Apply = ApplyMode.AtOnce,
                Read = () => s.Config.ScreenshotFullAnnotateHotkey,
                Write = chord => s.Request(SettingsAreas.ScreenshotFullAnnotateHotkeyEdit, chord),
                Format = HotkeySpecHelper.FormatKeyChord,
                Check = v => HotkeySpecHelper.ValidateChord(v, s.Config.UiLanguage, allowEmpty: false),
                CaptureChanged = HotkeySpecHelper.SetInlineCaptureSuspended,
                Display = v => string.IsNullOrEmpty(v) ? s.T("Not assigned") : v,
            });

            var annotateAreaBtn = GateAnnotate(SettingsCorePages.Button(s, "setting.screenshot-annotate-area-capture", "Capture a region and draw", AppGlyphs.Screenshot,
                "The same as the \"area capture with drawing\" chord.",
                _ => { s.Request(SettingsAreas.ScreenshotAnnotateRegion, null); return Task.CompletedTask; },
                () => s.Config.EnableScreenshotAnnotate));

            var annotateFullBtn = GateAnnotate(SettingsCorePages.Button(s, "setting.screenshot-annotate-full-capture", "Capture everything and draw", AppGlyphs.Screenshot,
                "The same as the \"full screen capture with drawing\" chord.",
                _ => { s.Request(SettingsAreas.ScreenshotAnnotateFull, null); return Task.CompletedTask; },
                () => s.Config.EnableScreenshotAnnotate));

            return new SettingsPage
            {
                Commands = s.PageGuideCommands(SettingsPageKey.Graphics),
                Groups = new[]
                {
                    s.Group("graphics/capture", "Screen region capture",
                        regionChordEnabled,
                        regionHotkey,
                        regionCaptureBtn,
                        saveSwitch,
                        folderInfo,
                        folderActions,
                        folderChordEnabled,
                        folderHotkey,
                        SettingsCorePages.Note(s, "graphics.capture-note",
                            "A capture always goes to the clipboard and is not recorded in the clipboard history. It is also written as a PNG into the folder shown while saving is on (or, when that folder is unreachable, into Pictures\\Screenshots or Downloads, and CyrFlip tells you which at once). The files are not encrypted; CyrFlip never deletes or sends them anywhere. Content Windows protects (DRM video, the UAC prompt) comes out black.")),
                    s.Group("graphics/full", "Full screen capture",
                        fullChordEnabled,
                        fullHotkey,
                        fullCaptureBtn,
                        SettingsCorePages.Note(s, "graphics.full-note",
                            "All displays as one image - the whole desktop, taskbars included. Content Windows protects (DRM video, UAC) comes out black.")),
                    s.Group("graphics/annotate", "Draw on screen captures",
                        annotateEnabled,
                        annotateAreaChordEnabled,
                        annotateAreaHotkey,
                        annotateFullChordEnabled,
                        annotateFullHotkey,
                        annotateAreaBtn,
                        annotateFullBtn,
                        SettingsCorePages.Note(s, "graphics.annotate-note",
                            "Until OK nothing reaches the clipboard or the folder. Cancel or a focus loss discards the capture, drawings included.")),
                },
            };
        }
    }

    /// <summary>"Quick launch": scenario table, per-scenario shortcuts, and OneClickRunner import.</summary>
    internal sealed class LauncherPage
    {
        private readonly SettingsShellSession _s;

        internal LauncherPage(SettingsShellSession session) => _s = session;

        private string T(string english) => _s.T(english);

        private LauncherScenarioStore? Store()
            => _s.LauncherStore ?? _s.Query<LauncherScenarioStore>(SettingsAreas.LauncherStore);

        private string OffReason()
            => SettingsTextFeaturePages.WhileOffReason(_s, _s.Config.EnableScenarioLauncher, "Enable quick launch");

        private ChordRegistry Chords()
            => ChordRegistry.Build(_s.Config, Store()?.All ?? _s.LauncherScenarios(), LanguageHotkeys.ReadAll());

        private bool ChordIsFree(Hotkey chord, string? id, bool askAboutWindows = true)
            => ChordGuard.IsFree(null, Chords(), chord, ChordKind.Launcher, id, _s.Config.UiLanguage, _s.LayoutName, askAboutWindows);

        internal SettingsPage Build()
        {
            var master = new BoolSetting("setting.launcher-enabled", T("Enable quick launch"))
            {
                Description = T("Adds a scenario submenu to the tray and a taskbar icon (left-click opens the list, right-click opens the taskbar task list). While off, CyrFlip adds no tray entry or taskbar icon; saved scenarios stay on disk."),
                Apply = ApplyMode.AtOnce,
                Read = () => _s.Config.EnableScenarioLauncher,
                Write = v => _s.Request(SettingsAreas.LauncherEnabled, v),
            };

            var loadErrors = new InfoSetting("launcher.load-errors", "")
            {
                Tone = () => Tone.Warning,
                VisibleWhen = () => (Store()?.LoadErrors.Count ?? 0) > 0,
                Value = () =>
                {
                    LauncherScenarioStore? store = Store();
                    if (store == null || store.LoadErrors.Count == 0) return "";
                    return Localization.Format(T, "Unreadable files: {0}", store.LoadErrors.Count)
                        + " - " + string.Join(", ", store.LoadErrors);
                },
            };

            var list = new ListSpec<LauncherScenario>(
                "launcher.scenarios",
                sc => sc.Id.ToString("N"),
                _ => Task.FromResult<IReadOnlyList<LauncherScenario>>(
                    Store()?.All ?? (IReadOnlyList<LauncherScenario>)Array.Empty<LauncherScenario>()))
            {
                Filter = true,
                FilterText = sc => sc.Name + " " + (sc.IsYtDlp ? "yt-dlp" : sc.Path),
                DefaultCommand = "run",
                Empty = () => new EmptyState(T("No scenarios yet.")),
                Columns = new[]
                {
                    new ListColumn<LauncherScenario>("name", T("Name"), sc => sc.Name)
                    {
                        // The name tells the scenarios apart, so it takes the most width; the user can drag the dividers.
                        MinWidth = 240,
                        Weight = 3.0,
                        Required = true,
                    },
                    new ListColumn<LauncherScenario>("shortcut", T("Shortcut"), sc => sc.Hotkey)
                    {
                        MinWidth = 95,
                        Weight = 0.7,
                        LtrValue = true,
                    },
                    new ListColumn<LauncherScenario>("path", T("Path"), sc => sc.IsYtDlp ? "yt-dlp" : sc.Path)
                    {
                        MinWidth = 120,
                        Weight = 1.2,
                        LtrValue = true,
                    },
                    new ListColumn<LauncherScenario>("args", T("Arguments"), sc => sc.IsYtDlp ? sc.YtDlpFormat : sc.Arguments)
                    {
                        MinWidth = 85,
                        Weight = 0.6,
                        LtrValue = true,
                    },
                    new ListColumn<LauncherScenario>("workdir", T("Working folder"), sc => sc.IsYtDlp ? sc.YtDlpOutputFolder : sc.WorkingDirectory)
                    {
                        MinWidth = 100,
                        Weight = 0.6,
                        LtrValue = true,
                    },
                    new ListColumn<LauncherScenario>("admin", T("Admin"), sc => sc.RunAsAdmin ? T("Yes") : "")
                    {
                        MinWidth = 55,
                        Weight = 0.3,
                    },
                },
                Commands = new[]
                {
                    new KitCommand("add", T("Add..."), ctx => RunAndRefresh(ctx, () => Add(Owner(ctx))))
                    { Glyph = AppGlyphs.Add, CanRun = _ => _s.Config.EnableScenarioLauncher },
                    new KitCommand("edit", T("Edit..."), ctx => RunAndRefresh(ctx, () => Edit(Owner(ctx), Selected(ctx))))
                    { Glyph = AppGlyphs.Edit, NeedsSelection = true, SingleSelection = true, Shortcut = "F2", CanRun = _ => _s.Config.EnableScenarioLauncher },
                    new KitCommand("shortcut", T("Shortcut..."), ctx => RunAndRefresh(ctx, () => EditShortcut(Owner(ctx), Selected(ctx))))
                    { Glyph = AppGlyphs.ShortcutOverview, NeedsSelection = true, SingleSelection = true, CanRun = _ => _s.Config.EnableScenarioLauncher },
                    new KitCommand("run", T("Run"), ctx => RunScenarioAsync(Owner(ctx), Selected(ctx)))
                    { Glyph = AppGlyphs.Run, NeedsSelection = true, SingleSelection = true, CanRun = _ => _s.Config.EnableScenarioLauncher },
                    new KitCommand("clone", T("Clone"), ctx => RunAndRefresh(ctx, () => Clone(Owner(ctx), Selected(ctx))))
                    { Glyph = AppGlyphs.Copy, NeedsSelection = true, SingleSelection = true, CanRun = _ => _s.Config.EnableScenarioLauncher },
                    new KitCommand("delete", T("Delete"), ctx => RunAndRefresh(ctx, () => Remove(Owner(ctx), Selected(ctx))))
                    { Glyph = AppGlyphs.Delete, NeedsSelection = true, SingleSelection = true, Shortcut = "Delete", CanRun = _ => _s.Config.EnableScenarioLauncher },
                    new KitCommand("move-up", T("Move up"), ctx => RunAndRefresh(ctx, () => Move(Owner(ctx), Selected(ctx), -1)))
                    { Glyph = AppGlyphs.MoveUp, NeedsSelection = true, SingleSelection = true, HideCaption = true, CanRun = _ => _s.Config.EnableScenarioLauncher },
                    new KitCommand("move-down", T("Move down"), ctx => RunAndRefresh(ctx, () => Move(Owner(ctx), Selected(ctx), +1)))
                    { Glyph = AppGlyphs.MoveDown, NeedsSelection = true, SingleSelection = true, HideCaption = true, CanRun = _ => _s.Config.EnableScenarioLauncher },
                    new KitCommand("export", T("Export... (short form)"), ctx => { Export(Owner(ctx), Selected(ctx)); return Task.CompletedTask; })
                    { Glyph = AppGlyphs.Export, NeedsSelection = true, SingleSelection = true, StartsGroup = true, CanRun = _ => _s.Config.EnableScenarioLauncher },
                    new KitCommand("import", T("Import... (short form)"), ctx => RunAndRefresh(ctx, () => Import(Owner(ctx))))
                    { Glyph = AppGlyphs.Import, CanRun = _ => _s.Config.EnableScenarioLauncher },
                    new KitCommand("import-ocr", T("Import from OneClickRunner..."), ctx => RunAndRefresh(ctx, () => ImportFromOcr(Owner(ctx))))
                    { Glyph = AppGlyphs.Import, CanRun = _ => _s.Config.EnableScenarioLauncher },
                },
            };

            var listRow = new ListSetting("setting.launcher-list", T("Scenarios"))
            {
                List = list,
                SearchOnlyCaption = true,
                EnabledWhen = () => _s.Config.EnableScenarioLauncher,
                DisabledReason = OffReason,
            };

            return new SettingsPage
            {
                Commands = _s.PageGuideCommands(SettingsPageKey.Launcher),
                Groups = new[]
                {
                    _s.Group("launcher/enable", "Enable",
                        master,
                        SettingsCorePages.Note(_s, "launcher.shortcut-note",
                            "A global shortcut runs the scenario from anywhere: assign it with the Shortcut button or the row's context menu.")),
                    _s.Group("launcher/scenarios", "Scenarios",
                        loadErrors,
                        listRow,
                        SettingsCorePages.Note(_s, "launcher.shortcuts-hint",
                            "Double-click or Enter runs, F2 edits, Delete removes. Importing from OneClickRunner copies the scenarios and never changes the source files.")),
                    ScheduledGroup(),
                },
            };
        }

        // ---- Scheduled file operations (CYRFLP-0254): the switch of the worker and the ways into its windows ----

        private string ScheduledOffReason()
            => SettingsTextFeaturePages.WhileOffReason(_s, _s.Config.ScheduledWorkerEnabled, "Run scheduled file operations");

        private TSetting GateScheduled<TSetting>(TSetting row) where TSetting : SettingBase
        {
            row.EnabledWhen = () => _s.Config.ScheduledWorkerEnabled;
            row.DisabledReason = ScheduledOffReason;
            return row;
        }

        private SettingGroup ScheduledGroup()
        {
            var master = new BoolSetting("setting.scheduled-enabled", T("Run scheduled file operations"))
            {
                Description = T("Copy, move, delete, archive and back up folders on a schedule while CyrFlip runs.") + " "
                    + T("The list and windows are the same as in Fast Media Sorter.") + " "
                    + T("The shared list is stored in this folder:") + @" %USERPROFILE%\SZA\ScheduledOperations\ "
                    + T("While off, CyrFlip starts no scheduler and never reads the list."),
                Apply = ApplyMode.AtOnce,
                Read = () => _s.Config.ScheduledWorkerEnabled,
                Write = v => _s.Commit(SettingsAreas.Scheduled, c => c.ScheduledWorkerEnabled = v),
            };

            var openManager = GateScheduled(SettingsCorePages.Button(s: _s, id: "setting.scheduled-open", caption: "Open scheduled operations",
                glyph: AppGlyphs.Run, description: "",
                run: _ => { _s.Request(SettingsAreas.ScheduledManagerOpen, null); return Task.CompletedTask; },
                canRun: () => _s.Config.ScheduledWorkerEnabled));

            var openJournal = GateScheduled(SettingsCorePages.Button(s: _s, id: "setting.scheduled-journal", caption: "Open the history",
                glyph: AppGlyphs.Run, description: "",
                run: _ => { _s.Request(SettingsAreas.ScheduledJournalOpen, null); return Task.CompletedTask; },
                canRun: () => _s.Config.ScheduledWorkerEnabled));

            var openRemote = GateScheduled(SettingsCorePages.Button(s: _s, id: "setting.scheduled-remote-open", caption: "Remote schedules...",
                glyph: AppGlyphs.Run,
                description: "List, edit, run, pause, delete and view history of schedules on another online device of your exchange account.",
                run: _ => { _s.Request(SettingsAreas.ScheduledRemoteOpen, null); return Task.CompletedTask; },
                canRun: () => _s.Config.ScheduledWorkerEnabled));

            var remoteConsent = GateScheduled(new ChoiceSetting("setting.scheduled-remote-consent", T("Requests to manage schedules from other devices"))
            {
                Description = T("Decides what CyrFlip does when another device of your exchange account asks to change or run scheduled operations here."),
                Style = ChoiceStyle.DropDown,
                Apply = ApplyMode.AtOnce,
                Choices = () => new[]
                {
                    new ChoiceItem(AppConfig.ScheduledRemoteConsentAsk, T("Ask every time")),
                    new ChoiceItem(AppConfig.ScheduledRemoteConsentAlways, T("Always allow")),
                    new ChoiceItem(AppConfig.ScheduledRemoteConsentNever, T("Never allow")),
                },
                Read = () => AppConfig.NormalizeScheduledRemoteConsent(_s.Config.ScheduledRemoteConsent),
                Write = v => _s.Commit(SettingsAreas.Scheduled, c => c.ScheduledRemoteConsent = AppConfig.NormalizeScheduledRemoteConsent(v)),
            });

            var chordEnabled = GateScheduled(new BoolSetting("setting.scheduled-chord", T("Scheduled operations"))
            {
                Description = T("Opens the scheduled operations window from anywhere."),
                Apply = ApplyMode.AtOnce,
                Read = () => _s.Config.EnableScheduledManagerHotkey,
                Write = v => _s.Commit(SettingsAreas.Scheduled, c => c.EnableScheduledManagerHotkey = v),
            });

            var hotkey = GateScheduled(new ShortcutSetting("setting.scheduled-hotkey", T("Shortcut"))
            {
                Description = "",
                Keywords = new[] { T("Scheduled operations") },
                Apply = ApplyMode.AtOnce,
                Read = () => _s.Config.ScheduledManagerHotkey,
                Write = chord => _s.Request(SettingsAreas.ScheduledHotkeyEdit, chord),
                Format = HotkeySpecHelper.FormatKeyChord,
                Check = v => HotkeySpecHelper.ValidateChord(v, _s.Config.UiLanguage, allowEmpty: false),
                CaptureChanged = HotkeySpecHelper.SetInlineCaptureSuspended,
                Display = v => string.IsNullOrEmpty(v) ? T("Not assigned") : v,
            });

            // SIBLING-INVOCATION rule 3: FileDO absent is one "get it" offer - winget, then a direct download. Off,
            // FileDO is not looked for (the first condition short-circuits).
            bool FileDoMissing() => _s.Config.ScheduledWorkerEnabled && !CyrFlip.Modern.Host.FileDoFinder.Shared.Installed;
            var fileDoNote = new InfoSetting("launcher.scheduled-filedo", "")
            {
                Value = () => T("FileDO is not installed, so filling free space, backups and restoring them cannot run.") + " "
                    + T("Install it with: winget install SerZhyAle.FileDO - or download it."),
                Tone = () => Tone.Warning,
            };
            fileDoNote.VisibleWhen = FileDoMissing;
            var fileDoGet = SettingsCorePages.Button(s: _s, id: "launcher.scheduled-filedo-get", caption: "Download FileDO",
                glyph: AppGlyphs.Import, description: "",
                run: _ => { OpenFileDoDownload(); return Task.CompletedTask; });
            fileDoGet.VisibleWhen = FileDoMissing;

            var serviceSwitch = GateScheduled(new BoolSetting("setting.scheduled-service", T("Run my list when I am not signed in"))
            {
                Description = T("Registers a Windows service under your account so scheduled operations run even when you are signed out.") + " "
                    + T(ScheduledServiceMessages.PasswordHint),
                Apply = ApplyMode.AtOnce,
                VisibleWhen = () => !PackageInfo.IsPackaged,
                Read = () => IsScheduledServiceRegistered(),
                Write = v =>
                {
                    // SCHEDULED-OPERATIONS rule 31: the rights the service gets are explained before registration.
                    if (v && !SettingsCorePages.Ask(_s, IntPtr.Zero, ScheduledServiceMessages.RightsWarning(x => T(x)), false))
                    {
                        _s.Request(SettingsAreas.ScheduledServiceState, null);
                        return;
                    }
                    // Both take the program's folder name; the second argument is the list's folder (default).
                    RunServiceAction(v ? "register" : "remove", () => v
                        ? Sza.ScheduledKit.ScheduledServiceRegistration.Register(CyrFlip.Modern.Host.CyrFlipScheduledHost.ProductId)
                        : Sza.ScheduledKit.ScheduledServiceRegistration.Remove(CyrFlip.Modern.Host.CyrFlipScheduledHost.ProductId));
                },
            });
            serviceSwitch.EnabledWhen = () => _s.Config.ScheduledWorkerEnabled && !_serviceBusy;
            serviceSwitch.DisabledReason = () => _serviceBusy ? T(ScheduledServiceMessages.Working) : ScheduledOffReason();

            var serviceOutcome = new InfoSetting("launcher.scheduled-service-outcome", "")
            {
                Value = () => _serviceOutcome,
                Tone = () => Tone.Warning,
            };
            serviceOutcome.VisibleWhen = () => !PackageInfo.IsPackaged && _serviceOutcome.Length > 0;

            var servicePasswordNote = SettingsCorePages.Note(_s, "launcher.scheduled-service-password-note",
                "The service needs your new Windows password.",
                Tone.Warning);
            servicePasswordNote.VisibleWhen = () => !PackageInfo.IsPackaged && _s.Config.ScheduledWorkerEnabled
                && Sza.ScheduledKit.ScheduledServiceRegistration.QueryStatus().State == Sza.ScheduledKit.ScheduledServicePageState.CannotLogOn;

            var updateServicePassword = GateScheduled(SettingsCorePages.Button(s: _s, id: "setting.scheduled-service-password", caption: "Update service password",
                glyph: AppGlyphs.Run, description: "",
                run: _ =>
                {
                    RunServiceAction("password", () => Sza.ScheduledKit.ScheduledServiceRegistration.UpdatePassword(
                        CyrFlip.Modern.Host.CyrFlipScheduledHost.ProductId));
                    return Task.CompletedTask;
                },
                canRun: () => _s.Config.ScheduledWorkerEnabled && !_serviceBusy && IsScheduledServiceRegistered()));
            updateServicePassword.VisibleWhen = () => !PackageInfo.IsPackaged && IsScheduledServiceRegistered();

            var removeService = GateScheduled(SettingsCorePages.Button(s: _s, id: "setting.scheduled-service-remove", caption: "Remove service",
                glyph: AppGlyphs.Run, description: "",
                run: _ =>
                {
                    RunServiceAction("remove", () => Sza.ScheduledKit.ScheduledServiceRegistration.Remove(
                        CyrFlip.Modern.Host.CyrFlipScheduledHost.ProductId));
                    return Task.CompletedTask;
                },
                canRun: () => _s.Config.ScheduledWorkerEnabled && !_serviceBusy && IsScheduledServiceRegistered()));
            removeService.VisibleWhen = () => !PackageInfo.IsPackaged && IsScheduledServiceRegistered();

            // CYRFLP-0397: when the schedule switch and an existing exchange account's declared schedule-v1 capability
            // differ on a server that carries schedule, offer re-sign-in right here without forcing a trip to another page.
            ExchangeAccountEntry? FirstScheduleReenrollAccount()
                => _s.Config.EnableExchangeClipboard
                    ? _s.Config.ExchangeClipboardAccounts.FirstOrDefault(e => e.NeedsScheduleReenroll(_s.Config.DeclareScheduleCapability))
                    : null;

            var scheduleReenrollNote = new InfoSetting("launcher.scheduled-reenroll-note", "")
            {
                Value = () =>
                {
                    ExchangeAccountEntry? entry = FirstScheduleReenrollAccount();
                    return entry != null
                        ? ExchangeMessages.SignInReason(entry, T, _s.Config.DeclareScheduleCapability).What
                        : "";
                },
                Tone = () => Tone.Warning,
            };
            scheduleReenrollNote.VisibleWhen = () => FirstScheduleReenrollAccount() != null;

            var scheduleReenrollBtn = SettingsCorePages.Button(s: _s, id: "launcher.scheduled-reenroll-btn", caption: "Sign in again..",
                glyph: AppGlyphs.Edit, description: "",
                run: async ctx =>
                {
                    ExchangeAccountEntry? entry = FirstScheduleReenrollAccount();
                    if (entry == null) return;
                    IntPtr owner = ctx.Session?.OwnerHandle ?? IntPtr.Zero;
                    ExchangeAccountEntry? updated = ExchangeAccountDialogSpec.Show(owner, _s.Config.UiLanguage,
                        _s.Config.ExchangeClipboardAccounts, entry, declareSchedule: _s.Config.DeclareScheduleCapability);
                    if (updated == null) return;
                    _s.Config.SaveExchangeAccounts();
                    _s.Commit(SettingsAreas.ExchangeClipboard, _ => { });
                    await SettingsToolPages.Refresh(ctx.Session);
                },
                canRun: () => FirstScheduleReenrollAccount() != null);
            scheduleReenrollBtn.VisibleWhen = () => FirstScheduleReenrollAccount() != null;

            return _s.Group("launcher/scheduled", "Scheduled file operations",
                master, scheduleReenrollNote, scheduleReenrollBtn, fileDoNote, fileDoGet, openManager, openJournal, openRemote, remoteConsent, chordEnabled, hotkey,
                serviceSwitch, serviceOutcome, servicePasswordNote, updateServicePassword, removeService);
        }

        private volatile bool _serviceBusy;
        private volatile string _serviceOutcome = "";

        /// <summary>
        /// One service action of the person (CYRFLP-0384), off the UI thread: the elevated helper waits for two
        /// Windows prompts, and the UI thread carries the keyboard hook. A refusal is shown and logged.
        /// </summary>
        private void RunServiceAction(string verb, Func<Sza.ScheduledKit.ScheduledServiceResult> action)
        {
            if (_serviceBusy) return;
            _serviceBusy = true;
            _serviceOutcome = "";
            _s.Request(SettingsAreas.ScheduledServiceState, null);
            string language = _s.Config.UiLanguage;
            _ = Task.Run(() =>
            {
                try
                {
                    var result = action();
                    Sza.ScheduledKit.ScheduledKitHost.Current.Log($"Scheduled service {verb}: {result.ExitCode} - {result.Message}");
                    _serviceOutcome = ScheduledServiceMessages.Describe(language, result.Success, result.ExitCode);
                }
                catch (Exception ex)
                {
                    Sza.ScheduledKit.ScheduledKitHost.Current.Log($"Scheduled service {verb}: {ex.GetType().Name} - {ex.Message}");
                    _serviceOutcome = ScheduledServiceMessages.Describe(language, false, ex.HResult & 0xFFFF);
                }
                finally
                {
                    _serviceBusy = false;
                    _s.Request(SettingsAreas.ScheduledServiceState, null);
                }
            });
        }

        private bool IsScheduledServiceRegistered()
        {
            // While the worker is off nothing of the list is read (C15).
            if (!_s.Config.ScheduledWorkerEnabled) return false;
            var state = Sza.ScheduledKit.ScheduledServiceRegistration.QueryStatus().State;
            return state == Sza.ScheduledKit.ScheduledServicePageState.Running
                || state == Sza.ScheduledKit.ScheduledServicePageState.Starting
                || state == Sza.ScheduledKit.ScheduledServicePageState.Stopped
                || state == Sza.ScheduledKit.ScheduledServicePageState.CannotLogOn
                || state == Sza.ScheduledKit.ScheduledServicePageState.Stopping;
        }

        private const string FileDoDownloadUrl = "https://github.com/SerZhyAle/FileDO/releases/latest";

        private static void OpenFileDoDownload()
        {
            try { using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(FileDoDownloadUrl) { UseShellExecute = true })) { } }
            catch { /* the shell refused: the note beside the button still names the winget command */ }
        }

        private static IntPtr Owner(CommandContext ctx) => ctx.Session?.OwnerHandle ?? IntPtr.Zero;

        private static LauncherScenario? Selected(CommandContext ctx)
            => ctx.SelectedRows.Count > 0 ? ctx.SelectedRows[0] as LauncherScenario : null;

        private static async Task RunAndRefresh(CommandContext ctx, Action action)
        {
            action();
            await SettingsToolPages.Refresh(ctx.Session);
        }

        private bool ReportSave(IntPtr owner, Exception? failure, Action? retry = null)
        {
            if (failure == null) return true;
            if (SettingsCorePages.Fail(_s, owner, FailureCause.Describe(failure, _s.Config.UiLanguage), retry != null) && retry != null)
                retry();
            return false;
        }

        private void NotifyChanged() => _s.Request(SettingsAreas.LauncherScenarios, null);

        private bool LauncherHotkeyIsFree(LauncherScenario scenario)
        {
            if (scenario.Hotkey.Length == 0) return true;
            if (!Hotkey.TryParse(scenario.Hotkey, out Hotkey chord)) return true;
            return ChordIsFree(chord, scenario.Id.ToString());
        }

        private bool StripClashingHotkey(IntPtr owner, LauncherScenarioStore store, LauncherScenario scenario)
            => LauncherMigration.StripClashingHotkey(store, scenario, Chords(), failure => ReportSave(owner, failure));

        private void Add(IntPtr owner)
        {
            LauncherScenarioStore? store = Store();
            if (store == null) return;
            LauncherScenario? created = LauncherScenarioDialogSpec.Show(owner, null, _s.Config.UiLanguage,
                chord => ChordIsFree(chord, null));
            if (created == null || !LauncherHotkeyIsFree(created)) return;
            SaveNew(owner, store, created);
        }

        private void SaveNew(IntPtr owner, LauncherScenarioStore store, LauncherScenario scenario)
        {
            if (!ReportSave(owner, store.Add(scenario), () => SaveNew(owner, store, scenario))) return;
            NotifyChanged();
        }

        private void Edit(IntPtr owner, LauncherScenario? selected)
        {
            LauncherScenarioStore? store = Store();
            if (store == null || selected == null) return;
            LauncherScenario? edited = LauncherScenarioDialogSpec.Show(owner, selected, _s.Config.UiLanguage,
                chord => ChordIsFree(chord, selected.Id.ToString()));
            if (edited == null || !LauncherHotkeyIsFree(edited)) return;
            SaveEdited(owner, store, edited);
        }

        private void SaveEdited(IntPtr owner, LauncherScenarioStore store, LauncherScenario scenario)
        {
            if (!ReportSave(owner, store.Update(scenario), () => SaveEdited(owner, store, scenario))) return;
            NotifyChanged();
        }

        private void EditShortcut(IntPtr owner, LauncherScenario? selected)
        {
            LauncherScenarioStore? store = Store();
            if (store == null || selected == null) return;
            string start = Hotkey.TryParse(selected.Hotkey, out Hotkey current) ? current.Display : selected.Hotkey;
            string? captured = HotkeyDialogSpec.Show(owner, start, T("Scenario launch shortcut"), _s.Config.UiLanguage);
            if (captured == null) return;
            if (!Hotkey.TryParse(captured, out Hotkey next)
                || !ChordIsFree(next, selected.Id.ToString())) return;
            LauncherScenario edited = selected.Clone();
            edited.Hotkey = next.Display;
            SaveEdited(owner, store, edited);
        }

        private void Clone(IntPtr owner, LauncherScenario? selected)
        {
            LauncherScenarioStore? store = Store();
            if (store == null || selected == null) return;
            LauncherScenario clone = selected.Clone();
            clone.Id = Guid.NewGuid();
            clone.Filename = string.Empty;
            clone.Hotkey = string.Empty;
            clone.Name = Localization.Format(T, "{0} (copy)", selected.Name);
            SaveNew(owner, store, clone);
        }

        private void Remove(IntPtr owner, LauncherScenario? selected)
        {
            LauncherScenarioStore? store = Store();
            if (store == null || selected == null) return;
            if (!SettingsCorePages.Ask(_s, owner, Localization.Format(T, "Remove the scenario \"{0}\"?", selected.Name), danger: true))
                return;
            DeleteScenario(owner, store, selected);
        }

        private void DeleteScenario(IntPtr owner, LauncherScenarioStore store, LauncherScenario selected)
        {
            string? failure = store.Remove(selected.Id, T);
            if (failure != null)
            {
                if (SettingsCorePages.Fail(_s, owner, Localization.Format(T, "Could not delete scenario \"{0}\": {1}", selected.Name, failure), true))
                    DeleteScenario(owner, store, selected);
                return;
            }
            NotifyChanged();
        }

        private void Move(IntPtr owner, LauncherScenario? selected, int direction)
        {
            LauncherScenarioStore? store = Store();
            if (store == null || selected == null) return;
            if (!ReportSave(owner, store.Move(selected.Id, direction), () => Move(owner, selected, direction))) return;
            NotifyChanged();
        }

        private async Task RunScenarioAsync(IntPtr owner, LauncherScenario? selected)
        {
            if (selected == null) return;
            string name = selected.Name;
            LauncherLaunchResult result;
            try
            {
                result = await LauncherExecution.LaunchAsync(selected, T,
                    () => YtDlpLinkDialogSpec.Show(owner, _s.Config.UiLanguage, out string? link) ? link : null);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                result = LauncherLaunchResult.Fail(FailureCause.Describe(ex, _s.Config.UiLanguage));
            }
            if (!result.Success && !result.Cancelled)
            {
                if (SettingsCorePages.Fail(_s, owner, Localization.Format(T, "Couldn't start \"{0}\": {1}", name, result.ErrorMessage), true))
                    await RunScenarioAsync(owner, selected);
            }
        }

        private void Export(IntPtr owner, LauncherScenario? selected)
        {
            LauncherScenarioStore? store = Store();
            if (store == null || selected == null) return;
            string suggested = selected.Name;
            foreach (char c in Path.GetInvalidFileNameChars()) suggested = suggested.Replace(c, '_');
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "XML|*.xml|*.*|*.*",
                Title = T("Export scenario to XML"),
                FileName = (suggested.Trim().Length == 0 ? "scenario" : suggested.Trim()) + ".xml",
            };
            if (dialog.ShowDialog() != true) return;
            try
            {
                store.Export(selected, dialog.FileName);
                ConfirmDialogSpec.Show(owner, _s.Config.UiLanguage,
                    Localization.Format(T, "Scenario \"{0}\" exported.", selected.Name), 0, 64, false);
            }
            catch (Exception ex)
            {
                if (SettingsCorePages.Fail(_s, owner, Localization.Format(T, "Export failed: {0}", FailureCause.Describe(ex, _s.Config.UiLanguage)), true))
                    Export(owner, selected);
            }
        }

        private void Import(IntPtr owner)
        {
            LauncherScenarioStore? store = Store();
            if (store == null) return;
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "XML|*.xml|*.*|*.*",
                Title = T("Select a scenario XML file"),
            };
            if (dialog.ShowDialog() != true) return;
            LauncherScenario? imported = store.Import(dialog.FileName, out Exception? error);
            if (imported == null)
            {
                if (error is ScenarioFormatException)
                    SettingsCorePages.Warn(_s, owner, T("This file is not a scenario in a format this version of CyrFlip understands. It may have been written by a newer version - update CyrFlip."));
                else if (SettingsCorePages.Fail(_s, owner, Localization.Format(T, "Import failed: {0}", FailureCause.Describe(error, _s.Config.UiLanguage)), true))
                    Import(owner);
                return;
            }
            bool chordDropped = StripClashingHotkey(owner, store, imported);
            NotifyChanged();
            string message = Localization.Format(T, "Imported scenario \"{0}\".", imported.Name);
            if (chordDropped) message += "\n" + T("Its shortcut is already taken, so it was not carried over.");
            ConfirmDialogSpec.Show(owner, _s.Config.UiLanguage, message, 0, 64, false);
        }

        private void ImportFromOcr(IntPtr owner)
        {
            LauncherScenarioStore? store = Store();
            if (store == null) return;
            if (!LauncherMigration.SourceExists())
            {
                ConfirmDialogSpec.Show(owner, _s.Config.UiLanguage, T("No OneClickRunner scenarios were found."), 0, 64, false);
                return;
            }
            LauncherMigration.Result result = LauncherMigration.Import(store, chords: Chords);
            NotifyChanged();
            string summary = Localization.Format(T, "Scenarios imported: {0}.", result.Imported);
            if (result.AlreadyPresent > 0)
                summary += "\n" + Localization.Format(T, "Already imported earlier: {0}.", result.AlreadyPresent);
            if (result.Skipped.Count > 0)
                summary += "\n" + Localization.Format(T, "Corrupt files skipped: {0}.", result.Skipped.Count)
                    + "\n" + string.Join(", ", result.Skipped);
            if (result.NewIds > 0)
                summary += "\n" + Localization.Format(T, "New ids assigned because of collisions: {0}.", result.NewIds);
            if (result.ChordsDropped > 0)
                summary += "\n" + Localization.Format(T, "Shortcuts already taken, so not carried over: {0}.", result.ChordsDropped);
            foreach (var failure in result.SaveFailures)
                summary += "\n" + failure.Key + ": " + FailureCause.Describe(failure.Value, _s.Config.UiLanguage);
            ConfirmDialogSpec.Show(owner, _s.Config.UiLanguage, summary, 0, result.SaveFailures.Count > 0 ? 48 : 64, false);
        }
    }

    /// <summary>"Availability traffic light": board settings, smart-add target list, and change history.</summary>
    internal sealed class TrafficLightPage
    {
        private readonly SettingsShellSession _s;
        private readonly ValueRows _rows = new ValueRows();
        private readonly List<string> _lastAdded = new List<string>();
        private string _addText = "";
        private string _addStatus = "";
        private CancellationTokenSource? _adding;

        internal TrafficLightPage(SettingsShellSession session) => _s = session;

        private string T(string english) => _s.T(english);

        private string OffReason()
            => SettingsTextFeaturePages.WhileOffReason(_s, _s.Config.EnableTrafficLight, "Enable the availability traffic light");

        private TSetting Gate<TSetting>(TSetting row) where TSetting : SettingBase
        {
            row.EnabledWhen = () => _s.Config.EnableTrafficLight;
            row.DisabledReason = OffReason;
            return row;
        }

        private void CommitAndPresent(string settingName, Action<AppConfig> edit)
        {
            _s.Commit(SettingsAreas.TrafficLight, edit);
            if (TrafficLightPresentation.ShowsBoard(settingName, _s.Config))
                _s.Request(SettingsAreas.TrafficLightResult, null);
        }

        private void NotifyTargetsChanged()
        {
            _s.Request(SettingsAreas.TrafficLightTargets, null);
            if (TrafficLightPresentation.ShowsBoard(nameof(AppConfig.TrafficLightTargets), _s.Config))
                _s.Request(SettingsAreas.TrafficLightResult, null);
        }

        internal SettingsPage Build()
        {
            _s.TrafficLightAddSubmit = SubmitFromField;
            _s.TrafficLightAddCancel = TryCancelAdd;

            var master = new BoolSetting("setting.traffic-light", T("Enable the availability traffic light"))
            {
                Description = T("While off, there is no timer, no shortcut, no tray item and no window, and CyrFlip makes no network checks."),
                Apply = ApplyMode.AtOnce,
                Read = () => _s.Config.EnableTrafficLight,
                Write = v => CommitAndPresent(nameof(AppConfig.EnableTrafficLight), c => c.EnableTrafficLight = v),
            };

            var chordEnabled = Gate(new BoolSetting("setting.traffic-light-chord", T("Shortcut to show the board"))
            {
                Description = T("Shows the board and gives it focus; press again to hide. On the board: arrows, Enter, F5, Esc."),
                Apply = ApplyMode.AtOnce,
                Read = () => _s.Config.EnableTrafficLightHotkey,
                Write = v => CommitAndPresent(nameof(AppConfig.EnableTrafficLightHotkey), c => c.EnableTrafficLightHotkey = v),
            });

            var hotkey = Gate(new ShortcutSetting("setting.traffic-light-hotkey", T("Shortcut"))
            {
                Description = "",
                Keywords = new[] { T("Availability traffic light"), T("Shortcut to show the board") },
                Apply = ApplyMode.AtOnce,
                Read = () => _s.Config.TrafficLightHotkey,
                Write = chord => _s.Request(SettingsAreas.TrafficLightHotkeyEdit, chord),
                Format = HotkeySpecHelper.FormatKeyChord,
                Check = v => HotkeySpecHelper.ValidateChord(v, _s.Config.UiLanguage, allowEmpty: false),
                CaptureChanged = HotkeySpecHelper.SetInlineCaptureSuspended,
                Display = v => string.IsNullOrEmpty(v) ? T("Not assigned") : v,
            });

            var showAtStart = Gate(new BoolSetting("setting.traffic-light-start", T("Open the board when CyrFlip starts"))
            {
                Description = T("On: the board appears at every start. Off: it reopens only if it was open when CyrFlip last closed."),
                Apply = ApplyMode.AtOnce,
                Read = () => _s.Config.TrafficLightShowAtStart,
                Write = v => CommitAndPresent(nameof(AppConfig.TrafficLightShowAtStart), c => c.TrafficLightShowAtStart = v),
            });

            var pinned = Gate(new BoolSetting("setting.traffic-light-pin", T("Keep the board on top of other windows"))
            {
                Description = T("The board stays on top in a corner; drag it anywhere. It is hidden from screenshots and screen sharing."),
                Apply = ApplyMode.AtOnce,
                Read = () => _s.Config.TrafficLightPinned,
                Write = v => CommitAndPresent(nameof(AppConfig.TrafficLightPinned), c => c.TrafficLightPinned = v),
            });

            var tileSize = Gate(new ChoiceSetting("setting.traffic-light-tile-size", T("Tile size:"))
            {
                Description = T("Microscopic: half-size squares without buttons; drag to move, double-click for settings. Small: bare squares without labels (hover for name). Medium and Large: label and detail."),
                Style = ChoiceStyle.DropDown,
                Apply = ApplyMode.AtOnce,
                Choices = () => new[]
                {
                    new ChoiceItem("micro", T("Microscopic (tiles)")),
                    new ChoiceItem("0", T("Small (tiles)")),
                    new ChoiceItem("1", T("Medium (tiles)")),
                    new ChoiceItem("2", T("Large (tiles)")),
                },
                Read = () => _s.Config.TrafficLightTileSize == AppConfig.MicroscopicTrafficLightTileSize
                    ? "micro"
                    : Math.Max(0, Math.Min(2, _s.Config.TrafficLightTileSize)).ToString(CultureInfo.InvariantCulture),
                Write = token =>
                {
                    int size = token == "micro" ? AppConfig.MicroscopicTrafficLightTileSize
                        : int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
                            ? Math.Max(0, Math.Min(2, parsed))
                            : 0;
                    CommitAndPresent(nameof(AppConfig.TrafficLightTileSize), c => c.TrafficLightTileSize = size);
                },
            });

            var columns = Gate(new NumberSetting("setting.traffic-light-columns", T("Columns:"))
            {
                Description = T("Columns: the board puts this many tiles in a row; the rows follow from the number of targets."),
                Minimum = AppConfig.MinTrafficLightColumns,
                Maximum = AppConfig.MaxTrafficLightColumns,
                Increment = 1,
                Apply = ApplyMode.AtOnce,
                Read = () => SettingsTextFeaturePages.Clamp(_s.Config.TrafficLightColumns, AppConfig.MinTrafficLightColumns, AppConfig.MaxTrafficLightColumns),
                Write = v => CommitAndPresent(nameof(AppConfig.TrafficLightColumns),
                    c => c.TrafficLightColumns = SettingsTextFeaturePages.Clamp(v, AppConfig.MinTrafficLightColumns, AppConfig.MaxTrafficLightColumns)),
            });

            var transparency = Gate(new SliderSetting("setting.traffic-light-transparency", T("Board window transparency:"))
            {
                Description = T("Board window transparency: 0 is a solid window, 100 leaves only the buttons and the tiles visible. Applied immediately."),
                Apply = ApplyMode.AtOnce,
                Live = true,
                Minimum = 0,
                Maximum = 100,
                TickEvery = 10,
                ValueText = v => v.ToString(CultureInfo.InvariantCulture) + "%",
                Read = () => SettingsTextFeaturePages.Clamp(_s.Config.TrafficLightWindowTransparency, 0, 100),
                Write = v => CommitAndPresent(nameof(AppConfig.TrafficLightWindowTransparency),
                    c => c.TrafficLightWindowTransparency = SettingsTextFeaturePages.Clamp(v, 0, 100)),
            });

            var showBoard = Gate(SettingsCorePages.Button(s: _s, id: "setting.traffic-light-show", caption: "Show the board",
                glyph: AppGlyphs.Run, description: "",
                run: _ => { _s.Request(SettingsAreas.TrafficLightOpen, null); return Task.CompletedTask; },
                canRun: () => _s.Config.EnableTrafficLight));

            var targetsGroup = new SettingGroup("trafficlight/targets", T("Targets"))
            {
                Collapsible = true,
                InitiallyOpen = true,
                DynamicRows = TargetRows,
            };

            var historyActions = Gate(new ActionSetting("setting.traffic-light-history-actions", "")
            {
                Commands = new[]
                {
                    new KitCommand("open", T("Open the history file"), _ => { _s.Request(SettingsAreas.TrafficLightHistory, "open"); return Task.CompletedTask; })
                    { Glyph = AppGlyphs.ChooseFile, CanRun = _ => _s.Config.EnableTrafficLight },
                    new KitCommand("folder", T("Show in folder"), _ => { _s.Request(SettingsAreas.TrafficLightHistory, "folder"); return Task.CompletedTask; })
                    { Glyph = AppGlyphs.ChooseFolder, CanRun = _ => _s.Config.EnableTrafficLight },
                    new KitCommand("clear", T("Clear the history..."), _ => { _s.Request(SettingsAreas.TrafficLightHistory, "clear"); return Task.CompletedTask; })
                    { Glyph = AppGlyphs.ClearAll, CanRun = _ => _s.Config.EnableTrafficLight },
                },
            });

            return new SettingsPage
            {
                Commands = _s.PageGuideCommands(SettingsPageKey.TrafficLight),
                Groups = new[]
                {
                    _s.Group("trafficlight/switches", "Main switches", master),
                    _s.Group("trafficlight/module", "Board",
                        chordEnabled, hotkey, showAtStart, pinned, tileSize, columns, transparency, showBoard),
                    targetsGroup,
                    _s.Group("trafficlight/history", "Change history",
                        SettingsCorePages.Note(_s, "trafficlight.history-note",
                            "A plain text file of state changes for marked targets. It holds addresses and never goes into a log archive."),
                        historyActions),
                },
            };
        }

        private SettingBase[] TargetRows()
        {
            var rows = new List<SettingBase>
            {
                SettingsCorePages.Note(_s, "trafficlight.add-hint",
                    "Type an address, name, folder or drive; CyrFlip works out what it is. Enter adds, Shift+Enter opens details."),
                Gate(new TextSetting("setting.traffic-light-add", T("Address"))
                {
                    Apply = ApplyMode.AtOnce,
                    Lines = 1,
                    LtrValue = true,
                    Read = () => _addText,
                    Write = SetAddText,
                }),
                Gate(new ActionSetting("trafficlight.add-actions", "")
                {
                    Commands = new[]
                    {
                        new KitCommand("add", T("Add"), ctx => AddFromFieldAsync(ctx, details: false))
                        { Glyph = AppGlyphs.Add, CanRun = _ => _s.Config.EnableTrafficLight && _adding == null },
                        new KitCommand("details", T("Details..."), ctx => AddFromFieldAsync(ctx, details: true))
                        { Glyph = AppGlyphs.Edit, CanRun = _ => _s.Config.EnableTrafficLight && _adding == null },
                        new KitCommand("skip", T("Cancel"), _ => { CancelAdd(); return Task.CompletedTask; })
                        { Glyph = AppGlyphs.Cancel, Visible = () => _adding != null, CanRun = _ => _adding != null },
                        new KitCommand("undo", T("Undo the addition"), ctx => RunAndRefresh(ctx, UndoAdd))
                        { Glyph = AppGlyphs.Undo, Visible = () => _lastAdded.Count > 0, CanRun = _ => _s.Config.EnableTrafficLight && _lastAdded.Count > 0 },
                    },
                }),
                new InfoSetting("trafficlight.add-status", "")
                {
                    Value = () => _addStatus,
                    VisibleWhen = () => _addStatus.Length > 0,
                },
            };

            List<TrafficLightTile> tiles = Tiles();
            List<TrafficLightTarget> ordered = TrafficLightTargetList.InOrder(_s.Config.TrafficLightTargets);
            for (int i = 0; i < ordered.Count; i++)
            {
                TrafficLightTarget target = ordered[i];
                int index = i;
                int count = ordered.Count;
                TrafficLightTile? tile = tiles.FirstOrDefault(t => t.Target.Id == target.Id);
                string caption = TrafficLightText.Caption(target);
                string desc = string.Join(" · ", new[]
                {
                    TrafficLightText.KindWord(target.Kind, T),
                    // A target without a name of its own is already captioned with its address.
                    target.Address == caption ? "" : target.Address,
                    IntervalText(target),
                    CheckedText(tile),
                }.Where(part => part.Length > 0));
                rows.Add(Gate(_rows.Row("tl." + target.Id, new ValueRowState(caption,
                    target.Enabled ? StateText(tile) : T("Off"), StateTone(target, tile))
                {
                    Detail = desc,
                    On = target.Enabled,
                    Toggle = ctx => RunAndRefresh(ctx, () =>
                    {
                        target.Enabled = !target.Enabled;
                        NotifyTargetsChanged();
                    }),
                    Commands = new[]
                    {
                        new KitCommand("edit", T("Edit..."), ctx => RunAndRefresh(ctx, () => EditTarget(ctx.Session?.OwnerHandle ?? IntPtr.Zero, target)))
                        { Glyph = AppGlyphs.Edit, CanRun = _ => _s.Config.EnableTrafficLight },
                        new KitCommand("up", T("Up"), ctx => RunAndRefresh(ctx, () => MoveTarget(target, -1)))
                        { Glyph = AppGlyphs.MoveUp, HideCaption = true, CanRun = _ => _s.Config.EnableTrafficLight && index > 0 },
                        new KitCommand("down", T("Down"), ctx => RunAndRefresh(ctx, () => MoveTarget(target, +1)))
                        { Glyph = AppGlyphs.MoveDown, HideCaption = true, CanRun = _ => _s.Config.EnableTrafficLight && index < count - 1 },
                        new KitCommand("delete", T("Delete"), ctx => RunAndRefresh(ctx, () => RemoveTarget(ctx.Session?.OwnerHandle ?? IntPtr.Zero, target)))
                        { Glyph = AppGlyphs.Delete, CanRun = _ => _s.Config.EnableTrafficLight },
                    },
                })));
            }

            if (ordered.Count == 0)
            {
                rows.Add(SettingsCorePages.Note(_s, "trafficlight.empty",
                    "There are no targets yet - type an address in the field above and press Enter."));
            }

            rows.Add(Gate(SettingsCorePages.Button(_s, "setting.traffic-light-check-all", "Check everything now", AppGlyphs.Refresh, "",
                _ => { _s.Request(SettingsAreas.TrafficLightCheckAll, null); return Task.CompletedTask; },
                () => _s.Config.EnableTrafficLight)));

            return rows.ToArray();
        }

        private List<TrafficLightTile> Tiles()
            => _s.Query<List<TrafficLightTile>>(SettingsAreas.TrafficLightSnapshot) ?? new List<TrafficLightTile>();

        private Func<TrafficLightTarget, CancellationToken, Task<ProbeOutcome>> CheckFunction()
            => _s.Query<Func<TrafficLightTarget, CancellationToken, Task<ProbeOutcome>>>(SettingsAreas.TrafficLightCheck)
                ?? ((target, ct) => TrafficLightQuickCheck.RunAsync(target, TrafficLightProbeSet.CreateDefault(), ct));

        private IEnumerable<string> TrafficLightGroups()
            => _s.Config.TrafficLightTargets.Select(t => (t.Group ?? "").Trim()).Where(g => g.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);

        private string StateText(TrafficLightTile? tile)
        {
            if (tile == null) return "○ " + T("Not checked yet");
            string mark = TrafficLightBoard.MarkOf(tile);
            string word = TrafficLightText.AccessibleValue(tile, T);
            return mark.Length > 0 ? mark + " " + word : word;
        }

        private static Tone StateTone(TrafficLightTarget target, TrafficLightTile? tile)
        {
            if (!target.Enabled || tile == null) return Tone.Neutral;
            if (tile.InvalidAddress) return Tone.Warning;
            return tile.State switch
            {
                TrafficState.Ok => Tone.Ok,
                TrafficState.Degraded => Tone.Warning,
                TrafficState.Down => Tone.Danger,
                _ => Tone.Neutral,
            };
        }

        private static string CheckedText(TrafficLightTile? tile)
            => tile?.CheckedAtUtc == null ? "-" : TrafficLightText.When(tile.CheckedAtUtc.Value, DateTime.UtcNow, TimeZoneInfo.Local);

        private string IntervalText(TrafficLightTarget target)
        {
            if (target.ManualOnly) return T("manual");
            int sec = target.IntervalSeconds;
            if (sec % 3600 == 0) return Localization.Format(T, "{0} h", sec / 3600);
            if (sec % 60 == 0) return Localization.Format(T, "{0} min", sec / 60);
            return Localization.Format(T, "{0} s", sec);
        }

        private static async Task RunAndRefresh(CommandContext ctx, Action action)
        {
            action();
            await SettingsToolPages.Refresh(ctx.Session);
        }

        private int NextOrdinal()
            => _s.Config.TrafficLightTargets.Count == 0 ? 0 : _s.Config.TrafficLightTargets.Max(t => t.Ordinal) + 1;

        private void EditTarget(IntPtr owner, TrafficLightTarget target)
        {
            TrafficLightTarget? updated = TrafficLightTargetDialogSpec.Show(owner, target.Clone(), TrafficLightGroups(),
                _s.Config.UiLanguage, CheckFunction(), isNew: false);
            if (updated == null) return;
            int at = _s.Config.TrafficLightTargets.FindIndex(t => t.Id == target.Id);
            if (at < 0) return;
            _s.Config.TrafficLightTargets[at] = updated;
            NotifyTargetsChanged();
        }

        private void RemoveTarget(IntPtr owner, TrafficLightTarget target)
        {
            if (!SettingsCorePages.Ask(_s, owner,
                Localization.Format(T, "Delete the target \"{0}\"? The deletion cannot be undone.", TrafficLightText.Caption(target)),
                danger: true))
                return;
            _s.Config.TrafficLightTargets.RemoveAll(t => t.Id == target.Id);
            TrafficLightTargetList.Renumber(_s.Config.TrafficLightTargets);
            NotifyTargetsChanged();
        }

        private void MoveTarget(TrafficLightTarget target, int direction)
        {
            if (!TrafficLightTargetList.Move(_s.Config.TrafficLightTargets, target.Id, direction)) return;
            NotifyTargetsChanged();
        }

        private void SetAddText(string? value)
        {
            _addText = value ?? "";
            if (_adding == null) _addStatus = "";
        }

        private bool TryCancelAdd()
        {
            if (_adding == null) return false;
            CancelAdd();
            return true;
        }

        private void SubmitFromField(string text, bool details, IPageSession? session)
        {
            if (!_s.Config.EnableTrafficLight) return;
            _addText = text ?? "";
            var ctx = new CommandContext(Array.Empty<string>(), Array.Empty<object>(), session);
            _ = RunSubmitAsync(ctx, details);
        }

        private async Task RunSubmitAsync(CommandContext ctx, bool details)
        {
            try { await AddFromFieldAsync(ctx, details).ConfigureAwait(true); }
            catch (Exception ex) { TrafficLightLog.Fault("add-submit", ex); }
        }

        private void CancelAdd()
        {
            try { _adding?.Cancel(); }
            catch (Exception ex) { TrafficLightLog.Fault("add-cancel", ex); }
        }

        private async Task AddFromFieldAsync(CommandContext ctx, bool details)
        {
            if (_adding != null) return;
            IntPtr owner = ctx.Session?.OwnerHandle ?? IntPtr.Zero;
            RecognitionResult result = TargetRecognizer.Recognize(_addText);
            if (result.Lines.Count == 0)
            {
                _addStatus = T("Enter an address, a host name, a folder or a drive.");
                await SettingsToolPages.Refresh(ctx.Session);
                return;
            }

            var notes = new List<string>();
            foreach (RecognizedLine line in result.Lines)
            {
                if (line.Status == LineStatus.FmsCfgFile) notes.Add(T("A file with a login is not read: enter the host and the port."));
                else if (line.Status == LineStatus.Refused) notes.Add(Localization.Format(T, "The connection string was refused as a whole: {0}.", line.Reason));
                else if (line.CommaReadAs.Length > 0) notes.Add(Localization.Format(T, "Read as {0}.", line.CommaReadAs));
                if (line.SecretDropped && line.Status == LineStatus.Recognized) notes.Add(T("The login and password were not kept."));
            }
            if (result.Truncated) notes.Add(Localization.Format(T, "The first {0} lines were read.", TargetRecognizer.MaxLines));

            List<RecognizedLine> recognized = result.Lines.Where(l => l.IsRecognized).ToList();
            if (recognized.Count == 0)
            {
                if (result.Lines.Count == 1 && result.Lines[0].Status == LineStatus.NotRecognized)
                {
                    OpenDetails(owner, new List<TrafficLightTarget>
                    {
                        new TrafficLightTarget { Kind = "", Address = result.Lines[0].Text, Ordinal = NextOrdinal() },
                    });
                    await SettingsToolPages.Refresh(ctx.Session);
                    return;
                }
                _addStatus = string.Join(" ", notes);
                await SettingsToolPages.Refresh(ctx.Session);
                return;
            }

            SmartAddPlan plan = TrafficLightSmartAdd.Plan(recognized, _s.Config.TrafficLightTargets);
            if (details)
            {
                OpenDetails(owner, plan.Targets);
                await SettingsToolPages.Refresh(ctx.Session);
                return;
            }

            _adding = new CancellationTokenSource();
            try
            {
                if (plan.MachineIds.Count > 0)
                {
                    _addStatus = T("Checking: ping, then port 445..  Esc - skip.");
                    await SettingsToolPages.Refresh(ctx.Session);
                    for (int i = 0; i < plan.Targets.Count; i++)
                    {
                        if (!plan.MachineIds.Contains(plan.Targets[i].Id)) continue;
                        TrafficLightTarget resolved = await TrafficLightSmartAdd.ResolveMachineAsync(plan.Targets[i],
                            TrafficLightProbeSet.CreateDefault(), _adding.Token).ConfigureAwait(true);
                        resolved.Id = plan.Targets[i].Id;
                        resolved.Ordinal = plan.Targets[i].Ordinal;
                        plan.Targets[i] = resolved;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                _addStatus = T("The check was skipped.");
            }
            finally
            {
                _adding.Dispose();
                _adding = null;
            }
            CommitAdd(plan, notes);
            await SettingsToolPages.Refresh(ctx.Session);
        }

        private void CommitAdd(SmartAddPlan plan, List<string> notes)
        {
            if (_s.Config.TrafficLightTargets.Count + plan.Targets.Count > TrafficLightTargetList.MaxTargets)
            {
                _addStatus = Localization.Format(T, "The board holds at most {0} targets.", TrafficLightTargetList.MaxTargets);
                return;
            }
            _lastAdded.Clear();
            foreach (TrafficLightTarget target in plan.Targets)
            {
                _s.Config.TrafficLightTargets.Add(target);
                _lastAdded.Add(target.Id);
            }

            string line;
            if (plan.Targets.Count == 1)
                line = Localization.Format(T, "Added: \"{0}\" - {1}.", TrafficLightText.Caption(plan.Targets[0]),
                    TrafficLightText.KindWord(plan.Targets[0].Kind, T));
            else if (plan.Targets.Count > 1)
                line = Localization.Format(T, "Targets added: {0}.", plan.Targets.Count);
            else
                line = T("These targets are already on the board.");
            if (plan.Duplicates.Count > 0 && plan.Targets.Count > 0)
                notes.Add(Localization.Format(T, "Already there: {0}.", plan.Duplicates.Count));
            _addStatus = notes.Count > 0 ? line + " " + string.Join(" ", notes) : line;

            if (plan.Targets.Count > 0)
            {
                _addText = "";
                NotifyTargetsChanged();
            }
        }

        private void UndoAdd()
        {
            if (_lastAdded.Count == 0) return;
            _s.Config.TrafficLightTargets.RemoveAll(t => _lastAdded.Contains(t.Id));
            TrafficLightTargetList.Renumber(_s.Config.TrafficLightTargets);
            _lastAdded.Clear();
            _addStatus = T("The addition was undone.");
            NotifyTargetsChanged();
        }

        private void OpenDetails(IntPtr owner, List<TrafficLightTarget> targets)
        {
            var accepted = new List<TrafficLightTarget>();
            int ordinal = NextOrdinal();
            foreach (TrafficLightTarget candidate in targets)
            {
                TrafficLightTarget? edited = TrafficLightTargetDialogSpec.Show(owner, candidate.Clone(),
                    TrafficLightGroups(), _s.Config.UiLanguage, CheckFunction(), isNew: true);
                if (edited == null) continue;
                edited.Ordinal = ordinal++;
                accepted.Add(edited);
            }
            if (accepted.Count == 0) return;
            var plan = new SmartAddPlan();
            plan.Targets.AddRange(accepted);
            CommitAdd(plan, new List<string>());
        }
    }

    /// <summary>"Exchange server": clipboard over the exchange server, External control group, standard settings, and shortcuts.</summary>
    internal sealed class ExchangeServerPage
    {
        private readonly ValueRows _rows = new ValueRows();
        private readonly SettingsShellSession _s;
        private readonly HashSet<string> _selectedStandardGroups;

        internal ExchangeServerPage(SettingsShellSession session)
        {
            _s = session;
            _selectedStandardGroups = new HashSet<string>(SettingsStandard.Groups.Select(g => g.Id), StringComparer.Ordinal);
        }

        private string T(string english) => _s.T(english);

        private string OffReason()
            => SettingsTextFeaturePages.WhileOffReason(_s, _s.Config.EnableExchangeClipboard, "Enable the clipboard on the server");

        private TSetting Gate<TSetting>(TSetting row) where TSetting : SettingBase
        {
            row.EnabledWhen = () => _s.Config.EnableExchangeClipboard;
            row.DisabledReason = OffReason;
            return row;
        }

        internal SettingsPage Build()
        {
            var portalLinks = new ActionSetting("exchange.portal-links", "")
            {
                Commands = new[]
                {
                    new KitCommand("portal-clipboard", T("About the clipboard on the server"), _ =>
                    {
                        SettingsShellSession.OpenExternalAddress(ExchangePortalLinks.ForLanguage(ExchangePortalPage.Clipboard, _s.Config.UiLanguage));
                        return Task.CompletedTask;
                    }) { Glyph = AppGlyphs.Info },
                    new KitCommand("portal-server", T("About the exchange server"), _ =>
                    {
                        SettingsShellSession.OpenExternalAddress(ExchangePortalLinks.ForLanguage(ExchangePortalPage.Server, _s.Config.UiLanguage));
                        return Task.CompletedTask;
                    }) { Glyph = AppGlyphs.Info },
                },
            };

            var master = _s.Option("setting.exchange-clipboard",
                "Enable the clipboard on the server",
                "Off by default: while off, CyrFlip opens no connection, and the tray items, shortcuts and chords are unavailable.",
                SettingsAreas.ExchangeClipboard, c => c.EnableExchangeClipboard, (c, v) => c.EnableExchangeClipboard = v);

            var accountsGroup = new SettingGroup("exchange/accounts", T("Accounts"))
            {
                Collapsible = true,
                InitiallyOpen = true,
                DynamicRows = AccountRows,
            };

            // RemoteCommandsGroup (SettingsForm.RemoteCommands.cs): never gated by EnableExchangeClipboard.
            var remoteListen = new BoolSetting("setting.remote-commands-listen", T("Listen to commands from my other devices"))
            {
                Description = T("Off until you turn it on. Only the devices you allow, and only what you allow."),
                Apply = ApplyMode.AtOnce,
                Read = () => _s.Config.RemoteCommandsListen,
                Write = v => _s.Request(SettingsAreas.RemoteCommandsListen, v),
            };
            var remoteOpen = SettingsCorePages.Button(_s, "setting.external-control-open", "Open External control", "", "",
                _ => { _s.Request(SettingsAreas.ExternalControlOpen, null); return Task.CompletedTask; });
            var accessMode = new ChoiceSetting(RemoteControlMyDevices.AccessModeId, T("Access mode"))
            {
                Style = ChoiceStyle.Radio,
                Apply = ApplyMode.AtOnce,
                Choices = () => new[]
                {
                    new ChoiceItem(AppConfig.RemoteAccessModePersonal, T("Personal"))
                    {
                        AutomationId = RemoteControlMyDevices.AccessModePersonalId,
                    },
                    new ChoiceItem(AppConfig.RemoteAccessModeStrict, T("Strict"))
                    {
                        AutomationId = RemoteControlMyDevices.AccessModeStrictId,
                    },
                },
                Read = () => AppConfig.NormalizeRemoteAccessMode(_s.Config.RemoteAccessMode),
                Write = mode => _s.Request(SettingsAreas.RemoteAccessMode, AppConfig.NormalizeRemoteAccessMode(mode)),
            };
            var accessModeNote = new InfoSetting(RemoteControlMyDevices.AccessModeNoteId, "")
            {
                Value = () => T("Personal mode lets your linked devices open files and run commands without questions. Strict mode asks and checks each permission."),
            };

            var standardRows = new List<SettingBase>
            {
                SettingsCorePages.Note(_s, "exchange.standard-note1",
                    "Save your settings on the server as the standard and read them on your other computers. Both buttons ask first."),
                SettingsCorePages.Note(_s, "exchange.standard-note2",
                    "Whoever runs the server can read the saved settings."),
                SettingsCorePages.Note(_s, "exchange.standard-note3",
                    "Passwords, folders, addresses and window positions stay on this computer."),
                SettingsCorePages.Note(_s, "exchange.standard-note4",
                    "The buttons stand beside an account whose server keeps standard settings."),
                SettingsCorePages.Note(_s, "exchange.standard-groups-heading", "Groups to save or read"),
            };
            foreach (SettingsStandardGroup group in SettingsStandard.Groups)
            {
                string groupId = group.Id;
                standardRows.Add(new BoolSetting("setting.exchange-standard-" + groupId, T(group.Caption))
                {
                    // Greyed until an account can use it; with the module on, the note above says which one (CYRFLP-0446).
                    EnabledWhen = () => _s.Config.EnableExchangeClipboard && ExchangeSettingsStandardService.Usable(_s.Config.ExchangeClipboardAccounts),
                    DisabledReason = () => _s.Config.EnableExchangeClipboard ? "" : OffReason(),
                    Apply = ApplyMode.AtOnce,
                    Read = () => _selectedStandardGroups.Contains(groupId),
                    Write = v =>
                    {
                        if (v) _selectedStandardGroups.Add(groupId);
                        else _selectedStandardGroups.Remove(groupId);
                    },
                });
            }
            standardRows.Add(SettingsCorePages.Note(_s, "exchange.standard-groups-note",
                "Each group holds the settings of one page. A save keeps only the chosen groups; a read changes only them."));

            var sendChordEnabled = Gate(_s.Option("setting.exchange-clipboard-send-chord",
                "Send clipboard to server",
                "Sends what the clipboard holds now to the server of every account above. Shipped without a combination: choose one.",
                SettingsAreas.ExchangeClipboard, c => c.EnableExchangeClipboardSendHotkey, (c, v) => c.EnableExchangeClipboardSendHotkey = v));

            var sendHotkey = Gate(new ShortcutSetting("setting.exchange-clipboard-send-hotkey", T("Shortcut"))
            {
                Description = "",
                Keywords = new[] { T("Send clipboard to server") },
                Apply = ApplyMode.AtOnce,
                Read = () => _s.Config.ExchangeClipboardSendHotkey,
                Write = chord => _s.Request(SettingsAreas.ExchangeSendHotkeyEdit, chord),
                Format = HotkeySpecHelper.FormatKeyChord,
                Check = v => HotkeySpecHelper.ValidateChord(v, _s.Config.UiLanguage, allowEmpty: false),
                CaptureChanged = HotkeySpecHelper.SetInlineCaptureSuspended,
                Display = v => string.IsNullOrEmpty(v) ? T("Not assigned") : v,
            });

            var getChordEnabled = Gate(_s.Option("setting.exchange-clipboard-get-chord",
                "Get clipboard from server",
                "Takes the newest value from the servers of your accounts and puts it on the clipboard, ready to paste.",
                SettingsAreas.ExchangeClipboard, c => c.EnableExchangeClipboardGetHotkey, (c, v) => c.EnableExchangeClipboardGetHotkey = v));

            var getHotkey = Gate(new ShortcutSetting("setting.exchange-clipboard-get-hotkey", T("Shortcut"))
            {
                Description = "",
                Keywords = new[] { T("Get clipboard from server") },
                Apply = ApplyMode.AtOnce,
                Read = () => _s.Config.ExchangeClipboardGetHotkey,
                Write = chord => _s.Request(SettingsAreas.ExchangeGetHotkeyEdit, chord),
                Format = HotkeySpecHelper.FormatKeyChord,
                Check = v => HotkeySpecHelper.ValidateChord(v, _s.Config.UiLanguage, allowEmpty: false),
                CaptureChanged = HotkeySpecHelper.SetInlineCaptureSuspended,
                Display = v => string.IsNullOrEmpty(v) ? T("Not assigned") : v,
            });

            var shortcutRows = new List<SettingBase> { sendChordEnabled, sendHotkey, getChordEnabled, getHotkey };
            if (!AppShortcuts.ManagedByWindows)
            {
                shortcutRows.Add(Gate(SettingsCorePages.Button(_s, "setting.exchange-desktop-send", "Put \"Send\" on the desktop", AppGlyphs.SendClipboard,
                    "A desktop shortcut runs the action by itself. Delete the file to remove it.",
                    ctx => { CreateShortcut(ctx.Session?.OwnerHandle ?? IntPtr.Zero, ExchangeShortcutKind.Send); return Task.CompletedTask; },
                    () => _s.Config.EnableExchangeClipboard)));
                shortcutRows.Add(Gate(SettingsCorePages.Button(_s, "setting.exchange-desktop-get", "Put \"Get\" on the desktop", AppGlyphs.ReceiveClipboard,
                    "The same for getting the clipboard from the server.",
                    ctx => { CreateShortcut(ctx.Session?.OwnerHandle ?? IntPtr.Zero, ExchangeShortcutKind.Get); return Task.CompletedTask; },
                    () => _s.Config.EnableExchangeClipboard)));
            }

            var folderInfo = Gate(new InfoSetting("setting.exchange-clipboard-received-folder", T("Folder for files received from the server"))
            {
                Description = T("A received file is saved here first and then put on the clipboard; a file that exists is never overwritten."),
                Value = () => ExchangeClipboardSink.FolderOf(_s.Config),
                LtrValue = true,
                IsData = true,
            });

            var folderActions = Gate(new ActionSetting("setting.exchange-clipboard-folder-actions", "")
            {
                Commands = new[]
                {
                    new KitCommand("choose", T("Choose.."), ChooseFolderAsync)
                    { Glyph = AppGlyphs.ChooseFolder, CanRun = _ => _s.Config.EnableExchangeClipboard },
                    new KitCommand("open", T("Open folder"), _ => { OpenFolder(); return Task.CompletedTask; })
                    { Glyph = AppGlyphs.Folder, CanRun = _ => _s.Config.EnableExchangeClipboard },
                },
            });

            return new SettingsPage
            {
                Commands = _s.PageGuideCommands(SettingsPageKey.ExchangeServer),
                Groups = new[]
                {
                    // A short lead, then the switch and the clipboard's own controls; Standard settings last (CYRFLP-0446).
                    _s.Group("exchange/about", "What this is",
                        AboutParagraph("exchange.about-what",
                            "Your other devices get one thing you copied: a text, a picture or one file.",
                            "It goes through an exchange server that you or someone you trust runs.",
                            "The server keeps only the last value, in its memory, for your account alone; a restart loses it.",
                            "One object at a time: put several files or a folder into one archive first."),
                        AboutParagraph("exchange.about-sent",
                            "What is sent is exactly what is on the clipboard when you press the button.",
                            "A picture on the clipboard goes before the text beside it: a spreadsheet range or a web selection is sent as the picture.",
                            "A password you copied a minute ago goes too. There is no preview and no confirmation."),
                        SettingsCorePages.Note(_s, "exchange.about8", ExchangeMessages.HonestText),
                        portalLinks),
                    _s.Group("exchange/module", "Main switches", master),
                    accountsGroup,
                    new SettingGroup("exchange/shortcuts", T("Shortcuts"))
                    {
                        Collapsible = true,
                        InitiallyOpen = true,
                        Rows = shortcutRows.ToArray(),
                    },
                    _s.Group("exchange/folder", "Received files", folderInfo, folderActions),
                    _s.Group("exchange/commands", "External control", remoteListen, remoteOpen),
                    _s.Group("exchange/access-mode", "Access mode", accessMode, accessModeNote),
                    new SettingGroup("exchange/standard", T("Standard settings"))
                    {
                        Collapsible = true,
                        InitiallyOpen = true,
                        Rows = standardRows.ToArray(),
                    },
                },
            };
        }

        /// <summary>Several sentences of the lead as one paragraph, each translated by its own key.</summary>
        private InfoSetting AboutParagraph(string id, params string[] sentences)
            => new InfoSetting(id, "") { Value = () => string.Join(" ", sentences.Select(T)) };

        private SettingBase[] AccountRows()
        {
            var rows = new List<SettingBase>
            {
                SettingsCorePages.Note(_s, "exchange.accounts-note",
                    "CyrFlip only signs in to an existing account. To get one, ask whoever runs the server for an invitation."),
                Gate(SettingsCorePages.Button(_s, "exchange.account-add", "Add account..", AppGlyphs.Add, "",
                    AddAccountAsync, () => _s.Config.EnableExchangeClipboard)),
            };

            List<ExchangeAccountEntry> accounts = _s.Config.ExchangeClipboardAccounts;
            if (accounts.Count == 0)
            {
                rows.Add(SettingsCorePages.Note(_s, "exchange.accounts-empty", "No account yet."));
                return rows.ToArray();
            }

            foreach (ExchangeAccountEntry account in accounts.ToArray())
            {
                string entryId = account.Id;
                bool offersSignIn = account.OffersSignInFor(_s.Config.DeclareScheduleCapability);
                bool offersStandard = ExchangeSettingsStandardService.Offered(account);
                var commands = new List<KitCommand>();
                if (offersSignIn)
                {
                    commands.Add(new KitCommand("reauth", T("Sign in again.."), ctx =>
                    {
                        ExchangeAccountEntry? live = FindAccount(entryId);
                        return live != null ? ReauthAccountAsync(ctx, live) : Task.CompletedTask;
                    })
                    { Glyph = AppGlyphs.Edit, CanRun = _ => _s.Config.EnableExchangeClipboard && FindAccount(entryId) != null });
                }
                commands.Add(new KitCommand("remove", T("Remove account"), ctx =>
                {
                    ExchangeAccountEntry? live = FindAccount(entryId);
                    return live != null ? RemoveAccountAsync(ctx, live) : Task.CompletedTask;
                })
                { Glyph = AppGlyphs.Remove, CanRun = _ => _s.Config.EnableExchangeClipboard && FindAccount(entryId) != null });
                if (offersStandard)
                {
                    commands.Add(new KitCommand("save-standard", T("Save as STANDARD"), _ =>
                    {
                        ExchangeAccountEntry? live = FindAccount(entryId);
                        if (live != null) _s.Request(SettingsAreas.SettingsStandard, (live, true, ChosenStandardGroups()));
                        return Task.CompletedTask;
                    }) { Glyph = AppGlyphs.Export, CanRun = _ => FindAccount(entryId) is { NeedsSignIn: false } && _s.Config.EnableExchangeClipboard });
                    commands.Add(new KitCommand("read-standard", T("Read STANDARD"), _ =>
                    {
                        ExchangeAccountEntry? live = FindAccount(entryId);
                        if (live != null) _s.Request(SettingsAreas.SettingsStandard, (live, false, ChosenStandardGroups()));
                        return Task.CompletedTask;
                    }) { Glyph = AppGlyphs.Import, CanRun = _ => FindAccount(entryId) is { NeedsSignIn: false } && _s.Config.EnableExchangeClipboard });
                }

                // The status stands beside its own account, the display name first (CYRFLP-0359). The row keeps the newest
                // state under its id, and its view redraws the buttons when the offered set changes.
                (string state, Tone tone) = DescribeAccountState(account);
                (string name, string address) = ExchangeClipboardService.HeadingOf(account);
                rows.Add(Gate(_rows.Row("exchange.account." + entryId, new ValueRowState(name, state, tone)
                {
                    Glyph = AppGlyphs.ExchangeServer,
                    Detail = address,
                    Separated = true,
                    Commands = commands.ToArray(),
                })));
            }
            return rows.ToArray();
        }

        private ExchangeAccountEntry? FindAccount(string entryId)
        {
            foreach (ExchangeAccountEntry entry in _s.Config.ExchangeClipboardAccounts)
                if (string.Equals(entry.Id, entryId, StringComparison.Ordinal)) return entry;
            return null;
        }

        private (string Text, Tone Tone) DescribeAccountState(ExchangeAccountEntry entry)
        {
            string state;
            Tone tone = Tone.Neutral;
            if (entry.NeedsSignIn)
            {
                state = ExchangeMessages.SignInReason(entry, T, _s.Config.DeclareScheduleCapability).What;
                tone = Tone.Danger;
            }
            else if (entry.IsGuest)
            {
                state = ExchangeMessages.Describe(ExchangeCodes.NotPermitted, ExchangeContext.Send, T).What;
            }
            else if (entry.Features.Count > 0 && !entry.ServerHas(ExchangeWire.FeatureClipboard))
            {
                state = ExchangeMessages.Describe(ExchangeCodes.ServerNoClipboard, ExchangeContext.Send, T).What;
            }
            else if (entry.Features.Count > 0 && !entry.ServerHas(ExchangeWire.FeatureSealed))
            {
                state = ExchangeMessages.Describe(ExchangeCodes.ServerNoE2e, ExchangeContext.Send, T).What;
                tone = Tone.Danger;
            }
            else if (entry.NeedsReenrollFor(_s.Config.DeclareScheduleCapability))
            {
                state = ExchangeMessages.SignInReason(entry, T, _s.Config.DeclareScheduleCapability).What;
                tone = Tone.Warning;
            }
            else
            {
                state = T("Signed in");
            }

            if (ExchangeSettingsStandardService.Offered(entry))
            {
                KeyValuePair<bool, string>? seen = SettingsStandard.LastSeen(entry.Id);
                if (seen != null)
                {
                    state += "\n" + Localization.Format(T,
                        seen.Value.Key ? "Standard saved: {0}" : "Standard read: {0}",
                        CyrFlipContext.ShownTime(seen.Value.Value));
                }
            }
            return (state, tone);
        }

        private IReadOnlyList<string> ChosenStandardGroups()
            => SettingsStandard.Groups.Where(g => _selectedStandardGroups.Contains(g.Id)).Select(g => g.Id).ToArray();

        private async Task AddAccountAsync(CommandContext ctx)
        {
            IntPtr owner = ctx.Session?.OwnerHandle ?? IntPtr.Zero;
            ExchangeAccountEntry? added = ExchangeAccountDialogSpec.Show(owner, _s.Config.UiLanguage,
                _s.Config.ExchangeClipboardAccounts, null, declareSchedule: _s.Config.DeclareScheduleCapability);
            if (added == null) return;
            ExchangeAccountEntry? same = ExchangeEnrollment.FindSameIdentity(
                _s.Config.ExchangeClipboardAccounts, added.Host, added.Port, added.Login);
            if (same == null) _s.Config.ExchangeClipboardAccounts.Add(added);
            _s.Config.SaveExchangeAccounts();
            _s.Commit(SettingsAreas.ExchangeClipboard, _ => { });
            _s.Request(SettingsAreas.ExchangeAccountSignedIn, added);
            await SettingsToolPages.Refresh(ctx.Session);
        }

        private async Task ReauthAccountAsync(CommandContext ctx, ExchangeAccountEntry entry)
        {
            IntPtr owner = ctx.Session?.OwnerHandle ?? IntPtr.Zero;
            ExchangeAccountEntry? updated = ExchangeAccountDialogSpec.Show(owner, _s.Config.UiLanguage,
                _s.Config.ExchangeClipboardAccounts, entry, declareSchedule: _s.Config.DeclareScheduleCapability);
            if (updated == null) return;
            _s.Config.SaveExchangeAccounts();
            _s.Commit(SettingsAreas.ExchangeClipboard, _ => { });
            await SettingsToolPages.Refresh(ctx.Session);
        }

        private async Task RemoveAccountAsync(CommandContext ctx, ExchangeAccountEntry entry)
        {
            IntPtr owner = ctx.Session?.OwnerHandle ?? IntPtr.Zero;
            string prompt = Localization.Format(T, "Remove the account {0} from this computer?", ExchangeClipboardService.LabelOf(entry));
            if (!SettingsCorePages.Ask(_s, owner, prompt, danger: true)) return;

            bool revoked = false;
            try
            {
                using var cts = new CancellationTokenSource(5000);
                revoked = !entry.NeedsSignIn && await new ExchangeClient().RevokeAsync(entry, cts.Token).ConfigureAwait(true);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                ExchangeClipboardLog.Fault("revoke-failed", ex);
            }

            entry.DeleteSecret();
            _s.Config.ExchangeClipboardAccounts.Remove(entry);
            _s.Config.SaveExchangeAccounts();
            _s.Commit(SettingsAreas.ExchangeClipboard, _ => { });
            await SettingsToolPages.Refresh(ctx.Session);

            if (!revoked)
            {
                ConfirmDialogSpec.Show(owner, _s.Config.UiLanguage,
                    T("The account is removed from this computer.") + "\n" + T("The server could not be told: this device stays in the account's device list until another device removes it."),
                    0, 64, false);
            }
        }

        private void CreateShortcut(IntPtr owner, ExchangeShortcutKind kind)
        {
            string? path = ExchangeShortcuts.Create(kind, s => Localization.Translate(_s.Config.UiLanguage, s));
            string message = path != null
                ? Localization.Format(T, "The shortcut is on the desktop: {0}", Path.GetFileName(path))
                : T("The shortcut could not be created on the desktop.");
            ConfirmDialogSpec.Show(owner, _s.Config.UiLanguage, message, 0, path != null ? 64 : 48, false);
        }

        private async Task ChooseFolderAsync(CommandContext ctx)
        {
            string current = ExchangeClipboardSink.FolderOf(_s.Config);
            var dialog = new Microsoft.Win32.OpenFolderDialog
            {
                Title = T("Choose the folder for received files"),
            };
            if (!string.IsNullOrWhiteSpace(current) && Directory.Exists(current))
                dialog.InitialDirectory = current;
            if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.FolderName)) return;
            string chosen = dialog.FolderName;
            _s.Commit(SettingsAreas.ExchangeClipboard, c => c.ExchangeClipboardReceivedFolder = chosen);
            await SettingsToolPages.Refresh(ctx.Session);
        }

        private void OpenFolder()
        {
            string folder = ExchangeClipboardSink.FolderOf(_s.Config);
            if (string.IsNullOrEmpty(folder)) folder = AppConfig.DefaultExchangeClipboardReceivedFolder;
            try
            {
                Directory.CreateDirectory(folder);
                using (Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true })) { }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.ComponentModel.Win32Exception) { }
            _s.Request(SettingsAreas.ExchangeFolderOpen, null);
        }
    }
}
#endif
