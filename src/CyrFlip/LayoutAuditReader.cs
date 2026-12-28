using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;

namespace CyrFlip
{
    /// <summary>
    /// The live side of <c>window audit-layout</c> (ticket CYRFLP-0231): the window's UI Automation tree with parents,
    /// the text each Win32 or WinForms control draws and the font it draws it in, the window's picture and GDI text
    /// measuring. It reads only - no pattern is invoked and nothing is focused. Pool threads only.
    /// </summary>
    internal static class LayoutAuditReader
    {
        private const int MaxDepth = 32;
        private const int MaxNodes = 2500;
        private const int MaxChildrenPerNode = 300;
        private const int MaxCaptionChars = 512;

        public static LayoutReadResult Read(IntPtr hwnd, CancellationToken token)
        {
            if (hwnd == IntPtr.Zero || !WindowInterop.IsWindow(hwnd) || !WindowInterop.IsWindowVisible(hwnd)
                || WindowInterop.IsIconic(hwnd))
                return LayoutReadResult.Fail(WindowReadStatus.WindowHidden);
            if (WindowInterop.DwmGetWindowAttribute(hwnd, WindowInterop.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0
                && cloaked != 0)
                return LayoutReadResult.Fail(WindowReadStatus.WindowHidden);
            if (CyrFlipContext.IsWindowElevated(hwnd)) return LayoutReadResult.Fail(WindowReadStatus.WindowElevated);

            AutomationElement? root;
            try { root = AutomationElement.FromHandle(hwnd); }
            catch (UnauthorizedAccessException) { return LayoutReadResult.Fail(WindowReadStatus.WindowElevated); }
            catch (ElementNotAvailableException) { return LayoutReadResult.Fail(WindowReadStatus.WindowHidden); }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { return LayoutReadResult.Fail(WindowReadStatus.ReadFailed); }
            if (root == null) return LayoutReadResult.Fail(WindowReadStatus.ReadFailed);

            uint dpi = CyrFlipContext.WindowMonitorDpi(hwnd);
            double factor = CyrFlipContext.WindowRenderFactor(hwnd);
            var elements = new List<AuditElement>();
            var fonts = new List<AuditFont>();
            var stack = new Stack<(AutomationElement Node, AuditElement? Parent, int Depth)>();
            bool truncated = false;

            CacheRequest cache = CreateCacheRequest();
            PushChildren(root, null, 0, cache, stack, token, ref truncated);
            if (token.IsCancellationRequested) return LayoutReadResult.Fail(WindowReadStatus.TimedOut);
            while (stack.Count > 0)
            {
                if (token.IsCancellationRequested) return LayoutReadResult.Fail(WindowReadStatus.TimedOut);
                if (elements.Count >= MaxNodes) { truncated = true; break; }

                (AutomationElement node, AuditElement? parent, int depth) = stack.Pop();
                AuditElement? element = ReadElement(node, hwnd, factor, fonts, out bool skip);
                if (skip) continue;
                AuditElement? below = parent;
                if (element != null)
                {
                    parent?.Add(element);
                    elements.Add(element);
                    below = element;
                }
                if (depth < MaxDepth) PushChildren(node, below, depth + 1, cache, stack, token, ref truncated);
            }

            AuditFont fallback = fonts.Count > 0
                ? fonts.GroupBy(f => (f.Face, f.Height, f.Weight)).OrderByDescending(g => g.Count()).First().First().Guess()
                : MessageFont(dpi);
            foreach (AuditElement e in elements)
                if (e.Font == null && (e.Caption != null || e.Kind == "text")) e.Font = fallback;

            bool rightToLeft = (WindowInterop.GetWindowLong(hwnd, WindowInterop.GWL_EXSTYLE) & 0x00400000 /* WS_EX_LAYOUTRTL */) != 0
                || MostlyRightToLeft(elements);
            return LayoutReadResult.Ok(new LayoutSnapshot(Frame(hwnd), dpi / 96.0, rightToLeft, elements, truncated));
        }

        public static AuditPicture? Picture(IntPtr hwnd)
        {
            Bitmap? cropped = null;
            try
            {
                if (CyrFlipContext.CaptureWindowCovered(hwnd, out cropped, out _)
                    == CaptureStart.Started)
                    return new AuditPicture(PixelImage.FromBitmap(cropped!), Frame(hwnd).Location, AuditPicture.FromWindow);
                cropped?.Dispose();
                cropped = null;
                // The screen shows the window only when it is in front; anything else would be another window's pixels.
                if (WindowInterop.GetForegroundWindow() != hwnd) return null;
                if (CyrFlipContext.CaptureWindowOnScreen(hwnd, out cropped, out _) != CaptureStart.Started) return null;
                Point corner = Frame(hwnd).Location;
                Point clipped = CyrFlipContext.PictureCommandHost.ClippedOrigin(hwnd);
                return new AuditPicture(PixelImage.FromBitmap(cropped!),
                    new Point(corner.X + clipped.X, corner.Y + clipped.Y), AuditPicture.FromScreen);
            }
            finally { cropped?.Dispose(); }
        }

        public static Size Measure(string text, AuditFont font, int width)
        {
            var logFont = new byte[LogFontBytes];
            BitConverter.GetBytes(font.Height).CopyTo(logFont, 0);
            BitConverter.GetBytes(font.Weight).CopyTo(logFont, 16);
            logFont[20] = font.Italic ? (byte)1 : (byte)0;
            logFont[23] = 1; // DEFAULT_CHARSET
            byte[] face = Encoding.Unicode.GetBytes(font.Face);
            Array.Copy(face, 0, logFont, 28, Math.Min(face.Length, 62));

            IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
            if (dc == IntPtr.Zero) return Size.Empty;
            IntPtr handle = CreateFontIndirectW(logFont);
            IntPtr previous = handle == IntPtr.Zero ? IntPtr.Zero : SelectObject(dc, handle);
            try
            {
                var rect = new WindowInterop.RECT { Left = 0, Top = 0, Right = width > 0 ? width : 32000, Bottom = 0 };
                uint flags = DtCalcRect | DtNoPrefix
                    | (width > 0 ? DtWordBreak : text.IndexOf('\n') >= 0 ? 0u : DtSingleLine);
                DrawTextW(dc, text, text.Length, ref rect, flags);
                return new Size(rect.Right - rect.Left, rect.Bottom - rect.Top);
            }
            finally
            {
                if (previous != IntPtr.Zero) SelectObject(dc, previous);
                if (handle != IntPtr.Zero) WindowInterop.DeleteObject(handle);
                DeleteDC(dc);
            }
        }

        // ------------------------------------------------------------------ the tree

        private static CacheRequest CreateCacheRequest()
        {
            var cache = new CacheRequest
            {
                TreeFilter = Automation.ControlViewCondition,
                TreeScope = TreeScope.Element,
                AutomationElementMode = AutomationElementMode.Full,
            };
            cache.Add(AutomationElement.ControlTypeProperty);
            cache.Add(AutomationElement.IsPasswordProperty);
            cache.Add(AutomationElement.BoundingRectangleProperty);
            cache.Add(AutomationElement.LocalizedControlTypeProperty);
            cache.Add(AutomationElement.NameProperty);
            cache.Add(AutomationElement.AutomationIdProperty);
            cache.Add(AutomationElement.IsEnabledProperty);
            cache.Add(AutomationElement.IsOffscreenProperty);
            cache.Add(AutomationElement.IsKeyboardFocusableProperty);
            cache.Add(AutomationElement.NativeWindowHandleProperty);
            cache.Add(AutomationElement.FrameworkIdProperty);
            cache.Add(AutomationElement.IsTogglePatternAvailableProperty);
            cache.Add(AutomationElement.IsScrollPatternAvailableProperty);
            cache.Add(ScrollPattern.HorizontallyScrollableProperty);
            cache.Add(ScrollPattern.VerticallyScrollableProperty);
            return cache;
        }

        private static bool CachedBool(AutomationElement node, AutomationProperty property)
            => node.GetCachedPropertyValue(property) is bool flag && flag;

        private static void PushChildren(AutomationElement parent, AuditElement? owner, int depth,
            CacheRequest cache, Stack<(AutomationElement, AuditElement?, int)> stack,
            CancellationToken token, ref bool truncated)
        {
            if (token.IsCancellationRequested) return;
            var children = new List<AutomationElement>();
            try
            {
                // Fetch direct children with all audited properties in one UIA call instead of per-sibling
                // TreeWalker + per-property IPC (MSAA proxies can degrade GetNextSibling badly on large grids).
                using (cache.Activate())
                {
                    AutomationElementCollection found = parent.FindAll(TreeScope.Children, Automation.ControlViewCondition);
                    int count = found.Count;
                    for (int i = 0; i < count; i++)
                    {
                        if (token.IsCancellationRequested) return;
                        if (children.Count >= MaxChildrenPerNode) { truncated = true; break; }
                        children.Add(found[i]);
                    }
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                // A vanishing node stops only its own child walk.
            }
            for (int i = children.Count - 1; i >= 0; i--) stack.Push((children[i], owner, depth));
        }

        private static AuditElement? ReadElement(AutomationElement node, IntPtr top, double factor, List<AuditFont> fonts,
            out bool skipSubtree)
        {
            skipSubtree = false;
            try
            {
                AutomationElement.AutomationElementInformation now = node.Cached;
                ControlType type = now.ControlType;
                if (type == ControlType.ScrollBar || type == ControlType.Thumb || type == ControlType.Separator
                    || type == ControlType.TitleBar || type == ControlType.ToolTip)
                {
                    // A hover tooltip covers the window for a moment and is no part of its layout.
                    skipSubtree = true;
                    return null;
                }

                bool password = now.IsPassword;
                Rectangle bounds = Rectangle.Empty;
                if (WindowUiaReader.TryValidBounds(now.BoundingRectangle, out int x, out int y, out int w, out int h))
                    bounds = new Rectangle(x, y, w, h);

                bool hasToggle = type == ControlType.Custom && CachedBool(node, AutomationElement.IsTogglePatternAvailableProperty);
                string localized = type == ControlType.Text || type == ControlType.Custom ? now.LocalizedControlType ?? "" : "";
                var element = new AuditElement(
                    WindowUiaReader.NormalizeKind(type, localized, password, hasToggle), (now.Name ?? "").Trim(), bounds)
                {
                    AutomationId = string.IsNullOrWhiteSpace(now.AutomationId) ? null : now.AutomationId.Trim(),
                    Enabled = now.IsEnabled,
                    Offscreen = now.IsOffscreen,
                    Focusable = now.IsKeyboardFocusable,
                };

                if (CachedBool(node, AutomationElement.IsScrollPatternAvailableProperty))
                {
                    element.ScrollsAcross = CachedBool(node, ScrollPattern.HorizontallyScrollableProperty);
                    element.ScrollsDown = CachedBool(node, ScrollPattern.VerticallyScrollableProperty);
                }

                var native = new IntPtr(now.NativeWindowHandle);
                if (native != IntPtr.Zero && native != top)
                {
                    element.ClipsChildren = true;
                    ReadNative(element, native, node, factor, fonts);
                }
                else if (type == ControlType.ComboBox && now.FrameworkId == "WPF") element.Caption = Selection(node);
                return element;
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                return null;
            }
        }

        /// <summary>The caption a Win32 or WinForms control draws, how it lays it out, and its own font when it set one.</summary>
        private static void ReadNative(AuditElement element, IntPtr window, AutomationElement node, double factor,
            List<AuditFont> fonts)
        {
            AuditFont? font = ControlFont(window, factor);
            if (font != null) fonts.Add(font);

            var name = new StringBuilder(256);
            if (WindowInterop.GetClassName(window, name, name.Capacity) == 0) return;
            string cls = name.ToString();
            bool winForms = cls.StartsWith("WindowsForms10.", StringComparison.OrdinalIgnoreCase);
            string baseClass = winForms ? cls.Split('.').ElementAtOrDefault(1) ?? "" : cls;
            int style = WindowInterop.GetWindowLong(window, WindowInterop.GWL_STYLE);

            switch (baseClass.ToUpperInvariant())
            {
                case "BUTTON":
                    element.Caption = StripMnemonic(Text(window));
                    element.Wraps = winForms || (style & 0x2000 /* BS_MULTILINE */) != 0;
                    break;
                case "STATIC":
                    int kind = style & 0x1F;
                    // Only the text styles: an icon or a bitmap static draws no caption.
                    if (!winForms && kind > 2 && kind != 0xB && kind != 0xC) return;
                    string text = Text(window);
                    element.Caption = (style & 0x80 /* SS_NOPREFIX */) != 0 ? text : StripMnemonic(text);
                    element.Wraps = winForms || kind <= 2;
                    element.TrimsCaption = (style & 0xC000 /* SS_ELLIPSISMASK */) != 0;
                    break;
                case "COMBOBOX":
                    // A drop-down list answers with its selection; an editable one with what was typed, which scrolls.
                    if ((style & 0x3) == 0x3 /* CBS_DROPDOWNLIST */) element.Caption = Text(window);
                    break;
                default:
                    if (winForms && element.Kind == "group") element.Caption = element.Name;
                    break;
            }
            if (element.Caption != null) element.Font = font;
        }

        /// <summary>
        /// The selection a WPF combo box draws: its own text is in no view of the tree, the selected item's name is. A
        /// name that is plainly an object's type, not a text, is left alone.
        /// </summary>
        private static string? Selection(AutomationElement combo)
        {
            try
            {
                if (!combo.TryGetCurrentPattern(SelectionPattern.Pattern, out object found) || !(found is SelectionPattern selection))
                    return null;
                string name = selection.Current.GetSelection().FirstOrDefault()?.Current.Name?.Trim() ?? "";
                return name.Length == 0 || name.StartsWith("{", StringComparison.Ordinal) || name.Contains("System.")
                    ? null
                    : name;
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException)) { return null; }
        }

        private static string Text(IntPtr window)
        {
            var text = new StringBuilder(MaxCaptionChars);
            WindowInterop.SendMessageTimeoutText(window, WindowInterop.WM_GETTEXT, new IntPtr(text.Capacity), text,
                WindowInterop.SMTO_ABORTIFHUNG, 200, out _);
            return text.ToString();
        }

        /// <summary>"&amp;File" draws "File"; "&amp;&amp;" draws one ampersand.</summary>
        internal static string StripMnemonic(string text)
            => text.Replace("&&", "\u0001").Replace("&", "").Replace("\u0001", "&");

        private static bool MostlyRightToLeft(List<AuditElement> elements)
        {
            int right = 0, left = 0;
            foreach (AuditElement e in elements)
            {
                foreach (char c in e.Name)
                {
                    if (c >= '֐' && c <= 'ࣿ' || c >= 'יִ' && c <= 'ﻼ') right++;
                    else if (char.IsLetter(c)) left++;
                }
            }
            return right > left;
        }

        // ------------------------------------------------------------------ fonts and geometry

        private static AuditFont? ControlFont(IntPtr window, double factor)
        {
            if (WindowInterop.SendMessageTimeout(window, WmGetFont, IntPtr.Zero, IntPtr.Zero,
                    WindowInterop.SMTO_ABORTIFHUNG, 200, out IntPtr handle) == IntPtr.Zero || handle == IntPtr.Zero)
                return null;
            var logFont = new byte[LogFontBytes];
            // Windows answers for another process's font handle: the object is the window's own.
            if (GetObjectW(handle, LogFontBytes, logFont) != LogFontBytes) return null;
            return FromLogFont(logFont, 0, factor, exact: true);
        }

        /// <summary>The system's dialog font at the window's monitor - what most programs draw with.</summary>
        private static AuditFont MessageFont(uint dpi)
        {
            var metrics = new byte[504]; // NONCLIENTMETRICSW
            BitConverter.GetBytes(metrics.Length).CopyTo(metrics, 0);
            try
            {
                if (SystemParametersInfoForDpi(SpiGetNonClientMetrics, (uint)metrics.Length, metrics, 0, dpi))
                {
                    AuditFont? font = FromLogFont(metrics, 408 /* lfMessageFont */, 1.0, exact: false);
                    if (font != null) return font;
                }
            }
            catch (EntryPointNotFoundException) { /* optional Win32 DPI API absent on older OS */ }
            return new AuditFont("Segoe UI", -(int)Math.Round(12 * dpi / 96.0), 400, false, false);
        }

        private static AuditFont? FromLogFont(byte[] bytes, int offset, double factor, bool exact)
        {
            int height = BitConverter.ToInt32(bytes, offset);
            if (height == 0) return null;
            // A positive height is the cell's; the em is about four fifths of it.
            if (height > 0) height = -(int)Math.Round(height * 0.8);
            string face = Encoding.Unicode.GetString(bytes, offset + 28, 64);
            int end = face.IndexOf('\0');
            if (end >= 0) face = face.Substring(0, end);
            return new AuditFont(face, (int)Math.Round(height * factor), BitConverter.ToInt32(bytes, offset + 16),
                bytes[offset + 20] != 0, exact);
        }

        private static Rectangle Frame(IntPtr window)
        {
            if (WindowInterop.DwmGetWindowAttribute(window, WindowInterop.DWMWA_EXTENDED_FRAME_BOUNDS,
                    out WindowInterop.RECT rect, Marshal.SizeOf(typeof(WindowInterop.RECT))) != 0
                && !WindowInterop.GetWindowRect(window, out rect))
                return Rectangle.Empty;
            return Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
        }

        // ------------------------------------------------------------------ interop of this reader

        private const int LogFontBytes = 92; // LOGFONTW
        private const uint WmGetFont = 0x0031;
        private const uint SpiGetNonClientMetrics = 0x0029;
        private const uint DtWordBreak = 0x0010, DtSingleLine = 0x0020, DtCalcRect = 0x0400, DtNoPrefix = 0x0800;

        [DllImport("gdi32.dll")]
        private static extern int GetObjectW(IntPtr handle, int bytes, byte[] buffer);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateFontIndirectW(byte[] logFont);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr handle);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int DrawTextW(IntPtr hdc, string text, int count, ref WindowInterop.RECT rect, uint format);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SystemParametersInfoForDpi(uint action, uint size, byte[] data, uint update, uint dpi);
    }
}
