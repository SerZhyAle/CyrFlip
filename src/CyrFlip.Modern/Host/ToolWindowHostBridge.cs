#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Sza.UiKit.Controls;
using Sza.UiKit.Shell;

namespace CyrFlip.Modern.Host
{
    /// <summary>
    /// Host-side Win32, DPI, screen-placement, activation, and WPF visual-tree helpers shared by
    /// modern tool windows so declarative specs in <c>src/CyrFlip.Modern/Ui/</c> remain free of
    /// raw WPF or WinForms references.
    /// </summary>
    internal static class ToolWindowHostBridge
    {
        private sealed class TrackedWindow
        {
            public readonly WeakReference<Window> Window;
            public readonly string TypeName;

            public TrackedWindow(Window window, string typeName)
            {
                Window = new WeakReference<Window>(window);
                TypeName = typeName;
            }
        }

        private static readonly object TrackLock = new object();
        private static readonly List<TrackedWindow> TrackedWindows = new List<TrackedWindow>();

        internal static IntPtr GetHandle(Window? window)
        {
            if (window == null) return IntPtr.Zero;
            try { return new WindowInteropHelper(window).Handle; }
            catch { return IntPtr.Zero; }
        }

        internal static void ApplyToolWindowChrome(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            int ex = WindowInterop.GetWindowLong(hwnd, WindowInterop.GWL_EXSTYLE);
            if ((ex & WindowInterop.WS_EX_TOOLWINDOW) == 0)
                WindowInterop.SetWindowLong(hwnd, WindowInterop.GWL_EXSTYLE, ex | WindowInterop.WS_EX_TOOLWINDOW);
        }

        internal static void ApplyExcludeFromCapture(IntPtr hwnd)
        {
            if (hwnd != IntPtr.Zero)
                ScreenCapture.ExcludeFromCapture(hwnd);
        }

        internal static (double X, double Y) GetDpiScale(Visual visual)
        {
            try
            {
                DpiScale dpi = VisualTreeHelper.GetDpi(visual);
                return (dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0, dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0);
            }
            catch
            {
                return (1.0, 1.0);
            }
        }

        internal static Rectangle GetPhysicalBounds(Window window)
        {
            IntPtr hwnd = GetHandle(window);
            if (hwnd != IntPtr.Zero && WindowInterop.GetWindowRect(hwnd, out WindowInterop.RECT r))
                return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);

            (double sx, double sy) = GetDpiScale(window);
            double w = window.ActualWidth > 0 ? window.ActualWidth : (double.IsNaN(window.Width) ? 0 : window.Width);
            double h = window.ActualHeight > 0 ? window.ActualHeight : (double.IsNaN(window.Height) ? 0 : window.Height);
            int left = double.IsNaN(window.Left) ? 0 : (int)Math.Round(window.Left * sx);
            int top = double.IsNaN(window.Top) ? 0 : (int)Math.Round(window.Top * sy);
            return new Rectangle(left, top, Math.Max(0, (int)Math.Round(w * sx)), Math.Max(0, (int)Math.Round(h * sy)));
        }

        internal static System.Windows.WindowState MapToWpfWindowState(System.Windows.Forms.FormWindowState state)
            => state switch
            {
                System.Windows.Forms.FormWindowState.Minimized => System.Windows.WindowState.Minimized,
                System.Windows.Forms.FormWindowState.Maximized => System.Windows.WindowState.Maximized,
                _ => System.Windows.WindowState.Normal,
            };

        internal static System.Windows.Forms.FormWindowState MapToFormsWindowState(System.Windows.WindowState state)
            => state switch
            {
                System.Windows.WindowState.Minimized => System.Windows.Forms.FormWindowState.Minimized,
                System.Windows.WindowState.Maximized => System.Windows.Forms.FormWindowState.Maximized,
                _ => System.Windows.Forms.FormWindowState.Normal,
            };

        internal static void CenterOnWorkArea(Window window, int widthPx, int heightPx)
        {
            Rectangle area = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Control.MousePosition).WorkingArea;
            if (area.IsEmpty) return;

            (double sx, double sy) = GetDpiScale(window);
            int actualW = window.ActualWidth > 0 ? (int)Math.Round(window.ActualWidth * sx) : widthPx;
            int actualH = window.ActualHeight > 0 ? (int)Math.Round(window.ActualHeight * sy) : heightPx;
            Rectangle centered = ScreenPlacement.CenterIn(new System.Drawing.Size(actualW, actualH), area);
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = centered.Left / sx;
            window.Top = centered.Top / sy;
        }

        internal static void ApplyImportedSize(Window window, int widthPx, int heightPx, int minWidthPx, int minHeightPx)
        {
            (double sx, double sy) = GetDpiScale(window);
            Rectangle current = GetPhysicalBounds(window);
            int targetW = widthPx > 0 ? Math.Max(minWidthPx, widthPx) : current.Width;
            int targetH = heightPx > 0 ? Math.Max(minHeightPx, heightPx) : current.Height;
            Rectangle[] areas = System.Windows.Forms.Screen.AllScreens.Select(s => s.WorkingArea).ToArray();
            Rectangle clamped = ScreenPlacement.Clamp(new Rectangle(current.X, current.Y, targetW, targetH), areas);
            window.Left = clamped.Left / sx;
            window.Top = clamped.Top / sy;
            window.Width = clamped.Width / sx;
            window.Height = clamped.Height / sy;
        }

        /// <summary>
        /// Places a persistent tool window at its stored physical bounds, or centered at its default size on the
        /// cursor's working area, clamped into the working areas with minimum logical dimensions enforced.
        /// </summary>
        internal static void PlaceStoredOrCentered(
            Window window,
            int storedX,
            int storedY,
            int storedWidthPx,
            int storedHeightPx,
            int defaultLogicalWidth,
            int defaultLogicalHeight,
            int minLogicalWidth,
            int minLogicalHeight)
        {
            (double sx, double sy) = GetDpiScale(window);
            int minW = (int)Math.Round(minLogicalWidth * sx);
            int minH = (int)Math.Round(minLogicalHeight * sy);
            int width = storedWidthPx > 0 ? storedWidthPx : (int)Math.Round(defaultLogicalWidth * sx);
            int height = storedHeightPx > 0 ? storedHeightPx : (int)Math.Round(defaultLogicalHeight * sy);
            Rectangle bounds;
            if (storedX != int.MinValue && storedY != int.MinValue)
                bounds = new Rectangle(storedX, storedY, width, height);
            else
            {
                Rectangle area = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
                bounds = new Rectangle(area.Left + (area.Width - width) / 2, area.Top + (area.Height - height) / 2, width, height);
            }
            SetPhysicalBounds(window, bounds, minW, minH);
        }

        internal static void AttachActivationTracking(Window window, string registryTypeName)
        {
            if (string.IsNullOrEmpty(registryTypeName)) return;

            lock (TrackLock)
            {
                PruneDeadTrackedLocked();
                TrackedWindows.Add(new TrackedWindow(window, registryTypeName));
                CompanionSurfaceRegistry.ActiveModernWindowTypeName ??= GetActiveTrackedWindowTypeName;
            }

            window.Activated += (_, _) => CompanionSurfaceRegistry.NotifyWindowActivated(registryTypeName);
            window.Deactivated += (_, _) => CompanionSurfaceRegistry.NotifyWindowLeft();
            window.Closed += (_, _) =>
            {
                lock (TrackLock)
                {
                    TrackedWindows.RemoveAll(t => !t.Window.TryGetTarget(out Window? target) || ReferenceEquals(target, window));
                }
                CompanionSurfaceRegistry.NotifyWindowLeft();
            };
        }

        private static string? GetActiveTrackedWindowTypeName()
        {
            lock (TrackLock)
            {
                PruneDeadTrackedLocked();
                foreach (TrackedWindow item in TrackedWindows)
                {
                    if (item.Window.TryGetTarget(out Window? w) && w.IsActive)
                        return item.TypeName;
                }
            }
            return null;
        }

        private static void PruneDeadTrackedLocked()
            => TrackedWindows.RemoveAll(t => !t.Window.TryGetTarget(out _));

        /// <summary>Move and size a window to physical-pixel bounds, clamped to the working areas (CYRFLP-0175).</summary>
        internal static void SetPhysicalBounds(Window window, Rectangle bounds, int minWidthPx, int minHeightPx)
        {
            (double sx, double sy) = GetDpiScale(window);
            Rectangle[] areas = System.Windows.Forms.Screen.AllScreens.Select(s => s.WorkingArea).ToArray();
            var wanted = new Rectangle(bounds.X, bounds.Y, Math.Max(minWidthPx, bounds.Width), Math.Max(minHeightPx, bounds.Height));
            Rectangle clamped = ScreenPlacement.Clamp(wanted, areas);
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = clamped.Left / sx;
            window.Top = clamped.Top / sy;
            window.Width = clamped.Width / sx;
            window.Height = clamped.Height / sy;
        }

        /// <summary>
        /// Makes Enter answer a dialog whose wrapping text field holds one value (a link): the field keeps wrapping
        /// but stops taking line breaks, so the kit treats Enter as it does in a one-line field and a pasted line
        /// break is cut. The kit may have focused the field before it hands the dialog over, so the fields already
        /// built are set here and one built later is set when it takes the focus.
        /// </summary>
        internal static void AttachEnterAnswers(IntPtr dialogHwnd, string dialogId)
        {
            Window? dialog = FindDialog(dialogHwnd, dialogId);
            if (dialog == null) return;
            foreach (TextBox tb in FindVisualChildren<TextBox>(dialog)) tb.AcceptsReturn = false;
            dialog.AddHandler(
                Keyboard.GotKeyboardFocusEvent,
                new KeyboardFocusChangedEventHandler((_, e) =>
                {
                    if (e.NewFocus is TextBox focused) focused.AcceptsReturn = false;
                }),
                handledEventsToo: true);
        }

        /// <summary>
        /// Puts the caption of a dialog's rows above the field and gives the field the whole width. The kit does this
        /// by itself only when the row is too narrow for both, and has no setting that asks for it, so the same parts
        /// get the values of the kit's own narrow arrangement. It runs when the dialog is loaded: the rows are built
        /// by then and nothing is drawn yet, and the dialog's height follows its content.
        /// </summary>
        internal static void AttachCaptionAbove(IntPtr dialogHwnd, string dialogId)
        {
            Window? dialog = FindDialog(dialogHwnd, dialogId);
            if (dialog == null) return;
            if (dialog.IsLoaded) StackCaptions(dialog);
            else dialog.Loaded += (_, _) => StackCaptions(dialog);
        }

        private static void StackCaptions(FrameworkElement root)
        {
            double gap = root.TryFindResource("Metric.GroupGap") is double metric ? metric : 0;
            foreach (FrameworkElement part in FindVisualChildren<FrameworkElement>(root).ToList())
            {
                switch (part.Name)
                {
                    case "PART_Caption":
                        Grid.SetColumnSpan(part, 3);
                        part.MaxWidth = double.PositiveInfinity;
                        part.Margin = new Thickness(0, 0, 0, gap);
                        break;
                    case "PART_CaptionGap":
                        part.Visibility = Visibility.Collapsed;
                        break;
                    case "PART_EditorLine":
                        Grid.SetRow(part, 2);
                        Grid.SetColumn(part, 0);
                        Grid.SetColumnSpan(part, 3);
                        break;
                }
            }
        }

        private static Window? FindDialog(IntPtr dialogHwnd, string dialogId)
        {
            if (dialogHwnd == IntPtr.Zero || Application.Current == null) return null;
            Window? dialog = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => GetHandle(w) == dialogHwnd);
            return dialog != null && AutomationProperties.GetAutomationId(dialog) == dialogId ? dialog : null;
        }

        private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
        {
            var queue = new Queue<DependencyObject>();
            queue.Enqueue(root);
            while (queue.Count > 0)
            {
                DependencyObject current = queue.Dequeue();
                int count = VisualTreeHelper.GetChildrenCount(current);
                for (int i = 0; i < count; i++)
                {
                    DependencyObject child = VisualTreeHelper.GetChild(current, i);
                    if (child is T typed) yield return typed;
                    queue.Enqueue(child);
                }
            }
        }

        private sealed class HwndOwnerWindow : System.Windows.Forms.IWin32Window
        {
            public HwndOwnerWindow(IntPtr handle) => Handle = handle;
            public IntPtr Handle { get; }
        }

        internal static System.Windows.Forms.IWin32Window? CreateOwnerWindow(IntPtr hwnd)
            => hwnd == IntPtr.Zero ? null : new HwndOwnerWindow(hwnd);

        internal static void ActivateWindow(Window window)
        {
            IntPtr hwnd = GetHandle(window);
            if (hwnd != IntPtr.Zero)
                ForegroundActivator.Activate(hwnd);
            else
                window.Activate();
        }

        internal static void AttachQueryTextChanged(KitWindow window, Action<string> onChanged)
        {
            window.AddHandler(
                TextBoxBase.TextChangedEvent,
                new TextChangedEventHandler((_, e) =>
                {
                    if (e.OriginalSource is TextBox tb && !tb.IsReadOnly)
                        onChanged(tb.Text ?? "");
                }));
        }

        internal static void FocusFirstEditableTextBox(KitWindow window)
        {
            foreach (TextBox tb in FindVisualChildren<TextBox>(window))
            {
                if (!tb.IsVisible || !tb.IsEnabled || tb.IsReadOnly) continue;
                tb.Focus();
                Keyboard.Focus(tb);
                return;
            }
        }

        internal static void ClearFirstEditableTextBox(KitWindow window)
        {
            foreach (TextBox tb in FindVisualChildren<TextBox>(window))
            {
                if (!tb.IsVisible || !tb.IsEnabled || tb.IsReadOnly) continue;
                if (tb.Text.Length > 0) tb.Text = "";
                return;
            }
        }

        internal static void AttachSearchDownUpNavigation(KitWindow window, Func<bool> hasMatches)
        {
            window.PreviewKeyDown += (_, e) =>
            {
                if ((e.Key != Key.Down && e.Key != Key.Up) || Keyboard.Modifiers != ModifierKeys.None) return;
                if (!hasMatches()) return;
                if (!(Keyboard.FocusedElement is TextBox tb) || tb.IsReadOnly) return;

                KitList? list = FindVisualChildren<KitList>(window).FirstOrDefault(l => l.IsVisible && l.IsEnabled);
                if (list == null) return;
                if (!list.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)))
                    list.Focus();
                e.Handled = true;
            };
        }

        internal static void AttachSearchEnterShortcuts(
            KitWindow window,
            Func<bool> directPasteEnabled,
            Action<string> onRestoreByKey,
            Action<string> onPasteNowByKey,
            Func<string?> firstMatchKey)
        {
            window.PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                ModifierKeys mods = Keyboard.Modifiers;
                if (mods != ModifierKeys.None && mods != ModifierKeys.Shift) return;

                KitList? list = FindVisualChildren<KitList>(window).FirstOrDefault(l => l.IsVisible && l.IsEnabled);
                string? key = list?.Selection.Keys.FirstOrDefault();
                if (string.IsNullOrEmpty(key)) key = list?.Selection.CursorKey;

                if (mods == ModifierKeys.Shift)
                {
                    if (string.IsNullOrEmpty(key) && Keyboard.FocusedElement is TextBox tb && !tb.IsReadOnly)
                        key = firstMatchKey();
                    if (string.IsNullOrEmpty(key)) return;
                    onPasteNowByKey(key!);
                    e.Handled = true;
                    return;
                }

                if (list == null || string.IsNullOrEmpty(key)) return;
                if (!IsDescendantOf(Keyboard.FocusedElement as DependencyObject, list)) return;
                if (directPasteEnabled()) onPasteNowByKey(key!);
                else onRestoreByKey(key!);
                e.Handled = true;
            };
        }

        private static bool IsDescendantOf(DependencyObject? node, DependencyObject ancestor)
        {
            while (node != null)
            {
                if (ReferenceEquals(node, ancestor)) return true;
                node = VisualTreeHelper.GetParent(node);
            }
            return false;
        }
    }
}
#endif
