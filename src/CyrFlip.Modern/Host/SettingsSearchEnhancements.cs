#if !NETFRAMEWORK
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Sza.UiKit.Shell;

namespace CyrFlip.Modern.Host
{
    /// <summary>
    /// Host-side search enhancements for the WPF Settings <see cref="KitWindow"/> (CYRFLP-0323):
    /// collapses duplicate result rows that share page, group, and caption; removes a repeated second
    /// line on page hits or any hit whose detail equals its caption; and briefly highlights the row or
    /// group opened from a search hit without altering layout or modifying the vendored <c>Sza.UiKit</c> package.
    /// </summary>
    internal static class SettingsSearchEnhancements
    {
        internal const string HighlightElementName = "CyrFlipSearchHighlight";
        internal static readonly TimeSpan HighlightHoldDuration = TimeSpan.FromMilliseconds(1400);
        internal static readonly TimeSpan HighlightFadeDuration = TimeSpan.FromMilliseconds(400);

        private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly ConditionalWeakTable<KitWindow, Attachment> Attached
            = new ConditionalWeakTable<KitWindow, Attachment>();

        internal static void Attach(KitWindow window)
        {
            if (window == null) return;
            if (Attached.TryGetValue(window, out _)) return;

            PropertyInfo? railProp = typeof(KitWindow).GetProperty("Rail", AnyInstance);
            if (railProp?.GetValue(window) is not ListBox rail) return;

            var attachment = new Attachment(window, rail);
            Attached.Add(window, attachment);
        }

        internal static bool HasActiveHighlight(DependencyObject root)
        {
            if (root == null) return false;
            foreach (FrameworkElement el in FindVisualChildren<FrameworkElement>(root))
            {
                if (string.Equals(el.Name, HighlightElementName, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        /// <summary>The pieces of a caption a line break may not split: cut at spaces and after hyphens.</summary>
        internal static IEnumerable<string> UnbreakableParts(string caption)
        {
            int start = 0;
            for (int i = 0; i < caption.Length; i++)
            {
                bool space = char.IsWhiteSpace(caption[i]) && caption[i] != '\u00A0';
                if (!space && caption[i] != '-') continue;
                int end = space ? i : i + 1;
                if (end > start) yield return caption.Substring(start, end - start);
                start = i + 1;
            }
            if (start < caption.Length) yield return caption.Substring(start);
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

        private sealed class Attachment
        {
            private readonly KitWindow _window;
            private readonly ListBox _rail;
            private readonly Control? _searchBox;
            private readonly FrameworkElement? _shellView;
            private readonly PropertyInfo? _searchPromptProp;
            private readonly PropertyInfo? _derivedRailWidthProp;
            private readonly MethodInfo? _updateDerivedRailWidthMethod;
            private readonly DependencyPropertyDescriptor? _promptDescriptor;
            private readonly DependencyPropertyDescriptor? _railWidthDescriptor;
            private readonly Type? _navRailRowType;
            private readonly MethodInfo? _setRowsMethod;
            private readonly EventInfo? _hitEvent;
            private readonly Delegate? _hitDelegate;
            private readonly DependencyPropertyDescriptor? _itemsSourceDescriptor;
            private readonly PropertyInfo? _rowKindProp;
            private readonly PropertyInfo? _rowCaptionProp;
            private readonly PropertyInfo? _rowDetailPageProp;
            private readonly PropertyInfo? _rowDetailGroupProp;
            private readonly PropertyInfo? _rowDetailTextProp;
            private readonly PropertyInfo? _rowHitProp;
            private readonly PropertyInfo? _hitPageIdProp;
            private readonly PropertyInfo? _hitGroupIdProp;
            private readonly PropertyInfo? _hitRowIdProp;
            private readonly PropertyInfo? _hitJumpProp;
            private readonly PropertyInfo? _eventArgsRowProp;

            private readonly DispatcherTimer _holdTimer;
            private bool _filtering;
            private bool _fittingRail;
            private bool _fitScheduled;
            private bool _closed;
            private int _highlightGeneration;
            private Border? _activeHighlight;
            private Panel? _activeHighlightHost;

            public Attachment(KitWindow window, ListBox rail)
            {
                _window = window;
                _rail = rail;
                Type windowType = typeof(KitWindow);
                _searchBox = windowType.GetProperty("SearchBoxControl", AnyInstance)?.GetValue(window) as Control;
                _shellView = windowType.GetField("_view", AnyInstance)?.GetValue(window) as FrameworkElement;
                _searchPromptProp = _searchBox?.GetType().GetProperty("Prompt", AnyInstance);
                _derivedRailWidthProp = windowType.GetProperty("DerivedRailWidth", AnyInstance);
                _updateDerivedRailWidthMethod = windowType.GetMethod("UpdateDerivedRailWidth", AnyInstance);
                Type railType = rail.GetType();
                Assembly kitAssembly = typeof(KitWindow).Assembly;
                _navRailRowType = kitAssembly.GetType("Sza.UiKit.Shell.NavRailRow", throwOnError: false);
                _setRowsMethod = railType.GetMethod("SetRows", AnyInstance);

                if (_navRailRowType != null)
                {
                    _rowKindProp = _navRailRowType.GetProperty("Kind", AnyInstance);
                    _rowCaptionProp = _navRailRowType.GetProperty("Caption", AnyInstance);
                    _rowDetailPageProp = _navRailRowType.GetProperty("DetailPage", AnyInstance);
                    _rowDetailGroupProp = _navRailRowType.GetProperty("DetailGroup", AnyInstance);
                    _rowDetailTextProp = _navRailRowType.GetProperty("DetailText", AnyInstance);
                    _rowHitProp = _navRailRowType.GetProperty("Hit", AnyInstance);
                }

                Type? hitType = kitAssembly.GetType("Sza.UiKit.Shell.SearchHit", throwOnError: false);
                if (hitType != null)
                {
                    _hitPageIdProp = hitType.GetProperty("PageId", AnyInstance);
                    _hitGroupIdProp = hitType.GetProperty("GroupId", AnyInstance);
                    _hitRowIdProp = hitType.GetProperty("RowId", AnyInstance);
                    _hitJumpProp = hitType.GetProperty("Jump", AnyInstance);
                }

                _holdTimer = new DispatcherTimer { Interval = HighlightHoldDuration };
                _holdTimer.Tick += OnHoldTimerTick;

                _itemsSourceDescriptor = DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty, typeof(ListBox));
                _itemsSourceDescriptor?.AddValueChanged(_rail, OnItemsSourceChanged);

                _hitEvent = railType.GetEvent("HitRequested", AnyInstance);
                Type? eventArgsType = kitAssembly.GetType("Sza.UiKit.Shell.NavRailEventArgs", throwOnError: false);
                _eventArgsRowProp = eventArgsType?.GetProperty("Row", AnyInstance);
                if (_hitEvent?.EventHandlerType != null && _eventArgsRowProp != null)
                {
                    MethodInfo? handlerMethod = typeof(Attachment).GetMethod(nameof(OnHitRequested), BindingFlags.Instance | BindingFlags.NonPublic);
                    if (handlerMethod != null)
                    {
                        _hitDelegate = Delegate.CreateDelegate(_hitEvent.EventHandlerType, this, handlerMethod, throwOnBindFailure: false);
                        if (_hitDelegate != null)
                            _hitEvent.GetAddMethod(nonPublic: true)?.Invoke(_rail, new object[] { _hitDelegate });
                    }
                }

                if (_searchBox != null && _derivedRailWidthProp != null && _updateDerivedRailWidthMethod != null)
                {
                    if (_searchBox.GetType().GetField("PromptProperty", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(null) is DependencyProperty promptDp)
                    {
                        _promptDescriptor = DependencyPropertyDescriptor.FromProperty(promptDp, _searchBox.GetType());
                        _promptDescriptor?.AddValueChanged(_searchBox, OnRailFitInputsChanged);
                    }
                    if (_shellView?.GetType().GetField("RailWidthProperty", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(null) is DependencyProperty railWidthDp)
                    {
                        _railWidthDescriptor = DependencyPropertyDescriptor.FromProperty(railWidthDp, _shellView.GetType());
                        _railWidthDescriptor?.AddValueChanged(_shellView, OnRailFitInputsChanged);
                    }
                    _searchBox.SizeChanged += OnWindowSizeChanged;
                    _rail.SizeChanged += OnWindowSizeChanged;
                    _window.Loaded += OnWindowLoaded;
                    _window.SizeChanged += OnWindowSizeChanged;
                    if (_window.IsLoaded) ScheduleFitRailToSearchPrompt();
                }

                _window.Closed += OnWindowClosed;
            }

            private void OnWindowClosed(object? sender, EventArgs e)
            {
                _closed = true;
                _window.Closed -= OnWindowClosed;
                _window.Loaded -= OnWindowLoaded;
                _window.SizeChanged -= OnWindowSizeChanged;
                if (_searchBox != null) _searchBox.SizeChanged -= OnWindowSizeChanged;
                _rail.SizeChanged -= OnWindowSizeChanged;
                if (_searchBox != null) _promptDescriptor?.RemoveValueChanged(_searchBox, OnRailFitInputsChanged);
                if (_shellView != null) _railWidthDescriptor?.RemoveValueChanged(_shellView, OnRailFitInputsChanged);
                _itemsSourceDescriptor?.RemoveValueChanged(_rail, OnItemsSourceChanged);
                if (_hitEvent != null && _hitDelegate != null)
                    _hitEvent.GetRemoveMethod(nonPublic: true)?.Invoke(_rail, new object[] { _hitDelegate });
                _holdTimer.Tick -= OnHoldTimerTick;
                ClearHighlight();
            }

            private void OnWindowLoaded(object? sender, RoutedEventArgs e)
            {
                FitRailToSearchPrompt();
                ScheduleFitRailToSearchPrompt();
            }

            private void OnWindowSizeChanged(object? sender, SizeChangedEventArgs e) => ScheduleFitRailToSearchPrompt();

            private void OnRailFitInputsChanged(object? sender, EventArgs e)
            {
                if (_fittingRail) return;
                ScheduleFitRailToSearchPrompt();
            }

            private void ScheduleFitRailToSearchPrompt()
            {
                if (_closed || _fitScheduled) return;
                _fitScheduled = true;
                _window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    _fitScheduled = false;
                    FitRailToSearchPrompt();
                }));
            }

            /// <summary>
            /// Widens the derived navigation rail when the localized search placeholder or the longest
            /// unbreakable part of a page caption does not fit its cell (CYRFLP-0330, CYRFLP-0363). The kit
            /// measures unrealized rows without the inherited font, so large text left the rail at its minimum.
            /// Widths come from layout slots: <c>ActualWidth</c> of a clipped TextBlock reports the unclipped text.
            /// A user-dragged rail width still wins.
            /// </summary>
            private void FitRailToSearchPrompt()
            {
                if (_closed || _fittingRail || _searchBox == null || _shellView == null
                    || _searchPromptProp == null || _derivedRailWidthProp == null || _updateDerivedRailWidthMethod == null)
                    return;

                Border? treePane = FindVisualChildren<Border>(_shellView)
                    .FirstOrDefault(b => string.Equals(b.Name, "PART_TreePane", StringComparison.Ordinal));
                if (treePane == null || treePane.ActualWidth <= 0) return;

                double needed = Math.Max(PromptRailWidth(treePane), CaptionRailWidth(treePane));

                // Keep the page readable: the rail takes at most half of the window (more only as a drawer).
                double windowWidth = _shellView.ActualWidth;
                if (windowWidth > 0)
                {
                    bool drawer = _shellView.GetType().GetProperty("IsNarrowMode", AnyInstance)?.GetValue(_shellView) is true;
                    needed = Math.Min(needed, Math.Floor(windowWidth * (drawer ? 0.85 : 0.5)));
                }

                double currentDerived = _derivedRailWidthProp.GetValue(_window) is double d ? d : 0;
                if (needed <= currentDerived + 0.5) return;

                _fittingRail = true;
                try
                {
                    _updateDerivedRailWidthMethod.Invoke(_window, new object[] { needed });
                }
                finally
                {
                    _fittingRail = false;
                }
            }

            private double PromptRailWidth(Border treePane)
            {
                string prompt = _searchPromptProp?.GetValue(_searchBox) as string ?? "";
                if (string.IsNullOrEmpty(prompt)) return 0;

                TextBlock? block = FindVisualChildren<TextBlock>(_searchBox!)
                    .FirstOrDefault(tb => string.Equals(tb.Text, prompt, StringComparison.Ordinal));
                if (block == null || block.Visibility != Visibility.Visible
                    || VisualTreeHelper.GetParent(block) is not FrameworkElement cell) return 0;

                double cellWidth = LayoutInformation.GetLayoutSlot(cell).Width;
                if (cellWidth <= 0) return 0;

                return Math.Ceiling(treePane.ActualWidth - cellWidth + TextWidth(block, prompt, block.FontWeight)) + 4;
            }

            private double CaptionRailWidth(Border treePane)
            {
                double chrome = 0;
                TextBlock? sample = null;
                foreach (TextBlock block in FindVisualChildren<TextBlock>(_rail))
                {
                    if (!string.Equals(block.Name, "CaptionText", StringComparison.Ordinal)) continue;
                    double slot = LayoutInformation.GetLayoutSlot(block).Width;
                    if (slot <= 0) continue;
                    chrome = Math.Max(chrome, treePane.ActualWidth - slot);
                    sample ??= block;
                }
                if (sample == null) return 0;

                double widest = 0;
                foreach (object? row in _rail.Items)
                {
                    if (row == null || _rowCaptionProp?.GetValue(row) is not string caption) continue;
                    foreach (string part in UnbreakableParts(caption))
                        widest = Math.Max(widest, TextWidth(sample, part, FontWeights.Bold));
                }
                return widest <= 0 ? 0 : Math.Ceiling(chrome + widest) + 4;
            }

            private static double TextWidth(TextBlock block, string text, FontWeight weight)
            {
                var typeface = new Typeface(block.FontFamily, block.FontStyle, weight, block.FontStretch);
                return new FormattedText(
                    text,
                    CultureInfo.CurrentUICulture,
                    block.FlowDirection,
                    typeface,
                    block.FontSize,
                    Brushes.Black,
                    VisualTreeHelper.GetDpi(block).PixelsPerDip).WidthIncludingTrailingWhitespace;
            }

            private void OnItemsSourceChanged(object? sender, EventArgs e)
            {
                if (!_closed && !_filtering) ScheduleFitRailToSearchPrompt();
                if (_closed || _filtering || _navRailRowType == null || _setRowsMethod == null) return;
                if (_rail.ItemsSource is not IEnumerable source) return;

                var original = new List<object>();
                bool hasHit = false;
                foreach (object? item in source)
                {
                    if (item == null) continue;
                    original.Add(item);
                    if (!hasHit && string.Equals(_rowKindProp?.GetValue(item)?.ToString(), "Hit", StringComparison.Ordinal))
                        hasHit = true;
                }
                if (!hasHit) return;

                var kept = new List<object>(original.Count);
                var seenKeys = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
                bool changed = false;

                foreach (object item in original)
                {
                    if (!string.Equals(_rowKindProp?.GetValue(item)?.ToString(), "Hit", StringComparison.Ordinal))
                    {
                        kept.Add(item);
                        continue;
                    }

                    object? hit = _rowHitProp?.GetValue(item);
                    string pageId = _hitPageIdProp?.GetValue(hit) as string ?? "";
                    string groupId = _hitGroupIdProp?.GetValue(hit) as string ?? "";
                    string rowId = _hitRowIdProp?.GetValue(hit) as string ?? "";
                    bool isJump = _hitJumpProp?.GetValue(hit) != null;

                    string caption = (_rowCaptionProp?.GetValue(item) as string ?? "").Trim();
                    string detailPage = _rowDetailPageProp?.GetValue(item) as string ?? "";
                    string detailGroup = _rowDetailGroupProp?.GetValue(item) as string ?? "";
                    string detailText = (_rowDetailTextProp?.GetValue(item) as string ?? "").Trim();

                    bool isPageHit = !isJump && string.IsNullOrEmpty(rowId) && string.IsNullOrEmpty(groupId);
                    bool repeatsCaption = detailText.Length > 0
                        && string.Equals(caption, detailText, StringComparison.CurrentCultureIgnoreCase);
                    if ((isPageHit || repeatsCaption) && (detailPage.Length > 0 || detailGroup.Length > 0))
                    {
                        _rowDetailPageProp?.SetValue(item, null);
                        _rowDetailGroupProp?.SetValue(item, null);
                        changed = true;
                    }

                    string dedupeKey = isJump
                        ? pageId + "\0@jump\0" + rowId + "\0" + caption
                        : pageId + "\0" + groupId + "\0" + caption;
                    if (!seenKeys.Add(dedupeKey))
                    {
                        changed = true;
                        continue;
                    }
                    kept.Add(item);
                }

                if (!changed) return;

                Type listType = typeof(List<>).MakeGenericType(_navRailRowType);
                if (Activator.CreateInstance(listType) is not IList typedList) return;
                foreach (object item in kept)
                    typedList.Add(item);

                _filtering = true;
                try
                {
                    _setRowsMethod.Invoke(_rail, new object[] { typedList });
                }
                finally
                {
                    _filtering = false;
                }
            }

            private void OnHitRequested(object? sender, EventArgs e)
            {
                if (_closed || _eventArgsRowProp == null) return;
                object? row = _eventArgsRowProp.GetValue(e);
                object? hit = row == null ? null : _rowHitProp?.GetValue(row);
                if (hit == null || _hitJumpProp?.GetValue(hit) != null) return;

                string pageId = _hitPageIdProp?.GetValue(hit) as string ?? "";
                string groupId = _hitGroupIdProp?.GetValue(hit) as string ?? "";
                string rowId = _hitRowIdProp?.GetValue(hit) as string ?? "";
                if (string.IsNullOrEmpty(pageId)) return;

                ClearHighlight();
                if (string.IsNullOrEmpty(rowId) && string.IsNullOrEmpty(groupId)) return;

                int generation = ++_highlightGeneration;
                // Queue at Loaded after KitWindow.UserNavigate -> SettingsPageBody.Reveal queued ScrollAndFocus at Loaded.
                _window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    if (_closed || generation != _highlightGeneration) return;
                    if (!string.Equals(_window.CurrentPageId, pageId, StringComparison.Ordinal)) return;
                    ApplyHighlight(rowId, groupId);
                }));
            }

            private void ApplyHighlight(string rowId, string groupId)
            {
                _window.UpdateLayout();

                Panel? targetPanel = null;
                bool isGroupHeader = false;

                if (!string.IsNullOrEmpty(rowId))
                {
                    Control? settingRow = FindModelElement(_window, "Sza.UiKit.Rows.SettingRow", rowId);
                    if (settingRow != null)
                    {
                        settingRow.ApplyTemplate();
                        settingRow.UpdateLayout();
                        targetPanel = settingRow.Template?.FindName("PART_Root", settingRow) as Grid;
                    }
                }

                if (targetPanel == null)
                {
                    string targetGroupId = !string.IsNullOrEmpty(groupId) ? groupId : rowId;
                    if (!string.IsNullOrEmpty(targetGroupId))
                    {
                        Control? groupBlock = FindModelElement(_window, "Sza.UiKit.Rows.GroupBlock", targetGroupId);
                        if (groupBlock != null)
                        {
                            groupBlock.ApplyTemplate();
                            groupBlock.UpdateLayout();
                            if (groupBlock.Template?.FindName("PART_Header", groupBlock) is Border header
                                && header.Child is Grid headerGrid)
                            {
                                targetPanel = headerGrid;
                                isGroupHeader = true;
                            }
                        }
                    }
                }

                if (targetPanel == null) return;

                Border highlight = BuildHighlightBorder(isGroupHeader);
                targetPanel.Children.Add(highlight);
                _activeHighlight = highlight;
                _activeHighlightHost = targetPanel;
                _holdTimer.Stop();
                _holdTimer.Start();
            }

            private Border BuildHighlightBorder(bool isGroupHeader)
            {
                bool highContrast = SystemParameters.HighContrast || ThemeManager.Kind == ThemeKind.HighContrast;
                Brush accentBrush = _window.TryFindResource(highContrast ? "Theme.AccentRing" : "Theme.Accent") as Brush
                    ?? _window.TryFindResource("Theme.TextPrimary") as Brush
                    ?? Brushes.Transparent;

                Brush fillBrush;
                Thickness borderThickness;
                if (highContrast)
                {
                    fillBrush = Brushes.Transparent;
                    borderThickness = new Thickness(2);
                }
                else
                {
                    fillBrush = BuildTintBrush("Theme.MarkBack", 0x66)
                        ?? BuildTintBrush("Theme.SelectionFill", 0x33)
                        ?? Brushes.Transparent;
                    borderThickness = new Thickness(3, 0, 0, 0);
                }

                var border = new Border
                {
                    Name = HighlightElementName,
                    IsHitTestVisible = false,
                    Background = fillBrush,
                    BorderBrush = accentBrush,
                    BorderThickness = borderThickness,
                    CornerRadius = new CornerRadius(isGroupHeader ? 0 : 2),
                    Margin = isGroupHeader ? new Thickness(0) : new Thickness(-8, -2, -8, -2),
                };
                Panel.SetZIndex(border, -1);
                if (isGroupHeader)
                {
                    Grid.SetColumnSpan(border, 8);
                }
                else
                {
                    Grid.SetRowSpan(border, 6);
                    Grid.SetColumnSpan(border, 3);
                }
                return border;
            }

            private Brush? BuildTintBrush(string resourceKey, byte alpha)
            {
                if (_window.TryFindResource(resourceKey) is not SolidColorBrush brush) return null;
                Color c = brush.Color;
                var tinted = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
                tinted.Freeze();
                return tinted;
            }

            private void OnHoldTimerTick(object? sender, EventArgs e)
            {
                _holdTimer.Stop();
                Border? border = _activeHighlight;
                if (border == null || _closed) return;

                int generation = _highlightGeneration;
                var fade = new DoubleAnimation(1.0, 0.0, HighlightFadeDuration);
                fade.Completed += (_, _) =>
                {
                    if (generation == _highlightGeneration && ReferenceEquals(_activeHighlight, border))
                        ClearHighlight();
                };
                border.BeginAnimation(UIElement.OpacityProperty, fade);
            }

            private void ClearHighlight()
            {
                _highlightGeneration++;
                _holdTimer.Stop();
                if (_activeHighlight != null)
                {
                    _activeHighlight.BeginAnimation(UIElement.OpacityProperty, null);
                    _activeHighlightHost?.Children.Remove(_activeHighlight);
                    _activeHighlight = null;
                    _activeHighlightHost = null;
                }
            }

            private static Control? FindModelElement(DependencyObject root, string fullTypeName, string targetId)
            {
                foreach (Control control in FindVisualChildren<Control>(root))
                {
                    Type type = control.GetType();
                    if (!string.Equals(type.FullName, fullTypeName, StringComparison.Ordinal)) continue;
                    object? model = type.GetProperty("Model", AnyInstance)?.GetValue(control);
                    string? id = model?.GetType().GetProperty("Id", AnyInstance)?.GetValue(model) as string;
                    if (string.Equals(id, targetId, StringComparison.Ordinal))
                        return control;
                }
                return null;
            }
        }
    }
}
#endif
