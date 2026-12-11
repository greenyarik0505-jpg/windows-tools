using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using WindowsTools.Modules.Agents.Sqlite;

namespace WindowsTools.Modules.Agents.Antigravity;

/// <summary>
/// Reads live Google Antigravity sessions across standard Windows data paths (<c>%ANTIGRAVITY_HOME%</c>,
/// <c>~/.gemini/antigravity</c>, <c>~/.gemini/antigravity-ide</c>, <c>~/.gemini/antigravity-cli</c>).
/// Queries only metadata columns in <c>conversation_summaries.db</c>; prompt previews and transcripts are never read,
/// and daemon CSRF tokens are never accessed.
/// </summary>
public sealed partial class AntigravityProvider : IAgentProvider
{
    private static readonly TimeSpan _recentWindow = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan _cliActiveWindow = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan _runningStaleWindow = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan _waitingStaleWindow = TimeSpan.FromMinutes(60);
    private static readonly string[] _processFragments = ["antigravity", "language_server", "agy"];
    private static readonly string[] _summaryColumns =
    [
        "conversation_id", "title", "status", "not_fully_idle", "killed",
        "last_modified_time", "workspace_uris", "parent_conversation_id", "source",
    ];

    private readonly Func<IReadOnlyList<string>> _resolveRoots;
    private readonly Func<int, bool> _isPidAlive;
    private readonly Func<bool> _hasAnyProcessAlive;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;

    private IReadOnlyList<AgentSession> _lastKnown = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="AntigravityProvider"/> class using cross-machine Windows discovery.
    /// </summary>
    /// <param name="logger">Logger for read-only diagnostics. Never logs conversation content.</param>
    public AntigravityProvider(ILogger<AntigravityProvider> logger)
        : this(
            logger,
            resolveRoots: () => DiscoverRoots(Environment.GetEnvironmentVariable, GetDefaultRoots()),
            isPidAlive: null,
            hasAnyProcessAlive: null,
            timeProvider: null)
    {
    }

    internal AntigravityProvider(
        ILogger logger,
        IReadOnlyList<string> explicitRoots,
        Func<int, bool>? isPidAlive = null,
        Func<bool>? hasAnyProcessAlive = null,
        TimeProvider? timeProvider = null)
        : this(
            logger,
            () => explicitRoots,
            isPidAlive,
            hasAnyProcessAlive,
            timeProvider)
    {
    }

    private AntigravityProvider(
        ILogger logger,
        Func<IReadOnlyList<string>> resolveRoots,
        Func<int, bool>? isPidAlive,
        Func<bool>? hasAnyProcessAlive,
        TimeProvider? timeProvider)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
        _resolveRoots = resolveRoots;
        _isPidAlive = isPidAlive ?? SqliteReadOnlyDatabase.IsPidAlive;
        _hasAnyProcessAlive = hasAnyProcessAlive ?? (() => SqliteReadOnlyDatabase.HasLiveProcess(_processFragments));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public AgentKind Agent => AgentKind.Antigravity;

    /// <inheritdoc />
    public Task<IReadOnlyList<AgentSession>> GetSessionsAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var existingRoots = _resolveRoots().Where(Directory.Exists).ToList();
        if (existingRoots.Count == 0)
        {
            _lastKnown = [];
            return Task.FromResult<IReadOnlyList<AgentSession>>([]);
        }

        var now = _timeProvider.GetUtcNow();
        var cutoff = now - _recentWindow;

        var merged = new List<AgentSession>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hadFailure = false;

        foreach (var root in existingRoots)
        {
            ct.ThrowIfCancellationRequested();
            if (!IsRootAlive(root))
            {
                continue;
            }

            var dbPath = Path.Combine(root, "conversation_summaries.db");
            if (!File.Exists(dbPath))
            {
                continue;
            }

            try
            {
                foreach (var session in ReadDatabase(dbPath, cutoff, now, ct))
                {
                    if (seenIds.Add(session.SessionId))
                    {
                        merged.Add(session);
                    }
                }
            }
            catch (SqliteException ex)
            {
                hadFailure = true;
                LogDatabaseReadFailed(_logger, ex.SqliteErrorCode, ex);
            }
        }

        if (merged.Count > 0 || !hadFailure)
        {
            _lastKnown = merged;
        }

        return Task.FromResult(_lastKnown);
    }

    internal static IReadOnlyList<string> DiscoverRoots(
        Func<string, string?> getEnv,
        IReadOnlyList<string> defaultRoots)
    {
        var roots = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? path)
        {
            if (!string.IsNullOrWhiteSpace(path) && seen.Add(path))
            {
                roots.Add(path);
            }
        }

        Add(getEnv("ANTIGRAVITY_HOME"));
        foreach (var root in defaultRoots)
        {
            Add(root);
        }

        return roots;
    }

    internal static AgentSessionState MapStatus(string? status, long? notFullyIdle)
    {
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (status.Contains("WAIT", StringComparison.OrdinalIgnoreCase) ||
                status.Contains("PERMISSION", StringComparison.OrdinalIgnoreCase) ||
                status.Contains("APPROV", StringComparison.OrdinalIgnoreCase) ||
                status.Contains("USER_INPUT", StringComparison.OrdinalIgnoreCase))
            {
                return AgentSessionState.WaitingForUser;
            }

            if (status.Contains("RUNNING", StringComparison.OrdinalIgnoreCase) ||
                status.Contains("WORKING", StringComparison.OrdinalIgnoreCase) ||
                status.Contains("CANCELLING", StringComparison.OrdinalIgnoreCase))
            {
                return AgentSessionState.Working;
            }
        }

        return notFullyIdle is > 0 ? AgentSessionState.Working : AgentSessionState.Idle;
    }

    internal static string ParseWorkspacePath(string? workspaceUrisRaw)
    {
        if (string.IsNullOrWhiteSpace(workspaceUrisRaw))
        {
            return string.Empty;
        }

        var trimmed = workspaceUrisRaw.Trim();
        if (trimmed.StartsWith('['))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in doc.RootElement.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.String)
                        {
                            var normalized = SqliteReadOnlyDatabase.NormalizeProjectPath(item.GetString());
                            if (!string.IsNullOrWhiteSpace(normalized))
                            {
                                return normalized;
                            }
                        }
                    }
                }
            }
            catch (JsonException)
            {
                return string.Empty;
            }
        }

        return SqliteReadOnlyDatabase.NormalizeProjectPath(trimmed);
    }

    private static List<string> GetDefaultRoots()
    {
        var roots = new List<string>();
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            roots.Add(Path.Combine(userProfile, ".gemini", "antigravity"));
            roots.Add(Path.Combine(userProfile, ".gemini", "antigravity-ide"));
            roots.Add(Path.Combine(userProfile, ".gemini", "antigravity-cli"));
        }

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            roots.Add(Path.Combine(localAppData, "antigravity"));
        }

        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrWhiteSpace(appData))
        {
            roots.Add(Path.Combine(appData, "Antigravity"));
        }

        return roots;
    }

    private bool IsRootAlive(string root)
    {
        var daemonDir = Path.Combine(root, "daemon");
        if (!Directory.Exists(daemonDir))
        {
            return _hasAnyProcessAlive();
        }

        string[] hubFiles;
        try
        {
            hubFiles = Directory.GetFiles(daemonDir, "hub_*.json");
        }
        catch (IOException)
        {
            return _hasAnyProcessAlive();
        }
        catch (UnauthorizedAccessException)
        {
            return _hasAnyProcessAlive();
        }

        if (hubFiles.Length == 0)
        {
            return _hasAnyProcessAlive();
        }

        foreach (var file in hubFiles)
        {
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var doc = JsonDocument.Parse(stream);
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("pid", out var pidProp) &&
                    pidProp.ValueKind == JsonValueKind.Number &&
                    pidProp.TryGetInt32(out var pid) &&
                    _isPidAlive(pid))
                {
                    return true;
                }
            }
            catch (IOException)
            {
                // Rotating daemon lock file; ignore.
            }
            catch (JsonException)
            {
                // Incomplete daemon lock file; ignore.
            }
        }

        // Hub files exist for this data root, and none of their PIDs are alive anymore.
        return false;
    }

    private static List<AgentSession> ReadDatabase(
        string dbPath,
        DateTimeOffset cutoff,
        DateTimeOffset now,
        CancellationToken ct)
    {
        using var connection = SqliteReadOnlyDatabase.OpenReadOnly(dbPath);
        if (!SqliteReadOnlyDatabase.TableExists(connection, "conversation_summaries"))
        {
            return [];
        }

        var cols = SqliteReadOnlyDatabase.GetColumns(connection, "conversation_summaries");
        if (!cols.Contains("conversation_id"))
        {
            return [];
        }

        // Only metadata columns are queried; preview/raw_summary are intentionally excluded.
        var allowedCols = _summaryColumns.Where(cols.Contains).ToArray();

        var orderBy = cols.Contains("last_modified_time") ? "ORDER BY last_modified_time DESC" : string.Empty;
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {string.Join(", ", allowedCols)} FROM conversation_summaries {orderBy} LIMIT 30";

        var results = new List<AgentSession>();
        using var reader = cmd.ExecuteReader();
        var ordinals = SqliteReadOnlyDatabase.GetOrdinalMap(reader);

        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();

            var id = SqliteReadOnlyDatabase.ReadString(reader, ordinals, "conversation_id");
            if (string.IsNullOrWhiteSpace(id))
            {
                continue;
            }

            if (SqliteReadOnlyDatabase.ReadInt64(reader, ordinals, "killed") is > 0)
            {
                continue;
            }

            var parentId = SqliteReadOnlyDatabase.ReadString(reader, ordinals, "parent_conversation_id");
            if (!string.IsNullOrWhiteSpace(parentId))
            {
                continue;
            }

            var statusRaw = SqliteReadOnlyDatabase.ReadString(reader, ordinals, "status");
            var notFullyIdle = SqliteReadOnlyDatabase.ReadInt64(reader, ordinals, "not_fully_idle");
            var state = MapStatus(statusRaw, notFullyIdle);

            var modified = SqliteReadOnlyDatabase.ParseTimestamp(SqliteReadOnlyDatabase.ReadObject(reader, ordinals, "last_modified_time")) ?? now;
            if (state == AgentSessionState.Idle && modified < cutoff)
            {
                continue;
            }

            // Guard against crashed/abandoned sessions that remained marked RUNNING or WAITING hours/days ago.
            if (state == AgentSessionState.Working && modified < now - _runningStaleWindow)
            {
                continue;
            }

            if (state == AgentSessionState.WaitingForUser && modified < now - _waitingStaleWindow)
            {
                continue;
            }

            // Ephemeral background CLI invocations (e.g. automation bridges) clutter the list with duplicate unnamed entries once done or crashed.
            var source = SqliteReadOnlyDatabase.ReadString(reader, ordinals, "source");
            var isEphemeralCli = source is not null && source.Contains("CLI", StringComparison.OrdinalIgnoreCase);
            if (isEphemeralCli && (state == AgentSessionState.Idle || modified < now - _cliActiveWindow))
            {
                continue;
            }

            var projectPath = ParseWorkspacePath(SqliteReadOnlyDatabase.ReadString(reader, ordinals, "workspace_uris"));
            var rawTitle = SqliteReadOnlyDatabase.ReadString(reader, ordinals, "title");
            var title = !string.IsNullOrWhiteSpace(rawTitle)
                ? rawTitle.Trim()
                : SqliteReadOnlyDatabase.FolderName(projectPath, "Antigravity");

            results.Add(new AgentSession(
                AgentKind.Antigravity,
                id,
                title,
                projectPath,
                state,
                null,
                null,
                default,
                modified,
                modified));
        }

        return results;
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Could not read Antigravity database (SQLite error {ErrorCode}).")]
    private static partial void LogDatabaseReadFailed(ILogger logger, int errorCode, Exception exception);
}
