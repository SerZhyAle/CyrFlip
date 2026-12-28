using System;
using System.Collections.Generic;
using System.IO;
using CyrFlip.Modern.Host;
using Microsoft.Win32;
using Sza.FileEngineKit;
using Xunit;

namespace CyrFlip.Modern.Tests
{
    /// <summary>CYRFLP-0255: SIBLING-INVOCATION rule 2 over a fake registry, a fake PATH and fake files.</summary>
    public sealed class FileDoFinderTests
    {
        private const string Carried = @"C:\CyrFlip\filedo\filedo.exe";
        private const string Recorded = @"C:\Recorded\filedo.exe";
        private const string Applications = @"C:\Applications\filedo.exe";
        private const string OnPath = @"C:\OnPath\filedo.exe";
        private const string Links = @"C:\WinGet\Links\filedo.exe";

        private readonly FakeUserRegistry _user = new FakeUserRegistry();
        private readonly FakeUserRegistry _machine = new FakeUserRegistry();
        private readonly HashSet<string> _files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _versions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _path = new List<string> { @"C:\OnPath", @"C:\WinGet\Links", "." };
        private readonly List<string> _probed = new List<string>();
        private int _reads;
        private string? _carried;

        private sealed class FakeRecordStore : ISiblingRecordStore
        {
            private readonly FakeUserRegistry _user;
            private readonly Action _onRead;

            public FakeRecordStore(FakeUserRegistry user, Action onRead)
            {
                _user = user;
                _onRead = onRead;
            }

            public FileEngineInstallRecord? Read(string productId)
            {
                _onRead();
                using var key = _user.OpenSubKey(WindowsSiblingRecordStore.RecordRoot + @"\" + productId);
                if (key == null) return null;
                return new FileEngineInstallRecord
                {
                    ProductId = productId,
                    Exe = key.GetValue("Exe") as string ?? "",
                    Channel = key.GetValue("Channel") as string ?? "",
                    Version = key.GetValue("Version") as string ?? "",
                    ManifestVersion = key.GetValue("ManifestVersion") as string ?? "",
                };
            }

            public void Write(string productId, FileEngineInstallRecord record) => throw new NotSupportedException();
        }

        private FileDoFinder Finder() => new FileDoFinder(
            () => { _reads++; return _user; },
            () => { _reads++; return _machine; },
            () => _path,
            _files.Contains,
            _ => DateTime.UnixEpoch,
            exe => { _probed.Add(exe); return _versions.TryGetValue(exe, out string? v) ? v : null; },
            () => _carried,
            new FakeRecordStore(_user, () => _reads++));

        private void Record(string exe)
        {
            using var key = _user.CreateSubKey(FileDoFinder.RecordKeyPath);
            key.SetValue("Exe", exe, RegistryValueKind.String);
        }

        private void RegisterApplication(FakeUserRegistry root, string exe)
        {
            using var key = root.CreateSubKey(FileDoFinder.ApplicationsKeyPath);
            key.SetValue("", "\"" + exe + "\" \"%1\"", RegistryValueKind.String);
        }

        private static string[] Folders(params string[] exes) => Array.ConvertAll(exes, e => Path.GetDirectoryName(e)!);

        [Fact]
        public void TheOrderIsRecordThenApplicationsThenPath()
        {
            _files.UnionWith(new[] { Recorded, Applications, OnPath, Links });
            Record(Recorded);
            RegisterApplication(_machine, Applications);

            Assert.Equal(Folders(Recorded, Applications, OnPath, Links), Finder().SearchPlaces());
            Assert.Equal(Recorded, Finder().Find());
        }

        [Fact]
        public void AStaleRecordFallsThrough()
        {
            _files.UnionWith(new[] { Applications, OnPath });
            Record(Recorded);
            RegisterApplication(_user, Applications);

            Assert.Equal(Applications, Finder().Find());
        }

        [Fact]
        public void ARecordNamingAnotherFileDoProgramLeadsToTheCommandLineBesideIt()
        {
            _files.UnionWith(new[] { @"C:\Recorded\filedo_win.exe", Recorded, OnPath });
            Record(@"C:\Recorded\filedo_win.exe");

            Assert.Equal(Recorded, Finder().Find());
        }

        [Fact]
        public void TheHighestCliVersionWinsAndIsProbedOnce()
        {
            _files.UnionWith(new[] { Recorded, OnPath, Links });
            Record(Recorded);
            _versions[Recorded] = "1.1";
            _versions[OnPath] = "1.10";
            _versions[Links] = "1.2";
            FileDoFinder finder = Finder();

            Assert.Equal(Folders(OnPath, Recorded, Links), finder.SearchPlaces());
            Assert.Equal(OnPath, finder.Find());
            Assert.Equal(3, _probed.Count);
        }

        [Fact]
        public void OneCopyIsTakenWithoutStartingIt()
        {
            _files.Add(Links);

            Assert.Equal(Links, Finder().Find());
            Assert.Empty(_probed);
        }

        [Fact]
        public void NothingInstalledStartsNothing()
        {
            Record(Recorded);
            FileDoFinder finder = Finder();

            Assert.False(finder.Installed);
            Assert.Equal("", finder.Find());
            Assert.Empty(finder.SearchPlaces());
            Assert.Empty(_probed);
        }

        [Fact]
        public void WithTheSwitchOffTheHostNeverLooksForFileDo()
        {
            _files.UnionWith(new[] { Recorded, OnPath });
            bool enabled = false;
            var host = new CyrFlipScheduledHost(() => enabled, () => "en", _ => { }, _ => { }, Finder());

            Assert.Empty(host.FileDoSearchPlaces());
            Assert.Equal(0, _reads);
            Assert.Empty(_probed);

            enabled = true;
            Assert.Equal(Folders(OnPath), host.FileDoSearchPlaces());
        }

        [Fact]
        public void TheCarriedCopyAloneIsTakenWithoutStartingIt()
        {
            _files.UnionWith(new[] { Carried, Path.Combine(@"C:\CyrFlip\filedo", FileDoFinder.CarriedMarkerName) });
            _carried = Carried;

            FileDoFinder finder = Finder();
            Assert.True(finder.Installed);
            Assert.Equal(Carried, finder.Find());
            Assert.Empty(_probed);
        }

        /// <summary>WINDOWS-FILE-ENGINE rule 4: an installed copy at least as new as the carried one is preferred.</summary>
        [Theory]
        [InlineData("1.2", "1.2", true)]
        [InlineData("1.3", "1.2", true)]
        [InlineData("1.1", "1.2", false)]
        [InlineData(null, "1.2", false)]
        [InlineData("1.2", null, true)]
        public void TheCarriedCopyYieldsToAnInstalledOneThatIsAsNew(string? installed, string? carried, bool installedFirst)
        {
            _files.UnionWith(new[] { Carried, Path.Combine(@"C:\CyrFlip\filedo", FileDoFinder.CarriedMarkerName), Recorded });
            Record(Recorded);
            _carried = Carried;
            if (installed != null) _versions[Recorded] = installed;
            if (carried != null) _versions[Carried] = carried;

            Assert.Equal(installedFirst ? Folders(Recorded, Carried) : Folders(Carried, Recorded), Finder().SearchPlaces());
        }

        [Fact]
        public void ExternalCopiesWithCarriedMarkerArePrivateAndSkipped()
        {
            // SIBLING-INVOCATION 0.3 rule 7: another product's private carried copy is never reported as installed.
            _files.UnionWith(new[]
            {
                Recorded, Path.Combine(@"C:\Recorded", FileDoFinder.CarriedMarkerName),
                Applications, Path.Combine(@"C:\Applications", FileDoFinder.CarriedMarkerName),
                OnPath, Path.Combine(@"C:\OnPath", FileDoFinder.CarriedMarkerName),
            });
            Record(Recorded);
            RegisterApplication(_user, Applications);

            FileDoFinder finder = Finder();
            Assert.False(finder.Installed);
            Assert.Equal("", finder.Find());
            Assert.Empty(finder.SearchPlaces());
            Assert.Empty(_probed);
        }

        [Fact]
        public void RecordKeyPathMatchesSharedSiblingStore()
        {
            Assert.Equal(@"Software\SZA\Programs\SerZhyAle.FileDO", FileDoFinder.RecordKeyPath);
        }
    }
}
