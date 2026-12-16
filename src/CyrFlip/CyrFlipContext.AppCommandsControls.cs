using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace CyrFlip
{
    /// <summary>
    /// The running copy's side of the eight control actions (ticket CYRFLP-0225): the rule-13 gate has already run in the
    /// dispatcher; the work goes to the pool, so the UI thread and the keyboard hook never wait on another program's
    /// UI Automation provider. <c>control wait</c> is a looking verb and never reaches this copy.
    /// </summary>
    internal sealed partial class CyrFlipContext
    {
        private Task<AppCommandResponse> RunControlCommand(AppCommandInvocation invocation)
        {
            ControlAction? action = AppCommandsControls.ActionOf(invocation.Spec.Name);
            if (action == null)
                return Done(AppCommandResponse.Refused(AppCommandReasons.UnknownVerb, AppCommandExit.Usage,
                    Localization.Format(T, "Unknown command \"{0}\". Run \"CyrFlip.exe commands\" to see the list.", invocation.Spec.Name)));
            int bound = invocation.Spec.TimeoutMs > 0 ? invocation.Spec.TimeoutMs : 10000;
            var cancel = new CancellationTokenSource(Math.Max(1000, bound - 1000));
            CancellationToken token = cancel.Token;
            var host = new ControlCommandHost();
            Func<string, string> translate = T;
            ControlAction verb = action.Value;
            Task<AppCommandResponse> work = Task.Run(() => AppCommandsControls.Act(invocation, verb, host, translate, token));
            work.ContinueWith(_ => cancel.Dispose(), TaskScheduler.Default);
            return work;
        }

        /// <summary>The live desktop behind the control actions: the window walk and probes the window verbs share, and the UI Automation actor.</summary>
        internal sealed class ControlCommandHost : IControlCommandHost, IWindowAllSource
        {
            private static readonly uint Own = unchecked((uint)Process.GetCurrentProcess().Id);

            public IReadOnlyList<DesktopWindowInfo> VisibleWindows() => CyrFlipContext.VisibleWindows();

            public IReadOnlyList<DesktopWindowDetail> AllVisibleWindows(uint? pidFilter = null, string? programFilter = null)
                => DesktopTrayProbe.AllVisibleWindows(pidFilter, programFilter);

            public string ReadDialogText(IntPtr window, CancellationToken token, out string[] buttons)
                => DesktopTrayProbe.ReadDialogText(window, token, out buttons);

            public bool IsWindowElevated(IntPtr window) => CyrFlipContext.IsWindowElevated(window);

            public uint OwnProcessId => Own;

            public ControlTree ReadControls(IntPtr window, CancellationToken token) => WindowUiaActor.ReadControls(window, token);

            public ControlAbilities AbilitiesOf(ControlTree tree, int index) => WindowUiaActor.AbilitiesOf(tree.HandleAt(index));

            public ControlActOutcome Act(ControlTree tree, int index, ControlAction action, string? text, CancellationToken token)
                => WindowUiaActor.Act(tree.HandleAt(index), tree.Controls[index].Kind, action, text, token);

            public WindowControlInfo? Describe(ControlTree tree, int index) => WindowUiaActor.Describe(tree.HandleAt(index));
        }
    }
}
