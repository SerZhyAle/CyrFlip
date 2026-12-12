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
        private readonly CollapsibleGroup _t1, _t2, _t3, _t4, _t5, _c1, _c2, _c3;
        private readonly CheckBox _listen = new BooleanOptionCheckBox { AutoSize = true, Margin = new Padding(3, 6, 3, 2) };
        private readonly Label _state = MutedLabel();
        private readonly Button _stateAction = new Button { AutoSize = true, Margin = new Padding(3, 3, 3, 6), Visible = false };
        private readonly FlowLayoutPanel _refusalOffer = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(3, 4, 3, 6), Visible = false };
        private readonly Label _refusalOfferLabel = new Label { AutoSize = true, UseMnemonic = false, Margin = new Padding(3, 2, 3, 4) };
        private readonly Label _log = new Label { AutoSize = true, UseMnemonic = false, Margin = new Padding(3, 4, 3, 4) };
        private readonly Button _close = new Button { AutoSize = true, Margin = new Padding(6) };
        private readonly System.Windows.Forms.Timer _countdown = new System.Windows.Forms.Timer { Interval = 1000 };
        private readonly List<KeyValuePair<Label, RemoteConsentPending>> _countdownLabels = new List<KeyValuePair<Label, RemoteConsentPending>>();
        /// <summary>The rows of T3 whose last change could not be saved: "entry|device" keys.</summary>
        private readonly HashSet<string> _saveFailed = new HashSet<string>(StringComparer.Ordinal);
        private bool _refreshing;
        // A handler of a control in a section is running: a refresh then waits one turn, since it replaces that control.
        private int _handling;
        private bool _placed;
        private string _t1Shown = "", _t2Shown = "", _t3Shown = "", _t5Shown = "", _c1Shown = "", _c2Shown = "", _c3Shown = "";
        /// <summary>The verb selected in C2; reset when another device is chosen.</summary>
        private string _chosenVerb = "";
        /// <summary>The person's own argument values, kept across redraws: <c>device|verb|arg</c> to the typed value.</summary>
        private readonly Dictionary<string, string> _argValues = new Dictionary<string, string>(StringComparer.Ordinal);
        private Action? _stateActionHandler;

        public ExternalControlWindow(AppConfig config, string uiLanguage, Func<RemoteCommandsView> source)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _language = uiLanguage;
            _source = source ?? throw new ArgumentNullException(nameof(source));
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

            _t1 = new CollapsibleGroup("external-control/t1", T("This device"));
            _t2 = new CollapsibleGroup("external-control/t2", T("Waiting for your answer"));
            _t3 = new CollapsibleGroup("external-control/t3", T("Who can control this device"));
            _t4 = new CollapsibleGroup("external-control/t4", T("Commands this program accepts"));
            _t5 = new CollapsibleGroup("external-control/t5", T("Recent requests"));
            // The controller half (REMOTE-CONTROL rule 25, `WINDOW.md` section 4): C1 to C3 after T1 to T5.
            _c1 = new CollapsibleGroup("external-control/c1", T("Devices you can control"));
            _c2 = new CollapsibleGroup("external-control/c2", T("Commands"));
            _c3 = new CollapsibleGroup("external-control/c3", T("Sent commands"));
            _t4.Expanded = false; // WINDOW.md section 4 T4: collapsed when the window opens
            _c2.Expanded = false;
            _c3.Expanded = false;

            _title.Text = T("External control");
            _title.Font = _titleFont;
            _listen.Text = T("Listen to commands from my other devices");
            _listen.Name = "external-control.listen";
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
            _close.Name = "external-control.close";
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

        /// <summary>A device was ticked or unticked (entry id, device id, name, allowed); false when the change was not saved.</summary>
        public Func<string, string, string, bool, bool>? SetDeviceAllowed { get; set; }

        /// <summary>A class choice of a ticked device (entry id, device id, name, class, consent or null for No access); false when not saved.</summary>
        public Func<string, string, string, string, string?, bool>? SetClassConsent { get; set; }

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

        /// <summary>Scrolls to T3, the list rule 9 says turning the switch on opens (`WINDOW.md` section 2 item 5).</summary>
        public void ShowDevices()
        {
            _t3.Expanded = true;
            _scroll.ScrollControlIntoView(_t3);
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
            var openLog = new Button { Text = T("Open the full log"), AutoSize = true, Name = "external-control.open-log", Margin = new Padding(3, 4, 3, 6) };
            openLog.Click += (_, _) => OpenLog();
            _t5.Body.Controls.Add(_log);
            _t5.Body.Controls.Add(openLog);
            foreach (CollapsibleGroup g in new[] { _t1, _t2, _t3, _t4, _t5, _c1, _c2, _c3 }) _sections.Controls.Add(g);
            BuildT4();
        }

        /// <summary>T4: one read-only line per verb this program answers remotely (rule 7).</summary>
        private void BuildT4()
        {
            foreach (AppCommandSpec spec in RemoteControlWords.RemoteVerbs(AppCommandManifest.Shipped))
            {
                string line = Summary(spec.Name) + " - " + T(RemoteControlWords.ClassCaption(spec.Risk));
                if (spec.RemoteConfirm == RemoteControl.ConfirmDevice) line += " - " + T("Asks on this device every time");
                _t4.Body.Controls.Add(new Label { Text = line, AutoSize = true, UseMnemonic = false, Margin = new Padding(3, 2, 3, 2) });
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
                _listen.Checked = view.Listening;
                RefreshT1(view);
                RefreshT2(view);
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
            switch (state)
            {
                case RemoteThisDeviceState.Off: SetState("Off. Commands from other devices are not accepted.", null, null); break;
                case RemoteThisDeviceState.NoServer: SetState("No connected exchange server carries commands.", "Open exchange settings", () => OpenExchangeSettings?.Invoke()); break;
                case RemoteThisDeviceState.SignIn: SetState("Sign in to this account again to accept commands.", "Sign in again", () => SignInAgain?.Invoke()); break;
                case RemoteThisDeviceState.Offline: SetState("On. The exchange server cannot be reached right now.", null, null); break;
                default: SetState("On. The devices you allow can send commands now.", null, null); break;
            }
            _refusalOffer.Visible = view.OfferFirstSignInAfterRefusal;
        }

        private void SetState(string line, string? action, Action? handler)
        {
            _state.Text = T(line);
            _stateAction.Visible = action != null;
            _stateAction.Text = action != null ? T(action) : "";
            _stateAction.Name = "external-control.state-action";
            _stateActionHandler = handler;
        }

        private void RefreshT2(RemoteCommandsView view)
        {
            string signature = string.Join(",", view.Pending.Select(p => p.Id.ToString(CultureInfo.InvariantCulture)));
            _t2.Visible = view.Pending.Count > 0; // shown only while a confirmation is open (section 4 T2)
            if (signature == _t2Shown) return;
            _t2Shown = signature;
            ClearBody(_t2);
            _countdownLabels.Clear();
            foreach (RemoteConsentPending pending in view.Pending)
            {
                var block = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(3, 4, 3, 8) };
                block.Controls.Add(new Label { Text = PromptTitle(pending), AutoSize = true, UseMnemonic = false, Font = _boldFont, Margin = new Padding(3, 2, 3, 2) });
                block.Controls.Add(new Label { Text = PromptBody(pending), AutoSize = true, UseMnemonic = false, Margin = new Padding(3, 2, 3, 2) });
                block.Controls.Add(MutedLabel(Localization.Format(T, "Kind: {0}", T(RemoteControlWords.ClassCaption(pending.Risk)))));
                Label countdown = MutedLabel(Countdown(pending));
                block.Controls.Add(countdown);
                _countdownLabels.Add(new KeyValuePair<Label, RemoteConsentPending>(countdown, pending));
                var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, Margin = new Padding(0, 2, 0, 0) };
                var allow = new Button { Text = T("Allow"), AutoSize = true, AccessibleName = T("Allow") + ": " + PromptTitle(pending) };
                var decline = new Button { Text = T("Decline"), AutoSize = true, AccessibleName = T("Decline") + ": " + PromptTitle(pending) };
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

        private void RefreshT3(RemoteCommandsView view)
        {
            List<string> classes = RemoteControlWords.ShownClasses(AppCommandManifest.Shipped);
            var sb = new StringBuilder(view.Listening ? "on" : "off");
            foreach (RemoteNewDevicePending offer in view.PendingNewDevices)
                sb.Append("|offer:").Append(offer.EntryId).Append(',').Append(offer.DeviceId).Append(',').Append(offer.DeviceName);
            foreach (RemoteCommandsEntryView e in view.Entries)
            {
                sb.Append('|').Append(e.EntryId).Append(':').Append(e.Label);
                foreach (RemoteCommandsDeviceView d in e.Devices)
                {
                    sb.Append(';').Append(d.DeviceId).Append(',').Append(d.Name).Append(',').Append(d.Product).Append(',').Append(d.Online)
                      .Append(',').Append(d.LastSeenUtcTicks).Append(',').Append(d.Allowed);
                    foreach (KeyValuePair<string, string> c in d.Classes.OrderBy(c => c.Key, StringComparer.Ordinal)) sb.Append(',').Append(c.Key).Append('=').Append(c.Value);
                    if (_saveFailed.Contains(e.EntryId + "|" + d.DeviceId)) sb.Append(",failed");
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
                _t3.Body.Controls.Add(MutedLabel(T("Turn on listening to choose devices.")));
                return;
            }
            foreach (RemoteNewDevicePending offer in view.PendingNewDevices)
            {
                RemoteNewDevicePending item = offer;
                var offerPanel = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(3, 4, 3, 8) };
                offerPanel.Controls.Add(new Label { Text = RemoteControlOnboardingState.NewDeviceQuestionText(item.DeviceName, T), AutoSize = true, UseMnemonic = false, Font = _boldFont, Margin = new Padding(3, 2, 3, 4) });
                var offerButtons = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, Margin = new Padding(0, 2, 0, 0) };
                var notNow = new Button { Text = T("Not now"), AutoSize = true, Name = "external-control.offer." + Safe(item.DeviceId) + ".not-now", Margin = new Padding(3, 2, 6, 2) };
                var yes = new Button { Text = T("Yes"), AutoSize = true, Name = "external-control.offer." + Safe(item.DeviceId) + ".yes", Margin = new Padding(3, 2, 3, 2) };
                notNow.Click += (_, _) => BeginInvoke(new Action(() => item.Answer?.Invoke(false)));
                yes.Click += (_, _) => BeginInvoke(new Action(() => item.Answer?.Invoke(true)));
                offerButtons.Controls.Add(notNow);
                offerButtons.Controls.Add(yes);
                offerPanel.Controls.Add(offerButtons);
                _t3.Body.Controls.Add(offerPanel);
            }
            int devices = view.Entries.Sum(e => e.Devices.Count);
            if (devices == 0 && view.PendingNewDevices.Count == 0)
            {
                _t3.Body.Controls.Add(MutedLabel(T("No other device of your account can send commands yet. Sign in on it with the same account.")));
                return;
            }
            bool several = view.Entries.Count(e => e.Devices.Count > 0) > 1;
            foreach (RemoteCommandsEntryView entry in view.Entries)
            {
                if (entry.Devices.Count == 0) continue;
                if (several) _t3.Body.Controls.Add(new Label { Text = entry.Label, AutoSize = true, UseMnemonic = false, Font = _boldFont, Margin = new Padding(3, 6, 3, 2) });
                foreach (RemoteCommandsDeviceView device in entry.Devices)
                    _t3.Body.Controls.Add(DeviceRow(entry.EntryId, device, classes));
            }
            if (focusName != null)
            {
                Control? again = _t3.Body.Controls.Find(focusName, true).FirstOrDefault();
                if (again != null && again.CanFocus) again.Focus();
            }
        }

        private Control DeviceRow(string entryId, RemoteCommandsDeviceView device, List<string> classes)
        {
            string key = entryId + "|" + device.DeviceId;
            string idName = "external-control.device." + Safe(device.DeviceId);
            var row = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(3, 6, 3, 6) };
            string program = RemoteControlWords.ProgramName(device.Product);
            string presence = device.Online
                ? T("Online")
                : device.LastSeenUtcTicks > 0
                    ? Localization.Format(T, "Offline since {0}", new DateTime(device.LastSeenUtcTicks, DateTimeKind.Utc).ToLocalTime().ToString("g", CultureInfo.CurrentCulture))
                    : "";
            string name = RemoteControlWords.CleanName(device.Name);
            row.Controls.Add(new Label { Text = name, AutoSize = true, UseMnemonic = false, Font = _boldFont, Margin = new Padding(3, 2, 3, 0) });
            string sub = string.Join(" - ", new[] { program, presence }.Where(s => s.Length > 0));
            if (sub.Length > 0) row.Controls.Add(MutedLabel(sub));
            var allow = new BooleanOptionCheckBox
            {
                Text = T("Allow this device"), AutoSize = true, Checked = device.Allowed, Name = idName + ".allow",
                AccessibleName = T("Allow this device") + ": " + name, Margin = new Padding(3, 2, 3, 2),
            };
            allow.CheckedChanged += (_, _) =>
            {
                if (_refreshing) return;
                bool saved;
                _handling++;
                try { saved = SetDeviceAllowed?.Invoke(entryId, device.DeviceId, device.Name, allow.Checked) ?? false; }
                finally { _handling--; }
                if (saved) _saveFailed.Remove(key); else _saveFailed.Add(key);
                RefreshFromSourceLater();
            };
            row.Controls.Add(allow);
            if (device.Allowed)
                foreach (string riskClass in classes)
                    row.Controls.Add(ClassRow(entryId, device, riskClass, idName, name, key));
            if (_saveFailed.Contains(key))
            {
                var failed = new Label { Text = T("This change was not saved. Try again."), AutoSize = true, UseMnemonic = false, ForeColor = ThemePalette.Light.Danger, Margin = new Padding(3, 2, 3, 2) };
                row.Controls.Add(failed);
            }
            return row;
        }

        private Control ClassRow(string entryId, RemoteCommandsDeviceView device, string riskClass, string idName, string name, string key)
        {
            var block = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(24, 2, 3, 2) };
            string caption = T(RemoteControlWords.ClassCaption(riskClass));
            block.Controls.Add(new Label { Text = caption, AutoSize = true, UseMnemonic = false, Margin = new Padding(3, 2, 3, 0) });
            string verbs = string.Join(", ", RemoteControlWords.RemoteVerbs(AppCommandManifest.Shipped).Where(v => v.Risk == riskClass).Select(v => Summary(v.Name)));
            block.Controls.Add(new Label { Text = verbs, AutoSize = false, AutoEllipsis = true, UseMnemonic = false, ForeColor = ThemePalette.Light.TextMuted,
                Height = Font.Height + 4, Width = 480, Margin = new Padding(3, 0, 3, 2), Tag = "one-line" });
            device.Classes.TryGetValue(riskClass, out string? current);
            var choices = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, Margin = new Padding(0, 0, 0, 2) };
            foreach (string? consent in new[] { null, RemoteControl.ConsentAsk, RemoteControl.ConsentAlways })
            {
                string label = consent == null ? T("No access") : consent == RemoteControl.ConsentAsk ? T("Ask each time") : T("Always allow");
                var radio = new RadioButton
                {
                    Text = label, AutoSize = true, Checked = consent == current, UseMnemonic = false,
                    Name = idName + "." + riskClass + "." + (consent ?? "none"),
                    AccessibleName = name + ", " + caption + ": " + label, Margin = new Padding(3, 2, 12, 2),
                };
                string? chosen = consent;
                radio.CheckedChanged += (_, _) =>
                {
                    if (_refreshing || !radio.Checked) return;
                    if (chosen == RemoteControl.ConsentAlways && riskClass != "safe" && !ConfirmAlways(name))
                    {
                        RefreshFromSourceLater(force: true);
                        return;
                    }
                    bool saved;
                    _handling++;
                    try { saved = SetClassConsent?.Invoke(entryId, device.DeviceId, device.Name, riskClass, chosen) ?? false; }
                    finally { _handling--; }
                    if (saved) _saveFailed.Remove(key); else _saveFailed.Add(key);
                    RefreshFromSourceLater(force: !saved);
                };
                choices.Controls.Add(radio);
            }
            block.Controls.Add(choices);
            return block;
        }

        /// <summary>`always-title` / `always-body`; Cancel (No) holds the focus.</summary>
        private bool ConfirmAlways(string deviceName)
        {
            string message = T("Always allow this kind?") + "\n\n" + Localization.Format(T, "{0} will run commands of this kind on this device without asking you.", deviceName);
            return ConfirmDialog.Show(this, _language, message, MessageBoxButtons.YesNo, MessageBoxIcon.Question, danger: true) == DialogResult.Yes;
        }

        private void RefreshT5(RemoteCommandsView view)
        {
            List<string> lines = RemoteControlWords.Recent(view.Log, T);
            string text = lines.Count == 0 ? T("No requests yet.") : string.Join("\n", lines);
            if (text == _t5Shown) return;
            _t5Shown = text;
            _log.Text = text;
        }

        // ---- the controller half (REMOTE-CONTROL rule 25, `WINDOW.md` sections C1 to C3)

        /// <summary>C1: one row per device of the account that declares <c>command-v1</c>, with presence, the transport that reaches it and, once asked, its status line (rule 14).</summary>
        private void RefreshC1(RemoteCommandsView view)
        {
            var sb = new StringBuilder();
            foreach (RemoteTargetRowView row in view.Targets)
                sb.Append('|').Append(row.EntryId).Append(';').Append(row.Device.DeviceId).Append(',').Append(row.Device.Name)
                  .Append(',').Append(row.Device.Product).Append(',').Append(row.Device.Online).Append(',').Append(row.Device.LastSeenUtcTicks)
                  .Append(',').Append(row.Device.StatusData != null).Append(',').Append(StatusLineOf(row.Device));
            if (sb.Length == 0) sb.Append("none");
            string signature = sb.ToString();
            if (signature == _c1Shown) return;
            _c1Shown = signature;
            ClearBody(_c1);
            if (view.Targets.Count == 0)
            {
                _c1.Body.Controls.Add(MutedLabel(T("No device of your account accepts commands yet. On that device open External control and turn on listening.")));
                return;
            }
            bool several = view.Targets.Select(t => t.EntryId).Distinct().Count() > 1;
            foreach (RemoteTargetRowView row in view.Targets)
            {
                var block = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(3, 6, 3, 6) };
                string name = RemoteControlWords.CleanName(row.Device.Name);
                var pick = new LinkLabel
                {
                    Text = name, AutoSize = true, Font = _boldFont, Margin = new Padding(3, 2, 3, 0),
                    Name = "external-control.target." + Safe(row.Device.DeviceId), AccessibleName = T("Devices you can control") + ": " + name,
                };
                string entryId = row.EntryId, deviceId = row.Device.DeviceId;
                pick.Click += (_, _) =>
                {
                    if (_refreshing) return;
                    _handling++;
                    try { PickTarget?.Invoke(entryId, deviceId); }
                    finally { _handling--; }
                    _c2.Expanded = true;
                    _scroll.ScrollControlIntoView(_c2);
                };
                block.Controls.Add(pick);
                string sub = string.Join(" - ", new[]
                {
                    RemoteControlWords.ProgramName(row.Device.Product),
                    T("Exchange server"), // every device is reached through the exchange server (rule 25; no Drive channel)
                    Presence(row.Device.Online, row.Device.LastSeenUtcTicks),
                }.Where(s => s.Length > 0));
                if (sub.Length > 0) block.Controls.Add(MutedLabel(sub));
                string status = StatusLineOf(row.Device);
                if (status.Length > 0) block.Controls.Add(MutedLabel(status));
                if (several) block.Controls.Add(MutedLabel(row.Label));
                _c1.Body.Controls.Add(block);
            }
        }

        /// <summary>C2: the chosen device's verbs with their arguments as fields, <c>send</c>, the waiting line and the answer under the verb.</summary>
        private void RefreshC2(RemoteCommandsView view)
        {
            RemoteController.ControllerSnapshot? controller = view.Controller;
            RemoteController.RemoteTargetDevice? device = controller?.Chosen;
            string answer = device?.LastAnswer == null ? "" : AnswerText(device.LastAnswer!);
            var sb = new StringBuilder(controller == null ? "none" : controller.ChosenDevice + "/" + controller.ChosenEntry);
            if (device != null)
            {
                sb.Append('/').Append(device.CliVersion);
                foreach (RemoteTargetVerb verb in device.Verbs) sb.Append(';').Append(verb.Name).Append(',').Append(verb.Risk);
                sb.Append("/w:").Append(controller!.WaitingVerb).Append("/a:").Append(answer).Append("/s:").Append(_chosenVerb);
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
                _c2.Body.Controls.Add(MutedLabel(controller.WaitingVerb.Length > 0 || device.LastAnswer == null
                    ? T("Waiting for the answer..")
                    : AnswerText(device.LastAnswer!)));
                return;
            }
            if (_chosenVerb.Length == 0 || device.Verbs.All(v => v.Name != _chosenVerb)) _chosenVerb = device.Verbs[0].Name;
            RemoteTargetVerb chosen = device.Verbs.First(v => v.Name == _chosenVerb);
            string deviceKey = controller.ChosenDevice + "|" + chosen.Name;
            foreach (RemoteTargetVerb verb in device.Verbs)
            {
                var radio = new RadioButton
                {
                    Text = VerbLine(verb), AutoSize = true, UseMnemonic = false, Checked = verb.Name == _chosenVerb,
                    Name = "external-control.verb." + Safe(verb.Name), AccessibleName = T("Commands") + ": " + verb.Name,
                    Tag = "verb", Margin = new Padding(3, 2, 3, 2),
                };
                string name = verb.Name;
                radio.CheckedChanged += (_, _) =>
                {
                    if (_refreshing || !radio.Checked) return;
                    _chosenVerb = name;
                    RefreshFromSourceLater(force: true);
                };
                _c2.Body.Controls.Add(radio);
            }
            foreach (RemoteTargetArg arg in chosen.Args)
                _c2.Body.Controls.Add(ArgField(deviceKey, arg));
            var actions = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, Margin = new Padding(3, 4, 3, 2) };
            var send = new Button { Text = T("Send"), AutoSize = true, Name = "external-control.send", Enabled = controller.WaitingVerb.Length == 0 };
            send.Click += (_, _) => SendChosen(controller.ChosenEntry, controller.ChosenDevice, device, chosen);
            actions.Controls.Add(send);
            _c2.Body.Controls.Add(actions);
            if (controller.WaitingVerb.Length > 0) _c2.Body.Controls.Add(MutedLabel(T("Waiting for the answer..")));
            if (answer.Length > 0) _c2.Body.Controls.Add(MutedLabel(answer));
        }

        /// <summary>C3: the controller's own record of what it sent, newest first, in the line shape of T5 (rule 14).</summary>
        private void RefreshC3(RemoteCommandsView view)
        {
            List<string> lines = view.Controller == null
                ? new List<string>()
                : view.Controller.Sent.Select(l => RemoteControlWords.Display(l, T)).ToList();
            string text = lines.Count == 0 ? T("No commands sent yet.") : string.Join("\n", lines);
            if (text == _c3Shown) return;
            _c3Shown = text;
            var label = _c3.Body.Controls.OfType<Label>().FirstOrDefault();
            if (label == null)
            {
                label = new Label { AutoSize = true, UseMnemonic = false, Margin = new Padding(3, 4, 3, 4) };
                _c3.Body.Controls.Add(label);
            }
            label.Text = text;
        }

        private void RefreshController(RemoteCommandsView view)
        {
            RefreshC1(view);
            RefreshC2(view);
            RefreshC3(view);
        }

        /// <summary>C2's <c>send</c>: the rule 14 confirmation of a class that needs it, then the context's send.</summary>
        private void SendChosen(string entryId, string deviceId, RemoteController.RemoteTargetDevice device, RemoteTargetVerb verb)
        {
            if (RemoteControlWords.RequiresControllerConfirmation(verb))
            {
                // Rule 14 / 25: writes-user-data, leaves-machine, device-power, runs-code or confirm: device asks first.
                string message = T("Send this command?") + "\n\n" + T(RemoteControlWords.ClassCaption(verb.Risk));
                if (ConfirmDialog.Show(this, _language, message, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                        danger: RemoteControlWords.IsDangerousControllerConfirmation(verb)) != DialogResult.Yes)
                    return;
            }
            var args = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (RemoteTargetArg arg in verb.Args)
                if (_argValues.TryGetValue(deviceId + "|" + verb.Name + "|" + arg.Name, out string? value) && value.Length > 0)
                    args[arg.Name] = value;
            _handling++;
            try { SendToTarget?.Invoke(entryId, deviceId, verb.Name, args); }
            finally { _handling--; }
        }

        /// <summary>One argument as a field: a check box for a flag, a list for an enum, a text box for the rest.</summary>
        private Control ArgField(string deviceKey, RemoteTargetArg arg)
        {
            var row = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, Margin = new Padding(24, 2, 3, 2) };
            string key = deviceKey + "|" + arg.Name;
            string caption = RemoteControlWords.ArgCaption(arg.Name, T);
            Control field;
            if (arg.Kind == "bool")
            {
                var check = new BooleanOptionCheckBox { Text = caption, AutoSize = true, Name = "external-control.arg." + Safe(arg.Name) };
                if (_argValues.TryGetValue(key, out string? was) && bool.TryParse(was, out bool on)) check.Checked = on;
                check.CheckedChanged += (_, _) => { if (!_refreshing) _argValues[key] = check.Checked ? "true" : "false"; };
                field = check;
            }
            else if (arg.Kind == "enum" && arg.Values.Count > 0)
            {
                var list = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 160, Name = "external-control.arg." + Safe(arg.Name) };
                foreach (string value in arg.Values) list.Items.Add(value);
                string? was = _argValues.TryGetValue(key, out string? stored) ? stored : null;
                int index = was != null ? list.Items.IndexOf(was) : -1;
                list.SelectedIndex = index >= 0 ? index : 0;
                list.SelectedIndexChanged += (_, _) => { if (!_refreshing) _argValues[key] = (string)list.SelectedItem!; };
                field = list;
            }
            else
            {
                var text = new TextBox { Width = 220, Name = "external-control.arg." + Safe(arg.Name) };
                if (_argValues.TryGetValue(key, out string? was2)) text.Text = was2;
                text.TextChanged += (_, _) => { if (!_refreshing) _argValues[key] = text.Text; };
                field = text;
            }
            row.Controls.Add(new Label { Text = caption + (arg.Required ? "*" : ""), AutoSize = true, UseMnemonic = false, Margin = new Padding(3, 4, 3, 2) });
            row.Controls.Add(field);
            return row;
        }

        /// <summary>A verb's line in C2: its plain-word summary in the person's language (REMOTE-CONTROL 0.15 rule 25).</summary>
        private string VerbLine(RemoteTargetVerb verb)
            => RemoteControlWords.ControllerVerbLine(verb, T);

        /// <summary>C1's state line, once the target answered <c>status</c> (rule 14): running, and whether it listens.</summary>
        private string StatusLineOf(RemoteController.RemoteTargetDevice device)
        {
            if (device.StatusData == null) return "";
            bool listens = device.StatusData.TryGetValue("remoteCommands", out object? on) && on is bool b && b;
            return listens ? T("Running; commands on") : T("Running; commands off");
        }

        /// <summary>The answer under the verb (C2): its <c>data</c>, or the refusal in the words of the outcome table with its next step - never the answer's message.</summary>
        private string AnswerText(RemoteTargetAnswer answer)
        {
            if (answer.TimedOut || answer.Reason == "timeout") return T("no answer in time");
            string outcome = RemoteControlWords.OutcomeKey(answer.Outcome, out bool known);
            string word = known ? T(outcome) : outcome;
            if (answer.Status == "refused")
            {
                if (answer.Reason == RemoteControl.NotPermitted) return word + " - " + T("Turn on listening on that device");
                if (answer.Reason == RemoteControl.Declined) return word + " - " + T("Confirm on that device");
                return word;
            }
            if (answer.Data != null && answer.Data.Count > 0 && (answer.Status == "done" || answer.Status == "accepted"))
                return word + " - " + string.Join(", ", answer.Data.Take(6).Select(p => p.Key + ": " + Convert.ToString(p.Value, CultureInfo.InvariantCulture)));
            return word;
        }

        private string Presence(bool online, long lastSeenUtcTicks)
            => online
                ? T("Online")
                : lastSeenUtcTicks > 0
                    ? Localization.Format(T, "Offline since {0}", new DateTime(lastSeenUtcTicks, DateTimeKind.Utc).ToLocalTime().ToString("g", CultureInfo.CurrentCulture))
                    : "";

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

        private static Label MutedLabel(string text = "") => new Label
        {
            Text = text, AutoSize = true, UseMnemonic = false, ForeColor = ThemePalette.Light.TextMuted, Margin = new Padding(3, 2, 3, 4),
        };

        private static string Safe(string id)
        {
            var sb = new StringBuilder();
            foreach (char c in id) if (char.IsLetterOrDigit(c) || c == '-') sb.Append(c);
            return sb.ToString();
        }

        /// <summary>Wrapped labels follow the window's width; a one-line summary is cut with an ellipsis instead.</summary>
        private void FitWidths()
        {
            int width = Math.Max(200, _scroll.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 48);
            foreach (Label label in Labels(_sections))
            {
                if ("one-line".Equals(label.Tag)) { label.Width = Math.Max(100, width - 40); continue; }
                if (label.MaximumSize.Width != width) label.MaximumSize = new Size(width, 0);
            }
        }

        private static IEnumerable<Label> Labels(Control parent)
        {
            foreach (Control c in parent.Controls)
            {
                if (c is Label l) yield return l;
                foreach (Label inner in Labels(c)) yield return inner;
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

        public Func<string, string, string, bool, bool>? SetDeviceAllowed
        {
            get => _view.SetDeviceAllowed;
            set => _view.SetDeviceAllowed = value;
        }

        public Func<string, string, string, string, string?, bool>? SetClassConsent
        {
            get => _view.SetClassConsent;
            set => _view.SetClassConsent = value;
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
