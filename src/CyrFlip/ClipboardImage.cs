using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace CyrFlip
{
    /// <summary>
    /// One captured region, encoded for the clipboard (ticket S0026, section 5.2): <c>PNG</c> - what
    /// Chromium, Electron, Telegram and Office read first, and lossless - and <c>CF_DIB</c> of the very
    /// same pixels for the targets that read no PNG at all (Paint, WordPad, older RDP hosts; Windows
    /// synthesizes <c>CF_BITMAP</c>/<c>CF_DIBV5</c> from it). Pure: no clipboard, no screen, so
    /// <c>ClipboardImageTests</c> can hold both encodings to the pixels.
    /// </summary>
    internal static class ClipboardImage
    {
        /// <summary>BITMAPINFOHEADER's size - the whole header of a BI_RGB DIB.</summary>
        internal const int HeaderSize = 40;
        private const int BI_RGB = 0;
        private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

        /// <summary>The image as a PNG file's bytes - the same bytes the saved file gets (CAPTURE-OUTPUT rule 4).</summary>
        public static byte[] EncodePng(Bitmap image)
        {
            using var stream = new MemoryStream();
            image.Save(stream, ImageFormat.Png);
            return stream.ToArray();
        }

        /// <summary>
        /// The image as a packed DIB: a 32bpp <c>BITMAPINFOHEADER</c>, <c>BI_RGB</c>, a positive height
        /// (bottom-up - the first row in memory is the image's bottom row), rows of <c>width * 4</c>
        /// bytes (always a multiple of 4). The alpha byte is set to 255: a screen grab carries none, and
        /// a reader that honours it must not see a transparent picture.
        /// </summary>
        public static byte[] EncodeDib(Bitmap image)
        {
            int width = image.Width, height = image.Height;
            int stride = width * 4;
            var dib = new byte[HeaderSize + stride * height];

            WriteInt32(dib, 0, HeaderSize);   // biSize
            WriteInt32(dib, 4, width);        // biWidth
            WriteInt32(dib, 8, height);       // biHeight > 0: bottom-up
            WriteInt16(dib, 12, 1);           // biPlanes
            WriteInt16(dib, 14, 32);          // biBitCount
            WriteInt32(dib, 16, BI_RGB);      // biCompression
            WriteInt32(dib, 20, stride * height); // biSizeImage
            // biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant stay 0.

            BitmapData data = image.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly,
                PixelFormat.Format32bppRgb);
            try
            {
                for (int y = 0; y < height; y++)
                {
                    // Row y of the image (top-down in GDI+) goes to row (height - 1 - y) of the DIB.
                    int offset = HeaderSize + (height - 1 - y) * stride;
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), dib, offset, stride);
                    for (int x = 3; x < stride; x += 4) dib[offset + x] = 0xFF;
                }
            }
            finally { image.UnlockBits(data); }
            return dib;
        }

        /// <summary>The most pixels a picture may have to be converted at all (a bitmap bomb is refused, not decoded).</summary>
        internal const long MaxPixels = 300L * 1000 * 1000;

        /// <summary>
        /// A packed DIB (<c>CF_DIB</c>, or <c>CF_DIBV5</c> whose header is longer) as a PNG file's bytes, or null
        /// when it is not a DIB this reader can place: the header is walked to find where the pixels start
        /// (palette, and the three masks of a 16/32-bit <c>BI_BITFIELDS</c> bitmap with the short header), a
        /// bitmap file header is written in front and the picture is re-encoded.
        /// </summary>
        public static byte[]? DibToPng(byte[] dib)
        {
            try
            {
                if (dib.Length < HeaderSize) return null;
                int headerSize = BitConverter.ToInt32(dib, 0);
                if (headerSize < HeaderSize || headerSize > 124 || headerSize > dib.Length) return null;
                int width = BitConverter.ToInt32(dib, 4);
                int height = BitConverter.ToInt32(dib, 8);
                int bits = BitConverter.ToInt16(dib, 14);
                int compression = BitConverter.ToInt32(dib, 16);
                int colorsUsed = BitConverter.ToInt32(dib, 32);
                if (width <= 0 || height == 0 || (long)width * Math.Abs((long)height) > MaxPixels) return null;

                int palette = bits <= 8 ? (colorsUsed != 0 ? colorsUsed : 1 << bits) * 4 : colorsUsed * 4;
                int masks = headerSize == HeaderSize && compression == 3 ? 12 : 0; // BI_BITFIELDS
                long pixelsAt = 14L + headerSize + masks + palette;
                if (pixelsAt > 14L + dib.Length) return null;

                var file = new byte[14 + dib.Length];
                file[0] = (byte)'B';
                file[1] = (byte)'M';
                WriteInt32(file, 2, file.Length);
                WriteInt32(file, 10, (int)pixelsAt);
                Buffer.BlockCopy(dib, 0, file, 14, dib.Length);

                using (var source = new MemoryStream(file))
                using (var bitmap = new Bitmap(source))
                    return EncodePng(bitmap);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is ExternalException || ex is OutOfMemoryException || ex is OverflowException)
            {
                return null;
            }
        }

        /// <summary>
        /// Whether <paramref name="png"/> holds a complete, decodable PNG image within <see cref="MaxPixels"/>.
        /// Checks signature, IHDR dimensions, chunk framing through <c>IEND</c> (allowing trailing zero padding
        /// from Win32 <c>GlobalSize</c>), and GDI+ pixel validation.
        /// </summary>
        public static bool IsValidPng(byte[]? png)
        {
            if (png == null || png.Length < 33) return false;
            for (int i = 0; i < PngSignature.Length; i++)
                if (png[i] != PngSignature[i]) return false;

            if (ReadUInt32BE(png, 8) != 13
                || png[12] != (byte)'I' || png[13] != (byte)'H'
                || png[14] != (byte)'D' || png[15] != (byte)'R')
                return false;

            uint width = ReadUInt32BE(png, 16);
            uint height = ReadUInt32BE(png, 20);
            if (width == 0 || height == 0 || width > int.MaxValue || height > int.MaxValue
                || (long)width * height > MaxPixels)
                return false;

            int offset = 8;
            bool hasIdat = false;
            bool hasIend = false;
            while (offset <= png.Length - 12)
            {
                uint length = ReadUInt32BE(png, offset);
                if (length > (ulong)(png.Length - offset - 12)) return false;
                if (png[offset + 4] == (byte)'I' && png[offset + 5] == (byte)'D'
                    && png[offset + 6] == (byte)'A' && png[offset + 7] == (byte)'T')
                {
                    hasIdat = true;
                }
                else if (png[offset + 4] == (byte)'I' && png[offset + 5] == (byte)'E'
                    && png[offset + 6] == (byte)'N' && png[offset + 7] == (byte)'D')
                {
                    if (length != 0) return false;
                    hasIend = true;
                    offset += 12;
                    break;
                }
                offset += 12 + (int)length;
            }
            if (!hasIdat || !hasIend) return false;

            try
            {
                using (var source = new MemoryStream(png, 0, offset, writable: false))
                using (Image image = Image.FromStream(source, useEmbeddedColorManagement: false, validateImageData: true))
                {
                    if (!ImageFormat.Png.Equals(image.RawFormat)) return false;
                    if (image.Width <= 0 || image.Height <= 0 || (long)image.Width * image.Height > MaxPixels) return false;
                    return true;
                }
            }
            catch (Exception ex) when (ex is ArgumentException || ex is ExternalException || ex is OutOfMemoryException || ex is OverflowException)
            {
                return false;
            }
        }

        /// <summary>A PNG file's bytes as a packed 32bpp DIB of the same pixels, or null when they are not a picture.</summary>
        public static byte[]? PngToDib(byte[] png)
        {
            try
            {
                using (var source = new MemoryStream(png))
                using (var bitmap = new Bitmap(source))
                {
                    if ((long)bitmap.Width * bitmap.Height > MaxPixels) return null;
                    return EncodeDib(bitmap);
                }
            }
            catch (Exception ex) when (ex is ArgumentException || ex is ExternalException || ex is OutOfMemoryException || ex is OverflowException)
            {
                return null;
            }
        }

        private static void WriteInt32(byte[] buffer, int offset, int value)
        {
            buffer[offset] = (byte)value;
            buffer[offset + 1] = (byte)(value >> 8);
            buffer[offset + 2] = (byte)(value >> 16);
            buffer[offset + 3] = (byte)(value >> 24);
        }

        private static void WriteInt16(byte[] buffer, int offset, short value)
        {
            buffer[offset] = (byte)value;
            buffer[offset + 1] = (byte)(value >> 8);
        }

        private static uint ReadUInt32BE(byte[] buffer, int offset)
            => ((uint)buffer[offset] << 24)
             | ((uint)buffer[offset + 1] << 16)
             | ((uint)buffer[offset + 2] << 8)
             | buffer[offset + 3];
    }
}
