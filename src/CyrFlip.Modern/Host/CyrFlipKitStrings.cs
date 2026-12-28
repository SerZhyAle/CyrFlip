#if !NETFRAMEWORK
using System;
using Sza.UiKit.Host;
using Sza.UiKit.Model;

namespace CyrFlip.Modern.Host
{
    /// <summary>
    /// Bridges <see cref="IKitStrings"/> and the additive kit string interfaces to
    /// <see cref="KitDefaultStrings"/> while preserving CyrFlip's 13-language wording overrides.
    /// </summary>
    internal sealed class CyrFlipKitStrings :
        IKitStrings,
        IKitRailStrings,
        IKitDetailsStrings,
        IKitKeyTesterStrings,
        IKitResetStrings,
        IKitTransferStrings
    {
        private readonly Func<string> _getLanguage;
        private readonly KitDefaultStrings _defaults;

        public CyrFlipKitStrings(Func<string> getLanguage)
        {
            _getLanguage = getLanguage ?? throw new ArgumentNullException(nameof(getLanguage));
            _defaults = new KitDefaultStrings(() => Localization.Codes[Localization.IndexOf(_getLanguage())]);
        }

        private string T(string en) => Localization.Translate(_getLanguage(), en);
        private string F(string en, params object[] args) => Localization.Format(_getLanguage(), en, args);

        // Exact 13-language matches delegated directly to KitDefaultStrings.
        public string More => _defaults.More;
        public string Loading => _defaults.Loading;
        public string Close => _defaults.Close;
        public string Apply => _defaults.Apply;
        public string PathNotFound => _defaults.PathNotFound;
        public string Filter => _defaults.Filter;
        public string Copied => _defaults.Copied;

        // Intentional product overrides (24 EN diffs and 23 EN-match non-EN cell diffs across the 13 languages).
        public string Search => T("Search");
        public string Help => T("Help");
        public string Cancel => T("Cancel");
        public string Ok => T("OK");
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
        public string ValueNotUnderstood => T("Invalid value");
        public string RevertDraft => T("Reset");
        public string StateOff => T("Off");
        public string StateBroken => T("Unavailable");
        public string StateRestricted => T("Restricted");
        public string Refresh => T("Refresh");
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

        public string OpensWindowTip(string windowTitle) => windowTitle;
        public string SelectedCount(int selected, int total) => F("{0} / {1}", selected, total);
        public string SelectedItems(int count) => F("{0}", count);
        public string StepOf(int index, int count) => F("Step {0} of {1}", index, count);
        public string SecretTooShort(int minLength) => F("Minimum length: {0}", minLength);
        public string ExpiresIn(string remaining) => remaining;

        // Additive kit string interfaces delegated to KitDefaultStrings.
        public string RailResizeName => _defaults.RailResizeName;
        public string DetailsResizeName => _defaults.DetailsResizeName;

        public string TesterPrompt => _defaults.TesterPrompt;
        public string TesterNothing(string key) => _defaults.TesterNothing(key);
        public string TesterUnreadable => _defaults.TesterUnreadable;

        public string ResetPage => _defaults.ResetPage;
        public string UndoReset => _defaults.UndoReset;
        public string ResetQuestion(int count) => _defaults.ResetQuestion(count);
        public string ResetChange(string caption, string current, string target) => _defaults.ResetChange(caption, current, target);
        public string ResetNothing => _defaults.ResetNothing;
        public string ResetDone(int count) => _defaults.ResetDone(count);
        public string UndoDone(int restored, int total) => _defaults.UndoDone(restored, total);
        public string ValueOn => _defaults.ValueOn;
        public string ValueOff => _defaults.ValueOff;
        public string ValueEmpty => _defaults.ValueEmpty;

        public string ExportCaption => _defaults.ExportCaption;
        public string ImportCaption => _defaults.ImportCaption;
        public string UndoImportCaption => _defaults.UndoImportCaption;
        public string ExportTitle => _defaults.ExportTitle;
        public string ExportSubject => _defaults.ExportSubject;
        public string ExportNothing => _defaults.ExportNothing;
        public string ExportDone(int count) => _defaults.ExportDone(count);
        public string ExportFailed => _defaults.ExportFailed;
        public string ImportPickTitle => _defaults.ImportPickTitle;
        public string ImportPickSubject => _defaults.ImportPickSubject;
        public string Refused(SettingsDocumentFault fault, string detail) => _defaults.Refused(fault, detail);
        public string ImportTitle => _defaults.ImportTitle;
        public string SourceLine(string producer, string exportedAt) => _defaults.SourceLine(producer, exportedAt);
        public string ImportNothing => _defaults.ImportNothing;
        public string ModeCaption => _defaults.ModeCaption;
        public string ModeMerge => _defaults.ModeMerge;
        public string ModeReplace => _defaults.ModeReplace;
        public string PartsCaption => _defaults.PartsCaption;
        public string PartCaption(string title, int count) => _defaults.PartCaption(title, count);
        public string ChangeLine(string caption, string current, string target) => _defaults.ChangeLine(caption, current, target);
        public string ReplaceOnlyLine(string caption, string current, string target) => _defaults.ReplaceOnlyLine(caption, current, target);
        public string SkippedCaption => _defaults.SkippedCaption;
        public string SkipText(SkipReason reason, string subject) => _defaults.SkipText(reason, subject);
        public string ImportButton(int count) => _defaults.ImportButton(count);
        public string ImportDone(int count) => _defaults.ImportDone(count);
        public string ImportFailed => _defaults.ImportFailed;
        public string UndoImportDone(int restored, int total) => _defaults.UndoImportDone(restored, total);
    }
}
#endif
