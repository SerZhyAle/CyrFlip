#if !NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Sza.UiKit.Controls;
using Sza.UiKit.Model;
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

        /// <summary>
        /// Relocates the kit dialog's <c>?</c> help button from the top header band into the footer answer bar's
        /// leading panel and collapses the header band when it holds no header mark (CYRFLP-0432). Avoids leaving
        /// an otherwise empty row above the dialog's intro text and keeps the help icon aligned with the actions.
        /// </summary>
        internal static void AttachFooterHelpButton(IntPtr dialogHwnd, string dialogId)
        {
            Window? dialog = FindDialog(dialogHwnd, dialogId);
            if (dialog == null) return;
            if (dialog.IsLoaded) MoveHelpButtonToFooter(dialog);
            else dialog.Loaded += (_, _) => MoveHelpButtonToFooter(dialog);
        }

        internal static bool MoveHelpButtonToFooter(Window dialog)
        {
            if (dialog == null) return false;
            const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Type dialogType = dialog.GetType();
            var helpButton = dialogType.GetField("_helpButton", Hidden)?.GetValue(dialog) as Button;
            var headerBand = dialogType.GetField("_headerBand", Hidden)?.GetValue(dialog) as FrameworkElement;
            object? answerBar = dialogType.GetField("_answerBar", Hidden)?.GetValue(dialog);
            if (helpButton == null || headerBand == null || answerBar == null) return false;
            if (helpButton.Visibility != Visibility.Visible) return false;

            var startPanel = answerBar.GetType().GetField("_startPanel", Hidden)?.GetValue(answerBar) as Panel;
            if (startPanel == null) return false;
            if (ReferenceEquals(helpButton.Parent, startPanel)) return true;

            if (helpButton.Parent is Panel headerPanel)
                headerPanel.Children.Remove(helpButton);
            else if (helpButton.Parent is ContentControl contentParent && ReferenceEquals(contentParent.Content, helpButton))
                contentParent.Content = null;
            else if (helpButton.Parent is Decorator decoratorParent && ReferenceEquals(decoratorParent.Child, helpButton))
                decoratorParent.Child = null;
            else if (helpButton.Parent != null)
                return false;

            bool headerHasOtherVisible = headerBand is Panel bandPanel
                && bandPanel.Children.OfType<UIElement>().Any(c => c.Visibility == Visibility.Visible);
            if (!headerHasOtherVisible)
                headerBand.Visibility = Visibility.Collapsed;

            helpButton.VerticalAlignment = VerticalAlignment.Center;
            startPanel.Visibility = Visibility.Visible;
            startPanel.Children.Insert(0, helpButton);
            return true;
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

        private static readonly ConditionalWeakTable<Window, object> PathRowCaptionWiredDialogs =
            new ConditionalWeakTable<Window, object>();

        /// <summary>
        /// Stacks the caption above each <c>PathRowModel</c> editor in <paramref name="dialogId"/> and lifts the
        /// kit's 420-DIP cap on the path grid so long localized captions and Browse/Open folder buttons never
        /// overlap the path field (CYRFLP-0512). Re-applies on <c>ChoiceRowModel</c> changes because conditional
        /// groups realize their rows after the dialog's initial load.
        /// </summary>
        internal static void AttachPathRowCaptionAbove(IntPtr dialogHwnd, string dialogId)
        {
            Window? dialog = FindDialog(dialogHwnd, dialogId);
            if (dialog == null) return;
            if (dialog.IsLoaded) WirePathRowCaptionAbove(dialog);
            else dialog.Loaded += (_, _) => WirePathRowCaptionAbove(dialog);
        }

        internal static void WirePathRowCaptionAbove(Window dialog)
        {
            if (dialog == null) return;
            DependencyObject searchRoot = dialog.Content as DependencyObject ?? dialog;
            if (searchRoot is FrameworkElement rootElement)
                StackPathRowCaptions(rootElement);

            if (PathRowCaptionWiredDialogs.TryGetValue(dialog, out _)) return;

            var subscriptions = new List<(INotifyPropertyChanged Model, PropertyChangedEventHandler Handler)>();
            var seen = new List<object>();
            foreach (FrameworkElement element in FindVisualChildren<FrameworkElement>(searchRoot))
            {
                if (element.DataContext is not INotifyPropertyChanged npc) continue;
                if (!string.Equals(npc.GetType().FullName, "Sza.UiKit.Rows.ChoiceRowModel", StringComparison.Ordinal))
                    continue;
                if (seen.Any(s => ReferenceEquals(s, npc))) continue;
                seen.Add(npc);

                PropertyChangedEventHandler handler = (_, args) =>
                {
                    if (!string.IsNullOrEmpty(args.PropertyName)
                        && !string.Equals(args.PropertyName, "SelectedId", StringComparison.Ordinal)
                        && !string.Equals(args.PropertyName, "Value", StringComparison.Ordinal))
                        return;

                    dialog.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                    {
                        if ((dialog.Content as FrameworkElement ?? dialog) is FrameworkElement current)
                            StackPathRowCaptions(current);
                    }));
                };
                npc.PropertyChanged += handler;
                subscriptions.Add((npc, handler));
            }

            if (subscriptions.Count == 0) return;
            PathRowCaptionWiredDialogs.Add(dialog, subscriptions);
            dialog.Closed += (_, _) =>
            {
                foreach ((INotifyPropertyChanged model, PropertyChangedEventHandler handler) in subscriptions)
                    model.PropertyChanged -= handler;
                subscriptions.Clear();
            };
        }

        internal static int StackPathRowCaptions(FrameworkElement root)
        {
            int stacked = 0;
            foreach (FrameworkElement element in FindVisualChildren<FrameworkElement>(root).ToList())
            {
                if (!string.Equals(element.GetType().FullName, "Sza.UiKit.Rows.SettingRow", StringComparison.Ordinal))
                    continue;
                object? model = element.DataContext;
                if (model == null || !string.Equals(model.GetType().FullName, "Sza.UiKit.Rows.PathRowModel", StringComparison.Ordinal))
                    continue;

                element.HorizontalAlignment = HorizontalAlignment.Stretch;
                StackCaptions(element);
                foreach (FrameworkElement part in FindVisualChildren<FrameworkElement>(element).ToList())
                {
                    if (part.Name == "PART_EditorLine")
                    {
                        part.MaxWidth = double.PositiveInfinity;
                    }
                    else if (part is TextBox && VisualTreeHelper.GetParent(part) is Grid pathGrid)
                    {
                        pathGrid.HorizontalAlignment = HorizontalAlignment.Stretch;
                        pathGrid.MaxWidth = double.PositiveInfinity;
                    }
                }
                stacked++;
            }
            return stacked;
        }

        private static readonly ConditionalWeakTable<Window, object> StaleErrorWiredDialogs =
            new ConditionalWeakTable<Window, object>();

        /// <summary>
        /// Clears the kit dialog's stale "Set a shortcut first." note line as soon as a valid shortcut is pressed
        /// inside the shortcut row. Sza.UiKit 0.17.1 (and 0.18.0) keeps the dialog-level refusal banner after
        /// <c>ShortcutRowModel.TakeChord</c> accepts a chord or updates the draft.
        /// </summary>
        internal static void AttachClearStaleShortcutError(IntPtr dialogHwnd, string dialogId, string uiLanguage)
        {
            Window? dialog = FindDialog(dialogHwnd, dialogId);
            if (dialog == null) return;
            string staleMessage = Localization.Translate(uiLanguage, "Set a shortcut first.");
            if (dialog.IsLoaded) WireClearStaleShortcutError(dialog, staleMessage);
            else dialog.Loaded += (_, _) => WireClearStaleShortcutError(dialog, staleMessage);
        }

        internal static bool WireClearStaleShortcutError(Window dialog, string staleMessage)
        {
            if (dialog == null || string.IsNullOrEmpty(staleMessage)) return false;
            if (StaleErrorWiredDialogs.TryGetValue(dialog, out _)) return true;

            const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Type dialogType = dialog.GetType();
            PropertyInfo? lineTextProp = dialogType.GetProperty("LineText", Hidden);
            MethodInfo? showLineMethod = dialogType.GetMethod("ShowLine", Hidden, null, new[] { typeof(string), typeof(Tone) }, null);
            if (lineTextProp == null || showLineMethod == null) return false;

            var subscriptions = new List<(INotifyPropertyChanged Model, PropertyChangedEventHandler Handler)>();
            var seen = new List<object>();
            PropertyInfo? shownProp = null;

            DependencyObject searchRoot = dialog.Content as DependencyObject ?? dialog;
            foreach (FrameworkElement element in FindVisualChildren<FrameworkElement>(searchRoot))
            {
                if (element.DataContext is not INotifyPropertyChanged npc) continue;
                Type dataType = npc.GetType();
                if (!string.Equals(dataType.FullName, "Sza.UiKit.Rows.ShortcutRowModel", StringComparison.Ordinal))
                    continue;
                if (seen.Any(s => ReferenceEquals(s, npc))) continue;
                seen.Add(npc);

                shownProp ??= dataType.GetProperty("Shown", Hidden);
                if (shownProp == null) return false;

                PropertyInfo currentShownProp = shownProp;
                PropertyChangedEventHandler handler = (sender, args) =>
                {
                    if (!string.IsNullOrEmpty(args.PropertyName)
                        && !string.Equals(args.PropertyName, "Shown", StringComparison.Ordinal)
                        && !string.Equals(args.PropertyName, "Value", StringComparison.Ordinal))
                        return;

                    string? shown = currentShownProp.GetValue(sender) as string;
                    if (string.IsNullOrWhiteSpace(shown)
                        || !Hotkey.TryParse(shown!, out Hotkey parsed)
                        || HotkeyRules.Check(parsed).Refused)
                        return;

                    if (string.Equals(lineTextProp.GetValue(dialog) as string, staleMessage, StringComparison.Ordinal))
                        showLineMethod.Invoke(dialog, new object[] { "", Tone.Neutral });
                };
                npc.PropertyChanged += handler;
                subscriptions.Add((npc, handler));
            }

            if (subscriptions.Count == 0) return false;
            StaleErrorWiredDialogs.Add(dialog, subscriptions);
            dialog.Closed += (_, _) =>
            {
                foreach ((INotifyPropertyChanged model, PropertyChangedEventHandler handler) in subscriptions)
                    model.PropertyChanged -= handler;
                subscriptions.Clear();
            };
            return true;
        }

        /// <summary>
        /// Hides the row-count number rendered inside every <c>Sza.UiKit.Rows.GroupBlock</c> header of
        /// <paramref name="window"/> (CYRFLP-0318, CYRFLP-0321). The kit counts every visual row (notes, buttons,
        /// spacers) rather than user items, and has no property to turn the count off.
        /// </summary>
        internal static void AttachHideGroupRowCounts(Window window)
        {
            if (window == null) return;
            Type? groupBlockType = typeof(KitWindow).Assembly.GetType("Sza.UiKit.Rows.GroupBlock", throwOnError: false);
            if (groupBlockType == null || window.Resources.Contains(groupBlockType)) return;

            Style? baseStyle = window.TryFindResource(groupBlockType) as Style;
            if (baseStyle == null)
            {
                var theme = Application.LoadComponent(
                    new Uri("/Sza.UiKit;component/themes/generic.xaml", UriKind.Relative)) as ResourceDictionary;
                baseStyle = theme?[groupBlockType] as Style;
            }
            if (baseStyle == null) return;

            var style = new Style(groupBlockType, baseStyle);
            style.Setters.Add(new EventSetter(FrameworkElement.LoadedEvent, new RoutedEventHandler(OnGroupBlockLoaded)));
            window.Resources[groupBlockType] = style;
        }

        private static void OnGroupBlockLoaded(object sender, RoutedEventArgs e)
        {
            if (sender is Control block)
                HideGroupRowCount(block);
        }

        internal static bool HideGroupRowCount(Control block)
        {
            if (block.Template?.FindName("PART_Header", block) is not FrameworkElement header)
                return false;

            bool hidden = false;
            foreach (TextBlock text in FindVisualChildren<TextBlock>(header))
            {
                if (!string.Equals(
                        BindingOperations.GetBinding(text, TextBlock.TextProperty)?.Path?.Path,
                        "RowCountText",
                        StringComparison.Ordinal))
                    continue;

                text.Visibility = Visibility.Collapsed;
                if (text.Parent is StackPanel panel
                    && panel.Children.OfType<UIElement>().All(child =>
                        ReferenceEquals(child, text) || (child is Border border && border.Child == null)))
                {
                    panel.Visibility = Visibility.Collapsed;
                }
                hidden = true;
            }
            return hidden;
        }

        private static Window? FindDialog(IntPtr dialogHwnd, string dialogId)
        {
            if (dialogHwnd == IntPtr.Zero) return null;
            Window? dialog = System.Windows.Interop.HwndSource.FromHwnd(dialogHwnd)?.RootVisual as Window;
            if (dialog == null && Application.Current != null && Application.Current.Dispatcher.CheckAccess())
                dialog = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => GetHandle(w) == dialogHwnd);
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

        internal static void AttachSearchDownUpNavigation(
            KitWindow window,
            Func<bool> hasMatches,
            Func<string?>? firstMatchKey = null)
        {
            window.PreviewKeyDown += (_, e) =>
            {
                if ((e.Key != Key.Down && e.Key != Key.Up) || Keyboard.Modifiers != ModifierKeys.None) return;
                if (!hasMatches()) return;
                if (!(Keyboard.FocusedElement is TextBox tb) || tb.IsReadOnly) return;

                KitList? list = FindVisualChildren<KitList>(window).FirstOrDefault(l => l.IsVisible && l.IsEnabled);
                if (list == null) return;
                FocusSearchResultRow(list, firstMatchKey?.Invoke());
                e.Handled = true;
            };
        }

        internal static bool FocusSearchResultRow(KitList list, string? fallbackKey)
        {
            if (list == null) return false;
            ListBox? listBox = FindVisualChildren<ListBox>(list).FirstOrDefault();

            string? key = list.Selection.Keys.FirstOrDefault();
            if (string.IsNullOrEmpty(key))
            {
                string? targetKey = !string.IsNullOrEmpty(list.Selection.CursorKey)
                    ? list.Selection.CursorKey
                    : fallbackKey;
                if (!string.IsNullOrEmpty(targetKey))
                    list.Selection.Select(new[] { targetKey! });

                if (list.Selection.Keys.Count == 0
                    && !string.IsNullOrEmpty(fallbackKey)
                    && !string.Equals(targetKey, fallbackKey, StringComparison.Ordinal))
                {
                    list.Selection.Select(new[] { fallbackKey! });
                }

                if (list.Selection.Keys.Count == 0 && listBox != null)
                {
                    foreach (object? item in listBox.Items)
                    {
                        if (IsGroupRowData(item)) continue;
                        string? rowKey = ExtractRowKey(item);
                        if (!string.IsNullOrEmpty(rowKey))
                        {
                            list.Selection.Select(new[] { rowKey! });
                            break;
                        }
                    }
                }

                key = list.Selection.Keys.FirstOrDefault() ?? list.Selection.CursorKey;
            }

            if (!string.IsNullOrEmpty(key))
                list.ScrollTo(key!);

            list.Activate();

            if (listBox != null)
            {
                ListBoxItem? rowContainer = ResolveRowContainer(listBox);
                if (rowContainer != null && rowContainer.Focusable && rowContainer.IsEnabled)
                {
                    rowContainer.Focus();
                    Keyboard.Focus(rowContainer);
                    return true;
                }

                listBox.Focus();
                Keyboard.Focus(listBox);
                return true;
            }

            return list.Focus();
        }

        private static ListBoxItem? ResolveRowContainer(ListBox listBox)
        {
            ListBoxItem? container = listBox.SelectedItem != null
                ? listBox.ItemContainerGenerator.ContainerFromItem(listBox.SelectedItem) as ListBoxItem
                : null;
            if (container != null) return container;

            if (listBox.Items.Count == 0) return null;
            listBox.UpdateLayout();

            if (listBox.SelectedItem != null)
                container = listBox.ItemContainerGenerator.ContainerFromItem(listBox.SelectedItem) as ListBoxItem;

            return container ?? listBox.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem;
        }

        internal static void AttachSearchEnterShortcuts(
            KitWindow window,
            Func<bool> directPasteEnabled,
            Action<string> onRestoreByKey,
            Action<string> onPasteNowByKey,
            Func<string?> firstMatchKey)
        {
            window.AddHandler(
                Keyboard.GotKeyboardFocusEvent,
                new KeyboardFocusChangedEventHandler((_, e) =>
                    SyncFocusedListItemSelection(window, e.NewFocus as DependencyObject)),
                handledEventsToo: true);

            window.PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                ModifierKeys mods = Keyboard.Modifiers;
                if (mods != ModifierKeys.None && mods != ModifierKeys.Shift) return;

                DependencyObject? focused = Keyboard.FocusedElement as DependencyObject;
                KitList? list = FindVisualChildren<KitList>(window).FirstOrDefault(l => l.IsVisible && l.IsEnabled);
                ListBox? listBox = list != null ? FindVisualChildren<ListBox>(list).FirstOrDefault() : null;
                string? key = ResolveSearchEnterKey(list, listBox, focused, mods, firstMatchKey);

                if (mods == ModifierKeys.Shift)
                {
                    if (string.IsNullOrEmpty(key)) return;
                    onPasteNowByKey(key!);
                    e.Handled = true;
                    return;
                }

                if (list == null || string.IsNullOrEmpty(key)) return;
                if (!IsFocusInsideListBody(focused, list, listBox)) return;
                if (directPasteEnabled()) onPasteNowByKey(key!);
                else onRestoreByKey(key!);
                e.Handled = true;
            };
        }

        internal static bool SyncFocusedListItemSelection(KitWindow window, DependencyObject? focused)
        {
            if (window == null || focused == null) return false;
            KitList? list = FindVisualChildren<KitList>(window).FirstOrDefault(l => l.IsVisible && l.IsEnabled);
            return list != null && SyncFocusedListItemSelection(list, focused);
        }

        internal static bool SyncFocusedListItemSelection(KitList list, DependencyObject? focused)
        {
            if (list == null || focused == null) return false;
            if (list.Selection.Keys.Count > 0) return false;
            ListBox? listBox = FindVisualChildren<ListBox>(list).FirstOrDefault();
            if (listBox == null) return false;

            string? rowKey = TryGetFocusedListRowKey(focused, listBox);
            if (string.IsNullOrEmpty(rowKey)) return false;

            list.Selection.Select(new[] { rowKey! });
            return list.Selection.Keys.Count > 0;
        }

        internal static string? TryGetFocusedListRowKey(DependencyObject? focused, ListBox listBox)
        {
            if (focused == null || listBox == null) return null;
            ListBoxItem? item = FindVisualAncestor<ListBoxItem>(focused, listBox);
            if (item == null || IsGroupRowData(item.DataContext)) return null;

            string? id = AutomationProperties.GetAutomationId(item);
            if (!string.IsNullOrEmpty(id)) return id;

            return ExtractRowKey(item.DataContext);
        }

        internal static string? ResolveSearchEnterKey(
            KitList? list,
            ListBox? listBox,
            DependencyObject? focused,
            ModifierKeys mods,
            Func<string?> firstMatchKey)
        {
            string? key = list?.Selection.Keys.FirstOrDefault();
            if (string.IsNullOrEmpty(key)) key = list?.Selection.CursorKey;
            if (string.IsNullOrEmpty(key) && listBox != null && focused != null)
                key = TryGetFocusedListRowKey(focused, listBox);
            if (string.IsNullOrEmpty(key) && mods == ModifierKeys.Shift && focused is TextBox tb && !tb.IsReadOnly)
                key = firstMatchKey();
            return string.IsNullOrEmpty(key) ? null : key;
        }

        internal static bool IsFocusInsideListBody(DependencyObject? focused, KitList list, ListBox? listBox)
        {
            if (focused == null) return false;
            if (listBox != null)
                return IsDescendantOf(focused, listBox) || ReferenceEquals(focused, list);
            return IsDescendantOf(focused, list);
        }

        private static bool IsGroupRowData(object? data)
        {
            if (data == null) return false;
            PropertyInfo? isGroupProp = data.GetType().GetProperty("IsGroup", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            return isGroupProp?.GetValue(data) is bool isGroup && isGroup;
        }

        private static string? ExtractRowKey(object? data)
        {
            if (data == null) return null;
            PropertyInfo? keyProp = data.GetType().GetProperty("Key", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            return keyProp?.GetValue(data) as string;
        }

        /// <summary>
        /// Evaluates a key press inside a single-line submit text box: Escape cancels while an operation is running,
        /// Enter submits without details, and Shift+Enter submits with details. Other keys and modifiers pass through.
        /// </summary>
        internal static bool HandleSingleLineSubmitKey(
            Key key,
            ModifierKeys modifiers,
            Func<bool>? onCancel,
            Action<bool> onSubmit)
        {
            if (key == Key.Escape && onCancel != null && onCancel())
                return true;
            if (key != Key.Enter)
                return false;
            if (modifiers != ModifierKeys.None && modifiers != ModifierKeys.Shift)
                return false;
            onSubmit(modifiers == ModifierKeys.Shift);
            return true;
        }

        /// <summary>
        /// Attaches Enter (submit), Shift+Enter (submit with details), and Escape (optional cancel while busy)
        /// handling to the single-line <see cref="TextSetting"/> row matching <paramref name="rowId"/> inside a
        /// settings <see cref="KitWindow"/>. Updates the text binding source and commits the edit before
        /// submitting so <c>RowModel.Refresh()</c> clears the field and later focus loss does not re-commit
        /// stale text.
        /// </summary>
        internal static void AttachTextRowSubmit(
            KitWindow window,
            string rowId,
            Action<string, bool, IPageSession?> onSubmit,
            Func<bool>? onCancel = null)
        {
            window.PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter && e.Key != Key.Escape) return;
                TextBox? tb = e.OriginalSource as TextBox ?? Keyboard.FocusedElement as TextBox;
                if (tb == null || tb.IsReadOnly) return;
                if (!TryGetTextRowTarget(tb.DataContext, rowId, out IPageSession? session)) return;

                if (!HandleSingleLineSubmitKey(e.Key, Keyboard.Modifiers, onCancel, details =>
                {
                    string text = tb.Text ?? "";
                    tb.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
                    CommitTextRowEdit(tb.DataContext);
                    onSubmit(text, details, session);
                }))
                    return;

                e.Handled = true;
            };
        }

        internal static bool TryGetTextRowTarget(object? dataContext, string rowId, out IPageSession? session)
        {
            session = null;
            if (dataContext == null) return false;
            Type type = dataContext.GetType();
            PropertyInfo? idProp = type.GetProperty("Id", BindingFlags.Instance | BindingFlags.Public);
            if (idProp?.GetValue(dataContext) is not string id || !string.Equals(id, rowId, StringComparison.Ordinal))
                return false;
            PropertyInfo? scopeProp = type.GetProperty("Scope", BindingFlags.Instance | BindingFlags.Public);
            object? scope = scopeProp?.GetValue(dataContext);
            if (scope != null)
            {
                PropertyInfo? sessionProp = scope.GetType().GetProperty("Session", BindingFlags.Instance | BindingFlags.Public);
                session = sessionProp?.GetValue(scope) as IPageSession;
            }
            return true;
        }

        /// <summary>
        /// Commits an in-progress edit on a kit <c>TextRowModel</c> so <c>RowModel.IsEditing</c> returns to false
        /// before the submit handler runs; otherwise <c>RowModel.Refresh()</c> skips <c>ReadValue()</c> (leaving
        /// the submitted text uncleared) and a later focus loss re-commits the stale text (CYRFLP-0575).
        /// </summary>
        internal static bool CommitTextRowEdit(object? dataContext)
        {
            if (dataContext == null) return false;
            MethodInfo? commit = dataContext.GetType().GetMethod(
                "CommitEdit",
                BindingFlags.Instance | BindingFlags.Public,
                null,
                Type.EmptyTypes,
                null);
            if (commit == null) return false;
            commit.Invoke(dataContext, null);
            return true;
        }

        private static DependencyObject? GetParent(DependencyObject node)
            => node is Visual || node is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);

        private static T? FindVisualAncestor<T>(DependencyObject? node, DependencyObject stopAt) where T : DependencyObject
        {
            while (node != null && !ReferenceEquals(node, stopAt))
            {
                if (node is T typed) return typed;
                node = GetParent(node);
            }
            return null;
        }

        private static bool IsDescendantOf(DependencyObject? node, DependencyObject ancestor)
        {
            while (node != null)
            {
                if (ReferenceEquals(node, ancestor)) return true;
                node = GetParent(node);
            }
            return false;
        }
    }
}
#endif
