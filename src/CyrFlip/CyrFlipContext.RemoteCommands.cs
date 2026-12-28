using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CyrFlip
{
    /// <summary>
    /// The target of REMOTE-CONTROL in the running copy (tickets CYRFLP-0140 and CYRFLP-0142): the listener's lifetime,
    /// follows the exchange module and the account entries (assumption A1); the switch and the grants it reads; the
    /// External control window of rule 18 (one instance) and the person's confirmation on this PC (rule 10, the prompt of
    /// `WINDOW.md` section 5 mirrored in section T2); and the run of a decided verb through the same dispatcher a local
    /// caller meets, with the local setting of APP-COMMANDS rule 13 left out (REMOTE-CONTROL rule 13: a remote request is
    /// decided by rules 8 to 10 alone).
    /// </summary>
    internal sealed partial class CyrFlipContext
    {
        private ExchangeCommandListener? _remoteListener;
        /// <summary>The controller half of REMOTE-CONTROL rule 25 (ticket CYRFLP-0156): C1 to C3 of the External control window.</summary>
        private RemoteController? _remoteController;
        private volatile bool _remoteListening;
        private volatile IReadOnlyList<RemoteControlGrant> _remoteGrants = new RemoteControlGrant[0];
        /// <summary>The trusted other devices of each entry, as its directory last listed them (UI thread).</summary>
        private readonly Dictionary<string, IReadOnlyList<ExchangePeer>> _remoteControllers =
            new Dictionary<string, IReadOnlyList<ExchangePeer>>(StringComparer.Ordinal);
        private bool _remoteLogHooked;
        private ExternalControlWindow? _externalControl;
        /// <summary>The confirmations open now, oldest first (UI thread).</summary>
        private readonly List<RemoteConsentPending> _remotePending = new List<RemoteConsentPending>();
        private int _remoteConsentIds;
        /// <summary>A remote request was refused while listening was off (REMOTE-CONTROL 0.15 rule 8).</summary>
        private bool _remoteRefusedWhileOff;
        /// <summary>Newly joined <c>e2e-v1</c> devices offered once while listening is on (UI thread).</summary>
        private readonly List<RemoteNewDevicePending> _remoteNewDeviceOffers = new List<RemoteNewDevicePending>();
        private readonly Dictionary<string, IDisposable> _remoteNewDeviceNotices = new Dictionary<string, IDisposable>(StringComparer.Ordinal);

        /// <summary>The entries that hold a resident stream: the module on, a signed-in member entry this build enrolled or active notes sync.</summary>
        internal static List<ExchangeAccountEntry> RemoteCandidates(AppConfig config)
        {
            if (!config.EnableExchangeClipboard) return new List<ExchangeAccountEntry>();
            string? notesEntryId = NotesSyncGate.Live(config) ? NotesSyncGate.Entry(config)?.Id : null;
            return config.ExchangeClipboardAccounts
                .Where(e => !e.IsGuest && !e.NeedsSignIn && e.DeviceId.Length > 0 && e.DeviceKem.Length > 0
                    && (e.CommandCapable || (config.IsPersonalMode && e.CircleCapable) || (notesEntryId != null && string.Equals(e.Id, notesEntryId, StringComparison.Ordinal))))
                .ToList();
        }

        partial void OnRemoteListenerChanged(ExchangeCommandListener? listener);

        /// <summary>Re-reads the switch and the grants and starts or stops the streams; UI thread.</summary>
        private void RefreshRemoteCommands()
        {
            if (_disposed) return;
            _remoteListening = _config.RemoteCommandsListen;
            List<RemoteControlGrant> parsedGrants = RemoteControlGrants.Parse(_config.RemoteCommandGrants, AppCommandManifest.Shipped, out bool migrated);
            if (migrated)
                SaveRemoteGrants(parsedGrants);
            else
                _remoteGrants = parsedGrants;
            // Signing out of a carrier (its account entry is gone) returns its new-devices template to no-access.
            List<RemoteControlGrant> templates = RemoteControlGrants.Parse(_config.RemoteNewDeviceDefaults);
            if (templates.RemoveAll(t => RemoteEntry(t.Entry) == null) > 0)
            {
                _config.RemoteNewDeviceDefaults = RemoteControlGrants.Serialize(templates, AppCommandManifest.Shipped);
                _config.Save();
            }
            List<ExchangeAccountEntry> candidates = RemoteCandidates(_config);
            if (candidates.Count == 0)
            {
                _remoteController?.Dispose();
                _remoteController = null;
                _remoteListener?.Dispose();
                _remoteListener = null;
                UpdateNotesSyncListener(null);
                OnRemoteListenerChanged(null);
            }
            else
            {
                if (_remoteListener == null)
                {
                    _remoteListener = new ExchangeCommandListener(new ExchangeClient(), new RemoteCommandHost(this),
                        AppCommandManifest.Shipped, RemoteControlRingFile.Default())
                    {
                        PersonalModeProvider = () => _config.IsPersonalMode,
                    };
                    WireListenerCircleEvents(_remoteListener);
                    _remoteController = new RemoteController(_remoteListener);
                    UpdateNotesSyncListener(_remoteListener);
                    OnRemoteListenerChanged(_remoteListener);
                    if (!_remoteLogHooked)
                    {
                        _remoteLogHooked = true;
                        RemoteCommandsLog.Written += OnRemoteLogWritten;
                        Task.Run(RemoteCommandsLog.LoadRecentFromFile);
                    }
                }
                _remoteListener.Update(candidates);
            }
            EnsureLocalHandoverServer();
            RefreshRemoteSurfaces();
        }

        /// <summary>The Settings group and the window show one state at every moment (`WINDOW.md` section 2 item 4).</summary>
        private void RefreshRemoteSurfaces()
        {
            RefreshSettingsRemoteCommandsState();
            _externalControl?.RefreshFromSource();
        }

        private void OnRemoteLogWritten() => PostUi(RefreshRemoteSurfaces);

        private void PostUi(Action action)
        {
            SynchronizationContext? ui = _ui;
            if (ui == null || _disposed) return;
            ui.Post(_ => { if (!_disposed) action(); }, null);
        }

        private void DisposeRemoteCommands()
        {
            DisposePersonalAccess();
            if (_remoteLogHooked) RemoteCommandsLog.Written -= OnRemoteLogWritten;
            foreach (RemoteConsentPending pending in _remotePending.ToList()) pending.Answer?.Invoke(false);
            foreach (IDisposable notice in _remoteNewDeviceNotices.Values.ToList()) notice.Dispose();
            _remoteNewDeviceNotices.Clear();
            _remoteNewDeviceOffers.Clear();
            _externalControl?.Dispose();
            _externalControl = null;
            _remoteController?.Dispose();
            _remoteController = null;
            _remoteListener?.Dispose();
            _remoteListener = null;
            UpdateNotesSyncListener(null);
            OnRemoteListenerChanged(null);
        }

        /// <summary>
        /// Opens the External control window, or brings the open one to the front (one instance, `WINDOW.md` section 3);
        /// <paramref name="atDevices"/> scrolls it to T3. The directory is read again, so the window starts current.
        /// </summary>
        internal void ShowExternalControl(bool atDevices = false, bool relist = true)
        {
            if (_disposed) return;
            if (_externalControl == null || _externalControl.IsDisposed)
            {
                var window = new ExternalControlWindow(_config, _config.UiLanguage, RemoteCommandsViewNow);
                window.ListenChanged += on => SetRemoteListening(on, fromSettings: false);
                window.AnswerRefusalOffer = AnswerRefusalOffer;
                window.ApplyGrants = ApplyRemoteGrantUpdates;
                window.OpenExchangeSettings = () => ShowSettings(SettingsPageKey.ExchangeServer);
                window.SignInAgain = SignInAgainForRemote;
                window.PickTarget = PickRemoteTarget;
                window.SendToTarget = SendRemoteCommand;
                window.RemoveDevice = RemoveCircleMember;
                window.OpenLinkScreen = ShowLinkDeviceWindow;
                window.FormClosed += (_, _) => { if (ReferenceEquals(_externalControl, window)) _externalControl = null; };
                _externalControl = window;
                window.Show();
            }
            else
            {
                if (_externalControl.WindowState == FormWindowState.Minimized) _externalControl.WindowState = FormWindowState.Normal;
                _externalControl.RefreshFromSource();
            }
            if (atDevices) _externalControl.ShowDevices();
#if NETFRAMEWORK
            ForegroundActivator.Activate(_externalControl);
#else
            ForegroundActivator.Activate(_externalControl.Handle);
#endif
            if (relist) _remoteListener?.Relist();
        }

        /// <summary>
        /// T1's <c>sign-in</c>: the password dialog of the entry T1 speaks of, at once. With several entries in that state
        /// T1 goes on saying so and the next press takes the next one.
        /// </summary>
        private void SignInAgainForRemote()
        {
            if (_disposed) return;
            ExchangeAccountEntry? entry = RemoteEntry(RemoteCommandsView.SignInEntryId(RemoteCommandsViewNow()));
            if (entry == null) { RefreshRemoteSurfaces(); return; } // signed in elsewhere since the line was drawn
            using (var dlg = new ExchangeAccountDialog(_config.UiLanguage, _config.ExchangeClipboardAccounts, entry,
                declareSchedule: _config.DeclareScheduleCapability))
                if (dlg.ShowDialog(_externalControl) != DialogResult.OK || _disposed) return;
            _config.SaveExchangeAccounts();
            OnExchangeClipboardChanged();
            RefreshSettingsState();
        }

        /// <summary>Rule 9 on a fresh directory: a controller that left it, or whose key changed, loses its grant at once.
        /// In <c>personal</c> mode (rule 35), stored grants and <c>new-devices</c> templates stay untouched on disk for switching back to <c>strict</c>.</summary>
        private void OnRemoteDirectory(string entryId, IReadOnlyList<ExchangePeer> controllers)
        {
            _remoteControllers[entryId] = controllers;
            if (_config.IsPersonalMode)
            {
                OnCircleDirectoryUpdated(entryId);
                RefreshRemoteSurfaces();
                return;
            }
            List<RemoteControlGrant> grants = RemoteControlGrants.Parse(_config.RemoteCommandGrants, AppCommandManifest.Shipped, out bool grantsChanged);
            if (RemoteControlGrants.DropGone(grants, entryId, controllers.Select(c => c.DeviceId).ToList()))
                grantsChanged = true;
            foreach (RemoteControlGrant g in grants.Where(g => g.Entry == entryId))
            {
                ExchangePeer? peer = controllers.FirstOrDefault(c => c.DeviceId == g.DeviceId);
                string name = peer != null ? ExchangeRecipients.NameOf(peer) : g.Name;
                if (name != g.Name) { g.Name = name; grantsChanged = true; }
            }

            // Drop pending new-device offers for controllers that left or already have a grant.
            var liveIds = new HashSet<string>(controllers.Select(c => c.DeviceId), StringComparer.Ordinal);
            foreach (RemoteNewDevicePending offer in _remoteNewDeviceOffers
                .Where(o => o.EntryId == entryId && (!liveIds.Contains(o.DeviceId) || RemoteControlGrants.Find(grants, entryId, o.DeviceId) != null))
                .ToList())
            {
                DismissNewDeviceOffer(offer.EntryId, offer.DeviceId);
            }

            RemoteControlOnboardingState state = RemoteControlOnboardingState.Parse(_config.RemoteControlOnboarding);
            List<RemoteControlGrant> inherited = RemoteControlOnboardingState.InheritNewDevices(
                state, entryId, controllers, grants, RemoteControlGrants.Parse(_config.RemoteNewDeviceDefaults));
            List<ExchangePeer> newlyJoined = RemoteControlOnboardingState.ReconcileDirectory(
                state, entryId, _config.RemoteCommandsListen, controllers, grants,
                out bool initialGranted, out bool stateChanged);

            stateChanged |= inherited.Count > 0;
            if (stateChanged)
                _config.RemoteControlOnboarding = state.Serialize();
            if (grantsChanged || initialGranted || inherited.Count > 0)
            {
                if (SaveRemoteGrants(grants))
                    foreach (RemoteControlGrant g in inherited)
                        NoticeInheritedAccess(g, controllers.FirstOrDefault(c => c.DeviceId == g.DeviceId)?.Product ?? "");
            }
            else if (stateChanged)
                _config.Save();

            foreach (ExchangePeer peer in newlyJoined)
                AddNewDeviceOffer(entryId, peer);

            RefreshRemoteSurfaces();
        }

        private void NoticeInheritedAccess(RemoteControlGrant grant, string product = "")
        {
            var held = new HashSet<string>(grant.Verbs.Keys
                .Select(v => AppCommandManifest.Shipped.Find(v)?.Risk ?? "safe"), StringComparer.Ordinal);
            List<string> classes = RemoteControl.Classes.Where(held.Contains).ToList();
            RemoteCommandsLog.NewDevice(grant.Name, grant.DeviceId, classes, product);
            ShowInfoBalloon(8000, Localization.Format(T, "{0} got the access set for new devices: {1}.",
                RemoteControlWords.CleanName(grant.Name),
                string.Join(", ", classes.Select(c => T(RemoteControlWords.ClassCaption(c))))));
        }

        private bool SaveRemoteGrants(List<RemoteControlGrant> grants, List<RemoteControlGrant>? templates = null)
        {
            string beforeTemplates = _config.RemoteNewDeviceDefaults;
            if (templates != null)
                _config.RemoteNewDeviceDefaults = RemoteControlGrants.Serialize(templates, AppCommandManifest.Shipped);
            string before = _config.RemoteCommandGrants;
            _config.RemoteCommandGrants = RemoteControlGrants.Serialize(grants, AppCommandManifest.Shipped);
            // Quietly: a refused write is rolled back here, so "it will work until restart" would be wrong.
            bool saved = _config.SaveQuietly();
            if (!saved)
            {
                _config.RemoteCommandGrants = before; // the choice shown before it comes back (section 4 T3)
                _config.RemoteNewDeviceDefaults = beforeTemplates;
            }
            _remoteGrants = RemoteControlGrants.Parse(_config.RemoteCommandGrants, AppCommandManifest.Shipped, out _);
            return saved;
        }

        /// <summary>What the window and the Settings group show, built on the UI thread.</summary>
        internal RemoteCommandsView RemoteCommandsViewNow()
        {
            var view = new RemoteCommandsView
            {
                Listening = _config.RemoteCommandsListen,
                PersonalMode = _config.IsPersonalMode,
            };
            bool hasLinkedCircle = false;
            Dictionary<string, RemoteStreamState> states = _remoteListener?.States() ?? new Dictionary<string, RemoteStreamState>();
            List<RemoteControlGrant> grants = RemoteControlGrants.Parse(_config.RemoteCommandGrants);
            List<RemoteControlGrant> templates = RemoteControlGrants.Parse(_config.RemoteNewDeviceDefaults);
            if (_config.EnableExchangeClipboard)
                foreach (ExchangeAccountEntry entry in _config.ExchangeClipboardAccounts.Where(e => !e.IsGuest))
                {
                    ExchangeCircleSecret? circleState = ExchangeCircleSecrets.Current.Load(entry.Id);
                    if (circleState != null && !string.IsNullOrEmpty(circleState.CircleId)) hasLinkedCircle = true;
                    bool serverCircleKnown = entry.Features.Count > 0;
                    var row = new RemoteCommandsEntryView
                    {
                        EntryId = entry.Id, Label = ExchangeClipboardService.LabelOf(entry),
                        ServerCommand = entry.ServerHas(ExchangeWire.FeatureCommand),
                        ServerCircleKnown = serverCircleKnown,
                        ServerCircle = serverCircleKnown && entry.ServerHas(ExchangeWire.FeatureSealed) && entry.ServerHas(ExchangeWire.FeatureCircle),
                    };
                    if (entry.NeedsSignIn || !entry.CommandCapable) row.NeedsSignIn = true;
                    else if (states.TryGetValue(entry.Id, out RemoteStreamState s))
                    {
                        row.State = s;
                        if (s == RemoteStreamState.ServerWithout) row.ServerCommand = false;
                    }
                    IReadOnlyList<ExchangePeer> verifiedPeers = _remoteListener?.CircleVerifiedPeers(entry.Id) ?? new List<ExchangePeer>();
                    var verifiedIds = new HashSet<string>(verifiedPeers.Select(p => p.DeviceId), StringComparer.Ordinal);
                    IReadOnlyList<ExchangePeer> peers = _remoteControllers.TryGetValue(entry.Id, out IReadOnlyList<ExchangePeer>? known)
                        ? known : new List<ExchangePeer>();
                    var ids = new HashSet<string>(StringComparer.Ordinal);
                    foreach (ExchangePeer peer in peers)
                    {
                        ids.Add(peer.DeviceId);
                        RemoteControlGrant? g = RemoteControlGrants.Find(grants, entry.Id, peer.DeviceId);
                        row.Devices.Add(DeviceView(peer.DeviceId, ExchangeRecipients.NameOf(peer), g, peer.Product, peer.Online, peer.LastSeenUtcTicks, peer.CommandCapable, peer.CircleCapable, verifiedIds.Contains(peer.DeviceId)));
                    }
                    if (view.PersonalMode)
                    {
                        // Surface non-circle-v1 directory peers as unlinked rows needing update (no widening).
                        IReadOnlyList<ExchangePeer> allPeers = _remoteListener?.Peers(entry.Id) ?? new List<ExchangePeer>();
                        foreach (ExchangePeer peer in allPeers)
                        {
                            if (peer.DeviceId.Length == 0 || string.Equals(peer.DeviceId, entry.DeviceId, StringComparison.Ordinal)) continue;
                            if (peer.CircleCapable || ids.Contains(peer.DeviceId)) continue;
                            ids.Add(peer.DeviceId);
                            RemoteControlGrant? g = RemoteControlGrants.Find(grants, entry.Id, peer.DeviceId);
                            row.Devices.Add(DeviceView(peer.DeviceId, ExchangeRecipients.NameOf(peer), g, peer.Product, peer.Online, peer.LastSeenUtcTicks, peer.CommandCapable, circleCapable: false, circleVerified: false));
                        }
                    }
                    // a grant whose device the directory has not been read for yet (after a start) is still shown
                    foreach (RemoteControlGrant g in grants.Where(x => x.Entry == entry.Id && !ids.Contains(x.DeviceId)))
                        row.Devices.Add(DeviceView(g.DeviceId, g.Name.Length > 0 ? g.Name : g.DeviceId.Substring(0, Math.Min(6, g.DeviceId.Length)),
                            g, "", false, 0, false));
                    row.NewDevices = DeviceView(RemoteControlAccessTable.NewDevicesId, RemoteControlAccessTable.NewDevicesName,
                        RemoteControlGrants.Find(templates, entry.Id, RemoteControlAccessTable.NewDevicesId), "", false, 0);
                    view.Entries.Add(row);
                }
            view.HasLinkedCircle = hasLinkedCircle;
            view.Pending.AddRange(_remotePending);
            RemoteControlOnboardingState onboarding = RemoteControlOnboardingState.Parse(_config.RemoteControlOnboarding);
            view.OfferFirstSignInAfterRefusal = RemoteControlOnboardingState.CanOfferAfterRefusal(
                onboarding, _config.RemoteCommandsListen, _remoteRefusedWhileOff);
            if (view.Listening) view.PendingNewDevices.AddRange(_remoteNewDeviceOffers);
            view.Log = RemoteCommandsLog.Last();
            RemoteController? controller = _remoteController;
            if (controller != null)
            {
                view.Controller = controller.Snapshot();
                foreach (RemoteCommandsEntryView entryRow in view.Entries)
                {
                    ExchangeAccountEntry? entry = RemoteEntry(entryRow.EntryId);
                    if (entry == null) continue;
                    foreach (RemoteController.RemoteTargetDevice target in controller.TargetsOf(
                                 _remoteListener?.Peers(entryRow.EntryId) ?? new List<ExchangePeer>(), entry.DeviceId))
                        view.Targets.Add(new RemoteTargetRowView { EntryId = entryRow.EntryId, Label = entryRow.Label, Device = target });
                }
            }
            return view;
        }

        private static RemoteCommandsDeviceView DeviceView(string deviceId, string name, RemoteControlGrant? grant, string product, bool online, long lastSeen, bool commandCapable = false, bool circleCapable = false, bool circleVerified = false)
        {
            var device = new RemoteCommandsDeviceView
            {
                DeviceId = deviceId, Name = name, Allowed = grant != null && grant.HasAnyGrant, Product = product, Online = online, LastSeenUtcTicks = lastSeen, CommandCapable = commandCapable,
                CircleCapable = circleCapable, CircleVerified = circleVerified,
            };
            if (grant != null)
            {
                foreach (KeyValuePair<string, string> c in grant.Classes) device.Classes[c.Key] = c.Value;
                foreach (KeyValuePair<string, string> v in grant.Verbs) device.Verbs[v.Key] = v.Value;
            }
            return device;
        }

        /// <summary>New-device offer tick (rules 9 and 10): grants <c>safe</c> <c>always</c> and every other command nothing.</summary>
        internal bool SetRemoteDeviceAllowed(string entryId, string deviceId, string name, bool allowed)
        {
            DismissNewDeviceOffer(entryId, deviceId);
            MarkOnboardingDeviceHandled(entryId, deviceId);
            List<RemoteControlGrant> grants = RemoteControlGrants.Parse(_config.RemoteCommandGrants, AppCommandManifest.Shipped, out _);
            RemoteControlGrant? g = RemoteControlGrants.Find(grants, entryId, deviceId);
            if (!allowed) { if (g != null) grants.Remove(g); }
            else if (g == null) grants.Add(RemoteControlGrant.Ticked(entryId, deviceId, name, AppCommandManifest.Shipped));
            else return true;
            bool saved = SaveRemoteGrants(grants);
            RefreshRemoteSurfaces();
            return saved;
        }

        /// <summary>
        /// Applies per-command grant updates from section T3 (single cell, group row, bulk operation, or undo).
        /// Rolls back on save failure (<c>WINDOW.md</c> section 4 T3).
        /// </summary>
        internal bool ApplyRemoteGrantUpdates(IReadOnlyList<RemoteGrantDeviceUpdate> updates)
        {
            if (updates == null || updates.Count == 0) return true;
            List<RemoteControlGrant> grants = RemoteControlGrants.Parse(_config.RemoteCommandGrants, AppCommandManifest.Shipped, out _);
            List<RemoteControlGrant> templates = RemoteControlGrants.Parse(_config.RemoteNewDeviceDefaults, AppCommandManifest.Shipped, out _);
            foreach (RemoteGrantDeviceUpdate update in updates)
            {
                bool template = update.DeviceId == RemoteControlAccessTable.NewDevicesId;
                if (!template)
                {
                    DismissNewDeviceOffer(update.EntryId, update.DeviceId);
                    MarkOnboardingDeviceHandled(update.EntryId, update.DeviceId);
                }
                List<RemoteControlGrant> store = template ? templates : grants;
                RemoteControlGrant? grant = RemoteControlGrants.Find(store, update.EntryId, update.DeviceId);
                if (update.Verbs.Count == 0)
                {
                    if (grant != null) store.Remove(grant);
                    continue;
                }
                if (grant == null)
                {
                    grant = new RemoteControlGrant { Entry = update.EntryId, DeviceId = update.DeviceId, Name = update.Name };
                    store.Add(grant);
                }
                else
                {
                    grant.Name = update.Name;
                }
                grant.HasExplicitVerbs = true;
                grant.Verbs.Clear();
                foreach (AppCommandSpec spec in AppCommandManifest.Shipped.Commands)
                {
                    if (spec.RemoteConfirm == null) continue;
                    grant.KnownVerbs.Add(spec.Name);
                    if (update.Verbs.TryGetValue(spec.Name, out string? rawConsent))
                    {
                        string? clamped = RemoteControl.ClampConsent(rawConsent, spec.RemoteConfirm);
                        if (clamped != null) grant.Verbs[spec.Name] = clamped;
                    }
                }
                if (grant.Verbs.Count == 0) store.Remove(grant);
                else grant.SyncClassesFromVerbs(AppCommandManifest.Shipped);
            }
            bool saved = SaveRemoteGrants(grants, templates);
            RefreshRemoteSurfaces();
            return saved;
        }

        // ---- the controller half (REMOTE-CONTROL rule 25, `WINDOW.md` C1 to C3)

        /// <summary>
        /// C1's pick (rule 14): remembers the picked target, queries <c>status</c>, <c>exchange status</c>,
        /// <c>device status</c> for C1's state line, and <c>commands</c> (plus <c>--lang</c> when advertised)
        /// for C2's control panel; the window redraws as each answer lands.
        /// </summary>
        private void PickRemoteTarget(string entryId, string deviceId)
        {
            RemoteController? controller = _remoteController;
            ExchangeAccountEntry? entry = RemoteEntry(entryId);
            if (controller == null || entry == null || _disposed) return;
            string savedTarget = entryId + "|" + deviceId;
            if (!string.Equals(_config.ExternalControlTarget, savedTarget, StringComparison.Ordinal))
            {
                _config.ExternalControlTarget = savedTarget;
                _config.SaveExternalControlWindow();
            }
            controller.Choose(entryId, deviceId);
            RefreshRemoteSurfaces();
            ExchangeAccountEntry captured = entry;
            string langCode = Localization.CodeOf(_config.UiLanguage);
            _ = Task.Run(async () =>
            {
                try
                {
                    ExchangePeer? target = RemotePeer(entryId, deviceId);
                    if (target == null) return;
                    await controller.SendAsync(captured, target, "status", null, recordInHistory: false, commandsLang: null).ConfigureAwait(false);
                    PostUi(RefreshRemoteSurfaces);

                    target = RemotePeer(entryId, deviceId) ?? target;
                    if (controller.NeedsCommandsFetch(deviceId, langCode))
                    {
                        await FetchCommandsAsync(controller, captured, target, langCode).ConfigureAwait(false);
                        PostUi(RefreshRemoteSurfaces);
                    }

                    target = RemotePeer(entryId, deviceId) ?? target;
                    await controller.SendAsync(captured, target, "exchange status", null, recordInHistory: false, commandsLang: null).ConfigureAwait(false);
                    PostUi(RefreshRemoteSurfaces);

                    target = RemotePeer(entryId, deviceId) ?? target;
                    await controller.SendAsync(captured, target, "device status", null, recordInHistory: false, commandsLang: null).ConfigureAwait(false);
                    PostUi(RefreshRemoteSurfaces);

                    RemoteController.ControllerSnapshot snap = controller.Snapshot();
                    if (snap.Chosen != null && snap.Chosen.DeviceId == deviceId && snap.Chosen.VolumePercent == null)
                    {
                        RemoteTargetVerb? volGet = snap.Chosen.Verbs.FirstOrDefault(v => v.Name == "device volume-get");
                        if (volGet != null && !string.Equals(volGet.RemoteAccess, RemoteControl.ConsentNone, StringComparison.Ordinal))
                        {
                            await controller.SendAsync(captured, target, "device volume-get", null, recordInHistory: false, commandsLang: null).ConfigureAwait(false);
                            PostUi(RefreshRemoteSurfaces);
                        }
                    }
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    RemoteCommandsLog.Fault("controller-pick", ex);
                }
                finally { PostUi(RefreshRemoteSurfaces); }
            });
        }

        private static async Task FetchCommandsAsync(RemoteController controller, ExchangeAccountEntry entry, ExchangePeer target, string langCode)
        {
            RemoteTargetAnswer baseAns = await controller.SendAsync(entry, target, "commands", null, recordInHistory: false, commandsLang: "").ConfigureAwait(false);
            if (baseAns.Status != "done") return;
            RemoteController.ControllerSnapshot snap = controller.Snapshot();
            RemoteController.RemoteTargetDevice? chosen = snap.Chosen;
            if (chosen != null && chosen.DeviceId == target.DeviceId && chosen.SupportsCommandsLang
                && !string.Equals(langCode, "en", StringComparison.OrdinalIgnoreCase))
            {
                await controller.SendAsync(entry, target, "commands",
                    new Dictionary<string, object>(StringComparer.Ordinal) { ["lang"] = langCode },
                    recordInHistory: false, commandsLang: langCode).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// C2's <c>send</c>: one verb to the chosen target with typed arguments. Refreshes <c>commands</c> on
        /// <c>not-permitted</c> so <c>remote.access</c> stays current, and refreshes list rows after row actions.
        /// </summary>
        private bool SendRemoteCommand(string entryId, string deviceId, string verb, Dictionary<string, string> args)
        {
            RemoteController? controller = _remoteController;
            ExchangeAccountEntry? entry = RemoteEntry(entryId);
            if (controller == null || entry == null || _disposed) return false;
            RemoteTargetVerb? targetVerb = controller.Snapshot().Chosen?.Verbs.FirstOrDefault(v => string.Equals(v.Name, verb, StringComparison.Ordinal));
            Dictionary<string, object> typedArgs = RemoteController.ConvertArgs(targetVerb, args);
            ExchangeAccountEntry captured = entry;
            string langCode = Localization.CodeOf(_config.UiLanguage);
            _ = Task.Run(async () =>
            {
                try
                {
                    ExchangePeer? target = RemotePeer(entryId, deviceId);
                    if (target == null) return;
                    Task<RemoteTargetAnswer> sendTask = controller.SendAsync(captured, target, verb, typedArgs, recordInHistory: true, commandsLang: null);
                    PostUi(RefreshRemoteSurfaces);
                    RemoteTargetAnswer ans = await sendTask.ConfigureAwait(false);
                    PostUi(RefreshRemoteSurfaces);

                    if (ans.Status == "refused" && ans.Reason == RemoteControl.NotPermitted)
                    {
                        target = RemotePeer(entryId, deviceId) ?? target;
                        await FetchCommandsAsync(controller, captured, target, langCode).ConfigureAwait(false);
                        PostUi(RefreshRemoteSurfaces);
                    }
                    else if (ans.Status == "done")
                    {
                        string? refreshListVerb = verb == "broadcast stop" ? "broadcast list"
                            : verb == "share remove" ? "share list"
                            : (verb == "schedule run" || verb == "schedule remove") ? "schedule list"
                            : null;
                        if (refreshListVerb != null)
                        {
                            target = RemotePeer(entryId, deviceId) ?? target;
                            await controller.SendAsync(captured, target, refreshListVerb, null, recordInHistory: false, commandsLang: null).ConfigureAwait(false);
                            PostUi(RefreshRemoteSurfaces);
                        }
                    }
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    RemoteCommandsLog.Fault("controller-send", ex);
                }
                finally { PostUi(RefreshRemoteSurfaces); }
            });
            return true; // the send began; its answer redraws C2 and C3
        }

        private ExchangeAccountEntry? RemoteEntry(string entryId)
            => _config.ExchangeClipboardAccounts.FirstOrDefault(e => e.Id == entryId);

        private ExchangePeer? RemotePeer(string entryId, string deviceId)
            => _remoteListener?.Peers(entryId).FirstOrDefault(p => p.DeviceId == deviceId);

        /// <summary>
        /// The switch of rule 8, only from the Settings group or the window. Turned on from Settings it opens the window at
        /// T3 (`WINDOW.md` section 2 item 5); turned off it opens nothing.
        /// </summary>
        internal void SetRemoteListening(bool on, bool fromSettings)
        {
            if (on) _remoteRefusedWhileOff = false;
            _config.RemoteCommandsListen = on;
            _config.Save();
            _remoteListening = on;
            RefreshRemoteSurfaces();
            if (on && fromSettings) ShowExternalControl(atDevices: true);
        }

        /// <summary>
        /// Local-only <c>personal</c>/<c>strict</c> mode switch (<c>REMOTE-CONTROL</c> 0.29 rules 32 &amp; 35).
        /// Switching <c>personal -> strict</c> immediately restores preserved rule 9 grants and templates.
        /// </summary>
        internal void SetRemoteAccessMode(string mode)
        {
            string next = AppConfig.NormalizeRemoteAccessMode(mode);
            if (string.Equals(AppConfig.NormalizeRemoteAccessMode(_config.RemoteAccessMode), next, StringComparison.Ordinal))
                return;
            _config.RemoteAccessMode = next;
            _config.Save();
            RefreshRemoteCommands();
            _remoteListener?.Relist();
        }

        /// <summary>
        /// One-act removal of a member from <c>my-devices</c> (<c>WINDOW.md</c> 0.29 section 4a, P14):
        /// sends <c>revoke</c> first, drops its trusted key, rotates the circle secret to <c>E+1</c>, and refreshes UI.
        /// </summary>
        private void RemoveCircleMember(string entryId, string deviceId)
        {
            if (_disposed || string.IsNullOrEmpty(entryId) || string.IsNullOrEmpty(deviceId)) return;
            ExchangeAccountEntry? entry = RemoteEntry(entryId);
            if (entry == null || entry.NeedsSignIn)
            {
                RefreshRemoteSurfaces();
                return;
            }
            ExchangeAccountEntry captured = entry;
            _ = Task.Run(async () =>
            {
                string? errorCode = null;
                try
                {
                    using ExchangeDeviceKey? ownKey = ExchangeClipboardService.LoadDeviceKey(captured);
                    if (ownKey == null)
                    {
                        errorCode = ExchangeCodes.KeyLost;
                    }
                    else
                    {
                        var client = new ExchangeClient();
                        using var cts = new CancellationTokenSource(15000);
                        ExchangeOutcome<ExchangeSession> opened = await client.OpenAsync(captured, cts.Token).ConfigureAwait(false);
                        if (!opened.Ok || opened.Value == null)
                        {
                            errorCode = opened.Code;
                        }
                        else
                        {
                            using ExchangeSession session = opened.Value;
                            ExchangeOutcome<List<ExchangePeer>> listed = await client.ListAsync(session, cts.Token).ConfigureAwait(false);
                            IReadOnlyList<ExchangePeer> peers = listed.Ok && listed.Value != null
                                ? listed.Value
                                : _remoteListener?.Peers(entryId) ?? new List<ExchangePeer>();
                            ExchangeOutcome<uint> removed = await ExchangeCircleWorkflow.RemoveMemberAsync(
                                client, session, captured, ownKey, ExchangeCircleSecrets.Current, deviceId, peers, cts.Token)
                                .ConfigureAwait(false);
                            if (!removed.Ok) errorCode = removed.Code;
                        }
                    }
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    RemoteCommandsLog.Fault("circle-remove", ex);
                    errorCode = ExchangeCodes.Unavailable;
                }
                PostUi(() =>
                {
                    _config.SaveExchangeAccounts();
                    _remoteListener?.Relist();
                    RefreshRemoteSurfaces();
                    if (!string.IsNullOrEmpty(errorCode))
                        ShowInfoBalloon(6000, ExchangeMessages.Describe(errorCode!, ExchangeContext.Send, T).What);
                });
            });
        }

        /// <summary>
        /// REMOTE-CONTROL 0.15 rule 8: at the first successful sign-in to an exchange account, ask one plain equal-weight
        /// question with nothing preselected. Yes turns on listening and grants <c>safe</c>/<c>always</c> to existing
        /// <c>e2e-v1</c> devices; Not now leaves it off without looping.
        /// </summary>
        internal void OnExchangeAccountSignedIn(ExchangeAccountEntry entry)
        {
            if (_disposed || _config.IsPersonalMode) return;
            RemoteControlOnboardingState state = RemoteControlOnboardingState.Parse(_config.RemoteControlOnboarding);
            if (!RemoteControlOnboardingState.ShouldAskFirstSignIn(state, _config.RemoteCommandsListen, entry)) return;

            bool accepted = ConfirmDialog.ShowEqualChoice(
                DialogOwner(),
                _config.UiLanguage,
                RemoteControlOnboardingState.FirstSignInQuestionText(T),
                T("Yes"),
                T("Not now"));

            state = RemoteControlOnboardingState.Parse(_config.RemoteControlOnboarding);
            List<RemoteControlGrant> grants = RemoteControlGrants.Parse(_config.RemoteCommandGrants);
            IReadOnlyList<ExchangePeer> peers = _remoteControllers.TryGetValue(entry.Id, out IReadOnlyList<ExchangePeer>? known)
                ? known
                : Array.Empty<ExchangePeer>();
            RemoteControlOnboardingState.ApplyFirstSignInAnswer(state, entry.Id, accepted, peers, grants);
            _config.RemoteControlOnboarding = state.Serialize();

            if (accepted)
            {
                SaveRemoteGrants(grants);
                SetRemoteListening(true, fromSettings: false);
            }
            else
            {
                _config.Save();
                RefreshRemoteSurfaces();
            }
        }

        private void OnRemoteRefusedWhileOff()
        {
            RemoteControlOnboardingState state = RemoteControlOnboardingState.Parse(_config.RemoteControlOnboarding);
            if (!RemoteControlOnboardingState.CanOfferAfterRefusal(state, _config.RemoteCommandsListen, hasRefusal: true)) return;
            _remoteRefusedWhileOff = true;
            RefreshRemoteSurfaces();
        }

        internal void AnswerRefusalOffer(bool accepted)
        {
            RemoteControlOnboardingState state = RemoteControlOnboardingState.Parse(_config.RemoteControlOnboarding);
            state.RefusalOffered = true;
            state.FirstAsked = true;
            _remoteRefusedWhileOff = false;

            if (accepted)
            {
                List<RemoteControlGrant> grants = RemoteControlGrants.Parse(_config.RemoteCommandGrants);
                foreach (ExchangeAccountEntry entry in _config.ExchangeClipboardAccounts
                    .Where(e => !e.IsGuest && !e.NeedsSignIn && e.CommandCapable))
                {
                    IReadOnlyList<ExchangePeer> peers = _remoteControllers.TryGetValue(entry.Id, out IReadOnlyList<ExchangePeer>? known)
                        ? known
                        : Array.Empty<ExchangePeer>();
                    RemoteControlOnboardingState.ApplyFirstSignInAnswer(state, entry.Id, true, peers, grants);
                }
                _config.RemoteControlOnboarding = state.Serialize();
                SaveRemoteGrants(grants);
                SetRemoteListening(true, fromSettings: false);
            }
            else
            {
                _config.RemoteControlOnboarding = state.Serialize();
                _config.Save();
                RefreshRemoteSurfaces();
            }
        }

        private void MarkOnboardingDeviceHandled(string entryId, string deviceId)
        {
            RemoteControlOnboardingState state = RemoteControlOnboardingState.Parse(_config.RemoteControlOnboarding);
            state.MarkDeviceHandled(entryId, deviceId);
            _config.RemoteControlOnboarding = state.Serialize();
        }

        private void AddNewDeviceOffer(string entryId, ExchangePeer peer)
        {
            if (_remoteNewDeviceOffers.Any(o => o.EntryId == entryId && o.DeviceId == peer.DeviceId)) return;
            string key = RemoteControlOnboardingState.KeyOf(entryId, peer.DeviceId);
            string name = ExchangeRecipients.NameOf(peer);
            var offer = new RemoteNewDevicePending
            {
                EntryId = entryId,
                DeviceId = peer.DeviceId,
                DeviceName = name,
            };
            bool settled = false;
            offer.Answer = allowed =>
            {
                if (settled) return;
                settled = true;
                DismissNewDeviceOffer(entryId, peer.DeviceId);
                if (allowed)
                    SetRemoteDeviceAllowed(entryId, peer.DeviceId, name, true);
                else
                {
                    MarkOnboardingDeviceHandled(entryId, peer.DeviceId);
                    _config.Save();
                    RefreshRemoteSurfaces();
                }
            };
            _remoteNewDeviceOffers.Add(offer);

#if !NETFRAMEWORK
            var notice = new Modern.Ui.RemoteNewDeviceNoticeView(
                _config.UiLanguage,
                RemoteControlOnboardingState.NewDeviceQuestionText(name, T),
                ok => offer.Answer?.Invoke(ok));
            _remoteNewDeviceNotices[key] = notice;
            notice.Show();
#else
            ShowInfoBalloon(8000, RemoteControlOnboardingState.NewDeviceQuestionText(name, T));
#endif
        }

        private void DismissNewDeviceOffer(string entryId, string deviceId)
        {
            _remoteNewDeviceOffers.RemoveAll(o => o.EntryId == entryId && o.DeviceId == deviceId);
            string key = RemoteControlOnboardingState.KeyOf(entryId, deviceId);
            if (_remoteNewDeviceNotices.TryGetValue(key, out IDisposable? notice))
            {
                _remoteNewDeviceNotices.Remove(key);
                notice.Dispose();
            }
        }

        /// <summary>Called on the listener's worker thread; blocks until the verb has answered.</summary>
        private RemoteCommandRun RunRemote(RemoteControlVerdict verdict, RemoteControlRequest request, string controllerName, bool ask)
        {
            AppCommandSpec spec = verdict.Spec!;
            if (ask && !AskOnUi(spec, verdict.Tokens, controllerName)) return new RemoteCommandRun { Declined = true };
            if (spec.Risk == RemoteControl.DevicePowerClass)
            {
                // Rule 22: the countdown opens after rule 10 said yes; rules 8 and 9 are re-checked before the OS call.
                // The power flow blocks for effectiveWait (the listener's turn is held, rule 12), so the ordinary
                // dispatcher - whose own bound and UI pickup are wrong for a 600-second wait - is not asked at all.
                AppCommandLineResult parsed = AppCommandLine.ParseOptions(spec, verdict.Tokens);
                AppCommandResponse powerResponse = parsed.Kind != AppCommandLineKind.Command || parsed.Invocation == null
                    ? AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage, "An argument of the command does not fit it.")
                    : RunRemotePower(parsed.Invocation, verdict.Guard, controllerName);
                AppCommandsLog.Log(spec.Name, "remote", 0, powerResponse);
                return new RemoteCommandRun { Response = powerResponse };
            }
            switch (spec.Name)
            {
                case "commands":
                    // Rule 7: answered remotely, the list holds only the entries that carry remote, with localized
                    // remote.title / argument title and live remote.access for this controller.
                    string? lang = request.Args.TryGetValue("lang", out object? rawLang) && rawLang is string s ? s : null;
                    return new RemoteCommandRun
                    {
                        Response = AppCommandResponse.Done("Done.", AppCommandManifest.Shipped.RemoteView(lang, verdict.Grant, verdict.PersonalVerifiedMember)),
                    };
                case "version":
                    return new RemoteCommandRun
                    {
                        Response = AppCommandResponse.Done("Done.", new Dictionary<string, object>
                        {
                            ["product"] = "CyrFlip", ["version"] = SupportBundle.AppVersion(), ["cliVersion"] = AppCommandManifest.Shipped.CliVersion,
                        }),
                    };
            }
            var local = new AppCommandRequest
            {
                Command = spec.Name, Args = verdict.Tokens, Origin = "remote", RequestId = "remote", WorkingDir = "",
            };
            AppCommandResponse response = AnswerAppCommand(local, remote: true);
            AppCommandsLog.Log(spec.Name, "remote", 0, response);
            return new RemoteCommandRun { Response = response };
        }

        /// <summary>
        /// A remote <c>device-power</c> verb's run of rule 22 (ticket CYRFLP-0156): the cancellable countdown with the 5b
        /// window in its final 15 seconds, the rules 8 and 9 re-check before the OS is touched (a request whose grant or
        /// switch was removed mid-wait is aborted <c>not-permitted</c> and nothing runs), and the strictly non-forced
        /// Windows outcomes. A cancel that arrived while the consent asked answers <c>power-cancelled</c> at once.
        /// </summary>
        private AppCommandResponse RunRemotePower(AppCommandInvocation invocation, RemotePowerGuard? guard, string controllerName)
        {
            var words = new RemotePowerWords { RequesterName = RemoteControlWords.CleanName(controllerName) };
            Func<bool>? stillPermitted = guard == null
                ? null
                : guard.PersonalVerifiedMember
                    ? () => _config.IsPersonalMode && _remoteListener?.IsVerifiedCircleMember(guard.EntryId, guard.DeviceId) == true
                    : () => _remoteListening
                        && RemoteControlGrants.Find(_remoteGrants, guard.EntryId, guard.DeviceId)?.ConsentForVerb(invocation.Spec) != null;
            return RemotePowerFlow.Run(invocation, words, guard?.Wait, stillPermitted, _ui, _config.UiLanguage, T);
        }

        /// <summary>Rule 10's confirmation, answered on the UI thread; false when the person declined or did not answer in 60 s.</summary>
        private bool AskOnUi(AppCommandSpec spec, string[] tokens, string controllerName)
        {
            SynchronizationContext? ui = _ui;
            if (ui == null || _disposed) return false;
            int accepted = 0;
            // Not disposed here: when the wait below gives up, the posted call still sets it later.
            var done = new ManualResetEventSlim(false);
            ui.Post(_ =>
            {
                if (_disposed) { done.Set(); return; }
                try
                {
                    OpenRemoteConsent(spec, tokens, controllerName, ok =>
                    {
                        if (ok) Interlocked.Exchange(ref accepted, 1);
                        done.Set();
                    });
                }
                catch (Exception ex) when (ex is InvalidOperationException || ex is ArgumentException || ex is System.ComponentModel.Win32Exception)
                {
                    RemoteCommandsLog.Fault("consent-prompt", ex);
                    done.Set();
                }
            }, null);
            done.Wait(TimeSpan.FromSeconds(RemoteControl.ConsentSeconds + 30));
            return Volatile.Read(ref accepted) == 1;
        }

        /// <summary>
        /// Shows the prompt of `WINDOW.md` section 5 and lists the request in T2; the first answer - the prompt, T2, the end
        /// of the 60 seconds - settles it and closes the other. UI thread.
        /// </summary>
        private void OpenRemoteConsent(AppCommandSpec spec, string[] tokens, string controllerName, Action<bool> finish)
        {
            var pending = new RemoteConsentPending
            {
                Id = ++_remoteConsentIds,
                DeviceName = RemoteControlWords.CleanName(controllerName),
                Verb = spec.Name,
                Arguments = ArgumentWords(tokens),
                Risk = spec.Risk,
                DeadlineUtc = DateTime.UtcNow.AddSeconds(RemoteControl.ConsentSeconds),
            };
            string title = Localization.Format(T, "{0} asks {1}", pending.DeviceName, "CyrFlip");
            string summary = RemoteControlWords.HasSummary(spec.Name) ? T(RemoteControlWords.VerbSummary(spec.Name)) : spec.Name;
            string body = summary + (pending.Arguments.Length > 0 ? " (" + pending.Arguments + ")" : "");
            var prompt = new RemoteConsentPrompt(_config.UiLanguage, pending, title, body);
            bool settled = false;
            void Settle(bool ok)
            {
                if (settled) return;
                settled = true;
                _remotePending.Remove(pending);
                prompt.Dismiss();
                finish(ok);
                if (!_disposed) _externalControl?.RefreshFromSource();
            }
            pending.Answer = Settle;
            prompt.Answered += Settle;
            _remotePending.Add(pending);
            prompt.Show();
            _externalControl?.RefreshFromSource();
        }

        /// <summary>
        /// Shows the 60 s non-activating consent prompt and T2 entry for a remote <c>schedule-v1</c> request
        /// (DEVICE-EXCHANGE 1.15, CYRFLP-0269). Safe to call from any thread.
        /// </summary>
        internal Task<bool> AskScheduledConsentAsync(string controllerName, string verb, string operationName, int timeoutSeconds, CancellationToken ct)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            SynchronizationContext? ui = _ui;
            if (ui == null || _disposed || ct.IsCancellationRequested)
            {
                tcs.TrySetResult(false);
                return tcs.Task;
            }
            int seconds = timeoutSeconds > 0 ? timeoutSeconds : RemoteControl.ConsentSeconds;
            ui.Post(_ =>
            {
                if (_disposed || ct.IsCancellationRequested)
                {
                    tcs.TrySetResult(false);
                    return;
                }
                try
                {
                    var pending = new RemoteConsentPending
                    {
                        Id = ++_remoteConsentIds,
                        DeviceName = RemoteControlWords.CleanName(controllerName),
                        Verb = "schedule " + verb,
                        Arguments = string.IsNullOrWhiteSpace(operationName) ? "" : RemoteCommandsLog.Clean(operationName, 120),
                        Risk = "writes-user-data",
                        DeadlineUtc = DateTime.UtcNow.AddSeconds(seconds),
                    };
                    string title = Localization.Format(T, "{0} asks {1}", pending.DeviceName, "CyrFlip");
                    string body = pending.Verb + (pending.Arguments.Length > 0 ? " (" + pending.Arguments + ")" : "");
                    var prompt = new RemoteConsentPrompt(_config.UiLanguage, pending, title, body);
                    bool settled = false;
                    CancellationTokenRegistration ctr = default;
                    void Settle(bool ok)
                    {
                        if (settled) return;
                        settled = true;
                        ctr.Dispose();
                        _remotePending.Remove(pending);
                        prompt.Dismiss();
                        tcs.TrySetResult(ok);
                        if (!_disposed) _externalControl?.RefreshFromSource();
                    }
                    pending.Answer = Settle;
                    prompt.Answered += Settle;
                    ctr = ct.Register(() => PostUi(() => Settle(false)));
                    _remotePending.Add(pending);
                    prompt.Show();
                    _externalControl?.RefreshFromSource();
                }
                catch (Exception ex) when (ex is InvalidOperationException || ex is ArgumentException || ex is System.ComponentModel.Win32Exception)
                {
                    RemoteCommandsLog.Fault("schedule-consent-prompt", ex);
                    tcs.TrySetResult(false);
                }
            }, null);
            return tcs.Task;
        }

        /// <summary>A request's arguments in words: <c>--minutes 30</c> as <c>minutes 30</c>, one line, no control character.</summary>
        internal static string ArgumentWords(string[] tokens)
            => RemoteCommandsLog.Clean(string.Join(" ", tokens.Select(t => t.StartsWith("--", StringComparison.Ordinal) ? t.Substring(2) : t)), 120) is string s && s != "?" ? s : "";

        /// <summary><c>hotkeys pause</c> (ticket CYRFLP-0140 A12): the master switch's own apply, without the duplicate warning box.</summary>
        private AppCommandResponse RunHotkeysPause(AppCommandInvocation invocation)
        {
            bool paused = invocation.Flag("paused");
            ApplyHotkeysEnabled(!paused);
            RefreshSettingsState();
            return AppCommandResponse.Done(T(paused ? "Every CyrFlip key combination is paused." : "The CyrFlip key combinations are on again."),
                new Dictionary<string, object> { ["paused"] = paused });
        }

        private sealed class RemoteCommandHost : IRemoteCommandHost
        {
            private readonly CyrFlipContext _owner;

            public RemoteCommandHost(CyrFlipContext owner) { _owner = owner; }

            public bool Listening => _owner._remoteListening;

            public RemoteControlGrant? GrantFor(string entryId, string deviceId) => RemoteControlGrants.Find(_owner._remoteGrants, entryId, deviceId);

            public RemoteCommandRun Run(RemoteControlVerdict verdict, RemoteControlRequest request, string controllerName, bool ask)
                => _owner.RunRemote(verdict, request, controllerName, ask);

            public void AccountsChanged() => _owner.PostUi(() =>
            {
                _owner._config.SaveExchangeAccounts();
                _owner.RefreshSettingsState(); // the account's row says what the stream has just learned
            });

            public void DirectoryListed(string entryId, IReadOnlyList<ExchangePeer> controllers)
                => _owner.PostUi(() => _owner.OnRemoteDirectory(entryId, controllers));

            public void StateChanged() => _owner.PostUi(_owner.RefreshRemoteSurfaces);

            public void RefusedNotPermitted() => _owner.PostUi(_owner.OnRemoteRefusedWhileOff);
        }
    }

    /// <summary>The state line of section T1 (`WINDOW.md` section 4): the first of these that holds.</summary>
    internal enum RemoteThisDeviceState { Off, NoServer, SignIn, SessionReplaced, Offline, Ready }

    /// <summary>What the External control window and its Settings group draw; built on the UI thread by the context.</summary>
    internal sealed class RemoteCommandsView
    {
        public bool Listening { get; set; }
        /// <summary>True when local <c>RemoteAccessMode</c> is <c>personal</c> (<c>REMOTE-CONTROL</c> 0.29 rule 32).</summary>
        public bool PersonalMode { get; set; }
        /// <summary>True when any non-guest exchange entry has a linked <c>circle-v1</c> secret stored locally.</summary>
        public bool HasLinkedCircle { get; set; }
        /// <summary>True when a refusal occurred while off and the single re-offer may be shown in T1 (REMOTE-CONTROL 0.15 rule 8).</summary>
        public bool OfferFirstSignInAfterRefusal { get; set; }
        public List<RemoteCommandsEntryView> Entries { get; } = new List<RemoteCommandsEntryView>();
        /// <summary>The confirmations open now (section T2).</summary>
        public List<RemoteConsentPending> Pending { get; } = new List<RemoteConsentPending>();
        /// <summary>Newly joined <c>e2e-v1</c> devices offered once in T3 while listening is on.</summary>
        public List<RemoteNewDevicePending> PendingNewDevices { get; } = new List<RemoteNewDevicePending>();
        public IReadOnlyList<string> Log { get; set; } = new string[0];
        /// <summary>The controller half's own state (C1 to C3), or null while no listener runs.</summary>
        public RemoteController.ControllerSnapshot? Controller { get; set; }
        /// <summary>C1's rows: the account's devices that declare <c>command-v1</c> (rule 14).</summary>
        public List<RemoteTargetRowView> Targets { get; } = new List<RemoteTargetRowView>();

        /// <summary>T1's state line: off; no entry whose server lists <c>command</c>; an entry to sign in again; unreachable; ready.</summary>
        public static RemoteThisDeviceState StateOf(RemoteCommandsView view)
        {
            if (!view.Listening) return RemoteThisDeviceState.Off;
            List<RemoteCommandsEntryView> carrying = view.Entries.Where(e => e.ServerCommand).ToList();
            if (carrying.Count == 0) return RemoteThisDeviceState.NoServer;
            if (carrying.Any(AsksSignIn)) return RemoteThisDeviceState.SignIn;
            if (!carrying.Any(e => e.State == RemoteStreamState.Online) && carrying.Any(e => e.State == RemoteStreamState.SessionReplaced))
                return RemoteThisDeviceState.SessionReplaced;
            if (!carrying.Any(e => e.State == RemoteStreamState.Online) && carrying.Any(e => e.State == RemoteStreamState.Retrying))
                return RemoteThisDeviceState.Offline;
            return RemoteThisDeviceState.Ready;
        }

        /// <summary>The first entry that holds <see cref="StateOf"/> at <c>SignIn</c> - the one T1's button signs in; empty when none.</summary>
        public static string SignInEntryId(RemoteCommandsView view)
            => view.Entries.FirstOrDefault(e => e.ServerCommand && AsksSignIn(e))?.EntryId ?? "";

        private static bool AsksSignIn(RemoteCommandsEntryView entry)
            => entry.NeedsSignIn || entry.State == RemoteStreamState.NeedsSignIn;
    }

    internal sealed class RemoteCommandsEntryView
    {
        /// <summary>The <c>new-devices</c> default template of this carrier, as T3 shows it.</summary>
        public RemoteCommandsDeviceView? NewDevices { get; set; }
        public string EntryId { get; set; } = "";
        public string Label { get; set; } = "";
        public bool NeedsSignIn { get; set; }
        /// <summary>The entry's server lists <c>command</c> (its last <c>welcome</c>, or the stream's own state).</summary>
        public bool ServerCommand { get; set; }
        /// <summary>True once a server <c>welcome</c> has reported its feature list.</summary>
        public bool ServerCircleKnown { get; set; }
        /// <summary>True when the server's last <c>welcome</c> advertised both <c>sealed</c> and <c>circle</c>.</summary>
        public bool ServerCircle { get; set; }
        public RemoteStreamState? State { get; set; }
        public List<RemoteCommandsDeviceView> Devices { get; } = new List<RemoteCommandsDeviceView>();
    }

    internal sealed class RemoteCommandsDeviceView
    {
        public string DeviceId { get; set; } = "";
        public string Name { get; set; } = "";
        public bool Allowed { get; set; }
        /// <summary>The record's <c>product</c> (`DEVICE-EXCHANGE` 6.1); empty when the directory was not read yet.</summary>
        public string Product { get; set; } = "";
        public bool Online { get; set; }
        public long LastSeenUtcTicks { get; set; }
        /// <summary>The device declares <c>command-v1</c> (target-capable vs controller-only for T3 presence, <c>WINDOW.md</c> 0.22 case W19).</summary>
        public bool CommandCapable { get; set; }
        /// <summary>The device declares <c>circle-v1</c> (<c>DEVICE-EXCHANGE</c> 1.43).</summary>
        public bool CircleCapable { get; set; }
        /// <summary>True when the device passed live <c>circle.tag</c> verification at the local epoch.</summary>
        public bool CircleVerified { get; set; }
        /// <summary>The granted classes (lowest level per class) and per-command levels (<c>ask</c>/<c>always</c>).</summary>
        public Dictionary<string, string> Classes { get; } = new Dictionary<string, string>(StringComparer.Ordinal);
        public Dictionary<string, string> Verbs { get; } = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    /// <summary>A newly joined <c>e2e-v1</c> device offered once in T3 (REMOTE-CONTROL 0.15 rule 8).</summary>
    internal sealed class RemoteNewDevicePending
    {
        public string EntryId { get; set; } = "";
        public string DeviceId { get; set; } = "";
        public string DeviceName { get; set; } = "";
        public Action<bool>? Answer { get; set; }
    }

    /// <summary>One C1 row: a device of the account that declares <c>command-v1</c>, on the entry it belongs to.</summary>
    internal sealed class RemoteTargetRowView
    {
        public string EntryId { get; set; } = "";
        /// <summary>The account entry's label, when C1 must say which account a device is of.</summary>
        public string Label { get; set; } = "";
        /// <summary>The target's own state: presence, the verb cache, the status line, the last answer.</summary>
        public RemoteController.RemoteTargetDevice Device { get; set; } = null!;
    }
}
