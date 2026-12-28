using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using CyrFlip.Modern.Host;
using CyrFlip.Modern.Ui;
using Sza.UiKit.Dialogs;
using Sza.UiKit.Model;
using Xunit;

namespace CyrFlip.Modern.Tests
{
    /// <summary>
    /// The startup settings-restore question keeps its three answer buttons on one row in all 13
    /// UI languages and gives the two refusal answers distinct glyphs (CYRFLP-0310). Built and
    /// laid out off screen; no window is opened.
    /// </summary>
    public class ModernBackupRestoreDialogTests
    {
        private const string SampleDate = "16.12.2026 22:42";

        [Fact]
        public void AllThirteenLanguagesFitButtonsOnOneRow() => OnSta(() =>
        {
            foreach (string language in Localization.Names)
            {
                QuestionDialog spec = BackupRestoreDialogSpec.Build(language, SampleDate);
                Assert.Equal(DialogWidth.Medium, spec.Width);
                Assert.Equal(1, MeasureButtonRows(language, spec));
            }
        });

        // The guard can fail: a dialog too narrow for the three Russian buttons wraps them onto two rows. The width
        // is below the kit's narrow 400 px on purpose: at 100% DPI the buttons fit that one with 2 px to spare.
        [Fact]
        public void NarrowDialogWrapsRussianButtons() => OnSta(() =>
        {
            string russian = Localization.Names.Single(n => Localization.Translate(n, "Restore") == "Восстановить");
            QuestionDialog spec = BackupRestoreDialogSpec.Build(russian, SampleDate);
            Assert.True(MeasureButtonRows(russian, spec, width: 320) > 1);
        });

        [Fact]
        public void RefusalAnswersHaveDistinctGlyphs()
        {
            QuestionDialog spec = BackupRestoreDialogSpec.Build("English", SampleDate);
            Assert.Equal(3, spec.Answers.Length);
            DialogAnswer notNow = spec.Answers.Single(a => a.Id == "cancel");
            DialogAnswer startFresh = spec.Answers.Single(a => a.Id == "no");
            DialogAnswer restore = spec.Answers.Single(a => a.Id == "yes");
            Assert.Equal(AppGlyphs.Cancel, notNow.Glyph);
            Assert.Equal(AppGlyphs.Reset, startFresh.Glyph);
            Assert.Equal(AppGlyphs.Confirm, restore.Glyph);
            Assert.NotEqual(notNow.Glyph, startFresh.Glyph);
            Assert.True(notNow.IsDefault);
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

        private static int MeasureButtonRows(string language, QuestionDialog spec, double? width = null)
        {
            const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            MethodInfo build = typeof(KitDialogs).GetMethod("Build", Hidden)!;
            var dialog = (Window)build.Invoke(null, new object[] { spec, KitBootstrap.Ensure(language: language) })!;
            if (width != null) dialog.Width = width.Value;
            var root = (FrameworkElement)dialog.Content;
            root.Measure(new Size(dialog.Width, 800));
            root.Arrange(new Rect(0, 0, dialog.Width, root.DesiredSize.Height));

            object answerBar = dialog.GetType().GetField("_answerBar", Hidden)!.GetValue(dialog)!;
            var endPanel = (Panel)answerBar.GetType().GetField("_endPanel", Hidden)!.GetValue(answerBar)!;
            Assert.Equal(3, endPanel.Children.Count);
            foreach (UIElement child in endPanel.Children)
                Assert.True(child.DesiredSize.Width > 0, language + ": button measured zero width");

            double[] distinctRows = endPanel.Children.Cast<UIElement>()
                .Select(c => Math.Round(c.TranslatePoint(new Point(0, 0), endPanel).Y, 1))
                .Distinct()
                .ToArray();
            return distinctRows.Length;
        }
    }
}
