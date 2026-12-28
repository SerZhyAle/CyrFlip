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
    public sealed class ScheduledRemotePersonalModeTests
    {
        private const string EntryId = "acc-personal-1";
        private const string TargetDeviceId = "devTarget";
        private const string CircleMemberId = "devCircle";
        private const string RetainedPeerId = "devRetained";
        private const string RoguePeerId = "devRogue";

        private const string TargetScalarHex = "4612c550263fc8ad58375df3f557aac531d26850903e55a9f23f21d8534e8ac8";
        private const string CircleScalarHex = "f4ec9b33b792c372c1d2c566383440102e54a1f6d73c9d9566e22d44e119a312";
        private const string RetainedScalarHex = "11223344556677889900aabbccddeeff11223344556677889900aabbccddeeff";
        private const string RogueScalarHex = "223344556677889900aabbccddeeff11223344556677889900aabbccddeeff11";

        [Fact]
        public async Task VerifiedCircleMemberAnswersAlwaysWithoutPromptEvenWhenSettingIsAskOrNever()
        {
            using var temp = new TempStore();
            using var session = new ScheduledKitSession(temp.Path, ScheduledHostMode.App);
            var prompt = new CountingPrompt(allow: false);
            ScheduledRemoteConsent configuredConsent = ScheduledRemoteConsent.Never;
            var adapter = new CyrFlipScheduledRemoteResponder.ConsentPromptAdapter(
                () => configuredConsent,
                prompt.AskAsync);
            ScheduledRemoteDispatcher dispatcher = session.CreateRemoteDispatcher(
                TargetDeviceId,
                adapter,
                CyrFlipScheduledRemoteResponder.EmptyPlaces);
            EnableTestDispatcher(dispatcher, ScheduledRemoteConsent.Ask);

            using ExchangeDeviceKey targetPreview = ExchangeDeviceKey.FromPrivateScalar(Hex(TargetScalarHex));
            using ExchangeDeviceKey circleKey = ExchangeDeviceKey.FromPrivateScalar(Hex(CircleScalarHex));
            var entry = new ExchangeAccountEntry
            {
                Id = EntryId,
                DeviceId = TargetDeviceId,
                DeviceKem = targetPreview.PublicKemBase64Url,
            };
            entry.TrustedKeys[CircleMemberId] = circleKey.PublicKemBase64Url;

            var sent = new List<ExchangeMembers>();
            var responder = new CyrFlipScheduledRemoteResponder(
                isEnabled: () => true,
                getConsent: () => configuredConsent,
                getDispatcher: _ => dispatcher,
                findEntry: id => id == EntryId ? entry : null,
                loadDeviceKey: _ => ExchangeDeviceKey.FromPrivateScalar(Hex(TargetScalarHex)),
                senderNameOf: (_, id) => id,
                sendFrame: (_, frame) => { sent.Add(frame); return true; },
                isPersonalMode: () => true,
                isVerifiedCircleMember: (_, id) => id == CircleMemberId,
                isRetainedPeer: (_, _) => false);

            Assert.False(await adapter.AskAsync(null!, CancellationToken.None));

            string reqBox1 = SealRequest(circleKey, CircleMemberId, targetPreview.PublicKem, "req-1", "{\"v\":1,\"verb\":\"delete\",\"id\":\"missing-op\"}");
            string outcome1 = await responder.HandleRequestAsync(EntryId, CircleMemberId, "req-1", reqBox1, CancellationToken.None);
            Assert.Equal("answered", outcome1);
            Assert.Equal(0, prompt.Calls);
            Assert.Single(sent);
            string ans1 = OpenResult(sent[0], circleKey, CircleMemberId, targetPreview.PublicKem, "req-1");
            Assert.DoesNotContain("not-permitted", ans1);

            configuredConsent = ScheduledRemoteConsent.Ask;
            string reqBox2 = SealRequest(circleKey, CircleMemberId, targetPreview.PublicKem, "req-2", "{\"v\":1,\"verb\":\"delete\",\"id\":\"missing-op\"}");
            string outcome2 = await responder.HandleRequestAsync(EntryId, CircleMemberId, "req-2", reqBox2, CancellationToken.None);
            Assert.Equal("answered", outcome2);
            Assert.Equal(0, prompt.Calls);
        }

        [Fact]
        public async Task PersonalModeStillRespectsDisabledModuleAndRefusesRoguePeers()
        {
            using var temp = new TempStore();
            using var session = new ScheduledKitSession(temp.Path, ScheduledHostMode.App);
            var prompt = new CountingPrompt(allow: false);
            var adapter = new CyrFlipScheduledRemoteResponder.ConsentPromptAdapter(
                () => ScheduledRemoteConsent.Ask,
                prompt.AskAsync);
            ScheduledRemoteDispatcher dispatcher = session.CreateRemoteDispatcher(
                TargetDeviceId,
                adapter,
                CyrFlipScheduledRemoteResponder.EmptyPlaces);
            EnableTestDispatcher(dispatcher, ScheduledRemoteConsent.Ask);

            using ExchangeDeviceKey targetPreview = ExchangeDeviceKey.FromPrivateScalar(Hex(TargetScalarHex));
            using ExchangeDeviceKey retainedKey = ExchangeDeviceKey.FromPrivateScalar(Hex(RetainedScalarHex));
            using ExchangeDeviceKey rogueKey = ExchangeDeviceKey.FromPrivateScalar(Hex(RogueScalarHex));
            var entry = new ExchangeAccountEntry
            {
                Id = EntryId,
                DeviceId = TargetDeviceId,
                DeviceKem = targetPreview.PublicKemBase64Url,
            };
            entry.TrustedKeys[RetainedPeerId] = retainedKey.PublicKemBase64Url;
            entry.TrustedKeys[RoguePeerId] = rogueKey.PublicKemBase64Url;

            bool enabled = false;
            ScheduledRemoteConsent? seenConsent = null;
            var sent = new List<ExchangeMembers>();
            var responder = new CyrFlipScheduledRemoteResponder(
                isEnabled: () => enabled,
                getConsent: () => ScheduledRemoteConsent.Ask,
                getDispatcher: _ => dispatcher,
                findEntry: id => id == EntryId ? entry : null,
                loadDeviceKey: _ => ExchangeDeviceKey.FromPrivateScalar(Hex(TargetScalarHex)),
                senderNameOf: (_, id) => { seenConsent = CyrFlipScheduledRemoteResponder.CurrentRequestConsent.Value; return id; },
                sendFrame: (_, frame) => { sent.Add(frame); return true; },
                isPersonalMode: () => true,
                isVerifiedCircleMember: (_, id) => id == CircleMemberId,
                isRetainedPeer: (_, id) => id == RetainedPeerId);

            // Module switch remains the hard gate even in personal mode.
            string disabledBox = SealRequest(rogueKey, RoguePeerId, targetPreview.PublicKem, "req-off", "{\"v\":1,\"verb\":\"list\"}");
            Assert.Equal("disabled", await responder.HandleRequestAsync(EntryId, RoguePeerId, "req-off", disabledBox, CancellationToken.None));
            Assert.Empty(sent);

            enabled = true;

            // Rogue unlinked peer is refused not-permitted without prompting.
            string rogueBox = SealRequest(rogueKey, RoguePeerId, targetPreview.PublicKem, "req-rogue", "{\"v\":1,\"verb\":\"list\"}");
            Assert.Equal("refused-not-permitted", await responder.HandleRequestAsync(EntryId, RoguePeerId, "req-rogue", rogueBox, CancellationToken.None));
            Assert.Equal(0, prompt.Calls);
            Assert.Single(sent);
            Assert.Contains("not-permitted", OpenResult(sent[0], rogueKey, RoguePeerId, targetPreview.PublicKem, "req-rogue"));

            // Retained non-circle-v1 peer stays under strict Ask consent (flows Ask to ConsentPromptAdapter).
            string retainedBox = SealRequest(retainedKey, RetainedPeerId, targetPreview.PublicKem, "req-ret", "{\"v\":1,\"verb\":\"list\"}");
            Assert.Equal("answered", await responder.HandleRequestAsync(EntryId, RetainedPeerId, "req-ret", retainedBox, CancellationToken.None));
            Assert.Equal(ScheduledRemoteConsent.Ask, seenConsent);
            Assert.Null(CyrFlipScheduledRemoteResponder.CurrentRequestConsent.Value);
            Assert.False(await adapter.AskAsync(null!, CancellationToken.None));
            Assert.Equal(1, prompt.Calls);
        }

        [Fact]
        public async Task SenderListsAndAllowsOnlyVerifiedCircleMembersInPersonalMode()
        {
            using ExchangeDeviceKey targetPreview = ExchangeDeviceKey.FromPrivateScalar(Hex(TargetScalarHex));
            var entry = new ExchangeAccountEntry
            {
                Id = EntryId,
                DeviceId = TargetDeviceId,
                DeviceKem = targetPreview.PublicKemBase64Url,
            };
            var circlePeer = new ExchangePeer { DeviceId = CircleMemberId, Name = "Laptop", Online = true, ScheduleCapable = true, CircleCapable = true };
            var unverifiedCirclePeer = new ExchangePeer { DeviceId = "devUnverified", Name = "Fake", Online = true, ScheduleCapable = true, CircleCapable = true };
            var legacyPeer = new ExchangePeer { DeviceId = RetainedPeerId, Name = "Legacy", Online = true, ScheduleCapable = true, CircleCapable = false };
            var peers = new[] { circlePeer, unverifiedCirclePeer, legacyPeer };

            IReadOnlyList<ScheduledRemoteDevice> devices = CyrFlipScheduledRemoteSender.ListDevices(
                new[] { entry },
                _ => peers,
                personalMode: true,
                verifiedCircleIdsOf: _ => new[] { CircleMemberId });

            Assert.Single(devices);
            Assert.Equal(CircleMemberId, devices[0].DeviceId);

            bool sentAny = false;
            using var sender = new CyrFlipScheduledRemoteSender(
                findTarget: id => id == RetainedPeerId ? (entry, legacyPeer) : null,
                loadDeviceKey: _ => ExchangeDeviceKey.FromPrivateScalar(Hex(TargetScalarHex)),
                sendFrame: (_, _) => { sentAny = true; return true; },
                isPersonalMode: () => true,
                isVerifiedCircleMember: (_, id) => id == CircleMemberId);

            ScheduledRemoteSendResult refused = await sender.SendAsync(RetainedPeerId, "req-send-1", "{\"v\":1,\"verb\":\"list\"}", CancellationToken.None);
            Assert.False(sentAny);
            Assert.False(refused.Answered);
            Assert.Equal(ExchangeCodes.NotPermitted, refused.Reason);
        }

        [Fact]
        public void ListDevicesAlwaysShowsProgramIdentityEvenWithParenthesizedNames()
        {
            string longName = new string('B', 50) + " (CyrFlip)";
            var entry = new ExchangeAccountEntry { Id = EntryId, DeviceId = TargetDeviceId };
            var peers = new[]
            {
                new ExchangePeer { DeviceId = "p1", Name = "MARK (CyrFlip)", Product = "cyrflip-windows", Online = true, ScheduleCapable = true },
                new ExchangePeer { DeviceId = "p2", Name = "Office (Home)", Product = "filedo-windows", Online = true, ScheduleCapable = true },
                new ExchangePeer { DeviceId = "p3", Name = "Node (X)", Product = "unknown-app", Online = true, ScheduleCapable = true },
                new ExchangePeer { DeviceId = "p4", Name = longName, Product = "cyrflip-windows", Online = false, ScheduleCapable = true },
                new ExchangePeer { DeviceId = "p5", Name = "Legacy", Product = "", Online = false, ScheduleCapable = true },
            };

            IReadOnlyList<ScheduledRemoteDevice> devices = CyrFlipScheduledRemoteSender.ListDevices(new[] { entry }, _ => peers);
            Assert.Equal("MARK (CyrFlip) - CyrFlip", Assert.Single(devices, d => d.DeviceId == "p1").DeviceName);
            Assert.Equal("Office (Home) - FileDO Commander", Assert.Single(devices, d => d.DeviceId == "p2").DeviceName);
            Assert.Equal("Node (X) - unknown-app", Assert.Single(devices, d => d.DeviceId == "p3").DeviceName);
            Assert.Equal(longName + " - CyrFlip", Assert.Single(devices, d => d.DeviceId == "p4").DeviceName);
            Assert.Equal("Legacy", Assert.Single(devices, d => d.DeviceId == "p5").DeviceName);
        }

        private static string SealRequest(ExchangeDeviceKey senderKey, string senderId, byte[] targetKem, string requestId, string json)
        {
            string box = ExchangeE2e.SealBox(
                ExchangeWire.ScheduleRequestContext(requestId),
                Encoding.UTF8.GetBytes(json),
                senderId,
                senderKey,
                new[] { new ExchangeE2eRecipient(TargetDeviceId, targetKem) },
                out byte[] ck);
            ExchangeE2e.Wipe(ck);
            return box;
        }

        private static string OpenResult(ExchangeMembers frame, ExchangeDeviceKey senderKey, string senderId, byte[] targetKem, string requestId)
        {
            byte[] encoded = ExchangeWire.Encode(frame);
            byte[] jsonBytes = new byte[encoded.Length - 4];
            Buffer.BlockCopy(encoded, 4, jsonBytes, 0, jsonBytes.Length);
            ExchangeFrame f = ExchangeWire.Decode(jsonBytes);
            string boxJson = f.JsonOf("box");
            bool opened = ExchangeE2e.TryOpenBox(
                ExchangeWire.ScheduleResultContext(requestId),
                boxJson,
                senderId,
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

        private static void EnableTestDispatcher(ScheduledRemoteDispatcher dispatcher, ScheduledRemoteConsent consent)
        {
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            typeof(ScheduledRemoteDispatcher).GetField("_installed", flags)!.SetValue(dispatcher, true);
            typeof(ScheduledRemoteDispatcher).GetProperty("ConsentOverride", flags)!.SetValue(dispatcher, consent);
        }

        private sealed class CountingPrompt : IScheduledRemoteConsentPrompt
        {
            private readonly bool _allow;
            public int Calls;
            public CountingPrompt(bool allow) => _allow = allow;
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
                Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cyrflip-sched-pm-test-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Path);
            }
            public void Dispose()
            {
                try { if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true); } catch { }
            }
        }
    }
}
