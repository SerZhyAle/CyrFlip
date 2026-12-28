using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace CyrFlip.Tests
{
    public class AppCommandsDeviceStatusTests
    {
        private static readonly Func<string, string> En = s => s;

        [Fact]
        public void FormatStatus_UnreadableAudio_ReturnsPartialDataAndReadableSummary()
        {
            AppCommandResponse res = AppCommandsDevice.FormatStatus(
                battery: 82, charging: true, uptimeSeconds: 3600, idleSeconds: 12,
                screenOn: true, locked: false, volumeRead: false, volume: 0, muted: false, keepAwake: true, En);

            Assert.Equal("failed", res.Status);
            Assert.Equal(AppCommandExit.Failed, res.ExitCode);
            Assert.Equal(AppCommandReasons.Error, res.Reason);
            Assert.NotNull(res.Data);
            Assert.Equal(82, res.Data!["batteryPercent"]);
            Assert.Equal(true, res.Data["charging"]);
            Assert.Equal(3600L, res.Data["uptimeSeconds"]);
            Assert.Equal(12, res.Data["idleSeconds"]);
            Assert.Equal(true, res.Data["screenOn"]);
            Assert.Equal(false, res.Data["locked"]);
            Assert.Equal(-1, res.Data["volume"]);
            Assert.Equal(false, res.Data["muted"]);
            Assert.Equal(true, res.Data["keepAwake"]);

            Assert.Contains("Battery 82% (charging)", res.Message);
            Assert.Contains("Uptime 3600s", res.Message);
            Assert.Contains("Idle 12s", res.Message);
            Assert.Contains("Screen on", res.Message);
            Assert.Contains("Unlocked", res.Message);
            Assert.Contains("Keep-awake on", res.Message);
            Assert.Contains("Volume unknown", res.Message);
            Assert.Contains("audio endpoint", res.Message);
        }

        [Fact]
        public void FormatStatus_ReadableAudio_ReturnsDoneAndAllFields()
        {
            AppCommandResponse res = AppCommandsDevice.FormatStatus(
                battery: -1, charging: false, uptimeSeconds: 120, idleSeconds: 5,
                screenOn: false, locked: true, volumeRead: true, volume: 42, muted: true, keepAwake: false, En);

            Assert.Equal("done", res.Status);
            Assert.Equal(AppCommandExit.Done, res.ExitCode);
            Assert.NotNull(res.Data);
            Assert.Equal(-1, res.Data!["batteryPercent"]);
            Assert.Equal(42, res.Data["volume"]);
            Assert.Equal(true, res.Data["muted"]);

            Assert.Contains("No battery", res.Message);
            Assert.Contains("Uptime 120s", res.Message);
            Assert.Contains("Idle 5s", res.Message);
            Assert.Contains("Screen off", res.Message);
            Assert.Contains("Locked", res.Message);
            Assert.Contains("Keep-awake off", res.Message);
            Assert.Contains("Volume 42% (muted)", res.Message);
        }

        [Fact]
        public void DeviceStatus_AcceptsLocalJsonAndResult_ButOmitsThemRemotely()
        {
            AppCommandLineResult parsedJson = AppCommandLine.Parse(new[] { "device", "status", "--json" });
            Assert.Equal(AppCommandLineKind.Command, parsedJson.Kind);
            Assert.True(parsedJson.Invocation!.Flag("json"));

            AppCommandLineResult parsedResult = AppCommandLine.Parse(new[] { "device", "status", "--result", "out.json" });
            Assert.Equal(AppCommandLineKind.Command, parsedResult.Kind);
            Assert.Equal("out.json", parsedResult.Invocation!.Option("result"));

            Dictionary<string, object> remoteView = AppCommandManifest.Shipped.RemoteView();
            Dictionary<string, object> entry = ((object[])remoteView["commands"])
                .Cast<Dictionary<string, object>>()
                .Single(c => (string)c["name"] == "device status");
            string[] argNames = ((object[])entry["args"])
                .Cast<Dictionary<string, object>>()
                .Select(a => (string)a["name"])
                .ToArray();
            Assert.DoesNotContain("json", argNames);
            Assert.DoesNotContain("result", argNames);
        }
    }
}
