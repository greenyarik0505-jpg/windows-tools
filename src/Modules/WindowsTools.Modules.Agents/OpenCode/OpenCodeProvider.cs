using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using WindowsTools.Modules.Agents.Sqlite;

namespace WindowsTools.Modules.Agents.OpenCode;

/// <summary>
/// Reads live OpenCode sessions from the local SQLite database (<c>opencode.db</c>) or legacy JSON storage
/// across all standard Windows installation paths. Only metadata columns are queried; conversation content and
/// authentication tables (<c>account</c>, <c>credential</c>, <c>control_account</c>) are never opened.
/// </summary>
public sealed partial class OpenCodeProvider : IAgentProvider
{
    private static readonly TimeSpan _recentWindow = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan _runningStaleWindow = TimeSpan.FromMinutes(10);
    private static readonly string[] _processFragments = ["opencode"];
    private static readonly string[] _sessionColumns =
    [
        "id", "parent_id", "directory", "model", "tokens_input", "tokens_output",
        "tokens_reasoning", "tokens_cache_read", "tokens_cache_write",
        "time_created", "time_updated", "time_compacting", "time_archived",
    ];

    private readonly Func<IReadOnlyList<string>> _resolveDbPaths;
    private readonly Func<IReadOnlyList<string>> _resolveLegacyStorageDirs;
    private readonly Func<bool> _isAgentRunning;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;

    private IReadOnlyList<AgentSession> _lastKnown = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="OpenCodeProvider"/> class using standard cross-machine Windows discovery.
    /// </summary>
    /// <param name="logger">Logger for read-only diagnostics. Never logs message content.</param>
    public OpenCodeProvider(ILogger<OpenCodeProvider> logger)
        : this(
            logger,
            resolveDbPaths: () => DiscoverDatabasePaths(Environment.GetEnvironmentVariable, GetDefaultDataRoots()),
            resolveLegacyStorageDirs: () => DiscoverLegacyStorageDirs(Environment.GetEnvironmentVariable, GetDefaultDataRoots()),
            isAgentRunning: null,
            timeProvider: null)
    {
    }

    internal OpenCodeProvider(
        ILogger logger,
        IReadOnlyList<string> explicitDatabasePaths,
        IReadOnlyList<string>? explicitLegacyStorageDirs = null,
        Func<bool>? isAgentRunning = null,
        TimeProvider? timeProvider = null)
        : this(
            logger,
            () => explicitDatabasePaths,
            () => explicitLegacyStorageDirs ?? [],
            isAgentRunning,
            timeProvider)
    {
    }

    private OpenCodeProvider(
        ILogger logger,
        Func<IReadOnlyList<string>> resolveDbPaths,
        Func<IReadOnlyList<string>> resolveLegacyStorageDirs,
        Func<bool>? isAgentRunning,
        TimeProvider? timeProvider)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
        _resolveDbPaths = resolveDbPaths;
        _resolveLegacyStorageDirs = resolveLegacyStorageDirs;
        _isAgentRunning = isAgentRunning ?? (() => SqliteReadOnlyDatabase.HasLiveProcess(_processFragments));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public AgentKind Agent => AgentKind.OpenCode;

    /// <inheritdoc />
    public Task<IReadOnlyList<AgentSession>> GetSessionsAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (!_isAgentRunning())
        {
            _lastKnown = [];
            return Task.FromResult<IReadOnlyList<AgentSession>>([]);
        }

        var now = _timeProvider.GetUtcNow();
        var cutoff = now - _recentWindow;

        var dbPaths = _resolveDbPaths().Where(File.Exists).ToList();
        if (dbPaths.Count > 0)
        {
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

        var legacySessions = ReadLegacyJsonSessions(cutoff, now, ct);
        _lastKnown = legacySessions;
        return Task.FromResult(_lastKnown);
    }

    internal static IReadOnlyList<string> DiscoverDatabasePaths(
        Func<string, string?> getEnv,
        IReadOnlyList<string> defaultRoots)
    {
        var candidates = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? path)
        {
            if (!string.IsNullOrWhiteSpace(path) && seen.Add(path))
            {
                candidates.Add(path);
            }
        }

        var openCodeData = getEnv("OPENCODE_DATA");
        if (!string.IsNullOrWhiteSpace(openCodeData))
        {
            Add(Path.Combine(openCodeData, "opencode.db"));
            Add(Path.Combine(openCodeData, "opencode", "opencode.db"));
        }

        var xdgData = getEnv("XDG_DATA_HOME");
        if (!string.IsNullOrWhiteSpace(xdgData))
        {
            Add(Path.Combine(xdgData, "opencode", "opencode.db"));
        }

        foreach (var root in defaultRoots)
        {
            Add(Path.Combine(root, "opencode.db"));
        }

        return candidates;
    }

    internal static IReadOnlyList<string> DiscoverLegacyStorageDirs(
        Func<string, string?> getEnv,
        IReadOnlyList<string> defaultRoots)
    {
        var dirs = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddRoot(string? root)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                return;
            }

            var storage = Path.Combine(root, "storage", "session");
            if (seen.Add(storage))
            {
                dirs.Add(storage);
            }
        }

        AddRoot(getEnv("OPENCODE_DATA"));
        var xdgData = getEnv("XDG_DATA_HOME");
        if (!string.IsNullOrWhiteSpace(xdgData))
        {
            AddRoot(Path.Combine(xdgData, "opencode"));
        }

        foreach (var root in defaultRoots)
        {
            AddRoot(root);
        }

        return dirs;
    }

    internal static string? ParseModelName(string? rawModel)
    {
        if (string.IsNullOrWhiteSpace(rawModel))
        {
            return null;
        }

        var trimmed = rawModel.Trim();
        if (trimmed.StartsWith('{'))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    var id = doc.RootElement.TryGetProperty("id", out var idProp) && idProp.ValueKind == JsonValueKind.String
                        ? idProp.GetString()
                        : null;
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        return TrimProviderPrefix(id);
                    }
                }
            }
            catch (JsonException)
            {
                return null;
            }
        }

        return TrimProviderPrefix(trimmed);
    }

    private static string TrimProviderPrefix(string modelId)
    {
        var slash = modelId.LastIndexOf('/');
        return slash >= 0 && slash + 1 < modelId.Length
            ? modelId[(slash + 1)..]
            : modelId;
    }

    private static List<string> GetDefaultDataRoots()
    {
        var roots = new List<string>();
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            roots.Add(Path.Combine(userProfile, ".local", "share", "opencode"));
        }

        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            roots.Add(Path.Combine(localAppData, "opencode"));
        }

        if (!string.IsNullOrWhiteSpace(appData))
        {
            roots.Add(Path.Combine(appData, "opencode"));
            roots.Add(Path.Combine(appData, "ai.opencode.desktop", "opencode"));
        }

        return roots;
    }

    private static List<AgentSession> ReadDatabase(
        string dbPath,
        DateTimeOffset cutoff,
        DateTimeOffset now,
        CancellationToken ct)
    {
        using var connection = SqliteReadOnlyDatabase.OpenReadOnly(dbPath);
        var tableName = SqliteReadOnlyDatabase.TableExists(connection, "session_v2")
            ? "session_v2"
            : SqliteReadOnlyDatabase.TableExists(connection, "session")
                ? "session"
                : null;

        if (tableName is null)
        {
            return [];
        }

        var cols = SqliteReadOnlyDatabase.GetColumns(connection, tableName);
        if (!cols.Contains("id"))
        {
            return [];
        }

        var allowedCols = _sessionColumns.Where(cols.Contains).ToArray();

        var orderBy = cols.Contains("time_updated") ? "ORDER BY time_updated DESC" : string.Empty;
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT {string.Join(", ", allowedCols)} FROM {tableName} {orderBy} LIMIT 30";

        var partTable = SqliteReadOnlyDatabase.TableExists(connection, "session_part")
            ? "session_part"
            : SqliteReadOnlyDatabase.TableExists(connection, "part")
                ? "part"
                : null;

        var results = new List<AgentSession>();
        using var reader = cmd.ExecuteReader();
        var ordinals = SqliteReadOnlyDatabase.GetOrdinalMap(reader);

        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();

            var id = SqliteReadOnlyDatabase.ReadString(reader, ordinals, "id");
            if (string.IsNullOrWhiteSpace(id))
            {
                continue;
            }

            var parentId = SqliteReadOnlyDatabase.ReadString(reader, ordinals, "parent_id");
            if (!string.IsNullOrWhiteSpace(parentId))
            {
                continue;
            }

            if (SqliteReadOnlyDatabase.ReadObject(reader, ordinals, "time_archived") is not null)
            {
                continue;
            }

            var created = SqliteReadOnlyDatabase.ParseTimestamp(SqliteReadOnlyDatabase.ReadObject(reader, ordinals, "time_created")) ?? now;
            var updated = SqliteReadOnlyDatabase.ParseTimestamp(SqliteReadOnlyDatabase.ReadObject(reader, ordinals, "time_updated")) ?? created;
            var isCompacting = SqliteReadOnlyDatabase.ReadObject(reader, ordinals, "time_compacting") is not null;

            var runningTool = partTable is not null ? ReadRunningTool(connection, partTable, id) : null;
            var state = isCompacting || !string.IsNullOrWhiteSpace(runningTool)
                ? AgentSessionState.Working
                : AgentSessionState.Idle;

            if ((state == AgentSessionState.Idle && updated < cutoff) ||
                (state == AgentSessionState.Working && updated < now - _runningStaleWindow))
            {
                continue;
            }

            var dir = SqliteReadOnlyDatabase.NormalizeProjectPath(SqliteReadOnlyDatabase.ReadString(reader, ordinals, "directory"));
            var title = SqliteReadOnlyDatabase.FolderName(dir, "OpenCode");
            var model = ParseModelName(SqliteReadOnlyDatabase.ReadString(reader, ordinals, "model"));

            var input = SqliteReadOnlyDatabase.ReadInt64(reader, ordinals, "tokens_input") ?? 0;
            var output = (SqliteReadOnlyDatabase.ReadInt64(reader, ordinals, "tokens_output") ?? 0)
                + (SqliteReadOnlyDatabase.ReadInt64(reader, ordinals, "tokens_reasoning") ?? 0);
            var cacheCreate = SqliteReadOnlyDatabase.ReadInt64(reader, ordinals, "tokens_cache_write") ?? 0;
            var cacheRead = SqliteReadOnlyDatabase.ReadInt64(reader, ordinals, "tokens_cache_read") ?? 0;

            results.Add(new AgentSession(
                AgentKind.OpenCode,
                id,
                title,
                dir,
                state,
                runningTool,
                model,
                new TokenUsage(input, output, cacheCreate, cacheRead),
                created,
                updated));
        }

        return results;
    }

    private static string? ReadRunningTool(SqliteConnection connection, string partTable, string sessionId)
    {
        try
        {
            var partCols = SqliteReadOnlyDatabase.GetColumns(connection, partTable);
            if (!partCols.Contains("session_id") || !partCols.Contains("data"))
            {
                return null;
            }

            var orderBy = partCols.Contains("time_created") ? "ORDER BY time_created DESC" : string.Empty;
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"""
                SELECT
                    COALESCE(json_extract(data, '$.tool'), json_extract(data, '$.name')) AS tool_name
                FROM {partTable}
                WHERE session_id = $sid
                  AND json_extract(data, '$.type') = 'tool'
                  AND json_extract(data, '$.state.status') IN ('running', 'streaming', 'pending')
                {orderBy}
                LIMIT 1
                """;
            cmd.Parameters.AddWithValue("$sid", sessionId);
            var tool = cmd.ExecuteScalar() as string;
            return string.IsNullOrWhiteSpace(tool) ? null : tool;
        }
        catch (SqliteException)
        {
            return null;
        }
    }

    private List<AgentSession> ReadLegacyJsonSessions(DateTimeOffset cutoff, DateTimeOffset now, CancellationToken ct)
    {
        var results = new List<AgentSession>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var sessionRoot in _resolveLegacyStorageDirs())
        {
            if (!Directory.Exists(sessionRoot))
            {
                continue;
            }

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(sessionRoot, "ses_*.json", SearchOption.AllDirectories);
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in files.Take(40))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var info = new FileInfo(file);
                    var modified = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);
                    if (modified < cutoff)
                    {
                        continue;
                    }

                    using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var doc = JsonDocument.Parse(stream);
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var id = GetJsonString(root, "id");
                    if (string.IsNullOrWhiteSpace(id) || !seen.Add(id))
                    {
                        continue;
                    }

                    var dir = SqliteReadOnlyDatabase.NormalizeProjectPath(GetJsonString(root, "directory"));
                    results.Add(new AgentSession(
                        AgentKind.OpenCode,
                        id,
                        SqliteReadOnlyDatabase.FolderName(dir, "OpenCode"),
                        dir,
                        AgentSessionState.Idle,
                        null,
                        null,
                        default,
                        modified,
                        modified));
                }
                catch (IOException)
                {
                    // File is rotating; ignore this tick.
                }
                catch (JsonException)
                {
                    // Legacy file partially written; ignore this tick.
                }
            }
        }

        return results;
    }

    private static string? GetJsonString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    [LoggerMessage(Level = LogLevel.Debug, Message = "Could not read OpenCode database (SQLite error {ErrorCode}).")]
    private static partial void LogDatabaseReadFailed(ILogger logger, int errorCode, Exception exception);
}
