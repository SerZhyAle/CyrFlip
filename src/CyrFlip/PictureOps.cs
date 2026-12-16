using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;

namespace CyrFlip
{
    /// <summary>
    /// The pixels of one picture, 32-bit ARGB with straight alpha, row by row (ticket CYRFLP-0228). The picture verbs
    /// work on this, so their answers are pure functions a test can build pixel by pixel.
    /// </summary>
    internal sealed class PixelImage
    {
        public PixelImage(int width, int height, int[] argb)
        {
            if (width <= 0 || height <= 0 || argb.Length != (long)width * height)
                throw new ArgumentException("The pixel array does not fit the size.", nameof(argb));
            Width = width;
            Height = height;
            Argb = argb;
        }

        public int Width { get; }
        public int Height { get; }
        public int[] Argb { get; }
        public int At(int x, int y) => Argb[y * Width + x];

        /// <summary>A picture of one colour.</summary>
        public static PixelImage Filled(int width, int height, int argb)
        {
            var pixels = new int[width * height];
            if (argb != 0)
                for (int i = 0; i < pixels.Length; i++) pixels[i] = argb;
            return new PixelImage(width, height, pixels);
        }

        /// <summary>The bitmap's pixels as they are: GDI+ converts the pixel format and never resamples.</summary>
        public static PixelImage FromBitmap(Bitmap bitmap)
        {
            int width = bitmap.Width, height = bitmap.Height;
            BitmapData data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                var pixels = new int[width * height];
                for (int y = 0; y < height; y++)
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), pixels, y * width, width);
                return new PixelImage(width, height, pixels);
            }
            finally { bitmap.UnlockBits(data); }
        }

        public Bitmap ToBitmap()
        {
            var bitmap = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
            BitmapData data = bitmap.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < Height; y++)
                    Marshal.Copy(Argb, y * Width, IntPtr.Add(data.Scan0, y * data.Stride), Width);
            }
            finally { bitmap.UnlockBits(data); }
            return bitmap;
        }
    }

    /// <summary>What two pictures differ in.</summary>
    internal sealed class PictureDifference
    {
        public PictureDifference(long differentPixels, long comparedPixels, Rectangle box, bool sameSize)
        {
            DifferentPixels = differentPixels;
            ComparedPixels = comparedPixels;
            Box = box;
            SameSize = sameSize;
        }

        public long DifferentPixels { get; }
        /// <summary>The pixels of either picture - what <see cref="Percent"/> is a share of.</summary>
        public long ComparedPixels { get; }
        /// <summary>The smallest rectangle around every differing pixel; empty when none differs.</summary>
        public Rectangle Box { get; }
        public bool SameSize { get; }
        public bool Same => DifferentPixels == 0;

        /// <summary>Three decimals, and never 0 for a picture that differs in one pixel.</summary>
        public double Percent
            => DifferentPixels == 0 ? 0 : Math.Max(0.001, Math.Round(100.0 * DifferentPixels / ComparedPixels, 3));
    }

    /// <summary>What one picture is, as far as a script asks.</summary>
    internal sealed class PictureFacts
    {
        public PictureFacts(bool blank, int colour, bool black, double transparentPercent)
        {
            Blank = blank; Colour = colour; Black = black; TransparentPercent = transparentPercent;
        }

        /// <summary>Every pixel is the same colour (all fully transparent pixels count as one).</summary>
        public bool Blank { get; }
        /// <summary>The first pixel - the picture's colour when <see cref="Blank"/>.</summary>
        public int Colour { get; }
        /// <summary>Every pixel is opaque with each channel at most <see cref="PictureOps.BlackChannelMax"/>.</summary>
        public bool Black { get; }
        public double TransparentPercent { get; }
        public bool MostlyTransparent => TransparentPercent > 50;
    }

    /// <summary>One picture of a sheet and the text under it.</summary>
    internal sealed class SheetItem
    {
        public SheetItem(string caption, PixelImage picture)
        {
            Caption = caption; Picture = picture;
        }

        public string Caption { get; }
        public PixelImage Picture { get; }
    }

    /// <summary>
    /// The pixel work of the picture verbs (ticket CYRFLP-0228): compare, the difference picture, facts, shrink, crop,
    /// the sheet, and the text-cursor rule of the still-window wait. No window, no screen, no file.
    /// </summary>
    internal static class PictureOps
    {
        internal const int BlackChannelMax = 8;
        /// <summary>Alpha below this counts as transparent.</summary>
        internal const int TransparentAlpha = 16;
        internal const int MaxSheetSide = 16000;
        internal const long MaxSheetPixels = 64L * 1000 * 1000;

        private const int Red = unchecked((int)0xFFFF0000);
        private const int White = unchecked((int)0xFFFFFFFF);
        private const int Outline = unchecked((int)0xFFFF00FF);

        public static PictureDifference Compare(PixelImage a, PixelImage b, int tolerance)
        {
            int width = Math.Max(a.Width, b.Width), height = Math.Max(a.Height, b.Height);
            long different = 0;
            int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    bool inA = x < a.Width && y < a.Height;
                    bool inB = x < b.Width && y < b.Height;
                    // A pixel only one picture has differs; a corner neither has is no pixel at all.
                    bool differs = inA != inB || (inA && Differs(a.At(x, y), b.At(x, y), tolerance));
                    if (!differs) continue;
                    different++;
                    if (x < left) left = x;
                    if (x > right) right = x;
                    if (y < top) top = y;
                    if (y > bottom) bottom = y;
                }
            }

            long overlap = (long)Math.Min(a.Width, b.Width) * Math.Min(a.Height, b.Height);
            long compared = (long)a.Width * a.Height + (long)b.Width * b.Height - overlap;
            Rectangle box = different == 0 ? Rectangle.Empty : Rectangle.FromLTRB(left, top, right + 1, bottom + 1);
            return new PictureDifference(different, compared, box, a.Width == b.Width && a.Height == b.Height);
        }

        private static bool Differs(int p, int q, int tolerance)
        {
            if (p == q) return false;
            int alphaP = (p >> 24) & 0xFF, alphaQ = (q >> 24) & 0xFF;
            // Two fully transparent pixels look the same whatever colour they hide.
            if (alphaP == 0 && alphaQ == 0) return false;
            return Math.Abs(alphaP - alphaQ) > tolerance
                || Math.Abs(((p >> 16) & 0xFF) - ((q >> 16) & 0xFF)) > tolerance
                || Math.Abs(((p >> 8) & 0xFF) - ((q >> 8) & 0xFF)) > tolerance
                || Math.Abs((p & 0xFF) - (q & 0xFF)) > tolerance;
        }

        /// <summary>The first picture faded to grey, every differing pixel red, a box around them.</summary>
        public static PixelImage DifferencePicture(PixelImage a, PixelImage b, PictureDifference difference, int tolerance)
        {
            int width = Math.Max(a.Width, b.Width), height = Math.Max(a.Height, b.Height);
            var pixels = new int[width * height];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    bool inA = x < a.Width && y < a.Height;
                    bool inB = x < b.Width && y < b.Height;
                    int value = White;
                    if (inA != inB || (inA && Differs(a.At(x, y), b.At(x, y), tolerance))) value = Red;
                    else if (inA) value = Faded(a.At(x, y));
                    pixels[y * width + x] = value;
                }
            }

            var marked = new PixelImage(width, height, pixels);
            if (!difference.Same)
            {
                Rectangle box = Rectangle.Inflate(difference.Box, 3, 3);
                box.Intersect(new Rectangle(0, 0, width, height));
                Frame(marked, box, 2, Outline);
            }
            return marked;
        }

        private static int Faded(int argb)
        {
            int alpha = (argb >> 24) & 0xFF;
            if (alpha == 0) return White;
            int grey = (((argb >> 16) & 0xFF) * 30 + ((argb >> 8) & 0xFF) * 59 + (argb & 0xFF) * 11) / 100;
            int faded = 255 - (255 - grey) * 35 / 100;
            return unchecked((int)0xFF000000) | (faded << 16) | (faded << 8) | faded;
        }

        private static void Frame(PixelImage picture, Rectangle box, int thickness, int argb)
        {
            for (int y = box.Top; y < box.Bottom; y++)
                for (int x = box.Left; x < box.Right; x++)
                    if (x < box.Left + thickness || x >= box.Right - thickness || y < box.Top + thickness || y >= box.Bottom - thickness)
                        picture.Argb[y * picture.Width + x] = argb;
        }

        public static PictureFacts Facts(PixelImage picture)
        {
            int first = picture.Argb[0];
            bool firstClear = (first >> 24) == 0;
            bool blank = true, black = true;
            long transparent = 0;
            foreach (int value in picture.Argb)
            {
                int alpha = (value >> 24) & 0xFF;
                if (alpha < TransparentAlpha) transparent++;
                if (value != first && !(firstClear && alpha == 0)) blank = false;
                if (black && (alpha < 240 || ((value >> 16) & 0xFF) > BlackChannelMax
                        || ((value >> 8) & 0xFF) > BlackChannelMax || (value & 0xFF) > BlackChannelMax))
                    black = false;
            }
            return new PictureFacts(blank, first, black, Math.Round(100.0 * transparent / picture.Argb.Length, 3));
        }

        /// <summary><c>#RRGGBB</c>; the alpha is answered beside it.</summary>
        public static string Hex(int argb) => "#" + (argb & 0xFFFFFF).ToString("X6", System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>The picture at the asked width, or itself when it is not wider: a shrink never enlarges.</summary>
        public static PixelImage Shrink(PixelImage picture, int width)
        {
            if (width >= picture.Width) return picture;
            int height = Math.Max(1, (int)Math.Round((double)picture.Height * width / picture.Width));
            return Scale(picture, width, height);
        }

        public static PixelImage Scale(PixelImage picture, int width, int height)
        {
            using Bitmap source = picture.ToBitmap();
            using var target = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(target))
            using (var attributes = new ImageAttributes())
            {
                // The wrap mode keeps the resampling filter from reading past the edge and greying the border.
                attributes.SetWrapMode(WrapMode.TileFlipXY);
                g.CompositingMode = CompositingMode.SourceCopy;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(source, new Rectangle(0, 0, width, height), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
            }
            return PixelImage.FromBitmap(target);
        }

        /// <summary>The rectangle's pixels, exactly; the caller has checked that it lies inside.</summary>
        public static PixelImage Crop(PixelImage picture, Rectangle region)
        {
            var pixels = new int[region.Width * region.Height];
            for (int y = 0; y < region.Height; y++)
                Array.Copy(picture.Argb, (region.Y + y) * picture.Width + region.X, pixels, y * region.Width, region.Width);
            return new PixelImage(region.Width, region.Height, pixels);
        }

        /// <summary>Laid over white, for a reader that does not know alpha.</summary>
        public static PixelImage Flatten(PixelImage picture)
        {
            var pixels = new int[picture.Argb.Length];
            for (int i = 0; i < pixels.Length; i++)
            {
                int value = picture.Argb[i];
                int alpha = (value >> 24) & 0xFF;
                if (alpha == 255) { pixels[i] = value; continue; }
                int r = (((value >> 16) & 0xFF) * alpha + 255 * (255 - alpha)) / 255;
                int g = (((value >> 8) & 0xFF) * alpha + 255 * (255 - alpha)) / 255;
                int b = ((value & 0xFF) * alpha + 255 * (255 - alpha)) / 255;
                pixels[i] = unchecked((int)0xFF000000) | (r << 16) | (g << 8) | b;
            }
            return new PixelImage(picture.Width, picture.Height, pixels);
        }

        /// <summary>How many columns a sheet takes when nobody says: up to three side by side, else a near-square grid.</summary>
        public static int DefaultColumns(int count) => count <= 3 ? Math.Max(1, count) : (int)Math.Ceiling(Math.Sqrt(count));

        /// <summary>
        /// The pictures in a grid, left to right and top to bottom, each shrunk to the cell width when wider, its caption
        /// under it. Null when the sheet would pass <see cref="MaxSheetSide"/> or <see cref="MaxSheetPixels"/>.
        /// </summary>
        public static PixelImage? Sheet(IReadOnlyList<SheetItem> items, int columns, int cellWidth)
        {
            const int padding = 8;
            const int captionHeight = 24;
            columns = Math.Max(1, Math.Min(columns, items.Count));
            int rows = (items.Count + columns - 1) / columns;

            var rowHeights = new int[rows];
            for (int i = 0; i < items.Count; i++)
            {
                PixelImage p = items[i].Picture;
                int height = p.Width <= cellWidth ? p.Height : Math.Max(1, (int)Math.Round((double)p.Height * cellWidth / p.Width));
                rowHeights[i / columns] = Math.Max(rowHeights[i / columns], height);
            }

            long width = padding + (long)columns * (cellWidth + padding);
            long total = padding;
            foreach (int height in rowHeights) total += height + captionHeight + padding;
            if (width > MaxSheetSide || total > MaxSheetSide || width * total > MaxSheetPixels) return null;

            using var sheet = new Bitmap((int)width, (int)total, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(sheet))
            using (var font = new Font("Segoe UI", 14f, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var text = new SolidBrush(Color.Black))
            using (var edge = new Pen(Color.FromArgb(160, 160, 160)))
            using (var format = new StringFormat
                   {
                       Alignment = StringAlignment.Center,
                       LineAlignment = StringAlignment.Center,
                       Trimming = StringTrimming.EllipsisPath,
                       FormatFlags = StringFormatFlags.NoWrap,
                   })
            {
                g.Clear(Color.White);
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                int y = padding;
                for (int row = 0; row < rows; row++)
                {
                    for (int column = 0; column < columns; column++)
                    {
                        int index = row * columns + column;
                        if (index >= items.Count) break;
                        PixelImage p = Shrink(items[index].Picture, cellWidth);
                        int x = padding + column * (cellWidth + padding);
                        int left = x + (cellWidth - p.Width) / 2;
                        using (Bitmap bitmap = p.ToBitmap())
                            g.DrawImage(bitmap, new Rectangle(left, y, p.Width, p.Height), 0, 0, p.Width, p.Height, GraphicsUnit.Pixel);
                        g.DrawRectangle(edge, left - 1, y - 1, p.Width + 1, p.Height + 1);
                        g.DrawString(items[index].Caption, font, text,
                            new RectangleF(x, y + rowHeights[row] + 2, cellWidth, captionHeight - 2), format);
                    }
                    y += rowHeights[row] + captionHeight + padding;
                }
            }
            return PixelImage.FromBitmap(sheet);
        }

        /// <summary>
        /// The shortest tail of each path that tells the pictures apart: the file name, with as many folders in front as
        /// two files of one name need (the thirteen language folders of one help picture).
        /// </summary>
        public static IReadOnlyList<string> Captions(IReadOnlyList<string> paths)
        {
            var parts = new string[paths.Count][];
            var depth = new int[paths.Count];
            var captions = new string[paths.Count];
            for (int i = 0; i < paths.Count; i++)
            {
                parts[i] = paths[i].Replace('/', '\\').Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
                depth[i] = 1;
            }
            bool changed = true;
            while (changed)
            {
                changed = false;
                var seen = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < paths.Count; i++)
                {
                    int take = Math.Min(depth[i], parts[i].Length);
                    captions[i] = string.Join("/", parts[i], parts[i].Length - take, take);
                    if (!seen.TryGetValue(captions[i], out List<int>? same)) seen[captions[i]] = same = new List<int>();
                    same.Add(i);
                }
                foreach (List<int> same in seen.Values)
                {
                    if (same.Count < 2) continue;
                    foreach (int i in same)
                        if (depth[i] < parts[i].Length) { depth[i]++; changed = true; }
                }
            }
            return captions;
        }

        /// <summary>
        /// A change no larger than a text cursor: the blinking caret of a text field toggles every half second and must
        /// not keep <c>window wait --still-ms</c> from ever finding the window still.
        /// </summary>
        public static bool IsCaretSized(Rectangle box) => box.Width <= 6 && box.Height <= 64;

        /// <summary>Whether two frames of one window count as a change.</summary>
        public static bool Changed(PixelImage previous, PixelImage next)
        {
            if (previous.Width != next.Width || previous.Height != next.Height) return true;
            PictureDifference difference = Compare(previous, next, 0);
            return !difference.Same && !IsCaretSized(difference.Box);
        }
    }

    /// <summary>Why a named file did not become a picture.</summary>
    internal enum PictureLoadProblem
    {
        None,
        NotAPicture,
        TooLarge,
    }

    /// <summary>The files of the picture verbs: reading one without keeping it locked, and naming several.</summary>
    internal static class PictureFiles
    {
        internal const int MaxMegapixels = 64;
        private const long MaxPixels = MaxMegapixels * 1000L * 1000;
        private const long MaxBytes = 256L * 1024 * 1024;

        /// <summary>The picture in <paramref name="path"/>. A file that cannot be read throws; one that is no picture does not.</summary>
        public static PixelImage? Load(string path, out PictureLoadProblem problem)
        {
            problem = PictureLoadProblem.None;
            if (new FileInfo(path).Length > MaxBytes) { problem = PictureLoadProblem.TooLarge; return null; }
            byte[] bytes = File.ReadAllBytes(path);
            try
            {
                using var stream = new MemoryStream(bytes, writable: false);
                using Image image = Image.FromStream(stream, false, false);
                if ((long)image.Width * image.Height > MaxPixels) { problem = PictureLoadProblem.TooLarge; return null; }
                if (image is Bitmap bitmap) return PixelImage.FromBitmap(bitmap);
                problem = PictureLoadProblem.NotAPicture;
                return null;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is ExternalException || ex is OutOfMemoryException)
            {
                // GDI+ reports a damaged or foreign file with any of these.
                problem = PictureLoadProblem.NotAPicture;
                return null;
            }
        }

        /// <summary>The full path of a caller's argument, relative ones from the caller's folder; false for one Windows cannot read.</summary>
        public static bool TryFull(string argument, string workingDir, out string full)
        {
            full = "";
            if (string.IsNullOrWhiteSpace(argument)) return false;
            try
            {
                string combined = Path.IsPathRooted(argument) || string.IsNullOrEmpty(workingDir)
                    ? argument
                    : Path.Combine(workingDir, argument);
                full = Path.GetFullPath(combined);
                return true;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException
                                       || ex is System.Security.SecurityException)
            {
                return false;
            }
        }

        /// <summary>
        /// The files a pattern names - <c>*</c> and <c>?</c> in any part of the path, so one pattern can walk the language
        /// folders - in name order. At most <paramref name="limit"/> + 1 are returned, enough to say there are too many.
        /// </summary>
        public static List<string>? Expand(string pattern, string workingDir, int limit)
        {
            string norm = pattern.Replace('/', '\\');
            int first = norm.IndexOfAny(new[] { '*', '?' });
            int cut = norm.LastIndexOf('\\', first);
            string head = cut >= 0 ? norm.Substring(0, cut + 1) : "";
            string baseDir;
            if (head.Length == 0) baseDir = workingDir;
            else if (!TryFull(head, workingDir, out baseDir)) return null;

            var found = new List<string> { baseDir };
            string[] segments = norm.Substring(cut + 1).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            try
            {
                for (int i = 0; i < segments.Length; i++)
                {
                    string segment = segments[i];
                    bool last = i == segments.Length - 1;
                    var next = new List<string>();
                    foreach (string folder in found)
                    {
                        if (segment.IndexOfAny(new[] { '*', '?' }) < 0)
                        {
                            string path = Path.Combine(folder, segment);
                            if (last ? File.Exists(path) : Directory.Exists(path)) next.Add(path);
                        }
                        else if (Directory.Exists(folder))
                        {
                            next.AddRange(last ? Directory.GetFiles(folder, segment) : Directory.GetDirectories(folder, segment));
                        }
                        // Folders are walked wider than the answer may be: most of them hold no match.
                        if (next.Count > (last ? limit : limit * 16)) break;
                    }
                    next.Sort(StringComparer.OrdinalIgnoreCase);
                    found = next;
                }
            }
            catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is UnauthorizedAccessException)
            {
                return null;
            }
            return found;
        }
    }
}
