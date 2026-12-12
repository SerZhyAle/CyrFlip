#if !NETFRAMEWORK
namespace CyrFlip.Modern.Ui
{
    /// <summary>
    /// Documents the UI boundary for <c>src/CyrFlip.Modern</c>: settings, dialogs, the tray icon with its menu, the
    /// clipboard search and the external control window run on <c>Sza.UiKit</c> WPF, while two groups of surfaces are the shared native code of
    /// <c>src/CyrFlip/</c> in both editions.
    ///
    /// <para><b>The Q157-4 exceptions</b> (CYRFLP-0165..CYRFLP-0167, CYRFLP-0174..CYRFLP-0178):</para>
    /// <list type="bullet">
    ///   <item><description><c>CaretOverlay</c>: layered click-through <c>WS_EX_TRANSPARENT | WS_EX_NOACTIVATE</c> per-monitor badge pinned next to the text caret.</description></item>
    ///   <item><description><c>RegionSelectionOverlay</c>: per-monitor physical-pixel full-screen frozen-frame selection canvas.</description></item>
    ///   <item><description><c>AnnotationEditor</c>: per-monitor physical-pixel full-screen frozen-frame drawing canvas.</description></item>
    ///   <item><description><c>LauncherTaskbarWindow</c>: 1x1 minimized <c>Opacity=0</c> taskbar anchor hosting the Jump List and <c>WM_SIZE</c>/<c>SIZE_RESTORED</c> menu.</description></item>
    ///   <item><description><c>TextContextMenu</c>: non-activating <c>ContextMenuStrip</c> preserving cross-process text selection.</description></item>
    /// </list>
    ///
    /// <para><b>The hand-drawn windows</b> (CYRFLP-0181, the owner's order of 2026-12-12): each has an interface of its
    /// own, measured to the pixel, and a kit list or form in its place is a loss and not a migration. They are never
    /// rewritten on the kit, and no facade stands between <c>CyrFlipContext</c> and the window. A window made of ordinary form
    /// parts belongs on the kit where that makes it better or more like the rest (the owner, the same day): the clipboard
    /// search is a table with a query box and went there; the translation popup did not, its Copy and Paste buttons fell
    /// below the fold and the answer stopped filling the window.</para>
    /// </summary>
    internal static class ModernUiBoundary
    {
        internal static readonly string[] RetainedWin32Exceptions =
        {
            "CaretOverlay",
            "RegionSelectionOverlay",
            "AnnotationEditor",
            "LauncherTaskbarWindow",
            "TextContextMenu",
        };

        internal static readonly string[] HandDrawnWindows =
        {
            "ClipboardHistoryWindow",
            "TrafficLightWindow",
            "SymbolsWindow",
            "QuickNotesWindow",
            "TranslationResultWindow",
            "ScreenshotToolbar",
            "TrayHotkeysPopup",
        };
    }
}
#endif
