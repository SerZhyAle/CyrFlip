using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Xunit;

namespace CyrFlip.Tests
{
    public sealed class ExchangeScheduleWireTests
    {
        private const string SampleRequestId = "req_0123-abcXYZ";
        private const string SampleBox = "{\"v\":1,\"from\":\"devA\",\"fromKey\":\"k1\",\"enc\":\"e1\",\"ct\":\"c1\"}";

        [Fact]
        public void EnrollOmitsScheduleCapabilityWhenOff()
        {
            byte[] frame = ExchangeWire.Encode(
                ExchangeMembers.Enroll("alice", "pw", "L866lMziLsSZZSADAoyL9A", "PC", "26.12.19.1", "BAAA"));
            ExchangeFrame f = ExchangeWire.Decode(frame.Skip(4).ToArray());

            Assert.Equal("enroll", f.Type);
            Assert.Equal(new[] { "e2e-v1", "command-v1", "circle-v1" }, f.Strings("capabilities"));
            Assert.DoesNotContain(ExchangeWire.CapabilitySchedule, f.Strings("capabilities"));
        }

        [Fact]
        public void EnrollDeclaresScheduleCapabilityBesideE2eWhenOn()
        {
            byte[] frame = ExchangeWire.Encode(
                ExchangeMembers.Enroll("alice", "pw", "L866lMziLsSZZSADAoyL9A", "PC", "26.12.19.1", "BAAA", declareSchedule: true));
            ExchangeFrame f = ExchangeWire.Decode(frame.Skip(4).ToArray());

            Assert.Equal("enroll", f.Type);
            Assert.Equal(new[] { "e2e-v1", "command-v1", "schedule-v1", "circle-v1" }, f.Strings("capabilities"));
            Assert.Contains(ExchangeWire.CapabilityE2e, f.Strings("capabilities"));
            Assert.Contains(ExchangeWire.CapabilitySchedule, f.Strings("capabilities"));
        }

        [Fact]
        public void ScheduleRequestFrameAndContextFollowContract()
        {
            Assert.Equal("schedule:" + SampleRequestId, ExchangeWire.ScheduleRequestContext(SampleRequestId));

            byte[] frame = ExchangeWire.Encode(ExchangeMembers.ScheduleRequest("devTarget", SampleRequestId, SampleBox));
            ExchangeFrame f = ExchangeWire.Decode(frame.Skip(4).ToArray());

            Assert.Equal(ExchangeWire.SchemaVersion, f.Long("schemaVersion"));
            Assert.Equal("schedule-request", f.Type);
            Assert.Equal("devTarget", f.Str("toDeviceId"));
            Assert.Equal(SampleRequestId, f.Str("requestId"));
            ExchangeFrame? box = f.Obj("box");
            Assert.NotNull(box);
            Assert.Equal("devA", box!.Str("from"));
            Assert.Equal("c1", box.Str("ct"));
        }

        [Fact]
        public void ScheduleResultFrameAndContextFollowContract()
        {
            Assert.Equal("schedule-result:" + SampleRequestId, ExchangeWire.ScheduleResultContext(SampleRequestId));

            byte[] frame = ExchangeWire.Encode(ExchangeMembers.ScheduleResult("devRequester", SampleRequestId, SampleBox));
            ExchangeFrame f = ExchangeWire.Decode(frame.Skip(4).ToArray());

            Assert.Equal(ExchangeWire.SchemaVersion, f.Long("schemaVersion"));
            Assert.Equal("schedule-result", f.Type);
            Assert.Equal("devRequester", f.Str("toDeviceId"));
            Assert.Equal(SampleRequestId, f.Str("requestId"));
            Assert.Equal("", f.Str("reason"));
            ExchangeFrame? box = f.Obj("box");
            Assert.NotNull(box);
            Assert.Equal("devA", box!.Str("from"));
        }

        [Fact]
        public void TryReadScheduleRequestValidatesRoutingFields()
        {
            ExchangeFrame good = DecodeJson("{\"schemaVersion\":2,\"type\":\"schedule-request\",\"fromDeviceId\":\"devA\",\"requestId\":\"" + SampleRequestId + "\",\"box\":" + SampleBox + "}");
            Assert.True(ExchangeCommandListener.TryReadScheduleRequest(good, out string from, out string reqId, out string box));
            Assert.Equal("devA", from);
            Assert.Equal(SampleRequestId, reqId);
            Assert.Contains("\"ct\":\"c1\"", box);

            ExchangeFrame missingBox = DecodeJson("{\"schemaVersion\":2,\"type\":\"schedule-request\",\"fromDeviceId\":\"devA\",\"requestId\":\"" + SampleRequestId + "\"}");
            Assert.False(ExchangeCommandListener.TryReadScheduleRequest(missingBox, out _, out _, out _));

            ExchangeFrame badId = DecodeJson("{\"schemaVersion\":2,\"type\":\"schedule-request\",\"fromDeviceId\":\"devA\",\"requestId\":\"bad id!\",\"box\":" + SampleBox + "}");
            Assert.False(ExchangeCommandListener.TryReadScheduleRequest(badId, out _, out _, out _));

            ExchangeFrame wrongType = DecodeJson("{\"schemaVersion\":2,\"type\":\"command-request\",\"fromDeviceId\":\"devA\",\"requestId\":\"" + SampleRequestId + "\",\"box\":" + SampleBox + "}");
            Assert.False(ExchangeCommandListener.TryReadScheduleRequest(wrongType, out _, out _, out _));
        }

        [Fact]
        public void TryReadScheduleResultRequiresExactlyOneOfBoxOrReason()
        {
            ExchangeFrame withBox = DecodeJson("{\"schemaVersion\":2,\"type\":\"schedule-result\",\"fromDeviceId\":\"devB\",\"requestId\":\"" + SampleRequestId + "\",\"box\":" + SampleBox + "}");
            Assert.True(ExchangeCommandListener.TryReadScheduleResult(withBox, out string fromB, out string reqB, out string boxB, out string reasonB));
            Assert.Equal("devB", fromB);
            Assert.Equal(SampleRequestId, reqB);
            Assert.NotEmpty(boxB);
            Assert.Equal("", reasonB);

            ExchangeFrame withReason = DecodeJson("{\"schemaVersion\":2,\"type\":\"schedule-result\",\"fromDeviceId\":\"devB\",\"requestId\":\"" + SampleRequestId + "\",\"reason\":\"unavailable\"}");
            Assert.True(ExchangeCommandListener.TryReadScheduleResult(withReason, out string fromR, out string reqR, out string boxR, out string reasonR));
            Assert.Equal("devB", fromR);
            Assert.Equal(SampleRequestId, reqR);
            Assert.Equal("", boxR);
            Assert.Equal("unavailable", reasonR);

            ExchangeFrame withBoth = DecodeJson("{\"schemaVersion\":2,\"type\":\"schedule-result\",\"fromDeviceId\":\"devB\",\"requestId\":\"" + SampleRequestId + "\",\"box\":" + SampleBox + ",\"reason\":\"unavailable\"}");
            Assert.False(ExchangeCommandListener.TryReadScheduleResult(withBoth, out _, out _, out _, out _));

            ExchangeFrame withNeither = DecodeJson("{\"schemaVersion\":2,\"type\":\"schedule-result\",\"fromDeviceId\":\"devB\",\"requestId\":\"" + SampleRequestId + "\"}");
            Assert.False(ExchangeCommandListener.TryReadScheduleResult(withNeither, out _, out _, out _, out _));

            ExchangeFrame badId = DecodeJson("{\"schemaVersion\":2,\"type\":\"schedule-result\",\"fromDeviceId\":\"devB\",\"requestId\":\"\",\"reason\":\"unsupported\"}");
            Assert.False(ExchangeCommandListener.TryReadScheduleResult(badId, out _, out _, out _, out _));
        }

        [Fact]
        public void PeersOfParsesScheduleCapable()
        {
            ExchangeFrame dir = DecodeJson("{\"schemaVersion\":2,\"type\":\"directory\",\"devices\":["
                + "{\"deviceId\":\"d1\",\"deviceName\":\"One\",\"capabilities\":[\"e2e-v1\",\"schedule-v1\"]},"
                + "{\"deviceId\":\"d2\",\"deviceName\":\"Two\",\"capabilities\":[\"e2e-v1\",\"command-v1\"]}"
                + "]}");
            List<ExchangePeer> peers = ExchangeClient.PeersOf(dir);

            Assert.Equal(2, peers.Count);
            Assert.True(peers[0].Capable);
            Assert.True(peers[0].ScheduleCapable);
            Assert.False(peers[0].CommandCapable);
            Assert.True(peers[1].Capable);
            Assert.False(peers[1].ScheduleCapable);
            Assert.True(peers[1].CommandCapable);
        }

        [Fact]
        public void AccountEntryRoundTripsScheduleCapableOnlyWhenSet()
        {
            var off = new ExchangeAccountEntry { Host = "nas.example.org", ScheduleCapable = false };
            string offJson = ExchangeAccountEntry.SerializeList(new[] { off });
            Assert.DoesNotContain("\"schedule\"", offJson);
            Assert.False(ExchangeAccountEntry.DeserializeList(offJson)[0].ScheduleCapable);

            var on = new ExchangeAccountEntry { Host = "nas.example.org", ScheduleCapable = true };
            string onJson = ExchangeAccountEntry.SerializeList(new[] { on });
            Assert.Contains("\"schedule\":true", onJson);
            Assert.True(ExchangeAccountEntry.DeserializeList(onJson)[0].ScheduleCapable);
        }

        [Fact]
        public void ScheduledRemoteConsentDefaultsToAskAndNormalizes()
        {
            var cfg = new AppConfig();
            Assert.Equal(AppConfig.ScheduledRemoteConsentAsk, cfg.ScheduledRemoteConsent);
            Assert.Equal("ask", AppConfig.NormalizeScheduledRemoteConsent(null));
            Assert.Equal("ask", AppConfig.NormalizeScheduledRemoteConsent(""));
            Assert.Equal("ask", AppConfig.NormalizeScheduledRemoteConsent("unknown"));
            Assert.Equal("always", AppConfig.NormalizeScheduledRemoteConsent(" ALWAYS "));
            Assert.Equal("never", AppConfig.NormalizeScheduledRemoteConsent("Never"));
            Assert.Equal("ask", AppConfig.NormalizeScheduledRemoteConsent("Ask"));
        }

        [Fact]
        public void DeclareScheduleCapabilityFollowsScheduledWorkerEnabledOnModern()
        {
            var cfg = new AppConfig();
            Assert.False(cfg.DeclareScheduleCapability);
            cfg.ScheduledWorkerEnabled = true;
            Assert.True(cfg.DeclareScheduleCapability);
        }

        [Fact]
        public void ExchangeAccountDialogFacadeForwardsDeclareSchedule()
        {
            var entry = new ExchangeAccountEntry
            {
                Host = "nas.example.org",
                Port = 22022,
                Login = "alice",
                CommandCapable = true,
                ScheduleCapable = false,
                Features = { ExchangeWire.FeatureSchedule },
            };
            using var dlg = new ExchangeAccountDialog("English", new[] { entry }, entry, declareSchedule: true);
            System.Reflection.FieldInfo? field = typeof(ExchangeAccountDialog).GetField(
                "_declareSchedule", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.NotNull(field);
            Assert.True((bool)field!.GetValue(dlg)!);
        }

        private static ExchangeFrame DecodeJson(string json)
            => ExchangeWire.Decode(Encoding.UTF8.GetBytes(json));
    }
}
