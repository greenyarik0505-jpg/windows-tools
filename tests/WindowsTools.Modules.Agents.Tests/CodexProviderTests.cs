using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using WindowsTools.Modules.Agents.Codex;
using Xunit;

namespace WindowsTools.Modules.Agents.Tests;

/// <summary>
/// Tests for reading Codex rollouts and writer locks. Fixtures are synthetic: record shapes follow the Codex
/// source, but no field holds real conversation text.
/// </summary>
public sealed class CodexProviderTests : IDisposable
{
    private const string _threadId = "01a1799e-0000-7000-8000-000000000001";
    private const string _cwd = @"C:\work\demo-project";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "wt-codex-" + Guid.NewGuid().ToString("N"));

    /// <summary>A started turn with a tool call is working; the tool clears on its output and the turn on completion.</summary>
    [Fact]
    public void ReaderTracksTurnStateAndPendingTool()
    {
        var reader = new CodexRolloutReader("unused");

        Process(reader, SessionMeta(parent: null));
        Process(reader, TurnContext("gpt-5.5-codex"));
        Process(reader, Event("task_started"));
        Process(reader, ToolCall("custom_tool_call", "exec"));

        Assert.True(reader.IsWorking);
        Assert.Equal("exec", reader.PendingTool);
        Assert.Equal(_cwd, reader.Cwd);
        Assert.Equal("gpt-5.5-codex", reader.Model);
        Assert.False(reader.IsSubagent);

        Process(reader, "{\"timestamp\":\"2026-12-09T10:00:05Z\",\"type\":\"response_item\",\"payload\":{\"type\":\"custom_tool_call_output\",\"call_id\":\"c1\"}}");
        Assert.Null(reader.PendingTool);

        Process(reader, Event("task_complete"));
        Assert.False(reader.IsWorking);
    }

    /// <summary>The newer "turn_*" names and an aborted turn end the turn the same way.</summary>
    [Theory]
    [InlineData("turn_complete")]
    [InlineData("turn_aborted")]
    public void ReaderAcceptsTurnAliases(string endEvent)
    {
        var reader = new CodexRolloutReader("unused");

        Process(reader, Event("turn_started"));
        Assert.True(reader.IsWorking);

        Process(reader, Event(endEvent));
        Assert.False(reader.IsWorking);
    }

    /// <summary>Counts are cumulative; cached input is split out of input.</summary>
    [Fact]
    public void ReaderTakesLatestCumulativeTokens()
    {
        var reader = new CodexRolloutReader("unused");

        Process(reader, TokenCount(input: 1000, cached: 400, output: 50));
        Process(reader, TokenCount(input: 3000, cached: 2000, output: 120));

        Assert.Equal(new TokenUsage(1000, 120, 0, 2000), reader.Tokens);
    }

    /// <summary>Unknown records, broken lines and a null token info do not change anything.</summary>
    [Fact]
    public void ReaderIgnoresUnknownAndBrokenLines()
    {
        var reader = new CodexRolloutReader("unused");

        Process(reader, "{broken");
        Process(reader, "{\"type\":\"brand_new_record\",\"payload\":{\"x\":1}}");
        Process(reader, "{\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":null}}");
        Process(reader, "[]");

        Assert.Equal(default, reader.Tokens);
        Assert.False(reader.IsWorking);
        Assert.Null(reader.Cwd);
    }

    /// <summary>A thread with a parent is a sub-agent.</summary>
    [Fact]
    public void ReaderDetectsSubagent()
    {
        var reader = new CodexRolloutReader("unused");

        Process(reader, SessionMeta(parent: "01a1799e-0000-7000-8000-0000000000ff"));

        Assert.True(reader.IsSubagent);
    }

    /// <summary>A half-written last line waits for the next read instead of being lost.</summary>
    [Fact]
    public void ReaderKeepsPartialLineForNextRead()
    {
        var path = WriteRollout(SessionMeta(parent: null) + "\n" + Event("task_started"));
        var reader = new CodexRolloutReader(path);

        reader.ReadNewLines();
        Assert.Equal(_cwd, reader.Cwd);
        Assert.False(reader.IsWorking);

        File.AppendAllText(path, "\n");
        reader.ReadNewLines();
        Assert.True(reader.IsWorking);
    }

    /// <summary>A large rollout is read from the session header plus its tail only.</summary>
    [Fact]
    public void ReaderReadsHeaderAndTailOfLargeRollout()
    {
        var lines = new StringBuilder();
        lines.Append(SessionMeta(parent: null)).Append('\n');
        lines.Append(Event("task_started")).Append('\n');
        for (var i = 0; i < 200; i++)
        {
            lines.Append(TokenCount(input: i, cached: 0, output: i)).Append('\n');
        }

        lines.Append(Event("task_complete")).Append('\n');
        lines.Append(TokenCount(input: 5000, cached: 1000, output: 300)).Append('\n');
        var path = WriteRollout(lines.ToString());
        var reader = new CodexRolloutReader(path, initialTailBytes: 1024);

        reader.ReadNewLines();

        Assert.Equal(_cwd, reader.Cwd);
        Assert.False(reader.IsWorking);
        Assert.Equal(new TokenUsage(4000, 300, 0, 1000), reader.Tokens);
    }

    /// <summary>The thread id is taken from both ordinary and reverted rollout names.</summary>
    [Theory]
    [InlineData("rollout-2026-12-09T10-00-00-" + _threadId + ".jsonl", _threadId)]
    [InlineData("rollout-2026-12-09T10-00-00-" + _threadId + "_01a1799e-0000-7000-8000-000000000002.jsonl", _threadId)]
    [InlineData("rollout-2026-12-09T10-00-00-" + _threadId + ".jsonl.zst", null)]
    [InlineData("history.jsonl", null)]
    public void ThreadIdFromRolloutNameParsesKnownShapes(string fileName, string? expected)
    {
        Assert.Equal(expected, CodexProvider.ThreadIdFromRolloutName(fileName));
    }

    /// <summary>A held writer lock with a plain rollout is a live session; a released lock is not.</summary>
    [Fact]
    public async Task ProviderListsThreadsWithHeldLocks()
    {
        WriteLock(_threadId);
        WriteLock("01a1799e-0000-7000-8000-000000000009");
        WriteRollout(SessionMeta(parent: null) + "\n" + TurnContext("gpt-5.5-codex") + "\n" + Event("task_started") + "\n");
        var held = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { _threadId };
        var provider = new CodexProvider(
            NullLogger<CodexProvider>.Instance,
            _root,
            isLockHeld: path => held.Contains(Path.GetFileNameWithoutExtension(path)));

        var session = Assert.Single(await provider.GetSessionsAsync(CancellationToken.None));

        Assert.Equal(AgentKind.Codex, session.Agent);
        Assert.Equal(_threadId, session.SessionId);
        Assert.Equal("demo-project", session.Title);
        Assert.Equal(AgentSessionState.Working, session.State);
        Assert.Equal("gpt-5.5-codex", session.Model);

        held.Clear();
        Assert.Empty(await provider.GetSessionsAsync(CancellationToken.None));
    }

    /// <summary>Sub-agent threads are not listed on their own.</summary>
    [Fact]
    public async Task ProviderHidesSubagents()
    {
        WriteLock(_threadId);
        WriteRollout(SessionMeta(parent: "01a1799e-0000-7000-8000-0000000000ff") + "\n");
        var provider = new CodexProvider(NullLogger<CodexProvider>.Instance, _root, isLockHeld: _ => true);

        Assert.Empty(await provider.GetSessionsAsync(CancellationToken.None));
    }

    /// <summary>Without a Codex home there are no sessions and no errors.</summary>
    [Fact]
    public async Task ProviderReturnsEmptyWhenCodexIsMissing()
    {
        var provider = new CodexProvider(NullLogger<CodexProvider>.Instance, Path.Combine(_root, "missing"));

        Assert.Empty(await provider.GetSessionsAsync(CancellationToken.None));
    }

    /// <summary>Codex builds without writer locks fall back to recently written rollouts.</summary>
    [Fact]
    public async Task ProviderFallsBackToRecentRolloutsWithoutLocks()
    {
        var path = WriteRollout(SessionMeta(parent: null) + "\n");
        var now = new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);

        var fresh = new CodexProvider(NullLogger<CodexProvider>.Instance, _root, time: new FixedTime(now.AddMinutes(1)));
        Assert.Single(await fresh.GetSessionsAsync(CancellationToken.None));

        var stale = new CodexProvider(NullLogger<CodexProvider>.Instance, _root, time: new FixedTime(now.AddHours(1)));
        Assert.Empty(await stale.GetSessionsAsync(CancellationToken.None));
    }

    /// <summary>The real lock check sees a lock held by another handle and never takes the lock itself.</summary>
    [Fact]
    public void IsLockHeldDetectsAnOsLock()
    {
        var path = WriteLock(_threadId);
        Assert.False(CodexProvider.IsLockHeld(path));

        using (var holder = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
        {
            holder.Lock(0, long.MaxValue);
            Assert.True(CodexProvider.IsLockHeld(path));
        }

        Assert.False(CodexProvider.IsLockHeld(path));
        Assert.False(CodexProvider.IsLockHeld(Path.Combine(_root, "missing.lock")));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static void Process(CodexRolloutReader reader, string line) => reader.ProcessLine(Encoding.UTF8.GetBytes(line));

    private static string SessionMeta(string? parent) =>
        "{\"timestamp\":\"2026-12-09T10:00:00Z\",\"type\":\"session_meta\",\"payload\":{\"id\":\"" + _threadId
        + "\",\"timestamp\":\"2026-12-09T10:00:00Z\",\"cwd\":\"" + _cwd.Replace(@"\", @"\\", StringComparison.Ordinal)
        + "\",\"originator\":\"codex_cli_rs\",\"source\":\"cli\""
        + (parent is null ? string.Empty : ",\"parent_thread_id\":\"" + parent + "\"") + "}}";

    private static string TurnContext(string model) =>
        "{\"timestamp\":\"2026-12-09T10:00:01Z\",\"type\":\"turn_context\",\"payload\":{\"cwd\":\""
        + _cwd.Replace(@"\", @"\\", StringComparison.Ordinal) + "\",\"model\":\"" + model + "\"}}";

    private static string Event(string type) =>
        "{\"timestamp\":\"2026-12-09T10:00:02Z\",\"type\":\"event_msg\",\"payload\":{\"type\":\"" + type + "\",\"turn_id\":\"t1\"}}";

    private static string ToolCall(string type, string name) =>
        "{\"timestamp\":\"2026-12-09T10:00:03Z\",\"type\":\"response_item\",\"payload\":{\"type\":\"" + type
        + "\",\"name\":\"" + name + "\",\"call_id\":\"c1\",\"input\":\"<synthetic>\"}}";

    private static string TokenCount(long input, long cached, long output) =>
        "{\"timestamp\":\"2026-12-09T10:00:04Z\",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":{\"total_token_usage\":{"
        + $"\"input_tokens\":{input},\"cached_input_tokens\":{cached},\"cache_write_input_tokens\":0,\"output_tokens\":{output},"
        + $"\"reasoning_output_tokens\":0,\"total_tokens\":{input + output}" + "}}}}";

    private string WriteRollout(string content)
    {
        var dir = Path.Combine(_root, "sessions", "2026", "12", "09");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"rollout-2026-12-09T10-00-00-{_threadId}.jsonl");
        File.WriteAllText(path, content);
        return path;
    }

    private string WriteLock(string threadId)
    {
        var dir = Path.Combine(_root, "thread-writer-locks");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, ".coordination.lock"), string.Empty);
        var path = Path.Combine(dir, threadId + ".lock");
        File.WriteAllText(path, string.Empty);
        return path;
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
