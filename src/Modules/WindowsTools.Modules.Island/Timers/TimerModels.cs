using WindowsTools.Core.Settings;

namespace WindowsTools.Modules.Island.Timers;

/// <summary>
/// Kind of Island clock session.
/// </summary>
public enum ClockMode
{
    /// <inheritdoc/>
    Countdown = 0,
    /// <inheritdoc/>
    Stopwatch = 1,
    /// <inheritdoc/>
    FocusWork = 2,
    /// <inheritdoc/>
    FocusBreak = 3
}

/// <summary>
/// Execution state of an Island clock session.
/// </summary>
public enum ClockSessionState
{
    /// <inheritdoc/>
    Running = 0,
    /// <inheritdoc/>
    Paused = 1,
    /// <inheritdoc/>
    Completed = 2
}

/// <summary>
/// Serializable persistence model storing absolute UTC timestamps so timers survive sleep and app restarts.
/// </summary>
public sealed record TimerSessionRecord
{
    /// <inheritdoc/>
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    /// <inheritdoc/>
    public string Label { get; init; } = string.Empty;
    /// <inheritdoc/>
    public ClockMode Mode { get; init; }
    /// <inheritdoc/>
    public ClockSessionState State { get; init; }
    /// <inheritdoc/>
    public TimeSpan ConfiguredDuration { get; init; }
    /// <inheritdoc/>
    public DateTimeOffset? TargetEndUtc { get; init; }
    /// <inheritdoc/>
    public TimeSpan PausedRemaining { get; init; }
    /// <inheritdoc/>
    public DateTimeOffset? StopwatchStartedUtc { get; init; }
    /// <inheritdoc/>
    public TimeSpan StopwatchAccumulated { get; init; }
    /// <inheritdoc/>
    public TimeSpan FocusWorkDuration { get; init; } = TimeSpan.FromMinutes(25);
    /// <inheritdoc/>
    public TimeSpan FocusBreakDuration { get; init; } = TimeSpan.FromMinutes(5);
    /// <inheritdoc/>
    public int CompletedFocusCycles { get; init; }
}

/// <summary>
/// Persisted collection of active and paused Island clock sessions.
/// </summary>
public sealed class TimerStateDocument : IVersionedSettings
{
    /// <inheritdoc />
    public int SchemaVersion { get; set; } = 1;

    /// <summary>
    /// Stored clock sessions restored across restarts.
    /// </summary>
    public List<TimerSessionRecord> Sessions { get; set; } = [];
}

/// <summary>
/// Live computed snapshot of an Island clock session at a specific UTC instant.
/// </summary>
public sealed record TimerSnapshot(
    string Id,
    string Label,
    ClockMode Mode,
    ClockSessionState State,
    TimeSpan DisplayDuration,
    TimeSpan ConfiguredDuration,
    double? Progress,
    int CompletedFocusCycles)
{
    /// <summary>
    /// Computes the live <see cref="TimerSnapshot"/> for <paramref name="record"/> at <paramref name="utcNow"/>.
    /// </summary>
    public static TimerSnapshot FromRecord(TimerSessionRecord record, DateTimeOffset utcNow)
    {
        if (record.Mode == ClockMode.Stopwatch)
        {
            var elapsed = record.StopwatchAccumulated;
            if (record.State == ClockSessionState.Running && record.StopwatchStartedUtc is DateTimeOffset started)
            {
                var delta = utcNow - started;
                if (delta > TimeSpan.Zero)
                {
                    elapsed += delta;
                }
            }

            return new TimerSnapshot(
                record.Id,
                record.Label,
                record.Mode,
                record.State,
                elapsed,
                TimeSpan.Zero,
                Progress: null,
                record.CompletedFocusCycles);
        }

        TimeSpan remaining;
        if (record.State == ClockSessionState.Completed)
        {
            remaining = TimeSpan.Zero;
        }
        else if (record.State == ClockSessionState.Paused)
        {
            remaining = record.PausedRemaining < TimeSpan.Zero ? TimeSpan.Zero : record.PausedRemaining;
        }
        else if (record.TargetEndUtc is DateTimeOffset endUtc)
        {
            remaining = endUtc - utcNow;
            if (remaining < TimeSpan.Zero)
            {
                remaining = TimeSpan.Zero;
            }
        }
        else
        {
            remaining = record.ConfiguredDuration;
        }

        double? progress = null;
        if (record.ConfiguredDuration > TimeSpan.Zero)
        {
            var elapsedRatio = 1.0 - (remaining.TotalSeconds / record.ConfiguredDuration.TotalSeconds);
            progress = Math.Clamp(elapsedRatio, 0.0, 1.0);
        }

        return new TimerSnapshot(
            record.Id,
            record.Label,
            record.Mode,
            record.State,
            remaining,
            record.ConfiguredDuration,
            progress,
            record.CompletedFocusCycles);
    }
}

/// <summary>
/// Plays a completion cue when a countdown or focus block finishes.
/// </summary>
public interface ITimerAlertPlayer : IDisposable
{
    /// <summary>
    /// Triggers the completion alert for <paramref name="completedSession"/>.
    /// </summary>
    void PlayCompletedCue(TimerSessionRecord completedSession);
}
