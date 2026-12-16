using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace CyrFlip
{
    /// <summary>How a redaction rectangle obscures underlying pixels.</summary>
    internal enum RedactionMode
    {
        Pixelate,
        Blur,
    }

    /// <summary>
    /// Pixel-level redaction (mosaic pixelation and multi-pass box blur) for screenshot captures.
    /// Operates purely on 32bpp BGRA byte buffers and bitmaps so it can run both live on preview
    /// patches and destructively when <see cref="AnnotationComposer"/> bakes the final image.
    /// </summary>
    internal static class AnnotationRedactor
    {
        public static int BlockSizeForDpi(int dpi)
            => Math.Max(8, (int)Math.Round(10.0 * Math.Max(96, dpi) / 96.0));

        public static int BlurRadiusForBlockSize(int blockSize)
            => Math.Max(4, (int)Math.Round(Math.Max(1, blockSize) * 0.8));

        public static void PixelatePixels(byte[] bgra, int width, int height, int stride, int blockSize)
        {
            if (bgra == null || width <= 0 || height <= 0 || bgra.Length == 0) return;
            int step = Math.Max(2, blockSize);
            int rowSpan = Math.Abs(stride);
            if (rowSpan < width * 4) rowSpan = width * 4;

            for (int by = 0; by < height; by += step)
            {
                int yEnd = Math.Min(height, by + step);
                for (int bx = 0; bx < width; bx += step)
                {
                    int xEnd = Math.Min(width, bx + step);
                    long sumB = 0;
                    long sumG = 0;
                    long sumR = 0;
                    int count = 0;
                    for (int y = by; y < yEnd; y++)
                    {
                        int rowOffset = y * rowSpan;
                        for (int x = bx; x < xEnd; x++)
                        {
                            int idx = rowOffset + x * 4;
                            if (idx + 3 >= bgra.Length) continue;
                            sumB += bgra[idx];
                            sumG += bgra[idx + 1];
                            sumR += bgra[idx + 2];
                            count++;
                        }
                    }
                    if (count == 0) continue;
                    byte avgB = (byte)((sumB + count / 2) / count);
                    byte avgG = (byte)((sumG + count / 2) / count);
                    byte avgR = (byte)((sumR + count / 2) / count);
                    for (int y = by; y < yEnd; y++)
                    {
                        int rowOffset = y * rowSpan;
                        for (int x = bx; x < xEnd; x++)
                        {
                            int idx = rowOffset + x * 4;
                            if (idx + 3 >= bgra.Length) continue;
                            bgra[idx] = avgB;
                            bgra[idx + 1] = avgG;
                            bgra[idx + 2] = avgR;
                            bgra[idx + 3] = 255;
                        }
                    }
                }
            }
        }

        public static void BlurPixels(byte[] bgra, int width, int height, int stride, int radius)
        {
            if (bgra == null || width <= 0 || height <= 0 || radius <= 0 || bgra.Length == 0) return;
            int rowSpan = Math.Abs(stride);
            if (rowSpan < width * 4) rowSpan = width * 4;
            if (rowSpan * (long)height > bgra.Length) return;

            var temp = new byte[height * rowSpan];
            int window = radius * 2 + 1;

            // Three separable horizontal + vertical box passes closely approximate a Gaussian blur.
            for (int pass = 0; pass < 3; pass++)
            {
                // Horizontal pass: bgra -> temp
                for (int y = 0; y < height; y++)
                {
                    int rowOffset = y * rowSpan;
                    int sumB = 0;
                    int sumG = 0;
                    int sumR = 0;
                    for (int k = -radius; k <= radius; k++)
                    {
                        int sx = Clamp(k, 0, width - 1);
                        int idx = rowOffset + sx * 4;
                        sumB += bgra[idx];
                        sumG += bgra[idx + 1];
                        sumR += bgra[idx + 2];
                    }

                    for (int x = 0; x < width; x++)
                    {
                        int dst = rowOffset + x * 4;
                        temp[dst] = (byte)((sumB + window / 2) / window);
                        temp[dst + 1] = (byte)((sumG + window / 2) / window);
                        temp[dst + 2] = (byte)((sumR + window / 2) / window);
                        temp[dst + 3] = 255;

                        int removeX = Clamp(x - radius, 0, width - 1);
                        int addX = Clamp(x + radius + 1, 0, width - 1);
                        int removeIdx = rowOffset + removeX * 4;
                        int addIdx = rowOffset + addX * 4;
                        sumB += bgra[addIdx] - bgra[removeIdx];
                        sumG += bgra[addIdx + 1] - bgra[removeIdx + 1];
                        sumR += bgra[addIdx + 2] - bgra[removeIdx + 2];
                    }
                }

                // Vertical pass: temp -> bgra
                for (int x = 0; x < width; x++)
                {
                    int colOffset = x * 4;
                    int sumB = 0;
                    int sumG = 0;
                    int sumR = 0;
                    for (int k = -radius; k <= radius; k++)
                    {
                        int sy = Clamp(k, 0, height - 1);
                        int idx = sy * rowSpan + colOffset;
                        sumB += temp[idx];
                        sumG += temp[idx + 1];
                        sumR += temp[idx + 2];
                    }

                    for (int y = 0; y < height; y++)
                    {
                        int dst = y * rowSpan + colOffset;
                        bgra[dst] = (byte)((sumB + window / 2) / window);
                        bgra[dst + 1] = (byte)((sumG + window / 2) / window);
                        bgra[dst + 2] = (byte)((sumR + window / 2) / window);
                        bgra[dst + 3] = 255;

                        int removeY = Clamp(y - radius, 0, height - 1);
                        int addY = Clamp(y + radius + 1, 0, height - 1);
                        int removeIdx = removeY * rowSpan + colOffset;
                        int addIdx = addY * rowSpan + colOffset;
                        sumB += temp[addIdx] - temp[removeIdx];
                        sumG += temp[addIdx + 1] - temp[removeIdx + 1];
                        sumR += temp[addIdx + 2] - temp[removeIdx + 2];
                    }
                }
            }
        }

        public static Bitmap? CreatePatch(Bitmap sourceFrame, Rectangle virtualScreen, Rectangle virtualBounds,
            RedactionMode mode, int blockSize, out Rectangle clampedVirtual)
        {
            clampedVirtual = Rectangle.Empty;
            if (sourceFrame == null || virtualBounds.Width <= 0 || virtualBounds.Height <= 0)
                return null;

            Rectangle frameVirtual = Rectangle.Intersect(virtualScreen,
                new Rectangle(virtualScreen.X, virtualScreen.Y, sourceFrame.Width, sourceFrame.Height));
            Rectangle clipped = Rectangle.Intersect(virtualBounds, frameVirtual);
            if (clipped.Width <= 0 || clipped.Height <= 0)
                return null;

            var localSource = new Rectangle(clipped.X - virtualScreen.X, clipped.Y - virtualScreen.Y,
                clipped.Width, clipped.Height);

            byte[] pixels = ReadTightPixels(sourceFrame, localSource);
            ApplyMode(pixels, clipped.Width, clipped.Height, mode, blockSize);

            var patch = new Bitmap(clipped.Width, clipped.Height, PixelFormat.Format32bppArgb);
            try
            {
                WriteTightPixels(patch, new Rectangle(0, 0, clipped.Width, clipped.Height), pixels);
                clampedVirtual = clipped;
                return patch;
            }
            catch
            {
                patch.Dispose();
                throw;
            }
        }

        public static void ApplyInPlace(Bitmap target, Rectangle localBounds, RedactionMode mode, int blockSize)
        {
            if (target == null || localBounds.Width <= 0 || localBounds.Height <= 0)
                return;

            Rectangle clipped = Rectangle.Intersect(localBounds, new Rectangle(0, 0, target.Width, target.Height));
            if (clipped.Width <= 0 || clipped.Height <= 0)
                return;

            byte[] pixels = ReadTightPixels(target, clipped);
            ApplyMode(pixels, clipped.Width, clipped.Height, mode, blockSize);
            WriteTightPixels(target, clipped, pixels);
        }

        private static void ApplyMode(byte[] pixels, int width, int height, RedactionMode mode, int blockSize)
        {
            int effectiveBlock = blockSize > 0 ? blockSize : 10;
            if (mode == RedactionMode.Blur)
                BlurPixels(pixels, width, height, width * 4, BlurRadiusForBlockSize(effectiveBlock));
            else
                PixelatePixels(pixels, width, height, width * 4, effectiveBlock);
        }

        private static byte[] ReadTightPixels(Bitmap bitmap, Rectangle area)
        {
            int rowBytes = area.Width * 4;
            var pixels = new byte[area.Height * rowBytes];
            BitmapData data = bitmap.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < area.Height; y++)
                    Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * rowBytes, rowBytes);
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
            return pixels;
        }

        private static void WriteTightPixels(Bitmap bitmap, Rectangle area, byte[] pixels)
        {
            int rowBytes = area.Width * 4;
            BitmapData data = bitmap.LockBits(area, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < area.Height; y++)
                    Marshal.Copy(pixels, y * rowBytes, data.Scan0 + y * data.Stride, rowBytes);
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
        }

        private static int Clamp(int value, int min, int max)
            => value < min ? min : (value > max ? max : value);
    }
}
