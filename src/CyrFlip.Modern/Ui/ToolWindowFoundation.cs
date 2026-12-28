#if !NETFRAMEWORK
using System;
using System.Drawing;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using CyrFlip.Modern.Host;
using Sza.UiKit.Model;
using Sza.UiKit.Shell;

namespace CyrFlip.Modern.Ui
{
    /// <summary>
    /// Declarative configuration for a shared <see cref="CompanionToolWindow"/> built on <see cref="KitWindow"/>.
    /// </summary>
    internal sealed class ToolWindowOptions
    {
        internal required string Id { get; init; }
        internal required string HelpSurface { get; init; }
        internal string? PlacementKey { get; init; }
        internal required string RegistryTypeName { get; init; }
        internal required Func<string> Title { get; init; }
        internal required Func<PageNode> PageFactory { get; init; }
        internal int InitialWidth { get; init; }
        internal int InitialHeight { get; init; }
        internal int MinimumWidth { get; init; }
        internal int MinimumHeight { get; init; }
        internal bool ShowInTaskbar { get; init; } = true;
        internal bool ShowActivated { get; init; } = true;
        internal bool TopMost { get; init; }
        internal bool ToolWindowChrome { get; init; }
        internal bool ExcludeFromCapture { get; init; }
        internal bool CloseToHide { get; init; }
        internal bool EscapeCloses { get; init; }
        internal bool CenterOnScreen { get; init; }
        internal CompanionSurfaceKind? CompanionKind { get; init; }
        internal Func<bool>? IsPinned { get; init; }
        internal Func<double>? OpacityProvider { get; init; }
        internal Func<StatusLine?>? StatusLine { get; init; }
        internal Action? OnBeforeHelpOpen { get; init; }
        internal Action? OnCloseIntercept { get; init; }
        internal Action? OnEscape { get; init; }
        internal Action<Rectangle>? OnBoundsChanged { get; init; }
        internal Action<KitWindow>? OnAfterRefresh { get; init; }
    }

    /// <summary>
    /// Shared WPF tool-window host foundation on <c>Sza.UiKit</c> (<see cref="WindowKind.SinglePage"/>):
    /// wires <see cref="CompanionSurfaceRegistry"/> / <see cref="TopmostYieldPolicy"/>,
    /// <see cref="ScreenPlacement"/>, <see cref="ContextHelp"/> F1 hooks, live theme/UI-language refresh,
    /// opacity, tool-window chrome, and close-to-hide semantics.
    /// </summary>
    internal sealed class CompanionToolWindow : IDisposable
    {
        private readonly ToolWindowOptions _options;
        private readonly DispatcherTimer _boundsTimer;
        private bool _forceClosing;
        private bool _shownOnce;
        private bool _helpHookRegistered;

        internal CompanionToolWindow(string initialLanguage, ToolWindowOptions options)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
            CyrFlipKitHost host = KitBootstrap.Ensure(language: initialLanguage);

            var spec = new WindowSpec(options.Id, options.Title, () => NavTree.Single(options.PageFactory()))
            {
                Kind = WindowKind.SinglePage,
                Searchable = false,
                HelpSurface = options.HelpSurface,
                PlacementKey = options.PlacementKey ?? options.Id,
                ContextKey = options.Id,
                DefaultWidth = options.InitialWidth,
                DefaultHeight = options.InitialHeight,
                MinWidth = options.MinimumWidth,
                MinHeight = options.MinimumHeight,
                StatusLine = options.StatusLine,
            };

            Window = new KitWindow(spec, host)
            {
                ShowInTaskbar = options.ShowInTaskbar,
                ShowActivated = options.ShowActivated,
                Topmost = options.TopMost || options.CompanionKind.HasValue,
            };
            host.EnableModelessKeyboard(Window);

            _boundsTimer = new DispatcherTimer(DispatcherPriority.Background, Window.Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(250),
            };
            _boundsTimer.Tick += (_, _) =>
            {
                _boundsTimer.Stop();
                if (!IsDisposed && _options.OnBoundsChanged != null)
                    _options.OnBoundsChanged(ToolWindowHostBridge.GetPhysicalBounds(Window));
            };

            ToolWindowHostBridge.AttachActivationTracking(Window, options.RegistryTypeName);
            WorkAreaFit.Attach(Window);

            if (options.OnBeforeHelpOpen != null && !string.IsNullOrEmpty(options.HelpSurface))
            {
                ContextHelp.RegisterSurfaceHook(options.HelpSurface, options.OnBeforeHelpOpen);
                _helpHookRegistered = true;
            }

            Window.SourceInitialized += OnSourceInitialized;
            Window.IsVisibleChanged += OnIsVisibleChanged;
            Window.Closing += OnClosing;
            Window.Closed += OnClosed;
            Window.PreviewKeyDown += OnPreviewKeyDown;
            Window.SizeChanged += (_, _) => RestartBoundsTimer();
            Window.LocationChanged += (_, _) => RestartBoundsTimer();
            Window.ContentRendered += (_, _) => _options.OnAfterRefresh?.Invoke(Window);
        }

        internal KitWindow Window { get; }

        internal IntPtr Handle => ToolWindowHostBridge.GetHandle(Window);

        internal bool IsDisposed { get; private set; }

        internal bool Visible => !IsDisposed && Window.IsVisible;

        internal bool ContainsFocus => !IsDisposed && (Window.IsActive || Window.IsKeyboardFocusWithin);

        internal WindowState WindowState
        {
            get => Window.WindowState;
            set => Window.WindowState = value;
        }

        internal event EventHandler? VisibleChanged;

        internal event EventHandler? Closed;

        internal void Show()
        {
            if (IsDisposed) return;
            if (_options.CenterOnScreen && !_shownOnce)
                ToolWindowHostBridge.CenterOnWorkArea(Window, _options.InitialWidth, _options.InitialHeight);
            _shownOnce = true;
            Window.Show();
            if (_options.CompanionKind.HasValue)
                CompanionSurfaceRegistry.ApplyToHandle(this);
        }

        internal void Hide()
        {
            if (IsDisposed) return;
            Window.Hide();
        }

        internal void Close()
        {
            if (IsDisposed) return;
            if (_options.CloseToHide)
            {
                Window.Close();
                return;
            }
            _forceClosing = true;
            Window.Close();
        }

        internal void ApplyOpacity()
        {
            if (IsDisposed || _options.OpacityProvider == null) return;
            double value = _options.OpacityProvider();
            Window.Opacity = Math.Max(0.1, Math.Min(1.0, value));
        }

        internal void ApplyLanguage(string language)
        {
            if (IsDisposed) return;
            KitBootstrap.NotifyLanguageChanged(language);
            Refresh();
        }

        internal void Refresh()
        {
            if (IsDisposed) return;
            System.Threading.Tasks.Task task = Window.Session.RefreshAsync();
            if (_options.OnAfterRefresh != null)
                InvokeAfterRefresh(task);
            Window.RefreshStatus();
        }

        private async void InvokeAfterRefresh(System.Threading.Tasks.Task refreshTask)
        {
            try
            {
                await refreshTask;
                if (IsDisposed || _options.OnAfterRefresh == null) return;
                await Window.Dispatcher.BeginInvoke(
                    new Action(() =>
                    {
                        if (!IsDisposed) _options.OnAfterRefresh(Window);
                    }),
                    DispatcherPriority.Loaded);
            }
            catch
            {
                // Window or dispatcher may close while a refresh is in flight.
            }
        }

        internal void ApplyImportedSize(int widthPx, int heightPx)
        {
            if (IsDisposed) return;
            ToolWindowHostBridge.ApplyImportedSize(Window, widthPx, heightPx, _options.MinimumWidth, _options.MinimumHeight);
        }

        public void Dispose()
        {
            if (IsDisposed) return;
            _forceClosing = true;
            CleanupRegistrations();
            try
            {
                if (Window.Dispatcher.CheckAccess()) Window.Close();
                else Window.Dispatcher.Invoke(Window.Close);
            }
            catch
            {
                // Window dispatcher may already be shutting down during process exit.
            }
            IsDisposed = true;
        }

        private void OnSourceInitialized(object? sender, EventArgs e)
        {
            IntPtr hwnd = Handle;
            if (_options.ToolWindowChrome)
                ToolWindowHostBridge.ApplyToolWindowChrome(hwnd);
            if (_options.ExcludeFromCapture)
                ToolWindowHostBridge.ApplyExcludeFromCapture(hwnd);
            ApplyOpacity();
            if (_options.CompanionKind.HasValue)
            {
                CompanionSurfaceRegistry.RegisterCompanionHandle(
                    this,
                    _options.CompanionKind.Value,
                    () => Handle,
                    () => Visible,
                    () => IsDisposed,
                    _options.IsPinned);
            }
        }

        private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_options.CompanionKind.HasValue)
                CompanionSurfaceRegistry.ApplyToHandle(this);
            VisibleChanged?.Invoke(this, EventArgs.Empty);
        }

        private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_forceClosing || !_options.CloseToHide) return;
            e.Cancel = true;
            Window.Hide();
            _options.OnCloseIntercept?.Invoke();
        }

        private void OnClosed(object? sender, EventArgs e)
        {
            CleanupRegistrations();
            IsDisposed = true;
            Closed?.Invoke(this, EventArgs.Empty);
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (!_options.EscapeCloses || e.Key != Key.Escape || Keyboard.Modifiers != ModifierKeys.None) return;
            e.Handled = true;
            if (_options.OnEscape != null) _options.OnEscape();
            else Close();
        }

        private void RestartBoundsTimer()
        {
            if (!_shownOnce || IsDisposed || _options.OnBoundsChanged == null) return;
            _boundsTimer.Stop();
            _boundsTimer.Start();
        }

        private void CleanupRegistrations()
        {
            _boundsTimer.Stop();
            if (_options.CompanionKind.HasValue)
                CompanionSurfaceRegistry.UnregisterCompanionHandle(this);
            if (_helpHookRegistered && _options.OnBeforeHelpOpen != null && !string.IsNullOrEmpty(_options.HelpSurface))
            {
                ContextHelp.UnregisterSurfaceHook(_options.HelpSurface, _options.OnBeforeHelpOpen);
                _helpHookRegistered = false;
            }
        }
    }
}
#endif
