using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>The producer side of <c>TRAFFICLIGHT-SUMMARY</c> 0.1 (ticket CYRFLP-0400).</summary>
    public sealed class TrafficLightSummaryFileTests : IDisposable
    {
        private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "cyrflip-summary-" + Guid.NewGuid().ToString("N"));

        private string FilePath => Path.Combine(_folder, TrafficLightSummaryFile.FileName);

        public void Dispose()
        {
            try { Directory.Delete(_folder, recursive: true); }
            catch (IOException) { }
        }

        [Fact]
        public void PayloadHasExactlyTheTenKeysAndNothingThatNamesATarget()
        {
            var engine = new TrafficLightEngine();
            engine.SetTargets(new List<TrafficLightTarget>
            {
                new TrafficLightTarget { Id = "secret-id", Label = "Secret label", Kind = TrafficLightKinds.Ping, Address = "10.11.12.13" },
            });

            string text = TrafficLightSummaryFile.Serialize(engine);

            var data = (IDictionary<string, object>)new JavaScriptSerializer().DeserializeObject(text)!;
            Assert.Equal(
                new[] { "degraded", "down", "invalid", "lastCheckedUtc", "off", "ok", "stale", "state", "total", "unknown" },
                data.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
            Assert.Equal("unknown", data["state"]);
            Assert.Null(data["lastCheckedUtc"]);
            Assert.DoesNotContain("secret", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("10.11.12.13", text);
        }

        [Fact]
        public void WritesTheLatestTextWithoutABomAndLeavesNoTemporaryFile()
        {
            var file = new TrafficLightSummaryFile(_folder);
            string current = "{\"state\":\"ok\"}";
            file.Start(() => current);
            Assert.True(file.Flush(Wait));
            Assert.Equal((byte)'{', File.ReadAllBytes(FilePath)[0]);

            current = "{\"state\":\"down\"}";
            file.Refresh();
            Assert.True(file.Flush(Wait));

            Assert.Equal(current, File.ReadAllText(FilePath));
            Assert.Equal(new[] { FilePath }, Directory.GetFiles(_folder));
        }

        [Fact]
        public void AnUnchangedSummaryIsNotWrittenAgain()
        {
            var file = new TrafficLightSummaryFile(_folder);
            file.Start(() => "{}");
            Assert.True(file.Flush(Wait));
            File.Delete(FilePath);

            file.Refresh();
            Assert.True(file.Flush(Wait));

            Assert.False(File.Exists(FilePath));
        }

        [Fact]
        public void StopRemovesOnlyTheSummaryAndLaterRefreshesAreIgnored()
        {
            Directory.CreateDirectory(_folder);
            string layout = Path.Combine(_folder, LayoutPublisher.CodeFileName);
            File.WriteAllText(layout, "EN");
            var file = new TrafficLightSummaryFile(_folder);
            file.Start(() => "{}");
            Assert.True(file.Flush(Wait));

            file.Stop();
            file.Refresh();
            Assert.True(file.Flush(Wait));

            Assert.False(File.Exists(FilePath));
            Assert.True(File.Exists(layout));
        }

        [Fact]
        public void StopRemovesALeftOverOfAnEarlierRun()
        {
            Directory.CreateDirectory(_folder);
            File.WriteAllText(FilePath, "{}");

            new TrafficLightSummaryFile(_folder).Stop();

            Assert.False(File.Exists(FilePath));
        }
    }
}
