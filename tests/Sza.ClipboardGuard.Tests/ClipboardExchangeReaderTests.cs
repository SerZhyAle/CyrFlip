using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Sza.ClipboardGuard;
using Xunit;

namespace Sza.ClipboardGuard.Tests
{
    public sealed class ClipboardExchangeReaderTests
    {
        private static readonly ClipboardFormatIds Ids = FakeClipboard.TestFormats;

        private sealed class FakeFileSystem : IFileSystemProbe
        {
            private readonly Dictionary<string, long> _files = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            private readonly HashSet<string> _dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            private readonly FakeClipboard? _clip;

            public FakeFileSystem(FakeClipboard? clip = null) => _clip = clip;

            public bool ClipboardWasOpenDuringProbe { get; private set; }

            public FakeFileSystem WithFile(string path, long length) { _files[path] = length; return this; }
            public FakeFileSystem WithDir(string path) { _dirs.Add(path); return this; }

            public bool DirectoryExists(string path)
            {
                if (_clip != null && _clip.IsOpen) ClipboardWasOpenDuringProbe = true;
                return _dirs.Contains(path);
            }

            public bool FileExists(string path)
            {
                if (_clip != null && _clip.IsOpen) ClipboardWasOpenDuringProbe = true;
                return _files.ContainsKey(path);
            }

            public long GetFileLength(string path) => _files[path];
            public long GetFileLastWriteUtcTicks(string path) => 638700000000000000L;
        }

        private static byte[] MakeValidDib(int width = 2, int height = 2)
        {
            byte[] pixels = new byte[width * height * 4];
            for (int i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = 200;     // B
                pixels[i + 1] = 100; // G
                pixels[i + 2] = 50;  // R
                pixels[i + 3] = 255; // A
            }
            return ManagedClipboardImageCodec.EncodeDib32(width, height, pixels);
        }

        private static byte[] MakeValidPng() => ClipboardImageCodec.Default.DibToPng(MakeValidDib(2, 2))!;

        private static byte[] Utf16(string text) => Win32Clipboard.UnicodeBytes(text);

        [Fact]
        public void One_file_wins_over_image_and_text_and_closes_clipboard_before_disk_probe()
        {
            const string path = @"C:\Temp\report.txt";
            var clip = new FakeClipboard()
                .With(ClipboardFormats.CfHDrop, ClipboardExchangeReader.BuildDropFiles(path))
                .With(Ids.Png, MakeValidPng())
                .With(ClipboardFormats.CfUnicodeText, Utf16("hello"));
            var fs = new FakeFileSystem(clip).WithFile(path, 123);

            ClipboardOperationResult<ClipboardExchangePayload> res =
                ClipboardExchangeReader.Read(clip, 1024 * 1024, formats: Ids, fileSystem: fs);

            Assert.True(res.Succeeded);
            Assert.Equal(ClipboardExchangeKind.File, res.Value!.Kind);
            Assert.Equal(ClipboardSourceFormat.DropFiles, res.Value.SourceFormat);
            Assert.Equal("report.txt", res.Value.Name);
            Assert.Equal("text/plain", res.Value.MimeType);
            Assert.Equal(123, res.Value.ClearSize);
            Assert.Equal(1, clip.Opens);
            Assert.False(clip.IsOpen);
            Assert.False(fs.ClipboardWasOpenDuringProbe);
        }

        [Fact]
        public void Multiple_files_or_folder_are_refused_as_several_objects()
        {
            var twoFiles = new FakeClipboard()
                .With(ClipboardFormats.CfHDrop, ClipboardExchangeReader.BuildDropFiles(@"C:\a.txt", @"C:\b.txt"))
                .With(ClipboardFormats.CfUnicodeText, Utf16("ignored"));
            var fs = new FakeFileSystem().WithFile(@"C:\a.txt", 10).WithFile(@"C:\b.txt", 10).WithDir(@"C:\folder");

            Assert.Equal(ClipboardFailureReason.SeveralObjects,
                ClipboardExchangeReader.Read(twoFiles, 1024 * 1024, formats: Ids, fileSystem: fs).FailureReason);

            var folder = new FakeClipboard()
                .With(ClipboardFormats.CfHDrop, ClipboardExchangeReader.BuildDropFiles(@"C:\folder"))
                .With(ClipboardFormats.CfUnicodeText, Utf16("ignored"));
            Assert.Equal(ClipboardFailureReason.SeveralObjects,
                ClipboardExchangeReader.Read(folder, 1024 * 1024, formats: Ids, fileSystem: fs).FailureReason);
        }

        [Fact]
        public void Image_order_is_png_then_dibv5_then_dib_then_text()
        {
            byte[] png = MakeValidPng();
            byte[] dib = MakeValidDib(2, 2);

            var allImages = new FakeClipboard()
                .With(ClipboardFormats.CfDib, dib)
                .With(ClipboardFormats.CfDibV5, dib)
                .With(Ids.Png, png)
                .With(ClipboardFormats.CfUnicodeText, Utf16("caption"));
            Assert.Equal(ClipboardSourceFormat.Png, ClipboardExchangeReader.Read(allImages, 1024 * 1024, formats: Ids).Value!.SourceFormat);

            var v5AndDib = new FakeClipboard()
                .With(ClipboardFormats.CfDib, dib)
                .With(ClipboardFormats.CfDibV5, dib)
                .With(ClipboardFormats.CfUnicodeText, Utf16("caption"));
            Assert.Equal(ClipboardSourceFormat.DibV5, ClipboardExchangeReader.Read(v5AndDib, 1024 * 1024, formats: Ids).Value!.SourceFormat);

            var dibAndText = new FakeClipboard()
                .With(ClipboardFormats.CfDib, dib)
                .With(ClipboardFormats.CfUnicodeText, Utf16("caption"));
            Assert.Equal(ClipboardSourceFormat.Dib, ClipboardExchangeReader.Read(dibAndText, 1024 * 1024, formats: Ids).Value!.SourceFormat);

            var textOnly = new FakeClipboard().With(ClipboardFormats.CfUnicodeText, Utf16("one\r\ntwo\rthree"));
            ClipboardOperationResult<ClipboardExchangePayload> textRes = ClipboardExchangeReader.Read(textOnly, 1024 * 1024, formats: Ids);
            Assert.True(textRes.Succeeded);
            Assert.Equal(ClipboardExchangeKind.Text, textRes.Value!.Kind);
            Assert.Equal("one\ntwo\nthree", Encoding.UTF8.GetString(textRes.Value.Bytes!));
        }

        [Fact]
        public void First_present_image_failure_never_falls_back_to_text()
        {
            var unrendered = new FakeClipboard()
                .Failing(Ids.Png)
                .With(ClipboardFormats.CfUnicodeText, Utf16("caption"));
            Assert.Equal(ClipboardFailureReason.OwnerDidNotRender, ClipboardExchangeReader.Read(unrendered, 1024 * 1024, formats: Ids).FailureReason);

            var unconvertible = new FakeClipboard()
                .With(ClipboardFormats.CfDib, new byte[64])
                .With(ClipboardFormats.CfUnicodeText, Utf16("caption"));
            Assert.Equal(ClipboardFailureReason.Unconvertible, ClipboardExchangeReader.Read(unconvertible, 1024 * 1024, formats: Ids).FailureReason);

            var overCap = new FakeClipboard()
                .With(Ids.Png, MakeValidPng())
                .With(ClipboardFormats.CfUnicodeText, Utf16("short"));
            Assert.Equal(ClipboardFailureReason.OverCap, ClipboardExchangeReader.Read(overCap, 10, formats: Ids).FailureReason);
        }

        [Fact]
        public void Broken_png_falls_through_to_valid_dib_of_same_picture()
        {
            var clip = new FakeClipboard()
                .With(Ids.Png, new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x00, 0x00, 0x00, 0x00 })
                .With(ClipboardFormats.CfDib, MakeValidDib(2, 2))
                .With(ClipboardFormats.CfUnicodeText, Utf16("caption"));

            ClipboardOperationResult<ClipboardExchangePayload> res = ClipboardExchangeReader.Read(clip, 1024 * 1024, formats: Ids);
            Assert.True(res.Succeeded);
            Assert.Equal(ClipboardExchangeKind.Image, res.Value!.Kind);
            Assert.Equal(ClipboardSourceFormat.Dib, res.Value.SourceFormat);
            Assert.True(ClipboardImageCodec.Default.IsValidPng(res.Value.Bytes));
        }

        [Fact]
        public void Privacy_markers_do_not_block_explicit_exchange_send_item_M()
        {
            var clip = new FakeClipboard()
                .With(ClipboardFormats.CfUnicodeText, Utf16("hunter2"))
                .With(Ids.ExcludeFromMonitor, new byte[] { 1 })
                .With(Ids.CanIncludeInHistory, BitConverter.GetBytes(0u));

            ClipboardOperationResult<ClipboardExchangePayload> res = ClipboardExchangeReader.Read(clip, 1024 * 1024, formats: Ids);
            Assert.True(res.Succeeded);
            Assert.Equal(ClipboardExchangeKind.Text, res.Value!.Kind);
            Assert.DoesNotContain(Ids.ExcludeFromMonitor, clip.ReadFormats);
            Assert.DoesNotContain(Ids.CanIncludeInHistory, clip.ReadFormats);
        }

        [Fact]
        public void Empty_unknown_locked_and_overcap_text_return_exact_reasons()
        {
            Assert.Equal(ClipboardFailureReason.NothingToSend, ClipboardExchangeReader.Read(new FakeClipboard(), 1024, formats: Ids).FailureReason);
            Assert.Equal(ClipboardFailureReason.NothingToSend, ClipboardExchangeReader.Read(new FakeClipboard().With(0xD999, new byte[] { 1, 2 }), 1024, formats: Ids).FailureReason);
            Assert.Equal(ClipboardFailureReason.ClipboardBusy, ClipboardExchangeReader.Read(new FakeClipboard { Locked = true }, 1024, formats: Ids).FailureReason);
            Assert.Equal(ClipboardFailureReason.OverCap, ClipboardExchangeReader.Read(new FakeClipboard().WithVirtualSize(ClipboardFormats.CfUnicodeText, 5000), 100, formats: Ids).FailureReason);
        }

        [Fact]
        public void Managed_png_validator_accepts_valid_and_padded_and_rejects_corrupt_and_bombs()
        {
            byte[] valid = MakeValidPng();
            Assert.True(ClipboardImageCodec.Default.IsValidPng(valid));

            byte[] padded = new byte[valid.Length + 12];
            Buffer.BlockCopy(valid, 0, padded, 0, valid.Length);
            Assert.True(ClipboardImageCodec.Default.IsValidPng(padded));

            Assert.False(ClipboardImageCodec.Default.IsValidPng(null));
            Assert.False(ClipboardImageCodec.Default.IsValidPng(new byte[10]));

            byte[] badCrc = (byte[])valid.Clone();
            badCrc[valid.Length - 1] ^= 0xFF;
            Assert.False(ClipboardImageCodec.Default.IsValidPng(badCrc));

            byte[] trailingGarbage = new byte[valid.Length + 1];
            Buffer.BlockCopy(valid, 0, trailingGarbage, 0, valid.Length);
            trailingGarbage[valid.Length] = 0x01;
            Assert.False(ClipboardImageCodec.Default.IsValidPng(trailingGarbage));

            byte[] truncated = new byte[valid.Length - 12];
            Buffer.BlockCopy(valid, 0, truncated, 0, truncated.Length);
            Assert.False(ClipboardImageCodec.Default.IsValidPng(truncated));

            byte[] dibBomb = new byte[40 + 16];
            BitConverter.GetBytes(40).CopyTo(dibBomb, 0);
            BitConverter.GetBytes(int.MaxValue).CopyTo(dibBomb, 4);
            BitConverter.GetBytes(int.MaxValue).CopyTo(dibBomb, 8);
            BitConverter.GetBytes((short)1).CopyTo(dibBomb, 12);
            BitConverter.GetBytes((short)32).CopyTo(dibBomb, 14);
            Assert.Null(ClipboardImageCodec.Default.DibToPng(dibBomb));
        }

        [Fact]
        public void Managed_dib_codec_handles_24bpp_and_bitfields_32bpp()
        {
            // 2x1 24bpp DIB (stride rounded to 8 bytes per row)
            byte[] dib24 = new byte[40 + 8];
            BitConverter.GetBytes(40).CopyTo(dib24, 0);
            BitConverter.GetBytes(2).CopyTo(dib24, 4);
            BitConverter.GetBytes(1).CopyTo(dib24, 8);
            BitConverter.GetBytes((short)1).CopyTo(dib24, 12);
            BitConverter.GetBytes((short)24).CopyTo(dib24, 14);
            dib24[40] = 255; dib24[41] = 0; dib24[42] = 0;
            dib24[43] = 0; dib24[44] = 255; dib24[45] = 0;
            byte[]? png24 = ClipboardImageCodec.Default.DibToPng(dib24);
            Assert.NotNull(png24);
            Assert.True(ClipboardImageCodec.Default.IsValidPng(png24));

            // 1x1 32bpp BI_BITFIELDS DIB (40-byte header + 12-byte masks + 4-byte pixel)
            byte[] dibBf = new byte[40 + 12 + 4];
            BitConverter.GetBytes(40).CopyTo(dibBf, 0);
            BitConverter.GetBytes(1).CopyTo(dibBf, 4);
            BitConverter.GetBytes(-1).CopyTo(dibBf, 8); // top-down
            BitConverter.GetBytes((short)1).CopyTo(dibBf, 12);
            BitConverter.GetBytes((short)32).CopyTo(dibBf, 14);
            BitConverter.GetBytes(3).CopyTo(dibBf, 16); // BI_BITFIELDS
            BitConverter.GetBytes(0x00FF0000u).CopyTo(dibBf, 40);
            BitConverter.GetBytes(0x0000FF00u).CopyTo(dibBf, 44);
            BitConverter.GetBytes(0x000000FFu).CopyTo(dibBf, 48);
            BitConverter.GetBytes(0x00112233u).CopyTo(dibBf, 52);
            byte[]? pngBf = ClipboardImageCodec.Default.DibToPng(dibBf);
            Assert.NotNull(pngBf);
            Assert.True(ClipboardImageCodec.Default.IsValidPng(pngBf));
        }

        [Fact]
        public void WireName_drop_list_and_mime_helpers_work()
        {
            Assert.Equal("a_b_c.txt", ClipboardExchangeReader.WireName("a/b\\c.txt"));
            Assert.Equal("file", ClipboardExchangeReader.WireName(".."));
            string longName = new string('я', 200) + ".docx";
            string wire = ClipboardExchangeReader.WireName(longName);
            Assert.True(Encoding.UTF8.GetByteCount(wire) <= 255);
            Assert.EndsWith(".docx", wire);

            string[] paths = { @"C:\one.png", @"D:\two words\two.txt" };
            Assert.Equal(paths, ClipboardExchangeReader.ParseDropFiles(ClipboardExchangeReader.BuildDropFiles(paths)).ToArray());

            Assert.Equal("application/pdf", ClipboardExchangeReader.GuessMimeType(".PDF"));
            Assert.Equal("application/octet-stream", ClipboardExchangeReader.GuessMimeType(".unknown"));
        }
    }
}
