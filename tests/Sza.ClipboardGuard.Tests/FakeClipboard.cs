using System;
using System.Collections.Generic;
using Sza.ClipboardGuard;

namespace Sza.ClipboardGuard.Tests
{
    /// <summary>
    /// Pure in-memory <see cref="IClipboardAccess"/> fake for unit tests. Never touches the Win32 clipboard.
    /// </summary>
    internal sealed class FakeClipboard : IClipboardAccess
    {
        public static readonly ClipboardFormatIds TestFormats = new ClipboardFormatIds(
            excludeFromMonitor: 0xC001,
            viewerIgnore: 0xC002,
            canIncludeInHistory: 0xC003,
            canUploadToCloud: 0xC004,
            preferredDropEffect: 0xC005,
            shellIdListArray: 0xC006,
            png: 0xC007);

        private readonly Dictionary<uint, byte[]?> _formats = new Dictionary<uint, byte[]?>();
        private readonly HashSet<uint> _failing = new HashSet<uint>();
        private readonly Dictionary<uint, int> _reportedSizes = new Dictionary<uint, int>();

        public bool Locked { get; set; }
        public uint SequenceNumber { get; set; } = 100;
        public bool BumpSequenceOnRead { get; set; }
        public bool FailOnEmpty { get; set; }
        public bool FailOnSetData { get; set; }
        public bool ThrowOnSequence { get; set; }

        public int Opens { get; private set; }
        public int Closes { get; private set; }
        public int Empties { get; private set; }
        public bool IsOpen { get; private set; }
        public List<uint> ReadFormats { get; } = new List<uint>();
        public List<KeyValuePair<uint, byte[]>> WrittenPayloads { get; } = new List<KeyValuePair<uint, byte[]>>();

        public FakeClipboard With(uint format, byte[]? data)
        {
            _formats[format] = data;
            _failing.Remove(format);
            _reportedSizes.Remove(format);
            return this;
        }

        public FakeClipboard WithVirtualSize(uint format, int reportedSize)
        {
            _formats[format] = new byte[0];
            _failing.Remove(format);
            _reportedSizes[format] = reportedSize;
            return this;
        }

        public FakeClipboard Failing(uint format)
        {
            _formats[format] = null;
            _failing.Add(format);
            _reportedSizes.Remove(format);
            return this;
        }

        public byte[]? GetWritten(uint format)
        {
            for (int i = WrittenPayloads.Count - 1; i >= 0; i--)
            {
                if (WrittenPayloads[i].Key == format)
                    return WrittenPayloads[i].Value;
            }
            return null;
        }

        public int CountFormats() => _formats.Count;

        public bool Open()
        {
            if (Locked) return false;
            Opens++;
            IsOpen = true;
            return true;
        }

        public void Close()
        {
            Closes++;
            IsOpen = false;
        }

        public uint Sequence()
        {
            if (ThrowOnSequence && IsOpen)
                throw new InvalidOperationException("Simulated sequence failure while open.");
            return SequenceNumber;
        }

        public bool IsAvailable(uint format) => format != 0 && _formats.ContainsKey(format);

        public ClipboardReadStatus Read(uint format, int maxBytes, out byte[]? data)
        {
            data = null;
            ReadFormats.Add(format);

            if (BumpSequenceOnRead && (format == ClipboardFormats.CfUnicodeText || format == ClipboardFormats.CfDib || format == ClipboardFormats.CfHDrop))
                SequenceNumber++;

            if (_failing.Contains(format) || !_formats.TryGetValue(format, out byte[]? stored))
                return ClipboardReadStatus.Failed;

            if (_reportedSizes.TryGetValue(format, out int virtualSize))
            {
                if (virtualSize == 0) return ClipboardReadStatus.Empty;
                if (virtualSize > maxBytes) return ClipboardReadStatus.TooLarge;
                data = new byte[virtualSize];
                return ClipboardReadStatus.Ok;
            }

            if (stored == null || stored.Length == 0)
                return ClipboardReadStatus.Empty;
            if (stored.Length > maxBytes)
                return ClipboardReadStatus.TooLarge;

            data = (byte[])stored.Clone();
            return ClipboardReadStatus.Ok;
        }

        public bool Empty()
        {
            if (FailOnEmpty) return false;
            Empties++;
            _formats.Clear();
            _failing.Clear();
            _reportedSizes.Clear();
            SequenceNumber++;
            return true;
        }

        public bool SetData(uint format, byte[] data)
        {
            if (FailOnSetData) return false;
            byte[] copy = (byte[])data.Clone();
            _formats[format] = copy;
            _failing.Remove(format);
            _reportedSizes.Remove(format);
            WrittenPayloads.Add(new KeyValuePair<uint, byte[]>(format, copy));
            SequenceNumber++;
            return true;
        }
    }
}
