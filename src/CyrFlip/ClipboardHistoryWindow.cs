using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CyrFlip
{
    /// <summary>Small topmost, owner-painted history strip. It hides instead of closing.</summary>
    internal sealed class ClipboardHistoryWindow : ThemedForm
    {
        private int HeaderHeight => Scale(44);
        // The help button is exactly as tall as the header, so it shrinks with the size profile (CYRFLP-0370).
        internal int HelpButtonEdge => HeaderHeight;
        // A cell holds three lines of text, so its height follows the text enlargement as well (UI-SIZING section 2 rule 3).
        private int CellHeight => ScaleText(84);
        private int ResizeGrip => Scale(6);
        private int CellButtonWidth => Scale(32);
        // A preview that fits one line needs no body rows: the cell is as low as its two stacked buttons allow (CYRFLP-0427).
        private int ShortCellHeight => ScaleText(56);
        private int BannerHeight => _service.Paused && _config.EnableClipboardHistory ? ScaleText(22) : 0;
        private int BodyTop => HeaderHeight + BannerHeight;
        // The pin answers the top of the button column, delete the rest of the cell.
        private int PinZoneHeight => Scale(36);
        // 28 logical px to the close button (S0060 I-M2, the ICON-RENDER target floor); it was 26.
        private int SearchButtonLeft => Scale(4);
        private int HideButtonLeft => Scale(32);
        private int HeaderTextLeft => Scale(60);
        // The header end the caption never enters: the help button and its margin.
        private int HeaderTextRight => Scale(50);
        private const int WmActivate = 0x0006;
        private const int WmNcHitTest = 0x0084;
        private const int HtClient = 1;
        private const int HtLeft = 10;
        private const int HtRight = 11;
        private const int HtTop = 12;
        private const int HtTopLeft = 13;
        private const int HtTopRight = 14;
        private const int HtBottom = 15;
        private const int HtBottomLeft = 16;
        private const int HtBottomRight = 17;
        // Shared formats avoid native GDI+ allocations on every repaint.
        private static readonly StringFormat SingleLineFormat = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        // DirectionRightToLeft fixes UAX #9 bracket pairing and trailing ellipsis for ar/ur; without WS_EX_LAYOUTRTL, Near right-aligns beside the close button.
        private static readonly StringFormat SingleLineRtlFormat = new StringFormat { Alignment = StringAlignment.Near, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.DirectionRightToLeft };
        private static readonly StringFormat BodyFormat = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.LineLimit };
        private static readonly StringFormat BodyRtlFormat = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.LineLimit | StringFormatFlags.DirectionRightToLeft };
        private static readonly StringFormat SourceFormat = new StringFormat { Alignment = StringAlignment.Far, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        private readonly ClipboardHistoryService _service;
        private readonly AppConfig _config;
        private readonly Action _openSearch;
        // The failure voice (S0065 E-7): the strip owns no tray, so the context lends it its balloon.
        private readonly Action<string>? _tellRestoreFailed;
        // Opt-in direct paste (CYRFLP-0200): hides the strip after the text is copied and pastes into the previous window.
        private readonly Action? _pasteCopiedToPreviousWindow;
        private readonly Action<IntPtr>? _rememberPreviousWindow;
        private bool _dragging;
        private Point _dragStart;
        // The keyboard cursor through the full history, scrolling it into view; -1 until a key moves it, and again after a click.
        private int _cursor = -1;
        private int _firstVisible;
        private int _wheelDelta;
        private int _dpi = 96;
        private const int WmDpiChanged = 0x02E0;
        // The in-place editor of one entry's text (S0089): created on the first edit, hidden between edits.
        private TextBox? _editor;
        private Font? _editFont;
        private ClipboardHistoryEntry? _editing;
        // What the editor was handed: a text left as it was is no edit, although the control speaks CRLF.
        private string _editOriginal = "";

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        // The strip draws everything itself: geometry composes the monitor DPI with the interface scale, text
        // additionally with the text enlargement (S0076, UI-SIZING section 2).
        private UiMetrics _profile = UiMetrics.Pointer;
        private int Scale(int pixels) => Math.Max(1, (int)Math.Round(pixels * _dpi / 96.0 * _profile.InterfaceScale));
        private int ScaleText(int pixels) => Math.Max(1, (int)Math.Round(pixels * _dpi / 96.0 * _profile.InterfaceScale * _profile.TextScale));
        private int ViewportHeight => ClientSize.Height - BodyTop;
        private int PageSize => Math.Max(1, RowsFrom(_firstVisible));
        private int MaxFirstVisible => FirstShowingAtBottom(_service.Entries.Count - 1);
        // Which entries fit one line, at the width it was measured for; dropped with the fonts and on every history change.
        private readonly Dictionary<ClipboardHistoryEntry, bool> _singleLine = new Dictionary<ClipboardHistoryEntry, bool>();
        private int _singleLineWidth;
        private Graphics? _measure;
        private Bitmap? _measureSurface;
        // Built once instead of per paint - and the strip repaints on every copy. They follow the
        // window's own Font, so OnFontChanged drops them and the next paint rebuilds them.
        private Font? _titleFont, _hotkeyFont, _bigFont, _smallFont;
        private Font? _uiFont;

        public ClipboardHistoryWindow(ClipboardHistoryService service, AppConfig config, Action openSearch,
            Action<string>? tellRestoreFailed = null, Action? pasteCopiedToPreviousWindow = null,
            Action<IntPtr>? rememberPreviousWindow = null)
        {
            HelpLanguage = config.UiLanguage;
            _service = service; _config = config; _openSearch = openSearch; _tellRestoreFailed = tellRestoreFailed;
            _pasteCopiedToPreviousWindow = pasteCopiedToPreviousWindow; _rememberPreviousWindow = rememberPreviousWindow;
            Text = Localization.Translate(config.UiLanguage, "Clipboard"); TopMost = true; ShowInTaskbar = false;
            RightToLeft = Localization.IsRightToLeft(config.UiLanguage) ? RightToLeft.Yes : RightToLeft.No;
            // Never set RightToLeftLayout (WS_EX_LAYOUTRTL) on an owner-painted surface: GDI mirrors all drawn text and glyphs backwards.
            RightToLeftLayout = false;
            // WinForms otherwise paints a second, native title bar above our owner-drawn header.
            // This owner-painted surface handles WM_DPICHANGED itself: the net48 app does
            // not opt into WinForms DPI message handling, so Control.DeviceDpi stays at 96.
            AutoScaleMode = AutoScaleMode.None;
            _dpi = config.ClipboardHistoryX != int.MinValue && config.ClipboardHistoryY != int.MinValue
                ? MarkerSize.MonitorDpi(MarkerSize.MonitorAt(config.ClipboardHistoryX, config.ClipboardHistoryY))
                : MarkerSize.PrimaryDpi();
            FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual;
            ApplyUiFont();   // before the minimum: it measures the caption in this family
            MinimumSize = MinimumFor(Screen.FromPoint(config.ClipboardHistoryX != int.MinValue && config.ClipboardHistoryY != int.MinValue
                ? new Point(config.ClipboardHistoryX, config.ClipboardHistoryY) : Point.Empty).WorkingArea);
            Size saved = SizeAtDpi(config.ClipboardHistoryWidth, config.ClipboardHistoryHeight, config.ClipboardHistoryDpi, _dpi);
            Size = new Size(Math.Max(MinimumSize.Width, saved.Width), Math.Max(MinimumSize.Height, saved.Height));
            ApplyOpacity();
            DoubleBuffered = true;
            SetStyle(ControlStyles.ResizeRedraw, true);
            _service.Changed += OnHistoryChanged;
            FormClosing += OnFormClosing;
            ResizeEnd += (_, _) => SaveBounds();
            Paint += OnPaint;
            MouseDown += OnMouseDown;
            MouseMove += OnMouseMove;
            // The end of a drag is the one moment the position is worth persisting. There used to be a
            // Move handler here, and Move fires dozens of times per drag - each one running the whole
            // of AppConfig.Save(): forty-odd registry values plus a JSON serialization of both profile
            // tables, on the UI thread, to record a window that had moved four pixels.
            MouseUp += (_, _) => { if (_dragging) { _dragging = false; SaveBounds(); } };
            Resize += (_, _) => { ClampViewport(); if (_editing != null) PlaceEditor(); Invalidate(); };
            CompanionSurfaceRegistry.RegisterCompanion(this, CompanionSurfaceKind.ClipboardHistory);
            VisibleChanged += (_, _) => CompanionSurfaceRegistry.ApplyToForm(this);
            // Hiding the strip ends an edit the way a click outside does: the text is kept.
            VisibleChanged += (_, _) => { if (!Visible) EndEdit(commit: true); };
            // Recording can be switched on in Settings while the history itself has not changed.
            VisibleChanged += (_, _) => DescribeState();
        }

        public void ToggleVisible()
        {
            if (Visible) { Hide(); return; }
            // Record the window the user came from before this strip takes focus (CYRFLP-0200).
            _rememberPreviousWindow?.Invoke(WindowInterop.GetForegroundWindow());
            // The replay is lazy (S0064 H-5): a start with the history off touches no file, so the
            // file's records are read on the first open - on the pool (S0082), the window showing at
            // once and filling through Changed when they land.
            _service.StartReplay();
            // ForegroundActivator, not Activate(): from the text context menu this process has no
            // foreground rights and Windows refuses the activation without saying so.
            RestorePlacement(); Show(); ForegroundActivator.Activate(this); Invalidate();
        }

        /// <summary>
        /// The command line's <c>clipboard-history show</c> (ticket S0119): the tray item's show half alone - a strip
        /// already up is brought forward and stays where it is, never hidden, because a shortcut that "opens the
        /// history" must not close it. The chord's and the tray item's toggle are unchanged.
        /// </summary>
        public void ShowStrip()
        {
            _rememberPreviousWindow?.Invoke(WindowInterop.GetForegroundWindow());
            if (Visible) { ForegroundActivator.Activate(this); return; }
            _service.StartReplay();
            RestorePlacement(); Show(); ForegroundActivator.Activate(this); Invalidate();
        }

        public void ApplyOpacity() => Opacity = ThemePalette.ClampWindowOpacity(_config.ClipboardHistoryOpacity) / 100.0;
        public void RefreshHeader() => Invalidate(new Rectangle(0, 0, ClientSize.Width, HeaderHeight));

        /// <summary>Re-reads the UI language for the title and the owner-painted header, with no restart.</summary>
        public void ApplyLanguage()
        {
            EndEdit(commit: true);   // a direction change recreates the handles under the editor
            HelpLanguage = _config.UiLanguage;
            Text = Localization.Translate(_config.UiLanguage, "Clipboard");
            RightToLeft = Localization.IsRightToLeft(_config.UiLanguage) ? RightToLeft.Yes : RightToLeft.No;
            RightToLeftLayout = false;
            ApplyUiFont();
            ApplyGeometry();   // the minimum width follows the caption of the new language
            DescribeState();
            RefreshHeader();
        }

        private void ApplyUiFont()
        {
            Font? previous = _uiFont;
            _uiFont = new Font(Localization.FontFamily(_config.UiLanguage)
                ?? SystemFonts.MessageBoxFont.FontFamily.Name, 9f);
            SetBaseFont(_uiFont);   // the size profile is composed on the new family at once
            previous?.Dispose();
        }

        /// <summary>
        /// INPUT-PARITY rules 1-2: every click on the strip has a key. Up/Down/Home/End move a keyboard
        /// cursor through the full history, scrolling it into view (drawn only once a key moved it, so a mouse user never sees it),
        /// Enter restores that entry, Space pins or unpins it, Delete removes it, F2 edits its text, Ctrl+F opens the search.
        /// While an entry is edited every key is the editor's but three: Enter saves, Shift+Enter breaks the
        /// line, Escape discards (S0089).
        /// </summary>
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (_editing != null)
            {
                switch (keyData)
                {
                    case Keys.Escape: EndEdit(commit: false); return true;
                    case Keys.Enter: EndEdit(commit: true); return true;
                    case Keys.Shift | Keys.Enter: _editor!.SelectedText = "\r\n"; return true;
                }
                return base.ProcessCmdKey(ref msg, keyData);
            }
            if (keyData == Keys.Escape) { Hide(); return true; }
            if (keyData == (Keys.Control | Keys.F)) { _openSearch(); return true; }
            IReadOnlyList<ClipboardHistoryEntry> items = _service.Entries;
            switch (keyData)
            {
                case Keys.Down: MoveCursor(_cursor < 0 ? _firstVisible : _cursor + 1, items.Count); return true;
                case Keys.Up: MoveCursor(_cursor < 0 ? _firstVisible : _cursor - 1, items.Count); return true;
                case Keys.PageDown: MoveCursor(_cursor < 0 ? _firstVisible + PageSize : _cursor + PageSize, items.Count); return true;
                case Keys.PageUp: MoveCursor(_cursor < 0 ? _firstVisible - PageSize : _cursor - PageSize, items.Count); return true;
                case Keys.Home: MoveCursor(0, items.Count); return true;
                case Keys.End: MoveCursor(items.Count - 1, items.Count); return true;
            }
            if (_cursor >= 0 && _cursor < items.Count)
            {
                ClipboardHistoryEntry item = items[_cursor];
                switch (keyData)
                {
                    case Keys.Enter: PickEntry(item, forceDirectPaste: false); return true;
                    case Keys.Shift | Keys.Enter: PickEntry(item, forceDirectPaste: true); return true;
                    case Keys.Space: _service.TogglePin(item); return true;
                    case Keys.Delete: _service.Delete(item); return true;
                    case Keys.F2: BeginEdit(item); return true;
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        /// <summary>
        /// Open the editor over <paramref name="entry"/>'s cell with its whole text (S0089): the cell paints a
        /// one-line preview, the editor holds what is stored. The caret starts where the preview does.
        /// </summary>
        private void BeginEdit(ClipboardHistoryEntry entry)
        {
            EndEdit(commit: true);
            TextBox editor = EnsureEditor();
            _editing = entry;
            if (!PlaceEditor()) { _editing = null; return; }
            // An EDIT control breaks a line only on CRLF.
            editor.Text = entry.Text.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");
            _editOriginal = editor.Text;
            editor.Visible = true;
            editor.Focus();
            editor.Select(0, 0);
            editor.ScrollToCaret();
            Invalidate();
        }

        /// <summary>
        /// Close the editor; with <paramref name="commit"/> its text replaces the entry's - through the service,
        /// which leaves the entry as it was for an empty text. The keyboard focus comes back to the strip only
        /// when the editor held it: a click in another window took it already.
        /// </summary>
        private void EndEdit(bool commit) => EndEdit(commit, refocus: _editor != null && _editor.Focused);

        private void EndEdit(bool commit, bool refocus)
        {
            ClipboardHistoryEntry? entry = _editing;
            TextBox? editor = _editor;
            if (entry == null || editor == null) return;
            // First: hiding the editor moves the focus, and its LostFocus comes back here.
            _editing = null;
            string text = editor.Text;
            bool edited = !string.Equals(text, _editOriginal, StringComparison.Ordinal);
            editor.Visible = false;
            editor.Text = "";
            _editOriginal = "";
            if (refocus && Visible) Focus();
            if (commit && edited) _service.UpdateText(entry, text);
            Invalidate();
        }

        /// <summary>Keep the edited row in view and the editor over its text area; false when the entry is gone.</summary>
        private bool PlaceEditor()
        {
            if (_editing == null || _editor == null) return false;
            IReadOnlyList<ClipboardHistoryEntry> entries = _service.Entries;
            int index = -1;
            for (int i = 0; i < entries.Count; i++)
                if (ReferenceEquals(entries[i], _editing)) { index = i; break; }
            if (index < 0) return false;
            ScrollIntoView(index);
            Rectangle text = TextZone(CellBounds(index));
            // The painted text's own column (DrawCell), clear of the window's resize grip.
            _editor.Bounds = new Rectangle(text.X + Scale(6), text.Y + Scale(2),
                Math.Max(Scale(20), text.Width - Scale(12)), Math.Max(Scale(20), text.Height - Scale(4)));
            return true;
        }

        private TextBox EnsureEditor()
        {
            if (_editor == null)
            {
                _editor = new TextBox
                {
                    Multiline = true, WordWrap = true, ScrollBars = ScrollBars.Vertical, AcceptsReturn = false, AcceptsTab = false,
                    BorderStyle = BorderStyle.FixedSingle, MaxLength = ClipboardHistoryService.MaxTextChars,
                    CausesValidation = false, Visible = false,
                };
                // A click in another window, or anything else that takes the focus, saves the edit - once the
                // focus has moved, so that hiding the editor cannot hand the focus back to it.
                _editor.LostFocus += (_, _) =>
                {
                    ClipboardHistoryEntry? editing = _editing;
                    if (editing == null || !IsHandleCreated) return;
                    BeginInvoke(new Action(() =>
                    {
                        if (ReferenceEquals(_editing, editing) && _editor != null && !_editor.Focused) EndEdit(commit: true, refocus: false);
                    }));
                };
                ControlDpi.Adopt(this, _editor);
                Controls.Add(_editor);
            }
            // Pixel units, like the painted cells: the strip, not WinForms, follows the monitor DPI and the size profile.
            float pixels = (float)(9 * _dpi / 72.0 * _profile.InterfaceScale * _profile.TextScale);
            if (_editFont == null || Math.Abs(_editFont.Size - pixels) > 0.01f || _editFont.FontFamily.Name != Font.FontFamily.Name)
            {
                _editFont = new Font(Font.FontFamily, pixels, FontStyle.Regular, GraphicsUnit.Pixel);
                RetireFont(_editFont);   // the editor holds it: freed with the window, never before
                _editor.Font = _editFont;
            }
            return _editor;
        }

        /// <summary>
        /// One restore through the failure voice (S0065 E-7): <see cref="ClipboardHistoryService.Restore"/>
        /// answers false while another program holds the clipboard, and a click that did nothing used
        /// to be indistinguishable from a click that worked - the user pasted the previous clipboard
        /// into their document.
        /// </summary>
        private void PickEntry(ClipboardHistoryEntry item, bool forceDirectPaste)
        {
            bool directPaste = _pasteCopiedToPreviousWindow != null
                && (forceDirectPaste || _config.ClipboardHistoryDirectPaste);
            if (!directPaste)
            {
                RestoreEntry(item);
                return;
            }
            if (!_service.Restore(item))
            {
                string? notice = RestoreNotice(false, ru => Localization.Translate(_config.UiLanguage, ru));
                if (notice != null) _tellRestoreFailed?.Invoke(notice);
                return;
            }
            Hide();
            _pasteCopiedToPreviousWindow!();
        }

        private void RestoreEntry(ClipboardHistoryEntry item)
        {
            string? notice = RestoreNotice(_service.Restore(item), ru => Localization.Translate(_config.UiLanguage, ru));
            if (notice != null) _tellRestoreFailed?.Invoke(notice);
        }

        /// <summary>The header caption's format: RTL paragraph direction (left-aligned beside the close icon) for ar/ur.</summary>
        internal static StringFormat CaptionFormat(string language)
            => Localization.IsRightToLeft(language) ? SingleLineRtlFormat : SingleLineFormat;

        /// <summary>The sentence a refused restore says, or null when it restored - the pure core.</summary>
        internal static string? RestoreNotice(bool restored, Func<string, string> translate)
            => restored ? null : translate("Could not copy the text to the clipboard. Try again.");

        private void MoveCursor(int index, int count)
        {
            if (count == 0) { _cursor = -1; return; }
            _cursor = Math.Max(0, Math.Min(count - 1, index));
            ScrollIntoView(_cursor);
            Invalidate();
        }

        private void ScrollIntoView(int index)
        {
            if (index < _firstVisible) _firstVisible = index;
            else if (index >= _firstVisible + PageSize) _firstVisible = FirstShowingAtBottom(index);
            ClampViewport();
        }

        private bool IsSingleLine(ClipboardHistoryEntry entry)
        {
            int width = TextWidth(ClientSize.Width);
            if (width != _singleLineWidth) { _singleLine.Clear(); _singleLineWidth = width; }
            if (_singleLine.TryGetValue(entry, out bool single)) return single;
            EnsureFonts();
            if (_measure == null) { _measureSurface = new Bitmap(1, 1); _measure = Graphics.FromImage(_measureSurface); }
            string preview = entry.Preview;
            single = preview.Length < ClipboardHistoryEntry.PreviewLength
                && CountThatFits(_measure, preview, _bigFont!, width) == preview.Length;
            _singleLine[entry] = single;
            return single;
        }

        private int RowHeight(ClipboardHistoryEntry entry) => IsSingleLine(entry) ? ShortCellHeight : CellHeight;

        /// <summary>How many whole rows fit the viewport from <paramref name="first"/> down.</summary>
        private int RowsFrom(int first)
        {
            IReadOnlyList<ClipboardHistoryEntry> entries = _service.Entries;
            int used = 0, rows = 0;
            for (int i = Math.Max(0, first); i < entries.Count; i++, rows++)
                if ((used += RowHeight(entries[i])) > ViewportHeight) break;
            return rows;
        }

        /// <summary>The first row to show so that <paramref name="last"/> is the lowest whole one.</summary>
        private int FirstShowingAtBottom(int last)
        {
            IReadOnlyList<ClipboardHistoryEntry> entries = _service.Entries;
            if (entries.Count == 0) return 0;
            int first = Math.Max(0, Math.Min(last, entries.Count - 1));
            int used = RowHeight(entries[first]);
            while (first > 0 && (used += RowHeight(entries[first - 1])) <= ViewportHeight) first--;
            return first;
        }

        /// <summary>The cell of an entry at or below the first visible one.</summary>
        private Rectangle CellBounds(int index)
        {
            IReadOnlyList<ClipboardHistoryEntry> entries = _service.Entries;
            int top = BodyTop;
            for (int i = _firstVisible; i < index; i++) top += RowHeight(entries[i]);
            return new Rectangle(0, top, ClientSize.Width, RowHeight(entries[index]));
        }

        private void ClampViewport()
        {
            _firstVisible = Math.Max(0, Math.Min(MaxFirstVisible, _firstVisible));
            _cursor = Math.Min(_cursor, _service.Entries.Count - 1);
        }

        /// <summary>The banner is painted text; a screen reader hears it as the window's description.</summary>
        private void DescribeState()
            => AccessibleDescription = BannerHeight > 0 ? Localization.Translate(_config.UiLanguage, "Recording paused") : null;

        private void OnHistoryChanged(object? sender, EventArgs e)
        {
            _singleLine.Clear();
            DescribeState();
            ClampViewport();
            // The edited row moves when a copy lands above it, and is gone after a clear: the editor follows it or closes.
            if (_editing != null && !PlaceEditor()) EndEdit(commit: false);
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (_editing != null) return;   // the edited row stays under its editor
            _wheelDelta += e.Delta;
            int steps = _wheelDelta / SystemInformation.MouseWheelScrollDelta;
            _wheelDelta %= SystemInformation.MouseWheelScrollDelta;
            int lines = SystemInformation.MouseWheelScrollLines;
            if (steps == 0 || lines == 0) return;
            _firstVisible -= steps * (lines < 0 ? PageSize : lines);
            _cursor = -1;
            ClampViewport();
            Invalidate();
        }

        /// <summary>The same viewport is used by painting, mouse input and accessibility.</summary>
        private List<ClipboardHistoryEntry> VisibleItems()
        {
            ClampViewport();
            var items = new List<ClipboardHistoryEntry>();
            IReadOnlyList<ClipboardHistoryEntry> entries = _service.Entries;
            int end = Math.Min(entries.Count, _firstVisible + RowsFrom(_firstVisible));
            for (int i = _firstVisible; i < end; i++) items.Add(entries[i]);
            return items;
        }

        private void OnFormClosing(object? sender, FormClosingEventArgs e) { if (CloseToHide.Intercept(e)) Hide(); }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WmActivate)
            {
                int state = (int)(m.WParam.ToInt64() & 0xffff);
                if (state != 0 && m.LParam != IntPtr.Zero)
                    _rememberPreviousWindow?.Invoke(m.LParam);
            }
            if (m.Msg == WmDpiChanged)
            {
                SetDpi((int)(m.WParam.ToInt64() & 0xffff));
                var suggested = (WindowInterop.RECT)Marshal.PtrToStructure(m.LParam, typeof(WindowInterop.RECT));
                Bounds = Rectangle.FromLTRB(suggested.Left, suggested.Top, suggested.Right, suggested.Bottom);
                m.Result = IntPtr.Zero;
                return;
            }
            // A click on the strip outside the editor saves the edit and does nothing else (S0089): it never
            // reaches MouseDown, so it neither restores, pins, deletes, drags nor hides.
            if (_editing != null && IsButtonDown(m.Msg))
            {
                EndEdit(commit: true);
                return;
            }
            if (m.Msg == WmNcHitTest)
            {
                base.WndProc(ref m);
                if ((int)m.Result != HtClient) return;
                int packed = m.LParam.ToInt32();
                Point point = PointToClient(new Point((short)(packed & 0xffff), (short)((packed >> 16) & 0xffff)));
                bool left = point.X <= ResizeGrip, right = point.X >= ClientSize.Width - ResizeGrip;
                bool top = point.Y <= ResizeGrip, bottom = point.Y >= ClientSize.Height - ResizeGrip;
                if (top && left) m.Result = (IntPtr)HtTopLeft;
                else if (top && right) m.Result = (IntPtr)HtTopRight;
                else if (bottom && left) m.Result = (IntPtr)HtBottomLeft;
                else if (bottom && right) m.Result = (IntPtr)HtBottomRight;
                else if (left) m.Result = (IntPtr)HtLeft;
                else if (right) m.Result = (IntPtr)HtRight;
                else if (top) m.Result = (IntPtr)HtTop;
                else if (bottom) m.Result = (IntPtr)HtBottom;
                return;
            }
            base.WndProc(ref m);
        }

        private void OnPaint(object? sender, PaintEventArgs e)
        {
            ThemePalette palette = Palette;
            // A layered (Opacity) owner-painted form can retain stale pixels in the newly exposed
            // area after a shrink followed by an expansion unless every pixel is repainted.
            e.Graphics.Clear(palette.SurfaceRaised);
            using var headerBrush = new SolidBrush(palette.SurfaceSunken);
            e.Graphics.FillRectangle(headerBrush, new Rectangle(0, 0, ClientSize.Width, HeaderHeight));
            EnsureFonts();
            Font title = _titleFont!;
            Font hotkeyFont = _hotkeyFont!;
            using var headerForeground = new SolidBrush(palette.Accent);
            using var hotkeyBrush = new SolidBrush(palette.TextMuted);
            // Read the language on every paint: the header follows a settings change with no restart.
            // One Entries read per paint: the list is cached by the service, but the local keeps this
            // paint consistent (the caption count and the cells can't disagree).
            IReadOnlyList<ClipboardHistoryEntry> entries = _service.Entries;
            string caption = Localization.Translate(_config.UiLanguage, "Clipboard") + " (" + entries.Count + ")";
            StringFormat captionFormat = CaptionFormat(_config.UiLanguage);
            // Keep the two actions before the caption: they remain reachable at every allowed width.
            // Vocabulary glyphs (ICON-SET), each centred in the zone the mouse hit test uses.
            HistoryStripGlyphs.DrawSearch(e.Graphics, SearchZone, palette, Scale(20));
            HistoryStripGlyphs.DrawClose(e.Graphics, HideZone, palette, Scale(20));
            float available = Math.Max(1, ClientSize.Width - HeaderTextLeft - HeaderTextRight);
            float hotkeyWidth = e.Graphics.MeasureString(_config.ClipboardHistoryHotkey, hotkeyFont).Width;
            float captionWidth = e.Graphics.MeasureString(caption, title, int.MaxValue, captionFormat).Width;
            bool showHotkey = captionWidth + hotkeyWidth + Scale(12) <= available;
            float captionBoxWidth = showHotkey ? available - hotkeyWidth - Scale(8) : available;
            float captionLeft = IsRtl ? HeaderTextRight + (showHotkey ? hotkeyWidth + Scale(8) : 0) : HeaderTextLeft;
            e.Graphics.DrawString(caption, title, headerForeground,
                new RectangleF(captionLeft, (HeaderHeight - title.GetHeight(e.Graphics)) / 2,
                    captionBoxWidth, title.GetHeight(e.Graphics)), captionFormat);
            if (showHotkey)
                e.Graphics.DrawString(_config.ClipboardHistoryHotkey, hotkeyFont, hotkeyBrush,
                    new RectangleF(IsRtl ? HeaderTextRight : ClientSize.Width - hotkeyWidth - HeaderTextRight,
                        (HeaderHeight - hotkeyFont.GetHeight(e.Graphics)) / 2,
                        hotkeyWidth, hotkeyFont.GetHeight(e.Graphics)), SingleLineFormat);
            if (BannerHeight > 0) DrawPausedBanner(e.Graphics, palette, hotkeyFont);
            var items = VisibleItems();
            for (int i = 0; i < items.Count; i++) DrawCell(e.Graphics, items[i], _firstVisible + i,
                CellBounds(_firstVisible + i), palette);
            DrawOverflowThumb(e.Graphics, palette, items.Count, entries.Count);
            // S0067 CU-2-16: the tray opens this strip while the module is off - the empty body names
            // the switch that starts the recording instead of showing an unexplained blank.
            // CYRFLP-0427: an empty strip that is recording says what fills it.
            // While paused the banner speaks: a copy made now would not appear.
            if (entries.Count == 0 && BannerHeight == 0)
            {
                string off = Localization.Translate(_config.UiLanguage, _config.EnableClipboardHistory
                    ? "Copy some text and it will appear here."
                    : "History is off - tick \"Clipboard history\" in the tray menu to start recording.");
                using var offBrush = new SolidBrush(palette.TextMuted);
                e.Graphics.DrawString(off, hotkeyFont, offBrush,
                    new RectangleF(Scale(8), BodyTop + Scale(8), ClientSize.Width - Scale(16), ViewportHeight - Scale(16)),
                    Localization.IsRightToLeft(_config.UiLanguage) ? BodyRtlFormat : BodyFormat);
            }
            if (_cursor >= _firstVisible && _cursor < _firstVisible + items.Count)
            {
                using var focusPen = new Pen(palette.TextPrimary, Scale(1)) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dot };
                Rectangle focus = CellBounds(_cursor);
                e.Graphics.DrawRectangle(focusPen, Scale(4), focus.Y + Scale(4), ClientSize.Width - Scale(9), focus.Height - Scale(9));
            }
        }

        private void DrawPausedBanner(Graphics g, ThemePalette palette, Font font)
        {
            var band = new Rectangle(0, HeaderHeight, ClientSize.Width, BannerHeight);
            using var fill = new SolidBrush(palette.SurfaceSunken);
            using var edge = new SolidBrush(palette.Accent);
            using var text = new SolidBrush(palette.TextPrimary);
            g.FillRectangle(fill, band);
            g.FillRectangle(edge, new Rectangle(0, band.Bottom - Scale(2), band.Width, Scale(2)));
            float height = font.GetHeight(g);
            g.DrawString(Localization.Translate(_config.UiLanguage, "Recording paused"), font, text,
                new RectangleF(Scale(8), band.Y + (band.Height - Scale(2) - height) / 2, band.Width - Scale(16), height),
                CaptionFormat(_config.UiLanguage));
        }

        /// <summary>A thin position mark at the right edge, only while entries lie outside the view (CYRFLP-0427).</summary>
        private void DrawOverflowThumb(Graphics g, ThemePalette palette, int shown, int count)
        {
            if (shown >= count || ViewportHeight <= 0) return;
            int height = Math.Min(ViewportHeight, Math.Max(Scale(24), ViewportHeight * shown / count));
            int top = BodyTop + (ViewportHeight - height) * _firstVisible / Math.Max(1, count - shown);
            using var thumb = new SolidBrush(palette.TextMuted);
            g.FillRectangle(thumb, new Rectangle(IsRtl ? Scale(1) : ClientSize.Width - Scale(4), top, Scale(3), height));
        }

        private void DrawCell(Graphics g, ClipboardHistoryEntry entry, int index, Rectangle r, ThemePalette palette)
        {
            Color bg = index % 2 == 0 ? palette.SurfaceRaised : palette.SurfaceAlternate;
            using var background = new SolidBrush(bg);
            g.FillRectangle(background, r);
            if (entry.IsCurrent)
            {
                using var currentPen = new Pen(palette.Accent, Scale(2));
                g.DrawRectangle(currentPen, r.X + Scale(1), r.Y + Scale(1), r.Width - Scale(3), r.Height - Scale(3));
            }
            // The cached preview, never the full text: this runs per visible cell on every copy and
            // every resize step, on the thread both low-level hooks share (S0005 CH-4).
            string normalized = entry.Preview;
            Font big = _bigFont!;
            Font small = _smallFont!;
            using var anchorBrush = new SolidBrush(palette.TextPrimary);
            using var restBrush = new SolidBrush(palette.TextMuted);
            using var timeBrush = new SolidBrush(palette.Info);
            int textLeft = IsRtl ? CellButtonWidth + Scale(6) : Scale(6);
            int textWidth = TextWidth(r.Width);
            float firstTop = r.Y + Scale(4);
            int firstCount = WordBreak(normalized, CountThatFits(g, normalized, big, textWidth));
            g.DrawString(normalized.Substring(0, firstCount).TrimEnd(), big, anchorBrush,
                new RectangleF(textLeft, firstTop, textWidth, big.GetHeight(g)), SingleLineFormat);
            float bodyTop = firstTop + big.GetHeight(g) + Scale(2);
            float footerTop = r.Bottom - Scale(4) - small.GetHeight(g);
            if (firstCount < normalized.Length)
                g.DrawString(normalized.Substring(firstCount).TrimStart(), small, restBrush,
                    new RectangleF(textLeft, bodyTop, textWidth, Math.Max(1, footerTop - Scale(4) - bodyTop)), BodyFormat);
            HistoryStripGlyphs.DrawPin(g, PinZone(r), entry.IsPinned, palette, Scale(20));
            HistoryStripGlyphs.DrawDelete(g, DeleteZone(r), palette, Scale(20));
            string time = entry.CreatedAt.ToLocalTime().ToString("MM-dd HH:mm");
            float timeWidth = g.MeasureString(time, small).Width;
            float timeBoxWidth = Math.Min(textWidth, timeWidth);
            float timeLeft = IsRtl ? textLeft + textWidth - timeBoxWidth : textLeft;
            g.DrawString(time, small, timeBrush,
                new RectangleF(timeLeft, footerTop, timeBoxWidth, small.GetHeight(g)), SingleLineFormat);
            float sourceWidth = textWidth - timeWidth - Scale(8);
            if (entry.SourceApp.Length > 0 && sourceWidth > Scale(20))
            {
                using var sourceBrush = new SolidBrush(palette.Success);
                float sourceLeft = IsRtl ? textLeft : textLeft + timeWidth + Scale(8);
                g.DrawString(entry.SourceApp, small, sourceBrush,
                    new RectangleF(sourceLeft, footerTop, sourceWidth, small.GetHeight(g)), IsRtl ? SingleLineFormat : SourceFormat);
            }
        }

        private void OnMouseDown(object? sender, MouseEventArgs e)
        {
            if (_cursor >= 0) { _cursor = -1; Invalidate(); }
            if (e.Y < BodyTop)
            {
                if (HideZone.Contains(e.Location)) Hide();
                else if (SearchZone.Contains(e.Location)) _openSearch();
                else { _dragging = true; _dragStart = e.Location; }
                return;
            }
            var items = VisibleItems();
            int index = 0;
            Rectangle cell = Rectangle.Empty;
            for (; index < items.Count; index++)
                if (e.Y < (cell = CellBounds(_firstVisible + index)).Bottom) break;
            if (index >= items.Count) return;
            ClipboardHistoryEntry item = items[index];
            if (!TextZone(cell).Contains(e.Location)) { if (e.Y < PinZone(cell).Bottom) _service.TogglePin(item); else _service.Delete(item); }
            else if (e.Button == MouseButtons.Right) BeginEdit(item);
            else if (e.Button == MouseButtons.Left) PickEntry(item, forceDirectPaste: (ModifierKeys & Keys.Shift) != 0);
        }

        /// <summary>The client-area button presses: WM_LBUTTONDOWN, WM_LBUTTONDBLCLK through WM_XBUTTONDBLCLK, ups excluded.</summary>
        private static bool IsButtonDown(int msg)
            => msg == 0x0201 || msg == 0x0203 || msg == 0x0204 || msg == 0x0206 || msg == 0x0207 || msg == 0x0209
               || msg == 0x020B || msg == 0x020D;

        private void OnMouseMove(object? sender, MouseEventArgs e)
        {
            if (!_dragging || e.Button != MouseButtons.Left) return;
            Location = new Point(Left + e.X - _dragStart.X, Top + e.Y - _dragStart.Y);
        }

        private void RestorePlacement()
        {
            Rectangle saved = new Rectangle(_config.ClipboardHistoryX, _config.ClipboardHistoryY, Width, Height);
            if (_config.ClipboardHistoryX != int.MinValue && _config.ClipboardHistoryY != int.MinValue)
            {
                // The saved size is in the pixels of the monitor it was saved on (CYRFLP-0527): re-derive it for this one.
                if (_config.ClipboardHistoryDpi > 0)
                    saved.Size = SizeAtDpi(_config.ClipboardHistoryWidth, _config.ClipboardHistoryHeight, _config.ClipboardHistoryDpi,
                        MarkerSize.MonitorDpi(MarkerSize.MonitorAt(saved.X, saved.Y)));
                Rectangle clamped = ScreenPlacement.Clamp(saved, Screen.AllScreens.Select(s => s.WorkingArea));
                Location = clamped.Location;
                Size = clamped.Size;
            }
            else
            {
                // Bottom-right corner, but never above the top of a screen too short for the margin (CYRFLP-0485).
                Rectangle area = Screen.PrimaryScreen.WorkingArea;
                Bounds = ScreenPlacement.Clamp(new Rectangle(area.Right - Width - 12, area.Bottom - Height - 12, Width, Height), new[] { area });
            }
        }
        private void SaveBounds() { _config.ClipboardHistoryX = Left; _config.ClipboardHistoryY = Top; _config.ClipboardHistoryWidth = Width; _config.ClipboardHistoryHeight = Height; _config.ClipboardHistoryDpi = _dpi; _config.Save(); }

        /// <summary>A size saved at <paramref name="savedDpi"/> in the pixels of <paramref name="dpi"/>; unchanged when the saved DPI is unknown.</summary>
        internal static Size SizeAtDpi(int width, int height, int savedDpi, int dpi)
            => savedDpi <= 0 || dpi <= 0 ? new Size(width, height)
                : new Size((int)Math.Round(width * (double)dpi / savedDpi), (int)Math.Round(height * (double)dpi / savedDpi));

        private int TextWidth(int cellWidth) => Math.Max(1, cellWidth - CellButtonWidth - Scale(12));

        /// <summary>
        /// Where the first line ends when <paramref name="fits"/> characters fit: after the last space or path/word
        /// separator, so a word is not cut in two; a single token wider than the line is still cut where it fits.
        /// </summary>
        internal static int WordBreak(string text, int fits)
        {
            if (fits >= text.Length || fits <= 0 || char.IsWhiteSpace(text[fits])) return fits;
            for (int i = fits; i > fits / 3; i--)
                if (char.IsWhiteSpace(text[i - 1]) || "\\/-_.,;:)".IndexOf(text[i - 1]) >= 0) return i;
            return char.IsHighSurrogate(text[fits - 1]) ? fits - 1 : fits;
        }

        private static int CountThatFits(Graphics g, string text, Font font, float width)
        {
            if (width <= 1 || text.Length == 0) return 0;
            int low = 0, high = text.Length;
            while (low < high)
            {
                int middle = (low + high + 1) / 2;
                if (g.MeasureString(text.Substring(0, middle), font).Width <= width) low = middle;
                else high = middle - 1;
            }
            return low;
        }

        // ---- accessibility (ICON-RENDER rule 8) ----------------------------------------------------------
        // The strip is one owner-drawn surface with no child controls, so a screen reader would find a
        // single unnamed window. It exposes what a click can do as children instead: search and close in
        // the header, then pin, delete and edit for every visible cell - each named by the record's name in
        // the UI language, the three that act on a row describing it by its preview; the edit's description
        // names its key (S0089). An open editor is the last child, with its own accessibility.

        private sealed class StripPart
        {
            public string Name = "";
            public string Description = "";
            public string Shortcut = "";
            public AccessibleRole Role = AccessibleRole.PushButton;
            public bool Checked;
            public Rectangle Client;
            public Action Invoke = () => { };
        }

        private List<StripPart> AccessibleParts()
        {
            string language = _config.UiLanguage;
            var parts = new List<StripPart>
            {
                new StripPart { Name = Localization.Translate(language, "Search history"), Client = SearchZone, Invoke = _openSearch },
                new StripPart { Name = Localization.Translate(language, "Close"), Client = HideZone, Invoke = Hide },
            };
            List<ClipboardHistoryEntry> items = VisibleItems();
            for (int i = 0; i < items.Count; i++)
            {
                ClipboardHistoryEntry item = items[i];
                Rectangle cell = CellBounds(_firstVisible + i);
                string preview = item.Preview.Length <= 80 ? item.Preview : item.Preview.Substring(0, 80);
                parts.Add(new StripPart
                {
                    Name = Localization.Translate(language, "Pin"), Description = preview, Role = AccessibleRole.CheckButton,
                    Checked = item.IsPinned, Client = PinZone(cell), Invoke = () => _service.TogglePin(item),
                });
                parts.Add(new StripPart
                {
                    Name = Localization.Translate(language, "Delete"), Description = preview,
                    Client = DeleteZone(cell), Invoke = () => _service.Delete(item),
                });
                parts.Add(new StripPart
                {
                    Name = Localization.Translate(language, "Edit"), Description = preview + " (F2)", Shortcut = "F2",
                    Client = TextZone(cell), Invoke = () => BeginEdit(item),
                });
            }
            return parts;
        }

        protected override AccessibleObject CreateAccessibilityInstance() => new StripAccessibleObject(this);

        private sealed class StripAccessibleObject : ControlAccessibleObject
        {
            private readonly ClipboardHistoryWindow _window;
            public StripAccessibleObject(ClipboardHistoryWindow window) : base(window) { _window = window; }
            public override int GetChildCount() => _window.AccessibleParts().Count + (_window._editing != null ? 1 : 0);
            public override AccessibleObject? GetChild(int index)
            {
                List<StripPart> parts = _window.AccessibleParts();
                if (index >= 0 && index < parts.Count) return new StripPartObject(this, _window, parts[index]);
                return index == parts.Count && _window._editing != null ? _window._editor?.AccessibilityObject : null;
            }
        }

        private sealed class StripPartObject : AccessibleObject
        {
            private readonly StripAccessibleObject _parent;
            private readonly ClipboardHistoryWindow _window;
            private readonly StripPart _part;
            public StripPartObject(StripAccessibleObject parent, ClipboardHistoryWindow window, StripPart part) { _parent = parent; _window = window; _part = part; }
            public override AccessibleObject Parent => _parent;
            public override string Name { get => _part.Name; set { } }
            public override string Description => _part.Description;
            public override string KeyboardShortcut => _part.Shortcut;
            public override AccessibleRole Role => _part.Role;
            public override AccessibleStates State => AccessibleStates.Focusable | (_part.Checked ? AccessibleStates.Checked : AccessibleStates.None);
            public override Rectangle Bounds => _window.RectangleToScreen(_part.Client);
            public override string DefaultAction => _part.Name;
            public override void DoDefaultAction() => _part.Invoke();
        }

        /// <summary>True when the UI language reads right-to-left; layout is mirrored manually instead of via WS_EX_LAYOUTRTL.</summary>
        private bool IsRtl => RightToLeft == RightToLeft.Yes;
        private Rectangle LayoutRect(Rectangle ltr)
            => IsRtl ? new Rectangle(ClientSize.Width - ltr.Right, ltr.Y, ltr.Width, ltr.Height) : ltr;

        /// <summary>The click zones, in client coordinates: what is painted and what answers a click is one rectangle.</summary>
        private Rectangle SearchZone => LayoutRect(new Rectangle(SearchButtonLeft, 0, HideButtonLeft - SearchButtonLeft, HeaderHeight));
        private Rectangle HideZone => LayoutRect(new Rectangle(HideButtonLeft, 0, HeaderTextLeft - HideButtonLeft, HeaderHeight));
        private Rectangle PinZone(Rectangle cell) => LayoutRect(new Rectangle(cell.Right - CellButtonWidth, cell.Y, CellButtonWidth, Math.Min(PinZoneHeight, cell.Height / 2)));
        private Rectangle DeleteZone(Rectangle cell) => LayoutRect(new Rectangle(cell.Right - CellButtonWidth, PinZone(cell).Bottom, CellButtonWidth, cell.Bottom - PinZone(cell).Bottom));
        /// <summary>The text body beside the button column: a right click there edits the entry.</summary>
        private Rectangle TextZone(Rectangle cell) => LayoutRect(new Rectangle(cell.X, cell.Y, cell.Width - CellButtonWidth, cell.Height));

        /// <summary>The four fonts the strip paints with, derived from the window's own <see cref="Control.Font"/>.</summary>
        private void EnsureFonts()
        {
            if (_titleFont != null) return;
            // Pixel units keep text and owner-drawn geometry on the same monitor DPI.
            float factor = (float)(_dpi / 72.0 * _profile.InterfaceScale * _profile.TextScale);
            _titleFont = new Font(Font.FontFamily, 8 * factor, FontStyle.Bold, GraphicsUnit.Pixel);
            _hotkeyFont = new Font(Font.FontFamily, 7.5f * factor, FontStyle.Regular, GraphicsUnit.Pixel);
            _bigFont = new Font(Font.FontFamily, 9 * factor, FontStyle.Bold, GraphicsUnit.Pixel);
            _smallFont = new Font(Font.FontFamily, 8 * factor, FontStyle.Regular, GraphicsUnit.Pixel);
        }

        private void DisposeFonts()
        {
            _titleFont?.Dispose();
            _hotkeyFont?.Dispose();
            _bigFont?.Dispose();
            _smallFont?.Dispose();
            _titleFont = _hotkeyFont = _bigFont = _smallFont = null;
            _singleLine.Clear();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { SetDpi((int)GetDpiForWindow(Handle)); }
            catch (EntryPointNotFoundException) { }
        }

        private void SetDpi(int dpi)
        {
            _dpi = dpi > 0 ? dpi : 96;
            ApplyGeometry();
        }

        /// <summary>
        /// The size profile changed: the strip's geometry and its four painting fonts are derived again, the
        /// window's own size is only ever grown to the new minimum.
        /// </summary>
        protected override void OnUiProfileApplied(UiMetrics metrics)
        {
            base.OnUiProfileApplied(metrics);
            _profile = metrics;
            ApplyGeometry();
        }

        private void ApplyGeometry()
        {
            EndEdit(commit: true);   // a DPI or size-profile change saves the edit; nothing reopens
            DisposeFonts();
            Rectangle area = Screen.FromRectangle(Bounds).WorkingArea;
            Size before = Size;
            MinimumSize = MinimumFor(area);
            // The profile arrives with the handle, after RestorePlacement: a strip it has just grown is
            // pulled back inside the work area, or its buttons stay past the screen edge (CYRFLP-0364).
            if (Size != before) Bounds = ScreenPlacement.Clamp(Bounds, new[] { area });
            ContextHelpUi.Refit(this);
            ClampViewport();
            Invalidate();
        }

        // The narrowest enlarged strip, in authored pixels that grow with the text: title, entry and date stay readable.
        private const int EnlargedMinWidth = 220;

        /// <summary>The narrowest width that shows the caption with a four-digit count whole (CYRFLP-0484).</summary>
        private int CaptionMinWidth()
        {
            EnsureFonts();
            if (_measure == null) { _measureSurface = new Bitmap(1, 1); _measure = Graphics.FromImage(_measureSurface); }
            string caption = Localization.Translate(_config.UiLanguage, "Clipboard") + " ("
                + Math.Max(9999, _service.Entries.Count) + ")";
            float width = _measure.MeasureString(caption, _titleFont!, int.MaxValue, CaptionFormat(_config.UiLanguage)).Width;
            return HeaderTextLeft + (int)Math.Ceiling(width) + HeaderTextRight;
        }

        /// <summary>Three rows and a width that holds the caption and, when enlarged, follows the text - never more than the work area.</summary>
        private Size MinimumFor(Rectangle area)
        {
            int width = _profile.InterfaceScale * _profile.TextScale > 1.0 ? ScaleText(EnlargedMinWidth) : Scale(160);
            return new Size(Math.Min(Math.Max(width, CaptionMinWidth()), area.Width), Math.Min(HeaderHeight + 3 * CellHeight, area.Height));
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            EndEdit(commit: true);
            DisposeFonts();   // rebuilt on the next paint, from the new family
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { CompanionSurfaceRegistry.UnregisterCompanion(this); _service.Changed -= OnHistoryChanged; DisposeFonts(); _uiFont?.Dispose(); _measure?.Dispose(); _measureSurface?.Dispose(); }
            base.Dispose(disposing);
        }

        /// <summary>
        /// The app's palette, as last put on this window. The strip used to read Windows' preference
        /// itself, with its own two-second cache - which is how one window of the app could be dark
        /// beside another that was still light. It now draws with whatever <see cref="ThemeManager"/>
        /// resolved, like every other window (ticket S0020).
        /// </summary>
        private ThemePalette Palette => ThemeApply.PaletteOf(this) ?? ThemePalette.Light;

        /// <summary>The whole strip is owner-drawn: a theme change is a repaint.</summary>
        protected override void OnThemeApplied(ThemePalette palette) => Invalidate();
    }
}
