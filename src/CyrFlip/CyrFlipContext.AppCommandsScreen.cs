using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CyrFlip
{
    /// <summary>
    /// Live host, countdown timer, tray news notice, and crash-recovery lifecycle for <c>screen list</c>,
    /// <c>screen look</c>, and <c>screen restore</c> (ticket CYRFLP-0232). Windows setting writes and
    /// <c>WM_SETTINGCHANGE</c> broadcasts run on pool threads so the UI/keyboard-hook thread never stalls.
    /// </summary>
    internal sealed partial class CyrFlipContext
    {
        private readonly DesktopLookManager _desktopLook = DesktopLookManager.CreateDefault();
        private System.Windows.Forms.Timer? _desktopLookTimer;
        private DateTime? _desktopLookExpiresUtc;
        private int _desktopLookExpiring;
        private bool _desktopLookRecoveredAtStartup;

        /// <summary>
        /// Runs at the very start of <see cref="CyrFlipContext"/> before <see cref="ThemeManager.Initialize"/> so a
        /// desktop look left behind by a killed process or power cut is put back before CyrFlip paints itself.
        /// </summary>
        private void RestorePendingDesktopLookOnStartup()
        {
            try
            {
                if (!DesktopLookStore.Default.Exists) return;
                ScreenRestoreOutcome restored = _desktopLook.RestoreIfPending();
                if (restored.Restored)
                {
                    _desktopLookRecoveredAtStartup = true;
                    LauncherLog.Log("screen-look: restored earlier desktop look after unexpected exit");
                }
            }
            catch (Exception ex)
            {
                LauncherLog.Log("screen-look: startup restore failed: " + ex.GetType().Name);
            }
        }

        private void ShowDesktopLookRecoveryNoticeIfNeeded()
        {
            if (!_desktopLookRecoveredAtStartup) return;
            _desktopLookRecoveredAtStartup = false;
            ShowTrayBalloon(4000, "CyrFlip", T("The earlier desktop look is back."), ToolTipIcon.Info);
        }

        private Task<AppCommandResponse> RunScreenCommand(AppCommandInvocation invocation)
        {
            Func<string, string> translate = T;
            switch (invocation.Spec.Name)
            {
                case AppCommandsScreen.ListVerb:
                    return Task.Run(() => AppCommandsScreen.ScreenList(invocation, OneShotScreenListHost.Instance, translate));
                case AppCommandsScreen.LookVerb:
                    return Task.Run(() => AppCommandsScreen.ScreenLook(invocation, new LiveScreenLookHost(this), translate));
                default:
                    return Task.Run(() => AppCommandsScreen.ScreenRestore(new LiveScreenLookHost(this), translate));
            }
        }

        private void ArmDesktopLookTimer(DateTime expiresUtc, string noticeSummary)
        {
            if (_disposed) return;
            StopDesktopLookTimer();
            _desktopLookExpiresUtc = expiresUtc;
            var timer = new System.Windows.Forms.Timer { Interval = 1000 };
            timer.Tick += (_, _) => OnDesktopLookTimerTick();
            timer.Start();
            _desktopLookTimer = timer;

            ThemeManager.OnSystemSignal();
            string untilLocal = expiresUtc.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
            ShowTrayBalloon(4000, "CyrFlip",
                Localization.Format(T, "Temporary desktop look ({0}) until {1}.", noticeSummary, untilLocal),
                ToolTipIcon.Info);
        }

        private void OnDesktopLookTimerTick()
        {
            DateTime? ends = _desktopLookExpiresUtc;
            if (ends == null || DateTime.UtcNow < ends.Value) return;
            if (Interlocked.CompareExchange(ref _desktopLookExpiring, 1, 0) != 0) return;

            StopDesktopLookTimer();
            Task.Run(() =>
            {
                try
                {
                    ScreenRestoreOutcome outcome = _desktopLook.RestoreIfPending();
                    if (outcome.Restored)
                    {
                        LauncherLog.Log("screen-look: timer expired, earlier desktop look restored");
                        _ui?.Post(_ =>
                        {
                            if (_disposed) return;
                            ThemeManager.OnSystemSignal();
                            ShowTrayBalloon(4000, "CyrFlip", T("The earlier desktop look is back."), ToolTipIcon.Info);
                        }, null);
                    }
                }
                catch (Exception ex)
                {
                    LauncherLog.Log("screen-look: timer restore failed: " + ex.GetType().Name);
                }
                finally
                {
                    Interlocked.Exchange(ref _desktopLookExpiring, 0);
                }
            });
        }

        private void StopDesktopLookTimer()
        {
            _desktopLookExpiresUtc = null;
            if (_desktopLookTimer == null) return;
            _desktopLookTimer.Stop();
            _desktopLookTimer.Dispose();
            _desktopLookTimer = null;
        }

        private void RestoreDesktopLookSynchronously()
        {
            try
            {
                if (!DesktopLookStore.Default.Exists) return;
                if (_desktopLook.RestoreIfPending().Restored)
                    LauncherLog.Log("screen-look: restored earlier desktop look on exit");
            }
            catch (Exception ex)
            {
                LauncherLog.Log("screen-look: exit restore failed: " + ex.GetType().Name);
            }
        }

        private void DisposeDesktopLook()
        {
            StopDesktopLookTimer();
            RestoreDesktopLookSynchronously();
        }

        private sealed class LiveScreenLookHost : IScreenLookCommandHost
        {
            private readonly CyrFlipContext _owner;

            public LiveScreenLookHost(CyrFlipContext owner) { _owner = owner; }

            public ScreenLookOutcome ApplyTemporaryLook(DesktopLookRequest request, string noticeSummary)
            {
                ScreenLookOutcome outcome = _owner._desktopLook.ApplyTemporary(request, DateTime.UtcNow);
                _owner._ui?.Post(_ => _owner.ArmDesktopLookTimer(outcome.ExpiresUtc, noticeSummary), null);
                return outcome;
            }

            public ScreenRestoreOutcome RestoreDesktopLook()
            {
                ScreenRestoreOutcome outcome = _owner._desktopLook.RestoreIfPending();
                _owner._ui?.Post(_ =>
                {
                    if (_owner._disposed) return;
                    _owner.StopDesktopLookTimer();
                    if (outcome.Restored)
                    {
                        ThemeManager.OnSystemSignal();
                        _owner.ShowTrayBalloon(4000, "CyrFlip", _owner.T("The earlier desktop look is back."), ToolTipIcon.Info);
                    }
                }, null);
                return outcome;
            }
        }

        /// <summary>One-shot host for <c>screen list</c> (looking verb, <c>forward: never</c>).</summary>
        internal sealed class OneShotScreenListHost : IScreenListCommandHost
        {
            public static readonly OneShotScreenListHost Instance = new OneShotScreenListHost();
            public ScreenSnapshot ReadSnapshot() => ScreenInfoProbe.ReadSnapshot();
        }

        /// <summary>One-shot host for <c>screen restore</c> when CyrFlip is not running (e.g. after a crash).</summary>
        internal sealed class OneShotScreenRestoreHost : IScreenLookCommandHost
        {
            public static readonly OneShotScreenRestoreHost Instance = new OneShotScreenRestoreHost();

            public ScreenLookOutcome ApplyTemporaryLook(DesktopLookRequest request, string noticeSummary)
                => throw new InvalidOperationException("screen look requires a running copy of CyrFlip.");

            public ScreenRestoreOutcome RestoreDesktopLook()
                => DesktopLookManager.CreateDefault().RestoreIfPending();
        }
    }
}
