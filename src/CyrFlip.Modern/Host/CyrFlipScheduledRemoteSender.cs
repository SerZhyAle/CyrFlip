#if !NETFRAMEWORK
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Sza.ScheduledKit;

namespace CyrFlip.Modern.Host
{
    /// <summary>
    /// The requesting side of <c>schedule-v1</c> (DEVICE-EXCHANGE 1.15, 1.39 item IG, CYRFLP-0270) over CyrFlip's own
    /// resident exchange stream. Implements <see cref="IScheduledRemotePayloadSender"/> so
    /// <see cref="ScheduledRemoteSchedule.OpenAsync"/> can list, edit, run, pause, delete, and read history of another
    /// device's schedules without duplicating the kit dialog or engine.
    /// </summary>
    internal sealed class CyrFlipScheduledRemoteSender : IScheduledRemotePayloadSender, IDisposable
    {
        /// <summary>Default requester wait before reporting <c>timeout</c> (DEVICE-EXCHANGE 1.15 item FU).</summary>
        internal static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(90);

        private readonly Func<string, (ExchangeAccountEntry Entry, ExchangePeer Peer)?> _findTarget;
        private readonly Func<ExchangeAccountEntry, ExchangeDeviceKey?> _loadDeviceKey;
        private readonly Func<string, ExchangeMembers, bool> _sendFrame;
        private readonly TimeSpan _timeout;
        private readonly Action<string>? _log;
        private readonly Func<bool>? _isPersonalMode;
        private readonly Func<string, string, bool>? _isVerifiedCircleMember;

        private readonly ConcurrentDictionary<string, PendingRequest> _pending =
            new ConcurrentDictionary<string, PendingRequest>(StringComparer.Ordinal);
        private bool _disposed;

        private sealed class PendingRequest
        {
            public readonly string EntryId;
            public readonly string TargetDeviceId;
            public readonly string RequestId;
            public readonly TaskCompletionSource<ScheduledRemoteSendResult> Tcs;

            public PendingRequest(string entryId, string targetDeviceId, string requestId)
            {
                EntryId = entryId;
                TargetDeviceId = targetDeviceId;
                RequestId = requestId;
                Tcs = new TaskCompletionSource<ScheduledRemoteSendResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        internal CyrFlipScheduledRemoteSender(
            Func<string, (ExchangeAccountEntry Entry, ExchangePeer Peer)?> findTarget,
            Func<ExchangeAccountEntry, ExchangeDeviceKey?> loadDeviceKey,
            Func<string, ExchangeMembers, bool> sendFrame,
            TimeSpan? timeout = null,
            Action<string>? log = null,
            Func<bool>? isPersonalMode = null,
            Func<string, string, bool>? isVerifiedCircleMember = null)
        {
            _findTarget = findTarget ?? throw new ArgumentNullException(nameof(findTarget));
            _loadDeviceKey = loadDeviceKey ?? throw new ArgumentNullException(nameof(loadDeviceKey));
            _sendFrame = sendFrame ?? throw new ArgumentNullException(nameof(sendFrame));
            _timeout = timeout.HasValue && timeout.Value > TimeSpan.Zero ? timeout.Value : DefaultTimeout;
            _log = log;
            _isPersonalMode = isPersonalMode;
            _isVerifiedCircleMember = isVerifiedCircleMember;
        }

        /// <summary>
        /// Builds the device list for <see cref="ScheduledRemoteSchedule.OpenAsync"/> from the resident listener's
        /// directories, keeping only other devices that declare <c>schedule-v1</c>.
        /// </summary>
        internal static IReadOnlyList<ScheduledRemoteDevice> ListDevices(
            IEnumerable<ExchangeAccountEntry> entries,
            Func<string, IReadOnlyList<ExchangePeer>> peersOf)
            => ListDevices(entries, peersOf, personalMode: false, verifiedCircleIdsOf: null);

        /// <summary>
        /// Builds the device list respecting <c>personal</c> mode (P12, CYRFLP-0602): in <c>personal</c> mode, lists
        /// only verified circle members declaring <c>schedule-v1</c> (no per-peer table, never rogue unlinked devices).
        /// </summary>
        internal static IReadOnlyList<ScheduledRemoteDevice> ListDevices(
            IEnumerable<ExchangeAccountEntry> entries,
            Func<string, IReadOnlyList<ExchangePeer>> peersOf,
            bool personalMode,
            Func<string, IReadOnlyCollection<string>>? verifiedCircleIdsOf)
        {
            var result = new List<ScheduledRemoteDevice>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (ExchangeAccountEntry entry in entries)
            {
                if (string.IsNullOrEmpty(entry.DeviceId)) continue;
                IReadOnlyCollection<string>? verified = personalMode ? verifiedCircleIdsOf?.Invoke(entry.Id) : null;
                foreach (ExchangePeer peer in peersOf(entry.Id))
                {
                    if (string.IsNullOrEmpty(peer.DeviceId) || peer.DeviceId == entry.DeviceId) continue;
                    if (!peer.ScheduleCapable) continue;
                    if (personalMode && (!peer.CircleCapable || verified == null || !verified.Contains(peer.DeviceId))) continue;
                    if (!seen.Add(peer.DeviceId)) continue;
                    string rawName = string.IsNullOrWhiteSpace(peer.Name) ? peer.DeviceId : RemoteControlWords.CleanName(peer.Name);
                    string program = RemoteControlWords.ProgramName(peer.Product ?? "");
                    string displayName = program.Length > 0 ? rawName + " - " + program : rawName;
                    result.Add(new ScheduledRemoteDevice(peer.DeviceId, displayName, peer.Online, supportsSchedule: true));
                }
            }
            return result
                .OrderByDescending(d => d.Online)
                .ThenBy(d => d.DeviceName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public async Task<ScheduledRemoteSendResult> SendAsync(
            string targetDeviceId,
            string requestId,
            string clearPayloadJson,
            CancellationToken ct)
        {
            if (_disposed) return ScheduledRemoteSendResult.Failed(ExchangeCodes.Cancelled);
            if (string.IsNullOrEmpty(targetDeviceId) || !RemoteControl.IsRequestId(requestId) || string.IsNullOrEmpty(clearPayloadJson))
                return ScheduledRemoteSendResult.Failed(ExchangeCodes.InvalidPayload);

            var target = _findTarget(targetDeviceId);
            if (target == null) return ScheduledRemoteSendResult.Failed(ExchangeCodes.Unavailable);

            ExchangeAccountEntry entry = target.Value.Entry;
            ExchangePeer peer = target.Value.Peer;
            if (!peer.ScheduleCapable) return ScheduledRemoteSendResult.Failed(ExchangeCodes.Unsupported);
            if (_isPersonalMode?.Invoke() == true && _isVerifiedCircleMember != null
                && !_isVerifiedCircleMember(entry.Id, targetDeviceId))
                return ScheduledRemoteSendResult.Failed(ExchangeCodes.NotPermitted);
            if (!peer.Online) return ScheduledRemoteSendResult.Failed(ExchangeCodes.Unavailable);

            using ExchangeDeviceKey? key = _loadDeviceKey(entry);
            if (key == null) return ScheduledRemoteSendResult.Failed(ExchangeCodes.KeyLost);

            byte[]? recipientKem;
            lock (entry)
                recipientKem = ExchangeRecipients.TrustedKemOf(entry.TrustedKeys, targetDeviceId, ExchangeClipboardService.DecodeKem);
            if (recipientKem == null)
                return ScheduledRemoteSendResult.Failed(ExchangeCodes.E2eMissing);

            string requestBox;
            try
            {
                requestBox = ExchangeE2e.SealBox(
                    ExchangeWire.ScheduleRequestContext(requestId),
                    Encoding.UTF8.GetBytes(clearPayloadJson),
                    entry.DeviceId,
                    key,
                    new[] { new ExchangeE2eRecipient(targetDeviceId, recipientKem) },
                    out byte[] contentKey);
                ExchangeE2e.Wipe(contentKey);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is System.Security.Cryptography.CryptographicException)
            {
                _log?.Invoke($"schedule-request seal failed: {ex.GetType().Name}");
                return ScheduledRemoteSendResult.Failed(ExchangeCodes.SealedFailed);
            }

            var pending = new PendingRequest(entry.Id, targetDeviceId, requestId);
            if (!_pending.TryAdd(requestId, pending))
                return ScheduledRemoteSendResult.Failed(ExchangeCodes.InvalidPayload);

            try
            {
                if (!_sendFrame(entry.Id, ExchangeMembers.ScheduleRequest(targetDeviceId, requestId, requestBox)))
                {
                    _log?.Invoke($"schedule-request send failed to={ShortId(targetDeviceId)} req={requestId}");
                    return ScheduledRemoteSendResult.Failed(ExchangeCodes.Unavailable);
                }

                using var timeoutCts = new CancellationTokenSource(_timeout);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
                using (linked.Token.Register(() =>
                {
                    string reason = ct.IsCancellationRequested ? ExchangeCodes.Cancelled : ExchangeCodes.Timeout;
                    pending.Tcs.TrySetResult(ScheduledRemoteSendResult.Failed(reason));
                }))
                {
                    return await pending.Tcs.Task.ConfigureAwait(false);
                }
            }
            finally
            {
                _pending.TryRemove(requestId, out _);
            }
        }

        /// <summary>
        /// Routes one arrived <c>schedule-result</c> frame to the waiting <see cref="SendAsync"/> call.
        /// Returns <c>true</c> when a pending request was resolved.
        /// </summary>
        internal bool HandleResult(string entryId, string clearFrom, string requestId, string boxJson, string clearReason)
        {
            if (!_pending.TryGetValue(requestId, out PendingRequest? pending)) return false;
            if (!string.Equals(pending.EntryId, entryId, StringComparison.Ordinal)) return false;

            if (!string.IsNullOrEmpty(clearReason))
            {
                pending.Tcs.TrySetResult(ScheduledRemoteSendResult.Failed(clearReason));
                return true;
            }

            if (string.IsNullOrEmpty(boxJson))
                return false;

            var target = _findTarget(pending.TargetDeviceId);
            if (target == null)
            {
                pending.Tcs.TrySetResult(ScheduledRemoteSendResult.Failed(ExchangeCodes.Unavailable));
                return true;
            }

            ExchangeAccountEntry entry = target.Value.Entry;
            using ExchangeDeviceKey? key = _loadDeviceKey(entry);
            if (key == null)
            {
                pending.Tcs.TrySetResult(ScheduledRemoteSendResult.Failed(ExchangeCodes.KeyLost));
                return true;
            }

            Dictionary<string, string> trusted;
            lock (entry) trusted = new Dictionary<string, string>(entry.TrustedKeys, StringComparer.Ordinal);

            // Open strictly under schedule-result:<requestId>; a moved box fails decryption.
            bool opened = ExchangeE2e.TryOpenBox(
                ExchangeWire.ScheduleResultContext(requestId),
                boxJson,
                entry.DeviceId,
                key,
                from => ExchangeRecipients.TrustedKemOf(trusted, from, ExchangeClipboardService.DecodeKem),
                out byte[]? payload,
                out byte[]? contentKey,
                out string failure);
            ExchangeE2e.Wipe(contentKey);
            if (!opened || payload == null)
            {
                _log?.Invoke($"schedule-result open failed ({failure}) from={ShortId(clearFrom)} req={requestId}");
                pending.Tcs.TrySetResult(ScheduledRemoteSendResult.Failed(ExchangeCodes.SealedFailed));
                return true;
            }

            string clearAnswerJson;
            try
            {
                clearAnswerJson = Encoding.UTF8.GetString(payload);
            }
            finally
            {
                Array.Clear(payload, 0, payload.Length);
            }

            // Verify the authenticated sender inside the box matches the device we asked.
            if (!ExchangeE2e.TryReadSender(boxJson, out string? senderId, out _)
                || !string.Equals(senderId, pending.TargetDeviceId, StringComparison.Ordinal))
            {
                _log?.Invoke($"schedule-result sender mismatch expected={ShortId(pending.TargetDeviceId)} req={requestId}");
                pending.Tcs.TrySetResult(ScheduledRemoteSendResult.Failed(ExchangeCodes.SealedFailed));
                return true;
            }
            if (_isPersonalMode?.Invoke() == true && _isVerifiedCircleMember != null
                && !_isVerifiedCircleMember(entry.Id, senderId!))
            {
                pending.Tcs.TrySetResult(ScheduledRemoteSendResult.Failed(ExchangeCodes.NotPermitted));
                return true;
            }

            pending.Tcs.TrySetResult(ScheduledRemoteSendResult.Answer(clearAnswerJson));
            return true;
        }

        public void Dispose()
        {
            _disposed = true;
            foreach (KeyValuePair<string, PendingRequest> pair in _pending)
                pair.Value.Tcs.TrySetResult(ScheduledRemoteSendResult.Failed(ExchangeCodes.Cancelled));
            _pending.Clear();
        }

        private static string ShortId(string id)
            => string.IsNullOrEmpty(id) ? "-" : (id.Length <= 8 ? id : id.Substring(0, 8));
    }
}
#endif
