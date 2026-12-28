using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CyrFlip.Modern.Host;
using CyrFlip.Modern.Ui;
using Sza.UiKit.Host;
using Sza.UiKit.Model;
using Xunit;

namespace CyrFlip.Modern.Tests
{
    /// <summary>
    /// Unit tests for <c>personal</c>/<c>strict</c> visibility, <c>my-devices</c> element IDs/actions,
    /// read-only <c>my-devices-log</c>, quiet <c>my-devices-upgrade-offer</c>, and the local Exchange Server
    /// <c>access-mode</c> selector (CYRFLP-0603). No WPF window is launched.
    /// </summary>
    public class ModernPersonalAccessUiTests
    {
        private static SettingGroup GroupById(SettingsPage page, string id)
            => page.Groups.Single(g => g.Id == id);

        [Fact]
        public async Task PersonalModeHidesT2T3ShowsMyDevicesAndReadOnlyLogAndWiresActions()
        {
            using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
            var viewModel = new RemoteCommandsView
            {
                Listening = true,
                PersonalMode = true,
                HasLinkedCircle = true,
                Log = new[] { "2026-12-27 12:00:00 | Phone (a1b2c3d4) | status | safe | done | exit 0" },
                Entries =
                {
                    new RemoteCommandsEntryView
                    {
                        EntryId = "e1",
                        Label = "alice @ nas.example.org",
                        ServerCommand = true,
                        ServerCircleKnown = true,
                        ServerCircle = false,
                        State = RemoteStreamState.Online,
                        Devices =
                        {
                            new RemoteCommandsDeviceView
                            {
                                DeviceId = "d-phone", Name = "Phone", Product = "fms-android",
                                Online = true, CommandCapable = true, CircleCapable = true, CircleVerified = true,
                            },
                            new RemoteCommandsDeviceView
                            {
                                DeviceId = "d-old", Name = "OldPC", Product = "fms-windows",
                                Online = true, CommandCapable = true, CircleCapable = false, CircleVerified = false,
                            },
                            new RemoteCommandsDeviceView
                            {
                                DeviceId = "d-rogue", Name = "Rogue", Product = "fms-windows",
                                Online = true, CommandCapable = true, CircleCapable = true, CircleVerified = false,
                            },
                        },
                    },
                },
            };
            viewModel.Pending.Add(new RemoteConsentPending { Id = 42, DeviceName = "Phone", Verb = "status", Risk = "safe" });

            var config = new AppConfig { UiLanguage = "English", ExternalControlView = "this" };
            using var view = ExternalControlWindowView.CreateHeadlessForTest(config, "English", () => viewModel);

            (string Entry, string Device)? picked = null;
            (string Entry, string Device)? removed = null;
            bool linkOpened = false;
            view.PickTarget = (e, d) => picked = (e, d);
            view.RemoveDevice = (e, d) => removed = (e, d);
            view.OpenLinkScreen = () => linkOpened = true;

            SettingsPage page = view.BuildPage();
            SettingGroup t2 = GroupById(page, "t2");
            SettingGroup t3 = GroupById(page, "t3");
            SettingGroup t5 = GroupById(page, "t5");
            SettingGroup myDevices = GroupById(page, RemoteControlMyDevices.MyDevicesId);
            SettingGroup myDevicesLog = GroupById(page, RemoteControlMyDevices.LogId);
            SettingGroup c1 = GroupById(page, "c1");

            Assert.False(t2.VisibleWhen!());
            Assert.False(t3.VisibleWhen!());
            Assert.False(t5.VisibleWhen!());
            Assert.True(myDevices.VisibleWhen!());
            Assert.True(myDevicesLog.VisibleWhen!());

            SettingBase[] rows = myDevices.DynamicRows!();
            KitCommand addCmd = rows.OfType<ActionSetting>().SelectMany(a => a.Commands)
                .Single(c => c.Id == RemoteControlMyDevices.AddId);
            await addCmd.Run(null!);
            Assert.True(linkOpened);

            Assert.Contains(rows.OfType<InfoSetting>(), i => i.Id == RemoteControlMyDevices.ServerUpdateId);
            Assert.Contains(rows.OfType<InfoSetting>(), i => i.Id == RemoteControlMyDevices.UpdateDeviceId);
            Assert.DoesNotContain(rows.OfType<InfoSetting>(), i => i.Id == RemoteControlMyDevices.EmptyId);

            // Linked device at index 1 has .control and .remove; storage-only .open-files is omitted.
            InfoSetting row1 = rows.OfType<InfoSetting>().Single(i => i.Id == "my-device.1");
            Assert.Contains("Phone", row1.Value());
            Assert.Contains("FastMediaSorter", row1.Value());
            KitCommand[] allCmds = rows.OfType<ActionSetting>().SelectMany(a => a.Commands).ToArray();
            Assert.DoesNotContain(allCmds, c => c.Id.EndsWith(".open-files", StringComparison.Ordinal));
            Assert.DoesNotContain(allCmds, c => c.Id == "my-device.3.control" || c.Id == "my-device.3.remove"); // Rogue omitted.

            // Non-circle-v1 peer at index 2 omits .control and keeps .remove.
            Assert.DoesNotContain(allCmds, c => c.Id == "my-device.2.control");
            Assert.Contains(allCmds, c => c.Id == "my-device.2.remove");

            KitCommand remove1 = allCmds.Single(c => c.Id == "my-device.1.remove");
            await remove1.Run(null!);
            Assert.Equal(("e1", "d-phone"), removed);

            // Read-only my-devices-log has Recent requests + open-log and NO Clear button.
            SettingBase[] logRows = myDevicesLog.DynamicRows!();
            Assert.Contains(logRows.OfType<InfoSetting>(), i => i.Id == "recent-requests" && i.Value().Contains("Phone"));
            KitCommand[] logCmds = logRows.OfType<ActionSetting>().SelectMany(a => a.Commands).ToArray();
            Assert.Single(logCmds);
            Assert.Equal("open-log", logCmds[0].Id);

            // .control switches to view-control (C1-C3) and invokes PickTarget.
            KitCommand control1 = allCmds.Single(c => c.Id == "my-device.1.control");
            Assert.True(control1.CanRun!(null!));
            await control1.Run(null!);
            Assert.Equal(("e1", "d-phone"), picked);
            Assert.True(c1.VisibleWhen!());
            Assert.False(myDevices.VisibleWhen!());
        }

        [Fact]
        public void PersonalModeShowsEmptyStateWhenNoLinkedOrPendingDevices()
        {
            var viewModel = new RemoteCommandsView { Listening = true, PersonalMode = true };
            var config = new AppConfig { UiLanguage = "English", ExternalControlView = "this" };
            using var view = ExternalControlWindowView.CreateHeadlessForTest(config, "English", () => viewModel);
            SettingGroup myDevices = GroupById(view.BuildPage(), RemoteControlMyDevices.MyDevicesId);
            Assert.Contains(myDevices.DynamicRows!().OfType<InfoSetting>(), i => i.Id == RemoteControlMyDevices.EmptyId);
        }

        [Fact]
        public async Task StrictModeShowsT2T3AndQuietUpgradeOfferOnlyWhenUnlinked()
        {
            var viewModel = new RemoteCommandsView { Listening = true, PersonalMode = false, HasLinkedCircle = false };
            viewModel.Pending.Add(new RemoteConsentPending { Id = 7, DeviceName = "Tablet", Verb = "status", Risk = "safe" });
            var config = new AppConfig { UiLanguage = "English", ExternalControlView = "this" };
            using var view = ExternalControlWindowView.CreateHeadlessForTest(config, "English", () => viewModel);

            bool linkOpened = false;
            view.OpenLinkScreen = () => linkOpened = true;

            SettingsPage page = view.BuildPage();
            SettingGroup t2 = GroupById(page, "t2");
            SettingGroup t3 = GroupById(page, "t3");
            SettingGroup t5 = GroupById(page, "t5");
            SettingGroup myDevices = GroupById(page, RemoteControlMyDevices.MyDevicesId);
            SettingGroup myDevicesLog = GroupById(page, RemoteControlMyDevices.LogId);

            Assert.True(t2.VisibleWhen!());
            Assert.True(t3.VisibleWhen!());
            Assert.True(t5.VisibleWhen!());
            Assert.False(myDevicesLog.VisibleWhen!());
            Assert.True(myDevices.VisibleWhen!());

            KitCommand offer = myDevices.DynamicRows!().OfType<ActionSetting>()
                .SelectMany(a => a.Commands)
                .Single(c => c.Id == RemoteControlMyDevices.UpgradeOfferId);
            await offer.Run(null!);
            Assert.True(linkOpened);

            viewModel.HasLinkedCircle = true;
            Assert.False(myDevices.VisibleWhen!());

            // Toggling personal -> strict restores T2/T3 immediately.
            viewModel.PersonalMode = true;
            Assert.False(t2.VisibleWhen!());
            Assert.False(t3.VisibleWhen!());
            viewModel.PersonalMode = false;
            Assert.True(t2.VisibleWhen!());
            Assert.True(t3.VisibleWhen!());
        }

        [Fact]
        public void ExchangeServerSettingsOffersSingleLocalAccessModeChoiceAndPersistsGroupState()
        {
            using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
            string? requestedMode = null;
            var config = new AppConfig
            {
                UiLanguage = "English",
                EnableExchangeClipboard = false,
                RemoteAccessMode = AppConfig.RemoteAccessModeStrict,
            };
            var session = new SettingsShellSession(config, _ => { }, request: (area, value) =>
            {
                if (area == SettingsAreas.RemoteAccessMode) requestedMode = value as string;
            });

            PageNode node = SettingsShell.Spec(session)
                .Tree().Sections.SelectMany(s => s.Entries).OfType<PageNode>()
                .Single(n => n.Id == nameof(SettingsPageKey.ExchangeServer));
            var page = (SettingsPage)node.Content!();
            SettingGroup group = GroupById(page, "exchange/access-mode");

            ChoiceSetting modeChoice = group.Rows.OfType<ChoiceSetting>().Single(r => r.Id == RemoteControlMyDevices.AccessModeId);
            Assert.Equal(ChoiceStyle.Radio, modeChoice.Style);
            Assert.Equal(ApplyMode.AtOnce, modeChoice.Apply);
            Assert.Null(modeChoice.EnabledWhen); // Never gated by EnableExchangeClipboard.
            ChoiceItem[] items = modeChoice.Choices!();
            Assert.Equal(
                new[] { RemoteControlMyDevices.AccessModePersonalId, RemoteControlMyDevices.AccessModeStrictId },
                items.Select(i => i.AutomationId));
            Assert.Equal(AppConfig.RemoteAccessModeStrict, modeChoice.Read());

            InfoSetting note = group.Rows.OfType<InfoSetting>().Single(r => r.Id == RemoteControlMyDevices.AccessModeNoteId);
            Assert.False(string.IsNullOrWhiteSpace(note.Value()));

            modeChoice.Write(AppConfig.RemoteAccessModePersonal);
            Assert.Equal(AppConfig.RemoteAccessModePersonal, requestedMode);

            // Group expansion prefix "exchange" is mapped in SettingsGroupStateBridge.
            var nav = new NavState();
            SettingsGroupStateBridge.Apply("exchange/access-mode=0", nav);
            Assert.False(nav.Pages[nameof(SettingsPageKey.ExchangeServer)].Groups["exchange/access-mode"]);
            string merged = SettingsGroupStateBridge.Merge("", nav);
            Assert.Contains("exchange/access-mode=0", merged);
        }
    }
}
