#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Threading;
using CyrFlip.Modern.Host;
using Sza.UiKit.Model;

namespace CyrFlip.Modern.Ui
{
    /// <summary>
    /// Declarative <c>Sza.UiKit</c> presentation for <see cref="ExternalControlWindow"/> (CYRFLP-0178; REMOTE-CONTROL
    /// rule 18, <c>WINDOW.md</c>): one kit settings page whose groups are the target's T1 to T5 and the controller's C1
    /// to C3, in that order and with the contract's words. A change takes effect at once (no Save, no Refresh): the
    /// context calls <see cref="RefreshFromSource"/> whenever the directory, the stream, the log or a pending
    /// confirmation changes, and the page re-reads the last <see cref="RemoteCommandsView"/>. The window does no I/O
    /// of its own beyond opening the log file. Top-level, non-modal, resizable, one instance (the context keeps it),
    /// 720 by 600 by default and 560 by 480 at the least, its physical bounds remembered in
    /// <c>ExternalControlX/Y/Width/Height</c> and clamped into the working areas.
    /// </summary>
    internal sealed class ExternalControlWindowView : IDisposable
    {
        private readonly AppConfig _config;
        private readonly Func<RemoteCommandsView> _source;
        private readonly CompanionToolWindow _tool;
        private readonly DispatcherTimer _countdown;
        private string _language;

        private RemoteCommandsView _view = new RemoteCommandsView();
        /// <summary>The rows of T3 whose last change could not be saved: "entry|device" keys.</summary>
        private readonly HashSet<string> _saveFailed = new HashSet<string>(StringComparer.Ordinal);
        /// <summary>The person's own argument values, kept across redraws: <c>device|verb|arg</c> to the typed value.</summary>
        private readonly Dictionary<string, string> _argValues = new Dictionary<string, string>(StringComparer.Ordinal);
        /// <summary>The verb selected in C2; reset when another device is chosen.</summary>
        private string _chosenVerb = "";
        private bool _placed;
        private bool _refreshQueued;
        private bool _openDevices;
        private bool _openCommands;

        internal ExternalControlWindowView(AppConfig config, string uiLanguage, Func<RemoteCommandsView> source)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _source = source ?? throw new ArgumentNullException(nameof(source));
            _language = string.IsNullOrWhiteSpace(uiLanguage) ? Localization.DefaultLanguage() : uiLanguage;
            ReadSource();

            _tool = new CompanionToolWindow(_language, new ToolWindowOptions
            {
                Id = "external-control-window",
                HelpSurface = "external-control-window",
                PlacementKey = "external-control-window",
                RegistryTypeName = nameof(ExternalControlWindow),
                Title = () => T("External control"),
                PageFactory = CreatePageNode,
                InitialWidth = ExternalControlWindow.DefaultWidth,
                InitialHeight = ExternalControlWindow.DefaultHeight,
                MinimumWidth = ExternalControlWindow.MinWidth,
                MinimumHeight = ExternalControlWindow.MinHeight,
                ShowInTaskbar = true,
                ShowActivated = true,
                EscapeCloses = true,
                OnBoundsChanged = SaveBounds,
            });

            _countdown = new DispatcherTimer(DispatcherPriority.Background, _tool.Window.Dispatcher)
            {
                Interval = TimeSpan.FromSeconds(1),
            };
            _countdown.Tick += (_, _) =>
            {
                if (_view.Pending.Count == 0) _countdown.Stop();
                if (!IsDisposed) _tool.Refresh();
            };
            _tool.Closed += (_, _) =>
            {
                _countdown.Stop();
                Closed?.Invoke(this, EventArgs.Empty);
            };
        }

        internal event EventHandler? Closed;

        internal Action<bool>? ListenChanged { get; set; }
        internal Action<bool>? AnswerRefusalOffer { get; set; }
        internal Func<string, string, string, bool, bool>? SetDeviceAllowed { get; set; }
        internal Func<string, string, string, string, string?, bool>? SetClassConsent { get; set; }
        internal Action? OpenExchangeSettings { get; set; }
        internal Action? SignInAgain { get; set; }
        internal Action<string, string>? PickTarget { get; set; }
        internal Func<string, string, string, Dictionary<string, string>, bool>? SendToTarget { get; set; }

        internal IntPtr Handle => _tool.Handle;

        internal bool IsDisposed => _tool.IsDisposed;

        internal bool Visible => _tool.Visible;

        internal System.Windows.WindowState WindowState
        {
            get => _tool.WindowState;
            set => _tool.WindowState = value;
        }

        internal void ApplyLanguage(string uiLanguage)
        {
            if (string.IsNullOrWhiteSpace(uiLanguage) || IsDisposed) return;
            _language = uiLanguage;
            ReadSource();
            _tool.ApplyLanguage(uiLanguage);
        }

        internal void Show()
        {
            if (IsDisposed) return;
            Place();
            _tool.Show();
            Refresh();
        }

        internal void Close() => _tool.Close();

        /// <summary>Opens T3, the list rule 9 says turning the switch on opens (<c>WINDOW.md</c> section 2 item 5).</summary>
        internal void ShowDevices()
        {
            _openDevices = true;
            Refresh();
        }

        /// <summary>Reads the context's view and redraws the page one dispatcher turn later. UI thread.</summary>
        internal void RefreshFromSource()
        {
            if (IsDisposed) return;
            ReadSource();
            if (_view.Pending.Count > 0 && !_countdown.IsEnabled) _countdown.Start();
            QueueRefresh();
        }

        public void Dispose()
        {
            _countdown.Stop();
            _tool.Dispose();
        }

        private void ReadSource()
        {
            try { _view = _source() ?? new RemoteCommandsView(); }
            catch (Exception ex) when (ex is InvalidOperationException || ex is ArgumentException)
            {
                RemoteCommandsLog.Fault("window-view", ex);
            }
        }

        // A handler of a row is running when the context answers with a refresh: the page is redrawn one turn later.
        private void QueueRefresh()
        {
            if (_refreshQueued || IsDisposed) return;
            _refreshQueued = true;
            _ = _tool.Window.Dispatcher.BeginInvoke(new Action(() =>
            {
                _refreshQueued = false;
                Refresh();
            }), DispatcherPriority.Background);
        }

        private void Refresh()
        {
            if (!IsDisposed) _tool.Refresh();
        }

        // ---- Page ----

        private PageNode CreatePageNode()
            => new PageNode("external-control", T("External control"), AppGlyphs.ExchangeServer)
            {
                HelpId = "external-control-window",
                Content = BuildPage,
            };

        private SettingsPage BuildPage()
            => new SettingsPage
            {
                Groups = new[]
                {
                    new SettingGroup("external-control/t1", T("This device"))
                    {
                        Collapsible = true, InitiallyOpen = true, Flow = GroupFlow.OneColumn, DynamicRows = ThisDeviceRows,
                    },
                    // Shown only while a confirmation is open (section 4 T2).
                    new SettingGroup("external-control/t2", T("Waiting for your answer"))
                    {
                        Collapsible = true, InitiallyOpen = true, Flow = GroupFlow.OneColumn,
                        VisibleWhen = () => _view.Pending.Count > 0, DynamicRows = PendingRows,
                    },
                    new SettingGroup("external-control/t3", T("Who can control this device"))
                    {
                        Collapsible = true, InitiallyOpen = true, Flow = GroupFlow.OneColumn,
                        OpenWhen = () => _openDevices, DynamicRows = DeviceRows,
                    },
                    // WINDOW.md section 4 T4: collapsed when the window opens.
                    new SettingGroup("external-control/t4", T("Commands this program accepts"))
                    {
                        Collapsible = true, InitiallyOpen = false, Flow = GroupFlow.OneColumn, DynamicRows = AcceptedRows,
                    },
                    new SettingGroup("external-control/t5", T("Recent requests"))
                    {
                        Collapsible = true, InitiallyOpen = true, Flow = GroupFlow.OneColumn, DynamicRows = RecentRows,
                    },
                    // The controller half (REMOTE-CONTROL rule 25, WINDOW.md section 4): C1 to C3 after T1 to T5.
                    new SettingGroup("external-control/c1", T("Devices you can control"))
                    {
                        Collapsible = true, InitiallyOpen = true, Flow = GroupFlow.OneColumn, DynamicRows = TargetRows,
                    },
                    new SettingGroup("external-control/c2", T("Commands"))
                    {
                        Collapsible = true, InitiallyOpen = false, Flow = GroupFlow.OneColumn,
                        OpenWhen = () => _openCommands, DynamicRows = CommandRows,
                    },
                    new SettingGroup("external-control/c3", T("Sent commands"))
                    {
                        Collapsible = true, InitiallyOpen = false, Flow = GroupFlow.OneColumn, DynamicRows = SentRows,
                    },
                },
            };

        // ---- T1 This device ----

        private SettingBase[] ThisDeviceRows()
        {
            RemoteThisDeviceState state = RemoteCommandsView.StateOf(_view);
            string line;
            string? action = null;
            switch (state)
            {
                case RemoteThisDeviceState.Off: line = "Off. Commands from other devices are not accepted."; break;
                case RemoteThisDeviceState.NoServer: line = "No connected exchange server carries commands."; action = "Open exchange settings"; break;
                case RemoteThisDeviceState.SignIn: line = "Sign in to this account again to accept commands."; action = "Sign in again"; break;
                case RemoteThisDeviceState.Offline: line = "On. The exchange server cannot be reached right now."; break;
                default: line = "On. The devices you allow can send commands now."; break;
            }
            var rows = new List<SettingBase>
            {
                new BoolSetting("external-control.listen", T("Listen to commands from my other devices"))
                {
                    Apply = ApplyMode.AtOnce,
                    Read = () => _view.Listening,
                    Write = on => ListenChanged?.Invoke(on),
                },
                new InfoSetting("external-control.state", "")
                {
                    Value = () => T(line),
                    Tone = () => state == RemoteThisDeviceState.Ready ? Tone.Ok : state == RemoteThisDeviceState.Off ? Tone.Neutral : Tone.Warning,
                },
            };
            if (action != null)
                rows.Add(new ActionSetting("external-control.state-action", "")
                {
                    Commands = new[]
                    {
                        state == RemoteThisDeviceState.SignIn
                            ? Command("state-action", T(action), AppGlyphs.Edit, () => Later(() => SignInAgain?.Invoke()))
                            : Command("state-action", T(action), AppGlyphs.Settings, () => OpenExchangeSettings?.Invoke()),
                    },
                });
            if (_view.OfferFirstSignInAfterRefusal)
            {
                rows.Add(new InfoSetting("external-control.refusal-offer", "")
                {
                    Value = () => RemoteControlOnboardingState.FirstSignInQuestionText(T),
                    Tone = () => Tone.Info,
                });
                rows.Add(new ActionSetting("external-control.refusal-actions", "")
                {
                    Commands = new[]
                    {
                        Command("refusal-not-now", T("Not now"), AppGlyphs.Cancel, () => Later(() => AnswerRefusalOffer?.Invoke(false))),
                        Command("refusal-yes", T("Yes"), AppGlyphs.Confirm, () => Later(() => AnswerRefusalOffer?.Invoke(true))),
                    },
                });
            }
            return rows.ToArray();
        }

        // ---- T2 Waiting for your answer ----

        private SettingBase[] PendingRows()
        {
            var rows = new List<SettingBase>();
            foreach (RemoteConsentPending pending in _view.Pending)
            {
                string id = "external-control.pending." + pending.Id.ToString(CultureInfo.InvariantCulture);
                RemoteConsentPending answered = pending;
                rows.Add(new InfoSetting(id + ".prompt", PromptTitle(pending))
                {
                    Value = () => PromptBody(answered) + "\n"
                        + Localization.Format(T, "Kind: {0}", T(RemoteControlWords.ClassCaption(answered.Risk))) + "\n"
                        + Countdown(answered),
                });
                rows.Add(new ActionSetting(id + ".answer", "")
                {
                    Commands = new[]
                    {
                        Command("allow", T("Allow"), AppGlyphs.Confirm, () => Later(() => answered.Answer?.Invoke(true)), CommandRank.Primary),
                        Command("decline", T("Decline"), AppGlyphs.Cancel, () => Later(() => answered.Answer?.Invoke(false))),
                    },
                });
            }
            return rows.ToArray();
        }

        // ---- T3 Who can control this device ----

        private SettingBase[] DeviceRows()
        {
            if (!_view.Listening)
                return new SettingBase[] { Note("external-control.devices-off", T("Turn on listening to choose devices.")) };

            var rows = new List<SettingBase>();
            foreach (RemoteNewDevicePending offer in _view.PendingNewDevices)
            {
                RemoteNewDevicePending item = offer;
                string offerId = "external-control.offer." + Safe(item.DeviceId);
                rows.Add(new InfoSetting(offerId, "")
                {
                    Value = () => RemoteControlOnboardingState.NewDeviceQuestionText(item.DeviceName, T),
                    Tone = () => Tone.Info,
                });
                rows.Add(new ActionSetting(offerId + ".actions", "")
                {
                    Commands = new[]
                    {
                        Command("not-now", T("Not now"), AppGlyphs.Cancel, () => Later(() => item.Answer?.Invoke(false))),
                        Command("yes", T("Yes"), AppGlyphs.Confirm, () => Later(() => item.Answer?.Invoke(true))),
                    },
                });
            }

            if (_view.Entries.Sum(e => e.Devices.Count) == 0)
            {
                if (rows.Count == 0)
                    rows.Add(Note("external-control.devices-none", T("No other device of your account can send commands yet. Sign in on it with the same account.")));
                return rows.ToArray();
            }

            List<string> classes = RemoteControlWords.ShownClasses(AppCommandManifest.Shipped);
            bool several = _view.Entries.Count(e => e.Devices.Count > 0) > 1;
            foreach (RemoteCommandsEntryView entry in _view.Entries)
            {
                if (entry.Devices.Count == 0) continue;
                if (several) rows.Add(Note("external-control.entry." + Safe(entry.EntryId), entry.Label));
                foreach (RemoteCommandsDeviceView device in entry.Devices)
                    rows.AddRange(DeviceRow(entry.EntryId, device, classes));
            }
            return rows.ToArray();
        }

        private IEnumerable<SettingBase> DeviceRow(string entryId, RemoteCommandsDeviceView device, List<string> classes)
        {
            string key = entryId + "|" + device.DeviceId;
            string idName = "external-control.device." + Safe(device.DeviceId);
            string name = RemoteControlWords.CleanName(device.Name);
            string sub = string.Join(" - ", new[] { RemoteControlWords.ProgramName(device.Product), Presence(device.Online, device.LastSeenUtcTicks) }
                .Where(s => s.Length > 0));
            yield return new BoolSetting(idName + ".allow", name)
            {
                Description = sub.Length > 0 ? sub + " - " + T("Allow this device") : T("Allow this device"),
                Apply = ApplyMode.AtOnce,
                Read = () => device.Allowed,
                Write = allowed =>
                {
                    bool saved = SetDeviceAllowed?.Invoke(entryId, device.DeviceId, device.Name, allowed) ?? false;
                    if (saved) _saveFailed.Remove(key); else _saveFailed.Add(key);
                    QueueRefresh();
                },
            };
            if (device.Allowed)
                foreach (string riskClass in classes)
                    yield return ClassRow(entryId, device, riskClass, idName, name, key);
            if (_saveFailed.Contains(key))
                yield return Note(idName + ".failed", T("This change was not saved. Try again."), Tone.Danger);
        }

        private SettingBase ClassRow(string entryId, RemoteCommandsDeviceView device, string riskClass, string idName, string name, string key)
        {
            string caption = T(RemoteControlWords.ClassCaption(riskClass));
            string verbs = string.Join(", ", RemoteControlWords.RemoteVerbs(AppCommandManifest.Shipped).Where(v => v.Risk == riskClass).Select(v => Summary(v.Name)));
            return new ChoiceSetting(idName + "." + riskClass, caption)
            {
                Description = verbs,
                Style = ChoiceStyle.Radio,
                Apply = ApplyMode.AtOnce,
                Choices = () => new[]
                {
                    new ChoiceItem("none", T("No access")),
                    new ChoiceItem(RemoteControl.ConsentAsk, T("Ask each time")),
                    new ChoiceItem(RemoteControl.ConsentAlways, T("Always allow")),
                },
                Read = () => device.Classes.TryGetValue(riskClass, out string? current) && !string.IsNullOrEmpty(current) ? current : "none",
                Write = token =>
                {
                    string? chosen = token == "none" ? null : token;
                    if (chosen == RemoteControl.ConsentAlways && riskClass != "safe" && !ConfirmAlways(name))
                    {
                        QueueRefresh();
                        return;
                    }
                    bool saved = SetClassConsent?.Invoke(entryId, device.DeviceId, device.Name, riskClass, chosen) ?? false;
                    if (saved) _saveFailed.Remove(key); else _saveFailed.Add(key);
                    QueueRefresh();
                },
            };
        }

        /// <summary><c>always-title</c> / <c>always-body</c>; No holds the focus.</summary>
        private bool ConfirmAlways(string deviceName)
        {
            string message = T("Always allow this kind?") + "\n\n" + Localization.Format(T, "{0} will run commands of this kind on this device without asking you.", deviceName);
            return ConfirmDialogSpec.Show(Handle, _language, message, 4, 32, true) == "yes";
        }

        // ---- T4 Commands this program accepts ----

        private SettingBase[] AcceptedRows()
        {
            var rows = new List<SettingBase>();
            foreach (AppCommandSpec spec in RemoteControlWords.RemoteVerbs(AppCommandManifest.Shipped))
            {
                string line = Summary(spec.Name) + " - " + T(RemoteControlWords.ClassCaption(spec.Risk));
                if (spec.RemoteConfirm == RemoteControl.ConfirmDevice) line += " - " + T("Asks on this device every time");
                rows.Add(Note("external-control.verb-info." + Safe(spec.Name), line));
            }
            return rows.ToArray();
        }

        // ---- T5 Recent requests ----

        private SettingBase[] RecentRows()
        {
            List<string> lines = RemoteControlWords.Recent(_view.Log, T);
            return new SettingBase[]
            {
                new InfoSetting("external-control.log", "")
                {
                    Value = () => lines.Count == 0 ? T("No requests yet.") : string.Join("\n", lines),
                    IsData = true,
                },
                new ActionSetting("external-control.open-log", "")
                {
                    Commands = new[] { Command("open-log", T("Open the full log"), AppGlyphs.ChooseFile, OpenLog) },
                },
            };
        }

        // ---- C1 Devices you can control ----

        /// <summary>C1: one row per device of the account that declares <c>command-v1</c>, with presence, the transport and, once asked, its status line (rule 14).</summary>
        private SettingBase[] TargetRows()
        {
            if (_view.Targets.Count == 0)
                return new SettingBase[] { Note("external-control.targets-none", T("No device of your account accepts commands yet. On that device open External control and turn on listening.")) };
            bool several = _view.Targets.Select(t => t.EntryId).Distinct().Count() > 1;
            var rows = new List<SettingBase>();
            foreach (RemoteTargetRowView row in _view.Targets)
            {
                string name = RemoteControlWords.CleanName(row.Device.Name);
                string entryId = row.EntryId, deviceId = row.Device.DeviceId;
                var lines = new List<string>();
                string sub = string.Join(" - ", new[]
                {
                    RemoteControlWords.ProgramName(row.Device.Product),
                    T("Exchange server"), // every device is reached through the exchange server (rule 25; no Drive channel)
                    Presence(row.Device.Online, row.Device.LastSeenUtcTicks),
                }.Where(s => s.Length > 0));
                if (sub.Length > 0) lines.Add(sub);
                string status = StatusLineOf(row.Device);
                if (status.Length > 0) lines.Add(status);
                if (several) lines.Add(row.Label);
                rows.Add(new ActionSetting("external-control.target." + Safe(deviceId), "")
                {
                    Description = string.Join("\n", lines),
                    Commands = new[]
                    {
                        Command("pick", name, AppGlyphs.Forward, () =>
                        {
                            PickTarget?.Invoke(entryId, deviceId);
                            _openCommands = true;
                            QueueRefresh();
                        }),
                    },
                });
            }
            return rows.ToArray();
        }

        // ---- C2 Commands ----

        /// <summary>C2: the chosen device's verbs with their arguments as fields, <c>send</c>, the waiting line and the answer under the verb.</summary>
        private SettingBase[] CommandRows()
        {
            RemoteController.ControllerSnapshot? controller = _view.Controller;
            RemoteController.RemoteTargetDevice? device = controller?.Chosen;
            if (controller == null || device == null)
                return new SettingBase[] { Note("external-control.commands-none", T("Pick a device in Devices you can control.")) };
            if (device.Verbs.Count == 0)
                return new SettingBase[]
                {
                    Note("external-control.commands-wait", controller.WaitingVerb.Length > 0 || device.LastAnswer == null
                        ? T("Waiting for the answer..")
                        : AnswerText(device.LastAnswer!)),
                };

            if (_chosenVerb.Length == 0 || device.Verbs.All(v => v.Name != _chosenVerb)) _chosenVerb = device.Verbs[0].Name;
            RemoteTargetVerb chosen = device.Verbs.First(v => v.Name == _chosenVerb);
            string deviceKey = controller.ChosenDevice + "|" + chosen.Name;
            string entryId = controller.ChosenEntry, deviceId = controller.ChosenDevice;
            bool waiting = controller.WaitingVerb.Length > 0;

            var rows = new List<SettingBase>
            {
                new ChoiceSetting("external-control.verb", T("Commands"))
                {
                    Style = ChoiceStyle.Radio,
                    Apply = ApplyMode.AtOnce,
                    Choices = () => device.Verbs.Select(v => new ChoiceItem(v.Name, VerbLine(v))).ToArray(),
                    Read = () => _chosenVerb,
                    Write = name =>
                    {
                        if (string.IsNullOrEmpty(name) || name == _chosenVerb) return;
                        _chosenVerb = name;
                        QueueRefresh();
                    },
                },
            };
            foreach (RemoteTargetArg arg in chosen.Args)
                rows.Add(ArgField(deviceKey, arg));
            rows.Add(new ActionSetting("external-control.send", "")
            {
                Commands = new[]
                {
                    new KitCommand("send", T("Send"), _ =>
                    {
                        SendChosen(entryId, deviceId, chosen);
                        return Task.CompletedTask;
                    })
                    {
                        Glyph = AppGlyphs.Run,
                        Rank = CommandRank.Primary,
                        CanRun = _ => !waiting,
                    },
                },
            });
            if (waiting) rows.Add(Note("external-control.waiting", T("Waiting for the answer..")));
            string answer = device.LastAnswer == null ? "" : AnswerText(device.LastAnswer!);
            if (answer.Length > 0) rows.Add(Note("external-control.answer", answer));
            return rows.ToArray();
        }

        /// <summary>One argument as a field: a check box for a flag, a list for an enum, a text box for the rest.</summary>
        private SettingBase ArgField(string deviceKey, RemoteTargetArg arg)
        {
            string key = deviceKey + "|" + arg.Name;
            string id = "external-control.arg." + Safe(arg.Name);
            string caption = RemoteControlWords.ArgCaption(arg.Name, T) + (arg.Required ? "*" : "");
            if (arg.Kind == "bool")
                return new BoolSetting(id, caption)
                {
                    Apply = ApplyMode.AtOnce,
                    Read = () => _argValues.TryGetValue(key, out string? was) && bool.TryParse(was, out bool on) && on,
                    Write = on => _argValues[key] = on ? "true" : "false",
                };
            if (arg.Kind == "enum" && arg.Values.Count > 0)
                return new ChoiceSetting(id, caption)
                {
                    Style = ChoiceStyle.DropDown,
                    Apply = ApplyMode.AtOnce,
                    Choices = () => arg.Values.Select(v => new ChoiceItem(v, v)).ToArray(),
                    Read = () => _argValues.TryGetValue(key, out string? was) && arg.Values.Contains(was) ? was : arg.Values[0],
                    Write = value => _argValues[key] = value,
                };
            return new TextSetting(id, caption)
            {
                Apply = ApplyMode.AtOnce,
                LtrValue = true,
                Read = () => _argValues.TryGetValue(key, out string? was) ? was : "",
                Write = value => _argValues[key] = value ?? "",
            };
        }

        /// <summary>C2's <c>send</c>: the rule 14 confirmation of a class that needs it, then the context's send.</summary>
        private void SendChosen(string entryId, string deviceId, RemoteTargetVerb verb)
        {
            if (RemoteControlWords.RequiresControllerConfirmation(verb))
            {
                // Rule 14 / 25: writes-user-data, leaves-machine, device-power, runs-code or confirm: device asks first.
                string message = T("Send this command?") + "\n\n" + T(RemoteControlWords.ClassCaption(verb.Risk));
                if (ConfirmDialogSpec.Show(Handle, _language, message, 4, 32,
                        RemoteControlWords.IsDangerousControllerConfirmation(verb)) != "yes")
                    return;
            }
            var args = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (RemoteTargetArg arg in verb.Args)
            {
                string key = deviceId + "|" + verb.Name + "|" + arg.Name;
                if (_argValues.TryGetValue(key, out string? value) && value.Length > 0) args[arg.Name] = value;
                else if (arg.Kind == "enum" && arg.Values.Count > 0) args[arg.Name] = arg.Values[0];
            }
            SendToTarget?.Invoke(entryId, deviceId, verb.Name, args);
        }

        // ---- C3 Sent commands ----

        /// <summary>C3: the controller's own record of what it sent, newest first, in the line shape of T5 (rule 14).</summary>
        private SettingBase[] SentRows()
        {
            List<string> lines = _view.Controller == null
                ? new List<string>()
                : _view.Controller.Sent.Select(l => RemoteControlWords.Display(l, T)).ToList();
            return new SettingBase[]
            {
                new InfoSetting("external-control.sent", "")
                {
                    Value = () => lines.Count == 0 ? T("No commands sent yet.") : string.Join("\n", lines),
                    IsData = true,
                },
            };
        }

        // ---- the pieces ----

        private static InfoSetting Note(string id, string text, Tone tone = Tone.Neutral)
            => new InfoSetting(id, "") { Value = () => text, Tone = () => tone };

        private static KitCommand Command(string id, string caption, string glyph, Action run, CommandRank rank = default)
            => new KitCommand(id, caption, _ =>
            {
                run();
                return Task.CompletedTask;
            })
            {
                Glyph = glyph,
                Rank = rank,
            };

        private void Later(Action action)
            => _ = _tool.Window.Dispatcher.BeginInvoke(action, DispatcherPriority.Background);

        private string Summary(string verb) => RemoteControlWords.HasSummary(verb) ? T(RemoteControlWords.VerbSummary(verb)) : verb;

        /// <summary>A verb's line in C2: its plain-word summary in the person's language (REMOTE-CONTROL 0.15 rule 25).</summary>
        private string VerbLine(RemoteTargetVerb verb)
            => RemoteControlWords.ControllerVerbLine(verb, T);

        private string PromptTitle(RemoteConsentPending pending)
            => Localization.Format(T, "{0} asks {1}", RemoteControlWords.CleanName(pending.DeviceName), "CyrFlip");

        private string PromptBody(RemoteConsentPending pending)
            => Summary(pending.Verb) + (pending.Arguments.Length > 0 ? " (" + pending.Arguments + ")" : "");

        private string Countdown(RemoteConsentPending pending)
            => Localization.Format(T, "Answer within {0} s. Without an answer the command is not run.",
                Math.Max(0, (int)Math.Ceiling((pending.DeadlineUtc - DateTime.UtcNow).TotalSeconds)).ToString(CultureInfo.InvariantCulture));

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

        private static string Safe(string id)
        {
            var sb = new StringBuilder();
            foreach (char c in id) if (char.IsLetterOrDigit(c) || c == '-') sb.Append(c);
            return sb.ToString();
        }

        private void OpenLog()
        {
            string path = RemoteCommandsLog.FilePath;
            if (!File.Exists(path))
            {
                ConfirmDialogSpec.Show(Handle, _language, T("No requests yet."), 0, 64, false);
                return;
            }
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is FileNotFoundException || ex is InvalidOperationException)
            {
                ConfirmDialogSpec.Show(Handle, _language, T("Windows could not open the log file."), 0, 48, false);
            }
        }

        // ---- geometry ----

        /// <summary>The stored physical bounds, or the default size centred on the pointer's working area (ScreenPlacement clamps both).</summary>
        private void Place()
        {
            if (_placed) return;
            _placed = true;
            ToolWindowHostBridge.PlaceStoredOrCentered(
                _tool.Window,
                _config.ExternalControlX,
                _config.ExternalControlY,
                _config.ExternalControlWidth,
                _config.ExternalControlHeight,
                ExternalControlWindow.DefaultWidth,
                ExternalControlWindow.DefaultHeight,
                ExternalControlWindow.MinWidth,
                ExternalControlWindow.MinHeight);
        }

        private void SaveBounds(Rectangle b)
        {
            if (!_placed || _tool.WindowState != System.Windows.WindowState.Normal || b.Width <= 0 || b.Height <= 0) return;
            if (b == new Rectangle(_config.ExternalControlX, _config.ExternalControlY, _config.ExternalControlWidth, _config.ExternalControlHeight)) return;
            _config.ExternalControlX = b.X;
            _config.ExternalControlY = b.Y;
            _config.ExternalControlWidth = b.Width;
            _config.ExternalControlHeight = b.Height;
            _config.SaveExternalControlWindow();
        }

        private string T(string en) => Localization.Translate(_language, en);
    }
}
#endif
