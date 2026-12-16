using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CyrFlip
{
    /// <summary>
    /// Running-copy adapter for the five <c>record *</c> verbs (ticket CYRFLP-0229).
    /// </summary>
    internal sealed partial class CyrFlipContext
    {
        private ScreenRecorder? _screenRecorder;

        private ScreenRecorder EnsureScreenRecorder()
        {
            if (_screenRecorder == null)
                _screenRecorder = new ScreenRecorder(_ui);
            return _screenRecorder;
        }

        private Task<AppCommandResponse> RunRecordCommand(AppCommandInvocation invocation, string workingDir)
        {
            RecordAction? action = AppCommandsRecord.ActionOf(invocation.Spec.Name);
            if (action == null)
                return Done(AppCommandResponse.Refused(AppCommandReasons.UnknownVerb, AppCommandExit.Usage,
                    Localization.Format(T, "Unknown command \"{0}\". Run \"CyrFlip.exe commands\" to see the list.", invocation.Spec.Name)));

            int bound = invocation.Spec.TimeoutMs > 0 ? invocation.Spec.TimeoutMs : 30000;
            var cancel = new CancellationTokenSource(Math.Max(1000, bound - 1000));
            CancellationToken token = cancel.Token;
            var host = new RecordCommandHost(EnsureScreenRecorder());
            Func<string, string> translate = T;
            RecordAction verb = action.Value;

            Task<AppCommandResponse> work = Task.Run(() =>
                AppCommandsRecord.Run(invocation, verb, workingDir, host, translate, token));
            work.ContinueWith(_ => cancel.Dispose(), TaskScheduler.Default);
            return Bounded(work, Math.Max(1000, bound - 500), translate);
        }

        private sealed class RecordCommandHost : IRecordCommandHost
        {
            private readonly ScreenRecorder _recorder;

            public RecordCommandHost(ScreenRecorder recorder)
            {
                _recorder = recorder;
            }

            public ScreenshotSaver Saver { get; } = new ScreenshotSaver();

            public bool IsRemote(string path) => LaunchTargets.IsRemotePath(path);

            public IReadOnlyList<DesktopWindowInfo> VisibleWindows() => CyrFlipContext.VisibleWindows();

            public bool IsWindowElevated(IntPtr window) => CyrFlipContext.IsWindowElevated(window);

            public bool TryStartRecording(RecordingStartPlan plan, out string busyMessage)
                => _recorder.TryStart(plan, out busyMessage);

            public RecordStatusSnapshot GetStatus() => _recorder.GetStatus();

            public Task<RecordSessionOutcome?> StopRecordingAsync(CancellationToken token)
                => _recorder.StopAsync(token);

            public Task<RecordSessionOutcome?> WaitRecordingAsync(CancellationToken token)
                => _recorder.WaitAsync(token);
        }
    }
}
