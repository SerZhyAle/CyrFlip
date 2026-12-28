using System;
using System.Drawing;
using CyrFlip;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>
    /// The pure composition of the draw-on-capture editor (ticket S0071, phase 4): the size is the
    /// region's (area) or the virtual screen's (full), a zero-shape compose is pixel-equal to the
    /// plain crop, drawing changes exactly the shape's pixels, and the frame is never mutated.
    /// </summary>
    public class AnnotationComposerTests
    {
        private static readonly Rectangle Virtual = new Rectangle(0, 0, 200, 100);
        private static readonly Color Ink = Color.FromArgb(255, 255, 0, 0);

        private static Bitmap Frame()
        {
            var frame = new Bitmap(Virtual.Width, Virtual.Height);
            using Graphics g = Graphics.FromImage(frame);
            g.Clear(Color.White);
            return frame;
        }

        [Fact]
        public void AnAreaComposeIsExactlyTheRegionsSize()
        {
            using Bitmap frame = Frame();
            var region = new Rectangle(20, 10, 90, 50);
            using Bitmap composed = AnnotationComposer.Compose(frame, Virtual, region, new AnnotationShape[0], 3);
            Assert.Equal(new Size(90, 50), composed.Size);
        }

        [Fact]
        public void AFullComposeIsExactlyTheVirtualScreensSize()
        {
            using Bitmap frame = Frame();
            using Bitmap composed = AnnotationComposer.Compose(frame, Virtual, null, new AnnotationShape[0], 3);
            Assert.Equal(new Size(Virtual.Width, Virtual.Height), composed.Size);
        }

        [Fact]
        public void AZeroShapeComposeIsPixelEqualToThePlainCrop()
        {
            using Bitmap frame = Frame();
            var region = new Rectangle(20, 10, 90, 50);
            using Bitmap viaComposer = AnnotationComposer.Compose(frame, Virtual, region, new AnnotationShape[0], 3);
            using Bitmap plain = ScreenCapture.Crop(frame, Virtual, region);
            Assert.Equal(plain.Size, viaComposer.Size);
            for (int y = 0; y < plain.Height; y += 7)
                for (int x = 0; x < plain.Width; x += 7)
                    Assert.Equal(plain.GetPixel(x, y).ToArgb(), viaComposer.GetPixel(x, y).ToArgb());
        }

        [Fact]
        public void AShapeChangesExactlyThePixelsInsideIt()
        {
            using Bitmap frame = Frame();
            var region = new Rectangle(0, 0, 200, 100);
            var shape = new AnnotationShape(AnnotationKind.FilledRectangle,
                new Point(30, 20), new Point(80, 60), Ink, 0);
            using Bitmap composed = AnnotationComposer.Compose(frame, Virtual, region, new[] { shape }, 3);

            // Inside: the fill's alpha-128 red over white - red dominates, and it is not the base white.
            Color inside = composed.GetPixel(50, 40);
            Assert.True(inside.R > inside.B && inside.R > inside.G, "the shape's ink must dominate inside: " + inside);
            Assert.Equal(Color.White.ToArgb(), composed.GetPixel(150, 40).ToArgb()); // outside: untouched
            Assert.Equal(Color.White.ToArgb(), composed.GetPixel(10, 10).ToArgb());  // outside corner: untouched
        }

        [Fact]
        public void TheFrameIsNeverMutatedByCompose()
        {
            using Bitmap frame = Frame();
            var shape = new AnnotationShape(AnnotationKind.FilledRectangle,
                new Point(30, 20), new Point(80, 60), Ink, 0);
            AnnotationComposer.Compose(frame, Virtual, null, new[] { shape }, 3).Dispose();

            Assert.Equal(Color.White.ToArgb(), frame.GetPixel(50, 40).ToArgb());
            Assert.Equal(Color.White.ToArgb(), frame.GetPixel(31, 21).ToArgb());
        }

        [Fact]
        public void TheLaterShapesInkWinsWhereTwoOverlap()
        {
            // Opaque ink decides overlaps: two lines crossing at (80, 80), the later red wins there.
            using Bitmap frame = Frame();
            var first = new AnnotationShape(AnnotationKind.Line,
                new Point(80, 10), new Point(80, 150), Color.FromArgb(255, 0, 0, 255), index: 0);
            var second = new AnnotationShape(AnnotationKind.Line,
                new Point(10, 80), new Point(150, 80), Ink, index: 1);
            using Bitmap composed = AnnotationComposer.Compose(frame, Virtual, null, new[] { first, second }, 3);

            Assert.Equal(Ink.ToArgb(), composed.GetPixel(80, 80).ToArgb());
            // Each keeps its own ink away from the crossing.
            Assert.Equal(Color.FromArgb(255, 0, 0, 255).ToArgb(), composed.GetPixel(80, 30).ToArgb());
            Assert.Equal(Ink.ToArgb(), composed.GetPixel(30, 80).ToArgb());
        }

        [Fact]
        public void AnAreaComposeCoordinatesAreRelativeToTheRegion()
        {
            // A shape at the region's top-left corner paints into the copy's own top-left: virtual
            // pixels are translated by the region's origin.
            using Bitmap frame = Frame();
            var region = new Rectangle(100, 50, 60, 40);
            var shape = new AnnotationShape(AnnotationKind.FilledRectangle,
                new Point(102, 52), new Point(120, 70), Ink, 0);
            using Bitmap composed = AnnotationComposer.Compose(frame, Virtual, region, new[] { shape }, 3);

            // Local (5,5) is inside the translated fill: the ink dominates there and nowhere else.
            Color inside = composed.GetPixel(5, 5);
            Assert.True(inside.R > inside.B, "the shape must land at the region's own top-left: " + inside);
            Assert.Equal(Color.White.ToArgb(), composed.GetPixel(50, 30).ToArgb());
        }

        [Fact]
        public void PixelateRedactionObscuresStripesIntoUniformBlocksWithoutMutatingFrame()
        {
            using var frame = new Bitmap(120, 80);
            for (int y = 0; y < frame.Height; y++)
                for (int x = 0; x < frame.Width; x++)
                    frame.SetPixel(x, y, (x % 2 == 0) ? Color.Black : Color.White);

            var redaction = AnnotationShape.CreateRedaction(RedactionMode.Pixelate, new Point(20, 20), new Point(60, 60), 10, index: 0);
            using Bitmap composed = AnnotationComposer.Compose(frame, new Rectangle(0, 0, 120, 80), null, new[] { redaction }, 3);

            // Alternating black/white averages to mid-grey inside the mosaic block.
            Color inside = composed.GetPixel(25, 25);
            Assert.InRange(inside.R, 110, 145);
            Assert.Equal(inside.ToArgb(), composed.GetPixel(26, 25).ToArgb());
            // Outside and source frame stay untouched.
            Assert.Equal(Color.Black.ToArgb(), composed.GetPixel(10, 10).ToArgb());
            Assert.Equal(Color.Black.ToArgb(), frame.GetPixel(24, 24).ToArgb());
            Assert.Equal(Color.White.ToArgb(), frame.GetPixel(25, 24).ToArgb());
        }

        [Fact]
        public void BlurRedactionSmoothsSharpEdgeWithoutTouchingOutsideOrFrame()
        {
            using var frame = new Bitmap(120, 80);
            for (int y = 0; y < frame.Height; y++)
                for (int x = 0; x < frame.Width; x++)
                    frame.SetPixel(x, y, x < 50 ? Color.Black : Color.White);

            var redaction = AnnotationShape.CreateRedaction(RedactionMode.Blur, new Point(20, 10), new Point(80, 60), 10, index: 0);
            using Bitmap composed = AnnotationComposer.Compose(frame, new Rectangle(0, 0, 120, 80), null, new[] { redaction }, 3);

            Color edgeLeft = composed.GetPixel(49, 35);
            Assert.InRange(edgeLeft.R, 20, 235);
            Assert.Equal(Color.Black.ToArgb(), composed.GetPixel(5, 35).ToArgb());
            Assert.Equal(Color.Black.ToArgb(), frame.GetPixel(49, 35).ToArgb());
        }

        [Fact]
        public void RedactionAndNewCalloutToolsRespectCommitOrderAndAreaTranslation()
        {
            using Bitmap frame = Frame();
            var region = new Rectangle(100, 40, 100, 60);
            // 1. Filled rectangle, 2. Redaction over part of it, 3. Step badge on top of redaction.
            var box = new AnnotationShape(AnnotationKind.FilledRectangle, new Point(110, 45), new Point(150, 85), Color.Blue, index: 0);
            var redact = AnnotationShape.CreateRedaction(RedactionMode.Pixelate, new Point(105, 42), new Point(160, 90), 8, index: 1);
            var badge = AnnotationShape.CreateStepBadge(new Point(130, 65), 1, Ink, 3, index: 2);
            var freehand = AnnotationShape.CreateFreehand(AnnotationKind.Freehand,
                new[] { new Point(165, 50), new Point(190, 70) }, Ink, 3, index: 3);

            using Bitmap composed = AnnotationComposer.Compose(frame, Virtual, region, new[] { box, redact, badge, freehand }, 3);
            // Badge center at (130,65) translates to local (30,25) and draws on top of the redaction. The center
            // itself holds the white step digit, so the fill is sampled left of it, inside the circle.
            Color badgeFill = composed.GetPixel(20, 25);
            Assert.Equal(Ink.ToArgb(), badgeFill.ToArgb());
            // Out-of-bounds redaction safety.
            var offscreen = AnnotationShape.CreateRedaction(RedactionMode.Blur, new Point(-20, -20), new Point(-5, -5), 8, index: 4);
            using Bitmap safe = AnnotationComposer.Compose(frame, Virtual, region, new[] { offscreen }, 3);
            Assert.Equal(new Size(100, 60), safe.Size);
        }
    }
}
