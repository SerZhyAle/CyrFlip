#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using CyrFlip.Modern.Host;
using Sza.UiKit.Model;
using Sza.UiKit.Shell;

namespace CyrFlip.Modern.Ui
{
    /// <summary>
    /// One page of the WPF settings window: its stable key, English caption (translated at draw time),
    /// rail glyph and help surface id (<c>help-map.json</c> "settings.&lt;Key&gt;"). Ticket CYRFLP-0169.
    /// </summary>
    internal sealed class SettingsShellPage
    {
        internal SettingsShellPage(SettingsPageKey key, string caption, int tabKind, string purpose = "")
        {
            Key = key;
            Caption = caption;
            TabKind = tabKind;
            Purpose = purpose;
        }

        internal SettingsPageKey Key { get; }
        internal string Caption { get; }
        internal int TabKind { get; }
        internal string Purpose { get; }
        internal string Id => Key.ToString();
        internal string HelpSurface => "settings." + Key;
        internal string Glyph => SettingsForm.TabGlyphId(TabKind) ?? AppGlyphs.Settings;
    }

    /// <summary>
    /// The load/apply pipeline the page slices plug into: the live <see cref="AppConfig"/>, a commit that edits it
    /// and names the feature area that changed (the area names the consumer, as <see cref="SettingsApplyCoverage"/>
    /// does per key), and the "Guide" link opener of a group header.
    /// </summary>
    internal sealed class SettingsShellSession
    {
        private readonly Action<string> _changed;
        private readonly Action<string, object?> _request;
        private readonly Func<string, object?, object?> _query;
        private readonly Func<IEnumerable<LauncherScenario>> _scenarios;

        internal SettingsShellSession(AppConfig config, Action<string> changed,
            Action<string, object?>? request = null, Func<IEnumerable<LauncherScenario>>? scenarios = null,
            Func<string, object?, object?>? query = null, LauncherScenarioStore? launcherStore = null)
        {
            Config = config ?? throw new ArgumentNullException(nameof(config));
            _changed = changed ?? (_ => { });
            _request = request ?? ((_, _) => { });
            LauncherStore = launcherStore;
            _scenarios = scenarios ?? (() => LauncherStore?.All ?? (IEnumerable<LauncherScenario>)Array.Empty<LauncherScenario>());
            _query = query ?? ((_, _) => null);
        }

        internal AppConfig Config { get; }
        internal LauncherScenarioStore? LauncherStore { get; }
        internal Action<string, bool, IPageSession?>? TrafficLightAddSubmit { get; set; }
        internal Func<bool>? TrafficLightAddCancel { get; set; }

        /// <summary>
        /// A change the page does not write into the config itself (autostart, keep-awake, the UI language, a chord
        /// capture, settings transfer): the area and its value go to the context handler the WinForms window calls
        /// (CYRFLP-0170; slice 5 wires it).
        /// </summary>
        internal void Request(string area, object? value) => _request(area ?? "", value);

        /// <summary>Reads a context-owned live value or runs a context query (CYRFLP-0171; slice 5 wires it).</summary>
        internal T? Query<T>(string area, object? argument = null)
        {
            object? value = _query(area ?? "", argument);
            return value is T typed ? typed : default;
        }

        /// <summary>The launcher scenarios, for the chord registry (a chord owned by a scenario is not free).</summary>
        internal IEnumerable<LauncherScenario> LauncherScenarios() => _scenarios();

        /// <summary>Display name of a KLID: the installed layout's name, or its code with "(not installed)" and the KLID, so two missing layouts of one language stay apart.</summary>
        internal string LayoutName(string klid)
        {
            foreach (InputLayouts.Installed layout in InputLayouts.ListInstalled())
                if (string.Equals(layout.Klid, klid, StringComparison.OrdinalIgnoreCase))
                    return layout.LanguageName + (layout.DisplayName.Length > 0 ? " - " + layout.DisplayName : "");
            string code = WorldLayouts.CodeForKlid(klid);
            return Localization.IsolateName(Config.UiLanguage, code.Length > 0 ? code : klid) + " " + T("(not installed)") + "  (" + klid + ")";
        }

        internal string T(string english) => Localization.Translate(Config.UiLanguage, english);

        /// <summary>Apply one edit to the live config, then tell the context which area to save and refresh.</summary>
        internal void Commit(string area, Action<AppConfig> edit)
        {
            if (edit == null) throw new ArgumentNullException(nameof(edit));
            edit(Config);
            _changed(area ?? "");
        }

        /// <summary>A boolean option row (BOOLEAN-OPTION): read from and committed to the live config at once.</summary>
        internal BoolSetting Option(string id, string caption, string description, string area,
            Func<AppConfig, bool> read, Action<AppConfig, bool> write)
            => new BoolSetting(id, T(caption))
            {
                Description = T(description),
                Apply = ApplyMode.AtOnce,
                Read = () => read(Config),
                Write = value => Commit(area, c => write(c, value)),
            };

        /// <summary>A collapsible group (COLLAPSIBLE-GROUP) with the page-key group id.</summary>
        internal SettingGroup Group(string id, string caption, params SettingBase[] rows)
            => new SettingGroup(id, T(caption)) { Collapsible = true, InitiallyOpen = true, Rows = rows };

        /// <summary>The "Guide" header command of a group: the guide section in the interface language.</summary>
        internal KitCommand GuideCommand(string anchor)
            => new KitCommand("guide." + anchor, T("Guide"), _ =>
            {
                string? address = GuideLinks.ForLanguage(anchor, Config.UiLanguage);
                if (address != null) OpenExternalAddress(address);
                return System.Threading.Tasks.Task.CompletedTask;
            })
            { Glyph = AppGlyphs.Info, HelpAnchor = anchor };

        /// <summary>The page-header "Guide" command when <see cref="GuideLinks"/> names a section for <paramref name="key"/>.</summary>
        internal KitCommand[] PageGuideCommands(SettingsPageKey key)
        {
            string? anchor = GuideLinks.ForSurface("settings." + key);
            return anchor != null ? new[] { GuideCommand(anchor) } : Array.Empty<KitCommand>();
        }

        internal static void OpenExternalAddress(string address)
        {
            try { using (Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })) { } }
            catch (Exception ex) { DiagnosticLog.Append(DiagnosticLog.Path("settings-file.log"), "guide link failed " + ex.GetType().Name); }
        }
    }

    /// <summary>
    /// The WPF settings shell on <c>Sza.UiKit</c> (Stage D2b, CYRFLP-0169..CYRFLP-0173): a <see cref="KitWindow"/>
    /// whose rail follows <see cref="SettingsPageKeys.DisplayOrder"/> (SETTINGS-NAVIGATION 2.7), remembers the page by
    /// key in <c>SettingsPageId</c>, and opens F1 help on the current page's surface. All 15 pages register a builder
    /// through <see cref="Register"/>; on <c>net10.0-windows</c>, <c>CyrFlipContext.ShowSettings</c> opens this window.
    /// </summary>
    internal static class SettingsShell
    {
        internal const string WindowId = "settings";

        /// <summary>Every page in rail order with its caption and tab kind (the glyph table of SettingsForm).</summary>
        internal static readonly IReadOnlyList<SettingsShellPage> Pages = Build();

        private static readonly object RegistrationLock = new object();
        private static volatile bool _pagesRegistered;

        private static readonly Dictionary<SettingsPageKey, Func<SettingsShellSession, SettingsPage>> Builders
            = new Dictionary<SettingsPageKey, Func<SettingsShellSession, SettingsPage>>();

        private static void EnsureAllPagesRegistered()
        {
            if (_pagesRegistered) return;
            lock (RegistrationLock)
            {
                if (_pagesRegistered) return;
                SettingsCorePages.EnsureRegistered();
                SettingsTextFeaturePages.EnsureRegistered();
                SettingsToolPages.EnsureRegistered();
                SettingsHotkeysAndAboutPages.EnsureRegistered();
                _pagesRegistered = true;
            }
        }

        private static IReadOnlyList<SettingsShellPage> Build()
        {
            var table = new Dictionary<SettingsPageKey, SettingsShellPage>
            {
                [SettingsPageKey.General] = new SettingsShellPage(SettingsPageKey.General, "General", 0,
                    "Core app settings; changes take effect immediately."),
                [SettingsPageKey.Indicators] = new SettingsShellPage(SettingsPageKey.Indicators, "Indicators", 1,
                    "Options that help you see the active layout before typing."),
                [SettingsPageKey.WindowsLanguages] = new SettingsShellPage(SettingsPageKey.WindowsLanguages, "Windows languages", 6,
                    "Keyboard layouts, their order and the switch shortcuts - what the Windows «Language & region» pane used to do."),
                [SettingsPageKey.Conversions] = new SettingsShellPage(SettingsPageKey.Conversions, "Text correction", 7,
                    "Text typed in the wrong layout or with CapsLock on is fixed with one hotkey."),
                [SettingsPageKey.SelectionMenu] = new SettingsShellPage(SettingsPageKey.SelectionMenu, "Selection menu", 14,
                    "CyrFlip's own menu over the selected text: copy, cut, paste, conversion, case, translation and quick launch."),
                [SettingsPageKey.Symbols] = new SettingsShellPage(SettingsPageKey.Symbols, "Symbols", 12,
                    "A palette of rare characters: clicking copies the character to the clipboard; everything stays on this computer."),
                [SettingsPageKey.Translate] = new SettingsShellPage(SettingsPageKey.Translate, "Translation", 9,
                    "Translate the selected text with a local model; the text goes only to the server below."),
                [SettingsPageKey.Clipboard] = new SettingsShellPage(SettingsPageKey.Clipboard, "Clipboard", 3,
                    "History is stored locally only and encrypted by Windows for your user account."),
                [SettingsPageKey.QuickNotes] = new SettingsShellPage(SettingsPageKey.QuickNotes, "Quick notes", 10,
                    "A small local notepad: open it with a chord, drop in a fragment of code or a thought, close it."),
                [SettingsPageKey.Graphics] = new SettingsShellPage(SettingsPageKey.Graphics, "Screenshots", 11,
                    "Captures of a screen region or of the whole screen, with optional drawing on them; everything stays on this computer."),
                [SettingsPageKey.Launcher] = new SettingsShellPage(SettingsPageKey.Launcher, "Quick launch", 8,
                    "Run your programs, scripts and yt-dlp downloads from the tray, this table, a shortcut or the taskbar."),
                [SettingsPageKey.TrafficLight] = new SettingsShellPage(SettingsPageKey.TrafficLight, "Availability traffic light", 15,
                    "A board of tiles for your hosts, sites, folders and drives; checks run while CyrFlip runs, results stay in memory."),
                [SettingsPageKey.ExchangeServer] = new SettingsShellPage(SettingsPageKey.ExchangeServer, "Exchange server", 16,
                    "Pass what you copied to your other devices through an exchange server of your own."),
                [SettingsPageKey.Hotkeys] = new SettingsShellPage(SettingsPageKey.Hotkeys, "Hotkeys", 2,
                    "The full list of CyrFlip hotkeys: what each one does, whether it works right now and why."),
                [SettingsPageKey.About] = new SettingsShellPage(SettingsPageKey.About, "About", 5,
                    "The version, the licence, the project links and where to ask for help."),
            };
            return SettingsPageKeys.DisplayOrder.Select(k => table[k]).ToArray();
        }

        /// <summary>A page slice registers its content builder here.</summary>
        internal static void Register(SettingsPageKey key, Func<SettingsShellSession, SettingsPage> build)
            => Builders[key] = build ?? throw new ArgumentNullException(nameof(build));

        internal static bool IsRegistered(SettingsPageKey key)
        {
            EnsureAllPagesRegistered();
            return Builders.ContainsKey(key);
        }

        /// <summary>The page the window opens on: the stored key when that page is listed, else the first listed page.</summary>
        internal static string? FirstPage(AppConfig config, IEnumerable<SettingsPageKey> listed)
        {
            SettingsPageKey[] keys = listed.ToArray();
            if (keys.Length == 0) return null;
            SettingsPageKey stored = SettingsPageKeys.Parse(config.SettingsPageId);
            return (keys.Contains(stored) ? stored : keys[0]).ToString();
        }

        /// <summary>The window model: one rail section of the registered pages, in display order.</summary>
        internal static WindowSpec Spec(SettingsShellSession session)
        {
            EnsureAllPagesRegistered();
            SettingsShellPage[] listed = Pages.Where(p => Builders.ContainsKey(p.Key)).ToArray();
            NavTree Tree()
            {
                PageNode[] nodes = listed.Select(p => new PageNode(p.Id, session.T(p.Caption), p.Glyph)
                {
                    Purpose = string.IsNullOrEmpty(p.Purpose) ? "" : session.T(p.Purpose),
                    HelpId = p.HelpSurface,
                    Content = () => SettingsDependencies.SayOncePerGroup(Builders[p.Key](session)),
                }).ToArray();
                // No caption: one heading over every page only repeated the window title and folded the whole list away.
                return new NavTree { Sections = new[] { new NavSection("pages", "") { Entries = nodes } } };
            }
            return new WindowSpec(WindowId, () => "CyrFlip - " + session.T("Settings"), Tree)
            {
                Kind = WindowKind.Shell,
                Searchable = true,
                HelpSurface = "settings-form",
                PlacementKey = WindowId,
                ContextKey = WindowId,
                FirstPage = FirstPage(session.Config, listed.Select(p => p.Key)),
                Aliases = new Dictionary<string, string> { [SettingsPageKey.HotkeysOverview.ToString()] = SettingsPageKey.Hotkeys.ToString() },
            };
        }

        /// <summary>Open the WPF settings window; the page left open is remembered by key on close.</summary>
        internal static KitWindow Show(AppConfig config, Action<string> changed, SettingsPageKey? page = null,
            Action<string, object?>? request = null, Func<IEnumerable<LauncherScenario>>? scenarios = null,
            Func<string, object?, object?>? query = null, LauncherScenarioStore? launcherStore = null)
        {
            CyrFlipKitHost host = KitBootstrap.Ensure(config);
            var session = new SettingsShellSession(config, changed, request, scenarios, query, launcherStore);
            host.BindSettingsGroups(config); // before the window: it loads its navigation state while being built
            var window = new KitWindow(Spec(session), host);
            ToolWindowHostBridge.AttachHideGroupRowCounts(window);
            ToolWindowHostBridge.AttachTextRowSubmit(
                window,
                "setting.traffic-light-add",
                (text, details, pageSession) => session.TrafficLightAddSubmit?.Invoke(text, details, pageSession),
                () => session.TrafficLightAddCancel?.Invoke() ?? false);
            SettingsSearchEnhancements.Attach(window);
            LauncherListEnhancements.Attach(window);
            host.EnableModelessKeyboard(window);
            WorkAreaFit.Attach(window);
            window.Closed += (_, _) => Remember(config, window.CurrentPageId);
            window.Show();
            if (page != null && IsRegistered(page.Value)) window.Navigate(page.Value.ToString(), null!);
            return window;
        }

        private static void Remember(AppConfig config, string? pageId)
        {
            if (!SettingsPageKeys.TryParse(pageId, out SettingsPageKey key)) return;
            int index = Array.IndexOf(SettingsPageKeys.DisplayOrder, key);
            config.SaveSettingsTab(index, key.ToString());
        }
    }
}
#endif
