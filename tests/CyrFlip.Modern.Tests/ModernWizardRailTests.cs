using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using CyrFlip.Modern.Host;
using CyrFlip.Modern.Ui;
using Sza.UiKit.Dialogs;
using Sza.UiKit.Model;
using Xunit;

namespace CyrFlip.Modern.Tests
{
    /// <summary>The welcome tour's step names are whole in every language (CYRFLP-0307), and its greeting chrome
    /// uses headerless non-collapsible groups, a "Skip" dismissing button, plain Russian wording, and aligned
    /// page-4 link buttons (CYRFLP-0311). The kit's own wizard view is built off screen; no window is opened.</summary>
    public class ModernWizardRailTests
    {
        private static readonly string[] Steps =
        {
            "Welcome to CyrFlip", "Indicators", "Layout conversions", "Optional features", "Where CyrFlip lives",
        };

        [Fact]
        public void EveryStepNameFitsTheRailInAllLanguages() => OnSta(() =>
        {
            foreach (string language in Localization.Names)
                Assert.Equal(Array.Empty<string>(), BrokenWords(language, Translated(language)));
        });

        // The guard can fail: the kit wraps a name between words, so a single word wider than the rail is reported.
        [Fact]
        public void TheRailGuardReportsAWordWiderThanTheRail() => OnSta(() =>
        {
            string[] captions = Translated("English");
            captions[3] = new string('W', 60);
            Assert.Equal(new[] { captions[3] }, BrokenWords("English", captions));
        });

        [Fact]
        public void WelcomeStepsUseHeaderlessNonCollapsibleGroupsAndSeparatePage4Links()
        {
            var config = new AppConfig { UiLanguage = "Русский" };
            var facts = new WelcomeFacts(config, new[] { new InputLayouts.Installed { Klid = "00000409", LanguageName = "English" } },
                packaged: false, transient: false, shortcutsExist: true);
            WizardDialog wizard = WelcomeDialogSpec.BuildWizard(
                facts,
                () => false,
                new DraftValues(),
                new List<(string, WelcomeSwitch, string?)>(),
                new Dictionary<string, bool>(StringComparer.Ordinal),
                _ => { });

            Assert.Equal(5, wizard.Steps.Length);
            foreach (WizardStep step in wizard.Steps)
            {
                SettingGroup group = Assert.Single(step.Groups);
                Assert.Equal("", group.Caption);
                Assert.False(group.Collapsible);
            }

            // Page 4 (step 3): hint text sits in its own row, and the two link buttons sit in a caption-less action row.
            SettingBase[] page4Rows = wizard.Steps[3].Groups[0].Rows;
            InfoSetting hint = Assert.IsType<InfoSetting>(page4Rows.Single(r => r.Id == "w3.hint"));
            Assert.False(string.IsNullOrWhiteSpace(hint.Caption));
            ActionSetting links = Assert.IsType<ActionSetting>(page4Rows.Single(r => r.Id == "w3.links"));
            Assert.Equal("", links.Caption);
            Assert.Equal(2, links.Commands.Length);
        }

        [Fact]
        public void WelcomeRussianStringsAvoidTrayAndModuleJargon()
        {
            var config = new AppConfig { UiLanguage = "Русский" };
            var facts = new WelcomeFacts(config, new[] { new InputLayouts.Installed { Klid = "00000409", LanguageName = "English" } },
                packaged: false, transient: true, shortcutsExist: true);
            WizardDialog wizard = WelcomeDialogSpec.BuildWizard(
                facts,
                () => false,
                new DraftValues(),
                new List<(string, WelcomeSwitch, string?)>(),
                new Dictionary<string, bool>(StringComparer.Ordinal),
                _ => { });

            var jargon = new Regex(@"\b(трей|трее|трея|трею|треем|модуль|модуля|модулю|модулем|модули|модулей)\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            foreach (WizardStep step in wizard.Steps)
            {
                Assert.DoesNotMatch(jargon, step.Caption);
                foreach (SettingBase row in step.Groups.SelectMany(g => g.Rows))
                {
                    Assert.DoesNotMatch(jargon, row.Caption ?? "");
                    Assert.DoesNotMatch(jargon, row.Description ?? "");
                    if (row is InfoSetting info && info.Value != null)
                        Assert.DoesNotMatch(jargon, info.Value() ?? "");
                }
            }
        }

        [Fact]
        public void RelabelCancelRenamesDismissButtonToSkip() => OnSta(() =>
        {
            const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Type viewType = typeof(KitDialogs).Assembly.GetType("Sza.UiKit.Dialogs.WizardView", throwOnError: true)!;
            Type dialogType = typeof(KitDialogs).Assembly.GetType("Sza.UiKit.Dialogs.KitDialog", throwOnError: true)!;

            // Every language has a distinct Skip translation.
            foreach (string language in Localization.Names)
            {
                string skip = Localization.Translate(language, "Skip");
                Assert.False(string.IsNullOrWhiteSpace(skip));
                Assert.NotEqual(Localization.Translate(language, "Cancel"), skip);
            }

            foreach (string language in new[] { "English", "Русский", "العربية" })
            {
                var config = new AppConfig { UiLanguage = language };
                var facts = new WelcomeFacts(config, Array.Empty<InputLayouts.Installed>(), false, false, false);
                WizardDialog wizard = WelcomeDialogSpec.BuildWizard(
                    facts, () => false, new DraftValues(),
                    new List<(string, WelcomeSwitch, string?)>(),
                    new Dictionary<string, bool>(StringComparer.Ordinal),
                    _ => { });

                var host = KitBootstrap.Ensure(language: language);
                object view = Activator.CreateInstance(viewType, Hidden, null, new object[] { wizard, host }, null)!;
                var dialog = (Window)Activator.CreateInstance(dialogType, Hidden, null,
                    new object[] { wizard, view, host }, null)!;
                if (dialog.Content is FrameworkElement content)
                {
                    content.Measure(new Size(1200, 800));
                    content.Arrange(new Rect(0, 0, 1200, 800));
                }
                string skip = Localization.Translate(language, "Skip");
                string cancel = Localization.Translate(language, "Cancel");

                // Provable-failable guard: before relabeling, the kit's wizard cancel button says Cancel.
                Button? before = FindButton(dialog, "cancel");
                Assert.NotNull(before);
                Assert.Equal(cancel, AutomationProperties.GetName(before));

                Assert.True(WizardRailFit.RelabelCancel(dialog, skip), language + ": cancel button not found");
                Assert.Equal(skip, AutomationProperties.GetName(before));
                Assert.Equal(skip, ButtonText(before));
            }
        });

        [Fact]
        public void Step0FeatureLinesUseFullWidthOneColumnLayout() => OnSta(() =>
        {
            const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Type viewType = typeof(KitDialogs).Assembly.GetType("Sza.UiKit.Dialogs.WizardView", throwOnError: true)!;
            Type settingRowType = typeof(KitDialogs).Assembly.GetType("Sza.UiKit.Rows.SettingRow", throwOnError: true)!;

            var cases = new[]
            {
                (Language: "English", Input: "pointer", UiScale: 100, TextScale: 100),
                (Language: "العربية", Input: "pointer", UiScale: 100, TextScale: 100),
                (Language: "Deutsch", Input: "touch", UiScale: 100, TextScale: 100),
            };

            UiMetrics saved = UiProfileManager.Current;
            try
            {
                foreach (var c in cases)
                {
                    var config = new AppConfig
                    {
                        UiLanguage = c.Language,
                        UiInputProfile = c.Input,
                        UiInterfaceScale = c.UiScale,
                        UiTextScale = c.TextScale,
                    };
                    UiProfileManager.Initialize(config);
                    UiProfileManager.Set(UiProfiles.ParseInput(c.Input), c.UiScale, c.TextScale);
                    var host = KitBootstrap.Ensure(config, c.Language);
                    KitBootstrap.NotifyScaleChanged();

                    var facts = new WelcomeFacts(config, Array.Empty<InputLayouts.Installed>(), false, false, false);
                    WizardDialog wizard = WelcomeDialogSpec.BuildWizard(
                        facts, () => false, new DraftValues(),
                        new List<(string, WelcomeSwitch, string?)>(),
                        new Dictionary<string, bool>(StringComparer.Ordinal),
                        _ => { });

                    SettingGroup group = Assert.Single(wizard.Steps[0].Groups);
                    Assert.Equal(GroupFlow.OneColumn, group.Flow);
                    Assert.Equal("", group.Caption);
                    Assert.False(group.Collapsible);

                    InfoSetting[] featureRows = group.Rows.OfType<InfoSetting>().ToArray();
                    Assert.Equal(11, featureRows.Length);
                    foreach (InfoSetting row in featureRows)
                    {
                        Assert.Equal("", row.Caption);
                        Assert.NotNull(row.Value);
                        Assert.False(string.IsNullOrWhiteSpace(row.Value!()));
                    }

                    object view = Activator.CreateInstance(viewType, Hidden, null, new object[] { wizard, host }, null)!;
                    var root = (FrameworkElement)viewType.GetProperty("Content", Hidden)!.GetValue(view)!;
                    root.Measure(new Size(900, 1000));
                    root.Arrange(new Rect(0, 0, 900, 1000));
                    root.UpdateLayout();

                    var rows = FindByTypeName(root, "SettingRow").Take(11).ToArray();
                    Assert.Equal(11, rows.Length);
                    double expectedHeight = rows[0].ActualHeight;
                    Assert.True(expectedHeight > 0);
                    for (int i = 0; i < rows.Length; i++)
                    {
                        // Every feature line stays single-line at 900 px wide (not wrapped at CaptionLimit) with uniform height.
                        TextBox? box = FindFirstVisual<TextBox>(rows[i]);
                        Assert.NotNull(box);
                        Assert.Equal(1, box!.LineCount);
                        Assert.InRange(Math.Abs(rows[i].ActualHeight - expectedHeight), 0, 1.0);
                    }
                }

                // Provable-failable control: a caption-only InfoSetting with the long German line wraps at CaptionLimit.
                var deConfig = new AppConfig { UiLanguage = "Deutsch", UiInputProfile = "touch", UiInterfaceScale = 100, UiTextScale = 100 };
                UiProfileManager.Set(UiProfiles.ParseInput("touch"), 100, 100);
                var deHost = KitBootstrap.Ensure(deConfig, "Deutsch");
                KitBootstrap.NotifyScaleChanged();
                string longDe = Localization.Translate("Deutsch", "Fixes the case when CapsLock was left on");
                var controlWizard = new WizardDialog("welcome-control", "CyrFlip", new[]
                {
                    new WizardStep("w0", "Title", new[]
                    {
                        new SettingGroup("g0", "")
                        {
                            Collapsible = false,
                            Flow = GroupFlow.OneColumn,
                            Rows = new SettingBase[] { new InfoSetting("cap", longDe) },
                        },
                    }),
                }, (_, _) => Task.FromResult(DraftResult.Applied));
                object controlView = Activator.CreateInstance(viewType, Hidden, null, new object[] { controlWizard, deHost }, null)!;
                var controlRoot = (FrameworkElement)viewType.GetProperty("Content", Hidden)!.GetValue(controlView)!;
                controlRoot.Measure(new Size(900, 1000));
                controlRoot.Arrange(new Rect(0, 0, 900, 1000));
                controlRoot.UpdateLayout();
                FrameworkElement controlRow = Assert.Single(FindByTypeName(controlRoot, "SettingRow"));
                TextBlock? captionBlock = FindAllVisuals<TextBlock>(controlRow).FirstOrDefault(tb => tb.Text == longDe);
                Assert.NotNull(captionBlock);
                double limit = (double)controlRow.GetValue((DependencyProperty)settingRowType.GetField("CaptionLimitProperty", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!);
                Assert.True(captionBlock!.MaxWidth <= limit + 0.5);
                Assert.True(captionBlock.ActualHeight > captionBlock.FontSize * 1.8, "Expected caption-only InfoSetting to wrap onto 2+ lines");
            }
            finally
            {
                UiProfileManager.Set(UiProfiles.ParseInput(saved.Touch ? "touch" : "pointer"), (int)Math.Round(saved.InterfaceScale * 100), (int)Math.Round(saved.TextScale * 100));
                KitBootstrap.NotifyScaleChanged();
            }
        });

        [Fact]
        public void StepRailFitsUnderTouchAndHighScaleProfiles() => OnSta(() =>
        {
            UiMetrics saved = UiProfileManager.Current;
            try
            {
                var profiles = new[]
                {
                    (Language: "Русский", Input: "touch", UiScale: 100, TextScale: 100),
                    (Language: "Deutsch", Input: "pointer", UiScale: 200, TextScale: 200),
                };
                foreach (var p in profiles)
                {
                    var cfg = new AppConfig
                    {
                        UiLanguage = p.Language,
                        UiInputProfile = p.Input,
                        UiInterfaceScale = p.UiScale,
                        UiTextScale = p.TextScale,
                    };
                    UiProfileManager.Initialize(cfg);
                    UiProfileManager.Set(UiProfiles.ParseInput(p.Input), p.UiScale, p.TextScale);
                    KitBootstrap.Ensure(cfg, p.Language);
                    KitBootstrap.NotifyScaleChanged();
                    Assert.Equal(Array.Empty<string>(), BrokenWords(p.Language, Translated(p.Language)));
                }
            }
            finally
            {
                UiProfileManager.Set(UiProfiles.ParseInput(saved.Touch ? "touch" : "pointer"), (int)Math.Round(saved.InterfaceScale * 100), (int)Math.Round(saved.TextScale * 100));
                KitBootstrap.NotifyScaleChanged();
            }
        });

        [Fact]
        public void ResetScrollReturnsScrolledDialogToTop() => OnSta(() =>
        {
            const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Type viewType = typeof(KitDialogs).Assembly.GetType("Sza.UiKit.Dialogs.WizardView", throwOnError: true)!;
            Type dialogType = typeof(KitDialogs).Assembly.GetType("Sza.UiKit.Dialogs.KitDialog", throwOnError: true)!;

            var config = new AppConfig { UiLanguage = "Deutsch" };
            var facts = new WelcomeFacts(config, Array.Empty<InputLayouts.Installed>(), false, false, false);
            WizardDialog wizard = WelcomeDialogSpec.BuildWizard(
                facts, () => false, new DraftValues(),
                new List<(string, WelcomeSwitch, string?)>(),
                new Dictionary<string, bool>(StringComparer.Ordinal),
                _ => { });

            var host = KitBootstrap.Ensure(config, "Deutsch");
            object view = Activator.CreateInstance(viewType, Hidden, null, new object[] { wizard, host }, null)!;
            var dialog = (Window)Activator.CreateInstance(dialogType, Hidden, null, new object[] { wizard, view, host }, null)!;
            var content = (FrameworkElement)dialog.Content;
            // Constrain height so the body ScrollViewer has scrollable overflow.
            content.Measure(new Size(900, 260));
            content.Arrange(new Rect(0, 0, 900, 260));
            content.UpdateLayout();

            ScrollViewer? scroll = FindFirstVisual<ScrollViewer>(content);
            Assert.NotNull(scroll);
            Assert.True(scroll!.ScrollableHeight > 0);
            scroll.ScrollToVerticalOffset(scroll.ScrollableHeight);
            content.UpdateLayout();
            Assert.True(scroll.VerticalOffset > 0);

            Assert.True(WizardRailFit.ResetScroll(dialog));
            content.UpdateLayout();
            Assert.Equal(0, scroll.VerticalOffset);

            // A late initial focus asks for a lower control: ignored until the person acts (CYRFLP-0493).
            var lower = FindByTypeName((DependencyObject)scroll.Content, "SettingRow").Last();
            lower.BringIntoView();
            content.UpdateLayout();
            Assert.Equal(0, scroll.VerticalOffset);

            dialog.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
            { RoutedEvent = UIElement.PreviewMouseDownEvent });
            lower.BringIntoView();
            content.UpdateLayout();
            Assert.True(scroll.VerticalOffset > 0);
        });

        [Fact]
        public async Task OpenPageLinksRecordPageAndInvokeCloseCallback()
        {
            var config = new AppConfig { UiLanguage = "English" };
            var facts = new WelcomeFacts(config, Array.Empty<InputLayouts.Installed>(), false, false, false);
            var opened = new List<SettingsPageKey>();
            int closed = 0;

            WizardDialog wizard = WelcomeDialogSpec.BuildWizard(
                facts,
                () => false,
                new DraftValues(),
                new List<(string, WelcomeSwitch, string?)>(),
                new Dictionary<string, bool>(StringComparer.Ordinal),
                page => opened.Add(page),
                () => closed++);

            KitCommand indCmd = Assert.Single(((ActionSetting)wizard.Steps[1].Groups[0].Rows.Single(r => r.Id == "w1.open")).Commands);
            KitCommand convCmd = Assert.Single(((ActionSetting)wizard.Steps[2].Groups[0].Rows.Single(r => r.Id == "w2.open")).Commands);

            await indCmd.Run(null!);
            await convCmd.Run(null!);

            Assert.Equal(new[] { SettingsPageKey.Indicators, SettingsPageKey.Conversions }, opened);
            Assert.Equal(2, closed);
        }

        private static IEnumerable<FrameworkElement> FindByTypeName(DependencyObject node, string typeName)
        {
            if (node is FrameworkElement fe && fe.GetType().Name == typeName)
                yield return fe;
            if (node is System.Windows.Media.Visual visual)
            {
                int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(visual);
                for (int i = 0; i < count; i++)
                    foreach (var found in FindByTypeName(System.Windows.Media.VisualTreeHelper.GetChild(visual, i), typeName))
                        yield return found;
            }
        }

        private static T? FindFirstVisual<T>(DependencyObject node) where T : DependencyObject
        {
            if (node is T match) return match;
            if (node is System.Windows.Media.Visual visual)
            {
                int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(visual);
                for (int i = 0; i < count; i++)
                    if (FindFirstVisual<T>(System.Windows.Media.VisualTreeHelper.GetChild(visual, i)) is T found)
                        return found;
            }
            return null;
        }

        private static IEnumerable<T> FindAllVisuals<T>(DependencyObject node) where T : DependencyObject
        {
            if (node is T match) yield return match;
            if (node is System.Windows.Media.Visual visual)
            {
                int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(visual);
                for (int i = 0; i < count; i++)
                    foreach (var found in FindAllVisuals<T>(System.Windows.Media.VisualTreeHelper.GetChild(visual, i)))
                        yield return found;
            }
        }

        private static Button? FindButton(DependencyObject node, string automationId)
        {
            if (node is Button button && AutomationProperties.GetAutomationId(button) == automationId)
                return button;
            foreach (object child in LogicalTreeHelper.GetChildren(node))
                if (child is DependencyObject next && FindButton(next, automationId) is Button found)
                    return found;
            if (node is System.Windows.Media.Visual visual)
            {
                int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(visual);
                for (int i = 0; i < count; i++)
                    if (FindButton(System.Windows.Media.VisualTreeHelper.GetChild(visual, i), automationId) is Button found)
                        return found;
            }
            return null;
        }

        private static string ButtonText(Button button)
        {
            if (button.Content is string s) return s;
            if (button.Content is DependencyObject d)
            {
                AccessText? at = FindAccessText(d);
                if (at != null) return at.Text;
            }
            return "";
        }

        private static AccessText? FindAccessText(DependencyObject node)
        {
            if (node is AccessText at) return at;
            foreach (object child in LogicalTreeHelper.GetChildren(node))
                if (child is DependencyObject next && FindAccessText(next) is AccessText found)
                    return found;
            return null;
        }

        private static void OnSta(Action check)
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
                    check();
                }
                catch (Exception e) { failure = e; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            Assert.Null(failure);
        }

        private static string[] Translated(string language)
            => Steps.Select(s => Localization.Translate(language, s)).ToArray();

        /// <summary>The words of the step names that the kit's rail cannot hold on one line. The kit wraps a name
        /// between words (Sza.UiKit 0.18.2), so only such a word is cut.</summary>
        private static string[] BrokenWords(string language, string[] captions)
        {
            var spec = new WizardDialog("welcome-dialog", "CyrFlip",
                captions.Select((c, i) => new WizardStep("welcome." + i, c, new[]
                {
                    new SettingGroup("w" + i + ".group", "") { Collapsible = false, Rows = new SettingBase[] { new InfoSetting("w" + i + ".row", c) } },
                })).ToArray(),
                (_, _) => Task.FromResult(DraftResult.Applied));

            const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Type type = typeof(KitDialogs).Assembly.GetType("Sza.UiKit.Dialogs.WizardView", throwOnError: true)!;
            object view = Activator.CreateInstance(type, Hidden, null,
                new object[] { spec, KitBootstrap.Ensure(language: language) }, null)!;
            var root = (FrameworkElement)type.GetProperty("Content", Hidden)!.GetValue(view)!;

            // Every step done: each row then also carries its glyph, the narrowest a name ever gets.
            object done = type.GetField("_doneSteps", Hidden)!.GetValue(view)!;
            for (int i = 0; i < captions.Length; i++) done.GetType().GetMethod("Add")!.Invoke(done, new object[] { i });
            type.GetMethod("RebuildRail", Hidden)!.Invoke(view, null);
            root.Measure(new Size(1200, 800));
            root.Arrange(new Rect(0, 0, 1200, 800));

            var rail = (Panel)type.GetField("_railPanel", Hidden)!.GetValue(view)!;
            var rows = rail.Children.OfType<Grid>()
                .Where(g => AutomationProperties.GetAutomationId(g).StartsWith("step:", StringComparison.Ordinal)).ToArray();
            Assert.Equal(captions.Length, rows.Length);

            var broken = new List<string>();
            foreach (Grid row in rows)
            {
                TextBlock label = row.Children.OfType<TextBlock>().Single();
                Assert.Equal(TextWrapping.Wrap, label.TextWrapping);
                double room = row.ColumnDefinitions[1].ActualWidth;
                Assert.True(room > 0);
                foreach (string word in label.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    var probe = new FormattedText(word, CultureInfo.CurrentUICulture, label.FlowDirection,
                        new Typeface(label.FontFamily, label.FontStyle, FontWeights.SemiBold, label.FontStretch),
                        label.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(label).PixelsPerDip);
                    if (probe.Width > room + 0.5) broken.Add(word);
                }
            }
            return broken.ToArray();
        }
    }
}
