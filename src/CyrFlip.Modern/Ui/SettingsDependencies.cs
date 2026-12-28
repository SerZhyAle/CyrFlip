#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Sza.UiKit.Model;

namespace CyrFlip.Modern.Ui
{
    /// <summary>
    /// Derived dependency-note rules for the WPF settings pages (WINDOWS-UI section 3 rule 6, ported from
    /// <c>SettingsForm.Dependencies.cs</c>). <c>Sza.UiKit</c> renders <see cref="SettingBase.DisabledReason"/>
    /// as the muted explanation beside disabled rows and exposes it as the accessible help description.
    /// Ticket CYRFLP-0173.
    /// </summary>
    internal static class SettingsDependencies
    {
        internal static string WhileOff(SettingsShellSession s, bool isOn, string masterCaptionEnglish)
            => isOn ? "" : Localization.Format(s.T, "Unavailable while \"{0}\" is off - turn that switch on first.", s.T(masterCaptionEnglish));

        internal static string NothingToRestore(SettingsShellSession s, bool hasBackup)
            => hasBackup ? "" : s.T("Nothing to restore yet: CyrFlip saves the original state just before the first change.");

        internal static string NothingToRestoreBeforeImport(SettingsShellSession s, bool hasBackup)
            => hasBackup ? "" : s.T("Nothing to restore yet: CyrFlip saves the original state just before the first import.");

        /// <summary>
        /// The kit draws <see cref="SettingBase.DisabledReason"/> under every disabled row, so a switched-off module
        /// repeated one sentence down the whole page. The first row of a group that gives a reason keeps it; the
        /// rows below that give the same one are just greyed (CYRFLP-0345).
        /// </summary>
        internal static SettingsPage SayOncePerGroup(SettingsPage page)
        {
            foreach (SettingGroup group in page.Groups)
            {
                if (group.DynamicRows is { } build)
                    group.DynamicRows = () =>
                    {
                        var rows = build();
                        Watch(rows);
                        return rows;
                    };
                else
                    Watch(group.Rows);
            }
            return page;
        }

        private sealed class Spoken
        {
            internal Func<string>? Own;
            internal IReadOnlyList<SettingBase> Rows = Array.Empty<SettingBase>();
        }

        // Keyed by the row: a kept row (ValueRows) is wrapped once and only learns its current neighbours.
        private static readonly ConditionalWeakTable<SettingBase, Spoken> Watched = new ConditionalWeakTable<SettingBase, Spoken>();

        private static void Watch(IEnumerable<SettingBase> group)
        {
            var rows = new List<SettingBase>(group);
            foreach (SettingBase row in rows)
            {
                Spoken spoken = Watched.GetOrCreateValue(row);
                spoken.Rows = rows;
                if (spoken.Own != null || row.DisabledReason == null) continue;
                spoken.Own = row.DisabledReason;
                SettingBase self = row;
                row.DisabledReason = () => Unsaid(self, spoken);
            }
        }

        private static string Unsaid(SettingBase row, Spoken spoken)
        {
            string reason = spoken.Own!();
            // A row with no availability test of its own is left alone: the reason may be all that greys it.
            if (string.IsNullOrEmpty(reason) || !Greyed(row)) return reason;
            foreach (SettingBase above in spoken.Rows)
            {
                if (ReferenceEquals(above, row)) break;
                if ((above.VisibleWhen == null || above.VisibleWhen()) && Greyed(above)
                    && Watched.TryGetValue(above, out Spoken? other) && other.Own?.Invoke() == reason)
                    return "";
            }
            return reason;
        }

        private static bool Greyed(SettingBase row) => row.EnabledWhen != null && !row.EnabledWhen();

        internal static TSetting Gate<TSetting>(TSetting row, Func<bool> enabledWhen, Func<string> disabledReason)
            where TSetting : SettingBase
        {
            row.EnabledWhen = enabledWhen;
            row.DisabledReason = disabledReason;
            return row;
        }
    }
}
#endif
