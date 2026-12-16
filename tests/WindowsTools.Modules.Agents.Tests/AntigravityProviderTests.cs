using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using WindowsTools.Core.Activities;
using WindowsTools.Modules.Agents.Antigravity;
using WindowsTools.Modules.Agents.Sqlite;
using Xunit;

namespace WindowsTools.Modules.Agents.Tests;

/// <summary>
/// Cross-machine discovery and read-only SQLite tests for <see cref="AntigravityProvider"/>.
/// All fixtures are synthetic and created per test in temporary directories.
/// </summary>
public sealed class AntigravityProviderTests : IDisposable
{
    private static readonly DateTimeOffset _now = new(2026, 12, 11, 18, 0, 0, TimeSpan.Zero);
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wt-agy-" + Guid.NewGuid().ToString("N"));

    /// <summary>Root discovery checks ANTIGRAVITY_HOME before standard Windows user profile directories.</summary>
    [Fact]
    public void DiscoverRootsCoversAllStandardWindowsLocations()
    {
        var roots = AntigravityProvider.DiscoverRoots(
            name => name == "ANTIGRAVITY_HOME" ? @"E:\CustomAgy" : null,
            [
                @"C:\Users\Alice\.gemini\antigravity",
                @"C:\Users\Alice\.gemini\antigravity-ide",
                @"C:\Users\Alice\.gemini\antigravity-cli",
            ]);

        Assert.Equal(
            [
                @"E:\CustomAgy",
                @"C:\Users\Alice\.gemini\antigravity",
                @"C:\Users\Alice\.gemini\antigravity-ide",
                @"C:\Users\Alice\.gemini\antigravity-cli",
            ],
            roots);
    }

    /// <summary>Reads running, waiting, and recent idle conversations while excluding killed and child entries.</summary>
    [Fact]
    public async Task ReadsLiveConversationsAndExcludesKilledOrChildRowsAsync()
    {
        var agyRoot = Path.Combine(_root, "agy");
        Directory.CreateDirectory(Path.Combine(agyRoot, "daemon"));
        await File.WriteAllTextAsync(Path.Combine(agyRoot, "daemon", "hub_49588.json"), "{\"pid\":4242,\"csrfToken\":\"ignore-me\"}");

        var dbPath = Path.Combine(agyRoot, "conversation_summaries.db");
        ExecuteSql(
            dbPath,
            """
            CREATE TABLE conversation_summaries (
                conversation_id TEXT PRIMARY KEY,
                title TEXT,
                status TEXT,
                not_fully_idle INTEGER,
                killed INTEGER,
                last_modified_time TEXT,
                workspace_uris TEXT,
                parent_conversation_id TEXT
            );
            """);

        var recentIso = (_now - TimeSpan.FromMinutes(2)).ToString("O");
        var staleIso = (_now - TimeSpan.FromHours(3)).ToString("O");

        ExecuteSql(
            dbPath,
            $"""
            INSERT INTO conversation_summaries VALUES
                ('conv_run', 'Feature Work', 'CASCADE_RUN_STATUS_RUNNING', 1, 0, '{recentIso}', '["file:///d%3A/Windows_tools"]', NULL),
                ('conv_wait', '', 'CASCADE_RUN_STATUS_WAITING_FOR_USER', 1, 0, '{recentIso}', '["file:///c%3A/Repo/Demo"]', ''),
                ('conv_idle', 'Recent Done', 'CASCADE_RUN_STATUS_IDLE', 0, 0, '{recentIso}', '[]', NULL),
                ('conv_killed', 'Killed', 'CASCADE_RUN_STATUS_RUNNING', 1, 1, '{recentIso}', '[]', NULL),
                ('conv_child', 'Child', 'CASCADE_RUN_STATUS_RUNNING', 1, 0, '{recentIso}', '[]', 'conv_run'),
                ('conv_stale', 'Old Idle', 'CASCADE_RUN_STATUS_IDLE', 0, 0, '{staleIso}', '[]', NULL);
            """);

        var provider = new AntigravityProvider(
            NullLogger.Instance,
            [agyRoot],
            isPidAlive: pid => pid == 4242,
            hasAnyProcessAlive: () => false,
            timeProvider: new FixedTimeProvider(_now));

        var sessions = await provider.GetSessionsAsync(CancellationToken.None);

        Assert.Equal(3, sessions.Count);

        var run = Assert.Single(sessions, s => s.SessionId == "conv_run");
        Assert.Equal(AgentKind.Antigravity, run.Agent);
        Assert.Equal("Feature Work", run.Title);
        Assert.Equal(AgentSessionState.Working, run.State);
        Assert.Contains("Windows_tools", run.ProjectPath, StringComparison.OrdinalIgnoreCase);

        var wait = Assert.Single(sessions, s => s.SessionId == "conv_wait");
        Assert.Equal(AgentSessionState.WaitingForUser, wait.State);
        Assert.Equal("Demo", wait.Title);

        var idle = Assert.Single(sessions, s => s.SessionId == "conv_idle");
        Assert.Equal(AgentSessionState.Idle, idle.State);
    }

    /// <summary>Returns empty gracefully when no Antigravity directory exists or daemon is stopped.</summary>
    [Fact]
    public async Task ReturnsEmptyWhenNotInstalledOrDaemonStoppedAsync()
    {
        var missingProvider = new AntigravityProvider(
            NullLogger.Instance,
            [Path.Combine(_root, "missing")],
            isPidAlive: _ => true,
            hasAnyProcessAlive: () => true);

        Assert.Empty(await missingProvider.GetSessionsAsync(CancellationToken.None));

        var idleRoot = Path.Combine(_root, "stopped");
        Directory.CreateDirectory(idleRoot);
        var stoppedProvider = new AntigravityProvider(
            NullLogger.Instance,
            [idleRoot],
            isPidAlive: _ => false,
            hasAnyProcessAlive: () => false);

        Assert.Empty(await stoppedProvider.GetSessionsAsync(CancellationToken.None));
    }

    /// <summary>AgentHub maps Antigravity and ZCode display names cleanly.</summary>
    [Theory]
    [InlineData(AgentKind.Antigravity, "Antigravity")]
    [InlineData(AgentKind.ZCode, "ZCode")]
    [InlineData(AgentKind.OpenCode, "OpenCode")]
    public void HubMapsNewAgentKindDisplayNames(AgentKind kind, string expectedName)
    {
        var activity = AgentHub.ToActivity(new AgentSession(
            kind,
            "s1",
            "MySession",
            @"C:\Work\MySession",
            AgentSessionState.Working,
            null,
            null,
            default,
            _now,
            _now));

        Assert.Contains(expectedName, activity.Subtitle, StringComparison.Ordinal);
        Assert.Equal($"agents:{kind}:s1", activity.Id);
    }

    /// <summary>Verifies SessionDatabaseCache skips re-reading unchanged files and invalidates when modified.</summary>
    [Fact]
    public void SessionDatabaseCacheReusesUnchangedFilesAndInvalidatesOnChange()
    {
        var dbPath = Path.Combine(_root, "cache.db");
        Directory.CreateDirectory(_root);
        File.WriteAllText(dbPath, "v1");

        var cache = new SqliteReadOnlyDatabase.SessionDatabaseCache();
        var readCalls = 0;
        var first = new AgentSession(AgentKind.Antigravity, "s1", "First", @"D:\Work", AgentSessionState.Working, null, null, default, _now, _now);

        var r1 = cache.ReadOrReuse([dbPath], _now, _now - TimeSpan.FromMinutes(30), _ => { readCalls++; return [first]; }, _ => { }, CancellationToken.None);
        var r2 = cache.ReadOrReuse([dbPath], _now + TimeSpan.FromSeconds(5), _now - TimeSpan.FromMinutes(25), _ => { readCalls++; return [first]; }, _ => { }, CancellationToken.None);

        Assert.Equal(1, readCalls);
        Assert.Single(r1);
        Assert.Single(r2);

        File.WriteAllText(dbPath, "v2-updated");
        var second = first with { SessionId = "s2", Title = "Second" };
        var r3 = cache.ReadOrReuse([dbPath], _now + TimeSpan.FromSeconds(6), _now - TimeSpan.FromMinutes(24), _ => { readCalls++; return [second]; }, _ => { }, CancellationToken.None);

        Assert.Equal(2, readCalls);
        Assert.Equal("s2", Assert.Single(r3).SessionId);
    }

    /// <summary>Excludes stale running rows older than the recent window and roots whose own daemon exited.</summary>
    [Fact]
    public async Task ExcludesStaleRunningRowsAndInactiveDaemonRootsAsync()
    {
        var liveRoot = Path.Combine(_root, "live");
        Directory.CreateDirectory(Path.Combine(liveRoot, "daemon"));
        await File.WriteAllTextAsync(Path.Combine(liveRoot, "daemon", "hub_1001.json"), "{\"pid\":1001}");

        var deadCliRoot = Path.Combine(_root, "dead-cli");
        Directory.CreateDirectory(Path.Combine(deadCliRoot, "daemon"));
        await File.WriteAllTextAsync(Path.Combine(deadCliRoot, "daemon", "hub_9999.json"), "{\"pid\":9999}");

        var recentIso = (_now - TimeSpan.FromMinutes(1)).ToString("O");
        var staleIso = (_now - TimeSpan.FromDays(4)).ToString("O");

        var liveDb = Path.Combine(liveRoot, "conversation_summaries.db");
        ExecuteSql(
            liveDb,
            """
            CREATE TABLE conversation_summaries (
                conversation_id TEXT PRIMARY KEY, title TEXT, status TEXT,
                not_fully_idle INTEGER, killed INTEGER, last_modified_time TEXT,
                workspace_uris TEXT, parent_conversation_id TEXT
            );
            """);
        ExecuteSql(
            liveDb,
            $"""
            INSERT INTO conversation_summaries VALUES
                ('live_now', 'Current Work', 'CASCADE_RUN_STATUS_RUNNING', 1, 0, '{recentIso}', '["file:///d%3A/Work"]', NULL),
                ('orphaned_run', 'Old Stuck Run', 'CASCADE_RUN_STATUS_RUNNING', 1, 0, '{staleIso}', '["file:///d%3A/Old"]', NULL);
            """);

        var deadDb = Path.Combine(deadCliRoot, "conversation_summaries.db");
        ExecuteSql(
            deadDb,
            """
            CREATE TABLE conversation_summaries (
                conversation_id TEXT PRIMARY KEY, title TEXT, status TEXT,
                not_fully_idle INTEGER, killed INTEGER, last_modified_time TEXT,
                workspace_uris TEXT, parent_conversation_id TEXT
            );
            """);
        ExecuteSql(
            deadDb,
            $"""
            INSERT INTO conversation_summaries VALUES
                ('cli_ghost', 'zoom_bridge_agy_cwd', 'CASCADE_RUN_STATUS_RUNNING', 1, 0, '{recentIso}', '[]', NULL);
            """);

        var provider = new AntigravityProvider(
            NullLogger.Instance,
            [liveRoot, deadCliRoot],
            isPidAlive: pid => pid == 1001,
            hasAnyProcessAlive: () => true,
            timeProvider: new FixedTimeProvider(_now));

        var sessions = await provider.GetSessionsAsync(CancellationToken.None);

        var single = Assert.Single(sessions);
        Assert.Equal("live_now", single.SessionId);
    }

    /// <summary>Verifies PID checks handle active, absent, and protected OS PIDs without throwing.</summary>
    [Fact]
    public void IsPidAliveHandlesProtectedSystemProcessWithoutThrowing()
    {
        Assert.True(SqliteReadOnlyDatabase.IsPidAlive(Environment.ProcessId));
        Assert.False(SqliteReadOnlyDatabase.IsPidAlive(-1));
        Assert.True(SqliteReadOnlyDatabase.IsPidAlive(4));
    }

    /// <summary>AntigravityProvider reads model, incremental tokens, and active tool name from transcript metadata.</summary>
    [Fact]
    public async Task ReadsModelTokensAndToolNameIncrementallyFromTranscriptAsync()
    {
        var dbPath = Path.Combine(_root, "conversation_summaries.db");
        var recentIso = (_now - TimeSpan.FromMinutes(1)).ToString("O");
        ExecuteSql(
            dbPath,
            """
            CREATE TABLE conversation_summaries (
                conversation_id TEXT PRIMARY KEY,
                title TEXT,
                status TEXT,
                not_fully_idle INTEGER,
                killed INTEGER,
                last_modified_time TEXT,
                workspace_uris TEXT,
                parent_conversation_id TEXT,
                app_data_dir TEXT
            );
            """);
        ExecuteSql(
            dbPath,
            $"""
            INSERT INTO conversation_summaries VALUES
                ('conv-meta', 'Metadata Session', 'CASCADE_RUN_STATUS_RUNNING', 1, 0, '{recentIso}', '["file:///d%3A/Windows_tools"]', NULL, 'antigravity');
            """);

        var logDir = Path.Combine(_root, "brain", "conv-meta", ".system_generated", "logs");
        Directory.CreateDirectory(logDir);
        var transcriptPath = Path.Combine(logDir, "transcript.jsonl");
        await File.WriteAllTextAsync(
            transcriptPath,
            """
            {"step_index":1,"type":"PLANNER_RESPONSE","model":"gemini-4-hydrogen-high","input_tokens":1500,"output_tokens":300,"cache_read_tokens":4000,"status":"RUNNING","tool_calls":[{"name":"run_command"}]}
            {"step_index":1,"type":"PLANNER_RESPONSE","model":"gemini-4-hydrogen-high","input_tokens":1500,"output_tokens":300,"cache_read_tokens":4000,"status":"RUNNING"}
            """ + Environment.NewLine);

        var provider = new AntigravityProvider(
            NullLogger.Instance,
            [_root],
            isPidAlive: _ => true,
            hasAnyProcessAlive: () => true,
            timeProvider: new FixedTimeProvider(_now));

        var first = await provider.GetSessionsAsync(CancellationToken.None);
        var session = Assert.Single(first);
        Assert.Equal("gemini-4-hydrogen-high", session.Model);
        Assert.Equal("run_command", session.CurrentAction);
        Assert.Equal(new TokenUsage(1500, 300, 0, 4000), session.Tokens);

        await File.AppendAllTextAsync(
            transcriptPath,
            """
            {"step_index":2,"type":"PLANNER_RESPONSE","model":"gemini-4-hydrogen-high","input_tokens":500,"output_tokens":100,"cache_read_tokens":1000,"status":"DONE"}
            """ + Environment.NewLine);

        var second = await provider.GetSessionsAsync(CancellationToken.None);
        var updated = Assert.Single(second);
        Assert.Equal(new TokenUsage(2000, 400, 0, 5000), updated.Tokens);
        Assert.Null(updated.CurrentAction);

        var activity = AgentHub.ToActivity(updated);
        Assert.True(activity.TryGetString(ActivityMetadataKeys.Model, out var model));
        Assert.Equal("gemini-4-hydrogen-high", model);
        Assert.True(activity.TryGetInt64(ActivityMetadataKeys.InputTokens, out var inputTokens));
        Assert.Equal(2000, inputTokens);
        Assert.True(activity.TryGetInt64(ActivityMetadataKeys.OutputTokens, out var outputTokens));
        Assert.Equal(400, outputTokens);
        Assert.True(activity.TryGetInt64(ActivityMetadataKeys.CacheReadTokens, out var cacheReadTokens));
        Assert.Equal(5000, cacheReadTokens);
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
