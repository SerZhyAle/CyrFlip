using System;
using CyrFlip.Modern.Ui;
using Sza.UiKit.Model;
using Xunit;

namespace CyrFlip.Modern.Tests
{
    /// <summary>CYRFLP-0345: a group says why it is unavailable once, not under every row.</summary>
    public class SettingsDisabledReasonTests
    {
        private static BoolSetting Row(string id, Func<bool> on)
            => SettingsDependencies.Gate(new BoolSetting(id, id), on, () => on() ? "" : "switch is off");

        [Fact]
        public void OnlyTheFirstGreyedRowOfAGroupCarriesTheReason()
        {
            bool on = false;
            BoolSetting first = Row("a", () => on), second = Row("b", () => on), other = Row("c", () => on);
            SettingsDependencies.SayOncePerGroup(new SettingsPage
            {
                Groups = new[]
                {
                    new SettingGroup("g1", "") { Rows = new SettingBase[] { first, second } },
                    new SettingGroup("g2", "") { Rows = new SettingBase[] { other } },
                },
            });

            Assert.Equal("switch is off", first.DisabledReason!());
            Assert.Equal("", second.DisabledReason!());
            Assert.Equal("switch is off", other.DisabledReason!());
            on = true;
            Assert.Equal("", first.DisabledReason!());
        }
    }
}
