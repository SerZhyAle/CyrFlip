#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using Sza.UiKit.Help;
using Sza.UiKit.Host;
using Sza.UiKit.Theme;
using MediaColor = System.Windows.Media.Color;
using MediaGeometry = System.Windows.Media.Geometry;

namespace CyrFlip.Modern.Host
{
    /// <summary>
    /// Thin <see cref="IKitHost"/> and <see cref="IKitGlyphProvider"/> adapter connecting <c>Sza.UiKit</c>
    /// to CyrFlip's localization, theme palette, UI size profile, help map, and Win32 title-bar helpers.
    /// </summary>
    internal sealed class CyrFlipKitHost : IKitHost, IKitGlyphProvider, IKitPaletteBridge
    {
        private readonly CyrFlipKitGlyphs _glyphs = new CyrFlipKitGlyphs();
        private readonly Dictionary<string, NavState> _navStates = new Dictionary<string, NavState>(StringComparer.Ordinal);
        private readonly Dictionary<string, ListState> _listStates = new Dictionary<string, ListState>(StringComparer.Ordinal);
        private readonly Dictionary<string, KitPlacement> _placements = new Dictionary<string, KitPlacement>(StringComparer.Ordinal);
        private string _language;

        public CyrFlipKitHost(string? initialLanguage = null)
        {
            _language = string.IsNullOrWhiteSpace(initialLanguage)
                ? Localization.DefaultLanguage()
                : initialLanguage!;
            Strings = new CyrFlipKitStrings(() => _language);
            Parts = new AllInstalledParts();
        }

        public IKitStrings Strings { get; }
        public string LanguageCode => Localization.Codes[Localization.IndexOf(_language)];
        public CultureInfo UiCulture
        {
            get
            {
                try { return CultureInfo.GetCultureInfo(LanguageCode); }
                catch { return CultureInfo.InvariantCulture; }
            }
        }
        public bool IsRightToLeft => Localization.IsRightToLeft(_language);
        public string FontFamilyName => Localization.FontFamily(_language) ?? "Segoe UI";
        public bool IsHighContrast => ThemeManager.Kind == ThemeKind.HighContrast;
        public KitProfile Profile => UiProfileManager.Current.Touch ? KitProfile.Touch : KitProfile.Ordinary;
        public IInstalledParts Parts { get; }

        public event EventHandler? LanguageChanged;
        public event EventHandler? ThemeChanged;
        public event EventHandler? ScaleChanged;
        public event EventHandler? PartsChanged;

        internal void SetLanguage(string language)
        {
            if (string.IsNullOrWhiteSpace(language)) return;
            if (string.Equals(_language, language, StringComparison.Ordinal)) return;
            _language = language;
            LanguageChanged?.Invoke(this, EventArgs.Empty);
        }

        internal void NotifyThemeChanged() => ThemeChanged?.Invoke(this, EventArgs.Empty);
        internal void NotifyScaleChanged() => ScaleChanged?.Invoke(this, EventArgs.Empty);
        internal void NotifyPartsChanged() => PartsChanged?.Invoke(this, EventArgs.Empty);

        private static readonly Action<KitPalette, ResourceDictionary> HighContrastBorderDim = (palette, target) =>
        {
            // The kit's disabled templates frame a control with BorderDim, which its high-contrast palette
            // sets to the ordinary border: a disabled box then looks enabled (CYRFLP-0344). Windows names
            // the disabled colour, GrayText, and it arrives here as TextDisabled.
            if (palette == null || target == null || !palette.IsHighContrast) return;
            MediaColor gray = palette.ColorOf("TextDisabled");
            var brush = new System.Windows.Media.SolidColorBrush(gray);
            brush.Freeze();
            target["Theme.BorderDim"] = brush;
            target["Theme.BorderDim.Color"] = gray;
        };

        private sealed class PaletteSnapshot
        {
            public PaletteSnapshot(ThemeKind kind, Dictionary<string, MediaColor> roles, KitPaletteBridge bridge)
            {
                Kind = kind;
                Roles = roles;
                Bridge = bridge;
            }

            public ThemeKind Kind { get; }
            public Dictionary<string, MediaColor> Roles { get; }
            public KitPaletteBridge Bridge { get; }
        }

        private readonly KitPaletteBridge _paletteBridge = new KitPaletteBridge(
            keyMap: null,
            roleOverrides: null,
            themeRoleOverrides: null,
            extraResources: HighContrastBorderDim,
            includeAppStyleAliases: false);

        private PaletteSnapshot? _paletteSnapshot;

        internal static KitPaletteBridge BuildPaletteBridge(ThemePalette src, Dictionary<string, MediaColor>? roles = null)
        {
            Dictionary<string, MediaColor> map = roles ?? ReadAppStyleRoles(src);
            string themeName = src.Kind == ThemeKind.HighContrast ? "contrast" : src.IsDark ? "dark" : "light";
            KitThemeMode mode = src.Kind == ThemeKind.HighContrast
                ? KitThemeMode.System
                : src.IsDark ? KitThemeMode.Dark : KitThemeMode.Light;
            var themeOverrides = new Dictionary<string, IReadOnlyDictionary<string, MediaColor>>(StringComparer.Ordinal)
            {
                [themeName] = map,
            };
            var bridge = new KitPaletteBridge(
                keyMap: null,
                roleOverrides: null,
                themeRoleOverrides: themeOverrides,
                extraResources: HighContrastBorderDim,
                includeAppStyleAliases: false);
            bridge.SetState(mode, systemAppsUseLight: !src.IsDark, highContrast: src.Kind == ThemeKind.HighContrast, force: true);
            return bridge;
        }

        private static Dictionary<string, MediaColor> ReadAppStyleRoles(ThemePalette src)
        {
            // Exactly the 18 base roles. Sza.UiKit also names surface.alternate and the five status.*
            // roles in KitPalette.AppStyleRoleMap, but they map to roles it derives itself.
            return new Dictionary<string, MediaColor>(StringComparer.Ordinal)
            {
                ["surface.window"] = ToMedia(src.SurfaceWindow),
                ["surface.raised"] = ToMedia(src.SurfaceRaised),
                ["surface.sunken"] = ToMedia(src.SurfaceSunken),
                ["surface.selected"] = ToMedia(src.SurfaceSelected),
                ["control"] = ToMedia(src.Control),
                ["control.hover"] = ToMedia(src.ControlHover),
                ["control.pressed"] = ToMedia(src.ControlPressed),
                ["border"] = ToMedia(src.Border),
                ["text.primary"] = ToMedia(src.TextPrimary),
                ["text.muted"] = ToMedia(src.TextMuted),
                ["text.disabled"] = ToMedia(src.TextDisabled),
                ["accent"] = ToMedia(src.Accent),
                ["accent.ink"] = ToMedia(src.AccentInk),
                ["link"] = ToMedia(src.Link),
                ["info"] = ToMedia(src.Info),
                ["success"] = ToMedia(src.Success),
                ["warning"] = ToMedia(src.Warning),
                ["danger"] = ToMedia(src.Danger),
            };
        }

        private static bool SameRoles(Dictionary<string, MediaColor> a, Dictionary<string, MediaColor> b)
        {
            if (a.Count != b.Count) return false;
            foreach (KeyValuePair<string, MediaColor> pair in a)
            {
                if (!b.TryGetValue(pair.Key, out MediaColor other) || pair.Value != other)
                    return false;
            }
            return true;
        }

        public KitPalette Palette()
        {
            ThemePalette src = ThemeManager.Palette;
            Dictionary<string, MediaColor> roles = ReadAppStyleRoles(src);
            PaletteSnapshot? current = _paletteSnapshot;
            if (current == null || current.Kind != src.Kind || !SameRoles(current.Roles, roles))
            {
                current = new PaletteSnapshot(src.Kind, roles, BuildPaletteBridge(src, roles));
                _paletteSnapshot = current;
            }
            return current.Bridge.Palette();
        }

        public IReadOnlyDictionary<string, string> PaletteKeyMap() => _paletteBridge.PaletteKeyMap();

        public void PopulateExtraResources(KitPalette palette, ResourceDictionary target)
            => _paletteBridge.PopulateExtraResources(palette, target);

        public KitMetrics Metrics()
        {
            UiMetrics m = UiProfileManager.Current;
            return KitMetrics.ForProfile(Profile, m.InterfaceScale, m.TextScale);
        }

        public Stream? OpenAsset(string logicalName)
        {
            if (string.IsNullOrEmpty(logicalName)) return null;
            return typeof(CyrFlipKitHost).Assembly.GetManifestResourceStream(logicalName);
        }

        // The kit probes ids it composes itself ("settings-form.settings.About", a focused row's id) and takes the
        // first one that exists. Resolve answers the index for any unknown id, so only a mapped surface exists here.
        public bool HelpExists(string surfaceId, string anchor)
        {
            KitHelpSurface? surface = ContextHelp.KitMap.Find(surfaceId);
            if (surface == null || surface.Form == KitHelpForm.None || surface.Form == KitHelpForm.Layer)
                return false;
            // KitHelpMap.HasTarget checks declared elements arrays; CyrFlip's help-map.json carries zero element rows,
            // so target existence is checked via KitHelpMap and dynamic element-[0-9]+ anchors via ContextHelp.Resolve.
            return ContextHelp.KitMap.HasTarget(surfaceId, "")
                && ContextHelp.Resolve(surfaceId, _language, string.IsNullOrEmpty(anchor) ? null : anchor) != null;
        }

        public void OpenHelp(string surfaceId, string anchor)
        {
            if (string.IsNullOrEmpty(surfaceId)) return;
            ContextHelp.Open(surfaceId, _language, string.IsNullOrEmpty(anchor) ? null : anchor);
        }

        private AppConfig? _settingsConfig;

        /// <summary>The config the settings window's group expansion is remembered in; bind before building the window.</summary>
        internal void BindSettingsGroups(AppConfig config) => _settingsConfig = config;

        public NavState LoadNavState(string contextKey)
        {
            NavState state = _navStates.TryGetValue(contextKey, out NavState? held) ? held : new NavState();
            if (_settingsConfig != null && contextKey == Ui.SettingsShell.WindowId)
                SettingsGroupStateBridge.Apply(_settingsConfig.SettingsGroupsState, state);
            return state;
        }

        public void SaveNavState(string contextKey, NavState state)
        {
            _navStates[contextKey] = state;
            if (_settingsConfig == null || contextKey != Ui.SettingsShell.WindowId) return;
            string groups = SettingsGroupStateBridge.Merge(_settingsConfig.SettingsGroupsState, state);
            if (groups == _settingsConfig.SettingsGroupsState) return;
            _settingsConfig.SettingsGroupsState = groups;
            _settingsConfig.SaveSettingsUiState();
        }

        public ListState LoadListState(string contextKey, string listId)
        {
            string key = contextKey + "|" + listId;
            return _listStates.TryGetValue(key, out ListState? state) ? state : new ListState();
        }

        public void SaveListState(string contextKey, string listId, ListState state)
            => _listStates[contextKey + "|" + listId] = state;

        public KitPlacement LoadPlacement(string placementKey)
            => _placements.TryGetValue(placementKey, out KitPlacement? placement) ? placement : new KitPlacement { IsEmpty = true };

        public void SavePlacement(string placementKey, KitPlacement placement)
            => _placements[placementKey] = placement;

        private static readonly object ReverseLookupLock = new object();
        private static readonly Dictionary<int, Dictionary<string, string>> ReverseLookupCache
            = new Dictionary<int, Dictionary<string, string>>();

        private static Dictionary<string, string>? GetEnglishReverseMap(int languageIndex)
        {
            const int EnglishIndex = 1;
            if (languageIndex == EnglishIndex) return null;
            lock (ReverseLookupLock)
            {
                if (ReverseLookupCache.TryGetValue(languageIndex, out Dictionary<string, string>? cached))
                    return cached;

                var map = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (KeyValuePair<string, string[]> entry in Localization.All)
                {
                    if (entry.Value == null || entry.Value.Length <= languageIndex || entry.Value.Length <= EnglishIndex)
                        continue;
                    string localized = entry.Value[languageIndex];
                    string english = entry.Value[EnglishIndex];
                    if (string.IsNullOrEmpty(localized) || string.IsNullOrEmpty(english)) continue;
                    if (string.Equals(localized, english, StringComparison.OrdinalIgnoreCase)) continue;
                    if (map.TryGetValue(localized, out string? existing))
                    {
                        if (existing.IndexOf(english, StringComparison.OrdinalIgnoreCase) < 0)
                            map[localized] = existing + "\n" + english;
                    }
                    else
                    {
                        map[localized] = english;
                    }
                }
                ReverseLookupCache[languageIndex] = map;
                return map;
            }
        }

        private static void AppendEnglishSource(System.Text.StringBuilder sb, Dictionary<string, string> map, string? text)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (map.TryGetValue(text!, out string? english))
            {
                sb.Append('\n');
                sb.Append(english);
            }
        }

        public bool SearchMatches(string query, string caption, string hint, IEnumerable<string> options)
        {
            if (string.IsNullOrWhiteSpace(query)) return true;
            string[]? optionList = options == null ? null : options as string[] ?? new List<string>(options).ToArray();
            var sb = new System.Text.StringBuilder(128);
            sb.Append(caption ?? "");
            sb.Append('\n');
            sb.Append(hint ?? "");
            if (optionList != null)
            {
                foreach (string opt in optionList)
                {
                    sb.Append('\n');
                    sb.Append(opt ?? "");
                }
            }
            Dictionary<string, string>? reverseMap = GetEnglishReverseMap(Localization.IndexOf(_language));
            if (reverseMap != null)
            {
                AppendEnglishSource(sb, reverseMap, caption);
                AppendEnglishSource(sb, reverseMap, hint);
                if (optionList != null)
                {
                    foreach (string opt in optionList)
                        AppendEnglishSource(sb, reverseMap, opt);
                }
            }
            string combined = sb.ToString();
            foreach (string term in query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                if (CultureInfo.InvariantCulture.CompareInfo.IndexOf(combined, term, CompareOptions.IgnoreCase) < 0)
                    return false;
            }
            return true;
        }

        public long TimingBegin() => OpenTrace.Begin();

        public void TimingComplete(string name, KitTimingKind kind, long startTicks)
            => OpenTrace.End(name, kind.ToString(), startTicks);

        public void ApplyTitleBar(IntPtr hwnd)
            => ThemeWin32.SetTitleBar(hwnd, ThemeManager.Kind == ThemeKind.Dark, visible: true);

        /// <summary>
        /// The app runs on the WinForms message loop, which hands a modeless WPF window its focus and its key presses
        /// but never the typed characters: without this call every text box shows a caret and stays empty.
        /// Call it once per window, before the first Show.
        /// </summary>
        public void EnableModelessKeyboard(Window window)
        {
            if (window != null) System.Windows.Forms.Integration.ElementHost.EnableModelessKeyboardInterop(window);
        }

        public void PrepareDialog(IntPtr dialogHwnd, IntPtr ownerHwnd)
        {
            ApplyTitleBar(dialogHwnd);
            ToolWindowHostBridge.AttachEnterAnswers(dialogHwnd, Ui.YtDlpLinkDialogSpec.DialogId);
            ToolWindowHostBridge.AttachCaptionAbove(dialogHwnd, Ui.YtDlpLinkDialogSpec.DialogId);
            ToolWindowHostBridge.AttachPathRowCaptionAbove(dialogHwnd, Ui.LauncherScenarioDialogSpec.DialogId);
            ToolWindowHostBridge.AttachClearStaleShortcutError(dialogHwnd, Ui.LayoutConversionDialogSpec.DialogId, _language);
            ToolWindowHostBridge.AttachClearStaleShortcutError(dialogHwnd, Ui.HotkeyDialogSpec.DialogId, _language);
            ToolWindowHostBridge.AttachFooterHelpButton(dialogHwnd, Ui.ExchangeExportDialogSpec.DialogId);
            ToolWindowHostBridge.AttachFooterHelpButton(dialogHwnd, Ui.SettingsTransferDialogSpec.DialogId);
            if (ownerHwnd == IntPtr.Zero && dialogHwnd != IntPtr.Zero)
                ForegroundActivator.Activate(dialogHwnd);
        }

        public MediaColor? IdentityInk(string name) => null;

        public MediaGeometry? TryGetGlyphGeometry(string glyphId)
            => _glyphs.TryGetGlyphGeometry(glyphId);

        private static MediaColor ToMedia(System.Drawing.Color c)
            => MediaColor.FromArgb(c.A, c.R, c.G, c.B);

        private sealed class AllInstalledParts : IInstalledParts
        {
            public string SetId => "cyrflip";
            public bool Has(string partId) => true;
        }
    }
}
#endif
