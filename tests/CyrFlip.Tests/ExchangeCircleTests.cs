using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Web.Script.Serialization;
using CyrFlip;
using Microsoft.Win32;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>
    /// Rung 1 conformance replay tests for <c>DEVICE-EXCHANGE</c> 1.43 section 67 (<c>circle-v1</c>):
    /// <c>ExchangeCircle</c>, <c>ExchangeCircleLink</c>, <c>ExchangeCircleSas</c>,
    /// <c>ExchangeCircleRotation</c>, and <c>ExchangeCircleSecrets</c>.
    /// </summary>
    [Collection("ExchangeSecrets")]
    public class ExchangeCircleTests : IDisposable
    {
        private static readonly string FixtureFolder = ResolveFixtureFolder();

        private static string ResolveFixtureFolder()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string standard = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "Fixtures", "DeviceExchange", "circle-v1"));
            if (Directory.Exists(standard)) return standard;
            return Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "tests", "CyrFlip.Tests", "Fixtures", "DeviceExchange", "circle-v1"));
        }

        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        public void Dispose()
        {
            ExchangeCircleSecrets.Use(null);
            ExchangeSecrets.Use(null);
            RuntimeRegistry.UserOverride.Value = null;
        }

        // ---- Provenance pins (LF-normalized SHA-256 from P:\Contracts\device-exchange\vectors\circle-v1\PROVENANCE.txt) ----

        [Theory]
        [InlineData("00-test-devices.json", "4fdb725951f614801f1002ef2e2ea10f912fdf5fde96478d12350364774e5b85")]
        [InlineData("01-membership-tag.json", "a86e28160afb575926f0483242cb9fe09aa5928566653caa98ff0017e5bf4ef7")]
        [InlineData("02-join-box-link.json", "86ebb26404e1af77626d02974e5093d5f4f30104e17599c9bff0c220786bc0c7")]
        [InlineData("03-secret-rotation.json", "e6087e7daf2b8eb0f7085e687945d112c9160ebb050a286658c8ba353f7e7e0f")]
        [InlineData("04-sas-commitment.json", "a306ed586a89c35b49ea343503ffe68bfa326566e799a19514e32d527a083a63")]
        [InlineData("05-password-change-keep-devices.json", "f363984b89f33425a78c6666ad5b86e55992d8f059faa8bc634e058e9cef1e93")]
        public void FixtureFilesMatchCatalogSha256(string fileName, string expectedSha256)
        {
            byte[] raw = File.ReadAllBytes(Path.Combine(FixtureFolder, fileName));
            byte[] lf = StripCr(raw);
            Assert.Equal(expectedSha256, ExchangeCircle.ToLowerHex(ExchangeCircle.Sha256(lf)));
        }

        // ---- 00-test-devices.json: scopeBytes & device keys ----

        [Fact]
        public void Vector00_ScopesAndDeviceKeysMatchByteForByte()
        {
            Dictionary<string, object> doc = LoadDoc("00-test-devices.json");
            Dictionary<string, object> scope = Dict(doc, "scope");
            Dictionary<string, object> serverScope = Dict(scope, "server");
            Dictionary<string, object> driveScope = Dict(scope, "drive");
            Dictionary<string, object> altScope = Dict(scope, "alternateAccount");

            byte[] computedServer = ExchangeCircle.ServerScopeBytes(Str(serverScope, "publicEndpoint"), Str(serverScope, "login"));
            Assert.Equal(Str(serverScope, "scopeBytesUtf8"), Encoding.UTF8.GetString(computedServer));
            Assert.Equal(Str(serverScope, "scopeBytesHex"), ExchangeCircle.ToLowerHex(computedServer));

            // Normalization: uppercase host and login, IPv6 bracketed RFC 5952 form.
            byte[] normalizedServer = ExchangeCircle.ServerScopeBytes("EXCHANGE.EXAMPLE.TEST:8443", "ALICE");
            Assert.Equal(computedServer, normalizedServer);
            byte[] ipv6Scope = ExchangeCircle.ServerScopeBytes("[2001:0db8:0000:0000::1]:8443", "Alice");
            Assert.Equal("server/[2001:db8::1]:8443/alice", Encoding.UTF8.GetString(ipv6Scope));

            byte[] computedDrive = ExchangeCircle.DriveScopeBytes;
            Assert.Equal(Str(driveScope, "scopeBytesUtf8"), Encoding.UTF8.GetString(computedDrive));
            Assert.Equal(Str(driveScope, "scopeBytesHex"), ExchangeCircle.ToLowerHex(computedDrive));

            byte[] computedAlt = ExchangeCircle.ServerScopeBytes("exchange.example.test:8443", "mallory");
            Assert.Equal(Str(altScope, "scopeBytesUtf8"), Encoding.UTF8.GetString(computedAlt));
            Assert.Equal(Str(altScope, "scopeBytesHex"), ExchangeCircle.ToLowerHex(computedAlt));

            object[] devices = Arr(doc, "devices");
            Assert.Equal(5, devices.Length);
            foreach (object item in devices)
            {
                var dev = (Dictionary<string, object>)item;
                byte[] priv = FromHex(Str(dev, "privateKey"));
                Dictionary<string, object> e2eKey = Dict(dev, "e2eKey");
                using (ExchangeDeviceKey key = ExchangeDeviceKey.FromPrivateScalar(priv))
                {
                    Assert.Equal(Str(e2eKey, "kem"), key.PublicKemBase64Url);
                    string kemSha = ExchangeE2e.Base64UrlEncode(ExchangeCircle.Sha256(key.PublicKem));
                    Assert.Equal(Str(dev, "kemSha256"), kemSha);
                    Assert.Equal(Str(dev, "checkCode"), ExchangeE2e.CheckCode(key.PublicKem));
                }
            }
        }

        // ---- 01-membership-tag.json: circle.tag derivation and verification ----

        [Fact]
        public void Vector01_MembershipTagReplaysAllCasesAndExtraGuards()
        {
            Dictionary<string, object> doc = LoadDoc("01-membership-tag.json");
            string circleId = Str(doc, "circleId");
            byte[] circleIdRaw = B64U(circleId);
            object[] cases = Arr(doc, "cases");
            Assert.Equal(7, cases.Length);

            foreach (object item in cases)
            {
                var c = (Dictionary<string, object>)item;
                string name = Str(c, "name");
                string expected = Str(c, "expected");
                uint localEpoch = UInt(c, "localEpoch");
                byte[] secret = B64U(Str(c, "circleSecret"));
                byte[] scopeBytes = Encoding.UTF8.GetBytes(Str(c, "scopeBytesUtf8"));
                string deviceId = Str(c, "deviceId");
                string kem = Str(c, "kem");
                string[] caps = Arr(c, "capabilities").Cast<string>().ToArray();
                Dictionary<string, object> circleMap = Dict(c, "circle");

                Assert.True(ExchangeCircleRecord.TryFromMap(circleMap, out ExchangeCircleRecord? record) && record != null, name);
                string serialized = record!.ToJson();
                Assert.True(Encoding.UTF8.GetByteCount(serialized) <= ExchangeCircle.MaxCircleRecordJsonBytes, name);
                Assert.True(ExchangeCircleRecord.TryParse(serialized, out ExchangeCircleRecord? reparsed) && reparsed != null, name);
                Assert.Equal(record.Id, reparsed!.Id);
                Assert.Equal(record.Epoch, reparsed.Epoch);
                Assert.Equal(record.Tag, reparsed.Tag);

                bool ok = ExchangeCircle.VerifyMember(secret, circleId, localEpoch, scopeBytes, deviceId, kem, caps, record, isKeyChanged: false, out string reason);
                if (expected == "ACCEPT")
                {
                    Assert.True(ok, name + " failed with " + reason);
                    Assert.Equal("", reason);
                    byte[] computedTag = ExchangeCircle.ComputeTag(secret, circleIdRaw, localEpoch, scopeBytes, deviceId, B64U(kem));
                    Assert.Equal(record.Tag, ExchangeE2e.Base64UrlEncode(computedTag));
                }
                else
                {
                    Assert.False(ok, name + " unexpectedly accepted");
                    Assert.Equal(Str(c, "reason"), reason);
                }

                if (c.TryGetValue("currentEpochRecord", out object? curObj) && curObj is Dictionary<string, object> curMap)
                {
                    Assert.True(ExchangeCircleRecord.TryFromMap(curMap, out ExchangeCircleRecord? curRec) && curRec != null);
                    Assert.True(ExchangeCircle.VerifyMember(secret, circleId, localEpoch, scopeBytes, deviceId, kem, caps, curRec, isKeyChanged: false, out string curReason), curReason);
                }
            }

            // Extra guards: missing capability, key-changed, circle-id mismatch, unknown version, oversized JSON.
            Dictionary<string, object> validCase = (Dictionary<string, object>)cases[0];
            byte[] validSecret = B64U(Str(validCase, "circleSecret"));
            byte[] validScope = Encoding.UTF8.GetBytes(Str(validCase, "scopeBytesUtf8"));
            string validDeviceId = Str(validCase, "deviceId");
            string validKem = Str(validCase, "kem");
            ExchangeCircleRecord.TryFromMap(Dict(validCase, "circle"), out ExchangeCircleRecord? validRec);
            Assert.NotNull(validRec);

            Assert.False(ExchangeCircle.VerifyMember(validSecret, circleId, 1, validScope, validDeviceId, validKem, new[] { "e2e-v1" }, validRec, false, out string rCap));
            Assert.Equal("missing-capability", rCap);

            Assert.False(ExchangeCircle.VerifyMember(validSecret, circleId, 1, validScope, validDeviceId, validKem, new[] { "e2e-v1", "circle-v1" }, validRec, true, out string rKc));
            Assert.Equal("key-changed", rKc);

            Assert.False(ExchangeCircle.VerifyMember(validSecret, ExchangeE2e.Base64UrlEncode(new byte[16]), 1, validScope, validDeviceId, validKem, new[] { "e2e-v1", "circle-v1" }, validRec, false, out string rId));
            Assert.Equal("circle-id-mismatch", rId);

            Assert.False(ExchangeCircleRecord.TryParse("{\"v\":2,\"id\":\"" + circleId + "\",\"epoch\":1,\"tag\":\"" + validRec!.Tag + "\"}", out _));
            Assert.False(ExchangeCircleRecord.TryParse("{\"v\":1,\"id\":\"" + circleId + "\",\"epoch\":1,\"tag\":\"" + validRec.Tag + "\",\"pad\":\"" + new string('a', 300) + "\"}", out _));
            // Lookalike casing refused.
            Assert.False(ExchangeCircleRecord.TryParse("{\"V\":1,\"id\":\"" + circleId + "\",\"epoch\":1,\"tag\":\"" + validRec.Tag + "\"}", out _));
            // Zero epoch refused.
            Assert.False(ExchangeCircleRecord.TryParse("{\"v\":1,\"id\":\"" + circleId + "\",\"epoch\":0,\"tag\":\"" + validRec.Tag + "\"}", out _));
            // Unknown field ignored.
            Assert.True(ExchangeCircleRecord.TryParse("{\"v\":1,\"id\":\"" + circleId + "\",\"epoch\":1,\"tag\":\"" + validRec.Tag + "\",\"extra\":123}", out _));
        }

        // ---- 02-join-box-link.json: FMSLINK1:, proofs, join box, ACL, tracker, redaction ----

        [Fact]
        public void Vector02_JoinBoxLinkReplaysValidAndNegativeCases()
        {
            Dictionary<string, object> devicesDoc = LoadDoc("00-test-devices.json");
            Dictionary<string, Dictionary<string, object>> devices = DevicesByName(devicesDoc);
            Dictionary<string, object> doc = LoadDoc("02-join-box-link.json");
            Dictionary<string, object> valid = Dict(doc, "valid");

            string fmslink = Str(valid, "fmslink");
            long nowUnix = Long(valid, "nowUnix");
            ExchangeCircleLinkParse parsed = ExchangeCircleLink.Parse(fmslink, nowUnix);
            Assert.True(parsed.Ok, parsed.Reason);
            Assert.NotNull(parsed.Link);

            Dictionary<string, object> fields = Dict(valid, "fields");
            Assert.Equal(Str(fields, "x"), parsed.Link!.Endpoint);
            Assert.Equal(Str(fields, "fp"), parsed.Link.Fingerprint);
            Assert.Equal(Str(fields, "u"), parsed.Link.Login);
            Assert.Equal(Str(fields, "c"), parsed.Link.PairingCode);
            Assert.Equal(Str(fields, "lid"), parsed.Link.LinkId);
            Assert.Equal(Str(fields, "ls"), parsed.Link.LinkSecret);
            Assert.Equal(Str(fields, "inv"), parsed.Link.InviterDeviceId);
            Assert.Equal(Str(fields, "ik"), parsed.Link.InviterKemSha256);
            Assert.Equal(long.Parse(Str(fields, "exp"), CultureInfo.InvariantCulture), parsed.Link.ExpiresAtUnix);

            // Byte-for-byte writer round-trip.
            Assert.Equal(fmslink, ExchangeCircleLink.Format(parsed.Link));

            // Redacted ToString() contains no secrets.
            string redacted = parsed.Link.ToString();
            Assert.DoesNotContain(parsed.Link.LinkSecret, redacted);
            Assert.DoesNotContain(parsed.Link.PairingCode, redacted);
            Assert.Contains(ExchangeCircle.HashPrefix8(parsed.Link.LinkId), redacted);

            byte[] linkIdRaw = B64U(parsed.Link.LinkId);
            byte[] linkSecretRaw = B64U(parsed.Link.LinkSecret);
            byte[] ikRaw = B64U(parsed.Link.InviterKemSha256);
            byte[] scopeBytes = Encoding.UTF8.GetBytes(Str(valid, "scopeBytesUtf8"));
            string joinerDeviceId = Str(valid, "joinerDeviceId");
            byte[] joinerKem = B64U(Str(valid, "joinerKem"));

            byte[] computedJoinProof = ExchangeCircleLink.ComputeJoinProof(
                linkSecretRaw, linkIdRaw, scopeBytes, parsed.Link.InviterDeviceId, ikRaw, joinerDeviceId, joinerKem);
            Assert.Equal(Str(valid, "joinProof"), ExchangeE2e.Base64UrlEncode(computedJoinProof));

            Dictionary<string, object> expectedClear = Dict(valid, "expectedClearPayload");
            byte[] circleIdRaw = B64U(Str(expectedClear, "circleId"));
            uint epoch = UInt(expectedClear, "epoch");
            byte[] inviterKem = B64U(Str(Dict(devices["dev-pc-a"], "e2eKey"), "kem"));

            byte[] computedInviterProof = ExchangeCircleLink.ComputeInviterProof(
                linkSecretRaw, linkIdRaw, scopeBytes, circleIdRaw, epoch, parsed.Link.InviterDeviceId, inviterKem, joinerDeviceId, joinerKem);
            Assert.Equal(Str(valid, "inviterProof"), ExchangeE2e.Base64UrlEncode(computedInviterProof));

            // Open the catalog's HPKE Auth circle-join:<linkId> box.
            string boxJson = Json.Serialize(Dict(Dict(valid, "circleBoxPutFrame"), "box"));
            using (ExchangeDeviceKey joinerKey = ExchangeDeviceKey.FromPrivateScalar(FromHex(Str(devices["dev-phone-b"], "privateKey"))))
            {
                bool opened = ExchangeCircleLink.TryOpenLinkJoinBox(
                    boxJson, parsed.Link.LinkId, linkSecretRaw, scopeBytes,
                    parsed.Link.InviterDeviceId, ikRaw, joinerDeviceId, joinerKey,
                    out ExchangeCircleJoinPayload? payload, out byte[]? gotInviterKem, out string failure);
                Assert.True(opened, failure);
                Assert.NotNull(payload);
                Assert.Equal(inviterKem, gotInviterKem);
                Assert.Equal(Str(expectedClear, "linkId"), payload!.LinkId);
                Assert.Equal(Str(expectedClear, "method"), payload.Method);
                Assert.Equal(Str(expectedClear, "circleId"), payload.CircleId);
                Assert.Equal(epoch, payload.Epoch);
                Assert.Equal(Str(expectedClear, "circleSecret"), payload.CircleSecret);
                Assert.Equal(Str(expectedClear, "proof"), payload.Proof);
                Assert.Equal(Str(expectedClear, "issuedAt"), payload.IssuedAt);
                Assert.DoesNotContain(payload.CircleSecret, payload.ToString());
                Assert.DoesNotContain(payload.Proof!, payload.ToString());

                // Negative cases from 02-join-box-link.json.
                foreach (object negObj in Arr(doc, "negative"))
                {
                    var neg = (Dictionary<string, object>)negObj;
                    string negName = Str(neg, "name");
                    if (negName == "used-link")
                    {
                        var tracker = new ExchangeCircleLinkTracker();
                        Assert.True(tracker.TryRegister(parsed.Link.LinkId, linkSecretRaw, nowUnix, parsed.Link.ExpiresAtUnix, out _));
                        Assert.True(tracker.TryConsume(parsed.Link.LinkId, scopeBytes, parsed.Link.InviterDeviceId, ikRaw, joinerDeviceId, joinerKem, computedJoinProof, nowUnix, out byte[]? copy, out string r1), r1);
                        Assert.Equal(linkSecretRaw, copy);
                        Assert.False(tracker.TryConsume(parsed.Link.LinkId, scopeBytes, parsed.Link.InviterDeviceId, ikRaw, joinerDeviceId, joinerKem, computedJoinProof, nowUnix, out _, out string r2));
                        Assert.Equal("link-consumed", r2);
                    }
                    else if (negName == "expired-link")
                    {
                        long expiredNow = Long(neg, "nowUnix");
                        ExchangeCircleLinkParse expRes = ExchangeCircleLink.Parse(Str(neg, "fmslink"), expiredNow);
                        Assert.False(expRes.Ok);
                        Assert.Equal("link-expired", expRes.Reason);
                    }
                    else if (negName == "tampered-link-secret")
                    {
                        byte[] tamperedSecret = B64U(Str(neg, "tamperedLinkSecret"));
                        byte[] tamperedProof = ExchangeCircleLink.ComputeJoinProof(
                            tamperedSecret, linkIdRaw, scopeBytes, parsed.Link.InviterDeviceId, ikRaw, joinerDeviceId, joinerKem);
                        Assert.Equal(Str(neg, "joinProof"), ExchangeE2e.Base64UrlEncode(tamperedProof));
                        Assert.False(ExchangeCircleLink.VerifyJoinProof(
                            linkSecretRaw, linkIdRaw, scopeBytes, parsed.Link.InviterDeviceId, ikRaw, joinerDeviceId, joinerKem, tamperedProof));

                        // 5 invalid attempts burn the linkId.
                        var tracker = new ExchangeCircleLinkTracker();
                        Assert.True(tracker.TryRegister(parsed.Link.LinkId, linkSecretRaw, nowUnix, parsed.Link.ExpiresAtUnix, out _));
                        for (int attempt = 1; attempt <= 4; attempt++)
                        {
                            Assert.False(tracker.TryConsume(parsed.Link.LinkId, scopeBytes, parsed.Link.InviterDeviceId, ikRaw, joinerDeviceId, joinerKem, tamperedProof, nowUnix, out _, out string ra));
                            Assert.Equal("join-proof-mismatch", ra);
                        }
                        Assert.False(tracker.TryConsume(parsed.Link.LinkId, scopeBytes, parsed.Link.InviterDeviceId, ikRaw, joinerDeviceId, joinerKem, tamperedProof, nowUnix, out _, out string r5));
                        Assert.Equal("link-burned", r5);
                        // Even the valid proof is refused after burn.
                        Assert.False(tracker.TryConsume(parsed.Link.LinkId, scopeBytes, parsed.Link.InviterDeviceId, ikRaw, joinerDeviceId, joinerKem, computedJoinProof, nowUnix, out _, out string r6));
                        Assert.Equal("link-burned", r6);
                    }
                    else if (negName == "wrong-from-key")
                    {
                        string replacedJson = Json.Serialize(Dict(neg, "replacedBox"));
                        bool wrongOpened = ExchangeCircleLink.TryOpenLinkJoinBox(
                            replacedJson, parsed.Link.LinkId, linkSecretRaw, scopeBytes,
                            parsed.Link.InviterDeviceId, ikRaw, joinerDeviceId, joinerKey,
                            out _, out _, out string wf);
                        Assert.False(wrongOpened);
                        Assert.Equal("ik-pin-mismatch", wf);
                    }
                    else
                    {
                        throw new InvalidOperationException("Unhandled negative case: " + negName);
                    }
                }

                // Seal/open round-trip for method "link" and method "local" (proof omitted).
                using (ExchangeDeviceKey inviterKey = ExchangeDeviceKey.FromPrivateScalar(FromHex(Str(devices["dev-pc-a"], "privateKey"))))
                {
                    var joinerRecipient = new ExchangeE2eRecipient(joinerDeviceId, joinerKem);
                    string sealedLink = ExchangeCircleLink.SealJoinBox(payload, parsed.Link.InviterDeviceId, inviterKey, joinerRecipient);
                    Assert.True(ExchangeCircleLink.TryOpenLinkJoinBox(
                        sealedLink, parsed.Link.LinkId, linkSecretRaw, scopeBytes,
                        parsed.Link.InviterDeviceId, ikRaw, joinerDeviceId, joinerKey,
                        out ExchangeCircleJoinPayload? rtLink, out _, out string rtLinkErr), rtLinkErr);
                    Assert.Equal(payload.CircleSecret, rtLink!.CircleSecret);

                    var localPayload = new ExchangeCircleJoinPayload
                    {
                        Version = 1,
                        LinkId = parsed.Link.LinkId,
                        Method = ExchangeCircleLink.JoinMethodLocal,
                        CircleId = payload.CircleId,
                        Epoch = 1,
                        CircleSecret = payload.CircleSecret,
                        IssuedAt = payload.IssuedAt,
                    };
                    string sealedLocal = ExchangeCircleLink.SealJoinBox(localPayload, parsed.Link.InviterDeviceId, inviterKey, joinerRecipient);
                    Assert.True(ExchangeCircleLink.TryOpenJoinBoxWithPinnedKey(
                        sealedLocal, parsed.Link.LinkId, ExchangeCircleLink.JoinMethodLocal,
                        parsed.Link.InviterDeviceId, inviterKem, null, joinerDeviceId, joinerKey,
                        out ExchangeCircleJoinPayload? rtLocal, out string rtLocalErr), rtLocalErr);
                    Assert.Null(rtLocal!.Proof);
                    Assert.Equal(localPayload.CircleSecret, rtLocal.CircleSecret);
                }
            }

            // Parser limits: FMSLINK2:, > 512 chars, > 4096-byte file, ACL write, secure delete.
            ExchangeCircleLinkParse v2 = ExchangeCircleLink.Parse("FMSLINK2:x=a.test:1");
            Assert.False(v2.Ok);
            Assert.Equal("format-unsupported", v2.Reason);

            string tooLong = fmslink + "&pad=" + new string('z', 512);
            ExchangeCircleLinkParse longRes = ExchangeCircleLink.Parse(tooLong);
            Assert.False(longRes.Ok);
            Assert.Equal("too-long", longRes.Reason);

            string tempDir = Path.Combine(Path.GetTempPath(), "cyrflip-circle-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                string bigFile = Path.Combine(tempDir, "big.fmslink");
                File.WriteAllBytes(bigFile, new byte[ExchangeCircleLink.MaxFileBytes + 1]);
                ExchangeCircleLinkParse bigRes = ExchangeCircleLink.ReadFile(bigFile);
                Assert.False(bigRes.Ok);
                Assert.Equal("file-too-large", bigRes.Reason);

                string linkFile = Path.Combine(tempDir, "invite.fmslink");
                ExchangeCircleLink.WriteFile(linkFile, parsed.Link);
                byte[] fileBytes = File.ReadAllBytes(linkFile);
                Assert.Equal(fmslink, Encoding.UTF8.GetString(fileBytes));

                // Verify current-user-only protected DACL.
                FileSecurity sec = File.GetAccessControl(linkFile, AccessControlSections.Access);
                Assert.True(sec.AreAccessRulesProtected);
                AuthorizationRuleCollection rules = sec.GetAccessRules(true, true, typeof(SecurityIdentifier));
                SecurityIdentifier? me = WindowsIdentity.GetCurrent().User;
                Assert.NotNull(me);
                Assert.Single(rules);
                Assert.Equal(me, rules[0].IdentityReference);

                ExchangeCircleLinkParse readBack = ExchangeCircleLink.ReadFile(linkFile, nowUnix);
                Assert.True(readBack.Ok, readBack.Reason);
                Assert.Equal(parsed.Link.LinkId, readBack.Link!.LinkId);

                ExchangeCircleLink.SecureDeleteFile(linkFile);
                Assert.False(File.Exists(linkFile));
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        // ---- 03-secret-rotation.json: boxHash, reversed keys, tie-breakers, negative cases ----

        [Fact]
        public void Vector03_SecretRotationReplaysTieBreakersAndNegativeCases()
        {
            Dictionary<string, object> devicesDoc = LoadDoc("00-test-devices.json");
            Dictionary<string, Dictionary<string, object>> devices = DevicesByName(devicesDoc);
            Dictionary<string, object> doc = LoadDoc("03-secret-rotation.json");
            string circleId = Str(Dict(devicesDoc, "circle"), "id");

            string pcAId = Str(devices["dev-pc-a"], "deviceId");
            byte[] pcAKem = B64U(Str(Dict(devices["dev-pc-a"], "e2eKey"), "kem"));
            string phoneBId = Str(devices["dev-phone-b"], "deviceId");
            string tabletCId = Str(devices["dev-tablet-c"], "deviceId");
            byte[] tabletCKem = B64U(Str(Dict(devices["dev-tablet-c"], "e2eKey"), "kem"));
            string removedDId = Str(devices["dev-removed-d"], "deviceId");
            byte[] removedDKem = B64U(Str(Dict(devices["dev-removed-d"], "e2eKey"), "kem"));

            using (ExchangeDeviceKey phoneBKey = ExchangeDeviceKey.FromPrivateScalar(FromHex(Str(devices["dev-phone-b"], "privateKey"))))
            using (ExchangeDeviceKey tabletCKey = ExchangeDeviceKey.FromPrivateScalar(FromHex(Str(devices["dev-tablet-c"], "privateKey"))))
            using (ExchangeDeviceKey removedDKey = ExchangeDeviceKey.FromPrivateScalar(FromHex(Str(devices["dev-removed-d"], "privateKey"))))
            using (ExchangeDeviceKey pcAKey = ExchangeDeviceKey.FromPrivateScalar(FromHex(Str(devices["dev-pc-a"], "privateKey"))))
            {
                // Valid epoch 2 rotation removing dev-removed-d.
                Dictionary<string, object> valid = Dict(doc, "valid");
                string validBoxJson = Json.Serialize(Dict(Dict(valid, "circleBoxPutFrame"), "box"));
                Assert.True(ExchangeCircleRotation.TryComputeBoxHash(validBoxJson, out byte[]? validHash, out string hashErr), hashErr);
                Assert.Equal(Str(valid, "boxHash"), ExchangeCircle.ToLowerHex(validHash!));

                var trustedA = new Dictionary<string, byte[]>(StringComparer.Ordinal) { [pcAId] = pcAKem };
                var emptyRemoved = new HashSet<string>(StringComparer.Ordinal);
                Dictionary<string, object> expValid = Dict(valid, "expectedClearPayload");

                foreach (var pair in new[] { (phoneBId, phoneBKey), (tabletCId, tabletCKey) })
                {
                    ExchangeCircleRotationResult res = ExchangeCircleRotation.EvaluateSecretBox(
                        validBoxJson, 2, "2", pair.Item1, pair.Item2, circleId, 1, null, trustedA, emptyRemoved);
                    Assert.Equal(ExchangeCircleRotationDecision.Adopt, res.Decision);
                    Assert.True(res.ShouldAck);
                    Assert.False(res.NeedsFollowUpRotation);
                    Assert.Equal(Str(expValid, "circleSecret"), res.Payload!.CircleSecret);
                    Assert.Equal(2U, res.Payload.Epoch);
                    Assert.Equal(1U, res.Payload.PrevEpoch);
                    Assert.Contains(removedDId, res.MergedRemovedDeviceIds);
                }

                // Removed device cannot open epoch 2 box (no-entry).
                ExchangeCircleRotationResult removedRes = ExchangeCircleRotation.EvaluateSecretBox(
                    validBoxJson, 2, "2", removedDId, removedDKey, circleId, 1, null, trustedA, emptyRemoved);
                Assert.Equal(ExchangeCircleRotationDecision.Reject, removedRes.Decision);
                Assert.Equal("no-entry", removedRes.Reason);

                // Tie-breakers.
                object[] ties = Arr(doc, "tieBreakers");
                Assert.Equal(2, ties.Length);

                // 1) concurrent-higher-epoch-wins
                Dictionary<string, object> higher = (Dictionary<string, object>)ties[0];
                Dictionary<string, object> ep2 = Dict(higher, "epoch2");
                Dictionary<string, object> ep3 = Dict(higher, "epoch3");
                string ep3Json = Json.Serialize(Dict(ep3, "box"));
                Assert.True(ExchangeCircleRotation.TryComputeBoxHash(ep3Json, out byte[]? ep3Hash, out _));
                Assert.Equal(Str(ep3, "boxHash"), ExchangeCircle.ToLowerHex(ep3Hash!));
                Assert.True(ExchangeCircleRotation.CompareRotationCandidates(3, ep3Hash!, 2, FromHex(Str(ep2, "boxHash"))) > 0);
                ExchangeCircleRotationResult ep3Res = ExchangeCircleRotation.EvaluateSecretBox(
                    ep3Json, 3, "3", tabletCId, tabletCKey, circleId, 2, FromHex(Str(ep2, "boxHash")), trustedA, new HashSet<string>(StringComparer.Ordinal) { removedDId });
                Assert.Equal(ExchangeCircleRotationDecision.Adopt, ep3Res.Decision);
                Assert.Equal("higher-epoch", ep3Res.Reason);
                Assert.Equal(Str(Dict(ep3, "expectedClearPayload"), "circleSecret"), ep3Res.Payload!.CircleSecret);

                // 2) concurrent-equal-epoch-smaller-box-hash-wins + reversed keys invariance
                Dictionary<string, object> equal = (Dictionary<string, object>)ties[1];
                Dictionary<string, object> candA = Dict(equal, "candidateA");
                Dictionary<string, object> candB = Dict(equal, "candidateB");
                string boxAJson = Json.Serialize(Dict(candA, "box"));
                string boxARevJson = Json.Serialize(Dict(candA, "boxWithReversedKeys"));
                string boxBJson = Json.Serialize(Dict(candB, "box"));

                Assert.True(ExchangeCircleRotation.TryComputeBoxHash(boxAJson, out byte[]? hashA, out _));
                Assert.True(ExchangeCircleRotation.TryComputeBoxHash(boxARevJson, out byte[]? hashARev, out _));
                Assert.True(ExchangeCircleRotation.TryComputeBoxHash(boxBJson, out byte[]? hashB, out _));
                Assert.Equal(Str(candA, "boxHash"), ExchangeCircle.ToLowerHex(hashA!));
                Assert.Equal(Str(candA, "boxHash"), ExchangeCircle.ToLowerHex(hashARev!));
                Assert.Equal(Str(candB, "boxHash"), ExchangeCircle.ToLowerHex(hashB!));
                Assert.True(ExchangeCircleRotation.CompareBoxHash(hashA!, hashB!) < 0);
                Assert.True(ExchangeCircleRotation.CompareRotationCandidates(2, hashA!, 2, hashB!) > 0);

                // Duplicate recipient in box.keys is rejected.
                Dictionary<string, object> dupBox = Dict(candA, "box");
                object[] dupKeys = Arr(dupBox, "keys");
                dupBox["keys"] = new[] { dupKeys[0], dupKeys[0] };
                Assert.False(ExchangeCircleRotation.TryComputeBoxHash(Json.Serialize(dupBox), out _, out string dupErr));
                Assert.Equal("duplicate-recipient", dupErr);

                // Losing remover (tabletC) adopts A, keeps union {removedD, phoneB}, flags NeedsFollowUpRotation = true.
                var trustedAC = new Dictionary<string, byte[]>(StringComparer.Ordinal) { [pcAId] = pcAKem, [tabletCId] = tabletCKem };
                ExchangeCircleRotationResult loserRes = ExchangeCircleRotation.EvaluateSecretBox(
                    boxAJson, 2, "2", tabletCId, tabletCKey, circleId, 2, hashB,
                    trustedAC, new HashSet<string>(StringComparer.Ordinal) { phoneBId });
                Assert.Equal(ExchangeCircleRotationDecision.Adopt, loserRes.Decision);
                Assert.Equal("smaller-box-hash", loserRes.Reason);
                Assert.True(loserRes.ShouldAck);
                Assert.True(loserRes.NeedsFollowUpRotation);
                Assert.Contains(phoneBId, loserRes.MergedRemovedDeviceIds);
                Assert.Contains(removedDId, loserRes.MergedRemovedDeviceIds);

                // Winner (pcA) receiving loser B keeps current and acks B.
                ExchangeCircleRotationResult winnerRes = ExchangeCircleRotation.EvaluateSecretBox(
                    boxBJson, 2, "2", pcAId, pcAKey, circleId, 2, hashA,
                    trustedAC, new HashSet<string>(StringComparer.Ordinal) { removedDId });
                Assert.Equal(ExchangeCircleRotationDecision.KeepCurrent, winnerRes.Decision);
                Assert.Equal("lost-tie-breaker", winnerRes.Reason);
                Assert.True(winnerRes.ShouldAck);
                Assert.False(winnerRes.NeedsFollowUpRotation);

                // Negative cases.
                foreach (object negObj in Arr(doc, "negative"))
                {
                    var neg = (Dictionary<string, object>)negObj;
                    string negName = Str(neg, "name");
                    string negBoxJson = Json.Serialize(Dict(neg, "box"));
                    if (negName == "box-from-removed-device")
                    {
                        var trustedWithRemoved = new Dictionary<string, byte[]>(StringComparer.Ordinal)
                        {
                            [pcAId] = pcAKem,
                            [removedDId] = removedDKem,
                        };
                        var localRemoved = new HashSet<string>(Arr(neg, "localRemovedDeviceIds").Cast<string>(), StringComparer.Ordinal);
                        ExchangeCircleRotationResult r = ExchangeCircleRotation.EvaluateSecretBox(
                            negBoxJson, 3, "3", tabletCId, tabletCKey, circleId, 2, null, trustedWithRemoved, localRemoved);
                        Assert.Equal(ExchangeCircleRotationDecision.Reject, r.Decision);
                        Assert.Equal("sender-removed", r.Reason);
                    }
                    else if (negName == "box-from-non-member")
                    {
                        ExchangeCircleRotationResult r = ExchangeCircleRotation.EvaluateSecretBox(
                            negBoxJson, 3, "3", tabletCId, tabletCKey, circleId, 2, null, trustedA, emptyRemoved);
                        Assert.Equal(ExchangeCircleRotationDecision.Reject, r.Decision);
                        Assert.Equal("sender-not-member", r.Reason);
                    }
                    else if (negName == "old-epoch-replay")
                    {
                        ExchangeCircleRotationResult r = ExchangeCircleRotation.EvaluateSecretBox(
                            negBoxJson, 2, "2", tabletCId, tabletCKey, circleId, 3, ep3Hash, trustedA, emptyRemoved);
                        Assert.Equal(ExchangeCircleRotationDecision.Reject, r.Decision);
                        Assert.Equal("anti-rollback", r.Reason);
                        Assert.True(r.Superseded);
                    }
                    else
                    {
                        throw new InvalidOperationException("Unhandled negative case: " + negName);
                    }
                }
            }
        }

        // ---- 04-sas-commitment.json: commitB, sasDigest, DDD DDD code, sas join box ----

        [Fact]
        public void Vector04_SasCommitmentReplaysValidAndNegativeCases()
        {
            Dictionary<string, Dictionary<string, object>> devices = DevicesByName(LoadDoc("00-test-devices.json"));
            Dictionary<string, object> doc = LoadDoc("04-sas-commitment.json");
            Dictionary<string, object> valid = Dict(doc, "valid");

            string sessionId = Str(valid, "sessionId");
            byte[] sessionIdRaw = B64U(sessionId);
            byte[] scopeBytes = Encoding.UTF8.GetBytes(Str(valid, "scopeBytesUtf8"));
            string approverId = Str(valid, "approverDeviceId");
            byte[] approverKem = B64U(Str(valid, "approverKem"));
            string joinerId = Str(valid, "joinerDeviceId");
            byte[] joinerKem = B64U(Str(valid, "joinerKem"));
            byte[] nonceA = B64U(Str(valid, "nonceA"));
            byte[] nonceB = B64U(Str(valid, "nonceB"));

            byte[] commitB = ExchangeCircleSas.ComputeCommitB(sessionIdRaw, scopeBytes, joinerId, joinerKem, nonceB);
            Assert.Equal(Str(valid, "commitB"), ExchangeE2e.Base64UrlEncode(commitB));
            Assert.True(ExchangeCircleSas.VerifyCommitB(sessionIdRaw, scopeBytes, joinerId, joinerKem, nonceB, commitB));

            byte[] sasDigest = ExchangeCircleSas.ComputeSas(
                sessionIdRaw, scopeBytes, approverId, approverKem, joinerId, joinerKem, nonceA, nonceB, out string sasCode);
            Assert.Equal(Str(valid, "sasDigest"), ExchangeE2e.Base64UrlEncode(sasDigest));
            Assert.Equal(Str(valid, "sasCode"), sasCode);

            string boxJson = Json.Serialize(Dict(Dict(Dict(valid, "frames"), "boxPut"), "box"));
            Dictionary<string, object> expClear = Dict(valid, "expectedClearPayload");
            using (ExchangeDeviceKey joinerKey = ExchangeDeviceKey.FromPrivateScalar(FromHex(Str(devices["dev-phone-b"], "privateKey"))))
            {
                Assert.True(ExchangeCircleLink.TryOpenJoinBoxWithPinnedKey(
                    boxJson, sessionId, ExchangeCircleLink.JoinMethodSas, approverId, approverKem, sasDigest,
                    joinerId, joinerKey, out ExchangeCircleJoinPayload? payload, out string failure), failure);
                Assert.Equal(Str(expClear, "method"), payload!.Method);
                Assert.Equal(Str(expClear, "circleSecret"), payload.CircleSecret);
                Assert.Equal(Str(expClear, "proof"), payload.Proof);
            }

            foreach (object negObj in Arr(doc, "negative"))
            {
                var neg = (Dictionary<string, object>)negObj;
                string negName = Str(neg, "name");
                if (negName == "mismatched-commitment")
                {
                    byte[] badNonceB = B64U(Str(neg, "revealedNonceB"));
                    byte[] recomputed = ExchangeCircleSas.ComputeCommitB(sessionIdRaw, scopeBytes, joinerId, joinerKem, badNonceB);
                    Assert.Equal(Str(neg, "recomputedCommit"), ExchangeE2e.Base64UrlEncode(recomputed));
                    Assert.False(ExchangeCircleSas.VerifyCommitB(sessionIdRaw, scopeBytes, joinerId, joinerKem, badNonceB, commitB));
                }
                else if (negName == "altered-approver-key")
                {
                    byte[] altApprover = B64U(Str(neg, "alteredApproverKem"));
                    byte[] d = ExchangeCircleSas.ComputeSas(sessionIdRaw, scopeBytes, approverId, altApprover, joinerId, joinerKem, nonceA, nonceB, out string code);
                    Assert.Equal(Str(neg, "recomputedSasDigest"), ExchangeE2e.Base64UrlEncode(d));
                    Assert.Equal(Str(neg, "recomputedSasCode"), code);
                    Assert.False(ExchangeE2e.FixedTimeEquals(d, sasDigest));
                }
                else if (negName == "altered-joiner-key")
                {
                    byte[] altJoiner = B64U(Str(neg, "alteredJoinerKem"));
                    byte[] d = ExchangeCircleSas.ComputeSas(sessionIdRaw, scopeBytes, approverId, approverKem, joinerId, altJoiner, nonceA, nonceB, out string code);
                    Assert.Equal(Str(neg, "recomputedSasDigest"), ExchangeE2e.Base64UrlEncode(d));
                    Assert.Equal(Str(neg, "recomputedSasCode"), code);
                    Assert.False(ExchangeE2e.FixedTimeEquals(d, sasDigest));
                }
                else
                {
                    throw new InvalidOperationException("Unhandled negative case: " + negName);
                }
            }
        }

        // ---- 05-password-change-keep-devices.json ----

        [Fact]
        public void Vector05_PasswordChangeKeepDevicesMatchesContract()
        {
            Dictionary<string, object> devicesDoc = LoadDoc("00-test-devices.json");
            Dictionary<string, Dictionary<string, object>> devices = DevicesByName(devicesDoc);
            Dictionary<string, object> circleDoc = Dict(devicesDoc, "circle");
            byte[] circleIdRaw = B64U(Str(circleDoc, "id"));
            byte[] epoch1Secret = B64U(Str(circleDoc, "epoch1Secret"));
            byte[] serverScope = ExchangeCircle.ServerScopeBytes("exchange.example.test:8443", "alice");
            string pcAId = Str(devices["dev-pc-a"], "deviceId");
            byte[] pcAKem = B64U(Str(Dict(devices["dev-pc-a"], "e2eKey"), "kem"));
            string expectedTag = ExchangeE2e.Base64UrlEncode(
                ExchangeCircle.ComputeTag(epoch1Secret, circleIdRaw, 1, serverScope, pcAId, pcAKem));

            Dictionary<string, object> doc = LoadDoc("05-password-change-keep-devices.json");
            object[] cases = Arr(doc, "cases");
            Assert.Equal(3, cases.Length);
            foreach (object item in cases)
            {
                var c = (Dictionary<string, object>)item;
                string name = Str(c, "name");
                Dictionary<string, object> req = Dict(c, "request");
                Dictionary<string, object> exp = Dict(c, "expected");
                bool keepDevices = ExchangeCircle.ParseKeepDevices(req);
                bool expectOthersPreserved = (bool)exp["otherDeviceTokensPreserved"];
                Assert.Equal(expectOthersPreserved, keepDevices);
                Assert.False((bool)exp["circleSecretRotated"]);
                Assert.True((bool)exp["circleTagUnchanged"]);

                if (exp.TryGetValue("unchangedCircleRecord", out object? recObj) && recObj is Dictionary<string, object> recMap)
                {
                    Assert.True(ExchangeCircleRecord.TryFromMap(recMap, out ExchangeCircleRecord? rec) && rec != null, name);
                    Assert.Equal(expectedTag, rec!.Tag);
                }
            }
        }

        // ---- DPAPI per-entry circle secret store ----

        [Fact]
        public void CircleSecretStoreUsesDpapiWithoutCollidingWithExchangeSecretsOrAccountJson()
        {
            var fakeRoot = new FakeRegistryKey();
            RuntimeRegistry.UserOverride.Value = fakeRoot;

            var entry = new ExchangeAccountEntry
            {
                Id = "entry-circle-1",
                Host = "exchange.example.test",
                Port = 8443,
                Login = "alice",
                DeviceId = "cvICdUgbsDuahhItEKwSOg",
            };
            var deviceSecret = new ExchangeSecret { Token = "dev-tok-1", DevicePrivate = "priv-key-1" };
            var circleSecret = new ExchangeCircleSecret
            {
                CircleId = "24Ns3GBEVMb94CSQCJMrog",
                CircleSecret = "HdvnhEmzYfTM4WlnkmRR0UD1y2jtZsQFPzpV9OvPv3M",
                Epoch = 2,
                EpochBoxHash = "27798155b9c63ca7a2ffc6af217ebbd0cd1e9e391c3e7a96c758b412b0105433",
                EvictedDeviceIds = new List<string> { "7mcPz3ssh_n8B6a0ZGvDbA" },
            };

            DpapiRegistrySecretStore.Shared.Save(entry.Id, deviceSecret);
            DpapiRegistryCircleSecretStore.Shared.Save(entry.Id, circleSecret);

            IRuntimeRegistryKey? sub = fakeRoot.OpenSubKey(DpapiRegistryCircleSecretStore.SubKey);
            Assert.NotNull(sub);
            string? cipher = sub!.GetValue(DpapiRegistryCircleSecretStore.ValueName(entry.Id)) as string;
            Assert.False(string.IsNullOrEmpty(cipher));
            Assert.DoesNotContain(circleSecret.CircleId, cipher!);
            Assert.DoesNotContain(circleSecret.CircleSecret, cipher!);

            // ToString() is redacted.
            Assert.DoesNotContain(circleSecret.CircleId, circleSecret.ToString());
            Assert.DoesNotContain(circleSecret.CircleSecret, circleSecret.ToString());

            // Round-trip both stores independently.
            ExchangeSecret? loadedDev = DpapiRegistrySecretStore.Shared.Load(entry.Id);
            ExchangeCircleSecret? loadedCircle = DpapiRegistryCircleSecretStore.Shared.Load(entry.Id);
            Assert.NotNull(loadedDev);
            Assert.Equal("dev-tok-1", loadedDev!.Token);
            Assert.NotNull(loadedCircle);
            Assert.Equal(circleSecret.CircleId, loadedCircle!.CircleId);
            Assert.Equal(circleSecret.CircleSecret, loadedCircle.CircleSecret);
            Assert.Equal(circleSecret.Epoch, loadedCircle.Epoch);
            Assert.Equal(circleSecret.EpochBoxHash, loadedCircle.EpochBoxHash);
            Assert.Equal(circleSecret.EvictedDeviceIds, loadedCircle.EvictedDeviceIds);

            // Corrupt blob returns null safely.
            sub.SetValue(DpapiRegistryCircleSecretStore.ValueName("bad-entry"), "not-base64!!!", RegistryValueKind.String);
            Assert.Null(DpapiRegistryCircleSecretStore.Shared.Load("bad-entry"));

            // Delete removes only circle:<entryId>, leaving <entryId> intact.
            DpapiRegistryCircleSecretStore.Shared.Delete(entry.Id);
            Assert.Null(DpapiRegistryCircleSecretStore.Shared.Load(entry.Id));
            Assert.NotNull(DpapiRegistrySecretStore.Shared.Load(entry.Id));

            // Account entry JSON never carries circle secrets.
            string entryJson = ExchangeAccountEntry.SerializeList(new[] { entry });
            Assert.DoesNotContain(circleSecret.CircleSecret, entryJson);
            Assert.DoesNotContain(circleSecret.CircleId, entryJson);
        }

        // ---- helpers ----

        private static Dictionary<string, object> LoadDoc(string fileName)
        {
            string text = File.ReadAllText(Path.Combine(FixtureFolder, fileName), Encoding.UTF8);
            return (Dictionary<string, object>)Json.DeserializeObject(text);
        }

        private static Dictionary<string, Dictionary<string, object>> DevicesByName(Dictionary<string, object> doc)
        {
            var map = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
            foreach (object item in Arr(doc, "devices"))
            {
                var dev = (Dictionary<string, object>)item;
                map[Str(dev, "name")] = dev;
            }
            return map;
        }

        private static Dictionary<string, object> Dict(Dictionary<string, object> parent, string key)
            => (Dictionary<string, object>)parent[key];

        private static object[] Arr(Dictionary<string, object> parent, string key)
            => (object[])parent[key];

        private static string Str(Dictionary<string, object> parent, string key)
            => (string)parent[key];

        private static long Long(Dictionary<string, object> parent, string key)
            => Convert.ToInt64(parent[key], CultureInfo.InvariantCulture);

        private static uint UInt(Dictionary<string, object> parent, string key)
            => Convert.ToUInt32(parent[key], CultureInfo.InvariantCulture);

        private static byte[] B64U(string text)
            => ExchangeE2e.Base64UrlDecode(text) ?? throw new InvalidDataException("Invalid base64url: " + text);

        private static byte[] FromHex(string hex)
            => ExchangeCircle.TryFromHex(hex, out byte[]? bytes) && bytes != null
                ? bytes
                : throw new InvalidDataException("Invalid hex: " + hex);

        private static byte[] StripCr(byte[] bytes)
        {
            var list = new List<byte>(bytes.Length);
            foreach (byte b in bytes)
                if (b != (byte)'\r') list.Add(b);
            return list.ToArray();
        }

        private sealed class FakeRegistryKey : IRuntimeRegistryKey
        {
            private readonly Dictionary<string, (object Value, RegistryValueKind Kind)> _values =
                new Dictionary<string, (object, RegistryValueKind)>(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, FakeRegistryKey> _subKeys =
                new Dictionary<string, FakeRegistryKey>(StringComparer.OrdinalIgnoreCase);

            public IRuntimeRegistryKey? OpenSubKey(string path, bool writable = false)
                => Navigate(path, create: false);

            public IRuntimeRegistryKey CreateSubKey(string path)
                => Navigate(path, create: true)!;

            public string[] GetValueNames() => _values.Keys.ToArray();
            public string[] GetSubKeyNames() => _subKeys.Keys.ToArray();

            public object? GetValue(string name, object? fallback = null, RegistryValueOptions options = RegistryValueOptions.None)
                => _values.TryGetValue(name, out var pair) ? pair.Value : fallback;

            public RegistryValueKind GetValueKind(string name) => _values[name].Kind;

            public void SetValue(string name, object value, RegistryValueKind kind)
                => _values[name] = (value, kind);

            public void DeleteValue(string name, bool throwOnMissingValue = false)
            {
                if (!_values.Remove(name) && throwOnMissingValue) throw new ArgumentException(name);
            }

            public void DeleteSubKey(string path, bool throwOnMissingSubKey = false)
            {
                if (!_subKeys.Remove(path) && throwOnMissingSubKey) throw new ArgumentException(path);
            }

            public void DeleteSubKeyTree(string path, bool throwOnMissingSubKey = false)
                => DeleteSubKey(path, throwOnMissingSubKey);

            public void Dispose() { }

            private FakeRegistryKey? Navigate(string path, bool create)
            {
                FakeRegistryKey current = this;
                foreach (string part in path.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!current._subKeys.TryGetValue(part, out FakeRegistryKey? next))
                    {
                        if (!create) return null;
                        next = new FakeRegistryKey();
                        current._subKeys[part] = next;
                    }
                    current = next;
                }
                return current;
            }
        }
    }
}
