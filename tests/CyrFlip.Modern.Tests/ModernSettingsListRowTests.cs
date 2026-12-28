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
        public void WindowsLanguagesRowsKeepHexCodesInToolTipsOnly()
        {
            using IDisposable scope = ModernTestHelpers.IsolateRegistry(out FakeUserRegistry root);
            // Seed Preload and one leftover direct-switch record in the isolated registry so both
            // installed and orphan rows are exercised deterministically on every machine.
            using (IRuntimeRegistryKey preload = root.CreateSubKey(@"Keyboard Layout\Preload"))
            {
                preload.SetValue("1", "00000409", Microsoft.Win32.RegistryValueKind.String);
                preload.SetValue("2", "00000419", Microsoft.Win32.RegistryValueKind.String);
            }
            using (IRuntimeRegistryKey orphan = root.CreateSubKey(@"Control Panel\Input Method\Hot Keys\00000104"))
            {
                orphan.SetValue("Key Modifiers", BitConverter.GetBytes(0x0000C006u), Microsoft.Win32.RegistryValueKind.Binary);
                orphan.SetValue("Virtual Key", BitConverter.GetBytes(0x00000030u), Microsoft.Win32.RegistryValueKind.Binary);
                orphan.SetValue("Target IME", BitConverter.GetBytes(0xE0010411u), Microsoft.Win32.RegistryValueKind.Binary);
            }

            SettingGroup[] groups = Groups(new SettingsShellSession(Config(), _ => { }), nameof(SettingsPageKey.WindowsLanguages));
            var hexCode = new System.Text.RegularExpressions.Regex(@"\b[0-9A-Fa-f]{8}\b");

            CustomValueSetting<ValueRowState>[] layoutRows = groups
                .Where(g => g.Id == "languages/layouts" && g.DynamicRows != null)
                .SelectMany(g => g.DynamicRows!())
                .OfType<CustomValueSetting<ValueRowState>>()
                .ToArray();
            Assert.NotEmpty(layoutRows);
            foreach (CustomValueSetting<ValueRowState> row in layoutRows)
            {
                ValueRowState state = row.Read();
                Assert.DoesNotMatch(hexCode, state.Caption);
                Assert.DoesNotMatch(hexCode, state.Value);
                Assert.DoesNotMatch(hexCode, state.Detail);
                Assert.Matches(hexCode, state.ToolTip);
                Assert.NotNull(row.Keywords);
                Assert.Contains(state.ToolTip, row.Keywords!);
            }

            CustomValueSetting<ValueRowState>[] hotkeyRows = groups
                .Where(g => g.Id == "languages/hotkeys" && g.DynamicRows != null)
                .SelectMany(g => g.DynamicRows!())
                .OfType<CustomValueSetting<ValueRowState>>()
                .ToArray();
            Assert.NotEmpty(hotkeyRows);
            string leftoverNote = Localization.Translate("English",
                "This is a leftover Windows shortcut for a layout that is not installed, so deleting it is safe.");
            int orphanCount = 0;
            foreach (CustomValueSetting<ValueRowState> row in hotkeyRows)
            {
                ValueRowState state = row.Read();
                Assert.DoesNotMatch(hexCode, state.Caption);
                Assert.DoesNotMatch(hexCode, state.Value);
                Assert.DoesNotMatch(hexCode, state.Detail);
                Assert.Matches(hexCode, state.ToolTip);
                if (row.Id.StartsWith("language-hotkey.orphan.", StringComparison.Ordinal))
                {
                    orphanCount++;
                    Assert.Equal(leftoverNote, state.Detail);
                }
            }
            Assert.True(orphanCount >= 1);
        }

        [Fact]
        public void WindowsLanguagesPlainWordsAreTranslatedInAll13Languages()
        {
            const string popularKey = "English, Chinese, Hindi, Spanish, French, Arabic, Bengali, Portuguese, Russian, Urdu, German, Italian and Ukrainian. For popular variants (for example US International and Spanish Latin American), use «Add layout...».";
            const string leftoverKey = "This is a leftover Windows shortcut for a layout that is not installed, so deleting it is safe.";
            const string dialogKey = "Shortcut for switching to {0}";

            foreach (string lang in Localization.Names)
            {
                string popular = Localization.Translate(lang, popularKey);
                if (lang != "English")
                    Assert.DoesNotContain("English, Chinese, Hindi", popular, StringComparison.Ordinal);

                string leftover = Localization.Translate(lang, leftoverKey);
                Assert.False(string.IsNullOrWhiteSpace(leftover));
                if (lang != "English")
                    Assert.NotEqual(leftoverKey, leftover);

                string dialogTemplate = Localization.Translate(lang, dialogKey);
                Assert.Contains("{0}", dialogTemplate, StringComparison.Ordinal);
                if (lang != "English")
                    Assert.NotEqual(dialogKey, dialogTemplate);
                string formatted = Localization.Format(lang, dialogKey, "English (United States) - US");
                Assert.Contains("English (United States) - US", formatted, StringComparison.Ordinal);
            }
        }

        [Fact]
        public void HotkeysRowsShowModuleOffAndMouseWithOnePresentationAndNoExtraButton()
        {
            using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
            AppConfig config = Config();
            config.EnableQuickNotes = false;
            config.EnableContextMenu = false;
            config.LayoutConversionProfiles[0].Hotkey = config.CaseHotkey;
            SettingGroup[] groups = Groups(new SettingsShellSession(config, _ => { }), nameof(SettingsPageKey.Hotkeys));

            SettingGroup mouseGroup = groups.Single(g => g.Id == "keys/mouse");
            SettingBase[] mouseItems = mouseGroup.DynamicRows!();
            Assert.DoesNotContain(mouseItems, r => r.Id == "hotkey.mouse.module");
            CustomValueSetting<ValueRowState> mouseRow = Assert.IsType<CustomValueSetting<ValueRowState>>(Assert.Single(mouseItems));
            ValueRowState mouseState = mouseRow.Read();
            Assert.Equal("hotkey.mouse", mouseRow.Id);
            Assert.True(mouseState.Dimmed);
            Assert.Equal("module is off", mouseState.Detail);
            Assert.NotNull(mouseState.DetailLink);
            Assert.Equal("open-module", mouseState.DetailLink!.Id);
            Assert.Equal("turn on..", mouseState.DetailLink.Caption);
            Assert.NotNull(mouseState.Options);
            Assert.Equal(MouseChord.Choices.Length, mouseState.Options!.Count);

            CustomValueSetting<ValueRowState>[] editableRows = groups
                .Where(g => g.Id != "keys/windows" && g.DynamicRows != null)
                .SelectMany(g => g.DynamicRows!())
                .OfType<CustomValueSetting<ValueRowState>>()
                .ToArray();
            Assert.All(editableRows, row =>
            {
                string[] ids = row.Read().Commands.Select(c => c.Id).ToArray();
                Assert.Equal(new[] { "edit", "reset" }, ids);
            });

            ValueRowState quickNotes = groups.Single(g => g.Id == "keys/fixed").DynamicRows!()
                .OfType<CustomValueSetting<ValueRowState>>()
                .Single(r => r.Read().Caption == "Quick notes")
                .Read();
            Assert.True(quickNotes.Dimmed);
            Assert.Equal("module is off", quickNotes.Detail);
            Assert.NotNull(quickNotes.DetailLink);
            Assert.Equal("turn on..", quickNotes.DetailLink!.Caption);

            ValueRowState caseRow = groups.Single(g => g.Id == "keys/fixed").DynamicRows!()
                .OfType<CustomValueSetting<ValueRowState>>()
                .Single(r => r.Read().Caption == "Case flip")
                .Read();
            Assert.False(caseRow.Dimmed);
            Assert.Contains("this one runs", caseRow.Detail, StringComparison.Ordinal);

            ValueRowState conversionRow = groups.Single(g => g.Id == "keys/conversions").DynamicRows!()
                .OfType<CustomValueSetting<ValueRowState>>()
                .Single()
                .Read();
            Assert.Contains("the other runs", conversionRow.Detail, StringComparison.Ordinal);

            BoolSetting deferRdp = groups.Single(g => g.Id == "hotkeys/switches").Rows.OfType<BoolSetting>()
                .Single(r => r.Id == "setting.defer-rdp");
            Assert.Equal("Yield hotkeys to Remote Desktop", deferRdp.Caption);
            foreach (string lang in Localization.Names)
            {
                string caption = Localization.Translate(lang, "Yield hotkeys to Remote Desktop");
                Assert.DoesNotContain("mstsc", caption, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("msrdc", caption, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("хотке", caption, StringComparison.OrdinalIgnoreCase);
            }
            Assert.DoesNotContain("хотке", Localization.Translate("Русский", deferRdp.Description), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("хотке", Localization.Translate("Українська", deferRdp.Description), StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void TheGlyphsTheKitDrawsByItselfAreVendored()
        {
            var glyphs = new CyrFlipKitGlyphs();
            foreach (string id in new[] { "nav.dropdown", "nav.menu", "nav.more", "nav.open-external", "status.locked" })
                Assert.NotNull(glyphs.TryGetGlyphGeometry(id));

            // CYRFLP-0619: every vendored glyph (incl. Sza.ScheduledKit's app.schedule, CYRFLP-0488) resolves to a frozen
            // non-empty geometry from KitGlyphPack.Default.
            Assert.Null(glyphs.TryGetGlyphGeometry(""));
            foreach (GlyphRecord record in Glyphs.All)
            {
                System.Windows.Media.Geometry? geom = glyphs.TryGetGlyphGeometry(record.Id);
                Assert.NotNull(geom);
                Assert.True(geom!.IsFrozen, record.Id);
                Assert.False(geom.Bounds.IsEmpty, record.Id);
            }

            // app.shortcuts keeps fill-rule="evenodd" hollow key caps and solid center plus.
            System.Windows.Media.Geometry shortcuts = glyphs.TryGetGlyphGeometry(AppGlyphs.Shortcuts)!;
            Assert.True(shortcuts.FillContains(new System.Windows.Point(3, 12)));
            Assert.False(shortcuts.FillContains(new System.Windows.Point(5.5, 12)));
            Assert.True(shortcuts.FillContains(new System.Windows.Point(12, 11.6)));

            // app.schedule (3 <path> elements in uikit-glyphs.json) keeps overlap and hand filled, clock face hollow.
            System.Windows.Media.Geometry schedule = glyphs.TryGetGlyphGeometry("app.schedule")!;
            Assert.True(schedule.FillContains(new System.Windows.Point(19, 16.5)));
            Assert.True(schedule.FillContains(new System.Windows.Point(11.3, 8)));
            Assert.False(schedule.FillContains(new System.Windows.Point(8, 11.5)));

            // action.pin--off renders as a widened outline with hollow head, action.pin stays filled.
            System.Windows.Media.Geometry pinOff = glyphs.TryGetGlyphGeometry(AppGlyphs.PinOff)!;
            System.Windows.Media.Geometry pinOn = glyphs.TryGetGlyphGeometry(AppGlyphs.Pin)!;
            Assert.False(pinOff.FillContains(new System.Windows.Point(12, 7.2)));
            Assert.True(pinOn.FillContains(new System.Windows.Point(12, 7.2)));
        }

        [Fact]
        public void TrafficLightAddFieldIsSingleLineAndRoutesEnterKeys()
        {
            using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
            var session = new SettingsShellSession(Config(), _ => { });
            SettingGroup targets = Groups(session, nameof(SettingsPageKey.TrafficLight))
                .Single(g => g.Id == "trafficlight/targets");
            var addRow = Assert.IsType<TextSetting>(
                targets.DynamicRows!().Single(r => r.Id == "setting.traffic-light-add"));
            Assert.Equal(1, addRow.Lines);
            Assert.True(addRow.LtrValue);
            Assert.NotNull(session.TrafficLightAddSubmit);
            Assert.NotNull(session.TrafficLightAddCancel);

            addRow.Write("localhost");
            Assert.Equal("localhost", addRow.Read());

            var submissions = new List<bool>();
            int cancels = 0;
            Assert.True(ToolWindowHostBridge.HandleSingleLineSubmitKey(
                System.Windows.Input.Key.Enter, System.Windows.Input.ModifierKeys.None,
                () => false, d => submissions.Add(d)));
            Assert.True(ToolWindowHostBridge.HandleSingleLineSubmitKey(
                System.Windows.Input.Key.Enter, System.Windows.Input.ModifierKeys.Shift,
                () => false, d => submissions.Add(d)));
            Assert.False(ToolWindowHostBridge.HandleSingleLineSubmitKey(
                System.Windows.Input.Key.Enter, System.Windows.Input.ModifierKeys.Control,
                () => false, d => submissions.Add(d)));
            Assert.False(ToolWindowHostBridge.HandleSingleLineSubmitKey(
                System.Windows.Input.Key.Escape, System.Windows.Input.ModifierKeys.None,
                () => false, d => submissions.Add(d)));
            Assert.True(ToolWindowHostBridge.HandleSingleLineSubmitKey(
                System.Windows.Input.Key.Escape, System.Windows.Input.ModifierKeys.None,
                () => { cancels++; return true; }, d => submissions.Add(d)));
            Assert.Equal(new[] { false, true }, submissions);
            Assert.Equal(1, cancels);

            var stubRow = new { Id = "setting.traffic-light-add", Scope = new { Session = (IPageSession?)null } };
            var otherRow = new { Id = "setting.other", Scope = new { Session = (IPageSession?)null } };
            Assert.True(ToolWindowHostBridge.TryGetTextRowTarget(stubRow, "setting.traffic-light-add", out IPageSession? matched));
            Assert.Null(matched);
            Assert.False(ToolWindowHostBridge.TryGetTextRowTarget(otherRow, "setting.traffic-light-add", out _));
            Assert.False(ToolWindowHostBridge.TryGetTextRowTarget(null, "setting.traffic-light-add", out _));
        }

        private sealed class RecordingPageSession : IPageSession
        {
            public int RefreshCount { get; private set; }
            public IntPtr OwnerHandle => IntPtr.Zero;
            public System.Threading.CancellationToken Cancel => System.Threading.CancellationToken.None;
            public System.Threading.Tasks.Task RefreshAsync() { RefreshCount++; return System.Threading.Tasks.Task.CompletedTask; }
            public void Notify(string text, Tone tone = Tone.Neutral) { }
            public void Navigate(string pageId, string? rowId = null) { }
            public void OpenWindow(string windowId, string? pageId = null) { }
            public System.Threading.Tasks.Task<DialogOutcome> ShowAsync(DialogSpec dialog) => throw new NotSupportedException();
            public System.Threading.Tasks.Task<DialogOutcome> RunAsync(ProgressDialog job) => throw new NotSupportedException();
            public void CloseWindow(object? result = null) { }
            public System.Threading.Tasks.Task RunInStatusAsync(string caption, Func<Sza.UiKit.Model.IProgressSink, System.Threading.CancellationToken, System.Threading.Tasks.Task> work) => throw new NotSupportedException();
            public void SetTitleDetail(string text) { }
            public void SetStatus(string text, Tone tone = Tone.Neutral) { }
        }

        [Fact]
        public void WindowsLanguagesRestoreButtonEnablesImmediatelyAfterBackupRefresh()
        {
            ModernTestHelpers.RunOnSta(() =>
            {
                using IDisposable scope = ModernTestHelpers.IsolateRegistry(out FakeUserRegistry root);
                using (IRuntimeRegistryKey preload = root.CreateSubKey(@"Keyboard Layout\Preload"))
                {
                    preload.SetValue("1", "00000409", Microsoft.Win32.RegistryValueKind.String);
                    preload.SetValue("2", "00000419", Microsoft.Win32.RegistryValueKind.String);
                }
                using (IRuntimeRegistryKey profile = root.CreateSubKey(@"Control Panel\International\User Profile"))
                {
                    profile.SetValue("Languages", new[] { "en-US", "ru" }, Microsoft.Win32.RegistryValueKind.MultiString);
                }
                using (IRuntimeRegistryKey en = root.CreateSubKey(@"Control Panel\International\User Profile\en-US"))
                {
                    en.SetValue("0409:00000409", 1, Microsoft.Win32.RegistryValueKind.DWord);
                }
                using (IRuntimeRegistryKey ru = root.CreateSubKey(@"Control Panel\International\User Profile\ru"))
                {
                    ru.SetValue("0419:00000419", 1, Microsoft.Win32.RegistryValueKind.DWord);
                }

                AppConfig config = Config();
                config.InputLayoutsBackup = "";
                var committed = new List<string>();
                var pageSession = new RecordingPageSession();
                var shellSession = new SettingsShellSession(config, area => committed.Add(area));
                SettingGroup layouts = Groups(shellSession, nameof(SettingsPageKey.WindowsLanguages))
                    .Single(g => g.Id == "languages/layouts");

                var kitAsm = typeof(SettingGroup).Assembly;
                var rowScopeType = kitAsm.GetType("Sza.UiKit.Rows.RowScope", true)!;
                var groupModelType = kitAsm.GetType("Sza.UiKit.Rows.GroupModel", true)!;
                var host = new CyrFlipKitHost("English");
                object rowScope = Activator.CreateInstance(rowScopeType, host, pageSession, "WindowsLanguages")!;
                object groupModel = Activator.CreateInstance(groupModelType, layouts, rowScope, null)!;

                var find = groupModelType.GetMethod("Find", new[] { typeof(string) })!;
                object restoreRow = find.Invoke(groupModel, new object[] { "languages.restore-layouts" })!;
                var rowType = restoreRow.GetType();
                var isEnabledProp = rowType.GetProperty("IsEnabled")!;
                var isReasonShownProp = rowType.GetProperty("IsReasonShown")!;
                var commandBarHostProp = rowType.GetProperty("CommandBarHost")!;
                object strip = commandBarHostProp.GetValue(restoreRow)!;
                var buttonsProp = strip.GetType().GetProperty("Buttons", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!;
                System.Windows.Controls.Button GetButton() => ((IReadOnlyList<System.Windows.Controls.Button>)buttonsProp.GetValue(strip)!).Single();

                Assert.False((bool)isEnabledProp.GetValue(restoreRow)!);
                Assert.True((bool)isReasonShownProp.GetValue(restoreRow)!);
                Assert.False(GetButton().IsEnabled);

                var page = new WindowsLanguagesPage(shellSession);
                var ensureBackups = typeof(WindowsLanguagesPage).GetMethod("EnsureSystemBackups", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                bool ok = (bool)ensureBackups.Invoke(page, new object?[] { IntPtr.Zero, pageSession })!;
                Assert.True(ok);
                Assert.Contains(SettingsAreas.SystemState, committed);
                Assert.NotEmpty(config.InputLayoutsBackup);
                Assert.Equal(1, pageSession.RefreshCount);

                groupModelType.GetMethod("Refresh")!.Invoke(groupModel, null);
                Assert.True((bool)isEnabledProp.GetValue(restoreRow)!);
                Assert.False((bool)isReasonShownProp.GetValue(restoreRow)!);
                Assert.True(GetButton().IsEnabled);

                var noticeShownField = typeof(WindowsLanguagesPage).GetField("_layoutNoticeShown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                noticeShownField.SetValue(page, true);
                var notify = typeof(WindowsLanguagesPage).GetMethod("NotifyLayoutChangeOnce", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                notify.Invoke(page, new object?[] { IntPtr.Zero, pageSession });
                Assert.Equal(2, pageSession.RefreshCount);
            });
        }

        [Fact]
        public void TrafficLightEnterSubmitSurvivesSearchIndexRebuildAndClearsEditingRow()
        {
            ModernTestHelpers.RunOnSta(() =>
            {
                using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
                AppConfig config = Config();
                config.TrafficLightTargets.Clear();
                var pageSession = new RecordingPageSession();
                var shellSession = new SettingsShellSession(config, _ => { });
                PageNode node = SettingsShell.Spec(shellSession).Tree().Sections
                    .SelectMany(s => s.Entries).OfType<PageNode>()
                    .Single(n => n.Id == nameof(SettingsPageKey.TrafficLight));

                // First call simulates PageHost building the visible page.
                SettingGroup targets = ((SettingsPage)node.Content!()).Groups.Single(g => g.Id == "trafficlight/targets");
                var kitAsm = typeof(SettingGroup).Assembly;
                var rowScopeType = kitAsm.GetType("Sza.UiKit.Rows.RowScope", true)!;
                var groupModelType = kitAsm.GetType("Sza.UiKit.Rows.GroupModel", true)!;
                var host = new CyrFlipKitHost("English");
                object rowScope = Activator.CreateInstance(rowScopeType, host, pageSession, "TrafficLight")!;
                object groupModel = Activator.CreateInstance(groupModelType, targets, rowScope, null)!;

                // Second call simulates SearchIndex.IndexPageRows indexing the page after it opened.
                _ = node.Content!();

                var find = groupModelType.GetMethod("Find", new[] { typeof(string) })!;
                var refresh = groupModelType.GetMethod("Refresh")!;
                object textRow = find.Invoke(groupModel, new object[] { "setting.traffic-light-add" })!;
                object actionsRow = find.Invoke(groupModel, new object[] { "trafficlight.add-actions" })!;
                object statusRow = find.Invoke(groupModel, new object[] { "trafficlight.add-status" })!;

                var textProp = textRow.GetType().GetProperty("Text")!;
                var isEditingProp = textRow.GetType().GetProperty("IsEditing")!;
                var statusTextProp = statusRow.GetType().GetProperty("Text")!;
                var statusShownProp = statusRow.GetType().GetProperty("IsShown")!;
                var commandBarHostProp = actionsRow.GetType().GetProperty("CommandBarHost")!;

                textProp.SetValue(textRow, @"C:\");
                Assert.True((bool)isEditingProp.GetValue(textRow)!);

                Assert.True(ToolWindowHostBridge.TryGetTextRowTarget(textRow, "setting.traffic-light-add", out IPageSession? matched));
                Assert.Same(pageSession, matched);

                Assert.True(ToolWindowHostBridge.CommitTextRowEdit(textRow));
                Assert.False((bool)isEditingProp.GetValue(textRow)!);

                Assert.NotNull(shellSession.TrafficLightAddSubmit);
                shellSession.TrafficLightAddSubmit!(@"C:\", false, matched);
                refresh.Invoke(groupModel, null);

                TrafficLightTarget added = Assert.Single(config.TrafficLightTargets);
                Assert.Equal("drive", added.Kind);
                Assert.Contains("C:", added.Address, StringComparison.OrdinalIgnoreCase);
                Assert.Equal("", (string)textProp.GetValue(textRow)!);
                Assert.False((bool)isEditingProp.GetValue(textRow)!);
                Assert.True((bool)statusShownProp.GetValue(statusRow)!);
                string statusText = (string)statusTextProp.GetValue(statusRow)!;
                Assert.NotEmpty(statusText);
                Assert.Contains("C:", statusText, StringComparison.OrdinalIgnoreCase);

                object strip = commandBarHostProp.GetValue(actionsRow)!;
                var buttonsProp = strip.GetType().GetProperty("Buttons", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!;
                var buttons = (IReadOnlyList<System.Windows.Controls.Button>)buttonsProp.GetValue(strip)!;
                System.Windows.Controls.Button undoButton = buttons.Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "undo");
                Assert.Equal(System.Windows.Visibility.Visible, undoButton.Visibility);

                // Simulate LostKeyboardFocus after Tab: must not overwrite _addText or clear status.
                Assert.True(ToolWindowHostBridge.CommitTextRowEdit(textRow));
                refresh.Invoke(groupModel, null);
                Assert.Equal("", (string)textProp.GetValue(textRow)!);
                Assert.True((bool)statusShownProp.GetValue(statusRow)!);
                Assert.Equal(statusText, (string)statusTextProp.GetValue(statusRow)!);
            });
        }

        [Fact]
        public void TrafficLightWindowShowBoardNonActivatingGuardsCoverPinnedAndMinimizedStates()
        {
            Assert.True(TrafficLightWindow.ShouldSuppressTopMostOnShow(visible: false, takeFocus: false, topMost: true));
            Assert.False(TrafficLightWindow.ShouldSuppressTopMostOnShow(visible: true, takeFocus: false, topMost: true));
            Assert.False(TrafficLightWindow.ShouldSuppressTopMostOnShow(visible: false, takeFocus: true, topMost: true));
            Assert.False(TrafficLightWindow.ShouldSuppressTopMostOnShow(visible: false, takeFocus: false, topMost: false));

            Assert.True(TrafficLightWindow.ShouldRestoreWithoutActivation(visible: true, takeFocus: false, System.Windows.Forms.FormWindowState.Minimized));
            Assert.True(TrafficLightWindow.ShouldRestoreWithoutActivation(visible: true, takeFocus: false, System.Windows.Forms.FormWindowState.Maximized));
            Assert.False(TrafficLightWindow.ShouldRestoreWithoutActivation(visible: true, takeFocus: false, System.Windows.Forms.FormWindowState.Normal));
            Assert.False(TrafficLightWindow.ShouldRestoreWithoutActivation(visible: true, takeFocus: true, System.Windows.Forms.FormWindowState.Minimized));
            Assert.False(TrafficLightWindow.ShouldRestoreWithoutActivation(visible: false, takeFocus: false, System.Windows.Forms.FormWindowState.Minimized));

            Assert.False(ToolWindowHostBridge.CommitTextRowEdit(null));
            Assert.False(ToolWindowHostBridge.CommitTextRowEdit(new object()));
        }
    }
}
