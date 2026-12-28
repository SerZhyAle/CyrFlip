#if NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace CyrFlip
{
    /// <summary>
    /// Edits one source-layout → target-layout conversion and its global shortcut.
    ///
    /// Laid out by a <see cref="TableLayoutPanel"/> inside an auto-sizing form rather than by pixel
    /// coordinates: the captions are translated into 13 languages and the whole thing is drawn at
    /// whatever the display scaling makes of the UI font, so any fixed geometry ends up cutting a
    /// button caption in half. Everything here sizes to its content.
    /// </summary>
    internal sealed class LayoutConversionDialog : ThemedForm
    {
        private readonly ComboBox _source = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly Label _hotkey = new Label
        {
            AutoSize = true, BorderStyle = BorderStyle.FixedSingle, BackColor = ThemePalette.Light.SurfaceRaised,
            TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(6, 5, 6, 5),
        };
        private readonly ComboBox _target = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly string _uiLanguage;
        // The script font for hi/bn/zh; WinForms never disposes a font assigned to a control (ST-5).
        private Font? _ownFont;

        public LayoutConversionProfile? Profile { get; private set; }

        public LayoutConversionDialog(List<InputLayouts.Installed> layouts, LayoutConversionProfile? existing, string uiLanguage)
        {
            HelpLanguage = uiLanguage;
            _uiLanguage = uiLanguage;
            Text = T(existing == null ? "New layout conversion" : "Edit layout conversion");
            FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false;
            AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
            ApplyScript(uiLanguage);

            foreach (InputLayouts.Installed layout in layouts)
            {
                string label = layout.LanguageName + (layout.DisplayName.Length > 0 ? " - " + layout.DisplayName : "") + "  (" + layout.Klid + ")";
                _source.Items.Add(new LayoutItem(layout.Klid, label)); _target.Items.Add(new LayoutItem(layout.Klid, label));
            }
            // A row whose layout has since been uninstalled keeps it, marked, instead of silently
            // turning into "<first layout> ⇄ .." when only the chord is edited (ticket S0007, DL-4).
            AddMissing(existing?.SourceKlid); AddMissing(existing?.TargetKlid);
            _source.Width = _target.Width = ComboWidth();
            SelectKlid(_source, existing?.SourceKlid, excludeKlid: existing?.TargetKlid);
            SelectKlid(_target, existing?.TargetKlid, excludeKlid: (_source.SelectedItem as LayoutItem)?.Klid);
            _hotkey.Text = existing?.Hotkey ?? T("Not assigned");
            _hotkey.MinimumSize = new Size(TextWidth(HotkeyDialog.LongestChord), 0); // the longest chord we can produce

            var set = new Button { Text = T("Assign..."), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(8, 3, 3, 3) };
            set.Click += (_, _) => SetHotkey();
            ButtonGlyphs.Attach(set, AppGlyphs.Edit);

            var ok = ButtonGlyphs.Answer(new Button { Text = T("OK"), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(TextWidth("Cancel"), 0), DialogResult = DialogResult.OK });
            ok.Click += (_, _) => BuildProfile(existing);
            var cancel = ButtonGlyphs.Answer(new Button { Text = T("Cancel"), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(TextWidth("Cancel"), 0), DialogResult = DialogResult.Cancel });

            // RightToLeft flow, so the first control added sits rightmost - and WinForms mirrors the whole
            // thing for Arabic and Urdu, which puts OK on the left, as those UIs expect.
            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, Margin = new Padding(0, 12, 0, 0) };
            buttons.Controls.Add(cancel); buttons.Controls.Add(ok);

            var grid = new TableLayoutPanel
            {
                ColumnCount = 3, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill, Padding = new Padding(12),
            };
            grid.Controls.Add(Caption(T("From layout:")), 0, 0);
            grid.Controls.Add(_source, 1, 0); grid.SetColumnSpan(_source, 2);
            grid.Controls.Add(Caption(T("To layout:")), 0, 1);
            grid.Controls.Add(_target, 1, 1); grid.SetColumnSpan(_target, 2);
            grid.Controls.Add(Caption(T("Hotkey:")), 0, 2);
            grid.Controls.Add(_hotkey, 1, 2);
            grid.Controls.Add(set, 2, 2);
            grid.Controls.Add(buttons, 0, 3); grid.SetColumnSpan(buttons, 3);
            Controls.Add(grid);

            AcceptButton = ok; CancelButton = cancel;
        }

        private string T(string en) => Localization.Translate(_uiLanguage, en);

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) _ownFont?.Dispose();
        }

        /// <summary>A stored KLID no longer installed: appended to both lists as "PL (не установлена)".</summary>
        private void AddMissing(string? klid)
        {
            if (string.IsNullOrEmpty(klid)) return;
            foreach (object item in _source.Items)
                if (((LayoutItem)item).Klid.Equals(klid, StringComparison.OrdinalIgnoreCase)) return;
            string code = WorldLayouts.CodeForKlid(klid!);
            string label = (code.Length > 0 ? code : klid) + " " + T("(not installed)") + "  (" + klid + ")";
            _source.Items.Add(new LayoutItem(klid!, label)); _target.Items.Add(new LayoutItem(klid!, label));
        }

        /// <summary>Mirrors for Arabic/Urdu and picks a font that can draw the script - as the settings window does.</summary>
        private void ApplyScript(string uiLanguage)
        {
            HelpLanguage = uiLanguage;
            if (Localization.IsRightToLeft(uiLanguage)) { RightToLeft = RightToLeft.Yes; RightToLeftLayout = true; }
            string? family = Localization.FontFamily(uiLanguage);
            if (family == null) return;
            try { Font = _ownFont = new Font(family, Font.SizeInPoints); }
            catch { /* the font is missing on this machine - keep the default */ }
        }

        private static Label Caption(string text)
            => new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 10, 3) };

        private int TextWidth(string text) => TextRenderer.MeasureText(text, Font).Width + 16;

        /// <summary>
        /// Wide enough for the longest layout name in the list, within reason: these names come from
        /// Windows and can be long ("Английский (Соединённые Штаты) — США-международная"), but a dialog
        /// wider than the screen helps nobody, so past the cap the combo scrolls instead.
        /// </summary>
        private int ComboWidth()
        {
            int width = TextWidth("English (United States) - US  (00000409)");
            foreach (object item in _source.Items)
                width = Math.Max(width, TextWidth(item.ToString() ?? "") + SystemInformation.VerticalScrollBarWidth);
            return Math.Min(width, TextWidth(new string('W', 46)));
        }

        private static void SelectKlid(ComboBox combo, string? klid, string? excludeKlid = null)
        {
            if (!string.IsNullOrEmpty(klid))
            {
                for (int i = 0; i < combo.Items.Count; i++)
                    if (((LayoutItem)combo.Items[i]).Klid.Equals(klid, StringComparison.OrdinalIgnoreCase)) { combo.SelectedIndex = i; return; }
            }
            if (!string.IsNullOrEmpty(excludeKlid))
            {
                for (int i = 0; i < combo.Items.Count; i++)
                    if (!((LayoutItem)combo.Items[i]).Klid.Equals(excludeKlid, StringComparison.OrdinalIgnoreCase)) { combo.SelectedIndex = i; return; }
            }
            if (combo.Items.Count > 0) combo.SelectedIndex = 0;
        }

        private void SetHotkey()
        {
            using var dialog = new HotkeyDialog(_hotkey.Text, T("Conversion shortcut"), _uiLanguage);
            if (dialog.ShowDialog(this) == DialogResult.OK && dialog.CapturedHotkey != null) _hotkey.Text = dialog.CapturedHotkey;
        }

        private void BuildProfile(LayoutConversionProfile? existing)
        {
            if (!(_source.SelectedItem is LayoutItem source) || !(_target.SelectedItem is LayoutItem target))
            {
                DialogResult = DialogResult.None;
                return;
            }
            // Every refused OK says why; it used to do nothing, silently (DL-4).
            if (!Hotkey.TryParse(_hotkey.Text, out _))
            {
                ConfirmDialog.Show(this, _uiLanguage, T("Set a shortcut first."),
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                DialogResult = DialogResult.None;
                return;
            }

            // Converting a layout into itself would spend a clipboard round trip to change nothing.
            if (string.Equals(source.Klid, target.Klid, StringComparison.OrdinalIgnoreCase))
            {
                ConfirmDialog.Show(this, _uiLanguage, T("The source and target layouts must be different."),
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                DialogResult = DialogResult.None;
                return;
            }

            Profile = new LayoutConversionProfile { Id = existing?.Id ?? Guid.NewGuid().ToString("N"), SourceKlid = source.Klid, TargetKlid = target.Klid, Hotkey = _hotkey.Text, Enabled = existing?.Enabled ?? true };
        }

        private sealed class LayoutItem { public readonly string Klid, Label; public LayoutItem(string klid, string label) { Klid = klid; Label = label; } public override string ToString() => Label; }
    }
}
#else
using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace CyrFlip
{
    /// <summary>
    /// Thin <c>net10.0-windows</c> facade delegating <see cref="LayoutConversionDialog"/> to
    /// <see cref="Modern.Ui.LayoutConversionDialogSpec"/> on <c>Sza.UiKit</c>.
    /// </summary>
    internal sealed class LayoutConversionDialog : IDisposable
    {
        private readonly List<InputLayouts.Installed> _layouts;
        private readonly LayoutConversionProfile? _existing;
        private readonly string _uiLanguage;

        public LayoutConversionProfile? Profile { get; private set; }

        public LayoutConversionDialog(List<InputLayouts.Installed> layouts, LayoutConversionProfile? existing, string uiLanguage)
        {
            _layouts = layouts;
            _existing = existing;
            _uiLanguage = uiLanguage;
        }

        public DialogResult ShowDialog() => ShowDialog(null);

        public DialogResult ShowDialog(IWin32Window? owner)
        {
            Profile = Modern.Ui.LayoutConversionDialogSpec.Show(
                Modern.Host.KitBootstrap.OwnerHandle(owner), _layouts, _existing, _uiLanguage);
            return Profile != null ? DialogResult.OK : DialogResult.Cancel;
        }

        public void Dispose() { }
    }
}
#endif
