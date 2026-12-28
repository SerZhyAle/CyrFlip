using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Security;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CyrFlip;

namespace CyrFlip.Tests
{
    /// <summary>One direction of a byte pipe: a blocking read until bytes arrive or the writer closes.</summary>
    internal sealed class PipeHalf : Stream
    {
        private readonly object _gate = new object();
        private readonly Queue<byte> _bytes = new Queue<byte>();
        private bool _closed;

        public void CloseWriting() { lock (_gate) { _closed = true; Monitor.PulseAll(_gate); } }

        public override int Read(byte[] buffer, int offset, int count)
        {
            lock (_gate)
            {
                while (_bytes.Count == 0)
                {
                    if (_closed) return 0;
                    Monitor.Wait(_gate);
                }
                int n = Math.Min(count, _bytes.Count);
                for (int i = 0; i < n; i++) buffer[offset + i] = _bytes.Dequeue();
                return n;
            }
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            lock (_gate)
            {
                if (_closed) throw new IOException("the pipe is closed");
                for (int i = 0; i < count; i++) _bytes.Enqueue(buffer[offset + i]);
                Monitor.PulseAll(_gate);
            }
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    /// <summary>A stream whose reads come from one pipe half and whose writes go to the other: one end of a connection.</summary>
    internal sealed class DuplexEnd : Stream
    {
        private readonly PipeHalf _in;
        private readonly PipeHalf _out;

        public DuplexEnd(PipeHalf input, PipeHalf output) { _in = input; _out = output; }

        public static void Pair(out DuplexEnd client, out DuplexEnd server)
        {
            var a = new PipeHalf();
            var b = new PipeHalf();
            client = new DuplexEnd(a, b); // the client reads a, writes b
            server = new DuplexEnd(b, a);
        }

        public void Close2() { _out.CloseWriting(); _in.CloseWriting(); }
        public override int Read(byte[] buffer, int offset, int count) => _in.Read(buffer, offset, count);
        public override void Write(byte[] buffer, int offset, int count) => _out.Write(buffer, offset, count);
        // net48's base Stream.ReadAsync/WriteAsync share one semaphore per Stream instance, deadlocking full-duplex reads with server pushes.
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => Task.Run(() => _in.Read(buffer, offset, count), cancellationToken);
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => Task.Run(() => _out.Write(buffer, offset, count), cancellationToken);
        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    internal sealed class InMemorySecretStore : IExchangeSecretStore
    {
        private readonly ConcurrentDictionary<string, ExchangeSecret> _secrets = new ConcurrentDictionary<string, ExchangeSecret>();
        public ExchangeSecret? Load(string entryId) => _secrets.TryGetValue(entryId, out ExchangeSecret? s) ? new ExchangeSecret { Token = s.Token, DevicePrivate = s.DevicePrivate } : null;
        public void Save(string entryId, ExchangeSecret secret) => _secrets[entryId] = new ExchangeSecret { Token = secret.Token, DevicePrivate = secret.DevicePrivate };
        public void Delete(string entryId) => _secrets.TryRemove(entryId, out _);
        public int Count => _secrets.Count;
    }

    internal sealed class FakeCircleBox
    {
        public string BoxId = "";
        public string Kind = "";
        public string ContextRef = "";
        public uint Epoch;
        public string StoredAt = "";
        public string SourceDeviceId = "";
        public string BoxJson = "";
        public readonly HashSet<string> PendingRecipients = new HashSet<string>(StringComparer.Ordinal);
    }

    internal sealed class FakeDevice
    {
        public string DeviceId = "";
        public string Name = "";
        public string Token = "";
        public string Kem = "";
        public bool Capable = true;
        public bool CircleCapable;
        public ExchangeCircleRecord? Circle;
        public List<string> Capabilities = new List<string>();
        public DateTime UpdatedAtUtc = new DateTime(2026, 10, 7, 12, 0, 0, DateTimeKind.Utc);
        public ExchangeDeviceKey? Key; // a test device that can open boxes
        public List<string> Roles = new List<string> { "clipboard" };
    }

    internal sealed class FakeAccount
    {
        public string Login = "";
        public string Password = "";
        public readonly HashSet<string> PairingCodes = new HashSet<string>(StringComparer.Ordinal);
        public string Kind = "member";
        public long ClipboardBytes = 5368709120L;
        public readonly List<FakeDevice> Devices = new List<FakeDevice>();

        // personal access circle (DEVICE-EXCHANGE 1.43 section 67)
        public int CircleBoxesPerAccount = ExchangeWire.CircleBoxesPerAccountDefault;
        public long CircleBytesPerAccount = ExchangeWire.CircleBytesPerAccountDefault;
        public readonly List<FakeCircleBox> CircleBoxes = new List<FakeCircleBox>();
        public readonly List<DateTime> SasStartAccountTimes = new List<DateTime>();
        public readonly Dictionary<string, List<DateTime>> SasStartDeviceTimes = new Dictionary<string, List<DateTime>>(StringComparer.Ordinal);
        public int CircleBoxPageSize = 50;

        // the one clipboard slot (22 item BU), in memory only
        public byte[]? SlotBytes;
        public string SlotBox = "";
        public string SlotKind = "";
        public string SlotClipId = "";
        public string SlotSourceDeviceId = "";
        public string SlotSourceDeviceName = "";
        public string SlotStoredAt = "";
        /// <summary>When set, the server announces this digest instead of the real one (a damaged transfer).</summary>
        public string? ShaOverride;

        // the settings standard of appId "cyrflip" (DEVICE-EXCHANGE 1.12, item EN): stored as received, never read
        public string? StandardPayload;
        public long StandardVersion;
        public string StandardUpdatedAt = "";

        // the notes store (DEVICE-EXCHANGE 1.13/1.17, items FG, FL, FX, FZ): one record per noteId, the latest; sealed, never opened
        public readonly List<ExchangeNoteRecord> Notes = new List<ExchangeNoteRecord>();
        public long NotesRevision;
        public long NotesHorizon;
        public int NotesCount = 5000;
        /// <summary>Item FZ default byte limit (256 MiB): sum of UTF-8 bytes of <c>sealed</c> over live records; tombstones count 0.</summary>
        public long NotesBytes = 268435456L;
        /// <summary>Item FX delivery bound: maximum body bytes of a single-record <c>notes_changes</c> frame.</summary>
        public int MaxNotesChangesFrameBytes = ExchangeWire.MaxFramePostAuth;
        public int NotesPageSize = 100;

        /// <summary>Item FZ measure: UTF-8 byte sum of <c>sealed</c> across live records.</summary>
        public long LiveNotesBytes() => Notes.Where(r => !r.Deleted).Sum(r => (long)Encoding.UTF8.GetByteCount(r.BoxJson));

        /// <summary>Purges every tombstone and raises the horizon to the highest revision purged (item FG).</summary>
        public void PurgeTombstones()
        {
            foreach (ExchangeNoteRecord r in Notes.Where(r => r.Deleted).ToList())
            {
                if (r.Revision > NotesHorizon) NotesHorizon = r.Revision;
                Notes.Remove(r);
            }
        }
    }

    /// <summary>
    /// A scripted exchange server in memory: the framing, enroll and hello, the control stream (list, clipboard-info,
    /// revoke) and the two data streams (clipboard-put, clipboard-get) of <c>DEVICE-EXCHANGE</c> 7.2 and 22, with the
    /// answers the FMS_Win server corpus shows. It does not look inside a box: it stores the sealed bytes and the
    /// box, hashes the bytes and serves them back, exactly like the real server (item DN).
    /// </summary>
    internal sealed class FakeExchangeServer : IExchangeTransport
    {
        public string Leaf = "SHA256:serverLeaf-AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
        public string Key = "SHA256:serverKey-BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
        public SslPolicyErrors Policy = SslPolicyErrors.RemoteCertificateChainErrors; // self-signed
        public List<string> Features = new List<string> { "directory", "tunnel", "pairing", "clipboard", "sealed" };
        public readonly Dictionary<string, FakeAccount> Accounts = new Dictionary<string, FakeAccount>(StringComparer.Ordinal);
        public readonly List<string> Seen = new List<string>();        // "type" of every frame the server read, in order
        public readonly List<string> Connections = new List<string>(); // "first envelope" per connection
        public bool Unreachable;
        /// <summary>A settings request closes the stream with no answer (item ER, interrupted operations).</summary>
        public bool DropSettingsAnswer;
        /// <summary>Runs once, right after clipboard-info was answered (a value replaced meanwhile).</summary>
        public Action? OnInfoAnswered;
        /// <summary>When 0 or more, an unsolicited notes_changed with this revision precedes the next notes answer.</summary>
        public long PushNotesChangedBeforeAnswer = -1;
        /// <summary>Every <c>notes_list</c> frame received by the server, in order (for asserting item FW <c>full</c>/<c>since</c>).</summary>
        public readonly List<ExchangeFrame> NotesListRequests = new List<ExchangeFrame>();
        /// <summary>Optional override for <c>notes_list</c> answers (e.g. stalled <c>more: true</c> pages).</summary>
        public Func<ExchangeFrame, ExchangeMembers?>? OverrideNotesList;
        /// <summary>When &gt; 0, drops the stream on the Nth <c>notes_list</c> request without answering (mid-listing disconnect).</summary>
        public int DropNotesListOnCall;
        /// <summary>Advertised <c>publicEndpoint</c> in <c>welcome</c> and <c>enrolled</c>.</summary>
        public string PublicEndpoint = "exchange.example.net:22022";
        /// <summary>UTC clock used for SAS rate-limit windows.</summary>
        public Func<DateTime> UtcClock = () => DateTime.UtcNow;
        private readonly ConcurrentDictionary<string, ActiveStream> _activeStreams = new ConcurrentDictionary<string, ActiveStream>(StringComparer.Ordinal);
        private int _tokenCounter;
        private int _pairingCodeCounter;

        private string IssuePairingCode(FakeAccount account)
        {
            const string crockford = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
            int n = Interlocked.Increment(ref _pairingCodeCounter);
            char[] chars = new char[ExchangeCircleLink.PairingCodeLength];
            int v = n;
            for (int i = chars.Length - 1; i >= 0; i--)
            {
                chars[i] = crockford[v % crockford.Length];
                v /= crockford.Length;
            }
            string code = new string(chars);
            lock (_gate) account.PairingCodes.Add(code);
            return code;
        }
        private int _clipCounter;
        private int _circleBoxCounter;
        private readonly object _gate = new object();

        private sealed class ActiveStream
        {
            public readonly DuplexEnd Stream;
            public readonly SemaphoreSlim WriteGate = new SemaphoreSlim(1, 1);

            public ActiveStream(DuplexEnd stream) { Stream = stream; }

            public async Task SendAsync(ExchangeMembers frame)
            {
                await WriteGate.WaitAsync().ConfigureAwait(false);
                try { await Write(Stream, frame).ConfigureAwait(false); }
                finally { WriteGate.Release(); }
            }
        }

        public FakeExchangeServer EnableCircle()
        {
            if (!Features.Contains(ExchangeWire.FeatureCircle))
                Features.Add(ExchangeWire.FeatureCircle);
            return this;
        }

        public Task PushCircleBoxArrivedAsync(FakeAccount account, string deviceId)
        {
            int count;
            lock (_gate) count = account.CircleBoxes.Count(b => b.PendingRecipients.Contains(deviceId));
            return _activeStreams.TryGetValue(deviceId, out ActiveStream? stream)
                ? stream.SendAsync(new ExchangeMembers("circle-box-arrived").Add("count", count))
                : Task.CompletedTask;
        }

        public FakeAccount AddAccount(string login, string password = "Passw0rdTest", string kind = "member")
        {
            var a = new FakeAccount { Login = login, Password = password, Kind = kind };
            Accounts[login] = a;
            return a;
        }

        public FakeDevice AddDevice(FakeAccount account, string id, string name, bool capable = true, bool withKey = true)
        {
            var d = new FakeDevice { DeviceId = id, Name = name, Capable = capable };
            if (withKey)
            {
                d.Key = ExchangeDeviceKey.Generate();
                d.Kem = d.Key.PublicKemBase64Url;
            }
            d.Token = "fake-token-" + (++_tokenCounter);
            account.Devices.Add(d);
            return d;
        }

        public Task<ExchangeConnection> ConnectAsync(string host, int port, ExchangePin pin, bool decideTrustOnly, CancellationToken ct)
        {
            if (Unreachable) throw new ExchangeFailure(ExchangeCodes.Unreachable);
            ExchangeTrustResult trust = ExchangeTrust.Evaluate(pin, Leaf, Key, Policy);
            if (!decideTrustOnly && !trust.Accepts)
                throw new ExchangeFailure(trust.Kind == ExchangeTrustKind.Changed ? ExchangeCodes.CertificateChanged : ExchangeCodes.CertificateUntrusted) { Trust = trust };

            DuplexEnd.Pair(out DuplexEnd client, out DuplexEnd server);
            if (!decideTrustOnly) Task.Run(() => Serve(server));
            else server.Close2();
            var conn = new ExchangeConnection(client, () => { client.Close2(); server.Close2(); }, trust, ct, idleMs: 0);
            return Task.FromResult(conn);
        }

        private async Task Serve(DuplexEnd s)
        {
            string first = "";
            string registeredDeviceId = "";
            var active = new ActiveStream(s);
            try
            {
                ExchangeFrame? hello = await ExchangeWire.ReadFrameAsync(s, false, CancellationToken.None).ConfigureAwait(false);
                if (hello == null) return;
                Note(hello.Type);
                first = hello.Type;
                FakeAccount? account = null;
                FakeDevice? device = null;

                if (hello.Type == "enroll")
                {
                    if (!Accounts.TryGetValue(hello.Str("login"), out account)
                        || hello.Has("password") == hello.Has("pairingCode")
                        || (hello.Has("pairingCode")
                            ? !account.PairingCodes.Remove(hello.Str("pairingCode"))
                            : account.Password != hello.Str("password")))
                    {
                        await active.SendAsync(new ExchangeMembers("refused").Add("reason", "bad-credentials")); return;
                    }
                    string id = hello.Str("deviceId");
                    device = account.Devices.FirstOrDefault(d => d.DeviceId == id);
                    ExchangeFrame? key = hello.Obj("e2eKey");
                    string kem = key?.Str("kem") ?? "";
                    if (device != null && device.Kem.Length > 0 && kem != device.Kem)
                    {
                        await active.SendAsync(new ExchangeMembers("refused").Add("reason", "id-collision")); return;
                    }
                    if (device == null) { device = new FakeDevice { DeviceId = id }; account.Devices.Add(device); }
                    device.Name = hello.Str("deviceName");
                    device.Kem = kem;
                    IReadOnlyList<string> caps = hello.Strings("capabilities");
                    device.Capabilities = caps.ToList();
                    device.Capable = caps.Contains("e2e-v1");
                    device.CircleCapable = caps.Contains(ExchangeWire.CapabilityCircle);
                    device.Roles = hello.Strings("roles").ToList();
                    string circleJson = hello.JsonOf("circle");
                    if (circleJson.Length > 0 && ExchangeCircleRecord.TryParse(circleJson, out ExchangeCircleRecord? rec))
                        device.Circle = rec;
                    device.Token = "fake-token-" + (++_tokenCounter);
                    registeredDeviceId = device.DeviceId;
                    _activeStreams[registeredDeviceId] = active;
                    await active.SendAsync(WelcomeFrame("enrolled", account).Add("deviceToken", device.Token)); // order: type first
                }
                else if (hello.Type == "hello")
                {
                    string id = hello.Str("deviceId");
                    account = Accounts.Values.FirstOrDefault(a => a.Devices.Any(d => d.DeviceId == id));
                    device = account?.Devices.First(d => d.DeviceId == id);
                    if (account == null || device == null || device.Token != hello.Str("deviceToken"))
                    {
                        await active.SendAsync(new ExchangeMembers("refused").Add("reason", device != null && device.Token.Length == 0 ? "device-revoked" : "bad-credentials")); return;
                    }
                    registeredDeviceId = device.DeviceId;
                    _activeStreams[registeredDeviceId] = active;
                    await active.SendAsync(WelcomeFrame("welcome", account));
                }
                else return;

                ExchangeFrame? next = await ExchangeWire.ReadFrameAsync(s, true, CancellationToken.None).ConfigureAwait(false);
                if (next == null) return;
                Note(next.Type);
                if (next.Type == "clipboard-put") { await ClipboardPut(s, account!, device!, next); return; }
                if (next.Type == "clipboard-get") { await ClipboardGet(s, account!, next); return; }

                // the control stream
                while (next != null)
                {
                    switch (next.Type)
                    {
                        case "list":
                            await active.SendAsync(Directory(account!)); break;
                        case "pairing-request":
                            if (account!.Kind == ExchangeAccountEntry.KindGuest)
                            {
                                await active.SendAsync(new ExchangeMembers("refused").Add("reason", "not-permitted"));
                            }
                            else
                            {
                                string issued = IssuePairingCode(account);
                                string exp = DateTime.UtcNow.AddMinutes(10).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
                                await active.SendAsync(new ExchangeMembers("pairing-code").Add("code", issued).Add("expiresAt", exp));
                            }
                            break;
                        case "clipboard-info":
                            ExchangeMembers info = Info(account!);
                            Interlocked.Exchange(ref OnInfoAnswered, null)?.Invoke(); // the value may change right after the header was made
                            await active.SendAsync(info);
                            break;
                        case "revoke":
                            string revokeId = next.Str("deviceId");
                            FakeDevice? gone = account!.Devices.FirstOrDefault(d => d.DeviceId == revokeId);
                            if (gone != null) { gone.Token = ""; account.Devices.Remove(gone); }
                            if (_activeStreams.TryRemove(revokeId, out ActiveStream? victim)) victim.Stream.Close2();
                            break;
                        case "notes_list":
                            lock (_gate) NotesListRequests.Add(next);
                            if (DropNotesListOnCall > 0 && Interlocked.Decrement(ref DropNotesListOnCall) == 0) return;
                            long listPush = Interlocked.Exchange(ref PushNotesChangedBeforeAnswer, -1);
                            if (listPush >= 0) await active.SendAsync(new ExchangeMembers("notes_changed").Add("notesRevision", listPush));
                            ExchangeMembers listReply = OverrideNotesList?.Invoke(next) ?? NotesChanges(account!, next);
                            await active.SendAsync(listReply);
                            break;
                        case "notes_put":
                            long push = Interlocked.Exchange(ref PushNotesChangedBeforeAnswer, -1);
                            if (push >= 0) await active.SendAsync(new ExchangeMembers("notes_changed").Add("notesRevision", push));
                            await active.SendAsync(NotesPut(account!, device!, next));
                            break;
                        case "keepalive":
                            await active.SendAsync(new ExchangeMembers("keepalive")); break;
                        case "settings_save_standard":
                        case "settings_get_standard":
                            if (DropSettingsAnswer) return; // the stream closes after the request, before its answer
                            await active.SendAsync(Standard(account!, next)); break;
                        case "password-change":
                            await active.SendAsync(HandlePasswordChange(account!, device!, next)); break;
                        case "circle-record-put":
                            await active.SendAsync(HandleCircleRecordPut(account!, device!, next)); break;
                        case "circle-join-request":
                            await active.SendAsync(await HandleCircleRelayAsync(account!, device!, next, "linkId", "proof")); break;
                        case "circle-sas-start":
                            await active.SendAsync(await HandleCircleSasStartAsync(account!, device!, next)); break;
                        case "circle-sas-accept":
                            await active.SendAsync(await HandleCircleRelayAsync(account!, device!, next, "sessionId", "nonce")); break;
                        case "circle-sas-reveal":
                            await active.SendAsync(await HandleCircleRelayAsync(account!, device!, next, "sessionId", "nonce")); break;
                        case "circle-sas-abort":
                            await active.SendAsync(await HandleCircleAbortAsync(account!, device!, next)); break;
                        case "circle-box-put":
                            await active.SendAsync(await HandleCircleBoxPutAsync(account!, device!, next)); break;
                        case "circle-box-list":
                            await active.SendAsync(HandleCircleBoxList(account!, device!, next)); break;
                        case "circle-box-ack":
                            await active.SendAsync(HandleCircleBoxAck(account!, device!, next)); break;
                        default:
                            return; // a known envelope that is invalid on a control stream closes it (the real server)
                    }
                    next = await ExchangeWire.ReadFrameAsync(s, true, CancellationToken.None).ConfigureAwait(false);
                    if (next != null) Note(next.Type);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is ExchangeProtocolException || ex is ObjectDisposedException) { }
            finally
            {
                if (registeredDeviceId.Length > 0 && _activeStreams.TryGetValue(registeredDeviceId, out ActiveStream? current) && ReferenceEquals(current, active))
                    _activeStreams.TryRemove(registeredDeviceId, out _);
                lock (_gate) Connections.Add(first);
                s.Close2();
            }
        }

        private void Note(string type) { lock (_gate) Seen.Add(type); }

        private ExchangeMembers WelcomeFrame(string type, FakeAccount account)
        {
            var m = new ExchangeMembers(type)
                .Add("account", account.Login).Add("accountKind", account.Kind)
                .Add("publicEndpoint", PublicEndpoint).Add("keepaliveSeconds", 30)
                .Add("features", Features.ToArray()).Add("serverVersion", "fake");
            if (Features.Contains(ExchangeWire.FeatureCircle))
                m.Add("circleBoxesPerAccount", account.CircleBoxesPerAccount)
                 .Add("circleBytesPerAccount", account.CircleBytesPerAccount);
            return m;
        }

        private ExchangeMembers Directory(FakeAccount account)
        {
            var devices = new List<object>();
            foreach (FakeDevice d in account.Devices)
            {
                var rec = new ExchangeMembers.Plain().Add("deviceId", d.DeviceId).Add("deviceName", d.Name);
                rec.Add("roles", d.Roles.Cast<object>().ToArray());
                if (d.Capabilities.Count > 0)
                    rec.Add("capabilities", d.Capabilities.Cast<object>().ToArray());
                else if (d.Capable)
                    rec.Add("capabilities", d.CircleCapable
                        ? new object[] { "e2e-v1", ExchangeWire.CapabilityCircle }
                        : new object[] { "e2e-v1" });
                if (d.Kem.Length > 0) rec.Add("e2eKey", new ExchangeMembers.Plain().Add("v", 1).Add("kem", d.Kem));
                if (d.Circle != null) rec.Add("circle", new ExchangeRawJson(d.Circle.ToJson()));
                rec.Add("updatedAt", d.UpdatedAtUtc.ToString("yyyy-MM-ddTHH:mm:ssZ"));
                devices.Add(rec);
            }
            return new ExchangeMembers("directory").Add("revision", 5).Add("devices", devices);
        }

        private ExchangeMembers HandlePasswordChange(FakeAccount account, FakeDevice caller, ExchangeFrame frame)
        {
            if (account.Password != frame.Str("oldPassword"))
                return new ExchangeMembers("refused").Add("reason", "bad-credentials");
            string newPassword = frame.Str("newPassword");
            if (newPassword.Length == 0)
                return new ExchangeMembers("refused").Add("reason", "invalid-payload");

            bool keepDevices = frame.Bool("keepDevices");
            account.Password = newPassword;
            account.PairingCodes.Clear();
            caller.Token = "fake-token-" + (++_tokenCounter);
            if (!keepDevices)
            {
                foreach (FakeDevice other in account.Devices.Where(d => d.DeviceId != caller.DeviceId))
                {
                    other.Token = "";
                    if (_activeStreams.TryRemove(other.DeviceId, out ActiveStream? victim))
                        victim.Stream.Close2();
                }
            }
            return new ExchangeMembers("password-changed").Add("deviceToken", caller.Token);
        }

        private ExchangeMembers HandleCircleRecordPut(FakeAccount account, FakeDevice device, ExchangeFrame frame)
        {
            if (!Features.Contains(ExchangeWire.FeatureCircle))
                return new ExchangeMembers("refused").Add("reason", "unavailable");
            if (account.Kind == "guest")
                return new ExchangeMembers("refused").Add("reason", "not-permitted");
            string circleJson = frame.JsonOf("circle");
            if (circleJson.Length == 0)
            {
                device.Circle = null;
            }
            else if (ExchangeCircleRecord.TryParse(circleJson, out ExchangeCircleRecord? rec))
            {
                device.Circle = rec;
            }
            else
            {
                return new ExchangeMembers("refused").Add("reason", "invalid-payload");
            }
            return new ExchangeMembers("circle-ok");
        }

        private async Task<ExchangeMembers> HandleCircleRelayAsync(FakeAccount account, FakeDevice sender,
            ExchangeFrame frame, string refField, string payloadField)
        {
            if (!Features.Contains(ExchangeWire.FeatureCircle))
                return new ExchangeMembers("refused").Add("reason", "unavailable");
            if (account.Kind == "guest")
                return new ExchangeMembers("refused").Add("reason", "not-permitted");
            string toId = frame.Str("toDeviceId");
            FakeDevice? target = account.Devices.FirstOrDefault(d => d.DeviceId == toId);
            if (target == null) return new ExchangeMembers("refused").Add("reason", "unavailable");
            if (!target.CircleCapable && !target.Capabilities.Contains(ExchangeWire.CapabilityCircle))
                return new ExchangeMembers("refused").Add("reason", "no-receiver");
            if (!_activeStreams.TryGetValue(toId, out ActiveStream? targetStream))
                return new ExchangeMembers("refused").Add("reason", "unavailable");
            await targetStream.SendAsync(new ExchangeMembers(frame.Type)
                .Add("fromDeviceId", sender.DeviceId)
                .Add(refField, frame.Str(refField))
                .Add(payloadField, frame.Str(payloadField))).ConfigureAwait(false);
            return new ExchangeMembers("circle-ok");
        }

        private async Task<ExchangeMembers> HandleCircleSasStartAsync(FakeAccount account, FakeDevice sender, ExchangeFrame frame)
        {
            if (!Features.Contains(ExchangeWire.FeatureCircle))
                return new ExchangeMembers("refused").Add("reason", "unavailable");
            if (account.Kind == "guest")
                return new ExchangeMembers("refused").Add("reason", "not-permitted");
            DateTime now = UtcClock();
            lock (_gate)
            {
                account.SasStartAccountTimes.RemoveAll(t => (now - t).TotalSeconds >= 600);
                if (!account.SasStartDeviceTimes.TryGetValue(sender.DeviceId, out List<DateTime>? perDevice))
                {
                    perDevice = new List<DateTime>();
                    account.SasStartDeviceTimes[sender.DeviceId] = perDevice;
                }
                perDevice.RemoveAll(t => (now - t).TotalSeconds >= 600);
                if (account.SasStartAccountTimes.Count >= 5 || perDevice.Count >= 5)
                    return new ExchangeMembers("refused").Add("reason", "rate-limited");
                account.SasStartAccountTimes.Add(now);
                perDevice.Add(now);
            }
            return await HandleCircleRelayAsync(account, sender, frame, "sessionId", "commit").ConfigureAwait(false);
        }

        private async Task<ExchangeMembers> HandleCircleAbortAsync(FakeAccount account, FakeDevice sender, ExchangeFrame frame)
        {
            if (!Features.Contains(ExchangeWire.FeatureCircle))
                return new ExchangeMembers("refused").Add("reason", "unavailable");
            if (account.Kind == "guest")
                return new ExchangeMembers("refused").Add("reason", "not-permitted");
            string toId = frame.Str("toDeviceId");
            if (_activeStreams.TryGetValue(toId, out ActiveStream? targetStream))
            {
                await targetStream.SendAsync(new ExchangeMembers("circle-sas-abort")
                    .Add("fromDeviceId", sender.DeviceId)
                    .Add("sessionId", frame.Str("sessionId"))
                    .Add("reason", frame.Str("reason"))).ConfigureAwait(false);
            }
            return new ExchangeMembers("circle-ok");
        }

        private async Task<ExchangeMembers> HandleCircleBoxPutAsync(FakeAccount account, FakeDevice sender, ExchangeFrame frame)
        {
            if (!Features.Contains(ExchangeWire.FeatureCircle))
                return new ExchangeMembers("refused").Add("reason", "unavailable");
            if (account.Kind == "guest")
                return new ExchangeMembers("refused").Add("reason", "not-permitted");

            string boxId = frame.Str("boxId");
            string kind = frame.Str("kind");
            string contextRef = frame.Str("contextRef");
            string boxJson = frame.JsonOf("box");
            IReadOnlyList<string> targets = frame.Strings("toDeviceIds");
            if (boxId.Length == 0 || contextRef.Length == 0 || boxJson.Length == 0 || targets.Count == 0)
                return new ExchangeMembers("refused").Add("reason", "invalid-payload");
            int boxBytes = Encoding.UTF8.GetByteCount(boxJson);
            if (boxBytes > ExchangeCircle.MaxWireBoxJsonBytes)
                return new ExchangeMembers("refused").Add("reason", "limit-reached");
            if (kind == ExchangeWire.CircleBoxKindJoin && targets.Count != 1)
                return new ExchangeMembers("refused").Add("reason", "invalid-payload");
            if (kind == ExchangeWire.CircleBoxKindSecret && (targets.Count > ExchangeCircle.MaxRecipients || frame.Long("epoch") < 1))
                return new ExchangeMembers("refused").Add("reason", "invalid-payload");

            foreach (string targetId in targets)
            {
                FakeDevice? target = account.Devices.FirstOrDefault(d => d.DeviceId == targetId);
                if (target == null) return new ExchangeMembers("refused").Add("reason", "unavailable");
                if (!target.CircleCapable && !target.Capabilities.Contains(ExchangeWire.CapabilityCircle))
                    return new ExchangeMembers("refused").Add("reason", "no-receiver");
            }

            string storedAt;
            lock (_gate)
            {
                FakeCircleBox? existing = account.CircleBoxes.FirstOrDefault(b => b.BoxId == boxId);
                if (existing != null)
                {
                    if (existing.SourceDeviceId != sender.DeviceId || existing.Kind != kind)
                        return new ExchangeMembers("refused").Add("reason", "duplicate");
                    return new ExchangeMembers("circle-ok").Add("boxId", boxId).Add("storedAt", existing.StoredAt);
                }
                long currentBytes = account.CircleBoxes.Sum(b => (long)Encoding.UTF8.GetByteCount(b.BoxJson));
                if (account.CircleBoxesPerAccount == 0 || account.CircleBoxes.Count >= account.CircleBoxesPerAccount
                    || account.CircleBytesPerAccount == 0 || currentBytes + boxBytes > account.CircleBytesPerAccount)
                    return new ExchangeMembers("refused").Add("reason", "limit-reached");

                storedAt = new DateTime(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc).AddSeconds(++_circleBoxCounter).ToString("yyyy-MM-ddTHH:mm:ssZ");
                var box = new FakeCircleBox
                {
                    BoxId = boxId,
                    Kind = kind,
                    ContextRef = contextRef,
                    Epoch = kind == ExchangeWire.CircleBoxKindSecret ? (uint)frame.Long("epoch") : 0U,
                    StoredAt = storedAt,
                    SourceDeviceId = sender.DeviceId,
                    BoxJson = boxJson,
                };
                foreach (string targetId in targets) box.PendingRecipients.Add(targetId);
                account.CircleBoxes.Add(box);
            }

            foreach (string targetId in targets)
                await PushCircleBoxArrivedAsync(account, targetId).ConfigureAwait(false);

            return new ExchangeMembers("circle-ok").Add("boxId", boxId).Add("storedAt", storedAt);
        }

        private ExchangeMembers HandleCircleBoxList(FakeAccount account, FakeDevice caller, ExchangeFrame frame)
        {
            if (!Features.Contains(ExchangeWire.FeatureCircle))
                return new ExchangeMembers("refused").Add("reason", "unavailable");
            if (account.Kind == "guest")
                return new ExchangeMembers("refused").Add("reason", "not-permitted");
            long since = frame.Long("since");
            if (since < 0) return new ExchangeMembers("refused").Add("reason", "invalid-payload");

            List<FakeCircleBox> mine;
            lock (_gate)
                mine = account.CircleBoxes.Where(b => b.PendingRecipients.Contains(caller.DeviceId)).ToList();

            var records = new List<object>();
            int limit = Math.Max(1, account.CircleBoxPageSize);
            int idx = (int)Math.Min(since, mine.Count);
            for (; idx < mine.Count && records.Count < limit; idx++)
            {
                FakeCircleBox b = mine[idx];
                var item = new ExchangeMembers.Plain()
                    .Add("boxId", b.BoxId)
                    .Add("kind", b.Kind)
                    .Add("contextRef", b.ContextRef);
                if (b.Kind == ExchangeWire.CircleBoxKindSecret) item.Add("epoch", (long)b.Epoch);
                item.Add("storedAt", b.StoredAt)
                    .Add("sourceDeviceId", b.SourceDeviceId)
                    .Add("box", new ExchangeRawJson(b.BoxJson));
                records.Add(item);
                if (records.Count > 1 && BodyByteCount(new ExchangeMembers("circle-box-queue").Add("records", records).Add("more", idx + 1 < mine.Count)) > ExchangeWire.MaxFramePostAuth)
                {
                    records.RemoveAt(records.Count - 1);
                    break;
                }
            }
            bool more = idx < mine.Count;
            return new ExchangeMembers("circle-box-queue").Add("records", records).Add("more", more);
        }

        private ExchangeMembers HandleCircleBoxAck(FakeAccount account, FakeDevice caller, ExchangeFrame frame)
        {
            if (!Features.Contains(ExchangeWire.FeatureCircle))
                return new ExchangeMembers("refused").Add("reason", "unavailable");
            if (account.Kind == "guest")
                return new ExchangeMembers("refused").Add("reason", "not-permitted");
            string boxId = frame.Str("boxId");
            lock (_gate)
            {
                FakeCircleBox? box = account.CircleBoxes.FirstOrDefault(b => b.BoxId == boxId);
                if (box != null)
                {
                    box.PendingRecipients.Remove(caller.DeviceId);
                    if (box.PendingRecipients.Count == 0) account.CircleBoxes.Remove(box);
                }
            }
            return new ExchangeMembers("circle-ok").Add("boxId", boxId);
        }

        /// <summary>
        /// The two settings frames as item EO orders the checks: a guest, then <c>appId</c>, then <c>formatVersion</c>,
        /// then the payload's shape, then (a get) whether a standard is stored. The server never reads inside it.
        /// </summary>
        private ExchangeMembers Standard(FakeAccount account, ExchangeFrame request)
        {
            ExchangeMembers Refused(string reason) => new ExchangeMembers("refused").Add("reason", reason).Add("message", "scripted");
            if (account.Kind == "guest") return Refused("not-permitted");
            if (request.Str("appId") != "cyrflip") return Refused("app-id-mismatch");
            if (request.Type == "settings_get_standard")
            {
                if (account.StandardPayload == null) return Refused("not-found");
                return new ExchangeMembers("settings_standard_payload").Add("appId", "cyrflip").Add("formatVersion", 1)
                    .Add("settingsPayload", account.StandardPayload).Add("updatedAt", account.StandardUpdatedAt);
            }
            if (request.Long("formatVersion") != 1) return Refused("version-incompatible");
            string payload = request.Str("settingsPayload");
            Dictionary<string, object>? root = null;
            try { root = new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(payload) as Dictionary<string, object>; }
            catch (ArgumentException) { }
            if (root == null || Encoding.UTF8.GetByteCount(payload) > 65536 || !(root.TryGetValue("version", out object? v) && v is int n && n == 1)
                || !(root.TryGetValue("groups", out object? g) && g is Dictionary<string, object>))
                return Refused("invalid-payload");
            account.StandardPayload = payload;
            account.StandardVersion++;
            account.StandardUpdatedAt = "2026-11-12T10:00:0" + (account.StandardVersion % 10) + "Z";
            return new ExchangeMembers("settings_saved").Add("appId", "cyrflip").Add("version", account.StandardVersion).Add("updatedAt", account.StandardUpdatedAt);
        }

        private static ExchangeMembers.Plain RecordMembers(ExchangeNoteRecord r)
        {
            var m = new ExchangeMembers.Plain().Add("noteId", r.NoteId).Add("revision", r.Revision).Add("storedAt", r.StoredAt)
                .Add("sourceDeviceId", r.SourceDeviceId);
            if (r.Deleted) m.Add("deleted", true);
            if (r.BoxJson.Length > 0) m.Add("sealed", new ExchangeRawJson(r.BoxJson));
            return m;
        }

        /// <summary>
        /// notes_list (items FI and FW): when <c>full: true</c> is sent, the horizon test is skipped and records above
        /// <c>since</c> are returned with <c>full: true</c>; otherwise <c>since &lt; notesHorizon</c> starts a <c>full</c>
        /// listing from the lowest record of the store. Paging respects both <see cref="FakeAccount.NotesPageSize"/> and
        /// the 262144-byte frame limit.
        /// </summary>
        private static ExchangeMembers NotesChanges(FakeAccount account, ExchangeFrame request)
        {
            if (account.Kind == "guest") return new ExchangeMembers("refused").Add("reason", "not-permitted");
            long since = request.Long("since");
            if (since < 0) return new ExchangeMembers("refused").Add("reason", "invalid-payload");
            bool continueFull = request.Bool("full");
            bool full = continueFull || since < account.NotesHorizon;
            List<ExchangeNoteRecord> candidates = (full && !continueFull
                ? account.Notes
                : account.Notes.Where(r => r.Revision > since))
                .OrderBy(r => r.Revision).ToList();

            var page = new List<object>();
            int limit = Math.Max(1, account.NotesPageSize);
            for (int i = 0; i < candidates.Count && page.Count < limit; i++)
            {
                page.Add(RecordMembers(candidates[i]));
                if (page.Count > 1)
                {
                    bool moreIfTake = i + 1 < candidates.Count;
                    var probe = new ExchangeMembers("notes_changes")
                        .Add("notesRevision", account.NotesRevision).Add("notesHorizon", account.NotesHorizon)
                        .Add("records", page).Add("more", moreIfTake).Add("full", full);
                    if (BodyByteCount(probe) > account.MaxNotesChangesFrameBytes)
                    {
                        page.RemoveAt(page.Count - 1);
                        break;
                    }
                }
            }
            bool more = page.Count < candidates.Count;
            return new ExchangeMembers("notes_changes").Add("notesRevision", account.NotesRevision).Add("notesHorizon", account.NotesHorizon)
                .Add("records", page).Add("more", more).Add("full", full);
        }

        /// <summary>
        /// notes_put (items FI, FJ, FL, FX, FZ), the checks in the contract's order: guest, members, conflict, then
        /// limits (count, byte limit, delivery bound).
        /// </summary>
        private ExchangeMembers NotesPut(FakeAccount account, FakeDevice device, ExchangeFrame put)
        {
            ExchangeMembers Refused(string reason) => new ExchangeMembers("refused").Add("reason", reason);
            if (account.Kind == "guest") return Refused("not-permitted");
            string noteId = put.Str("noteId");
            long baseRevision = put.Long("baseRevision");
            bool deleted = put.Bool("deleted");
            string box = put.JsonOf("sealed");
            if (!ExchangeNotes.TryParseNoteId(noteId, out _) || baseRevision < 0 || (!deleted && box.Length == 0) || (deleted && box.Length > 0))
                return Refused("invalid-payload");
            ExchangeNoteRecord? stored = account.Notes.FirstOrDefault(r => r.NoteId == noteId);
            bool accepted = stored == null ? baseRevision == 0 : stored.Revision == baseRevision;
            if (!accepted)
            {
                ExchangeMembers conflict = Refused("note-conflict");
                if (stored != null) conflict.Add("current", RecordMembers(stored));
                return conflict;
            }
            if (stored == null && account.Notes.Count >= account.NotesCount) return Refused("limit-reached");
            long newBytes = deleted ? 0 : Encoding.UTF8.GetByteCount(box);
            long oldBytes = stored != null && !stored.Deleted ? Encoding.UTF8.GetByteCount(stored.BoxJson) : 0;
            if (!deleted && newBytes > oldBytes && account.LiveNotesBytes() - oldBytes + newBytes > account.NotesBytes)
                return Refused("limit-reached");

            long revision = account.NotesRevision + 1;
            var record = new ExchangeNoteRecord
            {
                NoteId = noteId, Revision = revision, SourceDeviceId = device.DeviceId, Deleted = deleted, BoxJson = deleted ? "" : box,
                StoredAt = new DateTime(2026, 11, 15, 10, 0, 0, DateTimeKind.Utc).AddSeconds(revision).ToString("yyyy-MM-ddTHH:mm:ssZ"),
            };
            if (!deleted)
            {
                var alone = new ExchangeMembers("notes_changes")
                    .Add("notesRevision", revision).Add("notesHorizon", account.NotesHorizon)
                    .Add("records", new object[] { RecordMembers(record) }).Add("more", false).Add("full", false);
                if (BodyByteCount(alone) > account.MaxNotesChangesFrameBytes) return Refused("capacity");
            }
            if (stored != null) account.Notes.Remove(stored);
            account.NotesRevision = revision;
            account.Notes.Add(record);
            return new ExchangeMembers("notes_stored").Add("noteId", noteId).Add("revision", revision).Add("storedAt", record.StoredAt);
        }

        /// <summary>UTF-8 JSON body byte count matching <see cref="ExchangeWire.Encode"/> without throwing above 262144 bytes.</summary>
        internal static int BodyByteCount(ExchangeMembers members)
        {
            var body = new StringBuilder(256);
            body.Append("{\"schemaVersion\":").Append(ExchangeWire.SchemaVersion.ToString(CultureInfo.InvariantCulture));
            foreach (KeyValuePair<string, object?> member in members.Items)
            {
                body.Append(',');
                ExchangeJson.WriteString(body, member.Key);
                body.Append(':');
                ExchangeJson.WriteValue(body, member.Value);
            }
            body.Append('}');
            return Encoding.UTF8.GetByteCount(body.ToString());
        }

        private ExchangeMembers Info(FakeAccount account)
        {
            var m = new ExchangeMembers("clipboard-state");
            if (account.Kind == "member" && account.SlotBytes != null) m.Add("value", ValueMembers(account));
            return m;
        }

        private static ExchangeMembers.Plain ValueMembers(FakeAccount a)
        {
            var v = new ExchangeMembers.Plain()
                .Add("clipId", a.SlotClipId).Add("size", (long)a.SlotBytes!.Length).Add("sha256", a.ShaOverride ?? Sha(a.SlotBytes))
                .Add("storedAt", a.SlotStoredAt).Add("sourceDeviceId", a.SlotSourceDeviceId).Add("sourceDeviceName", a.SlotSourceDeviceName)
                .Add("kind", a.SlotKind);
            if (a.SlotBox.Length > 0) v.Add("sealed", new ExchangeRawJson(a.SlotBox));
            return v;
        }

        private async Task ClipboardPut(DuplexEnd s, FakeAccount account, FakeDevice device, ExchangeFrame put)
        {
            if (account.Kind == "guest") { await Write(s, new ExchangeMembers("refused").Add("reason", "not-permitted")); return; }
            long size = put.Long("size");
            if (size < 1 || size > account.ClipboardBytes) { await Write(s, new ExchangeMembers("refused").Add("reason", "limit-reached")); return; }
            // a sealed put carries the kind "sealed" and a box, and nothing in clear (item DN)
            if (put.Str("kind") != "sealed" || put.Has("mimeType") || put.Has("name") || put.Obj("sealed") == null) return;
            await Write(s, new ExchangeMembers("clipboard-ready"));
            var data = new byte[size];
            int have = 0;
            while (have < size)
            {
                int n = await s.ReadAsync(data, have, (int)size - have).ConfigureAwait(false);
                if (n == 0) return; // a short put is dropped, the value stays (item BX)
                have += n;
            }
            account.SlotBytes = data;
            account.SlotBox = put.JsonOf("sealed");
            account.SlotKind = "sealed";
            account.SlotClipId = "clip" + (++_clipCounter);
            account.SlotSourceDeviceId = device.DeviceId;
            account.SlotSourceDeviceName = device.Name;
            account.SlotStoredAt = "2026-10-07T12:00:0" + (_clipCounter % 10) + "Z";
            await Write(s, new ExchangeMembers("clipboard-stored").Add("clipId", account.SlotClipId).Add("sha256", Sha(data)).Add("storedAt", account.SlotStoredAt));
        }

        private async Task ClipboardGet(DuplexEnd s, FakeAccount account, ExchangeFrame get)
        {
            if (account.Kind == "guest") { await Write(s, new ExchangeMembers("refused").Add("reason", "not-permitted")); return; }
            if (account.SlotBytes == null) { await Write(s, new ExchangeMembers("clipboard-empty")); return; }
            string want = get.Str("clipId");
            if (want.Length > 0 && want != account.SlotClipId) { await Write(s, new ExchangeMembers("refused").Add("reason", "unavailable")); return; }
            byte[] bytes = account.SlotBytes;
            var header = new ExchangeMembers("clipboard-value")
                .Add("clipId", account.SlotClipId).Add("size", (long)bytes.Length).Add("sha256", account.ShaOverride ?? Sha(bytes))
                .Add("storedAt", account.SlotStoredAt).Add("sourceDeviceId", account.SlotSourceDeviceId).Add("sourceDeviceName", account.SlotSourceDeviceName)
                .Add("kind", account.SlotKind);
            if (account.SlotBox.Length > 0) header.Add("sealed", new ExchangeRawJson(account.SlotBox));
            await Write(s, header);
            await s.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
        }

        private static Task Write(Stream s, ExchangeMembers m) => ExchangeWire.WriteFrameAsync(s, m, CancellationToken.None);

        internal static string Sha(byte[] data)
        {
            using (SHA256 sha = SHA256.Create())
            {
                var sb = new StringBuilder();
                foreach (byte b in sha.ComputeHash(data)) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }
    }
}
