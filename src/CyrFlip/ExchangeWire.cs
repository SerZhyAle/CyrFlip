using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace CyrFlip
{
    /// <summary>
    /// The framing of the exchange server wire (<c>DEVICE-EXCHANGE</c> 7.1, ticket S0074): a 4-byte unsigned
    /// big-endian length, then that many bytes of one UTF-8 JSON object, <c>schemaVersion</c> 2 first. Pure -
    /// it knows no socket - so the corpus of transcripts the catalog publishes can be replayed against it.
    /// </summary>
    internal static class ExchangeWire
    {
        public const int SchemaVersion = 2;

        /// <summary>Largest frame until a stream is authenticated (<c>welcome</c> or <c>enrolled</c> included).</summary>
        public const int MaxFramePreAuth = 16384;

        /// <summary>Largest frame once it is, in both directions (item T).</summary>
        public const int MaxFramePostAuth = 262144;

        /// <summary>The product value this program enrolls under (<c>DEVICE-EXCHANGE</c> 6.1, item BV).</summary>
        public const string Product = "cyrflip-windows";

        public const string RoleClipboard = "clipboard";
        public const string CapabilityE2e = "e2e-v1";
        /// <summary>DEVICE-EXCHANGE 1.18 item GC: this device takes commands (REMOTE-CONTROL rule 1; the switch says whether it will).</summary>
        public const string CapabilityCommand = "command-v1";
        /// <summary>Item GC: the server carries <c>command-request</c> and <c>command-result</c>; listed only with <c>sealed</c>.</summary>
        public const string FeatureCommand = "command";
        /// <summary>DEVICE-EXCHANGE 1.15 item FQ / 1.39 item IG: this device answers remote schedule requests.</summary>
        public const string CapabilitySchedule = "schedule-v1";
        /// <summary>Item FQ: the server carries <c>schedule-request</c> and <c>schedule-result</c>; listed only with <c>sealed</c>.</summary>
        public const string FeatureSchedule = "schedule";
        /// <summary>DEVICE-EXCHANGE 1.43 section 67: this device speaks <c>circle-v1</c> (always beside <c>e2e-v1</c>).</summary>
        public const string CapabilityCircle = ExchangeCircle.CapabilityCircle;
        /// <summary>DEVICE-EXCHANGE 1.43 section 67: the server carries <c>circle-*</c> frames; listed only with <c>sealed</c>.</summary>
        public const string FeatureCircle = ExchangeCircle.FeatureCircle;
        public const string CircleBoxKindJoin = "join";
        public const string CircleBoxKindSecret = "secret";
        public const int CircleBoxesPerAccountDefault = 32;
        public const long CircleBytesPerAccountDefault = 4194304L;
        public const int CircleJoinRetentionSeconds = 600;
        public const int CircleSecretRetentionSeconds = 2592000;
        /// <summary>Item FR: the HPKE context for a <c>schedule-request</c> box.</summary>
        public static string ScheduleRequestContext(string requestId) => "schedule:" + requestId;
        /// <summary>Item FR: the HPKE context for a <c>schedule-result</c> box.</summary>
        public static string ScheduleResultContext(string requestId) => "schedule-result:" + requestId;
        /// <summary>The keepalive interval this device proposes for its resident control stream (7.3, item F; clamped 10..120).</summary>
        public const int ProposedKeepaliveSeconds = 30;
        public const string FeatureClipboard = "clipboard";
        public const string FeatureSealed = "sealed";
        /// <summary>The server keeps application settings standards (<c>DEVICE-EXCHANGE</c> 1.12, item EO).</summary>
        public const string FeatureSettings = "settings";
        /// <summary>The notes store of an account (DEVICE-EXCHANGE 1.13, item FI): listed only together with <see cref="FeatureSealed"/>.</summary>
        public const string FeatureNotes = "notes";
        /// <summary>The role a device declares at <c>enroll</c> to receive the account's notes (item FI).</summary>
        public const string RoleNotes = "notes";

        public const string KindSealed = "sealed";

        /// <summary>One frame, encoded: <paramref name="members"/> follow <c>schemaVersion</c> in the order given.</summary>
        public static byte[] Encode(ExchangeMembers members)
        {
            var body = new StringBuilder(256);
            body.Append("{\"schemaVersion\":").Append(SchemaVersion.ToString(CultureInfo.InvariantCulture));
            foreach (KeyValuePair<string, object?> member in members.Items)
            {
                body.Append(',');
                ExchangeJson.WriteString(body, member.Key);
                body.Append(':');
                ExchangeJson.WriteValue(body, member.Value);
            }
            body.Append('}');

            byte[] text = Encoding.UTF8.GetBytes(body.ToString());
            if (text.Length > MaxFramePostAuth)
                throw new ExchangeProtocolException("frame-too-large");
            byte[] frame = new byte[4 + text.Length];
            frame[0] = (byte)(text.Length >> 24);
            frame[1] = (byte)(text.Length >> 16);
            frame[2] = (byte)(text.Length >> 8);
            frame[3] = (byte)text.Length;
            Buffer.BlockCopy(text, 0, frame, 4, text.Length);
            return frame;
        }

        public static async Task WriteFrameAsync(Stream stream, ExchangeMembers members, CancellationToken ct)
        {
            byte[] frame = Encode(members);
            await stream.WriteAsync(frame, 0, frame.Length, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }

        /// <summary>
        /// The next frame, or null when the stream ended cleanly between two frames. A length of zero or above
        /// the limit in force, a body that is not one JSON object, and a stream that ends inside a frame are
        /// <see cref="ExchangeProtocolException"/> - the contract closes the stream on each of them.
        /// </summary>
        public static async Task<ExchangeFrame?> ReadFrameAsync(Stream stream, bool authenticated, CancellationToken ct)
        {
            byte[] header = new byte[4];
            int read = 0;
            while (read < 4)
            {
                int n = await stream.ReadAsync(header, read, 4 - read, ct).ConfigureAwait(false);
                if (n == 0)
                {
                    if (read == 0) return null;
                    throw new ExchangeProtocolException("truncated-frame");
                }
                read += n;
            }

            uint length = ((uint)header[0] << 24) | ((uint)header[1] << 16) | ((uint)header[2] << 8) | header[3];
            uint limit = authenticated ? (uint)MaxFramePostAuth : (uint)MaxFramePreAuth;
            if (length == 0 || length > limit)
                throw new ExchangeProtocolException("frame-length");

            byte[] body = new byte[length];
            int have = 0;
            while (have < body.Length)
            {
                int n = await stream.ReadAsync(body, have, body.Length - have, ct).ConfigureAwait(false);
                if (n == 0) throw new ExchangeProtocolException("truncated-frame");
                have += n;
            }
            return Decode(body);
        }

        /// <summary>One frame body (the JSON, no length) as a view; anything that is not one object is a protocol error.</summary>
        public static ExchangeFrame Decode(byte[] body)
        {
            object? parsed;
            try
            {
                string text = new UTF8Encoding(false, true).GetString(body);
                parsed = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 32 }.DeserializeObject(text);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException || ex is FormatException)
            {
                throw new ExchangeProtocolException("not-json");
            }
            var map = parsed as Dictionary<string, object>;
            if (map == null) throw new ExchangeProtocolException("not-an-object");
            return new ExchangeFrame(map);
        }
    }

    /// <summary>The wire broke a rule of 7.1; the reason word is for the log, never for a person.</summary>
    internal sealed class ExchangeProtocolException : Exception
    {
        public ExchangeProtocolException(string reason) : base(reason) { }
    }

    /// <summary>
    /// The members of a frame about to be written, in order. A value is a string, a number, a bool, null, another
    /// <see cref="ExchangeMembers"/>, a list of those, or <see cref="ExchangeRawJson"/> (a box another layer built).
    /// </summary>
    internal sealed class ExchangeMembers
    {
        private readonly List<KeyValuePair<string, object?>> _items = new List<KeyValuePair<string, object?>>();

        public IReadOnlyList<KeyValuePair<string, object?>> Items => _items;

        public ExchangeMembers(string type)
        {
            _items.Add(new KeyValuePair<string, object?>("type", type));
        }

        public ExchangeMembers Add(string name, object? value)
        {
            _items.Add(new KeyValuePair<string, object?>(name, value));
            return this;
        }

        /// <summary>The same as <see cref="Add"/>, but nothing is added for a null or empty string.</summary>
        public ExchangeMembers AddIfSet(string name, string? value)
        {
            if (!string.IsNullOrEmpty(value)) _items.Add(new KeyValuePair<string, object?>(name, value));
            return this;
        }

        // ---- the envelopes this program sends (DEVICE-EXCHANGE 7.2, 7.4, items BW and BY) ----

        public static ExchangeMembers Hello(string deviceId, string deviceToken, string productVersion)
            => new ExchangeMembers("hello")
                .Add("deviceId", deviceId)
                .Add("deviceToken", deviceToken)
                .Add("productVersion", productVersion);

        public static ExchangeMembers Enroll(string login, string password, string deviceId, string deviceName,
            string productVersion, string e2eKemBase64Url, bool declareSchedule = false, string pairingCode = "",
            ExchangeCircleRecord? circle = null)
        {
            if (!string.IsNullOrEmpty(password) && !string.IsNullOrEmpty(pairingCode))
                throw new ArgumentException("Enroll accepts either password or pairingCode, never both.");
            var m = new ExchangeMembers("enroll").Add("login", login);
            if (!string.IsNullOrEmpty(pairingCode)) m.Add("pairingCode", pairingCode);
            else m.Add("password", password);
            m
                .Add("deviceId", deviceId)
                .Add("deviceName", deviceName)
                .Add("product", ExchangeWire.Product)
                .Add("productVersion", productVersion)
                .Add("platform", "windows")
                .Add("roles", new object[] { ExchangeWire.RoleClipboard, ExchangeWire.RoleNotes })
                .Add("capabilities", declareSchedule
                    ? new object[] { ExchangeWire.CapabilityE2e, ExchangeWire.CapabilityCommand, ExchangeWire.CapabilitySchedule, ExchangeWire.CapabilityCircle }
                    : new object[] { ExchangeWire.CapabilityE2e, ExchangeWire.CapabilityCommand, ExchangeWire.CapabilityCircle })
                .Add("e2eKey", new ExchangeMembers.Plain().Add("v", 1).Add("kem", e2eKemBase64Url));
            if (circle != null) m.Add("circle", new ExchangeRawJson(circle.ToJson()));
            return m;
        }

        /// <summary><c>hello</c> of the resident control stream, with the keepalive proposal of item F.</summary>
        public static ExchangeMembers HelloResident(string deviceId, string deviceToken, string productVersion, int keepaliveSeconds)
            => Hello(deviceId, deviceToken, productVersion).Add("keepaliveSeconds", keepaliveSeconds);

        /// <summary>7.3: answered by a <c>keepalive</c>; a stream that brings nothing for three intervals is dead.</summary>
        public static ExchangeMembers Keepalive() => new ExchangeMembers("keepalive");

        /// <summary>7.3: going offline on purpose; no answer.</summary>
        public static ExchangeMembers Bye() => new ExchangeMembers("bye");

        /// <summary>
        /// Item GC, the target's hop of <c>command-result</c>: the answer sealed under <c>command-result:&lt;requestId&gt;</c> to
        /// the controller alone.
        /// </summary>
        public static ExchangeMembers CommandResult(string toDeviceId, string requestId, string boxJson)
            => new ExchangeMembers("command-result")
                .Add("toDeviceId", toDeviceId)
                .Add("requestId", requestId)
                .Add("box", new ExchangeRawJson(boxJson));

        /// <summary>
        /// Item GC, the controller's hop of <c>command-request</c> (REMOTE-CONTROL rule 25, ticket CYRFLP-0156): the
        /// request sealed under <c>command:&lt;requestId&gt;</c> to the one target device alone.
        /// </summary>
        public static ExchangeMembers CommandRequest(string toDeviceId, string requestId, string boxJson)
            => new ExchangeMembers("command-request")
                .Add("toDeviceId", toDeviceId)
                .Add("requestId", requestId)
                .Add("box", new ExchangeRawJson(boxJson));

        /// <summary>
        /// Item FQ, the requester's hop of <c>schedule-request</c> (DEVICE-EXCHANGE 1.15): the request sealed under
        /// <c>schedule:&lt;requestId&gt;</c> to the one answering device alone.
        /// </summary>
        public static ExchangeMembers ScheduleRequest(string toDeviceId, string requestId, string boxJson)
            => new ExchangeMembers("schedule-request")
                .Add("toDeviceId", toDeviceId)
                .Add("requestId", requestId)
                .Add("box", new ExchangeRawJson(boxJson));

        /// <summary>
        /// Item FQ, the answering device's hop of <c>schedule-result</c> (DEVICE-EXCHANGE 1.15): the answer sealed under
        /// <c>schedule-result:&lt;requestId&gt;</c> to the requester alone.
        /// </summary>
        public static ExchangeMembers ScheduleResult(string toDeviceId, string requestId, string boxJson)
            => new ExchangeMembers("schedule-result")
                .Add("toDeviceId", toDeviceId)
                .Add("requestId", requestId)
                .Add("box", new ExchangeRawJson(boxJson));

        public static ExchangeMembers List() => new ExchangeMembers("list");

        /// <summary><c>pairing-request</c> (DEVICE-EXCHANGE 7.4): requests a single-use pairing code on the control stream.</summary>
        public static ExchangeMembers PairingRequest() => new ExchangeMembers("pairing-request");

        public static ExchangeMembers Revoke(string deviceId) => new ExchangeMembers("revoke").Add("deviceId", deviceId);

        // ---- personal access circle (DEVICE-EXCHANGE 1.43 section 67) ----

        /// <summary><c>circle-record-put</c>: updates the caller's <c>circle</c> record, or clears it when null.</summary>
        public static ExchangeMembers CircleRecordPut(ExchangeCircleRecord? circle)
            => new ExchangeMembers("circle-record-put")
                .Add("circle", circle == null ? null : (object)new ExchangeRawJson(circle.ToJson()));

        /// <summary><c>circle-join-request</c>: stateless live relay carrying the joiner's possession proof.</summary>
        public static ExchangeMembers CircleJoinRequest(string toDeviceId, string linkId, string proof)
            => new ExchangeMembers("circle-join-request")
                .Add("toDeviceId", toDeviceId)
                .Add("linkId", linkId)
                .Add("proof", proof);

        /// <summary><c>circle-sas-start</c>: commit-before-reveal SAS start frame (rate-limited).</summary>
        public static ExchangeMembers CircleSasStart(string toDeviceId, string sessionId, string commit)
            => new ExchangeMembers("circle-sas-start")
                .Add("toDeviceId", toDeviceId)
                .Add("sessionId", sessionId)
                .Add("commit", commit);

        /// <summary><c>circle-sas-accept</c>: approver's nonce challenge for a SAS session.</summary>
        public static ExchangeMembers CircleSasAccept(string toDeviceId, string sessionId, string nonce)
            => new ExchangeMembers("circle-sas-accept")
                .Add("toDeviceId", toDeviceId)
                .Add("sessionId", sessionId)
                .Add("nonce", nonce);

        /// <summary><c>circle-sas-reveal</c>: joiner's nonce reveal after receiving the first accept.</summary>
        public static ExchangeMembers CircleSasReveal(string toDeviceId, string sessionId, string nonce)
            => new ExchangeMembers("circle-sas-reveal")
                .Add("toDeviceId", toDeviceId)
                .Add("sessionId", sessionId)
                .Add("nonce", nonce);

        /// <summary><c>circle-sas-abort</c>: cancels a SAS session (<c>mismatch</c>, <c>declined</c>, or <c>expired</c>).</summary>
        public static ExchangeMembers CircleSasAbort(string toDeviceId, string sessionId, string reason)
            => new ExchangeMembers("circle-sas-abort")
                .Add("toDeviceId", toDeviceId)
                .Add("sessionId", sessionId)
                .Add("reason", reason);

        /// <summary><c>circle-box-put</c>: stores an opaque <c>join</c> or <c>secret</c> box for online/offline targets.</summary>
        public static ExchangeMembers CircleBoxPut(string boxId, string kind, string contextRef, uint? epoch,
            IReadOnlyList<string> toDeviceIds, string boxJson)
        {
            if (string.IsNullOrEmpty(boxId)) throw new ArgumentException("boxId is required.", nameof(boxId));
            if (string.IsNullOrEmpty(contextRef)) throw new ArgumentException("contextRef is required.", nameof(contextRef));
            if (string.IsNullOrEmpty(boxJson)) throw new ArgumentException("boxJson is required.", nameof(boxJson));
            if (Encoding.UTF8.GetByteCount(boxJson) > ExchangeCircle.MaxWireBoxJsonBytes)
                throw new ArgumentException("Circle box JSON exceeds 98304 bytes.", nameof(boxJson));
            if (toDeviceIds == null) throw new ArgumentNullException(nameof(toDeviceIds));

            bool isJoin = string.Equals(kind, ExchangeWire.CircleBoxKindJoin, StringComparison.Ordinal);
            bool isSecret = string.Equals(kind, ExchangeWire.CircleBoxKindSecret, StringComparison.Ordinal);
            if (!isJoin && !isSecret) throw new ArgumentException("kind must be 'join' or 'secret'.", nameof(kind));
            if (isJoin && toDeviceIds.Count != 1)
                throw new ArgumentException("Join boxes must target exactly 1 device.", nameof(toDeviceIds));
            if (isSecret && (toDeviceIds.Count < 1 || toDeviceIds.Count > ExchangeCircle.MaxRecipients))
                throw new ArgumentException("Secret boxes must target 1..40 devices.", nameof(toDeviceIds));
            if (isJoin && epoch.HasValue)
                throw new ArgumentException("Join boxes must omit epoch.", nameof(epoch));
            if (isSecret && (!epoch.HasValue || epoch.Value < ExchangeCircle.MinEpoch))
                throw new ArgumentException("Secret boxes require epoch >= 1.", nameof(epoch));

            var targets = new object[toDeviceIds.Count];
            for (int i = 0; i < toDeviceIds.Count; i++) targets[i] = toDeviceIds[i];

            var m = new ExchangeMembers("circle-box-put")
                .Add("boxId", boxId)
                .Add("kind", kind)
                .Add("contextRef", contextRef);
            if (isSecret) m.Add("epoch", (long)epoch!.Value);
            return m
                .Add("toDeviceIds", targets)
                .Add("box", new ExchangeRawJson(boxJson));
        }

        /// <summary><c>circle-box-list</c>: fetches pending boxes from offset <paramref name="since"/>.</summary>
        public static ExchangeMembers CircleBoxList(long since)
            => new ExchangeMembers("circle-box-list").Add("since", since < 0 ? 0 : since);

        /// <summary><c>circle-box-ack</c>: removes the caller from a box's pending recipient set.</summary>
        public static ExchangeMembers CircleBoxAck(string boxId)
            => new ExchangeMembers("circle-box-ack").Add("boxId", boxId);

        /// <summary>
        /// <c>password-change</c> (item AT, amended by section 7.4): <c>keepDevices</c> is emitted only when true,
        /// so false/absent leaves older servers and callers unchanged.
        /// </summary>
        public static ExchangeMembers PasswordChange(string oldPassword, string newPassword, bool keepDevices = false)
        {
            var m = new ExchangeMembers("password-change")
                .Add("oldPassword", oldPassword)
                .Add("newPassword", newPassword);
            if (keepDevices) m.Add("keepDevices", true);
            return m;
        }

        public static ExchangeMembers ClipboardInfo() => new ExchangeMembers("clipboard-info");

        public static ExchangeMembers ClipboardGet(string? clipId)
            => new ExchangeMembers("clipboard-get").AddIfSet("clipId", clipId);

        /// <summary>
        /// A sealed put (item DN): <c>kind</c> "sealed", <c>size</c> the sealed bytes, the box - and no
        /// <c>mimeType</c> and no <c>name</c>, which would name the value in clear.
        /// </summary>
        public static ExchangeMembers ClipboardPutSealed(long sealedSize, string boxJson)
            => new ExchangeMembers("clipboard-put")
                .Add("kind", ExchangeWire.KindSealed)
                .Add("size", sealedSize)
                .Add("sealed", new ExchangeRawJson(boxJson));

        /// <summary>
        /// <c>settings_save_standard</c> (item EO): the payload travels as a string; <c>timestamp</c> is informational
        /// and the server never orders by it. The frame names are snake case on purpose - they are the contract's.
        /// </summary>
        public static ExchangeMembers SettingsSaveStandard(string appId, int formatVersion, string settingsPayload, DateTime utcNow)
            => new ExchangeMembers("settings_save_standard")
                .Add("appId", appId)
                .Add("formatVersion", formatVersion)
                .Add("settingsPayload", settingsPayload)
                .Add("timestamp", utcNow.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));

        public static ExchangeMembers SettingsGetStandard(string appId)
            => new ExchangeMembers("settings_get_standard").Add("appId", appId);

        /// <summary>
        /// <c>notes_list</c> (DEVICE-EXCHANGE 1.13/1.17, items FI and FW): every record above <paramref name="since"/>;
        /// <paramref name="full"/> is true only when continuing a paged <c>full</c> listing after <c>more: true</c>.
        /// </summary>
        public static ExchangeMembers NotesList(long since, bool full = false)
        {
            var m = new ExchangeMembers("notes_list").Add("since", since < 0 ? 0 : since);
            if (full) m.Add("full", true);
            return m;
        }

        /// <summary>
        /// <c>notes_put</c> (item FI): <c>baseRevision</c> is the revision last seen for this note, 0 for a note the
        /// server never stored; a delete carries no box, every other put carries one (item FG - nothing in clear).
        /// </summary>
        public static ExchangeMembers NotesPut(string noteId, long baseRevision, bool deleted, string? boxJson)
        {
            var m = new ExchangeMembers("notes_put")
                .Add("noteId", noteId)
                .Add("baseRevision", baseRevision < 0 ? 0 : baseRevision)
                .Add("deleted", deleted);
            if (!deleted)
            {
                if (string.IsNullOrEmpty(boxJson)) throw new ArgumentException("A note is never put without its box.", nameof(boxJson));
                m.Add("sealed", new ExchangeRawJson(boxJson!));
            }
            return m;
        }

        /// <summary>An object member without a <c>type</c> (the nested <c>e2eKey</c>).</summary>
        internal sealed class Plain
        {
            private readonly List<KeyValuePair<string, object?>> _items = new List<KeyValuePair<string, object?>>();
            public IReadOnlyList<KeyValuePair<string, object?>> Items => _items;
            public Plain Add(string name, object? value)
            {
                _items.Add(new KeyValuePair<string, object?>(name, value));
                return this;
            }
        }
    }

    /// <summary>JSON text that is already a value (the sealed box); written as it is.</summary>
    internal sealed class ExchangeRawJson
    {
        public readonly string Json;
        public ExchangeRawJson(string json) { Json = json; }
    }

    /// <summary>A minimal JSON writer: stable member order, no HTML escaping, UTF-8 left as it is.</summary>
    internal static class ExchangeJson
    {
        public static void WriteValue(StringBuilder sb, object? value)
        {
            switch (value)
            {
                case null: sb.Append("null"); break;
                case string s: WriteString(sb, s); break;
                case bool b: sb.Append(b ? "true" : "false"); break;
                case int i: sb.Append(i.ToString(CultureInfo.InvariantCulture)); break;
                case long l: sb.Append(l.ToString(CultureInfo.InvariantCulture)); break;
                case ExchangeRawJson raw: sb.Append(raw.Json); break;
                case ExchangeMembers.Plain plain: WriteObject(sb, plain.Items); break;
                case System.Collections.IEnumerable list:
                    sb.Append('[');
                    bool first = true;
                    foreach (object? item in list)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        WriteValue(sb, item);
                    }
                    sb.Append(']');
                    break;
                default: throw new ArgumentException("unsupported JSON value " + value.GetType().Name);
            }
        }

        private static void WriteObject(StringBuilder sb, IReadOnlyList<KeyValuePair<string, object?>> items)
        {
            sb.Append('{');
            for (int i = 0; i < items.Count; i++)
            {
                if (i > 0) sb.Append(',');
                WriteString(sb, items[i].Key);
                sb.Append(':');
                WriteValue(sb, items[i].Value);
            }
            sb.Append('}');
        }

        public static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20 || c == '\u2028' || c == '\u2029')
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else
                            sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }

    /// <summary>A received frame: typed reads over the parsed members. Unknown members are ignored, never an error (7.1).</summary>
    internal sealed class ExchangeFrame
    {
        private readonly Dictionary<string, object> _members;

        public ExchangeFrame(Dictionary<string, object> members) { _members = members; }

        public string Type => Str("type");

        public bool Has(string name) => _members.ContainsKey(name);

        public string Str(string name)
            => _members.TryGetValue(name, out object? v) && v is string s ? s : "";

        /// <summary>An integer member, or -1 when it is absent, not a number or has a fraction.</summary>
        public long Long(string name)
        {
            if (!_members.TryGetValue(name, out object? v) || v == null) return -1;
            switch (v)
            {
                case int i: return i;
                case long l: return l;
                case decimal d: return d == decimal.Truncate(d) ? (long)d : -1;
                case double dbl: return dbl == Math.Floor(dbl) && Math.Abs(dbl) < 9e15 ? (long)dbl : -1;
                default: return -1;
            }
        }

        /// <summary>A boolean member; absent or not a boolean reads as false.</summary>
        public bool Bool(string name)
            => _members.TryGetValue(name, out object? v) && v is bool b && b;

        public ExchangeFrame? Obj(string name)
            => _members.TryGetValue(name, out object? v) && v is Dictionary<string, object> d ? new ExchangeFrame(d) : null;

        public IReadOnlyList<ExchangeFrame> Objects(string name)
        {
            var list = new List<ExchangeFrame>();
            if (_members.TryGetValue(name, out object? v) && v is object[] arr)
                foreach (object item in arr)
                    if (item is Dictionary<string, object> d) list.Add(new ExchangeFrame(d));
            return list;
        }

        public IReadOnlyList<string> Strings(string name)
        {
            var list = new List<string>();
            if (_members.TryGetValue(name, out object? v) && v is object[] arr)
                foreach (object item in arr)
                    if (item is string s) list.Add(s);
            return list;
        }

        /// <summary>A member re-serialized as JSON text - what the sealed box layer reads. Empty when absent.</summary>
        public string JsonOf(string name)
            => _members.TryGetValue(name, out object? v) && v is Dictionary<string, object>
                ? new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(v)
                : "";
    }
}
