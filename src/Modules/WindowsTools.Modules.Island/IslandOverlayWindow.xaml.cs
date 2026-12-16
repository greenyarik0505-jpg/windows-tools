using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using System.Runtime.InteropServices;
using WindowsTools.Core.Activities;
using WindowsTools.Core.Hooks;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Theming;
using WindowsTools.Core.Tray;
using WindowsTools.Interop;
using WindowsTools.Modules.Island.Agents;
using WindowsTools.Modules.Island.Gestures;
using WinRT.Interop;

namespace WindowsTools.Modules.Island;

/// <summary>
/// Non-activating always-on-top overlay window positioned top-center across monitors.
/// </summary>
public sealed partial class IslandOverlayWindow : Window
{
    private const int _collapsedWidth = 272;
    private const int _collapsedWaitingWidth = 320;
    private const int _collapsedHeight = 42;
    private const int _expandedWidth = 420;
    private const int _expandedHeight = 184;
    private const int _agentsExpandedWidth = 440;
    private const int _collapsedCornerRadius = 21;
    private const int _expandedCornerRadius = 22;
    private const int _topOffset = 8;
    private const int _dragThresholdPx = 5;
    private const int _vkEscape = 0x1B;

    private static readonly TimeSpan _expandFadeDelay = TimeSpan.FromMilliseconds(60);
    private static readonly TimeSpan _collapseFadeDelay = TimeSpan.FromMilliseconds(40);

    private readonly IslandViewModel _viewModel;
    private readonly ILogger? _logger;
    private readonly ILocalizationService? _localization;
    private readonly IslandGestureEvaluator? _gestureEvaluator;
    private readonly Func<IslandGestureAction, Task>? _gestureHandler;
    private readonly IAppThemeProvider? _themeProvider;
    private readonly Action<IslandPlacementSettings>? _onPlacementChanged;
    private readonly IHookService? _hookService;
    private readonly nint _hwnd;
    private readonly DisplayAreaWatcher _displayWatcher;
    private readonly DispatcherQueueTimer _fullscreenTimer;
    private readonly DispatcherQueueTimer _collapseDelayTimer;
    private readonly DispatcherQueueTimer _sizeAnimationTimer;
    private readonly Stopwatch _sizeAnimationClock = new();

    private bool _swipeHandledInManipulation;
    private bool _lastExpanded;
    private string? _lastFeaturedId;
    private bool _lastAgentView;
    private string _lastIndicatorSignature = string.Empty;
    private double _targetWidth = _collapsedWidth;
    private double _targetHeight = _collapsedHeight;
    private AgentsExpandedView? _agentsView;
    private bool _isPulsing;
    private bool _isWaitingNudgeActive;
    private bool _isActiveBreathing;
    private string _lastCollapsedTitle = string.Empty;
    private string _lastExpandedTitle = string.Empty;
    private bool _wasExtraBadgeVisible;
    private bool _wasWaitingBadgeVisible;
    private bool _isWindowShown;
    private (int Width, int Height)? _currentSizePx;
    private (int Width, int Height) _animationFrom;
    private (int Width, int Height) _animationTo;
    private TimeSpan _animationDuration;
    private Func<double, double> _animationEasing = IslandMotion.Decelerate;
    private PixelRect _animationBounds;
    private int _animationTopOffsetPx;
    private IslandPlacementSettings _placementSettings;
    private bool _isPotentialDrag;
    private bool _isDragging;
    private (int X, int Y) _dragStartCursorPx;
    private PointInt32 _dragStartWindowPos;
    private IDisposable? _detailEscapeSubscription;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="IslandOverlayWindow"/> class.
    /// </summary>
    /// <param name="viewModel">Island presentation state.</param>
    /// <param name="logger">Optional logger for window placement diagnostics.</param>
    /// <param name="localization">Optional localization service for live language updates.</param>
    /// <param name="gestureEvaluator">Optional evaluator handling wheel and swipe gestures inside Island.</param>
    /// <param name="gestureHandler">Optional callback handling track-switch gesture actions.</param>
    /// <param name="placement">Optional persisted custom placement.</param>
    /// <param name="onPlacementChanged">Optional callback persisted whenever the user moves or resets the overlay.</param>
    /// <param name="themeProvider">Optional theme provider for live light/dark switching.</param>
    /// <param name="hookService">Optional global hook service used to close an open detail card on Esc.</param>
    public IslandOverlayWindow(
        IslandViewModel viewModel,
        ILogger? logger = null,
        ILocalizationService? localization = null,
        IslandGestureEvaluator? gestureEvaluator = null,
        Func<IslandGestureAction, Task>? gestureHandler = null,
        IslandPlacementSettings? placement = null,
        Action<IslandPlacementSettings>? onPlacementChanged = null,
        IAppThemeProvider? themeProvider = null,
        IHookService? hookService = null)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        _logger = logger;
        _localization = localization;
        _gestureEvaluator = gestureEvaluator;
        _gestureHandler = gestureHandler;
        _placementSettings = placement ?? new IslandPlacementSettings();
        _onPlacementChanged = onPlacementChanged;
        _themeProvider = themeProvider;
        _hookService = hookService;

        InitializeComponent();
        _hwnd = WindowNative.GetWindowHandle(this);

        IslandAnimations.AttachTactileFeedback(CollapseButton, hoverScale: 1.08f, pressScale: 0.9f);
        ConfigureOverlayChrome();
        ApplyTheme();
        ApplyLocalizedStaticStrings();
        RootGrid.KeyDown += OnRootKeyDown;

        _viewModel.StateChanged += OnViewModelStateChanged;
        if (_localization is not null)
        {
            _localization.LanguageChanged += OnLanguageChanged;
        }

        if (_themeProvider is not null)
        {
            _themeProvider.ThemeChanged += OnThemeChanged;
        }

        RootGrid.ActualThemeChanged += OnRootActualThemeChanged;

        _displayWatcher = DisplayArea.CreateWatcher();
        _displayWatcher.Added += OnDisplayChanged;
        _displayWatcher.Removed += OnDisplayChanged;
        _displayWatcher.Updated += OnDisplayChanged;
        _displayWatcher.Start();

        _collapseDelayTimer = DispatcherQueue.CreateTimer();
        _collapseDelayTimer.Interval = TimeSpan.FromMilliseconds(350);
        _collapseDelayTimer.IsRepeating = false;
        _collapseDelayTimer.Tick += OnCollapseDelayTick;

        // Polls every 2 seconds while the Island module is active so fullscreen apps suppress the overlay cleanly.
        _fullscreenTimer = DispatcherQueue.CreateTimer();
        _fullscreenTimer.Interval = TimeSpan.FromSeconds(2);
        _fullscreenTimer.IsRepeating = true;
        _fullscreenTimer.Tick += OnFullscreenCheckTick;
        _fullscreenTimer.Start();

        // Drives the window size only while a size transition is in flight; stopped the rest of the time.
        _sizeAnimationTimer = DispatcherQueue.CreateTimer();
        _sizeAnimationTimer.Interval = TimeSpan.FromMilliseconds(8);
        _sizeAnimationTimer.IsRepeating = true;
        _sizeAnimationTimer.Tick += OnSizeAnimationTick;

        RenderState();
        RepositionAndSyncVisibility();
    }

    /// <summary>
    /// Releases all watchers, timers, and subscriptions, then closes the overlay window.
    /// </summary>
    public void Shutdown()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _fullscreenTimer.Stop();
        _fullscreenTimer.Tick -= OnFullscreenCheckTick;

        _collapseDelayTimer.Stop();
        _collapseDelayTimer.Tick -= OnCollapseDelayTick;

        _sizeAnimationTimer.Stop();
        _sizeAnimationTimer.Tick -= OnSizeAnimationTick;
        SyncCollapsedPulse(false);
        SyncWaitingNudge(false);
        SyncActiveBreathing(false);
        IslandAnimations.StopAllAnimations(PillContainer);
        IslandAnimations.StopAllAnimations(StatusDot);
        IslandAnimations.StopAllAnimations(ExpandedIcon);
        DisposeDetailEscapeHook();
        if (_agentsView is not null)
        {
            _agentsView.DetailViewChanged -= OnAgentsDetailViewChanged;
        }

        _agentsView = null;
        RootGrid.KeyDown -= OnRootKeyDown;

        _displayWatcher.Stop();
        _displayWatcher.Added -= OnDisplayChanged;
        _displayWatcher.Removed -= OnDisplayChanged;
        _displayWatcher.Updated -= OnDisplayChanged;

        if (_localization is not null)
        {
            _localization.LanguageChanged -= OnLanguageChanged;
        }

        if (_themeProvider is not null)
        {
            _themeProvider.ThemeChanged -= OnThemeChanged;
        }

        RootGrid.ActualThemeChanged -= OnRootActualThemeChanged;

        _viewModel.StateChanged -= OnViewModelStateChanged;

        OverlayWindowInterop.RemoveTopMostGuard(_hwnd);
        AppWindow.Hide();
        Close();
    }

    private void ConfigureOverlayChrome()
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(hasBorder: false, hasTitleBar: false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
        }

        var configured = OverlayWindowInterop.ConfigureNoActivateToolOverlay(_hwnd);

        // Apply presenter IsAlwaysOnTop after configuring native borderless/no-activate styles so WinUI stays in sync.
        if (AppWindow.Presenter is OverlappedPresenter alwaysOnTopPresenter)
        {
            alwaysOnTopPresenter.IsAlwaysOnTop = true;
        }

        if ((!configured || !OverlayWindowInterop.IsTopMost(_hwnd)) && _logger is not null)
        {
            LogTopMostFailed(_logger);
        }
    }

    private void ApplyLocalizedStaticStrings()
    {
        WaitingBadgeText.Text = IslandStrings.Get("Island_WaitingBadge", "Waiting");
        CollapsedWaitingText.Text = IslandStrings.Get("Island_WaitingBadge", "Waiting");
        ToolTipService.SetToolTip(CollapseButton, IslandStrings.Get("Island_CollapseTooltip", "Collapse"));
        _agentsView?.ApplyLocalizedStrings();
    }

    /// <summary>
    /// Re-synchronizes ambient animations on the open overlay after animation preferences change.
    /// </summary>
    internal void RefreshAnimationStyle()
    {
        if (_disposed)
        {
            return;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_disposed)
            {
                RenderState();
            }
        });
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_disposed)
            {
                ApplyLocalizedStaticStrings();
                RenderState();
            }
        });
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_disposed)
            {
                ApplyTheme();
                RenderState();
            }
        });
    }

    private void OnRootActualThemeChanged(FrameworkElement sender, object args)
    {
        if (_disposed)
        {
            return;
        }

        ApplyThemeBrushes();
        _agentsView?.RefreshTheme(IsLightActive);
        RenderState();
    }

    private void ApplyTheme()
    {
        RootGrid.RequestedTheme = _themeProvider is null
            ? ElementTheme.Default
            : _themeProvider.IsDarkTheme
                ? ElementTheme.Dark
                : ElementTheme.Light;
        ApplyThemeBrushes();
        _agentsView?.RefreshTheme(IsLightActive);
    }

    private bool IsLightActive => _themeProvider is not null
        ? !_themeProvider.IsDarkTheme
        : RootGrid.ActualTheme == ElementTheme.Light;

    private void ApplyThemeBrushes()
    {
        var isLight = IsLightActive;

        var solidColor = isLight
            ? Windows.UI.Color.FromArgb(255, 244, 242, 237)
            : Windows.UI.Color.FromArgb(255, 11, 15, 24);
        var surfaceColor = isLight
            ? Windows.UI.Color.FromArgb(245, 244, 242, 237)
            : Windows.UI.Color.FromArgb(242, 11, 15, 24);
        var borderColor = isLight
            ? Windows.UI.Color.FromArgb(255, 226, 221, 213)
            : Windows.UI.Color.FromArgb(34, 255, 255, 255);

        var titleForeground = new SolidColorBrush(isLight
            ? Windows.UI.Color.FromArgb(255, 17, 24, 39)
            : Windows.UI.Color.FromArgb(255, 248, 250, 252));
        var mutedForeground = new SolidColorBrush(isLight
            ? Windows.UI.Color.FromArgb(255, 71, 85, 105)
            : Windows.UI.Color.FromArgb(255, 180, 190, 206));

        RootGrid.Background = new SolidColorBrush(solidColor);
        PillContainer.Background = new SolidColorBrush(surfaceColor);
        PillContainer.BorderBrush = new SolidColorBrush(borderColor);
        CollapsedMusicBarsBorder.Background = new SolidColorBrush(solidColor);
        CollapsedTitleText.Foreground = titleForeground;
        ExpandedTitleText.Foreground = titleForeground;
        ExpandedIcon.Foreground = titleForeground;
        ExpandedSubtitleText.Foreground = mutedForeground;
    }

    private SolidColorBrush GetStatusDotBrush(bool isWaiting)
    {
        var isLight = IsLightActive;
        var color = isWaiting
            ? (isLight ? Windows.UI.Color.FromArgb(255, 217, 119, 6) : Windows.UI.Color.FromArgb(255, 251, 191, 36))
            : (isLight ? Windows.UI.Color.FromArgb(255, 29, 78, 216) : Windows.UI.Color.FromArgb(255, 96, 205, 255));
        return new SolidColorBrush(color);
    }

    private void OnViewModelStateChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            if (_disposed)
            {
                return;
            }

            var previousExpanded = _lastExpanded;
            var previousFeaturedId = _lastFeaturedId;
            var previousAgentView = _lastAgentView;

            RenderState();
            RepositionAndSyncVisibility(animate: true);

            if (!_viewModel.IsVisible)
            {
                return;
            }

            if (_lastExpanded != previousExpanded)
            {
                // Crossfade: the incoming panel fades in while the window grows or shrinks around it.
                IslandAnimations.FadeIn(
                    _lastExpanded ? ExpandedPanel : CollapsedPanel,
                    fromOffsetY: _lastExpanded ? -4f : 0f,
                    delay: _lastExpanded ? _expandFadeDelay : _collapseFadeDelay);
                if (_lastExpanded)
                {
                    IslandAnimations.PopIn(ExpandedIcon, delay: _expandFadeDelay);
                    if (ActivityProgressBar.Visibility == Visibility.Visible)
                    {
                        IslandAnimations.FadeIn(ActivityProgressBar, fromOffsetY: 5f, delay: _expandFadeDelay);
                    }

                    if (IndicatorsPanel.Visibility == Visibility.Visible)
                    {
                        IslandAnimations.FadeSlideStagger(
                            IndicatorsPanel.Children,
                            fromOffsetY: 6f,
                            fromOffsetX: 4f,
                            baseDelay: _expandFadeDelay);
                    }
                }
            }
            else if (_lastAgentView != previousAgentView ||
                     !string.Equals(_lastFeaturedId, previousFeaturedId, StringComparison.OrdinalIgnoreCase))
            {
                IslandAnimations.FadeIn(_lastExpanded ? ExpandedPanel : CollapsedPanel, fromOffsetY: 6f);
                if (_lastExpanded)
                {
                    IslandAnimations.PopIn(ExpandedIcon);
                    if (ActivityProgressBar.Visibility == Visibility.Visible)
                    {
                        IslandAnimations.FadeIn(ActivityProgressBar, fromOffsetY: 5f);
                    }
                }
                else
                {
                    IslandAnimations.BounceScale(StatusDot, peakScale: 1.25f);
                }
            }
        });
    }

    private void OnDisplayChanged(DisplayAreaWatcher sender, DisplayArea args)
    {
        if (_disposed)
        {
            return;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_disposed)
            {
                RepositionAndSyncVisibility();
            }
        });
    }

    private void OnFullscreenCheckTick(DispatcherQueueTimer sender, object args)
    {
        if (_disposed)
        {
            return;
        }

        var isFullscreen = OverlayWindowInterop.IsFullscreenApplicationActive(_hwnd);
        _viewModel.SetFullscreenHidden(isFullscreen);
    }

    private void OnCollapseDelayTick(DispatcherQueueTimer sender, object args)
    {
        _collapseDelayTimer.Stop();
        if (!_disposed)
        {
            _viewModel.Collapse();
        }
    }

    private void OnPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _collapseDelayTimer.Stop();
        if (!_isDragging)
        {
            IslandAnimations.SetHoverScale(StatusDot, isHovered: true, hoverScale: 1.2f);
            IslandAnimations.SetHoverScale(ExpandedIcon, isHovered: true, hoverScale: 1.08f);
            _viewModel.Expand();
        }
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_isDragging)
        {
            return;
        }

        IslandAnimations.SetHoverScale(StatusDot, isHovered: false);
        IslandAnimations.SetHoverScale(ExpandedIcon, isHovered: false);
        _collapseDelayTimer.Start();
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _collapseDelayTimer.Stop();

        var point = e.GetCurrentPoint(RootGrid);
        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        IslandAnimations.PlayPressSquish(PillContainer, 0.985f);
        _isPotentialDrag = true;
        _isDragging = false;
        _dragStartCursorPx = WindowPlacementInterop.GetCursorPosition();
        _dragStartWindowPos = AppWindow.Position;

        // Touch/pen continues using horizontal TranslateX swipe; mouse uses PointerMoved for 2D dragging.
        RootGrid.ManipulationMode = e.Pointer.PointerDeviceType == PointerDeviceType.Mouse
            ? ManipulationModes.None
            : ManipulationModes.TranslateX;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isPotentialDrag)
        {
            return;
        }

        var cursor = WindowPlacementInterop.GetCursorPosition();
        var dx = cursor.X - _dragStartCursorPx.X;
        var dy = cursor.Y - _dragStartCursorPx.Y;

        if (!_isDragging)
        {
            if (Math.Abs(dx) < _dragThresholdPx && Math.Abs(dy) < _dragThresholdPx)
            {
                return;
            }

            _isDragging = true;
            StopSizeAnimation();
            RootGrid.CapturePointer(e.Pointer);
        }

        var size = _currentSizePx ?? (AppWindow.Size.Width, AppWindow.Size.Height);
        var monitorBounds = ResolveDisplayBoundsForPoint(cursor.X, cursor.Y);
        var clamped = IslandPlacementCalculator.ClampToBounds(
            monitorBounds,
            _dragStartWindowPos.X + dx,
            _dragStartWindowPos.Y + dy,
            size.Width,
            size.Height);

        _ = OverlayWindowInterop.SetTopMostBoundsNoActivate(_hwnd, clamped.X, clamped.Y, size.Width, size.Height);
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isPotentialDrag)
        {
            return;
        }

        var wasDragging = _isDragging;
        FinishDrag(e.Pointer);

        if (wasDragging)
        {
            SaveCurrentDraggedPlacement();
            e.Handled = true;
            return;
        }

        if (!_viewModel.IsExpanded)
        {
            _viewModel.Expand();
            return;
        }

        if (_lastAgentView)
        {
            return;
        }

        IslandAnimations.BounceScale(ExpandedIcon, peakScale: 1.15f);
        _viewModel.FeaturedActivity?.OnPrimaryAction?.Invoke();
    }

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape && (_agentsView?.CloseDetail() ?? false))
        {
            e.Handled = true;
        }
    }

    private void OnAgentsDetailViewChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        SyncDetailEscapeHook();
        RenderState();
        RepositionAndSyncVisibility(animate: true);
    }

    private void SyncDetailEscapeHook()
    {
        if (!_disposed && _lastAgentView && (_agentsView?.IsDetailOpen ?? false))
        {
            if (_detailEscapeSubscription is null && _hookService is not null)
            {
                try
                {
                    _detailEscapeSubscription = _hookService.SubscribeKeyboard(OnDetailEscapeKeyHook);
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ObjectDisposedException)
                {
                    // Local KeyDown remains active even if a global hook cannot be installed.
                }
            }

            return;
        }

        DisposeDetailEscapeHook();
    }

    private void DisposeDetailEscapeHook()
    {
        _detailEscapeSubscription?.Dispose();
        _detailEscapeSubscription = null;
    }

    private void OnDetailEscapeKeyHook(KeyboardHookEvent e)
    {
        if (_disposed || !e.IsKeyDown || e.VirtualKey != _vkEscape)
        {
            return;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_disposed && (_agentsView?.CloseDetail() ?? false))
            {
                SyncDetailEscapeHook();
            }
        });
    }

    private void OnPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_isDragging)
        {
            FinishDrag(null);
            SaveCurrentDraggedPlacement();
        }
        else
        {
            _isPotentialDrag = false;
            RootGrid.ManipulationMode = ManipulationModes.TranslateX;
        }
    }

    private void OnDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (!_placementSettings.HasCustomPosition)
        {
            return;
        }

        ResetPlacement();
        e.Handled = true;
    }

    /// <summary>
    /// Resets custom dragged placement back to the default top-center anchor.
    /// </summary>
    public void ResetPlacement()
    {
        _placementSettings = new IslandPlacementSettings();
        _onPlacementChanged?.Invoke(_placementSettings);
        RepositionAndSyncVisibility(animate: true);
    }

    private void FinishDrag(Pointer? pointer)
    {
        _isPotentialDrag = false;
        _isDragging = false;
        RootGrid.ManipulationMode = ManipulationModes.TranslateX;
        if (pointer is not null)
        {
            RootGrid.ReleasePointerCapture(pointer);
        }
    }

    private void SaveCurrentDraggedPlacement()
    {
        var pos = AppWindow.Position;
        var size = _currentSizePx ?? (AppWindow.Size.Width, AppWindow.Size.Height);
        var centerX = pos.X + (size.Width / 2);
        var centerY = pos.Y + (size.Height / 2);
        var monitorBounds = ResolveDisplayBoundsForPoint(centerX, centerY);
        var dpi = WindowPlacementInterop.GetWindowDpi(_hwnd);
        var scale = dpi == 0 ? 1.0 : dpi / 96.0;

        var anchor = IslandPlacementCalculator.ComputeCustomAnchor(monitorBounds, pos.X, pos.Y, size.Width, scale);
        anchor.MonitorLeft = monitorBounds.Left;
        anchor.MonitorTop = monitorBounds.Top;
        _placementSettings = anchor;
        _onPlacementChanged?.Invoke(anchor);
    }

    private void OnCollapseClicked(object sender, RoutedEventArgs e)
    {
        _collapseDelayTimer.Stop();
        IslandAnimations.PlayPressSquish(CollapseButton, 0.9f);
        _viewModel.Collapse();
    }

    private void OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (_disposed || _gestureEvaluator is null)
        {
            return;
        }

        var props = e.GetCurrentPoint(RootGrid).Properties;
        var action = _gestureEvaluator.EvaluateWheel(props.MouseWheelDelta, props.IsHorizontalMouseWheel);
        if (action == IslandGestureAction.None)
        {
            return;
        }

        e.Handled = true;
        ExecuteGestureAction(action);
    }

    private void OnManipulationDelta(object sender, ManipulationDeltaRoutedEventArgs e)
    {
        if (_disposed || _gestureEvaluator is null || _swipeHandledInManipulation)
        {
            return;
        }

        var action = _gestureEvaluator.EvaluateHorizontalSwipe(e.Cumulative.Translation.X, e.Cumulative.Translation.Y);
        if (action == IslandGestureAction.None)
        {
            return;
        }

        _swipeHandledInManipulation = true;
        e.Handled = true;
        ExecuteGestureAction(action);
    }

    private void OnManipulationCompleted(object sender, ManipulationCompletedRoutedEventArgs e) =>
        _swipeHandledInManipulation = false;

    private async void ExecuteGestureAction(IslandGestureAction action)
    {
        _collapseDelayTimer.Stop();
        switch (action)
        {
            case IslandGestureAction.Expand:
                _viewModel.Expand();
                return;
            case IslandGestureAction.Collapse:
                _viewModel.Collapse();
                return;
            case IslandGestureAction.NextTrack or IslandGestureAction.PreviousTrack when _gestureHandler is not null:
                try
                {
                    await _gestureHandler(action);
                }
                catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or ObjectDisposedException)
                {
                    if (_logger is not null)
                    {
                        LogTopMostFailed(_logger);
                    }
                }

                break;
        }
    }

    private void RenderState()
    {
        var featured = _viewModel.FeaturedActivity;
        var secondary = _viewModel.SecondaryActivities;
        var expanded = _viewModel.IsExpanded;
        var previousFeaturedId = _lastFeaturedId;

        _lastExpanded = expanded;
        _lastFeaturedId = featured?.Id;

        CollapsedPanel.Visibility = expanded ? Visibility.Collapsed : Visibility.Visible;
        ExpandedPanel.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        PillContainer.CornerRadius = new CornerRadius(expanded ? _expandedCornerRadius : _collapsedCornerRadius);
        PillContainer.Padding = expanded ? new Thickness(16, 12, 16, 12) : new Thickness(14, 6, 14, 6);

        if (featured is null)
        {
            CollapsedTitleText.Text = IslandStrings.Get("Island_IdleTitle", "WindowsTools");
            ExpandedTitleText.Text = IslandStrings.Get("Island_IdleTitle", "WindowsTools");
            _lastCollapsedTitle = CollapsedTitleText.Text;
            _lastExpandedTitle = ExpandedTitleText.Text;
            _wasExtraBadgeVisible = false;
            _wasWaitingBadgeVisible = false;
            ExpandedSubtitleText.Text = IslandStrings.Get("Island_IdleSubtitle", "No active events");
            ExpandedSubtitleText.Visibility = Visibility.Visible;
            CollapsedExtraBadge.Visibility = Visibility.Collapsed;
            CollapsedWaitingBadge.Visibility = Visibility.Collapsed;
            WaitingBadge.Visibility = Visibility.Collapsed;
            CustomContentHost.Visibility = Visibility.Collapsed;
            CustomContentHost.Content = null;
            ActivityProgressBar.Visibility = Visibility.Collapsed;
            IndicatorsPanel.Visibility = Visibility.Collapsed;
            IndicatorsPanel.Children.Clear();
            _lastIndicatorSignature = string.Empty;
            _lastAgentView = false;
            _agentsView?.CloseDetail();
            DisposeDetailEscapeHook();
            StatusDot.Fill = GetStatusDotBrush(isWaiting: false);
            SyncCollapsedPulse(false);
            SyncWaitingNudge(false);
            SyncActiveBreathing(false);
            _targetWidth = expanded ? _expandedWidth : _collapsedWidth;
            _targetHeight = expanded ? _expandedHeight : _collapsedHeight;
            return;
        }

        var sameFeatured = string.Equals(previousFeaturedId, featured.Id, StringComparison.OrdinalIgnoreCase);

        var agentSessions = _viewModel.AgentSessions;
        var multiAgentMode = AgentSessionTracker.IsAgentActivity(featured) && agentSessions.Count > 1;
        var agentSummary = multiAgentMode ? AgentSessionSummary.From(agentSessions) : default;
        var isWaiting = multiAgentMode ? agentSummary.Waiting > 0 : featured.State == ActivityState.WaitingForUser;
        var isActive = !isWaiting && featured.State == ActivityState.Active;

        StatusDot.Fill = GetStatusDotBrush(isWaiting);
        CollapsedWaitingBadge.Visibility = isWaiting ? Visibility.Visible : Visibility.Collapsed;
        if (isWaiting && !_wasWaitingBadgeVisible && _isWindowShown)
        {
            IslandAnimations.PopIn(expanded ? WaitingBadge : CollapsedWaitingBadge, fromScale: 0.72f, overshootScale: 1.12f);
        }

        _wasWaitingBadgeVisible = isWaiting;
        SyncCollapsedPulse(isWaiting && !expanded);
        SyncWaitingNudge(isWaiting);
        SyncActiveBreathing(isActive && !expanded);

        var collapsedTitle = multiAgentMode
            ? AgentElapsedFormatter.FormatSummary(agentSummary)
            : featured.Title;
        CollapsedTitleText.Text = collapsedTitle;
        if (sameFeatured && !expanded && _isWindowShown && !string.IsNullOrEmpty(_lastCollapsedTitle) &&
            !string.Equals(_lastCollapsedTitle, collapsedTitle, StringComparison.Ordinal))
        {
            IslandAnimations.CrossSlideText(CollapsedTitleText);
        }

        _lastCollapsedTitle = collapsedTitle;
        ExpandedIcon.Glyph = string.IsNullOrWhiteSpace(featured.IconGlyph) ? "" : featured.IconGlyph;

        var collapsedExtraCount = multiAgentMode
            ? secondary.Count(static s => !AgentSessionTracker.IsAgentActivity(s))
            : secondary.Count;
        if (collapsedExtraCount > 0)
        {
            var fmt = IslandStrings.Get("Island_MoreActivitiesFormat", "+{0}");
            var nextExtra = string.Format(System.Globalization.CultureInfo.CurrentCulture, fmt, collapsedExtraCount);
            var extraChanged = !_wasExtraBadgeVisible || !string.Equals(CollapsedExtraText.Text, nextExtra, StringComparison.Ordinal);
            CollapsedExtraText.Text = nextExtra;
            CollapsedExtraBadge.Visibility = Visibility.Visible;
            if (extraChanged && !expanded && _isWindowShown)
            {
                IslandAnimations.PopIn(CollapsedExtraBadge, fromScale: 0.72f, overshootScale: 1.12f);
            }

            _wasExtraBadgeVisible = true;
        }
        else
        {
            CollapsedExtraBadge.Visibility = Visibility.Collapsed;
            _wasExtraBadgeVisible = false;
        }

        // Agent sessions get a dedicated list instead of the generic card, unless the publisher brings its own view.
        var isAgentView = expanded &&
                          featured.CreateExpandedContent is null &&
                          AgentSessionTracker.IsAgentActivity(featured);
        _lastAgentView = isAgentView;

        // In the agents list every session already has a row, so only other modules stay as chips.
        var indicators = isAgentView
            ? secondary.Where(static s => !AgentSessionTracker.IsAgentActivity(s)).ToList()
            : secondary;

        if (isAgentView)
        {
            var sessions = _viewModel.AgentSessions;
            var summary = AgentSessionSummary.From(sessions);

            ExpandedTitleText.Text = IslandStrings.Get("Island_Agents_Title", "AI agents");
            ExpandedSubtitleText.Text = AgentElapsedFormatter.FormatSummary(summary);
            ExpandedSubtitleText.Visibility = Visibility.Visible;
            WaitingBadge.Visibility = summary.Waiting > 0 ? Visibility.Visible : Visibility.Collapsed;

            _agentsView ??= new AgentsExpandedView(_viewModel);
            if (!ReferenceEquals(CustomContentHost.Content, _agentsView))
            {
                _agentsView.DetailViewChanged += OnAgentsDetailViewChanged;
                CustomContentHost.Content = _agentsView;
            }

            _agentsView.Refresh(IsLightActive);
            SyncDetailEscapeHook();
            CustomContentHost.Visibility = Visibility.Visible;
            ActivityProgressBar.Visibility = Visibility.Collapsed;

            _targetWidth = _agentsExpandedWidth;
            _targetHeight = IslandMotion.AgentCardHeight(
                sessions.Count,
                indicators.Count > 0,
                hasDailySummary: _viewModel.AgentDailySummary is not null,
                isDetailOpen: _agentsView.IsDetailOpen);
        }
        else
        {
            _agentsView?.CloseDetail();
            DisposeDetailEscapeHook();
            ExpandedTitleText.Text = featured.Title;
            if (sameFeatured && expanded && _isWindowShown && !string.IsNullOrEmpty(_lastExpandedTitle) &&
                !string.Equals(_lastExpandedTitle, featured.Title, StringComparison.Ordinal))
            {
                IslandAnimations.CrossSlideText(ExpandedTitleText);
            }

            _lastExpandedTitle = featured.Title;
            ExpandedSubtitleText.Text = featured.Subtitle ?? string.Empty;
            ExpandedSubtitleText.Visibility = string.IsNullOrWhiteSpace(featured.Subtitle)
                ? Visibility.Collapsed
                : Visibility.Visible;
            WaitingBadge.Visibility = isWaiting ? Visibility.Visible : Visibility.Collapsed;

            if (expanded)
            {
                var custom = featured.CreateExpandedContent?.Invoke();
                if (custom is not null)
                {
                    CustomContentHost.Content = custom;
                    CustomContentHost.Visibility = Visibility.Visible;
                    ActivityProgressBar.Visibility = Visibility.Collapsed;
                }
                else if (featured.Progress is double progress)
                {
                    CustomContentHost.Content = null;
                    CustomContentHost.Visibility = Visibility.Collapsed;
                    ActivityProgressBar.Value = Math.Clamp(progress, 0.0, 1.0);
                    ActivityProgressBar.Visibility = Visibility.Visible;
                }
                else
                {
                    CustomContentHost.Content = null;
                    CustomContentHost.Visibility = Visibility.Collapsed;
                    ActivityProgressBar.Visibility = Visibility.Collapsed;
                }

                _targetWidth = _expandedWidth;
                _targetHeight = _expandedHeight;
            }
            else
            {
                CustomContentHost.Content = null;
                CustomContentHost.Visibility = Visibility.Collapsed;
                ActivityProgressBar.Visibility = Visibility.Collapsed;

                _targetWidth = isWaiting || multiAgentMode ? _collapsedWaitingWidth : _collapsedWidth;
                _targetHeight = _collapsedHeight;
            }
        }

        var signature = string.Join(";", indicators.Select(static s => $"{s.ModuleId}:{s.Id}:{s.Title}"));
        if (!string.Equals(signature, _lastIndicatorSignature, StringComparison.Ordinal))
        {
            _lastIndicatorSignature = signature;
            IndicatorsPanel.Children.Clear();
            if (indicators.Count > 0)
            {
                IndicatorsPanel.Visibility = Visibility.Visible;
                foreach (var item in indicators)
                {
                    var chipLabel = new TextBlock
                    {
                        Text = item.Title,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        TextWrapping = TextWrapping.NoWrap,
                        MaxWidth = 136,
                        Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                    };
                    var chip = new Button
                    {
                        Content = chipLabel,
                        Padding = new Thickness(8, 2, 8, 2),
                        Tag = item.Id,
                        Style = (Style)Application.Current.Resources["SubtleButtonStyle"]
                    };
                    ToolTipService.SetToolTip(chip, item.Title);
                    chip.Click += OnIndicatorClicked;
                    IslandAnimations.AttachTactileFeedback(chip, hoverScale: 1.04f, pressScale: 0.95f);
                    IndicatorsPanel.Children.Add(chip);
                }

                if (_lastExpanded)
                {
                    IslandAnimations.FadeSlideStagger(IndicatorsPanel.Children, fromOffsetY: 6f, fromOffsetX: 4f);
                }
            }
            else
            {
                IndicatorsPanel.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void SyncCollapsedPulse(bool shouldPulse)
    {
        shouldPulse = shouldPulse && IslandAnimations.AreEnabled;
        if (shouldPulse == _isPulsing)
        {
            return;
        }

        _isPulsing = shouldPulse;
        if (shouldPulse)
        {
            IslandAnimations.StartPulse(StatusHalo);
        }
        else
        {
            IslandAnimations.StopPulse(StatusHalo);
        }
    }

    private void SyncWaitingNudge(bool shouldNudge)
    {
        shouldNudge = shouldNudge && IslandAnimations.AreEnabled;
        if (shouldNudge == _isWaitingNudgeActive)
        {
            return;
        }

        _isWaitingNudgeActive = shouldNudge;
        if (shouldNudge)
        {
            IslandAnimations.StartAttentionNudge(CollapsedWaitingBadge);
            IslandAnimations.StartAttentionNudge(WaitingBadge);
        }
        else
        {
            IslandAnimations.StopAttentionNudge(CollapsedWaitingBadge);
            IslandAnimations.StopAttentionNudge(WaitingBadge);
        }
    }

    private void SyncActiveBreathing(bool shouldBreathe)
    {
        shouldBreathe = shouldBreathe && IslandAnimations.AreEnabled && IslandAnimations.Style == IslandAnimationStyle.Dynamic;
        if (shouldBreathe == _isActiveBreathing)
        {
            return;
        }

        _isActiveBreathing = shouldBreathe;
        if (shouldBreathe)
        {
            IslandAnimations.StartBreathingGlow(StatusDot);
        }
        else
        {
            IslandAnimations.StopBreathingGlow(StatusDot);
        }
    }

    private void OnIndicatorClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id })
        {
            _viewModel.SelectActivity(id);
        }
    }

    private void RepositionAndSyncVisibility(bool animate = false)
    {
        if (!_viewModel.IsVisible)
        {
            StopSizeAnimation();
            SyncCollapsedPulse(false);
            SyncWaitingNudge(false);
            SyncActiveBreathing(false);
            _currentSizePx = null;
            _isWindowShown = false;
            AppWindow.Hide();
            return;
        }

        var bounds = ResolveTargetDisplayBounds();

        var dpi = WindowPlacementInterop.GetWindowDpi(_hwnd);
        var scale = dpi / 96.0;

        (int Width, int Height) target = ((int)Math.Round(_targetWidth * scale), (int)Math.Round(_targetHeight * scale));
        var topOffsetPx = (int)Math.Round(_topOffset * scale);

        if (_isDragging)
        {
            return;
        }

        if (_sizeAnimationTimer.IsRunning && _animationTo == target)
        {
            // Same destination (for example an activity update mid-transition): let the running animation finish.
            _animationBounds = bounds;
            _animationTopOffsetPx = topOffsetPx;
            return;
        }

        if (animate &&
            _isWindowShown &&
            _currentSizePx is { } current &&
            current != target &&
            IslandAnimations.AreEnabled)
        {
            StartSizeAnimation(current, target, bounds, topOffsetPx);
            return;
        }

        StopSizeAnimation();

        var widthPx = target.Width;
        var heightPx = target.Height;
        var pos = IslandPlacementCalculator.ComputePosition(
            bounds,
            widthPx,
            heightPx,
            topOffsetPx,
            _placementSettings,
            scale);

        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(pos.X, pos.Y, widthPx, heightPx));
        AppWindow.Show(activateWindow: false);
        _isWindowShown = true;
        var positioned = OverlayWindowInterop.SetTopMostBoundsNoActivate(_hwnd, pos.X, pos.Y, widthPx, heightPx);
        if (!OverlayWindowInterop.IsTopMost(_hwnd) && AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = false;
            presenter.IsAlwaysOnTop = true;
            positioned = OverlayWindowInterop.SetTopMostBoundsNoActivate(_hwnd, pos.X, pos.Y, widthPx, heightPx) && positioned;
        }

        if ((!positioned || !OverlayWindowInterop.IsTopMost(_hwnd)) && _logger is not null)
        {
            LogTopMostFailed(_logger);
        }

        ApplyWindowCornerShape(_viewModel.IsExpanded, widthPx, heightPx, scale);

        // Re-clamp once if moving across monitors changed the window's effective DPI.
        var updatedDpi = WindowPlacementInterop.GetWindowDpi(_hwnd);
        if (updatedDpi != dpi)
        {
            var updatedScale = updatedDpi / 96.0;
            widthPx = (int)Math.Round(_targetWidth * updatedScale);
            heightPx = (int)Math.Round(_targetHeight * updatedScale);
            topOffsetPx = (int)Math.Round(_topOffset * updatedScale);
            pos = IslandPlacementCalculator.ComputePosition(
                bounds,
                widthPx,
                heightPx,
                topOffsetPx,
                _placementSettings,
                updatedScale);
            _ = OverlayWindowInterop.SetTopMostBoundsNoActivate(_hwnd, pos.X, pos.Y, widthPx, heightPx);
            ApplyWindowCornerShape(_viewModel.IsExpanded, widthPx, heightPx, updatedScale);
        }

        _currentSizePx = (widthPx, heightPx);
    }

    private void ApplyWindowCornerShape(bool expanded, int widthPx, int heightPx, double scale)
    {
        // Island is borderless (SetBorderAndTitleBar(false, false)), so Win11 DWM does not auto-round it;
        // clipping tightly at (cornerRadius + 1) * scale rounds all 4 corners without corner fringes.
        var radiusDip = (expanded ? _expandedCornerRadius : _collapsedCornerRadius) + 1;
        var radiusPx = (int)Math.Ceiling(radiusDip * scale);
        _ = OverlayWindowInterop.SetRoundedRegion(_hwnd, widthPx, heightPx, radiusPx);
    }

    private static PixelRect ToPixelRect(MonitorBounds b) => new(b.Left, b.Top, b.Right, b.Bottom);

    private void StartSizeAnimation(
        (int Width, int Height) from,
        (int Width, int Height) to,
        PixelRect bounds,
        int topOffsetPx)
    {
        var growing = (long)to.Width * to.Height > (long)from.Width * from.Height;
        _animationFrom = from;
        _animationTo = to;
        _animationBounds = bounds;
        _animationTopOffsetPx = topOffsetPx;

        // Expanding uses a brisk spring curve for Dynamic Island liveliness; collapses stay crisp without undershooting.
        var fullModeTransition = _lastExpanded == growing;
        _animationDuration = IslandMotion.ResolveDuration(IslandAnimations.Style, growing, fullModeTransition);
        _animationEasing = IslandMotion.ResolveEasing(IslandAnimations.Style, growing, fullModeTransition);
        _sizeAnimationClock.Restart();
        if (!_sizeAnimationTimer.IsRunning)
        {
            _sizeAnimationTimer.Start();
        }
    }

    private void StopSizeAnimation()
    {
        _sizeAnimationTimer.Stop();
        _sizeAnimationClock.Reset();
    }

    private void OnSizeAnimationTick(DispatcherQueueTimer sender, object args)
    {
        if (_disposed)
        {
            StopSizeAnimation();
            return;
        }

        var progress = IslandMotion.Progress(_sizeAnimationClock.Elapsed, _animationDuration);
        var eased = _animationEasing(progress);
        var width = IslandMotion.ClampPixel(IslandMotion.Lerp(_animationFrom.Width, _animationTo.Width, eased), 1, _animationBounds.Width);
        var height = IslandMotion.ClampPixel(IslandMotion.Lerp(_animationFrom.Height, _animationTo.Height, eased), 1, _animationBounds.Height);
        var animScale = WindowPlacementInterop.GetWindowDpi(_hwnd) / 96.0;
        var pos = IslandPlacementCalculator.ComputePosition(
            _animationBounds,
            width,
            height,
            _animationTopOffsetPx,
            _placementSettings,
            animScale);

        _ = OverlayWindowInterop.SetTopMostBoundsNoActivate(_hwnd, pos.X, pos.Y, width, height);
        ApplyWindowCornerShape(_lastExpanded, width, height, animScale);
        _currentSizePx = (width, height);

        if (progress >= 1)
        {
            StopSizeAnimation();
        }
    }

    private PixelRect ResolveTargetDisplayBounds()
    {
        if (_placementSettings.HasCustomPosition)
        {
            return ResolveDisplayBoundsForPoint(
                _placementSettings.MonitorLeft + 16,
                _placementSettings.MonitorTop + 16);
        }

        var primary = DisplayArea.Primary;
        return primary is not null
            ? new PixelRect(
                primary.OuterBounds.X,
                primary.OuterBounds.Y,
                primary.OuterBounds.X + primary.OuterBounds.Width,
                primary.OuterBounds.Y + primary.OuterBounds.Height)
            : ToPixelRect(OverlayWindowInterop.GetMonitorBounds(_hwnd));
    }

    private static PixelRect ResolveDisplayBoundsForPoint(int x, int y)
    {
        var work = WindowPlacementInterop.GetMonitorWorkArea(x, y);
        return new PixelRect(work.Left, work.Top, work.Right, work.Bottom);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to keep Island overlay window topmost.")]
    private static partial void LogTopMostFailed(ILogger logger);
}
