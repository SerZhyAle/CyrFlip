using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using static CyrFlip.WindowInterop;

namespace CyrFlip
{
    /// <summary>
    /// Full-telemetry local diagnostic tracer active only in the <c>DebugTrace</c> build configuration.
    /// Release builds leave <see cref="IsEnabled"/> false and compile out all call sites via
    /// <c>#if CYRFLIP_DEBUG_TRACE</c>. Writes operational metrics only (durations, counts, process
    /// basenames, window classes, outcomes) to <see cref="FileName"/> and never records keystrokes,
    /// clipboard/selection text, window titles, or user infrastructure addresses.
    /// </summary>
    internal static class DebugTrace
    {
        public const string FileName = "debug-trace.log";
        public const long MaxBytes = 20L * 1024 * 1024;
        public const int KeepBytes = 5 * 1024 * 1024;

#if CYRFLIP_DEBUG_TRACE
        public const bool IsEnabled = true;
#else
        public const bool IsEnabled = false;
#endif

        private const int MaxCachedThreads = 256;
        private const int MaxCachedProcesses = 256;
        private const double SlowHookWorkMs = 2.0;
        private const double SlowHookNextMs = 10.0;
        private const double SlowUiScopeMs = 50.0;

        private static readonly HookDurationStats KeyboardStats = new HookDurationStats();
        private static readonly HookDurationStats MouseStats = new HookDurationStats();
        private static readonly CaretQueryStats CaretStats = new CaretQueryStats();
        private static readonly LayoutPollStats LayoutStats = new LayoutPollStats();
        private static readonly UiBreadcrumbRing Breadcrumbs = new UiBreadcrumbRing();

        private static readonly ConcurrentDictionary<uint, string> ThreadNames = new ConcurrentDictionary<uint, string>();
        private static readonly ConcurrentDictionary<uint, string> ProcessNames = new ConcurrentDictionary<uint, string>();
        private static readonly object LifecycleGate = new object();

        private static DebugTraceWriter? _writer;
        private static DebugTraceStallMonitor? _stallMonitor;
        private static DebugTraceCounters? _counters;
        private static string? _logPath;
        private static int _lastCaretSlot = -1;
        private static long _errors;

        public static void Start(string version, AppConfig config)
        {
#if CYRFLIP_DEBUG_TRACE
            StartCore(version, config);
#endif
        }

        public static void Shutdown(TimeSpan flushTimeout)
        {
#if CYRFLIP_DEBUG_TRACE
            ShutdownCore(flushTimeout);
#endif
        }

        internal static void StartCore(string version, AppConfig config)
        {
            lock (LifecycleGate)
            {
                if (_writer != null) return;
                _logPath = DiagnosticLog.Path(FileName);
                _writer = new DebugTraceWriter(_logPath, MaxBytes, KeepBytes);
                RegisterThread("UI");

                WriteLine("session-start version=" + version
                    + " pid=" + Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture)
                    + " packaged=" + PackageInfo.IsPackaged
                    + " logicalCores=" + Environment.ProcessorCount.ToString(CultureInfo.InvariantCulture)
                    + " caret=" + config.EnableCaretOverlay
                    + " dot=" + config.CaretDotMode
                    + " cursor=" + config.EnableCursorChange
                    + " ctxMenu=" + config.EnableContextMenu
                    + " history=" + config.EnableClipboardHistory
                    + " traffic=" + config.EnableTrafficLight
                    + " notes=" + config.EnableQuickNotes
                    + " exchange=" + config.EnableExchangeClipboard
                    + " launcher=" + config.EnableScenarioLauncher
                    + " translate=" + config.EnableTranslate);

                _stallMonitor = new DebugTraceStallMonitor(Breadcrumbs, WriteLine, RegisterThread);
                _counters = new DebugTraceCounters(DrainAllSummaries, WriteLine, RegisterThread, tid => GetThreadName((uint)tid));
            }
        }

        internal static void ShutdownCore(TimeSpan flushTimeout)
        {
            DebugTraceCounters? counters;
            DebugTraceStallMonitor? stall;
            DebugTraceWriter? writer;
            lock (LifecycleGate)
            {
                counters = _counters;
                _counters = null;
                stall = _stallMonitor;
                _stallMonitor = null;
                writer = _writer;
                _writer = null;
            }

            try { counters?.Dispose(); }
            catch (Exception) { Interlocked.Increment(ref _errors); }

            if (writer != null)
            {
                string[] summaries = DrainAllSummaries(stall);
                for (int i = 0; i < summaries.Length; i++)
                {
                    if (!string.IsNullOrEmpty(summaries[i]))
                        writer.Enqueue(Stamp(DateTime.Now) + " - " + summaries[i]);
                }
                writer.Enqueue(Stamp(DateTime.Now) + " - session-end");
            }

            try { stall?.Dispose(); }
            catch (Exception) { Interlocked.Increment(ref _errors); }

            if (writer != null)
            {
                writer.Flush(flushTimeout);
                writer.Dispose();
            }
        }

        internal static string Stamp(DateTime at)
            => at.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);

        public static void RegisterThread(string name)
        {
            if (string.IsNullOrEmpty(name)) return;
            uint tid = GetCurrentThreadId();
            if (ThreadNames.Count >= MaxCachedThreads && !ThreadNames.ContainsKey(tid))
                ThreadNames.Clear();
            ThreadNames[tid] = name;
        }

        internal static string? GetThreadName(uint tid)
            => ThreadNames.TryGetValue(tid, out string? name) ? name : null;

        internal static void LogEvent(string message) => WriteLine(message);

        public static void RecordKeyboardHook(long workTicks, long nextTicks, bool down, bool injected, bool swallowed)
        {
            KeyboardStats.Record(workTicks, nextTicks, injected, down, swallowed);
            double workMs = DebugTraceTiming.TicksToMs(workTicks);
            double nextMs = DebugTraceTiming.TicksToMs(nextTicks);
            if (swallowed || workMs >= SlowHookWorkMs || nextMs >= SlowHookNextMs)
            {
                WriteLine(string.Format(
                    CultureInfo.InvariantCulture,
                    "hook-kbd-event down={0} injected={1} swallowed={2} workMs={3:F3} nextMs={4:F3}",
                    down, injected, swallowed, workMs, nextMs));
            }
        }

        public static void RecordMouseHook(long workTicks, long nextTicks, bool isMove, bool swallowed)
        {
            MouseStats.Record(workTicks, nextTicks, isMove, !isMove, swallowed);
            double workMs = DebugTraceTiming.TicksToMs(workTicks);
            double nextMs = DebugTraceTiming.TicksToMs(nextTicks);
            if (swallowed || workMs >= SlowHookWorkMs || nextMs >= SlowHookNextMs)
            {
                WriteLine(string.Format(
                    CultureInfo.InvariantCulture,
                    "hook-mouse-event move={0} swallowed={1} workMs={2:F3} nextMs={3:F3}",
                    isMove, swallowed, workMs, nextMs));
            }
        }

        public static void RecordCaretQuery(string source, int slot, string outcome, long elapsedTicks, IntPtr fg, bool logLine)
        {
            bool hit = string.Equals(outcome, "hit", StringComparison.Ordinal);
            CaretStats.Record(slot, hit, elapsedTicks);

            int prevSlot = Interlocked.Exchange(ref _lastCaretSlot, slot);
            double ms = DebugTraceTiming.TicksToMs(elapsedTicks);
            if (logLine || prevSlot != slot || ms >= 10.0)
            {
                WriteLine(string.Format(
                    CultureInfo.InvariantCulture,
                    "caret-query source={0} outcome={1} ms={2:F2} {3}",
                    source, outcome, ms, DescribeWindowProcess(fg)));
            }
        }

        public static void RecordCaretTrackerReplaced(int oldId, int newId, long silentMs, int abandonedCount, IntPtr fg)
        {
            WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "caret-tracker-replaced old={0} new={1} silentMs={2} abandoned={3} {4}",
                oldId, newId, silentMs, abandonedCount, DescribeWindowProcess(fg)));
        }

        public static void RecordClipboardUpdate(string stage, uint sequence, long elapsedTicks, string outcome, IntPtr fg, int textChars)
        {
            double ms = DebugTraceTiming.TicksToMs(elapsedTicks);
            WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "clipboard-update stage={0} seq={1} outcome={2} chars={3} ms={4:F2} {5}",
                stage, sequence, outcome, textChars, ms, DescribeWindowProcess(fg)));
        }

        public static void RecordTrafficLightCheck(string mode, string kind, long elapsedTicks, string outcome, int inFlight)
        {
            double ms = DebugTraceTiming.TicksToMs(elapsedTicks);
            WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "traffic-check mode={0} kind={1} outcome={2} ms={3:F2} inFlight={4}",
                mode, kind, outcome, ms, inFlight));
        }

        public static void RecordTrayPopup(long elapsedTicks, int groups, int rows)
        {
            double ms = DebugTraceTiming.TicksToMs(elapsedTicks);
            WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "tray-popup ms={0:F2} groups={1} rows={2}",
                ms, groups, rows));
        }

        public static void RecordCursorOp(string op, string code, bool caps, long elapsedTicks, bool ok)
        {
            double ms = DebugTraceTiming.TicksToMs(elapsedTicks);
            WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "cursor-op op={0} code={1} caps={2} ok={3} ms={4:F2}",
                op, code, caps, ok, ms));
        }

        public static void RecordLayoutPoll(long elapsedTicks, bool changed, string code, bool caps)
        {
            LayoutStats.Record(elapsedTicks, changed);
            double ms = DebugTraceTiming.TicksToMs(elapsedTicks);
            if (changed || ms >= 5.0)
            {
                WriteLine(string.Format(
                    CultureInfo.InvariantCulture,
                    "layout-poll-event changed={0} code={1} caps={2} ms={3:F2}",
                    changed, code, caps, ms));
            }
        }

        public static void RecordHookWatchdog(long elapsedTicks, bool kbdOk, bool mouseOk, bool mouseInstalled)
        {
            double ms = DebugTraceTiming.TicksToMs(elapsedTicks);
            if (!kbdOk || !mouseOk || ms >= 5.0)
            {
                WriteLine(string.Format(
                    CultureInfo.InvariantCulture,
                    "hook-watchdog kbdOk={0} mouseOk={1} mouseInstalled={2} ms={3:F2}",
                    kbdOk, mouseOk, mouseInstalled, ms));
            }
        }

        public static long EnterUiScope(string name)
        {
            long now = Stopwatch.GetTimestamp();
            Breadcrumbs.Enter(name, now);
            return now;
        }

        public static void ExitUiScope(string name, long startTicks)
        {
            long now = Stopwatch.GetTimestamp();
            Breadcrumbs.Exit(name, startTicks, now);
            double ms = DebugTraceTiming.TicksToMs(Math.Max(0, now - startTicks));
            if (ms >= SlowUiScopeMs)
            {
                string stack = FormatCompactStack(new StackTrace(1, true));
                WriteLine(string.Format(
                    CultureInfo.InvariantCulture,
                    "ui-slow-scope name={0} ms={1:F1} stack={2}",
                    name, ms, stack));
            }
        }

        internal static string FormatCompactStack(StackTrace stack, int maxFrames = 10)
        {
            if (stack == null) return "none";
            StackFrame[]? frames = stack.GetFrames();
            if (frames == null || frames.Length == 0) return "none";

            var sb = new StringBuilder();
            int count = Math.Min(maxFrames, frames.Length);
            for (int i = 0; i < count; i++)
            {
                if (i > 0) sb.Append(" <- ");
                StackFrame frame = frames[i];
                var method = frame.GetMethod();
                string typeName = method?.DeclaringType?.Name ?? "?";
                string methodName = method?.Name ?? "?";
                sb.Append(typeName).Append('.').Append(methodName);
                string? file = frame.GetFileName();
                int line = frame.GetFileLineNumber();
                if (!string.IsNullOrEmpty(file) && line > 0)
                {
                    sb.Append('(').Append(Path.GetFileName(file)).Append(':')
                      .Append(line.ToString(CultureInfo.InvariantCulture)).Append(')');
                }
            }
            return sb.Length > 0 ? sb.ToString() : "none";
        }

        internal static string DescribeWindowProcess(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return "proc=none class=none";

            string clsName = "unknown";
            try
            {
                var cls = new StringBuilder(128);
                if (GetClassName(hwnd, cls, cls.Capacity) > 0)
                    clsName = cls.ToString();
            }
            catch (Exception)
            {
                Interlocked.Increment(ref _errors);
            }

            uint pid = 0;
            try
            {
                GetWindowThreadProcessId(hwnd, out pid);
            }
            catch (Exception)
            {
                Interlocked.Increment(ref _errors);
            }

            string proc = pid == 0 ? "unknown" : ResolveProcessBasename(pid);
            return "proc=" + proc + " pid=" + pid.ToString(CultureInfo.InvariantCulture) + " class=" + clsName;
        }

        private static string ResolveProcessBasename(uint pid)
        {
            if (ProcessNames.TryGetValue(pid, out string? cached)) return cached;

            string name = "unknown";
            IntPtr h = IntPtr.Zero;
            try
            {
                h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (h != IntPtr.Zero)
                {
                    var buffer = new StringBuilder(512);
                    uint size = (uint)buffer.Capacity;
                    if (QueryFullProcessImageName(h, 0, buffer, ref size) && size > 0)
                    {
                        string path = buffer.ToString();
                        string file = Path.GetFileName(path);
                        if (!string.IsNullOrEmpty(file)) name = file;
                    }
                }
            }
            catch (Exception)
            {
                Interlocked.Increment(ref _errors);
            }
            finally
            {
                if (h != IntPtr.Zero) CloseHandle(h);
            }

            if (ProcessNames.Count >= MaxCachedProcesses) ProcessNames.Clear();
            ProcessNames[pid] = name;
            return name;
        }

        private static string[] DrainAllSummaries() => DrainAllSummaries(_stallMonitor);

        private static string[] DrainAllSummaries(DebugTraceStallMonitor? stall)
        {
            return new[]
            {
                KeyboardStats.Summarize("kbd", "injected"),
                MouseStats.Summarize("mouse", "move"),
                CaretStats.DrainAndFormat(),
                LayoutStats.DrainAndFormat(),
                stall != null ? stall.DrainSummary() : string.Empty,
            };
        }

        private static void WriteLine(string body)
        {
            DebugTraceWriter? writer = _writer;
            if (writer == null) return;
            writer.Enqueue(Stamp(DateTime.Now) + " - " + body);
        }

        /// <summary>
        /// Bounded asynchronous file writer with 20 MB rotation keeping 5 MB tail.
        /// </summary>
        internal sealed class DebugTraceWriter : IDisposable
        {
            private const int DefaultCapacity = 8192;
            private const int CheckEveryLines = 1000;
            private const int DrainBatchIntervalMs = 250;

            private readonly string _path;
            private readonly long _maxBytes;
            private readonly int _keepBytes;
            private readonly int _capacity;
            private readonly Action<string, List<string>>? _sink;
            private readonly ConcurrentQueue<string> _queue = new ConcurrentQueue<string>();
            private readonly AutoResetEvent _signal = new AutoResetEvent(false);
            private readonly ManualResetEventSlim _flushed = new ManualResetEventSlim(true);
            private readonly object _flushGate = new object();
            private readonly Thread _worker;

            private int _queuedCount;
            private long _droppedCount;
            private int _linesSinceRotateCheck = CheckEveryLines;
            private volatile bool _stopped;
            private volatile bool _disposed;
            private long _errors;

            public DebugTraceWriter(
                string path,
                long maxBytes = MaxBytes,
                int keepBytes = KeepBytes,
                int capacity = DefaultCapacity,
                Action<string, List<string>>? sink = null)
            {
                _path = path ?? throw new ArgumentNullException(nameof(path));
                _maxBytes = maxBytes;
                _keepBytes = keepBytes;
                _capacity = Math.Max(1, capacity);
                _sink = sink;

                _worker = new Thread(DrainLoop)
                {
                    IsBackground = true,
                    Name = "CyrFlip.DebugTraceWriter",
                };
                _worker.Start();
            }

            public long DroppedCount => Interlocked.Read(ref _droppedCount);

            public void Enqueue(string formattedLine)
            {
                if (_disposed || _stopped) return;
                if (Volatile.Read(ref _queuedCount) >= _capacity)
                {
                    Interlocked.Increment(ref _droppedCount);
                    return;
                }

                Interlocked.Increment(ref _queuedCount);
                _flushed.Reset();
                _queue.Enqueue(formattedLine);
                try { _signal.Set(); }
                catch (ObjectDisposedException) { Interlocked.Increment(ref _errors); }
            }

            public bool Flush(TimeSpan timeout)
            {
                if (_disposed) return true;
                try { _signal.Set(); }
                catch (ObjectDisposedException) { return true; }
                return _flushed.Wait(timeout);
            }

            private void DrainLoop()
            {
                try
                {
                    while (!_stopped || !_queue.IsEmpty)
                    {
                        _signal.WaitOne(DrainBatchIntervalMs);
                        DrainBatch();
                        if (_stopped && _queue.IsEmpty) break;
                    }
                }
                catch (Exception)
                {
                    Interlocked.Increment(ref _errors);
                }
                finally
                {
                    _flushed.Set();
                }
            }

            private void DrainBatch()
            {
                long dropped = Interlocked.Exchange(ref _droppedCount, 0);
                if (_queue.IsEmpty && dropped == 0)
                {
                    lock (_flushGate)
                    {
                        if (_queue.IsEmpty) _flushed.Set();
                    }
                    return;
                }

                var lines = new List<string>();
                if (dropped > 0)
                {
                    lines.Add("[Diag] DEBUG TRACE DROPPED | dropped_lines="
                        + dropped.ToString(CultureInfo.InvariantCulture));
                }

                while (_queue.TryDequeue(out string? line))
                {
                    Interlocked.Decrement(ref _queuedCount);
                    lines.Add(line);
                }

                if (lines.Count > 0)
                {
                    try
                    {
                        if (_sink != null) _sink(_path, lines);
                        else WriteLinesToFile(lines);
                    }
                    catch (Exception)
                    {
                        Interlocked.Increment(ref _errors);
                    }
                }

                lock (_flushGate)
                {
                    if (_queue.IsEmpty && Interlocked.Read(ref _droppedCount) == 0)
                        _flushed.Set();
                }
            }

            private void WriteLinesToFile(List<string> lines)
            {
                string? dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

                _linesSinceRotateCheck += lines.Count;
                if (_linesSinceRotateCheck >= CheckEveryLines)
                {
                    _linesSinceRotateCheck = 0;
                    DiagnosticLog.Rotate(_path, _maxBytes, _keepBytes);
                }

                var sb = new StringBuilder();
                for (int i = 0; i < lines.Count; i++)
                    sb.Append(lines[i]).Append(Environment.NewLine);

                byte[] bytes = Encoding.UTF8.GetBytes(sb.ToString());
                using (var fs = new FileStream(_path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                {
                    fs.Seek(0, SeekOrigin.End);
                    fs.Write(bytes, 0, bytes.Length);
                }
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                _stopped = true;
                try { _signal.Set(); }
                catch (ObjectDisposedException) { Interlocked.Increment(ref _errors); }

                try
                {
                    if (_worker.IsAlive) _worker.Join(1000);
                }
                catch (ThreadStateException)
                {
                    Interlocked.Increment(ref _errors);
                }
                _signal.Dispose();
                _flushed.Dispose();
            }
        }
    }
}
