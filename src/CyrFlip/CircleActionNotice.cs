using System;
using System.Drawing;
using System.Windows.Forms;

namespace CyrFlip
{
#if NETFRAMEWORK
    /// <summary>
    /// Quiet non-blocking corner notice with one reversal action button (<c>notice-same-pc-joined</c> +
    /// <c>notice-same-pc-undo</c>, or <c>notice-device-added</c> / <c>notice-devices-added</c> +
    /// <c>notice-device-added-remove</c>) for <c>net48</c> x86 where WinForms balloons cannot host buttons (CYRFLP-0604).
    /// </summary>
    internal sealed class CircleActionNotice : ThemedForm
    {
        private readonly string _language;
        private readonly Action _onAction;
        private readonly System.Windows.Forms.Timer _autoClose = new System.Windows.Forms.Timer { Interval = 15000 };
        private Font? _ownFont;
        private bool _actionFired;

        public CircleActionNotice(string uiLanguage, string noticeId, string message, string actionId, string actionCaption, Action onAction)
        {
            _language = string.IsNullOrWhiteSpace(uiLanguage) ? Localization.DefaultLanguage() : uiLanguage;
            _onAction = onAction ?? throw new ArgumentNullException(nameof(onAction));
            HelpLanguage = _language;

            Text = "CyrFlip";
            Name = string.IsNullOrWhiteSpace(noticeId) ? "circle-action-notice" : noticeId;
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            WindowScript.Apply(this, _language, ref _ownFont);

            int maxWidth = Math.Max(260, TextRenderer.MeasureText(new string('W', 32), Font).Width);
            var messageLabel = new Label
            {
                Name = Name + ".message",
                Text = message ?? "",
                AutoSize = true,
                UseMnemonic = false,
                MaximumSize = new Size(maxWidth, 0),
                Margin = new Padding(3, 2, 3, 6),
            };
            var actionBtn = new Button
            {
                Name = string.IsNullOrWhiteSpace(actionId) ? "notice-action" : actionId,
                Text = actionCaption ?? "",
                AutoSize = true,
                Margin = new Padding(3, 2, 6, 2),
            };
            var closeBtn = new Button
            {
                Name = "close",
                Text = T("Close"),
                AutoSize = true,
                Margin = new Padding(3, 2, 3, 2),
            };

            actionBtn.Click += (_, _) =>
            {
                if (_actionFired) return;
                _actionFired = true;
                _autoClose.Stop();
                Close();
                _onAction();
            };
            closeBtn.Click += (_, _) => Close();
            CancelButton = closeBtn;

            var buttons = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 2, 0, 0),
            };
            buttons.Controls.Add(closeBtn);
            buttons.Controls.Add(actionBtn);

            var grid = new TableLayoutPanel
            {
                ColumnCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                Padding = new Padding(12),
            };
            grid.Controls.Add(messageLabel);
            grid.Controls.Add(buttons);
            Controls.Add(grid);

            _autoClose.Tick += (_, _) => { _autoClose.Stop(); if (!IsDisposed) Close(); };
            Load += (_, _) => PlaceNearCorner();
            Shown += (_, _) => _autoClose.Start();
        }

        protected override bool ShowWithoutActivation => true;

        public void Dismiss()
        {
            _autoClose.Stop();
            if (!IsDisposed) Close();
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
                _autoClose.Dispose();
                _ownFont?.Dispose();
            }
            base.Dispose(disposing);
        }

        private string T(string en) => Localization.Translate(_language, en);
    }
#else
    /// <summary>
    /// Thin <c>net10.0-windows</c> facade delegating <see cref="CircleActionNotice"/> to
    /// <see cref="Modern.Ui.CircleActionNoticeView"/> on <c>Sza.UiKit</c> (CYRFLP-0604).
    /// </summary>
    internal sealed class CircleActionNotice : IDisposable
    {
        private readonly Modern.Ui.CircleActionNoticeView _view;

        public CircleActionNotice(string uiLanguage, string noticeId, string message, string actionId, string actionCaption, Action onAction)
        {
            _view = new Modern.Ui.CircleActionNoticeView(uiLanguage, noticeId, message, actionId, actionCaption, onAction);
        }

        public bool IsDisposed => _view.IsDisposed;

        public void Show() => _view.Show();
        public void Dismiss() => _view.Dismiss();
        public void Dispose() => _view.Dispose();
    }
#endif
}
