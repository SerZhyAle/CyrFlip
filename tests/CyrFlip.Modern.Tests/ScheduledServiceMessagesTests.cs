using CyrFlip.Modern.Ui;
using Xunit;

namespace CyrFlip.Tests
{
    public sealed class ScheduledServiceMessagesTests
    {
        [Fact]
        public void SuccessSaysNothing() => Assert.Equal("", ScheduledServiceMessages.Describe("ru", true, 0));

        [Theory]
        [InlineData(1223)]
        [InlineData(1326)]
        [InlineData(1073)]
        [InlineData(50)]
        [InlineData(13)]
        public void EveryRefusalIsToldInTheInterfaceLanguage(int exitCode)
        {
            string english = ScheduledServiceMessages.Describe("en", false, exitCode);
            string russian = ScheduledServiceMessages.Describe("ru", false, exitCode);
            Assert.NotEmpty(english);
            Assert.NotEqual(english, russian);
        }

        [Theory]
        [InlineData(ScheduledServiceMessages.RightsScope)]
        [InlineData(ScheduledServiceMessages.RightsForAdmin)]
        [InlineData(ScheduledServiceMessages.RightsAtStart)]
        [InlineData(ScheduledServiceMessages.RightsConsent)]
        [InlineData(ScheduledServiceMessages.PasswordHint)]
        [InlineData(ScheduledServiceMessages.Working)]
        public void TheSwitchTextsHaveARow(string key) => Assert.NotEqual(key, Localization.Translate("ru", key));
    }
}
