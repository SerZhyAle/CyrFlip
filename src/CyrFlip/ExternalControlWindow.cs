using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace CyrFlip
{
#if NETFRAMEWORK
    /// <summary>
    /// The External control window (REMOTE-CONTROL rule 18, `WINDOW.md`, ticket CYRFLP-0142): the one place where the
    /// person sets up and reads remote control on this PC. Top-level, non-modal, resizable, one instance (the context
    /// keeps it), 720 by 600 logical pixels by default and 560 by 480 at the least, its bounds remembered. The sections are
    /// the target's T1 to T5, in that order and with the contract's words; a change takes effect at once (no Save, no
    /// Refresh: the context calls <see cref="RefreshFromSource"/> whenever the directory, the stream, the log or a pending
    /// confirmation changes). The window does no I/O of its own beyond opening the log file: it reads a
    /// <see cref="RemoteCommandsView"/> and hands every change to the context through its delegates.
    /// </summary>
    internal sealed class ExternalControlWindow : ThemedForm
    {
        internal const int DefaultWidth = 720, DefaultHeight = 600, MinWidth = 560, MinHeight = 480;

        private readonly AppConfig _config;
        private readonly string _language;
        private readonly Func<RemoteCommandsView> _source;
        private Font? _ownFont;
        private Font? _titleFont;
        private Font? _boldFont;

        private readonly Label _title = new Label { AutoSize = true, UseMnemonic = false, Margin = new Padding(12, 10, 3, 6) };
        private readonly Panel _scroll = new Panel { AutoScroll = true, Dock = DockStyle.Fill, Margin = new Padding(0) };
        private readonly FlowLayoutPanel _sections = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(6, 0, 6, 6),
        };
        private readonly CollapsibleGroup _t1, _t2, _myDevices, _t3, _t4, _t5, _myDevicesLog, _c1, _c2, _c3;
        private readonly FlowLayoutPanel _viewBar = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, Margin = new Padding(3, 2, 3, 6),
        };
        private readonly Button _viewControlBtn = new Button { AutoSize = true, FlatStyle = FlatStyle.Flat, Margin = new Padding(0, 0, 6, 0) };
        private readonly Button _viewThisBtn = new Button { AutoSize = true, FlatStyle = FlatStyle.Flat, Margin = new Padding(0, 0, 0, 0) };
        private readonly CheckBox _listen = new BooleanOptionCheckBox { AutoSize = true, Margin = new Padding(3, 6, 3, 2) };
        private readonly Label _state = MutedLabel();
        /// <summary>T1's line repeated under the view switch of "Control others".</summary>
        private readonly Label _viewState = MutedLabel(name: "view-state");
        private readonly Button _stateAction = new Button { AutoSize = true, Margin = new Padding(3, 3, 3, 6), Visible = false };
        private readonly FlowLayoutPanel _refusalOffer = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(3, 4, 3, 6), Visible = false };
        private readonly Label _refusalOfferLabel = new Label { AutoSize = true, UseMnemonic = false, Margin = new Padding(3, 2, 3, 4) };
        private readonly Label _log = new Label { AutoSize = true, UseMnemonic = false, Margin = new Padding(3, 4, 3, 4) };
        private readonly Label _logPersonal = new Label { AutoSize = true, UseMnemonic = false, Margin = new Padding(3, 4, 3, 4) };
        private readonly Button _close = new Button { AutoSize = true, Margin = new Padding(6) };
        private static readonly IReadOnlyList<RemoteAccessGroupSpec> T3Groups =
            RemoteControlAccessTable.BuildGroups(AppCommandManifest.Shipped);
        private readonly System.Windows.Forms.Timer _countdown = new System.Windows.Forms.Timer { Interval = 1000 };
        private readonly List<KeyValuePair<Label, RemoteConsentPending>> _countdownLabels = new List<KeyValuePair<Label, RemoteConsentPending>>();
        private string? _t3SelectedDevice;
        private RemoteAccessPlannedChange? _t3Undo;
        private bool _t3SaveFailed;
        private readonly HashSet<string> _t3ConfirmedAlways = new HashSet<string>(StringComparer.Ordinal);
        private bool _refreshing;
        // A handler of a control in a section is running: a refresh then waits one turn, since it replaces that control.
        private int _handling;
        private bool _placed;
        private string _t1Shown = "", _t2Shown = "", _myDevicesShown = "", _t3Shown = "", _t5Shown = "", _c1Shown = "", _c2Shown = "", _c3Shown = "";
        private bool _lastPersonalMode;
        private bool _lastShowUpgrade;
        private bool _t2HasPending;
        private string _activeView;
        private string _openFormVerb = "";
        private string _formError = "";
        private bool _showOptionalArgs;
        private bool _notAllowedExpanded;
        private bool _autoPicked;
        /// <summary>Cached slider values between scroll drag and answer refresh.</summary>
        private readonly Dictionary<string, int> _sliderDrafts = new Dictionary<string, int>(StringComparer.Ordinal);
        /// <summary>The person's own argument values, kept across redraws: <c>device|verb|arg</c> to the typed value.</summary>
        private readonly Dictionary<string, string> _argValues = new Dictionary<string, string>(StringComparer.Ordinal);
        private Action? _stateActionHandler;

        public ExternalControlWindow(AppConfig config, string uiLanguage, Func<RemoteCommandsView> source)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _language = uiLanguage;
            _source = source ?? throw new ArgumentNullException(nameof(source));
            _activeView = string.Equals(_config.ExternalControlView, "this", StringComparison.Ordinal) ? "this" : "control";
            HelpLanguage = uiLanguage;

            Text = T("External control");
            Name = "external-control";
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            MinimizeBox = true;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.Manual;
            WindowScript.Apply(this, uiLanguage, ref _ownFont);
            _titleFont = new Font(Font.FontFamily, Font.SizeInPoints * 1.4f, FontStyle.Bold);
            _boldFont = new Font(Font, FontStyle.Bold);

            _t1 = new CollapsibleGroup("external-control/t1", T("This device"), "t1");
            _t2 = new CollapsibleGroup("external-control/t2", T("Waiting for your answer"), "t2");
            _myDevices = new CollapsibleGroup("external-control/my-devices", T("My devices"), RemoteControlMyDevices.MyDevicesId);
            _t3 = new CollapsibleGroup("external-control/t3", T("Who can control this device"), "t3");
            _t4 = new CollapsibleGroup("external-control/t4", T("Commands this program accepts"), "t4");
            _t5 = new CollapsibleGroup("external-control/t5", T("Recent requests"), "t5");
            _myDevicesLog = new CollapsibleGroup("external-control/my-devices-log", T("Recent requests"), RemoteControlMyDevices.LogId);
            // Controller half ("Control others") first, then target half ("Who controls this one").
            _c1 = new CollapsibleGroup("external-control/c1", T("Devices you can control"), "c1");
            _c2 = new CollapsibleGroup("external-control/c2", T("Commands"), "c2");
            _c3 = new CollapsibleGroup("external-control/c3", T("Sent commands"), "c3");
            _t4.Expanded = false; // WINDOW.md section 4 T4: collapsed when the window opens
            _c2.Expanded = true;
            _c3.Expanded = false;

            _viewControlBtn.Text = T("Control others");
            _viewControlBtn.Name = "view-control";
            _viewControlBtn.Click += (_, _) => SwitchView("control");
            _viewThisBtn.Text = T("Who controls this one");
            _viewThisBtn.Name = "view-this";
            _viewThisBtn.Click += (_, _) => SwitchView("this");
            _viewBar.Controls.Add(_viewControlBtn);
            _viewBar.Controls.Add(_viewThisBtn);

            _title.Text = T("External control");
            _title.Name = "name";
            _title.Font = _titleFont;
            _listen.Text = T("Listen to commands from my other devices");
            _listen.Name = "switch";
            _listen.Font = _boldFont;
            _listen.CheckedChanged += (_, _) =>
            {
                if (_refreshing) return;
                _handling++;
                try { ListenChanged?.Invoke(_listen.Checked); }
                finally { _handling--; }
            };
            _stateAction.Click += (_, _) => _stateActionHandler?.Invoke();
            _close.Text = T("Close");
            _close.Name = "close";
            _close.Click += (_, _) => Close();
            CancelButton = _close;
            _countdown.Tick += (_, _) => TickCountdown();

            BuildLayout();
            Load += (_, _) => Place();
            ResizeEnd += (_, _) => SaveBounds();
            Resize += (_, _) => FitWidths();
            FormClosing += (_, _) => SaveBounds();
            RefreshFromSource();
        }

        /// <summary>The person turned the switch of rule 8 on or off in T1.</summary>
        public event Action<bool>? ListenChanged;

        /// <summary>The person answered the single refusal re-offer in T1 (<c>Yes</c> or <c>Not now</c>).</summary>
        public Action<bool>? AnswerRefusalOffer { get; set; }

        /// <summary>Applies per-command T3 grant updates; false when the change was not saved.</summary>
        public Func<IReadOnlyList<RemoteGrantDeviceUpdate>, bool>? ApplyGrants { get; set; }

        /// <summary>T1's <c>open-exchange</c>: the Exchange server page of the settings.</summary>
        public Action? OpenExchangeSettings { get; set; }

        /// <summary>T1's <c>sign-in</c>: the sign-in dialog of the entry the state line speaks of.</summary>
        public Action? SignInAgain { get; set; }

        /// <summary>C1's pick (rule 14): a device of the account that declares <c>command-v1</c> was chosen (entry id, device id).</summary>
        public Action<string, string>? PickTarget { get; set; }

        /// <summary>
        /// C2's <c>send</c> (entry id, device id, verb, argument values by name): the window has asked its own person for
        /// a class that needs it (rule 14); false when the send could not begin.
        /// </summary>
        public Func<string, string, string, Dictionary<string, string>, bool>? SendToTarget { get; set; }

        /// <summary>One-act removal of a member from <c>my-devices</c> (<c>WINDOW.md</c> 0.29 section 4a, P14).</summary>
        public Action<string, string>? RemoveDevice { get; set; }

        /// <summary>Opens the single-act link screen from <c>my-devices-add</c> or <c>my-devices-upgrade-offer</c> (CYRFLP-0604).</summary>
        public Action? OpenLinkScreen { get; set; }

        /// <summary>Switches to "Who controls this one" and opens T3 (or My devices in personal mode).</summary>
        public void ShowDevices()
        {
            _activeView = "this";
            _config.ExternalControlView = "this";
            _config.SaveExternalControlWindow();
            ApplyViewVisibility();
            if (_lastPersonalMode)
            {
                _myDevices.Expanded = true;
                _scroll.ScrollControlIntoView(_myDevices);
            }
            else
            {
                _t3.Expanded = true;
                _scroll.ScrollControlIntoView(_t3);
            }
        }

        private void SwitchView(string view)
        {
            if ((view != "control" && view != "this") || view == _activeView) return;
            _activeView = view;
            _config.ExternalControlView = view;
            _config.SaveExternalControlWindow();
            ApplyViewVisibility();
            if (view == "control") RefreshFromSourceLater();
        }

        private void ApplyViewVisibility(RemoteCommandsView? view = null)
        {
            bool isControl = _activeView == "control";
            if (view != null)
            {
                _lastPersonalMode = view.PersonalMode;
                _lastShowUpgrade = RemoteControlMyDevices.ShowUpgradeOffer(view);
                _t2HasPending = view.Pending.Count > 0;
            }
            bool personal = _lastPersonalMode;
            bool showUpgrade = _lastShowUpgrade;

            foreach (CollapsibleGroup g in new[] { _c1, _c2, _c3 }) g.Visible = isControl;
            _t1.Visible = !isControl;
            _t2.Visible = !personal && _t2HasPending;
            _myDevices.Visible = !isControl && (personal || showUpgrade);
            _t3.Visible = !isControl && !personal;
            _t4.Visible = !isControl;
            _t5.Visible = !isControl && !personal;
            _myDevicesLog.Visible = !isControl && personal;
            _viewState.Visible = isControl;

            StyleViewButton(_viewControlBtn, isControl);
            StyleViewButton(_viewThisBtn, !isControl);
        }

        private void StyleViewButton(Button btn, bool active)
        {
            btn.Font = active ? _boldFont : Font;
            btn.BackColor = active ? ThemePalette.Light.Accent : ThemePalette.Light.Control;
            btn.ForeColor = active ? ThemePalette.Light.AccentInk : ThemePalette.Light.TextPrimary;
            btn.FlatAppearance.BorderColor = active ? ThemePalette.Light.Accent : ThemePalette.Light.Border;
        }

        // ---- building ----

        private void BuildLayout()
        {
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = new Padding(0), Padding = new Padding(0) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(_title, 0, 0);
            _scroll.Controls.Add(_sections);
            root.Controls.Add(_scroll, 0, 1);
            var buttons = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill, Margin = new Padding(0),
            };
            buttons.Controls.Add(_close);
            root.Controls.Add(buttons, 0, 2);
            Controls.Add(root);

            _t1.Body.Controls.Add(_listen);
            _t1.Body.Controls.Add(_state);
            _t1.Body.Controls.Add(_stateAction);
            _refusalOfferLabel.Text = RemoteControlOnboardingState.FirstSignInQuestionText(T);
            _refusalOffer.Controls.Add(_refusalOfferLabel);
            var refusalButtons = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, Margin = new Padding(0, 2, 0, 0) };
            var refusalNotNow = new Button { Text = T("Not now"), AutoSize = true, Name = "external-control.refusal-not-now", Margin = new Padding(3, 2, 6, 2) };
            var refusalYes = new Button { Text = T("Yes"), AutoSize = true, Name = "external-control.refusal-yes", Margin = new Padding(3, 2, 3, 2) };
            refusalNotNow.Click += (_, _) => BeginInvoke(new Action(() => AnswerRefusalOffer?.Invoke(false)));
            refusalYes.Click += (_, _) => BeginInvoke(new Action(() => AnswerRefusalOffer?.Invoke(true)));
            refusalButtons.Controls.Add(refusalNotNow);
            refusalButtons.Controls.Add(refusalYes);
            _refusalOffer.Controls.Add(refusalButtons);
            _t1.Body.Controls.Add(_refusalOffer);
            var openLog = new Button { Text = T("Open the full log"), AutoSize = true, Name = "open-log", Margin = new Padding(3, 4, 3, 6) };
            openLog.Click += (_, _) => OpenLog();
            _t5.Body.Controls.Add(_log);
            _t5.Body.Controls.Add(openLog);
            var openLogPersonal = new Button { Text = T("Open the full log"), AutoSize = true, Name = "open-log", Margin = new Padding(3, 4, 3, 6) };
            openLogPersonal.Click += (_, _) => OpenLog();
            _myDevicesLog.Body.Controls.Add(_logPersonal);
            _myDevicesLog.Body.Controls.Add(openLogPersonal);
            _sections.Controls.Add(_t2);
            _sections.Controls.Add(_viewBar);
            _sections.Controls.Add(_viewState);
            foreach (CollapsibleGroup g in new[] { _c1, _c2, _c3, _t1, _myDevices, _t3, _t4, _t5, _myDevicesLog }) _sections.Controls.Add(g);
            ApplyViewVisibility();
            BuildT4();
        }

        /// <summary>T4: one read-only line per verb this program answers remotely (rule 7).</summary>
        private void BuildT4()
        {
            foreach (IGrouping<string, AppCommandSpec> group in RemoteControlWords.RemoteVerbsByClass(AppCommandManifest.Shipped))
            {
                _t4.Body.Controls.Add(MutedLabel(T(RemoteControlWords.ClassCaption(group.Key)), "accepted-class." + group.Key));
                foreach (AppCommandSpec spec in group)
                {
                    string line = Summary(spec.Name);
                    if (spec.RemoteConfirm == RemoteControl.ConfirmDevice) line += " - " + T("Asks on this device every time");
                    _t4.Body.Controls.Add(new Label { Text = line, AutoSize = true, UseMnemonic = false, Margin = new Padding(15, 2, 3, 2) });
                }
            }
        }

        // ---- refreshing ----

        /// <summary>Reads the context's view and redraws the sections whose content changed. UI thread.</summary>
        public void RefreshFromSource()
        {
            if (IsDisposed) return;
            if (_handling > 0 && IsHandleCreated) { BeginInvoke(new Action(RefreshFromSource)); return; }
            RemoteCommandsView view;
            try { view = _source(); }
            catch (Exception ex) when (ex is InvalidOperationException || ex is ArgumentException)
            {
                RemoteCommandsLog.Fault("window-view", ex);
                return;
            }
            _refreshing = true;
            SuspendLayout();
            try
            {
                AutoPickIfNeeded(view);
                ApplyViewVisibility(view);
                _listen.Checked = view.Listening;
                RefreshT1(view);
                RefreshT2(view);
                RefreshMyDevices(view);
                RefreshT3(view);
                RefreshT5(view);
                RefreshController(view);
            }
            finally
            {
                ResumeLayout(true);
                _refreshing = false;
            }
            FitWidths();
        }

        private void RefreshT1(RemoteCommandsView view)
        {
            RemoteThisDeviceState state = RemoteCommandsView.StateOf(view);
            string signature = state + "|" + view.OfferFirstSignInAfterRefusal;
            if (signature == _t1Shown) return;
            _t1Shown = signature;
            _state.Name = RemoteControlWords.ThisDeviceStateId(state);
            string line = RemoteControlWords.ThisDeviceStateLine(state);
            _viewState.Text = T(line);
            switch (state)
            {
                case RemoteThisDeviceState.NoServer: SetState(line, "Open exchange settings", () => OpenExchangeSettings?.Invoke()); break;
                case RemoteThisDeviceState.SignIn: SetState(line, "Sign in again", () => SignInAgain?.Invoke()); break;
                default: SetState(line, null, null); break;
            }
            _refusalOffer.Visible = view.OfferFirstSignInAfterRefusal;
        }

        private void SetState(string line, string? action, Action? handler)
        {
            _state.Text = T(line);
            _stateAction.Visible = action != null;
            _stateAction.Text = action != null ? T(action) : "";
            _stateAction.Name = action == "Sign in again" ? "sign-in" : "open-exchange";
            _stateActionHandler = handler;
        }

        private void RefreshT2(RemoteCommandsView view)
        {
            string signature = string.Join(",", view.Pending.Select(p => p.Id.ToString(CultureInfo.InvariantCulture)));
            _t2.Visible = RemoteControlMyDevices.ShowT2(view); // hidden in personal mode; shown in strict mode only while open (section 4 T2)
            if (signature == _t2Shown) return;
            _t2Shown = signature;
            ClearBody(_t2);
            _countdownLabels.Clear();
            foreach (RemoteConsentPending pending in view.Pending)
            {
                var block = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(3, 4, 3, 8) };
                block.Controls.Add(new Label { Name = "prompt-title", Text = PromptTitle(pending), AutoSize = true, UseMnemonic = false, Font = _boldFont, Margin = new Padding(3, 2, 3, 2) });
                block.Controls.Add(new Label { Text = PromptBody(pending), AutoSize = true, UseMnemonic = false, Margin = new Padding(3, 2, 3, 2) });
                block.Controls.Add(MutedLabel(Localization.Format(T, "Kind: {0}", T(RemoteControlWords.ClassCaption(pending.Risk))), "prompt-kind"));
                Label countdown = MutedLabel(Countdown(pending), "prompt-countdown");
                block.Controls.Add(countdown);
                _countdownLabels.Add(new KeyValuePair<Label, RemoteConsentPending>(countdown, pending));
                var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, Margin = new Padding(0, 2, 0, 0) };
                var allow = new Button { Text = T("Allow"), Name = "allow", AutoSize = true, AccessibleName = T("Allow") + ": " + PromptTitle(pending) };
                var decline = new Button { Text = T("Decline"), Name = "decline", AutoSize = true, AccessibleName = T("Decline") + ": " + PromptTitle(pending) };
                allow.Click += (_, _) => BeginInvoke(new Action(() => pending.Answer?.Invoke(true)));
                decline.Click += (_, _) => BeginInvoke(new Action(() => pending.Answer?.Invoke(false)));
                buttons.Controls.Add(allow);
                buttons.Controls.Add(decline);
                block.Controls.Add(buttons);
                _t2.Body.Controls.Add(block);
            }
            if (view.Pending.Count > 0) _countdown.Start(); else _countdown.Stop();
        }

        private void TickCountdown()
        {
            foreach (KeyValuePair<Label, RemoteConsentPending> pair in _countdownLabels)
                if (!pair.Key.IsDisposed) pair.Key.Text = Countdown(pair.Value);
        }

        private void RefreshMyDevices(RemoteCommandsView view)
        {
            bool showUpgrade = RemoteControlMyDevices.ShowUpgradeOffer(view);
            bool showServerUpdate = RemoteControlMyDevices.ShowServerUpdate(view);
            List<MyDeviceRow> rows = view.PersonalMode ? RemoteControlMyDevices.BuildRows(view) : new List<MyDeviceRow>();
            var sb = new StringBuilder(view.PersonalMode ? "personal" : "strict");
            sb.Append('|').Append(showUpgrade).Append('|').Append(showServerUpdate);
            foreach (MyDeviceRow r in rows)
            {
                sb.Append(';').Append(r.EntryId).Append(',').Append(r.DeviceId).Append(',').Append(r.Name)
                  .Append(',').Append(r.Product).Append(',').Append(r.Online).Append(',').Append(r.LastSeenUtcTicks)
                  .Append(',').Append(r.CommandCapable).Append(',').Append(r.CircleCapable).Append(',').Append(r.CircleVerified);
            }
            string signature = sb.ToString();
            if (signature == _myDevicesShown) return;
            _myDevicesShown = signature;

            ClearBody(_myDevices);
            if (!view.PersonalMode)
            {
                if (!showUpgrade) return;
                var upgrade = new Button
                {
                    Text = T("Make your devices work together without questions"),
                    Name = RemoteControlMyDevices.UpgradeOfferId,
                    AutoSize = true,
                    Margin = new Padding(3, 4, 3, 4),
                };
                upgrade.Click += (_, _) => OpenLinkScreen?.Invoke();
                _myDevices.Body.Controls.Add(upgrade);
                return;
            }

            var add = new Button
            {
                Text = T("Add device"),
                Name = RemoteControlMyDevices.AddId,
                AutoSize = true,
                Margin = new Padding(3, 4, 3, 6),
            };
            add.Click += (_, _) => OpenLinkScreen?.Invoke();
            _myDevices.Body.Controls.Add(add);

            if (showServerUpdate)
            {
                var serverNote = MutedLabel(
                    T("This server needs an update for personal mode. The program keeps working as before."),
                    RemoteControlMyDevices.ServerUpdateId);
                serverNote.ForeColor = ThemePalette.Light.Warning;
                _myDevices.Body.Controls.Add(serverNote);
            }

            if (rows.Count == 0)
            {
                _myDevices.Body.Controls.Add(MutedLabel(
                    T("No linked devices yet. Add a device to open its files and control it."),
                    RemoteControlMyDevices.EmptyId));
                return;
            }

            if (rows.Any(r => r.NeedsUpdateDevice))
            {
                var updateNote = MutedLabel(
                    T("Update the program on this device to link it"),
                    RemoteControlMyDevices.UpdateDeviceId);
                updateNote.ForeColor = ThemePalette.Light.Warning;
                _myDevices.Body.Controls.Add(updateNote);
            }

            foreach (MyDeviceRow item in rows)
            {
                MyDeviceRow captured = item;
                var rowPanel = new FlowLayoutPanel
                {
                    Name = captured.ElementId,
                    FlowDirection = FlowDirection.LeftToRight,
                    WrapContents = true,
                    AutoSize = true,
                    Margin = new Padding(3, 3, 3, 4),
                    Tag = "t3-wrap",
                };
                var label = new Label
                {
                    Text = RemoteControlMyDevices.FormatRowLabel(captured, T),
                    AutoSize = true,
                    UseMnemonic = false,
                    ForeColor = captured.NeedsUpdateDevice ? ThemePalette.Light.Warning : ThemePalette.Light.TextPrimary,
                    Margin = new Padding(0, 6, 8, 2),
                };
                rowPanel.Controls.Add(label);
                if (!captured.NeedsUpdateDevice)
                {
                    var controlBtn = new Button
                    {
                        Text = T("Control"),
                        Name = captured.ControlElementId,
                        AutoSize = true,
                        Enabled = captured.CanControl,
                        Margin = new Padding(0, 2, 6, 2),
                    };
                    controlBtn.Click += (_, _) =>
                    {
                        _activeView = "control";
                        _config.ExternalControlView = "control";
                        _config.SaveExternalControlWindow();
                        ApplyViewVisibility();
                        _openFormVerb = "";
                        _formError = "";
                        _showOptionalArgs = false;
                        _handling++;
                        try { PickTarget?.Invoke(captured.EntryId, captured.DeviceId); }
                        finally { _handling--; }
                        RefreshFromSourceLater(force: true);
                    };
                    rowPanel.Controls.Add(controlBtn);
                }
                var removeBtn = new Button
                {
                    Text = T("Remove"),
                    Name = captured.RemoveElementId,
                    AutoSize = true,
                    Margin = new Padding(0, 2, 3, 2),
                };
                removeBtn.Click += (_, _) => BeginInvoke(new Action(() => RemoveDevice?.Invoke(captured.EntryId, captured.DeviceId)));
                rowPanel.Controls.Add(removeBtn);
                _myDevices.Body.Controls.Add(rowPanel);
            }
        }

        private void RefreshT3(RemoteCommandsView view)
        {
            List<RemoteAccessDeviceEntry> devices = RemoteControlAccessTable.FlattenDevices(view);
            List<RemoteAccessDeviceEntry> all = RemoteControlAccessTable.FlattenTargets(view);
            string selectedKey = view.Listening ? RemoteControlAccessTable.ResolveSelection(_t3SelectedDevice, all) : "";
            var sb = new StringBuilder(view.Listening ? "on" : "off");
            sb.Append("|sel:").Append(selectedKey).Append("|undo:").Append(_t3Undo?.ChangedCount ?? -1).Append("|fail:").Append(_t3SaveFailed);
            foreach (RemoteNewDevicePending offer in view.PendingNewDevices)
                sb.Append("|offer:").Append(offer.EntryId).Append(',').Append(offer.DeviceId).Append(',').Append(offer.DeviceName);
            foreach (RemoteCommandsEntryView e in view.Entries)
            {
                sb.Append('|').Append(e.EntryId).Append(':').Append(e.Label);
                if (e.NewDevices != null)
                    foreach (KeyValuePair<string, string> v in e.NewDevices.Verbs.OrderBy(v => v.Key, StringComparer.Ordinal))
                        sb.Append(',').Append(v.Key).Append('=').Append(v.Value);
                foreach (RemoteCommandsDeviceView d in e.Devices)
                {
                    sb.Append(';').Append(d.DeviceId).Append(',').Append(d.Name).Append(',').Append(d.Product).Append(',').Append(d.Online)
                      .Append(',').Append(d.LastSeenUtcTicks).Append(',').Append(d.CommandCapable).Append(',').Append(d.Allowed);
                    foreach (KeyValuePair<string, string> v in d.Verbs.OrderBy(v => v.Key, StringComparer.Ordinal))
                        sb.Append(',').Append(v.Key).Append('=').Append(v.Value);
                }
            }
            string signature = sb.ToString();
            if (signature == _t3Shown) return;
            _t3Shown = signature;

            Control? focused = ActiveControl;
            string? focusName = focused != null && _t3.Body.ContainsFocus ? focused.Name : null;
            ClearBody(_t3);
            if (!view.Listening)
            {
                _t3.Body.Controls.Add(MutedLabel(T("Turn on listening to choose devices."), "t3-off"));
                return;
            }
            foreach (RemoteNewDevicePending offer in view.PendingNewDevices)
            {
                RemoteNewDevicePending item = offer;
                var offerPanel = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(3, 4, 3, 8) };
                offerPanel.Controls.Add(new Label { Text = RemoteControlOnboardingState.NewDeviceQuestionText(item.DeviceName, T), AutoSize = true, UseMnemonic = false, Font = _boldFont, Margin = new Padding(3, 2, 3, 4) });
                var offerButtons = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, Margin = new Padding(0, 2, 0, 0) };
                var notNow = new Button { Text = T("Not now"), AutoSize = true, Name = "not-now", Margin = new Padding(3, 2, 6, 2) };
                var yes = new Button { Text = T("Yes"), AutoSize = true, Name = "yes", Margin = new Padding(3, 2, 3, 2) };
                notNow.Click += (_, _) => BeginInvoke(new Action(() => item.Answer?.Invoke(false)));
                yes.Click += (_, _) => BeginInvoke(new Action(() => item.Answer?.Invoke(true)));
                offerButtons.Controls.Add(notNow);
                offerButtons.Controls.Add(yes);
                offerPanel.Controls.Add(offerButtons);
                _t3.Body.Controls.Add(offerPanel);
            }

            if (devices.Count == 0)
            {
                if (view.PendingNewDevices.Count == 0)
                    _t3.Body.Controls.Add(MutedLabel(T("No other device of your account can send commands yet. Sign in on it with the same account."), "t3-empty"));
                return;
            }

            _t3SelectedDevice = selectedKey;
            List<RemoteAccessDeviceEntry> targets = string.Equals(selectedKey, RemoteControlAccessTable.AllDevicesKey, StringComparison.Ordinal)
                ? devices
                : all.Where(d => string.Equals(d.Key, selectedKey, StringComparison.Ordinal)).ToList();

            var pickerBar = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true,
                Margin = new Padding(3, 2, 3, 4), Tag = "t3-wrap",
            };
            pickerBar.Controls.Add(new Label
            {
                Name = "t3-for-label", Text = T("Set up for"), AutoSize = true, UseMnemonic = false, Font = _boldFont,
                Margin = new Padding(0, 6, 8, 2),
            });
            var choices = new List<(string Key, string Id, string Caption, bool Enabled)>
            {
                (RemoteControlAccessTable.AllDevicesKey, "all-devices",
                    Localization.Format(T, "All devices ({0})", devices.Count.ToString(CultureInfo.InvariantCulture)), true),
            };
            int templates = 0;
            foreach (RemoteAccessDeviceEntry template in all.Where(t => t.IsTemplate))
            {
                choices.Add((template.Key, ++templates == 1 ? "new-devices" : "new-devices." + templates.ToString(CultureInfo.InvariantCulture),
                    RemoteControlAccessTable.FormatDevicePickerLabel(template, T3Groups, T), true));
            }
            for (int i = 0; i < devices.Count; i++)
            {
                RemoteAccessDeviceEntry entry = devices[i];
                choices.Add((entry.Key, RemoteControlWords.DeviceIdAt(i),
                    RemoteControlAccessTable.FormatDevicePickerLabel(entry, T3Groups, T), true));
            }
            Button picker = DevicePicker("t3-for", T("Set up for"), choices, selectedKey, next =>
            {
                if (_refreshing || string.Equals(next, _t3SelectedDevice, StringComparison.Ordinal)) return;
                _t3SelectedDevice = next;
                _t3Undo = null;
                _t3SaveFailed = false;
                RefreshFromSourceLater(force: true);
            });
            pickerBar.Controls.Add(picker);
            _t3.Body.Controls.Add(pickerBar);

            var bulkBar = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true,
                Margin = new Padding(3, 2, 3, 4), Tag = "t3-wrap",
            };
            AddBulkButton(bulkBar, "bulk-none", T("Deny everything"), RemoteBulkOp.None, all, selectedKey);
            AddBulkButton(bulkBar, "bulk-safe", T("Safe only"), RemoteBulkOp.Safe, all, selectedKey);
            AddBulkButton(bulkBar, "bulk-ask", T("Ask about everything"), RemoteBulkOp.Ask, all, selectedKey);
            AddBulkButton(bulkBar, "bulk-always", T("Allow everything"), RemoteBulkOp.Always, all, selectedKey);
            if (!string.Equals(selectedKey, RemoteControlAccessTable.AllDevicesKey, StringComparison.Ordinal) && devices.Any(d => d.Key == selectedKey) && devices.Count > 1)
                AddBulkButton(bulkBar, "bulk-copy", T("Same for all devices"), RemoteBulkOp.CopyToAll, all, selectedKey);
            AddBulkButton(bulkBar, "bulk-all-to-all", T("Allow everything to all devices"), RemoteBulkOp.AllToAll, all, selectedKey);
            _t3.Body.Controls.Add(bulkBar);

            if (_t3Undo != null)
            {
                var undoBar = new FlowLayoutPanel
                {
                    FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true,
                    Margin = new Padding(3, 2, 3, 4), Tag = "t3-wrap",
                };
                undoBar.Controls.Add(new Label
                {
                    Name = "bulk-done",
                    Text = Localization.Format(T, "Changed: {0}", _t3Undo.ChangedCount.ToString(CultureInfo.InvariantCulture)),
                    AutoSize = true, UseMnemonic = false, ForeColor = ThemePalette.Light.TextMuted,
                    Margin = new Padding(0, 6, 8, 2),
                });
                var undoBtn = new Button
                {
                    Text = T("Put it back"), AutoSize = true, Name = "undo",
                    Margin = new Padding(0, 2, 3, 2),
                };
                undoBtn.Click += (_, _) => UndoT3Change(all);
                undoBar.Controls.Add(undoBtn);
                _t3.Body.Controls.Add(undoBar);
            }

            if (_t3SaveFailed)
            {
                _t3.Body.Controls.Add(new Label
                {
                    Name = "save-failed", Text = T("This change was not saved. Try again."), AutoSize = true, UseMnemonic = false,
                    ForeColor = ThemePalette.Light.Danger, Margin = new Padding(3, 2, 3, 4),
                });
            }

            int colWidth = MeasureT3LevelColumnWidth();
            int tableWidth = Math.Max(420, _scroll.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 48);
            var table = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true,
                Margin = new Padding(3, 4, 3, 4),
            };
            table.Controls.Add(BuildT3HeaderRow(tableWidth, colWidth));
            foreach (RemoteAccessGroupSpec g in T3Groups)
            {
                table.Controls.Add(BuildT3GroupRow(g, targets, all, selectedKey, tableWidth, colWidth));
                foreach (RemoteAccessRowSpec r in g.Rows)
                    table.Controls.Add(BuildT3CommandRow(r, targets, all, selectedKey, tableWidth, colWidth));
            }
            _t3.Body.Controls.Add(table);

            if (focusName != null)
            {
                Control? again = _t3.Body.Controls.Find(focusName, true).FirstOrDefault();
                if (again != null && again.CanFocus) again.Focus();
            }
        }

        private void AddBulkButton(FlowLayoutPanel bar, string id, string caption, RemoteBulkOp op,
            List<RemoteAccessDeviceEntry> devices, string selectedKey)
        {
            RemoteAccessPlannedChange preview = RemoteControlAccessTable.PlanBulk(devices, selectedKey, T3Groups, op, AppCommandManifest.Shipped);
            var btn = new Button
            {
                Text = caption, AutoSize = true, Name = id,
                Enabled = preview.ChangedCount > 0, Margin = new Padding(0, 2, 6, 2),
            };
            btn.Click += (_, _) =>
            {
                RemoteAccessPlannedChange plan = RemoteControlAccessTable.PlanBulk(devices, selectedKey, T3Groups, op, AppCommandManifest.Shipped);
                ApplyT3Plan(plan, devices.Count(d => !d.IsTemplate), selectedKey, isSingleRowSingleDevice: false);
            };
            bar.Controls.Add(btn);
        }

        private int MeasureT3LevelColumnWidth()
        {
            string[] heads = { T("Never"), T("Ask"), T("Always") };
            int maxText = heads.Max(h => TextRenderer.MeasureText(h, _boldFont ?? Font).Width);
            return Math.Max(56, Math.Min(92, maxText + 16));
        }

        private TableLayoutPanel CreateT3RowPanel(int tableWidth, int colWidth)
        {
            var row = new TableLayoutPanel
            {
                ColumnCount = 4, RowCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Width = tableWidth, Margin = new Padding(0), Padding = new Padding(0, 3, 0, 3),
                Tag = "t3-row:" + colWidth.ToString(CultureInfo.InvariantCulture),
            };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, colWidth));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, colWidth));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, colWidth));
            return row;
        }

        private Control BuildT3HeaderRow(int tableWidth, int colWidth)
        {
            TableLayoutPanel row = CreateT3RowPanel(tableWidth, colWidth);
            row.Controls.Add(new Label
            {
                Name = "col-command", Text = T("Command"), AutoSize = true, UseMnemonic = false, Font = _boldFont,
                Anchor = AnchorStyles.Left, Margin = new Padding(4, 4, 4, 4),
            }, 0, 0);
            string[] titles = { T("Never"), T("Ask"), T("Always") };
            string[] ids = { "col-none", "col-ask", "col-always" };
            for (int i = 0; i < 3; i++)
            {
                row.Controls.Add(new Label
                {
                    Name = ids[i], Text = titles[i], AutoSize = true, UseMnemonic = false, Font = _boldFont,
                    Anchor = AnchorStyles.None, TextAlign = ContentAlignment.MiddleCenter, Margin = new Padding(2, 4, 2, 4),
                }, i + 1, 0);
            }
            return row;
        }

        private Control BuildT3GroupRow(RemoteAccessGroupSpec group, List<RemoteAccessDeviceEntry> targets,
            List<RemoteAccessDeviceEntry> allDevices, string selectedKey, int tableWidth, int colWidth)
        {
            TableLayoutPanel row = CreateT3RowPanel(tableWidth, colWidth);
            row.BackColor = ThemePalette.Light.SurfaceAlternate;
            string caption = T(RemoteControlWords.ClassCaption(group.RiskClass));
            int capWidth = Math.Max(140, tableWidth - 3 * colWidth - 16);
            row.Controls.Add(new Label
            {
                Name = "class-" + group.RiskClass, Text = caption, AutoSize = true, UseMnemonic = false, Font = _boldFont,
                MaximumSize = new Size(capWidth, 0), Anchor = AnchorStyles.Left,
                Margin = new Padding(4, 4, 6, 4), Tag = "t3-cap",
            }, 0, 0);

            string? selectedCol = RemoteControlAccessTable.GroupSelectedColumn(targets, group);
            AddT3RadioCells(row, "cell.class-" + group.RiskClass, caption, selectedCol,
                offerAlways: !group.AllDeviceConfirm,
                colId =>
                {
                    RemoteAccessPlannedChange plan = RemoteControlAccessTable.PlanCell(
                        allDevices, selectedKey, T3Groups, isGroup: true, group.RiskClass, null, colId, AppCommandManifest.Shipped);
                    ApplyT3Plan(plan, allDevices.Count(d => !d.IsTemplate), selectedKey, isSingleRowSingleDevice: false);
                });
            return row;
        }

        private Control BuildT3CommandRow(RemoteAccessRowSpec cmdRow, List<RemoteAccessDeviceEntry> targets,
            List<RemoteAccessDeviceEntry> allDevices, string selectedKey, int tableWidth, int colWidth)
        {
            TableLayoutPanel row = CreateT3RowPanel(tableWidth, colWidth);
            row.Name = "row." + RemoteControlWords.VerbId(cmdRow.Id);
            string caption = cmdRow.IsBasics ? T("See that this program is on and what it can do") : Summary(cmdRow.Id);
            int capWidth = Math.Max(140, tableWidth - 3 * colWidth - 24);
            var textCol = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true,
                Anchor = AnchorStyles.Left, Margin = new Padding(12, 2, 6, 2),
            };
            textCol.Controls.Add(new Label
            {
                Text = caption, AutoSize = true, UseMnemonic = false,
                MaximumSize = new Size(capWidth, 0), Margin = new Padding(0), Tag = "t3-cap",
            });
            string? level = RemoteControlAccessTable.CommonRowLevel(targets, cmdRow, out bool mixed);
            if (mixed)
            {
                textCol.Controls.Add(new Label
                {
                    Name = "mixed", Text = T("differs"), AutoSize = true, UseMnemonic = false,
                    ForeColor = ThemePalette.Light.Warning, Margin = new Padding(0, 1, 0, 0),
                });
            }
            if (cmdRow.IsDeviceConfirm)
            {
                textCol.Controls.Add(new Label
                {
                    Name = "asks-here", Text = T("Asks on this device every time"), AutoSize = true, UseMnemonic = false,
                    ForeColor = ThemePalette.Light.TextMuted, MaximumSize = new Size(capWidth, 0),
                    Margin = new Padding(0, 1, 0, 0), Tag = "t3-cap",
                });
            }
            row.Controls.Add(textCol, 0, 0);

            bool singleRowSingleDevice = !string.Equals(selectedKey, RemoteControlAccessTable.AllDevicesKey, StringComparison.Ordinal);
            AddT3RadioCells(row, "cell." + RemoteControlWords.VerbId(cmdRow.Id), caption, level,
                offerAlways: !cmdRow.IsDeviceConfirm,
                colId =>
                {
                    RemoteAccessPlannedChange plan = RemoteControlAccessTable.PlanCell(
                        allDevices, selectedKey, T3Groups, isGroup: false, cmdRow.RiskClass, cmdRow.Id, colId, AppCommandManifest.Shipped);
                    ApplyT3Plan(plan, allDevices.Count(d => !d.IsTemplate), selectedKey, singleRowSingleDevice);
                });
            return row;
        }

        private void AddT3RadioCells(TableLayoutPanel row, string baseName, string rowCaption, string? selectedCol,
            bool offerAlways, Action<string> onActivate)
        {
            var cols = new List<(string Id, string FullWord, int ColIndex)>
            {
                (RemoteControlAccessTable.ColumnNone, T("No access"), 1),
                (RemoteControlAccessTable.ColumnAsk, T("Ask each time"), 2),
            };
            if (offerAlways)
                cols.Add((RemoteControlAccessTable.ColumnAlways, T("Always allow"), 3));

            var cells = new List<RadioButton>(cols.Count);
            int tabStopIndex = cols.FindIndex(c => string.Equals(c.Id, selectedCol, StringComparison.Ordinal));
            if (tabStopIndex < 0) tabStopIndex = 0;

            for (int i = 0; i < cols.Count; i++)
            {
                (string Id, string FullWord, int ColIndex) spec = cols[i];
                var radio = new RadioButton
                {
                    Text = "", AutoCheck = false, AutoSize = false, Size = new Size(20, 20),
                    CheckAlign = ContentAlignment.MiddleCenter, Anchor = AnchorStyles.None,
                    Checked = string.Equals(spec.Id, selectedCol, StringComparison.Ordinal),
                    TabStop = i == tabStopIndex,
                    Name = baseName + "." + spec.Id,
                    AccessibleName = rowCaption + ", " + spec.FullWord,
                    AccessibleRole = AccessibleRole.RadioButton,
                    Margin = new Padding(0),
                };
                int cellIdx = i;
                string chosenId = spec.Id;
                radio.Click += (_, _) => onActivate(chosenId);
                radio.PreviewKeyDown += (_, e) =>
                {
                    if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right || e.KeyCode == Keys.Home || e.KeyCode == Keys.End)
                        e.IsInputKey = true;
                };
                radio.KeyDown += (_, e) =>
                {
                    bool rtl = RightToLeft == RightToLeft.Yes;
                    int next = -1;
                    if (e.KeyCode == Keys.Left) next = rtl ? cellIdx + 1 : cellIdx - 1;
                    else if (e.KeyCode == Keys.Right) next = rtl ? cellIdx - 1 : cellIdx + 1;
                    else if (e.KeyCode == Keys.Home) next = 0;
                    else if (e.KeyCode == Keys.End) next = cells.Count - 1;
                    else if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
                    {
                        e.Handled = true;
                        e.SuppressKeyPress = true;
                        onActivate(chosenId);
                        return;
                    }
                    if (next >= 0 && next < cells.Count && next != cellIdx)
                    {
                        e.Handled = true;
                        foreach (RadioButton rb in cells) rb.TabStop = false;
                        cells[next].TabStop = true;
                        cells[next].Focus();
                    }
                };
                cells.Add(radio);
                row.Controls.Add(radio, spec.ColIndex, 0);
            }
        }

        private void ApplyT3Plan(RemoteAccessPlannedChange plan, int totalDeviceCount, string selectedKey, bool isSingleRowSingleDevice)
        {
            if (plan.ChangedCount == 0)
            {
                RefreshFromSourceLater(force: true);
                return;
            }
            RemoteAlwaysConfirmation? confirm = RemoteControlAccessTable.BuildAlwaysConfirmation(
                plan, selectedKey, totalDeviceCount, isSingleRowSingleDevice, _t3ConfirmedAlways, T);
            if (confirm != null)
            {
                if (!ConfirmAlways(confirm))
                {
                    RefreshFromSourceLater(force: true);
                    return;
                }
                foreach (string k in confirm.ConfirmKeys)
                    _t3ConfirmedAlways.Add(k);
            }
            bool saved;
            _handling++;
            try { saved = ApplyGrants?.Invoke(plan.Updates) ?? false; }
            finally { _handling--; }
            if (saved)
            {
                _t3SaveFailed = false;
                _t3Undo = plan.RecordsUndo ? plan : null;
            }
            else
            {
                _t3SaveFailed = true;
            }
            RefreshFromSourceLater(force: true);
        }

        private void UndoT3Change(List<RemoteAccessDeviceEntry> devices)
        {
            RemoteAccessPlannedChange? undo = _t3Undo;
            if (undo == null) return;
            var liveKeys = new HashSet<string>(devices.Select(d => d.Key), StringComparer.Ordinal);
            List<RemoteGrantDeviceUpdate> restore = undo.UndoSnapshot
                .Where(u => liveKeys.Contains(u.EntryId + "|" + u.DeviceId))
                .ToList();
            if (restore.Count == 0)
            {
                _t3Undo = null;
                RefreshFromSourceLater(force: true);
                return;
            }
            bool saved;
            _handling++;
            try { saved = ApplyGrants?.Invoke(restore) ?? false; }
            finally { _handling--; }
            if (saved)
            {
                _t3SaveFailed = false;
                _t3Undo = null;
            }
            else
            {
                _t3SaveFailed = true;
            }
            RefreshFromSourceLater(force: true);
        }

        /// <summary><c>always-title</c> / <c>always-body</c> / <c>bulk-always-body</c>; Cancel holds the focus.</summary>
        private bool ConfirmAlways(RemoteAlwaysConfirmation confirm)
            => ConfirmDialog.ShowDangerousChoice(this, _language, confirm.Title + "\n\n" + confirm.Body, T("Always allow"), T("Cancel"));

        private void RefreshT5(RemoteCommandsView view)
        {
            List<string> lines = RemoteControlWords.Recent(view.Log, T);
            string text = lines.Count == 0 ? T("No requests yet.") : string.Join("\n", lines);
            if (text == _t5Shown) return;
            _t5Shown = text;
            string name = lines.Count == 0 ? "t5-empty" : "recent-requests";
            _log.Name = name;
            _log.Text = text;
            _logPersonal.Name = name;
            _logPersonal.Text = text;
        }

        // ---- the controller half (REMOTE-CONTROL rule 25, `WINDOW.md` sections C1 to C3)

        private void AutoPickIfNeeded(RemoteCommandsView view)
        {
            if (_autoPicked || _activeView != "control" || view.Controller?.Chosen != null || view.Targets.Count == 0)
                return;
            RemoteTargetRowView? pick = null;
            if (!string.IsNullOrEmpty(_config.ExternalControlTarget))
            {
                pick = view.Targets.FirstOrDefault(r =>
                    r.Device.Online && string.Equals(r.EntryId + "|" + r.Device.DeviceId, _config.ExternalControlTarget, StringComparison.Ordinal));
            }
            pick ??= view.Targets.FirstOrDefault(r => r.Device.Online);
            if (pick == null) return;
            _autoPicked = true;
            _handling++;
            try { PickTarget?.Invoke(pick.EntryId, pick.Device.DeviceId); }
            finally { _handling--; }
        }

        /// <summary>C1: device dropdown with reachable first and unreachable last/unpickable, plus auto-filled state line.</summary>
        private void RefreshC1(RemoteCommandsView view)
        {
            List<RemoteTargetRowView> sorted = RemoteControlPanel.SortTargets(view.Targets);
            RemoteController.RemoteTargetDevice? chosen = view.Controller?.Chosen;
            string chosenKey = chosen != null ? view.Controller!.ChosenEntry + "|" + view.Controller.ChosenDevice : "";
            string stateLine = chosen != null ? RemoteControlPanel.FormatStateLine(chosen, T) : "";

            var sb = new StringBuilder();
            foreach (RemoteTargetRowView row in sorted)
                sb.Append('|').Append(row.EntryId).Append(';').Append(row.Device.DeviceId).Append(',').Append(row.Device.Name)
                  .Append(',').Append(row.Device.Product).Append(',').Append(row.Device.Online).Append(',').Append(row.Device.LastSeenUtcTicks);
            sb.Append("/c:").Append(chosenKey).Append("/s:").Append(stateLine);
            bool noAccount = view.Entries.Count == 0;
            if (sorted.Count == 0) sb.Clear().Append(noAccount ? "no-account" : "none");
            string signature = sb.ToString();
            if (signature == _c1Shown) return;
            _c1Shown = signature;
            ClearBody(_c1);
            if (noAccount)
            {
                _c1.Body.Controls.Add(MutedLabel(T(RemoteControlWords.NoAccountLine), "c1-no-account"));
                var open = new Button { Text = T("Open exchange settings"), AutoSize = true, Name = "c1-open-exchange", Margin = new Padding(3, 3, 3, 6) };
                open.Click += (_, _) => OpenExchangeSettings?.Invoke();
                _c1.Body.Controls.Add(open);
                return;
            }
            if (sorted.Count == 0)
            {
                _c1.Body.Controls.Add(MutedLabel(T("No device of your account accepts commands yet. On that device open External control and turn on listening."), "c1-empty"));
                return;
            }

            var choices = new List<(string Key, string Id, string Caption, bool Enabled)>();
            for (int i = 0; i < sorted.Count; i++)
            {
                RemoteTargetRowView row = sorted[i];
                string key = row.EntryId + "|" + row.Device.DeviceId;
                string name = RemoteControlWords.CleanName(row.Device.Name);
                string program = RemoteControlWords.ProgramName(row.Device.Product);
                string presence = Presence(row.Device.Online, row.Device.LastSeenUtcTicks);
                string label = string.Join(" - ", new[] { name, program, presence }.Where(value => value.Length > 0));
                choices.Add((key, RemoteControlWords.DeviceIdAt(i), label, row.Device.Online));
            }

            Button picker = DevicePicker("device", T("Devices you can control"), choices, chosenKey, selected =>
            {
                if (_refreshing || string.Equals(selected, chosenKey, StringComparison.Ordinal)) return;
                RemoteTargetRowView match = sorted[choices.FindIndex(choice => choice.Key == selected)];
                _openFormVerb = "";
                _formError = "";
                _showOptionalArgs = false;
                _handling++;
                try { PickTarget?.Invoke(match.EntryId, match.Device.DeviceId); }
                finally { _handling--; }
                _c2.Expanded = true;
            });
            _c1.Body.Controls.Add(picker);

            if (chosen != null)
            {
                bool several = sorted.Select(t => t.EntryId).Distinct().Count() > 1;
                RemoteTargetRowView? chosenRow = sorted.FirstOrDefault(r => string.Equals(r.Device.DeviceId, chosen.DeviceId, StringComparison.Ordinal));
                var lines = new List<string>();
                string sub = string.Join(" - ", new[]
                {
                    RemoteControlWords.ProgramName(chosen.Product),
                    T("Exchange server"),
                    Presence(chosen.Online, chosen.LastSeenUtcTicks),
                }.Where(s => s.Length > 0));
                if (sub.Length > 0) lines.Add(sub);
                if (stateLine.Length > 0) lines.Add(stateLine);
                if (several && chosenRow != null) lines.Add(chosenRow.Label);
                if (lines.Count > 0) _c1.Body.Controls.Add(MutedLabel(string.Join("\n", lines), "device-state"));
            }
        }

        /// <summary>C2: intent-grouped one-press command panel, sliders, inline forms, list rows, and disabled disallowed commands.</summary>
        private void RefreshC2(RemoteCommandsView view)
        {
            RemoteController.ControllerSnapshot? controller = view.Controller;
            RemoteController.RemoteTargetDevice? device = controller?.Chosen;
            var sb = new StringBuilder(controller == null ? "none" : controller.ChosenDevice + "/" + controller.ChosenEntry);
            if (device != null)
            {
                sb.Append('/').Append(device.CliVersion).Append('/').Append(device.CommandsLang)
                  .Append('/').Append(controller!.PowerCountdownActive).Append('/').Append(controller.ActiveAskQuestionId);
                foreach (RemoteTargetVerb verb in device.Verbs)
                    sb.Append(';').Append(verb.Name).Append(',').Append(verb.RemoteAccess).Append(',').Append(verb.RemoteTitle);
                sb.Append("/w:").Append(string.Join(",", controller.WaitingGroups.Keys.OrderBy(k => k, StringComparer.Ordinal)));
                foreach (KeyValuePair<string, RemoteTargetAnswer> ga in device.GroupAnswers.OrderBy(p => p.Key, StringComparer.Ordinal))
                    sb.Append("/ga:").Append(ga.Key).Append('=').Append(RemoteControlPanel.FormatAnswer(ga.Value, T));
                foreach (KeyValuePair<string, RemoteTargetAnswer> la in device.ListAnswers.OrderBy(p => p.Key, StringComparer.Ordinal))
                    sb.Append("/la:").Append(la.Key).Append('=').Append(la.Value.Data?.Count ?? 0).Append(',').Append(la.Value.Outcome);
                sb.Append("/v:").Append(device.VolumePercent).Append(',').Append(device.VolumeMuted).Append(',').Append(device.BrightnessPercent);
                sb.Append("/f:").Append(_openFormVerb).Append(',').Append(_showOptionalArgs).Append(',').Append(_notAllowedExpanded).Append(',').Append(_formError);
            }
            string signature = sb.ToString();
            if (signature == _c2Shown) return;
            _c2Shown = signature;
            ClearBody(_c2);
            if (controller == null || device == null)
            {
                _c2.Body.Controls.Add(MutedLabel(T("Pick a device in Devices you can control.")));
                return;
            }
            if (device.Verbs.Count == 0)
            {
                bool waiting = controller.WaitingVerb.Length > 0 || device.LastAnswer == null;
                _c2.Body.Controls.Add(MutedLabel(
                    waiting
                        ? T("Waiting for the answer..")
                        : RemoteControlPanel.FormatAnswer(device.LastAnswer!, T),
                    waiting
                        ? "waiting"
                        : "answer." + RemoteControlWords.VerbId(device.LastAnswer!.Verb)));
                return;
            }

            PanelModel panel = RemoteControlPanel.BuildPanel(device, controller.PowerCountdownActive, controller.ActiveAskQuestionId, T);
            var grid = new TableLayoutPanel
            {
                ColumnCount = 2,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = new Padding(0, 2, 0, 4),
            };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));

            for (int idx = 0; idx < panel.Groups.Count; idx++)
            {
                PanelGroup group = panel.Groups[idx];
                bool groupWaiting = controller.WaitingGroups.ContainsKey(group.Id);
                var box = new FlowLayoutPanel
                {
                    FlowDirection = FlowDirection.TopDown,
                    WrapContents = false,
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    BorderStyle = BorderStyle.FixedSingle,
                    Padding = new Padding(8, 6, 8, 6),
                    Margin = new Padding(3, 3, 6, 6),
                };
                box.Controls.Add(new Label
                {
                    Name = RemoteControlWords.PanelGroupElementId(group.Id),
                    Text = group.Heading,
                    AutoSize = true,
                    UseMnemonic = false,
                    Font = _boldFont,
                    Margin = new Padding(2, 0, 2, 4),
                });

                List<PanelItem> buttons = group.Items.Where(i => i.Kind == PanelItemKind.Button || i.Kind == PanelItemKind.FormTrigger).ToList();
                if (buttons.Count > 0)
                {
                    var btnFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = new Padding(0, 0, 0, 4) };
                    foreach (PanelItem item in buttons)
                    {
                        PanelItem captured = item;
                        bool canRunWhileWaiting = RemoteControlPanel.IsOutOfBandCancelVerb(captured.Verb.Name);
                        var btn = new Button
                        {
                            Text = captured.Caption,
                            AutoSize = true,
                            Name = "do." + RemoteControlWords.VerbId(captured.ActionKey),
                            Enabled = canRunWhileWaiting || !groupWaiting,
                            Margin = new Padding(2, 2, 4, 2),
                        };
                        btn.Click += (_, _) =>
                        {
                            if (_refreshing) return;
                            if (captured.Kind == PanelItemKind.FormTrigger)
                            {
                                _openFormVerb = _openFormVerb == captured.Verb.Name ? "" : captured.Verb.Name;
                                _formError = "";
                                _showOptionalArgs = false;
                                RefreshFromSourceLater(force: true);
                            }
                            else
                            {
                                SendVerb(controller.ChosenEntry, controller.ChosenDevice, device, captured.Verb, captured.Caption, captured.FixedArgs);
                            }
                        };
                        btnFlow.Controls.Add(btn);
                    }
                    box.Controls.Add(btnFlow);
                }

                foreach (PanelItem slider in group.Items.Where(i => i.Kind == PanelItemKind.VolumeSlider || i.Kind == PanelItemKind.BrightnessSlider))
                {
                    PanelItem captured = slider;
                    string draftKey = controller.ChosenDevice + "|" + captured.ActionKey;
                    int initial = _sliderDrafts.TryGetValue(draftKey, out int draft) ? draft : captured.SliderValue;
                    string argName = captured.Verb.Args.FirstOrDefault(a => a.Kind == "int")?.Name
                        ?? (captured.Kind == PanelItemKind.VolumeSlider ? "level" : "percent");
                    var lbl = new Label
                    {
                        Text = captured.Caption + ": " + initial.ToString(CultureInfo.InvariantCulture) + "%",
                        AutoSize = true,
                        UseMnemonic = false,
                        Margin = new Padding(2, 2, 2, 0),
                    };
                    var track = new TrackBar
                    {
                        Minimum = 0,
                        Maximum = 100,
                        TickFrequency = 10,
                        SmallChange = 5,
                        LargeChange = 10,
                        Value = Math.Max(0, Math.Min(100, initial)),
                        Width = 220,
                        AutoSize = true,
                        Name = "do." + RemoteControlWords.VerbId(captured.ActionKey),
                        Enabled = !groupWaiting,
                    };
                    bool dirty = false;
                    void CommitSlider()
                    {
                        if (_refreshing || !dirty) return;
                        dirty = false;
                        int val = track.Value;
                        _sliderDrafts[draftKey] = val;
                        var args = new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            [argName] = val.ToString(CultureInfo.InvariantCulture),
                        };
                        SendVerb(controller.ChosenEntry, controller.ChosenDevice, device, captured.Verb, captured.Caption, args);
                    }
                    track.Scroll += (_, _) =>
                    {
                        if (_refreshing) return;
                        dirty = true;
                        lbl.Text = captured.Caption + ": " + track.Value.ToString(CultureInfo.InvariantCulture) + "%";
                    };
                    track.MouseUp += (_, _) => CommitSlider();
                    track.KeyUp += (_, _) => CommitSlider();
                    box.Controls.Add(lbl);
                    box.Controls.Add(track);
                }

                PanelItem? openTrigger = buttons.FirstOrDefault(b => b.Kind == PanelItemKind.FormTrigger && b.Verb.Name == _openFormVerb);
                if (openTrigger != null)
                {
                    RemoteTargetVerb formVerb = openTrigger.Verb;
                    string deviceKey = controller.ChosenDevice + "|" + formVerb.Name;
                    var formPanel = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(0, 4, 0, 4) };
                    List<RemoteTargetArg> visibleArgs = RemoteControlPanel.FormArgsOf(formVerb);
                    List<RemoteTargetArg> reqArgs = visibleArgs.Where(a => a.Required).ToList();
                    List<RemoteTargetArg> optArgs = visibleArgs.Where(a => !a.Required).ToList();
                    foreach (RemoteTargetArg arg in reqArgs)
                        formPanel.Controls.Add(ArgField(deviceKey, formVerb.Name, arg));
                    if (optArgs.Count > 0)
                    {
                        var moreBtn = new Button
                        {
                            Text = T("More"),
                            AutoSize = true,
                            Name = "more",
                            Margin = new Padding(3, 2, 3, 2),
                        };
                        moreBtn.Click += (_, _) =>
                        {
                            _showOptionalArgs = !_showOptionalArgs;
                            RefreshFromSourceLater(force: true);
                        };
                        formPanel.Controls.Add(moreBtn);
                        if (_showOptionalArgs)
                        {
                            foreach (RemoteTargetArg arg in optArgs)
                                formPanel.Controls.Add(ArgField(deviceKey, formVerb.Name, arg));
                        }
                    }
                    if (_formError.Length > 0)
                    {
                        formPanel.Controls.Add(new Label
                        {
                            Name = "form-error",
                            Text = _formError,
                            AutoSize = true,
                            UseMnemonic = false,
                            ForeColor = ThemePalette.Light.Danger,
                            Margin = new Padding(12, 2, 3, 2),
                        });
                    }
                    var formBtns = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, Margin = new Padding(0, 4, 0, 0) };
                    var sendBtn = new Button { Text = T("Send"), AutoSize = true, Name = "send", Enabled = !groupWaiting };
                    sendBtn.Click += (_, _) =>
                    {
                        var raw = new Dictionary<string, string>(StringComparer.Ordinal);
                        foreach (RemoteTargetArg arg in visibleArgs)
                        {
                            string key = deviceKey + "|" + arg.Name;
                            if (_argValues.TryGetValue(key, out string? val) && val.Length > 0) raw[arg.Name] = val;
                            else if (arg.Kind == "enum" && arg.Values.Count > 0) raw[arg.Name] = arg.Values[0];
                        }
                        if (!RemoteControlPanel.PrepareFormArgs(formVerb, raw, T, out Dictionary<string, string> prepared, out string? error))
                        {
                            _formError = error ?? "";
                            RefreshFromSourceLater(force: true);
                            return;
                        }
                        if (SendVerb(controller.ChosenEntry, controller.ChosenDevice, device, formVerb,
                                RemoteControlWords.ControllerVerbLine(formVerb, T), prepared))
                        {
                            _openFormVerb = "";
                            _formError = "";
                            _showOptionalArgs = false;
                            RefreshFromSourceLater(force: true);
                        }
                    };
                    var cancelBtn = new Button { Text = T("Cancel"), AutoSize = true, Name = "cancel" };
                    cancelBtn.Click += (_, _) =>
                    {
                        _openFormVerb = "";
                        _formError = "";
                        _showOptionalArgs = false;
                        RefreshFromSourceLater(force: true);
                    };
                    formBtns.Controls.Add(sendBtn);
                    formBtns.Controls.Add(cancelBtn);
                    formPanel.Controls.Add(formBtns);
                    box.Controls.Add(formPanel);
                }

                if (group.ActiveListVerb != null && device.ListAnswers.TryGetValue(group.ActiveListVerb, out RemoteTargetAnswer? listAns))
                {
                    List<PanelListRow> listRows = RemoteControlPanel.ParseListRows(group.ActiveListVerb, listAns.Data, device.Verbs, T);
                    for (int i = 0; i < listRows.Count; i++)
                    {
                        PanelListRow listRow = listRows[i];
                        string ordinal = (i + 1).ToString(CultureInfo.InvariantCulture);
                        var rowFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = new Padding(0, 2, 0, 2) };
                        rowFlow.Controls.Add(new Label { Text = listRow.Label, AutoSize = true, UseMnemonic = false, Margin = new Padding(2, 5, 6, 2) });
                        foreach (PanelRowAction act in listRow.Actions)
                        {
                            PanelRowAction capturedAct = act;
                            var actBtn = new Button
                            {
                                Name = "do." + RemoteControlWords.VerbId(capturedAct.Verb.Name) + "." + ordinal,
                                Text = capturedAct.Caption,
                                AutoSize = true,
                                Enabled = !groupWaiting,
                                Margin = new Padding(2, 1, 2, 1),
                            };
                            actBtn.Click += (_, _) => SendVerb(controller.ChosenEntry, controller.ChosenDevice, device,
                                capturedAct.Verb, capturedAct.Caption, capturedAct.Args);
                            rowFlow.Controls.Add(actBtn);
                        }
                        box.Controls.Add(rowFlow);
                    }
                }

                if (groupWaiting) box.Controls.Add(MutedLabel(T("Waiting for the answer.."), "waiting"));
                if (device.GroupAnswers.TryGetValue(group.Id, out RemoteTargetAnswer? grpAns))
                    box.Controls.Add(MutedLabel(RemoteControlPanel.FormatAnswer(grpAns, T), "answer." + RemoteControlWords.VerbId(grpAns.Verb)));

                int col = idx % 2;
                int row = idx / 2;
                if (col == 0) grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                grid.Controls.Add(box, col, row);
            }
            _c2.Body.Controls.Add(grid);

            if (panel.Disallowed.Count > 0)
            {
                var notAllowedGroup = new CollapsibleGroup(
                    "not-allowed-there",
                    Localization.Format(T, "Not allowed on that device: {0}", panel.Disallowed.Count.ToString(CultureInfo.InvariantCulture)),
                    "not-allowed-there");
                notAllowedGroup.Expanded = _notAllowedExpanded;
                var disallowedFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = new Padding(3, 2, 3, 2) };
                foreach (PanelItem item in panel.Disallowed)
                {
                    disallowedFlow.Controls.Add(new Button
                    {
                        Name = "do." + RemoteControlWords.VerbId(item.Verb.Name),
                        Text = item.Caption,
                        AutoSize = true,
                        Enabled = false,
                        Margin = new Padding(2, 2, 4, 2),
                    });
                }
                notAllowedGroup.Body.Controls.Add(disallowedFlow);
                notAllowedGroup.Body.VisibleChanged += (_, _) => _notAllowedExpanded = notAllowedGroup.Expanded;
                _c2.Body.Controls.Add(notAllowedGroup);
            }
        }

        /// <summary>C3: the controller's own record of what it sent, newest first, without CyrFlip-specific captions.</summary>
        private void RefreshC3(RemoteCommandsView view)
        {
            List<string> lines = view.Controller == null
                ? new List<string>()
                : view.Controller.Sent.Select(l => RemoteControlWords.DisplaySent(l, T)).ToList();
            string text = lines.Count == 0 ? T("No commands sent yet.") : string.Join("\n", lines);
            if (text == _c3Shown) return;
            _c3Shown = text;
            var label = _c3.Body.Controls.OfType<Label>().FirstOrDefault();
            if (label == null)
            {
                label = new Label { AutoSize = true, UseMnemonic = false, Margin = new Padding(3, 4, 3, 4) };
                _c3.Body.Controls.Add(label);
            }
            label.Name = lines.Count == 0 ? "c3-empty" : "sent-commands";
            label.Text = text;
        }

        private void RefreshController(RemoteCommandsView view)
        {
            RefreshC1(view);
            RefreshC2(view);
            RefreshC3(view);
        }

        /// <summary>C2's send: controller confirmation wording without "this device", then delegates send.</summary>
        private bool SendVerb(string entryId, string deviceId, RemoteController.RemoteTargetDevice device,
            RemoteTargetVerb verb, string actionCaption, Dictionary<string, string>? args)
        {
            if (RemoteControlWords.RequiresControllerConfirmation(verb))
            {
                PanelConfirmation confirm = RemoteControlPanel.BuildConfirmation(verb, actionCaption, device.Name, T);
                string message = confirm.Title + "\n\n" + confirm.Body;
                if (ConfirmDialog.Show(this, _language, message, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                        danger: confirm.IsDangerous) != DialogResult.Yes)
                    return false;
            }
            _handling++;
            try { return SendToTarget?.Invoke(entryId, deviceId, verb.Name, args ?? new Dictionary<string, string>(StringComparer.Ordinal)) ?? false; }
            finally { _handling--; }
        }

        /// <summary>One argument as a field: a check box for a flag, a list for an enum, a text box for the rest.</summary>
        private Control ArgField(string deviceKey, string verbName, RemoteTargetArg arg)
        {
            var row = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, Margin = new Padding(12, 2, 3, 2) };
            string key = deviceKey + "|" + arg.Name;
            string caption = RemoteControlWords.ArgCaption(arg.Name, T, arg.Title);
            Control field;
            if (arg.Kind == "bool")
            {
                var check = new BooleanOptionCheckBox { Text = caption, AutoSize = true, Name = RemoteControlWords.ArgumentElementId(verbName, arg.Name) };
                if (_argValues.TryGetValue(key, out string? was) && bool.TryParse(was, out bool on)) check.Checked = on;
                check.CheckedChanged += (_, _) => { if (!_refreshing) _argValues[key] = check.Checked ? "true" : "false"; };
                field = check;
            }
            else if (arg.Kind == "enum" && arg.Values.Count > 0)
            {
                var list = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160, Name = RemoteControlWords.ArgumentElementId(verbName, arg.Name) };
                foreach (string value in arg.Values) list.Items.Add(value);
                string? was = _argValues.TryGetValue(key, out string? stored) ? stored : null;
                int index = was != null ? list.Items.IndexOf(was) : -1;
                list.SelectedIndex = index >= 0 ? index : 0;
                list.SelectedIndexChanged += (_, _) => { if (!_refreshing) _argValues[key] = (string)list.SelectedItem!; };
                field = list;
            }
            else if (arg.Kind == "array")
            {
                var wrapper = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(0) };
                var multi = new TextBox
                {
                    Width = 220,
                    Height = 76,
                    Multiline = true,
                    AcceptsReturn = true,
                    ScrollBars = ScrollBars.Vertical,
                    Name = RemoteControlWords.ArgumentElementId(verbName, arg.Name),
                };
                if (_argValues.TryGetValue(key, out string? wasArray)) multi.Text = wasArray;
                multi.TextChanged += (_, _) => { if (!_refreshing) _argValues[key] = multi.Text; };
                wrapper.Controls.Add(multi);
                wrapper.Controls.Add(MutedLabel(T("2 to 4 choices, one per line or separated by commas.")));
                field = wrapper;
            }
            else
            {
                var text = new TextBox { Width = 200, Name = RemoteControlWords.ArgumentElementId(verbName, arg.Name) };
                if (_argValues.TryGetValue(key, out string? was2)) text.Text = was2;
                text.TextChanged += (_, _) => { if (!_refreshing) _argValues[key] = text.Text; };
                field = text;
            }
            row.Controls.Add(new Label { Text = caption + (arg.Required ? "*" : ""), AutoSize = true, UseMnemonic = false, Margin = new Padding(3, 4, 3, 2) });
            row.Controls.Add(field);
            return row;
        }

        private string Presence(bool online, long lastSeenUtcTicks)
            => RemoteControlWords.Presence(online, lastSeenUtcTicks, commandCapable: true, T);

        /// <summary>A change made from a handler of a control that the refresh is about to replace: redrawn one turn later.</summary>
        private void RefreshFromSourceLater(bool force = false)
        {
            if (force) { _t3Shown = ""; _c2Shown = ""; }
            if (!IsHandleCreated) { RefreshFromSource(); return; }
            BeginInvoke(new Action(RefreshFromSource));
        }

        // ---- the pieces ----

        private string Summary(string verb) => RemoteControlWords.HasSummary(verb) ? T(RemoteControlWords.VerbSummary(verb)) : verb;

        internal string PromptTitle(RemoteConsentPending pending)
            => Localization.Format(T, "{0} asks {1}", RemoteControlWords.CleanName(pending.DeviceName), "CyrFlip");

        internal string PromptBody(RemoteConsentPending pending)
            => Summary(pending.Verb) + (pending.Arguments.Length > 0 ? " (" + pending.Arguments + ")" : "");

        private string Countdown(RemoteConsentPending pending)
            => Localization.Format(T, "Answer within {0} s. Without an answer the command is not run.",
                Math.Max(0, (int)Math.Ceiling((pending.DeadlineUtc - DateTime.UtcNow).TotalSeconds)).ToString(CultureInfo.InvariantCulture));

        private static void ClearBody(CollapsibleGroup group)
        {
            foreach (Control old in group.Body.Controls.Cast<Control>().ToList())
            {
                group.Body.Controls.Remove(old);
                old.Dispose();
            }
        }

        // A native WinForms ComboBox exposes no Control.Name for an individual item. Host real named
        // controls in a dropdown so clients can read each option's identity, selection, and enabled state.
        private Button DevicePicker(string id, string caption,
            List<(string Key, string Id, string Caption, bool Enabled)> choices, string selected, Action<string> choose)
        {
            string value = choices.FirstOrDefault(choice => choice.Key == selected).Caption ?? caption;
            var button = new Button
            {
                Name = id, Text = value + "  ▾", AccessibleName = caption,
                AccessibleRole = AccessibleRole.ButtonDropDown, AutoSize = true, UseMnemonic = false,
                Margin = new Padding(3, 2, 3, 4),
            };
            var list = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true,
                Padding = new Padding(4), Margin = new Padding(0), RightToLeft = RightToLeft,
                BackColor = ThemeManager.Palette.SurfaceWindow,
            };
            var dropdown = new ToolStripDropDown { Padding = new Padding(0), RightToLeft = RightToLeft };
            var host = new ToolStripControlHost(list) { AutoSize = false, Margin = new Padding(0) };
            dropdown.Items.Add(host);
            RadioButton? focusItem = null;
            foreach (var choice in choices)
            {
                var item = new RadioButton
                {
                    Name = choice.Id, Text = choice.Caption, AutoSize = true, UseMnemonic = false,
                    Enabled = choice.Enabled, Checked = choice.Key == selected, AutoCheck = false,
                    AccessibleRole = AccessibleRole.RadioButton, Margin = new Padding(2),
                    ForeColor = ThemeManager.Palette.TextPrimary,
                };
                if (choice.Enabled && (focusItem == null || item.Checked)) focusItem = item;
                item.Click += (_, _) =>
                {
                    dropdown.Close();
                    choose(choice.Key);
                };
                list.Controls.Add(item);
            }
            button.Click += (_, _) =>
            {
                Size preferred = list.GetPreferredSize(Size.Empty);
                int maxHeight = Screen.FromControl(button).WorkingArea.Height / 2;
                host.Size = new Size(Math.Max(button.Width, preferred.Width + SystemInformation.VerticalScrollBarWidth),
                    Math.Min(preferred.Height, maxHeight));
                dropdown.Show(button, new Point(0, button.Height));
                focusItem?.Focus();
            };
            dropdown.Closed += (_, _) => { if (!button.IsDisposed) button.Focus(); };
            button.Disposed += (_, _) => dropdown.Dispose();
            return button;
        }

        private static Label MutedLabel(string text = "", string name = "") => new Label
        {
            Name = name, Text = text, AutoSize = true, UseMnemonic = false, ForeColor = ThemePalette.Light.TextMuted, Margin = new Padding(3, 2, 3, 4),
        };

        /// <summary>Wrapped labels follow the window's width; a one-line summary is cut with an ellipsis instead.</summary>
        private void FitWidths()
        {
            int width = Math.Max(200, _scroll.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 48);
            foreach (Control c in WalkControls(_sections))
            {
                if (c is FlowLayoutPanel flp && "t3-wrap".Equals(flp.Tag))
                {
                    flp.MaximumSize = new Size(width, 0);
                }
                else if (c is TableLayoutPanel tbl && tbl.Tag is string tag && tag.StartsWith("t3-row:", StringComparison.Ordinal))
                {
                    tbl.Width = width;
                    if (int.TryParse(tag.Substring(7), NumberStyles.Integer, CultureInfo.InvariantCulture, out int colW))
                    {
                        int capW = Math.Max(140, width - 3 * colW - 24);
                        foreach (Label lbl in WalkControls(tbl).OfType<Label>())
                            if ("t3-cap".Equals(lbl.Tag)) lbl.MaximumSize = new Size(capW, 0);
                    }
                }
                else if (c is Label label)
                {
                    if ("t3-cap".Equals(label.Tag)) continue;
                    if ("one-line".Equals(label.Tag)) { label.Width = Math.Max(100, width - 40); continue; }
                    if (label.MaximumSize.Width != width) label.MaximumSize = new Size(width, 0);
                }
            }
        }

        private static IEnumerable<Control> WalkControls(Control parent)
        {
            foreach (Control c in parent.Controls)
            {
                yield return c;
                foreach (Control inner in WalkControls(c)) yield return inner;
            }
        }

        private void OpenLog()
        {
            string path = RemoteCommandsLog.FilePath;
            if (!File.Exists(path))
            {
                ConfirmDialog.Show(this, _language, T("No requests yet."));
                return;
            }
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is FileNotFoundException || ex is InvalidOperationException)
            {
                ConfirmDialog.Show(this, _language, T("Windows could not open the log file."));
            }
        }

        // ---- geometry ----

        private void Place()
        {
            if (_placed) return;
            _placed = true;
            double scale = DeviceDpi / 96.0;
            MinimumSize = new Size((int)Math.Round(MinWidth * scale), (int)Math.Round(MinHeight * scale));
            int width = _config.ExternalControlWidth > 0 ? _config.ExternalControlWidth : (int)Math.Round(DefaultWidth * scale);
            int height = _config.ExternalControlHeight > 0 ? _config.ExternalControlHeight : (int)Math.Round(DefaultHeight * scale);
            List<Rectangle> work = Screen.AllScreens.Select(s => s.WorkingArea).ToList();
            Rectangle bounds;
            if (_config.ExternalControlX != int.MinValue && _config.ExternalControlY != int.MinValue)
                bounds = new Rectangle(_config.ExternalControlX, _config.ExternalControlY, width, height);
            else
            {
                Rectangle area = Screen.FromPoint(Cursor.Position).WorkingArea;
                bounds = new Rectangle(area.Left + (area.Width - width) / 2, area.Top + (area.Height - height) / 2, width, height);
            }
            Bounds = ScreenPlacement.Clamp(bounds, work);
            FitWidths();
        }

        private void SaveBounds()
        {
            if (!_placed || WindowState != FormWindowState.Normal) return;
            Rectangle b = Bounds;
            if (b == new Rectangle(_config.ExternalControlX, _config.ExternalControlY, _config.ExternalControlWidth, _config.ExternalControlHeight)) return;
            _config.ExternalControlX = b.X;
            _config.ExternalControlY = b.Y;
            _config.ExternalControlWidth = b.Width;
            _config.ExternalControlHeight = b.Height;
            _config.SaveExternalControlWindow();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _countdown.Dispose();
                _titleFont?.Dispose();
                _boldFont?.Dispose();
                _ownFont?.Dispose();
            }
            base.Dispose(disposing);
        }

        private string T(string en) => Localization.Translate(_language, en);
    }
#else
    /// <summary>
    /// Thin <c>net10.0-windows</c> facade delegating <see cref="ExternalControlWindow"/> to
    /// <see cref="Modern.Ui.ExternalControlWindowView"/> on <c>Sza.UiKit</c> (CYRFLP-0178).
    /// </summary>
    internal sealed class ExternalControlWindow : IWin32Window, IDisposable
    {
        internal const int DefaultWidth = 720, DefaultHeight = 600, MinWidth = 560, MinHeight = 480;

        private readonly Modern.Ui.ExternalControlWindowView _view;

        public ExternalControlWindow(AppConfig config, string uiLanguage, Func<RemoteCommandsView> source)
        {
            _view = new Modern.Ui.ExternalControlWindowView(config, uiLanguage, source);
            _view.Closed += (_, _) => FormClosed?.Invoke(this, new FormClosedEventArgs(CloseReason.UserClosing));
        }

        public event Action<bool>? ListenChanged
        {
            add => _view.ListenChanged += value;
            remove => _view.ListenChanged -= value;
        }

        public Action<bool>? AnswerRefusalOffer
        {
            get => _view.AnswerRefusalOffer;
            set => _view.AnswerRefusalOffer = value;
        }

        public Func<IReadOnlyList<RemoteGrantDeviceUpdate>, bool>? ApplyGrants
        {
            get => _view.ApplyGrants;
            set => _view.ApplyGrants = value;
        }

        public Action? OpenExchangeSettings
        {
            get => _view.OpenExchangeSettings;
            set => _view.OpenExchangeSettings = value;
        }

        public Action? SignInAgain
        {
            get => _view.SignInAgain;
            set => _view.SignInAgain = value;
        }

        public Action<string, string>? PickTarget
        {
            get => _view.PickTarget;
            set => _view.PickTarget = value;
        }

        public Func<string, string, string, Dictionary<string, string>, bool>? SendToTarget
        {
            get => _view.SendToTarget;
            set => _view.SendToTarget = value;
        }

        public Action<string, string>? RemoveDevice
        {
            get => _view.RemoveDevice;
            set => _view.RemoveDevice = value;
        }

        public Action? OpenLinkScreen
        {
            get => _view.OpenLinkScreen;
            set => _view.OpenLinkScreen = value;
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

        public void ShowDevices() => _view.ShowDevices();

        public void RefreshFromSource() => _view.RefreshFromSource();

        public void ApplyLanguage(string uiLanguage) => _view.ApplyLanguage(uiLanguage);

        public void Dispose() => _view.Dispose();
    }
#endif
}
