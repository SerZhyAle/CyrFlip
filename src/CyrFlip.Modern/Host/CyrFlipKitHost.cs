#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using Sza.UiKit.Host;
using MediaColor = System.Windows.Media.Color;
using MediaGeometry = System.Windows.Media.Geometry;

namespace CyrFlip.Modern.Host
{
    /// <summary>
    /// Thin <see cref="IKitHost"/> and <see cref="IKitGlyphProvider"/> adapter connecting <c>Sza.UiKit</c>
    /// to CyrFlip's localization, theme palette, UI size profile, help map, and Win32 title-bar helpers.
    /// </summary>
    internal sealed class CyrFlipKitHost : IKitHost, IKitGlyphProvider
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

        public KitPalette Palette()
        {
            ThemePalette src = ThemeManager.Palette;
            // Exactly the 18 base roles. Sza.UiKit 0.6.0 also names surface.alternate and the five status.*
            // roles in KitPalette.AppStyleRoleMap, but they map to roles it derives itself, and its
            // constructor throws on any of them - which ended every start of the app.
            var map = new Dictionary<string, MediaColor>(StringComparer.Ordinal)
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
            return KitPalette.FromAppStyle(src.IsDark, src.Kind == ThemeKind.HighContrast, map);
        }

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

        public bool HelpExists(string surfaceId, string anchor)
            => !string.IsNullOrEmpty(surfaceId) && ContextHelp.Resolve(surfaceId, _language, string.IsNullOrEmpty(anchor) ? null : anchor) != null;

        public void OpenHelp(string surfaceId, string anchor)
        {
            if (string.IsNullOrEmpty(surfaceId)) return;
            ContextHelp.Open(surfaceId, _language, string.IsNullOrEmpty(anchor) ? null : anchor);
        }

        public NavState LoadNavState(string contextKey)
            => _navStates.TryGetValue(contextKey, out NavState? state) ? state : new NavState();

        public void SaveNavState(string contextKey, NavState state)
            => _navStates[contextKey] = state;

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

        public bool SearchMatches(string query, string caption, string hint, IEnumerable<string> options)
        {
            if (string.IsNullOrWhiteSpace(query)) return true;
            string combined = string.Concat(caption ?? "", "\n", hint ?? "", "\n", options == null ? "" : string.Join("\n", options));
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
