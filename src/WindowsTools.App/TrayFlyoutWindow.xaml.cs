using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;
using WindowsTools.App.Services;
using WindowsTools.App.Styles;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Tray;
using WindowsTools.Interop;
using WinRT.Interop;

namespace WindowsTools.App;

/// <summary>
/// Lightweight tray flyout window hosting registered module sections.
/// </summary>
public sealed partial class TrayFlyoutWindow : Window
{
    private const int _logicalWidth = 360;
    private const int _minLogicalHeight = 160;
    private const int _maxLogicalHeight = 640;
    private const int _logicalMargin = 12;

    // Entrance rises towards its place; the exit sinks back towards the taskbar.
    private const double _entranceOffset = 16;
    private const double _sectionEntranceOffset = 10;
    private const double _exitOffset = 8;

    private readonly ITrayHost _trayHost;
    private readonly ILocalizationService _localizationService;
    private readonly nint _hwnd;
    private readonly HashSet<string> _collapsedSections = new(StringComparer.OrdinalIgnoreCase);

    // Bumped on every show/hide request, so an exit animation that finishes late cannot hide a reopened flyout.
    private int _visibilityVersion;
    private bool _isHiding;
    private (int X, int Y)? _lastAnchor;

    /// <summary>
    /// Initializes a new instance of the <see cref="TrayFlyoutWindow"/> class.
    /// </summary>
    /// <param name="trayHost">Tray host service providing module sections.</param>
    /// <param name="localizationService">Localization service managing UI language.</param>
    /// <param name="themeService">Theme service managing light/dark/system appearance.</param>
    public TrayFlyoutWindow(ITrayHost trayHost, ILocalizationService localizationService, ThemeService themeService)
    {
        ArgumentNullException.ThrowIfNull(trayHost);
        ArgumentNullException.ThrowIfNull(localizationService);
        ArgumentNullException.ThrowIfNull(themeService);
        _trayHost = trayHost;
        _localizationService = localizationService;

        InitializeComponent();
        _hwnd = WindowNative.GetWindowHandle(this);

        ConfigureWindowChrome();
        themeService.RegisterWindow(this, useAcrylicBackdrop: true);
        ApplyLocalizedStrings();

        _trayHost.SectionsChanged += OnSectionsChanged;
        _localizationService.LanguageChanged += OnLanguageChanged;
        Activated += OnWindowActivated;
        Closed += OnWindowClosed;

        RebuildSections();
    }

    /// <summary>
    /// Toggles flyout visibility anchored near the specified screen coordinates.
    /// </summary>
    public void ToggleAt(int anchorX, int anchorY)
    {
        if (AppWindow.IsVisible)
        {
            HideAnimated();
            return;
        }

        ShowAt(anchorX, anchorY);
    }

    /// <summary>
    /// Positions and activates the flyout near the specified screen coordinates.
    /// </summary>
    public void ShowAt(int anchorX, int anchorY)
    {
        _lastAnchor = (anchorX, anchorY);
        RebuildSections();

        _visibilityVersion++;
        _isHiding = false;
        SectionsScroller.ChangeView(null, 0, null, disableAnimation: true);

        // Content stays invisible until it has its final size, then plays the entrance in the final window.
        RootPanel.Opacity = 0;
        PlaceNear(anchorX, anchorY);
        AppWindow.Show();
        Activate();
        WindowPlacementInterop.BringToForeground(_hwnd);

        // Module content may change its size once it is loaded (templates, parts collapsed in Loaded): fit again then.
        var version = _visibilityVersion;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (version != _visibilityVersion || !AppWindow.IsVisible)
            {
                return;
            }

            PlaceNear(anchorX, anchorY);
            Motion.PlayEntrance(RootPanel, _entranceOffset);
            Motion.PlayStaggeredEntrance(SectionsPanel.Children, _sectionEntranceOffset);
        });
    }

    private void PlaceNear(int anchorX, int anchorY)
    {
        var workArea = WindowPlacementInterop.GetMonitorWorkArea(anchorX, anchorY);
        var dpi = WindowPlacementInterop.GetWindowDpi(_hwnd);
        var scale = dpi == 0 ? 1.0 : dpi / 96.0;

        // The window border is outside the XAML content, so add it on top of what the content needs.
        var frameWidthPx = Math.Max(0, AppWindow.Size.Width - AppWindow.ClientSize.Width);
        var frameHeightPx = Math.Max(0, AppWindow.Size.Height - AppWindow.ClientSize.Height);
        var widthPx = (int)Math.Round(_logicalWidth * scale) + frameWidthPx;
        var marginPx = (int)Math.Round(_logicalMargin * scale);
        var maxHeightPx = Math.Max(1, workArea.Bottom - workArea.Top - (2 * marginPx));
        var heightPx = Math.Min((int)Math.Round(MeasureLogicalHeight() * scale) + frameHeightPx, maxHeightPx);

        var position = TrayPlacementCalculator.ComputePosition(
            new PixelPoint(anchorX, anchorY),
            new PixelRect(workArea.Left, workArea.Top, workArea.Right, workArea.Bottom),
            widthPx,
            heightPx,
            marginPx);

        var bounds = new RectInt32(position.X, position.Y, widthPx, heightPx);
        if (AppWindow.Position.X != bounds.X || AppWindow.Position.Y != bounds.Y
            || AppWindow.Size.Width != bounds.Width || AppWindow.Size.Height != bounds.Height)
        {
            AppWindow.MoveAndResize(bounds);
        }
    }

    // The flyout grows with its sections instead of cutting them off; very long content scrolls.
    // Header and sections are measured on their own: a ScrollViewer does not report its full content height.
    private double MeasureLogicalHeight()
    {
        var padding = RootPanel.Padding;
        // Float on purpose: Size takes doubles in the XAML build but floats in some analyzers' view of the projection.
        var contentWidth = (float)(_logicalWidth - padding.Left - padding.Right);
        HeaderPanel.Measure(new Size(contentWidth, float.PositiveInfinity));
        SectionsPanel.Measure(new Size(contentWidth, float.PositiveInfinity));
        var height = padding.Top + HeaderPanel.DesiredSize.Height + RootPanel.RowSpacing
            + SectionsPanel.DesiredSize.Height + padding.Bottom;
        return Math.Clamp(Math.Ceiling(height), _minLogicalHeight, _maxLogicalHeight);
    }

    private void HideAnimated()
    {
        if (!AppWindow.IsVisible || _isHiding)
        {
            return;
        }

        _isHiding = true;
        var version = ++_visibilityVersion;
        Motion.PlayExit(RootPanel, _exitOffset, () =>
        {
            if (version != _visibilityVersion)
            {
                return;
            }

            _isHiding = false;
            AppWindow.Hide();
        });
    }

    private void ConfigureWindowChrome()
    {
        SystemBackdrop = new DesktopAcrylicBackdrop();

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            // A border without a title bar gives the Windows 11 rounded corners, hairline and shadow of system flyouts.
            presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
        }

        WindowPlacementInterop.ConfigureToolWindow(_hwnd);
        AppWindow.Hide();
    }

    private void ApplyLocalizedStrings()
    {
        Title = AppStrings.Get("TrayFlyout_Title", "WindowsTools");
        TitleText.Text = AppStrings.Get("TrayFlyout_Title", "WindowsTools");
        EmptyStateText.Text = AppStrings.Get("TrayFlyout_EmptyState", "No active module panels yet.");
        ToolTipService.SetToolTip(SettingsButton, AppStrings.Get("TrayFlyout_SettingsTooltip", "Settings"));
    }

    private void OnSectionsChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(RebuildSections);
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            ApplyLocalizedStrings();
            RebuildSections();
        });
    }

    private void RebuildSections()
    {
        SectionsPanel.Children.Clear();
        var sections = _trayHost.Sections;

        if (sections.Count == 0)
        {
            SectionsPanel.Children.Add(EmptyState);
            return;
        }

        var headerStyle = (Style)Application.Current.Resources["SectionHeaderTextBlockStyle"];
        var cardStyle = (Style)RootPanel.Resources["FlyoutSectionCardStyle"];
        var toggleTooltip = AppStrings.Get("TrayFlyout_ToggleSectionTooltip", "Collapse or expand section");
        foreach (var section in sections)
        {
            var isCollapsed = _collapsedSections.Contains(section.ModuleId);
            var container = new StackPanel { Spacing = 6 };

            var chevron = new FontIcon
            {
                Glyph = isCollapsed ? "\uE70D" : "\uE70E",
                FontSize = 10,
                Opacity = 0.7,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var headerGrid = new Grid { ColumnSpacing = 6 };
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var title = new TextBlock
            {
                Text = section.Title.ToUpper(CultureInfo.CurrentCulture),
                Style = headerStyle,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(title, 0);
            Grid.SetColumn(chevron, 1);
            headerGrid.Children.Add(title);
            headerGrid.Children.Add(chevron);

            var headerButton = new Button
            {
                Content = headerGrid,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(4, 2, 4, 2),
                BorderThickness = new Thickness(0),
                Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
            };
            ToolTipService.SetToolTip(headerButton, toggleTooltip);
            container.Children.Add(headerButton);

            Border? card = null;
            if (section.CreateContent() is UIElement element)
            {
                card = new Border
                {
                    Style = cardStyle,
                    Child = element,
                    Visibility = isCollapsed ? Visibility.Collapsed : Visibility.Visible,
                };
                container.Children.Add(card);
            }

            var moduleId = section.ModuleId;
            headerButton.Click += (_, _) =>
            {
                var collapsedNow = _collapsedSections.Contains(moduleId);
                if (collapsedNow)
                {
                    _collapsedSections.Remove(moduleId);
                }
                else
                {
                    _collapsedSections.Add(moduleId);
                }

                chevron.Glyph = collapsedNow ? "\uE70E" : "\uE70D";
                if (card is not null)
                {
                    card.Visibility = collapsedNow ? Visibility.Visible : Visibility.Collapsed;
                }

                if (_lastAnchor is { } anchor && AppWindow.IsVisible)
                {
                    PlaceNear(anchor.X, anchor.Y);
                }
            };

            SectionsPanel.Children.Add(container);
        }
    }

    private void OnSettingsClicked(object sender, RoutedEventArgs e)
    {
        // Hide at once: the settings window is about to take focus and should not wait for the exit animation.
        _visibilityVersion++;
        _isHiding = false;
        AppWindow.Hide();
        _trayHost.RequestSettings();
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated)
        {
            HideAnimated();
        }
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _trayHost.SectionsChanged -= OnSectionsChanged;
        _localizationService.LanguageChanged -= OnLanguageChanged;
        Activated -= OnWindowActivated;
        Closed -= OnWindowClosed;
    }
}
