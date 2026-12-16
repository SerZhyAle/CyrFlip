using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using CyrFlip;
using Microsoft.Win32;
using Xunit;

namespace CyrFlip.Tests
{
    public class TranslatorEndpointsAndPresetsTests
    {
        private sealed class FakeAuthTransport : IAuthenticatedOllamaTransport
        {
            public string? Body;
            public bool PostSucceeds = true;
            public readonly Queue<string[]> Lines = new Queue<string[]>();
            public readonly List<(string Url, string? Bearer)> Gets = new List<(string, string?)>();
            public readonly List<(string Url, string Body, string? Bearer)> Posts = new List<(string, string, string?)>();
            public bool StopAfterLines;

            public Task<string?> GetStringAsync(string url, int timeoutMs, CancellationToken ct)
                => GetStringAsync(url, null, timeoutMs, ct);

            public Task<string?> GetStringAsync(string url, string? bearerToken, int timeoutMs, CancellationToken ct)
            {
                Gets.Add((url, bearerToken));
                ct.ThrowIfCancellationRequested();
                return Task.FromResult(Body);
            }

            public Task<bool> PostLinesAsync(string url, string json, Action<string> onLine,
                int timeoutMs, int idleTimeoutMs, int maxAnswerMs, CancellationToken ct)
                => PostLinesAsync(url, json, null, onLine, timeoutMs, idleTimeoutMs, maxAnswerMs, ct);

            public Task<bool> PostLinesAsync(string url, string json, string? bearerToken, Action<string> onLine,
                int timeoutMs, int idleTimeoutMs, int maxAnswerMs, CancellationToken ct)
            {
                Posts.Add((url, json, bearerToken));
                if (Lines.Count > 0)
                    foreach (string line in Lines.Dequeue())
                        onLine(line);
                if (StopAfterLines) throw new OperationCanceledException();
                return Task.FromResult(PostSucceeds);
            }
        }

        private sealed class FakeKey : IConfigKey
        {
            public readonly Dictionary<string, object> Values = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            public object? GetValue(string name) => Values.TryGetValue(name, out object? value) ? value : null;
            public void SetValue(string name, object value, RegistryValueKind kind) => Values[name] = value;
        }

        private sealed class InMemoryTranslateSecretStore : ITranslateSecretStore
        {
            public string Secret = "";
            public string Load() => Secret;
            public void Save(string secret) => Secret = (secret ?? "").Trim();
            public void Delete() => Secret = "";
            public bool HasSecret() => Secret.Length > 0;
        }

        [Theory]
        [InlineData(null, "http://localhost:1234")]
        [InlineData("", "http://localhost:1234")]
        [InlineData("   ", "http://localhost:1234")]
        [InlineData("http://localhost:1234", "http://localhost:1234")]
        [InlineData("http://localhost:1234/", "http://localhost:1234")]
        [InlineData("http://localhost:1234/v1", "http://localhost:1234")]
        [InlineData("http://localhost:1234/v1/", "http://localhost:1234")]
        [InlineData("http://localhost:1234/v1/chat/completions", "http://localhost:1234")]
        [InlineData("127.0.0.1:8080/v1", "http://127.0.0.1:8080")]
        [InlineData("http://gpu-box.lan:8000/openai/v1", "http://gpu-box.lan:8000/openai")]
        public void OpenAiEndpointNormalizationHandlesCommonInputShapes(string? entered, string expected)
            => Assert.Equal(expected, OllamaClient.NormalizeBase(entered, openAiCompatible: true));

        [Fact]
        public void OpenAiModelListParsesDataIdsAndDeduplicates()
        {
            List<string> models = OllamaClient.ParseOpenAiModelNames(
                "{\"object\":\"list\",\"data\":[{\"id\":\"local-llama\"},{\"id\":\"qwen2.5-7b\"},{\"id\":\"local-llama\"}]}");
            Assert.Equal(new[] { "local-llama", "qwen2.5-7b" }, models);

            Assert.Empty(OllamaClient.ParseOpenAiModelNames("not json"));
            Assert.Empty(OllamaClient.ParseOpenAiModelNames("{\"data\":null}"));
        }

        [Fact]
        public void OpenAiChunkParserHandlesSseDeltasDoneMessagesAndErrors()
        {
            string c1 = OllamaClient.ParseOpenAiChunk(
                "data: {\"choices\":[{\"delta\":{\"content\":\"Hello\"},\"finish_reason\":null}]}", out bool done1, out string? err1);
            Assert.Equal("Hello", c1);
            Assert.False(done1);
            Assert.Null(err1);

            string c2 = OllamaClient.ParseOpenAiChunk(
                "data:{\"choices\":[{\"delta\":{\"content\":\"!\"},\"finish_reason\":\"stop\"}]}", out bool done2, out string? err2);
            Assert.Equal("!", c2);
            Assert.True(done2);
            Assert.Null(err2);

            string c3 = OllamaClient.ParseOpenAiChunk("data: [DONE]", out bool done3, out string? err3);
            Assert.Equal("", c3);
            Assert.True(done3);
            Assert.Null(err3);

            Assert.Equal("", OllamaClient.ParseOpenAiChunk(": keepalive", out _, out _));
            Assert.Equal("", OllamaClient.ParseOpenAiChunk("event: ping", out _, out _));

            // Non-streamed message fallback
            string c4 = OllamaClient.ParseOpenAiChunk(
                "{\"choices\":[{\"message\":{\"content\":\"Single reply\"},\"finish_reason\":\"stop\"}]}", out bool done4, out _);
            Assert.Equal("Single reply", c4);
            Assert.True(done4);

            // Structured error and FastAPI detail error
            OllamaClient.ParseOpenAiChunk("{\"error\":{\"message\":\"model not loaded\"}}", out _, out string? errObj);
            Assert.Equal("model not loaded", errObj);

            OllamaClient.ParseOpenAiChunk("{\"detail\":\"unauthorized\"}", out _, out string? errDetail);
            Assert.Equal("unauthorized", errDetail);
        }

        [Fact]
        public async Task OpenAiClientUsesV1RoutesMessagesJsonAndBearerTokenOnlyInOpenAiMode()
        {
            var transport = new FakeAuthTransport
            {
                Body = "{\"data\":[{\"id\":\"lmstudio-community/qwen\"}]}",
            };
            transport.Lines.Enqueue(new[]
            {
                "data: {\"choices\":[{\"delta\":{\"content\":\"Hi \"},\"finish_reason\":null}]}",
                "data: {\"choices\":[{\"delta\":{\"content\":\"there\"},\"finish_reason\":\"stop\"}]}",
                "data: [DONE]",
            });

            var openAi = new OllamaClient("http://localhost:1234/v1", TranslateServerModes.OpenAi, "sk-local-123", transport);
            Assert.True(await openAi.ProbeAsync(CancellationToken.None));
            List<string>? models = await openAi.ListModelsAsync(CancellationToken.None);
            Assert.Equal(new[] { "lmstudio-community/qwen" }, models);

            var chunks = new List<string>();
            string? answer = await openAi.GenerateAsync("lmstudio-community/qwen", "sys", "user prompt", -1,
                chunks.Add, 1000, 5000, 0, CancellationToken.None);

            Assert.Equal("Hi there", answer);
            Assert.Equal(new[] { "Hi ", "there" }, chunks);
            Assert.All(transport.Gets, g =>
            {
                Assert.Equal("http://localhost:1234/v1/models", g.Url);
                Assert.Equal("sk-local-123", g.Bearer);
            });
            Assert.Single(transport.Posts);
            Assert.Equal("http://localhost:1234/v1/chat/completions", transport.Posts[0].Url);
            Assert.Equal("sk-local-123", transport.Posts[0].Bearer);
            Assert.Contains("\"messages\":", transport.Posts[0].Body);
            Assert.Contains("\"role\":\"system\"", transport.Posts[0].Body);
            Assert.Contains("\"role\":\"user\"", transport.Posts[0].Body);

            // Ollama mode must NOT send the access key even if one was passed.
            var ollamaTransport = new FakeAuthTransport { Body = "{\"models\":[]}" };
            var ollama = new OllamaClient("http://localhost:11434", TranslateServerModes.Ollama, "sk-should-not-leave", ollamaTransport);
            Assert.True(await ollama.ProbeAsync(CancellationToken.None));
            Assert.Null(ollamaTransport.Gets[0].Bearer);
        }

        [Fact]
        public async Task UnreachableOpenAiServerNeverAutoStartsLocalOllama()
        {
            var transport = new FakeAuthTransport { Body = null };
            int installedChecks = 0;
            int starts = 0;
            var config = new AppConfig
            {
                TranslateServerMode = TranslateServerModes.OpenAi,
                TranslateEndpoint = "http://localhost:1234",
                TranslateAutoStartServer = true,
            };
            var service = new TranslationService(config,
                (ep, mode, key) => new OllamaClient(ep, mode, key, transport),
                () => { installedChecks++; return true; },
                () => { starts++; return true; },
                () => "");

            TranslationResult result = await service.TranslateAsync("Hello", "ru", null, CancellationToken.None);

            Assert.Equal(TranslationStatus.Unreachable, result.Status);
            Assert.Equal("localhost:1234", result.Server);
            Assert.Equal(0, installedChecks);
            Assert.Equal(0, starts);
        }

        [Fact]
        public async Task RunPromptAsyncAcceptsUnchangedAnswerForGrammarPresetAndRetriesOnlyOnEmpty()
        {
            var transport = new FakeAuthTransport { Body = "{\"data\":[{\"id\":\"local-model\"}]}" };
            transport.Lines.Enqueue(new[]
            {
                "data: {\"choices\":[{\"delta\":{\"content\":\"Already clean.\"},\"finish_reason\":\"stop\"}]}",
                "data: [DONE]",
            });
            var config = new AppConfig
            {
                TranslateServerMode = TranslateServerModes.OpenAi,
                TranslateEndpoint = "http://localhost:1234",
            };
            var service = new TranslationService(config,
                (ep, mode, key) => new OllamaClient(ep, mode, key, transport),
                () => false,
                () => false,
                () => "secret-key");

            Assert.True(TranslationPromptPresets.TryGet(TranslationPromptPresets.GrammarKey, out TranslationPromptPreset? preset));
            TranslationResult ok = await service.RunPromptAsync("Already clean.", preset!.Instruction, null, CancellationToken.None);

            Assert.Equal(TranslationStatus.Ok, ok.Status);
            Assert.Equal("Already clean.", ok.Text);
            Assert.Single(transport.Posts);
            Assert.Contains("secret-key", transport.Posts[0].Bearer);
            Assert.Contains(preset.Instruction, transport.Posts[0].Body);

            // Empty answer triggers exactly one retry
            transport.Posts.Clear();
            transport.Lines.Enqueue(new[] { "data: [DONE]" });
            transport.Lines.Enqueue(new[]
            {
                "data: {\"choices\":[{\"delta\":{\"content\":\"Short summary.\"},\"finish_reason\":\"stop\"}]}",
                "data: [DONE]",
            });
            TranslationResult retried = await service.RunPromptAsync("Long text here", "Summarize briefly", null, CancellationToken.None);
            Assert.Equal(TranslationStatus.Ok, retried.Status);
            Assert.Equal("Short summary.", retried.Text);
            Assert.Equal(2, transport.Posts.Count);
        }

        [Fact]
        public void TranslationProfilePreservesLegacyJsonAndSupportsStarterAndCustomPresets()
        {
            List<TranslationProfile> legacy = AppConfig.ReadTranslationProfiles(
                "[{\"Id\":\"r1\",\"TargetLang\":\"de\",\"Hotkey\":\"Ctrl+Alt+D\",\"Enabled\":true}]");
            Assert.Single(legacy);
            Assert.Equal(TranslateActionKinds.Translate, legacy[0].ActionKind);
            Assert.False(legacy[0].IsPrompt);
            Assert.False(AppConfig.SanitizeTranslationProfiles(legacy));

            var grammar = new TranslationProfile
            {
                ActionKind = TranslateActionKinds.Prompt,
                PresetKey = TranslationPromptPresets.GrammarKey,
                Hotkey = "Ctrl+Alt+G",
            };
            Assert.True(grammar.IsPrompt);
            Assert.True(grammar.IsUsable);
            Assert.NotEmpty(grammar.EffectivePrompt);
            Assert.Equal("Fix grammar and spelling", grammar.DisplayLabel("English"));
            Assert.False(ChordDefaults.IsSeededTranslation(grammar));

            var emptyCustom = new TranslationProfile
            {
                ActionKind = TranslateActionKinds.Prompt,
                PresetKey = TranslationPromptPresets.CustomKey,
                Hotkey = "Ctrl+Alt+X",
                CustomPrompt = "   ",
            };
            Assert.False(emptyCustom.IsUsable);

            var custom = new TranslationProfile
            {
                ActionKind = TranslateActionKinds.Prompt,
                PresetKey = TranslationPromptPresets.CustomKey,
                Label = "Rewrite politely",
                CustomPrompt = "Rewrite this politely.",
                Hotkey = "Ctrl+Alt+P",
            };
            Assert.True(custom.IsUsable);
            Assert.Equal("Rewrite this politely.", custom.EffectivePrompt);
            Assert.Equal("Rewrite politely", custom.DisplayLabel("English"));

            TranslationProfile clone = custom.Clone();
            custom.CustomPrompt = "Changed";
            custom.Label = "Changed";
            Assert.Equal("Rewrite this politely.", clone.CustomPrompt);
            Assert.Equal("Rewrite politely", clone.Label);
        }

        [Fact]
        public void TextContextMenuRendersPromptRowsWithTheirOwnCaption()
        {
            var menu = new ContextMenuStrip();
            var state = new TextContextMenuState
            {
                Selection = SelectionState.Present,
                Translations = new List<TextMenuRow>
                {
                    new TextMenuRow("Deutsch", "Ctrl+Alt+D", "t1"),
                    new TextMenuRow("Fix grammar and spelling", "Ctrl+Alt+G", "t2", rawCaption: true),
                },
            };

            TextContextMenu.Rebuild(menu, state, s => s, _ => { }, _ => { }, _ => { }, () => { }, _ => { }, () => { }, null, () => { }, () => { });

            var texts = new List<string>();
            foreach (ToolStripItem item in menu.Items)
                texts.Add(item.Text ?? "");
            Assert.Contains("Translate into Deutsch", texts);
            Assert.Contains("Fix grammar and spelling", texts);
            Assert.DoesNotContain("Translate into Fix grammar and spelling", texts);
        }

        [Fact]
        public void AppConfigRoundTripsTranslateServerModeAndNormalizesUnknownValues()
        {
            var key = new FakeKey();
            var cfg = new AppConfig { TranslateServerMode = TranslateServerModes.OpenAi };
            cfg.SaveTo(key);

            Assert.Equal(TranslateServerModes.OpenAi, key.Values["TranslateServerMode"]);
            AppConfig loaded = AppConfig.LoadFrom(key, out _);
            Assert.Equal(TranslateServerModes.OpenAi, loaded.TranslateServerMode);

            key.Values["TranslateServerMode"] = "unknown-mode";
            AppConfig fallback = AppConfig.LoadFrom(key, out _);
            Assert.Equal(TranslateServerModes.Ollama, fallback.TranslateServerMode);
        }

        [Fact]
        public void TranslateSecretsOverrideStoresAndClearsWithoutTouchingRealRegistry()
        {
            var store = new InMemoryTranslateSecretStore();
            TranslateSecrets.Use(store);
            try
            {
                Assert.False(TranslateSecrets.Current.HasSecret());
                TranslateSecrets.Current.Save("  my-secret  ");
                Assert.True(TranslateSecrets.Current.HasSecret());
                Assert.Equal("my-secret", TranslateSecrets.Current.Load());
                TranslateSecrets.Current.Delete();
                Assert.False(TranslateSecrets.Current.HasSecret());
            }
            finally
            {
                TranslateSecrets.Use(null);
            }
        }
    }
}
