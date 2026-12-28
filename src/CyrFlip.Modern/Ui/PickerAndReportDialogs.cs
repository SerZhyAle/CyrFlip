#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Sza.UiKit.Dialogs;
using Sza.UiKit.Model;
using CyrFlip.Modern.Host;

namespace CyrFlip.Modern.Ui
{
    internal sealed class SettingsSearchEntry
    {
        public string Id { get; set; } = "";
        public string Caption { get; set; } = "";
        public string Context { get; set; } = "";
        public string Texts { get; set; } = "";
    }

    internal static class LayoutPickerDialogSpec
    {
        internal static PickerDialog Build(
            string uiLanguage,
            IReadOnlyList<InputLayouts.Available> all,
            ISet<string> alreadyInstalled)
        {
            string T(string en) => Localization.Translate(uiLanguage, en);
            InputLayouts.Available[] candidates = all.Where(a => !alreadyInstalled.Contains(a.Klid)).ToArray();

            var list = new ListSpec<InputLayouts.Available>(
                "layout-picker-list",
                a => a.Klid,
                _ => Task.FromResult<IReadOnlyList<InputLayouts.Available>>(candidates))
            {
                Filter = true,
                FilterText = a => a.LanguageName + " " + a.DisplayName + " " + a.Klid,
                Empty = () => new EmptyState(T("Nothing found.")),
                Columns = new[]
                {
                    new ListColumn<InputLayouts.Available>("lang", T("Language"), a => a.LanguageName)
                    {
                        Weight = 1.0,
                        MinWidth = 140,
                        Required = true,
                    },
                    new ListColumn<InputLayouts.Available>("layout", T("Layout"), a => a.DisplayName)
                    {
                        Weight = 1.6,
                        MinWidth = 180,
                    },
                    new ListColumn<InputLayouts.Available>("klid", "KLID", a => a.Klid)
                    {
                        Weight = 0.6,
                        MinWidth = 90,
                        LtrValue = true,
                    },
                },
            };

            return new PickerDialog("layout-picker-dialog", T("Add layout"), PickerKind.Candidates)
            {
                HelpSurface = "layout-picker-dialog",
                Width = DialogWidth.Medium,
                Subject = T("Type a language or layout name to filter"),
                AcceptCaption = T("Add"),
                Candidates = list,
            };
        }

        public static string? Show(
            IntPtr ownerHandle,
            string uiLanguage,
            IReadOnlyList<InputLayouts.Available> all,
            ISet<string> alreadyInstalled)
        {
            PickerDialog dialog = Build(uiLanguage, all, alreadyInstalled);
            KitBootstrap.Ensure(language: uiLanguage);
            DialogOutcome outcome = KitDialogs.Show(ownerHandle, dialog);
            return outcome.IsAffirmative && !string.IsNullOrEmpty(outcome.Picked) ? outcome.Picked : null;
        }
    }

    internal static class SettingsSearchDialogSpec
    {
        internal static PickerDialog Build(
            string uiLanguage,
            IReadOnlyList<SettingsSearchEntry> entries)
        {
            string T(string en) => Localization.Translate(uiLanguage, en);
            var list = new ListSpec<SettingsSearchEntry>(
                "settings-search-list",
                e => e.Id,
                _ => Task.FromResult(entries))
            {
                Filter = true,
                FilterText = e => e.Texts,
                Empty = () => new EmptyState(T("Nothing found.")),
                Columns = new[]
                {
                    new ListColumn<SettingsSearchEntry>("setting", T("Search settings"), e => e.Caption)
                    {
                        Secondary = e => e.Context,
                        Weight = 1.0,
                        MinWidth = 280,
                        Required = true,
                    },
                },
            };

            return new PickerDialog("settings-search-dialog", T("Search settings"), PickerKind.Candidates)
            {
                HelpSurface = "settings-form--settings-search-dialog",
                Width = DialogWidth.Medium,
                Subject = T("Type the words to look for: a match is found by a setting's caption and by its description. Enter opens the found setting, Esc closes the search."),
                Candidates = list,
            };
        }

        public static string? Show(
            IntPtr ownerHandle,
            string uiLanguage,
            IReadOnlyList<SettingsSearchEntry> entries)
        {
            PickerDialog dialog = Build(uiLanguage, entries);
            KitBootstrap.Ensure(language: uiLanguage);
            DialogOutcome outcome = KitDialogs.Show(ownerHandle, dialog);
            return outcome.IsAffirmative && !string.IsNullOrEmpty(outcome.Picked) ? outcome.Picked : null;
        }
    }

    internal static class SupportBundleDialogSpec
    {
        private sealed class SupportBundleRow
        {
            public string Name { get; set; } = "";
            public string Size { get; set; } = "";
            public string Description { get; set; } = "";
            public Tone RowTone { get; set; }
        }

        public static bool Show(IntPtr ownerHandle, SupportBundle.Result result, string uiLanguage)
        {
            string T(string en) => Localization.Translate(uiLanguage, en);
            string Describe(string fileName)
                => SupportBundle.Contents.TryGetValue(fileName, out string? en) ? T(en) : "";

            var rows = new List<SupportBundleRow>();
            foreach (SupportBundle.Entry entry in result.Entries)
            {
                string contents = Describe(entry.Name);
                if (entry.Truncated)
                {
                    contents = contents.Length == 0
                        ? T("truncated - only the tail was kept")
                        : contents + " (" + T("truncated - only the tail was kept") + ")";
                }
                rows.Add(new SupportBundleRow
                {
                    Name = entry.Name,
                    Size = SupportBundle.FormatSize(entry.Bytes),
                    Description = contents,
                    RowTone = Tone.Neutral,
                });
            }
            foreach (string dropped in result.Dropped)
            {
                rows.Add(new SupportBundleRow
                {
                    Name = dropped,
                    Size = "",
                    Description = T("left out - the total size limit was reached"),
                    RowTone = Tone.Warning,
                });
            }

            string summary = T("The log archive is ready:") + "\n"
                + result.ArchivePath + "  (" + SupportBundle.FormatSize(result.ArchiveBytes) + ")\n\n"
                + T("You send the message yourself - CyrFlip transmits nothing over the network. Clipboard history and quick notes are not part of the archive; scenario paths and arguments, window titles and selected text are never written to the logs. The logs do contain file paths - the usual ones no longer carry your Windows account name, but one in an unusual shape still can.");

            var table = new ListSpec<SupportBundleRow>(
                "support-bundle-files",
                r => r.Name,
                _ => Task.FromResult<IReadOnlyList<SupportBundleRow>>(rows))
            {
                RowTone = r => r.RowTone,
                Columns = new[]
                {
                    new ListColumn<SupportBundleRow>("file", T("File"), r => r.Name)
                    {
                        Weight = 0.9,
                        MinWidth = 140,
                        Required = true,
                        LtrValue = true,
                    },
                    new ListColumn<SupportBundleRow>("size", T("Size"), r => r.Size)
                    {
                        Weight = 0.4,
                        MinWidth = 70,
                        Align = ColumnAlign.End,
                    },
                    new ListColumn<SupportBundleRow>("contents", T("What it holds"), r => r.Description)
                    {
                        Weight = 1.6,
                        MinWidth = 220,
                        Trim = ColumnTrim.Wrap,
                        MaxLines = 2,
                    },
                },
            };

            var dialog = new ReportDialog("support-bundle-dialog", T("Logs for the author"), summary)
            {
                HelpSurface = "support-bundle-dialog",
                Width = DialogWidth.Wide,
                Severity = Tone.Info,
                Table = table,
                Commands = new[]
                {
                    new KitCommand("support.open-folder", T("Open the archive folder"), _ =>
                    {
                        try
                        {
                            Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + result.ArchivePath + "\"")
                            { UseShellExecute = true })?.Dispose();
                        }
                        catch { /* path is on screen either way */ }
                        return Task.CompletedTask;
                    })
                    {
                        Glyph = AppGlyphs.Folder,
                    },
                },
                Answers = new[]
                {
                    new DialogAnswer("cancel", T("Close"), AnswerRole.Cancel)
                    {
                        Glyph = AppGlyphs.Cancel,
                    },
                    new DialogAnswer("ok", T("Create the message"), AnswerRole.Affirmative)
                    {
                        Glyph = AppGlyphs.Email,
                        IsDefault = true,
                    },
                },
            };

            KitBootstrap.Ensure(language: uiLanguage);
            DialogOutcome outcome = KitDialogs.Show(ownerHandle, dialog);
            return outcome.IsAffirmative;
        }
    }

    internal static class SettingsTransferDialogSpec
    {
        internal const string DialogId = "settings-transfer-dialog";

        internal static EditorDialog Build(
            string language,
            SettingsFileDocument document,
            Func<ISet<string>, SettingsImportPlan> build,
            string? source = null,
            Action<SettingsImportPlan, ISet<string>>? onUpdated = null)
        {
            string T(string text) => Localization.Translate(language, text);
            var available = new HashSet<string>(document.Values.Keys);
            if (document.Scenarios != null) available.Add("scenarios");

            SettingsImportPlan currentPlan = build(available);
            var choiceEntries = new List<(string RowId, string Caption, string[] Keys, bool Initial)>();

            foreach (var group in currentPlan.Changes.Where(c => !c.OptIn).GroupBy(c => c.Entry.Group))
            {
                string pageCaption = SettingsTransferDialog.PageCaption(group.Key);
                string groupCaption = SettingsTransferDialog.GroupCaption(group.Key);
                string shown = pageCaption == groupCaption ? T(pageCaption) : T(pageCaption) + " - " + T(groupCaption);
                choiceEntries.Add(("grp:" + group.Key, shown, group.Select(c => c.Entry.Key).ToArray(), true));
            }
            foreach (var change in currentPlan.Changes.Where(c => c.OptIn))
            {
                string caption = change.Entry.Key == "TranslateEndpoint"
                    ? "Send selections to another server"
                    : change.Entry.Caption;
                choiceEntries.Add(("opt:" + change.Entry.Key, T(caption), new[] { change.Entry.Key }, false));
            }

            var offered = new HashSet<string>(choiceEntries.SelectMany(c => c.Keys));
            var unchanged = new HashSet<string>(available.Where(k => !offered.Contains(k)));
            ISet<string> currentSelected = new HashSet<string>(unchanged);
            foreach (var c in choiceEntries.Where(c => c.Initial))
                currentSelected.UnionWith(c.Keys);
            currentPlan = build(currentSelected);
            onUpdated?.Invoke(currentPlan, currentSelected);

            var draft = new DraftValues();
            void Recompute()
            {
                var next = new HashSet<string>(unchanged);
                foreach (var c in choiceEntries)
                {
                    bool on = draft.IsChanged(c.RowId) ? draft.Get<bool>(c.RowId) : c.Initial;
                    if (on) next.UnionWith(c.Keys);
                }
                currentSelected = next;
                currentPlan = build(currentSelected);
                onUpdated?.Invoke(currentPlan, currentSelected);
            }
            draft.Changed += (_, _) => Recompute();

            var infoRows = new List<SettingBase>
            {
                new InfoSetting("transfer.source", T("Source"))
                {
                    Value = () => source ?? Localization.Format(T, "File version: {0}; date: {1}",
                        document.App, SettingsTransferDialog.FormatExportedDate(document.ExportedAtUtc)),
                },
            };
            if (source == null && Version.TryParse(document.App, out Version? version)
                && version > typeof(AppConfig).Assembly.GetName().Version)
            {
                infoRows.Add(new InfoSetting("transfer.newer", "")
                {
                    Value = () => T("This file was created by a newer CyrFlip version."),
                    Tone = () => Tone.Warning,
                });
            }

            var infoGroup = new SettingGroup("transfer.info", "")
            {
                Collapsible = false,
                ShowRowCount = false,
                Flow = GroupFlow.OneColumn,
                Rows = infoRows.ToArray(),
            };

            var choiceRows = new List<SettingBase>();
            foreach (var c in choiceEntries)
            {
                bool init = c.Initial;
                choiceRows.Add(new BoolSetting(c.RowId, c.Caption)
                {
                    Read = () => init,
                    Write = _ => { },
                });
            }

            var groups = new List<SettingGroup> { infoGroup };
            if (choiceRows.Count > 0)
            {
                groups.Add(new SettingGroup("transfer.choices", T("Groups"))
                {
                    InitiallyOpen = true,
                    ShowRowCount = false,
                    Flow = GroupFlow.OneColumn,
                    Rows = choiceRows.ToArray(),
                });
            }

            string FormatValue(SettingsImportChange change, object value)
            {
                if (change.Entry.Key == "scenarios")
                    return Localization.Format(T, "Rows: {0}", value);
                if (change.Entry.IsTable)
                {
                    object[]? arr = new JavaScriptSerializer().Deserialize<object[]>((string)value);
                    return Localization.Format(T, "Rows: {0}", arr?.Length ?? 0);
                }
                if (change.Entry.Property!.PropertyType == typeof(bool))
                    return T((int)value != 0 ? "On" : "Off");
                return Convert.ToString(value) ?? "";
            }

            string FormatTableJson(object value)
            {
                try
                {
                    object? obj = new JavaScriptSerializer().DeserializeObject((string)value);
                    return SettingsFileWriter.Json(obj);
                }
                catch
                {
                    return Convert.ToString(value) ?? "";
                }
            }

            var previewGroup = new SettingGroup("transfer.preview", T("Changes"))
            {
                InitiallyOpen = true,
                ShowRowCount = false,
                Flow = GroupFlow.OneColumn,
                DynamicRows = () =>
                {
                    var rows = new List<SettingBase>();
                    foreach (var change in currentPlan.Changes)
                    {
                        var captured = change;
                        string line = FormatValue(captured, captured.Before) + " \u2192 " + FormatValue(captured, captured.After);
                        rows.Add(new InfoSetting("transfer.chg." + captured.Entry.Key, T(captured.Entry.Caption))
                        {
                            Value = () => line,
                            Description = captured.Entry.IsTable && captured.Entry.Key != "scenarios"
                                ? FormatTableJson(captured.Before) + "\n\u2192\n" + FormatTableJson(captured.After)
                                : null,
                            IsData = true,
                        });
                    }
                    int issueIdx = 0;
                    foreach (var issue in currentPlan.Issues)
                    {
                        var capturedIssue = issue;
                        rows.Add(new InfoSetting("transfer.iss." + capturedIssue.Key + "." + issueIdx, capturedIssue.Key)
                        {
                            Value = () => T(SettingsTransferDialog.Reason(capturedIssue.Reason)),
                            Tone = () => Tone.Warning,
                        });
                        issueIdx++;
                    }
                    string statusText = SettingsTransferDialog.FormatStatusText(
                        currentPlan.Unchanged, document.UnknownKeys, currentPlan.Changes.Count, T);
                    rows.Add(new InfoSetting("transfer.status", T("Status"))
                    {
                        Value = () => statusText,
                    });
                    return rows.ToArray();
                },
            };
            groups.Add(previewGroup);

            return new EditorDialog(DialogId, T("Settings transfer"), groups.ToArray(), (_, _) =>
            {
                Recompute();
                if (currentPlan.Changes.Count == 0)
                    return Task.FromResult(DraftResult.Refused(T("Settings already match."), "transfer.status"));
                return Task.FromResult(DraftResult.Applied);
            })
            {
                HelpSurface = DialogId,
                Width = DialogWidth.Wide,
                Flow = GroupFlow.OneColumn,
                Resizable = true,
                SaveCaption = T("Apply"),
                Draft = draft,
                Validate = _ =>
                {
                    Recompute();
                    return currentPlan.Changes.Count == 0
                        ? DraftResult.Refused(T("Settings already match."), "transfer.status")
                        : DraftResult.Applied;
                },
            };
        }

        public static bool Show(
            IntPtr ownerHandle,
            string language,
            SettingsFileDocument document,
            Func<ISet<string>, SettingsImportPlan> build,
            string? source,
            out SettingsImportPlan plan,
            out ISet<string> selectedKeys)
        {
            SettingsImportPlan currentPlan = null!;
            ISet<string> currentSelected = new HashSet<string>();
            EditorDialog dialog = Build(language, document, build, source, (p, s) =>
            {
                currentPlan = p;
                currentSelected = s;
            });

            KitBootstrap.Ensure(language: language);
            DialogOutcome outcome = KitDialogs.Show(ownerHandle, dialog);
            plan = currentPlan;
            selectedKeys = currentSelected;
            return outcome.IsAffirmative;
        }
    }

    internal static class WelcomeDialogSpec
    {
        public static bool Show(
            IntPtr ownerHandle,
            WelcomeFacts facts,
            Action<string> setLanguage,
            Action<bool> setAutostart,
            Func<bool> autostartEnabled,
            Action<WelcomeSwitch, string?, bool> applySwitch,
            out SettingsPageKey? requestedPage)
        {
            string T(string source) => Localization.Translate(facts.Config.UiLanguage, source);

            SettingsPageKey? chosenPage = null;
            var draft = new DraftValues();
            var switchRows = new List<(string RowId, WelcomeSwitch Kind, string? Id)>();
            var lastSwitchValues = new Dictionary<string, bool>(StringComparer.Ordinal);
            string lastLang = facts.Config.UiLanguage;
            bool lastAutostart = !facts.Packaged && autostartEnabled();
            bool syncing = false;
            bool rebuild = false;

            // The kit takes every caption as a plain string, so a new language needs a new window.
            // WizardSession.CloseWindow is a no-op (ret), hence the window is closed directly.
            bool CloseTourWindow()
            {
                System.Windows.Window? tour = System.Windows.Application.Current?.Windows.OfType<System.Windows.Window>()
                    .FirstOrDefault(w => System.Windows.Automation.AutomationProperties.GetAutomationId(w) == "welcome-dialog");
                if (tour == null) return false;
                tour.Close();
                return true;
            }

            void CloseForRebuild()
            {
                rebuild = true;
                if (!CloseTourWindow())
                    rebuild = false;
            }

            void SyncSwitchesToDraft()
            {
                syncing = true;
                try
                {
                    foreach (var (rowId, kind, id) in switchRows)
                    {
                        bool on = facts.IsOn(kind, id);
                        lastSwitchValues[rowId] = on;
                        draft.SetValue(rowId, on);
                    }
                    if (!facts.Packaged)
                    {
                        bool autoOn = autostartEnabled();
                        lastAutostart = autoOn;
                        draft.SetValue("welcome.autostart", autoOn);
                    }
                }
                finally
                {
                    syncing = false;
                }
            }

            draft.Changed += (_, _) =>
            {
                if (syncing) return;
                if (draft.IsChanged("welcome.lang"))
                {
                    string chosen = draft.Get<string>("welcome.lang");
                    if (!string.IsNullOrEmpty(chosen) && !string.Equals(chosen, lastLang, StringComparison.Ordinal))
                    {
                        lastLang = chosen;
                        setLanguage(chosen);
                        facts.Config.UiLanguage = chosen;
                        KitBootstrap.NotifyLanguageChanged(chosen);
                        // Posted: the drop-down has to finish its selection before the window goes away.
                        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(CloseForRebuild));
                    }
                }
                if (!facts.Packaged && draft.IsChanged("welcome.autostart"))
                {
                    bool wantedAuto = draft.Get<bool>("welcome.autostart");
                    if (wantedAuto != lastAutostart)
                    {
                        setAutostart(wantedAuto);
                        SyncSwitchesToDraft();
                    }
                }
                foreach (var (rowId, kind, id) in switchRows)
                {
                    if (!draft.IsChanged(rowId)) continue;
                    bool wanted = draft.Get<bool>(rowId);
                    if (lastSwitchValues.TryGetValue(rowId, out bool prev) && wanted == prev) continue;
                    try { applySwitch(kind, id, wanted); }
                    catch (Exception ex) { TrayLog.Log("Welcome switch " + kind + " failed: " + ex.GetType().Name); }
                    SyncSwitchesToDraft();
                    break;
                }
            };

            WizardDialog wizard = BuildWizard(
                facts,
                autostartEnabled,
                draft,
                switchRows,
                lastSwitchValues,
                page => chosenPage ??= page,
                () => CloseTourWindow());

            KitBootstrap.Ensure(facts.Config, facts.Config.UiLanguage);
            // Runs inside the modal loop below, once the window exists.
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
            {
                System.Windows.Window? tour = System.Windows.Application.Current?.Windows.OfType<System.Windows.Window>()
                    .FirstOrDefault(w => System.Windows.Automation.AutomationProperties.GetAutomationId(w) == "welcome-dialog");
                if (tour == null || !WizardRailFit.RelabelCancel(tour, T("Skip")))
                    TrayLog.Log("Welcome tour: cancel button not found, caption stays default");
                if (tour == null || !WizardRailFit.ResetScroll(tour))
                    TrayLog.Log("Welcome tour: body scroll viewer not found, initial scroll left default");
            }));
            DialogOutcome outcome = KitDialogs.Show(ownerHandle, wizard);
            if (rebuild)
                return Show(ownerHandle, facts, setLanguage, setAutostart, autostartEnabled, applySwitch, out requestedPage);
            if (outcome.IsAffirmative && chosenPage == null)
                chosenPage = SettingsPageKey.General;
            requestedPage = chosenPage;
            return requestedPage.HasValue;
        }

        internal static WizardDialog BuildWizard(
            WelcomeFacts facts,
            Func<bool> autostartEnabled,
            DraftValues draft,
            List<(string RowId, WelcomeSwitch Kind, string? Id)> switchRows,
            Dictionary<string, bool> lastSwitchValues,
            Action<SettingsPageKey> onOpenPage,
            Action? closeWindow = null)
        {
            string T(string source) => Localization.Translate(facts.Config.UiLanguage, source);
            string F(string source, params object[] args) => Localization.Format(facts.Config.UiLanguage, source, args);

            BoolSetting SwitchRow(string rowId, string caption, string? description, string glyph, WelcomeSwitch kind, string? id = null)
            {
                bool initial = facts.IsOn(kind, id);
                switchRows.Add((rowId, kind, id));
                lastSwitchValues[rowId] = initial;
                return new BoolSetting(rowId, caption)
                {
                    Description = description ?? "",
                    Glyph = glyph,
                    Read = () => facts.IsOn(kind, id),
                    Write = _ => { },
                };
            }

            ActionSetting OpenPageLink(string id, string caption, SettingsPageKey key)
                => new ActionSetting(id, caption)
                {
                    Commands = new[]
                    {
                        new KitCommand("open." + id, T("Open settings"), ctx =>
                        {
                            onOpenPage(key);
                            if (closeWindow != null)
                                closeWindow();
                            else
                                ctx.Session.CloseWindow(null);
                            return Task.CompletedTask;
                        }) { Glyph = AppGlyphs.Settings },
                    },
                };

            // ---- Step 0: Welcome ----
            // Feature lines use Value with an empty Caption so SettingRow does not cap them at CaptionLimit
            // (~280 px) and leave the right half of the window empty (CYRFLP-0329).
            InfoSetting FeatureLine(string id, string text, string glyph) => new InfoSetting(id, "")
            {
                Glyph = glyph,
                Value = () => text,
            };
            var step0Rows = new SettingBase[]
            {
                FeatureLine("w0.f1", T("Shows the active language at the caret and near the clock"), AppGlyphs.LayoutIndicator),
                FeatureLine("w0.f2", T("Shows the layout on the mouse pointer as well"), AppGlyphs.LayoutIndicator),
                FeatureLine("w0.f3", T("Fixes text typed in the wrong layout"), AppGlyphs.ConvertLayout),
                FeatureLine("w0.f4", T("Fixes the case when CapsLock was left on"), AppGlyphs.ConvertLayout),
                FeatureLine("w0.f5", T("Shows its own menu over selected text"), AppGlyphs.Apps),
                FeatureLine("w0.f6", T("Translates the selected text"), AppGlyphs.Translate),
                FeatureLine("w0.f7", T("Keeps a history of the clipboard"), AppGlyphs.ClipboardHistory),
                FeatureLine("w0.f8", T("Keeps quick notes"), AppGlyphs.Note),
                FeatureLine("w0.f9", T("Captures a region of the screen"), AppGlyphs.Screenshot),
                FeatureLine("w0.f10", T("Launches programs and scenarios in one click"), AppGlyphs.QuickLaunch),
                FeatureLine("w0.f11", T("Stays as an icon near the clock and out of your way"), AppGlyphs.Apps),
                new ChoiceSetting("welcome.lang", T("Interface language:"))
                {
                    Glyph = AppGlyphs.InputLanguage,
                    Style = ChoiceStyle.DropDown,
                    Choices = () => Localization.Names.Select(n => new ChoiceItem(n, n)).ToArray(),
                    Read = () => facts.Config.UiLanguage,
                    Write = _ => { },
                    Description = T("You can change everything later."),
                },
            };
            var step0 = new WizardStep("welcome.0", T("Welcome to CyrFlip"), new[]
            {
                new SettingGroup("w0.group", "") { Collapsible = false, Flow = GroupFlow.OneColumn, Rows = step0Rows },
            });

            // ---- Step 1: Indicators ----
            string installedSummary = string.Join(", ", facts.Layouts.Select(l => WelcomeFacts.LayoutCode(l.Klid) + " (" + l.LanguageName + ")"));
            var step1 = new WizardStep("welcome.1", T("Indicators"), new[]
            {
                new SettingGroup("w1.group", "")
                {
                    Collapsible = false,
                    Rows = new SettingBase[]
                    {
                        new InfoSetting("w1.layouts", T("Installed layouts"))
                        {
                            Glyph = AppGlyphs.InputLanguage,
                            Value = () => installedSummary,
                            Description = T("Switch the layout in your editor and watch the marker."),
                        },
                        SwitchRow("w1.caret", T("Caret marker"), T("Next to the blinking text cursor"), AppGlyphs.LayoutIndicator, WelcomeSwitch.CaretMarker),
                        SwitchRow("w1.cursor", T("Mouse cursor"), T("A system-wide change"), AppGlyphs.LayoutIndicator, WelcomeSwitch.MouseCursor),
                        new InfoSetting("w1.tray", T("Icon near the clock"))
                        {
                            Glyph = AppGlyphs.InputLanguage,
                            Value = () => T("Always shows the current layout"),
                        },
                        OpenPageLink("w1.open", T("Indicators"), SettingsPageKey.Indicators),
                    },
                },
            });

            // ---- Step 2: Layout conversions ----
            var convRows = new List<SettingBase>();
            var summaries = facts.ConversionRows();
            if (summaries.Count == 0)
            {
                convRows.Add(new InfoSetting("w2.empty", T("Layout conversions"))
                {
                    Glyph = AppGlyphs.ConvertLayout,
                    Value = () => T("The conversion table is empty. Add a pair in settings."),
                });
            }
            else
            {
                convRows.Add(new InfoSetting("w2.hint", T("Select text and press the shortcut.")) { Glyph = AppGlyphs.ConvertLayout });
                foreach (var r in summaries)
                {
                    convRows.Add(SwitchRow(
                        "w2.conv." + r.Id,
                        r.Source + " \u21c4 " + r.Target + (string.IsNullOrEmpty(r.Hotkey) ? "" : "  (" + r.Hotkey + ")"),
                        null,
                        AppGlyphs.ConvertLayout,
                        WelcomeSwitch.Conversion,
                        r.Id));
                }
            }
            convRows.Add(SwitchRow(
                "w2.case",
                T("Case flip") + (string.IsNullOrEmpty(facts.Config.CaseHotkey) ? "" : "  (" + facts.Config.CaseHotkey + ")"),
                T("If you left CapsLock on"),
                AppGlyphs.ConvertLayout,
                WelcomeSwitch.CaseFlip));
            convRows.Add(new InfoSetting("w2.example", F("Example: select {0}, then press the shortcut above.", "ghbdtn"))
            {
                Glyph = AppGlyphs.ConvertLayout,
                Value = () => "ghbdtn \u21c4 \u043f\u0440\u0438\u0432\u0435\u0442",
                Description = T("CyrFlip copies, converts and pastes text, then restores the clipboard."),
            });
            convRows.Add(OpenPageLink("w2.open", T("Text correction"), SettingsPageKey.Conversions));
            var step2 = new WizardStep("welcome.2", T("Layout conversions"), new[]
            {
                new SettingGroup("w2.group", "") { Collapsible = false, Rows = convRows.ToArray() },
            });

            // ---- Step 3: Optional features ----
            string WithHotkey(string caption, string hotkey)
                => string.IsNullOrEmpty(hotkey) ? caption : caption + "  (" + hotkey + ")";

            var step3Rows = new SettingBase[]
            {
                SwitchRow("w3.shot", WithHotkey(T("Screen region capture"), facts.Config.ScreenshotHotkey),
                    T("Copies a screen region to the clipboard, ready to paste."), AppGlyphs.Screenshot, WelcomeSwitch.Screenshot),
                SwitchRow("w3.hist", WithHotkey(T("Clipboard"), facts.Config.ClipboardHistoryHotkey),
                    T("Records every text you copy, on this computer only."), AppGlyphs.ClipboardHistory, WelcomeSwitch.ClipboardHistory),
                SwitchRow("w3.notes", WithHotkey(T("Quick notes"), facts.Config.QuickNotesHotkey),
                    T("A small local notepad: open it with a shortcut, paste text in."), AppGlyphs.Note, WelcomeSwitch.QuickNotes),
                SwitchRow("w3.sym", WithHotkey(T("Symbols"), facts.Config.SymbolsHotkey),
                    T("Finds the character your keyboard lacks by name or code and copies it."), AppGlyphs.Symbols, WelcomeSwitch.Symbols),
                SwitchRow("w3.tr", T("Translation"),
                    T("Translates a selection on your own local Ollama model; nothing goes to a cloud."), AppGlyphs.Translate, WelcomeSwitch.Translate),
                SwitchRow("w3.launch", T("Quick launch"),
                    T("Runs your programs and scripts from the menu of the icon near the clock."), AppGlyphs.QuickLaunch, WelcomeSwitch.QuickLaunch),
                SwitchRow("w3.ctx", T("CyrFlip's own context menu over the selected text"),
                    T("Opens CyrFlip's menu over a selection; the mouse is watched only while it is on."), AppGlyphs.Apps, WelcomeSwitch.ContextMenu),
                new InfoSetting("w3.hint", T("Click a name to open that feature’s settings.")) { Glyph = AppGlyphs.Info },
                new ActionSetting("w3.links", "")
                {
                    Commands = new[]
                    {
                        new KitCommand("w3.privacy", T("Privacy policy"), _ =>
                        {
                            try { Process.Start(new ProcessStartInfo("https://serzhyale.github.io/CyrFlip/privacy.html") { UseShellExecute = true })?.Dispose(); }
                            catch { }
                            return Task.CompletedTask;
                        }) { Glyph = AppGlyphs.Info },
                        new KitCommand("w3.trust", T("Installation and the SmartScreen warning"), _ =>
                        {
                            try { Process.Start(new ProcessStartInfo("https://serzhyale.github.io/CyrFlip/trust.html") { UseShellExecute = true })?.Dispose(); }
                            catch { }
                            return Task.CompletedTask;
                        }) { Glyph = AppGlyphs.Info },
                    },
                },
            };
            var step3 = new WizardStep("welcome.3", T("Optional features"), new[]
            {
                new SettingGroup("w3.group", "") { Collapsible = false, Rows = step3Rows },
            });

            // ---- Step 4: Where CyrFlip lives ----
            var step4Rows = new List<SettingBase>
            {
                new InfoSetting("w4.click", T("Click")) { Glyph = AppGlyphs.InputLanguage, Value = () => T("Switches the language") },
                new InfoSetting("w4.dbl", T("Double-click")) { Glyph = AppGlyphs.Settings, Value = () => T("Opens settings") },
                new InfoSetting("w4.rclick", T("Right-click")) { Glyph = AppGlyphs.Apps, Value = () => T("Opens the menu") },
                new InfoSetting("w4.win11", T("Windows 11 may hide a new icon behind the ^ arrow. Drag it out to keep it visible.")) { Glyph = AppGlyphs.Info },
            };
            if (facts.ShortcutsExist)
                step4Rows.Add(new InfoSetting("w4.shortcuts", T("CyrFlip shortcuts are available in Start or on the desktop.")) { Glyph = AppGlyphs.Apps });
            if (facts.Transient)
                step4Rows.Add(new InfoSetting("w4.transient", T("Unpack CyrFlip to a permanent folder first: a temporary folder will disappear, breaking startup and shortcuts.")) { Glyph = AppGlyphs.Info });
            if (!facts.Packaged)
            {
                step4Rows.Add(new BoolSetting("welcome.autostart", T("Start CyrFlip with Windows"))
                {
                    Glyph = AppGlyphs.Apps,
                    Read = autostartEnabled,
                    Write = _ => { },
                });
            }
            var step4 = new WizardStep("welcome.4", T("Where CyrFlip lives"), new[]
            {
                new SettingGroup("w4.group", "") { Collapsible = false, Rows = step4Rows.ToArray() },
            });

            return new WizardDialog(
                "welcome-dialog",
                "CyrFlip",
                new[] { step0, step1, step2, step3, step4 },
                (_, _) =>
                {
                    onOpenPage(SettingsPageKey.General);
                    return Task.FromResult(DraftResult.Applied);
                })
            {
                HelpSurface = "welcome-dialog",
                Width = DialogWidth.Wide,
                FinishCaption = T("Open settings"),
                Draft = draft,
            };
        }
    }
}
#endif
