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
            ask.Classes["safe"] = RemoteControl.ConsentAsk;
            Assert.Equal(RemoteControlVerdictKind.Ask, Decide(Request("layout current"), grant: ask).Kind);
            RemoteControlGrant reads = SafeAlways();
            reads.Classes["reads-user-data"] = RemoteControl.ConsentAsk;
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
            list[0].Classes["writes-user-data"] = RemoteControl.ConsentAsk;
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
            Assert.Equal("1.4", m.CliVersion);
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
            Assert.Equal("1.4", view["cliVersion"]);
            Assert.True(Encoding.UTF8.GetByteCount(new JavaScriptSerializer().Serialize(view)) < RemoteControl.MaxPayloadBytes);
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
            Assert.Equal("2026-12-12 19:25 MARK (viewer) - Tell whether it is ready: done", RemoteControlWords.Display(line, s => s));
        }

        [Fact]
        public void ALogFieldHoldsNoSeparatorAndNoControlCharacter()
        {
            Assert.Equal("Phone A", RemoteCommandsLog.Clean("Pho|ne\r\n A", 40));
            Assert.Equal("?", RemoteCommandsLog.Clean("\u0007", 40));
            Assert.Equal("abc", RemoteCommandsLog.Clean("abcdef", 3));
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
            always.Classes["writes-user-data"] = RemoteControl.ConsentAlways;
            Assert.Equal(RemoteControlVerdictKind.Run,
                RemoteControlPolicy.Decide(request, "", true, always, AppCommandManifest.Shipped, Now).Kind);

            RemoteControlGrant ask = RemoteControlGrant.Ticked("e", "c", "Phone");
            ask.Classes["writes-user-data"] = RemoteControl.ConsentAsk;
            Assert.Equal(RemoteControlVerdictKind.Ask,
                RemoteControlPolicy.Decide(request, "", true, ask, AppCommandManifest.Shipped, Now).Kind);
        }

        [Fact]
        public void DeviceScreenshotAsksUnderAskConsentAndRunsUnderAlways()
        {
            RemoteControlRequest request = Parsed(Request("device screenshot"));
            RemoteControlGrant always = RemoteControlGrant.Ticked("e", "c", "Phone");
            always.Classes["reads-user-data"] = RemoteControl.ConsentAlways;
            Assert.Equal(RemoteControlVerdictKind.Run,
                RemoteControlPolicy.Decide(request, "", true, always, AppCommandManifest.Shipped, Now).Kind);

            RemoteControlGrant ask = RemoteControlGrant.Ticked("e", "c", "Phone");
            ask.Classes["reads-user-data"] = RemoteControl.ConsentAsk;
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
            Assert.Equal("2026-12-12T10:00:00Z", online.Data["sinceUtc"]);
            var functions = (string[])online.Data["functions"];
            Assert.Contains("clipboard", functions);
            Assert.Contains("notes-sync", functions);
            Assert.Contains("remote-control", functions);
            Assert.Contains("settings-standard", functions);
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
            Assert.Equal("", off.Data["sinceUtc"]);
            Assert.Empty((string[])off.Data["functions"]);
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
            Assert.Contains("Confirm on that device", RemoteControlWords.ControllerVerbLine(shareAdd, s => s));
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

            Assert.Equal("Folder", RemoteControlWords.ArgCaption("folder", s => s));
            Assert.Equal("For device or account", RemoteControlWords.ArgCaption("for", s => s));
            Assert.Equal("Name", RemoteControlWords.ArgCaption("name", s => s));
            Assert.Equal("Task or item", RemoteControlWords.ArgCaption("id", s => s));
        }
    }
}
