using System.IO;
using System.Linq;
using Xunit;

namespace CyrFlip.Modern.Tests
{
    /// <summary>CYRFLP-0395: the text of the two help pages of the scheduled operations windows, without any window.</summary>
    public class ScheduledHelpPageTests
    {
        [Fact]
        public void BothPagesExplainEveryElementInEveryLanguage() => ModernTestHelpers.RunOnSta(() =>
        {
            using var registry = ModernTestHelpers.IsolateRegistry(out _);
            string englishName = Localization.Names[Localization.IndexOf("en")];
            foreach (string surface in new[] { "scheduled-operations-window", "scheduled-journal-window" })
            {
                ModernHelpArtifacts.ScheduledPageText? english = null;
                foreach (string language in Localization.Names.OrderByDescending(n => n == englishName))
                {
                    using var demo = new ModernHelpArtifacts.ScheduledDemo(language);
                    var text = ModernHelpArtifacts.DescribeScheduledWindow(surface, language,
                        surface == "scheduled-journal-window" ? demo.Session.JournalWindow() : demo.Session.ManagerWindow());

                    Assert.NotEmpty(text.Elements);
                    Assert.All(text.Elements, e => Assert.False(string.IsNullOrWhiteSpace(e.Name)));
                    if (english == null)
                    {
                        english = text;
                        continue;
                    }
                    Assert.NotEqual(english.Purpose, text.Purpose);
                    Assert.NotEqual(english.Order, text.Order);
                    for (int i = 0; i < text.Elements.Count; i++)
                        Assert.NotEqual(english.Elements[i].Explanation, text.Elements[i].Explanation);
                }
            }
        });

        [Theory]
        [InlineData("scheduled-manager", "scheduled-operations-window")]
        [InlineData("scheduled-history", "scheduled-journal-window")]
        public void TheLibraryHelpIdsLeadToThePages(string id, string page)
        {
            ContextHelp.Map map = ContextHelp.ReadMap(File.ReadAllText(Path.Combine(ModernTestHelpers.RepoRoot(), "help-map.json")));
            ContextHelp.Surface alias = map.surfaces.Single(s => s.id == id);
            Assert.Equal(page, map.surfaces.Single(s => s.id == alias.parent).help);
        }
    }
}
