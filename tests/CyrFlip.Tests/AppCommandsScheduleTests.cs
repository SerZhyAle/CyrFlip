using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>The command line of the schedule verbs (ticket CYRFLP-0258): the positional target beside the switches.</summary>
    public class AppCommandsScheduleTests
    {
        [Theory]
        [InlineData("schedule", "remove", "Backup")]
        [InlineData("schedule", "remove", "--target", "Backup")]
        [InlineData("schedule", "run", "Backup", "--wait")]
        [InlineData("schedule", "run", "--wait", "Backup")]
        public void TargetIsReadWithOrWithoutItsName(params string[] args)
        {
            AppCommandLineResult parsed = AppCommandLine.Parse(args);

            Assert.Equal(AppCommandLineKind.Command, parsed.Kind);
            Assert.Equal("Backup", parsed.Invocation!.Option("target"));
        }

        [Theory]
        [InlineData("schedule", "remove")]
        [InlineData("schedule", "remove", "one", "two")]
        [InlineData("schedule", "run")]
        [InlineData("schedule", "run", "Backup", "--all")]
        [InlineData("schedule", "list", "Backup")]
        public void WrongTargetsAreRefused(params string[] args)
            => Assert.NotEqual(AppCommandLineKind.Command, AppCommandLine.Parse(args).Kind);

        [Theory]
        [InlineData("schedule", "service", "status")]
        [InlineData("schedule", "service", "status", "--json")]
        [InlineData("SCHEDULE", "SERVICE", "REGISTER", "--result", "out.json")]
        [InlineData("schedule", "service", "remove", "--json")]
        public void ServiceVerbsParseAsThreeWordCommands(params string[] args)
        {
            AppCommandLineResult parsed = AppCommandLine.Parse(args);

            Assert.Equal(AppCommandLineKind.Command, parsed.Kind);
            Assert.Equal(string.Join(" ", args.Take(3)).ToLowerInvariant(), parsed.Invocation!.Spec.Name);
        }

        [Theory]
        [InlineData(AppCommandReasons.UnknownVerb, "schedule", "service", "bogus")]
        [InlineData(AppCommandReasons.UnknownVerb, "schedule", "service")]
        [InlineData(AppCommandReasons.BadArgument, "schedule", "service", "status", "extra")]
        [InlineData(AppCommandReasons.BadArgument, "schedule", "service", "status", "--bogus")]
        public void UnknownThreeWordVerbAndExtraArgsAreRefused(string expectedReason, params string[] args)
        {
            AppCommandLineResult parsed = AppCommandLine.Parse(args);

            Assert.Equal(AppCommandLineKind.Refused, parsed.Kind);
            Assert.Equal(expectedReason, parsed.Reason);
        }

        [Fact]
        public void EveryManifestVerbParsesToItsSpec()
        {
            Assert.NotEmpty(AppCommandManifest.Shipped.Commands);
            foreach (AppCommandSpec spec in AppCommandManifest.Shipped.Commands)
            {
                string[] verbWords = spec.Name.Split(' ');
                string[] optionArgs = BuildMinimalValidArgs(spec);

                AppCommandLineResult parsed = AppCommandLine.Parse(verbWords.Concat(optionArgs).ToArray());
                Assert.True(parsed.Kind == AppCommandLineKind.Command && parsed.Invocation?.Spec.Name == spec.Name,
                    $"Failed to parse manifest verb '{spec.Name}': kind={parsed.Kind}, reason={parsed.Reason}, matched={parsed.Invocation?.Spec.Name}");

                AppCommandLineResult upper = AppCommandLine.Parse(
                    verbWords.Select(w => w.ToUpperInvariant()).Concat(optionArgs).ToArray());
                Assert.True(upper.Kind == AppCommandLineKind.Command && upper.Invocation?.Spec.Name == spec.Name,
                    $"Failed to parse uppercase manifest verb '{spec.Name}': kind={upper.Kind}, reason={upper.Reason}, matched={upper.Invocation?.Spec.Name}");
            }
        }

        [Fact]
        public void FourWordVerbMatchesLongestPrefix()
        {
            byte[] raw = Encoding.UTF8.GetBytes(
                "{\"cliVersion\":\"9.0\",\"commands\":[" +
                "{\"name\":\"a b\",\"coldStart\":\"oneshot\",\"risk\":\"safe\"}," +
                "{\"name\":\"a b c d\",\"coldStart\":\"oneshot\",\"risk\":\"safe\"}" +
                "]}");
            AppCommandManifest manifest = AppCommandManifest.Parse(raw);

            AppCommandLineResult four = AppCommandLine.Parse(new[] { "a", "b", "c", "d" }, manifest);
            Assert.Equal(AppCommandLineKind.Command, four.Kind);
            Assert.Equal("a b c d", four.Invocation!.Spec.Name);
            Assert.Empty(four.Invocation.Args);

            AppCommandLineResult two = AppCommandLine.Parse(new[] { "a", "b" }, manifest);
            Assert.Equal(AppCommandLineKind.Command, two.Kind);
            Assert.Equal("a b", two.Invocation!.Spec.Name);

            AppCommandLineResult three = AppCommandLine.Parse(new[] { "a", "b", "c" }, manifest);
            Assert.Equal(AppCommandLineKind.Refused, three.Kind);
            Assert.Equal(AppCommandReasons.BadArgument, three.Reason);
        }

        private static string[] BuildMinimalValidArgs(AppCommandSpec spec)
        {
            var chosen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var args = new List<string>();
            void AddOption(string name)
            {
                if (!chosen.Add(name)) return;
                AppCommandArg arg = spec.Arg(name)!;
                args.Add("--" + arg.Name);
                args.Add(SampleValue(arg));
            }

            foreach (AppCommandArg arg in spec.Args)
                if (arg.Required) AddOption(arg.Name);
            foreach (IReadOnlyList<string> group in spec.OneOf)
                AddOption(group[0]);
            return args.ToArray();
        }

        private static string SampleValue(AppCommandArg arg)
        {
            switch (arg.Kind)
            {
                case "bool": return "true";
                case "int": return "1";
                case "guid": return "3f2504e0-4f89-11d3-9a0c-0305e82c3301";
                case "enum":
                    Assert.NotEmpty(arg.Values);
                    return arg.Values[0];
                case "path": return "out.txt";
                default: return "value";
            }
        }
    }
}
