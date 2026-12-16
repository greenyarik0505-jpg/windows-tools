using WindowsTools.Core.Activities;

namespace WindowsTools.Modules.Island.Agents;

/// <summary>
/// Island-side status of an AI agent session, derived from the shared <see cref="ActivityState"/>.
/// </summary>
public enum AgentIslandStatus
{
    /// <summary>The agent is blocked and needs the user (permission prompt or question).</summary>
    Waiting = 0,

    /// <summary>The agent is processing a turn.</summary>
    Working = 1,

    /// <summary>The agent finished its last turn and is idle.</summary>
    Idle = 2,

    /// <summary>The session reported an error.</summary>
    Error = 3,
}

/// <summary>
/// Token counters read from an agent session or daily summary activity.
/// </summary>
/// <param name="Input">Prompt (input) tokens.</param>
/// <param name="Output">Generated (output) tokens.</param>
/// <param name="CacheRead">Tokens read from the prompt cache.</param>
/// <param name="CacheWrite">Tokens written to the prompt cache.</param>
public readonly record struct AgentTokenBreakdown(
    long Input,
    long Output,
    long CacheRead,
    long CacheWrite)
{
    /// <summary>Gets total prompt cache tokens (read + write).</summary>
    public long CacheTotal => CacheRead + CacheWrite;

    /// <summary>Gets the sum of all token counters.</summary>
    public long Total => Input + Output + CacheRead + CacheWrite;

    /// <summary>Gets whether any token counter is positive.</summary>
    public bool HasAny => Total > 0;

    /// <summary>Adds two token breakdowns together.</summary>
    public static AgentTokenBreakdown operator +(AgentTokenBreakdown left, AgentTokenBreakdown right) => new(
        left.Input + right.Input,
        left.Output + right.Output,
        left.CacheRead + right.CacheRead,
        left.CacheWrite + right.CacheWrite);
}

/// <summary>
/// One observed state or action transition in a live agent session.
/// </summary>
/// <param name="Status">Status during this step.</param>
/// <param name="Detail">Localized detail or tool label, if any.</param>
/// <param name="ObservedAt">When the Island observed this step.</param>
public sealed record AgentStepEntry(
    AgentIslandStatus Status,
    string? Detail,
    DateTimeOffset ObservedAt);

/// <summary>
/// Aggregated daily totals across coding agents for the expanded Island view.
/// </summary>
/// <param name="Title">Localized heading or summary title.</param>
/// <param name="SessionCount">Number of sessions included in the summary.</param>
/// <param name="Tokens">Aggregated token breakdown, if available.</param>
/// <param name="CostUsd">Total cost in US dollars, if available.</param>
/// <param name="CostIsEstimate">Whether the cost is computed locally as an estimate.</param>
/// <param name="SummaryDate">Local calendar date string (<c>yyyy-MM-dd</c>), if reported.</param>
/// <param name="IsFromAgentsModule">
/// <c>true</c> when populated directly from an <see cref="ActivityKinds.DailySummary"/> activity;
/// <c>false</c> when summed from live sessions only.
/// </param>
public sealed record AgentDailySummary(
    string Title,
    int SessionCount,
    AgentTokenBreakdown Tokens,
    decimal? CostUsd,
    bool CostIsEstimate,
    string? SummaryDate,
    bool IsFromAgentsModule);

/// <summary>
/// One agent session as the Island shows it.
/// </summary>
/// <param name="Id">Activity identifier.</param>
/// <param name="Title">Session or project name, as published.</param>
/// <param name="Detail">Ready-to-show detail line published by the Agents module, if any.</param>
/// <param name="IconGlyph">Optional Segoe Fluent Icons glyph.</param>
/// <param name="Status">Current status.</param>
/// <param name="StatusSince">When the Island first saw the session in its current status.</param>
/// <param name="OnPrimaryAction">Optional action published with the activity (for example, jump to the terminal).</param>
/// <param name="AgentKind">Optional agent kind identifier (for example <c>ClaudeCode</c>).</param>
/// <param name="Model">Optional model identifier of the latest response.</param>
/// <param name="Tokens">Optional token breakdown reported via activity metadata.</param>
/// <param name="CostUsd">Optional session cost in US dollars.</param>
/// <param name="CostIsEstimate">Whether <paramref name="CostUsd"/> is a local estimate.</param>
/// <param name="StartedAt">Optional session start time from metadata.</param>
/// <param name="RecentSteps">Recent observed steps, newest first.</param>
public sealed record AgentSessionView(
    string Id,
    string Title,
    string? Detail,
    string? IconGlyph,
    AgentIslandStatus Status,
    DateTimeOffset StatusSince,
    Action? OnPrimaryAction,
    string? AgentKind = null,
    string? Model = null,
    AgentTokenBreakdown? Tokens = null,
    decimal? CostUsd = null,
    bool CostIsEstimate = false,
    DateTimeOffset? StartedAt = null,
    IReadOnlyList<AgentStepEntry>? RecentSteps = null);

/// <summary>
/// Count of agent sessions per status, used by the collapsed pill and the expanded header.
/// </summary>
/// <param name="Waiting">Sessions that need the user.</param>
/// <param name="Working">Sessions that are working.</param>
/// <param name="Idle">Idle or failed sessions.</param>
public readonly record struct AgentSessionSummary(int Waiting, int Working, int Idle)
{
    /// <summary>Gets the total number of sessions.</summary>
    public int Total => Waiting + Working + Idle;

    /// <summary>Counts sessions per status.</summary>
    /// <param name="sessions">Sessions to count.</param>
    public static AgentSessionSummary From(IEnumerable<AgentSessionView> sessions)
    {
        ArgumentNullException.ThrowIfNull(sessions);

        int waiting = 0, working = 0, idle = 0;
        foreach (var session in sessions)
        {
            switch (session.Status)
            {
                case AgentIslandStatus.Waiting:
                    waiting++;
                    break;
                case AgentIslandStatus.Working:
                    working++;
                    break;
                default:
                    idle++;
                    break;
            }
        }

        return new AgentSessionSummary(waiting, working, idle);
    }
}

/// <summary>
/// Picks AI agent activities out of the shared activity hub and remembers when each one entered its current status.
/// </summary>
/// <remarks>
/// The Island must not reference the Agents module, so agent activities are recognized only by their owner id.
/// The status time is what the Island observed; it starts when the Island first sees the session.
/// Not thread-safe: callers serialize access.
/// </remarks>
public sealed class AgentSessionTracker
{
    /// <summary>
    /// Owner id the Agents module publishes its activities with.
    /// </summary>
    public const string AgentsModuleId = "agents";

    private const int _maxStepHistory = 8;

    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, TrackedSession> _seen =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Initializes a new instance of the <see cref="AgentSessionTracker"/> class.
    /// </summary>
    /// <param name="timeProvider">Clock; defaults to the system clock.</param>
    public AgentSessionTracker(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>
    /// Gets the daily summary computed during the most recent <see cref="Update"/> call, if available.
    /// </summary>
    public AgentDailySummary? DailySummary { get; private set; }

    /// <summary>
    /// Returns <c>true</c> when the activity was published by the Agents module.
    /// </summary>
    /// <param name="activity">Activity to check.</param>
    public static bool IsAgentActivity(ActivityDescriptor? activity) =>
        activity is not null && string.Equals(activity.ModuleId, AgentsModuleId, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Maps the shared activity state to the Island agent status.
    /// </summary>
    /// <param name="state">Activity state.</param>
    public static AgentIslandStatus ToStatus(ActivityState state) => state switch
    {
        ActivityState.WaitingForUser => AgentIslandStatus.Waiting,
        ActivityState.Active => AgentIslandStatus.Working,
        ActivityState.Error => AgentIslandStatus.Error,
        _ => AgentIslandStatus.Idle,
    };

    /// <summary>
    /// Updates the tracked sessions from the current activities and returns them, sessions that need the user first.
    /// </summary>
    /// <param name="activities">All current activities; non-agent activities are ignored.</param>
    public IReadOnlyList<AgentSessionView> Update(IEnumerable<ActivityDescriptor> activities)
    {
        ArgumentNullException.ThrowIfNull(activities);

        var now = _timeProvider.GetUtcNow();
        var live = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<AgentSessionView>();
        ActivityDescriptor? dailySummaryActivity = null;

        foreach (var activity in activities)
        {
            if (!IsAgentActivity(activity))
            {
                continue;
            }

            if (activity.IsKind(ActivityKinds.DailySummary))
            {
                dailySummaryActivity = activity;
                continue;
            }

            if (!live.Add(activity.Id))
            {
                continue;
            }

            var status = ToStatus(activity.State);
            var detail = string.IsNullOrWhiteSpace(activity.Subtitle) ? null : activity.Subtitle;

            if (!_seen.TryGetValue(activity.Id, out var tracked))
            {
                tracked = new TrackedSession(status, now);
                tracked.RecordStep(status, detail, now);
                _seen[activity.Id] = tracked;
            }
            else
            {
                if (tracked.Status != status)
                {
                    tracked.Status = status;
                    tracked.Since = now;
                }

                tracked.RecordStep(status, detail, now);
            }

            result.Add(new AgentSessionView(
                activity.Id,
                activity.Title,
                detail,
                activity.IconGlyph,
                status,
                tracked.Since,
                activity.OnPrimaryAction,
                AgentKind: ReadNonEmpty(activity, ActivityMetadataKeys.AgentKind),
                Model: ReadNonEmpty(activity, ActivityMetadataKeys.Model),
                Tokens: ReadTokens(activity),
                CostUsd: activity.TryGetDecimal(ActivityMetadataKeys.CostUsd, out var costUsd) ? costUsd : null,
                CostIsEstimate: activity.TryGetBoolean(ActivityMetadataKeys.CostIsEstimate, out var isEstimate) && isEstimate,
                StartedAt: activity.TryGetDateTimeOffset(ActivityMetadataKeys.StartedAt, out var startedAt) ? startedAt : null,
                RecentSteps: [.. tracked.Steps]));
        }

        foreach (var gone in _seen.Keys.Where(id => !live.Contains(id)).ToList())
        {
            _seen.Remove(gone);
        }

        var ordered = result.OrderBy(static s => s.Status).ToList();
        DailySummary = BuildDailySummary(dailySummaryActivity, ordered);
        return ordered;
    }

    private static string? ReadNonEmpty(ActivityDescriptor activity, string key) =>
        activity.TryGetString(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : null;

    private static AgentTokenBreakdown? ReadTokens(ActivityDescriptor activity)
    {
        var hasInput = activity.TryGetInt64(ActivityMetadataKeys.InputTokens, out var input);
        var hasOutput = activity.TryGetInt64(ActivityMetadataKeys.OutputTokens, out var output);
        var hasCacheRead = activity.TryGetInt64(ActivityMetadataKeys.CacheReadTokens, out var cacheRead);
        var hasCacheWrite = activity.TryGetInt64(ActivityMetadataKeys.CacheWriteTokens, out var cacheWrite);

        if (!hasInput && !hasOutput && !hasCacheRead && !hasCacheWrite)
        {
            return null;
        }

        return new AgentTokenBreakdown(
            Math.Max(0, input),
            Math.Max(0, output),
            Math.Max(0, cacheRead),
            Math.Max(0, cacheWrite));
    }

    private static AgentDailySummary? BuildDailySummary(
        ActivityDescriptor? dailySummaryActivity,
        List<AgentSessionView> sessions)
    {
        if (dailySummaryActivity is not null)
        {
            var count = dailySummaryActivity.TryGetInt64(ActivityMetadataKeys.SessionCount, out var parsedCount)
                ? (int)Math.Clamp(parsedCount, 0, int.MaxValue)
                : sessions.Count;

            return new AgentDailySummary(
                dailySummaryActivity.Title,
                count,
                ReadTokens(dailySummaryActivity) ?? default,
                dailySummaryActivity.TryGetDecimal(ActivityMetadataKeys.CostUsd, out var costUsd) ? costUsd : null,
                dailySummaryActivity.TryGetBoolean(ActivityMetadataKeys.CostIsEstimate, out var isEstimate) && isEstimate,
                ReadNonEmpty(dailySummaryActivity, ActivityMetadataKeys.SummaryDate),
                IsFromAgentsModule: true);
        }

        if (sessions.Count == 0)
        {
            return null;
        }

        var totalTokens = default(AgentTokenBreakdown);
        decimal totalCost = 0;
        var hasCost = false;
        var anyEstimate = false;

        foreach (var session in sessions)
        {
            if (session.Tokens is { } tokens)
            {
                totalTokens += tokens;
            }

            if (session.CostUsd is { } sessionCost)
            {
                totalCost += sessionCost;
                hasCost = true;
            }

            if (session.CostIsEstimate)
            {
                anyEstimate = true;
            }
        }

        return new AgentDailySummary(
            string.Empty,
            sessions.Count,
            totalTokens,
            hasCost ? totalCost : null,
            anyEstimate,
            SummaryDate: null,
            IsFromAgentsModule: false);
    }

    private sealed class TrackedSession(AgentIslandStatus status, DateTimeOffset since)
    {
        public AgentIslandStatus Status { get; set; } = status;

        public DateTimeOffset Since { get; set; } = since;

        public List<AgentStepEntry> Steps { get; } = [];

        public void RecordStep(AgentIslandStatus status, string? detail, DateTimeOffset observedAt)
        {
            if (Steps.Count > 0 &&
                Steps[0].Status == status &&
                string.Equals(Steps[0].Detail, detail, StringComparison.Ordinal))
            {
                return;
            }

            Steps.Insert(0, new AgentStepEntry(status, detail, observedAt));
            if (Steps.Count > _maxStepHistory)
            {
                Steps.RemoveAt(Steps.Count - 1);
            }
        }
    }
}
