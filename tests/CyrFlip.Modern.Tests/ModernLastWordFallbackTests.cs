using System;
using System.Linq;
using CyrFlip.Modern.Ui;
using Sza.UiKit.Model;
using Xunit;

namespace CyrFlip.Modern.Tests
{
    public sealed class ModernLastWordFallbackTests
    {
        [Fact]
        public void ConversionsSettingsPage_includes_last_word_fallback_toggle_in_all_13_languages()
        {
            using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
            var config = new AppConfig();
            string? committedArea = null;

            foreach (string language in Localization.Names)
            {
                config.UiLanguage = language;
                config.FixLastWordWhenNoSelection = false;
                committedArea = null;

                var session = new SettingsShellSession(config, area => committedArea = area);
                WindowSpec spec = SettingsShell.Spec(session);
                PageNode conversionsNode = spec.Tree().Sections
                    .SelectMany(s => s.Entries)
                    .OfType<PageNode>()
                    .Single(p => p.Id == SettingsPageKey.Conversions.ToString());

                var page = (SettingsPage)conversionsNode.Content!();
                SettingGroup group = page.Groups!.Single(g => g.Id == "conversions/last-word");
                BoolSetting toggle = group.Rows!.OfType<BoolSetting>().Single(r => r.Id == "setting.last-word-fallback");

                Assert.False(string.IsNullOrWhiteSpace(group.Caption), language);
                Assert.False(string.IsNullOrWhiteSpace(toggle.Caption), language);
                Assert.False(string.IsNullOrWhiteSpace(toggle.Description), language);
                Assert.False(toggle.Read!());

                toggle.Write!(true);
                Assert.True(config.FixLastWordWhenNoSelection);
                Assert.Equal(SettingsAreas.LastWordFallback, committedArea);
                Assert.True(toggle.Read!());
            }
        }
    }
}
