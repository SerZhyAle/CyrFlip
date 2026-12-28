using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Sza.ClipboardGuard;
using Xunit;

namespace Sza.ClipboardGuard.Tests
{
    /// <summary>
    /// The sessions of one process against each other (CYRFLP-0626). The native calls, the clock and the sleep are
    /// injected; the threads are real, because a session belongs to the thread that opened it.
    /// </summary>
    public sealed class ClipboardSessionGateTests
    {
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

        /// <summary>The clipboard as Windows keeps it: the last thread that opened it has it, only that one closes it.</summary>
        private sealed class Rig
        {
            private int _nativeOwner;
            private long _now;
            public readonly List<int> Sleeps = new List<int>();
            public readonly ClipboardSessionGate Gate;
            public int NativeOpens;
            public int NativeCloses;
            public int ForeignCloses;
            public bool OtherProgramHolds;
            /// <summary>0 = an exact sleep; otherwise a sleep ends on the first timer tick after its time.</summary>
            public int TickMs;
            public long Now => Interlocked.Read(ref _now);

            public Rig()
            {
                Gate = new ClipboardSessionGate(
                    () =>
                    {
                        if (OtherProgramHolds) return false;
                        NativeOpens++;
                        _nativeOwner = Environment.CurrentManagedThreadId;
                        return true;
                    },
                    () =>
                    {
                        NativeCloses++;
                        if (_nativeOwner != Environment.CurrentManagedThreadId) ForeignCloses++;
                        _nativeOwner = 0;
                    },
                    () => Interlocked.Read(ref _now),
                    ms =>
                    {
                        Sleeps.Add(ms);
                        long due = Now + ms;
                        Interlocked.Exchange(ref _now, TickMs == 0 ? due : (due / TickMs + 1) * TickMs);
                    },
                    Win32Clipboard.OpenRetryCount,
                    Win32Clipboard.OpenRetryDelayMs,
                    Win32Clipboard.StuckReadMs);
            }

            public bool IsOpen => _nativeOwner != 0;
            public bool OpenHere => _nativeOwner == Environment.CurrentManagedThreadId;
            public void Advance(int ms) => Interlocked.Add(ref _now, ms);
        }

        /// <summary>A thread that opens a session, optionally enters a render, and stays there until released.</summary>
        private sealed class Holder : IDisposable
        {
            private readonly ManualResetEventSlim _inside = new ManualResetEventSlim();
            private readonly ManualResetEventSlim _release = new ManualResetEventSlim();
            private readonly Thread _thread;
            public bool RenderKept;
            public bool LostAfterRender;
            public bool NextRenderAllowed;

            public Holder(ClipboardSessionGate gate, bool rendering)
            {
                _thread = new Thread(() =>
                {
                    gate.Open();
                    if (rendering) gate.BeginRender();
                    _inside.Set();
                    _release.Wait(Limit);
                    if (rendering)
                    {
                        RenderKept = gate.EndRender();
                        LostAfterRender = gate.IsLost;
                        NextRenderAllowed = gate.BeginRender();
                        gate.EndRender();
                    }
                    gate.Close();
                }) { IsBackground = true };
                _thread.Start();
                Assert.True(_inside.Wait(Limit));
            }

            public void Finish()
            {
                _release.Set();
                Assert.True(_thread.Join(Limit));
            }

            public void Dispose() => _release.Set();
        }

        [Fact]
        public void Public_wait_for_another_session_is_the_open_budget()
        {
            Assert.Equal(180, Win32Clipboard.SessionWaitMs);
            Assert.Equal(5000, Win32Clipboard.StuckReadMs);
        }

        [Fact]
        public void Second_call_gives_up_within_one_open_budget()
        {
            var rig = new Rig();
            using var holder = new Holder(rig.Gate, rendering: false);

            Assert.False(rig.Gate.Open());

            Assert.Equal(Enumerable.Repeat(15, 11), rig.Sleeps);
            Assert.Equal(1, rig.NativeOpens);
            holder.Finish();
            Assert.Equal(0, rig.ForeignCloses);
        }

        [Fact]
        public void A_coarse_system_timer_does_not_stretch_the_budget()
        {
            var rig = new Rig { OtherProgramHolds = true, TickMs = 16 };

            Assert.False(rig.Gate.Open());

            Assert.Equal(11, rig.Sleeps.Count);
            Assert.InRange(rig.Now, 165, 192);
        }

        [Fact]
        public void Another_program_holding_the_clipboard_costs_the_same_budget()
        {
            var rig = new Rig { OtherProgramHolds = true };
            Assert.False(rig.Gate.Open());
            Assert.Equal(11, rig.Sleeps.Count);

            rig.OtherProgramHolds = false;
            Assert.True(rig.Gate.Open());
            rig.Gate.Close();
        }

        [Fact]
        public void Call_during_a_read_stuck_past_the_bound_gets_the_clipboard_at_once()
        {
            var rig = new Rig();
            using var stuck = new Holder(rig.Gate, rendering: true);
            rig.Advance(Win32Clipboard.StuckReadMs);

            Assert.True(rig.Gate.Open());
            Assert.Empty(rig.Sleeps);
            Assert.False(rig.Gate.IsLost);

            // The owner answers late, while the second session is still open.
            stuck.Finish();
            Assert.False(stuck.RenderKept);
            Assert.True(stuck.LostAfterRender);
            Assert.False(stuck.NextRenderAllowed);
            Assert.True(rig.OpenHere);
            Assert.Equal(0, rig.NativeCloses);

            rig.Gate.Close();
            Assert.False(rig.IsOpen);
            Assert.Equal(1, rig.NativeCloses);
            Assert.Equal(0, rig.ForeignCloses);
        }

        [Fact]
        public void Stuck_read_that_ends_after_the_second_session_closes_nothing()
        {
            var rig = new Rig();
            using var stuck = new Holder(rig.Gate, rendering: true);
            rig.Advance(Win32Clipboard.StuckReadMs);
            Assert.True(rig.Gate.Open());
            rig.Gate.Close();

            stuck.Finish();

            Assert.Equal(1, rig.NativeCloses);
            Assert.True(rig.Gate.Open());
            rig.Gate.Close();
        }

        [Fact]
        public void Read_inside_the_bound_keeps_the_clipboard()
        {
            var rig = new Rig();
            using var reader = new Holder(rig.Gate, rendering: true);
            rig.Advance(Win32Clipboard.StuckReadMs - Win32Clipboard.SessionWaitMs);

            Assert.False(rig.Gate.Open());
            Assert.True(rig.Now < Win32Clipboard.StuckReadMs);

            reader.Finish();
            Assert.True(reader.RenderKept);
            Assert.False(reader.LostAfterRender);
            Assert.Equal(1, rig.NativeCloses);
        }

        [Fact]
        public void Read_that_passes_the_bound_during_the_wait_gives_the_clipboard_up()
        {
            var rig = new Rig();
            using var stuck = new Holder(rig.Gate, rendering: true);
            rig.Advance(Win32Clipboard.StuckReadMs - 20);

            Assert.True(rig.Gate.Open());
            Assert.Equal(2, rig.Sleeps.Count);

            stuck.Finish();
            Assert.False(stuck.RenderKept);
            rig.Gate.Close();
            Assert.Equal(1, rig.NativeCloses);
        }

        [Fact]
        public void Long_session_outside_a_render_is_never_taken()
        {
            var rig = new Rig();
            using var writer = new Holder(rig.Gate, rendering: false);
            rig.Advance(10 * Win32Clipboard.StuckReadMs);

            Assert.False(rig.Gate.Open());

            writer.Finish();
            Assert.Equal(1, rig.NativeOpens);
            Assert.Equal(0, rig.ForeignCloses);
        }

        [Fact]
        public void Second_stuck_read_can_be_taken_in_its_turn()
        {
            var rig = new Rig();
            using var first = new Holder(rig.Gate, rendering: true);
            rig.Advance(Win32Clipboard.StuckReadMs);
            using var second = new Holder(rig.Gate, rendering: true);
            Assert.False(rig.Gate.Open());
            rig.Advance(Win32Clipboard.StuckReadMs);

            Assert.True(rig.Gate.Open());
            first.Finish();
            second.Finish();
            Assert.True(rig.OpenHere);
            rig.Gate.Close();
            Assert.Equal(1, rig.NativeCloses);
        }

        [Fact]
        public void Nested_open_joins_the_session_and_only_the_outer_close_closes()
        {
            var rig = new Rig();
            Assert.True(rig.Gate.Open());
            Assert.True(rig.Gate.Open());
            Assert.Equal(1, rig.NativeOpens);

            rig.Gate.Close();
            Assert.True(rig.IsOpen);
            rig.Gate.Close();
            Assert.False(rig.IsOpen);
            rig.Gate.Close(); // without a session: nothing to end
            Assert.Equal(1, rig.NativeCloses);
        }

        [Fact]
        public void Overlapping_threads_never_share_or_close_a_foreign_session()
        {
            int native = 0, foreign = 0, inside = 0, overlaps = 0;
            var gate = new ClipboardSessionGate(
                () => { native = Environment.CurrentManagedThreadId; return true; },
                () => { if (native != Environment.CurrentManagedThreadId) Interlocked.Increment(ref foreign); native = 0; },
                () => 0L, _ => Thread.Yield(), attempts: 100000, delayMs: 0, stuckAfterMs: 5000);

            int completed = 0;
            Thread[] threads = Enumerable.Range(0, 4).Select(_ => new Thread(() =>
            {
                for (int i = 0; i < 200; i++)
                {
                    if (!gate.Open()) continue;
                    if (Interlocked.Increment(ref inside) != 1) Interlocked.Increment(ref overlaps);
                    gate.BeginRender();
                    gate.EndRender();
                    Interlocked.Decrement(ref inside);
                    gate.Close();
                    Interlocked.Increment(ref completed);
                }
            }) { IsBackground = true }).ToArray();
            foreach (Thread t in threads) t.Start();
            foreach (Thread t in threads) Assert.True(t.Join(Limit));

            Assert.Equal(800, completed);
            Assert.Equal(0, overlaps);
            Assert.Equal(0, foreign);
        }

        [Fact]
        public void Backup_whose_session_was_taken_is_unreadable()
        {
            var clip = new LosingClipboard();
            clip.Inner.With(ClipboardFormats.CfDib, new byte[] { 1, 2, 3 });

            ClipboardBackup kept = ClipboardBackupEngine.Capture(clip, FakeClipboard.TestFormats);
            Assert.False(kept.Unreadable);

            clip.SessionLost = true;
            ClipboardBackup lost = ClipboardBackupEngine.Capture(clip, FakeClipboard.TestFormats);
            Assert.True(lost.Unreadable);
            Assert.False(lost.Restorable);
            Assert.Equal(ClipboardFailureReason.OwnerDidNotRender, lost.FailureReason);
        }

        private sealed class LosingClipboard : IClipboardReader, IClipboardSessionState
        {
            public readonly FakeClipboard Inner = new FakeClipboard();
            public bool SessionLost { get; set; }
            public bool Open() => Inner.Open();
            public void Close() => Inner.Close();
            public uint Sequence() => Inner.Sequence();
            public int CountFormats() => Inner.CountFormats();
            public bool IsAvailable(uint format) => Inner.IsAvailable(format);
            public ClipboardReadStatus Read(uint format, int maxBytes, out byte[]? data) => Inner.Read(format, maxBytes, out data);
        }
    }
}
