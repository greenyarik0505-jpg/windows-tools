namespace WindowsTools.Modules.Agents.Notifications;

/// <summary>
/// Which toasts the user wants. Stored as the <c>agents.notifications</c> settings section.
/// </summary>
public sealed class AgentNotificationSettings
{
    /// <summary>Default for <see cref="FinishedAfterSeconds"/>.</summary>
    public const int DefaultFinishedAfterSeconds = 60;

    /// <summary>Gets or sets a value indicating whether to notify when a session starts waiting for the user.</summary>
    public bool NeedsYou { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether to notify when a long turn finishes.</summary>
    public bool TurnFinished { get; set; } = true;

    /// <summary>Gets or sets how long a turn must run before its end is worth a toast.</summary>
    public int FinishedAfterSeconds { get; set; } = DefaultFinishedAfterSeconds;

    /// <summary>Gets or sets a value indicating whether to notify when a plan limit reaches 80 % or 95 %.</summary>
    public bool PlanLimits { get; set; } = true;

    /// <summary>Returns a copy, so the UI can edit settings without racing the polling thread.</summary>
    public AgentNotificationSettings Clone() => (AgentNotificationSettings)MemberwiseClone();
}

/// <summary>What a toast is about.</summary>
public enum AgentNotificationKind
{
    /// <summary>A session started waiting for a permission or an answer.</summary>
    NeedsYou,

    /// <summary>A session finished a turn that ran long enough.</summary>
    TurnFinished,

    /// <summary>A plan limit window reached 80 % or 95 %.</summary>
    PlanLimit,
}

/// <summary>
/// One toast to show. Built from metadata only: session title, agent and state, never message content.
/// </summary>
/// <param name="Kind">What happened.</param>
/// <param name="Agent">Agent the toast is about.</param>
/// <param name="Session">The session, or <c>null</c> for plan limits.</param>
/// <param name="TurnDuration">How long the finished turn ran.</param>
/// <param name="Window">The plan limit window.</param>
/// <param name="Level">The level the window reached.</param>
public sealed record AgentNotification(
    AgentNotificationKind Kind,
    AgentKind Agent,
    AgentSession? Session = null,
    TimeSpan? TurnDuration = null,
    PlanLimitWindow? Window = null,
    PlanLimitLevel Level = PlanLimitLevel.Normal);

/// <summary>
/// Turns successive snapshots of sessions and limits into toasts. Only transitions count: the first snapshot is the
/// baseline (nothing that was already waiting or full at startup is announced), a state that stays the same never
/// repeats, and a session that flaps back into the same state within <see cref="Cooldown"/> stays quiet.
/// Thread-safe; the hub can call it from the polling and the hook thread.
/// </summary>
public sealed class AgentNotificationRules
{
    /// <summary>Minimum time between two toasts of the same kind for the same session.</summary>
    public static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(30);

    private readonly Dictionary<string, Tracked> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(AgentKind, string), PlanLimitLevel> _levels = [];
    private readonly Dictionary<(string, AgentNotificationKind), DateTimeOffset> _lastShown = [];
    private readonly Lock _gate = new();
    private bool _hasBaseline;

    /// <summary>Compares a snapshot with the previous one and returns the toasts the settings allow.</summary>
    public IReadOnlyList<AgentNotification> Evaluate(
        IReadOnlyList<AgentSession> sessions,
        IReadOnlyList<PlanLimits> limits,
        AgentNotificationSettings settings,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(settings);

        lock (_gate)
        {
            var result = new List<AgentNotification>();
            var baseline = !_hasBaseline;
            _hasBaseline = true;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var session in sessions)
            {
                var key = Key(session);
                seen.Add(key);
                var known = _sessions.TryGetValue(key, out var previous);
                var workingSince = previous.WorkingSince;

                if (session.State == AgentSessionState.WaitingForUser
                    && !baseline
                    && (!known || previous.State != AgentSessionState.WaitingForUser)
                    && settings.NeedsYou
                    && Allow(key, AgentNotificationKind.NeedsYou, now))
                {
                    result.Add(new AgentNotification(AgentNotificationKind.NeedsYou, session.Agent, session));
                }

                if (session.State == AgentSessionState.Idle)
                {
                    if (!baseline && known && previous.State != AgentSessionState.Idle && workingSince is { } since)
                    {
                        var duration = now - since;
                        if (settings.TurnFinished
                            && duration >= TimeSpan.FromSeconds(Math.Max(0, settings.FinishedAfterSeconds))
                            && Allow(key, AgentNotificationKind.TurnFinished, now))
                        {
                            result.Add(new AgentNotification(AgentNotificationKind.TurnFinished, session.Agent, session, duration));
                        }
                    }

                    workingSince = null;
                }
                else if (workingSince is null)
                {
                    // A turn seen already running at startup started no later than its last state change.
                    workingSince = baseline && session.UpdatedAt < now ? session.UpdatedAt : now;
                }

                _sessions[key] = new Tracked(session.State, workingSince);
            }

            foreach (var gone in _sessions.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                _sessions.Remove(gone);
                _lastShown.Remove((gone, AgentNotificationKind.NeedsYou));
                _lastShown.Remove((gone, AgentNotificationKind.TurnFinished));
            }

            foreach (var agentLimits in limits)
            {
                foreach (var window in agentLimits.Windows)
                {
                    var level = PlanLimitWindow.LevelOf(window.UsageAt(now).UsedPercent);
                    var levelKey = (agentLimits.Agent, window.Id);

                    // Rises only; storing falls too lets a window that reset and fills up again notify again.
                    if (!baseline && settings.PlanLimits && level > _levels.GetValueOrDefault(levelKey))
                    {
                        result.Add(new AgentNotification(AgentNotificationKind.PlanLimit, agentLimits.Agent, Window: window, Level: level));
                    }

                    _levels[levelKey] = level;
                }
            }

            return result;
        }
    }

    /// <summary>Forgets everything, so the next snapshot is a new baseline.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _sessions.Clear();
            _levels.Clear();
            _lastShown.Clear();
            _hasBaseline = false;
        }
    }

    /// <summary>Gets the key that identifies a session in toast arguments.</summary>
    public static string Key(AgentSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return $"{session.Agent}:{session.SessionId}";
    }

    // Caller holds _gate.
    private bool Allow(string key, AgentNotificationKind kind, DateTimeOffset now)
    {
        if (_lastShown.TryGetValue((key, kind), out var last) && now - last < Cooldown)
        {
            return false;
        }

        _lastShown[(key, kind)] = now;
        return true;
    }

    private readonly record struct Tracked(AgentSessionState State, DateTimeOffset? WorkingSince);
}
