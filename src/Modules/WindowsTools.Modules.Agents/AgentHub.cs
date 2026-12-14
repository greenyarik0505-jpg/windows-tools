using System.Globalization;
using Microsoft.Extensions.Logging;
using WindowsTools.Core.Activities;
using WindowsTools.Modules.Agents.ClaudeCode;

namespace WindowsTools.Modules.Agents;

/// <summary>
/// Polls every agent provider and publishes one activity per live session to the <see cref="IActivityHub"/>.
/// A failing provider keeps its last known sessions and never stops the others.
/// Hook events (see <see cref="ApplyHookEvent"/>) override the polled state until the session shows newer activity.
/// </summary>
public sealed partial class AgentHub : IAsyncDisposable
{
    /// <summary>Module identifier used as the activity owner.</summary>
    public const string ModuleId = "agents";

    // Segoe Fluent Icons "Robot".
    private const string _agentGlyph = "";

    private readonly IReadOnlyList<IAgentProvider> _providers;
    private readonly IActivityHub _activityHub;
    private readonly ILogger<AgentHub> _logger;
    private readonly TimeSpan _interval;
    private readonly Dictionary<AgentKind, IReadOnlyList<AgentSession>> _lastKnown = [];
    private readonly Dictionary<string, ActivityDescriptor> _published = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ClaudeHookEvent> _hookStates = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<AgentKind, PlanLimits> _limits = [];
    private readonly Dictionary<(AgentKind, string), PlanLimitLevel> _limitLevels = [];

    // One delegate per session: a new delegate every rebuild would make each descriptor unequal and re-render the Island.
    private readonly Dictionary<string, Action> _primaryActions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Action<string>? _activateSession;
    private readonly TimeProvider _time;

    // Hook events arrive on the pipe thread while polls run on the timer; both rebuild and publish under this lock.
    private readonly Lock _gate = new();

    // Replaced as a whole, so the polling thread can read it without the lock.
    private volatile HashSet<AgentKind> _disabled = [];

    private CancellationTokenSource? _cts;
    private Task? _loop;

    /// <summary>
    /// Initializes a new instance of the <see cref="AgentHub"/> class.
    /// </summary>
    /// <param name="providers">Agent providers to poll.</param>
    /// <param name="activityHub">Hub the sessions are published to.</param>
    /// <param name="logger">Logger; never receives message content.</param>
    /// <param name="interval">Polling interval; 5 seconds by default.</param>
    /// <param name="time">Clock; tests pass a fake one.</param>
    /// <param name="activateSession">Called with the session key (<c>Agent:SessionId</c>) when the user clicks a session.</param>
    public AgentHub(
        IEnumerable<IAgentProvider> providers,
        IActivityHub activityHub,
        ILogger<AgentHub> logger,
        TimeSpan? interval = null,
        TimeProvider? time = null,
        Action<string>? activateSession = null)
    {
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(activityHub);
        ArgumentNullException.ThrowIfNull(logger);

        _providers = providers.ToList();
        _activityHub = activityHub;
        _logger = logger;
        _interval = interval ?? TimeSpan.FromSeconds(5);
        _time = time ?? TimeProvider.System;
        _activateSession = activateSession;
    }

    /// <summary>
    /// Occurs when a plan limit window reaches <see cref="PlanLimitWindow.NearPercent"/> or
    /// <see cref="PlanLimitWindow.CriticalPercent"/>; raised again after the window resets and fills up again.
    /// Raised on the polling thread, outside the hub's lock.
    /// </summary>
    public event EventHandler<PlanLimitThresholdCrossed>? LimitThresholdCrossed;

    /// <summary>
    /// Occurs after <see cref="Sessions"/> and <see cref="Limits"/> were rebuilt by a poll or a hook event.
    /// Raised on the polling or hook thread, outside the hub's lock.
    /// </summary>
    public event EventHandler? Updated;

    /// <summary>Gets the latest plan limits of every agent that reports them locally.</summary>
    public IReadOnlyList<PlanLimits> Limits { get; private set; } = [];

    /// <summary>Gets the latest merged sessions from all providers.</summary>
    public IReadOnlyList<AgentSession> Sessions { get; private set; } = [];

    /// <summary>
    /// Turns agents off or back on. A turned-off agent is not polled, its sessions, limits and hook events are
    /// dropped at once, and it comes back on the next poll after it is turned on again. Safe to call from any thread.
    /// </summary>
    public void SetDisabledAgents(IEnumerable<AgentKind> disabled)
    {
        ArgumentNullException.ThrowIfNull(disabled);
        lock (_gate)
        {
            _disabled = disabled.ToHashSet();
            foreach (var agent in _disabled)
            {
                _lastKnown.Remove(agent);
                _limits.Remove(agent);
            }

            if (_disabled.Contains(AgentKind.ClaudeCode))
            {
                _hookStates.Clear();
            }

            Rebuild();
        }

        Updated?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Starts background polling.</summary>
    public void Start()
    {
        if (_loop is not null)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        _loop = RunAsync(_cts.Token);
    }

    /// <summary>Stops polling and removes every activity this hub published.</summary>
    public async Task StopAsync()
    {
        if (_cts is null || _loop is null)
        {
            return;
        }

        await _cts.CancelAsync().ConfigureAwait(false);
        try
        {
            await _loop.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected on shutdown.
        }

        _cts.Dispose();
        _cts = null;
        _loop = null;
        lock (_gate)
        {
            _lastKnown.Clear();
            _hookStates.Clear();
            _limits.Clear();
            _limitLevels.Clear();
            _primaryActions.Clear();
            Limits = [];
            Sessions = [];
            Publish([]);
        }
    }

    /// <summary>Runs one poll of every provider and publishes the result.</summary>
    public async Task PollOnceAsync(CancellationToken ct)
    {
        foreach (var provider in _providers)
        {
            if (_disabled.Contains(provider.Agent))
            {
                continue;
            }

            try
            {
                var sessions = await provider.GetSessionsAsync(ct).ConfigureAwait(false);
                lock (_gate)
                {
                    // The agent may have been turned off while its files were read.
                    if (!_disabled.Contains(provider.Agent))
                    {
                        _lastKnown[provider.Agent] = sessions;
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                LogProviderFailed(_logger, provider.Agent, ex);
            }
        }

        List<PlanLimitThresholdCrossed> crossed;
        lock (_gate)
        {
            foreach (var source in _providers.OfType<IPlanLimitSource>())
            {
                if (source.PlanLimits is { } limits && !_disabled.Contains(limits.Agent))
                {
                    _limits[limits.Agent] = limits;
                }
            }

            crossed = TrackLevels(_time.GetUtcNow());
            Rebuild();
        }

        foreach (var args in crossed)
        {
            LimitThresholdCrossed?.Invoke(this, args);
        }

        Updated?.Invoke(this, EventArgs.Empty);
    }

    // Caller holds _gate. Reports only rises, so a window that stays high does not repeat the event every poll.
    private List<PlanLimitThresholdCrossed> TrackLevels(DateTimeOffset now)
    {
        var crossed = new List<PlanLimitThresholdCrossed>();
        foreach (var limits in _limits.Values)
        {
            foreach (var window in limits.Windows)
            {
                var level = PlanLimitWindow.LevelOf(window.UsageAt(now).UsedPercent);
                var key = (limits.Agent, window.Id);
                if (level > _limitLevels.GetValueOrDefault(key))
                {
                    crossed.Add(new PlanLimitThresholdCrossed(limits.Agent, window, level));
                }

                _limitLevels[key] = level;
            }
        }

        return crossed;
    }

    /// <summary>
    /// Applies a Claude Code hook event and publishes the change at once, without waiting for the next poll.
    /// Safe to call from any thread.
    /// </summary>
    public void ApplyHookEvent(ClaudeHookEvent hookEvent)
    {
        ArgumentNullException.ThrowIfNull(hookEvent);
        lock (_gate)
        {
            if (_disabled.Contains(AgentKind.ClaudeCode))
            {
                return;
            }

            _hookStates[hookEvent.SessionId] = hookEvent;
            Rebuild();
        }

        Updated?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Combines a polled session with the latest hook event for it. The hook wins only while it is newer than the
    /// session's last activity: once the transcript or registry moves on (the user answered), polling is right again.
    /// </summary>
    internal static AgentSession Merge(AgentSession polled, ClaudeHookEvent? hookEvent)
    {
        if (hookEvent is null || hookEvent.ReceivedAt <= polled.UpdatedAt)
        {
            return polled;
        }

        return polled with
        {
            State = hookEvent.State,
            CurrentAction = hookEvent.State == AgentSessionState.WaitingForUser ? hookEvent.ToolName : null,
        };
    }

    // Caller holds _gate.
    private void Rebuild()
    {
        var polled = _lastKnown.Values.SelectMany(s => s).ToList();
        var live = new HashSet<string>(polled.Where(s => s.Agent == AgentKind.ClaudeCode).Select(s => s.SessionId), StringComparer.OrdinalIgnoreCase);

        // Keep an event for a session the registry has not listed yet (it may appear on the next poll), but not forever.
        var cutoff = DateTimeOffset.UtcNow - TimeSpan.FromMinutes(1);
        foreach (var stale in _hookStates.Where(p => !live.Contains(p.Key) && p.Value.ReceivedAt < cutoff).Select(p => p.Key).ToList())
        {
            _hookStates.Remove(stale);
        }

        Sessions = polled
            .Select(s => s.Agent == AgentKind.ClaudeCode ? Merge(s, _hookStates.GetValueOrDefault(s.SessionId)) : s)
            .ToList();
        Limits = _limits.Values.ToList();
        var now = _time.GetUtcNow();
        Publish([.. Sessions.Select(s => ToActivity(s, PrimaryAction(s))), .. Limits.Select(l => ToLimitActivity(l, now, TimeZoneInfo.Local))]);
        foreach (var gone in _primaryActions.Keys.Where(k => !Sessions.Any(s => SessionKey(s) == k)).ToList())
        {
            _primaryActions.Remove(gone);
        }
    }

    /// <summary>Gets the key that identifies a session across the hub, toasts and clicks.</summary>
    public static string SessionKey(AgentSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return $"{session.Agent}:{session.SessionId}";
    }

    // Caller holds _gate.
    private Action? PrimaryAction(AgentSession session)
    {
        if (_activateSession is not { } activate)
        {
            return null;
        }

        var key = SessionKey(session);
        if (!_primaryActions.TryGetValue(key, out var action))
        {
            action = () => activate(key);
            _primaryActions[key] = action;
        }

        return action;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    /// <summary>Maps a session to the shared activity contract. Text is localized here because the hub expects ready-to-show strings.</summary>
    internal static ActivityDescriptor ToActivity(AgentSession session, Action? onPrimaryAction = null)
    {
        var parts = new List<string> { AgentDisplayName(session.Agent), AgentStrings.State(session.State) };
        if (!string.IsNullOrEmpty(session.CurrentAction))
        {
            parts.Add(session.CurrentAction);
        }

        if (session.Tokens.Total > 0)
        {
            parts.Add(AgentStrings.Tokens(FormatCount(session.Tokens.Total)));
            parts.Add(session.EstimatedCostUsd is { } cost
                ? AgentStrings.Cost(FormatUsd(cost, CultureInfo.CurrentCulture))
                : AgentStrings.Get("Metric_CostUnknown", "price unknown"));
        }

        if (!string.IsNullOrEmpty(session.Model))
        {
            parts.Add(ShortModel(session.Model));
        }

        var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ActivityMetadataKeys.Kind] = ActivityKinds.AgentSession,
            [ActivityMetadataKeys.AgentKind] = session.Agent.ToString(),
            [ActivityMetadataKeys.StartedAt] = session.StartedAt.ToString("O", CultureInfo.InvariantCulture),
            [ActivityMetadataKeys.StateChangedAt] = session.UpdatedAt.ToString("O", CultureInfo.InvariantCulture),
        };

        if (!string.IsNullOrWhiteSpace(session.Model))
        {
            metadata[ActivityMetadataKeys.Model] = session.Model;
        }

        if (session.Tokens.Total > 0)
        {
            metadata[ActivityMetadataKeys.InputTokens] = session.Tokens.Input.ToString(CultureInfo.InvariantCulture);
            metadata[ActivityMetadataKeys.OutputTokens] = session.Tokens.Output.ToString(CultureInfo.InvariantCulture);
            metadata[ActivityMetadataKeys.CacheReadTokens] = session.Tokens.CacheRead.ToString(CultureInfo.InvariantCulture);
            metadata[ActivityMetadataKeys.CacheWriteTokens] = session.Tokens.CacheCreation.ToString(CultureInfo.InvariantCulture);
        }

        return new ActivityDescriptor(
            Id: $"{ModuleId}:{session.Agent}:{session.SessionId}",
            ModuleId: ModuleId,
            Title: session.Title,
            Subtitle: string.Join(" · ", parts),
            IconGlyph: _agentGlyph,
            Priority: session.State switch
            {
                AgentSessionState.WaitingForUser => ActivityPriority.Critical,
                AgentSessionState.Working => ActivityPriority.High,
                _ => ActivityPriority.Low,
            },
            State: session.State switch
            {
                AgentSessionState.WaitingForUser => ActivityState.WaitingForUser,

                // The hub has no idle state; an idle session has finished its last turn.
                AgentSessionState.Idle => ActivityState.Completed,
                _ => ActivityState.Active,
            },
            Metadata: metadata,
            OnPrimaryAction: onPrimaryAction);
    }

    /// <summary>Maps an agent's plan limits to one activity: a bar for the fullest window and a line per window.</summary>
    internal static ActivityDescriptor ToLimitActivity(PlanLimits limits, DateTimeOffset now, TimeZoneInfo zone)
    {
        var parts = new List<string>();
        var maxUsed = 0d;
        foreach (var window in limits.Windows)
        {
            var (used, estimate) = window.UsageAt(now);
            maxUsed = Math.Max(maxUsed, used);
            var name = WindowName(window.WindowMinutes);
            var usedText = AgentStrings.Percent(used, estimate);
            var left = AgentStrings.Percent(Math.Max(0, 100 - used), estimate);
            parts.Add(window.ResetsAt is { } reset && reset > now
                ? AgentStrings.Format("Limit_Window", "{0}: {1} used, {2} left, resets {3}", name, usedText, left, PlanLimitWindow.FormatReset(reset, now, zone, CultureInfo.CurrentCulture))
                : AgentStrings.Format("Limit_WindowNoReset", "{0}: {1} used, {2} left", name, usedText, left));
        }

        return new ActivityDescriptor(
            Id: $"{ModuleId}:limits:{limits.Agent}",
            ModuleId: ModuleId,
            Title: AgentStrings.Format("Limit_Title", "{0} plan limits", AgentDisplayName(limits.Agent)),
            Subtitle: string.Join(" · ", parts),
            IconGlyph: _agentGlyph,
            Priority: PlanLimitWindow.LevelOf(maxUsed) switch
            {
                PlanLimitLevel.Critical => ActivityPriority.High,
                PlanLimitLevel.Near => ActivityPriority.Normal,
                _ => ActivityPriority.Low,
            },
            State: ActivityState.Active,
            Progress: Math.Clamp(maxUsed / 100, 0, 1));
    }

    internal static string WindowName(int? minutes) => minutes switch
    {
        10_080 => AgentStrings.Get("Limit_Week", "Week"),
        { } m when m >= 1_440 && m % 1_440 == 0 => AgentStrings.Format("Limit_Days", "{0} d", (m / 1_440).ToString(CultureInfo.CurrentCulture)),
        { } m when m >= 60 && m % 60 == 0 => AgentStrings.Format("Limit_Hours", "{0} h", (m / 60).ToString(CultureInfo.CurrentCulture)),
        { } m when m > 0 => AgentStrings.Format("Limit_Minutes", "{0} min", m.ToString(CultureInfo.CurrentCulture)),
        _ => AgentStrings.Get("Limit_Unknown", "Limit"),
    };

    /// <summary>Formats a counter compactly with invariant digits: 950, 12.3k, 4.1M.</summary>
    internal static string FormatCount(long value) => value switch
    {
        >= 1_000_000 => (value / 1_000_000d).ToString("0.#", CultureInfo.InvariantCulture) + "M",
        >= 1_000 => (value / 1_000d).ToString("0.#", CultureInfo.InvariantCulture) + "k",
        _ => value.ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>Formats dollars with the user's number format; the currency sign comes from the localized template.</summary>
    internal static string FormatUsd(decimal value, CultureInfo culture) => value switch
    {
        > 0m and < 0.01m => "<" + 0.01m.ToString("N2", culture),
        >= 100m => value.ToString("N0", culture),
        _ => value.ToString("N2", culture),
    };

    internal static string ShortModel(string model) =>
        model.StartsWith("claude-", StringComparison.OrdinalIgnoreCase) ? model["claude-".Length..] : model;

    internal static string AgentDisplayName(AgentKind agent) => agent switch
    {
        AgentKind.ClaudeCode => "Claude Code",
        AgentKind.Codex => "Codex",
        AgentKind.OpenCode => "OpenCode",
        AgentKind.Antigravity => "Antigravity",
        AgentKind.ZCode => "ZCode",
        _ => agent.ToString(),
    };

    // Sends only real changes so the Island does not re-render on every poll.
    private void Publish(IReadOnlyList<ActivityDescriptor> current)
    {
        var currentIds = new HashSet<string>(current.Select(a => a.Id), StringComparer.OrdinalIgnoreCase);
        foreach (var gone in _published.Keys.Where(id => !currentIds.Contains(id)).ToList())
        {
            _activityHub.Remove(gone);
            _published.Remove(gone);
        }

        foreach (var activity in current)
        {
            if (_published.TryGetValue(activity.Id, out var previous) && previous == activity)
            {
                continue;
            }

            _activityHub.Update(activity);
            _published[activity.Id] = activity;
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(_interval);
        do
        {
            await PollOnceAsync(ct).ConfigureAwait(false);
        }
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Agent provider {Agent} failed; keeping its last known sessions.")]
    private static partial void LogProviderFailed(ILogger logger, AgentKind agent, Exception exception);
}
