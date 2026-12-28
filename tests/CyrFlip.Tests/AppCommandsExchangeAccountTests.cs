using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Security;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CyrFlip;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>
    /// Unit tests for local CLI verbs <c>exchange sign-in</c> and <c>exchange sign-out</c> (ticket CYRFLP-0579,
    /// APP-COMMANDS rules 5, 11-14, case C12) over <see cref="FakeExchangeServer"/> and an in-memory host seam.
    /// </summary>
    [Collection("ExchangeSecrets")]
    public class AppCommandsExchangeAccountTests : IDisposable
    {
        private readonly InMemorySecretStore _secrets = new InMemorySecretStore();
        private readonly FakeExchangeServer _server = new FakeExchangeServer();
        private readonly FakeAccount _alice;
        private readonly FakeAccount _bob;
        private readonly string _validLeaf;
        private readonly string _otherLeaf;

        public AppCommandsExchangeAccountTests()
        {
            ExchangeSecrets.Use(_secrets);
            _validLeaf = ExchangeTrust.LeafPin(Encoding.UTF8.GetBytes("test-exchange-server-cert-v1"));
            _otherLeaf = ExchangeTrust.LeafPin(Encoding.UTF8.GetBytes("different-exchange-server-cert-v2"));
            _server.Leaf = _validLeaf;
            _server.Key = ExchangeTrust.LeafPin(Encoding.UTF8.GetBytes("test-exchange-server-key-v1"));
            _alice = _server.AddAccount("alice", "S3cret-Alpha-99!");
            _bob = _server.AddAccount("bob", "S3cret-Beta-77!");
        }

        public void Dispose() => ExchangeSecrets.Use(null);

        private sealed class FakeHost : IExchangeAccountCommandHost
        {
            private readonly FakeExchangeServer _server;
            public readonly List<ExchangeAccountEntry> Accounts = new List<ExchangeAccountEntry>();
            public readonly Dictionary<string, string> Files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public bool ModuleEnabled;
            public int SaveCount;
            public int EnsureConnectedCount;
            public int RemoveCount;
            public bool DeclareSchedule { get; set; }
            public string DefaultDeviceName { get; set; } = "TEST-PC";

            public FakeHost(FakeExchangeServer server) { _server = server; }

            public bool TryReadFile(string fullPath, int maxBytes, out string content)
            {
                if (!Files.TryGetValue(fullPath, out string? found) || found == null
                    || Encoding.UTF8.GetByteCount(found) > maxBytes)
                {
                    content = "";
                    return false;
                }
                content = found;
                return true;
            }

            public Task<IReadOnlyList<ExchangeAccountEntry>> SnapshotAccountsAsync(CancellationToken ct)
                => Task.FromResult<IReadOnlyList<ExchangeAccountEntry>>(Accounts.ToList());

            public ExchangeClient CreateClient() => new ExchangeClient(_server, "26.12.27.1600");

            public Task SaveSignedInAccountAsync(ExchangeAccountEntry entry, bool isNew, CancellationToken ct)
            {
                if (isNew && ExchangeEnrollment.FindSameIdentity(Accounts, entry.Host, entry.Port, entry.Login) == null)
                    Accounts.Add(entry);
                ModuleEnabled = true;
                SaveCount++;
                return Task.CompletedTask;
            }

            public Task EnsureConnectedAsync(ExchangeAccountEntry entry, CancellationToken ct)
            {
                ModuleEnabled = true;
                EnsureConnectedCount++;
                return Task.CompletedTask;
            }

            public Task RemoveAccountsAsync(IReadOnlyList<ExchangeAccountEntry> entries, CancellationToken ct)
            {
                foreach (ExchangeAccountEntry e in entries)
                {
                    e.DeleteSecret();
                    Accounts.Remove(e);
                }
                RemoveCount++;
                return Task.CompletedTask;
            }
        }

        private static AppCommandInvocation Parse(params string[] args)
        {
            AppCommandLineResult parsed = AppCommandLine.Parse(args);
            Assert.Equal(AppCommandLineKind.Command, parsed.Kind);
            return parsed.Invocation!;
        }

        // ------------------------------------------------------------------ Manifest & risk gate

        [Fact]
        public void ManifestDeclaresExchangeSignInAndSignOutAsLocalLeavesMachineVerbs()
        {
            AppCommandManifest m = AppCommandManifest.Shipped;
            Assert.Equal("1.27", m.CliVersion);

            AppCommandSpec? signIn = m.Find("exchange sign-in");
            Assert.NotNull(signIn);
            Assert.Equal("leaves-machine", signIn!.Risk);
            Assert.Equal("start", signIn.ColdStart);
            Assert.Equal("always", signIn.Forward);
            Assert.Equal("done", signIn.Wait);
            Assert.Equal(60000, signIn.TimeoutMs);
            Assert.True(signIn.Idempotent);
            Assert.False(signIn.Interactive);
            Assert.Null(signIn.RemoteConfirm);
            Assert.Equal("1.26", signIn.Since);
            Assert.Equal("path", signIn.Arg("secret-file")!.Kind);
            Assert.True(signIn.Arg("secret-file")!.Required);

            AppCommandSpec? signOut = m.Find("exchange sign-out");
            Assert.NotNull(signOut);
            Assert.Equal("leaves-machine", signOut!.Risk);
            Assert.Equal("start", signOut.ColdStart);
            Assert.Equal("always", signOut.Forward);
            Assert.Equal("done", signOut.Wait);
            Assert.Equal(60000, signOut.TimeoutMs);
            Assert.True(signOut.Idempotent);
            Assert.False(signOut.Interactive);
            Assert.Null(signOut.RemoteConfirm);
            Assert.Equal("1.26", signOut.Since);
            Assert.True(signOut.Arg("yes")!.Required);

            // External commands switch off -> exit 12 switch-off.
            AppCommandResponse? refused = AppCommandVerbs.RiskGate(signIn, settingOn: false, legacy: false, s => s);
            Assert.NotNull(refused);
            Assert.Equal(AppCommandExit.Permission, refused!.ExitCode);
            Assert.Equal(AppCommandReasons.SwitchOff, refused.Reason);
        }

        // ------------------------------------------------------------------ Sign-in happy path, repeat, replace, code

        [Fact]
        public async Task SignInWithSecretFileAndMatchingFingerprintSucceedsAndRepeatReturnsAlready()
        {
            var host = new FakeHost(_server);
            host.Files[@"C:\work\pass.txt"] = "\uFEFFS3cret-Alpha-99!\r\n";

            AppCommandInvocation inv = Parse(
                "exchange", "sign-in",
                "--server", "nas.example.org:22022",
                "--login", "alice",
                "--secret-file", "pass.txt",
                "--fingerprint", _validLeaf,
                "--device-name", "Workstation");

            AppCommandResponse first = await AppCommandsExchangeAccount.SignInAsync(inv, @"C:\work", host, s => s, CancellationToken.None);
            Assert.Equal("done", first.Status);
            Assert.Equal(AppCommandExit.Done, first.ExitCode);
            Assert.Equal("signed-in", first.Data!["outcome"]);
            Assert.True(host.ModuleEnabled);
            Assert.Single(host.Accounts);
            Assert.Equal("alice", host.Accounts[0].Login);
            Assert.Equal(_validLeaf, host.Accounts[0].PinLeaf);
            Assert.Equal(new[] { "enroll" }, _server.Seen);
            Assert.Equal("Workstation", _alice.Devices[0].Name);

            // Repeat without --replace sends nothing and returns "already".
            _server.Seen.Clear();
            AppCommandResponse repeat = await AppCommandsExchangeAccount.SignInAsync(inv, @"C:\work", host, s => s, CancellationToken.None);
            Assert.Equal("done", repeat.Status);
            Assert.Equal(AppCommandExit.Done, repeat.ExitCode);
            Assert.Equal("already", repeat.Data!["outcome"]);
            Assert.Empty(_server.Seen);
            Assert.Single(host.Accounts);
            Assert.Equal(1, host.EnsureConnectedCount);

            // With --replace re-enrolls the existing entry (same deviceId, rotated token).
            string prevId = host.Accounts[0].DeviceId;
            AppCommandInvocation replaceInv = Parse(
                "exchange", "sign-in",
                "--server", "nas.example.org:22022",
                "--login", "alice",
                "--secret-file", "pass.txt",
                "--fingerprint", _validLeaf,
                "--replace");
            AppCommandResponse replaced = await AppCommandsExchangeAccount.SignInAsync(replaceInv, @"C:\work", host, s => s, CancellationToken.None);
            Assert.Equal(AppCommandExit.Done, replaced.ExitCode);
            Assert.Equal("signed-in", replaced.Data!["outcome"]);
            Assert.Single(host.Accounts);
            Assert.Equal(prevId, host.Accounts[0].DeviceId);
            Assert.Equal(new[] { "enroll" }, _server.Seen);
            // DN-5: --replace without --device-name preserves the stored name even when DefaultDeviceName differs.
            Assert.Equal("Workstation", host.Accounts[0].DeviceName);
            Assert.Equal("Workstation", _alice.Devices[0].Name);
        }

        [Fact]
        public async Task SignInUsesDefaultNameNormalizesExplicitVerbatimAndPreservesLegacyOnReplace()
        {
            var host = new FakeHost(_server) { DefaultDeviceName = "MARK (CyrFlip)" };
            host.Files[@"C:\work\pass.txt"] = "S3cret-Alpha-99!\n";

            // New enrollment without --device-name uses host.DefaultDeviceName (<host> (CyrFlip)).
            AppCommandResponse added = await AppCommandsExchangeAccount.SignInAsync(
                Parse("exchange", "sign-in", "--server", "nas.example.org:22022", "--login", "alice", "--secret-file", "pass.txt", "--fingerprint", _validLeaf),
                @"C:\work", host, s => s, CancellationToken.None);
            Assert.Equal(AppCommandExit.Done, added.ExitCode);
            Assert.Equal("MARK (CyrFlip)", host.Accounts[0].DeviceName);
            Assert.Equal("MARK (CyrFlip)", _alice.Devices[0].Name);

            // --replace without --device-name preserves stored name even if host.DefaultDeviceName changes.
            host.DefaultDeviceName = "RENAMED (CyrFlip)";
            AppCommandResponse kept = await AppCommandsExchangeAccount.SignInAsync(
                Parse("exchange", "sign-in", "--server", "nas.example.org:22022", "--login", "alice", "--secret-file", "pass.txt", "--fingerprint", _validLeaf, "--replace"),
                @"C:\work", host, s => s, CancellationToken.None);
            Assert.Equal(AppCommandExit.Done, kept.ExitCode);
            Assert.Equal("MARK (CyrFlip)", host.Accounts[0].DeviceName);
            Assert.Equal("MARK (CyrFlip)", _alice.Devices[0].Name);

            // --replace with explicit --device-name keeps internal spaces and parentheses verbatim without appending (CyrFlip).
            AppCommandResponse custom = await AppCommandsExchangeAccount.SignInAsync(
                Parse("exchange", "sign-in", "--server", "nas.example.org:22022", "--login", "alice", "--secret-file", "pass.txt", "--fingerprint", _validLeaf,
                    "--device-name", "  My  Box (Lab)\u0007  ", "--replace"),
                @"C:\work", host, s => s, CancellationToken.None);
            Assert.Equal(AppCommandExit.Done, custom.ExitCode);
            Assert.Equal("My  Box (Lab)", host.Accounts[0].DeviceName);
            Assert.Equal("My  Box (Lab)", _alice.Devices[0].Name);

            // Pre-upgrade entry (empty DeviceName) with --replace and no --device-name preserves sanitized MachineName (never appends (CyrFlip)).
            host.Accounts[0].DeviceName = "";
            string expectedLegacy = ExchangeDeviceName.NormalizeUserName(Environment.MachineName);
            if (expectedLegacy.Length == 0) expectedLegacy = ExchangeDeviceName.FallbackHost;
            AppCommandResponse legacy = await AppCommandsExchangeAccount.SignInAsync(
                Parse("exchange", "sign-in", "--server", "nas.example.org:22022", "--login", "alice", "--secret-file", "pass.txt", "--fingerprint", _validLeaf, "--replace"),
                @"C:\work", host, s => s, CancellationToken.None);
            Assert.Equal(AppCommandExit.Done, legacy.ExitCode);
            Assert.Equal(expectedLegacy, host.Accounts[0].DeviceName);
            Assert.Equal(expectedLegacy, _alice.Devices[0].Name);
        }

        [Fact]
        public async Task SignInWithConnectionFileAndPairingCodeWorksAndSupportsMultipleAccounts()
        {
            var host = new FakeHost(_server);
            _alice.PairingCodes.Add("PAIR9988");
            host.Files[@"C:\work\conn.txt"] = "FMSEXCH1:x=nas.example.org%3A22022&fp=" + Uri.EscapeDataString(_validLeaf) + "&u=alice&n=Home";
            host.Files[@"C:\work\code.txt"] = "PAIR9988\n";

            AppCommandInvocation inv1 = Parse(
                "exchange", "sign-in",
                "--connection-file", "conn.txt",
                "--secret-file", "code.txt",
                "--code");
            AppCommandResponse r1 = await AppCommandsExchangeAccount.SignInAsync(inv1, @"C:\work", host, s => s, CancellationToken.None);
            Assert.Equal(AppCommandExit.Done, r1.ExitCode);
            Assert.Equal("signed-in", r1.Data!["outcome"]);
            Assert.Single(host.Accounts);
            Assert.Equal("Home", host.Accounts[0].DisplayName);

            // Second account on same server adds a second entry without disturbing the first.
            host.Files[@"C:\work\bob.txt"] = "S3cret-Beta-77!";
            AppCommandInvocation inv2 = Parse(
                "exchange", "sign-in",
                "--server", "nas.example.org:22022",
                "--login", "bob",
                "--secret-file", "bob.txt",
                "--fingerprint", _validLeaf);
            AppCommandResponse r2 = await AppCommandsExchangeAccount.SignInAsync(inv2, @"C:\work", host, s => s, CancellationToken.None);
            Assert.Equal(AppCommandExit.Done, r2.ExitCode);
            Assert.Equal("signed-in", r2.Data!["outcome"]);
            Assert.Equal(2, host.Accounts.Count);
        }

        [Fact]
        public async Task SignInTrustsPlatformCaCertificateWithoutFingerprint()
        {
            _server.Policy = SslPolicyErrors.None;
            var host = new FakeHost(_server);
            host.Files[@"C:\work\pass.txt"] = "S3cret-Alpha-99!";

            AppCommandInvocation inv = Parse(
                "exchange", "sign-in",
                "--server", "nas.example.org:22022",
                "--login", "alice",
                "--secret-file", "pass.txt");
            AppCommandResponse r = await AppCommandsExchangeAccount.SignInAsync(inv, @"C:\work", host, s => s, CancellationToken.None);
            Assert.Equal(AppCommandExit.Done, r.ExitCode);
            Assert.Equal("signed-in", r.Data!["outcome"]);
            Assert.Equal("", host.Accounts[0].PinLeaf);
        }

        // ------------------------------------------------------------------ Certificate trust before password

        [Fact]
        public async Task UntrustedCertificateWithoutFingerprintIsRefusedBeforeAnyCredentialLeaves()
        {
            var host = new FakeHost(_server);
            host.Files[@"C:\work\pass.txt"] = "S3cret-Alpha-99!";

            AppCommandInvocation inv = Parse(
                "exchange", "sign-in",
                "--server", "nas.example.org:22022",
                "--login", "alice",
                "--secret-file", "pass.txt");
            AppCommandResponse r = await AppCommandsExchangeAccount.SignInAsync(inv, @"C:\work", host, s => s, CancellationToken.None);
            Assert.Equal("refused", r.Status);
            Assert.Equal(AppCommandExit.Usage, r.ExitCode);
            Assert.Equal(AppCommandReasons.UntrustedCert, r.Reason);
            Assert.Equal("untrusted", r.Data!["outcome"]);
            Assert.Equal(_validLeaf, r.Data["fingerprint"]);
            Assert.Empty(_server.Seen);
            Assert.Empty(host.Accounts);
        }

        [Fact]
        public async Task WrongFingerprintIsRefusedBeforeAnyCredentialLeaves()
        {
            var host = new FakeHost(_server);
            host.Files[@"C:\work\pass.txt"] = "S3cret-Alpha-99!";

            AppCommandInvocation inv = Parse(
                "exchange", "sign-in",
                "--server", "nas.example.org:22022",
                "--login", "alice",
                "--secret-file", "pass.txt",
                "--fingerprint", _otherLeaf);
            AppCommandResponse r = await AppCommandsExchangeAccount.SignInAsync(inv, @"C:\work", host, s => s, CancellationToken.None);
            Assert.Equal("refused", r.Status);
            Assert.Equal(AppCommandExit.Usage, r.ExitCode);
            Assert.Equal(AppCommandReasons.UntrustedCert, r.Reason);
            Assert.Equal("untrusted", r.Data!["outcome"]);
            Assert.Equal(_validLeaf, r.Data["fingerprint"]);
            Assert.Empty(_server.Seen);
            Assert.Empty(host.Accounts);
        }

        // ------------------------------------------------------------------ Network, credentials, validation & C12 redaction

        [Fact]
        public async Task UnreachableServerReturnsExit15Network()
        {
            _server.Unreachable = true;
            var host = new FakeHost(_server);
            host.Files[@"C:\work\pass.txt"] = "S3cret-Alpha-99!";

            AppCommandInvocation inv = Parse(
                "exchange", "sign-in",
                "--server", "nas.example.org:22022",
                "--login", "alice",
                "--secret-file", "pass.txt",
                "--fingerprint", _validLeaf);
            AppCommandResponse r = await AppCommandsExchangeAccount.SignInAsync(inv, @"C:\work", host, s => s, CancellationToken.None);
            Assert.Equal("failed", r.Status);
            Assert.Equal(AppCommandExit.Network, r.ExitCode);
            Assert.Equal(AppCommandReasons.Network, r.Reason);
        }

        [Fact]
        public async Task SecretNeverAppearsInResponseMessageDataOrLogOnSuccessOrFailure()
        {
            const string secret = "TopSecret-Canary-7741!";
            const string secretPath = @"C:\work\very-private-dir\pass.txt";
            var host = new FakeHost(_server);
            host.Files[secretPath] = secret;

            // Wrong password failure path
            AppCommandInvocation badInv = Parse(
                "exchange", "sign-in",
                "--server", "nas.example.org:22022",
                "--login", "alice",
                "--secret-file", secretPath,
                "--fingerprint", _validLeaf);
            AppCommandResponse badResp = await AppCommandsExchangeAccount.SignInAsync(badInv, @"C:\work", host, s => s, CancellationToken.None);
            Assert.Equal(AppCommandExit.Failed, badResp.ExitCode);
            string badJson = AppCommandProtocol.Serialize(badResp);
            string badLog = AppCommandsLog.Line(new DateTime(2026, 12, 27, 16, 0, 0), badInv.Spec.Name, "cli", 1234, badResp);
            Assert.DoesNotContain(secret, badJson);
            Assert.DoesNotContain(secret, badLog);
            Assert.DoesNotContain("very-private-dir", badJson);
            Assert.DoesNotContain("very-private-dir", badLog);

            // Success path
            _alice.Password = secret;
            AppCommandResponse okResp = await AppCommandsExchangeAccount.SignInAsync(badInv, @"C:\work", host, s => s, CancellationToken.None);
            Assert.Equal(AppCommandExit.Done, okResp.ExitCode);
            string okJson = AppCommandProtocol.Serialize(okResp);
            string okLog = AppCommandsLog.Line(new DateTime(2026, 12, 27, 16, 0, 0), badInv.Spec.Name, "cli", 1234, okResp);
            Assert.DoesNotContain(secret, okJson);
            Assert.DoesNotContain(secret, okLog);
            Assert.DoesNotContain("very-private-dir", okJson);
            Assert.DoesNotContain("very-private-dir", okLog);
        }

        [Fact]
        public async Task MissingSecretFileReturnsExit11TargetMissingWithoutEchoingPath()
        {
            var host = new FakeHost(_server);
            AppCommandInvocation inv = Parse(
                "exchange", "sign-in",
                "--server", "nas.example.org:22022",
                "--login", "alice",
                "--secret-file", @"C:\missing\secret-canary.txt");
            AppCommandResponse r = await AppCommandsExchangeAccount.SignInAsync(inv, @"C:\work", host, s => s, CancellationToken.None);
            Assert.Equal(AppCommandExit.NotReady, r.ExitCode);
            Assert.Equal(AppCommandReasons.TargetMissing, r.Reason);
            Assert.DoesNotContain("secret-canary.txt", r.Message);
            Assert.Empty(_server.Seen);
        }

        [Fact]
        public async Task InvalidSignInArgumentsAreRefusedWithExit10BeforeNetwork()
        {
            var host = new FakeHost(_server);
            host.Files[@"C:\work\pass.txt"] = "S3cret-Alpha-99!";

            // Missing --login with --server
            AppCommandResponse noLogin = await AppCommandsExchangeAccount.SignInAsync(
                Parse("exchange", "sign-in", "--server", "nas.example.org:22022", "--secret-file", "pass.txt"),
                @"C:\work", host, s => s, CancellationToken.None);
            Assert.Equal(AppCommandExit.Usage, noLogin.ExitCode);

            // Bad --server
            AppCommandResponse badServer = await AppCommandsExchangeAccount.SignInAsync(
                Parse("exchange", "sign-in", "--server", "not-a-host-port", "--login", "alice", "--secret-file", "pass.txt"),
                @"C:\work", host, s => s, CancellationToken.None);
            Assert.Equal(AppCommandExit.Usage, badServer.ExitCode);

            // Bad --fingerprint
            AppCommandResponse badFp = await AppCommandsExchangeAccount.SignInAsync(
                Parse("exchange", "sign-in", "--server", "nas.example.org:22022", "--login", "alice", "--secret-file", "pass.txt", "--fingerprint", "SHA256:short"),
                @"C:\work", host, s => s, CancellationToken.None);
            Assert.Equal(AppCommandExit.Usage, badFp.ExitCode);
            Assert.Empty(_server.Seen);
        }

        // ------------------------------------------------------------------ Sign-out

        [Fact]
        public async Task SignOutFiltersByServerAndLoginRevokesAndDeletesSecrets()
        {
            var host = new FakeHost(_server);
            host.Files[@"C:\work\a.txt"] = "S3cret-Alpha-99!";
            host.Files[@"C:\work\b.txt"] = "S3cret-Beta-77!";

            await AppCommandsExchangeAccount.SignInAsync(
                Parse("exchange", "sign-in", "--server", "nas.example.org:22022", "--login", "alice", "--secret-file", "a.txt", "--fingerprint", _validLeaf),
                @"C:\work", host, s => s, CancellationToken.None);
            await AppCommandsExchangeAccount.SignInAsync(
                Parse("exchange", "sign-in", "--server", "nas.example.org:22022", "--login", "bob", "--secret-file", "b.txt", "--fingerprint", _validLeaf),
                @"C:\work", host, s => s, CancellationToken.None);
            Assert.Equal(2, host.Accounts.Count);
            Assert.Equal(2, _secrets.Count);

            // --login without --server is refused (exit 10).
            AppCommandResponse loginOnly = await AppCommandsExchangeAccount.SignOutAsync(
                Parse("exchange", "sign-out", "--login", "alice", "--yes"), host, s => s, CancellationToken.None);
            Assert.Equal(AppCommandExit.Usage, loginOnly.ExitCode);
            Assert.Equal(2, host.Accounts.Count);

            // --yes=false is refused (exit 10).
            AppCommandResponse noConsent = await AppCommandsExchangeAccount.SignOutAsync(
                Parse("exchange", "sign-out", "--yes=false"), host, s => s, CancellationToken.None);
            Assert.Equal(AppCommandExit.Usage, noConsent.ExitCode);

            // Sign out only alice: bob remains.
            _server.Seen.Clear();
            AppCommandResponse outAlice = await AppCommandsExchangeAccount.SignOutAsync(
                Parse("exchange", "sign-out", "--server", "nas.example.org:22022", "--login", "alice", "--yes"),
                host, s => s, CancellationToken.None);
            Assert.Equal(AppCommandExit.Done, outAlice.ExitCode);
            Assert.Equal("signed-out", outAlice.Data!["outcome"]);
            Assert.Equal(1, outAlice.Data["removedCount"]);
            Assert.Equal(true, outAlice.Data["serverTold"]);
            Assert.Contains("revoke", _server.Seen);
            Assert.Single(host.Accounts);
            Assert.Equal("bob", host.Accounts[0].Login);
            Assert.Equal(1, _secrets.Count);

            // Sign out bob while server is unreachable: local entry removed, serverTold=false.
            _server.Unreachable = true;
            AppCommandResponse outBob = await AppCommandsExchangeAccount.SignOutAsync(
                Parse("exchange", "sign-out", "--yes"), host, s => s, CancellationToken.None);
            Assert.Equal(AppCommandExit.Done, outBob.ExitCode);
            Assert.Equal("signed-out", outBob.Data!["outcome"]);
            Assert.Equal(1, outBob.Data["removedCount"]);
            Assert.Equal(false, outBob.Data["serverTold"]);
            Assert.Empty(host.Accounts);
            Assert.Equal(0, _secrets.Count);

            // Repeat with no accounts left -> outcome "none", exit 0.
            AppCommandResponse none = await AppCommandsExchangeAccount.SignOutAsync(
                Parse("exchange", "sign-out", "--yes"), host, s => s, CancellationToken.None);
            Assert.Equal(AppCommandExit.Done, none.ExitCode);
            Assert.Equal("none", none.Data!["outcome"]);
            Assert.Equal(0, none.Data["removedCount"]);
            Assert.Equal(true, none.Data["serverTold"]);
        }
    }
}
