using Microsoft.Extensions.Logging.Abstractions;
using WindowsTools.Core.Activities;
using WindowsTools.Modules.Agents.Terminal;
using Xunit;

namespace WindowsTools.Modules.Agents.Tests;

/// <summary>
/// Tests for finding and activating the terminal that hosts an agent.
/// </summary>
public sealed class TerminalJumpTests
{
    private static readonly DateTime _t0 = new(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// The walk goes agent → shell → terminal and stops at the first window, like
    /// claude.exe → pwsh.exe → WindowsTerminal.exe.
    /// </summary>
    [Fact]
    public void FindsNearestAncestorWithWindow()
    {
        var tree = Tree(
            new ProcessNode(30, 20, _t0.AddMinutes(2), 0),
            new ProcessNode(20, 10, _t0.AddMinutes(1), 0),
            new ProcessNode(10, 1, _t0, 0x1234),
            new ProcessNode(1, null, _t0.AddDays(-1), 0x9999));

        Assert.Equal(0x1234, TerminalJump.FindWindow(30, tree));
    }

    /// <summary>A parent id reused by a newer process is not followed.</summary>
    [Fact]
    public void StopsAtReusedParentId()
    {
        var tree = Tree(
            new ProcessNode(30, 20, _t0, 0),
            new ProcessNode(20, null, _t0.AddMinutes(5), 0x1234));

        Assert.Equal(0, TerminalJump.FindWindow(30, tree));
    }

    /// <summary>A cycle in broken data ends the walk instead of looping.</summary>
    [Fact]
    public void StopsOnCycle()
    {
        var tree = Tree(
            new ProcessNode(30, 20, _t0, 0),
            new ProcessNode(20, 30, _t0, 0));

        Assert.Equal(0, TerminalJump.FindWindow(30, tree));
    }

    /// <summary>With a window the terminal comes up; the folder is not opened.</summary>
    [Fact]
    public void ActivatesWindowWhenFound()
    {
        nint activated = 0;
        string? opened = null;
        var jump = new TerminalJump(NullLogger.Instance, Tree(new ProcessNode(30, null, _t0, 0x1234)), h => { activated = h; return true; }, p => { opened = p; return true; });

        Assert.Equal(JumpResult.Window, jump.Activate(Session(30)));
        Assert.Equal(0x1234, activated);
        Assert.Null(opened);
    }

    /// <summary>Without a window, or without a known process, the project folder opens instead of an error.</summary>
    [Fact]
    public void OpensFolderWhenNoWindow()
    {
        string? opened = null;
        var jump = new TerminalJump(NullLogger.Instance, Tree(new ProcessNode(30, null, _t0, 0)), _ => true, p => { opened = p; return true; });

        Assert.Equal(JumpResult.Folder, jump.Activate(Session(30)));
        Assert.Equal(@"C:\src\a", opened);
        Assert.Equal(JumpResult.Folder, jump.Activate(Session(null)));
    }

    /// <summary>A failing activation falls back to the folder too.</summary>
    [Fact]
    public void OpensFolderWhenActivationFails()
    {
        var jump = new TerminalJump(NullLogger.Instance, Tree(new ProcessNode(30, null, _t0, 0x1234)), _ => false, _ => true);

        Assert.Equal(JumpResult.Folder, jump.Activate(Session(30)));
    }

    /// <summary>Sessions get one stable click action, so unchanged sessions publish equal descriptors.</summary>
    [Fact]
    public async Task HubPublishesStableClickAction()
    {
        var clicked = new List<string>();
        var activities = new ActivityHub();
        var changes = 0;
        activities.ActivitiesChanged += (_, _) => changes++;
        var provider = new FixedProvider([new AgentSession(AgentKind.Codex, "s1", "a", @"C:\src\a", AgentSessionState.Working, null, null, default, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)]);
        var hub = new AgentHub([provider], activities, NullLogger<AgentHub>.Instance, activateSession: clicked.Add);

        await hub.PollOnceAsync(CancellationToken.None);
        await hub.PollOnceAsync(CancellationToken.None);

        Assert.Equal(1, changes);
        Assert.Single(activities.Activities).OnPrimaryAction!.Invoke();
        Assert.Equal(["Codex:s1"], clicked);
    }

    private static Func<int, ProcessNode?> Tree(params ProcessNode[] nodes) =>
        pid => nodes.FirstOrDefault(n => n.Pid == pid);

    private static AgentSession Session(int? pid) => new(
        AgentKind.ClaudeCode, "s", "a", @"C:\src\a", AgentSessionState.WaitingForUser, null, null, default, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)
    {
        ProcessId = pid,
    };

    private sealed class FixedProvider(IReadOnlyList<AgentSession> sessions) : IAgentProvider
    {
        public AgentKind Agent => AgentKind.Codex;

        public Task<IReadOnlyList<AgentSession>> GetSessionsAsync(CancellationToken ct) => Task.FromResult(sessions);
    }
}
