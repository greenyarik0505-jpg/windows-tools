using System.Globalization;

namespace WindowsTools.Modules.Agents;

/// <summary>
/// How close a plan limit window is to running out.
/// </summary>
public enum PlanLimitLevel
{
    /// <summary>Below <see cref="PlanLimitWindow.NearPercent"/>.</summary>
    Normal,

    /// <summary>At or above <see cref="PlanLimitWindow.NearPercent"/>.</summary>
    Near,

    /// <summary>At or above <see cref="PlanLimitWindow.CriticalPercent"/>.</summary>
    Critical,
}

/// <summary>
/// One usage window of a subscription plan (for example the 5-hour or the weekly Codex limit) as the agent last
/// reported it. The agent reports it only with a model response, so between responses it can be out of date.
/// </summary>
/// <param name="Id">Stable window key within the agent, for example <c>primary</c>.</param>
/// <param name="UsedPercent">Share of the allowance used when observed, 0–100 (can exceed 100).</param>
/// <param name="WindowMinutes">Length of the rolling window, if reported.</param>
/// <param name="ResetsAt">When the window resets, if reported.</param>
/// <param name="ObservedAt">When the agent reported the value.</param>
public sealed record PlanLimitWindow(string Id, double UsedPercent, int? WindowMinutes, DateTimeOffset? ResetsAt, DateTimeOffset ObservedAt)
{
    /// <summary>Usage share at which a window counts as near its limit.</summary>
    public const double NearPercent = 80;

    /// <summary>Usage share at which a window counts as nearly exhausted.</summary>
    public const double CriticalPercent = 95;

    // Usage from other devices or sessions is invisible here, so an older reading is only an estimate.
    private static readonly TimeSpan _freshFor = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Returns the best known usage at <paramref name="now"/>. After the reset time the window has started over, so
    /// usage is 0 but only estimated; a reading older than 15 minutes is also an estimate.
    /// </summary>
    public (double UsedPercent, bool IsEstimate) UsageAt(DateTimeOffset now)
    {
        if (ResetsAt is { } reset && reset <= now)
        {
            return (0, true);
        }

        return (Math.Max(0, UsedPercent), now - ObservedAt > _freshFor);
    }

    /// <summary>Gets the level for a usage share.</summary>
    public static PlanLimitLevel LevelOf(double usedPercent) => usedPercent switch
    {
        >= CriticalPercent => PlanLimitLevel.Critical,
        >= NearPercent => PlanLimitLevel.Near,
        _ => PlanLimitLevel.Normal,
    };

    /// <summary>
    /// Formats the reset time in the user's time zone: only the time when it is on the same local day as
    /// <paramref name="now"/>, otherwise the weekday too.
    /// </summary>
    public static string FormatReset(DateTimeOffset reset, DateTimeOffset now, TimeZoneInfo zone, CultureInfo culture)
    {
        var localReset = TimeZoneInfo.ConvertTime(reset, zone);
        var localNow = TimeZoneInfo.ConvertTime(now, zone);
        var time = localReset.ToString("t", culture);
        return localReset.Date == localNow.Date ? time : localReset.ToString("ddd", culture) + " " + time;
    }
}

/// <summary>
/// Plan limit windows of one agent. Limits are per account, so they are shared by all sessions of the agent.
/// </summary>
/// <param name="Agent">Agent the limits belong to.</param>
/// <param name="Windows">Windows, shortest first.</param>
public sealed record PlanLimits(AgentKind Agent, IReadOnlyList<PlanLimitWindow> Windows);

/// <summary>
/// Raised when a plan limit window moves up to <see cref="PlanLimitLevel.Near"/> or <see cref="PlanLimitLevel.Critical"/>.
/// </summary>
/// <param name="Agent">Agent of the window.</param>
/// <param name="Window">Window that crossed the threshold.</param>
/// <param name="Level">The new level.</param>
public sealed record PlanLimitThresholdCrossed(AgentKind Agent, PlanLimitWindow Window, PlanLimitLevel Level);

/// <summary>
/// Implemented by providers that can read plan limits from local agent data, without network calls or credentials.
/// </summary>
public interface IPlanLimitSource
{
    /// <summary>Gets the latest limits read during the last poll, or <c>null</c> when none were seen yet.</summary>
    PlanLimits? PlanLimits { get; }
}
