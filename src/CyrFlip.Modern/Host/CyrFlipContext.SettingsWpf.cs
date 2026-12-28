#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using CyrFlip.Modern.Ui;
using Sza.UiKit.Shell;

namespace CyrFlip
{
    internal sealed partial class CyrFlipContext
    {
        private KitWindow? _wpfSettings;
        private bool _cursorNoticePending;

        private sealed class HwndOwner : System.Windows.Forms.IWin32Window
        {
            public HwndOwner(IntPtr handle) => Handle = handle;
            public IntPtr Handle { get; }
        }

        private System.Windows.Forms.IWin32Window? SettingsOwner()
        {
            KitWindow? window = _wpfSettings;
            if (window == null || !window.IsVisible) return null;
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            return hwnd == IntPtr.Zero ? null : new HwndOwner(hwnd);
        }

        private System.Windows.Forms.IWin32Window? WpfDialogOwner()
        {
            WelcomeDialog? tour = _welcome;
            bool tourShown = tour != null && !tour.IsDisposed && tour.Visible;
            KitWindow? settings = _wpfSettings;
            bool settingsShown = settings != null && settings.IsVisible;
            bool minimized = settingsShown && settings!.WindowState == System.Windows.WindowState.Minimized;
            switch (DialogOwnerPolicy.Choose(tourShown, settingsShown, minimized))
            {
                case DialogOwnerKind.Welcome: return tour;
                case DialogOwnerKind.Settings: return SettingsOwner();
                default: return null;
            }
        }

        private void ShowWpfSettings(SettingsPageKey? page)
        {
            if (_backupOfferPending || _welcomePending || _welcome != null)
            {
                _settingsQueued = true;
                if (page.HasValue) _queuedSettingsPage = page;
                return;
            }

            long commandStart = OpenTrace.Begin();
            bool firstBuild = _wpfSettings == null;
            SettingsLoadingNotice? notice = null;
            if (firstBuild)
            {
                try
                {
                    notice = new SettingsLoadingNotice(_config.UiLanguage);
                    notice.ShowCentered(SettingsTargetWorkArea());
                }
                catch { notice?.Dispose(); notice = null; }
            }

            bool opened = false;
            try
            {
                if (_wpfSettings == null)
                {
                    KitWindow created = SettingsShell.Show(
                        _config,
                        OnSettingsCommit,
                        page,
                        OnSettingsRequest,
                        () => _launcherStore.All,
                        OnSettingsQuery,
                        _launcherStore);
                    _wpfSettings = created;
                    created.Closed += (_, _) =>
                    {
                        if (ReferenceEquals(_wpfSettings, created))
                            _wpfSettings = null;
                    };
                }
                else
                {
                    if (_wpfSettings.WindowState == System.Windows.WindowState.Minimized)
                        _wpfSettings.WindowState = System.Windows.WindowState.Normal;
                    RefreshSettingsState();
                    if (page.HasValue)
                        _wpfSettings.Navigate(page.Value.ToString(), null!);
                    if (!_wpfSettings.IsVisible)
                        _wpfSettings.Show();
                }

                KitWindow window = _wpfSettings;
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                try
                {
                    if (hwnd != IntPtr.Zero)
                    {
                        Rectangle wanted = SettingsTargetWorkArea();
                        Rectangle current = Screen.FromHandle(hwnd).WorkingArea;
                        if (!wanted.IsEmpty && wanted != current)
                        {
                            System.Windows.DpiScale dpi = VisualTreeHelper.GetDpi(window);
                            double sx = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
                            double sy = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
                            int wPx = Math.Max(1, (int)Math.Round(window.ActualWidth * sx));
                            int hPx = Math.Max(1, (int)Math.Round(window.ActualHeight * sy));
                            Rectangle centered = ScreenPlacement.CenterIn(new Size(wPx, hPx), wanted);
                            window.Left = centered.Left / sx;
                            window.Top = centered.Top / sy;
                        }
                    }
                }
                catch { }

                if (hwnd != IntPtr.Zero)
                    ForegroundActivator.Activate(hwnd);
                opened = true;
                if (OpenTrace.Enabled && commandStart != 0)
                {
                    _ = window.Dispatcher.BeginInvoke(
                        new Action(() => OpenTrace.End("SettingsForm", "command-open", commandStart)),
                        DispatcherPriority.Render);
                }
            }
            finally
            {
                if (notice != null)
                {
                    if (opened) CloseWhenIdle(notice);
                    else notice.Dispose();
                }
            }
        }

        private void RefreshSettingsState()
        {
            if (_disposed) return;
            KitWindow? window = _wpfSettings;
            if (window == null) return;
            if (!window.Dispatcher.CheckAccess())
            {
                _ = window.Dispatcher.BeginInvoke(new Action(RefreshSettingsState));
                return;
            }
            if (!window.IsVisible) return;
            _ = window.Session.RefreshAsync();
        }

        private void ReloadSettings() => RefreshSettingsState();
        private void RefreshSettingsBackupState() => RefreshSettingsState();
        private void RefreshSettingsQuickNotesSyncStatus() => RefreshSettingsState();
        private void RefreshSettingsRemoteCommandsState() => RefreshSettingsState();
        private void RefreshSettingsTrafficLightStates() => RefreshSettingsState();

        private void ApplyImportedSettingsNavigation()
        {
            KitWindow? window = _wpfSettings;
            if (window == null) return;
            if (SettingsPageKeys.TryParse(_config.SettingsPageId, out SettingsPageKey key))
                window.Navigate(key.ToString(), null!);
        }

        private void ApplyImportedSettingsPlacement(AppConfig saved, Action<Form?, int, int, int, int, bool> _)
        {
            KitWindow? window = _wpfSettings;
            if (window == null || saved.SettingsWindowWidth <= 0 || saved.SettingsWindowHeight <= 0) return;
            try
            {
                System.Windows.DpiScale dpi = VisualTreeHelper.GetDpi(window);
                double sx = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
                double sy = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
                Rectangle[] workAreas = Screen.AllScreens.Select(s => s.WorkingArea).ToArray();
                int widthPx = Math.Max(1, (int)Math.Round(saved.SettingsWindowWidth * sx));
                int heightPx = Math.Max(1, (int)Math.Round(saved.SettingsWindowHeight * sy));
                Point locPx = saved.SettingsWindowX == int.MinValue || saved.SettingsWindowY == int.MinValue
                    ? new Point((int)Math.Round(window.Left * sx), (int)Math.Round(window.Top * sy))
                    : new Point((int)Math.Round(saved.SettingsWindowX * sx), (int)Math.Round(saved.SettingsWindowY * sy));
                Rectangle clamped = ScreenPlacement.Clamp(new Rectangle(locPx, new Size(widthPx, heightPx)), workAreas);
                window.Left = clamped.Left / sx;
                window.Top = clamped.Top / sy;
                window.Width = clamped.Width / sx;
                window.Height = clamped.Height / sy;
            }
            catch { }
        }

        private void DisposeSettings()
        {
            KitWindow? window = _wpfSettings;
            _wpfSettings = null;
            if (window == null) return;
            try { window.Close(); }
            catch { }
        }

        private void OnSettingsCommit(string area)
        {
            switch (area)
            {
                case SettingsAreas.Cursor:
                    // Let CommitPipeline finish ReadValue and paint the ticked box before opening the modal notice.
                    if (_config.EnableCursorChange && !_config.CursorNoticeShown && _wpfSettings is { IsVisible: true } settingsWindow)
                    {
                        if (!_cursorNoticePending && !_cursorNoticeOpen)
                        {
                            _cursorNoticePending = true;
                            _ = settingsWindow.Dispatcher.BeginInvoke(new Action(() =>
                            {
                                _cursorNoticePending = false;
                                if (_disposed || _cursorNoticeOpen || !_config.EnableCursorChange) return;
                                if (!settingsWindow.IsVisible)
                                {
                                    _config.EnableCursorChange = false;
                                    return;
                                }
                                if (!_cursorItem.Checked) _cursorItem.Checked = true;
                            }), DispatcherPriority.Background);
                        }
                        break;
                    }
                    _cursorItem.Checked = _config.EnableCursorChange;
                    break;
                case SettingsAreas.Caret:
                    _caretItem.Checked = _config.EnableCaretOverlay;
                    break;
                case SettingsAreas.Dot:
                    _dotModeItem.Checked = _config.CaretDotMode;
                    break;
                case SettingsAreas.MarkerSize:
                    _config.Save();
                    _caretOverlay.SetBaseSize(_config.CursorSize);
                    _layoutCursor.SetBaseSize(_config.CursorSize);
                    break;
                case SettingsAreas.LanguageSwitch:
                    _langSwitchItem.Checked = _config.EnableLanguageSwitch;
                    break;
                case SettingsAreas.CapsAfter:
                    _capsAfterItem.Checked = _config.FlipCapsLockAfter;
                    break;
                case SettingsAreas.ConvertSymbols:
                case SettingsAreas.LastWordFallback:
                case SettingsAreas.ExternalCommands:
                case SettingsAreas.SettingsBackup:
                case SettingsAreas.Theme:
                case SettingsAreas.UiProfile:
                case SettingsAreas.SystemState:
                    _config.Save();
                    // Refresh open settings pages so Restore buttons enable immediately once a backup is recorded.
                    _ = _wpfSettings?.Dispatcher.BeginInvoke(new Action(RefreshSettingsState), DispatcherPriority.Background);
                    break;
                case SettingsAreas.HistoryDirectPaste:
                    _config.Save();
                    _clipboardHistorySearchWindow?.RefreshDirectPasteMode();
                    break;
                case SettingsAreas.Conversions:
                    OnConversionProfilesChanged();
                    break;
                case SettingsAreas.TextMenu:
                    OnContextMenuChanged();
                    break;
                case SettingsAreas.Symbols:
                    OnSymbolsChanged();
                    break;
                case SettingsAreas.Translate:
                    int directions = _config.TranslateProfiles.Count;
                    OnTranslationChanged();
                    // The first enable seeds a starter row; the open page rebuilds its rows only on a refresh.
                    // Posted, so the commit that brought us here finishes reading the ticked box first.
                    if (_config.TranslateProfiles.Count != directions)
                        _ = _wpfSettings?.Dispatcher.BeginInvoke(new Action(RefreshSettingsState), DispatcherPriority.Background);
                    break;
                case SettingsAreas.QuickNotes:
                    OnQuickNotesChanged();
                    break;
                case SettingsAreas.Graphics:
                    OnGraphicsChanged();
                    break;
                case SettingsAreas.TrafficLight:
                    OnTrafficLightChanged();
                    break;
                case SettingsAreas.ExchangeClipboard:
                    OnExchangeClipboardChanged();
                    break;
                case SettingsAreas.Scheduled:
                    OnScheduledChanged();
                    break;
            }
        }

        private void ShowKeepAwakeCustomDialog()
        {
            if (Modern.Ui.KeepAwakeTimerDialogSpec.Show(IntPtr.Zero, _config.UiLanguage, out int minutes, out bool keepScreen))
                BeginKeepAwakeSession(system: true, screen: keepScreen, minutes: minutes);
        }

        private void OnSettingsRequest(string area, object? value)
        {
            switch (area)
            {
                case SettingsAreas.Autostart:
                    if (value is bool auto) SetAutostartFromSettings(auto);
                    RefreshSettingsState();
                    break;
                case SettingsAreas.KeepAwake:
                    if (value is bool awake) _keepAwakeItem.Checked = awake;
                    break;
                case SettingsAreas.KeepScreen:
                    if (value is bool screen) _keepScreenItem.Checked = screen;
                    break;
                case SettingsAreas.KeepAwakeTimerStart:
                    if (value is ValueTuple<int, bool> timed)
                        BeginKeepAwakeSession(system: true, screen: timed.Item2, minutes: timed.Item1);
                    break;
                case SettingsAreas.KeepAwakeTimerStop:
                    CancelKeepAwakeSession();
                    break;
                case SettingsAreas.UiLanguage:
                    if (value is string lang && !string.IsNullOrEmpty(lang)) SetUiLanguage(lang);
                    break;
                case SettingsAreas.Transfer:
                    if (value is string op) TransferSettings(op);
                    break;
                case SettingsAreas.CaseEnabled:
                    if (value is bool caseOn) SetCaseHotkeyEnabled(caseOn);
                    RefreshSettingsState();
                    break;
                case SettingsAreas.CaseHotkeyEdit:
                    OnSetCaseHotkey(value as string);
                    break;
                case SettingsAreas.TextMenuHotkeyEdit:
                    OnSetTextMenuHotkey(value as string);
                    break;
                case SettingsAreas.SymbolsHotkeyEdit:
                    OnSetSymbolsHotkey(value as string);
                    break;
                case SettingsAreas.SymbolsOpen:
                    ToggleSymbols();
                    break;
                case SettingsAreas.HistoryEnabled:
                    if (value is bool histOn) _historyEnabledItem.Checked = histOn;
                    RefreshSettingsState();
                    break;
                case SettingsAreas.HistoryPaused:
                    if (value is bool histPaused) _historyPauseItem.Checked = histPaused;
                    break;
                case SettingsAreas.HistoryStartup:
                    if (value is bool histStartup) SetHistoryStartup(histStartup);
                    break;
                case SettingsAreas.HistoryOpacity:
                    if (value is int opacity) SetHistoryOpacity(opacity);
                    break;
                case SettingsAreas.HistoryHotkeyEnabled:
                    if (value is bool histKeyOn) SetHistoryHotkeyEnabled(histKeyOn);
                    RefreshSettingsState();
                    break;
                case SettingsAreas.HistoryHotkeyEdit:
                    OnSetHistoryHotkey(value as string);
                    break;
                case SettingsAreas.HistorySearch:
                    ShowHistorySearch();
                    break;
                case SettingsAreas.HistoryClear:
                    _clipboardHistory.Clear();
                    break;
                case SettingsAreas.ExchangeFile:
                    if (value is bool isImport) RunExchange(SettingsOwner(), isImport);
                    break;
                case SettingsAreas.QuickNotesHotkeyEdit:
                    OnSetQuickNotesHotkey(value as string);
                    break;
                case SettingsAreas.QuickNotesOpen:
                    ShowQuickNotes(startNew: false);
                    break;
                case SettingsAreas.QuickNotesClear:
                    ClearQuickNotes();
                    break;
                case SettingsAreas.QuickNotesSyncNow:
                    StartNotesSync();
                    break;
                case SettingsAreas.TranslateBackgroundNotice:
                    if (value is string noticeText && noticeText.Length > 0) ShowInfoBalloon(6000, noticeText);
                    break;
                case SettingsAreas.ScreenshotHotkeyEdit:
                    OnSetScreenshotHotkey(value as string);
                    break;
                case SettingsAreas.ScreenshotFullHotkeyEdit:
                    OnSetScreenshotFullHotkey(value as string);
                    break;
                case SettingsAreas.ScreenshotAnnotateAreaHotkeyEdit:
                    OnSetScreenshotAnnotateAreaHotkey(value as string);
                    break;
                case SettingsAreas.ScreenshotFullAnnotateHotkeyEdit:
                    OnSetScreenshotFullAnnotateHotkey(value as string);
                    break;
                case SettingsAreas.ScreenshotFolderHotkeyEdit:
                    OnSetScreenshotFolderHotkey(value as string);
                    break;
                case SettingsAreas.ScreenshotFolderOpen:
                    OpenScreenshotFolder();
                    break;
                case SettingsAreas.ScreenshotCaptureRegion:
                    StartRegionCaptureDeferred();
                    break;
                case SettingsAreas.ScreenshotCaptureFull:
                    StartFullCaptureDeferred();
                    break;
                case SettingsAreas.ScreenshotAnnotateRegion:
                    StartRegionCaptureDeferred(annotate: true);
                    break;
                case SettingsAreas.ScreenshotAnnotateFull:
                    StartFullCaptureDeferred(annotate: true);
                    break;
                case SettingsAreas.LauncherEnabled:
                    if (value is bool launcherOn) SetLauncherEnabled(launcherOn);
                    RefreshSettingsState();
                    break;
                case SettingsAreas.LauncherScenarios:
                    RefreshLauncherSurfaces();
                    _backup?.NotifyChanged();
                    break;
                case SettingsAreas.TrafficLightHotkeyEdit:
                    OnSetTrafficLightHotkey(value as string);
                    break;
                case SettingsAreas.TrafficLightTargets:
                    OnTrafficLightTargetsChanged();
                    break;
                case SettingsAreas.TrafficLightResult:
                    ShowTrafficLightResult();
                    break;
                case SettingsAreas.ScheduledHotkeyEdit:
                    OnSetScheduledHotkey(value as string);
                    break;
                case SettingsAreas.ScheduledServiceState:
                    RefreshSettingsState();
                    break;
                case SettingsAreas.ScheduledManagerOpen:
                    ShowScheduledManager();
                    break;
                case SettingsAreas.ScheduledJournalOpen:
                    ShowScheduledJournal();
                    break;
                case SettingsAreas.ScheduledRemoteOpen:
                    ShowScheduledRemote();
                    break;
                case SettingsAreas.TrafficLightOpen:
                    ShowTrafficLight(takeFocus: true);
                    break;
                case SettingsAreas.TrafficLightCheckAll:
                    _trafficScheduler?.RequestAll();
                    break;
                case SettingsAreas.TrafficLightHistory:
                    if (value is string historyAction) OnTrafficLightHistoryRequested(historyAction);
                    break;
                case SettingsAreas.ExchangeSendHotkeyEdit:
                    OnSetExchangeSendHotkey(value as string);
                    break;
                case SettingsAreas.ExchangeGetHotkeyEdit:
                    OnSetExchangeGetHotkey(value as string);
                    break;
                case SettingsAreas.ExchangeFolderOpen:
                    break;
                case SettingsAreas.SettingsStandard:
                    if (value is ValueTuple<ExchangeAccountEntry, bool, IReadOnlyList<string>> std)
                        RunSettingsStandard(std.Item1, std.Item2, std.Item3);
                    break;
                case SettingsAreas.RemoteCommandsListen:
                    if (value is bool listen) SetRemoteListening(listen, fromSettings: true);
                    RefreshSettingsState();
                    break;
                case SettingsAreas.RemoteAccessMode:
                    if (value is string mode) SetRemoteAccessMode(mode);
                    RefreshSettingsState();
                    break;
                case SettingsAreas.ExchangeAccountSignedIn:
                    if (value is ExchangeAccountEntry signedIn) OnExchangeAccountSignedIn(signedIn);
                    RefreshSettingsState();
                    break;
                case SettingsAreas.ExternalControlOpen:
                    ShowExternalControl();
                    break;
                case SettingsAreas.HotkeysEnabled:
                    if (value is bool hotkeysOn) SetHotkeysEnabled(hotkeysOn);
                    RefreshSettingsState();
                    break;
                case SettingsAreas.DeferRdp:
                    if (value is bool deferRdp) SetDeferToRemoteDesktop(deferRdp);
                    RefreshSettingsState();
                    break;
                case SettingsAreas.ChordsEdited:
                    OnChordsEdited();
                    break;
                case SettingsAreas.Welcome:
                    Defer(ShowWelcome);
                    break;
                case SettingsAreas.DiagnoseCaret:
                    OnDiagnoseCaret(null, EventArgs.Empty);
                    break;
            }
        }

        private object? OnSettingsQuery(string area, object? argument)
        {
            switch (area)
            {
                case SettingsAreas.HistoryCount:
                    return _clipboardHistory.Entries.Count;
                case SettingsAreas.QuickNotesCount:
                    return _quickNotes?.Notes.Count ?? 0;
                case SettingsAreas.QuickNotesExport:
                    if (argument is ValueTuple<string, bool> args)
                        return ExportQuickNotes(args.Item1, args.Item2);
                    return null;
                case SettingsAreas.QuickNotesSyncStatus:
                    return NotesSyncStatusText();
                case SettingsAreas.LauncherStore:
                    return _launcherStore;
                case SettingsAreas.TrafficLightSnapshot:
                    return _trafficEngine?.Snapshot() ?? new List<TrafficLightTile>();
                case SettingsAreas.TrafficLightCheck:
                    return (Func<TrafficLightTarget, CancellationToken, Task<ProbeOutcome>>)((target, ct) =>
                        TrafficLightQuickCheck.RunAsync(target, TrafficLightProbeSet.CreateDefault(), ct));
                default:
                    return null;
            }
        }
    }
}
#endif
