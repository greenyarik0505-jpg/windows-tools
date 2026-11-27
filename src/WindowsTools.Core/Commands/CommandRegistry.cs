namespace WindowsTools.Core.Commands;

/// <summary>
/// Thread-safe implementation of <see cref="ICommandRegistry"/> with fuzzy search and MRU history.
/// </summary>
public sealed class CommandRegistry : ICommandRegistry
{
    private const int _maxRecentCommands = 12;

    private readonly Lock _gate = new();
    private readonly Dictionary<string, AppCommandDescriptor> _commands = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _recentIds = [];

    /// <inheritdoc />
    public event EventHandler? CommandsChanged;

    /// <inheritdoc />
    public IReadOnlyList<AppCommandDescriptor> Commands
    {
        get
        {
            lock (_gate)
            {
                return _commands.Values
                    .OrderBy(static c => c.Title, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
            }
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<string> RecentCommandIds
    {
        get
        {
            lock (_gate)
            {
                return [.. _recentIds];
            }
        }
    }

    /// <inheritdoc />
    public IDisposable RegisterCommand(AppCommandDescriptor command)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentException.ThrowIfNullOrWhiteSpace(command.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(command.ModuleId);
        ArgumentException.ThrowIfNullOrWhiteSpace(command.Title);
        ArgumentNullException.ThrowIfNull(command.ExecuteAsync);

        lock (_gate)
        {
            if (!_commands.TryAdd(command.Id, command))
            {
                throw new InvalidOperationException($"Command '{command.Id}' is already registered.");
            }
        }

        CommandsChanged?.Invoke(this, EventArgs.Empty);
        return new CommandRegistration(this, command.Id);
    }

    /// <inheritdoc />
    public IReadOnlyList<AppCommandDescriptor> Search(string query)
    {
        List<AppCommandDescriptor> snapshot;
        Dictionary<string, int> recentRanks;

        lock (_gate)
        {
            snapshot = [.. _commands.Values];
            recentRanks = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < _recentIds.Count; i++)
            {
                recentRanks[_recentIds[i]] = i;
            }
        }

        var trimmed = query?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            return snapshot
                .OrderBy(c => recentRanks.TryGetValue(c.Id, out var rank) ? rank : int.MaxValue)
                .ThenBy(static c => c.Title, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        return snapshot
            .Select(c => (Command: c, Score: ScoreMatch(c, trimmed)))
            .Where(static x => x.Score > 0)
            .OrderByDescending(static x => x.Score)
            .ThenBy(x => recentRanks.TryGetValue(x.Command.Id, out var rank) ? rank : int.MaxValue)
            .ThenBy(static x => x.Command.Title, StringComparer.CurrentCultureIgnoreCase)
            .Select(static x => x.Command)
            .ToList();
    }

    /// <inheritdoc />
    public async Task<bool> ExecuteAsync(string commandId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commandId);

        AppCommandDescriptor? command;
        lock (_gate)
        {
            if (!_commands.TryGetValue(commandId, out command))
            {
                return false;
            }

            _recentIds.RemoveAll(id => string.Equals(id, commandId, StringComparison.OrdinalIgnoreCase));
            _recentIds.Insert(0, command.Id);
            if (_recentIds.Count > _maxRecentCommands)
            {
                _recentIds.RemoveAt(_recentIds.Count - 1);
            }
        }

        await command.ExecuteAsync(ct).ConfigureAwait(false);
        CommandsChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    internal static int ScoreMatch(AppCommandDescriptor command, string query)
    {
        var best = FuzzyScore(command.Title, query);
        if (!string.IsNullOrEmpty(command.Subtitle))
        {
            best = Math.Max(best, FuzzyScore(command.Subtitle, query) / 2);
        }

        foreach (var keyword in command.Keywords)
        {
            best = Math.Max(best, FuzzyScore(keyword, query));
        }

        return best;
    }

    private static int FuzzyScore(string candidate, string query)
    {
        if (string.IsNullOrEmpty(candidate) || string.IsNullOrEmpty(query))
        {
            return 0;
        }

        if (candidate.Equals(query, StringComparison.OrdinalIgnoreCase))
        {
            return 1000;
        }

        if (candidate.StartsWith(query, StringComparison.OrdinalIgnoreCase))
        {
            return 700;
        }

        if (candidate.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return 450;
        }

        var qi = 0;
        var consecutive = 0;
        var score = 0;

        for (var ci = 0; ci < candidate.Length && qi < query.Length; ci++)
        {
            if (char.ToUpperInvariant(candidate[ci]) == char.ToUpperInvariant(query[qi]))
            {
                qi++;
                consecutive++;
                score += 10 + (consecutive * 5);
            }
            else
            {
                consecutive = 0;
            }
        }

        return qi == query.Length ? score : 0;
    }

    private void Unregister(string commandId)
    {
        bool removed;
        lock (_gate)
        {
            removed = _commands.Remove(commandId);
        }

        if (removed)
        {
            CommandsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class CommandRegistration(CommandRegistry registry, string commandId) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                registry.Unregister(commandId);
            }
        }
    }
}
