using System;
using System.Collections.Generic;
using System.Linq;
using CyrFlip.Modern.Host;
using CyrFlip.Modern.Ui;
using Sza.UiKit.Model;
using Xunit;

namespace CyrFlip.Modern.Tests
{
    public class ModernTranslatePageTests
    {
        private sealed class FakeSecretStore : ITranslateSecretStore
        {
            public string Secret = "";
            public string Load() => Secret;
            public void Save(string secret) => Secret = (secret ?? "").Trim();
            public void Delete() => Secret = "";
            public bool HasSecret() => Secret.Length > 0;
        }

        private static SettingsPage BuildTranslatePage(AppConfig config)
        {
            var session = new SettingsShellSession(config, _ => { });
            return new TranslatePage(session).Build();
        }

        private static SettingBase Row(SettingsPage page, string id)
            => page.Groups.SelectMany(g => g.Rows ?? Array.Empty<SettingBase>()).Single(r => r.Id == id);

        [Fact]
        public void OpenAiModeTogglesModeSpecificRowsAndNonLocalWarning()
        {
            using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
            var config = new AppConfig
            {
                UiLanguage = "English",
                EnableTranslate = true,
                TranslateServerMode = TranslateServerModes.Ollama,
                TranslateEndpoint = "",
            };
            SettingsPage page = BuildTranslatePage(config);

            Assert.True(Row(page, "translate.ollama-note").VisibleWhen!());
            Assert.True(Row(page, "translate.actions").VisibleWhen!());
            Assert.True(Row(page, "setting.translate-auto-start").VisibleWhen!());
            Assert.True(Row(page, "setting.translate-keep-alive").VisibleWhen!());
            Assert.False(Row(page, "translate.openai-note").VisibleWhen!());
            Assert.False(Row(page, "setting.translate-access-key").VisibleWhen!());
            Assert.False(Row(page, "translate.openai-actions").VisibleWhen!());
            Assert.False(Row(page, "translate.remote-warning").VisibleWhen!());
            SettingGroup server = page.Groups.Single(g => g.Id == "translate/ollama");
            Assert.Equal("Ollama", server.DynamicCaption!());
            Assert.True(Row(page, "setting.translate-endpoint").VisibleWhen!());
            Assert.True(Row(page, "setting.translate-model").VisibleWhen!());
            Assert.False(Row(page, "setting.translate-endpoint-openai").VisibleWhen!());
            Assert.False(Row(page, "setting.translate-model-openai").VisibleWhen!());

            config.TranslateServerMode = TranslateServerModes.OpenAi;
            Assert.Equal("OpenAI-compatible", server.DynamicCaption!());
            Assert.False(Row(page, "setting.translate-endpoint").VisibleWhen!());
            Assert.False(Row(page, "setting.translate-model").VisibleWhen!());
            var address = Assert.IsType<TextSetting>(Row(page, "setting.translate-endpoint-openai"));
            Assert.True(address.VisibleWhen!());
            Assert.Equal(OllamaClient.DefaultOpenAiEndpoint, address.Placeholder);
            Assert.DoesNotContain("11434", address.Description);
            var openAiModel = Assert.IsType<TextSetting>(Row(page, "setting.translate-model-openai"));
            Assert.True(openAiModel.VisibleWhen!());
            Assert.DoesNotContain("aya", openAiModel.Description);
            Assert.False(Row(page, "translate.ollama-note").VisibleWhen!());
            Assert.False(Row(page, "translate.actions").VisibleWhen!());
            Assert.False(Row(page, "setting.translate-auto-start").VisibleWhen!());
            Assert.False(Row(page, "setting.translate-keep-alive").VisibleWhen!());
            Assert.True(Row(page, "translate.openai-note").VisibleWhen!());
            Assert.True(Row(page, "setting.translate-access-key").VisibleWhen!());
            Assert.True(Row(page, "translate.openai-actions").VisibleWhen!());
            Assert.False(Row(page, "translate.remote-warning").VisibleWhen!());

            config.TranslateEndpoint = "http://192.168.1.50:1234";
            var warning = Assert.IsType<InfoSetting>(Row(page, "translate.remote-warning"));
            Assert.True(warning.VisibleWhen!());
            Assert.Equal(Tone.Warning, warning.Tone!());
            Assert.Contains("192.168.1.50:1234", warning.Value!());

            config.TranslateEndpoint = "http://localhost:1234";
            Assert.False(warning.VisibleWhen!());
        }

        [Fact]
        public void PromptRowsRenderCleanlyWithoutDuplicatingCaptionOrValueInDetail()
        {
            using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
            var config = new AppConfig { UiLanguage = "English", EnableTranslate = true };
            config.TranslateProfiles.Add(new TranslationProfile
            {
                Id = "p1",
                ActionKind = TranslateActionKinds.Prompt,
                PresetKey = TranslationPromptPresets.GrammarKey,
                Hotkey = "Ctrl+Alt+G",
                Enabled = true,
            });
            config.TranslateProfiles.Add(new TranslationProfile
            {
                Id = "p2",
                ActionKind = TranslateActionKinds.Prompt,
                PresetKey = TranslationPromptPresets.CustomKey,
                Label = "",
                CustomPrompt = "Shorten this",
                Hotkey = "Ctrl+Alt+S",
                Enabled = true,
            });

            SettingsPage page = BuildTranslatePage(config);
            SettingGroup directions = page.Groups.Single(g => g.Id == "translate/directions");
            CustomValueSetting<ValueRowState>[] rows = directions.DynamicRows!()
                .OfType<CustomValueSetting<ValueRowState>>().ToArray();

            Assert.Equal(2, rows.Length);
            ValueRowState first = rows[0].Read();
            Assert.Equal("Fix grammar and spelling", first.Caption);
            Assert.Equal("Ctrl+Alt+G", first.Value);
            Assert.DoesNotContain(first.Caption, first.Detail, StringComparison.Ordinal);
            Assert.DoesNotContain(first.Value, first.Detail, StringComparison.OrdinalIgnoreCase);

            ValueRowState second = rows[1].Read();
            Assert.Equal("Shorten this", second.Caption);
            Assert.Equal("Ctrl+Alt+S", second.Value);
        }

        [Fact]
        public void AccessKeySecretSettingDelegatesToTranslateSecretsStore()
        {
            using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
            var store = new FakeSecretStore();
            TranslateSecrets.Use(store);
            try
            {
                var config = new AppConfig
                {
                    UiLanguage = "English",
                    EnableTranslate = true,
                    TranslateServerMode = TranslateServerModes.OpenAi,
                };
                SettingsPage page = BuildTranslatePage(config);
                var secret = Assert.IsType<SecretSetting>(Row(page, "setting.translate-access-key"));

                Assert.False(secret.HasValue!());
                secret.Write!("sk-test-token");
                Assert.True(secret.HasValue!());
                Assert.Equal("sk-test-token", store.Secret);
                secret.Clear!();
                Assert.False(secret.HasValue!());
            }
            finally
            {
                TranslateSecrets.Use(null);
            }
        }
    }
}
