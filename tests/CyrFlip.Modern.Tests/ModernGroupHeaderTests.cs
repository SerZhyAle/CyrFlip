using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using CyrFlip.Modern.Host;
using CyrFlip.Modern.Ui;
using Sza.UiKit.Host;
using Sza.UiKit.Shell;
using Sza.UiKit.Theme;
using Xunit;

namespace CyrFlip.Modern.Tests
{
    public sealed class ModernGroupHeaderTests
    {
        [Fact]
        public void TheNativeKitGroupHeaderHasATopRuleAndABoldCaption()
        {
            ModernTestHelpers.RunOnSta(() =>
            {
                Type block = typeof(KitWindow).Assembly.GetType("Sza.UiKit.Rows.GroupBlock", throwOnError: true)!;
                var theme = (ResourceDictionary)Application.LoadComponent(
                    new Uri("/Sza.UiKit;component/themes/generic.xaml", UriKind.Relative));
                var style = (Style)theme[block];
                var template = (ControlTemplate)style.Setters.OfType<Setter>().Single(s => s.Property == Control.TemplateProperty).Value;
                var root = (Panel)template.LoadContent();
                Border header = root.Children.OfType<Border>().Single(b => b.Name == "PART_Header");
                // A bare KitMetrics carries zeros, and the header's caption takes its FontSize from them.
                KitMetrics metrics = KitMetrics.ForProfile(KitProfile.Ordinary, 1.0);
                metrics.Border = 2;
                header.Resources.MergedDictionaries.Add(MetricResources.Build(metrics));

                Assert.Equal(new Thickness(0, 2, 0, 2), header.BorderThickness);
                Assert.Equal(new Thickness(0, -2, 0, 0), header.Margin);
                TextBlock caption = ((Panel)header.Child).Children.OfType<TextBlock>().Single(t => Grid.GetColumn(t) == 3);
                Assert.Equal(FontWeights.Bold, caption.FontWeight);
            });
        }

        [Theory]
        [InlineData(nameof(SettingsPageKey.Conversions))]
        [InlineData(nameof(SettingsPageKey.WindowsLanguages))]
        public void SettingsWindowHidesGroupRowCountsOnPage(string page)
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
                    window.Show();
                    window.Navigate(page, null!);
                    KitBootstrap.FlushRender();
                    window.UpdateLayout();

                    Type groupBlockType = typeof(KitWindow).Assembly.GetType("Sza.UiKit.Rows.GroupBlock", throwOnError: true)!;
                    Control[] groups = FindByType(window, groupBlockType).ToArray();
                    Assert.NotEmpty(groups);

                    int foundCounts = 0;
                    foreach (Control group in groups)
                    {
                        var header = group.Template?.FindName("PART_Header", group) as FrameworkElement;
                        Assert.NotNull(header);
                        foreach (TextBlock text in FindOfType<TextBlock>(header!))
                        {
                            if (!string.Equals(
                                    BindingOperations.GetBinding(text, TextBlock.TextProperty)?.Path?.Path,
                                    "RowCountText",
                                    StringComparison.Ordinal))
                                continue;
                            foundCounts++;
                            Assert.Equal(Visibility.Collapsed, text.Visibility);
                            if (text.Parent is StackPanel panel)
                                Assert.Equal(Visibility.Collapsed, panel.Visibility);
                        }
                    }
                    Assert.Equal(groups.Length, foundCounts);
                }
                finally
                {
                    window.Close();
                }
            });
        }

        [Fact]
        public void HotkeyDialogHidesGroupHeaderAndRowCount()
        {
            Sza.UiKit.Model.EditorDialog dialog = HotkeyDialogSpec.Build("Ctrl+1", "Shortcut for switching to Russian", "Русский");
            Sza.UiKit.Model.SettingGroup group = Assert.Single(dialog.Groups);
            Assert.False(group.Collapsible);
            Assert.False(group.ShowRowCount);
            Assert.Equal("", group.Caption);
        }

        // Narrow and Medium push "Assign.." past the right edge (CYRFLP-0333).
        [Fact]
        public void ShortcutDialogsAreWideEnoughForTheCaptureRow()
        {
            Assert.Equal(Sza.UiKit.Model.DialogWidth.Wide, HotkeyDialogSpec.Build("Ctrl+1", "T", "Deutsch").Width);
            Assert.Equal(Sza.UiKit.Model.DialogWidth.Wide,
                LayoutConversionDialogSpec.Build(new List<InputLayouts.Installed>(), null, "Deutsch").Width);
        }

        [Fact]
        public void EditorDialogsDoNotRepeatTitleOrShowRowCount()
        {
            var singleGroupDialogs = new[]
            {
                HotkeyDialogSpec.Build("Ctrl+1", "Shortcut", "Russian"),
                LayoutConversionDialogSpec.Build(new List<InputLayouts.Installed>(), null, "Russian"),
                TranslationDialogSpec.Build(null, "Russian", null),
                ExchangeExportDialogSpec.Build("Russian", notesAvailable: true, notesWarningOff: false),
                ExchangeAccountDialogSpec.Build(IntPtr.Zero, "Russian", Array.Empty<ExchangeAccountEntry>(), null),
                TrafficLightQuickAddDialogSpec.Build("Russian", () => Array.Empty<TrafficLightTarget>(),
                    new TrafficLightProbeSet(null, null), "", ""),
            };

            foreach (Sza.UiKit.Model.EditorDialog dialog in singleGroupDialogs)
            {
                Sza.UiKit.Model.SettingGroup group = Assert.Single(dialog.Groups);
                Assert.Equal("", group.Caption);
                Assert.False(group.Collapsible);
                Assert.False(group.ShowRowCount);
            }

            var multiGroupDialogs = new[]
            {
                LauncherScenarioDialogSpec.Build(null, "Russian", null),
                TrafficLightTargetDialogSpec.Build(new TrafficLightTarget(), Array.Empty<string>(), "Russian",
                    (_, _) => System.Threading.Tasks.Task.FromResult(new ProbeOutcome()), isNew: true),
            };

            foreach (Sza.UiKit.Model.EditorDialog dialog in multiGroupDialogs)
            {
                Assert.NotEmpty(dialog.Groups);
                foreach (Sza.UiKit.Model.SettingGroup group in dialog.Groups)
                {
                    Assert.False(group.ShowRowCount);
                    Assert.False(string.Equals(group.Caption, dialog.Title, StringComparison.OrdinalIgnoreCase));
                }
            }

            Sza.UiKit.Model.SettingGroup targetMain = multiGroupDialogs[1].Groups[0];
            Assert.Equal("", targetMain.Caption);
            Assert.False(targetMain.Collapsible);
        }

        // The kit starts a collapsible group closed, which left a dialog with headers and no field (CYRFLP-0368).
        [Fact]
        public void EditorDialogsShowTheirFieldsOnOpen()
        {
            Sza.UiKit.Model.EditorDialog scenario = LauncherScenarioDialogSpec.Build(null, "Russian", null);
            Assert.All(scenario.Groups, group => Assert.True(!group.Collapsible || group.InitiallyOpen, group.Id));

            Sza.UiKit.Model.EditorDialog target = TrafficLightTargetDialogSpec.Build(new TrafficLightTarget(),
                Array.Empty<string>(), "Russian",
                (_, _) => System.Threading.Tasks.Task.FromResult(new ProbeOutcome()), isNew: true);
            Assert.False(target.Groups[0].Collapsible);
        }

        [Fact]
        public void ExchangeExportDialogDefaultsPinnedOffWhenHistoryIsOff()
        {
            Sza.UiKit.Model.EditorDialog off = ExchangeExportDialogSpec.Build(
                "Russian", notesAvailable: true, notesWarningOff: false, historyEnabled: false);
            Assert.Equal(Sza.UiKit.Model.GroupFlow.OneColumn, off.Flow);
            Assert.Equal(Sza.UiKit.Model.GroupFlow.OneColumn, off.Groups[0].Flow);
            var pinnedOff = Assert.IsType<Sza.UiKit.Model.BoolSetting>(
                off.Groups[0].Rows.Single(r => r.Id == "pinned"));
            Assert.False(pinnedOff.Read!());

            Sza.UiKit.Model.EditorDialog on = ExchangeExportDialogSpec.Build(
                "Russian", notesAvailable: true, notesWarningOff: false, historyEnabled: true);
            var pinnedOn = Assert.IsType<Sza.UiKit.Model.BoolSetting>(
                on.Groups[0].Rows.Single(r => r.Id == "pinned"));
            Assert.True(pinnedOn.Read!());
        }

        [Fact]
        public void SettingsTransferDialogUsesOneColumnLocalDateAndOmitsZeroUnknownKeys()
        {
            var local = new AppConfig();
            var imported = new AppConfig { KeepSystemAwake = true };
            var doc = SettingsFileReader.Read(
                System.Text.Encoding.UTF8.GetBytes(SettingsFileWriter.Write(imported, new DateTime(2026, 12, 23, 11, 33, 26, DateTimeKind.Utc), "26.12.23.0953")));

            Sza.UiKit.Model.EditorDialog dialog = SettingsTransferDialogSpec.Build(
                "Русский", doc, selected => SettingsImportPlan.Build(local, doc, selected: selected));
            Assert.Equal(Sza.UiKit.Model.GroupFlow.OneColumn, dialog.Flow);
            Assert.All(dialog.Groups, g => Assert.Equal(Sza.UiKit.Model.GroupFlow.OneColumn, g.Flow));

            var sourceRow = Assert.IsType<Sza.UiKit.Model.InfoSetting>(
                dialog.Groups[0].Rows.Single(r => r.Id == "transfer.source"));
            string sourceText = sourceRow.Value!();
            Assert.DoesNotContain("2026-12-23T11:33:26Z", sourceText);

            Sza.UiKit.Model.SettingGroup preview = dialog.Groups.Single(g => g.Id == "transfer.preview");
            var statusRow = Assert.IsType<Sza.UiKit.Model.InfoSetting>(
                preview.DynamicRows!().Single(r => r.Id == "transfer.status"));
            string statusText = statusRow.Value!();
            Assert.DoesNotContain("неизвестных ключей", statusText);
            Assert.DoesNotContain("нераспознанных параметров", statusText);

            doc.UnknownKeys = 2;
            var statusWithUnknown = Assert.IsType<Sza.UiKit.Model.InfoSetting>(
                preview.DynamicRows!().Single(r => r.Id == "transfer.status"));
            Assert.Contains("2", statusWithUnknown.Value!());
            Assert.DoesNotContain("неизвестных ключей", statusWithUnknown.Value!());
        }

        [Fact]
        public void LauncherScenarioDialogUsesOneColumnAndNoDuplicateHotkeyCaption()
        {
            var ytdlp = new LauncherScenario
            {
                Type = LauncherScenarioType.YtDlp,
                Name = "Download",
                YtDlpOutputFolder = @"C:\Users\demo\Downloads",
            };
            Sza.UiKit.Model.EditorDialog[] dialogs =
            {
                LauncherScenarioDialogSpec.Build(null, "Русский", null),
                LauncherScenarioDialogSpec.Build(ytdlp, "Русский", null),
            };

            foreach (Sza.UiKit.Model.EditorDialog dialog in dialogs)
            {
                Assert.Equal(Sza.UiKit.Model.DialogWidth.Wide, dialog.Width);
                Assert.Equal(Sza.UiKit.Model.GroupFlow.OneColumn, dialog.Flow);
                Assert.All(dialog.Groups, g => Assert.Equal(Sza.UiKit.Model.GroupFlow.OneColumn, g.Flow));

                Sza.UiKit.Model.SettingGroup hotkeyGroup = dialog.Groups.Single(g => g.Id == "launcher.hotkey");
                Assert.False(string.IsNullOrWhiteSpace(hotkeyGroup.Caption));
                Assert.False(hotkeyGroup.Caption.EndsWith(":", StringComparison.Ordinal));
                var chordRow = Assert.IsType<Sza.UiKit.Model.ShortcutSetting>(
                    hotkeyGroup.Rows.Single(r => r.Id == "chord"));
                Assert.Equal("", chordRow.Caption);
            }
        }

        [Fact]
        public void LauncherScenarioDialogStacksPathRowsOnOpenAndTypeSwitch()
        {
            ModernTestHelpers.RunOnSta(() =>
            {
                using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
                KitBootstrap.Ensure(language: "English");
                var host = new CyrFlipKitHost("Deutsch");

                var ytdlp = new LauncherScenario
                {
                    Type = LauncherScenarioType.YtDlp,
                    Name = "Download",
                    YtDlpOutputFolder = @"C:\Users\demo\Downloads\Very\Long\Subfolder\Path\For\Layout\Check",
                };
                Window editDialog = BuildKitDialog(LauncherScenarioDialogSpec.Build(ytdlp, "Deutsch", null), host);
                try
                {
                    LayoutDialog(editDialog);
                    ToolWindowHostBridge.WirePathRowCaptionAbove(editDialog);
                    LayoutDialog(editDialog);
                    AssertPathRowsClean(editDialog, "Deutsch/ytdlp-edit", "ytoutput");
                }
                finally
                {
                    editDialog.Close();
                }

                Window newDialog = BuildKitDialog(LauncherScenarioDialogSpec.Build(null, "Deutsch", null), host);
                try
                {
                    LayoutDialog(newDialog);
                    ToolWindowHostBridge.WirePathRowCaptionAbove(newDialog);
                    LayoutDialog(newDialog);
                    AssertPathRowsClean(newDialog, "Deutsch/exec-new", "path", "workdir");

                    var root = (FrameworkElement)newDialog.Content;
                    object typeModel = FindOfType<FrameworkElement>(root)
                        .Select(e => e.DataContext)
                        .First(dc => dc != null
                            && string.Equals(dc.GetType().FullName, "Sza.UiKit.Rows.ChoiceRowModel", StringComparison.Ordinal)
                            && string.Equals(RowId(dc), "type", StringComparison.Ordinal))!;
                    typeModel.GetType().GetProperty("SelectedId")!.SetValue(typeModel, "ytdlp");
                    PumpLoaded();
                    LayoutDialog(newDialog);
                    AssertPathRowsClean(newDialog, "Deutsch/exec-to-ytdlp", "ytoutput");
                }
                finally
                {
                    newDialog.Close();
                }
            });
        }

        [UiSweepFact]
        public void LauncherScenarioDialogStacksPathRowsWithoutOverlapInAllLocales()
        {
            ModernTestHelpers.RunOnSta(() =>
            {
                using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
                KitBootstrap.Ensure(language: "English");

                foreach (string language in Localization.Names)
                {
                    var host = new CyrFlipKitHost(language);
                    var ytdlp = new LauncherScenario
                    {
                        Type = LauncherScenarioType.YtDlp,
                        Name = "Demo",
                        YtDlpOutputFolder = @"C:\Users\demo\Downloads\LongFolder",
                    };
                    var exec = new LauncherScenario
                    {
                        Name = "Demo",
                        Path = @"C:\Windows\System32\notepad.exe",
                        WorkingDirectory = @"C:\Windows\System32",
                    };

                    Window ytdlpDialog = BuildKitDialog(LauncherScenarioDialogSpec.Build(ytdlp, language, null), host);
                    try
                    {
                        LayoutDialog(ytdlpDialog);
                        ToolWindowHostBridge.WirePathRowCaptionAbove(ytdlpDialog);
                        LayoutDialog(ytdlpDialog);
                        AssertPathRowsClean(ytdlpDialog, language + "/ytdlp", "ytoutput");
                    }
                    finally
                    {
                        ytdlpDialog.Close();
                    }

                    Window execDialog = BuildKitDialog(LauncherScenarioDialogSpec.Build(exec, language, null), host);
                    try
                    {
                        LayoutDialog(execDialog);
                        ToolWindowHostBridge.WirePathRowCaptionAbove(execDialog);
                        LayoutDialog(execDialog);
                        AssertPathRowsClean(execDialog, language + "/exec", "path", "workdir");
                    }
                    finally
                    {
                        execDialog.Close();
                    }
                }
            });
        }

        private static Window BuildKitDialog(Sza.UiKit.Model.DialogSpec spec, IKitHost host)
        {
            const System.Reflection.BindingFlags AnyStatic =
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
            System.Reflection.MethodInfo build = typeof(Sza.UiKit.Dialogs.KitDialogs).GetMethod("Build", AnyStatic)!;
            return (Window)build.Invoke(null, new object[] { spec, host })!;
        }

        private static void LayoutDialog(Window dialog)
        {
            var root = (FrameworkElement)dialog.Content;
            root.Measure(new Size(626, 2000));
            root.Arrange(new Rect(0, 0, 626, root.DesiredSize.Height));
            root.UpdateLayout();
        }

        private static void AssertPathRowsClean(Window dialog, string context, params string[] expectedIds)
        {
            var root = (FrameworkElement)dialog.Content;
            FrameworkElement[] pathRows = FindOfType<FrameworkElement>(root)
                .Where(e => string.Equals(e.GetType().FullName, "Sza.UiKit.Rows.SettingRow", StringComparison.Ordinal)
                    && e.DataContext != null
                    && string.Equals(e.DataContext.GetType().FullName, "Sza.UiKit.Rows.PathRowModel", StringComparison.Ordinal))
                .ToArray();

            foreach (string id in expectedIds)
            {
                FrameworkElement row = pathRows.Single(r => string.Equals(RowId(r.DataContext), id, StringComparison.Ordinal));
                FrameworkElement caption = FindOfType<FrameworkElement>(row).Single(e => e.Name == "PART_Caption");
                FrameworkElement editorLine = FindOfType<FrameworkElement>(row).Single(e => e.Name == "PART_EditorLine");
                Assert.True(Grid.GetColumnSpan(caption) == 3, $"{context}/{id}: caption should span all 3 columns");
                Assert.True(Grid.GetRow(editorLine) == 2 && Grid.GetColumn(editorLine) == 0 && Grid.GetColumnSpan(editorLine) == 3,
                    $"{context}/{id}: editor line should sit on row 2 spanning all 3 columns");

                TextBox textBox = FindOfType<TextBox>(row).First();
                Button[] buttons = FindOfType<Button>(row).ToArray();
                Assert.True(buttons.Length >= 2, $"{context}/{id}: expected Browse and Open folder buttons");
                Assert.True(textBox.ActualWidth >= 160.0 - 0.1, $"{context}/{id}: TextBox too narrow ({textBox.ActualWidth:F1})");

                Rect tbBounds = textBox.TransformToAncestor(row).TransformBounds(new Rect(0, 0, textBox.ActualWidth, textBox.ActualHeight));
                foreach (Button btn in buttons)
                {
                    Rect btnBounds = btn.TransformToAncestor(row).TransformBounds(new Rect(0, 0, btn.ActualWidth, btn.ActualHeight));
                    double overlap = Math.Min(tbBounds.Right, btnBounds.Right) - Math.Max(tbBounds.Left, btnBounds.Left);
                    Assert.True(overlap <= 0.1, $"{context}/{id}: button overlaps TextBox by {overlap:F1} DIPs");
                    Assert.True(btnBounds.Left >= -0.1, $"{context}/{id}: button clips left edge ({btnBounds.Left:F1})");
                    Assert.True(btnBounds.Right <= row.ActualWidth + 0.1,
                        $"{context}/{id}: button clips right edge ({btnBounds.Right:F1} > {row.ActualWidth:F1})");
                }
            }
        }

        private static string? RowId(object? dataContext)
            => dataContext?.GetType().GetProperty("Id", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public)?.GetValue(dataContext) as string;

        private static void PumpLoaded()
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Loaded,
                new Action(() => frame.Continue = false));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }

        [Fact]
        public void TrafficLightTargetDialogUsesOneColumnAndPageClarifiesShortcutAndTileSizes()
        {
            Sza.UiKit.Model.EditorDialog dialog = TrafficLightTargetDialogSpec.Build(
                new TrafficLightTarget(),
                Array.Empty<string>(),
                "Русский",
                (_, _) => System.Threading.Tasks.Task.FromResult(new ProbeOutcome()),
                isNew: true);
            Assert.Equal(Sza.UiKit.Model.DialogWidth.Wide, dialog.Width);
            Assert.Equal(Sza.UiKit.Model.GroupFlow.OneColumn, dialog.Flow);
            Assert.All(dialog.Groups, g => Assert.Equal(Sza.UiKit.Model.GroupFlow.OneColumn, g.Flow));

            var config = new AppConfig { UiLanguage = "Русский" };
            var session = new SettingsShellSession(config, _ => { });
            Sza.UiKit.Model.SettingsPage page = new TrafficLightPage(session).Build();
            Sza.UiKit.Model.SettingGroup board = page.Groups.Single(g => g.Id == "trafficlight/module");
            var chord = Assert.IsType<Sza.UiKit.Model.BoolSetting>(board.Rows.Single(r => r.Id == "setting.traffic-light-chord"));
            Assert.Equal("Комбинация для показа доски", chord.Caption);
            Assert.NotEqual(Localization.Translate("Русский", "Availability traffic light"), chord.Caption);

            var tileSize = Assert.IsType<Sza.UiKit.Model.ChoiceSetting>(board.Rows.Single(r => r.Id == "setting.traffic-light-tile-size"));
            Assert.Contains("Микроскопический", tileSize.Description);
            Assert.Contains("Маленькие", tileSize.Description);
            Assert.Contains("Средние", tileSize.Description);
            Assert.Contains("крупные", tileSize.Description);
        }

        [Fact]
        public void ExchangeAccountDialogPopulatesVisibleLoginFieldFromConnectionStringHint()
        {
            ModernTestHelpers.RunOnSta(() =>
            {
                const System.Reflection.BindingFlags Hidden =
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
                CyrFlipKitHost host = KitBootstrap.Ensure(language: "Русский");
                Sza.UiKit.Model.EditorDialog spec = ExchangeAccountDialogSpec.Build(
                    IntPtr.Zero, "Русский", Array.Empty<ExchangeAccountEntry>(), null);

                Type viewType = typeof(Sza.UiKit.Dialogs.KitDialogs).Assembly.GetType("Sza.UiKit.Dialogs.EditorView", throwOnError: true)!;
                Type dialogType = typeof(Sza.UiKit.Dialogs.KitDialogs).Assembly.GetType("Sza.UiKit.Dialogs.KitDialog", throwOnError: true)!;
                object view = Activator.CreateInstance(viewType, Hidden, null, new object[] { spec, host }, null)!;
                var dialog = (Window)Activator.CreateInstance(dialogType, Hidden, null, new object[] { spec, view, host }, null)!;
                try
                {
                    viewType.GetMethod("Opened", Hidden)!.Invoke(view, new object[] { dialog });
                    var content = (FrameworkElement)dialog.Content;
                    content.Measure(new Size(800, 600));
                    content.Arrange(new Rect(0, 0, 800, 600));
                    content.UpdateLayout();

                    TextBox[] boxes = FindOfType<TextBox>(content).ToArray();
                    TextBox connBox = boxes.Single(b => RowId(b.DataContext) == "conn");
                    TextBox loginBox = boxes.Single(b => RowId(b.DataContext) == "login");
                    object connModel = connBox.DataContext!;
                    object loginModel = loginBox.DataContext!;

                    System.Reflection.PropertyInfo textProp = connModel.GetType().GetProperty("Text", Hidden)!;
                    System.Reflection.MethodInfo commitMethod = connModel.GetType().GetMethod("CommitEdit", Hidden)!;

                    textProp.SetValue(connModel, "FMSEXCH1:x=192.0.2.10:22022&n=Lab&u=demo");
                    commitMethod.Invoke(connModel, null);
                    PumpBackground();

                    Assert.Equal("demo", spec.Draft!.Get<string>("login"));
                    Assert.Equal("demo", (string?)textProp.GetValue(loginModel));
                    Assert.Equal("demo", loginBox.Text);

                    // An existing user-entered login is not overwritten when the connection string changes.
                    textProp.SetValue(loginModel, "alice");
                    commitMethod.Invoke(loginModel, null);
                    textProp.SetValue(connModel, "FMSEXCH1:x=192.0.2.11:22022&n=Lab2&u=other");
                    commitMethod.Invoke(connModel, null);
                    PumpBackground();

                    Assert.Equal("alice", spec.Draft.Get<string>("login"));
                    Assert.Equal("alice", (string?)textProp.GetValue(loginModel));
                    Assert.Equal("alice", loginBox.Text);
                }
                finally
                {
                    viewType.GetMethod("Closed", Hidden)?.Invoke(view, null);
                }
            });

            static string? RowId(object? dataContext)
                => dataContext?.GetType().GetProperty("Id", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public)?.GetValue(dataContext) as string;

            static void PumpBackground()
            {
                var frame = new System.Windows.Threading.DispatcherFrame();
                System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                    System.Windows.Threading.DispatcherPriority.Background,
                    new Action(() => frame.Continue = false));
                System.Windows.Threading.Dispatcher.PushFrame(frame);
            }
        }

        [Fact]
        public async System.Threading.Tasks.Task ExchangeAccountDialogSwitchesBetweenPasswordAndPairingCode()
        {
            const System.Reflection.BindingFlags Hidden =
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
            KitBootstrap.Ensure(language: "English");
            Sza.UiKit.Model.EditorDialog spec = ExchangeAccountDialogSpec.Build(
                IntPtr.Zero, "English", Array.Empty<ExchangeAccountEntry>(), null);

            Sza.UiKit.Model.SettingBase[] rows = spec.Groups[0].Rows;
            var methodRow = (Sza.UiKit.Model.ChoiceSetting)rows.Single(r => r.Id == "method");
            var passwordRow = (Sza.UiKit.Model.SecretSetting)rows.Single(r => r.Id == "password");
            var pairingRow = (Sza.UiKit.Model.SecretSetting)rows.Single(r => r.Id == "pairingCode");
            var destRow = (Sza.UiKit.Model.InfoSetting)rows.Single(r => r.Id == "dest");

            Assert.Equal("password", methodRow.Read!());
            Assert.True(passwordRow.VisibleWhen!());
            Assert.False(pairingRow.VisibleWhen!());

            spec.Draft!.SetValue("conn", "FMSEXCH1:x=192.0.2.10:22022&n=Lab&u=demo");
            Assert.Equal("The password will go to 192.0.2.10:22022.", destRow.Value!());

            spec.Draft.SetValue("method", "code");
            Assert.False(passwordRow.VisibleWhen());
            Assert.True(pairingRow.VisibleWhen());
            Assert.Equal("The pairing code will go to 192.0.2.10:22022.", destRow.Value());

            Sza.UiKit.Model.DraftResult refused = await spec.Save!(spec.Draft, System.Threading.CancellationToken.None);
            bool isApplied = (bool)refused.GetType().GetProperty("IsApplied", Hidden)!.GetValue(refused)!;
            Assert.False(isApplied);
            var issues = (System.Collections.IList)refused.GetType().GetProperty("Issues", Hidden)!.GetValue(refused)!;
            Assert.True(issues.Count >= 1);
            object firstIssue = issues[0]!;
            string? rowId = firstIssue.GetType().GetProperty("RowId", Hidden)!.GetValue(firstIssue) as string;
            Assert.Equal("pairingCode", rowId);
        }

        [Fact]
        public async System.Threading.Tasks.Task ExchangeAccountDialogSpecPrefillsAndPreservesDeviceName()
        {
            const System.Reflection.BindingFlags Hidden =
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            string expectedDefault = ExchangeDeviceName.DefaultName(Environment.MachineName);
            string expectedLegacy = ExchangeDeviceName.NormalizeUserName(Environment.MachineName);
            if (expectedLegacy.Length == 0) expectedLegacy = ExchangeDeviceName.FallbackHost;

            var secrets = new InMemorySecretStoreStub();
            ExchangeSecrets.Use(secrets);
            try
            {
                using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
                KitBootstrap.Ensure(language: "English");

                async System.Threading.Tasks.Task<(string WireName, ExchangeAccountEntry Saved)> RunSubmitAsync(
                    ExchangeAccountEntry? existing, string? editedName)
                {
                    var transport = new EnrollCaptureTransport();
                    ExchangeAccountEntry? saved = null;
                    Sza.UiKit.Model.EditorDialog spec = ExchangeAccountDialogSpec.Build(
                        IntPtr.Zero, "English",
                        existing != null ? new[] { existing } : Array.Empty<ExchangeAccountEntry>(),
                        existing, onSaved: e => saved = e, transport: transport);

                    Sza.UiKit.Model.SettingBase[] rows = spec.Groups[0].Rows;
                    var deviceRow = Assert.IsType<Sza.UiKit.Model.TextSetting>(rows.Single(r => r.Id == "deviceName"));
                    Assert.Equal(ExchangeClient.MaxDeviceNameChars, deviceRow.MaxLength);

                    int loginIdx = Array.FindIndex(rows, r => r.Id == (existing == null ? "login" : "login-ro"));
                    int deviceIdx = Array.FindIndex(rows, r => r.Id == "deviceName");
                    int methodIdx = Array.FindIndex(rows, r => r.Id == "method");
                    Assert.True(loginIdx >= 0 && loginIdx < deviceIdx && deviceIdx < methodIdx);

                    if (existing == null)
                    {
                        Assert.Equal(expectedDefault, deviceRow.Read!());
                        spec.Draft!.SetValue("conn", "FMSEXCH1:x=192.0.2.10:22022&n=Lab&u=demo");
                    }
                    else
                    {
                        string expectedExisting = existing.DeviceName.Length > 0 ? existing.DeviceName : expectedLegacy;
                        Assert.Equal(expectedExisting, deviceRow.Read!());
                    }

                    if (editedName != null)
                        spec.Draft!.SetValue("deviceName", editedName);

                    using var pw = new System.Security.SecureString();
                    foreach (char ch in "Passw0rdTest") pw.AppendChar(ch);
                    pw.MakeReadOnly();
                    typeof(Sza.UiKit.Model.DraftValues)
                        .GetMethod("SetSecret", Hidden)!
                        .Invoke(spec.Draft, new object[] { "password", pw });

                    Sza.UiKit.Model.DraftResult result = await spec.Save!(spec.Draft!, System.Threading.CancellationToken.None);
                    bool applied = (bool)result.GetType().GetProperty("IsApplied", Hidden)!.GetValue(result)!;
                    string detail = "";
                    if (!applied)
                    {
                        var issues = (System.Collections.IList?)result.GetType().GetProperty("Issues", Hidden)?.GetValue(result);
                        if (issues != null && issues.Count > 0)
                        {
                            object first = issues[0]!;
                            detail = first.GetType().GetProperty("RowId", Hidden)?.GetValue(first) + ": "
                                + first.GetType().GetProperty("Message", Hidden)?.GetValue(first);
                        }
                    }
                    Assert.True(applied, detail);
                    Assert.NotNull(saved);
                    return (transport.LastDeviceName, saved!);
                }

                // New sign-in: default pre-fill, verbatim custom name (no suffix appended), and clear fallback.
                (string newDefaultWire, ExchangeAccountEntry newDefaultEntry) = await RunSubmitAsync(null, null);
                Assert.Equal(expectedDefault, newDefaultWire);
                Assert.Equal(expectedDefault, newDefaultEntry.DeviceName);

                (string newCustomWire, ExchangeAccountEntry newCustomEntry) = await RunSubmitAsync(null, "  My  Custom  PC  ");
                Assert.Equal("My  Custom  PC", newCustomWire);
                Assert.Equal("My  Custom  PC", newCustomEntry.DeviceName);

                (string newClearedWire, ExchangeAccountEntry newClearedEntry) = await RunSubmitAsync(null, "   ");
                Assert.Equal(expectedDefault, newClearedWire);
                Assert.Equal(expectedDefault, newClearedEntry.DeviceName);

                // Re-sign-in with stored name: preserves on untouched or cleared, keeps custom edit verbatim.
                var named = new ExchangeAccountEntry
                {
                    Host = "192.0.2.10", Port = 22022, Login = "alice",
                    DeviceId = "dev-existing-1234567890", DeviceName = "Office Desk",
                };
                (string keptWire, ExchangeAccountEntry keptEntry) = await RunSubmitAsync(named, null);
                Assert.Equal("Office Desk", keptWire);
                Assert.Equal("Office Desk", keptEntry.DeviceName);

                (string keptClearedWire, ExchangeAccountEntry keptClearedEntry) = await RunSubmitAsync(named, "");
                Assert.Equal("Office Desk", keptClearedWire);
                Assert.Equal("Office Desk", keptClearedEntry.DeviceName);

                (string renamedWire, ExchangeAccountEntry renamedEntry) = await RunSubmitAsync(named, "  Studio  Rig  ");
                Assert.Equal("Studio  Rig", renamedWire);
                Assert.Equal("Studio  Rig", renamedEntry.DeviceName);

                // Pre-upgrade re-sign-in (DeviceName == ""): pre-fills and preserves legacy sanitized machine name.
                var preUpgrade = new ExchangeAccountEntry
                {
                    Host = "192.0.2.10", Port = 22022, Login = "alice",
                    DeviceId = "dev-legacy-123456789012", DeviceName = "",
                };
                (string legacyWire, ExchangeAccountEntry legacyEntry) = await RunSubmitAsync(preUpgrade, null);
                Assert.Equal(expectedLegacy, legacyWire);
                Assert.Equal(expectedLegacy, legacyEntry.DeviceName);

                preUpgrade.DeviceName = "";
                (string legacyClearedWire, ExchangeAccountEntry legacyClearedEntry) = await RunSubmitAsync(preUpgrade, "  ");
                Assert.Equal(expectedLegacy, legacyClearedWire);
                Assert.Equal(expectedLegacy, legacyClearedEntry.DeviceName);
            }
            finally
            {
                ExchangeSecrets.Use(null);
            }
        }

        private sealed class InMemorySecretStoreStub : IExchangeSecretStore
        {
            private readonly Dictionary<string, ExchangeSecret> _items = new Dictionary<string, ExchangeSecret>(StringComparer.Ordinal);
            public ExchangeSecret? Load(string entryId) => _items.TryGetValue(entryId, out ExchangeSecret? s) ? s : null;
            public void Save(string entryId, ExchangeSecret secret) => _items[entryId] = secret;
            public void Delete(string entryId) => _items.Remove(entryId);
        }

        private sealed class EnrollCaptureTransport : IExchangeTransport
        {
            public string LastDeviceName { get; private set; } = "";

            public System.Threading.Tasks.Task<ExchangeConnection> ConnectAsync(
                string host, int port, ExchangePin pin, bool decideTrustOnly, System.Threading.CancellationToken ct)
            {
                var trust = new ExchangeTrustResult { Kind = ExchangeTrustKind.Platform };
                if (decideTrustOnly)
                {
                    var empty = new System.IO.MemoryStream();
                    return System.Threading.Tasks.Task.FromResult(new ExchangeConnection(empty, empty.Dispose, trust, ct));
                }
                var stream = new EnrollCaptureStream(name => LastDeviceName = name);
                return System.Threading.Tasks.Task.FromResult(new ExchangeConnection(stream, stream.Dispose, trust, ct));
            }
        }

        private sealed class EnrollCaptureStream : System.IO.Stream
        {
            private readonly Action<string> _onDeviceName;
            private readonly System.IO.MemoryStream _written = new System.IO.MemoryStream();
            private byte[]? _reply;
            private int _replyOffset;

            public EnrollCaptureStream(Action<string> onDeviceName) => _onDeviceName = onDeviceName;

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, System.IO.SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();

            public override void Write(byte[] buffer, int offset, int count) => _written.Write(buffer, offset, count);

            public override System.Threading.Tasks.Task WriteAsync(
                byte[] buffer, int offset, int count, System.Threading.CancellationToken cancellationToken)
            {
                _written.Write(buffer, offset, count);
                return System.Threading.Tasks.Task.CompletedTask;
            }

            public override int Read(byte[] buffer, int offset, int count)
            {
                EnsureReply();
                if (_reply == null || _replyOffset >= _reply.Length) return 0;
                int n = Math.Min(count, _reply.Length - _replyOffset);
                Buffer.BlockCopy(_reply, _replyOffset, buffer, offset, n);
                _replyOffset += n;
                return n;
            }

            public override System.Threading.Tasks.Task<int> ReadAsync(
                byte[] buffer, int offset, int count, System.Threading.CancellationToken cancellationToken)
                => System.Threading.Tasks.Task.FromResult(Read(buffer, offset, count));

            private void EnsureReply()
            {
                if (_reply != null) return;
                byte[] raw = _written.ToArray();
                if (raw.Length >= 4)
                {
                    int len = (raw[0] << 24) | (raw[1] << 16) | (raw[2] << 8) | raw[3];
                    if (len > 0 && raw.Length >= 4 + len)
                    {
                        byte[] payload = new byte[len];
                        Buffer.BlockCopy(raw, 4, payload, 0, len);
                        ExchangeFrame frame = ExchangeWire.Decode(payload);
                        _onDeviceName(frame.Str("deviceName"));
                    }
                }
                _reply = ExchangeWire.Encode(new ExchangeMembers("enrolled")
                    .Add("deviceToken", "tok-test")
                    .Add("accountKind", ExchangeAccountEntry.KindMember)
                    .Add("serverVersion", "1.0")
                    .Add("features", new[] { ExchangeWire.FeatureSealed }));
            }
        }

        private static IEnumerable<Control> FindByType(DependencyObject root, Type targetType)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                if (targetType.IsInstanceOfType(child) && child is Control element)
                    yield return element;
                foreach (Control nested in FindByType(child, targetType))
                    yield return nested;
            }
        }

        private static IEnumerable<T> FindOfType<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(root, i);
                if (child is T match) yield return match;
                foreach (T nested in FindOfType<T>(child))
                    yield return nested;
            }
        }
    }
}
