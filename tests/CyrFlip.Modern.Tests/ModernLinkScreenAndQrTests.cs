using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using CyrFlip.Modern.Host;
using CyrFlip.Modern.Ui;
using Sza.UiKit.Dialogs;
using Sza.UiKit.Model;
using Xunit;

namespace CyrFlip.Modern.Tests
{
    /// <summary>
    /// Unit tests for x64 WPF QR rendering (<see cref="QrCodeWpfRenderer"/>), headless
    /// <see cref="LinkDeviceWindowView"/> inviter/joiner/SAS presentation, and <c>help-map.json</c>
    /// registration for CYRFLP-0604. No WPF window is launched.
    /// </summary>
    public class ModernLinkScreenAndQrTests
    {
        private static string ValidTestLinkText()
        {
            string lid = ExchangeE2e.Base64UrlEncode(Enumerable.Repeat((byte)0x11, 16).ToArray());
            string ls = ExchangeE2e.Base64UrlEncode(Enumerable.Repeat((byte)0x22, 32).ToArray());
            string inv = ExchangeE2e.Base64UrlEncode(Enumerable.Repeat((byte)0x33, 16).ToArray());
            string ik = ExchangeE2e.Base64UrlEncode(Enumerable.Repeat((byte)0x44, 32).ToArray());
            return $"FMSLINK1:x=exchange.example.test%3A8443&u=alice&c=HYEDM9W0&lid={lid}&ls={ls}&inv={inv}&ik={ik}&exp=1900000000";
        }

        [Fact]
        public void QrCodeWpfRendererProducesFrozenBitmapSourceAndKitDialogsQrProviderIsWired()
        {
            KitBootstrap.Ensure(language: "English");
            Assert.NotNull(KitDialogs.QrProvider);

            string payload = ValidTestLinkText();
            QrCodeMatrix matrix = QrCodeMatrix.Encode(payload, QrErrorCorrectionLevel.Medium);
            BitmapSource bmp = QrCodeWpfRenderer.Render(matrix, modulePixels: 3);
            Assert.True(bmp.IsFrozen);
            int expected = (matrix.Size + QrCodeMatrix.QuietZone * 2) * 3;
            Assert.Equal(expected, bmp.PixelWidth);
            Assert.Equal(expected, bmp.PixelHeight);

            var fromProvider = KitDialogs.QrProvider!(payload, 220) as BitmapSource;
            Assert.NotNull(fromProvider);
            Assert.True(fromProvider!.IsFrozen);
        }

        [Fact]
        public async Task LinkDeviceWindowViewInviterShowsQrSaveFileAndIncomingSasWithoutAskingMode()
        {
            string linkText = ValidTestLinkText();

            var state = new CircleLinkStateMachine(hasLinkedCircle: true, hasCircleCapableAccount: true, entryId: "e1");
            state.SetInviterLink("e1", linkText, 1900000000);
            state.ShowIncomingSas(new CircleIncomingSasPrompt
            {
                EntryId = "e1", SessionId = "s1", DeviceId = "d2", DeviceName = "Phone", SasCode = "482 910",
            });

            using var view = LinkDeviceWindowView.CreateHeadlessForTest("English", state);
            bool? answered = null;
            view.AnswerIncomingSas = ok => answered = ok;

            SettingsPage page = view.BuildPage();
            SettingBase[] rows = page.Groups.Single().DynamicRows!();

            // Never asks which mode (Personal/Strict) to use.
            Assert.DoesNotContain(rows, r => r.Id == RemoteControlMyDevices.AccessModeId);
            Assert.Contains(rows.OfType<InfoSetting>(), i => i.Id == "link-opt-in-note");
            Assert.Contains(rows.OfType<InfoSetting>(), i => i.Id == "link-qr");
            Assert.Contains(rows.OfType<CustomSetting>(), c => c.Id == "link-qr-image");
            Assert.Contains(rows.OfType<InfoSetting>(), i => i.Id == "link-sas-prompt" && i.Value().Contains("Phone"));
            Assert.Contains(rows.OfType<InfoSetting>(), i => i.Id == "link-sas-code" && i.Value().Contains("482 910"));

            KitCommand[] cmds = rows.OfType<ActionSetting>().SelectMany(a => a.Commands).ToArray();
            Assert.Contains(cmds, c => c.Id == "link-file-save");
            KitCommand allow = cmds.Single(c => c.Id == "allow");
            Assert.Contains(cmds, c => c.Id == "decline");
            await allow.Run(null!);
            Assert.True(answered);
        }

        [Fact]
        public async Task LinkDeviceWindowViewJoinerShowsDestinationAndConfirmAfterReadingFile()
        {
            string tempFile = Path.Combine(Path.GetTempPath(), "cyrflip-modern-link-" + Guid.NewGuid().ToString("N") + ".fmslink");
            try
            {
                string linkText = ValidTestLinkText();
                ExchangeCircleLink.WriteFileText(tempFile, linkText);

                var state = new CircleLinkStateMachine(hasLinkedCircle: false, hasCircleCapableAccount: false);
                Assert.True(state.TryOpenLinkFile(tempFile, nowUnix: 1800000000, out _));

                using var view = LinkDeviceWindowView.CreateHeadlessForTest("English", state);
                bool confirmed = false;
                view.ConfirmJoinFile = () => confirmed = true;

                SettingBase[] rows = view.BuildPage().Groups.Single().DynamicRows!();
                Assert.Contains(rows.OfType<InfoSetting>(), i => i.Id == "link-destination" && i.Value() == "exchange.example.test:8443");
                Assert.Contains(rows.OfType<InfoSetting>(), i => i.Id == "link-opt-in-note");
                KitCommand confirm = rows.OfType<ActionSetting>().SelectMany(a => a.Commands).Single(c => c.Id == "link-confirm");
                await confirm.Run(null!);
                Assert.True(confirmed);
            }
            finally
            {
                ExchangeCircleLink.SecureDeleteFile(tempFile);
            }
        }

        [Fact]
        public void HelpMapRegistersLinkDeviceWindowAndCircleActionNotice()
        {
            var byType = ContextHelp.Inventory.surfaces
                .Where(s => !string.IsNullOrEmpty(s.type))
                .ToDictionary(s => s.type, StringComparer.Ordinal);
            Assert.True(byType.ContainsKey("CyrFlip.LinkDeviceWindow"));
            Assert.Equal("inherit", byType["CyrFlip.LinkDeviceWindow"].form);
            Assert.True(byType.ContainsKey("CyrFlip.CircleActionNotice"));
            Assert.Equal("none", byType["CyrFlip.CircleActionNotice"].form);
            Assert.Equal("en/settings-exchangeserver.html", ContextHelp.Resolve("link-device-window", "English"));
        }
    }
}
