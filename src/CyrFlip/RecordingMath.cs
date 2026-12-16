using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;

namespace CyrFlip
{
    /// <summary>Output container and codec for <c>record *</c> (ticket CYRFLP-0229).</summary>
    internal enum RecordingFormat
    {
        Mp4,
        Gif,
    }

    /// <summary>Whether the recording tracks a window or captures a fixed desktop rectangle.</summary>
    internal enum RecordingTargetKind
    {
        Window,
        Region,
    }

    /// <summary>Why a recording session ended.</summary>
    internal enum RecordingStoppedReason
    {
        Completed,
        StoppedEarly,
        WindowClosed,
        DiskFull,
        Failed,
    }

    /// <summary>Current lifecycle phase of <see cref="ScreenRecorder"/>.</summary>
    internal enum RecordingLifecycleState
    {
        Idle,
        Recording,
        Finalizing,
        Completed,
        Failed,
    }

    /// <summary>A single mouse button press recorded for optional <c>--clicks</c> rings.</summary>
    internal readonly struct ClickMark
    {
        public ClickMark(int screenX, int screenY, InputMouseButton button, long elapsedMs)
        {
            ScreenX = screenX;
            ScreenY = screenY;
            Button = button;
            ElapsedMs = elapsedMs;
        }

        public int ScreenX { get; }
        public int ScreenY { get; }
        public InputMouseButton Button { get; }
        public long ElapsedMs { get; }
    }

    /// <summary>
    /// Pure geometry, format resolution, colour conversion, and click-ring math for <c>record *</c>
    /// (ticket CYRFLP-0229). Zero Win32 calls and zero colour literals outside <see cref="ThemePalette"/>.
    /// </summary>
    internal static class RecordingMath
    {
        public const int MinSeconds = 1;
        public const int MaxSeconds = 300;
        public const int MinFps = 1;
        public const int MaxFps = 30;
        public const int DefaultMp4Fps = 15;
        public const int DefaultGifFps = 10;
        public const int MinOutputWidth = 64;
        public const int MaxOutputWidth = 3840;
        public const int MinRegionSide = 16;
        public const int MaxRegionSide = 16384;
        public const int MinGifMaxBytes = 4096;
        public const int MaxGifMaxBytes = 100 * 1024 * 1024;
        public const int Mp4MinDimension = 64;
        public const int GifMinDimension = 16;
        public const int ClickRingDurationMs = 400;
        public const long Mp4DiskReserveBytes = 4L * 1024 * 1024;
        public const long GifDiskReserveBytes = 2L * 1024 * 1024;

        /// <summary>Parses <c>x,y,width,height</c> in physical desktop pixels.</summary>
        public static bool TryParseRegion(string raw, out Rectangle rect)
        {
            rect = Rectangle.Empty;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string[] parts = raw.Split(',');
            if (parts.Length != 4) return false;
            if (!int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int x)) return false;
            if (!int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int y)) return false;
            if (!int.TryParse(parts[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int width)) return false;
            if (!int.TryParse(parts[3].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int height)) return false;
            if (width < MinRegionSide || width > MaxRegionSide) return false;
            if (height < MinRegionSide || height > MaxRegionSide) return false;
            rect = new Rectangle(x, y, width, height);
            return true;
        }

        /// <summary>
        /// Resolves <see cref="RecordingFormat"/> from <paramref name="explicitFormat"/> and/or
        /// <paramref name="outPath"/> extension. Rejects mismatches when both name different formats.
        /// </summary>
        public static bool TryResolveFormat(string outPath, string? explicitFormat,
            out RecordingFormat format, out bool extensionConflict)
        {
            format = RecordingFormat.Mp4;
            extensionConflict = false;

            string ext = Path.GetExtension(outPath ?? "").Trim().ToLowerInvariant();
            RecordingFormat? extFormat = ext == ".mp4" ? RecordingFormat.Mp4
                : (ext == ".gif" ? RecordingFormat.Gif : (RecordingFormat?)null);

            if (!string.IsNullOrWhiteSpace(explicitFormat))
            {
                string trimmed = explicitFormat!.Trim().ToLowerInvariant();
                RecordingFormat parsed;
                if (trimmed == "mp4") parsed = RecordingFormat.Mp4;
                else if (trimmed == "gif") parsed = RecordingFormat.Gif;
                else return false;

                if (extFormat.HasValue && extFormat.Value != parsed)
                {
                    extensionConflict = true;
                    return false;
                }
                format = parsed;
                return true;
            }

            if (!extFormat.HasValue) return false;
            format = extFormat.Value;
            return true;
        }

        /// <summary>Accepts <c>.jpg</c>, <c>.jpeg</c>, or <c>.png</c> for <c>--poster</c>.</summary>
        public static bool TryResolvePosterFormat(string posterPath, out bool isJpeg)
        {
            isJpeg = false;
            string ext = Path.GetExtension(posterPath ?? "").Trim().ToLowerInvariant();
            if (ext == ".jpg" || ext == ".jpeg")
            {
                isJpeg = true;
                return true;
            }
            if (ext == ".png")
            {
                isJpeg = false;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Computes encoder canvas dimensions: preserves aspect ratio when shrinking to <paramref name="maxWidth"/>
        /// (never enlarges), enforces even width/height and &gt;= 64 px for MP4, and &gt;= 16 px for GIF.
        /// </summary>
        public static Size ComputeCanvasSize(int sourceWidth, int sourceHeight, int? maxWidth, RecordingFormat format)
        {
            int w = Math.Max(1, sourceWidth);
            int h = Math.Max(1, sourceHeight);

            if (maxWidth.HasValue && w > maxWidth.Value)
            {
                int targetW = Math.Max(MinOutputWidth, maxWidth.Value);
                h = Math.Max(1, (int)Math.Round(h * (targetW / (double)w)));
                w = targetW;
            }

            if (format == RecordingFormat.Mp4)
            {
                w = Math.Max(Mp4MinDimension, (w + 1) & ~1);
                h = Math.Max(Mp4MinDimension, (h + 1) & ~1);
            }
            else
            {
                w = Math.Max(GifMinDimension, w);
                h = Math.Max(GifMinDimension, h);
            }
            return new Size(w, h);
        }

        /// <summary>Fits source inside canvas preserving aspect ratio, centered (used when window resizes or is smaller than min canvas).</summary>
        public static Rectangle ComputeLetterboxRect(int srcWidth, int srcHeight, int canvasWidth, int canvasHeight)
        {
            if (srcWidth <= 0 || srcHeight <= 0 || canvasWidth <= 0 || canvasHeight <= 0)
                return new Rectangle(0, 0, Math.Max(1, canvasWidth), Math.Max(1, canvasHeight));
            if (srcWidth == canvasWidth && srcHeight == canvasHeight)
                return new Rectangle(0, 0, canvasWidth, canvasHeight);

            double scale = Math.Min(canvasWidth / (double)srcWidth, canvasHeight / (double)srcHeight);
            int w = Math.Max(1, (int)Math.Round(srcWidth * scale));
            int h = Math.Max(1, (int)Math.Round(srcHeight * scale));
            int x = (canvasWidth - w) / 2;
            int y = (canvasHeight - h) / 2;
            return new Rectangle(x, y, w, h);
        }

        /// <summary>Places the indicator dot at the top-right corner of the recorded area, clamped inside the virtual screen.</summary>
        public static Point DotPosition(Rectangle recordedArea, int dotDiameter, Rectangle virtualScreen)
        {
            const int inset = 6;
            int size = Math.Max(4, dotDiameter);
            int x = recordedArea.Right - size - inset;
            int y = recordedArea.Top + inset;

            int minX = virtualScreen.Left;
            int minY = virtualScreen.Top;
            int maxX = Math.Max(minX, virtualScreen.Right - size);
            int maxY = Math.Max(minY, virtualScreen.Bottom - size);

            if (x < minX) x = minX;
            if (x > maxX) x = maxX;
            if (y < minY) y = minY;
            if (y > maxY) y = maxY;
            return new Point(x, y);
        }

        /// <summary>Draws expanding click-mark rings for recent button presses using palette roles only.</summary>
        public static void DrawClickRings(Graphics g, IReadOnlyList<ClickMark> marks,
            Rectangle captureRect, Rectangle destRect, long nowMs)
        {
            if (marks.Count == 0 || captureRect.Width <= 0 || captureRect.Height <= 0
                || destRect.Width <= 0 || destRect.Height <= 0)
                return;

            SmoothingMode oldMode = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            try
            {
                double sx = destRect.Width / (double)captureRect.Width;
                double sy = destRect.Height / (double)captureRect.Height;

                for (int i = 0; i < marks.Count; i++)
                {
                    ClickMark mark = marks[i];
                    long age = nowMs - mark.ElapsedMs;
                    if (age < 0 || age > ClickRingDurationMs) continue;
                    if (!captureRect.Contains(mark.ScreenX, mark.ScreenY)) continue;

                    float cx = (float)(destRect.X + (mark.ScreenX - captureRect.X) * sx);
                    float cy = (float)(destRect.Y + (mark.ScreenY - captureRect.Y) * sy);
                    double progress = age / (double)ClickRingDurationMs;
                    float radius = (float)(6.0 + 16.0 * progress);

                    Color ringColor = mark.Button == InputMouseButton.Right
                        ? ThemePalette.Light.Accent
                        : (mark.Button == InputMouseButton.Middle
                            ? ThemePalette.Light.StatusWarningFill
                            : ThemePalette.Light.StatusErrorFill);

                    using (var outerPen = new Pen(ThemePalette.CaptureFrame, 3.0f))
                    using (var innerPen = new Pen(ringColor, 2.0f))
                    {
                        g.DrawEllipse(outerPen, cx - radius, cy - radius, radius * 2f, radius * 2f);
                        g.DrawEllipse(innerPen, cx - radius, cy - radius, radius * 2f, radius * 2f);
                    }
                }
            }
            finally
            {
                g.SmoothingMode = oldMode;
            }
        }

        /// <summary>
        /// Converts a top-down 32bpp BGRA buffer to NV12 (<paramref name="width"/> and <paramref name="height"/> must be even).
        /// Uses BT.601 studio range (<c>Y: 16..235</c>, <c>UV: 16..240</c>).
        /// </summary>
        public static void BgraToNv12(byte[] bgra, int stride, int width, int height, byte[] nv12)
        {
            if ((width & 1) != 0 || (height & 1) != 0)
                throw new ArgumentException("NV12 requires even dimensions.");
            int yPlaneSize = width * height;
            int requiredNv12 = yPlaneSize + (yPlaneSize / 2);
            if (nv12.Length < requiredNv12)
                throw new ArgumentException("NV12 output buffer is too small.", nameof(nv12));
            if (stride < width * 4 || bgra.Length < (height - 1) * stride + width * 4)
                throw new ArgumentException("BGRA input buffer is too small.", nameof(bgra));

            for (int y = 0; y < height; y += 2)
            {
                int row0 = y * stride;
                int row1 = (y + 1) * stride;
                int yOut0 = y * width;
                int yOut1 = (y + 1) * width;
                int uvOut = yPlaneSize + (y / 2) * width;

                for (int x = 0; x < width; x += 2)
                {
                    int i00 = row0 + x * 4;
                    int i01 = i00 + 4;
                    int i10 = row1 + x * 4;
                    int i11 = i10 + 4;

                    int b00 = bgra[i00], g00 = bgra[i00 + 1], r00 = bgra[i00 + 2];
                    int b01 = bgra[i01], g01 = bgra[i01 + 1], r01 = bgra[i01 + 2];
                    int b10 = bgra[i10], g10 = bgra[i10 + 1], r10 = bgra[i10 + 2];
                    int b11 = bgra[i11], g11 = bgra[i11 + 1], r11 = bgra[i11 + 2];

                    nv12[yOut0 + x] = ClampByte(((66 * r00 + 129 * g00 + 25 * b00 + 128) >> 8) + 16, 16, 235);
                    nv12[yOut0 + x + 1] = ClampByte(((66 * r01 + 129 * g01 + 25 * b01 + 128) >> 8) + 16, 16, 235);
                    nv12[yOut1 + x] = ClampByte(((66 * r10 + 129 * g10 + 25 * b10 + 128) >> 8) + 16, 16, 235);
                    nv12[yOut1 + x + 1] = ClampByte(((66 * r11 + 129 * g11 + 25 * b11 + 128) >> 8) + 16, 16, 235);

                    int rAvg = (r00 + r01 + r10 + r11 + 2) >> 2;
                    int gAvg = (g00 + g01 + g10 + g11 + 2) >> 2;
                    int bAvg = (b00 + b01 + b10 + b11 + 2) >> 2;

                    nv12[uvOut + x] = ClampByte(((-38 * rAvg - 74 * gAvg + 112 * bAvg + 128) >> 8) + 128, 16, 240);
                    nv12[uvOut + x + 1] = ClampByte(((112 * rAvg - 94 * gAvg - 18 * bAvg + 128) >> 8) + 128, 16, 240);
                }
            }
        }

        /// <summary>Bilinear BGRA scaler used by GIF size-limit reduction steps.</summary>
        public static byte[] ScaleBgra(byte[] src, int srcW, int srcH, int dstW, int dstH)
        {
            if (srcW == dstW && srcH == dstH)
            {
                var copy = new byte[src.Length];
                Buffer.BlockCopy(src, 0, copy, 0, src.Length);
                return copy;
            }
            var dst = new byte[dstW * dstH * 4];
            double xRatio = srcW / (double)dstW;
            double yRatio = srcH / (double)dstH;
            int srcStride = srcW * 4;
            int dstStride = dstW * 4;

            for (int y = 0; y < dstH; y++)
            {
                double sy = (y + 0.5) * yRatio - 0.5;
                if (sy < 0) sy = 0;
                int y0 = (int)sy;
                int y1 = Math.Min(srcH - 1, y0 + 1);
                double fy = sy - y0;
                int y0Off = y0 * srcStride;
                int y1Off = y1 * srcStride;
                int dRow = y * dstStride;

                for (int x = 0; x < dstW; x++)
                {
                    double sx = (x + 0.5) * xRatio - 0.5;
                    if (sx < 0) sx = 0;
                    int x0 = (int)sx;
                    int x1 = Math.Min(srcW - 1, x0 + 1);
                    double fx = sx - x0;

                    int p00 = y0Off + x0 * 4;
                    int p01 = y0Off + x1 * 4;
                    int p10 = y1Off + x0 * 4;
                    int p11 = y1Off + x1 * 4;

                    double w00 = (1.0 - fx) * (1.0 - fy);
                    double w01 = fx * (1.0 - fy);
                    double w10 = (1.0 - fx) * fy;
                    double w11 = fx * fy;

                    int dOff = dRow + x * 4;
                    dst[dOff] = (byte)Math.Round(src[p00] * w00 + src[p01] * w01 + src[p10] * w10 + src[p11] * w11);
                    dst[dOff + 1] = (byte)Math.Round(src[p00 + 1] * w00 + src[p01 + 1] * w01 + src[p10 + 1] * w10 + src[p11 + 1] * w11);
                    dst[dOff + 2] = (byte)Math.Round(src[p00 + 2] * w00 + src[p01 + 2] * w01 + src[p10 + 2] * w10 + src[p11 + 2] * w11);
                    dst[dOff + 3] = 255;
                }
            }
            return dst;
        }

        private static byte ClampByte(int value, int min, int max)
            => (byte)(value < min ? min : (value > max ? max : value));
    }
}
