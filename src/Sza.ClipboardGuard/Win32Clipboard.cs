using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Sza.ClipboardGuard
{
    /// <summary>What a capture read found on the clipboard in one open session.</summary>
    public struct ClipboardCaptureRead
    {
        public string Text;
        public bool TooLarge;
        public bool LineCopy;
        public uint Locale;
    }

    /// <summary>
    /// Direct, pump-free Win32 clipboard access: one bounded 12 x 15 ms wait for both the other sessions of the
    /// process and <c>OpenClipboard</c>, and unconditional <c>CloseClipboard</c> (CLIPBOARD-GUARD 0.12 rules 1-4,
    /// section 7 items A-C, I, J and section 8 item N). A read whose owner has not answered for
    /// <see cref="StuckReadMs"/> gives the clipboard up to the next call; see <see cref="ClipboardSessionGate"/>.
    /// </summary>
    public static class Win32Clipboard
    {
        public const int OpenRetryCount = 12;
        public const int OpenRetryDelayMs = 15;

        /// <summary>The longest wait for another session of this process: the open budget itself, not an extra one.</summary>
        public const int SessionWaitMs = OpenRetryCount * OpenRetryDelayMs;

        /// <summary>
        /// How old a session must be, while waiting for the clipboard's owner, before the next call may take the
        /// clipboard over (item N: a render not answered within 5 seconds is abandoned).
        /// </summary>
        public const int StuckReadMs = 5000;

        private const uint GMEM_MOVEABLE = 0x0002;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool OpenClipboard(IntPtr hWndNewOwner);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool CloseClipboard();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool EmptyClipboard();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr GetClipboardData(uint uFormat);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

        [DllImport("user32.dll")]
        private static extern bool IsClipboardFormatAvailable(uint format);

        [DllImport("user32.dll")]
        private static extern int CountClipboardFormats();

        [DllImport("user32.dll")]
        private static extern uint GetClipboardSequenceNumber();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalFree(IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalLock(IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalUnlock(IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern UIntPtr GlobalSize(IntPtr hMem);

        private static readonly ClipboardSessionGate Sessions = new ClipboardSessionGate(
            open: () => OpenClipboard(IntPtr.Zero),
            close: () => CloseClipboard(),
            nowMs: () => Stopwatch.GetTimestamp() / (Stopwatch.Frequency / 1000),
            sleep: Thread.Sleep,
            attempts: OpenRetryCount,
            delayMs: OpenRetryDelayMs,
            stuckAfterMs: StuckReadMs);

        /// <summary>The live Win32 clipboard behind <see cref="IClipboardAccess"/>.</summary>
        public static readonly IClipboardAccess Default = new Win32ClipboardAccess();

        /// <summary>The live Win32 clipboard behind <see cref="IClipboardReader"/>.</summary>
        public static IClipboardReader Reader => Default;

        public static uint GetSequenceNumber() => GetClipboardSequenceNumber();
        public static int GetFormatCount() => CountClipboardFormats();

        /// <summary>Encodes <paramref name="text"/> as UTF-16LE with a terminating NUL, preserving line endings.</summary>
        public static byte[] UnicodeBytes(string text)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));
            var bytes = new byte[(text.Length + 1) * sizeof(char)];
            Encoding.Unicode.GetBytes(text, 0, text.Length, bytes, 0);
            return bytes;
        }

        /// <summary>Encodes a 32-bit unsigned integer as four little-endian bytes.</summary>
        public static byte[] DwordBytes(uint value) => BitConverter.GetBytes(value);

        /// <summary>Allocates a movable global block holding <paramref name="data"/>; caller owns it until transferred.</summary>
        public static IntPtr AllocBytes(byte[] data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            IntPtr hMem = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)(uint)Math.Max(data.Length, 1));
            if (hMem == IntPtr.Zero) return IntPtr.Zero;

            IntPtr dst = GlobalLock(hMem);
            if (dst == IntPtr.Zero)
            {
                GlobalFree(hMem);
                return IntPtr.Zero;
            }
            try
            {
                if (data.Length > 0)
                    Marshal.Copy(data, 0, dst, data.Length);
            }
            finally
            {
                GlobalUnlock(hMem);
            }
            return hMem;
        }

        /// <summary>Frees a global block that was not transferred to the clipboard.</summary>
        public static void FreeBytes(IntPtr hMem)
        {
            if (hMem != IntPtr.Zero) GlobalFree(hMem);
        }

        /// <summary>Writes <c>CF_LOCALE</c> and privacy markers onto an already-open and emptied clipboard.</summary>
        public static void SetCompanionsOpen(uint locale, TransientMarks marks, ClipboardFormatIds? formats = null)
        {
            if (locale != 0)
                SetBytesOpen(ClipboardFormats.CfLocale, DwordBytes(locale));

            IReadOnlyList<KeyValuePair<uint, byte[]>> markers = ClipboardPrivacy.BuildMarkers(marks, formats);
            for (int i = 0; i < markers.Count; i++)
                SetBytesOpen(markers[i].Key, markers[i].Value);
        }

        /// <summary>Reads <c>CF_UNICODETEXT</c> verbatim (no line-ending rewrite).</summary>
        public static bool TryGetText(out string text)
        {
            text = string.Empty;
            if (!OpenWithRetry()) return false;
            try
            {
                string? read = ReadOpenText(int.MaxValue, out _);
                if (read == null) return false;
                text = read;
                return true;
            }
            finally { EndSession(); }
        }

        /// <summary>Typed read returning <see cref="ClipboardOperationResult{T}"/>.</summary>
        public static ClipboardOperationResult<string> ReadText(int maxChars = int.MaxValue)
        {
            if (!OpenWithRetry())
                return ClipboardOperationResult<string>.Fail(ClipboardFailureReason.ClipboardBusy);
            try
            {
                string? read = ReadOpenText(maxChars, out bool tooLarge);
                if (tooLarge)
                    return ClipboardOperationResult<string>.Fail(ClipboardFailureReason.OverCap);
                if (read == null)
                    return ClipboardOperationResult<string>.Fail(ClipboardFailureReason.OwnerDidNotRender);
                return ClipboardOperationResult<string>.Ok(read);
            }
            finally { EndSession(); }
        }

        /// <summary>
        /// Single-open history read: sequence, privacy markers, and text (only when no marker skips).
        /// </summary>
        public static bool TryReadForHistory(
            int maxBytes,
            out string text,
            out ClipboardPrivacyMarkers markers,
            out uint sequence,
            out bool tooLarge)
            => ClipboardPrivacy.TryReadForHistory(Default, maxBytes, out text, out markers, out sequence, out tooLarge);

        /// <summary>Single-open capture read for selection transforms.</summary>
        public static bool TryReadCapture(int maxChars, out ClipboardCaptureRead read)
        {
            read = new ClipboardCaptureRead { Text = string.Empty };
            if (!OpenWithRetry()) return false;
            try
            {
                string? text = ReadOpenText(maxChars, out read.TooLarge);
                if (text == null) return false;
                read.Text = text;
                read.LineCopy = LineCopyMarkers.IsLineCopy(Default);
                read.Locale = ReadDwordOpen(ClipboardFormats.CfLocale) ?? 0u;
                // Lost on the markers, "not a line copy" would be a guess.
                return !Sessions.IsLost;
            }
            finally { EndSession(); }
        }

        /// <summary>Replaces clipboard contents with <paramref name="text"/> (empty clears it).</summary>
        public static bool TrySetText(string text, uint locale = 0, TransientMarks marks = TransientMarks.None)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));
            if (!OpenWithRetry()) return false;
            try
            {
                if (!EmptyOpen()) return false;
                if (text.Length == 0) return true;
                if (!SetBytesOpen(ClipboardFormats.CfUnicodeText, UnicodeBytes(text))) return false;
                SetCompanionsOpen(locale, marks);
                return true;
            }
            finally { EndSession(); }
        }

        /// <summary>Typed write returning <see cref="ClipboardOperationResult"/>.</summary>
        public static ClipboardOperationResult WriteText(string text, uint locale = 0, TransientMarks marks = TransientMarks.None)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));
            if (!OpenWithRetry())
                return ClipboardOperationResult.Fail(ClipboardFailureReason.ClipboardBusy);
            try
            {
                if (!EmptyOpen())
                    return ClipboardOperationResult.Fail(ClipboardFailureReason.WriteFailed);
                if (text.Length == 0)
                    return ClipboardOperationResult.Ok();
                if (!SetBytesOpen(ClipboardFormats.CfUnicodeText, UnicodeBytes(text)))
                    return ClipboardOperationResult.Fail(ClipboardFailureReason.WriteFailed);
                SetCompanionsOpen(locale, marks);
                return ClipboardOperationResult.Ok();
            }
            finally { EndSession(); }
        }

        /// <summary>
        /// Reads raw bytes for <paramref name="format"/>; false only when the clipboard could not be opened or a
        /// later call took it over while the owner was not answering.
        /// </summary>
        public static bool TryGetBytes(uint format, out byte[]? data, int maxBytes = int.MaxValue)
        {
            data = null;
            if (!OpenWithRetry()) return false;
            try
            {
                if (format == 0 || !IsClipboardFormatAvailable(format)) return true;
                ReadOpenBytes(format, maxBytes, out data);
                return !Sessions.IsLost;
            }
            finally { EndSession(); }
        }

        /// <summary>Replaces clipboard with multiple formats in one open/empty/refill pass.</summary>
        public static bool Restore(IEnumerable<KeyValuePair<uint, byte[]>> payloads)
            => RestoreIf(_ => true, payloads);

        /// <summary>
        /// Replaces clipboard with multiple formats, evaluating <paramref name="shouldRestore"/> inside the open session.
        /// </summary>
        public static bool RestoreIf(Func<uint, bool> shouldRestore, IEnumerable<KeyValuePair<uint, byte[]>> payloads)
        {
            if (shouldRestore == null) throw new ArgumentNullException(nameof(shouldRestore));
            if (payloads == null) throw new ArgumentNullException(nameof(payloads));
            if (!OpenWithRetry()) return false;
            try
            {
                if (!shouldRestore(GetClipboardSequenceNumber())) return false;
                if (!EmptyOpen()) return false;
                bool all = true;
                foreach (KeyValuePair<uint, byte[]> payload in payloads)
                {
                    if (payload.Value != null)
                        all &= SetBytesOpen(payload.Key, payload.Value);
                }
                return all;
            }
            finally { EndSession(); }
        }

        /// <summary>Replaces clipboard with PNG and CF_DIB in a single pass.</summary>
        public static bool TrySetImage(byte[] png, byte[] dib)
        {
            if (png == null) throw new ArgumentNullException(nameof(png));
            if (dib == null) throw new ArgumentNullException(nameof(dib));
            uint pngFormat = ClipboardFormats.Png;
            var payloads = new List<KeyValuePair<uint, byte[]>>(2);
            if (pngFormat != 0)
                payloads.Add(new KeyValuePair<uint, byte[]>(pngFormat, png));
            payloads.Add(new KeyValuePair<uint, byte[]>(ClipboardFormats.CfDib, dib));
            return Restore(payloads) && pngFormat != 0;
        }

        public static bool TryClear()
        {
            if (!OpenWithRetry()) return false;
            try { return EmptyOpen(); }
            finally { EndSession(); }
        }

        private static bool OpenWithRetry() => Sessions.Open();

        private static void EndSession() => Sessions.Close();

        /// <summary>
        /// The only call that may wait for the clipboard's owner. False when the session was lost before or during
        /// it; <paramref name="handle"/> is then zero, because the later session may have freed the block.
        /// </summary>
        private static bool TryGetDataHandle(uint format, out IntPtr handle)
        {
            handle = IntPtr.Zero;
            if (!Sessions.BeginRender()) return false;
            IntPtr rendered = IntPtr.Zero;
            bool kept = false;
            try { rendered = GetClipboardData(format); }
            finally { kept = Sessions.EndRender(); }
            if (kept) handle = rendered;
            return kept;
        }

        private static uint? ReadDwordOpen(uint format)
        {
            if (format == 0 || !IsClipboardFormatAvailable(format)) return null;
            if (!TryGetDataHandle(format, out IntPtr handle) || handle == IntPtr.Zero) return null;
            if (GlobalSize(handle).ToUInt64() < sizeof(uint)) return null;
            IntPtr ptr = GlobalLock(handle);
            if (ptr == IntPtr.Zero) return null;
            try { return unchecked((uint)Marshal.ReadInt32(ptr)); }
            finally { GlobalUnlock(handle); }
        }

        private static string? ReadOpenText(int maxChars, out bool tooLarge)
        {
            tooLarge = false;
            if (!TryGetDataHandle(ClipboardFormats.CfUnicodeText, out IntPtr handle))
                return null;
            if (handle == IntPtr.Zero)
                return string.Empty;

            ulong sizeChars = GlobalSize(handle).ToUInt64() / sizeof(char);
            if (maxChars < int.MaxValue && sizeChars > (ulong)maxChars + 1UL)
            {
                tooLarge = true;
                return string.Empty;
            }

            IntPtr ptr = GlobalLock(handle);
            if (ptr == IntPtr.Zero) return null;
            try
            {
                int chars = (int)Math.Min(sizeChars, int.MaxValue);
                if (chars <= 0) return string.Empty;
                string raw = Marshal.PtrToStringUni(ptr, chars) ?? string.Empty;
                int nul = raw.IndexOf('\0');
                return nul >= 0 ? raw.Substring(0, nul) : raw;
            }
            finally { GlobalUnlock(handle); }
        }

        private static ClipboardReadStatus ReadOpenBytes(uint format, int maxBytes, out byte[]? data)
        {
            data = null;
            if (!TryGetDataHandle(format, out IntPtr handle) || handle == IntPtr.Zero)
                return ClipboardReadStatus.Failed;

            ulong size = GlobalSize(handle).ToUInt64();
            if (size == 0)
                return ClipboardReadStatus.Empty;
            if (maxBytes < 0 || size > (ulong)maxBytes)
                return ClipboardReadStatus.TooLarge;

            IntPtr ptr = GlobalLock(handle);
            if (ptr == IntPtr.Zero)
                return ClipboardReadStatus.Failed;
            try
            {
                var bytes = new byte[size];
                Marshal.Copy(ptr, bytes, 0, bytes.Length);
                data = bytes;
                return ClipboardReadStatus.Ok;
            }
            finally { GlobalUnlock(handle); }
        }

        private static bool EmptyOpen() => !Sessions.IsLost && EmptyClipboard();

        private static bool SetBytesOpen(uint format, byte[] data)
        {
            if (Sessions.IsLost) return false;
            IntPtr hMem = AllocBytes(data);
            if (hMem == IntPtr.Zero) return false;
            if (SetClipboardData(format, hMem) == IntPtr.Zero)
            {
                GlobalFree(hMem);
                return false;
            }
            return true;
        }

        private sealed class Win32ClipboardAccess : IClipboardAccess, IClipboardSessionState
        {
            public bool SessionLost => Sessions.IsLost;
            public int CountFormats() => CountClipboardFormats();
            public bool Open() => OpenWithRetry();
            public void Close() => EndSession();
            public uint Sequence() => GetClipboardSequenceNumber();
            public bool IsAvailable(uint format) => format != 0 && IsClipboardFormatAvailable(format);
            public ClipboardReadStatus Read(uint format, int maxBytes, out byte[]? data) => ReadOpenBytes(format, maxBytes, out data);
            public bool Empty() => EmptyOpen();
            public bool SetData(uint format, byte[] data) => SetBytesOpen(format, data);
        }
    }
}
