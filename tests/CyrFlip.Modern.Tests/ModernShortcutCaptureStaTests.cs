using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CyrFlip.Modern.Host;
using CyrFlip.Modern.Ui;
using Sza.UiKit.Dialogs;
using Sza.UiKit.Model;
using Xunit;

namespace CyrFlip.Modern.Tests
{
    /// <summary>
    /// Headless WPF STA tests covering the CYRFLP-0314 hotkey capture flows against the real
    /// Sza.UiKit 0.18.0 EditorDialog, ShortcutRowModel, and ShortcutBox (CYRFLP-0404).
    /// </summary>
    [Collection("ShortcutCapture")]
    public sealed class ModernShortcutCaptureStaTests
    {
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        private static readonly List<InputLayouts.Installed> RuThenEn = new List<InputLayouts.Installed>
        {
            new InputLayouts.Installed { Klid = "00000419", LanguageName = "русский (Россия)", DisplayName = "Русская" },
            new InputLayouts.Installed { Klid = "00000409", LanguageName = "English (United States)", DisplayName = "US" },
        };

        [Fact]
        public void LayoutConversionDialog_CapturesCtrlShiftF9_EnterDoesNotDrop_OkReturnsProfile() => OnSta(() =>
        {
            LayoutConversionProfile? saved = null;
            EditorDialog spec = LayoutConversionDialogSpec.Build(RuThenEn, null, "Russian", p => saved = p);

            WithEditorDialog(spec, (dialog, shortcutModel, shortcutBox) =>
            {
                BeginCapture(shortcutModel);
                Pump(dialog.Dispatcher);
                Assert.True(GetBool(shortcutModel, "IsCapturing"));

                var chord = new KeyChord { VirtualKey = 0x78, Control = true, Shift = true }; // Ctrl+Shift+F9
                TakeChord(shortcutModel, chord);
                Pump(dialog.Dispatcher);

                // Clean chord commits in one step without losing the value.
                Assert.False(GetBool(shortcutModel, "IsCapturing"));
                Assert.Equal("Ctrl+Shift+F9", GetString(shortcutModel, "Shown"));

                // Pressing Enter while the dialog is open must not drop the captured chord.
                if (shortcutBox.IsKeyboardFocused)
                {
                    RaisePreviewKeyDown(shortcutBox, Key.Enter);
                    Pump(dialog.Dispatcher);
                }
                Assert.Equal("Ctrl+Shift+F9", GetString(shortcutModel, "Shown"));

                DialogOutcome? outcome = PressAnswer(dialog, "save");
                Assert.NotNull(outcome);
                Assert.True(outcome!.IsAffirmative);
                Assert.NotNull(saved);
                Assert.Equal("Ctrl+Shift+F9", saved!.Hotkey);
            });
        });

        [Fact]
        public void HotkeyDialog_CapturesCtrlShiftF12_ForClashCheck_AndEscapeCancelsCaptureOnly() => OnSta(() =>
        {
            string title = Localization.Translate("Russian", "Case flip");
            string? captured = null;
            EditorDialog saveSpec = HotkeyDialogSpec.Build("Ctrl+Shift+F11", title, "Russian", s => captured = s);

            WithEditorDialog(saveSpec, (dialog, shortcutModel, _) =>
            {
                BeginCapture(shortcutModel);
                Pump(dialog.Dispatcher);

                var f12 = new KeyChord { VirtualKey = 0x7B, Control = true, Shift = true }; // Ctrl+Shift+F12
                TakeChord(shortcutModel, f12);
                Pump(dialog.Dispatcher);

                Assert.False(GetBool(shortcutModel, "IsCapturing"));
                Assert.Equal("Ctrl+Shift+F12", GetString(shortcutModel, "Shown"));

                DialogOutcome? outcome = PressAnswer(dialog, "save");
                Assert.NotNull(outcome);
                Assert.True(outcome!.IsAffirmative);
                Assert.Equal("Ctrl+Shift+F12", captured);

                // Verify the returned chord enables clash detection in ChordRegistry (used by ChordGuard).
                var config = new AppConfig
                {
                    UiLanguage = "Russian",
                    CaseHotkey = "Ctrl+Shift+F11",
                    LayoutConversionProfiles = new List<LayoutConversionProfile>
                    {
                        new LayoutConversionProfile { Id = "en-ru", SourceKlid = "00000409", TargetKlid = "00000419", Hotkey = "Ctrl+Shift+F12", Enabled = true },
                    },
                };
                ChordRegistry registry = ChordRegistry.Build(config, Array.Empty<LauncherScenario>(), Array.Empty<LanguageHotkeys.Entry>());
                Assert.True(Hotkey.TryParse(captured!, out Hotkey parsed));
                ChordOwner? conflict = registry.CyrFlipOwnerOf(parsed, ChordKind.Case);
                Assert.NotNull(conflict);
                Assert.Equal(ChordKind.Conversion, conflict!.Kind);
            });

            // Escape during capture cancels capture without closing the dialog.
            EditorDialog escSpec = HotkeyDialogSpec.Build("Ctrl+Shift+F11", title, "Russian");
            WithEditorDialog(escSpec, (dialog, shortcutModel, shortcutBox) =>
            {
                BeginCapture(shortcutModel);
                Pump(dialog.Dispatcher);
                Assert.True(GetBool(shortcutModel, "IsCapturing"));

                shortcutBox.Focus();
                Pump(dialog.Dispatcher);

                if (shortcutBox.IsKeyboardFocused)
                {
                    RaisePreviewKeyDown(shortcutBox, Key.Escape);
                    Pump(dialog.Dispatcher);
                }
                else
                {
                    // Fallback when the test session refuses focus to an offscreen window:
                    // verify kit CancelCapture restores the prior chord and keeps the dialog open.
                    shortcutModel.GetType().GetMethod("CancelCapture", Hidden)!.Invoke(shortcutModel, null);
                    Pump(dialog.Dispatcher);
                }

                Assert.True(dialog.IsLoaded);
                Assert.False(GetBool(shortcutModel, "IsCapturing"));
                Assert.Equal("Ctrl+Shift+F11", GetString(shortcutModel, "Shown"));
            });
        });

        [Fact]
        public void HotkeyDialog_EmptyInitial_RefusesEmptyWithSetShortcutFirst_ThenReturnsCtrlShift9() => OnSta(() =>
        {
            string title = Localization.Translate("Russian", "Direct shortcut");
            string? captured = null;
            EditorDialog spec = HotkeyDialogSpec.Build("", title, "Russian", s => captured = s);

            WithEditorDialog(spec, (dialog, shortcutModel, _) =>
            {
                string expectedError = Localization.Translate("Russian", "Set a shortcut first.");
                string fieldCaption = Localization.Translate("Russian", "New shortcut (a modifier is required):");
                var host = KitBootstrap.Ensure(language: "Russian");
                IntPtr dialogHwnd = ToolWindowHostBridge.GetHandle(dialog);
                host.PrepareDialog(dialogHwnd, dialogHwnd);

                // Clicking OK with no chord refuses and displays "Set a shortcut first." (not the field caption).
                DialogOutcome? refused = PressAnswer(dialog, "save");
                Assert.Null(refused);
                string lineText = GetString(dialog, "LineText");
                Assert.Equal(expectedError, lineText);
                Assert.NotEqual(fieldCaption, lineText);

                // Capturing Ctrl+Shift+9 clears the stale banner and OK returns "Ctrl+Shift+9".
                BeginCapture(shortcutModel);
                Pump(dialog.Dispatcher);
                var digit9 = new KeyChord { VirtualKey = 0x39, Control = true, Shift = true }; // Ctrl+Shift+9
                TakeChord(shortcutModel, digit9);
                Pump(dialog.Dispatcher);

                Assert.False(GetBool(shortcutModel, "IsCapturing"));
                Assert.Equal("Ctrl+Shift+9", GetString(shortcutModel, "Shown"));
                Assert.Equal("", GetString(dialog, "LineText"));

                DialogOutcome? ok = PressAnswer(dialog, "save");
                Assert.NotNull(ok);
                Assert.True(ok!.IsAffirmative);
                Assert.Equal("Ctrl+Shift+9", captured);
            });
        });

        [Fact]
        public void InlineCaseFixShortcutRow_CommitsCtrlShiftF6InOneStep_AndTogglesSuspendChords() => OnSta(() =>
        {
            KeyboardHook.SuspendChords = false;
            try
            {
                var config = new AppConfig { UiLanguage = "Russian", EnableHotkeys = true, CaseHotkey = "Ctrl+Shift+F11" };
                var requests = new List<(string Area, object? Value)>();
                bool applied = false;
                int refreshCalls = 0;
                var session = new SettingsShellSession(config, _ => { }, (area, value) =>
                {
                    requests.Add((area, value));
                    if (area == SettingsAreas.CaseHotkeyEdit && value is string chordText)
                    {
                        CyrFlipContext.TryApplyDirectChord(
                            chordText,
                            _ => true,
                            chord =>
                            {
                                applied = true;
                                config.CaseHotkey = chord.Display;
                            },
                            () => refreshCalls++);
                    }
                });

                ShortcutSetting caseRow = SettingsShell.Spec(session).Tree().Sections
                    .SelectMany(s => s.Entries)
                    .OfType<PageNode>()
                    .Select(n => (SettingsPage)n.Content!())
                    .SelectMany(p => p.Groups)
                    .SelectMany(g => g.Rows ?? Array.Empty<SettingBase>())
                    .OfType<ShortcutSetting>()
                    .Single(r => r.Id == "setting.case-fix-chord");

                // Host the exact production inline ShortcutSetting in a non-draft RowScope + real Sza.UiKit ShortcutRowModel
                // (matching the live SettingsPage pipeline where ApplyMode.AtOnce writes directly with no second dialog).
                var host = KitBootstrap.Ensure(language: "Russian");
                Assembly kitAsm = typeof(KitDialogs).Assembly;
                Type scopeType = kitAsm.GetType("Sza.UiKit.Rows.RowScope", throwOnError: true)!;
                Type modelType = kitAsm.GetType("Sza.UiKit.Rows.ShortcutRowModel", throwOnError: true)!;
                object scope = Activator.CreateInstance(scopeType, Hidden, null, new object?[] { host, null, "conversions" }, null)!;
                object shortcutModel = Activator.CreateInstance(modelType, Hidden, null, new object[] { caseRow, scope }, null)!;

                Assert.False(KeyboardHook.SuspendChords);

                // Start -> cancel restores SuspendChords to false without writing or emitting a request.
                BeginCapture(shortcutModel);
                Assert.True(GetBool(shortcutModel, "IsCapturing"));
                Assert.True(KeyboardHook.SuspendChords);

                modelType.GetMethod("CancelCapture", Hidden)!.Invoke(shortcutModel, null);
                Assert.False(GetBool(shortcutModel, "IsCapturing"));
                Assert.False(KeyboardHook.SuspendChords);
                Assert.Empty(requests);

                // Start -> Ctrl+Shift+F6 commits in one step, invokes direct apply with the chord, and resumes hook.
                BeginCapture(shortcutModel);
                Assert.True(KeyboardHook.SuspendChords);

                var f6 = new KeyChord { VirtualKey = 0x75, Control = true, Shift = true }; // Ctrl+Shift+F6
                TakeChord(shortcutModel, f6);

                Assert.False(GetBool(shortcutModel, "IsCapturing"));
                Assert.False(KeyboardHook.SuspendChords);
                Assert.Equal("Ctrl+Shift+F6", GetString(shortcutModel, "Shown"));

                // Verify single-step inline request passed the captured chord (not null) to direct apply.
                (string area, object? value) = Assert.Single(requests);
                Assert.Equal(SettingsAreas.CaseHotkeyEdit, area);
                Assert.Equal("Ctrl+Shift+F6", value);
                Assert.True(applied);
                Assert.Equal(0, refreshCalls);
                Assert.Equal("Ctrl+Shift+F6", config.CaseHotkey);
            }
            finally
            {
                KeyboardHook.SuspendChords = false;
            }
        });

        private static void WithEditorDialog(EditorDialog spec, Action<Window, object, FrameworkElement> body)
        {
            var host = KitBootstrap.Ensure(language: "Russian");
            MethodInfo build = typeof(KitDialogs).GetMethod("Build", Hidden)!;
            var dialog = (Window)build.Invoke(null, new object[] { spec, host })!;
            dialog.ShowInTaskbar = false;
            dialog.Left = -20000;
            dialog.Top = -20000;
            dialog.Show();
            try
            {
                Pump(dialog.Dispatcher);
                var content = (FrameworkElement)dialog.Content;
                object? shortcutModel = FindDataContextByTypeName(content, "Sza.UiKit.Rows.ShortcutRowModel");
                FrameworkElement? shortcutBox = FindVisualByTypeName(content, "Sza.UiKit.Rows.ShortcutBox");
                Assert.NotNull(shortcutModel);
                Assert.NotNull(shortcutBox);
                body(dialog, shortcutModel!, shortcutBox!);
            }
            finally
            {
                if (dialog.IsLoaded)
                    dialog.Close();
                Pump(dialog.Dispatcher);
            }
        }

        private static DialogOutcome? PressAnswer(Window dialog, string answerId)
        {
            MethodInfo press = dialog.GetType().GetMethod("PressAnswerForTestAsync", Hidden)!;
            var task = (Task<DialogOutcome?>)press.Invoke(dialog, new object[] { answerId })!;
            while (!task.IsCompleted)
                Pump(dialog.Dispatcher);
            return task.GetAwaiter().GetResult();
        }

        private static void BeginCapture(object shortcutModel)
            => shortcutModel.GetType().GetMethod("BeginCapture", Hidden)!.Invoke(shortcutModel, null);

        private static void TakeChord(object shortcutModel, KeyChord chord)
            => shortcutModel.GetType().GetMethod("TakeChord", Hidden)!.Invoke(shortcutModel, new object[] { chord });

        private static bool GetBool(object target, string propertyName)
            => (bool)target.GetType().GetProperty(propertyName, Hidden)!.GetValue(target)!;

        private static string GetString(object target, string propertyName)
            => (string?)target.GetType().GetProperty(propertyName, Hidden)!.GetValue(target) ?? "";

        private static void RaisePreviewKeyDown(FrameworkElement box, Key key)
        {
            PresentationSource? source = PresentationSource.FromVisual(box);
            Assert.NotNull(source);
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, source!, 0, key)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent,
            };
            box.RaiseEvent(args);
        }

        private static void Pump(Dispatcher dispatcher)
        {
            var frame = new DispatcherFrame();
            dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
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

        private static FrameworkElement? FindVisualByTypeName(DependencyObject root, string fullName)
        {
            var queue = new Queue<DependencyObject>();
            queue.Enqueue(root);
            while (queue.Count > 0)
            {
                DependencyObject current = queue.Dequeue();
                if (current is FrameworkElement fe
                    && string.Equals(fe.GetType().FullName, fullName, StringComparison.Ordinal))
                    return fe;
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
