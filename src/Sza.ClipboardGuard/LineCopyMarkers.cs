using System;
using System.Text;
using System.Text.RegularExpressions;

namespace Sza.ClipboardGuard
{
    /// <summary>
    /// Detects editor "no selection - copy the whole line" markers (CLIPBOARD-GUARD 0.12 section 7 item E step 6).
    /// </summary>
    public static class LineCopyMarkers
    {
        public const string MsDevLineSelect = "MSDEVLineSelect";
        public const string VisualStudioLineCopy = "VisualStudioEditorOperationsLineCutCopyClipboardTag";
        public const string ChromiumCustomData = "Chromium Web Custom MIME Data Format";
        public const string VsCodeEditorData = "vscode-editor-data";
        public const int MaxCustomDataBytes = 64 * 1024;

        private static readonly Lazy<uint> MsDevLineSelectFormat = new Lazy<uint>(() => ClipboardFormats.Register(MsDevLineSelect));
        private static readonly Lazy<uint> VisualStudioLineCopyFormat = new Lazy<uint>(() => ClipboardFormats.Register(VisualStudioLineCopy));
        private static readonly Lazy<uint> ChromiumCustomDataFormat = new Lazy<uint>(() => ClipboardFormats.Register(ChromiumCustomData));

        private static readonly Regex EmptySelectionFlag =
            new Regex("\"isFromEmptySelection\"\\s*:\\s*true", RegexOptions.CultureInvariant | RegexOptions.Compiled);

        /// <summary>
        /// True when the open clipboard carries a known empty-selection whole-line copy marker.
        /// </summary>
        public static bool IsLineCopy(IClipboardReader reader)
            => IsLineCopy(reader, MsDevLineSelectFormat.Value, VisualStudioLineCopyFormat.Value, ChromiumCustomDataFormat.Value);

        /// <summary>
        /// Overload with injectable format IDs for deterministic unit tests.
        /// </summary>
        public static bool IsLineCopy(
            IClipboardReader reader,
            uint msDevLineSelectFormat,
            uint visualStudioLineCopyFormat,
            uint chromiumCustomDataFormat)
        {
            if (reader == null) throw new ArgumentNullException(nameof(reader));

            if ((msDevLineSelectFormat != 0 && reader.IsAvailable(msDevLineSelectFormat))
                || (visualStudioLineCopyFormat != 0 && reader.IsAvailable(visualStudioLineCopyFormat)))
                return true;

            if (chromiumCustomDataFormat == 0 || !reader.IsAvailable(chromiumCustomDataFormat))
                return false;

            return reader.Read(chromiumCustomDataFormat, MaxCustomDataBytes, out byte[]? data) == ClipboardReadStatus.Ok
                && IsVsCodeEmptySelection(data);
        }

        /// <summary>
        /// True when Chromium's pickled UTF-16 custom data contains <c>vscode-editor-data</c>
        /// with <c>"isFromEmptySelection":true</c>.
        /// </summary>
        public static bool IsVsCodeEmptySelection(byte[]? data)
        {
            if (data == null || data.Length < 4) return false;
            string decoded = Encoding.Unicode.GetString(data, 0, data.Length & ~1);
            return decoded.IndexOf(VsCodeEditorData, StringComparison.Ordinal) >= 0
                && EmptySelectionFlag.IsMatch(decoded);
        }
    }
}
