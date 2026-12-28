using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using static CyrFlip.WindowInterop;

namespace CyrFlip
{
    /// <summary>
    /// Lightweight, non-activating, click-through hover popup displaying all currently active hotkeys
    /// and shortcuts (ticket S0059).
    /// </summary>
    internal sealed class TrayHotkeysPopup : ThemedForm
    {
        private const int WS_EX_NOACTIVATE = 0x08000000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_TOPMOST = 0x00000008;

        private readonly TableLayoutPanel _table = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
            Padding = new Padding(12, 10, 12, 10),
        };

        private string _uiLanguage;
        private ThemePalette _palette = ThemePalette.Light;
        private TrayChordList? _model;
        private Point? _anchor;

        public TrayHotkeysPopup(string uiLanguage)
        {
            HelpLanguage = uiLanguage;
            _uiLanguage = uiLanguage;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            BackColor = ThemePalette.Light.SurfaceWindow;

            _table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            Controls.Add(_table);

            ApplyLanguage(uiLanguage);
            CompanionSurfaceRegistry.RegisterCompanion(this, CompanionSurfaceKind.TrayHotkeys);
            VisibleChanged += (_, _) => CompanionSurfaceRegistry.ApplyToForm(this);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) CompanionSurfaceRegistry.UnregisterCompanion(this);
            base.Dispose(disposing);
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT | WS_EX_TOPMOST;
                return cp;
            }
        }

        public void ApplyLanguage(string language)
        {
            HelpLanguage = language;
            _uiLanguage = language;
            RightToLeft = Localization.IsRightToLeft(language) ? RightToLeft.Yes : RightToLeft.No;
            _table.RightToLeft = RightToLeft;
        }

        public void SetModel(TrayChordList model, Point? anchorPoint = null)
        {
            _model = model;
            _anchor = anchorPoint ?? _anchor;
            RebuildControls(model);

            if (anchorPoint.HasValue)
                PositionBeside(anchorPoint.Value);
        }

        private void RebuildControls(TrayChordList model)
        {
            _table.SuspendLayout();

            // Clear() does not dispose: every render used to leak its labels until a collection.
            Control[] stale = new Control[_table.Controls.Count];
            _table.Controls.CopyTo(stale, 0);
            foreach (Control control in stale)
                control.Dispose();
            _table.Controls.Clear();
            _table.RowStyles.Clear();

            // Ordinary pixels below follow the interface scale; the text follows through the window font.
            UiMetrics metrics = UiMetrics.For(this);
            int Px(int ordinary) => ordinary == 0 ? 0 : metrics.Logical(ordinary);
            _table.Padding = new Padding(Px(12), Px(10), Px(12), Px(10));
            // Enlarged text needs a wider and taller cap, or the rows are cut off.
            double growth = Math.Max(1.0, metrics.InterfaceScale * metrics.TextScale);

            Screen currentScreen = Screen.FromPoint(Location.IsEmpty ? Cursor.Position : Location);
            Rectangle workArea = currentScreen.WorkingArea;
            int maxCapHeight = (int)(workArea.Height * Math.Min(0.90, 0.60 * growth));
            int maxCapWidth = (int)(workArea.Width * Math.Min(0.95, 0.40 * growth));

            // Every row is built as data first and measured once (S0064 H-4): which of them are
            // shown is decided from the measured heights, not from a guessed line height.
            var rows = new List<RowSpec>();
            int totalActiveRows = 0;
            foreach (TrayChordGroup group in model.Groups)
            {
                rows.Add(RowSpec.Header(group.Title, rows.Count == 0));
                foreach (TrayChordRow row in group.Rows)
                {
                    if (string.IsNullOrEmpty(row.ChordDisplay))
                        rows.Add(RowSpec.Full(row.ActionDisplay, row.IsMuted));
                    else
                        rows.Add(RowSpec.Pair(row.ChordDisplay, row.ActionDisplay, row.IsClash, row.IsMuted));
                    totalActiveRows++;
                }
            }

            Font font = Font;
            foreach (RowSpec row in rows)
            {
                row.TextSize = TextRenderer.MeasureText(row.Action, font);
                if (row.Chord != null)
                    row.ChordSize = TextRenderer.MeasureText(row.Chord, font);
                row.TopMargin = Px(row.IsHeader ? (row.First ? 0 : 6) : 1);
                row.BottomMargin = Px(row.IsHeader ? 2 : 1);
            }

            // The height the table may take: the cap, less its padding and the popup's 2 px border.
            int budget = maxCapHeight - 2 - _table.Padding.Vertical;
            int needed = 0;
            foreach (RowSpec row in rows)
                needed += row.Height;

            if (needed > budget)
            {
                // Reserve the overflow row, then keep the leading rows that fit.
                RowSpec cap = RowSpec.Cap(Localization.Format(_uiLanguage, "{0} more in Settings", totalActiveRows));
                cap.TextSize = TextRenderer.MeasureText(cap.Action, font);
                cap.TopMargin = Px(6);

                int kept = 0, used = cap.Height;
                while (kept < rows.Count && used + rows[kept].Height <= budget)
                    used += rows[kept++].Height;
                // A group title with none of its rows under it says nothing.
                while (kept > 0 && rows[kept - 1].IsHeader)
                    kept--;
                rows.RemoveRange(kept, rows.Count - kept);

                int shown = 0;
                foreach (RowSpec row in rows)
                    if (!row.IsHeader) shown++;
                cap.Action = Localization.Format(_uiLanguage, "{0} more in Settings", totalActiveRows - shown);
                cap.TextSize = TextRenderer.MeasureText(cap.Action, font);
                rows.Add(cap);
            }

            // The chord and action columns take the widest of their cells, and a spanning row wider
            // than the pair widens the action column. Sizes are fixed, so the layout engine only sums
            // them - the labels never auto-measure, and GetPreferredSize below never touches text.
            int colChord = 0, colAction = 0;
            foreach (RowSpec row in rows)
            {
                if (row.IsHeader || row.IsCap || row.Chord == null)
                {
                    int spanWidth = row.TextSize.Width + 2;
                    if (spanWidth > colChord + colAction) colAction = spanWidth - colChord;
                }
                else
                {
                    colChord = Math.Max(colChord, row.ChordSize.Width + 2 + Px(10)); // the chord label's right margin
                    colAction = Math.Max(colAction, row.TextSize.Width + 2);
                }
            }

            int tableRow = 0;
            foreach (RowSpec row in rows)
            {
                _table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                int topMargin = row.TopMargin;
                int bottomMargin = row.BottomMargin;

                if (row.IsHeader || row.IsCap)
                {
                    var label = new Label
                    {
                        Text = row.Action,
                        AutoSize = false,
                        Size = row.TextSize,
                        ForeColor = _palette.TextMuted,
                        Font = font,
                        Margin = new Padding(0, topMargin, 0, bottomMargin),
                    };
                    ControlDpi.Adopt(this, label);
                    _table.Controls.Add(label, 0, tableRow);
                    _table.SetColumnSpan(label, 2);
                }
                else if (row.Chord == null)
                {
                    var fullRow = new Label
                    {
                        Text = row.Action,
                        AutoSize = false,
                        Size = row.TextSize,
                        ForeColor = row.Muted ? _palette.TextMuted : _palette.TextPrimary,
                        Font = font,
                        Margin = new Padding(0, topMargin, 0, bottomMargin),
                    };
                    ControlDpi.Adopt(this, fullRow);
                    _table.Controls.Add(fullRow, 0, tableRow);
                    _table.SetColumnSpan(fullRow, 2);
                }
                else
                {
                    Color textColor = row.Clash ? _palette.Warning : (row.Muted ? _palette.TextMuted : _palette.TextPrimary);
                    var chordLabel = new Label
                    {
                        Text = row.Chord,
                        AutoSize = false,
                        Size = row.ChordSize,
                        TextAlign = ContentAlignment.MiddleRight,
                        ForeColor = textColor,
                        Font = font,
                        Margin = new Padding(0, topMargin, Px(10), bottomMargin),
                    };
                    var actionLabel = new Label
                    {
                        Text = (row.Clash ? "⚠ " : "") + row.Action,
                        AutoSize = false,
                        Size = row.TextSize,
                        TextAlign = ContentAlignment.MiddleLeft,
                        ForeColor = textColor,
                        Font = font,
                        Margin = new Padding(0, topMargin, 0, bottomMargin),
                    };

                    ControlDpi.Adopt(this, chordLabel);
                    ControlDpi.Adopt(this, actionLabel);
                    _table.Controls.Add(chordLabel, 0, tableRow);
                    _table.Controls.Add(actionLabel, 1, tableRow);
                }
                tableRow++;
            }

            _table.ResumeLayout(true);
            Size preferred = _table.GetPreferredSize(new Size(maxCapWidth, maxCapHeight));
            Size = new Size(
                Math.Min(maxCapWidth, Math.Max(Px(200), preferred.Width + 2)),
                Math.Min(maxCapHeight, Math.Max(Px(60), preferred.Height + 2)));
        }

        /// <summary>One visual row of the popup, measured once before any control is built (S0064 H-4).</summary>
        private sealed class RowSpec
        {
            public string? Chord;     // null: the row spans both columns
            public string Action = "";
            public bool Clash, Muted, IsHeader, IsCap, First;
            public Size TextSize, ChordSize;
            public int TopMargin, BottomMargin;

            public int Height => TopMargin + Math.Max(TextSize.Height, ChordSize.Height) + BottomMargin;

            public static RowSpec Header(string title, bool first) => new RowSpec { Action = title, IsHeader = true, First = first };
            public static RowSpec Full(string action, bool muted) => new RowSpec { Action = action, Muted = muted };
            public static RowSpec Pair(string chord, string action, bool clash, bool muted) => new RowSpec { Chord = chord, Action = action, Clash = clash, Muted = muted };
            public static RowSpec Cap(string text) => new RowSpec { Action = text, IsCap = true };
        }

        public void PositionBeside(Point anchor)
        {
            Screen screen = Screen.FromPoint(anchor);
            Rectangle work = screen.WorkingArea;
            Rectangle full = screen.Bounds;

            int popupWidth = Width;
            int popupHeight = Height;

            int targetX = anchor.X - (popupWidth / 2);
            int targetY = anchor.Y - popupHeight - 8;

            // Place based on taskbar dock edge
            if (work.Bottom < full.Bottom) // Bottom taskbar
            {
                targetY = anchor.Y - popupHeight - 8;
                targetX = anchor.X - (popupWidth / 2);
            }
            else if (work.Top > full.Top) // Top taskbar
            {
                targetY = anchor.Y + 24;
                targetX = anchor.X - (popupWidth / 2);
            }
            else if (work.Right < full.Right) // Right taskbar
            {
                targetX = anchor.X - popupWidth - 8;
                targetY = anchor.Y - (popupHeight / 2);
            }
            else if (work.Left > full.Left) // Left taskbar
            {
                targetX = anchor.X + 24;
                targetY = anchor.Y - (popupHeight / 2);
            }

            Rectangle clamped = ScreenPlacement.Clamp(new Rectangle(targetX, targetY, popupWidth, popupHeight), new[] { work });
            Bounds = clamped;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            // High contrast: WindowFrame can be the same black as the desktop, so the frame takes the text ink (visible).
            var frame = _palette.Kind == ThemeKind.HighContrast ? _palette.TextPrimary : _palette.Border;
            using var borderPen = new Pen(frame);
            e.Graphics.DrawRectangle(borderPen, 0, 0, Width - 1, Height - 1);
        }

        /// <summary>The profile arrives with the handle, after the first render: the rows carry their own font, so they are built again.</summary>
        protected override void OnUiProfileApplied(UiMetrics metrics)
        {
            base.OnUiProfileApplied(metrics);
            if (_model == null) return;
            RebuildControls(_model);
            if (_anchor.HasValue) PositionBeside(_anchor.Value);
            Invalidate();
        }

        protected override void OnThemeApplied(ThemePalette palette)
        {
            _palette = palette;
            BackColor = palette.SurfaceWindow;
            if (_model != null)
                RebuildControls(_model);
            Invalidate();
        }
    }
}
