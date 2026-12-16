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
            ThemeMode previousTheme = ThemeManager.Mode;

            try
            {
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
                ThemeManager.SetMode(previousTheme);
            }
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
            Dictionary<string, Dictionary<string, string>> titles)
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
            File.WriteAllText(Path.Combine(folder, surface.help + ".html"), Page(surface, title, resolvedPurpose, elements, locale, language), new UTF8Encoding(false));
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

        private static string Page(ContextHelp.Surface surface, string title, string purpose, List<HelpElements.KitSurfaceElement> elements, string locale, string language)
        {
            string T(string key) => H(Localization.Translate(language, key));
            var html = new StringBuilder();
            html.Append("<section id=\"purpose\"><h2>" + T("What this is for") + "</h2><p>" + H(purpose) + "</p></section>");
            html.Append("<figure><img class=\"shot light\" src=\"" + surface.help + "-light.png\" alt=\"" + H(title) + "\"><img class=\"shot dark\" src=\"" + surface.help + "-dark.png\" alt=\"" + H(title) + "\"></figure>");
            html.Append("<section id=\"order\"><h2>" + T("In this order") + "</h2><p>" + T(surface.id.StartsWith("settings.", StringComparison.Ordinal) ? "Settings apply immediately. There is no required order; use the groups below." : "Read the numbered elements, choose the values you need, then use the window’s command to continue.") + "</p></section>");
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
