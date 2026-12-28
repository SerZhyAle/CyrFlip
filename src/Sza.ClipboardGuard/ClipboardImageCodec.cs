using System;
using System.IO;
using System.IO.Compression;

namespace Sza.ClipboardGuard
{
    /// <summary>
    /// Image validation and DIB-to-PNG conversion seam for <see cref="ClipboardExchangeReader"/>.
    /// Hosts may supply a platform codec (e.g. GDI+/WIC) or use <see cref="ClipboardImageCodec.Default"/>.
    /// </summary>
    public interface IClipboardImageCodec
    {
        bool IsValidPng(byte[]? png);
        byte[]? DibToPng(byte[] dib);
    }

    /// <summary>Provides the default zero-dependency managed image codec.</summary>
    public static class ClipboardImageCodec
    {
        public static readonly IClipboardImageCodec Default = new ManagedClipboardImageCodec();
    }

    /// <summary>
    /// Pure-managed PNG validator and DIB-to-PNG encoder with zero external or UI dependencies.
    /// Supports <c>BI_RGB</c> (1/4/8/16/24/32 bpp) and <c>BI_BITFIELDS</c> (16/32 bpp), bottom-up and top-down.
    /// </summary>
    public sealed class ManagedClipboardImageCodec : IClipboardImageCodec
    {
        public const int DibHeaderSize = 40;
        public const long MaxPixels = 300L * 1000 * 1000;

        private const int BiRgb = 0;
        private const int BiBitfields = 3;

        private static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        private static readonly uint[] CrcTable = BuildCrcTable();

        /// <summary>
        /// Validates PNG signature, IHDR header, chunk CRC-32 values through <c>IEND</c> (allowing trailing
        /// zero padding from Win32 <c>GlobalSize</c>), zlib header, bounded deflate stream, and Adler-32 checksum.
        /// </summary>
        public bool IsValidPng(byte[]? png)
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

            byte bitDepth = png[24];
            byte colorType = png[25];
            byte compression = png[26];
            byte filter = png[27];
            byte interlace = png[28];

            if (!IsValidBitDepth(colorType, bitDepth) || compression != 0 || filter != 0 || interlace > 1)
                return false;

            int offset = 8;
            bool hasIdat = false;
            bool hasIend = false;
            using var idat = new MemoryStream();

            while (offset <= png.Length - 12)
            {
                uint length = ReadUInt32BE(png, offset);
                if (length > (ulong)(png.Length - offset - 12)) return false;

                int typeOffset = offset + 4;
                int dataOffset = offset + 8;
                int crcOffset = dataOffset + (int)length;

                uint expectedCrc = ReadUInt32BE(png, crcOffset);
                uint actualCrc = ComputeCrc32(png, typeOffset, 4 + (int)length);
                if (actualCrc != expectedCrc) return false;

                if (IsChunkType(png, typeOffset, 'I', 'D', 'A', 'T'))
                {
                    hasIdat = true;
                    if (length > 0)
                        idat.Write(png, dataOffset, (int)length);
                }
                else if (IsChunkType(png, typeOffset, 'I', 'E', 'N', 'D'))
                {
                    if (length != 0) return false;
                    hasIend = true;
                    offset = crcOffset + 4;
                    break;
                }

                offset = crcOffset + 4;
            }

            if (!hasIdat || !hasIend) return false;

            // Allow only zero padding after IEND (Win32 GlobalSize rounding).
            for (int i = offset; i < png.Length; i++)
                if (png[i] != 0) return false;

            byte[] compressed = idat.ToArray();
            if (compressed.Length < 6) return false;

            byte cmf = compressed[0];
            byte flg = compressed[1];
            if ((cmf & 0x0F) != 8 || (cmf >> 4) > 7 || (((cmf << 8) | flg) % 31) != 0)
                return false;

            int deflateStart = 2;
            if ((flg & 0x20) != 0)
            {
                if (compressed.Length < 10) return false;
                deflateStart = 6;
            }

            int deflateLength = compressed.Length - deflateStart - 4;
            if (deflateLength <= 0) return false;

            uint expectedAdler = ReadUInt32BE(compressed, compressed.Length - 4);
            long maxDecodedBytes = EstimateMaxScanlineBytes(width, height, colorType, bitDepth, interlace);
            if (maxDecodedBytes <= 0) return false;

            try
            {
                using var input = new MemoryStream(compressed, deflateStart, deflateLength, writable: false);
                using var deflate = new DeflateStream(input, CompressionMode.Decompress);
                byte[] buffer = new byte[16384];
                long total = 0;
                uint s1 = 1;
                uint s2 = 0;
                int read;
                while ((read = deflate.Read(buffer, 0, buffer.Length)) > 0)
                {
                    total += read;
                    if (total > maxDecodedBytes) return false;
                    UpdateAdler32(buffer, 0, read, ref s1, ref s2);
                }
                uint actualAdler = (s2 << 16) | s1;
                return total > 0 && actualAdler == expectedAdler;
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is IOException || ex is OutOfMemoryException || ex is OverflowException)
            {
                return false;
            }
        }

        /// <summary>Converts a packed DIB (<c>CF_DIB</c> or <c>CF_DIBV5</c>) to a valid 32-bit RGBA PNG.</summary>
        public byte[]? DibToPng(byte[] dib)
        {
            if (dib == null || dib.Length < DibHeaderSize) return null;

            int headerSize = BitConverter.ToInt32(dib, 0);
            if (headerSize < DibHeaderSize || headerSize > 124 || headerSize > dib.Length) return null;

            int width = BitConverter.ToInt32(dib, 4);
            int rawHeight = BitConverter.ToInt32(dib, 8);
            int planes = BitConverter.ToUInt16(dib, 12);
            int bits = BitConverter.ToUInt16(dib, 14);
            int compression = BitConverter.ToInt32(dib, 16);
            int colorsUsed = BitConverter.ToInt32(dib, 32);

            if (planes != 1 || width <= 0 || rawHeight == 0 || rawHeight == int.MinValue) return null;
            bool topDown = rawHeight < 0;
            int height = Math.Abs(rawHeight);
            if ((long)width * height > MaxPixels) return null;
            if (compression != BiRgb && compression != BiBitfields) return null;
            if (compression == BiBitfields && bits != 16 && bits != 32) return null;
            if (colorsUsed < 0) return null;

            int extraMasks = headerSize == DibHeaderSize && compression == BiBitfields ? 12 : 0;
            int paletteEntries = bits <= 8 ? (colorsUsed > 0 ? colorsUsed : 1 << bits) : colorsUsed;
            long paletteOffset = (long)headerSize + extraMasks;
            long pixelOffset = paletteOffset + (long)paletteEntries * 4L;
            if (paletteEntries > (dib.Length - paletteOffset) / 4L) return null;

            long rowBits = (long)width * bits;
            long strideLong = ((rowBits + 31L) / 32L) * 4L;
            if (strideLong <= 0 || strideLong > int.MaxValue) return null;
            int stride = (int)strideLong;
            if (pixelOffset + (long)stride * height > dib.Length) return null;

            uint rMask = 0x00FF0000u;
            uint gMask = 0x0000FF00u;
            uint bMask = 0x000000FFu;
            uint aMask = 0u;

            if (compression == BiBitfields)
            {
                int maskOffset = headerSize == DibHeaderSize ? DibHeaderSize : 40;
                if (maskOffset + 12 > dib.Length) return null;
                rMask = BitConverter.ToUInt32(dib, maskOffset);
                gMask = BitConverter.ToUInt32(dib, maskOffset + 4);
                bMask = BitConverter.ToUInt32(dib, maskOffset + 8);
                if (headerSize >= 56 && maskOffset + 16 <= headerSize)
                    aMask = BitConverter.ToUInt32(dib, maskOffset + 12);
                if (rMask == 0 && gMask == 0 && bMask == 0) return null;
            }
            else if (bits == 16)
            {
                rMask = 0x7C00u;
                gMask = 0x03E0u;
                bMask = 0x001Fu;
            }

            try
            {
                int pngRowLen = 1 + width * 4;
                byte[] rawPng = new byte[pngRowLen * height];
                int pixStart = (int)pixelOffset;
                int palStart = (int)paletteOffset;

                for (int y = 0; y < height; y++)
                {
                    int srcY = topDown ? y : (height - 1 - y);
                    int srcRow = pixStart + srcY * stride;
                    int dstRow = y * pngRowLen;
                    rawPng[dstRow] = 0; // filter type None

                    for (int x = 0; x < width; x++)
                    {
                        int dst = dstRow + 1 + x * 4;
                        byte r, g, b, a = 255;

                        switch (bits)
                        {
                            case 32:
                            {
                                uint val = BitConverter.ToUInt32(dib, srcRow + x * 4);
                                if (compression == BiBitfields)
                                {
                                    r = ExtractChannel(val, rMask);
                                    g = ExtractChannel(val, gMask);
                                    b = ExtractChannel(val, bMask);
                                    if (aMask != 0) a = ExtractChannel(val, aMask);
                                }
                                else
                                {
                                    b = (byte)(val & 0xFF);
                                    g = (byte)((val >> 8) & 0xFF);
                                    r = (byte)((val >> 16) & 0xFF);
                                    a = 255;
                                }
                                break;
                            }
                            case 24:
                            {
                                int p = srcRow + x * 3;
                                b = dib[p];
                                g = dib[p + 1];
                                r = dib[p + 2];
                                break;
                            }
                            case 16:
                            {
                                uint val = BitConverter.ToUInt16(dib, srcRow + x * 2);
                                r = ExtractChannel(val, rMask);
                                g = ExtractChannel(val, gMask);
                                b = ExtractChannel(val, bMask);
                                if (aMask != 0) a = ExtractChannel(val, aMask);
                                break;
                            }
                            case 8:
                            {
                                int idx = dib[srcRow + x];
                                if (idx >= paletteEntries) return null;
                                int p = palStart + idx * 4;
                                b = dib[p];
                                g = dib[p + 1];
                                r = dib[p + 2];
                                break;
                            }
                            case 4:
                            {
                                byte packed = dib[srcRow + (x >> 1)];
                                int idx = (x & 1) == 0 ? (packed >> 4) : (packed & 0x0F);
                                if (idx >= paletteEntries) return null;
                                int p = palStart + idx * 4;
                                b = dib[p];
                                g = dib[p + 1];
                                r = dib[p + 2];
                                break;
                            }
                            case 1:
                            {
                                byte packed = dib[srcRow + (x >> 3)];
                                int idx = (packed >> (7 - (x & 7))) & 1;
                                if (idx >= paletteEntries) return null;
                                int p = palStart + idx * 4;
                                b = dib[p];
                                g = dib[p + 1];
                                r = dib[p + 2];
                                break;
                            }
                            default:
                                return null;
                        }

                        rawPng[dst] = r;
                        rawPng[dst + 1] = g;
                        rawPng[dst + 2] = b;
                        rawPng[dst + 3] = a;
                    }
                }

                return EncodeRgbaPng(width, height, rawPng);
            }
            catch (Exception ex) when (ex is OutOfMemoryException || ex is OverflowException || ex is ArgumentException)
            {
                return null;
            }
        }

        /// <summary>Builds a bottom-up 32bpp <c>BI_RGB</c> DIB from top-down BGRA pixels.</summary>
        public static byte[] EncodeDib32(int width, int height, byte[] bgraPixels)
        {
            if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
            if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
            int stride = width * 4;
            if (bgraPixels == null || bgraPixels.Length < stride * height)
                throw new ArgumentException("Pixel buffer is smaller than width * height * 4.", nameof(bgraPixels));

            byte[] dib = new byte[DibHeaderSize + stride * height];
            WriteInt32LE(dib, 0, DibHeaderSize);
            WriteInt32LE(dib, 4, width);
            WriteInt32LE(dib, 8, height);
            WriteInt16LE(dib, 12, 1);
            WriteInt16LE(dib, 14, 32);
            WriteInt32LE(dib, 16, BiRgb);
            WriteInt32LE(dib, 20, stride * height);

            for (int y = 0; y < height; y++)
            {
                int src = y * stride;
                int dst = DibHeaderSize + (height - 1 - y) * stride;
                Buffer.BlockCopy(bgraPixels, src, dib, dst, stride);
            }
            return dib;
        }

        private static byte[] EncodeRgbaPng(int width, int height, byte[] rawScanlines)
        {
            byte[] ihdr = new byte[13];
            WriteUInt32BE(ihdr, 0, (uint)width);
            WriteUInt32BE(ihdr, 4, (uint)height);
            ihdr[8] = 8;  // bit depth
            ihdr[9] = 6;  // color type: RGBA
            ihdr[10] = 0; // compression: deflate
            ihdr[11] = 0; // filter: adaptive
            ihdr[12] = 0; // interlace: none

            byte[] zlib = CompressZlib(rawScanlines);

            using var output = new MemoryStream(PngSignature.Length + 25 + zlib.Length + 24);
            output.Write(PngSignature, 0, PngSignature.Length);
            WriteChunk(output, 'I', 'H', 'D', 'R', ihdr);
            WriteChunk(output, 'I', 'D', 'A', 'T', zlib);
            WriteChunk(output, 'I', 'E', 'N', 'D', Array.Empty<byte>());
            return output.ToArray();
        }

        private static byte[] CompressZlib(byte[] data)
        {
            using var ms = new MemoryStream();
            ms.WriteByte(0x78); // CM=8, CINFO=7
            ms.WriteByte(0x9C); // default compression, checksum valid

            using (var deflate = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                deflate.Write(data, 0, data.Length);

            uint s1 = 1;
            uint s2 = 0;
            UpdateAdler32(data, 0, data.Length, ref s1, ref s2);
            uint adler = (s2 << 16) | s1;
            ms.WriteByte((byte)(adler >> 24));
            ms.WriteByte((byte)(adler >> 16));
            ms.WriteByte((byte)(adler >> 8));
            ms.WriteByte((byte)adler);
            return ms.ToArray();
        }

        private static void WriteChunk(Stream output, char a, char b, char c, char d, byte[] data)
        {
            byte[] header = new byte[8];
            WriteUInt32BE(header, 0, (uint)data.Length);
            header[4] = (byte)a;
            header[5] = (byte)b;
            header[6] = (byte)c;
            header[7] = (byte)d;
            output.Write(header, 0, 8);
            if (data.Length > 0)
                output.Write(data, 0, data.Length);

            uint crc = 0xFFFFFFFFu;
            crc = UpdateCrc32(crc, header, 4, 4);
            if (data.Length > 0)
                crc = UpdateCrc32(crc, data, 0, data.Length);
            crc ^= 0xFFFFFFFFu;

            byte[] crcBytes = new byte[4];
            WriteUInt32BE(crcBytes, 0, crc);
            output.Write(crcBytes, 0, 4);
        }

        private static bool IsValidBitDepth(byte colorType, byte bitDepth)
        {
            switch (colorType)
            {
                case 0: return bitDepth == 1 || bitDepth == 2 || bitDepth == 4 || bitDepth == 8 || bitDepth == 16;
                case 2: return bitDepth == 8 || bitDepth == 16;
                case 3: return bitDepth == 1 || bitDepth == 2 || bitDepth == 4 || bitDepth == 8;
                case 4: return bitDepth == 8 || bitDepth == 16;
                case 6: return bitDepth == 8 || bitDepth == 16;
                default: return false;
            }
        }

        private static long EstimateMaxScanlineBytes(uint width, uint height, byte colorType, byte bitDepth, byte interlace)
        {
            int channels = colorType switch
            {
                0 => 1,
                2 => 3,
                3 => 1,
                4 => 2,
                6 => 4,
                _ => 0,
            };
            if (channels == 0) return 0;
            long rowBytes = ((long)width * channels * bitDepth + 7L) / 8L;
            long baseSize = (rowBytes + 1L) * height;
            // Interlaced Adam7 adds at most extra filter bytes per pass; cap comfortably against bombs.
            return interlace == 1 ? baseSize + (long)height * 8L + 64L : baseSize;
        }

        private static byte ExtractChannel(uint value, uint mask)
        {
            if (mask == 0) return 0;
            int shift = 0;
            uint m = mask;
            while ((m & 1) == 0)
            {
                m >>= 1;
                shift++;
            }
            uint max = m;
            uint raw = (value & mask) >> shift;
            return max == 255 ? (byte)raw : (byte)((raw * 255u + max / 2u) / max);
        }

        private static bool IsChunkType(byte[] buffer, int offset, char a, char b, char c, char d)
            => buffer[offset] == (byte)a
               && buffer[offset + 1] == (byte)b
               && buffer[offset + 2] == (byte)c
               && buffer[offset + 3] == (byte)d;

        private static uint[] BuildCrcTable()
        {
            var table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++)
                    c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                table[i] = c;
            }
            return table;
        }

        private static uint ComputeCrc32(byte[] data, int offset, int count)
            => UpdateCrc32(0xFFFFFFFFu, data, offset, count) ^ 0xFFFFFFFFu;

        private static uint UpdateCrc32(uint crc, byte[] data, int offset, int count)
        {
            for (int i = 0; i < count; i++)
                crc = CrcTable[(crc ^ data[offset + i]) & 0xFF] ^ (crc >> 8);
            return crc;
        }

        private static void UpdateAdler32(byte[] data, int offset, int count, ref uint s1, ref uint s2)
        {
            const uint mod = 65521;
            for (int i = 0; i < count; i++)
            {
                s1 = (s1 + data[offset + i]) % mod;
                s2 = (s2 + s1) % mod;
            }
        }

        private static uint ReadUInt32BE(byte[] buffer, int offset)
            => ((uint)buffer[offset] << 24)
               | ((uint)buffer[offset + 1] << 16)
               | ((uint)buffer[offset + 2] << 8)
               | buffer[offset + 3];

        private static void WriteUInt32BE(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)(value >> 24);
            buffer[offset + 1] = (byte)(value >> 16);
            buffer[offset + 2] = (byte)(value >> 8);
            buffer[offset + 3] = (byte)value;
        }

        private static void WriteInt32LE(byte[] buffer, int offset, int value)
        {
            buffer[offset] = (byte)value;
            buffer[offset + 1] = (byte)(value >> 8);
            buffer[offset + 2] = (byte)(value >> 16);
            buffer[offset + 3] = (byte)(value >> 24);
        }

        private static void WriteInt16LE(byte[] buffer, int offset, short value)
        {
            buffer[offset] = (byte)value;
            buffer[offset + 1] = (byte)(value >> 8);
        }
    }
}
