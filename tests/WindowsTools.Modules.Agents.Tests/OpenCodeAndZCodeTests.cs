using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using WindowsTools.Modules.Agents.OpenCode;
using WindowsTools.Modules.Agents.Sqlite;
using WindowsTools.Modules.Agents.ZCode;
using Xunit;

namespace WindowsTools.Modules.Agents.Tests;

/// <summary>
/// Cross-machine discovery and read-only SQLite/JSON tests for <see cref="OpenCodeProvider"/> and <see cref="ZCodeProvider"/>.
/// All fixtures are synthetic and created per test in temporary directories.
/// </summary>
public sealed class OpenCodeAndZCodeTests : IDisposable
{
    private static readonly DateTimeOffset _now = new(2026, 12, 11, 18, 0, 0, TimeSpan.Zero);
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wt-oc-zc-" + Guid.NewGuid().ToString("N"));

    /// <summary>OpenCode path discovery prioritizes env overrides before default Windows paths.</summary>
    [Fact]
    public void OpenCodeDiscoverDatabasePathsCoversStandardWindowsLocations()
    {
        var paths = OpenCodeProvider.DiscoverDatabasePaths(
            name => name switch
            {
                "OPENCODE_DATA" => @"E:\CustomOpenCode",
                "XDG_DATA_HOME" => @"D:\XdgData",
                _ => null,
            },
            [
                @"C:\Users\Alice\.local\share\opencode",
                @"C:\Users\Alice\AppData\Local\opencode",
                @"C:\Users\Alice\AppData\Roaming\opencode",
            ]);

        Assert.Equal(
            [
                @"E:\CustomOpenCode\opencode.db",
                @"E:\CustomOpenCode\opencode\opencode.db",
                @"D:\XdgData\opencode\opencode.db",
                @"C:\Users\Alice\.local\share\opencode\opencode.db",
                @"C:\Users\Alice\AppData\Local\opencode\opencode.db",
                @"C:\Users\Alice\AppData\Roaming\opencode\opencode.db",
            ],
            paths);
    }

    /// <summary>OpenCode reads active tool, tokens, JSON model id, and ignores archived/child/stale rows.</summary>
    [Fact]
    public async Task OpenCodeProviderReadsSqlSessionsAsync()
    {
        var dbPath = Path.Combine(_root, "opencode", "opencode.db");
        ExecuteSql(
            dbPath,
            """
            CREATE TABLE session (
                id TEXT PRIMARY KEY,
                parent_id TEXT,
                directory TEXT,
                model TEXT,
                tokens_input INTEGER,
                tokens_output INTEGER,
                tokens_reasoning INTEGER,
                tokens_cache_read INTEGER,
                tokens_cache_write INTEGER,
                time_created INTEGER,
                time_updated INTEGER,
                time_archived INTEGER
            );
            CREATE TABLE part (
                id TEXT PRIMARY KEY,
                session_id TEXT,
                time_created INTEGER,
                data TEXT
            );
            """);

        var nowMs = _now.ToUnixTimeMilliseconds();
        var oldMs = (_now - TimeSpan.FromHours(2)).ToUnixTimeMilliseconds();

        ExecuteSql(
            dbPath,
            $$$"""
            INSERT INTO session VALUES
                ('ses_active', NULL, 'D:/Repos/MyApp', '{"id":"free/claude-haiku-5.5","providerID":"p"}', 1200, 300, 50, 400, 100, {{{nowMs - 5000}}}, {{{nowMs - 1000}}}, NULL),
                ('ses_idle_recent', NULL, 'C:\Work\Api', 'gpt-6-luna', 100, 20, 0, 0, 0, {{{nowMs - 60000}}}, {{{nowMs - 30000}}}, NULL),
                ('ses_sub', 'ses_active', 'D:/Repos/MyApp', 'gpt-6-luna', 999, 999, 0, 0, 0, {{{nowMs}}}, {{{nowMs}}}, NULL),
                ('ses_arch', NULL, 'D:/Repos/MyApp', 'gpt-6-luna', 999, 999, 0, 0, 0, {{{nowMs}}}, {{{nowMs}}}, {{{nowMs}}}),
                ('ses_stale', NULL, 'D:/Repos/Old', 'gpt-6-luna', 10, 10, 0, 0, 0, {{{oldMs}}}, {{{oldMs}}}, NULL),
                ('ses_crashed_run', NULL, 'D:/Repos/Crashed', 'gpt-6-luna', 10, 10, 0, 0, 0, {{{oldMs}}}, {{{oldMs}}}, NULL);
            INSERT INTO part VALUES
                ('prt_1', 'ses_active', {{{nowMs - 500}}}, '{"type":"tool","tool":"bash","state":{"status":"running"}}'),
                ('prt_2', 'ses_crashed_run', {{{oldMs + 100}}}, '{"type":"tool","tool":"bash","state":{"status":"running"}}');
            """);

        var provider = new OpenCodeProvider(
            NullLogger.Instance,
            [dbPath],
            isAgentRunning: () => true,
            timeProvider: new FixedTimeProvider(_now));

        var sessions = await provider.GetSessionsAsync(CancellationToken.None);

        Assert.Equal(2, sessions.Count);

        var active = Assert.Single(sessions, s => s.SessionId == "ses_active");
        Assert.Equal(AgentKind.OpenCode, active.Agent);
        Assert.Equal("MyApp", active.Title);
        Assert.Equal(AgentSessionState.Working, active.State);
        Assert.Equal("bash", active.CurrentAction);
        Assert.Equal("claude-haiku-5.5", active.Model);
        Assert.Equal(new TokenUsage(1200, 350, 100, 400), active.Tokens);

        var idle = Assert.Single(sessions, s => s.SessionId == "ses_idle_recent");
        Assert.Equal(AgentSessionState.Idle, idle.State);
        Assert.Equal("Api", idle.Title);
    }

    /// <summary>OpenCode falls back to legacy storage/session JSON files when SQLite database is absent.</summary>
    [Fact]
    public async Task OpenCodeProviderFallsBackToLegacyJsonAsync()
    {
        var sessionDir = Path.Combine(_root, "opencode-legacy", "storage", "session", "proj1");
        Directory.CreateDirectory(sessionDir);
        var jsonPath = Path.Combine(sessionDir, "ses_legacy1.json");
        await File.WriteAllTextAsync(jsonPath, "{\"id\":\"ses_legacy1\",\"directory\":\"C:/Src/LegacyApp\"}");
        File.SetLastWriteTimeUtc(jsonPath, _now.UtcDateTime);

        var provider = new OpenCodeProvider(
            NullLogger.Instance,
            [Path.Combine(_root, "opencode-legacy", "missing.db")],
            [Path.Combine(_root, "opencode-legacy", "storage", "session")],
            isAgentRunning: () => true,
            timeProvider: new FixedTimeProvider(_now));

        var sessions = await provider.GetSessionsAsync(CancellationToken.None);

        var session = Assert.Single(sessions);
        Assert.Equal("ses_legacy1", session.SessionId);
        Assert.Equal("LegacyApp", session.Title);
        Assert.Equal(AgentSessionState.Idle, session.State);
    }

    /// <summary>ZCode discovery honors custom dataBaseDir in config JSON across any Windows computer.</summary>
    [Fact]
    public void ZCodeDiscoverRootsReadsConfiguredDataBaseDir()
    {
        var cfgDir = Path.Combine(_root, "zcode-cfg");
        Directory.CreateDirectory(cfgDir);
        var cfgFile = Path.Combine(cfgDir, "config.json");
        File.WriteAllText(cfgFile, "{\"dataBaseDir\":\"E:\\\\CustomZCodeData\"}");

        var roots = ZCodeProvider.DiscoverRoots(
            name => name == "ZCODE_DATA_DIR" ? @"D:\EnvZCode" : null,
            [@"C:\Users\Bob\.zcode"],
            [cfgFile]);

        Assert.Equal(
            [
                @"D:\EnvZCode",
                @"E:\CustomZCodeData",
                @"C:\Users\Bob\.zcode",
            ],
            roots);
    }

    /// <summary>ZCode provider reads db.sqlite session, model_usage totals, and active tool_usage safely.</summary>
    [Fact]
    public async Task ZCodeProviderReadsCliDatabaseAsync()
    {
        var zRoot = Path.Combine(_root, "zcode");
        var dbPath = Path.Combine(zRoot, "cli", "db", "db.sqlite");
        ExecuteSql(
            dbPath,
            """
            CREATE TABLE session (
                id TEXT PRIMARY KEY,
                directory TEXT,
                title TEXT,
                status TEXT,
                time_created INTEGER,
                time_updated INTEGER
            );
            CREATE TABLE model_usage (
                id TEXT PRIMARY KEY,
                session_id TEXT,
                model_id TEXT,
                input_tokens INTEGER,
                output_tokens INTEGER,
                reasoning_tokens INTEGER,
                cache_creation_input_tokens INTEGER,
                cache_read_input_tokens INTEGER
            );
            CREATE TABLE tool_usage (
                session_id TEXT,
                tool_name TEXT,
                started_at INTEGER,
                completed_at INTEGER
            );
            """);

        var nowMs = _now.ToUnixTimeMilliseconds();
        var crashedMs = (_now - TimeSpan.FromHours(2)).ToUnixTimeMilliseconds();
        ExecuteSql(
            dbPath,
            $"""
            INSERT INTO session VALUES
                ('z_1', 'D:\Projects\AppOne', 'Refactor Auth', 'running', {nowMs - 5000}, {nowMs - 100}),
                ('z_2', 'D:\Projects\AppTwo', 'Review', 'waiting_permission', {nowMs - 4000}, {nowMs - 200}),
                ('z_crashed', 'D:\Projects\OldCrash', 'Abandoned', 'running', {crashedMs - 1000}, {crashedMs});
            INSERT INTO model_usage VALUES
                ('mu_1', 'z_1', 'glm-5.4', 500, 120, 30, 10, 200);
            INSERT INTO tool_usage VALUES
                ('z_1', 'EditFile', {nowMs - 50}, NULL);
            """);

        var provider = new ZCodeProvider(
            NullLogger.Instance,
            [zRoot],
            isAgentRunning: () => true,
            timeProvider: new FixedTimeProvider(_now));

        var sessions = await provider.GetSessionsAsync(CancellationToken.None);

        Assert.Equal(2, sessions.Count);

        var active = Assert.Single(sessions, s => s.SessionId == "z_1");
        Assert.Equal(AgentKind.ZCode, active.Agent);
        Assert.Equal("Refactor Auth", active.Title);
        Assert.Equal(AgentSessionState.Working, active.State);
        Assert.Equal("EditFile", active.CurrentAction);
        Assert.Equal("glm-5.4", active.Model);
        Assert.Equal(new TokenUsage(500, 150, 10, 200), active.Tokens);

        var waiting = Assert.Single(sessions, s => s.SessionId == "z_2");
        Assert.Equal(AgentSessionState.WaitingForUser, waiting.State);
    }

    /// <summary>Returns empty gracefully when OpenCode or ZCode data folders do not exist.</summary>
    [Fact]
    public async Task ReturnsEmptyWhenNotInstalledAsync()
    {
        var missing = Path.Combine(_root, "does-not-exist");
        var oc = new OpenCodeProvider(NullLogger.Instance, [Path.Combine(missing, "opencode.db")], isAgentRunning: () => true);
        var zc = new ZCodeProvider(NullLogger.Instance, [missing], isAgentRunning: () => true);

        Assert.Empty(await oc.GetSessionsAsync(CancellationToken.None));
        Assert.Empty(await zc.GetSessionsAsync(CancellationToken.None));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static void ExecuteSql(string dbPath, string sql)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        SqliteReadOnlyDatabase.EnsureProvider();
        using var connection = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
