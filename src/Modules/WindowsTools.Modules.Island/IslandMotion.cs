namespace WindowsTools.Modules.Island;

/// <summary>
/// Motion intensity presets for Island animations.
/// </summary>
public enum IslandAnimationStyle
{
    /// <summary>Disables Island animations regardless of Windows settings.</summary>
    Off = 0,

    /// <summary>Uses smooth Fluent curves without spring overshoot or ambient loops.</summary>
    Gentle = 1,

    /// <summary>Uses full Dynamic Island spring curves, bounces, staggers, and breathing status glow.</summary>
    Dynamic = 2
}

/// <summary>
/// Persisted Island animation intensity preference.
/// </summary>
public sealed class IslandAnimationSettings
{
    /// <summary>Settings schema version.</summary>
    public int SchemaVersion { get; set; } = 1;

    /// <summary>Selected animation preset for Island transitions and ambient effects.</summary>
    public IslandAnimationStyle Style { get; set; } = IslandAnimationStyle.Dynamic;
}

/// <summary>
/// Pure timing and layout math for Island animations, kept free of WinUI so it can be unit tested.
/// </summary>
public static class IslandMotion
{
    /// <summary>Duration of the pill growing into the expanded card.</summary>
    public static readonly TimeSpan ExpandDuration = TimeSpan.FromMilliseconds(260);

    /// <summary>Duration of a spring-driven expansion including its gentle overshoot and settle.</summary>
    public static readonly TimeSpan SpringExpandDuration = TimeSpan.FromMilliseconds(360);

    /// <summary>Duration of the card shrinking back into the pill.</summary>
    public static readonly TimeSpan CollapseDuration = TimeSpan.FromMilliseconds(200);

    /// <summary>Duration of a size change while the Island stays in the same mode.</summary>
    public static readonly TimeSpan ResizeDuration = TimeSpan.FromMilliseconds(180);

    /// <summary>Delay increment between consecutive staggered cards or chips.</summary>
    public static readonly TimeSpan StaggerStep = TimeSpan.FromMilliseconds(36);

    /// <summary>Maximum number of stagger steps so long lists do not delay their tail elements.</summary>
    public const int MaxStaggeredItems = 6;

    /// <summary>Height of one agent row in the expanded list, including spacing, in DIPs.</summary>
    public const double AgentRowHeight = 50;

    /// <summary>Rows shown before the list starts scrolling; the half row hints that more content exists.</summary>
    public const double MaxVisibleAgentRows = 3.5;

    private const double _agentCardChromeHeight = 76;
    private const double _agentDailySummaryHeight = 38;
    private const double _agentDetailCardHeight = 292;
    private const double _indicatorsRowHeight = 42;

    /// <summary>
    /// Fluent "decelerate" curve, cubic-bezier(0.1, 0.9, 0.2, 1): fast start, gentle landing.
    /// </summary>
    /// <param name="t">Normalized time in [0, 1].</param>
    public static double Decelerate(double t) => CubicBezier(0.1, 0.9, 0.2, 1.0, t);

    /// <summary>
    /// Fluent "easy ease" curve, cubic-bezier(0.33, 0, 0.67, 1).
    /// </summary>
    /// <param name="t">Normalized time in [0, 1].</param>
    public static double EasyEase(double t) => CubicBezier(0.33, 0.0, 0.67, 1.0, t);

    /// <summary>
    /// Spring-like overshoot curve, cubic-bezier(0.18, 1.38, 0.32, 1.04): expands briskly with a noticeable soft bounce and settles cleanly.
    /// </summary>
    /// <param name="t">Normalized time in [0, 1].</param>
    public static double SpringOut(double t) => CubicBezier(0.18, 1.38, 0.32, 1.04, t);

    /// <summary>
    /// Gentler spring curve, cubic-bezier(0.22, 1.24, 0.36, 1.02), suited for content-driven resizes.
    /// </summary>
    /// <param name="t">Normalized time in [0, 1].</param>
    public static double SpringReturn(double t) => CubicBezier(0.22, 1.24, 0.36, 1.02, t);

    /// <summary>
    /// Clamps a pixel dimension or corner radius to safe positive bounds during spring overshoot.
    /// </summary>
    /// <param name="value">Computed pixel value.</param>
    /// <param name="min">Minimum allowed pixels.</param>
    /// <param name="max">Maximum allowed pixels.</param>
    public static int ClampPixel(int value, int min, int max) => Math.Clamp(value, min, max);

    /// <summary>
    /// Computes the staggered entrance delay for an item at <paramref name="index"/>, capped at <paramref name="maxSteps"/>.
    /// </summary>
    /// <param name="index">Zero-based item index.</param>
    /// <param name="baseDelay">Optional initial offset before the first item.</param>
    /// <param name="step">Optional per-item delay step.</param>
    /// <param name="maxSteps">Maximum step count before capping.</param>
    public static TimeSpan StaggerDelay(
        int index,
        TimeSpan? baseDelay = null,
        TimeSpan? step = null,
        int maxSteps = MaxStaggeredItems)
    {
        var clampedIndex = Math.Clamp(index, 0, Math.Max(0, maxSteps));
        var perStep = step ?? StaggerStep;
        return (baseDelay ?? TimeSpan.Zero) + TimeSpan.FromTicks(perStep.Ticks * clampedIndex);
    }

    /// <summary>
    /// Chooses the window-resize easing curve for the active animation style.
    /// </summary>
    public static Func<double, double> ResolveEasing(IslandAnimationStyle style, bool growing, bool fullModeTransition)
    {
        if (!growing)
        {
            return EasyEase;
        }

        return style switch
        {
            IslandAnimationStyle.Dynamic => fullModeTransition ? SpringOut : SpringReturn,
            _ => Decelerate
        };
    }

    /// <summary>
    /// Chooses the window-resize duration for the active animation style.
    /// </summary>
    public static TimeSpan ResolveDuration(IslandAnimationStyle style, bool growing, bool fullModeTransition)
    {
        if (style == IslandAnimationStyle.Off)
        {
            return TimeSpan.Zero;
        }

        if (!fullModeTransition)
        {
            return ResizeDuration;
        }

        if (!growing)
        {
            return CollapseDuration;
        }

        return style == IslandAnimationStyle.Dynamic ? SpringExpandDuration : ExpandDuration;
    }

    /// <summary>
    /// Evaluates a CSS-style cubic Bézier easing curve with endpoints (0, 0) and (1, 1).
    /// </summary>
    /// <param name="x1">First control point X.</param>
    /// <param name="y1">First control point Y.</param>
    /// <param name="x2">Second control point X.</param>
    /// <param name="y2">Second control point Y.</param>
    /// <param name="t">Normalized time in [0, 1]; values outside are clamped.</param>
    public static double CubicBezier(double x1, double y1, double x2, double y2, double t)
    {
        if (t <= 0)
        {
            return 0;
        }

        if (t >= 1)
        {
            return 1;
        }

        // Solve x(s) = t for the curve parameter s with bisection: robust for every valid curve and cheap enough per frame.
        double lo = 0, hi = 1, s = t;
        for (var i = 0; i < 24; i++)
        {
            s = (lo + hi) / 2;
            var x = Bezier(x1, x2, s);
            if (Math.Abs(x - t) < 1e-5)
            {
                break;
            }

            if (x < t)
            {
                lo = s;
            }
            else
            {
                hi = s;
            }
        }

        return Bezier(y1, y2, s);
    }

    /// <summary>
    /// Interpolates a whole-pixel value between <paramref name="from"/> and <paramref name="to"/>.
    /// </summary>
    /// <param name="from">Start value.</param>
    /// <param name="to">End value.</param>
    /// <param name="progress">Eased progress; may overshoot [0, 1].</param>
    public static int Lerp(int from, int to, double progress) =>
        (int)Math.Round(from + ((to - from) * progress));

    /// <summary>
    /// Returns normalized progress of an animation, clamped to [0, 1]. A zero duration is complete immediately.
    /// </summary>
    /// <param name="elapsed">Time since the animation started.</param>
    /// <param name="duration">Total duration.</param>
    public static double Progress(TimeSpan elapsed, TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero)
        {
            return 1;
        }

        return Math.Clamp(elapsed / duration, 0, 1);
    }

    /// <summary>
    /// Height of the expanded agents card in DIPs for the given number of sessions.
    /// </summary>
    /// <param name="sessionCount">Number of agent sessions in the list.</param>
    /// <param name="hasIndicators">Whether the row of other (non-agent) activities is shown.</param>
    /// <param name="hasDailySummary">Whether the daily summary footer is shown below the list.</param>
    /// <param name="isDetailOpen">Whether a session detail card is currently open.</param>
    public static double AgentCardHeight(
        int sessionCount,
        bool hasIndicators,
        bool hasDailySummary = false,
        bool isDetailOpen = false)
    {
        var indicatorsHeight = hasIndicators ? _indicatorsRowHeight : 0;
        if (isDetailOpen)
        {
            return _agentDetailCardHeight + indicatorsHeight;
        }

        var rows = Math.Clamp(sessionCount, 1, int.MaxValue);
        var visibleRows = rows <= 3 ? rows : MaxVisibleAgentRows;
        return _agentCardChromeHeight
               + (visibleRows * AgentRowHeight)
               + (hasDailySummary ? _agentDailySummaryHeight : 0)
               + indicatorsHeight;
    }

    private static double Bezier(double p1, double p2, double s)
    {
        var inv = 1 - s;
        return (3 * inv * inv * s * p1) + (3 * inv * s * s * p2) + (s * s * s);
    }
}
