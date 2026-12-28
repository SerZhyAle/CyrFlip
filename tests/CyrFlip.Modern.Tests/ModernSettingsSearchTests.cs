using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CyrFlip.Modern.Host;
using CyrFlip.Modern.Ui;
using Sza.UiKit.Model;
using Sza.UiKit.Shell;
using Xunit;

namespace CyrFlip.Modern.Tests
{
    public sealed class ModernSettingsSearchTests
    {
        private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        [Fact]
        public void SearchMatchesEnglishSourceCaptionsInNonEnglishLanguages()
        {
            var ru = new CyrFlipKitHost("Русский");
            string themeCaptionRu = Localization.Translate("Русский", "Theme:");
            string themeHintRu = Localization.Translate("Русский", "“Same as Windows” - CyrFlip is light or dark with Windows and follows it when it switches, without a restart. Windows contrast themes always take precedence over this setting. The layout marker at the cursor and caret does not change with the theme: its colour names the layout.");
            Assert.NotEqual("Theme:", themeCaptionRu);
            Assert.True(ru.SearchMatches("theme", themeCaptionRu, themeHintRu, Array.Empty<string>()));
            Assert.True(ru.SearchMatches("тема", themeCaptionRu, themeHintRu, Array.Empty<string>()));
            Assert.True(ru.SearchMatches("dark theme", themeCaptionRu, themeHintRu, Array.Empty<string>()));
            Assert.False(ru.SearchMatches("nonexistent-xyz", themeCaptionRu, themeHintRu, Array.Empty<string>()));

            string clipCaptionRu = Localization.Translate("Русский", "Clipboard history");
            Assert.True(ru.SearchMatches("clipboard", clipCaptionRu, "", Array.Empty<string>()));

            string shotCaptionRu = Localization.Translate("Русский", "Screen region capture");
            Assert.True(ru.SearchMatches("region", shotCaptionRu, "", Array.Empty<string>()));
            Assert.True(ru.SearchMatches("screenshots", Localization.Translate("Русский", "Screenshots"), "", Array.Empty<string>()));

            var uk = new CyrFlipKitHost("Українська");
            Assert.True(uk.SearchMatches("theme", Localization.Translate("Українська", "Theme:"), "", Array.Empty<string>()));

            var de = new CyrFlipKitHost("Deutsch");
            Assert.True(de.SearchMatches("theme", Localization.Translate("Deutsch", "Theme:"), "", Array.Empty<string>()));

            var en = new CyrFlipKitHost("English");
            Assert.True(en.SearchMatches("theme", "Theme:", "", Array.Empty<string>()));
            Assert.False(en.SearchMatches("тема", "Theme:", "", Array.Empty<string>()));
        }

        [Fact]
        public void SettingsSearchDeduplicatesEntriesHidesRepeatedPageDetailMatchesEnglishAndHighlightsTargetRow()
        {
            ModernTestHelpers.RunOnSta(() =>
            {
                using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
                var config = new AppConfig { UiLanguage = "Русский" };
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
                    ToolWindowHostBridge.AttachHideGroupRowCounts(window);
                    SettingsSearchEnhancements.Attach(window);
                    window.Show();
                    PumpDispatcher(DispatcherPriority.Loaded);

                    Control searchBox = (Control)typeof(KitWindow).GetProperty("SearchBoxControl", AnyInstance)!.GetValue(window)!;
                    ListBox rail = (ListBox)typeof(KitWindow).GetProperty("Rail", AnyInstance)!.GetValue(window)!;
                    PropertyInfo textProp = searchBox.GetType().GetProperty("Text", AnyInstance)!;

                    // 1. English word "theme" finds the Russian "Тема:" setting.
                    textProp.SetValue(searchBox, "theme");
                    RowSnapshot[] themeHits = ReadHits(rail);
                    Assert.Contains(themeHits, h => h.RowId == "setting.theme" && h.PageId == "General");

                    // 2. "CapsLock" lists "Исправить CapsLock" once and never repeats a page caption on line 2.
                    textProp.SetValue(searchBox, "CapsLock");
                    RowSnapshot[] capsHits = ReadHits(rail);
                    Assert.Equal(1, capsHits.Count(h => h.Caption == Localization.Translate("Русский", "Case flip")));
                    AssertNoRepeatedPageDetail(capsHits);

                    // 3. "буфер обмена" lists each screenshot setting once and never repeats a page caption on line 2.
                    textProp.SetValue(searchBox, "буфер обмена");
                    RowSnapshot[] clipHits = ReadHits(rail);
                    string regionCaption = Localization.Translate("Русский", "Screen region capture");
                    string fullCaption = Localization.Translate("Русский", "Full screen capture");
                    Assert.Equal(1, clipHits.Count(h => h.PageId == "Graphics" && h.Caption == regionCaption));
                    Assert.Equal(1, clipHits.Count(h => h.PageId == "Graphics" && h.Caption == fullCaption));
                    AssertNoRepeatedPageDetail(clipHits);

                    // 3b. "История буфера" lists the clipboard-history checkbox/chord pair once.
                    string historyCaption = Localization.Translate("Русский", "Clipboard history");
                    textProp.SetValue(searchBox, historyCaption);
                    RowSnapshot[] historyHits = ReadHits(rail);
                    Assert.Equal(1, historyHits.Count(h => h.PageId == "Clipboard" && h.GroupId == "clipboard/window"
                        && h.Caption == historyCaption));
                    AssertNoRepeatedPageDetail(historyHits);

                    // 4. "раскладк" shows no repeated page caption ("Языки Windows" / "Языки Windows", etc.).
                    textProp.SetValue(searchBox, "раскладк");
                    RowSnapshot[] layoutHits = ReadHits(rail);
                    Assert.Contains(layoutHits, h => h.IsPageHit && h.PageId == "WindowsLanguages");
                    AssertNoRepeatedPageDetail(layoutHits);

                    // 5. Selecting a row hit jumps, expands if collapsed, and shows a temporary non-hit-testable highlight.
                    textProp.SetValue(searchBox, "setting-none");
                    textProp.SetValue(searchBox, "перебора");
                    RowSnapshot toggleHit = ReadHits(rail).Single(h => h.RowId == "setting.toggle-chord");
                    MethodInfo activateMethod = rail.GetType().GetMethod("Activate", AnyInstance)!;
                    activateMethod.Invoke(rail, new[] { toggleHit.RawRow });
                    PumpDispatcher(DispatcherPriority.ContextIdle);
                    window.UpdateLayout();

                    Assert.Equal("WindowsLanguages", window.CurrentPageId);
                    Assert.True(SettingsSearchEnhancements.HasActiveHighlight(window));

                    Border highlight = FindHighlight(window);
                    Assert.False(highlight.IsHitTestVisible);
                    Assert.True(
                        (highlight.Background is SolidColorBrush bg && bg.Color.A > 0)
                        || (highlight.BorderBrush is SolidColorBrush br && br.Color.A > 0 && highlight.BorderThickness.Left > 0));
                }
                finally
                {
                    window.Close();
                }
            });
        }

        private readonly struct RowSnapshot
        {
            public RowSnapshot(object rawRow, string pageId, string groupId, string rowId, string caption, string detailText)
            {
                RawRow = rawRow;
                PageId = pageId;
                GroupId = groupId;
                RowId = rowId;
                Caption = caption;
                DetailText = detailText;
            }

            public object RawRow { get; }
            public string PageId { get; }
            public string GroupId { get; }
            public string RowId { get; }
            public string Caption { get; }
            public string DetailText { get; }
            public bool IsPageHit => string.IsNullOrEmpty(RowId) && string.IsNullOrEmpty(GroupId);
        }

        private static RowSnapshot[] ReadHits(ListBox rail)
        {
            var result = new List<RowSnapshot>();
            if (rail.ItemsSource is not IEnumerable items) return result.ToArray();
            foreach (object? item in items)
            {
                if (item == null) continue;
                Type rt = item.GetType();
                if (!string.Equals(rt.GetProperty("Kind", AnyInstance)?.GetValue(item)?.ToString(), "Hit", StringComparison.Ordinal))
                    continue;
                object? hit = rt.GetProperty("Hit", AnyInstance)?.GetValue(item);
                Type? ht = hit?.GetType();
                result.Add(new RowSnapshot(
                    item,
                    ht?.GetProperty("PageId", AnyInstance)?.GetValue(hit) as string ?? "",
                    ht?.GetProperty("GroupId", AnyInstance)?.GetValue(hit) as string ?? "",
                    ht?.GetProperty("RowId", AnyInstance)?.GetValue(hit) as string ?? "",
                    rt.GetProperty("Caption", AnyInstance)?.GetValue(item) as string ?? "",
                    rt.GetProperty("DetailText", AnyInstance)?.GetValue(item) as string ?? ""));
            }
            return result.ToArray();
        }

        private static void AssertNoRepeatedPageDetail(RowSnapshot[] hits)
        {
            foreach (RowSnapshot hit in hits)
            {
                if (hit.IsPageHit)
                    Assert.True(string.IsNullOrEmpty(hit.DetailText), $"{hit.PageId}: unexpected detail '{hit.DetailText}'");
                else if (!string.IsNullOrEmpty(hit.DetailText))
                    Assert.NotEqual(hit.Caption.Trim(), hit.DetailText.Trim(), StringComparer.CurrentCultureIgnoreCase);
            }
        }

        private static Border FindHighlight(DependencyObject root)
        {
            var queue = new Queue<DependencyObject>();
            queue.Enqueue(root);
            while (queue.Count > 0)
            {
                DependencyObject current = queue.Dequeue();
                int count = VisualTreeHelper.GetChildrenCount(current);
                for (int i = 0; i < count; i++)
                {
                    DependencyObject child = VisualTreeHelper.GetChild(current, i);
                    if (child is Border b && b.Name == SettingsSearchEnhancements.HighlightElementName)
                        return b;
                    queue.Enqueue(child);
                }
            }
            throw new Xunit.Sdk.XunitException("Highlight Border not found.");
        }

        [Theory]
        [InlineData("Deutsch", "touch")]
        [InlineData("Deutsch", "pointer")]
        [InlineData("Français", "pointer")]
        public void SettingsSearchPlaceholderFitsWithoutClippingInLongLocales(string language, string inputProfile)
        {
            ModernTestHelpers.RunOnSta(() =>
            {
                using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
                var config = new AppConfig { UiLanguage = language, UiInputProfile = inputProfile };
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
                    ToolWindowHostBridge.AttachHideGroupRowCounts(window);
                    SettingsSearchEnhancements.Attach(window);
                    window.Show();
                    PumpDispatcher(DispatcherPriority.Loaded);
                    window.UpdateLayout();
                    PumpDispatcher(DispatcherPriority.ContextIdle);
                    window.UpdateLayout();

                    Control searchBox = (Control)typeof(KitWindow).GetProperty("SearchBoxControl", AnyInstance)!.GetValue(window)!;
                    string prompt = (string)searchBox.GetType().GetProperty("Prompt", AnyInstance)!.GetValue(searchBox)!;
                    TextBlock promptBlock = FindPromptTextBlock(searchBox, prompt);

                    var typeface = new Typeface(promptBlock.FontFamily, promptBlock.FontStyle, promptBlock.FontWeight, promptBlock.FontStretch);
                    double pixelsPerDip = VisualTreeHelper.GetDpi(promptBlock).PixelsPerDip;
                    var formatted = new FormattedText(
                        prompt,
                        CultureInfo.CurrentUICulture,
                        promptBlock.FlowDirection,
                        typeface,
                        promptBlock.FontSize,
                        promptBlock.Foreground ?? Brushes.Black,
                        pixelsPerDip);

                    Assert.True(
                        promptBlock.ActualWidth >= formatted.WidthIncludingTrailingWhitespace,
                        $"{language}/{inputProfile}: prompt '{prompt}' needs {formatted.WidthIncludingTrailingWhitespace:F1} DIP, got {promptBlock.ActualWidth:F1} DIP.");
                }
                finally
                {
                    window.Close();
                }
            });
        }

        private static TextBlock FindPromptTextBlock(DependencyObject root, string prompt)
        {
            var queue = new Queue<DependencyObject>();
            queue.Enqueue(root);
            while (queue.Count > 0)
            {
                DependencyObject current = queue.Dequeue();
                int count = VisualTreeHelper.GetChildrenCount(current);
                for (int i = 0; i < count; i++)
                {
                    DependencyObject child = VisualTreeHelper.GetChild(current, i);
                    if (child is TextBlock tb && string.Equals(tb.Text, prompt, StringComparison.Ordinal))
                        return tb;
                    queue.Enqueue(child);
                }
            }
            throw new Xunit.Sdk.XunitException($"Prompt TextBlock '{prompt}' not found.");
        }

        private static void PumpDispatcher(DispatcherPriority priority)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(priority, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }
    }
}
