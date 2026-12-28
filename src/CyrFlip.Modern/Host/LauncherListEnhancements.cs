#if !NETFRAMEWORK
using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Sza.UiKit.Controls;
using Sza.UiKit.Host;
using Sza.UiKit.Model;

namespace CyrFlip.Modern.Host
{
    /// <summary>
    /// Host-side polish for the Quick launch scenario table (<c>launcher.scenarios</c>, CYRFLP-0438):
    /// keeps the table column headers visible when no scenarios exist or a filter yields no matches,
    /// and adds a live match counter (for example, "1 из 4") and a one-click clear button beside the
    /// filter input without modifying the vendored <c>Sza.UiKit</c> package.
    /// </summary>
    internal static class LauncherListEnhancements
    {
        internal const string TargetListId = "launcher.scenarios";
        internal const string MatchCountElementName = "CyrFlipFilterMatchCount";
        internal const string ClearButtonElementName = "CyrFlipFilterClearButton";

        private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly PropertyInfo? SpecProp = typeof(KitList).GetProperty("Spec", AnyInstance);
        private static readonly ConditionalWeakTable<KitList, Attachment> Attached =
            new ConditionalWeakTable<KitList, Attachment>();

        internal static void Attach(Window window)
        {
            if (window == null) return;
            Type kitListType = typeof(KitList);
            if (window.Resources.Contains(kitListType)) return;

            Style? baseStyle = window.TryFindResource(kitListType) as Style;
            if (baseStyle == null)
            {
                var theme = Application.LoadComponent(
                    new Uri("/Sza.UiKit;component/themes/generic.xaml", UriKind.Relative)) as ResourceDictionary;
                baseStyle = theme?[kitListType] as Style;
            }

            var style = baseStyle != null ? new Style(kitListType, baseStyle) : new Style(kitListType);
            style.Setters.Add(new EventSetter(FrameworkElement.LoadedEvent, new RoutedEventHandler(OnKitListLoaded)));
            window.Resources[kitListType] = style;
        }

        private static void OnKitListLoaded(object sender, RoutedEventArgs e)
        {
            if (sender is KitList list)
                EnhanceList(list);
        }

        internal static bool EnhanceList(KitList list)
        {
            if (list == null) return false;
            var spec = SpecProp?.GetValue(list) as ListSpec;
            if (!string.Equals(spec?.Id, TargetListId, StringComparison.Ordinal)) return false;

            if (Attached.TryGetValue(list, out Attachment? existing))
            {
                existing.Refresh();
                return true;
            }

            var attachment = new Attachment(list);
            Attached.Add(list, attachment);
            return true;
        }

        private static string ResolveLanguage(IKitHost? host)
        {
            string? code = host?.LanguageCode;
            if (!string.IsNullOrWhiteSpace(code))
            {
                for (int i = 0; i < Localization.Codes.Length && i < Localization.Names.Length; i++)
                {
                    if (string.Equals(Localization.Codes[i], code, StringComparison.OrdinalIgnoreCase))
                        return Localization.Names[i];
                }
            }
            return "English";
        }

        private sealed class Attachment
        {
            private static readonly Assembly KitAssembly = typeof(KitList).Assembly;
            private static readonly Type? ListCoreType = KitAssembly.GetType("Sza.UiKit.Lists.ListCore", throwOnError: false);
            private static readonly Type? ListToolRowType = KitAssembly.GetType("Sza.UiKit.Lists.ListToolRow", throwOnError: false);

            private static readonly PropertyInfo? CoreProp = typeof(KitList).GetProperty("Core", AnyInstance);
            private static readonly PropertyInfo? HostProp = typeof(KitList).GetProperty("Host", AnyInstance);
            private static readonly PropertyInfo? ToolRowProp = typeof(KitList).GetProperty("ToolRow", AnyInstance);
            private static readonly PropertyInfo? ColumnWidthsProp = typeof(KitList).GetProperty("ColumnWidths", AnyInstance);
            private static readonly PropertyInfo? OnStateVisualChangedProp = typeof(KitList).GetProperty("OnStateVisualChanged", AnyInstance);
            private static readonly MethodInfo? SetHeaderVisibilityMethod = typeof(KitList).GetMethod("SetHeaderVisibility", AnyInstance);
            private static readonly MethodInfo? EffectiveViewportWidthMethod = typeof(KitList).GetMethod("EffectiveViewportWidth", AnyInstance);
            private static readonly MethodInfo? RedistributeColumnsMethod = typeof(KitList).GetMethod("RedistributeColumns", AnyInstance);

            private static readonly PropertyInfo? CoreStateProp = ListCoreType?.GetProperty("State", AnyInstance);
            private static readonly PropertyInfo? CoreQueryProp = ListCoreType?.GetProperty("Query", AnyInstance);
            private static readonly FieldInfo? QueryFilterTextField =
                KitAssembly.GetType("Sza.UiKit.Lists.ListQuery", throwOnError: false)?.GetField("FilterText", AnyInstance);
            private static readonly PropertyInfo? CoreLoadedCountProp = ListCoreType?.GetProperty("LoadedCount", AnyInstance);
            private static readonly PropertyInfo? CoreMatchedCountProp = ListCoreType?.GetProperty("MatchedCount", AnyInstance);
            private static readonly EventInfo? CoreStateChangedEvent = ListCoreType?.GetEvent("StateChanged", AnyInstance);
            private static readonly EventInfo? CoreRowsChangedEvent = ListCoreType?.GetEvent("RowsChanged", AnyInstance);

            private static readonly FieldInfo? FilterHostField = ListToolRowType?.GetField("_filterHost", AnyInstance);
            private static readonly FieldInfo? FilterBoxField = ListToolRowType?.GetField("_filterBox", AnyInstance);
            private static readonly FieldInfo? FilterTimerField = ListToolRowType?.GetField("_filterTimer", AnyInstance);
            private static readonly MethodInfo? FilterTimerTickMethod = ListToolRowType?.GetMethod("OnFilterTimerTick", AnyInstance);

            private readonly KitList _list;
            private readonly Window? _window;
            private readonly object? _core;
            private readonly IKitHost? _host;
            private readonly EventHandler _coreChangedHandler;
            private Control? _toolRow;
            private TextBox? _filterBox;
            private TextBlock? _countText;
            private Button? _clearButton;
            private bool _filterWired;
            private bool _disposed;

            public Attachment(KitList list)
            {
                _list = list;
                _window = Window.GetWindow(list);
                _core = CoreProp?.GetValue(list);
                _host = HostProp?.GetValue(list) as IKitHost;
                _coreChangedHandler = OnCoreChanged;

                if (OnStateVisualChangedProp != null)
                {
                    Action? prevStateVisual = OnStateVisualChangedProp.GetValue(list) as Action;
                    Action next = () =>
                    {
                        prevStateVisual?.Invoke();
                        Refresh();
                    };
                    OnStateVisualChangedProp.SetValue(list, next);
                }

                if (_core != null)
                {
                    CoreStateChangedEvent?.GetAddMethod(nonPublic: true)?.Invoke(_core, new object[] { _coreChangedHandler });
                    CoreRowsChangedEvent?.GetAddMethod(nonPublic: true)?.Invoke(_core, new object[] { _coreChangedHandler });
                }
                list.SizeChanged += OnListSizeChanged;
                if (_host != null)
                    _host.LanguageChanged += OnLanguageChanged;
                if (_window != null)
                    _window.Closed += OnWindowClosed;

                WireFilterBar();
                Refresh();
            }

            public void Refresh()
            {
                if (_disposed) return;
                if (!_filterWired) WireFilterBar();
                EnsureHeaderVisible();
                UpdateFilterControls();
            }

            private void OnCoreChanged(object? sender, EventArgs e) => Refresh();

            private void OnListSizeChanged(object sender, SizeChangedEventArgs e)
            {
                if (_disposed) return;
                EnsureHeaderVisible();
            }

            private void OnLanguageChanged(object? sender, EventArgs e)
            {
                if (_disposed) return;
                UpdateFilterControls();
            }

            private void OnWindowClosed(object? sender, EventArgs e)
            {
                if (_disposed) return;
                _disposed = true;
                if (_window != null) _window.Closed -= OnWindowClosed;
                if (_core != null)
                {
                    CoreStateChangedEvent?.GetRemoveMethod(nonPublic: true)?.Invoke(_core, new object[] { _coreChangedHandler });
                    CoreRowsChangedEvent?.GetRemoveMethod(nonPublic: true)?.Invoke(_core, new object[] { _coreChangedHandler });
                }
                _list.SizeChanged -= OnListSizeChanged;
                if (_host != null) _host.LanguageChanged -= OnLanguageChanged;
                if (_toolRow != null) _toolRow.Loaded -= OnToolRowLoaded;
                if (_filterBox != null) _filterBox.TextChanged -= OnFilterTextChanged;
                if (_clearButton != null) _clearButton.Click -= OnClearClick;
            }

            private void EnsureHeaderVisible()
            {
                if (_list.Presentation != ListPresentation.Details) return;
                if (_core == null) return;
                string? stateName = CoreStateProp?.GetValue(_core)?.ToString();
                if (!string.Equals(stateName, "Empty", StringComparison.Ordinal)
                    && !string.Equals(stateName, "NoMatch", StringComparison.Ordinal))
                    return;

                SetHeaderVisibilityMethod?.Invoke(_list, new object[] { true });

                Array? widths = ColumnWidthsProp?.GetValue(_list) as Array;
                if ((widths == null || widths.Length == 0) && _list.ActualWidth > 0)
                {
                    double width = EffectiveViewportWidthMethod?.Invoke(_list, null) is double vp && vp > 0
                        ? vp
                        : _list.ActualWidth;
                    if (width > 0)
                        RedistributeColumnsMethod?.Invoke(_list, new object[] { width, false });
                }
            }

            private void WireFilterBar()
            {
                if (_filterWired) return;
                if (ToolRowProp?.GetValue(_list) is not Control toolRow) return;
                _toolRow = toolRow;

                toolRow.ApplyTemplate();
                var filterHost = FilterHostField?.GetValue(toolRow) as ContentControl;
                var filterBox = FilterBoxField?.GetValue(toolRow) as TextBox;
                if (filterHost == null || filterBox == null)
                {
                    toolRow.Loaded -= OnToolRowLoaded;
                    toolRow.Loaded += OnToolRowLoaded;
                    return;
                }

                _filterBox = filterBox;

                var countText = new TextBlock
                {
                    Name = MatchCountElementName,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0),
                    Visibility = Visibility.Collapsed,
                };
                countText.SetResourceReference(TextBlock.ForegroundProperty, "Theme.TextMuted");

                var clearButton = new Button
                {
                    Name = ClearButtonElementName,
                    Content = "\u00D7",
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(4, 0, 0, 0),
                    Padding = new Thickness(6, 1, 6, 1),
                    MinWidth = 24,
                    MinHeight = 22,
                    Background = Brushes.Transparent,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand,
                    Visibility = Visibility.Collapsed,
                };
                clearButton.SetResourceReference(Control.ForegroundProperty, "Theme.TextMuted");

                if (ReferenceEquals(filterHost.Content, filterBox))
                    filterHost.Content = null;

                var cluster = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                cluster.Children.Add(countText);
                cluster.Children.Add(filterBox);
                cluster.Children.Add(clearButton);
                filterHost.Content = cluster;

                _countText = countText;
                _clearButton = clearButton;
                _filterBox.TextChanged += OnFilterTextChanged;
                _clearButton.Click += OnClearClick;
                _filterWired = true;
            }

            private void OnToolRowLoaded(object sender, RoutedEventArgs e)
            {
                if (_toolRow != null) _toolRow.Loaded -= OnToolRowLoaded;
                Refresh();
            }

            private void OnFilterTextChanged(object sender, TextChangedEventArgs e) => UpdateFilterControls();

            private void OnClearClick(object sender, RoutedEventArgs e)
            {
                if (_disposed || _filterBox == null || _toolRow == null) return;
                _filterBox.Text = string.Empty;
                if (FilterTimerField?.GetValue(_toolRow) is DispatcherTimer timer && timer.IsEnabled)
                    timer.Stop();
                FilterTimerTickMethod?.Invoke(_toolRow, new object?[] { _toolRow, EventArgs.Empty });
                _filterBox.Focus();
                Refresh();
            }

            private void UpdateFilterControls()
            {
                if (!_filterWired || _filterBox == null || _countText == null || _clearButton == null) return;

                string text = _filterBox.Text ?? string.Empty;
                bool hasText = text.Length > 0;

                string lang = ResolveLanguage(_host);
                string clearLabel = Localization.Translate(lang, "Clear");
                _clearButton.ToolTip = clearLabel;
                AutomationProperties.SetName(_clearButton, clearLabel);
                _clearButton.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;

                object? query = _core != null ? CoreQueryProp?.GetValue(_core) : null;
                string appliedFilter = QueryFilterTextField?.GetValue(query) as string ?? string.Empty;
                bool hasActiveFilter = !string.IsNullOrWhiteSpace(appliedFilter);

                if (hasActiveFilter && _core != null
                    && CoreMatchedCountProp?.GetValue(_core) is int matched
                    && CoreLoadedCountProp?.GetValue(_core) is int total)
                {
                    _countText.Text = Localization.Format(lang, "{0} of {1}", matched, total);
                    _countText.Visibility = Visibility.Visible;
                }
                else
                {
                    _countText.Text = string.Empty;
                    _countText.Visibility = Visibility.Collapsed;
                }
            }
        }
    }
}
#endif
