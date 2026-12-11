using System.Globalization;
using System.Text;
using WindowsTools.Core.Activities;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Settings;

namespace WindowsTools.Modules.Island.Timers;

/// <summary>
/// Manages multiple countdown timers, a stopwatch, and Pomodoro focus sessions with sleep- and restart-safe UTC timestamps.
/// </summary>
public sealed class IslandTimerService : IAsyncDisposable
{
    internal const string ActivityId = "timer";
    internal const string ModuleId = "island";
    private const string _settingsSection = "island_timers";

    private readonly IActivityHub _activityHub;
    private readonly ISettingsStore? _settingsStore;
    private readonly ITimerAlertPlayer? _alertPlayer;
    private readonly TimeProvider _timeProvider;
    private readonly ILocalizationService? _localization;
    private readonly Func<IslandTimerService, object>? _expandedContentFactory;
    private readonly Lock _sync = new();
    private readonly Lock _hubSync = new();
    private readonly List<TimerSessionRecord> _sessions = [];

    private IDisposable? _activityRegistration;
    private CancellationTokenSource? _tickCts;
    private Task? _tickTask;
    private bool _started;
    private bool _disposed;
    private string? _lastSignature;

    /// <inheritdoc/>
    public IslandTimerService(
        IActivityHub activityHub,
        ISettingsStore? settingsStore = null,
        ITimerAlertPlayer? alertPlayer = null,
        TimeProvider? timeProvider = null,
        ILocalizationService? localization = null,
        Func<IslandTimerService, object>? expandedContentFactory = null)
    {
        ArgumentNullException.ThrowIfNull(activityHub);

        _activityHub = activityHub;
        _settingsStore = settingsStore;
        _alertPlayer = alertPlayer;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _localization = localization;
        _expandedContentFactory = expandedContentFactory;
    }

    /// <summary>
    /// Raised when sessions start, stop, tick, pause, complete, or are removed.
    /// </summary>
    public event EventHandler? StateChanged;

    /// <summary>
    /// Raised whenever a countdown or focus block finishes.
    /// </summary>
    public event EventHandler<TimerSessionRecord>? SessionCompleted;

    /// <summary>
    /// Gets whether the periodic tick loop is currently active (only while >= 1 session is running).
    /// </summary>
    public bool IsTickLoopActive
    {
        get
        {
            lock (_sync)
            {
                return _tickCts is not null;
            }
        }
    }

    /// <summary>
    /// Gets all current session snapshots ordered with alerts and nearest completions first.
    /// </summary>
    public IReadOnlyList<TimerSnapshot> GetSnapshots()
    {
        var now = _timeProvider.GetUtcNow();
        lock (_sync)
        {
            return OrderSessionsLocked()
                .Select(record =>
                {
                    var snap = TimerSnapshot.FromRecord(record, now);
                    return string.IsNullOrWhiteSpace(record.Label)
                        ? snap with { Label = ResolveLabel(record) }
                        : snap;
                })
                .ToArray();
        }
    }

    /// <summary>
    /// Restores persisted sessions from <see cref="ISettingsStore"/> and resumes active timers.
    /// </summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        TimerStateDocument? loaded = null;
        if (_settingsStore is not null)
        {
            loaded = await _settingsStore
                .LoadAsync(_settingsSection, new TimerStateDocument(), ct)
                .ConfigureAwait(false);
        }

        lock (_sync)
        {
            if (_disposed || _started)
            {
                return;
            }

            _started = true;
            _sessions.Clear();
            if (loaded?.Sessions is { Count: > 0 })
            {
                _sessions.AddRange(loaded.Sessions);
            }
        }

        EvaluateAndPublish(suppressAlerts: true);
    }

    /// <summary>
    /// Halts the tick loop cleanly and detaches all Island activities while keeping persisted deadlines intact.
    /// </summary>
    public async Task StopAsync(CancellationToken ct = default)
    {
        CancellationTokenSource? ctsToCancel;
        Task? tickTaskToWait;
        IDisposable? registrationToDispose;

        lock (_sync)
        {
            _started = false;
            ctsToCancel = _tickCts;
            _tickCts = null;
            tickTaskToWait = _tickTask;
            _tickTask = null;
            registrationToDispose = _activityRegistration;
            _activityRegistration = null;
            _lastSignature = null;
        }

        if (ctsToCancel is not null)
        {
            await ctsToCancel.CancelAsync().ConfigureAwait(false);
            ctsToCancel.Dispose();
        }

        if (tickTaskToWait is not null)
        {
            try
            {
                await tickTaskToWait.WaitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
            }
        }

        lock (_hubSync)
        {
            registrationToDispose?.Dispose();
            _activityHub.Remove(ModuleId, ActivityId);
        }

        await SaveStateAsync(CancellationToken.None).ConfigureAwait(false);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Starts a new countdown timer and immediately persists its target UTC completion time.
    /// </summary>
    public async Task<string> StartCountdownAsync(TimeSpan duration, string? label = null, CancellationToken ct = default)
    {
        if (duration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(duration), "Duration must be positive.");
        }

        var now = _timeProvider.GetUtcNow();
        var record = new TimerSessionRecord
        {
            Id = Guid.NewGuid().ToString("N"),
            Label = string.IsNullOrWhiteSpace(label) ? string.Empty : label.Trim(),
            Mode = ClockMode.Countdown,
            State = ClockSessionState.Running,
            ConfiguredDuration = duration,
            TargetEndUtc = now + duration
        };

        lock (_sync)
        {
            _sessions.Add(record);
        }

        await SaveStateAsync(ct).ConfigureAwait(false);
        EvaluateAndPublish();
        return record.Id;
    }

    /// <summary>
    /// Starts a new stopwatch session or resumes/pauses the existing stopwatch.
    /// </summary>
    public async Task<string> StartOrToggleStopwatchAsync(CancellationToken ct = default)
    {
        var now = _timeProvider.GetUtcNow();
        string id;

        lock (_sync)
        {
            var existing = _sessions.FirstOrDefault(static s => s.Mode == ClockMode.Stopwatch);
            if (existing is null)
            {
                var created = new TimerSessionRecord
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Label = string.Empty,
                    Mode = ClockMode.Stopwatch,
                    State = ClockSessionState.Running,
                    StopwatchStartedUtc = now,
                    StopwatchAccumulated = TimeSpan.Zero
                };
                _sessions.Add(created);
                id = created.Id;
            }
            else
            {
                var idx = _sessions.IndexOf(existing);
                _sessions[idx] = existing.State == ClockSessionState.Running
                    ? PauseRecord(existing, now)
                    : ResumeRecord(existing, now);
                id = existing.Id;
            }
        }

        await SaveStateAsync(ct).ConfigureAwait(false);
        EvaluateAndPublish();
        return id;
    }

    /// <summary>
    /// Starts a Pomodoro-style focus session alternating work and break blocks.
    /// </summary>
    public async Task<string> StartFocusSessionAsync(
        TimeSpan? workDuration = null,
        TimeSpan? breakDuration = null,
        CancellationToken ct = default)
    {
        var work = workDuration ?? TimeSpan.FromMinutes(25);
        var rest = breakDuration ?? TimeSpan.FromMinutes(5);
        if (work <= TimeSpan.Zero || rest <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(workDuration), "Focus durations must be positive.");
        }

        var now = _timeProvider.GetUtcNow();
        var record = new TimerSessionRecord
        {
            Id = Guid.NewGuid().ToString("N"),
            Label = string.Empty,
            Mode = ClockMode.FocusWork,
            State = ClockSessionState.Running,
            ConfiguredDuration = work,
            TargetEndUtc = now + work,
            FocusWorkDuration = work,
            FocusBreakDuration = rest
        };

        lock (_sync)
        {
            _sessions.Add(record);
        }

        await SaveStateAsync(ct).ConfigureAwait(false);
        EvaluateAndPublish();
        return record.Id;
    }

    /// <inheritdoc/>
    public async Task PauseAsync(string id, CancellationToken ct = default)
    {
        var now = _timeProvider.GetUtcNow();
        var changed = false;

        lock (_sync)
        {
            var idx = _sessions.FindIndex(s => string.Equals(s.Id, id, StringComparison.Ordinal));
            if (idx >= 0 && _sessions[idx].State == ClockSessionState.Running)
            {
                _sessions[idx] = PauseRecord(_sessions[idx], now);
                changed = true;
            }
        }

        if (changed)
        {
            await SaveStateAsync(ct).ConfigureAwait(false);
            EvaluateAndPublish();
        }
    }

    /// <inheritdoc/>
    public async Task ResumeAsync(string id, CancellationToken ct = default)
    {
        var now = _timeProvider.GetUtcNow();
        var changed = false;

        lock (_sync)
        {
            var idx = _sessions.FindIndex(s => string.Equals(s.Id, id, StringComparison.Ordinal));
            if (idx >= 0 && _sessions[idx].State == ClockSessionState.Paused)
            {
                _sessions[idx] = ResumeRecord(_sessions[idx], now);
                changed = true;
            }
        }

        if (changed)
        {
            await SaveStateAsync(ct).ConfigureAwait(false);
            EvaluateAndPublish();
        }
    }

    /// <summary>
    /// Extends a countdown or focus timer by <paramref name="extra"/> (or starts from <paramref name="extra"/> if completed).
    /// </summary>
    public async Task ExtendAsync(string id, TimeSpan extra, CancellationToken ct = default)
    {
        if (extra <= TimeSpan.Zero)
        {
            return;
        }

        var now = _timeProvider.GetUtcNow();
        var changed = false;

        lock (_sync)
        {
            var idx = _sessions.FindIndex(s => string.Equals(s.Id, id, StringComparison.Ordinal));
            if (idx < 0 || _sessions[idx].Mode == ClockMode.Stopwatch)
            {
                return;
            }

            var current = _sessions[idx];
            if (current.State == ClockSessionState.Completed)
            {
                _sessions[idx] = current with
                {
                    State = ClockSessionState.Running,
                    ConfiguredDuration = extra,
                    TargetEndUtc = now + extra,
                    PausedRemaining = TimeSpan.Zero
                };
            }
            else if (current.State == ClockSessionState.Paused)
            {
                _sessions[idx] = current with
                {
                    ConfiguredDuration = current.ConfiguredDuration + extra,
                    PausedRemaining = current.PausedRemaining + extra
                };
            }
            else
            {
                var baseEnd = current.TargetEndUtc is { } end && end > now ? end : now;
                _sessions[idx] = current with
                {
                    ConfiguredDuration = current.ConfiguredDuration + extra,
                    TargetEndUtc = baseEnd + extra
                };
            }

            changed = true;
        }

        if (changed)
        {
            await SaveStateAsync(ct).ConfigureAwait(false);
            EvaluateAndPublish();
        }
    }

    /// <summary>
    /// Starts the next work/break block for a focus session.
    /// </summary>
    public async Task AdvanceFocusPhaseAsync(string id, CancellationToken ct = default)
    {
        var now = _timeProvider.GetUtcNow();
        var changed = false;

        lock (_sync)
        {
            var idx = _sessions.FindIndex(s => string.Equals(s.Id, id, StringComparison.Ordinal));
            if (idx < 0)
            {
                return;
            }

            var current = _sessions[idx];
            if (current.Mode is not (ClockMode.FocusWork or ClockMode.FocusBreak))
            {
                return;
            }

            var nextMode = current.Mode == ClockMode.FocusWork ? ClockMode.FocusBreak : ClockMode.FocusWork;
            var nextDuration = nextMode == ClockMode.FocusWork ? current.FocusWorkDuration : current.FocusBreakDuration;

            _sessions[idx] = current with
            {
                Mode = nextMode,
                Label = string.Empty,
                State = ClockSessionState.Running,
                ConfiguredDuration = nextDuration,
                TargetEndUtc = now + nextDuration,
                PausedRemaining = TimeSpan.Zero
            };
            changed = true;
        }

        if (changed)
        {
            await SaveStateAsync(ct).ConfigureAwait(false);
            EvaluateAndPublish();
        }
    }

    /// <inheritdoc/>
    public async Task RemoveAsync(string id, CancellationToken ct = default)
    {
        var changed = false;
        lock (_sync)
        {
            var removed = _sessions.RemoveAll(s => string.Equals(s.Id, id, StringComparison.Ordinal));
            changed = removed > 0;
        }

        if (changed)
        {
            await SaveStateAsync(ct).ConfigureAwait(false);
            EvaluateAndPublish();
        }
    }

    /// <summary>
    /// Hotkey and primary click action: toggles Pause/Resume on the primary timer, advances focus break, or dismisses a finished countdown.
    /// </summary>
    public async Task TogglePrimaryAsync(CancellationToken ct = default)
    {
        TimerSessionRecord? primary;
        lock (_sync)
        {
            primary = OrderSessionsLocked().FirstOrDefault();
        }

        if (primary is null)
        {
            await StartCountdownAsync(TimeSpan.FromMinutes(25), label: null, ct).ConfigureAwait(false);
            return;
        }

        if (primary.State == ClockSessionState.Completed)
        {
            if (primary.Mode is ClockMode.FocusWork or ClockMode.FocusBreak)
            {
                await AdvanceFocusPhaseAsync(primary.Id, ct).ConfigureAwait(false);
            }
            else
            {
                await RemoveAsync(primary.Id, ct).ConfigureAwait(false);
            }

            return;
        }

        if (primary.State == ClockSessionState.Running)
        {
            await PauseAsync(primary.Id, ct).ConfigureAwait(false);
        }
        else
        {
            await ResumeAsync(primary.Id, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Evaluates elapsed deadlines against the current UTC clock (including after sleep), fires completion cues, and updates <see cref="IActivityHub"/>.
    /// </summary>
    /// <param name="suppressAlerts">When <c>true</c>, marks already-elapsed timers completed without triggering sound/toast cues.</param>
    public void EvaluateAndPublish(bool suppressAlerts = false)
    {
        var now = _timeProvider.GetUtcNow();
        List<TimerSessionRecord> newlyCompleted = [];
        TimerSessionRecord? primary = null;
        int totalCount;
        bool anyRunning = false;
        IDisposable? regToDispose = null;
        ActivityDescriptor? descriptor = null;
        bool shouldUpdate = false;
        bool shouldClearHub = false;

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            for (var i = 0; i < _sessions.Count; i++)
            {
                var item = _sessions[i];
                if (item.State == ClockSessionState.Running &&
                    item.Mode != ClockMode.Stopwatch &&
                    item.TargetEndUtc is DateTimeOffset endUtc &&
                    endUtc <= now)
                {
                    var completed = item with
                    {
                        State = ClockSessionState.Completed,
                        TargetEndUtc = null,
                        PausedRemaining = TimeSpan.Zero,
                        CompletedFocusCycles = item.Mode == ClockMode.FocusWork
                            ? item.CompletedFocusCycles + 1
                            : item.CompletedFocusCycles
                    };
                    _sessions[i] = completed;
                    newlyCompleted.Add(completed);
                }
            }

            anyRunning = _sessions.Any(static s => s.State == ClockSessionState.Running);
            totalCount = _sessions.Count;
            primary = OrderSessionsLocked().FirstOrDefault();

            if (_started)
            {
                UpdateTickLoopLocked(anyRunning);
            }

            if (!_started || primary is null)
            {
                regToDispose = _activityRegistration;
                _activityRegistration = null;
                _lastSignature = null;
                shouldClearHub = true;
            }
            else
            {
                var snapshot = TimerSnapshot.FromRecord(primary, now) with
                {
                    Label = ResolveLabel(primary)
                };
                descriptor = BuildActivityDescriptor(snapshot, totalCount);
                var signature = $"{descriptor.Title}|{descriptor.Subtitle}|{descriptor.State}|{descriptor.Priority}|{descriptor.Progress:F3}|{totalCount}";
                if (_activityRegistration is null || !string.Equals(signature, _lastSignature, StringComparison.Ordinal))
                {
                    _lastSignature = signature;
                    shouldUpdate = _activityRegistration is not null;
                }
                else
                {
                    descriptor = null;
                }
            }
        }

        lock (_hubSync)
        {
            if (shouldClearHub)
            {
                regToDispose?.Dispose();
                _activityHub.Remove(ModuleId, ActivityId);
            }
            else if (descriptor is not null)
            {
                if (shouldUpdate)
                {
                    _ = _activityHub.TryUpdate(descriptor);
                }
                else
                {
                    var handle = _activityHub.Publish(descriptor);
                    lock (_sync)
                    {
                        if (_disposed || !_started)
                        {
                            handle.Dispose();
                            _activityHub.Remove(ModuleId, ActivityId);
                        }
                        else
                        {
                            _activityRegistration = handle;
                        }
                    }
                }
            }
        }

        if (!suppressAlerts)
        {
            foreach (var completed in newlyCompleted)
            {
                _alertPlayer?.PlayCompletedCue(completed with { Label = ResolveLabel(completed) });
                SessionCompleted?.Invoke(this, completed);
            }
        }

        if (newlyCompleted.Count > 0)
        {
            _ = SaveStateAsync(CancellationToken.None);
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }
        }

        await StopAsync(CancellationToken.None).ConfigureAwait(false);

        lock (_sync)
        {
            _disposed = true;
        }
    }

    private void UpdateTickLoopLocked(bool needTicks)
    {
        if (needTicks && _tickCts is null)
        {
            _tickCts = new CancellationTokenSource();
            var token = _tickCts.Token;
            _tickTask = Task.Run(() => RunTickLoopAsync(token), CancellationToken.None);
        }
        else if (!needTicks && _tickCts is not null)
        {
            _tickCts.Cancel();
            _tickCts.Dispose();
            _tickCts = null;
            _tickTask = null;
        }
    }

    private async Task RunTickLoopAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1), _timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                EvaluateAndPublish();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private List<TimerSessionRecord> OrderSessionsLocked() =>
        _sessions
            .OrderByDescending(static s => s.State == ClockSessionState.Completed)
            .ThenByDescending(static s => s.State == ClockSessionState.Running)
            .ThenBy(static s => s.TargetEndUtc ?? DateTimeOffset.MaxValue)
            .ToList();

    private ActivityDescriptor BuildActivityDescriptor(TimerSnapshot primary, int totalCount)
    {
        var formattedTime = FormatDuration(
            primary.DisplayDuration,
            roundUp: primary.Mode != ClockMode.Stopwatch);
        var isCompleted = primary.State == ClockSessionState.Completed;
        var isPaused = primary.State == ClockSessionState.Paused;

        var title = isCompleted
            ? string.Concat(GetLocalized("Island_Timer_CompletedPrefix", "Done"), " · ", primary.Label)
            : string.Concat(formattedTime, " · ", primary.Label);

        string subtitle;
        if (isCompleted)
        {
            subtitle = GetLocalized("Island_Timer_CompletedSubtitle", "Click to dismiss or continue");
        }
        else if (totalCount > 1)
        {
            var fmt = CompositeFormat.Parse(GetLocalized("Island_Timer_MoreActiveFormat", "+{0} active"));
            var moreText = string.Format(CultureInfo.CurrentCulture, fmt, totalCount - 1);
            subtitle = isPaused
                ? string.Concat(GetLocalized("Island_Timer_PausedLabel", "Paused"), " · ", moreText)
                : moreText;
        }
        else if (isPaused)
        {
            subtitle = GetLocalized("Island_Timer_PausedLabel", "Paused");
        }
        else
        {
            subtitle = primary.Mode switch
            {
                ClockMode.FocusWork => GetLocalized("Island_Timer_FocusWorkSubtitle", "Focus session"),
                ClockMode.FocusBreak => GetLocalized("Island_Timer_FocusBreakSubtitle", "Break"),
                ClockMode.Stopwatch => GetLocalized("Island_Timer_StopwatchLabel", "Stopwatch"),
                _ => GetLocalized("Island_Timer_DefaultLabel", "Timer")
            };
        }

        var iconGlyph = primary.Mode switch
        {
            ClockMode.FocusWork or ClockMode.FocusBreak => "\uE823",
            _ => "\uE916"
        };

        var priority = isCompleted
            ? ActivityPriority.High
            : isPaused
                ? ActivityPriority.Low
                : ActivityPriority.Normal;

        return new ActivityDescriptor(
            Id: ActivityId,
            ModuleId: ModuleId,
            Title: title,
            Subtitle: subtitle,
            IconGlyph: iconGlyph,
            Priority: priority,
            State: isCompleted ? ActivityState.WaitingForUser : ActivityState.Active,
            Progress: primary.Progress,
            CreateExpandedContent: _expandedContentFactory is null
                ? null
                : () => _expandedContentFactory(this));
    }

    private static TimerSessionRecord PauseRecord(TimerSessionRecord record, DateTimeOffset now)
    {
        if (record.Mode == ClockMode.Stopwatch)
        {
            var elapsed = record.StopwatchAccumulated;
            if (record.StopwatchStartedUtc is DateTimeOffset started && now > started)
            {
                elapsed += now - started;
            }

            return record with
            {
                State = ClockSessionState.Paused,
                StopwatchStartedUtc = null,
                StopwatchAccumulated = elapsed
            };
        }

        var remaining = record.TargetEndUtc is DateTimeOffset end && end > now
            ? end - now
            : TimeSpan.Zero;

        return record with
        {
            State = ClockSessionState.Paused,
            TargetEndUtc = null,
            PausedRemaining = remaining
        };
    }

    private static TimerSessionRecord ResumeRecord(TimerSessionRecord record, DateTimeOffset now)
    {
        if (record.Mode == ClockMode.Stopwatch)
        {
            return record with
            {
                State = ClockSessionState.Running,
                StopwatchStartedUtc = now
            };
        }

        var remaining = record.PausedRemaining > TimeSpan.Zero ? record.PausedRemaining : record.ConfiguredDuration;
        return record with
        {
            State = ClockSessionState.Running,
            TargetEndUtc = now + remaining,
            PausedRemaining = TimeSpan.Zero
        };
    }

    private async Task SaveStateAsync(CancellationToken ct)
    {
        if (_settingsStore is null)
        {
            return;
        }

        TimerStateDocument doc;
        lock (_sync)
        {
            doc = new TimerStateDocument
            {
                Sessions = [.. _sessions]
            };
        }

        await _settingsStore.SaveAsync(_settingsSection, doc, ct).ConfigureAwait(false);
    }

    private string ResolveLabel(TimerSessionRecord record)
    {
        if (!string.IsNullOrWhiteSpace(record.Label))
        {
            return record.Label;
        }

        return record.Mode switch
        {
            ClockMode.Stopwatch => GetLocalized("Island_Timer_StopwatchLabel", "Stopwatch"),
            ClockMode.FocusWork => GetLocalized("Island_Timer_FocusWorkLabel", "Focus"),
            ClockMode.FocusBreak => GetLocalized("Island_Timer_FocusBreakLabel", "Break"),
            _ => GetLocalized("Island_Timer_DefaultLabel", "Timer")
        };
    }

    private string GetLocalized(string key, string fallback)
    {
        if (_localization is not null)
        {
            var value = _localization.GetString(ModuleId, key);
            if (!string.IsNullOrEmpty(value) && !string.Equals(value, key, StringComparison.Ordinal))
            {
                return value;
            }
        }

        return IslandStrings.Get(key, fallback);
    }

    /// <summary>
    /// Formats a <see cref="TimeSpan"/> concisely as <c>MM:SS</c> or <c>H:MM:SS</c>.
    /// </summary>
    public static string FormatDuration(TimeSpan duration, bool roundUp = true)
    {
        if (duration < TimeSpan.Zero)
        {
            duration = TimeSpan.Zero;
        }

        var totalSeconds = roundUp
            ? (long)Math.Ceiling(duration.TotalSeconds)
            : (long)Math.Floor(duration.TotalSeconds);
        var ts = TimeSpan.FromSeconds(totalSeconds);
        return ts.TotalHours >= 1
            ? string.Format(
                CultureInfo.InvariantCulture,
                "{0}:{1:D2}:{2:D2}",
                (int)ts.TotalHours,
                ts.Minutes,
                ts.Seconds)
            : string.Format(
                CultureInfo.InvariantCulture,
                "{0:D2}:{1:D2}",
                (int)ts.TotalMinutes,
                ts.Seconds);
    }
}
