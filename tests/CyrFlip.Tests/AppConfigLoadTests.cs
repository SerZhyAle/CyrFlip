using System;
using System.Collections.Generic;
using System.IO;
using CyrFlip;
using Microsoft.Win32;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>
    /// Ticket S0007 CF-1 / CF-2: a stored value of the wrong kind costs only itself, a table or
    /// snapshot that cannot be read is never saved over, numbers are clamped to what their consumer
    /// can take, and a hand-edited row with nulls or a duplicate id loads repaired instead of crashing
    /// every start. All against an in-memory key - no test touches the developer's real settings.
    /// </summary>
    public class AppConfigLoadTests
    {
        private sealed class FakeKey : IConfigKey
        {
            public readonly Dictionary<string, object> Values = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            public readonly List<string> Written = new List<string>();

            public object? GetValue(string name) => Values.TryGetValue(name, out object? value) ? value : null;

            public void SetValue(string name, object value, RegistryValueKind kind)
            {
                Values[name] = value;
                Written.Add(name);
            }
        }

        private static AppConfig Load(FakeKey key) => AppConfig.LoadFrom(key, out _);

        private const string OneRow = "[{\"Id\":\"a\",\"SourceKlid\":\"00000409\",\"TargetKlid\":\"00000419\",\"Hotkey\":\"Ctrl+Shift+F12\",\"Enabled\":true}]";

        /// <summary>
        /// S0065 E-9: Save answers. A registry the config could not even open (policy-denied,
        /// redirected %LOCALAPPDATA% of the ER-5 feed) marks the whole file unreadable, and Save then
        /// refuses without touching it - the old void Save swallowed that, so no setting change
        /// could ever fail visibly.
        /// </summary>
        [Fact]
        public void SaveAnswersFalseWhenTheRegistryRefusedToOpen()
        {
            AppConfig cfg = AppConfig.Load(() => throw new UnauthorizedAccessException());
            Assert.False(cfg.Save());
        }

        [Fact]
        public void AValueOfTheWrongKindDoesNotCostTheValuesAfterIt()
        {
            var key = new FakeKey();
            key.Values["SettingsTab"] = "";                 // REG_SZ where a DWORD belongs
            key.Values["EnableCaretOverlay"] = new byte[] { 1, 0, 0, 0 };
            key.Values["CaseHotkey"] = "Ctrl+Shift+F7";
            key.Values["LayoutConversionProfiles"] = OneRow;
            key.Values["InputLayoutsBackup"] = "{\"format\":2}";
            key.Values["QuickNoteCount"] = 7;

            AppConfig cfg = Load(key);

            Assert.Equal(0, cfg.SettingsTab);
            Assert.True(cfg.EnableCaretOverlay);             // its default
            Assert.Equal("Ctrl+Shift+F7", cfg.CaseHotkey);
            Assert.Single(cfg.LayoutConversionProfiles);
            Assert.Equal("{\"format\":2}", cfg.InputLayoutsBackup);
            Assert.Equal(7, cfg.QuickNoteCount);
            Assert.Contains("SettingsTab", cfg.UnreadableValues);
            Assert.Contains("EnableCaretOverlay", cfg.UnreadableValues);
            Assert.Equal(2, cfg.UnreadableValues.Count);
        }

        [Theory]
        [InlineData("5", 5)]
        [InlineData(" 12 ", 12)]
        public void ANumberStoredAsTextStillReads(string stored, int expected)
        {
            var key = new FakeKey();
            key.Values["FlipCount"] = stored;

            AppConfig cfg = Load(key);

            Assert.Equal(expected, cfg.FlipCount);
            Assert.Empty(cfg.UnreadableValues);
        }

        [Fact]
        public void AMalformedTableIsLeftOnDiskUntilTheUserEditsIt()
        {
            var key = new FakeKey();
            key.Values["LayoutConversionProfiles"] = "[{broken";

            AppConfig cfg = Load(key);
            Assert.Empty(cfg.LayoutConversionProfiles);
            Assert.Contains("LayoutConversionProfiles", cfg.UnreadableValues);

            cfg.SaveTo(key);
            Assert.Equal("[{broken", key.Values["LayoutConversionProfiles"]);

            // Once the user adds a row, the table is theirs again and is written.
            cfg.LayoutConversionProfiles.Add(AppConfig.FlipRow(null, true));
            cfg.SaveTo(key);
            Assert.NotEqual("[{broken", key.Values["LayoutConversionProfiles"]);
            Assert.DoesNotContain("LayoutConversionProfiles", cfg.UnreadableValues);
        }

        [Fact]
        public void AnUnreadableTableIsNeverSeededOver()
        {
            var key = new FakeKey();
            key.Values["LayoutConversionProfiles"] = new string[] { "not", "a", "string" };
            key.Values["Hotkey"] = "Ctrl+Shift+F12";   // the legacy marker that would normally seed

            AppConfig cfg = AppConfig.LoadFrom(key, out bool mustSave);

            Assert.False(mustSave);
            Assert.Empty(cfg.LayoutConversionProfiles);
        }

        [Fact]
        public void AnUnreadableBackupIsNeverReplacedByAnEmptyOne()
        {
            var key = new FakeKey();
            byte[] raw = { 1, 2, 3 };
            key.Values["LanguageHotkeysBackup"] = raw;
            key.Values["InputLayoutsBackup"] = raw;

            AppConfig cfg = Load(key);
            cfg.SaveTo(key);

            Assert.Same(raw, key.Values["LanguageHotkeysBackup"]);
            Assert.Same(raw, key.Values["InputLayoutsBackup"]);
        }

        [Fact]
        public void EveryNumberIsClampedToWhatItsConsumerCanTake()
        {
            var key = new FakeKey();
            key.Values["TranslateTimeoutSeconds"] = int.MaxValue;
            key.Values["TranslateWindowTimeout"] = int.MaxValue;
            key.Values["TranslateKeepAliveMinutes"] = int.MaxValue;
            key.Values["CursorSize"] = 0;

            AppConfig cfg = Load(key);

            Assert.Equal(600, cfg.TranslateTimeoutSeconds);
            Assert.Equal(600, cfg.TranslateWindowTimeout);
            Assert.Equal(120, cfg.TranslateKeepAliveMinutes);
            Assert.Equal(12, cfg.CursorSize);
        }

        [Fact]
        public void ANullFieldADroppedRowAndADuplicateIdLoadRepaired()
        {
            var key = new FakeKey();
            key.Values["LayoutConversionProfiles"] =
                "[null,{\"Id\":\"a\",\"SourceKlid\":\"00000409\",\"TargetKlid\":\"00000419\",\"Hotkey\":null},"
                + "{\"Id\":\"a\",\"SourceKlid\":null,\"TargetKlid\":\"00000422\",\"Hotkey\":\"Ctrl+Shift+F8\"}]";
            key.Values["TranslateProfiles"] = "[{\"Id\":\"t\",\"TargetLang\":null,\"Hotkey\":null},null]";

            AppConfig cfg = AppConfig.LoadFrom(key, out bool mustSave);

            Assert.True(mustSave); // the repaired form is written back
            Assert.Equal(2, cfg.LayoutConversionProfiles.Count);
            Assert.Equal("", cfg.LayoutConversionProfiles[0].Hotkey);
            Assert.Equal("", cfg.LayoutConversionProfiles[1].SourceKlid);
            Assert.NotEqual(cfg.LayoutConversionProfiles[0].Id, cfg.LayoutConversionProfiles[1].Id);
            Assert.All(cfg.LayoutConversionProfiles, p => Assert.False(p.IsUsable));

            TranslationProfile translation = Assert.Single(cfg.TranslateProfiles);
            Assert.Equal("", translation.TargetLang);
            Assert.False(translation.IsUsable);
        }

        [Fact]
        public void ACleanTableNeedsNoRepair()
        {
            var key = new FakeKey();
            key.Values["LayoutConversionProfiles"] = OneRow;

            AppConfig.LoadFrom(key, out bool mustSave);

            Assert.False(mustSave);
        }

        [Fact]
        public void UnparsableFixedHotkeyFallsBackToDefaultAndRecordsUnreadable()
        {
            var key = new FakeKey();
            key.Values["CaseHotkey"] = "invalid_chord";
            key.Values["ClipboardHistoryHotkey"] = "";
            key.Values["QuickNotesHotkey"] = "Ctrl+Shift+UnknownKey";

            AppConfig cfg = Load(key);

            Assert.Equal(Hotkey.CaseDefault.Display, cfg.CaseHotkey);
            Assert.Equal("Ctrl+Shift+F10", cfg.ClipboardHistoryHotkey);
            Assert.Equal(AppConfig.DefaultQuickNotesHotkey, cfg.QuickNotesHotkey);

            Assert.Contains("CaseHotkey", cfg.UnreadableValues);
            Assert.Contains("ClipboardHistoryHotkey", cfg.UnreadableValues);
            Assert.Contains("QuickNotesHotkey", cfg.UnreadableValues);
        }

        // ---- The screenshots folder chord (S0057): the same INPUT-CHORD rules as every fixed chord ----

        [Fact]
        public void TheScreenshotsFolderChordDefaultsRoundTripsAndFallsBackAlone()
        {
            Assert.Equal(AppConfig.DefaultScreenshotFolderHotkey, new AppConfig().ScreenshotFolderHotkey);
            Assert.Equal("Ctrl+F10", AppConfig.DefaultScreenshotFolderHotkey);   // S0071 re-keyed it
            Assert.True(new AppConfig().EnableScreenshotFolderHotkey);

            // A non-canonical token comes back canonical and is written back that way (rule 2).
            var key = new FakeKey();
            key.Values["ScreenshotFolderHotkey"] = "control + shift + printscreen";
            key.Values["EnableScreenshotFolderHotkey"] = 0;
            AppConfig cfg = Load(key);
            Assert.Equal(AppConfig.DefaultScreenshotFolderHotkey, cfg.ScreenshotFolderHotkey);
            Assert.False(cfg.EnableScreenshotFolderHotkey);
            Assert.Empty(cfg.UnreadableValues);

            cfg.ScreenshotFolderHotkey = "Ctrl+Shift+Alt+F12";
            cfg.EnableScreenshotFolderHotkey = true;
            cfg.SaveTo(key);
            AppConfig reread = Load(key);
            Assert.Equal("Ctrl+Shift+Alt+F12", reread.ScreenshotFolderHotkey);
            Assert.True(reread.EnableScreenshotFolderHotkey);

            // An unparsable token is inert, falls back to its own default and is recorded (rule 3).
            key.Values["ScreenshotFolderHotkey"] = "invalid_chord";
            AppConfig bad = Load(key);
            Assert.Equal(AppConfig.DefaultScreenshotFolderHotkey, bad.ScreenshotFolderHotkey);
            Assert.Contains("ScreenshotFolderHotkey", bad.UnreadableValues);
        }

        // ---- Post-fix continuation defaults (CYRFLP-0316) ----

        [Fact]
        public void FreshProfileStartsWithLanguageSwitchAndCapsSyncOn()
        {
            var fresh = new AppConfig();
            Assert.True(fresh.EnableLanguageSwitch);
            Assert.True(fresh.FlipCapsLockAfter);

            string missingJson = Path.Combine(Path.GetTempPath(), "cyrflip-missing-" + Guid.NewGuid().ToString("N") + ".json");
            AppConfig loaded = AppConfig.LoadFrom(null, out bool mustSave, missingJson);
            Assert.True(mustSave);
            Assert.True(loaded.IsFirstRun);
            Assert.True(loaded.EnableLanguageSwitch);
            Assert.True(loaded.FlipCapsLockAfter);

            var persisted = new FakeKey();
            loaded.SaveTo(persisted);
            Assert.Equal(1, persisted.Values["EnableLanguageSwitch"]);
            Assert.Equal(1, persisted.Values["FlipCapsLockAfter"]);
        }

        [Fact]
        public void ExistingAndLegacyProfilesKeepTheirPostFixChoice()
        {
            // Explicit off stays off.
            var offKey = new FakeKey();
            offKey.Values["EnableLanguageSwitch"] = 0;
            offKey.Values["FlipCapsLockAfter"] = 0;
            AppConfig offCfg = Load(offKey);
            Assert.False(offCfg.EnableLanguageSwitch);
            Assert.False(offCfg.FlipCapsLockAfter);

            // Explicit on stays on.
            var onKey = new FakeKey();
            onKey.Values["EnableLanguageSwitch"] = 1;
            onKey.Values["FlipCapsLockAfter"] = 1;
            AppConfig onCfg = Load(onKey);
            Assert.True(onCfg.EnableLanguageSwitch);
            Assert.True(onCfg.FlipCapsLockAfter);

            // Existing registry key without either value keeps the prior off behaviour on upgrade.
            var olderKey = new FakeKey();
            olderKey.Values["CaseHotkey"] = "Ctrl+Shift+F11";
            AppConfig olderCfg = Load(olderKey);
            Assert.False(olderCfg.EnableLanguageSwitch);
            Assert.False(olderCfg.FlipCapsLockAfter);

            // Legacy pre-registry config.json keeps the prior off behaviour.
            string legacyPath = Path.Combine(Path.GetTempPath(), "cyrflip-legacy-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                File.WriteAllText(legacyPath, "{ \"hotkey\": \"Ctrl+Shift+F12\" }");
                AppConfig legacyCfg = AppConfig.LoadFrom(null, out _, legacyPath);
                Assert.False(legacyCfg.IsFirstRun);
                Assert.False(legacyCfg.EnableLanguageSwitch);
                Assert.False(legacyCfg.FlipCapsLockAfter);
            }
            finally
            {
                if (File.Exists(legacyPath)) File.Delete(legacyPath);
            }
        }
    }
}

