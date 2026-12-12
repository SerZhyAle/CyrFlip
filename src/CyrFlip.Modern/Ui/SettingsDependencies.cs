#if !NETFRAMEWORK
using System;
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
            => isOn ? "" : Localization.Format(s.T, "Unavailable while «{0}» is off - turn that switch on first.", s.T(masterCaptionEnglish));

        internal static string NothingToRestore(SettingsShellSession s, bool hasBackup)
            => hasBackup ? "" : s.T("Nothing to restore yet: CyrFlip saves the original state just before the first change.");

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
