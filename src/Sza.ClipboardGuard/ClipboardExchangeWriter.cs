using System;
using System.Collections.Generic;
using System.Text;

namespace Sza.ClipboardGuard
{
    /// <summary>
    /// Single-pass clipboard writers for received exchange values (unmarked, item Q) and privacy-marked
    /// secret / transient text (item I).
    /// </summary>
    public static class ClipboardExchangeWriter
    {
        private const int DropEffectCopy = 1;
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false, false);

        /// <summary>Places received UTF-8 text as CRLF <c>CF_UNICODETEXT</c> with zero privacy markers.</summary>
        public static ClipboardOperationResult WriteReceivedText(IClipboardAccess clipboard, byte[] utf8)
        {
            if (clipboard == null) throw new ArgumentNullException(nameof(clipboard));
            if (utf8 == null) throw new ArgumentNullException(nameof(utf8));

            string text = Utf8NoBom.GetString(utf8);
            string crlf = ClipboardExchangeReader.NormalizeLineEndsToCrlf(text);
            var payloads = new[]
            {
                new KeyValuePair<uint, byte[]>(ClipboardFormats.CfUnicodeText, Win32Clipboard.UnicodeBytes(crlf)),
            };
            return WriteSinglePass(clipboard, payloads);
        }

        /// <summary>Places a received image as <c>PNG</c> + <c>CF_DIB</c> in one pass with zero privacy markers.</summary>
        public static ClipboardOperationResult WriteReceivedImage(
            IClipboardAccess clipboard,
            byte[] png,
            byte[] dib,
            ClipboardFormatIds? formats = null)
        {
            if (clipboard == null) throw new ArgumentNullException(nameof(clipboard));
            if (png == null) throw new ArgumentNullException(nameof(png));
            if (dib == null) throw new ArgumentNullException(nameof(dib));

            ClipboardFormatIds ids = formats ?? ClipboardFormatIds.Win32;
            var payloads = new List<KeyValuePair<uint, byte[]>>(2);
            if (ids.Png != 0)
                payloads.Add(new KeyValuePair<uint, byte[]>(ids.Png, png));
            payloads.Add(new KeyValuePair<uint, byte[]>(ClipboardFormats.CfDib, dib));
            return WriteSinglePass(clipboard, payloads);
        }

        /// <summary>Places a received file as <c>CF_HDROP</c> + <c>Preferred DropEffect = copy</c> in one pass with zero privacy markers.</summary>
        public static ClipboardOperationResult WriteReceivedFile(
            IClipboardAccess clipboard,
            string path,
            ClipboardFormatIds? formats = null)
        {
            if (clipboard == null) throw new ArgumentNullException(nameof(clipboard));
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("Path must not be empty.", nameof(path));

            ClipboardFormatIds ids = formats ?? ClipboardFormatIds.Win32;
            var payloads = new List<KeyValuePair<uint, byte[]>>(2)
            {
                new KeyValuePair<uint, byte[]>(ClipboardFormats.CfHDrop, ClipboardExchangeReader.BuildDropFiles(path)),
            };
            if (ids.PreferredDropEffect != 0)
                payloads.Add(new KeyValuePair<uint, byte[]>(ids.PreferredDropEffect, BitConverter.GetBytes(DropEffectCopy)));
            return WriteSinglePass(clipboard, payloads);
        }

        /// <summary>Places secret text with all four privacy markers (CLIPBOARD-GUARD 0.12 section 7 item I).</summary>
        public static ClipboardOperationResult WriteSecretText(
            IClipboardAccess clipboard,
            string text,
            uint locale = 0,
            ClipboardFormatIds? formats = null)
            => WriteMarkedText(clipboard, text, locale, TransientMarks.Secret, formats);

        /// <summary>Places transient text marked for local (<see cref="TransientMarks.All"/>) or remote/VM (<see cref="TransientMarks.HistoryOnly"/>).</summary>
        public static ClipboardOperationResult WriteTransientText(
            IClipboardAccess clipboard,
            string text,
            bool remoteTarget,
            uint locale = 0,
            ClipboardFormatIds? formats = null)
            => WriteMarkedText(clipboard, text, locale, ClipboardPrivacy.MarksForTransient(remoteTarget), formats);

        private static ClipboardOperationResult WriteMarkedText(
            IClipboardAccess clipboard,
            string text,
            uint locale,
            TransientMarks marks,
            ClipboardFormatIds? formats)
        {
            if (clipboard == null) throw new ArgumentNullException(nameof(clipboard));
            if (text == null) throw new ArgumentNullException(nameof(text));

            var payloads = new List<KeyValuePair<uint, byte[]>>(6)
            {
                new KeyValuePair<uint, byte[]>(ClipboardFormats.CfUnicodeText, Win32Clipboard.UnicodeBytes(text)),
            };
            if (locale != 0)
                payloads.Add(new KeyValuePair<uint, byte[]>(ClipboardFormats.CfLocale, Win32Clipboard.DwordBytes(locale)));

            IReadOnlyList<KeyValuePair<uint, byte[]>> markers = ClipboardPrivacy.BuildMarkers(marks, formats);
            for (int i = 0; i < markers.Count; i++)
                payloads.Add(markers[i]);

            return WriteSinglePass(clipboard, payloads);
        }

        private static ClipboardOperationResult WriteSinglePass(
            IClipboardAccess clipboard,
            IReadOnlyList<KeyValuePair<uint, byte[]>> payloads)
        {
            if (!clipboard.Open())
                return ClipboardOperationResult.Fail(ClipboardFailureReason.ClipboardBusy);

            try
            {
                if (!clipboard.Empty())
                    return ClipboardOperationResult.Fail(ClipboardFailureReason.WriteFailed);

                bool all = true;
                for (int i = 0; i < payloads.Count; i++)
                    all &= clipboard.SetData(payloads[i].Key, payloads[i].Value);

                return all
                    ? ClipboardOperationResult.Ok()
                    : ClipboardOperationResult.Fail(ClipboardFailureReason.WriteFailed);
            }
            finally
            {
                clipboard.Close();
            }
        }
    }
}
