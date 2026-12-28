using System;
namespace CyrFlip.Modern.Ui
{
    /// <summary>
    /// What the settings page says about the optional scheduled service (CYRFLP-0384). The library's own message is
    /// English only, so its exit code (a Windows error number) picks a sentence of CyrFlip's.
    /// </summary>
    internal static class ScheduledServiceMessages
    {
        internal const string PasswordHint = "Windows asks for your account password; a PIN does not work.";

        // The rights warning, one sentence per row: each one stays within the plain-language ceiling.
        internal const string RightsScope = "The service runs the list with the full rights of your account.";
        internal const string RightsForAdmin = "For an administrator account this means: any program that can change the list or the service files gains administrator rights.";
        internal const string RightsAtStart = "The rights are set when the service starts, so they also appear after a standard account is promoted.";
        internal const string RightsConsent = "Windows will ask for permission and for your password.";

        /// <summary>The whole warning in the language <paramref name="t"/> translates into.</summary>
        internal static string RightsWarning(Func<string, string> t)
        {
            string text = "";
            foreach (string sentence in new[] { t(RightsScope), t(RightsForAdmin), t(RightsAtStart), t(RightsConsent) })
                text += (text.Length == 0 || text.EndsWith("\u3002", StringComparison.Ordinal) ? "" : " ") + sentence;
            return text;
        }

        internal const string Working = "Waiting for Windows..";

        /// <summary>Empty on success; otherwise the reason in the interface language.</summary>
        internal static string Describe(string language, bool success, int exitCode)
        {
            if (success) return "";
            switch (exitCode)
            {
                case 1223:
                    return Localization.Translate(language, "Administrator approval was cancelled.");
                case 1326:
                case 1327:
                    return Localization.Translate(language, "Windows did not accept the password. Use the account password, not the PIN.");
                case 1073:
                    return Localization.Translate(language, "A service for your account already exists. Remove it and try again.");
                case 50:
                    return Localization.Translate(language, "The service mode is not available on this computer or for this account.");
                default:
                    return Localization.Format(language, "The service could not be changed (Windows error {0}). Details are in scheduled.log.", exitCode);
            }
        }
    }
}
