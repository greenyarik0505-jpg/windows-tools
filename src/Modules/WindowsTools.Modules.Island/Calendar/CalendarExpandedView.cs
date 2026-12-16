using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WindowsTools.Modules.Island.Calendar;

/// <summary>Expanded Island card showing an interactive month grid and upcoming appointments when available.</summary>
internal sealed class CalendarExpandedView : StackPanel
{
    private readonly CalendarService _service;
    private readonly TextBlock _monthTitleText = new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _grid = new() { ColumnSpacing = 4, RowSpacing = 3 };
    private readonly StackPanel _eventsPanel = new() { Spacing = 3 };
    private readonly Button _dismissButton;

    private DateOnly _displayedMonth;

    public CalendarExpandedView(CalendarService service)
    {
        _service = service;
        var today = DateOnly.FromDateTime(DateTime.Now);
        _displayedMonth = new DateOnly(today.Year, today.Month, 1);

        Spacing = 8;
        VerticalAlignment = VerticalAlignment.Center;

        for (var c = 0; c < 7; c++)
        {
            _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        var subtle = Application.Current.Resources["SubtleButtonStyle"] as Style;
        var prevBtn = MakeIconBtn(subtle, "\uE76B", () => ShiftMonth(-1));
        var nextBtn = MakeIconBtn(subtle, "\uE76C", () => ShiftMonth(1));
        var todayBtn = new Button
        {
            Style = subtle,
            Padding = new Thickness(8, 2, 8, 2),
            Content = IslandStrings.Get("Island_Calendar_Today", "Today")
        };
        todayBtn.Click += (_, _) =>
        {
            var t = DateOnly.FromDateTime(DateTime.Now);
            _displayedMonth = new DateOnly(t.Year, t.Month, 1);
            Rebuild();
            IslandAnimations.PopIn(_grid, fromScale: 0.96f, overshootScale: 1.02f);
        };
        IslandAnimations.AttachTactileFeedback(todayBtn, hoverScale: 1.06f, pressScale: 0.93f);

        _dismissButton = MakeIconBtn(subtle, "\uE711", () => _service.SetPinned(false));
        ToolTipService.SetToolTip(_dismissButton, IslandStrings.Get("Island_Calendar_DismissTooltip", "Dismiss"));

        var header = new Grid { ColumnSpacing = 4 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        header.Children.Add(_monthTitleText);
        Grid.SetColumn(prevBtn, 1);
        header.Children.Add(prevBtn);
        Grid.SetColumn(todayBtn, 2);
        header.Children.Add(todayBtn);
        Grid.SetColumn(nextBtn, 3);
        header.Children.Add(nextBtn);
        Grid.SetColumn(_dismissButton, 4);
        header.Children.Add(_dismissButton);

        Children.Add(header);
        Children.Add(_grid);
        Children.Add(_eventsPanel);

        Loaded += (_, _) => { _service.StateChanged += OnStateChanged; Rebuild(); };
        Unloaded += (_, _) => _service.StateChanged -= OnStateChanged;
        Rebuild();
    }

    public void Refresh() => _ = DispatcherQueue?.TryEnqueue(Rebuild);

    private void OnStateChanged(object? sender, EventArgs e) => Refresh();

    private void ShiftMonth(int delta)
    {
        _displayedMonth = _displayedMonth.AddMonths(delta);
        Rebuild();
        if (IsLoaded)
        {
            IslandAnimations.FadeIn(_grid, fromOffsetY: 0f, fromOffsetX: delta > 0 ? 12f : -12f);
        }
    }

    private void Rebuild()
    {
        _monthTitleText.Text = _displayedMonth.ToString("MMMM yyyy", CultureInfo.CurrentCulture);
        _dismissButton.Visibility = _service.IsPinned ? Visibility.Visible : Visibility.Collapsed;

        var events = _service.UpcomingEvents;
        var eventDates = events.Select(e => DateOnly.FromDateTime(e.StartTime.LocalDateTime)).ToHashSet();
        var today = DateOnly.FromDateTime(DateTime.Now);
        var cells = CalendarCalculator.BuildMonthGrid(_displayedMonth.Year, _displayedMonth.Month, today, eventDates);

        _grid.Children.Clear();
        _grid.RowDefinitions.Clear();
        for (var r = 0; r < 7; r++)
        {
            _grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        var dayNames = CultureInfo.CurrentCulture.DateTimeFormat.ShortestDayNames;
        for (var c = 0; c < 7; c++)
        {
            var dowIndex = (c + 1) % 7; // Monday-first
            var hdr = new TextBlock
            {
                Text = dayNames[dowIndex],
                FontSize = 11,
                Opacity = 0.65,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            Grid.SetRow(hdr, 0);
            Grid.SetColumn(hdr, c);
            _grid.Children.Add(hdr);
        }

        var accentBrush = Application.Current.Resources["AccentFillColorDefaultBrush"] as Brush;
        for (var i = 0; i < cells.Length; i++)
        {
            var cell = cells[i];
            var r = (i / 7) + 1;
            var c = i % 7;

            var label = new TextBlock
            {
                Text = cell.Date.Day.ToString(CultureInfo.CurrentCulture),
                FontSize = 11,
                FontWeight = cell.IsToday || cell.HasEvents ? FontWeights.SemiBold : FontWeights.Normal,
                Opacity = cell.IsCurrentMonth ? 1.0 : 0.35,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            var box = new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(2),
                Background = cell.IsToday ? accentBrush : null,
                Child = label
            };
            Grid.SetRow(box, r);
            Grid.SetColumn(box, c);
            _grid.Children.Add(box);
        }

        _eventsPanel.Children.Clear();
        var visibleEvents = events.Where(e => e.EndTime > DateTimeOffset.UtcNow).Take(3).ToArray();
        if (visibleEvents.Length > 0)
        {
            _eventsPanel.Visibility = Visibility.Visible;
            foreach (var ev in visibleEvents)
            {
                var timeLabel = ev.IsAllDay
                    ? IslandStrings.Get("Island_Calendar_AllDay", "All day")
                    : ev.StartTime.LocalDateTime.ToString("ddd HH:mm", CultureInfo.CurrentCulture);
                _eventsPanel.Children.Add(new TextBlock
                {
                    Text = $"{timeLabel} · {ev.Title}",
                    FontSize = 11,
                    Opacity = 0.85,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }

            if (IsLoaded)
            {
                IslandAnimations.FadeSlideStagger(_eventsPanel.Children, fromOffsetY: 6f);
            }
        }
        else
        {
            // No calendars or events configured -> keep strictly the month grid.
            _eventsPanel.Visibility = Visibility.Collapsed;
        }
    }

    private static Button MakeIconBtn(Style? style, string glyph, Action onClick)
    {
        var btn = new Button { Style = style, Padding = new Thickness(6, 3, 6, 3), Content = new FontIcon { Glyph = glyph, FontSize = 11 } };
        btn.Click += (_, _) => onClick();
        IslandAnimations.AttachTactileFeedback(btn, hoverScale: 1.08f, pressScale: 0.9f);
        return btn;
    }
}
