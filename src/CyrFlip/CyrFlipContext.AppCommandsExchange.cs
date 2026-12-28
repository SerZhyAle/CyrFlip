using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CyrFlip
{
    /// <summary>
    /// Live host for <c>exchange sign-in</c> and <c>exchange sign-out</c> (ticket CYRFLP-0579): runs file and
    /// network I/O on the thread pool while marshaling config/listener updates to the tray UI thread without
    /// opening any dialog.
    /// </summary>
    internal sealed partial class CyrFlipContext
    {
        private const int ExchangeConnectWaitMs = 5000;
        private const int ExchangeConnectPollMs = 50;

        private Task<AppCommandResponse> RunExchangeAccountCommand(AppCommandInvocation invocation, string workingDir)
        {
            int bound = invocation.Spec.TimeoutMs > 0 ? invocation.Spec.TimeoutMs : 60000;
            var cancel = new CancellationTokenSource(Math.Max(1000, bound - 1000));
            IExchangeAccountCommandHost host = new ExchangeAccountCommandHost(this);
            Func<string, string> translate = T;
            Task<AppCommandResponse> work = Task.Run(async () =>
            {
                try
                {
                    return invocation.Spec.Name == AppCommandsExchangeAccount.SignInVerb
                        ? await AppCommandsExchangeAccount.SignInAsync(invocation, workingDir, host, translate, cancel.Token).ConfigureAwait(false)
                        : await AppCommandsExchangeAccount.SignOutAsync(invocation, host, translate, cancel.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return AppCommandResponse.Failed(AppCommandReasons.Timeout, AppCommandExit.NotProven,
                        translate("CyrFlip did not answer in time. It may still be working."));
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    LauncherLog.Log("Command: " + invocation.Spec.Name + " failed: " + ex.GetType().Name);
                    return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                        translate("The command failed. The log bundle on the About page has the details."));
                }
            });
            work.ContinueWith(_ => cancel.Dispose(), TaskScheduler.Default);
            return work;
        }

        private Task<AppCommandResponse> RunExchangePersonalCommand(AppCommandInvocation invocation, string workingDir, uint callerPid)
        {
            int bound = invocation.Spec.TimeoutMs > 0 ? invocation.Spec.TimeoutMs : 60000;
            var cancel = new CancellationTokenSource(Math.Max(1000, bound - 1000));
            IExchangePersonalCommandHost host = new ExchangePersonalCommandHost(this);
            Func<string, string> translate = T;
            Task<AppCommandResponse> work = Task.Run(async () =>
            {
                try
                {
                    switch (invocation.Spec.Name)
                    {
                        case AppCommandsExchangePersonal.LinkVerb:
                            return await AppCommandsExchangePersonal.LinkAsync(invocation, workingDir, host, translate, cancel.Token).ConfigureAwait(false);
                        case AppCommandsExchangePersonal.DevicesVerb:
                            return await AppCommandsExchangePersonal.DevicesAsync(host, translate, cancel.Token).ConfigureAwait(false);
                        case AppCommandsExchangePersonal.DeviceRemoveVerb:
                            return await AppCommandsExchangePersonal.DeviceRemoveAsync(invocation, host, translate, cancel.Token).ConfigureAwait(false);
                        default:
                            return await AppCommandsExchangePersonal.ModeAsync(invocation, callerPid, host, translate, cancel.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    return AppCommandResponse.Failed(AppCommandReasons.Timeout, AppCommandExit.NotProven,
                        translate("CyrFlip did not answer in time. It may still be working."));
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    LauncherLog.Log("Command: " + invocation.Spec.Name + " failed: " + ex.GetType().Name);
                    return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                        translate("The command failed. The log bundle on the About page has the details."));
                }
            });
            work.ContinueWith(_ => cancel.Dispose(), TaskScheduler.Default);
            return work;
        }

        /// <summary>
        /// Live host for local-only <c>exchange link</c>, <c>exchange devices</c>, <c>exchange device-remove</c>,
        /// and <c>exchange mode</c> verbs (CYRFLP-0605).
        /// </summary>
        private sealed class ExchangePersonalCommandHost : IExchangePersonalCommandHost
        {
            private readonly CyrFlipContext _owner;

            public ExchangePersonalCommandHost(CyrFlipContext owner) { _owner = owner; }

            public bool DeclareSchedule => _owner._config.DeclareScheduleCapability;
            public string DefaultDeviceName => ExchangeDeviceName.DefaultName(Environment.MachineName);
            public string CurrentMode => _owner._config.RemoteAccessMode;
            public IExchangeCircleSecretStore CircleSecrets => ExchangeCircleSecrets.Current;
            public ExchangeCircleLinkSession LinkSession => _owner._circleLinkSession;
            public int JoinBoxPollAttempts => AppCommandsExchangePersonal.DefaultJoinBoxPollAttempts;
            public int JoinBoxPollDelayMs => AppCommandsExchangePersonal.DefaultJoinBoxPollDelayMs;

            public long NowUnixSeconds() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            public ExchangeClient CreateClient() => new ExchangeClient();

            public Task<IReadOnlyList<ExchangeAccountEntry>> SnapshotAccountsAsync(CancellationToken ct)
                => OnUiAsync<IReadOnlyList<ExchangeAccountEntry>>(() => _owner._config.ExchangeClipboardAccounts.ToList(), ct);

            public Task<IReadOnlyList<ExchangePeer>> CachedPeersAsync(string entryId, CancellationToken ct)
                => OnUiAsync<IReadOnlyList<ExchangePeer>>(() => _owner._remoteListener?.Peers(entryId) ?? new List<ExchangePeer>(), ct);

            public Task<ExchangePersonalDeviceSnapshot> SnapshotDevicesAsync(CancellationToken ct)
                => OnUiAsync(() => BuildDeviceSnapshot(), ct);

            public Task<(OutputPlan? Plan, AppCommandResponse? Refusal)> ResolveOutFileAsync(
                string target, string workingDir, bool overwrite, Func<string, string> T, CancellationToken ct)
            {
                var saver = new ScreenshotSaver();
                return AppCommandsClipboardExchange.ResolveOut(
                    target, workingDir, overwrite, saver.FileSystem, saver.Budget,
                    p => LaunchTargets.IsRemotePath(p), T, ct);
            }

            public LinkFileWriteOutcome WriteLinkFile(string fullPath, string content, bool overwrite)
                => AppCommandsExchangePersonal.WriteDiskLinkFile(fullPath, content, overwrite);

            public LinkFileReadOutcome ReadLinkFile(string fullPath, long nowUnix, out ExchangeCircleLinkParse parse)
                => AppCommandsExchangePersonal.ReadDiskLinkFile(fullPath, nowUnix, out parse);

            public async Task ActivatePersonalAccountAsync(ExchangeAccountEntry entry, bool isNew, CancellationToken ct)
            {
                await OnUiAsync(() =>
                {
                    if (isNew)
                        _owner.AddOrReplaceAccountEntry(entry);
                    _owner._config.EnableExchangeClipboard = true;
                    _owner._config.RemoteAccessMode = AppConfig.RemoteAccessModePersonal;
                    _owner._config.SaveExchangeAccounts();
                    _owner._config.Save();
                    _owner.OnExchangeClipboardChanged();
                    _owner.EnsureLocalHandoverServer();
                    _owner.RefreshRemoteCommands();
                    _owner.RefreshSettingsState();
                }, ct).ConfigureAwait(false);

                await WaitUntilOnlineAsync(_owner, entry.Id, ct).ConfigureAwait(false);
            }

            public Task SaveAccountsAndRelistAsync(CancellationToken ct)
                => OnUiAsync(() =>
                {
                    _owner._config.SaveExchangeAccounts();
                    _owner._remoteListener?.Relist();
                    _owner.RefreshRemoteSurfaces();
                }, ct);

            public Task ApplyModeChangeAsync(string nextMode, uint callerPid, bool restoredGrants, CancellationToken ct)
                => OnUiAsync(() =>
                {
                    _owner.SetRemoteAccessMode(nextMode);
                    RemoteCommandsLog.ModeChanged(nextMode, callerPid, restoredGrants);
                    string notice = restoredGrants
                        ? _owner.T("Access mode set to Strict. Previous permissions were restored.")
                        : _owner.T("Access mode set to Personal.");
                    _owner.ShowInfoBalloon(6000, notice);
                }, ct);

            public void LogLinkHash(string site, string linkIdHash8)
                => ExchangeClipboardLog.Fault(site + " lid#" + linkIdHash8);

            private ExchangePersonalDeviceSnapshot BuildDeviceSnapshot()
            {
                if (!_owner._config.EnableExchangeClipboard)
                    return new ExchangePersonalDeviceSnapshot { State = "module-off", StreamOnline = false };

                var members = _owner._config.ExchangeClipboardAccounts.Where(e => !e.IsGuest).ToList();
                if (members.Count == 0)
                    return new ExchangePersonalDeviceSnapshot { State = "no-account", StreamOnline = false };

                IReadOnlyDictionary<string, RemoteStreamState> states =
                    _owner._remoteListener?.States() ?? new Dictionary<string, RemoteStreamState>();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var rows = new List<ExchangePersonalDeviceRow>();
                bool anyOnline = false;
                bool anyConnecting = false;
                long nowTicks = DateTime.UtcNow.Ticks;

                foreach (ExchangeAccountEntry entry in members)
                {
                    RemoteStreamState? st = states.TryGetValue(entry.Id, out RemoteStreamState s) ? s : (RemoteStreamState?)null;
                    bool online = !entry.NeedsSignIn && st == RemoteStreamState.Online;
                    if (online) anyOnline = true;
                    else if (st == RemoteStreamState.Connecting || st == RemoteStreamState.Retrying) anyConnecting = true;

                    ExchangeCircleSecret? circle = ExchangeCircleSecrets.Current.Load(entry.Id);
                    bool selfLinked = circle != null && !string.IsNullOrEmpty(circle.CircleId);
                    uint epoch = selfLinked ? circle!.Epoch : 0;

                    if (entry.DeviceId.Length > 0 && seen.Add(entry.DeviceId))
                    {
                        string selfName = entry.DeviceName.Length > 0
                            ? ExchangeDeviceName.NormalizeUserName(entry.DeviceName)
                            : ExchangeDeviceName.NormalizeUserName(Environment.MachineName);
                        if (selfName.Length == 0) selfName = ExchangeDeviceName.FallbackHost;
                        rows.Add(new ExchangePersonalDeviceRow
                        {
                            DeviceId = entry.DeviceId,
                            Name = selfName,
                            Product = ExchangeWire.Product,
                            Online = online,
                            LastSeen = online ? AppCommandsExchangePersonal.FormatTicksUtc(nowTicks) : "",
                            ThisDevice = true,
                            Linked = selfLinked,
                            CircleEpoch = epoch,
                        });
                    }

                    IReadOnlyList<ExchangePeer> verifiedPeers =
                        _owner._remoteListener?.CircleVerifiedPeers(entry.Id) ?? new List<ExchangePeer>();
                    var verifiedIds = new HashSet<string>(
                        verifiedPeers.Select(p => p.DeviceId), StringComparer.Ordinal);
                    IReadOnlyList<ExchangePeer> peers =
                        _owner._remoteListener?.Peers(entry.Id) ?? new List<ExchangePeer>();

                    foreach (ExchangePeer p in peers)
                    {
                        if (string.IsNullOrEmpty(p.DeviceId) || !seen.Add(p.DeviceId)) continue;
                        bool peerLinked = selfLinked && verifiedIds.Contains(p.DeviceId);
                        rows.Add(new ExchangePersonalDeviceRow
                        {
                            DeviceId = p.DeviceId,
                            Name = ExchangeRecipients.NameOf(p),
                            Product = p.Product ?? "",
                            Online = p.Online,
                            LastSeen = AppCommandsExchangePersonal.FormatTicksUtc(p.LastSeenUtcTicks),
                            ThisDevice = false,
                            Linked = peerLinked,
                            CircleEpoch = peerLinked ? epoch : 0,
                        });
                    }
                }

                string state = anyOnline ? "online" : (anyConnecting ? "connecting" : "disconnected");
                return new ExchangePersonalDeviceSnapshot
                {
                    State = state,
                    StreamOnline = anyOnline,
                    Devices = rows,
                };
            }

            private Task OnUiAsync(Action work, CancellationToken ct)
                => OnUiAsync(() => { work(); return true; }, ct);

            private async Task<TResult> OnUiAsync<TResult>(Func<TResult> work, CancellationToken ct)
            {
                SynchronizationContext? ui = _owner._ui;
                if (ui == null || _owner._disposed)
                    throw new ObjectDisposedException(nameof(CyrFlipContext));

                var tcs = new TaskCompletionSource<TResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                using (ct.Register(() => tcs.TrySetCanceled()))
                {
                    ui.Post(_ =>
                    {
                        if (_owner._disposed) { tcs.TrySetCanceled(); return; }
                        try { tcs.TrySetResult(work()); }
                        catch (Exception ex) { tcs.TrySetException(ex); }
                    }, null);
                    return await tcs.Task.ConfigureAwait(false);
                }
            }
        }

        private static async Task WaitUntilOnlineAsync(CyrFlipContext owner, string entryId, CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ExchangeConnectWaitMs && !ct.IsCancellationRequested && !owner._disposed)
            {
                ExchangeCommandListener? listener = owner._remoteListener;
                if (listener == null) return;
                IReadOnlyDictionary<string, RemoteStreamState> states = listener.States();
                if (states.TryGetValue(entryId, out RemoteStreamState state))
                {
                    if (state == RemoteStreamState.Online || state == RemoteStreamState.ServerWithout
                        || state == RemoteStreamState.NeedsSignIn || state == RemoteStreamState.SessionReplaced)
                        return;
                }
                try { await Task.Delay(ExchangeConnectPollMs, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }

        private sealed class ExchangeAccountCommandHost : IExchangeAccountCommandHost
        {
            private readonly CyrFlipContext _owner;

            public ExchangeAccountCommandHost(CyrFlipContext owner) { _owner = owner; }

            public bool DeclareSchedule => _owner._config.DeclareScheduleCapability;
            public string DefaultDeviceName => ExchangeDeviceName.DefaultName(Environment.MachineName);

            public bool TryReadFile(string fullPath, int maxBytes, out string content)
                => AppCommandsExchangeAccount.TryReadDiskFile(fullPath, maxBytes, out content);

            public ExchangeClient CreateClient() => new ExchangeClient();

            public Task<IReadOnlyList<ExchangeAccountEntry>> SnapshotAccountsAsync(CancellationToken ct)
                => OnUiAsync<IReadOnlyList<ExchangeAccountEntry>>(() => _owner._config.ExchangeClipboardAccounts.ToList(), ct);

            public async Task SaveSignedInAccountAsync(ExchangeAccountEntry entry, bool isNew, CancellationToken ct)
            {
                await OnUiAsync(() =>
                {
                    ExchangeAccountEntry? same = ExchangeEnrollment.FindSameIdentity(
                        _owner._config.ExchangeClipboardAccounts, entry.Host, entry.Port, entry.Login);
                    if (isNew && same == null)
                        _owner._config.ExchangeClipboardAccounts.Add(entry);
                    _owner._config.SaveExchangeAccounts();
                    if (!_owner._config.EnableExchangeClipboard)
                        _owner._config.EnableExchangeClipboard = true;
                    _owner.OnExchangeClipboardChanged();
                    _owner.RefreshSettingsState();
                }, ct).ConfigureAwait(false);

                await WaitUntilOnlineAsync(_owner, entry.Id, ct).ConfigureAwait(false);
            }

            public async Task EnsureConnectedAsync(ExchangeAccountEntry entry, CancellationToken ct)
            {
                bool needsStart = await OnUiAsync(() =>
                {
                    if (!_owner._config.EnableExchangeClipboard)
                    {
                        _owner._config.EnableExchangeClipboard = true;
                        _owner.OnExchangeClipboardChanged();
                        _owner.RefreshSettingsState();
                        return true;
                    }
                    return false;
                }, ct).ConfigureAwait(false);

                if (needsStart)
                    await WaitUntilOnlineAsync(_owner, entry.Id, ct).ConfigureAwait(false);
            }

            public Task RemoveAccountsAsync(IReadOnlyList<ExchangeAccountEntry> entries, CancellationToken ct)
                => OnUiAsync(() =>
                {
                    foreach (ExchangeAccountEntry entry in entries)
                    {
                        entry.DeleteSecret();
                        _owner._config.ExchangeClipboardAccounts.Remove(entry);
                    }
                    _owner._config.SaveExchangeAccounts();
                    _owner.OnExchangeClipboardChanged();
                    _owner.RefreshSettingsState();
                }, ct);

            private Task OnUiAsync(Action work, CancellationToken ct)
                => OnUiAsync(() => { work(); return true; }, ct);

            private async Task<TResult> OnUiAsync<TResult>(Func<TResult> work, CancellationToken ct)
            {
                SynchronizationContext? ui = _owner._ui;
                if (ui == null || _owner._disposed)
                    throw new ObjectDisposedException(nameof(CyrFlipContext));

                var tcs = new TaskCompletionSource<TResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                using (ct.Register(() => tcs.TrySetCanceled()))
                {
                    ui.Post(_ =>
                    {
                        if (_owner._disposed) { tcs.TrySetCanceled(); return; }
                        try { tcs.TrySetResult(work()); }
                        catch (Exception ex) { tcs.TrySetException(ex); }
                    }, null);
                    return await tcs.Task.ConfigureAwait(false);
                }
            }
        }
    }
}
