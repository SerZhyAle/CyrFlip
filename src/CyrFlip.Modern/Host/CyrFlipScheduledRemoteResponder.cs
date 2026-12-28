#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Sza.ScheduledKit;

namespace CyrFlip.Modern.Host
{
    /// <summary>
    /// The answering side of <c>schedule-v1</c> (DEVICE-EXCHANGE 1.15, 1.39 item IG, CYRFLP-0269) over CyrFlip's own
    /// exchange client. All six verbs, the replay ring, strict payload validation, and local-side <c>save</c> field
    /// restriction live in <see cref="ScheduledRemoteDispatcher"/> from <c>Sza.ScheduledKit 0.7.0</c>; this class owns
    /// only opening/sealing the HPKE box, gating on <c>ScheduledWorkerEnabled</c> (C15), applying CyrFlip's own consent
    /// setting without overwriting FMS_Win's registry key, and supplying empty <c>places</c> per item IG.
    /// </summary>
    internal sealed class CyrFlipScheduledRemoteResponder
    {
        /// <summary>Default consent prompt timeout in seconds (DEVICE-EXCHANGE 1.15).</summary>
        internal const int ConsentTimeoutSeconds = 60;

        /// <summary>Exact refusal JSON produced by <c>ScheduledRemoteDispatcher</c> when consent is <c>never</c>.</summary>
        internal const string NotPermittedRefusalJson = "{\"v\":1,\"outcome\":\"refused\",\"reason\":\"not-permitted\"}";

        private static readonly IReadOnlyList<ScheduledRemotePlace> NoPlaces = Array.Empty<ScheduledRemotePlace>();

        private readonly Func<bool> _isEnabled;
        private readonly Func<ScheduledRemoteConsent> _getConsent;
        private readonly Func<ExchangeAccountEntry, ScheduledRemoteDispatcher?> _getDispatcher;
        private readonly Func<string, ExchangeAccountEntry?> _findEntry;
        private readonly Func<ExchangeAccountEntry, ExchangeDeviceKey?> _loadDeviceKey;
        private readonly Func<string, string, string> _senderNameOf;
        private readonly Func<string, ExchangeMembers, bool> _sendFrame;
        private readonly Func<bool>? _isPersonalMode;
        private readonly Func<string, string, bool>? _isVerifiedCircleMember;
        private readonly Func<string, string, bool>? _isRetainedPeer;
        private readonly Action<string>? _log;

        /// <summary>Per-request effective consent flowing into <see cref="ConsentPromptAdapter"/> across async awaits.</summary>
        internal static readonly AsyncLocal<ScheduledRemoteConsent?> CurrentRequestConsent = new AsyncLocal<ScheduledRemoteConsent?>();

        internal CyrFlipScheduledRemoteResponder(
            Func<bool> isEnabled,
            Func<ScheduledRemoteConsent> getConsent,
            Func<ExchangeAccountEntry, ScheduledRemoteDispatcher?> getDispatcher,
            Func<string, ExchangeAccountEntry?> findEntry,
            Func<ExchangeAccountEntry, ExchangeDeviceKey?> loadDeviceKey,
            Func<string, string, string> senderNameOf,
            Func<string, ExchangeMembers, bool> sendFrame,
            Action<string>? log = null,
            Func<bool>? isPersonalMode = null,
            Func<string, string, bool>? isVerifiedCircleMember = null,
            Func<string, string, bool>? isRetainedPeer = null)
        {
            _isEnabled = isEnabled ?? throw new ArgumentNullException(nameof(isEnabled));
            _getConsent = getConsent ?? throw new ArgumentNullException(nameof(getConsent));
            _getDispatcher = getDispatcher ?? throw new ArgumentNullException(nameof(getDispatcher));
            _findEntry = findEntry ?? throw new ArgumentNullException(nameof(findEntry));
            _loadDeviceKey = loadDeviceKey ?? throw new ArgumentNullException(nameof(loadDeviceKey));
            _senderNameOf = senderNameOf ?? throw new ArgumentNullException(nameof(senderNameOf));
            _sendFrame = sendFrame ?? throw new ArgumentNullException(nameof(sendFrame));
            _log = log;
            _isPersonalMode = isPersonalMode;
            _isVerifiedCircleMember = isVerifiedCircleMember;
            _isRetainedPeer = isRetainedPeer;
        }

        /// <summary>CyrFlip publishes no directory resources, so <c>places</c> is always empty (DEVICE-EXCHANGE 1.39 item IG).</summary>
        internal static IReadOnlyList<ScheduledRemotePlace> EmptyPlaces() => NoPlaces;

        /// <summary>Maps <c>AppConfig.ScheduledRemoteConsent</c> to the kit enum (unknown values normalize to <see cref="ScheduledRemoteConsent.Ask"/>).</summary>
        internal static ScheduledRemoteConsent ParseConsent(string? value)
        {
            switch (AppConfig.NormalizeScheduledRemoteConsent(value))
            {
                case AppConfig.ScheduledRemoteConsentAlways:
                    return ScheduledRemoteConsent.Always;
                case AppConfig.ScheduledRemoteConsentNever:
                    return ScheduledRemoteConsent.Never;
                default:
                    return ScheduledRemoteConsent.Ask;
            }
        }

        /// <summary>
        /// Handles one arrived <c>schedule-request</c> frame. Returns a short diagnostic token (never payload content)
        /// for logging and unit tests: <c>answered</c>, <c>replayed</c>, <c>refused-never</c>, <c>disabled</c>,
        /// <c>malformed</c>, <c>no-entry</c>, <c>no-device-key</c>, <c>open-failed</c>, <c>no-sender</c>,
        /// <c>no-dispatcher</c>, <c>no-sender-key</c>, <c>seal-failed</c>, or <c>send-failed</c>.
        /// </summary>
        internal async Task<string> HandleRequestAsync(
            string entryId,
            string clearFrom,
            string requestId,
            string boxJson,
            CancellationToken ct)
        {
            // C15: when the scheduled component is off, open no store and answer nothing.
            if (!_isEnabled()) return "disabled";
            if (string.IsNullOrEmpty(entryId) || !RemoteControl.IsRequestId(requestId) || string.IsNullOrEmpty(boxJson))
                return "malformed";

            ExchangeAccountEntry? entry = _findEntry(entryId);
            if (entry == null) return "no-entry";

            using ExchangeDeviceKey? key = _loadDeviceKey(entry);
            if (key == null) return "no-device-key";

            Dictionary<string, string> trusted;
            lock (entry) trusted = new Dictionary<string, string>(entry.TrustedKeys, StringComparer.Ordinal);

            // Open strictly under schedule:<requestId>; a moved box fails decryption and is never answered.
            string requestContext = ExchangeWire.ScheduleRequestContext(requestId);
            bool opened = ExchangeE2e.TryOpenBox(
                requestContext,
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
                _log?.Invoke($"schedule-request open failed ({failure}) from={ShortId(clearFrom)} req={requestId}");
                return "open-failed";
            }

            string clearPayloadJson;
            try
            {
                clearPayloadJson = Encoding.UTF8.GetString(payload);
            }
            finally
            {
                Array.Clear(payload, 0, payload.Length);
            }

            // Route authorization and reply strictly by the authenticated sender inside the box, never clearFrom.
            if (!ExchangeE2e.TryReadSender(boxJson, out string? senderId, out _) || string.IsNullOrEmpty(senderId))
                return "no-sender";
            string fromDeviceId = senderId!;

            ScheduledRemoteDispatcher? dispatcher = _getDispatcher(entry);
            if (dispatcher == null) return "no-dispatcher";

            bool personalMode = _isPersonalMode?.Invoke() == true;
            bool verifiedCircle = personalMode && _isVerifiedCircleMember?.Invoke(entryId, fromDeviceId) == true;
            bool retainedPeer = personalMode && !verifiedCircle && _isRetainedPeer?.Invoke(entryId, fromDeviceId) == true;

            string clearAnswerJson;
            string outcome;

            if (personalMode && !verifiedCircle && !retainedPeer)
            {
                string cached = "";
                if (dispatcher.Ring.TryGet(fromDeviceId, requestId, ref cached) && !string.IsNullOrEmpty(cached))
                {
                    clearAnswerJson = cached;
                    outcome = "replayed";
                }
                else
                {
                    clearAnswerJson = NotPermittedRefusalJson;
                    dispatcher.Ring.Record(fromDeviceId, requestId, clearAnswerJson);
                    outcome = "refused-not-permitted";
                }
            }
            else
            {
                ScheduledRemoteConsent consent = verifiedCircle ? ScheduledRemoteConsent.Always : _getConsent();
                if (consent == ScheduledRemoteConsent.Never)
                {
                    string cached = "";
                    if (dispatcher.Ring.TryGet(fromDeviceId, requestId, ref cached) && !string.IsNullOrEmpty(cached))
                    {
                        clearAnswerJson = cached;
                        outcome = "replayed";
                    }
                    else
                    {
                        clearAnswerJson = NotPermittedRefusalJson;
                        dispatcher.Ring.Record(fromDeviceId, requestId, clearAnswerJson);
                        outcome = "refused-never";
                    }
                }
                else
                {
                    ScheduledRemoteConsent? previous = CurrentRequestConsent.Value;
                    CurrentRequestConsent.Value = consent;
                    try
                    {
                        string cached = "";
                        bool wasCached = dispatcher.Ring.TryGet(fromDeviceId, requestId, ref cached) && !string.IsNullOrEmpty(cached);
                        string senderName = _senderNameOf(entryId, fromDeviceId);
                        clearAnswerJson = await dispatcher
                            .AnswerAsync(fromDeviceId, senderName, requestId, clearPayloadJson, ct)
                            .ConfigureAwait(false);
                        outcome = wasCached ? "replayed" : "answered";
                    }
                    finally
                    {
                        CurrentRequestConsent.Value = previous;
                    }
                }
            }

            byte[]? recipientKem;
            lock (entry)
                recipientKem = ExchangeRecipients.TrustedKemOf(entry.TrustedKeys, fromDeviceId, ExchangeClipboardService.DecodeKem);
            if (recipientKem == null)
            {
                _log?.Invoke($"schedule-result no trusted key for {ShortId(fromDeviceId)} req={requestId}");
                return "no-sender-key";
            }

            string resultBox;
            try
            {
                resultBox = ExchangeE2e.SealBox(
                    ExchangeWire.ScheduleResultContext(requestId),
                    Encoding.UTF8.GetBytes(clearAnswerJson),
                    entry.DeviceId,
                    key,
                    new[] { new ExchangeE2eRecipient(fromDeviceId, recipientKem) },
                    out byte[] ck);
                ExchangeE2e.Wipe(ck);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is System.Security.Cryptography.CryptographicException)
            {
                _log?.Invoke($"schedule-result seal failed: {ex.GetType().Name}");
                return "seal-failed";
            }

            bool sent = _sendFrame(entryId, ExchangeMembers.ScheduleResult(fromDeviceId, requestId, resultBox));
            if (!sent)
            {
                _log?.Invoke($"schedule-result send failed for {ShortId(fromDeviceId)} req={requestId}");
                return "send-failed";
            }

            _log?.Invoke($"schedule-request {outcome} from={ShortId(fromDeviceId)} req={requestId}");
            return outcome;
        }

        private static string ShortId(string id)
            => string.IsNullOrEmpty(id) ? "-" : (id.Length <= 8 ? id : id.Substring(0, 8));

        /// <summary>
        /// Adapts CyrFlip's own <c>AppConfig.ScheduledRemoteConsent</c> to <see cref="IScheduledRemoteConsentPrompt"/>
        /// without writing to FMS_Win's shared <c>Share_RemoteScheduleConsent</c> registry value.
        /// </summary>
        internal sealed class ConsentPromptAdapter : IScheduledRemoteConsentPrompt
        {
            private readonly Func<ScheduledRemoteConsent> _getConsent;
            private readonly Func<ScheduledRemoteConsentRequest, CancellationToken, Task<bool>> _prompt;

            internal ConsentPromptAdapter(
                Func<ScheduledRemoteConsent> getConsent,
                Func<ScheduledRemoteConsentRequest, CancellationToken, Task<bool>> prompt)
            {
                _getConsent = getConsent ?? throw new ArgumentNullException(nameof(getConsent));
                _prompt = prompt ?? throw new ArgumentNullException(nameof(prompt));
            }

            public Task<bool> AskAsync(ScheduledRemoteConsentRequest request, CancellationToken ct)
            {
                switch (CurrentRequestConsent.Value ?? _getConsent())
                {
                    case ScheduledRemoteConsent.Always:
                        return Task.FromResult(true);
                    case ScheduledRemoteConsent.Never:
                        return Task.FromResult(false);
                    default:
                        return _prompt(request, ct);
                }
            }
        }
    }
}
#endif
