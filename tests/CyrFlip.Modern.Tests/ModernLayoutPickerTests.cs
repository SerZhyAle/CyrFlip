using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CyrFlip.Modern.Host;
using CyrFlip.Modern.Ui;
using Sza.UiKit.Controls;
using Sza.UiKit.Dialogs;
using Sza.UiKit.Model;
using Xunit;

namespace CyrFlip.Modern.Tests
{
    /// <summary>
    /// Regression tests for CYRFLP-0319: opening the "Add layout..." picker (and the sibling
    /// settings search picker) with hundreds of candidates must settle promptly without entering an
    /// infinite measure/arrange loop, must virtualize rows, and must keep memory bounded.
    /// Built and laid out off screen; no window is shown on the desktop.
    /// </summary>
    public class ModernLayoutPickerTests
    {
        private const BindingFlags Hidden =
            BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        private static InputLayouts.Available[] SampleLayouts(int count)
            => Enumerable.Range(0, count)
                .Select(i => new InputLayouts.Available
                {
                    Klid = $"{0x00000400 + i:X8}",
                    LangId = (ushort)(0x0400 + (i % 30)),
                    DisplayName = $"Layout {i:D3}",
                    LanguageName = $"Language {i % 30:D2}",
                })
                .ToArray();

        [Fact]
        public void LayoutPickerWith250CandidatesSettlesAndVirtualizes() => OnSta(() =>
        {
            InputLayouts.Available[] all = SampleLayouts(250);
            var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { all[0].Klid, all[1].Klid };

            CyrFlipKitHost host = KitBootstrap.Ensure(language: "English");
            PickerDialog spec = LayoutPickerDialogSpec.Build("English", all, installed);
            Window dialog = BuildDialog(spec, host);

            Open(dialog);
            var root = (FrameworkElement)dialog.Content;
            int layoutUpdates = 0;
            root.LayoutUpdated += (_, _) => layoutUpdates++;

            var sw = Stopwatch.StartNew();
            Layout(root, dialog.Width);
            PumpDispatcher(TimeSpan.FromMilliseconds(300));
            Layout(root, dialog.Width);
            PumpDispatcher(TimeSpan.FromMilliseconds(300));
            sw.Stop();

            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3),
                $"Layout picker took {sw.Elapsed.TotalMilliseconds:F0} ms (layoutUpdates={layoutUpdates})");
            Assert.True(layoutUpdates < 30,
                $"Expected bounded layout passes, observed {layoutUpdates} (possible arrange/measure loop)");

            KitList list = FindKitList(dialog);
            int realized = (int)typeof(KitList).GetMethod("RealizedRowCount", Hidden)!.Invoke(list, null)!;
            Assert.InRange(realized, 1, 60);
        });

        // The guard can fail: the kit's picker virtualizes because it caps the list's height. With the cap
        // lifted and the body still scrolling, the same count sees every candidate row realized.
        [Fact]
        public void UnboundedPickerRealizesEveryRow_ProvingGuardCanFail() => OnSta(() =>
        {
            InputLayouts.Available[] all = SampleLayouts(120);
            var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            CyrFlipKitHost host = KitBootstrap.Ensure(language: "English");
            PickerDialog spec = LayoutPickerDialogSpec.Build("English", all, installed);
            Window dialog = BuildDialog(spec, host);

            var root = (FrameworkElement)dialog.Content;
            FindKitList(dialog).MaxHeight = double.PositiveInfinity;
            Layout(root, dialog.Width);
            PumpDispatcher(TimeSpan.FromMilliseconds(150));

            KitList list = FindKitList(dialog);
            int realized = (int)typeof(KitList).GetMethod("RealizedRowCount", Hidden)!.Invoke(list, null)!;
            Assert.Equal(all.Length, realized);
        });

        [Fact]
        public void SettingsSearchPickerWith250EntriesSettlesAndVirtualizes() => OnSta(() =>
        {
            SettingsSearchEntry[] entries = Enumerable.Range(0, 250)
                .Select(i => new SettingsSearchEntry
                {
                    Id = $"row-{i:D3}",
                    Caption = $"Setting {i:D3}",
                    Context = $"Page {i % 15}",
                    Texts = $"Setting {i:D3} Page {i % 15} description",
                })
                .ToArray();

            CyrFlipKitHost host = KitBootstrap.Ensure(language: "English");
            PickerDialog spec = SettingsSearchDialogSpec.Build("English", entries);
            Window dialog = BuildDialog(spec, host);

            Open(dialog);

            var root = (FrameworkElement)dialog.Content;
            int layoutUpdates = 0;
            root.LayoutUpdated += (_, _) => layoutUpdates++;

            Layout(root, dialog.Width);
            PumpDispatcher(TimeSpan.FromMilliseconds(300));
            root.UpdateLayout();
            PumpDispatcher(TimeSpan.FromMilliseconds(300));

            Assert.True(layoutUpdates < 30,
                $"Expected bounded layout passes, observed {layoutUpdates}");

            KitList list = FindKitList(dialog);
            int realized = (int)typeof(KitList).GetMethod("RealizedRowCount", Hidden)!.Invoke(list, null)!;
            Assert.InRange(realized, 1, 60);
        });

        private static Window BuildDialog(DialogSpec spec, CyrFlipKitHost host)
        {
            MethodInfo build = typeof(KitDialogs).GetMethod("Build", Hidden)!;
            return (Window)build.Invoke(null, new object[] { spec, host })!;
        }

        // What the shown dialog does first: the picker's view takes the body over from the outer scroll.
        private static void Open(Window dialog)
            => dialog.GetType().GetMethod("TriggerOpenedForTest", Hidden)!.Invoke(dialog, null);

        private static void Layout(FrameworkElement root, double width)
        {
            root.Measure(new Size(width, double.PositiveInfinity));
            root.Arrange(new Rect(0, 0, width, root.DesiredSize.Height));
            root.UpdateLayout();
        }

        private static KitList FindKitList(DependencyObject root)
        {
            KitList? found = FindDescendant<KitList>(root);
            Assert.NotNull(found);
            return found!;
        }

        private static T? FindDescendant<T>(DependencyObject node) where T : DependencyObject
        {
            if (node is T match) return match;
            foreach (object child in LogicalTreeHelper.GetChildren(node))
            {
                if (child is DependencyObject next && FindDescendant<T>(next) is T found)
                    return found;
            }
            if (node is System.Windows.Media.Visual visual)
            {
                int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(visual);
                for (int i = 0; i < count; i++)
                {
                    if (FindDescendant<T>(System.Windows.Media.VisualTreeHelper.GetChild(visual, i)) is T found)
                        return found;
                }
            }
            return null;
        }

        private static void PumpDispatcher(TimeSpan budget)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = budget,
            };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                frame.Continue = false;
            };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }

        private static void OnSta(Action check)
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
                    check();
                }
                catch (Exception e) { failure = e; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            bool finished = thread.Join(TimeSpan.FromSeconds(15));
            Assert.True(finished, "STA test thread hung (exceeded 15 s timeout)");
            Assert.Null(failure);
        }
    }
}
