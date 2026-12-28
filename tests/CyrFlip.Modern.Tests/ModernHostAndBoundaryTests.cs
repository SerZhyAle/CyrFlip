using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using CyrFlip.Modern.Host;
using CyrFlip.Modern.Ui;
using Sza.UiKit.About;
using Sza.UiKit.Host;
using Sza.UiKit.Theme;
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

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void KitHostFramesDisabledControlsWithGrayTextOnlyInHighContrast(bool highContrast)
        {
            System.Windows.Media.Color white = System.Windows.Media.Colors.White;
            System.Windows.Media.Color gray = System.Windows.Media.Color.FromRgb(0xA6, 0xA6, 0xA6);
            var roles = KitPalette.BaseRoles.ToDictionary(role => role, _ => white, StringComparer.Ordinal);
            roles["TextDisabled"] = gray;
            var target = new System.Windows.ResourceDictionary();

            new CyrFlipKitHost("English").PopulateExtraResources(new KitPalette(true, highContrast, roles), target);

            Assert.Equal(highContrast, target.Contains("Theme.BorderDim"));
            if (highContrast)
                Assert.Equal(gray, ((System.Windows.Media.SolidColorBrush)target["Theme.BorderDim"]).Color);
        }

        [Fact]
        public void KitHostProvidesPaletteMetricsGlyphsHelpAndStateStores()
        {
            var host = new CyrFlipKitHost("English");
            Assert.NotNull(host.Palette());
            Assert.Null(host.PaletteKeyMap());
            Assert.NotNull(host.Metrics());
            Assert.True(host.HelpExists("settings.General", ""));
            Assert.True(host.HelpExists("settings.General", "element-1"));
            Assert.True(host.HelpExists("external-control-window", ""));
            Assert.False(host.HelpExists("annotation-editor--monitor-window", ""));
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
            Type[] additiveInterfaces =
            {
                typeof(IKitRailStrings),
                typeof(IKitDetailsStrings),
                typeof(IKitKeyTesterStrings),
                typeof(IKitResetStrings),
                typeof(IKitTransferStrings),
            };
            string[] delegatedProps =
            {
                nameof(IKitStrings.More),
                nameof(IKitStrings.Loading),
                nameof(IKitStrings.Close),
                nameof(IKitStrings.Apply),
                nameof(IKitStrings.PathNotFound),
                nameof(IKitStrings.Filter),
                nameof(IKitStrings.Copied),
            };
            foreach (string name in Localization.Names)
            {
                language = name;
                var defaults = new KitDefaultStrings(Localization.Codes[Localization.IndexOf(name)]);
                foreach (string propName in delegatedProps)
                {
                    System.Reflection.PropertyInfo prop = typeof(IKitStrings).GetProperty(propName)!;
                    Assert.Equal((string?)prop.GetValue(defaults), (string?)prop.GetValue(strings));
                }
                foreach (Type iface in additiveInterfaces)
                {
                    Assert.True(iface.IsAssignableFrom(typeof(CyrFlipKitStrings)), iface.Name);
                    foreach (System.Reflection.PropertyInfo prop in iface.GetProperties())
                        Assert.False(string.IsNullOrWhiteSpace((string?)prop.GetValue(strings)), name + "/" + iface.Name + "." + prop.Name);
                }
            }

            language = "English";
            Assert.Equal("Browse...", strings.Browse);
            Assert.Equal("Assign...", strings.ChangeShortcut);
            Assert.Equal("Export...", strings.SaveToFile);
            Assert.Equal("Search settings", strings.SearchPrompt);
            Assert.Equal("Pages", strings.NavigationName);
            Assert.Equal("Details", strings.ViewDetails);
            Assert.Equal("Compact", strings.ViewCompact);
            Assert.Equal("Unavailable", strings.StateBroken);
            Assert.Equal("New shortcut (a modifier is required):", strings.PressChord);
            Assert.Equal("My Window", strings.OpensWindowTip("My Window"));
            Assert.Equal("2 / 5", strings.SelectedCount(2, 5));
            Assert.Equal("3", strings.SelectedItems(3));
            Assert.Equal("5m", strings.ExpiresIn("5m"));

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

        [Fact]
        public void KitPaletteBridgePreservesAll18BaseRolesAndHighContrastBorderDim()
        {
            static System.Windows.Media.Color Media(System.Drawing.Color c)
                => System.Windows.Media.Color.FromArgb(c.A, c.R, c.G, c.B);

            foreach (ThemePalette src in new[] { ThemePalette.Light, ThemePalette.Dark, ThemePalette.HighContrast })
            {
                KitPaletteBridge bridge = CyrFlipKitHost.BuildPaletteBridge(src);
                Assert.Null(bridge.PaletteKeyMap());
                KitPalette palette = bridge.Palette();
                Assert.Equal(src.Kind == ThemeKind.HighContrast, palette.IsHighContrast);
                if (src.Kind != ThemeKind.HighContrast)
                    Assert.Equal(src.IsDark, palette.IsDark);

                Assert.Equal(Media(src.SurfaceWindow), palette.ColorOf("SurfaceWindow"));
                Assert.Equal(Media(src.SurfaceRaised), palette.ColorOf("SurfaceRaised"));
                Assert.Equal(Media(src.SurfaceSunken), palette.ColorOf("SurfaceSunken"));
                Assert.Equal(Media(src.SurfaceSelected), palette.ColorOf("SurfaceSelected"));
                Assert.Equal(Media(src.Control), palette.ColorOf("Control"));
                Assert.Equal(Media(src.ControlHover), palette.ColorOf("ControlHover"));
                Assert.Equal(Media(src.ControlPressed), palette.ColorOf("ControlPressed"));
                Assert.Equal(Media(src.Border), palette.ColorOf("Border"));
                Assert.Equal(Media(src.TextPrimary), palette.ColorOf("TextPrimary"));
                Assert.Equal(Media(src.TextMuted), palette.ColorOf("TextMuted"));
                Assert.Equal(Media(src.TextDisabled), palette.ColorOf("TextDisabled"));
                Assert.Equal(Media(src.Accent), palette.ColorOf("Accent"));
                Assert.Equal(Media(src.AccentInk), palette.ColorOf("AccentInk"));
                Assert.Equal(Media(src.Link), palette.ColorOf("Link"));
                Assert.Equal(Media(src.Info), palette.ColorOf("Info"));
                Assert.Equal(Media(src.Success), palette.ColorOf("Success"));
                Assert.Equal(Media(src.Warning), palette.ColorOf("Warning"));
                Assert.Equal(Media(src.Danger), palette.ColorOf("Danger"));

                var target = new System.Windows.ResourceDictionary();
                bridge.PopulateExtraResources(palette, target);
                Assert.Equal(src.Kind == ThemeKind.HighContrast, target.Contains("Theme.BorderDim"));
                if (src.Kind == ThemeKind.HighContrast)
                    Assert.Equal(Media(src.TextDisabled), ((System.Windows.Media.SolidColorBrush)target["Theme.BorderDim"]).Color);
            }
        }

        [Fact]
        public void KitHelpMapAndAboutHelpersMatchShippedManifests()
        {
            Assert.True(ContextHelp.KitMap.IsLoaded);
            Assert.Equal(69, ContextHelp.KitMap.Surfaces.Count);
            Assert.Empty(ContextHelp.KitMap.Validate());
            Assert.Equal("quick-notes-window", ContextHelp.SurfaceIdForType("CyrFlip.QuickNotesWindow"));
            Assert.Equal("index", ContextHelp.SurfaceIdForType("CyrFlip.NoSuchWindow"));

            Assert.Equal("26.9.26.0930", KitAboutVersion.Normalize("26.9.26.0930+debug-trace"));
            Assert.Equal("26.9.26.0930", KitAboutVersion.Normalize("26.9.26.0930"));
            Assert.Equal("unknown", KitAboutVersion.Normalize("unknown"));

            string manifestPath = Path.Combine(ModernTestHelpers.RepoRoot(), "assets", "identity", "identity-manifest.json");
            KitProductIdentity identity = KitProductIdentity.LoadFromFile(manifestPath);
            Assert.True(identity.IsLoaded);
            Assert.Equal("CyrFlip", identity.Product);
            Assert.Equal(40, identity.Renditions.Count);
            Assert.Null(identity.FindAboutRendition());
            Assert.Equal("assets/cyrflip.ico", identity.FindRendition("app.exe-ico")?.Path);
        }

        /// <summary>CYRFLP-0256: SFTP/SMB resources read FMS_Win's shared hive while engine settings stay under CyrFlip.</summary>
        [Fact]
        public void ScheduledHostSeparatesSharedResourceHiveFromEngineSettings()
        {
            var host = new CyrFlipScheduledHost(() => true, () => "en", _ => { }, _ => { });
            Assert.Equal("SZA", host.ResourceRegistryApplication);
            Assert.Equal("FastMediaSorter", host.ResourceRegistrySection);
            Assert.NotEqual(host.ResourceRegistryApplication, host.SettingsApplication);
            Assert.NotEqual(host.ResourceRegistrySection, host.SettingsSection);
            Assert.Equal(@"Software\CyrFlip\Scheduled", CyrFlipScheduledHost.SettingsKeyPath);
        }
    }
}
