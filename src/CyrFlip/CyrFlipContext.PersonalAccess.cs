using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CyrFlip
{
    /// <summary>
    /// Personal access circle UI and lifecycle wiring on <see cref="CyrFlipContext"/> (CYRFLP-0604):
    /// single-act Link device screen (<see cref="LinkDeviceWindow"/>), live inviter/joiner QR/file/SAS flows,
    /// same-PC auto-join on startup/reconnect with one quiet <c>Undo</c> notice, same-PC handover server lifetime,
    /// and coalesced quiet device-added notices (<c>notice-device-added</c> / <c>notice-devices-added</c>).
    /// </summary>
    internal sealed partial class CyrFlipContext
    {
        private readonly ExchangeCircleLinkSession _circleLinkSession = new ExchangeCircleLinkSession();
        private readonly ExchangeCircleSasApproverSession _circleSasApprover = new ExchangeCircleSasApproverSession();
        private readonly CircleNoticeCoalescer _circleNoticeCoalescer = new CircleNoticeCoalescer();
        private readonly System.Windows.Forms.Timer _circleNoticeTimer = new System.Windows.Forms.Timer { Interval = 250 };
        private bool _circleNoticeTimerWired;

        private CancellationTokenSource? _personalAccessCts;
        private CircleAutoJoinCoordinator? _autoJoinCoordinator;
        private ExchangeCircleLocalHandoverServer? _localHandoverServer;
        private string _localHandoverEntryId = "";

        private LinkDeviceWindow? _linkWindow;
        private CircleLinkStateMachine? _linkState;
        private ExchangeCircleSasJoinerSession? _activeSasJoiner;
        private string _activeSasJoinerEntryId = "";
        private string _activeSasApproverEntryId = "";
        private string _activeSasApproverSessionId = "";
        private string _activeSasApproverPeerId = "";

        private CircleActionNotice? _samePcJoinedNotice;
        private CircleActionNotice? _deviceAddedNotice;

        private CancellationToken PersonalAccessToken()
        {
            if (_personalAccessCts == null) _personalAccessCts = new CancellationTokenSource();
            return _personalAccessCts.Token;
        }

        private CircleAutoJoinCoordinator AutoJoinCoordinator()
            => _autoJoinCoordinator ??= new CircleAutoJoinCoordinator(new SamePcAutoJoinHost(this));

        private bool HasAnyLinkedCircle()
            => _config.ExchangeClipboardAccounts.Any(e =>
                !e.IsGuest && ExchangeCircleSecrets.Current.Load(e.Id) is ExchangeCircleSecret s && !string.IsNullOrEmpty(s.CircleId));

        private ExchangeAccountEntry? PrimaryCircleAccount()
        {
            ExchangeAccountEntry? linked = _config.ExchangeClipboardAccounts.FirstOrDefault(e =>
                !e.IsGuest && !e.NeedsSignIn && e.DeviceId.Length > 0
                && ExchangeCircleSecrets.Current.Load(e.Id) is ExchangeCircleSecret s && !string.IsNullOrEmpty(s.CircleId));
            if (linked != null) return linked;
            return _config.ExchangeClipboardAccounts.FirstOrDefault(e =>
                !e.IsGuest && !e.NeedsSignIn && e.DeviceId.Length > 0 && e.CircleCapable
                && (e.Features.Count == 0 || (e.ServerHas(ExchangeWire.FeatureSealed) && e.ServerHas(ExchangeWire.FeatureCircle))));
        }

        // ---- Startup / reconnect same-PC auto-join ----

        private void TryStartSamePcAutoJoinOnLaunch()
        {
            if (_disposed || HasAnyLinkedCircle()) return;
            TriggerSamePcAutoJoin();
        }

        private void TriggerSamePcAutoJoin()
        {
            if (_disposed || HasAnyLinkedCircle()) return;
            CancellationToken ct = PersonalAccessToken();
            _ = Task.Run(async () =>
            {
                try
                {
                    CircleAutoJoinResult result = await AutoJoinCoordinator().TryAutoJoinAsync(ct).ConfigureAwait(false);
                    if (result.Status == CircleAutoJoinStatus.Joined && !string.IsNullOrEmpty(result.EntryId))
                        PostUi(() => ShowSamePcJoinedNotice(result.EntryId));
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    RemoteCommandsLog.Fault("same-pc-auto-join", ex);
                }
            });
        }

        private void ShowSamePcJoinedNotice(string entryId)
        {
            if (_disposed) return;
            _samePcJoinedNotice?.Dispose();
            string message = Localization.Format(T, "{0} on this device joined your devices.", "CyrFlip");
            var notice = new CircleActionNotice(
                _config.UiLanguage,
                "notice-same-pc-joined",
                message,
                "notice-same-pc-undo",
                T("Undo"),
                () => UndoSamePcAutoJoin(entryId));
            _samePcJoinedNotice = notice;
            notice.Show();
        }

        private void UndoSamePcAutoJoin(string entryId)
        {
            if (_disposed || string.IsNullOrEmpty(entryId)) return;
            CancellationToken ct = PersonalAccessToken();
            _ = Task.Run(async () =>
            {
                try
                {
                    await AutoJoinCoordinator().UndoAsync(entryId, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    RemoteCommandsLog.Fault("same-pc-undo", ex);
                }
            });
        }

        // ---- Same-PC handover server lifecycle ----

        private void EnsureLocalHandoverServer()
        {
            if (_disposed) return;
            if (!_config.EnableExchangeClipboard || !_config.IsPersonalMode)
            {
                StopLocalHandoverServer();
                return;
            }
            ExchangeAccountEntry? linked = _config.ExchangeClipboardAccounts.FirstOrDefault(e =>
                !e.IsGuest && !e.NeedsSignIn && e.DeviceId.Length > 0
                && ExchangeCircleSecrets.Current.Load(e.Id) is ExchangeCircleSecret s && !string.IsNullOrEmpty(s.CircleId));
            if (linked == null)
            {
                StopLocalHandoverServer();
                return;
            }
            if (_localHandoverServer != null && string.Equals(_localHandoverEntryId, linked.Id, StringComparison.Ordinal))
                return;

            StopLocalHandoverServer();
            ExchangeAccountEntry captured = linked;
            var server = new ExchangeCircleLocalHandoverServer(
                captured,
                () => ExchangeClipboardService.LoadDeviceKey(captured),
                ExchangeCircleSecrets.Current,
                () => ExchangeCircleWorkflow.ScopeBytesOf(captured),
                prepareEnrollAsync: ct => PrepareLocalHandoverEnrollAsync(captured, ct),
                log: msg => RemoteCommandsLog.Fault("handover:" + msg, null),
                onSiblingJoined: _ => PostUi(() =>
                {
                    _config.SaveExchangeAccounts();
                    _remoteListener?.Relist();
                }));
            try
            {
                server.Start();
                _localHandoverServer = server;
                _localHandoverEntryId = captured.Id;
            }
            catch (System.IO.IOException)
            {
                // Another linked family program on this PC already owns the handover pipe.
                server.Dispose();
            }
            catch (UnauthorizedAccessException)
            {
                server.Dispose();
            }
        }

        private void StopLocalHandoverServer()
        {
            _localHandoverServer?.Dispose();
            _localHandoverServer = null;
            _localHandoverEntryId = "";
        }

        private async Task<ExchangeCircleLocalEnrollInfo?> PrepareLocalHandoverEnrollAsync(ExchangeAccountEntry entry, CancellationToken ct)
        {
            try
            {
                var client = new ExchangeClient();
                ExchangeOutcome<ExchangeSession> opened = await client.OpenAsync(entry, ct).ConfigureAwait(false);
                if (!opened.Ok || opened.Value == null) return null;
                using ExchangeSession session = opened.Value;
                if (!session.Welcome.SupportsCircle) return null;
                ExchangeOutcome<ExchangePairingCode> pairing = await client.PairingRequestAsync(session, ct).ConfigureAwait(false);
                if (!pairing.Ok || pairing.Value == null || pairing.Value.Code.Length == 0) return null;
                string endpoint = ExchangeCircle.TryNormalizePublicEndpoint(session.Welcome.PublicEndpoint, out string ep)
                    ? ep : entry.Address;
                ExchangeCircle.TryNormalizeLogin(entry.Login, out string login);
                return new ExchangeCircleLocalEnrollInfo(endpoint, entry.PinLeaf, login, pairing.Value.Code);
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                RemoteCommandsLog.Fault("handover-prepare-enroll", ex);
                return null;
            }
        }

        // ---- Single-act Link screen (WINDOW.md 0.29 section 4a) ----

        internal void ShowLinkDeviceWindow()
        {
            if (_disposed) return;
            if (_linkWindow != null && !_linkWindow.IsDisposed)
            {
                if (_linkWindow.WindowState == FormWindowState.Minimized) _linkWindow.WindowState = FormWindowState.Normal;
                _linkWindow.RefreshView();
#if NETFRAMEWORK
                ForegroundActivator.Activate(_linkWindow);
#else
                ForegroundActivator.Activate(_linkWindow.Handle);
#endif
                return;
            }

            bool hasLinked = HasAnyLinkedCircle();
            ExchangeAccountEntry? primary = PrimaryCircleAccount();
            bool serverNeedsUpdate = primary == null && _config.ExchangeClipboardAccounts.Any(e =>
                !e.IsGuest && !e.NeedsSignIn && e.Features.Count > 0
                && (!e.ServerHas(ExchangeWire.FeatureSealed) || !e.ServerHas(ExchangeWire.FeatureCircle)));

            // If unlinked on a circle-capable account that already has an online circle peer, start joiner SAS automatically.
            ExchangePeer? existingCirclePeer = null;
            if (!hasLinked && primary != null)
            {
                IReadOnlyList<ExchangePeer> peers = _remoteListener?.Peers(primary.Id) ?? new List<ExchangePeer>();
                existingCirclePeer = peers.FirstOrDefault(p =>
                    !string.Equals(p.DeviceId, primary.DeviceId, StringComparison.Ordinal)
                    && p.Capable && p.CircleCapable && p.Circle != null && p.Online);
            }

            var state = new CircleLinkStateMachine(
                hasLinkedCircle: hasLinked,
                hasCircleCapableAccount: primary != null && existingCirclePeer == null,
                serverNeedsUpdate: serverNeedsUpdate,
                entryId: primary?.Id ?? "");

            var window = new LinkDeviceWindow(_config.UiLanguage, state);
            window.ConfirmJoinFile = () => OnConfirmJoinFile(state, window);
            window.AnswerIncomingSas = allow => OnAnswerIncomingSas(allow, state, window);
            window.OpenExchangeSettings = () => ShowSettings(SettingsPageKey.ExchangeServer);
            window.FormClosed += (_, _) =>
            {
                if (ReferenceEquals(_linkWindow, window))
                {
                    _linkWindow = null;
                    _linkState = null;
                    _activeSasJoiner = null;
                    _activeSasJoinerEntryId = "";
                }
            };

            _linkState = state;
            _linkWindow = window;
            window.Show();
#if NETFRAMEWORK
            ForegroundActivator.Activate(window);
#else
            ForegroundActivator.Activate(window.Handle);
#endif

            if (existingCirclePeer != null && primary != null)
                StartJoinerSasFlow(primary, existingCirclePeer, state, window);
            else if (state.Role == CircleLinkRole.Inviter && primary != null)
                PrepareInviterLinkAsync(primary, state, window);
        }

        private void PrepareInviterLinkAsync(ExchangeAccountEntry entry, CircleLinkStateMachine state, LinkDeviceWindow window)
        {
            state.Busy = true;
            window.RefreshView();
            CancellationToken ct = PersonalAccessToken();
            _ = Task.Run(async () =>
            {
                try
                {
                    using ExchangeDeviceKey? ownKey = ExchangeClipboardService.LoadDeviceKey(entry);
                    if (ownKey == null)
                    {
                        PostUi(() => { state.SetError(ExchangeCodes.KeyLost); window.RefreshView(); });
                        return;
                    }
                    var client = new ExchangeClient();
                    ExchangeOutcome<ExchangeSession> opened = await client.OpenAsync(entry, ct).ConfigureAwait(false);
                    if (!opened.Ok || opened.Value == null)
                    {
                        PostUi(() => { state.SetError(opened.Code); window.RefreshView(); });
                        return;
                    }
                    using ExchangeSession session = opened.Value;
                    if (!session.Welcome.SupportsCircle)
                    {
                        PostUi(() => { state.ServerNeedsUpdate = true; state.Busy = false; window.RefreshView(); });
                        return;
                    }
                    ExchangeOutcome<ExchangeCircleRecord> boot = await ExchangeCircleWorkflow.BootstrapAsync(
                        client, session, entry, ownKey, ExchangeCircleSecrets.Current, ct).ConfigureAwait(false);
                    if (!boot.Ok)
                    {
                        PostUi(() => { state.SetError(boot.Code); window.RefreshView(); });
                        return;
                    }
                    ExchangeOutcome<ExchangePairingCode> pairing = await client.PairingRequestAsync(session, ct).ConfigureAwait(false);
                    if (!pairing.Ok || pairing.Value == null)
                    {
                        PostUi(() => { state.SetError(pairing.Code); window.RefreshView(); });
                        return;
                    }
                    long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    long? expUnix = pairing.Value.ExpiresAtUnix > 0 ? pairing.Value.ExpiresAtUnix : (long?)null;
                    if (!_circleLinkSession.TryCreateLink(entry, session.Welcome, ownKey, pairing.Value.Code, nowUnix, expUnix,
                        out ExchangeCircleLinkData? link, out string linkText, out string reason) || link == null)
                    {
                        PostUi(() => { state.SetError(reason.Length > 0 ? reason : ExchangeCodes.Unavailable); window.RefreshView(); });
                        return;
                    }

                    PostUi(() =>
                    {
                        if (!_config.EnableExchangeClipboard) _config.EnableExchangeClipboard = true;
                        if (!_config.IsPersonalMode) _config.RemoteAccessMode = AppConfig.RemoteAccessModePersonal;
                        _config.Save();
                        OnExchangeClipboardChanged();
                        EnsureLocalHandoverServer();
                        state.Busy = false;
                        state.SetInviterLink(entry.Id, linkText, link.ExpiresAtUnix);
                        window.RefreshView();
                    });
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    RemoteCommandsLog.Fault("link-prepare-inviter", ex);
                    PostUi(() => { state.SetError(ExchangeCodes.Unavailable); window.RefreshView(); });
                }
            });
        }

        private void OnConfirmJoinFile(CircleLinkStateMachine state, LinkDeviceWindow window)
        {
            ExchangeCircleLinkData? link = state.PendingFileLink;
            if (link == null || state.Busy) return;
            state.Busy = true;
            window.RefreshView();

            // Copy link fields before background work so UI state stays safe.
            var linkCopy = new ExchangeCircleLinkData
            {
                Transport = link.Transport,
                Host = link.Host,
                Port = link.Port,
                Endpoint = link.Endpoint,
                Fingerprint = link.Fingerprint,
                Login = link.Login,
                PairingCode = link.PairingCode,
                LinkId = link.LinkId,
                LinkSecret = link.LinkSecret,
                InviterDeviceId = link.InviterDeviceId,
                InviterKemSha256 = link.InviterKemSha256,
                ExpiresAtUnix = link.ExpiresAtUnix,
            };

            CancellationToken ct = PersonalAccessToken();
            _ = Task.Run(async () =>
            {
                try
                {
                    var client = new ExchangeClient();
                    ExchangeOutcome<ExchangePin> pinOutcome = await ResolvePinForJoinAsync(client, linkCopy.Host, linkCopy.Port, linkCopy.Fingerprint, ct).ConfigureAwait(false);
                    if (!pinOutcome.Ok || pinOutcome.Value == null)
                    {
                        PostUi(() => { state.SetError(pinOutcome.Code); window.RefreshView(); });
                        return;
                    }

                    ExchangeAccountEntry? existing = ExchangeEnrollment.FindSameIdentity(_config.ExchangeClipboardAccounts, linkCopy.Host, linkCopy.Port, linkCopy.Login);
                    ExchangeOutcome<ExchangeAccountEntry> enrolled = await ExchangeEnrollment.JoinAsync(client, new ExchangeJoinRequest
                    {
                        Host = linkCopy.Host,
                        Port = linkCopy.Port,
                        Pin = pinOutcome.Value,
                        Login = linkCopy.Login,
                        PairingCode = linkCopy.PairingCode,
                        DeviceName = "",
                        DeclareSchedule = _config.DeclareScheduleCapability,
                    }, existing, ct).ConfigureAwait(false);
                    linkCopy.PairingCode = "";

                    if (!enrolled.Ok || enrolled.Value == null)
                    {
                        PostUi(() => { state.SetError(enrolled.Code); window.RefreshView(); });
                        return;
                    }

                    ExchangeAccountEntry entry = enrolled.Value;
                    using ExchangeDeviceKey? ownKey = ExchangeClipboardService.LoadDeviceKey(entry);
                    if (ownKey == null)
                    {
                        PostUi(() => { state.SetError(ExchangeCodes.KeyLost); window.RefreshView(); });
                        return;
                    }

                    ExchangeOutcome<ExchangeSession> opened = await client.OpenAsync(entry, ct).ConfigureAwait(false);
                    if (!opened.Ok || opened.Value == null)
                    {
                        PostUi(() => { state.SetError(opened.Code); window.RefreshView(); });
                        return;
                    }

                    using ExchangeSession session = opened.Value;
                    if (!session.Welcome.SupportsCircle)
                    {
                        PostUi(() => { state.ServerNeedsUpdate = true; state.Busy = false; window.RefreshView(); });
                        return;
                    }

                    byte[]? linkSecretRaw = ExchangeE2e.Base64UrlDecode(linkCopy.LinkSecret);
                    byte[]? linkIdRaw = ExchangeE2e.Base64UrlDecode(linkCopy.LinkId);
                    byte[]? ikRaw = ExchangeE2e.Base64UrlDecode(linkCopy.InviterKemSha256);
                    if (linkSecretRaw == null || linkIdRaw == null || ikRaw == null)
                    {
                        PostUi(() => { state.SetError(ExchangeCodes.InvalidPayload); window.RefreshView(); });
                        return;
                    }

                    byte[] joinProof;
                    try
                    {
                        byte[] scope = ExchangeCircleWorkflow.ScopeBytesOf(entry, session.Welcome);
                        joinProof = ExchangeCircleLink.ComputeJoinProof(linkSecretRaw, linkIdRaw, scope,
                            linkCopy.InviterDeviceId, ikRaw, entry.DeviceId, ownKey.PublicKem);
                    }
                    finally
                    {
                        ExchangeE2e.Wipe(linkSecretRaw);
                    }

                    ExchangeOutcome<bool> req = await client.CircleJoinRequestAsync(
                        session, linkCopy.InviterDeviceId, linkCopy.LinkId, ExchangeE2e.Base64UrlEncode(joinProof), ct).ConfigureAwait(false);
                    if (!req.Ok)
                    {
                        PostUi(() => { state.SetError(req.Code); window.RefreshView(); });
                        return;
                    }

                    // Wait for the inviter's circle-join:<linkId> box in circle-box-list (up to 15 s).
                    ExchangeCircleBoxRecord? joinBox = null;
                    for (int attempt = 0; attempt < 30 && !ct.IsCancellationRequested; attempt++)
                    {
                        ExchangeOutcome<ExchangeCircleBoxQueue> list = await client.CircleBoxListAsync(session, 0, ct).ConfigureAwait(false);
                        if (list.Ok && list.Value != null)
                        {
                            joinBox = list.Value.Records.FirstOrDefault(r =>
                                string.Equals(r.Kind, ExchangeWire.CircleBoxKindJoin, StringComparison.Ordinal)
                                && string.Equals(r.ContextRef, linkCopy.LinkId, StringComparison.Ordinal));
                            if (joinBox != null) break;
                        }
                        await Task.Delay(500, ct).ConfigureAwait(false);
                    }

                    if (joinBox == null)
                    {
                        PostUi(() => { state.SetError(ExchangeCodes.Timeout); window.RefreshView(); });
                        return;
                    }

                    ExchangeOutcome<ExchangeCircleRecord> completed = await ExchangeCircleWorkflow.CompleteLinkJoinAsync(
                        client, session, entry, ownKey, ExchangeCircleSecrets.Current, linkCopy, joinBox, ct).ConfigureAwait(false);
                    linkCopy.LinkSecret = "";
                    if (!completed.Ok)
                    {
                        PostUi(() => { state.SetError(completed.Code); window.RefreshView(); });
                        return;
                    }

                    PostUi(() =>
                    {
                        AddOrReplaceAccountEntry(entry);
                        _config.EnableExchangeClipboard = true;
                        _config.RemoteAccessMode = AppConfig.RemoteAccessModePersonal;
                        _config.SaveExchangeAccounts();
                        _config.Save();
                        state.CompleteJoinerFile();
                        OnExchangeClipboardChanged();
                        EnsureLocalHandoverServer();
                        RefreshSettingsState();
                        window.RefreshView();
                        window.Close();
                    });
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    linkCopy.LinkSecret = "";
                    linkCopy.PairingCode = "";
                    RemoteCommandsLog.Fault("link-join-file", ex);
                    PostUi(() => { state.SetError(ExchangeCodes.Unavailable); window.RefreshView(); });
                }
            });
        }

        private void StartJoinerSasFlow(ExchangeAccountEntry entry, ExchangePeer approver, CircleLinkStateMachine state, LinkDeviceWindow window)
        {
            using ExchangeDeviceKey? ownKey = ExchangeClipboardService.LoadDeviceKey(entry);
            if (ownKey == null)
            {
                state.SetError(ExchangeCodes.KeyLost);
                window.RefreshView();
                return;
            }
            var sasJoiner = new ExchangeCircleSasJoinerSession();
            byte[] scope = ExchangeCircleWorkflow.ScopeBytesOf(entry);
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            string commit = sasJoiner.Start(approver.DeviceId, scope, entry.DeviceId, ownKey.PublicKem, now);
            _activeSasJoiner = sasJoiner;
            _activeSasJoinerEntryId = entry.Id;
            state.Busy = true;
            window.RefreshView();

            _remoteListener?.SendControllerFrame(entry.Id, ExchangeMembers.CircleSasStart(approver.DeviceId, sasJoiner.SessionId, commit));
        }

        // ---- Listener circle event routing ----

        private void WireListenerCircleEvents(ExchangeCommandListener listener)
        {
            listener.CircleJoinRequestArrived += OnCircleJoinRequestArrived;
            listener.CircleSasStartArrived += OnCircleSasStartArrived;
            listener.CircleSasAcceptArrived += OnCircleSasAcceptArrived;
            listener.CircleSasRevealArrived += OnCircleSasRevealArrived;
            listener.CircleSasAbortArrived += OnCircleSasAbortArrived;
            listener.CircleJoinBoxArrived += OnCircleJoinBoxArrived;
            listener.CircleRotationApplied += (_, _) => PostUi(RefreshRemoteSurfaces);
        }

        private void OnCircleJoinRequestArrived(string entryId, string fromDeviceId, string linkId, string proof)
        {
            if (_disposed) return;
            ExchangeAccountEntry? entry = RemoteEntry(entryId);
            if (entry == null) return;
            CancellationToken ct = PersonalAccessToken();
            _ = Task.Run(async () =>
            {
                try
                {
                    using ExchangeDeviceKey? ownKey = ExchangeClipboardService.LoadDeviceKey(entry);
                    if (ownKey == null) return;
                    var client = new ExchangeClient();
                    ExchangeOutcome<ExchangeSession> opened = await client.OpenAsync(entry, ct).ConfigureAwait(false);
                    if (!opened.Ok || opened.Value == null) return;
                    using ExchangeSession session = opened.Value;
                    ExchangeOutcome<List<ExchangePeer>> listed = await client.ListAsync(session, ct).ConfigureAwait(false);
                    IReadOnlyList<ExchangePeer> peers = listed.Ok && listed.Value != null
                        ? listed.Value
                        : _remoteListener?.Peers(entryId) ?? new List<ExchangePeer>();
                    long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    ExchangeOutcome<string> handled = await _circleLinkSession.HandleJoinRequestAsync(
                        client, session, entry, ownKey, ExchangeCircleSecrets.Current, peers, fromDeviceId, linkId, proof, now, ct).ConfigureAwait(false);
                    if (handled.Ok)
                    {
                        PostUi(() =>
                        {
                            _config.SaveExchangeAccounts();
                            _remoteListener?.Relist();
                            if (_linkState != null && _linkWindow != null && !_linkWindow.IsDisposed)
                            {
                                _linkState.MarkInviterCompleted();
                                _linkWindow.RefreshView();
                                _linkWindow.Close();
                            }
                            RefreshRemoteSurfaces();
                        });
                    }
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    RemoteCommandsLog.Fault("circle-join-request", ex);
                }
            });
        }

        private void OnCircleSasStartArrived(string entryId, string fromDeviceId, string sessionId, string commit)
        {
            if (_disposed) return;
            ExchangeAccountEntry? entry = RemoteEntry(entryId);
            if (entry == null || ExchangeCircleSecrets.Current.Load(entry.Id) == null) return;
            ExchangePeer? joiner = RemotePeer(entryId, fromDeviceId);
            if (joiner == null || !joiner.Capable || !joiner.CircleCapable) return;
            byte[]? joinerKem = ExchangeClipboardService.DecodeKem(joiner.Kem);
            if (joinerKem == null || !ExchangeDeviceKey.IsValidPublicPoint(joinerKem)) return;

            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (!_circleSasApprover.TryAcceptStart(sessionId, fromDeviceId, joinerKem, commit, now, out string nonceA, out _))
                return;

            _activeSasApproverEntryId = entryId;
            _activeSasApproverSessionId = sessionId;
            _activeSasApproverPeerId = fromDeviceId;
            _remoteListener?.SendControllerFrame(entryId, ExchangeMembers.CircleSasAccept(fromDeviceId, sessionId, nonceA));
        }

        private void OnCircleSasRevealArrived(string entryId, string fromDeviceId, string sessionId, string nonceB)
        {
            if (_disposed) return;
            ExchangeAccountEntry? entry = RemoteEntry(entryId);
            if (entry == null) return;
            using ExchangeDeviceKey? ownKey = ExchangeClipboardService.LoadDeviceKey(entry);
            if (ownKey == null) return;

            byte[] scope = ExchangeCircleWorkflow.ScopeBytesOf(entry);
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (!_circleSasApprover.TryHandleReveal(sessionId, fromDeviceId, scope, entry.DeviceId, ownKey.PublicKem, nonceB, now,
                out string sasCode, out string abortReason))
            {
                if (abortReason.Length > 0)
                    _remoteListener?.SendControllerFrame(entryId, ExchangeMembers.CircleSasAbort(fromDeviceId, sessionId, abortReason));
                return;
            }

            ExchangePeer? joiner = RemotePeer(entryId, fromDeviceId);
            string joinerName = joiner != null ? ExchangeRecipients.NameOf(joiner) : fromDeviceId;
            var prompt = new CircleIncomingSasPrompt
            {
                EntryId = entryId,
                SessionId = sessionId,
                DeviceId = fromDeviceId,
                DeviceName = joinerName,
                SasCode = sasCode,
            };
            PostUi(() =>
            {
                if (_linkWindow == null || _linkWindow.IsDisposed)
                    ShowLinkDeviceWindow();
                if (_linkState != null && _linkWindow != null && !_linkWindow.IsDisposed)
                {
                    _linkState.ShowIncomingSas(prompt);
                    _linkWindow.RefreshView();
                }
            });
        }

        private void OnAnswerIncomingSas(bool allow, CircleLinkStateMachine state, LinkDeviceWindow window)
        {
            CircleIncomingSasPrompt? prompt = state.IncomingSas;
            if (prompt == null) return;
            if (!allow)
            {
                _circleSasApprover.Abort(prompt.SessionId, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                _remoteListener?.SendControllerFrame(prompt.EntryId, ExchangeMembers.CircleSasAbort(prompt.DeviceId, prompt.SessionId, "declined"));
                state.ClearIncomingSas();
                window.RefreshView();
                return;
            }

            ExchangeAccountEntry? entry = RemoteEntry(prompt.EntryId);
            if (entry == null) return;
            state.Busy = true;
            window.RefreshView();
            CancellationToken ct = PersonalAccessToken();
            _ = Task.Run(async () =>
            {
                try
                {
                    using ExchangeDeviceKey? ownKey = ExchangeClipboardService.LoadDeviceKey(entry);
                    if (ownKey == null)
                    {
                        PostUi(() => { state.SetError(ExchangeCodes.KeyLost); window.RefreshView(); });
                        return;
                    }
                    var client = new ExchangeClient();
                    ExchangeOutcome<ExchangeSession> opened = await client.OpenAsync(entry, ct).ConfigureAwait(false);
                    if (!opened.Ok || opened.Value == null)
                    {
                        PostUi(() => { state.SetError(opened.Code); window.RefreshView(); });
                        return;
                    }
                    using ExchangeSession session = opened.Value;
                    long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    ExchangeOutcome<string> confirmed = await _circleSasApprover.ConfirmAsync(
                        client, session, entry, ownKey, ExchangeCircleSecrets.Current, prompt.SessionId, now, ct).ConfigureAwait(false);
                    PostUi(() =>
                    {
                        state.Busy = false;
                        state.ClearIncomingSas();
                        if (confirmed.Ok)
                        {
                            _config.SaveExchangeAccounts();
                            _remoteListener?.Relist();
                            state.MarkInviterCompleted();
                            window.RefreshView();
                            window.Close();
                        }
                        else
                        {
                            state.SetError(confirmed.Code);
                            window.RefreshView();
                        }
                    });
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    RemoteCommandsLog.Fault("circle-sas-confirm", ex);
                    PostUi(() => { state.SetError(ExchangeCodes.Unavailable); window.RefreshView(); });
                }
            });
        }

        private void OnCircleSasAcceptArrived(string entryId, string fromDeviceId, string sessionId, string nonceA)
        {
            ExchangeCircleSasJoinerSession? joiner = _activeSasJoiner;
            if (joiner == null || !string.Equals(_activeSasJoinerEntryId, entryId, StringComparison.Ordinal)) return;
            ExchangeAccountEntry? entry = RemoteEntry(entryId);
            ExchangePeer? approver = RemotePeer(entryId, fromDeviceId);
            if (entry == null || approver == null) return;
            byte[]? approverKem = ExchangeClipboardService.DecodeKem(approver.Kem);
            using ExchangeDeviceKey? ownKey = ExchangeClipboardService.LoadDeviceKey(entry);
            if (approverKem == null || ownKey == null) return;

            byte[] scope = ExchangeCircleWorkflow.ScopeBytesOf(entry);
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (!joiner.TryAccept(sessionId, fromDeviceId, nonceA, scope, approverKem, entry.DeviceId, ownKey.PublicKem, now,
                out string revealNonceB, out string sasCode, out _))
                return;

            _remoteListener?.SendControllerFrame(entryId, ExchangeMembers.CircleSasReveal(fromDeviceId, sessionId, revealNonceB));
            string approverName = ExchangeRecipients.NameOf(approver);
            PostUi(() =>
            {
                if (_linkState != null && _linkWindow != null && !_linkWindow.IsDisposed)
                {
                    _linkState.Busy = false;
                    _linkState.ShowOutgoingSas(approverName, sasCode);
                    _linkWindow.RefreshView();
                }
            });
        }

        private void OnCircleSasAbortArrived(string entryId, string fromDeviceId, string sessionId, string reason)
        {
            if (string.Equals(_activeSasApproverEntryId, entryId, StringComparison.Ordinal)
                && string.Equals(_activeSasApproverSessionId, sessionId, StringComparison.Ordinal))
            {
                _circleSasApprover.Abort(sessionId, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                PostUi(() =>
                {
                    if (_linkState != null && _linkWindow != null && !_linkWindow.IsDisposed)
                    {
                        _linkState.ClearIncomingSas();
                        _linkWindow.RefreshView();
                    }
                });
            }
            if (_activeSasJoiner != null && string.Equals(_activeSasJoiner.SessionId, sessionId, StringComparison.Ordinal))
            {
                _activeSasJoiner = null;
                PostUi(() =>
                {
                    if (_linkState != null && _linkWindow != null && !_linkWindow.IsDisposed)
                    {
                        _linkState.SetError(string.IsNullOrEmpty(reason) ? ExchangeCodes.Declined : reason);
                        _linkWindow.RefreshView();
                    }
                });
            }
        }

        private void OnCircleJoinBoxArrived(string entryId, ExchangeCircleBoxRecord record)
        {
            ExchangeCircleSasJoinerSession? joiner = _activeSasJoiner;
            if (joiner == null || !string.Equals(_activeSasJoinerEntryId, entryId, StringComparison.Ordinal)
                || !string.Equals(record.ContextRef, joiner.SessionId, StringComparison.Ordinal))
                return;

            ExchangeAccountEntry? entry = RemoteEntry(entryId);
            if (entry == null) return;
            CancellationToken ct = PersonalAccessToken();
            _ = Task.Run(async () =>
            {
                try
                {
                    using ExchangeDeviceKey? ownKey = ExchangeClipboardService.LoadDeviceKey(entry);
                    if (ownKey == null) return;
                    var client = new ExchangeClient();
                    ExchangeOutcome<ExchangeSession> opened = await client.OpenAsync(entry, ct).ConfigureAwait(false);
                    if (!opened.Ok || opened.Value == null) return;
                    using ExchangeSession session = opened.Value;
                    ExchangeOutcome<ExchangeCircleRecord> done = await joiner.CompleteFromBoxAsync(
                        client, session, entry, ownKey, ExchangeCircleSecrets.Current, record, ct).ConfigureAwait(false);
                    if (done.Ok)
                    {
                        _activeSasJoiner = null;
                        PostUi(() =>
                        {
                            _config.RemoteAccessMode = AppConfig.RemoteAccessModePersonal;
                            _config.SaveExchangeAccounts();
                            _config.Save();
                            OnExchangeClipboardChanged();
                            EnsureLocalHandoverServer();
                            if (_linkState != null && _linkWindow != null && !_linkWindow.IsDisposed)
                            {
                                _linkState.CompleteJoinerSas();
                                _linkWindow.RefreshView();
                                _linkWindow.Close();
                            }
                            RefreshRemoteSurfaces();
                        });
                    }
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    RemoteCommandsLog.Fault("circle-sas-complete", ex);
                }
            });
        }

        // ---- Quiet coalesced device-added notices ----

        private void OnCircleDirectoryUpdated(string entryId)
        {
            if (_disposed || !_config.IsPersonalMode) return;
            ExchangeAccountEntry? entry = RemoteEntry(entryId);
            if (entry == null || _remoteListener == null) return;
            IReadOnlyList<ExchangePeer> verified = _remoteListener.CircleVerifiedPeers(entryId);
            if (_circleNoticeCoalescer.ObserveVerifiedPeers(entryId, verified, entry.DeviceId, _config.IsPersonalMode, DateTime.UtcNow))
            {
                if (!_circleNoticeTimerWired)
                {
                    _circleNoticeTimerWired = true;
                    _circleNoticeTimer.Tick += (_, _) => FlushCircleAddedNoticesIfDue();
                }
                if (!_circleNoticeTimer.Enabled) _circleNoticeTimer.Start();
            }
        }

        private void FlushCircleAddedNoticesIfDue()
        {
            if (_disposed) { _circleNoticeTimer.Stop(); return; }
            CircleAddedNoticeBatch? batch = _circleNoticeCoalescer.TakeDueBatch(DateTime.UtcNow);
            if (!_circleNoticeCoalescer.HasPending) _circleNoticeTimer.Stop();
            if (batch == null) return;

            _deviceAddedNotice?.Dispose();
            string noticeId = batch.IsSingle ? "notice-device-added" : "notice-devices-added";
            string message = batch.FormatMessage(T);
            Action onRemove = batch.IsSingle
                ? () => RemoveCircleMember(batch.Single!.EntryId, batch.Single.DeviceId)
                : () => ShowExternalControl(atDevices: true);

            var notice = new CircleActionNotice(
                _config.UiLanguage,
                noticeId,
                message,
                "notice-device-added-remove",
                T("Remove"),
                onRemove);
            _deviceAddedNotice = notice;
            notice.Show();
        }

        // ---- Helpers & disposal ----

        private static async Task<ExchangeOutcome<ExchangePin>> ResolvePinForJoinAsync(
            ExchangeClient client, string host, int port, string fingerprint, CancellationToken ct)
        {
            ExchangePin initialPin = string.IsNullOrEmpty(fingerprint)
                ? ExchangePin.None
                : new ExchangePin(fingerprint, "");
            ExchangeOutcome<ExchangeTrustResult> probe = await client.ProbeAsync(host, port, initialPin, ct).ConfigureAwait(false);
            if (!probe.Ok || probe.Value == null)
                return ExchangeOutcome.Fail<ExchangePin>(probe.Code, probe.Trust);
            if (!probe.Value.Accepts)
            {
                string code = !string.IsNullOrEmpty(fingerprint)
                    ? ExchangeCodes.CertificateChanged
                    : ExchangeCodes.CertificateUntrusted;
                return ExchangeOutcome.Fail<ExchangePin>(code, probe.Value);
            }
            ExchangePin resolved = !string.IsNullOrEmpty(fingerprint)
                ? new ExchangePin(probe.Value.ObservedLeaf, probe.Value.ObservedKey)
                : ExchangePin.None;
            return ExchangeOutcome.Success(resolved);
        }

        private void AddOrReplaceAccountEntry(ExchangeAccountEntry entry)
        {
            int idx = _config.ExchangeClipboardAccounts.FindIndex(e => string.Equals(e.Id, entry.Id, StringComparison.Ordinal));
            if (idx >= 0) _config.ExchangeClipboardAccounts[idx] = entry;
            else _config.ExchangeClipboardAccounts.Add(entry);
        }

        private void DisposePersonalAccess()
        {
            _circleNoticeTimer.Stop();
            _circleNoticeTimer.Dispose();
            _circleNoticeCoalescer.ResetAll();
            StopLocalHandoverServer();
            _samePcJoinedNotice?.Dispose();
            _samePcJoinedNotice = null;
            _deviceAddedNotice?.Dispose();
            _deviceAddedNotice = null;
            _linkWindow?.Dispose();
            _linkWindow = null;
            _linkState?.ClearSecrets();
            _linkState = null;
            _activeSasJoiner = null;
            if (_personalAccessCts != null)
            {
                // Shutdown path: Cancel() may race with an already-disposed token source; nothing may throw from DisposePersonalAccess.
                try { _personalAccessCts.Cancel(); } catch (ObjectDisposedException) { }
                _personalAccessCts.Dispose();
                _personalAccessCts = null;
            }
        }

        private sealed class SamePcAutoJoinHost : ICircleAutoJoinHost
        {
            private readonly CyrFlipContext _owner;
            private readonly ExchangeCircleLocalHandoverClient _handover = new ExchangeCircleLocalHandoverClient();

            public SamePcAutoJoinHost(CyrFlipContext owner) { _owner = owner; }

            public bool HasLinkedCircle => _owner.HasAnyLinkedCircle();

            public bool EnableExchangeClipboard
            {
                get => _owner._config.EnableExchangeClipboard;
                set => _owner._config.EnableExchangeClipboard = value;
            }

            public string RemoteAccessMode
            {
                get => _owner._config.RemoteAccessMode;
                set => _owner._config.RemoteAccessMode = AppConfig.NormalizeRemoteAccessMode(value);
            }

            public Task<ExchangeCircleLocalEnrollResult> RequestEnrollInfoAsync(CancellationToken ct)
                => _handover.RequestEnrollInfoAsync(ct);

            public async Task<ExchangeOutcome<ExchangeAccountEntry>> EnrollFromHandoverAsync(ExchangeCircleLocalEnrollInfo info, CancellationToken ct)
            {
                if (!ContractEndpoint.TryParse(info.Endpoint, out string host, out int port))
                    return ExchangeOutcome.Fail<ExchangeAccountEntry>(ExchangeCodes.InvalidPayload);
                var client = new ExchangeClient();
                ExchangeOutcome<ExchangePin> pin = await ResolvePinForJoinAsync(client, host, port, info.Fingerprint, ct).ConfigureAwait(false);
                if (!pin.Ok || pin.Value == null)
                    return ExchangeOutcome.Fail<ExchangeAccountEntry>(pin.Code, pin.Trust);

                ExchangeAccountEntry? existing = ExchangeEnrollment.FindSameIdentity(_owner._config.ExchangeClipboardAccounts, host, port, info.Login);
                return await ExchangeEnrollment.JoinAsync(client, new ExchangeJoinRequest
                {
                    Host = host,
                    Port = port,
                    Pin = pin.Value,
                    Login = info.Login,
                    PairingCode = info.PairingCode,
                    DeviceName = "",
                    DeclareSchedule = _owner._config.DeclareScheduleCapability,
                }, existing, ct).ConfigureAwait(false);
            }

            public async Task<ExchangeCircleLocalCommitResult> JoinCircleLocallyAsync(ExchangeAccountEntry entry, CancellationToken ct)
            {
                using ExchangeDeviceKey? ownKey = ExchangeClipboardService.LoadDeviceKey(entry);
                if (ownKey == null) return new ExchangeCircleLocalCommitResult(false, ExchangeCodes.KeyLost);

                var client = new ExchangeClient();
                ExchangeOutcome<ExchangeSession> opened = await client.OpenAsync(entry, ct).ConfigureAwait(false);
                if (!opened.Ok || opened.Value == null)
                    return new ExchangeCircleLocalCommitResult(false, opened.Code);

                using ExchangeSession session = opened.Value;
                if (!session.Welcome.SupportsCircle)
                    return new ExchangeCircleLocalCommitResult(false, ExchangeCodes.Unavailable);

                string scopeText = System.Text.Encoding.UTF8.GetString(ExchangeCircleWorkflow.ScopeBytesOf(entry, session.Welcome));
                string[] caps = { ExchangeWire.CapabilityE2e, ExchangeWire.CapabilityCommand, ExchangeWire.CapabilityCircle };
                ExchangeCircleLocalJoinResult joinRes = await _handover.RequestLocalJoinAsync(
                    entry.DeviceId, entry.DeviceKem, caps, scopeText, ct).ConfigureAwait(false);
                if (!joinRes.Succeeded || joinRes.Reply == null)
                    return new ExchangeCircleLocalCommitResult(false, joinRes.ErrorToken.Length > 0 ? joinRes.ErrorToken : ExchangeCodes.Unavailable);

                return await ExchangeCircleLocalHandoverClient.CompleteLocalJoinAsync(
                    client, session, joinRes.Reply, entry, ownKey, ExchangeCircleSecrets.Current, ct).ConfigureAwait(false);
            }

            public void CommitAutoJoinedAccount(ExchangeAccountEntry entry)
            {
                _owner.PostUi(() =>
                {
                    _owner.AddOrReplaceAccountEntry(entry);
                    _owner._config.SaveExchangeAccounts();
                    _owner._config.Save();
                    _owner.OnExchangeClipboardChanged();
                    _owner.RefreshSettingsState();
                });
            }

            public void EnsureLocalHandoverServer() => _owner.PostUi(_owner.EnsureLocalHandoverServer);

            public void StopLocalHandoverServer() => _owner.PostUi(_owner.StopLocalHandoverServer);

            public async Task<ExchangeCircleLocalUndoResult> UndoLocalJoinAsync(string entryId, CancellationToken ct)
            {
                ExchangeAccountEntry? entry = _owner.RemoteEntry(entryId);
                if (entry == null)
                    return new ExchangeCircleLocalUndoResult(ExchangeCircleLocalUndoOutcome.NoCircleState);
                using ExchangeDeviceKey? ownKey = ExchangeClipboardService.LoadDeviceKey(entry);
                if (ownKey == null)
                {
                    ExchangeCircleSecrets.Current.Delete(entry.Id);
                    return new ExchangeCircleLocalUndoResult(ExchangeCircleLocalUndoOutcome.NoCircleState);
                }
                var client = new ExchangeClient();
                ExchangeOutcome<ExchangeSession> opened = await client.OpenAsync(entry, ct).ConfigureAwait(false);
                if (!opened.Ok || opened.Value == null)
                {
                    ExchangeCircleSecrets.Current.Delete(entry.Id);
                    return new ExchangeCircleLocalUndoResult(ExchangeCircleLocalUndoOutcome.RevokeFailed, 0, opened.Code);
                }
                using ExchangeSession session = opened.Value;
                return await ExchangeCircleLocalHandoverClient.UndoLocalJoinAsync(
                    client, session, entry, ownKey, ExchangeCircleSecrets.Current, ct).ConfigureAwait(false);
            }

            public void RevertAutoJoinedAccount(string entryId, bool restoreExchangeOff)
            {
                _owner.PostUi(() =>
                {
                    _owner._config.ExchangeClipboardAccounts.RemoveAll(e => string.Equals(e.Id, entryId, StringComparison.Ordinal));
                    ExchangeCircleSecrets.Current.Delete(entryId);
                    if (restoreExchangeOff && _owner._config.ExchangeClipboardAccounts.Count == 0)
                        _owner._config.EnableExchangeClipboard = false;
                    _owner._config.RemoteAccessMode = AppConfig.RemoteAccessModeStrict;
                    _owner._config.SaveExchangeAccounts();
                    _owner._config.Save();
                    _owner._circleNoticeCoalescer.ResetEntry(entryId);
                    _owner.OnExchangeClipboardChanged();
                    _owner.RefreshSettingsState();
                });
            }
        }
    }
}
