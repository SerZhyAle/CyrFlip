using System;
using System.Collections.Generic;
using System.Drawing;

namespace CyrFlip
{
    /// <summary>
    /// The colour roles of <c>APP-STYLE</c> section 4, plus the three it proposes (<c>warning</c>,
    /// <c>danger</c>, <c>success</c>) and CyrFlip's own proposal <c>surface.alternate</c>. Each member's
    /// doc names the contract spelling.
    /// </summary>
    internal enum ThemeRole
    {
        /// <summary><c>surface.window</c> - the window's own background.</summary>
        SurfaceWindow,
        /// <summary><c>surface.raised</c> - a panel, a list or an input sitting on the window.</summary>
        SurfaceRaised,
        /// <summary><c>surface.sunken</c> - a grouped or inset region (the history strip's header).</summary>
        SurfaceSunken,
        /// <summary><c>surface.selected</c> - the raised surface, selected.</summary>
        SurfaceSelected,
        /// <summary><c>surface.alternate</c> (APP-STYLE 0.11) - the alternate row of a list.</summary>
        SurfaceAlternate,
        /// <summary><c>control</c> - an interactive control's own face.</summary>
        Control,
        /// <summary><c>control.hover</c> - the same face under the pointer.</summary>
        ControlHover,
        /// <summary><c>control.pressed</c> - the same face while pressed.</summary>
        ControlPressed,
        /// <summary><c>border</c> - every separating line.</summary>
        Border,
        /// <summary><c>text.primary</c> - body text.</summary>
        TextPrimary,
        /// <summary><c>text.muted</c> - secondary text that must still be read (every hint line).</summary>
        TextMuted,
        /// <summary><c>text.disabled</c> - text of an unavailable control.</summary>
        TextDisabled,
        /// <summary><c>accent</c> - the primary accent (the selected page's bar, the tab icons).</summary>
        Accent,
        /// <summary><c>accent.ink</c> - text drawn on an accent or danger fill.</summary>
        AccentInk,
        /// <summary><c>link</c> - a hyperlink.</summary>
        Link,
        /// <summary><c>info</c> - a neutral informational mark (the history strip's timestamp).</summary>
        Info,
        /// <summary><c>warning</c> (APP-STYLE 0.11) - "this may not do what you expect".</summary>
        Warning,
        /// <summary><c>danger</c> (APP-STYLE 0.11) - an irreversible action, a refusal.</summary>
        Danger,
        /// <summary><c>success</c> (APP-STYLE 0.11) - a positive mark (the history strip's source app).</summary>
        Success,
        /// <summary>
        /// <c>status.ok.fill</c> (APP-STYLE 0.13) - the green of a reachable target. A <b>fill</b>, not an
        /// ink: <see cref="Success"/> is a text colour (dark green on a light surface) and cannot colour a tile.
        /// </summary>
        StatusOkFill,
        /// <summary><c>status.warning.fill</c> - the amber of a target that answers but is not right.</summary>
        StatusWarningFill,
        /// <summary><c>status.error.fill</c> - the red of a target that does not answer.</summary>
        StatusErrorFill,
        /// <summary><c>status.unknown.fill</c> - the gray of a target with no completed check yet.</summary>
        StatusUnknownFill,
        /// <summary><c>status.ink</c> - the mark and the label drawn on any of the four fills.</summary>
        StatusInk,
    }

    /// <summary>What is actually drawn: the mode the user picked, resolved against Windows.</summary>
    internal enum ThemeKind
    {
        Light,
        Dark,
        /// <summary>Windows' high contrast is on - it wins over every mode (S0020 v0.2 item 4).</summary>
        HighContrast,
    }

    /// <summary>
    /// The one palette table (<c>APP-STYLE</c> rule 3): a value per role, three instances. No colour
    /// literal of the app's chrome lives outside this file (<c>ThemeSourceGateTests</c>); the layout
    /// marker's palette is <see cref="LayoutStyle"/> and deliberately not a theme (<c>LAYOUT-PALETTE</c>).
    ///
    /// <para><b>Controls are built in <see cref="Light"/></b> - the design-time default, which is also
    /// exactly what WinForms draws with no theme at all (system colours plus the two literal colours the
    /// settings window always had). <see cref="ThemeApply"/> reads a built colour back to its role
    /// through <see cref="RoleOfDesignColor"/> and paints the role's value in the active palette.</para>
    ///
    /// <para>Every role is a <b>promise of contrast</b> rather than a taste: each text role holds 4.5:1
    /// against every surface it is drawn on (3:1 for disabled text), measured by
    /// <c>ThemePaletteTests</c>. That is why the dark <see cref="Warning"/> cannot stay the light brown -
    /// on a dark surface it would read as "unavailable".</para>
    /// </summary>
    internal sealed class ThemePalette
    {
        private readonly Color[] _colors;

        private ThemePalette(ThemeKind kind, IDictionary<ThemeRole, Color> colors)
        {
            Kind = kind;
            int count = Enum.GetValues(typeof(ThemeRole)).Length;
            _colors = new Color[count];
            foreach (ThemeRole role in Enum.GetValues(typeof(ThemeRole)))
            {
                // A role left out is a build-time mistake, not a runtime default: an Empty colour would
                // draw as transparent black. ThemePaletteTests builds all three.
                if (!colors.TryGetValue(role, out Color color))
                    throw new ArgumentException("The " + kind + " palette has no " + role + ".");
                _colors[(int)role] = color;
            }
        }

        public ThemeKind Kind { get; }

        public bool IsDark => Kind == ThemeKind.Dark;

        public Color this[ThemeRole role] => _colors[(int)role];

        public Color SurfaceWindow => this[ThemeRole.SurfaceWindow];
        public Color SurfaceRaised => this[ThemeRole.SurfaceRaised];
        public Color SurfaceSunken => this[ThemeRole.SurfaceSunken];
        public Color SurfaceSelected => this[ThemeRole.SurfaceSelected];
        public Color SurfaceAlternate => this[ThemeRole.SurfaceAlternate];
        public Color Control => this[ThemeRole.Control];
        public Color ControlHover => this[ThemeRole.ControlHover];
        public Color ControlPressed => this[ThemeRole.ControlPressed];
        public Color Border => this[ThemeRole.Border];
        public Color TextPrimary => this[ThemeRole.TextPrimary];
        public Color TextMuted => this[ThemeRole.TextMuted];
        public Color TextDisabled => this[ThemeRole.TextDisabled];
        public Color Accent => this[ThemeRole.Accent];
        public Color AccentInk => this[ThemeRole.AccentInk];
        public Color Link => this[ThemeRole.Link];
        public Color Info => this[ThemeRole.Info];
        public Color Warning => this[ThemeRole.Warning];
        public Color Danger => this[ThemeRole.Danger];
        public Color Success => this[ThemeRole.Success];
        public Color StatusOkFill => this[ThemeRole.StatusOkFill];
        public Color StatusWarningFill => this[ThemeRole.StatusWarningFill];
        public Color StatusErrorFill => this[ThemeRole.StatusErrorFill];
        public Color StatusUnknownFill => this[ThemeRole.StatusUnknownFill];
        public Color StatusInk => this[ThemeRole.StatusInk];

        /// <summary>
        /// The region capture's overlay (S0026 4.4) - drawn over a frozen picture of the user's own
        /// screen, whose colours are whatever they are, so it is the same in every theme: a translucent
        /// black veil, a white selection frame with a dark hairline beside it, and a dark size label.
        /// </summary>
        public static readonly Color CaptureVeil = Color.FromArgb(110, 0, 0, 0);
        public static readonly Color CaptureFrame = Color.FromArgb(255, 255, 255);
        public static readonly Color CaptureFrameShadow = Color.FromArgb(160, 0, 0, 0);
        public static readonly Color CaptureLabelBack = Color.FromArgb(200, 32, 32, 32);
        public static readonly Color CaptureLabelText = Color.FromArgb(255, 255, 255);

        /// <summary>
        /// The one-tone mono ink for Windows shell-menu surfaces (<c>ICON-RENDER</c> rule 9: Jump List tasks
        /// and Explorer context-menu entries), which the shell draws on a light or dark menu the app cannot
        /// see - holds 3.9 : 1 on white and 3.6 : 1 on Windows' #2B2B2B dark menu.
        /// </summary>
        public static readonly Color ShellMenuMono = Color.FromArgb(0x80, 0x80, 0x80);

        /// <summary>
        /// The design-time palette: what every control is built with and what the app looked like before
        /// there was a theme. The neutral roles are live system colours, so a customized colour scheme is
        /// honoured exactly as it was; the accent and warning are the two literals the settings window
        /// always drew, now named.
        /// </summary>
        public static readonly ThemePalette Light = new ThemePalette(ThemeKind.Light, new Dictionary<ThemeRole, Color>
        {
            [ThemeRole.SurfaceWindow] = SystemColors.Control,
            [ThemeRole.SurfaceRaised] = SystemColors.Window,
            [ThemeRole.SurfaceSunken] = SystemColors.Control,
            [ThemeRole.SurfaceSelected] = Color.FromArgb(204, 228, 247),
            [ThemeRole.SurfaceAlternate] = Color.FromArgb(242, 242, 242),
            [ThemeRole.Control] = SystemColors.Control,
            [ThemeRole.ControlHover] = Color.FromArgb(229, 241, 251),
            [ThemeRole.ControlPressed] = Color.FromArgb(204, 228, 247),
            [ThemeRole.Border] = SystemColors.ControlDark,
            [ThemeRole.TextPrimary] = SystemColors.ControlText,
            [ThemeRole.TextMuted] = SystemColors.GrayText,
            [ThemeRole.TextDisabled] = SystemColors.GrayText,
            [ThemeRole.Accent] = Color.FromArgb(45, 105, 175),
            [ThemeRole.AccentInk] = Color.White,
            [ThemeRole.Link] = Color.FromArgb(0, 102, 204),
            [ThemeRole.Info] = Color.FromArgb(130, 90, 0),
            [ThemeRole.Warning] = Color.FromArgb(150, 60, 0),  // Dark warning ink meets 4.5:1 on light surfaces.
            [ThemeRole.Danger] = Color.Firebrick,
            [ThemeRole.Success] = Color.FromArgb(30, 120, 70),
            // The traffic light's tile fills (S0069 D15), measured by WCAG relative luminance: ink on fill
            // 7.8 / 12.1 / 5.3 / 6.9. Against a light surface a fill falls below 3:1 (amber 1.5), which is why
            // every tile carries a 1 px border and a mark - the edge and the state never rest on colour.
            [ThemeRole.StatusOkFill] = Color.FromArgb(0x66, 0xBB, 0x6A),
            [ThemeRole.StatusWarningFill] = Color.FromArgb(0xFF, 0xCA, 0x28),
            [ThemeRole.StatusErrorFill] = Color.FromArgb(0xEF, 0x53, 0x50),
            [ThemeRole.StatusUnknownFill] = Color.FromArgb(0x9E, 0x9E, 0x9E),
            [ThemeRole.StatusInk] = Color.FromArgb(0x14, 0x14, 0x14),
        });

        /// <summary>
        /// The dark palette - Windows 11's own dark greys for the surfaces, and every accent lifted until
        /// it holds 4.5:1 on them.
        /// </summary>
        public static readonly ThemePalette Dark = new ThemePalette(ThemeKind.Dark, new Dictionary<ThemeRole, Color>
        {
            [ThemeRole.SurfaceWindow] = Color.FromArgb(32, 32, 32),
            [ThemeRole.SurfaceRaised] = Color.FromArgb(43, 43, 43),
            [ThemeRole.SurfaceSunken] = Color.FromArgb(28, 28, 28),
            [ThemeRole.SurfaceSelected] = Color.FromArgb(52, 64, 82),
            [ThemeRole.SurfaceAlternate] = Color.FromArgb(50, 50, 50),
            [ThemeRole.Control] = Color.FromArgb(55, 55, 55),
            [ThemeRole.ControlHover] = Color.FromArgb(70, 70, 70),
            [ThemeRole.ControlPressed] = Color.FromArgb(38, 38, 38),
            [ThemeRole.Border] = Color.FromArgb(96, 96, 96),
            [ThemeRole.TextPrimary] = Color.FromArgb(240, 240, 240),
            [ThemeRole.TextMuted] = Color.FromArgb(170, 170, 170),
            [ThemeRole.TextDisabled] = Color.FromArgb(135, 135, 135),
            [ThemeRole.Accent] = Color.FromArgb(96, 165, 250),
            [ThemeRole.AccentInk] = Color.Black,
            [ThemeRole.Link] = Color.FromArgb(110, 180, 255),
            [ThemeRole.Info] = Color.FromArgb(240, 200, 60),
            [ThemeRole.Warning] = Color.FromArgb(255, 170, 90),
            [ThemeRole.Danger] = Color.FromArgb(255, 120, 120),
            [ThemeRole.Success] = Color.FromArgb(102, 205, 170),
            // The same fills on the dark surface #202020: 6.9 / 10.7 / 4.7 / 6.1 - each holds 3:1 as an edge.
            [ThemeRole.StatusOkFill] = Color.FromArgb(0x66, 0xBB, 0x6A),
            [ThemeRole.StatusWarningFill] = Color.FromArgb(0xFF, 0xCA, 0x28),
            [ThemeRole.StatusErrorFill] = Color.FromArgb(0xEF, 0x53, 0x50),
            [ThemeRole.StatusUnknownFill] = Color.FromArgb(0x9E, 0x9E, 0x9E),
            [ThemeRole.StatusInk] = Color.FromArgb(0x14, 0x14, 0x14),
        });

        /// <summary>
        /// Windows' high contrast: system colours only, and no colour of our own anywhere - a user who
        /// runs a contrast theme runs it for a reason (<c>APP-STYLE</c> section 8). Used by the
        /// owner-drawn parts; the control tree simply goes back to what it was built with.
        /// </summary>
        public static readonly ThemePalette HighContrast = new ThemePalette(ThemeKind.HighContrast, new Dictionary<ThemeRole, Color>
        {
            [ThemeRole.SurfaceWindow] = SystemColors.Control,
            [ThemeRole.SurfaceRaised] = SystemColors.Window,
            [ThemeRole.SurfaceSunken] = SystemColors.Control,
            [ThemeRole.SurfaceSelected] = SystemColors.Highlight,
            [ThemeRole.SurfaceAlternate] = SystemColors.Window,
            [ThemeRole.Control] = SystemColors.Control,
            [ThemeRole.ControlHover] = SystemColors.Highlight,
            [ThemeRole.ControlPressed] = SystemColors.Highlight,
            [ThemeRole.Border] = SystemColors.WindowFrame,
            [ThemeRole.TextPrimary] = SystemColors.ControlText,
            [ThemeRole.TextMuted] = SystemColors.GrayText,
            [ThemeRole.TextDisabled] = SystemColors.GrayText,
            [ThemeRole.Accent] = SystemColors.Highlight,
            [ThemeRole.AccentInk] = SystemColors.HighlightText,
            [ThemeRole.Link] = SystemColors.HotTrack,
            [ThemeRole.Info] = SystemColors.WindowText,
            [ThemeRole.Warning] = SystemColors.WindowText,
            [ThemeRole.Danger] = SystemColors.WindowText,
            [ThemeRole.Success] = SystemColors.WindowText,
            // High contrast draws no colour of ours (S0069 D15): a tile is the Window colour with a WindowText
            // border and the state is its mark alone; an unknown tile is drawn with GrayText by the board.
            [ThemeRole.StatusOkFill] = SystemColors.Window,
            [ThemeRole.StatusWarningFill] = SystemColors.Window,
            [ThemeRole.StatusErrorFill] = SystemColors.Window,
            [ThemeRole.StatusUnknownFill] = SystemColors.Window,
            [ThemeRole.StatusInk] = SystemColors.WindowText,
        });

        public static ThemePalette For(ThemeKind kind)
            => kind == ThemeKind.Dark ? Dark : kind == ThemeKind.HighContrast ? HighContrast : Light;

        /// <summary>
        /// The identity ink of each settings destination (WINDOWS-UI section 6 rule 6, ICON-SET section 11): the
        /// page list may draw a destination's glyph in its own stable hue - one table, a dark and a light value per
        /// entry, never a literal at a call site. The ink marks the destination and nothing else (not status,
        /// not selection) and is measured at 3:1 against the surface the list paints on in both themes
        /// (<c>NavInkTests</c>). High contrast does not use it: the list falls back to the text role.
        /// Indexed by the page kind <see cref="SettingsForm.TabGlyphId"/> takes.
        /// </summary>
        internal static class NavInk
        {
            // kind -> (dark, light)
            private static readonly Dictionary<int, KeyValuePair<Color, Color>> Table = new Dictionary<int, KeyValuePair<Color, Color>>
            {
                [0] = Pair("#4DD0E1", "#00838F"),   // General - cyan
                [1] = Pair("#66BB6A", "#2E7D32"),   // Indicators - green
                [2] = Pair("#FFA726", "#BA4F00"),   // Hotkeys - amber (light darkened for 3:1 on hover/selected, S0076)
                [3] = Pair("#FF7043", "#D84315"),   // Clipboard - orange
                [5] = Pair("#9E9E9E", "#616161"),   // About - grey
                [6] = Pair("#42A5F5", "#1565C0"),   // Windows languages - blue
                [7] = Pair("#F06292", "#AD1457"),   // Conversions - pink
                [8] = Pair("#EF5350", "#C62828"),   // Quick launch - red
                [9] = Pair("#7986CB", "#303F9F"),   // Translate - indigo
                [10] = Pair("#BA68C8", "#6A1B9A"),  // Quick notes - purple (dark lightened for 3:1 on hover/selected, S0076)
                [11] = Pair("#26A69A", "#00695C"),  // Graphics - teal
                [12] = Pair("#90A4AE", "#455A64"),  // Symbols - blue grey
                [14] = Pair("#D4E157", "#827717"),  // Selection menu - lime
                [15] = Pair("#A1887F", "#5D4037"),  // Traffic light - brown
                [16] = Pair("#4FC3F7", "#0277BD"),  // Exchange server - sky blue
            };

            private static KeyValuePair<Color, Color> Pair(string dark, string light)
                => new KeyValuePair<Color, Color>(ColorTranslator.FromHtml(dark), ColorTranslator.FromHtml(light));

            public static IEnumerable<int> Kinds => Table.Keys;

            /// <summary>The ink of a page kind in the palette's theme, or the palette's own text role when the
            /// kind has no entry or the palette is high contrast.</summary>
            public static Color For(int kind, ThemePalette palette)
            {
                if (palette.Kind == ThemeKind.HighContrast || !Table.TryGetValue(kind, out KeyValuePair<Color, Color> pair))
                    return palette.TextPrimary;
                return palette.IsDark ? pair.Key : pair.Value;
            }
        }

        /// <summary>
        /// The hue of the answer buttons of a dialog (WINDOWS-UI section 11 item 4, ICON-RENDER section 14):
        /// <c>state.ok</c> for the affirmative answer, <c>state.error</c> for the dismissing one, each in
        /// the catalog's day tone on the light theme and its night tone on the dark one (<c>palette.json</c>,
        /// the portfolio's shared keys - the OK of one product is the same green in the next). It is a
        /// glyph ink and a 12 percent tint of the button's face, nothing else; high contrast uses the text
        /// role, as the contract says system colours replace both hue and tint.
        /// </summary>
        internal static class AnswerInk
        {
            /// <summary>How much of the hue the face takes - the contract's reference value, measured by
            /// <c>ButtonGlyphTests</c> against the 3:1 the glyph owes it.</summary>
            public const float FaceTint = 0.12f;

            private static readonly KeyValuePair<Color, Color> Ok = Pair("#2E7D32", "#81C784");      // state.ok (day, night)
            private static readonly KeyValuePair<Color, Color> Error = Pair("#D32F2F", "#EF5350");   // state.error

            private static KeyValuePair<Color, Color> Pair(string day, string night)
                => new KeyValuePair<Color, Color>(ColorTranslator.FromHtml(day), ColorTranslator.FromHtml(night));

            /// <summary>The hue in the palette's theme; the text role under high contrast.</summary>
            public static Color For(AnswerHue hue, ThemePalette palette)
            {
                if (palette.Kind == ThemeKind.HighContrast) return palette.TextPrimary;
                KeyValuePair<Color, Color> pair = hue == AnswerHue.Ok ? Ok : Error;
                return palette.IsDark ? pair.Value : pair.Key;
            }

            /// <summary>The button's face tinted with the hue - the resting face, or a hover or pressed one.</summary>
            public static Color Face(Color face, AnswerHue hue, ThemePalette palette)
                => palette.Kind == ThemeKind.HighContrast ? face : Mix(face, For(hue, palette), FaceTint);
        }

        /// <summary>
        /// The role a colour a control was <b>built</b> with stands for, or null for a colour that is not
        /// part of the design-time palette (which the coverage test reports). An exact match first - the
        /// system colours are "known colours" and compare by name - and then by value, so a literal that
        /// happens to equal one of the two named literals is still recognized.
        /// </summary>
        public static ThemeRole? RoleOfDesignColor(Color color)
        {
            if (color.IsEmpty) return null;
            foreach (KeyValuePair<Color, ThemeRole> pair in DesignColors)
                if (pair.Key.Equals(color)) return pair.Value;
            if (color.IsSystemColor) return null;
            int argb = color.ToArgb();
            foreach (KeyValuePair<Color, ThemeRole> pair in DesignColors)
                if (!pair.Key.IsSystemColor && pair.Key.ToArgb() == argb) return pair.Value;
            return null;
        }

        /// <summary>
        /// The colours code builds controls with, and what each one means. Ordered: the first match wins,
        /// which matters where two roles share a light value (disabled text is grey text too).
        /// </summary>
        private static readonly KeyValuePair<Color, ThemeRole>[] DesignColors =
        {
            new KeyValuePair<Color, ThemeRole>(SystemColors.Control, ThemeRole.SurfaceWindow),
            new KeyValuePair<Color, ThemeRole>(SystemColors.Window, ThemeRole.SurfaceRaised),
            new KeyValuePair<Color, ThemeRole>(SystemColors.ControlText, ThemeRole.TextPrimary),
            new KeyValuePair<Color, ThemeRole>(SystemColors.WindowText, ThemeRole.TextPrimary),
            new KeyValuePair<Color, ThemeRole>(SystemColors.GrayText, ThemeRole.TextMuted),
            new KeyValuePair<Color, ThemeRole>(Light.Accent, ThemeRole.Accent),
            new KeyValuePair<Color, ThemeRole>(Light.AccentInk, ThemeRole.AccentInk),
            new KeyValuePair<Color, ThemeRole>(Light.Warning, ThemeRole.Warning),
            new KeyValuePair<Color, ThemeRole>(Light.Danger, ThemeRole.Danger),
            new KeyValuePair<Color, ThemeRole>(Light.Success, ThemeRole.Success),
            new KeyValuePair<Color, ThemeRole>(Light.Link, ThemeRole.Link),
            new KeyValuePair<Color, ThemeRole>(Light.Info, ThemeRole.Info),
        };

        /// <summary>WCAG 2.1 relative luminance of an sRGB colour.</summary>
        public static double Luminance(Color color)
        {
            double Channel(int value)
            {
                double c = value / 255.0;
                return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
        }

        /// <summary>WCAG 2.1 contrast ratio between two colours, 1..21.</summary>
        public static double Contrast(Color a, Color b)
        {
            double la = Luminance(a), lb = Luminance(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        /// <summary>
        /// A blend of two palette colours, <c>amount</c> of the way from <paramref name="a"/> toward
        /// <paramref name="b"/> (0 = a, 1 = b, clamped). The one place derived fills are allowed to do
        /// colour arithmetic (WINDOWS-UI section 6: a soft selected fill and a group-header band are
        /// mixes of existing roles, never literals), so a theme switch re-mixes from the current palette.
        /// </summary>
        public static Color Mix(Color a, Color b, float amount)
        {
            amount = Math.Max(0f, Math.Min(1f, amount));
            return Color.FromArgb(
                a.A + (int)Math.Round((b.A - a.A) * amount),
                a.R + (int)Math.Round((b.R - a.R) * amount),
                a.G + (int)Math.Round((b.G - a.G) * amount),
                a.B + (int)Math.Round((b.B - a.B) * amount));
        }

        /// <summary>
        /// The lowest opacity, in per cent, the clipboard history and translation windows may be drawn at
        /// (S0093, owner decision Q4 = B): the lowest at which their body text on every row and surface and
        /// their button captions on every face hold 4.5:1 over any backdrop grey, in both themes - the dark
        /// hovered button decides it. Derived and held by <c>PanelColorContractTests</c>; the sliders start
        /// here and a stored lower value is raised to it on load. Their secondary inks (hints, marks, the
        /// header accent, greyed buttons) are a recorded exception below their norm.
        /// </summary>
        public const int TranslucentWindowMinOpacity = 78;

        /// <summary>A stored or chosen window opacity, in per cent, kept inside the readable range.</summary>
        public static int ClampWindowOpacity(int percent)
            => Math.Max(TranslucentWindowMinOpacity, Math.Min(100, percent));

        /// <summary>
        /// A colour with alpha composed over an opaque backdrop - source-over on the sRGB-encoded channels, which
        /// is what GDI+ <c>SourceOver</c> and the layered-window blend do: each channel is
        /// <c>layer x a + backdrop x (1 - a)</c>, rounded to the nearest byte (the quotient by 255 is never an
        /// exact half). The backdrop's own alpha is ignored and the result is opaque. The one point of alpha
        /// arithmetic (S0093): a translucent surface's promise is measured on what this returns, never on the
        /// palette value alone.
        /// </summary>
        public static Color Over(Color layer, Color backdrop)
        {
            int alpha = layer.A;
            return Color.FromArgb(
                Compose(layer.R, backdrop.R, alpha),
                Compose(layer.G, backdrop.G, alpha),
                Compose(layer.B, backdrop.B, alpha));
        }

        private static int Compose(int top, int bottom, int alpha)
            => (int)Math.Round((top * alpha + bottom * (255 - alpha)) / 255.0);

        /// <summary>
        /// The alpha byte a window drawn at <paramref name="opacity"/> is blended with: WinForms truncates
        /// (<c>Form.OpacityAsByte</c> is <c>(byte)(Opacity * 255)</c>), so 0.67 is 170, not 171.
        /// </summary>
        public static int WindowAlpha(double opacity)
            => (byte)(Math.Max(0.0, Math.Min(1.0, opacity)) * 255.0f);

        /// <summary>
        /// The lowest contrast between an ink and its ground over every backdrop grey from black to white,
        /// and the grey it happens on. The screen under a translucent surface can be anything, so the worst
        /// grey is the promise, not the typical one (S0093). Each function maps the backdrop to the colour
        /// that reaches the eye.
        /// </summary>
        public static double WorstOverGrey(Func<Color, Color> ink, Func<Color, Color> ground, out int worstGrey)
        {
            double worst = double.MaxValue;
            worstGrey = 0;
            for (int level = 0; level <= 255; level++)
            {
                Color backdrop = Color.FromArgb(level, level, level);
                double ratio = Contrast(ink(backdrop), ground(backdrop));
                if (ratio < worst) { worst = ratio; worstGrey = level; }
            }
            return worst;
        }

        /// <summary>
        /// <see cref="WorstOverGrey"/> for an ink and a ground that are both drawn inside one window whose
        /// whole surface is blended at <paramref name="opacity"/> (<c>Form.Opacity</c>).
        /// </summary>
        public static double WorstThroughWindow(Color ink, Color ground, double opacity, out int worstGrey)
        {
            int alpha = WindowAlpha(opacity);
            Color seenInk = Color.FromArgb(alpha, ink), seenGround = Color.FromArgb(alpha, ground);
            return WorstOverGrey(b => Over(seenInk, b), b => Over(seenGround, b), out worstGrey);
        }

        /// <summary>
        /// The lowest value in <paramref name="lowest"/>..<paramref name="highest"/> from which every higher
        /// value holds <paramref name="target"/>, or null when even <paramref name="highest"/> does not. Walked
        /// down from the top rather than searched, so a step that rounding happens to push under the target
        /// can never leave a floor with a failing value above it.
        /// </summary>
        public static int? LowestHolding(int lowest, int highest, Func<int, double> worstAt, double target)
        {
            int? floor = null;
            for (int value = highest; value >= lowest; value--)
            {
                if (worstAt(value) < target) break;
                floor = value;
            }
            return floor;
        }
    }
}
