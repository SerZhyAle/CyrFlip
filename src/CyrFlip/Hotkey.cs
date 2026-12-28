using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace CyrFlip
{
    /// <summary>
    /// A parsed hotkey: required modifier set plus a single trigger virtual-key.
    /// Parses strings like "Ctrl+Shift+T"; round-trips via <see cref="Display"/>.
    /// </summary>
    internal readonly struct Hotkey
    {
        // Virtual-key codes.
        public const int VK_SHIFT = 0x10;
        public const int VK_CONTROL = 0x11;
        public const int VK_MENU = 0x12; // Alt
        public const int VK_LWIN = 0x5B;
        public const int VK_RWIN = 0x5C;
        public const int VK_RETURN = 0x0D;

        /// <summary>
        /// A code of CyrFlip's own for the keypad Enter (INPUT-CHORD 0.8 item U). Windows reports it as
        /// VK_RETURN with the extended flag, so it sits above the 0xFF virtual-key range and can never
        /// collide with a real code. Hotkeys are matched by the low-level hook only, never by
        /// RegisterHotKey, so the code never reaches Windows.
        /// </summary>
        public const int VK_NUMPAD_ENTER = 0x10D;

        /// <summary>The trigger code of a key event: the keypad Enter (VK_RETURN + extended) becomes <see cref="VK_NUMPAD_ENTER"/>.</summary>
        public static int TriggerVk(int vk, bool extended) => vk == VK_RETURN && extended ? VK_NUMPAD_ENTER : vk;

        public bool Ctrl { get; }
        public bool Shift { get; }
        public bool Alt { get; }
        public bool Win { get; }
        public int Vk { get; }
        public string KeyName { get; }

        public Hotkey(bool ctrl, bool shift, bool alt, bool win, int vk, string keyName)
        {
            Ctrl = ctrl; Shift = shift; Alt = alt; Win = win; Vk = vk; KeyName = keyName;
        }

        /// <summary>The default flip hotkey, Ctrl+Shift+F12 (chosen to avoid common app conflicts).</summary>
        public static Hotkey Default => new Hotkey(true, true, false, false, 0x7B, "F12");

        /// <summary>The default case-flip hotkey, Ctrl+Shift+F11 (sits beside the flip hotkey, no common conflicts).</summary>
        public static Hotkey CaseDefault => new Hotkey(true, true, false, false, 0x7A, "F11");

        /// <summary>True when both hotkeys resolve to the same physical chord (same trigger key + modifiers).</summary>
        public bool SameChord(Hotkey other)
            => Vk == other.Vk && Ctrl == other.Ctrl && Shift == other.Shift && Alt == other.Alt && Win == other.Win;

        public string Display
        {
            get
            {
                var parts = new List<string>(4);
                if (Ctrl) parts.Add("Ctrl");
                if (Shift) parts.Add("Shift");
                if (Alt) parts.Add("Alt");
                if (Win) parts.Add("Win");
                parts.Add(KeyName);
                return string.Join("+", parts);
            }
        }

        /// <summary>Parse a hotkey string; falls back to <see cref="Default"/> if it has no usable trigger key.</summary>
        public static Hotkey Parse(string? text) => TryParse(text, out Hotkey parsed) ? parsed : Default;

        /// <summary>
        /// Parse without the <see cref="Default"/> fallback: returns false when the text carries no
        /// trigger key, a second trigger key, or any token that is neither a modifier nor a known key
        /// name. Used wherever a saved-but-corrupt chord must stay inert instead of quietly becoming
        /// Ctrl+Shift+F12 (see <see cref="KeyboardHook.UpdateConversionProfiles"/>). INPUT-CHORD rule 3:
        /// dropping an unknown token and binding the rest would turn "Ctrl+Shift+Hyper+F12" into
        /// Ctrl+Shift+F12, a different chord another feature may own - and it is what lets a newer
        /// producer add a key name without an older reader binding something else.
        /// </summary>
        public static bool TryParse(string? text, out Hotkey hotkey)
        {
            hotkey = Default;
            if (string.IsNullOrWhiteSpace(text))
                return false;

            bool ctrl = false, shift = false, alt = false, win = false;
            int vk = 0;
            string keyName = "";

            foreach (string raw in text!.Split('+'))
            {
                string tok = raw.Trim();
                if (tok.Length == 0)
                    continue;

                switch (tok.ToLowerInvariant())
                {
                    case "ctrl":
                    case "control": ctrl = true; break;
                    case "shift": shift = true; break;
                    case "alt": alt = true; break;
                    case "win":
                    case "meta":
                    case "super": win = true; break;
                    default:
                        // One trigger, and only a known one (INPUT-CHORD rule 3).
                        if (vk != 0 || !TryParseKey(tok, out int parsedVk, out string canonical))
                            return false;
                        vk = parsedVk;
                        keyName = canonical;
                        break;
                }
            }

            if (vk == 0) return false;
            hotkey = new Hotkey(ctrl, shift, alt, win, vk, keyName);
            return true;
        }

        /// <summary>
        /// Canonical display name for a virtual-key code - the inverse of <see cref="TryParseKey"/>,
        /// used when a chord arrives as a raw VK rather than as text (see <see cref="LanguageHotkeys"/>,
        /// which reads Windows' own hotkey records). Unknown codes render as "0xNN" instead of
        /// vanishing, so an unexpected key is visible in the UI rather than silently dropped.
        /// </summary>
        public static string NameForVk(int vk)
        {
            if (vk >= 0x41 && vk <= 0x5A) return ((char)vk).ToString();       // A-Z
            if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString();       // 0-9
            if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x70 + 1);       // F1-F24

            switch (vk)
            {
                case 0x20: return "Space";
                case 0x0D: return "Enter";
                case 0x09: return "Tab";
                case 0x1B: return "Esc";
                case 0x08: return "Backspace";
                case 0x2E: return "Delete";
                case 0x2D: return "Insert";
                case 0x24: return "Home";
                case 0x23: return "End";
                case 0x21: return "PageUp";
                case 0x22: return "PageDown";
                case 0x2C: return "PrintScreen";
            }

            foreach (KeyValuePair<int, string> trigger in AdmittedTriggers)
                if (trigger.Key == vk) return trigger.Value;

            return "0x" + vk.ToString("X2", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// The trigger families INPUT-CHORD 0.4 admitted as canonical tokens (amendment 2026-10-17) and
        /// 0.5 item A reads without regard to case: the arrows, the keypad, the seven bracket and
        /// punctuation keys and the six media keys, each by its Windows virtual key - the key's name on
        /// the US layout, never the character it types (rule 1). One table serves both directions,
        /// <see cref="TryParseKey"/> and <see cref="NameForVk"/>, so a name that reads can always be
        /// written back. The contract defines no alias for any of them.
        /// </summary>
        private static readonly KeyValuePair<int, string>[] AdmittedTriggers = BuildAdmittedTriggers();

        private static KeyValuePair<int, string>[] BuildAdmittedTriggers()
        {
            var triggers = new List<KeyValuePair<int, string>>(40);
            void Add(int vk, string name) => triggers.Add(new KeyValuePair<int, string>(vk, name));

            Add(0x25, "Left");
            Add(0x26, "Up");
            Add(0x27, "Right");
            Add(0x28, "Down");

            for (int digit = 0; digit <= 9; digit++)
                Add(0x60 + digit, "Numpad" + digit.ToString(CultureInfo.InvariantCulture));
            Add(0x6A, "NumpadMultiply");
            Add(0x6B, "NumpadAdd");
            Add(0x6D, "NumpadSubtract");
            Add(0x6E, "NumpadDecimal");
            Add(0x6F, "NumpadDivide");
            Add(VK_NUMPAD_ENTER, "NumpadEnter");

            Add(0xDB, "BracketLeft");
            Add(0xDD, "BracketRight");
            Add(0xBE, "Period");
            Add(0xBC, "Comma");
            Add(0xBB, "Equal");
            Add(0xBD, "Minus");
            Add(0xDC, "Backslash");
            // INPUT-CHORD 0.8 item U: VK_OEM_3 (the key left of 1) and VK_OEM_102 (the extra ISO key).
            Add(0xC0, "Backquote");
            Add(0xE2, "IntlBackslash");

            Add(0xB3, "MediaPlayPause");
            Add(0xB0, "MediaTrackNext");
            Add(0xB1, "MediaTrackPrevious");
            Add(0xAF, "AudioVolumeUp");
            Add(0xAE, "AudioVolumeDown");
            Add(0xAD, "AudioVolumeMute");

            return triggers.ToArray();
        }

        private static bool TryParseKey(string tok, out int vk, out string canonical)
        {
            string t = tok.ToUpperInvariant();

            // Single letter A-Z.
            if (t.Length == 1 && t[0] >= 'A' && t[0] <= 'Z')
            {
                vk = 0x41 + (t[0] - 'A');
                canonical = t;
                return true;
            }

            // Single digit 0-9.
            if (t.Length == 1 && t[0] >= '0' && t[0] <= '9')
            {
                vk = 0x30 + (t[0] - '0');
                canonical = t;
                return true;
            }

            // Function keys F1-F24.
            if (t.Length >= 2 && t[0] == 'F' && int.TryParse(t.Substring(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int fn) && fn >= 1 && fn <= 24)
            {
                vk = 0x70 + (fn - 1);
                canonical = "F" + fn;
                return true;
            }

            // Named keys.
            switch (t)
            {
                case "SPACE": vk = 0x20; canonical = "Space"; return true;
                case "ENTER": case "RETURN": vk = 0x0D; canonical = "Enter"; return true;
                case "TAB": vk = 0x09; canonical = "Tab"; return true;
                case "ESC": case "ESCAPE": vk = 0x1B; canonical = "Esc"; return true;
                case "BACKSPACE": vk = 0x08; canonical = "Backspace"; return true;
                case "DELETE": case "DEL": vk = 0x2E; canonical = "Delete"; return true;
                case "INSERT": case "INS": vk = 0x2D; canonical = "Insert"; return true;
                case "HOME": vk = 0x24; canonical = "Home"; return true;
                case "END": vk = 0x23; canonical = "End"; return true;
                // HotkeyDialog has always offered these two; before the parser knew them, a captured
                // Ctrl+Shift+PageUp silently came back as the Ctrl+Shift+F12 default.
                case "PAGEUP": case "PGUP": vk = 0x21; canonical = "PageUp"; return true;
                case "PAGEDOWN": case "PGDN": vk = 0x22; canonical = "PageDown"; return true;
                // VK_SNAPSHOT - the key people associate with screenshots (S0026 region capture).
                case "PRINTSCREEN": case "PRTSC": case "PRTSCN": vk = 0x2C; canonical = "PrintScreen"; return true;
            }

            // The admitted families (INPUT-CHORD 0.4), read case-insensitively (0.5 item A).
            foreach (KeyValuePair<int, string> trigger in AdmittedTriggers)
                if (string.Equals(trigger.Value, tok, StringComparison.OrdinalIgnoreCase))
                {
                    vk = trigger.Key;
                    canonical = trigger.Value;
                    return true;
                }

            vk = 0;
            canonical = "";
            return false;
        }
    }
}
