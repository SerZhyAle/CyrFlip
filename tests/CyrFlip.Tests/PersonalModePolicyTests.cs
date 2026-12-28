using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using CyrFlip;
using Xunit;

namespace CyrFlip.Tests
{
    public sealed class PersonalModePolicyTests
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc);
        private static readonly byte[] CircleId16 = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
        private static readonly byte[] CircleSecret32 = Enumerable.Range(17, 32).Select(i => (byte)i).ToArray();
        private static readonly string CircleIdB64 = ExchangeE2e.Base64UrlEncode(CircleId16);
        private static readonly string CircleSecretB64 = ExchangeE2e.Base64UrlEncode(CircleSecret32);

        private const string SelfScalarHex = "4612c550263fc8ad58375df3f557aac531d26850903e55a9f23f21d8534e8ac8";
        private const string MemberScalarHex = "f4ec9b33b792c372c1d2c566383440102e54a1f6d73c9d9566e22d44e119a312";
        private const string RetainedScalarHex = "11223344556677889900aabbccddeeff11223344556677889900aabbccddeeff";
        private const string RogueScalarHex = "223344556677889900aabbccddeeff11223344556677889900aabbccddeeff11";

        private static byte[] Hex(string hex)
        {
            var bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
                bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return bytes;
        }

        private static byte[] ScopeOf(ExchangeAccountEntry entry)
            => ExchangeCircle.ServerScopeBytes(entry.Address, entry.Login);

        private static ExchangeCircleSecret MakeCircleState(uint epoch = 1) => new ExchangeCircleSecret
        {
            CircleId = CircleIdB64,
            CircleSecret = CircleSecretB64,
            Epoch = epoch,
        };

        private static ExchangePeer MakeCirclePeer(string deviceId, ExchangeDeviceKey key, byte[] scope,
            uint epoch = 1, bool notesRole = true, bool scheduleRole = false, bool badTag = false)
        {
            ExchangeCircleRecord rec = ExchangeCircle.BuildRecord(CircleSecret32, CircleId16, epoch, scope, deviceId, key.PublicKem);
            if (badTag)
            {
                byte[] wrongTag = Enumerable.Repeat((byte)0xAA, ExchangeCircle.TagSize).ToArray();
                rec.Tag = ExchangeE2e.Base64UrlEncode(wrongTag);
            }
            var roles = new List<string> { ExchangeWire.RoleClipboard };
            if (notesRole) roles.Add(ExchangeWire.RoleNotes);
            return new ExchangePeer
            {
                DeviceId = deviceId,
                Name = "Peer-" + deviceId,
                Capable = true,
                CircleCapable = true,
                CommandCapable = true,
                ScheduleCapable = scheduleRole,
                Circle = rec,
                Kem = key.PublicKemBase64Url,
                Roles = roles,
                Online = true,
                UpdatedAtUtcTicks = Now.Ticks,
            };
        }

        private static AppCommandManifest TestManifest()
        {
            const string json = @"{ ""schemaVersion"": 1, ""product"": ""CyrFlip"", ""exe"": ""CyrFlip.exe"", ""cliVersion"": ""1.26"", ""commands"": [
  { ""name"": ""status"", ""coldStart"": ""refuse"", ""risk"": ""safe"", ""remote"": { ""confirm"": ""grant"" }, ""args"": [] },
  { ""name"": ""hotkeys pause"", ""coldStart"": ""refuse"", ""risk"": ""safe"", ""remote"": { ""confirm"": ""device"" },
    ""args"": [ { ""name"": ""paused"", ""kind"": ""bool"", ""required"": true } ] },
  { ""name"": ""note list"", ""coldStart"": ""refuse"", ""risk"": ""reads-user-data"", ""remote"": { ""confirm"": ""grant"" }, ""args"": [] },
  { ""name"": ""device shutdown"", ""coldStart"": ""refuse"", ""risk"": ""device-power"", ""remote"": { ""confirm"": ""grant"" }, ""args"": [] },
  { ""name"": ""exchange mode"", ""coldStart"": ""refuse"", ""risk"": ""leaves-machine"", ""args"": [] }
] }";
            return AppCommandManifest.Parse(Encoding.UTF8.GetBytes(json));
        }

        private static RemoteControlRequest MakeRequest(string verb, Dictionary<string, object>? args = null, DateTime? issued = null)
        {
            var map = new Dictionary<string, object>
            {
                ["v"] = 1,
                ["verb"] = verb,
                ["issuedAt"] = (issued ?? Now).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
            };
            if (args != null) map["args"] = args;
            byte[] utf8 = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(map));
            RemoteControlRequest? parsed = RemoteControlRequest.TryParse(utf8, out string reason);
            Assert.True(parsed != null, reason);
            return parsed!;
        }

        [Fact]
        public void RemoteAccessModeDefaultsStrictIsLocalOnlyAndRoundTrips()
        {
            var fresh = new AppConfig();
            Assert.Equal(AppConfig.RemoteAccessModeStrict, fresh.RemoteAccessMode);
            Assert.False(fresh.IsPersonalMode);
            Assert.Equal(AppConfig.RemoteAccessModeStrict, AppConfig.NormalizeRemoteAccessMode("bogus"));
            Assert.Equal(AppConfig.RemoteAccessModePersonal, AppConfig.NormalizeRemoteAccessMode(" Personal "));

            Assert.True(SettingsFileInventory.Excluded.ContainsKey("RemoteAccessMode"));
            Assert.DoesNotContain(SettingsFileInventory.Exported, e => e.Key == "RemoteAccessMode");
            Assert.DoesNotContain(SettingsStandard.Groups.SelectMany(g => g.Keys), k => k == "RemoteAccessMode");

            var key = new MemoryConfigKey();
            fresh.RemoteAccessMode = AppConfig.RemoteAccessModePersonal;
            fresh.SaveTo(key);
            Assert.Equal("personal", key.Values["RemoteAccessMode"]);
            AppConfig reloaded = AppConfig.LoadFrom(key, out _);
            Assert.True(reloaded.IsPersonalMode);
        }

        [Fact]
        public void RetainedPeersOmittedWhenEmptyAndRoundTripWhenSet()
        {
            var entry = new ExchangeAccountEntry
            {
                Id = "acc-1",
                Host = "home.example",
                Port = 443,
                Login = "alice",
                DeviceId = "self",
            };
            string emptyJson = ExchangeAccountEntry.SerializeList(new[] { entry });
            Assert.DoesNotContain("retainedPeers", emptyJson);

            entry.RetainedPeers["legacy-1"] = "kem-legacy";
            string withRetained = ExchangeAccountEntry.SerializeList(new[] { entry });
            Assert.Contains("retainedPeers", withRetained);

            ExchangeAccountEntry roundTripped = ExchangeAccountEntry.DeserializeList(withRetained).Single();
            Assert.Equal("kem-legacy", roundTripped.RetainedPeers["legacy-1"]);
        }

        [Fact]
        public void PersonalModeGrantsAllRemoteVerbsAndPreservesStrictBoundaries()
        {
            AppCommandManifest manifest = TestManifest();
            RemoteControlRequest deviceConfirmReq = MakeRequest("hotkeys pause", new Dictionary<string, object> { ["paused"] = true });
            RemoteControlRequest powerReq = MakeRequest("device shutdown");
            RemoteControlRequest readReq = MakeRequest("note list");
            RemoteControlRequest localOnlyReq = MakeRequest("exchange mode");
            RemoteControlRequest expiredReq = MakeRequest("status", issued: Now.AddHours(-1));

            // Verified circle member in personal mode runs everything (even confirm: device) with no prompt, no listening flag, and no grant.
            RemoteControlVerdict vConfirm = RemoteControlPolicy.Decide(deviceConfirmReq, "", listening: false, grant: null,
                manifest, Now, personalMode: true, isVerifiedCircleMember: true, isRetainedPeer: false, peerDeclaresCircle: true);
            Assert.Equal(RemoteControlVerdictKind.Run, vConfirm.Kind);
            Assert.True(vConfirm.PersonalVerifiedMember);

            RemoteControlVerdict vPower = RemoteControlPolicy.Decide(powerReq, "", listening: false, grant: null,
                manifest, Now, personalMode: true, isVerifiedCircleMember: true, isRetainedPeer: false, peerDeclaresCircle: true);
            Assert.Equal(RemoteControlVerdictKind.Run, vPower.Kind);
            Assert.Equal(RemoteControl.DevicePowerClass, vPower.Spec!.Risk);

            RemoteControlVerdict vRead = RemoteControlPolicy.Decide(readReq, "", listening: false, grant: null,
                manifest, Now, personalMode: true, isVerifiedCircleMember: true, isRetainedPeer: false, peerDeclaresCircle: true);
            Assert.Equal(RemoteControlVerdictKind.Run, vRead.Kind);

            // Local-only verbs stay non-remote and expired requests stay expired.
            RemoteControlVerdict vLocal = RemoteControlPolicy.Decide(localOnlyReq, "", listening: false, grant: null,
                manifest, Now, personalMode: true, isVerifiedCircleMember: true, isRetainedPeer: false, peerDeclaresCircle: true);
            Assert.Equal(RemoteControlVerdictKind.Refuse, vLocal.Kind);
            Assert.Equal(AppCommandReasons.UnknownVerb, vLocal.Refusal!.Reason);

            RemoteControlVerdict vExpired = RemoteControlPolicy.Decide(expiredReq, "", listening: false, grant: null,
                manifest, Now, personalMode: true, isVerifiedCircleMember: true, isRetainedPeer: false, peerDeclaresCircle: true);
            Assert.Equal(RemoteControlVerdictKind.Refuse, vExpired.Kind);
            Assert.Equal(RemoteControl.Expired, vExpired.Refusal!.Reason);

            // Mixed account: retained non-circle-v1 peer stays strictly under strict rules.
            RemoteControlGrant safeGrant = RemoteControlGrant.Ticked("acc-1", "legacy-1", "Old PC", manifest);
            RemoteControlVerdict retainedOff = RemoteControlPolicy.Decide(deviceConfirmReq, "", listening: false, grant: safeGrant,
                manifest, Now, personalMode: true, isVerifiedCircleMember: false, isRetainedPeer: true, peerDeclaresCircle: false);
            Assert.Equal(RemoteControlVerdictKind.Refuse, retainedOff.Kind);
            Assert.Equal(RemoteControl.NotPermitted, retainedOff.Refusal!.Reason);

            RemoteControlVerdict retainedConfirm = RemoteControlPolicy.Decide(deviceConfirmReq, "", listening: true, grant: safeGrant,
                manifest, Now, personalMode: true, isVerifiedCircleMember: false, isRetainedPeer: true, peerDeclaresCircle: false);
            Assert.Equal(RemoteControlVerdictKind.Ask, retainedConfirm.Kind);
            Assert.False(retainedConfirm.PersonalVerifiedMember);

            RemoteControlVerdict retainedUnpermitted = RemoteControlPolicy.Decide(readReq, "", listening: true, grant: safeGrant,
                manifest, Now, personalMode: true, isVerifiedCircleMember: false, isRetainedPeer: true, peerDeclaresCircle: false);
            Assert.Equal(RemoteControlVerdictKind.Refuse, retainedUnpermitted.Kind);
            Assert.Equal(RemoteControl.NotPermitted, retainedUnpermitted.Refusal!.Reason);

            // Retained peer that starts declaring circle-v1 without valid circle.tag is refused.
            RemoteControlVerdict upgradedUnverified = RemoteControlPolicy.Decide(deviceConfirmReq, "", listening: true, grant: safeGrant,
                manifest, Now, personalMode: true, isVerifiedCircleMember: false, isRetainedPeer: true, peerDeclaresCircle: true);
            Assert.Equal(RemoteControlVerdictKind.Refuse, upgradedUnverified.Kind);
            Assert.Equal(RemoteControl.NotPermitted, upgradedUnverified.Refusal!.Reason);

            // Rogue unlinked server-added device is refused even if listening is on and a grant exists.
            RemoteControlVerdict rogue = RemoteControlPolicy.Decide(deviceConfirmReq, "", listening: true, grant: safeGrant,
                manifest, Now, personalMode: true, isVerifiedCircleMember: false, isRetainedPeer: false, peerDeclaresCircle: false);
            Assert.Equal(RemoteControlVerdictKind.Refuse, rogue.Kind);
            Assert.Equal(RemoteControl.NotPermitted, rogue.Refusal!.Reason);
        }

        [Fact]
        public void RemoteViewAndExchangeStatusReportAlwaysAndOnInPersonalMode()
        {
            Dictionary<string, object> view = AppCommandManifest.Shipped.RemoteView("en", grant: null, personalVerifiedMember: true);
            var commands = ((object[])view["commands"]).Cast<Dictionary<string, object>>().ToList();
            Assert.NotEmpty(commands);
            foreach (Dictionary<string, object> cmd in commands)
            {
                var remote = (Dictionary<string, object>)cmd["remote"];
                Assert.Equal(RemoteControl.ConsentAlways, remote["access"]);
            }

            var config = new AppConfig
            {
                EnableExchangeClipboard = true,
                RemoteCommandsListen = false,
                RemoteAccessMode = AppConfig.RemoteAccessModePersonal,
                ExchangeClipboardAccounts = new List<ExchangeAccountEntry>
                {
                    new ExchangeAccountEntry { Id = "acc-1", Host = "home.example", Port = 443, Login = "alice", CircleCapable = true },
                },
            };
            AppCommandResponse status = AppCommandsExchangeStatus.Build(
                config,
                new Dictionary<string, RemoteStreamState> { ["acc-1"] = RemoteStreamState.Online },
                new Dictionary<string, DateTime?> { ["acc-1"] = Now },
                s => s);
            Assert.Equal(true, status.Data!["remoteCommands"]);
            Assert.Contains("commands", (string)status.Data["functions"]);

            config.EnableExchangeClipboard = false;
            AppCommandResponse moduleOff = AppCommandsExchangeStatus.Build(
                config,
                new Dictionary<string, RemoteStreamState>(),
                new Dictionary<string, DateTime?>(),
                s => s);
            Assert.Equal(false, moduleOff.Data!["remoteCommands"]);
            Assert.Equal("", (string)moduleOff.Data["functions"]);
        }

        [Fact]
        public void GrantsAndNewDeviceDefaultsSurviveSwitchToPersonalAndBackToStrict()
        {
            var manifest = AppCommandManifest.Shipped;
            RemoteControlGrant grant = RemoteControlGrant.Ticked("acc-1", "dev-1", "Laptop", manifest);
            RemoteControlGrant template = RemoteControlGrant.Ticked("acc-1", RemoteControlAccessTable.NewDevicesId,
                RemoteControlAccessTable.NewDevicesName, manifest);
            string serializedGrants = RemoteControlGrants.Serialize(new[] { grant }, manifest);
            string serializedDefaults = RemoteControlGrants.Serialize(new[] { template }, manifest);

            var config = new AppConfig
            {
                RemoteAccessMode = AppConfig.RemoteAccessModeStrict,
                RemoteCommandsListen = true,
                RemoteCommandGrants = serializedGrants,
                RemoteNewDeviceDefaults = serializedDefaults,
            };

            // Linking switches to personal without touching stored strict grants or defaults.
            var entry = new ExchangeAccountEntry { Id = "acc-1", Host = "home.example", Port = 443, Login = "alice", DeviceId = "self" };
            ExchangePersonalMode.ActivateOnLink(config, entry);
            Assert.True(config.IsPersonalMode);
            Assert.True(config.EnableExchangeClipboard);
            Assert.Equal(serializedGrants, config.RemoteCommandGrants);
            Assert.Equal(serializedDefaults, config.RemoteNewDeviceDefaults);

            // Switching locally back to strict restores the untouched grants immediately.
            config.RemoteAccessMode = AppConfig.RemoteAccessModeStrict;
            List<RemoteControlGrant> restored = RemoteControlGrants.Parse(config.RemoteCommandGrants, manifest, out _);
            Assert.Single(restored);
            Assert.Equal("dev-1", restored[0].DeviceId);
            Assert.Single(RemoteControlGrants.Parse(config.RemoteNewDeviceDefaults, manifest, out _));
        }

        [Fact]
        public void MixedAccountClipboardAndNotesRecipientsMatchContractRules()
        {
            using ExchangeDeviceKey selfKey = ExchangeDeviceKey.FromPrivateScalar(Hex(SelfScalarHex));
            using ExchangeDeviceKey memberKey = ExchangeDeviceKey.FromPrivateScalar(Hex(MemberScalarHex));
            using ExchangeDeviceKey retainedKey = ExchangeDeviceKey.FromPrivateScalar(Hex(RetainedScalarHex));
            using ExchangeDeviceKey rogueKey = ExchangeDeviceKey.FromPrivateScalar(Hex(RogueScalarHex));

            var entry = new ExchangeAccountEntry
            {
                Id = "acc-1",
                Host = "home.example",
                Port = 443,
                Login = "alice",
                DeviceId = "self",
                DeviceKem = selfKey.PublicKemBase64Url,
                CircleCapable = true,
            };
            entry.TrustedKeys["retained-1"] = retainedKey.PublicKemBase64Url;

            byte[] scope = ScopeOf(entry);
            var preLinkPeers = new[]
            {
                new ExchangePeer { DeviceId = "retained-1", Name = "OldPC", Capable = true, CircleCapable = false, Kem = retainedKey.PublicKemBase64Url, Roles = new List<string> { ExchangeWire.RoleClipboard, ExchangeWire.RoleNotes } },
            };

            var config = new AppConfig();
            ExchangePersonalMode.ActivateOnLink(config, entry, preLinkPeers);
            Assert.Single(entry.RetainedPeers);
            Assert.True(entry.RetainedPeers.ContainsKey("retained-1"));

            ExchangeCircleSecret circleState = MakeCircleState(epoch: 1);
            ExchangePeer verifiedPeer = MakeCirclePeer("member-1", memberKey, scope, epoch: 1, notesRole: true);
            ExchangePeer badTagPeer = MakeCirclePeer("badtag-1", rogueKey, scope, epoch: 1, notesRole: true, badTag: true);
            var roguePeer = new ExchangePeer
            {
                DeviceId = "rogue-1",
                Name = "Rogue",
                Capable = true,
                CircleCapable = false,
                Kem = rogueKey.PublicKemBase64Url,
                Roles = new List<string> { ExchangeWire.RoleClipboard, ExchangeWire.RoleNotes },
            };
            var allPeers = new List<ExchangePeer> { verifiedPeer, badTagPeer, preLinkPeers[0], roguePeer };

            HashSet<string> verifiedIds = ExchangePersonalMode.VerifyCirclePeerIds(entry, allPeers, circleState, scope, out _);
            Assert.Single(verifiedIds);
            Assert.Contains("member-1", verifiedIds);

            // Personal-mode learning pins only verified circle members, never rogue or bad-tag devices.
            Assert.True(ExchangePersonalMode.LearnVerified(entry.DeviceId, allPeers, entry.TrustedKeys, verifiedIds));
            Assert.True(entry.TrustedKeys.ContainsKey("member-1"));
            Assert.False(entry.TrustedKeys.ContainsKey("rogue-1"));
            Assert.False(entry.TrustedKeys.ContainsKey("badtag-1"));

            // Clipboard seals to verified circle member + retained non-circle-v1 peer only.
            List<ExchangePeer> clipRecipients = ExchangePersonalMode.SelectClipboardRecipients(entry, allPeers, verifiedIds, circleState.EvictedDeviceIds, 40);
            Assert.Equal(new[] { "member-1", "retained-1" }, clipRecipients.Select(p => p.DeviceId).OrderBy(x => x).ToArray());

            // Inbound clipboard accepts verified circle member and retained peer, refuses rogue and bad-tag devices.
            Assert.NotNull(ExchangePersonalMode.ResolveAllowedClipboardSenderKey(entry, "member-1", verifiedIds, circleState.EvictedDeviceIds, ExchangeClipboardService.DecodeKem));
            Assert.NotNull(ExchangePersonalMode.ResolveAllowedClipboardSenderKey(entry, "retained-1", verifiedIds, circleState.EvictedDeviceIds, ExchangeClipboardService.DecodeKem));
            Assert.Null(ExchangePersonalMode.ResolveAllowedClipboardSenderKey(entry, "rogue-1", verifiedIds, circleState.EvictedDeviceIds, ExchangeClipboardService.DecodeKem));
            Assert.Null(ExchangePersonalMode.ResolveAllowedClipboardSenderKey(entry, "badtag-1", verifiedIds, circleState.EvictedDeviceIds, ExchangeClipboardService.DecodeKem));

            // Notes seal to self + verified circle members holding notes role only.
            List<ExchangeE2eRecipient> noteRecipients = ExchangePersonalMode.SelectNoteRecipients(entry, allPeers, verifiedIds, ExchangeNotes.MaxRecipients);
            Assert.Equal(new[] { "member-1", "self" }, noteRecipients.Select(r => r.DeviceId).OrderBy(x => x).ToArray());

            // Upgrading retained-1 to declare circle-v1 deletes it from RetainedPeers (item JG).
            var upgradedLegacy = new ExchangePeer
            {
                DeviceId = "retained-1",
                Name = "OldPC",
                Capable = true,
                CircleCapable = true,
                Kem = retainedKey.PublicKemBase64Url,
            };
            Assert.True(ExchangePersonalMode.PruneRetainedPeers(entry, new[] { verifiedPeer, upgradedLegacy }, circleState.EvictedDeviceIds));
            Assert.Empty(entry.RetainedPeers);
        }

        [Fact]
        public void NotesSyncGateAutoBindsInPersonalModeWhileKeepingModuleOffDormant()
        {
            var entry = new ExchangeAccountEntry
            {
                Id = "acc-circle",
                Host = "home.example",
                Port = 443,
                Login = "alice",
                CircleCapable = true,
                Features = new List<string> { ExchangeWire.FeatureSealed, ExchangeWire.FeatureNotes },
            };
            var config = new AppConfig
            {
                RemoteAccessMode = AppConfig.RemoteAccessModePersonal,
                EnableExchangeClipboard = true,
                EnableQuickNotes = false,
                QuickNotesSync = false,
                ExchangeClipboardAccounts = new List<ExchangeAccountEntry> { entry },
            };

            // EnableQuickNotes=0 strictly stays dormant (never reads/creates quick-notes.log).
            Assert.False(NotesSyncGate.Live(config));

            // Turning EnableQuickNotes on auto-binds to the linked notes-capable entry without needing QuickNotesSync=1.
            config.EnableQuickNotes = true;
            Assert.True(NotesSyncGate.Live(config));
            Assert.Equal("acc-circle", NotesSyncGate.Entry(config)!.Id);
            Assert.NotNull(NotesSyncGate.StatusText(config, false, null, default, s => s));

            // Without FeatureNotes on the server, personal auto-bind stays off.
            entry.Features.Clear();
            Assert.False(NotesSyncGate.Live(config));
        }
    }
}
