using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Web.Script.Serialization;

namespace CyrFlip
{
    /// <summary>Where a numbered callout badge sits relative to a box marker.</summary>
    internal enum CalloutAnchor
    {
        TopLeft,
        TopRight,
        Center,
        BottomLeft,
        BottomRight,
    }

    /// <summary>Why a JSON marker list for <c>picture annotate</c> was refused.</summary>
    internal enum CalloutParseProblem
    {
        None,
        InvalidJson,
        Empty,
        TooMany,
        BadMarker,
        BadNumber,
        BadPosition,
        BadColor,
        BadRadius,
        BadAnchor,
    }

    /// <summary>One parsed callout marker before scaling onto the output picture.</summary>
    internal sealed class CalloutMarkerSpec
    {
        public CalloutMarkerSpec(int number, bool hasBox, double x, double y, double width, double height,
            CalloutAnchor anchor, Color? fill, int? radius)
        {
            Number = number;
            HasBox = hasBox;
            X = x;
            Y = y;
            Width = width;
            Height = height;
            Anchor = anchor;
            Fill = fill;
            Radius = radius;
        }

        public int Number { get; }
        public bool HasBox { get; }
        public double X { get; }
        public double Y { get; }
        public double Width { get; }
        public double Height { get; }
        public CalloutAnchor Anchor { get; }
        public Color? Fill { get; }
        public int? Radius { get; }
    }

    /// <summary>One callout badge after scaling, clamping and overlap nudging, in output picture pixels.</summary>
    internal sealed class PlacedCalloutMarker
    {
        public PlacedCalloutMarker(int number, int x, int y, int radius, Color fill)
        {
            Number = number;
            X = x;
            Y = y;
            Radius = radius;
            Fill = fill;
        }

        public int Number { get; }
        public int X { get; }
        public int Y { get; }
        public int Radius { get; }
        public Color Fill { get; }
    }

    /// <summary>
    /// Pure marker parser, placement math and GDI+ badge renderer for <c>picture annotate</c> (ticket CYRFLP-0238).
    /// No screen, no window and no file I/O: works on <see cref="PixelImage"/> and delegates palette colours to
    /// <see cref="AnnotationPalette"/> so all colour literals stay inside the palette files.
    /// </summary>
    internal static class PictureAnnotator
    {
        internal const int MaxMarkers = 128;
        internal const int MinNumber = 1;
        internal const int MaxNumber = 999;
        internal const int MinRadius = 6;
        internal const int MaxRadius = 200;
        internal const long MaxMarkersFileBytes = 1024L * 1024;

        /// <summary>
        /// Parse a JSON array of callout markers. Each object requires <c>number</c> (1..999) and either a point
        /// (<c>x</c>, <c>y</c>) or a box (<c>box: {x,y,width,height}</c>, <c>box: [x,y,width,height]</c>, or flat
        /// <c>x</c>, <c>y</c>, <c>width</c>, <c>height</c>), plus optional <c>color</c>/<c>colour</c>, <c>radius</c>
        /// and (for boxes) <c>anchor</c>. Property names are matched case-insensitively.
        /// </summary>
        public static bool TryParseMarkers(string json, out List<CalloutMarkerSpec> markers, out CalloutParseProblem problem)
        {
            markers = new List<CalloutMarkerSpec>();
            problem = CalloutParseProblem.None;
            if (string.IsNullOrWhiteSpace(json))
            {
                problem = CalloutParseProblem.InvalidJson;
                return false;
            }

            object? root;
            try
            {
                string trimmed = json.Length > 0 && json[0] == '\uFEFF' ? json.Substring(1) : json;
                root = new JavaScriptSerializer().DeserializeObject(trimmed);
            }
            catch (Exception)
            {
                problem = CalloutParseProblem.InvalidJson;
                return false;
            }

            if (!(root is object[] list))
            {
                problem = CalloutParseProblem.InvalidJson;
                return false;
            }
            if (list.Length == 0)
            {
                problem = CalloutParseProblem.Empty;
                return false;
            }
            if (list.Length > MaxMarkers)
            {
                problem = CalloutParseProblem.TooMany;
                return false;
            }

            foreach (object? item in list)
            {
                if (!(item is Dictionary<string, object> rawObj))
                {
                    problem = CalloutParseProblem.BadMarker;
                    return false;
                }
                if (!TryFoldKeys(rawObj, out Dictionary<string, object?> map))
                {
                    problem = CalloutParseProblem.BadMarker;
                    return false;
                }
                if (!TryParseMarker(map, out CalloutMarkerSpec? spec, out problem))
                    return false;
                markers.Add(spec!);
            }
            return true;
        }

        private static bool TryParseMarker(Dictionary<string, object?> map, out CalloutMarkerSpec? spec,
            out CalloutParseProblem problem)
        {
            spec = null;
            problem = CalloutParseProblem.None;

            if (!map.TryGetValue("number", out object? numObj) || !TryAsInt(numObj, out int number)
                || number < MinNumber || number > MaxNumber)
            {
                problem = CalloutParseProblem.BadNumber;
                return false;
            }

            bool hasBoxKey = map.ContainsKey("box");
            bool hasX = map.ContainsKey("x");
            bool hasY = map.ContainsKey("y");
            bool hasW = map.ContainsKey("width");
            bool hasH = map.ContainsKey("height");
            bool hasAnchor = map.ContainsKey("anchor");

            bool hasBox;
            double x, y, width = 0, height = 0;

            if (hasBoxKey)
            {
                if (hasX || hasY || hasW || hasH)
                {
                    problem = CalloutParseProblem.BadPosition;
                    return false;
                }
                if (!TryParseBox(map["box"], out x, out y, out width, out height))
                {
                    problem = CalloutParseProblem.BadPosition;
                    return false;
                }
                hasBox = true;
            }
            else if (hasW || hasH)
            {
                if (!hasX || !hasY || !hasW || !hasH
                    || !TryAsDouble(map["x"], out x) || !TryAsDouble(map["y"], out y)
                    || !TryAsDouble(map["width"], out width) || !TryAsDouble(map["height"], out height)
                    || width <= 0 || height <= 0)
                {
                    problem = CalloutParseProblem.BadPosition;
                    return false;
                }
                hasBox = true;
            }
            else if (hasX || hasY)
            {
                if (!hasX || !hasY || !TryAsDouble(map["x"], out x) || !TryAsDouble(map["y"], out y))
                {
                    problem = CalloutParseProblem.BadPosition;
                    return false;
                }
                hasBox = false;
            }
            else
            {
                problem = CalloutParseProblem.BadPosition;
                return false;
            }

            CalloutAnchor anchor = CalloutAnchor.TopLeft;
            if (hasAnchor)
            {
                if (!hasBox || !(map["anchor"] is string anchorText) || !TryParseAnchor(anchorText, out anchor))
                {
                    problem = CalloutParseProblem.BadAnchor;
                    return false;
                }
            }

            bool hasColor = map.ContainsKey("color");
            bool hasColour = map.ContainsKey("colour");
            if (hasColor && hasColour)
            {
                problem = CalloutParseProblem.BadColor;
                return false;
            }
            Color? fill = null;
            if (hasColor || hasColour)
            {
                object? colorObj = hasColor ? map["color"] : map["colour"];
                if (colorObj != null)
                {
                    if (!(colorObj is string colorText) || !AnnotationPalette.TryParseHexColor(colorText, out Color parsed))
                    {
                        problem = CalloutParseProblem.BadColor;
                        return false;
                    }
                    fill = parsed;
                }
            }

            int? radius = null;
            if (map.TryGetValue("radius", out object? radiusObj) && radiusObj != null)
            {
                if (!TryAsInt(radiusObj, out int r) || r < MinRadius || r > MaxRadius)
                {
                    problem = CalloutParseProblem.BadRadius;
                    return false;
                }
                radius = r;
            }

            spec = new CalloutMarkerSpec(number, hasBox, x, y, width, height, anchor, fill, radius);
            return true;
        }

        private static bool TryParseBox(object? raw, out double x, out double y, out double width, out double height)
        {
            x = y = width = height = 0;
            if (raw is object[] arr)
            {
                return arr.Length == 4
                    && TryAsDouble(arr[0], out x)
                    && TryAsDouble(arr[1], out y)
                    && TryAsDouble(arr[2], out width)
                    && TryAsDouble(arr[3], out height)
                    && width > 0 && height > 0;
            }
            if (raw is Dictionary<string, object> rawDict && TryFoldKeys(rawDict, out Dictionary<string, object?> dict))
            {
                return dict.TryGetValue("x", out object? ox) && TryAsDouble(ox, out x)
                    && dict.TryGetValue("y", out object? oy) && TryAsDouble(oy, out y)
                    && dict.TryGetValue("width", out object? ow) && TryAsDouble(ow, out width)
                    && dict.TryGetValue("height", out object? oh) && TryAsDouble(oh, out height)
                    && width > 0 && height > 0;
            }
            return false;
        }

        private static bool TryParseAnchor(string text, out CalloutAnchor anchor)
        {
            switch (text.Trim().ToLowerInvariant())
            {
                case "top-left": anchor = CalloutAnchor.TopLeft; return true;
                case "top-right": anchor = CalloutAnchor.TopRight; return true;
                case "center": anchor = CalloutAnchor.Center; return true;
                case "bottom-left": anchor = CalloutAnchor.BottomLeft; return true;
                case "bottom-right": anchor = CalloutAnchor.BottomRight; return true;
                default: anchor = CalloutAnchor.TopLeft; return false;
            }
        }

        private static bool TryFoldKeys(Dictionary<string, object> source, out Dictionary<string, object?> folded)
        {
            folded = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, object> kv in source)
            {
                if (folded.ContainsKey(kv.Key)) return false;
                folded[kv.Key] = kv.Value;
            }
            return true;
        }

        private static bool TryAsInt(object? value, out int result)
        {
            result = 0;
            if (value is int i) { result = i; return true; }
            if (value is long l && l >= int.MinValue && l <= int.MaxValue) { result = (int)l; return true; }
            if (value is decimal dec && dec == Math.Truncate(dec) && dec >= int.MinValue && dec <= int.MaxValue)
            {
                result = (int)dec;
                return true;
            }
            if (value is double d && !double.IsNaN(d) && !double.IsInfinity(d)
                && d == Math.Truncate(d) && d >= int.MinValue && d <= int.MaxValue)
            {
                result = (int)d;
                return true;
            }
            return false;
        }

        private static bool TryAsDouble(object? value, out double result)
        {
            result = 0;
            if (value is int i) { result = i; return true; }
            if (value is long l) { result = l; return true; }
            if (value is decimal dec) { result = (double)dec; return true; }
            if (value is double d && !double.IsNaN(d) && !double.IsInfinity(d)) { result = d; return true; }
            return false;
        }

        /// <summary>Whether every marker lies inside the source picture's pixel bounds.</summary>
        public static bool FitsInPicture(IReadOnlyList<CalloutMarkerSpec> markers, int width, int height)
        {
            foreach (CalloutMarkerSpec m in markers)
            {
                if (m.X < 0 || m.Y < 0 || m.X > width || m.Y > height)
                    return false;
                if (m.HasBox)
                {
                    if (m.Width <= 0 || m.Height <= 0 || m.X + m.Width > width || m.Y + m.Height > height)
                        return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Automatic badge radius in output pixels: sized against <paramref name="publishWidth"/> when the caller will
        /// scale down later, otherwise proportional to the output width so markers stay crisp and readable across
        /// desktop and mobile screenshots.
        /// </summary>
        public static int DefaultRadius(int outputWidth, int outputHeight, int? publishWidth)
        {
            int raw;
            if (publishWidth.HasValue)
            {
                double scale = Math.Max(1.0, (double)outputWidth / Math.Max(1, publishWidth.Value));
                raw = Clamp((int)Math.Round(13.0 * scale), 12, 96);
            }
            else
            {
                raw = Clamp((int)Math.Round(outputWidth / 44.0), 12, 48);
            }
            int minSide = Math.Min(outputWidth, outputHeight);
            if (minSide < raw * 3)
                raw = Math.Max(MinRadius, Math.Min(raw, minSide / 3));
            return Clamp(raw, MinRadius, MaxRadius);
        }

        internal static float RingWidth(int radius) => Math.Max(2f, radius / 6f);

        /// <summary>Scale marker positions into output pixels, clamp inside canvas edges and nudge colliding badges apart.</summary>
        public static List<PlacedCalloutMarker> PlaceMarkers(IReadOnlyList<CalloutMarkerSpec> specs,
            int sourceWidth, int sourceHeight, int outputWidth, int outputHeight, int defaultRadius, Color defaultFill)
        {
            double sx = (double)outputWidth / Math.Max(1, sourceWidth);
            double sy = (double)outputHeight / Math.Max(1, sourceHeight);
            var placed = new List<PlacedCalloutMarker>(specs.Count);

            foreach (CalloutMarkerSpec spec in specs)
            {
                int radius = Clamp(spec.Radius ?? defaultRadius, MinRadius, MaxRadius);
                Color fill = spec.Fill ?? defaultFill;
                int pad = radius + (int)Math.Ceiling(RingWidth(radius) / 2.0) + 1;

                double cx, cy;
                if (spec.HasBox)
                {
                    double bx = spec.X * sx;
                    double by = spec.Y * sy;
                    double bw = spec.Width * sx;
                    double bh = spec.Height * sy;
                    double insetX = Math.Min(radius / 3.0, bw / 4.0);
                    double insetY = Math.Min(radius / 3.0, bh / 4.0);
                    switch (spec.Anchor)
                    {
                        case CalloutAnchor.TopRight:
                            cx = bx + bw - insetX;
                            cy = by + insetY;
                            break;
                        case CalloutAnchor.Center:
                            cx = bx + bw / 2.0;
                            cy = by + bh / 2.0;
                            break;
                        case CalloutAnchor.BottomLeft:
                            cx = bx + insetX;
                            cy = by + bh - insetY;
                            break;
                        case CalloutAnchor.BottomRight:
                            cx = bx + bw - insetX;
                            cy = by + bh - insetY;
                            break;
                        default:
                            cx = bx + insetX;
                            cy = by + insetY;
                            break;
                    }
                }
                else
                {
                    cx = spec.X * sx;
                    cy = spec.Y * sy;
                }

                int minX = pad;
                int maxX = outputWidth - 1 - pad;
                int minY = pad;
                int maxY = outputHeight - 1 - pad;
                int x = ClampCenter((int)Math.Round(cx), minX, maxX, outputWidth);
                int y = ClampCenter((int)Math.Round(cy), minY, maxY, outputHeight);

                int step = radius * 2 + 4;
                for (int attempt = 0; attempt < 16 && Collides(placed, x, y, radius); attempt++)
                {
                    x += step;
                    if (minX <= maxX && x > maxX)
                    {
                        x = minX;
                        y += step;
                        if (minY <= maxY && y > maxY) y = minY;
                    }
                    x = ClampCenter(x, minX, maxX, outputWidth);
                    y = ClampCenter(y, minY, maxY, outputHeight);
                }

                placed.Add(new PlacedCalloutMarker(spec.Number, x, y, radius, fill));
            }
            return placed;
        }

        private static bool Collides(List<PlacedCalloutMarker> placed, int x, int y, int radius)
        {
            foreach (PlacedCalloutMarker other in placed)
            {
                long dx = x - other.X;
                long dy = y - other.Y;
                long minDist = radius + other.Radius + 2;
                if (dx * dx + dy * dy < minDist * minDist)
                    return true;
            }
            return false;
        }

        private static int ClampCenter(int value, int min, int max, int span)
            => min <= max ? Clamp(value, min, max) : Math.Max(0, span / 2);

        private static int Clamp(int value, int min, int max)
            => value < min ? min : (value > max ? max : value);

        /// <summary>
        /// Shrink <paramref name="source"/> to <paramref name="targetWidth"/> when requested and wider, then draw every
        /// numbered circular callout badge crisply at the output resolution.
        /// </summary>
        public static PixelImage Annotate(PixelImage source, IReadOnlyList<CalloutMarkerSpec> specs,
            int? targetWidth, int? publishWidth, int? defaultRadiusOverride, Color defaultFill,
            out IReadOnlyList<PlacedCalloutMarker> placed, out bool resized)
        {
            PixelImage canvas = targetWidth.HasValue ? PictureOps.Shrink(source, targetWidth.Value) : source;
            resized = !ReferenceEquals(canvas, source);
            int defaultRadius = defaultRadiusOverride ?? DefaultRadius(canvas.Width, canvas.Height, publishWidth);
            List<PlacedCalloutMarker> resolved = PlaceMarkers(specs, source.Width, source.Height,
                canvas.Width, canvas.Height, defaultRadius, defaultFill);
            placed = resolved;

            using Bitmap bitmap = canvas.ToBitmap();
            using (Graphics g = Graphics.FromImage(bitmap))
            using (var format = new StringFormat(StringFormat.GenericTypographic)
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                FormatFlags = StringFormatFlags.NoWrap,
            })
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;

                foreach (PlacedCalloutMarker m in resolved)
                {
                    float r = m.Radius;
                    var circle = new RectangleF(m.X - r, m.Y - r, r * 2f, r * 2f);
                    Color fg = AnnotationPalette.ContrastInk(m.Fill);
                    Color ring = AnnotationPalette.CalloutRingColor(m.Fill);
                    float ringWidth = RingWidth(m.Radius);

                    using (var fillBrush = new SolidBrush(m.Fill))
                    using (var ringPen = new Pen(ring, ringWidth))
                    {
                        g.FillEllipse(fillBrush, circle);
                        g.DrawEllipse(ringPen, circle);
                    }

                    string label = m.Number.ToString(CultureInfo.InvariantCulture);
                    float fontScale = m.Number >= 100 ? 0.72f : (m.Number >= 10 ? 0.92f : 1.12f);
                    float fontSize = Math.Max(8f, r * fontScale);
                    using var font = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel);
                    using var textBrush = new SolidBrush(fg);
                    g.DrawString(label, font, textBrush, circle, format);
                }
            }
            return PixelImage.FromBitmap(bitmap);
        }
    }
}
