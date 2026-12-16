using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CyrFlip
{
    /// <summary>
    /// The running copy's side of the six arranging verbs (ticket CYRFLP-0226): the rule-13 gate has already run in the
    /// dispatcher; the work goes to the pool, so the UI thread and the keyboard hook never wait on another program's window
    /// thread, and a window whose program hangs cannot hold the caller past the verb's bound.
    /// </summary>
    internal sealed partial class CyrFlipContext
    {
        private Task<AppCommandResponse> RunWindowArrangeCommand(AppCommandInvocation invocation)
        {
            WindowArrangeAction? action = AppCommandsWindowArrange.ActionOf(invocation.Spec.Name);
            if (action == null)
                return Done(AppCommandResponse.Refused(AppCommandReasons.UnknownVerb, AppCommandExit.Usage,
                    Localization.Format(T, "Unknown command \"{0}\". Run \"CyrFlip.exe commands\" to see the list.", invocation.Spec.Name)));
            int bound = invocation.Spec.TimeoutMs > 0 ? invocation.Spec.TimeoutMs : 10000;
            var cancel = new CancellationTokenSource(Math.Max(1000, bound - 1000));
            CancellationToken token = cancel.Token;
            var host = new WindowArrangeHost();
            Func<string, string> translate = T;
            WindowArrangeAction verb = action.Value;
            Task<AppCommandResponse> work = Task.Run(() => AppCommandsWindowArrange.Run(invocation, verb, host, translate, token));
            work.ContinueWith(_ => cancel.Dispose(), TaskScheduler.Default);
            return Bounded(work, Math.Max(1000, bound - 500), translate);
        }

        /// <summary>The work's answer, or - when another program's window thread holds it past the bound - the timeout answer; the work is left to finish alone.</summary>
        private static async Task<AppCommandResponse> Bounded(Task<AppCommandResponse> work, int boundMs, Func<string, string> T)
        {
            Task finished = await Task.WhenAny(work, Task.Delay(boundMs)).ConfigureAwait(false);
            if (finished == work) return await work.ConfigureAwait(false);
            return AppCommandResponse.Failed(AppCommandReasons.Timeout, AppCommandExit.NotProven,
                T("CyrFlip did not answer in time. It may still be working."));
        }

        /// <summary>The live desktop behind the arranging verbs: the window walk and probes the window verbs share, and <see cref="WindowArranger"/>.</summary>
        internal sealed class WindowArrangeHost : IWindowArrangeCommandHost
        {
            public IReadOnlyList<DesktopWindowInfo> VisibleWindows() => CyrFlipContext.VisibleWindows();

            public bool IsWindowElevated(IntPtr window) => CyrFlipContext.IsWindowElevated(window);

            public IReadOnlyList<ScreenArea> Screens() => WindowArranger.Screens();

            public WindowGeometry? Measure(IntPtr window) => WindowArranger.Measure(window);

            public WindowGeometry? SetState(IntPtr window, WindowShowRequest request) => WindowArranger.SetState(window, request);

            public FrontResult BringToFront(IntPtr window) => WindowArranger.BringToFront(window);

            public WindowGeometry? Place(IntPtr window, PlaceTarget target, CancellationToken token)
                => WindowArranger.Place(window, target, token);

            public CloseOutcome Close(IntPtr window, int timeoutMs, CancellationToken token)
                => WindowArranger.Close(window, timeoutMs, token);
        }
    }
}
