using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using static CyrFlip.WindowInterop;

namespace CyrFlip
{
    /// <summary>
    /// Running-copy adapter for <c>tray open</c> and read-only fallback host for <c>tray list</c>
    /// (ticket CYRFLP-0230). Shares <c>_inputBusy</c> and <see cref="LiveInputSession"/> with <c>input *</c>
    /// so every taskbar click keeps the CYRFLP-0227 banner, Esc cancel, and person-wins safety guarantees.
    /// </summary>
    internal sealed partial class CyrFlipContext
    {
        internal sealed class TrayInspectHost : ITrayInspectHost
        {
            public IReadOnlyList<TrayIconInfo> TrayIcons() => DesktopTrayProbe.TrayIcons();
        }

        private Task<AppCommandResponse> RunTrayOpenCommand(AppCommandInvocation invocation)
        {
            if (Interlocked.CompareExchange(ref _inputBusy, 1, 0) != 0)
                return Done(AppCommandResponse.BusyNow(T("CyrFlip is already sending input to a window.")));

            int bound = invocation.Spec.TimeoutMs > 0 ? invocation.Spec.TimeoutMs : 15000;
            var cancel = new CancellationTokenSource(Math.Max(1000, bound - 1000));
            CancellationToken token = cancel.Token;
            var host = new TrayOpenCommandHost(this);
            Func<string, string> translate = T;

            Task<AppCommandResponse> work = Task.Run(() =>
            {
                try
                {
                    return AppCommandsTray.TrayOpen(invocation, host, translate, token);
                }
                finally
                {
                    Interlocked.Exchange(ref _inputBusy, 0);
                }
            });
            work.ContinueWith(_ => cancel.Dispose(), TaskScheduler.Default);
            return Bounded(work, Math.Max(1000, bound - 500), translate);
        }

        private sealed class TrayOpenCommandHost : ITrayOpenHost
        {
            private readonly CyrFlipContext _owner;
            private readonly Stopwatch _clock = Stopwatch.StartNew();

            public TrayOpenCommandHost(CyrFlipContext owner)
            {
                _owner = owner;
            }

            public IReadOnlyList<TrayIconInfo> TrayIcons() => DesktopTrayProbe.TrayIcons();

            public bool IsSecureDesktopActive() => WindowInputEngine.IsSecureDesktopActive();

            public bool IsWindowElevated(IntPtr window) => CyrFlipContext.IsWindowElevated(window);

            public IntPtr TaskbarWindow() => DesktopTrayProbe.TaskbarWindow();

            public IntPtr OverflowWindow() => DesktopTrayProbe.OverflowWindow();

            public TrayChevronInfo? FindOverflowChevron() => DesktopTrayProbe.FindOverflowChevron();

            public FrontResult BringToFront(IntPtr window) => WindowArranger.BringToFront(window);

            public IntPtr ForegroundWindow() => GetForegroundWindow();

            public bool IsTaskbarOrOverflowWindow(IntPtr window) => DesktopTrayProbe.IsTaskbarOrOverflowWindow(window);

            public IInputSession BeginSession(IntPtr anchorWindow) => new LiveInputSession(_owner, anchorWindow);

            public bool SendMouseMove(int screenX, int screenY) => WindowInputEngine.SendMouseMove(screenX, screenY);

            public bool SendMouseButton(InputMouseButton button, bool up) => WindowInputEngine.SendMouseButton(button, up);

            public void WaitStep(InputGuard guard, int delayMs, CancellationToken token) => guard.WaitDelay(delayMs, token);

            public IReadOnlyList<DesktopWindowDetail> AllVisibleWindows(uint? pidFilter = null, string? programFilter = null)
                => DesktopTrayProbe.AllVisibleWindows(pidFilter, programFilter);

            public long ElapsedMs() => _clock.ElapsedMilliseconds;
        }
    }
}
