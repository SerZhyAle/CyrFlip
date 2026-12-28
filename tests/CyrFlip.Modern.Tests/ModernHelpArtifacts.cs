using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CyrFlip.Modern.Host;
using CyrFlip.Modern.Ui;
using Sza.ScheduledKit;
using Sza.UiKit.Model;
using Sza.UiKit.Shell;
using Xunit;

namespace CyrFlip.Modern.Tests
{
    public class ModernHelpCaptureEntry
    {
        [UiSweepFact]
        public void RunFromEnvironment()
        {
            if (Environment.GetEnvironmentVariable("CYRFLIP_HELP_CAPTURE") != "1")
                return;
            string repo = Environment.GetEnvironmentVariable("CYRFLIP_HELP_REPO") ?? ModernTestHelpers.RepoRoot();
            string locale = Environment.GetEnvironmentVariable("CYRFLIP_HELP_LOCALE") ?? "";
            string surface = Environment.GetEnvironmentVariable("CYRFLIP_HELP_SURFACE") ?? "";
            ModernTestHelpers.RunOnSta(() => ModernHelpArtifacts.Generate(repo, locale, surface), timeoutMs: 600000);
        }

        [Fact]
        public void DarkHelpCaptureRendersDarkPaletteAndRestoresTheme()
        {
            string tempRepo = Path.Combine(Path.GetTempPath(), "CyrFlip.HelpThemeTest", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRepo);
            try
            {
                string repo = Environment.GetEnvironmentVariable("CYRFLIP_HELP_REPO") ?? ModernTestHelpers.RepoRoot();
                File.Copy(Path.Combine(repo, "help-map.json"), Path.Combine(tempRepo, "help-map.json"));
                ModernTestHelpers.RunOnSta(() =>
                {
                    bool wasInitialized = ThemeManager.IsInitialized;
                    ThemeMode previousMode = ThemeManager.Mode;
                    ThemeKind previousKind = ThemeManager.Kind;

                    ModernHelpArtifacts.Generate(tempRepo, "en", "scheduled-operations-window");

                    Assert.Equal(wasInitialized, ThemeManager.IsInitialized);
                    Assert.Equal(previousMode, ThemeManager.Mode);
                    Assert.Equal(previousKind, ThemeManager.Kind);

                    double lightLuma = MeanOpaqueLuminance(Path.Combine(tempRepo, "site", "help", "en", "scheduled-operations-window-light.png"));
                    double darkLuma = MeanOpaqueLuminance(Path.Combine(tempRepo, "site", "help", "en", "scheduled-operations-window-dark.png"));
                    Assert.True(lightLuma > 180.0, $"Expected light help PNG mean luminance > 180, got {lightLuma:F1}.");
                    Assert.True(darkLuma < 90.0, $"Expected dark help PNG mean luminance < 90, got {darkLuma:F1}.");
                }, timeoutMs: 60000);
            }
            finally
            {
                if (Directory.Exists(tempRepo)) Directory.Delete(tempRepo, recursive: true);
            }
        }

        private static double MeanOpaqueLuminance(string pngPath)
        {
            using FileStream fs = File.OpenRead(pngPath);
            var decoder = new PngBitmapDecoder(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var bgra = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Bgra32, null, 0);
            int width = bgra.PixelWidth;
            int height = bgra.PixelHeight;
            int stride = width * 4;
            byte[] pixels = new byte[stride * height];
            bgra.CopyPixels(pixels, stride, 0);

            double sum = 0.0;
            long count = 0;
            for (int y = 0; y < height; y += 4)
            {
                int row = y * stride;
                for (int x = 0; x < width; x += 4)
                {
                    int i = row + x * 4;
                    if (pixels[i + 3] == 0) continue;
                    sum += 0.2126 * pixels[i + 2] + 0.7152 * pixels[i + 1] + 0.0722 * pixels[i];
                    count++;
                }
            }
            Assert.True(count > 0, $"No opaque pixels found in {pngPath}.");
            return sum / count;
        }
    }

    /// <summary>Operator-invoked, off-screen WPF help renderer (CYRFLP-0168).</summary>
    public static class ModernHelpArtifacts
    {
        public static void Generate(string repository, string onlyLocale, string onlySurface)
        {
            ContextHelp.Map map = ContextHelp.ReadMap(File.ReadAllText(Path.Combine(repository, "help-map.json")));
            string output = Path.Combine(repository, "site", "help");
            Directory.CreateDirectory(output);

            var titles = new Dictionary<string, Dictionary<string, string>>();
            var manifest = new List<object>();

            using IDisposable regScope = ModernTestHelpers.IsolateRegistry(out _);
            bool wasThemeInitialized = ThemeManager.IsInitialized;
            ThemeMode previousTheme = ThemeManager.Mode;

            try
            {
                // ThemeManager is inert until initialized; without this, SetMode(Dark) returns early and leaves the light palette active (CYRFLP-0523).
                if (!wasThemeInitialized)
                    ThemeManager.Initialize(ThemeMode.Light);

                string[] locales = Localization.Codes
                    .Where(c => onlyLocale.Length == 0 || onlyLocale.Split(',').Contains(c))
                    .ToArray();

                foreach (string locale in locales)
                {
                    string language = Localization.Names[Localization.IndexOf(locale)];
                    ContextHelp.ApplicationLanguage = () => language;
                    string folder = Path.Combine(output, locale);
                    Directory.CreateDirectory(folder);
                    int captureStart = manifest.Count;

                    var config = new AppConfig { UiLanguage = language };
                    var session = new SettingsShellSession(config, _ => { });
                    WindowSpec settingsSpec = SettingsShell.Spec(session);
                    CyrFlipKitHost host = KitBootstrap.Ensure(config, language);

                    foreach (SettingsShellPage page in SettingsShell.Pages)
                    {
                        ContextHelp.Surface? pageRow = map.surfaces.FirstOrDefault(s => s.id == page.HelpSurface);
                        if (pageRow == null || pageRow.form != "page") continue;
                        if (onlySurface.Length > 0 && pageRow.id != onlySurface) continue;

                        PageNode? node = settingsSpec.Tree().Sections
                            .SelectMany(s => s.Entries)
                            .OfType<PageNode>()
                            .FirstOrDefault(n => n.Id == page.Id);
                        if (node == null) continue;

                        var window = new KitWindow(settingsSpec, host)
                        {
                            ShowInTaskbar = false,
                            ShowActivated = false,
                            WindowStartupLocation = WindowStartupLocation.Manual,
                            Left = -30000,
                            Top = -30000,
                            Width = 1040,
                            Height = 760,
                        };
                        try
                        {
                            window.Show();
                            window.Navigate(page.Id, null!);
                            KitBootstrap.FlushRender();
                            var elements = DescribeNode(language, node);
                            RenderWindowAndWritePage(pageRow, window, node.Caption, node.Purpose, elements, locale, language, folder, manifest, titles);
                        }
                        finally
                        {
                            window.Close();
                        }
                    }

                    CaptureScheduledSurfaces(map, onlySurface, config, host, locale, language, folder, manifest, titles);

                    if (onlySurface.Length > 0)
                    {
                        UpdatePartialLocaleMetadata(folder, onlySurface, locale, manifest, captureStart, titles);
                        continue;
                    }

                    Console.WriteLine("Captured (WPF) " + locale);
                    WriteLocaleMetadata(folder, locale, manifest, captureStart, titles);
                }

                if (onlySurface.Length == 0)
                {
                    foreach (string locale in locales)
                    {
                        string language = Localization.Names[Localization.IndexOf(locale)];
                        string links = string.Join("\n", map.surfaces
                            .Where(s => s.form == "page" && s.id != "index" && titles.ContainsKey(s.id) && titles[s.id].ContainsKey(locale))
                            .Select(s => "<li><a href=\"" + s.help + ".html\">" + H(titles[s.id][locale]) + "</a></li>"));
                        string content = "<p>" + H(Localization.Translate(language, "Help is available offline. Press F1 in a CyrFlip window or use its help button.")) + "</p><ul>" + links + "</ul>";
                        File.WriteAllText(Path.Combine(output, locale, "index.html"), Shell(Localization.Translate(language, "Help"), locale, content), new UTF8Encoding(false));
                    }
                }

                long size = Directory.GetFiles(output, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
                if (size > 128L * 1024 * 1024)
                    throw new InvalidOperationException("Help exceeded its 128 MiB uncompressed budget.");
                Console.WriteLine("Generated WPF help: " + manifest.Count + " screenshots, " + (size / 1024 / 1024) + " MiB.");
            }
            finally
            {
                if (wasThemeInitialized)
                {
                    ThemeManager.SetMode(previousTheme);
                }
                else
                {
                    ThemeManager.SetMode(ThemeMode.Light);
                    ThemeManager.Shutdown();
                    ThemeManager.SetMode(previousTheme);
                }
                KitBootstrap.NotifyThemeChanged();
            }
        }

        private static void CaptureScheduledSurfaces(
            ContextHelp.Map map,
            string onlySurface,
            AppConfig config,
            CyrFlipKitHost host,
            string locale,
            string language,
            string folder,
            List<object> manifest,
            Dictionary<string, Dictionary<string, string>> titles)
        {
            string[] ids = new[] { "scheduled-operations-window", "scheduled-journal-window" };
            bool anyRequested = ids.Any(id =>
            {
                ContextHelp.Surface? row = map.surfaces.FirstOrDefault(s => s.id == id);
                return row != null && row.form == "page" && (onlySurface.Length == 0 || row.id == onlySurface);
            });
            if (!anyRequested) return;

            using var demo = new ScheduledDemo(language);

            var specs = new (string id, Func<WindowSpec> build, string title)[]
            {
                ("scheduled-operations-window", () => demo.Session.ManagerWindow(),
                    Localization.Translate(language, "Scheduled file operations")),
                ("scheduled-journal-window", () => demo.Session.JournalWindow(),
                    Localization.Translate(language, "Scheduled operations history")),
            };

            foreach (var item in specs)
            {
                ContextHelp.Surface? row = map.surfaces.FirstOrDefault(s => s.id == item.id);
                if (row == null || row.form != "page") continue;
                if (onlySurface.Length > 0 && row.id != onlySurface) continue;

                WindowSpec spec = item.build();
                ScheduledPageText text = DescribeScheduledWindow(item.id, language, spec);
                var window = new KitWindow(spec, host)
                {
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -30000,
                    Top = -30000,
                    Width = 960,
                    Height = 680,
                };
                try
                {
                    window.Show();
                    KitBootstrap.FlushRender();
                    RenderWindowAndWritePage(row, window, item.title, text.Purpose, text.Elements, locale, language, folder, manifest, titles, text.Order);
                }
                finally
                {
                    window.Close();
                }
            }
        }

        /// <summary>
        /// The shared library's host for a help capture: the feature is offered, its texts follow the page's language and
        /// the operation list is an empty temporary one, never the person's own (CYRFLP-0395).
        /// </summary>
        internal sealed class ScheduledDemo : IDisposable
        {
            private readonly IScheduledKitHost _previous = ScheduledKitHost.Current;
            private readonly string _store = Path.Combine(Path.GetTempPath(), "CyrFlip.HelpSchedule", Guid.NewGuid().ToString("N"));

            internal ScheduledKitSession Session { get; }

            internal ScheduledDemo(string language)
            {
                ScheduledKitHost.Install(new CyrFlipScheduledHost(() => true, () => language, _ => { }, _ => { }));
                Session = new ScheduledKitSession(_store);
            }

            public void Dispose()
            {
                Session.Dispose();
                ScheduledKitHost.Install(_previous);
                if (Directory.Exists(_store)) Directory.Delete(_store, recursive: true);
            }
        }

        internal sealed record ScheduledPageText(string Purpose, string Order, List<HelpElements.KitSurfaceElement> Elements);

        // The library's row and command ids, in reading order, with the sentence CyrFlip adds for a first-time reader.
        private static readonly (string Surface, string Id, string Explanation)[] ScheduledElements =
        {
            ("scheduled-operations-window", "managerSchedNew", "Opens an empty operation. Choose what to do with the files, which folder to take them from, where to put them and when to run. Nothing runs until you save it."),
            ("scheduled-operations-window", "managerSchedRunNow", "Starts the selected operation at once. Use it once after creating an operation to check that it does what you expect."),
            ("scheduled-operations-window", "managerSchedEdit", "Opens the selected operation so that you can change its folders, its action or its time."),
            ("scheduled-operations-window", "managerSchedRowEnabled", "Turns the timetable of the selected operation on or off. A switched-off operation keeps its settings and can still be started by hand."),
            ("scheduled-operations-window", "managerSchedDelete", "Removes the selected operation from the list."),
            ("scheduled-operations-window", "managerSchedRunAll", "Starts the operations of the list right away, after a confirmation."),
            ("scheduled-operations-window", "managerSchedRestoreBackup", "For backups only: brings files back from a saved copy into a folder you choose. It needs FileDO."),
            ("scheduled-operations-window", "managerSchedExport", "Saves operations to a file, to keep them or to move them to another computer."),
            ("scheduled-operations-window", "managerSchedImport", "Reads operations from such a file and adds them to the list."),
            ("scheduled-operations-window", "managerSchedRemote", "Works with the schedules of another of your devices. It needs an exchange account."),
            ("scheduled-operations-window", "managerSchedJournal", "Opens the history: what ran, when it ran and how it ended."),
            ("scheduled-operations-window", "managerSchedFeature", "The main switch of this computer. While it is off, no operation starts by its timetable; starting one by hand still works."),
            ("scheduled-operations-window", "managerSchedAutostart", "Shows whether CyrFlip starts when you sign in to Windows. Without that the timetable works only while the program is open."),
            ("scheduled-operations-window", "managerSchedNext", "Shows which operation starts next and when."),
            ("scheduled-operations-window", "managerSchedService", "Optional: lets the list run even when you are signed out. Windows asks for your permission and your password."),
            ("scheduled-journal-window", "managerSchedHistoryRestoreBackup", "For backups only: brings files back from a saved copy into a folder you choose. It needs FileDO."),
            ("scheduled-journal-window", "managerSchedClearHistory", "Erases the records of past runs. Your operations are not touched."),
        };

        /// <summary>Reads the captions from the window's own page; a row the library renamed fails loudly.</summary>
        internal static ScheduledPageText DescribeScheduledWindow(string surfaceId, string language, WindowSpec spec)
        {
            PageNode node = spec.Tree().Sections.SelectMany(s => s.Entries).OfType<PageNode>().Single();
            var page = (ListPage)node.Content!();

            var offered = new Dictionary<string, (string Name, string? Glyph)>(StringComparer.Ordinal);
            foreach (SettingGroup group in page.Above ?? Array.Empty<SettingGroup>())
                foreach (SettingBase row in group.Rows)
                    offered[row.Id] = (row.Caption, row.Glyph);
            foreach (KitCommand cmd in page.Commands ?? Array.Empty<KitCommand>())
                offered[cmd.Id] = (cmd.Caption, cmd.Glyph);
            foreach (KitCommand cmd in page.List!.Commands ?? Array.Empty<KitCommand>())
                offered[cmd.Id] = (cmd.Caption, cmd.Glyph);

            var entries = new List<(string Name, string Explanation, string? Glyph)>();
            foreach (var item in ScheduledElements.Where(e => e.Surface == surfaceId))
            {
                if (!offered.TryGetValue(item.Id, out var element))
                    throw new InvalidOperationException(surfaceId + " offers no '" + item.Id + "'; it offers: " + string.Join(", ", offered.Keys));
                entries.Add((element.Name, Localization.Translate(language, item.Explanation), element.Glyph));
            }

            string order = surfaceId == "scheduled-journal-window"
                ? Localization.Translate(language, "Each line is one run: when it happened, which operation it was, how it was started and how it ended. Select a line to see the details.")
                : Localization.Format(language, "First press {0} and fill in what to do and when. Then select the new line and press {1} once to check the result.",
                    offered["managerSchedNew"].Name.TrimEnd('.'), offered["managerSchedRunNow"].Name);

            return new ScheduledPageText(node.Purpose, order, HelpElements.DescribeKitSurface(language, entries));
        }

        private static List<HelpElements.KitSurfaceElement> DescribeNode(string language, PageNode node)
        {
            var entries = new List<(string Name, string Explanation, string? Glyph)>();
            if (node.Content != null)
            {
                PageContent content = node.Content();
                if (content is SettingsPage settings)
                {
                    foreach (SettingGroup group in settings.Groups)
                    {
                        foreach (SettingBase row in group.Rows)
                        {
                            if (!string.IsNullOrWhiteSpace(row.Caption))
                                entries.Add((row.Caption, row.Description ?? "", row.Glyph));
                            if (row is ActionSetting action && action.Commands != null)
                            {
                                foreach (KitCommand cmd in action.Commands)
                                    entries.Add((cmd.Caption, action.Description ?? cmd.Description ?? "", cmd.Glyph));
                            }
                            else if (row.Command != null && !string.IsNullOrWhiteSpace(row.Command.Caption))
                            {
                                entries.Add((row.Command.Caption, row.Description ?? row.Command.Description ?? "", row.Command.Glyph));
                            }
                        }
                    }
                }
                else if (content is ListPage listPage)
                {
                    if (listPage.List?.Commands != null)
                    {
                        foreach (KitCommand cmd in listPage.List.Commands)
                            entries.Add((cmd.Caption, cmd.Description ?? "", cmd.Glyph));
                    }
                }
            }
            return HelpElements.DescribeKitSurface(language, entries);
        }

        private static void RenderWindowAndWritePage(
            ContextHelp.Surface surface,
            KitWindow window,
            string title,
            string purpose,
            List<HelpElements.KitSurfaceElement> elements,
            string locale,
            string language,
            string folder,
            List<object> manifest,
            Dictionary<string, Dictionary<string, string>> titles,
            string? order = null)
        {
            if (string.IsNullOrWhiteSpace(title))
                title = Localization.Translate(language, surface.name);
            if (!titles.TryGetValue(surface.id, out Dictionary<string, string>? translated))
                titles[surface.id] = translated = new Dictionary<string, string>();
            translated[locale] = title;

            foreach (string theme in new[] { "light", "dark" })
            {
                ThemeManager.SetMode(theme == "dark" ? ThemeMode.Dark : ThemeMode.Light);
                KitBootstrap.NotifyThemeChanged();
                // The kit re-themes the process-wide Application on the thread that created it. In a test run
                // that thread belongs to an earlier test and has ended, so the window carries the palette itself
                // (CYRFLP-0544). A help generation owns the Application and never takes this branch.
                if (Application.Current is { } application && !application.Dispatcher.CheckAccess())
                    KitApp.MergeBaseDictionaries(window.Resources, KitBootstrap.Host);
                KitBootstrap.FlushRender();
                window.UpdateLayout();

                string filename = surface.help + "-" + theme + ".png";
                SaveWindowPng(window, Path.Combine(folder, filename));
                manifest.Add(new
                {
                    surface = surface.id,
                    locale,
                    theme,
                    file = locale + "/" + filename,
                    markers = elements.Select(e => new { id = e.Anchor, x = 0, y = 0, width = 0, height = 0 }).ToArray(),
                });
            }

            string resolvedPurpose = string.IsNullOrWhiteSpace(purpose)
                ? Localization.Translate(language, "Read the numbered elements, choose the values you need, then use the window’s command to continue.")
                : purpose;
            File.WriteAllText(Path.Combine(folder, surface.help + ".html"), Page(surface, title, resolvedPurpose, elements, locale, language, order), new UTF8Encoding(false));
        }

        private static void SaveWindowPng(Window window, string outputPath)
        {
            int width = Math.Max(1, (int)Math.Ceiling(window.ActualWidth > 0 ? window.ActualWidth : window.Width));
            int height = Math.Max(1, (int)Math.Ceiling(window.ActualHeight > 0 ? window.ActualHeight : window.Height));
            var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(window);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rtb));
            using FileStream fs = File.Create(outputPath);
            encoder.Save(fs);
        }

        private static void UpdatePartialLocaleMetadata(
            string folder,
            string onlySurface,
            string locale,
            List<object> manifest,
            int captureStart,
            Dictionary<string, Dictionary<string, string>> titles)
        {
            string infoPath = Path.Combine(folder, "capture-info.json");
            if (!File.Exists(infoPath)) return;
            var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var info = serializer.Deserialize<Dictionary<string, object>>(File.ReadAllText(infoPath));
            var old = serializer.ConvertToType<object[]>(info["captures"])
                .Where(o => (string)((Dictionary<string, object>)o)["surface"] != onlySurface).ToList();
            old.AddRange(serializer.Deserialize<object[]>(serializer.Serialize(manifest.Skip(captureStart).ToArray())));
            info["captures"] = old;
            File.WriteAllText(infoPath, serializer.Serialize(info), new UTF8Encoding(false));
            string titlePath = Path.Combine(folder, "titles.json");
            var oldTitles = serializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(titlePath));
            foreach (var item in titles) oldTitles[item.Key] = item.Value[locale];
            File.WriteAllText(titlePath, serializer.Serialize(oldTitles), new UTF8Encoding(false));
        }

        private static void WriteLocaleMetadata(
            string folder,
            string locale,
            List<object> manifest,
            int captureStart,
            Dictionary<string, Dictionary<string, string>> titles)
        {
            File.WriteAllText(Path.Combine(folder, "capture-info.json"), new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(new
            {
                locale,
                version = SupportBundle.AppVersion(),
                captured = DateTime.UtcNow.ToString("yyyy-MM-dd"),
                demo = true,
                captures = manifest.Skip(captureStart).ToArray(),
            }), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(folder, "titles.json"),
                new JavaScriptSerializer().Serialize(titles.ToDictionary(p => p.Key, p => p.Value[locale])),
                new UTF8Encoding(false));
        }

        private static string H(string value) => HttpUtility.HtmlEncode(value);

        private static string ProductHeadFor(string title)
        {
            string alt = title.IndexOf("CyrFlip", StringComparison.Ordinal) >= 0 ? "" : "CyrFlip";
            return "<img class=\"product-head\" src=\"../product-mark.svg\" width=\"32\" height=\"32\" alt=\"" + alt + "\">";
        }

        private static string PageTitleFor(string surfaceId, string surfaceTitle)
            => (surfaceId == "settings.ExchangeServer" || surfaceId == "exchange-account-dialog")
                && surfaceTitle.IndexOf(ExchangeMark.FullName, StringComparison.Ordinal) < 0
                ? ExchangeMark.FullName + " - " + surfaceTitle
                : surfaceTitle;

        private static void ExchangeMarkFor(string surfaceId, string language, out string beforeTitle, out string besideTitle)
        {
            beforeTitle = besideTitle = "";
            if (surfaceId == "settings.ExchangeServer" || surfaceId == "exchange-account-dialog")
                beforeTitle = "<img class=\"mark-head\" src=\"../exchange-mark/exchange-mark-full.svg\" width=\"128\" height=\"128\" alt=\"" + H(ExchangeMark.FullName) + "\">";
            else if (surfaceId == "settings.About")
                besideTitle = "<img class=\"mark-inline\" src=\"../exchange-mark/exchange-mark-small.svg\" width=\"24\" height=\"24\" alt=\"" + H(Localization.Translate(language, ExchangeMark.TermKey)) + "\">";
        }

        private static string Shell(string title, string locale, string body, string beforeTitle = "", string besideTitle = "")
            => "<!doctype html>\n<html lang=\"" + locale + "\" dir=\"" + (locale == "ar" || locale == "ur" ? "rtl" : "ltr") + "\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><meta name=\"referrer\" content=\"no-referrer\"><meta name=\"robots\" content=\"noindex\"><meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; img-src 'self' data:; style-src 'self'; base-uri 'none'; form-action 'none'\"><title>" + H(title) + " - CyrFlip</title><link rel=\"stylesheet\" href=\"../sza-kit.css\"><link rel=\"stylesheet\" href=\"../uikit/tokens.css\"><link rel=\"stylesheet\" href=\"../uikit/glyphs.css\"><link rel=\"stylesheet\" href=\"../uikit/sza-uikit.css\"><link rel=\"stylesheet\" href=\"../help.css\"><link rel=\"stylesheet\" href=\"../app-theme.css\"><link rel=\"icon\" href=\"../favicon.ico\"></head><body><main>" + beforeTitle
               + "<div class=\"title-row\">" + ProductHeadFor(title) + besideTitle + "<h1>" + H(title) + "</h1></div>"
               + body + "</main></body></html>\n";

        private static string Page(ContextHelp.Surface surface, string title, string purpose, List<HelpElements.KitSurfaceElement> elements, string locale, string language, string? order = null)
        {
            string T(string key) => H(Localization.Translate(language, key));
            var html = new StringBuilder();
            html.Append("<section id=\"purpose\"><h2>" + T("What this is for") + "</h2><p>" + H(purpose) + "</p></section>");
            html.Append("<figure><img class=\"shot light\" src=\"" + surface.help + "-light.png\" alt=\"" + H(title) + "\"><img class=\"shot dark\" src=\"" + surface.help + "-dark.png\" alt=\"" + H(title) + "\"></figure>");
            html.Append("<section id=\"order\"><h2>" + T("In this order") + "</h2><p>" + (order != null ? H(order) : T(surface.id.StartsWith("settings.", StringComparison.Ordinal) ? "Settings apply immediately. There is no required order; use the groups below." : "Read the numbered elements, choose the values you need, then use the window’s command to continue.")) + "</p></section>");
            html.Append("<section id=\"elements\"><h2>" + T("The elements") + "</h2>");
            foreach (HelpElements.KitSurfaceElement element in elements)
                html.Append("<details id=\"" + element.Anchor + "\"><summary>" + element.Number + ". " + (element.Glyph == null ? "" : HelpElements.GlyphSvg(element.Glyph) ?? "") + H(element.Name) + "</summary><p>" + H(element.Explanation) + "</p><a href=\"settings-hotkeys.html\">" + T("Your shortcuts") + "</a></details>");
            html.Append("</section><nav id=\"related\"><h2>" + T("Related") + "</h2><a href=\"index.html\">" + T("Help") + "</a> · <a href=\"settings-hotkeys.html\">" + T("Your shortcuts") + "</a> · <a href=\"https://serzhyale.github.io/CyrFlip/" + (locale == "ru" || locale == "uk" ? locale + "/" : "") + "guide.html\">" + T("Guide") + "</a></nav>");
            html.Append("<footer>CyrFlip " + H(SupportBundle.AppVersion()) + " · " + T("Captured") + " " + DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) + " · <a href=\"index.html\">" + T("Help") + "</a> · <a href=\"mailto:sza@ukr.net\">" + T("Support") + "</a></footer>");
            ExchangeMarkFor(surface.id, language, out string beforeTitle, out string besideTitle);
            return Shell(PageTitleFor(surface.id, title), locale, html.ToString(), beforeTitle, besideTitle);
        }
    }
}
