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
                Assert.DoesNotContain("Off by default", toggle.Description, StringComparison.OrdinalIgnoreCase);
                Assert.False(toggle.Read!());

                toggle.Write!(true);
                Assert.True(config.FixLastWordWhenNoSelection);
                Assert.Equal(SettingsAreas.LastWordFallback, committedArea);
                Assert.True(toggle.Read!());

                // CYRFLP-0318: the case-flip shortcut row must not repeat the checkbox caption or description.
                SettingGroup caseGroup = page.Groups!.Single(g => g.Id == "conversions/case");
                BoolSetting caseToggle = caseGroup.Rows!.OfType<BoolSetting>().Single(r => r.Id == "setting.case-fix-enabled");
                ShortcutSetting caseChord = caseGroup.Rows!.OfType<ShortcutSetting>().Single(r => r.Id == "setting.case-fix-chord");
                Assert.NotEqual(caseToggle.Caption, caseChord.Caption);
                Assert.False(string.IsNullOrWhiteSpace(caseToggle.Description), language);
                Assert.True(string.IsNullOrEmpty(caseChord.Description), language);
                Assert.NotNull(caseChord.Keywords);
                Assert.Contains(caseToggle.Caption, caseChord.Keywords!);
            }
        }

        [Fact]
        public void LastWordFallbackDescriptionOmitsOffByDefaultInAll13Languages()
        {
            string key = "When you press a layout-conversion or case-fix shortcut with no selection, CyrFlip selects the single word immediately before the cursor, converts it in place, and restores your clipboard. Manual selections still take priority; terminals, read-only fields, empty fields, and positions right after spaces or punctuation are skipped.";
            string[] prefixes =
            {
                "Off by default",
                "Выключено по умолчанию",
                "Вимкнено типово",
                "Standardmäßig aus",
                "Disattivato per impostazione predefinita",
                "Desactivado de forma predeterminada",
                "Désactivé par défaut",
                "Desativado por padrão",
                "معطّل افتراضيًا",
                "डिफ़ॉल्ट रूप से बंद",
                "ডিফল্টভাবে বন্ধ",
                "پہلے سے بند ہے",
                "默认关闭",
            };
            foreach (string language in Localization.Names)
            {
                string translated = Localization.Translate(language, key);
                Assert.False(string.IsNullOrWhiteSpace(translated), language);
                Assert.NotEqual(key, language == "English" ? "" : translated);
                foreach (string prefix in prefixes)
                    Assert.DoesNotContain(prefix, translated, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
