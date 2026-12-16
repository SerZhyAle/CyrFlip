using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Windows.Forms;
using static CyrFlip.WindowInterop;

namespace CyrFlip
{
    /// <summary>
    /// Tracks the active window's keyboard layout and surfaces it as a two-letter code - any layout
    /// Windows knows, not a fixed set. (spec §2.3 - layout detection + label rendering.)
    ///
    /// Note: replacing the mouse cursor globally requires SetSystemCursor (system-wide,
    /// restored on exit/crash) and is handled by <see cref="LayoutCursor"/>. The same label
    /// is also rendered into the tray icon via <see cref="RenderIcon"/>.
    /// </summary>
    internal sealed class CursorIndicator : IDisposable
    {
        /// <summary>
        /// Raised when the layout or the CapsLock state changes (code, klid, capsOn). The KLID rides
        /// along because the two letters name a language while the colour names the layout - see
        /// <see cref="LayoutStyle.Layouts"/>.
        /// </summary>
        public event Action<string, string, bool>? LayoutChanged;

        private readonly Timer _timer = new Timer { Interval = 150 };
        private string _last = "";
        private string _lastKlid = "";
        private bool _lastCaps;
        private IntPtr _lastActive;

        /// <summary>
        /// The window the user was last typing in - the foreground window with the taskbar and our
        /// own windows filtered out. Clicking the tray icon moves the focus to the shell, so the
        /// tray's layout switch has to act on the window the user came from, not on the taskbar.
        /// Falls back to the live foreground window while nothing has been tracked yet.
        /// </summary>
        public IntPtr LastActiveWindow
        {
            get
            {
                IntPtr tracked = _lastActive;
                return tracked != IntPtr.Zero && IsWindow(tracked) ? tracked : GetForegroundWindow();
            }
        }

        public void Start()
        {
            _timer.Tick += (_, _) => Poll();
            _timer.Start();
            Poll();
        }

        internal void Poll()
        {
#if CYRFLIP_DEBUG_TRACE
            long debugScope = DebugTrace.EnterUiScope("CursorIndicator.Poll");
            bool debugChanged = false;
            string debugCode = _last;
            bool debugCaps = _lastCaps;
            try
            {
#endif
            IntPtr foreground = GetForegroundWindow();
            if (IsUserWindow(foreground)) _lastActive = foreground;

            string code = DetectLayout(out string klid);
            bool caps = IsCapsLockOn();
            if (code != _last || klid != _lastKlid || caps != _lastCaps)
            {
                _last = code;
                _lastKlid = klid;
                _lastCaps = caps;
#if CYRFLIP_DEBUG_TRACE
                debugChanged = true;
                debugCode = code;
                debugCaps = caps;
#endif
                LayoutChanged?.Invoke(code, klid, caps);
            }
            else
            {
                LayoutPublisher.RetryIfPending();
            }
#if CYRFLIP_DEBUG_TRACE
            }
            finally
            {
                long elapsed = System.Diagnostics.Stopwatch.GetTimestamp() - debugScope;
                DebugTrace.RecordLayoutPoll(elapsed, debugChanged, debugCode, debugCaps);
                DebugTrace.ExitUiScope("CursorIndicator.Poll", debugScope);
            }
#endif
        }

        /// <summary>Record <paramref name="hwnd"/> immediately if it is another program's window, without waiting for the 150 ms poll.</summary>
        internal void RecordActiveWindow(IntPtr hwnd)
        {
            if (IsUserWindow(hwnd)) _lastActive = hwnd;
        }

        /// <summary>
        /// True when the window is somebody else's document/input window: not the shell's taskbar
        /// surfaces (which the notification area belongs to) and not one of ours - the settings
        /// window, the history strip and the overlay must never become the layout-switch target.
        /// </summary>
        internal static bool IsUserWindow(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;

            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == CurrentProcessId) return false;

            var cls = new System.Text.StringBuilder(128);
            if (GetClassName(hwnd, cls, cls.Capacity) == 0) return true; // unreadable class: assume a real window
            switch (cls.ToString())
            {
                case "Shell_TrayWnd":                    // the taskbar itself (holds the tray)
                case "Shell_SecondaryTrayWnd":           // taskbar on a secondary monitor
                case "NotifyIconOverflowWindow":         // the hidden-icons flyout (Win10)
                case "TopLevelWindowForOverflowXamlIsland": // the same flyout on Win11
                case "XamlExplorerHostIslandWindow":     // Start / task view shells
                    return false;
                default:
                    return true;
            }
        }

        private static readonly uint CurrentProcessId =
            (uint)System.Diagnostics.Process.GetCurrentProcess().Id;

        /// <summary>True when CapsLock is toggled on (low bit of the key's toggle state).</summary>
        public static bool IsCapsLockOn() => (GetKeyState(VK_CAPITAL) & 0x0001) != 0;

        /// <summary>
        /// The code the marker shows for the foreground window's layout. The low word of the HKL is the
        /// language id; decoding it is <see cref="WorldLayouts.CodeForLangId"/>'s job, so the indicator
        /// and the settings tables can never disagree about what to call the same layout.
        ///
        /// <para>Hand-written EN/RU/UK cases used to sit in front of that call. They were not a limit -
        /// the decode answers EN, RU and UK for those very ids anyway - just a leftover from when three
        /// languages were the whole product.</para>
        ///
        /// <para><b>The two letters are a language, not a layout:</b> US and Dvorak both read EN, and the
        /// standard Russian layout and Russian Typewriter both read RU. That stays true - the marker is a
        /// few pixels wide and gains nothing from a variant number. What tells those two apart is the
        /// <paramref name="klid"/> this also returns: it picks the layout's own shade of the language's
        /// colour (<see cref="LayoutStyle.Layouts"/>), which in the overlay's dot mode is the entire
        /// marker.</para>
        /// </summary>
        public static string DetectLayout() => DetectLayout(out _);

        /// <summary>As <see cref="DetectLayout()"/>, also reporting the active layout's KLID ("" if unknown).</summary>
        public static string DetectLayout(out string klid) => LayoutOf(GetForegroundWindow(), out klid);

        /// <summary>
        /// The code and KLID of the layout <paramref name="window"/>'s input thread has (S0109: the command line asks
        /// about the window the person last typed in, not the foreground one, which from a console is the console).
        /// </summary>
        internal static string LayoutOf(IntPtr window, out string klid)
        {
            IntPtr hkl = HklOf(window);
            klid = LayoutIdentity.KlidForHkl(hkl);
            // One decode for letters and colour: a curated layout reads as its table code (S0036 UI-3).
            return LayoutIdentity.CodeFor(unchecked((uint)(long)hkl), klid);
        }

        /// <summary>The layout handle of the thread that owns <paramref name="window"/>'s input window (zero: this thread's).</summary>
        internal static IntPtr HklOf(IntPtr window)
        {
            IntPtr hwnd = InputWindow(window);
            uint threadId = GetWindowThreadProcessId(hwnd, out _);
            return GetKeyboardLayout(threadId);
        }

        /// <summary>
        /// The window a command that acts on "where the person types" means: <see cref="LastActiveWindow"/>, unless there
        /// is none or it is one of ours or a taskbar surface (the live-foreground fallback can be the settings window or
        /// the shell) - none of those is ever a target (S0109). Zero then.
        /// </summary>
        internal IntPtr CommandTargetWindow()
        {
            IntPtr window = LastActiveWindow;
            return IsUserWindow(window) ? window : IntPtr.Zero;
        }

        /// <summary>
        /// The window whose thread's layout is the one the user types with (ticket S0011 LI-4). The
        /// layout is per thread, and for a UWP app - Calculator, Settings, Store, Photos, Mail - the
        /// foreground window is the <c>ApplicationFrameWindow</c> of ApplicationFrameHost while the
        /// input goes to a <c>Windows.UI.Core.CoreWindow</c> child owned by another process: reading
        /// the frame's thread showed a layout that a Win+Space inside the app never changed. So: the
        /// focused window of the foreground thread when it has one, else the frame's CoreWindow child,
        /// else the foreground window itself (which is what it always was for every other app).
        /// </summary>
        internal static IntPtr InputWindow(IntPtr foreground)
        {
            if (foreground == IntPtr.Zero) return foreground;

            uint thread = GetWindowThreadProcessId(foreground, out _);
            var gti = new GUITHREADINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(GUITHREADINFO)) };
            if (thread != 0 && GetGUIThreadInfo(thread, ref gti) && gti.hwndFocus != IntPtr.Zero)
                return gti.hwndFocus;

            var cls = new System.Text.StringBuilder(64);
            if (GetClassName(foreground, cls, cls.Capacity) > 0 && cls.ToString() == "ApplicationFrameWindow")
            {
                IntPtr core = FindWindowEx(foreground, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);
                if (core != IntPtr.Zero) return core;
            }
            return foreground;
        }

        /// <summary>
        /// Render a tray icon showing the layout <paramref name="code"/> in the colour of the
        /// <paramref name="klid"/> layout. When <paramref name="capsOn"/> is true, a 1px layout-colour
        /// frame marks CapsLock as on.
        /// </summary>
        public static Icon RenderIcon(string code, string? klid = null, bool capsOn = false)
        {
            using var bmp = new Bitmap(32, 32, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                g.Clear(Color.Transparent);

                var tile = new RectangleF(0, 0, 32, 32);
                using (var path = Rounded(tile, 7f))
                using (var bg = new LinearGradientBrush(tile,
                           ColorTranslator.FromHtml("#11161f"),
                           ColorTranslator.FromHtml("#1c2636"),
                           LinearGradientMode.Vertical))
                {
                    g.FillPath(bg, path);
                }

                // The size is the badge's to decide (DrawCode fits the letters to it); the font carries
                // only the family, the weight and the glyphs' own proportions.
                using var font = new Font("Segoe UI", 16f, FontStyle.Bold, GraphicsUnit.Pixel);
                LayoutStyle.DrawCode(g, code, font, tile, klid);

                if (capsOn)
                    LayoutStyle.DrawCapsFrame(g, tile, 7f, code, klid);
            }

            return IconFromBitmap(bmp);
        }

        /// <summary>Wrap a bitmap in a managed Icon (PNG-payload .ico), avoiding leaked HICONs.</summary>
        private static Icon IconFromBitmap(Bitmap bmp)
        {
            byte[] png;
            using (var ms = new MemoryStream())
            {
                bmp.Save(ms, ImageFormat.Png);
                png = ms.ToArray();
            }

            using var ico = new MemoryStream();
            using (var bw = new BinaryWriter(ico, System.Text.Encoding.Default, leaveOpen: true))
            {
                bw.Write((short)0);            // reserved
                bw.Write((short)1);            // type: icon
                bw.Write((short)1);            // image count
                bw.Write((byte)bmp.Width);
                bw.Write((byte)bmp.Height);
                bw.Write((byte)0);             // palette
                bw.Write((byte)0);             // reserved
                bw.Write((short)1);            // planes
                bw.Write((short)32);           // bpp
                bw.Write(png.Length);
                bw.Write(6 + 16);              // offset to image
                bw.Write(png);
            }
            ico.Position = 0;
            return new Icon(ico);
        }

        private static GraphicsPath Rounded(RectangleF r, float radius)
        {
            float d = radius * 2f;
            var path = new GraphicsPath();
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public void Dispose()
        {
            _timer.Stop();
            _timer.Dispose();
        }
    }
}
