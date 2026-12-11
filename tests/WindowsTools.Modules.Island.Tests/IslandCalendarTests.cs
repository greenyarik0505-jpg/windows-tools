using WindowsTools.Core.Activities;
using WindowsTools.Modules.Island.Calendar;
using Xunit;

namespace WindowsTools.Modules.Island.Tests;

/// <summary>Unit tests for Island calendar month grid, .ics parsing, lead-time reminders, and clean shutdown.</summary>
public sealed class IslandCalendarTests
{
    /// <summary>Verifies 6x7 Monday-first month grid marks today and event dates accurately.</summary>
    [Fact]
    public void BuildsMondayFirstMonthGridWithTodayAndEventMarkers()
    {
        // December 2026 starts on Tuesday (offset 1 from Monday).
        var today = new DateOnly(2026, 12, 9);
        var eventDate = new DateOnly(2026, 12, 15);
        var grid = CalendarCalculator.BuildMonthGrid(2026, 12, today, new HashSet<DateOnly> { eventDate });

        Assert.Equal(42, grid.Length);
        Assert.Equal(new DateOnly(2026, 11, 30), grid[0].Date);
        Assert.False(grid[0].IsCurrentMonth);
        Assert.True(grid.Single(c => c.Date == today).IsToday);
        Assert.True(grid.Single(c => c.Date == eventDate).HasEvents);
    }

    /// <summary>Verifies .ics parsing handles UTC, folded lines, and escaped summaries cleanly.</summary>
    [Fact]
    public void ParsesFoldedIcsEventsWithinRange()
    {
        const string ics =
            "BEGIN:VCALENDAR\r\n" +
            "BEGIN:VEVENT\r\n" +
            "UID:evt-1\r\n" +
            "DTSTART:20261209T100000Z\r\n" +
            "DTEND:20261209T110000Z\r\n" +
            "SUMMARY:Design\\, Sprint\r\n" +
            " Review\r\n" +
            "LOCATION:Room 1\r\n" +
            "END:VEVENT\r\n" +
            "END:VCALENDAR\r\n";

        var from = new DateTimeOffset(2026, 12, 9, 0, 0, 0, TimeSpan.Zero);
        var events = CalendarCalculator.ParseIcs(ics, from, from.AddDays(2));

        var ev = Assert.Single(events);
        Assert.Equal("Design, SprintReview", ev.Title);
        Assert.Equal("Room 1", ev.Location);
        Assert.False(ev.IsAllDay);
    }

    /// <summary>Verifies collapsed Island surfaces meetings only inside the N-minute lead window and stops cleanly.</summary>
    [Fact]
    public async Task SurfacesUpcomingMeetingWithinLeadWindowAndStopsWithoutLeaksAsync()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 9, 9, 30, 0, TimeSpan.Zero));
        var hub = new ActivityHub();
        var source = new StubCalendarSource(
        [
            new CalendarEventItem("1", "Standup", new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 9, 10, 30, 0, TimeSpan.Zero), false),
            new CalendarEventItem("2", "Holiday", new DateTimeOffset(2026, 12, 9, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 10, 0, 0, 0, TimeSpan.Zero), true)
        ]);

        await using var service = new CalendarService(hub, source, timeProvider: clock, settings: new CalendarSettings { LeadMinutes = 15 });
        await service.StartAsync();

        // 30 minutes prior -> outside 15m lead window, nothing in collapsed Island unless pinned.
        Assert.Null(service.ActiveEvent);
        Assert.Null(hub.PrimaryActivity);

        service.SetPinned(true);
        Assert.NotNull(hub.PrimaryActivity);
        service.SetPinned(false);
        Assert.Null(hub.PrimaryActivity);

        // Advance to 9:48 -> 12 minutes prior -> Standup surfaces in collapsed Island!
        clock.SetUtcNow(new DateTimeOffset(2026, 12, 9, 9, 48, 0, TimeSpan.Zero));
        service.EvaluateAndPublish();
        Assert.Equal("Standup", hub.PrimaryActivity?.Title);
        Assert.Contains("12", hub.PrimaryActivity?.Subtitle, StringComparison.Ordinal);

        await service.StopAsync();
        Assert.Null(hub.PrimaryActivity);
        Assert.Empty(service.UpcomingEvents);
    }

    private sealed class StubCalendarSource(IReadOnlyList<CalendarEventItem> events) : ICalendarEventSource
    {
        public Task<IReadOnlyList<CalendarEventItem>> GetEventsAsync(DateTimeOffset rangeStart, DateTimeOffset rangeEnd, string? icsPath, CancellationToken ct) =>
            Task.FromResult(events);
    }

    private sealed class FakeClock(DateTimeOffset utcNow) : TimeProvider
    {
        private readonly object _sync = new();
        private DateTimeOffset _utcNow = utcNow;
        public override DateTimeOffset GetUtcNow() { lock (_sync) { return _utcNow; } }
        public void SetUtcNow(DateTimeOffset next) { lock (_sync) { _utcNow = next; } }
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => new NoopTimer();
        private sealed class NoopTimer : ITimer
        {
            public bool Change(TimeSpan d, TimeSpan p) => true;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
