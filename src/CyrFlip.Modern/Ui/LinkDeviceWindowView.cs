#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using CyrFlip.Modern.Host;
using Microsoft.Win32;
using Sza.UiKit.Model;

namespace CyrFlip.Modern.Ui
{
    /// <summary>
    /// Declarative <c>Sza.UiKit</c> presentation for <see cref="LinkDeviceWindow"/> (<c>link-screen</c>,
    /// <c>WINDOW.md</c> 0.29 section 4a, CYRFLP-0604). Picks inviter or joiner flow automatically without ever
    /// asking which access mode to use.
    /// </summary>
    internal sealed class LinkDeviceWindowView : IDisposable
    {
        private readonly CircleLinkStateMachine _state;
        private readonly CompanionToolWindow? _tool;
        private string _language;

        internal LinkDeviceWindowView(string uiLanguage, CircleLinkStateMachine state)
            : this(uiLanguage, state, headless: false)
        {
        }

        internal static LinkDeviceWindowView CreateHeadlessForTest(string uiLanguage, CircleLinkStateMachine state)
            => new LinkDeviceWindowView(uiLanguage, state, headless: true);

        private LinkDeviceWindowView(string uiLanguage, CircleLinkStateMachine state, bool headless)
        {
            _state = state ?? throw new ArgumentNullException(nameof(state));
            _language = string.IsNullOrWhiteSpace(uiLanguage) ? Localization.DefaultLanguage() : uiLanguage;
            if (headless) return;

            _tool = new CompanionToolWindow(_language, new ToolWindowOptions
            {
                Id = "link-screen",
                HelpSurface = "link-device-window",
                PlacementKey = "link-device-window",
                RegistryTypeName = nameof(LinkDeviceWindow),
                Title = () => T("Link a device"),
                PageFactory = CreatePageNode,
                InitialWidth = 520,
                InitialHeight = 520,
                MinimumWidth = 440,
                MinimumHeight = 380,
                ShowInTaskbar = true,
                ShowActivated = true,
                CenterOnScreen = true,
                EscapeCloses = true,
            });
            _tool.Closed += (_, _) =>
            {
                _state.ClearSecrets();
                Closed?.Invoke(this, EventArgs.Empty);
            };
        }

        internal event EventHandler? Closed;

        internal Action? ConfirmJoinFile { get; set; }
        internal Action<bool>? AnswerIncomingSas { get; set; }
        internal Action? OpenExchangeSettings { get; set; }
        internal Func<long>? UtcUnixClock { get; set; }

        internal IntPtr Handle => _tool?.Handle ?? IntPtr.Zero;
        internal bool IsDisposed => _tool?.IsDisposed ?? false;
        internal bool Visible => _tool?.Visible ?? false;

        internal WindowState WindowState
        {
            get => _tool?.WindowState ?? WindowState.Normal;
            set { if (_tool != null) _tool.WindowState = value; }
        }

        internal void Show() => _tool?.Show();

        internal void Close() => _tool?.Close();

        internal void RefreshView()
        {
            if (!IsDisposed) _tool?.Refresh();
        }

        internal void ApplyLanguage(string uiLanguage)
        {
            if (string.IsNullOrWhiteSpace(uiLanguage) || IsDisposed) return;
            _language = uiLanguage;
            _tool?.ApplyLanguage(uiLanguage);
        }

        public void Dispose()
        {
            _state.ClearSecrets();
            _tool?.Dispose();
        }

        private PageNode CreatePageNode()
            => new PageNode("link-screen", T("Link a device"), AppGlyphs.ExchangeServer)
            {
                HelpId = "link-device-window",
                Content = BuildPage,
            };

        internal SettingsPage BuildPage()
            => new SettingsPage
            {
                Groups = new[]
                {
                    new SettingGroup("link-screen/main", "")
                    {
                        ShowRowCount = false,
                        Collapsible = false,
                        InitiallyOpen = true,
                        Flow = GroupFlow.OneColumn,
                        DynamicRows = MainRows,
                    },
                },
            };

        private SettingBase[] MainRows()
        {
            var rows = new List<SettingBase>
            {
                new InfoSetting("link-opt-in-note", "")
                {
                    Value = () => T("Your linked devices will be able to open the files on this one and control it."),
                    Tone = () => Tone.Neutral,
                },
            };

            if (_state.ServerNeedsUpdate)
            {
                rows.Add(new InfoSetting(RemoteControlMyDevices.ServerUpdateId, "")
                {
                    Value = () => T("This server needs an update for personal mode. The program keeps working as before."),
                    Tone = () => Tone.Warning,
                });
            }

            if (_state.Role == CircleLinkRole.Inviter && _state.QrMatrix != null && !_state.Completed)
            {
                rows.Add(new InfoSetting("link-qr", "")
                {
                    Value = () => T("Scan this QR code on the new device."),
                    Tone = () => Tone.Neutral,
                });
                rows.Add(new CustomSetting("link-qr-image", "")
                {
                    Create = () => QrCodeWpfRenderer.CreateQrImageControl(() => _state.QrMatrix),
                });
            }

            if (_state.PendingFileLink != null && !_state.Completed)
            {
                rows.Add(new InfoSetting("link-destination", "")
                {
                    Value = () => _state.PendingDestination,
                    Tone = () => Tone.Info,
                    LtrValue = true,
                    Monospace = true,
                });
            }

            if (_state.IncomingSas != null && !_state.Completed)
            {
                CircleIncomingSasPrompt sas = _state.IncomingSas;
                rows.Add(new InfoSetting("link-sas-prompt", "")
                {
                    Value = () => Localization.Format(T, "Add {0} to your devices?", sas.DeviceName),
                    Tone = () => Tone.Info,
                });
                rows.Add(new InfoSetting("link-sas-code", "")
                {
                    Value = () => Localization.Format(T, "Check that both devices show the same 6-digit code: {0}", sas.SasCode),
                    Tone = () => Tone.Info,
                    Monospace = true,
                });
                rows.Add(new ActionSetting("link-screen.sas-actions", "")
                {
                    Commands = new[]
                    {
                        Command("allow", T("Allow"), AppGlyphs.Confirm, () => AnswerIncomingSas?.Invoke(true), CommandRank.Primary, () => !_state.Busy),
                        Command("decline", T("Decline"), AppGlyphs.Cancel, () => AnswerIncomingSas?.Invoke(false), CommandRank.Normal, () => !_state.Busy),
                    },
                });
            }
            else if (_state.OutgoingSasCode.Length > 0 && !_state.Completed)
            {
                string code = _state.OutgoingSasCode;
                rows.Add(new InfoSetting("link-sas-code", "")
                {
                    Value = () => Localization.Format(T, "Check that both devices show the same 6-digit code: {0}", code),
                    Tone = () => Tone.Info,
                    Monospace = true,
                });
            }

            var actions = new List<KitCommand>();
            if (_state.Role == CircleLinkRole.Inviter && !_state.Completed)
            {
                actions.Add(Command("link-file-save", T("Save link file"), AppGlyphs.Export, SaveLinkFile,
                    CommandRank.Normal, () => _state.CanSaveLinkFile));
            }
            if (!_state.Completed)
            {
                actions.Add(Command("link-file-open", T("Open link file"), AppGlyphs.ChooseFile, OpenLinkFile,
                    _state.Role == CircleLinkRole.Joiner && _state.PendingFileLink == null ? CommandRank.Primary : CommandRank.Normal,
                    () => !_state.Busy));
            }
            if (_state.PendingFileLink != null && !_state.Completed)
            {
                actions.Add(Command("link-confirm", T("Link this device"), AppGlyphs.Confirm, () => ConfirmJoinFile?.Invoke(),
                    CommandRank.Primary, () => _state.CanConfirmJoinFile));
            }
            if (!_state.HasSignInAccount && _state.PendingFileLink == null && !_state.Completed)
            {
                actions.Add(Command("open-exchange", T("Open exchange settings"), AppGlyphs.Settings, () => OpenExchangeSettings?.Invoke()));
            }
            if (actions.Count > 0)
            {
                rows.Add(new ActionSetting("link-screen.actions", "")
                {
                    Commands = actions.ToArray(),
                });
            }

            if (_state.Busy)
            {
                rows.Add(new InfoSetting("link-status", "")
                {
                    Value = () => T("Waiting for the answer.."),
                    Tone = () => Tone.Neutral,
                });
            }
            else if (_state.ErrorCode.Length > 0)
            {
                string code = _state.ErrorCode;
                rows.Add(new InfoSetting("link-status", "")
                {
                    Value = () => ExchangeMessages.Describe(code, ExchangeContext.Send, T).What,
                    Tone = () => Tone.Warning,
                });
            }

            rows.Add(new ActionSetting("link-screen.close", "")
            {
                Commands = new[]
                {
                    Command("close", T("Close"), AppGlyphs.Close, Close),
                },
            });

            return rows.ToArray();
        }

        private void SaveLinkFile()
        {
            if (!_state.CanSaveLinkFile) return;
            var dlg = new SaveFileDialog
            {
                Title = T("Save link file"),
                Filter = "Link file (*.fmslink)|*.fmslink",
                DefaultExt = "fmslink",
                FileName = "cyrflip-link.fmslink",
                OverwritePrompt = true,
            };
            if (dlg.ShowDialog(_tool?.Window) != true || string.IsNullOrWhiteSpace(dlg.FileName)) return;
            _state.TrySaveLinkFile(dlg.FileName, out _);
            RefreshView();
        }

        private void OpenLinkFile()
        {
            if (_state.Busy) return;
            var dlg = new OpenFileDialog
            {
                Title = T("Open link file"),
                Filter = "Link file (*.fmslink)|*.fmslink",
                CheckFileExists = true,
                Multiselect = false,
            };
            if (dlg.ShowDialog(_tool?.Window) != true || string.IsNullOrWhiteSpace(dlg.FileName)) return;
            long now = UtcUnixClock?.Invoke() ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            _state.TryOpenLinkFile(dlg.FileName, now, out _);
            RefreshView();
        }

        private static KitCommand Command(string id, string caption, string glyph, Action run,
            CommandRank rank = CommandRank.Normal, Func<bool>? canRun = null)
            => new KitCommand(id, caption, _ =>
            {
                run();
                return Task.CompletedTask;
            })
            {
                Glyph = glyph,
                Rank = rank,
                CanRun = canRun == null ? null : _ => canRun(),
            };

        private string T(string en) => Localization.Translate(_language, en);
    }
}
#endif
