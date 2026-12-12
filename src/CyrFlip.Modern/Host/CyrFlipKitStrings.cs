#if !NETFRAMEWORK
using System;
using Sza.UiKit.Host;

namespace CyrFlip.Modern.Host
{
    /// <summary>
    /// Bridges <see cref="IKitStrings"/> to CyrFlip's 13-language <see cref="Localization"/> table.
    /// </summary>
    internal sealed class CyrFlipKitStrings : IKitStrings
    {
        private readonly Func<string> _getLanguage;

        public CyrFlipKitStrings(Func<string> getLanguage)
        {
            _getLanguage = getLanguage ?? throw new ArgumentNullException(nameof(getLanguage));
        }

        private string T(string en) => Localization.Translate(_getLanguage(), en);
        private string F(string en, params object[] args) => Localization.Format(_getLanguage(), en, args);

        public string Search => T("Search");
        public string Help => T("Help");
        public string More => T("More");
        public string Loading => T("Loading..");
        public string Close => T("Close");
        public string Cancel => T("Cancel");
        public string Ok => T("OK");
        public string Apply => T("Apply");
        public string Retry => T("Retry");
        public string Reset => T("Reset");
        public string ExpandAll => T("Expand all");
        public string CollapseAll => T("Collapse all");
        public string Browse => T("Browse...");
        public string Copy => T("Copy");
        public string Columns => T("Columns");
        public string NothingFound => T("Nothing found.");
        public string OpensWindow => T("Opens in a separate window");
        /// <summary>
        /// Blank on purpose: the kit draws this under a field as soon as its value is edited, and collapses the
        /// line when there is no text. Only dialogs hold drafts here, and a dialog is confirmed by its own button -
        /// under the link of a download the word read as "the download is waiting" (CYRFLP-0183). A settings page
        /// that gains a draft set gives it its own <c>PendingText</c> and the window a <c>DraftQuestion</c>.
        /// </summary>
        public string Pending => string.Empty;
        public string CommandFailed => T("Command failed");
        public string PageHelpTip => T("Help (F1)");
        public string SearchPrompt => T("Search settings");
        public string ClearSearch => T("Clear");
        public string NavigationName => T("Pages");
        public string OptionalStep => T("Optional");
        public string ChangeShortcut => T("Assign...");
        public string PressChord => T("New shortcut (a modifier is required):");
        public string SecretSet => T("Set");
        public string Clear => T("Clear");
        public string OpenInExplorer => T("Open folder");
        public string PathNotFound => T("Path not found");
        public string ValueNotUnderstood => T("Invalid value");
        public string RevertDraft => T("Reset");
        public string StateOff => T("Off");
        public string StateBroken => T("Unavailable");
        public string StateRestricted => T("Restricted");
        public string Refresh => T("Refresh");
        public string Filter => T("Filter");
        public string NothingSelected => T("Nothing selected");
        public string LoadFailed => T("Failed to load");
        public string DetailsPane => T("Details");
        public string ViewDetails => T("Details");
        public string ViewCompact => T("Compact");
        public string ViewTiles => T("Tiles");
        public string Save => T("Save");
        public string Back => T("Back");
        public string Next => T("Next");
        public string Finish => T("Finish");
        public string Skip => T("Skip");
        public string SaveToFile => T("Export...");
        public string Checking => T("Checking..");
        public string SecretRepeat => T("Repeat password");
        public string SecretMismatch => T("Passwords do not match");
        public string Copied => T("Copied");

        public string OpensWindowTip(string windowTitle) => windowTitle;
        public string SelectedCount(int selected, int total) => F("{0} / {1}", selected, total);
        public string SelectedItems(int count) => F("{0}", count);
        public string StepOf(int index, int count) => F("Step {0} of {1}", index, count);
        public string SecretTooShort(int minLength) => F("Minimum length: {0}", minLength);
        public string ExpiresIn(string remaining) => remaining;
    }
}
#endif
