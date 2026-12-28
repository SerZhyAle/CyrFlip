using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using CyrFlip.Modern.Host;
using CyrFlip.Modern.Ui;
using Sza.UiKit.Model;
using Sza.UiKit.Shell;
using Xunit;

namespace CyrFlip.Modern.Tests
{
    public class ModernSettingsShellTests
    {
        [Fact]
        public void TheScheduledManagerChordHasItsOverviewRow()
        {
            // x64 only, so the overview gate of CyrFlip.Tests (the x86 build) cannot hold it.
            var config = new AppConfig();
            Assert.Single(ChordOverviewModel.Build(config, null, null, null, config.UiLanguage, k => k),
                r => r.Kind == ChordKind.Scheduled);
        }

        [Fact]
        public void All15SettingsPagesRegisteredInDisplayOrderWithGuideAndHelpIds()
        {
            using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
            var config = new AppConfig();
            var session = new SettingsShellSession(config, _ => { });
            WindowSpec spec = SettingsShell.Spec(session);

            Assert.Equal(SettingsPageKeys.DisplayOrder.Length, SettingsShell.Pages.Count);
            Assert.Equal(
                SettingsPageKeys.DisplayOrder.Select(k => k.ToString()),
                SettingsShell.Pages.Select(p => p.Id));

            NavTree tree = spec.Tree();
            Assert.Equal("", Assert.Single(tree.Sections).Caption); // a flat page list: no heading over all the pages
            PageNode[] nodes = tree.Sections.SelectMany(s => s.Entries).OfType<PageNode>().ToArray();
            Assert.Equal(SettingsPageKeys.DisplayOrder.Length, nodes.Length);

            var mapIds = ContextHelp.Inventory.surfaces.Select(s => s.id).ToHashSet(StringComparer.Ordinal);
            foreach (SettingsShellPage page in SettingsShell.Pages)
            {
                Assert.True(SettingsShell.IsRegistered(page.Key), page.Id);
                Assert.False(string.IsNullOrWhiteSpace(page.Caption), page.Id);
                Assert.False(string.IsNullOrWhiteSpace(page.Purpose), page.Id);
                Assert.Contains(page.HelpSurface, mapIds);
                Assert.NotNull(GuideLinks.ForSurface(page.HelpSurface));
                Assert.True(GlyphRenderer.Has(page.Glyph), $"{page.Id} missing glyph {page.Glyph}");
            }

            Assert.NotNull(spec.Aliases);
            Assert.Equal(SettingsPageKey.Hotkeys.ToString(), spec.Aliases![SettingsPageKey.HotkeysOverview.ToString()]);
        }

        [Fact]
        public void EverySettingsPageHelpRequestResolvesToItsOwnTopic()
        {
            using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
            WindowSpec spec = SettingsShell.Spec(new SettingsShellSession(new AppConfig(), _ => { }));
            var host = new CyrFlipKitHost("English");
            // The kit's own choice of surface id for F1 and the header "?" button.
            var route = typeof(KitWindow).Assembly.GetType("Sza.UiKit.Rows.HelpRoute", true)!
                .GetMethod("PageHelpId", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;

            foreach (PageNode node in spec.Tree().Sections.SelectMany(s => s.Entries).OfType<PageNode>())
                Assert.Equal("settings." + node.Id, route.Invoke(null, new object?[] { host, spec, node }));

            Assert.False(host.HelpExists("no-such-surface", ""));
        }

        [Fact]
        public void All15SettingsPagesBuildCleanlyAcrossAll13Languages()
        {
            using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
            var config = new AppConfig();

            foreach (string language in Localization.Names)
            {
                config.UiLanguage = language;
                var session = new SettingsShellSession(config, _ => { });
                WindowSpec spec = SettingsShell.Spec(session);
                PageNode[] nodes = spec.Tree().Sections.SelectMany(s => s.Entries).OfType<PageNode>().ToArray();
                Assert.Equal(15, nodes.Length);

                foreach (PageNode node in nodes)
                {
                    Assert.False(string.IsNullOrWhiteSpace(node.Caption), $"{language}/{node.Id}");
                    Assert.False(string.IsNullOrWhiteSpace(node.Purpose), $"{language}/{node.Id}");
                    PageContent content = node.Content!();
                    Assert.NotNull(content);
                    if (content is SettingsPage settingsPage)
                    {
                        Assert.NotEmpty(settingsPage.Groups);
                        foreach (SettingGroup group in settingsPage.Groups)
                            Assert.False(string.IsNullOrWhiteSpace(group.Id), $"{language}/{node.Id}");
                        // CyrFlipKitStrings.Pending is blank: a page with drafts must bring its own PendingText and
                        // the window a DraftQuestion before this line may change (CYRFLP-0183).
                        Assert.True(settingsPage.DraftSets == null || settingsPage.DraftSets.Length == 0, $"{language}/{node.Id}");
                    }
                }

                Assert.NotEmpty(SettingsDependencies.WhileOff(session, false, "Listen for global hotkeys"));
                Assert.Equal("", SettingsDependencies.WhileOff(session, true, "Listen for global hotkeys"));
                Assert.NotEmpty(SettingsDependencies.NothingToRestore(session, false));
                Assert.Equal("", SettingsDependencies.NothingToRestore(session, true));
            }
        }

        [UiSweepFact]
        public void SettingsKitWindowConstructsAndNavigatesAll15Pages()
        {
            ModernTestHelpers.RunOnSta(() =>
            {
                using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
                var config = new AppConfig { UiLanguage = "English" };
                CyrFlipKitHost host = KitBootstrap.Ensure(config);
                var session = new SettingsShellSession(config, _ => { });
                var window = new KitWindow(SettingsShell.Spec(session), host)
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
                    foreach (SettingsPageKey key in SettingsPageKeys.DisplayOrder)
                    {
                        window.Navigate(key.ToString(), null!);
                        KitBootstrap.FlushRender();
                        Assert.Equal(key.ToString(), window.CurrentPageId);
                    }
                }
                finally
                {
                    window.Close();
                }
            });
        }

        [Fact]
        public void CursorNoticeDecisionHandlesCancelAcceptAndRepeatToggle()
        {
            int calls = 0;
            Assert.False(CyrFlipContext.DecideCursorEnable(false, false, () => { calls++; return true; }, out bool shownOff));
            Assert.False(shownOff);
            Assert.Equal(0, calls);

            Assert.True(CyrFlipContext.DecideCursorEnable(true, true, () => { calls++; return false; }, out bool shownAlready));
            Assert.True(shownAlready);
            Assert.Equal(0, calls);

            Assert.False(CyrFlipContext.DecideCursorEnable(true, false, () => { calls++; return false; }, out bool shownCancelled));
            Assert.False(shownCancelled);
            Assert.Equal(1, calls);

            Assert.True(CyrFlipContext.DecideCursorEnable(true, false, () => { calls++; return true; }, out bool shownAccepted));
            Assert.True(shownAccepted);
            Assert.Equal(2, calls);
        }

        [Fact]
        public void CursorMarkerTextsUsePlainTextInAll13Languages()
        {
            string[] keys =
            {
                "Replaces the standard text cursor with a cursor carrying a small language marker. The normal mouse arrow is unchanged.",
                "The text cursor will be replaced in every program by a cursor with a layout badge; untick to restore.",
            };
            string[] banned = { "i-beam", "i 形", "forma de i", "curseur en i" };
            var registered = Localization.All.Select(e => e.Key).ToHashSet(StringComparer.Ordinal);
            foreach (string key in keys)
            {
                Assert.Contains(key, registered);
                foreach (string lang in Localization.Names)
                {
                    string text = Localization.Translate(lang, key);
                    Assert.False(string.IsNullOrWhiteSpace(text), $"{lang}: {key}");
                    string lower = text.ToLowerInvariant();
                    foreach (string term in banned)
                        Assert.DoesNotContain(term, lower);
                }
            }
        }
    }
}
