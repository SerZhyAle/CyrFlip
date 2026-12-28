using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CyrFlip.Modern.Host;
using Sza.ScheduledKit;
using Xunit;

namespace CyrFlip.Tests
{
    public sealed class ScheduledRemoteResponderTests
    {
        private const string EntryId = "entry-test-1";
        private const string TargetDeviceId = "devTarget";
        private const string SenderDeviceId = "devSender";
        private const string RequestIdA = "req_0123-first";
        private const string RequestIdB = "req_0123-second";

        // Deterministic P-256 test scalars (RFC 9180 A.3 style; not secrets).
        private const string TargetScalarHex = "4612c550263fc8ad58375df3f557aac531d26850903e55a9f23f21d8534e8ac8";
        private const string SenderScalarHex = "f4ec9b33b792c372c1d2c566383440102e54a1f6d73c9d9566e22d44e119a312";

        [Fact]
        public void EmptyPlacesReturnsEmptyList()
        {
            Assert.Empty(CyrFlipScheduledRemoteResponder.EmptyPlaces());
        }

        [Fact]
        public async Task ConsentPromptAdapterHonorsAllThreeModes()
        {
            int promptCalls = 0;
            ScheduledRemoteConsentRequest request = null!;
            ScheduledRemoteConsent mode = ScheduledRemoteConsent.Always;
            var adapter = new CyrFlipScheduledRemoteResponder.ConsentPromptAdapter(
                () => mode,
                (_, _) => { promptCalls++; return Task.FromResult(false); });

            Assert.True(await adapter.AskAsync(request, CancellationToken.None));
            Assert.Equal(0, promptCalls);

            mode = ScheduledRemoteConsent.Never;
            Assert.False(await adapter.AskAsync(request, CancellationToken.None));
            Assert.Equal(0, promptCalls);

            mode = ScheduledRemoteConsent.Ask;
            Assert.False(await adapter.AskAsync(request, CancellationToken.None));
            Assert.Equal(1, promptCalls);
        }

        [Fact]
        public async Task DisabledIgnoresRequestAndOpensNoDispatcher()
        {
            int dispatcherCalls = 0;
            var sent = new List<ExchangeMembers>();
            var harness = CreateHarness(
                enabled: () => false,
                consent: () => ScheduledRemoteConsent.Always,
                getDispatcher: _ => { dispatcherCalls++; return null; },
                sent: sent);

            using (harness.SenderKey)
            {
                string box = SealRequest(harness.SenderKey, harness.TargetKem, RequestIdA, "{\"v\":1,\"verb\":\"places\"}");
                string outcome = await harness.Responder.HandleRequestAsync(EntryId, SenderDeviceId, RequestIdA, box, CancellationToken.None);

                Assert.Equal("disabled", outcome);
                Assert.Equal(0, dispatcherCalls);
                Assert.Empty(sent);
            }
        }

        [Fact]
        public async Task MovedBoxIsRejectedWithoutAnswer()
        {
            var sent = new List<ExchangeMembers>();
            using var temp = new TempStore();
            using var session = new ScheduledKitSession(temp.Path, ScheduledHostMode.App);
            ScheduledRemoteDispatcher dispatcher = session.CreateRemoteDispatcher(
                TargetDeviceId,
                new StubPrompt(true),
                CyrFlipScheduledRemoteResponder.EmptyPlaces);

            var harness = CreateHarness(
                enabled: () => true,
                consent: () => ScheduledRemoteConsent.Always,
                getDispatcher: _ => dispatcher,
                sent: sent);

            using (harness.SenderKey)
            {
                // Sealed for RequestIdA, delivered under RequestIdB (moved box).
                string box = SealRequest(harness.SenderKey, harness.TargetKem, RequestIdA, "{\"v\":1,\"verb\":\"places\"}");
                string outcome = await harness.Responder.HandleRequestAsync(EntryId, SenderDeviceId, RequestIdB, box, CancellationToken.None);

                Assert.Equal("open-failed", outcome);
                Assert.Empty(sent);
            }
        }

        [Fact]
        public async Task NeverConsentRefusesWithoutPromptOrRunning()
        {
            var sent = new List<ExchangeMembers>();
            var prompt = new StubPrompt(true);
            using var temp = new TempStore();
            using var session = new ScheduledKitSession(temp.Path, ScheduledHostMode.App);
            ScheduledRemoteDispatcher dispatcher = session.CreateRemoteDispatcher(
                TargetDeviceId,
                prompt,
                CyrFlipScheduledRemoteResponder.EmptyPlaces);

            var harness = CreateHarness(
                enabled: () => true,
                consent: () => ScheduledRemoteConsent.Never,
                getDispatcher: _ => dispatcher,
                sent: sent);

            using (harness.SenderKey)
            {
                string box = SealRequest(harness.SenderKey, harness.TargetKem, RequestIdA, "{\"v\":1,\"verb\":\"places\"}");
                string outcome = await harness.Responder.HandleRequestAsync(EntryId, SenderDeviceId, RequestIdA, box, CancellationToken.None);

                Assert.Equal("refused-never", outcome);
                Assert.Equal(0, prompt.Calls);
                Assert.Single(sent);

                string answerJson = OpenResult(sent[0], harness.SenderKey, harness.TargetKem, RequestIdA);
                Assert.Contains("\"outcome\":\"refused\"", answerJson);
                Assert.Contains("\"reason\":\"not-permitted\"", answerJson);
            }
        }

        [Fact]
        public async Task RepeatedRequestIdReplaysRingAnswerWithoutRerunning()
        {
            var sent = new List<ExchangeMembers>();
            var prompt = new StubPrompt(true);
            using var temp = new TempStore();
            using var session = new ScheduledKitSession(temp.Path, ScheduledHostMode.App);
            ScheduledRemoteDispatcher dispatcher = session.CreateRemoteDispatcher(
                TargetDeviceId,
                prompt,
                CyrFlipScheduledRemoteResponder.EmptyPlaces);

            var harness = CreateHarness(
                enabled: () => true,
                consent: () => ScheduledRemoteConsent.Never,
                getDispatcher: _ => dispatcher,
                sent: sent);

            using (harness.SenderKey)
            {
                string box = SealRequest(harness.SenderKey, harness.TargetKem, RequestIdA, "{\"v\":1,\"verb\":\"list\"}");
                string first = await harness.Responder.HandleRequestAsync(EntryId, SenderDeviceId, RequestIdA, box, CancellationToken.None);
                string second = await harness.Responder.HandleRequestAsync(EntryId, SenderDeviceId, RequestIdA, box, CancellationToken.None);

                Assert.Equal("refused-never", first);
                Assert.Equal("replayed", second);
                Assert.Equal(0, prompt.Calls);
                Assert.Equal(2, sent.Count);

                string firstAnswer = OpenResult(sent[0], harness.SenderKey, harness.TargetKem, RequestIdA);
                string secondAnswer = OpenResult(sent[1], harness.SenderKey, harness.TargetKem, RequestIdA);
                Assert.Equal(firstAnswer, secondAnswer);
            }
        }

        [Fact]
        public async Task UnknownDefinitionMemberIsRefused()
        {
            var sent = new List<ExchangeMembers>();
            var prompt = new StubPrompt(true);
            using var temp = new TempStore();
            using var session = new ScheduledKitSession(temp.Path, ScheduledHostMode.App);
            ScheduledRemoteDispatcher dispatcher = session.CreateRemoteDispatcher(
                TargetDeviceId,
                prompt,
                CyrFlipScheduledRemoteResponder.EmptyPlaces);

            var harness = CreateHarness(
                enabled: () => true,
                consent: () => ScheduledRemoteConsent.Always,
                getDispatcher: _ => dispatcher,
                sent: sent);

            using (harness.SenderKey)
            {
                string payload = "{\"v\":1,\"verb\":\"save\",\"definition\":{\"name\":\"Test\",\"bogusField\":123}}";
                string box = SealRequest(harness.SenderKey, harness.TargetKem, RequestIdA, payload);
                string outcome = await harness.Responder.HandleRequestAsync(EntryId, SenderDeviceId, RequestIdA, box, CancellationToken.None);

                Assert.Equal("answered", outcome);
                Assert.Single(sent);

                string answerJson = OpenResult(sent[0], harness.SenderKey, harness.TargetKem, RequestIdA);
                Assert.Contains("\"outcome\":\"refused\"", answerJson);
                Assert.Contains("\"reason\":\"", answerJson);
            }
        }

        private sealed class Harness
        {
            public ExchangeDeviceKey SenderKey = null!;
            public byte[] TargetKem = Array.Empty<byte>();
            public CyrFlipScheduledRemoteResponder Responder = null!;
        }

        private static Harness CreateHarness(
            Func<bool> enabled,
            Func<ScheduledRemoteConsent> consent,
            Func<ExchangeAccountEntry, ScheduledRemoteDispatcher?> getDispatcher,
            List<ExchangeMembers> sent)
        {
            using ExchangeDeviceKey targetPreview = ExchangeDeviceKey.FromPrivateScalar(Hex(TargetScalarHex));
            ExchangeDeviceKey senderKey = ExchangeDeviceKey.FromPrivateScalar(Hex(SenderScalarHex));
            byte[] targetKem = targetPreview.PublicKem;
            byte[] senderKem = senderKey.PublicKem;

            var entry = new ExchangeAccountEntry
            {
                Id = EntryId,
                DeviceId = TargetDeviceId,
                DeviceKem = targetPreview.PublicKemBase64Url,
            };
            entry.TrustedKeys[SenderDeviceId] = senderKey.PublicKemBase64Url;

            var responder = new CyrFlipScheduledRemoteResponder(
                isEnabled: enabled,
                getConsent: consent,
                getDispatcher: getDispatcher,
                findEntry: id => id == EntryId ? entry : null,
                loadDeviceKey: _ => ExchangeDeviceKey.FromPrivateScalar(Hex(TargetScalarHex)),
                senderNameOf: (_, id) => id,
                sendFrame: (_, frame) => { sent.Add(frame); return true; });

            return new Harness { SenderKey = senderKey, TargetKem = targetKem, Responder = responder };
        }

        private static string SealRequest(ExchangeDeviceKey senderKey, byte[] targetKem, string requestId, string json)
        {
            string box = ExchangeE2e.SealBox(
                ExchangeWire.ScheduleRequestContext(requestId),
                Encoding.UTF8.GetBytes(json),
                SenderDeviceId,
                senderKey,
                new[] { new ExchangeE2eRecipient(TargetDeviceId, targetKem) },
                out byte[] ck);
            ExchangeE2e.Wipe(ck);
            return box;
        }

        private static string OpenResult(ExchangeMembers frame, ExchangeDeviceKey senderKey, byte[] targetKem, string requestId)
        {
            byte[] encoded = ExchangeWire.Encode(frame);
            byte[] jsonBytes = new byte[encoded.Length - 4];
            Buffer.BlockCopy(encoded, 4, jsonBytes, 0, jsonBytes.Length);
            ExchangeFrame f = ExchangeWire.Decode(jsonBytes);
            Assert.Equal("schedule-result", f.Type);
            Assert.Equal(SenderDeviceId, f.Str("toDeviceId"));
            Assert.Equal(requestId, f.Str("requestId"));

            string boxJson = f.JsonOf("box");
            bool opened = ExchangeE2e.TryOpenBox(
                ExchangeWire.ScheduleResultContext(requestId),
                boxJson,
                SenderDeviceId,
                senderKey,
                from => from == TargetDeviceId ? targetKem : null,
                out byte[]? payload,
                out byte[]? ck,
                out string failure);
            ExchangeE2e.Wipe(ck);
            Assert.True(opened, "Expected schedule-result box to open; failure=" + failure);
            return Encoding.UTF8.GetString(payload!);
        }

        private static byte[] Hex(string hex)
        {
            var bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
                bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return bytes;
        }

        private sealed class StubPrompt : IScheduledRemoteConsentPrompt
        {
            private readonly bool _allow;
            public int Calls;
            public StubPrompt(bool allow) => _allow = allow;
            public Task<bool> AskAsync(ScheduledRemoteConsentRequest request, CancellationToken ct)
            {
                Calls++;
                return Task.FromResult(_allow);
            }
        }

        private sealed class TempStore : IDisposable
        {
            public readonly string Path;
            public TempStore()
            {
                Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cyrflip-sched-test-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Path);
            }
            public void Dispose()
            {
                try { if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true); } catch { }
            }
        }
    }
}
