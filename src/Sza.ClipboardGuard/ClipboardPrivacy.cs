using System;
using System.Collections.Generic;
using System.Text;

namespace Sza.ClipboardGuard
{
    /// <summary>
    /// How clipboard content is marked with privacy / exclusion formats (CLIPBOARD-GUARD 0.12 section 7 item I and section 8 item Q).
    /// </summary>
    public enum TransientMarks
    {
        /// <summary>No privacy markers (e.g. a value received from exchange, or text meant to stay).</summary>
        None,
        /// <summary>Only <c>CanIncludeInClipboardHistory = 0</c> and <c>CanUploadToCloudClipboard = 0</c> (remote/VM transient text).</summary>
        HistoryOnly,
        /// <summary><c>ExcludeClipboardContentFromMonitorProcessing</c>, <c>CanIncludeInClipboardHistory = 0</c>, and <c>CanUploadToCloudClipboard = 0</c> (local transient text).</summary>
        All,
        /// <summary>All four markers with DWORD 0 (generated passwords, keys, tokens, PINs).</summary>
        Secret,
    }

    /// <summary>
    /// Privacy markers read from an open clipboard in the same session before reading text.
    /// </summary>
    public struct ClipboardPrivacyMarkers
    {
        public bool ExcludeFromMonitor;
        public bool ViewerIgnore;
        /// <summary>Null when absent; 0 when present and unreadable or explicitly 0; non-zero otherwise.</summary>
        public uint? CanIncludeInHistory;
        /// <summary>Null when absent; 0 when present and unreadable or explicitly 0; non-zero otherwise.</summary>
        public uint? CanUploadToCloud;
    }

    /// <summary>
    /// Privacy marker writers and readers (CLIPBOARD-GUARD 0.12 section 7 item I and section 8 item Q).
    /// </summary>
    public static class ClipboardPrivacy
    {
        public const string ExcludeFromMonitorFormat = ClipboardFormats.ExcludeFromMonitorFormat;
        public const string ViewerIgnoreFormat = ClipboardFormats.ViewerIgnoreFormat;
        public const string CanIncludeInHistoryFormat = ClipboardFormats.CanIncludeInHistoryFormat;
        public const string CanUploadToCloudFormat = ClipboardFormats.CanUploadToCloudFormat;

        /// <summary>
        /// Value a DWORD privacy marker counts as: absent is null, present with readable value keeps it,
        /// and present but unreadable (<paramref name="value"/> null) is 0 ("do not record").
        /// </summary>
        public static uint? MarkerValue(bool present, uint? value) => present ? value ?? 0u : (uint?)null;

        /// <summary>True when a clipboard recorder/history must skip this content.</summary>
        public static bool ShouldSkip(ClipboardPrivacyMarkers markers)
            => markers.ExcludeFromMonitor
               || markers.ViewerIgnore
               || markers.CanIncludeInHistory == 0
               || markers.CanUploadToCloud == 0;

        /// <summary>Selects the transient marker set for local vs. remote/VM targets.</summary>
        public static TransientMarks MarksForTransient(bool remoteTarget)
            => remoteTarget ? TransientMarks.HistoryOnly : TransientMarks.All;

        /// <summary>Builds the exact clipboard marker payloads for <paramref name="marks"/>.</summary>
        public static IReadOnlyList<KeyValuePair<uint, byte[]>> BuildMarkers(TransientMarks marks, ClipboardFormatIds? formats = null)
        {
            if (marks == TransientMarks.None)
                return Array.Empty<KeyValuePair<uint, byte[]>>();

            ClipboardFormatIds ids = formats ?? ClipboardFormatIds.Win32;
            var list = new List<KeyValuePair<uint, byte[]>>(4);

            if ((marks == TransientMarks.All || marks == TransientMarks.Secret) && ids.ExcludeFromMonitor != 0)
                list.Add(new KeyValuePair<uint, byte[]>(ids.ExcludeFromMonitor, BitConverter.GetBytes(0u)));

            if (marks == TransientMarks.Secret && ids.ViewerIgnore != 0)
                list.Add(new KeyValuePair<uint, byte[]>(ids.ViewerIgnore, BitConverter.GetBytes(0u)));

            if (ids.CanIncludeInHistory != 0)
                list.Add(new KeyValuePair<uint, byte[]>(ids.CanIncludeInHistory, BitConverter.GetBytes(0u)));

            if (ids.CanUploadToCloud != 0)
                list.Add(new KeyValuePair<uint, byte[]>(ids.CanUploadToCloud, BitConverter.GetBytes(0u)));

            return list;
        }

        /// <summary>Reads all four privacy markers off an already-open clipboard.</summary>
        public static ClipboardPrivacyMarkers ReadMarkersOpen(IClipboardReader reader, ClipboardFormatIds? formats = null)
        {
            if (reader == null) throw new ArgumentNullException(nameof(reader));
            ClipboardFormatIds ids = formats ?? ClipboardFormatIds.Win32;

            bool excludePresent = ids.ExcludeFromMonitor != 0 && reader.IsAvailable(ids.ExcludeFromMonitor);
            bool ignorePresent = ids.ViewerIgnore != 0 && reader.IsAvailable(ids.ViewerIgnore);

            return new ClipboardPrivacyMarkers
            {
                ExcludeFromMonitor = excludePresent,
                ViewerIgnore = ignorePresent,
                CanIncludeInHistory = ReadDwordMarkerOpen(reader, ids.CanIncludeInHistory),
                CanUploadToCloud = ReadDwordMarkerOpen(reader, ids.CanUploadToCloud),
            };
        }

        /// <summary>
        /// Single-open history read: inspects sequence and privacy markers first, and returns
        /// immediately without ever reading <c>CF_UNICODETEXT</c> when <see cref="ShouldSkip"/> is true.
        /// </summary>
        public static bool TryReadForHistory(
            IClipboardReader reader,
            int maxBytes,
            out string text,
            out ClipboardPrivacyMarkers markers,
            out uint sequence,
            out bool tooLarge,
            ClipboardFormatIds? formats = null)
        {
            if (reader == null) throw new ArgumentNullException(nameof(reader));
            text = string.Empty;
            markers = default;
            sequence = 0;
            tooLarge = false;

            if (!reader.Open())
                return false;

            try
            {
                sequence = reader.Sequence();
                markers = ReadMarkersOpen(reader, formats);
                if (ShouldSkip(markers))
                    return true;

                if (!reader.IsAvailable(ClipboardFormats.CfUnicodeText))
                    return true;

                int boundedMaxBytes = maxBytes < 0 ? 0 : maxBytes;
                ClipboardReadStatus status = reader.Read(ClipboardFormats.CfUnicodeText, boundedMaxBytes, out byte[]? raw);
                if (status == ClipboardReadStatus.TooLarge)
                {
                    tooLarge = true;
                    return true;
                }
                if (status == ClipboardReadStatus.Empty)
                    return true;
                if (status != ClipboardReadStatus.Ok || raw == null)
                    return false;

                int evenLength = raw.Length & ~1;
                if (evenLength <= 0)
                    return true;

                string decoded = Encoding.Unicode.GetString(raw, 0, evenLength);
                int nul = decoded.IndexOf('\0');
                text = nul >= 0 ? decoded.Substring(0, nul) : decoded;
                return true;
            }
            finally
            {
                reader.Close();
            }
        }

        private static uint? ReadDwordMarkerOpen(IClipboardReader reader, uint format)
        {
            if (format == 0 || !reader.IsAvailable(format))
                return null;

            ClipboardReadStatus status = reader.Read(format, sizeof(uint), out byte[]? data);
            if (status != ClipboardReadStatus.Ok || data == null || data.Length < sizeof(uint))
                return 0u;

            return BitConverter.ToUInt32(data, 0);
        }
    }
}
