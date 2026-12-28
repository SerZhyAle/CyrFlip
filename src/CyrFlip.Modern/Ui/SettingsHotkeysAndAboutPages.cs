#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Sza.UiKit.About;
using Sza.UiKit.Model;

namespace CyrFlip.Modern.Ui
{
    /// <summary>
    /// The Hotkeys overview ("Горячие клавиши") and About settings pages on the kit shell (Stage D2b slice 5,
    /// CYRFLP-0173), ported from <c>SettingsForm.HotkeysOverview.cs</c> and <c>SettingsForm.cs</c>.
    /// </summary>
    internal static class SettingsHotkeysAndAboutPages
    {
        private static bool _registered;

        internal static void EnsureRegistered()
        {
            if (_registered) return;
            _registered = true;
            SettingsShell.Register(SettingsPageKey.Hotkeys, s => new HotkeysPage(s).Build());
            SettingsShell.Register(SettingsPageKey.About, s => new AboutPage(s).Build());
        }
    }

    /// <summary>"Hotkeys": master switches, reset-all action, and the six live chord groups.</summary>
    internal sealed class HotkeysPage
    {
        private readonly SettingsShellSession _s;
        private readonly ValueRows _rows = new ValueRows();
        private ChordResetResult? _lastResult;

        internal HotkeysPage(SettingsShellSession session) => _s = session;

        private string T(string english) => _s.T(english);

        private static IntPtr Owner(CommandContext ctx) => ctx.Session?.OwnerHandle ?? IntPtr.Zero;

        private LauncherScenarioStore? Store()
            => _s.LauncherStore ?? _s.Query<LauncherScenarioStore>(SettingsAreas.LauncherStore);

        private IReadOnlyList<LauncherScenario> Scenarios()
            => Store()?.All ?? _s.LauncherScenarios().ToList();

        private static async Task RunAndRefresh(CommandContext ctx, Action action)
        {
            action();
            await SettingsToolPages.Refresh(ctx.Session);
        }

        internal SettingsPage Build()
        {
            var master = new BoolSetting("setting.hotkeys-master", T("Listen for global hotkeys"))
            {
                Description = T("Master switch for all hotkeys. When off, CyrFlip intercepts none of the chords - keys reach the app as usual."),
                Apply = ApplyMode.AtOnce,
                Read = () => _s.Config.EnableHotkeys,
                Write = value => _s.Request(SettingsAreas.HotkeysEnabled, value),
            };

            var deferRdp = new BoolSetting("setting.defer-rdp", T("Yield hotkeys to Remote Desktop"))
            {
                Description = T("When a remote-desktop client window (mstsc/msrdc) is focused, CyrFlip does not intercept the hotkeys - the key travels to the remote session where that machine's CyrFlip handles it. Enable this if the app runs on both ends of the RDP connection."),
                Apply = ApplyMode.AtOnce,
                Read = () => _s.Config.DeferToRemoteDesktop,
                Write = value => _s.Request(SettingsAreas.DeferRdp, value),
            };

            var stateNote = new InfoSetting("hotkeys.state-note", "")
            {
                Tone = () => Tone.Warning,
                VisibleWhen = () => !_s.Config.EnableHotkeys || _s.Config.DeferToRemoteDesktop,
                Value = () => !_s.Config.EnableHotkeys
                    ? T("Hotkeys are off: no CyrFlip hotkey works right now.")
                    : _s.Config.DeferToRemoteDesktop
                        ? T("While a remote desktop client (mstsc/msrdc) has the focus, hotkeys go to the remote session.")
                        : "",
            };

            var resetAll = SettingsCorePages.Button(_s, "group.overview", "Reset all...", AppGlyphs.Reset,
                "Puts the hotkeys and their switches back to what CyrFlip ships with. Modules, table rows and scenarios are not deleted or switched off.",
                ctx => RunAndRefresh(ctx, () => ResetAllChords(Owner(ctx))));

            var resetStatus = new InfoSetting("hotkeys.reset-status", "")
            {
                VisibleWhen = () => _lastResult != null,
                Value = () => _lastResult == null ? "" : ResetResultText(_lastResult),
            };

            var leadNote = SettingsCorePages.Note(_s, "hotkeys.lead-note",
                "A hotkey can be changed or reset here; the feature's own settings stay on its page.");

            var groups = new List<SettingGroup>
            {
                _s.Group("hotkeys/switches", "Main switches", master, deferRdp, stateNote, resetAll, resetStatus, leadNote),
            };

            foreach (ChordGroup group in Enum.GetValues(typeof(ChordGroup)))
            {
                ChordGroup current = group;
                groups.Add(new SettingGroup(ChordGroups.Id(current), T(ChordGroups.Caption(current)))
                {
                    Collapsible = true,
                    InitiallyOpen = current != ChordGroup.Windows,
                    DynamicRows = () => GroupRows(current),
                });
            }

            return new SettingsPage
            {
                Commands = _s.PageGuideCommands(SettingsPageKey.Hotkeys),
                Groups = groups.ToArray(),
            };
        }

        private SettingBase[] GroupRows(ChordGroup group)
        {
            List<ChordOverviewRow> rows = ChordOverviewModel.Build(
                _s.Config,
                Scenarios(),
                LanguageHotkeys.ReadAll(),
                LanguageHotkeys.ToggleCode(),
                _s.Config.UiLanguage,
                _s.LayoutName);

            var result = new List<SettingBase>();
            if (group == ChordGroup.Windows)
            {
                result.Add(SettingsCorePages.Note(_s, "hotkeys.windows-note",
                    "Windows handles these hotkeys, not CyrFlip: they are only shown here so you can see what is taken."));
                result.Add(new LinkSetting("hotkeys.windows-link", T("Open “Windows languages”"))
                {
                    TargetPage = SettingsPageKey.WindowsLanguages.ToString(),
                });
            }

            int index = 0;
            foreach (ChordOverviewRow row in rows)
            {
                if (row.Group != group) continue;
                ChordOverviewRow item = row;
                string stateText = item.StateText(T);

                if (item.ReadOnly)
                {
                    result.Add(_rows.Row("hotkey.ro." + group + "." + index, ChordRow(item, stateText)));
                }
                else if (item.IsMouse)
                {
                    var options = MouseChord.Choices.Select(token =>
                    {
                        string chosen = token;
                        bool selected = string.Equals(token, item.StoredChord, StringComparison.Ordinal);
                        return new ValueRowOption(MouseChord.Parse(token).Display(T), selected,
                            ctx => RunAndRefresh(ctx, () => _s.Commit(SettingsAreas.TextMenu, c => c.ContextMenuChord = chosen)));
                    }).ToArray();
                    var commands = new List<KitCommand>
                    {
                        new KitCommand("edit", T("Edit..."), _ => Task.CompletedTask)
                        {
                            Glyph = AppGlyphs.Edit,
                        },
                        new KitCommand("reset", T("Set default"), ctx => RunAndRefresh(ctx, () => OverviewResetMouse(Owner(ctx))))
                        {
                            Glyph = AppGlyphs.Reset,
                            CanRun = _ => !string.Equals(MouseChord.Parse(_s.Config.ContextMenuChord).Token, ChordDefaults.MouseChordToken, StringComparison.Ordinal),
                        },
                    };
                    result.Add(_rows.Row("hotkey.mouse", ChordRow(item, stateText, commands, options)));
                }
                else
                {
                    var commands = new List<KitCommand>
                    {
                        new KitCommand("edit", T("Edit..."), ctx => RunAndRefresh(ctx, () => OverviewChange(Owner(ctx), item)))
                        {
                            Glyph = AppGlyphs.Edit,
                        },
                        new KitCommand("reset", T(item.ResetRestoresDefault ? "Set default" : "Clear"),
                            ctx => RunAndRefresh(ctx, () => OverviewReset(Owner(ctx), item)))
                        {
                            Glyph = item.ResetRestoresDefault ? AppGlyphs.Reset : AppGlyphs.ClearInput,
                            CanRun = _ => item.CanReset,
                            Shortcut = item.CanClear ? "Delete" : "",
                        },
                    };

                    result.Add(_rows.Row("hotkey." + group + "." + index, ChordRow(item, stateText, commands)));
                }
                index++;
            }

            if (index == 0 && group != ChordGroup.Windows)
                result.Add(SettingsCorePages.Note(_s, "hotkeys.empty." + group, "There are no hotkeys here yet."));

            return result.ToArray();
        }

        private ValueRowState ChordRow(ChordOverviewRow row, string stateText,
            IReadOnlyList<KitCommand>? commands = null, IReadOnlyList<ValueRowOption>? options = null)
        {
            // The box already says "off" and the value "not assigned": the line under the row does not repeat them.
            bool saidByRow = row.ClashWith == null
                && (row.State == ChordBindingState.NoChord || (row.State == ChordBindingState.OffByRow && row.HasSwitch));
            bool opensModule = (row.State == ChordBindingState.OffByModule || row.State == ChordBindingState.Incomplete)
                && row.ModulePage.HasValue;
            KitCommand? detailLink = null;
            if (opensModule)
            {
                string targetPage = row.ModulePage!.Value.ToString();
                string linkCaption = T(row.State == ChordBindingState.OffByModule ? "turn on.." : "open..");
                detailLink = new KitCommand("open-module", linkCaption, ctx =>
                {
                    ctx.Session?.Navigate(targetPage, null!);
                    return Task.CompletedTask;
                });
            }
            return new ValueRowState(row.Caption, row.ChordText.Length > 0 ? row.ChordText : T("Not assigned"), ChordTone(row))
            {
                LtrValue = row.ChordText.Length > 0,
                Dimmed = row.State != ChordBindingState.Active,
                Detail = saidByRow ? "" : stateText,
                DetailLink = detailLink,
                On = row.HasSwitch ? row.SwitchOn : (bool?)null,
                Toggle = ctx => RunAndRefresh(ctx, () => OverviewSwitch(row, !row.SwitchOn)),
                Commands = commands ?? Array.Empty<KitCommand>(),
                Options = options,
            };
        }

        /// <summary>A chord that works has the value ink; one that is off or not set is muted; a clash is a warning.</summary>
        private static Tone ChordTone(ChordOverviewRow row)
            => row.ClashWith != null || row.State == ChordBindingState.Unparsable ? Tone.Warning
                : row.State == ChordBindingState.Active ? Tone.Info
                : Tone.Neutral;

        private bool ChordIsFree(Hotkey chord, ChordKind kind, string id, bool askAboutWindows = true)
            => ChordGuard.IsFree(null, ChordRegistry.Build(_s.Config, Scenarios(), LanguageHotkeys.ReadAll()),
                chord, kind, id, _s.Config.UiLanguage, _s.LayoutName, askAboutWindows);

        private void OverviewChange(IntPtr owner, ChordOverviewRow row)
        {
            switch (row.Kind)
            {
                case ChordKind.Case: _s.Request(SettingsAreas.CaseHotkeyEdit, null); break;
                case ChordKind.History: _s.Request(SettingsAreas.HistoryHotkeyEdit, null); break;
                case ChordKind.QuickNotes: _s.Request(SettingsAreas.QuickNotesHotkeyEdit, null); break;
                case ChordKind.Screenshot: _s.Request(SettingsAreas.ScreenshotHotkeyEdit, null); break;
                case ChordKind.ScreenshotFull: _s.Request(SettingsAreas.ScreenshotFullHotkeyEdit, null); break;
                case ChordKind.ScreenshotAnnotateArea: _s.Request(SettingsAreas.ScreenshotAnnotateAreaHotkeyEdit, null); break;
                case ChordKind.ScreenshotFullAnnotate: _s.Request(SettingsAreas.ScreenshotFullAnnotateHotkeyEdit, null); break;
                case ChordKind.ScreenshotFolder: _s.Request(SettingsAreas.ScreenshotFolderHotkeyEdit, null); break;
                case ChordKind.TextMenu: _s.Request(SettingsAreas.TextMenuHotkeyEdit, null); break;
                case ChordKind.Symbols: _s.Request(SettingsAreas.SymbolsHotkeyEdit, null); break;
                case ChordKind.TrafficLight: _s.Request(SettingsAreas.TrafficLightHotkeyEdit, null); break;
                case ChordKind.ExchangeSend: _s.Request(SettingsAreas.ExchangeSendHotkeyEdit, null); break;
                case ChordKind.ExchangeGet: _s.Request(SettingsAreas.ExchangeGetHotkeyEdit, null); break;
                case ChordKind.Scheduled: _s.Request(SettingsAreas.ScheduledHotkeyEdit, null); break;
                case ChordKind.Conversion:
                case ChordKind.Translation:
                case ChordKind.Launcher:
                    ChangeRowChord(owner, row);
                    break;
            }
        }

        private void ChangeRowChord(IntPtr owner, ChordOverviewRow row)
        {
            string start = Hotkey.TryParse(row.StoredChord, out Hotkey current) ? current.Display : row.StoredChord;
            string? captured = HotkeyDialogSpec.Show(owner, start, Localization.Format(T, "Hotkey: {0}", row.Caption), _s.Config.UiLanguage);
            if (captured == null) return;
            if (!Hotkey.TryParse(captured, out Hotkey next) || !ChordIsFree(next, row.Kind!.Value, row.Id)) return;

            switch (row.Kind)
            {
                case ChordKind.Conversion when row.Source is LayoutConversionProfile conversion:
                    _s.Commit(SettingsAreas.Conversions, _ => conversion.Hotkey = next.Display);
                    break;
                case ChordKind.Translation when row.Source is TranslationProfile translation:
                    _s.Commit(SettingsAreas.Translate, _ => translation.Hotkey = next.Display);
                    break;
                case ChordKind.Launcher when row.Source is LauncherScenario scenario:
                    LauncherScenarioStore? store = Store();
                    if (store == null) return;
                    LauncherScenario edited = scenario.Clone();
                    edited.Hotkey = next.Display;
                    Exception? failure = store.Update(edited);
                    if (failure != null)
                    {
                        SettingsCorePages.Fail(_s, owner, FailureCause.Describe(failure, _s.Config.UiLanguage), false);
                        return;
                    }
                    _s.Request(SettingsAreas.LauncherScenarios, null);
                    break;
            }
        }

        private void OverviewSwitch(ChordOverviewRow row, bool on)
        {
            switch (row.Kind)
            {
                case ChordKind.Case: _s.Request(SettingsAreas.CaseEnabled, on); break;
                case ChordKind.History: _s.Request(SettingsAreas.HistoryHotkeyEnabled, on); break;
                case ChordKind.QuickNotes: _s.Commit(SettingsAreas.QuickNotes, c => c.EnableQuickNotesHotkey = on); break;
                case ChordKind.Symbols: _s.Commit(SettingsAreas.Symbols, c => c.EnableSymbolsHotkey = on); break;
                case ChordKind.TrafficLight: _s.Commit(SettingsAreas.TrafficLight, c => c.EnableTrafficLightHotkey = on); break;
                case ChordKind.ExchangeSend: _s.Commit(SettingsAreas.ExchangeClipboard, c => c.EnableExchangeClipboardSendHotkey = on); break;
                case ChordKind.ExchangeGet: _s.Commit(SettingsAreas.ExchangeClipboard, c => c.EnableExchangeClipboardGetHotkey = on); break;
                case ChordKind.Scheduled: _s.Commit(SettingsAreas.Scheduled, c => c.EnableScheduledManagerHotkey = on); break;
                case ChordKind.Screenshot: _s.Commit(SettingsAreas.Graphics, c => c.EnableScreenshotHotkey = on); break;
                case ChordKind.ScreenshotFull: _s.Commit(SettingsAreas.Graphics, c => c.EnableScreenshotFullHotkey = on); break;
                case ChordKind.ScreenshotAnnotateArea: _s.Commit(SettingsAreas.Graphics, c => c.EnableScreenshotAnnotateAreaHotkey = on); break;
                case ChordKind.ScreenshotFullAnnotate: _s.Commit(SettingsAreas.Graphics, c => c.EnableScreenshotFullAnnotateHotkey = on); break;
                case ChordKind.ScreenshotFolder: _s.Commit(SettingsAreas.Graphics, c => c.EnableScreenshotFolderHotkey = on); break;
                case ChordKind.TextMenu: _s.Commit(SettingsAreas.TextMenu, c => c.EnableTextMenuHotkey = on); break;
                case ChordKind.Conversion when row.Source is LayoutConversionProfile conversion:
                    if (on && Hotkey.TryParse(conversion.Hotkey, out Hotkey conversionChord)
                        && !ChordIsFree(conversionChord, ChordKind.Conversion, conversion.Id, askAboutWindows: false))
                        break;
                    _s.Commit(SettingsAreas.Conversions, _ => conversion.Enabled = on);
                    break;
                case ChordKind.Translation when row.Source is TranslationProfile translation:
                    if (on && Hotkey.TryParse(translation.Hotkey, out Hotkey translationChord)
                        && !ChordIsFree(translationChord, ChordKind.Translation, translation.Id, askAboutWindows: false))
                        break;
                    _s.Commit(SettingsAreas.Translate, _ => translation.Enabled = on);
                    break;
            }
        }

        private void OverviewResetMouse(IntPtr owner)
        {
            List<ChordOverviewRow> rows = ChordOverviewModel.Build(
                _s.Config,
                Scenarios(),
                LanguageHotkeys.ReadAll(),
                LanguageHotkeys.ToggleCode(),
                _s.Config.UiLanguage,
                _s.LayoutName);
            ChordOverviewRow? mouse = rows.Find(r => r.IsMouse);
            if (mouse != null) OverviewReset(owner, mouse);
        }

        private void OverviewReset(IntPtr owner, ChordOverviewRow row)
        {
            IReadOnlyList<LauncherScenario> scenarios = Scenarios();
            ChordResetPlan plan = ChordResetPlan.ForRow(_s.Config, row, scenarios, LanguageHotkeys.ReadAll(),
                _s.Config.UiLanguage, _s.LayoutName);
            if (plan.Steps.Count == 0)
            {
                foreach (ChordResetSkip skip in plan.Skipped) SettingsCorePages.Warn(_s, owner, SkipText(skip));
                return;
            }
            if (plan.WindowsHolds.Count > 0 && !SettingsCorePages.Ask(_s, owner,
                string.Join("\n", plan.WindowsHolds.Select(WindowsHoldText)), danger: true, icon: 32))
                return;
            ApplyResetPlan(owner, plan, showResult: false);
        }

        private void ResetAllChords(IntPtr owner)
        {
            IReadOnlyList<LauncherScenario> scenarios = Scenarios();
            List<ChordOverviewRow> rows = ChordOverviewModel.Build(_s.Config, scenarios, LanguageHotkeys.ReadAll(),
                LanguageHotkeys.ToggleCode(), _s.Config.UiLanguage, _s.LayoutName);
            ChordResetPlan plan = ChordResetPlan.ForAll(_s.Config, rows, scenarios, LanguageHotkeys.ReadAll(),
                _s.Config.UiLanguage, _s.LayoutName);

            if (plan.IsEmpty)
            {
                string none = plan.Skipped.Count == 0
                    ? T("Hotkeys are already as they were when installed.")
                    : string.Join("\n", plan.Skipped.Select(SkipText));
                ConfirmDialogSpec.Show(owner, _s.Config.UiLanguage, none, 0, 64, false);
                return;
            }
            if (!SettingsCorePages.Ask(_s, owner, ResetPlanText(plan), danger: plan.ChangesChords, icon: 48))
                return;
            ApplyResetPlan(owner, plan, showResult: true);
        }

        private void ApplyResetPlan(IntPtr owner, ChordResetPlan plan, bool showResult)
        {
            LauncherScenarioStore? store = Store();
            ChordResetResult result = plan.Apply(_s.Config, Scenarios(), LanguageHotkeys.ReadAll(),
                _s.Config.UiLanguage, _s.LayoutName, scenario =>
                {
                    if (store == null) return;
                    Exception? failure = store.Update(scenario);
                    if (failure != null) throw failure;
                });
            _lastResult = showResult ? result : null;
            if (result.Applied.Count > 0 || result.MasterRestored)
            {
                _s.Request(SettingsAreas.ChordsEdited, null);
                if (result.ScenariosChanged) _s.Request(SettingsAreas.LauncherScenarios, null);
            }
            if (!showResult)
            {
                foreach (ChordResetSkip skip in result.Skipped) SettingsCorePages.Warn(_s, owner, SkipText(skip));
            }
        }

        private string ResetPlanText(ChordResetPlan plan)
        {
            var lines = new List<string> { T("Put the hotkeys back to what CyrFlip ships with?") };
            lines.Add(Localization.Format(T, "Will change: {0}. Already as installed: {1}.",
                plan.Steps.Count, plan.AlreadyDefault));
            if (plan.Steps.Any(step => step.Clears))
                lines.Add(T("Table rows and scenarios are not deleted; those that shipped without a hotkey will have theirs cleared."));
            if (plan.RestoreMaster)
                lines.Add(T("The master hotkey switch will be turned on."));
            if (plan.Skipped.Count > 0)
            {
                lines.Add(T("Will not be changed:"));
                lines.AddRange(plan.Skipped.Select(SkipText));
            }
            lines.AddRange(plan.WindowsHolds.Select(WindowsHoldText));
            return string.Join("\n", lines);
        }

        private string SkipText(ChordResetSkip skip)
        {
            switch (skip.Reason)
            {
                case ChordSkipReason.SaveFailed:
                    return skip.Caption + ": " + skip.HeldBy;
                case ChordSkipReason.Taken:
                    return Localization.Format(T, "“{0}”: the hotkey {1} is taken by “{2}”.", skip.Caption, skip.Chord, skip.HeldBy ?? "");
                case ChordSkipReason.Changed:
                    return Localization.Format(T, "“{0}”: the row changed during the reset, so it was left alone.", skip.Caption);
                default:
                    return Localization.Format(T, "“{0}”: the row no longer exists.", skip.Caption);
            }
        }

        private string WindowsHoldText(KeyValuePair<string, string> hold)
            => Localization.Format(T, "“{0}”: the shipped hotkey is used by Windows (language “{1}”). If you continue, Windows will no longer receive it.", hold.Key, hold.Value);

        private string ResetResultText(ChordResetResult result)
        {
            string text = Localization.Format(T, "Reset: {0}. Not reset: {1}.", result.Applied.Count, result.Skipped.Count);
            if (result.MasterRestored) text += " " + T("The master hotkey switch is on again.");
            foreach (ChordResetSkip skip in result.Skipped) text += "\n" + SkipText(skip);
            return text;
        }
    }

    /// <summary>"About": version, product description, author block, support tools, and resources.</summary>
    internal sealed class AboutPage
    {
        private readonly SettingsShellSession _s;
        private bool _exportBusy;
        private bool _sendLogsBusy;

        internal AboutPage(SettingsShellSession session) => _s = session;

        private string T(string english) => _s.T(english);

        private static IntPtr Owner(CommandContext ctx) => ctx.Session?.OwnerHandle ?? IntPtr.Zero;

        private string VersionLine()
        {
            string line = Localization.Format(T, "Version {0}", KitAboutVersion.Normalize(SupportBundle.AppVersion()));
            return PackageInfo.IsPackaged ? line + " (Microsoft Store)" : line;
        }

        internal SettingsPage Build()
        {
            var version = new InfoSetting("about.version", "")
            {
                Value = VersionLine,
            };

            var description = SettingsCorePages.Note(_s, "about.description",
                "CyrFlip is a tray toolkit for your keyboard and desktop: it shows the active layout at the caret, fixes text typed in the wrong layout or with CapsLock on, and captures a screen region; a selection menu, a local translator, quick notes, clipboard history and quick launch are optional modules you switch on yourself.\n\nThe app never sends clipboard history over the network. When history is on, entries are protected by Windows DPAPI and readable only by the same Windows account.");

            var author = new ActionSetting("about.author", T("Author: Serhii Zhyhunenko"))
            {
                Commands = new[]
                {
                    new KitCommand("open", AboutResources.AuthorSiteUrl, ctx =>
                    {
                        OpenAddress(Owner(ctx), AboutResources.AuthorSiteUrl);
                        return Task.CompletedTask;
                    })
                    { Glyph = AppGlyphs.OpenExternal },
                },
            };

            var productRows = new List<SettingBase> { version, description, author };
            productRows.AddRange(ResourceRows(AboutResources.Product));
            productRows.Add(SettingsCorePages.Note(_s, "about.privacy-note",
                "CyrFlip runs locally, with no telemetry and no network sync of clipboard history."));

            var help = SettingsCorePages.Button(_s, "about.help", "Help", AppGlyphs.Help,
                "Help is available offline. Press F1 in a CyrFlip window or use its help button.",
                _ => { ContextHelp.Open("index", _s.Config.UiLanguage); return Task.CompletedTask; });

            var welcome = SettingsCorePages.Button(_s, "about.welcome", "Show the welcome tour..", AppGlyphs.Tour,
                "Get to know CyrFlip and set it up.",
                _ => { _s.Request(SettingsAreas.Welcome, null); return Task.CompletedTask; });

            var diagnoseCaret = SettingsCorePages.Button(_s, "about.diagnose-caret", "Diagnose caret position...", AppGlyphs.Verify,
                "Creates a local report of how Windows and UI Automation see the caret. Use it only when the marker is missing or misplaced in a particular app.",
                _ => { _s.Request(SettingsAreas.DiagnoseCaret, null); return Task.CompletedTask; });

            var exportDiagnostics = SettingsCorePages.Button(_s, "about.export-diagnostics", "Export diagnostics...", AppGlyphs.Export,
                "Save a local log archive. Nothing is sent.",
                ExportDiagnosticsAsync,
                () => !_exportBusy);

            var sendLogs = SettingsCorePages.Button(_s, "about.send-logs", "Send logs to the author..", AppGlyphs.Email,
                "Collects CyrFlip's logs into one archive and opens a message to the author with it attached. You send the message yourself - CyrFlip transmits nothing over the network. Clipboard history never goes into the archive.",
                SendLogsToAuthorAsync,
                () => !_sendLogsBusy);

            return new SettingsPage
            {
                Commands = _s.PageGuideCommands(SettingsPageKey.About),
                Groups = new[]
                {
                    _s.Group("about/product", "About", productRows.ToArray()),
                    _s.Group("about/support", "Help and support", help, welcome, diagnoseCaret, exportDiagnostics, sendLogs),
                    _s.Group("about/resources", "Resources", ResourceRows(AboutResources.Dependencies)),
                    _s.Group("about/related", "Related products", ResourceRows(AboutResources.Related)),
                },
            };
        }

        private SettingBase[] ResourceRows(AboutResources.Resource[] resources)
        {
            var rows = new List<SettingBase>(resources.Length);
            foreach (AboutResources.Resource resource in resources)
            {
                AboutResources.Resource item = resource;
                if (item.Id == AboutResources.ExchangeServerId)
                {
                    rows.Add(new ActionSetting("resource." + item.Id, "")
                    {
                        Commands = new[]
                        {
                            new KitCommand("open", item.Caption, ctx =>
                            {
                                OpenAddress(Owner(ctx), ExchangePortalLinks.ForLanguage(ExchangePortalPage.Server, _s.Config.UiLanguage));
                                return Task.CompletedTask;
                            })
                            { Glyph = AppGlyphs.ExchangeServer },
                        },
                    });
                }
                else
                {
                    rows.Add(new ActionSetting("resource." + item.Id, "")
                    {
                        Commands = new[]
                        {
                            new KitCommand("open", T(item.Caption), ctx =>
                            {
                                OpenAddress(Owner(ctx), AboutResources.UrlFor(item, _s.Config.UiLanguage));
                                return Task.CompletedTask;
                            })
                            { Glyph = AppGlyphs.OpenExternal },
                        },
                    });
                }
            }
            return rows.ToArray();
        }

        private void OpenAddress(IntPtr owner, string target)
        {
            while (true)
            {
                try { using (Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })) { } return; }
                catch (Exception ex)
                {
                    if (!SettingsCorePages.Fail(_s, owner, Localization.Format(T, "Could not open the address: {0}", FailureCause.Describe(ex, T)) + "\n\n" + target, true))
                        return;
                }
            }
        }

        private async Task ExportDiagnosticsAsync(CommandContext ctx)
        {
            if (_exportBusy) return;
            IntPtr owner = Owner(ctx);
            var picker = new Microsoft.Win32.SaveFileDialog
            {
                FileName = "CyrFlip-diagnostics.zip",
                DefaultExt = "zip",
                AddExtension = true,
                Filter = "ZIP (*.zip)|*.zip",
                OverwritePrompt = true,
                Title = T("Export diagnostics..."),
            };
            if (picker.ShowDialog() != true || string.IsNullOrWhiteSpace(picker.FileName)) return;

            _exportBusy = true;
            await SettingsToolPages.Refresh(ctx.Session);
            bool retry = false;
            bool saved = false;
            try
            {
                string destination = picker.FileName;
                Task work = Task.Run(() =>
                {
                    SupportBundle.Result result = SupportBundle.CreateDefault(_s.Config, DateTime.Now);
                    CarriedFileOps.CopyFile(result.ArchivePath, destination, overwrite: true);
                });
                BusyDialogSpec.RunModal(owner, _s.Config.UiLanguage, work, null);
                await work;
                saved = true;
            }
            catch (Exception ex)
            {
                retry = SettingsCorePages.Fail(_s, owner, FailureCause.Describe(ex, _s.Config.UiLanguage), true);
            }
            finally
            {
                _exportBusy = false;
                await SettingsToolPages.Refresh(ctx.Session);
            }
            if (saved && SettingsCorePages.Ask(_s, owner, Localization.Format(T, "Diagnostics saved to {0}. Open the folder?", picker.FileName), false, 64))
                OpenAddress(owner, Path.GetDirectoryName(picker.FileName)!);
            if (retry) await ExportDiagnosticsAsync(ctx);
        }

        private async Task SendLogsToAuthorAsync(CommandContext ctx)
        {
            if (_sendLogsBusy) return;
            IntPtr owner = Owner(ctx);
            _sendLogsBusy = true;
            await SettingsToolPages.Refresh(ctx.Session);
            SupportBundle.Result result;
            bool retry = false;
            try
            {
                Task<SupportBundle.Result> build = Task.Run(() => SupportBundle.CreateDefault(_s.Config, DateTime.Now));
                BusyDialogSpec.RunModal(owner, _s.Config.UiLanguage, build, null);
                result = await build;
            }
            catch (Exception ex)
            {
                _sendLogsBusy = false;
                await SettingsToolPages.Refresh(ctx.Session);
                if (SettingsCorePages.Fail(_s, owner, T("Could not build the log archive:") + "\n" + FailureCause.Describe(ex, _s.Config.UiLanguage), true))
                    await SendLogsToAuthorAsync(ctx);
                return;
            }

            try
            {
                if (!SupportBundleDialogSpec.Show(owner, result, _s.Config.UiLanguage)) return;
                SupportMail mail = MailSender.Compose(result.ArchivePath, SupportBundle.AppVersion(),
                    MailSender.LanguageCode(_s.Config.UiLanguage), MailSender.DescribeSystem());
                MailOutcome outcome = await MailSender.SendOnStaAsync(mail, new MailSender.WindowsMailTransport());
                switch (outcome)
                {
                    case MailOutcome.MailtoOpened:
                        ConfirmDialogSpec.Show(owner, _s.Config.UiLanguage,
                            T("Your mail program does not accept an attachment from a link. The message is open and the archive is selected in Explorer - drag it into the message before sending."),
                            0, 64, false);
                        break;
                    case MailOutcome.Manual:
                        ConfirmDialogSpec.Show(owner, _s.Config.UiLanguage,
                            T("The mail program could not be opened. Please send the archive by hand to:")
                            + "\n" + MailSender.AuthorAddress + "\n\n" + result.ArchivePath,
                            0, 64, false);
                        break;
                }
            }
            catch (Exception ex)
            {
                retry = SettingsCorePages.Fail(_s, owner, FailureCause.Describe(ex, _s.Config.UiLanguage), true);
            }
            finally
            {
                _sendLogsBusy = false;
                await SettingsToolPages.Refresh(ctx.Session);
            }
            if (retry) await SendLogsToAuthorAsync(ctx);
        }
    }
}
#endif
