namespace WindowsTools.Modules.Island.Agents;

/// <summary>
/// Represents either a single live agent session or a collapsed group of identical project/provider sessions.
/// </summary>
/// <param name="GroupKey">Stable key identifying the group across refreshes.</param>
/// <param name="Title">Shared project or workspace title.</param>
/// <param name="Provider">Detected provider label (for example <c>Antigravity</c> or <c>Claude Code</c>), if known.</param>
/// <param name="PrimaryStatus">Most urgent status in the group.</param>
/// <param name="StatusSince">Timestamp associated with <paramref name="PrimaryStatus"/>.</param>
/// <param name="Sessions">Sessions belonging to this group, in display order.</param>
public sealed record AgentSessionGroup(
    string GroupKey,
    string Title,
    string? Provider,
    AgentIslandStatus PrimaryStatus,
    DateTimeOffset StatusSince,
    IReadOnlyList<AgentSessionView> Sessions)
{
    /// <summary>Gets whether multiple sessions were collapsed into this group.</summary>
    public bool IsGroup => Sessions.Count > 1;
}

/// <summary>
/// Groups repeated AI agent sessions (for example multiple worker tabs in the same workspace) for display in Island.
/// </summary>
public static class AgentSessionGrouper
{
    /// <summary>
    /// Extracts the leading provider name from a formatted detail line such as <c>Antigravity · Working</c>.
    /// </summary>
    /// <param name="detail">Session detail subtitle.</param>
    public static string? ExtractProviderLabel(string? detail)
    {
        if (string.IsNullOrWhiteSpace(detail))
        {
            return null;
        }

        var separator = detail.IndexOf('·', StringComparison.Ordinal);
        if (separator <= 0)
        {
            return null;
        }

        var provider = detail[..separator].Trim();
        return string.IsNullOrEmpty(provider) ? null : provider;
    }

    /// <summary>
    /// Groups sessions that share the same normalized title and provider while keeping priority order intact.
    /// </summary>
    /// <param name="sessions">Ordered list of sessions from <see cref="AgentSessionTracker"/>.</param>
    public static IReadOnlyList<AgentSessionGroup> Group(IReadOnlyList<AgentSessionView> sessions)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        if (sessions.Count == 0)
        {
            return [];
        }

        var order = new List<string>();
        var buckets = new Dictionary<string, (string Title, string? Provider, List<AgentSessionView> Items)>(StringComparer.OrdinalIgnoreCase);

        foreach (var session in sessions)
        {
            var provider = ExtractProviderLabel(session.Detail);
            var normalizedTitle = session.Title.Trim();
            var key = $"{provider ?? string.Empty}\n{normalizedTitle}";

            if (!buckets.TryGetValue(key, out var bucket))
            {
                bucket = (session.Title, provider, []);
                buckets[key] = bucket;
                order.Add(key);
            }

            bucket.Items.Add(session);
        }

        var groups = new List<AgentSessionGroup>(order.Count);
        foreach (var key in order)
        {
            var (title, provider, items) = buckets[key];
            var urgent = items.OrderBy(static s => UrgencyRank(s.Status)).First();
            groups.Add(new AgentSessionGroup(
                key,
                title,
                provider,
                urgent.Status,
                urgent.StatusSince,
                items));
        }

        return groups;
    }

    private static int UrgencyRank(AgentIslandStatus status) => status switch
    {
        AgentIslandStatus.Waiting => 0,
        AgentIslandStatus.Error => 1,
        AgentIslandStatus.Working => 2,
        _ => 3,
    };
}
