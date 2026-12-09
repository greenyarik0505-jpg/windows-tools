namespace WindowsTools.Core.Activities;

/// <summary>
/// Thread-safe default implementation of <see cref="IActivityHub"/>.
/// </summary>
public sealed class ActivityHub : IActivityHub
{
    private readonly Lock _gate = new();
    private readonly Dictionary<ActivityKey, ActivityEntry> _entries = new();
    private long _sequence;

    /// <inheritdoc />
    public event EventHandler? ActivitiesChanged;

    /// <inheritdoc />
    public IReadOnlyList<ActivityDescriptor> Activities
    {
        get
        {
            lock (_gate)
            {
                return _entries.Values
                    .OrderByDescending(static e => e.Descriptor.Priority)
                    .ThenByDescending(static e => e.Descriptor.State == ActivityState.WaitingForUser)
                    .ThenByDescending(static e => e.Sequence)
                    .Select(static e => e.Descriptor)
                    .ToList();
            }
        }
    }

    /// <inheritdoc />
    public ActivityDescriptor? PrimaryActivity
    {
        get
        {
            lock (_gate)
            {
                ActivityEntry? best = null;
                foreach (var entry in _entries.Values)
                {
                    if (best is null || CompareEntries(entry, best) > 0)
                    {
                        best = entry;
                    }
                }

                return best?.Descriptor;
            }
        }
    }

    /// <inheritdoc />
    public IDisposable Publish(ActivityDescriptor activity)
    {
        var key = ValidateAndCreateKey(activity);
        var token = Guid.NewGuid();

        lock (_gate)
        {
            var seq = ++_sequence;
            _entries[key] = new ActivityEntry(activity, seq, token);
        }

        RaiseActivitiesChanged();
        return new ActivityRegistration(this, key, token);
    }

    /// <inheritdoc />
    public void Update(ActivityDescriptor activity)
    {
        var key = ValidateAndCreateKey(activity);

        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var existing))
            {
                // Preserve ordering when only metadata/progress updates without a priority or state change.
                var seq = existing.Descriptor.Priority == activity.Priority &&
                          existing.Descriptor.State == activity.State
                    ? existing.Sequence
                    : ++_sequence;

                _entries[key] = new ActivityEntry(activity, seq, existing.Token);
            }
            else
            {
                _entries[key] = new ActivityEntry(activity, ++_sequence, Guid.NewGuid());
            }
        }

        RaiseActivitiesChanged();
    }

    /// <inheritdoc />
    public bool TryUpdate(ActivityDescriptor activity)
    {
        var key = ValidateAndCreateKey(activity);

        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var existing))
            {
                return false;
            }

            var seq = existing.Descriptor.Priority == activity.Priority &&
                      existing.Descriptor.State == activity.State
                ? existing.Sequence
                : ++_sequence;

            _entries[key] = new ActivityEntry(activity, seq, existing.Token);
        }

        RaiseActivitiesChanged();
        return true;
    }

    /// <inheritdoc />
    public void Remove(string activityId)
    {
        if (string.IsNullOrWhiteSpace(activityId))
        {
            return;
        }

        var removed = false;
        lock (_gate)
        {
            var keys = _entries.Keys
                .Where(k => string.Equals(k.Id, activityId, StringComparison.OrdinalIgnoreCase))
                .ToList();

            foreach (var key in keys)
            {
                removed |= _entries.Remove(key);
            }
        }

        if (removed)
        {
            RaiseActivitiesChanged();
        }
    }

    /// <inheritdoc />
    public void Remove(string moduleId, string activityId)
    {
        if (string.IsNullOrWhiteSpace(moduleId) || string.IsNullOrWhiteSpace(activityId))
        {
            return;
        }

        bool removed;
        lock (_gate)
        {
            removed = _entries.Remove(new ActivityKey(moduleId, activityId));
        }

        if (removed)
        {
            RaiseActivitiesChanged();
        }
    }

    private void RemoveIfTokenMatches(ActivityKey key, Guid token)
    {
        var removed = false;
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var existing) && existing.Token == token)
            {
                removed = _entries.Remove(key);
            }
        }

        if (removed)
        {
            RaiseActivitiesChanged();
        }
    }

    private void RaiseActivitiesChanged()
    {
        var handlers = ActivitiesChanged;
        if (handlers is null)
        {
            return;
        }

        foreach (var single in handlers.GetInvocationList())
        {
            try
            {
                ((EventHandler)single).Invoke(this, EventArgs.Empty);
            }
            catch (Exception)
            {
                // Isolate subscriber exceptions from the publishing module.
            }
        }
    }

    private static ActivityKey ValidateAndCreateKey(ActivityDescriptor activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        ArgumentException.ThrowIfNullOrWhiteSpace(activity.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(activity.ModuleId);
        ArgumentException.ThrowIfNullOrWhiteSpace(activity.Title);

        return new ActivityKey(activity.ModuleId, activity.Id);
    }

    private static int CompareEntries(ActivityEntry left, ActivityEntry right)
    {
        var priorityCmp = left.Descriptor.Priority.CompareTo(right.Descriptor.Priority);
        if (priorityCmp != 0)
        {
            return priorityCmp;
        }

        var leftWaiting = left.Descriptor.State == ActivityState.WaitingForUser;
        var rightWaiting = right.Descriptor.State == ActivityState.WaitingForUser;
        var waitingCmp = leftWaiting.CompareTo(rightWaiting);
        if (waitingCmp != 0)
        {
            return waitingCmp;
        }

        return left.Sequence.CompareTo(right.Sequence);
    }

    private readonly record struct ActivityKey : IEquatable<ActivityKey>
    {
        public ActivityKey(string moduleId, string id)
        {
            ModuleId = moduleId;
            Id = id;
        }

        public string ModuleId { get; }
        public string Id { get; }

        public bool Equals(ActivityKey other) =>
            string.Equals(ModuleId, other.ModuleId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(Id, other.Id, StringComparison.OrdinalIgnoreCase);

        public override int GetHashCode() =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(ModuleId),
                StringComparer.OrdinalIgnoreCase.GetHashCode(Id));
    }

    private sealed record ActivityEntry(ActivityDescriptor Descriptor, long Sequence, Guid Token);

    private sealed class ActivityRegistration(ActivityHub hub, ActivityKey key, Guid token) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                hub.RemoveIfTokenMatches(key, token);
            }
        }
    }
}
