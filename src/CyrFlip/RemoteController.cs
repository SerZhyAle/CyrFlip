using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CyrFlip
{
    /// <summary>One verb of a target's <c>commands</c> answer, as C2 offers it (rule 14).</summary>
    internal sealed class RemoteTargetVerb
    {
        public string Name = "";
        public string Summary = "";
        public string Risk = "";
        public string Confirm = RemoteControl.ConfirmGrant;
        public int TimeoutMs = 30000;
        public List<RemoteTargetArg> Args = new List<RemoteTargetArg>();
    }

    /// <summary>One argument of a target verb, as C2 shows it: a field of the kind the manifest states.</summary>
    internal sealed class RemoteTargetArg
    {
        public string Name = "";
        /// <summary><c>string</c>, <c>path</c>, <c>int</c>, <c>bool</c>, <c>enum</c> or <c>guid</c>.</summary>
        public string Kind = "";
        public bool Required;
        public List<string> Values = new List<string>();
    }

    /// <summary>
    /// The answer a target gave one sent command (C2 shows it under the verb), or the controller's own
    /// <c>timeout</c> of rule 13 - <c>failed</c>, exit 2, the outcome not proven, never <c>done</c>.
    /// </summary>
    internal sealed class RemoteTargetAnswer
    {
        public string Verb = "";
        public string Status = "failed";
        public int Exit = AppCommandExit.Failed;
        public string? Reason;
        public Dictionary<string, object>? Data;
        /// <summary>No <c>command-result</c> arrived within the controller's wait budget (rule 13).</summary>
        public bool TimedOut;

        public string Outcome => Status + (string.IsNullOrEmpty(Reason) ? "" : ":" + Reason);
    }

    /// <summary>
    /// The controller half of REMOTE-CONTROL (rule 25, ticket CYRFLP-0156): C1's devices that declare
    /// <c>command-v1</c>, the <c>commands</c> verb cache per <c>deviceId</c> and <c>cliVersion</c> (rule 14), the send
    /// of a <c>command-request</c> over the resident control stream with the wait budget of rule 13, and C3's own
    /// record of what was sent. The exchange server is the sole carrier: every device shows <c>transport-server</c>
    /// and no Drive packet exists (DEVICE-EXCHANGE item CU). Nothing here touches a window: the context reads
    /// <see cref="Snapshot"/> on the UI thread and the window draws it.
    /// </summary>
    internal sealed class RemoteController : IDisposable
    {
        private readonly ExchangeCommandListener _listener;
        private readonly ConcurrentDictionary<string, PendingSend> _waits = new ConcurrentDictionary<string, PendingSend>(StringComparer.Ordinal);
        private readonly object _gate = new object();
        /// <summary>The <c>commands</c> cache of rule 14, per target <c>deviceId</c>; its <c>cliVersion</c> is part of the key's value.</summary>
        private readonly Dictionary<string, RemoteTargetDevice> _targets = new Dictionary<string, RemoteTargetDevice>(StringComparer.Ordinal);
        private readonly List<string> _sent = new List<string>(); // raw C3 lines, oldest first, the last 20
        private string _chosenDevice = "";
        private string _chosenEntry = "";
        private int _requestCount;
        private volatile bool _disposed;

        public RemoteController(ExchangeCommandListener listener)
        {
            _listener = listener;
            _listener.ResultArrived += OnResult;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _listener.ResultArrived -= OnResult;
            foreach (KeyValuePair<string, PendingSend> wait in _waits) wait.Value.Done.TrySetResult(null);
            _waits.Clear();
        }

        /// <summary>One target as C1 and C2 show it: its presence, its cached verbs and status, and the answer of the last send.</summary>
        internal sealed class RemoteTargetDevice
        {
            public string DeviceId = "";
            public string Name = "";
            public string Product = "";
            public bool Online;
            public long LastSeenUtcTicks;
            /// <summary>The <c>cliVersion</c> the cached verbs were read under (the cache's second key, rule 14).</summary>
            public string CliVersion = "";
            public List<RemoteTargetVerb> Verbs = new List<RemoteTargetVerb>();
            /// <summary>C1's state line: the <c>status</c> answer's data, once asked (rule 14).</summary>
            public Dictionary<string, object>? StatusData;
            public RemoteTargetAnswer? LastAnswer;
        }

        private sealed class PendingSend
        {
            public string EntryId = "";
            public string DeviceId = "";
            public string Verb = "";
            public int WaitSeconds;
            public TaskCompletionSource<RemoteControlAnswer?> Done
                = new TaskCompletionSource<RemoteControlAnswer?>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        // ------------------------------------------------------------------ what the window reads

        /// <summary>The controller's state for the view, on the UI thread: the chosen target and C3's lines.</summary>
        internal sealed class ControllerSnapshot
        {
            public string ChosenEntry = "";
            public string ChosenDevice = "";
            public RemoteTargetDevice? Chosen;
            /// <summary>A send to the chosen device is waiting for its answer (C2's <c>waiting</c> line).</summary>
            public string WaitingVerb = "";
            public List<string> Sent = new List<string>(); // raw lines, newest first
        }

        internal ControllerSnapshot Snapshot()
        {
            var snap = new ControllerSnapshot { ChosenEntry = _chosenEntry, ChosenDevice = _chosenDevice };
            lock (_gate)
            {
                if (_chosenDevice.Length > 0 && _targets.TryGetValue(_chosenDevice, out RemoteTargetDevice? t)) snap.Chosen = t;
                foreach (KeyValuePair<string, PendingSend> wait in _waits)
                    if (wait.Value.DeviceId == _chosenDevice && wait.Value.Verb.Length > 0) { snap.WaitingVerb = wait.Value.Verb; break; }
                snap.Sent = _sent.Reverse<string>().ToList();
            }
            return snap;
        }

        /// <summary>C1's rows: the targets the account's directories listed as declaring <c>command-v1</c>, with their caches.</summary>
        internal List<RemoteTargetDevice> TargetsOf(IReadOnlyList<ExchangePeer> peers, string ownDeviceId)
        {
            var shown = new List<RemoteTargetDevice>();
            lock (_gate)
            {
                foreach (ExchangePeer peer in peers)
                {
                    if (!peer.CommandCapable || peer.DeviceId.Length == 0 || peer.DeviceId == ownDeviceId) continue;
                    if (!_targets.TryGetValue(peer.DeviceId, out RemoteTargetDevice? target))
                    {
                        target = new RemoteTargetDevice { DeviceId = peer.DeviceId };
                        _targets[peer.DeviceId] = target;
                    }
                    target.Name = ExchangeRecipients.NameOf(peer);
                    target.Product = peer.Product;
                    target.Online = peer.Online;
                    target.LastSeenUtcTicks = peer.LastSeenUtcTicks;
                    shown.Add(target);
                }
            }
            return shown;
        }

        /// <summary>Picking a C1 row (rule 14): the person chose this target; C2 opens on its verbs.</summary>
        internal void Choose(string entryId, string deviceId)
        {
            lock (_gate) { _chosenEntry = entryId; _chosenDevice = deviceId; }
        }

        // ------------------------------------------------------------------ sending (rule 13's budget, rule 25's carrier)

        /// <summary>
        /// Sends one verb to one target and waits for its answer within rule 13's budget: the verb's own timeout plus
        /// 60 seconds of possible confirmation, or <c>effectiveWait + 60 + 30</c> for a <c>device-power</c> verb. The
        /// request is sealed to the target alone and leaves on the entry's resident control stream; the answer is
        /// opened by <see cref="OnResult"/>. No answer in time is the controller's <c>timeout</c> - <c>failed</c>,
        /// exit 2, never <c>done</c>.
        /// </summary>
        internal async Task<RemoteTargetAnswer> SendAsync(ExchangeAccountEntry entry, ExchangePeer target, string verb,
            Dictionary<string, object>? args)
        {
            if (_disposed) return new RemoteTargetAnswer { Verb = verb };
            string requestId = Interlocked.Increment(ref _requestCount).ToString(CultureInfo.InvariantCulture) + "-"
                + Guid.NewGuid().ToString("N");
            bool power = IsPowerVerb(target.DeviceId, verb, args);
            int delaySeconds = PowerDelayOf(args);
            var pending = new PendingSend
            {
                EntryId = entry.Id,
                DeviceId = target.DeviceId,
                Verb = verb,
                WaitSeconds = power
                    ? RemoteControl.PowerWaitBudgetSeconds(delaySeconds)
                    : VerbBudgetOf(target.DeviceId, verb),
            };
            _waits[requestId] = pending;
            RemoteTargetAnswer answer;
            try
            {
                string? box = Seal(entry, target, requestId, verb, args, power);
                bool sent = box != null
                    && _listener.SendControllerFrame(entry.Id, ExchangeMembers.CommandRequest(target.DeviceId, requestId, box));
                if (!sent)
                {
                    answer = new RemoteTargetAnswer { Verb = verb, Status = "failed", Exit = AppCommandExit.Failed, Reason = "not-sent" };
                }
                else
                {
                    // Rule 13's budget: no command-result within it answers timeout - failed, exit 2, never done.
                    Task finished = await Task.WhenAny(pending.Done.Task,
                        Task.Delay(TimeSpan.FromSeconds(pending.WaitSeconds))).ConfigureAwait(false);
                    if (finished != pending.Done.Task && !pending.Done.Task.IsCompleted)
                    {
                        _waits.TryRemove(requestId, out _);
                        return Record(target, new RemoteTargetAnswer
                        {
                            Verb = verb, Status = "failed", Exit = AppCommandExit.NotProven, Reason = "timeout", TimedOut = true,
                        });
                    }
                    RemoteControlAnswer? result = pending.Done.Task.Result;
                    answer = result == null
                        ? new RemoteTargetAnswer { Verb = verb }
                        : new RemoteTargetAnswer { Verb = verb, Status = result.Status, Exit = result.Exit, Reason = result.Reason, Data = result.Data };
                }
            }
            finally
            {
                _waits.TryRemove(requestId, out _);
            }
            return Record(target, answer);
        }

        /// <summary>Rule 13's ordinary budget: the verb's own timeout (default 30 s, at most 600) plus 60 seconds of confirmation.</summary>
        private int VerbBudgetOf(string deviceId, string verb)
        {
            lock (_gate)
                if (_targets.TryGetValue(deviceId, out RemoteTargetDevice? t))
                {
                    RemoteTargetVerb? known = t.Verbs.FirstOrDefault(v => v.Name == verb);
                    if (known != null) return RemoteControl.VerbWaitBudgetSeconds(known.TimeoutMs);
                }
            return RemoteControl.ConsentMarginSeconds + 30;
        }

        private bool IsPowerVerb(string deviceId, string verb, Dictionary<string, object>? args)
        {
            if (args != null && args.ContainsKey("delay-seconds")) return true;
            lock (_gate)
                if (_targets.TryGetValue(deviceId, out RemoteTargetDevice? t)
                    && t.Verbs.FirstOrDefault(v => v.Name == verb) is RemoteTargetVerb known)
                    return known.Risk == RemoteControl.DevicePowerClass;
            return false;
        }

        private static int PowerDelayOf(Dictionary<string, object>? args)
        {
            if (args != null && args.TryGetValue("delay-seconds", out object? raw)
                && raw is string text && int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int delay)
                && delay >= 0) return delay;
            return 0;
        }

        /// <summary>Seals the request of rule 5 to the target alone; null when this device holds no key or the target's key is not trusted yet.</summary>
        private string? Seal(ExchangeAccountEntry entry, ExchangePeer target, string requestId, string verb,
            Dictionary<string, object>? args, bool power)
        {
            using ExchangeDeviceKey? key = ExchangeClipboardService.LoadDeviceKey(entry);
            if (key == null) return null;
            byte[]? kem;
            lock (entry) kem = ExchangeRecipients.TrustedKemOf(entry.TrustedKeys, target.DeviceId, ExchangeClipboardService.DecodeKem);
            if (kem == null && _listener.WaitForDirectory(entry.Id, TimeSpan.FromSeconds(5)))
                lock (entry) kem = ExchangeRecipients.TrustedKemOf(entry.TrustedKeys, target.DeviceId, ExchangeClipboardService.DecodeKem);
            if (kem == null) return null;
            var payload = new Dictionary<string, object>
            {
                ["v"] = 1,
                ["verb"] = verb,
                ["args"] = args ?? new Dictionary<string, object>(),
                // A power request must still be inside its time window when its countdown ends (rule 22), so its
                // ttl is the largest the contract allows; an ordinary verb keeps the default.
                ["issuedAt"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                ["ttlSeconds"] = power ? RemoteControl.MaxTtlSeconds : RemoteControl.DefaultTtlSeconds,
            };
            try
            {
                string box = ExchangeE2e.SealBox(RemoteControl.RequestContext(requestId),
                    Encoding.UTF8.GetBytes(RemoteControl.Json().Serialize(payload)), entry.DeviceId, key,
                    new[] { new ExchangeE2eRecipient(target.DeviceId, kem) }, out byte[] contentKey);
                ExchangeE2e.Wipe(contentKey);
                return box;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is System.Security.Cryptography.CryptographicException)
            {
                return null;
            }
        }

        /// <summary>Opens a <c>command-result</c> that arrived for one of our waits and settles it; anything else is dropped.</summary>
        private void OnResult(string entryId, string requestId, string boxJson)
        {
            if (_disposed || !_waits.TryGetValue(requestId, out PendingSend? pending) || pending.EntryId != entryId) return;
            ExchangeAccountEntry? entry = _listener.EntryOf(entryId);
            if (entry == null) return;
            using ExchangeDeviceKey? key = ExchangeClipboardService.LoadDeviceKey(entry);
            if (key == null) return;
            // null: a box that did not open - the wait ends, the log line says failed
            pending.Done.TrySetResult(OpenAnswer(entry, key, requestId, boxJson, pending.DeviceId));
        }

        /// <summary>
        /// Opens the box of a <c>command-result</c> with the key trusted for the device the request went to; null when it
        /// does not open. A box from any other device is refused, even one whose own key this entry trusts.
        /// </summary>
        internal static RemoteControlAnswer? OpenAnswer(ExchangeAccountEntry entry, ExchangeDeviceKey key, string requestId,
            string boxJson, string targetDeviceId)
        {
            byte[]? targetKem;
            lock (entry) targetKem = ExchangeRecipients.TrustedKemOf(entry.TrustedKeys, targetDeviceId, ExchangeClipboardService.DecodeKem);
            if (!ExchangeE2e.TryOpenBox(RemoteControl.ResultContext(requestId), boxJson, entry.DeviceId, key,
                from => string.Equals(from, targetDeviceId, StringComparison.Ordinal) ? targetKem : null,
                out byte[]? payload, out byte[]? contentKey, out string _)) return null;
            ExchangeE2e.Wipe(contentKey);
            if (payload == null) return null;
            RemoteControlAnswer? answer = ParseAnswer(payload);
            Array.Clear(payload, 0, payload.Length);
            return answer;
        }

        private static RemoteControlAnswer? ParseAnswer(byte[] utf8)
        {
            try
            {
                if (!(RemoteControl.Json().DeserializeObject(Encoding.UTF8.GetString(utf8)) is Dictionary<string, object> root)) return null;
                return new RemoteControlAnswer
                {
                    Status = root.TryGetValue("status", out object? s) && s is string status ? status : "failed",
                    Exit = root.TryGetValue("exit", out object? e) && e is int exit ? exit : AppCommandExit.Failed,
                    Reason = root.TryGetValue("reason", out object? r) && r is string reason ? reason : null,
                    Data = root.TryGetValue("data", out object? d) && d is Dictionary<string, object> data ? data : null,
                };
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException)
            {
                return null;
            }
        }

        /// <summary>Records the answer: C3's line, the <c>commands</c> cache of rule 14, C1's status line, C2's answer line.</summary>
        private RemoteTargetAnswer Record(ExchangePeer target, RemoteTargetAnswer answer)
        {
            lock (_gate)
            {
                if (!_targets.TryGetValue(target.DeviceId, out RemoteTargetDevice? device))
                {
                    device = new RemoteTargetDevice { DeviceId = target.DeviceId, Name = ExchangeRecipients.NameOf(target) };
                    _targets[target.DeviceId] = device;
                }
                device.LastAnswer = answer;
                if (answer.Verb == "commands" && answer.Data != null) LearnVerbs(device, answer.Data);
                if (answer.Verb == "status" && answer.Status == "done") device.StatusData = answer.Data;
                _sent.Add(SentLine(DateTime.Now, device.Name, device.DeviceId, answer));
                while (_sent.Count > RemoteCommandsLog.RecentLines) _sent.RemoveAt(0);
            }
            return answer;
        }

        /// <summary>Rule 14's cache: the verbs of a <c>commands</c> answer, keyed per <c>deviceId</c> and <c>cliVersion</c>.</summary>
        private static void LearnVerbs(RemoteTargetDevice device, Dictionary<string, object> data)
        {
            string cliVersion = data.TryGetValue("cliVersion", out object? v) && v is string version ? version : "";
            if (cliVersion.Length == 0 || !(data.TryGetValue("commands", out object? raw) && raw is object[] commands)) return;
            var verbs = new List<RemoteTargetVerb>();
            foreach (object item in commands)
            {
                if (!(item is Dictionary<string, object> c)) continue;
                string name = c.TryGetValue("name", out object? n) && n is string s ? s : "";
                if (name.Length == 0) continue;
                string confirm = RemoteControl.ConfirmGrant;
                if (c.TryGetValue("remote", out object? rawRemote) && rawRemote is Dictionary<string, object> remoteMap
                    && remoteMap.TryGetValue("confirm", out object? rawConfirm) && rawConfirm is string confirmText
                    && string.Equals(confirmText, RemoteControl.ConfirmDevice, StringComparison.Ordinal))
                    confirm = RemoteControl.ConfirmDevice;
                var verb = new RemoteTargetVerb
                {
                    Name = name,
                    Summary = c.TryGetValue("summary", out object? sum) && sum is string summary ? summary : name,
                    Risk = c.TryGetValue("risk", out object? r) && r is string risk ? risk : "safe",
                    Confirm = confirm,
                    TimeoutMs = c.TryGetValue("timeoutMs", out object? t) && t is int timeout ? timeout : 30000,
                };
                if (c.TryGetValue("args", out object? rawArgs) && rawArgs is object[] args)
                    foreach (object argItem in args)
                    {
                        if (!(argItem is Dictionary<string, object> a)) continue;
                        var arg = new RemoteTargetArg
                        {
                            Name = a.TryGetValue("name", out object? an) && an is string argName ? argName : "",
                            Kind = a.TryGetValue("kind", out object? k) && k is string kind ? kind : "string",
                            Required = a.TryGetValue("required", out object? req) && req is bool required && required,
                        };
                        if (a.TryGetValue("values", out object? rawValues) && rawValues is object[] values)
                            foreach (object value in values) if (value is string text) arg.Values.Add(text);
                        if (arg.Name.Length > 0) verb.Args.Add(arg);
                    }
                verbs.Add(verb);
            }
            device.CliVersion = cliVersion;
            device.Verbs = verbs;
        }

        /// <summary>
        /// C3's line in the shape of <see cref="RemoteCommandsLog.Request"/>: local time, and the short id after the name,
        /// which <see cref="RemoteControlWords.Display"/> takes off - without it a name ending in brackets loses them.
        /// </summary>
        internal static string SentLine(DateTime at, string deviceName, string deviceId, RemoteTargetAnswer answer)
            => at.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " | " + RemoteControlWords.CleanName(deviceName)
                + " (" + RemoteCommandsLog.Short(deviceId) + ") | " + RemoteCommandsLog.Clean(answer.Verb, 40)
                + " | - | " + answer.Outcome + " | exit " + answer.Exit.ToString(CultureInfo.InvariantCulture);
    }
}
