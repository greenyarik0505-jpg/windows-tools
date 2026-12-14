using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WindowsTools.Core.Activities;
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
    private const int _collapsedWidth = 220;
    private const int _collapsedWaitingWidth = 260;
    private const int _collapsedHeight = 38;
    private const int _expandedWidth = 380;
    private const int _expandedHeight = 164;
    private const int _agentsExpandedWidth = 400;
    private const int _collapsedCornerRadius = 19;
    private const int _expandedCornerRadius = 14;
    private const int _topOffset = 8;

    private static readonly TimeSpan _expandFadeDelay = TimeSpan.FromMilliseconds(60);
    private static readonly TimeSpan _collapseFadeDelay = TimeSpan.FromMilliseconds(40);

    private readonly IslandViewModel _viewModel;
    private readonly ILogger? _logger;
    private readonly ILocalizationService? _localization;
    private readonly IslandGestureEvaluator? _gestureEvaluator;
    private readonly Func<IslandGestureAction, Task>? _gestureHandler;
    private readonly IAppThemeProvider? _themeProvider;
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
    private bool _isWindowShown;
    private (int Width, int Height)? _currentSizePx;
    private (int Width, int Height) _animationFrom;
    private (int Width, int Height) _animationTo;
    private TimeSpan _animationDuration;
    private Func<double, double> _animationEasing = IslandMotion.Decelerate;
    private PixelRect _animationBounds;
    private int _animationTopOffsetPx;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="IslandOverlayWindow"/> class.
    /// </summary>
    /// <param name="viewModel">Island presentation state.</param>
    /// <param name="logger">Optional logger for window placement diagnostics.</param>
    /// <param name="localization">Optional localization service for live language updates.</param>
    /// <param name="gestureEvaluator">Optional evaluator handling wheel and swipe gestures inside Island.</param>
    /// <param name="gestureHandler">Optional callback handling track-switch gesture actions.</param>
    /// <param name="themeProvider">Optional theme provider for live light/dark switching.</param>
    public IslandOverlayWindow(
        IslandViewModel viewModel,
        ILogger? logger = null,
        ILocalizationService? localization = null,
        IslandGestureEvaluator? gestureEvaluator = null,
        Func<IslandGestureAction, Task>? gestureHandler = null,
        IAppThemeProvider? themeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        _logger = logger;
        _localization = localization;
        _gestureEvaluator = gestureEvaluator;
        _gestureHandler = gestureHandler;
        _themeProvider = themeProvider;

        InitializeComponent();
        _hwnd = WindowNative.GetWindowHandle(this);

        ConfigureOverlayChrome();
        ApplyTheme();
        ApplyLocalizedStaticStrings();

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

        // Polls every second while the Island module is active so fullscreen apps suppress the overlay cleanly.
        _fullscreenTimer = DispatcherQueue.CreateTimer();
        _fullscreenTimer.Interval = TimeSpan.FromSeconds(1);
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
        _agentsView = null;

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
            }
            else if (_lastAgentView != previousAgentView ||
                     !string.Equals(_lastFeaturedId, previousFeaturedId, StringComparison.OrdinalIgnoreCase))
            {
                IslandAnimations.FadeIn(_lastExpanded ? ExpandedPanel : CollapsedPanel, fromOffsetY: 6f);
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
        _viewModel.Expand();
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        _collapseDelayTimer.Start();
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _collapseDelayTimer.Stop();
        if (!_viewModel.IsExpanded)
        {
            _viewModel.Expand();
            return;
        }

        _viewModel.FeaturedActivity?.OnPrimaryAction?.Invoke();
    }

    private void OnCollapseClicked(object sender, RoutedEventArgs e)
    {
        _collapseDelayTimer.Stop();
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
            StatusDot.Fill = GetStatusDotBrush(isWaiting: false);
            SyncCollapsedPulse(false);
            _targetWidth = expanded ? _expandedWidth : _collapsedWidth;
            _targetHeight = expanded ? _expandedHeight : _collapsedHeight;
            return;
        }

        var agentSessions = _viewModel.AgentSessions;
        var multiAgentMode = AgentSessionTracker.IsAgentActivity(featured) && agentSessions.Count > 1;
        var agentSummary = multiAgentMode ? AgentSessionSummary.From(agentSessions) : default;
        var isWaiting = multiAgentMode ? agentSummary.Waiting > 0 : featured.State == ActivityState.WaitingForUser;

        StatusDot.Fill = GetStatusDotBrush(isWaiting);
        CollapsedWaitingBadge.Visibility = isWaiting ? Visibility.Visible : Visibility.Collapsed;
        SyncCollapsedPulse(isWaiting && !expanded);

        CollapsedTitleText.Text = multiAgentMode
            ? AgentElapsedFormatter.FormatSummary(agentSummary)
            : featured.Title;
        ExpandedIcon.Glyph = string.IsNullOrWhiteSpace(featured.IconGlyph) ? "" : featured.IconGlyph;

        var collapsedExtraCount = multiAgentMode
            ? secondary.Count(static s => !AgentSessionTracker.IsAgentActivity(s))
            : secondary.Count;
        if (collapsedExtraCount > 0)
        {
            var fmt = IslandStrings.Get("Island_MoreActivitiesFormat", "+{0}");
            CollapsedExtraText.Text = string.Format(System.Globalization.CultureInfo.CurrentCulture, fmt, collapsedExtraCount);
            CollapsedExtraBadge.Visibility = Visibility.Visible;
        }
        else
        {
            CollapsedExtraBadge.Visibility = Visibility.Collapsed;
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
                CustomContentHost.Content = _agentsView;
            }

            _agentsView.Refresh(IsLightActive);
            CustomContentHost.Visibility = Visibility.Visible;
            ActivityProgressBar.Visibility = Visibility.Collapsed;

            _targetWidth = _agentsExpandedWidth;
            _targetHeight = IslandMotion.AgentCardHeight(sessions.Count, indicators.Count > 0);
        }
        else
        {
            ExpandedTitleText.Text = featured.Title;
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
                    IndicatorsPanel.Children.Add(chip);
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
            _currentSizePx = null;
            _isWindowShown = false;
            AppWindow.Hide();
            return;
        }

        var primary = DisplayArea.Primary;
        var bounds = primary is not null
            ? new PixelRect(
                primary.OuterBounds.X,
                primary.OuterBounds.Y,
                primary.OuterBounds.X + primary.OuterBounds.Width,
                primary.OuterBounds.Y + primary.OuterBounds.Height)
            : ToPixelRect(OverlayWindowInterop.GetMonitorBounds(_hwnd));

        var dpi = WindowPlacementInterop.GetWindowDpi(_hwnd);
        var scale = dpi / 96.0;

        (int Width, int Height) target = ((int)Math.Round(_targetWidth * scale), (int)Math.Round(_targetHeight * scale));
        var topOffsetPx = (int)Math.Round(_topOffset * scale);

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
        var pos = IslandPlacementCalculator.ComputeTopCenterPosition(bounds, widthPx, heightPx, topOffsetPx);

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
            pos = IslandPlacementCalculator.ComputeTopCenterPosition(bounds, widthPx, heightPx, topOffsetPx);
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

        // A full expand/collapse gets the longer Fluent timing; content-driven resizes (rows added) stay quick.
        _animationDuration = _lastExpanded == growing
            ? (growing ? IslandMotion.ExpandDuration : IslandMotion.CollapseDuration)
            : IslandMotion.ResizeDuration;
        _animationEasing = growing ? IslandMotion.Decelerate : IslandMotion.EasyEase;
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
        var width = IslandMotion.Lerp(_animationFrom.Width, _animationTo.Width, eased);
        var height = IslandMotion.Lerp(_animationFrom.Height, _animationTo.Height, eased);
        var pos = IslandPlacementCalculator.ComputeTopCenterPosition(_animationBounds, width, height, _animationTopOffsetPx);

        _ = OverlayWindowInterop.SetTopMostBoundsNoActivate(_hwnd, pos.X, pos.Y, width, height);
        var animScale = WindowPlacementInterop.GetWindowDpi(_hwnd) / 96.0;
        ApplyWindowCornerShape(_lastExpanded, width, height, animScale);
        _currentSizePx = (width, height);

        if (progress >= 1)
        {
            StopSizeAnimation();
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to keep Island overlay window topmost.")]
    private static partial void LogTopMostFailed(ILogger logger);
}
