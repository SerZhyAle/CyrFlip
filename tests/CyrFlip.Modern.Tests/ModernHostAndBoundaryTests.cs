using System;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;
using CyrFlip.Modern.Host;
using CyrFlip.Modern.Ui;
using Sza.UiKit.Host;
using Xunit;

namespace CyrFlip.Modern.Tests
{
    public class ModernHostAndBoundaryTests
    {
        private sealed class SampleDto
        {
            public string Name { get; set; } = "";
            public int Count { get; set; }

            [ScriptIgnore]
            public string Computed => Name + ":" + Count;
        }

        [Fact]
        public void KitHostProjectsLocaleDirectionScriptFontAndLanguageCode()
        {
            var english = new CyrFlipKitHost("English");
            Assert.Equal("en", english.LanguageCode);
            Assert.False(english.IsRightToLeft);
            Assert.Equal("Segoe UI", english.FontFamilyName);

            var arabic = new CyrFlipKitHost("العربية");
            Assert.Equal("ar", arabic.LanguageCode);
            Assert.True(arabic.IsRightToLeft);

            var urdu = new CyrFlipKitHost("اردو");
            Assert.Equal("ur", urdu.LanguageCode);
            Assert.True(urdu.IsRightToLeft);

            var hindi = new CyrFlipKitHost("हिन्दी");
            Assert.Equal("hi", hindi.LanguageCode);
            Assert.Equal("Nirmala UI", hindi.FontFamilyName);

            var bengali = new CyrFlipKitHost("বাংলা");
            Assert.Equal("bn", bengali.LanguageCode);
            Assert.Equal("Nirmala UI", bengali.FontFamilyName);

            var chinese = new CyrFlipKitHost("中文");
            Assert.Equal("zh", chinese.LanguageCode);
            Assert.Equal("Microsoft YaHei UI", chinese.FontFamilyName);
        }

        [Fact]
        public void KitHostProvidesPaletteMetricsGlyphsHelpAndStateStores()
        {
            var host = new CyrFlipKitHost("English");
            Assert.NotNull(host.Palette());
            Assert.NotNull(host.Metrics());
            Assert.True(host.HelpExists("settings.General", ""));
            Assert.False(host.HelpExists("confirm-dialog", ""));
            Assert.NotNull(host.TryGetGlyphGeometry(AppGlyphs.Settings));

            Assert.True(host.SearchMatches("clip hist", "Clipboard History", "Store copied text", Array.Empty<string>()));
            Assert.False(host.SearchMatches("missing", "Clipboard History", "Store copied text", Array.Empty<string>()));

            var nav = new NavState();
            host.SaveNavState("settings", nav);
            Assert.Same(nav, host.LoadNavState("settings"));

            var list = new ListState();
            host.SaveListState("settings", "rows", list);
            Assert.Same(list, host.LoadListState("settings", "rows"));

            var placement = new KitPlacement { Left = 10, Top = 20, Width = 800, Height = 600 };
            host.SavePlacement("settings", placement);
            Assert.Equal(800, host.LoadPlacement("settings").Width);
        }

        [Fact]
        public void KitStringsCoverAll13Languages()
        {
            string language = "English";
            var strings = new CyrFlipKitStrings(() => language);
            foreach (string name in Localization.Names)
            {
                language = name;
                foreach (System.Reflection.PropertyInfo word in typeof(IKitStrings).GetProperties())
                {
                    if (word.Name == nameof(IKitStrings.Pending)) continue;   // blank on purpose, see the next test
                    Assert.False(string.IsNullOrWhiteSpace((string?)word.GetValue(strings)), name + "/" + word.Name);
                }
            }
            // That each of them has a table row is held by LocalizationSourceGateTests, which reads this bridge's source:
            // a missing row answers the English key here and never a blank.
            language = "Русский";
            Assert.Equal("Сохранить", strings.Save);
            Assert.Equal("Пароли не совпадают", strings.SecretMismatch);
            Assert.Equal("Минимальная длина: 8", strings.SecretTooShort(8));
        }

        /// <summary>
        /// CYRFLP-0183. The kit writes this text under a field the moment its value is edited, and draws no line for a
        /// blank one. In a dialog with one field "Pending" read as the state of the work the dialog starts.
        /// <see cref="ModernSettingsShellTests"/> holds the other half: no settings page has drafts that would need it.
        /// </summary>
        [Fact]
        public void AnEditedDialogFieldDrawsNoDraftMark()
        {
            foreach (string name in Localization.Names)
                Assert.Equal("", new CyrFlipKitStrings(() => name).Pending);
        }

        [Fact]
        public void RetainedWin32BoundaryMatchesQ157_4Decision()
        {
            string[] expected =
            {
                "CaretOverlay",
                "RegionSelectionOverlay",
                "AnnotationEditor",
                "LauncherTaskbarWindow",
                "TextContextMenu",
            };
            Assert.Equal(expected, ModernUiBoundary.RetainedWin32Exceptions);
        }

        /// <summary>The owner's order (CYRFLP-0181): these windows are the original forms, never a kit view behind a facade.</summary>
        [Fact]
        public void HandDrawnWindowsStayTheOriginalForms()
        {
            Assert.Equal(new[]
            {
                "ClipboardHistoryWindow", "TrafficLightWindow", "SymbolsWindow", "QuickNotesWindow",
                "TranslationResultWindow", "ScreenshotToolbar", "TrayHotkeysPopup",
            }, ModernUiBoundary.HandDrawnWindows);
            foreach (string name in ModernUiBoundary.HandDrawnWindows)
            {
                Type? type = typeof(ModernUiBoundary).Assembly.GetType("CyrFlip." + name);
                Assert.True(type != null && typeof(System.Windows.Forms.Form).IsAssignableFrom(type), name);
                Assert.Null(typeof(ModernUiBoundary).Assembly.GetType("CyrFlip.Modern.Ui." + name + "View"));
            }
        }

        /// <summary>
        /// The hand-drawn windows own their per-monitor story through a member of the framework that has no public name. .NET
        /// renamed it once and the story went silent, so a runtime that renames it again has to fail here.
        /// </summary>
        [Fact]
        public void TheStoredDpiOfAControlIsStillReachable()
        {
            using var control = new System.Windows.Forms.Panel();
            Assert.True(ControlDpi.Set(control, 144));
            Assert.Equal(144, ControlDpi.Peek(control));
        }

        /// <summary>The hotkeys popup opens on hover, and the kit's tray icon reports clicks only (S0059, CYRFLP-0181).</summary>
        [UiSweepFact]
        public void TheTrayHoverHearsThePointerOverTheKitIcon()
        {
            ModernTestHelpers.RunOnSta(() =>
            {
                using IDisposable scope = ModernTestHelpers.IsolateRegistry(out _);
                KitBootstrap.Ensure(language: "English");
                var icon = new Sza.UiKit.Shell.KitTrayIcon { ToolTip = "CyrFlip test", Visible = true };
                try
                {
                    int moves = 0;
                    using var pointer = new TrayIconPointer(() => moves++, () => { });
                    Assert.True(pointer.Attached);
                    Assert.NotEqual(IntPtr.Zero, pointer.Handle);
                    WindowInterop.SendMessage(pointer.Handle, TrayIconPointer.KitCallbackMessage, IntPtr.Zero, (IntPtr)0x0200);
                    Assert.Equal(1, moves);
                    // Not a pointer move: the kit's own business.
                    WindowInterop.SendMessage(pointer.Handle, TrayIconPointer.KitCallbackMessage, IntPtr.Zero, (IntPtr)0x0405);
                    Assert.Equal(1, moves);
                }
                finally { icon.Dispose(); }
            });
        }

        [Fact]
        public void JavaScriptSerializerShimRoundTripsAndHonorsScriptIgnore()
        {
            var serializer = new JavaScriptSerializer();
            string json = serializer.Serialize(new SampleDto { Name = "CyrFlip", Count = 15 });
            Assert.DoesNotContain("Computed", json, StringComparison.Ordinal);

            SampleDto back = serializer.Deserialize<SampleDto>(json);
            Assert.Equal("CyrFlip", back.Name);
            Assert.Equal(15, back.Count);

            var dict = serializer.Deserialize<Dictionary<string, object>>("{\"a\":1,\"b\":\"ok\"}");
            Assert.Equal(1, Convert.ToInt32(dict["a"]));
            Assert.Equal("ok", (string)dict["b"]!);
        }
    }
}
