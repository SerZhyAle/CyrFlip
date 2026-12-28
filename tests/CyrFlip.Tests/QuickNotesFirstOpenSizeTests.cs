using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using CyrFlip;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>
    /// CYRFLP-0429: a quick-notes window never sized before opens taller than its floor; a size the
    /// user chose is kept.
    /// </summary>
    [Collection(SharedGdiCollection.Name)]
    public class QuickNotesFirstOpenSizeTests
    {
        private static void WithWindow(AppConfig config, Action<QuickNotesWindow> body)
        {
            string root = Path.Combine(Path.GetTempPath(), "cyrflip-firstopen-" + Guid.NewGuid().ToString("N"));
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    Directory.CreateDirectory(root);
                    using var service = new QuickNotesService(new QuickNotesStore(Path.Combine(root, QuickNotesStore.FileName)));
                    using var window = new QuickNotesWindow(service, config, () => { }, () => { });
                    body(window);
                }
                catch (Exception ex) { failure = ex; }
                finally { try { Directory.Delete(root, true); } catch { } }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) throw new Exception("UI thread failed: " + failure, failure);
        }

        [Fact]
        public void AWindowNeverSizedOpensTallerThanItsFloor()
        {
            WithWindow(new AppConfig(), window =>
            {
                int area = Screen.FromControl(window).WorkingArea.Height;
                Assert.Equal(window.MinimumSize.Width, window.Width);
                Assert.True(window.Height <= area);
                Assert.True(window.Height > window.MinimumSize.Height || window.Height == area);
            });
        }

        [Fact]
        public void AStoredSizeIsOnlyGrownToTheFloor()
        {
            // Smaller than any floor, so the outcome does not depend on the machine's display.
            WithWindow(new AppConfig { QuickNotesWidth = 200, QuickNotesHeight = 100 },
                window => Assert.Equal(window.MinimumSize, window.Size));
        }

        [Fact]
        public void ADpiRoundTripDoesNotChangeTheSize()
        {
            WithWindow(new AppConfig(), window =>
            {
                // Measure once as a shown window does: the constructor runs before the size profile
                // reaches the buttons, and no handle is created here to measure them again.
                window.RaiseDpiChanged(144, 144);
                var before = window.Size;
                // To a monitor of a lower scale, where the floor may hold the window, and back.
                window.RaiseDpiChanging(144, 96);
                window.RaiseDpiChanged(144, 96);
                window.RaiseDpiChanging(96, 144);
                window.RaiseDpiChanged(96, 144);
                Assert.Equal(before, window.Size);
            });
        }
    }
}
