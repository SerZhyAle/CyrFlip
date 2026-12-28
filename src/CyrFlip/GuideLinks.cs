using System;
using System.Collections.Generic;

namespace CyrFlip
{
    /// <summary>
    /// The sections of the setup guide that CyrFlip's screens link (SITE-STRUCTURE 0.5 section 10, which makes section 8
    /// item E bind the guide tier; ticket CYRFLP-0146). The guide is one manual with anchored task sections, published in
    /// English, Russian and Ukrainian; every other interface language opens the English section (item C). The addresses are
    /// full literals on purpose, like <see cref="ExchangePortalLinks"/>: this is the readable list of the guide addresses the
    /// program holds, and the held-address gate (<c>DocumentationQualityTests</c>) finds each literal, lists it in
    /// <c>docs/site-held-addresses.jsonl</c> and resolves its page and anchor. An anchor named here is never renamed
    /// (SITE-STRUCTURE section 8 item D).
    /// </summary>
    internal static class GuideLinks
    {
        /// <summary>Anchor -> the section's address in English, Russian and Ukrainian.</summary>
        private static readonly Dictionary<string, string[]> Sections = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["install"] = new[] { "https://serzhyale.github.io/CyrFlip/guide.html#install", "https://serzhyale.github.io/CyrFlip/ru/guide.html#install", "https://serzhyale.github.io/CyrFlip/uk/guide.html#install" },
            ["convert"] = new[] { "https://serzhyale.github.io/CyrFlip/guide.html#convert", "https://serzhyale.github.io/CyrFlip/ru/guide.html#convert", "https://serzhyale.github.io/CyrFlip/uk/guide.html#convert" },
            ["settings"] = new[] { "https://serzhyale.github.io/CyrFlip/guide.html#settings", "https://serzhyale.github.io/CyrFlip/ru/guide.html#settings", "https://serzhyale.github.io/CyrFlip/uk/guide.html#settings" },
            ["settings-reference"] = new[] { "https://serzhyale.github.io/CyrFlip/guide.html#settings-reference", "https://serzhyale.github.io/CyrFlip/ru/guide.html#settings-reference", "https://serzhyale.github.io/CyrFlip/uk/guide.html#settings-reference" },
            ["notes"] = new[] { "https://serzhyale.github.io/CyrFlip/guide.html#notes", "https://serzhyale.github.io/CyrFlip/ru/guide.html#notes", "https://serzhyale.github.io/CyrFlip/uk/guide.html#notes" },
            ["exchange"] = new[] { "https://serzhyale.github.io/CyrFlip/guide.html#exchange", "https://serzhyale.github.io/CyrFlip/ru/guide.html#exchange", "https://serzhyale.github.io/CyrFlip/uk/guide.html#exchange" },
            ["commands"] = new[] { "https://serzhyale.github.io/CyrFlip/guide.html#commands", "https://serzhyale.github.io/CyrFlip/ru/guide.html#commands", "https://serzhyale.github.io/CyrFlip/uk/guide.html#commands" },
            ["settings-transfer"] = new[] { "https://serzhyale.github.io/CyrFlip/guide.html#settings-transfer", "https://serzhyale.github.io/CyrFlip/ru/guide.html#settings-transfer", "https://serzhyale.github.io/CyrFlip/uk/guide.html#settings-transfer" },
            ["layout-colours"] = new[] { "https://serzhyale.github.io/CyrFlip/guide.html#layout-colours", "https://serzhyale.github.io/CyrFlip/ru/guide.html#layout-colours", "https://serzhyale.github.io/CyrFlip/uk/guide.html#layout-colours" },
            ["support"] = new[] { "https://serzhyale.github.io/CyrFlip/guide.html#support", "https://serzhyale.github.io/CyrFlip/ru/guide.html#support", "https://serzhyale.github.io/CyrFlip/uk/guide.html#support" },
        };

        /// <summary>
        /// Help surface id (<c>help-map.json</c>) -> the guide section that covers its function. A settings page whose own
        /// function has no anchored section links "settings", the section whose table describes every page; a surface not
        /// listed has no section. <c>tools/help/finalize.py</c> writes the same map into the help pages, and
        /// <c>GuideLinksTests</c> holds the two together.
        /// </summary>
        private static readonly Dictionary<string, string> Surfaces = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["settings.General"] = "settings",
            ["settings.Indicators"] = "layout-colours",
            ["settings.WindowsLanguages"] = "settings",
            ["settings.Conversions"] = "convert",
            ["settings.SelectionMenu"] = "settings",
            ["settings.Symbols"] = "settings",
            ["settings.Translate"] = "settings",
            ["settings.Clipboard"] = "settings",
            ["settings.QuickNotes"] = "notes",
            ["settings.Graphics"] = "settings",
            ["settings.Launcher"] = "settings",
            ["settings.TrafficLight"] = "settings-reference",
            ["settings.ExchangeServer"] = "exchange",
            ["settings.Hotkeys"] = "settings",
            ["settings.About"] = "support",
            ["settings-form"] = "settings",
            ["settings-form--settings-search-dialog"] = "settings",
            ["settings-transfer-dialog"] = "settings-transfer",
            ["backup-restore-dialog"] = "settings-transfer",
            ["layout-conversion-dialog"] = "convert",
            ["layout-picker-dialog"] = "settings",
            ["hotkey-dialog"] = "settings",
            ["quick-notes-window"] = "notes",
            ["exchange-account-dialog"] = "exchange",
            ["exchange-export-dialog"] = "settings",
            ["support-bundle-dialog"] = "support",
            ["traffic-light-window"] = "settings-reference",
            ["traffic-light-quick-add-dialog"] = "settings-reference",
            ["traffic-light-target-dialog"] = "settings-reference",
            ["clipboard-history-window"] = "settings",
            ["clipboard-history-search-window"] = "settings",
            ["symbols-window"] = "settings",
            ["translation-dialog"] = "settings",
            ["translation-result-window"] = "settings",
            ["launcher-scenario-dialog"] = "settings",
            ["yt-dlp-link-dialog"] = "settings",
            ["scheduled-operations-window"] = "settings",
            ["scheduled-journal-window"] = "settings",
            ["welcome-dialog"] = "install",
            ["welcome.0"] = "install",
            ["welcome.1"] = "install",
            ["welcome.2"] = "install",
            ["welcome.3"] = "install",
            ["welcome.4"] = "install",
        };

        /// <summary>Every anchor the list holds.</summary>
        internal static IEnumerable<string> Anchors => Sections.Keys;

        /// <summary>The guide anchor of a help surface, or null when no section covers it.</summary>
        internal static string? ForSurface(string surfaceId)
            => Surfaces.TryGetValue(surfaceId, out string? anchor) ? anchor : null;

        /// <summary>The address of a section for a language code ("en", "ru", "de", ..): RU and UK have their own, every
        /// other language opens the English section. Null for an anchor the list does not hold.</summary>
        internal static string? For(string anchor, string languageCode)
        {
            if (!Sections.TryGetValue(anchor, out string[]? addresses)) return null;
            return languageCode == "ru" ? addresses[1] : languageCode == "uk" ? addresses[2] : addresses[0];
        }

        /// <summary>As <see cref="For"/>, for an interface language given by its endonym (<see cref="Localization.Names"/>).</summary>
        internal static string? ForLanguage(string anchor, string uiLanguage)
        {
            int index = Array.IndexOf(Localization.Names, uiLanguage);
            string code = index >= 0 && index < Localization.Codes.Length ? Localization.Codes[index] : "en";
            return For(anchor, code);
        }
    }
}
