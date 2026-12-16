#if NETFRAMEWORK
using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace CyrFlip
{
    /// <summary>
    /// The power countdown of REMOTE-CONTROL rule 22 (`WINDOW.md` section 5b, ticket CYRFLP-0156), in the shape of the
    /// consent prompt this product already ships: a small topmost window of its own, non-modal, shown without taking
    /// the focus from the program the person is typing in. The title <c>power-title</c> names the requester and the
    /// action in the product's words, the line <c>power-countdown</c> counts down and one button <c>power-cancel</c>
    /// holds the focus; it occupies the final 15 seconds of the effective wait, whatever the delay asked for. The
    /// cancel paths that hold through the whole wait - this button, out-of-band <c>device power-cancel</c>, the input
    /// of a person present at the device - are <see cref="RemotePowerFlow"/>'s; this window only shows and cancels.
    /// </summary>
    internal sealed class RemotePowerCountdown : ThemedForm
    {
        private readonly string _language;
        private readonly RemotePowerWords _words;
        private readonly Action _cancel;
        private readonly Label _countdown = new Label { AutoSize = true, UseMnemonic = false, Margin = new Padding(3, 4, 3, 8) };
        private readonly System.Windows.Forms.Timer _timer = new System.Windows.Forms.Timer { Interval = 500 };
        private readonly Button _cancelButton;
        private Font? _ownFont;
        private Font? _boldFont;
        private bool _closed;

        public RemotePowerCountdown(string uiLanguage, RemotePowerWords words, Action cancel)
        {
            _language = uiLanguage;
            _words = words ?? throw new ArgumentNullException(nameof(words));
            _cancel = cancel ?? throw new ArgumentNullException(nameof(cancel));
            HelpLanguage = uiLanguage;

            Text = T("External control");
            Name = "remote-power-countdown";
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            ControlBox = false;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = true;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            WindowScript.Apply(this, uiLanguage, ref _ownFont);
            _boldFont = new Font(Font, FontStyle.Bold);

            int width = TextRenderer.MeasureText(new string('W', 36), Font).Width;
            var grid = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, Padding = new Padding(12) };
            grid.Controls.Add(new Label
            {
                Name = "power-title",
                Text = Localization.Format(T, "{0} asks to {1}", words.RequesterName, T(words.ActionWord)),
                AutoSize = true, UseMnemonic = false, Font = _boldFont, MaximumSize = new Size(width, 0), Margin = new Padding(3, 2, 3, 6),
            });
            _countdown.Name = "power-countdown";
            _countdown.MaximumSize = new Size(width, 0);
            _countdown.ForeColor = ThemePalette.Light.TextMuted;
            grid.Controls.Add(_countdown);
            _cancelButton = new Button { Text = T("Cancel (power countdown)"), AutoSize = true, Name = "power-cancel", Margin = new Padding(4, 3, 4, 3) };
            _cancelButton.Click += (_, _) => { _cancel(); Close(); };
            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 0) };
            buttons.Controls.Add(_cancelButton);
            grid.Controls.Add(buttons);
            Controls.Add(grid);

            // power-cancel holds the focus (section 5b); the window itself takes the focus from nothing.
            ActiveControl = _cancelButton;
            AcceptButton = _cancelButton;
            CancelButton = _cancelButton;
            _timer.Tick += (_, _) => UpdateCountdown();
            Load += (_, _) => PlaceNearCorner();
            Shown += (_, _) => _timer.Start();
            UpdateCountdown();
        }

        protected override bool ShowWithoutActivation => true;

        /// <summary>Stops ticking and closes without a further cancel (the wait ended, or another path cancelled).</summary>
        public void Dismiss()
        {
            if (_closed || IsDisposed) return;
            _closed = true;
            _timer.Stop();
            Close();
        }

        private void UpdateCountdown()
        {
            int left = Math.Max(0, (int)Math.Ceiling((_words.EndsAtUtc - DateTime.UtcNow).TotalSeconds));
            _countdown.Text = Localization.Format(T, "Runs in {0} s. Cancel to stop it.", left.ToString(CultureInfo.InvariantCulture));
        }

        private void PlaceNearCorner()
        {
            Rectangle area = Screen.PrimaryScreen?.WorkingArea ?? Screen.FromPoint(Point.Empty).WorkingArea;
            int margin = (int)Math.Round(16 * DeviceDpi / 96.0);
            bool rtl = RightToLeft == RightToLeft.Yes;
            Location = new Point(rtl ? area.Left + margin : area.Right - Width - margin, area.Bottom - Height - margin);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Dispose();
                _boldFont?.Dispose();
                _ownFont?.Dispose();
            }
            base.Dispose(disposing);
        }

        private string T(string en) => Localization.Translate(_language, en);
    }
#else
using System;

namespace CyrFlip
{
    /// <summary>
    /// Thin <c>net10.0-windows</c> facade delegating <see cref="RemotePowerCountdown"/> to
    /// <see cref="Modern.Ui.RemotePowerCountdownNoticeView"/> on <c>Sza.UiKit</c>.
    /// </summary>
    internal sealed class RemotePowerCountdown : IDisposable
    {
        private readonly Modern.Ui.RemotePowerCountdownNoticeView _view;

        public RemotePowerCountdown(string uiLanguage, RemotePowerWords words, Action cancel)
        {
            if (words == null) throw new ArgumentNullException(nameof(words));
            if (cancel == null) throw new ArgumentNullException(nameof(cancel));
            _view = new Modern.Ui.RemotePowerCountdownNoticeView(uiLanguage, words, cancel);
        }

        public bool IsDisposed => _view.IsDisposed;

        public void Show() => _view.Show();
        public void Dismiss() => _view.Dismiss();
        public void Dispose() => _view.Dispose();
    }
#endif

    /// <summary>The words and the moments of one open power countdown: who asks, for what, and until when.</summary>
    internal sealed class RemotePowerWords
    {
        /// <summary>Who asks: the controller's <c>deviceName</c>, or this PC's own name for a local caller.</summary>
        public string RequesterName { get; set; } = "";
        /// <summary>The action in the product's words - an English key <see cref="Localization"/> translates.</summary>
        public string ActionWord { get; set; } = "";
        /// <summary>When the countdown's final 15 seconds end and the action runs.</summary>
        public DateTime EndsAtUtc { get; set; }
    }
}
