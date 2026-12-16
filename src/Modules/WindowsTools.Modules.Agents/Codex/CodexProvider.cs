using Microsoft.Extensions.Logging;
using WindowsTools.Modules.Agents.Pricing;

namespace WindowsTools.Modules.Agents.Codex;

/// <summary>
/// Reads live Codex sessions (CLI, IDE extension and desktop app share one Codex home).
/// A thread is live while its Codex process holds the OS lock on <c>thread-writer-locks/&lt;thread id&gt;.lock</c>;
/// metadata comes from the thread's plain-text rollout. See <c>docs/agents/DATA_SOURCES.md</c>.
/// </summary>
public sealed partial class CodexProvider : IAgentProvider, IPlanLimitSource
{
    // Win32 ERROR_LOCK_VIOLATION: the byte range is locked by another process.
    private const int _errorLockViolation = 33;

    // Older Codex builds have no writer locks; a recently written rollout is the best liveness signal there.
    private static readonly TimeSpan _recentRolloutWindow = TimeSpan.FromMinutes(10);

    // How often a live thread without a plain rollout (not written yet, or still compressed) is looked up again.
    private static readonly TimeSpan _missRetryInterval = TimeSpan.FromSeconds(15);

    private readonly string _codexRoot;
    private readonly Func<string, bool> _isLockHeld;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Dictionary<string, CodexRolloutReader> _readers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _misses = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Initializes a new instance of the <see cref="CodexProvider"/> class.
    /// </summary>
    /// <param name="logger">Logger for read diagnostics. Never logs message content.</param>
    /// <param name="codexRoot">Codex home; defaults to <c>CODEX_HOME</c> or <c>%USERPROFILE%\.codex</c>.</param>
    /// <param name="isLockHeld">Checks whether a writer lock file is held; defaults to a non-intrusive OS check.</param>
    /// <param name="time">Clock for the fallback liveness window.</param>
    public CodexProvider(
        ILogger<CodexProvider> logger,
        string? codexRoot = null,
        Func<string, bool>? isLockHeld = null,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
        _codexRoot = codexRoot ?? DefaultRoot;
        _isLockHeld = isLockHeld ?? IsLockHeld;
        _time = time ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public AgentKind Agent => AgentKind.Codex;

    /// <inheritdoc />
    /// <remarks>
    /// Codex writes the account's limits into every rollout with each model response, so the freshest reading of
    /// any live thread (sub-agents included) wins. It is kept after the thread closes.
    /// </remarks>
    public PlanLimits? PlanLimits { get; private set; }

    private static string DefaultRoot
    {
        get
        {
            var custom = Environment.GetEnvironmentVariable("CODEX_HOME");
            return !string.IsNullOrWhiteSpace(custom)
                ? custom
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        }
    }

    private string SessionsDir => Path.Combine(_codexRoot, "sessions");

    /// <inheritdoc />
    public Task<IReadOnlyList<AgentSession>> GetSessionsAsync(CancellationToken ct)
    {
        if (!Directory.Exists(_codexRoot))
        {
            return Task.FromResult<IReadOnlyList<AgentSession>>([]);
        }

        var lockDir = Path.Combine(_codexRoot, "thread-writer-locks");
        var live = Directory.Exists(lockDir) ? LiveFromLocks(lockDir, ct) : LiveFromRecentRollouts(ct);

        var sessions = new List<AgentSession>();
        foreach (var (threadId, knownPath) in live)
        {
            ct.ThrowIfCancellationRequested();
            var reader = GetReader(threadId, knownPath);
            if (reader is null)
            {
                continue;
            }

            try
            {
                reader.ReadNewLines();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Codex may compress or move the rollout between polls; look it up again next time.
                LogRolloutReadFailed(_logger, threadId, ex);
                _readers.Remove(threadId);
                continue;
            }

            if (reader.RateLimits is [var first, ..] limits
                && (PlanLimits is not { Windows: [var known, ..] } || first.ObservedAt > known.ObservedAt))
            {
                PlanLimits = new PlanLimits(AgentKind.Codex, limits);
            }

            if (!reader.IsSubagent)
            {
                sessions.Add(BuildSession(threadId, reader));
            }
        }

        var liveIds = new HashSet<string>(live.Select(l => l.ThreadId), StringComparer.OrdinalIgnoreCase);
        foreach (var stale in _readers.Keys.Where(k => !liveIds.Contains(k)).ToList())
        {
            _readers.Remove(stale);
        }

        foreach (var stale in _misses.Keys.Where(k => !liveIds.Contains(k)).ToList())
        {
            _misses.Remove(stale);
        }

        return Task.FromResult<IReadOnlyList<AgentSession>>(sessions);
    }

    /// <summary>
    /// Returns <c>true</c> when another process holds a lock on the file. Reading a locked range fails with
    /// <c>ERROR_LOCK_VIOLATION</c>; unlike taking the lock ourselves, a read can never make Codex fail to start a thread.
    /// </summary>
    internal static bool IsLockHeld(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0);
            Span<byte> probe = stackalloc byte[1];
            _ = stream.Read(probe);
            return false;
        }
        catch (IOException ex) when ((ex.HResult & 0xFFFF) == _errorLockViolation)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Extracts the thread id from <c>rollout-YYYY-MM-DDThh-mm-ss-&lt;id&gt;[_&lt;rollout id&gt;].jsonl</c>.</summary>
    internal static string? ThreadIdFromRolloutName(string fileName)
    {
        const string prefix = "rollout-";
        const string suffix = ".jsonl";
        const int timestampLength = 19;
        if (!fileName.StartsWith(prefix, StringComparison.Ordinal)
            || !fileName.EndsWith(suffix, StringComparison.Ordinal)
            || fileName.Length <= prefix.Length + timestampLength + 1 + suffix.Length)
        {
            return null;
        }

        var ids = fileName[(prefix.Length + timestampLength + 1)..^suffix.Length];
        var separator = ids.IndexOf('_', StringComparison.Ordinal);
        return separator < 0 ? ids : ids[..separator];
    }

    private List<(string ThreadId, string? Path)> LiveFromLocks(string lockDir, CancellationToken ct)
    {
        var live = new List<(string, string?)>();
        foreach (var file in Directory.EnumerateFiles(lockDir, "*.lock"))
        {
            ct.ThrowIfCancellationRequested();
            var threadId = Path.GetFileNameWithoutExtension(file);

            // ".coordination.lock" is Codex's own mutex, not a thread.
            if (threadId.StartsWith('.') || !_isLockHeld(file))
            {
                continue;
            }

            live.Add((threadId, null));
        }

        return live;
    }

    private List<(string ThreadId, string? Path)> LiveFromRecentRollouts(CancellationToken ct)
    {
        var live = new List<(string, string?)>();
        if (!Directory.Exists(SessionsDir))
        {
            return live;
        }

        var cutoff = _time.GetUtcNow() - _recentRolloutWindow;

        // Day folders sort by name; a session started before midnight keeps writing to yesterday's folder.
        var days = Directory.EnumerateDirectories(SessionsDir)
            .SelectMany(Directory.EnumerateDirectories)
            .SelectMany(Directory.EnumerateDirectories)
            .OrderDescending(StringComparer.Ordinal)
            .Take(2);
        foreach (var day in days)
        {
            foreach (var file in Directory.EnumerateFiles(day, "rollout-*.jsonl"))
            {
                ct.ThrowIfCancellationRequested();
                var threadId = ThreadIdFromRolloutName(Path.GetFileName(file));
                if (threadId is not null && File.GetLastWriteTimeUtc(file) >= cutoff.UtcDateTime)
                {
                    live.Add((threadId, file));
                }
            }
        }

        return live;
    }

    private CodexRolloutReader? GetReader(string threadId, string? knownPath)
    {
        if (_readers.TryGetValue(threadId, out var cached))
        {
            return cached;
        }

        var now = _time.GetUtcNow();
        if (knownPath is null && _misses.TryGetValue(threadId, out var lastMiss) && now - lastMiss < _missRetryInterval)
        {
            return null;
        }

        var path = knownPath ?? FindRollout(threadId);
        if (path is null)
        {
            // Codex creates the rollout lazily and compresses idle ones; there is nothing to read yet.
            _misses[threadId] = now;
            return null;
        }

        _misses.Remove(threadId);
        var reader = new CodexRolloutReader(path);
        _readers[threadId] = reader;
        return reader;
    }

    private string? FindRollout(string threadId)
    {
        if (!Directory.Exists(SessionsDir))
        {
            return null;
        }

        // Resumed threads append to their original day folder, so search them all. Compressed ".jsonl.zst"
        // files are skipped: Codex decompresses a rollout back to ".jsonl" before it appends to it.
        return Directory.EnumerateFiles(SessionsDir, $"rollout-*{threadId}*.jsonl", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".jsonl", StringComparison.Ordinal)
                && string.Equals(ThreadIdFromRolloutName(Path.GetFileName(f)), threadId, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
    }

    private static AgentSession BuildSession(string threadId, CodexRolloutReader reader)
    {
        var state = reader.IsWorking ? AgentSessionState.Working : AgentSessionState.Idle;
        var cwd = reader.Cwd ?? string.Empty;
        DateTimeOffset written;
        try
        {
            written = new DateTimeOffset(File.GetLastWriteTimeUtc(reader.Path), TimeSpan.Zero);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            written = DateTimeOffset.UnixEpoch;
        }

        var updated = reader.LastEventAt is { } last && last > written ? last : written;
        return new AgentSession(
            AgentKind.Codex,
            threadId,
            FolderName(cwd),
            cwd,
            state,
            state == AgentSessionState.Working ? reader.PendingTool : null,
            reader.Model,
            reader.Tokens,
            reader.StartedAt ?? updated,
            updated)
        {
            EstimatedCostUsd = ModelPrices.Estimate(reader.Model, reader.Tokens),
        };
    }

    private static string FolderName(string cwd)
    {
        var trimmed = cwd.TrimEnd('\\', '/');
        var name = Path.GetFileName(trimmed);
        return !string.IsNullOrEmpty(name) ? name
            : !string.IsNullOrEmpty(trimmed) ? trimmed
            : "Codex";
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Could not read rollout for Codex thread {ThreadId}.")]
    private static partial void LogRolloutReadFailed(ILogger logger, string threadId, Exception exception);
}
