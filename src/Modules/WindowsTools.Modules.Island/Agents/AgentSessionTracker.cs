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
/// One agent session as the Island shows it.
/// </summary>
/// <param name="Id">Activity identifier.</param>
/// <param name="Title">Session or project name, as published.</param>
/// <param name="Detail">Ready-to-show detail line published by the Agents module, if any.</param>
/// <param name="IconGlyph">Optional Segoe Fluent Icons glyph.</param>
/// <param name="Status">Current status.</param>
/// <param name="StatusSince">When the Island first saw the session in its current status.</param>
/// <param name="OnPrimaryAction">Optional action published with the activity (for example, jump to the terminal).</param>
public sealed record AgentSessionView(
    string Id,
    string Title,
    string? Detail,
    string? IconGlyph,
    AgentIslandStatus Status,
    DateTimeOffset StatusSince,
    Action? OnPrimaryAction);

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

    private readonly TimeProvider _timeProvider;
    private readonly Dictionary<string, (AgentIslandStatus Status, DateTimeOffset Since)> _seen =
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

        foreach (var activity in activities)
        {
            if (!IsAgentActivity(activity) || !live.Add(activity.Id))
            {
                continue;
            }

            var status = ToStatus(activity.State);
            if (!_seen.TryGetValue(activity.Id, out var seen) || seen.Status != status)
            {
                seen = (status, now);
                _seen[activity.Id] = seen;
            }

            result.Add(new AgentSessionView(
                activity.Id,
                activity.Title,
                string.IsNullOrWhiteSpace(activity.Subtitle) ? null : activity.Subtitle,
                activity.IconGlyph,
                status,
                seen.Since,
                activity.OnPrimaryAction));
        }

        foreach (var gone in _seen.Keys.Where(id => !live.Contains(id)).ToList())
        {
            _seen.Remove(gone);
        }

        // The hub already orders by priority; a stable sort by status keeps that order within each group.
        return result.OrderBy(static s => s.Status).ToList();
    }
}
