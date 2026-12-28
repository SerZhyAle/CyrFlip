using CyrFlip.Modern.Host;
using Sza.UiKit.Host;
using Xunit;

namespace CyrFlip.Modern.Tests
{
    public class ModernSettingsGroupStateTests
    {
        [Fact]
        public void StoredExpansionSurvivesANewHost()
        {
            var config = new AppConfig { SettingsGroupsState = "general/language=0;keys/mouse=1;retired/group=0" };
            var host = new CyrFlipKitHost("English");
            host.BindSettingsGroups(config);

            NavState state = host.LoadNavState("settings");
            Assert.False(state.Pages["General"].Groups["general/language"]);
            Assert.True(state.Pages["Hotkeys"].Groups["keys/mouse"]);

            state.Pages["General"].Groups["general/language"] = true;
            state.Pages["General"].Groups["general/startup"] = false;
            host.SaveNavState("settings", state);

            Assert.Equal("general/language=1;general/startup=0;keys/mouse=1;retired/group=0", config.SettingsGroupsState);
        }

        [Fact]
        public void OtherWindowsAreNotWritten()
        {
            var config = new AppConfig { SettingsGroupsState = "general/language=0" };
            var host = new CyrFlipKitHost("English");
            host.BindSettingsGroups(config);

            host.SaveNavState("external-control", new NavState());

            Assert.Empty(host.LoadNavState("external-control").Pages ?? new System.Collections.Generic.Dictionary<string, PageState>());
            Assert.Equal("general/language=0", config.SettingsGroupsState);
        }
    }
}
