using System;

namespace CyrFlip
{
    /// <summary>
    /// Tells whether CyrFlip is running inside an MSIX package (Microsoft Store / sideloaded
    /// .msix) or as a plain unpackaged exe. Delegates detection to <see cref="Sza.ActivationKit.PackageInfo"/>
    /// while keeping CyrFlip's own <see cref="DataFolder"/> per-user LocalCache path (ticket S0016).
    /// </summary>
    internal static class PackageInfo
    {
        public static bool IsPackaged => Sza.ActivationKit.PackageInfo.IsPackaged;

        /// <summary>
        /// The package family name ("SZA.CyrFlip_fdk7e19xt9z9j"), or an empty string when the
        /// process is unpackaged. Windows keys the package's per-user state by this name - which
        /// is how <see cref="Autostart"/> reads the startupTask's on/off state.
        /// </summary>
        public static string FamilyName => Sza.ActivationKit.PackageInfo.FamilyName;
    }
}
