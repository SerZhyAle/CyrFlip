using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace CyrFlip
{
    /// <summary>
    /// The draw-on-capture editor's toolbar (S0071 6.4, CYRFLP-0198): one compact single-row
    /// borderless topmost window holding the drawing tools (including freehand, highlighter, redaction,
    /// text callout, numbered step badge, and eraser), stroke-width presets, the eight palette swatches,
    /// Undo/Redo buttons, and Cancel / Clear / OK / Help - draggable by any non-button part of its surface.
    ///
    /// <para><b>Never in the picture by construction</b>: the delivered image is composed from the
    /// frozen frame + shape objects (<see cref="AnnotationComposer"/>), not re-grabbed from the
    /// screen, so neither this toolbar nor the dimming can enter the result - and it should be
    /// visible to the user's eye anyway, so <c>WDA_EXCLUDEFROMCAPTURE</c> is deliberately not used
    /// here (unlike the caret overlay, which hides from other people's captures).</para>
    ///
    /// <para>Chrome entirely from <c>ThemePalette</c> roles (<c>APP-STYLE</c> rule 4) - built in
    /// <c>ThemePalette.Light</c> like every control, and every themed part is its own
    /// <c>IThemeAware</c> control. <c>Opacity</c> is <see cref="ToolbarOpacity"/>, the computed floor
    /// of S0093. The position is session-only, never stored.</para>
    /// </summary>
    internal sealed class ScreenshotToolbar : ThemedForm, IThemeAware
    {
        /// <summary>Raised when the user picks a tool (the eraser included).</summary>
        public event Action<AnnotationTool>? ToolChanged;
        /// <summary>Raised when the user toggles the redaction mode (pixelate <-> blur).</summary>
        public event Action<RedactionMode>? RedactionModeChanged;
        /// <summary>Raised when the user picks a stroke-width preset.</summary>
        public event Action<AnnotationStrokePreset>? StrokePresetChanged;
        /// <summary>Raised when the user picks a swatch.</summary>
        public event Action<Color>? ColorChanged;
        public event Action? UndoRequested;
        public event Action? RedoRequested;
        public event Action? CancelRequested;
        public event Action? ClearRequested;
        public event Action? OkRequested;

        internal event Action? HelpAction;
        internal void ShowContextHelp() => HelpAction?.Invoke();

        /// <summary>
        /// The window's opacity: the lowest at which <c>text.primary</c> on the button faces and
        /// <c>accent.ink</c> on the OK face hold 4.5:1 over every backdrop grey in both themes (S0093,
        /// owner decisions Q1 = b and Q4 = B; derived and held by <c>PanelColorContractTests</c>). It was
        /// 0.67 (S0071 6.4), under which dark body text fell to 4.41:1 and the light OK caption to 2.89:1.
        /// </summary>
        public const double ToolbarOpacity = 0.90;

        private readonly Dictionary<AnnotationTool, ToolButton> _tools = new Dictionary<AnnotationTool, ToolButton>();
        private readonly Dictionary<AnnotationStrokePreset, StrokeButton> _strokes = new Dictionary<AnnotationStrokePreset, StrokeButton>();
        private readonly List<SwatchButton> _swatches = new List<SwatchButton>();
        private readonly List<SeparatorBar> _separators = new List<SeparatorBar>();
        private readonly List<Control> _navItems = new List<Control>();
        private readonly HistoryActionButton _undoButton;
        private readonly HistoryActionButton _redoButton;
        private readonly Button _ok;
        private readonly Button _help;
        private readonly Func<string, string> _translate;
        private AnnotationTool _tool;
        private RedactionMode _redactionMode = RedactionMode.Pixelate;
        private AnnotationStrokePreset _strokePreset = AnnotationStrokePreset.Medium;
        private Color _ink = AnnotationPalette.Default;
        // The chrome palette in force - ThemePalette.Light at build time (the design-time default),
        // then whatever the last theme application brought. User actions repaint from this.
        private ThemePalette _chrome = ThemePalette.Light;
        private bool _dragging;
        private Point _dragAnchor;

        public ScreenshotToolbar(AnnotationTool tool, Color ink, Func<string, string> translate)
        {
            _tool = tool;
            _ink = ink;
            _translate = translate;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            DoubleBuffered = true;
            KeyPreview = false;
            Text = "CyrFlip";
            Opacity = ToolbarOpacity;
            Padding = new Padding(1);   // the 1px theme border is painted by OnPaintBackground's frame

            var row = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = Padding.Empty,
                Padding = new Padding(4, 3, 4, 3),
            };
            row.MouseDown += BeginDrag;
            row.MouseMove += Drag;
            row.MouseUp += EndDrag;
            Controls.Add(row);

            Label Separ()
            {
                var bar = new SeparatorBar
                {
                    Width = 2,
                    Height = 26,
                    Margin = new Padding(4, 3, 4, 3),
                };
                _separators.Add(bar);
                return bar;
            }

            foreach (AnnotationTool toolKind in new[]
                     {
                         AnnotationTool.Ellipse, AnnotationTool.FilledEllipse, AnnotationTool.Rectangle,
                         AnnotationTool.FilledRectangle, AnnotationTool.Line, AnnotationTool.Arrow,
                         AnnotationTool.Freehand, AnnotationTool.Highlighter, AnnotationTool.Redact,
                         AnnotationTool.Text, AnnotationTool.StepBadge, AnnotationTool.Eraser,
                     })
            {
                ToolButton button = MakeToolButton(toolKind);
                _tools[toolKind] = button;
                row.Controls.Add(button);
            }
            row.Controls.Add(Separ());

            foreach (AnnotationStrokePreset preset in new[]
                     {
                         AnnotationStrokePreset.Thin, AnnotationStrokePreset.Medium, AnnotationStrokePreset.Thick,
                     })
            {
                StrokeButton button = MakeStrokeButton(preset);
                _strokes[preset] = button;
                row.Controls.Add(button);
            }
            row.Controls.Add(Separ());

            for (int i = 0; i < AnnotationPalette.Swatches.Length; i++)
            {
                int index = i;
                var swatch = new SwatchButton(AnnotationPalette.Swatches[i])
                {
                    Size = new Size(22, 22),
                    Margin = new Padding(1, 2, 1, 2),
                    AccessibleName = AnnotationPalette.Name(index, translate),
                    AccessibleRole = AccessibleRole.CheckButton,
                    TabStop = false,
                };
                // The ink itself is the only content: no text on the swatch, the accessible name
                // and the tooltip carry the colour's words (there is no colour-only state).
                _tips.SetToolTip(swatch, AnnotationPalette.Name(index, translate));
                swatch.Click += (_, _) => PickColor(index);
                _swatches.Add(swatch);
                row.Controls.Add(swatch);
            }
            row.Controls.Add(Separ());

            _undoButton = new HistoryActionButton(isUndo: true)
            {
                Size = new Size(26, 26),
                Margin = new Padding(1, 2, 1, 2),
                AccessibleName = translate("Undo (Ctrl+Z)"),
                TabStop = false,
                Enabled = false,
            };
            _undoButton.Click += (_, _) => UndoRequested?.Invoke();
            _tips.SetToolTip(_undoButton, translate("Undo (Ctrl+Z)"));
            row.Controls.Add(_undoButton);

            _redoButton = new HistoryActionButton(isUndo: false)
            {
                Size = new Size(26, 26),
                Margin = new Padding(1, 2, 1, 2),
                AccessibleName = translate("Redo (Ctrl+Y)"),
                TabStop = false,
                Enabled = false,
            };
            _redoButton.Click += (_, _) => RedoRequested?.Invoke();
            _tips.SetToolTip(_redoButton, translate("Redo (Ctrl+Y)"));
            row.Controls.Add(_redoButton);
            row.Controls.Add(Separ());

            Button cancel = new CommandButton { Text = translate("Cancel") };
            cancel.Click += (_, _) => CancelRequested?.Invoke();
            row.Controls.Add(cancel);
            Button clear = new CommandButton { Text = translate("Clear") };
            clear.Click += (_, _) => ClearRequested?.Invoke();
            row.Controls.Add(clear);
            Button ok = new OkButton { Text = translate("OK") };
            ok.Click += (_, _) => OkRequested?.Invoke();
            row.Controls.Add(ok);
            _ok = ok;
            Button help = ContextHelpUi.Button(this);
            // Match the toolbar's flat chrome and compact height (CYRFLP-0435); leave BackColor/ForeColor
            // inherited so ThemeApply keeps high-contrast colours systemic and BorderColor visible.
            help.FlatStyle = FlatStyle.Flat;
            help.UseVisualStyleBackColor = false;
            help.FlatAppearance.BorderColor = ThemePalette.Light.Border;
            help.Margin = new Padding(3, 2, 1, 2);
            int helpEdge = HelpButtonEdge(UiMetrics.Pointer);
            help.Size = new Size(helpEdge, helpEdge);
            help.Click += (_, _) => HelpAction?.Invoke();
            row.Controls.Add(help);
            _help = help;

            _tips.SetToolTip(cancel, translate("Discard the capture; nothing is put on the clipboard."));
            _tips.SetToolTip(clear, translate("Remove everything drawn; the frozen picture stays."));
            _tips.SetToolTip(ok, translate("Put the picture with the drawings on the clipboard."));

            foreach (Control child in row.Controls)
            {
                // Anchor without Top/Bottom so FlowLayoutPanel vertically centres every row item on one midline.
                child.Anchor = AnchorStyles.Left;
                if (child is SeparatorBar) continue;
                child.GotFocus += (_, _) => SetActiveNav(child);
                _navItems.Add(child);
            }
            SetActiveNav(_tools.TryGetValue(_tool, out ToolButton? toolButton) ? toolButton : _navItems[0]);

            PickTool(_tool, raise: false);
            PickStrokePreset(_strokePreset, raise: false);
            PickColor(AnnotationPalette.IndexOf(_ink), raise: false);
        }

        public RedactionMode RedactionMode => _redactionMode;
        public AnnotationStrokePreset StrokePreset => _strokePreset;
        public ThemePalette CurrentPalette => _chrome;

        public void SetHistoryState(bool canUndo, bool canRedo)
        {
            _undoButton.Enabled = canUndo;
            _redoButton.Enabled = canRedo;
            _undoButton.ApplyChrome(_chrome);
            _redoButton.ApplyChrome(_chrome);
        }

        private void SetActiveNav(Control target)
        {
            foreach (Control item in _navItems)
                item.TabStop = ReferenceEquals(item, target);
        }

        /// <summary>BUTTONS section 4 rule 6: one tab stop on the toolbar and arrow navigation across its items (and wrapped rows).</summary>
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (base.ProcessCmdKey(ref msg, keyData)) return true;
            if (keyData == (Keys.Control | Keys.Z))
            {
                UndoRequested?.Invoke();
                return true;
            }
            if (keyData == (Keys.Control | Keys.Y) || keyData == (Keys.Control | Keys.Shift | Keys.Z))
            {
                RedoRequested?.Invoke();
                return true;
            }
            if (keyData == Keys.Escape)
            {
                CancelRequested?.Invoke();
                return true;
            }
            if (keyData != Keys.Left && keyData != Keys.Right && keyData != Keys.Up
                && keyData != Keys.Down && keyData != Keys.Home && keyData != Keys.End)
                return false;

            var items = new List<Control>();
            foreach (Control item in _navItems)
                if (item.Visible && item.Enabled) items.Add(item);
            if (items.Count == 0) return false;

            int current = items.FindIndex(item => item.Focused);
            if (current < 0) current = items.FindIndex(item => item.TabStop);
            if (current < 0) current = 0;

            bool rtl = RightToLeft == RightToLeft.Yes;
            int next = current;
            if (keyData == Keys.Home) next = 0;
            else if (keyData == Keys.End) next = items.Count - 1;
            else if (keyData == Keys.Left || keyData == Keys.Right)
            {
                int step = (keyData == Keys.Right) ^ rtl ? 1 : -1;
                next = (current + step + items.Count) % items.Count;
            }
            else
            {
                int direction = keyData == Keys.Down ? 1 : -1;
                next = VerticalNavNeighbor(items, current, direction);
            }

            Control destination = items[next];
            SetActiveNav(destination);
            destination.Focus();
            return true;
        }

        private static int VerticalNavNeighbor(List<Control> items, int current, int direction)
        {
            Control origin = items[current];
            int originX = origin.Left + origin.Width / 2;
            int bestIndex = -1;
            int bestRowDist = int.MaxValue;
            int bestXDist = int.MaxValue;

            for (int i = 0; i < items.Count; i++)
            {
                if (i == current) continue;
                int dy = (items[i].Top - origin.Top) * direction;
                if (dy <= 4) continue;
                int dx = Math.Abs(items[i].Left + items[i].Width / 2 - originX);
                if (dy < bestRowDist - 4 || (Math.Abs(dy - bestRowDist) <= 4 && dx < bestXDist))
                {
                    bestIndex = i;
                    bestRowDist = dy;
                    bestXDist = dx;
                }
            }
            if (bestIndex >= 0) return bestIndex;
            return (current + direction + items.Count) % items.Count;
        }

        private readonly ToolTip _tips = new ToolTip();

        private ToolButton MakeToolButton(AnnotationTool tool)
        {
            var button = new ToolButton
            {
                Tool = tool,
                RedactionMode = _redactionMode,
                AutoCheck = false,
                Size = new Size(28, 26),
                Margin = new Padding(1, 2, 1, 2),
                TabStop = false,
            };
            string name = ToolName(tool, _redactionMode, _translate);
            button.AccessibleName = name;
            _tips.SetToolTip(button, name);
            button.Click += (_, _) =>
            {
                if (tool == AnnotationTool.Redact && _tool == AnnotationTool.Redact)
                    ToggleRedactionMode();
                else
                    PickTool(tool, raise: true);
            };
            if (tool == AnnotationTool.Redact)
            {
                button.MouseUp += (_, e) =>
                {
                    if (e.Button != MouseButtons.Right) return;
                    ToggleRedactionMode();
                    if (_tool != AnnotationTool.Redact)
                        PickTool(AnnotationTool.Redact, raise: true);
                };
            }
            return button;
        }

        private StrokeButton MakeStrokeButton(AnnotationStrokePreset preset)
        {
            var button = new StrokeButton
            {
                Preset = preset,
                AutoCheck = false,
                Size = new Size(22, 26),
                Margin = new Padding(1, 2, 1, 2),
                TabStop = false,
            };
            string name = StrokePresetName(preset, _translate);
            button.AccessibleName = name;
            _tips.SetToolTip(button, name);
            button.Click += (_, _) => PickStrokePreset(preset, raise: true);
            return button;
        }

        /// <summary>The tool's words - the tooltip and the accessible name are the same sentence.</summary>
        public static string ToolName(AnnotationTool tool, Func<string, string> translate)
            => ToolName(tool, RedactionMode.Pixelate, translate);

        public static string ToolName(AnnotationTool tool, RedactionMode redactionMode, Func<string, string> translate)
        {
            switch (tool)
            {
                case AnnotationTool.Ellipse: return translate("Draw an oval");
                case AnnotationTool.FilledEllipse: return translate("Draw a filled oval");
                case AnnotationTool.Rectangle: return translate("Draw a rectangle");
                case AnnotationTool.FilledRectangle: return translate("Draw a filled rectangle");
                case AnnotationTool.Line: return translate("Draw a line");
                case AnnotationTool.Arrow: return translate("Draw an arrow");
                case AnnotationTool.Freehand: return translate("Draw freehand");
                case AnnotationTool.Highlighter: return translate("Highlight with a translucent marker");
                case AnnotationTool.Redact:
                    return redactionMode == RedactionMode.Blur
                        ? translate("Redact area (blur) - click again to switch to pixelate")
                        : translate("Redact area (pixelate) - click again to switch to blur");
                case AnnotationTool.Text: return translate("Add a text callout");
                case AnnotationTool.StepBadge: return translate("Place a numbered step badge");
                case AnnotationTool.Eraser: return translate("Erase drawn shapes");
                default: return tool.ToString();
            }
        }

        public static string StrokePresetName(AnnotationStrokePreset preset, Func<string, string> translate)
        {
            switch (preset)
            {
                case AnnotationStrokePreset.Thin: return translate("Thin stroke");
                case AnnotationStrokePreset.Medium: return translate("Medium stroke");
                case AnnotationStrokePreset.Thick: return translate("Thick stroke");
                default: return preset.ToString();
            }
        }

        private void ToggleRedactionMode()
        {
            _redactionMode = _redactionMode == RedactionMode.Pixelate
                ? RedactionMode.Blur
                : RedactionMode.Pixelate;
            if (_tools.TryGetValue(AnnotationTool.Redact, out ToolButton? button))
            {
                button.RedactionMode = _redactionMode;
                string name = ToolName(AnnotationTool.Redact, _redactionMode, _translate);
                button.AccessibleName = name;
                _tips.SetToolTip(button, name);
                button.Invalidate();
            }
            RedactionModeChanged?.Invoke(_redactionMode);
        }

        private void PickTool(AnnotationTool tool, bool raise)
        {
            _tool = tool;
            foreach (KeyValuePair<AnnotationTool, ToolButton> pair in _tools)
            {
                // A pressed tool carries the ink so the active tool and colour are one visible choice;
                // each button repaints itself from the palette in force.
                pair.Value.Selected = pair.Key == tool;
                pair.Value.Checked = pair.Key == tool;
                pair.Value.ApplyChrome(_chrome);
            }
            if (raise) ToolChanged?.Invoke(tool);
        }

        private void PickStrokePreset(AnnotationStrokePreset preset, bool raise)
        {
            _strokePreset = preset;
            foreach (KeyValuePair<AnnotationStrokePreset, StrokeButton> pair in _strokes)
            {
                pair.Value.Selected = pair.Key == preset;
                pair.Value.Checked = pair.Key == preset;
                pair.Value.ApplyChrome(_chrome);
            }
            if (raise) StrokePresetChanged?.Invoke(preset);
        }

        private void PickColor(int index, bool raise = true)
        {
            _ink = AnnotationPalette.Swatches[index];
            for (int i = 0; i < _swatches.Count; i++)
            {
                // The selected swatch carries a ring in the chrome's text ink, so the selection is
                // visible whatever the swatch's own colour.
                _swatches[i].Selected = i == index;
                _swatches[i].Ring = _chrome.TextPrimary;
                _swatches[i].Invalidate();
            }
            if (raise) ColorChanged?.Invoke(_ink);
        }

        /// <summary>Show beside the pointer, clamped fully into the pointer's monitor (S0071 6.4).</summary>
        public void PlaceNear(Point pointerPhysical)
        {
            Point target = new Point(pointerPhysical.X + 16, pointerPhysical.Y + 16);
            Rectangle monitor;
            try { monitor = Screen.FromPoint(pointerPhysical).Bounds; }
            catch { monitor = Screen.PrimaryScreen!.Bounds; }
            var area = new Rectangle(target, Size);
            area.X = Math.Max(monitor.X, Math.Min(area.X, monitor.Right - Size.Width));
            area.Y = Math.Max(monitor.Y, Math.Min(area.Y, monitor.Bottom - Size.Height));
            Bounds = area;
        }

        /// <summary>Drag by any non-button part: the row's background and the separators.</summary>
        private void BeginDrag(object? sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            _dragging = true;
            _dragAnchor = e.Location;
        }

        private void Drag(object? sender, MouseEventArgs e)
        {
            if (!_dragging) return;
            Point screen = PointToScreen(e.Location);
            Location = new Point(screen.X - _dragAnchor.X, screen.Y - _dragAnchor.Y);
        }

        private void EndDrag(object? sender, MouseEventArgs e) => _dragging = false;

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            base.OnPaintBackground(e);
            // The 1px border in a theme ink role - "noticeable, framed" (S0071 6.4).
            using var pen = new Pen(_chrome.Border);
            e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Invalidate();
        }

        /// <summary>
        /// The theme walk applied a palette: remember it for the border and the user-action repaints.
        /// The themed children are <c>IThemeAware</c> themselves and are recoloured by the walk when it
        /// reaches each of them - this form-level pass deliberately touches nobody else, so a child's
        /// "built" record is always what its constructor made.
        /// </summary>
        public void ApplyTheme(ThemePalette palette)
        {
            _chrome = palette;
            Invalidate();
        }

        private int HelpButtonEdge(UiMetrics metrics)
            => Math.Max(metrics.Touch ? metrics.Target : metrics.Logical(26), _ok.PreferredSize.Height);

        /// <summary>
        /// The size profile reaches the fixed-size parts too (S0076, UI-SIZING section 2): the captioned commands
        /// follow the window font in the base class, the tools, strokes, swatches, history buttons and dividers
        /// follow the interface scale here. The help button matches the compact toolbar height in the pointer
        /// profile, takes the touch target in the touch profile, and is never lower than the captioned commands
        /// beside it (which carry the text scale).
        /// </summary>
        protected override void OnUiProfileApplied(UiMetrics metrics)
        {
            base.OnUiProfileApplied(metrics);
            SuspendLayout();
            try
            {
                foreach (ToolButton tool in _tools.Values) tool.Size = new Size(metrics.Logical(28), metrics.Logical(26));
                foreach (StrokeButton stroke in _strokes.Values) stroke.Size = new Size(metrics.Logical(22), metrics.Logical(26));
                _undoButton.Size = new Size(metrics.Logical(26), metrics.Logical(26));
                _redoButton.Size = new Size(metrics.Logical(26), metrics.Logical(26));
                foreach (SwatchButton swatch in _swatches) swatch.Size = new Size(metrics.Logical(22), metrics.Logical(22));
                foreach (SeparatorBar bar in _separators) bar.Height = metrics.Logical(26);
                int edge = HelpButtonEdge(metrics);
                _help.Size = new Size(edge, edge);
            }
            finally { ResumeLayout(true); }
        }

        /// <summary>A shape tool: a check box drawn as a button, pressed while it is the active tool.</summary>
        private sealed class ToolButton : CheckBox, IThemeAware
        {
            public ToolButton()
            {
                Appearance = Appearance.Button;
                FlatStyle = FlatStyle.Flat;
                UseVisualStyleBackColor = false;
                // The built face: the design-time default the walk records.
                BackColor = ThemePalette.Light.Control;
                ForeColor = ThemePalette.Light.TextPrimary;
                FlatAppearance.BorderColor = ThemePalette.Light.Border;
            }

            public AnnotationTool Tool { get; set; }
            public RedactionMode RedactionMode { get; set; }
            public bool Selected { get; set; }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                Rectangle box = ClientRectangle;
                // 6 of the ordinary 26 px: the picture keeps its proportion at every interface size.
                int margin = Math.Max(2, (int)Math.Round(ClientSize.Height * 6 / 26.0));
                box.Inflate(-margin, -margin);
                AnnotationToolGlyph.Draw(e.Graphics, Tool, box, ForeColor, RedactionMode);
            }

            public void ApplyTheme(ThemePalette palette) => ApplyChrome(palette);

            public void ApplyChrome(ThemePalette palette)
            {
                BackColor = Selected ? palette.SurfaceSelected : palette.Control;
                ForeColor = palette.TextPrimary;
                FlatAppearance.BorderColor = palette.Border;
                Invalidate();
            }
        }

        /// <summary>A stroke-width preset button: thin, medium, or thick.</summary>
        private sealed class StrokeButton : CheckBox, IThemeAware
        {
            public StrokeButton()
            {
                Appearance = Appearance.Button;
                FlatStyle = FlatStyle.Flat;
                UseVisualStyleBackColor = false;
                BackColor = ThemePalette.Light.Control;
                ForeColor = ThemePalette.Light.TextPrimary;
                FlatAppearance.BorderColor = ThemePalette.Light.Border;
            }

            public AnnotationStrokePreset Preset { get; set; }
            public bool Selected { get; set; }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                Rectangle box = ClientRectangle;
                int marginX = Math.Max(2, (int)Math.Round(ClientSize.Width * 4 / 22.0));
                int marginY = Math.Max(2, (int)Math.Round(ClientSize.Height * 6 / 26.0));
                box.Inflate(-marginX, -marginY);
                AnnotationToolGlyph.DrawStrokePreset(e.Graphics, Preset, box, ForeColor);
            }

            public void ApplyTheme(ThemePalette palette) => ApplyChrome(palette);

            public void ApplyChrome(ThemePalette palette)
            {
                BackColor = Selected ? palette.SurfaceSelected : palette.Control;
                ForeColor = palette.TextPrimary;
                FlatAppearance.BorderColor = palette.Border;
                Invalidate();
            }
        }

        /// <summary>Undo or Redo action button with disabled state tracking in all themes.</summary>
        private sealed class HistoryActionButton : Button, IThemeAware
        {
            private readonly bool _isUndo;
            private ThemePalette _palette = ThemePalette.Light;

            public HistoryActionButton(bool isUndo)
            {
                _isUndo = isUndo;
                FlatStyle = FlatStyle.Flat;
                UseVisualStyleBackColor = false;
                BackColor = ThemePalette.Light.Control;
                ForeColor = ThemePalette.Light.TextDisabled;
                FlatAppearance.BorderColor = ThemePalette.Light.Border;
            }

            protected override void OnEnabledChanged(EventArgs e)
            {
                base.OnEnabledChanged(e);
                ApplyChrome(_palette);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                Rectangle box = ClientRectangle;
                int margin = Math.Max(2, (int)Math.Round(ClientSize.Height * 6 / 26.0));
                box.Inflate(-margin, -margin);
                if (_isUndo)
                    AnnotationToolGlyph.DrawUndo(e.Graphics, box, ForeColor);
                else
                    AnnotationToolGlyph.DrawRedo(e.Graphics, box, ForeColor);
            }

            public void ApplyTheme(ThemePalette palette)
            {
                _palette = palette;
                ApplyChrome(palette);
            }

            public void ApplyChrome(ThemePalette palette)
            {
                _palette = palette;
                BackColor = palette.Control;
                ForeColor = Enabled ? palette.TextPrimary : palette.TextDisabled;
                FlatAppearance.BorderColor = palette.Border;
                Invalidate();
            }
        }

        /// <summary>The row's thin divider; a BackColour the dark walk accepts (ControlHover, not Border).</summary>
        private sealed class SeparatorBar : Label, IThemeAware
        {
            public SeparatorBar()
            {
                AutoSize = false;
                BackColor = ThemePalette.Light.ControlHover;
            }

            public void ApplyTheme(ThemePalette palette)
            {
                BackColor = palette.ControlHover;
                Invalidate();
            }
        }

        /// <summary>Cancel / Clear: plain flat buttons the theme walk dresses itself (no explicit colour).</summary>
        private sealed class CommandButton : Button
        {
            public CommandButton()
            {
                FlatStyle = FlatStyle.Flat;
                AutoSize = true;
                AutoSizeMode = AutoSizeMode.GrowAndShrink;
                Margin = new Padding(3, 2, 1, 2);
                Padding = new Padding(6, 2, 6, 2);
            }
        }

        /// <summary>OK: the affirmative answer's accent face, built in Light and re-read per palette.</summary>
        private sealed class OkButton : Button, IThemeAware
        {
            public OkButton()
            {
                FlatStyle = FlatStyle.Flat;
                AutoSize = true;
                AutoSizeMode = AutoSizeMode.GrowAndShrink;
                Margin = new Padding(3, 2, 1, 2);
                Padding = new Padding(6, 2, 6, 2);
                BackColor = ThemePalette.Light.Accent;
                ForeColor = ThemePalette.Light.AccentInk;
                FlatAppearance.BorderColor = ThemePalette.Light.Accent;
            }

            public void ApplyTheme(ThemePalette palette)
            {
                BackColor = palette.Accent;
                ForeColor = palette.AccentInk;
                FlatAppearance.BorderColor = palette.Accent;
                Invalidate();
            }
        }

        /// <summary>
        /// One palette swatch: a button whose face is the fixed content ink, painted - never carried
        /// in a control property, so the theme walk has nothing to miss and high contrast keeps the
        /// swatches (S0071 6.4, the LAYOUT-PALETTE precedent).
        /// </summary>
        private sealed class SwatchButton : Button
        {
            public SwatchButton(Color ink)
            {
                Ink = ink;
                FlatStyle = FlatStyle.Flat;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint
                    | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            }

            public Color Ink { get; }
            public bool Selected { get; set; }
            public Color Ring { get; set; } = ThemePalette.Light.TextPrimary;

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                Rectangle square = ClientRectangle;
                square.Inflate(-3, -3);
                using (var brush = new SolidBrush(Ink))
                    e.Graphics.FillRectangle(brush, square);
                if (Selected)
                    using (var ring = new Pen(Ring, 2f))
                        e.Graphics.DrawRectangle(ring, ClientRectangle.X + 1, ClientRectangle.Y + 1,
                            ClientRectangle.Width - 3, ClientRectangle.Height - 3);
            }
        }
    }
}
