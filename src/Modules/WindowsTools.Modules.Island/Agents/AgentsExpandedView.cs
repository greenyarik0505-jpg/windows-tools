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
    private readonly HashSet<string> _expandedGroups = new(StringComparer.OrdinalIgnoreCase);

    private string _signature = string.Empty;
    private bool _isLoaded;
    private bool _isDetailOpen;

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
    }

    /// <summary>Occurs when a session detail card opens or closes (reserved for overlay sizing).</summary>
    public event EventHandler? DetailViewChanged;

    /// <summary>Gets whether a session detail card is open.</summary>
    public bool IsDetailOpen => _isDetailOpen;

    /// <summary>Closes an open detail card if present.</summary>
    public bool CloseDetail()
    {
        if (!_isDetailOpen)
        {
            return false;
        }

        _isDetailOpen = false;
        DetailViewChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Applies light/dark styling from the Island theme provider.</summary>
    public void RefreshTheme(bool? isLight = null) => Refresh(isLight);

    /// <summary>
    /// Rebuilds rows when the sessions changed and refreshes the time labels.
    /// </summary>
    public void Refresh(bool? isLight = null)
    {
        var sessions = _viewModel.AgentSessions;
        var signature = string.Join(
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
        IslandAnimations.FadeSlideStagger(_list.Children, fromOffsetY: 8f);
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
            row.ElapsedText.Text = AgentElapsedFormatter.Format(now - row.Session.StatusSince);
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

        var groups = AgentSessionGrouper.Group(sessions);
        var elapsedTooltip = IslandStrings.Get(
            "Island_Agents_ElapsedTooltip",
            "Time in the current state, since the Island noticed the change");
        var openTooltip = IslandStrings.Get("Island_Agents_OpenSessionTooltip", "Open session");
        var expandGroupTooltip = IslandStrings.Get("Island_Agents_GroupExpandTooltip", "Show sessions in group");
        var collapseGroupTooltip = IslandStrings.Get("Island_Agents_GroupCollapseTooltip", "Collapse group");

        var liveIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var liveGroupKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var newIndex = 0;
        foreach (var group in groups)
        {
            liveGroupKeys.Add(group.GroupKey);
            if (!group.IsGroup)
            {
                var session = group.Sessions[0];
                liveIds.Add(session.Id);
                AddRow(CreateRow(session, group.Provider, elapsedTooltip, openTooltip, indented: false), session.Id, ref newIndex);
                continue;
            }

            var isGroupExpanded = _expandedGroups.Contains(group.GroupKey);
            var groupRow = CreateGroupRow(
                group,
                isGroupExpanded,
                elapsedTooltip,
                isGroupExpanded ? collapseGroupTooltip : expandGroupTooltip);
            AddRow(groupRow, group.GroupKey, ref newIndex);

            if (isGroupExpanded)
            {
                foreach (var session in group.Sessions)
                {
                    liveIds.Add(session.Id);
                    AddRow(CreateRow(session, group.Provider, elapsedTooltip, openTooltip, indented: true), session.Id, ref newIndex);
                }
            }
        }

        _expandedGroups.IntersectWith(liveGroupKeys);
        _shownIds.IntersectWith(liveIds);
        _shownIds.UnionWith(liveGroupKeys);
    }

    private void AddRow(RowParts row, string animationKey, ref int newIndex)
    {
        _rows.Add(row);
        _list.Children.Add(row.Root);

        if (_isLoaded)
        {
            SyncPulse(row);
        }

        // New rows stagger in smoothly; existing ones are rebuilt in place without motion to avoid flicker.
        if (_shownIds.Add(animationKey) && _isLoaded)
        {
            IslandAnimations.FadeIn(row.Root, fromOffsetY: 8f, delay: IslandMotion.StaggerDelay(newIndex++));
        }
    }

    private RowParts CreateGroupRow(
        AgentSessionGroup group,
        bool isExpanded,
        string elapsedTooltip,
        string toggleTooltip)
    {
        var representative = group.Sessions[0];
        var summaryText = AgentElapsedFormatter.FormatSummary(AgentSessionSummary.From(group.Sessions));
        var countText = IslandStrings.Get("Island_Agents_GroupCountFormat", "×{0}")
            .Replace("{0}", group.Sessions.Count.ToString(System.Globalization.CultureInfo.CurrentCulture), StringComparison.Ordinal);

        var row = BuildRowBase(
            representative with { Status = group.PrimaryStatus, StatusSince = group.StatusSince },
            group.Title,
            summaryText,
            group.Provider,
            countText,
            isExpanded ? "\uE70E" : "\uE70D",
            elapsedTooltip,
            toggleTooltip,
            indented: false,
            onClick: () =>
            {
                if (!_expandedGroups.Remove(group.GroupKey))
                {
                    _expandedGroups.Add(group.GroupKey);
                }

                _signature = string.Empty;
                Refresh();
            });
        return row;
    }

    private static RowParts CreateRow(
        AgentSessionView session,
        string? providerLabel,
        string elapsedTooltip,
        string openTooltip,
        bool indented) =>
        BuildRowBase(
            session,
            session.Title,
            session.Detail,
            providerLabel,
            countBadgeText: null,
            chevronGlyph: null,
            elapsedTooltip,
            openTooltip,
            indented,
            onClick: session.OnPrimaryAction);

    private static RowParts BuildRowBase(
        AgentSessionView session,
        string titleText,
        string? detailText,
        string? providerLabel,
        string? countBadgeText,
        string? chevronGlyph,
        string elapsedTooltip,
        string actionTooltip,
        bool indented,
        Action? onClick)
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
            Text = titleText,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
        };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        titleRow.Children.Add(title);

        if (!string.IsNullOrWhiteSpace(providerLabel))
        {
            titleRow.Children.Add(CreateInlineBadge(providerLabel, isAccent: false));
        }

        if (!string.IsNullOrWhiteSpace(countBadgeText))
        {
            titleRow.Children.Add(CreateInlineBadge(countBadgeText, isAccent: isWaiting));
        }

        var detail = new TextBlock
        {
            Text = detailText ?? string.Empty,
            Opacity = 0.75,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Visibility = string.IsNullOrWhiteSpace(detailText) ? Visibility.Collapsed : Visibility.Visible,
        };
        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 0 };
        textStack.Children.Add(titleRow);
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

        var rightStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        rightStack.Children.Add(elapsed);
        if (!string.IsNullOrEmpty(chevronGlyph))
        {
            rightStack.Children.Add(new FontIcon { Glyph = chevronGlyph, FontSize = 10, Opacity = 0.7 });
        }

        var content = new Grid { ColumnSpacing = 10 };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        SetColumn(dotHost, 0);
        SetColumn(textStack, 1);
        SetColumn(rightStack, 2);
        content.Children.Add(dotHost);
        content.Children.Add(textStack);
        content.Children.Add(rightStack);

        var background = isWaiting
            ? (Brush)Application.Current.Resources["SystemFillColorCautionBackgroundBrush"]
            : (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"];

        FrameworkElement root;
        if (onClick is not null)
        {
            var button = new Button
            {
                Content = content,
                Height = _rowHeight,
                Margin = indented ? new Thickness(12, 0, 0, 0) : default,
                Padding = new Thickness(10, 4, 10, 4),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = background,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(8),
            };
            ToolTipService.SetToolTip(button, actionTooltip);
            button.Click += (_, _) => onClick();
            IslandAnimations.AttachTactileFeedback(button, hoverScale: 1.015f, pressScale: 0.98f);
            root = button;
        }
        else
        {
            root = new Border
            {
                Child = content,
                Height = _rowHeight,
                Margin = indented ? new Thickness(12, 0, 0, 0) : default,
                Padding = new Thickness(10, 4, 10, 4),
                Background = background,
                CornerRadius = new CornerRadius(8),
            };
        }

        AutomationProperties.SetName(
            root,
            string.IsNullOrEmpty(detailText) ? titleText : $"{titleText}, {detailText}");

        return new RowParts(session, root, halo, elapsed);
    }

    private static Border CreateInlineBadge(string text, bool isAccent) => new()
    {
        CornerRadius = new CornerRadius(5),
        Padding = new Thickness(5, 0, 5, 1),
        VerticalAlignment = VerticalAlignment.Center,
        Background = isAccent
            ? (Brush)Application.Current.Resources["SystemFillColorCautionBackgroundBrush"]
            : (Brush)Application.Current.Resources["ControlFillColorSecondaryBrush"],
        Child = new TextBlock
        {
            Text = text,
            FontSize = 11,
            Opacity = 0.85,
            Foreground = isAccent
                ? (Brush)Application.Current.Resources["SystemFillColorCautionBrush"]
                : (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
        },
    };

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
