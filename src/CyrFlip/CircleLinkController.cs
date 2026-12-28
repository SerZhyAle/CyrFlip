using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CyrFlip
{
    /// <summary>Automatic role picked by the single-act link screen (<c>WINDOW.md</c> 0.29 section 4a, P6).</summary>
    internal enum CircleLinkRole
    {
        Inviter,
        Joiner,
    }

    /// <summary>An incoming 6-digit SAS verification waiting for a single Allow/Decline act on the approver.</summary>
    internal sealed class CircleIncomingSasPrompt
    {
        public string EntryId { get; set; } = "";
        public string SessionId { get; set; } = "";
        public string DeviceId { get; set; } = "";
        public string DeviceName { get; set; } = "";
        public string SasCode { get; set; } = "";
    }

    /// <summary>
    /// Pure shared state machine for the single-act Link device screen (<c>link-screen</c>,
    /// <c>WINDOW.md</c> 0.29 section 4a, CYRFLP-0604), shared by x64 WPF and x86 WinForms.
    /// Picks the path automatically and never asks which mode to use.
    /// </summary>
    internal sealed class CircleLinkStateMachine
    {
        public CircleLinkRole Role { get; private set; }
        public string EntryId { get; private set; } = "";
        public string LinkText { get; private set; } = "";
        public QrCodeMatrix? QrMatrix { get; private set; }
        public long LinkExpiresAtUnix { get; private set; }

        public ExchangeCircleLinkData? PendingFileLink { get; private set; }
        public string PendingFilePath { get; private set; } = "";
        public string PendingDestination => PendingFileLink?.Endpoint ?? "";

        public CircleIncomingSasPrompt? IncomingSas { get; private set; }
        public string OutgoingSasTargetName { get; private set; } = "";
        public string OutgoingSasCode { get; private set; } = "";

        public bool Busy { get; set; }
        public bool Completed { get; private set; }
        public bool ServerNeedsUpdate { get; set; }
        public bool HasSignInAccount { get; private set; }
        public string ErrorCode { get; private set; } = "";

        /// <summary>
        /// Chooses the link-screen role automatically (P6): inviter when already linked or signed into a circle-capable
        /// account that can bootstrap a circle; joiner when unlinked with no circle-capable account.
        /// </summary>
        public CircleLinkStateMachine(bool hasLinkedCircle, bool hasCircleCapableAccount, bool serverNeedsUpdate = false, string entryId = "")
        {
            EntryId = entryId ?? "";
            ServerNeedsUpdate = serverNeedsUpdate;
            HasSignInAccount = hasLinkedCircle || hasCircleCapableAccount || serverNeedsUpdate;
            Role = (hasLinkedCircle || hasCircleCapableAccount) ? CircleLinkRole.Inviter : CircleLinkRole.Joiner;
        }

        public bool CanSaveLinkFile => !Busy && !Completed && LinkText.Length > 0;
        public bool CanConfirmJoinFile => !Busy && !Completed && PendingFileLink != null;

        public void SetInviterLink(string entryId, string linkText, long expiresAtUnix)
        {
            if (string.IsNullOrEmpty(linkText)) throw new ArgumentException("linkText is required.", nameof(linkText));
            Role = CircleLinkRole.Inviter;
            EntryId = entryId ?? "";
            LinkText = linkText;
            LinkExpiresAtUnix = expiresAtUnix;
            ErrorCode = "";
            try
            {
                QrMatrix = QrCodeMatrix.Encode(linkText, QrErrorCorrectionLevel.Medium);
            }
            catch (ArgumentException)
            {
                QrMatrix = QrCodeMatrix.Encode(linkText, QrErrorCorrectionLevel.Low);
            }
        }

        public void SetError(string code)
        {
            ErrorCode = code ?? "";
            Busy = false;
        }

        public bool TrySaveLinkFile(string path, out string error)
        {
            error = "";
            if (string.IsNullOrEmpty(LinkText))
            {
                error = ExchangeCodes.Unavailable;
                ErrorCode = error;
                return false;
            }
            try
            {
                ExchangeCircleLink.WriteFileText(path, LinkText);
                ErrorCode = "";
                return true;
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
            {
                error = ExchangeCodes.TransferFailed;
                ErrorCode = error;
                return false;
            }
        }

        /// <summary>
        /// Reads a <c>.fmslink</c> file once without connecting, validates it, and exposes its destination <c>x</c>
        /// alongside <c>link-opt-in-note</c> and <c>link-confirm</c>.
        /// </summary>
        public bool TryOpenLinkFile(string path, long nowUnix, out string reason)
        {
            ExchangeCircleLinkParse parsed = ExchangeCircleLink.ReadFile(path, nowUnix);
            if (!parsed.Ok || parsed.Link == null)
            {
                reason = parsed.Reason.Length > 0 ? parsed.Reason : ExchangeCodes.FormatUnsupported;
                ErrorCode = reason;
                return false;
            }
            WipePendingFileLinkSecret();
            Role = CircleLinkRole.Joiner;
            PendingFileLink = parsed.Link;
            PendingFilePath = path;
            ErrorCode = "";
            reason = "";
            return true;
        }

        /// <summary>
        /// Marks the joiner file flow complete, erases <c>linkSecret</c> in memory, and securely deletes the
        /// one-time <c>.fmslink</c> file on disk.
        /// </summary>
        public void CompleteJoinerFile(Action<string>? secureDelete = null)
        {
            string path = PendingFilePath;
            WipePendingFileLinkSecret();
            PendingFileLink = null;
            PendingFilePath = "";
            if (!string.IsNullOrEmpty(path))
                (secureDelete ?? ExchangeCircleLink.SecureDeleteFile)(path);
            Busy = false;
            Completed = true;
            ErrorCode = "";
        }

        public void ShowIncomingSas(CircleIncomingSasPrompt prompt)
        {
            IncomingSas = prompt ?? throw new ArgumentNullException(nameof(prompt));
            ErrorCode = "";
        }

        public void ClearIncomingSas()
        {
            IncomingSas = null;
        }

        public void ShowOutgoingSas(string targetName, string sasCode)
        {
            Role = CircleLinkRole.Joiner;
            OutgoingSasTargetName = targetName ?? "";
            OutgoingSasCode = sasCode ?? "";
            ErrorCode = "";
        }

        public void CompleteJoinerSas()
        {
            OutgoingSasCode = "";
            OutgoingSasTargetName = "";
            Busy = false;
            Completed = true;
            ErrorCode = "";
        }

        public void MarkInviterCompleted()
        {
            ClearSecrets();
            Busy = false;
            Completed = true;
            ErrorCode = "";
        }

        public void ClearSecrets()
        {
            LinkText = "";
            QrMatrix = null;
            LinkExpiresAtUnix = 0;
            WipePendingFileLinkSecret();
            PendingFileLink = null;
            PendingFilePath = "";
            IncomingSas = null;
            OutgoingSasCode = "";
            OutgoingSasTargetName = "";
        }

        private void WipePendingFileLinkSecret()
        {
            if (PendingFileLink != null)
                PendingFileLink.LinkSecret = "";
        }
    }

    // ---- Quiet coalesced device-added notice (WINDOW.md 0.29 section 4a) ----

    internal sealed class CircleAddedDevice
    {
        public string EntryId { get; }
        public string DeviceId { get; }
        public string DeviceName { get; }

        public CircleAddedDevice(string entryId, string deviceId, string deviceName)
        {
            EntryId = entryId ?? "";
            DeviceId = deviceId ?? "";
            DeviceName = deviceName ?? "";
        }
    }

    internal sealed class CircleAddedNoticeBatch
    {
        public IReadOnlyList<CircleAddedDevice> Devices { get; }
        public bool IsSingle => Devices.Count == 1;
        public CircleAddedDevice? Single => Devices.Count == 1 ? Devices[0] : null;

        public CircleAddedNoticeBatch(IReadOnlyList<CircleAddedDevice> devices)
        {
            Devices = devices ?? Array.Empty<CircleAddedDevice>();
        }

        public string FormatMessage(Func<string, string> translate)
        {
            if (Devices.Count == 1)
                return Localization.Format(translate, "{0} was added to your devices.", Devices[0].DeviceName);
            return Localization.Format(translate, "Added to your devices: {0}.", Devices.Count.ToString(CultureInfo.InvariantCulture));
        }
    }

    /// <summary>
    /// Detects newly verified circle members per account entry and coalesces bursts arriving within
    /// <see cref="CoalesceWindow"/> into one quiet notice (<c>notice-device-added</c> / <c>notice-devices-added</c>).
    /// Baseline members present on the first directory read never fire spurious startup notices.
    /// </summary>
    internal sealed class CircleNoticeCoalescer
    {
        public static readonly TimeSpan DefaultWindow = TimeSpan.FromMilliseconds(1500);

        private readonly TimeSpan _window;
        private readonly Dictionary<string, HashSet<string>> _knownByEntry = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        private readonly List<CircleAddedDevice> _pending = new List<CircleAddedDevice>();
        private readonly HashSet<string> _pendingKeys = new HashSet<string>(StringComparer.Ordinal);
        private DateTime? _flushAtUtc;

        public CircleNoticeCoalescer(TimeSpan? window = null)
        {
            _window = window.HasValue && window.Value >= TimeSpan.Zero ? window.Value : DefaultWindow;
        }

        public bool HasPending => _pending.Count > 0;
        public DateTime? FlushAtUtc => _flushAtUtc;

        /// <summary>
        /// Feeds the current verified circle peers for <paramref name="entryId"/>.
        /// Returns true if one or more new members were queued into the coalescing window.
        /// </summary>
        public bool ObserveVerifiedPeers(string entryId, IReadOnlyList<ExchangePeer> verifiedPeers,
            string ownDeviceId, bool personalMode, DateTime utcNow)
        {
            if (string.IsNullOrEmpty(entryId) || verifiedPeers == null) return false;

            var currentIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (ExchangePeer p in verifiedPeers)
            {
                if (!string.IsNullOrEmpty(p.DeviceId) && !string.Equals(p.DeviceId, ownDeviceId, StringComparison.Ordinal))
                    currentIds.Add(p.DeviceId);
            }

            if (!_knownByEntry.TryGetValue(entryId, out HashSet<string>? known))
            {
                // First snapshot establishes the baseline silently.
                _knownByEntry[entryId] = currentIds;
                return false;
            }

            // Drop devices that left the circle so a later re-add notifies cleanly.
            known.IntersectWith(currentIds);

            bool queuedAny = false;
            foreach (ExchangePeer peer in verifiedPeers)
            {
                if (string.IsNullOrEmpty(peer.DeviceId) || string.Equals(peer.DeviceId, ownDeviceId, StringComparison.Ordinal))
                    continue;
                if (!known.Add(peer.DeviceId))
                    continue;
                if (!personalMode)
                    continue;

                string key = entryId + "|" + peer.DeviceId;
                if (_pendingKeys.Add(key))
                {
                    _pending.Add(new CircleAddedDevice(entryId, peer.DeviceId, ExchangeRecipients.NameOf(peer)));
                    queuedAny = true;
                }
            }

            if (queuedAny && !_flushAtUtc.HasValue)
                _flushAtUtc = utcNow + _window;

            return queuedAny;
        }

        /// <summary>Returns the coalesced batch once its window has elapsed, or null if nothing is due.</summary>
        public CircleAddedNoticeBatch? TakeDueBatch(DateTime utcNow)
        {
            if (_pending.Count == 0 || !_flushAtUtc.HasValue || utcNow < _flushAtUtc.Value)
                return null;
            return FlushNow();
        }

        public CircleAddedNoticeBatch? FlushNow()
        {
            if (_pending.Count == 0) return null;
            var batch = new CircleAddedNoticeBatch(_pending.ToList());
            _pending.Clear();
            _pendingKeys.Clear();
            _flushAtUtc = null;
            return batch;
        }

        public void ResetEntry(string entryId)
        {
            if (string.IsNullOrEmpty(entryId)) return;
            _knownByEntry.Remove(entryId);
            _pending.RemoveAll(d => string.Equals(d.EntryId, entryId, StringComparison.Ordinal));
            _pendingKeys.RemoveWhere(k => k.StartsWith(entryId + "|", StringComparison.Ordinal));
            if (_pending.Count == 0) _flushAtUtc = null;
        }

        public void ResetAll()
        {
            _knownByEntry.Clear();
            _pending.Clear();
            _pendingKeys.Clear();
            _flushAtUtc = null;
        }
    }

    // ---- Same-PC auto-join + Undo coordinator (PERSONAL-ACCESS-CIRCLE section 8.3, P6) ----

    internal enum CircleAutoJoinStatus
    {
        SkippedAlreadyLinked,
        SkippedUndone,
        SkippedInFlight,
        NoHandoverPipe,
        Failed,
        Joined,
    }

    internal sealed class CircleAutoJoinResult
    {
        public CircleAutoJoinStatus Status { get; }
        public string EntryId { get; }
        public string ErrorCode { get; }

        public CircleAutoJoinResult(CircleAutoJoinStatus status, string entryId = "", string errorCode = "")
        {
            Status = status;
            EntryId = entryId ?? "";
            ErrorCode = errorCode ?? "";
        }
    }

    internal interface ICircleAutoJoinHost
    {
        bool HasLinkedCircle { get; }
        bool EnableExchangeClipboard { get; set; }
        string RemoteAccessMode { get; set; }
        Task<ExchangeCircleLocalEnrollResult> RequestEnrollInfoAsync(CancellationToken ct);
        Task<ExchangeOutcome<ExchangeAccountEntry>> EnrollFromHandoverAsync(ExchangeCircleLocalEnrollInfo info, CancellationToken ct);
        Task<ExchangeCircleLocalCommitResult> JoinCircleLocallyAsync(ExchangeAccountEntry entry, CancellationToken ct);
        void CommitAutoJoinedAccount(ExchangeAccountEntry entry);
        void EnsureLocalHandoverServer();
        void StopLocalHandoverServer();
        Task<ExchangeCircleLocalUndoResult> UndoLocalJoinAsync(string entryId, CancellationToken ct);
        void RevertAutoJoinedAccount(string entryId, bool restoreExchangeOff);
    }

    /// <summary>
    /// Orchestrates same-PC auto-join on startup/reconnect and single-act <c>Undo</c> reversal
    /// (<c>notice-same-pc-joined</c> / <c>notice-same-pc-undo</c>, CYRFLP-0604).
    /// Stays completely silent and mutates zero config when no sibling handover pipe responds.
    /// </summary>
    internal sealed class CircleAutoJoinCoordinator
    {
        private readonly ICircleAutoJoinHost _host;
        private int _inFlight;
        private bool _undoneThisSession;
        private bool _enabledExchangeByAutoJoin;

        public CircleAutoJoinCoordinator(ICircleAutoJoinHost host)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
        }

        public bool UndoneThisSession => _undoneThisSession;

        public async Task<CircleAutoJoinResult> TryAutoJoinAsync(CancellationToken ct)
        {
            if (_undoneThisSession)
                return new CircleAutoJoinResult(CircleAutoJoinStatus.SkippedUndone);
            if (_host.HasLinkedCircle)
                return new CircleAutoJoinResult(CircleAutoJoinStatus.SkippedAlreadyLinked);
            if (Interlocked.CompareExchange(ref _inFlight, 1, 0) != 0)
                return new CircleAutoJoinResult(CircleAutoJoinStatus.SkippedInFlight);

            try
            {
                if (_host.HasLinkedCircle)
                    return new CircleAutoJoinResult(CircleAutoJoinStatus.SkippedAlreadyLinked);

                ExchangeCircleLocalEnrollResult enrollRes = await _host.RequestEnrollInfoAsync(ct).ConfigureAwait(false);
                if (!enrollRes.Succeeded || enrollRes.Info == null)
                {
                    return enrollRes.Outcome == ExchangeCircleLocalHandoverOutcome.NotRunning
                        ? new CircleAutoJoinResult(CircleAutoJoinStatus.NoHandoverPipe)
                        : new CircleAutoJoinResult(CircleAutoJoinStatus.Failed, errorCode: enrollRes.ErrorToken);
                }

                ExchangeAccountEntry enrolledEntry;
                using (ExchangeCircleLocalEnrollInfo info = enrollRes.Info)
                {
                    ExchangeOutcome<ExchangeAccountEntry> enrolled = await _host.EnrollFromHandoverAsync(info, ct).ConfigureAwait(false);
                    if (!enrolled.Ok || enrolled.Value == null)
                        return new CircleAutoJoinResult(CircleAutoJoinStatus.Failed, errorCode: enrolled.Code);
                    enrolledEntry = enrolled.Value;
                }

                ExchangeCircleLocalCommitResult joined = await _host.JoinCircleLocallyAsync(enrolledEntry, ct).ConfigureAwait(false);
                if (!joined.Succeeded)
                    return new CircleAutoJoinResult(CircleAutoJoinStatus.Failed, errorCode: joined.Code);

                _enabledExchangeByAutoJoin = !_host.EnableExchangeClipboard;
                _host.EnableExchangeClipboard = true;
                _host.RemoteAccessMode = AppConfig.RemoteAccessModePersonal;
                _host.CommitAutoJoinedAccount(enrolledEntry);
                _host.EnsureLocalHandoverServer();
                return new CircleAutoJoinResult(CircleAutoJoinStatus.Joined, enrolledEntry.Id);
            }
            finally
            {
                Interlocked.Exchange(ref _inFlight, 0);
            }
        }

        public async Task<ExchangeCircleLocalUndoResult> UndoAsync(string entryId, CancellationToken ct)
        {
            _undoneThisSession = true;
            ExchangeCircleLocalUndoResult result = await _host.UndoLocalJoinAsync(entryId, ct).ConfigureAwait(false);
            _host.StopLocalHandoverServer();
            _host.RemoteAccessMode = AppConfig.RemoteAccessModeStrict;
            _host.RevertAutoJoinedAccount(entryId, _enabledExchangeByAutoJoin);
            _enabledExchangeByAutoJoin = false;
            return result;
        }
    }
}
