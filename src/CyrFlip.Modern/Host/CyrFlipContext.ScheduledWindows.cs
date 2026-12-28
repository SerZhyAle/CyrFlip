#if !NETFRAMEWORK
using System;
using System.Windows.Forms;
using CyrFlip.Modern.Host;
using Sza.ScheduledKit;
using Sza.UiKit.Model;
using Sza.UiKit.Shell;

namespace CyrFlip
{
    // CYRFLP-0254: CyrFlip's ways into the scheduled-operations windows. The manager window (list, state, enable,
    // pause, run now, run all, import/export), the history window (Journal), the operation editor and every dialog it
    // opens are the shared library's own (Sza.ScheduledKit): the session hands out the very WindowSpecs FMS_Win opens,
    // so CyrFlip draws none of them and they stay 1:1. This file owns only the entry points - the tray items, the
    // settings rows, the assignable chord - and the window lifetime: one window of each kind, brought forward when it
    // is already open, closed when the worker stops. Nothing here is live while ScheduledWorkerEnabled is off.
    internal sealed partial class CyrFlipContext
    {
        private KitWindow? _scheduledManagerWindow;
        private KitWindow? _scheduledJournalWindow;
        private Hotkey _scheduledHotkey;
        private bool _scheduledChordWired;

        /// <summary>The tray items show while the worker runs; the chord follows the same switch.</summary>
        private bool ScheduledWindowsOffered => _config.ScheduledWorkerEnabled && _scheduledSession != null;

        private bool ScheduledChordLive => ChordBinding.ScheduledLive(_config) && Hotkey.TryParse(_config.ScheduledManagerHotkey, out _);

        private void WireScheduledChord()
        {
            if (_scheduledChordWired) return;
            _scheduledChordWired = true;
            _hook.ScheduledHotkeyPressed += (_, _) => _ui?.Post(_ => ShowScheduledManager(), null);
        }

        /// <summary>Hands the hook the chord and its live state again (start, chord edit, switch, reset).</summary>
        partial void RefreshScheduledChord()
        {
            WireScheduledChord();
            _scheduledHotkey = Hotkey.TryParse(_config.ScheduledManagerHotkey, out Hotkey chord) ? chord : default;
            _hook.UpdateScheduledHotkey(_scheduledHotkey);
            // The master switch gates the hook as a whole; this flag is the module and the chord's own switch.
            _hook.UpdateScheduledEnabled(ScheduledChordLive);
        }

        internal void ShowScheduledManager()
            => ShowScheduledWindow(ref _scheduledManagerWindow, session => session.ManagerWindow());

        private AppCommandResponse OpenScheduleFromCommand(AppCommandInvocation invocation, string workingDir)
        {
            string? rawFolder = invocation.Option("folder");
            string? folder = AppCommandsSchedule.ResolveOpenFolder(rawFolder, workingDir);
            if (rawFolder != null && string.IsNullOrEmpty(folder))
                return AppCommandsSchedule.BadValue("--folder", T);

            ApplyScheduledWorker();
            ShowScheduledManager();
            if (_scheduledManagerWindow == null || _scheduledSession == null)
                return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                    T("The scheduled operations window could not be opened. The details are in the log."));

            var data = new System.Collections.Generic.Dictionary<string, object> { ["opened"] = true };
            if (folder != null) data["folder"] = folder;
            AppCommandResponse response = AppCommandResponse.Done(T("Opened."), data);
            if (folder != null)
            {
                ScheduledKitSession session = _scheduledSession;
                KitWindow manager = _scheduledManagerWindow;
                // EditNewOperationAsync opens a modal dialog before its first await; posting it after the IPC
                // answer keeps the command reply from waiting until the dialog closes.
                response.AfterSent = () =>
                {
                    if (_disposed) return;
                    _ui?.Post(_ => _ = OpenScheduledNewOperationAsync(session, manager, folder), null);
                };
            }
            return response;
        }

        private async System.Threading.Tasks.Task OpenScheduledNewOperationAsync(
            ScheduledKitSession session, KitWindow manager, string folder)
        {
            if (_disposed || !_config.ScheduledWorkerEnabled
                || !ReferenceEquals(_scheduledSession, session)
                || !ReferenceEquals(_scheduledManagerWindow, manager))
                return;
            try
            {
                await session.EditNewOperationAsync(manager.Session, folder);
            }
            catch (Exception ex)
            {
                LogScheduled("new operation dialog failed: " + ex.GetType().Name + ": " + ex.Message);
                if (!_disposed)
                    ShowWarningBalloon(5000, T("The scheduled operations window could not be opened. The details are in the log."));
            }
        }

        internal void ShowScheduledJournal()
            => ShowScheduledWindow(ref _scheduledJournalWindow, session => session.JournalWindow());

        internal void ShowScheduledRemote()
        {
            if (_disposed) return;
            if (!_config.ScheduledWorkerEnabled)
            {
                ShowWarningBalloon(5000, T("Scheduled operations are off. Turn them on in Settings, on the Quick launch page."));
                return;
            }

            Sza.UiKit.Model.IPageSession? pageSession = _wpfSettings?.Session;
            if (pageSession == null) return;

            var devices = ScheduledRemoteDevices(out string ownDeviceId, out bool connected);
            CyrFlipScheduledRemoteSender sender = EnsureScheduledRemoteSender();
            _ = OpenScheduledRemoteAsync(pageSession, ownDeviceId, devices, sender, connected);
        }

        private async System.Threading.Tasks.Task OpenScheduledRemoteAsync(
            Sza.UiKit.Model.IPageSession pageSession,
            string ownDeviceId,
            System.Collections.Generic.IReadOnlyList<ScheduledRemoteDevice> devices,
            IScheduledRemotePayloadSender sender,
            bool connected)
        {
            try
            {
                await ScheduledRemoteSchedule.OpenAsync(pageSession, ownDeviceId, devices, sender, connected);
            }
            catch (Exception ex)
            {
                LogScheduled("remote schedule dialog failed: " + ex.GetType().Name + ": " + ex.Message);
                ShowWarningBalloon(5000, T("The scheduled operations window could not be opened. The details are in the log."));
            }
        }

        private void ShowScheduledWindow(ref KitWindow? slot, Func<ScheduledKitSession, WindowSpec> spec)
        {
            if (_disposed) return;
            ScheduledKitSession? session = _scheduledSession;
            if (!_config.ScheduledWorkerEnabled || session == null)
            {
                // A shortcut or a stale menu can outlive the switch: say so instead of doing nothing.
                ShowWarningBalloon(5000, T("Scheduled operations are off. Turn them on in Settings, on the Quick launch page."));
                return;
            }

            KitWindow? open = slot;
            if (open != null)
            {
                if (TryActivateScheduledWindow(open)) return;
                slot = null; // closed underneath us - open a fresh one
            }

            try
            {
                CyrFlipKitHost host = KitBootstrap.Ensure(_config);
                WindowSpec windowSpec = spec(session);
                // The Manager header History button opens scheduled-history through KitApp.OpenWindow, so a window
                // already open from there may not be cached in our field yet (CYRFLP-0440).
                KitWindow? registered = FindOpenKitWindow(windowSpec.Id);
                if (registered != null && TryActivateScheduledWindow(registered))
                {
                    slot = registered;
                    return;
                }

                var window = new KitWindow(windowSpec, host);
                host.EnableModelessKeyboard(window);
                CyrFlip.Modern.Host.WorkAreaFit.Attach(window);
                slot = window;
                if (ReferenceEquals(slot, _scheduledManagerWindow))
                    window.Closed += (_, _) => { if (ReferenceEquals(_scheduledManagerWindow, window)) _scheduledManagerWindow = null; };
                else
                    window.Closed += (_, _) => { if (ReferenceEquals(_scheduledJournalWindow, window)) _scheduledJournalWindow = null; };
                window.Show();
                window.Activate();
            }
            catch (Exception ex)
            {
                slot = null;
                LogScheduled("window failed to open: " + ex.GetType().Name + ": " + ex.Message);
                ShowWarningBalloon(5000, T("The scheduled operations window could not be opened. The details are in the log."));
            }
        }

        private static bool TryActivateScheduledWindow(KitWindow window)
        {
            try
            {
                if (window.WindowState == System.Windows.WindowState.Minimized)
                    window.WindowState = System.Windows.WindowState.Normal;
                if (!window.IsVisible) window.Show();
                window.Activate();
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        private static KitWindow? FindOpenKitWindow(string windowId)
        {
            foreach (KitWindow open in KitApp.OpenWindows)
            {
                if (string.Equals(open.Spec?.Id, windowId, StringComparison.Ordinal))
                    return open;
            }
            return null;
        }

        /// <summary>The windows read a live session; once it is disposed they are closed with it.</summary>
        private void CloseScheduledWindows()
        {
            KitWindow? manager = _scheduledManagerWindow, journal = _scheduledJournalWindow;
            _scheduledManagerWindow = null;
            _scheduledJournalWindow = null;
            KitWindow? registeredJournal = FindOpenKitWindow(KitBootstrap.ScheduledHistoryWindowId);
            foreach (KitWindow? window in new[] { manager, journal, ReferenceEquals(registeredJournal, journal) ? null : registeredJournal })
            {
                try { window?.Close(); }
                catch (Exception ex) { LogScheduled("window close failed: " + ex.GetType().Name + ": " + ex.Message); }
            }
        }

        /// <summary>The settings switch or the chord switch changed: start or stop the worker, rebind, redraw.</summary>
        private void OnScheduledChanged()
        {
            _config.Save();
            ApplyScheduledWorker();
            RefreshScheduledChord();
            UpdateTrayTexts();
            RefreshSettingsState();
        }

        private void OnSetScheduledHotkey(string? chord = null)
        {
            if (!TryResolveChord(chord, () => _scheduledHotkey.Display, T("Set the scheduled operations shortcut"), ChordKind.Scheduled, out Hotkey next)) return;

            _config.ScheduledManagerHotkey = next.Display;
            _config.Save();
            RefreshScheduledChord();
            UpdateTrayTexts();
            RefreshSettingsState();
        }
    }
}
#endif
