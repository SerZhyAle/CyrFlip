using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Linq;

namespace CyrFlip
{
    /// <summary>
    /// The toolbar's tools, in toolbar order. The eraser is a tool, not a shape kind:
    /// it removes objects instead of drawing them.
    /// </summary>
    internal enum AnnotationTool
    {
        Ellipse,
        FilledEllipse,
        Rectangle,
        FilledRectangle,
        Line,
        Arrow,
        Freehand,
        Highlighter,
        Redact,
        Text,
        StepBadge,
        Eraser,
    }

    /// <summary>The drawable kinds of <see cref="AnnotationShape"/>.</summary>
    internal enum AnnotationKind
    {
        Ellipse = 0,
        FilledEllipse = 1,
        Rectangle = 2,
        FilledRectangle = 3,
        Line = 4,
        Arrow = 5,
        Freehand = 6,
        Highlighter = 7,
        RedactPixelate = 8,
        RedactBlur = 9,
        Text = 10,
        StepBadge = 11,
    }

    /// <summary>Stroke thickness presets offered on the annotation toolbar.</summary>
    internal enum AnnotationStrokePreset
    {
        Thin,
        Medium,
        Thick,
    }

    /// <summary>
    /// One drawn object of the draw-on-capture editor: a kind, geometry in virtual-screen physical
    /// pixels, the palette ink (or redaction parameters), and the commit order. Shapes are objects,
    /// not pixels - the windows paint frame + shapes every paint, and OK composes the list onto a
    /// copy of the frozen frame (<see cref="AnnotationComposer"/>), so nothing drawn ever exists in
    /// the frame and the eraser cannot touch it.
    ///
    /// <para>Pure and window-free: normalization happens at draw time (a drag in any direction yields
    /// the same shape - the <see cref="ScreenCapture.Normalize"/> precedent), so the whole model is
    /// testable without a desktop.</para>
    /// </summary>
    internal sealed class AnnotationShape
    {
        public AnnotationShape(AnnotationKind kind, Point p1, Point p2, Color ink, int index)
            : this(kind, p1, p2, ink, index, strokeWidth: 0)
        {
        }

        public AnnotationShape(AnnotationKind kind, Point p1, Point p2, Color ink, int index, int strokeWidth)
        {
            Kind = kind;
            P1 = p1;
            P2 = p2;
            Ink = ink;
            Index = index;
            StrokeWidth = Math.Max(0, strokeWidth);
        }

        private AnnotationShape(
            AnnotationKind kind,
            Point p1,
            Point p2,
            Color ink,
            int index,
            int strokeWidth,
            IReadOnlyList<Point>? points,
            string? text,
            int stepNumber,
            int redactionBlockSize)
            : this(kind, p1, p2, ink, index, strokeWidth)
        {
            Points = points;
            Text = text;
            StepNumber = stepNumber;
            RedactionBlockSize = redactionBlockSize;
        }

        /// <summary>Alpha of a filled kind's fill, under its opaque outline - the picture below stays readable.</summary>
        public const int FillAlpha = 128;

        /// <summary>The fill colour of a filled kind (and of its preview on the toolbar button): the ink at <see cref="FillAlpha"/>.</summary>
        public static Color FillColor(Color ink) => Color.FromArgb(FillAlpha, ink);

        public AnnotationKind Kind { get; }
        /// <summary>The drag's start corner, virtual-screen physical pixels.</summary>
        public Point P1 { get; }
        /// <summary>The drag's end corner (for an arrow, the head end).</summary>
        public Point P2 { get; }
        public Color Ink { get; }
        /// <summary>The commit order: monotonic, the draw order; later ink wins where shapes overlap.</summary>
        public int Index { get; }
        /// <summary>Optional per-shape stroke width (0 uses the caller's fallback stroke width).</summary>
        public int StrokeWidth { get; }
        /// <summary>Polyline vertices for <see cref="AnnotationKind.Freehand"/> and <see cref="AnnotationKind.Highlighter"/>.</summary>
        public IReadOnlyList<Point>? Points { get; }
        /// <summary>Caption for <see cref="AnnotationKind.Text"/>.</summary>
        public string? Text { get; }
        /// <summary>1-based step number for <see cref="AnnotationKind.StepBadge"/>.</summary>
        public int StepNumber { get; }
        /// <summary>Mosaic block / blur sizing seed for redaction shapes.</summary>
        public int RedactionBlockSize { get; }

        public bool IsRedaction => Kind == AnnotationKind.RedactPixelate || Kind == AnnotationKind.RedactBlur;

        public RedactionMode RedactionMode => Kind == AnnotationKind.RedactBlur
            ? RedactionMode.Blur
            : RedactionMode.Pixelate;

        public static double PresetBaseWidth(AnnotationStrokePreset preset) => preset switch
        {
            AnnotationStrokePreset.Thin => 2.0,
            AnnotationStrokePreset.Medium => 3.0,
            AnnotationStrokePreset.Thick => 6.0,
            _ => 3.0,
        };

        public static int EffectiveStrokeWidth(int ownStrokeWidth, int fallbackStrokeWidth)
            => ownStrokeWidth > 0 ? ownStrokeWidth : Math.Max(1, fallbackStrokeWidth);

        public static int HighlighterWidthFor(int strokeWidth)
            => Math.Max(6, Math.Max(1, strokeWidth) * 4);

        public static float TextFontSizeFor(int strokeWidth)
            => Math.Max(10f, 10f + Math.Max(1, strokeWidth) * 2f);

        public static int StepBadgeDiameterFor(int strokeWidth)
            => Math.Max(20, 16 + Math.Max(1, strokeWidth) * 4);

        /// <summary>
        /// Endpoints within the selection overlay's click size (2x2 px and below): a click, not a drag -
        /// refused at commit, mirroring the overlay.
        /// </summary>
        public static bool IsDegenerate(Point p1, Point p2)
            => Math.Abs(p1.X - p2.X) <= ScreenCapture.ClickSize && Math.Abs(p1.Y - p2.Y) <= ScreenCapture.ClickSize;

        public static bool IsDegeneratePolyline(IReadOnlyList<Point> points)
        {
            if (points == null || points.Count < 2) return true;
            int minX = points[0].X;
            int maxX = points[0].X;
            int minY = points[0].Y;
            int maxY = points[0].Y;
            for (int i = 1; i < points.Count; i++)
            {
                Point pt = points[i];
                if (pt.X < minX) minX = pt.X;
                if (pt.X > maxX) maxX = pt.X;
                if (pt.Y < minY) minY = pt.Y;
                if (pt.Y > maxY) maxY = pt.Y;
            }
            return maxX - minX <= ScreenCapture.ClickSize && maxY - minY <= ScreenCapture.ClickSize;
        }

        public static AnnotationShape CreateFreehand(AnnotationKind kind, IReadOnlyList<Point> points,
            Color ink, int strokeWidth, int index)
        {
            if (kind != AnnotationKind.Freehand && kind != AnnotationKind.Highlighter)
                throw new ArgumentOutOfRangeException(nameof(kind), kind, "not a freehand kind");
            if (points == null || points.Count < 2)
                throw new ArgumentException("A freehand stroke needs at least two points.", nameof(points));

            var copy = new Point[points.Count];
            int minX = points[0].X;
            int maxX = points[0].X;
            int minY = points[0].Y;
            int maxY = points[0].Y;
            for (int i = 0; i < points.Count; i++)
            {
                Point pt = points[i];
                copy[i] = pt;
                if (pt.X < minX) minX = pt.X;
                if (pt.X > maxX) maxX = pt.X;
                if (pt.Y < minY) minY = pt.Y;
                if (pt.Y > maxY) maxY = pt.Y;
            }
            return new AnnotationShape(kind, new Point(minX, minY), new Point(maxX, maxY),
                ink, index, strokeWidth, copy, text: null, stepNumber: 0, redactionBlockSize: 0);
        }

        public static AnnotationShape CreateRedaction(RedactionMode mode, Point p1, Point p2, int blockSize, int index)
        {
            AnnotationKind kind = mode == RedactionMode.Blur
                ? AnnotationKind.RedactBlur
                : AnnotationKind.RedactPixelate;
            return new AnnotationShape(kind, p1, p2, Color.Transparent, index,
                strokeWidth: 0, points: null, text: null, stepNumber: 0, redactionBlockSize: Math.Max(4, blockSize));
        }

        public static AnnotationShape CreateText(Point origin, string text, Color ink, int strokeWidth, int index)
        {
            if (string.IsNullOrWhiteSpace(text))
                throw new ArgumentException("Text callout cannot be empty.", nameof(text));
            int effective = Math.Max(1, strokeWidth);
            Size pill = MeasureTextPill(text, effective);
            return new AnnotationShape(AnnotationKind.Text, origin, new Point(origin.X + pill.Width, origin.Y + pill.Height),
                ink, index, effective, points: null, text: text, stepNumber: 0, redactionBlockSize: 0);
        }

        public static AnnotationShape CreateStepBadge(Point center, int stepNumber, Color ink, int strokeWidth, int index)
        {
            int effective = Math.Max(1, strokeWidth);
            int d = StepBadgeDiameterFor(effective);
            var topLeft = new Point(center.X - d / 2, center.Y - d / 2);
            return new AnnotationShape(AnnotationKind.StepBadge, topLeft, new Point(topLeft.X + d, topLeft.Y + d),
                ink, index, effective, points: null, text: null, stepNumber: Math.Max(1, stepNumber), redactionBlockSize: 0);
        }

        /// <summary>The rectangle the shape covers, whichever corner the drag started from.</summary>
        public Rectangle Bounds
        {
            get
            {
                Rectangle bounds = ScreenCapture.Normalize(P1, P2);
                if (bounds.Width == 0) bounds.Width = 1;   // a shape is never less than a pixel thick
                if (bounds.Height == 0) bounds.Height = 1;
                return bounds;
            }
        }

        /// <summary>
        /// The eraser's reach: the bounds inflated by <paramref name="inflate"/> (and polyline segment
        /// proximity for freehand/highlighter strokes), so thin lines and arrows are grabbable.
        /// </summary>
        public bool HitTest(Point p, int inflate)
        {
            int pad = Math.Max(0, inflate);
            if ((Kind == AnnotationKind.Freehand || Kind == AnnotationKind.Highlighter)
                && Points != null && Points.Count >= 2)
            {
                int width = EffectiveStrokeWidth(StrokeWidth, 3);
                double strokeHalf = (Kind == AnnotationKind.Highlighter ? HighlighterWidthFor(width) : width) / 2.0;
                double reach = pad + strokeHalf;
                int boxPad = (int)Math.Ceiling(reach);
                Rectangle coarse = Bounds;
                coarse.Inflate(boxPad, boxPad);
                if (!coarse.Contains(p)) return false;

                double reachSq = reach * reach;
                for (int i = 1; i < Points.Count; i++)
                {
                    if (DistanceSqToSegment(p, Points[i - 1], Points[i]) <= reachSq)
                        return true;
                }
                return false;
            }

            Rectangle bounds = Bounds;
            bounds.Inflate(pad, pad);
            return bounds.Contains(p);
        }

        /// <summary>
        /// Draw the shape onto <paramref name="g"/> in <see cref="Ink"/>. Outline kinds stroke opaque;
        /// filled kinds fill at alpha 128 under an opaque outline; highlighter strokes translucent;
        /// text callouts and step badges render crisp contrast pills/circles. Redaction shapes are
        /// applied at the pixel level by <see cref="AnnotationComposer"/> / <see cref="AnnotationEditor"/>.
        /// </summary>
        public void Draw(Graphics g, int strokeWidth)
        {
            if (IsRedaction) return;

            int width = EffectiveStrokeWidth(StrokeWidth, strokeWidth);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(Ink, width);
            pen.StartCap = LineCap.Flat;
            pen.EndCap = LineCap.Flat;

            switch (Kind)
            {
                case AnnotationKind.Ellipse:
                    g.DrawEllipse(pen, Bounds);
                    break;
                case AnnotationKind.FilledEllipse:
                    using (var ellipseFill = new SolidBrush(FillColor(Ink)))
                        g.FillEllipse(ellipseFill, Bounds);
                    g.DrawEllipse(pen, Bounds);
                    break;
                case AnnotationKind.Rectangle:
                    g.DrawRectangle(pen, Bounds);
                    break;
                case AnnotationKind.FilledRectangle:
                    using (var rectFill = new SolidBrush(FillColor(Ink)))
                        g.FillRectangle(rectFill, Bounds);
                    g.DrawRectangle(pen, Bounds);
                    break;
                case AnnotationKind.Line:
                    g.DrawLine(pen, P1, P2);
                    break;
                case AnnotationKind.Arrow:
                    g.DrawLine(pen, P1, P2);
                    DrawArrowHead(g, P1, P2, width);
                    break;
                case AnnotationKind.Freehand:
                    DrawPolyline(g, Ink, width);
                    break;
                case AnnotationKind.Highlighter:
                    DrawPolyline(g, AnnotationPalette.HighlighterColor(Ink), HighlighterWidthFor(width));
                    break;
                case AnnotationKind.Text:
                    DrawTextCallout(g, width);
                    break;
                case AnnotationKind.StepBadge:
                    DrawStepBadge(g);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(Kind), Kind, "not a drawable kind");
            }
        }

        private void DrawPolyline(Graphics g, Color strokeColor, int width)
        {
            if (Points == null || Points.Count < 2) return;
            var pts = Points as Point[] ?? Points.ToArray();
            using var path = new GraphicsPath();
            path.AddLines(pts);
            using var pen = new Pen(strokeColor, width)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round,
            };
            g.DrawPath(pen, path);
        }

        private void DrawTextCallout(Graphics g, int width)
        {
            if (string.IsNullOrEmpty(Text)) return;
            Rectangle rect = Bounds;
            float radius = Math.Min(8f, Math.Min(rect.Width, rect.Height) / 3f);
            Color fg = AnnotationPalette.ContrastInk(Ink);

            using (GraphicsPath pill = RoundedRect(rect, radius))
            using (var fill = new SolidBrush(Ink))
            using (var border = new Pen(fg, 1.5f))
            {
                g.FillPath(fill, pill);
                g.DrawPath(border, pill);
            }

            (int padX, int padY) = TextPadding(width);
            var textRect = new RectangleF(rect.X + padX, rect.Y + padY,
                Math.Max(1f, rect.Width - padX * 2f), Math.Max(1f, rect.Height - padY * 2f));
            TextRenderingHint prevHint = g.TextRenderingHint;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            try
            {
                using var font = new Font("Segoe UI", TextFontSizeFor(width), FontStyle.Bold, GraphicsUnit.Pixel);
                using var brush = new SolidBrush(fg);
                using var sf = CreateTextStringFormat();
                g.DrawString(Text, font, brush, textRect, sf);
            }
            finally
            {
                g.TextRenderingHint = prevHint;
            }
        }

        private void DrawStepBadge(Graphics g)
        {
            Rectangle rect = Bounds;
            Color fg = AnnotationPalette.ContrastInk(Ink);
            using (var fill = new SolidBrush(Ink))
            using (var border = new Pen(fg, 1.5f))
            {
                g.FillEllipse(fill, rect);
                g.DrawEllipse(border, rect);
            }

            string label = Math.Max(1, StepNumber).ToString(CultureInfo.InvariantCulture);
            float diameter = Math.Max(12f, Math.Min(rect.Width, rect.Height));
            float fontSize = diameter * (StepNumber >= 10 ? 0.44f : 0.54f);
            TextRenderingHint prevHint = g.TextRenderingHint;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            try
            {
                using var font = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel);
                using var brush = new SolidBrush(fg);
                using var sf = new StringFormat(StringFormat.GenericTypographic)
                {
                    Alignment = StringAlignment.Center,
                    LineAlignment = StringAlignment.Center,
                    FormatFlags = StringFormatFlags.NoWrap,
                };
                g.DrawString(label, font, brush, new RectangleF(rect.X, rect.Y, rect.Width, rect.Height), sf);
            }
            finally
            {
                g.TextRenderingHint = prevHint;
            }
        }

        private static (int padX, int padY) TextPadding(int strokeWidth)
        {
            int padX = Math.Max(6, strokeWidth * 2 + 2);
            int padY = Math.Max(3, strokeWidth + 1);
            return (padX, padY);
        }

        private static Size MeasureTextPill(string text, int strokeWidth)
        {
            (int padX, int padY) = TextPadding(strokeWidth);
            using var probe = new Bitmap(1, 1);
            using Graphics g = Graphics.FromImage(probe);
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var font = new Font("Segoe UI", TextFontSizeFor(strokeWidth), FontStyle.Bold, GraphicsUnit.Pixel);
            using var sf = CreateTextStringFormat();
            SizeF measured = g.MeasureString(text, font, new SizeF(4000f, 4000f), sf);
            int w = Math.Max(16, (int)Math.Ceiling(measured.Width) + padX * 2 + 2);
            int h = Math.Max(16, (int)Math.Ceiling(measured.Height) + padY * 2 + 2);
            return new Size(w, h);
        }

        private static StringFormat CreateTextStringFormat()
        {
            var sf = new StringFormat(StringFormat.GenericTypographic);
            sf.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoClip;
            return sf;
        }

        private static GraphicsPath RoundedRect(Rectangle bounds, float radius)
        {
            var path = new GraphicsPath();
            float d = Math.Max(1f, radius * 2f);
            if (d > bounds.Width) d = bounds.Width;
            if (d > bounds.Height) d = bounds.Height;
            var arc = new RectangleF(bounds.X, bounds.Y, d, d);
            path.AddArc(arc, 180f, 90f);
            arc.X = bounds.Right - d;
            path.AddArc(arc, 270f, 90f);
            arc.Y = bounds.Bottom - d;
            path.AddArc(arc, 0f, 90f);
            arc.X = bounds.X;
            path.AddArc(arc, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        private static double DistanceSqToSegment(Point p, Point a, Point b)
        {
            double dx = b.X - a.X;
            double dy = b.Y - a.Y;
            double lenSq = dx * dx + dy * dy;
            if (lenSq <= 0.0)
            {
                double ox = p.X - a.X;
                double oy = p.Y - a.Y;
                return ox * ox + oy * oy;
            }
            double t = ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq;
            if (t < 0.0) t = 0.0;
            else if (t > 1.0) t = 1.0;
            double projX = a.X + t * dx;
            double projY = a.Y + t * dy;
            double rx = p.X - projX;
            double ry = p.Y - projY;
            return rx * rx + ry * ry;
        }

        /// <summary>
        /// A filled head at the drag's end point, ~4 stroke widths long - the arrow points where the
        /// drag ended, whatever its direction.
        /// </summary>
        private void DrawArrowHead(Graphics g, Point from, Point to, int strokeWidth)
        {
            double angle = Math.Atan2(to.Y - from.Y, to.X - from.X);
            int head = Math.Max(4 * Math.Max(1, strokeWidth), 8);
            double wing = Math.PI / 7;   // ~26 degrees each side: a visible head without a barbed look
            var p2 = new PointF(to.X, to.Y);
            var left = new PointF(
                (float)(to.X - head * Math.Cos(angle - wing)),
                (float)(to.Y - head * Math.Sin(angle - wing)));
            var right = new PointF(
                (float)(to.X - head * Math.Cos(angle + wing)),
                (float)(to.Y - head * Math.Sin(angle + wing)));
            using var brush = new SolidBrush(Ink);
            g.FillPolygon(brush, new[] { p2, left, right });
        }
    }

    /// <summary>
    /// One undoable/redoable action of the editor: a committed shape, or the shapes one eraser drag
    /// (or one "clear") removed. The shape list itself stays unaware of it.
    /// </summary>
    internal abstract class AnnotationOp
    {
        private AnnotationOp() { }

        /// <summary>A shape that was committed; undo removes it, redo puts it back.</summary>
        internal sealed class DrawOp : AnnotationOp
        {
            public DrawOp(AnnotationShape shape) { Shape = shape; }
            public AnnotationShape Shape { get; }
        }

        /// <summary>Shapes removed together, topmost first as encountered; undo puts them back, redo removes them.</summary>
        internal sealed class EraseOps : AnnotationOp
        {
            public EraseOps(IReadOnlyList<AnnotationShape> removed) { Removed = removed; }
            public IReadOnlyList<AnnotationShape> Removed { get; }
        }
    }

    /// <summary>
    /// Pure undo/redo state machine for <see cref="AnnotationShape"/> objects and step badge numbering.
    /// </summary>
    internal sealed class AnnotationHistory
    {
        private readonly List<AnnotationShape> _shapes = new List<AnnotationShape>();
        private readonly List<AnnotationOp> _undo = new List<AnnotationOp>();
        private readonly List<AnnotationOp> _redo = new List<AnnotationOp>();

        public IReadOnlyList<AnnotationShape> Shapes => _shapes;
        public bool CanUndo => _undo.Count > 0;
        public bool CanRedo => _redo.Count > 0;

        /// <summary>1 higher than the highest <see cref="AnnotationKind.StepBadge"/> currently on the canvas.</summary>
        public int NextStepNumber
        {
            get
            {
                int max = 0;
                foreach (AnnotationShape shape in _shapes)
                {
                    if (shape.Kind == AnnotationKind.StepBadge && shape.StepNumber > max)
                        max = shape.StepNumber;
                }
                return max + 1;
            }
        }

        public void Commit(AnnotationShape shape)
        {
            _shapes.Add(shape);
            _undo.Add(new AnnotationOp.DrawOp(shape));
            _redo.Clear();
        }

        public void RemoveDuringErase(AnnotationShape shape)
            => _shapes.Remove(shape);

        public void CommitErase(IReadOnlyList<AnnotationShape> removed)
        {
            if (removed == null || removed.Count == 0) return;
            _undo.Add(new AnnotationOp.EraseOps(removed));
            _redo.Clear();
        }

        public bool Clear()
        {
            if (_shapes.Count == 0) return false;
            _undo.Add(new AnnotationOp.EraseOps(_shapes.ToList()));
            _shapes.Clear();
            _redo.Clear();
            return true;
        }

        public bool Undo()
        {
            if (_undo.Count == 0) return false;
            AnnotationOp op = _undo[_undo.Count - 1];
            _undo.RemoveAt(_undo.Count - 1);
            switch (op)
            {
                case AnnotationOp.DrawOp draw:
                    _shapes.Remove(draw.Shape);
                    break;
                case AnnotationOp.EraseOps erase:
                    _shapes.AddRange(erase.Removed);
                    _shapes.Sort((a, b) => a.Index.CompareTo(b.Index));
                    break;
            }
            _redo.Add(op);
            return true;
        }

        public bool Redo()
        {
            if (_redo.Count == 0) return false;
            AnnotationOp op = _redo[_redo.Count - 1];
            _redo.RemoveAt(_redo.Count - 1);
            switch (op)
            {
                case AnnotationOp.DrawOp draw:
                    _shapes.Add(draw.Shape);
                    _shapes.Sort((a, b) => a.Index.CompareTo(b.Index));
                    break;
                case AnnotationOp.EraseOps erase:
                    foreach (AnnotationShape shape in erase.Removed)
                        _shapes.Remove(shape);
                    break;
            }
            _undo.Add(op);
            return true;
        }
    }
}
