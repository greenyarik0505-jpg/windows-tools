using System.Globalization;
using System.Runtime.InteropServices;
using Windows.ApplicationModel.Appointments;
using WindowsTools.Core.Activities;

namespace WindowsTools.Modules.Island.Calendar;

/// <summary>Provides upcoming calendar events from Windows or local .ics files.</summary>
public interface ICalendarEventSource
{
    /// <summary>Loads non-canceled appointments overlapping [<paramref name="rangeStart"/>, <paramref name="rangeEnd"/>].</summary>
    Task<IReadOnlyList<CalendarEventItem>> GetEventsAsync(DateTimeOffset rangeStart, DateTimeOffset rangeEnd, string? icsPath, CancellationToken ct);
}

/// <summary>Reads Windows Appointments store (when accessible) and optional local .ics calendar files.</summary>
internal sealed class WindowsCalendarSource : ICalendarEventSource
{
    public async Task<IReadOnlyList<CalendarEventItem>> GetEventsAsync(DateTimeOffset rangeStart, DateTimeOffset rangeEnd, string? icsPath, CancellationToken ct)
    {
        var list = new List<CalendarEventItem>();
        await TryAppendWindowsAppointmentsAsync(list, rangeStart, rangeEnd, ct).ConfigureAwait(false);
        await TryAppendIcsEventsAsync(list, rangeStart, rangeEnd, icsPath, ct).ConfigureAwait(false);
        return [.. list.OrderBy(e => e.StartTime)];
    }

    private static async Task TryAppendWindowsAppointmentsAsync(List<CalendarEventItem> target, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        try
        {
            var store = await AppointmentManager.RequestStoreAsync(AppointmentStoreAccessType.AllCalendarsReadOnly).AsTask(ct).ConfigureAwait(false);
            if (store is null)
            {
                return;
            }

            var length = to > from ? to - from : TimeSpan.FromDays(14);
            var options = new FindAppointmentsOptions { MaxCount = 50 };
            options.FetchProperties.Add(AppointmentProperties.Subject);
            options.FetchProperties.Add(AppointmentProperties.StartTime);
            options.FetchProperties.Add(AppointmentProperties.Duration);
            options.FetchProperties.Add(AppointmentProperties.AllDay);
            options.FetchProperties.Add(AppointmentProperties.Location);
            options.FetchProperties.Add(AppointmentProperties.IsCanceledMeeting);

            var appts = await store.FindAppointmentsAsync(from, length, options).AsTask(ct).ConfigureAwait(false);
            foreach (var a in appts)
            {
                if (a.IsCanceledMeeting || string.IsNullOrWhiteSpace(a.Subject))
                {
                    continue;
                }

                target.Add(new CalendarEventItem(
                    a.LocalId ?? Guid.NewGuid().ToString("N"),
                    a.Subject,
                    a.StartTime,
                    a.StartTime + a.Duration,
                    a.AllDay,
                    string.IsNullOrWhiteSpace(a.Location) ? null : a.Location));
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or COMException or InvalidOperationException)
        {
            // Unpackaged desktop builds without Appointments capability degrade cleanly to month grid.
        }
    }

    private static async Task TryAppendIcsEventsAsync(List<CalendarEventItem> target, DateTimeOffset from, DateTimeOffset to, string? icsPath, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(icsPath) || !File.Exists(icsPath))
        {
            return;
        }

        try
        {
            var content = await File.ReadAllTextAsync(icsPath, ct).ConfigureAwait(false);
            target.AddRange(CalendarCalculator.ParseIcs(content, from, to));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Skip unreadable local .ics file cleanly.
        }
    }
}

/// <summary>Refreshes calendar events periodically, surfaces upcoming alerts at N minutes prior, and supports pinning the month grid in Island.</summary>
public sealed class CalendarService : IAsyncDisposable
{
    internal const string ActivityId = "calendar";
    internal const string ModuleId = "island";
    private static readonly TimeSpan _pollInterval = TimeSpan.FromMinutes(1);

    private readonly IActivityHub _activityHub;
    private readonly ICalendarEventSource _source;
    private readonly Func<CalendarService, object>? _expandedContentFactory;
    private readonly TimeProvider _timeProvider;
    private readonly object _sync = new();
    private readonly Lock _hubSync = new();

    private ITimer? _refreshTimer;
    private IDisposable? _registration;
    private readonly CalendarSettings _settings = new();
    private IReadOnlyList<CalendarEventItem> _events = [];
    private CalendarEventItem? _activeEvent;
    private bool _pinned;
    private bool _running;
    private bool _disposed;

    /// <inheritdoc/>
    public CalendarService(
        IActivityHub activityHub,
        ICalendarEventSource source,
        Func<CalendarService, object>? expandedContentFactory = null,
        TimeProvider? timeProvider = null,
        CalendarSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(activityHub);
        ArgumentNullException.ThrowIfNull(source);
        _activityHub = activityHub;
        _source = source;
        _expandedContentFactory = expandedContentFactory;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _settings = settings ?? new CalendarSettings();
    }

    /// <summary>Occurs when loaded events, pin state, or upcoming active event changes.</summary>
    public event EventHandler? StateChanged;

    /// <summary>Gets whether the user pinned the calendar card open in Island.</summary>
    public bool IsPinned { get { lock (_sync) { return _pinned; } } }

    /// <summary>Gets loaded upcoming calendar events.</summary>
    public IReadOnlyList<CalendarEventItem> UpcomingEvents { get { lock (_sync) { return _events; } } }

    /// <summary>Gets the event currently inside the lead reminder window, if any.</summary>
    public CalendarEventItem? ActiveEvent { get { lock (_sync) { return _activeEvent; } } }

    /// <summary>Starts calendar event refresh and reminder checks.</summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        lock (_sync)
        {
            if (_disposed || _running) { return; }
            _running = true;
            _refreshTimer = _timeProvider.CreateTimer(static s => _ = ((CalendarService)s!).RefreshAsync(CancellationToken.None), this, _pollInterval, _pollInterval);
        }

        await RefreshAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Stops refresh timer and removes calendar activity from Island.</summary>
    public Task StopAsync(CancellationToken ct = default)
    {
        lock (_sync)
        {
            _running = false;
            _pinned = false;
            _activeEvent = null;
            _events = [];
            _refreshTimer?.Dispose();
            _refreshTimer = null;
        }

        ClearHubActivity();
        StateChanged?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }

    /// <summary>Pins or unpins the calendar month view in Island.</summary>
    public void SetPinned(bool pinned)
    {
        lock (_sync)
        {
            if (_disposed || !_running) { return; }
            _pinned = pinned;
        }

        EvaluateAndPublish();
    }

    /// <summary>Toggles whether the calendar card is pinned open in Island.</summary>
    public void TogglePinned()
    {
        bool next;
        lock (_sync) { next = !_pinned; }
        SetPinned(next);
    }

    /// <summary>Refreshes localized Island labels without reloading events.</summary>
    public void RefreshLocalization() => EvaluateAndPublish();

    /// <summary>Reloads calendar events from configured sources and updates Island.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        string? icsPath;
        lock (_sync)
        {
            if (_disposed || !_running) { return; }
            icsPath = _settings.IcsFilePath;
        }

        var now = _timeProvider.GetUtcNow();
        var loaded = await _source.GetEventsAsync(now.AddHours(-1), now.AddDays(31), icsPath, ct).ConfigureAwait(false);
        lock (_sync)
        {
            if (_disposed || !_running) { return; }
            _events = loaded;
        }

        EvaluateAndPublish();
    }

    /// <summary>Re-evaluates the upcoming reminder window at the current clock time and updates Island.</summary>
    public void EvaluateAndPublish()
    {
        var now = _timeProvider.GetUtcNow();
        bool active;
        bool pinned;
        CalendarEventItem? upcoming;

        lock (_sync)
        {
            active = !_disposed && _running;
            pinned = _pinned;
            var lead = TimeSpan.FromMinutes(Math.Clamp(_settings.LeadMinutes, 1, 120));
            upcoming = active ? CalendarCalculator.SelectActiveEvent(_events, now, lead) : null;
            _activeEvent = upcoming;
        }

        var cleared = false;
        lock (_hubSync)
        {
            lock (_sync)
            {
                if (!active || _disposed || (!pinned && upcoming is null))
                {
                    ClearHubActivityLocked();
                    cleared = true;
                }
            }

            if (!cleared)
            {
                var descriptor = BuildDescriptor(upcoming, now);
                if (_registration is null || !_activityHub.TryUpdate(descriptor))
                {
                    _registration?.Dispose();
                    _registration = _activityHub.Publish(descriptor);
                }
            }
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        lock (_sync) { _disposed = true; }
    }

    private void ClearHubActivity()
    {
        lock (_hubSync) { ClearHubActivityLocked(); }
    }

    private void ClearHubActivityLocked()
    {
        _registration?.Dispose();
        _registration = null;
        _activityHub.Remove(ModuleId, ActivityId);
    }

    private ActivityDescriptor BuildDescriptor(CalendarEventItem? upcoming, DateTimeOffset now)
    {
        string title;
        string? subtitle;
        var priority = ActivityPriority.Low;

        if (upcoming is not null)
        {
            title = upcoming.Title;
            var diff = upcoming.StartTime - now;
            if (diff <= TimeSpan.Zero)
            {
                subtitle = IslandStrings.Get("Island_Calendar_InProgress", "Now");
            }
            else
            {
                var mins = Math.Max(1, (int)Math.Ceiling(diff.TotalMinutes));
                subtitle = IslandStrings
                    .Get("Island_Calendar_StartsIn", "In {0}m")
                    .Replace("{0}", mins.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            }

            priority = ActivityPriority.Normal;
        }
        else
        {
            var localNow = now.ToLocalTime();
            title = localNow.ToString("ddd, d MMM", CultureInfo.CurrentCulture);
            subtitle = IslandStrings.Get("Island_Calendar_Title", "Calendar");
        }

        return new ActivityDescriptor(
            ActivityId,
            ModuleId,
            title,
            subtitle,
            "\uE787",
            priority,
            upcoming is not null ? ActivityState.Active : ActivityState.Completed,
            Progress: null,
            CreateExpandedContent: _expandedContentFactory is null ? null : () => _expandedContentFactory(this),
            OnPrimaryAction: () => SetPinned(false));
    }
}
