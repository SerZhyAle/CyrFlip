using System;
using System.Drawing;
using System.Windows.Forms;

namespace CyrFlip
{
    /// <summary>
    /// Non-focus-stealing, click-through top-of-screen banner shown while an <c>input *</c> command runs
    /// (APP-COMMANDS 0.8 section 12.4, ticket CYRFLP-0227), telling the person that Esc stops input immediately.
    /// Shared as a <see cref="ThemedForm"/> by both editions so theme, DPI, RTL, and localization stay unified.
    /// </summary>
    internal sealed class InputBanner : ThemedForm
    {
        private readonly Label _text;
        private readonly Font? _ownFont;

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WindowInterop.WS_EX_TOPMOST
                    | WindowInterop.WS_EX_TRANSPARENT
                    | WindowInterop.WS_EX_TOOLWINDOW
                    | WindowInterop.WS_EX_NOACTIVATE;
                return cp;
            }
        }

        internal InputBanner(string language)
        {
            HelpLanguage = language;
            Text = "CyrFlip";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            ShowIcon = false;
            TopMost = true;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            if (Localization.IsRightToLeft(language))
            {
                RightToLeft = RightToLeft.Yes;
                RightToLeftLayout = true;
            }

            string? family = Localization.FontFamily(language);
            if (family != null)
            {
                try
                {
                    _ownFont = new Font(family, Font.SizeInPoints);
                    Font = _ownFont;
                }
                catch (ArgumentException)
                {
                    // Font missing on this machine: keep inherited UI font.
                    _ownFont = null;
                }
            }

            _text = new Label
            {
                Text = Localization.Translate(language, "CyrFlip is typing for a script - press Esc to stop"),
                AutoSize = true,
                UseMnemonic = false,
                BorderStyle = BorderStyle.FixedSingle,
                Padding = new Padding(Font.Height, Math.Max(4, Font.Height / 3), Font.Height, Math.Max(4, Font.Height / 3)),
            };
            Controls.Add(_text);
        }

        /// <summary>The visible notice text, for layout and localization tests.</summary>
        internal string MessageText => _text.Text;

        /// <summary>
        /// Displays the banner horizontally centered at the top of <paramref name="workArea"/> without activating it.
        /// </summary>
        internal void ShowAtTop(Rectangle workArea)
        {
            PerformLayout();
            Size size = GetPreferredSize(Size.Empty);
            int x = workArea.Left + (workArea.Width - size.Width) / 2;
            int y = workArea.Top + 8;
            Location = new Point(x, y);
            WindowInterop.ShowWindow(Handle, WindowInterop.SW_SHOWNOACTIVATE);
            WindowInterop.SetWindowPos(
                Handle,
                WindowInterop.HWND_TOPMOST,
                x,
                y,
                size.Width,
                size.Height,
                WindowInterop.SWP_NOACTIVATE | WindowInterop.SWP_SHOWWINDOW);
            Update();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _ownFont?.Dispose();
            base.Dispose(disposing);
        }
    }
}
