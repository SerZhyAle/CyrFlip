#if NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CyrFlip
{
    /// <summary>
    /// Modeless full-history search window. It stays open while new items arrive.
    ///
    /// <para>Nothing here may cost O(history) on the UI thread, which is also the thread both
    /// low-level hooks run on (spec S0005 CH-4): keystrokes and history changes are coalesced by one
    /// 150 ms debounce, the match runs over a snapshot on a background task that the next keystroke
    /// cancels, and the list is a <see cref="ListView.VirtualMode"/> view over the result array - rows
    /// are built only for what is on screen, from the entry's short <see cref="ClipboardHistoryEntry.Preview"/>.
    /// Matching itself still reads the full text.</para>
    /// </summary>
    internal sealed class ClipboardHistorySearchWindow : ThemedForm, IThemeAware
    {
        private const int DebounceMs = 150;

        private readonly ClipboardHistoryService _service;
        private readonly TextBox _query = new TextBox { Dock = DockStyle.Fill };
        private readonly Label _hint = new Label { AutoSize = true, ForeColor = ThemePalette.Light.TextMuted, Padding = new Padding(0, 6, 0, 0) };
        private readonly ListView _results = new ListView { Dock = DockStyle.Fill, FullRowSelect = true, HideSelection = false, MultiSelect = false, View = View.Details, VirtualMode = true };
        private readonly Button _restore = new Button { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(10, 4, 10, 4) };
        private readonly System.Windows.Forms.Timer _debounce = new System.Windows.Forms.Timer { Interval = DebounceMs };
        private string _language;
        // This window is built fresh on every search, and a Form disposes neither the font nor the icon
        // it was handed - only the small copy it derives from the icon itself. Both are ours to free.
        private Font? _ownFont;
        private readonly System.Drawing.Icon? _ownIcon;
        private ClipboardHistoryEntry[] _matches = new ClipboardHistoryEntry[0];
        private CancellationTokenSource? _search;
        /// <summary>One image, the pin mark of a pinned row; its colour follows the theme.</summary>
        private readonly ImageList _marks = new ImageList { ColorDepth = ColorDepth.Depth32Bit };

        /// <param name="exchange">Export / import of the exchange file (S0023); null leaves the two buttons out.</param>
        public ClipboardHistorySearchWindow(ClipboardHistoryService service, string language, Action<IWin32Window, bool>? exchange = null)
        {
            HelpLanguage = language;
            _service = service;
            _language = language;
            Text = Localize("Search history");
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(760, 500);
            MinimumSize = new Size(500, 320);
            if (Localization.IsRightToLeft(language)) { RightToLeft = RightToLeft.Yes; RightToLeftLayout = true; }
            string? family = Localization.FontFamily(language);
            if (family != null) { try { Font = _ownFont = new Font(family, SystemFonts.MessageBoxFont.SizeInPoints); } catch { } }
            // The manager strip is always topmost. Keep its search dialog above that strip so
            // Windows does not keep alternating the two topmost surfaces while it activates it.
            TopMost = true;
            try { Icon = _ownIcon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(12, 12, 12, 4) };
            top.Controls.Add(new Label { Text = Localize("Enter at least 3 characters:"), AutoSize = true }, 0, 0);
            top.Controls.Add(_query, 0, 1);
            top.Controls.Add(_hint, 0, 2);
            Controls.Add(_results);
            Controls.Add(top);

            ApplyTheme(ThemeManager.Palette);
            _results.SmallImageList = _marks;
            _results.Columns.Add(Localize("Text"), 420);
            _results.Columns.Add(Localize("Date"), 135);
            _results.Columns.Add(Localize("Source"), 120);
            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(0, 48), FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(8) };
            var close = new Button { Text = Localize("Close"), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(10, 4, 10, 4) };
            _restore.Text = Localize("Restore to clipboard");
            _restore.Enabled = false;
            bottom.Controls.Add(close);
            bottom.Controls.Add(_restore);
            if (exchange != null)
            {
                // Left of the restore button: they act on the whole history, not on the selected row.
                var export = new Button { Text = Localize("Export..."), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(10, 4, 10, 4) };
                var import = new Button { Text = Localize("Import..."), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(10, 4, 10, 4) };
                export.Click += (_, _) => exchange(this, false);
                import.Click += (_, _) => exchange(this, true);
                ButtonGlyphs.Attach(export, AppGlyphs.Export);
                ButtonGlyphs.Attach(import, AppGlyphs.Import);
                bottom.Controls.Add(import);
                bottom.Controls.Add(export);
            }
            Controls.Add(bottom);

            close.Click += (_, _) => Close();
            // WINDOWS-UI section 11 item 1: the command carries its verb's glyph. This is a tool window
            // beside the user's work, not a dialog asking a question, so its buttons stay in the mono look.
            ButtonGlyphs.Attach(close, AppGlyphs.Close);
            ButtonGlyphs.Attach(_restore, AppGlyphs.Copy);
            // INPUT-PARITY rule 1: Esc closes, Enter restores the selected row, Delete removes it, and
            // Down/Up in the query box walk into the results - every pointer action has a key.
            CancelButton = close;
            _query.KeyDown += OnQueryKeyDown;
            _results.KeyDown += OnResultsKeyDown;
            _query.TextChanged += (_, _) => ScheduleRefresh();
            _debounce.Tick += (_, _) => { _debounce.Stop(); RefreshResults(); };
            _results.RetrieveVirtualItem += OnRetrieveVirtualItem;
            _results.SelectedIndexChanged += (_, _) => _restore.Enabled = _results.SelectedIndices.Count == 1;
            _results.DoubleClick += (_, _) => RestoreSelected();
            _restore.Click += (_, _) => RestoreSelected();
            _service.Changed += OnHistoryChanged;
            FormClosed += (_, _) => { _service.Changed -= OnHistoryChanged; _debounce.Stop(); _search?.Cancel(); };
            Shown += (_, _) => { _query.Focus(); RefreshResults(); };
            RefreshResults();
        }

        public void ApplyTheme(ThemePalette palette)
        {
            int size = Math.Max(16, Font.Height);
            using var pin = new Bitmap(size, size);
            using (Graphics g = Graphics.FromImage(pin))
                HistoryStripGlyphs.DrawPin(g, new Rectangle(0, 0, size, size), true, palette, size);
            _marks.Images.Clear();
            _marks.ImageSize = new Size(size, size);
            _marks.Images.Add(pin);
            _results.Invalidate();
        }

        internal void ApplyLanguage(string language)
        {
            HelpLanguage = language;
            if (language == _language) return;
            var captions = Localization.All.GroupBy(e => Localization.Translate(_language, e.Key))
                .ToDictionary(g => g.Key, g => g.First().Key);
            void Walk(Control control)
            {
                // Query and results are the user's text, not captions.
                if ((control is Label || control is Button) && captions.TryGetValue(control.Text, out string? source))
                    control.Text = Localization.Translate(language, source);
                foreach (Control child in control.Controls) Walk(child);
            }
            Walk(this); _language = language; Text = Localize("Search history");
            _results.Columns[0].Text = Localize("Text"); _results.Columns[1].Text = Localize("Date"); _results.Columns[2].Text = Localize("Source");
            RightToLeft = Localization.IsRightToLeft(language) ? RightToLeft.Yes : RightToLeft.No;
            RightToLeftLayout = RightToLeft == RightToLeft.Yes;
            using (Font system = SystemFonts.MessageBoxFont)
            {
                Font next = new Font(Localization.FontFamily(language) ?? system.FontFamily.Name, system.SizeInPoints);
                Font? old = _ownFont; _ownFont = next; SetBaseFont(next); old?.Dispose();
            }
            ScheduleRefresh();
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing); // the control tree first: it is still drawing with our font
            if (disposing)
            {
                // FormClosed also unsubscribes, but a window disposed without being closed (the context's
                // own disposal, a test) never raises it - and the service outlives every window: S0061
                // WindowLifetimeTests found this window still reachable through the service's handler.
                _service.Changed -= OnHistoryChanged;
                _search?.Cancel();
                _debounce.Dispose();
                _ownFont?.Dispose();
                _ownIcon?.Dispose();
                _marks.Dispose();
            }
        }

        /// <summary>A burst of copies or keystrokes becomes one search, <see cref="DebounceMs"/> after the last.</summary>
        private void OnHistoryChanged(object? sender, EventArgs e)
        {
            if (IsDisposed) return;
            if (InvokeRequired) { if (IsHandleCreated) BeginInvoke((Action)ScheduleRefresh); }
            else ScheduleRefresh();
        }

        private void ScheduleRefresh()
        {
            if (IsDisposed) return;
            _debounce.Stop();
            _debounce.Start();
        }

        private void RefreshResults()
        {
            _search?.Cancel();
            _search = null;
            string query = _query.Text;
            if (!ClipboardHistorySearch.IsReady(query))
            {
                ShowMatches(new ClipboardHistoryEntry[0], Localize("Enter at least 3 characters to search by text fragment."));
                return;
            }

            // A snapshot of references: the live list belongs to the UI thread.
            ClipboardHistoryEntry[] snapshot = _service.Entries.ToArray();
            var search = new CancellationTokenSource();
            _search = search;
            CancellationToken token = search.Token;
            Task.Run(() => Filter(snapshot, query, token), token).ContinueWith(task =>
            {
                if (task.Status != TaskStatus.RanToCompletion || token.IsCancellationRequested) return;
                ClipboardHistoryEntry[] matches = task.Result;
                try
                {
                    if (IsDisposed || !IsHandleCreated) return;
                    BeginInvoke((Action)(() =>
                    {
                        if (IsDisposed || !ReferenceEquals(_search, search)) return;
                        ShowMatches(matches, matches.Length == 0
                            ? Localize("No matches found.")
                            : Localization.Format(Localize, "Found: {0}", matches.Length));
                    }));
                }
                catch (InvalidOperationException) { /* the window went away in between */ }
            }, TaskScheduler.Default);
        }

        internal static ClipboardHistoryEntry[] Filter(IReadOnlyList<ClipboardHistoryEntry> entries, string query, CancellationToken token)
        {
            var matches = new List<ClipboardHistoryEntry>();
            for (int i = 0; i < entries.Count; i++)
            {
                if ((i & 63) == 0) token.ThrowIfCancellationRequested();
                if (ClipboardHistorySearch.Matches(entries[i], query)) matches.Add(entries[i]);
            }
            return matches.ToArray();
        }

        private void ShowMatches(ClipboardHistoryEntry[] matches, string hint)
        {
            _results.SelectedIndices.Clear();
            _matches = matches;
            _results.VirtualListSize = matches.Length;
            _results.Invalidate();
            _hint.Text = hint;
            _restore.Enabled = false;
        }

        private void OnRetrieveVirtualItem(object? sender, RetrieveVirtualItemEventArgs e)
        {
            if (e.ItemIndex < 0 || e.ItemIndex >= _matches.Length)
            {
                e.Item = new ListViewItem(new[] { "", "", "" });
                return;
            }
            ClipboardHistoryEntry entry = _matches[e.ItemIndex];
            var row = new ListViewItem(entry.Preview) { Tag = entry, ToolTipText = entry.SourceTitle.Length > 0 ? entry.SourceTitle : entry.Preview };
            row.SubItems.Add(entry.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
            row.SubItems.Add(entry.SourceApp);
            if (entry.IsPinned) row.ImageIndex = 0;
            e.Item = row;
        }

        private void OnQueryKeyDown(object? sender, KeyEventArgs e)
        {
            if ((e.KeyCode != Keys.Down && e.KeyCode != Keys.Up) || e.Modifiers != Keys.None || _matches.Length == 0) return;
            int index = _results.SelectedIndices.Count == 1 ? _results.SelectedIndices[0] : 0;
            SelectRow(index);
            _results.Focus();
            e.Handled = e.SuppressKeyPress = true;
        }

        private void OnResultsKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Modifiers != Keys.None) return;
            if (e.KeyCode == Keys.Enter) { RestoreSelected(); e.Handled = e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Delete) { DeleteSelected(); e.Handled = e.SuppressKeyPress = true; }
        }

        private void SelectRow(int index)
        {
            if (index < 0 || index >= _matches.Length) return;
            _results.SelectedIndices.Clear();
            _results.SelectedIndices.Add(index);
            _results.FocusedItem = _results.Items[index];
            _results.EnsureVisible(index);
        }

        /// <summary>The strip's "×", from the keyboard; the list refreshes through <see cref="OnHistoryChanged"/>.</summary>
        private void DeleteSelected()
        {
            if (_results.SelectedIndices.Count != 1) return;
            int index = _results.SelectedIndices[0];
            if (index < 0 || index >= _matches.Length) return;
            _service.Delete(_matches[index]);
        }

        private void RestoreSelected()
        {
            if (_results.SelectedIndices.Count != 1) return;
            int index = _results.SelectedIndices[0];
            if (index < 0 || index >= _matches.Length) return;
            if (_service.Restore(_matches[index])) { Close(); return; }
            // S0065 E-7: a restore the clipboard refused used to leave the window sitting open with
            // no word; the hint says it and the window stays up for the retry.
            _hint.Text = Localize("Could not copy the text to the clipboard. Try again.");
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (_results.Columns.Count > 2)
                _results.Columns[0].Width = Math.Max(100, _results.ClientSize.Width - _results.Columns[1].Width - _results.Columns[2].Width - 6);
        }

        private string Localize(string en) => Localization.Translate(_language, en);
    }
}
#else
using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Forms;
using CyrFlip.Modern.Host;

namespace CyrFlip
{
    /// <summary>
    /// Thin <c>net10.0-windows</c> facade delegating <see cref="ClipboardHistorySearchWindow"/> to
    /// <see cref="Modern.Ui.ClipboardHistorySearchWindowView"/> on <c>Sza.UiKit</c>.
    /// </summary>
    internal sealed class ClipboardHistorySearchWindow : IDisposable
    {
        private readonly Modern.Ui.ClipboardHistorySearchWindowView _view;

        public ClipboardHistorySearchWindow(
            ClipboardHistoryService service,
            string language,
            Action<IWin32Window, bool>? exchange = null,
            Func<bool>? directPasteEnabled = null,
            Action? pasteCopiedToPreviousWindow = null)
        {
            Action<IntPtr, bool>? bridgeExchange = exchange == null
                ? null
                : (ownerHwnd, isImport) =>
                {
                    IWin32Window? owner = ToolWindowHostBridge.CreateOwnerWindow(ownerHwnd);
                    if (owner != null) exchange(owner, isImport);
                };
            _view = new Modern.Ui.ClipboardHistorySearchWindowView(
                service, language, bridgeExchange, directPasteEnabled, pasteCopiedToPreviousWindow);
            _view.Closed += (_, _) => FormClosed?.Invoke(this, new FormClosedEventArgs(CloseReason.UserClosing));
        }

        public bool IsDisposed => _view.IsDisposed;

        public IntPtr Handle => _view.Handle;

        public FormWindowState WindowState
        {
            get => ToolWindowHostBridge.MapToFormsWindowState(_view.WindowState);
            set => _view.WindowState = ToolWindowHostBridge.MapToWpfWindowState(value);
        }

        public event FormClosedEventHandler? FormClosed;

        public void Show() => _view.Show();

        public void Close() => _view.Close();

        internal void ApplyLanguage(string language) => _view.ApplyLanguage(language);

        internal void RefreshDirectPasteMode() => _view.RefreshDirectPasteMode();

        internal void Activate() => _view.Activate();

        internal static ClipboardHistoryEntry[] Filter(
            IReadOnlyList<ClipboardHistoryEntry> entries,
            string query,
            CancellationToken token)
        {
            var matches = new List<ClipboardHistoryEntry>();
            for (int i = 0; i < entries.Count; i++)
            {
                if ((i & 63) == 0) token.ThrowIfCancellationRequested();
                if (ClipboardHistorySearch.Matches(entries[i], query)) matches.Add(entries[i]);
            }
            return matches.ToArray();
        }

        public void Dispose() => _view.Dispose();
    }
}
#endif
