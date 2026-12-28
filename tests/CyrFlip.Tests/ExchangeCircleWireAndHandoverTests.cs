using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CyrFlip;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>
    /// End-to-end wire, listener rotation, join/remove, <c>password-change keepDevices</c>, and same-PC
    /// named-pipe handover tests for <c>DEVICE-EXCHANGE</c> 1.43 section 67 (<c>CYRFLP-0601</c>).
    /// </summary>
    [Collection("ExchangeSecrets")]
    public sealed class ExchangeCircleWireAndHandoverTests : IDisposable
    {
        private readonly InMemorySecretStore _secrets = new InMemorySecretStore();
        private readonly InMemoryCircleSecretStore _circleSecrets = new InMemoryCircleSecretStore();
        private readonly FakeExchangeServer _server = new FakeExchangeServer().EnableCircle();
        private readonly FakeAccount _alice;

        public ExchangeCircleWireAndHandoverTests()
        {
            ExchangeSecrets.Use(_secrets);
            ExchangeCircleSecrets.Use(_circleSecrets);
            _alice = _server.AddAccount("alice");
        }

        public void Dispose()
        {
            ExchangeSecrets.Use(null);
            ExchangeCircleSecrets.Use(null);
        }

        private ExchangeClient Client() => new ExchangeClient(_server, "26.12.27.1800");

        private ExchangePin Pin => new ExchangePin(_server.Leaf, _server.Key);

        private async Task<ExchangeAccountEntry> EnrollAsync(string name, string login = "alice")
        {
            ExchangeOutcome<ExchangeAccountEntry> res = await ExchangeEnrollment.JoinAsync(Client(), new ExchangeJoinRequest
            {
                Host = "exchange.example.net",
                Port = 22022,
                Pin = Pin,
                Login = login,
                Password = "Passw0rdTest",
                DeviceName = name,
            }, null, CancellationToken.None);
            Assert.True(res.Ok, res.Code);
            return res.Value!;
        }

        private static byte[] RandomBytes(int size)
        {
            var buf = new byte[size];
            ExchangeE2e.FillRandom(buf);
            return buf;
        }

        private static async Task WaitForAsync(Func<bool> condition, int timeoutMs = 4000)
        {
            int waited = 0;
            while (waited < timeoutMs)
            {
                if (condition()) return;
                await Task.Delay(20).ConfigureAwait(false);
                waited += 20;
            }
            Assert.True(condition());
        }

        [Fact]
        public void AccountEntryPersistsCircleCapableOnlyWhenTrue()
        {
            var oldEntry = new ExchangeAccountEntry { Host = "h.example", CircleCapable = false };
            string oldJson = ExchangeAccountEntry.SerializeList(new[] { oldEntry });
            Assert.DoesNotContain("\"circle\"", oldJson);
            Assert.False(ExchangeAccountEntry.DeserializeList(oldJson)[0].CircleCapable);

            var newEntry = new ExchangeAccountEntry { Host = "h.example", CircleCapable = true };
            string newJson = ExchangeAccountEntry.SerializeList(new[] { newEntry });
            Assert.Contains("\"circle\":true", newJson);
            Assert.True(ExchangeAccountEntry.DeserializeList(newJson)[0].CircleCapable);
        }

        [Fact]
        public async Task EnrollSetsCircleCapableAndLegacyServerWithoutCircleRefusesFrames()
        {
            var legacyServer = new FakeExchangeServer(); // no "circle" feature
            legacyServer.AddAccount("bob");
            ExchangeClient legacyClient = new ExchangeClient(legacyServer, "26.12.27.1800");
            ExchangeOutcome<ExchangeAccountEntry> joined = await ExchangeEnrollment.JoinAsync(legacyClient, new ExchangeJoinRequest
            {
                Host = "exchange.example.net",
                Port = 22022,
                Pin = new ExchangePin(legacyServer.Leaf, legacyServer.Key),
                Login = "bob",
                Password = "Passw0rdTest",
                DeviceName = "PC",
            }, null, CancellationToken.None);
            Assert.True(joined.Ok, joined.Code);
            Assert.True(joined.Value!.CircleCapable);

            using ExchangeSession s = (await legacyClient.OpenAsync(joined.Value, CancellationToken.None)).Value!;
            Assert.False(s.Welcome.SupportsCircle);
            ExchangeOutcome<bool> recPut = await legacyClient.CircleRecordPutAsync(s, null, CancellationToken.None);
            Assert.False(recPut.Ok);
            Assert.Equal(ExchangeCodes.Unavailable, recPut.Code);
            Assert.DoesNotContain("circle-record-put", legacyServer.Seen);
        }

        [Fact]
        public async Task BootstrapAndEndpointChangeRepublishUpdateTag()
        {
            ExchangeAccountEntry a = await EnrollAsync("A");
            using ExchangeDeviceKey keyA = ExchangeClipboardService.LoadDeviceKey(a)!;

            string tag1;
            using (ExchangeSession s = (await Client().OpenAsync(a, CancellationToken.None)).Value!)
            {
                Assert.True(s.Welcome.SupportsCircle);
                ExchangeOutcome<ExchangeCircleRecord> boot = await ExchangeCircleWorkflow.BootstrapAsync(
                    Client(), s, a, keyA, _circleSecrets, CancellationToken.None);
                Assert.True(boot.Ok, boot.Code);
                Assert.Equal(1U, boot.Value!.Epoch);
                tag1 = boot.Value.Tag;
            }

            _server.PublicEndpoint = "new-host.example.net:22443";
            using (ExchangeSession s = (await Client().OpenAsync(a, CancellationToken.None)).Value!)
            {
                ExchangeOutcome<bool> republished = await ExchangeCircleWorkflow.RepublishTagIfEndpointChangedAsync(
                    Client(), s, a, keyA, _circleSecrets, "exchange.example.net:22022", CancellationToken.None);
                Assert.True(republished.Ok, republished.Code);
                Assert.True(republished.Value);

                FakeDevice stored = _alice.Devices.Single(d => d.DeviceId == a.DeviceId);
                Assert.NotNull(stored.Circle);
                Assert.NotEqual(tag1, stored.Circle!.Tag);

                byte[] expectedScope = ExchangeCircle.ServerScopeBytes("new-host.example.net:22443", "alice");
                byte[] circleSecret = ExchangeE2e.Base64UrlDecode(_circleSecrets.Load(a.Id)!.CircleSecret)!;
                Assert.True(ExchangeCircle.VerifyMember(circleSecret, stored.Circle.Id, 1U, expectedScope,
                    a.DeviceId, a.DeviceKem, new[] { ExchangeWire.CapabilityE2e, ExchangeWire.CapabilityCircle },
                    stored.Circle, isKeyChanged: false, out _));
            }
        }

        [Fact]
        public async Task QrLinkJoinFlowEnforcesBoundsAndCompletesOverFakeServer()
        {
            // Valid leaf pin format (SHA256: + 43 standard base64 chars) so FMSLINK1: Format accepts it.
            _server.Leaf = ExchangeTrust.LeafPin(new byte[] { 1, 2, 3, 4 });
            ExchangeAccountEntry inviter = await EnrollAsync("Inviter");
            ExchangeAccountEntry joiner = await EnrollAsync("Joiner");
            using ExchangeDeviceKey invKey = ExchangeClipboardService.LoadDeviceKey(inviter)!;
            using ExchangeDeviceKey joinKey = ExchangeClipboardService.LoadDeviceKey(joiner)!;

            var inviterLinkSession = new ExchangeCircleLinkSession();
            long nowUnix = 1766850000;

            using ExchangeSession invSession = (await Client().OpenAsync(inviter, CancellationToken.None)).Value!;
            using ExchangeSession joinSession = (await Client().OpenAsync(joiner, CancellationToken.None)).Value!;

            Assert.True((await ExchangeCircleWorkflow.BootstrapAsync(Client(), invSession, inviter, invKey, _circleSecrets, CancellationToken.None)).Ok);

            // Max 5 pending links enforced.
            var createdLinks = new List<ExchangeCircleLinkData>();
            for (int i = 0; i < ExchangeCircleLink.MaxPendingLinks; i++)
            {
                Assert.True(inviterLinkSession.TryCreateLink(inviter, invSession.Welcome, invKey, "HYEDM9W" + i, nowUnix, nowUnix + 600,
                    out ExchangeCircleLinkData? link, out string text, out string reason), reason);
                Assert.StartsWith("FMSLINK1:", text);
                createdLinks.Add(link!);
            }
            Assert.False(inviterLinkSession.TryCreateLink(inviter, invSession.Welcome, invKey, "HYEDM9WZ", nowUnix, nowUnix + 600,
                out _, out _, out string capReason));
            Assert.Equal("too-many-pending", capReason);

            ExchangeCircleLinkData chosen = createdLinks[0];
            byte[] scope = ExchangeCircleWorkflow.ScopeBytesOf(inviter, invSession.Welcome);
            byte[] linkIdRaw = ExchangeE2e.Base64UrlDecode(chosen.LinkId)!;
            byte[] linkSecretRaw = ExchangeE2e.Base64UrlDecode(chosen.LinkSecret)!;
            byte[] ikRaw = ExchangeE2e.Base64UrlDecode(chosen.InviterKemSha256)!;
            byte[] badProof = RandomBytes(32);

            List<ExchangePeer> dir = (await Client().ListAsync(invSession, CancellationToken.None)).Value!;
            for (int attempt = 0; attempt < ExchangeCircleLink.MaxInvalidAttempts - 1; attempt++)
            {
                ExchangeOutcome<string> bad = await inviterLinkSession.HandleJoinRequestAsync(Client(), invSession, inviter, invKey,
                    _circleSecrets, dir, joiner.DeviceId, chosen.LinkId, ExchangeE2e.Base64UrlEncode(badProof), nowUnix + 1, CancellationToken.None);
                Assert.False(bad.Ok);
                Assert.Equal("join-proof-mismatch", bad.Code);
            }
            ExchangeOutcome<string> burned = await inviterLinkSession.HandleJoinRequestAsync(Client(), invSession, inviter, invKey,
                _circleSecrets, dir, joiner.DeviceId, chosen.LinkId, ExchangeE2e.Base64UrlEncode(badProof), nowUnix + 2, CancellationToken.None);
            Assert.False(burned.Ok);
            Assert.Equal("link-burned", burned.Code);

            // Expired link rejected.
            ExchangeCircleLinkData expiredLink = createdLinks[1];
            byte[] expProof = ExchangeCircleLink.ComputeJoinProof(
                ExchangeE2e.Base64UrlDecode(expiredLink.LinkSecret)!, ExchangeE2e.Base64UrlDecode(expiredLink.LinkId)!,
                scope, inviter.DeviceId, ikRaw, joiner.DeviceId, joinKey.PublicKem);
            ExchangeOutcome<string> expRes = await inviterLinkSession.HandleJoinRequestAsync(Client(), invSession, inviter, invKey,
                _circleSecrets, dir, joiner.DeviceId, expiredLink.LinkId, ExchangeE2e.Base64UrlEncode(expProof), nowUnix + 601, CancellationToken.None);
            Assert.False(expRes.Ok);
            Assert.Equal("link-expired", expRes.Code);

            // Valid link succeeds once, second reuse is refused.
            ExchangeCircleLinkData validLink = createdLinks[2];
            byte[] validProof = ExchangeCircleLink.ComputeJoinProof(
                ExchangeE2e.Base64UrlDecode(validLink.LinkSecret)!, ExchangeE2e.Base64UrlDecode(validLink.LinkId)!,
                scope, inviter.DeviceId, ikRaw, joiner.DeviceId, joinKey.PublicKem);
            Assert.True((await Client().CircleJoinRequestAsync(joinSession, inviter.DeviceId, validLink.LinkId, ExchangeE2e.Base64UrlEncode(validProof), CancellationToken.None)).Ok);
            ExchangeOutcome<string> boxPut = await inviterLinkSession.HandleJoinRequestAsync(Client(), invSession, inviter, invKey,
                _circleSecrets, dir, joiner.DeviceId, validLink.LinkId, ExchangeE2e.Base64UrlEncode(validProof), nowUnix + 10, CancellationToken.None);
            Assert.True(boxPut.Ok, boxPut.Code);

            ExchangeOutcome<string> reused = await inviterLinkSession.HandleJoinRequestAsync(Client(), invSession, inviter, invKey,
                _circleSecrets, dir, joiner.DeviceId, validLink.LinkId, ExchangeE2e.Base64UrlEncode(validProof), nowUnix + 11, CancellationToken.None);
            Assert.False(reused.Ok);
            Assert.Equal("link-consumed", reused.Code);

            ExchangeOutcome<ExchangeCircleBoxQueue> queue = await Client().CircleBoxListAsync(joinSession, 0, CancellationToken.None);
            Assert.True(queue.Ok, queue.Code);
            ExchangeCircleBoxRecord rec = Assert.Single(queue.Value!.Records);
            ExchangeOutcome<ExchangeCircleRecord> completed = await ExchangeCircleWorkflow.CompleteLinkJoinAsync(
                Client(), joinSession, joiner, joinKey, _circleSecrets, validLink, rec, CancellationToken.None);
            Assert.True(completed.Ok, completed.Code);
            Assert.Equal(_circleSecrets.Load(inviter.Id)!.CircleSecret, _circleSecrets.Load(joiner.Id)!.CircleSecret);
            Assert.Equal(1U, _circleSecrets.Load(joiner.Id)!.Epoch);
            Assert.Empty(_alice.CircleBoxes);
        }

        [Fact]
        public async Task SasJoinFlowMatchesDigitsEnforcesLimitsAndCompletes()
        {
            using var stepCts = new CancellationTokenSource(3000);
            CancellationToken ct = stepCts.Token;
            ExchangeAccountEntry approver = await EnrollAsync("Approver");
            ExchangeAccountEntry joiner = await EnrollAsync("Joiner");
            using ExchangeDeviceKey appKey = ExchangeClipboardService.LoadDeviceKey(approver)!;
            using ExchangeDeviceKey joinKey = ExchangeClipboardService.LoadDeviceKey(joiner)!;

            using ExchangeSession appSession = (await Client().OpenAsync(approver, ct)).Value!;
            using ExchangeSession joinSession = (await Client().OpenAsync(joiner, ct)).Value!;
            ExchangeOutcome<ExchangeCircleRecord> boot = await ExchangeCircleWorkflow.BootstrapAsync(Client(), appSession, approver, appKey, _circleSecrets, ct);
            Assert.True(boot.Ok, "boot:" + boot.Code);

            byte[] scope = ExchangeCircleWorkflow.ScopeBytesOf(approver, appSession.Welcome);
            var approverSas = new ExchangeCircleSasApproverSession();
            var joinerSas = new ExchangeCircleSasJoinerSession();
            long t = 1766850000;

            string commit = joinerSas.Start(approver.DeviceId, scope, joiner.DeviceId, joinKey.PublicKem, t);
            Assert.True(approverSas.TryAcceptStart(joinerSas.SessionId, joiner.DeviceId, joinKey.PublicKem, commit, t + 1, out string nonceA, out string startErr), startErr);
            // Second active prompt blocked.
            Assert.False(approverSas.TryAcceptStart(ExchangeEnrollment.NewDeviceId(), joiner.DeviceId, joinKey.PublicKem, commit, t + 2, out _, out string busyErr));
            Assert.Equal("busy", busyErr);

            Assert.True(joinerSas.TryAccept(joinerSas.SessionId, approver.DeviceId, nonceA, scope, appKey.PublicKem, joiner.DeviceId, joinKey.PublicKem,
                t + 2, out string nonceB, out string joinerCode, out string acceptErr), acceptErr);
            // Duplicate accept refused.
            Assert.False(joinerSas.TryAccept(joinerSas.SessionId, approver.DeviceId, nonceA, scope, appKey.PublicKem, joiner.DeviceId, joinKey.PublicKem,
                t + 3, out _, out _, out string dupErr));
            Assert.Equal("already-accepted", dupErr);

            Assert.True(approverSas.TryHandleReveal(joinerSas.SessionId, joiner.DeviceId, scope, approver.DeviceId, appKey.PublicKem, nonceB,
                t + 3, out string approverCode, out string revealErr), revealErr);
            Assert.Equal(joinerCode, approverCode);
            Assert.Matches(@"^\d{3} \d{3}$", approverCode);
            // Second reveal refused.
            Assert.False(approverSas.TryHandleReveal(joinerSas.SessionId, joiner.DeviceId, scope, approver.DeviceId, appKey.PublicKem, nonceB,
                t + 4, out _, out string secondRevealErr));
            Assert.Equal("mismatch", secondRevealErr);

            ExchangeOutcome<string> put = await approverSas.ConfirmAsync(Client(), appSession, approver, appKey, _circleSecrets,
                joinerSas.SessionId, t + 5, ct);
            Assert.True(put.Ok, "put:" + put.Code);

            ExchangeOutcome<ExchangeCircleBoxQueue> listRes = await Client().CircleBoxListAsync(joinSession, 0, ct);
            Assert.True(listRes.Ok, "list:" + listRes.Code);
            ExchangeOutcome<ExchangeCircleRecord> done = await joinerSas.CompleteFromBoxAsync(
                Client(), joinSession, joiner, joinKey, _circleSecrets, Assert.Single(listRes.Value!.Records), ct);
            Assert.True(done.Ok, "done:" + done.Code);
            Assert.Equal(_circleSecrets.Load(approver.Id)!.CircleSecret, _circleSecrets.Load(joiner.Id)!.CircleSecret);

            // Cooldown after mismatch (60 s) and 3-per-10-min limit on approver.
            var limited = new ExchangeCircleSasApproverSession();
            string c1 = new ExchangeCircleSasJoinerSession().Start(approver.DeviceId, scope, joiner.DeviceId, joinKey.PublicKem, t);
            string sid1 = ExchangeEnrollment.NewDeviceId();
            Assert.True(limited.TryAcceptStart(sid1, joiner.DeviceId, joinKey.PublicKem, c1, t, out _, out _));
            Assert.False(limited.TryHandleReveal(sid1, joiner.DeviceId, scope, approver.DeviceId, appKey.PublicKem,
                ExchangeE2e.Base64UrlEncode(RandomBytes(32)), t + 1, out _, out string mismatchReason));
            Assert.Equal("mismatch", mismatchReason);
            Assert.False(limited.TryAcceptStart(ExchangeEnrollment.NewDeviceId(), joiner.DeviceId, joinKey.PublicKem, c1, t + 30, out _, out string coolErr));
            Assert.Equal("rate-limited", coolErr);
            Assert.True(limited.TryAcceptStart(ExchangeEnrollment.NewDeviceId(), joiner.DeviceId, joinKey.PublicKem, c1, t + 62, out _, out _));
            limited.Abort("", t + 62); // active stays
        }

        [Fact]
        public async Task ServerInjectedRogueDeviceIsIgnoredAndItsForgedRotationBoxIsRejected()
        {
            ExchangeAccountEntry memberA = await EnrollAsync("A");
            ExchangeAccountEntry memberB = await EnrollAsync("B");
            ExchangeAccountEntry rogue = await EnrollAsync("Rogue");
            using ExchangeDeviceKey keyA = ExchangeClipboardService.LoadDeviceKey(memberA)!;
            using ExchangeDeviceKey keyB = ExchangeClipboardService.LoadDeviceKey(memberB)!;
            using ExchangeDeviceKey keyR = ExchangeClipboardService.LoadDeviceKey(rogue)!;

            // Bootstrap A and share circle state with B (simulating a previously linked pair).
            using (ExchangeSession sA = (await Client().OpenAsync(memberA, CancellationToken.None)).Value!)
            using (ExchangeSession sB = (await Client().OpenAsync(memberB, CancellationToken.None)).Value!)
            {
                ExchangeOutcome<ExchangeCircleRecord> boot = await ExchangeCircleWorkflow.BootstrapAsync(Client(), sA, memberA, keyA, _circleSecrets, CancellationToken.None);
                Assert.True(boot.Ok, boot.Code);
                ExchangeCircleSecret stateA = _circleSecrets.Load(memberA.Id)!;
                stateA.VerifiedMemberIds.Add(memberB.DeviceId);
                _circleSecrets.Save(memberA.Id, stateA);
                ExchangeCircleWorkflow.TryPinKey(memberA, memberB.DeviceId, memberB.DeviceKem);
                ExchangeCircleWorkflow.TryPinKey(memberB, memberA.DeviceId, memberA.DeviceKem);
                var stateB = new ExchangeCircleSecret
                {
                    CircleId = stateA.CircleId,
                    CircleSecret = stateA.CircleSecret,
                    Epoch = 1U,
                    VerifiedMemberIds = new List<string> { memberA.DeviceId },
                };
                _circleSecrets.Save(memberB.Id, stateB);
                ExchangeCircleRecord recB = ExchangeCircleWorkflow.BuildOwnRecord(stateB, ExchangeCircleWorkflow.ScopeBytesOf(memberB, sB.Welcome), memberB.DeviceId, keyB.PublicKem);
                Assert.True((await Client().CircleRecordPutAsync(sB, recB, CancellationToken.None)).Ok);
            }

            // Server injects rogue device with a bogus circle.tag and queues a forged epoch 2 box from rogue to B.
            FakeDevice rogueDev = _alice.Devices.Single(d => d.DeviceId == rogue.DeviceId);
            rogueDev.Circle = new ExchangeCircleRecord
            {
                Version = 1,
                Id = _circleSecrets.Load(memberA.Id)!.CircleId,
                Epoch = 1U,
                Tag = ExchangeE2e.Base64UrlEncode(RandomBytes(32)),
            };
            var forgedPayload = new ExchangeCircleSecretPayload
            {
                Version = 1,
                CircleId = _circleSecrets.Load(memberA.Id)!.CircleId,
                Epoch = 2U,
                PrevEpoch = 1U,
                CircleSecret = ExchangeE2e.Base64UrlEncode(RandomBytes(32)),
                RemovedDeviceIds = new List<string> { memberA.DeviceId },
                IssuedAt = ExchangeCircleWorkflow.UtcIsoNow(),
            };
            string forgedBox = ExchangeCircleRotation.SealSecretBox(forgedPayload, rogue.DeviceId, keyR,
                new[] { new ExchangeE2eRecipient(memberB.DeviceId, keyB.PublicKem) }, out _);
            using (ExchangeSession sR = (await Client().OpenAsync(rogue, CancellationToken.None)).Value!)
            {
                Assert.True((await Client().CircleBoxPutAsync(sR, ExchangeEnrollment.NewDeviceId(),
                    ExchangeWire.CircleBoxKindSecret, "2", 2U, new[] { memberB.DeviceId }, forgedBox, CancellationToken.None)).Ok);
            }

            var rejected = new ConcurrentQueue<(string Hash8, string Reason)>();
            var host = new StubRemoteHost();
            using var listener = new ExchangeCommandListener(Client(), host, AppCommandManifest.Shipped,
                new RemoteControlRingFile(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".ring")));
            listener.CircleSecretStore = _circleSecrets;
            listener.CircleBoxRejected += (_, hash8, reason) => rejected.Enqueue((hash8, reason));
            listener.Update(new[] { memberB });

            await WaitForAsync(() => !rejected.IsEmpty);
            Assert.True(rejected.TryDequeue(out (string Hash8, string Reason) rej));
            Assert.Equal(8, rej.Hash8.Length);
            Assert.Equal("sender-not-member", rej.Reason);
            Assert.Equal(1U, _circleSecrets.Load(memberB.Id)!.Epoch);
            IReadOnlyList<ExchangePeer> verified = listener.CircleVerifiedPeers(memberB.Id);
            Assert.DoesNotContain(verified, p => p.DeviceId == rogue.DeviceId);
            Assert.Contains(verified, p => p.DeviceId == memberA.DeviceId);
        }

        [Fact]
        public async Task RemoveRevokesBeforeRotatingAndOfflineMemberPicksUpRotation()
        {
            ExchangeAccountEntry a = await EnrollAsync("A");
            ExchangeAccountEntry b = await EnrollAsync("B");
            ExchangeAccountEntry x = await EnrollAsync("X");
            LinkPairAndBootstrap(a, b, x);

            using (ExchangeSession sA = (await Client().OpenAsync(a, CancellationToken.None)).Value!)
            {
                foreach (ExchangeAccountEntry e in new[] { a, b, x })
                {
                    using ExchangeDeviceKey k = ExchangeClipboardService.LoadDeviceKey(e)!;
                    ExchangeCircleRecord rec = ExchangeCircleWorkflow.BuildOwnRecord(_circleSecrets.Load(e.Id)!,
                        ExchangeCircleWorkflow.ScopeBytesOf(e, sA.Welcome), e.DeviceId, k.PublicKem);
                    _alice.Devices.Single(d => d.DeviceId == e.DeviceId).Circle = rec;
                }
                _server.Seen.Clear();
                List<ExchangePeer> peers = (await Client().ListAsync(sA, CancellationToken.None)).Value!;
                using ExchangeDeviceKey keyA = ExchangeClipboardService.LoadDeviceKey(a)!;
                ExchangeOutcome<uint> removed = await ExchangeCircleWorkflow.RemoveMemberAsync(
                    Client(), sA, a, keyA, _circleSecrets,
                    x.DeviceId, peers, CancellationToken.None);
                Assert.True(removed.Ok, removed.Code);
                Assert.Equal(2U, removed.Value);

                int revokeIdx = _server.Seen.IndexOf("revoke");
                int boxPutIdx = _server.Seen.IndexOf("circle-box-put");
                Assert.True(revokeIdx >= 0 && boxPutIdx > revokeIdx, "revoke MUST precede circle-box-put");
                Assert.DoesNotContain(_alice.Devices, d => d.DeviceId == x.DeviceId);
            }

            // Offline member B connects later via resident listener and picks up epoch 2.
            var applied = new TaskCompletionSource<ExchangeCircleRotationResult>();
            using var listenerB = new ExchangeCommandListener(Client(), new StubRemoteHost(), AppCommandManifest.Shipped,
                new RemoteControlRingFile(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".ring")));
            listenerB.CircleSecretStore = _circleSecrets;
            listenerB.CircleRotationApplied += (_, res) => applied.TrySetResult(res);
            listenerB.Update(new[] { b });

            ExchangeCircleRotationResult got = await WaitTaskAsync(applied.Task);
            Assert.Equal(2U, got.Payload!.Epoch);
            Assert.Equal(_circleSecrets.Load(a.Id)!.CircleSecret, _circleSecrets.Load(b.Id)!.CircleSecret);
            Assert.Contains(x.DeviceId, _circleSecrets.Load(b.Id)!.EvictedDeviceIds);
            Assert.DoesNotContain(x.DeviceId, b.TrustedKeys.Keys);
            await WaitForAsync(() => _alice.CircleBoxes.Count == 0);
        }

        [Fact]
        public async Task ConcurrentTieBreakerAndLosingRemoverFollowUpRotationConverge()
        {
            ExchangeAccountEntry a = await EnrollAsync("A");
            ExchangeAccountEntry b = await EnrollAsync("B");
            ExchangeAccountEntry c = await EnrollAsync("C");
            ExchangeAccountEntry x = await EnrollAsync("X");
            ExchangeAccountEntry y = await EnrollAsync("Y");
            LinkPairAndBootstrap(a, b, c, x, y);

            using ExchangeDeviceKey keyA = ExchangeClipboardService.LoadDeviceKey(a)!;
            using ExchangeDeviceKey keyB = ExchangeClipboardService.LoadDeviceKey(b)!;
            using ExchangeDeviceKey keyC = ExchangeClipboardService.LoadDeviceKey(c)!;
            ExchangeCircleSecret baseState = _circleSecrets.Load(a.Id)!;

            string secretA = ExchangeE2e.Base64UrlEncode(RandomBytes(32));
            string secretB = ExchangeE2e.Base64UrlEncode(RandomBytes(32));
            string boxA = ExchangeCircleRotation.SealSecretBox(new ExchangeCircleSecretPayload
            {
                Version = 1, CircleId = baseState.CircleId, Epoch = 2U, PrevEpoch = 1U,
                CircleSecret = secretA, RemovedDeviceIds = new List<string> { x.DeviceId },
                IssuedAt = ExchangeCircleWorkflow.UtcIsoNow(),
            }, a.DeviceId, keyA, new[]
            {
                new ExchangeE2eRecipient(b.DeviceId, keyB.PublicKem),
                new ExchangeE2eRecipient(c.DeviceId, keyC.PublicKem),
            }, out byte[] hashA);

            string boxB = ExchangeCircleRotation.SealSecretBox(new ExchangeCircleSecretPayload
            {
                Version = 1, CircleId = baseState.CircleId, Epoch = 2U, PrevEpoch = 1U,
                CircleSecret = secretB, RemovedDeviceIds = new List<string> { y.DeviceId },
                IssuedAt = ExchangeCircleWorkflow.UtcIsoNow(),
            }, b.DeviceId, keyB, new[]
            {
                new ExchangeE2eRecipient(a.DeviceId, keyA.PublicKem),
                new ExchangeE2eRecipient(c.DeviceId, keyC.PublicKem),
            }, out byte[] hashB);

            bool aWins = ExchangeCircleRotation.CompareBoxHash(hashA, hashB) < 0;
            ExchangeAccountEntry loser = aWins ? b : a;
            ExchangeAccountEntry winner = aWins ? a : b;
            string loserSecret = aWins ? secretB : secretA;
            byte[] loserHash = aWins ? hashB : hashA;
            string loserRemoved = aWins ? y.DeviceId : x.DeviceId;
            string winnerBox = aWins ? boxA : boxB;
            string winnerRemoved = aWins ? x.DeviceId : y.DeviceId;

            // Loser holds its own E+1 rotation locally before seeing winner's smaller-boxHash E+1 box.
            ExchangeCircleSecret loserState = _circleSecrets.Load(loser.Id)!;
            loserState.CircleSecret = loserSecret;
            loserState.Epoch = 2U;
            loserState.EpochBoxHash = ExchangeCircle.ToLowerHex(loserHash);
            loserState.EvictedDeviceIds.Add(loserRemoved);
            loserState.VerifiedMemberIds.Remove(loserRemoved);
            _circleSecrets.Save(loser.Id, loserState);

            using (ExchangeSession sW = (await Client().OpenAsync(winner, CancellationToken.None)).Value!)
            {
                Assert.True((await Client().CircleBoxPutAsync(sW, ExchangeEnrollment.NewDeviceId(),
                    ExchangeWire.CircleBoxKindSecret, "2", 2U, new[] { loser.DeviceId }, winnerBox, CancellationToken.None)).Ok);
            }

            var applied = new TaskCompletionSource<ExchangeCircleRotationResult>();
            using var listenerLoser = new ExchangeCommandListener(Client(), new StubRemoteHost(), AppCommandManifest.Shipped,
                new RemoteControlRingFile(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".ring")));
            listenerLoser.CircleSecretStore = _circleSecrets;
            listenerLoser.CircleRotationApplied += (_, res) => applied.TrySetResult(res);
            listenerLoser.Update(new[] { loser });

            ExchangeCircleRotationResult res = await WaitTaskAsync(applied.Task);
            Assert.True(res.NeedsFollowUpRotation);

            await WaitForAsync(() => _circleSecrets.Load(loser.Id)!.Epoch == 3U);
            ExchangeCircleSecret after = _circleSecrets.Load(loser.Id)!;
            Assert.Contains(winnerRemoved, after.EvictedDeviceIds);
            Assert.Contains(loserRemoved, after.EvictedDeviceIds);
            Assert.Contains(_alice.CircleBoxes, bx => bx.Kind == ExchangeWire.CircleBoxKindSecret && bx.Epoch == 3U);
        }

        [Fact]
        public async Task PasswordChangeKeepDevicesPreservesOtherDevicesAndTag()
        {
            ExchangeAccountEntry a = await EnrollAsync("A");
            ExchangeAccountEntry b = await EnrollAsync("B");
            using ExchangeDeviceKey keyA = ExchangeClipboardService.LoadDeviceKey(a)!;

            using (ExchangeSession sA = (await Client().OpenAsync(a, CancellationToken.None)).Value!)
            {
                ExchangeCircleRecord rec = (await ExchangeCircleWorkflow.BootstrapAsync(Client(), sA, a, keyA, _circleSecrets, CancellationToken.None)).Value!;
                string tagBefore = rec.Tag;

                ExchangeOutcome<ExchangePasswordChanged> changedKeep = await Client().PasswordChangeAsync(
                    sA, "Passw0rdTest", "NewPassw0rd1", keepDevices: true, CancellationToken.None);
                Assert.True(changedKeep.Ok, changedKeep.Code);
                a.SaveSecret(new ExchangeSecret { Token = changedKeep.Value!.DeviceToken, DevicePrivate = a.LoadSecret()!.DevicePrivate });

                // Other device B remains valid and circle.tag is unchanged.
                using ExchangeSession sB = (await Client().OpenAsync(b, CancellationToken.None)).Value!;
                Assert.Equal(tagBefore, _alice.Devices.Single(d => d.DeviceId == a.DeviceId).Circle!.Tag);

                // keepDevices false omits the member on wire and signs out other device B.
                byte[] wire = ExchangeWire.Encode(ExchangeMembers.PasswordChange("NewPassw0rd1", "NewPassw0rd2", keepDevices: false));
                Assert.False(ExchangeWire.Decode(wire.Skip(4).ToArray()).Has("keepDevices"));

                ExchangeOutcome<ExchangePasswordChanged> changedDrop = await Client().PasswordChangeAsync(
                    sA, "NewPassw0rd1", "NewPassw0rd2", keepDevices: false, CancellationToken.None);
                Assert.True(changedDrop.Ok, changedDrop.Code);
            }

            ExchangeOutcome<ExchangeSession> bAfter = await Client().OpenAsync(b, CancellationToken.None);
            Assert.False(bAfter.Ok);
            Assert.Equal(ExchangeCodes.DeviceRevoked, bAfter.Code);
        }

        [Fact]
        public async Task LocalHandoverPipeSupportsPrepareEnrollLocalJoinRefusalsAndUndo()
        {
            string pipeName = "fms-circle-handover-test-" + Guid.NewGuid().ToString("N").Substring(0, 12);
            string expectedName = ExchangeCircleLocalPipe.NameForSid("S-1-5-21-1-2-3-1001");
            Assert.StartsWith("fms-circle-handover-", expectedName);
            Assert.Equal("fms-circle-handover-".Length + 16, expectedName.Length);

            // ACL contains current user Allow and NetworkSid Deny.
            PipeSecurity sec = ExchangeCircleLocalPipe.BuildSecurity();
            var rules = sec.GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToList();
            string mySid = ExchangeCircleLocalPipe.CurrentUserSid();
            Assert.Contains(rules, r => r.AccessControlType == AccessControlType.Allow && r.IdentityReference.Value == mySid);
            Assert.Contains(rules, r => r.AccessControlType == AccessControlType.Deny && r.IdentityReference.Value == new SecurityIdentifier(WellKnownSidType.NetworkSid, null).Value);

            ExchangeAccountEntry hostEntry = await EnrollAsync("Host");
            ExchangeAccountEntry joinerEntry = await EnrollAsync("Joiner");
            using ExchangeDeviceKey hostKey = ExchangeClipboardService.LoadDeviceKey(hostEntry)!;
            using ExchangeDeviceKey joinerKey = ExchangeClipboardService.LoadDeviceKey(joinerEntry)!;

            using ExchangeSession hostSession = (await Client().OpenAsync(hostEntry, CancellationToken.None)).Value!;
            using ExchangeSession joinerSession = (await Client().OpenAsync(joinerEntry, CancellationToken.None)).Value!;
            Assert.True((await ExchangeCircleWorkflow.BootstrapAsync(Client(), hostSession, hostEntry, hostKey, _circleSecrets, CancellationToken.None)).Ok);
            byte[] scope = ExchangeCircleWorkflow.ScopeBytesOf(hostEntry, hostSession.Welcome);

            // Start server with real same-SID + same-session peer verification.
            using var server = new ExchangeCircleLocalHandoverServer(
                hostEntry,
                () => ExchangeClipboardService.LoadDeviceKey(hostEntry),
                _circleSecrets,
                () => scope,
                pipeName: pipeName,
                prepareEnrollAsync: _ => Task.FromResult<ExchangeCircleLocalEnrollInfo?>(
                    new ExchangeCircleLocalEnrollInfo("exchange.example.net:22022", _server.Leaf, "alice", "HYEDM9WP")));
            server.Start();

            var client = new ExchangeCircleLocalHandoverClient(pipeName: pipeName, connectTimeoutMs: 1000);

            // prepare-enroll round trip.
            ExchangeCircleLocalEnrollResult enrollInfo = await client.RequestEnrollInfoAsync(CancellationToken.None);
            Assert.True(enrollInfo.Succeeded, enrollInfo.ErrorToken);
            Assert.Equal("HYEDM9WP", enrollInfo.Info!.PairingCode);

            // Refuses missing circle-v1.
            ExchangeCircleLocalJoinResult noCircle = await client.RequestLocalJoinAsync(
                joinerEntry.DeviceId, joinerEntry.DeviceKem, new[] { "e2e-v1" }, Encoding.UTF8.GetString(scope), CancellationToken.None);
            Assert.Equal(ExchangeCircleLocalHandoverOutcome.Refused, noCircle.Outcome);
            Assert.Equal(ExchangeCircleLocalPipe.ErrorUnsupported, noCircle.ErrorToken);

            // Refuses scope mismatch.
            ExchangeCircleLocalJoinResult badScope = await client.RequestLocalJoinAsync(
                joinerEntry.DeviceId, joinerEntry.DeviceKem, new[] { "e2e-v1", "circle-v1" }, "server/other:1/alice", CancellationToken.None);
            Assert.Equal(ExchangeCircleLocalHandoverOutcome.Refused, badScope.Outcome);
            Assert.Equal(ExchangeCircleLocalPipe.ErrorScopeMismatch, badScope.ErrorToken);

            // Refuses key-changed peer (already pinned to a different key).
            using (ExchangeDeviceKey wrongKey = ExchangeDeviceKey.Generate())
            {
                string pinnedDiffId = ExchangeEnrollment.NewDeviceId();
                hostEntry.TrustedKeys[pinnedDiffId] = wrongKey.PublicKemBase64Url;
                using ExchangeDeviceKey otherKey = ExchangeDeviceKey.Generate();
                ExchangeCircleLocalJoinResult keyChanged = await client.RequestLocalJoinAsync(
                    pinnedDiffId, otherKey.PublicKemBase64Url, new[] { "e2e-v1", "circle-v1" }, Encoding.UTF8.GetString(scope), CancellationToken.None);
                Assert.Equal(ExchangeCircleLocalHandoverOutcome.Refused, keyChanged.Outcome);
                Assert.Equal(ExchangeCircleLocalPipe.ErrorKeyChanged, keyChanged.ErrorToken);
                hostEntry.TrustedKeys.Remove(pinnedDiffId);
            }

            // Refuses untrusted peer when verifier rejects.
            var rejectingClient = new ExchangeCircleLocalHandoverClient(pipeName: pipeName, connectTimeoutMs: 1000, peerVerifier: _ => false);
            ExchangeCircleLocalJoinResult untrusted = await rejectingClient.RequestLocalJoinAsync(
                joinerEntry.DeviceId, joinerEntry.DeviceKem, new[] { "e2e-v1", "circle-v1" }, Encoding.UTF8.GetString(scope), CancellationToken.None);
            Assert.Equal(ExchangeCircleLocalHandoverOutcome.UntrustedPeer, untrusted.Outcome);
            Assert.Equal(ExchangeCircleLocalPipe.ErrorUntrustedPeer, untrusted.ErrorToken);

            // Valid local join (method: "local", proof omitted).
            ExchangeCircleLocalJoinResult joinRes = await client.RequestLocalJoinAsync(
                joinerEntry.DeviceId, joinerEntry.DeviceKem, new[] { "e2e-v1", "circle-v1" }, Encoding.UTF8.GetString(scope), CancellationToken.None);
            Assert.True(joinRes.Succeeded, joinRes.ErrorToken);
            ExchangeCircleLocalCommitResult committed = await ExchangeCircleLocalHandoverClient.CompleteLocalJoinAsync(
                Client(), joinerSession, joinRes.Reply!, joinerEntry, joinerKey, _circleSecrets, CancellationToken.None);
            Assert.True(committed.Succeeded, committed.Code);
            Assert.Equal(_circleSecrets.Load(hostEntry.Id)!.CircleSecret, _circleSecrets.Load(joinerEntry.Id)!.CircleSecret);

            // Undo rotates E+1 excluding self, deletes local circle state, and revokes self.
            ExchangeCircleLocalUndoResult undo = await ExchangeCircleLocalHandoverClient.UndoLocalJoinAsync(
                Client(), joinerSession, joinerEntry, joinerKey, _circleSecrets, CancellationToken.None);
            Assert.True(undo.Succeeded, undo.Outcome + ":" + undo.RefusalCode);
            Assert.Equal(2U, undo.Epoch);
            Assert.Null(_circleSecrets.Load(joinerEntry.Id));
            await WaitForAsync(() => _alice.Devices.All(d => d.DeviceId != joinerEntry.DeviceId));
            Assert.Contains(_alice.CircleBoxes, bx => bx.Kind == ExchangeWire.CircleBoxKindSecret && bx.Epoch == 2U && bx.PendingRecipients.Contains(hostEntry.DeviceId));
        }

        private void LinkPairAndBootstrap(params ExchangeAccountEntry[] entries)
        {
            byte[] circleId = RandomBytes(ExchangeCircle.CircleIdRawSize);
            byte[] secret = RandomBytes(ExchangeCircle.CircleSecretSize);
            string cid = ExchangeE2e.Base64UrlEncode(circleId);
            string sec = ExchangeE2e.Base64UrlEncode(secret);
            byte[] scope = ExchangeCircle.ServerScopeBytes("exchange.example.net:22022", "alice");

            foreach (ExchangeAccountEntry e in entries)
            {
                var st = new ExchangeCircleSecret { CircleId = cid, CircleSecret = sec, Epoch = 1U };
                foreach (ExchangeAccountEntry other in entries)
                {
                    if (other.DeviceId == e.DeviceId) continue;
                    e.TrustedKeys[other.DeviceId] = other.DeviceKem;
                    st.VerifiedMemberIds.Add(other.DeviceId);
                }
                _circleSecrets.Save(e.Id, st);
                using ExchangeDeviceKey k = ExchangeClipboardService.LoadDeviceKey(e)!;
                _alice.Devices.Single(d => d.DeviceId == e.DeviceId).Circle = ExchangeCircle.BuildRecord(secret, circleId, 1U, scope, e.DeviceId, k.PublicKem);
            }
        }

        private static async Task<T> WaitTaskAsync<T>(Task<T> task, int timeoutMs = 4000)
        {
            Task done = await Task.WhenAny(task, Task.Delay(timeoutMs)).ConfigureAwait(false);
            Assert.Same(task, done);
            return await task.ConfigureAwait(false);
        }

        private sealed class InMemoryCircleSecretStore : IExchangeCircleSecretStore
        {
            private readonly ConcurrentDictionary<string, ExchangeCircleSecret> _map = new ConcurrentDictionary<string, ExchangeCircleSecret>(StringComparer.Ordinal);
            public ExchangeCircleSecret? Load(string entryId) => _map.TryGetValue(entryId, out ExchangeCircleSecret? s) ? s.Clone() : null;
            public void Save(string entryId, ExchangeCircleSecret secret) => _map[entryId] = secret.Clone();
            public void Delete(string entryId) => _map.TryRemove(entryId, out _);
        }

        private sealed class StubRemoteHost : IRemoteCommandHost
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
    }
}
