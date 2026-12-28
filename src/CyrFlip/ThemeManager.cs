using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace CyrFlip
{
    /// <summary>The user's choice in the settings window: follow Windows, or one fixed look.</summary>
    internal enum ThemeMode
    {
        System,
        Light,
        Dark,
    }

    /// <summary>
    /// The pure half of the theme: the invariant registry token and how a mode meets Windows. Nothing
    /// here reads the registry, so the whole matrix is tested on a machine of any theme - the same shape
    /// as <see cref="Localization.MatchLanguage"/>.
    /// </summary>
    internal static class ThemeModes
    {
        public const string SystemToken = "system";
        public const string LightToken = "light";
        public const string DarkToken = "dark";

        /// <summary>
        /// The stored token back to a mode. Anything else - a hand edit, a value written by a build that
        /// does not exist yet - reads as <see cref="ThemeMode.System"/>: the one answer that cannot be wrong.
        /// </summary>
        public static ThemeMode Parse(string? token)
        {
            switch ((token ?? "").Trim().ToLowerInvariant())
            {
                case LightToken: return ThemeMode.Light;
                case DarkToken: return ThemeMode.Dark;
                default: return ThemeMode.System;
            }
        }

        public static string Token(ThemeMode mode)
            => mode == ThemeMode.Light ? LightToken : mode == ThemeMode.Dark ? DarkToken : SystemToken;

        /// <summary>
        /// What gets drawn. High contrast wins over every mode (S0020 v0.2 item 4); otherwise an explicit
        /// mode is itself, and "system" asks Windows.
        /// </summary>
        public static ThemeKind Resolve(ThemeMode mode, bool systemPrefersDark, bool highContrast)
        {
            if (highContrast) return ThemeKind.HighContrast;
            switch (mode)
            {
                case ThemeMode.Light: return ThemeKind.Light;
                case ThemeMode.Dark: return ThemeKind.Dark;
                default: return systemPrefersDark ? ThemeKind.Dark : ThemeKind.Light;
            }
        }
    }

    /// <summary>
    /// The one place that knows which theme is on (<c>APP-STYLE</c> section 2): the mode the user chose,
    /// Windows' own preference, high contrast, and the windows that have to follow. UI thread only.
    ///
    /// <para><b>Inert until <see cref="Initialize"/> runs.</b> The tray context and the one-shot
    /// launcher path call it; a unit test that builds a window never does, so no test ever paints with
    /// the developer's own Windows theme.</para>
    ///
    /// <para><b>No static event a window subscribes to.</b> Every <see cref="ThemedForm"/> attaches
    /// itself when its handle is created, the manager keeps it in a list and drops it on
    /// <see cref="Component.Disposed"/> - so a closed window can never be held alive by the theme, which
    /// is the leak a static <c>ThemeChanged</c> event invites.</para>
    /// </summary>
    internal static class ThemeManager
    {
        /// <summary>
        /// Windows' light/dark preference is re-read at most this often. It moved here from the history
        /// strip, which used to open the registry key on <b>every repaint</b> - and the strip repaints on
        /// every copy. A theme signal drops the cache at once, so this only bounds the cost of repaints.
        /// </summary>
        private const int SystemThemeTtlMs = 2000;

        private static readonly List<Form> Attached = new List<Form>();
        private static bool _initialized;
        private static int _uiThread;
        private static SynchronizationContext? _ui;
        private static ThemeMode _mode = ThemeMode.System;
        private static ThemeKind _kind = ThemeKind.Light;
        private static int _contrastStamp;
        private static bool _systemDarkKnown;
        private static bool _systemDark;
        private static int _systemDarkReadAt;

        public static bool IsInitialized => _initialized;
        public static ThemeMode Mode => _mode;
        public static ThemeKind Kind => _kind;
        public static ThemePalette Palette => ThemePalette.For(_kind);

        /// <summary>Start following the theme: resolve, set up the menus, listen to Windows.</summary>
        public static void Initialize(ThemeMode mode)
        {
            _mode = mode;
            if (!_initialized)
            {
                _initialized = true;
                _uiThread = Thread.CurrentThread.ManagedThreadId;
                // The tray context calls this before it has created a single control, so there is no
                // WinForms context on the thread yet - and SystemEvents, finding none, raises its events
                // on a thread of its own. Every signal is therefore posted back here explicitly.
                _ui = SynchronizationContext.Current as WindowsFormsSynchronizationContext ?? new WindowsFormsSynchronizationContext();
                SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            }
            _kind = ResolveNow(forceRead: true);
            _contrastStamp = ContrastStamp(_kind);
            ApplyProcessWide();
#if !NETFRAMEWORK
            Modern.Host.KitBootstrap.NotifyThemeChanged();
#endif
        }

        /// <summary>The settings window's selector: takes effect at once, no restart, no "apply".</summary>
        public static void SetMode(ThemeMode mode)
        {
            _mode = mode;
            Refresh(forceRead: false);
        }

        /// <summary>
        /// Windows said something about colours or accessibility (<c>WM_SETTINGCHANGE</c> with
        /// <c>"ImmersiveColorSet"</c> or <c>SPI_SETHIGHCONTRAST</c>, <c>WM_SYSCOLORCHANGE</c>, or
        /// <see cref="SystemEvents.UserPreferenceChanged"/>). Windows is inconsistent about which of them
        /// it sends - it depends on the version and on whether the switch was manual or scheduled - so
        /// every one of them lands here, and one that changes nothing does nothing.
        /// </summary>
        public static void OnSystemSignal()
        {
            if (!_initialized) return;
            Refresh(forceRead: true);
        }

        /// <summary>Called by <see cref="ThemedForm"/> when its handle exists: paint it now, follow later.</summary>
        public static void Attach(Form form)
        {
            if (!_initialized || form.IsDisposed) return;
            // A window of another thread is painted once and not followed: a later theme change is
            // applied from the UI thread, and reaching into that window from there would be cross-thread.
            if (Thread.CurrentThread.ManagedThreadId != _uiThread) { Apply(form); return; }
            if (!Attached.Contains(form))
            {
                Attached.Add(form);
                form.Disposed += OnFormDisposed;
            }
            Apply(form);
        }

        /// <summary>The tray context is going away: stop listening and leave nothing registered.</summary>
        public static void Shutdown()
        {
            if (!_initialized) return;
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            foreach (Form form in Attached) form.Disposed -= OnFormDisposed;
            Attached.Clear();
            _ui = null;
            _initialized = false;
        }

        /// <summary>
        /// Windows' own "apps use dark" answer, cached for <see cref="SystemThemeTtlMs"/>. An unreadable
        /// key means light - the Windows default, and what CyrFlip always looked like.
        /// </summary>
        public static bool SystemPrefersDark(bool forceRead = false)
        {
            if (!forceRead && _systemDarkKnown && unchecked(Environment.TickCount - _systemDarkReadAt) < SystemThemeTtlMs)
                return _systemDark;

            _systemDarkReadAt = Environment.TickCount;
            _systemDarkKnown = true;
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                object? value = key?.GetValue("AppsUseLightTheme");
                _systemDark = value != null && Convert.ToInt32(value) == 0;
            }
            catch { _systemDark = false; }
            return _systemDark;
        }

        private static ThemeKind ResolveNow(bool forceRead)
            => ThemeModes.Resolve(_mode, SystemPrefersDark(forceRead), SystemHighContrast());

        /// <summary>
        /// Windows' high-contrast flag, asked each time (S0036 UI-2). <c>SystemInformation.HighContrast</c>
        /// is cached on net48 until the framework's own <c>UserPreferenceChanged</c> handler marks it
        /// stale - and ours is subscribed first, so a toggle resolved against the old value and nothing
        /// was repainted until some unrelated signal came along.
        /// </summary>
        internal static bool SystemHighContrast()
        {
            try
            {
                var info = new WindowInterop.HIGHCONTRAST { cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf(typeof(WindowInterop.HIGHCONTRAST)) };
                if (WindowInterop.SystemParametersInfo(WindowInterop.SPI_GETHIGHCONTRAST, info.cbSize, ref info, 0))
                    return (info.dwFlags & WindowInterop.HCF_HIGHCONTRASTON) != 0;
            }
            catch { }
            return SystemInformation.HighContrast;
        }

        private static void Refresh(bool forceRead)
        {
            if (!_initialized) return;
            ThemeKind kind = ResolveNow(forceRead);
            int stamp = ContrastStamp(kind);
            if (kind == _kind && stamp == _contrastStamp) return;
            _kind = kind;
            _contrastStamp = stamp;
            ApplyProcessWide();
            // A copy: applying the theme can create a handle, and a handle's creation attaches.
            foreach (Form form in Attached.ToArray())
                if (!form.IsDisposed) Apply(form);
#if !NETFRAMEWORK
            Modern.Host.KitBootstrap.NotifyThemeChanged();
#endif
        }

        /// <summary>
        /// Which high-contrast scheme is on, as a stamp of its colours (S0060 T-M2 c). One scheme replacing
        /// another leaves the kind at <see cref="ThemeKind.HighContrast"/>, so without the stamp nothing was
        /// re-applied and the owner-drawn parts kept the old scheme's ink. The high-contrast roles are system
        /// colours, read live; the framework refreshes them on its own preference signal, which may come
        /// after ours - a later signal then sees the new stamp. 0 outside high contrast.
        /// </summary>
        internal static int ContrastStamp(ThemeKind kind)
        {
            if (kind != ThemeKind.HighContrast) return 0;
            ThemePalette palette = ThemePalette.HighContrast;
            unchecked
            {
                int stamp = 17;
                foreach (ThemeRole role in ContrastStampRoles)
                    stamp = stamp * 31 + palette[role].ToArgb();
                return stamp == 0 ? 1 : stamp;
            }
        }

        private static readonly ThemeRole[] ContrastStampRoles =
        {
            ThemeRole.SurfaceWindow, ThemeRole.SurfaceRaised, ThemeRole.SurfaceSelected, ThemeRole.Border,
            ThemeRole.TextPrimary, ThemeRole.TextDisabled, ThemeRole.AccentInk, ThemeRole.Link,
        };

        private static void Apply(Form form)
        {
            ThemePalette palette = Palette;
            ThemeApply.Apply(form, palette);
            (form as ThemedForm)?.RaiseThemeApplied(palette);
        }

        /// <summary>
        /// The two process-wide parts: the renderer every <see cref="ContextMenuStrip"/> in manager render
        /// mode draws with (so a menu built tomorrow cannot forget the theme), and the uxtheme app mode the
        /// native menus - a text box's Cut/Copy/Paste, a window's system menu - are drawn with.
        /// </summary>
        private static void ApplyProcessWide()
        {
            ThemeToolStripRenderer.Install(Palette);
            ThemeWin32.SetMenuMode(_kind);
        }

        private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            // General carries the immersive colour switch, Accessibility high contrast, Color the rest.
            if (e.Category != UserPreferenceCategory.General && e.Category != UserPreferenceCategory.Color
                && e.Category != UserPreferenceCategory.Accessibility && e.Category != UserPreferenceCategory.VisualStyle)
                return;
            if (Thread.CurrentThread.ManagedThreadId == _uiThread) OnSystemSignal();
            else _ui?.Post(_ => OnSystemSignal(), null);
        }

        private static void OnFormDisposed(object? sender, EventArgs e)
        {
            if (sender is Form form)
            {
                form.Disposed -= OnFormDisposed;
                Attached.Remove(form);
            }
        }
    }

    /// <summary>
    /// <see cref="Control.DeviceDpi"/> on net48 is a private field the framework updates only inside its
    /// own DPI-changed machinery, which this app does not opt into (<c>U-H1</c>: it stayed 96 on every
    /// monitor, so everything that scaled by it - <see cref="SettingsNumeric"/>, the viewport capture -
    /// silently did nothing). The settings window answers <c>WM_DPICHANGED</c> itself and keeps the tree
    /// truthful through this helper. The field name is frozen with the net48 runtime, the way
    /// <see cref="ThemeApply"/> already relies on <c>ButtonBase</c>'s; a runtime without it degrades to
    /// the static 96, which is exactly what the app did before.
    /// </summary>
    internal static class ControlDpi
    {
        // net48 spells it "deviceDpi" (decompiled); the underscore name guards a future respelling.
        // .NET keeps the value behind an internal property instead (CYRFLP-0181: looked up as a field only, the 64-bit
        // edition lost the whole per-monitor story without a word).
        private static readonly FieldInfo? Field =
            typeof(Control).GetField("deviceDpi", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? typeof(Control).GetField("_deviceDpi", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly PropertyInfo? Stored =
            typeof(Control).GetProperty("DeviceDpiInternal", BindingFlags.NonPublic | BindingFlags.Instance);

        /// <summary>Logical 96-DPI px to device px, never shrinking below the authored size.</summary>
        internal static int Scale(int dpi, int logical) => Math.Max(logical, (int)Math.Round(logical * Math.Max(96, dpi) / 96.0));

        /// <summary>Device px back to logical 96-DPI px (the unit the config stores).</summary>
        internal static int Unscale(int dpi, int device) => (int)Math.Round((double)device * 96 / Math.Max(96, dpi));

        /// <summary>Set the control's own <c>DeviceDpi</c>; false when the runtime refuses.</summary>
        internal static bool Set(Control control, int dpi)
        {
            if (Field == null && Stored == null) return false;
            try
            {
                if (Field != null) Field.SetValue(control, dpi); else Stored!.SetValue(control, dpi);
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// Read the stored per-window DPI back. Only a per-monitor-v2 thread's <c>DeviceDpi</c>
        /// property returns this field (net48 decides in <c>DpiHelper</c>); everywhere else the
        /// property answers the process DPI, so a test peeks at the field itself.
        /// </summary>
        internal static int? Peek(Control control)
        {
            if (Field == null && Stored == null) return null;
            try { return (int?)(Field != null ? Field.GetValue(control) : Stored!.GetValue(control)); }
            catch { return null; }
        }

        /// <summary>The whole subtree: the framework updates children through its own walk, which never runs here.</summary>
        internal static void UpdateTree(Control root, int dpi)
        {
            Set(root, dpi);
            foreach (Control child in root.Controls) UpdateTree(child, dpi);
        }

        /// <summary>
        /// The DPI the authored pixel sizes of a hand-drawn window are scaled by. On net48 that is <see cref="Control.DeviceDpi"/>,
        /// which this app's opt-out keeps at 96 on every monitor. .NET answers the monitor's own DPI there, and the help button
        /// grew from 44 to 77 px at 175 % and moved everything beside it (CYRFLP-0181).
        /// </summary>
        internal static int Authored(Control control)
#if NETFRAMEWORK
            => control.DeviceDpi;
#else
            => 96;
#endif

        /// <summary>
        /// Call for a control that joins a living window with a font of its own, before it is added: .NET would scale that font
        /// to the monitor while the window around it keeps its own measure. Nothing to do on net48.
        /// </summary>
        internal static void Adopt(Control parent, Control joining)
        {
#if !NETFRAMEWORK
            if (Peek(parent) is int dpi) UpdateTree(joining, dpi);
#endif
        }
    }

    /// <summary>
    /// The base of every CyrFlip window. It attaches to <see cref="ThemeManager"/> when its handle is
    /// created - after the constructor has built every control, before anything is painted - which is
    /// what "no white flash" (S0020 section 9) comes down to, and which matters most for the translation
    /// popup: it never activates, so there is no later moment to repaint it in. A handle recreated by a
    /// right-to-left switch attaches again, which re-applies the parts that live on the handle (the dark
    /// title bar among them).
    ///
    /// <para><c>ThemeCoverageTests</c> fails on any <see cref="Form"/> in the assembly that is neither a
    /// <see cref="ThemedForm"/> nor declared out of theme with a reason.</para>
    ///
    /// <para><c>WM_DPICHANGED</c> (S0060 P2, WINDOWS-UI section 5): the app declares PerMonitorV2 but
    /// opts out of WinForms' own DPI machinery, so the framework would neither move the window to the
    /// rect Windows suggests nor update <c>DeviceDpi</c>. This form does both - move, rescale the
    /// field over the whole tree, then hand the change to <see cref="OnDpiChanged"/>, which a window
    /// with pixel geometry overrides to re-measure itself.</para>
    /// </summary>
    internal class ThemedForm : Form
    {
        private const int WM_DPICHANGED = 0x02E0;
        private string _helpLanguage = ContextHelp.ApplicationLanguage();
        internal string HelpLanguage
        {
            get => _helpLanguage;
            set { _helpLanguage = value; ContextHelpUi.RefreshLanguage(this); }
        }

        // The start of this window's construction for the open trace (ticket S0135): a field initializer runs before the derived
        // constructor's body, so the stamp covers it. 0 while the trace is off.
        private readonly long _openStart = OpenTrace.Begin();

        public ThemedForm()
        {
            // From construction to the first painted frame after the window is shown - the number every window of the product is held to.
            if (OpenTrace.Enabled) Shown += (_, _) => OpenTrace.FrameAfter(this, GetType().Name, "open", _openStart);
        }

        protected override void OnLoad(EventArgs e)
        {
            ContextHelpUi.Attach(this);
            base.OnLoad(e);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.F1 && this is ScreenshotToolbar toolbar) { toolbar.ShowContextHelp(); return true; }
            if (keyData == Keys.F1) { ContextHelp.Open(this); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnHelpRequested(HelpEventArgs hevent)
        {
            ContextHelp.Open(this);
            hevent.Handled = true;
        }

#if !NETFRAMEWORK
        private const int WM_GETDPISCALEDSIZE = 0x02E4;
        private int _dpiBeforeMove;
#endif

        protected override void OnHandleCreated(EventArgs e)
        {
#if !NETFRAMEWORK
            // .NET scales the fonts of a window born on a monitor of another scale. These windows measure themselves
            // (the summary above), so the tree is told the monitor's DPI first and the framework finds nothing to change.
            ControlDpi.UpdateTree(this, (int)GetDpiForWindow(Handle));
#endif
            long themeStart = OpenTrace.Begin();
            ThemeManager.Attach(this);
            OpenTrace.End(GetType().Name, "theme-attach", themeStart);
            // The size profile is chosen once per opening (UI-SIZING section 2 rule 1), before the first paint.
            long profileStart = OpenTrace.Begin();
            UiProfileManager.Attach(this);
            OpenTrace.End(GetType().Name, "profile-attach", profileStart);
            base.OnHandleCreated(e);
        }

        // The companion registry learns which window of ours is active from here (S0098): its message filter
        // never saw the WM_ACTIVATE that Windows sends, WinForms raises these events for it.
        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            CompanionSurfaceRegistry.NotifyFormActivated(this);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            CompanionSurfaceRegistry.NotifyFormLeft();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            CompanionSurfaceRegistry.NotifyFormLeft();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_DPICHANGED) { HandleDpiChanged(ref m); return; }
#if !NETFRAMEWORK
            if (m.Msg == WM_GETDPISCALEDSIZE)
            {
                // The first word of a monitor change. .NET would answer with the old size in pixels, and then scale the fonts
                // of the children in WM_DPICHANGED_BEFOREPARENT. Windows' own answer keeps the physical size, and a tree that
                // already carries the new DPI leaves the framework nothing to scale.
                _dpiBeforeMove = DeviceDpi;
                ControlDpi.UpdateTree(this, (int)m.WParam.ToInt64());
                DefWndProc(ref m);
                return;
            }
#endif
            base.WndProc(ref m);
        }

#if !NETFRAMEWORK
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
#endif

        private void HandleDpiChanged(ref Message m)
        {
#if NETFRAMEWORK
            int oldDpi = DeviceDpi;
#else
            int oldDpi = _dpiBeforeMove > 0 ? _dpiBeforeMove : DeviceDpi;
            _dpiBeforeMove = 0;
#endif
            int newDpi = (int)(((long)m.WParam >> 16) & 0xFFFF);   // LOWORD = X, HIWORD = Y; they are equal on real monitors
            if (newDpi <= 0) newDpi = oldDpi;
            Rectangle suggested = Rectangle.Empty;
            if (m.LParam != IntPtr.Zero)
            {
                var rect = (WindowInterop.RECT)Marshal.PtrToStructure(m.LParam, typeof(WindowInterop.RECT))!;
                suggested = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
            }
            bool wasNormal = WindowState == FormWindowState.Normal;
            OnDpiChanging(oldDpi, newDpi);
            // The framework's own pass is skipped on purpose: in a process that is not per-monitor aware
            // it re-reads GetDpiForWindow - the system DPI - into every child, overwriting this update
            // asynchronously (found by the test gate). This form owns the whole story instead.
            ControlDpi.UpdateTree(this, newDpi);
            if (wasNormal && suggested.Width > 0 && suggested.Height > 0)
            {
                // Windows suggests the same physical footprint at the new DPI. A maximized window
                // keeps its state; a restored one takes the rectangle, clamped to the monitor.
                try
                {
                    var work = new List<Rectangle> { Screen.FromRectangle(suggested).WorkingArea };
                    Bounds = ScreenPlacement.Clamp(suggested, work);
                }
                catch { Bounds = suggested; }
            }
            OnDpiChanged(oldDpi, newDpi);
            m.Result = IntPtr.Zero;
        }

        internal void RaiseDpiChanged(int oldDpi, int newDpi) => OnDpiChanged(oldDpi, newDpi);

        internal void RaiseDpiChanging(int oldDpi, int newDpi) => OnDpiChanging(oldDpi, newDpi);

        /// <summary>Before the suggested rectangle is applied: a window releases the pixel limits that would refuse it.</summary>
        protected virtual void OnDpiChanging(int oldDpi, int newDpi) { }

        /// <summary>The window moved to a monitor of another DPI; re-derive whatever is measured in pixels.</summary>
        protected virtual void OnDpiChanged(int oldDpi, int newDpi) { }

        internal void RaiseThemeApplied(ThemePalette palette) => OnThemeApplied(palette);

        /// <summary>
        /// The tree walk has just recoloured this window; repaint whatever it draws itself (the history
        /// strip's cells, the settings window's page icons).
        /// </summary>
        protected virtual void OnThemeApplied(ThemePalette palette) { }

        private Font? _profileBase;
        private Font? _profileFont;
        private readonly List<Font> _profileRetired = new List<Font>();

        internal void RaiseUiProfileApplied(UiMetrics metrics) => OnUiProfileApplied(metrics);

        /// <summary>
        /// The size profile changed (or was chosen for the first time): the window's typography follows the
        /// interface scale and the text enlargement together, and the covered components measure again.
        /// A window that manages its own fonts (the settings window re-derives them per language) overrides
        /// this and calls <see cref="UiProfileManager.Reflow"/> itself.
        /// </summary>
        protected virtual void OnUiProfileApplied(UiMetrics metrics)
        {
            ApplyProfileFont(metrics, adoptAssigned: true);
            SuspendLayout();
            try { UiProfileManager.Reflow(this); }
            finally { ResumeLayout(true); }
        }

        /// <summary>
        /// The window's own unscaled font changed - a language whose script has a family of its own. The size
        /// profile is composed on top of it at once, so a language switch never drops the user's interface and
        /// text size (UI-SIZING section 2 rule 3). A window that derives its font itself calls this instead of
        /// assigning <see cref="Control.Font"/>.
        /// </summary>
        internal void SetBaseFont(Font baseFont)
        {
            _profileBase = baseFont;
            ApplyProfileFont(UiMetrics.For(this), adoptAssigned: false);
        }

        /// <summary>A font a control may still hold: freed with the window, never before (CRASH-1).</summary>
        protected void RetireFont(Font? font)
        {
            if (font != null && !_profileRetired.Contains(font)) _profileRetired.Add(font);
        }

        private float _monitorFontScale = 1f;

        /// <summary>This window's monitor DPI over the DPI point-sized fonts are rendered at; 1 until a window asks for it.</summary>
        protected float MonitorFontScale => _monitorFontScale;

        /// <summary>For a window that follows its monitor's scale (CYRFLP-0525): composed on top of the size profile.</summary>
        protected void SetMonitorFontScale(float scale)
        {
            _monitorFontScale = scale;
            ApplyProfileFont(UiMetrics.For(this), adoptAssigned: true);
        }

        private void ApplyProfileFont(UiMetrics metrics, bool adoptAssigned)
        {
            // A font the window assigned itself since the last pass is its new base, not something to scale away.
            if (_profileBase == null || (adoptAssigned && !ReferenceEquals(Font, _profileFont) && !ReferenceEquals(Font, _profileBase)))
                _profileBase = Font;
            Font baseFont = _profileBase;
            float points = UiProfiles.FontPoints(baseFont.SizeInPoints, metrics) * _monitorFontScale;
            if (Math.Abs(points - baseFont.SizeInPoints) <= 0.01f)
            {
                if (!ReferenceEquals(Font, baseFont)) Font = baseFont;
                return;
            }
            if (_profileFont == null || Math.Abs(_profileFont.SizeInPoints - points) > 0.01f
                || _profileFont.Style != baseFont.Style || _profileFont.FontFamily.Name != baseFont.FontFamily.Name)
            {
                Font? previous = _profileFont;
                // A font a control may still hold is retired, never disposed here (CRASH-1): freed with the window.
                _profileFont = new Font(baseFont.FontFamily, points, baseFont.Style, GraphicsUnit.Point);
                if (previous != null) _profileRetired.Add(previous);
            }
            if (!ReferenceEquals(Font, _profileFont)) Font = _profileFont;
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (!disposing) return;
            foreach (Font retired in _profileRetired) retired.Dispose();
            _profileRetired.Clear();
            _profileFont?.Dispose();
            _profileFont = null;
        }
    }
}
