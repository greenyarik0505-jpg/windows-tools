using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using WindowsTools.Modules.Agents.Pricing;

namespace WindowsTools.Modules.Agents.OpenCode;

/// <summary>
/// Reads OpenCode sessions from its SQLite store. OpenCode keeps no per-process registry, so a session counts as
/// live while an OpenCode process runs and the session is busy or was updated recently.
/// See <c>docs/agents/DATA_SOURCES.md</c>.
/// </summary>
public sealed partial class OpenCodeProvider : IAgentProvider
{
    private const int _maxSessions = 10;

    // How long an idle session stays listed after its last update while OpenCode is running.
    private static readonly TimeSpan _recentWindow = TimeSpan.FromMinutes(30);

    // File times can lag behind writes to an open file, so the database is re-read at least this often.
    private static readonly TimeSpan _maxCacheAge = TimeSpan.FromSeconds(10);

    private readonly string _databasePath;
    private readonly Func<bool> _isOpenCodeRunning;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private (DateTime Db, DateTime Wal) _lastWrite;
    private DateTimeOffset _lastQueryAt;
    private List<OpenCodeSessionRow> _rows = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="OpenCodeProvider"/> class.
    /// </summary>
    /// <param name="logger">Logger for read diagnostics. Never logs conversation content.</param>
    /// <param name="databasePath">Path of <c>opencode.db</c>; defaults to the location OpenCode itself uses.</param>
    /// <param name="isOpenCodeRunning">Checks for a running OpenCode process; defaults to a process lookup.</param>
    /// <param name="time">Clock for the recent-activity window.</param>
    public OpenCodeProvider(
        ILogger<OpenCodeProvider> logger,
        string? databasePath = null,
        Func<bool>? isOpenCodeRunning = null,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
        _databasePath = databasePath ?? DefaultDatabasePath;
        _isOpenCodeRunning = isOpenCodeRunning ?? IsOpenCodeRunning;
        _time = time ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public AgentKind Agent => AgentKind.OpenCode;

    /// <summary>
    /// Gets OpenCode's database path: <c>OPENCODE_DB</c>, else <c>opencode.db</c> under
    /// <c>XDG_DATA_HOME</c> (default <c>%USERPROFILE%\.local\share</c>) <c>\opencode</c> — the same rule OpenCode uses.
    /// </summary>
    internal static string DefaultDatabasePath
    {
        get
        {
            var dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            if (string.IsNullOrWhiteSpace(dataHome))
            {
                dataHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
            }

            var dataDir = Path.Combine(dataHome, "opencode");
            var custom = Environment.GetEnvironmentVariable("OPENCODE_DB");
            return string.IsNullOrWhiteSpace(custom) ? Path.Combine(dataDir, "opencode.db") : Path.Combine(dataDir, custom);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<AgentSession>> GetSessionsAsync(CancellationToken ct)
    {
        // Checking the file first keeps the cost at one stat call when OpenCode is not installed.
        if (!File.Exists(_databasePath) || !_isOpenCodeRunning())
        {
            _rows = [];
            _lastWrite = default;
            return Task.FromResult<IReadOnlyList<AgentSession>>([]);
        }

        var now = _time.GetUtcNow();
        var lastWrite = (File.GetLastWriteTimeUtc(_databasePath), File.GetLastWriteTimeUtc(_databasePath + "-wal"));

        // OpenCode writes through the WAL; if neither file changed, the previous rows are still current.
        if (lastWrite != _lastWrite || now - _lastQueryAt >= _maxCacheAge)
        {
            try
            {
                _rows = OpenCodeDatabase.ReadSessions(_databasePath, now - _recentWindow, _maxSessions);
                _lastWrite = lastWrite;
                _lastQueryAt = now;
            }
            catch (SqliteException ex)
            {
                // Locked, mid-migration or an unknown schema: keep the last rows and try again next poll.
                LogDatabaseReadFailed(_logger, ex.SqliteErrorCode, ex);
            }
        }

        var sessions = _rows
            .Where(r => r.IsBusy || r.UpdatedAt >= now - _recentWindow)
            .Select(ToSession)
            .ToList();
        return Task.FromResult<IReadOnlyList<AgentSession>>(sessions);
    }

    internal static AgentSession ToSession(OpenCodeSessionRow row)
    {
        var state = row.IsBusy ? AgentSessionState.Working : AgentSessionState.Idle;
        return new AgentSession(
            AgentKind.OpenCode,
            row.Id,
            FolderName(row.Directory),
            row.Directory,
            state,
            state == AgentSessionState.Working ? row.RunningTool : null,
            row.Model,
            row.Tokens,
            row.CreatedAt,
            row.UpdatedAt)
        {
            EstimatedCostUsd = ModelPrices.Estimate(row.Model, row.Tokens),
        };
    }

    private static string FolderName(string directory)
    {
        var trimmed = directory.TrimEnd('\\', '/');
        var name = Path.GetFileName(trimmed);
        return !string.IsNullOrEmpty(name) ? name
            : !string.IsNullOrEmpty(trimmed) ? trimmed
            : "OpenCode";
    }

    private static bool IsOpenCodeRunning()
    {
        var processes = Process.GetProcessesByName("opencode");
        foreach (var process in processes)
        {
            process.Dispose();
        }

        return processes.Length > 0;
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Could not read the OpenCode database (SQLite error {ErrorCode}).")]
    private static partial void LogDatabaseReadFailed(ILogger logger, int errorCode, Exception exception);
}
