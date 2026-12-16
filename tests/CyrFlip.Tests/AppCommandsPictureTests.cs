using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CyrFlip;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>
    /// The picture verbs and <c>window wait --still-ms</c> (ticket CYRFLP-0228): the pixel and text work on pictures built
    /// here, the handlers over files in a temporary folder with a scripted window and recognition, and the still wait on
    /// a scripted clock. No screen, no window, no clipboard and no real recognizer.
    /// </summary>
    public sealed class AppCommandsPictureTests : IDisposable
    {
        private const int Black = unchecked((int)0xFF000000);
        private const int White = unchecked((int)0xFFFFFFFF);

        private readonly string _folder = Path.Combine(Path.GetTempPath(), "cyrflip-picture-" + Guid.NewGuid().ToString("N"));

        public AppCommandsPictureTests() => Directory.CreateDirectory(_folder);

        public void Dispose()
        {
            try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
        }

        private static string T(string en) => en;

        private static AppCommandInvocation Inv(params string[] args)
        {
            AppCommandLineResult parsed = AppCommandLine.Parse(args);
            Assert.True(parsed.Kind == AppCommandLineKind.Command, "the parser refused: " + parsed.Message);
            return parsed.Invocation!;
        }

        private static PixelImage Dotted(int width, int height, int ground, params Point[] dots)
        {
            PixelImage p = PixelImage.Filled(width, height, ground);
            foreach (Point d in dots) p.Argb[d.Y * width + d.X] = Black;
            return p;
        }

        private string Save(string name, PixelImage picture)
        {
            string path = Path.Combine(_folder, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (Bitmap bitmap = picture.ToBitmap()) bitmap.Save(path, ImageFormat.Png);
            return path;
        }

        private sealed class FakeHost : IPictureCommandHost
        {
            public readonly List<DesktopWindowInfo> Windows = new List<DesktopWindowInfo>();
            public PixelImage? WindowPicture;
            public Point Origin;
            public IReadOnlyList<string> Languages = new[] { "en-US", "ru" };
            public Func<string, List<OcrLine>> Read = _ => new List<OcrLine>();
            public readonly List<string> Asked = new List<string>();
            public Size LastRead;

            public ScreenshotSaver Saver { get; } = new ScreenshotSaver();
            public IReadOnlyList<DesktopWindowInfo> VisibleWindows() => Windows;
            public CaptureStart CaptureWindow(IntPtr window, bool covered, out PixelImage? picture, out Point origin)
            {
                picture = WindowPicture;
                origin = Origin;
                return picture == null ? CaptureStart.GrabFailed : CaptureStart.Started;
            }
            public IReadOnlyList<string> OcrLanguages() => Languages;
            public int OcrMaxSide() => 10000;
            public List<OcrLine> Recognize(PixelImage picture, string language, CancellationToken token)
            {
                Asked.Add(language);
                LastRead = new Size(picture.Width, picture.Height);
                return Read(language);
            }
        }

        private AppCommandResponse Run(FakeHost host, params string[] args)
            => AppCommandsPicture.Run(Inv(args), _folder, host, T, CancellationToken.None);

        private static OcrLine Line(params OcrWord[] words) => new OcrLine(words);

        private static OcrWord Word(string text, int x, int y, int w, int h) => new OcrWord(text, new Rectangle(x, y, w, h));

        // ------------------------------------------------------------------ the manifest

        [Fact]
        public void ThePictureVerbsOnlyLookAndRunInTheCallersProcess()
        {
            foreach (string verb in AppCommandsPicture.Verbs)
            {
                AppCommandSpec spec = AppCommandManifest.Shipped.Find(verb)!;
                Assert.Equal("never", spec.Forward);
                Assert.Equal("oneshot", spec.ColdStart);
                Assert.Equal("done", spec.Wait);
                Assert.Equal("reads-user-data", spec.Risk);
                Assert.Null(spec.RemoteConfirm);
                Assert.True(AppCommandsLooking.IsLookingVerb(verb), verb);
            }
            Assert.Equal("int", AppCommandManifest.Shipped.Find("window wait")!.Arg("still-ms")!.Kind);
        }

        // ------------------------------------------------------------------ pixels

        [Fact]
        public void ComparingAPictureWithItselfFindsNothing()
        {
            PixelImage p = Dotted(20, 10, White, new Point(3, 3));

            PictureDifference d = PictureOps.Compare(p, p, 0);

            Assert.True(d.Same);
            Assert.Equal(0, d.Percent);
            Assert.Equal(Rectangle.Empty, d.Box);
        }

        [Fact]
        public void OnePixelIsNeverZeroPercentAndIsBoxed()
        {
            PictureDifference d = PictureOps.Compare(PixelImage.Filled(1000, 1000, White),
                Dotted(1000, 1000, White, new Point(7, 9)), 0);

            Assert.False(d.Same);
            Assert.Equal(0.001, d.Percent);
            Assert.Equal(new Rectangle(7, 9, 1, 1), d.Box);
        }

        [Fact]
        public void APixelOnlyOnePictureHasDiffersAndTheCornerNeitherHasDoesNot()
        {
            PictureDifference d = PictureOps.Compare(PixelImage.Filled(4, 2, White), PixelImage.Filled(2, 4, White), 0);

            Assert.False(d.SameSize);
            Assert.Equal(8, d.DifferentPixels);
            Assert.Equal(12, d.ComparedPixels);
        }

        [Fact]
        public void TheToleranceIsPerChannel()
        {
            PixelImage a = PixelImage.Filled(2, 2, unchecked((int)0xFF101010));
            PixelImage b = PixelImage.Filled(2, 2, unchecked((int)0xFF141010));

            Assert.False(PictureOps.Compare(a, b, 3).Same);
            Assert.True(PictureOps.Compare(a, b, 4).Same);
        }

        [Fact]
        public void FactsTellBlackBlankAndTransparentApart()
        {
            Assert.True(PictureOps.Facts(PixelImage.Filled(3, 3, unchecked((int)0xFF080808))).Black);
            Assert.False(PictureOps.Facts(PixelImage.Filled(3, 3, unchecked((int)0xFF090909))).Black);
            PictureFacts clear = PictureOps.Facts(new PixelImage(2, 1, new[] { 0x00112233, 0x00445566 }));
            Assert.True(clear.Blank);
            Assert.True(clear.MostlyTransparent);
            Assert.False(clear.Black);
            Assert.False(PictureOps.Facts(Dotted(3, 3, White, new Point(1, 1))).Blank);
        }

        [Fact]
        public void TwoFilesOfOneNameAreCaptionedWithTheirFolders()
        {
            IReadOnlyList<string> captions = PictureOps.Captions(new[] { @"C:\help\ru\page.png", @"C:\help\uk\page.png", @"C:\help\ru\other.png" });

            Assert.Equal(new[] { "ru/page.png", "uk/page.png", "other.png" }, captions);
        }

        [Fact]
        public void ABlinkingTextCursorIsNoChange()
        {
            PixelImage still = PixelImage.Filled(100, 100, White);
            var caret = Enumerable.Range(20, 20).Select(y => new Point(5, y)).ToArray();

            Assert.False(PictureOps.Changed(still, Dotted(100, 100, White, caret)));
            Assert.True(PictureOps.Changed(still, Dotted(100, 100, White, new Point(5, 5), new Point(60, 5))));
            Assert.True(PictureOps.Changed(still, PixelImage.Filled(100, 99, White)));
        }

        // ------------------------------------------------------------------ text

        [Fact]
        public void TheTextIsFoundAcrossWordsCaseAndLookAlikeLetters()
        {
            var lines = new List<OcrLine> { Line(Word("Открыть", 0, 0, 50, 10), Word("НАСТРОЙКИ", 60, 0, 70, 12)) };

            TextMatch match = Assert.Single(PictureText.Find(lines, "открыть настройки"));

            Assert.Equal(new Rectangle(0, 0, 130, 12), match.Box);
            // Latin "a", "c" and "o" read where Cyrillic ones stand.
            Assert.Single(PictureText.Find(lines, "Нacтpoйки"));
            Assert.Empty(PictureText.Find(lines, "закрыть"));
        }

        [Fact]
        public void TwiceInsideOneWordIsOnePlace()
        {
            var lines = new List<OcrLine> { Line(Word("1417", 4, 4, 30, 10)) };

            Assert.Single(PictureText.Find(lines, "1"));
        }

        [Fact]
        public void TheRecognizersOfTheTextsScriptGoFirst()
        {
            var installed = new[] { "en-GB", "en-US", "ru" };

            Assert.Equal(new[] { "ru", "en-GB", "en-US" }, PictureText.LanguageOrder(installed, "Ещё"));
            Assert.Equal(installed, PictureText.LanguageOrder(installed, "Save"));
            Assert.Equal("en-GB", PictureText.Pick(installed, "en"));
            Assert.Equal("en-US", PictureText.Pick(installed, "EN-us"));
            Assert.Null(PictureText.Pick(installed, "de"));
            Assert.Null(PictureText.Pick(installed, "en-AU"));
        }

        [Fact]
        public void SmallPicturesAreReadDoubledAndHugeOnesUnderTheLimit()
        {
            Assert.Equal(2.0, PictureText.ReadingScale(900, 620, 10000));
            Assert.Equal(1.0, PictureText.ReadingScale(3840, 2160, 10000));
            Assert.Equal(0.5, PictureText.ReadingScale(5200, 100, 2600));
        }

        // ------------------------------------------------------------------ the handlers

        [Fact]
        public void CompareWritesTheDifferencePictureOnRequest()
        {
            string a = Save("a.png", PixelImage.Filled(50, 40, White));
            string b = Save("b.png", Dotted(50, 40, White, new Point(10, 12), new Point(14, 15)));

            AppCommandResponse r = Run(new FakeHost(), "picture", "compare", "--a", a, "--b", b, "--out", "diff.png");

            Assert.Equal(0, r.ExitCode);
            Assert.Equal(false, r.Data!["same"]);
            Assert.Equal(10, r.Data["x"]);
            Assert.Equal(12, r.Data["y"]);
            Assert.Equal(5, r.Data["width"]);
            Assert.Equal(4, r.Data["height"]);
            Assert.True(File.Exists(Path.Combine(_folder, "diff.png")));
        }

        [Fact]
        public void AnExistingOutputIsLeftAloneWithoutOverwrite()
        {
            string a = Save("a.png", PixelImage.Filled(50, 40, White));
            string taken = Save("out.png", PixelImage.Filled(1, 1, Black));
            long before = new FileInfo(taken).Length;

            AppCommandResponse r = Run(new FakeHost(), "picture", "shrink", "--in", a, "--width", "10", "--out", taken);

            Assert.Equal(11, r.ExitCode);
            Assert.Equal(AppCommandReasons.Exists, r.Reason);
            Assert.Equal(before, new FileInfo(taken).Length);
        }

        [Fact]
        public void ShrinkNeverEnlargesAndCropMustFit()
        {
            string a = Save("a.png", PixelImage.Filled(50, 40, White));

            AppCommandResponse shrunk = Run(new FakeHost(), "picture", "shrink", "--in", a, "--width", "500", "--out", "same.png");
            Assert.Equal(false, shrunk.Data!["resized"]);
            Assert.Equal(50, shrunk.Data["width"]);

            AppCommandResponse outside = Run(new FakeHost(), "picture", "crop", "--in", a, "--x", "45", "--y", "0",
                "--width", "10", "--height", "10", "--out", "part.png");
            Assert.Equal(10, outside.ExitCode);
            Assert.False(File.Exists(Path.Combine(_folder, "part.png")));

            AppCommandResponse part = Run(new FakeHost(), "picture", "crop", "--in", a, "--x", "40", "--y", "30",
                "--width", "10", "--height", "10", "--out", "part.png");
            Assert.Equal(0, part.ExitCode);
        }

        [Fact]
        public void ASheetTakesAPatternAcrossFolders()
        {
            Save(@"ru\page.png", PixelImage.Filled(40, 30, White));
            Save(@"uk\page.png", PixelImage.Filled(40, 30, Black));

            AppCommandResponse r = Run(new FakeHost(), "picture", "sheet", "--in", @"*\page.png", "--out", "sheet.png");

            Assert.Equal(0, r.ExitCode);
            Assert.Equal(2, r.Data!["pictures"]);
            Assert.Equal(2, r.Data["columns"]);
            Assert.Equal(1, r.Data["rows"]);
        }

        [Fact]
        public void MissingAndForeignFilesAreNamedByTheirOption()
        {
            string text = Path.Combine(_folder, "note.txt");
            File.WriteAllText(text, "not a picture");

            AppCommandResponse missing = Run(new FakeHost(), "picture", "info", "--in", "absent.png");
            Assert.Equal(11, missing.ExitCode);
            AppCommandResponse foreign = Run(new FakeHost(), "picture", "info", "--in", text);
            Assert.Equal(10, foreign.ExitCode);
            Assert.Contains("--in", foreign.Message);
            Assert.DoesNotContain("note.txt", foreign.Message);
        }

        [Fact]
        public void InfoAnswersTheColoursAtTheAskedPoints()
        {
            string a = Save("a.png", Dotted(8, 8, White, new Point(2, 3)));

            AppCommandResponse r = Run(new FakeHost(), "picture", "info", "--in", a, "--at", "2,3; 0,0");

            var points = (object[])r.Data!["points"];
            Assert.Equal("#000000", ((Dictionary<string, object>)points[0])["colour"]);
            Assert.Equal("#FFFFFF", ((Dictionary<string, object>)points[1])["colour"]);
            Assert.Equal(10, Run(new FakeHost(), "picture", "info", "--in", a, "--at", "8,0").ExitCode);
        }

        [Fact]
        public void APictureComesFromAFileOrAWindowNeverBoth()
        {
            var host = new FakeHost();

            Assert.Equal(10, Run(host, "picture", "info").ExitCode);
            Assert.Equal(10, Run(host, "picture", "info", "--in", "a.png", "--window-title", "x").ExitCode);
            Assert.Equal(11, Run(host, "picture", "info", "--window-title", "nothing").ExitCode);
        }

        [Fact]
        public void TextOnAWindowIsAnsweredInTheWindowsOwnPositions()
        {
            var host = new FakeHost { WindowPicture = PixelImage.Filled(100, 50, White), Origin = new Point(5, 0) };
            host.Windows.Add(new DesktopWindowInfo(new IntPtr(3), 77, "Untitled - Notepad", "notepad", 0, 0, 100, 50, false, 1, true));
            // The recognizer is handed the doubled picture, so its positions are halved back.
            host.Read = _ => new List<OcrLine> { Line(Word("Save", 20, 10, 40, 12)) };

            AppCommandResponse r = Run(host, "picture", "find-text", "--text", "save", "--window-title", "notepad");

            Assert.Equal(true, r.Data!["found"]);
            Assert.Equal(new Size(200, 100), host.LastRead);
            Assert.Equal(15, r.Data["x"]);
            Assert.Equal(5, r.Data["y"]);
            Assert.Equal(20, r.Data["width"]);
            Assert.Equal(6, r.Data["height"]);
            Assert.Equal(77, r.Data["pid"]);
        }

        [Fact]
        public void EveryRecognizerIsTriedBeforeTheTextIsCalledAbsent()
        {
            string a = Save("a.png", PixelImage.Filled(40, 20, White));
            var host = new FakeHost();

            AppCommandResponse r = Run(host, "picture", "find-text", "--text", "Save", "--in", a);

            Assert.Equal(0, r.ExitCode);
            Assert.Equal(false, r.Data!["found"]);
            Assert.Equal(new[] { "en-US", "ru" }, host.Asked);
            AppCommandResponse unknown = Run(host, "picture", "find-text", "--text", "Save", "--in", a, "--language", "de");
            Assert.Equal(11, unknown.ExitCode);
        }

        // ------------------------------------------------------------------ window wait --still-ms

        private sealed class FakeFrames : IWindowInspectCommandHost, IWindowFrameSource
        {
            public long ClockMs;
            public Func<long, PixelImage?> At = _ => PixelImage.Filled(30, 30, White);
            public IReadOnlyList<DesktopWindowInfo> VisibleWindows()
                => new[] { new DesktopWindowInfo(new IntPtr(1), 9, "Live", "app", 0, 0, 30, 30, false, 1, true) };
            public bool IsWindowReady(IntPtr window) => true;
            public bool IsWindowElevated(IntPtr window) => false;
            public WindowReadResult ReadWindow(IntPtr window, CancellationToken token) => WindowReadResult.Fail(WindowReadStatus.ReadFailed);
            public long ElapsedMs() => ClockMs;
            public Task DelayAsync(int milliseconds, CancellationToken token)
            {
                ClockMs += milliseconds;
                return Task.CompletedTask;
            }
            public PixelImage? Frame(IntPtr window) => At(ClockMs);
        }

        private static Task<AppCommandResponse> WaitStill(FakeFrames host, string timeout)
            => AppCommandsWindowInspect.WindowWait(
                Inv("window", "wait", "--window-title", "live", "--still-ms", "500", "--timeout-ms", timeout), host, T, CancellationToken.None);

        [Fact]
        public async Task TheWaitEndsOnceThePictureHasStoppedChanging()
        {
            var host = new FakeFrames();
            // A different colour every 100 ms for the first second, then one picture.
            host.At = ms => PixelImage.Filled(30, 30, unchecked((int)0xFF000000) | (int)Math.Min(ms, 1000) / 100);

            AppCommandResponse r = await WaitStill(host, "5000");

            Assert.Equal(0, r.ExitCode);
            Assert.InRange((int)r.Data!["stillMs"], 500, 700);
            Assert.InRange((int)r.Data["elapsedMs"], 1500, 1700);
        }

        [Fact]
        public async Task AWindowThatNeverRestsIsNotReached()
        {
            var host = new FakeFrames();
            host.At = ms => PixelImage.Filled(30, 30, unchecked((int)0xFF000000) | (int)ms);

            AppCommandResponse r = await WaitStill(host, "2000");

            Assert.Equal(11, r.ExitCode);
            Assert.Equal(AppCommandReasons.NotReached, r.Reason);
        }

        [Fact]
        public async Task AStillTimeOutOfRangeIsRefused()
        {
            AppCommandResponse r = await AppCommandsWindowInspect.WindowWait(
                Inv("window", "wait", "--window-title", "live", "--still-ms", "50"), new FakeFrames(), T, CancellationToken.None);

            Assert.Equal(10, r.ExitCode);
        }

        // ------------------------------------------------------------------ picture annotate (CYRFLP-0238)

        [Fact]
        public void AnnotateParserAcceptsPointNestedBoxArrayBoxFlatBoxAndOptionalFields()
        {
            string json = "["
                + "{\"number\":1,\"x\":20,\"y\":30},"
                + "{\"Number\":2,\"Box\":{\"X\":40,\"Y\":50,\"Width\":80,\"Height\":40},\"Anchor\":\"top-right\",\"Color\":\"#0066CC\",\"Radius\":18},"
                + "{\"number\":3,\"box\":[10,10,50,50],\"colour\":\"#E3B341\"},"
                + "{\"number\":4,\"x\":100,\"y\":120,\"width\":60,\"height\":30,\"anchor\":\"center\"}"
                + "]";

            Assert.True(PictureAnnotator.TryParseMarkers(json, out List<CalloutMarkerSpec> markers, out CalloutParseProblem problem));
            Assert.Equal(CalloutParseProblem.None, problem);
            Assert.Equal(4, markers.Count);
            Assert.False(markers[0].HasBox);
            Assert.Equal(20.0, markers[0].X);
            Assert.True(markers[1].HasBox);
            Assert.Equal(CalloutAnchor.TopRight, markers[1].Anchor);
            Assert.Equal(18, markers[1].Radius!.Value);
            Assert.Equal(Color.FromArgb(255, 0, 102, 204), markers[1].Fill!.Value);
            Assert.True(markers[2].HasBox);
            Assert.Equal(Color.FromArgb(255, 227, 179, 65), markers[2].Fill!.Value);
            Assert.True(markers[3].HasBox);
            Assert.Equal(CalloutAnchor.Center, markers[3].Anchor);
        }

        [Theory]
        [InlineData("not json", "InvalidJson")]
        [InlineData("{}", "InvalidJson")]
        [InlineData("[]", "Empty")]
        [InlineData("[{\"x\":10,\"y\":10}]", "BadNumber")]
        [InlineData("[{\"number\":0,\"x\":10,\"y\":10}]", "BadNumber")]
        [InlineData("[{\"number\":1000,\"x\":10,\"y\":10}]", "BadNumber")]
        [InlineData("[{\"number\":1,\"x\":10}]", "BadPosition")]
        [InlineData("[{\"number\":1,\"x\":10,\"y\":10,\"box\":[0,0,10,10]}]", "BadPosition")]
        [InlineData("[{\"number\":1,\"box\":{\"x\":0,\"y\":0,\"width\":0,\"height\":10}}]", "BadPosition")]
        [InlineData("[{\"number\":1,\"x\":10,\"y\":10,\"anchor\":\"center\"}]", "BadAnchor")]
        [InlineData("[{\"number\":1,\"box\":[0,0,10,10],\"anchor\":\"middle\"}]", "BadAnchor")]
        [InlineData("[{\"number\":1,\"x\":10,\"y\":10,\"color\":\"red\"}]", "BadColor")]
        [InlineData("[{\"number\":1,\"x\":10,\"y\":10,\"color\":\"#112233\",\"colour\":\"#112233\"}]", "BadColor")]
        [InlineData("[{\"number\":1,\"x\":10,\"y\":10,\"radius\":3}]", "BadRadius")]
        [InlineData("[{\"number\":1,\"x\":10,\"y\":10,\"radius\":201}]", "BadRadius")]
        public void AnnotateParserRejectsInvalidMarkersWithExactProblem(string json, string expectedProblem)
        {
            Assert.False(PictureAnnotator.TryParseMarkers(json, out _, out CalloutParseProblem actual));
            Assert.Equal(expectedProblem, actual.ToString());
        }

        [Fact]
        public void AnnotateDrawsNumberedBadgesScalesToWidthAndNudgesOverlaps()
        {
            // 1080x600 solid white picture -> scaled to 540x300 with two overlapping markers and one custom gold badge.
            string raw = Save("raw.png", PixelImage.Filled(1080, 600, White));
            string markersJson = "["
                + "{\"number\":1,\"x\":100,\"y\":100},"
                + "{\"number\":2,\"x\":100,\"y\":100},"
                + "{\"number\":3,\"box\":{\"x\":400,\"y\":200,\"width\":200,\"height\":100},\"anchor\":\"center\",\"color\":\"#E3B341\"}"
                + "]";

            AppCommandResponse r = Run(new FakeHost(), "picture", "annotate",
                "--in", raw, "--markers", markersJson, "--width", "540", "--out", "marked.png");

            Assert.Equal(0, r.ExitCode);
            Assert.Equal(540, r.Data!["width"]);
            Assert.Equal(300, r.Data["height"]);
            Assert.Equal(1080, r.Data["sourceWidth"]);
            Assert.Equal(600, r.Data["sourceHeight"]);
            Assert.Equal(true, r.Data["resized"]);
            Assert.Equal(3, r.Data["count"]);

            var placed = (object[])r.Data["markers"];
            Assert.Equal(3, placed.Length);
            var m1 = (Dictionary<string, object>)placed[0];
            var m2 = (Dictionary<string, object>)placed[1];
            var m3 = (Dictionary<string, object>)placed[2];
            int dx = (int)m2["x"] - (int)m1["x"];
            int dy = (int)m2["y"] - (int)m1["y"];
            int rSum = (int)m1["radius"] + (int)m2["radius"];
            Assert.True(dx * dx + dy * dy >= rSum * rSum, "colliding markers were not separated");
            Assert.Equal(250, (int)m3["x"]);
            Assert.Equal(125, (int)m3["y"]);

            PixelImage? output = PictureFiles.Load(Path.Combine(_folder, "marked.png"), out _);
            Assert.NotNull(output);
            Assert.Equal(540, output!.Width);
            Assert.Equal(300, output.Height);
            // The custom gold badge at (250, 125) actually painted non-white pixels onto the white canvas.
            int painted = 0;
            for (int y = 115; y <= 135; y++)
                for (int x = 240; x <= 260; x++)
                    if (output.At(x, y) != White) painted++;
            Assert.True(painted > 100, "expected badge pixels around marker 3, found " + painted);
        }

        [Fact]
        public void AnnotateSupportsMarkersFilePublishWidthOverwriteAndNoPathLeakage()
        {
            string raw = Save("screen.png", PixelImage.Filled(1080, 1080, White));
            string secretMarkers = Path.Combine(_folder, "secret-markers.json");
            File.WriteAllText(secretMarkers, "[{\"number\":12,\"x\":200,\"y\":200}]");

            AppCommandResponse ok = Run(new FakeHost(), "picture", "annotate",
                "--in", raw, "--markers-file", secretMarkers, "--publish-width", "540", "--out", "annotated.png");
            Assert.Equal(0, ok.ExitCode);
            Assert.Equal(false, ok.Data!["resized"]);
            Assert.Equal(1080, ok.Data["width"]);
            var m = (Dictionary<string, object>)((object[])ok.Data["markers"])[0];
            Assert.Equal(26, (int)m["radius"]); // 13 * (1080 / 540)

            // Existing output without --overwrite is refused with exit 11 exists.
            AppCommandResponse exists = Run(new FakeHost(), "picture", "annotate",
                "--in", raw, "--markers-file", secretMarkers, "--out", "annotated.png");
            Assert.Equal(11, exists.ExitCode);
            Assert.Equal(AppCommandReasons.Exists, exists.Reason);

            // With --overwrite it succeeds.
            AppCommandResponse replaced = Run(new FakeHost(), "picture", "annotate",
                "--in", raw, "--markers-file", secretMarkers, "--out", "annotated.png", "--overwrite");
            Assert.Equal(0, replaced.ExitCode);

            // Combining --width and --publish-width is refused.
            AppCommandResponse both = Run(new FakeHost(), "picture", "annotate",
                "--in", raw, "--markers-file", secretMarkers, "--width", "540", "--publish-width", "540", "--out", "bad.png");
            Assert.Equal(10, both.ExitCode);

            // Out-of-bounds marker is refused and writes nothing.
            AppCommandResponse oob = Run(new FakeHost(), "picture", "annotate",
                "--in", raw, "--markers", "[{\"number\":1,\"x\":2000,\"y\":10}]", "--out", "oob.png");
            Assert.Equal(10, oob.ExitCode);
            Assert.False(File.Exists(Path.Combine(_folder, "oob.png")));

            // Missing markers file never echoes the caller path.
            AppCommandResponse missing = Run(new FakeHost(), "picture", "annotate",
                "--in", raw, "--markers-file", "private-missing.json", "--out", "miss.png");
            Assert.Equal(11, missing.ExitCode);
            Assert.DoesNotContain("private-missing.json", missing.Message);

            // Parser enforces oneOf(--markers, --markers-file).
            Assert.Equal(AppCommandLineKind.Refused,
                AppCommandLine.Parse(new[] { "picture", "annotate", "--in", raw, "--out", "x.png" }).Kind);
            Assert.Equal(AppCommandLineKind.Refused,
                AppCommandLine.Parse(new[] { "picture", "annotate", "--in", raw, "--markers", "[]", "--markers-file", secretMarkers, "--out", "x.png" }).Kind);
        }
    }
}
