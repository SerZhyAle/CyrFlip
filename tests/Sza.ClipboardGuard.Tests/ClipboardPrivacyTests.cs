using System;
using System.Linq;
using System.Text;
using Sza.ClipboardGuard;
using Xunit;

namespace Sza.ClipboardGuard.Tests
{
    public sealed class ClipboardPrivacyTests
    {
        private static readonly ClipboardFormatIds Ids = FakeClipboard.TestFormats;

        [Fact]
        public void Writer_secret_sets_all_four_markers_to_dword0()
        {
            var clip = new FakeClipboard();
            ClipboardOperationResult res = ClipboardExchangeWriter.WriteSecretText(clip, "hunter2", 0x0409, Ids);

            Assert.True(res.Succeeded);
            Assert.Equal(1, clip.Empties);
            Assert.Equal(BitConverter.GetBytes(0u), clip.GetWritten(Ids.ExcludeFromMonitor));
            Assert.Equal(BitConverter.GetBytes(0u), clip.GetWritten(Ids.ViewerIgnore));
            Assert.Equal(BitConverter.GetBytes(0u), clip.GetWritten(Ids.CanIncludeInHistory));
            Assert.Equal(BitConverter.GetBytes(0u), clip.GetWritten(Ids.CanUploadToCloud));
            Assert.Equal(BitConverter.GetBytes(0x0409u), clip.GetWritten(ClipboardFormats.CfLocale));
        }

        [Fact]
        public void Writer_transient_local_sets_exclude_history_and_cloud()
        {
            var clip = new FakeClipboard();
            ClipboardOperationResult res = ClipboardExchangeWriter.WriteTransientText(clip, "flip", remoteTarget: false, 0, Ids);

            Assert.True(res.Succeeded);
            Assert.NotNull(clip.GetWritten(Ids.ExcludeFromMonitor));
            Assert.Null(clip.GetWritten(Ids.ViewerIgnore));
            Assert.Equal(BitConverter.GetBytes(0u), clip.GetWritten(Ids.CanIncludeInHistory));
            Assert.Equal(BitConverter.GetBytes(0u), clip.GetWritten(Ids.CanUploadToCloud));
        }

        [Fact]
        public void Writer_transient_remote_omits_monitor_exclusion_and_viewer_ignore()
        {
            var clip = new FakeClipboard();
            ClipboardOperationResult res = ClipboardExchangeWriter.WriteTransientText(clip, "flip", remoteTarget: true, 0, Ids);

            Assert.True(res.Succeeded);
            Assert.Null(clip.GetWritten(Ids.ExcludeFromMonitor));
            Assert.Null(clip.GetWritten(Ids.ViewerIgnore));
            Assert.Equal(BitConverter.GetBytes(0u), clip.GetWritten(Ids.CanIncludeInHistory));
            Assert.Equal(BitConverter.GetBytes(0u), clip.GetWritten(Ids.CanUploadToCloud));
        }

        [Fact]
        public void Received_writers_emit_no_privacy_markers_and_write_in_one_pass()
        {
            var textClip = new FakeClipboard();
            Assert.True(ClipboardExchangeWriter.WriteReceivedText(textClip, Encoding.UTF8.GetBytes("a\nb\rc")).Succeeded);
            Assert.Equal(1, textClip.Empties);
            Assert.Equal(Win32Clipboard.UnicodeBytes("a\r\nb\r\nc"), textClip.GetWritten(ClipboardFormats.CfUnicodeText));
            Assert.Null(textClip.GetWritten(Ids.ExcludeFromMonitor));
            Assert.Null(textClip.GetWritten(Ids.CanIncludeInHistory));

            var imgClip = new FakeClipboard();
            Assert.True(ClipboardExchangeWriter.WriteReceivedImage(imgClip, new byte[] { 1, 2 }, new byte[] { 3, 4 }, Ids).Succeeded);
            Assert.Equal(1, imgClip.Empties);
            Assert.Equal(new byte[] { 1, 2 }, imgClip.GetWritten(Ids.Png));
            Assert.Equal(new byte[] { 3, 4 }, imgClip.GetWritten(ClipboardFormats.CfDib));
            Assert.Null(imgClip.GetWritten(Ids.CanUploadToCloud));

            var fileClip = new FakeClipboard();
            Assert.True(ClipboardExchangeWriter.WriteReceivedFile(fileClip, @"C:\Temp\doc.txt", Ids).Succeeded);
            Assert.Equal(1, fileClip.Empties);
            Assert.Equal(new[] { @"C:\Temp\doc.txt" }, ClipboardExchangeReader.ParseDropFiles(fileClip.GetWritten(ClipboardFormats.CfHDrop)!).ToArray());
            Assert.Equal(BitConverter.GetBytes(1), fileClip.GetWritten(Ids.PreferredDropEffect));
            Assert.Null(fileClip.GetWritten(Ids.ViewerIgnore));
        }

        [Theory]
        [InlineData(false, false, null, null, false)]
        [InlineData(true, false, null, null, true)]
        [InlineData(false, true, null, null, true)]
        [InlineData(false, false, 0u, null, true)]
        [InlineData(false, false, null, 0u, true)]
        [InlineData(false, false, 1u, null, false)]
        [InlineData(false, false, null, 1u, false)]
        [InlineData(false, false, 1u, 0u, true)]
        [InlineData(true, false, 1u, null, true)]
        public void ShouldSkip_matches_item_I_rules(bool exclude, bool ignore, uint? history, uint? cloud, bool expected)
        {
            var markers = new ClipboardPrivacyMarkers
            {
                ExcludeFromMonitor = exclude,
                ViewerIgnore = ignore,
                CanIncludeInHistory = history,
                CanUploadToCloud = cloud,
            };
            Assert.Equal(expected, ClipboardPrivacy.ShouldSkip(markers));
        }

        [Fact]
        public void TryReadForHistory_never_reads_text_when_marker_skips_or_is_unreadable()
        {
            var cases = new[]
            {
                new FakeClipboard().With(ClipboardFormats.CfUnicodeText, Win32Clipboard.UnicodeBytes("s")).With(Ids.ExcludeFromMonitor, new byte[] { 1 }),
                new FakeClipboard().With(ClipboardFormats.CfUnicodeText, Win32Clipboard.UnicodeBytes("s")).With(Ids.ViewerIgnore, new byte[] { 1 }),
                new FakeClipboard().With(ClipboardFormats.CfUnicodeText, Win32Clipboard.UnicodeBytes("s")).With(Ids.CanIncludeInHistory, BitConverter.GetBytes(0u)),
                new FakeClipboard().With(ClipboardFormats.CfUnicodeText, Win32Clipboard.UnicodeBytes("s")).With(Ids.CanUploadToCloud, BitConverter.GetBytes(0u)),
                new FakeClipboard().With(ClipboardFormats.CfUnicodeText, Win32Clipboard.UnicodeBytes("s")).Failing(Ids.CanIncludeInHistory),
                new FakeClipboard().With(ClipboardFormats.CfUnicodeText, Win32Clipboard.UnicodeBytes("s")).With(Ids.CanUploadToCloud, new byte[] { 1, 2 }),
            };

            foreach (FakeClipboard clip in cases)
            {
                Assert.True(ClipboardPrivacy.TryReadForHistory(clip, 1024, out string text, out ClipboardPrivacyMarkers markers, out _, out bool tooLarge, Ids));
                Assert.True(ClipboardPrivacy.ShouldSkip(markers));
                Assert.Equal(string.Empty, text);
                Assert.False(tooLarge);
                Assert.DoesNotContain(ClipboardFormats.CfUnicodeText, clip.ReadFormats);
                Assert.False(clip.IsOpen);
            }
        }

        [Fact]
        public void TryReadForHistory_reads_text_when_markers_allow_recording()
        {
            var clip = new FakeClipboard { SequenceNumber = 77 }
                .With(ClipboardFormats.CfUnicodeText, Win32Clipboard.UnicodeBytes("hello"))
                .With(Ids.CanIncludeInHistory, BitConverter.GetBytes(1u))
                .With(Ids.CanUploadToCloud, BitConverter.GetBytes(1u));

            Assert.True(ClipboardPrivacy.TryReadForHistory(clip, 1024, out string text, out ClipboardPrivacyMarkers markers, out uint seq, out bool tooLarge, Ids));
            Assert.False(ClipboardPrivacy.ShouldSkip(markers));
            Assert.Equal("hello", text);
            Assert.Equal(77u, seq);
            Assert.False(tooLarge);
            Assert.Contains(ClipboardFormats.CfUnicodeText, clip.ReadFormats);
        }

        [Fact]
        public void LineCopyMarkers_detect_scintilla_vs_and_vscode_empty_selection()
        {
            const uint msdev = 0xD001;
            const uint vs = 0xD002;
            const uint chromium = 0xD003;

            Assert.True(LineCopyMarkers.IsLineCopy(new FakeClipboard().With(msdev, new byte[] { 1 }), msdev, vs, chromium));
            Assert.True(LineCopyMarkers.IsLineCopy(new FakeClipboard().With(vs, new byte[] { 1 }), msdev, vs, chromium));

            byte[] emptySel = Encoding.Unicode.GetBytes("vscode-editor-data\0{\"isFromEmptySelection\":true}");
            byte[] realSel = Encoding.Unicode.GetBytes("vscode-editor-data\0{\"isFromEmptySelection\":false}");
            byte[] other = Encoding.Unicode.GetBytes("other-data\0{\"isFromEmptySelection\":true}");

            Assert.True(LineCopyMarkers.IsLineCopy(new FakeClipboard().With(chromium, emptySel), msdev, vs, chromium));
            Assert.False(LineCopyMarkers.IsLineCopy(new FakeClipboard().With(chromium, realSel), msdev, vs, chromium));
            Assert.False(LineCopyMarkers.IsLineCopy(new FakeClipboard().With(chromium, other), msdev, vs, chromium));
        }
    }
}
