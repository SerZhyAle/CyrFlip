using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;

namespace CyrFlip
{
    /// <summary>
    /// The live desktop behind <c>window audit-layout</c> (ticket CYRFLP-0231): the window walk of the inspection verbs
    /// and <see cref="LayoutAuditReader"/>. A looking verb runs it in the caller's own process.
    /// </summary>
    internal sealed partial class CyrFlipContext
    {
        internal sealed class WindowAuditHost : IWindowAuditCommandHost
        {
            private readonly IWindowInspectCommandHost _windows;

            public WindowAuditHost(IWindowInspectCommandHost windows)
            {
                _windows = windows;
            }

            public ScreenshotSaver Saver { get; } = new ScreenshotSaver();

            public IReadOnlyList<DesktopWindowInfo> VisibleWindows() => _windows.VisibleWindows();

            public bool IsWindowReady(IntPtr window) => _windows.IsWindowReady(window);

            public bool IsWindowElevated(IntPtr window) => _windows.IsWindowElevated(window);

            public WindowReadResult ReadWindow(IntPtr window, CancellationToken token) => _windows.ReadWindow(window, token);

            public long ElapsedMs() => _windows.ElapsedMs();

            public Task DelayAsync(int milliseconds, CancellationToken token) => _windows.DelayAsync(milliseconds, token);

            public LayoutReadResult ReadLayout(IntPtr window, CancellationToken token) => LayoutAuditReader.Read(window, token);

            public AuditPicture? WindowPicture(IntPtr window) => LayoutAuditReader.Picture(window);

            public Size Measure(string text, AuditFont font, int width) => LayoutAuditReader.Measure(text, font, width);
        }
    }
}
