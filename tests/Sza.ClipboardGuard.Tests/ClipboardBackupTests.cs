using System;
using System.Collections.Generic;
using System.Linq;
using Sza.ClipboardGuard;
using Xunit;

namespace Sza.ClipboardGuard.Tests
{
    public sealed class ClipboardBackupTests
    {
        private static readonly ClipboardFormatIds Ids = FakeClipboard.TestFormats;

        private static byte[] Unicode(string text) => Win32Clipboard.UnicodeBytes(text);
        private static byte[] Dword(uint value) => BitConverter.GetBytes(value);

        private static byte[]? Payload(ClipboardBackup backup, uint format)
        {
            foreach (KeyValuePair<uint, byte[]> item in backup.BuildRestorePayloads())
                if (item.Key == format) return item.Value;
            return null;
        }

        [Fact]
        public void Empty_and_locked_empty_clipboards_are_restorable_empty_backups()
        {
            ClipboardBackup empty = ClipboardBackupEngine.Capture(new FakeClipboard(), Ids);
            Assert.False(empty.Unreadable);
            Assert.True(empty.WasEmpty);
            Assert.False(empty.HasContent);
            Assert.True(empty.Restorable);
            Assert.Empty(empty.BuildRestorePayloads());

            ClipboardBackup lockedEmpty = ClipboardBackupEngine.Capture(new FakeClipboard { Locked = true }, Ids);
            Assert.False(lockedEmpty.Unreadable);
            Assert.True(lockedEmpty.WasEmpty);
            Assert.True(lockedEmpty.Restorable);
        }

        [Fact]
        public void Locked_clipboard_with_formats_is_unreadable_and_busy()
        {
            var clip = new FakeClipboard { Locked = true }.With(ClipboardFormats.CfUnicodeText, Unicode("secret"));
            ClipboardBackup backup = ClipboardBackupEngine.Capture(clip, Ids);

            Assert.True(backup.Unreadable);
            Assert.Equal(ClipboardFailureReason.ClipboardBusy, backup.FailureReason);
            Assert.Equal(0, clip.Opens);
        }

        [Fact]
        public void Captures_all_content_formats_and_companions_in_one_open()
        {
            var clip = new FakeClipboard { SequenceNumber = 4242 }
                .With(ClipboardFormats.CfUnicodeText, Unicode("hello"))
                .With(ClipboardFormats.CfDib, new byte[] { 1, 2, 3 })
                .With(ClipboardFormats.CfHDrop, new byte[] { 20, 0, 0, 0, 1 })
                .With(ClipboardFormats.CfLocale, Dword(0x0419))
                .With(Ids.PreferredDropEffect, Dword(2))
                .With(Ids.ShellIdListArray, new byte[] { 9, 8, 7 });

            ClipboardBackup backup = ClipboardBackupEngine.Capture(clip, Ids);

            Assert.False(backup.Unreadable);
            Assert.True(backup.HasContent);
            Assert.Equal(1, clip.Opens);
            Assert.Equal(1, clip.Closes);
            Assert.False(clip.IsOpen);
            Assert.Equal(4242u, backup.Sequence);
            Assert.Equal(
                new[] { ClipboardFormats.CfUnicodeText, ClipboardFormats.CfDib, ClipboardFormats.CfHDrop, ClipboardFormats.CfLocale, Ids.PreferredDropEffect, Ids.ShellIdListArray },
                backup.BuildRestorePayloads().Select(p => p.Key).ToArray());
        }

        [Fact]
        public void Privacy_markers_are_kept_or_substituted_with_dword0_when_unreadable()
        {
            var clip = new FakeClipboard()
                .With(ClipboardFormats.CfUnicodeText, Unicode("pw"))
                .With(Ids.ExcludeFromMonitor, new byte[] { 1 })
                .Failing(Ids.ViewerIgnore)
                .With(Ids.CanIncludeInHistory, new byte[] { 0x01, 0x00 }) // short DWORD -> DWORD 0
                .Failing(Ids.CanUploadToCloud);

            ClipboardBackup backup = ClipboardBackupEngine.Capture(clip, Ids);

            Assert.False(backup.Unreadable);
            Assert.Equal(new byte[] { 1 }, Payload(backup, Ids.ExcludeFromMonitor));
            Assert.Equal(Dword(0), Payload(backup, Ids.ViewerIgnore));
            Assert.Equal(Dword(0), Payload(backup, Ids.CanIncludeInHistory));
            Assert.Equal(Dword(0), Payload(backup, Ids.CanUploadToCloud));
        }

        [Fact]
        public void Companions_alone_are_not_content_and_not_empty()
        {
            var clip = new FakeClipboard()
                .With(ClipboardFormats.CfLocale, Dword(0x0409))
                .With(Ids.ExcludeFromMonitor, Dword(0));

            ClipboardBackup backup = ClipboardBackupEngine.Capture(clip, Ids);

            Assert.False(backup.Unreadable);
            Assert.False(backup.HasContent);
            Assert.False(backup.WasEmpty);
            Assert.False(backup.Restorable);
            Assert.Empty(backup.BuildRestorePayloads());
        }

        [Fact]
        public void Unreadable_text_fails_even_beside_a_readable_picture()
        {
            var clip = new FakeClipboard()
                .Failing(ClipboardFormats.CfUnicodeText)
                .With(ClipboardFormats.CfDib, new byte[] { 1, 2, 3 });

            ClipboardBackup backup = ClipboardBackupEngine.Capture(clip, Ids);

            Assert.True(backup.Unreadable);
            Assert.Equal(ClipboardFailureReason.OwnerDidNotRender, backup.FailureReason);
        }

        [Fact]
        public void Oversized_text_image_or_file_list_refuses_backup()
        {
            var overText = new FakeClipboard().WithVirtualSize(ClipboardFormats.CfUnicodeText, ClipboardBackupEngine.MaxBackupTextBytes + 2);
            ClipboardBackup b1 = ClipboardBackupEngine.Capture(overText, Ids);
            Assert.True(b1.Unreadable);
            Assert.Equal(ClipboardFailureReason.OverCap, b1.FailureReason);

            var overImage = new FakeClipboard().WithVirtualSize(ClipboardFormats.CfDib, ClipboardBackupEngine.MaxBackupImageBytes + 1);
            ClipboardBackup b2 = ClipboardBackupEngine.Capture(overImage, Ids);
            Assert.True(b2.Unreadable);
            Assert.Equal(ClipboardFailureReason.OverCap, b2.FailureReason);

            var overFiles = new FakeClipboard().WithVirtualSize(ClipboardFormats.CfHDrop, ClipboardBackupEngine.MaxBackupFilesBytes + 1);
            ClipboardBackup b3 = ClipboardBackupEngine.Capture(overFiles, Ids);
            Assert.True(b3.Unreadable);
            Assert.Equal(ClipboardFailureReason.OverCap, b3.FailureReason);
        }

        [Theory]
        [InlineData(ClipboardFormats.CfDib)]
        [InlineData(ClipboardFormats.CfHDrop)]
        public void Unrendered_picture_or_file_list_is_dropped_without_refusing(uint format)
        {
            var clip = new FakeClipboard()
                .With(ClipboardFormats.CfUnicodeText, Unicode("keep"))
                .Failing(format);

            ClipboardBackup backup = ClipboardBackupEngine.Capture(clip, Ids);

            Assert.False(backup.Unreadable);
            Assert.Equal("keep", backup.Text);
            Assert.Null(backup.Image);
            Assert.Null(backup.Files);
        }

        [Fact]
        public void Sequence_is_captured_after_delay_rendered_reads()
        {
            var clip = new FakeClipboard { SequenceNumber = 100, BumpSequenceOnRead = true }
                .With(ClipboardFormats.CfUnicodeText, Unicode("cells"))
                .With(ClipboardFormats.CfDib, new byte[] { 1, 2, 3 });

            ClipboardBackup backup = ClipboardBackupEngine.Capture(clip, Ids);

            Assert.True(clip.SequenceNumber > 100);
            Assert.Equal(clip.SequenceNumber, backup.Sequence);
            Assert.Equal(RestoreAction.Unchanged, ClipboardRestore.Plan(backup.Sequence, backup.Restorable, clip.SequenceNumber, stillOurs: null));
        }

        [Fact]
        public void Unreadable_plain_companions_are_dropped_and_overcap_plain_companion_is_dropped()
        {
            var clip = new FakeClipboard()
                .With(ClipboardFormats.CfUnicodeText, Unicode("ok"))
                .Failing(ClipboardFormats.CfLocale)
                .Failing(Ids.PreferredDropEffect)
                .WithVirtualSize(Ids.ShellIdListArray, ClipboardBackupEngine.MaxCompanionBytes + 1);

            ClipboardBackup backup = ClipboardBackupEngine.Capture(clip, Ids);

            Assert.False(backup.Unreadable);
            Assert.Single(backup.BuildRestorePayloads());
            Assert.Equal(ClipboardFormats.CfUnicodeText, backup.BuildRestorePayloads()[0].Key);
        }

        [Fact]
        public void Text_bytes_are_preserved_verbatim_with_padding()
        {
            byte[] raw = Unicode("abc").Concat(new byte[] { 0x41, 0x00, 0x42, 0x00 }).ToArray();
            var clip = new FakeClipboard().With(ClipboardFormats.CfUnicodeText, raw);

            ClipboardBackup backup = ClipboardBackupEngine.Capture(clip, Ids);

            Assert.Equal(raw, backup.TextBytes);
            Assert.Equal("abc", backup.Text);
        }
    }
}
