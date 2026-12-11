using WindowsTools.Core.Settings;

namespace WindowsTools.Modules.Island.Gestures;

/// <summary>Persisted settings controlling which pointer/touchpad gestures are active over Island.</summary>
public sealed class IslandGestureSettings : IVersionedSettings
{
    /// <inheritdoc />
    public int SchemaVersion { get; set; } = 1;

    /// <summary>Whether vertical wheel scrolling over Island expands or collapses it.</summary>
    public bool ScrollToToggleEnabled { get; set; } = true;

    /// <summary>Whether horizontal swiping or horizontal wheel scrolling over Island skips media tracks.</summary>
    public bool SwipeTracksEnabled { get; set; } = true;
}

/// <summary>Recognized gesture intent originating inside the Island bounds.</summary>
public enum IslandGestureAction
{
    /// <summary>No actionable gesture detected.</summary>
    None = 0,

    /// <summary>Scroll down to expand the Island card.</summary>
    Expand = 1,

    /// <summary>Scroll up to collapse the Island pill.</summary>
    Collapse = 2,

    /// <summary>Horizontal gesture to jump to the next media track.</summary>
    NextTrack = 3,

    /// <summary>Horizontal gesture to jump to the previous media track.</summary>
    PreviousTrack = 4
}

/// <summary>
/// Evaluates vertical wheel and horizontal swipe/wheel gestures with toggle support and cooldown debouncing.
/// </summary>
public sealed class IslandGestureEvaluator
{
    private static readonly TimeSpan _defaultCooldown = TimeSpan.FromMilliseconds(350);

    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _cooldown;
    private readonly Lock _sync = new();

    private IslandGestureSettings _settings;
    private DateTimeOffset _lastTrackGestureUtc = DateTimeOffset.MinValue;

    /// <inheritdoc/>
    public IslandGestureEvaluator(
        IslandGestureSettings? settings = null,
        TimeProvider? timeProvider = null,
        TimeSpan? cooldown = null)
    {
        _settings = settings ?? new IslandGestureSettings();
        _timeProvider = timeProvider ?? TimeProvider.System;
        _cooldown = cooldown ?? _defaultCooldown;
    }

    /// <summary>Gets or updates the active gesture settings snapshot.</summary>
    public IslandGestureSettings Settings
    {
        get { lock (_sync) { return _settings; } }
        set { ArgumentNullException.ThrowIfNull(value); lock (_sync) { _settings = value; } }
    }

    /// <summary>Evaluates a vertical or horizontal mouse/touchpad wheel notch strictly inside Island bounds.</summary>
    public IslandGestureAction EvaluateWheel(int delta, bool isHorizontal)
    {
        if (delta == 0)
        {
            return IslandGestureAction.None;
        }

        lock (_sync)
        {
            if (isHorizontal)
            {
                if (!_settings.SwipeTracksEnabled)
                {
                    return IslandGestureAction.None;
                }

                return TryConsumeTrackCooldownLocked()
                    ? (delta > 0 ? IslandGestureAction.NextTrack : IslandGestureAction.PreviousTrack)
                    : IslandGestureAction.None;
            }

            if (!_settings.ScrollToToggleEnabled)
            {
                return IslandGestureAction.None;
            }

            // Rolling wheel down (-delta) opens the pill downward; rolling up (+delta) collapses it.
            return delta < 0 ? IslandGestureAction.Expand : IslandGestureAction.Collapse;
        }
    }

    /// <summary>Evaluates a cumulative horizontal manipulation delta (e.g. precision touchpad or touch pan).</summary>
    public IslandGestureAction EvaluateHorizontalSwipe(double cumulativeX, double cumulativeY)
    {
        const double SwipeThresholdPx = 36.0;
        if (Math.Abs(cumulativeX) < SwipeThresholdPx || Math.Abs(cumulativeX) <= Math.Abs(cumulativeY) * 1.4)
        {
            return IslandGestureAction.None;
        }

        lock (_sync)
        {
            if (!_settings.SwipeTracksEnabled || !TryConsumeTrackCooldownLocked())
            {
                return IslandGestureAction.None;
            }

            return cumulativeX < 0 ? IslandGestureAction.NextTrack : IslandGestureAction.PreviousTrack;
        }
    }

    private bool TryConsumeTrackCooldownLocked()
    {
        var now = _timeProvider.GetUtcNow();
        if (now - _lastTrackGestureUtc < _cooldown)
        {
            return false;
        }

        _lastTrackGestureUtc = now;
        return true;
    }
}
