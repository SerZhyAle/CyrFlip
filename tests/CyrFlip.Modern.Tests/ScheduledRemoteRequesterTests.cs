using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CyrFlip;
using CyrFlip.Modern.Host;
using Sza.ScheduledKit;
using Xunit;

namespace CyrFlip.Modern.Tests
{
    public sealed class ScheduledRemoteRequesterTests
    {
        // Deterministic P-256 test scalars (RFC 9180 A.3 style; not secrets).
        private const string RequesterScalarHex = "f4ec9b33b792c372c1d2c566383440102e54a1f6d73c9d9566e22d44e119a312";
        private const string ResponderScalarHex = "4612c550263fc8ad58375df3f557aac531d26850903e55a9f23f21d8534e8ac8";

        private static byte[] Hex(string hex)
        {
            var bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
                bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return bytes;
        }

        private static ExchangeFrame DecodeFrame(ExchangeMembers members)
        {
            byte[] encoded = ExchangeWire.Encode(members);
            byte[] jsonBytes = new byte[encoded.Length - 4];
            Buffer.BlockCopy(encoded, 4, jsonBytes, 0, jsonBytes.Length);
            return ExchangeWire.Decode(jsonBytes);
        }

        private static ExchangeAccountEntry MakeEntry(string id, string deviceId, params (string Id, string Kem)[] trusted)
        {
            var entry = new ExchangeAccountEntry
            {
                Id = id,
                DeviceId = deviceId,
            };
            foreach (var (tid, kem) in trusted)
                entry.TrustedKeys[tid] = kem;
            return entry;
        }

        private static string NewRequestId() => Guid.NewGuid().ToString("N");

        [Fact]
        public async Task RoundTrip_SealsRequestAndOpensAuthenticatedAnswer()
        {
            using ExchangeDeviceKey requesterPreview = ExchangeDeviceKey.FromPrivateScalar(Hex(RequesterScalarHex));
            using ExchangeDeviceKey responderKey = ExchangeDeviceKey.FromPrivateScalar(Hex(ResponderScalarHex));

            ExchangeAccountEntry entry = MakeEntry("acc1", "dev-req", ("dev-ans", responderKey.PublicKemBase64Url));
            var peer = new ExchangePeer
            {
                DeviceId = "dev-ans",
                Name = "Responder",
                Online = true,
                ScheduleCapable = true,
                Kem = responderKey.PublicKemBase64Url,
            };

            CyrFlipScheduledRemoteSender? sender = null;
            sender = new CyrFlipScheduledRemoteSender(
                findTarget: id => id == "dev-ans" ? (entry, peer) : null,
                loadDeviceKey: _ => ExchangeDeviceKey.FromPrivateScalar(Hex(RequesterScalarHex)),
                sendFrame: (entryId, members) =>
                {
                    ExchangeFrame sent = DecodeFrame(members);
                    string reqId = sent.Str("requestId");
                    string reqBox = sent.JsonOf("box");

                    bool opened = ExchangeE2e.TryOpenBox(
                        ExchangeWire.ScheduleRequestContext(reqId),
                        reqBox,
                        "dev-ans",
                        responderKey,
                        from => from == "dev-req" ? requesterPreview.PublicKem : null,
                        out byte[]? clearReq,
                        out byte[]? ck,
                        out _);
                    ExchangeE2e.Wipe(ck);
                    Assert.True(opened);
                    Assert.Contains("\"verb\":\"list\"", Encoding.UTF8.GetString(clearReq!));

                    string resultBox = ExchangeE2e.SealBox(
                        ExchangeWire.ScheduleResultContext(reqId),
                        Encoding.UTF8.GetBytes("{\"v\":1,\"outcome\":\"ok\",\"items\":[]}"),
                        "dev-ans",
                        responderKey,
                        new[] { new ExchangeE2eRecipient("dev-req", requesterPreview.PublicKem) },
                        out byte[] ack);
                    ExchangeE2e.Wipe(ack);

                    sender!.HandleResult(entryId, "dev-ans", reqId, resultBox, "");
                    return true;
                },
                timeout: TimeSpan.FromSeconds(5));

            ScheduledRemoteSendResult result = await sender.SendAsync(
                "dev-ans",
                NewRequestId(),
                "{\"v\":1,\"verb\":\"list\"}",
                CancellationToken.None);

            Assert.True(result.Answered);
            Assert.Equal("{\"v\":1,\"outcome\":\"ok\",\"items\":[]}", result.AnswerJson);
        }

        [Theory]
        [InlineData(ExchangeCodes.NotPermitted)]
        [InlineData(ExchangeCodes.Unavailable)]
        [InlineData(ExchangeCodes.Unsupported)]
        public async Task ClearServerRefusal_ReturnsFailedReason(string reason)
        {
            using ExchangeDeviceKey responderPreview = ExchangeDeviceKey.FromPrivateScalar(Hex(ResponderScalarHex));
            ExchangeAccountEntry entry = MakeEntry("acc1", "dev-req", ("dev-ans", responderPreview.PublicKemBase64Url));
            var peer = new ExchangePeer { DeviceId = "dev-ans", Online = true, ScheduleCapable = true };

            CyrFlipScheduledRemoteSender? sender = null;
            sender = new CyrFlipScheduledRemoteSender(
                findTarget: id => id == "dev-ans" ? (entry, peer) : null,
                loadDeviceKey: _ => ExchangeDeviceKey.FromPrivateScalar(Hex(RequesterScalarHex)),
                sendFrame: (entryId, members) =>
                {
                    ExchangeFrame sent = DecodeFrame(members);
                    sender!.HandleResult(entryId, "", sent.Str("requestId"), "", reason);
                    return true;
                },
                timeout: TimeSpan.FromSeconds(5));

            ScheduledRemoteSendResult result = await sender.SendAsync(
                "dev-ans",
                NewRequestId(),
                "{\"v\":1,\"verb\":\"list\"}",
                CancellationToken.None);

            Assert.False(result.Answered);
            Assert.Equal(reason, result.Reason);
        }

        [Fact]
        public async Task MovedBox_FailsContextBinding()
        {
            using ExchangeDeviceKey requesterPreview = ExchangeDeviceKey.FromPrivateScalar(Hex(RequesterScalarHex));
            using ExchangeDeviceKey responderKey = ExchangeDeviceKey.FromPrivateScalar(Hex(ResponderScalarHex));
            ExchangeAccountEntry entry = MakeEntry("acc1", "dev-req", ("dev-ans", responderKey.PublicKemBase64Url));
            var peer = new ExchangePeer { DeviceId = "dev-ans", Online = true, ScheduleCapable = true };

            CyrFlipScheduledRemoteSender? sender = null;
            sender = new CyrFlipScheduledRemoteSender(
                findTarget: id => id == "dev-ans" ? (entry, peer) : null,
                loadDeviceKey: _ => ExchangeDeviceKey.FromPrivateScalar(Hex(RequesterScalarHex)),
                sendFrame: (entryId, members) =>
                {
                    ExchangeFrame sent = DecodeFrame(members);
                    string reqId = sent.Str("requestId");
                    string wrongBox = ExchangeE2e.SealBox(
                        ExchangeWire.ScheduleResultContext(NewRequestId()),
                        Encoding.UTF8.GetBytes("{\"v\":1,\"outcome\":\"ok\"}"),
                        "dev-ans",
                        responderKey,
                        new[] { new ExchangeE2eRecipient("dev-req", requesterPreview.PublicKem) },
                        out byte[] ck);
                    ExchangeE2e.Wipe(ck);
                    sender!.HandleResult(entryId, "dev-ans", reqId, wrongBox, "");
                    return true;
                },
                timeout: TimeSpan.FromSeconds(5));

            ScheduledRemoteSendResult result = await sender.SendAsync(
                "dev-ans",
                NewRequestId(),
                "{\"v\":1,\"verb\":\"list\"}",
                CancellationToken.None);

            Assert.False(result.Answered);
            Assert.Equal(ExchangeCodes.SealedFailed, result.Reason);
        }

        [Fact]
        public async Task MissingTrustedKey_RefusesWithoutSending()
        {
            ExchangeAccountEntry entry = MakeEntry("acc1", "dev-req");
            var peer = new ExchangePeer { DeviceId = "dev-ans", Online = true, ScheduleCapable = true };
            bool sentAny = false;

            using var sender = new CyrFlipScheduledRemoteSender(
                findTarget: id => id == "dev-ans" ? (entry, peer) : null,
                loadDeviceKey: _ => ExchangeDeviceKey.FromPrivateScalar(Hex(RequesterScalarHex)),
                sendFrame: (_, _) => { sentAny = true; return true; },
                timeout: TimeSpan.FromSeconds(5));

            ScheduledRemoteSendResult result = await sender.SendAsync(
                "dev-ans",
                NewRequestId(),
                "{\"v\":1,\"verb\":\"list\"}",
                CancellationToken.None);

            Assert.False(sentAny);
            Assert.False(result.Answered);
            Assert.Equal(ExchangeCodes.E2eMissing, result.Reason);
        }

        [Fact]
        public async Task NoAnswer_TimesOut()
        {
            using ExchangeDeviceKey responderPreview = ExchangeDeviceKey.FromPrivateScalar(Hex(ResponderScalarHex));
            ExchangeAccountEntry entry = MakeEntry("acc1", "dev-req", ("dev-ans", responderPreview.PublicKemBase64Url));
            var peer = new ExchangePeer { DeviceId = "dev-ans", Online = true, ScheduleCapable = true };

            using var sender = new CyrFlipScheduledRemoteSender(
                findTarget: id => id == "dev-ans" ? (entry, peer) : null,
                loadDeviceKey: _ => ExchangeDeviceKey.FromPrivateScalar(Hex(RequesterScalarHex)),
                sendFrame: (_, _) => true,
                timeout: TimeSpan.FromMilliseconds(100));

            ScheduledRemoteSendResult result = await sender.SendAsync(
                "dev-ans",
                NewRequestId(),
                "{\"v\":1,\"verb\":\"list\"}",
                CancellationToken.None);

            Assert.False(result.Answered);
            Assert.Equal(ExchangeCodes.Timeout, result.Reason);
        }

        [Fact]
        public void ListDevices_FiltersToOtherScheduleCapablePeers()
        {
            ExchangeAccountEntry entry = MakeEntry("acc1", "self");
            IReadOnlyList<ExchangePeer> peers = new[]
            {
                new ExchangePeer { DeviceId = "self", Name = "Me", Online = true, ScheduleCapable = true },
                new ExchangePeer { DeviceId = "no-sched", Name = "Other", Online = true, ScheduleCapable = false },
                new ExchangePeer { DeviceId = "offline", Name = "Laptop", Online = false, ScheduleCapable = true },
                new ExchangePeer { DeviceId = "online", Name = "Desktop", Online = true, ScheduleCapable = true },
            };

            IReadOnlyList<ScheduledRemoteDevice> devices = CyrFlipScheduledRemoteSender.ListDevices(
                new[] { entry },
                _ => peers);

            Assert.Equal(2, devices.Count);
            Assert.Equal("online", devices[0].DeviceId);
            Assert.True(devices[0].Online);
            Assert.Equal("offline", devices[1].DeviceId);
            Assert.False(devices[1].Online);
        }

        public static IEnumerable<object[]> ItemFuRows() => new[]
        {
            new object[] { ExchangeCodes.Unavailable,
                "The other device is not available right now. A schedule can be asked of it only while it is online.",
                "Другое устройство сейчас недоступно. Расписание можно запросить у него, только пока оно в сети.",
                "Інший пристрій зараз недоступний. Розклад можна запросити в нього, лише поки він у мережі." },
            new object[] { ExchangeCodes.NotPermitted,
                "The other device does not take schedules from other devices. Turn this on in its settings.",
                "Другое устройство не принимает расписания от других устройств. Включите это в его настройках.",
                "Інший пристрій не приймає розклади від інших пристроїв. Увімкніть це в його налаштуваннях." },
            new object[] { ExchangeCodes.Unsupported,
                "The other device cannot do this: it takes no schedules from other devices, or it does not run this kind of schedule.",
                "Другое устройство не может это сделать: оно не принимает расписания от других устройств или не выполняет такой вид расписания.",
                "Інший пристрій не може цього зробити: він не приймає розклади від інших пристроїв або не виконує такого виду розкладу." },
            new object[] { ExchangeCodes.Declined,
                "The other device did not accept this request.",
                "Другое устройство не приняло этот запрос.",
                "Інший пристрій не прийняв цей запит." },
            new object[] { ExchangeCodes.InvalidPayload,
                "The other device could not use this schedule: a part of it is missing, out of range or not understood.",
                "Другое устройство не смогло использовать это расписание: какая-то его часть отсутствует, выходит за допустимые пределы или не понята.",
                "Інший пристрій не зміг використати цей розклад: якась його частина відсутня, виходить за допустимі межі або незрозуміла." },
            new object[] { ExchangeCodes.NotFound,
                "The other device does not have this schedule or this folder.",
                "У другого устройства нет этого расписания или этой папки.",
                "В іншого пристрою немає цього розкладу або цієї папки." },
            new object[] { ExchangeCodes.PinRequired,
                "A folder of this schedule is locked with a PIN that the other device does not keep. Open the folder on that device once and enter the PIN there.",
                "Папка из этого расписания закрыта PIN-кодом, которого нет у другого устройства. Откройте папку на том устройстве один раз и введите PIN-код там.",
                "Папка з цього розкладу закрита PIN-кодом, якого немає в іншого пристрою. Відкрийте папку на тому пристрої один раз і введіть PIN-код там." },
            new object[] { ExchangeCodes.Timeout,
                "The other device did not answer in time. If it is waiting for a confirmation, confirm it on that device.",
                "Другое устройство не ответило вовремя. Если оно ждёт подтверждения, подтвердите на том устройстве.",
                "Інший пристрій не відповів вчасно. Якщо він чекає підтвердження, підтвердіть на тому пристрої." },
        };

        [Theory]
        [MemberData(nameof(ItemFuRows))]
        public void ItemFuRows_MatchContractInEnglishRussianUkrainian(string code, string en, string ru, string uk)
        {
            Assert.Equal(en, ExchangeMessages.Describe(code, ExchangeContext.Schedule, s => s).What);
            Assert.Equal(ru, ExchangeMessages.Describe(code, ExchangeContext.Schedule, s => Localization.Translate("Русский", s)).What);
            Assert.Equal(uk, ExchangeMessages.Describe(code, ExchangeContext.Schedule, s => Localization.Translate("Українська", s)).What);
        }
    }
}
