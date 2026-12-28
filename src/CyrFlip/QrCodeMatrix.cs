using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace CyrFlip
{
    /// <summary>ISO/IEC 18004 error-correction level supported by <see cref="QrCodeMatrix"/>.</summary>
    internal enum QrErrorCorrectionLevel
    {
        /// <summary>~7% codeword recovery (format indicator bits <c>01</c>).</summary>
        Low = 0,
        /// <summary>~15% codeword recovery (format indicator bits <c>00</c>).</summary>
        Medium = 1,
    }

    /// <summary>
    /// Pure zero-dependency ISO/IEC 18004 QR code encoder (byte mode, ECC-L and ECC-M, Versions 1..20 covering
    /// up to 512-char <c>FMSLINK1:</c> payloads and beyond) with GDI <see cref="Bitmap"/> rendering for <c>net48</c>
    /// and raw BGRA32 pixel export for WPF <c>BitmapSource</c> on <c>net10.0-windows</c> (CYRFLP-0604).
    /// </summary>
    internal sealed class QrCodeMatrix
    {
        public const int MinVersion = 1;
        public const int MaxVersion = 20;
        public const int QuietZone = 4;

        private readonly bool[] _modules;

        private QrCodeMatrix(int version, QrErrorCorrectionLevel ecLevel, int maskPattern, bool[] modules)
        {
            Version = version;
            ErrorCorrectionLevel = ecLevel;
            MaskPattern = maskPattern;
            Size = 4 * version + 17;
            _modules = modules;
        }

        public int Version { get; }
        public QrErrorCorrectionLevel ErrorCorrectionLevel { get; }
        public int MaskPattern { get; }
        /// <summary>Matrix edge length in modules, excluding the quiet zone (<c>4 * Version + 17</c>).</summary>
        public int Size { get; }

        /// <summary>True for a dark module, false for a light module (out-of-bounds returns false / quiet zone).</summary>
        public bool this[int row, int col]
        {
            get
            {
                if ((uint)row >= (uint)Size || (uint)col >= (uint)Size) return false;
                return _modules[row * Size + col];
            }
        }

        /// <summary>Encodes UTF-8 text in ISO/IEC 18004 byte mode at the smallest version (1..20) that fits.</summary>
        public static QrCodeMatrix Encode(string text, QrErrorCorrectionLevel ecLevel = QrErrorCorrectionLevel.Medium)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));
            return EncodeBytes(Encoding.UTF8.GetBytes(text), ecLevel);
        }

        /// <summary>Encodes raw bytes in ISO/IEC 18004 byte mode at the smallest version (1..20) that fits.</summary>
        public static QrCodeMatrix EncodeBytes(byte[] data, QrErrorCorrectionLevel ecLevel = QrErrorCorrectionLevel.Medium)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            int version = SelectVersion(data.Length, ecLevel);
            if (version < 0)
                throw new ArgumentException($"Payload of {data.Length} bytes exceeds QR Version {MaxVersion} ({ecLevel}) capacity.", nameof(data));

            BlockSpec spec = GetBlockSpec(version, ecLevel);
            byte[] dataCodewords = BuildDataCodewords(data, version, spec.TotalDataCodewords);
            byte[] allCodewords = AddEccAndInterleave(dataCodewords, spec);

            int size = 4 * version + 17;
            bool[] functionMask = new bool[size * size];
            bool[] baseModules = new bool[size * size];

            DrawFunctionPatterns(baseModules, functionMask, version, size);
            DrawCodewords(baseModules, functionMask, size, allCodewords);

            int bestMask = 0;
            int bestPenalty = int.MaxValue;
            bool[] bestModules = new bool[size * size];
            bool[] candidate = new bool[size * size];

            for (int mask = 0; mask < 8; mask++)
            {
                Array.Copy(baseModules, candidate, baseModules.Length);
                ApplyMask(candidate, functionMask, size, mask);
                DrawFormatBits(candidate, size, ecLevel, mask);
                int penalty = ComputePenalty(candidate, size);
                if (penalty < bestPenalty)
                {
                    bestPenalty = penalty;
                    bestMask = mask;
                    Array.Copy(candidate, bestModules, candidate.Length);
                }
            }

            return new QrCodeMatrix(version, ecLevel, bestMask, bestModules);
        }

        /// <summary>Maximum UTF-8 byte length that fits into <paramref name="version"/> at <paramref name="ecLevel"/>.</summary>
        internal static int ByteCapacity(int version, QrErrorCorrectionLevel ecLevel)
        {
            BlockSpec spec = GetBlockSpec(version, ecLevel);
            int headerBits = 4 + (version <= 9 ? 8 : 16);
            return (spec.TotalDataCodewords * 8 - headerBits) / 8;
        }

        /// <summary>
        /// Renders the QR matrix plus <paramref name="quietZone"/> light modules on every edge into a BGRA32 pixel buffer.
        /// Dark modules are opaque black (<c>0x00,0x00,0x00,0xFF</c>); light modules are opaque white (<c>0xFF,0xFF,0xFF,0xFF</c>).
        /// </summary>
        public byte[] RenderBgra32(int modulePixels, int quietZone, out int pixelWidth, out int pixelHeight)
        {
            if (modulePixels < 1) throw new ArgumentOutOfRangeException(nameof(modulePixels));
            if (quietZone < 0) throw new ArgumentOutOfRangeException(nameof(quietZone));

            int totalModules = Size + quietZone * 2;
            pixelWidth = totalModules * modulePixels;
            pixelHeight = totalModules * modulePixels;
            int stride = pixelWidth * 4;
            byte[] pixels = new byte[stride * pixelHeight];

            // Fill opaque white (quiet zone + light modules) without using any System.Drawing.Color literal.
            for (int i = 0; i < pixels.Length; i++) pixels[i] = 0xFF;

            for (int r = 0; r < Size; r++)
            {
                int rowOffset = r * Size;
                int py0 = (r + quietZone) * modulePixels;
                for (int c = 0; c < Size; c++)
                {
                    if (!_modules[rowOffset + c]) continue;
                    int px0 = (c + quietZone) * modulePixels;
                    for (int dy = 0; dy < modulePixels; dy++)
                    {
                        int rowStart = (py0 + dy) * stride + px0 * 4;
                        for (int dx = 0; dx < modulePixels; dx++)
                        {
                            int idx = rowStart + dx * 4;
                            pixels[idx] = 0x00;
                            pixels[idx + 1] = 0x00;
                            pixels[idx + 2] = 0x00;
                            pixels[idx + 3] = 0xFF;
                        }
                    }
                }
            }
            return pixels;
        }

        /// <summary>Renders the QR matrix into a GDI <see cref="Bitmap"/> (Format32bppArgb) for WinForms display.</summary>
        public Bitmap RenderGdiBitmap(int modulePixels = 4, int quietZone = QuietZone)
        {
            byte[] pixels = RenderBgra32(modulePixels, quietZone, out int w, out int h);
            var bitmap = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            BitmapData data = bitmap.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                int rowBytes = w * 4;
                if (data.Stride == rowBytes)
                {
                    Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
                }
                else
                {
                    for (int y = 0; y < h; y++)
                        Marshal.Copy(pixels, y * rowBytes, IntPtr.Add(data.Scan0, y * data.Stride), rowBytes);
                }
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
            return bitmap;
        }

        // ---- ISO/IEC 18004 version & block specification tables (Versions 1..20, ECC-L & ECC-M) ----

        internal readonly struct BlockSpec
        {
            public readonly int TotalCodewords;
            public readonly int EcCodewordsPerBlock;
            public readonly int Group1Blocks;
            public readonly int Group1DataCodewords;
            public readonly int Group2Blocks;
            public readonly int Group2DataCodewords;

            public int TotalBlocks => Group1Blocks + Group2Blocks;
            public int TotalDataCodewords => Group1Blocks * Group1DataCodewords + Group2Blocks * Group2DataCodewords;

            public BlockSpec(int totalCodewords, int ecPerBlock, int g1Blocks, int g1Data, int g2Blocks, int g2Data)
            {
                TotalCodewords = totalCodewords;
                EcCodewordsPerBlock = ecPerBlock;
                Group1Blocks = g1Blocks;
                Group1DataCodewords = g1Data;
                Group2Blocks = g2Blocks;
                Group2DataCodewords = g2Data;
            }
        }

        // ISO/IEC 18004 Table 9 - ECC Level L (Versions 1..20)
        private static readonly BlockSpec[] SpecsLow =
        {
            new BlockSpec(26,   7,  1,  19, 0,   0), // V1
            new BlockSpec(44,   10, 1,  34, 0,   0), // V2
            new BlockSpec(70,   15, 1,  55, 0,   0), // V3
            new BlockSpec(100,  20, 1,  80, 0,   0), // V4
            new BlockSpec(134,  26, 1, 108, 0,   0), // V5
            new BlockSpec(172,  18, 2,  68, 0,   0), // V6
            new BlockSpec(196,  20, 2,  78, 0,   0), // V7
            new BlockSpec(242,  24, 2,  97, 0,   0), // V8
            new BlockSpec(292,  30, 2, 116, 0,   0), // V9
            new BlockSpec(346,  18, 2,  68, 2,  69), // V10
            new BlockSpec(404,  20, 4,  81, 0,   0), // V11
            new BlockSpec(466,  24, 2,  92, 2,  93), // V12
            new BlockSpec(532,  26, 4, 107, 0,   0), // V13
            new BlockSpec(581,  30, 3, 115, 1, 116), // V14
            new BlockSpec(655,  22, 5,  87, 1,  88), // V15
            new BlockSpec(733,  24, 5,  98, 1,  99), // V16
            new BlockSpec(815,  28, 1, 107, 5, 108), // V17
            new BlockSpec(901,  30, 5, 120, 1, 121), // V18
            new BlockSpec(991,  28, 3, 113, 4, 114), // V19
            new BlockSpec(1085, 28, 3, 107, 5, 108), // V20
        };

        // ISO/IEC 18004 Table 9 - ECC Level M (Versions 1..20)
        private static readonly BlockSpec[] SpecsMedium =
        {
            new BlockSpec(26,   10, 1, 16,  0,  0), // V1
            new BlockSpec(44,   16, 1, 28,  0,  0), // V2
            new BlockSpec(70,   26, 1, 44,  0,  0), // V3
            new BlockSpec(100,  18, 2, 32,  0,  0), // V4
            new BlockSpec(134,  24, 2, 43,  0,  0), // V5
            new BlockSpec(172,  16, 4, 27,  0,  0), // V6
            new BlockSpec(196,  18, 4, 31,  0,  0), // V7
            new BlockSpec(242,  22, 2, 38,  2, 39), // V8
            new BlockSpec(292,  22, 3, 36,  2, 37), // V9
            new BlockSpec(346,  26, 4, 43,  1, 44), // V10
            new BlockSpec(404,  30, 1, 50,  4, 51), // V11
            new BlockSpec(466,  22, 6, 36,  2, 37), // V12
            new BlockSpec(532,  22, 8, 37,  1, 38), // V13
            new BlockSpec(581,  24, 4, 40,  5, 41), // V14
            new BlockSpec(655,  24, 5, 41,  5, 42), // V15
            new BlockSpec(733,  28, 7, 45,  3, 46), // V16
            new BlockSpec(815,  28, 10, 46, 1, 47), // V17
            new BlockSpec(901,  26, 9, 43,  4, 44), // V18
            new BlockSpec(991,  26, 3, 44, 11, 45), // V19
            new BlockSpec(1085, 26, 3, 41, 13, 42), // V20
        };

        // ISO/IEC 18004 Annex E Table E.1 - alignment pattern center coordinates (Versions 1..20)
        private static readonly int[][] AlignmentCenters =
        {
            Array.Empty<int>(),         // V1
            new[] { 6, 18 },            // V2
            new[] { 6, 22 },            // V3
            new[] { 6, 26 },            // V4
            new[] { 6, 30 },            // V5
            new[] { 6, 34 },            // V6
            new[] { 6, 22, 38 },        // V7
            new[] { 6, 24, 42 },        // V8
            new[] { 6, 26, 46 },        // V9
            new[] { 6, 28, 50 },        // V10
            new[] { 6, 30, 54 },        // V11
            new[] { 6, 32, 58 },        // V12
            new[] { 6, 34, 62 },        // V13
            new[] { 6, 26, 46, 66 },    // V14
            new[] { 6, 26, 48, 70 },    // V15
            new[] { 6, 26, 50, 74 },    // V16
            new[] { 6, 30, 54, 78 },    // V17
            new[] { 6, 30, 56, 82 },    // V18
            new[] { 6, 30, 58, 86 },    // V19
            new[] { 6, 34, 62, 90 },    // V20
        };

        internal static BlockSpec GetBlockSpec(int version, QrErrorCorrectionLevel ecLevel)
        {
            if (version < MinVersion || version > MaxVersion)
                throw new ArgumentOutOfRangeException(nameof(version));
            return ecLevel == QrErrorCorrectionLevel.Low
                ? SpecsLow[version - 1]
                : SpecsMedium[version - 1];
        }

        internal static int[] GetAlignmentCenters(int version)
        {
            if (version < MinVersion || version > MaxVersion)
                throw new ArgumentOutOfRangeException(nameof(version));
            return AlignmentCenters[version - 1];
        }

        private static int SelectVersion(int byteLength, QrErrorCorrectionLevel ecLevel)
        {
            for (int v = MinVersion; v <= MaxVersion; v++)
            {
                if (byteLength <= ByteCapacity(v, ecLevel))
                    return v;
            }
            return -1;
        }

        // ---- Data encoding (byte mode) ----

        internal static byte[] BuildDataCodewords(byte[] data, int version, int totalDataCodewords)
        {
            var bits = new List<bool>(totalDataCodewords * 8);
            // Byte mode indicator: 0100
            AppendBits(bits, 0b0100, 4);
            // Character count indicator: 8 bits for V1..V9, 16 bits for V10..V20
            int countBits = version <= 9 ? 8 : 16;
            AppendBits(bits, data.Length, countBits);
            for (int i = 0; i < data.Length; i++)
                AppendBits(bits, data[i], 8);

            int capacityBits = totalDataCodewords * 8;
            int terminator = Math.Min(4, capacityBits - bits.Count);
            AppendBits(bits, 0, terminator);
            while (bits.Count % 8 != 0) bits.Add(false);

            byte[] result = new byte[totalDataCodewords];
            int byteCount = bits.Count / 8;
            for (int i = 0; i < byteCount; i++)
            {
                byte b = 0;
                for (int j = 0; j < 8; j++)
                    if (bits[i * 8 + j]) b |= (byte)(1 << (7 - j));
                result[i] = b;
            }

            // Alternating pad codewords: 0xEC, 0x11
            for (int i = byteCount; i < totalDataCodewords; i++)
                result[i] = ((i - byteCount) & 1) == 0 ? (byte)0xEC : (byte)0x11;

            return result;
        }

        private static void AppendBits(List<bool> bits, int value, int length)
        {
            for (int i = length - 1; i >= 0; i--)
                bits.Add(((value >> i) & 1) != 0);
        }

        // ---- Reed-Solomon GF(256) (primitive polynomial x^8 + x^4 + x^3 + x^2 + 1 = 0x11D) ----

        internal static byte GfMultiply(byte x, byte y)
        {
            int z = 0;
            for (int i = 7; i >= 0; i--)
            {
                z = (z << 1) ^ ((z >> 7) * 0x11D);
                if (((y >> i) & 1) != 0) z ^= x;
            }
            return (byte)z;
        }

        internal static byte[] ReedSolomonGenerator(int degree)
        {
            byte[] poly = new byte[degree];
            poly[degree - 1] = 1;
            byte root = 1;
            for (int i = 0; i < degree; i++)
            {
                for (int j = 0; j < degree; j++)
                {
                    poly[j] = GfMultiply(poly[j], root);
                    if (j + 1 < degree)
                        poly[j] ^= poly[j + 1];
                }
                root = GfMultiply(root, 0x02);
            }
            return poly;
        }

        internal static byte[] ReedSolomonRemainder(byte[] data, int offset, int length, byte[] generator)
        {
            byte[] result = new byte[generator.Length];
            for (int i = 0; i < length; i++)
            {
                byte factor = (byte)(data[offset + i] ^ result[0]);
                Array.Copy(result, 1, result, 0, result.Length - 1);
                result[result.Length - 1] = 0;
                for (int j = 0; j < generator.Length; j++)
                    result[j] ^= GfMultiply(generator[j], factor);
            }
            return result;
        }

        internal static byte[] AddEccAndInterleave(byte[] dataCodewords, BlockSpec spec)
        {
            byte[] generator = ReedSolomonGenerator(spec.EcCodewordsPerBlock);
            int totalBlocks = spec.TotalBlocks;
            byte[][] dataBlocks = new byte[totalBlocks][];
            byte[][] ecBlocks = new byte[totalBlocks][];

            int pos = 0;
            int blockIndex = 0;
            for (int i = 0; i < spec.Group1Blocks; i++)
            {
                byte[] blk = new byte[spec.Group1DataCodewords];
                Array.Copy(dataCodewords, pos, blk, 0, spec.Group1DataCodewords);
                pos += spec.Group1DataCodewords;
                dataBlocks[blockIndex] = blk;
                ecBlocks[blockIndex] = ReedSolomonRemainder(blk, 0, blk.Length, generator);
                blockIndex++;
            }
            for (int i = 0; i < spec.Group2Blocks; i++)
            {
                byte[] blk = new byte[spec.Group2DataCodewords];
                Array.Copy(dataCodewords, pos, blk, 0, spec.Group2DataCodewords);
                pos += spec.Group2DataCodewords;
                dataBlocks[blockIndex] = blk;
                ecBlocks[blockIndex] = ReedSolomonRemainder(blk, 0, blk.Length, generator);
                blockIndex++;
            }

            int maxDataLen = spec.Group2Blocks > 0 ? spec.Group2DataCodewords : spec.Group1DataCodewords;
            byte[] interleaved = new byte[spec.TotalCodewords];
            int outPos = 0;
            for (int i = 0; i < maxDataLen; i++)
            {
                for (int b = 0; b < totalBlocks; b++)
                {
                    if (i < dataBlocks[b].Length)
                        interleaved[outPos++] = dataBlocks[b][i];
                }
            }
            for (int i = 0; i < spec.EcCodewordsPerBlock; i++)
            {
                for (int b = 0; b < totalBlocks; b++)
                    interleaved[outPos++] = ecBlocks[b][i];
            }
            return interleaved;
        }

        // ---- Function patterns, format bits, version bits ----

        internal static int ComputeFormatBits(QrErrorCorrectionLevel ecLevel, int maskPattern)
        {
            // ISO/IEC 18004 Table 25: L = 01, M = 00
            int ecBits = ecLevel == QrErrorCorrectionLevel.Low ? 0b01 : 0b00;
            int data = (ecBits << 3) | (maskPattern & 0x07);
            int rem = data;
            for (int i = 0; i < 10; i++)
                rem = (rem << 1) ^ ((rem >> 9) * 0x537);
            return ((data << 10) | rem) ^ 0x5412;
        }

        internal static int ComputeVersionBits(int version)
        {
            int rem = version;
            for (int i = 0; i < 12; i++)
                rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
            return (version << 12) | rem;
        }

        internal static void DrawFunctionPatterns(bool[] modules, bool[] functionMask, int version, int size)
        {
            // Timing patterns (row 6 and col 6)
            for (int i = 0; i < size; i++)
            {
                SetFunction(modules, functionMask, size, 6, i, (i & 1) == 0);
                SetFunction(modules, functionMask, size, i, 6, (i & 1) == 0);
            }

            // Three 7x7 finder patterns + 1-module light separator
            DrawFinderPattern(modules, functionMask, size, 3, 3);
            DrawFinderPattern(modules, functionMask, size, 3, size - 4);
            DrawFinderPattern(modules, functionMask, size, size - 4, 3);

            // Alignment patterns (V2..V20)
            int[] centers = GetAlignmentCenters(version);
            for (int i = 0; i < centers.Length; i++)
            {
                for (int j = 0; j < centers.Length; j++)
                {
                    bool overlapsFinder = (i == 0 && j == 0)
                        || (i == 0 && j == centers.Length - 1)
                        || (i == centers.Length - 1 && j == 0);
                    if (!overlapsFinder)
                        DrawAlignmentPattern(modules, functionMask, size, centers[i], centers[j]);
                }
            }

            // Reserve format information strips + dark module (4*V + 9, 8)
            DrawFormatBits(modules, size, QrErrorCorrectionLevel.Low, 0, functionMask);

            // Version information blocks (V7..V20)
            if (version >= 7)
                DrawVersionBits(modules, functionMask, version, size);
        }

        private static void DrawFinderPattern(bool[] modules, bool[] functionMask, int size, int centerRow, int centerCol)
        {
            for (int dy = -4; dy <= 4; dy++)
            {
                for (int dx = -4; dx <= 4; dx++)
                {
                    int r = centerRow + dy;
                    int c = centerCol + dx;
                    if ((uint)r >= (uint)size || (uint)c >= (uint)size) continue;
                    int dist = Math.Max(Math.Abs(dy), Math.Abs(dx));
                    bool dark = dist != 2 && dist != 4;
                    SetFunction(modules, functionMask, size, r, c, dark);
                }
            }
        }

        private static void DrawAlignmentPattern(bool[] modules, bool[] functionMask, int size, int centerRow, int centerCol)
        {
            for (int dy = -2; dy <= 2; dy++)
            {
                for (int dx = -2; dx <= 2; dx++)
                {
                    int dist = Math.Max(Math.Abs(dy), Math.Abs(dx));
                    SetFunction(modules, functionMask, size, centerRow + dy, centerCol + dx, dist != 1);
                }
            }
        }

        private static void DrawFormatBits(bool[] modules, int size, QrErrorCorrectionLevel ecLevel, int maskPattern, bool[]? functionMask = null)
        {
            int bits = ComputeFormatBits(ecLevel, maskPattern);

            // Top-left vertical (col 8, rows 0..8 skipping 6) + horizontal (row 8, cols 7..0 skipping 6)
            for (int i = 0; i <= 5; i++) SetMaybeFunction(modules, functionMask, size, i, 8, ((bits >> i) & 1) != 0);
            SetMaybeFunction(modules, functionMask, size, 7, 8, ((bits >> 6) & 1) != 0);
            SetMaybeFunction(modules, functionMask, size, 8, 8, ((bits >> 7) & 1) != 0);
            SetMaybeFunction(modules, functionMask, size, 8, 7, ((bits >> 8) & 1) != 0);
            for (int i = 9; i < 15; i++) SetMaybeFunction(modules, functionMask, size, 8, 14 - i, ((bits >> i) & 1) != 0);

            // Second copy: top-right horizontal (row 8, cols size-1..size-8) + bottom-left vertical (col 8, rows size-7..size-1)
            for (int i = 0; i < 8; i++) SetMaybeFunction(modules, functionMask, size, 8, size - 1 - i, ((bits >> i) & 1) != 0);
            for (int i = 8; i < 15; i++) SetMaybeFunction(modules, functionMask, size, size - 15 + i, 8, ((bits >> i) & 1) != 0);

            // Fixed dark module at (size - 8, 8) == (4*V + 9, 8)
            SetMaybeFunction(modules, functionMask, size, size - 8, 8, true);
        }

        private static void DrawVersionBits(bool[] modules, bool[] functionMask, int version, int size)
        {
            int bits = ComputeVersionBits(version);
            for (int i = 0; i < 18; i++)
            {
                bool bit = ((bits >> i) & 1) != 0;
                int a = size - 11 + (i % 3);
                int b = i / 3;
                SetFunction(modules, functionMask, size, a, b, bit);
                SetFunction(modules, functionMask, size, b, a, bit);
            }
        }

        private static void SetFunction(bool[] modules, bool[] functionMask, int size, int row, int col, bool dark)
        {
            int idx = row * size + col;
            modules[idx] = dark;
            functionMask[idx] = true;
        }

        private static void SetMaybeFunction(bool[] modules, bool[]? functionMask, int size, int row, int col, bool dark)
        {
            int idx = row * size + col;
            modules[idx] = dark;
            if (functionMask != null) functionMask[idx] = true;
        }

        // ---- Data placement, masking & ISO/IEC 18004 penalty scoring ----

        private static void DrawCodewords(bool[] modules, bool[] functionMask, int size, byte[] codewords)
        {
            int bitIndex = 0;
            int totalBits = codewords.Length * 8;
            for (int right = size - 1; right >= 1; right -= 2)
            {
                if (right == 6) right = 5;
                bool upward = ((right + 1) & 2) == 0;
                for (int vert = 0; vert < size; vert++)
                {
                    int row = upward ? size - 1 - vert : vert;
                    for (int j = 0; j < 2; j++)
                    {
                        int col = right - j;
                        int idx = row * size + col;
                        if (functionMask[idx]) continue;
                        bool dark = false;
                        if (bitIndex < totalBits)
                            dark = ((codewords[bitIndex >> 3] >> (7 - (bitIndex & 7))) & 1) != 0;
                        modules[idx] = dark;
                        bitIndex++;
                    }
                }
            }
        }

        private static void ApplyMask(bool[] modules, bool[] functionMask, int size, int mask)
        {
            for (int r = 0; r < size; r++)
            {
                int rowOffset = r * size;
                for (int c = 0; c < size; c++)
                {
                    int idx = rowOffset + c;
                    if (functionMask[idx]) continue;
                    bool invert;
                    switch (mask)
                    {
                        case 0: invert = ((r + c) & 1) == 0; break;
                        case 1: invert = (r & 1) == 0; break;
                        case 2: invert = (c % 3) == 0; break;
                        case 3: invert = ((r + c) % 3) == 0; break;
                        case 4: invert = (((r / 2) + (c / 3)) & 1) == 0; break;
                        case 5: invert = ((r * c) % 2 + (r * c) % 3) == 0; break;
                        case 6: invert = ((((r * c) % 2) + ((r * c) % 3)) & 1) == 0; break;
                        default: invert = ((((r + c) % 2) + ((r * c) % 3)) & 1) == 0; break;
                    }
                    if (invert) modules[idx] = !modules[idx];
                }
            }
        }

        private static int ComputePenalty(bool[] modules, int size)
        {
            int penalty = 0;

            // Rule N1 + N3: horizontal runs & finder-like patterns
            for (int r = 0; r < size; r++)
            {
                int rowOffset = r * size;
                bool runColor = modules[rowOffset];
                int runLen = 1;
                for (int c = 1; c < size; c++)
                {
                    bool color = modules[rowOffset + c];
                    if (color == runColor)
                    {
                        runLen++;
                    }
                    else
                    {
                        if (runLen >= 5) penalty += 3 + (runLen - 5);
                        runColor = color;
                        runLen = 1;
                    }
                }
                if (runLen >= 5) penalty += 3 + (runLen - 5);

                for (int c = 0; c <= size - 11; c++)
                {
                    if (MatchesFinderLikeHorizontal(modules, rowOffset + c))
                        penalty += 40;
                }
            }

            // Rule N1 + N3: vertical runs & finder-like patterns
            for (int c = 0; c < size; c++)
            {
                bool runColor = modules[c];
                int runLen = 1;
                for (int r = 1; r < size; r++)
                {
                    bool color = modules[r * size + c];
                    if (color == runColor)
                    {
                        runLen++;
                    }
                    else
                    {
                        if (runLen >= 5) penalty += 3 + (runLen - 5);
                        runColor = color;
                        runLen = 1;
                    }
                }
                if (runLen >= 5) penalty += 3 + (runLen - 5);

                for (int r = 0; r <= size - 11; r++)
                {
                    if (MatchesFinderLikeVertical(modules, size, r, c))
                        penalty += 40;
                }
            }

            // Rule N2: 2x2 blocks of same color
            for (int r = 0; r < size - 1; r++)
            {
                int row0 = r * size;
                int row1 = row0 + size;
                for (int c = 0; c < size - 1; c++)
                {
                    bool m = modules[row0 + c];
                    if (m == modules[row0 + c + 1] && m == modules[row1 + c] && m == modules[row1 + c + 1])
                        penalty += 3;
                }
            }

            // Rule N4: balance of dark vs total modules
            int darkCount = 0;
            for (int i = 0; i < modules.Length; i++)
                if (modules[i]) darkCount++;
            int total = modules.Length;
            int k = (Math.Abs(darkCount * 20 - total * 10) + total - 1) / total - 1;
            if (k > 0) penalty += k * 10;

            return penalty;
        }

        // Matches 1:1:3:1:1 with 4 light modules on either side (10111010000 or 00001011101)
        private static bool MatchesFinderLikeHorizontal(bool[] m, int i)
        {
            return (m[i] && !m[i + 1] && m[i + 2] && m[i + 3] && m[i + 4] && !m[i + 5] && m[i + 6]
                    && !m[i + 7] && !m[i + 8] && !m[i + 9] && !m[i + 10])
                || (!m[i] && !m[i + 1] && !m[i + 2] && !m[i + 3]
                    && m[i + 4] && !m[i + 5] && m[i + 6] && m[i + 7] && m[i + 8] && !m[i + 9] && m[i + 10]);
        }

        private static bool MatchesFinderLikeVertical(bool[] m, int size, int r, int c)
        {
            int i0 = r * size + c;
            bool b0 = m[i0], b1 = m[i0 + size], b2 = m[i0 + 2 * size], b3 = m[i0 + 3 * size],
                 b4 = m[i0 + 4 * size], b5 = m[i0 + 5 * size], b6 = m[i0 + 6 * size], b7 = m[i0 + 7 * size],
                 b8 = m[i0 + 8 * size], b9 = m[i0 + 9 * size], b10 = m[i0 + 10 * size];
            return (b0 && !b1 && b2 && b3 && b4 && !b5 && b6 && !b7 && !b8 && !b9 && !b10)
                || (!b0 && !b1 && !b2 && !b3 && b4 && !b5 && b6 && b7 && b8 && !b9 && b10);
        }
    }
}
