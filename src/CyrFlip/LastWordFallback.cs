using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using static CyrFlip.WindowInterop;

namespace CyrFlip
{
    /// <summary>Why the opt-in last-word fallback declined to select or convert.</summary>
    internal enum LastWordSkipReason
    {
        None,
        FocusChanged,
        TerminalTarget,
        ReadOnlyTarget,
        NoWordSelected,
        TooLong,
        NotEligibleWord,
    }

    /// <summary>Platform seam for <see cref="LastWordFallback"/> so every branch is unit-tested without Win32.</summary>
    internal interface ILastWordFallbackHost
    {
        IntPtr ForegroundWindow();
        bool IsTerminalTarget(IntPtr foreground);
        bool IsReadOnlyTarget(IntPtr foreground);
        void SelectPreviousWord();
        void CollapseSelectionToCaret(IntPtr expectedForeground);
        ClipboardHandler.CaptureResult CaptureWordSelection(int maxChars, out Win32Clipboard.CaptureRead read, out IntPtr captureForeground);
        void Sleep(int ms);
        void Log(string message);
    }

    /// <summary>
    /// Opt-in fallback for layout conversion and case fix (CYRFLP-0202): when nothing is manually
    /// selected, selects only the single word immediately before the caret via <c>Ctrl+Shift+Left</c>,
    /// verifies that it is a non-empty word ending in a letter/digit (with optional combining marks)
    /// rather than spaces or trailing punctuation, and collapses any unwanted fallback selection back
    /// to the caret if the candidate is rejected.
    /// </summary>
    internal static class LastWordFallback
    {
        internal const int MaxWordChars = 256;
        internal const int SelectSettleMs = 25;
        internal const int CollapseSettleMs = 20;
        internal const int ES_READONLY = 0x0800;
        internal const int WS_DISABLED = 0x08000000;

        private static readonly HashSet<string> TerminalProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "WindowsTerminal",
            "OpenConsole",
            "conhost",
            "cmd",
            "powershell",
            "pwsh",
            "bash",
            "wsl",
            "wslhost",
            "mintty",
            "ConEmu",
            "ConEmu64",
            "ConEmuC",
            "ConEmuC64",
            "putty",
            "kitty",
            "alacritty",
            "wezterm-gui",
            "hyper",
            "tabby",
            "terminus",
            "rio",
            "foot",
            "MobaXterm",
            "SecureCRT",
            "ttermpro",
            "Xshell",
        };

        private static readonly HashSet<string> TerminalClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ConsoleWindowClass",
            "CASCADIA_HOSTING_WINDOW_CLASS",
            "mintty",
            "VirtualConsoleClass",
            "VirtualConsoleClassGhost",
            "PuTTY",
            "KiTTY",
            "TMobaXtermForm",
            "org.wezfurlong.wezterm",
            "Alacritty",
        };

        /// <summary>Pure process/class classifier for command-line terminals where word-selection shortcuts behave differently.</summary>
        internal static bool IsTerminalTarget(string? processBaseName, string? className)
        {
            if (processBaseName != null && TerminalProcesses.Contains(processBaseName))
                return true;
            if (className != null && TerminalClasses.Contains(className))
                return true;
            return false;
        }

        /// <summary>True when <paramref name="hwnd"/> (or its focused child) belongs to a terminal window.</summary>
        internal static bool IsTerminalWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            try
            {
                if (IsSingleWindowTerminal(hwnd)) return true;
                IntPtr focused = ResolveFocusedWindow(hwnd);
                return focused != IntPtr.Zero && focused != hwnd && IsSingleWindowTerminal(focused);
            }
            catch
            {
                return false;
            }
        }

        private static bool IsSingleWindowTerminal(IntPtr hwnd)
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            string? processName = pid == 0 ? null : RemoteDesktop.TryGetProcessBaseName(pid);
            string className = ClassNameOf(hwnd);
            return IsTerminalTarget(processName, className);
        }

        /// <summary>Pure style classifier for classic Win32 edit controls and disabled windows.</summary>
        internal static bool IsReadOnlyEditStyle(string? className, int windowStyle)
        {
            if ((windowStyle & WS_DISABLED) != 0)
                return true;
            return SelectionProbe.IsEditClass(className) && (windowStyle & ES_READONLY) != 0;
        }

        /// <summary>True when the focused Win32 control in <paramref name="foreground"/> is disabled or <c>ES_READONLY</c>.</summary>
        internal static bool IsReadOnlyTarget(IntPtr foreground)
        {
            if (foreground == IntPtr.Zero) return false;
            try
            {
                IntPtr focused = ResolveFocusedWindow(foreground);
                if (focused == IntPtr.Zero) return false;
                string className = ClassNameOf(focused);
                int style = GetWindowLong(focused, GWL_STYLE);
                return IsReadOnlyEditStyle(className, style);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// True when <paramref name="candidate"/> represents one single word right before the caret:
        /// non-empty, within <see cref="MaxWordChars"/>, free of whitespace, containing at least one letter,
        /// and ending on a letter, digit, or combining mark (not trailing punctuation).
        /// </summary>
        internal static bool IsEligibleWord(string? candidate)
        {
            if (string.IsNullOrEmpty(candidate) || candidate!.Length > MaxWordChars)
                return false;

            bool hasLetter = false;
            for (int i = 0; i < candidate.Length; i++)
            {
                char c = candidate[i];
                if (char.IsWhiteSpace(c))
                    return false;
                if (char.IsLetter(c))
                    hasLetter = true;
            }
            if (!hasLetter)
                return false;

            return IsWordEndingChar(candidate[candidate.Length - 1]);
        }

        private static bool IsWordEndingChar(char c)
        {
            if (char.IsLetterOrDigit(c))
                return true;
            UnicodeCategory cat = CharUnicodeInfo.GetUnicodeCategory(c);
            return cat == UnicodeCategory.NonSpacingMark || cat == UnicodeCategory.SpacingCombiningMark;
        }

        /// <summary>
        /// Selects and captures the word immediately before the caret when no manual selection existed.
        /// Any unwanted selection created by the probe (too long or ending on whitespace/punctuation) is
        /// collapsed back to the caret so the user's text is left undisturbed.
        /// </summary>
        internal static ClipboardHandler.CaptureResult TryCapture(
            IntPtr expectedForeground,
            ILastWordFallbackHost host,
            out Win32Clipboard.CaptureRead read,
            out bool selectionCreated,
            out LastWordSkipReason skipReason)
        {
            read = default;
            read.Text = string.Empty;
            selectionCreated = false;
            skipReason = LastWordSkipReason.None;

            if (expectedForeground == IntPtr.Zero || host.ForegroundWindow() != expectedForeground)
            {
                skipReason = LastWordSkipReason.FocusChanged;
                return ClipboardHandler.CaptureResult.Cancelled;
            }

            if (host.IsTerminalTarget(expectedForeground))
            {
                host.Log("last-word fallback skipped: terminal target");
                skipReason = LastWordSkipReason.TerminalTarget;
                return ClipboardHandler.CaptureResult.NoSelection;
            }

            if (host.IsReadOnlyTarget(expectedForeground))
            {
                host.Log("last-word fallback skipped: read-only edit control");
                skipReason = LastWordSkipReason.ReadOnlyTarget;
                return ClipboardHandler.CaptureResult.NoSelection;
            }

            host.SelectPreviousWord();
            host.Sleep(SelectSettleMs);

            if (host.ForegroundWindow() != expectedForeground)
            {
                skipReason = LastWordSkipReason.FocusChanged;
                return ClipboardHandler.CaptureResult.Cancelled;
            }

            ClipboardHandler.CaptureResult captured = host.CaptureWordSelection(
                MaxWordChars, out read, out IntPtr captureForeground);

            if (captured == ClipboardHandler.CaptureResult.Cancelled
                || (captureForeground != IntPtr.Zero && captureForeground != expectedForeground))
            {
                skipReason = LastWordSkipReason.FocusChanged;
                return ClipboardHandler.CaptureResult.Cancelled;
            }

            if (captured == ClipboardHandler.CaptureResult.TooLarge)
            {
                host.CollapseSelectionToCaret(expectedForeground);
                host.Log("last-word fallback skipped: selection too long");
                skipReason = LastWordSkipReason.TooLong;
                read = default;
                read.Text = string.Empty;
                return ClipboardHandler.CaptureResult.NoSelection;
            }

            if (captured != ClipboardHandler.CaptureResult.Captured)
            {
                skipReason = LastWordSkipReason.NoWordSelected;
                return captured;
            }

            if (!IsEligibleWord(read.Text))
            {
                host.CollapseSelectionToCaret(expectedForeground);
                host.Log("last-word fallback skipped: not an eligible word");
                skipReason = LastWordSkipReason.NotEligibleWord;
                read = default;
                read.Text = string.Empty;
                return ClipboardHandler.CaptureResult.NoSelection;
            }

            selectionCreated = true;
            return ClipboardHandler.CaptureResult.Captured;
        }

        private static IntPtr ResolveFocusedWindow(IntPtr foreground)
        {
            uint tid = GetWindowThreadProcessId(foreground, out _);
            if (tid == 0) return foreground;
            var gti = new GUITHREADINFO { cbSize = Marshal.SizeOf(typeof(GUITHREADINFO)) };
            return GetGUIThreadInfo(tid, ref gti) && gti.hwndFocus != IntPtr.Zero ? gti.hwndFocus : foreground;
        }

        private static string ClassNameOf(IntPtr hwnd)
        {
            var sb = new StringBuilder(256);
            int length = GetClassName(hwnd, sb, sb.Capacity);
            return length > 0 ? sb.ToString() : string.Empty;
        }
    }
}
