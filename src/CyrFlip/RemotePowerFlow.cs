using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace CyrFlip
{
    /// <summary>
    /// The in-flight power request of REMOTE-CONTROL rule 12's narrow out-of-band exception (ticket CYRFLP-0156): the
    /// listener holds one of these from the moment a <c>device-power</c> request's turn starts until its answer is
    /// known, and while it stands a <c>device power-cancel</c> frame is admitted and processed out of band, and a
    /// duplicate of the same <c>(controller, requestId)</c> waits on this very wait for the single final answer.
    /// </summary>
    internal sealed class RemotePowerWait
    {
        public RemotePowerWait(string key) { Key = key; }
        /// <summary><c>entryId|controller|requestId</c> - the ring key of the request this wait belongs to.</summary>
        public string Key { get; }
        private readonly ManualResetEventSlim _cancelled = new ManualResetEventSlim(false);
        public void Cancel() => _cancelled.Set();
        public bool IsCancelled => _cancelled.IsSet;
    }

    /// <summary>
    /// What the listener hands a decided <c>device-power</c> request (ticket CYRFLP-0156): the entry and the controller
    /// whose grant rule 22's re-check reads before the OS is touched, and the wait <c>device power-cancel</c> stops.
    /// </summary>
    internal sealed class RemotePowerGuard
    {
        public string EntryId { get; set; } = "";
        public string DeviceId { get; set; } = "";
        public bool PersonalVerifiedMember { get; set; }
        public RemotePowerWait? Wait { get; set; }
    }

    /// <summary>
    /// The power path of REMOTE-CONTROL rule 22 (0.13, ticket CYRFLP-0156): the inclusive countdown
    /// <c>effectiveWait = max(15, delaySeconds)</c> with the window of `WINDOW.md` 5b in its final 15 seconds, every
    /// cancel path (the button, out-of-band <c>device power-cancel</c>, the input of a person present at the device),
    /// the rules 8 and 9 re-check before the OS call, and the strictly non-forced Windows outcomes of rule 22 -
    /// <c>lock</c>/<c>screen-off</c> answer <c>done</c> or <c>failed</c>, <c>sleep</c>/<c>hibernate</c> verify capability
    /// first and then flush <c>accepted</c> before <c>SetSuspendState(bForce = FALSE)</c>, and <c>restart</c>/<c>shutdown</c>
    /// are submitted without any force flag and observed for a veto for 15 seconds. Never <c>EWX_FORCE</c>, never
    /// <c>EWX_FORCEIFHUNG</c>: an application with unsaved work vetoes, and that veto is the honest answer.
    /// </summary>
    internal static class RemotePowerFlow
    {
        /// <summary>How often the wait loop looks at the clock and the input (a person present cancels at once).</summary>
        private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(250);
        /// <summary>The grace before input counts: the person who just typed the command or answered a consent is not "arriving".</summary>
        private const int InputGraceSeconds = 3;

        /// <summary>The action of a power verb in the product's words - an English key <see cref="Localization"/> translates.</summary>
        internal static string ActionWord(string verb)
        {
            switch (verb)
            {
                case "device lock": return "lock";
                case "device screen-off": return "turn the screen off";
                case "device sleep": return "sleep";
                case "device hibernate": return "hibernate";
                case "device restart": return "restart";
                default: return "shut down";
            }
        }

        /// <summary>
        /// Runs one power verb through the whole of rule 22. Blocks for <c>effectiveWait</c> - the listener's one worker
        /// holds the request's turn (rule 12: only <c>device power-cancel</c> jumps the queue), a local caller runs this
        /// on a pool task. <paramref name="wait"/> is the listener's out-of-band handle; <paramref name="stillPermitted"/>
        /// re-checks rules 8 and 9 before the OS is touched (a remote request only; null locally).
        /// </summary>
        internal static AppCommandResponse Run(AppCommandInvocation invocation, RemotePowerWords words, RemotePowerWait? wait,
            Func<bool>? stillPermitted, SynchronizationContext? ui, string uiLanguage, Func<string, string> T)
        {
            string verb = invocation.Spec.Name;
            int delay = DelaySeconds(invocation);
            if (delay < 0)
                return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    T("--delay-seconds is outside 0 to 600."));
            int effective = RemoteControl.EffectiveWaitSeconds(delay);
            words.RequesterName = words.RequesterName.Length > 0 ? words.RequesterName : Environment.MachineName;
            words.ActionWord = ActionWord(verb);
            words.EndsAtUtc = DateTime.UtcNow.AddSeconds(effective);

            if (wait != null && wait.IsCancelled) // cancelled out of band before the turn even opened the wait
                return Cancelled(T);

            DateTime started = DateTime.UtcNow;
            CountdownWindow? window = null;
            try
            {
                while (true)
                {
                    DateTime now = DateTime.UtcNow;
                    double left = (words.EndsAtUtc - now).TotalSeconds;
                    if (left <= 0) break;
                    if (wait != null && wait.IsCancelled) return Cancelled(T);
                    if (window != null && window.Cancelled.IsSet) return Cancelled(T);
                    // A person present at the device outranks a granted controller (rule 22): input after the grace cancels.
                    int idle = DeviceInterop.IdleSeconds();
                    if ((now - started).TotalSeconds > InputGraceSeconds && idle < (now - started).TotalSeconds - InputGraceSeconds)
                        return Cancelled(T);
                    if (window == null && left <= RemoteControl.PowerFloorSeconds)
                        window = ShowCountdown(ui, uiLanguage, words, wait);
                    System.Threading.Tasks.Task.Delay(Poll).Wait();
                }
            }
            finally
            {
                if (window != null) CloseWindow(ui, window);
            }

            if (wait != null && wait.IsCancelled) return Cancelled(T);
            if (stillPermitted != null && !stillPermitted())
                return AppCommandResponse.Refused(RemoteControl.NotPermitted, AppCommandExit.Permission,
                    "This device may no longer ask for this kind of command.");

            switch (verb)
            {
                case "device lock":
                    return DeviceInterop.LockWorkStation()
                        ? AppCommandResponse.Done("Done.")
                        : Failed(T("Windows refused to lock the session."));
                case "device screen-off":
                    return DeviceInterop.MonitorPower(2)
                        ? AppCommandResponse.Done("Done.")
                        : Failed(T("Windows refused to turn the screen off."));
                case "device sleep":
                case "device hibernate":
                    return Suspend(verb == "device hibernate", T);
                default:
                    return EndSession(verb == "device restart", T, ui);
            }
        }

        /// <summary><c>--delay-seconds</c> of a power verb: 0 to 600; -1 when it names no number in range.</summary>
        internal static int DelaySeconds(AppCommandInvocation invocation)
        {
            string? raw = invocation.Option("delay-seconds");
            if (raw == null) return 0;
            if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int delay) || delay < 0
                || delay > RemoteControl.MaxPowerDelaySeconds) return -1;
            return delay;
        }

        private static AppCommandResponse Cancelled(Func<string, string> T)
            => AppCommandResponse.Refused(RemoteControl.PowerCancelled, AppCommandExit.Cancelled,
                T("The power action was cancelled."));

        private static AppCommandResponse Failed(string message)
            => AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed, message);

        /// <summary>
        /// <c>sleep</c> and <c>hibernate</c> (rule 22): capability first - a machine that cannot suspend answers
        /// <c>failed</c> and suspends nothing; otherwise the answer flushes <c>accepted</c> and the suspend itself
        /// runs once the answer has reached the caller (<see cref="AppCommandResponse.AfterSent"/>) - a sleeping
        /// device sends no final line.
        /// </summary>
        private static AppCommandResponse Suspend(bool hibernate, Func<string, string> T)
        {
            bool capable = hibernate ? DeviceInterop.IsPwrHibernateAllowed() : DeviceInterop.IsPwrSuspendAllowed();
            if (!capable)
                return Failed(hibernate
                    ? T("Hibernation is off or unsupported on this device.")
                    : T("This device cannot sleep."));
            var response = AppCommandResponse.Accepted(T("Accepted; the device is suspending."));
            response.AfterSent = () => DeviceInterop.SetSuspendState(hibernate, force: false, wakeupEventDisabled: false);
            return response;
        }

        /// <summary>
        /// OS boundary for <c>device restart</c> and <c>device shutdown</c> (REMOTE-CONTROL 0.17 rule 22): lets unit
        /// tests verify last-application shutdown priority, probe-before-submit order, <c>data.returns</c>, and
        /// <c>data.blockedBy</c> without calling <c>ExitWindowsEx</c>.
        /// </summary>
        internal interface IEndSessionObserver : IDisposable
        {
            bool ObserveEnded(TimeSpan bound);
        }

        internal interface IEndSessionOs
        {
            bool SetLastAppShutdownLevel(uint level);
            bool EnableShutdownPrivilege();
            IEndSessionObserver? BeginObserve(SynchronizationContext? ui);
            bool ExitWindows(bool restart);
            string? QueryBlockingApplication();
            string? DetectRestartReturns();
        }

        private sealed class WindowsEndSessionOs : IEndSessionOs
        {
            public static readonly WindowsEndSessionOs Instance = new WindowsEndSessionOs();
            public bool SetLastAppShutdownLevel(uint level) => DeviceInterop.TrySetLastAppShutdownLevel(level);
            public bool EnableShutdownPrivilege() => DeviceInterop.TryEnableShutdownPrivilege();
            public IEndSessionObserver? BeginObserve(SynchronizationContext? ui) => ProbeOnUi(ui);
            public bool ExitWindows(bool restart)
                => DeviceInterop.ExitWindowsEx(restart ? DeviceInterop.EwxRestartWindows : DeviceInterop.EwxShutdown, IntPtr.Zero);
            public string? QueryBlockingApplication() => DeviceInterop.QueryShutdownBlocker();
            public string? DetectRestartReturns() => DeviceInterop.DetectRestartReturns();
        }

        /// <summary>Validates a <c>device restart</c> return token (<c>by-itself</c> or <c>after-sign-in</c>); null when unknown.</summary>
        internal static string? NormalizeRestartReturns(string? value)
        {
            if (string.Equals(value, RemoteControl.RestartReturnsByItself, StringComparison.Ordinal))
                return RemoteControl.RestartReturnsByItself;
            if (string.Equals(value, RemoteControl.RestartReturnsAfterSignIn, StringComparison.Ordinal))
                return RemoteControl.RestartReturnsAfterSignIn;
            return null;
        }

        private static string? CleanBlocker(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string cleaned = RemoteCommandsLog.Clean(raw, 120);
            return cleaned == "?" || cleaned.Length == 0 ? null : cleaned;
        }

        /// <summary>
        /// <c>restart</c> and <c>shutdown</c> (REMOTE-CONTROL 0.17 rule 22): sets last-application shutdown priority
        /// (<c>0x100</c>..`0x1FF` via <c>SetProcessShutdownParameters</c>) and opens the <c>WM_ENDSESSION</c> probe
        /// before calling non-forced <c>ExitWindowsEx</c>. <c>WM_ENDSESSION(TRUE)</c> flushes a best-effort
        /// <c>accepted</c> (with additive <c>data.returns</c> on <c>device restart</c> when known); a veto or a
        /// 15-second timeout answers <c>failed</c> with additive <c>data.blockedBy</c> when Windows reports the
        /// blocking application and forces nothing (programs already closed by Windows stay closed).
        /// </summary>
        internal static AppCommandResponse EndSession(bool restart, Func<string, string> T, SynchronizationContext? ui, IEndSessionOs? os = null)
        {
            IEndSessionOs boundary = os ?? WindowsEndSessionOs.Instance;
            if (!boundary.SetLastAppShutdownLevel(DeviceInterop.ShutdownLevelLastApp))
                return Failed(T("Windows refused the request."));
            if (!boundary.EnableShutdownPrivilege())
                return Failed(T("Windows refused the request."));
            IEndSessionObserver? probe = boundary.BeginObserve(ui);
            if (probe == null) return Failed(T("Windows refused the request."));
            using (probe)
            {
                if (!boundary.ExitWindows(restart))
                    return Failed(T("Windows refused the request."));
                bool ending = probe.ObserveEnded(TimeSpan.FromSeconds(RemoteControl.EndSessionObserveSeconds));
                if (ending)
                {
                    Dictionary<string, object>? data = null;
                    if (restart)
                    {
                        string? returns = NormalizeRestartReturns(boundary.DetectRestartReturns());
                        if (returns != null)
                            data = new Dictionary<string, object>(StringComparer.Ordinal) { ["returns"] = returns };
                    }
                    return AppCommandResponse.Accepted(T("Accepted; the session is ending."), data);
                }
                string? blockedBy = CleanBlocker(boundary.QueryBlockingApplication());
                string message = blockedBy != null
                    ? Localization.Format(T, "An application ({0}) did not agree to close, so nothing was forced; programs that Windows already closed stay closed.", blockedBy)
                    : T("An application did not agree to close, so nothing was forced; programs that Windows already closed stay closed.");
                AppCommandResponse failed = Failed(message);
                if (blockedBy != null)
                    failed.Data = new Dictionary<string, object>(StringComparer.Ordinal) { ["blockedBy"] = blockedBy };
                return failed;
            }
        }

        // ---- the two windows, both on the UI thread ----

        private sealed class CountdownWindow
        {
            public RemotePowerCountdown? Form;
            public RemotePowerWait? Wait; // null for a local run: the button cancels through the event below
            public ManualResetEventSlim Cancelled = new ManualResetEventSlim(false);
        }

        /// <summary>Shows the 5b window as the final 15 seconds open; the wait loop closes it when the wait ends.</summary>
        private static CountdownWindow? ShowCountdown(SynchronizationContext? ui, string uiLanguage, RemotePowerWords words, RemotePowerWait? wait)
        {
            if (ui == null) return null;
            var holder = new CountdownWindow { Wait = wait };
            var ready = new ManualResetEventSlim(false);
            ui.Post(_ =>
            {
                try
                {
                    holder.Form = new RemotePowerCountdown(uiLanguage, words, () =>
                    {
                        holder.Cancelled.Set();
                        wait?.Cancel();
                    });
                    holder.Form.Show();
                }
                catch (Exception ex) when (ex is InvalidOperationException || ex is ArgumentException || ex is System.ComponentModel.Win32Exception)
                {
                    RemoteCommandsLog.Fault("power-countdown", ex);
                }
                finally { ready.Set(); }
            }, null);
            ready.Wait(TimeSpan.FromSeconds(5));
            return holder.Form != null ? holder : null;
        }

        private static void CloseWindow(SynchronizationContext? ui, CountdownWindow window)
        {
            ui?.Post(_ => window.Form?.Dismiss(), null);
            window.Cancelled.Dispose();
        }

        /// <summary>The hidden top-level window that observes <c>WM_ENDSESSION</c>, created on the UI thread (rule 22).</summary>
        private sealed class ProbeRequest { public RemoteEndSessionProbe? Probe; public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false); }

        private static RemoteEndSessionProbe? ProbeOnUi(SynchronizationContext? ui)
        {
            if (ui == null) return null;
            var request = new ProbeRequest();
            ui.Post(_ =>
            {
                try { request.Probe = new RemoteEndSessionProbe(); }
                catch (Exception ex) when (ex is InvalidOperationException || ex is ArgumentException || ex is System.ComponentModel.Win32Exception)
                {
                    RemoteCommandsLog.Fault("end-session-probe", ex);
                }
                finally { request.Done.Set(); }
            }, null);
            request.Done.Wait(TimeSpan.FromSeconds(5));
            return request.Probe;
        }
    }

    /// <summary>
    /// A hidden <b>top-level</b> window that observes <c>WM_ENDSESSION</c> for the bounded veto observation of
    /// REMOTE-CONTROL rule 22 - top-level because those messages go only to top-level windows, and
    /// <c>WS_EX_TOOLWINDOW</c> so it stays off Alt+Tab. Lives on the UI thread, which pumps it.
    /// </summary>
    internal sealed class RemoteEndSessionProbe : NativeWindow, RemotePowerFlow.IEndSessionObserver
    {
        internal const int WM_ENDSESSION = 0x0016;
        private const int WS_EX_TOOLWINDOW = 0x00000080;

        private readonly ManualResetEventSlim _signalled = new ManualResetEventSlim(false);
        private bool _ending;

        public RemoteEndSessionProbe()
        {
            var parameters = new CreateParams
            {
                Caption = "CyrFlipEndSessionProbe",
                Style = unchecked((int)0x80000000), // WS_POPUP
                ExStyle = WS_EX_TOOLWINDOW,
                X = 0, Y = 0, Width = 0, Height = 0,
                Parent = IntPtr.Zero,
            };
            CreateHandle(parameters);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_ENDSESSION)
            {
                _ending = m.WParam != IntPtr.Zero;
                _signalled.Set();
            }
            base.WndProc(ref m);
        }

        /// <summary>Waits the bound for <c>WM_ENDSESSION</c>: true when the session is ending (wParam TRUE).</summary>
        public bool ObserveEnded(TimeSpan bound) => _signalled.Wait(bound) && _ending;

        public void Dispose()
        {
            if (Handle != IntPtr.Zero) DestroyHandle();
            _signalled.Dispose();
        }
    }
}
