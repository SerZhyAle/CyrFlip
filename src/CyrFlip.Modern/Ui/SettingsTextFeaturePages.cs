#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Sza.UiKit.Model;

namespace CyrFlip.Modern.Ui
{
    /// <summary>
    /// The five text-feature settings pages on the kit shell (Stage D2b slice 3, CYRFLP-0171): SelectionMenu,
    /// Symbols, Translate, Clipboard and QuickNotes (including the notes sync group), ported row for row from
    /// WinForms <c>SettingsForm</c>. Captions are the WinForms English source strings, so <see cref="Localization"/>
    /// gives the same 13-language text; opt-in features stay off by default and page creation performs no I/O.
    /// </summary>
    internal static class SettingsTextFeaturePages
    {
        private static bool _registered;

        internal static void EnsureRegistered()
        {
            if (_registered) return;
            _registered = true;
            SettingsShell.Register(SettingsPageKey.SelectionMenu, SelectionMenu);
            SettingsShell.Register(SettingsPageKey.Symbols, Symbols);
            SettingsShell.Register(SettingsPageKey.Translate, s => new TranslatePage(s).Build());
            SettingsShell.Register(SettingsPageKey.Clipboard, Clipboard);
            SettingsShell.Register(SettingsPageKey.QuickNotes, s => new QuickNotesPage(s).Build());
        }

        internal static string WhileOffReason(SettingsShellSession s, bool isOn, string masterCaptionEnglish)
            => SettingsDependencies.WhileOff(s, isOn, masterCaptionEnglish);

        internal static int Clamp(int value, int min, int max) => Math.Max(min, Math.Min(max, value));

        internal static SettingGroup ExchangeTransferGroup(SettingsShellSession s, string groupId, string rowId)
            => s.Group(groupId, "Moving to another computer",
                new ActionSetting(rowId, "")
                {
                    Description = s.T("One open text file with your notes and the clipboard history you choose: read it in any editor or on a phone, and import it into CyrFlip on another computer. The file is not encrypted. The import shows what will be added and deletes nothing."),
                    Commands = new[]
                    {
                        new KitCommand("export", s.T("Export..."), _ => { s.Request(SettingsAreas.ExchangeFile, false); return Task.CompletedTask; }) { Glyph = AppGlyphs.Export },
                        new KitCommand("import", s.T("Import..."), _ => { s.Request(SettingsAreas.ExchangeFile, true); return Task.CompletedTask; }) { Glyph = AppGlyphs.Import },
                    },
                });

        // ---- Selection menu ----

        private static SettingsPage SelectionMenu(SettingsShellSession s)
        {
            string OffReason() => WhileOffReason(s, s.Config.EnableContextMenu, "CyrFlip's own context menu over the selected text");

            var enable = s.Option("setting.context-menu",
                "CyrFlip's own context menu over the selected text",
                "The mouse chord opens CyrFlip's menu next to the pointer: copy, cut, paste, layout conversion, letter case, translation, quick launch. The application's own menu does not appear. While the box is clear, CyrFlip does not watch the mouse at all.",
                SettingsAreas.TextMenu, c => c.EnableContextMenu, (c, v) => c.EnableContextMenu = v);

            var mouseChord = new ChoiceSetting("setting.mouse-chord", s.T("Mouse chord:"))
            {
                Description = s.T("Ctrl with the right button is claimed by nothing in Windows. Shift with the right button takes the extended menu away from File Explorer, and the middle button takes away autoscroll and opening a link in a new tab."),
                Style = ChoiceStyle.DropDown,
                Apply = ApplyMode.AtOnce,
                Choices = () => MouseChord.Choices.Select(t => new ChoiceItem(t, MouseChord.Parse(t).Display(s.T))).ToArray(),
                Read = () => MouseChord.Parse(s.Config.ContextMenuChord).Token,
                Write = token => s.Commit(SettingsAreas.TextMenu, c => c.ContextMenuChord = MouseChord.Parse(token).Token),
                EnabledWhen = () => s.Config.EnableContextMenu,
                DisabledReason = OffReason,
            };

            var keyboardEnabled = s.Option("setting.keyboard-menu-chord",
                "Open the menu from the keyboard",
                "The same menu from the keyboard: it opens at the text cursor, or at the mouse pointer where the cursor cannot be found. The arrows pick an item, Enter runs it, Esc closes the menu.",
                SettingsAreas.TextMenu, c => c.EnableTextMenuHotkey, (c, v) => c.EnableTextMenuHotkey = v);
            keyboardEnabled.EnabledWhen = () => s.Config.EnableContextMenu;
            keyboardEnabled.DisabledReason = OffReason;

            var keyboardHotkey = new ShortcutSetting("setting.keyboard-menu-hotkey", s.T("Shortcut"))
            {
                Description = "",
                Keywords = new[] { s.T("Open the menu from the keyboard") },
                Apply = ApplyMode.AtOnce,
                Read = () => s.Config.TextMenuHotkey,
                Write = chord => s.Request(SettingsAreas.TextMenuHotkeyEdit, chord),
                Format = HotkeySpecHelper.FormatKeyChord,
                Check = v => HotkeySpecHelper.ValidateChord(v, s.Config.UiLanguage, allowEmpty: false),
                CaptureChanged = HotkeySpecHelper.SetInlineCaptureSuspended,
                Display = v => string.IsNullOrEmpty(v) ? s.T("Not assigned") : v,
                EnabledWhen = () => s.Config.EnableContextMenu,
                DisabledReason = OffReason,
            };

            return new SettingsPage
            {
                Commands = s.PageGuideCommands(SettingsPageKey.SelectionMenu),
                Groups = new[]
                {
                    s.Group("selection/mouse", "Menu over a selection",
                        enable,
                        mouseChord),
                    s.Group("selection/keyboard", "From the keyboard",
                        keyboardEnabled,
                        keyboardHotkey),
                },
            };
        }

        // ---- Symbols ----

        private static SettingsPage Symbols(SettingsShellSession s)
        {
            string OffReason() => WhileOffReason(s, s.Config.EnableSymbols, "Enable symbols window");

            var hotkeyEnabled = s.Option("setting.symbols-chord",
                "Symbols window",
                "Opens the window with focus in the search box. One combination cannot belong to two CyrFlip actions.",
                SettingsAreas.Symbols, c => c.EnableSymbolsHotkey, (c, v) => c.EnableSymbolsHotkey = v);
            hotkeyEnabled.EnabledWhen = () => s.Config.EnableSymbols;
            hotkeyEnabled.DisabledReason = OffReason;

            var hotkey = new ShortcutSetting("setting.symbols-hotkey", s.T("Shortcut"))
            {
                Description = "",
                Keywords = new[] { s.T("Symbols window") },
                Apply = ApplyMode.AtOnce,
                Read = () => s.Config.SymbolsHotkey,
                Write = chord => s.Request(SettingsAreas.SymbolsHotkeyEdit, chord),
                Format = HotkeySpecHelper.FormatKeyChord,
                Check = v => HotkeySpecHelper.ValidateChord(v, s.Config.UiLanguage, allowEmpty: false),
                CaptureChanged = HotkeySpecHelper.SetInlineCaptureSuspended,
                Display = v => string.IsNullOrEmpty(v) ? s.T("Not assigned") : v,
                EnabledWhen = () => s.Config.EnableSymbols,
                DisabledReason = OffReason,
            };

            var openButton = SettingsCorePages.Button(s, "setting.symbols-open", "Open symbols window", AppGlyphs.Symbols,
                "Same as the \"Symbols\" item in the tray menu.",
                _ => { s.Request(SettingsAreas.SymbolsOpen, null); return Task.CompletedTask; },
                () => s.Config.EnableSymbols);
            openButton.EnabledWhen = () => s.Config.EnableSymbols;
            openButton.DisabledReason = OffReason;

            var hideTypable = s.Option("setting.symbols-hide-typable",
                "Hide symbols available on my layouts",
                "Hides symbols from the palette that can be typed with a single key or Shift / AltGr combination on installed layouts.",
                SettingsAreas.Symbols, c => c.SymbolsHideTypable, (c, v) => c.SymbolsHideTypable = v);
            hideTypable.EnabledWhen = () => s.Config.EnableSymbols;
            hideTypable.DisabledReason = OffReason;

            return new SettingsPage
            {
                Commands = s.PageGuideCommands(SettingsPageKey.Symbols),
                Groups = new[]
                {
                    s.Group("symbols/switches", "Main switches",
                        s.Option("setting.symbols-enabled", "Enable symbols window",
                            "While disabled, the symbols window is not created, no symbols item appears in the tray or context menu, and the hotkey is not bound.",
                            SettingsAreas.Symbols, c => c.EnableSymbols, (c, v) => c.EnableSymbols = v)),
                    s.Group("symbols/opening", "How to open it",
                        hotkeyEnabled,
                        hotkey,
                        openButton),
                    s.Group("symbols/options", "Settings",
                        hideTypable,
                        SettingsCorePages.Note(s, "symbols.note",
                            "A click copies the symbol to the clipboard. Symbols collect in the window's text field until \"Close on pick\" is on. Symbol picks are not added to clipboard history. Nothing leaves this computer.")),
                },
            };
        }

        // ---- Clipboard ----

        private static SettingsPage Clipboard(SettingsShellSession s)
        {
            string HistoryOffReason() => WhileOffReason(s, s.Config.EnableClipboardHistory, "Enable clipboard history");
            string HotkeysOffReason() => WhileOffReason(s, s.Config.EnableHotkeys, "Listen for global hotkeys");

            var enabled = new BoolSetting("setting.history-on", s.T("Enable clipboard history"))
            {
                Description = s.T("Off by default: while off, nothing is kept. When on: text only, never images or files, and nothing is trimmed."),
                Apply = ApplyMode.AtOnce,
                Read = () => s.Config.EnableClipboardHistory,
                Write = v => s.Request(SettingsAreas.HistoryEnabled, v),
            };

            var pause = new BoolSetting("setting.history-pause", s.T("Pause history capture"))
            {
                Description = s.T("Temporarily stops capturing new copies without deleting saved history. Useful while handling passwords or private data."),
                Apply = ApplyMode.AtOnce,
                Read = () => s.Config.PauseClipboardHistory,
                Write = v => s.Request(SettingsAreas.HistoryPaused, v),
                EnabledWhen = () => s.Config.EnableClipboardHistory,
                DisabledReason = HistoryOffReason,
            };

            var chordEnabled = new BoolSetting("setting.history-chord", s.T("Clipboard history"))
            {
                Description = s.T("Shows or hides the text-history window. Two CyrFlip actions cannot share one shortcut."),
                Apply = ApplyMode.AtOnce,
                Read = () => s.Config.EnableHistoryHotkey,
                Write = v => s.Request(SettingsAreas.HistoryHotkeyEnabled, v),
                EnabledWhen = () => s.Config.EnableHotkeys,
                DisabledReason = HotkeysOffReason,
            };

            var hotkey = new ShortcutSetting("setting.history-hotkey", s.T("Shortcut"))
            {
                Description = "",
                Keywords = new[] { s.T("Clipboard history") },
                Apply = ApplyMode.AtOnce,
                Read = () => s.Config.ClipboardHistoryHotkey,
                Write = chord => s.Request(SettingsAreas.HistoryHotkeyEdit, chord),
                Format = HotkeySpecHelper.FormatKeyChord,
                Check = v => HotkeySpecHelper.ValidateChord(v, s.Config.UiLanguage, allowEmpty: false),
                CaptureChanged = HotkeySpecHelper.SetInlineCaptureSuspended,
                Display = v => string.IsNullOrEmpty(v) ? s.T("Not assigned") : v,
                EnabledWhen = () => s.Config.EnableHotkeys,
                DisabledReason = HotkeysOffReason,
            };

            var startup = new BoolSetting("setting.history-remember-window", s.T("Show clipboard history on startup"))
            {
                Description = s.T("Remembers whether the clipboard manager window is open: if you closed it, it stays closed on the next launch (history is still captured in the background)."),
                Apply = ApplyMode.AtOnce,
                Read = () => s.Config.ShowClipboardHistoryOnStartup,
                Write = v => s.Request(SettingsAreas.HistoryStartup, v),
                EnabledWhen = () => s.Config.EnableClipboardHistory,
                DisabledReason = HistoryOffReason,
            };

            var directPaste = new BoolSetting("setting.history-direct-paste", s.T("Paste selected item directly into previous window"))
            {
                Description = s.T("When on, picking an entry in the Clipboard strip or pressing Enter in Search history hides the history window, returns focus to the previous window, keeps the plain text on the clipboard, and pastes it directly. Even when off, Shift+Enter or Paste now pastes on demand."),
                Apply = ApplyMode.AtOnce,
                Read = () => s.Config.ClipboardHistoryDirectPaste,
                Write = v => s.Commit(SettingsAreas.HistoryDirectPaste, c => c.ClipboardHistoryDirectPaste = v),
                EnabledWhen = () => s.Config.EnableClipboardHistory,
                DisabledReason = HistoryOffReason,
            };

            var opacity = new SliderSetting("setting.history-opacity", s.T("History window transparency:"))
            {
                Description = s.T("Sets the floating history window opacity from 78% to 100%. Applied immediately."),
                Apply = ApplyMode.AtOnce,
                Live = true,
                Minimum = ThemePalette.TranslucentWindowMinOpacity,
                Maximum = 100,
                TickEvery = 2,
                ValueText = v => v.ToString(CultureInfo.InvariantCulture) + "%",
                Read = () => Clamp(s.Config.ClipboardHistoryOpacity, ThemePalette.TranslucentWindowMinOpacity, 100),
                Write = v => s.Request(SettingsAreas.HistoryOpacity, Clamp(v, ThemePalette.TranslucentWindowMinOpacity, 100)),
                EnabledWhen = () => s.Config.EnableClipboardHistory,
                DisabledReason = HistoryOffReason,
            };

            var search = SettingsCorePages.Button(s, "setting.history-search", "Search history", AppGlyphs.Search,
                "Opens a separate window to search by a text fragment. Enter at least three characters to search.",
                _ => { s.Request(SettingsAreas.HistorySearch, null); return Task.CompletedTask; });
            search.EnabledWhen = () => s.Config.EnableClipboardHistory;
            search.DisabledReason = HistoryOffReason;

            var clear = SettingsCorePages.Button(s, "setting.history-clear", "Clear all history", AppGlyphs.ClearAll,
                "Deletes every entry from memory and the encrypted local file. This cannot be undone.",
                ctx =>
                {
                    IntPtr owner = ctx.Session?.OwnerHandle ?? IntPtr.Zero;
                    int? count = s.Query<int?>(SettingsAreas.HistoryCount);
                    if (count == 0)
                    {
                        ConfirmDialogSpec.Show(owner, s.Config.UiLanguage, s.T("History is empty."), 0, 64, false);
                        return Task.CompletedTask;
                    }
                    if (SettingsCorePages.Ask(s, owner, s.T("Delete all saved clipboard history?"), danger: true))
                        s.Request(SettingsAreas.HistoryClear, null);
                    return Task.CompletedTask;
                });
            clear.EnabledWhen = () => s.Config.EnableClipboardHistory;
            clear.DisabledReason = HistoryOffReason;

            return new SettingsPage
            {
                Commands = s.PageGuideCommands(SettingsPageKey.Clipboard),
                Groups = new[]
                {
                    s.Group("clipboard/recording", "Recording", enabled, pause),
                    s.Group("clipboard/window", "History window", chordEnabled, hotkey, startup, directPaste, opacity, search),
                    s.Group("clipboard/clear", "Clearing", clear),
                    ExchangeTransferGroup(s, "clipboard/transfer", "group.clipboard-transfer"),
                },
            };
        }
    }

    /// <summary>"Translation": local Ollama setup, translation directions, and result delivery.</summary>
    internal sealed class TranslatePage
    {
        private readonly SettingsShellSession _s;
        private readonly ValueRows _rows = new ValueRows();
        private bool _busy;
        private string _statusText = "";
        private List<string> _availableModels = new List<string>();
        private CancellationTokenSource? _work;

        internal TranslatePage(SettingsShellSession session) => _s = session;

        private string T(string english) => _s.T(english);

        private bool IsOpenAi() => TranslateServerModes.IsOpenAi(_s.Config.TranslateServerMode);

        private bool IsRemoteEndpoint()
        {
            string raw = (_s.Config.TranslateEndpoint ?? "").Trim();
            if (raw.Length == 0) return false;
            return !OllamaClient.IsLoopback(OllamaClient.NormalizeBase(raw, IsOpenAi()));
        }

        private string RemoteEndpointHost()
            => OllamaClient.HostOf(OllamaClient.NormalizeBase(_s.Config.TranslateEndpoint, IsOpenAi()));

        private string OffReason() => SettingsTextFeaturePages.WhileOffReason(_s, _s.Config.EnableTranslate, "Enable translation of the selected text");

        private TSetting Gate<TSetting>(TSetting row) where TSetting : SettingBase
        {
            row.EnabledWhen = () => _s.Config.EnableTranslate;
            row.DisabledReason = OffReason;
            return row;
        }

        internal SettingsPage Build()
        {
            var master = _s.Option("setting.translate-enabled",
                "Enable translation of the selected text",
                "While this is off no translation chord is bound, the tray has no translate entry, and CyrFlip opens no network connection at all.",
                SettingsAreas.Translate, c => c.EnableTranslate, (c, v) => c.EnableTranslate = v);

            var serverMode = Gate(new ChoiceSetting("setting.translate-server-mode", T("Server mode:"))
            {
                Description = T("Choose Ollama or an OpenAI-compatible server such as LM Studio, llama.cpp, or vLLM."),
                Style = ChoiceStyle.DropDown,
                Apply = ApplyMode.AtOnce,
                Choices = () => new[]
                {
                    new ChoiceItem(TranslateServerModes.Ollama, T("Ollama")),
                    new ChoiceItem(TranslateServerModes.OpenAi, T("OpenAI-compatible")),
                },
                Read = () => TranslateServerModes.Normalize(_s.Config.TranslateServerMode),
                Write = v =>
                {
                    _availableModels = new List<string>();
                    _statusText = "";
                    _s.Commit(SettingsAreas.Translate, c => c.TranslateServerMode = TranslateServerModes.Normalize(v));
                },
            });

            var ollamaNote = SettingsCorePages.Note(_s, "translate.ollama-note",
                "Ollama itself and a language model have to be installed once, with the buttons below.");
            ollamaNote.VisibleWhen = () => !IsOpenAi();

            var openAiNote = new InfoSetting("translate.openai-note", "")
            {
                Value = () => T("Start your local server, enter its address, and click Test to load available models."),
                VisibleWhen = IsOpenAi,
            };

            var endpoint = Gate(new TextSetting("setting.translate-endpoint", T("Server address:"))
            {
                Description = T("Empty means http://localhost:11434, that is Ollama on this computer. Enter another address and the selected text will be sent to that machine."),
                Apply = ApplyMode.AtOnce,
                LtrValue = true,
                Placeholder = OllamaClient.DefaultEndpoint,
                VisibleWhen = () => !IsOpenAi(),
                Read = () => _s.Config.TranslateEndpoint,
                Write = v =>
                {
                    _availableModels = new List<string>();
                    _s.Commit(SettingsAreas.Translate, c => c.TranslateEndpoint = (v ?? "").Trim());
                },
            });

            var endpointOpenAi = Gate(new TextSetting("setting.translate-endpoint-openai", T("Server address:"))
            {
                Description = T("Empty means http://localhost:1234, that is a server such as LM Studio on this computer. Enter another address and the selected text will be sent to that machine."),
                Apply = ApplyMode.AtOnce,
                LtrValue = true,
                Placeholder = OllamaClient.DefaultOpenAiEndpoint,
                VisibleWhen = IsOpenAi,
                Read = () => _s.Config.TranslateEndpoint,
                Write = v =>
                {
                    _availableModels = new List<string>();
                    _s.Commit(SettingsAreas.Translate, c => c.TranslateEndpoint = (v ?? "").Trim());
                },
            });

            var remoteWarning = new InfoSetting("translate.remote-warning", "")
            {
                Value = () => Localization.Format(T, "Warning: {0} is outside this computer. Selected text will be sent to that address.", RemoteEndpointHost()),
                Tone = () => Tone.Warning,
                VisibleWhen = IsRemoteEndpoint,
            };

            var accessKey = Gate(new SecretSetting("setting.translate-access-key", T("Access key (optional):"))
            {
                Description = T("Leave empty for standard local servers. Stored encrypted on this computer."),
                Apply = ApplyMode.AtOnce,
                VisibleWhen = IsOpenAi,
                EnabledWhen = () => _s.Config.EnableTranslate && !_busy,
                HasValue = () => TranslateSecrets.Current.HasSecret(),
                Write = v => TranslateSecrets.Current.Save(v ?? ""),
                Clear = () => TranslateSecrets.Current.Delete(),
            });

            var model = Gate(new TextSetting("setting.translate-model", T("Model:"))
            {
                Description = T("Recommended: aya-expanse:8b (~4.7 GB, the default - the best translation of those tested), gemma2:9b (~5 GB). Models under 4 GB failed the Russian and Ukrainian check: take gemma2:2b (~1.5 GB) only if space is tight, and expect mistakes. The model occupies the memory of the Ollama process, not of CyrFlip."),
                Apply = ApplyMode.AtOnce,
                LtrValue = true,
                Placeholder = TranslationService.RecommendedModels[0],
                VisibleWhen = () => !IsOpenAi(),
                Read = () => _s.Config.TranslateModel,
                Write = v => _s.Commit(SettingsAreas.Translate, c => c.TranslateModel = (v ?? "").Trim()),
            });

            var modelOpenAi = Gate(new TextSetting("setting.translate-model-openai", T("Model:"))
            {
                Description = T("The name of a model loaded on your server - press \"Test\" to list them. If the name is not found, CyrFlip uses one of the loaded models."),
                Apply = ApplyMode.AtOnce,
                LtrValue = true,
                VisibleWhen = IsOpenAi,
                Read = () => _s.Config.TranslateModel,
                Write = v => _s.Commit(SettingsAreas.Translate, c => c.TranslateModel = (v ?? "").Trim()),
            });

            var modelPicker = Gate(new ChoiceSetting("setting.translate-model-picker", T("Available models:"))
            {
                Style = ChoiceStyle.DropDown,
                Apply = ApplyMode.AtOnce,
                VisibleWhen = () => _availableModels.Count > 0,
                EnabledWhen = () => _s.Config.EnableTranslate && !_busy,
                Choices = ModelChoices,
                Read = MatchedModelChoice,
                Write = v =>
                {
                    if (!string.IsNullOrWhiteSpace(v))
                        _s.Commit(SettingsAreas.Translate, c => c.TranslateModel = v.Trim());
                },
            });

            var actions = new ActionSetting("translate.actions", "")
            {
                VisibleWhen = () => !IsOpenAi(),
                EnabledWhen = () => _s.Config.EnableTranslate || _busy,
                DisabledReason = OffReason,
                Commands = new[]
                {
                    new KitCommand("download", T("Download the model"), PullModelAsync)
                    { Glyph = AppGlyphs.Download, CanRun = _ => _s.Config.EnableTranslate && !_busy },
                    new KitCommand("install", T("Install Ollama"), InstallOllamaAsync)
                    { Glyph = AppGlyphs.Install, CanRun = _ => _s.Config.EnableTranslate && !_busy },
                    new KitCommand("start", T("Start Ollama"), StartOllamaAsync)
                    { Glyph = AppGlyphs.Run, CanRun = _ => _s.Config.EnableTranslate && !_busy },
                    new KitCommand("check", T("Check the connection"), CheckOllamaAsync)
                    { Glyph = AppGlyphs.TestConnection, CanRun = _ => _s.Config.EnableTranslate && !_busy },
                    new KitCommand("cancel", T("Cancel"), ctx => { CancelWork(); return Refresh(ctx.Session); })
                    { Glyph = AppGlyphs.Cancel, CanRun = _ => _busy },
                },
            };

            var openAiActions = new ActionSetting("translate.openai-actions", "")
            {
                VisibleWhen = IsOpenAi,
                EnabledWhen = () => _s.Config.EnableTranslate || _busy,
                DisabledReason = OffReason,
                Commands = new[]
                {
                    new KitCommand("test", T("Test"), CheckOpenAiAsync)
                    { Glyph = AppGlyphs.TestConnection, CanRun = _ => _s.Config.EnableTranslate && !_busy },
                    new KitCommand("cancel", T("Cancel"), ctx => { CancelWork(); return Refresh(ctx.Session); })
                    { Glyph = AppGlyphs.Cancel, CanRun = _ => _busy },
                },
            };

            var status = new InfoSetting("translate.status", "")
            {
                Value = () => _statusText,
                VisibleWhen = () => _statusText.Length > 0,
            };

            var autoStart = Gate(_s.Option("setting.translate-auto-start",
                "Start Ollama automatically when translating",
                "If the server does not answer when a translation starts, CyrFlip tries to start it once and waits up to eight seconds.",
                SettingsAreas.Translate, c => c.TranslateAutoStartServer, (c, v) => c.TranslateAutoStartServer = v));
            autoStart.VisibleWhen = () => !IsOpenAi();

            var keepAlive = Gate(new NumberSetting("setting.translate-keep-alive", T("Keep the model in memory (min):"))
            {
                Description = T("How long Ollama keeps the model loaded after a translation. -1 keeps it forever, and that is the default: the first load on a machine without a suitable graphics card takes minutes, and paying it again every few minutes is worse than the gigabytes it holds. 0 unloads it at once."),
                Minimum = -1,
                Maximum = 120,
                Increment = 1,
                Apply = ApplyMode.AtOnce,
                VisibleWhen = () => !IsOpenAi(),
                Read = () => SettingsTextFeaturePages.Clamp(_s.Config.TranslateKeepAliveMinutes, -1, 120),
                Write = v => _s.Commit(SettingsAreas.Translate, c => c.TranslateKeepAliveMinutes = SettingsTextFeaturePages.Clamp(v, -1, 120)),
            });

            var timeout = Gate(new NumberSetting("setting.translate-timeout", T("Wait for the model to load no longer than (s):"))
            {
                Description = T("This is the allowance for the model's first token, i.e. almost entirely for loading it into memory. After that the translation runs for as long as the model keeps writing: it is only cut off if the model goes silent for 30 seconds, and then whatever it has written stays on screen."),
                Minimum = 5,
                Maximum = 600,
                Increment = 1,
                Apply = ApplyMode.AtOnce,
                Read = () => SettingsTextFeaturePages.Clamp(_s.Config.TranslateTimeoutSeconds, 5, 600),
                Write = v => _s.Commit(SettingsAreas.Translate, c => c.TranslateTimeoutSeconds = SettingsTextFeaturePages.Clamp(v, 5, 600)),
            });

            var directions = new SettingGroup("translate/directions", T("Translation directions"))
            {
                Collapsible = true,
                InitiallyOpen = true,
                DynamicRows = DirectionRows,
            };

            var copyResult = Gate(_s.Option("setting.translate-copy",
                "Put the translation on the clipboard",
                "The translation lands on the clipboard as an ordinary entry and, when the history is on, is stored there like any other copy.",
                SettingsAreas.Translate, c => c.TranslateCopyResult, (c, v) => c.TranslateCopyResult = v));

            var pasteResult = Gate(_s.Option("setting.translate-paste",
                "Paste the translation over the selection right away",
                "Replaces the selection with the translation. If the focus has moved to another window by the time the answer arrives nothing is pasted, and the window offers to paste it by hand.",
                SettingsAreas.Translate, c => c.TranslatePasteResult, (c, v) => c.TranslatePasteResult = v));

            var showSource = Gate(_s.Option("setting.translate-show-source",
                "Show the source text next to the translation",
                "Shows the source text at the top of the result window.",
                SettingsAreas.Translate, c => c.TranslateShowSource, (c, v) => c.TranslateShowSource = v));

            var windowTimeout = Gate(new NumberSetting("setting.translate-window-timeout", T("Close the window after (s):"))
            {
                Description = T("The countdown starts when the translation arrives and pauses while the mouse pointer is over the window. 0 means no timer: the window still closes on Esc, on its close button, or when you move to another window."),
                Minimum = 0,
                Maximum = 600,
                Increment = 1,
                Apply = ApplyMode.AtOnce,
                Read = () => SettingsTextFeaturePages.Clamp(_s.Config.TranslateWindowTimeout, 0, 600),
                Write = v => _s.Commit(SettingsAreas.Translate, c => c.TranslateWindowTimeout = SettingsTextFeaturePages.Clamp(v, 0, 600)),
            });

            SettingGroup serverGroup = _s.Group("translate/ollama", "Ollama",
                serverMode, ollamaNote, openAiNote, endpoint, endpointOpenAi, remoteWarning, accessKey,
                model, modelOpenAi, modelPicker, actions, openAiActions, status, autoStart, keepAlive, timeout);
            serverGroup.DynamicCaption = () => IsOpenAi() ? T("OpenAI-compatible") : T("Ollama");

            return new SettingsPage
            {
                Commands = _s.PageGuideCommands(SettingsPageKey.Translate),
                Groups = new[]
                {
                    _s.Group("translate/switches", "Main switches", master),
                    serverGroup,
                    directions,
                    _s.Group("translate/result", "Result", copyResult, pasteResult, showSource, windowTimeout),
                },
            };
        }

        private ChoiceItem[] ModelChoices()
        {
            var items = new List<ChoiceItem>();
            if (MatchedModelChoice().Length == 0)
                items.Add(new ChoiceItem("", T("Select a model")));
            foreach (string m in _availableModels)
                items.Add(new ChoiceItem(m, m));
            return items.ToArray();
        }

        private string MatchedModelChoice()
        {
            string wanted = (_s.Config.TranslateModel ?? "").Trim();
            if (wanted.Length == 0) return "";
            foreach (string m in _availableModels)
                if (TranslationService.ModelMatches(m, wanted)) return m;
            return "";
        }

        private SettingBase[] DirectionRows()
        {
            var rows = new List<SettingBase>();
            List<TranslationProfile> profiles = _s.Config.TranslateProfiles;
            string customPromptTag = T("Custom prompt");
            foreach (TranslationProfile profile in profiles.ToArray())
            {
                TranslationProfile row = profile;
                string label = row.DisplayLabel(_s.Config.UiLanguage);
                bool hasChord = row.Hotkey.Length > 0;
                string detail = row.IsPrompt
                    && customPromptTag.IndexOf(label, StringComparison.Ordinal) < 0
                    && label.IndexOf(customPromptTag, StringComparison.Ordinal) < 0
                    && (!hasChord || customPromptTag.IndexOf(row.Hotkey, StringComparison.OrdinalIgnoreCase) < 0)
                    ? customPromptTag
                    : "";
                rows.Add(Gate(_rows.Row("translation." + row.Id, new ValueRowState(label, hasChord ? row.Hotkey : T("Not assigned"),
                    row.Enabled && hasChord ? Tone.Info : Tone.Neutral)
                {
                    Detail = detail,
                    LtrValue = hasChord,
                    On = row.Enabled,
                    Toggle = ctx => RunAndRefresh(ctx, () => SetEnabled(row, !row.Enabled)),
                    Commands = new[]
                    {
                        new KitCommand("edit", T("Edit..."), ctx => RunAndRefresh(ctx, () => Edit(ctx.Session?.OwnerHandle ?? IntPtr.Zero, row)))
                        { Glyph = AppGlyphs.Edit, CanRun = _ => _s.Config.EnableTranslate },
                        new KitCommand("delete", T("Delete"), ctx => RunAndRefresh(ctx, () => Remove(ctx.Session?.OwnerHandle ?? IntPtr.Zero, row)))
                        { Glyph = AppGlyphs.Delete, CanRun = _ => _s.Config.EnableTranslate },
                    },
                })));
            }
            if (profiles.Count == 0)
                rows.Add(SettingsCorePages.Note(_s, "translate.empty", "No directions yet - add the first one to assign a chord."));

            ActionSetting add = Gate(SettingsCorePages.Button(_s, "translate.add", "Add a direction...", AppGlyphs.Add, "",
                ctx => RunAndRefresh(ctx, () => Edit(ctx.Session?.OwnerHandle ?? IntPtr.Zero, null)),
                () => _s.Config.EnableTranslate && !_busy));
            rows.Add(add);
            rows.Add(SettingsCorePages.Note(_s, "translate.directions-note",
                "\"Interface language\" and \"Active layout language\" are resolved at the moment the chord is pressed. One chord cannot be given to two CyrFlip actions."));
            return rows.ToArray();
        }

        private static async Task RunAndRefresh(CommandContext ctx, Action action)
        {
            action();
            if (ctx.Session != null) await ctx.Session.RefreshAsync();
        }

        private static Task Refresh(IPageSession? session)
            => session != null ? session.RefreshAsync() : Task.CompletedTask;

        private bool ChordIsFree(Hotkey chord, string? id, bool askAboutWindows = true)
            => ChordGuard.IsFree(null, ChordRegistry.Build(_s.Config, _s.LauncherScenarios(), LanguageHotkeys.ReadAll()),
                chord, ChordKind.Translation, id, _s.Config.UiLanguage, _s.LayoutName, askAboutWindows);

        private void SetEnabled(TranslationProfile profile, bool enabled)
        {
            if (enabled && profile.IsUsable && Hotkey.TryParse(profile.Hotkey, out Hotkey chord)
                && !ChordIsFree(chord, profile.Id, askAboutWindows: false))
                return;
            _s.Commit(SettingsAreas.Translate, _ => profile.Enabled = enabled);
        }

        private void Remove(IntPtr owner, TranslationProfile profile)
        {
            string label = profile.DisplayLabel(_s.Config.UiLanguage);
            if (!SettingsCorePages.Ask(_s, owner, Localization.Format(T, "Delete the translation row \"{0}\"? This cannot be undone.", label), danger: true))
                return;
            _s.Commit(SettingsAreas.Translate, c => c.TranslateProfiles.Remove(profile));
        }

        private void Edit(IntPtr owner, TranslationProfile? existing)
        {
            TranslationProfile? profile = TranslationDialogSpec.Show(owner, existing, _s.Config.UiLanguage, _s.Config.TranslateModel.Trim(), isOpenAi: IsOpenAi());
            if (profile == null) return;
            if (profile.Hotkey.Length > 0)
            {
                if (!Hotkey.TryParse(profile.Hotkey, out Hotkey chord) || !ChordIsFree(chord, existing?.Id ?? profile.Id))
                    return;
            }
            _s.Commit(SettingsAreas.Translate, c =>
            {
                if (existing == null) { c.TranslateProfiles.Add(profile); return; }
                int index = c.TranslateProfiles.IndexOf(existing);
                if (index >= 0) c.TranslateProfiles[index] = profile;
            });
        }

        private CancellationToken BeginWork()
        {
            _work?.Cancel();
            _work?.Dispose();
            _work = new CancellationTokenSource();
            _busy = true;
            return _work.Token;
        }

        private void EndWork()
        {
            _busy = false;
            _work?.Dispose();
            _work = null;
        }

        private void CancelWork()
        {
            try { _work?.Cancel(); }
            catch { /* already disposed - nothing to stop */ }
        }

        private async Task SetStatusAsync(IPageSession? session, string text)
        {
            _statusText = text;
            await Refresh(session);
        }

        private async Task InstallOllamaAsync(CommandContext ctx)
        {
            if (_busy) return;
            if (OllamaManager.IsInstalled())
            {
                await SetStatusAsync(ctx.Session, T("Ollama is already installed - press \"Start Ollama\"."));
                return;
            }
            if (!OllamaManager.CanInstallInPlace)
            {
                await SetStatusAsync(ctx.Session, T("Opening the Ollama website - install it from there."));
                OllamaManager.OpenWebPage();
                return;
            }
            IntPtr owner = ctx.Session?.OwnerHandle ?? IntPtr.Zero;
            if (!SettingsCorePages.Ask(_s, owner, T("Download and install Ollama? This is several hundred megabytes and may take a while."), danger: false, icon: 32))
                return;

            CancellationToken ct = BeginWork();
            await SetStatusAsync(ctx.Session, T("Downloading Ollama.."));
            var download = new OllamaManager.InstallerDownload();
            try
            {
                var progress = new Progress<string>(text =>
                {
                    _statusText = T("Downloading Ollama:") + " " + text;
                    _ = Refresh(ctx.Session);
                });
                download = await OllamaManager.DownloadInstallerAsync(progress, ct);
            }
            catch (OperationCanceledException)
            {
                EndWork();
                await SetStatusAsync(ctx.Session, T("Download stopped."));
                return;
            }
            catch { /* the network gave up, or went silent (TR-1) - the status line below says so */ }
            finally { EndWork(); }

            if (download.Status == OllamaManager.InstallerStatus.Ok)
            {
                await SetStatusAsync(ctx.Session, T("Launching the Ollama installer.."));
                OllamaManager.RunInstaller(download);
            }
            else if (download.Status == OllamaManager.InstallerStatus.Untrusted)
            {
                await SetStatusAsync(ctx.Session, T("The downloaded installer is not signed by Ollama - it has been deleted. Opening the Ollama website.."));
                OllamaManager.OpenWebPage();
            }
            else
            {
                await SetStatusAsync(ctx.Session, T("The download failed. Opening the Ollama website.."));
                OllamaManager.OpenWebPage();
            }
        }

        private async Task StartOllamaAsync(CommandContext ctx)
        {
            if (_busy) return;
            if (!OllamaManager.IsInstalled())
            {
                await SetStatusAsync(ctx.Session, T("Ollama is not installed - press \"Install Ollama\"."));
                return;
            }

            CancellationToken ct = BeginWork();
            await SetStatusAsync(ctx.Session, T("Starting Ollama.."));
            OllamaManager.StartServer();
            var client = new OllamaClient(_s.Config.TranslateEndpoint);
            bool up = false;
            try
            {
                for (int i = 0; i < 16 && !up; i++)
                {
                    await Task.Delay(500, ct);
                    up = await client.ProbeAsync(ct);
                }
            }
            catch (OperationCanceledException) { EndWork(); await Refresh(ctx.Session); return; }
            catch { /* nothing to add - the status line below says so */ }
            finally { EndWork(); }

            if (up) await ShowServerStateAsync(ctx.Session, client);
            else await SetStatusAsync(ctx.Session, T("Could not start Ollama."));
        }

        private async Task CheckOllamaAsync(CommandContext ctx)
        {
            if (_busy) return;
            CancellationToken ct = BeginWork();
            await Refresh(ctx.Session);
            var client = new OllamaClient(_s.Config.TranslateEndpoint);
            bool up = false;
            try { up = await client.ProbeAsync(ct); }
            catch (OperationCanceledException) { EndWork(); await Refresh(ctx.Session); return; }
            catch { /* nothing to add - the status line below says so */ }
            finally { EndWork(); }

            if (up) await ShowServerStateAsync(ctx.Session, client);
            else
            {
                await SetStatusAsync(ctx.Session, OllamaManager.IsInstalled()
                    ? T("Ollama is not running - press \"Start Ollama\".")
                    : T("Ollama was not found - press \"Install Ollama\"."));
            }
        }

        private async Task PullModelAsync(CommandContext ctx)
        {
            if (_busy) return;
            string model = _s.Config.TranslateModel.Trim();
            if (model.Length == 0)
            {
                await SetStatusAsync(ctx.Session, T("Enter a model name, for example aya-expanse:8b."));
                return;
            }

            CancellationToken ct = BeginWork();
            await Refresh(ctx.Session);
            var client = new OllamaClient(_s.Config.TranslateEndpoint);
            bool ok = false;
            try
            {
                var progress = new Progress<string>(text =>
                {
                    _statusText = T("Downloading the model:") + " " + text;
                    _ = Refresh(ctx.Session);
                });
                ok = await client.PullModelAsync(model, progress, ct);
            }
            catch (OperationCanceledException) { EndWork(); await Refresh(ctx.Session); return; }
            catch { /* the pull failed - the status line below says so */ }
            finally { EndWork(); }

            if (ok)
                await SetStatusAsync(ctx.Session, T("Model installed:") + " " + model);
            else
                await SetStatusAsync(ctx.Session, T("Could not download the model. Is Ollama running?"));
        }

        private async Task CheckOpenAiAsync(CommandContext ctx)
        {
            if (_busy) return;
            CancellationToken ct = BeginWork();
            await Refresh(ctx.Session);
            var client = new OllamaClient(_s.Config.TranslateEndpoint, TranslateServerModes.OpenAi, TranslateSecrets.Current.Load());
            List<string>? installed = null;
            try { installed = await client.ListModelsAsync(ct); }
            catch (OperationCanceledException) { EndWork(); await Refresh(ctx.Session); return; }
            catch { installed = null; }
            finally { EndWork(); }

            if (installed == null)
            {
                _availableModels = new List<string>();
                await SetStatusAsync(ctx.Session, Localization.Format(T,
                    "The server {0} does not answer. Check the address and make sure the server is running.",
                    OllamaClient.HostOf(client.BaseUrl)));
                return;
            }
            if (installed.Count == 0)
            {
                _availableModels = new List<string>();
                await SetStatusAsync(ctx.Session, T("The server answered, but no model is loaded."));
                return;
            }
            _availableModels = installed;
            await SetStatusAsync(ctx.Session, T("Server is running. Available models:") + " " + string.Join(", ", installed.ToArray()));
        }

        private async Task ShowServerStateAsync(IPageSession? session, OllamaClient client)
        {
            List<string> installed;
            try { installed = await client.ListModelsAsync(CancellationToken.None) ?? new List<string>(); }
            catch { installed = new List<string>(); }
            _availableModels = installed;
            string text = installed.Count > 0
                ? T("Ollama is running. Installed models:") + " " + string.Join(", ", installed.ToArray())
                : T("Ollama is running but no model is installed - press \"Download the model\".");
            await SetStatusAsync(session, text);
        }
    }

    /// <summary>"Quick notes": local notepad options, Markdown export, wipe, exchange sync, and open-file transfer.</summary>
    internal sealed class QuickNotesPage
    {
        private readonly SettingsShellSession _s;
        private bool _exportMeta;

        internal QuickNotesPage(SettingsShellSession session) => _s = session;

        private string T(string english) => _s.T(english);

        private string OffReason() => SettingsTextFeaturePages.WhileOffReason(_s, _s.Config.EnableQuickNotes, "Enable the quick notes");

        private TSetting Gate<TSetting>(TSetting row) where TSetting : SettingBase
        {
            row.EnabledWhen = () => _s.Config.EnableQuickNotes;
            row.DisabledReason = OffReason;
            return row;
        }

        internal SettingsPage Build()
        {
            var master = _s.Option("setting.quick-notes-enabled",
                "Enable the quick notes",
                "While it is off, CyrFlip neither reads nor creates the notes file, the tray has no notes entry and the chord is not bound. Notes already saved stay on disk.",
                SettingsAreas.QuickNotes, c => c.EnableQuickNotes, (c, v) => c.EnableQuickNotes = v);

            var chordEnabled = Gate(_s.Option("setting.quick-notes-chord",
                "Quick notes",
                "Creates a new note at once and puts the caret in the body - the thought can be written down without pressing anything else. One chord cannot be given to two CyrFlip actions.",
                SettingsAreas.QuickNotes, c => c.EnableQuickNotesHotkey, (c, v) => c.EnableQuickNotesHotkey = v));

            var hotkey = Gate(new ShortcutSetting("setting.quick-notes-hotkey", T("Shortcut"))
            {
                Description = "",
                Keywords = new[] { T("Quick notes") },
                Apply = ApplyMode.AtOnce,
                Read = () => _s.Config.QuickNotesHotkey,
                Write = chord => _s.Request(SettingsAreas.QuickNotesHotkeyEdit, chord),
                Format = HotkeySpecHelper.FormatKeyChord,
                Check = v => HotkeySpecHelper.ValidateChord(v, _s.Config.UiLanguage, allowEmpty: false),
                CaptureChanged = HotkeySpecHelper.SetInlineCaptureSuspended,
                Display = v => string.IsNullOrEmpty(v) ? T("Not assigned") : v,
            });

            var openButton = Gate(SettingsCorePages.Button(_s, "setting.quick-notes-open", "Open the notes", AppGlyphs.Note,
                "The same as the \"Quick notes\" entry in the tray menu: it opens the list without creating a new note.",
                _ => { _s.Request(SettingsAreas.QuickNotesOpen, null); return Task.CompletedTask; },
                () => _s.Config.EnableQuickNotes));

            var wrap = Gate(_s.Option("setting.quick-notes-wrap",
                "Wrap long lines in the editor",
                "Off by default: the body of a note is more often code than prose, and a wrapped line of code is one you have to mentally un-wrap. Turn it on if you write prose here.",
                SettingsAreas.QuickNotes, c => c.QuickNotesWordWrap, (c, v) => c.QuickNotesWordWrap = v));

            var lineNumbers = Gate(_s.Option("setting.quick-notes-line-numbers",
                "Line numbers",
                "Shows line numbers next to logical lines. The marker (↳) shows wrapped lines.",
                SettingsAreas.QuickNotes, c => c.QuickNotesLineNumbers, (c, v) => c.QuickNotesLineNumbers = v));

            var exportMeta = Gate(new BoolSetting("setting.quick-notes-export-meta", T("Add the dates when exporting"))
            {
                Description = T("By default only the name and the text are exported, so a fragment of code pastes back without edits. With the box ticked, each note also carries its creation date."),
                Apply = ApplyMode.AtOnce,
                Read = () => _exportMeta,
                Write = v => _exportMeta = v,
            });

            var exportButton = Gate(SettingsCorePages.Button(_s, "setting.quick-notes-export", "Export every note to Markdown...", AppGlyphs.Export,
                "One file with every note in order. The exported file is no longer protected by DPAPI - anyone with access to the folder can read it.",
                ctx => { ExportMarkdown(ctx.Session?.OwnerHandle ?? IntPtr.Zero); return Task.CompletedTask; },
                () => _s.Config.EnableQuickNotes));

            var clearButton = Gate(SettingsCorePages.Button(_s, "setting.quick-notes-clear", "Delete every quick note", AppGlyphs.ClearAll,
                "Deletes every note, the journal and its backup. There is no undo.",
                ctx => { ClearNotes(ctx.Session?.OwnerHandle ?? IntPtr.Zero); return Task.CompletedTask; },
                () => _s.Config.EnableQuickNotes));

            var syncEnabled = Gate(_s.Option("setting.quick-notes-sync",
                "Sync the notes with my other devices",
                "Turning it off stops the sync and deletes nothing, here or on the server.",
                SettingsAreas.QuickNotes, c => c.QuickNotesSync, (c, v) => c.QuickNotesSync = v));

            var syncEntry = new ChoiceSetting("setting.quick-notes-sync-entry", T("Account for the notes:"))
            {
                Description = T("The notes sync with one account only. Add an account on the \"Exchange server\" page."),
                Style = ChoiceStyle.DropDown,
                Apply = ApplyMode.AtOnce,
                Choices = () =>
                {
                    var candidates = NotesSyncGate.Candidates(_s.Config);
                    return candidates.Count > 0
                        ? candidates.Select(e => new ChoiceItem(e.Id, ExchangeClipboardService.LabelOf(e))).ToArray()
                        : new[] { new ChoiceItem("", T("No account configured")) };
                },
                Read = () => NotesSyncGate.Entry(_s.Config)?.Id ?? "",
                Write = id => { if (!string.IsNullOrEmpty(id)) _s.Commit(SettingsAreas.QuickNotes, c => c.QuickNotesSyncEntry = id); },
                EnabledWhen = () => _s.Config.EnableQuickNotes && NotesSyncGate.Candidates(_s.Config).Count > 1,
                DisabledReason = () => _s.Config.EnableQuickNotes ? "" : OffReason(),
            };

            string SyncNowDisabledReason()
            {
                if (!_s.Config.EnableQuickNotes) return OffReason();
                if (!_s.Config.QuickNotesSync)
                    return SettingsDependencies.WhileOff(_s, false, "Sync the notes with my other devices");
                if (!_s.Config.EnableExchangeClipboard)
                    return T("The exchange server is turned off. Turn it on on the \"Exchange server\" page.");
                if (NotesSyncGate.Candidates(_s.Config).Count == 0)
                    return T("There is no account on an exchange server yet. Add one on the \"Exchange server\" page.");
                if (NotesSyncGate.Entry(_s.Config) == null)
                    return T("Choose the account for the notes.");
                return "";
            }

            var syncNow = SettingsDependencies.Gate(
                SettingsCorePages.Button(_s, "setting.quick-notes-sync-now", "Sync now", AppGlyphs.Refresh,
                    "Sends what changed on this computer and brings what changed on your other devices. The sync also runs on its own a few seconds after you change a note.",
                    ctx =>
                    {
                        _s.Request(SettingsAreas.QuickNotesSyncNow, null);
                        return ctx.Session != null ? ctx.Session.RefreshAsync() : Task.CompletedTask;
                    },
                    () => NotesSyncGate.Live(_s.Config)),
                () => NotesSyncGate.Live(_s.Config),
                SyncNowDisabledReason);

            var syncStatus = new InfoSetting("notes.sync-status", "")
            {
                Value = () => _s.Query<string>(SettingsAreas.QuickNotesSyncStatus) ?? "",
                VisibleWhen = () => !string.IsNullOrEmpty(_s.Query<string>(SettingsAreas.QuickNotesSyncStatus)),
            };

            return new SettingsPage
            {
                Commands = _s.PageGuideCommands(SettingsPageKey.QuickNotes),
                Groups = new[]
                {
                    _s.Group("notes/switches", "Main switches", master),
                    _s.Group("notes/opening", "How to open it", chordEnabled, hotkey, openButton),
                    _s.Group("notes/editor", "Editor",
                        SettingsCorePages.Note(_s, "notes.editor-note",
                            "The text is stored exactly as typed, with no markup, highlighting or auto-formatting, so code pastes back unchanged."),
                        wrap, lineNumbers),
                    _s.Group("notes/storage", "Export and storage",
                        SettingsCorePages.Note(_s, "notes.privacy-note",
                            "Windows encrypts notes on this computer for your account. CyrFlip sends them to your other devices only if you turn on sync. CyrFlip does not index them with Windows Search and does not turn clipboard-history entries into notes - there is a separate command for that. This is not a secret store: do not keep passwords, production tokens or private keys here."),
                        exportMeta, exportButton, clearButton),
                    _s.Group("notes/sync", "Sync with your other devices",
                        SettingsCorePages.Note(_s, "notes.sync-privacy",
                            "Off by default. When on, the notes go through the exchange server to your other devices of the same account and come back from them. They are encrypted on this computer for your own devices: whoever runs the server sees only how many notes there are, their sizes and when they changed."),
                        SettingsCorePages.Note(_s, "notes.sync-server", ExchangeMessages.HonestText),
                        syncEnabled, syncEntry, syncNow, syncStatus),
                    SettingsTextFeaturePages.ExchangeTransferGroup(_s, "notes/transfer", "group.notes-transfer"),
                },
            };
        }

        private void ExportMarkdown(IntPtr owner)
        {
            while (true)
            {
                var dialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = T("Export every note"),
                    Filter = "Markdown (*.md)|*.md",
                    FileName = "cyrflip-notes.md",
                };
                if (dialog.ShowDialog() != true) return;
                try
                {
                    string? path = _s.Query<string>(SettingsAreas.QuickNotesExport, (dialog.FileName, _exportMeta));
                    if (string.IsNullOrEmpty(path)) return;
                    ConfirmDialogSpec.Show(owner, _s.Config.UiLanguage,
                        Localization.Format(T, "Notes saved: {0}", path!) + "\n\n"
                        + T("This file is not protected by DPAPI - anyone with access to the folder can read it."),
                        0, 64, false);
                    return;
                }
                catch (Exception ex)
                {
                    if (!SettingsCorePages.Fail(_s, owner, Localization.Format(T, "Could not save the file: {0}", FailureCause.Describe(ex, _s.Config.UiLanguage)), true))
                        return;
                }
            }
        }

        private void ClearNotes(IntPtr owner)
        {
            int? count = _s.Query<int?>(SettingsAreas.QuickNotesCount);
            if (count == 0)
            {
                ConfirmDialogSpec.Show(owner, _s.Config.UiLanguage, T("No notes found."), 0, 64, false);
                return;
            }
            if (!SettingsCorePages.Ask(_s, owner, T("Delete every quick note, the journal and its backup? There is no undo."), danger: true))
                return;
            _s.Request(SettingsAreas.QuickNotesClear, null);
        }
    }
}
#endif
