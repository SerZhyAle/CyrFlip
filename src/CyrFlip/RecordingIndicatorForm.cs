using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace CyrFlip
{
    /// <summary>
    /// Small red recording indicator dot shown at the corner of the recorded area while recording
    /// (ticket CYRFLP-0229). Excluded from screen capture via <c>WDA_EXCLUDEFROMCAPTURE</c>, click-through,
    /// non-activating, and outside the app theme (uses <see cref="ThemePalette.Light.StatusErrorFill"/> and
    /// <see cref="ThemePalette.CaptureFrame"/> only).
    /// </summary>
    internal sealed class RecordingIndicatorForm : Form
    {
        private int _diameter = 14;

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= WindowInterop.WS_EX_TOPMOST
                    | WindowInterop.WS_EX_TRANSPARENT
                    | WindowInterop.WS_EX_TOOLWINDOW
                    | WindowInterop.WS_EX_NOACTIVATE;
                return cp;
            }
        }

        internal RecordingIndicatorForm()
        {
            Text = "CyrFlip";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            ShowIcon = false;
            TopMost = true;
            DoubleBuffered = true;
            Size = new Size(_diameter, _diameter);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ScreenCapture.ExcludeFromCapture(Handle);
            ApplyCircleRegion();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF bounds = new RectangleF(1f, 1f, Math.Max(4f, Width - 2f), Math.Max(4f, Height - 2f));
            using (var brush = new SolidBrush(ThemePalette.Light.StatusErrorFill))
            using (var pen = new Pen(ThemePalette.CaptureFrame, 1.5f))
            {
                e.Graphics.FillEllipse(brush, bounds);
                e.Graphics.DrawEllipse(pen, bounds);
            }
        }

        /// <summary>Shows the dot at the corner of <paramref name="recordedArea"/> without stealing focus.</summary>
        internal void ShowAt(Rectangle recordedArea, Rectangle virtualScreen)
        {
            MoveTo(recordedArea, virtualScreen);
            if (!Visible)
            {
                WindowInterop.ShowWindow(Handle, WindowInterop.SW_SHOWNOACTIVATE);
            }
            Invalidate();
        }

        /// <summary>Moves the dot to follow a moved/resized <paramref name="recordedArea"/>.</summary>
        internal void MoveTo(Rectangle recordedArea, Rectangle virtualScreen)
        {
            int dpi = MonitorDpiForArea(recordedArea);
            int nextDiameter = Math.Max(12, (int)Math.Round(14.0 * dpi / 96.0));
            if (nextDiameter != _diameter)
            {
                _diameter = nextDiameter;
                Size = new Size(_diameter, _diameter);
                ApplyCircleRegion();
            }

            Point pos = RecordingMath.DotPosition(recordedArea, _diameter, virtualScreen);
            WindowInterop.SetWindowPos(
                Handle,
                WindowInterop.HWND_TOPMOST,
                pos.X,
                pos.Y,
                _diameter,
                _diameter,
                WindowInterop.SWP_NOACTIVATE | WindowInterop.SWP_SHOWWINDOW);
        }

        private void ApplyCircleRegion()
        {
            if (!IsHandleCreated) return;
            using var path = new GraphicsPath();
            path.AddEllipse(0, 0, _diameter, _diameter);
            Region?.Dispose();
            Region = new Region(path);
        }

        private static int MonitorDpiForArea(Rectangle area)
        {
            var pt = new WindowInterop.POINT
            {
                X = area.Left + area.Width / 2,
                Y = area.Top + area.Height / 2,
            };
            IntPtr monitor = WindowInterop.MonitorFromPoint(pt, WindowInterop.MONITOR_DEFAULTTONEAREST);
            if (monitor != IntPtr.Zero
                && WindowInterop.GetDpiForMonitor(monitor, WindowInterop.MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0
                && dpiX >= 96 && dpiX <= 480)
                return (int)dpiX;
            return 96;
        }
    }
}
