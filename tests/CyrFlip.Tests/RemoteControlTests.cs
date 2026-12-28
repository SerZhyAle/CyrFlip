using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using CyrFlip;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>
    /// The pure half of the REMOTE-CONTROL target (ticket CYRFLP-0140): the payload of a request read strictly, the order
    /// a request is decided in, the time window, the ring, the answer's bound, the grants, and the shipped manifest's
    /// <c>remote</c> members. No stream, no sealing, no window and no DPAPI: the cases that need two live devices (R1 to
    /// R10 of the contract) are the owner's device test.
    /// </summary>
    public class RemoteControlTests
    {
        private static readonly DateTime Now = new DateTime(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc);

        private static byte[] Payload(object payload) => Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(payload));

        private static Dictionary<string, object> Request(string verb, Dictionary<string, object>? args = null, DateTime? issued = null, int? ttl = null)
        {
            var map = new Dictionary<string, object>
            {
                ["v"] = 1,
                ["verb"] = verb,
                ["issuedAt"] = (issued ?? Now).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
            };
            if (args != null) map["args"] = args;
            if (ttl != null) map["ttlSeconds"] = ttl.Value;
            return map;
        }

        private static RemoteControlRequest Parsed(Dictionary<string, object> request)
        {
            RemoteControlRequest? r = RemoteControlRequest.TryParse(Payload(request), out string reason);
            Assert.True(r != null, "the request did not read: " + reason);
            return r!;
        }

        /// <summary>A manifest of four verbs: a safe remote one, a device-confirmed one, a non-remote one and a reads-user-data remote one.</summary>
        private static AppCommandManifest TestManifest()
        {
            const string json = @"{ ""schemaVersion"": 1, ""product"": ""CyrFlip"", ""exe"": ""CyrFlip.exe"", ""cliVersion"": ""1.1"", ""commands"": [
  { ""name"": ""layout current"", ""coldStart"": ""refuse"", ""risk"": ""safe"", ""remote"": { ""confirm"": ""grant"" },
    ""args"": [ { ""name"": ""json"", ""kind"": ""bool"" }, { ""name"": ""result"", ""kind"": ""path"" } ] },
  { ""name"": ""hotkeys pause"", ""coldStart"": ""refuse"", ""risk"": ""safe"", ""remote"": { ""confirm"": ""device"" },
    ""args"": [ { ""name"": ""paused"", ""kind"": ""bool"", ""required"": true }, { ""name"": ""json"", ""kind"": ""bool"" } ] },
  { ""name"": ""keepawake set"", ""coldStart"": ""refuse"", ""risk"": ""safe"", ""remote"": { ""confirm"": ""grant"" },
    ""args"": [ { ""name"": ""system"", ""kind"": ""bool"" }, { ""name"": ""minutes"", ""kind"": ""int"" }, { ""name"": ""out"", ""kind"": ""path"" } ] },
  { ""name"": ""scenario run"", ""coldStart"": ""oneshot"", ""risk"": ""writes-user-data"",
    ""args"": [ { ""name"": ""name"", ""kind"": ""string"" } ] },
  { ""name"": ""note list"", ""coldStart"": ""refuse"", ""risk"": ""reads-user-data"", ""remote"": { ""confirm"": ""grant"" },
    ""args"": [ { ""name"": ""limit"", ""kind"": ""int"" } ] },
  { ""name"": ""odd confirm"", ""coldStart"": ""refuse"", ""risk"": ""safe"", ""remote"": { ""confirm"": ""whenever"" }, ""args"": [] }
] }";
            return AppCommandManifest.Parse(Encoding.UTF8.GetBytes(json));
        }

        private static RemoteControlGrant SafeAlways() => RemoteControlGrant.Ticked("entry", "ctrl", "Phone");

        private static RemoteControlVerdict Decide(Dictionary<string, object> request, bool listening = true, RemoteControlGrant? grant = null, bool noGrant = false)
        {
            RemoteControlRequest? r = RemoteControlRequest.TryParse(Payload(request), out string reason);
            return RemoteControlPolicy.Decide(r, reason, listening, noGrant ? null : grant ?? SafeAlways(), TestManifest(), Now);
        }

        private static void AssertRefused(RemoteControlVerdict verdict, string reason, int exit)
        {
            Assert.Equal(RemoteControlVerdictKind.Refuse, verdict.Kind);
            Assert.NotNull(verdict.Refusal);
            Assert.Equal("refused", verdict.Refusal!.Status);
            Assert.Equal(reason, verdict.Refusal.Reason);
            Assert.Equal(exit, verdict.Refusal.Exit);
        }

        // ------------------------------------------------------------------ the payload (rule 5)

        [Fact]
        public void AWellFormedRequestReadsWithTheDefaultTtl()
        {
            RemoteControlRequest r = Parsed(Request("layout current"));
            Assert.Equal("layout current", r.Verb);
            Assert.Empty(r.Args);
            Assert.Equal(RemoteControl.DefaultTtlSeconds, r.TtlSeconds);
            Assert.Equal(Now, r.IssuedAtUtc);
            Assert.Equal(Now.AddSeconds(120 + 300), r.WindowEndUtc);
        }

        [Fact]
        public void AnUnknownMemberOfTheRequestIsNeverIgnored()
        {
            Dictionary<string, object> request = Request("layout current");
            request["force"] = true;
            Assert.Null(RemoteControlRequest.TryParse(Payload(request), out string reason));
            Assert.Equal(AppCommandReasons.BadArgument, reason);
        }

        [Fact]
        public void ANewerPayloadVersionIsSchemaAndAMissingOneIsBadArgument()
        {
            Dictionary<string, object> newer = Request("status");
            newer["v"] = 2;
            Assert.Null(RemoteControlRequest.TryParse(Payload(newer), out string reason));
            Assert.Equal(AppCommandReasons.Schema, reason);

            Dictionary<string, object> none = Request("status");
            none.Remove("v");
            Assert.Null(RemoteControlRequest.TryParse(Payload(none), out reason));
            Assert.Equal(AppCommandReasons.BadArgument, reason);
        }

        [Theory]
        [InlineData(9)]
        [InlineData(601)]
        public void ATtlOutsideTenToSixHundredDoesNotRead(int ttl)
            => Assert.Null(RemoteControlRequest.TryParse(Payload(Request("status", ttl: ttl)), out _));

        [Fact]
        public void AnIssuedAtWithoutAZoneDoesNotRead()
        {
            Dictionary<string, object> request = Request("status");
            request["issuedAt"] = "2026-11-20T12:00:00";
            Assert.Null(RemoteControlRequest.TryParse(Payload(request), out _));
            request["issuedAt"] = "2026-11-20T14:00:00+02:00";
            Assert.Equal(Now, Parsed(request).IssuedAtUtc);
        }

        [Fact]
        public void APayloadAboveTheBoundIsTooLarge()
        {
            Assert.Null(RemoteControlRequest.TryParse(new byte[RemoteControl.MaxPayloadBytes + 1], out string reason));
            Assert.Equal(AppCommandReasons.TooLarge, reason);
        }

        // ------------------------------------------------------------------ the time window (rule 12)

        [Fact]
        public void TheWindowEndsAtIssuedAtPlusTtlPlusTheClockDifference()
        {
            RemoteControlRequest r = Parsed(Request("status", issued: Now.AddSeconds(-(60 + 300)), ttl: 60));
            Assert.False(r.IsExpired(Now));
            Assert.True(r.IsExpired(Now.AddSeconds(1)));
        }

        [Fact]
        public void ARequestFromMoreThanTheAllowedDifferenceAheadIsExpired()
        {
            Assert.False(Parsed(Request("status", issued: Now.AddSeconds(300))).IsExpired(Now));
            Assert.True(Parsed(Request("status", issued: Now.AddSeconds(301))).IsExpired(Now));
        }

        // ------------------------------------------------------------------ the order of the decision (rules 6 to 13)

        [Fact]
        public void WithTheSwitchOffEveryRequestIsNotPermitted()
        {
            AssertRefused(Decide(Request("layout current"), listening: false), RemoteControl.NotPermitted, AppCommandExit.Permission);
            // nothing else is looked at: even a verb that does not exist answers the same
            AssertRefused(Decide(Request("format disk"), listening: false), RemoteControl.NotPermitted, AppCommandExit.Permission);
        }

        [Fact]
        public void AControllerThatIsNotTickedIsNotPermitted()
            => AssertRefused(Decide(Request("layout current"), noGrant: true), RemoteControl.NotPermitted, AppCommandExit.Permission);

        [Fact]
        public void AnExpiredRequestIsRefusedWithExitTwo()
            => AssertRefused(Decide(Request("layout current", issued: Now.AddHours(-1))), RemoteControl.Expired, AppCommandExit.NotProven);

        [Theory]
        [InlineData("scenario run")]   // in the manifest, not remote
        [InlineData("format disk")]    // in no manifest
        [InlineData("odd confirm")]    // a confirm this reader does not know makes the verb not remote
        [InlineData("Layout Current")] // the verb is matched exactly, so a spelling cannot reach a hidden one
        public void AVerbThatIsNotRemoteIsUnknownVerb(string verb)
            => AssertRefused(Decide(Request(verb)), AppCommandReasons.UnknownVerb, AppCommandExit.Usage);

        [Fact]
        public void AnUnknownArgsMemberIsBadArgumentAndNothingRuns()
            => AssertRefused(Decide(Request("layout current", new Dictionary<string, object> { ["fast"] = true })),
                AppCommandReasons.BadArgument, AppCommandExit.Usage);

        [Theory]
        [InlineData("json")]
        [InlineData("result")]
        [InlineData("out")]
        public void JsonResultAndPathOptionsAreNeverRemoteArguments(string option)
        {
            string verb = option == "out" ? "keepawake set" : "layout current";
            object value = option == "json" ? (object)true : "C:\\temp\\x.png";
            AssertRefused(Decide(Request(verb, new Dictionary<string, object> { [option] = value })), AppCommandReasons.BadArgument, AppCommandExit.Usage);
        }

        [Fact]
        public void AValueOfTheWrongJsonTypeIsBadArgument()
        {
            AssertRefused(Decide(Request("keepawake set", new Dictionary<string, object> { ["system"] = "yes" })), AppCommandReasons.BadArgument, AppCommandExit.Usage);
            AssertRefused(Decide(Request("keepawake set", new Dictionary<string, object> { ["minutes"] = "10" })), AppCommandReasons.BadArgument, AppCommandExit.Usage);
        }

        [Fact]
        public void ArgumentsBecomeTokensTheLocalParserTakes()
        {
            RemoteControlVerdict v = Decide(Request("keepawake set", new Dictionary<string, object> { ["system"] = true, ["minutes"] = 30 }));
            Assert.Equal(RemoteControlVerdictKind.Run, v.Kind);
            Assert.Equal(new[] { "--system=true", "--minutes=30" }, v.Tokens);
            AppCommandLineResult parsed = AppCommandLine.ParseOptions(v.Spec!, v.Tokens);
            Assert.Equal(AppCommandLineKind.Command, parsed.Kind);
            Assert.Equal("true", parsed.Invocation!.Option("system"));
        }

        [Fact]
        public void AMissingRequiredOptionIsBadArgument()
            => AssertRefused(Decide(Request("hotkeys pause")), AppCommandReasons.BadArgument, AppCommandExit.Usage);

        [Fact]
        public void AClassThatIsNotGrantedIsNotPermitted()
            => AssertRefused(Decide(Request("note list")), RemoteControl.NotPermitted, AppCommandExit.Permission);

        [Fact]
        public void AGrantedClassUnderAskIsAskedAndUnderAlwaysIsRun()
        {
            Assert.Equal(RemoteControlVerdictKind.Run, Decide(Request("layout current")).Kind);
            RemoteControlGrant ask = SafeAlways();
            ask.SetClass("safe", RemoteControl.ConsentAsk, TestManifest());
            Assert.Equal(RemoteControlVerdictKind.Ask, Decide(Request("layout current"), grant: ask).Kind);
            RemoteControlGrant reads = SafeAlways();
            reads.SetClass("reads-user-data", RemoteControl.ConsentAsk, TestManifest());
            Assert.Equal(RemoteControlVerdictKind.Ask, Decide(Request("note list"), grant: reads).Kind);
        }

        [Fact]
        public void AVerbConfirmedOnTheDeviceAsksWhateverTheGrantSays()
            => Assert.Equal(RemoteControlVerdictKind.Ask,
                Decide(Request("hotkeys pause", new Dictionary<string, object> { ["paused"] = true })).Kind);

        [Fact]
        public void TheTargetsOwnRefusalsCarryTheContractsStatusAndExit()
        {
            AssertRefused(Decide(Request("status"), listening: false), "not-permitted", 12);
            AssertRefused(Decide(Request("status", issued: Now.AddDays(-1))), "expired", 2);
        }

        // ------------------------------------------------------------------ the ring (rule 12)

        [Fact]
        public void TheRingAnswersARepeatUntilTheRequestsOwnWindowEnds()
        {
            var ring = new RemoteControlRing();
            DateTime end = Now.AddMinutes(10);
            ring.Put("entry", "ctrl", "r1", end, "{\"v\":1}");
            Assert.Equal("{\"v\":1}", ring.Find("entry", "ctrl", "r1", Now));
            Assert.Equal("{\"v\":1}", ring.Find("entry", "ctrl", "r1", end));
            Assert.Null(ring.Find("entry", "ctrl", "r1", end.AddTicks(1)));
            // per controller: another device's request of the same id is another request
            Assert.Null(ring.Find("entry", "other", "r1", Now));
        }

        [Fact]
        public void TheRingSurvivesItsOwnTextAndDropsOnlyEndedWindows()
        {
            var ring = new RemoteControlRing();
            ring.Put("entry", "ctrl", "old", Now.AddSeconds(-1), "a");
            ring.Put("entry", "ctrl", "live", Now.AddSeconds(500), RemoteControlRing.InterruptedAnswer);
            RemoteControlRing back = RemoteControlRing.Parse(ring.Serialize());
            Assert.Equal(2, back.Count);
            Assert.True(back.Prune(Now));
            Assert.Equal(1, back.Count);
            Assert.Equal(RemoteControlRing.InterruptedAnswer, back.Find("entry", "ctrl", "live", Now));
            Assert.Equal(0, RemoteControlRing.Parse("not json").Count);
        }

        [Fact]
        public void AFullRingRefusesNewRequestsInsteadOfDroppingOne()
        {
            var ring = new RemoteControlRing();
            for (int i = 0; i < RemoteControlRing.MaxLiveEntries; i++) ring.Put("e", "c", "r" + i, Now.AddMinutes(5), "a");
            Assert.False(ring.HasRoom(Now));
            Assert.True(ring.HasRoom(Now.AddMinutes(6)));
        }

        [Fact]
        public void TheInterruptedAnswerIsAFailedAnswerThatProvesNothing()
        {
            Assert.True(RemoteControlAnswer.TryReadOutcome(RemoteControlRing.InterruptedAnswer, out string status, out int exit));
            Assert.Equal("failed", status);
            Assert.Equal(AppCommandExit.NotProven, exit);
        }

        // ------------------------------------------------------------------ the answer (rule 5)

        [Fact]
        public void AnAnswerCarriesTheMembersOfRuleFive()
        {
            var answer = RemoteControlAnswer.From(AppCommandResponse.Done("Fertig.", new Dictionary<string, object> { ["paused"] = true }));
            var map = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(answer.ToJson());
            Assert.Equal(1, map["v"]);
            Assert.Equal("done", map["status"]);
            Assert.Equal(0, map["exit"]);
            Assert.False((bool)map["truncated"]);
            Assert.True((bool)((Dictionary<string, object>)map["data"])["paused"]);
            // the message is English for the log, never the interface language of the target
            Assert.Equal("Done.", map["message"]);
            Assert.False(map.ContainsKey("reason"));
        }

        [Fact]
        public void AnAnswerAboveTheBoundDropsItsDataAndSaysSo()
        {
            var big = new Dictionary<string, object> { ["text"] = new string('x', RemoteControl.MaxPayloadBytes) };
            string json = new RemoteControlAnswer { Status = "done", Data = big }.ToJson();
            Assert.True(Encoding.UTF8.GetByteCount(json) <= RemoteControl.MaxPayloadBytes);
            var map = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(json);
            Assert.True((bool)map["truncated"]);
            Assert.Empty((Dictionary<string, object>)map["data"]);
        }

        // ------------------------------------------------------------------ the grants (rules 9 and 10)

        [Fact]
        public void ANewlyTickedControllerGetsSafeAlwaysAndNothingElse()
        {
            RemoteControlGrant g = RemoteControlGrant.Ticked("entry", "ctrl", "Phone");
            Assert.Equal(new[] { "safe" }, g.Classes.Keys.ToArray());
            Assert.Equal(RemoteControl.ConsentAlways, g.ConsentFor("safe"));
            Assert.Null(g.ConsentFor("reads-user-data"));
        }

        [Fact]
        public void GrantsRoundTripAndAnUnknownClassOrConsentIsDropped()
        {
            var list = new List<RemoteControlGrant> { RemoteControlGrant.Ticked("e", "a", "A") };
            list[0].SetClass("writes-user-data", RemoteControl.ConsentAsk, AppCommandManifest.Shipped);
            List<RemoteControlGrant> back = RemoteControlGrants.Parse(RemoteControlGrants.Serialize(list));
            Assert.Single(back);
            Assert.Equal(RemoteControl.ConsentAsk, back[0].ConsentFor("writes-user-data"));

            List<RemoteControlGrant> odd = RemoteControlGrants.Parse(
                "[{\"entry\":\"e\",\"deviceId\":\"a\",\"classes\":{\"safe\":\"sometimes\",\"admin\":\"always\"}},{\"entry\":\"e\"}]");
            Assert.Empty(odd);
            Assert.Empty(RemoteControlGrants.Parse("{"));
        }

        [Fact]
        public void AControllerThatLeftTheDirectoryOrChangedKeyLosesItsGrant()
        {
            var grants = new List<RemoteControlGrant>
            {
                RemoteControlGrant.Ticked("e", "kept", "K"),
                RemoteControlGrant.Ticked("e", "gone", "G"),
                RemoteControlGrant.Ticked("other", "gone", "G"),
            };
            Assert.True(RemoteControlGrants.DropGone(grants, "e", new List<string> { "kept" }));
            Assert.Equal(new[] { "e:kept", "other:gone" }, grants.Select(g => g.Entry + ":" + g.DeviceId).ToArray());
            Assert.False(RemoteControlGrants.DropGone(grants, "e", new List<string> { "kept" }));
        }

        // ------------------------------------------------------------------ the shipped manifest (rule 7)

        private static readonly string[] FirstSlice =
            { "commands", "version", "status", "show", "quit", "layout current", "layout list", "keepawake set", "hotkeys pause" };

        // CLI 1.2 added the device namespace (REMOTE-CONTROL rules 19 to 22, CYRFLP-0156), 1.3 the product verbs and
        // device screenshot (rule 26, CYRFLP-0158), 1.4 exchange status (0.15 rules 6 and 29, CYRFLP-0179).
        private static readonly string[] RemoteSet = FirstSlice.Concat(new[]
        {
            "device status", "device volume-get", "device volume-set", "device media-control", "device lock",
            "device screen-off", "device keep-awake", "device brightness-set", "device notify", "device ring",
            "device sleep", "device hibernate", "device power-cancel", "device restart", "device shutdown",
            "layout switch", "text convert", "text flip-case", "note show", "clipboard-history show",
            "symbols show", "trafficlight show", "device screenshot", "exchange status",
        }).ToArray();

        [Fact]
        public void TheShippedRemoteVerbsAreTheDeclaredSetConfirmedByTheGrant()
        {
            AppCommandManifest m = AppCommandManifest.Shipped;
            Assert.Equal("1.27", m.CliVersion);
            string[] remote = m.Commands.Where(c => c.RemoteConfirm != null).Select(c => c.Name).OrderBy(n => n).ToArray();
            Assert.Equal(RemoteSet.OrderBy(n => n).ToArray(), remote);
            foreach (AppCommandSpec spec in m.Commands.Where(c => c.RemoteConfirm != null))
            {
                // Every remote verb carries a risk class the grant can name (rule 9), and none waits for a person.
                Assert.Contains(spec.Risk, RemoteControl.Classes);
                Assert.Equal(RemoteControl.ConfirmGrant, spec.RemoteConfirm);
                Assert.False(spec.Interactive);
            }
            // The first slice (CLI 1.1) stays safe: a grant ticked before 1.2 never widened.
            foreach (string name in FirstSlice)
                Assert.Equal("safe", m.Commands.Single(c => c.Name == name).Risk);
        }

        [Fact]
        public void CommandsAskedRemotelyListOnlyTheRemoteEntriesAndTheirRemoteOptions()
        {
            Dictionary<string, object> view = AppCommandManifest.Shipped.RemoteView();
            var commands = ((object[])view["commands"]).Cast<Dictionary<string, object>>().ToList();
            Assert.Equal(RemoteSet.OrderBy(n => n).ToArray(), commands.Select(c => (string)c["name"]).OrderBy(n => n).ToArray());
            foreach (Dictionary<string, object> c in commands)
                foreach (Dictionary<string, object> a in ((object[])c["args"]).Cast<Dictionary<string, object>>())
                {
                    Assert.NotEqual("json", a["name"]);
                    Assert.NotEqual("result", a["name"]);
                    Assert.NotEqual("path", a["kind"]);
                }
            Assert.Equal(AppCommandManifest.Shipped.CliVersion, view["cliVersion"]);
            Assert.True(Encoding.UTF8.GetByteCount(new JavaScriptSerializer().Serialize(view)) < RemoteControl.MaxPayloadBytes);
        }

        [Fact]
        public void RemoteViewLocalizesTitlesReportsLiveAccessAndOmitsDeveloperOption()
        {
            var grant = new RemoteControlGrant
            {
                Entry = "e1",
                DeviceId = "d1",
                Name = "Phone",
                Classes = new Dictionary<string, string>(StringComparer.Ordinal) { ["safe"] = RemoteControl.ConsentAlways },
            };

            Dictionary<string, object> ru = AppCommandManifest.Shipped.RemoteView("ru", grant);
            Dictionary<string, object> uk = AppCommandManifest.Shipped.RemoteView("uk", grant);
            Dictionary<string, object> fallback = AppCommandManifest.Shipped.RemoteView("zz-unknown", grant);

            var ruCmds = ((object[])ru["commands"]).Cast<Dictionary<string, object>>().ToList();
            var ukCmds = ((object[])uk["commands"]).Cast<Dictionary<string, object>>().ToList();
            var fbCmds = ((object[])fallback["commands"]).Cast<Dictionary<string, object>>().ToList();

            Dictionary<string, object> ruLayout = ruCmds.Single(c => (string)c["name"] == "layout current");
            Dictionary<string, object> ukLayout = ukCmds.Single(c => (string)c["name"] == "layout current");
            Dictionary<string, object> fbLayout = fbCmds.Single(c => (string)c["name"] == "layout current");

            var ruRemote = (Dictionary<string, object>)ruLayout["remote"];
            var ukRemote = (Dictionary<string, object>)ukLayout["remote"];
            var fbRemote = (Dictionary<string, object>)fbLayout["remote"];
            Assert.Equal(RemoteControl.ConsentAlways, ruRemote["access"]);
            Assert.True(((string)ruRemote["title"]).Length <= 40);
            Assert.NotEqual((string)fbRemote["title"], (string)ruRemote["title"]);
            Assert.NotEqual((string)fbRemote["title"], (string)ukRemote["title"]);

            Dictionary<string, object> lockCmd = ruCmds.Single(c => (string)c["name"] == "device lock");
            var lockRemote = (Dictionary<string, object>)lockCmd["remote"];
            Assert.Equal(RemoteControl.ConsentNone, lockRemote["access"]);

            Dictionary<string, object> notifyCmd = ruCmds.Single(c => (string)c["name"] == "device notify");
            var notifyArgs = ((object[])notifyCmd["args"]).Cast<Dictionary<string, object>>().ToList();
            Assert.DoesNotContain(notifyArgs, a => (string)a["name"] == "developer");
            Assert.True(notifyArgs.All(a => a.ContainsKey("title") && !string.IsNullOrWhiteSpace((string)a["title"])));
        }

        [Fact]
        public void StatusNamesTheSwitchOfRuleEight()
        {
            var root = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(
                Encoding.UTF8.GetString(AppCommandManifest.Shipped.Raw).TrimStart('﻿'));
            Dictionary<string, object> status = ((object[])root["commands"]).Cast<Dictionary<string, object>>().Single(c => (string)c["name"] == "status");
            Assert.Contains(((object[])status["returns"]).Cast<Dictionary<string, object>>(), r => (string)r["name"] == "remoteCommands");
        }

        // ------------------------------------------------------------------ ids and the log line

        [Theory]
        [InlineData("a", true)]
        [InlineData("req_01-AB", true)]
        [InlineData("", false)]
        [InlineData("has space", false)]
        [InlineData("zh中文", false)]
        public void ARequestIdIsOneToSixtyFourOfTheGivenCharacters(string id, bool ok)
            => Assert.Equal(ok, RemoteControl.IsRequestId(id));

        [Fact]
        public void ARequestIdOfSixtyFiveCharactersIsRefused()
        {
            Assert.True(RemoteControl.IsRequestId(new string('a', 64)));
            Assert.False(RemoteControl.IsRequestId(new string('a', 65)));
        }

        [Fact]
        public void TheContextsAreTheCarriersOwn()
        {
            Assert.Equal("command:r1", RemoteControl.RequestContext("r1"));
            Assert.Equal("command-result:r1", RemoteControl.ResultContext("r1"));
        }

        // ------------------------------------------------------------------ the controller's own half: the answer it gets back

        private static string ResultBox(string requestId, string from, ExchangeDeviceKey fromKey, string to, ExchangeDeviceKey toKey)
        {
            string answer = "{\"v\":1,\"status\":\"done\",\"exit\":0,\"data\":{\"cliVersion\":\"1.3\"}}";
            string box = ExchangeE2e.SealBox(RemoteControl.ResultContext(requestId), Encoding.UTF8.GetBytes(answer), from, fromKey,
                new[] { new ExchangeE2eRecipient(to, toKey.PublicKem) }, out byte[] contentKey);
            ExchangeE2e.Wipe(contentKey);
            return box;
        }

        [Fact]
        public void TheAnswerOfTheAskedDeviceOpensAndNobodyElses()
        {
            using ExchangeDeviceKey own = ExchangeDeviceKey.Generate();
            using ExchangeDeviceKey target = ExchangeDeviceKey.Generate();
            using ExchangeDeviceKey other = ExchangeDeviceKey.Generate();
            var entry = new ExchangeAccountEntry { DeviceId = "own" };
            entry.TrustedKeys["target"] = target.PublicKemBase64Url;
            entry.TrustedKeys["other"] = other.PublicKemBase64Url;

            RemoteControlAnswer? answer = RemoteController.OpenAnswer(entry, own, "r1", ResultBox("r1", "target", target, "own", own), "target");
            Assert.NotNull(answer);
            Assert.Equal("done", answer!.Status);
            Assert.Equal(0, answer.Exit);
            Assert.Equal("1.3", answer.Data!["cliVersion"]);

            // Another trusted device, another key under the target's id, and the answer of another request.
            Assert.Null(RemoteController.OpenAnswer(entry, own, "r1", ResultBox("r1", "other", other, "own", own), "target"));
            Assert.Null(RemoteController.OpenAnswer(entry, own, "r1", ResultBox("r1", "target", other, "own", own), "target"));
            Assert.Null(RemoteController.OpenAnswer(entry, own, "r1", ResultBox("r2", "target", target, "own", own), "target"));
        }

        [Fact]
        public void ASentLineKeepsTheBracketsOfADeviceName()
        {
            string line = RemoteController.SentLine(new DateTime(2026, 12, 12, 19, 25, 18), "MARK (viewer)", "Ni7qwKuVBh7OjvnQ4rqrZw",
                new RemoteTargetAnswer { Verb = "status", Status = "done", Exit = 0 });
            Assert.Equal("2026-12-12 19:25 MARK (viewer) - Tell whether CyrFlip is ready: done", RemoteControlWords.Display(line, s => s));
        }

        [Fact]
        public void ALogFieldHoldsNoSeparatorAndNoControlCharacter()
        {
            Assert.Equal("Phone A", RemoteCommandsLog.Clean("Pho|ne\r\n A", 40));
            Assert.Equal("?", RemoteCommandsLog.Clean("\u0007", 40));
            Assert.Equal("abc", RemoteCommandsLog.Clean("abcdef", 3));
        }

        [Fact]
        public void ProgramNameMapsFileDoWindowsKeepsExistingMappingsAndFallsBackRaw()
        {
            Assert.Equal("FastMediaSorter", RemoteControlWords.ProgramName("fms-android"));
            Assert.Equal("FastMediaSorter", RemoteControlWords.ProgramName("fms-wear"));
            Assert.Equal("Fast Media Sorter & Sharing for Windows", RemoteControlWords.ProgramName("fms-windows"));
            Assert.Equal("FastMediaSorter for Web", RemoteControlWords.ProgramName("fms-web"));
            Assert.Equal("StreamsPlayer", RemoteControlWords.ProgramName("streamsplayer-windows"));
            Assert.Equal("StreamsPlayer", RemoteControlWords.ProgramName("streamsplayer-android"));
            Assert.Equal("StreamsPlayer", RemoteControlWords.ProgramName("streamsplayer-wear"));
            Assert.Equal("CyrFlip", RemoteControlWords.ProgramName("cyrflip-windows"));
            Assert.Equal("FileDO Commander", RemoteControlWords.ProgramName("filedo-windows"));
            Assert.Equal("custom-partner", RemoteControlWords.ProgramName("custom-partner"));
            Assert.Equal("", RemoteControlWords.ProgramName(""));
        }

        [Fact]
        public void ParenthesizedDeviceNamesAlwaysShowProgramIdentityAcrossUiModelsAndLogs()
        {
            string longName = new string('A', 50) + " (CyrFlip)";
            var myDevicesView = new RemoteCommandsView
            {
                PersonalMode = true,
                Entries =
                {
                    new RemoteCommandsEntryView
                    {
                        EntryId = "e1",
                        Devices =
                        {
                            new RemoteCommandsDeviceView { DeviceId = "d1", Name = "MARK (CyrFlip)", Product = "cyrflip-windows", Online = true, CircleCapable = true, CircleVerified = true },
                            new RemoteCommandsDeviceView { DeviceId = "d2", Name = "Box (Home)", Product = "filedo-windows", Online = true, CircleCapable = true, CircleVerified = true },
                            new RemoteCommandsDeviceView { DeviceId = "d3", Name = longName, Product = "cyrflip-windows", Online = true, CircleCapable = true, CircleVerified = true },
                        },
                    },
                },
            };
            List<MyDeviceRow> myRows = RemoteControlMyDevices.BuildRows(myDevicesView);
            string row1 = RemoteControlMyDevices.FormatRowLabel(myRows.Single(r => r.DeviceId == "d1"), s => s);
            string row2 = RemoteControlMyDevices.FormatRowLabel(myRows.Single(r => r.DeviceId == "d2"), s => s);
            string row3 = RemoteControlMyDevices.FormatRowLabel(myRows.Single(r => r.DeviceId == "d3"), s => s);
            Assert.Equal("MARK (CyrFlip) - CyrFlip - Online", row1);
            Assert.Equal("Box (Home) - FileDO Commander - Online", row2);
            Assert.Equal(longName + " - CyrFlip - Online", row3);

            // T3 device picker keeps parenthesized names (up to 64 chars) and always shows program identity beside them.
            List<RemoteAccessGroupSpec> groups = RemoteControlAccessTable.BuildGroups(AppCommandManifest.Shipped);
            List<RemoteAccessDeviceEntry> targets = RemoteControlAccessTable.FlattenDevices(myDevicesView);
            Assert.StartsWith("MARK (CyrFlip) - CyrFlip - Online - ", RemoteControlAccessTable.FormatDevicePickerLabel(targets[0], groups, s => s));
            Assert.StartsWith("Box (Home) - FileDO Commander - Online - ", RemoteControlAccessTable.FormatDevicePickerLabel(targets[1], groups, s => s));
            Assert.StartsWith(longName + " - CyrFlip - Online - ", RemoteControlAccessTable.FormatDevicePickerLabel(targets[2], groups, s => s));

            // C1 dropdown label preserves full 60-char parenthesized name and program name.
            Assert.Equal(longName + " - FileDO Commander", RemoteControlWords.CleanName(longName) + " - " + RemoteControlWords.ProgramName("filedo-windows"));

            // T5 Display: product= field displays program beside parenthesized name without stripping (CyrFlip), including args and new-device lines.
            string t5WithProduct = "2026-12-27 19:25:18 | MARK (CyrFlip) (Ni7qwKuV) | status | safe | done | exit 0 | product=cyrflip-windows";
            Assert.Equal("2026-12-27 19:25 MARK (CyrFlip) - CyrFlip - Tell whether CyrFlip is ready: done", RemoteControlWords.Display(t5WithProduct, s => s));
            string t5WithArgs = "2026-12-27 19:25:18 | Box (Home) (Ni7qwKuV) | keepawake set | safe | done | exit 0 | args: minutes | product=filedo-windows";
            Assert.Contains("Box (Home) - FileDO Commander - Keep this PC awake: done", RemoteControlWords.Display(t5WithArgs, s => s));
            string t5LegacyNoShortId = "2026-12-27 10:00:00 | MARK (CyrFlip) | status | safe | done | exit 0";
            Assert.Equal("2026-12-27 10:00 MARK (CyrFlip) - Tell whether CyrFlip is ready: done", RemoteControlWords.Display(t5LegacyNoShortId, s => s));
            string newDeviceWithProduct = "2026-12-27 19:25:18 | new-device | MARK (CyrFlip) (Ni7qwKuV) | safe | product=cyrflip-windows";
            Assert.Contains("MARK (CyrFlip) - CyrFlip got the access set for new devices:", RemoteControlWords.Display(newDeviceWithProduct, s => s));
            string newDeviceLegacy = "2026-12-27 10:00:00 | new-device | Phone (a1b2c3d4) | safe";
            Assert.Contains("Phone got the access set for new devices:", RemoteControlWords.Display(newDeviceLegacy, s => s));

            // C3 DisplaySent: SentLine records optional product= and preserves 60-char parenthesized names.
            string sentLine = RemoteController.SentLine(new DateTime(2026, 12, 27, 19, 25, 18), longName, "Ni7qwKuVBh7OjvnQ4rqrZw",
                new RemoteTargetAnswer { Verb = "status", Status = "done", Exit = 0 }, "filedo-windows");
            Assert.Contains("| product=filedo-windows", sentLine);
            Assert.Equal("2026-12-27 19:25 " + longName + " - FileDO Commander - Tell whether the program is ready: done",
                RemoteControlWords.DisplaySent(sentLine, s => s));
            string sentLegacyNoShortId = "2026-12-12 10:00:00 | MARK (CyrFlip) | quit | - | done | exit 0";
            Assert.Equal("2026-12-12 10:00 MARK (CyrFlip) - Close the program: done", RemoteControlWords.DisplaySent(sentLegacyNoShortId, s => s));
        }

        // ------------------------------------------------------------------ the 0.12 normal verbs and device screenshot (CYRFLP-0158)

        [Fact]
        public void TheShippedManifestMarksTheNormalVerbsAndDeviceScreenshotRemote()
        {
            AppCommandManifest manifest = AppCommandManifest.Shipped;
            string[] marked =
            {
                "symbols show", "trafficlight show", "note show", "clipboard-history show",
                "layout switch", "text convert", "text flip-case", "device screenshot",
            };
            foreach (string verb in marked)
                Assert.True(manifest.Find(verb)!.RemoteConfirm == RemoteControl.ConfirmGrant, verb + " is not remote with confirm grant");
            // Rule 7: no verb that names another program's window, leaves the machine or is interactive is remote,
            // and device exec is outside this build entirely (the 2026-12-05 scope decision).
            foreach (string verb in new[] { "selection convert", "selection flip-case", "clipboard send", "clipboard get", "translate text", "scenario run" })
                Assert.True(manifest.Find(verb)!.RemoteConfirm == null, verb + " is marked remote");
            Assert.Null(manifest.Find("device exec"));
            Assert.False(manifest.Find("device screenshot")!.Interactive);
        }

        [Fact]
        public void ANewlyTickedControllerIsNotPermittedTheNewClassesUntilTheyAreGranted()
        {
            RemoteControlVerdict layoutSwitch = RemoteControlPolicy.Decide(
                Parsed(Request("layout switch", new Dictionary<string, object> { ["to"] = "en" })), "", true,
                RemoteControlGrant.Ticked("e", "c", "Phone"), AppCommandManifest.Shipped, Now);
            AssertRefused(layoutSwitch, RemoteControl.NotPermitted, AppCommandExit.Permission);

            RemoteControlVerdict screenshot = RemoteControlPolicy.Decide(
                Parsed(Request("device screenshot")), "", true,
                RemoteControlGrant.Ticked("e", "c", "Phone"), AppCommandManifest.Shipped, Now);
            AssertRefused(screenshot, RemoteControl.NotPermitted, AppCommandExit.Permission);
        }

        [Fact]
        public void LayoutSwitchRunsUnderAlwaysAndAsksUnderAskConsent()
        {
            RemoteControlRequest request = Parsed(Request("layout switch", new Dictionary<string, object> { ["to"] = "en" }));
            RemoteControlGrant always = RemoteControlGrant.Ticked("e", "c", "Phone");
            always.SetClass("writes-user-data", RemoteControl.ConsentAlways, AppCommandManifest.Shipped);
            Assert.Equal(RemoteControlVerdictKind.Run,
                RemoteControlPolicy.Decide(request, "", true, always, AppCommandManifest.Shipped, Now).Kind);

            RemoteControlGrant ask = RemoteControlGrant.Ticked("e", "c", "Phone");
            ask.SetClass("writes-user-data", RemoteControl.ConsentAsk, AppCommandManifest.Shipped);
            Assert.Equal(RemoteControlVerdictKind.Ask,
                RemoteControlPolicy.Decide(request, "", true, ask, AppCommandManifest.Shipped, Now).Kind);
        }

        [Fact]
        public void DeviceScreenshotAsksUnderAskConsentAndRunsUnderAlways()
        {
            RemoteControlRequest request = Parsed(Request("device screenshot"));
            RemoteControlGrant always = RemoteControlGrant.Ticked("e", "c", "Phone");
            always.SetClass("reads-user-data", RemoteControl.ConsentAlways, AppCommandManifest.Shipped);
            Assert.Equal(RemoteControlVerdictKind.Run,
                RemoteControlPolicy.Decide(request, "", true, always, AppCommandManifest.Shipped, Now).Kind);

            RemoteControlGrant ask = RemoteControlGrant.Ticked("e", "c", "Phone");
            ask.SetClass("reads-user-data", RemoteControl.ConsentAsk, AppCommandManifest.Shipped);
            Assert.Equal(RemoteControlVerdictKind.Ask,
                RemoteControlPolicy.Decide(request, "", true, ask, AppCommandManifest.Shipped, Now).Kind);
        }

        // ------------------------------------------------------------------ REMOTE-CONTROL 0.15 (CYRFLP-0179)

        [Fact]
        public void ExchangeStatusReportsConnectedAndFunctionsWithoutSecrets()
        {
            var entry = new ExchangeAccountEntry
            {
                Id = "acc-1",
                Host = "home.example",
                Port = 443,
                Login = "alice",
                DisplayName = "Home",
                CommandCapable = true,
                Features = new List<string> { "clipboard", "command", "sealed", "settings" },
            };
            var config = new AppConfig
            {
                EnableExchangeClipboard = true,
                EnableQuickNotes = true,
                QuickNotesSync = true,
                RemoteCommandsListen = true,
                ExchangeClipboardAccounts = new List<ExchangeAccountEntry> { entry },
            };
            var states = new Dictionary<string, RemoteStreamState>(StringComparer.Ordinal)
            {
                ["acc-1"] = RemoteStreamState.Online,
            };
            var since = new Dictionary<string, DateTime?>(StringComparer.Ordinal)
            {
                ["acc-1"] = new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc),
            };

            AppCommandResponse online = AppCommandsExchangeStatus.Build(config, states, since, s => s);
            Assert.Equal("done", online.Status);
            Assert.Equal(0, online.ExitCode);
            Assert.Equal(true, online.Data!["connected"]);
            Assert.Equal(true, online.Data["moduleOn"]);
            Assert.Equal("home.example:443", online.Data["server"]);
            Assert.Equal("2026-12-12T10:00:00Z", online.Data["since"]);
            Assert.Equal("2026-12-12T10:00:00Z", online.Data["sinceUtc"]);
            string functions = Assert.IsType<string>(online.Data["functions"]);
            Assert.Equal("clipboard,notes,commands,settings-standard", functions);
            var accounts = (Dictionary<string, object>[])online.Data["accounts"];
            Assert.Single(accounts);
            Assert.DoesNotContain("token", accounts[0].Keys);
            Assert.DoesNotContain("devicePrivate", accounts[0].Keys);
            Assert.DoesNotContain("password", accounts[0].Keys);
            Assert.DoesNotContain("trusted", accounts[0].Keys);

            config.EnableExchangeClipboard = false; // the functions' own switches stay on: without the module none of them runs
            AppCommandResponse off = AppCommandsExchangeStatus.Build(
                config,
                new Dictionary<string, RemoteStreamState>(StringComparer.Ordinal),
                new Dictionary<string, DateTime?>(StringComparer.Ordinal),
                s => s);
            Assert.Equal("done", off.Status);
            Assert.Equal(false, off.Data!["connected"]);
            Assert.Equal(false, off.Data["moduleOn"]);
            Assert.Equal("home.example:443", off.Data["server"]);
            Assert.Equal("", off.Data["since"]);
            Assert.Equal("", off.Data["sinceUtc"]);
            Assert.Equal("", Assert.IsType<string>(off.Data["functions"]));

            // No account configured: server and since are both empty.
            var emptyConfig = new AppConfig { EnableExchangeClipboard = true, ExchangeClipboardAccounts = new List<ExchangeAccountEntry>() };
            AppCommandResponse noAccount = AppCommandsExchangeStatus.Build(
                emptyConfig,
                new Dictionary<string, RemoteStreamState>(StringComparer.Ordinal),
                new Dictionary<string, DateTime?>(StringComparer.Ordinal),
                s => s);
            Assert.Equal(false, noAccount.Data!["connected"]);
            Assert.Equal("", noAccount.Data["server"]);
            Assert.Equal("", noAccount.Data["since"]);
            Assert.Equal("clipboard", Assert.IsType<string>(noAccount.Data["functions"]));

            // Two accounts online: server and since describe the same first live session even if the second started earlier.
            var firstEntry = new ExchangeAccountEntry { Id = "acc-1", Host = "first.example", Port = 9443, CommandCapable = true };
            var secondEntry = new ExchangeAccountEntry { Id = "acc-2", Host = "second.example", Port = 9443, CommandCapable = true };
            var twoConfig = new AppConfig
            {
                EnableExchangeClipboard = true,
                ExchangeClipboardAccounts = new List<ExchangeAccountEntry> { firstEntry, secondEntry },
            };
            var twoStates = new Dictionary<string, RemoteStreamState>(StringComparer.Ordinal)
            {
                ["acc-1"] = RemoteStreamState.Online,
                ["acc-2"] = RemoteStreamState.Online,
            };
            var twoSince = new Dictionary<string, DateTime?>(StringComparer.Ordinal)
            {
                ["acc-1"] = new DateTime(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc),
                ["acc-2"] = new DateTime(2026, 12, 14, 8, 0, 0, DateTimeKind.Utc),
            };
            AppCommandResponse twoOnline = AppCommandsExchangeStatus.Build(twoConfig, twoStates, twoSince, s => s);
            Assert.Equal(true, twoOnline.Data!["connected"]);
            Assert.Equal("first.example:9443", twoOnline.Data["server"]);
            Assert.Equal("2026-12-14T12:00:00Z", twoOnline.Data["since"]);
            Assert.Equal("2026-12-14T12:00:00Z", twoOnline.Data["sinceUtc"]);
        }

        [Fact]
        public void FirstSignInOnboardingTurnsOnAndGrantsSafeAlwaysToExistingDevices()
        {
            var entry = new ExchangeAccountEntry
            {
                Id = "acc-1",
                Host = "home.example",
                Port = 443,
                CommandCapable = true,
                Features = new List<string> { "command", "sealed" },
            };
            var state = new RemoteControlOnboardingState();
            Assert.True(RemoteControlOnboardingState.ShouldAskFirstSignIn(state, listening: false, entry));

            var grants = new List<RemoteControlGrant>();
            var initialPeers = new List<ExchangePeer>
            {
                new ExchangePeer { DeviceId = "phone-1", Name = "Phone", Capable = true, Kem = "k1" },
            };
            bool accepted = RemoteControlOnboardingState.ApplyFirstSignInAnswer(
                state, "acc-1", accepted: true, new List<ExchangePeer>(), grants);
            Assert.True(accepted);
            Assert.True(state.FirstAsked);
            Assert.False(RemoteControlOnboardingState.ShouldAskFirstSignIn(state, listening: true, entry));

            List<ExchangePeer> offer1 = RemoteControlOnboardingState.ReconcileDirectory(
                state, "acc-1", listening: true, initialPeers, grants, out bool grantsChanged, out bool stateChanged);
            Assert.Empty(offer1);
            Assert.True(grantsChanged);
            Assert.True(stateChanged);
            RemoteControlGrant? granted = RemoteControlGrants.Find(grants, "acc-1", "phone-1");
            Assert.NotNull(granted);
            Assert.Equal(RemoteControl.ConsentAlways, granted!.ConsentFor("safe"));
            Assert.Single(granted.Classes);

            // A later-joining e2e-v1 device is offered once while listening is on, then never repeated.
            var withNew = new List<ExchangePeer>(initialPeers)
            {
                new ExchangePeer { DeviceId = "web-2", Name = "Browser", Capable = true, Kem = "k2" },
            };
            List<ExchangePeer> offer2 = RemoteControlOnboardingState.ReconcileDirectory(
                state, "acc-1", listening: true, withNew, grants, out _, out _);
            Assert.Single(offer2);
            Assert.Equal("web-2", offer2[0].DeviceId);

            List<ExchangePeer> offer3 = RemoteControlOnboardingState.ReconcileDirectory(
                state, "acc-1", listening: true, withNew, grants, out _, out _);
            Assert.Empty(offer3);
        }

        [Fact]
        public void FirstSignInNotNowLeavesOffAndAllowsSingleRefusalOffer()
        {
            var entry = new ExchangeAccountEntry
            {
                Id = "acc-1",
                Host = "home.example",
                Port = 443,
                CommandCapable = true,
                Features = new List<string> { "command", "sealed" },
            };
            var state = new RemoteControlOnboardingState();
            var grants = new List<RemoteControlGrant>();

            bool accepted = RemoteControlOnboardingState.ApplyFirstSignInAnswer(
                state, "acc-1", accepted: false, new List<ExchangePeer>(), grants);
            Assert.False(accepted);
            Assert.Empty(grants);
            Assert.False(RemoteControlOnboardingState.ShouldAskFirstSignIn(state, listening: false, entry));

            Assert.True(RemoteControlOnboardingState.CanOfferAfterRefusal(state, listening: false, hasRefusal: true));
            state.RefusalOffered = true;
            Assert.False(RemoteControlOnboardingState.CanOfferAfterRefusal(state, listening: false, hasRefusal: true));

            string q1 = RemoteControlOnboardingState.FirstSignInQuestionText(s => s).ToLowerInvariant();
            string q2 = RemoteControlOnboardingState.NewDeviceQuestionText("My Phone", s => s).ToLowerInvariant();
            foreach (string forbidden in new[] { "remote", "command", "grant", "class" })
            {
                Assert.DoesNotContain(forbidden, q1);
                Assert.DoesNotContain(forbidden, q2);
            }
        }

        [Fact]
        public void ControllerExchangeFunctionVerbsHavePlainTranslationsInAll13Languages()
        {
            string[] verbs =
            {
                "exchange status", "share list", "resource list", "share add", "share remove",
                "broadcast list", "broadcast stop", "schedule list", "schedule history",
                "schedule run", "schedule add", "schedule remove",
            };
            foreach (string verb in verbs)
            {
                Assert.True(RemoteControlWords.HasSummary(verb), verb + " has no plain summary");
                string key = RemoteControlWords.VerbSummary(verb);
                foreach (string lang in Localization.Names)
                    Assert.False(string.IsNullOrWhiteSpace(Localization.Translate(lang, key)), verb + " missing in " + lang);
            }

            var shareAdd = new RemoteTargetVerb
            {
                Name = "share add", Risk = "leaves-machine", Confirm = RemoteControl.ConfirmDevice,
            };
            Assert.Equal("Share a folder", RemoteControlWords.ControllerVerbLine(shareAdd, s => s));
            PanelConfirmation shareConfirm = RemoteControlPanel.BuildConfirmation(shareAdd, "Share a folder", "Phone", s => s);
            Assert.Equal("Share a folder: Phone?", shareConfirm.Title);
            Assert.Contains("Confirm on that device", shareConfirm.Body);
            Assert.DoesNotContain("this device", shareConfirm.Body);
            Assert.True(RemoteControlWords.RequiresControllerConfirmation(shareAdd));
            Assert.True(RemoteControlWords.IsDangerousControllerConfirmation(shareAdd));

            var scheduleRun = new RemoteTargetVerb
            {
                Name = "schedule run", Risk = "writes-user-data", Confirm = RemoteControl.ConfirmGrant,
            };
            Assert.True(RemoteControlWords.RequiresControllerConfirmation(scheduleRun));

            var shareList = new RemoteTargetVerb
            {
                Name = "share list", Risk = "reads-user-data", Confirm = RemoteControl.ConfirmGrant,
            };
            Assert.False(RemoteControlWords.RequiresControllerConfirmation(shareList));

            Assert.Equal("Folder on that device", RemoteControlWords.ArgCaption("folder", s => s));
            Assert.Equal("For whom", RemoteControlWords.ArgCaption("for", s => s));
            Assert.Equal("Name", RemoteControlWords.ArgCaption("name", s => s));
            Assert.Equal("Task or item", RemoteControlWords.ArgCaption("id", s => s));
        }

        [Fact]
        public void ControlPanelModelGroupsCommandsHandlesDisallowedAndFormatsState()
        {
            var device = new RemoteController.RemoteTargetDevice
            {
                DeviceId = "dev-1",
                Name = "Lab Phone",
                Product = "FastMediaSorter",
                Online = true,
                VolumePercent = 40,
                BrightnessPercent = 80,
                StatusData = new Dictionary<string, object> { ["remoteCommands"] = true },
                DeviceStatusData = new Dictionary<string, object> { ["batteryPercent"] = 67, ["screenOn"] = false, ["volume"] = 40 },
                ExchangeStatusData = new Dictionary<string, object> { ["connected"] = true, ["server"] = "sza.example:9443" },
                Verbs = new List<RemoteTargetVerb>
                {
                    new RemoteTargetVerb { Name = "status", RemoteAccess = RemoteControl.ConsentAlways },
                    new RemoteTargetVerb { Name = "device volume-get", RemoteAccess = RemoteControl.ConsentAlways },
                    new RemoteTargetVerb { Name = "custom raw", Summary = "Legacy developer summary. Second sentence.", RemoteAccess = RemoteControl.ConsentAlways },
                    new RemoteTargetVerb { Name = "device volume-set", RemoteAccess = RemoteControl.ConsentAlways },
                    new RemoteTargetVerb { Name = "device lock", RemoteAccess = RemoteControl.ConsentAlways },
                    new RemoteTargetVerb { Name = "device power-cancel", RemoteAccess = RemoteControl.ConsentAlways },
                    new RemoteTargetVerb { Name = "device exec", Risk = RemoteControl.RunsCodeClass, RemoteAccess = RemoteControl.ConsentNone },
                    new RemoteTargetVerb
                    {
                        Name = "device notify",
                        RemoteAccess = RemoteControl.ConsentAsk,
                        Args = new List<RemoteTargetArg> { new RemoteTargetArg { Name = "text", Kind = "string", Required = true } },
                    },
                    new RemoteTargetVerb { Name = "resource list", RemoteAccess = RemoteControl.ConsentAlways },
                    new RemoteTargetVerb { Name = "custom titled", RemoteTitle = "Quick rescan", RemoteAccess = RemoteControl.ConsentAlways },
                },
            };

            PanelModel off = RemoteControlPanel.BuildPanel(device, powerCountdownActive: false, s => s);
            Assert.Equal(new[] { "g-sound", "g-power", "g-find", "program" }, off.Groups.Select(g => g.Id).ToArray());
            Assert.DoesNotContain(off.Groups.SelectMany(g => g.Items), i => i.Verb.Name == "device power-cancel");
            Assert.DoesNotContain(off.Groups.SelectMany(g => g.Items), i => i.Verb.Name == "status" || i.Verb.Name == "device volume-get");
            PanelItem disallowedExec = Assert.Single(off.Disallowed);
            Assert.Equal("Run a command", disallowedExec.Caption);

            PanelGroup find = off.Groups.Single(g => g.Id == "g-find");
            PanelItem notify = Assert.Single(find.Items);
            Assert.Equal(PanelItemKind.FormTrigger, notify.Kind);
            Assert.EndsWith("..", notify.Caption);

            PanelGroup program = off.Groups.Single(g => g.Id == "program");
            Assert.Equal("custom raw", program.Items.Last().Verb.Name);
            Assert.Equal("Legacy developer summary", program.Items.Last().Caption);

            PanelModel on = RemoteControlPanel.BuildPanel(device, powerCountdownActive: true, s => s);
            PanelGroup power = on.Groups.Single(g => g.Id == "g-power");
            Assert.Equal("device power-cancel", power.Items[0].Verb.Name);

            string stateLine = RemoteControlPanel.FormatStateLine(device, s => s);
            Assert.Contains("Running; commands on", stateLine);
            Assert.Contains("Battery 67%", stateLine);
            Assert.Contains("Screen off", stateLine);
            Assert.Contains("Volume 40%", stateLine);
            Assert.Contains("connected to sza.example", stateLine);
            Assert.DoesNotContain("9443", stateLine);

            // State line exchange server cases (REMOTE-CONTROL 0.23, WINDOW.md section 4 C1):
            var ipv4Device = new RemoteController.RemoteTargetDevice
            {
                StatusData = new Dictionary<string, object> { ["remoteCommands"] = true },
                ExchangeStatusData = new Dictionary<string, object> { ["connected"] = true, ["server"] = "192.168.1.50:9443" },
            };
            Assert.EndsWith("connected to 192.168.1.50", RemoteControlPanel.FormatStateLine(ipv4Device, s => s));

            var ipv6Device = new RemoteController.RemoteTargetDevice
            {
                StatusData = new Dictionary<string, object> { ["remoteCommands"] = true },
                ExchangeStatusData = new Dictionary<string, object> { ["connected"] = true, ["server"] = "[2001:db8::1]:9443" },
            };
            Assert.EndsWith("connected to 2001:db8::1", RemoteControlPanel.FormatStateLine(ipv6Device, s => s));

            var firstOnlyDevice = new RemoteController.RemoteTargetDevice
            {
                ExchangeStatusData = new Dictionary<string, object> { ["connected"] = true, ["server"] = "exchange.example.net:9443" },
            };
            Assert.Equal("Connected to exchange.example.net", RemoteControlPanel.FormatStateLine(firstOnlyDevice, s => s));

            var disconnectedDevice = new RemoteController.RemoteTargetDevice
            {
                StatusData = new Dictionary<string, object> { ["remoteCommands"] = true },
                ExchangeStatusData = new Dictionary<string, object> { ["connected"] = false, ["server"] = "exchange.example.net:9443" },
            };
            Assert.DoesNotContain("exchange.example.net", RemoteControlPanel.FormatStateLine(disconnectedDevice, s => s));

            var absentConnectedDevice = new RemoteController.RemoteTargetDevice
            {
                StatusData = new Dictionary<string, object> { ["remoteCommands"] = true },
                ExchangeStatusData = new Dictionary<string, object> { ["server"] = "exchange.example.net:9443" },
            };
            Assert.DoesNotContain("exchange.example.net", RemoteControlPanel.FormatStateLine(absentConnectedDevice, s => s));

            var nonBoolConnectedDevice = new RemoteController.RemoteTargetDevice
            {
                StatusData = new Dictionary<string, object> { ["remoteCommands"] = true },
                ExchangeStatusData = new Dictionary<string, object> { ["connected"] = "true", ["server"] = "exchange.example.net:9443" },
            };
            Assert.DoesNotContain("exchange.example.net", RemoteControlPanel.FormatStateLine(nonBoolConnectedDevice, s => s));

            var restart = new RemoteTargetVerb
            {
                Name = "device restart", Risk = "device-power", RemoteReturns = "after-sign-in", Confirm = RemoteControl.ConfirmGrant,
            };
            PanelConfirmation restartConfirm = RemoteControlPanel.BuildConfirmation(restart, "Restart", "Workstation", s => s);
            Assert.Contains("After the restart it is out of reach until somebody signs in on it.", restartConfirm.Body);
            Assert.DoesNotContain("this device", restartConfirm.Body);
            Assert.True(restartConfirm.IsDangerous);

            string sentQuit = RemoteControlWords.DisplaySent("2026-12-12 10:00:00 | Workstation (abc123) | quit | - | done | exit 0", s => s);
            Assert.DoesNotContain("CyrFlip", sentQuit);
            Assert.Contains("Close the program", sentQuit);

            var typed = RemoteController.ConvertArgs(
                new RemoteTargetVerb
                {
                    Args = new List<RemoteTargetArg>
                    {
                        new RemoteTargetArg { Name = "level", Kind = "int" },
                        new RemoteTargetArg { Name = "mute", Kind = "bool" },
                        new RemoteTargetArg { Name = "text", Kind = "string" },
                    },
                },
                new Dictionary<string, string> { ["level"] = "55", ["mute"] = "true", ["text"] = "hi" });
            Assert.Equal(55, typed["level"]);
            Assert.Equal(true, typed["mute"]);
            Assert.Equal("hi", typed["text"]);
        }

        // ------------------------------------------------------------------ REMOTE-CONTROL 0.19 per-command grants & T3 table (CYRFLP-0184)

        [Fact]
        public void PerCommandGrantsDecideEachCommandIndependentlyAndSyncRowBasics()
        {
            AppCommandManifest m = AppCommandManifest.Shipped;
            var grant = new RemoteControlGrant { Entry = "e", DeviceId = "c", Name = "Phone", HasExplicitVerbs = true };
            grant.SetVerb(m.Find("device lock")!, RemoteControl.ConsentAsk, m);

            Assert.Equal(RemoteControlVerdictKind.Ask,
                RemoteControlPolicy.Decide(Parsed(Request("device lock")), "", true, grant, m, Now).Kind);
            AssertRefused(
                RemoteControlPolicy.Decide(Parsed(Request("device shutdown")), "", true, grant, m, Now),
                RemoteControl.NotPermitted, AppCommandExit.Permission);

            // Base verbs (commands, version, status, exchange status) share one level via row-basics.
            grant.SetVerb(m.Find("status")!, RemoteControl.ConsentAlways, m);
            foreach (string baseVerb in RemoteControl.BaseVerbs)
                Assert.Equal(RemoteControl.ConsentAlways, grant.ConsentForVerb(m.Find(baseVerb)!));
        }

        [Fact]
        public void ConfirmDeviceVerbsClampAlwaysToAskAndNeverStoreAlways()
        {
            AppCommandManifest m = TestManifest();
            var grant = new RemoteControlGrant { Entry = "e", DeviceId = "c", Name = "Phone", HasExplicitVerbs = true };
            AppCommandSpec hotkeysPause = m.Find("hotkeys pause")!;
            grant.SetVerb(hotkeysPause, RemoteControl.ConsentAlways, m);
            Assert.Equal(RemoteControl.ConsentAsk, grant.ConsentForVerb(hotkeysPause));
            Assert.Equal(RemoteControl.ConsentAsk, RemoteControl.AccessLevel(hotkeysPause, grant));
            Assert.Equal(RemoteControlVerdictKind.Ask,
                RemoteControlPolicy.Decide(Parsed(Request("hotkeys pause", new Dictionary<string, object> { ["paused"] = true })), "", true, grant, m, Now).Kind);
        }

        [Fact]
        public void LegacyClassGrantsMigrateLosslesslyAndDowngradeWritesHoldLowestLevel()
        {
            AppCommandManifest m = TestManifest();
            const string legacyJson = "[{\"entry\":\"e\",\"deviceId\":\"d\",\"name\":\"Phone\",\"classes\":{\"safe\":\"always\",\"reads-user-data\":\"ask\"}}]";
            List<RemoteControlGrant> migratedList = RemoteControlGrants.Parse(legacyJson, m, out bool migrated);
            Assert.True(migrated);
            RemoteControlGrant g = Assert.Single(migratedList);
            Assert.Equal(RemoteControl.ConsentAlways, g.ConsentForVerb(m.Find("layout current")!));
            Assert.Equal(RemoteControl.ConsentAlways, g.ConsentForVerb(m.Find("keepawake set")!));
            Assert.Equal(RemoteControl.ConsentAsk, g.ConsentForVerb(m.Find("hotkeys pause")!));
            Assert.Equal(RemoteControl.ConsentAsk, g.ConsentForVerb(m.Find("note list")!));
            // Downgrade compatibility: lowest level in safe is ask (hotkeys pause confirm:device).
            Assert.Equal(RemoteControl.ConsentAsk, g.ConsentFor("safe"));

            // Removing one safe verb drops backward-compat safe class while preserving the other safe verb.
            g.SetVerb(m.Find("keepawake set")!, null, m);
            Assert.Null(g.ConsentFor("safe"));
            Assert.Equal(RemoteControl.ConsentAlways, g.ConsentForVerb(m.Find("layout current")!));
            List<RemoteControlGrant> roundTripped = RemoteControlGrants.Parse(RemoteControlGrants.Serialize(new[] { g }, m), m, out bool m2);
            Assert.False(m2);
            Assert.Null(roundTripped[0].ConsentForVerb(m.Find("keepawake set")!));
            Assert.Equal(RemoteControl.ConsentAlways, roundTripped[0].ConsentForVerb(m.Find("layout current")!));
        }

        [Fact]
        public void NewlyAddedCommandFollowsRuleNineUpdateDefaults()
        {
            const string v1Json = @"{ ""schemaVersion"": 1, ""product"": ""CyrFlip"", ""exe"": ""CyrFlip.exe"", ""cliVersion"": ""1.1"", ""commands"": [
  { ""name"": ""status"", ""coldStart"": ""refuse"", ""risk"": ""safe"", ""remote"": { ""confirm"": ""grant"" }, ""args"": [] },
  { ""name"": ""note list"", ""coldStart"": ""refuse"", ""risk"": ""reads-user-data"", ""remote"": { ""confirm"": ""grant"" }, ""args"": [] }
] }";
            const string v2Json = @"{ ""schemaVersion"": 1, ""product"": ""CyrFlip"", ""exe"": ""CyrFlip.exe"", ""cliVersion"": ""1.2"", ""commands"": [
  { ""name"": ""status"", ""coldStart"": ""refuse"", ""risk"": ""safe"", ""remote"": { ""confirm"": ""grant"" }, ""args"": [] },
  { ""name"": ""layout current"", ""coldStart"": ""refuse"", ""risk"": ""safe"", ""remote"": { ""confirm"": ""grant"" }, ""args"": [] },
  { ""name"": ""note list"", ""coldStart"": ""refuse"", ""risk"": ""reads-user-data"", ""remote"": { ""confirm"": ""grant"" }, ""args"": [] },
  { ""name"": ""note get"", ""coldStart"": ""refuse"", ""risk"": ""reads-user-data"", ""remote"": { ""confirm"": ""grant"" }, ""args"": [] }
] }";
            AppCommandManifest m1 = AppCommandManifest.Parse(Encoding.UTF8.GetBytes(v1Json));
            AppCommandManifest m2 = AppCommandManifest.Parse(Encoding.UTF8.GetBytes(v2Json));

            RemoteControlGrant allSafe = RemoteControlGrant.Ticked("e", "d1", "PC", m1);
            allSafe.SetClass("reads-user-data", RemoteControl.ConsentAlways, m1);
            string saved1 = RemoteControlGrants.Serialize(new[] { allSafe }, m1);
            List<RemoteControlGrant> upgraded1 = RemoteControlGrants.Parse(saved1, m2, out bool migrated1);
            Assert.True(migrated1);
            Assert.Equal(RemoteControl.ConsentAlways, upgraded1[0].ConsentForVerb(m2.Find("layout current")!));
            Assert.Null(upgraded1[0].ConsentForVerb(m2.Find("note get")!));

            // If an existing safe command was at ask (not all always), a newly added safe command starts at no-access.
            RemoteControlGrant partialSafe = RemoteControlGrant.Ticked("e", "d2", "Laptop", m1);
            partialSafe.SetVerb(m1.Find("status")!, RemoteControl.ConsentAsk, m1);
            string saved2 = RemoteControlGrants.Serialize(new[] { partialSafe }, m1);
            List<RemoteControlGrant> upgraded2 = RemoteControlGrants.Parse(saved2, m2, out bool migrated2);
            Assert.True(migrated2);
            Assert.Null(upgraded2[0].ConsentForVerb(m2.Find("layout current")!));
        }

        [Fact]
        public void AccessTableSelectionSummariesBulkOpsUndoAndConfirmationsMatchContract()
        {
            AppCommandManifest m = AppCommandManifest.Shipped;
            List<RemoteAccessGroupSpec> groups = RemoteControlAccessTable.BuildGroups(m);
            Assert.Equal(new[] { "safe", "reads-user-data", "writes-user-data", "device-power" }, groups.Select(g => g.RiskClass).ToArray());
            Assert.Equal(RemoteControl.RowBasicsId, groups[0].Rows[0].Id);

            var dev1 = new RemoteCommandsDeviceView { DeviceId = "d1", Name = "Phone", Online = true };
            var dev2 = new RemoteCommandsDeviceView { DeviceId = "d2", Name = "Laptop", Online = true };
            var entries = new List<RemoteAccessDeviceEntry>
            {
                new RemoteAccessDeviceEntry { EntryId = "e1", DeviceId = "d1", Device = dev1 },
                new RemoteAccessDeviceEntry { EntryId = "e1", DeviceId = "d2", Device = dev2 },
            };

            // Opening rule: all-devices when none allowed, else first allowed device.
            Assert.Equal(RemoteControlAccessTable.AllDevicesKey, RemoteControlAccessTable.ResolveSelection(null, entries));
            dev2.Allowed = true;
            dev2.Verbs["status"] = RemoteControl.ConsentAlways;
            Assert.Equal("e1|d2", RemoteControlAccessTable.ResolveSelection(null, entries));

            // Summaries & mixed state.
            Assert.Equal("no access", RemoteControlAccessTable.SummaryKey(dev1, groups));
            Assert.Equal("set by hand", RemoteControlAccessTable.SummaryKey(dev2, groups));
            RemoteAccessRowSpec basicsRow = groups[0].Rows[0];
            Assert.Null(RemoteControlAccessTable.CommonRowLevel(entries, basicsRow, out bool mixed));
            Assert.True(mixed);

            // Bulk safe on all-devices counts only changed cells and sets undo.
            RemoteAccessPlannedChange bulkSafe = RemoteControlAccessTable.PlanBulk(
                entries, RemoteControlAccessTable.AllDevicesKey, groups, RemoteBulkOp.Safe, m);
            Assert.True(bulkSafe.RecordsUndo);
            Assert.True(bulkSafe.ChangedCount > 0);
            Assert.Null(RemoteControlAccessTable.BuildAlwaysConfirmation(
                bulkSafe, RemoteControlAccessTable.AllDevicesKey, 2, false, new HashSet<string>(), s => s));

            // Bulk always asks once and names all non-safe classes.
            RemoteAccessPlannedChange bulkAlways = RemoteControlAccessTable.PlanBulk(
                entries, RemoteControlAccessTable.AllDevicesKey, groups, RemoteBulkOp.Always, m);
            RemoteAlwaysConfirmation? confirmAll = RemoteControlAccessTable.BuildAlwaysConfirmation(
                bulkAlways, RemoteControlAccessTable.AllDevicesKey, 2, false, new HashSet<string>(), s => s);
            Assert.NotNull(confirmAll);
            Assert.Contains("All devices (2)", confirmAll!.Body);
            Assert.Contains("Commands that read your data", confirmAll.Body);
            Assert.Contains("Commands that change your data", confirmAll.Body);
            Assert.Contains("Commands that control this device's power and screen", confirmAll.Body);

            // Single-row single-device confirmation uses always-body and asks once per class per open window.
            var confirmed = new HashSet<string>(StringComparer.Ordinal);
            RemoteAccessPlannedChange singlePower = RemoteControlAccessTable.PlanCell(
                entries, "e1|d1", groups, isGroup: false, "device-power", "device lock", RemoteControlAccessTable.ColumnAlways, m);
            RemoteAlwaysConfirmation? singleConfirm = RemoteControlAccessTable.BuildAlwaysConfirmation(
                singlePower, "e1|d1", 2, isSingleRowSingleDevice: true, confirmed, s => s);
            Assert.NotNull(singleConfirm);
            Assert.Contains("Phone will run commands of this kind on this device without asking you.", singleConfirm!.Body);
            foreach (string k in singleConfirm.ConfirmKeys) confirmed.Add(k);
            RemoteAccessPlannedChange secondPower = RemoteControlAccessTable.PlanCell(
                entries, "e1|d1", groups, isGroup: false, "device-power", "device sleep", RemoteControlAccessTable.ColumnAlways, m);
            Assert.Null(RemoteControlAccessTable.BuildAlwaysConfirmation(
                secondPower, "e1|d1", 2, isSingleRowSingleDevice: true, confirmed, s => s));
        }

        // ------------------------------------------------------------------ REMOTE-CONTROL 0.17 restart/shutdown & 0.24-0.25 controller ask (CYRFLP-0208)

        private sealed class FakeEndSessionObserver : RemotePowerFlow.IEndSessionObserver
        {
            private readonly bool _ending;
            private readonly List<string> _log;
            public FakeEndSessionObserver(bool ending, List<string> log) { _ending = ending; _log = log; }
            public bool ObserveEnded(TimeSpan bound)
            {
                _log.Add("observe:" + (int)bound.TotalSeconds);
                return _ending;
            }
            public void Dispose() => _log.Add("dispose");
        }

        private sealed class FakeEndSessionOs : RemotePowerFlow.IEndSessionOs
        {
            public List<string> Calls { get; } = new List<string>();
            public uint RecordedShutdownLevel { get; private set; }
            public bool AllowShutdownLevel { get; set; } = true;
            public bool AllowPrivilege { get; set; } = true;
            public bool AllowExit { get; set; } = true;
            public bool Ending { get; set; } = true;
            public string? Blocker { get; set; }
            public string? RestartReturns { get; set; }

            public bool SetLastAppShutdownLevel(uint level)
            {
                RecordedShutdownLevel = level;
                Calls.Add("level");
                return AllowShutdownLevel;
            }
            public bool EnableShutdownPrivilege() { Calls.Add("priv"); return AllowPrivilege; }
            public RemotePowerFlow.IEndSessionObserver? BeginObserve(System.Threading.SynchronizationContext? ui)
            {
                Calls.Add("probe");
                return new FakeEndSessionObserver(Ending, Calls);
            }
            public bool ExitWindows(bool restart) { Calls.Add(restart ? "exit:restart" : "exit:shutdown"); return AllowExit; }
            public string? QueryBlockingApplication() { Calls.Add("blocker"); return Blocker; }
            public string? DetectRestartReturns() { Calls.Add("returns"); return RestartReturns; }
        }

        [Fact]
        public void RemoteControl017EndSessionSetsLastAppLevelEmitsReturnsAndBlockedBy()
        {
            // Order and accepted with data.returns ("by-itself", "after-sign-in", omitted when unknown).
            var osByItself = new FakeEndSessionOs { Ending = true, RestartReturns = RemoteControl.RestartReturnsByItself };
            AppCommandResponse acceptedAuto = RemotePowerFlow.EndSession(restart: true, s => s, null, osByItself);
            Assert.Equal("accepted", acceptedAuto.Status);
            Assert.Equal(AppCommandExit.Done, acceptedAuto.ExitCode);
            Assert.InRange(osByItself.RecordedShutdownLevel, 0x100u, 0x1FFu);
            Assert.Equal(new[] { "level", "priv", "probe", "exit:restart", "observe:15", "returns", "dispose" }, osByItself.Calls.ToArray());
            Assert.NotNull(acceptedAuto.Data);
            Assert.Equal("by-itself", acceptedAuto.Data!["returns"]);

            var osAfterSignIn = new FakeEndSessionOs { Ending = true, RestartReturns = RemoteControl.RestartReturnsAfterSignIn };
            AppCommandResponse acceptedSignIn = RemotePowerFlow.EndSession(restart: true, s => s, null, osAfterSignIn);
            Assert.Equal("after-sign-in", acceptedSignIn.Data!["returns"]);

            var osUnknown = new FakeEndSessionOs { Ending = true, RestartReturns = null };
            AppCommandResponse acceptedUnknown = RemotePowerFlow.EndSession(restart: true, s => s, null, osUnknown);
            Assert.Equal("accepted", acceptedUnknown.Status);
            Assert.Null(acceptedUnknown.Data);

            // Shutdown level failure refuses before ExitWindowsEx is ever called.
            var osLevelFail = new FakeEndSessionOs { AllowShutdownLevel = false };
            AppCommandResponse refusedLevel = RemotePowerFlow.EndSession(restart: true, s => s, null, osLevelFail);
            Assert.Equal("failed", refusedLevel.Status);
            Assert.Equal(AppCommandExit.Failed, refusedLevel.ExitCode);
            Assert.Equal(new[] { "level" }, osLevelFail.Calls.ToArray());

            // Veto with blocker emits data.blockedBy and honest 0.17 failure message (never "nothing was closed").
            var osVetoBlocked = new FakeEndSessionOs { Ending = false, Blocker = "Notepad" };
            AppCommandResponse failedBlocked = RemotePowerFlow.EndSession(restart: false, s => s, null, osVetoBlocked);
            Assert.Equal("failed", failedBlocked.Status);
            Assert.Equal(AppCommandExit.Failed, failedBlocked.ExitCode);
            Assert.NotNull(failedBlocked.Data);
            Assert.Equal("Notepad", failedBlocked.Data!["blockedBy"]);
            Assert.Contains("Notepad", failedBlocked.Message);
            Assert.Contains("nothing was forced", failedBlocked.Message);
            Assert.DoesNotContain("nothing was closed", failedBlocked.Message);

            // Veto without blocker omits data.blockedBy and keeps honest 0.17 wording.
            var osVetoUnknown = new FakeEndSessionOs { Ending = false, Blocker = null };
            AppCommandResponse failedUnknown = RemotePowerFlow.EndSession(restart: true, s => s, null, osVetoUnknown);
            Assert.Equal("failed", failedUnknown.Status);
            Assert.Null(failedUnknown.Data);
            Assert.Contains("nothing was forced", failedUnknown.Message);
            Assert.DoesNotContain("nothing was closed", failedUnknown.Message);

            // Winlogon auto-sign-in classifier.
            Assert.Equal("by-itself", DeviceInterop.ClassifyRestartReturns("1", "serzh", null));
            Assert.Equal("by-itself", DeviceInterop.ClassifyRestartReturns("1", "serzh", 2));
            Assert.Equal("after-sign-in", DeviceInterop.ClassifyRestartReturns("1", "serzh", 0));
            Assert.Equal("after-sign-in", DeviceInterop.ClassifyRestartReturns("0", "serzh", null));
            Assert.Equal("after-sign-in", DeviceInterop.ClassifyRestartReturns("1", "", null));
        }

        [Fact]
        public void RemoteControl017ManifestRemoteViewSetsLiveRestartReturnsAndPreservesReturnsArray()
        {
            Dictionary<string, object> viewAfter = AppCommandManifest.Shipped.RemoteView("en", null, () => RemoteControl.RestartReturnsAfterSignIn);
            Dictionary<string, object> restartAfter = ((object[])viewAfter["commands"])
                .OfType<Dictionary<string, object>>()
                .Single(c => string.Equals(c["name"] as string, "device restart", StringComparison.Ordinal));
            var remoteAfter = Assert.IsType<Dictionary<string, object>>(restartAfter["remote"]);
            Assert.Equal("after-sign-in", remoteAfter["returns"]);
            object[] topReturns = Assert.IsType<object[]>(restartAfter["returns"]);
            string[] returnNames = topReturns.OfType<Dictionary<string, object>>().Select(r => (string)r["name"]).ToArray();
            Assert.Contains("returns", returnNames);
            Assert.Contains("blockedBy", returnNames);

            Dictionary<string, object> viewAuto = AppCommandManifest.Shipped.RemoteView("en", null, () => RemoteControl.RestartReturnsByItself);
            Dictionary<string, object> restartAuto = ((object[])viewAuto["commands"])
                .OfType<Dictionary<string, object>>()
                .Single(c => string.Equals(c["name"] as string, "device restart", StringComparison.Ordinal));
            Assert.Equal("by-itself", ((Dictionary<string, object>)restartAuto["remote"])["returns"]);

            Dictionary<string, object> viewUnknown = AppCommandManifest.Shipped.RemoteView("en", null, () => null);
            Dictionary<string, object> restartUnknown = ((object[])viewUnknown["commands"])
                .OfType<Dictionary<string, object>>()
                .Single(c => string.Equals(c["name"] as string, "device restart", StringComparison.Ordinal));
            Assert.False(((Dictionary<string, object>)restartUnknown["remote"]).ContainsKey("returns"));
        }

        [Fact]
        public void RemoteControl024And025ControllerParsesDeviceAskArrayPlacesInFindGroupAndRendersOutcomes()
        {
            const string peerCommandsJson = @"{
  ""cliVersion"": ""1.9"",
  ""commands"": [
    {
      ""name"": ""device ask"",
      ""summary"": ""Ask a multiple-choice question on this device."",
      ""risk"": ""safe"",
      ""remote"": { ""confirm"": ""grant"", ""access"": ""always"" },
      ""args"": [
        { ""name"": ""question-id"", ""kind"": ""string"", ""required"": true },
        { ""name"": ""question"", ""kind"": ""string"", ""required"": true },
        { ""name"": ""options"", ""kind"": ""array"", ""items"": { ""kind"": ""string"" }, ""required"": true },
        { ""name"": ""timeout-seconds"", ""kind"": ""int"", ""required"": false }
      ]
    },
    {
      ""name"": ""device ask-cancel"",
      ""summary"": ""Withdraw an active question."",
      ""risk"": ""safe"",
      ""remote"": { ""confirm"": ""grant"", ""access"": ""always"" },
      ""args"": [
        { ""name"": ""question-id"", ""kind"": ""string"", ""required"": true }
      ]
    },
    {
      ""name"": ""device ring"",
      ""summary"": ""Ring this device."",
      ""risk"": ""safe"",
      ""remote"": { ""confirm"": ""grant"", ""access"": ""always"" },
      ""args"": []
    }
  ]
}";
            var parsedData = (Dictionary<string, object>)RemoteControl.Json().DeserializeObject(peerCommandsJson)!;
            var device = new RemoteController.RemoteTargetDevice { DeviceId = "phone-1", Name = "Phone", Product = "fms-android" };
            RemoteController.LearnVerbs(device, parsedData, "en");

            RemoteTargetVerb askVerb = Assert.Single(device.Verbs, v => v.Name == "device ask");
            RemoteTargetArg optionsArg = Assert.Single(askVerb.Args, a => a.Name == "options");
            Assert.Equal("array", optionsArg.Kind);
            Assert.Equal("string", optionsArg.ItemKind);
            Assert.True(optionsArg.Required);

            // C2 placement: device ask in g-find; device ask-cancel hidden while idle, shown first in g-find while waiting.
            PanelModel idle = RemoteControlPanel.BuildPanel(device, powerCountdownActive: false, activeAskQuestionId: null, s => s);
            PanelGroup findIdle = Assert.Single(idle.Groups, g => g.Id == RemoteControlPanel.GroupFind);
            Assert.DoesNotContain(findIdle.Items, i => i.Verb.Name == "device ask-cancel");
            PanelItem askItem = Assert.Single(findIdle.Items, i => i.Verb.Name == "device ask");
            Assert.Equal(PanelItemKind.FormTrigger, askItem.Kind);
            Assert.Equal("Ask a question..", askItem.Caption);

            PanelModel waiting = RemoteControlPanel.BuildPanel(device, powerCountdownActive: false, activeAskQuestionId: "q-42", s => s);
            PanelGroup findWaiting = Assert.Single(waiting.Groups, g => g.Id == RemoteControlPanel.GroupFind);
            Assert.Equal("device ask-cancel", findWaiting.Items[0].Verb.Name);
            Assert.Equal(PanelItemKind.Button, findWaiting.Items[0].Kind);
            Assert.Equal("Withdraw question", findWaiting.Items[0].Caption);
            Assert.Equal("q-42", findWaiting.Items[0].FixedArgs!["question-id"]);
            Assert.True(RemoteControlPanel.IsOutOfBandCancelVerb("device ask-cancel"));

            // Form arguments omit controller-generated question-id and keep plain localized field captions.
            List<RemoteTargetArg> formArgs = RemoteControlPanel.FormArgsOf(askVerb);
            Assert.Equal(new[] { "question", "options", "timeout-seconds" }, formArgs.Select(a => a.Name).ToArray());
            Assert.Equal("Question", RemoteControlWords.ArgCaption("question", s => s));
            Assert.Equal("Answers", RemoteControlWords.ArgCaption("options", s => s));
            Assert.Equal("Wait, seconds", RemoteControlWords.ArgCaption("timeout-seconds", s => s));

            // Validation and JSON string-array serialization.
            Assert.False(RemoteControlPanel.PrepareFormArgs(askVerb, new Dictionary<string, string> { ["question"] = "Continue?", ["options"] = "OnlyOne" }, s => s, out _, out _));
            Assert.False(RemoteControlPanel.PrepareFormArgs(askVerb, new Dictionary<string, string> { ["question"] = "Continue?", ["options"] = "Same, Same" }, s => s, out _, out _));
            Assert.False(RemoteControlPanel.PrepareFormArgs(askVerb, new Dictionary<string, string> { ["question"] = "Continue?", ["options"] = "A, B, C, D, E" }, s => s, out _, out _));
            Assert.False(RemoteControlPanel.PrepareFormArgs(askVerb, new Dictionary<string, string> { ["question"] = "Continue?", ["options"] = "Yes, No", ["timeout-seconds"] = "5" }, s => s, out _, out _));

            Assert.True(RemoteControlPanel.PrepareFormArgs(
                askVerb,
                new Dictionary<string, string> { ["question"] = "Continue?", ["options"] = "Yes\nNo\nLater", ["timeout-seconds"] = "120" },
                s => s,
                out Dictionary<string, string> prepared,
                out string? error));
            Assert.Null(error);
            Assert.True(RemoteControl.IsRequestId(prepared["question-id"]));

            Dictionary<string, object> typed = RemoteController.ConvertArgs(askVerb, prepared);
            string[] serializedOptions = Assert.IsType<string[]>(typed["options"]);
            Assert.Equal(new[] { "Yes", "No", "Later" }, serializedOptions);
            Assert.Equal(120, typed["timeout-seconds"]);
            string wireJson = RemoteControl.Json().Serialize(typed);
            Assert.Contains("\"options\":[\"Yes\",\"No\",\"Later\"]", wireJson);

            // Rule 13 ask wait budget.
            Assert.Equal(390, RemoteControl.AskWaitBudgetSeconds(RemoteControl.DefaultAskTimeoutSeconds));
            Assert.Equal(100, RemoteControl.AskWaitBudgetSeconds(5));
            Assert.Equal(3690, RemoteControl.AskWaitBudgetSeconds(5000));

            // Outcome words & C2/C3/T5 rendering in EN/RU/UK and all 13 UI locales.
            Assert.Equal("no reply", RemoteControlWords.OutcomeKey("failed:no-reply", out bool knownNoReply));
            Assert.True(knownNoReply);
            Assert.Equal("question withdrawn", RemoteControlWords.OutcomeKey("refused:ask-withdrawn", out bool knownWithdrawn));
            Assert.True(knownWithdrawn);

            Assert.Equal("нет ответа", Localization.Translate("Русский", "no reply"));
            Assert.Equal("немає відповіді", Localization.Translate("Українська", "no reply"));
            Assert.Equal("вопрос снят", Localization.Translate("Русский", "question withdrawn"));
            Assert.Equal("запитання знято", Localization.Translate("Українська", "question withdrawn"));
            Assert.Equal("Задать вопрос", Localization.Translate("Русский", "Ask a question"));
            Assert.Equal("Поставити запитання", Localization.Translate("Українська", "Ask a question"));
            Assert.Equal("Снять вопрос", Localization.Translate("Русский", "Withdraw question"));
            Assert.Equal("Зняти запитання", Localization.Translate("Українська", "Withdraw question"));
            Assert.Equal("Вопрос", Localization.Translate("Русский", "Question"));
            Assert.Equal("Запитання", Localization.Translate("Українська", "Question"));
            Assert.Equal("Варианты ответа", Localization.Translate("Русский", "Answers"));
            Assert.Equal("Варіанти відповіді", Localization.Translate("Українська", "Answers"));
            Assert.Equal("Ждать, секунд", Localization.Translate("Русский", "Wait, seconds"));
            Assert.Equal("Чекати, секунд", Localization.Translate("Українська", "Wait, seconds"));

            string[] requiredKeys =
            {
                "no reply", "question withdrawn", "Ask a question", "Withdraw question",
                "Question", "Answers", "Wait, seconds",
                "2 to 4 choices, one per line or separated by commas.",
                "Enter a question (1 to 200 characters).",
                "Enter 2 to 4 distinct answers (up to 40 characters each).",
                "Wait time must be between 10 and 3600 seconds.",
                "An application did not agree to close, so nothing was forced; programs that Windows already closed stay closed.",
                "An application ({0}) did not agree to close, so nothing was forced; programs that Windows already closed stay closed.",
            };
            foreach (string lang in Localization.Names)
                foreach (string key in requiredKeys)
                    Assert.False(string.IsNullOrWhiteSpace(Localization.Translate(lang, key)));

            string c3NoReply = RemoteControlWords.DisplaySent("2026-12-15 10:00:00 | Phone (abc123) | device ask | - | failed:no-reply | exit 2", s => s);
            Assert.Contains("Ask a question: no reply", c3NoReply);
            string c3Withdrawn = RemoteControlWords.DisplaySent("2026-12-15 10:01:00 | Phone (abc123) | device ask | - | refused:ask-withdrawn | exit 16", s => s);
            Assert.Contains("Ask a question: question withdrawn", c3Withdrawn);
            string t5NoReply = RemoteControlWords.Display("2026-12-15 10:00:00 | Phone (abc123) | device ask | safe | failed:no-reply | exit 2", s => s);
            Assert.Contains("Ask a question: no reply", t5NoReply);

            string c2Answered = RemoteControlPanel.FormatAnswer(
                new RemoteTargetAnswer
                {
                    Verb = "device ask",
                    Status = "done",
                    Exit = AppCommandExit.Done,
                    Data = new Dictionary<string, object> { ["questionId"] = "q-1", ["outcome"] = "answered", ["answer"] = "Yes", ["index"] = 0 },
                },
                s => s);
            Assert.Equal("done - Yes", c2Answered);
        }

        [Fact]
        public void RemoteViewAndPolicyRejectBatchFileOptionsOnTextVerbsAndKeepTextRequired()
        {
            Dictionary<string, object> view = AppCommandManifest.Shipped.RemoteView("en", RemoteControlGrant.Ticked("e", "c", "Phone"));
            var commands = ((object[])view["commands"]).Cast<Dictionary<string, object>>().ToList();

            foreach (string verb in new[] { "text convert", "text flip-case" })
            {
                Dictionary<string, object> entry = commands.Single(c => (string)c["name"] == verb);
                Assert.False(entry.ContainsKey("oneOf"));
                var args = ((object[])entry["args"]).Cast<Dictionary<string, object>>().ToList();
                Assert.DoesNotContain(args, a => (string)a["name"] == "in");
                Assert.DoesNotContain(args, a => (string)a["name"] == "out");
                Assert.DoesNotContain(args, a => (string)a["name"] == "format");
                Assert.DoesNotContain(args, a => (string)a["name"] == "overwrite");
                Dictionary<string, object> textArg = args.Single(a => (string)a["name"] == "text");
                Assert.Equal(true, textArg["required"]);
            }

            RemoteControlGrant grant = RemoteControlGrant.Ticked("e", "c", "Phone");
            // Remote single-text calls keep working as before.
            Assert.Equal(RemoteControlVerdictKind.Run, RemoteControlPolicy.Decide(
                Parsed(Request("text convert", new Dictionary<string, object> { ["text"] = "ghbdtn", ["from"] = "en", ["to"] = "ru" })),
                "", true, grant, AppCommandManifest.Shipped, Now).Kind);
            Assert.Equal(RemoteControlVerdictKind.Run, RemoteControlPolicy.Decide(
                Parsed(Request("text flip-case", new Dictionary<string, object> { ["text"] = "hELLO" })),
                "", true, grant, AppCommandManifest.Shipped, Now).Kind);

            // Paths and batch-only options are never taken from another device.
            foreach (Dictionary<string, object> badArgs in new[]
            {
                new Dictionary<string, object> { ["in"] = @"C:\temp\a.txt", ["out"] = @"C:\temp\b.txt", ["from"] = "en", ["to"] = "ru" },
                new Dictionary<string, object> { ["text"] = "ghbdtn", ["from"] = "en", ["to"] = "ru", ["out"] = @"C:\temp\b.txt" },
                new Dictionary<string, object> { ["text"] = "ghbdtn", ["from"] = "en", ["to"] = "ru", ["format"] = "lines" },
                new Dictionary<string, object> { ["text"] = "ghbdtn", ["from"] = "en", ["to"] = "ru", ["overwrite"] = true },
            })
            {
                RemoteControlVerdict verdict = RemoteControlPolicy.Decide(
                    Parsed(Request("text convert", badArgs)), "", true, grant, AppCommandManifest.Shipped, Now);
                AssertRefused(verdict, AppCommandReasons.BadArgument, AppCommandExit.Usage);
            }

            foreach (Dictionary<string, object> badArgs in new[]
            {
                new Dictionary<string, object> { ["in"] = @"C:\temp\a.txt", ["out"] = @"C:\temp\b.txt" },
                new Dictionary<string, object> { ["text"] = "hELLO", ["format"] = "json" },
                new Dictionary<string, object> { ["text"] = "hELLO", ["overwrite"] = true },
            })
            {
                RemoteControlVerdict verdict = RemoteControlPolicy.Decide(
                    Parsed(Request("text flip-case", badArgs)), "", true, grant, AppCommandManifest.Shipped, Now);
                AssertRefused(verdict, AppCommandReasons.BadArgument, AppCommandExit.Usage);
            }
        }

        [Fact]
        public void ReconnectBackoff_SessionReplacedUsesSlowScheduleAndDoesNotResetOnShortDrop()
        {
            var backoff = new ExchangeReconnectBackoff(() => 0.5); // 1.0x multiplier (zero jitter)

            Assert.Equal(TimeSpan.FromSeconds(60), backoff.NextDelay(sessionReplaced: true, TimeSpan.Zero, 60));
            Assert.True(backoff.IsSlowMode);
            Assert.Equal(TimeSpan.FromSeconds(120), backoff.NextDelay(sessionReplaced: true, TimeSpan.Zero, 60));
            Assert.Equal(TimeSpan.FromSeconds(300), backoff.NextDelay(sessionReplaced: true, TimeSpan.Zero, 60));
            Assert.Equal(TimeSpan.FromSeconds(300), backoff.NextDelay(sessionReplaced: false, TimeSpan.FromSeconds(5), 60));
        }

        [Fact]
        public void ReconnectBackoff_FiveShortDropsEscalateToSlowSchedule()
        {
            var backoff = new ExchangeReconnectBackoff(() => 0.5); // 1.0x multiplier

            Assert.Equal(TimeSpan.FromSeconds(1), backoff.NextDelay(false, TimeSpan.FromSeconds(5), 60));
            Assert.Equal(TimeSpan.FromSeconds(2), backoff.NextDelay(false, TimeSpan.FromSeconds(5), 60));
            Assert.Equal(TimeSpan.FromSeconds(4), backoff.NextDelay(false, TimeSpan.FromSeconds(5), 60));
            Assert.Equal(TimeSpan.FromSeconds(8), backoff.NextDelay(false, TimeSpan.FromSeconds(5), 60));
            Assert.False(backoff.IsSlowMode);
            // 5th consecutive short-lived drop escalates to slow schedule (60 -> 120 -> 300 s)
            Assert.Equal(TimeSpan.FromSeconds(60), backoff.NextDelay(false, TimeSpan.FromSeconds(5), 60));
            Assert.True(backoff.IsSlowMode);
            Assert.Equal(TimeSpan.FromSeconds(120), backoff.NextDelay(false, TimeSpan.FromSeconds(5), 60));
            Assert.Equal(TimeSpan.FromSeconds(300), backoff.NextDelay(false, TimeSpan.FromSeconds(5), 60));
        }

        [Fact]
        public void ReconnectBackoff_StabilityWindowResetsBackoffAndSlowMode()
        {
            var backoff = new ExchangeReconnectBackoff(() => 0.5); // 1.0x multiplier
            backoff.NextDelay(sessionReplaced: true, TimeSpan.Zero, 20);
            Assert.True(backoff.IsSlowMode);

            // Connected >= min(30, keepaliveSeconds) resets backoff
            Assert.Equal(TimeSpan.FromSeconds(1), backoff.NextDelay(false, TimeSpan.FromSeconds(20), 20));
            Assert.False(backoff.IsSlowMode);
            Assert.Equal(0, backoff.ConsecutiveShortDrops);
        }

        [Fact]
        public void ReconnectBackoff_ConnectFailuresStayOutOfSlowModeAndCapWithinWindow()
        {
            var backoff = new ExchangeReconnectBackoff(() => 0.5); // 1.0x multiplier

            int[] expected = { 1, 2, 4, 8, 16, 16, 16, 16, 16, 16 };
            foreach (int sec in expected)
                Assert.Equal(TimeSpan.FromSeconds(sec), backoff.NextDelay(false, TimeSpan.Zero, 60, sessionEstablished: false));

            Assert.False(backoff.IsSlowMode);
            Assert.Equal(0, backoff.ConsecutiveShortDrops);

            var maxJitter = new ExchangeReconnectBackoff(() => 1.0); // +20% jitter
            for (int i = 0; i < 6; i++)
                Assert.True(maxJitter.NextDelay(false, TimeSpan.Zero, 60, sessionEstablished: false) <= TimeSpan.FromSeconds(19.2));
        }

        [Fact]
        public void ReconnectBackoff_ConnectFailuresKeepSlowModeAndShortDropCount()
        {
            var replaced = new ExchangeReconnectBackoff(() => 0.5);
            Assert.Equal(TimeSpan.FromSeconds(60), replaced.NextDelay(sessionReplaced: true, TimeSpan.Zero, 60));
            Assert.Equal(TimeSpan.FromSeconds(120), replaced.NextDelay(false, TimeSpan.Zero, 60, sessionEstablished: false));
            Assert.Equal(TimeSpan.FromSeconds(300), replaced.NextDelay(false, TimeSpan.Zero, 60, sessionEstablished: false));
            Assert.True(replaced.IsSlowMode);

            var drops = new ExchangeReconnectBackoff(() => 0.5);
            Assert.Equal(TimeSpan.FromSeconds(1), drops.NextDelay(false, TimeSpan.FromSeconds(5), 60, sessionEstablished: true));
            Assert.Equal(TimeSpan.FromSeconds(2), drops.NextDelay(false, TimeSpan.FromSeconds(5), 60, sessionEstablished: true));
            Assert.Equal(TimeSpan.FromSeconds(4), drops.NextDelay(false, TimeSpan.FromSeconds(5), 60, sessionEstablished: true));
            Assert.Equal(TimeSpan.FromSeconds(8), drops.NextDelay(false, TimeSpan.FromSeconds(5), 60, sessionEstablished: true));
            Assert.Equal(TimeSpan.FromSeconds(16), drops.NextDelay(false, TimeSpan.Zero, 60, sessionEstablished: false));
            Assert.False(drops.IsSlowMode);
            Assert.Equal(4, drops.ConsecutiveShortDrops);
            Assert.Equal(TimeSpan.FromSeconds(60), drops.NextDelay(false, TimeSpan.FromSeconds(5), 60, sessionEstablished: true));
            Assert.True(drops.IsSlowMode);
        }

        [Fact]
        public void RemoteCommandsView_StateOf_ReturnsSessionReplaced()
        {
            var view = new RemoteCommandsView { Listening = true };
            view.Entries.Add(new RemoteCommandsEntryView
            {
                EntryId = "e1",
                ServerCommand = true,
                State = RemoteStreamState.SessionReplaced
            });

            Assert.Equal(RemoteThisDeviceState.SessionReplaced, RemoteCommandsView.StateOf(view));
            Assert.Equal("state-session-replaced", RemoteControlWords.ThisDeviceStateId(RemoteThisDeviceState.SessionReplaced));
        }

        [Fact]
        public void NewDeviceTemplateIsInheritedOnceByAFirstSeenDevice()
        {
            var state = new RemoteControlOnboardingState();
            var grants = new List<RemoteControlGrant>();
            var templates = new List<RemoteControlGrant> { RemoteControlGrant.Ticked("e", RemoteControlAccessTable.NewDevicesId, "t") };
            var peers = new List<ExchangePeer> { new ExchangePeer { DeviceId = "d1" } };

            // The first directory of an entry is its baseline: nothing is inherited.
            Assert.Empty(RemoteControlOnboardingState.InheritNewDevices(state, "e", peers, grants, templates));
            RemoteControlOnboardingState.ReconcileDirectory(state, "e", false, peers, grants, out _, out _);

            peers.Add(new ExchangePeer { DeviceId = "d2" });
            RemoteControlGrant added = Assert.Single(RemoteControlOnboardingState.InheritNewDevices(state, "e", peers, grants, templates));
            Assert.Equal("d2", added.DeviceId);

            // Revoked or key-changed (the grant dropped), then listed again: never inherited twice.
            grants.Clear();
            Assert.Empty(RemoteControlOnboardingState.InheritNewDevices(state, "e", peers, grants, templates));
        }
    }
}
