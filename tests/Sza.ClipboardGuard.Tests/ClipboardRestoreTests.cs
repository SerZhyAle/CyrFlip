using System;
using System.Collections.Generic;
using Sza.ClipboardGuard;
using Xunit;

namespace Sza.ClipboardGuard.Tests
{
    public sealed class ClipboardRestoreTests
    {
        private static readonly ClipboardFormatIds Ids = FakeClipboard.TestFormats;

        [Theory]
        [InlineData(100u, 100u, null, true, RestoreAction.Unchanged)]
        [InlineData(100u, 100u, null, false, RestoreAction.Unchanged)]
        [InlineData(100u, 100u, true, true, RestoreAction.Unchanged)]
        [InlineData(100u, 100u, true, false, RestoreAction.Unchanged)]
        [InlineData(100u, 100u, false, true, RestoreAction.Unchanged)]
        [InlineData(100u, 100u, false, false, RestoreAction.Unchanged)]
        [InlineData(100u, 101u, null, true, RestoreAction.Restore)]
        [InlineData(100u, 101u, null, false, RestoreAction.NothingToRestore)]
        [InlineData(100u, 101u, true, true, RestoreAction.Restore)]
        [InlineData(100u, 101u, true, false, RestoreAction.NothingToRestore)]
        [InlineData(100u, 101u, false, true, RestoreAction.TakenOver)]
        [InlineData(100u, 101u, false, false, RestoreAction.TakenOver)]
        public void Plan_matches_all_12_restore_decision_cases(
            uint backupSeq,
            uint currentSeq,
            bool? stillOurs,
            bool restorable,
            RestoreAction expected)
        {
            Assert.Equal(expected, ClipboardRestore.Plan(backupSeq, restorable, currentSeq, stillOurs));
        }

        [Fact]
        public void Restore_skips_opening_when_sequence_is_unchanged()
        {
            var clip = new FakeClipboard { SequenceNumber = 100 }.With(ClipboardFormats.CfUnicodeText, Win32Clipboard.UnicodeBytes("x"));
            ClipboardBackup backup = ClipboardBackupEngine.Capture(clip, Ids);
            int opensBefore = clip.Opens;

            ClipboardRestoreResult res = ClipboardBackupEngine.RestoreDetailed(clip, backup);

            Assert.Equal(RestoreAction.Unchanged, res.Action);
            Assert.False(res.Opened);
            Assert.False(res.Written);
            Assert.Equal(opensBefore, clip.Opens);
            Assert.Equal(0, clip.Empties);
        }

        [Fact]
        public void Restore_writes_all_formats_in_one_open_and_one_empty_pass()
        {
            var clip = new FakeClipboard { SequenceNumber = 10 }
                .With(ClipboardFormats.CfUnicodeText, Win32Clipboard.UnicodeBytes("keep"))
                .With(ClipboardFormats.CfDib, new byte[] { 1, 2, 3 })
                .With(Ids.CanIncludeInHistory, BitConverter.GetBytes(0u));
            ClipboardBackup backup = ClipboardBackupEngine.Capture(clip, Ids);

            // Simulate a paste replacing the clipboard.
            clip.SequenceNumber = 15;
            clip.With(ClipboardFormats.CfUnicodeText, Win32Clipboard.UnicodeBytes("pasted"));

            ClipboardRestoreResult res = ClipboardBackupEngine.RestoreDetailed(clip, backup, stillOurs: seq => seq == 15);

            Assert.Equal(RestoreAction.Restore, res.Action);
            Assert.True(res.Opened);
            Assert.True(res.Written);
            Assert.Equal(1, clip.Empties);
            Assert.Equal(3, clip.WrittenPayloads.Count);
            Assert.Equal(Win32Clipboard.UnicodeBytes("keep"), clip.GetWritten(ClipboardFormats.CfUnicodeText));
            Assert.Equal(new byte[] { 1, 2, 3 }, clip.GetWritten(ClipboardFormats.CfDib));
            Assert.Equal(BitConverter.GetBytes(0u), clip.GetWritten(Ids.CanIncludeInHistory));
            Assert.False(clip.IsOpen);
        }

        [Fact]
        public void Restore_empties_clipboard_when_backup_was_empty()
        {
            var clip = new FakeClipboard { SequenceNumber = 50 };
            ClipboardBackup backup = ClipboardBackupEngine.Capture(clip, Ids);
            clip.SequenceNumber = 55;
            clip.With(ClipboardFormats.CfUnicodeText, Win32Clipboard.UnicodeBytes("temp"));

            ClipboardRestoreResult res = ClipboardBackupEngine.RestoreDetailed(clip, backup, stillOurs: seq => seq == 55);

            Assert.Equal(RestoreAction.Restore, res.Action);
            Assert.True(res.Written);
            Assert.Equal(1, clip.Empties);
            Assert.Empty(clip.WrittenPayloads);
            Assert.Equal(0, clip.CountFormats());
        }

        [Fact]
        public void Restore_does_not_overwrite_taken_over_clipboard()
        {
            var clip = new FakeClipboard { SequenceNumber = 20 }
                .With(ClipboardFormats.CfUnicodeText, Win32Clipboard.UnicodeBytes("old"));
            ClipboardBackup backup = ClipboardBackupEngine.Capture(clip, Ids);
            clip.SequenceNumber = 25;

            ClipboardRestoreResult res = ClipboardBackupEngine.RestoreDetailed(clip, backup, stillOurs: _ => false);

            Assert.Equal(RestoreAction.TakenOver, res.Action);
            Assert.True(res.Opened);
            Assert.False(res.Written);
            Assert.Equal(0, clip.Empties);
            Assert.Empty(clip.WrittenPayloads);
        }

        [Fact]
        public void Restore_reports_busy_when_locked()
        {
            var clip = new FakeClipboard { SequenceNumber = 20 }
                .With(ClipboardFormats.CfUnicodeText, Win32Clipboard.UnicodeBytes("old"));
            ClipboardBackup backup = ClipboardBackupEngine.Capture(clip, Ids);
            clip.SequenceNumber = 25;
            clip.Locked = true;

            ClipboardRestoreResult res = ClipboardBackupEngine.RestoreDetailed(clip, backup);

            Assert.False(res.Opened);
            Assert.False(res.Written);
            Assert.Equal(ClipboardFailureReason.ClipboardBusy, res.FailureReason);
        }

        [Fact]
        public void Restore_closes_clipboard_even_when_sequence_throws_inside_open()
        {
            var clip = new FakeClipboard { SequenceNumber = 1 }
                .With(ClipboardFormats.CfUnicodeText, Win32Clipboard.UnicodeBytes("old"));
            ClipboardBackup backup = ClipboardBackupEngine.Capture(clip, Ids);
            clip.SequenceNumber = 2;
            clip.ThrowOnSequence = true;

            Assert.Throws<InvalidOperationException>(() => ClipboardBackupEngine.RestoreDetailed(clip, backup));
            Assert.False(clip.IsOpen);
            Assert.Equal(clip.Opens, clip.Closes);
        }

        [Theory]
        [InlineData(false, PasteTiming.KeystrokeSettleMs, PasteTiming.LocalCapMs, PasteTiming.LocalCapturePollMs)]
        [InlineData(true, PasteTiming.RemoteSettleMs, PasteTiming.RemoteCapMs, PasteTiming.RemoteCapturePollMs)]
        public void PasteTiming_matches_contract(bool remote, int settle, int cap, int poll)
        {
            Assert.Equal(settle, PasteTiming.Settle(remote));
            Assert.Equal(cap, PasteTiming.Cap(remote));
            Assert.Equal(poll, PasteTiming.CapturePoll(remote));
        }

        private sealed class FakeClock
        {
            public long Now;
            public void Sleep(int ms) => Now += ms;
        }

        private sealed class FakeSignal : IPasteSignal
        {
            private readonly FakeClock _clock;
            private readonly long? _firesAt;
            private readonly PasteSignalState _state;

            public FakeSignal(FakeClock clock, long? firesAt, PasteSignalState state = PasteSignalState.Consumed)
            {
                _clock = clock;
                _firesAt = firesAt;
                _state = state;
            }

            public long ConsumedAtMs { get; private set; }

            public PasteSignalState Wait(int timeoutMs)
            {
                if (_firesAt.HasValue && _firesAt.Value <= _clock.Now + timeoutMs)
                {
                    if (_firesAt.Value > _clock.Now) _clock.Now = _firesAt.Value;
                    ConsumedAtMs = _firesAt.Value;
                    return _state;
                }
                _clock.Now += timeoutMs;
                return PasteSignalState.Pending;
            }
        }

        [Fact]
        public void PasteWait_handles_consumed_early_lost_timeout_and_nosignal()
        {
            var c1 = new FakeClock();
            Assert.Equal(PasteOutcome.Consumed, PasteWait.Run(new FakeSignal(c1, 50), false, 0, () => c1.Now, c1.Sleep));
            Assert.Equal(150, c1.Now);

            var c2 = new FakeClock();
            Assert.Equal(PasteOutcome.RenderedEarly, PasteWait.Run(new FakeSignal(c2, 0, PasteSignalState.RenderedEarly), true, 0, () => c2.Now, c2.Sleep));
            Assert.Equal(PasteTiming.RemoteSettleMs, c2.Now);

            var c3 = new FakeClock();
            Assert.Equal(PasteOutcome.TakenOver, PasteWait.Run(new FakeSignal(c3, 300, PasteSignalState.Lost), false, 0, () => c3.Now, c3.Sleep));
            Assert.Equal(300, c3.Now);

            var c4 = new FakeClock();
            Assert.Equal(PasteOutcome.TimedOut, PasteWait.Run(new FakeSignal(c4, null), true, 0, () => c4.Now, c4.Sleep));
            Assert.Equal(PasteTiming.RemoteCapMs, c4.Now);

            var c5 = new FakeClock();
            Assert.Equal(PasteOutcome.NoSignal, PasteWait.Run(null, false, 0, () => c5.Now, c5.Sleep));
            Assert.Equal(PasteTiming.KeystrokeSettleMs, c5.Now);
        }

        [Fact]
        public void BusyNotice_rate_limits_to_five_seconds()
        {
            Assert.True(BusyNotice.ShouldShow(long.MinValue, 0));
            Assert.False(BusyNotice.ShouldShow(1000, 1000 + BusyNotice.IntervalMs - 1));
            Assert.True(BusyNotice.ShouldShow(1000, 1000 + BusyNotice.IntervalMs));
        }
    }
}
