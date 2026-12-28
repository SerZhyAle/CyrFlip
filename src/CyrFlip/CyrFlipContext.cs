using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Runtime;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Sza.ClipboardGuard;

namespace CyrFlip
{
    /// <summary>
    /// Background app shell living in the notification area (system tray). Owns the keyboard
    /// hook, the layout indicator and the tray icon/menu, and runs the flip/case-flip pipelines
    /// off the hook on a dedicated background thread.
    ///
    /// The tray stays intentionally short: frequent display/history controls, Settings and Exit.
    /// Less frequent configuration, privacy actions and diagnostics live in <see cref="SettingsForm"/>.
    /// </summary>
    internal sealed partial class CyrFlipContext : ApplicationContext
    {
        private readonly AppConfig _config;
        private Hotkey _caseHotkey;
        private Hotkey _clipboardHistoryHotkey;
        private readonly KeyboardHook _hook = new KeyboardHook();
        private readonly CursorIndicator _indicator = new CursorIndicator();
        private readonly ClipboardHandler _clipboard = new ClipboardHandler();
        private readonly LayoutCursor _layoutCursor;
        private readonly CaretOverlay _caretOverlay;
#if NETFRAMEWORK
        private readonly NotifyIcon _tray;
#else
        private readonly Sza.UiKit.Shell.KitTrayIcon _tray;
        // The kit's icon reports clicks only; the hover of the hotkeys popup (S0059) comes from here (CYRFLP-0181).
        private readonly Modern.Host.TrayIconPointer _trayPointer;
#endif
        // WinForms timer on purpose: the tick runs on the UI thread, where the tray balloon lives.
        private readonly System.Windows.Forms.Timer _trayClickTimer = new System.Windows.Forms.Timer();
        // The hook watchdog - see OnHookWatchdogTick. A WinForms timer for a second reason here: a
        // hook may only be removed by the thread that installed it, and this ticks on that thread.
        private readonly System.Windows.Forms.Timer _hookWatchdog = new System.Windows.Forms.Timer();
        private int _hookReinstallFailures;
        // When the "another clipboard operation is still running" balloon was last shown - see BusyNotice.
        private long _busyNoticeShownAtMs = long.MinValue;
        private bool _cursorNoticeOpen;
        private readonly ToolStripMenuItem _autostartItem;
        private readonly ToolStripMenuItem _cursorItem;
        private readonly ToolStripMenuItem _caretItem;
        private readonly ToolStripMenuItem _dotModeItem;
        private readonly ToolStripMenuItem _langSwitchItem;
        private readonly ToolStripMenuItem _capsAfterItem;
        private readonly ToolStripMenuItem _keepAwakeItem;
        private readonly ToolStripMenuItem _keepScreenItem;
        private readonly ClipboardHistoryService _clipboardHistory;
        private readonly ClipboardHistoryWindow _clipboardHistoryWindow;
        private ClipboardHistorySearchWindow? _clipboardHistorySearchWindow;
        private readonly ToolStripMenuItem _historyEnabledItem;
        private readonly ToolStripMenuItem _historyPauseItem;
        private readonly ToolStripMenuItem _showHistoryItem;
        private readonly ToolStripMenuItem _settingsItem;
        private readonly ToolStripMenuItem _helpItem;
        private readonly ToolStripMenuItem _exitItem;
        // ---- Quick notes (local, DPAPI, opt-in) ----
        private Hotkey _quickNotesHotkey;
        // Created only once the feature is on: the store replays a journal and the window builds a
        // control tree, and a user who never switched this on should pay for neither.
        private QuickNotesService? _quickNotes;
        private QuickNotesWindow? _quickNotesWindow;
        private readonly ToolStripMenuItem _quickNotesItem;
        // ---- Symbols palette (S0056) ----
        private Hotkey _symbolsHotkey;
        private SymbolsWindow? _symbolsWindow;
        private readonly ToolStripMenuItem _symbolsItem;
        private bool _symbolsChordWasLive;
        private bool SymbolsChordLive => ChordBinding.SymbolsLive(_config);
        // ---- Tray hotkeys hover popup (S0059) ----
        private readonly ToolStripMenuItem _hotkeysEnabledItem;
        private readonly ToolStripMenuItem _hotkeysOverviewItem;
        private TrayHotkeysPopup? _trayPopup;
        private readonly TrayHoverStateMachine _trayHover = new TrayHoverStateMachine();
        private readonly System.Windows.Forms.Timer _trayHoverTimer = new System.Windows.Forms.Timer { Interval = 50 };
        // ---- Screen region capture (S0026) ----
        private Hotkey _screenshotHotkey;
        // A top-level item, always there: one click from the tray, no module switch (owner, 2026-09-26).
        private readonly ToolStripMenuItem _screenshotItem;
        private RegionSelectionOverlay? _regionOverlay;
        private bool _screenshotChordWasLive;
        // ---- The full capture and the draw-on-capture module (S0071) ----
        private Hotkey _screenshotFullHotkey;
        private Hotkey _screenshotAnnotateAreaHotkey;
        private Hotkey _screenshotFullAnnotateHotkey;
        private bool _screenshotFullChordWasLive;
        private bool _screenshotAnnotateAreaChordWasLive;
        private bool _screenshotFullAnnotateChordWasLive;
        // The open annotation editor; null while idle. Set and cleared on the UI thread only, and
        // part of every capture's re-entry guard: a grab issued over a live editor would put its
        // own windows into the picture (BitBlt with CAPTUREBLT sees layered windows).
        private AnnotationEditor? _annotationEditor;
        /// <summary>True while the capture in flight came from an annotate entry point (S0071 6.2).</summary>
        private bool _captureAnnotate;
        /// <summary>
        /// What the deferred start runs when <see cref="_screenshotDelay"/> ticks: 0 = region,
        /// 1 = full, 2 = region + drawing, 3 = full + drawing (S0071 5).
        /// </summary>
        private int _screenshotDelayMode;
        private readonly ToolStripMenuItem _screenshotFullItem;
        // ---- The screenshots folder chord (S0057) ----
        private Hotkey _screenshotFolderHotkey;
        private bool _screenshotFolderChordWasLive;
        /// <summary>
        /// The folder of this session's last fallback save (Screenshots or Downloads, wherever the
        /// capture actually landed - S0057 D4). In memory only: a restart forgets it, which is
        /// right, because the configured folder may be back by then.
        /// </summary>
        private volatile string? _lastScreenshotFolder;
        private ScreenshotFolderOpener? _screenshotFolderOpener;
        private bool _textMenuChordWasLive;
        // A start from the tray or the settings button waits for the menu to finish closing, or the
        // closing menu would be frozen into the picture.
        private readonly System.Windows.Forms.Timer _screenshotDelay = new System.Windows.Forms.Timer { Interval = 250 };
        // The open exchange file (ticket S0023): export / import of notes and history.
        private readonly ExchangeFlow _exchange;
        // Built on first ShowSettings, not in the constructor (S0064 H-2): thirteen pages of
        // captions are the bulk of the start-up stall on the hooks' thread, and most sessions
        // never open the window at all. Touch only on the UI thread.
#if NETFRAMEWORK
        private SettingsForm? _settings;
#endif
        // ---- Scenario launcher (absorbed OneClickRunner) ----
        private readonly LauncherScenarioStore _launcherStore;
        private readonly SettingsBackup? _backup;
        private readonly ToolStripMenuItem _launcherMenu;
        private readonly LauncherIpc _launcherIpc;
        private LauncherTaskbarWindow? _launcherTaskbar;

        // ---- Text context menu (own menu over the selection) ----
        private readonly MouseHook _mouseHook = new MouseHook();
        private readonly ContextMenuStrip _textMenu = new TopMostContextMenuStrip();
        private Font? _textMenuFont;
        // The open menu came from the keyboard chord and holds the foreground (S0045 K2).
        private bool _textMenuFromKeyboard;
        private SelectionProbe.Run? _selectionProbe;
        /// <summary>The probe's own thread, alive while the mouse hook is installed (S0030 HT-3).</summary>
        private SelectionProbe.Worker? _probeWorker;
        /// <summary>The last quick-notes service switched off, still finishing its compaction on the pool.</summary>
        private System.Threading.Tasks.Task? _quickNotesRetired;
        private IntPtr _textMenuTarget;

        // ---- Translator (local Ollama) ----
        private readonly TranslationService _translation;
        private readonly ToolStripMenuItem _translateClipboardItem;
        private TranslationResultWindow? _translateWindow;
        private CancellationTokenSource? _translateCts;
        private bool _disposed;
        /// <summary>Bumped by every launcher refresh, so a Jump List built on the pool for an older one is dropped.</summary>
        private int _jumpListGeneration;
        private readonly SessionEndWatcher _sessionEnd = new SessionEndWatcher();

        private string _translateSource = "";
        private string _translateCode = "";
        private string _translatePromptInstruction = "";
        private string _translateActionLabel = "";
        private IntPtr _translateTarget = IntPtr.Zero;

        private readonly SynchronizationContext? _ui;
        private Icon? _trayIcon;
        private readonly EventHandler? _processExitTrayCleanup;
        private readonly UnhandledExceptionEventHandler? _unhandledTrayCleanup;
        private readonly EventHandler? _appExitTrayCleanup;
        private int _busy; // 0 = idle, 1 = a clipboard op (flip or case-flip) is in progress
        // Last seen state of the two switches that bring chords to life from a settings-tab event, so
        // the chord-ownership check runs on the transition to on and not on every change of the tab.
        private bool _translateWasOn;
        private bool _historyChordWasLive;
        private bool _quickNotesChordWasLive;
        private bool HistoryChordLive => ChordBinding.HistoryLive(_config);
        private string _currentLayout = "";
        private string _currentKlid = "";
        private bool _capsOn;

        public CyrFlipContext(AppConfig config, bool openSettingsOnStart = false, string? initialCommand = null)
        {
            _config = config;
            // Ticket CYRFLP-0232: if a previous run was killed during a temporary desktop look, put the user's
            // earlier Windows look back before ThemeManager reads it.
            RestorePendingDesktopLookOnStartup();
            // First, before any window or menu exists: every one of them is painted when it is created
            // (ticket S0020), and the tray menu reads the process-wide renderer this installs.
            ThemeManager.Initialize(ThemeModes.Parse(_config.Theme));
            UiProfileManager.Initialize(_config);
#if !NETFRAMEWORK
            Modern.Host.KitBootstrap.Ensure(_config);
#endif
            // Before anything reads the notes journal or writes a log: the Store build's one-time move out
            // of the machine-wide %ProgramData%\CyrFlip (ticket S0016). A no-op unpackaged and after the first run.
            DataFolderMigration.RunOnce(_config);
#if CYRFLIP_DEBUG_TRACE
            DebugTrace.Start(SupportBundle.AppVersion(), _config);
#endif
            _launcherStore = new LauncherScenarioStore();
            // The rolling backup (S0072): subscribed from the start, but the restore question of the
            // startup offer keeps it silent until it is settled - see OfferBackupRestore.
            _backup = new SettingsBackup(_config, ScenariosAsXml);
            _backup.Written += RefreshSettingsBackupState;
            _backup.Start();
            _launcherMenu = new ToolStripMenuItem();
            _caseHotkey = Hotkey.TryParse(_config.CaseHotkey, out Hotkey caseChord) ? caseChord : Hotkey.CaseDefault;
            _clipboardHistoryHotkey = Hotkey.TryParse(_config.ClipboardHistoryHotkey, out Hotkey histChord) ? histChord : new Hotkey(true, true, false, false, 0x79, "F10");
            if (_clipboardHistoryHotkey.SameChord(_caseHotkey))
                _clipboardHistoryHotkey = new Hotkey(true, true, false, false, 0x79, "F10");
            _quickNotesHotkey = Hotkey.TryParse(_config.QuickNotesHotkey, out Hotkey notesChord) ? notesChord : Hotkey.Parse(AppConfig.DefaultQuickNotesHotkey);
            _symbolsHotkey = Hotkey.TryParse(_config.SymbolsHotkey, out Hotkey symChord) ? symChord : Hotkey.Parse(AppConfig.DefaultSymbolsHotkey);
            _trafficLightHotkey = Hotkey.TryParse(_config.TrafficLightHotkey, out Hotkey tlChord) ? tlChord : Hotkey.Parse(AppConfig.DefaultTrafficLightHotkey);
            _screenshotHotkey = Hotkey.TryParse(_config.ScreenshotHotkey, out Hotkey shotChord) ? shotChord : Hotkey.Parse(AppConfig.DefaultScreenshotHotkey);
            _screenshotFullHotkey = Hotkey.TryParse(_config.ScreenshotFullHotkey, out Hotkey shotFullChord) ? shotFullChord : Hotkey.Parse(AppConfig.DefaultScreenshotFullHotkey);
            _screenshotAnnotateAreaHotkey = Hotkey.TryParse(_config.ScreenshotAnnotateAreaHotkey, out Hotkey shotAnnChord) ? shotAnnChord : Hotkey.Parse(AppConfig.DefaultScreenshotAnnotateAreaHotkey);
            _screenshotFullAnnotateHotkey = Hotkey.TryParse(_config.ScreenshotFullAnnotateHotkey, out Hotkey shotFullAnnChord) ? shotFullAnnChord : Hotkey.Parse(AppConfig.DefaultScreenshotFullAnnotateHotkey);
            _screenshotFolderHotkey = Hotkey.TryParse(_config.ScreenshotFolderHotkey, out Hotkey folderChord) ? folderChord : Hotkey.Parse(AppConfig.DefaultScreenshotFolderHotkey);
            _translateWasOn = _config.EnableTranslate;
            _historyChordWasLive = HistoryChordLive;
            _quickNotesChordWasLive = QuickNotesChordLive;
            _symbolsChordWasLive = SymbolsChordLive;
            _screenshotChordWasLive = ScreenshotChordLive;
            _screenshotFullChordWasLive = ScreenshotFullChordLive;
            _screenshotAnnotateAreaChordWasLive = ScreenshotAnnotateAreaChordLive;
            _screenshotFullAnnotateChordWasLive = ScreenshotFullAnnotateChordLive;
            _screenshotFolderChordWasLive = ScreenshotFolderChordLive;
            _clipboardHistory = new ClipboardHistoryService(_config.EnableClipboardHistory, _config.PauseClipboardHistory);
#if NETFRAMEWORK
            _clipboardHistoryWindow = new ClipboardHistoryWindow(_clipboardHistory, _config, ShowHistorySearch,
                TellHistoryRestoreFailed);
#else
            _clipboardHistoryWindow = new ClipboardHistoryWindow(_clipboardHistory, _config, ShowHistorySearch,
                TellHistoryRestoreFailed, PasteCopiedHistoryToPreviousWindow, _indicator.RecordActiveWindow);
#endif
            _exchange = new ExchangeFlow(_config, _clipboardHistory,
                () => { EnsureQuickNotes(); return _quickNotes; },
                () => { if (_quickNotesWindow != null && !_quickNotesWindow.IsDisposed) _quickNotesWindow.CommitCurrent(); });
            _layoutCursor = new LayoutCursor(_config.CursorSize);
            _caretOverlay = new CaretOverlay(_config.CursorSize, _config.CaretDotMode);

            // The saved keep-awake state, re-applied before the tray items are built so their Checked
            // flags are seeded from the live state rather than the other way round. The request is
            // bound to the calling thread, and this constructor runs on the tray UI thread, which
            // lives as long as the process does.
            KeepAwake.Restore(_config.KeepSystemAwake, _config.KeepScreenOn);

            // SetSystemCursor is global and the keep-awake request changes the system idle policy -
            // guarantee both are restored even if the app is killed or throws. A clean exit also takes
            // the layout files away, so their absence tells the VS Code extension nothing is running
            // (LAYOUT-SIGNAL rule 6). Only here, in the primary instance: the forwarding and one-shot
            // paths in Program never construct this context, and must not delete a live instance's files.
            AppDomain.CurrentDomain.ProcessExit += (_, _) => { LayoutCursor.ForceRestore(); KeepAwake.Reset(); DesktopLookManager.RestoreDefaultIfPendingQuietly(); LayoutPublisher.Retract(); TrafficLightSummaryFile.Shared.Stop(); };
            AppDomain.CurrentDomain.UnhandledException += (_, _) => { LayoutCursor.ForceRestore(); KeepAwake.Reset(); DesktopLookManager.RestoreDefaultIfPendingQuietly(); LayoutPublisher.Retract(); TrafficLightSummaryFile.Shared.Stop(); };
            Application.ApplicationExit += (_, _) => { LayoutCursor.ForceRestore(); KeepAwake.Reset(); DesktopLookManager.RestoreDefaultIfPendingQuietly(); LayoutPublisher.Retract(); TrafficLightSummaryFile.Shared.Stop(); };

            // ---- Autostart ----
            if (Autostart.ManagedByWindows)
            {
                _autostartItem = new ToolStripMenuItem("Start with Windows..", null, OnOpenStartupSettings);
            }
            else
            {
                _autostartItem = new ToolStripMenuItem("Start with Windows", null, OnToggleAutostart)
                {
                    CheckOnClick = true,
                    Checked = Autostart.IsEnabled,
                };
            }

            // ---- Feature toggle items ----
            _cursorItem = new ToolStripMenuItem("Cursor: layout indicator")
            {
                CheckOnClick = true,
                Checked = _config.EnableCursorChange,
            };
            _cursorItem.CheckedChanged += OnCursorToggle;

            _caretItem = new ToolStripMenuItem("Caret: overlay label")
            {
                CheckOnClick = true,
                Checked = _config.EnableCaretOverlay,
            };
            _caretItem.CheckedChanged += OnCaretToggle;

            _dotModeItem = new ToolStripMenuItem("Caret: dot style")
            {
                CheckOnClick = true,
                Checked = _config.CaretDotMode,
                Enabled = _config.EnableCaretOverlay,
            };
            _dotModeItem.CheckedChanged += OnDotModeToggle;

            _langSwitchItem = new ToolStripMenuItem("Change the layout after converting text")
            {
                CheckOnClick = true,
                Checked = _config.EnableLanguageSwitch,
            };
            _langSwitchItem.CheckedChanged += OnLangSwitchToggle;

            _capsAfterItem = new ToolStripMenuItem("Synchronize CapsLock after the case flip")
            {
                CheckOnClick = true,
                Checked = _config.FlipCapsLockAfter,
            };
            _capsAfterItem.CheckedChanged += OnCapsAfterToggle;

            // ---- Keep-awake toggles (persisted in AppConfig since 2026-07-28) ----
            _keepAwakeItem = new ToolStripMenuItem { CheckOnClick = true, Checked = KeepAwake.KeepSystemAwake };
            _keepAwakeItem.CheckedChanged += OnKeepAwakeToggle;
            _keepScreenItem = new ToolStripMenuItem { CheckOnClick = true, Checked = KeepAwake.KeepScreenOn };
            _keepScreenItem.CheckedChanged += OnKeepScreenToggle;

            _historyEnabledItem = new ToolStripMenuItem { CheckOnClick = true, Checked = _config.EnableClipboardHistory };
            _historyEnabledItem.CheckedChanged += OnHistoryEnabledToggle;
            _historyPauseItem = new ToolStripMenuItem { CheckOnClick = true, Checked = _config.PauseClipboardHistory, Enabled = _config.EnableClipboardHistory };
            _historyPauseItem.CheckedChanged += OnHistoryPauseToggle;
            _showHistoryItem = new ToolStripMenuItem(null, null, (_, _) => _clipboardHistoryWindow.ToggleVisible())
            {
                Visible = _config.EnableClipboardHistory,
            };
            // Same discipline as the launcher submenu: present but invisible while the feature is
            // off, so a user who never enables the translator sees the menu they always had.
            _translation = new TranslationService(_config);
            _translateClipboardItem = new ToolStripMenuItem(null, null, (_, _) => TranslateClipboard())
            {
                Visible = _config.EnableTranslate,
            };
            // Same discipline as the launcher submenu and the translate entry: present but invisible
            // while the feature is off, so a user who never enables it sees the menu they always had.
            _quickNotesItem = new ToolStripMenuItem(null, null, (_, _) => ShowQuickNotes(startNew: false))
            {
                Visible = _config.EnableQuickNotes,
            };
            _symbolsItem = new ToolStripMenuItem(null, null, (_, _) => ToggleSymbols())
            {
                Visible = _config.EnableSymbols,
            };
            ToolStripMenuItem trafficLightItem = CreateTrafficLightItem();
            _screenshotItem = new ToolStripMenuItem(null, null, (_, _) => StartRegionCaptureDeferred());
            _screenshotFullItem = new ToolStripMenuItem(null, null, (_, _) => StartFullCaptureDeferred());
            _screenshotDelay.Tick += (_, _) =>
            {
                _screenshotDelay.Stop();
                switch (_screenshotDelayMode)
                {
                    case 1: StartFullCapture(); break;
                    case 2: StartRegionCapture(annotate: true); break;
                    case 3: StartFullCapture(annotate: true); break;
                    default: StartRegionCapture(); break;
                }
            };
            _hotkeysEnabledItem = new ToolStripMenuItem { CheckOnClick = true, Checked = _config.EnableHotkeys };
            _hotkeysEnabledItem.CheckedChanged += OnHotkeysEnabledToggle;
            _hotkeysOverviewItem = new ToolStripMenuItem(null, null, (_, _) => ShowTrayHotkeysFromKeyboard());
            ContextHelp.ApplicationLanguage = () => _config.UiLanguage;
            _helpItem = new ToolStripMenuItem(null, null, (_, _) => ContextHelp.Open("index", _config.UiLanguage));
            _settingsItem = new ToolStripMenuItem(null, null, (_, _) => ShowSettings());
            _exitItem = new ToolStripMenuItem(null, null, (_, _) => { OfferToStopStartedOllama(); ExitThread(); });
            InitializeExchangeClipboard();

            // ---- Menu & Tray ----
            Icon initialIcon = TryGetAppIcon();
#if NETFRAMEWORK
            var menu = new ContextMenuStrip();
            menu.RightToLeft = Localization.IsRightToLeft(_config.UiLanguage) ? RightToLeft.Yes : RightToLeft.No;
            _textMenu.RightToLeft = Localization.IsRightToLeft(_config.UiLanguage) ? RightToLeft.Yes : RightToLeft.No;
            menu.Items.Add(_showHistoryItem);
            menu.Items.Add(_historyEnabledItem);
            menu.Items.Add(_historyPauseItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(_cursorItem);
            menu.Items.Add(_caretItem);
            menu.Items.Add(_dotModeItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(_keepAwakeItem);
            menu.Items.Add(_keepScreenItem);
            menu.Items.Add(new ToolStripSeparator());
            // The Launcher submenu exists only while the feature is on (spec §4): when disabled the
            // item is invisible and the ordinary menu is exactly as long as before the feature.
            menu.Items.Add(_launcherMenu);
            menu.Items.Add(_translateClipboardItem);
            menu.Items.Add(_quickNotesItem);
            menu.Items.Add(_symbolsItem);
            menu.Items.Add(trafficLightItem);
            menu.Items.Add(_exchangeSendItem);
            menu.Items.Add(_exchangeGetItem);
            menu.Items.Add(_exchangeCancelItem);
            menu.Items.Add(_screenshotItem);
            menu.Items.Add(_screenshotFullItem);
            menu.Items.Add(_hotkeysEnabledItem);
            menu.Items.Add(_hotkeysOverviewItem);
            menu.Items.Add(_helpItem);
            menu.Items.Add(_settingsItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(_exitItem);

            // Keep dynamic state in sync when the menu opens.
            menu.Opening += (_, _) =>
            {
                // The pointer stays over the icon while the menu is open, so the hover would re-arm and
                // the popup would cover the menu (S0059 section 3.2). Held until Closed below.
                _trayHover.OnMenuOpened();
                // Both builds can now answer this truthfully: the packaged one reads the startupTask.
                _autostartItem.Checked = Autostart.IsEnabled;
                // Dot style only makes sense when the caret overlay is on.
                _dotModeItem.Enabled = _caretItem.Checked;
                _showHistoryItem.Visible = _config.EnableClipboardHistory;
                _historyPauseItem.Enabled = _historyEnabledItem.Checked;
                SetMenuCheckedQuietly(_hotkeysEnabledItem, _config.EnableHotkeys, OnHotkeysEnabledToggle);
                // The chord is shown only while it would actually fire.
                _screenshotItem.ShortcutKeyDisplayString = _config.EnableHotkeys && ScreenshotChordLive ? _screenshotHotkey.Display : null;
                _screenshotFullItem.ShortcutKeyDisplayString = _config.EnableHotkeys && ScreenshotFullChordLive ? _screenshotFullHotkey.Display : null;
                _showHistoryItem.ShortcutKeyDisplayString = _config.EnableHotkeys && HistoryChordLive ? _clipboardHistoryHotkey.Display : null;
                _quickNotesItem.ShortcutKeyDisplayString = _config.EnableHotkeys && QuickNotesChordLive ? _quickNotesHotkey.Display : null;
                _symbolsItem.ShortcutKeyDisplayString = _config.EnableHotkeys && SymbolsChordLive ? _symbolsHotkey.Display : null;
                bool exchangeLive = _config.EnableExchangeClipboard && _config.ExchangeClipboardAccounts.Count > 0;
                _exchangeSendItem.Visible = exchangeLive;
                _exchangeGetItem.Visible = exchangeLive;
                _exchangeSendItem.ShortcutKeyDisplayString = _config.EnableHotkeys && ExchangeSendChordLive ? _exchangeSendHotkey.Display : null;
                _exchangeGetItem.ShortcutKeyDisplayString = _config.EnableHotkeys && ExchangeGetChordLive ? _exchangeGetHotkey.Display : null;
                UpdateTrafficLightTray();
            };
            menu.Closed += (_, _) => _trayHover.OnMenuClosed();

            _tray = new NotifyIcon
            {
                Icon = initialIcon,
                Text = "CyrFlip",
                Visible = true,
                ContextMenuStrip = menu,
            };
            WireExchangeTrayEvents();
#else
            _textMenu.RightToLeft = Localization.IsRightToLeft(_config.UiLanguage) ? RightToLeft.Yes : RightToLeft.No;
            _tray = new Sza.UiKit.Shell.KitTrayIcon
            {
                Commands = BuildModernTrayCommands,
                DefaultCommandId = "tray.settings",
                ToolTip = "CyrFlip",
                Visible = true,
            };
            SetTrayIcon(initialIcon);
            _tray.BalloonClick += (_, _) =>
            {
                OnExchangeBalloonClicked();
                OnTrafficLightBalloonClicked();
            };
#endif

            // D3 containment (S0065 E-2): the one balloon a contained UI-thread fault shows - the
            // tray lives, the hooks are re-armed by their own watchdog, the user is told once.
            FaultContainment.RegisterReporter(_ => ShowTrayBalloon(4000, "CyrFlip",
                T("A command failed on an internal error. CyrFlip keeps running - if the hotkeys go quiet, restart it."),
                ToolTipIcon.Error));

            // ---- Tray hover popup wiring (S0059) ----
            _trayHover.HoverDwellTimeMs = Math.Max(200, SystemInformation.MouseHoverTime);
            _trayHover.ShowPopupRequested += anchor => _ui?.Post(_ => RenderTrayPopup(anchor), null);
            _trayHover.DismissPopupRequested += () => _ui?.Post(_ => HideTrayPopup(), null);
            _trayHover.HideNativeTipRequested += () => _ui?.Post(_ => SetTrayText(""), null);
            _trayHover.RestoreNativeTipRequested += () => _ui?.Post(_ => UpdateTrayTooltip(), null);
            _trayHoverTimer.Tick += (_, _) =>
            {
                _trayHover.OnDwellTimerTick(Environment.TickCount, Cursor.Position);
                if (_trayHover.State == TrayHoverState.Idle)
                    _trayHoverTimer.Stop();
            };
#if NETFRAMEWORK
            _tray.MouseMove += (_, _) =>
            {
                _trayHoverTimer.Start();
                _trayHover.OnPointerMove(Cursor.Position, Environment.TickCount);
            };
#else
            _trayPointer = new Modern.Host.TrayIconPointer(() =>
            {
                _trayHoverTimer.Start();
                _trayHover.OnPointerMove(Cursor.Position, Environment.TickCount);
            }, _trayHover.OnMenuClosed);
            if (!_trayPointer.Attached) TrayLog.Log("the tray icon's window was not found: no hover popup");
#endif
            // Track it for disposal when the first layout icon replaces it - but never dispose
            // the shared SystemIcons.Application.
            if (initialIcon != SystemIcons.Application)
                _trayIcon = initialIcon;

            _processExitTrayCleanup = (_, _) => CleanupTray();
            _unhandledTrayCleanup = (_, _) => CleanupTray();
            _appExitTrayCleanup = (_, _) => CleanupTray();
            AppDomain.CurrentDomain.ProcessExit += _processExitTrayCleanup;
            AppDomain.CurrentDomain.UnhandledException += _unhandledTrayCleanup;
            Application.ApplicationExit += _appExitTrayCleanup;

            // Tray mouse: double click opens Settings, single click walks the OS layout rotation.
            // The shell delivers the first click of a double click as an ordinary click too, so the
            // switch waits out the system double-click time before acting - otherwise every trip to
            // Settings would also flip the layout.
            _trayClickTimer.Interval = Math.Max(200, SystemInformation.DoubleClickTime);
            _trayClickTimer.Tick += (_, _) => { _trayClickTimer.Stop(); SwitchLayoutFromTray(); };
#if NETFRAMEWORK
            _tray.MouseClick += (_, e) =>
            {
                _trayHover.OnUserActionDismiss();
                if (e.Button != MouseButtons.Left) return;
                _trayClickTimer.Stop();
                _trayClickTimer.Start();
            };
            _tray.MouseDoubleClick += (_, e) =>
            {
                _trayHover.OnUserActionDismiss();
                if (e.Button != MouseButtons.Left) return;
                _trayClickTimer.Stop();
                ShowSettings();
            };
#else
            _tray.Click += (_, _) =>
            {
                _trayHover.OnUserActionDismiss();
                _trayClickTimer.Stop();
                _trayClickTimer.Start();
            };
            _tray.DoubleClick += (_, _) =>
            {
                _trayHover.OnUserActionDismiss();
                _trayClickTimer.Stop();
                ShowSettings();
            };
#endif
            _clipboardHistoryWindow.VisibleChanged += (_, _) =>
            {
                UpdateTrayTexts();
                if (_applyingSettings) return;
                // Remember whether the manager window is open so the next launch restores that
                // state: if you closed it, it stays closed instead of always reopening.
                if (_config.ShowClipboardHistoryOnStartup != _clipboardHistoryWindow.Visible)
                {
                    _config.ShowClipboardHistoryOnStartup = _clipboardHistoryWindow.Visible;
                    _config.Save();
                }
            };
            UpdateTrayTexts();

            _indicator.LayoutChanged += OnLayoutChanged;
            // Every hook event is handed to the UI thread and nothing is done inside the callback -
            // which runs while the whole machine's keyboard waits on us, under the ~300 ms
            // LowLevelHooksTimeout after which Windows silently drops the hook. What used to run in
            // there: file I/O (the translator's log), showing a window with AttachThreadInput (the
            // history), and spinning up a thread (the flips). The callback still decides whether to
            // swallow the key before it returns - only the work moves.
            // First, so it is posted ahead of the chord's own action: tap the mask key while the
            // modifiers are still down, or Windows reads their release as a bare Ctrl+Shift / Alt
            // gesture (layout switch, menu bar) - it never saw the trigger (ticket S0004, KC-4).
            _hook.ChordFired += held => _ui?.Post(_ => KeyInjection.SendMask(held), null);
            _hook.CaseHotkeyPressed += (_, _) => _ui?.Post(_ => OnCaseHotkeyPressed(null, EventArgs.Empty), null);
            _hook.ClipboardHistoryHotkeyPressed += (_, _) => _ui?.Post(_ => { if (HistoryChordLive) _clipboardHistoryWindow.ToggleVisible(); }, null);
            _hook.QuickNotesHotkeyPressed += (_, _) => _ui?.Post(_ => ShowQuickNotes(startNew: true), null);
            _hook.SymbolsHotkeyPressed += (_, _) => _ui?.Post(_ => OnSymbolsHotkeyPressed(), null);
            _hook.TrafficLightHotkeyPressed += (_, _) => _ui?.Post(_ => OnTrafficLightHotkeyPressed(), null);
            // The chord starts the grab at once - that is what freezes a tooltip or an open menu (S0026 scenario 2).
            _hook.ScreenshotHotkeyPressed += (_, _) => _ui?.Post(_ => StartRegionCapture(), null);
            _hook.ScreenshotFullHotkeyPressed += (_, _) => _ui?.Post(_ => StartFullCapture(), null);
            _hook.ScreenshotAnnotateAreaHotkeyPressed += (_, _) => _ui?.Post(_ => StartRegionCapture(annotate: true), null);
            _hook.ScreenshotFullAnnotateHotkeyPressed += (_, _) => _ui?.Post(_ => StartFullCapture(annotate: true), null);
            _hook.ScreenshotFolderHotkeyPressed += (_, _) => _ui?.Post(_ => OpenScreenshotFolder(), null);
            _hook.LayoutConversionHotkeyPressed += id => _ui?.Post(_ => OnLayoutConversionHotkeyPressed(id), null);
            _hook.LauncherHotkeyPressed += OnLauncherHotkeyPressed; // already posts, and re-checks the switch there
            _hook.TranslateHotkeyPressed += id => _ui?.Post(_ => OnTranslateHotkeyPressed(id), null);
            _hook.CancelKeyPressed += (_, _) => _ui?.Post(_ => CancelTranslationFromEscape(), null);
            // F6 into the finished translation popup and back out (S0045 K1).
            _hook.FocusKeyPressed += (_, _) => _ui?.Post(_ =>
            {
                if (_translateWindow != null && !_translateWindow.IsDisposed) _translateWindow.ToggleKeyboardFocus();
            }, null);
            // Mouse chord → own context menu. The probe starts on the press so the 80-150 ms the user
            // spends holding the button pays for it; the menu itself is only ever shown from the UI
            // thread, never from inside the hook callback.
            _mouseHook.ChordPressed += (x, y) =>
            {
                // First, the mask key, posted like the keyboard chord's (KC-4): Windows never saw the
                // swallowed click, so the release of the Alt or Shift of the chord would reach it as a
                // bare tap - menu mode in Notepad/Explorer/Office, an IME mode switch (S0033 KC2-3).
                // Only the snapshot is taken in here; the SendInput runs on the UI thread, still
                // well before the user lets go of the modifier.
                SideModifiers held = PhysicalModifiers.Shared.Snapshot();
                if ((held & ~SideModifiers.Ctrl) != 0)
                    _ui?.Post(_ => KeyInjection.SendMask(held), null);
                // Remember the window the menu is being opened over. Every action of this menu
                // synthesizes input, and synthesized input follows the foreground window - so the
                // one thing we must not lose is which window that was before the menu appeared.
                _textMenuTarget = WindowInterop.GetForegroundWindow();
                // The pointer position is half the question: in read-only text the selection is
                // under the pointer while the focus is elsewhere entirely (see SelectionProbe).
                // Stamp and signal only - the probe thread already exists (S0030 HT-3).
                _selectionProbe = _probeWorker?.Request(x, y);
            };
            _mouseHook.ChordReleased += (x, y) => _ui?.Post(_ => ShowTextContextMenu(x, y), null);
            _hook.TextMenuHotkeyPressed += (_, _) => _ui?.Post(_ => OpenTextMenuFromKeyboard(), null);
            _mouseHook.ForeignButtonDown += (x, y) => _ui?.Post(_ => CloseTextMenuIfOutside(x, y), null);
            _textMenu.Closed += (_, e) =>
            {
                _mouseHook.UpdateForeignClickWatch(false);
                // A menu opened from the keyboard held the foreground; closed without a command (Esc,
                // a click elsewhere) it hands it back. A command does that itself (DeferOnTarget).
                if (_textMenuFromKeyboard && e.CloseReason != ToolStripDropDownCloseReason.ItemClicked)
                    _ui?.Post(_ => RestoreTargetForeground(), null);
                _textMenuFromKeyboard = false;
            };
            _clipboardHistory.ItemTooLarge += (_, _) => ShowTrayBalloon(2000, "CyrFlip", T("Fragment is too large for history (>128 KB)."), ToolTipIcon.Info);
            _clipboardHistory.ClearFailed += (_, _) => ShowTrayBalloon(3000, "CyrFlip",
                T("The clipboard history file is in use by another program and was not deleted. Try clearing again."), ToolTipIcon.Warning);
            // Once per session: the service raises it for the first failed write only (S0031 CH2-4).
            _clipboardHistory.WriteFailed += (_, _) => ShowTrayBalloon(4000, "CyrFlip",
                T("Writing to the clipboard history file failed - new entries may not survive a restart."), ToolTipIcon.Warning);
            _clipboardHistory.EraseFailed += (_, _) => ShowTrayBalloon(4000, "CyrFlip",
                T("Could not delete the clipboard history entry. Try again."), ToolTipIcon.Warning);
            // Once per session, like the quick notes: a damaged line now costs only itself (S0005 CH-2).
            // The replay finishes on the pool now (S0064 H-5), so the count arrives with its
            // ReplayFinished instead of being read out of the service's constructor.
            _clipboardHistory.ReplayFinished += (_, _) =>
            {
                if (_clipboardHistory.SkippedRecords > 0)
                    ShowTrayBalloon(4000, "CyrFlip",
                        Localization.Format(T, "Unreadable clipboard history records: {0}. The rest of the history is there.",
                            _clipboardHistory.SkippedRecords), ToolTipIcon.Warning);
            };
            // Once per start while any stored value is unreadable (S0007 CF-1): each fell back to its
            // own default, and the tables and snapshots among them stay untouched on disk.
            if (_config.UnreadableValues.Count > 0)
                ShowTrayBalloon(4000, "CyrFlip",
                    T("Some CyrFlip settings could not be read and were left as they are."), ToolTipIcon.Warning);
            ShowDesktopLookRecoveryNoticeIfNeeded();
            _caretOverlay.Start();
            _indicator.Start();

            // History is an opt-in feature, but once opted in it should be available immediately
            // after every subsequent launch rather than waiting for a tray action.
            if (_config.EnableClipboardHistory && _config.ShowClipboardHistoryOnStartup)
                _clipboardHistoryWindow.ToggleVisible();

            // The WinForms sync context - lets the background flip thread post tray feedback to the UI.
            // It exists because a control was created on this thread before this line (the field
            // initializers already build one); nothing that needs it may run before it is read here.
            // The clipboard history does not use it at all: it posts to its own window (S0031 CH2-2).
            _ui = SynchronizationContext.Current;
            // From here every save that Windows refuses is said to the person (CYRFLP-0463).
            AppConfig.SaveReported += OnSaveReported;

            // Only now, for the same reason the mouse hook and the IPC listener wait: every hook
            // event is posted to _ui, so a chord pressed while it was still null would be swallowed
            // and then dropped - the key eaten, nothing done.
            _hook.Install(_caseHotkey, _clipboardHistoryHotkey, _quickNotesHotkey,
                _config.DeferToRemoteDesktop, _config.EnableHotkeys,
                _config.EnableCaseHotkey, HistoryChordLive, QuickNotesChordLive);
            _hook.UpdateSymbolsHotkey(_symbolsHotkey);
            // The traffic light's chord and - only when switched on - its module (S0069 D6).
            StartTrafficLightAtLaunch();
            // The scheduled-operations worker, x64 only and only while ScheduledWorkerEnabled (CYRFLP-0253).
            StartScheduledWorkerAtLaunch();
            OnNotesSyncConditionsChanged();
            RefreshRemoteCommands();
            TryStartSamePcAutoJoinOnLaunch();
            _hook.UpdateScreenshotHotkey(_screenshotHotkey);
            _hook.UpdateScreenshotFullHotkey(_screenshotFullHotkey);
            _hook.UpdateScreenshotAnnotateAreaHotkey(_screenshotAnnotateAreaHotkey);
            _hook.UpdateScreenshotFullAnnotateHotkey(_screenshotFullAnnotateHotkey);
            _hook.UpdateScreenshotFolderHotkey(_screenshotFolderHotkey);
            // Chords that arrived with an update (S0071) are checked at launch like the folder and
            // text menu chords were: a token another CyrFlip action owns stays theirs, and this
            // switch is turned back off rather than bound twice.
            if (ScreenshotChordLive && Chords().CyrFlipOwnerOf(ParsedScreenshotHotkey(), ChordKind.Screenshot) != null)
            {
                _config.EnableScreenshotHotkey = false;
                _config.Save();
            }
            if (ScreenshotFullChordLive && Chords().CyrFlipOwnerOf(ParsedScreenshotFullHotkey(), ChordKind.ScreenshotFull) != null)
            {
                _config.EnableScreenshotFullHotkey = false;
                _config.Save();
            }
            if (ScreenshotAnnotateAreaChordLive && Chords().CyrFlipOwnerOf(ParsedScreenshotAnnotateAreaHotkey(), ChordKind.ScreenshotAnnotateArea) != null)
            {
                _config.EnableScreenshotAnnotateAreaHotkey = false;
                _config.Save();
            }
            if (ScreenshotFullAnnotateChordLive && Chords().CyrFlipOwnerOf(ParsedScreenshotFullAnnotateHotkey(), ChordKind.ScreenshotFullAnnotate) != null)
            {
                _config.EnableScreenshotFullAnnotateHotkey = false;
                _config.Save();
            }
            _hook.UpdateScreenshotEnabled(ScreenshotChordLive);
            _hook.UpdateScreenshotFullEnabled(ScreenshotFullChordLive);
            _hook.UpdateScreenshotAnnotateAreaEnabled(ScreenshotAnnotateAreaChordLive);
            _hook.UpdateScreenshotFullAnnotateEnabled(ScreenshotFullAnnotateChordLive);
            _screenshotFullChordWasLive = ScreenshotFullChordLive;
            _screenshotAnnotateAreaChordWasLive = ScreenshotAnnotateAreaChordLive;
            _screenshotFullAnnotateChordWasLive = ScreenshotFullAnnotateChordLive;
            // Going live is checked like assigning it (S0057 3.1, the S0045 K2 discipline): a
            // chord the user had already given to something else stays theirs, and this one is
            // switched off rather than bound twice.
            if (ScreenshotFolderChordLive && Chords().CyrFlipOwnerOf(ParsedScreenshotFolderHotkey(), ChordKind.ScreenshotFolder) != null)
            {
                _config.EnableScreenshotFolderHotkey = false;
                _config.Save();
            }
            _hook.UpdateScreenshotFolderEnabled(ScreenshotFolderChordLive);
            _screenshotFolderChordWasLive = ScreenshotFolderChordLive;
            // The one opener behind the chord and the settings button (S0057): the probe runs on
            // a pool worker, never on this - the keyboard hook's - thread.
            _screenshotFolderOpener = new ScreenshotFolderOpener(
                () => _config.ScreenshotFolder,
                () => _lastScreenshotFolder,
                _ui,
                T,
                (timeout, text, icon) =>
                {
                    if (icon == ToolTipIcon.Warning) ShowWarningBalloon(timeout, text);
                    else ShowInfoBalloon(timeout, text);
                });
            // The chord arrived with an update (S0045 K2): a chord the user had already given to something
            // else stays theirs, and this one is switched off rather than bound twice.
            if (TextMenuChordLive && Chords().CyrFlipOwnerOf(ParsedTextMenuHotkey(), ChordKind.TextMenu) != null)
            {
                _config.EnableTextMenuHotkey = false;
                _config.Save();
            }
            _hook.UpdateTextMenuHotkey(ParsedTextMenuHotkey());
            _hook.UpdateTextMenuEnabled(TextMenuChordLive);
            _textMenuChordWasLive = TextMenuChordLive;
            _hook.UpdateConversionProfiles(_config.LayoutConversionProfiles);
            BindTranslationHotkeys();
            _hookWatchdog.Interval = HookWatchdogIntervalMs;
            _hookWatchdog.Tick += (_, _) => OnHookWatchdogTick();
            // Keys pressed or released on the lock screen never reached the hook.
            Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;
            _hookWatchdog.Start();

            // Launcher surfaces (tray submenu + Jump List + hook chords) and the command listener.
            // Started after _ui is captured: the IPC thread posts every command to the UI thread.
            // The listener always runs, for /exit and /launcher-settings alone while the launcher is
            // off (S0008 LS-2, S0060 P7-n) - RefreshLauncherSurfaces tells it which commands it may pass on.
            // The same pipe answers the commands of APP-COMMANDS (S0107): OnAppCommandRequest runs on the listener's
            // thread and hands each command to the UI thread itself.
            _launcherIpc = new LauncherIpc(cmd => _ui?.Post(_ => OnLauncherIpcCommand(cmd), null), onRequest: OnAppCommandRequest);
            RefreshLauncherSurfaces();
            // The mouse hook, likewise, only after _ui exists - its callback posts to the UI thread.
            RefreshContextMenuBinding();
            _launcherIpc.Start();

            // Sign-out / shutdown: the one exit on which neither Dispose nor ApplicationExit runs.
            _sessionEnd.QueryEnding += (_, _) => FlushQuickNotes();
            _sessionEnd.Ending += (_, _) => OnSessionEnding();
            // A system cursor reload (pointer size or colour, a theme, another tool) takes the branded
            // I-beam away, and a pointer-size or scaling change asks for a new size (S0011 LI-3, LI-6).
            _sessionEnd.SettingChanged += action => _layoutCursor.OnSystemCursorsChanged(action == WindowInterop.SPI_SETCURSORS);
            _sessionEnd.DisplayChanged += (_, _) =>
            {
                _layoutCursor.OnSystemCursorsChanged(cursorsReloaded: false);
                _caretOverlay.OnDisplayChanged(); // the badge re-reads its monitor's DPI (S0036 UI-4)
            };
            // Windows switched light/dark, high contrast or its colours: every open window follows (S0020).
            _sessionEnd.ThemeSignal += (_, _) => ThemeManager.OnSystemSignal();

            if (FirstRun.ShouldShow(_config.IsFirstRun, _config.WelcomeShown))
            {
                _welcomePending = true;
                if (openSettingsOnStart) { _settingsQueued = true; _queuedSettingsPage = SettingsPageKey.General; }
            }
            // Ask about restoring a settings backup before the welcome tour so restoring never
            // silently overwrites choices just made in the tour (CYRFLP-0310).
            _backupOfferPending = true;
            _ui?.Post(_ => RunStartupPrompts(openSettingsOnStart), null);

            if (initialCommand == LauncherIpc.ClipboardSendCommand)
                _ui?.Post(_ => SendExchangeClipboard(), null);
            else if (initialCommand == LauncherIpc.ClipboardGetCommand)
                _ui?.Post(_ => GetExchangeClipboard(), null);
        }

        private void OnLayoutChanged(string code, string klid, bool capsOn)
        {
#if CYRFLIP_DEBUG_TRACE
            long debugScope = DebugTrace.EnterUiScope("OnLayoutChanged");
            try
            {
#endif
            _currentLayout = code;
            _currentKlid = klid;
            _capsOn = capsOn;

            // Cursor indicator (global I-beam replacement). A 1px frame flags CapsLock.
            if (_config.EnableCursorChange)
                _layoutCursor.Apply(code, klid, capsOn);
            else
                _layoutCursor.Restore();

            // Caret overlay (text label or dot near the blinking caret).
            _caretOverlay.SetLayout(_config.EnableCaretOverlay ? code : "", klid, capsOn);
            LayoutPublisher.Publish(code, klid);

            UpdateTrayTooltip();
            Icon icon = CursorIndicator.RenderIcon(code, klid, capsOn);
            SetTrayIcon(icon);
            _trayIcon?.Dispose();
            _trayIcon = icon;
#if CYRFLIP_DEBUG_TRACE
            }
            finally { DebugTrace.ExitUiScope("OnLayoutChanged", debugScope); }
#endif
        }

        private void OnCaseHotkeyPressed(object? sender, EventArgs e)
            => RunClipboardOp(
#if !NETFRAMEWORK
                () => _clipboard.FlipCase(_config.FlipCapsLockAfter, _config.FixLastWordWhenNoSelection),
#else
                () => _clipboard.FlipCase(_config.FlipCapsLockAfter),
#endif
                ClipboardHandler.FlipResult.Flipped, _config.IncrementCaseFlipCount);

        private void OnLayoutConversionHotkeyPressed(string id)
        {
            LayoutConversionProfile? profile = _config.LayoutConversionProfiles.Find(p => p.Id == id && p.Enabled);
            if (profile == null) return;
#if !NETFRAMEWORK
            RunClipboardOp(() => _clipboard.ConvertLayout(profile, _config.EnableLanguageSwitch, _config.ConvertSymbols, _config.FixLastWordWhenNoSelection),
                ClipboardHandler.FlipResult.Flipped, _config.IncrementFlipCount);
#else
            RunClipboardOp(() => _clipboard.ConvertLayout(profile, _config.EnableLanguageSwitch, _config.ConvertSymbols),
                ClipboardHandler.FlipResult.Flipped, _config.IncrementFlipCount);
#endif
        }

        private void OnConversionProfilesChanged()
        {
            _config.Save();
            _hook.UpdateConversionProfiles(_config.LayoutConversionProfiles);
            UpdateTrayTooltip();
        }

        /// <summary>
        /// Run a clipboard transform off the hook on a dedicated background thread. Every layout
        /// conversion and the case flip share one <see cref="_busy"/> guard so they never run
        /// concurrently (all synthesize Ctrl+C/Ctrl+V and own the clipboard) and so key auto-repeat
        /// can't re-enter.
        /// </summary>
        /// <param name="suppressHistory">
        /// False only for the context menu's own Copy/Cut: a flip's internal copy is scaffolding and
        /// has no business in the history, but a copy the user explicitly asked for is the point.
        /// </param>
        private void RunClipboardOp(Func<ClipboardHandler.FlipResult> op,
            ClipboardHandler.FlipResult countOn, Action onCounted, bool suppressHistory = true)
        {
            if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            {
                // Used to return in silence, exactly like a dead hotkey - and a clipboard owner that
                // hangs can keep the guard taken for seconds (ticket S0009, FP-5). The translator
                // already said so; the flips now say it too, at most once per BusyNotice interval.
                long now = PasteWait.NowMs();
                if (BusyNotice.ShouldShow(_busyNoticeShownAtMs, now))
                {
                    _busyNoticeShownAtMs = now;
                    ShowTrayBalloon(2000, "CyrFlip",
                        T("Another clipboard operation has not finished yet. Try again in a second."), ToolTipIcon.Info);
                }
                return;
            }

            StartClipboardWorker(() =>
            {
                // Bracketed by the operation, not by the clock: the history skips everything up to the
                // clipboard's state after the restore, however long the flip took (S0005 CH-5).
                if (suppressHistory) _clipboardHistory.SuppressBegin();
                try
                {
                    ClipboardHandler.FlipResult result = op();
                    if (result == countOn)
                        onCounted();
                    _ui?.Post(_ => ShowFlipResult(result), null);
                }
                catch (Exception ex)
                {
                    // S0065 E-3: the chord was consumed with no balloon and no log line - the
                    // user could not tell a fault from a dead hotkey. The type goes to the flip
                    // log (never the message - APP-BEHAVIOUR rule 6), the user gets the existing
                    // "could not read or replace the selection" balloon.
                    ClipboardFlipLog.Log("flip worker error: " + ex.GetType().Name);
                    _ui?.Post(_ => ShowFlipResult(ClipboardHandler.FlipResult.Failed), null);
                }
                finally
                {
                    if (suppressHistory) _clipboardHistory.SuppressEnd();
                    Interlocked.Exchange(ref _busy, 0);
                }
            });
        }

        /// <summary>
        /// Starts <paramref name="body"/> on a background worker for a caller that already holds
        /// <see cref="_busy"/>. The worker's own <c>finally</c> releases the guard - and never runs if
        /// the thread never starts, so a <c>Thread.Start</c> that throws (out of memory, thread quota)
        /// used to leave every flip, case flip, capture and translation dead until a restart, silently.
        /// The release lives here, once, so the pattern cannot drift between call sites.
        /// </summary>
        private void StartClipboardWorker(ThreadStart body) => StartClipboardWorker(ref _busy, body);

        /// <summary>The testable core of <see cref="StartClipboardWorker(ThreadStart)"/>; <paramref name="start"/> is the seam.</summary>
        internal static void StartClipboardWorker(ref int busy, ThreadStart body, Action<Thread>? start = null)
        {
            var thread = new Thread(body) { IsBackground = true };
            try { (start ?? (t => t.Start()))(thread); }
            catch { Interlocked.Exchange(ref busy, 0); throw; }
        }

        /// <summary>How often both low-level hooks are re-armed. See <see cref="OnHookWatchdogTick"/>.</summary>
        private const int HookWatchdogIntervalMs = 60 * 1000;

        /// <summary>Consecutive failures before the user is told; a single one is not worth a balloon.</summary>
        private const int HookFailuresBeforeWarning = 3;

        /// <summary>
        /// Re-arm the low-level hooks. Windows removes a hook whose thread overran
        /// <c>LowLevelHooksTimeout</c> (~300 ms) and reports that to nobody - the app keeps running
        /// with every chord dead, which is exactly the "hotkeys stopped working after a while"
        /// failure. There is no way to query whether we are still hooked, so the hook is simply put
        /// back every minute: two API calls, microseconds, against a failure that otherwise lasts
        /// until the user restarts CyrFlip.
        ///
        /// <para>A failure to re-arm is real (the hook is gone), but a single one is not worth
        /// interrupting anybody - it is retried on the next tick, and only a run of them earns one
        /// balloon. The counter resets on success, so the warning cannot repeat every minute.</para>
        /// </summary>
        private void OnSessionSwitch(object sender, Microsoft.Win32.SessionSwitchEventArgs e)
        {
            // Raised on a SystemEvents thread; the table and the fired-trigger state belong to the
            // hook's (UI) thread.
            if (e.Reason == Microsoft.Win32.SessionSwitchReason.SessionUnlock)
                _ui?.Post(_ => _hook.RefreshModifiers(), null);
        }

        private void OnHookWatchdogTick()
        {
#if CYRFLIP_DEBUG_TRACE
            long debugScope = DebugTrace.EnterUiScope("HookWatchdog");
#endif
            // The system's modifier state is false while a clipboard operation is synthesizing keys,
            // so the physical table is only re-read from it while none is (ticket S0004, KC-1).
            bool kbdOk = _hook.Reinstall(refreshModifiers: Volatile.Read(ref _busy) == 0);
            bool mouseOk = _mouseHook.Reinstall();
            bool ok = kbdOk & mouseOk;
#if CYRFLIP_DEBUG_TRACE
            DebugTrace.RecordHookWatchdog(
                Stopwatch.GetTimestamp() - debugScope,
                kbdOk,
                mouseOk,
                _mouseHook.Installed);
            DebugTrace.ExitUiScope("HookWatchdog", debugScope);
#endif

            if (ok)
            {
                _hookReinstallFailures = 0;
                return;
            }

            _hookReinstallFailures++;
            if (_hookReinstallFailures != HookFailuresBeforeWarning) return;
            ShowTrayBalloon(4000, "CyrFlip",
                T("Windows will not grant the keyboard hook - the hotkeys may not work. Restarting CyrFlip usually helps."),
                ToolTipIcon.Warning);
        }

        private void ShowFlipResult(ClipboardHandler.FlipResult result)
        {
            (string text, ToolTipIcon icon, int timeout)? notice = FlipResultNotice(result, T);
            if (notice != null)
                ShowTrayBalloon(notice.Value.timeout, "CyrFlip", notice.Value.text, notice.Value.icon);
        }

        /// <summary>
        /// What one flip outcome says, or null when it says nothing (a flip that flipped). The pure
        /// core of <see cref="ShowFlipResult"/> so the sentences are testable without a tray.
        /// S0065 E-4: <see cref="ClipboardHandler.FlipResult.NoChange"/> and
        /// <see cref="ClipboardHandler.FlipResult.Cancelled"/> used to be consumed without a word -
        /// exactly the "indistinguishable from a dead hotkey" the busy balloon was written to end,
        /// except this time the hotkey had just fired.
        /// </summary>
        internal static (string text, ToolTipIcon icon, int timeout)? FlipResultNotice(
            ClipboardHandler.FlipResult result, Func<string, string> translate)
        {
            switch (result)
            {
                case ClipboardHandler.FlipResult.NoSelection:
                    return (translate("Nothing selected. I flip text, not thin air - highlight something first."), ToolTipIcon.Info, 1500);
                case ClipboardHandler.FlipResult.Failed:
                    return (translate("Couldn't read or replace the selection. The clipboard had other plans."), ToolTipIcon.Warning, 2000);
                case ClipboardHandler.FlipResult.TooLarge:
                    return (translate("The selection is too large to convert (over a million characters). Select a part of it."), ToolTipIcon.Info, 2500);
                case ClipboardHandler.FlipResult.NoChange:
                    return (translate("The text is already in this layout - nothing to convert."), ToolTipIcon.Info, 1500);
                case ClipboardHandler.FlipResult.Cancelled:
                    return (translate("The window changed - the conversion was cancelled."), ToolTipIcon.Info, 1500);
                default:
                    return null;
            }
        }

        /// <summary>The balloon for a capture of the translator or the quick notes that did not produce text.</summary>
        private void ShowCaptureResult(ClipboardHandler.CaptureResult result)
        {
            switch (result)
            {
                case ClipboardHandler.CaptureResult.Failed: ShowFlipResult(ClipboardHandler.FlipResult.Failed); break;
                case ClipboardHandler.CaptureResult.TooLarge: ShowFlipResult(ClipboardHandler.FlipResult.TooLarge); break;
                default: ShowFlipResult(ClipboardHandler.FlipResult.NoSelection); break;
            }
        }

        // ---- Text context menu (spec: PLAN/ContextMenu_Spec_Idea_v0.1.md) ----

        /// <summary>
        /// Install, retune or remove the mouse hook to match the settings. While the feature is off
        /// the hook is <b>not installed at all</b>: a WH_MOUSE_LL hook sits in the path of every
        /// mouse move on the machine, and a GC pause on its thread stalls the pointer system-wide.
        /// </summary>
        private void RefreshContextMenuBinding()
        {
            if (_config.EnableContextMenu)
            {
                MouseChord chord = MouseChord.Parse(_config.ContextMenuChord);
                // The probe's thread lives exactly as long as the hook, created here rather than
                // inside the hook callback (S0030 HT-3).
                _probeWorker ??= new SelectionProbe.Worker();
                try
                {
                    if (_mouseHook.Installed) _mouseHook.UpdateChord(chord);
                    else _mouseHook.Install(chord);
                }
                catch
                {
                    // A hook Windows refuses is a feature that does not work, not a crash.
                    ShowTrayBalloon(3000, "CyrFlip",
                        T("Could not hook the mouse; the context menu will not open."),
                        ToolTipIcon.Warning);
                }
                return;
            }

            _probeWorker?.Dispose();
            _probeWorker = null;
            if (!_mouseHook.Installed) return;
            if (_textMenu.Visible) _textMenu.Close();
            _mouseHook.Dispose();
        }

        /// <summary>The context-menu settings changed (the settings window writes straight into the config).</summary>
        private void OnContextMenuChanged()
        {
            // The keyboard chord going live is checked like assigning it (ticket S0004, KC-6).
            if (TextMenuChordLive && !_textMenuChordWasLive
                && Hotkey.TryParse(_config.TextMenuHotkey, out Hotkey chord)
                && !ChordIsFree(chord, ChordKind.TextMenu, askAboutWindows: false))
            {
                _config.EnableTextMenuHotkey = false;
                _ui?.Post(_ => RefreshSettingsState(), null);
            }
            _textMenuChordWasLive = TextMenuChordLive;
            _hook.UpdateTextMenuHotkey(ParsedTextMenuHotkey());
            _hook.UpdateTextMenuEnabled(TextMenuChordLive);
            _config.Save();
            RefreshContextMenuBinding();
        }

        /// <summary>
        /// The chord was released: collect whatever the selection probe has and show the menu at the
        /// pointer. Collecting can block this thread for the remainder of
        /// <see cref="SelectionProbe.BudgetMs"/> - deliberately bounded well under the 300 ms Windows
        /// gives a low-level hook, since the keyboard hook shares this thread.
        /// </summary>
        private void ShowTextContextMenu(int x, int y, bool fromKeyboard = false)
        {
            if (!_config.EnableContextMenu) return;
            if (_textMenu.Visible) _textMenu.Close();

            SelectionSnapshot selection = _selectionProbe?.Collect() ?? SelectionSnapshot.Unknown;
            _selectionProbe = null;

            // Actions that synthesize input go through DeferOnTarget: they must land in the window the
            // menu was opened over. The two that merely open a window of ours use plain Defer.
            // The menu state is read once here, before the build, because the log line below reports
            // its clipboard flag - the same single read, not a second probe of the clipboard.
            TextContextMenuState menuState = BuildTextMenuState(selection);
            TextContextMenu.Rebuild(_textMenu, menuState, T,
                command => { TextMenuLog.Log("click: " + command); DeferOnTarget(() => RunEditCommand(command)); },
                target => { TextMenuLog.Log("click: launch " + target.Kind); Defer(() => LaunchSelection(target)); },
                id => { TextMenuLog.Log("click: conversion"); DeferOnTarget(() => OnLayoutConversionHotkeyPressed(id)); },
                () => { TextMenuLog.Log("click: case flip"); DeferOnTarget(() => OnCaseHotkeyPressed(null, EventArgs.Empty)); },
                id => { TextMenuLog.Log("click: translate"); DeferOnTarget(() => OnTranslateHotkeyPressed(id)); },
                () => { TextMenuLog.Log("click: quick note"); DeferOnTarget(CaptureSelectionIntoQuickNote); },
                _config.EnableScenarioLauncher ? (Action<ToolStripMenuItem>)FillLauncherSubmenu : null,
                () => { TextMenuLog.Log("click: history"); Defer(() => _clipboardHistoryWindow.ToggleVisible()); },
                () => { TextMenuLog.Log("click: settings"); Defer(ShowSettings); },
                () => { TextMenuLog.Log("click: symbols"); Defer(ToggleSymbols); });

            if (_textMenu.Items.Count == 0) return;
            TextContextMenu.ApplyProfile(_textMenu, UiProfileManager.Current, ref _textMenuFont);
            // The selected text itself is deliberately absent from the log - only its shape: counts,
            // the per-source verdicts and the clipboard flag, never content (S0133; S0087 section 4
            // named this line as the instrument a greyed-menu report needs).
            TextMenuLog.Log("menu shown at " + x + "," + y + " with " + _textMenu.Items.Count
                + " items, selection=" + selection.State
                + (selection.Text == null ? ", text unavailable" : ", text " + selection.Text.Length + " chars")
                + (menuState.ClipboardHasText ? ", clipboard text" : ", clipboard no text")
                + ", sources " + TextMenuLog.DescribeSources(selection)
                + ", target " + TextMenuLog.Describe(_textMenuTarget));

            // A drop-down whose owner is not the foreground window never sees the click that should
            // dismiss it - so the mouse hook watches for one while the menu is up. SetForegroundWindow
            // (the trick the taskbar button uses) is out of the question here: it would take the focus
            // away from the very field whose selection we are about to work on.
            _mouseHook.UpdateForeignClickWatch(true);
            if (fromKeyboard)
            {
                // The menu never takes the focus from the selection when the mouse opened it; from the
                // keyboard the arrows have to reach it, so it takes the foreground the way the tray's
                // own menu does - through a hidden window of ours - and hands it back on close.
                _textMenuFromKeyboard = true;
                ForegroundActivator.Activate(_sessionEnd.Handle);
            }
            _textMenu.Show(new Point(x, y));
            if (_textMenu.IsHandleCreated && !ForegroundActivator.EnsureTopMostNoActivate(_textMenu.Handle))
                TextMenuLog.Log("menu topmost failed: ex=0x"
                    + WindowInterop.GetWindowLong(_textMenu.Handle, WindowInterop.GWL_EXSTYLE).ToString("X8"));
            if (fromKeyboard) SelectFirstTextMenuItem();
        }

        /// <summary>
        /// The keyboard chord (S0045 K2, <c>INPUT-PARITY</c> rule 1): the same menu, opened at the text
        /// caret - the system caret, else the one the caret overlay last found in this window, else the
        /// pointer. The selection probe is asked at that point exactly as for the mouse chord; there is
        /// no held button to pay for it here, so <see cref="SelectionProbe.MaxWaitMs"/> is the cost.
        /// </summary>
        private void OpenTextMenuFromKeyboard()
        {
            if (!_config.EnableContextMenu || !_config.EnableTextMenuHotkey) return;
            IntPtr target = WindowInterop.GetForegroundWindow();
            Point at = TextMenuAnchor(target);
            _textMenuTarget = target;
            _selectionProbe = _probeWorker?.Request(at.X, at.Y);
            TextMenuLog.Log("keyboard chord at " + at.X + "," + at.Y);
            ShowTextContextMenu(at.X, at.Y, fromKeyboard: true);
        }

        /// <summary>Just below the caret's line, so the menu never covers the selection's own line.</summary>
        private Point TextMenuAnchor(IntPtr window)
        {
            if (CaretOverlay.TrySystemCaret(window, out CaretRect caret) || _caretOverlay.TryGetRecentCaret(window, out caret))
                return new Point(caret.X, caret.Bottom + 2);
            return Cursor.Position;
        }

        private void SelectFirstTextMenuItem()
        {
            foreach (ToolStripItem item in _textMenu.Items)
                if (item.Available && item.Enabled && item.CanSelect && !(item is ToolStripSeparator) && !(item is ToolStripLabel))
                {
                    item.Select();
                    return;
                }
        }

        /// <summary>
        /// The outside click that dismisses the menu - and the single most dangerous line in this
        /// feature, because it runs on the <b>button-down</b> while the item's <c>Click</c> is only
        /// raised on the button-up. Get "outside" wrong and the menu closes in between: the item is
        /// disposed before it is ever clicked, and every command silently does nothing.
        ///
        /// So "inside" is not decided by comparing coordinates against a drop-down's bounds - which
        /// misses the sub-menu (a window of its own) and trusts WinForms' idea of a top-level
        /// control's rectangle. It is decided by asking Windows <b>which window is under the
        /// pointer</b>: if it belongs to this process, the click is ours and the menu stays.
        /// </summary>
        private void CloseTextMenuIfOutside(int x, int y)
        {
            if (!_textMenu.Visible) return;
            if (OverOwnWindow(x, y)) return;
            TextMenuLog.Log("outside click at " + x + "," + y + " -> closing the menu");
            _textMenu.Close();
        }

        private static readonly uint OwnProcessId = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;

        private static bool OverOwnWindow(int x, int y)
        {
            IntPtr hwnd = WindowInterop.WindowFromPoint(new WindowInterop.POINT { X = x, Y = y });
            if (hwnd == IntPtr.Zero) return false;
            WindowInterop.GetWindowThreadProcessId(hwnd, out uint pid);
            return pid == OwnProcessId;
        }

        /// <summary>
        /// Everything the menu's shape depends on, read once per opening. Chords are shown only while
        /// they would actually fire, so the menu never advertises a hotkey the user has switched off.
        /// </summary>
        private TextContextMenuState BuildTextMenuState(SelectionSnapshot selection)
        {
            bool chordsLive = _config.EnableHotkeys;
            SelectionStats.Count(selection.Text, out int lines, out int chars);
            var state = new TextContextMenuState
            {
                Selection = selection.State,
                // Parsed on the probe's worker, never here: the hooks share this thread (S0008 LS-1).
                Launch = selection.Launch,
                SelectionLines = lines,
                SelectionChars = chars,
                SelectionTruncated = selection.Truncated,
                ClipboardHasText = WindowInterop.IsClipboardFormatAvailable(WindowInterop.CF_UNICODETEXT),
                CaseShortcut = chordsLive && _config.EnableCaseHotkey ? _caseHotkey.Display : "",
                ShowLauncher = _config.EnableScenarioLauncher,
                ShowHistory = _config.EnableClipboardHistory,
                ShowQuickNotes = _config.EnableQuickNotes,
                ShowSymbols = _config.EnableSymbols,
            };

            foreach (LayoutConversionProfile profile in _config.LayoutConversionProfiles)
                if (profile.Enabled && profile.IsUsable)
                    state.Conversions.Add(new TextMenuRow(
                        WorldLayouts.CodeForKlid(profile.SourceKlid) + " ⇄ " + WorldLayouts.CodeForKlid(profile.TargetKlid),
                        chordsLive ? profile.Hotkey : "", profile.Id));

            if (_config.EnableTranslate)
                foreach (TranslationProfile profile in _config.TranslateProfiles)
                    if (profile.Enabled && profile.IsUsable)
                        state.Translations.Add(new TextMenuRow(
                            profile.DisplayLabel(_config.UiLanguage),
                            chordsLive ? profile.Hotkey : "", profile.Id, rawCaption: profile.IsPrompt));

            return state;
        }

        /// <summary>
        /// The launcher list inside the context menu - built by the same code as the tray's, but with
        /// its actions deferred for the same reason as the rest of this menu's (see above).
        /// </summary>
        private void FillLauncherSubmenu(ToolStripMenuItem parent)
            => LauncherTrayMenu.Rebuild(parent, _launcherStore.All,
                scenario => Defer(() => RunLauncherScenario(scenario)),
                () => Defer(ShowSettings),
                LauncherMigration.SourceExists() ? (Action)RequestOneClickRunnerImport : null, T);

        /// <summary>Run an action on the next turn of the UI thread's message loop.</summary>
        private void Defer(Action action) => _ui?.Post(_ => action(), null);

        /// <summary>
        /// Run a menu action <b>against the window the menu was opened over</b>, on the next turn of
        /// the message loop.
        ///
        /// Both halves are load-bearing. Deferring matters because inside the <c>Click</c> the
        /// drop-down is still tearing down and still holds the mouse capture. Restoring the
        /// foreground matters because everything this menu does is ultimately a synthesized
        /// keystroke, and a keystroke goes to <b>whatever window is in the foreground at that
        /// instant</b> - not to the window the user was pointing at. The menu is a no-activate
        /// drop-down precisely so the user's window keeps its selection, but "should not have taken
        /// the focus" is not the same as "did not", and when it did, the chord lands nowhere.
        /// </summary>
        private void DeferOnTarget(Action action) => _ui?.Post(_ =>
        {
            RestoreTargetForeground();
            action();
        }, null);

        private void RestoreTargetForeground()
        {
            IntPtr target = _textMenuTarget;
            IntPtr current = WindowInterop.GetForegroundWindow();
            if (target == IntPtr.Zero || !WindowInterop.IsWindow(target) || current == target)
            {
                TextMenuLog.Log("action: foreground already " + TextMenuLog.Describe(current)
                    + ", target " + TextMenuLog.Describe(target));
                return;
            }

            ForegroundActivator.Activate(target);
            TextMenuLog.Log("action: foreground was " + TextMenuLog.Describe(current)
                + ", restored to " + TextMenuLog.Describe(target)
                + " -> now " + TextMenuLog.Describe(WindowInterop.GetForegroundWindow()));
        }

        /// <summary>
        /// Cut / Copy / Paste - down the same guarded background path as every flip, so there is one
        /// clipboard pipeline in this app and not two. The history is <b>not</b> suppressed here:
        /// a copy the user asked for belongs in it, unlike the internal copy a flip makes.
        /// </summary>
        private void RunEditCommand(ClipboardHandler.EditCommand command)
        {
            TextMenuLog.Log(command + " -> " + TextMenuLog.Describe(WindowInterop.GetForegroundWindow()));
            RunClipboardOp(() => _clipboard.RunEdit(command),
                ClipboardHandler.FlipResult.Flipped, () => { }, suppressHistory: false);
        }

        /// <summary>
        /// Open what the user selected - a link, a file, a folder. The target came out of an
        /// untrusted window through <see cref="LaunchTargets"/>, which is why <b>anything that runs
        /// code is confirmed first</b>, naming the full path: the menu caption is elided, and a
        /// truncated path is exactly what a plausible-looking one relies on.
        ///
        /// It deliberately does not go through <see cref="RunClipboardOp"/>: nothing here touches the
        /// clipboard or the selection, and making it wait on the flip guard would only mean a link
        /// that refuses to open while a translation is running. Nor does it restore the foreground -
        /// the shell brings the browser or the app up by itself.
        /// </summary>
        private void LaunchSelection(LaunchTarget target)
        {
            if (target.Kind == LaunchKind.Program
                && ConfirmDialog.Show(_config.UiLanguage,
                    Localization.Format(T, "Run a program from the selected text?\n\n{0}\n\nCyrFlip does not check what this file is.",
                        target.Target),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, danger: true) != DialogResult.Yes)
            {
                TextMenuLog.Log("launch declined by the user");
                return;
            }

            // The confirmation above stays on this thread; the start does not (S0030 HT-5). A
            // confirmed \\host\share\tool.exe makes ShellExecute open an SMB session first, and for
            // as long as the host does not answer this thread - the hooks' thread - would not either.
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    // The Process object is dropped at once (S0066 L-7): the child keeps running,
                    // but its kernel object no longer waits for our finalizer.
                    Process.Start(new ProcessStartInfo(target.Target) { UseShellExecute = true })?.Dispose();
                    // The target itself is not logged: it is the user's own text, exactly like the
                    // yt-dlp link the launcher keeps out of its log.
                    TextMenuLog.Log("launched a " + target.Kind + " target");
                }
                catch (Exception ex)
                {
                    TextMenuLog.Log("launch failed: " + ex.Message);
                    _ui?.Post(_ => ShowWarningBalloon(3000,
                        Localization.Format(T, "Couldn't start \"{0}\": {1}", target.Display, FailureCause.Describe(ex, _config.UiLanguage))), null);
                }
            });
        }

        // ---- Screen region capture (ticket S0026) ----

        /// <summary>The chord has only its own switch - there is no module switch (owner, 2026-09-26).</summary>
        private bool ScreenshotChordLive => ChordBinding.ScreenshotLive(_config);

        /// <summary>The full capture's chord: its own switch only, no module switch (S0071).</summary>
        private bool ScreenshotFullChordLive => ChordBinding.ScreenshotFullLive(_config);

        /// <summary>
        /// Each annotate chord is bound only while the draw module is on and its own switch is
        /// (S0071 6.1) - the compound shape of the folder chord.
        /// </summary>
        private bool ScreenshotAnnotateAreaChordLive => ChordBinding.ScreenshotAnnotateAreaLive(_config);
        private bool ScreenshotFullAnnotateChordLive => ChordBinding.ScreenshotFullAnnotateLive(_config);

        /// <summary>
        /// The folder chord is bound only while saving is on and its own switch is (S0057 3.1):
        /// with saving off there is no folder worth opening and the keystroke belongs to whatever
        /// else wants it.
        /// </summary>
        private bool ScreenshotFolderChordLive => ChordBinding.ScreenshotFolderLive(_config);

        private Hotkey ParsedScreenshotHotkey()
            => Hotkey.TryParse(_config.ScreenshotHotkey, out Hotkey chord) ? chord : Hotkey.Parse(AppConfig.DefaultScreenshotHotkey);

        private Hotkey ParsedScreenshotFullHotkey()
            => Hotkey.TryParse(_config.ScreenshotFullHotkey, out Hotkey chord) ? chord : Hotkey.Parse(AppConfig.DefaultScreenshotFullHotkey);

        private Hotkey ParsedScreenshotAnnotateAreaHotkey()
            => Hotkey.TryParse(_config.ScreenshotAnnotateAreaHotkey, out Hotkey chord) ? chord : Hotkey.Parse(AppConfig.DefaultScreenshotAnnotateAreaHotkey);

        private Hotkey ParsedScreenshotFullAnnotateHotkey()
            => Hotkey.TryParse(_config.ScreenshotFullAnnotateHotkey, out Hotkey chord) ? chord : Hotkey.Parse(AppConfig.DefaultScreenshotFullAnnotateHotkey);

        private Hotkey ParsedScreenshotFolderHotkey()
            => Hotkey.TryParse(_config.ScreenshotFolderHotkey, out Hotkey chord) ? chord : Hotkey.Parse(AppConfig.DefaultScreenshotFolderHotkey);

        /// <summary>How long the image write may wait for another clipboard operation to finish.</summary>
        private const int ScreenshotClipboardWaitMs = 3000;

        /// <summary>
        /// A capture of any kind is ignored while an overlay or the editor is up (S0071 5): the
        /// re-entry guard. A full grab issued over a live overlay would put the overlay's own
        /// dimming into the picture, since <c>BitBlt</c> with <c>CAPTUREBLT</c> sees layered windows.
        /// </summary>
        private bool CaptureBusy => _regionOverlay != null || _annotationEditor != null;

        /// <summary>From the tray or the settings button: let the menu finish closing before the grab.</summary>
        private void StartRegionCaptureDeferred(bool annotate = false)
        {
            if (CaptureBusy) return;
            _screenshotDelayMode = annotate ? 2 : 0;
            _screenshotDelay.Stop();
            _screenshotDelay.Start();
        }

        /// <summary>The full capture's tray item (S0071): the same wait-out-the-menu trick.</summary>
        private void StartFullCaptureDeferred(bool annotate = false)
        {
            if (CaptureBusy) return;
            _screenshotDelayMode = annotate ? 3 : 1;
            _screenshotDelay.Stop();
            _screenshotDelay.Start();
        }

        /// <summary>
        /// Freeze every screen first, then show the selection over the frozen picture (S0026 4.1). The
        /// grab is one <c>BitBlt</c> on this thread; the encoding and the clipboard write run on a
        /// worker, so a large region never stalls the loop the keyboard hook shares (4.6). A second
        /// chord while a capture or the editor is up is ignored (S0071 5, the re-entry guard). With
        /// <paramref name="annotate"/> the finished selection opens the annotation editor instead of
        /// delivering (S0071 6.2) - the delivery happens only when the editor's OK is pressed.
        /// </summary>
        private void StartRegionCapture(bool annotate = false)
        {
            if (_disposed || CaptureBusy) return;
            // The annotate entry points refuse while the draw module is off; the plain chords and
            // the tray item never reach the editor.
            if (annotate && !_config.EnableScreenshotAnnotate) return;
            _captureAnnotate = annotate;

            CaptureStart start = BeginRegionCapture(FinishRegionCapture);
            if (start == CaptureStart.GrabFailed || start == CaptureStart.OverlayFailed)
                ShowWarningBalloon(3000, T("Could not capture the screen."));
        }

        /// <summary>
        /// What a finished selection hands to whoever started the capture: the chord's wrapper, the tray item and
        /// the settings buttons (<see cref="FinishRegionCapture"/>), or a screenshot command (ticket S0110).
        /// </summary>
        private sealed class RegionFinish
        {
            public RegionFinish(Bitmap frame, Rectangle screen, Rectangle? region, DateTime started, IntPtr returnTo,
                RegionSelectionOverlay overlay)
            {
                Frame = frame; Screen = screen; Region = region; Started = started; ReturnTo = returnTo; Overlay = overlay;
            }

            /// <summary>The frozen virtual screen; the receiver owns it and disposes it.</summary>
            public Bitmap Frame { get; }
            public Rectangle Screen { get; }
            /// <summary>The selection in virtual-screen pixels, or null for a cancel.</summary>
            public Rectangle? Region { get; }
            /// <summary>The freeze instant (CAPTURE-OUTPUT rule 3).</summary>
            public DateTime Started { get; }
            /// <summary>Where Ctrl+V goes next: the window the user came from, not the tray's taskbar.</summary>
            public IntPtr ReturnTo { get; }
            public RegionSelectionOverlay Overlay { get; }
        }

        /// <summary>
        /// The capture core of the region capture, shared by the chord and by <c>screenshot region</c>: the busy check,
        /// the freeze and the selection overlay are one turn of the UI thread, so a chord and a command never run
        /// together. <paramref name="finished"/> runs once, on the UI thread, when the selection ends - and owns the
        /// frame from then on.
        /// </summary>
        private CaptureStart BeginRegionCapture(Action<RegionFinish> finished)
        {
            if (_disposed || CaptureBusy) return CaptureStart.Busy;

            // Where Ctrl+V goes next: the window the user came from, not the tray's taskbar.
            IntPtr returnTo = _indicator.LastActiveWindow;
            // CAPTURE-OUTPUT rule 3: the name carries the moment the capture started - the freeze.
            DateTime started = DateTime.Now;
            Rectangle screen = ScreenCapture.VirtualScreen;
            Bitmap? frame = ScreenCapture.Grab(screen);
            if (frame == null) return CaptureStart.GrabFailed;

            RegionSelectionOverlay overlay;
            try { overlay = new RegionSelectionOverlay(frame, screen, ScreenCapture.MonitorBounds(), _config.UiLanguage); }
            catch
            {
                frame.Dispose();
                return CaptureStart.OverlayFailed;
            }
            _regionOverlay = overlay;
            overlay.Finished += region => finished(new RegionFinish(frame, screen, region, started, returnTo, overlay));
            try { overlay.Show(); }
            catch { overlay.Cancel(); }
            return CaptureStart.Started;
        }

        /// <summary>The chord's, the tray item's and the settings buttons' end of a region capture.</summary>
        private void FinishRegionCapture(RegionFinish done)
        {
            // The annotate hand-off (S0071 6.2): the editor takes ownership of the frame and of
            // the freeze instant - the minutes spent drawing never move the file name. A cancel
            // of the selection (no region) is a cancel of the whole capture, exactly as without
            // the editor.
            if (_captureAnnotate && done.Region.HasValue)
            {
                _regionOverlay = null;
                _ui?.Post(_ => done.Overlay.Dispose(), null);
                OpenAnnotationEditor(done.Frame, done.Screen, done.Region, done.Started, done.ReturnTo);
                return;
            }

            Bitmap? cropped = CropAndRelease(done);
            if (cropped != null) DeliverScreenshot(cropped, done.Started);
        }

        /// <summary>
        /// The end of a selection that is not handed to the editor: the crop (null for a cancel or a region outside
        /// the frame), the frame gone at once - it is the one large allocation (section 7) - the overlay released, and the
        /// window the person came from given the focus back.
        /// </summary>
        private Bitmap? CropAndRelease(RegionFinish done)
        {
            // The crop is a copy, so the frame goes at once.
            Bitmap? cropped = null;
            if (done.Region.HasValue)
            {
                try { cropped = ScreenCapture.Crop(done.Frame, done.Screen, done.Region.Value); }
                catch { /* a region outside the frame: treated as a cancel */ }
            }
            done.Frame.Dispose();
            _regionOverlay = null;
            // Not from inside the overlay's own event: its windows are still on the call stack.
            _ui?.Post(_ => done.Overlay.Dispose(), null);
            if (done.ReturnTo != IntPtr.Zero) ForegroundActivator.Activate(done.ReturnTo);
            return cropped;
        }

        /// <summary>
        /// The instant all-displays capture (S0071 5): one freeze of the virtual screen straight to
        /// <see cref="DeliverScreenshot"/> - no overlay, no selection, no flash of confirmation. With
        /// <paramref name="annotate"/> the whole frozen screen opens in the editor instead (6.2).
        /// Re-entry is guarded, not queued: <see cref="CaptureBusy"/>.
        /// </summary>
        private void StartFullCapture(bool annotate = false)
        {
            if (_disposed || CaptureBusy) return;
            if (annotate && !_config.EnableScreenshotAnnotate) return;
            _captureAnnotate = annotate;

            CaptureStart start = BeginFullCapture(out Bitmap? frame, out Rectangle screen, out DateTime started, out IntPtr returnTo);
            if (start != CaptureStart.Started)
            {
                if (start == CaptureStart.GrabFailed) ShowWarningBalloon(3000, T("Could not capture the screen."));
                return;
            }

            if (annotate)
            {
                OpenAnnotationEditor(frame!, screen, null, started, returnTo);
                return;
            }
            // DeliverScreenshot's worker disposes the bitmap (the finally after the encode), so
            // ownership passes unchanged.
            DeliverScreenshot(frame!, started);
        }

        /// <summary>
        /// The capture core of the full capture, shared by the chord and by <c>screenshot full</c>: the busy check and
        /// one freeze of the virtual screen, in one turn of the UI thread. On <see cref="CaptureStart.Started"/> the
        /// caller owns <paramref name="frame"/>.
        /// </summary>
        private CaptureStart BeginFullCapture(out Bitmap? frame, out Rectangle screen, out DateTime started, out IntPtr returnTo)
        {
            frame = null;
            screen = Rectangle.Empty;
            started = DateTime.Now;
            returnTo = IntPtr.Zero;
            if (_disposed || CaptureBusy) return CaptureStart.Busy;

            returnTo = _indicator.LastActiveWindow;
            // The same freeze instant discipline as the region capture: the name carries the freeze.
            started = DateTime.Now;
            screen = ScreenCapture.VirtualScreen;
            frame = ScreenCapture.Grab(screen);
            return frame == null ? CaptureStart.GrabFailed : CaptureStart.Started;
        }

        /// <summary>
        /// The draw-on-capture editor over the frozen frame (S0071 6): it takes ownership of the
        /// frame and of the freeze instant - <c>CAPTURE-OUTPUT</c> rule 3 keeps the file name at the
        /// freeze, the minutes spent drawing never move it. OK composes on the editor thread and the
        /// composed copy goes to <see cref="DeliverScreenshot"/>; Cancel delivers nothing. The
        /// <see cref="_annotationEditor"/> field is cleared on this thread before anything is posted -
        /// never from inside the editor's own event, whose windows are still on the call stack.
        /// </summary>
        private void OpenAnnotationEditor(Bitmap frame, Rectangle screen, Rectangle? region, DateTime started, IntPtr returnTo)
        {
            AnnotationEditor? created = NewAnnotationEditor(frame, screen, region, returnTo);
            if (created == null)
            {
                ShowWarningBalloon(3000, T("Could not capture the screen."));
                return;
            }
            AnnotationEditor editor = created;
            editor.Delivered += composed =>
            {
                _annotationEditor = null;
                // Not from inside the editor's own event: its windows are still on the call stack.
                _ui?.Post(_ => editor.Dispose(), null);
                if (returnTo != IntPtr.Zero) ForegroundActivator.Activate(returnTo);
                // The original freeze instant: the annotation minutes do not move the name.
                DeliverScreenshot(composed, started);
            };
            editor.Cancelled += () =>
            {
                _annotationEditor = null;
                _ui?.Post(_ => editor.Dispose(), null);
                if (returnTo != IntPtr.Zero) ForegroundActivator.Activate(returnTo);
            };
            ShowAnnotationEditor(editor);
        }

        /// <summary>
        /// The editor's creation, shared by the chord's delivery path and the <c>screenshot region --annotate</c>
        /// command (ticket S0130): the frame is disposed here on a creation fault and the caller learns it from the
        /// null, and the <see cref="_annotationEditor"/> field is taken on this thread - before anything is wired
        /// or posted - exactly as the chord's own path does.
        /// </summary>
        private AnnotationEditor? NewAnnotationEditor(Bitmap frame, Rectangle screen, Rectangle? region, IntPtr returnTo)
        {
            AnnotationEditor editor;
            try { editor = new AnnotationEditor(frame, screen, region, ScreenCapture.MonitorBounds(), returnTo, T); }
            catch
            {
                frame.Dispose();
                return null;
            }
            _annotationEditor = editor;
            return editor;
        }

        /// <summary>The editor on the screen - both callers wire their events first, so no event can fire unwired.</summary>
        private void ShowAnnotationEditor(AnnotationEditor editor)
        {
            try { editor.Show(); }
            catch { editor.Cancel(); }
        }

        /// <summary>
        /// PNG + DIB on the clipboard under the <see cref="_busy"/> guard (the write only, not the
        /// selection - S0026 5.1), then, when saving is on, the same PNG bytes into the folder outside
        /// the guard (5.4). Clipboard first: it is the result the user is waiting for.
        /// </summary>
        private void DeliverScreenshot(Bitmap cropped, DateTime started)
        {
            bool save = _config.ScreenshotSaveEnabled;
            string folder = _config.ScreenshotFolder;
            var worker = new Thread(() =>
            {
                try
                {
                    byte[] png, dib;
                    try
                    {
                        png = ClipboardImage.EncodePng(cropped);
                        dib = ClipboardImage.EncodeDib(cropped);
                    }
                    catch
                    {
                        _ui?.Post(_ => ShowWarningBalloon(3000, T("Could not capture the screen.")), null);
                        return;
                    }
                    finally { cropped.Dispose(); }

                    bool onClipboard = TryPutScreenshotOnClipboard(png, dib);
                    if (onClipboard)
                        _config.IncrementScreenshotCount();
                    else
                        _ui?.Post(_ => ShowWarningBalloon(3000,
                            T("Could not put the capture on the clipboard - another program holds it. Try again.")), null);

                    if (save)
                    {
                        ScreenshotSaver.Result result = new ScreenshotSaver().Save(png, started, folder);
                        // CAPTURE-OUTPUT rule 11: a fallback is told in the same moment, naming where it went.
                        if (result.Outcome == ScreenshotSaver.Outcome.SavedToFallback)
                        {
                            // Where the folder chord opens when the configured folder is gone (S0057 3.2, D4).
                            _lastScreenshotFolder = result.Folder;
                            _ui?.Post(_ => ShowInfoBalloon(5000,
                                Localization.Format(T, "The capture folder is unreachable - the capture was saved here instead: {0}", result.Folder)), null);
                        }
                        else if (result.Outcome == ScreenshotSaver.Outcome.Failed)
                        {
                            // The failure kinds outlive the balloon (ticket S0026); the reason names exception
                            // types and timeouts, never a path.
                            ScreenshotLog.Log("save failed: " + result.Reason);
                            _ui?.Post(_ => ShowWarningBalloon(5000,
                                T("The capture is on the clipboard, but the file could not be saved into any folder.")), null);
                        }
                    }
                }
                finally
                {
                    CompactAfterCapture();
                }
            })
            { IsBackground = true, Name = "CyrFlip screenshot" };
            try { worker.Start(); }
            catch
            {
                cropped.Dispose();
                ShowWarningBalloon(3000, T("Could not capture the screen."));
            }
        }

        /// <summary>
        /// PNG + DIB onto the clipboard under the <see cref="_busy"/> guard, waiting a little for a flip that is still
        /// running; false when another program holds the clipboard. The chord's delivery and <c>screenshot</c>'s
        /// <c>--clipboard</c> write it the same way.
        /// </summary>
        private bool TryPutScreenshotOnClipboard(byte[] png, byte[] dib)
        {
            if (!AcquireClipboardGuard(ScreenshotClipboardWaitMs)) return false;
            try { return Win32Clipboard.TrySetImage(png, dib); }
            catch { return false; /* never let a clipboard op take the app down */ }
            finally { Interlocked.Exchange(ref _busy, 0); }
        }

        /// <summary>
        /// The frame, the crop, the DIB and the PNG arrays of a multi-4K capture are
        /// large-object-heap garbage the moment a capture ends; left alone they sit
        /// in the LOH until some later gen-2 - minutes to hours in an idle tray app,
        /// against the 50 MB idle budget (LK-3b-08 / S0066 L-10). CompactOnce asks the
        /// next blocking collection to compact the LOH as well; the collection is
        /// induced here because a user-paced capture is exactly when one is affordable.
        /// </summary>
        private static void CompactAfterCapture()
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect();
        }

        /// <summary>
        /// Take <see cref="_busy"/> for the image write, waiting a little for a flip that is still
        /// running - unlike a chord, a finished selection must not simply be dropped on a busy guard.
        /// </summary>
        private bool AcquireClipboardGuard(int waitMs)
        {
            int waited = 0;
            while (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            {
                if (waited >= waitMs) return false;
                Thread.Sleep(20);
                waited += 20;
            }
            return true;
        }

        private void ShowInfoBalloon(int timeout, string text)
        {
            if (_disposed) return;
            try { ShowTrayBalloon(timeout, "CyrFlip", text, ToolTipIcon.Info); }
            catch { /* the tray icon is being torn down */ }
        }

        private bool _saveFailureTold;

        /// <summary>
        /// A save the registry refused, told once per run of failures (the settings window's own latch).
        /// Posted, so a save made while the tray is still being set up is told once the loop runs.
        /// </summary>
        private void OnSaveReported(bool saved)
        {
            if (!SettingsForm.SaveNotice.ShouldTell(saved, ref _saveFailureTold)) return;
            _ui?.Post(_ =>
            {
                if (_disposed) return;
                try { ShowTrayBalloon(8000, "CyrFlip", T("The setting could not be saved - it will work until CyrFlip is restarted."), ToolTipIcon.Warning); }
                catch { /* the tray icon is being torn down */ }
            }, null);
        }

        /// <summary>Anything on the Graphics tab changed: save and rebind the chord.</summary>
        private void OnGraphicsChanged()
        {
            // The chord going live is checked like assigning it (ticket S0004, KC-6).
            if (ScreenshotChordLive && !_screenshotChordWasLive
                && Hotkey.TryParse(_config.ScreenshotHotkey, out Hotkey chord)
                && !ChordIsFree(chord, ChordKind.Screenshot, askAboutWindows: false))
            {
                _config.EnableScreenshotHotkey = false;
                _ui?.Post(_ => RefreshSettingsState(), null);
            }
            _screenshotChordWasLive = ScreenshotChordLive;

            // The same check for each S0071 chord: with the settled chord map no clash exists by
            // default; this is for the user who re-binds by hand.
            if (ScreenshotFullChordLive && !_screenshotFullChordWasLive
                && Hotkey.TryParse(_config.ScreenshotFullHotkey, out Hotkey fullChord)
                && !ChordIsFree(fullChord, ChordKind.ScreenshotFull, askAboutWindows: false))
            {
                _config.EnableScreenshotFullHotkey = false;
                _ui?.Post(_ => RefreshSettingsState(), null);
            }
            _screenshotFullChordWasLive = ScreenshotFullChordLive;

            if (ScreenshotAnnotateAreaChordLive && !_screenshotAnnotateAreaChordWasLive
                && Hotkey.TryParse(_config.ScreenshotAnnotateAreaHotkey, out Hotkey annChord)
                && !ChordIsFree(annChord, ChordKind.ScreenshotAnnotateArea, askAboutWindows: false))
            {
                _config.EnableScreenshotAnnotateAreaHotkey = false;
                _ui?.Post(_ => RefreshSettingsState(), null);
            }
            _screenshotAnnotateAreaChordWasLive = ScreenshotAnnotateAreaChordLive;

            if (ScreenshotFullAnnotateChordLive && !_screenshotFullAnnotateChordWasLive
                && Hotkey.TryParse(_config.ScreenshotFullAnnotateHotkey, out Hotkey fullAnnChord)
                && !ChordIsFree(fullAnnChord, ChordKind.ScreenshotFullAnnotate, askAboutWindows: false))
            {
                _config.EnableScreenshotFullAnnotateHotkey = false;
                _ui?.Post(_ => RefreshSettingsState(), null);
            }
            _screenshotFullAnnotateChordWasLive = ScreenshotFullAnnotateChordLive;

            // The folder chord going live is checked the same way (S0057 3.1).
            if (ScreenshotFolderChordLive && !_screenshotFolderChordWasLive
                && Hotkey.TryParse(_config.ScreenshotFolderHotkey, out Hotkey folderChord)
                && !ChordIsFree(folderChord, ChordKind.ScreenshotFolder, askAboutWindows: false))
            {
                _config.EnableScreenshotFolderHotkey = false;
                _ui?.Post(_ => RefreshSettingsState(), null);
            }
            _screenshotFolderChordWasLive = ScreenshotFolderChordLive;

            _config.Save();
            _screenshotHotkey = ParsedScreenshotHotkey();
            _hook.UpdateScreenshotHotkey(_screenshotHotkey);
            _hook.UpdateScreenshotEnabled(ScreenshotChordLive);
            _screenshotFullHotkey = ParsedScreenshotFullHotkey();
            _hook.UpdateScreenshotFullHotkey(_screenshotFullHotkey);
            _hook.UpdateScreenshotFullEnabled(ScreenshotFullChordLive);
            _hook.UpdateScreenshotAnnotateAreaHotkey(ParsedScreenshotAnnotateAreaHotkey());
            _hook.UpdateScreenshotAnnotateAreaEnabled(ScreenshotAnnotateAreaChordLive);
            _hook.UpdateScreenshotFullAnnotateHotkey(ParsedScreenshotFullAnnotateHotkey());
            _hook.UpdateScreenshotFullAnnotateEnabled(ScreenshotFullAnnotateChordLive);
            _hook.UpdateScreenshotFolderHotkey(ParsedScreenshotFolderHotkey());
            _hook.UpdateScreenshotFolderEnabled(ScreenshotFolderChordLive);
            UpdateTrayTexts();
        }

        /// <summary>The text menu's keyboard chord is bound only while the menu and its own switch are on (S0045 K2).</summary>
        private bool TextMenuChordLive => ChordBinding.TextMenuLive(_config);

        private Hotkey ParsedTextMenuHotkey()
            => Hotkey.TryParse(_config.TextMenuHotkey, out Hotkey chord) ? chord : Hotkey.Parse(AppConfig.DefaultTextMenuHotkey);

        /// <summary>The text menu's keyboard chord, set from the settings tab and checked against every other owner.</summary>
        private void OnSetTextMenuHotkey(string? chord = null)
        {
            if (!TryResolveChord(chord, () => ParsedTextMenuHotkey().Display, T("Set the context-menu shortcut"), ChordKind.TextMenu, out Hotkey next)) return;

            _config.TextMenuHotkey = next.Display;
            _config.Save();
            _hook.UpdateTextMenuHotkey(next);
            RefreshSettingsState();
        }

        /// <summary>The capture chord, set from the settings tab and checked against every other owner.</summary>
        private void OnSetScreenshotHotkey(string? chord = null)
        {
            if (!TryResolveChord(chord, () => _screenshotHotkey.Display, T("Set the screen region capture shortcut"), ChordKind.Screenshot, out Hotkey next)) return;

            _screenshotHotkey = next;
            _config.ScreenshotHotkey = next.Display;
            _config.Save();
            _hook.UpdateScreenshotHotkey(next);
            UpdateTrayTexts();
            RefreshSettingsState();
        }

        /// <summary>The full-capture chord, set from the settings tab and checked against every other owner (S0071).</summary>
        private void OnSetScreenshotFullHotkey(string? chord = null)
        {
            if (!TryResolveChord(chord, () => ParsedScreenshotFullHotkey().Display, T("Set the full screen capture shortcut"), ChordKind.ScreenshotFull, out Hotkey next)) return;

            _screenshotFullHotkey = next;
            _config.ScreenshotFullHotkey = next.Display;
            _config.Save();
            _hook.UpdateScreenshotFullHotkey(next);
            UpdateTrayTexts();
            RefreshSettingsState();
        }

        /// <summary>The area-capture-with-drawing chord (S0071), same discipline.</summary>
        private void OnSetScreenshotAnnotateAreaHotkey(string? chord = null)
        {
            if (!TryResolveChord(chord, () => ParsedScreenshotAnnotateAreaHotkey().Display, T("Set the area capture with drawing shortcut"), ChordKind.ScreenshotAnnotateArea, out Hotkey next)) return;

            _screenshotAnnotateAreaHotkey = next;
            _config.ScreenshotAnnotateAreaHotkey = next.Display;
            _config.Save();
            _hook.UpdateScreenshotAnnotateAreaHotkey(next);
            RefreshSettingsState();
        }

        /// <summary>The full-capture-with-drawing chord (S0071), same discipline.</summary>
        private void OnSetScreenshotFullAnnotateHotkey(string? chord = null)
        {
            if (!TryResolveChord(chord, () => ParsedScreenshotFullAnnotateHotkey().Display, T("Set the full screen capture with drawing shortcut"), ChordKind.ScreenshotFullAnnotate, out Hotkey next)) return;

            _screenshotFullAnnotateHotkey = next;
            _config.ScreenshotFullAnnotateHotkey = next.Display;
            _config.Save();
            _hook.UpdateScreenshotFullAnnotateHotkey(next);
            RefreshSettingsState();
        }

        /// <summary>The folder-opening chord, set from the settings tab and checked against every other owner (S0057).</summary>
        private void OnSetScreenshotFolderHotkey(string? chord = null)
        {
            if (!TryResolveChord(chord, () => ParsedScreenshotFolderHotkey().Display, T("Set the screenshots folder shortcut"), ChordKind.ScreenshotFolder, out Hotkey next)) return;

            _screenshotFolderHotkey = next;
            _config.ScreenshotFolderHotkey = next.Display;
            _config.Save();
            _hook.UpdateScreenshotFolderHotkey(next);
            RefreshSettingsState();
        }

        /// <summary>
        /// The chord (S0057 3.1) and the settings button (section 5) both land here, so they can
        /// never disagree about the target. The probe and the open are the opener's.
        /// </summary>
        private void OpenScreenshotFolder()
        {
            // While a region capture or the annotation editor is in progress it owns the keyboard:
            // a folder window popping up over a frozen frame would be a surprise (S0026 3.6, S0071 6.6).
            if (_disposed || CaptureBusy) return;
            _screenshotFolderOpener?.Open();
        }

        // ---- Quick notes (spec: PLAN/QuickNotes_Spec_Idea_v0.1.md) ----

        /// <summary>The chord is bound only while the feature and its own switch are both on.</summary>
        private bool QuickNotesChordLive => ChordBinding.QuickNotesLive(_config);

        /// <summary>
        /// The service and its window are built on first use, not at startup: the store replays an
        /// encrypted journal and the window builds a control tree, and neither is anybody's business
        /// while the feature is off. Returns null when it is. The replay runs on the pool (ticket
        /// S0006, QN-2) - this is the thread the keyboard hook runs on - and the window opens at once
        /// in a "loading" state until the notes arrive.
        /// </summary>
        private QuickNotesWindow? EnsureQuickNotes()
        {
            if (EnsureQuickNotesService() == null) return null;
            if (_quickNotesWindow == null || _quickNotesWindow.IsDisposed)
                _quickNotesWindow = new QuickNotesWindow(_quickNotes!, _config, () => ShowSettings(SettingsPageKey.QuickNotes), exchange: RunExchange);
            return _quickNotesWindow;
        }

        /// <summary>The service alone, without its window: what the notes sync needs at start (ticket S0105).</summary>
        private QuickNotesService? EnsureQuickNotesService()
        {
            if (!_config.EnableQuickNotes) return null;
            if (_quickNotes == null)
            {
                QuickNotesService service = _quickNotes = new QuickNotesService();
                service.Created += (_, _) => _config.IncrementQuickNoteCount();
                service.Loaded += (_, _) =>
                {
                    var lines = new List<string>();
                    if (service.ReadFailure != null)
                        lines.Add(T("Could not read the quick notes journal. Saving is disabled until restart.")
                            + " " + FailureCause.Describe(service.ReadFailure, _config.UiLanguage));
                    if (service.RecoveredFromBackup)
                        lines.Add(T("The quick-notes journal was missing - the notes were restored from its backup."));
                    if (service.SkippedRecords > 0)
                        lines.Add(Localization.Format(T, "Unreadable quick-note records: {0}. Every other note is there.",
                            service.SkippedRecords));
                    if (lines.Count > 0 && ReferenceEquals(service, _quickNotes))
                        ShowTrayBalloon(4000, "CyrFlip", string.Join("\n", lines), ToolTipIcon.Warning);
                };
                AttachNotesSync(service);
                // After a previous service's background retirement, which may still be compacting
                // this very journal (S0030 HT-6).
                service.LoadAsync(_quickNotesRetired);
            }
            return _quickNotes;
        }

        private void ShowQuickNotes(bool startNew)
        {
            QuickNotesWindow? window = EnsureQuickNotes();
            window?.ShowNotes(startNew);
            if (window != null) StartNotesSync();
        }

        /// <summary>
        /// The context menu's "save the selection". Phase A of the translator's pipeline, for the
        /// same reason: the selection is taken with the same synthesized Ctrl+C every flip uses, the
        /// clipboard is handed straight back, and the history is suppressed for the duration - the
        /// copy is scaffolding for a note the user asked for, not a copy the user made (spec §8.9).
        /// </summary>
        private void CaptureSelectionIntoQuickNote()
        {
            if (!_config.EnableQuickNotes) return;
            if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            {
                ShowTrayBalloon(2000, "CyrFlip",
                    T("Another clipboard operation has not finished yet. Try again in a second."), ToolTipIcon.Info);
                return;
            }
            StartClipboardWorker(() =>
            {
                _clipboardHistory.SuppressBegin();
                ClipboardHandler.CaptureResult captured = ClipboardHandler.CaptureResult.NoSelection;
                string text = "";
                // The note's own cap, in characters: a UTF-8 byte per character at the least (S0032 FP2-5).
                try { captured = _clipboard.TakeSelection(out text, out _, QuickNote.MaxBytes); }
                catch { /* never let a clipboard op take the app down */ }
                finally
                {
                    _clipboardHistory.SuppressEnd();
                    Interlocked.Exchange(ref _busy, 0);
                }

                ClipboardHandler.CaptureResult result = captured;
                string selection = text;
                _ui?.Post(_ =>
                {
                    if (result != ClipboardHandler.CaptureResult.Captured || selection.Length == 0)
                    {
                        ShowCaptureResult(result);
                        return;
                    }
                    // Still only a draft: the user confirms it by closing the window or pressing
                    // Ctrl+S, which is also when the note gets its creation date (spec §3.1).
                    EnsureQuickNotes()?.ShowWithText(selection);
                }, null);
            });
        }

        /// <summary>
        /// Anything on the quick-notes tab changed. The first enable is where the feature explains
        /// itself (spec §5.3) - once, so a user who switches it off and on again is not lectured.
        /// </summary>
        private void OnQuickNotesChanged()
        {
            if (_config.EnableQuickNotes && !_config.QuickNotesNoticeShown)
            {
                _config.QuickNotesNoticeShown = true;
                ConfirmDialog.Show(DialogOwner(), _config.UiLanguage,
                    T("Windows encrypts notes on this computer for your account. CyrFlip sends them to your other devices only if you turn on sync. Windows Search does not index your notes.")
                    + "\n\n"
                    + T("This is not a secret store: do not keep passwords, production tokens or private keys here."),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }

            // The chord going live (the module or its own switch turned on) is checked like assigning
            // it, since a config written before the check may share it (ticket S0004, KC-6).
            if (QuickNotesChordLive && !_quickNotesChordWasLive
                && Hotkey.TryParse(_config.QuickNotesHotkey, out Hotkey notesChord)
                && !ChordIsFree(notesChord, ChordKind.QuickNotes, askAboutWindows: false))
            {
                _config.EnableQuickNotesHotkey = false;
                _ui?.Post(_ => RefreshSettingsState(), null);
            }
            _quickNotesChordWasLive = QuickNotesChordLive;

            _config.Save();
            _quickNotesHotkey = Hotkey.TryParse(_config.QuickNotesHotkey, out Hotkey parsedNotes) ? parsedNotes : Hotkey.Parse(AppConfig.DefaultQuickNotesHotkey);
            _hook.UpdateQuickNotesHotkey(_quickNotesHotkey);
            _hook.UpdateQuickNotesEnabled(QuickNotesChordLive);
            RefreshQuickNotesSettings();
        }

        private void RefreshQuickNotesSettings()
        {
            _quickNotesItem.Visible = _config.EnableQuickNotes;

            if (_quickNotesWindow != null && !_quickNotesWindow.IsDisposed)
            {
                _quickNotesWindow.ApplyWordWrap(_config.QuickNotesWordWrap);
                _quickNotesWindow.ApplyLineNumbers(_config.QuickNotesLineNumbers);
                // Switched off: the open note is written, then the window goes and with it the
                // decrypted notes it was showing.
                if (!_config.EnableQuickNotes)
                {
                    _quickNotesWindow.CommitCurrent();
                    _quickNotesWindow.Dispose();
                    _quickNotesWindow = null;
                }
            }
            if (!_config.EnableQuickNotes && _quickNotes != null)
            {
                // The last edit is written here; the wait for a running compaction and the final one
                // go to the pool (S0030 HT-6) - this is a settings click on the hooks' thread.
                DetachNotesSync();
                _quickNotesRetired = _quickNotes.RetireAsync();
                _quickNotes = null;
            }
            OnNotesSyncConditionsChanged();
            RefreshRemoteCommands();
            TryStartSamePcAutoJoinOnLaunch();
            UpdateTrayTooltip();
        }

        /// <summary>
        /// Wait for the notes replay with the message loop running, behind a small modal window -
        /// never <c>Task.Wait</c> on this thread, which the hooks share (S0030 HT-6).
        /// </summary>
        private void WaitForQuickNotesLoaded(QuickNotesService service)
        {
            if (service.IsLoaded) return;
            BusyDialog.Wait(DialogOwner(), _config.UiLanguage, service.LoadAsync());
        }

        /// <summary>Settings' "delete every quick note" - the service owns the files.</summary>
        private void ClearQuickNotes()
        {
            if (EnsureQuickNotes() == null || _quickNotes == null) return;
            // A set still loading would come back the moment it arrived, so the replay is finished
            // first. The service drops the open note through its Cleared event and the window
            // forgets the remembered one.
            QuickNotesService service = _quickNotes;
            WaitForQuickNotesLoaded(service);
            if (ReferenceEquals(service, _quickNotes)) service.DeleteAll();
        }

        /// <summary>
        /// Export or import the open exchange file (ticket S0023), owned by the window it was asked
        /// from. A failure is reported, never thrown into a click handler - the file is the user's
        /// and may be anything.
        /// </summary>
        private void RunExchange(IWin32Window? owner, bool import)
        {
            try { _exchange.Run(owner, import); }
            catch (Exception ex)
            {
                QuickNotesLog.Log("exchange " + (import ? "import" : "export") + " failed: " + ex.GetType().Name);
                ConfirmDialog.Show(owner, _config.UiLanguage, FailureCause.Describe(ex, _config.UiLanguage), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        /// <summary>Settings' "export everything as Markdown" - one file, in note order.</summary>
        private string ExportQuickNotes(string path, bool metadata)
        {
            QuickNotesService? service = _quickNotes;
            if (service == null && _config.EnableQuickNotes) { EnsureQuickNotes(); service = _quickNotes; }
            if (service == null) return "";
            WaitForQuickNotesLoaded(service);   // "everything" must not be whatever the replay has reached
            var notes = new List<QuickNote>(service.Notes);
            // Formatted and written on the pool, behind the same modal window (S0030 HT-6). The window
            // shows how far it is and can be cancelled (APP-BEHAVIOUR rule 3, S0060 P7-h): cancelling
            // is an outcome with its own word, nothing is written, and the file is only ever whole.
            IWin32Window? owner = DialogOwner();
            using var job = new BusyJob(cancellable: true);
            bool written = false;
            BusyDialog.Run(owner, _config.UiLanguage, () =>
            {
                var text = new StringBuilder();
                bool first = true;
                int done = 0;
                foreach (QuickNote note in notes)
                {
                    job.Token.ThrowIfCancellationRequested();
                    job.Report(done++, notes.Count);
                    if (!first) text.Append("\n\n---\n\n");
                    text.Append(note.ToMarkdown(metadata));
                    first = false;
                }
                // The last point of no return: the write below is short and is not interrupted.
                job.Token.ThrowIfCancellationRequested();
                System.IO.File.WriteAllText(path, text.ToString(), Encoding.UTF8);
                written = true;
            }, job);
            if (!written)
            {
                ShowInfoBalloon(4000, T("Export cancelled. No file was written."));
                return "";
            }
            return path;
        }

        // ---- Translator (local Ollama) ----

        /// <summary>
        /// A translation chord fired. Runs on the hook thread, so it only reads the row and hands the
        /// work on: phase A (the clipboard) goes to a background thread, phase B (the model) to the
        /// UI thread's async machinery.
        /// </summary>
        private void OnTranslateHotkeyPressed(string id)
        {
            if (!_config.EnableTranslate) { TranslateLog.Log("chord ignored: the translator is off"); return; }
            TranslationProfile? profile = _config.TranslateProfiles.Find(p => p.Id == id && p.Enabled);
            if (profile == null) { TranslateLog.Log("chord ignored: no enabled row with id " + id); return; }
            if (profile.IsPrompt)
            {
                string instruction = profile.EffectivePrompt;
                if (instruction.Length == 0) { TranslateLog.Log("chord ignored: prompt row has empty instruction"); return; }
                string presetKind = string.IsNullOrEmpty(profile.PresetKey) ? TranslationPromptPresets.CustomKey : profile.PresetKey;
                TranslateLog.Log("chord: prompt (" + presetKind + ")");
                CaptureSelectionForTranslation("", instruction, profile.DisplayLabel(_config.UiLanguage));
                return;
            }
            string code = TranslationLanguages.Resolve(profile.TargetLang, _config.UiLanguage, _currentLayout);
            TranslateLog.Log("chord: row " + profile.TargetLang + " -> into " + code + " (auto-detect source)");
            CaptureSelectionForTranslation(code);
        }

        /// <summary>
        /// Phase A: take the selection with the same synthesized Ctrl+C the flips use, hand the
        /// clipboard straight back, and release <see cref="_busy"/>. The model call must not hold the
        /// clipboard lock: a translation takes seconds, and a flip pressed meanwhile has to work.
        /// </summary>
        private void CaptureSelectionForTranslation(string code, string promptInstruction = "", string actionLabel = "")
        {
            if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            {
                // Used to return in silence, which from the outside is indistinguishable from a dead
                // hotkey - the single worst way for this feature to fail (spec §12.2).
                TranslateLog.Log("capture skipped: another clipboard operation is still running");
                ShowTrayBalloon(2000, "CyrFlip",
                    T("Another clipboard operation has not finished yet. Try again in a second."), ToolTipIcon.Info);
                return;
            }
            StartClipboardWorker(() =>
            {
                _clipboardHistory.SuppressBegin();
                ClipboardHandler.CaptureResult captured = ClipboardHandler.CaptureResult.NoSelection;
                string text = "";
                IntPtr target = IntPtr.Zero;
                try { captured = _clipboard.TakeSelection(out text, out target); }
                catch { /* never let a clipboard op take the app down */ }
                finally
                {
                    _clipboardHistory.SuppressEnd();
                    Interlocked.Exchange(ref _busy, 0);
                }

                ClipboardHandler.CaptureResult result = captured;
                string selection = text;
                IntPtr window = target;
                TranslateLog.Log("capture: " + result + ", " + selection.Length + " chars");
                _ui?.Post(_ =>
                {
                    if (result == ClipboardHandler.CaptureResult.Cancelled)
                    {
                        // Also used to be silent. The user pressed a chord; they are owed an answer
                        // even when the answer is "you switched windows while I was copying".
                        ShowTrayBalloon(2000, "CyrFlip",
                            T("The window changed while I was taking the selection. The translation was cancelled."), ToolTipIcon.Info);
                        return;
                    }
                    if (result != ClipboardHandler.CaptureResult.Captured || selection.Trim().Length == 0)
                    {
                        ShowCaptureResult(result);
                        return;
                    }
                    BeginTranslate(selection, window, code, promptInstruction, actionLabel);
                }, null);
            });
        }

        /// <summary>The tray entry: translate what is already on the clipboard, with no Ctrl+C at all.</summary>
        private void TranslateClipboard()
        {
            if (!_config.EnableTranslate) return;
            if (!Win32Clipboard.TryGetText(out string text) || text.Trim().Length == 0)
            {
                ShowTrayBalloon(1500, "CyrFlip", T("There is no text on the clipboard to translate."), ToolTipIcon.Info);
                return;
            }
            BeginTranslate(text, IntPtr.Zero, TranslationLanguages.Resolve(FirstTranslationTarget(), _config.UiLanguage, _currentLayout));
        }

        /// <summary>
        /// Phase B: show the popup and stream the model's answer into it. A second request supersedes
        /// the first (the user changed their mind about the fragment), which is what the token
        /// identity check at the end is for.
        /// </summary>
        private async void BeginTranslate(string text, IntPtr target, string code,
            string promptInstruction = "", string actionLabel = "")
        {
            _translateSource = text;
            _translateTarget = target;
            _translateCode = code;
            _translatePromptInstruction = promptInstruction;
            _translateActionLabel = actionLabel;
            bool isPrompt = promptInstruction.Length > 0;

            _translateCts?.Cancel();
            var cts = new CancellationTokenSource();
            _translateCts = cts;

            TranslationResultWindow window = EnsureTranslateWindow();
            window.ShowSourcePanel(_config.TranslateShowSource);
            window.ShowTranslating(code, text, isPrompt ? T("Working.. (Esc to cancel)") : T("Translating.. (Esc to cancel)"), target, promptMode: isPrompt);
            // The popup never takes focus, so its own Esc never fires; the hook watches for it while
            // the model is writing, and only then.
            _hook.UpdateCancelKeyWatch(true);
            _hook.UpdateFocusKeyWatch(false); // back on when the answer is in (AwaitingUser)

            // The sink marshals to the UI thread itself: chunks arrive on whatever thread finished
            // the HTTP read, and a stale request must not paint over a newer one.
            var sink = new TranslationSink(
                chunk => _ui?.Post(_ => { if (ReferenceEquals(_translateCts, cts)) window.AppendChunk(chunk); }, null),
                () => _ui?.Post(_ => { if (ReferenceEquals(_translateCts, cts)) window.ResetStream(); }, null));

            TranslateLog.Log((isPrompt ? "running prompt over " : "translating ") + text.Length + " chars"
                + (isPrompt ? "" : " into " + code)
                + " (mode " + TranslateServerModes.Normalize(_config.TranslateServerMode)
                + ", model '" + _config.TranslateModel + "', keep_alive "
                + (_config.TranslateKeepAliveMinutes < 0 ? "forever" : _config.TranslateKeepAliveMinutes + "m")
                + ", load budget " + Math.Max(5, _config.TranslateTimeoutSeconds) + "s, then "
                + TranslationService.IdleTimeoutMs / 1000 + "s of silence at most)");

            TranslationResult result;
            try
            {
                result = isPrompt
                    ? await _translation.RunPromptAsync(text, promptInstruction, sink, cts.Token)
                    : await _translation.TranslateAsync(text, code, sink, cts.Token);
            }
            catch (Exception ex)
            {
                TranslateLog.Log("translate threw: " + ex.GetType().Name + " " + ex.Message);
                result = new TranslationResult { Status = TranslationStatus.Failed };
            }

            TranslateLog.Log("result: " + result.Status
                + (result.Partial ? (result.ConnectionDropped ? " (partial - connection dropped)" : " (partial - the model stopped answering)") : "")
                + (result.Model.Length > 0 ? ", model " + result.Model : "")
                + (result.Error.Length > 0 ? ", error " + result.Error : "")
                + ", " + result.Text.Length + " chars back");

            if (!ReferenceEquals(_translateCts, cts))
            {
                // Superseded by a newer request (retry, another language, another selection). The newer
                // one owns _translateCts; this one still owns the source it created and must free it -
                // "cancelled" is not "disposed", and every supersede used to abandon one.
                cts.Dispose();
                return;
            }
            _translateCts = null;
            cts.Dispose();
            _hook.UpdateCancelKeyWatch(false);
            FinishTranslate(result, window);
        }

        /// <summary>
        /// Escape, seen by the hook because the popup deliberately has no focus of its own. Only acts
        /// while a translation is actually running, so Escape is an ordinary key the rest of the time.
        /// </summary>
        private void CancelTranslationFromEscape()
        {
            if (_translateWindow == null || _translateWindow.IsDisposed) return;
            if (!_translateWindow.Visible || !_translateWindow.IsTranslating) return;
            _translateWindow.Dismiss();
        }

        private void FinishTranslate(TranslationResult result, TranslationResultWindow window)
        {
            if (result.Status == TranslationStatus.Cancelled) return; // the window is already gone

            // The user dismissed the popup while the model was still writing. The request is cancelled
            // on that path, but an answer can still be in flight - and delivering it now would drop a
            // translation into whatever they moved on to, seconds after they said "never mind".
            if (!window.Visible) return;

            if (result.Status != TranslationStatus.Ok)
            {
                window.ShowMessage(TranslationMessage(result.Status,
                        result.Status == TranslationStatus.Unreachable ? result.Server : result.Error),
                    offerSettings: result.Status != TranslationStatus.Timeout,
                    offerRetry: result.Status == TranslationStatus.Timeout
                        || result.Status == TranslationStatus.Failed
                        || result.Status == TranslationStatus.ServerError
                        || result.Status == TranslationStatus.Unreachable,
                    offerStart: result.Status == TranslationStatus.NotRunning
                        || result.Status == TranslationStatus.StartFailed);
                return;
            }

            // Nothing to paste over when the text came from the clipboard rather than a selection.
            bool canPaste = _translateTarget != IntPtr.Zero;
            window.ShowResult(result.Text, TranslationNote(result), canPaste);
            _config.IncrementTranslateCount();
            // An incomplete translation is never pasted over the selection by itself (S0010 TD-2):
            // that would replace the whole text with part of its translation. The buttons still work.
            DeliverTranslation(result.Text, window,
                copy: _config.TranslateCopyResult,
                paste: _config.TranslatePasteResult && canPaste && !result.Partial, manual: false);
        }

        /// <summary>
        /// Phase C - everything that owns the clipboard, on one <see cref="_busy"/>-guarded worker so it
        /// can never interleave with a flip. Writing the clipboard from the UI thread instead would let
        /// a flip's copy poll pick the translation up as if it were the user's selection.
        ///
        /// The copy is deliberately <b>not</b> suppressed: the point of the option is that the result
        /// lands in the clipboard history like any other copy, so phase A's suppression is lifted first
        /// in case the model answered inside its two-second window.
        /// </summary>
        /// <param name="manual">
        /// True for the popup's own Paste button. By then the user has clicked the popup, so it - not
        /// their editor - is the foreground window, and <see cref="ClipboardHandler.ReplaceSelection"/>
        /// would refuse. Hand the focus back to the window the selection came from first.
        /// </param>
        private void DeliverTranslation(string text, TranslationResultWindow window, bool copy, bool paste, bool manual)
        {
            if (!copy && !paste) return;
            if (text.Length == 0) return;

            IntPtr target = paste ? _translateTarget : IntPtr.Zero;
            // The language the translation is written in, for an ANSI-only target (S0009 FP-8).
            uint locale = _translatePromptInstruction.Length > 0 ? 0u : TranslationLanguages.LocaleId(_translateCode);
            var thread = new Thread(() =>
            {
                // Wait briefly for a flip to finish rather than dropping the delivery: a flip owns the
                // clipboard for well under a second, and silently losing the user's translation - or
                // their "copy to clipboard" setting - would be the worse failure.
                bool owned = false;
                for (int i = 0; i < 20 && !owned; i++)
                {
                    owned = Interlocked.CompareExchange(ref _busy, 1, 0) == 0;
                    if (!owned) Thread.Sleep(50);
                }
                if (!owned)
                {
                    _ui?.Post(_ =>
                    {
                        if (window.IsDisposed || !window.Visible) return;
                        window.ShowResult(window.ResultText,
                            T("Couldn't read or replace the selection. The clipboard had other plans."));
                    }, null);
                    return;
                }

                ClipboardHandler.FlipResult pasted = ClipboardHandler.FlipResult.Flipped;
                // S0065 E-7: the copy's verdict - it used to be thrown away, and a clipboard held
                // by another program left the popup's "copy" silently undone.
                bool copied = true;
                // With "copy" on, the translation is a copy the user asked for and the history keeps
                // it; without, the paste's backup/restore is scaffolding.
                if (!copy) _clipboardHistory.SuppressBegin();
                try
                {
                    if (copy) copied = Win32Clipboard.TrySetText(text, locale, TransientMarks.None);

                    if (paste && target != IntPtr.Zero)
                    {
                        if (manual)
                        {
                            WindowInterop.SetForegroundWindow(target);
                            Thread.Sleep(80); // let the activation settle before the synthesized Ctrl+V
                        }
                        if (copy)
                        {
                            // The translation is meant to stay on the clipboard: nothing to restore, so
                            // nothing to race - a plain write and the ordinary settle time.
                            pasted = _clipboard.ReplaceSelection(text, target, out _, locale: locale, transient: false);
                        }
                        else
                        {
                            ClipboardHandler.ClipboardBackup backup = ClipboardHandler.BackupClipboard();
                            // A clipboard that could not be backed up is not overwritten (S0009 FP-5).
                            if (backup.Unreadable) pasted = ClipboardHandler.FlipResult.Failed;
                            else
                            {
                                ClipboardHandler.PasteReceipt receipt = default;
                                try { pasted = _clipboard.ReplaceSelection(text, target, out receipt, locale: locale); }
                                finally { ClipboardHandler.RestoreClipboard(backup, receipt); }
                            }
                        }
                    }
                }
                catch { /* never let a clipboard op take the app down */ }
                finally
                {
                    if (!copy) _clipboardHistory.SuppressEnd();
                    Interlocked.Exchange(ref _busy, 0);
                }

                // Only a real paste attempt can report a focus change; with no target there was none.
                // A copy that failed is said too (S0065 E-7): with copy-only there is no paste verdict
                // to lean on, and silence used to read as "copied".
                bool copyFailed = copy && !copied;
                if (!copyFailed && (!paste || target == IntPtr.Zero || pasted == ClipboardHandler.FlipResult.Flipped)) return;
                bool failed = pasted == ClipboardHandler.FlipResult.Failed;
                _ui?.Post(_ =>
                {
                    if (window.IsDisposed || !window.Visible) return;
                    window.ShowResult(window.ResultText, copyFailed
                        ? T("Could not copy the text to the clipboard. Try again.")
                        : failed
                            ? T("Couldn't read or replace the selection. The clipboard had other plans.")
                            : T("The focus has moved - paste the translation by hand."));
                }, null);
            })
            {
                IsBackground = true,
            };
            thread.Start();
        }

        private TranslationResultWindow EnsureTranslateWindow()
        {
            if (_translateWindow != null && !_translateWindow.IsDisposed) return _translateWindow;

            var window = new TranslationResultWindow(_config, _config.UiLanguage);
            window.CopyRequested += (_, _) => DeliverTranslation(window.ResultText, window, copy: true, paste: false, manual: true);
            window.PasteRequested += (_, _) => DeliverTranslation(window.ResultText, window, copy: false, paste: true, manual: true);
            window.RetryRequested += (_, _) => BeginTranslate(_translateSource, _translateTarget, _translateCode, _translatePromptInstruction, _translateActionLabel);
            window.SettingsRequested += (_, _) => ShowSettings(SettingsPageKey.Translate);
            window.StartServerRequested += (_, _) => StartOllamaAndRetry();
            window.CancelRequested += (_, _) => _translateCts?.Cancel();
            // F6 is watched only while the finished popup is up: a bare F6 is the user's everywhere else.
            window.AwaitingUser += (_, _) => _hook.UpdateFocusKeyWatch(true);
            window.VisibleChanged += (_, _) => { if (!window.Visible) _hook.UpdateFocusKeyWatch(false); };
            window.TargetLanguageChosen += code => BeginTranslate(_translateSource, _translateTarget,
                TranslationLanguages.Resolve(code, _config.UiLanguage, _currentLayout));
            _translateWindow = window;
            return window;
        }

        /// <summary>
        /// The popup's "start Ollama" button (spec §7): start the server, then translate the same text
        /// again - the auto-start path inside the service does the waiting.
        /// </summary>
        private void StartOllamaAndRetry()
        {
            OllamaManager.StartServer();
            if (_translateSource.Length > 0)
                BeginTranslate(_translateSource, _translateTarget, _translateCode);
        }

        /// <summary>The line above the translation: the language, and anything the user should know.</summary>
        private string TranslationNote(TranslationResult result)
        {
            string note = _translatePromptInstruction.Length > 0
                ? (_translateActionLabel.Length > 0 ? _translateActionLabel : T("Custom prompt"))
                : TranslationLanguages.Label(_translateCode, _config.UiLanguage);
            if (result.Partial)
                note += " - " + (result.ConnectionDropped
                    ? T("the connection to the translation server dropped - the translation may be incomplete")
                    : T("the model stopped answering - the translation may be incomplete"));
            if (result.Truncated)
                note += " - " + Localization.Format(T, "the first {0} of {1} characters were translated",
                    TranslationService.MaxChars, result.SourceLength);
            // Only worth saying when it isn't the model the settings promise.
            if (result.Model.Length > 0 && !TranslationService.ModelMatches(result.Model, (_config.TranslateModel ?? "").Trim()))
                note += " - " + result.Model;
            return note;
        }

        private string TranslationMessage(TranslationStatus status) => TranslationMessage(status, "");

        private string TranslationMessage(TranslationStatus status, string error)
        {
            bool openAi = TranslateServerModes.IsOpenAi(_config.TranslateServerMode);
            switch (status)
            {
                case TranslationStatus.NoText: return T("There is no text to translate.");
                case TranslationStatus.NotInstalled:
                    // The next step is named with the two captions the user will actually see.
                    return T("Ollama, the local translator, was not found. It has to be installed once.") + " "
                        + Localization.Format(T, "Press \"{0}\", then \"{1}\".", T("Settings"), T("Install Ollama"));
                case TranslationStatus.NotRunning: return T("Ollama is not running.");
                case TranslationStatus.StartFailed: return T("Could not start Ollama.");
                // A server on another machine: CyrFlip does not start it and says whose it is (S0010 TD-6).
                case TranslationStatus.Unreachable:
                    return Localization.Format(T, openAi
                        ? "The server {0} does not answer. Check the address and make sure the server is running."
                        : "The server {0} does not answer. Check the address in the settings and that Ollama is running there.", error);
                case TranslationStatus.NoModel:
                    return openAi
                        ? T("No model is loaded on the server. Load a model and try again.")
                        : T("No model is installed. We recommend aya-expanse:8b (~4.7 GB) - download it in the settings.");
                case TranslationStatus.Timeout: return T("The model did not answer in time. It may be too large for this computer.");
                // The server's own words, when it gave any: "model not found" is worth reading verbatim.
                case TranslationStatus.ServerError:
                    if (openAi)
                    {
                        return error.Length > 0
                            ? T("The server answered with an error:") + " " + error
                            : T("The server refused the request. Check the address, access key, and model in settings.");
                    }
                    return error.Length > 0
                        ? T("Ollama answered with an error:") + " " + error
                        : T("Ollama refused the request. Check the server address and the model in the settings.");
                default: return T("The model could not handle this text.");
            }
        }

        /// <summary>The target of the first usable row - what the tray entry translates into.</summary>
        private string FirstTranslationTarget()
        {
            foreach (TranslationProfile profile in _config.TranslateProfiles)
                if (profile.Enabled && !profile.IsPrompt) return profile.TargetLang;
            return TranslationLanguages.UiToken;
        }

        /// <summary>The hook gets an empty set while the translator is off, as the launcher does.</summary>
        private void BindTranslationHotkeys()
            => _hook.UpdateTranslationProfiles(_config.EnableTranslate
                ? (IEnumerable<TranslationProfile>)_config.TranslateProfiles
                : new TranslationProfile[0]);

        /// <summary>
        /// Anything on the translator tab changed. The first enable also owes the user a starter row
        /// (spec §3) - offered once, so an emptied table is never refilled behind their back.
        /// </summary>
        private void OnTranslationChanged()
        {
            // The starter row takes the default chord only when nobody - no CyrFlip action and no
            // Windows language hotkey - owns it; otherwise it is created without one.
            ChordRegistry? chords = null;
            AppConfig.SeedTranslateRow(_config, chord =>
            {
                chords ??= Chords();
                return chords.CyrFlipOwnerOf(chord, ChordKind.Translation) == null && chords.WindowsOwnerOf(chord) == null;
            });
            if (_config.EnableTranslate && !_translateWasOn) WarnDuplicateChords();
            _translateWasOn = _config.EnableTranslate;

            _config.Save();
            BindTranslationHotkeys();
            _translateClipboardItem.Visible = _config.EnableTranslate;
            if (_translateWindow != null && !_translateWindow.IsDisposed)
            {
                _translateWindow.ApplyOpacity();
                _translateWindow.ShowSourcePanel(_config.TranslateShowSource);
            }
            UpdateTrayTooltip();
        }

        /// <summary>
        /// Every chord and its owner, read fresh (ticket S0004, KC-6). The settings window asks the
        /// very same registry, so the tray's setters and the tables cannot disagree about who owns
        /// a chord - switched on or off, master switch on or off.
        /// </summary>
        private ChordRegistry Chords() => ChordRegistry.Build(_config, _launcherStore.All, LanguageHotkeys.ReadAll());

        /// <summary>
        /// The window that owns a dialog the context raises (APP-BEHAVIOUR rule 1, S0060 P7-b): the tour
        /// while it is on screen, else the settings window while it is open and not minimized, else
        /// nothing - the tray is then the only surface and the dialog takes its own taskbar button.
        /// A dialog raised from a settings handler, a tray item, a chord or the text menu all ask here, so
        /// none of them can open in the middle of the screen behind the window it was asked from.
        /// UI thread only, like every window.
        /// </summary>
        private IWin32Window? DialogOwner()
        {
#if NETFRAMEWORK
            WelcomeDialog? tour = _welcome;
            bool tourShown = tour != null && !tour.IsDisposed && tour.Visible;
            SettingsForm? settings = _settings;
            bool settingsShown = settings != null && !settings.IsDisposed && settings.Visible;
            bool minimized = settingsShown && settings!.WindowState == FormWindowState.Minimized;
            switch (DialogOwnerPolicy.Choose(tourShown, settingsShown, minimized))
            {
                case DialogOwnerKind.Welcome: return tour;
                case DialogOwnerKind.Settings: return settings;
                default: return null;
            }
#else
            return WpfDialogOwner();
#endif
        }

        /// <summary>Refuse a chord another CyrFlip action owns; ask about one Windows owns.</summary>
        private bool ChordIsFree(Hotkey chord, ChordKind kind, bool askAboutWindows = true)
            => ChordGuard.IsFree(DialogOwner(), Chords(), chord, kind, null, _config.UiLanguage, WorldLayouts.LabelForKlid, askAboutWindows);

        /// <summary>A module or the master switch went on: say so if an old config shares a chord.</summary>
        private void WarnDuplicateChords()
            => ChordGuard.WarnDuplicates(DialogOwner(), Chords(), _config.UiLanguage, WorldLayouts.LabelForKlid);

        // ---- Tray menu handlers ----

        // The three fixed chords. TryParse, never Parse: a captured name the parser did not know
        // used to come back as the Ctrl+Shift+F12 default and be bound as that (ticket S0004, KC-2).

        internal static bool TryApplyDirectChord(
            string chordText,
            Func<Hotkey, bool> chordIsFree,
            Action<Hotkey> apply,
            Action refresh)
        {
            if (string.IsNullOrWhiteSpace(chordText) || !Hotkey.TryParse(chordText, out Hotkey next) || !chordIsFree(next))
            {
                refresh();
                return false;
            }
            apply(next);
            return true;
        }

        private bool TryResolveChord(
            string? chord,
            Func<string> currentDisplay,
            string title,
            ChordKind kind,
            out Hotkey next)
        {
            if (chord != null)
            {
                Hotkey parsed = default;
                bool ok = TryApplyDirectChord(
                    chord,
                    candidate => ChordIsFree(candidate, kind),
                    candidate => parsed = candidate,
                    RefreshSettingsState);
                next = ok ? parsed : default;
                return ok;
            }

            using var dlg = new HotkeyDialog(currentDisplay(), title, _config.UiLanguage);
            if (dlg.ShowDialog(DialogOwner()) != DialogResult.OK || dlg.CapturedHotkey == null)
            {
                next = default;
                return false;
            }
            if (!Hotkey.TryParse(dlg.CapturedHotkey, out next) || !ChordIsFree(next, kind))
                return false;
            return true;
        }

        private void OnSetCaseHotkey(object? sender, EventArgs e) => OnSetCaseHotkey(null);

        private void OnSetCaseHotkey(string? chord)
        {
            if (!TryResolveChord(chord, () => _caseHotkey.Display, HotkeyTitle("case flip"), ChordKind.Case, out Hotkey next)) return;

            _caseHotkey = next;
            _config.CaseHotkey = next.Display;
            _config.Save();
            _hook.UpdateCaseHotkey(_caseHotkey);
            UpdateTrayTooltip();
            RefreshSettingsState();
        }

        private void OnSetHistoryHotkey(object? sender, EventArgs e) => OnSetHistoryHotkey(null);

        private void OnSetHistoryHotkey(string? chord)
        {
            if (!TryResolveChord(chord, () => _clipboardHistoryHotkey.Display, HotkeyTitle("history"), ChordKind.History, out Hotkey next)) return;

            _clipboardHistoryHotkey = next;
            _config.ClipboardHistoryHotkey = next.Display;
            _config.Save();
            _hook.UpdateClipboardHistoryHotkey(next);
            _clipboardHistoryWindow.RefreshHeader();
            UpdateTrayTooltip();
            RefreshSettingsState();
        }

        /// <summary>
        /// The quick-notes chord, set from the settings tab. Checked against every other chord the
        /// registry knows - one chord doing two things is not a compromise anybody wants, it is a
        /// hotkey that appears to be broken half the time.
        /// </summary>
        private void OnSetQuickNotesHotkey(string? chord = null)
        {
            if (!TryResolveChord(chord, () => _quickNotesHotkey.Display, T("Set the quick-notes shortcut"), ChordKind.QuickNotes, out Hotkey next)) return;

            _quickNotesHotkey = next;
            _config.QuickNotesHotkey = next.Display;
            _config.Save();
            _hook.UpdateQuickNotesHotkey(next);
            UpdateTrayTooltip();
            RefreshSettingsState();
        }

        private void OnSetSymbolsHotkey(string? chord = null)
        {
            if (!TryResolveChord(chord, () => _symbolsHotkey.Display, T("Set symbols window shortcut"), ChordKind.Symbols, out Hotkey next)) return;

            _symbolsHotkey = next;
            _config.SymbolsHotkey = next.Display;
            _config.Save();
            _hook.UpdateSymbolsHotkey(next);
            UpdateTrayTooltip();
            RefreshSettingsState();
        }

        private SymbolsWindow? EnsureSymbolsWindow()
        {
            if (!_config.EnableSymbols) return null;
            if (_symbolsWindow == null || _symbolsWindow.IsDisposed)
            {
                _symbolsWindow = new SymbolsWindow(_config, _config.UiLanguage, CopySymbolToClipboard, ReadClipboardForSymbols);
                _symbolsWindow.HideTypableChanged += (_, _) => RefreshSettingsState();
            }
            return _symbolsWindow;
        }

        private void ToggleSymbols()
        {
            if (!_config.EnableSymbols) return;
            SymbolsWindow? window = EnsureSymbolsWindow();
            if (window == null) return;
            window.Toggle(_indicator.LastActiveWindow);
        }

        private void OnSymbolsHotkeyPressed()
        {
            if (!SymbolsChordLive) return;
            ToggleSymbols();
        }

        private void CopySymbolToClipboard(string text, Action<bool, uint> onResult)
        {
            if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            {
                onResult(false, 0);
                return;
            }

            StartClipboardWorker(() =>
            {
                bool ok = false;
                uint sequence = 0;
                // Composing symbols updates the clipboard on every pick; those intermediate writes
                // must not fill history. End also suppresses notifications delivered after this worker.
                _clipboardHistory.SuppressBegin();
                try
                {
                    uint locale = string.IsNullOrEmpty(_currentKlid) ? 0u : (uint)InputLayouts.LangIdOf(_currentKlid);
                    ok = Win32Clipboard.TrySetText(text, locale, TransientMarks.None);
                    if (ok)
                    {
                        // The window mirrors this number: its own write is not read back as a foreign change
                        sequence = WindowInterop.GetClipboardSequenceNumber();
                        _config.IncrementSymbolsCount();
                    }
                }
                catch { /* never let a clipboard op take the app down */ }
                finally
                {
                    _clipboardHistory.SuppressEnd();
                    Interlocked.Exchange(ref _busy, 0);
                }

                _ui?.Post(_ => onResult(ok, sequence), null);
            });
        }

        /// <summary>
        /// The Symbols window's view of the clipboard, read on the clipboard worker under the same guard as a copy.
        /// A marked secret (a password manager's "do not record") comes back as an empty text, so the field stays empty.
        /// </summary>
        private void ReadClipboardForSymbols(Action<SymbolsClipboardSnapshot> onResult)
        {
            if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            {
                onResult(new SymbolsClipboardSnapshot(0, null, busy: true));
                return;
            }

            StartClipboardWorker(() =>
            {
                var snapshot = new SymbolsClipboardSnapshot(0, null, busy: false);
                try
                {
                    if (Win32Clipboard.TryReadForHistory(SymbolsWindow.MirrorMaxBytes, out string text, out _, out uint sequence, out bool tooLarge))
                    {
                        snapshot = new SymbolsClipboardSnapshot(sequence, tooLarge ? null : text, busy: false);
                    }
                }
                catch { /* never let a clipboard op take the app down */ }
                finally
                {
                    Interlocked.Exchange(ref _busy, 0);
                }

                _ui?.Post(_ => onResult(snapshot), null);
            });
        }

        private void OnSymbolsChanged()
        {
            if (SymbolsChordLive && !_symbolsChordWasLive
                && Hotkey.TryParse(_config.SymbolsHotkey, out Hotkey symChord)
                && !ChordIsFree(symChord, ChordKind.Symbols, askAboutWindows: false))
            {
                _config.EnableSymbolsHotkey = false;
                _ui?.Post(_ => RefreshSettingsState(), null);
            }
            _symbolsChordWasLive = SymbolsChordLive;

            _config.Save();
            _symbolsHotkey = Hotkey.TryParse(_config.SymbolsHotkey, out Hotkey parsedSym) ? parsedSym : Hotkey.Parse(AppConfig.DefaultSymbolsHotkey);
            _hook.UpdateSymbolsHotkey(_symbolsHotkey);
            _hook.UpdateSymbolsEnabled(_config.EnableHotkeys && SymbolsChordLive);

            _symbolsItem.Visible = _config.EnableSymbols;
            if (!_config.EnableSymbols && _symbolsWindow != null)
            {
                _symbolsWindow.Dispose();
                _symbolsWindow = null;
            }
            else if (_config.EnableSymbols && _symbolsWindow != null && !_symbolsWindow.IsDisposed)
            {
                _symbolsWindow.RefreshSymbols();
            }
            UpdateTrayTooltip();
        }

        private void OnHistoryEnabledToggle(object? sender, EventArgs e)
        {
            _config.EnableClipboardHistory = _historyEnabledItem.Checked;
            // S0067 CU-2-06: from here on every copy is recorded, so the first enable says so - once,
            // the way the quick notes' notice does (tray, settings and the tour all pass through here).
            if (_historyEnabledItem.Checked && !_config.ClipboardHistoryNoticeShown)
            {
                _config.ClipboardHistoryNoticeShown = true;
                ConfirmDialog.Show(DialogOwner(), _config.UiLanguage,
                    T("From now on CyrFlip records every text you copy into a local file on this computer. Nothing is sent anywhere.")
                    + "\n\n"
                    + T("Nothing is ever trimmed: a copied password stays until you delete its entry or clear the history."),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            if (HistoryChordLive && !_historyChordWasLive
                && Hotkey.TryParse(_config.ClipboardHistoryHotkey, out Hotkey historyChord)
                && !ChordIsFree(historyChord, ChordKind.History, askAboutWindows: false))
            {
                _config.EnableHistoryHotkey = false;
                _ui?.Post(_ => RefreshSettingsState(), null);
            }
            _historyChordWasLive = HistoryChordLive;
            _hook.UpdateHistoryEnabled(HistoryChordLive);
            _showHistoryItem.Visible = _historyEnabledItem.Checked;
            _historyPauseItem.Enabled = _historyEnabledItem.Checked;
            _clipboardHistory.SetEnabled(_historyEnabledItem.Checked);
            if (_historyEnabledItem.Checked && !_clipboardHistoryWindow.Visible)
                _clipboardHistoryWindow.ToggleVisible();
            else if (!_historyEnabledItem.Checked)
                _clipboardHistoryWindow.Hide();
            _config.Save();
            UpdateTrayTexts();
            RefreshSettingsState();
        }

        private void OnHistoryPauseToggle(object? sender, EventArgs e)
        {
            _config.PauseClipboardHistory = _historyPauseItem.Checked;
            _clipboardHistory.SetPaused(_historyPauseItem.Checked);
            _config.Save();
        }

        private void SetHistoryOpacity(int opacity)
        {
            _config.ClipboardHistoryOpacity = opacity;
            _clipboardHistoryWindow.ApplyOpacity();
            _config.Save();
        }

        private void SetHistoryStartup(bool value)
        {
            // The checkbox reflects and drives the live window state, which is remembered across
            // restarts via VisibleChanged. Toggling it shows/hides the window immediately; the
            // VisibleChanged handler persists ShowClipboardHistoryOnStartup and saves.
            if (value && !_clipboardHistoryWindow.Visible)
                _clipboardHistoryWindow.ToggleVisible();
            else if (!value && _clipboardHistoryWindow.Visible)
                _clipboardHistoryWindow.Hide();
        }

        private void SetUiLanguage(string language)
        {
            _config.UiLanguage = language;
            _config.Save();
#if !NETFRAMEWORK
            Modern.Host.KitBootstrap.NotifyLanguageChanged(_config.UiLanguage);
#endif
            UpdateTrayTexts();
            FollowUiLanguageInWindows();
            // The launcher submenu title and the Jump List's Manage/Exit tasks carry localized text.
            RefreshLauncherSurfaces();
        }

        /// <summary>
        /// Every long-lived window the context keeps re-reads the UI language - captions, direction and
        /// script font - with no restart (APP-BEHAVIOUR rule 8, S0060 P7-a). Three paths change the
        /// language - the settings drop-down, the tour and a settings import - and they all end here,
        /// plus <see cref="UpdateTrayTexts"/> (the tray menu and tooltip, the quick notes, the symbols
        /// palette, the traffic light board and the hover popup) and <see cref="RefreshLauncherSurfaces"/>
        /// (the submenu, the taskbar button, the Jump List). The history search window used to be missed
        /// by the first two: it stayed in the language it was opened in, left-to-right or not.
        /// <c>LiveWindowsFollowLanguageGateTests</c> fails when a window the context holds is in none of the three.
        /// </summary>
        private void FollowUiLanguageInWindows()
        {
            string language = _config.UiLanguage;
            _clipboardHistoryWindow.ApplyLanguage();
            ClipboardHistorySearchWindow? search = _clipboardHistorySearchWindow;
            if (search != null && !search.IsDisposed) search.ApplyLanguage(language);
            TranslationResultWindow? popup = _translateWindow;
            if (popup != null && !popup.IsDisposed) popup.ApplyLanguage(language);
#if !NETFRAMEWORK
            ExternalControlWindow? externalControl = _externalControl;
            if (externalControl != null && !externalControl.IsDisposed) externalControl.ApplyLanguage(language);
#endif
        }

        /// <summary>Localized text for an English source string - see <see cref="Localization"/>.</summary>
        private string T(string en) => Localization.Translate(_config.UiLanguage, en);

        private void UpdateTrayTexts()
        {
            _showHistoryItem.Visible = _config.EnableClipboardHistory;
            _showHistoryItem.Text = T(_clipboardHistoryWindow.Visible ? "Hide history" : "Show history");
            _showHistoryItem.ShortcutKeyDisplayString = _config.EnableHotkeys && HistoryChordLive ? _clipboardHistoryHotkey.Display : null;
            _historyEnabledItem.Text = T("Clipboard history");
            _historyPauseItem.Text = T("Pause history capture");
            _cursorItem.Text = T("Cursor: layout indicator");
            _caretItem.Text = T("Caret: overlay label");
            _dotModeItem.Text = T("Caret: dot style");
            _keepAwakeItem.Text = T("Keep the computer awake");
            _keepScreenItem.Text = T("Keep the screen on (like video)");
            _translateClipboardItem.Text = T("Translate the clipboard");
            _quickNotesItem.Text = T("Quick notes");
            _symbolsItem.Text = T("Symbols");
            _symbolsItem.Visible = _config.EnableSymbols;
            _symbolsItem.ShortcutKeyDisplayString = _config.EnableHotkeys && SymbolsChordLive ? _symbolsHotkey.Display : null;
            _screenshotItem.Text = T("Screen region capture");
            _screenshotItem.ShortcutKeyDisplayString = _config.EnableHotkeys && ScreenshotChordLive ? _screenshotHotkey.Display : null;
            _screenshotFullItem.Text = T("Full screen capture");
            _screenshotFullItem.ShortcutKeyDisplayString = _config.EnableHotkeys && ScreenshotFullChordLive ? _screenshotFullHotkey.Display : null;
            _exchangeSendItem.Text = T("Send clipboard to server");
            _exchangeGetItem.Text = T("Get clipboard from server");
            _exchangeCancelItem.Text = T("Cancel the clipboard transfer");
            bool exchangeLive = _config.EnableExchangeClipboard && _config.ExchangeClipboardAccounts.Count > 0;
            _exchangeSendItem.Visible = exchangeLive;
            _exchangeGetItem.Visible = exchangeLive;
            _exchangeSendItem.ShortcutKeyDisplayString = _config.EnableHotkeys && ExchangeSendChordLive ? _exchangeSendHotkey.Display : null;
            _exchangeGetItem.ShortcutKeyDisplayString = _config.EnableHotkeys && ExchangeGetChordLive ? _exchangeGetHotkey.Display : null;
            if (_quickNotesWindow != null && !_quickNotesWindow.IsDisposed)
                _quickNotesWindow.ApplyLanguage(_config.UiLanguage);
            if (_symbolsWindow != null && !_symbolsWindow.IsDisposed)
                _symbolsWindow.ApplyLanguage(_config.UiLanguage);
            if (_trafficWindow != null && !_trafficWindow.IsDisposed)
                _trafficWindow.ApplyLanguage(_config.UiLanguage);
            _trafficTrayText = "";
            UpdateTrafficLightTray();
            _hotkeysEnabledItem.Text = T("Hotkeys enabled");
            _hotkeysOverviewItem.Text = T("Hotkeys (tray menu)");
            _helpItem.Text = T("Help");
            _settingsItem.Text = T("Settings...");
            _exitItem.Text = T("Exit");
#if NETFRAMEWORK
            if (_tray.ContextMenuStrip != null)
                _tray.ContextMenuStrip.RightToLeft = Localization.IsRightToLeft(_config.UiLanguage) ? RightToLeft.Yes : RightToLeft.No;
#endif
            _textMenu.RightToLeft = Localization.IsRightToLeft(_config.UiLanguage) ? RightToLeft.Yes : RightToLeft.No;
            if (_trayPopup != null && !_trayPopup.IsDisposed)
                _trayPopup.ApplyLanguage(_config.UiLanguage);
            // Note: _autostartItem / _langSwitchItem / _capsAfterItem are state-holder items synced with
            // the settings checkboxes; they are not added to the tray menu, so their Text is never shown.
            UpdateTrayTooltip();
        }

        /// <summary>
        /// Tray tooltip: the layout/CapsLock state, then every currently active hotkey on its own
        /// line - including each layout-conversion profile, since the table of pairs is open-ended
        /// and the tooltip is the only place the whole set is visible at a glance. Chords that are
        /// switched off are left out, so the tooltip only ever promises what actually works now.
        /// </summary>
        private void UpdateTrayTooltip()
        {
            var head = new StringBuilder("CyrFlip");
            if (_currentLayout.Length > 0) head.Append(" - ").Append(_currentLayout);
            if (_capsOn) head.Append(" (CAPS)");

            var lines = TrayChordList.BuildTooltipLines(_config, _launcherStore?.All, _config.UiLanguage, WorldLayouts.CodeForKlid, T);

            // Keep-awake has no chord, so the tooltip is its only ambient
            // sign it's on. A running session timer shows its live countdown; otherwise "Screen stays on"
            // implies the system is awake too, so it wins when both.
            if (KeepAwake.IsSessionActive())
                lines.Add(Localization.Format(T, "Awake for {0} min left", KeepAwake.RemainingMinutes()));
            else if (KeepAwake.KeepScreenOn)
                lines.Add(T("screen stays on"));
            else if (KeepAwake.KeepSystemAwake)
                lines.Add(T("keeping awake"));

            SetTrayText(head.ToString(), lines);
            if (_trayPopup != null && _trayPopup.Visible)
                RenderTrayPopup();
        }

        private void ShowTrayHotkeysFromKeyboard()
        {
            Point anchor = Cursor.Position;
            _trayHover.TriggerFromKeyboard(anchor, Environment.TickCount);
            // The 10 s auto-dismiss deadline the state machine just set is only ever *checked* by
            // the dwell timer, and nothing else starts it: the pointer is over the menu, not the
            // icon, so no MouseMove will (LK-3a-01 / S0066 L-3). The tick stops itself on Idle.
            _trayHoverTimer.Start();
        }

        private void RenderTrayPopup(Point? anchor = null)
        {
#if CYRFLIP_DEBUG_TRACE
            long debugScope = DebugTrace.EnterUiScope("RenderTrayPopup");
#endif
            try
            {
                // This runs on the thread both low-level hooks share: one render over the hook-safety
                // line is a silent feature loss (S0061 B-1), so only an over-budget one is recorded -
                // and through the queued TrayLog, never a synchronous write here.
                var sw = System.Diagnostics.Stopwatch.StartNew();
                if (_trayPopup == null || _trayPopup.IsDisposed)
                    _trayPopup = new TrayHotkeysPopup(_config.UiLanguage);

                var windowsHotkeys = LanguageHotkeys.ReadAll();
                TrayChordList model = TrayChordList.Build(
                    _config,
                    _launcherStore?.All,
                    windowsHotkeys,
                    LanguageHotkeys.ToggleCode(),
                    _config.UiLanguage,
                    WorldLayouts.CodeForKlid,
                    T);

                _trayPopup.ApplyLanguage(_config.UiLanguage);
                _trayPopup.SetModel(model, anchor);
                if (!_trayPopup.Visible)
                    _trayPopup.Show();
                if (sw.ElapsedMilliseconds > 100)
                    TrayLog.Log("hover popup render took " + sw.ElapsedMilliseconds + " ms on the UI thread");
#if CYRFLIP_DEBUG_TRACE
                int rowCount = 0;
                foreach (TrayChordGroup group in model.Groups) rowCount += group.Rows.Count;
                DebugTrace.RecordTrayPopup(sw.ElapsedTicks, model.Groups.Count, rowCount);
#endif
            }
            catch (Exception ex)
            {
                TrayLog.Log("failed to show: " + ex.GetType().Name);
                UpdateTrayTooltip();
            }
#if CYRFLIP_DEBUG_TRACE
            finally { DebugTrace.ExitUiScope("RenderTrayPopup", debugScope); }
#endif
        }

        private void HideTrayPopup()
        {
            try
            {
                if (_trayPopup != null && _trayPopup.Visible)
                    _trayPopup.Visible = false;
            }
            catch { }
        }

#if NETFRAMEWORK
        private static readonly FieldInfo? TrayTextField =
            typeof(NotifyIcon).GetField("text", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo? TrayAddedField =
            typeof(NotifyIcon).GetField("added", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly MethodInfo? TrayUpdateIcon =
            typeof(NotifyIcon).GetMethod("UpdateIcon", BindingFlags.NonPublic | BindingFlags.Instance);
#endif

        /// <summary>
        /// <see cref="NotifyIcon.Text"/> throws above 63 characters, but the shell's
        /// NOTIFYICONDATA.szTip holds 127 - which is what a multi-line hotkey list needs. Write the
        /// private field and ask WinForms to re-send the icon data. If that private shape ever
        /// changes, fall back to the public setter with the first line only.
        ///
        /// The conversion table has no fixed size, so lines are added only while they still fit:
        /// dropping a whole line beats cutting one mid-chord, and a "+N" tail says how many are hidden.
        /// </summary>
        private void SetTrayText(string head, List<string> lines)
        {
            var text = new StringBuilder(head);
            int shown = 0;
            foreach (string line in lines)
            {
                // Keep room for a "+N…" tail if this isn't the last line that fits.
                int remaining = lines.Count - shown - 1;
                string tail = remaining > 0 ? "\r\n+" + remaining : "";
                if (text.Length + 2 + line.Length + tail.Length > 127) break;
                text.Append("\r\n").Append(line);
                shown++;
            }
            if (shown < lines.Count) text.Append("\r\n+").Append(lines.Count - shown);
            SetTrayText(text.ToString());
        }

        private void SetTrayText(string text)
        {
            // Every writer goes through here: a layout change or a keep-awake tick must not bring the
            // shell tooltip back over the open menu or the hover popup (CYRFLP-0308).
            if (_trayHover.NativeTipSuppressed) text = "";
            if (text.Length > 127) text = text.Substring(0, 127);
#if NETFRAMEWORK
            if (text.Length <= 63) { _tray.Text = text; return; }

            try
            {
                if (TrayTextField != null && TrayAddedField != null && TrayUpdateIcon != null)
                {
                    TrayTextField.SetValue(_tray, text);
                    if (TrayAddedField.GetValue(_tray) is bool added && added)
                        TrayUpdateIcon.Invoke(_tray, new object[] { _tray.Visible });
                    return;
                }
            }
            catch { /* fall through to the short form below */ }

            string first = text.Split('\n')[0].TrimEnd('\r');
            _tray.Text = first.Length > 63 ? first.Substring(0, 63) : first;
#else
            _tray.ToolTip = text;
#endif
        }

        private void SetTrayIcon(Icon icon)
        {
#if NETFRAMEWORK
            _tray.Icon = icon;
#else
            using System.IO.Stream ico = Modern.Host.KitBootstrap.IconToStream(icon);
            _tray.SetIcon(ico);
#endif
        }

        private void ShowTrayBalloon(int timeoutMs, string title, string text, ToolTipIcon icon)
        {
#if NETFRAMEWORK
            _tray.ShowBalloonTip(timeoutMs, title, text, icon);
#else
            _ = timeoutMs;
            _tray.ShowBalloon(title, text, Modern.Host.KitBootstrap.MapBalloonTone(icon));
#endif
        }

#if !NETFRAMEWORK
        private IReadOnlyList<Sza.UiKit.Model.KitCommand> BuildModernTrayCommands()
        {
            // The kit asks for the commands as it opens the menu: the pointer is still over the icon, so the hover is
            // held until TrayIconPointer reports the menu closed (S0059 section 3.2).
            _trayHover.OnMenuOpened();
            UpdateTrafficLightTray();
            bool exchangeLive = _config.EnableExchangeClipboard && _config.ExchangeClipboardAccounts.Count > 0;
            bool launcherOn = _config.EnableScenarioLauncher;
            var scenarios = new List<Modern.Ui.TrayMenuScenarioSnapshot>();
            if (launcherOn)
            {
                foreach (LauncherScenario scenario in _launcherStore.All)
                {
                    scenarios.Add(new Modern.Ui.TrayMenuScenarioSnapshot
                    {
                        Name = scenario.Name,
                        Shortcut = Hotkey.TryParse(scenario.Hotkey, out Hotkey chord) ? chord.Display : null,
                        Scenario = scenario,
                    });
                }
            }

            var snap = new Modern.Ui.TrayMenuSnapshot
            {
                ShowHistoryText = T(_clipboardHistoryWindow.Visible ? "Hide history" : "Show history"),
                HistoryShortcut = _config.EnableHotkeys && HistoryChordLive ? _clipboardHistoryHotkey.Display : null,
                HistoryEnabledText = T("Clipboard history"),
                HistoryEnabled = _historyEnabledItem.Checked,
                HistoryPauseText = T("Pause history capture"),
                HistoryPaused = _historyPauseItem.Checked,

                CursorText = T("Cursor: layout indicator"),
                CursorEnabled = _cursorItem.Checked,
                CaretText = T("Caret: overlay label"),
                CaretEnabled = _caretItem.Checked,
                DotModeText = T("Caret: dot style"),
                DotModeEnabled = _dotModeItem.Checked,

                KeepAwakeText = T("Keep the computer awake"),
                KeepSystemAwake = _keepAwakeItem.Checked,
                KeepScreenText = T("Keep the screen on (like video)"),
                KeepScreenOn = _keepScreenItem.Checked,
                KeepAwakeTimedTitle = T("Keep awake for..."),
                KeepAwake30MinText = T("30 minutes"),
                KeepAwake1HourText = T("1 hour"),
                KeepAwake2HoursText = T("2 hours"),
                KeepAwakeCustomText = T("Custom..."),
                KeepAwakeTimerActive = KeepAwake.IsSessionActive(),
                KeepAwakeTimerStatusText = KeepAwake.IsSessionActive()
                    ? Localization.Format(T, "Awake for {0} min left", KeepAwake.RemainingMinutes())
                    : "",
                KeepAwakeStopTimerText = T("Stop timer"),

                LauncherVisible = launcherOn,
                LauncherTitle = T("Quick launch"),
                LauncherScenarios = scenarios,
                ManageScenariosText = T("Manage scenarios..."),
                ImportOneClickText = LauncherMigration.SourceExists() ? T("Import from OneClickRunner...") : null,

                TranslateVisible = _config.EnableTranslate,
                TranslateText = T("Translate the clipboard"),

                QuickNotesVisible = _config.EnableQuickNotes,
                QuickNotesText = T("Quick notes"),
                QuickNotesShortcut = _config.EnableHotkeys && QuickNotesChordLive ? _quickNotesHotkey.Display : null,

                SymbolsVisible = _config.EnableSymbols,
                SymbolsText = T("Symbols"),
                SymbolsShortcut = _config.EnableHotkeys && SymbolsChordLive ? _symbolsHotkey.Display : null,

                TrafficLightVisible = _config.EnableTrafficLight,
                TrafficLightText = string.IsNullOrEmpty(_trafficTrayText) ? T("Availability traffic light") : _trafficTrayText,
                TrafficLightShortcut = _config.EnableHotkeys && TrafficLightChordLive ? _trafficLightHotkey.Display : null,

                ExchangeVisible = exchangeLive,
                ExchangeSendText = T("Send clipboard to server"),
                ExchangeSendShortcut = _config.EnableHotkeys && ExchangeSendChordLive ? _exchangeSendHotkey.Display : null,
                ExchangeGetText = T("Get clipboard from server"),
                ExchangeGetShortcut = _config.EnableHotkeys && ExchangeGetChordLive ? _exchangeGetHotkey.Display : null,
                ExchangeCancelVisible = _exchangeCancelItem.Visible,
                ExchangeCancelText = T("Cancel the clipboard transfer"),

                ScheduledVisible = ScheduledWindowsOffered,
                ScheduledManagerText = T("Scheduled operations"),
                ScheduledManagerShortcut = _config.EnableHotkeys && ScheduledChordLive ? _scheduledHotkey.Display : null,
                ScheduledJournalText = T("Scheduled operations history"),

                ScreenshotRegionText = T("Screen region capture"),
                ScreenshotRegionShortcut = _config.EnableHotkeys && ScreenshotChordLive ? _screenshotHotkey.Display : null,
                ScreenshotFullText = T("Full screen capture"),
                ScreenshotFullShortcut = _config.EnableHotkeys && ScreenshotFullChordLive ? _screenshotFullHotkey.Display : null,

                HotkeysEnabledText = T("Hotkeys enabled"),
                HotkeysEnabled = _config.EnableHotkeys,
                HotkeysOverviewText = T("Hotkeys (tray menu)"),
                HelpText = T("Help"),
                SettingsText = T("Settings..."),
                ExitText = T("Exit"),

                MaxMenuHeight = TrayMenuMaxHeight(),
                IndicatorsGroupText = T("Indicators"),
                KeepAwakeGroupText = T("Keep awake"),
                ScreenshotsGroupText = T("Screenshots"),
            };

            var actions = new Modern.Ui.TrayMenuActions
            {
                ToggleHistoryWindow = () => _clipboardHistoryWindow.ToggleVisible(),
                ToggleHistoryEnabled = () => _historyEnabledItem.Checked = !_historyEnabledItem.Checked,
                ToggleHistoryPause = () => { if (_historyEnabledItem.Checked) _historyPauseItem.Checked = !_historyPauseItem.Checked; },
                ToggleCursor = () => _cursorItem.Checked = !_cursorItem.Checked,
                ToggleCaret = () => _caretItem.Checked = !_caretItem.Checked,
                ToggleDotMode = () => { if (_caretItem.Checked) _dotModeItem.Checked = !_dotModeItem.Checked; },
                ToggleKeepAwake = () => _keepAwakeItem.Checked = !_keepAwakeItem.Checked,
                ToggleKeepScreen = () => _keepScreenItem.Checked = !_keepScreenItem.Checked,
                StartKeepAwakeTimer = minutes => BeginKeepAwakeSession(system: true, screen: true, minutes),
                ShowKeepAwakeCustomDialog = ShowKeepAwakeCustomDialog,
                StopKeepAwakeTimer = CancelKeepAwakeSession,
                RunScenario = RunLauncherScenario,
                OpenSettings = ShowSettings,
                ImportOneClick = RequestOneClickRunnerImport,
                TranslateClipboard = TranslateClipboard,
                ShowQuickNotes = () => ShowQuickNotes(startNew: false),
                ToggleSymbols = ToggleSymbols,
                ShowTrafficLight = ShowTrafficLightFromTray,
                ExchangeSend = () => SendExchangeClipboard(),
                ExchangeGet = () => GetExchangeClipboard(),
                ExchangeCancel = CancelExchangeOperation,
                ShowScheduledManager = ShowScheduledManager,
                ShowScheduledJournal = ShowScheduledJournal,
                ScreenshotRegion = () => StartRegionCaptureDeferred(),
                ScreenshotFull = () => StartFullCaptureDeferred(),
                ToggleHotkeysEnabled = () => { SetHotkeysEnabled(!_config.EnableHotkeys); RefreshSettingsState(); },
                ShowHotkeysPopup = ShowTrayHotkeysFromKeyboard,
                OpenHelp = () => ContextHelp.Open("index", _config.UiLanguage),
                Exit = () => { OfferToStopStartedOllama(); ExitThread(); },
            };

            return Modern.Ui.TrayMenuBuilder.BuildCommands(snap, actions);
        }

        /// <summary>Work-area height, in DIP, of the monitor the tray menu opens on.</summary>
        private static double TrayMenuMaxHeight()
        {
            Point at = Cursor.Position;
            int dpi = MarkerSize.MonitorDpi(MarkerSize.MonitorAt(at.X, at.Y));
            return Screen.FromPoint(at).WorkingArea.Height * 96.0 / Math.Max(96, dpi);
        }
#endif

        private void SetAutostartFromSettings(bool value)
        {
            if (Autostart.ManagedByWindows) { OnOpenStartupSettings(null, EventArgs.Empty); return; }
            try { Autostart.Set(value); _autostartItem.Checked = value; }
            catch (Exception ex) { ConfirmDialog.Show(DialogOwner(), _config.UiLanguage, T("Couldn't update Windows startup:") + "\n" + FailureCause.Describe(ex, _config.UiLanguage), MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        /// <summary>
        /// A single left click on the tray icon switches the input language to the next one in
        /// Windows' rotation - the tray icon shows the layout, so it is also where you change it.
        /// It acts on the window the user was last typing in: clicking the notification area moves
        /// the focus to the taskbar, and switching *its* layout would help nobody.
        /// </summary>
        private void SwitchLayoutFromTray()
        {
            IntPtr lastActive = _indicator.LastActiveWindow;
            if (lastActive != IntPtr.Zero)
                ForegroundActivator.Activate(lastActive);

            bool switched = LayoutSwitcher.SwitchToNext(lastActive);
            if (switched)
                _indicator.Poll();
            if (!switched)
                ShowTrayBalloon(2000, "CyrFlip",
                    T("Nothing to switch to: Windows has only one keyboard layout installed."), ToolTipIcon.Info);
        }

        private void ShowSettings()
            => ShowSettings(null);

        /// <summary>
        /// Build the settings window on first use (S0064 H-2). The constructor used to build it
        /// before the message loop, which made every start pay for thirteen pages of captions on
        /// the hooks' thread; a session that never opens the window never pays at all now. The
        /// first open therefore carries the build cost - measured against budget B-3, not B-1.
        /// UI thread only, like everything that creates controls.
        /// </summary>
#if NETFRAMEWORK
        private IWin32Window? SettingsOwner() => _settings;
        private void RefreshSettingsState() => _settings?.RefreshState();
        private void ReloadSettings() => _settings?.Reload();
        private void RefreshSettingsBackupState() => _settings?.RefreshBackupState();
        private void RefreshSettingsQuickNotesSyncStatus() => _settings?.RefreshQuickNotesSyncStatus();
        private void RefreshSettingsRemoteCommandsState()
        {
            _settings?.RefreshRemoteCommandsState();
            _settings?.RefreshAccessModeState();
        }
        private void RefreshSettingsTrafficLightStates() => _settings?.RefreshTrafficLightStates();
        private void ApplyImportedSettingsNavigation() => _settings?.ApplyImportedNavigation();
        private void ApplyImportedSettingsPlacement(AppConfig saved, Action<Form?, int, int, int, int, bool> place)
            => place(_settings, saved.SettingsWindowX, saved.SettingsWindowY, saved.SettingsWindowWidth, saved.SettingsWindowHeight, true);
        private void DisposeSettings() => _settings?.Dispose();

        private SettingsForm EnsureSettings()
        {
            // E-13: a window another program disposed behind our back (a bare WM_CLOSE it managed
            // to send anyway) is rebuilt here the way ShowHistorySearch rebuilds its window - the
            // next open from the tray or the pipe must never throw ObjectDisposedException into the
            // fatal path.
            if (_settings != null && !_settings.IsDisposed) return _settings;
            var settings = new SettingsForm(_config,
                SetAutostartFromSettings,
                value => _cursorItem.Checked = value, value => _caretItem.Checked = value, value => _dotModeItem.Checked = value,
                value => _langSwitchItem.Checked = value, value => _capsAfterItem.Checked = value,
                value => _historyEnabledItem.Checked = value, value => _historyPauseItem.Checked = value, SetHistoryStartup,
                SetHistoryOpacity, SetUiLanguage,
                () => OnSetCaseHotkey(null, EventArgs.Empty), () => OnSetHistoryHotkey(null, EventArgs.Empty), ShowHistorySearch,
                () => _clipboardHistory.Clear(), () => OnDiagnoseCaret(null, EventArgs.Empty),
                SetHotkeysEnabled, SetCaseHotkeyEnabled, SetHistoryHotkeyEnabled, SetDeferToRemoteDesktop,
                value => _keepAwakeItem.Checked = value, value => _keepScreenItem.Checked = value,
                _launcherStore, value => SetLauncherEnabled(value),
                () => OnSetQuickNotesHotkey(), () => ShowQuickNotes(startNew: false), ClearQuickNotes, ExportQuickNotes, RunExchange,
                () => _clipboardHistory.Entries.Count, () => _quickNotes?.Notes.Count ?? 0);
            settings.SettingsTransferRequested += TransferSettings;
            settings.ConversionProfilesChanged += (_, _) => OnConversionProfilesChanged();
            settings.QuickNotesChanged += (_, _) => OnQuickNotesChanged();
            settings.SymbolsChanged += (_, _) => OnSymbolsChanged();
            settings.ChordsEdited += (_, _) => OnChordsEdited();
            settings.SymbolsHotkeyChangeRequested += (_, _) => OnSetSymbolsHotkey();
            settings.OpenSymbolsRequested += (_, _) => ToggleSymbols();
            WireTrafficLightSettings(settings);
            settings.ExchangeClipboardChanged += (_, _) => OnExchangeClipboardChanged();
            settings.RemoteCommandsListenChanged += on => SetRemoteListening(on, fromSettings: true);
            settings.RemoteAccessModeChanged += SetRemoteAccessMode;
            settings.ExchangeAccountSignedIn += OnExchangeAccountSignedIn;
            settings.ExternalControlRequested += (_, _) => ShowExternalControl();
            settings.SettingsStandardRequested += RunSettingsStandard;
            settings.QuickNotesSyncNowRequested += (_, _) => StartNotesSync();
            settings.QuickNotesSyncStatusText = NotesSyncStatusText;
            settings.ExchangeClipboardSendHotkeyChangeRequested += (_, _) => OnSetExchangeSendHotkey();
            settings.ExchangeClipboardGetHotkeyChangeRequested += (_, _) => OnSetExchangeGetHotkey();
            settings.GraphicsChanged += (_, _) => OnGraphicsChanged();
            settings.ScreenshotHotkeyChangeRequested += (_, _) => OnSetScreenshotHotkey();
            settings.ScreenshotFullHotkeyChangeRequested += (_, _) => OnSetScreenshotFullHotkey();
            settings.ScreenshotAnnotateAreaHotkeyChangeRequested += (_, _) => OnSetScreenshotAnnotateAreaHotkey();
            settings.ScreenshotFullAnnotateHotkeyChangeRequested += (_, _) => OnSetScreenshotFullAnnotateHotkey();
            settings.ScreenshotFolderHotkeyChangeRequested += (_, _) => OnSetScreenshotFolderHotkey();
            settings.ScreenshotFolderOpenRequested += (_, _) => OpenScreenshotFolder();
            settings.TextMenuHotkeyChangeRequested += (_, _) => OnSetTextMenuHotkey();
            settings.ScreenshotRequested += (_, _) => StartRegionCaptureDeferred();
            settings.ScreenshotFullRequested += (_, _) => StartFullCaptureDeferred();
            settings.ScreenshotAnnotateAreaRequested += (_, _) => StartRegionCaptureDeferred(annotate: true);
            settings.ScreenshotFullAnnotateRequested += (_, _) => StartFullCaptureDeferred(annotate: true);
            settings.LauncherScenariosChanged += (_, _) => { RefreshLauncherSurfaces(); _backup?.NotifyChanged(); };
            settings.TranslationChanged += (_, _) => OnTranslationChanged();
            // A download or model pull outlived the hidden window (handed over, not cancelled - S0060
            // P7-i): the tray tells how it ended, since nobody is looking at the page.
            settings.TranslateWorkFinishedInBackground += (_, text) => ShowInfoBalloon(6000, text);
            settings.TextMenuChanged += (_, _) => OnContextMenuChanged();
            settings.MarkerSizeChanged += (_, _) =>
            {
                _config.Save();
                _caretOverlay.SetBaseSize(_config.CursorSize);
                _layoutCursor.SetBaseSize(_config.CursorSize);
            };
            settings.WelcomeRequested += (_, _) => Defer(ShowWelcome);
            _settings = settings;
            return settings;
        }
#endif

        private bool _welcomePending, _settingsQueued;
        private WelcomeDialog? _welcome;
        private SettingsPageKey? _queuedSettingsPage;

        private void RunStartupPrompts(bool openSettingsOnStart)
        {
            if (_disposed) return;
            bool restored = OfferBackupRestore();
            if (_welcomePending && !FirstRun.ShouldShowAfterRestoreOffer(true, restored))
            {
                _welcomePending = false;
                _config.SaveWelcomeShown();
            }
            if (_welcomePending)
                ShowWelcome();
            else if (_settingsQueued || openSettingsOnStart)
            {
                var page = _queuedSettingsPage;
                _settingsQueued = false; _queuedSettingsPage = null;
                ShowSettings(page);
            }
        }

        private void ShowWelcome()
        {
#if NETFRAMEWORK
            if (_welcome != null) { ForegroundActivator.Activate(_welcome); return; }
#else
            if (_welcome != null) { ForegroundActivator.Activate(_welcome.Handle); return; }
#endif
            bool markFirstRun = _welcomePending;
            _welcomePending = false;
            var facts = new WelcomeFacts(_config, InputLayouts.ListInstalled(), Autostart.ManagedByWindows,
                AppShortcuts.IsTransientLocation(Application.ExecutablePath, System.IO.Path.GetTempPath()),
                !AppShortcuts.ManagedByWindows && (AppShortcuts.Exists(ShortcutPlace.StartMenu) || AppShortcuts.Exists(ShortcutPlace.Desktop)));
            using (var dialog = new WelcomeDialog(facts, SetUiLanguage, SetAutostartFromSettings, () => Autostart.IsEnabled, ApplyWelcomeSwitch))
            {
                _welcome = dialog;
                if (markFirstRun) dialog.Shown += (_, _) => _config.SaveWelcomeShown();
                try { dialog.ShowDialog(); }
                finally { _welcome = null; }
                if (dialog.RequestedPage.HasValue)
                { _settingsQueued = true; _queuedSettingsPage = dialog.RequestedPage; }
            }
            if (_settingsQueued)
            {
                var page = _queuedSettingsPage;
                _settingsQueued = false; _queuedSettingsPage = null;
                Defer(() => ShowSettings(page));
            }
        }

        /// <summary>
        /// One of the first-run tour's live switches, applied exactly as the settings window applies it:
        /// the same value, the same handler, so the hook, the tray and the config cannot tell the two
        /// apart. A chord that another action owns is refused (the config keeps its old value and the
        /// tour re-reads it); turning a chord on while the master switch is off turns the master on, since
        /// a tour that shows a working switch has to deliver a working chord.
        /// </summary>
        private void ApplyWelcomeSwitch(WelcomeSwitch which, string? id, bool on)
        {
            if (on && which is WelcomeSwitch.Conversion or WelcomeSwitch.CaseFlip or WelcomeSwitch.Screenshot && !_config.EnableHotkeys)
                SetHotkeysEnabled(true);
            switch (which)
            {
                case WelcomeSwitch.CaretMarker: _caretItem.Checked = on; break;
                case WelcomeSwitch.MouseCursor: _cursorItem.Checked = on; break;
                case WelcomeSwitch.Conversion:
                {
                    LayoutConversionProfile? row = _config.LayoutConversionProfiles.Find(p => p.Id == id);
                    if (row == null) break;
                    if (on && Hotkey.TryParse(row.Hotkey, out Hotkey chord)
                        && !ChordGuard.IsFree(DialogOwner(), Chords(), chord, ChordKind.Conversion, row.Id, _config.UiLanguage,
                            WorldLayouts.LabelForKlid, askAboutWindows: false)) break;
                    row.Enabled = on;
                    OnConversionProfilesChanged();
                    break;
                }
                case WelcomeSwitch.CaseFlip: SetCaseHotkeyEnabled(on); break;
                case WelcomeSwitch.Screenshot: _config.EnableScreenshotHotkey = on; OnGraphicsChanged(); break;
                case WelcomeSwitch.ClipboardHistory: _historyEnabledItem.Checked = on; break;
                case WelcomeSwitch.QuickNotes: _config.EnableQuickNotes = on; OnQuickNotesChanged(); break;
                case WelcomeSwitch.Symbols: _config.EnableSymbols = on; OnSymbolsChanged(); break;
                case WelcomeSwitch.Translate: _config.EnableTranslate = on; OnTranslationChanged(); break;
                case WelcomeSwitch.QuickLaunch: SetLauncherEnabled(on); break;
                case WelcomeSwitch.ContextMenu: _config.EnableContextMenu = on; OnContextMenuChanged(); break;
            }
        }

        private void ShowSettings(SettingsPageKey? page)
        {
#if NETFRAMEWORK
            if (_backupOfferPending || _welcomePending || _welcome != null)
            {
                _settingsQueued = true;
                if (page.HasValue) _queuedSettingsPage = page;
                return;
            }
            // The first open builds the whole window on this thread, and nothing of ours answers while it
            // does: say so before it starts, or a double click on the tray icon reads as "nothing
            // happened" and is repeated (every repeat queues behind the build).
            long commandStart = OpenTrace.Begin();   // the command to the first painted frame, for the open trace (ticket S0135)
            bool firstBuild = _settings == null || _settings.IsDisposed;
            SettingsLoadingNotice? notice = null;
            if (firstBuild)
            {
                try
                {
                    notice = new SettingsLoadingNotice(_config.UiLanguage);
                    notice.ShowCentered(SettingsTargetWorkArea());
                }
                catch { notice?.Dispose(); notice = null; }   // the notice is a courtesy, never a reason not to open
            }
            bool opened = false;
            try
            {
                SettingsForm settings = EnsureSettings();
                // A window built a moment ago has just run its Reload in the constructor.
                // The full pass on a window shown again: the language, the scale or the theme may have moved while it was hidden (S0135, L1).
                if (!firstBuild) settings.Reload();
                if (page.HasValue) settings.SelectPage(page.Value);
                // The surface comes to the monitor the user is working on (APP-SETTINGS rule 1): opened
                // from the tray or the text menu while working on a second screen, the window would
                // otherwise appear on the one it was left on. "Working on" is the application the user
                // came from, not the pointer - a chord has no pointer position, and the tray icon may be
                // on another monitor's taskbar (S0060 P7-m; ScreenPlacement.ChooseWorkArea holds the rule).
                try
                {
                    Rectangle wanted = SettingsTargetWorkArea();
                    Rectangle current = Screen.FromControl(settings).WorkingArea;
                    if (!wanted.IsEmpty && wanted != current)
                        settings.Bounds = ScreenPlacement.CenterIn(settings.Size, wanted);
                }
                catch { }
                if (!settings.Visible) settings.Show();
                settings.WindowState = FormWindowState.Normal;
                // Not settings.Activate(): opened from the text context menu this process holds no
                // foreground rights, and Windows refuses the activation silently - the window would come
                // up behind the user's editor, which reads as "the menu item did nothing".
                ForegroundActivator.Activate(settings);
                opened = true;
                OpenTrace.FrameAfter(settings, "SettingsForm", "command-open", commandStart);
            }
            finally
            {
                if (notice != null)
                {
                    // Closed when the message loop next goes idle, i.e. after the settings window has
                    // painted: closing it here would show a bare window for a moment. A build that
                    // failed has nothing to wait for.
                    if (opened) CloseWhenIdle(notice);
                    else notice.Dispose();
                }
            }
#else
            ShowWpfSettings(page);
#endif
        }

#if NETFRAMEWORK
        /// <summary>Closes and disposes a window at the next idle turn of the message loop.</summary>
        private static void CloseWhenIdle(Form window)
        {
            EventHandler? idle = null;
            idle = (_, _) =>
            {
                Application.Idle -= idle;
                // Close disposes a form shown with Show(); the guard is for one that was disposed already.
                if (!window.IsDisposed) window.Close();
            };
            Application.Idle += idle;
        }
#else
        private static void CloseWhenIdle(SettingsLoadingNotice notice)
        {
            EventHandler? idle = null;
            idle = (_, _) =>
            {
                Application.Idle -= idle;
                if (!notice.IsDisposed) notice.Close();
            };
            Application.Idle += idle;
        }
#endif

        /// <summary>
        /// The work area of the monitor the settings window opens on: the one the user's last
        /// application window is on, else the one under the pointer.
        /// </summary>
        private Rectangle SettingsTargetWorkArea()
        {
            Screen[] screens = Screen.AllScreens;
            var areas = new Rectangle[screens.Length];
            for (int i = 0; i < screens.Length; i++) areas[i] = screens[i].WorkingArea;

            Rectangle? app = null;
            IntPtr window = _indicator.LastActiveWindow;
            if (window != IntPtr.Zero && WindowInterop.IsWindow(window)
                && WindowInterop.GetWindowRect(window, out WindowInterop.RECT rect))
                app = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
            return ScreenPlacement.ChooseWorkArea(app, Cursor.Position, areas);
        }

        /// <summary>
        /// The history strip's failure voice (S0065 E-7): the strip owns no tray, so the context lends
        /// it its balloon - a restore the clipboard refused used to be indistinguishable from one that
        /// worked, and the user pasted the previous clipboard into their document.
        /// </summary>
        private void TellHistoryRestoreFailed(string text)
            => ShowTrayBalloon(2000, "CyrFlip", text, ToolTipIcon.Warning);

#if !NETFRAMEWORK
        /// <summary>
        /// Direct paste after a history entry was already placed on the clipboard and the history window
        /// was hidden/closed (CYRFLP-0200). Runs off the UI thread so focus polling and SendInput never
        /// block the low-level hooks; on any failure the text stays on the clipboard and a brief hint appears.
        /// </summary>
        private void PasteCopiedHistoryToPreviousWindow()
        {
            IntPtr target = _indicator.CommandTargetWindow();
            if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            {
                ReportDirectPasteFallback(DirectPasteOutcome.Busy);
                return;
            }

            StartClipboardWorker(() =>
            {
                try
                {
                    DirectPasteOutcome outcome = ClipboardHistoryDirectPaste.PasteToWindow(
                        target, ClipboardHistoryDirectPaste.Win32Platform.Instance);
                    if (outcome != DirectPasteOutcome.Pasted)
                        _ui?.Post(_ => ReportDirectPasteFallback(outcome), null);
                }
                catch (Exception ex)
                {
                    ClipboardHistoryLog.Log("direct-paste worker error: " + ex.GetType().Name);
                    _ui?.Post(_ => ReportDirectPasteFallback(DirectPasteOutcome.FocusRefused), null);
                }
                finally
                {
                    Interlocked.Exchange(ref _busy, 0);
                }
            });
        }

        private void ReportDirectPasteFallback(DirectPasteOutcome outcome)
        {
            ClipboardHistoryLog.Log("direct-paste: " + outcome);
            string? key = ClipboardHistoryDirectPaste.FallbackNoticeKey(outcome);
            if (key != null)
                ShowTrayBalloon(3500, "CyrFlip", T(key), ToolTipIcon.Info);
        }
#endif

        private void ShowHistorySearch()
        {
#if !NETFRAMEWORK
            _indicator.RecordActiveWindow(WindowInterop.GetForegroundWindow());
#endif
            if (_clipboardHistorySearchWindow == null || _clipboardHistorySearchWindow.IsDisposed)
            {
#if NETFRAMEWORK
                _clipboardHistorySearchWindow = new ClipboardHistorySearchWindow(_clipboardHistory, _config.UiLanguage, RunExchange);
#else
                _clipboardHistorySearchWindow = new ClipboardHistorySearchWindow(
                    _clipboardHistory,
                    _config.UiLanguage,
                    RunExchange,
                    () => _config.ClipboardHistoryDirectPaste,
                    PasteCopiedHistoryToPreviousWindow);
#endif
                _clipboardHistorySearchWindow.FormClosed += (_, _) => _clipboardHistorySearchWindow = null;
                _clipboardHistorySearchWindow.Show();
            }
            _clipboardHistorySearchWindow.WindowState = FormWindowState.Normal;
#if NETFRAMEWORK
            ForegroundActivator.Activate(_clipboardHistorySearchWindow);
#else
            ForegroundActivator.Activate(_clipboardHistorySearchWindow.Handle);
#endif
        }

        /// <summary>
        /// Localized title for the hotkey-capture dialog. Only the two fixed chords are set from here -
        /// the layout-conversion chords are captured by <see cref="LayoutConversionDialog"/>.
        /// </summary>
        private string HotkeyTitle(string which)
            => T(which == "history" ? "Set clipboard history shortcut" : "Set case shortcut");

        internal static bool DecideCursorEnable(bool requestedOn, bool noticeShown, Func<bool> confirm, out bool markNoticeShown)
        {
            markNoticeShown = noticeShown;
            if (!requestedOn || noticeShown) return requestedOn;
            if (!confirm()) return false;
            markNoticeShown = true;
            return true;
        }

        private void OnCursorToggle(object? sender, EventArgs e)
        {
            if (_cursorNoticeOpen) return;
            bool requestedOn = _cursorItem.Checked;
            // S0067 CU-2-08 / CYRFLP-0312: the badge swaps the text cursor of every program, so the first enable
            // explains the change and lets the person say no before the marker is applied or saved.
            bool enabled = DecideCursorEnable(requestedOn, _config.CursorNoticeShown, () =>
            {
                _cursorNoticeOpen = true;
                try
                {
                    return ConfirmDialog.Show(DialogOwner(), _config.UiLanguage,
                        T("The text cursor will be replaced in every program by a cursor with a layout badge; untick to restore."),
                        MessageBoxButtons.OKCancel, MessageBoxIcon.Information) == DialogResult.OK;
                }
                finally { _cursorNoticeOpen = false; }
            }, out bool markNoticeShown);

            if (requestedOn && !enabled)
            {
                _config.EnableCursorChange = false;
                SetMenuCheckedQuietly(_cursorItem, false, OnCursorToggle);
                RefreshSettingsState();
                return;
            }

            _config.CursorNoticeShown = markNoticeShown;
            _config.EnableCursorChange = enabled;
            if (_cursorItem.Checked != enabled)
                SetMenuCheckedQuietly(_cursorItem, enabled, OnCursorToggle);
            if (enabled)
            {
                if (_currentLayout.Length > 0) _layoutCursor.Apply(_currentLayout, _currentKlid, _capsOn);
            }
            else
            {
                _layoutCursor.Restore();
            }
            _config.Save();
            RefreshSettingsState();
        }

        private static void SetMenuCheckedQuietly(ToolStripMenuItem item, bool value, EventHandler handler)
        {
            item.CheckedChanged -= handler;
            try { item.Checked = value; }
            finally { item.CheckedChanged += handler; }
        }

        private void OnCaretToggle(object? sender, EventArgs e)
        {
            _config.EnableCaretOverlay = _caretItem.Checked;
            _dotModeItem.Enabled = _caretItem.Checked;
            _caretOverlay.SetLayout(_caretItem.Checked && _currentLayout.Length > 0 ? _currentLayout : "", _currentKlid, _capsOn);
            _config.Save();
        }

        private void OnCapsAfterToggle(object? sender, EventArgs e)
        {
            _config.FlipCapsLockAfter = _capsAfterItem.Checked;
            _config.Save();
        }

        private void OnDotModeToggle(object? sender, EventArgs e)
        {
            _config.CaretDotMode = _dotModeItem.Checked;
            _caretOverlay.SetDotMode(_dotModeItem.Checked);
            _config.Save();
        }

        private void OnLangSwitchToggle(object? sender, EventArgs e)
        {
            _config.EnableLanguageSwitch = _langSwitchItem.Checked;
            _config.Save();
        }

        // The two keep-awake toggles: change the live idle policy, then remember it. Persisting them
        // reverses the original spec §5 - a switch that forgot itself on every launch read as broken.
        // UpdateTrayTooltip surfaces "keeping awake" while either is on, which is its only other sign.
        private void OnKeepAwakeToggle(object? sender, EventArgs e)
        {
            if (_keepAwakeSessionTimer != null)
            {
                StopKeepAwakeSession();
                KeepAwake.SetScreenOn(_config.KeepScreenOn);
            }
            KeepAwake.SetSystemAwake(_keepAwakeItem.Checked);
            _config.KeepSystemAwake = _keepAwakeItem.Checked;
            _config.Save();
            UpdateTrayTooltip();
            RefreshSettingsState();
        }

        private void OnKeepScreenToggle(object? sender, EventArgs e)
        {
            if (_keepAwakeSessionTimer != null)
            {
                StopKeepAwakeSession();
                KeepAwake.SetSystemAwake(_config.KeepSystemAwake);
            }
            KeepAwake.SetScreenOn(_keepScreenItem.Checked);
            _config.KeepScreenOn = _keepScreenItem.Checked;
            _config.Save();
            UpdateTrayTooltip();
            RefreshSettingsState();
        }

        private void OnHotkeysEnabledToggle(object? sender, EventArgs e)
        {
            SetHotkeysEnabled(_hotkeysEnabledItem.Checked);
            RefreshSettingsState();
        }

        private void SetHotkeysEnabled(bool value)
        {
            if (value && !_config.EnableHotkeys) WarnDuplicateChords();
            ApplyHotkeysEnabled(value);
        }

        /// <summary>The master switch's apply: the value, the hook, the save, the tray (also <c>hotkeys pause</c>'s path).</summary>
        private void ApplyHotkeysEnabled(bool value)
        {
            _config.EnableHotkeys = value;
            _hook.UpdateEnabled(value);
            _config.Save();
            SetMenuCheckedQuietly(_hotkeysEnabledItem, value, OnHotkeysEnabledToggle);
            UpdateTrayTooltip();
        }

        private void SetDeferToRemoteDesktop(bool value)
        {
            _config.DeferToRemoteDesktop = value;
            _hook.UpdateDeferInRemoteClient(value);
            _config.Save();
        }

        // Switching a fixed chord back on is checked like assigning it (ticket S0004, KC-6); refused,
        // the config stays off and the settings window's Reload puts the tick back.
        private void SetCaseHotkeyEnabled(bool value)
        {
            if (value && !ChordIsFree(_caseHotkey, ChordKind.Case, askAboutWindows: false)) return;
            _config.EnableCaseHotkey = value;
            _hook.UpdateCaseEnabled(value);
            _config.Save();
            UpdateTrayTooltip();
        }

        private void SetHistoryHotkeyEnabled(bool value)
        {
            if (value && !ChordIsFree(_clipboardHistoryHotkey, ChordKind.History, askAboutWindows: false)) return;
            _config.EnableHistoryHotkey = value;
            _historyChordWasLive = HistoryChordLive;
            _hook.UpdateHistoryEnabled(HistoryChordLive);
            _config.Save();
            UpdateTrayTooltip();
        }

        private void OnDiagnoseCaret(object? sender, EventArgs e)
        {
            if (CaretDiagnostics.IsRunning)
                return;

            ShowTrayBalloon(3000, "CyrFlip",
                T("Recording for about 7 seconds. Click the text field where the marker is wrong and type a few characters."),
                ToolTipIcon.Info);

            bool started = CaretDiagnostics.Run(
                onDone: path => _ui?.Post(_ =>
                {
                    ShowTrayBalloon(5000, "CyrFlip", T("The caret diagnostics report is saved. Opening it:") + "\n" + path, ToolTipIcon.Info);
                    try
                    {
                        System.Diagnostics.Process.Start(
                            new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
                    }
                    catch { /* best effort - the balloon still shows the path */ }
                }, null),
                onError: ex => _ui?.Post(_ =>
                    ShowTrayBalloon(5000, "CyrFlip", T("Caret diagnostics failed:") + " " + FailureCause.Describe(ex, _config.UiLanguage), ToolTipIcon.Warning), null));

            if (!started)
                ShowTrayBalloon(2000, "CyrFlip", T("Caret diagnostics is already running."), ToolTipIcon.Info);
        }

        /// <summary>
        /// The hidden <c>ollama serve</c> the translator started has no window and no tray icon of
        /// its own, and with the keep-alive at its default it holds several GB of model RAM after
        /// the last answer (LK-3a-07 / S0066 L-7). CyrFlip started it, so at the one exit a person
        /// drives it offers to stop it; a sign-out or a shutdown gets no question - there is nobody
        /// to answer it. A server the user started themselves is never offered (OllamaManager
        /// records the difference at start time).
        /// </summary>
        private void OfferToStopStartedOllama()
        {
            try
            {
                if (!OllamaManager.ServerStartedByCyrFlip) return;
                if (ConfirmDialog.Show(_config.UiLanguage,
                        T("CyrFlip started the translation server (ollama serve). Stop it together with CyrFlip to free its memory?"),
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    return;
                OllamaManager.StopStartedServer();
            }
            catch { /* the offer is a courtesy - exiting must never depend on it */ }
        }

        private void OnToggleAutostart(object? sender, EventArgs e)
        {
            try
            {
                Autostart.Set(_autostartItem.Checked);
            }
            catch (Exception ex)
            {
                _autostartItem.Checked = Autostart.IsEnabled; // revert the checkmark on failure
                ConfirmDialog.Show(DialogOwner(), _config.UiLanguage, T("Couldn't update Windows startup:") + "\n" + FailureCause.Describe(ex, _config.UiLanguage),
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void OnOpenStartupSettings(object? sender, EventArgs e)
        {
            try
            {
                System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo("ms-settings:startupapps") { UseShellExecute = true })?.Dispose();
            }
            catch { /* best effort - never let the tray menu throw */ }
        }

        // ---- Scenario launcher (absorbed OneClickRunner) ----

        /// <summary>
        /// The settings checkbox handler. The very first enable runs the one-time flow (spec §5.3):
        /// offer the OneClickRunner migration when its data exists and our store is empty, otherwise
        /// seed the localized Calculator sample - then never again, however the list changes later.
        /// </summary>
        private void SetLauncherEnabled(bool value, bool refreshSurfaces = true)
        {
            if (value && !_config.EnableScenarioLauncher) WarnDuplicateChords();
            _config.EnableScenarioLauncher = value;
            if (value && !_config.LauncherFirstEnableDone)
            {
                _config.LauncherFirstEnableDone = true;
                if (_launcherStore.Count == 0 && LauncherMigration.SourceExists())
                {
                    if (ConfirmDialog.Show(DialogOwner(), _config.UiLanguage,
                            Localization.Format(T, "Found OneClickRunner scenarios ({0}). Bring them into CyrFlip? The source files stay untouched.",
                                LauncherMigration.SourceCount()),
                            MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                        ShowMigrationSummary(LauncherMigration.Import(_launcherStore, chords: Chords));
                }
                if (_launcherStore.Count == 0)
                {
                    Exception? failure = _launcherStore.SeedSample(T("Calculator"));
                    if (failure != null) ShowTrayBalloon(4000, "CyrFlip",
                        FailureCause.Describe(failure, _config.UiLanguage), ToolTipIcon.Warning);
                }
            }
            _config.Save();
            if (refreshSurfaces) RefreshLauncherSurfaces();
            // No _settings.Reload() here: this runs from the settings checkbox, whose own Changed
            // helper reloads right after - a second pass would just rebuild the table twice.
        }

        /// <summary>
        /// The tray's "Import from OneClickRunner…". Deferred to the next message-loop turn on
        /// purpose: the import rebuilds the very submenu this item belongs to, and disposing the
        /// item whose Click handler is still on the stack is not something to rely on.
        /// </summary>
        private void RequestOneClickRunnerImport()
            => _ui?.Post(_ =>
            {
                ShowMigrationSummary(LauncherMigration.Import(_launcherStore, chords: Chords));
                RefreshLauncherSurfaces();
                RefreshSettingsState();
            }, null);

        private void ShowMigrationSummary(LauncherMigration.Result result)
        {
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
                summary += "\n" + failure.Key + ": " + FailureCause.Describe(failure.Value, _config.UiLanguage);
            ConfirmDialog.Show(DialogOwner(), _config.UiLanguage, summary, MessageBoxButtons.OK,
                result.SaveFailures.Count > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        }

        /// <summary>
        /// Rebuild everything that reflects the scenario list: the tray submenu, the taskbar button
        /// and its Jump List, and the hook's chord snapshot. Disabled state clears all of them
        /// (spec §4/§8) - the tray item disappears, the taskbar button is closed, the Jump List is
        /// deleted and the hook gets an empty snapshot.
        /// </summary>
        private void RefreshLauncherSurfaces()
        {
            bool enabled = _config.EnableScenarioLauncher;
            List<LauncherScenario> scenarios = enabled ? _launcherStore.All : new List<LauncherScenario>();

            // The pipe passes on launcher commands only while the launcher is on; /exit and the settings
            // command (a plain second launch asks for it) always.
            _launcherIpc.SetLauncherCommandsEnabled(enabled);

            // Tray submenu, in stored order; separator; Manage; optional re-import.
            _launcherMenu.Visible = enabled;
            if (enabled)
                LauncherTrayMenu.Rebuild(_launcherMenu, scenarios, RunLauncherScenario, ShowSettings,
                    LauncherMigration.SourceExists() ? (Action)RequestOneClickRunnerImport : null, T);
            else
                LauncherTrayMenu.Clear(_launcherMenu);

            // Taskbar button: the surface both clicks live on - right-click is the Jump List Windows
            // draws below, left-click drops down the same list as a menu. A tray-only app has no
            // taskbar button at all, so the launcher brings its own while it is on.
            if (enabled)
            {
                if (_launcherTaskbar == null || _launcherTaskbar.IsDisposed)
                {
                    _launcherTaskbar = new LauncherTaskbarWindow(FillLauncherMenu);
                    _launcherTaskbar.Show();
                }
                _launcherTaskbar.ApplyLanguage(_config.UiLanguage);
            }
            else if (_launcherTaskbar != null)
            {
                _launcherTaskbar.Dispose();
                _launcherTaskbar = null;
            }

            // Jump List: the same ordered list, or nothing at all while disabled. Its icons are looked
            // up on the pool - a scenario on a share or a PATH entry on an unreachable server used to
            // stall this thread, the hooks' thread, at startup and on every settings change (S0030 HT-1).
            RefreshJumpList();

            // Hook chords: only enabled-launcher scenarios that actually carry one.
            var bindings = new List<(Guid, string)>();
            if (enabled)
                foreach (LauncherScenario scenario in scenarios)
                    if (scenario.Hotkey.Length > 0)
                        bindings.Add((scenario.Id, scenario.Hotkey));
            _hook.UpdateLauncherHotkeys(bindings);
            UpdateTrayTooltip();
        }

        /// <summary>
        /// The Jump List follows two modules: the scenario launcher (one task per scenario) and the exchange server
        /// clipboard (its two functions). Neither on clears it; any on rebuilds it (tasks are built on the pool).
        /// </summary>
        private void RefreshJumpList()
        {
            bool launcher = _config.EnableScenarioLauncher;
            bool exchange = _config.EnableExchangeClipboard;
            int generation = ++_jumpListGeneration;
            if (launcher || exchange)
                ApplyJumpListInBackground(launcher ? _launcherStore.All : new List<LauncherScenario>(), generation, exchange, launcher);
            else
                LauncherJumpList.Clear();
        }

        /// <summary>
        /// Build the Jump List's tasks on the pool and apply them back here, on the UI (STA) thread
        /// the shell's COM objects want - unless a newer refresh, or switching the launcher off, has
        /// overtaken this one in the meantime (<paramref name="generation"/>).
        /// </summary>
        private void ApplyJumpListInBackground(List<LauncherScenario> scenarios, int generation, bool exchange, bool launcher)
        {
            List<LauncherScenario> snapshot = scenarios.ConvertAll(s => s.Clone());
            string exePath = Application.ExecutablePath;
            System.Threading.Tasks.Task.Run(() =>
            {
                List<LauncherJumpList.TaskSpec> tasks;
                try { tasks = LauncherJumpList.BuildTasks(snapshot, exePath, T, exchangeClipboard: exchange, launcherOn: launcher); }
                catch (Exception ex)
                {
                    LauncherLog.Log("JumpList: build failed: " + ex.GetType().Name);
                    return;
                }
                _ui?.Post(_ =>
                {
                    if (_disposed || generation != _jumpListGeneration) return;
                    LauncherJumpList.Apply(tasks);
                }, null);
            });
        }

        /// <summary>
        /// The scenario menu behind a left-click on the taskbar button - built on demand from the
        /// current store, so it can never show a scenario the user has just deleted, and built by the
        /// same code as the tray submenu so the two can never drift apart.
        /// </summary>
        private void FillLauncherMenu(ContextMenuStrip menu)
            => LauncherTrayMenu.Rebuild(menu, _launcherStore.All, RunLauncherScenario, ShowSettings,
                LauncherMigration.SourceExists() ? (Action)RequestOneClickRunnerImport : null, T);

        /// <summary>A launcher command delivered over the pipe (already marshalled to the UI thread).</summary>
        private void OnLauncherIpcCommand(string command)
        {
            if (command == LauncherIpc.SettingsCommand) { ShowSettings(); return; }
            if (command == LauncherIpc.ExitCommand) { ExitThread(); return; }
            if (command == LauncherIpc.ClipboardSendCommand) { SendExchangeClipboard(); return; }
            if (command == LauncherIpc.ClipboardGetCommand) { GetExchangeClipboard(); return; }

            Guid? id = LauncherIpc.RunId(command);
            if (id == null) return;
            // Commands from stale Jump List tasks are ignored while the launcher is off (spec §4),
            // and the store is re-read so a task fired right after an edit runs the current version.
            if (!_config.EnableScenarioLauncher) return;
            _launcherStore.Reload();
            LauncherScenario? scenario = _launcherStore.Find(id.Value);
            if (scenario != null)
                RunLauncherScenario(scenario);
        }

        private void OnLauncherHotkeyPressed(Guid id)
        {
            // Raised on the hook thread - marshal to the UI thread (the yt-dlp prompt is modal UI)
            // and re-check the switches there; the snapshot may outlive a just-flipped setting.
            _ui?.Post(_ =>
            {
                if (!_config.EnableScenarioLauncher) return;
                LauncherScenario? scenario = _launcherStore.Find(id);
                if (scenario != null)
                    RunLauncherScenario(scenario);
            }, null);
        }

        /// <summary>
        /// Launch from the tray, Jump List or hotkey: same single execution path as the settings
        /// editor, but failures surface as a tray balloon so no dialog steals the user's focus
        /// (the editor shows its own modal error - spec §7). The launch itself runs on the pool
        /// (S0030 HT-1); only the yt-dlp prompt and the failure balloon are on this thread.
        /// </summary>
        private void RunLauncherScenario(LauncherScenario scenario)
        {
            string name = scenario.Name;
            // Read here, on the UI thread: the prompt is owned by the settings window when that is open.
            IWin32Window? owner = DialogOwner();
            LauncherExecution.LaunchAsync(scenario, T, () =>
            {
                using var prompt = new YtDlpLinkDialog(_config.UiLanguage);
                return prompt.ShowDialog(owner) == DialogResult.OK ? prompt.Link : null;
            }).ContinueWith(task =>
            {
                LauncherLaunchResult result = task.Status == System.Threading.Tasks.TaskStatus.RanToCompletion
                    ? task.Result
                    : LauncherLaunchResult.Fail(task.Exception != null ? FailureCause.Describe(task.Exception.GetBaseException(), _config.UiLanguage) : "");
                if (!result.Success && !result.Cancelled)
                    _ui?.Post(_ => ShowWarningBalloon(4000,
                        Localization.Format(T, "Couldn't start \"{0}\": {1}", name, result.ErrorMessage)), null);
            }, System.Threading.Tasks.TaskScheduler.Default);
        }

        /// <summary>A warning balloon posted from a worker - the tray may be gone by the time it runs.</summary>
        private void ShowWarningBalloon(int timeout, string text)
        {
            if (_disposed) return;
            try { ShowTrayBalloon(timeout, "CyrFlip", text, ToolTipIcon.Warning); }
            catch { /* the tray icon is being torn down */ }
        }

        private static Icon TryGetAppIcon()
        {
            try
            {
                return Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
            }
            catch
            {
                return SystemIcons.Application;
            }
        }

        /// <summary>
        /// Writes the open note and whatever the debounce is still holding. Cheap, so it runs as soon
        /// as Windows asks whether the session may end, and again once it does.
        /// </summary>
        private void FlushQuickNotes()
        {
            try
            {
                if (_quickNotesWindow != null && !_quickNotesWindow.IsDisposed)
                    _quickNotesWindow.CommitCurrent();
                _quickNotes?.Flush();
            }
            catch { /* the session is ending - nothing may throw out of here */ }
        }

        /// <summary>
        /// <c>WM_ENDSESSION(TRUE)</c>: the process is about to be terminated, and this is the only
        /// cleanup the sign-out path gets. Synchronous, in order, each step on its own - one that fails
        /// must not cost the next - and inside <see cref="SessionEndSequence.Budget"/> (Windows allows
        /// about 5 s before it shows "this app is preventing shutdown").
        /// </summary>
        private void OnSessionEnding()
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var sequence = new SessionEndSequence
            {
                // Absence of layout.txt = CyrFlip not running (LAYOUT-SIGNAL rule 6). Without this, the
                // next sign-in without autostart left the VS Code extension drawing a stale marker.
                Retract = () => { LayoutPublisher.Retract(); TrafficLightSummaryFile.Shared.Stop(); },
                PrepareBackup = () => _backup?.PrepareSessionEndBackup(),
                FlushNotes = FlushQuickNotes,
                DrainHistory = wait => _clipboardHistory.WaitForPendingWrites(wait),
                // A no-op unless CyrFlip actually replaced the cursor (LayoutCursor.ForceRestore).
                RestoreCursor = LayoutCursor.ForceRestore,
                RestoreDesktopLook = RestoreDesktopLookSynchronously,
                CompactionRunning = () => _quickNotes?.CompactionTask is System.Threading.Tasks.Task running && !running.IsCompleted,
                Compact = () => _quickNotes?.CompactIfNeeded(),
                FlushLogs = wait =>
                {
#if CYRFLIP_DEBUG_TRACE
                    DebugTrace.Shutdown(wait);
#endif
                    DiagnosticLog.Flush(wait);
                },
            };
            ConfigureScheduledStop(sequence);
            sequence.Run(() => clock.Elapsed);
        }

        // CYRFLP-0253: the scheduled-operations worker's lifetime; implemented by the x64 edition only
        // (CyrFlip.Modern/Host/CyrFlipContext.ScheduledWorker.cs), so the x86 build calls nothing.
        partial void StartScheduledWorkerAtLaunch();
        partial void StopScheduledWorker();
        partial void ConfigureScheduledStop(SessionEndSequence sequence);
        // CYRFLP-0254: the scheduled-operations manager chord (CyrFlip.Modern/Host/CyrFlipContext.ScheduledWindows.cs).
        partial void RefreshScheduledChord();

        private void CleanupTray()
        {
            try
            {
                if (_tray != null)
                {
#if !NETFRAMEWORK
                    _trayPointer?.Dispose();
#endif
                    _tray.Visible = false;
                    _tray.Dispose();
                }
                _trayIcon?.Dispose();
                _trayIcon = null;
            }
            catch { /* tray cleanup must never throw or affect teardown */ }
        }

        protected override void Dispose(bool disposing)
        {
            // Runs twice on a normal exit: Program's `using`, and WinForms disposing the context when
            // the message loop ends. The second pass used to Cancel() a source the first had already
            // disposed, and the ObjectDisposedException turned a plain "Exit" into an error box.
            if (_disposed) return;
            _disposed = true;
            if (disposing)
            {
                AppConfig.SaveReported -= OnSaveReported;
                if (_processExitTrayCleanup != null)
                    AppDomain.CurrentDomain.ProcessExit -= _processExitTrayCleanup;
                if (_unhandledTrayCleanup != null)
                    AppDomain.CurrentDomain.UnhandledException -= _unhandledTrayCleanup;
                if (_appExitTrayCleanup != null)
                    Application.ApplicationExit -= _appExitTrayCleanup;

                CleanupTray();

                _sessionEnd.Dispose();
                _launcherIpc.Dispose(); // stop the pipe listener before the UI it posts to goes away
                DisposeRemoteCommands(); // and the exchange's resident streams, which post to it too
                _launcherTaskbar?.Dispose();
                // Stop an in-flight translation before the window it streams into is torn down.
                _translateCts?.Cancel();
                _translateCts?.Dispose();
                _translateCts = null;
                _translateWindow?.Dispose();
                _trayClickTimer.Stop();
                _trayClickTimer.Dispose();
                _trayHoverTimer.Stop();
                _trayHoverTimer.Dispose();
                _trayPopup?.Dispose();
                _trayPopup = null;
                _screenshotDelay.Stop();
                _screenshotDelay.Dispose();
                _regionOverlay?.Cancel();
                _screenRecorder?.Dispose();
                _screenRecorder = null;
                _regionOverlay?.Dispose();
                // The editor owns a frozen frame: cancel disposes it on the editor's own path.
                _annotationEditor?.Cancel();
                _annotationEditor?.Dispose();
                _annotationEditor = null;
                _hookWatchdog.Stop();
                _hookWatchdog.Dispose();
                _mouseHook.Dispose();
                _probeWorker?.Dispose();
                _textMenu.Dispose();
                _textMenuFont?.Dispose();
                _textMenuFont = null;
                Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch;
                _hook.Dispose();
                // The clipboard owner goes after the hook, so no new flip can start: a paste it still
                // promises is rendered for good as its window is destroyed (WM_RENDERALLFORMATS).
                ClipboardOwner.ShutdownShared();
                _indicator.Dispose();
                KeepAwake.Reset(); // restore Windows' normal sleep/screen idle timeouts
                _layoutCursor.Dispose(); // restores the default system cursor
                DisposeDesktopLook(); // restores any temporary desktop look before exit
                LayoutPublisher.Retract(); // absence of layout.txt = CyrFlip not running (LAYOUT-SIGNAL rule 6)
                _caretOverlay.Dispose();
                _clipboardHistoryWindow.Dispose();
                _clipboardHistorySearchWindow?.Dispose();
                _clipboardHistory.Dispose();
                // The open note is written first: Dispose is not a close, so the window's own
                // "save on the way out" never runs, and the last edit would be the debounce's to
                // lose. Only then is the service torn down (it flushes and compacts).
                if (_quickNotesWindow != null && !_quickNotesWindow.IsDisposed)
                    _quickNotesWindow.CommitCurrent();
                _quickNotesWindow?.Dispose();
                DetachNotesSync();
                _quickNotes?.Dispose();
                _symbolsWindow?.Dispose();
                _symbolsWindow = null;
                // The traffic light: the scheduler's tick and its network and power subscriptions first, then
                // the journal (drained), then the board (S0069 D6).
                StopTrafficLight();
                // The scheduled-operations worker: runs cancelled and drained, journal flushed, election released (CYRFLP-0253).
                StopScheduledWorker();
                // A retirement still compacting on the pool finishes before the process goes (S0030 HT-6).
                try { _quickNotesRetired?.Wait(2000); } catch { }
                // The clean-exit flush of the rolling backup, then the subscription goes (S0072).
                try { _backup?.Flush(); } catch { }
                _backup?.Stop();
                DisposeSettings();
                CleanupTray();
                ThemeManager.Shutdown();   // after every window: nothing left for it to hold
                UiProfileManager.Shutdown();
#if CYRFLIP_DEBUG_TRACE
                DebugTrace.Shutdown(SessionEndSequence.LogDrain);
#endif
                DiagnosticLog.Flush(SessionEndSequence.LogDrain); // last: everything above may still have logged
            }
            base.Dispose(disposing);
        }
    }
}
