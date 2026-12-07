using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading;
using static CyrFlip.WindowInterop;

namespace CyrFlip
{
    /// <summary>
    /// Periodic process, thread, handle, GC, and I/O counter sampler (every 10 s in DebugTrace).
    /// </summary>
    internal sealed class DebugTraceCounters : IDisposable
    {
        private readonly Func<string[]> _drainSubsystems;
        private readonly Action<string> _log;
        private readonly Action<string>? _registerThread;
        private readonly Func<int, string?> _lookupThreadName;
        private readonly int _intervalMs;
        private readonly ManualResetEventSlim _stopEvent = new ManualResetEventSlim(false);
        private readonly Thread _thread;
        private readonly Process _process;
        private readonly Dictionary<int, TimeSpan> _prevThreadCpu = new Dictionary<int, TimeSpan>();

        private volatile bool _stopped;
        private volatile bool _disposed;
        private long _prevTicks;
        private TimeSpan _prevTotalCpu;
        private IO_COUNTERS _prevIo;
        private bool _hasPrevIo;
        private long _errors;

        public DebugTraceCounters(
            Func<string[]> drainSubsystems,
            Action<string> log,
            Action<string>? registerThread = null,
            Func<int, string?>? lookupThreadName = null,
            int intervalMs = 10000)
        {
            _drainSubsystems = drainSubsystems ?? throw new ArgumentNullException(nameof(drainSubsystems));
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _registerThread = registerThread;
            _lookupThreadName = lookupThreadName ?? (_ => null);
            _intervalMs = Math.Max(100, intervalMs);

            _process = Process.GetCurrentProcess();
            _prevTicks = Stopwatch.GetTimestamp();
            _prevTotalCpu = _process.TotalProcessorTime;
            _hasPrevIo = GetProcessIoCounters(GetCurrentProcess(), out _prevIo);
            SeedThreadCpu();

            _thread = new Thread(SampleLoop)
            {
                IsBackground = true,
                Name = "CyrFlip.DebugTraceCounters",
            };
            _thread.Start();
        }

        private void SeedThreadCpu()
        {
            try
            {
                foreach (ProcessThread t in _process.Threads)
                {
                    try { _prevThreadCpu[t.Id] = t.TotalProcessorTime; }
                    catch (Exception) { Interlocked.Increment(ref _errors); }
                }
            }
            catch (Exception)
            {
                Interlocked.Increment(ref _errors);
            }
        }

        private void SampleLoop()
        {
            try
            {
                _registerThread?.Invoke("DebugTraceCounters");
                while (!_stopped)
                {
                    if (_stopEvent.Wait(_intervalMs)) break;
                    if (_stopped) break;
                    SampleOnce();
                }
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _errors);
                _log("proc-counters fault " + ex.GetType().Name);
            }
        }

        internal void SampleOnce()
        {
            try
            {
                _process.Refresh();
                long nowTicks = Stopwatch.GetTimestamp();
                double elapsedSec = Math.Max(0.001, DebugTraceTiming.TicksToMs(nowTicks - _prevTicks) / 1000.0);
                _prevTicks = nowTicks;

                TimeSpan totalCpu = _process.TotalProcessorTime;
                double cpuDeltaMs = Math.Max(0.0, (totalCpu - _prevTotalCpu).TotalMilliseconds);
                _prevTotalCpu = totalCpu;
                double cpuPctCore = cpuDeltaMs / (elapsedSec * 10.0);

                double wsMb = _process.WorkingSet64 / (1024.0 * 1024.0);
                double privMb = _process.PrivateMemorySize64 / (1024.0 * 1024.0);
                double gcMb = GC.GetTotalMemory(false) / (1024.0 * 1024.0);
                int g0 = GC.CollectionCount(0);
                int g1 = GC.CollectionCount(1);
                int g2 = GC.CollectionCount(2);
                int handles = _process.HandleCount;
                IntPtr procHandle = GetCurrentProcess();
                uint gdi = GetGuiResources(procHandle, GR_GDIOBJECTS);
                uint user = GetGuiResources(procHandle, GR_USEROBJECTS);
                int threadCount = _process.Threads.Count;

                double rOpsPerSec = 0, rKbPerSec = 0, wOpsPerSec = 0, wKbPerSec = 0, oOpsPerSec = 0, oKbPerSec = 0;
                if (GetProcessIoCounters(procHandle, out IO_COUNTERS io))
                {
                    if (_hasPrevIo)
                    {
                        double rOps = io.ReadOperationCount >= _prevIo.ReadOperationCount ? io.ReadOperationCount - _prevIo.ReadOperationCount : 0;
                        double wOps = io.WriteOperationCount >= _prevIo.WriteOperationCount ? io.WriteOperationCount - _prevIo.WriteOperationCount : 0;
                        double oOps = io.OtherOperationCount >= _prevIo.OtherOperationCount ? io.OtherOperationCount - _prevIo.OtherOperationCount : 0;
                        double rBytes = io.ReadTransferCount >= _prevIo.ReadTransferCount ? io.ReadTransferCount - _prevIo.ReadTransferCount : 0;
                        double wBytes = io.WriteTransferCount >= _prevIo.WriteTransferCount ? io.WriteTransferCount - _prevIo.WriteTransferCount : 0;
                        double oBytes = io.OtherTransferCount >= _prevIo.OtherTransferCount ? io.OtherTransferCount - _prevIo.OtherTransferCount : 0;

                        rOpsPerSec = rOps / elapsedSec;
                        rKbPerSec = (rBytes / 1024.0) / elapsedSec;
                        wOpsPerSec = wOps / elapsedSec;
                        wKbPerSec = (wBytes / 1024.0) / elapsedSec;
                        oOpsPerSec = oOps / elapsedSec;
                        oKbPerSec = (oBytes / 1024.0) / elapsedSec;
                    }
                    _prevIo = io;
                    _hasPrevIo = true;
                }

                _log(FormatProcessCounters(
                    cpuDeltaMs, cpuPctCore, wsMb, privMb, gcMb, g0, g1, g2,
                    handles, gdi, user, threadCount,
                    rOpsPerSec, rKbPerSec, wOpsPerSec, wKbPerSec, oOpsPerSec, oKbPerSec));

                string threadsLine = CollectTopThreads();
                if (threadsLine.Length > 0) _log(threadsLine);

                string[] summaries = _drainSubsystems();
                for (int i = 0; i < summaries.Length; i++)
                {
                    if (!string.IsNullOrEmpty(summaries[i])) _log(summaries[i]);
                }
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _errors);
                _log("proc-counters sample fault " + ex.GetType().Name);
            }
        }

        internal static string FormatProcessCounters(
            double cpuDeltaMs, double cpuPctCore, double wsMb, double privMb, double gcMb,
            int g0, int g1, int g2, int handles, uint gdi, uint user, int threadCount,
            double rOpsPerSec, double rKbPerSec, double wOpsPerSec, double wKbPerSec, double oOpsPerSec, double oKbPerSec)
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "proc-counters cpuMs={0:F1} cpuPctCore={1:F2} wsMB={2:F1} privMB={3:F1} gcMB={4:F1} gc={5}/{6}/{7} handles={8} gdi={9} user={10} threads={11} ioR={12:F1}(/s,{13:F1}KB/s) ioW={14:F1}(/s,{15:F1}KB/s) ioO={16:F1}(/s,{17:F1}KB/s)",
                cpuDeltaMs, cpuPctCore, wsMb, privMb, gcMb, g0, g1, g2,
                handles, gdi, user, threadCount,
                rOpsPerSec, rKbPerSec, wOpsPerSec, wKbPerSec, oOpsPerSec, oKbPerSec);
        }

        private string CollectTopThreads()
        {
            var active = new List<(int Tid, double DeltaMs, string State, string Wait)>();
            var liveIds = new HashSet<int>();
            try
            {
                foreach (ProcessThread t in _process.Threads)
                {
                    try
                    {
                        int id = t.Id;
                        liveIds.Add(id);
                        TimeSpan cpu = t.TotalProcessorTime;
                        double deltaMs = _prevThreadCpu.TryGetValue(id, out TimeSpan prev)
                            ? (cpu - prev).TotalMilliseconds
                            : cpu.TotalMilliseconds;
                        _prevThreadCpu[id] = cpu;

                        if (deltaMs >= 1.0)
                        {
                            string state = t.ThreadState.ToString();
                            string wait = t.ThreadState == System.Diagnostics.ThreadState.Wait ? t.WaitReason.ToString() : "none";
                            active.Add((id, deltaMs, state, wait));
                        }
                    }
                    catch (Exception)
                    {
                        Interlocked.Increment(ref _errors);
                    }
                }
            }
            catch (Exception)
            {
                Interlocked.Increment(ref _errors);
            }

            if (_prevThreadCpu.Count > 64)
            {
                var dead = new List<int>();
                foreach (int key in _prevThreadCpu.Keys)
                    if (!liveIds.Contains(key)) dead.Add(key);
                foreach (int key in dead) _prevThreadCpu.Remove(key);
            }

            if (active.Count == 0) return string.Empty;
            active.Sort((a, b) => b.DeltaMs.CompareTo(a.DeltaMs));

            var sb = new StringBuilder("proc-threads");
            int limit = Math.Min(8, active.Count);
            for (int i = 0; i < limit; i++)
            {
                var item = active[i];
                string? name = _lookupThreadName(item.Tid);
                sb.Append(' ')
                  .Append(item.Tid.ToString(CultureInfo.InvariantCulture))
                  .Append('(')
                  .Append(string.IsNullOrEmpty(name) ? "?" : name)
                  .Append(")=")
                  .Append(item.DeltaMs.ToString("F1", CultureInfo.InvariantCulture))
                  .Append("ms[")
                  .Append(item.State)
                  .Append('/')
                  .Append(item.Wait)
                  .Append(']');
            }
            return sb.ToString();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _stopped = true;
            _stopEvent.Set();
            try
            {
                if (_thread.IsAlive) _thread.Join(500);
            }
            catch (ThreadStateException)
            {
                Interlocked.Increment(ref _errors);
            }
            _process.Dispose();
            _stopEvent.Dispose();
        }
    }
}
