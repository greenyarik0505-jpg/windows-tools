using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using WindowsTools.Modules.Agents.OpenCode;
using Xunit;

namespace WindowsTools.Modules.Agents.Tests;

/// <summary>
/// Tests for reading OpenCode's SQLite store. Databases are synthetic: the tables mirror OpenCode's schema but
/// hold only invented metadata and placeholder JSON.
/// </summary>
public sealed class OpenCodeProviderTests : IDisposable
{
    private static readonly DateTimeOffset _now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "wt-opencode-" + Guid.NewGuid().ToString("N"));

    /// <summary>The stored model object becomes "provider/model"; plain or broken values are handled.</summary>
    [Theory]
    [InlineData("{\"id\":\"claude-sonnet-5\",\"providerID\":\"anthropic\"}", "anthropic/claude-sonnet-5")]
    [InlineData("{\"id\":\"gpt-5.5\"}", "gpt-5.5")]
    [InlineData("plain-model", "plain-model")]
    [InlineData("{broken", null)]
    [InlineData("{\"providerID\":\"x\"}", null)]
    public void ParseModelFormatsProviderAndModel(string stored, string? expected)
    {
        Assert.Equal(expected, OpenCodeDatabase.ParseModel(stored));
    }

    /// <summary>The v2 schema: busy marker, running tool, tokens; sub-agents, archived and old sessions are skipped.</summary>
    [Fact]
    public async Task ProviderReadsCurrentSchema()
    {
        var db = CreateDatabase(v2: true);
        Exec(db, InsertV2("ses_busy", busy: _now.AddMinutes(-1), idle: _now.AddMinutes(-2), updated: _now.AddMinutes(-1)));
        Exec(db, InsertV2("ses_idle", busy: _now.AddMinutes(-9), idle: _now.AddMinutes(-8), updated: _now.AddMinutes(-8)));
        Exec(db, InsertV2("ses_old", busy: null, idle: null, updated: _now.AddHours(-3)));
        Exec(db, InsertV2("ses_child", busy: null, idle: null, updated: _now, parent: "ses_busy"));
        Exec(db, InsertV2("ses_archived", busy: null, idle: null, updated: _now, archived: true));
        Exec(db, "insert into session_part values ('msg_1', 'ses_busy', 0, 'tool', 'c1', 1, 1, '{\"type\":\"tool\",\"name\":\"bash\",\"state\":{\"status\":\"running\",\"input\":{}}}')");
        Exec(db, "insert into session_part values ('msg_1', 'ses_busy', 1, 'tool', 'c2', 0, 0, '{\"type\":\"tool\",\"name\":\"read\",\"state\":{\"status\":\"completed\",\"input\":{}}}')");

        var sessions = await Provider(db).GetSessionsAsync(CancellationToken.None);

        Assert.Equal(2, sessions.Count);
        Assert.Equal("ses_idle", sessions[1].SessionId);
        var busy = sessions[0];
        Assert.Equal("ses_busy", busy.SessionId);
        Assert.Equal(AgentKind.OpenCode, busy.Agent);
        Assert.Equal(AgentSessionState.Working, busy.State);
        Assert.Equal("bash", busy.CurrentAction);
        Assert.Equal("demo-project", busy.Title);
        Assert.Equal("anthropic/claude-sonnet-5", busy.Model);
        Assert.Equal(new TokenUsage(100, 30, 5, 400), busy.Tokens);
        Assert.Equal(AgentSessionState.Idle, sessions[1].State);
        Assert.Null(sessions[1].CurrentAction);
    }

    /// <summary>The older v1 schema has no busy marker; a running tool part means work.</summary>
    [Fact]
    public async Task ProviderReadsOlderSchema()
    {
        var db = CreateDatabase(v2: false);
        Exec(db, InsertV1("ses_a", _now.AddMinutes(-1)));
        Exec(db, InsertV1("ses_b", _now.AddMinutes(-2)));
        Exec(db, "insert into part values ('prt_1', 'msg_1', 'ses_a', 1, 1, '{\"type\":\"tool\",\"tool\":\"edit\",\"state\":{\"status\":\"running\"}}')");

        var sessions = await Provider(db).GetSessionsAsync(CancellationToken.None);

        Assert.Equal(2, sessions.Count);
        Assert.Equal(AgentSessionState.Working, sessions[0].State);
        Assert.Equal("edit", sessions[0].CurrentAction);
        Assert.Equal(AgentSessionState.Idle, sessions[1].State);
    }

    /// <summary>Without a running OpenCode process nothing is listed, even with recent rows.</summary>
    [Fact]
    public async Task ProviderReturnsEmptyWhenOpenCodeIsNotRunning()
    {
        var db = CreateDatabase(v2: true);
        Exec(db, InsertV2("ses_busy", busy: _now, idle: null, updated: _now));
        var provider = new OpenCodeProvider(NullLogger<OpenCodeProvider>.Instance, db, () => false, new FixedTime(_now));

        Assert.Empty(await provider.GetSessionsAsync(CancellationToken.None));
    }

    /// <summary>A missing database (OpenCode not installed) and an unknown schema give no sessions and no exception.</summary>
    [Fact]
    public async Task ProviderToleratesMissingOrUnknownDatabase()
    {
        Assert.Empty(await Provider(Path.Combine(_root, "missing.db")).GetSessionsAsync(CancellationToken.None));

        var unknown = Path.Combine(_root, "unknown.db");
        Directory.CreateDirectory(_root);
        Exec(unknown, "create table something_else (id text)");
        Assert.Empty(await Provider(unknown).GetSessionsAsync(CancellationToken.None));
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

    private static OpenCodeProvider Provider(string db) =>
        new(NullLogger<OpenCodeProvider>.Instance, db, () => true, new FixedTime(_now));

    private static string InsertV2(string id, DateTimeOffset? busy, DateTimeOffset? idle, DateTimeOffset updated, string? parent = null, bool archived = false) =>
        "insert into session_v2 (id, parent_id, directory, model, tokens_input, tokens_output, tokens_reasoning, tokens_cache_read, "
        + "tokens_cache_write, time_created, time_updated, time_busy, time_idle, time_archived) values ("
        + $"'{id}', {Sql(parent)}, 'C:\\work\\demo-project', '{{\"id\":\"claude-sonnet-5\",\"providerID\":\"anthropic\"}}', "
        + $"100, 20, 10, 400, 5, {updated.AddHours(-1).ToUnixTimeMilliseconds()}, {updated.ToUnixTimeMilliseconds()}, "
        + $"{Ms(busy)}, {Ms(idle)}, {(archived ? updated.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) : "null")})";

    private static string InsertV1(string id, DateTimeOffset updated) =>
        "insert into session (id, parent_id, directory, model, tokens_input, tokens_output, tokens_reasoning, tokens_cache_read, "
        + "tokens_cache_write, time_created, time_updated, time_archived) values ("
        + $"'{id}', null, 'C:\\work\\demo-project', null, 1, 2, 0, 0, 0, {updated.ToUnixTimeMilliseconds()}, {updated.ToUnixTimeMilliseconds()}, null)";

    private static string Sql(string? value) => value is null ? "null" : $"'{value}'";

    private static string Ms(DateTimeOffset? value) => value is null ? "null" : value.Value.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);

    private static void Exec(string db, string sql)
    {
        OpenCodeDatabase.EnsureProvider();
        using var connection = new SqliteConnection($"Data Source={db};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private string CreateDatabase(bool v2)
    {
        Directory.CreateDirectory(_root);
        var db = Path.Combine(_root, "opencode.db");
        var sessionColumns = "id text primary key, project_id text, parent_id text, slug text, directory text not null, title text, "
            + "model text, tokens_input integer not null default 0, tokens_output integer not null default 0, "
            + "tokens_reasoning integer not null default 0, tokens_cache_read integer not null default 0, "
            + "tokens_cache_write integer not null default 0, time_created integer not null, time_updated integer not null, "
            + "time_archived integer";
        if (v2)
        {
            Exec(db, $"create table session_v2 ({sessionColumns}, time_busy integer, time_idle integer)");
            Exec(db, "create table session_part (message_id text, session_id text, ordinal integer, type text, call_id text, "
                + "time_created integer, time_updated integer, data text, primary key (message_id, ordinal))");
        }
        else
        {
            Exec(db, $"create table session ({sessionColumns})");
            Exec(db, "create table part (id text primary key, message_id text, session_id text, time_created integer, "
                + "time_updated integer, data text)");
        }

        return db;
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
