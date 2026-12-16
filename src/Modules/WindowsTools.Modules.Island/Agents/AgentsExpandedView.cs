using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace WindowsTools.Modules.Island.Agents;

/// <summary>
/// Expanded Island content listing live AI agent sessions, an aggregated daily summary, and an on-click session detail card.
/// </summary>
internal sealed class AgentsExpandedView : Grid
{
    private const double _rowHeight = IslandMotion.AgentRowHeight - _rowSpacing;
    private const double _rowSpacing = 4;
    private const double _dotSize = 8;

    private readonly IslandViewModel _viewModel;
    private readonly Grid _listHost;
    private readonly StackPanel _list;
    private readonly Border _dailySummaryBorder;
    private readonly TextBlock _dailySummaryText;
    private readonly AgentSessionDetailView _detailView;
    private readonly DispatcherQueueTimer _elapsedTimer;
    private readonly List<RowParts> _rows = [];
    private readonly HashSet<string> _shownIds = new(StringComparer.OrdinalIgnoreCase);

    private string _signature = string.Empty;
    private string? _selectedSessionId;
    private bool _isLoaded;
    private bool _isLight;
    private bool _hasExplicitTheme;

    public AgentsExpandedView(IslandViewModel viewModel)
    {
        _viewModel = viewModel;

        _list = new StackPanel { Spacing = _rowSpacing };
        AutomationProperties.SetName(_list, IslandStrings.Get("Island_Agents_ListName", "Agent sessions"));

        var scroller = new ScrollViewer
        {
            Content = _list,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };

        _dailySummaryText = new TextBlock
        {
            Opacity = 0.78,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        };
        _dailySummaryBorder = new Border
        {
            Child = _dailySummaryText,
            Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 6, 10, 6),
            Visibility = Visibility.Collapsed,
        };

        _listHost = new Grid { RowSpacing = 6 };
        _listHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _listHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        SetRow(scroller, 0);
        SetRow(_dailySummaryBorder, 1);
        _listHost.Children.Add(scroller);
        _listHost.Children.Add(_dailySummaryBorder);

        _detailView = new AgentSessionDetailView(() => CloseDetail())
        {
            Visibility = Visibility.Collapsed,
        };

        Children.Add(_listHost);
        Children.Add(_detailView);

        // Only ticks while the expanded card is on screen; "12 s ago" labels need a one-second resolution.
        _elapsedTimer = DispatcherQueue.CreateTimer();
        _elapsedTimer.Interval = TimeSpan.FromSeconds(1);
        _elapsedTimer.IsRepeating = true;
        _elapsedTimer.Tick += OnElapsedTick;

        KeyDown += OnKeyDown;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += OnActualThemeChanged;
    }

    public void RefreshTheme(bool? isLight = null)
    {
        if (isLight.HasValue)
        {
            _isLight = isLight.Value;
            _hasExplicitTheme = true;
        }
        else if (!_hasExplicitTheme)
        {
            _isLight = ActualTheme == ElementTheme.Light;
        }

        _signature = string.Empty;
        Refresh();
    }

    /// <summary>
    /// Occurs when the user opens or closes the session detail card.
    /// </summary>
    public event EventHandler? DetailViewChanged;

    /// <summary>
    /// Gets whether a session detail card is currently open.
    /// </summary>
    public bool IsDetailOpen => _selectedSessionId is not null;

    /// <summary>
    /// Closes the detail card if open and returns <c>true</c> when the view changed.
    /// </summary>
    public bool CloseDetail()
    {
        if (_selectedSessionId is null)
        {
            return false;
        }

        _selectedSessionId = null;
        _detailView.Visibility = Visibility.Collapsed;
        _listHost.Visibility = Visibility.Visible;
        DetailViewChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// Rebuilds rows when the sessions or daily summary changed and refreshes the time labels.
    /// </summary>
    public void Refresh(bool? isLight = null)
    {
        if (isLight.HasValue)
        {
            _isLight = isLight.Value;
            _hasExplicitTheme = true;
        }
        else if (!_hasExplicitTheme)
        {
            _isLight = ActualTheme == ElementTheme.Light;
        }

        var sessions = _viewModel.AgentSessions;
        var dailySummary = _viewModel.AgentDailySummary;
        var signature = $"{_isLight}\n{BuildSignature(sessions, dailySummary)}";

        if (!string.Equals(signature, _signature, StringComparison.Ordinal))
        {
            _signature = signature;
            RebuildRows(sessions);
            UpdateDailySummary(dailySummary);
        }

        if (_selectedSessionId is not null)
        {
            var selected = sessions.FirstOrDefault(
                s => string.Equals(s.Id, _selectedSessionId, StringComparison.OrdinalIgnoreCase));
            if (selected is null)
            {
                CloseDetail();
            }
            else
            {
                _detailView.Bind(selected, _viewModel.TimeProvider.GetUtcNow());
            }
        }

        UpdateElapsed();
        SyncTimer();
    }

    /// <summary>
    /// Re-reads localized strings after a language change.
    /// </summary>
    public void ApplyLocalizedStrings()
    {
        AutomationProperties.SetName(_list, IslandStrings.Get("Island_Agents_ListName", "Agent sessions"));
        _detailView.ApplyLocalizedStrings();
        _signature = string.Empty;
        Refresh();
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape && CloseDetail())
        {
            e.Handled = true;
        }
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        if (!_hasExplicitTheme)
        {
            _signature = string.Empty;
            Refresh();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = true;
        Refresh();
        foreach (var row in _rows)
        {
            SyncPulse(row);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = false;
        _elapsedTimer.Stop();
        CloseDetail();
        foreach (var row in _rows)
        {
            IslandAnimations.StopPulse(row.Halo);
        }
    }

    private void OnElapsedTick(DispatcherQueueTimer sender, object args) => UpdateElapsed();

    private void SyncTimer()
    {
        if (_isLoaded && (_rows.Count > 0 || IsDetailOpen))
        {
            if (!_elapsedTimer.IsRunning)
            {
                _elapsedTimer.Start();
            }
        }
        else
        {
            _elapsedTimer.Stop();
        }
    }

    private void UpdateElapsed()
    {
        var now = _viewModel.TimeProvider.GetUtcNow();
        foreach (var row in _rows)
        {
            row.ElapsedText.Text = AgentElapsedFormatter.Format(now - row.Session.StatusSince);
        }

        if (IsDetailOpen)
        {
            _detailView.UpdateElapsed(now);
        }
    }

    private void OpenDetail(AgentSessionView session)
    {
        _selectedSessionId = session.Id;
        _detailView.Bind(session, _viewModel.TimeProvider.GetUtcNow());
        _listHost.Visibility = Visibility.Collapsed;
        _detailView.Visibility = Visibility.Visible;
        _detailView.FocusBackButton();
        SyncTimer();
        DetailViewChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateDailySummary(AgentDailySummary? dailySummary)
    {
        if (dailySummary is null)
        {
            _dailySummaryBorder.Visibility = Visibility.Collapsed;
            return;
        }

        _dailySummaryText.Text = AgentDetailFormatter.FormatDailySummaryText(dailySummary);
        _dailySummaryBorder.Visibility = Visibility.Visible;
    }

    private void RebuildRows(IReadOnlyList<AgentSessionView> sessions)
    {
        foreach (var row in _rows)
        {
            IslandAnimations.StopPulse(row.Halo);
        }

        _rows.Clear();
        _list.Children.Clear();

        var elapsedTooltip = IslandStrings.Get(
            "Island_Agents_ElapsedTooltip",
            "Time in the current state, since the Island noticed the change");
        var openTooltip = IslandStrings.Get("Island_Agents_OpenSessionTooltip", "Open session");
        var detailsTooltip = IslandStrings.Get("Island_Agents_ViewDetailsTooltip", "View session details");

        var liveIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var session in sessions)
        {
            liveIds.Add(session.Id);
            var row = CreateRow(session, elapsedTooltip, openTooltip, detailsTooltip);
            _rows.Add(row);
            _list.Children.Add(row.Root);

            if (_isLoaded)
            {
                SyncPulse(row);
            }

            // New sessions slide in; existing ones are rebuilt in place without motion to avoid flicker.
            if (_shownIds.Add(session.Id) && _isLoaded)
            {
                IslandAnimations.FadeIn(row.Root, fromOffsetY: 6f);
            }
        }

        _shownIds.IntersectWith(liveIds);
    }

    private RowParts CreateRow(
        AgentSessionView session,
        string elapsedTooltip,
        string openTooltip,
        string detailsTooltip)
    {
        var isWaiting = session.Status == AgentIslandStatus.Waiting;
        var statusBrush = StatusBrush(session.Status);

        var halo = new Ellipse
        {
            Width = _dotSize,
            Height = _dotSize,
            Fill = statusBrush,
            Opacity = 0,
            IsHitTestVisible = false,
        };
        var dot = new Ellipse { Width = _dotSize, Height = _dotSize, Fill = statusBrush };
        var dotHost = new Grid { Width = _dotSize, Height = _dotSize, VerticalAlignment = VerticalAlignment.Center };
        dotHost.Children.Add(halo);
        dotHost.Children.Add(dot);

        var title = new TextBlock
        {
            Text = session.Title,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
        };
        var detail = new TextBlock
        {
            Text = session.Detail ?? string.Empty,
            Opacity = 0.75,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Visibility = session.Detail is null ? Visibility.Collapsed : Visibility.Visible,
        };
        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 0 };
        textStack.Children.Add(title);
        textStack.Children.Add(detail);

        var elapsed = new TextBlock
        {
            Opacity = 0.7,
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        };
        if (isWaiting)
        {
            elapsed.Foreground = (Brush)Application.Current.Resources["SystemFillColorCautionBrush"];
            elapsed.Opacity = 1;
        }

        ToolTipService.SetToolTip(elapsed, elapsedTooltip);

        var rowButtonContent = new Grid { ColumnSpacing = 10 };
        rowButtonContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rowButtonContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rowButtonContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        SetColumn(dotHost, 0);
        SetColumn(textStack, 1);
        SetColumn(elapsed, 2);
        rowButtonContent.Children.Add(dotHost);
        rowButtonContent.Children.Add(textStack);
        rowButtonContent.Children.Add(elapsed);

        var rowButton = new Button
        {
            Content = rowButtonContent,
            Height = _rowHeight,
            Padding = new Thickness(10, 4, 8, 4),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(8),
        };
        ToolTipService.SetToolTip(rowButton, detailsTooltip);
        rowButton.Click += (_, _) => OpenDetail(session);
        AutomationProperties.SetName(
            rowButton,
            string.IsNullOrEmpty(session.Detail) ? session.Title : $"{session.Title}, {session.Detail}");

        var background = isWaiting
            ? (Brush)Application.Current.Resources["SystemFillColorCautionBackgroundBrush"]
            : (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"];

        var containerGrid = new Grid { ColumnSpacing = 2 };
        containerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        SetColumn(rowButton, 0);
        containerGrid.Children.Add(rowButton);

        if (session.OnPrimaryAction is { } action)
        {
            containerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var terminalButton = new Button
            {
                Content = new FontIcon { Glyph = "\uE756", FontSize = 12 },
                Height = _rowHeight - 6,
                Width = 30,
                Padding = new Thickness(0),
                Margin = new Thickness(0, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
                CornerRadius = new CornerRadius(6),
                Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
            };
            ToolTipService.SetToolTip(terminalButton, openTooltip);
            AutomationProperties.SetName(terminalButton, openTooltip);
            terminalButton.Click += (_, _) => action();
            SetColumn(terminalButton, 1);
            containerGrid.Children.Add(terminalButton);
        }

        var root = new Border
        {
            Child = containerGrid,
            Height = _rowHeight,
            Background = background,
            CornerRadius = new CornerRadius(8),
        };

        return new RowParts(session, root, halo, elapsed);
    }

    private static string BuildSignature(IReadOnlyList<AgentSessionView> sessions, AgentDailySummary? dailySummary)
    {
        var sessionsPart = string.Join(
            "\n",
            sessions.Select(static s =>
                $"{s.Id}|{s.Status}|{s.Title}|{s.Detail}|{s.AgentKind}|{s.Model}|{s.Tokens}|{s.CostUsd}|{s.CostIsEstimate}|{s.RecentSteps?.Count ?? 0}|{s.OnPrimaryAction is not null}"));
        var summaryPart = dailySummary is null
            ? "none"
            : $"{dailySummary.Title}|{dailySummary.SessionCount}|{dailySummary.Tokens}|{dailySummary.CostUsd}|{dailySummary.CostIsEstimate}|{dailySummary.SummaryDate}|{dailySummary.IsFromAgentsModule}";
        return $"{sessionsPart}||{summaryPart}";
    }

    private static void SyncPulse(RowParts row)
    {
        if (row.Session.Status == AgentIslandStatus.Waiting)
        {
            IslandAnimations.StartPulse(row.Halo);
        }
        else
        {
            IslandAnimations.StopPulse(row.Halo);
        }
    }

    internal static Brush StatusBrush(AgentIslandStatus status) => (Brush)Application.Current.Resources[status switch
    {
        AgentIslandStatus.Waiting => "SystemFillColorCautionBrush",
        AgentIslandStatus.Working => "AccentFillColorDefaultBrush",
        AgentIslandStatus.Error => "SystemFillColorCriticalBrush",
        _ => "ControlStrongFillColorDefaultBrush",
    }];

    private sealed record RowParts(AgentSessionView Session, FrameworkElement Root, Ellipse Halo, TextBlock ElapsedText);
}
