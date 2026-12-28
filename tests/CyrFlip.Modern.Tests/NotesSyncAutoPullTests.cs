using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Security;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace CyrFlip.Tests
{
    public sealed class NotesSyncAutoPullTests : IDisposable
    {
        private readonly string _dir;
        private readonly MemorySecretStore _secrets = new MemorySecretStore();

        public NotesSyncAutoPullTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "cyrflip-notes-autopull-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            ExchangeSecrets.Use(_secrets);
        }

        public void Dispose()
        {
            ExchangeSecrets.Use(null);
            try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        }

        [Fact]
        public void TryReadNotesChangedValidatesTypeAndPositiveIntegerRevision()
        {
            Assert.True(ExchangeCommandListener.TryReadNotesChanged(
                DecodeJson("{\"schemaVersion\":2,\"type\":\"notes_changed\",\"notesRevision\":10}"), out long rev));
            Assert.Equal(10, rev);

            Assert.False(ExchangeCommandListener.TryReadNotesChanged(
                DecodeJson("{\"schemaVersion\":2,\"type\":\"notes_changed\",\"notesRevision\":0}"), out _));
            Assert.False(ExchangeCommandListener.TryReadNotesChanged(
                DecodeJson("{\"schemaVersion\":2,\"type\":\"notes_changed\",\"notesRevision\":-3}"), out _));
            Assert.False(ExchangeCommandListener.TryReadNotesChanged(
                DecodeJson("{\"schemaVersion\":2,\"type\":\"notes_changed\",\"notesRevision\":2.5}"), out _));
            Assert.False(ExchangeCommandListener.TryReadNotesChanged(
                DecodeJson("{\"schemaVersion\":2,\"type\":\"notes_changed\"}"), out _));
            Assert.False(ExchangeCommandListener.TryReadNotesChanged(
                DecodeJson("{\"schemaVersion\":2,\"type\":\"directory\",\"notesRevision\":10}"), out _));
        }

        [Fact]
        public void ShouldSyncOnNotificationChecksLiveEntryAndRevision()
        {
            AppConfig config = CreateLiveNotesConfig("entry-a");

            Assert.True(NotesSyncGate.ShouldSyncOnNotification(config, "entry-a", 10, 9, running: false));
            Assert.False(NotesSyncGate.ShouldSyncOnNotification(config, "entry-a", 10, 10, running: false));
            Assert.False(NotesSyncGate.ShouldSyncOnNotification(config, "entry-a", 8, 10, running: false));
            Assert.True(NotesSyncGate.ShouldSyncOnNotification(config, "entry-a", 10, 10, running: true));
            Assert.True(NotesSyncGate.ShouldSyncOnNotification(config, "entry-a", 1, -1, running: false));
            Assert.False(NotesSyncGate.ShouldSyncOnNotification(config, "entry-a", 0, -1, running: false));
            Assert.False(NotesSyncGate.ShouldSyncOnNotification(config, "entry-b", 10, 0, running: false));

            config.QuickNotesSync = false;
            Assert.False(NotesSyncGate.ShouldSyncOnNotification(config, "entry-a", 10, 0, running: false));
            config.QuickNotesSync = true;
            config.EnableQuickNotes = false;
            Assert.False(NotesSyncGate.ShouldSyncOnNotification(config, "entry-a", 10, 0, running: false));
            config.EnableQuickNotes = true;
            config.EnableExchangeClipboard = false;
            Assert.False(NotesSyncGate.ShouldSyncOnNotification(config, "entry-a", 10, 0, running: false));
        }

        [Fact]
        public void ShouldSyncOnReconnectChecksLiveAndMatchingEntry()
        {
            AppConfig config = CreateLiveNotesConfig("entry-a");

            Assert.True(NotesSyncGate.ShouldSyncOnReconnect(config, "entry-a"));
            Assert.False(NotesSyncGate.ShouldSyncOnReconnect(config, "entry-b"));

            config.QuickNotesSync = false;
            Assert.False(NotesSyncGate.ShouldSyncOnReconnect(config, "entry-a"));
        }

        [Fact]
        public void LedgerKnownRevisionMatchesBoundEntryOnly()
        {
            var state = new ExchangeNotesSyncState { EntryId = "entry-a", NotesRevision = 42 };
            var ledger = new ExchangeNotesSyncLedger(Path.Combine(_dir, "sync.json"), state, work => work());

            Assert.Equal(42, ledger.KnownRevision("entry-a"));
            Assert.Equal(-1, ledger.KnownRevision("entry-b"));
            Assert.Equal(-1, ledger.KnownRevision(""));
        }

        [Fact]
        public void RemoteCandidatesIncludesNonCommandEntryOnlyWhileNotesSyncIsLive()
        {
            var entry = new ExchangeAccountEntry
            {
                Id = "entry-a",
                Host = "exchange.example.net",
                Port = 22022,
                DeviceId = "device-0123456789abcdef",
                DeviceKem = "BAAA",
                CommandCapable = false,
            };
            var config = new AppConfig
            {
                EnableExchangeClipboard = true,
                EnableQuickNotes = true,
                QuickNotesSync = false,
                QuickNotesSyncEntry = "entry-a",
            };
            config.ExchangeClipboardAccounts.Add(entry);

            Assert.Empty(CyrFlipContext.RemoteCandidates(config));

            config.QuickNotesSync = true;
            Assert.Same(entry, Assert.Single(CyrFlipContext.RemoteCandidates(config)));

            config.EnableQuickNotes = false;
            Assert.Empty(CyrFlipContext.RemoteCandidates(config));
        }

        [Fact]
        public async Task ResidentStreamAcceptsNotesOnlyServerAndRaisesNotesChanged()
        {
            var server = new StubNotesTransport(new[] { "directory", ExchangeWire.FeatureNotes, ExchangeWire.FeatureSealed });
            ExchangeAccountEntry entry = CreateEntry("entry-notes", "token-1");
            var host = new StubHost();
            using var listener = new ExchangeCommandListener(
                new ExchangeClient(server, "1"), host, AppCommandManifest.Shipped,
                new RemoteControlRingFile(Path.Combine(_dir, "ring.dat")));

            var changed = new TaskCompletionSource<(string EntryId, long Revision)>(TaskCreationOptions.RunContinuationsAsynchronously);
            listener.NotesChangedArrived += (id, rev) => changed.TrySetResult((id, rev));

            listener.Update(new[] { entry });
            await WaitUntilAsync(() => listener.States().TryGetValue(entry.Id, out RemoteStreamState s) && s == RemoteStreamState.Online,
                "notes-only resident stream reaches Online");

            await server.PushToLatestAsync(new ExchangeMembers("notes_changed").Add("notesRevision", 10));
            Task completed = await Task.WhenAny(changed.Task, Task.Delay(TimeSpan.FromSeconds(5)));
            Assert.Same(changed.Task, completed);
            (string entryId, long revision) = await changed.Task;
            Assert.Equal(entry.Id, entryId);
            Assert.Equal(10, revision);
        }

        [Fact]
        public async Task ResidentStreamReconnectFiresAfterServerDropButNotAfterLeaseYield()
        {
            var server = new StubNotesTransport(new[] { "directory", ExchangeWire.FeatureNotes, ExchangeWire.FeatureSealed });
            ExchangeAccountEntry entry = CreateEntry("entry-reconnect", "token-2");
            var host = new StubHost();
            using var listener = new ExchangeCommandListener(
                new ExchangeClient(server, "1"), host, AppCommandManifest.Shipped,
                new RemoteControlRingFile(Path.Combine(_dir, "ring.dat")));

            int reconnectCount = 0;
            var reconnected = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            listener.NotesStreamReconnected += id =>
            {
                Interlocked.Increment(ref reconnectCount);
                reconnected.TrySetResult(id);
            };

            listener.Update(new[] { entry });
            await WaitUntilAsync(() => listener.States().TryGetValue(entry.Id, out RemoteStreamState s) && s == RemoteStreamState.Online,
                "initial stream online");
            Assert.Equal(1, server.ConnectionCount);

            // Yielding for an on-demand control lease must not raise NotesStreamReconnected.
            Action release = ExchangeControlLease.Take(entry.Id);
            await WaitUntilAsync(() => listener.States().TryGetValue(entry.Id, out RemoteStreamState s) && s == RemoteStreamState.Yielded,
                "stream yielded for lease");
            release();
            await WaitUntilAsync(() => server.ConnectionCount >= 2 && listener.States().TryGetValue(entry.Id, out RemoteStreamState s) && s == RemoteStreamState.Online,
                "stream online again after lease release");
            Assert.Equal(0, Volatile.Read(ref reconnectCount));

            // An unsolicited server-side disconnect must raise NotesStreamReconnected once the stream recovers.
            server.DropLatest();
            Task completed = await Task.WhenAny(reconnected.Task, Task.Delay(TimeSpan.FromSeconds(8)));
            Assert.Same(reconnected.Task, completed);
            Assert.Equal(entry.Id, await reconnected.Task);
            Assert.Equal(1, Volatile.Read(ref reconnectCount));
        }

        private static AppConfig CreateLiveNotesConfig(string entryId)
        {
            var config = new AppConfig
            {
                EnableQuickNotes = true,
                EnableExchangeClipboard = true,
                QuickNotesSync = true,
                QuickNotesSyncEntry = entryId,
            };
            config.ExchangeClipboardAccounts.Add(new ExchangeAccountEntry
            {
                Id = entryId,
                Host = "exchange.example.net",
                Port = 22022,
                DeviceId = "device-0123456789abcdef",
                DeviceKem = "BAAA",
            });
            return config;
        }

        private ExchangeAccountEntry CreateEntry(string id, string token)
        {
            var entry = new ExchangeAccountEntry
            {
                Id = id,
                Host = "exchange.example.net",
                Port = 22022,
                PinLeaf = StubNotesTransport.Leaf,
                PinKey = StubNotesTransport.Key,
                Login = "alice",
                DeviceId = "device-" + id,
                DeviceKem = "BAAA",
                CommandCapable = false,
            };
            _secrets.Save(id, new ExchangeSecret { Token = token, DevicePrivate = "" });
            return entry;
        }

        private static ExchangeFrame DecodeJson(string json)
            => ExchangeWire.Decode(Encoding.UTF8.GetBytes(json));

        private static async Task WaitUntilAsync(Func<bool> predicate, string reason)
        {
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < TimeSpan.FromSeconds(5))
            {
                if (predicate()) return;
                await Task.Delay(20).ConfigureAwait(false);
            }
            Assert.Fail("Timed out waiting for: " + reason);
        }

        private sealed class MemorySecretStore : IExchangeSecretStore
        {
            private readonly ConcurrentDictionary<string, ExchangeSecret> _items = new ConcurrentDictionary<string, ExchangeSecret>();
            public ExchangeSecret? Load(string entryId) => _items.TryGetValue(entryId, out ExchangeSecret? s)
                ? new ExchangeSecret { Token = s.Token, DevicePrivate = s.DevicePrivate }
                : null;
            public void Save(string entryId, ExchangeSecret secret)
                => _items[entryId] = new ExchangeSecret { Token = secret.Token, DevicePrivate = secret.DevicePrivate };
            public void Delete(string entryId) => _items.TryRemove(entryId, out _);
        }

        private sealed class StubHost : IRemoteCommandHost
        {
            public bool Listening => false;
            public RemoteControlGrant? GrantFor(string entryId, string deviceId) => null;
            public RemoteCommandRun Run(RemoteControlVerdict verdict, RemoteControlRequest request, string controllerName, bool ask)
                => new RemoteCommandRun { Declined = true };
            public void AccountsChanged() { }
            public void DirectoryListed(string entryId, IReadOnlyList<ExchangePeer> controllers) { }
            public void StateChanged() { }
            public void RefusedNotPermitted() { }
        }

        private sealed class StubNotesTransport : IExchangeTransport
        {
            public const string Leaf = "SHA256:stubLeaf-AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
            public const string Key = "SHA256:stubKey-BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";

            private readonly string[] _features;
            private readonly object _gate = new object();
            private StubDuplexEnd? _latestServer;
            private int _connections;

            public StubNotesTransport(string[] features) { _features = features; }

            public int ConnectionCount => Volatile.Read(ref _connections);

            public Task<ExchangeConnection> ConnectAsync(string host, int port, ExchangePin pin, bool decideTrustOnly, CancellationToken ct)
            {
                ExchangeTrustResult trust = ExchangeTrust.Evaluate(pin, Leaf, Key, SslPolicyErrors.RemoteCertificateChainErrors);
                StubDuplexEnd.Pair(out StubDuplexEnd client, out StubDuplexEnd server);
                lock (_gate) _latestServer = server;
                Interlocked.Increment(ref _connections);
                _ = Task.Run(() => ServeAsync(server));
                var conn = new ExchangeConnection(client, () => { client.CloseBoth(); server.CloseBoth(); }, trust, ct, idleMs: 0);
                return Task.FromResult(conn);
            }

            public Task PushToLatestAsync(ExchangeMembers frame)
            {
                StubDuplexEnd? s;
                lock (_gate) s = _latestServer;
                Assert.NotNull(s);
                return ExchangeWire.WriteFrameAsync(s!, frame, CancellationToken.None);
            }

            public void DropLatest()
            {
                StubDuplexEnd? s;
                lock (_gate) s = _latestServer;
                s?.CloseBoth();
            }

            private async Task ServeAsync(StubDuplexEnd s)
            {
                try
                {
                    ExchangeFrame? hello = await ExchangeWire.ReadFrameAsync(s, authenticated: false, CancellationToken.None).ConfigureAwait(false);
                    if (hello == null || hello.Type != "hello") return;
                    var welcome = new ExchangeMembers("welcome")
                        .Add("account", "alice")
                        .Add("accountKind", "member")
                        .Add("keepaliveSeconds", 30)
                        .Add("features", _features)
                        .Add("serverVersion", "stub");
                    await ExchangeWire.WriteFrameAsync(s, welcome, CancellationToken.None).ConfigureAwait(false);

                    while (true)
                    {
                        ExchangeFrame? frame = await ExchangeWire.ReadFrameAsync(s, authenticated: true, CancellationToken.None).ConfigureAwait(false);
                        if (frame == null) return;
                        if (frame.Type == "list")
                        {
                            var dir = new ExchangeMembers("directory").Add("revision", 1).Add("devices", Array.Empty<object>());
                            await ExchangeWire.WriteFrameAsync(s, dir, CancellationToken.None).ConfigureAwait(false);
                        }
                        else if (frame.Type == "keepalive")
                        {
                            await ExchangeWire.WriteFrameAsync(s, new ExchangeMembers("keepalive"), CancellationToken.None).ConfigureAwait(false);
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is ExchangeProtocolException || ex is ObjectDisposedException) { }
                finally { s.CloseBoth(); }
            }
        }

        private sealed class StubPipeHalf : Stream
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
                    if (_closed) throw new IOException("pipe closed");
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

        private sealed class StubDuplexEnd : Stream
        {
            private readonly StubPipeHalf _in;
            private readonly StubPipeHalf _out;

            private StubDuplexEnd(StubPipeHalf input, StubPipeHalf output) { _in = input; _out = output; }

            public static void Pair(out StubDuplexEnd client, out StubDuplexEnd server)
            {
                var a = new StubPipeHalf();
                var b = new StubPipeHalf();
                client = new StubDuplexEnd(a, b);
                server = new StubDuplexEnd(b, a);
            }

            public void CloseBoth() { _out.CloseWriting(); _in.CloseWriting(); }
            public override int Read(byte[] buffer, int offset, int count) => _in.Read(buffer, offset, count);
            public override void Write(byte[] buffer, int offset, int count) => _out.Write(buffer, offset, count);
            // The base Stream runs one asynchronous call at a time, so a waiting read would block every write for good.
            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
                => Task.Run(() => _in.Read(buffer, offset, count), cancellationToken);
            public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
                => Task.Run(() => _out.Write(buffer, offset, count), cancellationToken);
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
        }
    }
}
