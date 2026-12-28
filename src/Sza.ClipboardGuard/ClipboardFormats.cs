using System.Runtime.InteropServices;

namespace Sza.ClipboardGuard
{
    /// <summary>
    /// Standard and registered Win32 clipboard format identifiers defined by CLIPBOARD-GUARD 0.12.
    /// </summary>
    public static class ClipboardFormats
    {
        public const uint CfDib = 8;
        public const uint CfUnicodeText = 13;
        public const uint CfHDrop = 15;
        public const uint CfLocale = 16;
        public const uint CfDibV5 = 17;

        public const string ExcludeFromMonitorFormat = "ExcludeClipboardContentFromMonitorProcessing";
        public const string ViewerIgnoreFormat = "Clipboard Viewer Ignore";
        public const string CanIncludeInHistoryFormat = "CanIncludeInClipboardHistory";
        public const string CanUploadToCloudFormat = "CanUploadToCloudClipboard";
        public const string PreferredDropEffectFormat = "Preferred DropEffect";
        public const string ShellIdListArrayFormat = "Shell IDList Array";
        public const string PngFormat = "PNG";

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint RegisterClipboardFormat(string lpszFormat);

        public static uint ExcludeFromMonitor => LazyWin32Ids.Value.ExcludeFromMonitor;
        public static uint ViewerIgnore => LazyWin32Ids.Value.ViewerIgnore;
        public static uint CanIncludeInHistory => LazyWin32Ids.Value.CanIncludeInHistory;
        public static uint CanUploadToCloud => LazyWin32Ids.Value.CanUploadToCloud;
        public static uint PreferredDropEffect => LazyWin32Ids.Value.PreferredDropEffect;
        public static uint ShellIdListArray => LazyWin32Ids.Value.ShellIdListArray;
        public static uint Png => LazyWin32Ids.Value.Png;

        internal static readonly System.Lazy<ClipboardFormatIds> LazyWin32Ids =
            new System.Lazy<ClipboardFormatIds>(() => new ClipboardFormatIds(
                excludeFromMonitor: RegisterClipboardFormat(ExcludeFromMonitorFormat),
                viewerIgnore: RegisterClipboardFormat(ViewerIgnoreFormat),
                canIncludeInHistory: RegisterClipboardFormat(CanIncludeInHistoryFormat),
                canUploadToCloud: RegisterClipboardFormat(CanUploadToCloudFormat),
                preferredDropEffect: RegisterClipboardFormat(PreferredDropEffectFormat),
                shellIdListArray: RegisterClipboardFormat(ShellIdListArrayFormat),
                png: RegisterClipboardFormat(PngFormat)));

        /// <summary>Registers a clipboard format name with Windows; returns 0 on failure.</summary>
        public static uint Register(string name)
        {
            if (string.IsNullOrEmpty(name)) return 0;
            return RegisterClipboardFormat(name);
        }
    }

    /// <summary>
    /// Injectable set of registered clipboard format IDs so unit tests and catalog vector runners
    /// can execute without calling <c>RegisterClipboardFormat</c>.
    /// </summary>
    public sealed class ClipboardFormatIds
    {
        public ClipboardFormatIds(
            uint excludeFromMonitor,
            uint viewerIgnore,
            uint canIncludeInHistory,
            uint canUploadToCloud,
            uint preferredDropEffect,
            uint shellIdListArray,
            uint png)
        {
            ExcludeFromMonitor = excludeFromMonitor;
            ViewerIgnore = viewerIgnore;
            CanIncludeInHistory = canIncludeInHistory;
            CanUploadToCloud = canUploadToCloud;
            PreferredDropEffect = preferredDropEffect;
            ShellIdListArray = shellIdListArray;
            Png = png;
        }

        public uint ExcludeFromMonitor { get; }
        public uint ViewerIgnore { get; }
        public uint CanIncludeInHistory { get; }
        public uint CanUploadToCloud { get; }
        public uint PreferredDropEffect { get; }
        public uint ShellIdListArray { get; }
        public uint Png { get; }

        /// <summary>Registered format IDs obtained from Win32 <c>RegisterClipboardFormat</c>.</summary>
        public static ClipboardFormatIds Win32 => ClipboardFormats.LazyWin32Ids.Value;
    }
}
