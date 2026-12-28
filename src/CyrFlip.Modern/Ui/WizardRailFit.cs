#if !NETFRAMEWORK
using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CyrFlip.Modern.Ui
{
    /// <summary>
    /// What the Sza.UiKit wizard does not offer itself: relabels its dismissing ("cancel") button to a
    /// caller-supplied caption such as "Skip" (CYRFLP-0311) and opens it scrolled to the top (CYRFLP-0329).
    /// </summary>
    internal static class WizardRailFit
    {
        /// <summary>
        /// Renames the wizard's dismissing ("cancel") button to <paramref name="caption"/>. When
        /// <paramref name="root"/> is a <see cref="Window"/>, re-applies the caption whenever the kit rebuilds
        /// the answer bar on step navigation, unsubscribing when the window closes.
        /// </summary>
        public static bool RelabelCancel(DependencyObject root, string caption)
        {
            Button? button = FindCancelButton(root);
            if (button == null) return false;
            ApplyCancelCaption(button, caption);
            if (root is Window window)
            {
                void OnLayout(object? _, EventArgs __)
                {
                    Button? current = FindCancelButton(window);
                    if (current != null) ApplyCancelCaption(current, caption);
                }
                window.LayoutUpdated += OnLayout;
                window.Closed += (_, _) => window.LayoutUpdated -= OnLayout;
            }
            return true;
        }

        /// <summary>
        /// Scrolls the dialog's outer body <see cref="ScrollViewer"/> back to the top so initial focus on a
        /// lower control (such as the language drop-down at 200+200 scale) does not open the tour scrolled down
        /// with the step title and left rail hidden (CYRFLP-0329). For a window, focus-driven scroll requests are
        /// also swallowed until the person's first input, because the kit's initial focus can land after the reset
        /// (CYRFLP-0493).
        /// </summary>
        public static bool ResetScroll(DependencyObject root)
        {
            ScrollViewer? scroll = FindFirst<ScrollViewer>(root);
            if (scroll == null) return false;
            scroll.ScrollToTop();
            if (root is Window window)
            {
                HoldTopUntilInput(window, scroll);
                void OnRendered(object? _, EventArgs __)
                {
                    window.ContentRendered -= OnRendered;
                    FindFirst<ScrollViewer>(window)?.ScrollToTop();
                }
                window.ContentRendered += OnRendered;
                window.Closed += (_, _) => window.ContentRendered -= OnRendered;
            }
            return true;
        }

        /// <summary>
        /// The request is stopped on the viewer's content: the viewer itself would act on it before the window
        /// ever saw it. A key press releases the hold and shows the focused control, so arrow keys never change
        /// a value that is out of view.
        /// </summary>
        private static void HoldTopUntilInput(Window window, ScrollViewer scroll)
        {
            if (scroll.Content is not FrameworkElement body) return;

            void Swallow(object _, RequestBringIntoViewEventArgs e) => e.Handled = true;
            void Release()
            {
                body.RequestBringIntoView -= Swallow;
                window.PreviewMouseDown -= OnMouse;
                window.PreviewMouseWheel -= OnWheel;
                window.PreviewKeyDown -= OnKey;
            }
            void OnMouse(object _, MouseButtonEventArgs __) => Release();
            void OnWheel(object _, MouseWheelEventArgs __) => Release();
            void OnKey(object _, KeyEventArgs e)
            {
                Release();
                if (e.Key != Key.Enter && e.Key != Key.Escape)
                    (Keyboard.FocusedElement as FrameworkElement)?.BringIntoView();
            }

            body.RequestBringIntoView += Swallow;
            window.PreviewMouseDown += OnMouse;
            window.PreviewMouseWheel += OnWheel;
            window.PreviewKeyDown += OnKey;
        }

        private static void ApplyCancelCaption(Button button, string caption)
        {
            string escaped = caption.Replace("_", "__");
            if (button.Content is DependencyObject contentRoot)
            {
                if (FindFirst<AccessText>(contentRoot) is AccessText access)
                {
                    if (!string.Equals(access.Text, escaped, StringComparison.Ordinal))
                        access.Text = escaped;
                }
                else if (FindFirst<TextBlock>(contentRoot) is TextBlock text)
                {
                    if (!string.Equals(text.Text, caption, StringComparison.Ordinal))
                        text.Text = caption;
                }
            }
            else if (button.Content is string s && !string.Equals(s, caption, StringComparison.Ordinal))
            {
                button.Content = caption;
            }
            if (!string.Equals(AutomationProperties.GetName(button), caption, StringComparison.Ordinal))
                AutomationProperties.SetName(button, caption);
        }

        private static Button? FindCancelButton(DependencyObject node)
        {
            if (node is Button button
                && string.Equals(AutomationProperties.GetAutomationId(button), "cancel", StringComparison.Ordinal))
                return button;
            foreach (object child in LogicalTreeHelper.GetChildren(node))
                if (child is DependencyObject next && FindCancelButton(next) is Button found)
                    return found;
            if (node is Visual visual)
            {
                int count = VisualTreeHelper.GetChildrenCount(visual);
                for (int i = 0; i < count; i++)
                    if (FindCancelButton(VisualTreeHelper.GetChild(visual, i)) is Button found)
                        return found;
            }
            return null;
        }

        private static T? FindFirst<T>(DependencyObject node) where T : DependencyObject
        {
            if (node is T match) return match;
            foreach (object child in LogicalTreeHelper.GetChildren(node))
                if (child is DependencyObject next && FindFirst<T>(next) is T found)
                    return found;
            if (node is Visual visual)
            {
                int count = VisualTreeHelper.GetChildrenCount(visual);
                for (int i = 0; i < count; i++)
                    if (FindFirst<T>(VisualTreeHelper.GetChild(visual, i)) is T found)
                        return found;
            }
            return null;
        }
    }
}
#endif
