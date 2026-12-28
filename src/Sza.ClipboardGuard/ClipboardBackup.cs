using System;
using System.Collections.Generic;
using System.Text;

namespace Sza.ClipboardGuard
{
    /// <summary>
    /// Snapshot of what the clipboard held before a borrowing operation: text, image, file list,
    /// and the companions that preserve privacy markers and Cut semantics (CLIPBOARD-GUARD 0.12 section 7 item D).
    /// </summary>
    public sealed class ClipboardBackup
    {
        public ClipboardBackup(
            bool hadText,
            string? text,
            byte[]? image = null,
            byte[]? files = null,
            IReadOnlyList<KeyValuePair<uint, byte[]>>? companions = null,
            uint sequence = 0,
            bool unreadable = false,
            bool wasEmpty = false,
            ClipboardFailureReason failureReason = ClipboardFailureReason.None)
            : this(
                hadText,
                text == null ? null : Win32Clipboard.UnicodeBytes(text),
                image,
                files,
                companions,
                sequence,
                unreadable,
                wasEmpty,
                unreadable && failureReason == ClipboardFailureReason.None ? ClipboardFailureReason.UnreadableBackup : failureReason,
                raw: true)
        {
        }

        private ClipboardBackup(
            bool hadText,
            byte[]? textBytes,
            byte[]? image,
            byte[]? files,
            IReadOnlyList<KeyValuePair<uint, byte[]>>? companions,
            uint sequence,
            bool unreadable,
            bool wasEmpty,
            ClipboardFailureReason failureReason,
            bool raw)
        {
            HadText = hadText;
            TextBytes = textBytes;
            Image = image;
            Files = files;
            Companions = companions ?? Array.Empty<KeyValuePair<uint, byte[]>>();
            Sequence = sequence;
            Unreadable = unreadable;
            WasEmpty = wasEmpty;
            FailureReason = failureReason;
        }

        /// <summary>Creates a backup from raw clipboard format bytes without re-encoding text.</summary>
        public static ClipboardBackup FromRaw(
            bool hadText,
            byte[]? textBytes,
            byte[]? image,
            byte[]? files,
            IReadOnlyList<KeyValuePair<uint, byte[]>>? companions,
            uint sequence,
            bool unreadable,
            bool wasEmpty = false,
            ClipboardFailureReason failureReason = ClipboardFailureReason.None)
            => new ClipboardBackup(
                hadText,
                textBytes,
                image,
                files,
                companions,
                sequence,
                unreadable,
                wasEmpty,
                unreadable && failureReason == ClipboardFailureReason.None ? ClipboardFailureReason.UnreadableBackup : failureReason,
                raw: true);

        public bool HadText { get; }
        public byte[]? TextBytes { get; }

        public string? Text
        {
            get
            {
                if (TextBytes == null) return null;
                string raw = Encoding.Unicode.GetString(TextBytes, 0, TextBytes.Length & ~1);
                int nul = raw.IndexOf('\0');
                return nul >= 0 ? raw.Substring(0, nul) : raw;
            }
        }

        public byte[]? Image { get; }
        public byte[]? Files { get; }
        public IReadOnlyList<KeyValuePair<uint, byte[]>> Companions { get; }
        public uint Sequence { get; }
        public bool Unreadable { get; }
        public ClipboardFailureReason FailureReason { get; }

        /// <summary>True when there is restorable content. Companions alone are not content.</summary>
        public bool HasContent => (HadText && TextBytes != null) || Image != null || Files != null;

        /// <summary>True when the clipboard held zero formats when backed up.</summary>
        public bool WasEmpty { get; }

        /// <summary>True when restore should write back content or re-empty an originally empty clipboard.</summary>
        public bool Restorable => HasContent || WasEmpty;

        /// <summary>Builds the ordered list of payloads to restore in a single open/empty/refill pass.</summary>
        public IReadOnlyList<KeyValuePair<uint, byte[]>> BuildRestorePayloads()
        {
            if (!HasContent) return Array.Empty<KeyValuePair<uint, byte[]>>();

            var payloads = new List<KeyValuePair<uint, byte[]>>(3 + Companions.Count);
            if (HadText && TextBytes != null)
                payloads.Add(new KeyValuePair<uint, byte[]>(ClipboardFormats.CfUnicodeText, TextBytes));
            if (Image != null)
                payloads.Add(new KeyValuePair<uint, byte[]>(ClipboardFormats.CfDib, Image));
            if (Files != null)
                payloads.Add(new KeyValuePair<uint, byte[]>(ClipboardFormats.CfHDrop, Files));
            for (int i = 0; i < Companions.Count; i++)
                payloads.Add(Companions[i]);
            return payloads;
        }
    }

    /// <summary>Detailed outcome of an atomic in-open restore attempt.</summary>
    public readonly struct ClipboardRestoreResult
    {
        public ClipboardRestoreResult(RestoreAction action, bool opened, bool written, ClipboardFailureReason failureReason)
        {
            Action = action;
            Opened = opened;
            Written = written;
            FailureReason = failureReason;
        }

        public RestoreAction Action { get; }
        public bool Opened { get; }
        public bool Written { get; }
        public ClipboardFailureReason FailureReason { get; }
    }

    /// <summary>
    /// Single-pass atomic backup and restore engine (CLIPBOARD-GUARD 0.12 section 7 items D, F, and J).
    /// </summary>
    public static class ClipboardBackupEngine
    {
        public const int MaxBackupTextBytes = 64 * 1024 * 1024;
        public const int MaxBackupImageBytes = 64 * 1024 * 1024;
        public const int MaxBackupFilesBytes = 64 * 1024 * 1024;
        public const int MaxCompanionBytes = 1024 * 1024;

        /// <summary>
        /// Captures the clipboard in one open session. Refuses (marks <see cref="ClipboardBackup.Unreadable"/>)
        /// when locked while holding formats, when text cannot be read or exceeds 64 MB, or when picture/file list
        /// exceeds 64 MB. Unrendered pictures/file lists are dropped without refusing. A session taken over by a later
        /// call refuses too: the sequence number read afterwards would describe that call's content, not this backup.
        /// </summary>
        public static ClipboardBackup Capture(
            IClipboardReader reader,
            ClipboardFormatIds? formats = null,
            Action<string>? log = null)
        {
            if (reader == null) throw new ArgumentNullException(nameof(reader));
            ClipboardFormatIds ids = formats ?? ClipboardFormatIds.Win32;

            uint sequence = reader.Sequence();
            int count = reader.CountFormats();
            if (!reader.Open())
            {
                bool unreadable = count > 0;
                return ClipboardBackup.FromRaw(
                    hadText: false,
                    textBytes: null,
                    image: null,
                    files: null,
                    companions: Array.Empty<KeyValuePair<uint, byte[]>>(),
                    sequence: sequence,
                    unreadable: unreadable,
                    wasEmpty: count == 0,
                    failureReason: unreadable ? ClipboardFailureReason.ClipboardBusy : ClipboardFailureReason.None);
            }

            bool hadText;
            bool failed = false;
            bool wasEmpty;
            ClipboardFailureReason reason = ClipboardFailureReason.None;
            byte[]? text = null;
            byte[]? image = null;
            byte[]? files = null;
            List<KeyValuePair<uint, byte[]>> companions;

            try
            {
                wasEmpty = reader.CountFormats() == 0;

                hadText = reader.IsAvailable(ClipboardFormats.CfUnicodeText);
                if (hadText)
                {
                    ClipboardReadStatus textStatus = reader.Read(ClipboardFormats.CfUnicodeText, MaxBackupTextBytes, out text);
                    if (textStatus != ClipboardReadStatus.Ok)
                    {
                        text = null;
                        if (textStatus == ClipboardReadStatus.TooLarge)
                        {
                            failed = true;
                            reason = ClipboardFailureReason.OverCap;
                            log?.Invoke(ClipboardLogHelper.FormatEvent("backup", "text", MaxBackupTextBytes + 1L, ClipboardFailureReason.OverCap));
                        }
                        else if (textStatus == ClipboardReadStatus.Failed)
                        {
                            failed = true;
                            reason = ClipboardFailureReason.OwnerDidNotRender;
                            log?.Invoke(ClipboardLogHelper.FormatEvent("backup", "text", 0, ClipboardFailureReason.OwnerDidNotRender));
                        }
                    }
                }

                if (reader.IsAvailable(ClipboardFormats.CfDib))
                {
                    if (ReadOptionalContent(reader, ClipboardFormats.CfDib, MaxBackupImageBytes, "image", log, out image))
                    {
                        failed = true;
                        if (reason == ClipboardFailureReason.None) reason = ClipboardFailureReason.OverCap;
                    }
                }

                if (reader.IsAvailable(ClipboardFormats.CfHDrop))
                {
                    if (ReadOptionalContent(reader, ClipboardFormats.CfHDrop, MaxBackupFilesBytes, "files", log, out files))
                    {
                        failed = true;
                        if (reason == ClipboardFailureReason.None) reason = ClipboardFailureReason.OverCap;
                    }
                }

                companions = ReadCompanions(reader, ids);
                // Reading a delay-rendered format may advance the sequence number; record it after the last read.
                sequence = reader.Sequence();

                if (reader is IClipboardSessionState state && state.SessionLost)
                {
                    failed = true;
                    reason = ClipboardFailureReason.OwnerDidNotRender;
                    // Half a clipboard must not be restorable either, whoever asks.
                    text = image = files = null;
                    wasEmpty = false;
                    log?.Invoke(ClipboardLogHelper.FormatEvent("backup", "session", 0, ClipboardFailureReason.OwnerDidNotRender));
                }
            }
            finally
            {
                reader.Close();
            }

            // Read once more after close in case rendering landed on close.
            sequence = reader.Sequence();
            return ClipboardBackup.FromRaw(hadText, text, image, files, companions, sequence, failed, wasEmpty, reason);
        }

        /// <summary>
        /// Decides and executes an atomic single-pass restore inside one clipboard open session.
        /// </summary>
        public static ClipboardRestoreResult RestoreDetailed(
            IClipboardAccess clipboard,
            ClipboardBackup backup,
            Func<uint, bool?>? stillOurs = null,
            Action<string>? log = null)
        {
            if (clipboard == null) throw new ArgumentNullException(nameof(clipboard));
            if (backup == null) throw new ArgumentNullException(nameof(backup));

            if (stillOurs == null && clipboard.Sequence() == backup.Sequence)
                return new ClipboardRestoreResult(RestoreAction.Unchanged, opened: false, written: false, ClipboardFailureReason.None);

            if (!clipboard.Open())
            {
                log?.Invoke(ClipboardLogHelper.FormatEvent("restore", "clipboard", 0, ClipboardFailureReason.ClipboardBusy));
                return new ClipboardRestoreResult(RestoreAction.NothingToRestore, opened: false, written: false, ClipboardFailureReason.ClipboardBusy);
            }

            try
            {
                uint current = clipboard.Sequence();
                bool? ours = stillOurs != null ? stillOurs(current) : null;
                RestoreAction action = ClipboardRestore.Plan(backup.Sequence, backup.Restorable, current, ours);

                if (action != RestoreAction.Restore)
                {
                    if (action == RestoreAction.TakenOver)
                        log?.Invoke(ClipboardLogHelper.FormatEvent("restore", "clipboard", 0, ClipboardFailureReason.TakenOver));
                    return new ClipboardRestoreResult(action, opened: true, written: false, ClipboardFailureReason.None);
                }

                if (!clipboard.Empty())
                    return new ClipboardRestoreResult(action, opened: true, written: false, ClipboardFailureReason.WriteFailed);

                bool all = true;
                IReadOnlyList<KeyValuePair<uint, byte[]>> payloads = backup.BuildRestorePayloads();
                for (int i = 0; i < payloads.Count; i++)
                {
                    KeyValuePair<uint, byte[]> item = payloads[i];
                    if (item.Value != null)
                        all &= clipboard.SetData(item.Key, item.Value);
                }

                return new ClipboardRestoreResult(
                    action,
                    opened: true,
                    written: all,
                    failureReason: all ? ClipboardFailureReason.None : ClipboardFailureReason.WriteFailed);
            }
            finally
            {
                clipboard.Close();
            }
        }

        /// <summary>Convenience wrapper returning only the <see cref="RestoreAction"/>.</summary>
        public static RestoreAction Restore(
            IClipboardAccess clipboard,
            ClipboardBackup backup,
            Func<uint, bool?>? stillOurs = null,
            Action<string>? log = null)
            => RestoreDetailed(clipboard, backup, stillOurs, log).Action;

        private static bool ReadOptionalContent(
            IClipboardReader reader,
            uint format,
            int maxBytes,
            string kind,
            Action<string>? log,
            out byte[]? data)
        {
            ClipboardReadStatus status = reader.Read(format, maxBytes, out data);
            if (status != ClipboardReadStatus.Ok) data = null;

            if (status == ClipboardReadStatus.Failed)
                log?.Invoke(ClipboardLogHelper.FormatEvent("backup", kind, 0, ClipboardFailureReason.OwnerDidNotRender));
            else if (status == ClipboardReadStatus.TooLarge)
                log?.Invoke(ClipboardLogHelper.FormatEvent("backup", kind, maxBytes + 1L, ClipboardFailureReason.OverCap));

            return status == ClipboardReadStatus.TooLarge;
        }

        private static List<KeyValuePair<uint, byte[]>> ReadCompanions(IClipboardReader reader, ClipboardFormatIds ids)
        {
            var companions = new List<KeyValuePair<uint, byte[]>>();

            uint[] plainFormats = { ClipboardFormats.CfLocale, ids.PreferredDropEffect, ids.ShellIdListArray };
            for (int i = 0; i < plainFormats.Length; i++)
            {
                uint format = plainFormats[i];
                if (format == 0 || !reader.IsAvailable(format)) continue;
                if (reader.Read(format, MaxCompanionBytes, out byte[]? data) == ClipboardReadStatus.Ok && data != null)
                    companions.Add(new KeyValuePair<uint, byte[]>(format, data));
            }

            uint[] markerFormats = { ids.ExcludeFromMonitor, ids.ViewerIgnore, ids.CanIncludeInHistory, ids.CanUploadToCloud };
            for (int i = 0; i < markerFormats.Length; i++)
            {
                uint marker = markerFormats[i];
                if (marker == 0 || !reader.IsAvailable(marker)) continue;

                bool isDwordMarker = marker == ids.CanIncludeInHistory || marker == ids.CanUploadToCloud;
                bool readOk = reader.Read(marker, MaxCompanionBytes, out byte[]? data) == ClipboardReadStatus.Ok && data != null;
                bool usable = readOk && (!isDwordMarker || data!.Length >= sizeof(uint));
                companions.Add(new KeyValuePair<uint, byte[]>(marker, usable ? data! : BitConverter.GetBytes(0u)));
            }

            return companions;
        }
    }
}
