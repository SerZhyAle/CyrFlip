#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Sza.UiKit.Dialogs;
using Sza.UiKit.Glyphs;
using Sza.UiKit.Model;
using CyrFlip.Modern.Host;

namespace CyrFlip.Modern.Ui
{
    internal static class HotkeySpecHelper
    {
        private static int _capturingDialogs;

        public static T Current<T>(DraftValues draft, string id, T initial)
            => draft.IsChanged(id) ? draft.Get<T>(id) : initial;

        public static void SetInlineCaptureSuspended(bool capturing)
        {
            if (capturing)
            {
                if (Interlocked.Increment(ref _capturingDialogs) > 0)
                    KeyboardHook.SuspendChords = true;
                return;
            }
            while (true)
            {
                int current = Volatile.Read(ref _capturingDialogs);
                if (current <= 0)
                {
                    KeyboardHook.SuspendChords = false;
                    return;
                }
                if (Interlocked.CompareExchange(ref _capturingDialogs, current - 1, current) == current)
                {
                    if (current - 1 <= 0)
                        KeyboardHook.SuspendChords = false;
                    return;
                }
            }
        }

        public static IDisposable SuspendChordsScope()
        {
            SetInlineCaptureSuspended(true);
            return new ChordSuspensionScope();
        }

        private sealed class ChordSuspensionScope : IDisposable
        {
            private int _disposed;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0)
                    return;
                SetInlineCaptureSuspended(false);
            }
        }

        public static string FormatKeyChord(KeyChord chord)
        {
            int vk = Hotkey.TriggerVk(chord.VirtualKey, chord.Extended);
            if (!HotkeyDialog.TryGetKeyName(vk, out string keyName))
                return "";
            var parts = new List<string>(4);
            if (chord.Control) parts.Add("Ctrl");
            if (chord.Shift) parts.Add("Shift");
            if (chord.Alt) parts.Add("Alt");
            parts.Add(keyName);
            return string.Join("+", parts);
        }

        public static string ValidateChord(string? chordText, string uiLanguage, bool allowEmpty)
        {
            string raw = (chordText ?? "").Trim();
            if (raw.Length == 0)
                return allowEmpty ? "" : Localization.Translate(uiLanguage, "Set a shortcut first.");
            if (!Hotkey.TryParse(raw, out Hotkey chord))
                return Localization.Format(uiLanguage, "The shortcut \"{0}\" was not recognized.", raw);
            return HotkeyRules.Describe(HotkeyRules.Check(chord), uiLanguage);
        }
    }

    internal static class HotkeyDialogSpec
    {
        internal const string DialogId = "hotkey-dialog";

        internal static EditorDialog Build(
            string currentHotkey,
            string title,
            string uiLanguage,
            Action<string>? onSaved = null)
        {
            string T(string en) => Localization.Translate(uiLanguage, en);
            var draft = new DraftValues();
            string initial = Hotkey.TryParse(currentHotkey, out _) ? currentHotkey : "";

            var shortcut = new ShortcutSetting("chord", T("New shortcut (a modifier is required):"))
            {
                Read = () => initial,
                Write = _ => { },
                Format = HotkeySpecHelper.FormatKeyChord,
                Check = s => HotkeySpecHelper.ValidateChord(s, uiLanguage, allowEmpty: false),
                Display = s => string.IsNullOrEmpty(s) ? T("Not assigned") : s,
            };

            var group = new SettingGroup("hotkey.capture", "")
            {
                Collapsible = false,
                ShowRowCount = false,
                Rows = new SettingBase[] { shortcut },
            };

            return new EditorDialog(DialogId, title, new[] { group }, (values, _) =>
            {
                string raw = (HotkeySpecHelper.Current(values, "chord", initial) ?? "").Trim();
                string err = HotkeySpecHelper.ValidateChord(raw, uiLanguage, allowEmpty: false);
                if (err.Length > 0)
                    return Task.FromResult(DraftResult.Refused(err, "chord"));
                onSaved?.Invoke(raw);
                return Task.FromResult(DraftResult.Applied);
            })
            {
                HelpSurface = DialogId,
                // The label, the key caps and "Assign.." share one row; the default width clips the button.
                Width = DialogWidth.Wide,
                SaveCaption = T("OK"),
                InitialFocus = "chord",
                Draft = draft,
                Validate = values =>
                {
                    string raw = (HotkeySpecHelper.Current(values, "chord", initial) ?? "").Trim();
                    string err = HotkeySpecHelper.ValidateChord(raw, uiLanguage, allowEmpty: false);
                    return err.Length > 0 ? DraftResult.Refused(err, "chord") : DraftResult.Applied;
                },
            };
        }

        public static string? Show(IntPtr ownerHandle, string currentHotkey, string title, string uiLanguage)
        {
            string? captured = null;
            EditorDialog dialog = Build(currentHotkey, title, uiLanguage, raw => captured = raw);

            KitBootstrap.Ensure(language: uiLanguage);
            using (HotkeySpecHelper.SuspendChordsScope())
            {
                DialogOutcome outcome = KitDialogs.Show(ownerHandle, dialog);
                return outcome.IsAffirmative ? captured : null;
            }
        }
    }

    internal static class LayoutConversionDialogSpec
    {
        internal const string DialogId = "layout-conversion-dialog";

        internal static (string SourceKlid, string TargetKlid) ResolveInitialPair(
            IReadOnlyList<ChoiceItem> items,
            LayoutConversionProfile? existing)
        {
            string first = items.Count > 0 ? items[0].Id : "";
            string? FirstDifferent(string other)
                => items.FirstOrDefault(i => !string.Equals(i.Id, other, StringComparison.OrdinalIgnoreCase))?.Id;

            string source = !string.IsNullOrEmpty(existing?.SourceKlid)
                ? existing!.SourceKlid
                : (!string.IsNullOrEmpty(existing?.TargetKlid) ? FirstDifferent(existing!.TargetKlid) ?? first : first);
            string target = !string.IsNullOrEmpty(existing?.TargetKlid)
                ? existing!.TargetKlid
                : FirstDifferent(source) ?? source;
            return (source, target);
        }

        internal static EditorDialog Build(
            List<InputLayouts.Installed> layouts,
            LayoutConversionProfile? existing,
            string uiLanguage,
            Action<LayoutConversionProfile?>? onSaved = null)
        {
            string T(string en) => Localization.Translate(uiLanguage, en);
            var items = new List<ChoiceItem>();
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (InputLayouts.Installed layout in layouts)
            {
                string label = layout.LanguageName + (layout.DisplayName.Length > 0 ? " - " + layout.DisplayName : "") + "  (" + layout.Klid + ")";
                items.Add(new ChoiceItem(layout.Klid, label));
                known.Add(layout.Klid);
            }

            void AddMissing(string? klid)
            {
                if (string.IsNullOrEmpty(klid) || known.Contains(klid!)) return;
                string code = WorldLayouts.CodeForKlid(klid!);
                string label = Localization.IsolateName(uiLanguage, code.Length > 0 ? code : klid!) + " " + T("(not installed)") + "  (" + klid + ")";
                items.Add(new ChoiceItem(klid!, label));
                known.Add(klid!);
            }

            AddMissing(existing?.SourceKlid);
            AddMissing(existing?.TargetKlid);

            (string initSource, string initTarget) = ResolveInitialPair(items, existing);
            string initHotkey = existing?.Hotkey ?? "";

            var draft = new DraftValues();
            ChoiceItem[] Choices() => items.ToArray();

            var sourceRow = new ChoiceSetting("source", T("From layout:"))
            {
                Style = ChoiceStyle.DropDown,
                Choices = Choices,
                Read = () => initSource,
                Write = _ => { },
            };
            var targetRow = new ChoiceSetting("target", T("To layout:"))
            {
                Style = ChoiceStyle.DropDown,
                Choices = Choices,
                Read = () => initTarget,
                Write = _ => { },
            };
            var hotkeyRow = new ShortcutSetting("chord", T("Hotkey:"))
            {
                Read = () => initHotkey,
                Write = _ => { },
                Format = HotkeySpecHelper.FormatKeyChord,
                Check = s => HotkeySpecHelper.ValidateChord(s, uiLanguage, allowEmpty: false),
                Display = s => string.IsNullOrEmpty(s) ? T("Not assigned") : s,
            };

            string title = T(existing == null ? "New layout conversion" : "Edit layout conversion");
            var group = new SettingGroup("conv.edit", "")
            {
                Collapsible = false,
                ShowRowCount = false,
                Rows = new SettingBase[] { sourceRow, targetRow, hotkeyRow },
            };

            DraftResult ValidateValues(DraftValues values)
            {
                string src = HotkeySpecHelper.Current(values, "source", initSource) ?? "";
                string dst = HotkeySpecHelper.Current(values, "target", initTarget) ?? "";
                string chord = (HotkeySpecHelper.Current(values, "chord", initHotkey) ?? "").Trim();

                if (!Hotkey.TryParse(chord, out _))
                    return DraftResult.Refused(T("Set a shortcut first."), "chord");
                string ruleError = HotkeySpecHelper.ValidateChord(chord, uiLanguage, allowEmpty: false);
                if (ruleError.Length > 0)
                    return DraftResult.Refused(ruleError, "chord");
                if (string.Equals(src, dst, StringComparison.OrdinalIgnoreCase))
                    return DraftResult.Refused(T("The source and target layouts must be different."), "target");
                return DraftResult.Applied;
            }

            return new EditorDialog(DialogId, title, new[] { group }, (values, _) =>
            {
                DraftResult check = ValidateValues(values);
                if (!ReferenceEquals(check, DraftResult.Applied))
                    return Task.FromResult(check);
                string src = HotkeySpecHelper.Current(values, "source", initSource) ?? "";
                string dst = HotkeySpecHelper.Current(values, "target", initTarget) ?? "";
                string chord = (HotkeySpecHelper.Current(values, "chord", initHotkey) ?? "").Trim();
                onSaved?.Invoke(new LayoutConversionProfile
                {
                    Id = existing?.Id ?? Guid.NewGuid().ToString("N"),
                    SourceKlid = src,
                    TargetKlid = dst,
                    Hotkey = chord,
                    Enabled = existing?.Enabled ?? true,
                });
                return Task.FromResult(DraftResult.Applied);
            })
            {
                HelpSurface = DialogId,
                Width = DialogWidth.Wide,
                SaveCaption = T("OK"),
                Draft = draft,
                Validate = ValidateValues,
            };
        }

        public static LayoutConversionProfile? Show(
            IntPtr ownerHandle,
            List<InputLayouts.Installed> layouts,
            LayoutConversionProfile? existing,
            string uiLanguage)
        {
            LayoutConversionProfile? result = null;
            EditorDialog dialog = Build(layouts, existing, uiLanguage, p => result = p);

            KitBootstrap.Ensure(language: uiLanguage);
            using (HotkeySpecHelper.SuspendChordsScope())
            {
                DialogOutcome outcome = KitDialogs.Show(ownerHandle, dialog);
                return outcome.IsAffirmative ? result : null;
            }
        }
    }

    internal static class TranslationDialogSpec
    {
        internal static EditorDialog Build(
            TranslationProfile? existing,
            string uiLanguage,
            string? model,
            bool isOpenAi = false,
            Action<TranslationProfile?>? onSaved = null)
        {
            string T(string en) => Localization.Translate(uiLanguage, en);
            var items = new List<ChoiceItem>
            {
                new ChoiceItem(TranslationLanguages.UiToken, TranslationLanguages.Label(TranslationLanguages.UiToken, uiLanguage)),
                new ChoiceItem(TranslationLanguages.ActiveToken, TranslationLanguages.Label(TranslationLanguages.ActiveToken, uiLanguage)),
            };
            var languages = new List<ChoiceItem>();
            foreach (string code in TranslationLanguages.AllCodes)
                languages.Add(new ChoiceItem(code, TranslationLanguages.Label(code, uiLanguage)));
            languages.Sort((a, b) => string.Compare(a.Text, b.Text, StringComparison.CurrentCultureIgnoreCase));
            items.AddRange(languages);

            string initCode = existing?.TargetLang ?? TranslationLanguages.UiToken;
            if (!string.IsNullOrEmpty(initCode) && !items.Any(i => string.Equals(i.Id, initCode, StringComparison.OrdinalIgnoreCase)))
                items.Add(new ChoiceItem(initCode, TranslationLanguages.Label(initCode, uiLanguage)));

            string initAction = TranslateActionKinds.Normalize(existing?.ActionKind);
            string initPreset = existing != null && existing.IsPrompt
                ? TranslationPromptPresets.NormalizeKey(existing.PresetKey)
                : TranslationPromptPresets.GrammarKey;
            string initLabel = existing?.Label ?? "";
            string initPrompt = existing?.CustomPrompt ?? "";
            string initHotkey = existing?.Hotkey ?? "";
            var draft = new DraftValues();

            bool IsPrompt() => TranslateActionKinds.IsPrompt(HotkeySpecHelper.Current(draft, "action", initAction));

            var actionRow = new ChoiceSetting("action", T("Action:"))
            {
                Style = ChoiceStyle.DropDown,
                Choices = () => new[]
                {
                    new ChoiceItem(TranslateActionKinds.Translate, T("Translate to language")),
                    new ChoiceItem(TranslateActionKinds.Prompt, T("Custom prompt")),
                },
                Read = () => initAction,
                Write = _ => { },
            };
            var targetRow = new ChoiceSetting("target", T("Translate into:"))
            {
                Style = ChoiceStyle.DropDown,
                VisibleWhen = () => !IsPrompt(),
                Choices = () => items.ToArray(),
                Read = () => initCode,
                Write = _ => { },
            };
            var coverageRow = new ActionSetting("coverage", "")
            {
                VisibleWhen = () => !IsPrompt() && !isOpenAi,
                Commands = new[]
                {
                    new KitCommand("open-model-page", T("Which languages the model knows is in its own description"), _ =>
                    {
                        OllamaManager.OpenModelPage(model);
                        return Task.CompletedTask;
                    }) { Glyph = AppGlyphs.Info },
                },
            };
            var presetRow = new ChoiceSetting("preset", T("Starter preset:"))
            {
                Style = ChoiceStyle.DropDown,
                VisibleWhen = IsPrompt,
                Choices = () => new[]
                {
                    new ChoiceItem(TranslationPromptPresets.GrammarKey, T("Fix grammar and spelling")),
                    new ChoiceItem(TranslationPromptPresets.SummarizeKey, T("Summarize briefly")),
                    new ChoiceItem(TranslationPromptPresets.ExplainKey, T("Explain simply")),
                    new ChoiceItem(TranslationPromptPresets.CustomKey, T("Write your own")),
                },
                Read = () => initPreset,
                Write = _ => { },
            };
            var labelRow = new TextSetting("label", T("Name (optional):"))
            {
                VisibleWhen = IsPrompt,
                Read = () => initLabel,
                Write = _ => { },
            };
            var promptRow = new TextSetting("prompt", T("Instruction:"))
            {
                VisibleWhen = IsPrompt,
                Lines = 4,
                MaxLength = 2000,
                Description = T("Leave empty to use the selected starter preset, or write your own instruction."),
                Read = () => initPrompt,
                Write = _ => { },
            };
            var hotkeyRow = new ShortcutSetting("chord", T("Hotkey:"))
            {
                Read = () => initHotkey,
                Write = _ => { },
                Format = HotkeySpecHelper.FormatKeyChord,
                Check = s => HotkeySpecHelper.ValidateChord(s, uiLanguage, allowEmpty: true),
                Clear = () => draft.SetValue("chord", ""),
                Display = s => string.IsNullOrEmpty(s) ? T("Not assigned") : s,
            };

            string title = T(existing == null ? "New translation direction" : "Edit the translation direction");
            var group = new SettingGroup("tr.edit", "")
            {
                Collapsible = false,
                ShowRowCount = false,
                Rows = new SettingBase[] { actionRow, targetRow, coverageRow, presetRow, labelRow, promptRow, hotkeyRow },
            };

            return new EditorDialog("translation-dialog", title, new[] { group }, (values, ct) =>
            {
                bool isPrompt = TranslateActionKinds.IsPrompt(HotkeySpecHelper.Current(values, "action", initAction));
                string chord = (HotkeySpecHelper.Current(values, "chord", initHotkey) ?? "").Trim();
                if (chord.Length > 0 && !Hotkey.TryParse(chord, out Hotkey _))
                {
                    return Task.FromResult(DraftResult.Refused(
                        Localization.Format(T, "The shortcut \"{0}\" was not recognized.", chord), "chord"));
                }
                if (chord.Length > 0)
                {
                    string ruleError = HotkeySpecHelper.ValidateChord(chord, uiLanguage, allowEmpty: true);
                    if (ruleError.Length > 0)
                        return Task.FromResult(DraftResult.Refused(ruleError, "chord"));
                }

                if (isPrompt)
                {
                    string presetKey = TranslationPromptPresets.NormalizeKey(HotkeySpecHelper.Current(values, "preset", initPreset));
                    string labelText = (HotkeySpecHelper.Current(values, "label", initLabel) ?? "").Trim();
                    string promptText = (HotkeySpecHelper.Current(values, "prompt", initPrompt) ?? "").Trim();
                    if (promptText.Length == 0 && !TranslationPromptPresets.TryGet(presetKey, out _))
                        return Task.FromResult(DraftResult.Refused(T("Enter an instruction for this prompt."), "prompt"));

                    onSaved?.Invoke(new TranslationProfile
                    {
                        Id = existing?.Id ?? Guid.NewGuid().ToString("N"),
                        TargetLang = existing?.TargetLang ?? TranslationLanguages.UiToken,
                        ActionKind = TranslateActionKinds.Prompt,
                        PresetKey = presetKey,
                        Label = labelText,
                        CustomPrompt = promptText,
                        Hotkey = chord,
                        Enabled = existing?.Enabled ?? true,
                    });
                    return Task.FromResult(DraftResult.Applied);
                }

                string targetLang = HotkeySpecHelper.Current(values, "target", initCode) ?? TranslationLanguages.UiToken;
                onSaved?.Invoke(new TranslationProfile
                {
                    Id = existing?.Id ?? Guid.NewGuid().ToString("N"),
                    TargetLang = targetLang,
                    ActionKind = TranslateActionKinds.Translate,
                    PresetKey = "",
                    Label = "",
                    CustomPrompt = "",
                    Hotkey = chord,
                    Enabled = existing?.Enabled ?? true,
                });
                return Task.FromResult(DraftResult.Applied);
            })
            {
                HelpSurface = "translation-dialog",
                Width = DialogWidth.Wide,
                SaveCaption = T("OK"),
                Draft = draft,
            };
        }

        public static TranslationProfile? Show(
            IntPtr ownerHandle,
            TranslationProfile? existing,
            string uiLanguage,
            string? model,
            bool isOpenAi = false)
        {
            TranslationProfile? result = null;
            EditorDialog dialog = Build(existing, uiLanguage, model, isOpenAi, p => result = p);

            KitBootstrap.Ensure(language: uiLanguage);
            using (HotkeySpecHelper.SuspendChordsScope())
            {
                DialogOutcome outcome = KitDialogs.Show(ownerHandle, dialog);
                return outcome.IsAffirmative ? result : null;
            }
        }
    }

    internal static class LauncherScenarioDialogSpec
    {
        internal const string DialogId = "launcher-scenario-dialog";

        internal static EditorDialog Build(
            LauncherScenario? existing,
            string uiLanguage,
            Func<Hotkey, bool>? chordIsFree,
            Action<LauncherScenario?>? onSaved = null)
        {
            string T(string en) => Localization.Translate(uiLanguage, en);
            LauncherScenario edited = existing?.Clone() ?? new LauncherScenario();
            string initType = edited.IsYtDlp ? "ytdlp" : "exec";
            string initName = edited.Name;
            string initPath = edited.IsYtDlp ? "" : edited.Path;
            string initArgs = edited.Arguments;
            string initWorkDir = edited.WorkingDirectory;
            bool initAdmin = edited.RunAsAdmin;
            string initYtOutput = edited.YtDlpOutputFolder;
            string initYtFormat = edited.YtDlpFormat;
            string initHotkey = edited.Hotkey;

            var draft = new DraftValues();
            bool IsYtDlp() => HotkeySpecHelper.Current(draft, "type", initType) == "ytdlp";

            var generalGroup = new SettingGroup("launcher.general", T("General"))
            {
                InitiallyOpen = true,
                ShowRowCount = false,
                Flow = GroupFlow.OneColumn,
                Rows = new SettingBase[]
                {
                    new ChoiceSetting("type", T("Type:"))
                    {
                        Style = ChoiceStyle.DropDown,
                        Choices = () => new[]
                        {
                            new ChoiceItem("exec", T("Program or script")),
                            new ChoiceItem("ytdlp", T("yt-dlp: download a link")),
                        },
                        Read = () => initType,
                        Write = _ => { },
                    },
                    new TextSetting("name", T("Name:"))
                    {
                        Read = () => initName,
                        Write = _ => { },
                    },
                },
            };

            var execGroup = new SettingGroup("launcher.exec", T("Program or script"))
            {
                InitiallyOpen = true,
                ShowRowCount = false,
                Flow = GroupFlow.OneColumn,
                VisibleWhen = () => !IsYtDlp(),
                Rows = new SettingBase[]
                {
                    new PathSetting("path", T("Path:"))
                    {
                        PathKind = PathKind.File,
                        Filter = "*.exe;*.bat;*.cmd;*.ps1;*.py;*.vbs|*.exe;*.bat;*.cmd;*.ps1;*.py;*.vbs|*.*|*.*",
                        Read = () => initPath,
                        Write = _ => { },
                    },
                    new TextSetting("args", T("Arguments:"))
                    {
                        Read = () => initArgs,
                        Write = _ => { },
                        LtrValue = true,
                    },
                    new PathSetting("workdir", T("Working folder:"))
                    {
                        PathKind = PathKind.Folder,
                        Read = () => initWorkDir,
                        Write = _ => { },
                    },
                    new BoolSetting("admin", T("Run as administrator"))
                    {
                        Read = () => initAdmin,
                        Write = _ => { },
                    },
                },
            };

            var ytGroup = new SettingGroup("launcher.ytdlp", T("yt-dlp: download a link"))
            {
                InitiallyOpen = true,
                ShowRowCount = false,
                Flow = GroupFlow.OneColumn,
                VisibleWhen = IsYtDlp,
                Rows = new SettingBase[]
                {
                    new PathSetting("ytoutput", T("Download folder (empty = Downloads):"))
                    {
                        PathKind = PathKind.Folder,
                        Read = () => initYtOutput,
                        Write = _ => { },
                    },
                    new TextSetting("ytformat", T("Extra yt-dlp options:"))
                    {
                        Read = () => initYtFormat,
                        Write = _ => { },
                        LtrValue = true,
                    },
                    new InfoSetting("ytwarning", "")
                    {
                        Value = () =>
                        {
                            string fmt = HotkeySpecHelper.Current(draft, "ytformat", initYtFormat) ?? "";
                            return LauncherExecution.IsValidYtDlpFormat(fmt)
                                ? ""
                                : T("These parameters will not be passed to yt-dlp: only Latin letters, digits, spaces and the characters + / [ ] < > = * . _ , - are allowed");
                        },
                        Tone = () => Tone.Danger,
                        VisibleWhen = () => !LauncherExecution.IsValidYtDlpFormat(HotkeySpecHelper.Current(draft, "ytformat", initYtFormat) ?? ""),
                    },
                    new InfoSetting("ytnote", "")
                    {
                        Value = () => T("The link is asked for on every run. The yt-dlp program must be available on PATH."),
                    },
                },
            };

            var hotkeyGroup = new SettingGroup("launcher.hotkey", T("Shortcut"))
            {
                InitiallyOpen = true,
                ShowRowCount = false,
                Flow = GroupFlow.OneColumn,
                Rows = new SettingBase[]
                {
                    new ShortcutSetting("chord", "")
                    {
                        Read = () => initHotkey,
                        Write = _ => { },
                        Format = HotkeySpecHelper.FormatKeyChord,
                        Check = s => HotkeySpecHelper.ValidateChord(s, uiLanguage, allowEmpty: true),
                        Clear = () => draft.SetValue("chord", ""),
                        Display = s => string.IsNullOrEmpty(s) ? T("Not assigned") : s,
                    },
                },
            };

            string title = T(existing == null ? "New scenario" : "Edit scenario");

            return new EditorDialog(DialogId, title,
                new[] { generalGroup, execGroup, ytGroup, hotkeyGroup },
                (values, _) =>
                {
                    string name = (HotkeySpecHelper.Current(values, "name", initName) ?? "").Trim();
                    if (name.Length == 0)
                        return Task.FromResult(DraftResult.Refused(T("Enter a scenario name."), "name"));

                    bool ytdlp = HotkeySpecHelper.Current(values, "type", initType) == "ytdlp";
                    string chordRaw = (HotkeySpecHelper.Current(values, "chord", initHotkey) ?? "").Trim();
                    string canonicalChord = Hotkey.TryParse(chordRaw, out Hotkey scenarioChord) ? scenarioChord.Display : "";
                    if (canonicalChord.Length > 0 && chordIsFree != null && !chordIsFree(scenarioChord))
                        return Task.FromResult(DraftResult.Refused(T("Hotkey:"), "chord"));

                    edited.Name = name;
                    edited.Hotkey = canonicalChord;
                    if (ytdlp)
                    {
                        edited.Type = LauncherScenarioType.YtDlp;
                        edited.Path = "yt-dlp";
                        edited.Arguments = string.Empty;
                        edited.WorkingDirectory = string.Empty;
                        edited.RunAsAdmin = false;
                        edited.YtDlpOutputFolder = (HotkeySpecHelper.Current(values, "ytoutput", initYtOutput) ?? "").Trim();
                        edited.YtDlpFormat = (HotkeySpecHelper.Current(values, "ytformat", initYtFormat) ?? "").Trim();
                    }
                    else
                    {
                        string path = (HotkeySpecHelper.Current(values, "path", initPath) ?? "").Trim();
                        if (path.Length == 0)
                            return Task.FromResult(DraftResult.Refused(T("Enter the path to a program or script."), "path"));
                        edited.Type = LauncherScenarioType.Executable;
                        edited.Path = path;
                        edited.Arguments = (HotkeySpecHelper.Current(values, "args", initArgs) ?? "").Trim();
                        edited.WorkingDirectory = (HotkeySpecHelper.Current(values, "workdir", initWorkDir) ?? "").Trim();
                        edited.RunAsAdmin = HotkeySpecHelper.Current(values, "admin", initAdmin);
                        edited.YtDlpOutputFolder = string.Empty;
                        edited.YtDlpFormat = string.Empty;
                    }

                    onSaved?.Invoke(edited);
                    return Task.FromResult(DraftResult.Applied);
                })
            {
                HelpSurface = DialogId,
                Width = DialogWidth.Wide,
                Flow = GroupFlow.OneColumn,
                SaveCaption = T("OK"),
                Draft = draft,
            };
        }

        public static LauncherScenario? Show(
            IntPtr ownerHandle,
            LauncherScenario? existing,
            string uiLanguage,
            Func<Hotkey, bool>? chordIsFree)
        {
            LauncherScenario? result = null;
            EditorDialog dialog = Build(existing, uiLanguage, chordIsFree, s => result = s);

            KitBootstrap.Ensure(language: uiLanguage);
            using (HotkeySpecHelper.SuspendChordsScope())
            {
                DialogOutcome outcome = KitDialogs.Show(ownerHandle, dialog);
                return outcome.IsAffirmative ? result : null;
            }
        }
    }

    internal static class ExchangeExportDialogSpec
    {
        internal const string DialogId = "exchange-export-dialog";

        internal static EditorDialog Build(
            string language,
            bool notesAvailable,
            bool notesWarningOff,
            DraftValues? draft = null,
            bool historyEnabled = true)
        {
            string T(string en) => Localization.Translate(language, en);
            draft ??= new DraftValues();

            bool initNotes = notesAvailable;
            bool initPinned = historyEnabled;
            bool initRest = false;
            string initScope = "0";
            bool initNoWarn = notesWarningOff;

            bool CurrentNotes() => notesAvailable && HotkeySpecHelper.Current(draft, "notes", initNotes);
            bool CurrentPinned() => HotkeySpecHelper.Current(draft, "pinned", initPinned);
            bool CurrentRest() => HotkeySpecHelper.Current(draft, "rest", initRest);
            bool AnyHistory() => CurrentPinned() || CurrentRest();
            bool AnySelected() => CurrentNotes() || AnyHistory();

            var group = new SettingGroup("export.options", "")
            {
                Collapsible = false,
                ShowRowCount = false,
                Flow = GroupFlow.OneColumn,
                Rows = new SettingBase[]
                {
                    new InfoSetting("intro", "")
                    {
                        Value = () => T("One open text file: you can read it in any editor or on a phone and import it into CyrFlip on another computer. CyrFlip does not send it anywhere."),
                    },
                    new BoolSetting("notes", T("Quick notes"))
                    {
                        Read = () => initNotes,
                        Write = _ => { },
                        EnabledWhen = () => notesAvailable,
                    },
                    new BoolSetting("pinned", T("Pinned history items"))
                    {
                        Read = () => initPinned,
                        Write = _ => { },
                    },
                    new BoolSetting("rest", T("The rest of the clipboard history"))
                    {
                        Read = () => initRest,
                        Write = _ => { },
                    },
                    new ChoiceSetting("scope", T("History scope"))
                    {
                        Style = ChoiceStyle.DropDown,
                        Choices = () => new[]
                        {
                            new ChoiceItem("0", T("last 50")),
                            new ChoiceItem("1", T("last 100")),
                            new ChoiceItem("2", T("last 7 days")),
                            new ChoiceItem("3", T("entire history")),
                        },
                        Read = () => initScope,
                        Write = _ => { },
                        EnabledWhen = CurrentRest,
                    },
                    new InfoSetting("warning", "")
                    {
                        Value = () => T("The file will be ordinary unencrypted text. Do not send it over insecure channels, and delete it after the transfer if you no longer need it."),
                        Tone = () => Tone.Warning,
                        VisibleWhen = () => AnyHistory() || (CurrentNotes() && !HotkeySpecHelper.Current(draft, "nowarn", initNoWarn)),
                    },
                    new BoolSetting("nowarn", T("Don't warn again for notes"))
                    {
                        Read = () => initNoWarn,
                        Write = _ => { },
                        VisibleWhen = () => CurrentNotes() && !AnyHistory(),
                    },
                },
            };

            return new EditorDialog(DialogId, T("Export to exchange file"), new[] { group }, (_, _) =>
            {
                if (!AnySelected())
                    return Task.FromResult(DraftResult.Refused(T("Nothing selected"), "notes"));
                return Task.FromResult(DraftResult.Applied);
            })
            {
                HelpSurface = DialogId,
                Width = DialogWidth.Medium,
                Flow = GroupFlow.OneColumn,
                SaveCaption = T("Export..."),
                Draft = draft,
                Validate = _ => AnySelected()
                    ? DraftResult.Applied
                    : DraftResult.Refused(T("Nothing selected"), "notes"),
            };
        }

        public static bool Show(
            IntPtr ownerHandle,
            string language,
            bool notesAvailable,
            bool notesWarningOff,
            out bool includeNotes,
            out bool includePinned,
            out bool includeRest,
            out ExchangeHistoryScope scope,
            out bool outNotesWarningOff,
            bool historyEnabled = true)
        {
            var draft = new DraftValues();
            EditorDialog dialog = Build(language, notesAvailable, notesWarningOff, draft, historyEnabled);

            KitBootstrap.Ensure(language: language);
            DialogOutcome outcome = KitDialogs.Show(ownerHandle, dialog);

            includeNotes = notesAvailable && HotkeySpecHelper.Current(draft, "notes", notesAvailable);
            includePinned = HotkeySpecHelper.Current(draft, "pinned", historyEnabled);
            includeRest = HotkeySpecHelper.Current(draft, "rest", false);
            int scopeIdx = int.TryParse(HotkeySpecHelper.Current(draft, "scope", "0"), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out int parsed) ? Math.Max(0, Math.Min(3, parsed)) : 0;
            scope = (ExchangeHistoryScope)scopeIdx;
            outNotesWarningOff = HotkeySpecHelper.Current(draft, "nowarn", notesWarningOff);
            return outcome.IsAffirmative;
        }
    }

    internal static class ExchangeAccountDialogSpec
    {
        internal static EditorDialog Build(
            IntPtr ownerHandle,
            string uiLanguage,
            IReadOnlyList<ExchangeAccountEntry> others,
            ExchangeAccountEntry? existing,
            bool declareSchedule = false,
            Action<ExchangeAccountEntry?>? onSaved = null,
            IExchangeTransport? transport = null)
        {
            const string MethodPassword = "password";
            const string MethodPairingCode = "code";
            string T(string s) => Localization.Translate(uiLanguage, s);
            var draft = new DraftValues();
            string initialDeviceName = ExchangeDeviceName.ResolveForEnroll("", existing, Environment.MachineName);
            bool IsPairingCode(DraftValues values) =>
                string.Equals(HotkeySpecHelper.Current(values, "method", MethodPassword), MethodPairingCode, StringComparison.Ordinal);

            ExchangeConnectionParse? parsed = null;
            ExchangePin acceptedPin = ExchangePin.None;
            bool pinDecided = false;
            string lastConn = "";
            string lastMethod = MethodPassword;
            string destinationText = "";
            string labelHintText = "";
            string problemText = "";
            string detailsText = "";
            IReadOnlyList<string> ladder = Array.Empty<string>();
            int ladderAt = 0;

            void UpdateDestination()
            {
                if (parsed == null || !parsed.Ok)
                {
                    destinationText = "";
                    return;
                }
                string key = IsPairingCode(draft) ? "The pairing code will go to {0}." : "The password will go to {0}.";
                destinationText = Localization.Format(T, key,
                    TrafficLightAddress.JoinHostPort(parsed.Host, parsed.Port));
            }

            string ReasonText(ExchangeConnectionParse parse)
            {
                if (parse.Reason == "newer-major") return T(ExchangeMessages.UnsupportedFormatText);
                if (parse.Reason == "not-a-string")
                    return parse.Looks.Length > 0
                        ? T("This is not a server connection string.")
                        : T("This is not a connection string. Paste the one the server's host gave you.");
                return T("This connection string is damaged or incomplete. Ask whoever runs the server for a new one.");
            }

            void SetProblem(string? code, string? host = null, string? extra = null)
            {
                ladder = Array.Empty<string>();
                ladderAt = 0;
                if (code == null)
                {
                    problemText = "";
                    detailsText = "";
                    return;
                }
                ExchangeMessage m = ExchangeMessages.Describe(code, ExchangeContext.Enroll, T);
                problemText = m.Text;
                detailsText = Localization.Format(T, "Details: {0}", m.Details) + (extra != null ? "\n" + extra : "");
                if (m.StepId.Length > 0)
                {
                    ladder = ExchangeMessages.Ladder(m.StepId,
                        ExchangeMessages.IsOwnNetwork(host ?? existing?.Host ?? parsed?.Host ?? ""));
                }
            }

            draft.Changed += (_, _) =>
            {
                string currentMethod = IsPairingCode(draft) ? MethodPairingCode : MethodPassword;
                bool methodChanged = !string.Equals(currentMethod, lastMethod, StringComparison.Ordinal);
                if (methodChanged)
                {
                    lastMethod = currentMethod;
                    if (existing != null || parsed == null || parsed.Ok)
                        SetProblem(null);
                }

                bool connChanged = false;
                if (existing == null)
                {
                    string raw = HotkeySpecHelper.Current(draft, "conn", "") ?? "";
                    if (!string.Equals(raw, lastConn, StringComparison.Ordinal))
                    {
                        connChanged = true;
                        lastConn = raw;
                        pinDecided = false;
                        acceptedPin = ExchangePin.None;
                        SetProblem(null);

                        if (raw.Trim().Length == 0)
                        {
                            parsed = null;
                            destinationText = "";
                            labelHintText = "";
                        }
                        else
                        {
                            parsed = ExchangeConnectionString.Parse(raw, keepLoginHint: true);
                            if (!parsed.Ok)
                            {
                                destinationText = "";
                                labelHintText = "";
                                problemText = ReasonText(parsed);
                                detailsText = "";
                            }
                            else
                            {
                                UpdateDestination();
                                labelHintText = parsed.Name.Length > 0
                                    ? Localization.Format(T, "Label in the string (not verified): {0}", parsed.Name)
                                    : "";
                                if (parsed.LoginHint.Length > 0 && string.IsNullOrEmpty(HotkeySpecHelper.Current(draft, "login", "")))
                                {
                                    draft.SetValue("login", parsed.LoginHint);
                                    RefreshEditorView(draft);
                                }
                            }
                        }
                    }
                }

                if (methodChanged)
                {
                    if (existing == null && !connChanged) UpdateDestination();
                    RefreshEditorView(draft);
                }
            };

            string introText = existing != null
                ? T("Type the password of this account. CyrFlip keeps no password, only a key from the server.")
                : T("CyrFlip only signs in to an existing account. To get one, ask whoever runs the server for an invitation.")
                  + "\n" + T("Paste the connection string or the text of its QR code.");

            var rows = new List<SettingBase>
            {
                new CustomSetting("intro", "")
                {
                    Create = () =>
                    {
                        FrameworkElement intro = BuildIntro(introText, T(ExchangeMark.TermKey));
                        if (existing == null)
                            CommitConnectionAsTyped(intro, draft);
                        return intro;
                    },
                },
            };

            if (existing == null)
            {
                rows.Add(new TextSetting("conn", T("Connection string or QR text:"))
                {
                    Read = () => "",
                    Write = _ => { },
                    LtrValue = true,
                });
                rows.Add(new InfoSetting("dest", "")
                {
                    Value = () => destinationText,
                    VisibleWhen = () => destinationText.Length > 0,
                });
                rows.Add(new InfoSetting("labelhint", "")
                {
                    Value = () => labelHintText,
                    VisibleWhen = () => labelHintText.Length > 0,
                });
                rows.Add(new TextSetting("login", T("Login:"))
                {
                    Read = () => "",
                    Write = _ => { },
                    LtrValue = true,
                });
            }
            else
            {
                ExchangeMessage reason = ExchangeMessages.SignInReason(existing, T, declareSchedule);
                rows.Add(new InfoSetting("server", T("Server:"))
                {
                    Value = () => existing.Address,
                    LtrValue = true,
                    IsData = true,
                });
                rows.Add(new InfoSetting("reauth-why", "")
                {
                    Value = () => reason.Text,
                });
                rows.Add(new InfoSetting("login-ro", T("Login:"))
                {
                    Value = () => existing.Login,
                    LtrValue = true,
                    IsData = true,
                });
            }

            rows.Add(new TextSetting("deviceName", T("Device name:"))
            {
                MaxLength = ExchangeClient.MaxDeviceNameChars,
                Read = () => initialDeviceName,
                Write = _ => { },
            });
            rows.Add(new ChoiceSetting("method", T("Sign-in method:"))
            {
                Style = ChoiceStyle.DropDown,
                Choices = () => new[]
                {
                    new ChoiceItem(MethodPassword, T("Password")),
                    new ChoiceItem(MethodPairingCode, T("Pairing code")),
                },
                Read = () => MethodPassword,
                Write = _ => { },
            });
            rows.Add(new SecretSetting("password", T("Password:"))
            {
                HasValue = () => false,
                Write = _ => { },
                Clear = () => { },
                VisibleWhen = () => !IsPairingCode(draft),
            });
            rows.Add(new SecretSetting("pairingCode", T("Pairing code:"))
            {
                HasValue = () => false,
                Write = _ => { },
                Clear = () => { },
                VisibleWhen = () => IsPairingCode(draft),
            });
            rows.Add(new InfoSetting("problem", "")
            {
                Value = () => problemText,
                Tone = () => Tone.Danger,
                VisibleWhen = () => problemText.Length > 0,
            });
            rows.Add(new InfoSetting("details", "")
            {
                Value = () => detailsText,
                VisibleWhen = () => detailsText.Length > 0,
            });
            // Shown only after a failure that has further steps to walk (CYRFLP-0448).
            rows.Add(new ActionSetting("next-step", "")
            {
                VisibleWhen = () => ladder.Count >= 2,
                Commands = new[]
                {
                    new KitCommand("next-step", T("Another thing to try"), _ =>
                    {
                        if (ladder.Count >= 2)
                        {
                            ladderAt = (ladderAt + 1) % ladder.Count;
                            int cut = problemText.IndexOf('\n');
                            string head = cut >= 0 ? problemText.Substring(0, cut) : problemText;
                            problemText = head + "\n" + T(ExchangeMessages.StepText(ladder[ladderAt]));
                            RefreshEditorView(draft);
                        }
                        return Task.CompletedTask;
                    }),
                },
            });

            string title = T(existing != null ? "Sign in again" : "Add an account on an exchange server");
            var group = new SettingGroup("exchange.account", "")
            {
                Collapsible = false,
                ShowRowCount = false,
                Rows = rows.ToArray(),
            };

            bool ConfirmFingerprint(string fingerprint)
            {
                string msg = T("Windows does not recognize the certificate of this server. A server of your own usually has one it made itself.")
                    + "\n\n" + Localization.Format(T, "Its fingerprint is:\n\n{0}", fingerprint)
                    + "\n\n" + T("Compare it with the fingerprint the host of the server gave you. Trust this server?");
                return ConfirmDialogSpec.Show(ownerHandle, uiLanguage, msg, 4, 48, danger: true) == "yes";
            }

            return new EditorDialog("exchange-account-dialog", title, new[] { group }, async (values, ct) =>
            {
                SetProblem(null);
                string login = existing != null ? existing.Login : (HotkeySpecHelper.Current(values, "login", "") ?? "").Trim();
                bool usePairingCode = IsPairingCode(values);
                string secretRowId = usePairingCode ? "pairingCode" : "password";
                string password = usePairingCode ? "" : KitBootstrap.UnprotectSecret(values.TakeSecret("password"));
                string pairingCode = usePairingCode ? KitBootstrap.UnprotectSecret(values.TakeSecret("pairingCode")).Trim() : "";
                values.TakeSecret(usePairingCode ? "password" : "pairingCode")?.Dispose();
                try
                {
                    if (existing == null && (parsed == null || !parsed.Ok))
                    {
                        problemText = parsed != null
                            ? ReasonText(parsed)
                            : T("This is not a connection string. Paste the one the server's host gave you.");
                        detailsText = "";
                        return DraftResult.Refused(problemText, "conn");
                    }
                    if (login.Length == 0 || (usePairingCode ? pairingCode.Length == 0 : password.Length == 0))
                    {
                        SetProblem(ExchangeCodes.EmptyCredential);
                        return DraftResult.Refused(problemText, login.Length == 0 && existing == null ? "login" : secretRowId);
                    }

                    string host = existing != null ? existing.Host : parsed!.Host;
                    int port = existing != null ? existing.Port : parsed!.Port;
                    var client = new ExchangeClient(transport);

                    ExchangePin pin = existing != null
                        ? existing.Pin
                        : (pinDecided ? acceptedPin : new ExchangePin(parsed!.Fingerprint, ""));

                    if (existing == null && !pinDecided)
                    {
                        ExchangeOutcome<ExchangeTrustResult> probe = await client.ProbeAsync(host, port, pin, ct).ConfigureAwait(true);
                        if (!probe.Ok)
                        {
                            SetProblem(probe.Code, host);
                            return DraftResult.Refused(problemText, "conn");
                        }
                        ExchangeTrustResult trust = probe.Value!;
                        switch (trust.Kind)
                        {
                            case ExchangeTrustKind.Platform:
                                pin = ExchangePin.None;
                                break;
                            case ExchangeTrustKind.PinMatched:
                            case ExchangeTrustKind.PinRenewed:
                                pin = new ExchangePin(trust.ObservedLeaf, trust.ObservedKey);
                                break;
                            case ExchangeTrustKind.Changed:
                                SetProblem(ExchangeEnrollment.PinMismatchCode(others, existing, host, port), host,
                                    Localization.Format(T, "Pinned: {0}\nThe server presents: {1}", pin.Leaf, trust.ObservedLeaf));
                                return DraftResult.Refused(problemText, "conn");
                            default:
                                if (!ConfirmFingerprint(trust.ObservedLeaf))
                                {
                                    SetProblem(ExchangeCodes.CertificateChanged, host);
                                    return DraftResult.Refused(problemText, "conn");
                                }
                                pin = new ExchangePin(trust.ObservedLeaf, trust.ObservedKey);
                                break;
                        }
                        acceptedPin = pin;
                        pinDecided = true;
                    }

                    ExchangeAccountEntry? same = existing ?? ExchangeEnrollment.FindSameIdentity(others, host, port, login);
                    ExchangeOutcome<ExchangeAccountEntry> joined = await ExchangeEnrollment.JoinAsync(client, new ExchangeJoinRequest
                    {
                        Host = host,
                        Port = port,
                        Pin = pin,
                        Login = login,
                        Password = password,
                        PairingCode = pairingCode,
                        DisplayName = parsed?.Name ?? "",
                        DeviceName = ExchangeDeviceName.NormalizeUserName(
                            HotkeySpecHelper.Current(values, "deviceName", initialDeviceName)),
                        DeclareSchedule = declareSchedule,
                    }, same, ct).ConfigureAwait(true);

                    if (!joined.Ok)
                    {
                        if (joined.Trust != null && joined.Trust.Kind == ExchangeTrustKind.Changed)
                        {
                            string code = joined.Code == ExchangeCodes.CertificateChanged
                                ? ExchangeEnrollment.PinMismatchCode(others, existing, host, port)
                                : joined.Code;
                            SetProblem(code, host, Localization.Format(T, "Pinned: {0}\nThe server presents: {1}", pin.Leaf, joined.Trust.ObservedLeaf));
                        }
                        else
                            SetProblem(joined.Code, host);
                        return DraftResult.Refused(problemText, secretRowId);
                    }

                    onSaved?.Invoke(joined.Value);
                    return DraftResult.Applied;
                }
                catch (OperationCanceledException)
                {
                    return DraftResult.Refused(T("Cancel"), secretRowId);
                }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    ExchangeClipboardLog.Fault("enroll-failed", ex);
                    SetProblem(ExchangeCodes.Unanswered);
                    return DraftResult.Refused(problemText, secretRowId);
                }
                finally
                {
                    password = string.Empty;
                    pairingCode = string.Empty;
                }
            })
            {
                HelpSurface = "exchange-account-dialog",
                Width = DialogWidth.Medium,
                SaveCaption = T(existing != null ? "Sign in" : "Add"),
                InitialFocus = existing != null ? "password" : "conn",
                Draft = draft,
            };
        }

        // The server's mark stands at the top of the body, beside the intro (EXCHANGE-MARK rule 8 (a)). The kit's
        // HeaderMark would draw it in a header band that repeats the window caption as a heading (CYRFLP-0448).
        private static FrameworkElement BuildIntro(string text, string markName)
        {
            var mark = new KitGlyph
            {
                GlyphId = "CyrFlip.exchange-mark.mark-32.png",
                Side = 32,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 0, 10, 0),
            };
            mark.SetResourceReference(KitGlyph.InkProperty, "Theme.TextPrimary");
            AutomationProperties.SetName(mark, markName);
            var body = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
            body.SetResourceReference(TextBlock.ForegroundProperty, "Theme.TextPrimary");

            var panel = new DockPanel();
            DockPanel.SetDock(mark, Dock.Left);
            panel.Children.Add(mark);
            panel.Children.Add(body);
            return panel;
        }

        // The kit commits a text row on Enter or focus loss only, so a pasted connection string would name no
        // destination until the field is left (CYRFLP-0448). Commit it through the row's own path on every change.
        private static void CommitConnectionAsTyped(FrameworkElement anchor, DraftValues draft)
        {
            TextChangedEventHandler changed = (_, e) =>
            {
                if (e.OriginalSource is not TextBox box || AutomationProperties.GetAutomationId(box) != "conn")
                    return;
                box.Dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(() =>
                {
                    object? row = box.DataContext;
                    row?.GetType().GetMethod("CommitEdit", Type.EmptyTypes)?.Invoke(row, null);
                    RefreshEditorView(draft);
                }));
            };
            anchor.Loaded += (_, _) =>
            {
                Window? window = Window.GetWindow(anchor);
                window?.RemoveHandler(TextBoxBase.TextChangedEvent, changed);
                window?.AddHandler(TextBoxBase.TextChangedEvent, changed);
            };
        }

        private static void RefreshEditorView(DraftValues draft)
        {
            // Sza.UiKit's EditorView.OnDraftChanged updates answers/commands but does not refresh TextRowModel
            // after programmatic draft.SetValue calls, so refresh once Commit finishes (CYRFLP-0444).
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(() =>
            {
                if (typeof(DraftValues)
                        .GetField("ChangedEvent", BindingFlags.Instance | BindingFlags.NonPublic)
                        ?.GetValue(draft) is not Delegate changed)
                    return;
                foreach (Delegate handler in changed.GetInvocationList())
                {
                    object? target = handler.Target;
                    if (target == null || target.GetType().FullName != "Sza.UiKit.Dialogs.EditorView")
                        continue;
                    target.GetType()
                        .GetMethod("RefreshRows", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                        ?.Invoke(target, null);
                    return;
                }
            }));
        }

        public static ExchangeAccountEntry? Show(
            IntPtr ownerHandle,
            string uiLanguage,
            IReadOnlyList<ExchangeAccountEntry> others,
            ExchangeAccountEntry? existing,
            bool declareSchedule = false)
        {
            ExchangeAccountEntry? resultEntry = null;
            EditorDialog dialog = Build(ownerHandle, uiLanguage, others, existing, declareSchedule, e => resultEntry = e);

            KitBootstrap.Ensure(language: uiLanguage);
            DialogOutcome outcome = KitDialogs.Show(ownerHandle, dialog);
            return outcome.IsAffirmative ? resultEntry : null;
        }
    }

    internal static class TrafficLightQuickAddDialogSpec
    {
        internal static EditorDialog Build(
            string uiLanguage,
            Func<IReadOnlyCollection<TrafficLightTarget>> existing,
            TrafficLightProbeSet probes,
            string address,
            string label,
            Action<List<TrafficLightTarget>?>? onSaved = null)
        {
            string T(string en) => Localization.Translate(uiLanguage, en);
            var draft = new DraftValues();
            string initAddress = address ?? "";
            string initLabel = label ?? "";

            string StatusText(QuickAddEvaluation e)
            {
                string head = e.Verdict switch
                {
                    QuickAddVerdict.Ready => e.Plan.Targets.Count == 1
                        ? Localization.Format(T, "Recognized: {0}.", TrafficLightText.KindWord(e.Plan.Targets[0].Kind, T))
                        : Localization.Format(T, "Targets added: {0}.", e.Plan.Targets.Count),
                    QuickAddVerdict.NotRecognized => T("Not recognized: enter a host, a site address, a folder or a drive."),
                    QuickAddVerdict.Duplicate => T("These targets are already on the board."),
                    QuickAddVerdict.TooMany => Localization.Format(T, "The board holds at most {0} targets.", TrafficLightTargetList.MaxTargets),
                    _ => "",
                };
                if (e.Notes.Count == 0) return head;
                return head.Length == 0 ? string.Join(" ", e.Notes) : head + " " + string.Join(" ", e.Notes);
            }

            QuickAddEvaluation EvaluateCurrent(DraftValues values)
            {
                string addr = HotkeySpecHelper.Current(values, "address", initAddress) ?? "";
                string lbl = HotkeySpecHelper.Current(values, "label", initLabel) ?? "";
                return TrafficLightQuickAdd.Evaluate(addr, lbl, existing(), T);
            }

            var group = new SettingGroup("tl.quickadd", "")
            {
                Collapsible = false,
                ShowRowCount = false,
                Rows = new SettingBase[]
                {
                    new InfoSetting("hint", "")
                    {
                        Value = () => T("Type an address, name, folder or drive; CyrFlip works out what it is."),
                    },
                    new TextSetting("address", T("Address:"))
                    {
                        Read = () => initAddress,
                        Write = _ => { },
                        LtrValue = true,
                    },
                    new TextSetting("label", T("Label:"))
                    {
                        Read = () => initLabel,
                        Write = _ => { },
                        MaxLength = TrafficLightTargetList.MaxLabelLength,
                    },
                    new InfoSetting("status", "")
                    {
                        Value = () => StatusText(EvaluateCurrent(draft)),
                    },
                    new InfoSetting("more", "")
                    {
                        Value = () => T("Other options are on the settings page (the pencil button on the board)."),
                    },
                },
            };

            return new EditorDialog("traffic-light-quick-add-dialog", T("New target"), new[] { group }, async (values, ct) =>
            {
                QuickAddEvaluation eval = EvaluateCurrent(values);
                if (eval.Verdict != QuickAddVerdict.Ready)
                    return DraftResult.Refused(StatusText(eval), "address");

                SmartAddPlan plan = eval.Plan;
                if (plan.MachineIds.Count > 0)
                {
                    try
                    {
                        for (int i = 0; i < plan.Targets.Count; i++)
                        {
                            if (!plan.MachineIds.Contains(plan.Targets[i].Id)) continue;
                            TrafficLightTarget resolved = await TrafficLightSmartAdd.ResolveMachineAsync(plan.Targets[i], probes, ct)
                                .ConfigureAwait(true);
                            resolved.Id = plan.Targets[i].Id;
                            resolved.Ordinal = plan.Targets[i].Ordinal;
                            resolved.Label = plan.Targets[i].Label;
                            plan.Targets[i] = resolved;
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        // Skipped: keep recognized ping target.
                    }
                }
                onSaved?.Invoke(new List<TrafficLightTarget>(plan.Targets));
                return DraftResult.Applied;
            })
            {
                HelpSurface = "traffic-light-quick-add-dialog",
                Width = DialogWidth.Medium,
                SaveCaption = T("Add"),
                InitialFocus = "address",
                Draft = draft,
                Validate = values =>
                {
                    QuickAddEvaluation eval = EvaluateCurrent(values);
                    return eval.Verdict == QuickAddVerdict.Ready
                        ? DraftResult.Applied
                        : DraftResult.Refused(StatusText(eval), "address");
                },
            };
        }

        public static List<TrafficLightTarget>? Show(
            IntPtr ownerHandle,
            string uiLanguage,
            Func<IReadOnlyCollection<TrafficLightTarget>> existing,
            TrafficLightProbeSet probes,
            string address,
            string label)
        {
            List<TrafficLightTarget>? result = null;
            EditorDialog dialog = Build(uiLanguage, existing, probes, address, label, list => result = list);

            KitBootstrap.Ensure(language: uiLanguage);
            DialogOutcome outcome = KitDialogs.Show(ownerHandle, dialog);
            return outcome.IsAffirmative ? result : null;
        }
    }

    internal static class TrafficLightTargetDialogSpec
    {
        private static int DefaultPort(string kind)
            => kind == TrafficLightKinds.Exchange ? 22022 : kind == TrafficLightKinds.Tcp ? 445 : 22;

        internal static EditorDialog Build(
            TrafficLightTarget target,
            IEnumerable<string> groups,
            string uiLanguage,
            Func<TrafficLightTarget, CancellationToken, Task<ProbeOutcome>> check,
            bool isNew,
            Action<TrafficLightTarget?>? onSaved = null)
        {
            string T(string en) => Localization.Translate(uiLanguage, en);
            var draft = new DraftValues();

            string initKind = TrafficLightKinds.IsKnown(target.Kind) ? target.Kind : "";
            string initAddress;
            int initPort;
            if (TrafficLightKinds.HasPort(initKind) && TrafficLightAddress.TryParseHostPort(target.Address, out string host, out int port))
            {
                initAddress = host;
                initPort = Math.Max(1, Math.Min(65535, port));
            }
            else
            {
                initAddress = target.Address;
                initPort = DefaultPort(initKind);
            }
            string initFp = target.Fingerprint;
            string initLabel = target.Label;
            string initGroup = target.Group;
            bool initEnabled = target.Enabled;
            bool initNotify = target.Notify;
            bool initRecord = target.RecordHistory;
            bool initManual = target.ManualOnly;
            int initInterval = Math.Max(TrafficLightTarget.MinIntervalSeconds,
                Math.Min(7 * 24 * 3600, target.IntervalSeconds > 0 ? target.IntervalSeconds : TrafficLightTarget.DefaultIntervalSeconds));
            int initTimeout = Math.Max(100, Math.Min(TrafficLightTarget.MaxTimeoutMs, target.EffectiveTimeoutMs));
            int initYellow = Math.Max(10, Math.Min(600000, target.EffectiveYellowMs));
            int initFailures = Math.Max(1, Math.Min(TrafficLightTarget.MaxFailuresBeforeDown, target.FailuresBeforeDown));
            string initCodes = string.IsNullOrWhiteSpace(target.AcceptedStatusCodes)
                ? TrafficLightTarget.DefaultAcceptedStatusCodes
                : target.AcceptedStatusCodes;
            bool initUntrusted = target.AllowUntrustedCertificate;

            string lastKind = initKind;
            string checkResultText = "";
            bool checking = false;

            draft.Changed += (_, _) =>
            {
                string kind = HotkeySpecHelper.Current(draft, "kind", initKind) ?? "";
                if (!string.Equals(kind, lastKind, StringComparison.Ordinal))
                {
                    lastKind = kind;
                    int curPort = HotkeySpecHelper.Current(draft, "port", initPort);
                    if (TrafficLightKinds.HasPort(kind) && curPort == DefaultPort(TrafficLightKinds.Sftp)
                        || curPort == DefaultPort(TrafficLightKinds.Exchange) || curPort == DefaultPort(TrafficLightKinds.Tcp))
                    {
                        draft.SetValue("port", DefaultPort(kind));
                    }
                    draft.SetValue("timeout", Math.Max(100, Math.Min(TrafficLightTarget.MaxTimeoutMs, TrafficLightKinds.DefaultTimeoutMs(kind))));
                    draft.SetValue("yellow", Math.Max(10, Math.Min(600000, TrafficLightKinds.DefaultYellowMs(kind))));
                }
            };

            string CurrentKind() => HotkeySpecHelper.Current(draft, "kind", initKind) ?? "";

            string HintOf(string kind) => kind switch
            {
                TrafficLightKinds.Ping => T("One ICMP echo. Windows computers often ignore it; for them use \"TCP port\" 445 or 3389."),
                TrafficLightKinds.Tcp => T("One connection to the port, closed at once: RDP, SMB, SSH, a database."),
                TrafficLightKinds.Http => T("A HEAD request (GET of headers on 4xx/5xx), up to five redirects, system proxy, no cookies or login."),
                TrafficLightKinds.Folder => T("The folder must open; at most one entry is read, nothing is written. If a password is needed: \"access denied\"."),
                TrafficLightKinds.Drive => T("A drive is found by its letter: if it comes back under another letter, it is shown as \"not connected\"."),
                TrafficLightKinds.Sftp => T("Checks that an SSH server answers on the port. The resource and the server's key are not checked."),
                TrafficLightKinds.Exchange => T("The exchange server is its own type, not SFTP: a TLS handshake and a fingerprint check, no data."),
                _ => T("Choose the type of target."),
            };

            string ProblemText(AddressIssue issue) => issue switch
            {
                AddressIssue.None => "",
                AddressIssue.Empty => T("Enter an address."),
                AddressIssue.UnknownKind => T("Choose the type of target."),
                AddressIssue.BadHost => T("The host address is not valid: use an IP address or a name without spaces."),
                AddressIssue.BadPort => T("The port is a number from 1 to 65535."),
                AddressIssue.BadUrl => T("A website address such as https://example.org is needed, without a login or password."),
                AddressIssue.BadPath => T("A path such as C:\\Folder or \\\\server\\share is needed, without the characters * ? \" < > |."),
                AddressIssue.BadDrive => T("A single drive letter and a colon are needed, for example E:"),
                AddressIssue.BadFingerprint => T("A fingerprint is written as SHA256: and 43 base64 characters, and only for the exchange server."),
                AddressIssue.BadStatusCodes => T("Status codes are numbers from 100 to 599, as a list or a range: 200-399,401"),
                _ => "",
            };

            TrafficLightTarget Compose(DraftValues values)
            {
                string kind = HotkeySpecHelper.Current(values, "kind", initKind) ?? "";
                string addr = (HotkeySpecHelper.Current(values, "address", initAddress) ?? "").Trim();
                int portVal = HotkeySpecHelper.Current(values, "port", initPort);
                if (TrafficLightKinds.HasPort(kind) && addr.Length > 0)
                    addr = TrafficLightAddress.JoinHostPort(addr, portVal);
                else if (kind == TrafficLightKinds.Drive)
                    addr = TrafficLightAddress.NormalizeDrive(addr);

                int timeout = HotkeySpecHelper.Current(values, "timeout", initTimeout);
                int yellow = HotkeySpecHelper.Current(values, "yellow", initYellow);
                bool manual = HotkeySpecHelper.Current(values, "manual", initManual);
                return new TrafficLightTarget
                {
                    Id = target.Id,
                    Kind = kind,
                    Address = addr,
                    Fingerprint = kind == TrafficLightKinds.Exchange ? (HotkeySpecHelper.Current(values, "fingerprint", initFp) ?? "").Trim() : "",
                    Label = (HotkeySpecHelper.Current(values, "label", initLabel) ?? "").Trim(),
                    Group = (HotkeySpecHelper.Current(values, "group", initGroup) ?? "").Trim(),
                    Ordinal = target.Ordinal,
                    Enabled = HotkeySpecHelper.Current(values, "enabled", initEnabled),
                    IntervalSeconds = manual ? 0 : HotkeySpecHelper.Current(values, "interval", initInterval),
                    TimeoutMs = timeout == TrafficLightKinds.DefaultTimeoutMs(kind) ? 0 : timeout,
                    YellowThresholdMs = yellow == TrafficLightKinds.DefaultYellowMs(kind) ? 0 : yellow,
                    FailuresBeforeDown = HotkeySpecHelper.Current(values, "failures", initFailures),
                    AcceptedStatusCodes = kind == TrafficLightKinds.Http
                        ? (HotkeySpecHelper.Current(values, "codes", initCodes) ?? "").Trim()
                        : TrafficLightTarget.DefaultAcceptedStatusCodes,
                    AllowUntrustedCertificate = kind == TrafficLightKinds.Http && HotkeySpecHelper.Current(values, "untrusted", initUntrusted),
                    Notify = HotkeySpecHelper.Current(values, "notify", initNotify),
                    RecordHistory = HotkeySpecHelper.Current(values, "record", initRecord),
                };
            }

            var existingGroups = groups.Where(g => g.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var kindChoices = TrafficLightKinds.All
                .Select(k => new ChoiceItem(k, TrafficLightText.KindWord(k, T)))
                .ToArray();

            var mainGroup = new SettingGroup("target.main", "")
            {
                Collapsible = false,
                ShowRowCount = false,
                Flow = GroupFlow.OneColumn,
                Rows = new SettingBase[]
                {
                    new ChoiceSetting("kind", T("Type: (target kind)"))
                    {
                        Style = ChoiceStyle.DropDown,
                        Choices = () => kindChoices,
                        Read = () => initKind,
                        Write = _ => { },
                    },
                    new InfoSetting("hint", "")
                    {
                        Value = () => HintOf(CurrentKind()),
                    },
                    new TextSetting("address", T("Address:"))
                    {
                        Read = () => initAddress,
                        Write = _ => { },
                        LtrValue = true,
                    },
                    new NumberSetting("port", T("Port"))
                    {
                        Minimum = 1,
                        Maximum = 65535,
                        Read = () => initPort,
                        Write = _ => { },
                        VisibleWhen = () => TrafficLightKinds.HasPort(CurrentKind()),
                    },
                    new TextSetting("fingerprint", T("Certificate fingerprint:"))
                    {
                        Read = () => initFp,
                        Write = _ => { },
                        LtrValue = true,
                        VisibleWhen = () => CurrentKind() == TrafficLightKinds.Exchange,
                    },
                    new TextSetting("label", T("Label:"))
                    {
                        Read = () => initLabel,
                        Write = _ => { },
                        MaxLength = TrafficLightTargetList.MaxLabelLength,
                    },
                    new TextSetting("group", T("Group:"))
                    {
                        Read = () => initGroup,
                        Write = _ => { },
                        MaxLength = TrafficLightTargetList.MaxGroupLength,
                        Description = existingGroups.Length > 0 ? string.Join(", ", existingGroups) : "",
                    },
                    new BoolSetting("enabled", T("Target is on"))
                    {
                        Read = () => initEnabled,
                        Write = _ => { },
                    },
                    new BoolSetting("notify", T("Tell me in the tray when the target becomes unavailable and when it comes back"))
                    {
                        Read = () => initNotify,
                        Write = _ => { },
                    },
                    new BoolSetting("record", T("Include in change history"))
                    {
                        Read = () => initRecord,
                        Write = _ => { },
                    },
                    new InfoSetting("problem", "")
                    {
                        Value = () => ProblemText(TrafficLightAddress.Validate(Compose(draft))),
                        Tone = () => Tone.Danger,
                        VisibleWhen = () => TrafficLightAddress.Validate(Compose(draft)) != AddressIssue.None,
                    },
                    new InfoSetting("checkresult", "")
                    {
                        Value = () => checkResultText,
                        VisibleWhen = () => checkResultText.Length > 0,
                    },
                },
            };

            bool IsFrequentRemote()
            {
                string kind = CurrentKind();
                bool remote = kind == TrafficLightKinds.Http || kind == TrafficLightKinds.Sftp || kind == TrafficLightKinds.Exchange;
                bool manual = HotkeySpecHelper.Current(draft, "manual", initManual);
                int interval = HotkeySpecHelper.Current(draft, "interval", initInterval);
                return remote && !manual && interval < 30;
            }

            var advancedGroup = new SettingGroup("target.advanced", T("Advanced"))
            {
                Collapsible = true,
                InitiallyOpen = false,
                ShowRowCount = false,
                Flow = GroupFlow.OneColumn,
                Rows = new SettingBase[]
                {
                    new NumberSetting("interval", T("Check every (s):"))
                    {
                        Minimum = TrafficLightTarget.MinIntervalSeconds,
                        Maximum = 7 * 24 * 3600,
                        Read = () => initInterval,
                        Write = _ => { },
                        EnabledWhen = () => !HotkeySpecHelper.Current(draft, "manual", initManual),
                    },
                    new BoolSetting("manual", T("Manual only"))
                    {
                        Read = () => initManual,
                        Write = _ => { },
                    },
                    new InfoSetting("intervalhint", "")
                    {
                        Value = () => T("It is better not to query someone else's site or server this often: it may treat it as load."),
                        VisibleWhen = IsFrequentRemote,
                    },
                    new NumberSetting("timeout", T("Time limit for an answer (ms):"))
                    {
                        Minimum = 100,
                        Maximum = TrafficLightTarget.MaxTimeoutMs,
                        Increment = 100,
                        Read = () => initTimeout,
                        Write = _ => { },
                    },
                    new NumberSetting("yellow", T("Treat as slow after (ms):"))
                    {
                        Minimum = 10,
                        Maximum = 600000,
                        Increment = 100,
                        Read = () => initYellow,
                        Write = _ => { },
                    },
                    new NumberSetting("failures", T("Confirm unavailability after this many checks:"))
                    {
                        Minimum = 1,
                        Maximum = TrafficLightTarget.MaxFailuresBeforeDown,
                        Read = () => initFailures,
                        Write = _ => { },
                    },
                    new TextSetting("codes", T("Accepted HTTP status codes:"))
                    {
                        Read = () => initCodes,
                        Write = _ => { },
                        LtrValue = true,
                        VisibleWhen = () => CurrentKind() == TrafficLightKinds.Http,
                    },
                    new BoolSetting("untrusted", T("Accept a certificate that Windows does not trust"))
                    {
                        Read = () => initUntrusted,
                        Write = _ => { },
                        VisibleWhen = () => CurrentKind() == TrafficLightKinds.Http,
                    },
                },
            };

            string title = T(isNew ? "New target" : "Edit target");
            return new EditorDialog("traffic-light-target-dialog", title, new[] { mainGroup, advancedGroup }, (values, _) =>
            {
                TrafficLightTarget candidate = Compose(values);
                AddressIssue issue = TrafficLightAddress.Validate(candidate);
                if (issue != AddressIssue.None)
                    return Task.FromResult(DraftResult.Refused(ProblemText(issue), "address"));
                if (candidate.Label.Length == 0)
                    candidate.Label = TargetRecognizer.SuggestLabel(candidate.Kind, candidate.Address);
                onSaved?.Invoke(candidate);
                return Task.FromResult(DraftResult.Applied);
            })
            {
                HelpSurface = "traffic-light-target-dialog",
                Width = DialogWidth.Wide,
                Flow = GroupFlow.OneColumn,
                SaveCaption = T("OK"),
                Draft = draft,
                Validate = values =>
                {
                    TrafficLightTarget candidate = Compose(values);
                    AddressIssue issue = TrafficLightAddress.Validate(candidate);
                    return issue == AddressIssue.None
                        ? DraftResult.Applied
                        : DraftResult.Refused(ProblemText(issue), "address");
                },
                Commands = new[]
                {
                    new EditorCommand("check-now", T("Check now"), async session =>
                    {
                        TrafficLightTarget candidate = Compose(session.Values);
                        if (TrafficLightAddress.Validate(candidate) != AddressIssue.None || checking) return;
                        checking = true;
                        checkResultText = T("Checking..");
                        session.Refresh();
                        try
                        {
                            ProbeOutcome outcome = await check(candidate, session.Cancel).ConfigureAwait(true);
                            TrafficLightVerdict.Judge(candidate, outcome, out TrafficState state, out string reason);
                            string word = state == TrafficState.Ok ? T("Available")
                                : state == TrafficState.Degraded ? T("Degraded") : T("Unavailable");
                            string detail = state == TrafficState.Ok && outcome.Reached
                                ? Localization.Format(T, "{0} ms", outcome.LatencyMs)
                                : TrafficLightText.ReasonWord(reason, T);
                            checkResultText = detail.Length > 0 ? word + " - " + detail : word;
                        }
                        catch (OperationCanceledException)
                        {
                            checkResultText = "";
                        }
                        catch
                        {
                            checkResultText = TrafficLightText.ReasonWord(TrafficReasons.Failed, T);
                        }
                        finally
                        {
                            checking = false;
                            session.Refresh();
                        }
                    })
                    {
                        Glyph = AppGlyphs.Verify,
                        DisabledReason = values =>
                        {
                            if (checking) return T("Checking..");
                            AddressIssue issue = TrafficLightAddress.Validate(Compose(values));
                            return issue == AddressIssue.None ? "" : ProblemText(issue);
                        },
                    },
                },
            };
        }

        public static TrafficLightTarget? Show(
            IntPtr ownerHandle,
            TrafficLightTarget target,
            IEnumerable<string> groups,
            string uiLanguage,
            Func<TrafficLightTarget, CancellationToken, Task<ProbeOutcome>> check,
            bool isNew)
        {
            TrafficLightTarget? result = null;
            EditorDialog dialog = Build(target, groups, uiLanguage, check, isNew, t => result = t);

            KitBootstrap.Ensure(language: uiLanguage);
            DialogOutcome outcome = KitDialogs.Show(ownerHandle, dialog);
            return outcome.IsAffirmative ? result : null;
        }
    }
}
#endif
