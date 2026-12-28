using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CyrFlip
{
    /// <summary>The answer to an operation: ok, or a code of <see cref="ExchangeCodes"/> that names why not.</summary>
    internal class ExchangeOutcome
    {
        public bool Ok => Code.Length == 0;
        public string Code { get; set; } = "";

        /// <summary>The trust verdict when the failure is about the server's certificate.</summary>
        public ExchangeTrustResult? Trust { get; set; }

        public static ExchangeOutcome<T> Success<T>(T value) => new ExchangeOutcome<T> { Value = value };
        public static ExchangeOutcome<T> Fail<T>(string code, ExchangeTrustResult? trust = null)
            => new ExchangeOutcome<T> { Code = code, Trust = trust };
    }

    internal sealed class ExchangeOutcome<T> : ExchangeOutcome
    {
        public T? Value { get; set; }
    }

    /// <summary>What <c>welcome</c> or <c>enrolled</c> says (<c>DEVICE-EXCHANGE</c> 7.2).</summary>
    internal sealed class ExchangeWelcome
    {
        public string Account = "";
        public string AccountKind = ExchangeAccountEntry.KindMember;
        public List<string> Features = new List<string>();
        public string ServerVersion = "";
        /// <summary>Only on <c>enrolled</c>. A secret: it goes to the secret store and nowhere else.</summary>
        public string DeviceToken = "";
        /// <summary>The keepalive interval the server accepted (7.3); -1 when <c>welcome</c> named none.</summary>
        public long KeepaliveSeconds = -1;
        /// <summary>The server's advertised <c>publicEndpoint</c> (section 5.5), or empty when absent.</summary>
        public string PublicEndpoint = "";
        /// <summary>Optional <c>circleBoxesPerAccount</c> limit advertised by a <c>circle</c> server; -1 when absent.</summary>
        public long CircleBoxesPerAccount = -1;
        /// <summary>Optional <c>circleBytesPerAccount</c> limit advertised by a <c>circle</c> server; -1 when absent.</summary>
        public long CircleBytesPerAccount = -1;

        public bool Has(string feature) => Features.Contains(feature);
        public bool IsGuest => AccountKind == ExchangeAccountEntry.KindGuest;
        /// <summary>True when this <c>member</c> server lists both <c>sealed</c> and <c>circle</c> (section 7.1).</summary>
        public bool SupportsCircle => !IsGuest && Has(ExchangeWire.FeatureSealed) && Has(ExchangeWire.FeatureCircle);

        internal static ExchangeWelcome From(ExchangeFrame f)
        {
            var w = new ExchangeWelcome
            {
                Account = f.Str("account"),
                AccountKind = f.Str("accountKind") == ExchangeAccountEntry.KindGuest ? ExchangeAccountEntry.KindGuest : ExchangeAccountEntry.KindMember,
                ServerVersion = f.Str("serverVersion"),
                DeviceToken = f.Str("deviceToken"),
                KeepaliveSeconds = f.Long("keepaliveSeconds"),
                PublicEndpoint = f.Str("publicEndpoint"),
                CircleBoxesPerAccount = f.Long("circleBoxesPerAccount"),
                CircleBytesPerAccount = f.Long("circleBytesPerAccount"),
            };
            w.Features.AddRange(f.Strings("features"));
            return w;
        }
    }

    /// <summary>A device of the account as the directory lists it (6.1), reduced to what sealing needs.</summary>
    internal sealed class ExchangePeer
    {
        public string DeviceId = "";
        public string Name = "";
        /// <summary>The record declares <c>e2e-v1</c>.</summary>
        public bool Capable;
        /// <summary>The record declares <c>command-v1</c> - a device the controller half may ask (REMOTE-CONTROL rule 14).</summary>
        public bool CommandCapable;
        /// <summary>The record declares <c>schedule-v1</c> (DEVICE-EXCHANGE 1.15 item FQ).</summary>
        public bool ScheduleCapable;
        /// <summary>The record declares <c>circle-v1</c> (DEVICE-EXCHANGE 1.43 section 67).</summary>
        public bool CircleCapable;
        /// <summary>Parsed <c>circle</c> record member, or null when absent or invalid.</summary>
        public ExchangeCircleRecord? Circle;
        /// <summary><c>e2eKey.kem</c>, base64url, or empty when the record carries none.</summary>
        public string Kem = "";
        /// <summary><c>updatedAt</c> as UTC ticks; 0 when absent or unreadable.</summary>
        public long UpdatedAtUtcTicks;
        /// <summary>The roles the record declares (6.1, item EE); a note's box addresses only devices holding <c>notes</c> (item FI).</summary>
        public List<string> Roles = new List<string>();
        /// <summary><c>product</c> of the record (6.1): the wire value, named for a person by item CX.</summary>
        public string Product = "";
        /// <summary><c>presence</c> is <c>online</c> (6.1, 7.3).</summary>
        public bool Online;
        /// <summary><c>lastSeen</c> as UTC ticks; 0 when absent or unreadable.</summary>
        public long LastSeenUtcTicks;

        public bool HasRole(string role) => Roles.Contains(role);
    }

    /// <summary>The members of <c>clipboard-state.value</c> and <c>clipboard-value</c> (items BU and DN).</summary>
    internal sealed class ExchangeValueHeader
    {
        public string ClipId = "";
        public string Kind = "";
        public long Size = -1;
        public string Sha256 = "";
        public string StoredAt = "";
        public string SourceDeviceId = "";
        public string SourceDeviceName = "";
        /// <summary>The <c>sealed</c> box as JSON text, or empty when the value carries none.</summary>
        public string BoxJson = "";

        internal static ExchangeValueHeader From(ExchangeFrame f) => new ExchangeValueHeader
        {
            ClipId = f.Str("clipId"),
            Kind = f.Str("kind"),
            Size = f.Long("size"),
            Sha256 = f.Str("sha256"),
            StoredAt = f.Str("storedAt"),
            SourceDeviceId = f.Str("sourceDeviceId"),
            SourceDeviceName = f.Str("sourceDeviceName"),
            BoxJson = f.JsonOf("sealed"),
        };
    }

    /// <summary>What <c>settings_saved</c> says (item EO).</summary>
    internal sealed class ExchangeStandardSaved
    {
        public long Version = -1;
        /// <summary>RFC 3339 in UTC, the server's clock at the accepted save.</summary>
        public string UpdatedAt = "";
    }

    /// <summary>What <c>settings_standard_payload</c> carries (item EO).</summary>
    internal sealed class ExchangeStandardPayload
    {
        public string AppId = "";
        /// <summary>-1 when absent or not an integer.</summary>
        public long FormatVersion = -1;
        public string Payload = "";
        public string UpdatedAt = "";
    }

    internal sealed class ExchangeEnrollRequest
    {
        public string Host = "";
        public int Port = ExchangeConnectionString.DefaultPort;
        public ExchangePin Pin = ExchangePin.None;
        public string Login = "";
        public string Password = "";
        public string PairingCode = "";
        public string DeviceId = "";
        public string DeviceName = "";
        public string DeviceKem = "";
        /// <summary>Declares <c>schedule-v1</c> beside <c>e2e-v1</c> when <c>ScheduledWorkerEnabled</c> is on (item IG).</summary>
        public bool DeclareSchedule;
        /// <summary>Optional <c>circle</c> record sent with <c>enroll</c> (section 7.1).</summary>
        public ExchangeCircleRecord? Circle;
    }

    /// <summary>An authenticated stream and what its <c>welcome</c> said.</summary>
    internal sealed class ExchangeSession : IDisposable
    {
        public ExchangeConnection Connection { get; }
        public ExchangeWelcome Welcome { get; }

        public ExchangeSession(ExchangeConnection connection, ExchangeWelcome welcome)
        {
            Connection = connection;
            Welcome = welcome;
        }

        /// <summary>
        /// The highest <c>notesRevision</c> an unsolicited <c>notes_changed</c> announced on this stream, -1 when none
        /// came (DEVICE-EXCHANGE 1.13, item FI). A hint to sync sooner, never the only reason to sync.
        /// </summary>
        public long NotesChangedRevision { get; internal set; } = -1;

        /// <summary>
        /// The latest pending count announced by an unsolicited <c>circle-box-arrived</c> hint on this stream, -1 when none came.
        /// </summary>
        public long CircleBoxArrivedCount { get; internal set; } = -1;

        /// <summary>Run once when the session ends: the release of its control-stream lease (<see cref="ExchangeControlLease"/>).</summary>
        internal Action? OnDispose { get; set; }

        public void Dispose()
        {
            Connection.Dispose();
            Action? release = OnDispose;
            OnDispose = null;
            release?.Invoke();
        }
    }

    /// <summary>
    /// One control stream per device (DEVICE-EXCHANGE 7.3: a new one replaces the old). Every on-demand stream of an entry
    /// holds a lease for its life; the resident stream of <see cref="ExchangeCommandListener"/> lets go while one is held
    /// and comes back when the last one ends (ticket CYRFLP-0140 A10). Thread-safe; <see cref="Changed"/> is raised outside
    /// the lock, on the thread that took or released.
    /// </summary>
    internal static class ExchangeControlLease
    {
        private static readonly object Gate = new object();
        private static readonly Dictionary<string, int> Held = new Dictionary<string, int>(StringComparer.Ordinal);

        /// <summary>An entry's lease count changed between zero and not zero; the argument is the entry's local id.</summary>
        public static event Action<string>? Changed;

        public static bool IsHeld(string entryId)
        {
            lock (Gate) return Held.TryGetValue(entryId, out int n) && n > 0;
        }

        /// <summary>Takes a lease; the action it returns releases it once (a second call does nothing).</summary>
        public static Action Take(string entryId)
        {
            bool first;
            lock (Gate)
            {
                Held.TryGetValue(entryId, out int n);
                Held[entryId] = n + 1;
                first = n == 0;
            }
            if (first) Changed?.Invoke(entryId);
            int released = 0;
            return () =>
            {
                if (Interlocked.Exchange(ref released, 1) != 0) return;
                bool last;
                lock (Gate)
                {
                    Held.TryGetValue(entryId, out int n);
                    last = n <= 1;
                    if (last) Held.Remove(entryId); else Held[entryId] = n - 1;
                }
                if (last) Changed?.Invoke(entryId);
            };
        }
    }

    /// <summary>
    /// The client of the exchange server wire for the subset a clipboard device needs (ticket S0074):
    /// <c>enroll</c>, <c>hello</c>, <c>list</c>, <c>revoke</c>, <c>clipboard-info</c>, <c>clipboard-put</c> and
    /// <c>clipboard-get</c>. It decides nothing about the content: sealing and opening belong to
    /// <see cref="ExchangeClipboardService"/>.
    ///
    /// <para>Every method returns an <see cref="ExchangeOutcome"/> and never throws for a network or protocol
    /// failure; a failure is a code. A person never reads the code (item DA) - <see cref="ExchangeMessages"/> does.</para>
    /// </summary>
    internal sealed class ExchangeClient
    {
        public const int MaxLoginChars = 256;
        public const int MaxPasswordBytes = 1024;
        public const int MaxPairingCodeChars = 64;
        public const int MaxDeviceNameChars = 64;

        private readonly IExchangeTransport _transport;
        private readonly string _productVersion;

        public ExchangeClient(IExchangeTransport? transport = null, string? productVersion = null)
        {
            _transport = transport ?? new TlsExchangeTransport();
            _productVersion = Clip(productVersion ?? SupportBundle.AppVersion(), 64);
        }

        // ---- before a password: what does the server's certificate say (BN, AD step 2) ----

        /// <summary>
        /// Opens TLS to the endpoint and sends not a byte (item BQ): the verdict of the trust rule, with both
        /// fingerprints, so the person can be shown what they are about to trust before a password exists.
        /// </summary>
        public async Task<ExchangeOutcome<ExchangeTrustResult>> ProbeAsync(string host, int port, ExchangePin pin, CancellationToken ct)
        {
            ExchangeConnection? conn = null;
            try
            {
                conn = await _transport.ConnectAsync(host, port, pin, true, ct).ConfigureAwait(false);
                return ExchangeOutcome.Success(conn.Trust);
            }
            catch (Exception ex) when (IsNetworkFailure(ex) || ex is ExchangeFailure)
            {
                return ExchangeOutcome.Fail<ExchangeTrustResult>(CodeOf(ex, conn, ct, afterHandshake: false));
            }
            finally { conn?.Dispose(); }
        }

        // ---- enroll: the one place a password is sent (5.2) ----

        public async Task<ExchangeOutcome<ExchangeWelcome>> EnrollAsync(ExchangeEnrollRequest r, CancellationToken ct)
        {
            // item BR: a credential that is empty, or that the wire would refuse by size, never leaves the program
            bool hasPassword = !string.IsNullOrEmpty(r.Password);
            bool hasPairingCode = !string.IsNullOrEmpty(r.PairingCode);
            if (r.Login.Length == 0 || (!hasPassword && !hasPairingCode) || r.DeviceId.Length == 0)
                return ExchangeOutcome.Fail<ExchangeWelcome>(ExchangeCodes.EmptyCredential);
            if (hasPassword && hasPairingCode)
                return ExchangeOutcome.Fail<ExchangeWelcome>(ExchangeCodes.BadCredentials);
            if (r.Login.Length > MaxLoginChars || HasControl(r.Login))
                return ExchangeOutcome.Fail<ExchangeWelcome>(ExchangeCodes.BadCredentials);
            if (hasPassword && (Encoding.UTF8.GetByteCount(r.Password) > MaxPasswordBytes || HasControl(r.Password)))
                return ExchangeOutcome.Fail<ExchangeWelcome>(ExchangeCodes.BadCredentials);
            if (hasPairingCode && !IsValidPairingCode(r.PairingCode))
                return ExchangeOutcome.Fail<ExchangeWelcome>(ExchangeCodes.BadCredentials);

            ExchangeConnection? conn = null;
            bool handshake = false;
            try
            {
                conn = await _transport.ConnectAsync(r.Host, r.Port, r.Pin, false, ct).ConfigureAwait(false);
                handshake = true;
                string deviceName = ExchangeDeviceName.NormalizeUserName(r.DeviceName);
                if (deviceName.Length == 0) deviceName = ExchangeDeviceName.DefaultName(Environment.MachineName);
                await conn.SendAsync(ExchangeMembers.Enroll(r.Login, r.Password, r.DeviceId,
                    deviceName,
                    _productVersion, r.DeviceKem, r.DeclareSchedule, r.PairingCode, r.Circle), ct).ConfigureAwait(false);
                ExchangeFrame? answer = await conn.ReceiveAsync(false, ct).ConfigureAwait(false);
                if (answer == null) return ExchangeOutcome.Fail<ExchangeWelcome>(ExchangeCodes.Unanswered);
                if (answer.Type == "refused") return ExchangeOutcome.Fail<ExchangeWelcome>(ReasonOf(answer));
                if (answer.Type != "enrolled" || answer.Str("deviceToken").Length == 0)
                    return ExchangeOutcome.Fail<ExchangeWelcome>(ExchangeCodes.Unanswered);
                return ExchangeOutcome.Success(ExchangeWelcome.From(answer));
            }
            catch (Exception ex) when (IsNetworkFailure(ex) || ex is ExchangeFailure)
            {
                return ExchangeOutcome.Fail<ExchangeWelcome>(CodeOf(ex, conn, ct, handshake), (ex as ExchangeFailure)?.Trust);
            }
            finally { conn?.Dispose(); }
        }

        // ---- an authenticated stream for an entry: hello, then welcome (5.2, 7.2) ----

        /// <summary>
        /// Opens a stream for <paramref name="entry"/> and says hello with its token. The entry is not changed:
        /// the caller applies <see cref="ExchangeSession.Welcome"/> and a renewed pin
        /// (<see cref="ExchangeConnection.Trust"/>) when it saves. A refusal that asks for the password
        /// comes back as its own code, never retried silently (item BR).
        /// </summary>
        public async Task<ExchangeOutcome<ExchangeSession>> OpenAsync(ExchangeAccountEntry entry, CancellationToken ct)
        {
            Action release = ExchangeControlLease.Take(entry.Id);
            ExchangeOutcome<ExchangeSession> opened = await OpenCoreAsync(entry, null, ct).ConfigureAwait(false);
            if (opened.Ok && opened.Value != null) opened.Value.OnDispose = release;
            else release();
            return opened;
        }

        /// <summary>
        /// The resident control stream of <see cref="ExchangeCommandListener"/>: <c>hello</c> with the keepalive proposal,
        /// and no lease - it is the stream the leases make way for.
        /// </summary>
        public Task<ExchangeOutcome<ExchangeSession>> OpenResidentAsync(ExchangeAccountEntry entry, int keepaliveSeconds, CancellationToken ct)
            => OpenCoreAsync(entry, keepaliveSeconds, ct);

        private async Task<ExchangeOutcome<ExchangeSession>> OpenCoreAsync(ExchangeAccountEntry entry, int? keepaliveSeconds, CancellationToken ct)
        {
            ExchangeSecret? secret = entry.LoadSecret();
            if (secret == null || secret.Token.Length == 0 || entry.DeviceId.Length == 0)
                return ExchangeOutcome.Fail<ExchangeSession>(ExchangeCodes.BadCredentials);

            ExchangeConnection? conn = null;
            bool handshake = false;
            try
            {
                conn = await _transport.ConnectAsync(entry.Host, entry.Port, entry.Pin, false, ct).ConfigureAwait(false);
                handshake = true;
                await conn.SendAsync(keepaliveSeconds.HasValue
                    ? ExchangeMembers.HelloResident(entry.DeviceId, secret.Token, _productVersion, keepaliveSeconds.Value)
                    : ExchangeMembers.Hello(entry.DeviceId, secret.Token, _productVersion), ct).ConfigureAwait(false);
                ExchangeFrame? answer = await conn.ReceiveAsync(false, ct).ConfigureAwait(false);
                if (answer == null) return CloseWith(conn, ExchangeCodes.Unanswered);
                if (answer.Type == "refused") return CloseWith(conn, ReasonOf(answer));
                if (answer.Type != "welcome") return CloseWith(conn, ExchangeCodes.Unanswered);

                var session = new ExchangeSession(conn, ExchangeWelcome.From(answer));
                conn = null; // the session owns it now
                return ExchangeOutcome.Success(session);
            }
            catch (Exception ex) when (IsNetworkFailure(ex) || ex is ExchangeFailure)
            {
                string code = CodeOf(ex, conn, ct, handshake);
                ExchangeTrustResult? trust = (ex as ExchangeFailure)?.Trust;
                conn?.Dispose();
                return ExchangeOutcome.Fail<ExchangeSession>(code, trust);
            }
        }

        private static ExchangeOutcome<ExchangeSession> CloseWith(ExchangeConnection conn, string code)
        {
            conn.Dispose();
            return ExchangeOutcome.Fail<ExchangeSession>(code);
        }

        // ---- the control stream: list and clipboard-info ----

        /// <summary>The devices of a <c>directory</c> frame, reduced to what sealing and the grants need.</summary>
        internal static List<ExchangePeer> PeersOf(ExchangeFrame directory)
        {
            var peers = new List<ExchangePeer>();
            foreach (ExchangeFrame d in directory.Objects("devices"))
            {
                ExchangeFrame? key = d.Obj("e2eKey");
                IReadOnlyList<string> caps = d.Strings("capabilities");
                string circleJson = d.JsonOf("circle");
                ExchangeCircleRecord? circleRecord = null;
                if (circleJson.Length > 0) ExchangeCircleRecord.TryParse(circleJson, out circleRecord);
                peers.Add(new ExchangePeer
                {
                    DeviceId = d.Str("deviceId"),
                    Name = d.Str("deviceName"),
                    Capable = caps.Contains(ExchangeWire.CapabilityE2e),
                    CommandCapable = caps.Contains(ExchangeWire.CapabilityCommand),
                    ScheduleCapable = caps.Contains(ExchangeWire.CapabilitySchedule),
                    CircleCapable = caps.Contains(ExchangeWire.CapabilityCircle),
                    Circle = circleRecord,
                    Kem = key != null && key.Long("v") == 1 ? key.Str("kem") : "",
                    UpdatedAtUtcTicks = TicksOf(d.Str("updatedAt")),
                    Roles = d.Strings("roles").ToList(),
                    Product = d.Str("product"),
                    Online = d.Str("presence") == "online",
                    LastSeenUtcTicks = TicksOf(d.Str("lastSeen")),
                });
            }
            return peers;
        }

        /// <summary><c>list</c>: the account's devices as the directory lists them right now (7.4).</summary>
        public async Task<ExchangeOutcome<List<ExchangePeer>>> ListAsync(ExchangeSession session, CancellationToken ct)
        {
            try
            {
                await session.Connection.SendAsync(ExchangeMembers.List(), ct).ConfigureAwait(false);
                ExchangeFrame? answer = await ReceiveAnswerAsync(session, ct, "directory").ConfigureAwait(false);
                if (answer == null) return ExchangeOutcome.Fail<List<ExchangePeer>>(ExchangeCodes.Unanswered);
                if (answer.Type == "refused") return ExchangeOutcome.Fail<List<ExchangePeer>>(ReasonOf(answer));

                return ExchangeOutcome.Success(PeersOf(answer));
            }
            catch (Exception ex) when (IsNetworkFailure(ex) || ex is ExchangeFailure)
            {
                return ExchangeOutcome.Fail<List<ExchangePeer>>(CodeOf(ex, session.Connection, ct, true));
            }
        }

        /// <summary><c>clipboard-info</c> (item BY): the value the clipboard holds, or null when it is empty.</summary>
        public async Task<ExchangeOutcome<ExchangeValueHeader?>> InfoAsync(ExchangeSession session, CancellationToken ct)
        {
            try
            {
                await session.Connection.SendAsync(ExchangeMembers.ClipboardInfo(), ct).ConfigureAwait(false);
                ExchangeFrame? answer = await ReceiveAnswerAsync(session, ct, "clipboard-state").ConfigureAwait(false);
                if (answer == null) return ExchangeOutcome.Fail<ExchangeValueHeader?>(ExchangeCodes.Unanswered);
                if (answer.Type == "refused") return ExchangeOutcome.Fail<ExchangeValueHeader?>(ReasonOf(answer));
                ExchangeFrame? value = answer.Obj("value");
                return ExchangeOutcome.Success<ExchangeValueHeader?>(value == null ? null : ExchangeValueHeader.From(value));
            }
            catch (Exception ex) when (IsNetworkFailure(ex) || ex is ExchangeFailure)
            {
                return ExchangeOutcome.Fail<ExchangeValueHeader?>(CodeOf(ex, session.Connection, ct, true));
            }
        }

        // ---- the settings standard on the control stream (DEVICE-EXCHANGE 1.12, items EN to ER) ----

        /// <summary>
        /// <c>settings_save_standard</c>: answered by <c>settings_saved</c> or <c>refused</c>. A stream that closes
        /// after the save was written is <see cref="ExchangeCodes.SaveUnconfirmed"/> - whether it was stored is not
        /// known, and a repeat is safe (item ER).
        /// </summary>
        public async Task<ExchangeOutcome<ExchangeStandardSaved>> SaveStandardAsync(ExchangeSession session, string payload, CancellationToken ct)
        {
            bool sent = false;
            try
            {
                await session.Connection.SendAsync(ExchangeMembers.SettingsSaveStandard(SettingsStandard.AppId,
                    SettingsStandard.FormatVersion, payload, DateTime.UtcNow), ct).ConfigureAwait(false);
                sent = true;
                ExchangeFrame? answer = await ReceiveAnswerAsync(session, ct, "settings_saved").ConfigureAwait(false);
                if (answer == null) return ExchangeOutcome.Fail<ExchangeStandardSaved>(ExchangeCodes.SaveUnconfirmed);
                if (answer.Type == "refused") return ExchangeOutcome.Fail<ExchangeStandardSaved>(ReasonOf(answer));
                return ExchangeOutcome.Success(new ExchangeStandardSaved { Version = answer.Long("version"), UpdatedAt = answer.Str("updatedAt") });
            }
            catch (Exception ex) when (IsNetworkFailure(ex) || ex is ExchangeFailure)
            {
                string code = CodeOf(ex, session.Connection, ct, true);
                return ExchangeOutcome.Fail<ExchangeStandardSaved>(sent && code == ExchangeCodes.Unanswered ? ExchangeCodes.SaveUnconfirmed : code);
            }
        }

        /// <summary><c>settings_get_standard</c>: answered by <c>settings_standard_payload</c> or <c>refused</c>; stores nothing.</summary>
        public async Task<ExchangeOutcome<ExchangeStandardPayload>> GetStandardAsync(ExchangeSession session, CancellationToken ct)
        {
            try
            {
                await session.Connection.SendAsync(ExchangeMembers.SettingsGetStandard(SettingsStandard.AppId), ct).ConfigureAwait(false);
                ExchangeFrame? answer = await ReceiveAnswerAsync(session, ct, "settings_standard_payload").ConfigureAwait(false);
                if (answer == null) return ExchangeOutcome.Fail<ExchangeStandardPayload>(ExchangeCodes.Unanswered);
                if (answer.Type == "refused") return ExchangeOutcome.Fail<ExchangeStandardPayload>(ReasonOf(answer));
                return ExchangeOutcome.Success(new ExchangeStandardPayload
                {
                    AppId = answer.Str("appId"),
                    FormatVersion = answer.Long("formatVersion"),
                    Payload = answer.Str("settingsPayload"),
                    UpdatedAt = answer.Str("updatedAt"),
                });
            }
            catch (Exception ex) when (IsNetworkFailure(ex) || ex is ExchangeFailure)
            {
                return ExchangeOutcome.Fail<ExchangeStandardPayload>(CodeOf(ex, session.Connection, ct, true));
            }
        }

        // ---- the notes store on the control stream (DEVICE-EXCHANGE 1.13, items FG to FM) ----

        /// <summary>
        /// <c>notes_list</c>: answered by <c>notes_changes</c> or <c>refused</c>. One page - the caller asks again
        /// from the last revision it received while <see cref="ExchangeNotesChanges.More"/> is set, passing
        /// <paramref name="full"/> true while continuing a <c>full</c> listing (item FW).
        /// </summary>
        public Task<ExchangeOutcome<ExchangeNotesChanges>> NotesListAsync(ExchangeSession session, long since, CancellationToken ct)
            => NotesListAsync(session, since, false, ct);

        /// <summary>
        /// <c>notes_list</c> with an explicit <c>full</c> continuation flag (DEVICE-EXCHANGE 1.17, item FW).
        /// </summary>
        public async Task<ExchangeOutcome<ExchangeNotesChanges>> NotesListAsync(ExchangeSession session, long since, bool full, CancellationToken ct)
        {
            try
            {
                await session.Connection.SendAsync(ExchangeMembers.NotesList(since, full), ct).ConfigureAwait(false);
                ExchangeFrame? answer = await ReceiveAnswerAsync(session, ct, "notes_changes").ConfigureAwait(false);
                if (answer == null) return ExchangeOutcome.Fail<ExchangeNotesChanges>(ExchangeCodes.Unanswered);
                if (answer.Type == "refused") return ExchangeOutcome.Fail<ExchangeNotesChanges>(ReasonOf(answer));
                return ExchangeOutcome.Success(ExchangeNotesChanges.From(answer));
            }
            catch (Exception ex) when (IsNetworkFailure(ex) || ex is ExchangeFailure)
            {
                return ExchangeOutcome.Fail<ExchangeNotesChanges>(CodeOf(ex, session.Connection, ct, true));
            }
        }

        /// <summary>
        /// <c>notes_put</c>: answered by <c>notes_stored</c>, or <c>refused</c>. A <c>note-conflict</c> is a success
        /// carrying the stored record (item FJ: resolved by the sync, never shown as a failure); every other refusal
        /// is its code. A stream that closes after the put was written is <see cref="ExchangeCodes.Unanswered"/>: the
        /// next <c>notes_list</c> tells whether it was stored.
        /// </summary>
        public async Task<ExchangeOutcome<ExchangeNotePutResult>> NotesPutAsync(ExchangeSession session, string noteId,
            long baseRevision, bool deleted, string? boxJson, CancellationToken ct)
        {
            try
            {
                await session.Connection.SendAsync(ExchangeMembers.NotesPut(noteId, baseRevision, deleted, boxJson), ct).ConfigureAwait(false);
                ExchangeFrame? answer = await ReceiveAnswerAsync(session, ct, "notes_stored").ConfigureAwait(false);
                if (answer == null) return ExchangeOutcome.Fail<ExchangeNotePutResult>(ExchangeCodes.Unanswered);
                if (answer.Type == "refused")
                {
                    if (answer.Str("reason") == ExchangeNotes.ReasonNoteConflict)
                    {
                        ExchangeFrame? current = answer.Obj("current");
                        return ExchangeOutcome.Success(new ExchangeNotePutResult
                        {
                            NoteId = noteId,
                            Conflict = current != null ? ExchangeNoteRecord.From(current) : null,
                            ConflictMissing = current == null,
                        });
                    }
                    return ExchangeOutcome.Fail<ExchangeNotePutResult>(ReasonOf(answer));
                }
                return ExchangeOutcome.Success(new ExchangeNotePutResult
                {
                    NoteId = answer.Str("noteId"),
                    Revision = answer.Long("revision"),
                    StoredAt = answer.Str("storedAt"),
                });
            }
            catch (Exception ex) when (IsNetworkFailure(ex) || ex is ExchangeFailure)
            {
                return ExchangeOutcome.Fail<ExchangeNotePutResult>(CodeOf(ex, session.Connection, ct, true));
            }
        }

        // ---- the data streams (items BW and BY) ----

        /// <summary>
        /// <c>clipboard-put</c> of a sealed value. <paramref name="writeSealedBytes"/> is called once the server
        /// said <c>clipboard-ready</c> and must write <b>exactly</b> <paramref name="sealedSize"/> raw bytes to the
        /// stream it is given - no frames, no chunk headers. The put succeeded only on <c>clipboard-stored</c>.
        /// </summary>
        public async Task<ExchangeOutcome<ExchangeValueHeader>> PutSealedAsync(ExchangeAccountEntry entry,
            string boxJson, long sealedSize, Action<Stream> writeSealedBytes, Func<ExchangeWelcome, string?> precheck, CancellationToken ct)
        {
            ExchangeOutcome<ExchangeSession> opened = await OpenAsync(entry, ct).ConfigureAwait(false);
            if (!opened.Ok) return ExchangeOutcome.Fail<ExchangeValueHeader>(opened.Code, opened.Trust);
            using (ExchangeSession session = opened.Value!)
            {
                string? blocked = precheck(session.Welcome);
                if (blocked != null) return ExchangeOutcome.Fail<ExchangeValueHeader>(blocked);
                try
                {
                    await session.Connection.SendAsync(ExchangeMembers.ClipboardPutSealed(sealedSize, boxJson), ct).ConfigureAwait(false);
                    ExchangeFrame? ready = await session.Connection.ReceiveAsync(true, ct).ConfigureAwait(false);
                    if (ready == null) return ExchangeOutcome.Fail<ExchangeValueHeader>(ExchangeCodes.Unanswered);
                    if (ready.Type == "refused") return ExchangeOutcome.Fail<ExchangeValueHeader>(ReasonOf(ready));
                    if (ready.Type != "clipboard-ready") return ExchangeOutcome.Fail<ExchangeValueHeader>(ExchangeCodes.Unanswered);

                    await Task.Run(() => writeSealedBytes(session.Connection.Stream), ct).ConfigureAwait(false);
                    await session.Connection.Stream.FlushAsync(ct).ConfigureAwait(false);

                    ExchangeFrame? stored = await session.Connection.ReceiveAsync(true, ct).ConfigureAwait(false);
                    if (stored == null) return ExchangeOutcome.Fail<ExchangeValueHeader>(ExchangeCodes.Unanswered);
                    if (stored.Type == "refused") return ExchangeOutcome.Fail<ExchangeValueHeader>(ReasonOf(stored));
                    if (stored.Type != "clipboard-stored") return ExchangeOutcome.Fail<ExchangeValueHeader>(ExchangeCodes.Unanswered);
                    return ExchangeOutcome.Success(ExchangeValueHeader.From(stored));
                }
                catch (Exception ex) when (IsNetworkFailure(ex) || ex is ExchangeFailure)
                {
                    return ExchangeOutcome.Fail<ExchangeValueHeader>(CodeOf(ex, session.Connection, ct, true));
                }
            }
        }

        /// <summary>
        /// <c>clipboard-get</c>. After the <c>clipboard-value</c> header exactly <c>size</c> raw bytes follow;
        /// <paramref name="consume"/> reads them (and only them) from the stream it is given and returns a code
        /// of failure or null. An empty clipboard is <c>Value == null</c>, not a failure.
        /// </summary>
        public async Task<ExchangeOutcome<ExchangeValueHeader?>> GetAsync(ExchangeAccountEntry entry, string? clipId,
            Func<ExchangeWelcome, string?> precheck, Func<ExchangeValueHeader, Stream, string?> consume, CancellationToken ct)
        {
            ExchangeOutcome<ExchangeSession> opened = await OpenAsync(entry, ct).ConfigureAwait(false);
            if (!opened.Ok) return ExchangeOutcome.Fail<ExchangeValueHeader?>(opened.Code, opened.Trust);
            using (ExchangeSession session = opened.Value!)
            {
                string? blocked = precheck(session.Welcome);
                if (blocked != null) return ExchangeOutcome.Fail<ExchangeValueHeader?>(blocked);
                try
                {
                    await session.Connection.SendAsync(ExchangeMembers.ClipboardGet(clipId), ct).ConfigureAwait(false);
                    ExchangeFrame? answer = await session.Connection.ReceiveAsync(true, ct).ConfigureAwait(false);
                    if (answer == null) return ExchangeOutcome.Fail<ExchangeValueHeader?>(ExchangeCodes.Unanswered);
                    if (answer.Type == "refused") return ExchangeOutcome.Fail<ExchangeValueHeader?>(ReasonOf(answer));
                    if (answer.Type == "clipboard-empty") return ExchangeOutcome.Success<ExchangeValueHeader?>(null);
                    if (answer.Type != "clipboard-value") return ExchangeOutcome.Fail<ExchangeValueHeader?>(ExchangeCodes.Unanswered);

                    ExchangeValueHeader header = ExchangeValueHeader.From(answer);
                    if (header.Size < 1) return ExchangeOutcome.Fail<ExchangeValueHeader?>(ExchangeCodes.Unanswered);
                    string? failure = await Task.Run(() => consume(header, session.Connection.Stream), ct).ConfigureAwait(false);
                    if (failure != null) return ExchangeOutcome.Fail<ExchangeValueHeader?>(failure);
                    return ExchangeOutcome.Success<ExchangeValueHeader?>(header);
                }
                catch (Exception ex) when (IsNetworkFailure(ex) || ex is ExchangeFailure)
                {
                    return ExchangeOutcome.Fail<ExchangeValueHeader?>(CodeOf(ex, session.Connection, ct, true));
                }
            }
        }

        // ---- personal access circle on the control stream (DEVICE-EXCHANGE 1.43 section 67) ----

        /// <summary>
        /// <c>pairing-request</c> -&gt; <c>pairing-code</c> (DEVICE-EXCHANGE 7.4): requests a single-use pairing code
        /// on an authenticated control stream. Never logs the code.
        /// </summary>
        public async Task<ExchangeOutcome<ExchangePairingCode>> PairingRequestAsync(ExchangeSession session, CancellationToken ct)
        {
            if (session.Welcome.IsGuest)
                return ExchangeOutcome.Fail<ExchangePairingCode>(ExchangeCodes.NotPermitted);
            try
            {
                await session.Connection.SendAsync(ExchangeMembers.PairingRequest(), ct).ConfigureAwait(false);
                ExchangeFrame? answer = await ReceiveAnswerAsync(session, ct, "pairing-code").ConfigureAwait(false);
                if (answer == null) return ExchangeOutcome.Fail<ExchangePairingCode>(ExchangeCodes.Unanswered);
                if (answer.Type == "refused") return ExchangeOutcome.Fail<ExchangePairingCode>(ReasonOf(answer));
                string code = answer.Str("code");
                string expiresAt = answer.Str("expiresAt");
                if (code.Length == 0) return ExchangeOutcome.Fail<ExchangePairingCode>(ExchangeCodes.Unanswered);
                long expiresAtUnix = 0;
                if (expiresAt.Length > 0 && DateTimeOffset.TryParse(expiresAt, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out DateTimeOffset dto))
                {
                    expiresAtUnix = dto.ToUnixTimeSeconds();
                }
                return ExchangeOutcome.Success(new ExchangePairingCode
                {
                    Code = code,
                    ExpiresAt = expiresAt,
                    ExpiresAtUnix = expiresAtUnix,
                });
            }
            catch (Exception ex) when (IsNetworkFailure(ex) || ex is ExchangeFailure)
            {
                return ExchangeOutcome.Fail<ExchangePairingCode>(CodeOf(ex, session.Connection, ct, true));
            }
        }

        public async Task<ExchangeOutcome<bool>> CircleRecordPutAsync(ExchangeSession session, ExchangeCircleRecord? circle, CancellationToken ct)
            => await SendCircleOkAsync(session, ExchangeMembers.CircleRecordPut(circle), ct).ConfigureAwait(false);

        public async Task<ExchangeOutcome<bool>> CircleJoinRequestAsync(ExchangeSession session, string toDeviceId, string linkId, string proof, CancellationToken ct)
            => await SendCircleOkAsync(session, ExchangeMembers.CircleJoinRequest(toDeviceId, linkId, proof), ct).ConfigureAwait(false);

        public async Task<ExchangeOutcome<bool>> CircleSasStartAsync(ExchangeSession session, string toDeviceId, string sessionId, string commit, CancellationToken ct)
            => await SendCircleOkAsync(session, ExchangeMembers.CircleSasStart(toDeviceId, sessionId, commit), ct).ConfigureAwait(false);

        public async Task<ExchangeOutcome<bool>> CircleSasAcceptAsync(ExchangeSession session, string toDeviceId, string sessionId, string nonce, CancellationToken ct)
            => await SendCircleOkAsync(session, ExchangeMembers.CircleSasAccept(toDeviceId, sessionId, nonce), ct).ConfigureAwait(false);

        public async Task<ExchangeOutcome<bool>> CircleSasRevealAsync(ExchangeSession session, string toDeviceId, string sessionId, string nonce, CancellationToken ct)
            => await SendCircleOkAsync(session, ExchangeMembers.CircleSasReveal(toDeviceId, sessionId, nonce), ct).ConfigureAwait(false);

        public async Task<ExchangeOutcome<bool>> CircleSasAbortAsync(ExchangeSession session, string toDeviceId, string sessionId, string reason, CancellationToken ct)
            => await SendCircleOkAsync(session, ExchangeMembers.CircleSasAbort(toDeviceId, sessionId, reason), ct).ConfigureAwait(false);

        public async Task<ExchangeOutcome<ExchangeCircleOk>> CircleBoxPutAsync(ExchangeSession session, string boxId, string kind,
            string contextRef, uint? epoch, IReadOnlyList<string> toDeviceIds, string boxJson, CancellationToken ct)
        {
            if (!session.Welcome.SupportsCircle)
                return ExchangeOutcome.Fail<ExchangeCircleOk>(session.Welcome.IsGuest ? ExchangeCodes.NotPermitted
                    : !session.Welcome.Has(ExchangeWire.FeatureSealed) ? ExchangeCodes.ServerNoE2e : ExchangeCodes.Unavailable);
            try
            {
                await session.Connection.SendAsync(ExchangeMembers.CircleBoxPut(boxId, kind, contextRef, epoch, toDeviceIds, boxJson), ct).ConfigureAwait(false);
                ExchangeFrame? answer = await ReceiveAnswerAsync(session, ct, "circle-ok").ConfigureAwait(false);
                if (answer == null) return ExchangeOutcome.Fail<ExchangeCircleOk>(ExchangeCodes.Unanswered);
                if (answer.Type == "refused") return ExchangeOutcome.Fail<ExchangeCircleOk>(CircleReasonOf(answer));
                return ExchangeOutcome.Success(new ExchangeCircleOk { BoxId = answer.Str("boxId"), StoredAt = answer.Str("storedAt") });
            }
            catch (Exception ex) when (IsNetworkFailure(ex) || ex is ExchangeFailure)
            {
                return ExchangeOutcome.Fail<ExchangeCircleOk>(CodeOf(ex, session.Connection, ct, true));
            }
        }

        public async Task<ExchangeOutcome<ExchangeCircleBoxQueue>> CircleBoxListAsync(ExchangeSession session, long since, CancellationToken ct)
        {
            if (!session.Welcome.SupportsCircle)
                return ExchangeOutcome.Fail<ExchangeCircleBoxQueue>(session.Welcome.IsGuest ? ExchangeCodes.NotPermitted
                    : !session.Welcome.Has(ExchangeWire.FeatureSealed) ? ExchangeCodes.ServerNoE2e : ExchangeCodes.Unavailable);
            try
            {
                await session.Connection.SendAsync(ExchangeMembers.CircleBoxList(since), ct).ConfigureAwait(false);
                ExchangeFrame? answer = await ReceiveAnswerAsync(session, ct, "circle-box-queue").ConfigureAwait(false);
                if (answer == null) return ExchangeOutcome.Fail<ExchangeCircleBoxQueue>(ExchangeCodes.Unanswered);
                if (answer.Type == "refused") return ExchangeOutcome.Fail<ExchangeCircleBoxQueue>(CircleReasonOf(answer));
                return ExchangeOutcome.Success(ExchangeCircleBoxQueue.From(answer));
            }
            catch (Exception ex) when (IsNetworkFailure(ex) || ex is ExchangeFailure)
            {
                return ExchangeOutcome.Fail<ExchangeCircleBoxQueue>(CodeOf(ex, session.Connection, ct, true));
            }
        }

        public async Task<ExchangeOutcome<bool>> CircleBoxAckAsync(ExchangeSession session, string boxId, CancellationToken ct)
            => await SendCircleOkAsync(session, ExchangeMembers.CircleBoxAck(boxId), ct).ConfigureAwait(false);

        /// <summary>
        /// <c>password-change</c> (item AT, amended by section 7.4): rotates the caller's token; when
        /// <paramref name="keepDevices"/> is true, a supporting server leaves other devices signed in and keeps
        /// <c>circle.tag</c> unchanged.
        /// </summary>
        public async Task<ExchangeOutcome<ExchangePasswordChanged>> PasswordChangeAsync(ExchangeSession session,
            string oldPassword, string newPassword, bool keepDevices, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(oldPassword) || string.IsNullOrEmpty(newPassword))
                return ExchangeOutcome.Fail<ExchangePasswordChanged>(ExchangeCodes.EmptyCredential);
            if (Encoding.UTF8.GetByteCount(oldPassword) > MaxPasswordBytes || HasControl(oldPassword)
                || Encoding.UTF8.GetByteCount(newPassword) > MaxPasswordBytes || HasControl(newPassword))
                return ExchangeOutcome.Fail<ExchangePasswordChanged>(ExchangeCodes.BadCredentials);
            try
            {
                await session.Connection.SendAsync(ExchangeMembers.PasswordChange(oldPassword, newPassword, keepDevices), ct).ConfigureAwait(false);
                ExchangeFrame? answer = await ReceiveAnswerAsync(session, ct, "password-changed").ConfigureAwait(false);
                if (answer == null) return ExchangeOutcome.Fail<ExchangePasswordChanged>(ExchangeCodes.Unanswered);
                if (answer.Type == "refused") return ExchangeOutcome.Fail<ExchangePasswordChanged>(ReasonOf(answer));
                string token = answer.Str("deviceToken");
                if (token.Length == 0) return ExchangeOutcome.Fail<ExchangePasswordChanged>(ExchangeCodes.Unanswered);
                return ExchangeOutcome.Success(new ExchangePasswordChanged { DeviceToken = token });
            }
            catch (Exception ex) when (IsNetworkFailure(ex) || ex is ExchangeFailure)
            {
                return ExchangeOutcome.Fail<ExchangePasswordChanged>(CodeOf(ex, session.Connection, ct, true));
            }
        }

        private async Task<ExchangeOutcome<bool>> SendCircleOkAsync(ExchangeSession session, ExchangeMembers frame, CancellationToken ct)
        {
            if (!session.Welcome.SupportsCircle)
                return ExchangeOutcome.Fail<bool>(session.Welcome.IsGuest ? ExchangeCodes.NotPermitted
                    : !session.Welcome.Has(ExchangeWire.FeatureSealed) ? ExchangeCodes.ServerNoE2e : ExchangeCodes.Unavailable);
            try
            {
                await session.Connection.SendAsync(frame, ct).ConfigureAwait(false);
                ExchangeFrame? answer = await ReceiveAnswerAsync(session, ct, "circle-ok").ConfigureAwait(false);
                if (answer == null) return ExchangeOutcome.Fail<bool>(ExchangeCodes.Unanswered);
                if (answer.Type == "refused") return ExchangeOutcome.Fail<bool>(CircleReasonOf(answer));
                return ExchangeOutcome.Success(true);
            }
            catch (Exception ex) when (IsNetworkFailure(ex) || ex is ExchangeFailure)
            {
                return ExchangeOutcome.Fail<bool>(CodeOf(ex, session.Connection, ct, true));
            }
        }

        /// <summary>Preserves the 7.10 tokens <c>no-receiver</c> and <c>duplicate</c> used by <c>circle-*</c> frames (1.20/1.44 item JB).</summary>
        private static string CircleReasonOf(ExchangeFrame refused)
        {
            string reason = refused.Str("reason");
            if (string.Equals(reason, "no-receiver", StringComparison.Ordinal) || string.Equals(reason, "duplicate", StringComparison.Ordinal))
                return reason;
            return ReasonOf(refused);
        }

        // ---- sign out on this device (items AB and AV) ----

        /// <summary>
        /// <c>revoke</c> with the entry's own <c>deviceId</c>, best effort: opened with <c>hello</c> if no stream is
        /// held, written, flushed, closed without <c>bye</c>. No answer exists (7.4); true means the write left.
        /// </summary>
        public async Task<bool> RevokeAsync(ExchangeAccountEntry entry, CancellationToken ct)
        {
            ExchangeOutcome<ExchangeSession> opened = await OpenAsync(entry, ct).ConfigureAwait(false);
            if (!opened.Ok) return false;
            using (ExchangeSession session = opened.Value!)
            {
                try
                {
                    await session.Connection.SendAsync(ExchangeMembers.Revoke(entry.DeviceId), ct).ConfigureAwait(false);
                    await session.Connection.Stream.FlushAsync(ct).ConfigureAwait(false);
                    return true;
                }
                catch (Exception ex) when (IsNetworkFailure(ex))
                {
                    return false;
                }
            }
        }

        // ---- helpers ----

        /// <summary>
        /// The answer to the envelope just sent, skipping a small number of unrelated frames (a keepalive, a pushed
        /// change) that may arrive first on a control stream; an unrelated frame is never an answer.
        /// </summary>
        private static async Task<ExchangeFrame?> ReceiveAnswerAsync(ExchangeSession session, CancellationToken ct, string expectedType)
        {
            for (int skipped = 0; skipped < 8; skipped++)
            {
                ExchangeFrame? frame = await session.Connection.ReceiveAsync(true, ct).ConfigureAwait(false);
                if (frame == null || frame.Type == expectedType || frame.Type == "refused") return frame;
                if (frame.Type == "notes_changed")
                {
                    long announced = frame.Long("notesRevision");
                    if (announced > session.NotesChangedRevision) session.NotesChangedRevision = announced;
                }
                else if (frame.Type == "circle-box-arrived")
                {
                    long count = frame.Long("count");
                    if (count >= 0) session.CircleBoxArrivedCount = count;
                }
            }
            return null;
        }

        private static string ReasonOf(ExchangeFrame refused)
        {
            string reason = refused.Str("reason");
            return ExchangeCodes.IsKnownWireReason(reason) ? reason : "refused";
        }

        internal static bool IsNetworkFailure(Exception ex)
            => ex is IOException || ex is SocketException || ex is ObjectDisposedException || ex is AuthenticationException
               || ex is ExchangeProtocolException || ex is OperationCanceledException || ex is TimeoutException;

        /// <summary>
        /// The code of a failure after item AN: a stream that closed with no frame after our own envelope was
        /// written is "the server did not answer", never an unreachable host; a closed stream before the
        /// handshake finished is unreachable; our own token or the watchdog is cancelled or silent.
        /// </summary>
        internal static string CodeOf(Exception ex, ExchangeConnection? conn, CancellationToken ct, bool afterHandshake)
        {
            if (ct.IsCancellationRequested || (conn != null && conn.WasCancelled) || ex is OperationCanceledException && !(conn?.TimedOut ?? false))
                return ExchangeCodes.Cancelled;
            if (ex is ExchangeFailure f) return f.Code;
            if (conn != null && conn.TimedOut) return ExchangeCodes.Unanswered;
            if (ex is AuthenticationException) return ExchangeCodes.TlsFailed;
            return afterHandshake ? ExchangeCodes.Unanswered : ExchangeCodes.Unreachable;
        }

        private static string Clip(string text, int max)
            => text.Length <= max ? text : text.Substring(0, max);

        private static bool HasControl(string text)
        {
            foreach (char c in text)
                if (c < 0x20 || c == 0x7F) return true;
            return false;
        }

        private static bool IsValidPairingCode(string code)
        {
            int count = 0;
            for (int i = 0; i < code.Length; i++)
            {
                char c = code[i];
                if (char.IsControl(c)) return false;
                if (char.IsHighSurrogate(c))
                {
                    if (i + 1 >= code.Length || !char.IsLowSurrogate(code[i + 1])) return false;
                    i++;
                }
                else if (char.IsLowSurrogate(c))
                {
                    return false;
                }
                count++;
                if (count > MaxPairingCodeChars) return false;
            }
            return count > 0;
        }

        private static long TicksOf(string rfc3339)
        {
            if (rfc3339.Length == 0) return 0;
            return DateTimeOffset.TryParse(rfc3339, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out DateTimeOffset parsed) ? parsed.UtcTicks : 0;
        }
    }

    /// <summary>Answer to <c>pairing-request</c> (DEVICE-EXCHANGE 7.4); secret redacted from <see cref="ToString"/>.</summary>
    internal sealed class ExchangePairingCode
    {
        public string Code = "";
        public string ExpiresAt = "";
        public long ExpiresAtUnix;

        public override string ToString() => "ExchangePairingCode";
    }

    /// <summary>Answer to <c>circle-box-put</c>.</summary>
    internal sealed class ExchangeCircleOk
    {
        public string BoxId = "";
        public string StoredAt = "";
    }

    /// <summary>One pending opaque record returned in <c>circle-box-queue</c> (section 7.2).</summary>
    internal sealed class ExchangeCircleBoxRecord
    {
        public string BoxId = "";
        public string Kind = "";
        public string ContextRef = "";
        /// <summary>Present and &gt;= 1 for <c>kind == "secret"</c>; 0 for <c>kind == "join"</c>.</summary>
        public uint Epoch;
        public string StoredAt = "";
        public string SourceDeviceId = "";
        public string BoxJson = "";

        internal static ExchangeCircleBoxRecord? TryFrom(ExchangeFrame f)
        {
            string boxId = f.Str("boxId");
            string kind = f.Str("kind");
            string contextRef = f.Str("contextRef");
            string boxJson = f.JsonOf("box");
            if (boxId.Length == 0 || contextRef.Length == 0 || boxJson.Length == 0) return null;
            uint epoch = 0;
            if (string.Equals(kind, ExchangeWire.CircleBoxKindSecret, StringComparison.Ordinal))
            {
                long rawEpoch = f.Long("epoch");
                if (rawEpoch < ExchangeCircle.MinEpoch || rawEpoch > uint.MaxValue) return null;
                epoch = (uint)rawEpoch;
            }
            else if (!string.Equals(kind, ExchangeWire.CircleBoxKindJoin, StringComparison.Ordinal))
            {
                return null;
            }
            return new ExchangeCircleBoxRecord
            {
                BoxId = boxId,
                Kind = kind,
                ContextRef = contextRef,
                Epoch = epoch,
                StoredAt = f.Str("storedAt"),
                SourceDeviceId = f.Str("sourceDeviceId"),
                BoxJson = boxJson,
            };
        }
    }

    /// <summary>Answer to <c>circle-box-list</c>.</summary>
    internal sealed class ExchangeCircleBoxQueue
    {
        public List<ExchangeCircleBoxRecord> Records = new List<ExchangeCircleBoxRecord>();
        public bool More;

        internal static ExchangeCircleBoxQueue From(ExchangeFrame f)
        {
            var queue = new ExchangeCircleBoxQueue { More = f.Bool("more") };
            foreach (ExchangeFrame item in f.Objects("records"))
            {
                ExchangeCircleBoxRecord? rec = ExchangeCircleBoxRecord.TryFrom(item);
                if (rec != null) queue.Records.Add(rec);
            }
            return queue;
        }
    }

    /// <summary>Answer to <c>password-change</c> (token is a secret and never logged).</summary>
    internal sealed class ExchangePasswordChanged
    {
        public string DeviceToken = "";

        public override string ToString() => "ExchangePasswordChanged";
    }

    /// <summary>
    /// High-level personal access circle workflows over <see cref="ExchangeClient"/>: bootstrap (<c>epoch = 1</c>),
    /// endpoint-change <c>tag</c> republish, one-act Remove (<c>revoke</c> then <c>E+1</c>), QR/file link join
    /// (600 s TTL, 5-attempt cap, max 5 pending <c>linkId</c>s), and 3-message SAS join (180 s TTL, single accept/reveal,
    /// 1 active prompt, 3/10 min, 60 s cooldown).
    /// </summary>
    internal static class ExchangeCircleWorkflow
    {
        /// <summary>Computes canonical <c>scopeBytes</c> preferring <paramref name="welcome"/>.<c>PublicEndpoint</c> over <paramref name="entry"/>.<c>Address</c>.</summary>
        public static byte[] ScopeBytesOf(ExchangeAccountEntry entry, ExchangeWelcome? welcome = null)
        {
            string endpoint = welcome != null && ExchangeCircle.TryNormalizePublicEndpoint(welcome.PublicEndpoint, out string normalized)
                ? normalized
                : entry.Address;
            return ExchangeCircle.ServerScopeBytes(endpoint, entry.Login);
        }

        public static string UtcIsoNow(DateTime? utcNow = null)
            => (utcNow ?? DateTime.UtcNow).ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);

        public static ExchangeCircleRecord BuildOwnRecord(ExchangeCircleSecret state, byte[] scopeBytes, string deviceId, byte[] ownKem65)
        {
            byte[] circleIdRaw = ExchangeE2e.Base64UrlDecode(state.CircleId)
                ?? throw new InvalidOperationException("Stored circleId is invalid.");
            byte[] secretRaw = ExchangeE2e.Base64UrlDecode(state.CircleSecret)
                ?? throw new InvalidOperationException("Stored circleSecret is invalid.");
            try
            {
                return ExchangeCircle.BuildRecord(secretRaw, circleIdRaw, state.Epoch, scopeBytes, deviceId, ownKem65);
            }
            finally
            {
                ExchangeE2e.Wipe(secretRaw);
            }
        }

        /// <summary>
        /// Creates a new circle at <c>epoch = 1</c> if the entry has none, stores it in <paramref name="circleStore"/>,
        /// and publishes <c>circle-record-put</c>. Existing state is kept and republished.
        /// </summary>
        public static async Task<ExchangeOutcome<ExchangeCircleRecord>> BootstrapAsync(ExchangeClient client,
            ExchangeSession session, ExchangeAccountEntry entry, ExchangeDeviceKey ownKey,
            IExchangeCircleSecretStore circleStore, CancellationToken ct)
        {
            if (!session.Welcome.SupportsCircle)
                return ExchangeOutcome.Fail<ExchangeCircleRecord>(session.Welcome.IsGuest ? ExchangeCodes.NotPermitted
                    : !session.Welcome.Has(ExchangeWire.FeatureSealed) ? ExchangeCodes.ServerNoE2e : ExchangeCodes.Unavailable);

            byte[] scope = ScopeBytesOf(entry, session.Welcome);
            ExchangeCircleSecret? state = circleStore.Load(entry.Id);
            bool created = false;
            if (state == null)
            {
                byte[] circleIdRaw = new byte[ExchangeCircle.CircleIdRawSize];
                byte[] circleSecretRaw = new byte[ExchangeCircle.CircleSecretSize];
                try
                {
                    ExchangeE2e.FillRandom(circleIdRaw);
                    ExchangeE2e.FillRandom(circleSecretRaw);
                    state = new ExchangeCircleSecret
                    {
                        CircleId = ExchangeE2e.Base64UrlEncode(circleIdRaw),
                        CircleSecret = ExchangeE2e.Base64UrlEncode(circleSecretRaw),
                        Epoch = ExchangeCircle.MinEpoch,
                    };
                    created = true;
                }
                finally
                {
                    ExchangeE2e.Wipe(circleSecretRaw);
                }
            }

            ExchangeCircleRecord record = BuildOwnRecord(state, scope, entry.DeviceId, ownKey.PublicKem);
            ExchangeOutcome<bool> put = await client.CircleRecordPutAsync(session, record, ct).ConfigureAwait(false);
            if (!put.Ok) return ExchangeOutcome.Fail<ExchangeCircleRecord>(put.Code);
            if (created) circleStore.Save(entry.Id, state);
            return ExchangeOutcome.Success(record);
        }

        /// <summary>Recomputes and republishes <c>circle.tag</c> when <c>welcome.publicEndpoint</c> changes.</summary>
        public static async Task<ExchangeOutcome<bool>> RepublishTagIfEndpointChangedAsync(ExchangeClient client,
            ExchangeSession session, ExchangeAccountEntry entry, ExchangeDeviceKey ownKey,
            IExchangeCircleSecretStore circleStore, string previousEndpoint, CancellationToken ct)
        {
            if (!session.Welcome.SupportsCircle) return ExchangeOutcome.Success(false);
            if (!ExchangeCircle.TryNormalizePublicEndpoint(previousEndpoint, out string oldEp)) return ExchangeOutcome.Success(false);
            if (!ExchangeCircle.TryNormalizePublicEndpoint(session.Welcome.PublicEndpoint, out string newEp)) return ExchangeOutcome.Success(false);
            if (string.Equals(oldEp, newEp, StringComparison.OrdinalIgnoreCase)) return ExchangeOutcome.Success(false);

            ExchangeCircleSecret? state = circleStore.Load(entry.Id);
            if (state == null) return ExchangeOutcome.Success(false);

            ExchangeCircleRecord record = BuildOwnRecord(state, ExchangeCircle.ServerScopeBytes(newEp, entry.Login), entry.DeviceId, ownKey.PublicKem);
            ExchangeOutcome<bool> put = await client.CircleRecordPutAsync(session, record, ct).ConfigureAwait(false);
            return put.Ok ? ExchangeOutcome.Success(true) : ExchangeOutcome.Fail<bool>(put.Code);
        }

        /// <summary>
        /// One-act Remove (section 6.1): sends <c>revoke</c> for <paramref name="targetDeviceId"/> FIRST, records it
        /// locally as evicted and drops its trusted key, draws <c>circleSecret_new</c> at <c>E+1</c>, seals and puts
        /// <c>circle-secret:&lt;E+1&gt;</c> to remaining verified members, commits state, and publishes <c>circle-record-put</c>.
        /// </summary>
        public static async Task<ExchangeOutcome<uint>> RemoveMemberAsync(ExchangeClient client, ExchangeSession session,
            ExchangeAccountEntry entry, ExchangeDeviceKey ownKey, IExchangeCircleSecretStore circleStore,
            string targetDeviceId, IReadOnlyList<ExchangePeer> directoryPeers, CancellationToken ct,
            DateTime? utcNow = null, Action<uint>? onRotated = null)
        {
            if (string.IsNullOrEmpty(targetDeviceId) || string.Equals(targetDeviceId, entry.DeviceId, StringComparison.Ordinal))
                return ExchangeOutcome.Fail<uint>(ExchangeCodes.InvalidPayload);
            if (!session.Welcome.SupportsCircle)
                return ExchangeOutcome.Fail<uint>(session.Welcome.IsGuest ? ExchangeCodes.NotPermitted
                    : !session.Welcome.Has(ExchangeWire.FeatureSealed) ? ExchangeCodes.ServerNoE2e : ExchangeCodes.Unavailable);

            ExchangeCircleSecret? state = circleStore.Load(entry.Id);
            if (state == null) return ExchangeOutcome.Fail<uint>(ExchangeCodes.Unavailable);
            if (state.Epoch >= ExchangeCircle.MaxEpoch) return ExchangeOutcome.Fail<uint>(ExchangeCodes.LimitReached);

            // Step 1: revoke BEFORE rotating so the server cuts off the target's token and stream first.
            try
            {
                await session.Connection.SendAsync(ExchangeMembers.Revoke(targetDeviceId), ct).ConfigureAwait(false);
                await session.Connection.Stream.FlushAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ExchangeClient.IsNetworkFailure(ex))
            {
                return ExchangeOutcome.Fail<uint>(ExchangeClient.CodeOf(ex, session.Connection, ct, true));
            }

            byte[] scope = ScopeBytesOf(entry, session.Welcome);
            List<ExchangeE2eRecipient> remaining = CollectVerifiedRecipients(entry, state, scope, directoryPeers, targetDeviceId);
            lock (entry) entry.TrustedKeys.Remove(targetDeviceId);

            if (!state.EvictedDeviceIds.Contains(targetDeviceId, StringComparer.Ordinal))
                state.EvictedDeviceIds.Add(targetDeviceId);
            state.VerifiedMemberIds.RemoveAll(id => string.Equals(id, targetDeviceId, StringComparison.Ordinal));

            uint nextEpoch = state.Epoch + 1;
            byte[] newSecretRaw = new byte[ExchangeCircle.CircleSecretSize];
            string nextBoxHashHex = "";
            try
            {
                ExchangeE2e.FillRandom(newSecretRaw);
                string newSecretB64 = ExchangeE2e.Base64UrlEncode(newSecretRaw);

                if (remaining.Count > 0)
                {
                    var payload = new ExchangeCircleSecretPayload
                    {
                        Version = ExchangeCircle.CircleVersion,
                        CircleId = state.CircleId,
                        Epoch = nextEpoch,
                        PrevEpoch = state.Epoch,
                        CircleSecret = newSecretB64,
                        RemovedDeviceIds = new List<string> { targetDeviceId },
                        IssuedAt = UtcIsoNow(utcNow),
                    };
                    string boxJson = ExchangeCircleRotation.SealSecretBox(payload, entry.DeviceId, ownKey, remaining, out byte[] boxHash);
                    nextBoxHashHex = ExchangeCircle.ToLowerHex(boxHash);
                    string boxId = ExchangeEnrollment.NewDeviceId();
                    List<string> toIds = remaining.Select(r => r.DeviceId).ToList();
                    ExchangeOutcome<ExchangeCircleOk> putBox = await client.CircleBoxPutAsync(session, boxId,
                        ExchangeWire.CircleBoxKindSecret, nextEpoch.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        nextEpoch, toIds, boxJson, ct).ConfigureAwait(false);
                    if (!putBox.Ok) return ExchangeOutcome.Fail<uint>(putBox.Code);
                }

                state.CircleSecret = newSecretB64;
                state.Epoch = nextEpoch;
                state.EpochBoxHash = nextBoxHashHex;
                circleStore.Save(entry.Id, state);
            }
            finally
            {
                ExchangeE2e.Wipe(newSecretRaw);
            }

            ExchangeCircleRecord record = BuildOwnRecord(state, scope, entry.DeviceId, ownKey.PublicKem);
            ExchangeOutcome<bool> putRecord = await client.CircleRecordPutAsync(session, record, ct).ConfigureAwait(false);
            if (!putRecord.Ok) return ExchangeOutcome.Fail<uint>(putRecord.Code);
            onRotated?.Invoke(nextEpoch);
            return ExchangeOutcome.Success(nextEpoch);
        }

        internal static List<ExchangeE2eRecipient> CollectVerifiedRecipients(ExchangeAccountEntry entry,
            ExchangeCircleSecret state, byte[] scopeBytes, IReadOnlyList<ExchangePeer> directoryPeers, string excludeDeviceId)
        {
            var recipients = new List<ExchangeE2eRecipient>();
            byte[]? secretRaw = ExchangeE2e.Base64UrlDecode(state.CircleSecret);
            if (secretRaw == null || secretRaw.Length != ExchangeCircle.CircleSecretSize) return recipients;
            try
            {
                var evicted = new HashSet<string>(state.EvictedDeviceIds, StringComparer.Ordinal);
                lock (entry)
                {
                    foreach (ExchangePeer p in directoryPeers)
                    {
                        if (recipients.Count >= ExchangeCircle.MaxRecipients) break;
                        if (string.IsNullOrEmpty(p.DeviceId) || p.DeviceId == entry.DeviceId || p.DeviceId == excludeDeviceId) continue;
                        if (evicted.Contains(p.DeviceId)) continue;
                        string? trusted = entry.TrustedKeys.TryGetValue(p.DeviceId, out string? tk) ? tk : null;
                        bool keyChanged = !string.IsNullOrEmpty(trusted) && !string.Equals(trusted, p.Kem, StringComparison.Ordinal);
                        var caps = new List<string>();
                        if (p.Capable) caps.Add(ExchangeWire.CapabilityE2e);
                        if (p.CircleCapable) caps.Add(ExchangeWire.CapabilityCircle);
                        if (!ExchangeCircle.VerifyMember(secretRaw, state.CircleId, state.Epoch, scopeBytes, p.DeviceId, p.Kem, caps, p.Circle, keyChanged, out _))
                            continue;
                        byte[]? kem = ExchangeClipboardService.DecodeKem(p.Kem);
                        if (kem != null) recipients.Add(new ExchangeE2eRecipient(p.DeviceId, kem));
                    }
                }
            }
            finally
            {
                ExchangeE2e.Wipe(secretRaw);
            }
            return recipients;
        }

        /// <summary>Opens a QR/file join box (<c>method: "link"</c>), pins inviter key, stores secret, publishes record, and acks.</summary>
        public static async Task<ExchangeOutcome<ExchangeCircleRecord>> CompleteLinkJoinAsync(ExchangeClient client,
            ExchangeSession session, ExchangeAccountEntry entry, ExchangeDeviceKey ownKey,
            IExchangeCircleSecretStore circleStore, ExchangeCircleLinkData link, ExchangeCircleBoxRecord boxRecord, CancellationToken ct)
        {
            byte[]? linkSecret = ExchangeE2e.Base64UrlDecode(link.LinkSecret);
            byte[]? ikRaw = ExchangeE2e.Base64UrlDecode(link.InviterKemSha256);
            if (linkSecret == null || linkSecret.Length != ExchangeCircle.CircleSecretSize
                || ikRaw == null || ikRaw.Length != ExchangeCircle.TagSize)
                return ExchangeOutcome.Fail<ExchangeCircleRecord>(ExchangeCodes.InvalidPayload);

            byte[] scope = ScopeBytesOf(entry, session.Welcome);
            try
            {
                if (!ExchangeCircleLink.TryOpenLinkJoinBox(boxRecord.BoxJson, link.LinkId, linkSecret, scope,
                    link.InviterDeviceId, ikRaw, entry.DeviceId, ownKey,
                    out ExchangeCircleJoinPayload? payload, out byte[]? inviterKem, out _) || payload == null || inviterKem == null)
                    return ExchangeOutcome.Fail<ExchangeCircleRecord>(ExchangeCodes.SealedFailed);

                string inviterKemB64 = ExchangeE2e.Base64UrlEncode(inviterKem);
                if (!TryPinKey(entry, link.InviterDeviceId, inviterKemB64))
                    return ExchangeOutcome.Fail<ExchangeCircleRecord>(ExchangeCodes.KeyChanged);

                var state = new ExchangeCircleSecret
                {
                    CircleId = payload.CircleId,
                    CircleSecret = payload.CircleSecret,
                    Epoch = payload.Epoch,
                    VerifiedMemberIds = new List<string> { link.InviterDeviceId },
                };
                circleStore.Save(entry.Id, state);

                ExchangeCircleRecord record = BuildOwnRecord(state, scope, entry.DeviceId, ownKey.PublicKem);
                ExchangeOutcome<bool> put = await client.CircleRecordPutAsync(session, record, ct).ConfigureAwait(false);
                if (!put.Ok) return ExchangeOutcome.Fail<ExchangeCircleRecord>(put.Code);
                await client.CircleBoxAckAsync(session, boxRecord.BoxId, ct).ConfigureAwait(false);
                return ExchangeOutcome.Success(record);
            }
            finally
            {
                ExchangeE2e.Wipe(linkSecret);
            }
        }

        internal static bool TryPinKey(ExchangeAccountEntry entry, string peerDeviceId, string kemBase64Url)
        {
            lock (entry)
            {
                if (entry.TrustedKeys.TryGetValue(peerDeviceId, out string? existing))
                    return string.Equals(existing, kemBase64Url, StringComparison.Ordinal);
                if (entry.TrustedKeys.Count >= ExchangeAccountEntry.MaxTrustedKeys) return false;
                entry.TrustedKeys[peerDeviceId] = kemBase64Url;
                return true;
            }
        }
    }

    /// <summary>Inviter-side QR/file link session enforcing 600 s TTL, 5-attempt cap, and max 5 pending <c>linkId</c>s.</summary>
    internal sealed class ExchangeCircleLinkSession
    {
        private readonly ExchangeCircleLinkTracker _tracker = new ExchangeCircleLinkTracker();

        public bool TryCreateLink(ExchangeAccountEntry entry, ExchangeWelcome welcome, ExchangeDeviceKey ownKey,
            string pairingCode, long nowUnix, long? pairingExpiresAtUnix, out ExchangeCircleLinkData? link, out string linkText, out string reason)
        {
            link = null;
            linkText = "";
            byte[] linkIdRaw = new byte[ExchangeCircle.CircleIdRawSize];
            byte[] linkSecretRaw = new byte[ExchangeCircle.CircleSecretSize];
            try
            {
                ExchangeE2e.FillRandom(linkIdRaw);
                ExchangeE2e.FillRandom(linkSecretRaw);
                long exp = nowUnix + ExchangeCircleLink.LinkTtlSeconds;
                if (pairingExpiresAtUnix.HasValue && pairingExpiresAtUnix.Value < exp) exp = pairingExpiresAtUnix.Value;
                string linkId = ExchangeE2e.Base64UrlEncode(linkIdRaw);
                if (!_tracker.TryRegister(linkId, linkSecretRaw, nowUnix, exp, out reason)) return false;

                string endpoint = ExchangeCircle.TryNormalizePublicEndpoint(welcome.PublicEndpoint, out string ep) ? ep : entry.Address;
                ExchangeCircle.TryNormalizeLogin(entry.Login, out string login);
                link = new ExchangeCircleLinkData
                {
                    Transport = ExchangeCircleLink.TransportServer,
                    Host = entry.Host,
                    Port = entry.Port,
                    Endpoint = endpoint,
                    Fingerprint = entry.PinLeaf,
                    Login = login,
                    PairingCode = pairingCode,
                    LinkId = linkId,
                    LinkSecret = ExchangeE2e.Base64UrlEncode(linkSecretRaw),
                    InviterDeviceId = entry.DeviceId,
                    InviterKemSha256 = ExchangeE2e.Base64UrlEncode(ExchangeCircle.Sha256(ownKey.PublicKem)),
                    ExpiresAtUnix = exp,
                };
                linkText = ExchangeCircleLink.Format(link);
                reason = "";
                return true;
            }
            finally
            {
                ExchangeE2e.Wipe(linkSecretRaw);
            }
        }

        public async Task<ExchangeOutcome<string>> HandleJoinRequestAsync(ExchangeClient client, ExchangeSession session,
            ExchangeAccountEntry entry, ExchangeDeviceKey ownKey, IExchangeCircleSecretStore circleStore,
            IReadOnlyList<ExchangePeer> peers, string joinerDeviceId, string linkId, string presentedProofB64,
            long nowUnix, CancellationToken ct, DateTime? utcNow = null)
        {
            ExchangeCircleSecret? state = circleStore.Load(entry.Id);
            if (state == null) return ExchangeOutcome.Fail<string>(ExchangeCodes.Unavailable);
            ExchangePeer? joiner = peers.FirstOrDefault(p => string.Equals(p.DeviceId, joinerDeviceId, StringComparison.Ordinal));
            if (joiner == null || !joiner.Capable || !joiner.CircleCapable)
                return ExchangeOutcome.Fail<string>("no-receiver");
            byte[]? joinerKem = ExchangeClipboardService.DecodeKem(joiner.Kem);
            byte[]? proofRaw = ExchangeE2e.Base64UrlDecode(presentedProofB64);
            if (joinerKem == null || !ExchangeDeviceKey.IsValidPublicPoint(joinerKem) || proofRaw == null || proofRaw.Length != ExchangeCircle.TagSize)
                return ExchangeOutcome.Fail<string>(ExchangeCodes.InvalidPayload);

            lock (entry)
            {
                if (entry.TrustedKeys.TryGetValue(joinerDeviceId, out string? existing) && !string.Equals(existing, joiner.Kem, StringComparison.Ordinal))
                    return ExchangeOutcome.Fail<string>(ExchangeCodes.KeyChanged);
            }

            byte[] scope = ExchangeCircleWorkflow.ScopeBytesOf(entry, session.Welcome);
            byte[] ikRaw = ExchangeCircle.Sha256(ownKey.PublicKem);
            if (!_tracker.TryConsume(linkId, scope, entry.DeviceId, ikRaw, joinerDeviceId, joinerKem, proofRaw, nowUnix, out byte[]? linkSecret, out string reason)
                || linkSecret == null)
                return ExchangeOutcome.Fail<string>(reason);

            try
            {
                byte[]? linkIdRaw = ExchangeE2e.Base64UrlDecode(linkId);
                byte[]? circleIdRaw = ExchangeE2e.Base64UrlDecode(state.CircleId);
                if (linkIdRaw == null || circleIdRaw == null) return ExchangeOutcome.Fail<string>(ExchangeCodes.InvalidPayload);

                if (!ExchangeCircleWorkflow.TryPinKey(entry, joinerDeviceId, joiner.Kem))
                    return ExchangeOutcome.Fail<string>(ExchangeCodes.KeyChanged);

                byte[] inviterProof = ExchangeCircleLink.ComputeInviterProof(linkSecret, linkIdRaw, scope, circleIdRaw,
                    state.Epoch, entry.DeviceId, ownKey.PublicKem, joinerDeviceId, joinerKem);
                var payload = new ExchangeCircleJoinPayload
                {
                    Version = ExchangeCircle.CircleVersion,
                    LinkId = linkId,
                    Method = ExchangeCircleLink.JoinMethodLink,
                    CircleId = state.CircleId,
                    Epoch = state.Epoch,
                    CircleSecret = state.CircleSecret,
                    Proof = ExchangeE2e.Base64UrlEncode(inviterProof),
                    IssuedAt = ExchangeCircleWorkflow.UtcIsoNow(utcNow),
                };
                string boxJson = ExchangeCircleLink.SealJoinBox(payload, entry.DeviceId, ownKey, new ExchangeE2eRecipient(joinerDeviceId, joinerKem));
                string boxId = ExchangeEnrollment.NewDeviceId();
                ExchangeOutcome<ExchangeCircleOk> put = await client.CircleBoxPutAsync(session, boxId,
                    ExchangeWire.CircleBoxKindJoin, linkId, null, new[] { joinerDeviceId }, boxJson, ct).ConfigureAwait(false);
                if (!put.Ok) return ExchangeOutcome.Fail<string>(put.Code);

                if (!state.VerifiedMemberIds.Contains(joinerDeviceId, StringComparer.Ordinal))
                {
                    state.VerifiedMemberIds.Add(joinerDeviceId);
                    circleStore.Save(entry.Id, state);
                }
                return ExchangeOutcome.Success(boxId);
            }
            finally
            {
                ExchangeE2e.Wipe(linkSecret);
            }
        }
    }

    /// <summary>
    /// Approver-side 3-message commit-before-reveal SAS state machine (section 5):
    /// 180 s TTL, 1 active prompt, single reveal per session, 3 sessions / 10 min, 60 s cooldown after abort/mismatch/expiry.
    /// </summary>
    internal sealed class ExchangeCircleSasApproverSession
    {
        private sealed class ActivePrompt
        {
            public string SessionId = "";
            public byte[] SessionIdRaw = new byte[0];
            public string JoinerDeviceId = "";
            public byte[] JoinerKem = new byte[0];
            public byte[] CommitB = new byte[0];
            public byte[] NonceA = new byte[0];
            public byte[]? SasDigest;
            public long StartedAtUnix;
            public bool Revealed;
        }

        private readonly object _gate = new object();
        private readonly Queue<long> _recentStarts = new Queue<long>();
        private ActivePrompt? _active;
        private long _cooldownUntilUnix;

        public string ActiveSasCode { get; private set; } = "";

        public bool TryAcceptStart(string sessionId, string joinerDeviceId, byte[] joinerKem65, string commitB64,
            long nowUnix, out string nonceAB64, out string reason)
        {
            nonceAB64 = "";
            byte[]? sessionRaw = ExchangeE2e.Base64UrlDecode(sessionId);
            byte[]? commitRaw = ExchangeE2e.Base64UrlDecode(commitB64);
            if (sessionRaw == null || sessionRaw.Length != ExchangeCircleSas.SessionIdRawSize
                || commitRaw == null || commitRaw.Length != ExchangeCircleSas.CommitSize
                || string.IsNullOrEmpty(joinerDeviceId) || !ExchangeDeviceKey.IsValidPublicPoint(joinerKem65))
            {
                reason = ExchangeCodes.InvalidPayload;
                return false;
            }

            lock (_gate)
            {
                ExpireIfNeededLocked(nowUnix);
                if (nowUnix < _cooldownUntilUnix) { reason = "rate-limited"; return false; }
                if (_active != null) { reason = "busy"; return false; }
                while (_recentStarts.Count > 0 && nowUnix - _recentStarts.Peek() >= ExchangeCircleSas.RateWindowSeconds)
                    _recentStarts.Dequeue();
                if (_recentStarts.Count >= ExchangeCircleSas.MaxSessionsPerWindow) { reason = "rate-limited"; return false; }

                byte[] nonceA = new byte[ExchangeCircleSas.NonceSize];
                ExchangeE2e.FillRandom(nonceA);
                _recentStarts.Enqueue(nowUnix);
                _active = new ActivePrompt
                {
                    SessionId = sessionId,
                    SessionIdRaw = sessionRaw,
                    JoinerDeviceId = joinerDeviceId,
                    JoinerKem = (byte[])joinerKem65.Clone(),
                    CommitB = commitRaw,
                    NonceA = nonceA,
                    StartedAtUnix = nowUnix,
                };
                ActiveSasCode = "";
                nonceAB64 = ExchangeE2e.Base64UrlEncode(nonceA);
                reason = "";
                return true;
            }
        }

        public bool TryHandleReveal(string sessionId, string joinerDeviceId, byte[] scopeBytes,
            string approverDeviceId, byte[] approverKem65, string nonceBB64, long nowUnix,
            out string sasCode, out string abortReason)
        {
            sasCode = "";
            abortReason = "";
            byte[]? nonceB = ExchangeE2e.Base64UrlDecode(nonceBB64);
            if (nonceB == null || nonceB.Length != ExchangeCircleSas.NonceSize)
            {
                abortReason = "mismatch";
                return false;
            }

            lock (_gate)
            {
                if (_active == null || !string.Equals(_active.SessionId, sessionId, StringComparison.Ordinal)
                    || !string.Equals(_active.JoinerDeviceId, joinerDeviceId, StringComparison.Ordinal))
                {
                    abortReason = "expired";
                    return false;
                }
                if (nowUnix - _active.StartedAtUnix > ExchangeCircleSas.SessionTtlSeconds)
                {
                    ClearActiveWithCooldownLocked(nowUnix);
                    abortReason = "expired";
                    return false;
                }
                if (_active.Revealed)
                {
                    abortReason = "mismatch";
                    return false;
                }
                _active.Revealed = true;

                if (!ExchangeCircleSas.VerifyCommitB(_active.SessionIdRaw, scopeBytes, joinerDeviceId, _active.JoinerKem, nonceB, _active.CommitB))
                {
                    ClearActiveWithCooldownLocked(nowUnix);
                    abortReason = "mismatch";
                    return false;
                }

                byte[] digest = ExchangeCircleSas.ComputeSas(_active.SessionIdRaw, scopeBytes,
                    approverDeviceId, approverKem65, joinerDeviceId, _active.JoinerKem, _active.NonceA, nonceB, out sasCode);
                _active.SasDigest = digest;
                ActiveSasCode = sasCode;
                return true;
            }
        }

        public async Task<ExchangeOutcome<string>> ConfirmAsync(ExchangeClient client, ExchangeSession session,
            ExchangeAccountEntry entry, ExchangeDeviceKey ownKey, IExchangeCircleSecretStore circleStore,
            string sessionId, long nowUnix, CancellationToken ct, DateTime? utcNow = null)
        {
            ActivePrompt? prompt;
            lock (_gate)
            {
                ExpireIfNeededLocked(nowUnix);
                if (_active == null || !string.Equals(_active.SessionId, sessionId, StringComparison.Ordinal) || _active.SasDigest == null)
                    return ExchangeOutcome.Fail<string>("expired");
                prompt = _active;
                _active = null;
                ActiveSasCode = "";
            }

            ExchangeCircleSecret? state = circleStore.Load(entry.Id);
            if (state == null) return ExchangeOutcome.Fail<string>(ExchangeCodes.Unavailable);
            string joinerKemB64 = ExchangeE2e.Base64UrlEncode(prompt.JoinerKem);
            if (!ExchangeCircleWorkflow.TryPinKey(entry, prompt.JoinerDeviceId, joinerKemB64))
                return ExchangeOutcome.Fail<string>(ExchangeCodes.KeyChanged);

            var payload = new ExchangeCircleJoinPayload
            {
                Version = ExchangeCircle.CircleVersion,
                LinkId = prompt.SessionId,
                Method = ExchangeCircleLink.JoinMethodSas,
                CircleId = state.CircleId,
                Epoch = state.Epoch,
                CircleSecret = state.CircleSecret,
                Proof = ExchangeE2e.Base64UrlEncode(prompt.SasDigest!),
                IssuedAt = ExchangeCircleWorkflow.UtcIsoNow(utcNow),
            };
            string boxJson = ExchangeCircleLink.SealJoinBox(payload, entry.DeviceId, ownKey,
                new ExchangeE2eRecipient(prompt.JoinerDeviceId, prompt.JoinerKem));
            string boxId = ExchangeEnrollment.NewDeviceId();
            ExchangeOutcome<ExchangeCircleOk> put = await client.CircleBoxPutAsync(session, boxId,
                ExchangeWire.CircleBoxKindJoin, prompt.SessionId, null, new[] { prompt.JoinerDeviceId }, boxJson, ct).ConfigureAwait(false);
            if (!put.Ok) return ExchangeOutcome.Fail<string>(put.Code);

            if (!state.VerifiedMemberIds.Contains(prompt.JoinerDeviceId, StringComparer.Ordinal))
            {
                state.VerifiedMemberIds.Add(prompt.JoinerDeviceId);
                circleStore.Save(entry.Id, state);
            }
            return ExchangeOutcome.Success(boxId);
        }

        public void Abort(string sessionId, long nowUnix)
        {
            lock (_gate)
            {
                if (_active != null && string.Equals(_active.SessionId, sessionId, StringComparison.Ordinal))
                    ClearActiveWithCooldownLocked(nowUnix);
            }
        }

        private void ExpireIfNeededLocked(long nowUnix)
        {
            if (_active != null && nowUnix - _active.StartedAtUnix > ExchangeCircleSas.SessionTtlSeconds)
                ClearActiveWithCooldownLocked(nowUnix);
        }

        private void ClearActiveWithCooldownLocked(long nowUnix)
        {
            if (_active != null) ExchangeE2e.Wipe(_active.NonceA);
            _active = null;
            ActiveSasCode = "";
            _cooldownUntilUnix = nowUnix + ExchangeCircleSas.CooldownSeconds;
        }
    }

    /// <summary>Joiner-side 3-message commit-before-reveal SAS state machine (180 s TTL, strictly first accept).</summary>
    internal sealed class ExchangeCircleSasJoinerSession
    {
        public string SessionId { get; private set; } = "";
        public string ApproverDeviceId { get; private set; } = "";
        public string SasCode { get; private set; } = "";
        private byte[] _sessionIdRaw = new byte[0];
        private byte[] _nonceB = new byte[0];
        private byte[] _approverKem = new byte[0];
        private byte[]? _sasDigest;
        private long _startedAtUnix;
        private bool _accepted;

        public string Start(string approverDeviceId, byte[] scopeBytes, string joinerDeviceId, byte[] joinerKem65, long nowUnix)
        {
            ApproverDeviceId = approverDeviceId;
            _sessionIdRaw = new byte[ExchangeCircleSas.SessionIdRawSize];
            _nonceB = new byte[ExchangeCircleSas.NonceSize];
            ExchangeE2e.FillRandom(_sessionIdRaw);
            ExchangeE2e.FillRandom(_nonceB);
            SessionId = ExchangeE2e.Base64UrlEncode(_sessionIdRaw);
            _startedAtUnix = nowUnix;
            _accepted = false;
            _sasDigest = null;
            SasCode = "";
            byte[] commit = ExchangeCircleSas.ComputeCommitB(_sessionIdRaw, scopeBytes, joinerDeviceId, joinerKem65, _nonceB);
            return ExchangeE2e.Base64UrlEncode(commit);
        }

        public bool TryAccept(string sessionId, string fromDeviceId, string nonceAB64, byte[] scopeBytes,
            byte[] approverKem65, string joinerDeviceId, byte[] joinerKem65, long nowUnix,
            out string revealNonceBB64, out string sasCode, out string reason)
        {
            revealNonceBB64 = "";
            sasCode = "";
            if (_accepted) { reason = "already-accepted"; return false; }
            if (!string.Equals(sessionId, SessionId, StringComparison.Ordinal)
                || !string.Equals(fromDeviceId, ApproverDeviceId, StringComparison.Ordinal))
            {
                reason = "mismatch";
                return false;
            }
            if (nowUnix - _startedAtUnix > ExchangeCircleSas.SessionTtlSeconds)
            {
                reason = "expired";
                return false;
            }
            byte[]? nonceA = ExchangeE2e.Base64UrlDecode(nonceAB64);
            if (nonceA == null || nonceA.Length != ExchangeCircleSas.NonceSize || !ExchangeDeviceKey.IsValidPublicPoint(approverKem65))
            {
                reason = ExchangeCodes.InvalidPayload;
                return false;
            }

            _accepted = true;
            _approverKem = (byte[])approverKem65.Clone();
            _sasDigest = ExchangeCircleSas.ComputeSas(_sessionIdRaw, scopeBytes, ApproverDeviceId, _approverKem,
                joinerDeviceId, joinerKem65, nonceA, _nonceB, out sasCode);
            SasCode = sasCode;
            revealNonceBB64 = ExchangeE2e.Base64UrlEncode(_nonceB);
            reason = "";
            return true;
        }

        public async Task<ExchangeOutcome<ExchangeCircleRecord>> CompleteFromBoxAsync(ExchangeClient client,
            ExchangeSession session, ExchangeAccountEntry entry, ExchangeDeviceKey ownKey,
            IExchangeCircleSecretStore circleStore, ExchangeCircleBoxRecord boxRecord, CancellationToken ct)
        {
            if (_sasDigest == null || _approverKem.Length != ExchangeDeviceKey.PublicSize)
                return ExchangeOutcome.Fail<ExchangeCircleRecord>(ExchangeCodes.SealedFailed);

            if (!ExchangeCircleLink.TryOpenJoinBoxWithPinnedKey(boxRecord.BoxJson, SessionId,
                ExchangeCircleLink.JoinMethodSas, ApproverDeviceId, _approverKem, _sasDigest,
                entry.DeviceId, ownKey, out ExchangeCircleJoinPayload? payload, out _) || payload == null)
                return ExchangeOutcome.Fail<ExchangeCircleRecord>(ExchangeCodes.SealedFailed);

            string approverKemB64 = ExchangeE2e.Base64UrlEncode(_approverKem);
            if (!ExchangeCircleWorkflow.TryPinKey(entry, ApproverDeviceId, approverKemB64))
                return ExchangeOutcome.Fail<ExchangeCircleRecord>(ExchangeCodes.KeyChanged);

            var state = new ExchangeCircleSecret
            {
                CircleId = payload.CircleId,
                CircleSecret = payload.CircleSecret,
                Epoch = payload.Epoch,
                VerifiedMemberIds = new List<string> { ApproverDeviceId },
            };
            circleStore.Save(entry.Id, state);
            ExchangeE2e.Wipe(_nonceB);

            byte[] scope = ExchangeCircleWorkflow.ScopeBytesOf(entry, session.Welcome);
            ExchangeCircleRecord record = ExchangeCircleWorkflow.BuildOwnRecord(state, scope, entry.DeviceId, ownKey.PublicKem);
            ExchangeOutcome<bool> put = await client.CircleRecordPutAsync(session, record, ct).ConfigureAwait(false);
            if (!put.Ok) return ExchangeOutcome.Fail<ExchangeCircleRecord>(put.Code);
            await client.CircleBoxAckAsync(session, boxRecord.BoxId, ct).ConfigureAwait(false);
            return ExchangeOutcome.Success(record);
        }
    }
}
