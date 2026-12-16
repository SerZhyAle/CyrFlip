using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CyrFlip.Modern.Ui;
using Sza.UiKit.Model;
using Xunit;

namespace CyrFlip.Modern.Tests
{
    public sealed class TimedKeepAwakeUiTests
    {
        [Theory]
        [InlineData("1", true, 1)]
        [InlineData("30", true, 30)]
        [InlineData(" 60 ", true, 60)]
        [InlineData("480", true, 480)]
        [InlineData("0", false, 0)]
        [InlineData("-10", false, 0)]
        [InlineData("481", false, 0)]
        [InlineData("", false, 0)]
        [InlineData("abc", false, 0)]
        public void TryParseTimerMinutes_ValidatesRange(string input, bool expectedValid, int expectedMinutes)
        {
            bool ok = KeepAwake.TryParseTimerMinutes(input, out int parsed);
            Assert.Equal(expectedValid, ok);
            Assert.Equal(expectedMinutes, parsed);
        }

        [Fact]
        public void RemainingMinutes_RoundsUpAndReturnsZeroWhenExpired()
        {
            var now = new DateTime(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);
            Assert.Equal(0, KeepAwake.RemainingMinutes(null, now));
            Assert.Equal(0, KeepAwake.RemainingMinutes(now, now));
            Assert.Equal(0, KeepAwake.RemainingMinutes(now.AddSeconds(-1), now));
            Assert.Equal(1, KeepAwake.RemainingMinutes(now.AddSeconds(10), now));
            Assert.Equal(42, KeepAwake.RemainingMinutes(now.AddMinutes(41).AddSeconds(30), now));
            Assert.Equal(60, KeepAwake.RemainingMinutes(now.AddMinutes(60), now));
        }

        [Fact]
        public async Task TrayMenuBuilder_TimedSubmenuAndActiveControls()
        {
            var started = new List<int>();
            bool customOpened = false;
            bool stopped = false;

            var snap = new TrayMenuSnapshot
            {
                KeepAwakeText = "Keep the computer awake",
                KeepScreenText = "Keep the screen on (like video)",
                KeepAwakeTimedTitle = "Keep awake for...",
                KeepAwake30MinText = "30 minutes",
                KeepAwake1HourText = "1 hour",
                KeepAwake2HoursText = "2 hours",
                KeepAwakeCustomText = "Custom...",
                KeepAwakeTimerActive = false,
            };
            var actions = new TrayMenuActions
            {
                StartKeepAwakeTimer = m => started.Add(m),
                ShowKeepAwakeCustomDialog = () => customOpened = true,
                StopKeepAwakeTimer = () => stopped = true,
            };

            IReadOnlyList<KitCommand> idleMenu = TrayMenuBuilder.BuildCommands(snap, actions);
            KitCommand timed = Assert.Single(idleMenu, c => c.Id == "tray.keepawake.timed");
            Assert.DoesNotContain(idleMenu, c => c.Id == "tray.keepawake.status");
            Assert.DoesNotContain(idleMenu, c => c.Id == "tray.keepawake.stop");

            Assert.NotNull(timed.Submenu);
            KitCommand[] sub = timed.Submenu!();
            Assert.Equal(
                new[] { "tray.keepawake.timed.30m", "tray.keepawake.timed.1h", "tray.keepawake.timed.2h", "tray.keepawake.timed.custom" },
                sub.Select(c => c.Id).ToArray());

            var ctx = new CommandContext(null!, null!, null!);
            await sub[0].Run(ctx);
            await sub[1].Run(ctx);
            await sub[2].Run(ctx);
            await sub[3].Run(ctx);
            Assert.Equal(new[] { 30, 60, 120 }, started);
            Assert.True(customOpened);

            snap.KeepAwakeTimerActive = true;
            snap.KeepAwakeTimerStatusText = "Awake for 42 min left";
            snap.KeepAwakeStopTimerText = "Stop timer";

            IReadOnlyList<KitCommand> activeMenu = TrayMenuBuilder.BuildCommands(snap, actions);
            KitCommand status = Assert.Single(activeMenu, c => c.Id == "tray.keepawake.status");
            Assert.Equal("Awake for 42 min left", status.Caption);
            Assert.NotNull(status.CanRun);
            Assert.False(status.CanRun!(ctx));

            KitCommand stop = Assert.Single(activeMenu, c => c.Id == "tray.keepawake.stop");
            await stop.Run(ctx);
            Assert.True(stopped);
        }
    }
}
