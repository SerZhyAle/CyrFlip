using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CyrFlip
{
    /// <summary>What the listener asks of the program around it. Every member is called on a thread of the listener.</summary>
    internal interface IRemoteCommandHost
    {
        /// <summary>The switch of REMOTE-CONTROL rule 8, read now.</summary>
        bool Listening { get; }

        /// <summary>The grant of a controller on an entry, a snapshot; null when it is not ticked.</summary>
        RemoteControlGrant? GrantFor(string entryId, string deviceId);

        /// <summary>
        /// Runs a decided verb (asking the person first when <paramref name="ask"/>) and returns its answer; blocks until the
        /// answer is known. <see cref="RemoteCommandRun.Declined"/> when the person said no or did not answer in time.
        /// </summary>
        RemoteCommandRun Run(RemoteControlVerdict verdict, RemoteControlRequest request, string controllerName, bool ask);

        /// <summary>Trusted keys or an entry's server features changed: save the accounts.</summary>
        void AccountsChanged();

        /// <summary>An entry's directory was read: <paramref name="controllers"/> are the other devices whose key is trusted.</summary>
        void DirectoryListed(string entryId, IReadOnlyList<ExchangePeer> controllers);

        /// <summary>An entry's stream state changed (for the status line of the settings page).</summary>
        void StateChanged();

        /// <summary>A remote request was refused as <c>not-permitted</c> while listening is off (REMOTE-CONTROL 0.15 rule 8).</summary>
        void RefusedNotPermitted();
    }

    internal sealed class RemoteCommandRun
    {
        public AppCommandResponse? Response { get; set; }
        public bool Declined { get; set; }
    }

    /// <summary>The state of one entry's resident stream, for the page.</summary>
    internal enum RemoteStreamState
    {
        Connecting,
        Online,
        /// <summary>An on-demand stream of the entry is open; the resident one waits for it (A10).</summary>
        Yielded,
        /// <summary>The server's <c>welcome</c> lists no <c>command</c> (or no <c>sealed</c>): nothing is held.</summary>
        ServerWithout,
        /// <summary>The server asks for the password: the person signs in again.</summary>
        NeedsSignIn,
        /// <summary>The server did not answer; the next attempt is on its way.</summary>
        Retrying,
        /// <summary>Another copy of this device connected; waiting on the slow back-off.</summary>
        SessionReplaced,
    }

    /// <summary>
    /// The target's transport of REMOTE-CONTROL (ticket CYRFLP-0140): one resident control stream per account entry that
    /// declared <c>command-v1</c> (DEVICE-EXCHANGE 1.18 item GC), with keepalive (7.3), and one worker that takes the
    /// <c>command-request</c> frames of every entry one at a time in arrival order (rule 12). A request is opened with the
    /// key trusted for the box's <c>from</c>, never by the clear <c>fromDeviceId</c> (rule 4), decided by
    /// <see cref="RemoteControlPolicy"/>, run by the host, and answered with a <c>command-result</c> sealed to the box's
    /// <c>from</c> alone. The ring of handled requests is written before a verb runs. Nothing here touches a window.
    /// </summary>
    internal sealed class ExchangeCommandListener : IDisposable
    {
        /// <summary>A stream whose server lacks the feature is asked again after this long, or when the accounts change.</summary>
        internal static readonly TimeSpan ServerWithoutRetry = TimeSpan.FromHours(6);
        internal static readonly TimeSpan FirstBackoff = TimeSpan.FromSeconds(5);
        internal static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(5);
        internal static readonly TimeSpan RelistEvery = TimeSpan.FromMinutes(10);

        private readonly ExchangeClient _client;
        private readonly IRemoteCommandHost _host;
        private readonly AppCommandManifest _manifest;
        private readonly RemoteControlRingFile _ringFile;
        private readonly object _gate = new object();
        /// <summary>Guards every read and write of the ring: the out-of-band path of rule 12 touches it beside the worker.</summary>
        private readonly object _ringGate = new object();
        private readonly Dictionary<string, Worker> _workers = new Dictionary<string, Worker>(StringComparer.Ordinal);
        private readonly BlockingCollection<Pending> _queue = new BlockingCollection<Pending>(new ConcurrentQueue<Pending>(), 64);
        private RemoteControlRing? _ring;
        private Thread? _processor;
        private volatile bool _disposed;
        /// <summary>Set while the one worker handles a request: a <c>device power-cancel</c> arriving then is admitted out of band.</summary>
        private volatile bool _handling;
        /// <summary>The device-power request whose turn is open (rule 12's narrow exception); null when none waits.</summary>
        private volatile StandingPower? _power;

        /// <summary>The standing power wait of a <c>device-power</c> request, or null - what <c>device power-cancel</c> stops.</summary>
        internal RemotePowerWait? StandingPowerWait => _power?.Wait;

        /// <summary>
        /// The in-flight <c>device-power</c> request (rule 12's narrow out-of-band exception, ticket CYRFLP-0156): while
        /// it waits in its delay or countdown, <c>device power-cancel</c> is admitted and processed at once, and a
        /// duplicate of the same <c>(controller, requestId)</c> is registered here to receive the single final answer.
        /// </summary>
        internal sealed class StandingPower
        {
            public RemotePowerWait Wait = null!;
            public string RequestId = "";
            public string Controller = "";
            /// <summary>The duplicates of the same key, answered with the single final answer when the wait ends.</summary>
            public List<Pending> AlsoAnswer = new List<Pending>();
        }

        private static string PowerKeyOf(string entryId, string controller, string requestId)
            => entryId + "|" + controller + "|" + requestId;

        /// <summary>
        /// A <c>command-result</c> frame arrived on one of this device's resident streams (the controller half of
        /// REMOTE-CONTROL rule 25, ticket CYRFLP-0156): (entry id, requestId, box json). Raised on the entry's worker
        /// thread; the box is still sealed - opening it is the controller's.
        /// </summary>
        internal event Action<string, string, string>? ResultArrived;

        /// <summary>
        /// A <c>schedule-request</c> frame arrived on one of this device's resident streams (DEVICE-EXCHANGE 1.15 item FQ,
        /// CYRFLP-0268): (entry id, clear fromDeviceId, requestId, box json). Raised on the entry's worker thread; the box
        /// is still sealed - opening and answering it belong to the responder.
        /// </summary>
        internal event Action<string, string, string, string>? ScheduleRequestArrived;

        /// <summary>
        /// A <c>schedule-result</c> frame arrived on one of this device's resident streams (DEVICE-EXCHANGE 1.15 item FQ,
        /// CYRFLP-0268): (entry id, clear fromDeviceId, requestId, box json, clear reason). Exactly one of box json and
        /// reason is non-empty.
        /// </summary>
        internal event Action<string, string, string, string, string>? ScheduleResultArrived;

        /// <summary>
        /// An unsolicited <c>notes_changed</c> frame arrived on one of this device's resident streams (DEVICE-EXCHANGE
        /// 1.13 items FI and FM, CYRFLP-0572): (entry id, notesRevision). Raised on the entry's worker thread.
        /// </summary>
        internal event Action<string, long>? NotesChangedArrived;

        /// <summary>
        /// A resident stream reached <c>Online</c> after a real disconnect (not after an <see cref="ExchangeControlLease"/>
        /// yield) and its <c>welcome</c> lists <c>notes</c> (DEVICE-EXCHANGE 1.13 item FM, CYRFLP-0572): (entry id).
        /// </summary>
        internal event Action<string>? NotesStreamReconnected;

        // ---- personal access circle events (DEVICE-EXCHANGE 1.43 section 67, CYRFLP-0601) ----

        /// <summary>Optional secret store override for circle pickup/rotation; defaults to <see cref="ExchangeCircleSecrets.Current"/>.</summary>
        internal IExchangeCircleSecretStore? CircleSecretStore { get; set; }

        /// <summary>Optional mode provider for <c>personal</c> access mode (REMOTE-CONTROL 0.29/0.32 rule 32, CYRFLP-0602).</summary>
        internal Func<bool>? PersonalModeProvider { get; set; }

        /// <summary>True when the target operates in local <c>personal</c> mode.</summary>
        private bool ActivePersonalMode => PersonalModeProvider?.Invoke() == true;

        /// <summary>True when <paramref name="deviceId"/> is currently a verified circle member of <paramref name="entryId"/>.</summary>
        internal bool IsVerifiedCircleMember(string entryId, string deviceId)
        {
            lock (_gate) return _workers.TryGetValue(entryId, out Worker? w) && w.IsVerifiedCircleMemberNow(deviceId);
        }

        /// <summary>Live <c>circle-join-request</c> relay: (entryId, clearFrom, linkId, proof).</summary>
        internal event Action<string, string, string, string>? CircleJoinRequestArrived;
        /// <summary>Live <c>circle-sas-start</c> relay: (entryId, clearFrom, sessionId, commit).</summary>
        internal event Action<string, string, string, string>? CircleSasStartArrived;
        /// <summary>Live <c>circle-sas-accept</c> relay: (entryId, clearFrom, sessionId, nonce).</summary>
        internal event Action<string, string, string, string>? CircleSasAcceptArrived;
        /// <summary>Live <c>circle-sas-reveal</c> relay: (entryId, clearFrom, sessionId, nonce).</summary>
        internal event Action<string, string, string, string>? CircleSasRevealArrived;
        /// <summary>Live <c>circle-sas-abort</c> relay: (entryId, clearFrom, sessionId, reason).</summary>
        internal event Action<string, string, string, string>? CircleSasAbortArrived;
        /// <summary>Pending <c>circle-box-arrived</c> hint: (entryId, count).</summary>
        internal event Action<string, int>? CircleBoxArrived;
        /// <summary>Pending <c>kind == "join"</c> box picked up from <c>circle-box-queue</c>: (entryId, record).</summary>
        internal event Action<string, ExchangeCircleBoxRecord>? CircleJoinBoxArrived;
        /// <summary>A valid <c>circle-secret</c> rotation box was adopted (including follow-up E+1-&gt;E+2): (entryId, result).</summary>
        internal event Action<string, ExchangeCircleRotationResult>? CircleRotationApplied;
        /// <summary>A <c>circle-secret</c> box was rejected/superseded: (entryId, boxIdHashPrefix8, reason).</summary>
        internal event Action<string, string, string>? CircleBoxRejected;

        /// <summary>Directory peers verified as circle members at the entry's local epoch.</summary>
        internal IReadOnlyList<ExchangePeer> CircleVerifiedPeers(string entryId)
        {
            lock (_gate) return _workers.TryGetValue(entryId, out Worker? w) ? w.CircleVerifiedPeers : new List<ExchangePeer>();
        }

        private IExchangeCircleSecretStore ActiveCircleStore => CircleSecretStore ?? ExchangeCircleSecrets.Current;

        /// <summary>
        /// Reads a <c>schedule-request</c> frame's routing fields (item FQ): a valid <c>requestId</c> and a non-empty
        /// <c>box</c>. Returns false for malformed frames.
        /// </summary>
        internal static bool TryReadScheduleRequest(ExchangeFrame frame, out string clearFrom, out string requestId, out string box)
        {
            clearFrom = frame.Str("fromDeviceId");
            requestId = frame.Str("requestId");
            box = frame.JsonOf("box");
            return frame.Type == "schedule-request" && RemoteControl.IsRequestId(requestId) && box.Length > 0;
        }

        /// <summary>
        /// Reads a <c>schedule-result</c> frame's routing fields (item FQ): a valid <c>requestId</c> and exactly one of
        /// <c>box</c> and <c>reason</c>. Returns false for malformed frames.
        /// </summary>
        internal static bool TryReadScheduleResult(ExchangeFrame frame, out string clearFrom, out string requestId, out string box, out string reason)
        {
            clearFrom = frame.Str("fromDeviceId");
            requestId = frame.Str("requestId");
            box = frame.JsonOf("box");
            reason = frame.Str("reason");
            return frame.Type == "schedule-result"
                && RemoteControl.IsRequestId(requestId)
                && (box.Length > 0) != (reason.Length > 0);
        }

        /// <summary>
        /// Reads an unsolicited <c>notes_changed</c> frame (DEVICE-EXCHANGE 1.13 item FI, CYRFLP-0572): a positive
        /// integer <c>notesRevision</c>. Returns false for malformed or non-positive frames.
        /// </summary>
        internal static bool TryReadNotesChanged(ExchangeFrame frame, out long notesRevision)
        {
            notesRevision = frame.Long("notesRevision");
            return frame.Type == "notes_changed" && notesRevision > 0;
        }

        public ExchangeCommandListener(ExchangeClient client, IRemoteCommandHost host, AppCommandManifest manifest, RemoteControlRingFile ringFile)
        {
            _client = client;
            _host = host;
            _manifest = manifest;
            _ringFile = ringFile;
            ExchangeControlLease.Changed += OnLeaseChanged;
        }

        /// <summary>The entries that should hold a stream now; a worker starts for a new one and stops for one that went.</summary>
        public void Update(IReadOnlyList<ExchangeAccountEntry> candidates)
        {
            if (_disposed) return;
            var stop = new List<Worker>();
            lock (_gate)
            {
                var wanted = new HashSet<string>(candidates.Select(e => e.Id), StringComparer.Ordinal);
                foreach (KeyValuePair<string, Worker> pair in _workers.ToList())
                    if (!wanted.Contains(pair.Key)) { stop.Add(pair.Value); _workers.Remove(pair.Key); }
                foreach (ExchangeAccountEntry entry in candidates)
                {
                    if (_workers.TryGetValue(entry.Id, out Worker? running))
                    {
                        running.Entry = entry;
                        running.Kick();
                        continue;
                    }
                    var worker = new Worker(this, entry);
                    _workers[entry.Id] = worker;
                    worker.Start();
                }
                if (_workers.Count > 0 && _processor == null)
                {
                    _processor = new Thread(ProcessLoop) { IsBackground = true, Name = "CyrFlip remote commands" };
                    _processor.Start();
                }
            }
            foreach (Worker w in stop) w.Stop();
            _host.StateChanged();
        }

        /// <summary>Each entry's stream state, by entry id.</summary>
        public Dictionary<string, RemoteStreamState> States()
        {
            lock (_gate) return _workers.ToDictionary(p => p.Key, p => p.Value.State, StringComparer.Ordinal);
        }

        /// <summary>When each currently <c>Online</c> entry stream came online in UTC, by entry id.</summary>
        public Dictionary<string, DateTime?> ConnectedSinceUtc()
        {
            lock (_gate)
                return _workers.ToDictionary(
                    p => p.Key,
                    p => p.Value.State == RemoteStreamState.Online && p.Value.ConnectedSinceUtcTicks > 0
                        ? new DateTime(p.Value.ConnectedSinceUtcTicks, DateTimeKind.Utc)
                        : (DateTime?)null,
                    StringComparer.Ordinal);
        }

        /// <summary>The other devices of an entry whose key is trusted, as the last directory listed them.</summary>
        public IReadOnlyList<ExchangePeer> Controllers(string entryId)
        {
            lock (_gate) return _workers.TryGetValue(entryId, out Worker? w) ? w.Controllers : new List<ExchangePeer>();
        }

        /// <summary>
        /// Every device of an entry as its directory last listed them - the controller's C1 list is read from this
        /// (REMOTE-CONTROL rule 14: the devices that declare <c>command-v1</c>, trusted or not).
        /// </summary>
        public IReadOnlyList<ExchangePeer> Peers(string entryId)
        {
            lock (_gate) return _workers.TryGetValue(entryId, out Worker? w) ? w.AllPeers : new List<ExchangePeer>();
        }

        /// <summary>
        /// The controller's send (rule 25): one <c>command-request</c> frame on the entry's resident stream, the same
        /// stream the target role holds. False when the entry holds no live stream (the controller's wait then ends
        /// in <c>timeout</c>, the honest outcome of a request that could not leave).
        /// </summary>
        internal bool SendControllerFrame(string entryId, ExchangeMembers frame)
        {
            Worker? w;
            lock (_gate) _workers.TryGetValue(entryId, out w);
            return w != null && w.SendCurrent(frame);
        }

        /// <summary>Asks the entry's directory again and waits for it (the controller learns a target's key this way).</summary>
        internal bool WaitForDirectory(string entryId, TimeSpan timeout)
        {
            Worker? w;
            lock (_gate) _workers.TryGetValue(entryId, out w);
            return w != null && w.ListAndWait(timeout);
        }

        /// <summary>The entry a worker holds now, or null - the controller opens its results with this device's own key.</summary>
        internal ExchangeAccountEntry? EntryOf(string entryId)
        {
            lock (_gate) return _workers.TryGetValue(entryId, out Worker? w) ? w.Entry : null;
        }

        /// <summary>Ask every live stream for its directory again (the page's "refresh the list").</summary>
        public void Relist()
        {
            List<Worker> all;
            lock (_gate) all = _workers.Values.ToList();
            foreach (Worker w in all) w.RequestList();
        }

        private void OnLeaseChanged(string entryId)
        {
            Worker? w;
            lock (_gate) _workers.TryGetValue(entryId, out w);
            w?.LeaseChanged();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ExchangeControlLease.Changed -= OnLeaseChanged;
            List<Worker> all;
            lock (_gate) { all = _workers.Values.ToList(); _workers.Clear(); }
            foreach (Worker w in all) w.Stop();
            _queue.CompleteAdding();
        }

        // ------------------------------------------------------------------ the requests, one at a time (rule 12)

        /// <summary>One arrived request, waiting for its turn (internal: <see cref="StandingPower"/> hands it to the duplicates).</summary>
        internal sealed class Pending
        {
            public Worker Worker = null!;
            public ExchangeSession Session = null!;
            public string ClearFrom = "";
            public string RequestId = "";
            public string BoxJson = "";
        }


        private void ProcessLoop()
        {
            try
            {
                foreach (Pending p in _queue.GetConsumingEnumerable())
                {
                    _handling = true;
                    try { Handle(p); }
                    catch (Exception ex) when (!(ex is OutOfMemoryException))
                    {
                        RemoteCommandsLog.Fault("handle", ex);
                    }
                    finally { _handling = false; }
                }
            }
            catch (ObjectDisposedException) { }
        }

        private RemoteControlRing Ring()
        {
            if (_ring != null) return _ring;
            _ring = _ringFile.Load(out bool unreadable);
            if (unreadable) RemoteCommandsLog.Fault("ring-load", null);
            return _ring;
        }

        private void Handle(Pending p)
        {
            ExchangeAccountEntry entry = p.Worker.Entry;
            using ExchangeDeviceKey? key = ExchangeClipboardService.LoadDeviceKey(entry);
            if (key == null) { RemoteCommandsLog.SealedFailed(p.ClearFrom, "no-device-key"); return; }

            string context = RemoteControl.RequestContext(p.RequestId);
            byte[]? payload = null;
            byte[]? contentKey = null;
            string failure = "";
            bool opened = TryOpen(entry, key, context, p.BoxJson, out payload, out contentKey, out failure);
            if (!opened && failure == "untrusted-key" && p.Worker.ListAndWait(TimeSpan.FromSeconds(5)))
                opened = TryOpen(entry, key, context, p.BoxJson, out payload, out contentKey, out failure);
            ExchangeE2e.Wipe(contentKey);
            if (!opened || payload == null)
            {
                // Rule 4: a box that does not open is never answered; the controller's wait ends it.
                RemoteCommandsLog.SealedFailed(p.ClearFrom, failure);
                return;
            }
            if (!ExchangeE2e.TryReadSender(p.BoxJson, out string? from, out _) || string.IsNullOrEmpty(from)) return;
            string controller = from!;
            string controllerName = p.Worker.NameOf(controller);
            string controllerProduct = p.Worker.PeerOf(controller)?.Product ?? "";
            DateTime now = DateTime.UtcNow;
            string powerKey = PowerKeyOf(entry.Id, controller, p.RequestId);

            // Rule 12's deduplication: a duplicate of the request whose turn is open receives the single final answer
            // when the wait ends - it opens no second wait and is never answered from the interrupted entry.
            StandingPower? standing = _power;
            if (standing != null && standing.Wait.Key == powerKey)
            {
                lock (standing) standing.AlsoAnswer.Add(p);
                return;
            }

            RemoteControlRing ring = Ring();
            string? stored;
            lock (_ringGate) stored = ring.Find(entry.Id, controller, p.RequestId, now);
            if (stored != null)
            {
                RemoteControlAnswer.TryReadOutcome(stored, out string storedStatus, out int storedExit);
                RemoteCommandsLog.Request(controllerName, controller, "(repeat)", "-", storedStatus, storedExit, new string[0], controllerProduct);
                Answer(p, entry, key, controller, stored);
                return;
            }
            bool hasRoom;
            lock (_ringGate) hasRoom = ring.HasRoom(now);
            if (!hasRoom)
            {
                Answer(p, entry, key, controller, RemoteControlAnswer.Refused(AppCommandReasons.Busy, AppCommandExit.NotReady,
                    "Too many commands are being remembered; try again later.").ToJson());
                return;
            }

            RemoteControlRequest? request = RemoteControlRequest.TryParse(payload, out string parseReason);
            Array.Clear(payload, 0, payload.Length);
            DateTime keepUntil = request?.WindowEndUtc ?? now.AddSeconds(RemoteControl.MaxTtlSeconds + 2 * RemoteControl.ClockSkewSeconds);
            if (keepUntil < now) keepUntil = now.AddSeconds(RemoteControl.ClockSkewSeconds);
            bool listening = _host.Listening;
            bool personalMode = ActivePersonalMode;
            bool isVerifiedCircle = false;
            bool isRetainedPeer = false;
            bool peerDeclaresCircle = false;
            if (personalMode)
            {
                ExchangePeer? listedPeer = p.Worker.PeerOf(controller);
                peerDeclaresCircle = listedPeer != null && listedPeer.CircleCapable;
                isVerifiedCircle = p.Worker.IsVerifiedCircleMemberNow(controller);
                if (!isVerifiedCircle && !peerDeclaresCircle)
                {
                    ExchangeCircleSecret? circleState = ActiveCircleStore.Load(entry.Id);
                    isRetainedPeer = ExchangePersonalMode.IsRetainedPeer(entry, controller,
                        listedPeer?.Kem, peerDeclaresCircle, circleState?.EvictedDeviceIds);
                }
            }
            RemoteControlGrant? grant = _host.GrantFor(entry.Id, controller);
            RemoteControlVerdict verdict = RemoteControlPolicy.Decide(request, parseReason, listening,
                grant, _manifest, now, personalMode, isVerifiedCircle, isRetainedPeer, peerDeclaresCircle);
            verdict.Grant = grant;
            string verb = request?.Verb ?? "?";
            string risk = verdict.Spec?.Risk ?? "-";
            IReadOnlyList<string> argNames = request?.Args.Keys.ToList() ?? new List<string>();

            if (verdict.Kind == RemoteControlVerdictKind.Refuse || request == null)
            {
                RemoteControlAnswer refusal = verdict.Refusal ?? RemoteControlAnswer.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage, "The request does not read.");
                string json = refusal.ToJson();
                lock (_ringGate) { ring.Put(entry.Id, controller, p.RequestId, keepUntil, json); _ringFile.Save(ring); }
                RemoteCommandsLog.Request(controllerName, controller, verb, risk, refusal.Status + ":" + refusal.Reason, refusal.Exit, argNames, controllerProduct);
                Answer(p, entry, key, controller, json);
                if (!personalMode && !listening && string.Equals(refusal.Reason, RemoteControl.NotPermitted, StringComparison.Ordinal))
                    _host.RefusedNotPermitted();
                return;
            }

            // Written before the verb runs: a crash or a repeated box after this point never runs it a second time.
            lock (_ringGate) ring.Put(entry.Id, controller, p.RequestId, keepUntil, RemoteControlRing.InterruptedAnswer);
            bool saved;
            lock (_ringGate) saved = _ringFile.Save(ring);
            if (!saved)
            {
                string json = RemoteControlAnswer.Refused(AppCommandReasons.IoError, AppCommandExit.IoError,
                    "The list of handled commands could not be written, so nothing was run.").ToJson();
                RemoteCommandsLog.Request(controllerName, controller, verb, risk, "refused:io-error", AppCommandExit.IoError, argNames, controllerProduct);
                Answer(p, entry, key, controller, json);
                return;
            }

            // Rule 12's narrow exception: a device-power request's wait is held open from its turn to its answer, so
            // an out-of-band device power-cancel can stop it and a duplicate can wait on the single final answer.
            bool isPower = verdict.Spec!.Risk == RemoteControl.DevicePowerClass;
            if (isPower)
            {
                var wait = new RemotePowerWait(powerKey);
                _power = new StandingPower { Wait = wait, RequestId = p.RequestId, Controller = controller };
                verdict.Guard = new RemotePowerGuard
                {
                    EntryId = entry.Id,
                    DeviceId = controller,
                    PersonalVerifiedMember = verdict.PersonalVerifiedMember,
                    Wait = wait,
                };
            }

            RemoteCommandRun run = _host.Run(verdict, request, controllerName, verdict.Kind == RemoteControlVerdictKind.Ask);
            RemoteControlAnswer answer = run.Declined || run.Response == null
                ? RemoteControlAnswer.Refused(RemoteControl.Declined, AppCommandExit.Cancelled, "The person on the other device did not accept the command.")
                : RemoteControlAnswer.From(run.Response);
            string answerJson = answer.ToJson();
            lock (_ringGate) { ring.Put(entry.Id, controller, p.RequestId, keepUntil, answerJson); _ringFile.Save(ring); }
            RemoteCommandsLog.Request(controllerName, controller, verb, risk,
                answer.Status + (string.IsNullOrEmpty(answer.Reason) ? "" : ":" + answer.Reason), answer.Exit, argNames, controllerProduct);
            if (isPower && _power != null && _power.Wait.Key == powerKey)
            {
                // The single final answer reaches every duplicate that arrived while the wait stood (rule 12).
                List<Pending> also;
                lock (_power) also = _power.AlsoAnswer.ToList();
                _power = null;
                foreach (Pending extra in also) Answer(extra, entry, key, controller, answerJson);
            }
            Answer(p, entry, key, controller, answerJson);
            run.Response?.AfterSent?.Invoke();
        }

        private static bool TryOpen(ExchangeAccountEntry entry, ExchangeDeviceKey key, string context, string boxJson,
            out byte[]? payload, out byte[]? contentKey, out string failure)
        {
            Dictionary<string, string> trusted;
            lock (entry) trusted = new Dictionary<string, string>(entry.TrustedKeys, StringComparer.Ordinal);
            return ExchangeE2e.TryOpenBox(context, boxJson, entry.DeviceId, key,
                from => ExchangeRecipients.TrustedKemOf(trusted, from, ExchangeClipboardService.DecodeKem),
                out payload, out contentKey, out failure);
        }

        /// <summary>
        /// One frame's way in (rule 12): the arrival queue, save for the narrow out-of-band exception - while a
        /// <c>device-power</c> request waits in its delay or countdown, a <c>device power-cancel</c> is processed at
        /// once instead of waiting for the pending request to finish, and a duplicate of the same
        /// <c>(controller, requestId)</c> is registered to receive the single final answer. Everything else - and
        /// anything the quick look cannot read - keeps its place in the queue.
        /// </summary>
        private bool TryQueue(Pending p)
        {
            StandingPower? standing = _power;
            if (standing != null || _handling)
            {
                if (p.Worker.TryPeek(p, out string controller, out string verb))
                {
                    if (standing != null && standing.Wait.Key == PowerKeyOf(p.Worker.Entry.Id, controller, p.RequestId))
                    {
                        lock (standing) standing.AlsoAnswer.Add(p); // deduplicated (rule 12): the single final answer comes when the wait ends
                        return true;
                    }
                    if (verb == "device power-cancel")
                    {
                        System.Threading.Tasks.Task.Run(() =>
                        {
                            try { Handle(p); }
                            catch (Exception ex) when (!(ex is OutOfMemoryException)) { RemoteCommandsLog.Fault("handle", ex); }
                        });
                        return true;
                    }
                }
            }
            try { return _queue.TryAdd(p); }
            catch (InvalidOperationException) { return false; } // the listener is being disposed
        }

        /// <summary>Seals <paramref name="answerJson"/> to the controller alone and sends it on the stream the request came on.</summary>
        private void Answer(Pending p, ExchangeAccountEntry entry, ExchangeDeviceKey key, string controller, string answerJson)
        {
            byte[]? kem;
            lock (entry) kem = ExchangeRecipients.TrustedKemOf(entry.TrustedKeys, controller, ExchangeClipboardService.DecodeKem);
            if (kem == null) { RemoteCommandsLog.Fault("answer-no-key", null); return; }
            string box;
            try
            {
                box = ExchangeE2e.SealBox(RemoteControl.ResultContext(p.RequestId), Encoding.UTF8.GetBytes(answerJson), entry.DeviceId, key,
                    new[] { new ExchangeE2eRecipient(controller, kem) }, out byte[] ck);
                ExchangeE2e.Wipe(ck);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is System.Security.Cryptography.CryptographicException)
            {
                RemoteCommandsLog.Fault("answer-seal", ex);
                return;
            }
            p.Worker.Send(p.Session, ExchangeMembers.CommandResult(controller, p.RequestId, box));
        }

        // ------------------------------------------------------------------ one entry's resident stream

        /// <summary>One entry's resident stream (internal: <see cref="Pending"/> names it, and the out-of-band peek reads it).</summary>
        internal sealed class Worker
        {
            private readonly ExchangeCommandListener _owner;
            private readonly CancellationTokenSource _stop = new CancellationTokenSource();
            private readonly SemaphoreSlim _write = new SemaphoreSlim(1, 1);
            private readonly AutoResetEvent _wake = new AutoResetEvent(false);
            private readonly ManualResetEventSlim _listed = new ManualResetEventSlim(false);
            private ExchangeSession? _session;
            private List<ExchangePeer> _controllers = new List<ExchangePeer>();
            private List<ExchangePeer> _allPeers = new List<ExchangePeer>();
            private List<ExchangePeer> _circleVerifiedPeers = new List<ExchangePeer>();
            private string _lastPublicEndpoint = "";
            private bool _circleBoxListing;
            private bool _circleBoxRelistNeeded;
            private long _circleBoxNextOffset;
            private readonly List<ExchangeCircleBoxRecord> _pendingCircleBoxes = new List<ExchangeCircleBoxRecord>();
            private readonly HashSet<string> _rejectedBoxIds = new HashSet<string>(StringComparer.Ordinal);
            private readonly Queue<string> _rejectedBoxOrder = new Queue<string>();
            private const int MaxRejectedBoxIds = 512;
            private volatile RemoteStreamState _state = RemoteStreamState.Connecting;
            private readonly ExchangeReconnectBackoff _backoff = new ExchangeReconnectBackoff();
            private volatile bool _resetBackoff;
            private TimeSpan _lastConnectedDuration;
            private int _lastKeepaliveSeconds = ExchangeWire.ProposedKeepaliveSeconds;
            private long _lastFrameTicks;
            private long _connectedSinceUtcTicks;
            private bool _wasDisconnected;
            private bool _sessionEstablished;
            private int _yieldedForLease;

            public Worker(ExchangeCommandListener owner, ExchangeAccountEntry entry) { _owner = owner; Entry = entry; }

            public volatile ExchangeAccountEntry Entry;
            public RemoteStreamState State => _state;
            public long ConnectedSinceUtcTicks => Interlocked.Read(ref _connectedSinceUtcTicks);
            public List<ExchangePeer> Controllers { get { lock (this) return _controllers.ToList(); } }
            public List<ExchangePeer> AllPeers { get { lock (this) return _allPeers.ToList(); } }
            public List<ExchangePeer> CircleVerifiedPeers { get { lock (this) return _circleVerifiedPeers.ToList(); } }

            public ExchangePeer? PeerOf(string deviceId)
            {
                lock (this) return _allPeers.FirstOrDefault(p => string.Equals(p.DeviceId, deviceId, StringComparison.Ordinal));
            }

            public bool IsVerifiedCircleMemberNow(string deviceId)
            {
                ExchangeCircleSecret? state = _owner.ActiveCircleStore.Load(Entry.Id);
                if (state == null || state.EvictedDeviceIds.Contains(deviceId, StringComparer.Ordinal)) return false;
                ExchangePeer? peer;
                lock (this) peer = _circleVerifiedPeers.FirstOrDefault(p => string.Equals(p.DeviceId, deviceId, StringComparison.Ordinal));
                if (peer == null) return false;
                byte[]? secretRaw = ExchangeE2e.Base64UrlDecode(state.CircleSecret);
                if (secretRaw == null || secretRaw.Length != ExchangeCircle.CircleSecretSize) return false;
                try
                {
                    bool keyChanged;
                    lock (Entry)
                    {
                        string? trusted = Entry.TrustedKeys.TryGetValue(deviceId, out string? tk) ? tk : null;
                        keyChanged = !string.IsNullOrEmpty(trusted) && !string.Equals(trusted, peer.Kem, StringComparison.Ordinal);
                    }
                    var caps = new List<string>();
                    if (peer.Capable) caps.Add(ExchangeWire.CapabilityE2e);
                    if (peer.CircleCapable) caps.Add(ExchangeWire.CapabilityCircle);
                    return ExchangeCircle.VerifyMember(secretRaw, state.CircleId, state.Epoch, CircleScopeOf(Entry),
                        peer.DeviceId, peer.Kem, caps, peer.Circle, keyChanged, out _);
                }
                finally
                {
                    ExchangeE2e.Wipe(secretRaw);
                }
            }

            /// <summary>Sends on the stream this worker holds now, when it is the live resident one (the controller's send).</summary>
            public bool SendCurrent(ExchangeMembers frame)
            {
                ExchangeSession? s = _session;
                return s != null && _state == RemoteStreamState.Online && TrySend(s, frame, 10000);
            }

            public void Start() => Task.Run(RunAsync);

            /// <summary>Ends the worker. Called on the UI thread, which the hooks share, so the <c>bye</c> goes from the pool.</summary>
            public void Stop()
            {
                if (_stop.IsCancellationRequested) return;
                ExchangeSession? s = _session;
                _stop.Cancel();
                _wake.Set();
                if (s == null) return;
                Task.Run(() =>
                {
                    TrySend(s, ExchangeMembers.Bye(), 2000);
                    s.Dispose();
                });
            }

            /// <summary>Retry now instead of after the back-off (the accounts or the module changed).</summary>
            public void Kick() => _wake.Set();

            public void LeaseChanged()
            {
                // A lease taken: let the stream go before the on-demand one replaces it. Released: come back at once.
                if (ExchangeControlLease.IsHeld(Entry.Id))
                {
                    Interlocked.Exchange(ref _yieldedForLease, 1);
                    _session?.Dispose();
                }
                _wake.Set();
            }

            public string NameOf(string deviceId)
            {
                lock (this)
                {
                    ExchangePeer? p = _allPeers.FirstOrDefault(x => x.DeviceId == deviceId);
                    return p != null ? ExchangeRecipients.NameOf(p) : deviceId.Substring(0, Math.Min(6, deviceId.Length));
                }
            }

            public void RequestList()
            {
                ExchangeSession? s = _session;
                if (s != null) Send(s, ExchangeMembers.List());
            }

            /// <summary>Asks for the directory and waits for it (a controller whose key this entry has not learned yet).</summary>
            public bool ListAndWait(TimeSpan timeout)
            {
                ExchangeSession? s = _session;
                if (s == null) return false;
                _listed.Reset();
                Send(s, ExchangeMembers.List());
                return _listed.Wait(timeout);
            }

            public void Send(ExchangeSession session, ExchangeMembers frame) => TrySend(session, frame, 10000);

            private bool TrySend(ExchangeSession session, ExchangeMembers frame, int timeoutMs)
            {
                try
                {
                    if (!_write.Wait(timeoutMs)) return false;
                    try
                    {
                        using var cts = new CancellationTokenSource(timeoutMs);
                        session.Connection.SendAsync(frame, cts.Token).GetAwaiter().GetResult();
                        return true;
                    }
                    finally { _write.Release(); }
                }
                catch (Exception ex) when (ExchangeClient.IsNetworkFailure(ex) || ex is ExchangeFailure || ex is InvalidOperationException)
                {
                    return false;
                }
            }

            private void SetState(RemoteStreamState state)
            {
                if (_state == state) return;
                _state = state;
                _owner._host.StateChanged();
            }

            private void Pause(TimeSpan delay)
            {
                if (_stop.IsCancellationRequested) return;
                WaitHandle.WaitAny(new[] { _wake, _stop.Token.WaitHandle }, delay);
            }

            private async Task RunAsync()
            {
                while (!_stop.IsCancellationRequested && !_owner._disposed)
                {
                    if (_resetBackoff)
                    {
                        _resetBackoff = false;
                        _backoff.Reset();
                    }
                    ExchangeAccountEntry entry = Entry;
                    if (ExchangeControlLease.IsHeld(entry.Id))
                    {
                        SetState(RemoteStreamState.Yielded);
                        Pause(TimeSpan.FromMinutes(1));
                        continue;
                    }
                    SetState(RemoteStreamState.Connecting);
                    _lastConnectedDuration = TimeSpan.Zero;
                    _sessionEstablished = false;
                    string outcome;
                    try { outcome = await HoldOnceAsync(entry).ConfigureAwait(false); }
                    catch (Exception ex) when (!(ex is OutOfMemoryException))
                    {
                        // A fault nobody foresaw costs one stream, never the worker: log it and come back after the back-off.
                        RemoteCommandsLog.Fault("hold", ex);
                        outcome = "retry";
                    }
                    if (_stop.IsCancellationRequested) break;
                    switch (outcome)
                    {
                        case "server-without":
                            _wasDisconnected = false;
                            SetState(RemoteStreamState.ServerWithout);
                            Pause(ServerWithoutRetry);
                            continue;
                        case "sign-in":
                            _wasDisconnected = true;
                            SetState(RemoteStreamState.NeedsSignIn);
                            Pause(ServerWithoutRetry);
                            continue;
                    }
                    bool yielded = Interlocked.Exchange(ref _yieldedForLease, 0) != 0
                        || outcome == "yielded"
                        || ExchangeControlLease.IsHeld(entry.Id);
                    if (yielded) continue;
                    _wasDisconnected = true;
                    bool replaced = outcome == "session-replaced";
                    SetState(replaced ? RemoteStreamState.SessionReplaced : RemoteStreamState.Retrying);
                    Pause(_backoff.NextDelay(replaced, _lastConnectedDuration, _lastKeepaliveSeconds, _sessionEstablished));
                }
                _session?.Dispose();
            }

            /// <summary>One life of the resident stream; the code says why it ended.</summary>
            private async Task<string> HoldOnceAsync(ExchangeAccountEntry entry)
            {
                Interlocked.Exchange(ref _yieldedForLease, 0);
                string token = entry.LoadSecret()?.Token ?? "";
                ExchangeOutcome<ExchangeSession> opened;
                try { opened = await _owner._client.OpenResidentAsync(entry, ExchangeWire.ProposedKeepaliveSeconds, _stop.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return "stopped"; }
                if (!opened.Ok || opened.Value == null)
                {
                    if (!ExchangeCodes.AsksForPassword(opened.Code)) return "retry";
                    // The person signed in again while this attempt ran: the refusal is of the token they replaced.
                    if ((entry.LoadSecret()?.Token ?? "") != token) return "retry";
                    // Remembered like the refusal of any other stream, so the account's row offers the sign-in too.
                    if (ExchangeClipboardService.LearnFrom(entry, opened.Code, null)) _owner._host.AccountsChanged();
                    return "sign-in";
                }

                using ExchangeSession session = opened.Value; // closed on every way out, a thrown one included
                if (ExchangeClipboardService.LearnFrom(entry, null, session)) _owner._host.AccountsChanged();
                ExchangeWelcome w = session.Welcome;
                if (w.IsGuest || !w.Has(ExchangeWire.FeatureSealed)
                    || (!w.Has(ExchangeWire.FeatureCommand) && !w.Has(ExchangeWire.FeatureSchedule) && !w.Has(ExchangeWire.FeatureNotes) && !w.Has(ExchangeWire.FeatureCircle)))
                {
                    session.Dispose();
                    return "server-without";
                }
                if (ExchangeControlLease.IsHeld(entry.Id)) { session.Dispose(); return "yielded"; }

                _session = session;
                _sessionEstablished = true;
                int interval = (int)(w.KeepaliveSeconds >= 10 && w.KeepaliveSeconds <= 120 ? w.KeepaliveSeconds : ExchangeWire.ProposedKeepaliveSeconds);
                interval = Math.Min(interval, ExchangeWire.ProposedKeepaliveSeconds);
                _lastKeepaliveSeconds = interval;
                Interlocked.Exchange(ref _lastFrameTicks, DateTime.UtcNow.Ticks);
                using var alive = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                Task pulse = Task.Run(() => PulseAsync(session, interval, alive.Token));
                try
                {
                    // The first envelope goes at once after welcome to claim the control stream (DEVICE-EXCHANGE 7.2 and 1.34 item HP); list also teaches the keys.
                    if (!TrySend(session, ExchangeMembers.List(), 10000)) return "retry";
                    if (w.SupportsCircle)
                    {
                        HandleWelcomeCircle(entry, session, w);
                    }
                    Interlocked.Exchange(ref _connectedSinceUtcTicks, DateTime.UtcNow.Ticks);
                    SetState(RemoteStreamState.Online);
                    if (_wasDisconnected)
                    {
                        _wasDisconnected = false;
                        if (w.Has(ExchangeWire.FeatureNotes)) OnNotesStreamReconnected(entry);
                    }
                    DateTime lastList = DateTime.UtcNow;
                    while (!_stop.IsCancellationRequested)
                    {
                        ExchangeFrame? frame;
                        try { frame = await session.Connection.ReceiveAsync(true, _stop.Token).ConfigureAwait(false); }
                        catch (Exception ex) when (ExchangeClient.IsNetworkFailure(ex) || ex is ExchangeFailure || ex is InvalidOperationException)
                        {
                            return "retry";
                        }
                        if (frame == null) return "retry";
                        Interlocked.Exchange(ref _lastFrameTicks, DateTime.UtcNow.Ticks);
                        switch (frame.Type)
                        {
                            case "directory":
                                if (!ExchangeControlLease.IsHeld(entry.Id)) Interlocked.Exchange(ref _yieldedForLease, 0);
                                OnDirectory(entry, frame);
                                break;
                            case "command-request":
                                OnRequest(session, frame);
                                break;
                            case "command-result":
                                // The controller half (rule 25): an answer of our own request, still sealed to us.
                                OnResult(entry, frame);
                                break;
                            case "schedule-request":
                                OnScheduleRequest(entry, frame);
                                break;
                            case "schedule-result":
                                OnScheduleResult(entry, frame);
                                break;
                            case "notes_changed":
                                OnNotesChanged(entry, frame);
                                break;
                            case "circle-join-request":
                                OnCircleJoinRequest(entry, frame);
                                break;
                            case "circle-sas-start":
                                OnCircleSasStart(entry, frame);
                                break;
                            case "circle-sas-accept":
                                OnCircleSasAccept(entry, frame);
                                break;
                            case "circle-sas-reveal":
                                OnCircleSasReveal(entry, frame);
                                break;
                            case "circle-sas-abort":
                                OnCircleSasAbort(entry, frame);
                                break;
                            case "circle-box-arrived":
                                OnCircleBoxArrived(entry, session, frame);
                                break;
                            case "circle-box-queue":
                                OnCircleBoxQueue(entry, session, frame);
                                break;
                            case "session-replaced":
                                return "session-replaced";
                        }
                        if (DateTime.UtcNow - lastList > RelistEvery)
                        {
                            lastList = DateTime.UtcNow;
                            Send(session, ExchangeMembers.List());
                        }
                    }
                    return "stopped";
                }
                finally
                {
                    long since = Interlocked.Exchange(ref _connectedSinceUtcTicks, 0);
                    _lastConnectedDuration = since > 0 ? TimeSpan.FromTicks(Math.Max(0, DateTime.UtcNow.Ticks - since)) : TimeSpan.Zero;
                    alive.Cancel();
                    _session = null;
                    session.Dispose();
                    try { await pulse.ConfigureAwait(false); }
                    catch (OperationCanceledException) { }
                }
            }

            /// <summary>Keepalive every interval; a stream that brought nothing for three intervals is closed (7.3).</summary>
            private async Task PulseAsync(ExchangeSession session, int intervalSeconds, CancellationToken ct)
            {
                while (!ct.IsCancellationRequested)
                {
                    try { await Task.Delay(TimeSpan.FromSeconds(intervalSeconds), ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                    long quietTicks = DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastFrameTicks);
                    if (quietTicks > TimeSpan.FromSeconds(3 * intervalSeconds).Ticks || !TrySend(session, ExchangeMembers.Keepalive(), 5000))
                    {
                        session.Dispose(); // the receive loop sees the end and the worker reopens
                        return;
                    }
                }
            }

            private void OnDirectory(ExchangeAccountEntry entry, ExchangeFrame frame)
            {
                List<ExchangePeer> peers = ExchangeClient.PeersOf(frame);
                bool personalMode = _owner.ActivePersonalMode;
                List<ExchangePeer> verifiedCircle = RefreshVerifiedCircleMembers(entry, peers);
                var verifiedIds = new HashSet<string>(verifiedCircle.Select(p => p.DeviceId), StringComparer.Ordinal);
                ExchangeCircleSecret? circleState = personalMode ? _owner.ActiveCircleStore.Load(entry.Id) : null;
                ICollection<string>? evicted = circleState?.EvictedDeviceIds;
                bool learned;
                bool pruned = false;
                bool cachedName;
                List<ExchangePeer> controllers;
                lock (entry)
                {
                    cachedName = ExchangeDeviceName.CacheSelfName(entry, peers);
                    if (personalMode)
                    {
                        learned = ExchangePersonalMode.LearnVerified(entry.DeviceId, peers, entry.TrustedKeys, verifiedIds);
                        pruned = ExchangePersonalMode.PruneRetainedPeers(entry, peers, evicted);
                        controllers = peers.Where(p => p.DeviceId.Length > 0 && p.DeviceId != entry.DeviceId
                                && (evicted == null || !evicted.Contains(p.DeviceId))
                                && ExchangeRecipients.StateOf(p, entry.TrustedKeys.TryGetValue(p.DeviceId, out string? k) ? k : null) == ExchangePeerState.Trusted
                                && ((p.CircleCapable && verifiedIds.Contains(p.DeviceId))
                                    || ExchangePersonalMode.IsRetainedPeer(entry, p.DeviceId, p.Kem, p.CircleCapable, evicted)))
                            .ToList();
                    }
                    else
                    {
                        learned = ExchangeRecipients.Learn(entry.DeviceId, peers, entry.TrustedKeys);
                        controllers = peers.Where(p => p.DeviceId.Length > 0 && p.DeviceId != entry.DeviceId
                                && ExchangeRecipients.StateOf(p, entry.TrustedKeys.TryGetValue(p.DeviceId, out string? k) ? k : null) == ExchangePeerState.Trusted)
                            .ToList();
                    }
                }
                lock (this) { _allPeers = peers; _controllers = controllers; _circleVerifiedPeers = verifiedCircle; }
                if (learned || pruned || cachedName) _owner._host.AccountsChanged();
                _owner._host.DirectoryListed(entry.Id, controllers);
                _listed.Set();
            }

            private byte[] CircleScopeOf(ExchangeAccountEntry entry)
            {
                string endpoint = _lastPublicEndpoint.Length > 0 ? _lastPublicEndpoint : entry.Address;
                return ExchangeCircle.ServerScopeBytes(endpoint, entry.Login);
            }

            private void HandleWelcomeCircle(ExchangeAccountEntry entry, ExchangeSession session, ExchangeWelcome welcome)
            {
                string previousEndpoint = _lastPublicEndpoint;
                string normalizedNew = "";
                if (ExchangeCircle.TryNormalizePublicEndpoint(welcome.PublicEndpoint, out string ep))
                {
                    normalizedNew = ep;
                    _lastPublicEndpoint = ep;
                }
                else if (_lastPublicEndpoint.Length == 0 && ExchangeCircle.TryNormalizePublicEndpoint(entry.Address, out string fallbackEp))
                {
                    _lastPublicEndpoint = fallbackEp;
                }

                // Endpoint-change tag republish (section 3.4).
                if (previousEndpoint.Length > 0 && normalizedNew.Length > 0
                    && !string.Equals(previousEndpoint, normalizedNew, StringComparison.OrdinalIgnoreCase))
                {
                    ExchangeCircleSecret? state = _owner.ActiveCircleStore.Load(entry.Id);
                    if (state != null)
                    {
                        using ExchangeDeviceKey? ownKey = ExchangeClipboardService.LoadDeviceKey(entry);
                        if (ownKey != null)
                        {
                            ExchangeCircleRecord rec = ExchangeCircleWorkflow.BuildOwnRecord(state,
                                ExchangeCircle.ServerScopeBytes(normalizedNew, entry.Login), entry.DeviceId, ownKey.PublicKem);
                            TrySend(session, ExchangeMembers.CircleRecordPut(rec), 10000);
                        }
                    }
                }

                _circleBoxListing = false;
                _circleBoxRelistNeeded = false;
                _circleBoxNextOffset = 0;
                _pendingCircleBoxes.Clear();
                BeginCircleBoxList(session);
            }

            private List<ExchangePeer> RefreshVerifiedCircleMembers(ExchangeAccountEntry entry, List<ExchangePeer> peers)
            {
                var verified = new List<ExchangePeer>();
                ExchangeCircleSecret? state = _owner.ActiveCircleStore.Load(entry.Id);
                if (state == null) return verified;

                byte[]? secretRaw = ExchangeE2e.Base64UrlDecode(state.CircleSecret);
                if (secretRaw == null || secretRaw.Length != ExchangeCircle.CircleSecretSize) return verified;
                try
                {
                    byte[] scope = CircleScopeOf(entry);
                    var evicted = new HashSet<string>(state.EvictedDeviceIds, StringComparer.Ordinal);
                    bool changed = false;
                    lock (entry)
                    {
                        foreach (ExchangePeer p in peers)
                        {
                            if (string.IsNullOrEmpty(p.DeviceId) || p.DeviceId == entry.DeviceId || evicted.Contains(p.DeviceId))
                                continue;
                            string? trusted = entry.TrustedKeys.TryGetValue(p.DeviceId, out string? tk) ? tk : null;
                            bool keyChanged = !string.IsNullOrEmpty(trusted) && !string.Equals(trusted, p.Kem, StringComparison.Ordinal);
                            var caps = new List<string>();
                            if (p.Capable) caps.Add(ExchangeWire.CapabilityE2e);
                            if (p.CircleCapable) caps.Add(ExchangeWire.CapabilityCircle);
                            if (!ExchangeCircle.VerifyMember(secretRaw, state.CircleId, state.Epoch, scope, p.DeviceId, p.Kem, caps, p.Circle, keyChanged, out _))
                                continue;
                            verified.Add(p);
                            if (!state.VerifiedMemberIds.Contains(p.DeviceId, StringComparer.Ordinal))
                            {
                                state.VerifiedMemberIds.Add(p.DeviceId);
                                changed = true;
                            }
                        }
                    }
                    if (changed) _owner.ActiveCircleStore.Save(entry.Id, state);
                }
                finally
                {
                    ExchangeE2e.Wipe(secretRaw);
                }
                return verified;
            }

            private void BeginCircleBoxList(ExchangeSession session)
            {
                if (_circleBoxListing)
                {
                    _circleBoxRelistNeeded = true;
                    return;
                }
                _circleBoxListing = true;
                _circleBoxRelistNeeded = false;
                _circleBoxNextOffset = 0;
                _pendingCircleBoxes.Clear();
                if (!TrySend(session, ExchangeMembers.CircleBoxList(0), 10000))
                    _circleBoxListing = false;
            }

            private void OnCircleJoinRequest(ExchangeAccountEntry entry, ExchangeFrame frame)
            {
                string from = frame.Str("fromDeviceId");
                string linkId = frame.Str("linkId");
                string proof = frame.Str("proof");
                if (from.Length == 0 || linkId.Length == 0 || proof.Length == 0) return;
                try { _owner.CircleJoinRequestArrived?.Invoke(entry.Id, from, linkId, proof); }
                catch (Exception ex) when (!(ex is OutOfMemoryException)) { RemoteCommandsLog.Fault("circle-join-route", ex); }
            }

            private void OnCircleSasStart(ExchangeAccountEntry entry, ExchangeFrame frame)
            {
                string from = frame.Str("fromDeviceId");
                string sessionId = frame.Str("sessionId");
                string commit = frame.Str("commit");
                if (from.Length == 0 || sessionId.Length == 0 || commit.Length == 0) return;
                try { _owner.CircleSasStartArrived?.Invoke(entry.Id, from, sessionId, commit); }
                catch (Exception ex) when (!(ex is OutOfMemoryException)) { RemoteCommandsLog.Fault("circle-sas-start-route", ex); }
            }

            private void OnCircleSasAccept(ExchangeAccountEntry entry, ExchangeFrame frame)
            {
                string from = frame.Str("fromDeviceId");
                string sessionId = frame.Str("sessionId");
                string nonce = frame.Str("nonce");
                if (from.Length == 0 || sessionId.Length == 0 || nonce.Length == 0) return;
                try { _owner.CircleSasAcceptArrived?.Invoke(entry.Id, from, sessionId, nonce); }
                catch (Exception ex) when (!(ex is OutOfMemoryException)) { RemoteCommandsLog.Fault("circle-sas-accept-route", ex); }
            }

            private void OnCircleSasReveal(ExchangeAccountEntry entry, ExchangeFrame frame)
            {
                string from = frame.Str("fromDeviceId");
                string sessionId = frame.Str("sessionId");
                string nonce = frame.Str("nonce");
                if (from.Length == 0 || sessionId.Length == 0 || nonce.Length == 0) return;
                try { _owner.CircleSasRevealArrived?.Invoke(entry.Id, from, sessionId, nonce); }
                catch (Exception ex) when (!(ex is OutOfMemoryException)) { RemoteCommandsLog.Fault("circle-sas-reveal-route", ex); }
            }

            private void OnCircleSasAbort(ExchangeAccountEntry entry, ExchangeFrame frame)
            {
                string from = frame.Str("fromDeviceId");
                string sessionId = frame.Str("sessionId");
                string reason = frame.Str("reason");
                if (from.Length == 0 || sessionId.Length == 0) return;
                try { _owner.CircleSasAbortArrived?.Invoke(entry.Id, from, sessionId, reason); }
                catch (Exception ex) when (!(ex is OutOfMemoryException)) { RemoteCommandsLog.Fault("circle-sas-abort-route", ex); }
            }

            private void OnCircleBoxArrived(ExchangeAccountEntry entry, ExchangeSession session, ExchangeFrame frame)
            {
                int count = (int)Math.Max(0, frame.Long("count"));
                try { _owner.CircleBoxArrived?.Invoke(entry.Id, count); }
                catch (Exception ex) when (!(ex is OutOfMemoryException)) { RemoteCommandsLog.Fault("circle-box-arrived-route", ex); }
                BeginCircleBoxList(session);
            }

            private void OnCircleBoxQueue(ExchangeAccountEntry entry, ExchangeSession session, ExchangeFrame frame)
            {
                ExchangeCircleBoxQueue queue = ExchangeCircleBoxQueue.From(frame);
                _pendingCircleBoxes.AddRange(queue.Records);
                if (queue.More && queue.Records.Count > 0)
                {
                    _circleBoxNextOffset += queue.Records.Count;
                    if (!TrySend(session, ExchangeMembers.CircleBoxList(_circleBoxNextOffset), 10000))
                        _circleBoxListing = false;
                    return;
                }

                List<ExchangeCircleBoxRecord> batch = _pendingCircleBoxes.ToList();
                _pendingCircleBoxes.Clear();
                _circleBoxListing = false;
                ProcessCircleBoxBatch(entry, session, batch);
                if (_circleBoxRelistNeeded)
                    BeginCircleBoxList(session);
            }

            private void RememberRejectedBox(string boxId)
            {
                if (!_rejectedBoxIds.Add(boxId)) return;
                _rejectedBoxOrder.Enqueue(boxId);
                while (_rejectedBoxOrder.Count > MaxRejectedBoxIds)
                    _rejectedBoxIds.Remove(_rejectedBoxOrder.Dequeue());
            }

            private void ProcessCircleBoxBatch(ExchangeAccountEntry entry, ExchangeSession session, List<ExchangeCircleBoxRecord> batch)
            {
                var secretCandidates = new List<(ExchangeCircleBoxRecord Record, byte[] BoxHash)>();
                foreach (ExchangeCircleBoxRecord rec in batch)
                {
                    if (_rejectedBoxIds.Contains(rec.BoxId)) continue;
                    if (string.Equals(rec.Kind, ExchangeWire.CircleBoxKindJoin, StringComparison.Ordinal))
                    {
                        try { _owner.CircleJoinBoxArrived?.Invoke(entry.Id, rec); }
                        catch (Exception ex) when (!(ex is OutOfMemoryException)) { RemoteCommandsLog.Fault("circle-join-box-route", ex); }
                        continue;
                    }
                    if (!ExchangeCircleRotation.TryComputeBoxHash(rec.BoxJson, out byte[]? boxHash, out string hashFailure) || boxHash == null)
                    {
                        RejectCircleBox(entry.Id, rec.BoxId, hashFailure);
                        continue;
                    }
                    secretCandidates.Add((rec, boxHash));
                }

                // Process strictly by (epoch ascending, boxHash ascending) per section 6.3.
                secretCandidates.Sort((a, b) =>
                {
                    int epochCmp = a.Record.Epoch.CompareTo(b.Record.Epoch);
                    return epochCmp != 0 ? epochCmp : ExchangeCircleRotation.CompareBoxHash(a.BoxHash, b.BoxHash);
                });

                using ExchangeDeviceKey? ownKey = ExchangeClipboardService.LoadDeviceKey(entry);
                if (ownKey == null) return;

                foreach ((ExchangeCircleBoxRecord rec, _) in secretCandidates)
                {
                    ExchangeCircleSecret? state = _owner.ActiveCircleStore.Load(entry.Id);
                    if (state == null) continue;

                    Dictionary<string, byte[]> trustedMemberKems = BuildTrustedCircleMemberKems(entry, state);
                    var evicted = new HashSet<string>(state.EvictedDeviceIds, StringComparer.Ordinal);
                    ExchangeCircle.TryFromHex(state.EpochBoxHash, out byte[]? localHashBytes);

                    ExchangeCircleRotationResult result = ExchangeCircleRotation.EvaluateSecretBox(
                        rec.BoxJson, rec.Epoch, rec.ContextRef, entry.DeviceId, ownKey,
                        state.CircleId, state.Epoch, localHashBytes, trustedMemberKems, evicted);

                    if (result.Decision == ExchangeCircleRotationDecision.Reject)
                    {
                        RejectCircleBox(entry.Id, rec.BoxId, result.Reason);
                        continue;
                    }

                    if (result.Decision == ExchangeCircleRotationDecision.KeepCurrent)
                    {
                        if (result.ShouldAck)
                            TrySend(session, ExchangeMembers.CircleBoxAck(rec.BoxId), 10000);
                        continue;
                    }

                    ApplyAdoptedRotation(entry, session, ownKey, state, rec.BoxId, result);
                }
            }

            private Dictionary<string, byte[]> BuildTrustedCircleMemberKems(ExchangeAccountEntry entry, ExchangeCircleSecret state)
            {
                var kems = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                var evicted = new HashSet<string>(state.EvictedDeviceIds, StringComparer.Ordinal);
                List<ExchangePeer> snapshot;
                lock (this) snapshot = _allPeers.ToList();
                lock (entry)
                {
                    foreach (string memberId in state.VerifiedMemberIds)
                    {
                        if (string.IsNullOrEmpty(memberId) || memberId == entry.DeviceId || evicted.Contains(memberId)) continue;
                        if (!entry.TrustedKeys.TryGetValue(memberId, out string? trustedKem)) continue;
                        ExchangePeer? peer = snapshot.FirstOrDefault(p => p.DeviceId == memberId);
                        if (peer != null && peer.Kem.Length > 0 && !string.Equals(peer.Kem, trustedKem, StringComparison.Ordinal))
                            continue; // key-changed member is never trusted for rotation
                        byte[]? raw = ExchangeClipboardService.DecodeKem(trustedKem);
                        if (raw != null && ExchangeDeviceKey.IsValidPublicPoint(raw))
                            kems[memberId] = raw;
                    }
                }
                return kems;
            }

            private void ApplyAdoptedRotation(ExchangeAccountEntry entry, ExchangeSession session,
                ExchangeDeviceKey ownKey, ExchangeCircleSecret state, string boxId, ExchangeCircleRotationResult result)
            {
                ExchangeCircleSecretPayload payload = result.Payload!;
                state.CircleSecret = payload.CircleSecret;
                state.Epoch = payload.Epoch;
                state.EpochBoxHash = result.BoxHash != null ? ExchangeCircle.ToLowerHex(result.BoxHash) : "";
                state.EvictedDeviceIds = result.MergedRemovedDeviceIds.OrderBy(x => x, StringComparer.Ordinal).ToList();
                state.VerifiedMemberIds.RemoveAll(id => result.MergedRemovedDeviceIds.Contains(id));
                _owner.ActiveCircleStore.Save(entry.Id, state);

                bool removedAnyKey = false;
                lock (entry)
                {
                    foreach (string gone in result.MergedRemovedDeviceIds)
                        if (entry.TrustedKeys.Remove(gone)) removedAnyKey = true;
                }
                if (removedAnyKey) _owner._host.AccountsChanged();

                byte[] scope = CircleScopeOf(entry);
                ExchangeCircleRecord ownRecord = ExchangeCircleWorkflow.BuildOwnRecord(state, scope, entry.DeviceId, ownKey.PublicKem);
                TrySend(session, ExchangeMembers.CircleRecordPut(ownRecord), 10000);
                if (result.ShouldAck) TrySend(session, ExchangeMembers.CircleBoxAck(boxId), 10000);

                // Losing remover follow-up rotation E+1 -> E+2 (sections 1.3 and 6.3).
                if (result.NeedsFollowUpRotation && state.Epoch < ExchangeCircle.MaxEpoch)
                    RunFollowUpRotation(entry, session, ownKey, state, payload.RemovedDeviceIds, scope);

                try { _owner.CircleRotationApplied?.Invoke(entry.Id, result); }
                catch (Exception ex) when (!(ex is OutOfMemoryException)) { RemoteCommandsLog.Fault("circle-rotation-route", ex); }
            }

            private void RunFollowUpRotation(ExchangeAccountEntry entry, ExchangeSession session,
                ExchangeDeviceKey ownKey, ExchangeCircleSecret state, IReadOnlyCollection<string> winnerRemoved, byte[] scope)
            {
                var winnerSet = new HashSet<string>(winnerRemoved, StringComparer.Ordinal);
                var missingRemoved = state.EvictedDeviceIds
                    .Where(id => !winnerSet.Contains(id))
                    .Take(ExchangeCircleRotation.MaxRemovedDeviceIds)
                    .ToList();
                if (missingRemoved.Count == 0) return;

                Dictionary<string, byte[]> memberKems = BuildTrustedCircleMemberKems(entry, state);
                var recipients = memberKems
                    .Take(ExchangeCircle.MaxRecipients)
                    .Select(kv => new ExchangeE2eRecipient(kv.Key, kv.Value))
                    .ToList();

                uint nextEpoch = state.Epoch + 1;
                byte[] nextSecretRaw = new byte[ExchangeCircle.CircleSecretSize];
                string nextHashHex = "";
                try
                {
                    ExchangeE2e.FillRandom(nextSecretRaw);
                    string nextSecretB64 = ExchangeE2e.Base64UrlEncode(nextSecretRaw);
                    if (recipients.Count > 0)
                    {
                        var followPayload = new ExchangeCircleSecretPayload
                        {
                            Version = ExchangeCircle.CircleVersion,
                            CircleId = state.CircleId,
                            Epoch = nextEpoch,
                            PrevEpoch = state.Epoch,
                            CircleSecret = nextSecretB64,
                            RemovedDeviceIds = missingRemoved,
                            IssuedAt = ExchangeCircleWorkflow.UtcIsoNow(),
                        };
                        string boxJson = ExchangeCircleRotation.SealSecretBox(followPayload, entry.DeviceId, ownKey, recipients, out byte[] nextHash);
                        nextHashHex = ExchangeCircle.ToLowerHex(nextHash);
                        string followBoxId = ExchangeEnrollment.NewDeviceId();
                        List<string> toIds = recipients.Select(r => r.DeviceId).ToList();
                        if (!TrySend(session, ExchangeMembers.CircleBoxPut(followBoxId, ExchangeWire.CircleBoxKindSecret,
                            nextEpoch.ToString(System.Globalization.CultureInfo.InvariantCulture), nextEpoch, toIds, boxJson), 10000))
                            return;
                    }
                    state.CircleSecret = nextSecretB64;
                    state.Epoch = nextEpoch;
                    state.EpochBoxHash = nextHashHex;
                    _owner.ActiveCircleStore.Save(entry.Id, state);
                    ExchangeCircleRecord followRec = ExchangeCircleWorkflow.BuildOwnRecord(state, scope, entry.DeviceId, ownKey.PublicKem);
                    TrySend(session, ExchangeMembers.CircleRecordPut(followRec), 10000);
                }
                finally
                {
                    ExchangeE2e.Wipe(nextSecretRaw);
                }
            }

            private void RejectCircleBox(string entryId, string boxId, string reason)
            {
                RememberRejectedBox(boxId);
                string redacted = ExchangeCircle.HashPrefix8(boxId);
                RemoteCommandsLog.SealedFailed("circle:" + redacted, reason);
                try { _owner.CircleBoxRejected?.Invoke(entryId, redacted, reason); }
                catch (Exception ex) when (!(ex is OutOfMemoryException)) { RemoteCommandsLog.Fault("circle-reject-route", ex); }
            }

            private void OnRequest(ExchangeSession session, ExchangeFrame frame)
            {
                string requestId = frame.Str("requestId");
                string box = frame.JsonOf("box");
                string clearFrom = frame.Str("fromDeviceId");
                if (!RemoteControl.IsRequestId(requestId) || box.Length == 0)
                {
                    RemoteCommandsLog.SealedFailed(clearFrom, "malformed");
                    return;
                }
                var pending = new Pending { Worker = this, Session = session, ClearFrom = clearFrom, RequestId = requestId, BoxJson = box };
                // The queue is bounded: a flood waits for nothing and is dropped unanswered, like a box that does not open.
                bool queued = _owner.TryQueue(pending);
                if (!queued) RemoteCommandsLog.SealedFailed(clearFrom, "queue-full");
            }

            /// <summary>
            /// A <c>command-result</c> of our own request: handed to the controller unopened - only the controller
            /// knows which request it waits for, and the box is sealed to this device alone.
            /// </summary>
            private void OnResult(ExchangeAccountEntry entry, ExchangeFrame frame)
            {
                string requestId = frame.Str("requestId");
                string box = frame.JsonOf("box");
                if (!RemoteControl.IsRequestId(requestId) || box.Length == 0) return;
                try { _owner.ResultArrived?.Invoke(entry.Id, requestId, box); }
                catch (Exception ex) when (!(ex is OutOfMemoryException)) { RemoteCommandsLog.Fault("result-route", ex); }
            }

            private void OnScheduleRequest(ExchangeAccountEntry entry, ExchangeFrame frame)
            {
                if (!TryReadScheduleRequest(frame, out string clearFrom, out string requestId, out string box)) return;
                try { _owner.ScheduleRequestArrived?.Invoke(entry.Id, clearFrom, requestId, box); }
                catch (Exception ex) when (!(ex is OutOfMemoryException)) { RemoteCommandsLog.Fault("schedule-request-route", ex); }
            }

            private void OnScheduleResult(ExchangeAccountEntry entry, ExchangeFrame frame)
            {
                if (!TryReadScheduleResult(frame, out string clearFrom, out string requestId, out string box, out string reason)) return;
                try { _owner.ScheduleResultArrived?.Invoke(entry.Id, clearFrom, requestId, box, reason); }
                catch (Exception ex) when (!(ex is OutOfMemoryException)) { RemoteCommandsLog.Fault("schedule-result-route", ex); }
            }

            private void OnNotesChanged(ExchangeAccountEntry entry, ExchangeFrame frame)
            {
                if (!TryReadNotesChanged(frame, out long notesRevision)) return;
                try { _owner.NotesChangedArrived?.Invoke(entry.Id, notesRevision); }
                catch (Exception ex) when (!(ex is OutOfMemoryException)) { RemoteCommandsLog.Fault("notes-changed-route", ex); }
            }

            private void OnNotesStreamReconnected(ExchangeAccountEntry entry)
            {
                try { _owner.NotesStreamReconnected?.Invoke(entry.Id); }
                catch (Exception ex) when (!(ex is OutOfMemoryException)) { RemoteCommandsLog.Fault("notes-reconnect-route", ex); }
            }

            /// <summary>
            /// Opens a frame's box far enough to learn its sender and verb - the out-of-band classification of rule 12
            /// (a power-cancel admitted while a power request waits; a duplicate registered on the standing wait). A
            /// best effort: anything this cannot read keeps its place in the queue.
            /// </summary>
            public bool TryPeek(Pending p, out string controller, out string verb)
            {
                controller = ""; verb = "";
                ExchangeAccountEntry entry = Entry;
                using ExchangeDeviceKey? key = ExchangeClipboardService.LoadDeviceKey(entry);
                if (key == null) return false;
                string context = RemoteControl.RequestContext(p.RequestId);
                bool opened = TryOpen(entry, key, context, p.BoxJson, out byte[]? payload, out byte[]? contentKey, out string failure);
                if (!opened && failure == "untrusted-key" && ListAndWait(TimeSpan.FromSeconds(5)))
                    opened = TryOpen(entry, key, context, p.BoxJson, out payload, out contentKey, out failure);
                ExchangeE2e.Wipe(contentKey);
                if (!opened || payload == null) return false;
                RemoteControlRequest? request = RemoteControlRequest.TryParse(payload, out _);
                Array.Clear(payload, 0, payload.Length);
                if (request == null) return false;
                if (!ExchangeE2e.TryReadSender(p.BoxJson, out string? from, out _) || string.IsNullOrEmpty(from)) return false;
                controller = from!;
                verb = request.Verb;
                return true;
            }
        }
    }

    /// <summary>
    /// Reconnect back-off and stability window for the resident control stream (DEVICE-EXCHANGE 1.41 item IK):
    /// established-session short drops advance 1, 2, 4, 8, 16, 30 s with jitter and escalate to 60, 120, 300 s after
    /// 5 consecutive short-lived drops; connect failures stay on 1, 2, 4, 8, 16 s (unless already in slow mode from
    /// <c>session-replaced</c> or rapid session drops) so outage recovery reconnects within 30 s;
    /// <c>session-replaced</c> switches immediately to the slow schedule without resetting.
    /// </summary>
    internal sealed class ExchangeReconnectBackoff
    {
        internal static readonly int[] NormalSeconds = { 1, 2, 4, 8, 16, 30 };
        internal static readonly int[] ConnectFailureSeconds = { 1, 2, 4, 8, 16 };
        internal static readonly int[] SlowSeconds = { 60, 120, 300 };
        internal const int RapidDropThreshold = 5;
        internal const int MaxStabilitySeconds = 30;

        private readonly Func<double> _unitRandom;
        private int _normalIndex;
        private int _slowIndex;
        private int _consecutiveShortDrops;
        private bool _slowMode;

        public ExchangeReconnectBackoff(Func<double>? unitRandom = null)
        {
            if (unitRandom != null) { _unitRandom = unitRandom; }
            else
            {
                var rng = new Random();
                _unitRandom = () => rng.NextDouble();
            }
        }

        public bool IsSlowMode => _slowMode;
        public int ConsecutiveShortDrops => _consecutiveShortDrops;

        public static TimeSpan StabilityWindow(int keepaliveSeconds)
            => TimeSpan.FromSeconds(Math.Min(MaxStabilitySeconds, Math.Max(1, keepaliveSeconds)));

        public void Reset()
        {
            _normalIndex = 0;
            _slowIndex = 0;
            _consecutiveShortDrops = 0;
            _slowMode = false;
        }

        public TimeSpan NextDelay(bool sessionReplaced, TimeSpan connectedDuration, int keepaliveSeconds, bool sessionEstablished = true)
        {
            if (sessionReplaced)
            {
                _slowMode = true;
                int baseSec = SlowSeconds[Math.Min(_slowIndex, SlowSeconds.Length - 1)];
                if (_slowIndex < SlowSeconds.Length - 1) _slowIndex++;
                return ApplyJitter(baseSec);
            }

            if (sessionEstablished && connectedDuration >= StabilityWindow(keepaliveSeconds))
            {
                Reset();
                return ApplyJitter(NormalSeconds[0]);
            }

            if (!sessionEstablished)
            {
                if (_slowMode)
                {
                    int slowSec = SlowSeconds[Math.Min(_slowIndex, SlowSeconds.Length - 1)];
                    if (_slowIndex < SlowSeconds.Length - 1) _slowIndex++;
                    return ApplyJitter(slowSec);
                }

                int connectSec = ConnectFailureSeconds[Math.Min(_normalIndex, ConnectFailureSeconds.Length - 1)];
                if (_normalIndex < ConnectFailureSeconds.Length - 1) _normalIndex++;
                return ApplyJitter(connectSec);
            }

            _consecutiveShortDrops++;
            if (_slowMode || _consecutiveShortDrops >= RapidDropThreshold)
            {
                _slowMode = true;
                int baseSec = SlowSeconds[Math.Min(_slowIndex, SlowSeconds.Length - 1)];
                if (_slowIndex < SlowSeconds.Length - 1) _slowIndex++;
                return ApplyJitter(baseSec);
            }

            int normalSec = NormalSeconds[Math.Min(_normalIndex, NormalSeconds.Length - 1)];
            if (_normalIndex < NormalSeconds.Length - 1) _normalIndex++;
            return ApplyJitter(normalSec);
        }

        private TimeSpan ApplyJitter(int baseSeconds)
        {
            double u = Math.Max(0.0, Math.Min(1.0, _unitRandom()));
            double factor = 0.8 + 0.4 * u; // +/-20% jitter
            return TimeSpan.FromMilliseconds(Math.Max(1, Math.Round(baseSeconds * 1000.0 * factor)));
        }
    }
}
