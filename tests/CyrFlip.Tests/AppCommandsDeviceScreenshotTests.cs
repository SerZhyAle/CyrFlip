using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CyrFlip;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>
    /// <c>device screenshot</c> (REMOTE-CONTROL rule 26, ticket CYRFLP-0158) over a fake host and the in-memory file
    /// system of <see cref="ScreenshotSaverCommandTests.CommandFs"/>: the busy and refused captures, the path-only
    /// answer, and the save that did not land. The live capture of a real screen is the owner's two-device test (R17).
    /// </summary>
    public class AppCommandsDeviceScreenshotTests
    {
        private static readonly DateTime Freeze = new DateTime(2026, 12, 5, 10, 11, 12, DateTimeKind.Local);

        private static readonly Func<string, string> T = en => en;

        private sealed class FakeHost : IDeviceCommandsHost
        {
            public DeviceScreenFreeze Freeze = new DeviceScreenFreeze(CaptureStart.GrabFailed, null, AppCommandsDeviceScreenshotTests.Freeze);
            public string FilesFolder { get; set; } = @"C:\device";
            public ScreenshotSaver ScreenshotSaver { get; set; }

            public FakeHost(ScreenshotSaverCommandTests.CommandFs fs)
                => ScreenshotSaver = new ScreenshotSaver(fs, () => null, () => null, TimeSpan.FromSeconds(5));

            public DeviceScreenFreeze FreezeScreen() => Freeze;

            // The members the other device verbs ride; this family touches none of them.
            public void ShowDeviceBalloon(string title, string text, bool sound) => throw new InvalidOperationException();
            public void StartDeviceRinger(int seconds) => throw new InvalidOperationException();
            public void StopDeviceRinger() => throw new InvalidOperationException();
            public bool DeviceRinging => throw new InvalidOperationException();
            public IKeepAwakeCommandsHost? KeepHost;
            public IKeepAwakeCommandsHost KeepAwake => KeepHost ?? throw new InvalidOperationException();
            public RemotePowerWait? BeginPowerWait() => throw new InvalidOperationException();
            public bool CancelStandingPowerWait() => throw new InvalidOperationException();
        }

        private sealed class UnsavedKeepAwake : IKeepAwakeCommandsHost
        {
            public bool SetKeepAwakeSwitches(bool? system, bool? screen) => false;
            public DateTime BeginKeepAwakeSession(bool? system, bool? screen, int minutes) => throw new InvalidOperationException();
        }

        [Fact]
        public void ADeviceKeepAwakeThatWasNotSavedIsNeverAnsweredDone()
        {
            var host = new FakeHost(new ScreenshotSaverCommandTests.CommandFs()) { KeepHost = new UnsavedKeepAwake() };
            AppCommandLineResult parsed = AppCommandLine.Parse(new[] { "device", "keep-awake", "--enabled", "true" });

            AppCommandResponse answer = AppCommandsDevice.SetDeviceKeepAwake(parsed.Invocation!, host, T);

            Assert.Equal(AppCommandReasons.StoreFailed, answer.Reason);
            Assert.Equal(AppCommandExit.Failed, answer.ExitCode);
        }

        private static AppCommandResponse Run(FakeHost host)
        {
            Task<AppCommandResponse> task = AppCommandsDevice.Screenshot(host, T);
            Assert.True(task.Wait(TimeSpan.FromSeconds(10)), "the verb did not answer in time");
            return task.Result;
        }

        [Fact]
        public void ACaptureAlreadyUnderWayAnswersBusyAndNothingIsWritten()
        {
            var fs = new ScreenshotSaverCommandTests.CommandFs();
            var host = new FakeHost(fs) { Freeze = new DeviceScreenFreeze(CaptureStart.Busy, null, Freeze) };

            AppCommandResponse answer = Run(host);

            Assert.Equal("busy", answer.Status);
            Assert.Empty(fs.Files);
        }

        [Fact]
        public void AScreenThatDoesNotAnswerFailsAndNothingIsWritten()
        {
            var fs = new ScreenshotSaverCommandTests.CommandFs();
            var host = new FakeHost(fs) { Freeze = new DeviceScreenFreeze(CaptureStart.GrabFailed, null, Freeze) };

            AppCommandResponse answer = Run(host);

            Assert.Equal("failed", answer.Status);
            Assert.Equal(AppCommandReasons.CaptureFailed, answer.Reason);
            Assert.Equal(AppCommandExit.Failed, answer.ExitCode);
            Assert.Empty(fs.Files);
        }

        [Fact]
        public void ASavedCaptureAnswersThePathAloneAndThePngCarriesTheFreeze()
        {
            var fs = new ScreenshotSaverCommandTests.CommandFs();
            using var frame = new Bitmap(4, 3);
            var host = new FakeHost(fs) { Freeze = new DeviceScreenFreeze(CaptureStart.Started, frame, Freeze) };

            AppCommandResponse answer = Run(host);

            Assert.Equal("done", answer.Status);
            string path = Path.Combine(@"C:\device", "screenshot_261205_101112.png");
            // Rule 26: data holds the path and nothing else - the image never travels in it.
            Assert.NotNull(answer.Data);
            Assert.Single(answer.Data!);
            Assert.Equal("path", answer.Data!.Keys.First());
            Assert.Equal(path, answer.Data["path"]);
            byte[]? file = fs.Read(path);
            Assert.NotNull(file);
            Assert.Equal(Freeze, ScreenshotSaverCommandTests.TimeChunk(file!));
            Assert.False(fs.AnyTemp());
        }

        [Fact]
        public void ASaveThatDoesNotLandFailsAndLeavesNoTemporaryFile()
        {
            var fs = new ScreenshotSaverCommandTests.CommandFs { WriteFailure = new IOException("no room") };
            using var frame = new Bitmap(4, 3);
            var host = new FakeHost(fs) { Freeze = new DeviceScreenFreeze(CaptureStart.Started, frame, Freeze) };

            AppCommandResponse answer = Run(host);

            Assert.Equal("failed", answer.Status);
            Assert.Equal(AppCommandExit.Failed, answer.ExitCode);
            Assert.False(fs.AnyTemp());
        }
    }
}
