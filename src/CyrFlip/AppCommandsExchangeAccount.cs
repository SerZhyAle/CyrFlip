using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CyrFlip
{
    /// <summary>
    /// Host seam for <see cref="AppCommandsExchangeAccount"/>: reads files, accesses the exchange account list,
    /// creates <see cref="ExchangeClient"/> instances, persists account updates, and waits briefly for the
    /// resident listener to come online. Swapped for a fake in unit tests.
    /// </summary>
    internal interface IExchangeAccountCommandHost
    {
        bool DeclareSchedule { get; }
        string DefaultDeviceName { get; }

        /// <summary>Reads a UTF-8 file up to <paramref name="maxBytes"/>; returns false on any I/O or encoding error.</summary>
        bool TryReadFile(string fullPath, int maxBytes, out string content);

        /// <summary>Snapshot of the currently configured exchange accounts.</summary>
        Task<IReadOnlyList<ExchangeAccountEntry>> SnapshotAccountsAsync(CancellationToken ct);

        /// <summary>Creates the client used for <c>ProbeAsync</c>, <c>EnrollAsync</c> and <c>RevokeAsync</c>.</summary>
        ExchangeClient CreateClient();

        /// <summary>
        /// Saves a newly added or re-enrolled entry, ensures the exchange module is enabled, refreshes listeners
        /// and settings state, and waits briefly for the resident stream to become online when applicable.
        /// </summary>
        Task SaveSignedInAccountAsync(ExchangeAccountEntry entry, bool isNew, CancellationToken ct);

        /// <summary>
        /// Ensures the exchange module is enabled and waits briefly for an already signed-in entry's resident
        /// stream to come online if the module was previously off.
        /// </summary>
        Task EnsureConnectedAsync(ExchangeAccountEntry entry, CancellationToken ct);

        /// <summary>Deletes local secrets for <paramref name="entries"/>, removes them from config, and refreshes listeners.</summary>
        Task RemoveAccountsAsync(IReadOnlyList<ExchangeAccountEntry> entries, CancellationToken ct);
    }

    /// <summary>
    /// Local-only CLI handlers for <c>exchange sign-in</c> and <c>exchange sign-out</c> (ticket CYRFLP-0579,
    /// <c>APP-COMMANDS</c> rules 5, 11-14). Reuses <see cref="ExchangeClient.ProbeAsync"/>,
    /// <see cref="ExchangeEnrollment.JoinAsync"/> and <see cref="ExchangeClient.RevokeAsync"/> directly: the
    /// server certificate is always verified before a single byte of any credential leaves this PC, and the
    /// password or one-time code is read once from <c>--secret-file</c> and never logged or returned.
    /// </summary>
    internal static class AppCommandsExchangeAccount
    {
        public const string SignInVerb = "exchange sign-in";
        public const string SignOutVerb = "exchange sign-out";

        public const string OutcomeSignedIn = "signed-in";
        public const string OutcomeAlready = "already";
        public const string OutcomeUntrusted = "untrusted";
        public const string OutcomeSignedOut = "signed-out";
        public const string OutcomeNone = "none";

        /// <summary>Maximum UTF-8 byte length read from <c>--secret-file</c> or <c>--connection-file</c>.</summary>
        internal const int MaxSecretFileBytes = 4096;

        /// <summary>Network operation cap, shorter than the manifest's 60 s verb timeout so CyrFlip answers cleanly.</summary>
        internal const int NetworkBoundMs = 25000;

        /// <summary>Per-entry best-effort revoke cap during sign-out.</summary>
        internal const int RevokeBoundMs = 5000;

        /// <summary>
        /// Executes <c>exchange sign-in</c>. Never throws for network, file, or server refusals; never returns or
        /// logs the secret or caller file paths.
        /// </summary>
        public static async Task<AppCommandResponse> SignInAsync(
            AppCommandInvocation invocation,
            string workingDir,
            IExchangeAccountCommandHost host,
            Func<string, string> T,
            CancellationToken ct)
        {
            if (invocation == null) throw new ArgumentNullException(nameof(invocation));
            if (host == null) throw new ArgumentNullException(nameof(host));
            if (T == null) throw new ArgumentNullException(nameof(T));

            string? serverOpt = invocation.Option("server");
            string? connFileOpt = invocation.Option("connection-file");
            string? loginOpt = invocation.Option("login");
            string? secretFileOpt = invocation.Option("secret-file");
            string? fpOpt = invocation.Option("fingerprint");
            string? deviceNameOpt = invocation.Option("device-name");
            bool useCode = invocation.Flag("code");
            bool replace = invocation.Flag("replace");

            // 1. Validate option syntax before reading any secret or touching the network.
            string hostName = "";
            int port = 0;
            if (serverOpt != null)
            {
                if (!ContractEndpoint.TryParse(serverOpt.Trim(), out hostName, out port))
                    return BadOption("--server", T);
                if (loginOpt == null)
                    return MissingOption("--login", T);
            }
            if (loginOpt != null && loginOpt.Trim().Length == 0)
                return BadOption("--login", T);
            string namedFp = (fpOpt ?? "").Trim();
            if (fpOpt != null && !TrafficLightAddress.IsValidFingerprint(namedFp))
                return BadOption("--fingerprint", T);
            if (string.IsNullOrWhiteSpace(secretFileOpt))
                return BadOption("--secret-file", T);
            if (connFileOpt != null && string.IsNullOrWhiteSpace(connFileOpt))
                return BadOption("--connection-file", T);

            // 2. Read the secret file once; strip optional UTF-8 BOM and at most one trailing LF/CRLF.
            string secretFullPath = ResolvePath(secretFileOpt!, workingDir);
            if (secretFullPath.Length == 0 || !host.TryReadFile(secretFullPath, MaxSecretFileBytes, out string rawSecret)
                || !TryNormalizeSecret(rawSecret, out string secretText))
                return FileUnreadable("--secret-file", T);
            string effectiveSecret = useCode ? secretText.Trim() : secretText;
            if (effectiveSecret.Length == 0)
                return FileUnreadable("--secret-file", T);

            // 3. Resolve endpoint, login, connection-string pin and display label.
            string connFp = "";
            string displayName = "";
            string login = (loginOpt ?? "").Trim();
            if (connFileOpt != null)
            {
                string connFullPath = ResolvePath(connFileOpt, workingDir);
                if (connFullPath.Length == 0 || !host.TryReadFile(connFullPath, MaxSecretFileBytes, out string rawConn))
                    return FileUnreadable("--connection-file", T);
                ExchangeConnectionParse parsed = ExchangeConnectionString.Parse(rawConn, keepLoginHint: true);
                if (!parsed.Ok)
                    return ConnectionParseRefusal(parsed, T);
                hostName = parsed.Host;
                port = parsed.Port;
                connFp = parsed.Fingerprint;
                displayName = parsed.Name;
                if (login.Length == 0) login = parsed.LoginHint.Trim();
            }
            if (login.Length == 0)
                return MissingOption("--login", T);
            if (connFp.Length > 0 && namedFp.Length > 0 && !string.Equals(connFp, namedFp, StringComparison.Ordinal))
                return BadOption("--fingerprint", T);

            // 4. Check existing account identity (CyrFlip holds multiple accounts).
            IReadOnlyList<ExchangeAccountEntry> accounts = await host.SnapshotAccountsAsync(ct).ConfigureAwait(false);
            ExchangeAccountEntry? existing = ExchangeEnrollment.FindSameIdentity(accounts, hostName, port, login);
            if (existing != null && !replace && IsAlreadySignedIn(existing))
            {
                await host.EnsureConnectedAsync(existing, ct).ConfigureAwait(false);
                return AppCommandResponse.Done(
                    T("Already signed in to this exchange account."),
                    new Dictionary<string, object> { ["outcome"] = OutcomeAlready });
            }

            // 5. Verify certificate trust with a zero-byte TLS probe BEFORE any credential leaves this PC.
            ExchangePin probePin = DetermineProbePin(namedFp, connFp, existing);
            ExchangeClient client = host.CreateClient();
            using (var netCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                netCts.CancelAfter(NetworkBoundMs);
                ExchangeOutcome<ExchangeTrustResult> probe = await client.ProbeAsync(hostName, port, probePin, netCts.Token).ConfigureAwait(false);
                if (!probe.Ok)
                    return MapNetworkOrEnrollFailure(probe.Code, ct, netCts.IsCancellationRequested, T);

                ExchangeTrustResult trust = probe.Value!;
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
                    default: // NeedsAcceptance: self-signed/untrusted and caller did not name --fingerprint
                        return UntrustedResponse(trust.ObservedLeaf, mismatch: false, T);
                }

                // 6. Certificate is vouched for: send the one enroll request.
                string explicitDeviceName = ExchangeDeviceName.NormalizeUserName(deviceNameOpt);
                string deviceName = explicitDeviceName.Length > 0
                    ? explicitDeviceName
                    : (existing != null ? "" : host.DefaultDeviceName);

                ExchangeOutcome<ExchangeAccountEntry> joined = await ExchangeEnrollment.JoinAsync(client, new ExchangeJoinRequest
                {
                    Host = hostName,
                    Port = port,
                    Pin = finalPin,
                    DisplayName = displayName,
                    Login = login,
                    Password = useCode ? "" : effectiveSecret,
                    PairingCode = useCode ? effectiveSecret : "",
                    DeviceName = deviceName,
                    DeclareSchedule = host.DeclareSchedule,
                }, existing, netCts.Token).ConfigureAwait(false);

                if (!joined.Ok)
                {
                    if (joined.Trust != null && joined.Trust.Kind == ExchangeTrustKind.Changed)
                        return UntrustedResponse(joined.Trust.ObservedLeaf, mismatch: true, T);
                    if (joined.Code == ExchangeCodes.CertificateUntrusted)
                        return UntrustedResponse(joined.Trust?.ObservedLeaf ?? "", mismatch: false, T);
                    return MapNetworkOrEnrollFailure(joined.Code, ct, netCts.IsCancellationRequested, T);
                }

                await host.SaveSignedInAccountAsync(joined.Value!, existing == null, ct).ConfigureAwait(false);
                return AppCommandResponse.Done(
                    T("Signed in to the exchange account."),
                    new Dictionary<string, object> { ["outcome"] = OutcomeSignedIn });
            }
        }

        /// <summary>
        /// Executes <c>exchange sign-out</c>: requires <c>--yes</c>, filters matching accounts by optional
        /// <c>--server</c> and <c>--login</c>, performs best-effort server revocation, and deletes local secrets
        /// and account entries.
        /// </summary>
        public static async Task<AppCommandResponse> SignOutAsync(
            AppCommandInvocation invocation,
            IExchangeAccountCommandHost host,
            Func<string, string> T,
            CancellationToken ct)
        {
            if (invocation == null) throw new ArgumentNullException(nameof(invocation));
            if (host == null) throw new ArgumentNullException(nameof(host));
            if (T == null) throw new ArgumentNullException(nameof(T));

            if (!invocation.Flag("yes"))
                return MissingOption("--yes", T);

            string? serverOpt = invocation.Option("server");
            string? loginOpt = invocation.Option("login");

            string? filterHost = null;
            int filterPort = 0;
            if (serverOpt != null)
            {
                if (!ContractEndpoint.TryParse(serverOpt.Trim(), out string h, out int p))
                    return BadOption("--server", T);
                filterHost = h;
                filterPort = p;
            }
            string? filterLogin = null;
            if (loginOpt != null)
            {
                if (serverOpt == null)
                    return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                        T("Give --server together with --login."));
                string trimmed = loginOpt.Trim();
                if (trimmed.Length == 0)
                    return BadOption("--login", T);
                filterLogin = trimmed;
            }

            IReadOnlyList<ExchangeAccountEntry> accounts = await host.SnapshotAccountsAsync(ct).ConfigureAwait(false);
            var matches = new List<ExchangeAccountEntry>();
            foreach (ExchangeAccountEntry entry in accounts)
            {
                if (filterHost != null && (!string.Equals(entry.Host, filterHost, StringComparison.OrdinalIgnoreCase) || entry.Port != filterPort))
                    continue;
                if (filterLogin != null && !string.Equals(entry.Login, filterLogin, StringComparison.OrdinalIgnoreCase))
                    continue;
                matches.Add(entry);
            }

            if (matches.Count == 0)
            {
                return AppCommandResponse.Done(
                    T("No matching exchange account is configured."),
                    new Dictionary<string, object>
                    {
                        ["outcome"] = OutcomeNone,
                        ["removedCount"] = 0,
                        ["serverTold"] = true,
                    });
            }

            ExchangeClient client = host.CreateClient();
            bool allTold = true;
            foreach (ExchangeAccountEntry entry in matches)
            {
                bool told = false;
                if (!entry.NeedsSignIn)
                {
                    try
                    {
                        using var revokeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        revokeCts.CancelAfter(RevokeBoundMs);
                        told = await client.RevokeAsync(entry, revokeCts.Token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (!(ex is OutOfMemoryException))
                    {
                        ExchangeClipboardLog.Fault("revoke-failed", ex);
                        told = false;
                    }
                }
                if (!told) allTold = false;
            }

            await host.RemoveAccountsAsync(matches, ct).ConfigureAwait(false);
            return AppCommandResponse.Done(
                T("Signed out of the exchange account."),
                new Dictionary<string, object>
                {
                    ["outcome"] = OutcomeSignedOut,
                    ["removedCount"] = matches.Count,
                    ["serverTold"] = allTold,
                });
        }

        // ---- helpers ----

        /// <summary>Reads a UTF-8 file from disk with strict UTF-8 decoding and a hard byte cap.</summary>
        internal static bool TryReadDiskFile(string fullPath, int maxBytes, out string content)
        {
            content = "";
            try
            {
                var info = new FileInfo(fullPath);
                if (!info.Exists || info.Length > maxBytes) return false;
                byte[] bytes = File.ReadAllBytes(fullPath);
                if (bytes.Length > maxBytes) return false;
                content = new UTF8Encoding(false, true).GetString(bytes);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                return false;
            }
        }

        /// <summary>Strips an optional UTF-8 BOM and at most one trailing LF or CRLF (APP-COMMANDS rule 5).</summary>
        internal static bool TryNormalizeSecret(string? raw, out string normalized)
        {
            normalized = "";
            if (raw == null) return false;
            string text = raw;
            if (text.Length > 0 && text[0] == '\uFEFF') text = text.Substring(1);
            if (text.EndsWith("\r\n", StringComparison.Ordinal)) text = text.Substring(0, text.Length - 2);
            else if (text.EndsWith("\n", StringComparison.Ordinal)) text = text.Substring(0, text.Length - 1);
            normalized = text;
            return true;
        }

        internal static string ResolvePath(string rawPath, string workingDir)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) return "";
            try
            {
                if (Path.IsPathRooted(rawPath)) return Path.GetFullPath(rawPath);
                if (!string.IsNullOrWhiteSpace(workingDir) && Path.IsPathRooted(workingDir))
                    return Path.GetFullPath(Path.Combine(workingDir, rawPath));
                return Path.GetFullPath(rawPath);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                return "";
            }
        }

        private static bool IsAlreadySignedIn(ExchangeAccountEntry entry)
        {
            if (entry.NeedsSignIn) return false;
            ExchangeSecret? secret = entry.LoadSecret();
            return secret != null && secret.Token.Length > 0;
        }

        private static ExchangePin DetermineProbePin(string namedFp, string connFp, ExchangeAccountEntry? existing)
        {
            if (namedFp.Length > 0) return new ExchangePin(namedFp, "");
            if (connFp.Length > 0) return new ExchangePin(connFp, "");
            if (existing != null && !existing.Pin.IsEmpty) return existing.Pin;
            return ExchangePin.None;
        }

        private static AppCommandResponse ConnectionParseRefusal(ExchangeConnectionParse parse, Func<string, string> T)
        {
            string message;
            if (parse.Reason == "newer-major")
                message = T(ExchangeMessages.UnsupportedFormatText);
            else if (parse.Reason == "not-a-string" && parse.Looks.Length > 0)
                message = T("This is not a server connection string.");
            else
                message = T("The connection file does not contain a valid connection string.");
            return AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage, message);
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

        private static AppCommandResponse MapNetworkOrEnrollFailure(string code, CancellationToken outerCt, bool timedOut, Func<string, string> T)
        {
            if (code == ExchangeCodes.Cancelled && (timedOut || outerCt.IsCancellationRequested))
                return AppCommandResponse.Failed(AppCommandReasons.Timeout, AppCommandExit.NotProven,
                    T("CyrFlip did not answer in time. It may still be working."));

            ExchangeMessage msg = ExchangeMessages.Describe(code, ExchangeContext.Enroll, T);
            if (code == ExchangeCodes.Unreachable || code == ExchangeCodes.Unanswered || code == ExchangeCodes.TlsFailed)
                return AppCommandResponse.Failed(AppCommandReasons.Network, AppCommandExit.Network, msg.What);
            return AppCommandResponse.Failed(AppCommandReasons.Error, AppCommandExit.Failed, msg.Text);
        }

        private static AppCommandResponse MissingOption(string option, Func<string, string> T)
            => AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                Localization.Format(T, "The option \"{0}\" is required.", option));

        private static AppCommandResponse BadOption(string option, Func<string, string> T)
            => AppCommandResponse.Refused(AppCommandReasons.BadArgument, AppCommandExit.Usage,
                Localization.Format(T, "The option \"{0}\" does not take this value.", option));

        private static AppCommandResponse FileUnreadable(string option, Func<string, string> T)
            => AppCommandResponse.Failed(AppCommandReasons.TargetMissing, AppCommandExit.NotReady,
                Localization.Format(T, "Could not read the file given in {0}.", option));
    }
}
