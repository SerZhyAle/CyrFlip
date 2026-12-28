using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Win32;
using Xunit;

namespace CyrFlip.Tests
{
    public sealed class TempFolderManagerTests
    {
        private sealed class FakeEnvironmentStore : ITempEnvironmentStore
        {
            public Dictionary<string, (string Value, RegistryValueKind Kind)> UserVars { get; }
                = new Dictionary<string, (string, RegistryValueKind)>(StringComparer.OrdinalIgnoreCase);

            public Dictionary<string, string> ProcessVars { get; }
                = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public string UserProfile { get; set; } = @"C:\Users\Alice";
            public int BroadcastCount { get; private set; }
            public string? FailWriteOnVariable { get; set; }

            public (string? Value, RegistryValueKind Kind) ReadUserVariable(string name)
                => UserVars.TryGetValue(name, out (string Value, RegistryValueKind Kind) entry)
                    ? (entry.Value, entry.Kind)
                    : (null, RegistryValueKind.Unknown);

            public void WriteUserVariable(string name, string value, RegistryValueKind kind)
            {
                if (string.Equals(FailWriteOnVariable, name, StringComparison.OrdinalIgnoreCase))
                    throw new UnauthorizedAccessException("Simulated registry denial.");
                UserVars[name] = (value, kind);
            }

            public void DeleteUserVariable(string name) => UserVars.Remove(name);

            public void SetProcessVariable(string name, string value) => ProcessVars[name] = value;

            public string ExpandVariables(string value)
                => value.Replace("%USERPROFILE%", UserProfile);

            public string GetUserProfilePath() => UserProfile;

            public void BroadcastEnvironmentChange() => BroadcastCount++;
        }

        private sealed class FakeFolderProbe : ITempFolderProbe
        {
            public HashSet<string> ExistingDrives { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\", @"D:\", @"T:\" };
            public Dictionary<string, DriveType> DriveTypes { get; } = new Dictionary<string, DriveType>(StringComparer.OrdinalIgnoreCase)
            {
                [@"C:\"] = DriveType.Fixed,
                [@"D:\"] = DriveType.Fixed,
                [@"T:\"] = DriveType.Ram,
            };
            public HashSet<string> ExistingDirs { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public List<string> ProbedPaths { get; } = new List<string>();
            public Exception? ProbeException { get; set; }

            public bool DriveExists(string root) => ExistingDrives.Contains(root);

            public DriveType GetDriveType(string root)
                => DriveTypes.TryGetValue(root, out DriveType dt) ? dt : DriveType.NoRootDirectory;

            public bool DirectoryExists(string path) => ExistingDirs.Contains(path);

            public void EnsureWritable(string path)
            {
                ProbedPaths.Add(path);
                if (ProbeException != null) throw ProbeException;
                ExistingDirs.Add(path);
            }
        }

        [Fact]
        public void ReadCurrent_DefaultExpandString_ReportsIsDefault()
        {
            var store = new FakeEnvironmentStore();
            store.UserVars["TEMP"] = (TempFolderManager.DefaultRawPath, RegistryValueKind.ExpandString);
            store.UserVars["TMP"] = (TempFolderManager.DefaultRawPath, RegistryValueKind.ExpandString);

            TempFolderState state = TempFolderManager.ReadCurrent(store);

            Assert.Equal(@"C:\Users\Alice\AppData\Local\Temp", state.EffectivePath);
            Assert.Equal(@"C:\Users\Alice\AppData\Local\Temp", state.DefaultExpandedPath);
            Assert.True(state.IsDefault);
            Assert.False(state.HasMismatch);
        }

        [Fact]
        public void ReadCurrent_CustomPath_ReportsNotDefault()
        {
            var store = new FakeEnvironmentStore();
            store.UserVars["TEMP"] = (@"T:\Temp", RegistryValueKind.String);
            store.UserVars["TMP"] = (@"T:\Temp", RegistryValueKind.String);

            TempFolderState state = TempFolderManager.ReadCurrent(store);

            Assert.Equal(@"T:\Temp", state.EffectivePath);
            Assert.False(state.IsDefault);
            Assert.False(state.HasMismatch);
        }

        [Fact]
        public void ReadCurrent_MismatchedTempAndTmp_ReportsMismatchAndNotDefault()
        {
            var store = new FakeEnvironmentStore();
            store.UserVars["TEMP"] = (TempFolderManager.DefaultRawPath, RegistryValueKind.ExpandString);
            store.UserVars["TMP"] = (@"T:\Temp", RegistryValueKind.String);

            TempFolderState state = TempFolderManager.ReadCurrent(store);

            Assert.Equal(@"C:\Users\Alice\AppData\Local\Temp", state.EffectivePath);
            Assert.False(state.IsDefault);
            Assert.True(state.HasMismatch);
        }

        [Fact]
        public void ReadCurrent_MissingVariables_FallsBackToDefaultPath()
        {
            var store = new FakeEnvironmentStore();

            TempFolderState state = TempFolderManager.ReadCurrent(store);

            Assert.Equal(@"C:\Users\Alice\AppData\Local\Temp", state.EffectivePath);
            Assert.False(state.IsDefault);
            Assert.False(state.HasMismatch);
        }

        [Theory]
        [InlineData("", "InvalidPath")]
        [InlineData("   ", "InvalidPath")]
        [InlineData("relative\\temp", "InvalidPath")]
        [InlineData("C:Temp", "InvalidPath")]
        [InlineData(@"%USERPROFILE%\Temp", "InvalidPath")]
        [InlineData(@"D:\Temp:stream", "InvalidPath")]
        [InlineData(@"D:\Temp\CON", "InvalidPath")]
        [InlineData(@"D:\Temp\NUL.txt", "InvalidPath")]
        [InlineData(@"D:\Temp\*bad", "InvalidPath")]
        [InlineData(@"\\server\share\Temp", "NetworkOrDevicePath")]
        [InlineData(@"\\?\D:\Temp", "NetworkOrDevicePath")]
        [InlineData(@"D:\", "DriveRootNotAllowed")]
        [InlineData(@"T:\", "DriveRootNotAllowed")]
        [InlineData(@"D:\Temp\..", "DriveRootNotAllowed")]
        public void ValidatePath_RejectsUnsafeOrInvalidPaths(string input, string expectedStatus)
        {
            var probe = new FakeFolderProbe();

            TempFolderResult result = TempFolderManager.ValidatePath(input, probe);

            Assert.False(result.Succeeded);
            Assert.Equal((TempFolderStatus)Enum.Parse(typeof(TempFolderStatus), expectedStatus), result.Status);
        }

        [Fact]
        public void ValidatePath_RejectsOverlyLongPath()
        {
            var probe = new FakeFolderProbe();
            string longPath = @"D:\" + new string('a', TempFolderManager.MaxCustomPathLength);

            TempFolderResult result = TempFolderManager.ValidatePath(longPath, probe);

            Assert.False(result.Succeeded);
            Assert.Equal(TempFolderStatus.PathTooLong, result.Status);
        }

        [Fact]
        public void ValidatePath_RejectsMissingReadOnlyAndNetworkDrives()
        {
            var probe = new FakeFolderProbe();
            probe.ExistingDrives.Add(@"E:\");
            probe.DriveTypes[@"E:\"] = DriveType.CDRom;
            probe.ExistingDrives.Add(@"Z:\");
            probe.DriveTypes[@"Z:\"] = DriveType.Network;

            Assert.Equal(TempFolderStatus.DriveNotFound, TempFolderManager.ValidatePath(@"Q:\Temp", probe).Status);
            Assert.Equal(TempFolderStatus.DriveReadOnly, TempFolderManager.ValidatePath(@"E:\Temp", probe).Status);
            Assert.Equal(TempFolderStatus.NetworkOrDevicePath, TempFolderManager.ValidatePath(@"Z:\Temp", probe).Status);
        }

        [Fact]
        public void ValidatePath_AcceptsFixedAndRamDrivesAndNormalizesTrailingSeparator()
        {
            var probe = new FakeFolderProbe();

            TempFolderResult fixedDrive = TempFolderManager.ValidatePath(@"D:\FastTemp\", probe);
            TempFolderResult ramDrive = TempFolderManager.ValidatePath(@"T:\Temp\", probe);

            Assert.True(fixedDrive.Succeeded);
            Assert.Equal(@"D:\FastTemp", fixedDrive.Path);
            Assert.True(ramDrive.Succeeded);
            Assert.Equal(@"T:\Temp", ramDrive.Path);
        }

        [Fact]
        public void SetFolder_ValidCustomPath_ProbesWritesBothUpdatesProcessAndBroadcasts()
        {
            var store = new FakeEnvironmentStore();
            store.UserVars["TEMP"] = (TempFolderManager.DefaultRawPath, RegistryValueKind.ExpandString);
            store.UserVars["TMP"] = (TempFolderManager.DefaultRawPath, RegistryValueKind.ExpandString);
            var probe = new FakeFolderProbe();
            var logs = new List<string>();

            TempFolderResult result = TempFolderManager.SetFolder(@"T:\Temp\", store, probe, logs.Add);

            Assert.Equal(TempFolderStatus.Changed, result.Status);
            Assert.Equal(@"T:\Temp", result.Path);
            Assert.Single(probe.ProbedPaths, @"T:\Temp");
            Assert.Equal((@"T:\Temp", RegistryValueKind.String), store.UserVars["TEMP"]);
            Assert.Equal((@"T:\Temp", RegistryValueKind.String), store.UserVars["TMP"]);
            Assert.Equal(@"T:\Temp", store.ProcessVars["TEMP"]);
            Assert.Equal(@"T:\Temp", store.ProcessVars["TMP"]);
            Assert.Equal(1, store.BroadcastCount);
            Assert.Contains(logs, l => l.Contains("changed ok"));
        }

        [Fact]
        public void SetFolder_ProbeFails_LeavesRegistryUntouched()
        {
            var store = new FakeEnvironmentStore();
            store.UserVars["TEMP"] = (TempFolderManager.DefaultRawPath, RegistryValueKind.ExpandString);
            store.UserVars["TMP"] = (TempFolderManager.DefaultRawPath, RegistryValueKind.ExpandString);
            var probe = new FakeFolderProbe { ProbeException = new UnauthorizedAccessException("Read-only.") };

            TempFolderResult result = TempFolderManager.SetFolder(@"D:\LockedTemp", store, probe, _ => { });

            Assert.Equal(TempFolderStatus.NotWritable, result.Status);
            Assert.Equal(TempFolderManager.DefaultRawPath, store.UserVars["TEMP"].Value);
            Assert.Equal(TempFolderManager.DefaultRawPath, store.UserVars["TMP"].Value);
            Assert.Equal(0, store.BroadcastCount);
            Assert.Empty(store.ProcessVars);
        }

        [Fact]
        public void SetFolder_TmpWriteFails_RollsBackTempToOriginalValueAndKind()
        {
            var store = new FakeEnvironmentStore { FailWriteOnVariable = "TMP" };
            store.UserVars["TEMP"] = (TempFolderManager.DefaultRawPath, RegistryValueKind.ExpandString);
            store.UserVars["TMP"] = (TempFolderManager.DefaultRawPath, RegistryValueKind.ExpandString);
            var probe = new FakeFolderProbe();

            TempFolderResult result = TempFolderManager.SetFolder(@"T:\Temp", store, probe, _ => { });

            Assert.Equal(TempFolderStatus.RegistryFailed, result.Status);
            Assert.Equal((TempFolderManager.DefaultRawPath, RegistryValueKind.ExpandString), store.UserVars["TEMP"]);
            Assert.Equal((TempFolderManager.DefaultRawPath, RegistryValueKind.ExpandString), store.UserVars["TMP"]);
            Assert.Equal(0, store.BroadcastCount);
        }

        [Fact]
        public void SetFolder_AlreadySetAndExisting_ReturnsUnchangedWithoutBroadcast()
        {
            var store = new FakeEnvironmentStore();
            store.UserVars["TEMP"] = (@"T:\Temp", RegistryValueKind.String);
            store.UserVars["TMP"] = (@"T:\Temp", RegistryValueKind.String);
            var probe = new FakeFolderProbe();
            probe.ExistingDirs.Add(@"T:\Temp");

            TempFolderResult result = TempFolderManager.SetFolder(@"T:\Temp\", store, probe, _ => { });

            Assert.Equal(TempFolderStatus.Unchanged, result.Status);
            Assert.Equal(0, store.BroadcastCount);
            Assert.Empty(probe.ProbedPaths);
        }

        [Fact]
        public void SetFolder_ChoosingDefaultPath_PreservesExpandStringDefault()
        {
            var store = new FakeEnvironmentStore();
            store.UserVars["TEMP"] = (@"T:\Temp", RegistryValueKind.String);
            store.UserVars["TMP"] = (@"T:\Temp", RegistryValueKind.String);
            var probe = new FakeFolderProbe();

            TempFolderResult result = TempFolderManager.SetFolder(@"C:\Users\Alice\AppData\Local\Temp", store, probe, _ => { });

            Assert.Equal(TempFolderStatus.Reset, result.Status);
            Assert.Equal((TempFolderManager.DefaultRawPath, RegistryValueKind.ExpandString), store.UserVars["TEMP"]);
            Assert.Equal((TempFolderManager.DefaultRawPath, RegistryValueKind.ExpandString), store.UserVars["TMP"]);
            Assert.Equal(@"C:\Users\Alice\AppData\Local\Temp", store.ProcessVars["TEMP"]);
            Assert.Equal(@"C:\Users\Alice\AppData\Local\Temp", store.ProcessVars["TMP"]);
            Assert.Equal(1, store.BroadcastCount);
        }

        [Fact]
        public void ResetToDefault_RestoresExpandStringAndBroadcasts()
        {
            var store = new FakeEnvironmentStore();
            store.UserVars["TEMP"] = (@"T:\Temp", RegistryValueKind.String);
            store.UserVars["TMP"] = (@"T:\Temp", RegistryValueKind.String);
            var probe = new FakeFolderProbe();

            TempFolderResult result = TempFolderManager.ResetToDefault(store, probe, _ => { });

            Assert.Equal(TempFolderStatus.Reset, result.Status);
            Assert.Equal(@"C:\Users\Alice\AppData\Local\Temp", result.Path);
            Assert.Equal((TempFolderManager.DefaultRawPath, RegistryValueKind.ExpandString), store.UserVars["TEMP"]);
            Assert.Equal((TempFolderManager.DefaultRawPath, RegistryValueKind.ExpandString), store.UserVars["TMP"]);
            Assert.Equal(1, store.BroadcastCount);
        }

        [Fact]
        public void ResetToDefault_ProbeFails_LeavesRegistryUntouched()
        {
            var store = new FakeEnvironmentStore();
            store.UserVars["TEMP"] = (@"T:\Temp", RegistryValueKind.String);
            store.UserVars["TMP"] = (@"T:\Temp", RegistryValueKind.String);
            var probe = new FakeFolderProbe { ProbeException = new IOException("Disk full.") };

            TempFolderResult result = TempFolderManager.ResetToDefault(store, probe, _ => { });

            Assert.Equal(TempFolderStatus.NotWritable, result.Status);
            Assert.Equal(@"T:\Temp", store.UserVars["TEMP"].Value);
            Assert.Equal(0, store.BroadcastCount);
        }

        [Fact]
        public async Task SetFolderAsync_And_ResetToDefaultAsync_ReturnExpectedResults()
        {
            var store = new FakeEnvironmentStore();
            var probe = new FakeFolderProbe();

            TempFolderResult setResult = await TempFolderManager.SetFolderAsync(@"D:\WorkTemp", store, probe, _ => { });
            Assert.Equal(TempFolderStatus.Changed, setResult.Status);
            Assert.Equal(@"D:\WorkTemp", setResult.Path);

            TempFolderResult resetResult = await TempFolderManager.ResetToDefaultAsync(store, probe, _ => { });
            Assert.Equal(TempFolderStatus.Reset, resetResult.Status);
            Assert.Equal(TempFolderManager.DefaultRawPath, store.UserVars["TEMP"].Value);
            Assert.Equal(2, store.BroadcastCount);
        }

        [Fact]
        public void ErrorKey_EveryErrorStatusIsRegisteredInAll13Languages()
        {
            TempFolderStatus[] errors =
            {
                TempFolderStatus.InvalidPath,
                TempFolderStatus.NetworkOrDevicePath,
                TempFolderStatus.DriveRootNotAllowed,
                TempFolderStatus.PathTooLong,
                TempFolderStatus.DriveNotFound,
                TempFolderStatus.DriveReadOnly,
                TempFolderStatus.NotWritable,
                TempFolderStatus.RegistryFailed,
            };

            foreach (TempFolderStatus status in errors)
            {
                string key = TempFolderManager.ErrorKey(status);
                Assert.False(string.IsNullOrWhiteSpace(key));
                foreach (string lang in Localization.Names)
                {
                    string translated = Localization.Translate(lang, key);
                    Assert.False(string.IsNullOrWhiteSpace(translated), $"Missing translation for {status} in {lang}");
                    if (!string.Equals(lang, "English", StringComparison.Ordinal))
                        Assert.NotEqual(key, translated);
                }
            }
        }
    }
}
