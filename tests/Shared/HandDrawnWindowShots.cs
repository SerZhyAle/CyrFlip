using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
#if NETFRAMEWORK
using UiSweepFactAttribute = CyrFlip.Tests.UiSweepFactAttribute;
#else
using UiSweepFactAttribute = CyrFlip.Modern.Tests.UiSweepFactAttribute;
#endif

namespace CyrFlip.Tests.Shared
{
    /// <summary>What <c>tools/uitest/Compare-HandDrawnWindows.ps1</c> runs; a plain test run draws nothing.</summary>
    public class HandDrawnWindowShotsEntry
    {
        [UiSweepFact]
        public void SaveFromEnvironment()
        {
            string? folder = Environment.GetEnvironmentVariable(HandDrawnWindowShots.FolderVariable);
            if (string.IsNullOrEmpty(folder)) return;
            string language = Environment.GetEnvironmentVariable("CYRFLIP_SHOTS_LANGUAGE") ?? "";
            Exception? error = null;
            var thread = new Thread(() =>
            {
                IRuntimeRegistryKey? previous = RuntimeRegistry.UserOverride.Value;
#if NETFRAMEWORK
                RuntimeRegistry.UserOverride.Value = new RuntimeDataSafetyTests.FakeRegistry();
#else
                RuntimeRegistry.UserOverride.Value = new CyrFlip.Modern.Tests.FakeUserRegistry();
#endif
                try
                {
                    HandDrawnWindowShots.Start();
                    HandDrawnWindowShots.Save(folder!, language.Length == 0 ? "English" : language);
                }
                catch (Exception ex) { error = ex; }
                finally { RuntimeRegistry.UserOverride.Value = previous; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (error != null) throw new AggregateException(error);
        }
    }

    /// <summary>
    /// Off-screen pictures of the hand-drawn windows (CYRFLP-0181), from one fixed set of data. The file is compiled into
    /// both test projects, so the 64-bit and the x86 edition are drawn from the same code path here, and
    /// <c>tools/uitest/Compare-HandDrawnWindows.ps1</c> compares the two folders pixel by pixel. Nothing is shown on the
    /// desktop, and no registry value, clipboard or user file is read.
    /// </summary>
    internal static class HandDrawnWindowShots
    {
        internal const string FolderVariable = "CYRFLIP_SHOTS_DIR";

        private static readonly DateTime Noon = new DateTime(2026, 1, 2, 12, 0, 0, DateTimeKind.Utc);

        private sealed class PlainCipher : IQuickNotesCipher
        {
            public string Protect(string plain) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(plain));
            public string? Unprotect(string cipher)
            {
                try { return System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(cipher)); } catch { return null; }
            }
        }

        /// <summary>
        /// Set to 1, the process is per-monitor aware like the product, and every window is also created on and moved to the
        /// nearest place of each monitor, fully transparent: a picture per monitor scale, named by its DPI.
        /// </summary>
        internal const string MonitorsVariable = "CYRFLIP_SHOTS_MONITORS";

        private static bool EveryMonitor => Environment.GetEnvironmentVariable(MonitorsVariable) == "1";

        [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(IntPtr context);
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int cx, int cy, uint flags);

        /// <summary>What <c>Program.Main</c> does before the first window.</summary>
        internal static void Start()
        {
            if (EveryMonitor && !SetProcessDpiAwarenessContext(new IntPtr(-4)))
                throw new InvalidOperationException("The test host is already bound to a DPI awareness: " + Marshal.GetLastWin32Error());
            Application.EnableVisualStyles();
            try { Application.SetCompatibleTextRenderingDefault(false); } catch (InvalidOperationException) { }
#if !NETFRAMEWORK
            CyrFlip.Modern.Host.WinFormsDefaults.Apply();
#endif
        }

        /// <summary>Draws every window in both themes into <paramref name="folder"/>; the caller has isolated the registry.</summary>
        internal static void Save(string folder, string language)
        {
            Directory.CreateDirectory(folder);
            string data = Path.Combine(Path.GetTempPath(), "CyrFlipShots-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(data);
            var config = new AppConfig
            {
                UiLanguage = language, EnableClipboardHistory = true, EnableTrafficLight = true, EnableQuickNotes = true,
                EnableSymbols = true, EnableTranslate = true, QuickNotesLineNumbers = true, TrafficLightColumns = 3,
                TrafficLightWindowTransparency = 0, ClipboardHistoryWidth = 300, ClipboardHistoryHeight = 420,
            };
            var cipher = new PlainCipher();
            using var history = new ClipboardHistoryService(enabled: false, paused: false, Path.Combine(data, "history"), cipher);
            using var notes = new QuickNotesService(new QuickNotesStore(Path.Combine(data, "notes.log"), cipher));
            try
            {
                string[] copied =
                {
                    "https://github.com/SerZhyAle/CyrFlip", "C:\\Demo\\CyrFlip.exe", "Привіт, світе",
                    "A longer copied paragraph that has to be cut at the edge of its cell, whatever the width of the strip is.",
                    "ghbdtn vbh", "192.168.1.100", "SELECT * FROM notes WHERE pinned = 1",
                };
                history.Import(copied.Select((text, i) => new ExchangeClipboardItem
                {
                    Uuid = ClipboardHistoryService.Hash(text), Text = text, CopiedAtUtc = Noon.AddMinutes(-7 * i),
                    Pinned = i == 1, SourceApp = i % 2 == 0 ? "chrome" : "Code", SourceTitle = "Demo",
                }));
                notes.AddLocal(Note("11111111-1111-1111-1111-111111111111", "Servers", "nas.local\r\nrouter 192.168.1.1\r\n\r\nbackup at 03:00", 0));
                notes.AddLocal(Note("22222222-2222-2222-2222-222222222222", null, "Buy a keyboard with a separate numeric pad", 1));
                notes.AddLocal(Note("33333333-3333-3333-3333-333333333333", "Текст", "Перший рядок\r\nДругий рядок", 2));

                foreach ((string name, Func<Form> make) in Windows(config, language, history, notes))
                    if (EveryMonitor) DrawOnMonitors(make, folder, name);
                    else using (Form form = make()) Draw(form, folder, name);
            }
            finally
            {
                try { Directory.Delete(data, recursive: true); } catch { }
            }
        }

        private static QuickNote Note(string id, string? title, string text, int age) => new QuickNote
        {
            Id = new Guid(id), Title = title, RawText = text, CreatedAtUtc = Noon.AddHours(-age), UpdatedAtUtc = Noon.AddHours(-age),
        };

        private static IEnumerable<(string, Func<Form>)> Windows(AppConfig config, string language,
            ClipboardHistoryService history, QuickNotesService notes)
        {
            yield return ("clipboard-history", () => new ClipboardHistoryWindow(history, config, () => { }));
            yield return ("quick-notes", () => new QuickNotesWindow(notes, config, () => { }, () => { }, (_, _) => { }));
            yield return ("symbols", () => new SymbolsWindow(config, language, (_, _) => { }));
            yield return ("translation", () => new TranslationResultWindow(config, language));
            foreach (int step in new[] { 0, 1, 2, 3 })
            {
                int size = step;
                yield return ("traffic-light-" + size, () =>
                {
                    config.TrafficLightTileSize = size;
                    var window = new TrafficLightWindow(config, Board(), language);
                    window.RefreshBoard();
                    return window;
                });
            }
            yield return ("tray-hotkeys", () =>
            {
                var popup = new TrayHotkeysPopup(language);
                popup.SetModel(TrayChordList.Build(config, null, null, "1", language), new Point(400, 400));
                return popup;
            });
            yield return ("screenshot-toolbar", () => new ScreenshotToolbar(AnnotationTool.Rectangle, AnnotationPalette.Default,
                s => Localization.Translate(language, s)));
        }

        private static TrafficLightBoardActions Board()
        {
            var tiles = new List<TrafficLightTile>
            {
                Tile("router", "Router", "", TrafficState.Ok, 3), Tile("nas", "NAS", "", TrafficState.Ok, 12),
                Tile("site", "Site", "", TrafficState.Degraded, 840), Tile("mail", "Mail server", "Office", TrafficState.Down, null),
                Tile("print", "Printer", "Office", TrafficState.Unknown, null), Tile("old", "Old host", "Office", TrafficState.Ok, 9),
            };
            tiles[5].Target.Enabled = false;
            return new TrafficLightBoardActions
            {
                Snapshot = () => tiles, UtcNow = () => Noon,
                Summary = () => new TrafficLightSummary { Total = 5, Down = 1, Degraded = 1, Unknown = 1 },
            };
        }

        private static TrafficLightTile Tile(string id, string label, string group, TrafficState state, int? latency) => new TrafficLightTile
        {
            Target = new TrafficLightTarget { Id = id, Label = label, Group = group, Kind = "ping", Address = "10.0.0.1" },
            State = state, Reason = state == TrafficState.Down ? "timeout" : "ok", LatencyMs = latency,
            CheckedAtUtc = Noon.AddSeconds(-20), LastOkAtUtc = Noon.AddSeconds(-20), StateSinceUtc = Noon.AddHours(-2),
        };

        private static void Draw(Form form, string folder, string name)
        {
            using var host = new Panel { Size = new Size(2400, 1600) };
            form.TopMost = false;
            form.ShowInTaskbar = false;
            form.StartPosition = FormStartPosition.Manual;
            form.TopLevel = false;
            host.Controls.Add(form);
            form.Location = Point.Empty;
            form.Show();
            Application.DoEvents();
            Save(form, folder, name, new[] { ("light", ThemePalette.Light), ("dark", ThemePalette.Dark) });
            form.Hide();
        }

        private static void DrawOnMonitors(Func<Form> make, string folder, string name)
        {
            foreach (Screen first in Screen.AllScreens)
            {
                using Form form = make();
                form.StartPosition = FormStartPosition.Manual;
                form.ShowInTaskbar = false;
                form.Opacity = 0;
                form.Location = new Point(first.Bounds.Left + 40, first.Bounds.Top + 40);
                form.Show();
                form.Opacity = 0;
                Application.DoEvents();
                string born = "dpi" + GetDpiForWindow(form.Handle);
                Save(form, folder, name + "-" + born, new[] { ("dark", ThemePalette.Dark) });
                foreach (Screen next in Screen.AllScreens)
                {
                    if (next.DeviceName == first.DeviceName) continue;
                    // SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE: Windows sends the real WM_DPICHANGED.
                    SetWindowPos(form.Handle, IntPtr.Zero, next.Bounds.Left + 40, next.Bounds.Top + 40, 0, 0, 0x0015);
                    Application.DoEvents();
                    Save(form, folder, name + "-" + born + "-to-dpi" + GetDpiForWindow(form.Handle), new[] { ("dark", ThemePalette.Dark) });
                    SetWindowPos(form.Handle, IntPtr.Zero, first.Bounds.Left + 40, first.Bounds.Top + 40, 0, 0, 0x0015);
                    Application.DoEvents();
                }
                form.Hide();
            }
        }

        private static void Save(Form form, string folder, string name, (string, ThemePalette)[] themes)
        {
            foreach ((string theme, ThemePalette palette) in themes)
            {
                ThemeApply.Apply(form, palette);
                (form as ThemedForm)?.RaiseThemeApplied(palette);
                form.PerformLayout();
                Application.DoEvents();
                using var image = new Bitmap(form.Width, form.Height);
                form.DrawToBitmap(image, new Rectangle(Point.Empty, form.Size));
                image.Save(Path.Combine(folder, name + "-" + theme + ".png"), ImageFormat.Png);
            }
        }
    }
}
