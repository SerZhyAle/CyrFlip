using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CyrFlip
{
    /// <summary>Outcome of writing a one-time <c>.fmslink</c> file atomically with current-user-only ACL.</summary>
    internal enum LinkFileWriteOutcome
    {
        Written,
        MissingFolder,
        Exists,
        NoSpace,
        IoError,
    }

    /// <summary>Outcome of reading a one-time <c>.fmslink</c> file once (max 4096 bytes, strict UTF-8).</summary>
    internal enum LinkFileReadOutcome
    {
        Ok,
        NotFound,
        IoError,
        Invalid,
    }

    /// <summary>Non-secret device row returned by <c>exchange devices</c> (APP-COMMANDS 0.15 + REMOTE-CONTROL 0.29 rule 36).</summary>
    internal sealed class ExchangePersonalDeviceRow
    {
        public string DeviceId { get; set; } = "";
        public string Name { get; set; } = "";
        public string Product { get; set; } = "";
        public string Program => RemoteControlWords.ProgramName(Product);
        public bool Online { get; set; }
        public string LastSeen { get; set; } = "";
        public bool ThisDevice { get; set; }
        public bool Linked { get; set; }
        public uint CircleEpoch { get; set; }

        public Dictionary<string, object> ToDictionary()
        {
            var dict = new Dictionary<string, object>
            {
                ["deviceId"] = DeviceId,
                ["name"] = Name,
                ["product"] = Product,
                ["program"] = Program,
                ["online"] = Online,
                ["lastSeen"] = LastSeen,
                ["thisDevice"] = ThisDevice,
                ["linked"] = Linked,
            };
            if (Linked && CircleEpoch > 0)
                dict["circleEpoch"] = (int)CircleEpoch;
            return dict;
        }
    }

    /// <summary>Snapshot returned by <see cref="IExchangePersonalCommandHost.SnapshotDevicesAsync"/> with zero network I/O.</summary>
    internal sealed class ExchangePersonalDeviceSnapshot
    {
        public string State { get; set; } = "no-account";
        public bool StreamOnline { get; set; }
        public IReadOnlyList<ExchangePersonalDeviceRow> Devices { get; set; } = Array.Empty<ExchangePersonalDeviceRow>();
    }

    /// <summary>
    /// Host seam for <see cref="AppCommandsExchangePersonal"/>: isolates file ACL writes, path checks, circle state,
    /// listener peers, account persistence, T5 audit logging, and quiet mode-change notices for unit testing.
    /// </summary>
    internal interface IExchangePersonalCommandHost
    {
        bool DeclareSchedule { get; }
        string DefaultDeviceName { get; }
        string CurrentMode { get; }
        IExchangeCircleSecretStore CircleSecrets { get; }
        ExchangeCircleLinkSession LinkSession { get; }
        int JoinBoxPollAttempts { get; }
        int JoinBoxPollDelayMs { get; }

        long NowUnixSeconds();
        ExchangeClient CreateClient();

        Task<IReadOnlyList<ExchangeAccountEntry>> SnapshotAccountsAsync(CancellationToken ct);
        Task<IReadOnlyList<ExchangePeer>> CachedPeersAsync(string entryId, CancellationToken ct);
        Task<ExchangePersonalDeviceSnapshot> SnapshotDevicesAsync(CancellationToken ct);

        Task<(OutputPlan? Plan, AppCommandResponse? Refusal)> ResolveOutFileAsync(
            string target, string workingDir, bool overwrite, Func<string, string> T, CancellationToken ct);
        LinkFileWriteOutcome WriteLinkFile(string fullPath, string content, bool overwrite);
        LinkFileReadOutcome ReadLinkFile(string fullPath, long nowUnix, out ExchangeCircleLinkParse parse);

        Task ActivatePersonalAccountAsync(ExchangeAccountEntry entry, bool isNew, CancellationToken ct);
        Task SaveAccountsAndRelistAsync(CancellationToken ct);
        Task ApplyModeChangeAsync(string nextMode, uint callerPid, bool restoredGrants, CancellationToken ct);
        void LogLinkHash(string site, string linkIdHash8);
    }

    /// <summary>
    /// Strictly local-only CLI handlers for <c>exchange link</c> (<c>--out</c> / <c>--from</c>), <c>exchange devices</c>,
    /// <c>exchange device-remove</c>, and <c>exchange mode</c> (CYRFLP-0605, <c>REMOTE-CONTROL</c> 0.29 rule 36 P24,
    /// <c>APP-COMMANDS</c> 0.15). None of these verbs carries a <c>remote</c> member; secrets and caller paths never appear
    /// in responses, messages, or logs.
    /// </summary>
    internal static class AppCommandsExchangePersonal
    {
        public const string LinkVerb = "exchange link";
        public const string DevicesVerb = "exchange devices";
        public const string DeviceRemoveVerb = "exchange device-remove";
        public const string ModeVerb = "exchange mode";

        public const string OutcomeLinkWritten = "link-written";
        public const string OutcomeLinked = "linked";
        public const string OutcomeUntrusted = "untrusted";
        public const string OutcomeRemoved = "removed";
        public const string OutcomeChanged = "changed";
        public const string OutcomeAlready = "already";

        internal const int NetworkBoundMs = 25000;
        internal const int DefaultJoinBoxPollAttempts = 30;
        internal const int DefaultJoinBoxPollDelayMs = 500;

        public static async Task<AppCommandResponse> LinkAsync(
            AppCommandInvocation invocation,
            string workingDir,
            IExchangePersonalCommandHost host,
            Func<string, string> T,
            CancellationToken ct)
        {
            if (invocation == null) throw new ArgumentNullException(nameof(invocation));
            if (host == null) throw new ArgumentNullException(nameof(host));
            if (T == null) throw new ArgumentNullException(nameof(T));

            string? outOpt = invocation.Option("out");
            string? fromOpt = invocation.Option("from");
            bool hasOut = outOpt != null;
            bool hasFrom = fromOpt != null;
            if (hasOut == hasFrom)
                return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    Localization.Format(T, "Give exactly one of {0}.", "--out, --from"));

            if (hasOut)
                return await LinkOutAsync(invocation, outOpt!, workingDir, host, T, ct).ConfigureAwait(false);
            return await LinkFromAsync(invocation, fromOpt!, workingDir, host, T, ct).ConfigureAwait(false);
        }

        private static async Task<AppCommandResponse> LinkOutAsync(
            AppCommandInvocation invocation,
            string outOpt,
            string workingDir,
            IExchangePersonalCommandHost host,
            Func<string, string> T,
            CancellationToken ct)
        {
            bool overwrite = invocation.Flag("overwrite");
            (OutputPlan? plan, AppCommandResponse? refusal) = await host
                .ResolveOutFileAsync(outOpt, workingDir, overwrite, T, ct)
                .ConfigureAwait(false);
            if (refusal != null) return refusal;
            if (plan == null)
                return AppCommandResponse.Failed(AppCommandReasons.WriteFailed, AppCommandExit.Failed,
                    T("Could not write the link file."));

            IReadOnlyList<ExchangeAccountEntry> accounts = await host.SnapshotAccountsAsync(ct).ConfigureAwait(false);
            ExchangeAccountEntry? entry = PickPrimaryCircleAccount(accounts, host.CircleSecrets);
            if (entry == null)
                return AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                    T("Sign in to an exchange server first, on the Exchange server page of the settings."));

            using ExchangeDeviceKey? ownKey = ExchangeClipboardService.LoadDeviceKey(entry);
            if (ownKey == null)
                return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                    T("This device's key could not be loaded. Sign in again."));

            ExchangeClient client = host.CreateClient();
            using var netCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            netCts.CancelAfter(NetworkBoundMs);

            ExchangeOutcome<ExchangeSession> opened = await client.OpenAsync(entry, netCts.Token).ConfigureAwait(false);
            if (!opened.Ok || opened.Value == null)
                return MapExchangeFailure(opened.Code, ct, netCts.IsCancellationRequested, ExchangeContext.Send, T);

            ExchangeCircleLinkData? createdLink = null;
            try
            {
                using ExchangeSession session = opened.Value;
                if (!session.Welcome.SupportsCircle)
                    return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                        T("This server needs an update for personal mode. The program keeps working as before."));

                ExchangeOutcome<ExchangeCircleRecord> boot = await ExchangeCircleWorkflow
                    .BootstrapAsync(client, session, entry, ownKey, host.CircleSecrets, netCts.Token)
                    .ConfigureAwait(false);
                if (!boot.Ok)
                    return MapExchangeFailure(boot.Code, ct, netCts.IsCancellationRequested, ExchangeContext.Send, T);

                ExchangeOutcome<ExchangePairingCode> pairing = await client
                    .PairingRequestAsync(session, netCts.Token)
                    .ConfigureAwait(false);
                if (!pairing.Ok || pairing.Value == null)
                    return MapExchangeFailure(pairing.Code, ct, netCts.IsCancellationRequested, ExchangeContext.Send, T);

                long nowUnix = host.NowUnixSeconds();
                long? expUnix = pairing.Value.ExpiresAtUnix > 0 ? pairing.Value.ExpiresAtUnix : (long?)null;
                if (!host.LinkSession.TryCreateLink(entry, session.Welcome, ownKey, pairing.Value.Code, nowUnix, expUnix,
                    out createdLink, out string linkText, out string reason) || createdLink == null)
                {
                    return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                        T("Could not create a device link right now."));
                }

                LinkFileWriteOutcome written = host.WriteLinkFile(plan.Path, linkText, overwrite);
                if (written != LinkFileWriteOutcome.Written)
                    return MapWriteFailure(written, T);

                string hash8 = ExchangeCircle.HashPrefix8(createdLink.LinkId);
                string expiresAt = FormatUnixUtc(createdLink.ExpiresAtUnix);
                host.LogLinkHash("link-out", hash8);
                await host.ActivatePersonalAccountAsync(entry, isNew: false, ct).ConfigureAwait(false);

                return AppCommandResponse.Done(
                    T("Link file created."),
                    new Dictionary<string, object>
                    {
                        ["outcome"] = OutcomeLinkWritten,
                        ["linkIdHash"] = hash8,
                        ["expiresAt"] = expiresAt,
                    });
            }
            finally
            {
                if (createdLink != null)
                {
                    createdLink.LinkSecret = "";
                    createdLink.PairingCode = "";
                }
            }
        }

        private static async Task<AppCommandResponse> LinkFromAsync(
            AppCommandInvocation invocation,
            string fromOpt,
            string workingDir,
            IExchangePersonalCommandHost host,
            Func<string, string> T,
            CancellationToken ct)
        {
            string fullPath = AppCommandsExchangeAccount.ResolvePath(fromOpt, workingDir);
            if (fullPath.Length == 0)
                return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    Localization.Format(T, "The option \"{0}\" does not take this value.", "--from"));

            long nowUnix = host.NowUnixSeconds();
            LinkFileReadOutcome readOutcome = host.ReadLinkFile(fullPath, nowUnix, out ExchangeCircleLinkParse parsed);
            if (readOutcome == LinkFileReadOutcome.NotFound)
                return AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                    Localization.Format(T, "Could not read the file given in {0}.", "--from"));
            if (readOutcome == LinkFileReadOutcome.IoError)
                return AppCommandResponse.Failed(AppCommandReasons.IoError, AppCommandExit.IoError,
                    Localization.Format(T, "Could not read the file given in {0}.", "--from"));
            if (readOutcome != LinkFileReadOutcome.Ok || !parsed.Ok || parsed.Link == null)
            {
                string msg = parsed.Reason == "link-expired"
                    ? T("The link file has expired.")
                    : T("The link file is not valid.");
                return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage, msg);
            }

            ExchangeCircleLinkData src = parsed.Link;
            if (!string.Equals(src.Transport, ExchangeCircleLink.TransportServer, StringComparison.Ordinal))
            {
                src.LinkSecret = "";
                src.PairingCode = "";
                return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    T("Only server link files are supported."));
            }

            var linkCopy = new ExchangeCircleLinkData
            {
                Transport = src.Transport,
                Host = src.Host,
                Port = src.Port,
                Endpoint = src.Endpoint,
                Fingerprint = src.Fingerprint,
                Login = src.Login,
                PairingCode = src.PairingCode,
                LinkId = src.LinkId,
                LinkSecret = src.LinkSecret,
                InviterDeviceId = src.InviterDeviceId,
                InviterKemSha256 = src.InviterKemSha256,
                ExpiresAtUnix = src.ExpiresAtUnix,
            };
            // Wipe parsed source immediately so only one copy exists for the request lifetime.
            src.LinkSecret = "";
            src.PairingCode = "";

            string linkIdHash = ExchangeCircle.HashPrefix8(linkCopy.LinkId);
            string explicitDeviceName = ExchangeDeviceName.NormalizeUserName(invocation.Option("device-name"));

            ExchangeClient client = host.CreateClient();
            using var netCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            netCts.CancelAfter(NetworkBoundMs);

            try
            {
                // Pre-send TLS certificate verification before sending pairing code.
                ExchangePin initialPin = string.IsNullOrEmpty(linkCopy.Fingerprint)
                    ? ExchangePin.None
                    : new ExchangePin(linkCopy.Fingerprint, "");
                ExchangeOutcome<ExchangeTrustResult> probe = await client
                    .ProbeAsync(linkCopy.Host, linkCopy.Port, initialPin, netCts.Token)
                    .ConfigureAwait(false);
                if (!probe.Ok || probe.Value == null)
                    return MapExchangeFailure(probe.Code, ct, netCts.IsCancellationRequested, ExchangeContext.Enroll, T);

                ExchangeTrustResult trust = probe.Value;
                ExchangePin finalPin;
                switch (trust.Kind)
                {
                    case ExchangeTrustKind.Platform:
                        finalPin = ExchangePin.None;
                        break;
                    case ExchangeTrustKind.PinMatched:
                    case ExchangeTrustKind.PinRenewed:
                        finalPin = new ExchangePin(trust.ObservedLeaf, trust.ObservedKey);
                        break;
                    case ExchangeTrustKind.Changed:
                        return UntrustedResponse(trust.ObservedLeaf, mismatch: true, T);
                    default:
                        return UntrustedResponse(trust.ObservedLeaf, mismatch: false, T);
                }

                IReadOnlyList<ExchangeAccountEntry> accounts = await host.SnapshotAccountsAsync(ct).ConfigureAwait(false);
                ExchangeAccountEntry? existing = ExchangeEnrollment.FindSameIdentity(accounts, linkCopy.Host, linkCopy.Port, linkCopy.Login);
                string deviceName = explicitDeviceName.Length > 0
                    ? explicitDeviceName
                    : (existing != null ? "" : host.DefaultDeviceName);
                ExchangeOutcome<ExchangeAccountEntry> enrolled = await ExchangeEnrollment.JoinAsync(client, new ExchangeJoinRequest
                {
                    Host = linkCopy.Host,
                    Port = linkCopy.Port,
                    Pin = finalPin,
                    Login = linkCopy.Login,
                    PairingCode = linkCopy.PairingCode,
                    DeviceName = deviceName,
                    DeclareSchedule = host.DeclareSchedule,
                }, existing, netCts.Token).ConfigureAwait(false);
                linkCopy.PairingCode = "";

                if (!enrolled.Ok || enrolled.Value == null)
                {
                    if (enrolled.Trust != null && enrolled.Trust.Kind == ExchangeTrustKind.Changed)
                        return UntrustedResponse(enrolled.Trust.ObservedLeaf, mismatch: true, T);
                    if (enrolled.Code == ExchangeCodes.CertificateUntrusted)
                        return UntrustedResponse(enrolled.Trust?.ObservedLeaf ?? "", mismatch: false, T);
                    return MapExchangeFailure(enrolled.Code, ct, netCts.IsCancellationRequested, ExchangeContext.Enroll, T);
                }

                ExchangeAccountEntry entry = enrolled.Value;
                using ExchangeDeviceKey? ownKey = ExchangeClipboardService.LoadDeviceKey(entry);
                if (ownKey == null)
                    return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                        T("This device's key could not be loaded. Sign in again."));

                ExchangeOutcome<ExchangeSession> opened = await client.OpenAsync(entry, netCts.Token).ConfigureAwait(false);
                if (!opened.Ok || opened.Value == null)
                    return MapExchangeFailure(opened.Code, ct, netCts.IsCancellationRequested, ExchangeContext.Send, T);

                using ExchangeSession session = opened.Value;
                if (!session.Welcome.SupportsCircle)
                    return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                        T("This server needs an update for personal mode. The program keeps working as before."));

                byte[]? linkSecretRaw = ExchangeE2e.Base64UrlDecode(linkCopy.LinkSecret);
                byte[]? linkIdRaw = ExchangeE2e.Base64UrlDecode(linkCopy.LinkId);
                byte[]? ikRaw = ExchangeE2e.Base64UrlDecode(linkCopy.InviterKemSha256);
                if (linkSecretRaw == null || linkIdRaw == null || ikRaw == null)
                {
                    ExchangeE2e.Wipe(linkSecretRaw);
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("The link file is not valid."));
                }

                byte[] joinProof;
                try
                {
                    byte[] scope = ExchangeCircleWorkflow.ScopeBytesOf(entry, session.Welcome);
                    joinProof = ExchangeCircleLink.ComputeJoinProof(linkSecretRaw, linkIdRaw, scope,
                        linkCopy.InviterDeviceId, ikRaw, entry.DeviceId, ownKey.PublicKem);
                }
                finally
                {
                    ExchangeE2e.Wipe(linkSecretRaw);
                }

                ExchangeOutcome<bool> req = await client
                    .CircleJoinRequestAsync(session, linkCopy.InviterDeviceId, linkCopy.LinkId,
                        ExchangeE2e.Base64UrlEncode(joinProof), netCts.Token)
                    .ConfigureAwait(false);
                if (!req.Ok)
                    return MapExchangeFailure(req.Code, ct, netCts.IsCancellationRequested, ExchangeContext.Send, T);

                ExchangeCircleBoxRecord? joinBox = null;
                int attempts = Math.Max(1, host.JoinBoxPollAttempts);
                int delayMs = Math.Max(0, host.JoinBoxPollDelayMs);
                for (int i = 0; i < attempts && !netCts.IsCancellationRequested; i++)
                {
                    ExchangeOutcome<ExchangeCircleBoxQueue> list = await client
                        .CircleBoxListAsync(session, 0, netCts.Token)
                        .ConfigureAwait(false);
                    if (list.Ok && list.Value != null)
                    {
                        joinBox = list.Value.Records.FirstOrDefault(r =>
                            string.Equals(r.Kind, ExchangeWire.CircleBoxKindJoin, StringComparison.Ordinal)
                            && string.Equals(r.ContextRef, linkCopy.LinkId, StringComparison.Ordinal));
                        if (joinBox != null) break;
                    }
                    if (i + 1 < attempts && delayMs > 0)
                    {
                        try { await Task.Delay(delayMs, netCts.Token).ConfigureAwait(false); }
                        catch (OperationCanceledException) { break; }
                    }
                }

                if (joinBox == null)
                    return AppCommandResponse.Failed(AppCommandReasons.Timeout, AppCommandExit.NotProven,
                        T("CyrFlip did not answer in time. It may still be working."));

                ExchangeOutcome<ExchangeCircleRecord> completed = await ExchangeCircleWorkflow
                    .CompleteLinkJoinAsync(client, session, entry, ownKey, host.CircleSecrets, linkCopy, joinBox, netCts.Token)
                    .ConfigureAwait(false);
                if (!completed.Ok || completed.Value == null)
                    return MapExchangeFailure(completed.Code, ct, netCts.IsCancellationRequested, ExchangeContext.Send, T);

                host.LogLinkHash("link-from", linkIdHash);
                await host.ActivatePersonalAccountAsync(entry, existing == null, ct).ConfigureAwait(false);

                return AppCommandResponse.Done(
                    T("This device is now linked."),
                    new Dictionary<string, object>
                    {
                        ["outcome"] = OutcomeLinked,
                        ["linkIdHash"] = linkIdHash,
                        ["circleEpoch"] = (int)completed.Value.Epoch,
                    });
            }
            finally
            {
                linkCopy.LinkSecret = "";
                linkCopy.PairingCode = "";
            }
        }

        public static async Task<AppCommandResponse> DevicesAsync(
            IExchangePersonalCommandHost host,
            Func<string, string> T,
            CancellationToken ct)
        {
            if (host == null) throw new ArgumentNullException(nameof(host));
            if (T == null) throw new ArgumentNullException(nameof(T));

            ExchangePersonalDeviceSnapshot snapshot = await host.SnapshotDevicesAsync(ct).ConfigureAwait(false);
            var devices = snapshot.Devices.Select(d => d.ToDictionary()).ToArray();
            var data = new Dictionary<string, object>
            {
                ["state"] = snapshot.State,
                ["streamOnline"] = snapshot.StreamOnline,
                ["devices"] = devices,
            };
            string message = devices.Length == 0
                ? T("No known exchange devices.")
                : AppCommandsInspection.ListMessage(
                    Localization.Format(T, "Known exchange devices: {0}.", devices.Length.ToString(CultureInfo.InvariantCulture)),
                    data,
                    ("devices", new[] { "name", "program", "online", "thisDevice", "linked" }));
            return AppCommandResponse.Done(message, data);
        }

        public static async Task<AppCommandResponse> DeviceRemoveAsync(
            AppCommandInvocation invocation,
            IExchangePersonalCommandHost host,
            Func<string, string> T,
            CancellationToken ct)
        {
            if (invocation == null) throw new ArgumentNullException(nameof(invocation));
            if (host == null) throw new ArgumentNullException(nameof(host));
            if (T == null) throw new ArgumentNullException(nameof(T));

            if (!invocation.Flag("yes"))
                return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    Localization.Format(T, "The option \"{0}\" is required.", "--yes"));

            string targetDeviceId = (invocation.Option("device") ?? "").Trim();
            if (targetDeviceId.Length == 0)
                return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    Localization.Format(T, "The option \"{0}\" is required.", "--device"));

            IReadOnlyList<ExchangeAccountEntry> accounts = await host.SnapshotAccountsAsync(ct).ConfigureAwait(false);
            var active = accounts.Where(e => !e.IsGuest && !e.NeedsSignIn && e.DeviceId.Length > 0).ToList();
            if (active.Count == 0)
                return AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                    T("Sign in to an exchange server first, on the Exchange server page of the settings."));

            if (active.Any(e => string.Equals(e.DeviceId, targetDeviceId, StringComparison.Ordinal)))
                return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    T("Use exchange sign-out to remove this device."));

            ExchangeAccountEntry? matchedEntry = null;
            IReadOnlyList<ExchangePeer> matchedPeers = Array.Empty<ExchangePeer>();
            foreach (ExchangeAccountEntry entry in active)
            {
                IReadOnlyList<ExchangePeer> cached = await host.CachedPeersAsync(entry.Id, ct).ConfigureAwait(false);
                if (cached.Any(p => string.Equals(p.DeviceId, targetDeviceId, StringComparison.Ordinal)))
                {
                    matchedEntry = entry;
                    matchedPeers = cached;
                    break;
                }
            }

            ExchangeClient client = host.CreateClient();
            using var netCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            netCts.CancelAfter(NetworkBoundMs);

            if (matchedEntry == null)
            {
                // Fall back to live directory lookup when cached peers do not hold the target id yet.
                string? lastNetworkCode = null;
                foreach (ExchangeAccountEntry entry in active)
                {
                    ExchangeOutcome<ExchangeSession> opened = await client.OpenAsync(entry, netCts.Token).ConfigureAwait(false);
                    if (!opened.Ok || opened.Value == null)
                    {
                        lastNetworkCode = opened.Code;
                        continue;
                    }
                    using ExchangeSession session = opened.Value;
                    ExchangeOutcome<List<ExchangePeer>> listed = await client.ListAsync(session, netCts.Token).ConfigureAwait(false);
                    if (listed.Ok && listed.Value != null
                        && listed.Value.Any(p => string.Equals(p.DeviceId, targetDeviceId, StringComparison.Ordinal)))
                    {
                        return await RemoveOnOpenedSessionAsync(client, session, entry, targetDeviceId, listed.Value, host, T, ct, netCts)
                            .ConfigureAwait(false);
                    }
                }
                if (lastNetworkCode != null && active.Count == 1)
                    return MapExchangeFailure(lastNetworkCode, ct, netCts.IsCancellationRequested, ExchangeContext.Send, T);
                return AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                    T("No matching device was found."));
            }

            ExchangeOutcome<ExchangeSession> openMatched = await client.OpenAsync(matchedEntry, netCts.Token).ConfigureAwait(false);
            if (!openMatched.Ok || openMatched.Value == null)
                return MapExchangeFailure(openMatched.Code, ct, netCts.IsCancellationRequested, ExchangeContext.Send, T);

            using (ExchangeSession session = openMatched.Value)
            {
                ExchangeOutcome<List<ExchangePeer>> listed = await client.ListAsync(session, netCts.Token).ConfigureAwait(false);
                IReadOnlyList<ExchangePeer> peers = listed.Ok && listed.Value != null ? listed.Value : matchedPeers;
                return await RemoveOnOpenedSessionAsync(client, session, matchedEntry, targetDeviceId, peers, host, T, ct, netCts)
                    .ConfigureAwait(false);
            }
        }

        private static async Task<AppCommandResponse> RemoveOnOpenedSessionAsync(
            ExchangeClient client,
            ExchangeSession session,
            ExchangeAccountEntry entry,
            string targetDeviceId,
            IReadOnlyList<ExchangePeer> peers,
            IExchangePersonalCommandHost host,
            Func<string, string> T,
            CancellationToken outerCt,
            CancellationTokenSource netCts)
        {
            ExchangeCircleSecret? state = host.CircleSecrets.Load(entry.Id);
            if (state != null && !string.IsNullOrEmpty(state.CircleId))
            {
                using ExchangeDeviceKey? ownKey = ExchangeClipboardService.LoadDeviceKey(entry);
                if (ownKey == null)
                    return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed,
                        T("This device's key could not be loaded. Sign in again."));

                ExchangeOutcome<uint> rotated = await ExchangeCircleWorkflow.RemoveMemberAsync(
                    client, session, entry, ownKey, host.CircleSecrets, targetDeviceId, peers, netCts.Token)
                    .ConfigureAwait(false);
                if (!rotated.Ok)
                    return MapExchangeFailure(rotated.Code, outerCt, netCts.IsCancellationRequested, ExchangeContext.Send, T);

                await host.SaveAccountsAndRelistAsync(outerCt).ConfigureAwait(false);
                return AppCommandResponse.Done(
                    T("Device removed and circle key rotated."),
                    new Dictionary<string, object>
                    {
                        ["outcome"] = OutcomeRemoved,
                        ["deviceId"] = targetDeviceId,
                        ["rotated"] = true,
                        ["circleEpoch"] = (int)rotated.Value,
                    });
            }

            try
            {
                await session.Connection.SendAsync(ExchangeMembers.Revoke(targetDeviceId), netCts.Token).ConfigureAwait(false);
                await session.Connection.Stream.FlushAsync(netCts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ExchangeClient.IsNetworkFailure(ex))
            {
                return MapExchangeFailure(ExchangeClient.CodeOf(ex, session.Connection, netCts.Token, true),
                    outerCt, netCts.IsCancellationRequested, ExchangeContext.Send, T);
            }

            lock (entry) entry.TrustedKeys.Remove(targetDeviceId);
            await host.SaveAccountsAndRelistAsync(outerCt).ConfigureAwait(false);
            return AppCommandResponse.Done(
                T("Device removed."),
                new Dictionary<string, object>
                {
                    ["outcome"] = OutcomeRemoved,
                    ["deviceId"] = targetDeviceId,
                    ["rotated"] = false,
                });
        }

        public static async Task<AppCommandResponse> ModeAsync(
            AppCommandInvocation invocation,
            uint callerPid,
            IExchangePersonalCommandHost host,
            Func<string, string> T,
            CancellationToken ct)
        {
            if (invocation == null) throw new ArgumentNullException(nameof(invocation));
            if (host == null) throw new ArgumentNullException(nameof(host));
            if (T == null) throw new ArgumentNullException(nameof(T));

            string? rawMode = invocation.Option("mode");
            if (rawMode == null)
                return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    Localization.Format(T, "The option \"{0}\" is required.", "mode"));

            string trimmed = rawMode.Trim().ToLowerInvariant();
            if (trimmed != AppConfig.RemoteAccessModePersonal && trimmed != AppConfig.RemoteAccessModeStrict)
                return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    Localization.Format(T, "The option \"{0}\" does not take this value.", "mode"));

            string current = AppConfig.NormalizeRemoteAccessMode(host.CurrentMode);
            if (trimmed == AppConfig.RemoteAccessModePersonal && current != AppConfig.RemoteAccessModePersonal && !invocation.Flag("yes"))
                return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                    Localization.Format(T, "The option \"{0}\" is required.", "--yes"));

            if (string.Equals(current, trimmed, StringComparison.Ordinal))
            {
                return AppCommandResponse.Done(
                    Localization.Format(T, "Access mode is already {0}.", ModeWord(trimmed, T)),
                    new Dictionary<string, object>
                    {
                        ["outcome"] = OutcomeAlready,
                        ["mode"] = trimmed,
                        ["changed"] = false,
                        ["restoredGrants"] = false,
                    });
            }

            bool restoredGrants = trimmed == AppConfig.RemoteAccessModeStrict;
            await host.ApplyModeChangeAsync(trimmed, callerPid, restoredGrants, ct).ConfigureAwait(false);

            string message = restoredGrants
                ? T("Access mode set to Strict. Previous permissions were restored.")
                : T("Access mode set to Personal.");
            return AppCommandResponse.Done(
                message,
                new Dictionary<string, object>
                {
                    ["outcome"] = OutcomeChanged,
                    ["mode"] = trimmed,
                    ["changed"] = true,
                    ["restoredGrants"] = restoredGrants,
                });
        }

        // ---- helpers ----

        internal static ExchangeAccountEntry? PickPrimaryCircleAccount(
            IReadOnlyList<ExchangeAccountEntry> accounts,
            IExchangeCircleSecretStore circleStore)
        {
            ExchangeAccountEntry? linked = accounts.FirstOrDefault(e =>
                !e.IsGuest && !e.NeedsSignIn && e.DeviceId.Length > 0
                && circleStore.Load(e.Id) is ExchangeCircleSecret s && !string.IsNullOrEmpty(s.CircleId));
            if (linked != null) return linked;
            return accounts.FirstOrDefault(e =>
                !e.IsGuest && !e.NeedsSignIn && e.DeviceId.Length > 0 && e.CircleCapable
                && (e.Features.Count == 0 || (e.ServerHas(ExchangeWire.FeatureSealed) && e.ServerHas(ExchangeWire.FeatureCircle))));
        }

        internal static LinkFileWriteOutcome WriteDiskLinkFile(string fullPath, string content, bool overwrite)
        {
            try
            {
                ExchangeCircleLink.WriteFileText(fullPath, content, overwrite, createParent: false);
                return LinkFileWriteOutcome.Written;
            }
            catch (DirectoryNotFoundException)
            {
                return LinkFileWriteOutcome.MissingFolder;
            }
            catch (IOException ex)
            {
                int hr = ex.HResult;
                if (hr == unchecked((int)0x80070070) || hr == unchecked((int)0x80070027))
                    return LinkFileWriteOutcome.NoSpace;
                if (!overwrite && File.Exists(fullPath))
                    return LinkFileWriteOutcome.Exists;
                return LinkFileWriteOutcome.IoError;
            }
            catch (UnauthorizedAccessException)
            {
                return LinkFileWriteOutcome.IoError;
            }
            catch (ArgumentException)
            {
                return LinkFileWriteOutcome.IoError;
            }
        }

        internal static LinkFileReadOutcome ReadDiskLinkFile(string fullPath, long nowUnix, out ExchangeCircleLinkParse parse)
        {
            parse = new ExchangeCircleLinkParse();
            try
            {
                if (!File.Exists(fullPath))
                    return LinkFileReadOutcome.NotFound;
                parse = ExchangeCircleLink.ReadFile(fullPath, nowUnix);
                if (parse.Reason == "file-not-found")
                    return LinkFileReadOutcome.NotFound;
                return parse.Ok ? LinkFileReadOutcome.Ok : LinkFileReadOutcome.Invalid;
            }
            catch (FileNotFoundException)
            {
                return LinkFileReadOutcome.NotFound;
            }
            catch (DirectoryNotFoundException)
            {
                return LinkFileReadOutcome.NotFound;
            }
            catch (IOException)
            {
                return LinkFileReadOutcome.IoError;
            }
            catch (UnauthorizedAccessException)
            {
                return LinkFileReadOutcome.IoError;
            }
            catch (ArgumentException)
            {
                return LinkFileReadOutcome.Invalid;
            }
        }

        internal static string FormatUnixUtc(long unixSeconds)
            => DateTimeOffset.FromUnixTimeSeconds(unixSeconds).UtcDateTime
                .ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

        internal static string FormatTicksUtc(long utcTicks)
            => utcTicks > 0
                ? new DateTime(utcTicks, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
                : "";

        private static string ModeWord(string mode, Func<string, string> T)
            => mode == AppConfig.RemoteAccessModePersonal ? T("Personal") : T("Strict");

        private static AppCommandResponse MapWriteFailure(LinkFileWriteOutcome outcome, Func<string, string> T)
        {
            switch (outcome)
            {
                case LinkFileWriteOutcome.MissingFolder:
                    return AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                        T("The folder in --out does not exist. CyrFlip does not create it."));
                case LinkFileWriteOutcome.Exists:
                    return AppCommandResponse.Failed(AppCommandReasons.Exists, AppCommandExit.NotReady,
                        T("A file with this name already exists. Choose another name, or add --overwrite to replace it."));
                case LinkFileWriteOutcome.NoSpace:
                    return AppCommandResponse.Failed(AppCommandReasons.NoSpace, AppCommandExit.NoSpace,
                        T("There is not enough space on the disk."));
                default:
                    return AppCommandResponse.Failed(AppCommandReasons.IoError, AppCommandExit.IoError,
                        T("Could not write the link file."));
            }
        }

        private static AppCommandResponse UntrustedResponse(string observedFingerprint, bool mismatch, Func<string, string> T)
        {
            var data = new Dictionary<string, object> { ["outcome"] = OutcomeUntrusted };
            if (!string.IsNullOrEmpty(observedFingerprint)) data["fingerprint"] = observedFingerprint;
            string message = mismatch
                ? T("Server certificate does not match --fingerprint.")
                : T("Server certificate is not trusted. Compare its fingerprint and pass --fingerprint.");
            return AppCommandResponse.Refused(AppCommandReasons.UntrustedCert, AppCommandExit.Usage, message, data);
        }

        private static AppCommandResponse MapExchangeFailure(
            string code, CancellationToken outerCt, bool timedOut, ExchangeContext context, Func<string, string> T)
        {
            if (code == ExchangeCodes.Cancelled && (timedOut || outerCt.IsCancellationRequested))
                return AppCommandResponse.Failed(AppCommandReasons.Timeout, AppCommandExit.NotProven,
                    T("CyrFlip did not answer in time. It may still be working."));

            ExchangeMessage msg = ExchangeMessages.Describe(code, context, T);
            if (code == ExchangeCodes.Unreachable || code == ExchangeCodes.Unanswered || code == ExchangeCodes.TlsFailed)
                return AppCommandResponse.Failed(AppCommandReasons.Network, AppCommandExit.Network, msg.What);
            return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed, msg.Text);
        }
    }
}
