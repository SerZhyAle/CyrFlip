using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static CyrFlip.WindowInterop;

namespace CyrFlip
{
    /// <summary>
    /// Running-copy adapter for the six <c>input *</c> verbs (ticket CYRFLP-0227, APP-COMMANDS 0.8 section 12).
    /// Serializes one input command at a time, runs injection on a pool thread so hooks never wait on target apps,
    /// and opens the non-focus-stealing banner + physical mouse/keyboard person-wins guards on the UI thread.
    /// </summary>
    internal sealed partial class CyrFlipContext
    {
        private int _inputBusy;

        private Task<AppCommandResponse> RunInputCommand(AppCommandInvocation invocation)
        {
            InputAction? action = AppCommandsInput.ActionOf(invocation.Spec.Name);
            if (action == null)
                return Done(AppCommandResponse.Refused(AppCommandReasons.UnknownVerb, AppCommandExit.Usage,
                    Localization.Format(T, "Unknown command \"{0}\". Run \"CyrFlip.exe commands\" to see the list.", invocation.Spec.Name)));

            if (Interlocked.CompareExchange(ref _inputBusy, 1, 0) != 0)
                return Done(AppCommandResponse.BusyNow(T("CyrFlip is already sending input to a window.")));

            int bound = invocation.Spec.TimeoutMs > 0 ? invocation.Spec.TimeoutMs : 15000;
            var cancel = new CancellationTokenSource(Math.Max(1000, bound - 1000));
            CancellationToken token = cancel.Token;
            var host = new WindowInputCommandHost(this);
            Func<string, string> translate = T;
            InputAction verb = action.Value;

            Task<AppCommandResponse> work = Task.Run(() =>
            {
                try
                {
                    return AppCommandsInput.Run(invocation, verb, host, translate, token);
                }
                finally
                {
                    Interlocked.Exchange(ref _inputBusy, 0);
                }
            });
            work.ContinueWith(_ => cancel.Dispose(), TaskScheduler.Default);
            return Bounded(work, Math.Max(1000, bound - 500), translate);
        }

        private sealed class WindowInputCommandHost : IWindowInputCommandHost
        {
            private static readonly uint Own = unchecked((uint)Process.GetCurrentProcess().Id);
            private readonly CyrFlipContext _owner;

            public WindowInputCommandHost(CyrFlipContext owner)
            {
                _owner = owner;
            }

            public IReadOnlyList<DesktopWindowInfo> VisibleWindows() => CyrFlipContext.VisibleWindows();

            public bool IsWindowElevated(IntPtr window) => CyrFlipContext.IsWindowElevated(window);

            public bool IsSecureDesktopActive() => WindowInputEngine.IsSecureDesktopActive();

            public uint OwnProcessId => Own;

            public WindowGeometry? Measure(IntPtr window) => WindowArranger.Measure(window);

            public WindowGeometry? Unminimize(IntPtr window) => WindowArranger.SetState(window, WindowShowRequest.Unminimize);

            public FrontResult BringToFront(IntPtr window) => WindowArranger.BringToFront(window);

            public IntPtr ForegroundWindow() => GetForegroundWindow();

            public WindowReadResult ReadControls(IntPtr window, CancellationToken token)
                => WindowUiaReader.ReadWindow(window, token);

            public bool IsFocusedPasswordField(IntPtr window) => WindowInputEngine.IsFocusedPasswordField(window);

            public bool IsPointPasswordField(int screenX, int screenY) => WindowInputEngine.IsPointPasswordField(screenX, screenY);

            public IInputSession BeginSession(IntPtr targetWindow) => new LiveInputSession(_owner, targetWindow);

            public bool SendKeyEvent(int vk, bool up, bool allowAppChords)
                => WindowInputEngine.SendKeyEvent(vk, up, allowAppChords);

            public bool SendUnicodeChar(char ch) => WindowInputEngine.SendUnicodeChar(ch);

            public bool TryMapLayoutKey(IntPtr window, char ch, out int vk, out bool shift, out bool ctrl, out bool alt)
                => WindowInputEngine.TryMapLayoutKey(window, ch, out vk, out shift, out ctrl, out alt);

            public bool SendMouseMove(int screenX, int screenY) => WindowInputEngine.SendMouseMove(screenX, screenY);

            public bool SendMouseButton(InputMouseButton button, bool up) => WindowInputEngine.SendMouseButton(button, up);

            public bool SendMouseWheel(InputScrollAxis axis, int steps) => WindowInputEngine.SendMouseWheel(axis, steps);

            public void WaitStep(InputGuard guard, int delayMs, CancellationToken token)
                => guard.WaitDelay(delayMs, token);
        }

        private sealed class LiveInputSession : IInputSession
        {
            private readonly CyrFlipContext _owner;
            private readonly InputGuard _guard = new InputGuard();
            private InputBanner? _banner;
            private LowLevelMouseProc? _mouseProc;
            private IntPtr _mouseHook;
            private int _disposed;

            public LiveInputSession(CyrFlipContext owner, IntPtr targetWindow)
            {
                _owner = owner;
                if (GetCursorPos(out POINT pt))
                    _guard.SeedMouseOrigin(pt.X, pt.Y);

                SynchronizationContext? ui = _owner._ui;
                if (ui == null || _owner._disposed) return;

                using var ready = new ManualResetEventSlim(false);
                ui.Post(_ =>
                {
                    try
                    {
                        if (!_owner._disposed)
                        {
                            _owner._hook.SetInputGuard(_guard);
                            _mouseProc = MouseCallback;
                            _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, GetModuleHandle(null), 0);

                            Rectangle workArea = Screen.FromHandle(targetWindow).WorkingArea;
                            var banner = new InputBanner(_owner._config.UiLanguage);
                            banner.ShowAtTop(workArea);
                            _banner = banner;
                        }
                    }
                    catch (Exception ex) when (!(ex is OutOfMemoryException))
                    {
                        LauncherLog.Log("InputSession start failed: " + ex.GetType().Name);
                    }
                    finally
                    {
                        ready.Set();
                    }
                }, null);
                ready.Wait(1000);
            }

            public InputGuard Guard => _guard;

            private IntPtr MouseCallback(int nCode, IntPtr wParam, IntPtr lParam)
            {
                try
                {
                    if (nCode >= 0)
                    {
                        int msg = (int)wParam;
                        switch (msg)
                        {
                            case WM_MOUSEMOVE:
                            case WM_LBUTTONDOWN:
                            case WM_LBUTTONUP:
                            case WM_RBUTTONDOWN:
                            case WM_RBUTTONUP:
                            case WM_MBUTTONDOWN:
                            case WM_MBUTTONUP:
                            case WM_MOUSEWHEEL:
                            case WM_MOUSEHWHEEL:
                            case WM_XBUTTONDOWN:
                            case WM_XBUTTONUP:
                            {
                                var data = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                                if ((data.flags & LLMHF_INJECTED) == 0)
                                    _guard.OnPhysicalMouse(msg, data.pt.X, data.pt.Y);
                                break;
                            }
                        }
                    }
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    // Never let an exception escape a low-level hook proc.
                    return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
                }
                return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
                _owner._hook.SetInputGuard(null);

                SynchronizationContext? ui = _owner._ui;
                if (ui != null && !_owner._disposed)
                {
                    using var done = new ManualResetEventSlim(false);
                    ui.Post(_ =>
                    {
                        try
                        {
                            if (_mouseHook != IntPtr.Zero)
                            {
                                UnhookWindowsHookEx(_mouseHook);
                                _mouseHook = IntPtr.Zero;
                            }
                            _mouseProc = null;
                            if (_banner != null)
                            {
                                if (!_banner.IsDisposed) _banner.Close();
                                _banner.Dispose();
                                _banner = null;
                            }
                        }
                        catch (Exception ex) when (!(ex is OutOfMemoryException))
                        {
                            LauncherLog.Log("InputSession stop failed: " + ex.GetType().Name);
                        }
                        finally
                        {
                            done.Set();
                        }
                    }, null);
                    done.Wait(1000);
                }
                _guard.Dispose();
            }
        }
    }
}
