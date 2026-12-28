using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace CyrFlip
{
#if NETFRAMEWORK
    /// <summary>
    /// Single-act Link device screen (<c>link-screen</c>, <c>WINDOW.md</c> 0.29 section 4a, CYRFLP-0604) for the
    /// <c>net48</c> x86 edition. Displays inviter QR picture (<c>link-qr</c>), atomic <c>.fmslink</c> save
    /// (<c>link-file-save</c>), incoming 6-digit SAS prompt (<c>link-sas-prompt</c> / <c>link-sas-code</c>), or
    /// joiner <c>link-file-open</c> with destination <c>x</c>, <c>link-opt-in-note</c>, and <c>link-confirm</c>.
    /// Never asks which mode to use.
    /// </summary>
    internal sealed class LinkDeviceWindow : ThemedForm
    {
        private readonly string _language;
        private readonly CircleLinkStateMachine _state;
        private Font? _ownFont;
        private Font? _boldFont;
        private Font? _codeFont;
        private Bitmap? _qrBitmap;

        private readonly Label _optInNote = new Label { Name = "link-opt-in-note", AutoSize = true, UseMnemonic = false, Margin = new Padding(3, 2, 3, 6) };
        private readonly Label _serverNote = new Label { Name = RemoteControlMyDevices.ServerUpdateId, AutoSize = true, UseMnemonic = false, Margin = new Padding(3, 2, 3, 6), Visible = false };

        private readonly Label _qrCaption = new Label { Name = "link-qr", AutoSize = true, UseMnemonic = false, Margin = new Padding(3, 4, 3, 4), Visible = false };
        private readonly PictureBox _qrPicture = new PictureBox { Name = "link-qr-image", SizeMode = PictureBoxSizeMode.Zoom, Margin = new Padding(3, 2, 3, 6), Visible = false };
        private readonly Button _saveFileBtn = new Button { Name = "link-file-save", AutoSize = true, Margin = new Padding(3, 2, 6, 4), Visible = false };

        private readonly Label _sasPrompt = new Label { Name = "link-sas-prompt", AutoSize = true, UseMnemonic = false, Margin = new Padding(3, 6, 3, 2), Visible = false };
        private readonly Label _sasCode = new Label { Name = "link-sas-code", AutoSize = true, UseMnemonic = false, Margin = new Padding(3, 2, 3, 6), Visible = false };
        private readonly FlowLayoutPanel _sasButtons = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, Margin = new Padding(0, 2, 0, 6), Visible = false };
        private readonly Button _sasAllowBtn = new Button { Name = "allow", AutoSize = true, Margin = new Padding(3, 2, 6, 2) };
        private readonly Button _sasDeclineBtn = new Button { Name = "decline", AutoSize = true, Margin = new Padding(3, 2, 3, 2) };

        private readonly Button _openFileBtn = new Button { Name = "link-file-open", AutoSize = true, Margin = new Padding(3, 2, 6, 4), Visible = false };
        private readonly Label _destination = new Label { Name = "link-destination", AutoSize = true, UseMnemonic = false, Margin = new Padding(3, 4, 3, 4), Visible = false };
        private readonly Button _confirmBtn = new Button { Name = "link-confirm", AutoSize = true, Margin = new Padding(3, 2, 6, 6), Visible = false };
        private readonly Button _openExchangeBtn = new Button { Name = "open-exchange", AutoSize = true, Margin = new Padding(3, 2, 6, 6), Visible = false };

        private readonly Label _status = new Label { Name = "link-status", AutoSize = true, UseMnemonic = false, Margin = new Padding(3, 4, 3, 4), Visible = false };
        private readonly Button _closeBtn = new Button { Name = "close", AutoSize = true, Margin = new Padding(3, 6, 3, 2) };

        public LinkDeviceWindow(string uiLanguage, CircleLinkStateMachine state)
        {
            _language = string.IsNullOrWhiteSpace(uiLanguage) ? Localization.DefaultLanguage() : uiLanguage;
            _state = state ?? throw new ArgumentNullException(nameof(state));
            HelpLanguage = _language;

            Text = T("Link a device");
            Name = "link-screen";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.CenterScreen;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            WindowScript.Apply(this, _language, ref _ownFont);
            _boldFont = new Font(Font, FontStyle.Bold);
            _codeFont = new Font(Font.FontFamily, Font.SizeInPoints * 1.25f, FontStyle.Bold);

            int maxWidth = Math.Max(340, TextRenderer.MeasureText(new string('W', 38), Font).Width);
            int qrEdge = (int)Math.Round(220.0 * ControlDpi.Authored(this) / 96.0);
            _qrPicture.Size = new Size(qrEdge, qrEdge);

            foreach (Label lbl in new[] { _optInNote, _serverNote, _qrCaption, _sasPrompt, _sasCode, _destination, _status })
                lbl.MaximumSize = new Size(maxWidth, 0);

            _optInNote.Text = T("Your linked devices will be able to open the files on this one and control it.");
            _serverNote.Text = T("This server needs an update for personal mode. The program keeps working as before.");
            _serverNote.ForeColor = ThemePalette.Light.Warning;
            _qrCaption.Text = T("Scan this QR code on the new device.");
            _saveFileBtn.Text = T("Save link file");
            _openFileBtn.Text = T("Open link file");
            _confirmBtn.Text = T("Link this device");
            _openExchangeBtn.Text = T("Open exchange settings");
            _sasPrompt.Font = _boldFont;
            _sasCode.Font = _codeFont;
            _sasAllowBtn.Text = T("Allow");
            _sasDeclineBtn.Text = T("Decline");
            _destination.Font = _boldFont;
            _status.ForeColor = ThemePalette.Light.TextMuted;
            _closeBtn.Text = T("Close");

            _saveFileBtn.Click += (_, _) => OnSaveFileClicked();
            _openFileBtn.Click += (_, _) => OnOpenFileClicked();
            _confirmBtn.Click += (_, _) => ConfirmJoinFile?.Invoke();
            _sasAllowBtn.Click += (_, _) => AnswerIncomingSas?.Invoke(true);
            _sasDeclineBtn.Click += (_, _) => AnswerIncomingSas?.Invoke(false);
            _openExchangeBtn.Click += (_, _) => OpenExchangeSettings?.Invoke();
            _closeBtn.Click += (_, _) => Close();
            CancelButton = _closeBtn;

            _sasButtons.Controls.Add(_sasAllowBtn);
            _sasButtons.Controls.Add(_sasDeclineBtn);

            var actionRow = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = true,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = new Padding(0, 2, 0, 2),
            };
            actionRow.Controls.Add(_saveFileBtn);
            actionRow.Controls.Add(_openFileBtn);
            actionRow.Controls.Add(_confirmBtn);
            actionRow.Controls.Add(_openExchangeBtn);

            var footer = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 4, 0, 0),
            };
            footer.Controls.Add(_closeBtn);

            var grid = new TableLayoutPanel
            {
                ColumnCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill,
                Padding = new Padding(14),
            };
            grid.Controls.Add(_optInNote);
            grid.Controls.Add(_serverNote);
            grid.Controls.Add(_qrCaption);
            grid.Controls.Add(_qrPicture);
            grid.Controls.Add(_destination);
            grid.Controls.Add(_sasPrompt);
            grid.Controls.Add(_sasCode);
            grid.Controls.Add(_sasButtons);
            grid.Controls.Add(actionRow);
            grid.Controls.Add(_status);
            grid.Controls.Add(footer);
            Controls.Add(grid);

            FormClosed += (_, _) => _state.ClearSecrets();
            RefreshView();
        }

        public Action? ConfirmJoinFile { get; set; }
        public Action<bool>? AnswerIncomingSas { get; set; }
        public Action? OpenExchangeSettings { get; set; }
        public Func<long>? UtcUnixClock { get; set; }

        public void RefreshView()
        {
            if (IsDisposed) return;
            SuspendLayout();
            try
            {
                _serverNote.Visible = _state.ServerNeedsUpdate;

                bool hasQr = _state.Role == CircleLinkRole.Inviter && _state.QrMatrix != null && !_state.Completed;
                _qrCaption.Visible = hasQr;
                _qrPicture.Visible = hasQr;
                UpdateQrBitmap(hasQr ? _state.QrMatrix : null);

                _saveFileBtn.Visible = _state.Role == CircleLinkRole.Inviter && !_state.Completed;
                _saveFileBtn.Enabled = _state.CanSaveLinkFile;

                _openFileBtn.Visible = !_state.Completed;
                _openFileBtn.Enabled = !_state.Busy;

                bool hasPendingFile = _state.PendingFileLink != null && !_state.Completed;
                _destination.Visible = hasPendingFile;
                _destination.Text = hasPendingFile ? _state.PendingDestination : "";
                _confirmBtn.Visible = hasPendingFile;
                _confirmBtn.Enabled = _state.CanConfirmJoinFile;

                bool hasIncomingSas = _state.IncomingSas != null && !_state.Completed;
                bool hasOutgoingSas = !hasIncomingSas && _state.OutgoingSasCode.Length > 0 && !_state.Completed;
                _sasPrompt.Visible = hasIncomingSas;
                _sasButtons.Visible = hasIncomingSas;
                _sasAllowBtn.Enabled = !_state.Busy;
                _sasDeclineBtn.Enabled = !_state.Busy;
                if (hasIncomingSas)
                {
                    _sasPrompt.Text = Localization.Format(T, "Add {0} to your devices?", _state.IncomingSas!.DeviceName);
                    _sasCode.Text = Localization.Format(T, "Check that both devices show the same 6-digit code: {0}", _state.IncomingSas.SasCode);
                    _sasCode.Visible = true;
                }
                else if (hasOutgoingSas)
                {
                    _sasCode.Text = Localization.Format(T, "Check that both devices show the same 6-digit code: {0}", _state.OutgoingSasCode);
                    _sasCode.Visible = true;
                }
                else
                {
                    _sasCode.Visible = false;
                }

                _openExchangeBtn.Visible = !_state.HasSignInAccount && !hasPendingFile && !_state.Completed;

                string statusLine = StatusText();
                _status.Visible = statusLine.Length > 0;
                _status.Text = statusLine;
            }
            finally
            {
                ResumeLayout(true);
            }
        }

        private string StatusText()
        {
            if (_state.Busy) return T("Waiting for the answer..");
            if (_state.ErrorCode.Length > 0)
                return ExchangeMessages.Describe(_state.ErrorCode, ExchangeContext.Send, T).What;
            return "";
        }

        private void OnSaveFileClicked()
        {
            if (!_state.CanSaveLinkFile) return;
            using var dlg = new SaveFileDialog
            {
                Title = T("Save link file"),
                Filter = "Link file (*.fmslink)|*.fmslink",
                DefaultExt = "fmslink",
                FileName = "cyrflip-link.fmslink",
                OverwritePrompt = true,
            };
            if (dlg.ShowDialog(this) != DialogResult.OK || string.IsNullOrWhiteSpace(dlg.FileName)) return;
            _state.TrySaveLinkFile(dlg.FileName, out _);
            RefreshView();
        }

        private void OnOpenFileClicked()
        {
            if (_state.Busy) return;
            using var dlg = new OpenFileDialog
            {
                Title = T("Open link file"),
                Filter = "Link file (*.fmslink)|*.fmslink",
                CheckFileExists = true,
                Multiselect = false,
            };
            if (dlg.ShowDialog(this) != DialogResult.OK || string.IsNullOrWhiteSpace(dlg.FileName)) return;
            long now = UtcUnixClock?.Invoke() ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            _state.TryOpenLinkFile(dlg.FileName, now, out _);
            RefreshView();
        }

        private void UpdateQrBitmap(QrCodeMatrix? matrix)
        {
            if (matrix == null)
            {
                _qrPicture.Image = null;
                _qrBitmap?.Dispose();
                _qrBitmap = null;
                return;
            }
            Bitmap next = matrix.RenderGdiBitmap(modulePixels: 4, quietZone: QrCodeMatrix.QuietZone);
            _qrPicture.Image = next;
            _qrBitmap?.Dispose();
            _qrBitmap = next;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _state.ClearSecrets();
                _qrPicture.Image = null;
                _qrBitmap?.Dispose();
                _qrBitmap = null;
                _boldFont?.Dispose();
                _codeFont?.Dispose();
                _ownFont?.Dispose();
            }
            base.Dispose(disposing);
        }

        private string T(string en) => Localization.Translate(_language, en);
    }
#else
    /// <summary>
    /// Thin <c>net10.0-windows</c> facade delegating <see cref="LinkDeviceWindow"/> to
    /// <see cref="Modern.Ui.LinkDeviceWindowView"/> on <c>Sza.UiKit</c> (CYRFLP-0604).
    /// </summary>
    internal sealed class LinkDeviceWindow : IWin32Window, IDisposable
    {
        private readonly Modern.Ui.LinkDeviceWindowView _view;

        public LinkDeviceWindow(string uiLanguage, CircleLinkStateMachine state)
        {
            _view = new Modern.Ui.LinkDeviceWindowView(uiLanguage, state);
            _view.Closed += (_, _) => FormClosed?.Invoke(this, new FormClosedEventArgs(CloseReason.UserClosing));
        }

        public Action? ConfirmJoinFile
        {
            get => _view.ConfirmJoinFile;
            set => _view.ConfirmJoinFile = value;
        }

        public Action<bool>? AnswerIncomingSas
        {
            get => _view.AnswerIncomingSas;
            set => _view.AnswerIncomingSas = value;
        }

        public Action? OpenExchangeSettings
        {
            get => _view.OpenExchangeSettings;
            set => _view.OpenExchangeSettings = value;
        }

        public Func<long>? UtcUnixClock
        {
            get => _view.UtcUnixClock;
            set => _view.UtcUnixClock = value;
        }

        public event FormClosedEventHandler? FormClosed;

        public IntPtr Handle => _view.Handle;
        public bool IsDisposed => _view.IsDisposed;
        public bool Visible => _view.Visible;

        public FormWindowState WindowState
        {
            get => Modern.Host.ToolWindowHostBridge.MapToFormsWindowState(_view.WindowState);
            set => _view.WindowState = Modern.Host.ToolWindowHostBridge.MapToWpfWindowState(value);
        }

        public void Show() => _view.Show();
        public void Close() => _view.Close();
        public void RefreshView() => _view.RefreshView();
        public void ApplyLanguage(string uiLanguage) => _view.ApplyLanguage(uiLanguage);
        public void Dispose() => _view.Dispose();
    }
#endif
}
