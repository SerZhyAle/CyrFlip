using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace CyrFlip
{
    internal enum ExchangeCircleLocalHandoverOutcome
    {
        Ok,
        NotRunning,
        Refused,
        UntrustedPeer,
        Malformed,
        TimedOut,
        Cancelled,
    }

    internal enum ExchangeCircleLocalUndoOutcome
    {
        Undone,
        NoCircleState,
        EpochOverflow,
        SealFailed,
        BoxPutFailed,
        RevokeFailed,
    }

    internal sealed class ExchangeCircleLocalEnrollInfo : IDisposable
    {
        private string _pairingCode;
        private bool _wiped;

        public string Endpoint { get; }
        public string Fingerprint { get; }
        public string Login { get; }
        public string PairingCode => _wiped ? "" : _pairingCode;

        public ExchangeCircleLocalEnrollInfo(string endpoint, string fingerprint, string login, string pairingCode)
        {
            Endpoint = endpoint ?? "";
            Fingerprint = fingerprint ?? "";
            Login = login ?? "";
            _pairingCode = pairingCode ?? "";
        }

        public void Wipe()
        {
            _pairingCode = "";
            _wiped = true;
        }

        public void Dispose() => Wipe();

        public override string ToString() => "ExchangeCircleLocalEnrollInfo";
    }

    internal sealed class ExchangeCircleLocalEnrollResult
    {
        public ExchangeCircleLocalHandoverOutcome Outcome { get; }
        public string ErrorToken { get; }
        public ExchangeCircleLocalEnrollInfo? Info { get; }
        public bool Succeeded => Outcome == ExchangeCircleLocalHandoverOutcome.Ok && Info != null;

        public ExchangeCircleLocalEnrollResult(ExchangeCircleLocalHandoverOutcome outcome, string errorToken,
            ExchangeCircleLocalEnrollInfo? info)
        {
            Outcome = outcome;
            ErrorToken = errorToken ?? "";
            Info = info;
        }
    }

    internal sealed class ExchangeCircleLocalJoinReply
    {
        public string LinkId { get; }
        public string InviterDeviceId { get; }
        public string InviterKem { get; }
        public string Scope { get; }
        public string BoxJson { get; }

        public ExchangeCircleLocalJoinReply(string linkId, string inviterDeviceId, string inviterKem, string scope, string boxJson)
        {
            LinkId = linkId ?? "";
            InviterDeviceId = inviterDeviceId ?? "";
            InviterKem = inviterKem ?? "";
            Scope = scope ?? "";
            BoxJson = boxJson ?? "";
        }

        public override string ToString() => "ExchangeCircleLocalJoinReply";
    }

    internal sealed class ExchangeCircleLocalJoinResult
    {
        public ExchangeCircleLocalHandoverOutcome Outcome { get; }
        public string ErrorToken { get; }
        public ExchangeCircleLocalJoinReply? Reply { get; }
        public bool Succeeded => Outcome == ExchangeCircleLocalHandoverOutcome.Ok && Reply != null;

        public ExchangeCircleLocalJoinResult(ExchangeCircleLocalHandoverOutcome outcome, string errorToken,
            ExchangeCircleLocalJoinReply? reply)
        {
            Outcome = outcome;
            ErrorToken = errorToken ?? "";
            Reply = reply;
        }
    }

    internal sealed class ExchangeCircleLocalUndoResult
    {
        public ExchangeCircleLocalUndoOutcome Outcome { get; }
        public uint Epoch { get; }
        public string RefusalCode { get; }
        public bool Succeeded => Outcome == ExchangeCircleLocalUndoOutcome.Undone;

        public ExchangeCircleLocalUndoResult(ExchangeCircleLocalUndoOutcome outcome, uint epoch = 0, string refusalCode = "")
        {
            Outcome = outcome;
            Epoch = epoch;
            RefusalCode = refusalCode ?? "";
        }
    }

    internal sealed class ExchangeCircleLocalCommitResult
    {
        public bool Succeeded { get; }
        public string Code { get; }
        public ExchangeCircleSecret? State { get; }
        public ExchangeCircleRecord? Record { get; }

        public ExchangeCircleLocalCommitResult(bool succeeded, string code, ExchangeCircleSecret? state = null, ExchangeCircleRecord? record = null)
        {
            Succeeded = succeeded;
            Code = code ?? "";
            State = state;
            Record = record;
        }
    }

    /// <summary>
    /// Wire-compatible same-PC same-user named pipe handover protocol (<c>fms-circle-handover-&lt;16 hex&gt;</c>),
    /// matching <c>Sza.ExchangeKit</c>'s <c>ExchangeCircleLocalPipe</c> without depending on <c>Sza.ExchangeKit</c>
    /// (<c>DEVICE-EXCHANGE</c> 1.43 section 67, <c>PERSONAL-ACCESS-CIRCLE-2026-12-26.md</c> section 8.3,
    /// <c>APP-COMMANDS</c> rule 15).
    /// </summary>
    internal static class ExchangeCircleLocalPipe
    {
        public const string NamePrefix = "fms-circle-handover-";
        public const int ProtocolVersion = 1;
        public const string RequestPrepareEnroll = "prepare-enroll";
        public const string RequestCircleLocalJoin = "circle-local-join";

        public const string ErrorBadRequest = "bad-request";
        public const string ErrorUntrustedPeer = "untrusted-peer";
        public const string ErrorNotReady = "not-ready";
        public const string ErrorUnsupported = "unsupported";
        public const string ErrorScopeMismatch = "scope-mismatch";
        public const string ErrorKeyChanged = "key-changed";
        public const string ErrorSealFailed = "seal-failed";
        public const string ErrorUnavailable = "unavailable";

        public const int MaxRequestBytes = 16384;
        public const int MaxReplyBytes = 131072;
        public const int ReadTimeoutMs = 5000;
        public const int HandlerTimeoutMs = 20000;

        private const uint ProcessQueryLimitedInformation = 0x1000;
        private const uint TokenQuery = 0x0008;

        public static string NameForSid(string? sid)
        {
            byte[] hash = ExchangeCircle.Sha256(Encoding.UTF8.GetBytes(sid ?? ""));
            return NamePrefix + ExchangeCircle.ToLowerHex(hash).Substring(0, 16);
        }

        public static string CurrentUserSid()
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            return identity.User?.Value ?? "";
        }

        public static uint CurrentSessionId()
        {
            uint sessionId = 0;
            return ProcessIdToSessionId(GetCurrentProcessId(), ref sessionId) ? sessionId : uint.MaxValue;
        }

        public static string PipeName() => NameForSid(CurrentUserSid());

        internal static PipeSecurity BuildSecurity()
        {
            var security = new PipeSecurity();
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
            {
                if (identity.User != null)
                    security.AddAccessRule(new PipeAccessRule(identity.User, PipeAccessRights.FullControl, AccessControlType.Allow));
            }
            security.AddAccessRule(new PipeAccessRule(
                new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
                PipeAccessRights.FullControl,
                AccessControlType.Deny));
            return security;
        }

        /// <summary>Verifies the connected peer process belongs to BOTH the same Windows user SID and the same session ID.</summary>
        internal static bool VerifyPeerSameUserAndSession(PipeStream? pipe)
        {
            if (pipe == null) return false;
            uint peerProcessId = 0;
            if (pipe is NamedPipeServerStream server)
            {
                if (!GetNamedPipeClientProcessId(server.SafePipeHandle, ref peerProcessId)) return false;
            }
            else if (pipe is NamedPipeClientStream client)
            {
                if (!GetNamedPipeServerProcessId(client.SafePipeHandle, ref peerProcessId)) return false;
            }
            else
            {
                return false;
            }

            if (peerProcessId == 0) return false;
            uint peerSession = 0;
            if (!ProcessIdToSessionId(peerProcessId, ref peerSession)) return false;
            uint ownSession = CurrentSessionId();
            if (ownSession == uint.MaxValue || peerSession != ownSession) return false;

            IntPtr process = OpenProcess(ProcessQueryLimitedInformation, inheritHandle: false, unchecked((int)peerProcessId));
            if (process == IntPtr.Zero) return false;
            try
            {
                IntPtr token = IntPtr.Zero;
                if (!OpenProcessToken(process, TokenQuery, ref token)) return false;
                try
                {
                    using var identity = new WindowsIdentity(token);
                    string peerSid = identity.User?.Value ?? "";
                    string ownSid = CurrentUserSid();
                    return peerSid.Length > 0 && ownSid.Length > 0
                        && string.Equals(peerSid, ownSid, StringComparison.OrdinalIgnoreCase);
                }
                finally
                {
                    CloseHandle(token);
                }
            }
            catch (Exception ex) when (ex is ArgumentException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                return false;
            }
            finally
            {
                CloseHandle(process);
            }
        }

        public static async Task<string?> ReadLineAsync(Stream stream, int maxBytes, CancellationToken ct)
        {
            using var ms = new MemoryStream();
            var buffer = new byte[4096];
            int newline;
            do
            {
                int read = await stream.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false);
                if (read == 0)
                {
                    if (ms.Length == 0) return null;
                    break;
                }
                newline = Array.IndexOf(buffer, (byte)'\n', 0, read);
                int count = newline >= 0 ? newline : read;
                if (checked(ms.Length + count) > maxBytes)
                    throw new InvalidDataException("line too long");
                ms.Write(buffer, 0, count);
            }
            while (newline < 0);
            return Encoding.UTF8.GetString(ms.ToArray());
        }

        public static async Task WriteLineAsync(Stream stream, string line, CancellationToken ct)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(line + "\n");
            await stream.WriteAsync(bytes, 0, bytes.Length, ct).ConfigureAwait(false);
            if (!(stream is PipeStream))
                await stream.FlushAsync(ct).ConfigureAwait(false);
        }

        public static string BuildReply(bool ok, string? errorToken, string? rawDataJson)
        {
            var sb = new StringBuilder(rawDataJson != null ? rawDataJson.Length + 48 : 48);
            sb.Append("{\"ok\":").Append(ok ? "true" : "false");
            sb.Append(",\"error\":");
            ExchangeJson.WriteString(sb, errorToken ?? "");
            if (rawDataJson != null)
                sb.Append(",\"data\":").Append(rawDataJson);
            sb.Append('}');
            return sb.ToString();
        }

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentProcessId();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, ref uint serverProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, ref uint clientProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool ProcessIdToSessionId(uint processId, ref uint sessionId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr process, uint desiredAccess, ref IntPtr token);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);
    }

    /// <summary>Client half of the same-PC same-user circle handover pipe (auto-join when a sibling app is already linked).</summary>
    internal sealed class ExchangeCircleLocalHandoverClient
    {
        private readonly string _pipeName;
        private readonly int _connectTimeoutMs;
        private readonly Func<PipeStream, bool> _peerVerifier;

        public ExchangeCircleLocalHandoverClient(string? pipeName = null, int connectTimeoutMs = 1000,
            Func<PipeStream, bool>? peerVerifier = null)
        {
            _pipeName = string.IsNullOrEmpty(pipeName) ? ExchangeCircleLocalPipe.PipeName() : pipeName!;
            _connectTimeoutMs = Math.Max(200, connectTimeoutMs);
            _peerVerifier = peerVerifier ?? ExchangeCircleLocalPipe.VerifyPeerSameUserAndSession;
        }

        public async Task<ExchangeCircleLocalEnrollResult> RequestEnrollInfoAsync(CancellationToken ct)
        {
            string req = "{\"v\":1,\"type\":\"prepare-enroll\"}";
            (ExchangeCircleLocalHandoverOutcome outcome, string error, Dictionary<string, object>? data) =
                await SendAsync(req, 15000, ct).ConfigureAwait(false);
            if (outcome != ExchangeCircleLocalHandoverOutcome.Ok || data == null)
                return new ExchangeCircleLocalEnrollResult(outcome, error, null);

            string endpoint = Str(data, "endpoint");
            string fingerprint = Str(data, "fingerprint");
            string login = Str(data, "login");
            string pairingCode = Str(data, "pairingCode");
            if (endpoint.Length == 0 || login.Length == 0 || pairingCode.Length == 0)
                return new ExchangeCircleLocalEnrollResult(ExchangeCircleLocalHandoverOutcome.Malformed, "", null);
            return new ExchangeCircleLocalEnrollResult(ExchangeCircleLocalHandoverOutcome.Ok, "",
                new ExchangeCircleLocalEnrollInfo(endpoint, fingerprint, login, pairingCode));
        }

        public async Task<ExchangeCircleLocalJoinResult> RequestLocalJoinAsync(string deviceId, string e2eKem,
            IEnumerable<string>? capabilities, string? expectedScope, CancellationToken ct)
        {
            var sb = new StringBuilder(256);
            sb.Append("{\"v\":1,\"type\":\"circle-local-join\",\"deviceId\":");
            ExchangeJson.WriteString(sb, deviceId ?? "");
            sb.Append(",\"e2eKem\":");
            ExchangeJson.WriteString(sb, e2eKem ?? "");
            sb.Append(",\"capabilities\":[");
            if (capabilities != null)
            {
                bool first = true;
                foreach (string cap in capabilities)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    ExchangeJson.WriteString(sb, cap);
                }
            }
            sb.Append(']');
            if (!string.IsNullOrEmpty(expectedScope))
            {
                sb.Append(",\"scope\":");
                ExchangeJson.WriteString(sb, expectedScope!);
            }
            sb.Append('}');

            (ExchangeCircleLocalHandoverOutcome outcome, string error, Dictionary<string, object>? data) =
                await SendAsync(sb.ToString(), 15000, ct).ConfigureAwait(false);
            if (outcome != ExchangeCircleLocalHandoverOutcome.Ok || data == null)
                return new ExchangeCircleLocalJoinResult(outcome, error, null);

            string linkId = Str(data, "linkId");
            string inviterDeviceId = Str(data, "inviterDeviceId");
            string inviterKem = Str(data, "inviterKem");
            string scope = Str(data, "scope");
            if (linkId.Length == 0 || inviterDeviceId.Length == 0 || inviterKem.Length == 0
                || !data.TryGetValue("box", out object? boxObj) || !(boxObj is Dictionary<string, object>))
                return new ExchangeCircleLocalJoinResult(ExchangeCircleLocalHandoverOutcome.Malformed, "", null);

            string boxJson = new JavaScriptSerializer { MaxJsonLength = ExchangeCircleLocalPipe.MaxReplyBytes }.Serialize(boxObj);
            return new ExchangeCircleLocalJoinResult(ExchangeCircleLocalHandoverOutcome.Ok, "",
                new ExchangeCircleLocalJoinReply(linkId, inviterDeviceId, inviterKem, scope, boxJson));
        }

        public static ExchangeCircleLocalCommitResult VerifyAndCommitLocalJoin(ExchangeCircleLocalJoinReply reply,
            byte[] scopeBytes, ExchangeAccountEntry entry, ExchangeDeviceKey ownKey, IExchangeCircleSecretStore circleStore)
        {
            if (reply == null || string.IsNullOrEmpty(reply.BoxJson) || scopeBytes == null || scopeBytes.Length == 0)
                return new ExchangeCircleLocalCommitResult(false, ExchangeCodes.SealedFailed);

            byte[]? inviterKemRaw = ExchangeClipboardService.DecodeKem(reply.InviterKem);
            if (inviterKemRaw == null || !ExchangeDeviceKey.IsValidPublicPoint(inviterKemRaw))
                return new ExchangeCircleLocalCommitResult(false, ExchangeCodes.SealedFailed);

            if (!ExchangeCircleLink.TryOpenJoinBoxWithPinnedKey(reply.BoxJson, reply.LinkId,
                ExchangeCircleLink.JoinMethodLocal, reply.InviterDeviceId, inviterKemRaw, expectedProof32: null,
                entry.DeviceId, ownKey, out ExchangeCircleJoinPayload? payload, out string failure) || payload == null)
                return new ExchangeCircleLocalCommitResult(false, failure == "untrusted-sender" || failure == "untrusted-key"
                    ? ExchangeCodes.KeyChanged : ExchangeCodes.SealedFailed);

            if (!ExchangeCircleWorkflow.TryPinKey(entry, reply.InviterDeviceId, reply.InviterKem))
                return new ExchangeCircleLocalCommitResult(false, ExchangeCodes.KeyChanged);

            var state = new ExchangeCircleSecret
            {
                CircleId = payload.CircleId,
                CircleSecret = payload.CircleSecret,
                Epoch = payload.Epoch,
                VerifiedMemberIds = new List<string> { reply.InviterDeviceId },
            };
            circleStore.Save(entry.Id, state);
            ExchangeCircleRecord record = ExchangeCircleWorkflow.BuildOwnRecord(state, scopeBytes, entry.DeviceId, ownKey.PublicKem);
            return new ExchangeCircleLocalCommitResult(true, "", state, record);
        }

        public static async Task<ExchangeCircleLocalCommitResult> CompleteLocalJoinAsync(ExchangeClient client,
            ExchangeSession session, ExchangeCircleLocalJoinReply reply, ExchangeAccountEntry entry,
            ExchangeDeviceKey ownKey, IExchangeCircleSecretStore circleStore, CancellationToken ct)
        {
            byte[] scope = ExchangeCircleWorkflow.ScopeBytesOf(entry, session.Welcome);
            ExchangeCircleLocalCommitResult committed = VerifyAndCommitLocalJoin(reply, scope, entry, ownKey, circleStore);
            if (!committed.Succeeded) return committed;
            ExchangeOutcome<bool> put = await client.CircleRecordPutAsync(session, committed.Record, ct).ConfigureAwait(false);
            if (!put.Ok) return new ExchangeCircleLocalCommitResult(false, put.Code, committed.State, committed.Record);
            return committed;
        }

        /// <summary>
        /// Undoes a same-PC local join: rotates <c>circleSecret</c> to <c>E+1</c> excluding self, deletes local
        /// circle state, and revokes self on the server.
        /// </summary>
        public static async Task<ExchangeCircleLocalUndoResult> UndoLocalJoinAsync(ExchangeClient client,
            ExchangeSession session, ExchangeAccountEntry entry, ExchangeDeviceKey ownKey,
            IExchangeCircleSecretStore circleStore, CancellationToken ct, DateTime? utcNow = null)
        {
            ExchangeCircleSecret? state = circleStore.Load(entry.Id);
            if (state == null)
                return new ExchangeCircleLocalUndoResult(ExchangeCircleLocalUndoOutcome.NoCircleState);
            if (state.Epoch >= ExchangeCircle.MaxEpoch)
                return new ExchangeCircleLocalUndoResult(ExchangeCircleLocalUndoOutcome.EpochOverflow, state.Epoch);

            ExchangeOutcome<List<ExchangePeer>> listed = await client.ListAsync(session, ct).ConfigureAwait(false);
            IReadOnlyList<ExchangePeer> peers = listed.Ok && listed.Value != null
                ? listed.Value
                : new List<ExchangePeer>();
            byte[] scope = ExchangeCircleWorkflow.ScopeBytesOf(entry, session.Welcome);
            List<ExchangeE2eRecipient> remaining = ExchangeCircleWorkflow.CollectVerifiedRecipients(
                entry, state, scope, peers, entry.DeviceId);

            uint nextEpoch = state.Epoch + 1;
            byte[] newSecretRaw = new byte[ExchangeCircle.CircleSecretSize];
            try
            {
                ExchangeE2e.FillRandom(newSecretRaw);
                if (remaining.Count > 0)
                {
                    var payload = new ExchangeCircleSecretPayload
                    {
                        Version = ExchangeCircle.CircleVersion,
                        CircleId = state.CircleId,
                        Epoch = nextEpoch,
                        PrevEpoch = state.Epoch,
                        CircleSecret = ExchangeE2e.Base64UrlEncode(newSecretRaw),
                        RemovedDeviceIds = new List<string> { entry.DeviceId },
                        IssuedAt = ExchangeCircleWorkflow.UtcIsoNow(utcNow),
                    };
                    string boxJson;
                    try
                    {
                        boxJson = ExchangeCircleRotation.SealSecretBox(payload, entry.DeviceId, ownKey, remaining, out _);
                    }
                    catch (Exception ex) when (ex is ArgumentException || ex is InvalidDataException || ex is System.Security.Cryptography.CryptographicException)
                    {
                        return new ExchangeCircleLocalUndoResult(ExchangeCircleLocalUndoOutcome.SealFailed, state.Epoch);
                    }
                    string boxId = ExchangeEnrollment.NewDeviceId();
                    List<string> toIds = remaining.Select(r => r.DeviceId).ToList();
                    ExchangeOutcome<ExchangeCircleOk> put = await client.CircleBoxPutAsync(session, boxId,
                        ExchangeWire.CircleBoxKindSecret, nextEpoch.ToString(CultureInfo.InvariantCulture),
                        nextEpoch, toIds, boxJson, ct).ConfigureAwait(false);
                    if (!put.Ok)
                        return new ExchangeCircleLocalUndoResult(ExchangeCircleLocalUndoOutcome.BoxPutFailed, state.Epoch, put.Code);
                }
            }
            finally
            {
                ExchangeE2e.Wipe(newSecretRaw);
            }

            circleStore.Delete(entry.Id);
            try
            {
                await session.Connection.SendAsync(ExchangeMembers.Revoke(entry.DeviceId), ct).ConfigureAwait(false);
                await session.Connection.Stream.FlushAsync(ct).ConfigureAwait(false);
                return new ExchangeCircleLocalUndoResult(ExchangeCircleLocalUndoOutcome.Undone, nextEpoch);
            }
            catch (Exception ex) when (ExchangeClient.IsNetworkFailure(ex))
            {
                return new ExchangeCircleLocalUndoResult(ExchangeCircleLocalUndoOutcome.RevokeFailed, nextEpoch,
                    ExchangeClient.CodeOf(ex, session.Connection, ct, true));
            }
        }

        private async Task<(ExchangeCircleLocalHandoverOutcome Outcome, string ErrorToken, Dictionary<string, object>? Data)> SendAsync(
            string requestJson, int timeoutMs, CancellationToken ct)
        {
            using var timeout = new CancellationTokenSource(Math.Max(250, timeoutMs));
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            try
            {
                using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                try
                {
                    await pipe.ConnectAsync(_connectTimeoutMs, linked.Token).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    return (ExchangeCircleLocalHandoverOutcome.NotRunning, "", null);
                }

                if (!_peerVerifier(pipe))
                    return (ExchangeCircleLocalHandoverOutcome.UntrustedPeer, ExchangeCircleLocalPipe.ErrorUntrustedPeer, null);

                await ExchangeCircleLocalPipe.WriteLineAsync(pipe, requestJson, linked.Token).ConfigureAwait(false);
                string? line = await ExchangeCircleLocalPipe.ReadLineAsync(pipe, ExchangeCircleLocalPipe.MaxReplyBytes, linked.Token).ConfigureAwait(false);
                if (line == null)
                    return (ExchangeCircleLocalHandoverOutcome.Malformed, "", null);
                return ParseReply(line);
            }
            catch (OperationCanceledException)
            {
                return (ct.IsCancellationRequested ? ExchangeCircleLocalHandoverOutcome.Cancelled : ExchangeCircleLocalHandoverOutcome.TimedOut, "", null);
            }
            catch (InvalidDataException)
            {
                return (ExchangeCircleLocalHandoverOutcome.Malformed, "", null);
            }
            catch (IOException)
            {
                return (ExchangeCircleLocalHandoverOutcome.NotRunning, "", null);
            }
        }

        private static (ExchangeCircleLocalHandoverOutcome Outcome, string ErrorToken, Dictionary<string, object>? Data) ParseReply(string line)
        {
            try
            {
                var serializer = new JavaScriptSerializer { MaxJsonLength = ExchangeCircleLocalPipe.MaxReplyBytes, RecursionLimit = 12 };
                if (!(serializer.DeserializeObject(line) is Dictionary<string, object> root))
                    return (ExchangeCircleLocalHandoverOutcome.Malformed, "", null);
                bool ok = root.TryGetValue("ok", out object? okObj) && okObj is bool flag && flag;
                string error = Str(root, "error");
                Dictionary<string, object>? data = root.TryGetValue("data", out object? dataObj) ? dataObj as Dictionary<string, object> : null;
                return (ok ? ExchangeCircleLocalHandoverOutcome.Ok : ExchangeCircleLocalHandoverOutcome.Refused, error, data);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is FormatException)
            {
                return (ExchangeCircleLocalHandoverOutcome.Malformed, "", null);
            }
        }

        private static string Str(Dictionary<string, object> map, string key)
            => map.TryGetValue(key, out object? val) && val is string s ? s : "";

        public override string ToString() => "ExchangeCircleLocalHandoverClient";
    }

    /// <summary>Server half of the same-PC same-user circle handover pipe (when CyrFlip is the first linked program on this PC).</summary>
    internal sealed class ExchangeCircleLocalHandoverServer : IDisposable
    {
        private const int MaxInstances = 4;

        private readonly string _pipeName;
        private readonly ExchangeAccountEntry _entry;
        private readonly Func<ExchangeDeviceKey?> _loadOwnKey;
        private readonly IExchangeCircleSecretStore _circleStore;
        private readonly Func<byte[]> _getScope;
        private readonly Func<CancellationToken, Task<ExchangeCircleLocalEnrollInfo?>>? _prepareEnrollAsync;
        private readonly Func<PipeStream, bool> _peerVerifier;
        private readonly Func<DateTime> _utcClock;
        private readonly Action<string> _log;
        private readonly Action<string>? _onSiblingJoined;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private NamedPipeServerStream? _first;
        private Task? _loop;
        private bool _disposed;

        public string PipeName => _pipeName;

        public ExchangeCircleLocalHandoverServer(ExchangeAccountEntry entry, Func<ExchangeDeviceKey?> loadOwnKey,
            IExchangeCircleSecretStore circleStore, Func<byte[]> getScope, string? pipeName = null,
            Func<CancellationToken, Task<ExchangeCircleLocalEnrollInfo?>>? prepareEnrollAsync = null,
            Func<PipeStream, bool>? peerVerifier = null, Func<DateTime>? utcClock = null,
            Action<string>? log = null, Action<string>? onSiblingJoined = null)
        {
            _entry = entry ?? throw new ArgumentNullException(nameof(entry));
            _loadOwnKey = loadOwnKey ?? throw new ArgumentNullException(nameof(loadOwnKey));
            _circleStore = circleStore ?? throw new ArgumentNullException(nameof(circleStore));
            _getScope = getScope ?? throw new ArgumentNullException(nameof(getScope));
            _pipeName = string.IsNullOrEmpty(pipeName) ? ExchangeCircleLocalPipe.PipeName() : pipeName!;
            _prepareEnrollAsync = prepareEnrollAsync;
            _peerVerifier = peerVerifier ?? ExchangeCircleLocalPipe.VerifyPeerSameUserAndSession;
            _utcClock = utcClock ?? (() => DateTime.UtcNow);
            _log = log ?? (_ => { });
            _onSiblingJoined = onSiblingJoined;
        }

        private NamedPipeServerStream CreateInstance(bool first)
        {
#if NETFRAMEWORK
            // net48 rejects PipeOptions.FirstPipeInstance (added in .NET 7); keep PipeOptions.Asynchronous with CurrentUser-only ACL.
            return new NamedPipeServerStream(_pipeName, PipeDirection.InOut, MaxInstances,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 16384, 16384, ExchangeCircleLocalPipe.BuildSecurity());
#else
            PipeOptions options = PipeOptions.Asynchronous;
            if (first) options |= PipeOptions.FirstPipeInstance;
            return NamedPipeServerStreamAcl.Create(_pipeName, PipeDirection.InOut, MaxInstances,
                PipeTransmissionMode.Byte, options, 16384, 16384, ExchangeCircleLocalPipe.BuildSecurity());
#endif
        }

        public void Start()
        {
            if (_first != null) throw new InvalidOperationException("already started");
            try
            {
                _first = CreateInstance(first: true);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new IOException("The handover pipe name is already in use.", ex);
            }
            _loop = Task.Run(() => AcceptLoopAsync(_cts.Token));
        }

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            NamedPipeServerStream? current = _first;
            while (current != null && !ct.IsCancellationRequested)
            {
                bool failed = false;
                try
                {
#if NETFRAMEWORK
                    using (ct.Register(() => DisposeQuietly(current, "wait-cancel")))
                        await Task.Factory.FromAsync(current.BeginWaitForConnection, current.EndWaitForConnection, null).ConfigureAwait(false);
#else
                    await current.WaitForConnectionAsync(ct).ConfigureAwait(false);
#endif
                }
                catch (OperationCanceledException)
                {
                    DisposeQuietly(current, "accept-cancel");
                    return;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch (IOException ex)
                {
                    _log("circle handover accept error: " + ex.GetType().Name);
                    failed = true;
                }

                if (failed)
                {
                    DisposeQuietly(current, "accept-retry");
                    await Task.Delay(50, CancellationToken.None).ConfigureAwait(false);
                }
                else
                {
                    NamedPipeServerStream connected = current;
                    _ = Task.Run(() => ServeAsync(connected, ct));
                }

                if (ct.IsCancellationRequested) return;
                try
                {
                    current = CreateInstance(first: false);
                }
                catch (IOException ex)
                {
                    _log("circle handover recreate error: " + ex.GetType().Name);
                    return;
                }
            }
            if (current != null) DisposeQuietly(current, "accept-exit");
        }

        private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken ct)
        {
            using (pipe)
            using (var handlerCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                handlerCts.CancelAfter(ExchangeCircleLocalPipe.HandlerTimeoutMs);
                try
                {
                    if (!_peerVerifier(pipe))
                    {
                        _log("circle handover: refused untrusted peer");
                        await ExchangeCircleLocalPipe.WriteLineAsync(pipe,
                            ExchangeCircleLocalPipe.BuildReply(false, ExchangeCircleLocalPipe.ErrorUntrustedPeer, null),
                            handlerCts.Token).ConfigureAwait(false);
                        DrainQuietly(pipe);
                        return;
                    }

                    string? line;
                    using (var readCts = CancellationTokenSource.CreateLinkedTokenSource(handlerCts.Token))
                    {
                        readCts.CancelAfter(ExchangeCircleLocalPipe.ReadTimeoutMs);
                        line = await ExchangeCircleLocalPipe.ReadLineAsync(pipe, ExchangeCircleLocalPipe.MaxRequestBytes, readCts.Token).ConfigureAwait(false);
                    }
                    string reply = await HandleRequestAsync(line, handlerCts.Token).ConfigureAwait(false);
                    await ExchangeCircleLocalPipe.WriteLineAsync(pipe, reply, handlerCts.Token).ConfigureAwait(false);
                    DrainQuietly(pipe);
                }
                catch (Exception ex) when (ex is OperationCanceledException || ex is IOException || ex is InvalidDataException || ex is ObjectDisposedException)
                {
                    _log("circle handover serve ended: " + ex.GetType().Name);
                }
            }
        }

        private async Task<string> HandleRequestAsync(string? line, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(line))
                return ExchangeCircleLocalPipe.BuildReply(false, ExchangeCircleLocalPipe.ErrorBadRequest, null);
            Dictionary<string, object>? root;
            try
            {
                var serializer = new JavaScriptSerializer { MaxJsonLength = ExchangeCircleLocalPipe.MaxRequestBytes, RecursionLimit = 8 };
                root = serializer.DeserializeObject(line!) as Dictionary<string, object>;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is FormatException)
            {
                return ExchangeCircleLocalPipe.BuildReply(false, ExchangeCircleLocalPipe.ErrorBadRequest, null);
            }
            if (root == null)
                return ExchangeCircleLocalPipe.BuildReply(false, ExchangeCircleLocalPipe.ErrorBadRequest, null);
            if (!root.TryGetValue("v", out object? vObj) || !ExchangeCircle.TryReadUInt32(vObj, out uint version) || version != ExchangeCircleLocalPipe.ProtocolVersion)
                return ExchangeCircleLocalPipe.BuildReply(false, ExchangeCircleLocalPipe.ErrorBadRequest, null);
            if (!root.TryGetValue("type", out object? tObj) || !(tObj is string type))
                return ExchangeCircleLocalPipe.BuildReply(false, ExchangeCircleLocalPipe.ErrorBadRequest, null);

            if (string.Equals(type, ExchangeCircleLocalPipe.RequestPrepareEnroll, StringComparison.Ordinal))
                return await HandlePrepareEnrollAsync(ct).ConfigureAwait(false);
            if (string.Equals(type, ExchangeCircleLocalPipe.RequestCircleLocalJoin, StringComparison.Ordinal))
                return HandleLocalJoin(root);
            return ExchangeCircleLocalPipe.BuildReply(false, ExchangeCircleLocalPipe.ErrorBadRequest, null);
        }

        private async Task<string> HandlePrepareEnrollAsync(CancellationToken ct)
        {
            if (_prepareEnrollAsync == null)
                return ExchangeCircleLocalPipe.BuildReply(false, ExchangeCircleLocalPipe.ErrorUnavailable, null);
            using ExchangeCircleLocalEnrollInfo? info = await _prepareEnrollAsync(ct).ConfigureAwait(false);
            if (info == null || string.IsNullOrWhiteSpace(info.Endpoint) || string.IsNullOrWhiteSpace(info.Login) || string.IsNullOrWhiteSpace(info.PairingCode))
                return ExchangeCircleLocalPipe.BuildReply(false, ExchangeCircleLocalPipe.ErrorUnavailable, null);

            var sb = new StringBuilder(192);
            sb.Append("{\"endpoint\":");
            ExchangeJson.WriteString(sb, info.Endpoint);
            sb.Append(",\"fingerprint\":");
            ExchangeJson.WriteString(sb, info.Fingerprint);
            sb.Append(",\"login\":");
            ExchangeJson.WriteString(sb, info.Login);
            sb.Append(",\"pairingCode\":");
            ExchangeJson.WriteString(sb, info.PairingCode);
            sb.Append('}');
            return ExchangeCircleLocalPipe.BuildReply(true, "", sb.ToString());
        }

        private string HandleLocalJoin(Dictionary<string, object> root)
        {
            if (!root.TryGetValue("deviceId", out object? idObj) || !(idObj is string peerDeviceId))
                return ExchangeCircleLocalPipe.BuildReply(false, ExchangeCircleLocalPipe.ErrorBadRequest, null);
            if (!root.TryGetValue("e2eKem", out object? kemObj) || !(kemObj is string peerKem))
                return ExchangeCircleLocalPipe.BuildReply(false, ExchangeCircleLocalPipe.ErrorBadRequest, null);
            if (!root.TryGetValue("capabilities", out object? capsObj) || !(capsObj is IList capsList))
                return ExchangeCircleLocalPipe.BuildReply(false, ExchangeCircleLocalPipe.ErrorBadRequest, null);

            byte[]? idRaw = ExchangeE2e.Base64UrlDecode(peerDeviceId);
            if (peerDeviceId.Length != ExchangeCircle.CircleIdChars || idRaw == null || idRaw.Length != ExchangeCircle.CircleIdRawSize
                || string.Equals(peerDeviceId, _entry.DeviceId, StringComparison.Ordinal))
                return ExchangeCircleLocalPipe.BuildReply(false, ExchangeCircleLocalPipe.ErrorBadRequest, null);

            byte[]? peerKemRaw = ExchangeClipboardService.DecodeKem(peerKem);
            if (peerKemRaw == null || !ExchangeDeviceKey.IsValidPublicPoint(peerKemRaw))
                return ExchangeCircleLocalPipe.BuildReply(false, ExchangeCircleLocalPipe.ErrorBadRequest, null);

            bool hasE2e = false;
            bool hasCircle = false;
            foreach (object item in capsList)
            {
                if (item is string cap)
                {
                    if (string.Equals(cap, ExchangeWire.CapabilityE2e, StringComparison.Ordinal)) hasE2e = true;
                    else if (string.Equals(cap, ExchangeWire.CapabilityCircle, StringComparison.Ordinal)) hasCircle = true;
                }
            }
            if (!hasE2e || !hasCircle)
                return ExchangeCircleLocalPipe.BuildReply(false, ExchangeCircleLocalPipe.ErrorUnsupported, null);

            byte[] scopeBytes = _getScope();
            if (scopeBytes == null || scopeBytes.Length == 0)
                return ExchangeCircleLocalPipe.BuildReply(false, ExchangeCircleLocalPipe.ErrorNotReady, null);
            string scopeText = Encoding.UTF8.GetString(scopeBytes);
            if (root.TryGetValue("scope", out object? scopeObj) && scopeObj is string requestedScope
                && requestedScope.Length > 0 && !string.Equals(requestedScope, scopeText, StringComparison.Ordinal))
                return ExchangeCircleLocalPipe.BuildReply(false, ExchangeCircleLocalPipe.ErrorScopeMismatch, null);

            ExchangeCircleSecret? state = _circleStore.Load(_entry.Id);
            if (state == null)
                return ExchangeCircleLocalPipe.BuildReply(false, ExchangeCircleLocalPipe.ErrorNotReady, null);

            using ExchangeDeviceKey? ownKey = _loadOwnKey();
            if (ownKey == null)
                return ExchangeCircleLocalPipe.BuildReply(false, ExchangeCircleLocalPipe.ErrorNotReady, null);

            if (!ExchangeCircleWorkflow.TryPinKey(_entry, peerDeviceId, peerKem))
                return ExchangeCircleLocalPipe.BuildReply(false, ExchangeCircleLocalPipe.ErrorKeyChanged, null);

            string linkId = ExchangeEnrollment.NewDeviceId();
            string boxJson;
            try
            {
                var payload = new ExchangeCircleJoinPayload
                {
                    Version = ExchangeCircle.CircleVersion,
                    LinkId = linkId,
                    Method = ExchangeCircleLink.JoinMethodLocal,
                    CircleId = state.CircleId,
                    Epoch = state.Epoch,
                    CircleSecret = state.CircleSecret,
                    Proof = null, // proof omitted for local handover (section 8.3)
                    IssuedAt = ExchangeCircleWorkflow.UtcIsoNow(_utcClock()),
                };
                boxJson = ExchangeCircleLink.SealJoinBox(payload, _entry.DeviceId, ownKey,
                    new ExchangeE2eRecipient(peerDeviceId, peerKemRaw));
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidDataException || ex is System.Security.Cryptography.CryptographicException)
            {
                _log("circle handover seal failed: " + ex.GetType().Name);
                return ExchangeCircleLocalPipe.BuildReply(false, ExchangeCircleLocalPipe.ErrorSealFailed, null);
            }

            if (!state.VerifiedMemberIds.Contains(peerDeviceId, StringComparer.Ordinal))
            {
                state.VerifiedMemberIds.Add(peerDeviceId);
                _circleStore.Save(_entry.Id, state);
            }

            var sb = new StringBuilder(boxJson.Length + 256);
            sb.Append("{\"linkId\":");
            ExchangeJson.WriteString(sb, linkId);
            sb.Append(",\"inviterDeviceId\":");
            ExchangeJson.WriteString(sb, _entry.DeviceId);
            sb.Append(",\"inviterKem\":");
            ExchangeJson.WriteString(sb, ownKey.PublicKemBase64Url);
            sb.Append(",\"scope\":");
            ExchangeJson.WriteString(sb, scopeText);
            sb.Append(",\"box\":").Append(boxJson).Append('}');

            _log("circle handover: issued local join box for " + ExchangeCircle.HashPrefix8(peerDeviceId));
            _onSiblingJoined?.Invoke(peerDeviceId);
            return ExchangeCircleLocalPipe.BuildReply(true, "", sb.ToString());
        }

        private void DrainQuietly(NamedPipeServerStream pipe)
        {
            try { pipe.WaitForPipeDrain(); }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is InvalidOperationException)
            {
                _log("circle handover drain: " + ex.GetType().Name);
            }
        }

        private void DisposeQuietly(IDisposable resource, string step)
        {
            try { resource.Dispose(); }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
            {
                _log("circle handover dispose (" + step + "): " + ex.GetType().Name);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _cts.Cancel(); }
            catch (ObjectDisposedException ex) { _log("circle handover cancel: " + ex.GetType().Name); }
            if (_first != null) DisposeQuietly(_first, "first");
            try { _loop?.Wait(1500); }
            catch (Exception ex) when (ex is AggregateException || ex is OperationCanceledException)
            {
                _log("circle handover loop wait: " + ex.GetType().Name);
            }
            _cts.Dispose();
        }

        public override string ToString() => "ExchangeCircleLocalHandoverServer";
    }
}
