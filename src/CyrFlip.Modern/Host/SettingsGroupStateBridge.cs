#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using Sza.UiKit.Host;

namespace CyrFlip.Modern.Host
{
    /// <summary>
    /// Maps the kit's per-page group expansion (<see cref="NavState.Pages"/>) to and from the flat
    /// <c>SettingsGroupsState</c> registry value (<c>id=1|0</c>, shared with the x86 window). The kit only asks the
    /// host to remember it, so without this the expansion lived as long as the process (CYRFLP-0358).
    /// </summary>
    internal static class SettingsGroupStateBridge
    {
        /// <summary>Group id prefix (up to the slash) to the page that draws the group.</summary>
        private static readonly Dictionary<string, SettingsPageKey> Pages = new Dictionary<string, SettingsPageKey>(StringComparer.Ordinal)
        {
            ["general"] = SettingsPageKey.General,
            ["indicators"] = SettingsPageKey.Indicators,
            ["languages"] = SettingsPageKey.WindowsLanguages,
            ["conversions"] = SettingsPageKey.Conversions,
            ["selection"] = SettingsPageKey.SelectionMenu,
            ["symbols"] = SettingsPageKey.Symbols,
            ["translate"] = SettingsPageKey.Translate,
            ["clipboard"] = SettingsPageKey.Clipboard,
            ["notes"] = SettingsPageKey.QuickNotes,
            ["graphics"] = SettingsPageKey.Graphics,
            ["launcher"] = SettingsPageKey.Launcher,
            ["trafficlight"] = SettingsPageKey.TrafficLight,
            ["exchange"] = SettingsPageKey.ExchangeServer,
            ["hotkeys"] = SettingsPageKey.Hotkeys,
            ["keys"] = SettingsPageKey.Hotkeys,
            ["about"] = SettingsPageKey.About,
        };

        private static string? PageOf(string groupId)
        {
            int slash = groupId.IndexOf('/');
            return slash > 0 && Pages.TryGetValue(groupId.Substring(0, slash), out SettingsPageKey key) ? key.ToString() : null;
        }

        /// <summary>Put the stored expansion into <paramref name="state"/>; the stored value wins over what it held.</summary>
        internal static void Apply(string stored, NavState state)
        {
            state.Pages ??= new Dictionary<string, PageState>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, bool> entry in SettingsForm.ParseGroupState(stored))
            {
                string? page = PageOf(entry.Key);
                if (page == null) continue;
                if (!state.Pages.TryGetValue(page, out PageState? pageState) || pageState == null)
                    state.Pages[page] = pageState = new PageState();
                pageState.Groups ??= new Dictionary<string, bool>(StringComparer.Ordinal);
                pageState.Groups[entry.Key] = entry.Value;
            }
        }

        /// <summary>
        /// The value to store: every group the kit holds, then the stored ids it says nothing about. The kit's own come
        /// first so that the 64-row limit of <see cref="AppConfig.SanitizeGroupState"/> drops leftovers, not them.
        /// </summary>
        internal static string Merge(string stored, NavState state)
        {
            var merged = new Dictionary<string, bool>(StringComparer.Ordinal);
            if (state.Pages != null)
                foreach (PageState page in state.Pages.Values)
                    if (page?.Groups != null)
                        foreach (KeyValuePair<string, bool> entry in page.Groups)
                            merged[entry.Key] = entry.Value;
            foreach (KeyValuePair<string, bool> entry in SettingsForm.ParseGroupState(stored))
                if (!merged.ContainsKey(entry.Key))
                    merged[entry.Key] = entry.Value;

            var pairs = new List<string>(merged.Count);
            foreach (KeyValuePair<string, bool> entry in merged) pairs.Add(entry.Key + "=" + (entry.Value ? "1" : "0"));
            return AppConfig.SanitizeGroupState(string.Join(";", pairs));
        }
    }
}
#endif
