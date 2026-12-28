using System.Threading.Tasks;
#if !NETFRAMEWORK
using Sza.ScheduledKit;
#endif

namespace CyrFlip
{
    /// <summary>The running copy's side of the schedule verbs (ticket CYRFLP-0258).</summary>
    internal sealed partial class CyrFlipContext
    {
        private Task<AppCommandResponse> RunScheduleCommand(AppCommandInvocation invocation, string workingDir)
        {
#if NETFRAMEWORK
            return Done(AppCommandsSchedule.NotInThisEdition(T));
#else
            if (AppCommandsSchedule.IsServiceVerb(invocation.Spec.Name))
            {
                EnsureScheduledHost();
                return Done(AppCommandsSchedule.RunService(invocation, T));
            }
            if (!_config.ScheduledWorkerEnabled) return Done(AppCommandsSchedule.Off(T));
            if (invocation.Spec.Name == AppCommandsSchedule.OpenVerb)
                return Done(OpenScheduleFromCommand(invocation, workingDir));
            if (AppCommandsSchedule.IsRead(invocation.Spec.Name))
            {
                if (_scheduledSession != null)
                    return Done(AppCommandsSchedule.Bounded(AppCommandsSchedule.Read(invocation, _scheduledSession, T), T));
                // The worker did not start: the list is still readable.
                EnsureScheduledHost();
                return Done(AppCommandsSchedule.Bounded(
                    AppCommandsSchedule.ReadDormant(invocation, _config.UiLanguage, T, installHost: false), T));
            }
            ApplyScheduledWorker();
            ScheduledKitSession? session = _scheduledSession;
            if (session == null)
                return Done(AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                    T("The command failed. The log bundle on the About page has the details.")));
            return AppCommandsSchedule.ChangeAsync(invocation, workingDir, session, T);
#endif
        }
    }
}
