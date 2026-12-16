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

        public bool Has(string feature) => Features.Contains(feature);
        public bool IsGuest => AccountKind == ExchangeAccountEntry.KindGuest;

        internal static ExchangeWelcome From(ExchangeFrame f)
        {
            var w = new ExchangeWelcome
            {
                Account = f.Str("account"),
                AccountKind = f.Str("accountKind") == ExchangeAccountEntry.KindGuest ? ExchangeAccountEntry.KindGuest : ExchangeAccountEntry.KindMember,
                ServerVersion = f.Str("serverVersion"),
                DeviceToken = f.Str("deviceToken"),
                KeepaliveSeconds = f.Long("keepaliveSeconds"),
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
        public string DeviceId = "";
        public string DeviceName = "";
        public string DeviceKem = "";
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
            if (r.Login.Length == 0 || r.Password.Length == 0 || r.DeviceId.Length == 0)
                return ExchangeOutcome.Fail<ExchangeWelcome>(ExchangeCodes.EmptyCredential);
            if (r.Login.Length > MaxLoginChars || Encoding.UTF8.GetByteCount(r.Password) > MaxPasswordBytes
                || HasControl(r.Login) || HasControl(r.Password))
                return ExchangeOutcome.Fail<ExchangeWelcome>(ExchangeCodes.BadCredentials);

            ExchangeConnection? conn = null;
            bool handshake = false;
            try
            {
                conn = await _transport.ConnectAsync(r.Host, r.Port, r.Pin, false, ct).ConfigureAwait(false);
                handshake = true;
                await conn.SendAsync(ExchangeMembers.Enroll(r.Login, r.Password, r.DeviceId,
                    Clip(r.DeviceName.Length == 0 ? Environment.MachineName : r.DeviceName, MaxDeviceNameChars),
                    _productVersion, r.DeviceKem), ct).ConfigureAwait(false);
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
                peers.Add(new ExchangePeer
                {
                    DeviceId = d.Str("deviceId"),
                    Name = d.Str("deviceName"),
                    Capable = d.Strings("capabilities").Contains(ExchangeWire.CapabilityE2e),
                    CommandCapable = d.Strings("capabilities").Contains(ExchangeWire.CapabilityCommand),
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

        private static long TicksOf(string rfc3339)
        {
            if (rfc3339.Length == 0) return 0;
            return DateTimeOffset.TryParse(rfc3339, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out DateTimeOffset parsed) ? parsed.UtcTicks : 0;
        }
    }
}
