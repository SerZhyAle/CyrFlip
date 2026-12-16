using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace CyrFlip
{
    /// <summary>One captured 32bpp BGRA frame waiting to be encoded into an animated GIF.</summary>
    internal sealed class GifFrame
    {
        public GifFrame(byte[] bgra, int width, int height, int delayCentiseconds)
        {
            Bgra = bgra;
            Width = width;
            Height = height;
            DelayCentiseconds = delayCentiseconds;
        }

        public byte[] Bgra { get; }
        public int Width { get; }
        public int Height { get; }
        public int DelayCentiseconds { get; }
    }

    /// <summary>
    /// Pure C# GIF89a animated encoder with inter-frame transparency cropping and progressive
    /// <c>--max-bytes</c> reduction (ticket CYRFLP-0229). Zero external dependencies.
    /// </summary>
    internal static class AnimatedGifEncoder
    {
        private readonly struct ReductionStep
        {
            public ReductionStep(int maxColors, int frameStep, double scale)
            {
                MaxColors = maxColors;
                FrameStep = frameStep;
                Scale = scale;
            }

            public int MaxColors { get; }
            public int FrameStep { get; }
            public double Scale { get; }
        }

        private static readonly ReductionStep[] Ladder =
        {
            new ReductionStep(256, 1, 1.0),
            new ReductionStep(128, 1, 1.0),
            new ReductionStep(64, 1, 1.0),
            new ReductionStep(32, 1, 1.0),
            new ReductionStep(64, 2, 1.0),
            new ReductionStep(32, 2, 1.0),
            new ReductionStep(64, 2, 0.85),
            new ReductionStep(32, 2, 0.75),
            new ReductionStep(32, 3, 0.65),
            new ReductionStep(32, 3, 0.50),
            new ReductionStep(16, 4, 0.40),
            new ReductionStep(16, 5, 0.30),
            new ReductionStep(16, 8, 0.25),
        };

        /// <summary>
        /// Encodes <paramref name="frames"/> to GIF89a. If <paramref name="maxBytes"/> is specified, walks a
        /// deterministic reduction ladder until the output fits; returns <c>false</c> when even the smallest
        /// step exceeds <paramref name="maxBytes"/>.
        /// </summary>
        public static bool EncodeWithinLimit(IReadOnlyList<GifFrame> frames, int? maxBytes,
            out byte[] bytes, out int finalWidth, out int finalHeight, out int finalFrameCount)
        {
            bytes = Array.Empty<byte>();
            finalWidth = 0;
            finalHeight = 0;
            finalFrameCount = 0;
            if (frames.Count == 0) return false;

            if (!maxBytes.HasValue)
            {
                bytes = Encode(frames, 256, 1, 1.0, out finalWidth, out finalHeight, out finalFrameCount);
                return bytes.Length > 0;
            }

            for (int i = 0; i < Ladder.Length; i++)
            {
                ReductionStep step = Ladder[i];
                byte[] candidate = Encode(frames, step.MaxColors, step.FrameStep, step.Scale,
                    out int w, out int h, out int count);
                if (candidate.Length > 0 && candidate.Length <= maxBytes.Value)
                {
                    bytes = candidate;
                    finalWidth = w;
                    finalHeight = h;
                    finalFrameCount = count;
                    return true;
                }
            }
            return false;
        }

        public static byte[] Encode(IReadOnlyList<GifFrame> frames, int maxColors, int frameStep, double scale,
            out int outWidth, out int outHeight, out int outFrameCount)
        {
            outWidth = 0;
            outHeight = 0;
            outFrameCount = 0;
            if (frames.Count == 0) return Array.Empty<byte>();

            int step = Math.Max(1, frameStep);
            int baseW = frames[0].Width;
            int baseH = frames[0].Height;
            int targetW = Math.Max(RecordingMath.GifMinDimension, (int)Math.Round(baseW * scale));
            int targetH = Math.Max(RecordingMath.GifMinDimension, (int)Math.Round(baseH * scale));
            if (targetW > baseW) targetW = baseW;
            if (targetH > baseH) targetH = baseH;

            var keptFrames = new List<GifFrame>();
            for (int i = 0; i < frames.Count; i += step)
            {
                int combinedDelay = 0;
                int end = Math.Min(frames.Count, i + step);
                for (int j = i; j < end; j++)
                    combinedDelay += Math.Max(2, frames[j].DelayCentiseconds);
                combinedDelay = Math.Max(2, Math.Min(65535, combinedDelay));

                GifFrame src = frames[i];
                byte[] scaled = (src.Width == targetW && src.Height == targetH)
                    ? src.Bgra
                    : RecordingMath.ScaleBgra(src.Bgra, src.Width, src.Height, targetW, targetH);
                keptFrames.Add(new GifFrame(scaled, targetW, targetH, combinedDelay));
            }

            outWidth = targetW;
            outHeight = targetH;
            outFrameCount = keptFrames.Count;

            // Reserve 1 slot for transparent unchanged pixels in frames > 0.
            int wantedColors = Math.Max(2, Math.Min(256, maxColors));
            int colorCount = Math.Min(255, wantedColors - 1);
            byte[] palette = BuildGlobalPalette(keptFrames, colorCount, out int tableSize, out int colorBits);
            int transparentIndex = tableSize - 1;

            // 15-bit RGB555 -> palette index cache (0 = uncached, stores index + 1).
            var lut = new byte[32768];
            int pixelCount = targetW * targetH;
            byte[]? previousIndices = null;
            var currentIndices = new byte[pixelCount];
            var subPixels = new byte[pixelCount];

            using var ms = new MemoryStream();
            WriteAscii(ms, "GIF89a");
            WriteUInt16(ms, (ushort)targetW);
            WriteUInt16(ms, (ushort)targetH);
            // Global color table flag (0x80) | color resolution (7 << 4) | size-1 (colorBits - 1).
            ms.WriteByte((byte)(0x80 | 0x70 | ((colorBits - 1) & 0x07)));
            ms.WriteByte(0); // background color index
            ms.WriteByte(0); // pixel aspect ratio
            ms.Write(palette, 0, tableSize * 3);

            // NETSCAPE2.0 infinite loop extension.
            ms.WriteByte(0x21);
            ms.WriteByte(0xFF);
            ms.WriteByte(11);
            WriteAscii(ms, "NETSCAPE2.0");
            ms.WriteByte(3);
            ms.WriteByte(1);
            WriteUInt16(ms, 0); // loop forever
            ms.WriteByte(0);

            int minCodeSize = Math.Max(2, colorBits);

            for (int f = 0; f < keptFrames.Count; f++)
            {
                GifFrame frame = keptFrames[f];
                MapToPalette(frame.Bgra, pixelCount, palette, colorCount, lut, currentIndices);

                int left = 0, top = 0, subW = targetW, subH = targetH;
                bool useTransparency = f > 0 && previousIndices != null;

                if (useTransparency)
                {
                    int minX = targetW, minY = targetH, maxX = -1, maxY = -1;
                    for (int y = 0; y < targetH; y++)
                    {
                        int row = y * targetW;
                        for (int x = 0; x < targetW; x++)
                        {
                            int idx = row + x;
                            if (currentIndices[idx] != previousIndices![idx])
                            {
                                if (x < minX) minX = x;
                                if (x > maxX) maxX = x;
                                if (y < minY) minY = y;
                                if (y > maxY) maxY = y;
                            }
                        }
                    }

                    if (maxX < minX || maxY < minY)
                    {
                        left = 0; top = 0; subW = 1; subH = 1;
                        subPixels[0] = (byte)transparentIndex;
                    }
                    else
                    {
                        left = minX;
                        top = minY;
                        subW = maxX - minX + 1;
                        subH = maxY - minY + 1;
                        int pos = 0;
                        for (int y = top; y < top + subH; y++)
                        {
                            int row = y * targetW;
                            for (int x = left; x < left + subW; x++)
                            {
                                int idx = row + x;
                                byte c = currentIndices[idx];
                                subPixels[pos++] = c == previousIndices![idx] ? (byte)transparentIndex : c;
                            }
                        }
                    }
                }
                else
                {
                    Buffer.BlockCopy(currentIndices, 0, subPixels, 0, pixelCount);
                }

                // Graphic Control Extension (disposal = 1 keep frame, optional transparent index).
                ms.WriteByte(0x21);
                ms.WriteByte(0xF9);
                ms.WriteByte(4);
                byte packed = (byte)((1 << 2) | (useTransparency ? 1 : 0));
                ms.WriteByte(packed);
                WriteUInt16(ms, (ushort)frame.DelayCentiseconds);
                ms.WriteByte((byte)(useTransparency ? transparentIndex : 0));
                ms.WriteByte(0);

                // Image Descriptor.
                ms.WriteByte(0x2C);
                WriteUInt16(ms, (ushort)left);
                WriteUInt16(ms, (ushort)top);
                WriteUInt16(ms, (ushort)subW);
                WriteUInt16(ms, (ushort)subH);
                ms.WriteByte(0); // no local color table

                // Image Data (LZW).
                ms.WriteByte((byte)minCodeSize);
                WriteLzwData(ms, subPixels, subW * subH, minCodeSize);
                ms.WriteByte(0);

                if (previousIndices == null) previousIndices = new byte[pixelCount];
                Buffer.BlockCopy(currentIndices, 0, previousIndices, 0, pixelCount);
            }

            ms.WriteByte(0x3B);
            return ms.ToArray();
        }

        private static void MapToPalette(byte[] bgra, int pixelCount, byte[] palette, int colorCount, byte[] lut, byte[] indices)
        {
            for (int i = 0; i < pixelCount; i++)
            {
                int off = i * 4;
                int b = bgra[off];
                int g = bgra[off + 1];
                int r = bgra[off + 2];
                int key = ((r >> 3) << 10) | ((g >> 3) << 5) | (b >> 3);
                byte cached = lut[key];
                if (cached == 0)
                {
                    int best = 0;
                    int bestDist = int.MaxValue;
                    for (int c = 0; c < colorCount; c++)
                    {
                        int p = c * 3;
                        int dr = r - palette[p];
                        int dg = g - palette[p + 1];
                        int db = b - palette[p + 2];
                        int dist = dr * dr + dg * dg + db * db;
                        if (dist < bestDist)
                        {
                            bestDist = dist;
                            best = c;
                            if (dist == 0) break;
                        }
                    }
                    cached = (byte)(best + 1);
                    lut[key] = cached;
                }
                indices[i] = (byte)(cached - 1);
            }
        }

        private static byte[] BuildGlobalPalette(List<GifFrame> frames, int maxColors, out int tableSize, out int colorBits)
        {
            var samples = new List<int>(4096);
            int totalPixels = frames[0].Width * frames[0].Height;
            int stridePixels = Math.Max(1, (frames.Count * totalPixels) / 4096);

            int counter = 0;
            for (int f = 0; f < frames.Count; f++)
            {
                byte[] bgra = frames[f].Bgra;
                for (int i = 0; i < totalPixels; i++)
                {
                    if (counter++ % stridePixels != 0) continue;
                    int off = i * 4;
                    samples.Add((bgra[off + 2] << 16) | (bgra[off + 1] << 8) | bgra[off]);
                    if (samples.Count >= 4096) break;
                }
                if (samples.Count >= 4096) break;
            }
            if (samples.Count == 0) samples.Add(0);

            var boxes = new List<ColorBox> { new ColorBox(samples, 0, samples.Count) };
            while (boxes.Count < maxColors)
            {
                int bestIdx = -1;
                int bestRange = -1;
                for (int i = 0; i < boxes.Count; i++)
                {
                    if (boxes[i].Count < 2) continue;
                    int range = boxes[i].MaxRange;
                    if (range > bestRange)
                    {
                        bestRange = range;
                        bestIdx = i;
                    }
                }
                if (bestIdx < 0 || bestRange <= 0) break;
                ColorBox box = boxes[bestIdx];
                boxes.RemoveAt(bestIdx);
                box.Split(out ColorBox left, out ColorBox right);
                boxes.Add(left);
                boxes.Add(right);
            }

            int used = boxes.Count;
            int needed = used + 1; // +1 for transparent slot
            colorBits = 2;
            tableSize = 4;
            while (tableSize < needed && colorBits < 8)
            {
                colorBits++;
                tableSize <<= 1;
            }

            var palette = new byte[tableSize * 3];
            for (int i = 0; i < used && i < tableSize - 1; i++)
            {
                boxes[i].Average(out byte r, out byte g, out byte b);
                palette[i * 3] = r;
                palette[i * 3 + 1] = g;
                palette[i * 3 + 2] = b;
            }
            return palette;
        }

        private sealed class ColorBox
        {
            private readonly List<int> _samples;
            private readonly int _start;
            private readonly int _count;
            private int _minR, _maxR, _minG, _maxG, _minB, _maxB;

            public ColorBox(List<int> samples, int start, int count)
            {
                _samples = samples;
                _start = start;
                _count = count;
                ComputeBounds();
            }

            public int Count => _count;

            public int MaxRange
            {
                get
                {
                    int rr = _maxR - _minR;
                    int rg = _maxG - _minG;
                    int rb = _maxB - _minB;
                    return Math.Max(rr, Math.Max(rg, rb));
                }
            }

            private void ComputeBounds()
            {
                _minR = _minG = _minB = 255;
                _maxR = _maxG = _maxB = 0;
                for (int i = _start; i < _start + _count; i++)
                {
                    int c = _samples[i];
                    int r = (c >> 16) & 0xFF;
                    int g = (c >> 8) & 0xFF;
                    int b = c & 0xFF;
                    if (r < _minR) _minR = r; if (r > _maxR) _maxR = r;
                    if (g < _minG) _minG = g; if (g > _maxG) _maxG = g;
                    if (b < _minB) _minB = b; if (b > _maxB) _maxB = b;
                }
            }

            public void Split(out ColorBox left, out ColorBox right)
            {
                int rr = _maxR - _minR;
                int rg = _maxG - _minG;
                int rb = _maxB - _minB;
                int shift = rr >= rg && rr >= rb ? 16 : (rg >= rb ? 8 : 0);

                _samples.Sort(_start, _count, Comparer<int>.Create((a, b) =>
                    ((a >> shift) & 0xFF).CompareTo((b >> shift) & 0xFF)));

                int mid = _count / 2;
                left = new ColorBox(_samples, _start, mid);
                right = new ColorBox(_samples, _start + mid, _count - mid);
            }

            public void Average(out byte r, out byte g, out byte b)
            {
                long sr = 0, sg = 0, sb = 0;
                for (int i = _start; i < _start + _count; i++)
                {
                    int c = _samples[i];
                    sr += (c >> 16) & 0xFF;
                    sg += (c >> 8) & 0xFF;
                    sb += c & 0xFF;
                }
                r = (byte)(sr / Math.Max(1, _count));
                g = (byte)(sg / Math.Max(1, _count));
                b = (byte)(sb / Math.Max(1, _count));
            }
        }

        private static void WriteLzwData(Stream output, byte[] pixels, int length, int minCodeSize)
        {
            int clearCode = 1 << minCodeSize;
            int eoiCode = clearCode + 1;
            int nextCode = eoiCode + 1;
            int codeSize = minCodeSize + 1;
            int codeMask = (1 << codeSize) - 1;

            // Open-addressed hash table for (prefix << 8 | suffix) -> code (prime size > 4096).
            const int hashSize = 5003;
            var hashKey = new int[hashSize];
            var hashVal = new short[hashSize];
            for (int i = 0; i < hashSize; i++) hashKey[i] = -1;

            var bitBuffer = new SubBlockBitWriter(output);
            bitBuffer.WriteBits(clearCode, codeSize);

            if (length > 0)
            {
                int prefix = pixels[0];
                for (int i = 1; i < length; i++)
                {
                    byte k = pixels[i];
                    int key = (prefix << 8) | k;
                    int slot = (int)(((uint)key * 2654435761u) % (uint)hashSize);
                    bool found = false;
                    while (hashKey[slot] != -1)
                    {
                        if (hashKey[slot] == key)
                        {
                            prefix = hashVal[slot];
                            found = true;
                            break;
                        }
                        slot++;
                        if (slot == hashSize) slot = 0;
                    }
                    if (found) continue;

                    bitBuffer.WriteBits(prefix, codeSize);
                    if (nextCode < 4096)
                    {
                        hashKey[slot] = key;
                        hashVal[slot] = (short)nextCode;
                        nextCode++;
                        if (nextCode - 1 > codeMask && codeSize < 12)
                        {
                            codeSize++;
                            codeMask = (1 << codeSize) - 1;
                        }
                    }
                    else
                    {
                        bitBuffer.WriteBits(clearCode, codeSize);
                        for (int h = 0; h < hashSize; h++) hashKey[h] = -1;
                        nextCode = eoiCode + 1;
                        codeSize = minCodeSize + 1;
                        codeMask = (1 << codeSize) - 1;
                    }
                    prefix = k;
                }
                bitBuffer.WriteBits(prefix, codeSize);
            }

            bitBuffer.WriteBits(eoiCode, codeSize);
            bitBuffer.Flush();
        }

        private sealed class SubBlockBitWriter
        {
            private readonly Stream _output;
            private readonly byte[] _block = new byte[255];
            private int _blockPos;
            private int _bitAccum;
            private int _bitCount;

            public SubBlockBitWriter(Stream output)
            {
                _output = output;
            }

            public void WriteBits(int code, int bits)
            {
                _bitAccum |= code << _bitCount;
                _bitCount += bits;
                while (_bitCount >= 8)
                {
                    AddByte((byte)(_bitAccum & 0xFF));
                    _bitAccum >>= 8;
                    _bitCount -= 8;
                }
            }

            public void Flush()
            {
                if (_bitCount > 0)
                {
                    AddByte((byte)(_bitAccum & 0xFF));
                    _bitAccum = 0;
                    _bitCount = 0;
                }
                if (_blockPos > 0)
                {
                    _output.WriteByte((byte)_blockPos);
                    _output.Write(_block, 0, _blockPos);
                    _blockPos = 0;
                }
            }

            private void AddByte(byte b)
            {
                _block[_blockPos++] = b;
                if (_blockPos == 255)
                {
                    _output.WriteByte(255);
                    _output.Write(_block, 0, 255);
                    _blockPos = 0;
                }
            }
        }

        private static void WriteAscii(Stream s, string text)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(text);
            s.Write(bytes, 0, bytes.Length);
        }

        private static void WriteUInt16(Stream s, ushort value)
        {
            s.WriteByte((byte)(value & 0xFF));
            s.WriteByte((byte)((value >> 8) & 0xFF));
        }
    }
}
