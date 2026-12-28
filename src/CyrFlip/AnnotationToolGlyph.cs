using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace CyrFlip
{
    /// <summary>
    /// The picture on a tool, stroke-width, and history button of the annotation toolbar: a small
    /// vector preview drawn in the caller's ink (the button's text colour, so the picture follows
    /// the theme and high contrast).
    ///
    /// <para>Pure drawing with no control behind it: the toolbar paints it, and a test paints it onto
    /// a bitmap and reads the pixels. Every stroke stays inside <c>box</c>.</para>
    /// </summary>
    internal static class AnnotationToolGlyph
    {
        /// <summary>The preview's outline width, device pixels.</summary>
        public const float StrokeWidth = 1.6f;

        public static void Draw(Graphics g, AnnotationTool tool, Rectangle box, Color ink)
            => Draw(g, tool, box, ink, RedactionMode.Pixelate);

        public static void Draw(Graphics g, AnnotationTool tool, Rectangle box, Color ink, RedactionMode redactionMode)
        {
            SmoothingMode smoothing = g.SmoothingMode;
            PixelOffsetMode offset = g.PixelOffsetMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            // Half: an integer coordinate is a pixel's corner, so the box is exactly the pixels it names
            // (the default puts it on the pixel's centre and the right and bottom edges spill one pixel).
            g.PixelOffsetMode = PixelOffsetMode.Half;
            try
            {
                float half = StrokeWidth / 2f;
                var r = new RectangleF(box.X + half, box.Y + half, box.Width - StrokeWidth, box.Height - StrokeWidth);
                using var pen = new Pen(ink, StrokeWidth) { LineJoin = LineJoin.Round };
                using var fill = new SolidBrush(AnnotationShape.FillColor(ink));

                switch (tool)
                {
                    case AnnotationTool.Ellipse:
                        g.DrawEllipse(pen, r);
                        break;
                    case AnnotationTool.FilledEllipse:
                        g.FillEllipse(fill, r);
                        g.DrawEllipse(pen, r);
                        break;
                    case AnnotationTool.Rectangle:
                        g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
                        break;
                    case AnnotationTool.FilledRectangle:
                        g.FillRectangle(fill, r);
                        g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
                        break;
                    case AnnotationTool.Line:
                        g.DrawLine(pen, r.Left, r.Bottom, r.Right, r.Top);
                        break;
                    case AnnotationTool.Arrow:
                        DrawArrow(g, pen, ink, r);
                        break;
                    case AnnotationTool.Freehand:
                        DrawFreehand(g, pen, r);
                        break;
                    case AnnotationTool.Highlighter:
                        DrawHighlighter(g, pen, fill, ink, r);
                        break;
                    case AnnotationTool.Redact:
                        if (redactionMode == RedactionMode.Blur)
                            DrawBlur(g, pen, fill, r);
                        else
                            DrawPixelate(g, fill, ink, r);
                        break;
                    case AnnotationTool.Text:
                        DrawTextGlyph(g, pen, r);
                        break;
                    case AnnotationTool.StepBadge:
                        DrawStepBadge(g, pen, fill, r);
                        break;
                    case AnnotationTool.Eraser:
                        DrawEraser(g, pen, fill, r);
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(tool), tool, "not a tool");
                }
            }
            finally
            {
                g.SmoothingMode = smoothing;
                g.PixelOffsetMode = offset;
            }
        }

        public static void DrawStrokePreset(Graphics g, AnnotationStrokePreset preset, Rectangle box, Color ink)
        {
            SmoothingMode smoothing = g.SmoothingMode;
            PixelOffsetMode offset = g.PixelOffsetMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            try
            {
                float thickness = preset switch
                {
                    AnnotationStrokePreset.Thin => 1.6f,
                    AnnotationStrokePreset.Medium => 3.2f,
                    AnnotationStrokePreset.Thick => 5.2f,
                    _ => 3.2f,
                };
                float pad = thickness * 0.5f + 0.5f;
                float y = box.Y + box.Height / 2f;
                float x1 = box.Left + pad;
                float x2 = box.Right - pad;
                if (x2 <= x1)
                {
                    x1 = box.Left + 1f;
                    x2 = box.Right - 1f;
                }
                using var pen = new Pen(ink, thickness)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                };
                g.DrawLine(pen, x1, y, x2, y);
            }
            finally
            {
                g.SmoothingMode = smoothing;
                g.PixelOffsetMode = offset;
            }
        }

        public static void DrawUndo(Graphics g, Rectangle box, Color ink)
            => DrawHistoryArrow(g, box, ink, isRedo: false);

        public static void DrawRedo(Graphics g, Rectangle box, Color ink)
            => DrawHistoryArrow(g, box, ink, isRedo: true);

        private static void DrawHistoryArrow(Graphics g, Rectangle box, Color ink, bool isRedo)
        {
            SmoothingMode smoothing = g.SmoothingMode;
            PixelOffsetMode offset = g.PixelOffsetMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            try
            {
                float half = StrokeWidth / 2f;
                var r = new RectangleF(box.X + half, box.Y + half, box.Width - StrokeWidth, box.Height - StrokeWidth);
                PointF At(float x, float y) => new PointF(r.Left + r.Width * (isRedo ? 1f - x : x), r.Top + r.Height * y);

                using var pen = new Pen(ink, StrokeWidth)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round,
                };
                using var path = new GraphicsPath();
                path.AddBezier(At(0.24f, 0.36f), At(0.60f, 0.14f), At(0.92f, 0.34f), At(0.76f, 0.78f));
                g.DrawPath(pen, path);

                PointF tip = At(0.08f, 0.42f);
                PointF upper = At(0.36f, 0.16f);
                PointF lower = At(0.38f, 0.56f);
                using var brush = new SolidBrush(ink);
                g.FillPolygon(brush, new[] { tip, upper, lower });
            }
            finally
            {
                g.SmoothingMode = smoothing;
                g.PixelOffsetMode = offset;
            }
        }

        private static void DrawFreehand(Graphics g, Pen pen, RectangleF r)
        {
            PointF At(float x, float y) => new PointF(r.Left + r.Width * x, r.Top + r.Height * y);
            using var roundPen = new Pen(pen.Color, StrokeWidth)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round,
            };
            using var path = new GraphicsPath();
            path.AddBezier(At(0.08f, 0.80f), At(0.24f, 0.14f), At(0.54f, 0.88f), At(0.92f, 0.20f));
            g.DrawPath(roundPen, path);
        }

        private static void DrawHighlighter(Graphics g, Pen pen, Brush fill, Color ink, RectangleF r)
        {
            PointF At(float x, float y) => new PointF(r.Left + r.Width * x, r.Top + r.Height * y);
            // Tilted translucent marker body + solid chisel tip + highlight baseline.
            PointF[] ribbon = { At(0.18f, 0.62f), At(0.68f, 0.08f), At(0.90f, 0.28f), At(0.40f, 0.82f) };
            g.FillPolygon(fill, ribbon);
            g.DrawPolygon(pen, ribbon);
            using var solid = new SolidBrush(ink);
            g.FillPolygon(solid, new[] { At(0.10f, 0.86f), At(0.18f, 0.62f), At(0.40f, 0.82f) });
            g.DrawLine(pen, At(0.08f, 0.92f), At(0.92f, 0.92f));
        }

        private static void DrawPixelate(Graphics g, Brush fill, Color ink, RectangleF r)
        {
            // 3x3 mosaic checkerboard inside r.
            float cw = r.Width / 3f;
            float ch = r.Height / 3f;
            using var solid = new SolidBrush(ink);
            for (int row = 0; row < 3; row++)
            {
                for (int col = 0; col < 3; col++)
                {
                    var cell = new RectangleF(r.Left + col * cw, r.Top + row * ch, cw, ch);
                    g.FillRectangle(((row + col) % 2 == 0) ? solid : fill, cell);
                }
            }
        }

        /// <summary>
        /// A water drop, the usual blur sign: a dot grid read as the mosaic's checkerboard at button size
        /// (CYRFLP-0436).
        /// </summary>
        private static void DrawBlur(Graphics g, Pen pen, Brush fill, RectangleF r)
        {
            PointF At(float x, float y) => new PointF(r.Left + r.Width * x, r.Top + r.Height * y);
            using var drop = new GraphicsPath();
            drop.AddBezier(At(0.50f, 0.00f), At(0.66f, 0.24f), At(0.88f, 0.42f), At(0.88f, 0.64f));
            drop.AddBezier(At(0.88f, 0.64f), At(0.88f, 0.85f), At(0.71f, 1.00f), At(0.50f, 1.00f));
            drop.AddBezier(At(0.50f, 1.00f), At(0.29f, 1.00f), At(0.12f, 0.85f), At(0.12f, 0.64f));
            drop.AddBezier(At(0.12f, 0.64f), At(0.12f, 0.42f), At(0.34f, 0.24f), At(0.50f, 0.00f));
            drop.CloseFigure();
            g.FillPath(fill, drop);
            g.DrawPath(pen, drop);
        }

        private static void DrawTextGlyph(Graphics g, Pen pen, RectangleF r)
        {
            PointF At(float x, float y) => new PointF(r.Left + r.Width * x, r.Top + r.Height * y);
            using var roundPen = new Pen(pen.Color, StrokeWidth)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round,
            };
            // Top bar with hanging serifs, stem, and base serif.
            g.DrawLine(roundPen, At(0.14f, 0.14f), At(0.86f, 0.14f));
            g.DrawLine(roundPen, At(0.14f, 0.14f), At(0.14f, 0.28f));
            g.DrawLine(roundPen, At(0.86f, 0.14f), At(0.86f, 0.28f));
            g.DrawLine(roundPen, At(0.50f, 0.14f), At(0.50f, 0.88f));
            g.DrawLine(roundPen, At(0.32f, 0.88f), At(0.68f, 0.88f));
        }

        private static void DrawStepBadge(Graphics g, Pen pen, Brush fill, RectangleF r)
        {
            g.FillEllipse(fill, r);
            g.DrawEllipse(pen, r);
            PointF At(float x, float y) => new PointF(r.Left + r.Width * x, r.Top + r.Height * y);
            using var numPen = new Pen(pen.Color, StrokeWidth)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round,
            };
            g.DrawLine(numPen, At(0.38f, 0.36f), At(0.52f, 0.24f));
            g.DrawLine(numPen, At(0.52f, 0.24f), At(0.52f, 0.76f));
            g.DrawLine(numPen, At(0.38f, 0.76f), At(0.66f, 0.76f));
        }

        /// <summary>A diagonal shaft from the bottom-left to a filled head at the top-right, the way the real arrow ends.</summary>
        private static void DrawArrow(Graphics g, Pen pen, Color ink, RectangleF r)
        {
            var tail = new PointF(r.Left, r.Bottom);
            var tip = new PointF(r.Right, r.Top);
            double angle = Math.Atan2(tip.Y - tail.Y, tip.X - tail.X);
            float head = Math.Max(5f, Math.Min(r.Width, r.Height) * 0.55f);
            double wing = Math.PI / 6;
            var left = new PointF(
                (float)(tip.X - head * Math.Cos(angle - wing)),
                (float)(tip.Y - head * Math.Sin(angle - wing)));
            var right = new PointF(
                (float)(tip.X - head * Math.Cos(angle + wing)),
                (float)(tip.Y - head * Math.Sin(angle + wing)));
            // The shaft stops inside the head, so its square end cannot poke out beside the tip.
            var neck = new PointF((left.X + right.X) / 2f, (left.Y + right.Y) / 2f);
            g.DrawLine(pen, tail, neck);
            using var brush = new SolidBrush(ink);
            g.FillPolygon(brush, new[] { tip, left, right });
        }

        /// <summary>An eraser block tilted up to the right: the rubber end filled, the sleeve outlined.</summary>
        private static void DrawEraser(Graphics g, Pen pen, Brush fill, RectangleF r)
        {
            PointF At(float x, float y) => new PointF(r.Left + r.Width * x, r.Top + r.Height * y);
            PointF a = At(0.04f, 0.66f);
            PointF b = At(0.46f, 0.04f);
            PointF c = At(0.96f, 0.34f);
            PointF d = At(0.54f, 0.96f);
            // The divider joins the middles of the two long edges.
            PointF m1 = new PointF((a.X + b.X) / 2f, (a.Y + b.Y) / 2f);
            PointF m2 = new PointF((d.X + c.X) / 2f, (d.Y + c.Y) / 2f);
            g.FillPolygon(fill, new[] { a, m1, m2, d });
            g.DrawPolygon(pen, new[] { a, b, c, d });
            g.DrawLine(pen, m1, m2);
        }
    }
}
