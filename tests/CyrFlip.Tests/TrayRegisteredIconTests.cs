using System;
using System.Collections.Generic;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>CYRFLP-0332: icons Windows registers are merged with what UI Automation could see.</summary>
    public class TrayRegisteredIconTests
    {
        private static RegisteredTrayIcon Registered(bool promoted = false)
            => new RegisteredTrayIcon("CyrFlip", "CyrFlip", 42, promoted, 100, 200, 140, 240);

        [Fact]
        public void ClosedFlyoutIconIsAddedAsHiddenWithoutBounds()
        {
            var icons = new List<TrayIconInfo>();
            DesktopTrayProbe.MergeRegistered(icons, new[] { Registered() });

            TrayIconInfo icon = Assert.Single(icons);
            Assert.True(icon.Hidden);
            Assert.False(icon.HasBounds);
            Assert.Equal(42u, icon.Pid);
            Assert.Equal("CyrFlip", icon.Program);
        }

        [Fact]
        public void OpenFlyoutEntryKeepsItsBoundsAndGainsTheProcess()
        {
            var icons = new List<TrayIconInfo> { new TrayIconInfo("CyrFlip - RU", "", 0, true, 100, 200, 40, 40) };
            DesktopTrayProbe.MergeRegistered(icons, new[] { Registered() });

            TrayIconInfo icon = Assert.Single(icons);
            Assert.Equal("CyrFlip - RU", icon.Tooltip);
            Assert.Equal("CyrFlip", icon.Program);
            Assert.True(icon.HasBounds);
        }

        [Fact]
        public void DuplicateRegisteredRowForSameLiveBoundsIsNotAddedAsHidden()
        {
            var icons = new List<TrayIconInfo> { new TrayIconInfo("CyrFlip - RU", "", 0, true, 100, 200, 40, 40) };
            DesktopTrayProbe.MergeRegistered(icons, new[] { Registered(), Registered() });

            TrayIconInfo icon = Assert.Single(icons);
            Assert.Equal(42u, icon.Pid);
            Assert.True(icon.HasBounds);
        }

        [Fact]
        public void PromotedIconIsNeverAddedAsHidden()
        {
            var icons = new List<TrayIconInfo>();
            DesktopTrayProbe.MergeRegistered(icons, new[] { Registered(promoted: true) });

            Assert.Empty(icons);
        }

        [Fact]
        public void StalePathsOfTheSameExeAreNotReportedAgain()
        {
            var rows = new[]
            {
                new TrayRegistryRow(@"C:\old\CyrFlip.exe", 1, Guid.Empty, false, "CyrFlip"),
                new TrayRegistryRow(@"C:\now\CyrFlip.exe", 1, Guid.Empty, false, "CyrFlip - RU"),
                new TrayRegistryRow(@"C:\older\CyrFlip.exe", 1, Guid.Empty, false, "CyrFlip"),
            };

            List<RegisteredTrayIcon> icons = DesktopTrayProbe.MatchRegisteredRows(rows,
                _ => new[] { new KeyValuePair<uint, string?>(42, @"c:\NOW\CyrFlip.exe") }, _ => null, Live);

            Assert.Equal("CyrFlip - RU", Assert.Single(icons).Tooltip);
        }

        [Fact]
        public void KnownFolderPrefixIsExpandedBeforeComparing()
        {
            string path = DesktopTrayProbe.ResolveRowPath(@"{6D809377-6AF0-444B-8957-A3773F02200E}\App\a.exe",
                _ => @"C:\Program Files");

            Assert.Equal(@"C:\Program Files\App\a.exe", path);
        }

        private static bool Live(uint pid, uint uid, Guid guid, out WindowInterop.RECT rect)
        {
            rect = default;
            return true;
        }
    }
}
