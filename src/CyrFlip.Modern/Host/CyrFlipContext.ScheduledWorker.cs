#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CyrFlip.Modern.Host;
using Sza.ScheduledKit;

namespace CyrFlip
{
    // CYRFLP-0253: the scheduled-operations worker of the x64 tray process (SCHEDULED-OPERATIONS 0.2). The engine,
    // the election, run requests and the store are the library's; this file owns only the lifetime: one session per
    // enabled lifetime, created and started on the UI thread, detached on the UI thread at exit, at session end and
    // when the switch goes off. Off means no session object at all - no store read, no election handle, no thread or
    // timer (C15). The x86 edition compiles none of this: its partial methods vanish.
    internal sealed partial class CyrFlipContext
    {
        private ScheduledKitSession? _scheduledSession;
        private bool _scheduledHostInstalled;
        private volatile int _scheduledTrayState;
        private ExchangeCommandListener? _scheduledRemoteListener;
        private CyrFlipScheduledRemoteResponder? _scheduledRemoteResponder;
        private CyrFlipScheduledRemoteSender? _scheduledRemoteSender;
        private readonly object _scheduledRemoteGate = new object();
        private readonly Dictionary<string, ScheduledRemoteDispatcher> _scheduledDispatchers =
            new Dictionary<string, ScheduledRemoteDispatcher>(StringComparer.Ordinal);
        private CancellationTokenSource? _scheduledRemoteCts;

        /// <summary>The live controls later surfaces consume (tray item, manager window, command verbs).</summary>
        internal ScheduledWorkerControls ScheduledWorker => new ScheduledWorkerControls(this);

        partial void StartScheduledWorkerAtLaunch()
        {
            ApplyScheduledWorker();
            RefreshScheduledChord();
        }

        /// <summary>Follows <c>ScheduledWorkerEnabled</c>: starts a fresh session when it is on and none runs, stops the
        /// running one when it is off. A disposed session cannot restart, so turning it on again makes a new one.</summary>
        internal void ApplyScheduledWorker()
        {
            if (_disposed) return;
            if (!_config.ScheduledWorkerEnabled)
            {
                StopScheduledWorkerCore("switched off");
                return;
            }
            if (_scheduledSession != null) return;
            EnsureScheduledHost();
            ScheduledKitSession? session = null;
            try
            {
                if (!PackageInfo.IsPackaged)
                    ScheduledServiceRegistration.RefreshImage(CyrFlipScheduledHost.ProductId);
                session = new ScheduledKitSession();
                if (!session.Start())
                {
                    session.Dispose();
                    return;
                }
                BindScheduledFeatureSwitch(session);
                _scheduledSession = session;
                KitBootstrap.SetScheduledJournalProvider(() => session.JournalWindow());
                LogScheduled("worker started; hosting=" + session.IsHosting + " host=" + session.HostProduct);
            }
            catch (Exception ex)
            {
                try { session?.Dispose(); } catch { }
                // Logged only: the surface that tells the person comes with the manager window (CYRFLP-0251 plan).
                LogScheduled("worker failed to start: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        /// <summary>CYRFLP-0378: the library switches its own flag off when the list empties, so the manager window
        /// showed CyrFlip's running worker as off. An empty list reads as on unless the person unticked it in this
        /// session; a list with operations keeps reading the library's flag.</summary>
        private static void BindScheduledFeatureSwitch(ScheduledKitSession session)
        {
            bool unticked = false;
            session.ReadFeatureEnabled = () =>
            {
                if (session.FeatureEnabled) return true;
                if (unticked) return false;
                ScheduledListAnswer list = session.ReadScheduleList();
                return list.Succeeded && list.Operations.Count == 0;
            };
            session.WriteFeatureEnabled = value =>
            {
                unticked = !value;
                session.FeatureEnabled = value;
            };
        }

        partial void StopScheduledWorker() =>StopScheduledWorkerCore("exit");

        partial void ConfigureScheduledStop(SessionEndSequence sequence)
        {
            sequence.PrepareScheduledStop = () => PrepareScheduledStop("session end");
        }

        private void StopScheduledWorkerCore(string reason)
        {
            Action stop = PrepareScheduledStop(reason);
            stop();
        }

        private Action PrepareScheduledStop(string reason)
        {
            ScheduledKitSession? session = _scheduledSession;
            if (session == null) return CancelScheduledRemoteWork;
            _scheduledSession = null;
            KitBootstrap.SetScheduledJournalProvider(null);
            // The windows read the live session (CYRFLP-0254): they close before it is disposed.
            CloseScheduledWindows();
            return () =>
            {
                CancelScheduledRemoteWork();
                DisposeScheduledSession(session, reason);
            };
        }

        // The kit drains run and journal writes before releasing the election handle.
        private void DisposeScheduledSession(ScheduledKitSession session, string reason)
        {
            try
            {
                session.Dispose();
                LogScheduled("worker stopped (" + reason + ")");
            }
            catch (Exception ex)
            {
                LogScheduled("worker stop failed (" + reason + "): " + ex.GetType().Name + ": " + ex.Message);
            }
            _scheduledTrayState = (int)ScheduledTrayState.Idle;
        }

        private void EnsureScheduledHost()
        {
            if (_scheduledHostInstalled) return;
            ScheduledKitHost.Install(new CyrFlipScheduledHost(
                () => _config.ScheduledWorkerEnabled,
                () => _config.UiLanguage,
                state => _scheduledTrayState = (int)state,
                text => _ui?.Post(_ => ShowWarningBalloon(5000, text), null)), CyrFlipScheduledHost.ProductId);
            _scheduledHostInstalled = true;
        }

        partial void OnRemoteListenerChanged(ExchangeCommandListener? listener)
        {
            if (ReferenceEquals(_scheduledRemoteListener, listener)) return;
            if (_scheduledRemoteListener != null)
            {
                _scheduledRemoteListener.ScheduleRequestArrived -= OnScheduledRequestArrived;
                _scheduledRemoteListener.ScheduleResultArrived -= OnScheduledResultArrived;
            }
            _scheduledRemoteListener = listener;
            if (listener != null)
            {
                listener.ScheduleRequestArrived += OnScheduledRequestArrived;
                listener.ScheduleResultArrived += OnScheduledResultArrived;
            }
        }

        private void OnScheduledResultArrived(string entryId, string clearFrom, string requestId, string boxJson, string clearReason)
        {
            try
            {
                _scheduledRemoteSender?.HandleResult(entryId, clearFrom, requestId, boxJson, clearReason);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                LogScheduled("schedule-result route fault: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        private CyrFlipScheduledRemoteSender EnsureScheduledRemoteSender()
        {
            if (_scheduledRemoteSender != null) return _scheduledRemoteSender;
            var sender = new CyrFlipScheduledRemoteSender(
                findTarget: targetDeviceId =>
                {
                    ExchangeCommandListener? listener = _scheduledRemoteListener;
                    if (listener == null) return null;
                    foreach (ExchangeAccountEntry entry in _config.ExchangeClipboardAccounts)
                    {
                        ExchangePeer? peer = listener.Peers(entry.Id).FirstOrDefault(p => p.DeviceId == targetDeviceId);
                        if (peer != null) return (entry, peer);
                    }
                    return null;
                },
                loadDeviceKey: ExchangeClipboardService.LoadDeviceKey,
                sendFrame: (entryId, frame) => _scheduledRemoteListener?.SendControllerFrame(entryId, frame) == true,
                log: LogScheduled,
                isPersonalMode: () => _config.IsPersonalMode,
                isVerifiedCircleMember: (entryId, deviceId) => _scheduledRemoteListener?.IsVerifiedCircleMember(entryId, deviceId) == true);
            _scheduledRemoteSender = sender;
            return sender;
        }

        private IReadOnlyList<ScheduledRemoteDevice> ScheduledRemoteDevices(out string ownDeviceId, out bool connected)
        {
            ExchangeCommandListener? listener = _scheduledRemoteListener;
            ownDeviceId = _config.ExchangeClipboardAccounts.FirstOrDefault(e => !string.IsNullOrEmpty(e.DeviceId))?.DeviceId ?? "";
            if (listener == null)
            {
                connected = false;
                return Array.Empty<ScheduledRemoteDevice>();
            }
            Dictionary<string, RemoteStreamState> states = listener.States();
            connected = states.Values.Any(s => s == RemoteStreamState.Online);
            return CyrFlipScheduledRemoteSender.ListDevices(
                _config.ExchangeClipboardAccounts,
                listener.Peers,
                _config.IsPersonalMode,
                entryId => listener.CircleVerifiedPeers(entryId).Select(p => p.DeviceId).ToList());
        }

        private void OnScheduledRequestArrived(string entryId, string clearFrom, string requestId, string boxJson)
        {
            // C15: when the scheduled worker is off, ignore incoming schedule requests and open no store.
            if (!_config.ScheduledWorkerEnabled || _disposed) return;
            CyrFlipScheduledRemoteResponder responder = EnsureScheduledRemoteResponder();
            CancellationToken ct;
            lock (_scheduledRemoteGate)
            {
                if (_scheduledRemoteCts == null || _scheduledRemoteCts.IsCancellationRequested)
                    _scheduledRemoteCts = new CancellationTokenSource();
                ct = _scheduledRemoteCts.Token;
            }
            _ = Task.Run(async () =>
            {
                try
                {
                    await responder.HandleRequestAsync(entryId, clearFrom, requestId, boxJson, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    LogScheduled("schedule-request fault: " + ex.GetType().Name + ": " + ex.Message);
                }
            });
        }

        private CyrFlipScheduledRemoteResponder EnsureScheduledRemoteResponder()
        {
            if (_scheduledRemoteResponder != null) return _scheduledRemoteResponder;
            var responder = new CyrFlipScheduledRemoteResponder(
                isEnabled: () => _config.ScheduledWorkerEnabled && !_disposed,
                getConsent: () => CyrFlipScheduledRemoteResponder.ParseConsent(_config.ScheduledRemoteConsent),
                getDispatcher: GetOrCreateScheduledDispatcher,
                findEntry: entryId => _config.ExchangeClipboardAccounts.FirstOrDefault(e => e.Id == entryId),
                loadDeviceKey: ExchangeClipboardService.LoadDeviceKey,
                senderNameOf: (entryId, deviceId) =>
                {
                    ExchangeCommandListener? listener = _scheduledRemoteListener;
                    if (listener == null) return deviceId;
                    ExchangePeer? peer = listener.Peers(entryId).FirstOrDefault(p => p.DeviceId == deviceId);
                    return peer != null && !string.IsNullOrWhiteSpace(peer.Name) ? peer.Name : deviceId;
                },
                sendFrame: (entryId, frame) => _scheduledRemoteListener?.SendControllerFrame(entryId, frame) == true,
                log: LogScheduled,
                isPersonalMode: () => _config.IsPersonalMode,
                isVerifiedCircleMember: (entryId, deviceId) => _scheduledRemoteListener?.IsVerifiedCircleMember(entryId, deviceId) == true,
                isRetainedPeer: (entryId, deviceId) =>
                {
                    ExchangeAccountEntry? entry = _config.ExchangeClipboardAccounts.FirstOrDefault(e => e.Id == entryId);
                    if (entry == null) return false;
                    ExchangePeer? peer = _scheduledRemoteListener?.Peers(entryId).FirstOrDefault(p => string.Equals(p.DeviceId, deviceId, StringComparison.Ordinal));
                    ExchangeCircleSecret? cState = ExchangeCircleSecrets.Current.Load(entryId);
                    return ExchangePersonalMode.IsRetainedPeer(entry, deviceId, peer?.Kem, peer?.CircleCapable == true, cState?.EvictedDeviceIds);
                });
            _scheduledRemoteResponder = responder;
            return responder;
        }

        private ScheduledRemoteDispatcher? GetOrCreateScheduledDispatcher(ExchangeAccountEntry entry)
        {
            ScheduledKitSession? session = _scheduledSession;
            if (session == null || !_config.ScheduledWorkerEnabled || string.IsNullOrEmpty(entry.DeviceId))
                return null;
            lock (_scheduledRemoteGate)
            {
                if (_scheduledDispatchers.TryGetValue(entry.Id, out ScheduledRemoteDispatcher? existing))
                    return existing;
                var prompt = new CyrFlipScheduledRemoteResponder.ConsentPromptAdapter(
                    () => CyrFlipScheduledRemoteResponder.ParseConsent(_config.ScheduledRemoteConsent),
                    (req, ct) => AskScheduledConsentAsync(req.RequesterDeviceName, req.Verb, req.OperationName, req.TimeoutSeconds, ct));
                ScheduledRemoteDispatcher dispatcher = session.CreateRemoteDispatcher(
                    entry.DeviceId,
                    prompt,
                    CyrFlipScheduledRemoteResponder.EmptyPlaces);
                dispatcher.ConsentTimeout = TimeSpan.FromSeconds(CyrFlipScheduledRemoteResponder.ConsentTimeoutSeconds);
                _scheduledDispatchers[entry.Id] = dispatcher;
                return dispatcher;
            }
        }

        private void CancelScheduledRemoteWork()
        {
            CancellationTokenSource? cts;
            CyrFlipScheduledRemoteSender? sender;
            lock (_scheduledRemoteGate)
            {
                cts = _scheduledRemoteCts;
                _scheduledRemoteCts = null;
                _scheduledDispatchers.Clear();
                sender = _scheduledRemoteSender;
                _scheduledRemoteSender = null;
            }
            if (sender != null)
            {
                try { sender.Dispose(); } catch { }
            }
            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
                try { cts.Dispose(); } catch { }
            }
        }

        private static void LogScheduled(string line)
        {
            try
            {
                DiagnosticLog.Append(DiagnosticLog.Path(CyrFlipScheduledHost.LogFileName),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + line);
            }
            catch { /* logging never takes the tray process down */ }
        }

        /// <summary>One view over the running session for the surfaces of CYRFLP-0251's later steps. Every member
        /// answers the dormant state when the worker is off; call them on the UI thread.</summary>
        internal readonly struct ScheduledWorkerControls
        {
            private readonly CyrFlipContext _owner;
            internal ScheduledWorkerControls(CyrFlipContext owner) => _owner = owner;

            private ScheduledKitSession? Session => _owner._scheduledSession;

            internal bool IsRunning => Session?.IsStarted == true;
            internal bool IsHosting => Session?.IsHosting == true;
            internal string HostProduct => Session?.HostProduct ?? "";
            internal bool Paused => Session?.Paused == true;
            internal ScheduledTrayState TrayState => (ScheduledTrayState)_owner._scheduledTrayState;
            internal bool TrySetPaused(bool value) => Session?.TrySetPaused(value) == true;
            internal TriggerOutcome RunNow(string operationId) => Session?.RunNow(operationId) ?? TriggerOutcome.NothingToRun;
            internal TriggerOutcome RunAllNow() => Session?.RunAllNow() ?? TriggerOutcome.NothingToRun;
        }
    }
}
#endif
