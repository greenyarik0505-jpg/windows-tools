using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace WindowsTools.Modules.Island.Agents;

/// <summary>
/// Expanded Island content listing every live AI agent session: status dot, name, published detail line and time in state.
/// </summary>
internal sealed class AgentsExpandedView : Grid
{
    private const double _rowHeight = IslandMotion.AgentRowHeight - _rowSpacing;
    private const double _rowSpacing = 4;
    private const double _dotSize = 8;

    private readonly IslandViewModel _viewModel;
    private readonly StackPanel _list;
    private readonly DispatcherQueueTimer _elapsedTimer;
    private readonly List<RowParts> _rows = [];
    private readonly HashSet<string> _shownIds = new(StringComparer.OrdinalIgnoreCase);

    private string _signature = string.Empty;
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
        Children.Add(scroller);

        // Only ticks while the expanded card is on screen; "12 s ago" labels need a one-second resolution.
        _elapsedTimer = DispatcherQueue.CreateTimer();
        _elapsedTimer.Interval = TimeSpan.FromSeconds(1);
        _elapsedTimer.IsRepeating = true;
        _elapsedTimer.Tick += OnElapsedTick;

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
    /// Rebuilds rows when the sessions changed and refreshes the time labels.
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
        var signature = $"{_isLight}\n" + string.Join(
            "\n",
            sessions.Select(static s => $"{s.Id}|{s.Status}|{s.Title}|{s.Detail}|{s.OnPrimaryAction is not null}"));

        if (!string.Equals(signature, _signature, StringComparison.Ordinal))
        {
            _signature = signature;
            RebuildRows(sessions);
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
        _signature = string.Empty;
        Refresh();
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
        foreach (var row in _rows)
        {
            IslandAnimations.StopPulse(row.Halo);
        }
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        if (!_hasExplicitTheme)
        {
            RefreshTheme();
        }
    }

    private void OnElapsedTick(DispatcherQueueTimer sender, object args) => UpdateElapsed();

    private void SyncTimer()
    {
        if (_isLoaded && _rows.Count > 0)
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
            var next = AgentElapsedFormatter.Format(now - row.Session.StatusSince);
            if (!string.Equals(row.ElapsedText.Text, next, StringComparison.Ordinal))
            {
                row.ElapsedText.Text = next;
            }
        }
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

        var liveIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var session in sessions)
        {
            liveIds.Add(session.Id);
            var row = CreateRow(session, elapsedTooltip, openTooltip, _isLight);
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

    private static RowParts CreateRow(AgentSessionView session, string elapsedTooltip, string openTooltip, bool isLight)
    {
        var isWaiting = session.Status == AgentIslandStatus.Waiting;
        var statusBrush = StatusBrush(session.Status, isLight);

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

        var titleBrush = new SolidColorBrush(isLight
            ? Windows.UI.Color.FromArgb(255, 17, 24, 39)
            : Windows.UI.Color.FromArgb(255, 248, 250, 252));
        var mutedBrush = new SolidColorBrush(isLight
            ? Windows.UI.Color.FromArgb(255, 71, 85, 105)
            : Windows.UI.Color.FromArgb(255, 148, 163, 184));

        var title = new TextBlock
        {
            Text = session.Title,
            Foreground = titleBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
        };
        var detail = new TextBlock
        {
            Text = session.Detail ?? string.Empty,
            Foreground = mutedBrush,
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
            Foreground = isWaiting
                ? new SolidColorBrush(isLight
                    ? Windows.UI.Color.FromArgb(255, 180, 83, 9)
                    : Windows.UI.Color.FromArgb(255, 252, 211, 77))
                : mutedBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
        };

        ToolTipService.SetToolTip(elapsed, elapsedTooltip);

        var content = new Grid { ColumnSpacing = 10 };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        SetColumn(dotHost, 0);
        SetColumn(textStack, 1);
        SetColumn(elapsed, 2);
        content.Children.Add(dotHost);
        content.Children.Add(textStack);
        content.Children.Add(elapsed);

        var background = new SolidColorBrush(isWaiting
            ? (isLight ? Windows.UI.Color.FromArgb(31, 245, 158, 11) : Windows.UI.Color.FromArgb(36, 245, 158, 11))
            : (isLight ? Windows.UI.Color.FromArgb(255, 255, 255, 255) : Windows.UI.Color.FromArgb(20, 255, 255, 255)));
        var borderBrush = new SolidColorBrush(isLight
            ? Windows.UI.Color.FromArgb(255, 226, 221, 213)
            : Windows.UI.Color.FromArgb(24, 255, 255, 255));

        FrameworkElement root;
        if (session.OnPrimaryAction is { } action)
        {
            // Only sessions whose publisher supplied an action are clickable; the Island never invents one.
            var button = new Button
            {
                Content = content,
                Height = _rowHeight,
                Padding = new Thickness(10, 4, 10, 4),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = background,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
            };
            ToolTipService.SetToolTip(button, openTooltip);
            button.Click += (_, _) => action();
            root = button;
        }
        else
        {
            root = new Border
            {
                Child = content,
                Height = _rowHeight,
                Padding = new Thickness(10, 4, 10, 4),
                Background = background,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
            };
        }

        AutomationProperties.SetName(
            root,
            string.IsNullOrEmpty(session.Detail) ? session.Title : $"{session.Title}, {session.Detail}");

        return new RowParts(session, root, halo, elapsed);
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

    internal static Brush StatusBrush(AgentIslandStatus status, bool isLight = false) => new SolidColorBrush(status switch
    {
        AgentIslandStatus.Waiting => isLight
            ? Windows.UI.Color.FromArgb(255, 217, 119, 6)
            : Windows.UI.Color.FromArgb(255, 251, 191, 36),
        AgentIslandStatus.Working => isLight
            ? Windows.UI.Color.FromArgb(255, 29, 78, 216)
            : Windows.UI.Color.FromArgb(255, 96, 205, 255),
        AgentIslandStatus.Error => isLight
            ? Windows.UI.Color.FromArgb(255, 220, 38, 38)
            : Windows.UI.Color.FromArgb(255, 248, 113, 113),
        _ => isLight
            ? Windows.UI.Color.FromArgb(255, 100, 116, 139)
            : Windows.UI.Color.FromArgb(255, 148, 163, 184),
    });

    private sealed record RowParts(AgentSessionView Session, FrameworkElement Root, Ellipse Halo, TextBlock ElapsedText);
}
