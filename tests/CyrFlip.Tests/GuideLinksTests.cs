using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using CyrFlip;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>
    /// SITE-STRUCTURE 0.5 section 10 (ticket CYRFLP-0146): the screens, the help set and the guide agree on which guide
    /// section covers a function. The held-address gate (<c>DocumentationQualityTests</c>) holds the addresses themselves;
    /// this class holds the map behind them.
    /// </summary>
    public class GuideLinksTests
    {
        private static readonly string Repo = Path.GetFullPath(Path.Combine(
            AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", ".."));
        private static readonly string Docs = Path.Combine(Repo, "docs");

        [Fact]
        public void EverySettingsPageLinksAGuideSection()
        {
            foreach (SettingsPageKey key in SettingsPageKeys.DisplayOrder)
                Assert.True(GuideLinks.ForSurface("settings." + key) != null, "no guide section for the page " + key);
        }

        [Fact]
        public void EveryMappedSectionIsAnAnchorOfTheThreeGuides()
        {
            string[] guides =
            {
                File.ReadAllText(Path.Combine(Docs, "guide.html")),
                File.ReadAllText(Path.Combine(Docs, "ru", "guide.html")),
                File.ReadAllText(Path.Combine(Docs, "uk", "guide.html")),
            };
            foreach (string anchor in GuideLinks.Anchors)
                foreach (string guide in guides)
                    Assert.True(Regex.IsMatch(guide, "\\bid=\"" + Regex.Escape(anchor) + "\""), "a guide has no section #" + anchor);
            foreach (ContextHelp.Surface surface in ContextHelp.Inventory.surfaces)
            {
                string? anchor = GuideLinks.ForSurface(surface.id);
                if (anchor != null) Assert.Contains(anchor, GuideLinks.Anchors);
            }
        }

        [Fact]
        public void ALanguageTheGuideLacksOpensTheEnglishSection()
        {
            Assert.Equal("https://serzhyale.github.io/CyrFlip/ru/guide.html#convert", GuideLinks.For("convert", "ru"));
            Assert.Equal("https://serzhyale.github.io/CyrFlip/uk/guide.html#convert", GuideLinks.For("convert", "uk"));
            foreach (string code in Localization.Codes.Where(c => c != "ru" && c != "uk"))
                Assert.Equal("https://serzhyale.github.io/CyrFlip/guide.html#convert", GuideLinks.For("convert", code));
            Assert.Null(GuideLinks.For("no-such-section", "en"));
        }

        [Fact]
        public void EveryHelpPageLinksTheGuideSectionOfItsSurface()
        {
            var related = new Regex("<nav id=\"related\">.*?</nav>", RegexOptions.Singleline);
            int checkedPages = 0;
            foreach (ContextHelp.Surface surface in ContextHelp.Inventory.surfaces.Where(s => s.form == "page" && s.id != "index"))
            {
                string? anchor = GuideLinks.ForSurface(surface.id);
                Assert.True(anchor != null, "no guide section for the help surface " + surface.id);
                foreach (string code in Localization.Codes)
                {
                    string page = Path.Combine(Docs, "help", code, surface.help + ".html");
                    Match nav = related.Match(File.ReadAllText(page));
                    Assert.True(nav.Success, page + ": no related links");
                    Assert.Contains("href=\"" + GuideLinks.For(anchor!, code) + "\"", nav.Value);
                    checkedPages++;
                }
            }
            Assert.True(checkedPages > 0);
        }
    }
}
