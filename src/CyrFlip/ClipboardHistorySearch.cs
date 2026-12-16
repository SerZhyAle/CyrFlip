using System;
using System.Collections.Generic;
using System.Threading;

namespace CyrFlip
{
    /// <summary>Filter criteria for the clipboard history search window (CYRFLP-0200).</summary>
    internal readonly struct ClipboardHistoryFilter
    {
        public ClipboardHistoryFilter(string? query, bool pinnedOnly, string? sourceApp)
        {
            Query = query?.Trim() ?? string.Empty;
            PinnedOnly = pinnedOnly;
            SourceApp = sourceApp?.Trim() ?? string.Empty;
        }

        public string Query { get; }
        public bool PinnedOnly { get; }
        public string SourceApp { get; }

        /// <summary>True when either the pinned-only switch or a specific program filter is active.</summary>
        public bool HasStructuredFilter => PinnedOnly || SourceApp.Length > 0;

        /// <summary>True when any search text or filter is narrowing the history.</summary>
        public bool IsFiltered => Query.Length > 0 || HasStructuredFilter;
    }

    /// <summary>Rules shared by the history-search UI and its tests.</summary>
    internal static class ClipboardHistorySearch
    {
        public const int MinimumQueryLength = 3;

        public static bool IsReady(string? query) => (query?.Trim().Length ?? 0) >= MinimumQueryLength;

        public static bool Matches(ClipboardHistoryEntry entry, string? query)
        {
            string normalizedQuery = query?.Trim() ?? string.Empty;
            return normalizedQuery.Length >= MinimumQueryLength
                && entry.Text.IndexOf(normalizedQuery, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// Evaluates <paramref name="entry"/> against the combined text, pinned-only and source-program filters.
        /// Structured filters and non-empty queries apply immediately without requiring three characters.
        /// </summary>
        public static bool MatchesFilter(ClipboardHistoryEntry entry, ClipboardHistoryFilter filter)
        {
            if (entry == null) return false;
            if (filter.PinnedOnly && !entry.IsPinned) return false;
            if (filter.SourceApp.Length > 0
                && !string.Equals(entry.SourceApp, filter.SourceApp, StringComparison.OrdinalIgnoreCase))
                return false;
            if (filter.Query.Length > 0
                && entry.Text.IndexOf(filter.Query, StringComparison.OrdinalIgnoreCase) < 0)
                return false;
            return true;
        }

        /// <summary>Filters a snapshot off the UI thread with periodic cancellation checks.</summary>
        public static ClipboardHistoryEntry[] FilterEntries(
            IReadOnlyList<ClipboardHistoryEntry> entries,
            ClipboardHistoryFilter filter,
            CancellationToken token = default)
        {
            var matches = new List<ClipboardHistoryEntry>();
            for (int i = 0; i < entries.Count; i++)
            {
                if ((i & 63) == 0) token.ThrowIfCancellationRequested();
                if (MatchesFilter(entries[i], filter)) matches.Add(entries[i]);
            }
            return matches.ToArray();
        }

        /// <summary>
        /// Collects distinct non-empty source program names present in <paramref name="entries"/>,
        /// deduplicated case-insensitively and sorted alphabetically for the Program dropdown.
        /// </summary>
        public static string[] DistinctSourceApps(
            IReadOnlyList<ClipboardHistoryEntry> entries,
            CancellationToken token = default)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var apps = new List<string>();
            for (int i = 0; i < entries.Count; i++)
            {
                if ((i & 63) == 0) token.ThrowIfCancellationRequested();
                string app = entries[i].SourceApp?.Trim() ?? string.Empty;
                if (app.Length > 0 && seen.Add(app))
                    apps.Add(app);
            }
            apps.Sort(StringComparer.OrdinalIgnoreCase);
            return apps.ToArray();
        }
    }
}
