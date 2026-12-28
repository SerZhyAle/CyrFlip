using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CyrFlip.Modern.Host;
using CyrFlip.Modern.Ui;
using Sza.UiKit.Dialogs;
using Sza.UiKit.Model;
using Xunit;

namespace CyrFlip.Modern.Tests
{
    public sealed class ModernLayoutConversionDialogTests
    {
        private static readonly List<InputLayouts.Installed> RuThenEn = new List<InputLayouts.Installed>
        {
            new InputLayouts.Installed { Klid = "00000419", LanguageName = "русский (Россия)", DisplayName = "Русская" },
            new InputLayouts.Installed { Klid = "00000409", LanguageName = "English (United States)", DisplayName = "US" },
        };

        private static readonly List<InputLayouts.Installed> EnThenRu = new List<InputLayouts.Installed>
        {
            new InputLayouts.Installed { Klid = "00000409", LanguageName = "English (United States)", DisplayName = "US" },
            new InputLayouts.Installed { Klid = "00000419", LanguageName = "русский (Россия)", DisplayName = "Русская" },
        };

        [Fact]
        public void ResolveInitialPairPicksTwoDifferentLayoutsForNewRowsAndPreservesExisting()
        {
            var ruEnItems = new[] { new ChoiceItem("00000419", "RU"), new ChoiceItem("00000409", "EN") };
            Assert.Equal(("00000419", "00000409"), LayoutConversionDialogSpec.ResolveInitialPair(ruEnItems, null));

            var enRuItems = new[] { new ChoiceItem("00000409", "EN"), new ChoiceItem("00000419", "RU") };
            Assert.Equal(("00000409", "00000419"), LayoutConversionDialogSpec.ResolveInitialPair(enRuItems, null));

            var single = new[] { new ChoiceItem("00000419", "RU") };
            Assert.Equal(("00000419", "00000419"), LayoutConversionDialogSpec.ResolveInitialPair(single, null));

            Assert.Equal(("", ""), LayoutConversionDialogSpec.ResolveInitialPair(Array.Empty<ChoiceItem>(), null));

            var existing = new LayoutConversionProfile { SourceKlid = "00000415", TargetKlid = "00000419", Hotkey = "Ctrl+Shift+F9" };
            Assert.Equal(("00000415", "00000419"), LayoutConversionDialogSpec.ResolveInitialPair(ruEnItems, existing));

            var targetOnly = new LayoutConversionProfile { SourceKlid = "", TargetKlid = "00000419" };
            Assert.Equal(("00000409", "00000419"), LayoutConversionDialogSpec.ResolveInitialPair(ruEnItems, targetOnly));

            var sourceOnly = new LayoutConversionProfile { SourceKlid = "00000419", TargetKlid = "" };
            Assert.Equal(("00000419", "00000409"), LayoutConversionDialogSpec.ResolveInitialPair(ruEnItems, sourceOnly));
        }

        [Fact]
        public void BuildDialogUsesTwoDistinctDefaultsAndHeaderlessNonCollapsibleGroup()
        {
            EditorDialog created = LayoutConversionDialogSpec.Build(RuThenEn, null, "Russian");
            Assert.Equal(LayoutConversionDialogSpec.DialogId, created.Id);
            Assert.Equal(Localization.Translate("Russian", "New layout conversion"), created.Title);
            SettingGroup group = Assert.Single(created.Groups);
            Assert.Equal("", group.Caption);
            Assert.False(group.Collapsible);
            Assert.False(group.ShowRowCount);

            var src = (ChoiceSetting)group.Rows.Single(r => r.Id == "source");
            var dst = (ChoiceSetting)group.Rows.Single(r => r.Id == "target");
            Assert.Equal("00000419", src.Read());
            Assert.Equal("00000409", dst.Read());

            var existing = new LayoutConversionProfile { SourceKlid = "00000415", TargetKlid = "00000419", Hotkey = "Ctrl+Shift+F10" };
            EditorDialog edited = LayoutConversionDialogSpec.Build(EnThenRu, existing, "Russian");
            Assert.Equal(Localization.Translate("Russian", "Edit layout conversion"), edited.Title);
            SettingGroup editGroup = Assert.Single(edited.Groups);
            Assert.Equal("", editGroup.Caption);
            Assert.False(editGroup.Collapsible);
            Assert.False(editGroup.ShowRowCount);
            Assert.Equal("00000415", ((ChoiceSetting)editGroup.Rows.Single(r => r.Id == "source")).Read());
            Assert.Equal("00000419", ((ChoiceSetting)editGroup.Rows.Single(r => r.Id == "target")).Read());
        }

        [Fact]
        public void DialogCollapsesGroupHeaderAndClearsStaleShortcutErrorWhenValidChordIsPressed() => OnSta(() =>
        {
            const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Type viewType = typeof(KitDialogs).Assembly.GetType("Sza.UiKit.Dialogs.EditorView", throwOnError: true)!;
            Type dialogType = typeof(KitDialogs).Assembly.GetType("Sza.UiKit.Dialogs.KitDialog", throwOnError: true)!;

            var host = KitBootstrap.Ensure(language: "Russian");
            EditorDialog spec = LayoutConversionDialogSpec.Build(RuThenEn, null, "Russian");
            object view = Activator.CreateInstance(viewType, Hidden, null, new object[] { spec, host }, null)!;
            var dialog = (Window)Activator.CreateInstance(dialogType, Hidden, null, new object[] { spec, view, host }, null)!;
            viewType.GetMethod("Opened", Hidden)!.Invoke(view, new object[] { dialog });

            var content = (FrameworkElement)dialog.Content;
            content.Measure(new Size(800, 600));
            content.Arrange(new Rect(0, 0, 800, 600));
            content.UpdateLayout();

            // Defect 2: group header band stays collapsed.
            FrameworkElement? header = FindVisualByName(content, "PART_Header");
            Assert.NotNull(header);
            Assert.Equal(Visibility.Collapsed, header!.Visibility);

            // CYRFLP-0334: the two rendered layout dropdowns actually select two different layouts.
            ComboBox[] combos = FindAllOfType<ComboBox>(content).ToArray();
            Assert.Equal(2, combos.Length);
            string? selectedSource = combos[0].SelectedValue as string ?? (combos[0].SelectedItem as ChoiceItem)?.Id;
            string? selectedTarget = combos[1].SelectedValue as string ?? (combos[1].SelectedItem as ChoiceItem)?.Id;
            Assert.Equal("00000419", selectedSource);
            Assert.Equal("00000409", selectedTarget);
            Assert.NotEqual(selectedSource, selectedTarget);

            // Trigger real validation refusal via OK answer while shortcut is empty.
            PropertyInfo lineTextProp = dialogType.GetProperty("LineText", Hidden)!;
            MethodInfo showLineMethod = dialogType.GetMethod("ShowLine", Hidden, null, new[] { typeof(string), typeof(Tone) }, null)!;
            var answers = (IReadOnlyList<DialogAnswer>)viewType.GetProperty("Answers", Hidden)!.GetValue(view)!;
            DialogAnswer okAnswer = answers.Single(a => a.Role == AnswerRole.Affirmative);
            var answerTask = (Task<DialogOutcome?>)viewType.GetMethod("AnswerAsync", Hidden)!.Invoke(view, new object[] { okAnswer })!;
            Assert.Null(answerTask.GetAwaiter().GetResult());

            string staleMsg = Localization.Translate("Russian", "Set a shortcut first.");
            Assert.Equal(staleMsg, (string?)lineTextProp.GetValue(dialog));

            // Wire the production host bridge helper (returns true only when kit members and ShortcutRowModel match).
            Assert.True(ToolWindowHostBridge.WireClearStaleShortcutError(dialog, staleMsg));

            object shortcutModel = FindDataContextByTypeName(content, "Sza.UiKit.Rows.ShortcutRowModel")!;
            Assert.NotNull(shortcutModel);
            Type modelType = shortcutModel.GetType();
            modelType.GetMethod("BeginCapture", Hidden)!.Invoke(shortcutModel, null);
            Assert.Equal(staleMsg, (string?)lineTextProp.GetValue(dialog));

            // Pressing a valid chord clears the stale "Set a shortcut first." banner immediately.
            var chord = new KeyChord { VirtualKey = 0x78, Control = true, Shift = true }; // Ctrl+Shift+F9
            modelType.GetMethod("TakeChord", Hidden)!.Invoke(shortcutModel, new object[] { chord });
            Assert.Equal("", (string?)lineTextProp.GetValue(dialog));

            // Unrelated error messages (for example identical layouts) stay intact when a chord is pressed.
            string layoutErr = Localization.Translate("Russian", "The source and target layouts must be different.");
            showLineMethod.Invoke(dialog, new object[] { layoutErr, Tone.Danger });
            modelType.GetMethod("BeginCapture", Hidden)!.Invoke(shortcutModel, null);
            modelType.GetMethod("TakeChord", Hidden)!.Invoke(shortcutModel, new object[] { chord });
            Assert.Equal(layoutErr, (string?)lineTextProp.GetValue(dialog));
        });

        private static IEnumerable<T> FindAllOfType<T>(DependencyObject root) where T : DependencyObject
        {
            var queue = new Queue<DependencyObject>();
            queue.Enqueue(root);
            while (queue.Count > 0)
            {
                DependencyObject current = queue.Dequeue();
                if (current is T match)
                    yield return match;
                int count = VisualTreeHelper.GetChildrenCount(current);
                for (int i = 0; i < count; i++)
                    queue.Enqueue(VisualTreeHelper.GetChild(current, i));
            }
        }

        private static FrameworkElement? FindVisualByName(DependencyObject root, string name)
        {
            var queue = new Queue<DependencyObject>();
            queue.Enqueue(root);
            while (queue.Count > 0)
            {
                DependencyObject current = queue.Dequeue();
                if (current is FrameworkElement fe && string.Equals(fe.Name, name, StringComparison.Ordinal))
                    return fe;
                int count = VisualTreeHelper.GetChildrenCount(current);
                for (int i = 0; i < count; i++)
                    queue.Enqueue(VisualTreeHelper.GetChild(current, i));
            }
            return null;
        }

        private static object? FindDataContextByTypeName(DependencyObject root, string fullName)
        {
            var queue = new Queue<DependencyObject>();
            queue.Enqueue(root);
            while (queue.Count > 0)
            {
                DependencyObject current = queue.Dequeue();
                if (current is FrameworkElement fe && fe.DataContext != null
                    && string.Equals(fe.DataContext.GetType().FullName, fullName, StringComparison.Ordinal))
                    return fe.DataContext;
                int count = VisualTreeHelper.GetChildrenCount(current);
                for (int i = 0; i < count; i++)
                    queue.Enqueue(VisualTreeHelper.GetChild(current, i));
            }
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
    }
}
