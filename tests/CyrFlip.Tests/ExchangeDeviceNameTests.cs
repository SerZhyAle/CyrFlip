using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using CyrFlip;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>
    /// Unit tests for <see cref="ExchangeDeviceName"/>, <see cref="ExchangeAccountEntry.DeviceName"/>,
    /// enrollment name resolution, and directory self-name caching (DEVICE-EXCHANGE 1.44 item JA,
    /// rules DN-1, DN-2, DN-4, DN-5; ticket CYRFLP-0613).
    /// </summary>
    [Collection("ExchangeSecrets")]
    public class ExchangeDeviceNameTests : IDisposable
    {
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private readonly InMemorySecretStore _secrets = new InMemorySecretStore();
        private readonly FakeExchangeServer _server = new FakeExchangeServer();
        private readonly FakeAccount _alice;

        public ExchangeDeviceNameTests()
        {
            ExchangeSecrets.Use(_secrets);
            _alice = _server.AddAccount("alice");
            _server.Features.Add(ExchangeWire.FeatureNotes);
        }

        public void Dispose() => ExchangeSecrets.Use(null);

        private ExchangeClient Client() => new ExchangeClient(_server, "26.12.27.1900");

        private static void AssertValidUtf8(string value)
        {
            byte[] bytes = StrictUtf8.GetBytes(value);
            Assert.Equal(value, StrictUtf8.GetString(bytes));
        }

        // ---------------------------------------------------------------- DN-1

        [Fact]
        public void ConstantsMatchDeviceExchangeItemJa()
        {
            Assert.Equal("CyrFlip", ExchangeDeviceName.ShortProgramName);
            Assert.Equal(" (CyrFlip)", ExchangeDeviceName.Suffix);
            Assert.Equal(10, ExchangeDeviceName.Suffix.Length);
            Assert.Equal(64, ExchangeDeviceName.MaxChars);
            Assert.Equal(54, ExchangeDeviceName.MaxHostChars);
            Assert.Equal("Windows PC", ExchangeDeviceName.FallbackHost);
        }

        [Theory]
        [InlineData("MARK", "MARK (CyrFlip)")]
        [InlineData("  MARK   LAB  PC  ", "MARK LAB PC (CyrFlip)")]
        [InlineData("MARK\u00A0\u00A0PC", "MARK PC (CyrFlip)")]
        [InlineData("MARK\u0000\u0007\u001F\u007F\u0085PC", "MARKPC (CyrFlip)")]
        [InlineData("MARK\t\r\nPC", "MARKPC (CyrFlip)")]
        [InlineData("", "Windows PC (CyrFlip)")]
        [InlineData(null, "Windows PC (CyrFlip)")]
        [InlineData("   \t\r\n\u0007  ", "Windows PC (CyrFlip)")]
        public void DefaultNameFormatsHostWithSuffixAndFallback(string? input, string expected)
        {
            string actual = ExchangeDeviceName.DefaultName(input);
            Assert.Equal(expected, actual);
            AssertValidUtf8(actual);
            Assert.True(actual.Length <= ExchangeDeviceName.MaxChars);
        }

        [Fact]
        public void DefaultNameStripsUnpairedSurrogatesForValidUtf8()
        {
            string highOnly = ExchangeDeviceName.DefaultName("A\uD83DB");
            string lowOnly = ExchangeDeviceName.DefaultName("A\uDE00B");
            Assert.Equal("AB (CyrFlip)", highOnly);
            Assert.Equal("AB (CyrFlip)", lowOnly);
            AssertValidUtf8(highOnly);
            AssertValidUtf8(lowOnly);
        }

        // ---------------------------------------------------------------- DN-2

        [Fact]
        public void DefaultNameClipsHostFirstWithoutCuttingSuffix()
        {
            string exact = ExchangeDeviceName.DefaultName(new string('A', 54));
            Assert.Equal(64, exact.Length);
            Assert.Equal(new string('A', 54) + " (CyrFlip)", exact);

            string overlong = ExchangeDeviceName.DefaultName(new string('A', 70));
            Assert.Equal(64, overlong.Length);
            Assert.Equal(new string('A', 54) + " (CyrFlip)", overlong);

            string trailingSpaceAtCut = ExchangeDeviceName.DefaultName(new string('A', 53) + "  BC");
            Assert.Equal(new string('A', 53) + " (CyrFlip)", trailingSpaceAtCut);

            string cyrillic = ExchangeDeviceName.DefaultName(new string('Я', 60));
            Assert.Equal(64, cyrillic.Length);
            Assert.Equal(new string('Я', 54) + " (CyrFlip)", cyrillic);
            AssertValidUtf8(cyrillic);
        }

        [Fact]
        public void DefaultNameNeverSplitsUtf16SurrogatePair()
        {
            string emoji = "\uD83D\uDE00";

            string fits = ExchangeDeviceName.DefaultName(new string('A', 52) + emoji);
            Assert.Equal(64, fits.Length);
            Assert.Equal(new string('A', 52) + emoji + " (CyrFlip)", fits);
            AssertValidUtf8(fits);

            string boundary = ExchangeDeviceName.DefaultName(new string('A', 53) + emoji);
            Assert.Equal(63, boundary.Length);
            Assert.Equal(new string('A', 53) + " (CyrFlip)", boundary);
            AssertValidUtf8(boundary);

            string spaceBeforeBoundary = ExchangeDeviceName.DefaultName(new string('A', 52) + " " + emoji);
            Assert.Equal(62, spaceBeforeBoundary.Length);
            Assert.Equal(new string('A', 52) + " (CyrFlip)", spaceBeforeBoundary);
            AssertValidUtf8(spaceBeforeBoundary);
        }

        [Theory]
        [InlineData("MARK (CyrFlip)", "MARK (CyrFlip)")]
        [InlineData("mark (cyrflip)", "mark (CyrFlip)")]
        [InlineData("MARK  (CYRFLIP)", "MARK (CyrFlip)")]
        [InlineData("(CyrFlip)", "(CyrFlip) (CyrFlip)")]
        [InlineData(" (CyrFlip)", "(CyrFlip) (CyrFlip)")]
        public void DefaultNameIsCaseInsensitivelyIdempotent(string input, string expected)
        {
            string once = ExchangeDeviceName.DefaultName(input);
            string twice = ExchangeDeviceName.DefaultName(once);
            Assert.Equal(expected, once);
            Assert.Equal(once, twice);
            AssertValidUtf8(once);
        }

        [Fact]
        public void DefaultNameClipsOverlongInputThatAlreadyEndsWithSuffix()
        {
            string input = new string('A', 60) + " (CyrFlip)";
            string result = ExchangeDeviceName.DefaultName(input);
            Assert.Equal(64, result.Length);
            Assert.Equal(new string('A', 54) + " (CyrFlip)", result);
            Assert.Equal(result, ExchangeDeviceName.DefaultName(result));
        }

        // ---------------------------------------------------------------- DN-4

        [Theory]
        [InlineData("MARK", "MARK")]
        [InlineData("  My  Custom  PC\u0007\r\n  ", "My  Custom  PC")]
        [InlineData("Home PC (Main)", "Home PC (Main)")]
        [InlineData(null, "")]
        [InlineData("", "")]
        [InlineData("   \u0001\t  ", "")]
        public void NormalizeUserNameKeepsUserTextVerbatimWithoutSuffix(string? input, string expected)
        {
            string actual = ExchangeDeviceName.NormalizeUserName(input);
            Assert.Equal(expected, actual);
            AssertValidUtf8(actual);
        }

        [Fact]
        public void NormalizeUserNameClipsTo64CharsSafelyWithoutSplittingSurrogates()
        {
            string emoji = "\uD83D\uDE00";

            Assert.Equal(new string('A', 64), ExchangeDeviceName.NormalizeUserName(new string('A', 70)));
            Assert.Equal(new string('A', 62) + emoji, ExchangeDeviceName.NormalizeUserName(new string('A', 62) + emoji));
            Assert.Equal(new string('A', 63), ExchangeDeviceName.NormalizeUserName(new string('A', 63) + emoji));
            Assert.Equal(new string('A', 63), ExchangeDeviceName.NormalizeUserName(new string('A', 63) + " B"));
            Assert.Equal("XYZ", ExchangeDeviceName.NormalizeUserName("X\uD83DY\uDE00Z"));
            AssertValidUtf8(ExchangeDeviceName.NormalizeUserName(new string('A', 63) + emoji));
        }

        // ---------------------------------------------------------------- DN-5 JSON & resolution

        [Fact]
        public void AccountEntryOmitsEmptyDeviceNameAndRoundTripsSetValue()
        {
            var preUpgrade = new ExchangeAccountEntry { Host = "nas.example.org", Port = 22022, Login = "alice", DeviceId = "dev-1" };
            string emptyJson = ExchangeAccountEntry.SerializeList(new[] { preUpgrade });
            Assert.DoesNotContain("\"deviceName\"", emptyJson);

            ExchangeAccountEntry fromOld = ExchangeAccountEntry.DeserializeList(
                "[{\"id\":\"e1\",\"host\":\"nas.example.org\",\"port\":22022,\"login\":\"alice\",\"deviceId\":\"dev-1\"}]").Single();
            Assert.Equal("", fromOld.DeviceName);
            Assert.DoesNotContain("\"deviceName\"", ExchangeAccountEntry.SerializeList(new[] { fromOld }));

            var named = new ExchangeAccountEntry
            {
                Host = "nas.example.org",
                Port = 22022,
                Login = "alice",
                DeviceId = "dev-2",
                DeviceName = "MARK (CyrFlip) \uD83D\uDE00",
            };
            string namedJson = ExchangeAccountEntry.SerializeList(new[] { named });
            Assert.Contains("\"deviceName\"", namedJson);
            ExchangeAccountEntry roundTripped = ExchangeAccountEntry.DeserializeList(namedJson).Single();
            Assert.Equal(named.DeviceName, roundTripped.DeviceName);
        }

        [Fact]
        public void ResolveForEnrollHandlesNewExistingAndPreUpgradeEntries()
        {
            var existing = new ExchangeAccountEntry { DeviceName = "Stored Name" };
            var preUpgrade = new ExchangeAccountEntry { DeviceName = "" };

            Assert.Equal("MARK (CyrFlip)", ExchangeDeviceName.ResolveForEnroll("", null, "MARK"));
            Assert.Equal("Custom  Name", ExchangeDeviceName.ResolveForEnroll("  Custom  Name  ", null, "MARK"));
            Assert.Equal("Stored Name", ExchangeDeviceName.ResolveForEnroll("", existing, "OTHER-PC"));
            Assert.Equal("Renamed PC", ExchangeDeviceName.ResolveForEnroll("Renamed PC", existing, "OTHER-PC"));
            Assert.Equal("OLD-PC", ExchangeDeviceName.ResolveForEnroll("", preUpgrade, "OLD-PC"));
            Assert.Equal("Windows PC", ExchangeDeviceName.ResolveForEnroll("", preUpgrade, "  \u0007 "));
        }

        [Fact]
        public void CacheSelfNameCachesNormalizedDirectoryNameOnlyWhenEmpty()
        {
            var self = new ExchangeAccountEntry { DeviceId = "self-id", DeviceName = "" };
            var othersOnly = new[] { new ExchangePeer { DeviceId = "other-id", Name = "Phone" } };
            Assert.False(ExchangeDeviceName.CacheSelfName(self, othersOnly));
            Assert.Equal("", self.DeviceName);

            var blankSelf = new[] { new ExchangePeer { DeviceId = "self-id", Name = "  \u0007  " } };
            Assert.False(ExchangeDeviceName.CacheSelfName(self, blankSelf));
            Assert.Equal("", self.DeviceName);

            var overlongSelf = new[] { new ExchangePeer { DeviceId = "self-id", Name = new string('B', 63) + "\uD83D\uDE00" } };
            Assert.True(ExchangeDeviceName.CacheSelfName(self, overlongSelf));
            Assert.Equal(new string('B', 63), self.DeviceName);
            AssertValidUtf8(self.DeviceName);

            var renamed = new[] { new ExchangePeer { DeviceId = "self-id", Name = "Different Name" } };
            Assert.False(ExchangeDeviceName.CacheSelfName(self, renamed));
            Assert.Equal(new string('B', 63), self.DeviceName);
        }

        // ---------------------------------------------------------------- Enrollment & directory wiring

        [Fact]
        public async Task EnrollAsyncAppliesDefaultNameAndSurrogateSafeClipping()
        {
            var pin = new ExchangePin(_server.Leaf, _server.Key);
            string id1 = ExchangeEnrollment.NewDeviceId();
            ExchangeOutcome<ExchangeWelcome> def = await Client().EnrollAsync(new ExchangeEnrollRequest
            {
                Host = "nas.example.org", Port = 22022, Pin = pin, Login = "alice", Password = "Passw0rdTest",
                DeviceId = id1, DeviceName = "", DeviceKem = "BAAA",
            }, CancellationToken.None);
            Assert.True(def.Ok, def.Code);
            Assert.Equal(ExchangeDeviceName.DefaultName(Environment.MachineName), _alice.Devices.Single(d => d.DeviceId == id1).Name);

            string id2 = ExchangeEnrollment.NewDeviceId();
            string rawLong = new string('C', 63) + "\uD83D\uDE00";
            ExchangeOutcome<ExchangeWelcome> clipped = await Client().EnrollAsync(new ExchangeEnrollRequest
            {
                Host = "nas.example.org", Port = 22022, Pin = pin, Login = "alice", Password = "Passw0rdTest",
                DeviceId = id2, DeviceName = rawLong, DeviceKem = "BAAA",
            }, CancellationToken.None);
            Assert.True(clipped.Ok, clipped.Code);
            Assert.Equal(new string('C', 63), _alice.Devices.Single(d => d.DeviceId == id2).Name);
        }

        [Fact]
        public async Task JoinAsyncStoresDefaultAndPreservesExistingOrLegacyNames()
        {
            var pin = new ExchangePin(_server.Leaf, _server.Key);
            string expectedDefault = ExchangeDeviceName.DefaultName(Environment.MachineName);
            string expectedLegacy = ExchangeDeviceName.NormalizeUserName(Environment.MachineName);
            if (expectedLegacy.Length == 0) expectedLegacy = ExchangeDeviceName.FallbackHost;

            // New enrollment with empty name gets <host> (CyrFlip) and stores it.
            ExchangeOutcome<ExchangeAccountEntry> fresh = await ExchangeEnrollment.JoinAsync(Client(), new ExchangeJoinRequest
            {
                Host = "nas.example.org", Port = 22022, Pin = pin, Login = "alice", Password = "Passw0rdTest",
                DeviceName = "",
            }, null, CancellationToken.None);
            Assert.True(fresh.Ok, fresh.Code);
            ExchangeAccountEntry entry = fresh.Value!;
            Assert.Equal(expectedDefault, entry.DeviceName);
            Assert.Equal(expectedDefault, _alice.Devices.Single(d => d.DeviceId == entry.DeviceId).Name);

            // Re-enrollment without an explicit name preserves stored custom name.
            entry.DeviceName = "Office Desk";
            ExchangeOutcome<ExchangeAccountEntry> kept = await ExchangeEnrollment.JoinAsync(Client(), new ExchangeJoinRequest
            {
                Host = "nas.example.org", Port = 22022, Pin = pin, Login = "alice", Password = "Passw0rdTest",
                DeviceName = "",
            }, entry, CancellationToken.None);
            Assert.True(kept.Ok, kept.Code);
            Assert.Equal("Office Desk", kept.Value!.DeviceName);
            Assert.Equal("Office Desk", _alice.Devices.Single(d => d.DeviceId == entry.DeviceId).Name);

            // Re-enrollment with an explicit name stores it verbatim (DN-4).
            ExchangeOutcome<ExchangeAccountEntry> explicitRename = await ExchangeEnrollment.JoinAsync(Client(), new ExchangeJoinRequest
            {
                Host = "nas.example.org", Port = 22022, Pin = pin, Login = "alice", Password = "Passw0rdTest",
                DeviceName = "  Studio  Rig  ",
            }, entry, CancellationToken.None);
            Assert.True(explicitRename.Ok, explicitRename.Code);
            Assert.Equal("Studio  Rig", explicitRename.Value!.DeviceName);
            Assert.Equal("Studio  Rig", _alice.Devices.Single(d => d.DeviceId == entry.DeviceId).Name);

            // Pre-upgrade entry (DeviceName == "") re-enrolling without explicit name preserves legacy sanitized host.
            entry.DeviceName = "";
            ExchangeOutcome<ExchangeAccountEntry> legacy = await ExchangeEnrollment.JoinAsync(Client(), new ExchangeJoinRequest
            {
                Host = "nas.example.org", Port = 22022, Pin = pin, Login = "alice", Password = "Passw0rdTest",
                DeviceName = "",
            }, entry, CancellationToken.None);
            Assert.True(legacy.Ok, legacy.Code);
            Assert.Equal(expectedLegacy, legacy.Value!.DeviceName);
            Assert.Equal(expectedLegacy, _alice.Devices.Single(d => d.DeviceId == entry.DeviceId).Name);
        }

        [Fact]
        public async Task DirectoryReadInClipboardServiceAndNotesSyncCachesEmptySelfName()
        {
            var pin = new ExchangePin(_server.Leaf, _server.Key);
            ExchangeAccountEntry entry = (await ExchangeEnrollment.JoinAsync(Client(), new ExchangeJoinRequest
            {
                Host = "nas.example.org", Port = 22022, Pin = pin, Login = "alice", Password = "Passw0rdTest",
                DeviceName = "LegacyBox",
            }, null, CancellationToken.None)).Value!;

            // Simulate a pre-upgrade entry whose stored DeviceName is empty while the server directory holds "LegacyBox".
            entry.DeviceName = "";
            int saves = 0;
            var config = new AppConfig { EnableExchangeClipboard = true, ExchangeClipboardAccounts = { entry } };
            var clipboard = new ExchangeClipboardService(config, Client(), () => saves++);
            var payload = new ExchangeClipboardPayload
            {
                Kind = ExchangeClipboardPayload.Text,
                Bytes = Encoding.UTF8.GetBytes("hi"),
                ClearSize = 2,
            };
            ExchangeSendReport send = await clipboard.SendAsync(payload, CancellationToken.None);
            Assert.Equal(ExchangeCodes.NoOtherDevice, send.Entries.Single().Code);
            Assert.Equal("LegacyBox", entry.DeviceName);
            Assert.True(saves > 0);

            // Fetch path also caches self name without forcing re-enroll.
            entry.DeviceName = "";
            saves = 0;
            ExchangeFetchReport fetch = await clipboard.FetchAsync(CancellationToken.None);
            Assert.Equal(ExchangeCodes.ClipboardEmpty, fetch.Code);
            Assert.Equal("LegacyBox", entry.DeviceName);
            Assert.True(saves > 0);

            // Notes sync also caches self name without overwriting an already-set value.
            entry.DeviceName = "";
            saves = 0;
            var notes = new ExchangeNotesSync(Client(), () => saves++);
            var local = new EmptyNotesLocal();
            var state = new ExchangeNotesSyncState();
            ExchangeNotesSyncReport syncReport = await notes.SyncAsync(entry, local, state, CancellationToken.None);
            Assert.True(syncReport.Ok, syncReport.Code);
            Assert.Equal("LegacyBox", entry.DeviceName);
            Assert.True(saves > 0);
        }

        // ---------------------------------------------------------------- Sign-in dialog & localization (CYRFLP-0614)

        [Fact]
        public void DeviceNameCaptionIsTranslatedInAllSupportedLanguages()
        {
            const string key = "Device name:";
            var entry = Localization.All.Single(e => e.Key == key);
            Assert.Equal(Localization.Names.Length, entry.Value.Length);
            var cyrillic = new Regex("[Ѐ-ӿ]");
            for (int i = 0; i < Localization.Names.Length; i++)
            {
                string lang = Localization.Names[i];
                string text = Localization.Translate(lang, key);
                Assert.False(string.IsNullOrWhiteSpace(text), $"Missing translation for '{key}' in {lang}");
                Assert.DoesNotContain("...", text);
                Assert.DoesNotContain("…", text);
                Assert.DoesNotContain(" — ", text);
                Assert.DoesNotContain("——", text);
                if (lang == "Русский" || lang == "Українська")
                    Assert.True(cyrillic.IsMatch(text), $"Expected Cyrillic translation for '{key}' in {lang}, got '{text}'");
                else
                    Assert.False(cyrillic.IsMatch(text), $"Unexpected Cyrillic in {lang} translation for '{key}': '{text}'");
            }
        }

        [Fact]
        public void WinFormsExchangeAccountDialogPrefillsDeviceNameAndDisablesWhenBusy()
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
                    string expectedDefault = ExchangeDeviceName.DefaultName(Environment.MachineName);
                    string expectedLegacy = ExchangeDeviceName.NormalizeUserName(Environment.MachineName);
                    if (expectedLegacy.Length == 0) expectedLegacy = ExchangeDeviceName.FallbackHost;

                    var named = new ExchangeAccountEntry
                    {
                        Host = "nas.example.org", Port = 22022, Login = "alice",
                        DeviceId = "dev-1", DeviceName = "Office Desk",
                    };
                    var preUpgrade = new ExchangeAccountEntry
                    {
                        Host = "nas.example.org", Port = 22022, Login = "alice",
                        DeviceId = "dev-2", DeviceName = "",
                    };

                    var cases = new (ExchangeAccountEntry? Existing, string Expected)[]
                    {
                        (null, expectedDefault),
                        (named, "Office Desk"),
                        (preUpgrade, expectedLegacy),
                    };

                    foreach (var (existing, expected) in cases)
                    {
                        using var dlg = new ExchangeAccountDialog(
                            "English",
                            existing != null ? new[] { existing } : Array.Empty<ExchangeAccountEntry>(),
                            existing);
                        var deviceBox = (TextBox)typeof(ExchangeAccountDialog).GetField("_deviceNameBox", Hidden)!.GetValue(dlg)!;
                        var loginBox = (TextBox)typeof(ExchangeAccountDialog).GetField("_loginBox", Hidden)!.GetValue(dlg)!;
                        var methodBox = (ComboBox)typeof(ExchangeAccountDialog).GetField("_methodBox", Hidden)!.GetValue(dlg)!;
                        var passwordBox = (TextBox)typeof(ExchangeAccountDialog).GetField("_passwordBox", Hidden)!.GetValue(dlg)!;
                        var mark = (ExchangeMarkPicture)typeof(ExchangeAccountDialog).GetField("_mark", Hidden)!.GetValue(dlg)!;

                        Assert.Equal(ExchangeClient.MaxDeviceNameChars, deviceBox.MaxLength);
                        Assert.Equal(loginBox.Width, deviceBox.Width);
                        Assert.Equal(expected, deviceBox.Text);
                        Assert.True(deviceBox.Enabled);
                        Assert.IsType<Label>(mark.Parent!.Controls[1]);
                        Assert.NotNull(dlg.AcceptButton);
                        Assert.NotNull(dlg.CancelButton);

                        Control.ControlCollection columnControls = deviceBox.Parent!.Controls;
                        int loginIdx = columnControls.IndexOf(loginBox);
                        int deviceIdx = columnControls.IndexOf(deviceBox);
                        int methodIdx = columnControls.IndexOf(methodBox);
                        int passwordIdx = columnControls.IndexOf(passwordBox);
                        Assert.True(loginIdx >= 0 && loginIdx < deviceIdx && deviceIdx < methodIdx && methodIdx < passwordIdx);

                        MethodInfo setBusy = typeof(ExchangeAccountDialog).GetMethod("SetBusy", Hidden)!;
                        setBusy.Invoke(dlg, new object[] { true });
                        Assert.False(deviceBox.Enabled);
                        setBusy.Invoke(dlg, new object[] { false });
                        Assert.True(deviceBox.Enabled);
                    }
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
        }

        private sealed class EmptyNotesLocal : IExchangeNotesLocal
        {
            public IReadOnlyList<QuickNote> Snapshot() => Array.Empty<QuickNote>();
            public QuickNote? Find(Guid id) => null;
            public bool ApplyRemote(QuickNote note, bool restoreDeleted = false) => true;
            public bool DeleteRemote(Guid id, bool evenIfEdited) => true;
            public void AddLocal(QuickNote note) { }
        }
    }
}
