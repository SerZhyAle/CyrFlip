using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CyrFlip;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>
    /// <c>window audit-layout</c> (ticket CYRFLP-0231): the five checks over control trees and pictures built here, with a
    /// measurer of ten pixels a character. No window, no screen, no font of the machine.
    /// </summary>
    public sealed class AppCommandsWindowAuditTests : IDisposable
    {
        private const int Black = unchecked((int)0xFF000000);
        private const int White = unchecked((int)0xFFFFFFFF);
        private const int PaleGray = unchecked((int)0xFFBEBEBE);

        private readonly string _folder = Path.Combine(Path.GetTempPath(), "cyrflip-audit-" + Guid.NewGuid().ToString("N"));

        public AppCommandsWindowAuditTests() => Directory.CreateDirectory(_folder);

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

        private static AuditElement El(string kind, string name, int x, int y, int width, int height)
            => new AuditElement(kind, name, new Rectangle(x, y, width, height));

        private static readonly AuditFont OwnFont = new AuditFont("Any", -20, 400, false, exact: true);
        private static readonly AuditFont GuessedFont = new AuditFont("Any", -20, 400, false, exact: false);

        /// <summary>Ten pixels a character, lines of twenty, words wrapped greedily.</summary>
        private static Size Measure(string text, AuditFont font, int width)
        {
            if (width <= 0) return new Size(text.Length * 10, 20);
            int line = 0, widest = 0, lines = 1;
            foreach (string word in text.Split(' '))
            {
                int w = word.Length * 10;
                if (line > 0 && line + 10 + w > width) { lines++; line = 0; }
                line += (line > 0 ? 10 : 0) + w;
                widest = Math.Max(widest, line);
            }
            return new Size(widest, lines * 20);
        }

        private sealed class FakeHost : IWindowAuditCommandHost
        {
            public readonly List<AuditElement> Elements = new List<AuditElement>();
            public PixelImage? Picture = PixelImage.Filled(600, 400, White);
            public bool Elevated, Minimized;
            public bool RightToLeft;

            public ScreenshotSaver Saver { get; } = new ScreenshotSaver();

            public IReadOnlyList<DesktopWindowInfo> VisibleWindows()
                => new[] { new DesktopWindowInfo((IntPtr)1, 10, "Demo window", "demo", 0, 0, 600, 400, Minimized, 1, true) };

            public bool IsWindowReady(IntPtr window) => true;
            public bool IsWindowElevated(IntPtr window) => Elevated;
            public WindowReadResult ReadWindow(IntPtr window, CancellationToken token)
                => WindowReadResult.Ok(Array.Empty<WindowControlInfo>());
            public long ElapsedMs() => 0;
            public Task DelayAsync(int milliseconds, CancellationToken token) => Task.CompletedTask;

            public LayoutReadResult ReadLayout(IntPtr window, CancellationToken token)
                => LayoutReadResult.Ok(new LayoutSnapshot(new Rectangle(0, 0, 600, 400), 1, RightToLeft, Elements, false));

            public AuditPicture? WindowPicture(IntPtr window)
                => Picture == null ? null : new AuditPicture(Picture, Point.Empty, AuditPicture.FromWindow);

            public Size Measure(string text, AuditFont font, int width) => AppCommandsWindowAuditTests.Measure(text, font, width);

            /// <summary>Adds a control and everything already placed under it, in reading order.</summary>
            public AuditElement Add(AuditElement element)
            {
                void Walk(AuditElement e)
                {
                    Elements.Add(e);
                    foreach (AuditElement child in e.Children) Walk(child);
                }
                Walk(element);
                return element;
            }
        }

        private AppCommandResponse Run(FakeHost host, params string[] extra)
            => AppCommandsWindowAudit.Run(
                Inv(new[] { "window", "audit-layout", "--window-title", "Demo" }.Concat(extra).ToArray()),
                _folder, host, T, CancellationToken.None);

        private static List<Dictionary<string, object>> Findings(AppCommandResponse response)
            => ((object[])response.Data!["findings"]).Cast<Dictionary<string, object>>().ToList();

        private static string[] Rules(AppCommandResponse response)
            => Findings(response).Select(f => (string)f["rule"]).ToArray();

        private static void Fill(PixelImage picture, int colour, Rectangle area)
        {
            for (int y = area.Top; y < area.Bottom; y++)
                for (int x = area.Left; x < area.Right; x++)
                    picture.Argb[y * picture.Width + x] = colour;
        }

        /// <summary>Upright strokes standing for letters across the given box.</summary>
        private static void Letters(PixelImage picture, int colour, Rectangle box)
        {
            for (int x = box.Left; x < box.Right; x += 4) Fill(picture, colour, new Rectangle(x, box.Top, 2, box.Height));
            Fill(picture, colour, new Rectangle(box.Right - 2, box.Top, 2, box.Height));
        }

        // ------------------------------------------------------------------ the manifest and the options

        [Fact]
        public void TheAuditOnlyLooksAndRunsInTheCallersProcess()
        {
            AppCommandSpec spec = AppCommandManifest.Shipped.Find("window audit-layout")!;
            Assert.Equal("never", spec.Forward);
            Assert.Equal("oneshot", spec.ColdStart);
            Assert.Equal("done", spec.Wait);
            Assert.Equal("reads-user-data", spec.Risk);
            Assert.Null(spec.RemoteConfirm);
            Assert.Equal("1.16", spec.Since);
            Assert.True(AppCommandsLooking.IsLookingVerb("window audit-layout"));
        }

        [Fact]
        public void ThreeChecksRunByDefaultAndAllAsksForFive()
        {
            var host = new FakeHost();
            Assert.Equal(new[] { "clipped", "overlap", "names" }, (string[])Run(host).Data!["checks"]);
            Assert.Equal(LayoutAuditNames.Checks, (string[])Run(host, "--checks", "all").Data!["checks"]);
            Assert.Equal(new[] { "names", "contrast" }, (string[])Run(host, "--checks", "contrast,names").Data!["checks"]);
        }

        [Theory]
        [InlineData("--checks", "colour")]
        [InlineData("--checks", ",")]
        [InlineData("--skip", "everything")]
        [InlineData("--skip", "all")]
        public void AnUnknownCheckOrRuleIsRefused(string option, string value)
        {
            AppCommandResponse response = Run(new FakeHost(), option, value);
            Assert.Equal(AppCommandExit.Usage, response.ExitCode);
            Assert.Equal(AppCommandReasons.BadArgument, response.Reason);
        }

        [Fact]
        public void AMinimizedOrElevatedWindowIsRefusedAsWindowReadRefusesIt()
        {
            Assert.Equal(AppCommandExit.NotReady, Run(new FakeHost { Minimized = true }).ExitCode);
            Assert.Equal(AppCommandExit.Permission, Run(new FakeHost { Elevated = true }).ExitCode);
        }

        [Fact]
        public void ACleanWindowPasses()
        {
            var host = new FakeHost();
            AuditElement button = El("button", "Save", 10, 10, 80, 26);
            button.Caption = "Save";
            button.Font = OwnFont;
            host.Add(button);
            AppCommandResponse response = Run(host);
            Assert.Equal(0, response.ExitCode);
            Assert.True((bool)response.Data!["pass"]);
            Assert.Empty(Findings(response));
        }

        // ------------------------------------------------------------------ clipped

        [Fact]
        public void ACaptionWiderThanItsNativeButtonIsFoundWithBothWidths()
        {
            var host = new FakeHost();
            AuditElement cut = El("button", "Assign shortcut", 10, 10, 60, 26);
            cut.Caption = "Assign shortcut";
            cut.Font = OwnFont;
            host.Add(cut);

            Dictionary<string, object> finding = Assert.Single(Findings(Run(host, "--checks", "clipped")));
            Assert.Equal("caption-too-long", finding["rule"]);
            Assert.Equal("Assign shortcut", finding["name"]);
            Assert.Equal(150, finding["needPx"]);
            Assert.Equal(54, finding["havePx"]);
        }

        [Fact]
        public void TextDrawnBelowFullSizeIsMeasuredAtTheSizeItIsDrawn()
        {
            var host = new FakeHost { Picture = null };
            // Three quarters of the measured size: 15-pixel lines instead of 20.
            foreach ((string name, int y) in new[] { ("Cancel", 10), ("Assign", 40) })
            {
                AuditElement label = El("text", name, 10, y, 45, 15);
                label.Font = GuessedFont;
                host.Add(label);
            }
            AuditElement cut = El("text", "A far longer caption", 10, 70, 60, 15);
            cut.Font = GuessedFont;
            host.Add(cut);

            Dictionary<string, object> finding = Assert.Single(Findings(Run(host, "--checks", "clipped")));
            Assert.Equal("A far longer caption", finding["name"]);
            Assert.Equal(150, finding["needPx"]);
        }

        [Fact]
        public void AWrappingCheckboxWithRoomForTwoLinesIsNotCut()
        {
            var host = new FakeHost();
            AuditElement box = El("checkbox", "Remember the layout", 10, 10, 130, 44);
            box.Caption = "Remember the layout";
            box.Font = OwnFont;
            box.Wraps = true;
            host.Add(box);
            Assert.Empty(Findings(Run(host, "--checks", "clipped")));
        }

        [Fact]
        public void ACaptionTheControlTrimsItselfIsCountedNotReported()
        {
            var host = new FakeHost();
            AuditElement label = El("text", "A rather long label", 10, 10, 60, 20);
            label.Caption = "A rather long label";
            label.Font = OwnFont;
            label.TrimsCaption = true;
            host.Add(label);
            AppCommandResponse response = Run(host, "--checks", "clipped");
            Assert.Empty(Findings(response));
            Assert.Equal(1, response.Data!["shortened"]);
        }

        [Fact]
        public void ACaptionEndingInAnEllipsisInThePictureWasShortenedOnPurpose()
        {
            var host = new FakeHost();
            AuditElement label = El("text", "Trimmed on purpose here", 100, 100, 100, 20);
            label.Font = GuessedFont;
            host.Add(label);
            Letters(host.Picture!, Black, new Rectangle(100, 104, 70, 12));
            foreach (int x in new[] { 176, 181, 186 }) Fill(host.Picture!, Black, new Rectangle(x, 114, 2, 2));

            AppCommandResponse response = Run(host, "--checks", "clipped");
            Assert.Empty(Findings(response));
            Assert.Equal(1, response.Data!["shortened"]);
        }

        [Fact]
        public void ATextElementPastItsControlIsFoundOnce()
        {
            var host = new FakeHost();
            AuditElement button = El("button", "Assign shortcut", 10, 10, 90, 46);
            button.Add(El("text", "Assign shortcut", 14, 19, 142, 28));
            host.Add(button);

            Dictionary<string, object> finding = Assert.Single(Findings(Run(host, "--checks", "clipped")));
            Assert.Equal("text-past-control", finding["rule"]);
            Assert.Equal("button", finding["kind"]);
            Assert.Equal(142, finding["needPx"]);
            Assert.Equal(90, finding["havePx"]);
        }

        [Fact]
        public void ATextSizedToItsCaptionButDrawnShortIsCutAndASlotItIsAlignedInIsNot()
        {
            var host = new FakeHost();
            AuditElement cut = El("text", "Ctrl+Shift+F12", 100, 100, 144, 20);
            cut.Font = GuessedFont;
            host.Add(cut);
            Letters(host.Picture!, Black, new Rectangle(101, 104, 115, 12));
            AuditElement aligned = El("text", "Short words here", 100, 200, 190, 20);
            aligned.Font = GuessedFont;
            host.Add(aligned);
            Letters(host.Picture!, Black, new Rectangle(101, 204, 158, 12));

            Dictionary<string, object> finding = Assert.Single(Findings(Run(host, "--checks", "clipped")));
            Assert.Equal("text-cut", finding["rule"]);
            Assert.Equal("Ctrl+Shift+F12", finding["name"]);
        }

        [Fact]
        public void ASingleGlyphNarrowerThanItsBoxIsNotCut()
        {
            var host = new FakeHost();
            AuditElement glyph = El("text", "\u25B4", 100, 100, 10, 20);
            glyph.Font = GuessedFont;
            host.Add(glyph);
            Letters(host.Picture!, Black, new Rectangle(103, 108, 4, 4));

            Assert.Empty(Findings(Run(host, "--checks", "clipped")));
        }

        [Fact]
        public void WithoutAPictureTheRunSaysWhatItCouldNotCheckAndDoesNotPass()
        {
            var host = new FakeHost { Picture = null };
            AppCommandResponse response = Run(host, "--checks", "clipped,contrast");
            Assert.False((bool)response.Data!["pass"]);
            Assert.Equal(2, ((string[])response.Data!["notChecked"]).Length);
        }

        // ------------------------------------------------------------------ overlap

        [Fact]
        public void TwoControlsOverOneAnotherAreFoundAndAHintOverAnEditIsNot()
        {
            var host = new FakeHost();
            host.Add(El("button", "One", 10, 10, 100, 26));
            host.Add(El("button", "Two", 90, 22, 100, 26));
            host.Add(El("edit", "Search", 10, 100, 200, 30));
            host.Add(El("text", "Search", 14, 104, 60, 20));

            Dictionary<string, object> finding = Assert.Single(Findings(Run(host, "--checks", "overlap")));
            Assert.Equal("controls-overlap", finding["rule"]);
            Assert.Equal("Two", finding["name"]);
            Assert.Equal("One", finding["otherName"]);
            Assert.Equal(20, finding["width"]);
        }

        [Fact]
        public void AControlPastItsGroupOrTheWindowIsFoundAndAScrolledOneIsNot()
        {
            var host = new FakeHost();
            AuditElement group = El("group", "Group", 10, 100, 200, 70);
            group.Add(El("button", "Sticks out", 150, 120, 120, 26));
            host.Add(group);
            host.Add(El("button", "Outside window", 560, 300, 80, 26));
            AuditElement list = El("pane", "Scroller", 300, 10, 200, 100);
            list.Scrolls = true;
            list.Add(El("button", "Below the view", 310, 95, 80, 40));
            host.Add(list);

            AppCommandResponse response = Run(host, "--checks", "overlap");
            Assert.Equal(new[] { "outside-container", "outside-window" }, Rules(response));
        }

        [Fact]
        public void AButtonCutAtTheRightEdgeIsFoundInAVerticalScrollerAndInAList()
        {
            var host = new FakeHost();
            AuditElement body = El("pane", "Body", 0, 0, 600, 200);
            body.ScrollsDown = true;
            body.Add(El("button", "In the scroller", 560, 20, 90, 26));
            host.Add(body);
            AuditElement list = El("list", "Rows", 0, 220, 600, 100);
            list.Add(El("button", "In the list", 560, 240, 90, 26));
            host.Add(list);

            AppCommandResponse response = Run(host, "--checks", "overlap");
            Assert.Equal(new[] { "outside-window", "outside-window" }, Rules(response));
        }

        [Fact]
        public void WhatANativeParentCutsAwayOverlapsNothing()
        {
            var host = new FakeHost();
            AuditElement group = El("group", "Group", 10, 100, 200, 70);
            group.ClipsChildren = true;
            group.Add(El("button", "Sticks out", 150, 120, 120, 26));
            host.Add(group);
            host.Add(El("combobox", "Beside", 215, 115, 60, 26));

            Assert.Equal(new[] { "outside-container" }, Rules(Run(host, "--checks", "overlap")));
        }

        // ------------------------------------------------------------------ names

        [Fact]
        public void AnInteractiveControlWithNoNameIsFoundAndAComboBoxesOwnPartIsNot()
        {
            var host = new FakeHost();
            host.Add(El("button", "", 10, 10, 40, 26));
            AuditElement combo = El("combobox", "Size", 10, 50, 100, 26);
            combo.Add(El("button", "", 90, 52, 18, 22));
            host.Add(combo);
            host.Add(El("image", "", 10, 90, 16, 16));

            Dictionary<string, object> finding = Assert.Single(Findings(Run(host, "--checks", "names")));
            Assert.Equal("unnamed-control", finding["rule"]);
            Assert.Equal("", finding["name"]);
            Assert.Equal(40, finding["width"]);
        }

        // ------------------------------------------------------------------ keyboard order

        private static AuditElement Stop(string name, int x, int y)
        {
            AuditElement e = El("button", name, x, y, 80, 26);
            e.Focusable = true;
            return e;
        }

        [Fact]
        public void ARightOrderThatBeginsInTheMiddleOfTheCycleIsNotAFault()
        {
            var host = new FakeHost();
            // A navigation column, the content beside it, and the search box above both reported last.
            host.Add(Stop("Nav one", 0, 60));
            host.Add(Stop("Nav two", 0, 300));
            host.Add(Stop("Content one", 200, 60));
            host.Add(Stop("Content two", 200, 200));
            host.Add(Stop("Search", 0, 10));
            Assert.Empty(Findings(Run(host, "--checks", "keyboard")));
        }

        [Fact]
        public void AnOrderThatGoesBackTwiceIsReportedAtTheShorterJump()
        {
            var host = new FakeHost();
            host.Add(Stop("First", 10, 10));
            host.Add(Stop("Last", 10, 300));
            host.Add(Stop("Middle", 10, 200));

            Dictionary<string, object> finding = Assert.Single(Findings(Run(host, "--checks", "keyboard")));
            Assert.Equal("order-jumps-back", finding["rule"]);
            Assert.Equal("Middle", finding["name"]);
            Assert.Equal("Last", finding["otherName"]);
        }

        // ------------------------------------------------------------------ contrast

        [Fact]
        public void PaleTextIsBelowTheNormAndDarkOrDisabledTextIsNotReported()
        {
            var host = new FakeHost();
            host.Add(El("text", "Pale", 10, 10, 100, 20));
            Letters(host.Picture!, PaleGray, new Rectangle(12, 14, 60, 12));
            host.Add(El("text", "Dark", 10, 50, 100, 20));
            Letters(host.Picture!, Black, new Rectangle(12, 54, 60, 12));
            AuditElement off = El("text", "Disabled", 10, 90, 100, 20);
            off.Enabled = false;
            host.Add(off);
            Letters(host.Picture!, PaleGray, new Rectangle(12, 94, 60, 12));

            Dictionary<string, object> finding = Assert.Single(Findings(Run(host, "--checks", "contrast")));
            Assert.Equal("low-contrast", finding["rule"]);
            Assert.Equal("Pale", finding["name"]);
            Assert.Equal(4.5, finding["required"]);
            Assert.InRange((double)finding["ratio"], 1.5, 2.2);
        }

        [Fact]
        public void TheContrastOfBlackOnWhiteIsTwentyOne()
            => Assert.Equal(21.0, LayoutAuditPixels.ContrastRatio(Black, White), 1);

        // ------------------------------------------------------------------ pixels and text

        [Fact]
        public void LettersAreNotTakenForAnEllipsisOnEitherSide()
        {
            PixelImage picture = PixelImage.Filled(120, 20, White);
            Letters(picture, Black, new Rectangle(4, 4, 100, 12));
            Assert.False(LayoutAuditPixels.EndsWithEllipsis(picture, new Rectangle(0, 0, 120, 20)));

            PixelImage rightToLeft = PixelImage.Filled(120, 20, White);
            foreach (int x in new[] { 4, 9, 14 }) Fill(rightToLeft, Black, new Rectangle(x, 14, 2, 2));
            Letters(rightToLeft, Black, new Rectangle(22, 4, 80, 12));
            Assert.True(LayoutAuditPixels.EndsWithEllipsis(rightToLeft, new Rectangle(0, 0, 120, 20)));
        }

        [Theory]
        [InlineData("&File", "File")]
        [InlineData("Save && close", "Save & close")]
        [InlineData("Plain", "Plain")]
        public void AMnemonicAmpersandIsNotPartOfTheCaption(string text, string drawn)
            => Assert.Equal(drawn, LayoutAuditReader.StripMnemonic(text));

        // ------------------------------------------------------------------ skip and the marked picture

        [Fact]
        public void ASkippedRuleIsLeftOutAndNamed()
        {
            var host = new FakeHost();
            host.Add(El("button", "", 10, 10, 40, 26));
            AppCommandResponse response = Run(host, "--skip", "unnamed-control");
            Assert.Empty(Findings(response));
            Assert.Equal(new[] { "unnamed-control" }, (string[])response.Data!["skipped"]);
        }

        [Fact]
        public void TheMarkedPictureBoxesEachFinding()
        {
            var host = new FakeHost();
            host.Add(El("button", "", 100, 100, 60, 26));
            string path = Path.Combine(_folder, "marked.png");

            AppCommandResponse response = Run(host, "--out", path);
            Assert.Equal(0, response.ExitCode);
            using var written = new Bitmap(path);
            Color edge = written.GetPixel(98, 112);
            Assert.True(edge.R > 150 && edge.G < 60 && edge.B < 60, "no box at the control's left edge: " + edge);
            Assert.Equal(Color.White.ToArgb(), written.GetPixel(130, 112).ToArgb());
        }
    }
}
