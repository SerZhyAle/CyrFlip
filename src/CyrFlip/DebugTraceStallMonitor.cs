using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Windows.Forms;
using static CyrFlip.WindowInterop;

namespace CyrFlip
{
    /// <summary>
    /// 10 Hz PostMessage ping watchdog detecting UI-thread stalls without suspending threads.
    /// </summary>
    internal sealed class DebugTraceStallMonitor : IDisposable
    {
        private const int WmPing = 0x8000 + 0x71;
        private const int PollIntervalMs = 25;
        private const int PingIntervalMs = 100;

        private readonly UiBreadcrumbRing _breadcrumbs;
        private readonly Action<string> _log;
        private readonly Action<string>? _registerThread;
        private readonly PingWindow _window;
        private readonly IntPtr _hwnd;
        private readonly ManualResetEventSlim _stopEvent = new ManualResetEventSlim(false);
        private readonly Thread _thread;

        private volatile bool _stopped;
        private volatile bool _disposed;
        private int _pingPending;
        private long _pingSentTicks;
        private long _lastPingTicks;
        private int _alertsForCurrentPing;

        private long _pingCount;
        private long _maxPingTicks;
        private long _ge50MsCount;
        private long _errors;

        public DebugTraceStallMonitor(UiBreadcrumbRing breadcrumbs, Action<string> log, Action<string>? registerThread = null)
        {
            _breadcrumbs = breadcrumbs ?? throw new ArgumentNullException(nameof(breadcrumbs));
            _log = log ?? throw new ArgumentNullException(nameof(log));
            _registerThread = registerThread;

            _window = new PingWindow(OnPingReceived);
            _hwnd = _window.Handle;
            _lastPingTicks = Stopwatch.GetTimestamp();

            _thread = new Thread(MonitorLoop)
            {
                IsBackground = true,
                Name = "CyrFlip.DebugTraceStall",
            };
            _thread.Start();
        }

        internal static bool ShouldAlertStall(double elapsedMs, int alertsSent)
        {
            if (alertsSent == 0) return elapsedMs >= 150.0;
            if (alertsSent == 1) return elapsedMs >= 500.0;
            if (alertsSent == 2) return elapsedMs >= 1500.0;
            return elapsedMs >= 5000.0 * (alertsSent - 2);
        }

        public string DrainSummary()
        {
            long count = Interlocked.Exchange(ref _pingCount, 0);
            long maxTicks = Interlocked.Exchange(ref _maxPingTicks, 0);
            long ge50 = Interlocked.Exchange(ref _ge50MsCount, 0);
            if (count == 0) return string.Empty;

            return string.Format(
                CultureInfo.InvariantCulture,
                "ui-ping count={0} maxMs={1:F2} ge50ms={2}",
                count, DebugTraceTiming.TicksToMs(maxTicks), ge50);
        }

        private void MonitorLoop()
        {
            try
            {
                _registerThread?.Invoke("DebugTraceStall");
                while (!_stopped)
                {
                    if (_stopEvent.Wait(PollIntervalMs)) break;
                    if (_stopped) break;

                    long now = Stopwatch.GetTimestamp();
                    if (Volatile.Read(ref _pingPending) == 0)
                    {
                        double sinceLastMs = DebugTraceTiming.TicksToMs(now - Volatile.Read(ref _lastPingTicks));
                        if (sinceLastMs >= PingIntervalMs && _hwnd != IntPtr.Zero)
                        {
                            Volatile.Write(ref _pingSentTicks, now);
                            Volatile.Write(ref _lastPingTicks, now);
                            Volatile.Write(ref _alertsForCurrentPing, 0);
                            if (Interlocked.CompareExchange(ref _pingPending, 1, 0) == 0)
                            {
                                IntPtr posted = PostMessage(_hwnd, WmPing, IntPtr.Zero, IntPtr.Zero);
                                if (posted == IntPtr.Zero)
                                    Interlocked.Exchange(ref _pingPending, 0);
                            }
                        }
                    }
                    else
                    {
                        long sent = Volatile.Read(ref _pingSentTicks);
                        double elapsedMs = DebugTraceTiming.TicksToMs(now - sent);
                        int alerts = Volatile.Read(ref _alertsForCurrentPing);
                        if (ShouldAlertStall(elapsedMs, alerts))
                        {
                            Interlocked.Increment(ref _alertsForCurrentPing);
                            _log(string.Format(
                                CultureInfo.InvariantCulture,
                                "ui-stall-ongoing elapsedMs={0:F1} {1}",
                                elapsedMs, _breadcrumbs.Describe(now)));
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _errors);
                _log("ui-stall-monitor fault " + ex.GetType().Name);
            }
        }

        private void OnPingReceived()
        {
            if (Interlocked.Exchange(ref _pingPending, 0) == 0) return;

            long now = Stopwatch.GetTimestamp();
            long sent = Volatile.Read(ref _pingSentTicks);
            long elapsedTicks = Math.Max(0, now - sent);
            double latencyMs = DebugTraceTiming.TicksToMs(elapsedTicks);

            Interlocked.Increment(ref _pingCount);
            DebugTraceTiming.UpdateMax(ref _maxPingTicks, elapsedTicks);
            if (latencyMs >= 50.0) Interlocked.Increment(ref _ge50MsCount);

            int alerts = Volatile.Read(ref _alertsForCurrentPing);
            if (latencyMs >= 50.0 || alerts > 0)
            {
                _log(string.Format(
                    CultureInfo.InvariantCulture,
                    "ui-stall-end latencyMs={0:F1} alerts={1} {2}",
                    latencyMs, alerts, _breadcrumbs.Describe(now)));
            }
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
            try
            {
                if (_window.Handle != IntPtr.Zero) _window.DestroyHandle();
            }
            catch (InvalidOperationException)
            {
                Interlocked.Increment(ref _errors);
            }
            _stopEvent.Dispose();
        }

        private sealed class PingWindow : NativeWindow
        {
            private readonly Action _onPing;

            public PingWindow(Action onPing)
            {
                _onPing = onPing;
                CreateHandle(new CreateParams { Caption = "CyrFlip DebugTrace Ping" });
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WmPing)
                {
                    _onPing();
                    return;
                }
                base.WndProc(ref m);
            }
        }
    }
}
