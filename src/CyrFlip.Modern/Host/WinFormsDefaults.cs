#if !NETFRAMEWORK
using System;
using System.Drawing;
using System.Windows.Forms;

namespace CyrFlip.Modern.Host
{
    /// <summary>
    /// What the hand-drawn windows (<see cref="Ui.ModernUiBoundary.HandDrawnWindows"/>) were measured on and modern WinForms
    /// changed. Their tiles, cells and title bars are sized from the font the window inherits, and .NET replaced that font:
    /// Microsoft Sans Serif 8.25 became Segoe UI 9, which made every tile of the traffic light wider and pushed the third
    /// column off the board (CYRFLP-0181). The kit windows do not read it.
    /// </summary>
    internal static class WinFormsDefaults
    {
        /// <summary>Call once, before the first WinForms window of the process exists.</summary>
        internal static void Apply()
        {
            // The system font itself, so the framework treats it as .NET Framework did: no second text-size scaling.
            try { Application.SetDefaultFont(SystemFonts.DefaultFont); }
            catch (InvalidOperationException) { /* a window exists already; the framework's own font stays */ }
        }
    }
}
#endif
