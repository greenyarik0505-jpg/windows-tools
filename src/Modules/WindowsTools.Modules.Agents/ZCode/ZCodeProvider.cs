using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using WindowsTools.Modules.Agents.Sqlite;

namespace WindowsTools.Modules.Agents.ZCode;

/// <summary>
/// Reads live Z.ai ZCode sessions across standard Windows paths (<c>%ZCODE_DATA_DIR%</c>,
/// <c>%ZCODE_DATA_BASE_DIR%</c>, configured <c>dataBaseDir</c> in ZCode settings, <c>~/.zcode</c>,
/// <c>%APPDATA%\ZCode</c>, and <c>%LOCALAPPDATA%\ZCode</c>). Tolerates both CLI (<c>cli/db/db.sqlite</c>)
/// and Desktop v2 (<c>v2/tasks-index.sqlite</c>) schemas.
/// </summary>
public sealed partial class ZCodeProvider : IAgentProvider
{
    private static readonly TimeSpan _recentWindow = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan _runningStaleWindow = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan _waitingStaleWindow = TimeSpan.FromMinutes(60);
    private static readonly string[] _processFragments = ["zcode"];
    private static readonly string[] _configKeys = ["dataBaseDir", "dataStoragePath", "dataDir"];
    private static readonly string[] _sessionTables = ["session", "sessions", "tasks", "task_index"];
    private static readonly string[] _sessionColumns =
    [
        "id", "session_id", "directory", "cwd", "workspace",
        "title", "custom_title", "summary_title", "status",
        "time_created", "created_at", "time_updated", "updated_at", "last_activity_at",
        "archived", "time_archived",
    ];
    private static readonly string[] _orderColumns = ["time_updated", "updated_at", "last_activity_at", "time_created", "created_at"];

    private readonly Func<IReadOnlyList<string>> _resolveRoots;
    private readonly Func<bool> _isAgentRunning;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;

    private IReadOnlyList<AgentSession> _lastKnown = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="ZCodeProvider"/> class using cross-machine Windows discovery.
    /// </summary>
    /// <param name="logger">Logger for read-only diagnostics. Never logs conversation content.</param>
    public ZCodeProvider(ILogger<ZCodeProvider> logger)
        : this(
            logger,
            resolveRoots: () => DiscoverRoots(
                Environment.GetEnvironmentVariable,
                GetDefaultRoots(),
                GetDefaultConfigPaths()),
            isAgentRunning: null,
            timeProvider: null)
    {
    }

    internal ZCodeProvider(
        ILogger logger,
        IReadOnlyList<string> explicitRoots,
        Func<bool>? isAgentRunning = null,
        TimeProvider? timeProvider = null)
        : this(
            logger,
            () => explicitRoots,
            isAgentRunning,
            timeProvider)
    {
    }

    private ZCodeProvider(
        ILogger logger,
        Func<IReadOnlyList<string>> resolveRoots,
        Func<bool>? isAgentRunning,
        TimeProvider? timeProvider)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
        _resolveRoots = resolveRoots;
        _isAgentRunning = isAgentRunning ?? (() => SqliteReadOnlyDatabase.HasLiveProcess(_processFragments));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public AgentKind Agent => AgentKind.ZCode;

    /// <inheritdoc />
    public Task<IReadOnlyList<AgentSession>> GetSessionsAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (!_isAgentRunning())
        {
            _lastKnown = [];
            return Task.FromResult<IReadOnlyList<AgentSession>>([]);
        }

        var dbPaths = ResolveCandidateDatabases(_resolveRoots());
        if (dbPaths.Count == 0)
        {
            _lastKnown = [];
            return Task.FromResult<IReadOnlyList<AgentSession>>([]);
        }

        var now = _timeProvider.GetUtcNow();
        var cutoff = now - _recentWindow;

        var merged = new List<AgentSession>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hadFailure = false;

        foreach (var dbPath in dbPaths)
        {
            ct.ThrowIfCancellationRequested();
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
        IReadOnlyList<string> defaultRoots,
        IReadOnlyList<string> configPaths)
    {
        var roots = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? path)
        {
            if (!string.IsNullOrWhiteSpace(path))
            {
                var trimmed = path.Trim();
                if (seen.Add(trimmed))
                {
                    roots.Add(trimmed);
                }
            }
        }

        Add(getEnv("ZCODE_DATA_DIR"));
        Add(getEnv("ZCODE_DATA_BASE_DIR"));

        foreach (var configPath in configPaths)
        {
            Add(TryReadConfiguredDataDir(configPath));
        }

        foreach (var root in defaultRoots)
        {
            Add(root);
        }

        return roots;
    }

    internal static AgentSessionState MapStatus(string? status, bool hasActiveTool)
    {
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (status.Contains("WAIT", StringComparison.OrdinalIgnoreCase) ||
                status.Contains("PERMISSION", StringComparison.OrdinalIgnoreCase) ||
                status.Contains("APPROV", StringComparison.OrdinalIgnoreCase) ||
                status.Contains("INPUT", StringComparison.OrdinalIgnoreCase) ||
                status.Contains("PAUSED", StringComparison.OrdinalIgnoreCase))
            {
                return AgentSessionState.WaitingForUser;
            }

            if (status.Contains("RUN", StringComparison.OrdinalIgnoreCase) ||
                status.Contains("WORK", StringComparison.OrdinalIgnoreCase) ||
                status.Contains("PROGRESS", StringComparison.OrdinalIgnoreCase) ||
                status.Contains("EXECUT", StringComparison.OrdinalIgnoreCase) ||
                status.Contains("STREAM", StringComparison.OrdinalIgnoreCase) ||
                status.Contains("ACTIVE", StringComparison.OrdinalIgnoreCase))
            {
                return AgentSessionState.Working;
            }
        }

        return hasActiveTool ? AgentSessionState.Working : AgentSessionState.Idle;
    }

    private static List<string> ResolveCandidateDatabases(IReadOnlyList<string> roots)
    {
        var dbPaths = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddIfExists(string candidate)
        {
            if (seen.Add(candidate) && File.Exists(candidate))
            {
                dbPaths.Add(candidate);
            }
        }

        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            AddIfExists(Path.Combine(root, "cli", "db", "db.sqlite"));
            AddIfExists(Path.Combine(root, "db.sqlite"));
            AddIfExists(Path.Combine(root, "v2", "tasks-index.sqlite"));
        }

        return dbPaths;
    }

    private static string? TryReadConfiguredDataDir(string configPath)
    {
        if (!File.Exists(configPath))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(configPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var doc = JsonDocument.Parse(stream);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            foreach (var key in _configKeys)
            {
                if (doc.RootElement.TryGetProperty(key, out var prop) && prop.ValueKind == JsonValueKind.String)
                {
                    var value = prop.GetString();
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        return value;
                    }
                }
            }

            return null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static List<string> GetDefaultRoots()
    {
        var roots = new List<string>();
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            roots.Add(Path.Combine(userProfile, ".zcode"));
        }

        if (!string.IsNullOrWhiteSpace(appData))
        {
            roots.Add(Path.Combine(appData, "ZCode"));
        }

        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            roots.Add(Path.Combine(localAppData, "ZCode"));
        }

        return roots;
    }

    private static List<string> GetDefaultConfigPaths()
    {
        var paths = new List<string>();
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            paths.Add(Path.Combine(userProfile, ".zcode", "cli", "config.json"));
            paths.Add(Path.Combine(userProfile, ".zai.json"));
        }

        if (!string.IsNullOrWhiteSpace(appData))
        {
            paths.Add(Path.Combine(appData, "ZCode", "config.json"));
            paths.Add(Path.Combine(appData, "ZCode", "settings.json"));
            paths.Add(Path.Combine(appData, "zai", "config.json"));
        }

        return paths;
    }

    private static List<AgentSession> ReadDatabase(
        string dbPath,
        DateTimeOffset cutoff,
        DateTimeOffset now,
        CancellationToken ct)
    {
        using var connection = SqliteReadOnlyDatabase.OpenReadOnly(dbPath);
        var tableName = _sessionTables
            .FirstOrDefault(t => SqliteReadOnlyDatabase.TableExists(connection, t));

        if (tableName is null)
        {
            return [];
        }

        var cols = SqliteReadOnlyDatabase.GetColumns(connection, tableName);
        var idCol = cols.Contains("session_id") ? "session_id" : cols.Contains("id") ? "id" : null;
        if (idCol is null)
        {
            return [];
        }

        var selectCols = _sessionColumns.Where(cols.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        var orderCol = _orderColumns.FirstOrDefault(cols.Contains);
        var orderBy = orderCol is not null ? $"ORDER BY {orderCol} DESC" : string.Empty;

        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {string.Join(", ", selectCols)} FROM {tableName} {orderBy} LIMIT 30";

        var usageBySession = ReadUsageTotals(connection);
        var hasToolUsage = SqliteReadOnlyDatabase.TableExists(connection, "tool_usage");

        var results = new List<AgentSession>();
        using var reader = cmd.ExecuteReader();
        var ordinals = SqliteReadOnlyDatabase.GetOrdinalMap(reader);

        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();

            var id = SqliteReadOnlyDatabase.ReadString(reader, ordinals, idCol);
            if (string.IsNullOrWhiteSpace(id))
            {
                continue;
            }

            if (SqliteReadOnlyDatabase.ReadInt64(reader, ordinals, "archived") is > 0 ||
                SqliteReadOnlyDatabase.ReadObject(reader, ordinals, "time_archived") is not null)
            {
                continue;
            }

            var created = SqliteReadOnlyDatabase.ParseTimestamp(
                    SqliteReadOnlyDatabase.ReadObject(reader, ordinals, "time_created") ??
                    SqliteReadOnlyDatabase.ReadObject(reader, ordinals, "created_at"))
                ?? now;

            var updated = SqliteReadOnlyDatabase.ParseTimestamp(
                    SqliteReadOnlyDatabase.ReadObject(reader, ordinals, "time_updated") ??
                    SqliteReadOnlyDatabase.ReadObject(reader, ordinals, "updated_at") ??
                    SqliteReadOnlyDatabase.ReadObject(reader, ordinals, "last_activity_at"))
                ?? created;

            var activeTool = hasToolUsage ? ReadActiveTool(connection, id) : null;
            var statusRaw = SqliteReadOnlyDatabase.ReadString(reader, ordinals, "status");
            var state = MapStatus(statusRaw, !string.IsNullOrWhiteSpace(activeTool));

            if ((state == AgentSessionState.Idle && updated < cutoff) ||
                (state == AgentSessionState.Working && updated < now - _runningStaleWindow) ||
                (state == AgentSessionState.WaitingForUser && updated < now - _waitingStaleWindow))
            {
                continue;
            }

            var projectPath = SqliteReadOnlyDatabase.NormalizeProjectPath(
                SqliteReadOnlyDatabase.ReadString(reader, ordinals, "directory") ??
                SqliteReadOnlyDatabase.ReadString(reader, ordinals, "cwd") ??
                SqliteReadOnlyDatabase.ReadString(reader, ordinals, "workspace"));

            var explicitTitle =
                SqliteReadOnlyDatabase.ReadString(reader, ordinals, "custom_title") ??
                SqliteReadOnlyDatabase.ReadString(reader, ordinals, "title") ??
                SqliteReadOnlyDatabase.ReadString(reader, ordinals, "summary_title");

            var title = !string.IsNullOrWhiteSpace(explicitTitle)
                ? explicitTitle.Trim()
                : SqliteReadOnlyDatabase.FolderName(projectPath, "ZCode");

            usageBySession.TryGetValue(id, out var usage);

            results.Add(new AgentSession(
                AgentKind.ZCode,
                id,
                title,
                projectPath,
                state,
                state == AgentSessionState.Working ? activeTool : null,
                usage.Model,
                usage.Tokens,
                created,
                updated));
        }

        return results;
    }

    private static Dictionary<string, (TokenUsage Tokens, string? Model)> ReadUsageTotals(SqliteConnection connection)
    {
        var map = new Dictionary<string, (TokenUsage, string?)>(StringComparer.OrdinalIgnoreCase);
        if (!SqliteReadOnlyDatabase.TableExists(connection, "model_usage"))
        {
            return map;
        }

        try
        {
            var cols = SqliteReadOnlyDatabase.GetColumns(connection, "model_usage");
            if (!cols.Contains("session_id"))
            {
                return map;
            }

            var sumInput = cols.Contains("input_tokens") ? "COALESCE(SUM(input_tokens), 0)" : "0";
            var sumOutput = cols.Contains("output_tokens") ? "COALESCE(SUM(output_tokens), 0)" : "0";
            var sumReasoning = cols.Contains("reasoning_tokens") ? "COALESCE(SUM(reasoning_tokens), 0)" : "0";
            var sumCacheCreate = cols.Contains("cache_creation_input_tokens") ? "COALESCE(SUM(cache_creation_input_tokens), 0)" : "0";
            var sumCacheRead = cols.Contains("cache_read_input_tokens") ? "COALESCE(SUM(cache_read_input_tokens), 0)" : "0";
            var modelCol = cols.Contains("model_id") ? "MAX(model_id)" : "NULL";

            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"""
                SELECT
                    session_id,
                    {sumInput} AS inp,
                    ({sumOutput} + {sumReasoning}) AS outp,
                    {sumCacheCreate} AS ccreate,
                    {sumCacheRead} AS cread,
                    {modelCol} AS model_id
                FROM model_usage
                GROUP BY session_id
                """;

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                if (reader.IsDBNull(0))
                {
                    continue;
                }

                var sid = reader.GetString(0);
                var tokens = new TokenUsage(
                    reader.IsDBNull(1) ? 0 : reader.GetInt64(1),
                    reader.IsDBNull(2) ? 0 : reader.GetInt64(2),
                    reader.IsDBNull(3) ? 0 : reader.GetInt64(3),
                    reader.IsDBNull(4) ? 0 : reader.GetInt64(4));
                var model = reader.IsDBNull(5) ? null : reader.GetString(5);
                map[sid] = (tokens, model);
            }
        }
        catch (SqliteException)
        {
            // Schema mismatch on model_usage; continue without token breakdown.
        }

        return map;
    }

    private static string? ReadActiveTool(SqliteConnection connection, string sessionId)
    {
        try
        {
            var cols = SqliteReadOnlyDatabase.GetColumns(connection, "tool_usage");
            if (!cols.Contains("session_id") || !cols.Contains("tool_name"))
            {
                return null;
            }

            var filter = cols.Contains("completed_at")
                ? "AND completed_at IS NULL"
                : cols.Contains("status")
                    ? "AND LOWER(status) IN ('running', 'pending', 'in_progress')"
                    : null;

            if (filter is null)
            {
                return null;
            }

            var orderBy = cols.Contains("started_at") ? "ORDER BY started_at DESC" : string.Empty;
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"SELECT tool_name FROM tool_usage WHERE session_id = $sid {filter} {orderBy} LIMIT 1";
            cmd.Parameters.AddWithValue("$sid", sessionId);
            var tool = cmd.ExecuteScalar() as string;
            return string.IsNullOrWhiteSpace(tool) ? null : tool;
        }
        catch (SqliteException)
        {
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Could not read ZCode database (SQLite error {ErrorCode}).")]
    private static partial void LogDatabaseReadFailed(ILogger logger, int errorCode, Exception exception);
}
