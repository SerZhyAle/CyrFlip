using System;
using System.Collections.Generic;
using System.Linq;
using CyrFlip.Modern.Host;
using CyrFlip.Modern.Ui;
using Sza.UiKit.Model;
using Xunit;

namespace CyrFlip.Modern.Tests
{
    /// <summary>
    /// Guards against stale snapshot capture in <c>DynamicRows</c> (CYRFLP-0185): <c>Sza.UiKit 0.6.0</c> keeps
    /// <c>BoolSetting</c>, <c>ChoiceSetting</c>, <c>ActionSetting</c> and <c>TextSetting</c> descriptors by row id
    /// across refreshes without calling <c>Rebind</c>, so kept rows must read live state or change id when their
    /// static descriptor changes. No window is built here.
    /// </summary>
    public class ModernDynamicRowRebindTests
    {
        private static SettingGroup GroupById(SettingsPage page, string id)
            => page.Groups.Single(g => g.Id == id);

        private static RemoteCommandsView ViewWithDevices(
            bool dev1Allowed, string? dev1SafeVerb = null,
            bool dev2Allowed = false, string? dev2SafeVerb = null)
        {
            var dev1 = new RemoteCommandsDeviceView
            {
                DeviceId = "dev-w25",
                Name = "W25",
                Product = "FastMediaSorter",
                Allowed = dev1Allowed,
                Online = true,
            };
            if (!string.IsNullOrEmpty(dev1SafeVerb))
            {
                foreach (string b in RemoteControl.BaseVerbs) dev1.Verbs[b] = dev1SafeVerb!;
                dev1.Classes["safe"] = dev1SafeVerb!;
            }

            var dev2 = new RemoteCommandsDeviceView
            {
                DeviceId = "dev-phone",
                Name = "Phone",
                Product = "fms-android",
                Allowed = dev2Allowed,
                Online = true,
            };
            if (!string.IsNullOrEmpty(dev2SafeVerb))
            {
                foreach (string b in RemoteControl.BaseVerbs) dev2.Verbs[b] = dev2SafeVerb!;
                dev2.Classes["safe"] = dev2SafeVerb!;
            }

            var entry = new RemoteCommandsEntryView
            {
                EntryId = "e1",
                Label = "work",
                ServerCommand = true,
                State = RemoteStreamState.Online,
            };
            entry.Devices.Add(dev1);
            entry.Devices.Add(dev2);

            var view = new RemoteCommandsView { Listening = true };
            view.Entries.Add(entry);
            return view;
        }

        [Fact]
        public async System.Threading.Tasks.Task ExternalControlDeviceAndClassRowsReadLiveViewAcrossRefresh()
        {
            RemoteCommandsView current = ViewWithDevices(dev1Allowed: false);
            using var view = ExternalControlWindowView.CreateHeadlessForTest(
                new AppConfig { UiLanguage = "English" }, "English", () => current);

            IReadOnlyList<RemoteGrantDeviceUpdate>? lastUpdates = null;
            bool saveResult = true;
            view.ApplyGrants = updates =>
            {
                lastUpdates = updates;
                if (!saveResult) return false;
                foreach (RemoteGrantDeviceUpdate u in updates)
                {
                    RemoteCommandsDeviceView dev = current.Entries[0].Devices.Single(d => d.DeviceId == u.DeviceId);
                    dev.Verbs.Clear();
                    foreach (KeyValuePair<string, string> p in u.Verbs) dev.Verbs[p.Key] = p.Value;
                    dev.Allowed = dev.Verbs.Count > 0;
                }
                return true;
            };
            bool confirmDecision = true;
            RemoteAlwaysConfirmation? lastConfirm = null;
            view.ConfirmAlwaysOverride = c => { lastConfirm = c; return confirmDecision; };

            SettingGroup t3 = GroupById(view.BuildPage(), "t3");
            SettingBase[] initialRows = t3.DynamicRows!();

            // When no device is allowed yet, picker opens on "all-devices".
            ChoiceSetting picker = initialRows.OfType<ChoiceSetting>().Single(r => r.Id == "t3-for");
            Assert.Equal(RemoteControlAccessTable.AllDevicesKey, picker.Read());
            Assert.Equal(3, picker.Choices!().Length);

            // ChoiceTableSetting reads groups, row-basics, and triggers ApplyGrants on cell select.
            ChoiceTableSetting table = initialRows.OfType<ChoiceTableSetting>().Single(r => r.Id == "external-control.t3-table");
            ChoiceTableData data0 = table.Read();
            Assert.Equal(RemoteControl.RowBasicsId, data0.Groups[0].Rows[0].Id);
            Assert.Equal("none", data0.Groups[0].Rows[0].SelectedColumnId);

            // Switch to dev1 and grant row-basics = always, then refresh live view so all-devices shows "differs".
            picker.Write("e1|dev-w25");
            await table.SelectCell(new ChoiceTableSelection(false, "safe", RemoteControl.RowBasicsId, RemoteControlAccessTable.ColumnAlways, null!));
            Assert.NotNull(lastUpdates);
            Assert.Equal(RemoteControl.ConsentAlways, lastUpdates![0].Verbs["status"]);

            picker.Write(RemoteControlAccessTable.AllDevicesKey);
            ChoiceTableData mixedData = table.Read();
            Assert.Null(mixedData.Groups[0].Rows[0].SelectedColumnId);
            Assert.Equal("differs", mixedData.Groups[0].Rows[0].Badge);

            // Bulk Safe only updates both devices and exposes the undo bar ("Changed: ...").
            ActionSetting bulkBar = t3.DynamicRows!().OfType<ActionSetting>().Single(r => r.Id == "external-control.t3-bulk");
            KitCommand safeCmd = bulkBar.Commands.Single(c => c.Id == "bulk-safe");
            Assert.True(safeCmd.CanRun!(null!));
            await safeCmd.Run(null!);
            Assert.False(safeCmd.CanRun!(null!));

            InfoSetting undoNotice = t3.DynamicRows!().OfType<InfoSetting>().Single(r => r.Id == "bulk-done");
            Assert.StartsWith("Changed:", undoNotice.Value());
            ActionSetting undoBar = t3.DynamicRows!().OfType<ActionSetting>().Single(r => r.Id == "external-control.t3-undo");

            // Declining "Always allow" confirmation on bulk-always makes no grant write.
            lastUpdates = null;
            confirmDecision = false;
            KitCommand alwaysCmd = bulkBar.Commands.Single(c => c.Id == "bulk-always");
            await alwaysCmd.Run(null!);
            Assert.NotNull(lastConfirm);
            Assert.Null(lastUpdates);

            // Undo restores pre-bulk state.
            await undoBar.Commands.Single(c => c.Id == "undo").Run(null!);
            Assert.DoesNotContain(t3.DynamicRows!(), r => r.Id == "bulk-done");
            Assert.DoesNotContain(t3.DynamicRows!(), r => r.Id == "external-control.t3-undo");

            // Save failure keeps prior state and displays save-failed note.
            saveResult = false;
            await safeCmd.Run(null!);
            Assert.Contains(t3.DynamicRows!(), r => r.Id == "save-failed");
        }

        [Fact]
        public async System.Threading.Tasks.Task ExternalControlTwoViewPanelAndInlineFormFollowLiveView()
        {
            static RemoteTargetVerb Verb(string name, bool requiredText = false, bool optionalDelay = false, string access = RemoteControl.ConsentAlways)
            {
                var args = new List<RemoteTargetArg>();
                if (requiredText) args.Add(new RemoteTargetArg { Name = "text", Title = "Message", Kind = "string", Required = true });
                if (optionalDelay) args.Add(new RemoteTargetArg { Name = "seconds", Title = "Duration", Kind = "int", Required = false });
                return new RemoteTargetVerb
                {
                    Name = name,
                    Risk = "safe",
                    RemoteAccess = access,
                    Args = args,
                };
            }

            var devA = new RemoteController.RemoteTargetDevice
            {
                DeviceId = "dev-a",
                Name = "Phone A",
                Product = "FastMediaSorter",
                Online = true,
                Verbs = new List<RemoteTargetVerb>
                {
                    Verb("device lock"),
                    Verb("device notify", requiredText: true, optionalDelay: true),
                    Verb("device exec", access: RemoteControl.ConsentNone),
                },
            };
            var devB = new RemoteController.RemoteTargetDevice
            {
                DeviceId = "dev-b",
                Name = "Phone B",
                Product = "FastMediaSorter",
                Online = false,
                Verbs = new List<RemoteTargetVerb> { Verb("device ring") },
            };

            var current = new RemoteCommandsView
            {
                Entries =
                {
                    new RemoteCommandsEntryView { EntryId = "e1", Label = "work", ServerCommand = true, State = RemoteStreamState.Online },
                },
                Controller = new RemoteController.ControllerSnapshot
                {
                    ChosenEntry = "e1",
                    ChosenDevice = "dev-a",
                    Chosen = devA,
                },
                Targets =
                {
                    new RemoteTargetRowView { EntryId = "e1", Label = "work", Device = devB },
                    new RemoteTargetRowView { EntryId = "e1", Label = "work", Device = devA },
                },
            };

            using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
            var config = new AppConfig { UiLanguage = "English" };
            using var view = ExternalControlWindowView.CreateHeadlessForTest(config, "English", () => current);

            (string Entry, string Device, string Verb, Dictionary<string, string> Args)? lastSent = null;
            view.SendToTarget = (entryId, deviceId, verb, args) =>
            {
                lastSent = (entryId, deviceId, verb, new Dictionary<string, string>(args));
                return true;
            };
            string? pickedDevice = null;
            view.PickTarget = (_, deviceId) => pickedDevice = deviceId;

            SettingsPage page = view.BuildPage();
            // T2 stands at index 0 above the view switcher; Control others ("control") is default.
            Assert.Equal("t2", page.Groups[0].Id);
            Assert.Equal("external-control/view", page.Groups[1].Id);
            // No header counts its rows: an explanation line is not an item (CYRFLP-0445).
            Assert.All(page.Groups, g => Assert.False(g.ShowRowCount));
            SettingGroup c1 = GroupById(page, "c1");
            SettingGroup t1 = GroupById(page, "t1");
            Assert.True(c1.VisibleWhen!());
            Assert.False(t1.VisibleWhen!());

            // C1 sorts reachable devices first and ignores offline device selection.
            ChoiceSetting targetPicker = c1.DynamicRows!().OfType<ChoiceSetting>().Single();
            ChoiceItem[] c1Choices = targetPicker.Choices!();
            Assert.Equal("e1|dev-a", c1Choices[0].Id);
            Assert.Equal("device.1", c1Choices[0].AutomationId);
            Assert.True(c1Choices[0].IsEnabled);
            Assert.Equal("device.2", c1Choices[1].AutomationId);
            Assert.False(c1Choices[1].IsEnabled);
            targetPicker.Write("e1|dev-b");
            Assert.Null(pickedDevice);

            // C2 one-press Lock sends immediately without an argument form.
            SettingGroup c2 = GroupById(page, "c2");
            SettingBase[] rowsA = c2.DynamicRows!();
            KitCommand lockBtn = rowsA.OfType<ActionSetting>().SelectMany(a => a.Commands).Single(c => c.Id == "do.device-lock");
            await lockBtn.Run(null!);
            Assert.NotNull(lastSent);
            Assert.Equal("device lock", lastSent!.Value.Verb);

            // Opening inline "Show a message.." form shows required field, "More" hides optional field until toggled.
            KitCommand notifyTrigger = rowsA.OfType<ActionSetting>().SelectMany(a => a.Commands).Single(c => c.Id == "do.device-notify");
            await notifyTrigger.Run(null!);
            SettingBase[] formRows = c2.DynamicRows!();
            TextSetting msgField = formRows.OfType<TextSetting>().Single();
            Assert.Single(formRows.OfType<TextSetting>());
            msgField.Write("Ping!");

            BoolSetting moreToggle = formRows.OfType<BoolSetting>().Single(b => b.Id == "more");
            moreToggle.Write(true);
            SettingBase[] expandedFormRows = c2.DynamicRows!();
            Assert.Equal(2, expandedFormRows.OfType<TextSetting>().Count());
            expandedFormRows.OfType<TextSetting>().Last().Write("10");

            KitCommand sendBtn = expandedFormRows.OfType<ActionSetting>().SelectMany(a => a.Commands).Single(c => c.Id == "send");
            await sendBtn.Run(null!);
            Assert.Equal("device notify", lastSent!.Value.Verb);
            Assert.Equal("Ping!", lastSent.Value.Args["text"]);
            Assert.Equal("10", lastSent.Value.Args["seconds"]);

            // Per-group answer appears in C2 and disabled "not-allowed-there" toggle exposes disallowed verbs when opened.
            devA.GroupAnswers[RemoteControlPanel.GroupPower] = new RemoteTargetAnswer { Verb = "device lock", Status = "done" };
            BoolSetting notAllowedToggle = c2.DynamicRows!().OfType<BoolSetting>().Single(b => b.Id == "not-allowed-there");
            notAllowedToggle.Write(true);
            SettingBase[] withDisallowed = c2.DynamicRows!();
            Assert.Contains(withDisallowed.OfType<InfoSetting>(), i => i.Value().Contains("done"));
            ActionSetting disallowedList = withDisallowed.OfType<ActionSetting>().Single(a => a.Id == "not-allowed-commands");
            Assert.False(disallowedList.Commands.Single().CanRun!(null!));

            // ShowDevices switches to "Who controls this one".
            view.ShowDevices();
            Assert.False(c1.VisibleWhen!());
            Assert.True(t1.VisibleWhen!());
        }

        [Fact]
        public void ExternalControlStateActionRowChangesIdBetweenNoServerAndSignIn()
        {
            var current = new RemoteCommandsView { Listening = true };
            using var view = ExternalControlWindowView.CreateHeadlessForTest(
                new AppConfig { UiLanguage = "English" }, "English", () => current);

            SettingGroup t1 = GroupById(view.BuildPage(), "t1");
            ActionSetting noServerAction = t1.DynamicRows!().OfType<ActionSetting>().Single();

            var signInView = new RemoteCommandsView { Listening = true };
            signInView.Entries.Add(new RemoteCommandsEntryView { EntryId = "e1", ServerCommand = true, NeedsSignIn = true });
            current = signInView;
            view.ReadSource();

            ActionSetting signInAction = t1.DynamicRows!().OfType<ActionSetting>().Single();
            Assert.NotEqual(noServerAction.Id, signInAction.Id);
        }

        [Fact]
        public void HotkeysMouseResetCommandTracksLiveConfig()
        {
            using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
            var config = new AppConfig
            {
                UiLanguage = "English",
                ContextMenuChord = ChordDefaults.MouseChordToken,
            };
            PageNode node = SettingsShell.Spec(new SettingsShellSession(config, _ => { }))
                .Tree().Sections.SelectMany(s => s.Entries).OfType<PageNode>()
                .Single(n => n.Id == nameof(SettingsPageKey.Hotkeys));
            SettingGroup mouseGroup = ((SettingsPage)node.Content!()).Groups.Single(g => g.Id == "keys/mouse");

            CustomValueSetting<ValueRowState> keptMouse = mouseGroup.DynamicRows!().OfType<CustomValueSetting<ValueRowState>>().Single(r => r.Id == "hotkey.mouse");
            KitCommand resetCommand = keptMouse.Read().Commands.Single(c => c.Id == "reset");
            Assert.False(resetCommand.CanRun!(null!));

            // Pick a non-default mouse chord; the kept row's reset command must enable at once.
            string nonDefault = MouseChord.Choices.First(c => !string.Equals(c, ChordDefaults.MouseChordToken, StringComparison.Ordinal));
            config.ContextMenuChord = nonDefault;
            Assert.True(resetCommand.CanRun!(null!));
        }

        [Fact]
        public void ExchangeAccountRowTracksLiveAccountAndReauthTransition()
        {
            using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
            var account = new ExchangeAccountEntry
            {
                Id = "acc-1",
                Host = "example.invalid",
                Login = "u1",
                AccountKind = ExchangeAccountEntry.KindMember,
                SignIn = ExchangeSignInState.SignedOut,
                Features = new List<string> { ExchangeWire.FeatureClipboard, ExchangeWire.FeatureSealed, ExchangeWire.FeatureSettings },
            };
            var config = new AppConfig { UiLanguage = "English", EnableExchangeClipboard = true };
            config.ExchangeClipboardAccounts.Clear();
            config.ExchangeClipboardAccounts.Add(account);

            PageNode node = SettingsShell.Spec(new SettingsShellSession(config, _ => { }))
                .Tree().Sections.SelectMany(s => s.Entries).OfType<PageNode>()
                .Single(n => n.Id == nameof(SettingsPageKey.ExchangeServer));
            SettingGroup accountsGroup = ((SettingsPage)node.Content!()).Groups.Single(g => g.Id == "exchange/accounts");

            ValueRowState firstRow = accountsGroup.DynamicRows!().OfType<CustomValueSetting<ValueRowState>>()
                .Single(r => r.Id == "exchange.account.acc-1").Read();
            Assert.Contains(firstRow.Commands, c => c.Id == "reauth");
            KitCommand saveStd = firstRow.Commands.Single(c => c.Id == "save-standard");
            Assert.False(saveStd.CanRun!(null!));

            // Replace the entry after signing in again: NeedsSignIn becomes false, OffersSignIn becomes false.
            config.ExchangeClipboardAccounts[0] = new ExchangeAccountEntry
            {
                Id = "acc-1",
                Host = "example.invalid",
                Login = "u1",
                AccountKind = ExchangeAccountEntry.KindMember,
                SignIn = ExchangeSignInState.Ok,
                CommandCapable = true,
                Features = new List<string> { ExchangeWire.FeatureClipboard, ExchangeWire.FeatureSealed, ExchangeWire.FeatureSettings },
            };

            // The kept command's CanRun reads the replacement entry from live config, and the kept row reads a state
            // without the "Sign in again.." button.
            Assert.True(saveStd.CanRun!(null!));
            ValueRowState secondRow = accountsGroup.DynamicRows!().OfType<CustomValueSetting<ValueRowState>>()
                .Single(r => r.Id == "exchange.account.acc-1").Read();
            Assert.Equal("u1 @ " + config.ExchangeClipboardAccounts[0].Address, secondRow.Caption);
            Assert.DoesNotContain(secondRow.Commands, c => c.Id == "reauth");
        }
    }
}
