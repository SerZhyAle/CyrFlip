using System;
using System.Collections.Generic;
using CyrFlip;
using Xunit;

namespace CyrFlip.Tests
{
    /// <summary>
    /// Covers the pure parts of <see cref="LanguageHotkeys"/> - the encoding that turns a chord into
    /// the MOD_* mask Windows stores and back, and the slot allocation. The registry access and the
    /// SPI_SETLANGTOGGLE call are interop-bound and verified manually.
    /// </summary>
    public class LanguageHotkeysTests
    {
        // ---- Modifier encoding ----

        [Fact]
        public void EncodesCtrlDigitAsTheMaskWindowsStores()
        {
            // The combination the built-in Windows dialog refuses to offer, and the reason the feature exists.
            uint mask = LanguageHotkeys.ToModifiers(Hotkey.Parse("Ctrl+1"));

            Assert.Equal(LanguageHotkeys.MOD_CONTROL, mask & LanguageHotkeys.MOD_CONTROL);
            Assert.Equal(0u, mask & LanguageHotkeys.MOD_SHIFT);
            Assert.Equal(0u, mask & LanguageHotkeys.MOD_ALT);
            // Both side bits: either Ctrl key triggers it, matching what Windows writes for its own presets.
            Assert.Equal(LanguageHotkeys.MOD_LEFT | LanguageHotkeys.MOD_RIGHT, mask & (LanguageHotkeys.MOD_LEFT | LanguageHotkeys.MOD_RIGHT));
        }

        [Theory]
        [InlineData("Ctrl+1")]
        [InlineData("Ctrl+Shift+0")]
        [InlineData("Shift+Alt+9")]
        [InlineData("Ctrl+Alt+F5")]
        [InlineData("Ctrl+Shift+Alt+Z")]
        public void ChordSurvivesEncodeThenFormat(string chord)
        {
            var hotkey = Hotkey.Parse(chord);
            uint mask = LanguageHotkeys.ToModifiers(hotkey);

            Assert.Equal(chord, LanguageHotkeys.FormatChord(mask, (uint)hotkey.Vk));
        }

        [Fact]
        public void FormatsTheObservedWindowsRecordFromTheRegistry()
        {
            // HKCU\Control Panel\Input Method\Hot Keys\00000104 as Windows ships it:
            // Key Modifiers = 0xC006, Virtual Key = 0x30.
            Assert.Equal("Ctrl+Shift+0", LanguageHotkeys.FormatChord(0xC006, 0x30));
        }

        [Fact]
        public void MarksLeftOnlyModifiersAsSuch()
        {
            // Windows' own "Left Alt+Shift" preset sets MOD_LEFT without MOD_RIGHT.
            uint mask = LanguageHotkeys.MOD_ALT | LanguageHotkeys.MOD_SHIFT | LanguageHotkeys.MOD_LEFT;

            // One leading qualifier, not one per modifier: the side bits cover the whole record.
            Assert.Equal("Left Shift+Alt+2", LanguageHotkeys.FormatChord(mask, 0x32));
        }

        // ---- Chord comparison ----

        [Fact]
        public void ChordEqualityIgnoresTheSideBits()
        {
            uint bothSides = LanguageHotkeys.MOD_CONTROL | LanguageHotkeys.MOD_LEFT | LanguageHotkeys.MOD_RIGHT;
            uint leftOnly = LanguageHotkeys.MOD_CONTROL | LanguageHotkeys.MOD_LEFT;

            Assert.True(LanguageHotkeys.SameChord(bothSides, 0x31, leftOnly, 0x31));
        }

        [Fact]
        public void ChordEqualitySeparatesDifferentModifiersAndKeys()
        {
            uint ctrl = LanguageHotkeys.MOD_CONTROL;
            uint ctrlShift = LanguageHotkeys.MOD_CONTROL | LanguageHotkeys.MOD_SHIFT;

            Assert.False(LanguageHotkeys.SameChord(ctrl, 0x31, ctrlShift, 0x31));
            Assert.False(LanguageHotkeys.SameChord(ctrl, 0x31, ctrl, 0x32));
        }

        // ---- Slot allocation ----

        [Fact]
        public void ReusesTheSlotTheLayoutAlreadyOwns()
        {
            var used = new List<int> { LanguageHotkeys.DirectSwitchFirst, 0x104 };

            Assert.Equal(0x104, LanguageHotkeys.PickSlot(used, 0x104));
        }

        [Fact]
        public void TakesTheLowestFreeSlot()
        {
            var used = new List<int> { 0x100, 0x101, 0x103 };

            Assert.Equal(0x102, LanguageHotkeys.PickSlot(used, null));
        }

        [Fact]
        public void NeverStealsASlotHeldByAnotherEntry()
        {
            // 0x104 is the orphaned Japanese record Windows ships; a new assignment must go elsewhere.
            var used = new List<int> { 0x104 };

            Assert.Equal(LanguageHotkeys.DirectSwitchFirst, LanguageHotkeys.PickSlot(used, null));
        }

        [Fact]
        public void ReportsAFullRange()
        {
            var used = new List<int>();
            for (int id = LanguageHotkeys.DirectSwitchFirst; id <= LanguageHotkeys.DirectSwitchLast; id++)
                used.Add(id);

            Assert.Equal(-1, LanguageHotkeys.PickSlot(used, null));
        }

        // ---- Virtual-key naming ----

        [Theory]
        [InlineData(0x31, "1")]
        [InlineData(0x30, "0")]
        [InlineData(0x41, "A")]
        [InlineData(0x7B, "F12")]
        [InlineData(0x87, "F24")]
        [InlineData(0x20, "Space")]
        [InlineData(0x25, "Left")]          // the admitted trigger families (S0116, INPUT-CHORD 0.4)
        [InlineData(0x65, "Numpad5")]
        [InlineData(0xBE, "Period")]
        [InlineData(0xDB, "BracketLeft")]
        [InlineData(0xB3, "MediaPlayPause")]
        public void NamesKnownVirtualKeys(int vk, string expected)
        {
            Assert.Equal(expected, Hotkey.NameForVk(vk));
        }

        [Fact]
        public void ShowsUnknownVirtualKeysRatherThanDroppingThem()
        {
            // 0xBA is the ';' key: a chord Windows can store but the contract's key table does not name.
            Assert.Equal("0xBA", Hotkey.NameForVk(0xBA));
        }

        // ---- WL-4: a stored alternate-layout HKL matches its live layout on x64 ----

        [Fact]
        public void AStoredAlternateLayoutMatchesTheLiveHandle()
        {
            // What GetKeyboardLayoutList hands out for US-International on x64: sign-extended.
            IntPtr live = unchecked((IntPtr)(long)(int)0xF0010409);

            IntPtr stored = LanguageHotkeys.HklFromStored(0xF0010409);

            Assert.Equal(live, stored);
            Assert.True(LanguageHotkeys.HklEquals(stored, live));
            // The comparison also forgives a zero-extended handle on x64, which is what the old decode made.
            if (IntPtr.Size == 8)
                Assert.True(LanguageHotkeys.HklEquals(new IntPtr(0xF0010409L), live));
            Assert.False(LanguageHotkeys.HklEquals(LanguageHotkeys.HklFromStored(0x04090409), live));
        }

        [Fact]
        public void AnImeHandleSurvivesTheRoundTrip()
        {
            IntPtr live = unchecked((IntPtr)(long)(int)0xE0010411);
            Assert.True(LanguageHotkeys.HklEquals(LanguageHotkeys.HklFromStored(0xE0010411), live));
        }

        // ---- WL-6: the switch-chord change leaves the layout chord alone ----

        [Theory]
        [InlineData("2", "1", null)]   // Language = Left Alt+Shift, layouts stay on Ctrl+Shift
        [InlineData("1", "1", "3")]    // both on one chord: the layout chord gives way
        [InlineData("2", "3", null)]   // language cycle off: the layout cycle keeps working
        [InlineData("3", "3", null)]
        [InlineData(null, "2", null)]  // no layout value at all: none is invented
        public void TheLayoutChordChangesOnlyWhenItWouldCollide(string? layout, string code, string? expected)
        {
            Assert.Equal(expected, LanguageHotkeys.LayoutHotkeyAfter(layout, code));
        }

        // ---- WL-3: the snapshot carries the switch chords, and the old shape still reads ----

        [Fact]
        public void AFormatOneBackupStillReadsAndLeavesTheSwitchChordsAlone()
        {
            string json = "[{\"id\":256,\"mod\":49154,\"vk\":49,\"hkl\":67699721}]";

            Assert.True(LanguageHotkeys.TryParseBackup(json, out var rows, out var toggle));

            Assert.Single(rows);
            Assert.Null(toggle);
        }

        [Fact]
        public void AFormatTwoBackupCarriesTheSwitchChords()
        {
            string json = "{\"format\":2,\"rows\":[{\"id\":256,\"mod\":49154,\"vk\":49,\"hkl\":67699721}],"
                + "\"toggle\":{\"Hotkey\":\"1\",\"Language Hotkey\":\"1\",\"Layout Hotkey\":\"2\"}}";

            Assert.True(LanguageHotkeys.TryParseBackup(json, out var rows, out var toggle));

            Assert.Single(rows);
            Assert.NotNull(toggle);
            Assert.Equal("2", toggle!["Layout Hotkey"]);
        }

        [Fact]
        public void AnEmptyFormatTwoBackupIsStillABackup()
        {
            Assert.True(LanguageHotkeys.TryParseBackup("{\"format\":2,\"rows\":[],\"toggle\":{}}", out var rows, out var toggle));
            Assert.Empty(rows);
            Assert.NotNull(toggle);
            Assert.False(LanguageHotkeys.TryParseBackup("not json", out _, out _));
        }

        [Fact]
        public void EveryDuplicateSlotOfOneLayoutIsOneAssignment()
        {
            // WL-12: a build before WL-4 wrote a second slot for US-International beside its own.
            IntPtr usIntl = LanguageHotkeys.HklFromStored(0xF0010409);
            var entries = new List<LanguageHotkeys.Entry>
            {
                new LanguageHotkeys.Entry { Id = 0x105, TargetHkl = IntPtr.Size == 8 ? new IntPtr(0xF0010409L) : unchecked((IntPtr)(int)0xF0010409), VirtualKey = 0x32 },
                new LanguageHotkeys.Entry { Id = 0x100, TargetHkl = LanguageHotkeys.HklFromStored(0x04190419), VirtualKey = 0x31 },
                new LanguageHotkeys.Entry { Id = 0x102, TargetHkl = usIntl, VirtualKey = 0x33 },
            };

            List<int> own = LanguageHotkeys.SlotsFor(entries, usIntl);

            Assert.Equal(new[] { 0x102, 0x105 }, own);
            // The slot Assign writes is the lowest - the one FindFor, reading in id order, shows.
            Assert.Equal(0x102, LanguageHotkeys.PickSlot(new[] { 0x100, 0x102, 0x105 }, own[0]));
            Assert.Empty(LanguageHotkeys.SlotsFor(entries, LanguageHotkeys.HklFromStored(0x04220422)));
        }
    }
}
