using System.Numerics;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WindowsTools.Core.Activities;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Tray;
using WindowsTools.Interop;
using WindowsTools.Modules.Island.Gestures;
using WinRT.Interop;

namespace WindowsTools.Modules.Island;

/// <summary>
/// Non-activating always-on-top overlay window positioned top-center across monitors.
/// </summary>
public sealed partial class IslandOverlayWindow : Window
{
    private const int _collapsedWidth = 220;
    private const int _collapsedHeight = 38;
    private const int _expandedWidth = 380;
    private const int _expandedHeight = 164;
    private const int _topOffset = 8;

    private readonly IslandViewModel _viewModel;
    private readonly ILogger? _logger;
    private readonly ILocalizationService? _localization;
    private readonly IslandGestureEvaluator? _gestureEvaluator;
    private readonly Func<IslandGestureAction, Task>? _gestureHandler;
    private readonly nint _hwnd;
    private readonly Visual _pillVisual;
    private readonly Compositor _compositor;
    private readonly DisplayAreaWatcher _displayWatcher;
    private readonly DispatcherQueueTimer _fullscreenTimer;
    private readonly DispatcherQueueTimer _collapseDelayTimer;

    private bool _swipeHandledInManipulation;
    private bool _lastExpanded;
    private string? _lastFeaturedId;
    private string _lastIndicatorSignature = string.Empty;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="IslandOverlayWindow"/> class.
    /// </summary>
    /// <param name="viewModel">Island presentation state.</param>
    /// <param name="logger">Optional logger for window placement diagnostics.</param>
    /// <param name="localization">Optional localization service for live language updates.</param>
    /// <param name="gestureEvaluator">Optional evaluator handling wheel and swipe gestures inside Island.</param>
    /// <param name="gestureHandler">Optional callback handling track-switch gesture actions.</param>
    public IslandOverlayWindow(
        IslandViewModel viewModel,
        ILogger? logger = null,
        ILocalizationService? localization = null,
        IslandGestureEvaluator? gestureEvaluator = null,
        Func<IslandGestureAction, Task>? gestureHandler = null)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        _logger = logger;
        _localization = localization;
        _gestureEvaluator = gestureEvaluator;
        _gestureHandler = gestureHandler;

        InitializeComponent();
        _hwnd = WindowNative.GetWindowHandle(this);

        _pillVisual = ElementCompositionPreview.GetElementVisual(PillContainer);
        _compositor = _pillVisual.Compositor;

        ConfigureOverlayChrome();
        ApplyLocalizedStaticStrings();

        _viewModel.StateChanged += OnViewModelStateChanged;
        if (_localization is not null)
        {
            _localization.LanguageChanged += OnLanguageChanged;
        }

        _displayWatcher = DisplayArea.CreateWatcher();
        _displayWatcher.Added += OnDisplayChanged;
        _displayWatcher.Removed += OnDisplayChanged;
        _displayWatcher.Updated += OnDisplayChanged;
        _displayWatcher.Start();

        _collapseDelayTimer = DispatcherQueue.CreateTimer();
        _collapseDelayTimer.Interval = TimeSpan.FromMilliseconds(350);
        _collapseDelayTimer.IsRepeating = false;
        _collapseDelayTimer.Tick += OnCollapseDelayTick;

        // Only polls while the Island actually has an active activity visible on screen (0% CPU when idle).
        _fullscreenTimer = DispatcherQueue.CreateTimer();
        _fullscreenTimer.Interval = TimeSpan.FromSeconds(1);
        _fullscreenTimer.IsRepeating = true;
        _fullscreenTimer.Tick += OnFullscreenCheckTick;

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

        _displayWatcher.Stop();
        _displayWatcher.Added -= OnDisplayChanged;
        _displayWatcher.Removed -= OnDisplayChanged;
        _displayWatcher.Updated -= OnDisplayChanged;

        if (_localization is not null)
        {
            _localization.LanguageChanged -= OnLanguageChanged;
        }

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
        ToolTipService.SetToolTip(CollapseButton, IslandStrings.Get("Island_CollapseTooltip", "Collapse"));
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

            RenderState();
            RepositionAndSyncVisibility();

            if (_viewModel.FeaturedActivity is not null &&
                !_viewModel.IsHiddenForFullscreen &&
                (_lastExpanded != previousExpanded ||
                 !string.Equals(_lastFeaturedId, previousFeaturedId, StringComparison.OrdinalIgnoreCase)))
            {
                PlayTransitionAnimation();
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
        PillContainer.Padding = expanded ? new Thickness(16, 12, 16, 12) : new Thickness(14, 6, 14, 6);

        if (featured is null)
        {
            CollapsedTitleText.Text = IslandStrings.Get("Island_IdleTitle", "WindowsTools");
            ExpandedTitleText.Text = IslandStrings.Get("Island_IdleTitle", "WindowsTools");
            ExpandedSubtitleText.Text = IslandStrings.Get("Island_IdleSubtitle", "No active events");
            CollapsedExtraBadge.Visibility = Visibility.Collapsed;
            WaitingBadge.Visibility = Visibility.Collapsed;
            CustomContentHost.Visibility = Visibility.Collapsed;
            CustomContentHost.Content = null;
            ActivityProgressBar.Visibility = Visibility.Collapsed;
            IndicatorsPanel.Visibility = Visibility.Collapsed;
            IndicatorsPanel.Children.Clear();
            _lastIndicatorSignature = string.Empty;
            StatusDot.Fill = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
            return;
        }

        var isWaiting = featured.State == ActivityState.WaitingForUser;
        StatusDot.Fill = isWaiting
            ? (Brush)Application.Current.Resources["SystemFillColorCautionBrush"]
            : (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];

        CollapsedTitleText.Text = featured.Title;
        ExpandedTitleText.Text = featured.Title;
        ExpandedSubtitleText.Text = featured.Subtitle ?? string.Empty;
        ExpandedSubtitleText.Visibility = string.IsNullOrWhiteSpace(featured.Subtitle)
            ? Visibility.Collapsed
            : Visibility.Visible;

        ExpandedIcon.Glyph = string.IsNullOrWhiteSpace(featured.IconGlyph) ? "\uE8A7" : featured.IconGlyph;
        WaitingBadge.Visibility = isWaiting ? Visibility.Visible : Visibility.Collapsed;

        if (secondary.Count > 0)
        {
            var fmt = IslandStrings.Get("Island_MoreActivitiesFormat", "+{0}");
            CollapsedExtraText.Text = string.Format(System.Globalization.CultureInfo.CurrentCulture, fmt, secondary.Count);
            CollapsedExtraBadge.Visibility = Visibility.Visible;
        }
        else
        {
            CollapsedExtraBadge.Visibility = Visibility.Collapsed;
        }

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
        }
        else
        {
            CustomContentHost.Content = null;
            CustomContentHost.Visibility = Visibility.Collapsed;
            ActivityProgressBar.Visibility = Visibility.Collapsed;
        }

        var signature = string.Join(";", secondary.Select(static s => $"{s.ModuleId}:{s.Id}:{s.Title}"));
        if (!string.Equals(signature, _lastIndicatorSignature, StringComparison.Ordinal))
        {
            _lastIndicatorSignature = signature;
            IndicatorsPanel.Children.Clear();
            if (secondary.Count > 0)
            {
                IndicatorsPanel.Visibility = Visibility.Visible;
                foreach (var item in secondary)
                {
                    var chip = new Button
                    {
                        Content = item.Title,
                        Padding = new Thickness(8, 2, 8, 2),
                        Tag = item.Id,
                        Style = (Style)Application.Current.Resources["SubtleButtonStyle"]
                    };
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

    private void OnIndicatorClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string id })
        {
            _viewModel.SelectActivity(id);
        }
    }

    private void RepositionAndSyncVisibility()
    {
        var hasActivity = _viewModel.FeaturedActivity is not null;
        if (hasActivity)
        {
            if (!_fullscreenTimer.IsRunning)
            {
                _fullscreenTimer.Start();
            }
        }
        else
        {
            _fullscreenTimer.Stop();
        }

        if (!hasActivity || _viewModel.IsHiddenForFullscreen)
        {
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

        var widthPx = (int)Math.Round((_viewModel.IsExpanded ? _expandedWidth : _collapsedWidth) * scale);
        var heightPx = (int)Math.Round((_viewModel.IsExpanded ? _expandedHeight : _collapsedHeight) * scale);
        var topOffsetPx = (int)Math.Round(_topOffset * scale);

        var pos = IslandPlacementCalculator.ComputeTopCenterPosition(bounds, widthPx, heightPx, topOffsetPx);

        AppWindow.Show(activateWindow: false);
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

        // Re-clamp once if moving across monitors changed the window's effective DPI.
        var updatedDpi = WindowPlacementInterop.GetWindowDpi(_hwnd);
        if (updatedDpi != dpi)
        {
            var updatedScale = updatedDpi / 96.0;
            widthPx = (int)Math.Round((_viewModel.IsExpanded ? _expandedWidth : _collapsedWidth) * updatedScale);
            heightPx = (int)Math.Round((_viewModel.IsExpanded ? _expandedHeight : _collapsedHeight) * updatedScale);
            topOffsetPx = (int)Math.Round(_topOffset * updatedScale);
            pos = IslandPlacementCalculator.ComputeTopCenterPosition(bounds, widthPx, heightPx, topOffsetPx);
            _ = OverlayWindowInterop.SetTopMostBoundsNoActivate(_hwnd, pos.X, pos.Y, widthPx, heightPx);
        }
    }

    private static PixelRect ToPixelRect(MonitorBounds b) => new(b.Left, b.Top, b.Right, b.Bottom);

    private void PlayTransitionAnimation()
    {
        var scaleAnim = _compositor.CreateVector3KeyFrameAnimation();
        scaleAnim.InsertKeyFrame(0.0f, new Vector3(0.96f, 0.96f, 1.0f));
        scaleAnim.InsertKeyFrame(1.0f, Vector3.One);
        scaleAnim.Duration = TimeSpan.FromMilliseconds(160);

        var opacityAnim = _compositor.CreateScalarKeyFrameAnimation();
        opacityAnim.InsertKeyFrame(0.0f, 0.88f);
        opacityAnim.InsertKeyFrame(1.0f, 1.0f);
        opacityAnim.Duration = TimeSpan.FromMilliseconds(140);

        _pillVisual.CenterPoint = new Vector3((float)(PillContainer.ActualWidth / 2.0), 0f, 0f);
        _pillVisual.StartAnimation(nameof(_pillVisual.Scale), scaleAnim);
        _pillVisual.StartAnimation(nameof(_pillVisual.Opacity), opacityAnim);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to keep Island overlay window topmost.")]
    private static partial void LogTopMostFailed(ILogger logger);
}
