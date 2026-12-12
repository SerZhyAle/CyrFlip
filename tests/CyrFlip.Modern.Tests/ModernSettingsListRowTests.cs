using System;
using System.Collections.Generic;
using System.Linq;
using CyrFlip.Modern.Host;
using CyrFlip.Modern.Ui;
using Sza.UiKit.Model;
using Xunit;

namespace CyrFlip.Modern.Tests
{
    /// <summary>The rows of the settings lists (CYRFLP-0182): the value is said once, the switch shows its state, and a row
    /// the kit keeps across a refresh follows the live data. No window is built here.</summary>
    public class ModernSettingsListRowTests
    {
        private static SettingGroup[] Groups(SettingsShellSession session, string page)
        {
            PageNode node = SettingsShell.Spec(session).Tree().Sections.SelectMany(s => s.Entries).OfType<PageNode>()
                .Single(n => n.Id == page);
            return ((SettingsPage)node.Content!()).Groups;
        }

        private static CustomValueSetting<ValueRowState>[] Rows(IEnumerable<SettingGroup> groups)
            => groups.Where(g => g.DynamicRows != null).SelectMany(g => g.DynamicRows!())
                .OfType<CustomValueSetting<ValueRowState>>().ToArray();

        private static AppConfig Config()
        {
            var config = new AppConfig { UiLanguage = "English", EnableTranslate = true, EnableTrafficLight = true };
            config.LayoutConversionProfiles.Clear();
            config.LayoutConversionProfiles.Add(new LayoutConversionProfile { SourceKlid = "00000409", TargetKlid = "00000419", Hotkey = "Ctrl+Shift+F12", Enabled = true });
            config.TranslateProfiles.Clear();
            config.TranslateProfiles.Add(new TranslationProfile { TargetLang = "en", Hotkey = "Ctrl+Alt+E", Enabled = false });
            config.TrafficLightTargets.Clear();
            config.TrafficLightTargets.Add(new TrafficLightTarget { Kind = "ping", Address = "192.168.1.1", Enabled = true });
            return config;
        }

        [Theory]
        [InlineData(nameof(SettingsPageKey.Hotkeys))]
        [InlineData(nameof(SettingsPageKey.Conversions))]
        [InlineData(nameof(SettingsPageKey.Translate))]
        [InlineData(nameof(SettingsPageKey.TrafficLight))]
        public void AListRowSaysItsCaptionAndValueOnce(string page)
        {
            using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
            CustomValueSetting<ValueRowState>[] rows = Rows(Groups(new SettingsShellSession(Config(), _ => { }), page));

            Assert.NotEmpty(rows);
            Assert.Contains(rows, r => r.Read().On.HasValue);
            foreach (ValueRowState state in rows.Select(r => r.Read()))
            {
                Assert.NotEqual("", state.Value);
                Assert.DoesNotContain(state.Value, state.Caption, StringComparison.Ordinal);
                Assert.DoesNotContain(state.Value, state.Detail, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(state.Caption, state.Detail, StringComparison.Ordinal);
                Assert.True(!state.On.HasValue || state.Toggle != null);
                foreach (KitCommand command in state.Commands)
                {
                    Assert.DoesNotContain(state.Caption, command.Caption, StringComparison.Ordinal);
                    Assert.DoesNotContain(state.Value, command.Caption, StringComparison.Ordinal);
                }
            }
        }

        [Fact]
        public void AKeptRowReadsTheProfileThatReplacedItsOwn()
        {
            using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
            AppConfig config = Config();
            SettingGroup[] groups = Groups(new SettingsShellSession(config, _ => { }), nameof(SettingsPageKey.Conversions));
            CustomValueSetting<ValueRowState> kept = Rows(groups).Single();
            Assert.Equal("Ctrl+Shift+F12", kept.Read().Value);
            Assert.Equal(Tone.Info, kept.Read().Tone);

            // The editor replaces the profile object under the same id; the kit then keeps the first row and re-reads it.
            LayoutConversionProfile was = config.LayoutConversionProfiles[0];
            var next = new LayoutConversionProfile { Id = was.Id, SourceKlid = was.SourceKlid, TargetKlid = was.TargetKlid, Hotkey = "Ctrl+Alt+F8", Enabled = false };
            config.LayoutConversionProfiles[0] = next;
            Assert.Equal(kept.Id, Rows(groups).Single().Id);

            ValueRowState state = kept.Read();
            Assert.Equal("Ctrl+Alt+F8", state.Value);
            Assert.Equal(Tone.Neutral, state.Tone);
            Assert.False(state.On);

            state.Toggle!(new CommandContext(null!, null!, null!)).GetAwaiter().GetResult();
            Assert.True(next.Enabled);
            Assert.True(was.Enabled); // the replaced object is not the one the switch works on
        }

        [Fact]
        public void TheGlyphsTheKitDrawsByItselfAreVendored()
        {
            var glyphs = new CyrFlipKitGlyphs();
            foreach (string id in new[] { "nav.dropdown", "nav.menu", "nav.more", "nav.open-external", "status.locked" })
                Assert.NotNull(glyphs.TryGetGlyphGeometry(id));
        }
    }
}
