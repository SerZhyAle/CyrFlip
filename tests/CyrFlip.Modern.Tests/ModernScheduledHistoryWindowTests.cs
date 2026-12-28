using System;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using CyrFlip.Modern.Host;
using Sza.UiKit.Model;
using Sza.UiKit.Shell;
using Xunit;

namespace CyrFlip.Modern.Tests
{
    /// <summary>CYRFLP-0440: the scheduled operations Manager header History button opens scheduled-history via KitApp.Catalog.</summary>
    public sealed class ModernScheduledHistoryWindowTests
    {
        [Fact]
        public void WorkAreaFitClampsScheduledManagerOnPortrait150()
        {
            // CYRFLP-0498: 1080x1920 portrait at 150% DPI leaves 720 logical px width; Scheduled operations has MinWidth=900.
            var portraitWorkArea = new Rectangle(0, 0, 1080, 1848);
            var overflowBounds = new Rectangle(63, 384, 1332, 1071);

            WorkAreaFit.FitResult result = WorkAreaFit.ComputeFit(
                currentMinWidth: 900,
                currentMinHeight: 480,
                bounds: overflowBounds,
                workArea: portraitWorkArea,
                dpiScaleX: 1.5,
                dpiScaleY: 1.5);

            Assert.Equal(720, result.MinWidth);
            Assert.Equal(480, result.MinHeight);
            Assert.Equal(new Rectangle(0, 384, 1080, 1071), result.ClampedBounds);
        }

        [Fact]
        public void WorkAreaFitLeavesLandscape100Unchanged()
        {
            var landscapeWorkArea = new Rectangle(0, 0, 1920, 1040);
            var bounds = new Rectangle(120, 100, 1100, 720);

            WorkAreaFit.FitResult result = WorkAreaFit.ComputeFit(900, 480, bounds, landscapeWorkArea, 1.0, 1.0);

            Assert.Equal(900, result.MinWidth);
            Assert.Equal(480, result.MinHeight);
            Assert.Equal(bounds, result.ClampedBounds);
        }

        [Fact]
        public void WorkAreaFitClampsUiScaledMinimumOnPortrait150()
        {
            // Simulates KitWindow.ApplyScale restoring MinWidth = 900 * 1.25 = 1125 on a 1080px / 150% screen.
            var portraitWorkArea = new Rectangle(0, 0, 1080, 1848);
            var bounds = new Rectangle(0, 200, 1688, 900);

            WorkAreaFit.FitResult result = WorkAreaFit.ComputeFit(1125, 600, bounds, portraitWorkArea, 1.5, 1.5);

            Assert.Equal(720, result.MinWidth);
            Assert.Equal(600, result.MinHeight);
            Assert.Equal(new Rectangle(0, 200, 1080, 900), result.ClampedBounds);
        }

        [Fact]
        public void WorkAreaFitIgnoresDegenerateMetrics()
        {
            var bounds = new Rectangle(63, 384, 1332, 1071);

            WorkAreaFit.FitResult zeroArea = WorkAreaFit.ComputeFit(900, 480, bounds, Rectangle.Empty, 1.5, 1.5);
            Assert.Equal(900, zeroArea.MinWidth);
            Assert.Equal(480, zeroArea.MinHeight);
            Assert.Equal(bounds, zeroArea.ClampedBounds);

            WorkAreaFit.FitResult zeroDpi = WorkAreaFit.ComputeFit(900, 480, bounds, new Rectangle(0, 0, 1080, 1848), 0, 1.5);
            Assert.Equal(900, zeroDpi.MinWidth);
            Assert.Equal(480, zeroDpi.MinHeight);
            Assert.Equal(bounds, zeroDpi.ClampedBounds);
        }

        [Fact]
        public void WorkAreaFitSurvivesTheRectangleAppliedAfterDpiChanged() => ModernTestHelpers.RunOnSta(() =>
        {
            // CYRFLP-0528: WPF raises DpiChanged and only then applies the rectangle Windows suggests. The test
            // host is not per-monitor aware, so both steps are replayed here in that order. Never shown.
            var window = new Window { Left = 0, Top = 0, Width = 400, Height = 300 };
            try
            {
                WorkAreaFit.Attach(window);
                IntPtr hwnd = new WindowInteropHelper(window).EnsureHandle();
                Rectangle area = System.Windows.Forms.Screen.FromHandle(hwnd).WorkingArea;
                DpiScale dpi = VisualTreeHelper.GetDpi(window);
                var args = (RoutedEventArgs)Activator.CreateInstance(
                    typeof(System.Windows.DpiChangedEventArgs),
                    BindingFlags.Instance | BindingFlags.NonPublic,
                    null,
                    new object[] { dpi, dpi, Window.DpiChangedEvent, window },
                    null)!;

                window.RaiseEvent(args);
                Assert.True(SetWindowPos(hwnd, IntPtr.Zero, area.Left, area.Top, area.Width + 500, 300, 0x0014));
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

                Assert.True(GetWindowRect(hwnd, out NativeRect after));
                Assert.InRange(after.Right - after.Left, 1, area.Width);
            }
            finally
            {
                window.Close();
            }
        });

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left, Top, Right, Bottom;
        }

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        [Fact]
        public void CatalogRegistersScheduledHistoryAndDelegatesToLiveProvider() => ModernTestHelpers.RunOnSta(() =>
        {
            KitBootstrap.Ensure(language: "English");
            WindowSpec? entry = KitApp.Catalog?.Find(KitBootstrap.ScheduledHistoryWindowId);
            Assert.NotNull(entry);
            Assert.Equal("scheduled-history", entry!.Id);
            Assert.Equal(WindowKind.SinglePage, entry.Kind);
            Assert.False(entry.Modal);
            Assert.Equal(1000, entry.DefaultWidth);
            Assert.Equal(640, entry.DefaultHeight);
            Assert.Equal(860, entry.MinWidth);
            Assert.Equal(420, entry.MinHeight);
            Assert.Equal("ScheduledJournalBounds", entry.PlacementKey);
            Assert.Equal("ScheduledJournalContext", entry.ContextKey);
            Assert.Equal("scheduled-manager", entry.HelpSurface);
            Assert.False(entry.Searchable);
            Assert.Equal("scheduled-history", entry.FirstPage);

            try
            {
                KitBootstrap.SetScheduledJournalProvider(null);
                Assert.Equal("", entry.Title());
                Assert.Empty(entry.Tree().Sections);

                var firstTree = NavTree.Single(new PageNode("scheduled-history", "First", "source.recent"));
                var first = new WindowSpec("scheduled-history", () => "First title", () => firstTree);
                KitBootstrap.SetScheduledJournalProvider(() => first);
                Assert.Equal("First title", entry.Title());
                Assert.Same(firstTree, entry.Tree());

                // Simulate worker restart (off -> on with a new session): the catalog entry must read the new provider.
                var secondTree = NavTree.Single(new PageNode("scheduled-history", "Second", "source.recent"));
                var second = new WindowSpec("scheduled-history", () => "Second title", () => secondTree);
                KitBootstrap.SetScheduledJournalProvider(() => second);
                Assert.Equal("Second title", entry.Title());
                Assert.Same(secondTree, entry.Tree());
            }
            finally
            {
                KitBootstrap.SetScheduledJournalProvider(null);
            }
        });
    }
}
