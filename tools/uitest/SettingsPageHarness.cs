using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CyrFlip.Modern.Host;
using CyrFlip.Modern.Ui;
using Sza.UiKit.Model;
using Sza.UiKit.Shell;

namespace CyrFlip
{
    /// <summary>
    /// Draws the 64-bit settings pages off screen for <c>Render-SettingsPages.ps1</c> (CYRFLP-0182). The settings are made up
    /// here and live in memory; only the Windows layouts and their shortcuts are read from this computer.
    /// </summary>
    public static class SettingsPageHarness
    {
        public static void Run(string output, string language, bool dark, int width, int height, string[] pages, bool showList)
        {
            ThemeManager.Initialize(dark ? CyrFlip.ThemeMode.Dark : CyrFlip.ThemeMode.Light);
            AppConfig config = DemoConfig(language);
            var tiles = config.TrafficLightTargets.Select((target, i) => new TrafficLightTile
            {
                Target = target,
                CheckedAtUtc = DateTime.UtcNow,
                State = new[] { TrafficState.Ok, TrafficState.Degraded, TrafficState.Down }[i % 3],
            }).ToList();
            var session = new SettingsShellSession(config, _ => { }, null, null,
                (area, _) => area == SettingsAreas.TrafficLightSnapshot ? tiles : null);
            CyrFlipKitHost host = KitBootstrap.Ensure(config, language);
            WindowSpec spec = SettingsShell.Spec(session);

            foreach (string page in pages.Length > 0 ? pages : SettingsShell.Pages.Select(p => p.Id).ToArray())
            {
                var window = new KitWindow(spec, host)
                {
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -30000,
                    Top = -30000,
                };
                try
                {
                    window.Show();
                    window.Width = width; // the kit places the window itself, so its size is set after it is shown
                    window.Height = height;
                    window.Navigate(page, null!);
                    KitBootstrap.NotifyThemeChanged();
                    Settle(window);
                    if (showList && LastRow(window) is { } row)
                    {
                        row.BringIntoView();
                        Settle(window);
                    }
                    Save(window, Path.Combine(output, page + ".png"));
                    Console.WriteLine(page);
                }
                finally { window.Close(); }
            }
        }

        private static AppConfig DemoConfig(string language)
        {
            var config = new AppConfig { UiLanguage = language, EnableTranslate = true, EnableTrafficLight = true };
            config.LayoutConversionProfiles.Clear();
            config.LayoutConversionProfiles.Add(new LayoutConversionProfile { SourceKlid = "00000409", TargetKlid = "00000419", Hotkey = "Ctrl+Shift+F12", Enabled = true });
            // Off, with a layout most computers do not have, on the chord of the case fix: the clash is part of the picture.
            config.LayoutConversionProfiles.Add(new LayoutConversionProfile { SourceKlid = "00000409", TargetKlid = "00000422", Hotkey = config.CaseHotkey, Enabled = false });
            config.TranslateProfiles.Clear();
            config.TranslateProfiles.Add(new TranslationProfile { TargetLang = "en", Hotkey = "Ctrl+Alt+E", Enabled = true });
            config.TranslateProfiles.Add(new TranslationProfile { TargetLang = "uk", Hotkey = "", Enabled = false });
            config.TrafficLightTargets.Clear();
            config.TrafficLightTargets.Add(new TrafficLightTarget { Kind = "http", Address = "https://example.com", Label = "example.com", Enabled = true });
            config.TrafficLightTargets.Add(new TrafficLightTarget { Kind = "ping", Address = "192.0.2.1", Enabled = true });
            config.TrafficLightTargets.Add(new TrafficLightTarget { Kind = "tcp", Address = "nas.example:445", Label = "NAS", Enabled = true });
            config.TrafficLightTargets.Add(new TrafficLightTarget { Kind = "ping", Address = "192.0.2.2", Enabled = false });
            return config;
        }

        private static ValueRowView? LastRow(DependencyObject root)
        {
            ValueRowView? last = null;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                last = child as ValueRowView ?? LastRow(child) ?? last;
            }
            return last;
        }

        private static void Settle(Window window)
        {
            KitBootstrap.FlushRender();
            window.UpdateLayout();
        }

        private static void Save(Window window, string path)
        {
            var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(window);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using FileStream file = File.Create(path);
            encoder.Save(file);
        }
    }
}
