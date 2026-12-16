using System.Globalization;

namespace WindowsTools.Modules.Agents;

/// <summary>One session row of the tray flyout section.</summary>
/// <param name="Key">Session key, see <see cref="AgentHub.SessionKey"/>.</param>
/// <param name="Title">Session name.</param>
/// <param name="Agent">Agent display name.</param>
/// <param name="State">Session state; picks the dot color.</param>
/// <param name="Status">Short status: state and the tool in progress.</param>
/// <param name="Cost">Estimated cost, or <c>null</c> when unknown.</param>
internal sealed record AgentFlyoutRow(string Key, string Title, string Agent, AgentSessionState State, string Status, string? Cost);

/// <summary>One plan limit bar of the tray flyout section.</summary>
/// <param name="Label">Agent and window name.</param>
/// <param name="Fraction">Used share, 0–1.</param>
/// <param name="Value">Used share and reset time.</param>
/// <param name="Level">How close the window is to running out; picks the bar color.</param>
internal sealed record AgentFlyoutLimit(string Label, double Fraction, string Value, PlanLimitLevel Level);

/// <summary>
/// What the tray flyout shows for the Agents module, built from the hub's live snapshot only (no extra file reads).
/// </summary>
internal sealed record AgentsFlyoutSummary(IReadOnlyList<AgentFlyoutRow> Rows, IReadOnlyList<AgentFlyoutLimit> Limits, string? Today)
{
    /// <summary>Gets a value indicating whether the section is worth showing.</summary>
    public bool HasContent => Rows.Count > 0 || Limits.Count > 0;

    /// <summary>Builds the summary: sessions that need the user first, then working ones, newest first within a state.</summary>
    public static AgentsFlyoutSummary Build(IReadOnlyList<AgentSession> sessions, IReadOnlyList<PlanLimits> limits, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(limits);
        var culture = CultureInfo.CurrentCulture;

        var rows = sessions
            .OrderBy(s => s.State switch
            {
                AgentSessionState.WaitingForUser => 0,
                AgentSessionState.Working => 1,
                _ => 2,
            })
            .ThenByDescending(s => s.UpdatedAt)
            .Select(s => new AgentFlyoutRow(
                AgentHub.SessionKey(s),
                s.Title,
                AgentHub.AgentDisplayName(s.Agent),
                s.State,
                string.IsNullOrEmpty(s.CurrentAction) ? AgentStrings.State(s.State) : AgentStrings.State(s.State) + " · " + s.CurrentAction,
                s.EstimatedCostUsd is { } cost ? AgentStrings.Format("Flyout_Cost", "≈ ${0}", AgentHub.FormatUsd(cost, culture)) : null))
            .ToList();

        var bars = new List<AgentFlyoutLimit>();
        foreach (var plan in limits)
        {
            foreach (var window in plan.Windows)
            {
                var (used, estimate) = window.UsageAt(now);
                var percent = AgentStrings.Percent(used, estimate);
                var value = window.ResetsAt is { } reset && reset > now
                    ? AgentStrings.Format("Flyout_LimitValue", "{0} · resets {1}", percent, PlanLimitWindow.FormatReset(reset, now, zone, culture))
                    : percent;
                bars.Add(new AgentFlyoutLimit(
                    AgentHub.AgentDisplayName(plan.Agent) + " · " + AgentHub.WindowName(window.WindowMinutes),
                    Math.Clamp(used / 100, 0, 1),
                    value,
                    PlanLimitWindow.LevelOf(used)));
            }
        }

        return new AgentsFlyoutSummary(rows, bars, TodayLine(sessions, now, zone, culture));
    }

    // Only the live sessions are known here, so this is "started today and still open", not a full day's history.
    private static string? TodayLine(IReadOnlyList<AgentSession> sessions, DateTimeOffset now, TimeZoneInfo zone, CultureInfo culture)
    {
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        var started = sessions.Where(s => TimeZoneInfo.ConvertTime(s.StartedAt, zone).Date == today).ToList();
        if (started.Count == 0)
        {
            return null;
        }

        var count = started.Count.ToString(culture);
        var costs = started.Select(s => s.EstimatedCostUsd).OfType<decimal>().ToList();
        return costs.Count > 0
            ? AgentStrings.Format("Flyout_Today", "Today: {0} sessions · ≈ ${1}", count, AgentHub.FormatUsd(costs.Sum(), culture))
            : AgentStrings.Format("Flyout_TodayNoCost", "Today: {0} sessions · {1} tokens", count, AgentHub.FormatCount(started.Sum(s => s.Tokens.Total)));
    }
}
