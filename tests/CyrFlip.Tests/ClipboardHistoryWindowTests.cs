using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Xunit;

namespace CyrFlip.Tests
{
    [Collection(SharedGdiCollection.Name)]
    public class ClipboardHistoryWindowTests
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        [Fact]
        public void KeyboardReachesTheEntireHistoryAndKeepsTheSelectionVisible() => WithWindow((window, service) =>
        {
            int page = Property(window, "PageSize");
            for (int i = 0; i <= page; i++) Key(window, Keys.Down);
            Assert.Equal(page, Field(window, "_cursor"));
            Assert.Equal(1, Field(window, "_firstVisible"));
            Assert.Equal(service.Entries[1].Preview, window.AccessibilityObject.GetChild(2).Description);

            Key(window, Keys.End);
            Assert.Equal(service.Entries.Count - 1, Field(window, "_cursor"));
            Assert.Equal(service.Entries.Count - page, Field(window, "_firstVisible"));
            string selected = service.Entries.Last().Uuid;
            Key(window, Keys.Delete);
            Assert.DoesNotContain(service.Entries, e => e.Uuid == selected);
            Assert.Equal(service.Entries.Count - 1, Field(window, "_cursor"));
            Key(window, Keys.Up);
            Assert.Equal(service.Entries.Count - 2, Field(window, "_cursor"));
            Key(window, Keys.Home);
            Assert.Equal(0, Field(window, "_firstVisible"));
        });

        [Fact]
        public void WheelScrollsAndMouseAndAccessibilityUseTheScrolledRows() => WithWindow((window, service) =>
        {
            if (SystemInformation.MouseWheelScrollLines == 0) return;
            Wheel(window, -60);
            Assert.Equal(0, Field(window, "_firstVisible"));
            Wheel(window, -60);
            int first = Field(window, "_firstVisible");
            Assert.True(first > 0);
            Assert.Equal(service.Entries[first].Preview, window.AccessibilityObject.GetChild(2).Description);
            ClipboardHistoryEntry item = service.Entries[first];
            int header = Property(window, "HeaderHeight");
            // S0089: a right click on the text edits the scrolled row's entry; it no longer pins.
            MouseDown(window, MouseButtons.Right, window.Width / 2, header + 10);
            Assert.Same(item, Editing(window));
            Assert.False(item.IsPinned);
            Key(window, Keys.Escape);
            Assert.Null(Editing(window));

            Wheel(window, -12000);
            Assert.Equal(service.Entries.Count - Property(window, "PageSize"), Field(window, "_firstVisible"));
            window.Height += Property(window, "CellHeight");
            Assert.Equal(service.Entries.Count - Property(window, "PageSize"), Field(window, "_firstVisible"));
            Wheel(window, 12000);
            Assert.Equal(0, Field(window, "_firstVisible"));
        });

        [Fact]
        public void DpiChangeUsesWindowsSuggestedBoundsAndScalesThePaintedSurface() => WithWindow((window, service) =>
        {
            // The OS never sizes a window past MaxWindowTrackSize (screen + borders): a rect
            // written for a tall monitor bottoms out there on a short one. Ask for the largest
            // rect this session accepts; the assertion is that the window took the suggestion.
            int suggestedBottom = Math.Min(1254, SystemInformation.MaxWindowTrackSize.Height);
            var bounds = new WindowInterop.RECT { Left = 100, Top = 100, Right = 616, Bottom = suggestedBottom };
            IntPtr pointer = Marshal.AllocHGlobal(Marshal.SizeOf(bounds));
            try
            {
                Marshal.StructureToPtr(bounds, pointer, false);
                Message message = Message.Create(window.Handle, 0x02E0, (IntPtr)((192 << 16) | 192), pointer);
                typeof(ClipboardHistoryWindow).GetMethod("WndProc", Private)!.Invoke(window, new object[] { message });
                Assert.Equal(new Rectangle(100, 100, 516, suggestedBottom - 100), window.Bounds);
                Assert.Equal(168, Property(window, "CellHeight"));
                // S0075: the header band is 44 logical px so it holds the help button's hit target (Scale(44) at 192 DPI).
                Assert.Equal(88, Property(window, "HeaderHeight"));
                Key(window, Keys.End);
                Assert.Equal(service.Entries.Count - Property(window, "PageSize"), Field(window, "_firstVisible"));
            }
            finally { Marshal.FreeHGlobal(pointer); }
        });

        [Theory]
        [InlineData(96)]
        [InlineData(144)]
        [InlineData(192)]
        public void TextStaysInsideItsColumnAndFootersStayInsideRowsAtEachDpi(int dpi) => WithWindow((window, service) =>
        {
            // Exercise the same metrics reset used on a monitor DPI change.
            typeof(ClipboardHistoryWindow).GetMethod("SetDpi", Private)!.Invoke(window, new object[] { dpi });
            window.Size = new Size(258 * dpi / 96, 577 * dpi / 96);
            int header = Property(window, "HeaderHeight");
            int row = Property(window, "CellHeight");
            int button = Property(window, "CellButtonWidth");
            Assert.Equal(84 * dpi / 96, row);
            using var bitmap = new Bitmap(window.Width, window.Height);
            bitmap.SetResolution(dpi, dpi);
            using (Graphics graphics = Graphics.FromImage(bitmap))
                typeof(ClipboardHistoryWindow).GetMethod("OnPaint", Private, null,
                    new[] { typeof(object), typeof(PaintEventArgs) }, null)!.Invoke(window,
                    new object[] { window, new PaintEventArgs(graphics, window.ClientRectangle) });
            ThemePalette palette = ThemeApply.PaletteOf(window) ?? ThemePalette.Light;
            // Long preview text must never appear in the space reserved for row actions.
            for (int y = header; y < header + row; y++)
                for (int x = window.Width - button; x < window.Width - button + 4 * dpi / 96; x++)
                    Assert.NotEqual(palette.TextMuted.ToArgb(), bitmap.GetPixel(x, y).ToArgb());
            int footerPixels = 0;
            for (int y = header + row - 22 * dpi / 96; y < header + row; y++)
                for (int x = 0; x < window.Width - button; x++)
                    if (bitmap.GetPixel(x, y).ToArgb() == palette.Info.ToArgb()) footerPixels++;
            Assert.True(footerPixels > 0, "timestamp should be visible above the row boundary");
            // Used for local visual verification, only when explicitly requested by the test runner.
            string? output = Environment.GetEnvironmentVariable("CYRFLIP_HISTORY_PREVIEW_DIR");
            if (output != null)
            {
                Directory.CreateDirectory(output);
                bitmap.Save(Path.Combine(output, "clipboard-history-" + dpi + ".png"));
            }
        });

        [Fact]
        public void AnEnlargedProfileWidensTheStripAndKeepsItOnScreen() => WithWindow((window, service) =>
        {
            typeof(ClipboardHistoryWindow).GetMethod("SetDpi", Private)!.Invoke(window, new object[] { 96 });
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            window.Location = new Point(area.Right - window.Width, area.Bottom - window.Height);
            typeof(ClipboardHistoryWindow).GetMethod("OnUiProfileApplied", Private)!
                .Invoke(window, new object[] { new UiMetrics(false, 2.0, 2.0) });
            Assert.True(window.Width >= Math.Min(880, area.Width), "width follows the text enlargement");
            Assert.True(area.Contains(window.Bounds), "the grown strip stays inside the work area");
        });

        [Theory]
        [InlineData(144)]
        [InlineData(192)]
        public void TheCaptionFitsAtTheMinimumWidth(int dpi) => WithWindow((window, service) =>
        {
            typeof(ClipboardHistoryWindow).GetMethod("SetDpi", Private)!.Invoke(window, new object[] { dpi });
            window.Size = window.MinimumSize;
            Font title = (Font)typeof(ClipboardHistoryWindow).GetField("_titleFont", Private)!.GetValue(window)!;
            using var bitmap = new Bitmap(1, 1);
            using Graphics g = Graphics.FromImage(bitmap);
            string caption = Localization.Translate("Русский", "Clipboard") + " (" + service.Entries.Count + ")";
            float needed = g.MeasureString(caption, title, int.MaxValue, ClipboardHistoryWindow.CaptionFormat("Русский")).Width;
            float available = window.ClientSize.Width - Property(window, "HeaderTextLeft") - Property(window, "HeaderTextRight");
            Assert.True(needed <= available, caption + " needs " + needed + " of " + available);
        });

        [Theory]
        [InlineData(216, 96, 173, 296)]
        [InlineData(96, 216, 878, 1498)]
        [InlineData(216, 216, 390, 666)]
        [InlineData(0, 96, 390, 666)]
        public void ASavedSizeKeepsItsLogicalSizeAcrossScales(int savedDpi, int dpi, int width, int height)
            => Assert.Equal(new Size(width, height), ClipboardHistoryWindow.SizeAtDpi(390, 666, savedDpi, dpi));

        [Fact]
        public void CaptionFormatUsesRightToLeftDirectionOnlyForRtlLanguages()
        {
            foreach (string language in Localization.Names)
            {
                StringFormat format = ClipboardHistoryWindow.CaptionFormat(language);
                bool isRtl = (format.FormatFlags & StringFormatFlags.DirectionRightToLeft) != 0;
                Assert.Equal(Localization.IsRightToLeft(language), isRtl);
                Assert.Equal(StringFormatFlags.NoWrap, format.FormatFlags & StringFormatFlags.NoWrap);
                Assert.Equal(StringTrimming.EllipsisCharacter, format.Trimming);
                Assert.Equal(StringAlignment.Near, format.Alignment);
            }
        }

        [Theory]
        [InlineData("العربية")]
        [InlineData("اردو")]
        public void RtlHeaderCaptionPaintsWithRtlParagraphDirection(string language) => WithWindow((window, service) =>
        {
            typeof(ClipboardHistoryWindow).GetMethod("SetDpi", Private)!.Invoke(window, new object[] { 96 });
            window.Size = new Size(260, 360);
            int header = Property(window, "HeaderHeight");
            int textLeft = Property(window, "HeaderTextLeft");
            int marginRight = Scale(window, 50);
            int padShow = Scale(window, 12);
            int padGap = Scale(window, 8);
            using var actual = new Bitmap(window.Width, window.Height);
            actual.SetResolution(96, 96);
            using (Graphics graphics = Graphics.FromImage(actual))
                typeof(ClipboardHistoryWindow).GetMethod("OnPaint", Private, null,
                    new[] { typeof(object), typeof(PaintEventArgs) }, null)!.Invoke(window,
                    new object[] { window, new PaintEventArgs(graphics, window.ClientRectangle) });

            ThemePalette palette = ThemeApply.PaletteOf(window) ?? ThemePalette.Light;
            AppConfig config = (AppConfig)typeof(ClipboardHistoryWindow).GetField("_config", Private)!.GetValue(window)!;
            Font title = (Font)typeof(ClipboardHistoryWindow).GetField("_titleFont", Private)!.GetValue(window)!;
            Font hotkeyFont = (Font)typeof(ClipboardHistoryWindow).GetField("_hotkeyFont", Private)!.GetValue(window)!;
            string caption = Localization.Translate(language, "Clipboard") + " (" + service.Entries.Count + ")";
            using var expectedBitmap = new Bitmap(window.Width, window.Height);
            using var brokenBitmap = new Bitmap(window.Width, window.Height);
            expectedBitmap.SetResolution(96, 96);
            brokenBitmap.SetResolution(96, 96);
            using var rtlFormat = new StringFormat { Alignment = StringAlignment.Near, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.DirectionRightToLeft };
            using var ltrFormat = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };

            void PaintCaption(Bitmap target, StringFormat format)
            {
                using Graphics g = Graphics.FromImage(target);
                g.Clear(palette.SurfaceRaised);
                using var headerBrush = new SolidBrush(palette.SurfaceSunken);
                using var fg = new SolidBrush(palette.Accent);
                g.FillRectangle(headerBrush, new Rectangle(0, 0, window.ClientSize.Width, header));
                float available = Math.Max(1, window.ClientSize.Width - textLeft - marginRight);
                float hotkeyWidth = g.MeasureString(config.ClipboardHistoryHotkey, hotkeyFont).Width;
                float captionWidth = g.MeasureString(caption, title, int.MaxValue, format).Width;
                bool showHotkey = captionWidth + hotkeyWidth + padShow <= available;
                float captionBoxWidth = showHotkey ? available - hotkeyWidth - padGap : available;
                float captionLeft = marginRight + (showHotkey ? hotkeyWidth + padGap : 0);
                g.DrawString(caption, title, fg,
                    new RectangleF(captionLeft, (header - title.GetHeight(g)) / 2,
                        captionBoxWidth, title.GetHeight(g)), format);
            }

            PaintCaption(expectedBitmap, rtlFormat);
            PaintCaption(brokenBitmap, ltrFormat);

            int left;
            using (Graphics g = Graphics.FromImage(actual))
            {
                float available = Math.Max(1, window.ClientSize.Width - textLeft - marginRight);
                float hotkeyWidth = g.MeasureString(config.ClipboardHistoryHotkey, hotkeyFont).Width;
                float captionWidth = g.MeasureString(caption, title, int.MaxValue, rtlFormat).Width;
                bool showHotkey = captionWidth + hotkeyWidth + padShow <= available;
                left = marginRight + (showHotkey ? (int)Math.Ceiling(hotkeyWidth + padGap) : 0);
            }
            int right = Math.Max(left + 1, window.ClientSize.Width - textLeft);
            int accentPixels = 0;
            int brokenDiffs = 0;
            for (int y = 0; y < header; y++)
            {
                for (int x = left; x < right; x++)
                {
                    int actualPx = actual.GetPixel(x, y).ToArgb();
                    int expectedPx = expectedBitmap.GetPixel(x, y).ToArgb();
                    int brokenPx = brokenBitmap.GetPixel(x, y).ToArgb();
                    Assert.Equal(expectedPx, actualPx);
                    if (actualPx == palette.Accent.ToArgb()) accentPixels++;
                    if (actualPx != brokenPx) brokenDiffs++;
                }
            }
            Assert.True(accentPixels > 0, "header caption should paint accent pixels");
            Assert.True(brokenDiffs > 0, "RTL caption rendering must differ from the broken LTR rendering");
        }, language);

        [Theory]
        [InlineData("العربية")]
        [InlineData("اردو")]
        public void RtlStripNeverSetsLayoutRtlMirroringAndMirrorsHitZones(string language) => WithWindow((window, service) =>
        {
            const int GwlExStyle = -20;
            const int WsExLayoutRtl = 0x00400000;
            Assert.Equal(RightToLeft.Yes, window.RightToLeft);
            Assert.False(window.RightToLeftLayout);
            Assert.Equal(0, WindowInterop.GetWindowLong(window.Handle, GwlExStyle) & WsExLayoutRtl);

            // Accessible child order: 0=Search, 1=Close, 2=Pin, 3=Delete, 4=Edit.
            Point search = window.PointToClient(window.AccessibilityObject.GetChild(0).Bounds.Location);
            Point close = window.PointToClient(window.AccessibilityObject.GetChild(1).Bounds.Location);
            Point pin = window.PointToClient(window.AccessibilityObject.GetChild(2).Bounds.Location);
            Point edit = window.PointToClient(window.AccessibilityObject.GetChild(4).Bounds.Location);
            Assert.True(search.X > close.X, "search button sits at the right edge in RTL");
            Assert.True(close.X > window.ClientSize.Width / 2, "close button sits beside search on the right in RTL");
            Assert.Equal(0, pin.X);
            Assert.Equal(Property(window, "CellButtonWidth"), edit.X);

            // Live language switch back to LTR and back to RTL keeps WS_EX_LAYOUTRTL clear.
            AppConfig config = (AppConfig)typeof(ClipboardHistoryWindow).GetField("_config", Private)!.GetValue(window)!;
            config.UiLanguage = "English";
            window.ApplyLanguage();
            Assert.Equal(RightToLeft.No, window.RightToLeft);
            Assert.False(window.RightToLeftLayout);
            Assert.Equal(0, WindowInterop.GetWindowLong(window.Handle, GwlExStyle) & WsExLayoutRtl);

            config.UiLanguage = language;
            window.ApplyLanguage();
            Assert.Equal(RightToLeft.Yes, window.RightToLeft);
            Assert.False(window.RightToLeftLayout);
            Assert.Equal(0, WindowInterop.GetWindowLong(window.Handle, GwlExStyle) & WsExLayoutRtl);
        }, language);

        [Fact]
        public void TheCaptionNamesTheWindowClipboard() => WithWindow((window, service) =>
        {
            Assert.Equal(Localization.Translate("Русский", "Clipboard"), window.Text);
            Assert.Equal("Буфер обмена", window.Text);
        });

        [Fact]
        public void RightClickEditsTheWholeTextAndEscapeDiscards() => WithWindow((window, service) =>
        {
            ClipboardHistoryEntry item = service.Entries[0];
            string original = item.Text;
            MouseDown(window, MouseButtons.Right, Scale(window, 40), Property(window, "HeaderHeight") + 10);
            Assert.Same(item, Editing(window));
            Assert.Equal(original, Editor(window).Text);   // the stored text, not the painted preview
            Assert.Equal(ClipboardHistoryService.MaxTextChars, Editor(window).MaxLength);

            Editor(window).Text = "discarded";
            Key(window, Keys.Escape);

            Assert.Null(Editing(window));
            Assert.Same(item, service.Entries[0]);
            Assert.Equal(original, item.Text);
        });

        [Fact]
        public void EnterSavesTheEditAndEveryOtherKeyIsTheEditors() => WithWindow((window, service) =>
        {
            int count = service.Entries.Count;
            ClipboardHistoryEntry item = service.Entries[0];
            Key(window, Keys.Down);
            Key(window, Keys.F2);
            Assert.Same(item, Editing(window));

            // While editing, Delete is the editor's key: the entry stays.
            object[] args = { new Message(), Keys.Delete };
            Assert.False((bool)typeof(ClipboardHistoryWindow).GetMethod("ProcessCmdKey", Private)!.Invoke(window, args)!);
            Assert.Contains(item, service.Entries);

            Editor(window).Text = "corrected text";
            Key(window, Keys.Enter);

            Assert.Null(Editing(window));
            Assert.Equal(count, service.Entries.Count);
            Assert.DoesNotContain(item, service.Entries);
            ClipboardHistoryEntry edited = service.Entries.Single(e => e.Text == "corrected text");
            Assert.Equal(ClipboardHistoryService.Hash("corrected text"), edited.Uuid);
            Assert.Equal(item.CreatedAt, edited.CreatedAt);
        });

        [Fact]
        public void AClickOutsideTheEditorSavesAndDoesNothingElse() => WithWindow((window, service) =>
        {
            int header = Property(window, "HeaderHeight"), row = Property(window, "CellHeight");
            ClipboardHistoryEntry item = service.Entries[0];
            ClipboardHistoryEntry bystander = service.Entries[2];
            MouseDown(window, MouseButtons.Right, Scale(window, 40), header + 10);
            Editor(window).Text = "saved by the click";

            // A left click on row 2's delete glyph: without the edit it would delete that row.
            int x = window.ClientSize.Width - Property(window, "CellButtonWidth") / 2;
            int y = header + 2 * row + row - 6;
            Message click = Message.Create(window.Handle, 0x0201, IntPtr.Zero, (IntPtr)((y << 16) | (x & 0xffff)));
            typeof(ClipboardHistoryWindow).GetMethod("WndProc", Private)!.Invoke(window, new object[] { click });

            Assert.Null(Editing(window));
            Assert.Contains(bystander, service.Entries);
            Assert.DoesNotContain(item, service.Entries);
            Assert.Contains(service.Entries, e => e.Text == "saved by the click");
        });

        [Theory]
        [InlineData("alpha beta", 8, 6)]
        [InlineData("alpha beta", 5, 5)]
        [InlineData("cyrflip.exe", 9, 8)]
        [InlineData("abcdefghij", 4, 4)]
        [InlineData("short", 5, 5)]
        public void TheFirstLineEndsAtAWordBoundary(string text, int fits, int expected)
            => Assert.Equal(expected, ClipboardHistoryWindow.WordBreak(text, fits));

        [Fact]
        public void AOneLineEntryGetsALowerCellThatStillAnswersItsButtons() => WithWindow((window, service) =>
        {
            service.Import(new[] { new ExchangeClipboardItem { Uuid = ClipboardHistoryService.Hash("ok"), Text = "ok",
                CopiedAtUtc = DateTime.UtcNow.AddMinutes(1), SourceApp = "Code" } });
            ClipboardHistoryEntry item = service.Entries[0];
            Rectangle first = window.AccessibilityObject.GetChild(2).Bounds, second = window.AccessibilityObject.GetChild(5).Bounds;
            Assert.True(second.Top - first.Top < Property(window, "CellHeight"));
            MouseDown(window, MouseButtons.Left, window.ClientSize.Width - 4,
                Property(window, "HeaderHeight") + Property(window, "ShortCellHeight") - 4);
            Assert.DoesNotContain(item, service.Entries);
        });

        [Fact]
        public void PausingMovesTheRowsBelowABanner() => WithWindow((window, service) =>
        {
            int top = window.AccessibilityObject.GetChild(2).Bounds.Top;
            service.SetPaused(true);
            Assert.Equal(top + Property(window, "BannerHeight"), window.AccessibilityObject.GetChild(2).Bounds.Top);
            Assert.Equal("Запись на паузе", window.AccessibleDescription);
        }, "Русский", enabled: true);

        [Fact]
        public void TheHelpButtonNeverTakesTheStripsFocus() => WithWindow((window, service) =>
        {
            ContextHelpUi.Attach(window);
            Button help = window.Controls.OfType<Button>().Single(b => b.Name == "contextHelp");

            Assert.False(help.TabStop);
            Assert.False((bool)typeof(Control).GetMethod("GetStyle", Private)!.Invoke(help, new object[] { ControlStyles.Selectable })!);
        });

        private static ClipboardHistoryEntry? Editing(ClipboardHistoryWindow window)
            => (ClipboardHistoryEntry?)typeof(ClipboardHistoryWindow).GetField("_editing", Private)!.GetValue(window);
        private static TextBox Editor(ClipboardHistoryWindow window)
            => (TextBox)typeof(ClipboardHistoryWindow).GetField("_editor", Private)!.GetValue(window)!;
        private static int Scale(ClipboardHistoryWindow window, int pixels)
            => (int)typeof(ClipboardHistoryWindow).GetMethod("Scale", Private, null, new[] { typeof(int) }, null)!.Invoke(window, new object[] { pixels })!;
        private static void MouseDown(ClipboardHistoryWindow window, MouseButtons button, int x, int y)
            => typeof(ClipboardHistoryWindow).GetMethod("OnMouseDown", Private, null, new[] { typeof(object), typeof(MouseEventArgs) }, null)!.Invoke(window,
                new object?[] { window, new MouseEventArgs(button, 1, x, y, 0) });

        private static int Property(ClipboardHistoryWindow window, string name)
            => (int)typeof(ClipboardHistoryWindow).GetProperty(name, Private)!.GetValue(window)!;
        private static int Field(ClipboardHistoryWindow window, string name)
            => (int)typeof(ClipboardHistoryWindow).GetField(name, Private)!.GetValue(window)!;
        private static void Key(ClipboardHistoryWindow window, Keys key)
        {
            object[] args = { new Message(), key };
            Assert.True((bool)typeof(ClipboardHistoryWindow).GetMethod("ProcessCmdKey", Private)!.Invoke(window, args)!);
        }
        private static void Wheel(ClipboardHistoryWindow window, int delta)
            => typeof(ClipboardHistoryWindow).GetMethod("OnMouseWheel", Private)!.Invoke(window,
                new object[] { new MouseEventArgs(MouseButtons.None, 0, 100, 100, delta) });

        private static void WithWindow(Action<ClipboardHistoryWindow, ClipboardHistoryService> body, string uiLanguage = "Русский", bool enabled = false)
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                string dir = Path.Combine(Path.GetTempPath(), "CyrFlipTests", Guid.NewGuid().ToString("N"));
                try
                {
                    using var service = new ClipboardHistoryService(false, false, dir);
                    service.Import(Enumerable.Range(0, 20).Select(i =>
                    {
                        string text = @"P:\WINDOWS\FileDo\PLAN\SP-0125 very long preview with more text " + i;
                        return new ExchangeClipboardItem { Uuid = ClipboardHistoryService.Hash(text), Text = text,
                            CopiedAtUtc = DateTime.UtcNow.AddMinutes(-i), SourceApp = "Code" };
                    }).ToArray());
                    using var window = new ClipboardHistoryWindow(service,
                        new AppConfig { UiLanguage = uiLanguage, EnableClipboardHistory = enabled, ClipboardHistoryWidth = 258, ClipboardHistoryHeight = 577 }, () => { });
                    IntPtr handle = window.Handle;
                    body(window, service);
                }
                catch (Exception ex) { failure = ex; }
                finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) throw new Exception("UI-thread failure", failure);
        }
    }
}
