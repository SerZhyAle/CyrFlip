namespace Sza.ClipboardGuard
{
    /// <summary>Outcome of reading one format off an open clipboard.</summary>
    public enum ClipboardReadStatus
    {
        /// <summary>The bytes were read.</summary>
        Ok,
        /// <summary>The format is present but holds nothing (zero-size block).</summary>
        Empty,
        /// <summary>Larger than the caller's cap - deliberately left unread.</summary>
        TooLarge,
        /// <summary>Announced but could not be read: owner failed to render or lock failed.</summary>
        Failed,
    }

    /// <summary>Common session lifecycle members shared by clipboard readers and writers.</summary>
    public interface IClipboardSession
    {
        /// <summary>Open with bounded retry; false when locked.</summary>
        bool Open();
        /// <summary>Close the open clipboard session unconditionally.</summary>
        void Close();
        /// <summary>Current clipboard sequence number.</summary>
        uint Sequence();
    }

    /// <summary>
    /// Optional companion of <see cref="IClipboardSession"/>: a session that can lose the clipboard to a later call
    /// of the same process while its owner is not answering. What was read then no longer describes the clipboard.
    /// </summary>
    public interface IClipboardSessionState
    {
        /// <summary>True when the calling thread's open session was taken over; ask before <c>Close</c>.</summary>
        bool SessionLost { get; }
    }

    /// <summary>Read side of a clipboard session, abstracted so tests never open the real clipboard.</summary>
    public interface IClipboardReader : IClipboardSession
    {
        /// <summary>Number of formats currently on the clipboard; answerable without opening it.</summary>
        int CountFormats();
        /// <summary>True when <paramref name="format"/> is currently present (0 is always false).</summary>
        bool IsAvailable(uint format);
        /// <summary>Read raw bytes of <paramref name="format"/> up to <paramref name="maxBytes"/>.</summary>
        ClipboardReadStatus Read(uint format, int maxBytes, out byte[]? data);
    }

    /// <summary>Write side of a clipboard session.</summary>
    public interface IClipboardWriter : IClipboardSession
    {
        /// <summary>Empty the currently open clipboard.</summary>
        bool Empty();
        /// <summary>Place raw bytes under <paramref name="format"/> on the open clipboard.</summary>
        bool SetData(uint format, byte[] data);
    }

    /// <summary>Combined read/write clipboard session seam.</summary>
    public interface IClipboardAccess : IClipboardReader, IClipboardWriter
    {
    }
}
