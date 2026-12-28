using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using Sza.ClipboardGuard;

namespace CyrFlip
{
    /// <summary>
    /// The quick-notes window (spec §3.2): a narrow list on the left, the editor on the right, and
    /// a search box that is the real way back to an old fragment - most notes are saved with no
    /// name at all, so searching the body is not a convenience here, it is the index.
    ///
    /// <para>Three behaviours are decisions rather than implementation. <b>Nothing is ever modal.</b>
    /// There is no "save changes?" between the user and the code they were writing: Ctrl+S saves at
    /// once, and otherwise the note is written <see cref="QuickNotesService.DebounceMs"/> after the
    /// last keystroke and immediately when the note is switched or the window closes.
    /// <b>The editor never formats.</b> No Markdown, no syntax colouring, no smart quotes, no tab
    /// expansion - a monospace <see cref="TextBox"/> with <c>AcceptsTab</c>, because the whole point
    /// is that a fragment comes back out able to be pasted straight back in. <b>Closing hides.</b>
    /// CyrFlip is a tray app and this window is one of its surfaces, not its life.</para>
    ///
    /// <para><b>One honest limit of a Win32 edit control.</b> The body is stored byte for byte, and
    /// an untouched note is never rewritten - the editor's contents are compared against the text it
    /// was given, so a note that came in with bare LF line endings still has them after a restart.
    /// But an <b>edited</b> note comes back with whatever the edit control produced, which on
    /// Windows is CRLF. That is a property of the control, not a choice made here, and pretending
    /// otherwise by re-normalizing on save would only move the surprise somewhere less visible.</para>
    /// </summary>
    internal sealed class QuickNotesWindow : ThemedForm
    {
        private const int SearchDebounceMs = 150;
        private const int PreviewLength = 90;

        private readonly QuickNotesService _service;
        private readonly AppConfig _config;
        private readonly Action _showSettings;

        private readonly TextBox _search = new TextBox { Width = 200 };
        private readonly Label _count = new Label { AutoSize = true, ForeColor = ThemePalette.Light.TextMuted, Padding = new Padding(8, 6, 8, 0) };
        private readonly ListView _list = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
            MultiSelect = false, HideSelection = false, HeaderStyle = ColumnHeaderStyle.Nonclickable,
        };
        private readonly TextBox _title = new TextBox { Dock = DockStyle.Fill };
        private readonly QuickNotesTextEditor _textEditor = new QuickNotesTextEditor { Dock = DockStyle.Fill };
        private readonly QuickNotesTextBox _editor;
        private readonly ListView _items = new ListView
        {
            Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, LabelEdit = true,
            FullRowSelect = true, MultiSelect = false, HideSelection = false,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
        };
        private readonly Panel _itemsHost = new Panel { Dock = DockStyle.Fill, Visible = false };
        private readonly RadioButton _kindText = new RadioButton { AutoSize = true, Checked = true, Margin = new Padding(3, 4, 12, 3) };
        private readonly RadioButton _kindList = new RadioButton { AutoSize = true, Margin = new Padding(3, 4, 3, 3) };
        private readonly Label _dates = new Label { AutoSize = true, ForeColor = ThemePalette.Light.TextMuted, Padding = new Padding(3, 8, 12, 0) };
        private readonly Button _copy = new Button { AutoSize = true, Margin = new Padding(3, 4, 3, 4) };
        private readonly Button _keep = new Button { AutoSize = true, Margin = new Padding(3, 4, 3, 4) };
        private readonly Button _export = new Button { AutoSize = true, Margin = new Padding(3, 4, 3, 4) };
        private readonly Button _delete = new Button { AutoSize = true, Margin = new Padding(3, 4, 3, 4) };
        private readonly Button _newText = new Button { AutoSize = true, Margin = new Padding(3, 3, 3, 3) };
        private readonly Button _newList = new Button { AutoSize = true, Margin = new Padding(3, 3, 3, 3) };
        private readonly Button _settings = new Button { AutoSize = true, Margin = new Padding(3, 3, 3, 3) };
        // The exchange file (ticket S0023): one button, its two commands in a drop-down.
        private readonly Button _transfer = new Button { AutoSize = true, Margin = new Padding(3, 3, 3, 3) };
        private readonly ContextMenuStrip _transferMenu = new ContextMenuStrip();
        private readonly ToolStripMenuItem _transferExport = new ToolStripMenuItem();
        private readonly ToolStripMenuItem _transferImport = new ToolStripMenuItem();
        private readonly Button _addItem = new Button { AutoSize = true, Margin = new Padding(3, 3, 3, 3) };
        private readonly Button _removeItem = new Button { AutoSize = true, Margin = new Padding(3, 3, 3, 3) };
        private readonly Button _itemUp = new Button { AutoSize = true, Width = 34, Margin = new Padding(3, 3, 3, 3) };
        private readonly Button _itemDown = new Button { AutoSize = true, Width = 34, Margin = new Padding(3, 3, 3, 3) };
        private Bitmap? _upImage, _downImage;   // the move glyphs, redrawn when the theme changes
        // SplitterDistance is deliberately not set here. A SplitContainer that has not been laid out
        // yet is 150 px wide, and it silently clamps the value to what fits - so a distance set in
        // the initializer does not throw, it just quietly becomes something else. It is applied in
        // OnLoad instead, once the form has a real width.
        private readonly SplitContainer _split = new SplitContainer { Dock = DockStyle.Fill };
        private const int ListWidth = 480;
        private TableLayoutPanel? _toolbar;
        // The four panels MinimumSize is measured from - see ApplyMinimumSize.
        private FlowLayoutPanel? _topRow;
        private FlowLayoutPanel? _kindRow;
        private FlowLayoutPanel? _bottomRow;
        private TableLayoutPanel? _footer;
        private TableLayoutPanel? _rightPanel;
        private bool _screenTooSmall;
        // The size last asked for, in 96-DPI units, and what a DPI change made of it (CYRFLP-0524).
        private SizeF _dpiWanted;
        private Size _dpiApplied;
        private Button? _helpButton;
        // The list pane when a search has no hit, and the mark over an open note the search does not match.
        private readonly FlowLayoutPanel _emptySearch = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new Padding(12), Visible = false };
        private readonly Label _nothingFound = new Label { AutoSize = true, ForeColor = ThemePalette.Light.TextMuted, Margin = new Padding(3, 3, 3, 8), UseMnemonic = false };
        private readonly Button _clearSearch = new Button { AutoSize = true, UseMnemonic = false };
        private readonly Label _mismatch = new Label { AutoSize = true, ForeColor = ThemePalette.Light.Warning, Margin = new Padding(12, 5, 3, 3), Visible = false, UseMnemonic = false };
        // The list width the columns were last filled to: a column the user drags stays until the pane changes.
        private int _listFilled, _itemsFilled;
        private bool _filling;
        /// <summary>Rows of text the body keeps at the smallest size - a one-line editor is not a note.</summary>
        private const int MinEditorRows = 6;
        /// <summary>Rows of text the body gets in a window the user has never sized.</summary>
        private const int ComfortableEditorRows = 22;
        private readonly System.Windows.Forms.Timer _searchTimer = new System.Windows.Forms.Timer { Interval = SearchDebounceMs };

        private string _language;
        // Both are ours to free: a Form disposes neither the font it was handed nor the icon (only
        // the small copy it derives), and the monospace editor font is a second one again.
        private Font? _ownFont;
        private Font? _editorFont;
        private System.Drawing.Icon? _ownIcon;

        private QuickNote? _current;
        /// <summary>The editor's text as it was handed over - see the class remarks on line endings.</summary>
        private string _editorOriginal = "";
        private bool _loading;
        private bool _boundsRestored;
        // No stored position: the window is centred again once it has its shown size.
        private bool _centerOnScreen;
        // Writes AppConfig.QuickNotesSelected to the registry. A seam so the tests never touch HKCU.
        private readonly Action _persistSelection;
        // Export / import of the exchange file (S0023), run by the context. Null hides the button.
        private readonly Action<IWin32Window, bool>? _exchange;
        // What was asked of the window while the service was still replaying the journal - done
        // once the notes are there (ticket S0006, QN-2).
        private bool _pendingStartNew;
        private string? _pendingText;

        public QuickNotesWindow(QuickNotesService service, AppConfig config, Action showSettings,
            Action? persistSelection = null, Action<IWin32Window, bool>? exchange = null)
        {
            _service = service;
            _config = config;
            _showSettings = showSettings;
            _persistSelection = persistSelection ?? config.SaveQuickNotesSelected;
            _exchange = exchange;
            _transfer.Visible = exchange != null;
            _language = config.UiLanguage;
            _editor = _textEditor.TextBox;

            StartPosition = FormStartPosition.Manual;
            Size = new Size(config.QuickNotesWidth, config.QuickNotesHeight);
            ShowInTaskbar = true;
            KeyPreview = true;
            try { Icon = _ownIcon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            BuildLayout();
            ApplyLanguage(_language);   // also sets MinimumSize, and grows Size to it
            ApplyWordWrap(config.QuickNotesWordWrap);
            ApplyLineNumbers(config.QuickNotesLineNumbers);

            _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); RefreshList(); OpenFirstMatch(); };
            _search.TextChanged += (_, _) => { _searchTimer.Stop(); _searchTimer.Start(); };
            _clearSearch.Click += (_, _) => ClearSearch();
            _list.ClientSizeChanged += (_, _) => FillColumns();
            _items.ClientSizeChanged += (_, _) => FillColumns();
            _items.VisibleChanged += (_, _) => FillColumns();
            _newText.Click += (_, _) => NewNote(QuickNoteKind.Text);
            _newList.Click += (_, _) => NewNote(QuickNoteKind.Checklist);
            _settings.Click += (_, _) => _showSettings();
            _transferMenu.Items.Add(_transferExport);
            _transferMenu.Items.Add(_transferImport);
            _transfer.Click += (_, _) => _transferMenu.Show(_transfer, new Point(0, _transfer.Height));
            _transferExport.Click += (_, _) => BeginInvoke((Action)(() => _exchange?.Invoke(this, false)));
            _transferImport.Click += (_, _) => BeginInvoke((Action)(() => _exchange?.Invoke(this, true)));
            _list.SelectedIndexChanged += (_, _) => OnListSelectionChanged();
            _title.TextChanged += (_, _) => OnEdited(titleChanged: true);
            _editor.TextChanged += (_, _) => OnEdited(titleChanged: false);
            _kindText.CheckedChanged += (_, _) => OnKindChosen(QuickNoteKind.Text);
            _kindList.CheckedChanged += (_, _) => OnKindChosen(QuickNoteKind.Checklist);
            _items.ItemChecked += (_, _) => OnEdited(titleChanged: false);
            _items.AfterLabelEdit += OnItemRenamed;
            _addItem.Click += (_, _) => AddChecklistItem();
            _removeItem.Click += (_, _) => RemoveChecklistItem();
            _itemUp.Click += (_, _) => MoveChecklistItem(-1);
            _itemDown.Click += (_, _) => MoveChecklistItem(+1);
            _copy.Click += (_, _) => CopyCurrent();
            _keep.Click += (_, _) => CopyForKeep();
            _export.Click += (_, _) => ExportCurrent();
            _delete.Click += (_, _) => DeleteCurrent();
            // WINDOWS-UI section 11 item 1: every command carries the vocabulary's glyph before its
            // caption. "Transfer..." opens a short list (both directions of the exchange file), which is
            // what the drop-down glyph says.
            ButtonGlyphs.Attach(_transfer, AppGlyphs.Dropdown);
            ButtonGlyphs.Attach(_clearSearch, AppGlyphs.ClearInput);
            ButtonGlyphs.Attach(_newText, AppGlyphs.CreateNote);
            ButtonGlyphs.Attach(_newList, AppGlyphs.Checklist);
            ButtonGlyphs.Attach(_settings, AppGlyphs.Settings);
            ButtonGlyphs.Attach(_addItem, AppGlyphs.Add);
            ButtonGlyphs.Attach(_removeItem, AppGlyphs.Remove);
            ButtonGlyphs.Attach(_copy, AppGlyphs.Copy);
            ButtonGlyphs.Attach(_keep, AppGlyphs.Copy);
            ButtonGlyphs.Attach(_export, AppGlyphs.Export);
            ButtonGlyphs.Attach(_delete, AppGlyphs.Delete);
            _service.Changed += OnServiceChanged;
            _service.Cleared += OnServiceCleared;
            _service.Imported += OnServiceImported;
            _service.Loaded += OnServiceLoaded;
            _service.SaveFailed += OnSaveFailed;
            _service.SaveRecovered += OnSaveRecovered;
            _service.Saved += OnNoteSaved;

            KeyDown += OnKeyDown;
            ResizeEnd += (_, _) => SaveBounds();
            VisibleChanged += (_, _) => { if (!Visible) SaveBounds(); };
            FormClosing += (_, e) =>
            {
                if (e.CloseReason != CloseReason.UserClosing) return;
                e.Cancel = true;
                CommitCurrent();
                SaveBounds();
                Hide();
            };

            RefreshList();
            if (!_service.IsLoaded) ShowLoadingState(true);
            else if (!SelectRemembered()) NewNote(QuickNoteKind.Text);
        }

        /// <summary>
        /// The journal is still being replayed: the window is up (the chord and the tray entry work
        /// at once) but offers nothing to click until there is something to show.
        /// </summary>
        private void ShowLoadingState(bool loading)
        {
            _split.Enabled = !loading;
            _newText.Enabled = _newList.Enabled = _search.Enabled = !loading;
            if (loading) _count.Text = T("Loading notes..");
        }

        private void OnUi(Action action)
        {
            if (IsDisposed) return;
            if (!InvokeRequired) { action(); return; }
            if (IsHandleCreated) BeginInvoke(action);
        }

        private void OnServiceLoaded(object? sender, EventArgs e) => OnUi(() =>
        {
            ShowLoadingState(false);
            RefreshList();
            string? text = _pendingText;
            bool startNew = _pendingStartNew;
            _pendingText = null;
            _pendingStartNew = false;
            if (text != null) StartNoteWithText(text);
            else if (startNew) { NewNote(QuickNoteKind.Text); if (Visible) FocusBody(); }
            else if (_current == null && !SelectRemembered()) NewNote(QuickNoteKind.Text);
        });

        /// <summary>
        /// "Delete every quick note" ran. The note open here is one of the deleted ones, so it is
        /// dropped - not merely unlisted: a later commit of it would write it back (QN-1).
        /// </summary>
        private void OnServiceCleared(object? sender, EventArgs e) => OnUi(() =>
        {
            _pendingText = null;
            _pendingStartNew = false;
            ClearEditor();
            RememberSelection(null);
            RefreshList();
            RefreshDates();
            UpdateButtons();
        });

        /// <summary>
        /// An exchange file was imported (S0023). The import changes notes in place, so the one open
        /// here may now hold a newer text than its editor shows: it is loaded again from the object -
        /// the flow wrote the editor into it before the import, so nothing typed is lost.
        /// </summary>
        private void OnServiceImported(object? sender, EventArgs e) => OnUi(() =>
        {
            QuickNote? open = _current;
            // the exchange sync deleted the open note on the account's word (S0105): let it go, never write it back
            if (open != null && _service.IsDeleted(open.Id)) ClearEditor();
            else if (open != null && !_service.IsDraft(open)) LoadNote(open);
            RefreshList();
            RefreshDates();
            UpdateButtons();
        });

        // Both only repaint: RefreshDates itself shows the failure for as long as the service still
        // holds an unsaved write, so no later repaint can hide it (S0035 QN2-1).
        private void OnSaveFailed(object? sender, EventArgs e) => OnUi(RefreshDates);

        private void OnSaveRecovered(object? sender, EventArgs e) => OnUi(RefreshDates);

        private void OnNoteSaved(object? sender, EventArgs e) => OnUi(UpdateRowText);

        /// <summary>Let go of the open note and empty every editor.</summary>
        private void ClearEditor()
        {
            _current = null;
            _loading = true;
            _title.Text = ""; _editor.Text = ""; _editorOriginal = ""; _items.Items.Clear();
            _loading = false;
        }

        /// <summary>
        /// Persist which note is open whenever that changes (QN-9) - one registry value, and only
        /// when it actually differs. A draft is not remembered: it is nowhere to come back to.
        /// </summary>
        private void RememberSelection(QuickNote? note)
        {
            string id = note == null ? "" : note.Id.ToString("D");
            if (id == _config.QuickNotesSelected) return;
            _config.QuickNotesSelected = id;
            _persistSelection();
        }

        // ---- Layout ----

        private void BuildLayout()
        {
            var top = _topRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(8, 8, 8, 4) };
            top.Controls.Add(_newText);
            top.Controls.Add(_newList);
            top.Controls.Add(_search);
            top.Controls.Add(_count);
            top.Controls.Add(_transfer);
            top.Controls.Add(_settings);

            _list.Columns.Add("", 180);
            _list.Columns.Add("", 150);
            _list.Columns.Add("", 150);
            _list.ShowItemToolTips = true;
            _split.Panel1.Controls.Add(_list);
            _emptySearch.Controls.Add(_nothingFound);
            _emptySearch.Controls.Add(_clearSearch);
            _split.Panel1.Controls.Add(_emptySearch);

            var right = _rightPanel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(8, 6, 8, 6) };
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            right.Controls.Add(_title, 0, 0);
            var kindRow = _kindRow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Margin = new Padding(0, 4, 0, 4) };
            kindRow.Controls.Add(_kindText);
            kindRow.Controls.Add(_kindList);
            kindRow.Controls.Add(_mismatch);
            right.Controls.Add(kindRow, 0, 1);

            // Both editors live in the same cell; only one is ever visible. The checklist keeps its
            // buttons inside its own host so hiding the host takes them with it.
            var body = new Panel { Dock = DockStyle.Fill };
            _items.Columns.Add("", 460);
            var itemButtons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
            itemButtons.Controls.Add(_addItem);
            itemButtons.Controls.Add(_removeItem);
            itemButtons.Controls.Add(_itemUp);
            itemButtons.Controls.Add(_itemDown);
            _itemsHost.Controls.Add(_items);
            _itemsHost.Controls.Add(itemButtons);
            body.Controls.Add(_itemsHost);
            body.Controls.Add(_textEditor);
            right.Controls.Add(body, 0, 2);

            var footer = _footer = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 2, Margin = new Padding(0, 4, 0, 0) };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            footer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var bottom = _bottomRow = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false, FlowDirection = FlowDirection.LeftToRight, Margin = Padding.Empty };
            bottom.Controls.Add(_copy);
            bottom.Controls.Add(_keep);
            bottom.Controls.Add(_export);
            bottom.Controls.Add(_delete);
            footer.Controls.Add(bottom, 0, 0);
            _dates.Dock = DockStyle.Fill;
            _dates.Margin = new Padding(0);
            footer.Controls.Add(_dates, 1, 0);
            right.Controls.Add(footer, 0, 3);
            right.SizeChanged += (_, _) => FitFooter();

            _split.Panel2.Controls.Add(right);
            Controls.Add(_split);
            _toolbar = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            _toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            _toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.Dock = DockStyle.Fill;
            _toolbar.Controls.Add(top, 0, 0);
            Controls.Add(_toolbar);
        }

        /// <summary>
        /// The details sit beside the commands only while they fit there on one line; otherwise they take a
        /// full-width row below, never a narrow column (CYRFLP-0431). The command row wraps on its own when
        /// the buttons alone do not fit, so none is cut off at a large interface or text scale (CYRFLP-0366).
        /// </summary>
        private void FitFooter()
        {
            if (_footer == null || _bottomRow == null || _rightPanel == null) return;
            int available = _rightPanel.ClientSize.Width - _rightPanel.Padding.Horizontal - _footer.Margin.Horizontal;
            if (available <= 0) return;
            int commands = 0;
            foreach (Control button in _bottomRow.Controls)
                commands += button.GetPreferredSize(Size.Empty).Width + button.Margin.Horizontal;
            bool wrap = commands > available;
            bool below = wrap || commands + TextRenderer.MeasureText(_dates.Text, _dates.Font).Width + _dates.Padding.Horizontal > available;
            Size limit = wrap ? new Size(available, 0) : Size.Empty;
            // Called on every edit: nothing to lay out while the arrangement stays the same.
            if (_bottomRow.WrapContents == wrap && _bottomRow.MaximumSize == limit
                && _footer.GetCellPosition(_dates).Row == (below ? 1 : 0)) return;

            _footer.SuspendLayout();
            _bottomRow.WrapContents = wrap;
            _bottomRow.MaximumSize = limit;
            _footer.SetColumnSpan(_bottomRow, below ? 2 : 1);
            _footer.SetColumnSpan(_dates, below ? 2 : 1);
            _footer.SetCellPosition(_dates, below ? new TableLayoutPanelCellPosition(0, 1) : new TableLayoutPanelCellPosition(1, 0));
            _footer.ResumeLayout(true);
            FitScroll();
        }

        /// <summary>
        /// On a screen smaller than the measured floor the window is capped by the work area, so the note's
        /// side scrolls down to the commands instead of cutting them off (CYRFLP-0485).
        /// </summary>
        private void FitScroll()
        {
            if (_footer == null || _kindRow == null || _rightPanel == null) return;
            int height = 0;
            if (_screenTooSmall)
                height = _title.PreferredSize.Height + _kindRow.PreferredSize.Height + Font.Height * MinEditorRows
                    + _footer.GetPreferredSize(new Size(_rightPanel.ClientSize.Width, 0)).Height + _footer.Margin.Vertical
                    + _rightPanel.Padding.Vertical;
            var wanted = new Size(0, height);
            if (_rightPanel.AutoScroll == _screenTooSmall && _rightPanel.AutoScrollMinSize == wanted) return;
            _rightPanel.AutoScroll = _screenTooSmall;
            _rightPanel.AutoScrollMinSize = wanted;
        }

        /// <summary>The list is widened to show its column headers whole, up to half of the window.</summary>
        private void FitListWidth()
        {
            if (!IsHandleCreated) return;
            // The first column counts at its floor: its filled width follows the pane, never the other way.
            int columns = NoteColumnFloor() + _list.Columns.Cast<ColumnHeader>().Skip(1).Sum(c => c.Width)
                + SystemInformation.VerticalScrollBarWidth + 4;
            int wanted = Math.Max(ListWidth, Math.Min(columns, _split.Width / 2));
            try
            {
                _split.SplitterDistance = Math.Max(_split.Panel1MinSize,
                    Math.Min(wanted, _split.Width - _split.Panel2MinSize - _split.SplitterWidth));
            }
            catch { /* a window too narrow for either minimum keeps whatever WinForms chose */ }
            _listFilled = 0;   // the floors may have changed with the language: fill again
            FillColumns();
        }

        private int NoteColumnFloor()
            => Math.Max(180, TextRenderer.MeasureText(_list.Columns[0].Text, _list.Font).Width + 20);

        /// <summary>The "Note" and "Item" columns take what their pane leaves (CYRFLP-0431).</summary>
        private void FillColumns()
        {
            if (_filling || _list.Columns.Count < 3 || _items.Columns.Count < 1) return;
            _filling = true;
            try
            {
                int width = _list.ClientSize.Width;
                if (_list.IsHandleCreated && width != _listFilled)
                {
                    _listFilled = width;
                    _list.Columns[0].Width = Math.Max(NoteColumnFloor(), width - _list.Columns[1].Width - _list.Columns[2].Width);
                }
                width = _items.ClientSize.Width;
                if (_items.IsHandleCreated && width != _itemsFilled)
                {
                    _itemsFilled = width;
                    _items.Columns[0].Width = Math.Max(180, width - 4);
                }
            }
            finally { _filling = false; }
        }

        /// <summary>The help button is as tall as the commands of its row (the touch profile keeps its target).</summary>
        internal int HelpButtonEdge
        {
            get
            {
                UiMetrics metrics = UiMetrics.For(this);
                int edge = Math.Max(_settings.Height, _settings.PreferredSize.Height);
                if (metrics.Touch) edge = Math.Max(edge, (int)Math.Round(metrics.Target * ControlDpi.Authored(this) / 96.0));
                return edge;
            }
        }

        internal void AttachHelpButton(Button button)
        {
            _helpButton = button;
            button.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _toolbar!.Controls.Add(button, 1, 0);
            _settings.SizeChanged += (_, _) => FitHelpButton();
            FitHelpButton();
            ApplyMinimumSize();
        }

        private void FitHelpButton()
        {
            if (_helpButton == null || _topRow == null) return;
            int edge = HelpButtonEdge;
            _helpButton.Size = new Size(edge, edge);
            // Same top line as the row's buttons.
            _helpButton.Margin = new Padding(3, _topRow.Margin.Top + _topRow.Padding.Top + _settings.Margin.Top, 8, _settings.Margin.Bottom);
        }

        /// <summary>The narrowest the command row can get: its widest button on a line of its own.</summary>
        private int WidestCommand()
        {
            int widest = 0;
            foreach (Control button in _bottomRow!.Controls)
                widest = Math.Max(widest, button.GetPreferredSize(Size.Empty).Width + button.Margin.Horizontal);
            return widest + _bottomRow.Padding.Horizontal;
        }

        /// <summary>The command row's height once its buttons are wrapped into <paramref name="width"/>.</summary>
        private int CommandRowHeight(int width)
        {
            int height = 0, line = 0, used = 0;
            foreach (Control button in _bottomRow!.Controls)
            {
                Size size = button.GetPreferredSize(Size.Empty);
                int step = size.Width + button.Margin.Horizontal;
                if (used > 0 && used + step > width) { height += line; line = used = 0; }
                used += step;
                line = Math.Max(line, size.Height + button.Margin.Vertical);
            }
            return height + line + _bottomRow.Padding.Vertical;
        }

        /// <summary>
        /// The smallest size at which every caption is still drawn in full - <b>measured, never a pair
        /// of constants</b>. The buttons and the two kind captions are translated into
        /// 13 languages and drawn at whatever the display's scaling makes of the UI font, so the
        /// hard-coded 640x420 that used to stand here clipped the bottom row in most of them. A window
        /// never sized before opens at this width but taller (<see cref="ComfortableEditorRows"/>):
        /// the floor leaves a snippet three lines and a checklist one item (CYRFLP-0429). A size
        /// larger than the monitor would be a window the user cannot place, so the working area caps
        /// both.
        /// </summary>
        private void ApplyMinimumSize()
        {
            if (_topRow == null || _kindRow == null || _bottomRow == null || _rightPanel == null) return;

            int detailsWidth = Font.Height * 16;
            // The command row is measured from its buttons, not from the panel: PreferredSize follows whether
            // FitFooter has it wrapped right now, and the floor then grew after every DPI change (CYRFLP-0544).
            int footerWidth = WidestCommand();
            int rightWidth = footerWidth + detailsWidth + _rightPanel.Padding.Horizontal;
            int clientWidth = Math.Max(
                _topRow.PreferredSize.Width + (_toolbar?.GetControlFromPosition(1, 0)?.Width ?? 0),
                ListWidth + _split.SplitterWidth + rightWidth);

            int clientHeight = _topRow.PreferredSize.Height
                + _title.PreferredSize.Height + _kindRow.PreferredSize.Height
                + Math.Max(CommandRowHeight(footerWidth + detailsWidth), _dates.GetPreferredSize(new Size(detailsWidth, 0)).Height) + _rightPanel.Padding.Vertical
                + Font.Height * MinEditorRows;

            Size frame = Size - ClientSize;   // border + caption, whatever the theme makes of them
            Rectangle area = (Screen.FromControl(this) ?? Screen.PrimaryScreen).WorkingArea;
            var min = new Size(
                Math.Min(clientWidth + frame.Width, area.Width),
                Math.Min(clientHeight + frame.Height, area.Height));

            MinimumSize = min;
            _screenTooSmall = clientWidth + frame.Width > area.Width || clientHeight + frame.Height > area.Height;
            FitScroll();
            // A window the user has never sized opens at the comfortable height; one they have is only
            // grown to the minimum, so a size they chose is never taken away from them.
            if (_config.QuickNotesWidth <= 0 || _config.QuickNotesHeight <= 0)
                Size = new Size(min.Width,
                    Math.Min(min.Height + Font.Height * (ComfortableEditorRows - MinEditorRows), area.Height));
            else if (Width < min.Width || Height < min.Height)
                Size = new Size(Math.Max(Width, min.Width), Math.Max(Height, min.Height));
        }

        protected override void OnDpiChanging(int oldDpi, int newDpi)
        {
            base.OnDpiChanging(oldDpi, newDpi);
            if (WindowState != FormWindowState.Normal) return;
            // A size the floor or the screen forced on the last move is not the user's: keep what was asked for.
            if (Size != _dpiApplied) _dpiWanted = new SizeF(Width * 96f / oldDpi, Height * 96f / oldDpi);
            MinimumSize = Size.Empty;   // pixels of the old monitor
        }

        protected override void OnDpiChanged(int oldDpi, int newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            ApplyMinimumSize();   // the new frame and the new working area
            if (WindowState == FormWindowState.Normal && !_dpiWanted.IsEmpty)
            {
                Rectangle area = Screen.FromControl(this).WorkingArea;
                Size = new Size(
                    Math.Max(MinimumSize.Width, Math.Min(area.Width, (int)Math.Round(_dpiWanted.Width * newDpi / 96f))),
                    Math.Max(MinimumSize.Height, Math.Min(area.Height, (int)Math.Round(_dpiWanted.Height * newDpi / 96f))));
                _dpiApplied = Size;
            }
            // The splitter scaled with the old width; a wide list pane would squeeze the note out.
            SizeDateColumns();
            FitListWidth();
            FitFooter();
            FitScroll();
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            // The frame is only exactly known once there is a handle, so the measurement is repeated.
            ApplyMinimumSize();
            // Now the containers have a width and the controls their final font (CYRFLP-0366).
            SizeDateColumns();
            FitListWidth();
            FitFooter();
            // The position was chosen for the size before Show; the measurement above may have grown it (CYRFLP-0483).
            FitToScreen();
        }

        /// <summary>
        /// Put the window, at the size it has now, inside a working area: centred when it has no stored
        /// position, else moved (and shrunk) no further than needed. A window the app never placed is left alone.
        /// </summary>
        private void FitToScreen()
        {
            if (!_boundsRestored || WindowState != FormWindowState.Normal) return;
            Bounds = _centerOnScreen
                ? ScreenPlacement.CenterIn(Size, Screen.PrimaryScreen.WorkingArea)
                : ScreenPlacement.Clamp(Bounds, Screen.AllScreens.Select(s => s.WorkingArea));
            _centerOnScreen = false;
        }

        // ---- Language and appearance ----

        public void ApplyLanguage(string language)
        {
            HelpLanguage = language;
            _language = language;
            Text = T("Quick notes") + " (" + _config.QuickNotesHotkey + ")";
            RightToLeft = Localization.IsRightToLeft(language) ? RightToLeft.Yes : RightToLeft.No;
            RightToLeftLayout = RightToLeft == RightToLeft.Yes;
            _transferMenu.RightToLeft = RightToLeft;
            // Not "null means leave it alone": switching from Hindi back to English has to switch the
            // family back too, or Nirmala UI stayed for good (ticket S0006, QN-10) - the same rule as
            // TranslationResultWindow and SettingsForm.
            string family = Localization.FontFamily(language) ?? SystemFonts.MessageBoxFont.FontFamily.Name;
            if (Font.FontFamily.Name != family)
            {
                Font? previous = _ownFont;
                // The size profile is composed on the new family at once (UI-SIZING section 2 rule 3).
                try { _ownFont = new Font(family, SystemFonts.MessageBoxFont.SizeInPoints); SetBaseFont(_ownFont); previous?.Dispose(); } catch { }
            }
            _transferMenu.Font = Font;   // the old family's font was just released
            if (_editorFont == null) ApplyEditorFont(UiMetrics.For(this));
            _textEditor.ApplyLanguage(language);

            _newText.Text = T("Note");
            _newList.Text = T("Checklist");
            _settings.Text = T("Settings");
            _transfer.Text = T("Transfer...");
            _nothingFound.Text = T("Nothing found.");
            _clearSearch.Text = T("Clear search");
            _mismatch.Text = T("The open note does not match the search.");
            _transferExport.Text = T("Export...");
            _transferImport.Text = T("Import...");
            _search.AccessibleName = T("Search");
            _search.PlaceholderTextSafe(T("Search"));
            _title.PlaceholderTextSafe(T("Name (optional)"));
            _title.AccessibleName = T("Name (optional)");
            _editor.AccessibleName = T("Text");
            _kindText.Text = T("Text");
            _kindList.Text = T("Checklist");
            _addItem.Text = T("Add item");
            _removeItem.Text = T("Remove item");
            _itemUp.AccessibleName = T("Move up");
            _itemDown.AccessibleName = T("Move down");
            ApplyMoveGlyphs();
            _copy.Text = T("Copy");
            _keep.Text = T("Copy for Google Keep");
            _export.Text = T("Export... (short form)");
            _delete.Text = T("Delete");
            _list.Columns[0].Text = T("Note");
            _list.Columns[1].Text = T("Created");
            _list.Columns[2].Text = T("Changed");
            SizeDateColumns();
            _items.Columns[0].Text = T("Item");
            RefreshList();
            RefreshDates();
            // Every caption above just changed length, so the floor has to be measured again.
            FitHelpButton();
            ApplyMinimumSize();
            FitListWidth();
            FitFooter();
            // Longer captions of a new language may have widened an open window.
            if (Visible) FitToScreen();
        }

        public void ApplyWordWrap(bool wrap)
        {
            _textEditor.ApplyWordWrap(wrap);
        }

        public void ApplyLineNumbers(bool show)
        {
            _textEditor.ApplyLineNumbers(show);
        }

        private string T(string en) => Localization.Translate(_language, en);

        // ---- Showing ----

        /// <summary>
        /// Bring the window up. <paramref name="startNew"/> is the hotkey's path: a fresh note with
        /// the caret already in the body, so the chord is one gesture and not an invitation to click
        /// something first (spec §3.1).
        /// </summary>
        public void ShowNotes(bool startNew)
        {
            RestoreSavedBounds();
            if (!Visible) Show();
            WindowState = FormWindowState.Normal;
            ForegroundActivator.Activate(this);
            if (!_service.IsLoaded)
            {
                // The chord's fresh note waits for the notes to arrive (OnServiceLoaded).
                _pendingStartNew |= startNew;
                return;
            }
            if (startNew) NewNote(QuickNoteKind.Text);
            else if (_current == null && !SelectRemembered()) NewNote(QuickNoteKind.Text);
            FocusBody();
        }

        /// <summary>The context menu's path: a new note that already holds the user's selection.</summary>
        public void ShowWithText(string text)
        {
            RestoreSavedBounds();
            if (!Visible) Show();
            WindowState = FormWindowState.Normal;
            ForegroundActivator.Activate(this);
            if (!_service.IsLoaded)
            {
                _pendingText = text;
                return;
            }
            StartNoteWithText(text);
        }

        private void StartNoteWithText(string text)
        {
            NewNote(QuickNoteKind.Text);
            if (QuickNote.ExceedsLimit(text))
            {
                ConfirmDialog.Show(this, _language,
                    Localization.Format(T, "The fragment is larger than {0} KB and does not fit in a note.", QuickNote.MaxBytes / 1024),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            _loading = true;
            _editor.Text = ForDisplay(text);
            _editorOriginal = _editor.Text;
            _loading = false;
            if (_current != null)
            {
                // The captured text, not the editor's - the display copy has had its line endings
                // normalized for the edit control, and the point of this path is the exact bytes.
                // Touched rather than routed through OnEdited: that one compares the editor against
                // what it was handed, sees no change, and would leave the draft unsaved.
                _current.RawText = text;
                _service.Touch(_current);
                UpdateButtons();
            }
            FocusBody();
        }

        private void FocusBody()
        {
            if (_current != null && _current.Kind == QuickNoteKind.Checklist) { _items.Focus(); return; }
            _editor.Focus();
            _editor.SelectionStart = _editor.TextLength;
        }

        private void RestoreSavedBounds()
        {
            if (_boundsRestored) return;
            _boundsRestored = true;
            var saved = new Rectangle(_config.QuickNotesX, _config.QuickNotesY, Width, Height);
            if (_config.QuickNotesX != int.MinValue && _config.QuickNotesY != int.MinValue)
            {
                Rectangle clamped = ScreenPlacement.Clamp(saved, Screen.AllScreens.Select(s => s.WorkingArea));
                Location = clamped.Location;
                Size = clamped.Size;
                return;
            }
            _centerOnScreen = true;
            Location = ScreenPlacement.CenterIn(Size, Screen.PrimaryScreen.WorkingArea).Location;
        }

        private void SaveBounds()
        {
            if (WindowState != FormWindowState.Normal) return;
            _config.QuickNotesX = Left; _config.QuickNotesY = Top;
            _config.QuickNotesWidth = Width; _config.QuickNotesHeight = Height;
            // QuickNotesSelected is kept current by RememberSelection; it is written along with the
            // geometry below, but never set from here - a draft would have put its id there.
            // Only these five values, not the whole config: this fires on every drag, and a full
            // Save() there would serialize both profile tables forty times across one move.
            _config.SaveQuickNotesWindow();
        }

        // ---- The list ----

        private void OnServiceChanged(object? sender, EventArgs e)
        {
            if (IsDisposed || !IsHandleCreated) return;
            BeginInvoke((Action)RefreshList);
        }

        private void RefreshList()
        {
            if (IsDisposed) return;
            List<QuickNote> found = _service.Search(_search.Text);
            bool loading = _loading;
            _loading = true;
            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (QuickNote note in found)
            {
                var row = new ListViewItem(RowText(note)) { Tag = note };
                row.SubItems.Add(FormatNoteTime(note.CreatedAtUtc));
                row.SubItems.Add(FormatNoteTime(note.UpdatedAtUtc));
                row.ToolTipText = Localization.Format(T, "Created {0}, changed {1}",
                    FormatNoteTime(note.CreatedAtUtc), FormatNoteTime(note.UpdatedAtUtc));
                if (ReferenceEquals(note, _current)) row.Selected = true;
                _list.Items.Add(row);
            }
            _list.EndUpdate();
            _loading = loading;
            _count.Text = !_service.IsLoaded ? T("Loading notes..")
                : _search.Text.Trim().Length == 0
                ? Localization.Format(T, "Notes: {0}", found.Count)
                : Localization.Format(T, "Found: {0}", found.Count);
            bool nothing = _service.IsLoaded && found.Count == 0 && _search.Text.Trim().Length > 0;
            _emptySearch.Visible = nothing;
            _list.Visible = !nothing;
            FillColumns();   // a scroll bar may have come or gone
            RefreshDates();
        }

        /// <summary>A new query opens the first note it finds when the open one is not among them.</summary>
        private void OpenFirstMatch()
        {
            string query = _search.Text.Trim();
            if (!_service.IsLoaded || query.Length == 0 || (_current != null && _current.Matches(query))) return;
            List<QuickNote> found = _service.Search(query);
            if (found.Count == 0) return;
            CommitCurrent();
            // The commit may have rebuilt the list (a draft earned its row).
            LoadNote(found[0]);
            SelectRow(found[0]);
        }

        private void ClearSearch()
        {
            _searchTimer.Stop();
            _search.Text = "";
            _searchTimer.Stop();
            RefreshList();
            _search.Focus();
        }

        private void RefreshMismatch()
        {
            string query = _search.Text.Trim();
            _mismatch.Visible = query.Length > 0 && _current != null && !_current.IsEmpty && !_current.Matches(query);
        }

        /// <summary>
        /// The derived caption: the name, else the first non-empty line. Built here and never stored
        /// (spec §3.3) - which is the whole reason changing that first line later is harmless.
        /// </summary>
        private string RowText(QuickNote note)
        {
            string preview = note.Preview(PreviewLength);
            // A checklist is named in words, not by a typed private picture (CYRFLP-0060 I-M7).
            string mark = note.Kind == QuickNoteKind.Checklist ? T("Checklist") + ": " : "";
            return preview.Length > 0 ? mark + preview : mark + T("(empty)");
        }

        private void OnListSelectionChanged()
        {
            if (_loading) return;
            if (_list.SelectedItems.Count != 1) return;
            if (_list.SelectedItems[0].Tag is not QuickNote note) return;
            if (ReferenceEquals(note, _current)) return;
            CommitCurrent();   // switching notes writes immediately, never asks
            LoadNote(note);
        }

        internal void ApplyImportedSelection()
        {
            if (IsDisposed || !_service.IsLoaded) return;
            CommitCurrent();
            SelectRemembered();
        }

        private bool SelectRemembered()
        {
            if (!Guid.TryParse(_config.QuickNotesSelected, out Guid id)) return false;
            QuickNote? note = _service.Find(id);
            if (note == null) return false;
            LoadNote(note);
            SelectRow(note);
            return true;
        }

        private void SelectRow(QuickNote note)
        {
            bool loading = _loading;
            _loading = true;
            foreach (ListViewItem row in _list.Items)
                row.Selected = ReferenceEquals(row.Tag, note);
            _loading = loading;
        }

        // ---- Editing ----

        private void NewNote(QuickNoteKind kind)
        {
            CommitCurrent();
            QuickNote note = _service.CreateDraft(kind);
            LoadNote(note);
            // A draft is in no list yet, so nothing is selected until it earns a row.
            bool loading = _loading;
            _loading = true;
            foreach (ListViewItem row in _list.Items) row.Selected = false;
            _loading = loading;
            if (kind == QuickNoteKind.Text) { _editor.Focus(); } else { _items.Focus(); }
        }

        private void LoadNote(QuickNote note)
        {
            _loading = true;
            _current = note;
            _title.Text = note.Title ?? "";
            _kindText.Checked = note.Kind == QuickNoteKind.Text;
            _kindList.Checked = note.Kind == QuickNoteKind.Checklist;
            _editor.Text = ForDisplay(note.RawText);
            _editorOriginal = _editor.Text;
            ReloadItems();
            ShowEditorFor(note.Kind);
            _loading = false;
            RefreshDates();
            UpdateButtons();
            if (!_service.IsDraft(note)) RememberSelection(note);
        }

        private void ShowEditorFor(QuickNoteKind kind)
        {
            bool checklist = kind == QuickNoteKind.Checklist;
            _itemsHost.Visible = checklist;
            _textEditor.Visible = !checklist;
            FillColumns();
        }

        private void ReloadItems()
        {
            _items.BeginUpdate();
            _items.Items.Clear();
            if (_current != null)
                foreach (QuickNoteItem item in _current.Items)
                    _items.Items.Add(new ListViewItem(item.Text) { Checked = item.IsChecked, Tag = item });
            _items.EndUpdate();
        }

        /// <summary>
        /// A Win32 edit control does not render a bare LF as a line break, so the body is shown with
        /// CRLF. Nothing is written back unless the user actually edits (see the class remarks), so
        /// this is a display step and not a normalization of the stored text.
        /// </summary>
        private static string ForDisplay(string raw)
            => raw.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");

        private void OnEdited(bool titleChanged)
        {
            if (_loading || _current == null) return;
            if (titleChanged) _current.Title = QuickNote.NormalizeTitle(_title.Text);
            else if (_current.Kind == QuickNoteKind.Text)
            {
                if (_editor.Text == _editorOriginal) return;   // untouched: keep the exact bytes
                if (QuickNote.ExceedsLimit(_editor.Text))
                {
                    ConfirmDialog.Show(this, _language,
                        Localization.Format(T, "The fragment is larger than {0} KB and does not fit in a note.", QuickNote.MaxBytes / 1024),
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    _loading = true;
                    _editor.Text = _editorOriginal;
                    _loading = false;
                    return;
                }
                _current.RawText = _editor.Text;
                _editorOriginal = _editor.Text;
            }
            else
            {
                ReadItemsFromView();
            }

            _service.Touch(_current);
            UpdateRowText();
            UpdateButtons();
        }

        private void ReadItemsFromView()
        {
            if (_current == null) return;
            var items = new List<QuickNoteItem>(_items.Items.Count);
            foreach (ListViewItem row in _items.Items)
            {
                var item = row.Tag as QuickNoteItem ?? new QuickNoteItem();
                item.Text = row.Text;
                item.IsChecked = row.Checked;
                item.Position = items.Count;
                row.Tag = item;
                items.Add(item);
            }
            _current.Items = items;
        }

        private void OnItemRenamed(object? sender, LabelEditEventArgs e)
        {
            if (e.Label == null) return;
            // The size cap holds for a checklist too (QN-6): the items joined as lines are measured
            // exactly as a text body would be. Renaming an item is the only way a checklist grows -
            // an added item is empty, and a text converted into one was already under the cap.
            var lines = new List<string>(_items.Items.Count);
            foreach (ListViewItem row in _items.Items) lines.Add(row.Index == e.Item ? e.Label : row.Text);
            if (QuickNote.ExceedsLimit(string.Join("\n", lines)))
            {
                e.CancelEdit = true;
                ConfirmDialog.Show(this, _language,
                    Localization.Format(T, "The fragment is larger than {0} KB and does not fit in a note.", QuickNote.MaxBytes / 1024),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            // The label is not on the item yet inside AfterLabelEdit, so the read has to wait a turn.
            BeginInvoke((Action)(() => OnEdited(titleChanged: false)));
        }

        private void UpdateRowText()
        {
            if (_current == null) return;
            foreach (ListViewItem row in _list.Items)
                if (ReferenceEquals(row.Tag, _current))
                {
                    row.Text = RowText(_current);
                    row.SubItems[1].Text = FormatNoteTime(_current.CreatedAtUtc);
                    row.SubItems[2].Text = FormatNoteTime(_current.UpdatedAtUtc);
                    row.ToolTipText = Localization.Format(T, "Created {0}, changed {1}", row.SubItems[1].Text, row.SubItems[2].Text);
                    break;
                }
            RefreshDates();
        }

        private void OnKindChosen(QuickNoteKind kind)
        {
            if (_loading || _current == null) return;
            if (!(kind == QuickNoteKind.Text ? _kindText.Checked : _kindList.Checked)) return;
            if (_current.Kind == kind) return;

            if (_current.LosesDataConvertingTo(kind)
                && ConfirmDialog.Show(this, _language,
                    kind == QuickNoteKind.Text
                        ? T("The tick marks cannot survive the switch to text. Continue?")
                        : T("List items hold no line endings: the text will come back with plain newlines. Continue?"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, danger: true) != DialogResult.Yes)
            {
                _loading = true;
                _kindText.Checked = _current.Kind == QuickNoteKind.Text;
                _kindList.Checked = _current.Kind == QuickNoteKind.Checklist;
                _loading = false;
                return;
            }

            if (_current.Kind == QuickNoteKind.Text) _current.RawText = _editor.Text;
            else ReadItemsFromView();
            _current.ConvertTo(kind);

            _loading = true;
            _editor.Text = ForDisplay(_current.RawText);
            _editorOriginal = _editor.Text;
            ReloadItems();
            ShowEditorFor(kind);
            _loading = false;

            _service.Touch(_current);
            UpdateRowText();
        }

        private void AddChecklistItem()
        {
            if (_current == null || _current.Kind != QuickNoteKind.Checklist) return;
            var row = new ListViewItem("") { Tag = new QuickNoteItem() };
            _items.Items.Add(row);
            FillColumns();
            OnEdited(titleChanged: false);
            row.BeginEdit();
        }

        private void RemoveChecklistItem()
        {
            if (_items.SelectedItems.Count != 1) return;
            _items.Items.Remove(_items.SelectedItems[0]);
            FillColumns();
            OnEdited(titleChanged: false);
        }

        private void MoveChecklistItem(int delta)
        {
            if (_items.SelectedItems.Count != 1) return;
            ListViewItem row = _items.SelectedItems[0];
            int target = row.Index + delta;
            if (target < 0 || target >= _items.Items.Count) return;
            _items.BeginUpdate();
            _items.Items.Remove(row);
            _items.Items.Insert(target, row);
            _items.EndUpdate();
            row.Selected = true;
            OnEdited(titleChanged: false);
        }

        // User-facing dates use the agreed YY-MM-DD HH:mm format in local time; storage stays UTC.
        internal static string FormatNoteTime(DateTime utc)
            => utc == default ? "" : utc.ToLocalTime().ToString("yy-MM-dd HH:mm", CultureInfo.InvariantCulture);

        private void SizeDateColumns()
        {
            _list.Columns[0].Width = Math.Max(180, TextRenderer.MeasureText(_list.Columns[0].Text, _list.Font).Width + 20);
            _search.Width = Math.Max(200, Font.Height * 8);
            string sample = FormatNoteTime(new DateTime(2026, 12, 28, 23, 59, 0, DateTimeKind.Utc));
            for (int i = 1; i <= 2; i++)
                _list.Columns[i].Width = Math.Max(TextRenderer.MeasureText(sample, _list.Font).Width,
                    TextRenderer.MeasureText(_list.Columns[i].Text, _list.Font).Width) + 20;
        }

        private void RefreshDates()
        {
            WriteDates();
            RefreshMismatch();
            FitFooter();
        }

        private void WriteDates()
        {
            if (_service.SaveFailing)
            {
                _dates.Text = T("The note was not saved to disk - see the diagnostic log for details.");
                return;
            }
            if (_current == null || _current.CreatedAtUtc == default)
            {
                _dates.Text = T("New note");
                return;
            }
            _dates.Text = Localization.Format(T, "Created {0}, changed {1} | Lines: {2}, chars: {3}",
                FormatNoteTime(_current.CreatedAtUtc),
                FormatNoteTime(_current.UpdatedAtUtc),
                _current.LineCount,
                _current.CharacterCount);
            // ticket S0105, assumption A4: a note above the exchange's limit stays here and says so
            if (_config.QuickNotesSync && ExchangeNotePayload.TooLargeToSync(_current))
                _dates.Text += " | " + T("Too large to sync: this note stays on this computer.");
        }

        private void UpdateButtons()
        {
            bool has = _current != null && !_current.IsEmpty;
            _copy.Enabled = _keep.Enabled = _export.Enabled = has;
            _delete.Enabled = _current != null;
        }

        /// <summary>
        /// Write the open note now - on close, on switching notes and on Ctrl+S - but only when it
        /// differs from what was last saved (ticket S0006, QN-3). Every edit already marks the note
        /// dirty on its way through <see cref="OnEdited"/>; what is compared here is the view against
        /// the model, so an edit that never raised an event still counts, and a note that was only
        /// looked at is neither appended again nor given a new "modified" date.
        /// </summary>
        public void CommitCurrent()
        {
            if (_current == null) return;
            bool changed = false;
            if (_current.Kind == QuickNoteKind.Text && _editor.Text != _editorOriginal)
            {
                if (QuickNote.ExceedsLimit(_editor.Text))
                {
                    ConfirmDialog.Show(this, _language,
                        Localization.Format(T, "The fragment is larger than {0} KB and does not fit in a note.", QuickNote.MaxBytes / 1024),
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    _loading = true;
                    _editor.Text = _editorOriginal;
                    _loading = false;
                    return;
                }
                _current.RawText = _editor.Text;
                _editorOriginal = _editor.Text;
                changed = true;
            }
            else if (_current.Kind == QuickNoteKind.Checklist)
            {
                string before = ItemsSignature(_current.Items);
                ReadItemsFromView();
                changed = before != ItemsSignature(_current.Items);
            }
            string? title = QuickNote.NormalizeTitle(_title.Text);
            if (title != _current.Title)
            {
                _current.Title = title;
                changed = true;
            }
            if (changed) _service.Touch(_current);

            bool wasDraft = _service.IsDraft(_current);
            // Counting a creation is the service's job (its Created event): the debounce usually
            // creates the draft before this runs, which is why counting here almost never fired.
            if (!_service.Commit(_current)) return;
            if (wasDraft)
            {
                RefreshList();
                SelectRow(_current);
                RememberSelection(_current);
            }
            RefreshDates();
        }

        private static string ItemsSignature(List<QuickNoteItem> items)
        {
            var text = new System.Text.StringBuilder();
            foreach (QuickNoteItem item in items)
                text.Append(item.IsChecked ? '1' : '0').Append(item.Text).Append('\u0001');
            return text.ToString();
        }

        // ---- Commands ----

        internal static bool TryCopyText(Func<string, bool> setText, string text, Action failed)
        {
            if (setText(text)) return true;
            failed();
            return false;
        }

        private void CopyFailed()
            => ConfirmDialog.Show(this, _language, T("Could not copy the text to the clipboard. Try again."),
                MessageBoxButtons.OK, MessageBoxIcon.Warning);

        private void CopyCurrent()
        {
            if (_current == null) return;
            TryCopyText(text => Win32Clipboard.TrySetText(text), _current.ToPlainText(), CopyFailed);
        }

        private void CopyForKeep()
        {
            if (_current == null) return;
            if (!TryCopyText(text => Win32Clipboard.TrySetText(text), _current.ToKeepText(), CopyFailed)) return;
            string message = T("The text is on the clipboard. Create a note in Google Keep and paste it there.");
            // Said out loud rather than discovered in Keep: pasted lines become list items there,
            // and the tick marks have nowhere to travel.
            if (_current.Kind == QuickNoteKind.Checklist && _current.HasCheckedItems)
                message += "\n\n" + T("The tick marks do not travel to Google Keep.");
            message += "\n\n" + T("Open Google Keep in the browser?");
            if (ConfirmDialog.Show(this, _language, message, MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes)
                return;
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://keep.google.com/") { UseShellExecute = true }); }
            catch { /* the text is on the clipboard either way */ }
        }

        private void ExportCurrent()
        {
            if (_current == null) return;
            // APP-STYLE rule 5: a Windows common dialog, drawn by Windows outside the app theme (declared exception).
            using var dialog = new SaveFileDialog
            {
                Title = T("Export the note"),
                Filter = T("Text file") + " (*.txt)|*.txt|Markdown (*.md)|*.md",
                FileName = SafeFileName(_current),
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                bool markdown = dialog.FileName.EndsWith(".md", StringComparison.OrdinalIgnoreCase);
                System.IO.File.WriteAllText(dialog.FileName,
                    markdown ? _current.ToMarkdown() : _current.ToPlainText(), System.Text.Encoding.UTF8);
                // The one thing worth saying about an export: what leaves here is no longer encrypted.
                ConfirmDialog.Show(this, _language,
                    Localization.Format(T, "Note saved: {0}", dialog.FileName) + "\n\n"
                    + T("This file is not protected by DPAPI - anyone with access to the folder can read it."),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                ConfirmDialog.Show(this, _language, Localization.Format(T, "Could not save the file: {0}", FailureCause.Describe(ex, _language)),
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        /// <summary>A file name from the note's preview, with everything Windows refuses taken out.</summary>
        internal static string SafeFileName(QuickNote note)
        {
            string name = note.Preview(40);
            foreach (char bad in System.IO.Path.GetInvalidFileNameChars()) name = name.Replace(bad, '_');
            name = name.Trim().Trim('.');
            return name.Length == 0 ? "note.txt" : name + ".txt";
        }

        private void DeleteCurrent()
        {
            if (_current == null) return;
            if (!_service.IsDraft(_current)
                && ConfirmDialog.Show(this, _language, T("Delete this note? There is no undo."),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, danger: true) != DialogResult.Yes)
                return;
            _service.Delete(_current);
            ClearEditor();
            RememberSelection(null);
            RefreshList();
            RefreshDates();
            UpdateButtons();
        }

        // ---- Keys ----

        private void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Control && e.KeyCode == Keys.S)
            {
                CommitCurrent();
                e.Handled = e.SuppressKeyPress = true;
                return;
            }
            if (e.KeyCode != Keys.Escape) return;

            if (_search.Focused && _search.Text.Length > 0)
            {
                ClearSearch();
                e.Handled = e.SuppressKeyPress = true;
                return;
            }

            // Escape steps out before it closes: the first press leaves the field you are in, the
            // second hides the window. Closing straight from inside the editor is how a stray
            // Escape loses the place you were typing in.
            if (_search.Focused || _editor.Focused || _title.Focused || _items.Focused)
            {
                // With no hit the list is hidden: its pane's button takes the focus instead.
                if (_emptySearch.Visible) _clearSearch.Focus(); else _list.Focus();
                e.Handled = e.SuppressKeyPress = true;
                return;
            }
            CommitCurrent();
            Hide();
            e.Handled = e.SuppressKeyPress = true;
        }

        /// <summary>
        /// The two glyph-only buttons carry the vocabulary's move-up and move-down (ticket S0022 A4) in the
        /// theme's text colour, at tier 20, with no caption - the accessible name set with the captions is
        /// what names them. A glyph that cannot be drawn leaves the arrow character it used to be.
        /// </summary>
        private void ApplyMoveGlyphs()
        {
            ThemePalette palette = ThemeApply.PaletteOf(this) ?? ThemePalette.Light;
            SetMoveGlyph(_itemUp, ref _upImage, AppGlyphs.MoveUp, "↑", palette);
            SetMoveGlyph(_itemDown, ref _downImage, AppGlyphs.MoveDown, "↓", palette);
        }

        private static void SetMoveGlyph(Button button, ref Bitmap? current, string id, string fallbackText, ThemePalette palette)
        {
            Bitmap? image = GlyphRenderer.Render(id, HistoryStripGlyphs.Size, palette.TextPrimary);
            button.Image = image;
            button.ImageAlign = ContentAlignment.MiddleCenter;
            button.Text = image == null ? fallbackText : "";
            button.AutoSize = image == null;
            UiMetrics metrics = UiMetrics.For(button);
            int target = metrics.Device(button, metrics.Target);
            button.MinimumSize = metrics.Touch ? new Size(target, target) : Size.Empty;
            if (image != null) button.Size = metrics.Touch ? new Size(target, target) : new Size(34, 30);
            current?.Dispose();   // after the button let go of it
            current = image;
        }

        protected override void OnThemeApplied(ThemePalette palette)
        {
            _textEditor.ApplyTheme(palette);
            ApplyMoveGlyphs();
        }

        /// <summary>
        /// The size profile changed: the window font follows it in the base class, the editor's monospace face here,
        /// and the measured minimum is taken again (a stored size is only ever grown to it, never shrunk).
        /// </summary>
        protected override void OnUiProfileApplied(UiMetrics metrics)
        {
            base.OnUiProfileApplied(metrics);
            ApplyEditorFont(metrics);
            ApplyTargets(metrics);
            SizeDateColumns();
            ApplyMinimumSize();
            FitListWidth();
            FitFooter();
        }

        /// <summary>
        /// The touch profile's target floor for the commands, the kind radios and the transfer menu; the pointer
        /// profile keeps the sizes Windows gives. The menu takes the window's scaled font.
        /// </summary>
        private void ApplyTargets(UiMetrics metrics)
        {
            var floor = metrics.Touch ? new Size(0, metrics.Device(this, metrics.Target)) : Size.Empty;
            foreach (ButtonBase control in new ButtonBase[] { _newText, _newList, _settings, _transfer, _addItem,
                         _removeItem, _copy, _keep, _export, _delete, _kindText, _kindList })
                control.MinimumSize = floor;
            ApplyMoveGlyphs();

            _transferMenu.Font = Font;
            int pad = metrics.Touch ? Math.Max(0, (floor.Height - Font.Height) / 2) : 0;
            foreach (ToolStripMenuItem item in new[] { _transferExport, _transferImport })
                item.Padding = new Padding(0, pad, 0, pad);
        }

        /// <summary>
        /// The editor keeps a monospace face whatever the UI font is: the body is as often code as prose, and a
        /// proportional face silently misaligns everything that was aligned. Its size composes the profile's
        /// interface and text scale like every other typography (UI-SIZING section 2 rule 3).
        /// </summary>
        private void ApplyEditorFont(UiMetrics metrics)
        {
            float basePoints;
            using (Font system = SystemFonts.MessageBoxFont) basePoints = system.SizeInPoints + 0.5f;
            float points = UiProfiles.FontPoints(basePoints, metrics);
            if (_editorFont != null && Math.Abs(_editorFont.SizeInPoints - points) <= 0.01f) return;
            Font? next = null;
            try { next = new Font("Consolas", points); }
            catch { try { next = new Font(FontFamily.GenericMonospace, points); } catch { } }
            if (next == null) return;
            Font? previous = _editorFont;
            _editorFont = next;
            _editor.Font = next;
            _items.Font = next;
            RetireFont(previous);   // the edit control may still hold it until its next paint (CRASH-1)
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _service.Changed -= OnServiceChanged;
                _service.Cleared -= OnServiceCleared;
                _service.Imported -= OnServiceImported;
                _transferMenu.Dispose();
                _service.Loaded -= OnServiceLoaded;
                _service.SaveFailed -= OnSaveFailed;
                _service.SaveRecovered -= OnSaveRecovered;
                _service.Saved -= OnNoteSaved;
                _searchTimer.Stop();
                _searchTimer.Dispose();
            }
            base.Dispose(disposing); // the control tree first: it is still drawing with our fonts
            if (disposing)
            {
                _upImage?.Dispose();
                _downImage?.Dispose();
                _ownFont?.Dispose();
                _editorFont?.Dispose();
                _ownIcon?.Dispose();
            }
        }
    }

    /// <summary>
    /// <c>TextBox.PlaceholderText</c> arrived in .NET Core; on net48 the same effect is one message
    /// the Win32 edit control has understood since Vista. A failure here is cosmetic by definition,
    /// so it is swallowed.
    /// </summary>
    internal static class PlaceholderTextExtensions
    {
        private const int EM_SETCUEBANNER = 0x1501;

        public static void PlaceholderTextSafe(this TextBox box, string text)
        {
            try
            {
                if (!box.IsHandleCreated) box.HandleCreated += (_, _) => Send(box, text);
                else Send(box, text);
            }
            catch { }
        }

        private static void Send(TextBox box, string text)
        {
            try { WindowInterop.SendMessageString(box.Handle, EM_SETCUEBANNER, (IntPtr)1, text); } catch { }
        }
    }
}
