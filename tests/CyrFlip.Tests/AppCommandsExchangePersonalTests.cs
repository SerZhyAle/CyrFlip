using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CyrFlip;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>
    /// Unit tests for local-only personal-mode CLI verbs (<c>exchange link --out|--from</c>, <c>exchange devices</c>,
    /// <c>exchange device-remove</c>, and <c>exchange mode</c>, ticket CYRFLP-0605, <c>REMOTE-CONTROL</c> 0.29 rule 36 P24,
    /// <c>APP-COMMANDS</c> 0.15, case C12).
    /// </summary>
    [Collection("ExchangeSecrets")]
    public sealed class AppCommandsExchangePersonalTests : IDisposable
    {
        private readonly InMemorySecretStore _secrets = new InMemorySecretStore();
        private readonly InMemoryCircleStore _circleStore = new InMemoryCircleStore();
        private readonly FakeExchangeServer _server = new FakeExchangeServer();
        private readonly FakeAccount _alice;
        private readonly string _validLeaf;
        private readonly string _otherLeaf;

        public AppCommandsExchangePersonalTests()
        {
            ExchangeSecrets.Use(_secrets);
            ExchangeCircleSecrets.Use(_circleStore);
            _validLeaf = ExchangeTrust.LeafPin(Encoding.UTF8.GetBytes("personal-cli-cert-v1"));
            _otherLeaf = ExchangeTrust.LeafPin(Encoding.UTF8.GetBytes("personal-cli-cert-other"));
            _server.Leaf = _validLeaf;
            _server.Key = ExchangeTrust.LeafPin(Encoding.UTF8.GetBytes("personal-cli-key-v1"));
            _server.Features.Add(ExchangeWire.FeatureSealed);
            _server.Features.Add(ExchangeWire.FeatureCircle);
            _server.Features.Add(ExchangeWire.FeatureCommand);
            _alice = _server.AddAccount("alice", "S3cret-Alpha-99!");
        }

        public void Dispose()
        {
            ExchangeCircleSecrets.Use(null);
            ExchangeSecrets.Use(null);
        }

        private sealed class InMemoryCircleStore : IExchangeCircleSecretStore
        {
            private readonly Dictionary<string, ExchangeCircleSecret> _map = new Dictionary<string, ExchangeCircleSecret>(StringComparer.Ordinal);
            public ExchangeCircleSecret? Load(string entryId) => _map.TryGetValue(entryId, out ExchangeCircleSecret? s) ? s.Clone() : null;
            public void Save(string entryId, ExchangeCircleSecret secret) => _map[entryId] = secret.Clone();
            public void Delete(string entryId) => _map.Remove(entryId);
        }

        private sealed class FakeFs : IScreenshotFileSystem
        {
            private readonly FakePersonalHost _host;
            public FakeFs(FakePersonalHost host) { _host = host; }
            public bool DirectoryExists(string path) => !_host.MissingFolders.Contains(path) && !_host.ExistingFiles.Contains(path) && !path.EndsWith(".fmslink", StringComparison.OrdinalIgnoreCase);
            public void CreateDirectory(string path) { }
            public bool FileExists(string path) => _host.ExistingFiles.Contains(path);
            public void WriteAllBytes(string path, byte[] bytes) { }
            public bool MoveNoReplace(string from, string to) => true;
            public bool MoveReplace(string from, string to) => true;
            public void DeleteFile(string path) { }
        }

        private sealed class FakePersonalHost : IExchangePersonalCommandHost
        {
            private readonly FakeExchangeServer _server;
            public readonly List<ExchangeAccountEntry> Accounts = new List<ExchangeAccountEntry>();
            public readonly Dictionary<string, List<ExchangePeer>> PeersByEntry = new Dictionary<string, List<ExchangePeer>>(StringComparer.Ordinal);
            public readonly Dictionary<string, string> WrittenFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public readonly Dictionary<string, string> ReadableFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public readonly List<string> LoggedHashes = new List<string>();
            public readonly List<(string Mode, uint Pid, bool Restored)> ModeAuditCalls = new List<(string, uint, bool)>();
            public HashSet<string> MissingFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public HashSet<string> ExistingFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public ExchangePersonalDeviceSnapshot DeviceSnapshot = new ExchangePersonalDeviceSnapshot();
            public bool ModuleEnabled;
            public int ActivateCount;
            public int SaveAndRelistCount;
            public bool UseRealDiskIo;
            public long NowUnix = 1798300000;

            public FakePersonalHost(FakeExchangeServer server, IExchangeCircleSecretStore circleStore)
            {
                _server = server;
                CircleSecrets = circleStore;
            }

            public bool DeclareSchedule { get; set; }
            public string DefaultDeviceName { get; set; } = "TEST-PC";
            public string CurrentMode { get; set; } = AppConfig.RemoteAccessModeStrict;
            public IExchangeCircleSecretStore CircleSecrets { get; }
            public ExchangeCircleLinkSession LinkSession { get; } = new ExchangeCircleLinkSession();
            public int JoinBoxPollAttempts => 200;
            public int JoinBoxPollDelayMs => 10;

            public long NowUnixSeconds() => NowUnix;
            public ExchangeClient CreateClient() => new ExchangeClient(_server, "26.12.27.1855");

            public Task<IReadOnlyList<ExchangeAccountEntry>> SnapshotAccountsAsync(CancellationToken ct)
                => Task.FromResult<IReadOnlyList<ExchangeAccountEntry>>(Accounts.ToList());

            public Task<IReadOnlyList<ExchangePeer>> CachedPeersAsync(string entryId, CancellationToken ct)
                => Task.FromResult<IReadOnlyList<ExchangePeer>>(
                    PeersByEntry.TryGetValue(entryId, out List<ExchangePeer>? list) ? list.ToList() : new List<ExchangePeer>());

            public Task<ExchangePersonalDeviceSnapshot> SnapshotDevicesAsync(CancellationToken ct)
                => Task.FromResult(DeviceSnapshot);

            public Task<(OutputPlan? Plan, AppCommandResponse? Refusal)> ResolveOutFileAsync(
                string target, string workingDir, bool overwrite, Func<string, string> T, CancellationToken ct)
            {
                IScreenshotFileSystem fs = UseRealDiskIo ? new ScreenshotSaver().FileSystem : new FakeFs(this);
                return AppCommandsClipboardExchange.ResolveOut(
                    target, workingDir, overwrite, fs, TimeSpan.FromSeconds(5), _ => false, T, ct);
            }

            public LinkFileWriteOutcome WriteLinkFile(string fullPath, string content, bool overwrite)
            {
                if (UseRealDiskIo)
                    return AppCommandsExchangePersonal.WriteDiskLinkFile(fullPath, content, overwrite);
                string dir = Path.GetDirectoryName(fullPath) ?? "";
                if (MissingFolders.Contains(dir)) return LinkFileWriteOutcome.MissingFolder;
                if (!overwrite && ExistingFiles.Contains(fullPath)) return LinkFileWriteOutcome.Exists;
                WrittenFiles[fullPath] = content;
                ExistingFiles.Add(fullPath);
                return LinkFileWriteOutcome.Written;
            }

            public LinkFileReadOutcome ReadLinkFile(string fullPath, long nowUnix, out ExchangeCircleLinkParse parse)
            {
                if (UseRealDiskIo)
                    return AppCommandsExchangePersonal.ReadDiskLinkFile(fullPath, nowUnix, out parse);
                if (!ReadableFiles.TryGetValue(fullPath, out string? text))
                {
                    parse = new ExchangeCircleLinkParse { Ok = false, Reason = "file-not-found" };
                    return LinkFileReadOutcome.NotFound;
                }
                if (Encoding.UTF8.GetByteCount(text) > ExchangeCircleLink.MaxFileBytes)
                {
                    parse = new ExchangeCircleLinkParse { Ok = false, Reason = "file-too-large" };
                    return LinkFileReadOutcome.Invalid;
                }
                parse = ExchangeCircleLink.Parse(text, nowUnix);
                return parse.Ok ? LinkFileReadOutcome.Ok : LinkFileReadOutcome.Invalid;
            }

            public Task ActivatePersonalAccountAsync(ExchangeAccountEntry entry, bool isNew, CancellationToken ct)
            {
                if (isNew && ExchangeEnrollment.FindSameIdentity(Accounts, entry.Host, entry.Port, entry.Login) == null)
                    Accounts.Add(entry);
                ModuleEnabled = true;
                CurrentMode = AppConfig.RemoteAccessModePersonal;
                ActivateCount++;
                return Task.CompletedTask;
            }

            public Task SaveAccountsAndRelistAsync(CancellationToken ct)
            {
                SaveAndRelistCount++;
                return Task.CompletedTask;
            }

            public Task ApplyModeChangeAsync(string nextMode, uint callerPid, bool restoredGrants, CancellationToken ct)
            {
                CurrentMode = nextMode;
                ModeAuditCalls.Add((nextMode, callerPid, restoredGrants));
                RemoteCommandsLog.ModeChanged(nextMode, callerPid, restoredGrants);
                return Task.CompletedTask;
            }

            public void LogLinkHash(string site, string linkIdHash8) => LoggedHashes.Add(site + ":" + linkIdHash8);
        }

        private async Task<ExchangeAccountEntry> EnrollAsync(FakePersonalHost host, string name)
        {
            var client = host.CreateClient();
            ExchangeOutcome<ExchangeAccountEntry> res = await ExchangeEnrollment.JoinAsync(client, new ExchangeJoinRequest
            {
                Host = "nas.example.org",
                Port = 22022,
                Pin = new ExchangePin(_validLeaf, _server.Key),
                Login = "alice",
                Password = "S3cret-Alpha-99!",
                DeviceName = name,
            }, existing: null, CancellationToken.None);
            Assert.True(res.Ok, res.Code);
            host.Accounts.Add(res.Value!);
            return res.Value!;
        }

        private static AppCommandInvocation Parse(params string[] args)
        {
            AppCommandLineResult parsed = AppCommandLine.Parse(args);
            Assert.Equal(AppCommandLineKind.Command, parsed.Kind);
            return parsed.Invocation!;
        }

        // ---- 1. Manifest & local-only boundary ----

        [Fact]
        public void ManifestDeclaresAllPersonalVerbsAsLocalOnlyWithNoRemoteMember()
        {
            AppCommandManifest m = AppCommandManifest.Shipped;
            Assert.Equal("1.27", m.CliVersion);

            string[] names = { "exchange link", "exchange devices", "exchange device-remove", "exchange mode" };
            foreach (string name in names)
            {
                AppCommandSpec? spec = m.Find(name);
                Assert.NotNull(spec);
                Assert.Equal("start", spec!.ColdStart);
                Assert.Equal("always", spec.Forward);
                Assert.Null(spec.RemoteConfirm);
                Assert.Equal("1.27", spec.Since);
            }

            Assert.Equal("leaves-machine", m.Find("exchange link")!.Risk);
            Assert.Equal("reads-user-data", m.Find("exchange devices")!.Risk);
            Assert.Equal("leaves-machine", m.Find("exchange device-remove")!.Risk);
            Assert.Equal("leaves-machine", m.Find("exchange mode")!.Risk);

            // Remote view must exclude all four entries -> remote request answers unknown-verb.
            Dictionary<string, object> remoteView = m.RemoteView();
            var remoteNames = ((object[])remoteView["commands"])
                .Cast<Dictionary<string, object>>()
                .Select(d => (string)d["name"])
                .ToArray();
            var now = new DateTime(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc);
            RemoteControlGrant grant = RemoteControlGrant.Ticked("entry", "ctrl", "Phone");
            foreach (string name in names)
            {
                Assert.DoesNotContain(name, remoteNames);
                byte[] utf8 = Encoding.UTF8.GetBytes("{\"v\":1,\"verb\":\"" + name + "\",\"issuedAt\":\"2026-12-27T12:00:00Z\"}");
                RemoteControlRequest? req = RemoteControlRequest.TryParse(utf8, out string parseReason);
                Assert.NotNull(req);
                RemoteControlVerdict dec = RemoteControlPolicy.Decide(req, parseReason, listening: true, grant: grant, m, now);
                Assert.Equal(RemoteControlVerdictKind.Refuse, dec.Kind);
                Assert.Equal(AppCommandReasons.UnknownVerb, dec.Refusal!.Reason);
            }
        }

        // ---- 2. exchange link --out ----

        [Fact]
        public async Task LinkOutWritesValidFileWithUserAclRefusesMissingParentAndExistsAndRedactsSecrets()
        {
            var host = new FakePersonalHost(_server, _circleStore) { UseRealDiskIo = true };
            ExchangeAccountEntry inviter = await EnrollAsync(host, "Inviter-PC");

            string tempRoot = Path.Combine(Path.GetTempPath(), "cyrflip-link-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            try
            {
                string missingOut = Path.Combine(tempRoot, "no-such-dir", "invite.fmslink");
                AppCommandResponse miss = await AppCommandsExchangePersonal.LinkAsync(
                    Parse("exchange", "link", "--out", missingOut), tempRoot, host, s => s, CancellationToken.None);
                Assert.Equal(AppCommandExit.NotReady, miss.ExitCode);
                Assert.Equal(AppCommandReasons.TargetMissing, miss.Reason);
                Assert.False(Directory.Exists(Path.GetDirectoryName(missingOut)));

                string outFile = Path.Combine(tempRoot, "secret-folder-name-canary.fmslink");
                AppCommandResponse ok = await AppCommandsExchangePersonal.LinkAsync(
                    Parse("exchange", "link", "--out", outFile), tempRoot, host, s => s, CancellationToken.None);
                Assert.Equal(AppCommandExit.Done, ok.ExitCode);
                Assert.Equal("link-written", ok.Data!["outcome"]);
                string hash8 = (string)ok.Data["linkIdHash"];
                Assert.Matches("^[0-9a-f]{8}$", hash8);
                Assert.True(File.Exists(outFile));

                // Verify current-user-only ACL.
                SecurityIdentifier? me = WindowsIdentity.GetCurrent().User;
                FileSecurity acl = File.GetAccessControl(outFile, AccessControlSections.Access);
                Assert.True(acl.AreAccessRulesProtected);
                AuthorizationRuleCollection rules = acl.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier));
                Assert.Single(rules);
                Assert.Equal(me, ((FileSystemAccessRule)rules[0]).IdentityReference);

                // Parse written link and assert zero secrets leaked into response or log.
                string fileText = File.ReadAllText(outFile, Encoding.UTF8);
                ExchangeCircleLinkParse parsed = ExchangeCircleLink.Parse(fileText);
                Assert.True(parsed.Ok, parsed.Reason);
                Assert.Equal(ExchangeCircle.HashPrefix8(parsed.Link!.LinkId), hash8);

                string respJson = AppCommandProtocol.Serialize(ok);
                string logLine = AppCommandsLog.Line(new DateTime(2026, 12, 27, 19, 0, 0), "exchange link", "cli", 4321, ok);
                foreach (string forbidden in new[] { parsed.Link.LinkSecret, parsed.Link.PairingCode, parsed.Link.LinkId, "FMSLINK1:", "secret-folder-name-canary" })
                {
                    Assert.DoesNotContain(forbidden, respJson);
                    Assert.DoesNotContain(forbidden, logLine);
                }
                Assert.Equal(new[] { "link-out:" + hash8 }, host.LoggedHashes);

                // Existing file without --overwrite is refused (exit 11 exists).
                AppCommandResponse exists = await AppCommandsExchangePersonal.LinkAsync(
                    Parse("exchange", "link", "--out", outFile), tempRoot, host, s => s, CancellationToken.None);
                Assert.Equal(AppCommandExit.NotReady, exists.ExitCode);
                Assert.Equal(AppCommandReasons.Exists, exists.Reason);

                // Existing file with --overwrite succeeds.
                AppCommandResponse overwrite = await AppCommandsExchangePersonal.LinkAsync(
                    Parse("exchange", "link", "--out", outFile, "--overwrite"), tempRoot, host, s => s, CancellationToken.None);
                Assert.Equal(AppCommandExit.Done, overwrite.ExitCode);
                Assert.Equal("link-written", overwrite.Data!["outcome"]);
                Assert.NotNull(_circleStore.Load(inviter.Id));
            }
            finally
            {
                try { Directory.Delete(tempRoot, recursive: true); } catch { }
            }
        }

        // ---- 3. exchange link --from ----

        [Fact]
        public async Task LinkFromRejectsExpiredOversizedAndUntrustedCertAndLinksCleanlyWithoutLeakingSecrets()
        {
            var inviterHost = new FakePersonalHost(_server, _circleStore);
            ExchangeAccountEntry inviter = await EnrollAsync(inviterHost, "Inviter-PC");
            string inviterOut = @"C:\work\invite.fmslink";
            AppCommandResponse outResp = await AppCommandsExchangePersonal.LinkAsync(
                Parse("exchange", "link", "--out", inviterOut), @"C:\work", inviterHost, s => s, CancellationToken.None);
            Assert.Equal(AppCommandExit.Done, outResp.ExitCode);
            string validLinkText = inviterHost.WrittenFiles[inviterOut];
            ExchangeCircleLinkData validLink = ExchangeCircleLink.Parse(validLinkText).Link!;

            // Oversized file (> 4096 B) -> exit 10.
            var joinerSecrets = new InMemoryCircleStore();
            var joinerHost = new FakePersonalHost(_server, joinerSecrets) { NowUnix = validLink.ExpiresAtUnix - 10 };
            joinerHost.ReadableFiles[@"C:\work\big.fmslink"] = new string('A', ExchangeCircleLink.MaxFileBytes + 1);
            AppCommandResponse big = await AppCommandsExchangePersonal.LinkAsync(
                Parse("exchange", "link", "--from", @"C:\work\big.fmslink"), @"C:\work", joinerHost, s => s, CancellationToken.None);
            Assert.Equal(AppCommandExit.Usage, big.ExitCode);

            // Expired file -> exit 10.
            joinerHost.NowUnix = validLink.ExpiresAtUnix + 1;
            joinerHost.ReadableFiles[@"C:\work\exp.fmslink"] = validLinkText;
            AppCommandResponse expired = await AppCommandsExchangePersonal.LinkAsync(
                Parse("exchange", "link", "--from", @"C:\work\exp.fmslink"), @"C:\work", joinerHost, s => s, CancellationToken.None);
            Assert.Equal(AppCommandExit.Usage, expired.ExitCode);

            // Wrong certificate fingerprint -> exit 10 untrusted-cert before sending pairing code.
            joinerHost.NowUnix = validLink.ExpiresAtUnix - 10;
            _server.Leaf = _otherLeaf;
            AppCommandResponse untrusted = await AppCommandsExchangePersonal.LinkAsync(
                Parse("exchange", "link", "--from", @"C:\work\exp.fmslink"), @"C:\work", joinerHost, s => s, CancellationToken.None);
            Assert.Equal(AppCommandExit.Usage, untrusted.ExitCode);
            Assert.Equal(AppCommandReasons.UntrustedCert, untrusted.Reason);
            Assert.Equal("untrusted", untrusted.Data!["outcome"]);
            _server.Leaf = _validLeaf;

            // Happy path: run an inviter control stream so FakeExchangeServer relays circle-join-request live.
            string expectedHash8 = ExchangeCircle.HashPrefix8(validLink.LinkId);
            using ExchangeSession invStream = (await inviterHost.CreateClient().OpenAsync(inviter, CancellationToken.None)).Value!;
            Task inviterRelayTask = Task.Run(async () =>
            {
                ExchangeFrame? frame = await invStream.Connection.ReceiveAsync(authenticated: true, CancellationToken.None).ConfigureAwait(false);
                if (frame != null && frame.Type == "circle-join-request")
                {
                    using ExchangeDeviceKey invKey = ExchangeClipboardService.LoadDeviceKey(inviter)!;
                    using ExchangeSession replySession = (await inviterHost.CreateClient().OpenAsync(inviter, CancellationToken.None).ConfigureAwait(false)).Value!;
                    List<ExchangePeer> peers = (await inviterHost.CreateClient().ListAsync(replySession, CancellationToken.None).ConfigureAwait(false)).Value!;
                    await inviterHost.LinkSession.HandleJoinRequestAsync(
                        inviterHost.CreateClient(), replySession, inviter, invKey, _circleStore, peers,
                        frame.Str("fromDeviceId"), frame.Str("linkId"), frame.Str("proof"),
                        joinerHost.NowUnix, CancellationToken.None).ConfigureAwait(false);
                }
            });

            joinerHost.ReadableFiles[@"C:\work\valid-canary.fmslink"] = validLinkText;
            AppCommandResponse joined = await AppCommandsExchangePersonal.LinkAsync(
                Parse("exchange", "link", "--from", @"C:\work\valid-canary.fmslink", "--device-name", "Joiner-PC"),
                @"C:\work", joinerHost, s => s, CancellationToken.None);
            await inviterRelayTask;
            Assert.Equal(AppCommandExit.Done, joined.ExitCode);
            Assert.Equal("linked", joined.Data!["outcome"]);
            Assert.Equal(expectedHash8, joined.Data["linkIdHash"]);
            Assert.Equal(AppConfig.RemoteAccessModePersonal, joinerHost.CurrentMode);
            Assert.True(joinerHost.ModuleEnabled);
            Assert.Single(joinerHost.Accounts);
            Assert.True(joinerHost.Accounts[0].CircleCapable);
            Assert.NotNull(joinerSecrets.Load(joinerHost.Accounts[0].Id));
            Assert.Equal(new[] { "link-from:" + expectedHash8 }, joinerHost.LoggedHashes);

            string joinedJson = AppCommandProtocol.Serialize(joined);
            string joinedLog = AppCommandsLog.Line(new DateTime(2026, 12, 27, 19, 1, 0), "exchange link", "cli", 1111, joined);
            foreach (string forbidden in new[] { validLink.LinkSecret, validLink.PairingCode, validLink.LinkId, "valid-canary" })
            {
                Assert.DoesNotContain(forbidden, joinedJson);
                Assert.DoesNotContain(forbidden, joinedLog);
            }
        }

        [Fact]
        public async Task LinkFromPreservesStoredNameOnReenrollAndNormalizesExplicitNameVerbatim()
        {
            var inviterHost = new FakePersonalHost(_server, _circleStore);
            ExchangeAccountEntry inviter = await EnrollAsync(inviterHost, "Inviter-PC");

            var joinerSecrets = new InMemoryCircleStore();
            var joinerHost = new FakePersonalHost(_server, joinerSecrets) { DefaultDeviceName = "OTHER (CyrFlip)" };
            // Enroll existing entry on _server.PublicEndpoint host so FindSameIdentity matches the link file.
            ExchangeOutcome<ExchangeAccountEntry> seeded = await ExchangeEnrollment.JoinAsync(
                joinerHost.CreateClient(),
                new ExchangeJoinRequest
                {
                    Host = "exchange.example.net",
                    Port = 22022,
                    Pin = new ExchangePin(_validLeaf, _server.Key),
                    Login = "alice",
                    Password = "S3cret-Alpha-99!",
                    DeviceName = "Stored (Custom)",
                },
                existing: null,
                CancellationToken.None);
            Assert.True(seeded.Ok, seeded.Code);
            ExchangeAccountEntry existing = seeded.Value!;
            joinerHost.Accounts.Add(existing);
            string prevId = existing.DeviceId;

            // Helper runs one link --out + inviter relay + link --from cycle.
            async Task<AppCommandResponse> RunLinkFromAsync(string linkFile, string? explicitName)
            {
                AppCommandResponse outResp = await AppCommandsExchangePersonal.LinkAsync(
                    Parse("exchange", "link", "--out", linkFile, "--overwrite"), @"C:\work", inviterHost, s => s, CancellationToken.None);
                Assert.Equal(AppCommandExit.Done, outResp.ExitCode);
                string linkText = inviterHost.WrittenFiles[linkFile];
                ExchangeCircleLinkData parsed = ExchangeCircleLink.Parse(linkText).Link!;
                joinerHost.NowUnix = parsed.ExpiresAtUnix - 10;
                joinerHost.ReadableFiles[linkFile] = linkText;

                using ExchangeSession invStream = (await inviterHost.CreateClient().OpenAsync(inviter, CancellationToken.None)).Value!;
                Task relay = Task.Run(async () =>
                {
                    ExchangeFrame? frame = await invStream.Connection.ReceiveAsync(authenticated: true, CancellationToken.None).ConfigureAwait(false);
                    if (frame != null && frame.Type == "circle-join-request")
                    {
                        using ExchangeDeviceKey invKey = ExchangeClipboardService.LoadDeviceKey(inviter)!;
                        using ExchangeSession replySession = (await inviterHost.CreateClient().OpenAsync(inviter, CancellationToken.None)).Value!;
                        List<ExchangePeer> peers = (await inviterHost.CreateClient().ListAsync(replySession, CancellationToken.None).ConfigureAwait(false)).Value!;
                        await inviterHost.LinkSession.HandleJoinRequestAsync(
                            inviterHost.CreateClient(), replySession, inviter, invKey, _circleStore, peers,
                            frame.Str("fromDeviceId"), frame.Str("linkId"), frame.Str("proof"),
                            joinerHost.NowUnix, CancellationToken.None).ConfigureAwait(false);
                    }
                });

                AppCommandInvocation inv = explicitName == null
                    ? Parse("exchange", "link", "--from", linkFile)
                    : Parse("exchange", "link", "--from", linkFile, "--device-name", explicitName);
                AppCommandResponse resp = await AppCommandsExchangePersonal.LinkAsync(inv, @"C:\work", joinerHost, s => s, CancellationToken.None);
                await relay;
                return resp;
            }

            // Re-enroll without --device-name preserves stored DeviceName even when DefaultDeviceName changed.
            AppCommandResponse kept = await RunLinkFromAsync(@"C:\work\keep.fmslink", null);
            Assert.Equal(AppCommandExit.Done, kept.ExitCode);
            Assert.Single(joinerHost.Accounts);
            Assert.Equal(prevId, existing.DeviceId);
            Assert.Equal("Stored (Custom)", existing.DeviceName);

            // Explicit --device-name keeps internal spaces and parentheses verbatim without appending (CyrFlip).
            AppCommandResponse custom = await RunLinkFromAsync(@"C:\work\custom.fmslink", "  Custom  Node (1)\t  ");
            Assert.Equal(AppCommandExit.Done, custom.ExitCode);
            Assert.Single(joinerHost.Accounts);
            Assert.Equal(prevId, existing.DeviceId);
            Assert.Equal("Custom  Node (1)", existing.DeviceName);
        }

        // ---- 4. exchange devices ----

        [Fact]
        public async Task DevicesReportsLinkedAndCircleEpochWithoutSecretsKeysOrTokens()
        {
            var host = new FakePersonalHost(_server, _circleStore)
            {
                DeviceSnapshot = new ExchangePersonalDeviceSnapshot
                {
                    State = "online",
                    StreamOnline = true,
                    Devices = new[]
                    {
                        new ExchangePersonalDeviceRow
                        {
                            DeviceId = "dev-self",
                            Name = "MARK (CyrFlip)",
                            Product = ExchangeWire.Product,
                            Online = true,
                            LastSeen = "2026-12-27T18:55:00Z",
                            ThisDevice = true,
                            Linked = true,
                            CircleEpoch = 2,
                        },
                        new ExchangePersonalDeviceRow
                        {
                            DeviceId = "dev-strict",
                            Name = "Old-PC",
                            Product = "fms-win",
                            Online = false,
                            LastSeen = "2026-12-27T17:00:00Z",
                            ThisDevice = false,
                            Linked = false,
                        },
                        new ExchangePersonalDeviceRow
                        {
                            DeviceId = "dev-filedo",
                            Name = "Desk (Home)",
                            Product = "filedo-windows",
                            Online = true,
                            LastSeen = "2026-12-27T18:56:00Z",
                            ThisDevice = false,
                            Linked = true,
                            CircleEpoch = 2,
                        },
                    },
                },
            };

            AppCommandResponse resp = await AppCommandsExchangePersonal.DevicesAsync(host, s => s, CancellationToken.None);
            Assert.Equal(AppCommandExit.Done, resp.ExitCode);
            var devices = (Dictionary<string, object>[])resp.Data!["devices"];
            Assert.Equal(3, devices.Length);
            Assert.Equal(true, devices[0]["linked"]);
            Assert.Equal(2, devices[0]["circleEpoch"]);
            Assert.Equal("CyrFlip", devices[0]["program"]);
            Assert.Equal(false, devices[1]["linked"]);
            Assert.False(devices[1].ContainsKey("circleEpoch"));
            Assert.Equal("fms-win", devices[1]["program"]);
            Assert.Equal("filedo-windows", devices[2]["product"]);
            Assert.Equal("FileDO Commander", devices[2]["program"]);

            // Plain-text listing keeps parenthesized names and always shows program beside name.
            Assert.Contains("MARK (CyrFlip) | CyrFlip | online=yes | thisDevice=yes | linked=yes", resp.Message);
            Assert.Contains("Old-PC | fms-win | online=no | thisDevice=no | linked=no", resp.Message);
            Assert.Contains("Desk (Home) | FileDO Commander | online=yes | thisDevice=no | linked=yes", resp.Message);

            string json = AppCommandProtocol.Serialize(resp);
            foreach (string forbidden in new[] { "token", "e2eKey", "kem", "circleSecret", "private", "server", "login" })
                Assert.DoesNotContain("\"" + forbidden + "\"", json);
        }

        // ---- 5. exchange device-remove ----

        [Fact]
        public async Task DeviceRemoveRequiresYesRevokesAndRotatesCircleEpochWhenLinked()
        {
            var host = new FakePersonalHost(_server, _circleStore);
            ExchangeAccountEntry self = await EnrollAsync(host, "Owner-PC");
            var otherHost = new FakePersonalHost(_server, new InMemoryCircleStore());
            ExchangeAccountEntry other = await EnrollAsync(otherHost, "Other-PC");

            // Bootstrap circle on owner.
            using (ExchangeDeviceKey ownKey = ExchangeClipboardService.LoadDeviceKey(self)!)
            using (ExchangeSession session = (await host.CreateClient().OpenAsync(self, CancellationToken.None)).Value!)
            {
                Assert.True((await ExchangeCircleWorkflow.BootstrapAsync(
                    host.CreateClient(), session, self, ownKey, _circleStore, CancellationToken.None)).Ok);
            }

            // Missing --yes refused by parser (exit 10).
            Assert.Equal(AppCommandLineKind.Refused, AppCommandLine.Parse(new[] { "exchange", "device-remove", "--device", other.DeviceId }).Kind);

            // --yes=false refused by handler (exit 10).
            AppCommandResponse noConsent = await AppCommandsExchangePersonal.DeviceRemoveAsync(
                Parse("exchange", "device-remove", "--device", other.DeviceId, "--yes=false"), host, s => s, CancellationToken.None);
            Assert.Equal(AppCommandExit.Usage, noConsent.ExitCode);

            // Removing self refused (exit 10).
            AppCommandResponse selfRefused = await AppCommandsExchangePersonal.DeviceRemoveAsync(
                Parse("exchange", "device-remove", "--device", self.DeviceId, "--yes"), host, s => s, CancellationToken.None);
            Assert.Equal(AppCommandExit.Usage, selfRefused.ExitCode);

            // Remove peer in circle -> revoke first, then rotate epoch 1 -> 2.
            _server.Seen.Clear();
            AppCommandResponse removed = await AppCommandsExchangePersonal.DeviceRemoveAsync(
                Parse("exchange", "device-remove", "--device", other.DeviceId, "--yes"), host, s => s, CancellationToken.None);
            Assert.Equal(AppCommandExit.Done, removed.ExitCode);
            Assert.Equal("removed", removed.Data!["outcome"]);
            Assert.Equal(true, removed.Data["rotated"]);
            Assert.Equal(2, removed.Data["circleEpoch"]);
            Assert.Contains("revoke", _server.Seen);
            Assert.Equal(2u, _circleStore.Load(self.Id)!.Epoch);
            Assert.Contains(other.DeviceId, _circleStore.Load(self.Id)!.EvictedDeviceIds);
        }

        // ---- 6. exchange mode ----

        [Fact]
        public async Task ModeRequiresYesToWidenRestoresGrantsOnStrictAndLogsCallerPid()
        {
            var host = new FakePersonalHost(_server, _circleStore) { CurrentMode = AppConfig.RemoteAccessModeStrict };

            // Widening strict -> personal without --yes exits 10.
            AppCommandResponse denied = await AppCommandsExchangePersonal.ModeAsync(
                Parse("exchange", "mode", "personal"), 7777, host, s => s, CancellationToken.None);
            Assert.Equal(AppCommandExit.Usage, denied.ExitCode);
            Assert.Equal(AppConfig.RemoteAccessModeStrict, host.CurrentMode);
            Assert.Empty(host.ModeAuditCalls);

            // Widening strict -> personal with --yes succeeds and records caller PID in T5 log.
            AppCommandResponse toPersonal = await AppCommandsExchangePersonal.ModeAsync(
                Parse("exchange", "mode", "personal", "--yes"), 7777, host, s => s, CancellationToken.None);
            Assert.Equal(AppCommandExit.Done, toPersonal.ExitCode);
            Assert.Equal("changed", toPersonal.Data!["outcome"]);
            Assert.Equal("personal", toPersonal.Data["mode"]);
            Assert.Equal(true, toPersonal.Data["changed"]);
            Assert.Equal(false, toPersonal.Data["restoredGrants"]);
            Assert.Single(host.ModeAuditCalls);
            Assert.Equal(("personal", 7777u, false), host.ModeAuditCalls[0]);
            Assert.Contains(RemoteCommandsLog.Last(), l => l.Contains("mode -> personal") && l.Contains("pid 7777"));

            // Repeating personal without --yes is idempotent (not widening).
            AppCommandResponse repeat = await AppCommandsExchangePersonal.ModeAsync(
                Parse("exchange", "mode", "personal"), 8888, host, s => s, CancellationToken.None);
            Assert.Equal(AppCommandExit.Done, repeat.ExitCode);
            Assert.Equal("already", repeat.Data!["outcome"]);
            Assert.Equal(false, repeat.Data["changed"]);

            // Narrowing personal -> strict needs no --yes, restores grants, logs caller PID.
            AppCommandResponse toStrict = await AppCommandsExchangePersonal.ModeAsync(
                Parse("exchange", "mode", "strict"), 9999, host, s => s, CancellationToken.None);
            Assert.Equal(AppCommandExit.Done, toStrict.ExitCode);
            Assert.Equal("changed", toStrict.Data!["outcome"]);
            Assert.Equal("strict", toStrict.Data["mode"]);
            Assert.Equal(true, toStrict.Data["changed"]);
            Assert.Equal(true, toStrict.Data["restoredGrants"]);
            Assert.Equal(("strict", 9999u, true), host.ModeAuditCalls[1]);
            Assert.Contains(RemoteCommandsLog.Last(), l => l.Contains("mode -> strict") && l.Contains("pid 9999") && l.Contains("restored-grants"));
        }
    }
}
