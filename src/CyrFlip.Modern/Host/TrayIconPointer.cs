#if !NETFRAMEWORK
using System;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace CyrFlip.Modern.Host
{
    /// <summary>
    /// The pointer over the tray icon (CYRFLP-0181). <c>KitTrayIcon</c> of <c>Sza.UiKit</c> 0.6.0 reports clicks only,
    /// while the hotkeys popup (S0059) opens on hover, so this listens to the shell's own callback on the icon's message
    /// window: it adds a hook beside the kit's, reads <c>WM_MOUSEMOVE</c> and never marks a message handled. The kit
    /// package is pinned, and <see cref="Attached"/> is false when its window is not where this expects it - the tray
    /// then works as before, without the hover.
    /// </summary>
    internal sealed class TrayIconPointer : IDisposable
    {
        /// <summary>The caption of the kit's message window, and the callback message it registers with the shell.</summary>
        internal const string KitWindowName = "Sza.UiKit tray icon";
        internal const int KitCallbackMessage = 0x8001;
        private const int WM_MOUSEMOVE = 0x0200;

        private static Action? _menuClosed;
        private static bool _menuHandlerRegistered;

        private readonly Action _onMove;
        private HwndSource? _source;

        /// <param name="onMove">The pointer moved over the icon.</param>
        /// <param name="onMenuClosed">A context menu of ours closed; the tray menu is one and the kit does not say so itself.</param>
        internal TrayIconPointer(Action onMove, Action onMenuClosed)
        {
            _onMove = onMove;
            _menuClosed = onMenuClosed;
            if (!_menuHandlerRegistered)
            {
                _menuHandlerRegistered = true;
                EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.ClosedEvent,
                    new RoutedEventHandler((_, _) => _menuClosed?.Invoke()));
            }
            _source = FindKitWindow();
            _source?.AddHook(OnMessage);
        }

        internal bool Attached => _source != null;

        internal IntPtr Handle => _source?.Handle ?? IntPtr.Zero;

        private static HwndSource? FindKitWindow()
        {
            foreach (PresentationSource item in PresentationSource.CurrentSources)
            {
                if (!(item is HwndSource source) || source.IsDisposed || source.Handle == IntPtr.Zero) continue;
                var caption = new StringBuilder(64);
                WindowInterop.GetWindowText(source.Handle, caption, caption.Capacity);
                if (string.Equals(caption.ToString(), KitWindowName, StringComparison.Ordinal)) return source;
            }
            return null;
        }

        private IntPtr OnMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message == KitCallbackMessage && (lParam.ToInt64() & 0xFFFF) == WM_MOUSEMOVE) _onMove();
            return IntPtr.Zero;
        }

        public void Dispose()
        {
            _menuClosed = null;
            HwndSource? source = _source;
            _source = null;
            if (source != null && !source.IsDisposed) source.RemoveHook(OnMessage);
        }
    }
}
#endif
