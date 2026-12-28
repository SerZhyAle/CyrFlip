namespace CyrFlip
{
    internal static class FirstRun
    {
        // The load normalizes existing/legacy profiles to shown=true. An explicit zero is
        // the owner's replay override (S0055 section 2), even when the key already exists.
        public static bool ShouldShow(bool isFirstRun, bool welcomeShown) => !welcomeShown;

        /// <summary>
        /// Whether the first-run welcome tour should still open after the startup backup-restore
        /// offer finishes (CYRFLP-0310): restoring a backup already configures the profile, so the
        /// tour is skipped; declining, deferring, cancelling or having no backup runs it normally.
        /// </summary>
        public static bool ShouldShowAfterRestoreOffer(bool shouldShowWelcome, bool backupRestored)
            => shouldShowWelcome && !backupRestored;
    }
}
