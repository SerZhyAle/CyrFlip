#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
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
        private readonly CompanionToolWindow? _tool;
        private readonly DispatcherTimer? _countdown;
        private string _language;

        private static readonly IReadOnlyList<RemoteAccessGroupSpec> T3Groups =
            RemoteControlAccessTable.BuildGroups(AppCommandManifest.Shipped);
        private RemoteCommandsView _view = new RemoteCommandsView();
        private string? _t3SelectedDevice;
        private RemoteAccessPlannedChange? _t3Undo;
        private bool _t3SaveFailed;
        private readonly HashSet<string> _t3ConfirmedAlways = new HashSet<string>(StringComparer.Ordinal);
        /// <summary>The person's own argument values, kept across redraws: <c>device|verb|arg</c> to the typed value.</summary>
        private readonly Dictionary<string, string> _argValues = new Dictionary<string, string>(StringComparer.Ordinal);
        /// <summary>Cached slider values between drag and answer refresh.</summary>
        private readonly Dictionary<string, int> _sliderDrafts = new Dictionary<string, int>(StringComparer.Ordinal);
        private string _activeView;
        private string _openFormVerb = "";
        private string _formError = "";
        private bool _showOptionalArgs;
        private bool _notAllowedOpen;
        private bool _autoPicked;
        private bool _placed;
        private bool _refreshQueued;
        private bool _openDevices;

        internal ExternalControlWindowView(AppConfig config, string uiLanguage, Func<RemoteCommandsView> source)
            : this(config, uiLanguage, source, headless: false)
        {
        }

        internal static ExternalControlWindowView CreateHeadlessForTest(AppConfig config, string uiLanguage, Func<RemoteCommandsView> source)
            => new ExternalControlWindowView(config, uiLanguage, source, headless: true);

        private ExternalControlWindowView(AppConfig config, string uiLanguage, Func<RemoteCommandsView> source, bool headless)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _source = source ?? throw new ArgumentNullException(nameof(source));
            _language = string.IsNullOrWhiteSpace(uiLanguage) ? Localization.DefaultLanguage() : uiLanguage;
            _activeView = string.Equals(_config.ExternalControlView, "this", StringComparison.Ordinal) ? "this" : "control";
            ReadSource();
            if (headless) return;

            _tool = new CompanionToolWindow(_language, new ToolWindowOptions
            {
                Id = "name",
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
        internal Func<IReadOnlyList<RemoteGrantDeviceUpdate>, bool>? ApplyGrants { get; set; }
        internal Func<RemoteAlwaysConfirmation, bool>? ConfirmAlwaysOverride { get; set; }
        internal Action? OpenExchangeSettings { get; set; }
        internal Action? SignInAgain { get; set; }
        internal Action<string, string>? PickTarget { get; set; }
        internal Func<string, string, string, Dictionary<string, string>, bool>? SendToTarget { get; set; }
        internal Action<string, string>? RemoveDevice { get; set; }
        internal Action? OpenLinkScreen { get; set; }

        internal IntPtr Handle => _tool?.Handle ?? IntPtr.Zero;

        internal bool IsDisposed => _tool?.IsDisposed ?? false;

        internal bool Visible => _tool?.Visible ?? false;

        internal System.Windows.WindowState WindowState
        {
            get => _tool?.WindowState ?? System.Windows.WindowState.Normal;
            set { if (_tool != null) _tool.WindowState = value; }
        }

        internal void ApplyLanguage(string uiLanguage)
        {
            if (string.IsNullOrWhiteSpace(uiLanguage) || IsDisposed) return;
            _language = uiLanguage;
            ReadSource();
            _tool?.ApplyLanguage(uiLanguage);
        }

        internal void Show()
        {
            if (IsDisposed || _tool == null) return;
            AutoPickIfNeeded();
            Place();
            _tool.Show();
            Refresh();
        }

        internal void Close() => _tool?.Close();

        /// <summary>Switches to the "Who controls this one" view and opens T3 (<c>WINDOW.md</c> 0.20 section 2 item 5).</summary>
        internal void ShowDevices()
        {
            _activeView = "this";
            _config.ExternalControlView = "this";
            _config.SaveExternalControlWindow();
            _openDevices = true;
            Refresh();
        }

        /// <summary>Reads the context's view and redraws the page one dispatcher turn later. UI thread.</summary>
        internal void RefreshFromSource()
        {
            if (IsDisposed) return;
            ReadSource();
            if (_tool != null) AutoPickIfNeeded();
            if (_view.Pending.Count > 0 && _countdown != null && !_countdown.IsEnabled) _countdown.Start();
            QueueRefresh();
        }

        public void Dispose()
        {
            _countdown?.Stop();
            _tool?.Dispose();
        }

        internal void ReadSource()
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
            if (_refreshQueued || IsDisposed || _tool == null) return;
            _refreshQueued = true;
            _ = _tool.Window.Dispatcher.BeginInvoke(new Action(() =>
            {
                _refreshQueued = false;
                Refresh();
            }), DispatcherPriority.Background);
        }

        private void Refresh()
        {
            if (!IsDisposed) _tool?.Refresh();
        }

        // ---- Page ----

        private PageNode CreatePageNode()
            => new PageNode("external-control", T("External control"), AppGlyphs.ExchangeServer)
            {
                HelpId = "external-control-window",
                Content = BuildPage,
            };

        internal SettingsPage BuildPage()
            => new SettingsPage
            {
                Groups = new[]
                {
                    // Shown above both views while a confirmation is open in strict mode (WINDOW.md 0.20/0.29 section 4 T2).
                    new SettingGroup("t2", T("Waiting for your answer"))
                    {
                        ShowRowCount = false, Collapsible = true, InitiallyOpen = true, Flow = GroupFlow.OneColumn,
                        VisibleWhen = () => RemoteControlMyDevices.ShowT2(_view), DynamicRows = PendingRows,
                    },
                    new SettingGroup("external-control/view", "")
                    {
                        ShowRowCount = false, Collapsible = false, InitiallyOpen = true, Flow = GroupFlow.OneColumn, DynamicRows = ViewSwitchRows,
                    },
                    // Controller half ("Control others") first, then target half ("Who controls this one").
                    new SettingGroup("c1", T("Devices you can control"))
                    {
                        ShowRowCount = false, Collapsible = true, InitiallyOpen = true, Flow = GroupFlow.OneColumn,
                        VisibleWhen = () => _activeView == "control", DynamicRows = TargetRows,
                    },
                    new SettingGroup("c2", T("Commands"))
                    {
                        ShowRowCount = false, Collapsible = true, InitiallyOpen = true, Flow = GroupFlow.OneColumn,
                        VisibleWhen = () => _activeView == "control", DynamicRows = CommandRows,
                    },
                    new SettingGroup("c3", T("Sent commands"))
                    {
                        ShowRowCount = false, Collapsible = true, InitiallyOpen = false, Flow = GroupFlow.OneColumn,
                        VisibleWhen = () => _activeView == "control", DynamicRows = SentRows,
                    },
                    new SettingGroup("t1", T("This device"))
                    {
                        ShowRowCount = false, Collapsible = true, InitiallyOpen = true, Flow = GroupFlow.OneColumn,
                        VisibleWhen = () => _activeView == "this", DynamicRows = ThisDeviceRows,
                    },
                    new SettingGroup(RemoteControlMyDevices.MyDevicesId, T("My devices"))
                    {
                        ShowRowCount = false, Collapsible = true, InitiallyOpen = true, Flow = GroupFlow.OneColumn,
                        VisibleWhen = () => _activeView == "this" && RemoteControlMyDevices.ShowMyDevicesSection(_view),
                        OpenWhen = () => _openDevices && _view.PersonalMode ? true : null, DynamicRows = MyDevicesRows,
                    },
                    new SettingGroup("t3", T("Who can control this device"))
                    {
                        ShowRowCount = false, Collapsible = true, InitiallyOpen = true, Flow = GroupFlow.OneColumn,
                        VisibleWhen = () => RemoteControlMyDevices.ShowT3(_view) && _activeView == "this",
                        OpenWhen = () => _openDevices && !_view.PersonalMode ? true : null, DynamicRows = DeviceRows,
                    },
                    // WINDOW.md section 4 T4: collapsed when the window opens.
                    new SettingGroup("t4", T("Commands this program accepts"))
                    {
                        ShowRowCount = false, Collapsible = true, InitiallyOpen = false, Flow = GroupFlow.OneColumn,
                        VisibleWhen = () => _activeView == "this", DynamicRows = AcceptedRows,
                    },
                    new SettingGroup("t5", T("Recent requests"))
                    {
                        ShowRowCount = false, Collapsible = true, InitiallyOpen = true, Flow = GroupFlow.OneColumn,
                        VisibleWhen = () => !_view.PersonalMode && _activeView == "this", DynamicRows = RecentRows,
                    },
                    new SettingGroup(RemoteControlMyDevices.LogId, T("Recent requests"))
                    {
                        ShowRowCount = false, Collapsible = true, InitiallyOpen = true, Flow = GroupFlow.OneColumn,
                        VisibleWhen = () => _view.PersonalMode && _activeView == "this", DynamicRows = RecentRows,
                    },
                },
            };

        private SettingBase[] ViewSwitchRows()
            => new SettingBase[]
            {
                new ChoiceSetting("external-control.view-switch", "")
                {
                    Style = ChoiceStyle.Radio,
                    Apply = ApplyMode.AtOnce,
                    Choices = () => new[]
                    {
                        new ChoiceItem("control", T("Control others")) { AutomationId = "view-control" },
                        new ChoiceItem("this", T("Who controls this one")) { AutomationId = "view-this" },
                    },
                    Read = () => _activeView,
                    Write = v =>
                    {
                        if ((v != "control" && v != "this") || v == _activeView) return;
                        _activeView = v;
                        _config.ExternalControlView = v;
                        _config.SaveExternalControlWindow();
                        if (v == "control" && _tool != null) AutoPickIfNeeded();
                        QueueRefresh();
                    },
                },
            }.Concat(_activeView == "control" ? new SettingBase[] { ViewStateRow() } : Array.Empty<SettingBase>()).ToArray();

        // "Is this PC listening?" answered in the view the window opens on; "Who controls this one" has T1 for it.
        private SettingBase ViewStateRow()
            => new InfoSetting("view-state", "")
            {
                Value = () => T(RemoteControlWords.ThisDeviceStateLine(RemoteCommandsView.StateOf(_view))),
                Tone = () => StateTone(RemoteCommandsView.StateOf(_view)),
            };

        private static Tone StateTone(RemoteThisDeviceState state)
            => state == RemoteThisDeviceState.Ready ? Tone.Ok : state == RemoteThisDeviceState.Off ? Tone.Neutral : Tone.Warning;

        // ---- T1 This device ----

        private SettingBase[] ThisDeviceRows()
        {
            RemoteThisDeviceState state = RemoteCommandsView.StateOf(_view);
            string line = RemoteControlWords.ThisDeviceStateLine(state);
            string? action = state == RemoteThisDeviceState.NoServer ? "Open exchange settings"
                : state == RemoteThisDeviceState.SignIn ? "Sign in again" : null;
            var rows = new List<SettingBase>
            {
                new BoolSetting("switch", T("Listen to commands from my other devices"))
                {
                    Apply = ApplyMode.AtOnce,
                    Read = () => _view.Listening,
                    Write = on => ListenChanged?.Invoke(on),
                },
                new InfoSetting(RemoteControlWords.ThisDeviceStateId(state), "")
                {
                    Value = () => T(line),
                    Tone = () => StateTone(state),
                },
            };
            if (action != null)
            {
                string actionRowId = state == RemoteThisDeviceState.SignIn
                    ? "external-control.state-action.sign-in"
                    : "external-control.state-action.exchange";
                rows.Add(new ActionSetting(actionRowId, "")
                {
                    Commands = new[]
                    {
                        state == RemoteThisDeviceState.SignIn
                            ? Command("sign-in", T(action), AppGlyphs.Edit, () => Later(() => SignInAgain?.Invoke()))
                            : Command("open-exchange", T(action), AppGlyphs.Settings, () => OpenExchangeSettings?.Invoke()),
                    },
                });
            }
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
                int pendingId = pending.Id;
                string id = "external-control.pending." + pendingId.ToString(CultureInfo.InvariantCulture);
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
                        Command("allow", T("Allow"), AppGlyphs.Confirm, () => Later(() => FindPending(pendingId)?.Answer?.Invoke(true)), CommandRank.Primary),
                        Command("decline", T("Decline"), AppGlyphs.Cancel, () => Later(() => FindPending(pendingId)?.Answer?.Invoke(false))),
                    },
                });
            }
            return rows.ToArray();
        }

        // ---- My devices (WINDOW.md 0.29 section 4a, CYRFLP-0603) ----

        private SettingBase[] MyDevicesRows()
        {
            if (!_view.PersonalMode)
            {
                if (!RemoteControlMyDevices.ShowUpgradeOffer(_view)) return Array.Empty<SettingBase>();
                return new SettingBase[]
                {
                    new ActionSetting("external-control.my-devices.upgrade", "")
                    {
                        Commands = new[]
                        {
                            Command(RemoteControlMyDevices.UpgradeOfferId,
                                T("Make your devices work together without questions"),
                                AppGlyphs.Add,
                                () => OpenLinkScreen?.Invoke()),
                        },
                    },
                };
            }

            var rows = new List<SettingBase>
            {
                new ActionSetting("external-control.my-devices.add", "")
                {
                    Commands = new[]
                    {
                        Command(RemoteControlMyDevices.AddId, T("Add device"), AppGlyphs.Add, () => OpenLinkScreen?.Invoke()),
                    },
                },
            };

            if (RemoteControlMyDevices.ShowServerUpdate(_view))
                rows.Add(Note(RemoteControlMyDevices.ServerUpdateId,
                    T("This server needs an update for personal mode. The program keeps working as before."),
                    Tone.Warning));

            List<MyDeviceRow> devices = RemoteControlMyDevices.BuildRows(_view);
            if (devices.Count == 0)
            {
                rows.Add(Note(RemoteControlMyDevices.EmptyId,
                    T("No linked devices yet. Add a device to open its files and control it.")));
                return rows.ToArray();
            }

            if (devices.Any(d => d.NeedsUpdateDevice))
                rows.Add(Note(RemoteControlMyDevices.UpdateDeviceId,
                    T("Update the program on this device to link it"),
                    Tone.Warning));

            for (int i = 0; i < devices.Count; i++)
            {
                MyDeviceRow item = devices[i];
                int index = i;
                string entryId = item.EntryId;
                string deviceId = item.DeviceId;
                rows.Add(new InfoSetting(item.ElementId, "")
                {
                    Value = () => MyDeviceLabelAt(index),
                    Tone = () => FindMyDevice(entryId, deviceId)?.NeedsUpdateDevice == true ? Tone.Warning : Tone.Neutral,
                });
                var commands = new List<KitCommand>(2);
                if (!item.NeedsUpdateDevice)
                {
                    commands.Add(new KitCommand(item.ControlElementId, T("Control"), _ =>
                    {
                        ControlMyDevice(entryId, deviceId);
                        return Task.CompletedTask;
                    })
                    {
                        Glyph = AppGlyphs.Run,
                        CanRun = _ => FindMyDevice(entryId, deviceId)?.CanControl == true,
                    });
                }
                commands.Add(new KitCommand(item.RemoveElementId, T("Remove"), _ =>
                {
                    Later(() => RemoveDevice?.Invoke(entryId, deviceId));
                    return Task.CompletedTask;
                })
                {
                    Glyph = AppGlyphs.Remove,
                });
                rows.Add(new ActionSetting(
                    item.ElementId + ".actions." + (item.NeedsUpdateDevice ? "unlinked" : "linked") + "." + entryId + "." + deviceId,
                    "")
                {
                    Commands = commands.ToArray(),
                });
            }

            return rows.ToArray();
        }

        private string MyDeviceLabelAt(int index)
        {
            List<MyDeviceRow> devices = RemoteControlMyDevices.BuildRows(_view);
            return index >= 0 && index < devices.Count ? RemoteControlMyDevices.FormatRowLabel(devices[index], T) : "";
        }

        private MyDeviceRow? FindMyDevice(string entryId, string deviceId)
            => RemoteControlMyDevices.BuildRows(_view)
                .FirstOrDefault(r => string.Equals(r.EntryId, entryId, StringComparison.Ordinal)
                    && string.Equals(r.DeviceId, deviceId, StringComparison.Ordinal));

        private void ControlMyDevice(string entryId, string deviceId)
        {
            _activeView = "control";
            _config.ExternalControlView = "control";
            _config.SaveExternalControlWindow();
            _openFormVerb = "";
            _formError = "";
            _showOptionalArgs = false;
            PickTarget?.Invoke(entryId, deviceId);
            QueueRefresh();
        }

        // ---- T3 Who can control this device ----

        private SettingBase[] DeviceRows()
        {
            if (!_view.Listening)
                return new SettingBase[] { Note("t3-off", T("Turn on listening to choose devices.")) };

            var rows = new List<SettingBase>();
            foreach (RemoteNewDevicePending offer in _view.PendingNewDevices)
            {
                RemoteNewDevicePending item = offer;
                string offerDeviceId = item.DeviceId;
                string offerId = "external-control.offer." + rows.Count.ToString(CultureInfo.InvariantCulture);
                rows.Add(new InfoSetting(offerId, "")
                {
                    Value = () => RemoteControlOnboardingState.NewDeviceQuestionText(item.DeviceName, T),
                    Tone = () => Tone.Info,
                });
                rows.Add(new ActionSetting(offerId + ".actions", "")
                {
                    Commands = new[]
                    {
                        Command("not-now", T("Not now"), AppGlyphs.Cancel, () => Later(() => FindOffer(offerDeviceId)?.Answer?.Invoke(false))),
                        Command("yes", T("Yes"), AppGlyphs.Confirm, () => Later(() => FindOffer(offerDeviceId)?.Answer?.Invoke(true))),
                    },
                });
            }

            List<RemoteAccessDeviceEntry> devices = RemoteControlAccessTable.FlattenDevices(_view);
            if (devices.Count == 0)
            {
                if (rows.Count == 0)
                    rows.Add(Note("t3-empty", T("No other device of your account can send commands yet. Sign in on it with the same account.")));
                return rows.ToArray();
            }

            _t3SelectedDevice = RemoteControlAccessTable.ResolveSelection(_t3SelectedDevice, RemoteControlAccessTable.FlattenTargets(_view));

            rows.Add(new ChoiceSetting("t3-for", T("Set up for"))
            {
                Style = ChoiceStyle.DropDown,
                Apply = ApplyMode.AtOnce,
                Choices = BuildT3PickerChoices,
                Read = ResolveCurrentT3Key,
                Write = key =>
                {
                    if (string.Equals(_t3SelectedDevice, key, StringComparison.Ordinal)) return;
                    _t3SelectedDevice = key;
                    _t3Undo = null;
                    _t3SaveFailed = false;
                    QueueRefresh();
                },
            });

            var bulkCommands = new List<KitCommand>
            {
                BulkCommand("bulk-none", T("Deny everything"), AppGlyphs.Cancel, RemoteBulkOp.None),
                BulkCommand("bulk-safe", T("Safe only"), AppGlyphs.Confirm, RemoteBulkOp.Safe),
                BulkCommand("bulk-ask", T("Ask about everything"), AppGlyphs.Info, RemoteBulkOp.Ask),
                BulkCommand("bulk-always", T("Allow everything"), AppGlyphs.StatusWarning, RemoteBulkOp.Always),
            };
            if (devices.Any(d => d.Key == _t3SelectedDevice) && devices.Count > 1)
                bulkCommands.Add(BulkCommand("bulk-copy", T("Same for all devices"), AppGlyphs.Copy, RemoteBulkOp.CopyToAll));
            bulkCommands.Add(BulkCommand("bulk-all-to-all", T("Allow everything to all devices"), AppGlyphs.StatusWarning, RemoteBulkOp.AllToAll));
            rows.Add(new ActionSetting("external-control.t3-bulk", "") { Commands = bulkCommands.ToArray() });

            if (_t3Undo != null)
            {
                rows.Add(Note(
                    "bulk-done",
                    Localization.Format(T, "Changed: {0}", _t3Undo.ChangedCount.ToString(CultureInfo.InvariantCulture))));
                rows.Add(new ActionSetting("external-control.t3-undo", "")
                {
                    Commands = new[] { Command("undo", T("Put it back"), AppGlyphs.Undo, UndoT3Change) },
                });
            }

            if (_t3SaveFailed)
                rows.Add(Note("save-failed", T("This change was not saved. Try again."), Tone.Danger));

            rows.Add(new ChoiceTableSetting("external-control.t3-table", "")
            {
                Read = BuildT3TableData,
                SelectCell = sel =>
                {
                    HandleT3CellSelect(sel);
                    return Task.CompletedTask;
                },
            });

            return rows.ToArray();
        }

        private string ResolveCurrentT3Key()
        {
            List<RemoteAccessDeviceEntry> devices = RemoteControlAccessTable.FlattenTargets(_view);
            _t3SelectedDevice = RemoteControlAccessTable.ResolveSelection(_t3SelectedDevice, devices);
            return _t3SelectedDevice;
        }

        private ChoiceItem[] BuildT3PickerChoices()
        {
            List<RemoteAccessDeviceEntry> devices = RemoteControlAccessTable.FlattenDevices(_view);
            var items = new List<ChoiceItem>(devices.Count + 1)
            {
                new ChoiceItem(
                    RemoteControlAccessTable.AllDevicesKey,
                    Localization.Format(T, "All devices ({0})", devices.Count.ToString(CultureInfo.InvariantCulture))) { AutomationId = "all-devices" },
            };
            int templates = 0;
            foreach (RemoteAccessDeviceEntry template in RemoteControlAccessTable.FlattenTargets(_view).Where(t => t.IsTemplate))
            {
                items.Add(new ChoiceItem(template.Key, RemoteControlAccessTable.FormatDevicePickerLabel(template, T3Groups, T))
                {
                    AutomationId = ++templates == 1 ? "new-devices" : "new-devices." + templates.ToString(CultureInfo.InvariantCulture),
                });
            }
            for (int i = 0; i < devices.Count; i++)
            {
                RemoteAccessDeviceEntry entry = devices[i];
                items.Add(new ChoiceItem(entry.Key, RemoteControlAccessTable.FormatDevicePickerLabel(entry, T3Groups, T))
                {
                    AutomationId = RemoteControlWords.DeviceIdAt(i),
                });
            }
            return items.ToArray();
        }

        private KitCommand BulkCommand(string id, string caption, string glyph, RemoteBulkOp op)
            => new KitCommand(id, caption, _ =>
            {
                List<RemoteAccessDeviceEntry> devices = RemoteControlAccessTable.FlattenTargets(_view);
                string key = RemoteControlAccessTable.ResolveSelection(_t3SelectedDevice, devices);
                RemoteAccessPlannedChange plan = RemoteControlAccessTable.PlanBulk(devices, key, T3Groups, op, AppCommandManifest.Shipped);
                ApplyT3Plan(plan, devices.Count(d => !d.IsTemplate), key, isSingleRowSingleDevice: false);
                return Task.CompletedTask;
            })
            {
                Glyph = glyph,
                CanRun = _ =>
                {
                    List<RemoteAccessDeviceEntry> devices = RemoteControlAccessTable.FlattenTargets(_view);
                    string key = RemoteControlAccessTable.ResolveSelection(_t3SelectedDevice, devices);
                    return RemoteControlAccessTable.PlanBulk(devices, key, T3Groups, op, AppCommandManifest.Shipped).ChangedCount > 0;
                },
            };

        private ChoiceTableData BuildT3TableData()
        {
            List<RemoteAccessDeviceEntry> devices = RemoteControlAccessTable.FlattenTargets(_view);
            string key = RemoteControlAccessTable.ResolveSelection(_t3SelectedDevice, devices);
            _t3SelectedDevice = key;
            List<RemoteAccessDeviceEntry> targets = string.Equals(key, RemoteControlAccessTable.AllDevicesKey, StringComparison.Ordinal)
                ? devices.Where(d => !d.IsTemplate).ToList()
                : devices.Where(d => string.Equals(d.Key, key, StringComparison.Ordinal)).ToList();

            var groups = new List<ChoiceTableGroup>(T3Groups.Count);
            foreach (RemoteAccessGroupSpec g in T3Groups)
            {
                var tableRows = new List<ChoiceTableRow>(g.Rows.Count);
                foreach (RemoteAccessRowSpec r in g.Rows)
                {
                    string? level = RemoteControlAccessTable.CommonRowLevel(targets, r, out bool mixed);
                    string caption = r.IsBasics ? T("See that this program is on and what it can do") : Summary(r.Id);
                    tableRows.Add(new ChoiceTableRow(r.Id, caption)
                    {
                        AutomationId = "row." + RemoteControlWords.VerbId(r.Id),
                        CellIdPrefix = "cell." + RemoteControlWords.VerbId(r.Id),
                        Description = r.IsDeviceConfirm ? T("Asks on this device every time") : null,
                        SelectedColumnId = level,
                        Badge = mixed ? T("differs") : null,
                        BadgeTone = Tone.Warning,
                        UnavailableColumns = r.IsDeviceConfirm ? new[] { RemoteControlAccessTable.ColumnAlways } : null,
                    });
                }
                groups.Add(new ChoiceTableGroup(g.RiskClass, T(RemoteControlWords.ClassCaption(g.RiskClass)))
                {
                    AutomationId = "class-" + g.RiskClass,
                    CellIdPrefix = "cell.class-" + g.RiskClass,
                    SelectedColumnId = RemoteControlAccessTable.GroupSelectedColumn(targets, g),
                    UnavailableColumns = g.AllDeviceConfirm ? new[] { RemoteControlAccessTable.ColumnAlways } : null,
                    Rows = tableRows.ToArray(),
                });
            }

            return new ChoiceTableData
            {
                CaptionHeading = T("Command"),
                CaptionHeadingAutomationId = "col-command",
                Columns = new[]
                {
                    new ChoiceTableColumn(RemoteControlAccessTable.ColumnNone, T("Never"), T("No access")) { AutomationId = "col-none" },
                    new ChoiceTableColumn(RemoteControlAccessTable.ColumnAsk, T("Ask"), T("Ask each time")) { AutomationId = "col-ask" },
                    new ChoiceTableColumn(RemoteControlAccessTable.ColumnAlways, T("Always"), T("Always allow")) { AutomationId = "col-always" },
                },
                Groups = groups.ToArray(),
                EmptyText = T("No other device of your account can send commands yet. Sign in on it with the same account."),
            };
        }

        private void HandleT3CellSelect(ChoiceTableSelection selection)
        {
            List<RemoteAccessDeviceEntry> devices = RemoteControlAccessTable.FlattenTargets(_view);
            string key = RemoteControlAccessTable.ResolveSelection(_t3SelectedDevice, devices);
            RemoteAccessPlannedChange plan = RemoteControlAccessTable.PlanCell(
                devices, key, T3Groups, selection.IsGroup, selection.GroupId, selection.RowId, selection.ColumnId, AppCommandManifest.Shipped);
            bool singleRowSingleDevice = !selection.IsGroup
                && !string.Equals(key, RemoteControlAccessTable.AllDevicesKey, StringComparison.Ordinal);
            ApplyT3Plan(plan, devices.Count(d => !d.IsTemplate), key, singleRowSingleDevice);
        }

        private void ApplyT3Plan(RemoteAccessPlannedChange plan, int totalDeviceCount, string selectedKey, bool isSingleRowSingleDevice)
        {
            if (plan.ChangedCount == 0)
            {
                QueueRefresh();
                return;
            }

            RemoteAlwaysConfirmation? confirm = RemoteControlAccessTable.BuildAlwaysConfirmation(
                plan, selectedKey, totalDeviceCount, isSingleRowSingleDevice, _t3ConfirmedAlways, T);
            if (confirm != null)
            {
                bool accepted = ConfirmAlwaysOverride != null
                    ? ConfirmAlwaysOverride(confirm)
                    : ConfirmDialogSpec.ShowAlwaysAllow(Handle, _language, confirm.Title, confirm.Body);
                if (!accepted)
                {
                    QueueRefresh();
                    return;
                }
                foreach (string k in confirm.ConfirmKeys)
                    _t3ConfirmedAlways.Add(k);
            }

            bool saved = ApplyGrants?.Invoke(plan.Updates) ?? false;
            if (saved)
            {
                _t3SaveFailed = false;
                _t3Undo = plan.RecordsUndo ? plan : null;
                ReadSource();
            }
            else
            {
                _t3SaveFailed = true;
            }
            QueueRefresh();
        }

        private void UndoT3Change()
        {
            RemoteAccessPlannedChange? undo = _t3Undo;
            if (undo == null) return;
            List<RemoteAccessDeviceEntry> devices = RemoteControlAccessTable.FlattenTargets(_view);
            var liveKeys = new HashSet<string>(devices.Select(d => d.Key), StringComparer.Ordinal);
            List<RemoteGrantDeviceUpdate> restore = undo.UndoSnapshot
                .Where(u => liveKeys.Contains(u.EntryId + "|" + u.DeviceId))
                .ToList();
            if (restore.Count == 0)
            {
                _t3Undo = null;
                QueueRefresh();
                return;
            }
            bool saved = ApplyGrants?.Invoke(restore) ?? false;
            if (saved)
            {
                _t3SaveFailed = false;
                _t3Undo = null;
                ReadSource();
            }
            else
            {
                _t3SaveFailed = true;
            }
            QueueRefresh();
        }

        // ---- T4 Commands this program accepts ----

        private SettingBase[] AcceptedRows()
        {
            var rows = new List<SettingBase>();
            foreach (IGrouping<string, AppCommandSpec> group in RemoteControlWords.RemoteVerbsByClass(AppCommandManifest.Shipped))
            {
                rows.Add(Note("accepted-class." + group.Key, T(RemoteControlWords.ClassCaption(group.Key))));
                foreach (AppCommandSpec spec in group)
                {
                    string line = Summary(spec.Name);
                    if (spec.RemoteConfirm == RemoteControl.ConfirmDevice) line += " - " + T("Asks on this device every time");
                    rows.Add(Note("accepted." + RemoteControlWords.VerbId(spec.Name), "    " + line));
                }
            }
            return rows.ToArray();
        }

        // ---- T5 Recent requests ----

        private SettingBase[] RecentRows()
        {
            List<string> lines = RemoteControlWords.Recent(_view.Log, T);
            return new SettingBase[]
            {
                new InfoSetting(lines.Count == 0 ? "t5-empty" : "recent-requests", "")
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

        /// <summary>C1: device dropdown with reachable first and unreachable last/unpickable, plus auto-filled state line.</summary>
        private SettingBase[] TargetRows()
        {
            if (_view.Entries.Count == 0)
                return new SettingBase[]
                {
                    Note("c1-no-account", T(RemoteControlWords.NoAccountLine), Tone.Warning),
                    new ActionSetting("external-control.c1-no-account", "")
                    {
                        Commands = new[] { Command("c1-open-exchange", T("Open exchange settings"), AppGlyphs.Settings, () => OpenExchangeSettings?.Invoke()) },
                    },
                };
            if (_view.Targets.Count == 0)
                return new SettingBase[] { Note("c1-empty", T("No device of your account accepts commands yet. On that device open External control and turn on listening.")) };

            List<RemoteTargetRowView> sorted = RemoteControlPanel.SortTargets(_view.Targets);
            bool several = sorted.Select(t => t.EntryId).Distinct().Count() > 1;

            var rows = new List<SettingBase>
            {
                new ChoiceSetting("device", T("Devices you can control"))
                {
                    Style = ChoiceStyle.DropDown,
                    Apply = ApplyMode.AtOnce,
                    Choices = () => RemoteControlPanel.SortTargets(_view.Targets).Select((row, index) =>
                    {
                        string key = row.EntryId + "|" + row.Device.DeviceId;
                        string name = RemoteControlWords.CleanName(row.Device.Name);
                        string program = RemoteControlWords.ProgramName(row.Device.Product);
                        string presence = Presence(row.Device.Online, row.Device.LastSeenUtcTicks);
                        string label = string.Join(" - ", new[] { name, program, presence }.Where(s => s.Length > 0));
                        return new ChoiceItem(key, label)
                        {
                            AutomationId = RemoteControlWords.DeviceIdAt(index),
                            IsEnabled = row.Device.Online,
                        };
                    }).ToArray(),
                    Read = () => _view.Controller?.Chosen != null
                        ? _view.Controller.ChosenEntry + "|" + _view.Controller.ChosenDevice
                        : "",
                    Write = selected =>
                    {
                        if (string.IsNullOrEmpty(selected)) return;
                        RemoteTargetRowView? match = _view.Targets.FirstOrDefault(r =>
                            string.Equals(r.EntryId + "|" + r.Device.DeviceId, selected, StringComparison.Ordinal));
                        if (match == null || !match.Device.Online)
                        {
                            QueueRefresh();
                            return;
                        }
                        string nowKey = _view.Controller?.Chosen != null
                            ? _view.Controller.ChosenEntry + "|" + _view.Controller.ChosenDevice
                            : "";
                        if (string.Equals(nowKey, selected, StringComparison.Ordinal)) return;
                        _openFormVerb = "";
                        _formError = "";
                        _showOptionalArgs = false;
                        PickTarget?.Invoke(match.EntryId, match.Device.DeviceId);
                        QueueRefresh();
                    },
                },
            };

            RemoteController.RemoteTargetDevice? chosen = _view.Controller?.Chosen;
            RemoteTargetRowView? chosenRow = chosen == null
                ? null
                : sorted.FirstOrDefault(r => string.Equals(r.Device.DeviceId, chosen.DeviceId, StringComparison.Ordinal));
            if (chosen != null)
            {
                var lines = new List<string>();
                string meta = string.Join(" - ", new[]
                {
                    RemoteControlWords.ProgramName(chosen.Product),
                    T("Exchange server"),
                    Presence(chosen.Online, chosen.LastSeenUtcTicks),
                }.Where(s => s.Length > 0));
                if (meta.Length > 0) lines.Add(meta);
                string stateLine = RemoteControlPanel.FormatStateLine(chosen, T);
                if (stateLine.Length > 0) lines.Add(stateLine);
                if (several && chosenRow != null) lines.Add(chosenRow.Label);
                if (lines.Count > 0)
                    rows.Add(Note("device-state", string.Join("\n", lines)));
            }
            return rows.ToArray();
        }

        // ---- C2 Commands ----

        /// <summary>C2: intent-grouped one-press command panel, sliders, inline forms, list rows, and disabled disallowed commands.</summary>
        private SettingBase[] CommandRows()
        {
            RemoteController.ControllerSnapshot? controller = _view.Controller;
            RemoteController.RemoteTargetDevice? device = controller?.Chosen;
            if (controller == null || device == null)
                return new SettingBase[] { Note("external-control.commands-none", T("Pick a device in Devices you can control.")) };
            if (device.Verbs.Count == 0)
                return new SettingBase[]
                {
                    controller.WaitingVerb.Length > 0 || device.LastAnswer == null
                        ? Note("waiting", T("Waiting for the answer.."))
                        : Note("answer." + RemoteControlWords.VerbId(device.LastAnswer.Verb), RemoteControlPanel.FormatAnswer(device.LastAnswer, T)),
                };

            PanelModel panel = RemoteControlPanel.BuildPanel(device, controller.PowerCountdownActive, controller.ActiveAskQuestionId, T);
            string deviceId = controller.ChosenDevice;
            var rows = new List<SettingBase>();

            foreach (PanelGroup group in panel.Groups)
            {
                bool groupWaiting = controller.WaitingGroups.ContainsKey(group.Id);
                List<PanelItem> buttons = group.Items.Where(i => i.Kind == PanelItemKind.Button || i.Kind == PanelItemKind.FormTrigger).ToList();
                List<PanelItem> sliders = group.Items.Where(i => i.Kind == PanelItemKind.VolumeSlider || i.Kind == PanelItemKind.BrightnessSlider).ToList();

                if (buttons.Count > 0 || sliders.Count > 0)
                    rows.Add(Note(RemoteControlWords.PanelGroupElementId(group.Id), group.Heading));

                if (buttons.Count > 0)
                {
                    rows.Add(new ActionSetting("external-control.c2." + group.Id, "")
                    {
                        Commands = buttons.Select(item =>
                        {
                            PanelItem captured = item;
                            bool canRunWhileWaiting = RemoteControlPanel.IsOutOfBandCancelVerb(captured.Verb.Name);
                            return new KitCommand("do." + RemoteControlWords.VerbId(captured.ActionKey), captured.Caption, _ =>
                            {
                                if (captured.Kind == PanelItemKind.FormTrigger)
                                {
                                    _openFormVerb = _openFormVerb == captured.Verb.Name ? "" : captured.Verb.Name;
                                    _formError = "";
                                    _showOptionalArgs = false;
                                    QueueRefresh();
                                }
                                else
                                {
                                    RemoteController.ControllerSnapshot? cur = _view.Controller;
                                    if (cur?.Chosen != null)
                                        SendVerb(cur.ChosenEntry, cur.ChosenDevice, cur.Chosen, captured.Verb, captured.Caption, captured.FixedArgs);
                                }
                                return Task.CompletedTask;
                            })
                            {
                                CanRun = _ => canRunWhileWaiting || !(_view.Controller?.WaitingGroups.ContainsKey(group.Id) ?? false),
                            };
                        }).ToArray(),
                    });
                }

                foreach (PanelItem slider in sliders)
                {
                    PanelItem captured = slider;
                    string draftKey = deviceId + "|" + captured.ActionKey;
                    string argName = captured.Verb.Args.FirstOrDefault(a => a.Kind == "int")?.Name
                        ?? (captured.Kind == PanelItemKind.VolumeSlider ? "level" : "percent");
                    rows.Add(new SliderSetting("do." + RemoteControlWords.VerbId(captured.ActionKey), captured.Caption)
                    {
                        Minimum = 0,
                        Maximum = 100,
                        TickEvery = 10,
                        Apply = ApplyMode.AtOnce,
                        Live = false,
                        ValueText = v => v.ToString(CultureInfo.InvariantCulture) + "%",
                        Read = () => _sliderDrafts.TryGetValue(draftKey, out int draft) ? draft : captured.SliderValue,
                        Write = v =>
                        {
                            _sliderDrafts[draftKey] = v;
                            RemoteController.ControllerSnapshot? cur = _view.Controller;
                            if (cur?.Chosen == null) return;
                            var args = new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                [argName] = v.ToString(CultureInfo.InvariantCulture),
                            };
                            SendVerb(cur.ChosenEntry, cur.ChosenDevice, cur.Chosen, captured.Verb, captured.Caption, args);
                        },
                    });
                }

                PanelItem? openTrigger = buttons.FirstOrDefault(b => b.Kind == PanelItemKind.FormTrigger && b.Verb.Name == _openFormVerb);
                if (openTrigger != null)
                {
                    RemoteTargetVerb formVerb = openTrigger.Verb;
                    List<RemoteTargetArg> visibleArgs = RemoteControlPanel.FormArgsOf(formVerb);
                    List<RemoteTargetArg> reqArgs = visibleArgs.Where(a => a.Required).ToList();
                    List<RemoteTargetArg> optArgs = visibleArgs.Where(a => !a.Required).ToList();
                    foreach (RemoteTargetArg arg in reqArgs)
                        rows.Add(ArgField(deviceId, formVerb.Name, arg));
                    if (optArgs.Count > 0)
                    {
                        rows.Add(new BoolSetting("more", T("More"))
                        {
                            Apply = ApplyMode.AtOnce,
                            Read = () => _showOptionalArgs,
                            Write = v => { _showOptionalArgs = v; QueueRefresh(); },
                        });
                        if (_showOptionalArgs)
                        {
                            foreach (RemoteTargetArg arg in optArgs)
                                rows.Add(ArgField(deviceId, formVerb.Name, arg));
                        }
                    }
                    if (_formError.Length > 0)
                        rows.Add(Note("form-error", _formError, Tone.Danger));
                    rows.Add(new ActionSetting("form-actions", "")
                    {
                        Commands = new[]
                        {
                            new KitCommand("send", T("Send"), _ =>
                            {
                                RemoteController.ControllerSnapshot? cur = _view.Controller;
                                if (cur?.Chosen != null)
                                    SendFormVerb(cur.ChosenEntry, cur.ChosenDevice, cur.Chosen, formVerb);
                                return Task.CompletedTask;
                            })
                            {
                                Glyph = AppGlyphs.Run,
                                Rank = CommandRank.Primary,
                                CanRun = _ => !(_view.Controller?.WaitingGroups.ContainsKey(group.Id) ?? false),
                            },
                            new KitCommand("cancel", T("Cancel"), _ =>
                            {
                                _openFormVerb = "";
                                _formError = "";
                                _showOptionalArgs = false;
                                QueueRefresh();
                                return Task.CompletedTask;
                            })
                            {
                                Glyph = AppGlyphs.Cancel,
                            },
                        },
                    });
                }

                if (group.ActiveListVerb != null && device.ListAnswers.TryGetValue(group.ActiveListVerb, out RemoteTargetAnswer? listAns))
                {
                    List<PanelListRow> listRows = RemoteControlPanel.ParseListRows(group.ActiveListVerb, listAns.Data, device.Verbs, T);
                    for (int i = 0; i < listRows.Count; i++)
                    {
                        PanelListRow listRow = listRows[i];
                        string ordinal = (i + 1).ToString(CultureInfo.InvariantCulture);
                        string listRowId = "list." + RemoteControlWords.PanelGroupElementId(group.Id) + "." + ordinal;
                        if (listRow.Actions.Count == 0)
                        {
                            rows.Add(Note(listRowId, listRow.Label));
                            continue;
                        }
                        rows.Add(new ActionSetting(listRowId, listRow.Label)
                        {
                            Commands = listRow.Actions.Select(act =>
                            {
                                PanelRowAction capturedAct = act;
                                return new KitCommand("do." + RemoteControlWords.VerbId(capturedAct.Verb.Name) + "." + ordinal, capturedAct.Caption, _ =>
                                {
                                    RemoteController.ControllerSnapshot? cur = _view.Controller;
                                    if (cur?.Chosen != null)
                                        SendVerb(cur.ChosenEntry, cur.ChosenDevice, cur.Chosen, capturedAct.Verb, capturedAct.Caption, capturedAct.Args);
                                    return Task.CompletedTask;
                                })
                                {
                                    CanRun = _ => !(_view.Controller?.WaitingGroups.ContainsKey(group.Id) ?? false),
                                };
                            }).ToArray(),
                        });
                    }
                }

                if (groupWaiting)
                    rows.Add(Note("waiting", T("Waiting for the answer..")));
                if (device.GroupAnswers.TryGetValue(group.Id, out RemoteTargetAnswer? grpAns))
                    rows.Add(Note("answer." + RemoteControlWords.VerbId(grpAns.Verb), RemoteControlPanel.FormatAnswer(grpAns, T)));
            }

            if (panel.Disallowed.Count > 0)
            {
                string countText = panel.Disallowed.Count.ToString(CultureInfo.InvariantCulture);
                rows.Add(new BoolSetting("not-allowed-there",
                    Localization.Format(T, "Not allowed on that device: {0}", countText))
                {
                    Apply = ApplyMode.AtOnce,
                    Read = () => _notAllowedOpen,
                    Write = v => { _notAllowedOpen = v; QueueRefresh(); },
                });
                if (_notAllowedOpen)
                {
                    rows.Add(new ActionSetting("not-allowed-commands", "")
                    {
                        Commands = panel.Disallowed.Select(d => new KitCommand("do." + RemoteControlWords.VerbId(d.Verb.Name), d.Caption, _ => Task.CompletedTask)
                        {
                            CanRun = _ => false,
                        }).ToArray(),
                    });
                }
            }

            return rows.ToArray();
        }

        /// <summary>One argument as a field: a check box for a flag, a list for an enum, a text box for the rest.</summary>
        private SettingBase ArgField(string deviceId, string verbName, RemoteTargetArg arg)
        {
            string key = deviceId + "|" + verbName + "|" + arg.Name;
            string id = RemoteControlWords.ArgumentElementId(verbName, arg.Name);
            string caption = RemoteControlWords.ArgCaption(arg.Name, T, arg.Title) + (arg.Required ? "*" : "");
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
            if (arg.Kind == "array")
                return new TextSetting(id, caption)
                {
                    Apply = ApplyMode.AtOnce,
                    Lines = 4,
                    Description = T("2 to 4 choices, one per line or separated by commas."),
                    Read = () => _argValues.TryGetValue(key, out string? was) ? was : "",
                    Write = value => _argValues[key] = value ?? "",
                };
            return new TextSetting(id, caption)
            {
                Apply = ApplyMode.AtOnce,
                LtrValue = true,
                Read = () => _argValues.TryGetValue(key, out string? was) ? was : "",
                Write = value => _argValues[key] = value ?? "",
            };
        }

        private void SendFormVerb(string entryId, string deviceId, RemoteController.RemoteTargetDevice device, RemoteTargetVerb verb)
        {
            var raw = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (RemoteTargetArg arg in RemoteControlPanel.FormArgsOf(verb))
            {
                string key = deviceId + "|" + verb.Name + "|" + arg.Name;
                if (_argValues.TryGetValue(key, out string? value) && value.Length > 0) raw[arg.Name] = value;
                else if (arg.Kind == "enum" && arg.Values.Count > 0) raw[arg.Name] = arg.Values[0];
            }
            if (!RemoteControlPanel.PrepareFormArgs(verb, raw, T, out Dictionary<string, string> prepared, out string? error))
            {
                _formError = error ?? "";
                QueueRefresh();
                return;
            }
            string actionCaption = RemoteControlWords.ControllerVerbLine(verb, T);
            if (!SendVerb(entryId, deviceId, device, verb, actionCaption, prepared)) return;
            _openFormVerb = "";
            _formError = "";
            _showOptionalArgs = false;
            QueueRefresh();
        }

        private bool SendVerb(string entryId, string deviceId, RemoteController.RemoteTargetDevice device,
            RemoteTargetVerb verb, string actionCaption, Dictionary<string, string>? args)
        {
            if (RemoteControlWords.RequiresControllerConfirmation(verb))
            {
                PanelConfirmation confirm = RemoteControlPanel.BuildConfirmation(verb, actionCaption, device.Name, T);
                if (!ConfirmDialogSpec.ShowRemoteSend(Handle, _language, confirm.Title, confirm.Body, confirm.IsDangerous))
                    return false;
            }
            return SendToTarget?.Invoke(entryId, deviceId, verb.Name, args ?? new Dictionary<string, string>(StringComparer.Ordinal)) ?? false;
        }

        private void AutoPickIfNeeded()
        {
            if (_autoPicked || _activeView != "control" || _view.Controller?.Chosen != null || _view.Targets.Count == 0)
                return;
            RemoteTargetRowView? pick = null;
            if (!string.IsNullOrEmpty(_config.ExternalControlTarget))
            {
                pick = _view.Targets.FirstOrDefault(r =>
                    r.Device.Online && string.Equals(r.EntryId + "|" + r.Device.DeviceId, _config.ExternalControlTarget, StringComparison.Ordinal));
            }
            pick ??= _view.Targets.FirstOrDefault(r => r.Device.Online);
            if (pick == null) return;
            _autoPicked = true;
            PickTarget?.Invoke(pick.EntryId, pick.Device.DeviceId);
        }

        // ---- C3 Sent commands ----

        /// <summary>C3: the controller's own record of what it sent, newest first, without CyrFlip-specific captions (WINDOW.md 0.20).</summary>
        private SettingBase[] SentRows()
        {
            List<string> lines = _view.Controller == null
                ? new List<string>()
                : _view.Controller.Sent.Select(l => RemoteControlWords.DisplaySent(l, T)).ToList();
            return new SettingBase[]
            {
                new InfoSetting(lines.Count == 0 ? "c3-empty" : "sent-commands", "")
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

        private RemoteCommandsDeviceView? FindDevice(string entryId, string deviceId)
        {
            foreach (RemoteCommandsEntryView entry in _view.Entries)
            {
                if (!string.Equals(entry.EntryId, entryId, StringComparison.Ordinal)) continue;
                foreach (RemoteCommandsDeviceView device in entry.Devices)
                    if (string.Equals(device.DeviceId, deviceId, StringComparison.Ordinal)) return device;
            }
            return null;
        }

        private RemoteConsentPending? FindPending(int pendingId)
        {
            foreach (RemoteConsentPending pending in _view.Pending)
                if (pending.Id == pendingId) return pending;
            return null;
        }

        private RemoteNewDevicePending? FindOffer(string deviceId)
        {
            foreach (RemoteNewDevicePending offer in _view.PendingNewDevices)
                if (string.Equals(offer.DeviceId, deviceId, StringComparison.Ordinal)) return offer;
            return null;
        }

        private void Later(Action action)
        {
            if (_tool == null) { action(); return; }
            _ = _tool.Window.Dispatcher.BeginInvoke(action, DispatcherPriority.Background);
        }

        private string Summary(string verb) => RemoteControlWords.HasSummary(verb) ? T(RemoteControlWords.VerbSummary(verb)) : verb;

        private string PromptTitle(RemoteConsentPending pending)
            => Localization.Format(T, "{0} asks {1}", RemoteControlWords.CleanName(pending.DeviceName), "CyrFlip");

        private string PromptBody(RemoteConsentPending pending)
            => Summary(pending.Verb) + (pending.Arguments.Length > 0 ? " (" + pending.Arguments + ")" : "");

        private string Countdown(RemoteConsentPending pending)
            => Localization.Format(T, "Answer within {0} s. Without an answer the command is not run.",
                Math.Max(0, (int)Math.Ceiling((pending.DeadlineUtc - DateTime.UtcNow).TotalSeconds)).ToString(CultureInfo.InvariantCulture));

        private string Presence(bool online, long lastSeenUtcTicks)
            => RemoteControlWords.Presence(online, lastSeenUtcTicks, commandCapable: true, T);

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
            if (_placed || _tool == null) return;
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
            if (!_placed || _tool == null || _tool.WindowState != System.Windows.WindowState.Normal || b.Width <= 0 || b.Height <= 0) return;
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
