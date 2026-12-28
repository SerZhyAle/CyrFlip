using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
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
    /// Unit tests for CYRFLP-0604:
    /// - Zero-dependency ISO/IEC 18004 QR code encoder (V1..V20, ECC-L/M, 512-char FMSLINK1:, RS parity,
    ///   finder/timing/alignment/format/version/quiet-zone structure, GDI Bitmap rendering).
    /// - <c>pairing-request</c> -&gt; <c>pairing-code</c> wire frame and atomic <c>.fmslink</c> write with ACL.
    /// - Single-act Link screen state machine (<see cref="CircleLinkStateMachine"/>).
    /// - Same-PC auto-join + <c>Undo</c> coordinator (<see cref="CircleAutoJoinCoordinator"/>).
    /// - Quiet coalesced device-added notice (<see cref="CircleNoticeCoalescer"/>).
    /// </summary>
    [Collection("ExchangeSecrets")]
    public sealed class QrCodeAndPersonalLinkTests : IDisposable
    {
        private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "CyrFlipQrLinkTests-" + Guid.NewGuid().ToString("N"));
        private readonly InMemorySecretStore _secrets = new InMemorySecretStore();
        private readonly LocalCircleSecretStore _circleSecrets = new LocalCircleSecretStore();

        public QrCodeAndPersonalLinkTests()
        {
            Directory.CreateDirectory(_tempDir);
            ExchangeSecrets.Use(_secrets);
            ExchangeCircleSecrets.Use(_circleSecrets);
        }

        public void Dispose()
        {
            ExchangeSecrets.Use(null);
            ExchangeCircleSecrets.Use(null);
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }

        // ---- QR encoder: structure, quiet zone, format, version, Reed-Solomon parity ----

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void QrCodeTablesMatchExactDataModuleCountAcrossVersions1To20(bool medium)
        {
            QrErrorCorrectionLevel ecLevel = medium ? QrErrorCorrectionLevel.Medium : QrErrorCorrectionLevel.Low;
            int[] expectedRemainder = { 0, 7, 7, 7, 7, 7, 0, 0, 0, 0, 0, 0, 0, 3, 3, 3, 3, 3, 3, 3 };
            for (int v = QrCodeMatrix.MinVersion; v <= QrCodeMatrix.MaxVersion; v++)
            {
                int size = 4 * v + 17;
                bool[] modules = new bool[size * size];
                bool[] fnMask = new bool[size * size];
                QrCodeMatrix.DrawFunctionPatterns(modules, fnMask, v, size);

                int freeModules = fnMask.Count(f => !f);
                QrCodeMatrix.BlockSpec spec = QrCodeMatrix.GetBlockSpec(v, ecLevel);
                Assert.Equal(spec.TotalCodewords, spec.TotalDataCodewords + spec.TotalBlocks * spec.EcCodewordsPerBlock);
                Assert.Equal(spec.TotalCodewords * 8 + expectedRemainder[v - 1], freeModules);
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void QrCodeReedSolomonParityHasZeroSyndromeForEveryBlockUpToVersion20(bool medium)
        {
            QrErrorCorrectionLevel ecLevel = medium ? QrErrorCorrectionLevel.Medium : QrErrorCorrectionLevel.Low;
            for (int v = QrCodeMatrix.MinVersion; v <= QrCodeMatrix.MaxVersion; v++)
            {
                QrCodeMatrix.BlockSpec spec = QrCodeMatrix.GetBlockSpec(v, ecLevel);
                byte[] payload = new byte[Math.Min(16, QrCodeMatrix.ByteCapacity(v, ecLevel))];
                for (int i = 0; i < payload.Length; i++) payload[i] = (byte)((v * 31 + i * 17) & 0xFF);

                byte[] dataCw = QrCodeMatrix.BuildDataCodewords(payload, v, spec.TotalDataCodewords);
                byte[] generator = QrCodeMatrix.ReedSolomonGenerator(spec.EcCodewordsPerBlock);

                // Check each group's RS block evaluates to 0 at every root alpha^0 .. alpha^(ec-1) in GF(256).
                int offset = 0;
                for (int b = 0; b < spec.TotalBlocks; b++)
                {
                    int dataLen = b < spec.Group1Blocks ? spec.Group1DataCodewords : spec.Group2DataCodewords;
                    byte[] ec = QrCodeMatrix.ReedSolomonRemainder(dataCw, offset, dataLen, generator);
                    byte[] fullBlock = new byte[dataLen + ec.Length];
                    Array.Copy(dataCw, offset, fullBlock, 0, dataLen);
                    Array.Copy(ec, 0, fullBlock, dataLen, ec.Length);
                    offset += dataLen;

                    byte alpha = 1;
                    for (int rootIdx = 0; rootIdx < ec.Length; rootIdx++)
                    {
                        byte eval = 0;
                        for (int k = 0; k < fullBlock.Length; k++)
                            eval = (byte)(QrCodeMatrix.GfMultiply(eval, alpha) ^ fullBlock[k]);
                        Assert.Equal(0, eval);
                        alpha = QrCodeMatrix.GfMultiply(alpha, 0x02);
                    }
                }
            }
        }

        [Fact]
        public void QrCodeEncodesMax512CharFmslinkPayloadAndVerifiesStructureAndFormatBits()
        {
            string baseLink = "FMSLINK1:x=exchange.example.test%3A8443&fp=SHA256%3AjHg1qsm31BvgiqBk%2BOtCsaS2E%2BKm9rLegcw70r%2BUhl8"
                + "&u=alice&c=HYEDM9W0&lid=AAAAAAAAAAAAAAAAAAAAAA&ls=BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB"
                + "&inv=CCCCCCCCCCCCCCCCCCCCCC&ik=DDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDDD&exp=1766850600";
            string maxPayload = baseLink + new string('Z', ExchangeCircleLink.MaxTextLength - baseLink.Length);
            Assert.Equal(512, maxPayload.Length);

            foreach (QrErrorCorrectionLevel ec in new[] { QrErrorCorrectionLevel.Medium, QrErrorCorrectionLevel.Low })
            {
                QrCodeMatrix qr = QrCodeMatrix.Encode(maxPayload, ec);
                Assert.InRange(qr.Version, 1, QrCodeMatrix.MaxVersion);
                Assert.Equal(4 * qr.Version + 17, qr.Size);
                Assert.InRange(qr.MaskPattern, 0, 7);

                // Verify all three 7x7 finder patterns + separators.
                AssertFinderPattern(qr, 0, 0);
                AssertFinderPattern(qr, 0, qr.Size - 7);
                AssertFinderPattern(qr, qr.Size - 7, 0);

                // Verify dark module at (4*V + 9, 8).
                Assert.True(qr[4 * qr.Version + 9, 8]);

                // Verify timing patterns on row 6 and col 6 between separators.
                for (int i = 8; i < qr.Size - 8; i++)
                {
                    Assert.Equal((i & 1) == 0, qr[6, i]);
                    Assert.Equal((i & 1) == 0, qr[i, 6]);
                }

                // Verify both copies of format information bits match ComputeFormatBits.
                int expectedFormat = QrCodeMatrix.ComputeFormatBits(ec, qr.MaskPattern);
                int copy1 = ReadFormatCopy1(qr);
                int copy2 = ReadFormatCopy2(qr);
                Assert.Equal(expectedFormat, copy1);
                Assert.Equal(expectedFormat, copy2);

                // Verify version info blocks for V >= 7.
                Assert.True(qr.Version >= 7);
                int expectedVersion = QrCodeMatrix.ComputeVersionBits(qr.Version);
                Assert.Equal(expectedVersion, ReadVersionBottomLeft(qr));
                Assert.Equal(expectedVersion, ReadVersionTopRight(qr));

                // Out-of-bounds reads report light quiet zone.
                Assert.False(qr[-1, 0]);
                Assert.False(qr[qr.Size, 0]);
            }
        }

        [Fact]
        public void QrCodeRendersGdiBitmapWith4ModuleQuietZoneAndHighContrastPixels()
        {
            QrCodeMatrix qr = QrCodeMatrix.Encode("FMSLINK1:test", QrErrorCorrectionLevel.Medium);
            int modulePx = 3;
            using Bitmap bmp = qr.RenderGdiBitmap(modulePixels: modulePx, quietZone: QrCodeMatrix.QuietZone);
            int expectedEdge = (qr.Size + QrCodeMatrix.QuietZone * 2) * modulePx;
            Assert.Equal(expectedEdge, bmp.Width);
            Assert.Equal(expectedEdge, bmp.Height);

            // Quiet-zone border pixels must be opaque white.
            for (int i = 0; i < QrCodeMatrix.QuietZone * modulePx; i++)
            {
                Assert.Equal(0xFFFFFFFFu, unchecked((uint)bmp.GetPixel(i, i).ToArgb()));
                Assert.Equal(0xFFFFFFFFu, unchecked((uint)bmp.GetPixel(bmp.Width - 1 - i, bmp.Height - 1 - i).ToArgb()));
            }
            // Top-left finder corner (module 0,0) must be opaque black.
            int finderX = QrCodeMatrix.QuietZone * modulePx;
            Assert.Equal(0xFF000000u, unchecked((uint)bmp.GetPixel(finderX, finderX).ToArgb()));
        }

        // ---- pairing-request wire frame + atomic .fmslink write ----

        [Fact]
        public async Task PairingRequestWireFrameReturnsSingleUseCodeAndRejectsGuest()
        {
            var server = new FakeExchangeServer().EnableCircle();
            FakeAccount alice = server.AddAccount("alice");
            FakeAccount guest = server.AddAccount("guest1", kind: ExchangeAccountEntry.KindGuest);
            var client = new ExchangeClient(server, "26.12.27.1800");
            var pin = new ExchangePin(server.Leaf, server.Key);

            ExchangeAccountEntry memberEntry = (await ExchangeEnrollment.JoinAsync(client, new ExchangeJoinRequest
            {
                Host = "exchange.example.net", Port = 22022, Pin = pin, Login = "alice", Password = "Passw0rdTest", DeviceName = "PC1",
            }, null, CancellationToken.None)).Value!;

            ExchangePairingCode issued;
            using (ExchangeSession s = (await client.OpenAsync(memberEntry, CancellationToken.None)).Value!)
            {
                ExchangeOutcome<ExchangePairingCode> res = await client.PairingRequestAsync(s, CancellationToken.None);
                Assert.True(res.Ok, res.Code);
                issued = res.Value!;
                Assert.True(ExchangeCircleLink.IsValidPairingCode(issued.Code));
                Assert.True(issued.ExpiresAtUnix > 0);
                Assert.Equal("ExchangePairingCode", issued.ToString());
                Assert.DoesNotContain(issued.Code, issued.ToString());
            }

            // Enrolling a second device with the issued single-use pairing code succeeds once, then fails on replay.
            ExchangeOutcome<ExchangeAccountEntry> joined = await ExchangeEnrollment.JoinAsync(client, new ExchangeJoinRequest
            {
                Host = "exchange.example.net", Port = 22022, Pin = pin, Login = "alice", PairingCode = issued.Code, DeviceName = "PC2",
            }, null, CancellationToken.None);
            Assert.True(joined.Ok, joined.Code);

            ExchangeOutcome<ExchangeAccountEntry> replay = await ExchangeEnrollment.JoinAsync(client, new ExchangeJoinRequest
            {
                Host = "exchange.example.net", Port = 22022, Pin = pin, Login = "alice", PairingCode = issued.Code, DeviceName = "PC3",
            }, null, CancellationToken.None);
            Assert.False(replay.Ok);
            Assert.Equal(ExchangeCodes.BadCredentials, replay.Code);

            // Guest account cannot request pairing codes.
            ExchangeAccountEntry guestEntry = (await ExchangeEnrollment.JoinAsync(client, new ExchangeJoinRequest
            {
                Host = "exchange.example.net", Port = 22022, Pin = pin, Login = "guest1", Password = "Passw0rdTest", DeviceName = "GuestPC",
            }, null, CancellationToken.None)).Value!;
            using (ExchangeSession gs = (await client.OpenAsync(guestEntry, CancellationToken.None)).Value!)
            {
                ExchangeOutcome<ExchangePairingCode> guestRes = await client.PairingRequestAsync(gs, CancellationToken.None);
                Assert.False(guestRes.Ok);
                Assert.Equal(ExchangeCodes.NotPermitted, guestRes.Code);
            }
            Assert.NotNull(alice);
            Assert.NotNull(guest);
        }

        private static string ValidTestLinkText(string pairingCode = "HYEDM9W0")
        {
            string lid = ExchangeE2e.Base64UrlEncode(Enumerable.Repeat((byte)0x11, 16).ToArray());
            string ls = ExchangeE2e.Base64UrlEncode(Enumerable.Repeat((byte)0x22, 32).ToArray());
            string inv = ExchangeE2e.Base64UrlEncode(Enumerable.Repeat((byte)0x33, 16).ToArray());
            string ik = ExchangeE2e.Base64UrlEncode(Enumerable.Repeat((byte)0x44, 32).ToArray());
            return $"FMSLINK1:x=exchange.example.test%3A8443&u=alice&c={pairingCode}&lid={lid}&ls={ls}&inv={inv}&ik={ik}&exp=1900000000";
        }

        [Fact]
        public void AtomicFmslinkWriteOverwritesCleanlyWithCurrentUserAclAndLeavesNoTempFiles()
        {
            string path = Path.Combine(_tempDir, "device.fmslink");
            string link1 = ValidTestLinkText("HYEDM9W0");
            string link2 = ValidTestLinkText("HYEDM9W1");

            ExchangeCircleLink.WriteFileText(path, link1);
            Assert.Equal(link1, File.ReadAllText(path, Encoding.UTF8));

            // Overwrite atomically and check ACL + no stray .tmp files.
            ExchangeCircleLink.WriteFileText(path, link2);
            Assert.Equal(link2, File.ReadAllText(path, Encoding.UTF8));
            Assert.Single(Directory.GetFiles(_tempDir));

            FileSecurity sec = File.GetAccessControl(path, AccessControlSections.Access);
            Assert.True(sec.AreAccessRulesProtected);
            AuthorizationRuleCollection rules = sec.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier));
            SecurityIdentifier me = WindowsIdentity.GetCurrent().User!;
            Assert.Single(rules);
            Assert.Equal(me, rules[0].IdentityReference);
        }

        // ---- Link screen state machine ----

        [Fact]
        public void LinkScreenStateMachineHandlesInviterQrFileSasAndJoinerFileWithSecretDeletion()
        {
            string linkText = ValidTestLinkText("HYEDM9W0");

            // Inviter path: QR + save file + incoming SAS prompt.
            var inviter = new CircleLinkStateMachine(hasLinkedCircle: true, hasCircleCapableAccount: true, entryId: "e1");
            Assert.Equal(CircleLinkRole.Inviter, inviter.Role);
            inviter.SetInviterLink("e1", linkText, 1900000000);
            Assert.NotNull(inviter.QrMatrix);
            Assert.True(inviter.CanSaveLinkFile);

            string filePath = Path.Combine(_tempDir, "invite.fmslink");
            Assert.True(inviter.TrySaveLinkFile(filePath, out string saveErr), saveErr);
            Assert.True(File.Exists(filePath));

            inviter.ShowIncomingSas(new CircleIncomingSasPrompt
            {
                EntryId = "e1", SessionId = "s1", DeviceId = "d2", DeviceName = "Phone", SasCode = "123 456",
            });
            Assert.Equal("123 456", inviter.IncomingSas!.SasCode);
            inviter.ClearIncomingSas();
            Assert.Null(inviter.IncomingSas);

            // Joiner path: reads .fmslink once, shows destination x, confirms, deletes file & wipes secret.
            var joiner = new CircleLinkStateMachine(hasLinkedCircle: false, hasCircleCapableAccount: false);
            Assert.Equal(CircleLinkRole.Joiner, joiner.Role);
            Assert.True(joiner.TryOpenLinkFile(filePath, nowUnix: 1800000000, out string openErr), openErr);
            Assert.Equal("exchange.example.test:8443", joiner.PendingDestination);
            Assert.True(joiner.CanConfirmJoinFile);

            ExchangeCircleLinkData pending = joiner.PendingFileLink!;
            Assert.NotEmpty(pending.LinkSecret);
            joiner.CompleteJoinerFile();
            Assert.True(joiner.Completed);
            Assert.Empty(pending.LinkSecret);
            Assert.False(File.Exists(filePath));

            // Joiner sign-in SAS code display.
            var sasJoiner = new CircleLinkStateMachine(hasLinkedCircle: false, hasCircleCapableAccount: false);
            sasJoiner.ShowOutgoingSas("Laptop", "654 321");
            Assert.Equal("654 321", sasJoiner.OutgoingSasCode);
            sasJoiner.CompleteJoinerSas();
            Assert.True(sasJoiner.Completed);
            Assert.Empty(sasJoiner.OutgoingSasCode);
        }

        // ---- Same-PC auto-join + Undo ----

        [Fact]
        public async Task AutoJoinStaysSilentWithoutPipeAndJoinsThenUndoesCleanly()
        {
            var host = new FakeAutoJoinHost();
            var coordinator = new CircleAutoJoinCoordinator(host);

            // Unlinked PC without handover pipe stays silent and unchanged.
            CircleAutoJoinResult silent = await coordinator.TryAutoJoinAsync(CancellationToken.None);
            Assert.Equal(CircleAutoJoinStatus.NoHandoverPipe, silent.Status);
            Assert.False(host.EnableExchangeClipboard);
            Assert.Equal(AppConfig.RemoteAccessModeStrict, host.RemoteAccessMode);
            Assert.False(host.HandoverServerStarted);

            // Sibling handover responds: enroll -> local join -> enable exchange -> personal mode -> start handover server.
            host.HandoverEnrollInfo = new ExchangeCircleLocalEnrollInfo("exchange.example.net:22022", "", "alice", "HYEDM9W0");
            CircleAutoJoinResult joined = await coordinator.TryAutoJoinAsync(CancellationToken.None);
            Assert.Equal(CircleAutoJoinStatus.Joined, joined.Status);
            Assert.Equal("entry-auto", joined.EntryId);
            Assert.True(host.EnableExchangeClipboard);
            Assert.Equal(AppConfig.RemoteAccessModePersonal, host.RemoteAccessMode);
            Assert.True(host.HandoverServerStarted);
            Assert.True(host.Committed);

            // Undo calls UndoLocalJoinAsync, stops handover server, and returns to unlinked/strict.
            ExchangeCircleLocalUndoResult undone = await coordinator.UndoAsync(joined.EntryId, CancellationToken.None);
            Assert.True(undone.Succeeded);
            Assert.True(host.UndoCalled);
            Assert.True(host.HandoverServerStopped);
            Assert.Equal(AppConfig.RemoteAccessModeStrict, host.RemoteAccessMode);
            Assert.False(host.EnableExchangeClipboard);
            Assert.True(coordinator.UndoneThisSession);

            // Subsequent trigger in the same session stays skipped after Undo.
            CircleAutoJoinResult afterUndo = await coordinator.TryAutoJoinAsync(CancellationToken.None);
            Assert.Equal(CircleAutoJoinStatus.SkippedUndone, afterUndo.Status);
        }

        // ---- Quiet coalesced device-added notice ----

        [Fact]
        public void NoticeCoalescerSeedsSilentlyAndCoalescesSingleAndMultipleNewMembers()
        {
            var coalescer = new CircleNoticeCoalescer(TimeSpan.FromSeconds(2));
            DateTime t0 = new DateTime(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc);
            var existing = new ExchangePeer { DeviceId = "d-self", Name = "ThisPC", CircleCapable = true };
            var oldPeer = new ExchangePeer { DeviceId = "d-old", Name = "OldPhone", CircleCapable = true };

            // First directory snapshot seeds baseline without firing a notice.
            Assert.False(coalescer.ObserveVerifiedPeers("e1", new[] { existing, oldPeer }, "d-self", personalMode: true, t0));
            Assert.False(coalescer.HasPending);

            // One new verified peer queues a single-device notice.
            var phone = new ExchangePeer { DeviceId = "d-phone", Name = "Pixel", CircleCapable = true };
            Assert.True(coalescer.ObserveVerifiedPeers("e1", new[] { existing, oldPeer, phone }, "d-self", personalMode: true, t0.AddSeconds(1)));
            Assert.Null(coalescer.TakeDueBatch(t0.AddSeconds(2)));
            CircleAddedNoticeBatch? single = coalescer.TakeDueBatch(t0.AddSeconds(3));
            Assert.NotNull(single);
            Assert.True(single!.IsSingle);
            Assert.Equal("Pixel was added to your devices.", single.FormatMessage(s => Localization.Translate("English", s)));

            // Two peers arriving within the coalescing window collapse into one multi-device notice.
            var tablet = new ExchangePeer { DeviceId = "d-tab", Name = "Tablet", CircleCapable = true };
            var laptop = new ExchangePeer { DeviceId = "d-lap", Name = "Laptop", CircleCapable = true };
            Assert.True(coalescer.ObserveVerifiedPeers("e1", new[] { existing, oldPeer, phone, tablet }, "d-self", personalMode: true, t0.AddSeconds(10)));
            Assert.True(coalescer.ObserveVerifiedPeers("e1", new[] { existing, oldPeer, phone, tablet, laptop }, "d-self", personalMode: true, t0.AddSeconds(11)));
            CircleAddedNoticeBatch? multi = coalescer.TakeDueBatch(t0.AddSeconds(12));
            Assert.NotNull(multi);
            Assert.False(multi!.IsSingle);
            Assert.Equal(2, multi.Devices.Count);
            Assert.Equal("Added to your devices: 2.", multi.FormatMessage(s => Localization.Translate("English", s)));
        }

        // ---- Helpers ----

        private static void AssertFinderPattern(QrCodeMatrix qr, int top, int left)
        {
            for (int r = 0; r < 7; r++)
            {
                for (int c = 0; c < 7; c++)
                {
                    bool expected = r == 0 || r == 6 || c == 0 || c == 6 || (r >= 2 && r <= 4 && c >= 2 && c <= 4);
                    Assert.Equal(expected, qr[top + r, left + c]);
                }
            }
        }

        private static int ReadFormatCopy1(QrCodeMatrix qr)
        {
            int bits = 0;
            for (int i = 0; i <= 5; i++) if (qr[i, 8]) bits |= 1 << i;
            if (qr[7, 8]) bits |= 1 << 6;
            if (qr[8, 8]) bits |= 1 << 7;
            if (qr[8, 7]) bits |= 1 << 8;
            for (int i = 9; i < 15; i++) if (qr[8, 14 - i]) bits |= 1 << i;
            return bits;
        }

        private static int ReadFormatCopy2(QrCodeMatrix qr)
        {
            int bits = 0;
            for (int i = 0; i < 8; i++) if (qr[8, qr.Size - 1 - i]) bits |= 1 << i;
            for (int i = 8; i < 15; i++) if (qr[qr.Size - 15 + i, 8]) bits |= 1 << i;
            return bits;
        }

        private static int ReadVersionBottomLeft(QrCodeMatrix qr)
        {
            int bits = 0;
            for (int i = 0; i < 18; i++)
                if (qr[qr.Size - 11 + (i % 3), i / 3]) bits |= 1 << i;
            return bits;
        }

        private static int ReadVersionTopRight(QrCodeMatrix qr)
        {
            int bits = 0;
            for (int i = 0; i < 18; i++)
                if (qr[i / 3, qr.Size - 11 + (i % 3)]) bits |= 1 << i;
            return bits;
        }

        private sealed class LocalCircleSecretStore : IExchangeCircleSecretStore
        {
            private readonly Dictionary<string, ExchangeCircleSecret> _map = new Dictionary<string, ExchangeCircleSecret>(StringComparer.Ordinal);
            public ExchangeCircleSecret? Load(string entryId) => _map.TryGetValue(entryId, out ExchangeCircleSecret? s) ? s : null;
            public void Save(string entryId, ExchangeCircleSecret state) => _map[entryId] = state;
            public void Delete(string entryId) => _map.Remove(entryId);
        }

        private sealed class FakeAutoJoinHost : ICircleAutoJoinHost
        {
            public bool HasLinkedCircle { get; set; }
            public bool EnableExchangeClipboard { get; set; }
            public string RemoteAccessMode { get; set; } = AppConfig.RemoteAccessModeStrict;
            public ExchangeCircleLocalEnrollInfo? HandoverEnrollInfo { get; set; }
            public bool HandoverServerStarted { get; private set; }
            public bool HandoverServerStopped { get; private set; }
            public bool Committed { get; private set; }
            public bool UndoCalled { get; private set; }

            public Task<ExchangeCircleLocalEnrollResult> RequestEnrollInfoAsync(CancellationToken ct)
            {
                if (HandoverEnrollInfo == null)
                    return Task.FromResult(new ExchangeCircleLocalEnrollResult(ExchangeCircleLocalHandoverOutcome.NotRunning, "", null));
                return Task.FromResult(new ExchangeCircleLocalEnrollResult(ExchangeCircleLocalHandoverOutcome.Ok, "", HandoverEnrollInfo));
            }

            public Task<ExchangeOutcome<ExchangeAccountEntry>> EnrollFromHandoverAsync(ExchangeCircleLocalEnrollInfo info, CancellationToken ct)
                => Task.FromResult(ExchangeOutcome.Success(new ExchangeAccountEntry { Id = "entry-auto", DeviceId = "dev-auto" }));

            public Task<ExchangeCircleLocalCommitResult> JoinCircleLocallyAsync(ExchangeAccountEntry entry, CancellationToken ct)
                => Task.FromResult(new ExchangeCircleLocalCommitResult(true, ""));

            public void CommitAutoJoinedAccount(ExchangeAccountEntry entry)
            {
                HasLinkedCircle = true;
                Committed = true;
            }

            public void EnsureLocalHandoverServer() => HandoverServerStarted = true;
            public void StopLocalHandoverServer() => HandoverServerStopped = true;

            public Task<ExchangeCircleLocalUndoResult> UndoLocalJoinAsync(string entryId, CancellationToken ct)
            {
                UndoCalled = true;
                return Task.FromResult(new ExchangeCircleLocalUndoResult(ExchangeCircleLocalUndoOutcome.Undone, 2));
            }

            public void RevertAutoJoinedAccount(string entryId, bool restoreExchangeOff)
            {
                HasLinkedCircle = false;
                if (restoreExchangeOff) EnableExchangeClipboard = false;
            }
        }
    }
}
