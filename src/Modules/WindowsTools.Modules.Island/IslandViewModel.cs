using WindowsTools.Core.Activities;
using WindowsTools.Modules.Island.Agents;

namespace WindowsTools.Modules.Island;

/// <summary>
/// Thread-safe presentation state for the Island overlay, decoupled from WinUI for unit testing.
/// </summary>
public sealed class IslandViewModel : IDisposable
{
    private readonly Lock _gate = new();
    private readonly IActivityHub _activityHub;
    private readonly TimeProvider _timeProvider;
    private readonly AgentSessionTracker _agentTracker;
    private IReadOnlyList<AgentSessionView> _agentSessions = [];
    private AgentDailySummary? _agentDailySummary;
    private string? _selectedActivityId;
    private bool _isExpanded;
    private bool _isHiddenForFullscreen;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="IslandViewModel"/> class.
    /// </summary>
    /// <param name="activityHub">Shared activity hub.</param>
    /// <param name="timeProvider">Optional clock used for agent status times; defaults to the system clock.</param>
    public IslandViewModel(IActivityHub activityHub, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(activityHub);
        _activityHub = activityHub;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _agentTracker = new AgentSessionTracker(_timeProvider);
        _agentSessions = _agentTracker.Update(_activityHub.Activities);
        _agentDailySummary = _agentTracker.DailySummary;
        _activityHub.ActivitiesChanged += OnActivitiesChanged;
    }

    /// <summary>
    /// Occurs when any observable Island presentation state changes.
    /// </summary>
    public event EventHandler? StateChanged;

    /// <summary>
    /// Gets all active activities ordered by priority.
    /// </summary>
    public IReadOnlyList<ActivityDescriptor> Activities => _activityHub.Activities;

    /// <summary>
    /// Gets the activity currently featured in the expanded Island view, or <c>null</c> when idle.
    /// </summary>
    public ActivityDescriptor? FeaturedActivity
    {
        get
        {
            var list = _activityHub.Activities
                .Where(static a => !a.IsKind(ActivityKinds.DailySummary))
                .ToList();
            if (list.Count == 0)
            {
                return null;
            }

            string? selectedId;
            lock (_gate)
            {
                selectedId = _selectedActivityId;
            }

            if (!string.IsNullOrWhiteSpace(selectedId))
            {
                foreach (var item in list)
                {
                    if (string.Equals(item.Id, selectedId, StringComparison.OrdinalIgnoreCase))
                    {
                        return item;
                    }
                }
            }

            return list[0];
        }
    }

    /// <summary>
    /// Gets the remaining activities shown as compact indicator chips/dots.
    /// </summary>
    public IReadOnlyList<ActivityDescriptor> SecondaryActivities
    {
        get
        {
            var featured = FeaturedActivity;
            if (featured is null)
            {
                return [];
            }

            return _activityHub.Activities
                .Where(a => !a.IsKind(ActivityKinds.DailySummary) &&
                            (!string.Equals(a.Id, featured.Id, StringComparison.OrdinalIgnoreCase) ||
                             !string.Equals(a.ModuleId, featured.ModuleId, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }
    }

    /// <summary>
    /// Gets the AI agent sessions currently published to the hub, sessions that need the user first.
    /// </summary>
    public IReadOnlyList<AgentSessionView> AgentSessions
    {
        get
        {
            lock (_gate)
            {
                return _agentSessions;
            }
        }
    }

    /// <summary>
    /// Gets today's aggregated summary across coding agents, or <c>null</c> when nothing is available.
    /// </summary>
    public AgentDailySummary? AgentDailySummary
    {
        get
        {
            lock (_gate)
            {
                return _agentDailySummary;
            }
        }
    }

    /// <summary>
    /// Gets the clock used for agent status times.
    /// </summary>
    public TimeProvider TimeProvider => _timeProvider;

    /// <summary>
    /// Gets a value indicating whether the Island is currently expanded.
    /// </summary>
    public bool IsExpanded
    {
        get
        {
            lock (_gate)
            {
                return _isExpanded;
            }
        }
    }

    /// <summary>
    /// Gets a value indicating whether the Island is hidden because a fullscreen app is active.
    /// </summary>
    public bool IsHiddenForFullscreen
    {
        get
        {
            lock (_gate)
            {
                return _isHiddenForFullscreen;
            }
        }
    }

    /// <summary>
    /// Gets a value indicating whether the Island overlay should remain visible on screen.
    /// Keeps the pill visible when idle unless suppressed by a fullscreen application.
    /// </summary>
    public bool IsVisible => !IsHiddenForFullscreen;

    /// <summary>
    /// Expands the Island overlay.
    /// </summary>
    public void Expand()
    {
        lock (_gate)
        {
            if (_isExpanded)
            {
                return;
            }

            _isExpanded = true;
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Collapses the Island overlay back to the pill state and resets selection to the top-priority activity.
    /// </summary>
    public void Collapse()
    {
        lock (_gate)
        {
            if (!_isExpanded && _selectedActivityId is null)
            {
                return;
            }

            _isExpanded = false;
            _selectedActivityId = null;
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Selects a specific activity by identifier to inspect in the expanded view.
    /// </summary>
    public void SelectActivity(string activityId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(activityId);

        lock (_gate)
        {
            _selectedActivityId = activityId;
            _isExpanded = true;
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Updates fullscreen suppression state.
    /// </summary>
    public void SetFullscreenHidden(bool hidden)
    {
        lock (_gate)
        {
            if (_isHiddenForFullscreen == hidden)
            {
                return;
            }

            _isHiddenForFullscreen = hidden;
            if (hidden)
            {
                _isExpanded = false;
                _selectedActivityId = null;
            }
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _activityHub.ActivitiesChanged -= OnActivitiesChanged;
    }

    private void OnActivitiesChanged(object? sender, EventArgs e)
    {
        var activities = _activityHub.Activities;
        lock (_gate)
        {
            _agentSessions = _agentTracker.Update(activities);
            _agentDailySummary = _agentTracker.DailySummary;

            if (_selectedActivityId is not null &&
                !activities.Any(a => string.Equals(a.Id, _selectedActivityId, StringComparison.OrdinalIgnoreCase)))
            {
                _selectedActivityId = null;
            }
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }
}
