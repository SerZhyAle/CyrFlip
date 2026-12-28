using System;
using System.Drawing;
using System.Windows.Forms;
using static CyrFlip.WindowInterop;

namespace CyrFlip
{
    /// <summary>
    /// The translation popup: appears next to the mouse pointer, fills in while the model writes, and
    /// never steals focus (<see cref="ShowWithoutActivation"/>), so the user can keep typing in the
    /// window they came from. Clicking it does activate it - that is what makes Esc and text selection
    /// work - which is the compromise the spec asks for (§6.1).
    ///
    /// It is built from ordinary controls in a <see cref="TableLayoutPanel"/> rather than owner-drawn:
    /// captions exist in 13 languages, and <c>DialogLayoutTests</c> can only prove nothing is clipped
    /// when there are real <see cref="Label"/>s and <see cref="Button"/>s to measure.
    /// </summary>
    internal sealed class TranslationResultWindow : ThemedForm
    {
        /// <summary>The size the first build shipped with - see the constructor for why it matters.</summary>
        private const int FirstReleaseWidth = 460;
        private const int FirstReleaseHeight = 260;
        private const uint CB_SETITEMHEIGHT = 0x0153;
        private const uint CB_GETITEMHEIGHT = 0x0154;
        private const int WM_NCACTIVATE = 0x0086;

        private readonly AppConfig _config;
        private readonly Label _header = new Label { AutoSize = false, AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        private readonly TableLayoutPanel _headerRow = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Dock = DockStyle.Fill, Margin = Padding.Empty };
        private readonly TextBox _source = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, BackColor = ThemePalette.Light.SurfaceWindow };
        private readonly TextBox _result = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical };
        // Width is measured from the widest language label in MeasureLanguageWidth - a fixed number
        // clipped "Язык активной раскладки" in the longer languages.
        private readonly HeldHeightComboBox _language = new HeldHeightComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Anchor = AnchorStyles.Left };
        private readonly FlowLayoutPanel _buttons = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight };
        private readonly TableLayoutPanel _grid = new TableLayoutPanel { ColumnCount = 1, RowCount = 4, Dock = DockStyle.Fill, Padding = new Padding(8) };
        private readonly Button _copy;
        private readonly Button _paste;
        private readonly Button _retry;
        private readonly Button _start;
        private readonly Button _settings;
        private Button? _helpButton;
        private readonly Timer _autoClose = new Timer();
        private readonly Timer _watchForeground = new Timer { Interval = 400 };

        private string _uiLanguage;
        // The script font this window built for itself, if any: WinForms disposes neither the font a
        // control was given nor the one it replaces, so this window owns it (see ApplyScript/Dispose).
        private Font? _ownFont;
        private IntPtr _openedOver = IntPtr.Zero;
        private bool _placed;
        private bool _ready;
        private bool _busy;
        private bool _canPaste = true;
        private bool _loading;
        private bool _promptMode;
        private bool _customSize;
        private Size _appliedSize;
        private bool _hasActionState;
        private bool _showResult;
        private bool _showSettings;
        private bool _showRetry;
        private bool _showStart;
        // An error or a refusal is on screen: the window is only as tall as the message needs.
        private bool _messageMode;
        private bool _sourceWanted;
        private int _heightBeforeMessage;
        private string? _naturalComboFontKey;
        private int _naturalComboSelectionHeight;
        private int _naturalComboItemHeight;

        public TranslationResultWindow(AppConfig config, string uiLanguage)
        {
            HelpLanguage = uiLanguage;
            _config = config;
            _uiLanguage = uiLanguage;

            // A tool window gives the close button and the resize grip for free, and keeps the popup
            // out of the taskbar and Alt+Tab - all of which an owner-painted window would owe us.
            FormBorderStyle = FormBorderStyle.SizableToolWindow;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            MinimumSize = new Size(360, 240);

            int width = config.TranslateWindowWidth;
            int height = config.TranslateWindowHeight;
            // A size the user chose is theirs. But the first build shipped a box too small to read a
            // paragraph in, and it was written to the registry before anyone resized anything - so
            // exactly that size (or today's untouched default) means "never customised" and scales
            // with the active size profile.
            _customSize = !IsDefaultStoredSize(width, height);
            if (!_customSize)
            {
                width = AppConfig.DefaultTranslateWindowWidth;
                height = AppConfig.DefaultTranslateWindowHeight;
            }
            Size = new Size(Math.Max(MinimumSize.Width, width), Math.Max(MinimumSize.Height, height));
            _appliedSize = Size;

            _copy = Command("Copy", AppGlyphs.Copy, () => CopyRequested?.Invoke(this, EventArgs.Empty));
            _paste = Command("Paste", AppGlyphs.Paste, () => PasteRequested?.Invoke(this, EventArgs.Empty));
            _retry = Command("Again", AppGlyphs.Refresh, () => RetryRequested?.Invoke(this, EventArgs.Empty));
            _start = Command("Start Ollama", AppGlyphs.Run, () => StartServerRequested?.Invoke(this, EventArgs.Empty));
            _settings = Command("Settings", AppGlyphs.Settings, () => SettingsRequested?.Invoke(this, EventArgs.Empty));

            _language.SelectedIndexChanged += (_, _) =>
            {
                if (_loading || !(_language.SelectedItem is LanguageItem item)) return;
                TargetLanguageChosen?.Invoke(item.Code);
            };
            _language.HandleCreated += (_, _) =>
            {
                _naturalComboFontKey = null;
                if (_ready) ApplyLanguageComboMetrics(UiMetrics.For(this));
            };
            _language.FontChanged += (_, _) =>
            {
                _naturalComboFontKey = null;
            };

            _buttons.Controls.Add(_copy);
            _buttons.Controls.Add(_paste);
            _buttons.Controls.Add(_retry);
            _buttons.Controls.Add(_start);
            _buttons.Controls.Add(_settings);
            _buttons.Controls.Add(_language);

            // Keep the "?" help button in the header row so it never carves a full-height outer gutter
            // beside the text boxes and command strip.
            _headerRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            _headerRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _headerRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _headerRow.Controls.Add(_header, 0, 0);

            // Without an explicit style the column takes its content's preferred width, which collapses
            // to a narrow strip while the commands are hidden during a translation.
            _grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            _grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _grid.RowStyles.Add(new RowStyle(SizeType.Percent, 30f));
            _grid.RowStyles.Add(new RowStyle(SizeType.Percent, 70f));
            _grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _grid.Controls.Add(_headerRow, 0, 0);
            _grid.Controls.Add(_source, 0, 1);
            _grid.Controls.Add(_result, 0, 2);
            _grid.Controls.Add(_buttons, 0, 3);
            Controls.Add(_grid);

            _header.Height = Math.Max(20, Font.Height + 6);
            // Every way of dismissing the popup goes through Dismiss(), which cancels a translation
            // still in flight. Hiding without cancelling would let the answer arrive minutes later and
            // paste itself into whatever the user is doing by then.
            _autoClose.Tick += (_, _) => { _autoClose.Stop(); Dismiss(); };
            _watchForeground.Tick += (_, _) => WatchForeground();
            ResizeEnd += (_, _) => SaveBounds();
            FormClosing += (_, e) => { if (CloseToHide.Intercept(e)) Dismiss(); };

            ApplyScript();
            ApplyOpacity();
            ApplyTexts();
            ShowSourcePanel(config.TranslateShowSource);
            _ready = true;
            CompanionSurfaceRegistry.RegisterCompanion(this, CompanionSurfaceKind.TranslationResult);
            VisibleChanged += (_, _) => CompanionSurfaceRegistry.ApplyToForm(this);
        }

        /// <summary>The language the shown translation was asked for.</summary>
        public string TargetCode { get; private set; } = TranslationLanguages.UiToken;

        /// <summary>What is currently in the result box - what Copy and Paste act on.</summary>
        public string ResultText => _result.Text;

        public event EventHandler? CopyRequested;
        public event EventHandler? PasteRequested;
        public event EventHandler? RetryRequested;
        public event EventHandler? SettingsRequested;
        /// <summary>The "start Ollama" button offered when the server is installed but not running.</summary>
        public event EventHandler? StartServerRequested;
        /// <summary>The popup was dismissed while a translation was still running.</summary>
        public event EventHandler? CancelRequested;
        public event Action<string>? TargetLanguageChosen;
        /// <summary>
        /// The finished popup is up and waits for the user: the context turns the hook's F6 watch on
        /// with it (S0045 K1) and off again when it goes (<see cref="Control.VisibleChanged"/>).
        /// </summary>
        public event EventHandler? AwaitingUser;

        /// <summary>True while the model is still writing - the caller must not act on a stale answer.</summary>
        public bool IsTranslating => _busy;

        /// <summary>Never take focus from the window the user was typing in.</summary>
        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TOOLWINDOW;
                return cp;
            }
        }

        internal void AttachHelpButton(Button button)
        {
            if (_headerRow.Controls.Contains(button)) return;
            button.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            button.Margin = new Padding(2, 0, 0, 2);
            _headerRow.Controls.Add(button, 1, 0);
            _helpButton = button;
            if (_ready && UiProfileManager.IsInitialized) ApplyProfileGeometry(UiMetrics.For(this));
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // A popup of ours over the user's content: never part of a screenshot (S0026 4.2).
            ScreenCapture.ExcludeFromCapture(Handle);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_NCACTIVATE)
            {
                // A ShowWithoutActivation tool window otherwise paints its native title bar and
                // close button (X) in the dimmed inactive state, barely readable in Light theme.
                // Passing wParam=1 to DefWndProc keeps the frame painted active without taking focus.
                m.WParam = new IntPtr(1);
                DefWndProc(ref m);
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible)
            {
                _autoClose.Stop();
                _watchForeground.Stop();
                return;
            }
            if (IsHandleCreated && !IsDisposed)
                SendMessage(Handle, WM_NCACTIVATE, (IntPtr)1, IntPtr.Zero);
        }

        /// <summary>
        /// Show the popup beside the mouse pointer, clamped to the monitor the pointer is on, and
        /// start it in the "translating" state.
        /// </summary>
        /// <param name="target">
        /// The window the selection came from, or <see cref="IntPtr.Zero"/> when there is none (the
        /// tray entry translates the clipboard). It is what the foreground watch anchors on: deriving
        /// the anchor from the foreground window would capture the popup itself on the retry and
        /// change-language paths, which are reached by clicking the popup.
        /// </param>
        public void ShowTranslating(string targetCode, string sourceText, string status, IntPtr target, bool promptMode = false)
        {
            LeaveMessageMode();
            TargetCode = targetCode;
            _promptMode = promptMode;
            _busy = true;
            AnchorOn(target);
            if (!promptMode) SelectLanguage(targetCode);
            _source.Text = sourceText;
            _result.Text = "";
            _header.Text = status;
            SetActions(result: false, settings: false, retry: false, start: false);
            _autoClose.Stop();
            _watchForeground.Stop();
            PlaceAtCursor();
            ClearSelection(_source);
            ClearSelection(_result);
        }

        /// <summary>A chunk of the streamed answer (already on the UI thread).</summary>
        public void AppendChunk(string text)
        {
            if (IsDisposed || text.Length == 0) return;
            _result.AppendText(text);
        }

        /// <summary>The retry starts over, so drop what the first attempt already painted.</summary>
        public void ResetStream()
        {
            if (IsDisposed) return;
            _result.Text = "";
        }

        /// <summary>The finished translation plus the one-line note above it.</summary>
        /// <param name="canPaste">
        /// False when the translation did not come from a selection (the tray entry translates the
        /// clipboard), so there is nothing to paste over and offering the button would be a lie.
        /// Null keeps whatever the current answer was shown with - re-showing the same text with a
        /// different note must not resurrect a button that does not apply.
        /// </param>
        public void ShowResult(string text, string note, bool? canPaste = null)
        {
            if (IsDisposed) return;
            LeaveMessageMode();
            _busy = false;
            if (canPaste.HasValue) _canPaste = canPaste.Value;
            _result.Text = text;
            ClearSelection(_result);
            ClearSelection(_source);
            _header.Text = note;
            SetActions(result: true, settings: false, retry: true, start: false);
            if (_ready && UiProfileManager.IsInitialized) ApplyProfileGeometry(UiMetrics.For(this));
            StartWatchers();
        }

        /// <summary>An error or a refusal: one honest line, plus the buttons that can fix it.</summary>
        public void ShowMessage(string message, bool offerSettings, bool offerRetry, bool offerStart = false)
        {
            if (IsDisposed) return;
            _busy = false;
            _result.Text = message;
            ClearSelection(_result);
            ClearSelection(_source);
            // A title rather than an empty row above the message.
            _header.Text = T("Translation");
            SetActions(result: false, settings: offerSettings, retry: offerRetry, start: offerStart);
            if (!_messageMode) _heightBeforeMessage = Height;
            _messageMode = true;
            ApplySourceVisibility();
            if (_ready && UiProfileManager.IsInitialized) ApplyProfileGeometry(UiMetrics.For(this));
            else FitToMessage();
            StartWatchers();
        }

        public void ShowSourcePanel(bool visible)
        {
            _sourceWanted = visible;
            ApplySourceVisibility();
        }

        private void ApplySourceVisibility()
        {
            bool visible = _sourceWanted && !_messageMode;
            _source.Visible = visible;
            _grid.RowStyles[1] = visible ? new RowStyle(SizeType.Percent, 30f) : new RowStyle(SizeType.Absolute, 0f);
            if (_ready && UiProfileManager.IsInitialized) ApplyProfileGeometry(UiMetrics.For(this));
        }

        public void ApplyOpacity()
            => Opacity = ThemePalette.ClampWindowOpacity(_config.TranslateWindowOpacity) / 100.0;

        public void ApplyLanguage(string uiLanguage)
        {
            HelpLanguage = uiLanguage;
            _uiLanguage = uiLanguage;
            ApplyScript();
            ApplyTexts();
            SelectLanguage(TargetCode);
            if (_ready && UiProfileManager.IsInitialized) ApplyProfileGeometry(UiMetrics.For(this));
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                Dismiss();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        /// <summary>
        /// The window the popup belongs to: the one the selection came from, or - when there is none,
        /// or when a retry was started by clicking the popup - whatever is in front that is not us.
        /// </summary>
        private void AnchorOn(IntPtr target)
        {
            if (target != IntPtr.Zero) { _openedOver = target; return; }
            IntPtr foreground = GetForegroundWindow();
            if (foreground != IntPtr.Zero && foreground != Handle) _openedOver = foreground;
        }

        /// <summary>
        /// F6 (S0045 K1, <c>INPUT-PARITY</c> rule 1): into the popup when the focus is elsewhere, back to
        /// the window it opened over when the focus is already here. Only on the user's own key - the
        /// popup still never takes the focus by itself.
        /// </summary>
        public void ToggleKeyboardFocus()
        {
            if (!Visible || _busy) return;
            if (ContainsFocus) { ReturnFocus(); return; }
            SetKeyboardReachable(true);
            ForegroundActivator.Activate(this);
            Control first = FirstCommand();
            first.Focus();
        }

        private void ReturnFocus()
        {
            SetKeyboardReachable(false);
            if (_openedOver != IntPtr.Zero && _openedOver != Handle) SetForegroundWindow(_openedOver);
        }

        /// <summary>The first visible command, else the answer itself - where Tab starts.</summary>
        private Control FirstCommand()
        {
            foreach (Control control in _buttons.Controls)
                if (control.Visible && control is Button) return control;
            return _result;
        }

        /// <summary>
        /// The commands leave the tab order while the popup is only looked at, and join it while the
        /// keyboard is in it.
        /// </summary>
        private void SetKeyboardReachable(bool reachable)
        {
            foreach (Control control in _buttons.Controls)
                if (control is Button) control.TabStop = reachable;
        }

        /// <summary>
        /// The single way the popup goes away - Esc, the title-bar ×, the auto-close timer or the
        /// foreground watch. A translation still in flight is cancelled here, because an answer that
        /// arrives after the user dismissed the window would otherwise paste itself into whatever they
        /// moved on to.
        /// </summary>
        public void Dismiss()
        {
            // Opened into from the keyboard: hand the focus back where it came from before the window
            // goes, or Windows picks whatever is next in the z-order.
            if (ContainsFocus) ReturnFocus();
            if (_busy)
            {
                _busy = false;
                CancelRequested?.Invoke(this, EventArgs.Empty);
            }
            Hide();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                CompanionSurfaceRegistry.UnregisterCompanion(this);
                _autoClose.Dispose();
                _watchForeground.Dispose();
            }
            base.Dispose(disposing);
            if (disposing) _ownFont?.Dispose(); // after the controls stop drawing with it
        }

        /// <summary>The size profile changed (or was chosen at opening): scale chrome, targets, combo, minimum and default size.</summary>
        protected override void OnUiProfileApplied(UiMetrics metrics)
        {
            base.OnUiProfileApplied(metrics);
            if (_ready) ApplyProfileGeometry(metrics);
        }

        /// <summary>A language family or a size profile changed the typography: the status row and language picker follow it.</summary>
        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            UiMetrics metrics = UiMetrics.For(this);
            _header.Height = Math.Max(metrics.Device(this, metrics.Logical(20)), Font.Height + metrics.Device(this, metrics.Logical(6)));
            if (!_ready) return;
            MeasureLanguageWidth(metrics);
            ApplyLanguageComboMetrics(metrics);
        }

        // ---- internals -------------------------------------------------------------------

        private void SetActions(bool result, bool settings, bool retry, bool start)
        {
            _hasActionState = true;
            _showResult = result;
            _showSettings = settings;
            _showRetry = retry;
            _showStart = start;
            _copy.Visible = result;
            _paste.Visible = result && _canPaste;
            _retry.Visible = retry;
            _start.Visible = start;
            _settings.Visible = settings;
            _language.Visible = !_promptMode && (result || retry);
        }

        private void StartWatchers()
        {
            // Re-anchor on where the user is *now*, not on where they were when they pressed the
            // chord: someone who looked at another window while the model wrote would otherwise have
            // the finished translation dismissed 400 ms after it appeared.
            AnchorOn(IntPtr.Zero);
            // Only after the answer is in: closing the popup the moment the user clicks back into
            // their editor would throw away the translation they are waiting for.
            _watchForeground.Start();
            AwaitingUser?.Invoke(this, EventArgs.Empty);
            int seconds = Math.Max(0, _config.TranslateWindowTimeout);
            if (seconds <= 0) return;
            _autoClose.Interval = seconds * 1000;
            _autoClose.Start();
        }

        internal void RefreshImportedTimeout()
        {
            bool running = _autoClose.Enabled;
            _autoClose.Stop();
            int seconds = Math.Max(0, _config.TranslateWindowTimeout);
            if (seconds > 0 && (running || Visible && !_busy))
            { _autoClose.Interval = seconds * 1000; _autoClose.Start(); }
        }

        /// <summary>
        /// A window that never takes focus never gets <c>Deactivate</c>, so "close when the user goes
        /// somewhere else" is a poll: the popup lives as long as the window it opened over stays in
        /// front (the user is still reading), and closes as soon as they move on.
        /// </summary>
        internal void KeepOpenForHelp() { _autoClose.Stop(); _watchForeground.Stop(); }

        private void WatchForeground()
        {
            if (!Visible) return;

            // Reading it counts as using it: while the pointer is over the popup the auto-close
            // countdown keeps restarting, so a translation never vanishes mid-sentence. It resumes
            // the moment the pointer leaves.
            if (_autoClose.Enabled && Bounds.Contains(MousePosition))
            {
                _autoClose.Stop();
                _autoClose.Start();
                return;
            }

            if (ContainsFocus) return;
            IntPtr foreground = GetForegroundWindow();
            if (foreground == Handle || foreground == _openedOver || foreground == IntPtr.Zero) return;
            Dismiss();
        }

        private void PlaceAtCursor()
        {
            if (_ready && UiProfileManager.IsInitialized) ApplyProfileGeometry(UiMetrics.For(this));
            Point cursor = MousePosition;
            Rectangle area = Screen.FromPoint(cursor).WorkingArea;
            // A remembered size from a bigger monitor must not hang off this one.
            int fitWidth = Math.Max(MinimumSize.Width, Math.Min(Width, area.Width - 24));
            int fitHeight = Math.Max(MinimumSize.Height, Math.Min(Height, area.Height - 24));
            if (fitWidth != Width || fitHeight != Height) { Size = new Size(fitWidth, fitHeight); _appliedSize = Size; }

            int x = cursor.X + 12;
            int y = cursor.Y + 12;
            if (x + Width > area.Right) x = cursor.X - Width - 12;
            if (y + Height > area.Bottom) y = cursor.Y - Height - 12;
            x = Math.Max(area.Left, Math.Min(x, area.Right - Width));
            y = Math.Max(area.Top, Math.Min(y, area.Bottom - Height));

            if (!Visible)
            {
                Location = new Point(x, y);
                Show(); // ShowWithoutActivation - the source window keeps the focus
                // Show() creates the handle and applies the active size profile, which may grow the
                // popup past the edge computed from the pre-profile size.
                int cx = Math.Max(area.Left, Math.Min(x, area.Right - Width));
                int cy = Math.Max(area.Top, Math.Min(y, area.Bottom - Height));
                if (cx != Left || cy != Top)
                    SetWindowPos(Handle, HWND_TOPMOST, cx, cy, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
            }
            else
            {
                SetWindowPos(Handle, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
            }
            _placed = true;
        }

        private void SaveBounds()
        {
            // Not before the window has been placed once: a layout pass during construction would
            // otherwise persist the default size as if the user had chosen it.
            // Moving without resizing (ResizeEnd fires for moves too) must not lock in a
            // profile-scaled default size as a user override.
            if (!_placed || _messageMode || WindowState != FormWindowState.Normal || Size == _appliedSize) return;
            _customSize = true;
            _appliedSize = Size;
            _config.TranslateWindowWidth = Width;
            _config.TranslateWindowHeight = Height;
            _config.Save();
        }

        private static bool IsDefaultStoredSize(int width, int height)
            => width <= 0 || height <= 0
               || (width == FirstReleaseWidth && height == FirstReleaseHeight)
               || (width == AppConfig.DefaultTranslateWindowWidth && height == AppConfig.DefaultTranslateWindowHeight);

        private void ApplyProfileGeometry(UiMetrics metrics)
        {
            int gap = metrics.Device(this, metrics.Gap);
            _grid.Padding = new Padding(gap);
            _header.Height = Math.Max(metrics.Device(this, metrics.Logical(20)), Font.Height + metrics.Device(this, metrics.Logical(6)));
            // Width first: every WinForms resize of a drop-down list puts its height back to the font's.
            MeasureLanguageWidth(metrics);
            ApplyLanguageComboMetrics(metrics);

            Rectangle area = (Visible ? Screen.FromControl(this) : Screen.FromPoint(MousePosition)).WorkingArea;
            int margin = metrics.Device(this, metrics.Logical(24));
            int maxWidth = Math.Max(1, area.Width - margin);
            int maxHeight = Math.Max(1, area.Height - margin);

            int frameWidth = Math.Max(0, Width - ClientSize.Width);
            int frameHeight = Math.Max(0, Height - ClientSize.Height);
            int horizontalChrome = _grid.Padding.Horizontal + _buttons.Margin.Horizontal + frameWidth;

            int baseMinW = metrics.Device(this, metrics.Logical(360));
            int baseMinH = metrics.Device(this, metrics.Logical(240));
            int rowWidth = MeasureCommandRowWidth() + horizontalChrome;
            int buttonsHeight = MeasureCommandRowHeight(Math.Max(1, maxWidth - horizontalChrome)) + _buttons.Margin.Vertical;
            int minLines = _source.Visible ? 6 : 4;
            int headerHeight = Math.Max(_header.Height + _header.Margin.Vertical,
                _helpButton != null ? _helpButton.Height + _helpButton.Margin.Vertical : 0);
            int chromeHeight = _grid.Padding.Vertical + headerHeight + _headerRow.Margin.Vertical + buttonsHeight + frameHeight;
            int contentMinH = chromeHeight + Math.Max(1, Font.Height) * minLines + metrics.Device(this, metrics.Logical(12));

            int minW = Math.Min(maxWidth, Math.Max(baseMinW, rowWidth));
            int minH = Math.Min(maxHeight, Math.Max(baseMinH, contentMinH));
            MinimumSize = new Size(minW, minH);

            int targetW, targetH;
            if (!_customSize)
            {
                double sizeScale = ButtonGlyphs.Dpi(this) / 96.0 * metrics.InterfaceScale;
                double heightScale = sizeScale * Math.Min(1.5, Math.Max(1.0, metrics.TextScale));
                targetW = (int)Math.Round(AppConfig.DefaultTranslateWindowWidth * sizeScale);
                targetH = (int)Math.Round(AppConfig.DefaultTranslateWindowHeight * heightScale);
            }
            else
            {
                targetW = Width;
                targetH = Height;
            }

            int nextW = Math.Min(maxWidth, Math.Max(minW, targetW));
            int nextH = Math.Min(maxHeight, Math.Max(minH, targetH));
            if (Width != nextW || Height != nextH) Size = new Size(nextW, nextH);
            _appliedSize = Size;
            if (_messageMode) FitToMessage();
        }

        /// <summary>
        /// Shrink (or grow) the popup to the header, the wrapped message and the commands. The height is
        /// the popup's own, never the user's: it is not saved and is undone by the next translation.
        /// </summary>
        private void FitToMessage()
        {
            int textWidth = Math.Max(1, ClientSize.Width - _grid.Padding.Horizontal - _result.Margin.Horizontal
                - SystemInformation.VerticalScrollBarWidth - SystemInformation.Border3DSize.Width * 2);
            int textHeight = TextRenderer.MeasureText(_result.Text, _result.Font, new Size(textWidth, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl).Height
                + _result.Font.Height + SystemInformation.Border3DSize.Height * 2;
            int header = Math.Max(_header.Height + _header.Margin.Vertical,
                _helpButton != null ? _helpButton.Height + _helpButton.Margin.Vertical : 0) + _headerRow.Margin.Vertical;
            int buttons = MeasureCommandRowHeight(Math.Max(1, ClientSize.Width - _grid.Padding.Horizontal - _buttons.Margin.Horizontal))
                + _buttons.Margin.Vertical;
            int height = _grid.Padding.Vertical + header + textHeight + _result.Margin.Vertical + buttons
                + Math.Max(0, Height - ClientSize.Height);
            MinimumSize = new Size(MinimumSize.Width, Math.Min(MinimumSize.Height, height));
            Height = height;
            _appliedSize = Size;
        }

        private void LeaveMessageMode()
        {
            if (!_messageMode) return;
            _messageMode = false;
            MinimumSize = new Size(MinimumSize.Width, Math.Max(MinimumSize.Height, 240));
            Height = Math.Max(MinimumSize.Height, _heightBeforeMessage);
            _appliedSize = Size;
            ApplySourceVisibility();
            if (_ready && UiProfileManager.IsInitialized) ApplyProfileGeometry(UiMetrics.For(this));
        }

        private System.Collections.Generic.IEnumerable<Control> ActiveActionControls()
        {
            bool useResultDefault = !_hasActionState || (!_showResult && !_showSettings && !_showRetry && !_showStart);
            if (useResultDefault || _showResult) yield return _copy;
            if ((useResultDefault || _showResult) && _canPaste) yield return _paste;
            if (useResultDefault || _showRetry) yield return _retry;
            if (!useResultDefault && _showStart) yield return _start;
            if (!useResultDefault && _showSettings) yield return _settings;
            if (!_promptMode && (useResultDefault || _showResult || _showRetry)) yield return _language;
        }

        private int MeasureCommandRowWidth()
        {
            int width = 0;
            foreach (Control control in ActiveActionControls())
            {
                int w = control == _language ? _language.Width : control.PreferredSize.Width;
                width += w + control.Margin.Horizontal;
            }
            return width;
        }

        private int MeasureCommandRowHeight(int availableWidth)
        {
            int x = 0;
            int rowHeight = 0;
            int totalHeight = 0;
            bool any = false;
            foreach (Control control in ActiveActionControls())
            {
                any = true;
                int w = (control == _language ? _language.Width : control.PreferredSize.Width) + control.Margin.Horizontal;
                int h = (control == _language ? _language.Height : control.PreferredSize.Height) + control.Margin.Vertical;
                if (x > 0 && x + w > availableWidth)
                {
                    totalHeight += rowHeight;
                    x = 0;
                    rowHeight = 0;
                }
                x += w;
                rowHeight = Math.Max(rowHeight, h);
            }
            return any ? totalHeight + rowHeight : 0;
        }

        private void ApplyLanguageComboMetrics(UiMetrics metrics)
        {
            int half = metrics.Device(this, metrics.Logical(ButtonGlyphs.CommandGapLogical)) / 2;
            int vertical = metrics.Device(this, metrics.Logical(3));
            _language.Margin = new Padding(half, vertical, half, vertical);

            // The combo of a popup that has not been shown yet has no handle, and a target measured without it
            // would leave it at the pointer height. The popup's own handle must exist first: it attaches the profile.
            if (!_language.IsHandleCreated)
            {
                if (!IsHandleCreated) return;
                _ = _language.Handle; // HandleCreated applies the metrics; the calls below find them applied
            }
            Font font = _language.Font;
            string fontKey = $"{font.FontFamily.Name}|{font.SizeInPoints:F2}|{(int)font.Style}";
            int currentSelection = (int)SendMessage(_language.Handle, CB_GETITEMHEIGHT, (IntPtr)(-1), IntPtr.Zero);
            int currentItem = (int)SendMessage(_language.Handle, CB_GETITEMHEIGHT, IntPtr.Zero, IntPtr.Zero);
            if (_naturalComboFontKey != fontKey)
            {
                _naturalComboFontKey = fontKey;
                _naturalComboSelectionHeight = Math.Max(1, currentSelection > 0 ? currentSelection : font.Height + 2);
                _naturalComboItemHeight = Math.Max(1, currentItem > 0 ? currentItem : font.Height + 4);
            }

            int borderHeight = Math.Max(0, _language.Height - Math.Max(0, currentSelection));
            int target = metrics.Touch ? metrics.Device(this, metrics.Target) : 0;
            int wantedSelection = metrics.Touch ? Math.Max(_naturalComboSelectionHeight, target - borderHeight) : _naturalComboSelectionHeight;
            _language.HeldSelectionHeight = metrics.Touch ? wantedSelection : 0;
            if (wantedSelection > 0 && currentSelection != wantedSelection)
                _language.SetSelectionHeight(wantedSelection);

            int wantedItem = metrics.Touch ? Math.Max(_naturalComboItemHeight, target) : _naturalComboItemHeight;
            if (wantedItem > 0 && currentItem != wantedItem)
                SendMessage(_language.Handle, CB_SETITEMHEIGHT, IntPtr.Zero, (IntPtr)wantedItem);
        }

        /// <summary>
        /// A drop-down list whose taller selection field survives a resize. WinForms puts the font's own height
        /// into every SetBounds of such a list (a flow layout pass, a new width), and the native control shrinks
        /// its selection field with it, so the touch height is sent again after each one.
        /// </summary>
        private sealed class HeldHeightComboBox : ComboBox
        {
            private bool _sending;

            /// <summary>The selection field height to keep, in pixels; 0 keeps the control's own.</summary>
            public int HeldSelectionHeight { get; set; }

            public void SetSelectionHeight(int height)
            {
                Control? parent = Parent;
                _sending = true;
                parent?.SuspendLayout();
                try { SendMessage(Handle, CB_SETITEMHEIGHT, (IntPtr)(-1), (IntPtr)height); }
                finally
                {
                    parent?.ResumeLayout(false);
                    _sending = false;
                }
            }

            protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified)
            {
                base.SetBoundsCore(x, y, width, height, specified);
                if (!_sending && HeldSelectionHeight > 0 && IsHandleCreated) SetSelectionHeight(HeldSelectionHeight);
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ClearSelection(_source);
            ClearSelection(_result);
        }

        private static void ClearSelection(TextBox box)
        {
            box.SelectionStart = 0;
            box.SelectionLength = 0;
        }

        private void ApplyTexts()
        {
            Text = T("Translation");
            _source.AccessibleName = T("Source");
            _result.AccessibleName = T("Result");
            _copy.Text = T("Copy");
            _paste.Text = T("Paste");
            _retry.Text = T("Again");
            _start.Text = T("Start Ollama");
            _settings.Text = T("Settings");
            ReloadLanguages();
        }

        private void ReloadLanguages()
        {
            _loading = true;
            _language.Items.Clear();
            _language.Items.Add(new LanguageItem(TranslationLanguages.UiToken, _uiLanguage));
            _language.Items.Add(new LanguageItem(TranslationLanguages.ActiveToken, _uiLanguage));
            foreach (string code in TranslationLanguages.AllCodes)
                _language.Items.Add(new LanguageItem(code, _uiLanguage));
            _loading = false;
            MeasureLanguageWidth();
        }

        /// <summary>Wide enough for the longest label in the current language, never a fixed number.</summary>
        private void MeasureLanguageWidth() => MeasureLanguageWidth(UiMetrics.For(this));

        private void MeasureLanguageWidth(UiMetrics metrics)
        {
            int width = 0;
            Font font = _language.Font;
            foreach (object item in _language.Items)
                width = Math.Max(width, TextRenderer.MeasureText(item.ToString() ?? "", font).Width);
            int arrow = Math.Max(SystemInformation.VerticalScrollBarWidth, metrics.Device(this, metrics.Logical(17)));
            _language.Width = width + arrow + metrics.Device(this, metrics.Logical(16));
        }

        private void SelectLanguage(string code)
        {
            _loading = true;
            for (int i = 0; i < _language.Items.Count; i++)
                if (_language.Items[i] is LanguageItem item
                    && string.Equals(item.Code, code, StringComparison.OrdinalIgnoreCase))
                {
                    _language.SelectedIndex = i;
                    break;
                }
            _loading = false;
        }

        private void ApplyScript()
        {
            bool rtl = Localization.IsRightToLeft(_uiLanguage);
            RightToLeft = rtl ? RightToLeft.Yes : RightToLeft.No;
            RightToLeftLayout = rtl;
            // Not "null means leave it alone": switching from Hindi back to English has to switch the
            // family back too, so the wanted family is always resolved, exactly as SettingsForm does.
            string wanted = Localization.FontFamily(_uiLanguage) ?? SystemFonts.MessageBoxFont.FontFamily.Name;
            if (Font.FontFamily.Name == wanted) return;
            try
            {
                // A font handed to a control is never disposed by WinForms, and this runs again on
                // every language change - so the one we replace has to be released by hand.
                Font? replaced = _ownFont;
                _ownFont = new Font(wanted, SystemFonts.MessageBoxFont.SizeInPoints);
                SetBaseFont(_ownFont);   // the size profile is composed on the new family at once
                replaced?.Dispose();
            }
            catch { /* the font is missing on this machine - keep the default */ }
        }

        private Button Command(string english, string glyph, Action action)
        {
            var button = new Button
            {
                Text = T(english),
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = new Padding(3, 3, 6, 3),
                // A popup that never activates would otherwise hand the first click to focus.
                TabStop = false,
            };
            button.Click += (_, _) => action();
            ButtonGlyphs.Attach(button, glyph);
            ButtonGlyphs.UseCommandMetric(button);
            return button;
        }

        private string T(string en) => Localization.Translate(_uiLanguage, en);

        /// <summary>Combo entry: shows the language label, carries the code the profile stores.</summary>
        private sealed class LanguageItem
        {
            public readonly string Code;
            private readonly string _label;

            public LanguageItem(string code, string uiLanguage)
            {
                Code = code;
                _label = TranslationLanguages.Label(code, uiLanguage);
            }

            public override string ToString() => _label;
        }
    }
}
