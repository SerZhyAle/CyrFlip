using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using static CyrFlip.WindowInterop;

namespace CyrFlip
{
    /// <summary>
    /// Win32 desktop probes and <c>SendInput</c> execution for the <c>input *</c> command family
    /// (ticket CYRFLP-0227, APP-COMMANDS 0.8 section 12). Runs off the UI thread so the keyboard hook never stalls.
    /// </summary>
    internal static class WindowInputEngine
    {
        private const int VkNumpadDivide = 0x6F;
        private const int PasswordProbeTimeoutMs = 50;

        /// <summary>
        /// True when the active input desktop is not <c>Default</c> (lock, sign-in, UAC/elevation prompt, or inaccessible
        /// secure desktop) or when a lock/logon/consent process owns the foreground window.
        /// </summary>
        public static bool IsSecureDesktopActive()
        {
            IntPtr desktop = OpenInputDesktop(0, false, DESKTOP_READOBJECTS);
            if (desktop == IntPtr.Zero)
                return true;
            try
            {
                var name = new StringBuilder(256);
                if (!GetUserObjectInformation(desktop, UOI_NAME, name, name.Capacity * sizeof(char), out _))
                    return true;
                if (!string.Equals(name.ToString(), "Default", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            finally
            {
                CloseDesktop(desktop);
            }

            IntPtr fg = GetForegroundWindow();
            if (fg != IntPtr.Zero)
            {
                GetWindowThreadProcessId(fg, out uint pid);
                string? proc = pid == 0 ? null : RemoteDesktop.TryGetProcessBaseName(pid);
                if (!string.IsNullOrEmpty(proc)
                    && (string.Equals(proc, "LockApp", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(proc, "LogonUI", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(proc, "consent", StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>True when the focused control inside <paramref name="window"/> is a password field.</summary>
        public static bool IsFocusedPasswordField(IntPtr window)
        {
            if (window == IntPtr.Zero || !IsWindow(window)) return false;
            uint tid = GetWindowThreadProcessId(window, out _);
            if (tid != 0)
            {
                var gui = new GUITHREADINFO { cbSize = Marshal.SizeOf(typeof(GUITHREADINFO)) };
                if (GetGUIThreadInfo(tid, ref gui) && gui.hwndFocus != IntPtr.Zero && IsWin32PasswordHwnd(gui.hwndFocus))
                    return true;
            }

            try
            {
                AutomationElement? focused = AutomationElement.FocusedElement;
                if (focused != null && focused.Current.IsPassword)
                    return true;
            }
            catch (UnauthorizedAccessException)
            {
                return true;
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                return false;
            }
            return false;
        }

        /// <summary>True when the control at screen pixel (<paramref name="screenX"/>, <paramref name="screenY"/>) is a password field.</summary>
        public static bool IsPointPasswordField(int screenX, int screenY)
        {
            IntPtr hwnd = WindowFromPoint(new POINT { X = screenX, Y = screenY });
            if (hwnd != IntPtr.Zero && IsWin32PasswordHwnd(hwnd))
                return true;

            try
            {
                AutomationElement? element = AutomationElement.FromPoint(new System.Windows.Point(screenX, screenY));
                if (element != null && element.Current.IsPassword)
                    return true;
            }
            catch (UnauthorizedAccessException)
            {
                return true;
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                return false;
            }
            return false;
        }

        private static bool IsWin32PasswordHwnd(IntPtr hwnd)
        {
            int style = GetWindowLong(hwnd, GWL_STYLE);
            if ((style & ES_PASSWORD) != 0) return true;

            var cls = new StringBuilder(64);
            GetClassName(hwnd, cls, cls.Capacity);
            string name = cls.ToString();
            if (name.IndexOf("Edit", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                IntPtr sent = SendMessageTimeout(hwnd, EM_GETPASSWORDCHAR, IntPtr.Zero, IntPtr.Zero,
                    SMTO_ABORTIFHUNG, PasswordProbeTimeoutMs, out IntPtr result);
                if (sent != IntPtr.Zero && result != IntPtr.Zero)
                    return true;
            }
            return false;
        }

        /// <summary>Sends one virtual-key event. <paramref name="allowAppChords"/> uses <see cref="KeyInjection.CommandInputTag"/> so CyrFlip's own chords fire.</summary>
        public static bool SendKeyEvent(int vk, bool up, bool allowAppChords)
        {
            bool extended = KeyInjection.IsExtended(vk) || vk == VkNumpadDivide;
            var input = new INPUT
            {
                type = INPUT_KEYBOARD,
                u = new InputUnion
                {
                    ki = new KEYBDINPUT
                    {
                        wVk = (ushort)vk,
                        wScan = (ushort)(MapVirtualKey((uint)vk, MAPVK_VK_TO_VSC) & 0xFF),
                        dwFlags = (up ? KEYEVENTF_KEYUP : 0u) | (extended ? KEYEVENTF_EXTENDEDKEY : 0u),
                        dwExtraInfo = allowAppChords ? KeyInjection.CommandInputTag : KeyInjection.Tag,
                    },
                },
            };
            return SendInput(1, new[] { input }, Marshal.SizeOf(typeof(INPUT))) == 1;
        }

        /// <summary>Sends one Unicode UTF-16 code unit via <c>KEYEVENTF_UNICODE</c> (layout-independent).</summary>
        public static bool SendUnicodeChar(char ch)
        {
            INPUT[] inputs =
            {
                new INPUT
                {
                    type = INPUT_KEYBOARD,
                    u = new InputUnion
                    {
                        ki = new KEYBDINPUT
                        {
                            wVk = 0,
                            wScan = ch,
                            dwFlags = KEYEVENTF_UNICODE,
                            dwExtraInfo = KeyInjection.Tag,
                        },
                    },
                },
                new INPUT
                {
                    type = INPUT_KEYBOARD,
                    u = new InputUnion
                    {
                        ki = new KEYBDINPUT
                        {
                            wVk = 0,
                            wScan = ch,
                            dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP,
                            dwExtraInfo = KeyInjection.Tag,
                        },
                    },
                },
            };
            return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT))) == (uint)inputs.Length;
        }

        /// <summary>Maps <paramref name="ch"/> onto a key press of <paramref name="window"/>'s active keyboard layout.</summary>
        public static bool TryMapLayoutKey(IntPtr window, char ch, out int vk, out bool shift, out bool ctrl, out bool alt)
        {
            vk = 0;
            shift = false;
            ctrl = false;
            alt = false;

            uint tid = window != IntPtr.Zero ? GetWindowThreadProcessId(window, out _) : 0;
            IntPtr hkl = GetKeyboardLayout(tid);
            short mapped = VkKeyScanEx(ch, hkl);
            if (mapped == -1) return false;

            int rawVk = mapped & 0xFF;
            int mods = (mapped >> 8) & 0xFF;
            if (rawVk == 0 || mods > 7) return false;

            vk = rawVk;
            shift = (mods & 1) != 0;
            ctrl = (mods & 2) != 0;
            alt = (mods & 4) != 0;
            return true;
        }

        /// <summary>Moves the pointer to physical virtual-desktop pixel (<paramref name="screenX"/>, <paramref name="screenY"/>).</summary>
        public static bool SendMouseMove(int screenX, int screenY)
        {
            int virtLeft = GetSystemMetrics(SM_XVIRTUALSCREEN);
            int virtTop = GetSystemMetrics(SM_YVIRTUALSCREEN);
            int virtWidth = GetSystemMetrics(SM_CXVIRTUALSCREEN);
            int virtHeight = GetSystemMetrics(SM_CYVIRTUALSCREEN);
            (int dx, int dy) = WindowInputMath.ToVirtualDesktopAbsolute(screenX, screenY, virtLeft, virtTop, virtWidth, virtHeight);
            var input = new INPUT
            {
                type = INPUT_MOUSE,
                u = new InputUnion
                {
                    mi = new MOUSEINPUT
                    {
                        dx = dx,
                        dy = dy,
                        dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_ABSOLUTE | MOUSEEVENTF_VIRTUALDESK,
                        dwExtraInfo = KeyInjection.Tag,
                    },
                },
            };
            return SendInput(1, new[] { input }, Marshal.SizeOf(typeof(INPUT))) == 1;
        }

        public static bool SendMouseButton(InputMouseButton button, bool up)
        {
            uint flags;
            switch (button)
            {
                case InputMouseButton.Right: flags = up ? MOUSEEVENTF_RIGHTUP : MOUSEEVENTF_RIGHTDOWN; break;
                case InputMouseButton.Middle: flags = up ? MOUSEEVENTF_MIDDLEUP : MOUSEEVENTF_MIDDLEDOWN; break;
                default: flags = up ? MOUSEEVENTF_LEFTUP : MOUSEEVENTF_LEFTDOWN; break;
            }
            var input = new INPUT
            {
                type = INPUT_MOUSE,
                u = new InputUnion
                {
                    mi = new MOUSEINPUT
                    {
                        dwFlags = flags,
                        dwExtraInfo = KeyInjection.Tag,
                    },
                },
            };
            return SendInput(1, new[] { input }, Marshal.SizeOf(typeof(INPUT))) == 1;
        }

        public static bool SendMouseWheel(InputScrollAxis axis, int steps)
        {
            var input = new INPUT
            {
                type = INPUT_MOUSE,
                u = new InputUnion
                {
                    mi = new MOUSEINPUT
                    {
                        mouseData = unchecked((uint)(steps * WHEEL_DELTA)),
                        dwFlags = axis == InputScrollAxis.Horizontal ? MOUSEEVENTF_HWHEEL : MOUSEEVENTF_WHEEL,
                        dwExtraInfo = KeyInjection.Tag,
                    },
                },
            };
            return SendInput(1, new[] { input }, Marshal.SizeOf(typeof(INPUT))) == 1;
        }
    }
}
