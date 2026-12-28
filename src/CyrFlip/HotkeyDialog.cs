#if NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace CyrFlip
{
    /// <summary>
    /// Modal dialog that captures a new hotkey combination from the user.
    /// Requires at least one modifier key (Ctrl / Shift / Alt) plus a trigger key.
    ///
    /// Sizes itself to its content (see <see cref="LayoutConversionDialog"/> for why): the hint is
    /// translated into 13 languages and the whole dialog is drawn at whatever the display scaling makes
    /// of the UI font, so fixed geometry clips captions.
    /// </summary>
    internal sealed class HotkeyDialog : ThemedForm
    {
        private readonly Label _hintLabel;
        private readonly Label _previewLabel;
        // Says why a chord was refused (HotkeyRules); empty and collapsed otherwise.
        private readonly Label _reasonLabel;
        private readonly TableLayoutPanel _layout;
        private readonly string _uiLanguage;
        private readonly Button _okButton;
        private readonly Button _cancelButton;
        // WinForms never disposes a font that was assigned to a control, so the one we build here is
        // ours to release - otherwise every trip through the dialog leaves a GDI font behind.
        private readonly Font _previewFont;
        // The script font for hi/bn/zh, assigned to the form - equally ours to release (ST-5).
        private readonly Font? _ownFont;

        /// <summary>
        /// The widest chord of the everyday vocabulary (three modifiers and the longest classic key
        /// name): what the chord columns of the settings tables and the row dialogs are aligned to. A
        /// chord label autosizes, so one of the admitted triggers shown in a row only grows that row.
        /// </summary>
        internal const string LongestChord = "Ctrl+Shift+Alt+Backspace";

        /// <summary>
        /// The widest chord the capture can produce since the admitted trigger families (S0116, INPUT-CHORD
        /// 0.4): three modifiers and the longest canonical name. The capture preview is measured for it,
        /// since its label does not autosize (DL-5).
        /// </summary>
        internal const string LongestAdmittedChord = "Ctrl+Shift+Alt+MediaTrackPrevious";

        private bool _ctrl, _shift, _alt;
        private string _keyName = "";
        private bool _captured;

        /// <summary>The hotkey string (e.g. "Ctrl+Shift+F12") if the user confirmed, else null.</summary>
        public string? CapturedHotkey { get; private set; }

        public HotkeyDialog(string currentHotkey, string title = "Set hotkey", string uiLanguage = "English")
        {
            HelpLanguage = uiLanguage;
            Text = title;
            _uiLanguage = uiLanguage;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            KeyPreview = true;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            if (Localization.IsRightToLeft(uiLanguage)) { RightToLeft = RightToLeft.Yes; RightToLeftLayout = true; }
            string? family = Localization.FontFamily(uiLanguage);
            if (family != null)
            {
                try { Font = _ownFont = new Font(family, Font.SizeInPoints); }
                catch { /* the font is missing on this machine - keep the default */ }
            }

            _hintLabel = new Label
            {
                Text = Localization.Translate(uiLanguage, "New shortcut (a modifier is required):"),
                AutoSize = true,
                MaximumSize = new Size(TextWidth(new string('W', 34)), 0), // wrap rather than widen without limit
                Margin = new Padding(3, 3, 3, 8),
            };

            // Derived from the dialog's own font, not from a hard-coded family: the chord is shown large
            // and bold, but in the family the current language needs (Devanagari, Bengali, Chinese).
            Font previewFont = _previewFont = new Font(Font.FontFamily, Font.SizeInPoints * 1.4f, FontStyle.Bold);
            _previewLabel = new Label
            {
                Text = currentHotkey,
                AutoSize = false,
                Dock = DockStyle.Fill,
                Height = previewFont.Height + 12,
                // Measured with the font it is drawn in (1.4x bold), and for the longest chord the
                // capture can produce - a regular-font measure clipped it (ticket S0007, DL-5).
                MinimumSize = new Size(TextRenderer.MeasureText(LongestAdmittedChord, previewFont).Width + 16, 0),
                Font = previewFont,
                TextAlign = ContentAlignment.MiddleCenter,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = ThemePalette.Light.SurfaceRaised,
            };

            _reasonLabel = new Label
            {
                Text = "",
                AutoSize = true,
                MaximumSize = new Size(TextWidth(new string('W', 34)), 0),
                ForeColor = ThemePalette.Light.Danger,
                Margin = new Padding(3, 6, 3, 0),
            };

            _okButton = Command(Localization.Translate(uiLanguage, "OK"), DialogResult.OK);
            _okButton.Enabled = false;
            _cancelButton = Command(Localization.Translate(uiLanguage, "Cancel"), DialogResult.Cancel);

            // RightToLeft flow puts the first control added on the right; WinForms mirrors it for RTL UIs.
            var buttons = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft, AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill,
                Margin = new Padding(0, 12, 0, 0),
            };
            buttons.Controls.Add(_cancelButton);
            buttons.Controls.Add(_okButton);

            var layout = _layout = new TableLayoutPanel
            {
                ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill, Padding = new Padding(12),
            };
            layout.Controls.Add(_hintLabel, 0, 0);
            layout.Controls.Add(_previewLabel, 0, 1);
            layout.Controls.Add(buttons, 0, 3);

            AcceptButton = _okButton;
            CancelButton = _cancelButton;
            Controls.Add(layout);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing); // frees the control tree, but not the font we handed the label
            if (disposing)
            {
                _previewFont.Dispose();
                _ownFont?.Dispose();
                if (_reasonLabel.Parent == null) _reasonLabel.Dispose(); // outside the tree while silent
            }
        }

        /// <summary>
        /// The refusal line joins the layout only while it has something to say - out of the
        /// control tree, not merely hidden, so the layout guard (DialogLayoutTests) measures only
        /// what is actually laid out.
        /// </summary>
        private void ShowReason(string reason)
        {
            _reasonLabel.Text = reason;
            bool shown = _reasonLabel.Parent != null;
            if (reason.Length > 0 && !shown) _layout.Controls.Add(_reasonLabel, 0, 2);
            else if (reason.Length == 0 && shown) _layout.Controls.Remove(_reasonLabel);
        }

        private Button Command(string text, DialogResult result) => ButtonGlyphs.Answer(new Button
        {
            Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(TextWidth("Cancel"), 0), DialogResult = result,
        });

        private int TextWidth(string text) => TextRenderer.MeasureText(text, Font).Width + 16;

        protected override void OnKeyDown(KeyEventArgs e)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;

            // Pure modifier press: update preview but don't confirm yet.
            if (IsModifierOnly(e.KeyCode))
            {
                string mods = FormatModifiers(e.Control, e.Shift, e.Alt);
                _previewLabel.Text = mods.Length > 0 ? mods + "+..." : "...";
                return;
            }

            // Esc with no modifiers = cancel.
            if (e.KeyCode == Keys.Escape && !e.Control && !e.Shift && !e.Alt)
            {
                DialogResult = DialogResult.Cancel;
                Close();
                return;
            }

            // Require at least one modifier.
            if (!e.Control && !e.Shift && !e.Alt)
                return;

            string keyName;
            if (Hotkey.TriggerVk((int)e.KeyCode, _lastKeyExtended) == Hotkey.VK_NUMPAD_ENTER)
                keyName = "NumpadEnter";
            else if (!TryGetKeyName(e.KeyCode, out keyName))
                return;

            // TryParse is the round trip every setter makes; a name it did not know once turned a
            // captured Ctrl+Shift+PageUp into Ctrl+Shift+F12 (ticket S0004, KC-2). The key-name
            // round-trip test keeps this branch unreachable.
            string display = BuildDisplay(e.Control, e.Shift, e.Alt, keyName);
            if (!Hotkey.TryParse(display, out Hotkey chord))
                return;
            _previewLabel.Text = display;

            // A chord that would eat typing is shown, explained and not accepted (KC-5).
            string reason = HotkeyRules.Describe(HotkeyRules.Check(chord), _uiLanguage);
            ShowReason(reason);
            if (reason.Length > 0)
            {
                _captured = false;
                _okButton.Enabled = false;
                return;
            }

            _ctrl = e.Control;
            _shift = e.Shift;
            _alt = e.Alt;
            _keyName = keyName;
            _captured = true;
            _okButton.Enabled = true;
        }

        // KeyEventArgs drops the extended bit, the only thing that tells the keypad Enter from Enter
        // (INPUT-CHORD 0.8 item U); it is read off the raw message before the key event is raised.
        private bool _lastKeyExtended;
        private const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;

        private void NoteKeyMessage(Message m)
        {
            if (m.Msg == WM_KEYDOWN || m.Msg == WM_KEYUP || m.Msg == WM_SYSKEYDOWN || m.Msg == WM_SYSKEYUP)
                _lastKeyExtended = (m.LParam.ToInt64() & 0x01000000) != 0;
        }

        protected override bool ProcessKeyPreview(ref Message m)
        {
            NoteKeyMessage(m);
            return base.ProcessKeyPreview(ref m);
        }

        protected override void WndProc(ref Message m)
        {
            NoteKeyMessage(m);
            base.WndProc(ref m);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            // Windows posts no WM_KEYDOWN for PrintScreen, only the key-up, so that one key is
            // captured on its release (S0026 - the region capture's default chord uses it).
            if (e.KeyCode == Keys.PrintScreen)
            {
                OnKeyDown(e);
                return;
            }
            e.Handled = true;
        }

        private static int _capturingDialogs;

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            if (System.Threading.Interlocked.Increment(ref _capturingDialogs) > 0)
                KeyboardHook.SuspendChords = true;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (System.Threading.Interlocked.Decrement(ref _capturingDialogs) <= 0)
                KeyboardHook.SuspendChords = false;
            base.OnFormClosed(e);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (DialogResult == DialogResult.OK && _captured)
                CapturedHotkey = BuildDisplay(_ctrl, _shift, _alt, _keyName);
            base.OnFormClosing(e);
        }

        private static string BuildDisplay(bool ctrl, bool shift, bool alt, string key)
        {
            var parts = new List<string>(4);
            if (ctrl) parts.Add("Ctrl");
            if (shift) parts.Add("Shift");
            if (alt) parts.Add("Alt");
            if (key.Length > 0) parts.Add(key);
            return string.Join("+", parts);
        }

        private static string FormatModifiers(bool ctrl, bool shift, bool alt)
        {
            var parts = new List<string>(3);
            if (ctrl) parts.Add("Ctrl");
            if (shift) parts.Add("Shift");
            if (alt) parts.Add("Alt");
            return string.Join("+", parts);
        }

        private static bool IsModifierOnly(Keys key)
            => key == Keys.ControlKey || key == Keys.LControlKey || key == Keys.RControlKey
            || key == Keys.ShiftKey || key == Keys.LShiftKey || key == Keys.RShiftKey
            || key == Keys.Menu || key == Keys.LMenu || key == Keys.RMenu;

        /// <summary>The key names the dialog emits; every one must parse back (HotkeyRoundTripTests).</summary>
        internal static bool TryGetKeyName(Keys key, out string name)
        {
            if (key >= Keys.F1 && key <= Keys.F24)
            {
                name = "F" + ((int)key - (int)Keys.F1 + 1);
                return true;
            }
            if (key >= Keys.A && key <= Keys.Z)
            {
                name = key.ToString();
                return true;
            }
            if (key >= Keys.D0 && key <= Keys.D9)
            {
                name = ((char)('0' + (key - Keys.D0))).ToString();
                return true;
            }
            if (key >= Keys.NumPad0 && key <= Keys.NumPad9)
            {
                name = "Numpad" + ((int)key - (int)Keys.NumPad0).ToString(System.Globalization.CultureInfo.InvariantCulture);
                return true;
            }
            switch (key)
            {
                // The trigger families INPUT-CHORD 0.4 admitted (S0116): arrows, keypad operators,
                // bracket and punctuation keys, media keys. Names are the contract's canonical tokens.
                case Keys.Left: name = "Left"; return true;
                case Keys.Up: name = "Up"; return true;
                case Keys.Right: name = "Right"; return true;
                case Keys.Down: name = "Down"; return true;
                case Keys.Multiply: name = "NumpadMultiply"; return true;
                case Keys.Add: name = "NumpadAdd"; return true;
                case Keys.Subtract: name = "NumpadSubtract"; return true;
                case Keys.Decimal: name = "NumpadDecimal"; return true;
                case Keys.Divide: name = "NumpadDivide"; return true;
                case Keys.OemOpenBrackets: name = "BracketLeft"; return true;
                case Keys.OemCloseBrackets: name = "BracketRight"; return true;
                case Keys.OemPeriod: name = "Period"; return true;
                case Keys.Oemcomma: name = "Comma"; return true;
                case Keys.Oemplus: name = "Equal"; return true;
                case Keys.OemMinus: name = "Minus"; return true;
                case Keys.OemPipe: name = "Backslash"; return true;
                case Keys.Oemtilde: name = "Backquote"; return true;
                case Keys.OemBackslash: name = "IntlBackslash"; return true;
                case Keys.MediaPlayPause: name = "MediaPlayPause"; return true;
                case Keys.MediaNextTrack: name = "MediaTrackNext"; return true;
                case Keys.MediaPreviousTrack: name = "MediaTrackPrevious"; return true;
                case Keys.VolumeUp: name = "AudioVolumeUp"; return true;
                case Keys.VolumeDown: name = "AudioVolumeDown"; return true;
                case Keys.VolumeMute: name = "AudioVolumeMute"; return true;

                case Keys.Space: name = "Space"; return true;
                case Keys.Return: name = "Enter"; return true;
                case Keys.Tab: name = "Tab"; return true;
                case Keys.Back: name = "Backspace"; return true;
                case Keys.Delete: name = "Delete"; return true;
                case Keys.Insert: name = "Insert"; return true;
                case Keys.Home: name = "Home"; return true;
                case Keys.End: name = "End"; return true;
                case Keys.PageUp: name = "PageUp"; return true;
                case Keys.PageDown: name = "PageDown"; return true;
                case Keys.PrintScreen: name = "PrintScreen"; return true;
            }
            name = "";
            return false;
        }
    }
}
#else
using System;
using System.Windows.Forms;

namespace CyrFlip
{
    /// <summary>
    /// Thin <c>net10.0-windows</c> facade delegating <see cref="HotkeyDialog"/> to
    /// <see cref="Modern.Ui.HotkeyDialogSpec"/> on <c>Sza.UiKit</c>.
    /// </summary>
    internal sealed class HotkeyDialog : IDisposable
    {
        internal const string LongestChord = "Ctrl+Shift+Alt+Backspace";
        internal const string LongestAdmittedChord = "Ctrl+Shift+Alt+MediaTrackPrevious";

        private readonly string _currentHotkey;
        private readonly string _title;
        private readonly string _uiLanguage;

        public string? CapturedHotkey { get; private set; }

        public HotkeyDialog(string currentHotkey, string title = "Set hotkey", string uiLanguage = "English")
        {
            _currentHotkey = currentHotkey;
            _title = title;
            _uiLanguage = uiLanguage;
        }

        public DialogResult ShowDialog() => ShowDialog(null);

        public DialogResult ShowDialog(IWin32Window? owner)
        {
            CapturedHotkey = Modern.Ui.HotkeyDialogSpec.Show(
                Modern.Host.KitBootstrap.OwnerHandle(owner), _currentHotkey, _title, _uiLanguage);
            return CapturedHotkey != null ? DialogResult.OK : DialogResult.Cancel;
        }

        public void Dispose() { }

        internal static bool TryGetKeyName(Keys key, out string name)
            => TryGetKeyName((int)key, out name);

        internal static bool TryGetKeyName(int vk, out string name)
        {
            Keys key = (Keys)vk;
            if (vk == Hotkey.VK_NUMPAD_ENTER)
            {
                name = "NumpadEnter";
                return true;
            }
            if (key >= Keys.F1 && key <= Keys.F24)
            {
                name = "F" + ((int)key - (int)Keys.F1 + 1);
                return true;
            }
            if (key >= Keys.A && key <= Keys.Z)
            {
                name = key.ToString();
                return true;
            }
            if (key >= Keys.D0 && key <= Keys.D9)
            {
                name = ((char)('0' + (key - Keys.D0))).ToString();
                return true;
            }
            if (key >= Keys.NumPad0 && key <= Keys.NumPad9)
            {
                name = "Numpad" + ((int)key - (int)Keys.NumPad0).ToString(System.Globalization.CultureInfo.InvariantCulture);
                return true;
            }
            switch (key)
            {
                case Keys.Left: name = "Left"; return true;
                case Keys.Up: name = "Up"; return true;
                case Keys.Right: name = "Right"; return true;
                case Keys.Down: name = "Down"; return true;
                case Keys.Multiply: name = "NumpadMultiply"; return true;
                case Keys.Add: name = "NumpadAdd"; return true;
                case Keys.Subtract: name = "NumpadSubtract"; return true;
                case Keys.Decimal: name = "NumpadDecimal"; return true;
                case Keys.Divide: name = "NumpadDivide"; return true;
                case Keys.OemOpenBrackets: name = "BracketLeft"; return true;
                case Keys.OemCloseBrackets: name = "BracketRight"; return true;
                case Keys.OemPeriod: name = "Period"; return true;
                case Keys.Oemcomma: name = "Comma"; return true;
                case Keys.Oemplus: name = "Equal"; return true;
                case Keys.OemMinus: name = "Minus"; return true;
                case Keys.OemPipe: name = "Backslash"; return true;
                case Keys.Oemtilde: name = "Backquote"; return true;
                case Keys.OemBackslash: name = "IntlBackslash"; return true;
                case Keys.MediaPlayPause: name = "MediaPlayPause"; return true;
                case Keys.MediaNextTrack: name = "MediaTrackNext"; return true;
                case Keys.MediaPreviousTrack: name = "MediaTrackPrevious"; return true;
                case Keys.VolumeUp: name = "AudioVolumeUp"; return true;
                case Keys.VolumeDown: name = "AudioVolumeDown"; return true;
                case Keys.VolumeMute: name = "AudioVolumeMute"; return true;
                case Keys.Space: name = "Space"; return true;
                case Keys.Return: name = "Enter"; return true;
                case Keys.Tab: name = "Tab"; return true;
                case Keys.Back: name = "Backspace"; return true;
                case Keys.Delete: name = "Delete"; return true;
                case Keys.Insert: name = "Insert"; return true;
                case Keys.Home: name = "Home"; return true;
                case Keys.End: name = "End"; return true;
                case Keys.PageUp: name = "PageUp"; return true;
                case Keys.PageDown: name = "PageDown"; return true;
                case Keys.PrintScreen: name = "PrintScreen"; return true;
            }
            name = "";
            return false;
        }
    }
}
#endif
