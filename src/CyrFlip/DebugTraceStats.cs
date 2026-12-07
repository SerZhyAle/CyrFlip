using System;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading;

namespace CyrFlip
{
    internal static class DebugTraceTiming
    {
        private static readonly double TicksToMsFactor = 1000.0 / Stopwatch.Frequency;

        internal static double TicksToMs(long ticks) => ticks * TicksToMsFactor;

        internal static void UpdateMax(ref long target, long value)
        {
            long current = Volatile.Read(ref target);
            while (value > current)
            {
                long prev = Interlocked.CompareExchange(ref target, value, current);
                if (prev == current) return;
                current = prev;
            }
        }
    }

    internal readonly struct HookStatsSnapshot
    {
        public readonly long Count;
        public readonly long Secondary;
        public readonly long Buttons;
        public readonly long Swallowed;
        public readonly double WorkMaxMs;
        public readonly double NextMaxMs;
        public readonly long WorkGe1Ms;
        public readonly long WorkGe5Ms;
        public readonly long WorkGe20Ms;
        public readonly long NextGe10Ms;

        public HookStatsSnapshot(long count, long secondary, long buttons, long swallowed,
            double workMaxMs, double nextMaxMs, long workGe1Ms, long workGe5Ms, long workGe20Ms, long nextGe10Ms)
        {
            Count = count;
            Secondary = secondary;
            Buttons = buttons;
            Swallowed = swallowed;
            WorkMaxMs = workMaxMs;
            NextMaxMs = nextMaxMs;
            WorkGe1Ms = workGe1Ms;
            WorkGe5Ms = workGe5Ms;
            WorkGe20Ms = workGe20Ms;
            NextGe10Ms = nextGe10Ms;
        }
    }

    /// <summary>
    /// Lock-free hook duration and bucket accumulator; hot path performs zero allocations.
    /// </summary>
    internal sealed class HookDurationStats
    {
        private static readonly long Ticks1Ms = Stopwatch.Frequency / 1000;
        private static readonly long Ticks5Ms = (Stopwatch.Frequency * 5) / 1000;
        private static readonly long Ticks10Ms = (Stopwatch.Frequency * 10) / 1000;
        private static readonly long Ticks20Ms = (Stopwatch.Frequency * 20) / 1000;

        private long _count;
        private long _secondary;
        private long _buttons;
        private long _swallowed;
        private long _workMaxTicks;
        private long _nextMaxTicks;
        private long _workGe1Ms;
        private long _workGe5Ms;
        private long _workGe20Ms;
        private long _nextGe10Ms;

        public void Record(long workTicks, long nextTicks, bool secondary, bool isButton, bool swallowed)
        {
            Interlocked.Increment(ref _count);
            if (secondary) Interlocked.Increment(ref _secondary);
            if (isButton) Interlocked.Increment(ref _buttons);
            if (swallowed) Interlocked.Increment(ref _swallowed);

            DebugTraceTiming.UpdateMax(ref _workMaxTicks, workTicks);
            DebugTraceTiming.UpdateMax(ref _nextMaxTicks, nextTicks);

            if (workTicks >= Ticks1Ms) Interlocked.Increment(ref _workGe1Ms);
            if (workTicks >= Ticks5Ms) Interlocked.Increment(ref _workGe5Ms);
            if (workTicks >= Ticks20Ms) Interlocked.Increment(ref _workGe20Ms);
            if (nextTicks >= Ticks10Ms) Interlocked.Increment(ref _nextGe10Ms);
        }

        public HookStatsSnapshot Drain()
        {
            long count = Interlocked.Exchange(ref _count, 0);
            long secondary = Interlocked.Exchange(ref _secondary, 0);
            long buttons = Interlocked.Exchange(ref _buttons, 0);
            long swallowed = Interlocked.Exchange(ref _swallowed, 0);
            long workMax = Interlocked.Exchange(ref _workMaxTicks, 0);
            long nextMax = Interlocked.Exchange(ref _nextMaxTicks, 0);
            long workGe1 = Interlocked.Exchange(ref _workGe1Ms, 0);
            long workGe5 = Interlocked.Exchange(ref _workGe5Ms, 0);
            long workGe20 = Interlocked.Exchange(ref _workGe20Ms, 0);
            long nextGe10 = Interlocked.Exchange(ref _nextGe10Ms, 0);

            return new HookStatsSnapshot(
                count,
                secondary,
                buttons,
                swallowed,
                DebugTraceTiming.TicksToMs(workMax),
                DebugTraceTiming.TicksToMs(nextMax),
                workGe1,
                workGe5,
                workGe20,
                nextGe10);
        }

        public string Summarize(string kind, string secondaryName)
        {
            HookStatsSnapshot s = Drain();
            if (s.Count == 0) return string.Empty;

            return string.Format(
                CultureInfo.InvariantCulture,
                "hook-{0} count={1} {2}={3} btn={4} swallowed={5} workMaxMs={6:F2} nextMaxMs={7:F2} work>=1ms={8} work>=5ms={9} work>=20ms={10} next>=10ms={11}",
                kind, s.Count, secondaryName, s.Secondary, s.Buttons, s.Swallowed,
                s.WorkMaxMs, s.NextMaxMs, s.WorkGe1Ms, s.WorkGe5Ms, s.WorkGe20Ms, s.NextGe10Ms);
        }
    }

    /// <summary>
    /// Lock-free per-source accumulator for caret lookup timings across 6 fixed slots.
    /// </summary>
    internal sealed class CaretQueryStats
    {
        public const int SlotWin32 = 0;
        public const int SlotUiaCom = 1;
        public const int SlotIa2 = 2;
        public const int SlotUiaManaged = 3;
        public const int SlotHung = 4;
        public const int SlotYield = 5;
        public const int SlotCount = 6;

        private static readonly string[] SlotNames = { "win32", "uia-com", "ia2", "uia-managed", "hung", "yield" };

        private readonly long[] _counts = new long[SlotCount];
        private readonly long[] _hits = new long[SlotCount];
        private readonly long[] _totalTicks = new long[SlotCount];
        private readonly long[] _maxTicks = new long[SlotCount];

        public void Record(int slot, bool hit, long elapsedTicks)
        {
            if (slot < 0 || slot >= SlotCount) return;
            Interlocked.Increment(ref _counts[slot]);
            if (hit) Interlocked.Increment(ref _hits[slot]);
            Interlocked.Add(ref _totalTicks[slot], elapsedTicks);
            DebugTraceTiming.UpdateMax(ref _maxTicks[slot], elapsedTicks);
        }

        public string DrainAndFormat()
        {
            var sb = new StringBuilder();
            for (int i = 0; i < SlotCount; i++)
            {
                long count = Interlocked.Exchange(ref _counts[i], 0);
                long hits = Interlocked.Exchange(ref _hits[i], 0);
                long totalTicks = Interlocked.Exchange(ref _totalTicks[i], 0);
                long maxTicks = Interlocked.Exchange(ref _maxTicks[i], 0);
                if (count == 0) continue;

                if (sb.Length == 0) sb.Append("caret-stats");
                double avgMs = DebugTraceTiming.TicksToMs(totalTicks) / count;
                double maxMs = DebugTraceTiming.TicksToMs(maxTicks);
                sb.Append(' ')
                  .Append(SlotNames[i])
                  .Append('=')
                  .Append(count.ToString(CultureInfo.InvariantCulture))
                  .Append('/')
                  .Append(hits.ToString(CultureInfo.InvariantCulture))
                  .Append("(avg=")
                  .Append(avgMs.ToString("F2", CultureInfo.InvariantCulture))
                  .Append("ms,max=")
                  .Append(maxMs.ToString("F2", CultureInfo.InvariantCulture))
                  .Append("ms)");
            }
            return sb.ToString();
        }
    }

    /// <summary>
    /// Lock-free accumulator for CursorIndicator.Poll iterations.
    /// </summary>
    internal sealed class LayoutPollStats
    {
        private static readonly long Ticks5Ms = (Stopwatch.Frequency * 5) / 1000;

        private long _count;
        private long _changes;
        private long _maxTicks;
        private long _ge5Ms;

        public void Record(long elapsedTicks, bool changed)
        {
            Interlocked.Increment(ref _count);
            if (changed) Interlocked.Increment(ref _changes);
            DebugTraceTiming.UpdateMax(ref _maxTicks, elapsedTicks);
            if (elapsedTicks >= Ticks5Ms) Interlocked.Increment(ref _ge5Ms);
        }

        public string DrainAndFormat()
        {
            long count = Interlocked.Exchange(ref _count, 0);
            long changes = Interlocked.Exchange(ref _changes, 0);
            long maxTicks = Interlocked.Exchange(ref _maxTicks, 0);
            long ge5 = Interlocked.Exchange(ref _ge5Ms, 0);
            if (count == 0) return string.Empty;

            return string.Format(
                CultureInfo.InvariantCulture,
                "layout-poll count={0} changes={1} maxMs={2:F2} ge5ms={3}",
                count, changes, DebugTraceTiming.TicksToMs(maxTicks), ge5);
        }
    }

    /// <summary>
    /// Tracks the currently active UI scope and the last 4 completed UI scopes without blocking.
    /// </summary>
    internal sealed class UiBreadcrumbRing
    {
        private readonly object _recentGate = new object();
        private readonly string[] _recentNames = new string[4];
        private readonly double[] _recentMs = new double[4];
        private int _recentNext;
        private int _recentCount;

        private volatile string? _activeName;
        private long _activeStartTicks;
        private int _activeDepth;

        public void Enter(string name, long nowTicks)
        {
            int depth = Interlocked.Increment(ref _activeDepth);
            if (depth == 1)
            {
                Volatile.Write(ref _activeStartTicks, nowTicks);
                _activeName = name;
            }
        }

        public void Exit(string name, long startTicks, long endTicks)
        {
            int depth = Interlocked.Decrement(ref _activeDepth);
            if (depth <= 0)
            {
                if (depth < 0) Interlocked.Exchange(ref _activeDepth, 0);
                if (string.Equals(_activeName, name, StringComparison.Ordinal))
                    _activeName = null;
            }

            double ms = DebugTraceTiming.TicksToMs(Math.Max(0, endTicks - startTicks));
            lock (_recentGate)
            {
                _recentNames[_recentNext] = name;
                _recentMs[_recentNext] = ms;
                _recentNext = (_recentNext + 1) % _recentNames.Length;
                if (_recentCount < _recentNames.Length) _recentCount++;
            }
        }

        public string Describe(long nowTicks)
        {
            string? active = _activeName;
            long startTicks = Volatile.Read(ref _activeStartTicks);

            var sb = new StringBuilder();
            if (!string.IsNullOrEmpty(active))
            {
                double activeMs = DebugTraceTiming.TicksToMs(Math.Max(0, nowTicks - startTicks));
                sb.Append("active=").Append(active).Append('(')
                  .Append(activeMs.ToString("F1", CultureInfo.InvariantCulture)).Append("ms)");
            }
            else
            {
                sb.Append("active=idle");
            }

            sb.Append(" recent=[");
            lock (_recentGate)
            {
                int count = _recentCount;
                int start = (_recentNext - count + _recentNames.Length) % _recentNames.Length;
                for (int i = 0; i < count; i++)
                {
                    if (i > 0) sb.Append(", ");
                    int idx = (start + i) % _recentNames.Length;
                    sb.Append(_recentNames[idx]).Append(':')
                      .Append(_recentMs[idx].ToString("F1", CultureInfo.InvariantCulture)).Append("ms");
                }
            }
            sb.Append(']');
            return sb.ToString();
        }
    }
}
