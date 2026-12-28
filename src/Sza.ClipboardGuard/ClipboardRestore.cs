using System;
using System.Diagnostics;

namespace Sza.ClipboardGuard
{
    /// <summary>Decision for restoring the clipboard after a borrowing operation (CLIPBOARD-GUARD 0.12 section 7 item J).</summary>
    public enum RestoreAction
    {
        /// <summary>Put the backup back (or empty the clipboard when the backup was empty).</summary>
        Restore,
        /// <summary>Sequence did not move since backup; leave the clipboard untouched.</summary>
        Unchanged,
        /// <summary>Another writer changed the clipboard after our own paste; do not overwrite it.</summary>
        TakenOver,
        /// <summary>There was nothing restorable to put back.</summary>
        NothingToRestore,
    }

    /// <summary>Pure restore decision planner (CLIPBOARD-GUARD 0.12 section 7 item J).</summary>
    public static class ClipboardRestore
    {
        /// <param name="backupSequence">Sequence number captured when the backup completed.</param>
        /// <param name="restorable">True when the backup has content or represents an empty clipboard.</param>
        /// <param name="current">Live sequence number read inside the restore's open session.</param>
        /// <param name="stillOurs">True if our paste is still on the clipboard, false if taken over, null if nothing was pasted.</param>
        public static RestoreAction Plan(uint backupSequence, bool restorable, uint current, bool? stillOurs)
        {
            if (current == backupSequence) return RestoreAction.Unchanged;
            if (stillOurs == false) return RestoreAction.TakenOver;
            if (!restorable) return RestoreAction.NothingToRestore;
            return RestoreAction.Restore;
        }
    }

    /// <summary>Standard paste and capture timing constants (CLIPBOARD-GUARD 0.12 section 7 items E and G).</summary>
    public static class PasteTiming
    {
        public const int KeystrokeSettleMs = 140;
        public const int RemoteSettleMs = 1500;
        public const int GraceMs = 100;
        public const int LocalCapMs = 2000;
        public const int RemoteCapMs = 5000;
        public const int LocalCapturePollMs = 480;
        public const int RemoteCapturePollMs = 1500;

        public static int Settle(bool remote) => remote ? RemoteSettleMs : KeystrokeSettleMs;
        public static int Cap(bool remote) => remote ? RemoteCapMs : LocalCapMs;
        public static int CapturePoll(bool remote) => remote ? RemoteCapturePollMs : LocalCapturePollMs;
    }

    /// <summary>State of a delayed-rendered paste signal.</summary>
    public enum PasteSignalState
    {
        Pending,
        Consumed,
        RenderedEarly,
        Lost,
    }

    /// <summary>Observable completion signal for a delayed-rendered paste.</summary>
    public interface IPasteSignal
    {
        PasteSignalState Wait(int timeoutMs);
        long ConsumedAtMs { get; }
    }

    /// <summary>Result of waiting for a target application to consume a paste.</summary>
    public enum PasteOutcome
    {
        Consumed,
        RenderedEarly,
        TakenOver,
        TimedOut,
        NoSignal,
    }

    /// <summary>Paste wait state machine with injectable clock and sleep for deterministic testing.</summary>
    public static class PasteWait
    {
        public static long NowMs() => Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;

        public static PasteOutcome Run(IPasteSignal? signal, bool remote, long sentAtMs, Func<long> clock, Action<int> sleep)
        {
            if (clock == null) throw new ArgumentNullException(nameof(clock));
            if (sleep == null) throw new ArgumentNullException(nameof(sleep));

            if (signal == null)
            {
                SleepUntil(sentAtMs + PasteTiming.Settle(remote), clock, sleep);
                return PasteOutcome.NoSignal;
            }

            int remaining = (int)Math.Max(0, sentAtMs + PasteTiming.Cap(remote) - clock());
            switch (signal.Wait(remaining))
            {
                case PasteSignalState.Consumed:
                    SleepUntil(signal.ConsumedAtMs + PasteTiming.GraceMs, clock, sleep);
                    return PasteOutcome.Consumed;
                case PasteSignalState.RenderedEarly:
                    SleepUntil(sentAtMs + PasteTiming.Settle(remote), clock, sleep);
                    return PasteOutcome.RenderedEarly;
                case PasteSignalState.Lost:
                    return PasteOutcome.TakenOver;
                default:
                    return PasteOutcome.TimedOut;
            }
        }

        private static void SleepUntil(long deadline, Func<long> clock, Action<int> sleep)
        {
            long left = deadline - clock();
            if (left > 0) sleep((int)left);
        }
    }

    /// <summary>Rate limiter for "another clipboard operation is running" notices.</summary>
    public static class BusyNotice
    {
        public const int IntervalMs = 5000;

        public static bool ShouldShow(long lastShownMs, long nowMs)
            => lastShownMs == long.MinValue || nowMs - lastShownMs >= IntervalMs;
    }
}
