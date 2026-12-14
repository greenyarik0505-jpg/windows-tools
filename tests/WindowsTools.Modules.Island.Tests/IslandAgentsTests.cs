using WindowsTools.Core.Activities;
using WindowsTools.Modules.Island.Agents;
using Xunit;

namespace WindowsTools.Modules.Island.Tests;

/// <summary>
/// Tests for how the Island maps agent activities to its list, summary, time labels and animation math.
/// </summary>
public sealed class IslandAgentsTests
{
    private static ActivityDescriptor Agent(string id, ActivityState state, ActivityPriority priority = ActivityPriority.High, string? subtitle = null) =>
        new(id, AgentSessionTracker.AgentsModuleId, $"project-{id}", subtitle, "", priority, state);

    /// <summary>
    /// Verifies only activities owned by the Agents module are listed and waiting sessions come first.
    /// </summary>
    [Fact]
    public void TrackerListsOnlyAgentActivitiesWithWaitingFirst()
    {
        var tracker = new AgentSessionTracker(new ManualTimeProvider());

        var sessions = tracker.Update(
        [
            Agent("a", ActivityState.Active),
            new ActivityDescriptor("timer", "island", "Timer"),
            Agent("b", ActivityState.Completed, ActivityPriority.Low),
            Agent("c", ActivityState.WaitingForUser, ActivityPriority.Critical, "Claude Code · Needs you · Bash"),
        ]);

        Assert.Equal(["c", "a", "b"], sessions.Select(static s => s.Id));
        Assert.Equal(
            [AgentIslandStatus.Waiting, AgentIslandStatus.Working, AgentIslandStatus.Idle],
            sessions.Select(static s => s.Status));
        Assert.Equal("Claude Code · Needs you · Bash", sessions[0].Detail);
        Assert.Null(sessions[1].Detail);
    }

    /// <summary>
    /// Verifies the status time is kept across updates with the same status and resets when the status changes.
    /// </summary>
    [Fact]
    public void TrackerKeepsStatusTimeUntilStatusChanges()
    {
        var clock = new ManualTimeProvider();
        var tracker = new AgentSessionTracker(clock);
        var start = clock.GetUtcNow();

        tracker.Update([Agent("a", ActivityState.Active, subtitle: "Read")]);
        clock.Advance(TimeSpan.FromSeconds(30));

        // Same status with a new detail line keeps the original time.
        var same = tracker.Update([Agent("a", ActivityState.Active, subtitle: "Bash")]);
        Assert.Equal(start, same[0].StatusSince);

        var waiting = tracker.Update([Agent("a", ActivityState.WaitingForUser, ActivityPriority.Critical)]);
        Assert.Equal(start + TimeSpan.FromSeconds(30), waiting[0].StatusSince);
    }

    /// <summary>
    /// Verifies a session that disappears and comes back starts a fresh status time.
    /// </summary>
    [Fact]
    public void TrackerForgetsRemovedSessions()
    {
        var clock = new ManualTimeProvider();
        var tracker = new AgentSessionTracker(clock);

        tracker.Update([Agent("a", ActivityState.Active)]);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Empty(tracker.Update([]));

        clock.Advance(TimeSpan.FromMinutes(1));
        var again = tracker.Update([Agent("a", ActivityState.Active)]);
        Assert.Equal(clock.GetUtcNow(), again[0].StatusSince);
    }

    /// <summary>
    /// Verifies the published primary action is passed through untouched so a row can invoke it.
    /// </summary>
    [Fact]
    public void TrackerPassesThroughPrimaryAction()
    {
        var invoked = 0;
        var tracker = new AgentSessionTracker(new ManualTimeProvider());

        var sessions = tracker.Update(
        [
            Agent("a", ActivityState.Active) with { OnPrimaryAction = () => invoked++ },
            Agent("b", ActivityState.Active),
        ]);

        sessions.Single(static s => s.Id == "a").OnPrimaryAction!.Invoke();
        Assert.Equal(1, invoked);
        Assert.Null(sessions.Single(static s => s.Id == "b").OnPrimaryAction);
    }

    /// <summary>
    /// Verifies the view model exposes agent sessions and keeps them in sync with the hub.
    /// </summary>
    [Fact]
    public void ViewModelTracksAgentSessionsFromHub()
    {
        var hub = new ActivityHub();
        using var vm = new IslandViewModel(hub, new ManualTimeProvider());

        using var timer = hub.Publish(new ActivityDescriptor("timer", "island", "Timer"));
        var agent = hub.Publish(Agent("a", ActivityState.Active));
        hub.Update(Agent("b", ActivityState.WaitingForUser, ActivityPriority.Critical));

        Assert.Equal(["b", "a"], vm.AgentSessions.Select(static s => s.Id));
        Assert.Equal(new AgentSessionSummary(1, 1, 0), AgentSessionSummary.From(vm.AgentSessions));

        agent.Dispose();
        hub.Remove(AgentSessionTracker.AgentsModuleId, "b");
        Assert.Empty(vm.AgentSessions);
    }

    /// <summary>
    /// Verifies agent activities are recognized only by the Agents owner id.
    /// </summary>
    [Fact]
    public void IsAgentActivityMatchesOwnerIdOnly()
    {
        Assert.True(AgentSessionTracker.IsAgentActivity(new ActivityDescriptor("x", "Agents", "T")));
        Assert.False(AgentSessionTracker.IsAgentActivity(new ActivityDescriptor("agents", "island", "T")));
        Assert.False(AgentSessionTracker.IsAgentActivity(null));
    }

    /// <summary>
    /// Verifies the elapsed-time buckets used by the "12 s ago" labels.
    /// </summary>
    [Theory]
    [InlineData(-5, AgentElapsedUnit.JustNow, 0)]
    [InlineData(0.4, AgentElapsedUnit.JustNow, 0)]
    [InlineData(12.9, AgentElapsedUnit.Seconds, 12)]
    [InlineData(59, AgentElapsedUnit.Seconds, 59)]
    [InlineData(60, AgentElapsedUnit.Minutes, 1)]
    [InlineData(3599, AgentElapsedUnit.Minutes, 59)]
    [InlineData(7300, AgentElapsedUnit.Hours, 2)]
    public void ElapsedBucketPicksUnit(double seconds, AgentElapsedUnit unit, long value)
    {
        Assert.Equal((unit, value), AgentElapsedFormatter.Bucket(TimeSpan.FromSeconds(seconds)));
    }

    /// <summary>
    /// Verifies formatted labels contain the number and the summary skips zero counts.
    /// </summary>
    [Fact]
    public void FormatterProducesLabelsAndSummary()
    {
        Assert.Contains("12", AgentElapsedFormatter.Format(TimeSpan.FromSeconds(12)), StringComparison.Ordinal);

        var summary = AgentElapsedFormatter.FormatSummary(new AgentSessionSummary(1, 0, 2));
        Assert.Contains("1", summary, StringComparison.Ordinal);
        Assert.Contains("2", summary, StringComparison.Ordinal);
        Assert.Contains(" · ", summary, StringComparison.Ordinal);
        Assert.Equal(string.Empty, AgentElapsedFormatter.FormatSummary(default));
    }

    /// <summary>
    /// Verifies easing curves start at 0, end at 1, and decelerate (ahead of linear in the middle).
    /// </summary>
    [Fact]
    public void EasingCurvesHitEndpointsAndDecelerate()
    {
        Assert.Equal(0, IslandMotion.Decelerate(0));
        Assert.Equal(1, IslandMotion.Decelerate(1));
        Assert.Equal(0, IslandMotion.EasyEase(-1));
        Assert.Equal(1, IslandMotion.EasyEase(2));
        Assert.True(IslandMotion.Decelerate(0.3) > 0.6);
        Assert.InRange(IslandMotion.EasyEase(0.5), 0.49, 0.51);

        var previous = 0.0;
        for (var t = 0.05; t <= 1.0; t += 0.05)
        {
            var value = IslandMotion.Decelerate(t);
            Assert.True(value >= previous, "Easing must be monotonic.");
            previous = value;
        }
    }

    /// <summary>
    /// Verifies interpolation and progress math used by the window size animation.
    /// </summary>
    [Fact]
    public void SizeInterpolationAndProgress()
    {
        Assert.Equal(220, IslandMotion.Lerp(220, 400, 0));
        Assert.Equal(310, IslandMotion.Lerp(220, 400, 0.5));
        Assert.Equal(400, IslandMotion.Lerp(220, 400, 1));
        Assert.Equal(0.5, IslandMotion.Progress(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200)));
        Assert.Equal(1, IslandMotion.Progress(TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(200)));
        Assert.Equal(1, IslandMotion.Progress(TimeSpan.Zero, TimeSpan.Zero));
    }

    /// <summary>
    /// Verifies the agents card grows with sessions and caps its height so five or more sessions scroll.
    /// </summary>
    [Fact]
    public void AgentCardHeightGrowsThenCaps()
    {
        var one = IslandMotion.AgentCardHeight(1, hasIndicators: false);
        var three = IslandMotion.AgentCardHeight(3, hasIndicators: false);
        var five = IslandMotion.AgentCardHeight(5, hasIndicators: false);
        var twenty = IslandMotion.AgentCardHeight(20, hasIndicators: false);

        Assert.Equal(one, IslandMotion.AgentCardHeight(0, hasIndicators: false));
        Assert.True(three > one);
        Assert.True(five > three);
        Assert.Equal(five, twenty);
        Assert.True(IslandMotion.AgentCardHeight(2, hasIndicators: true) > IslandMotion.AgentCardHeight(2, hasIndicators: false));
    }

    /// <summary>
    /// Verifies IslandViewModel stays visible when idle, hides only in fullscreen, and summarizes sessions across different programs.
    /// </summary>
    [Fact]
    public void IslandViewModelTracksMultiProgramAgentSummaryAndIdleVisibility()
    {
        var hub = new ActivityHub();
        using var vm = new IslandViewModel(hub, new ManualTimeProvider());

        Assert.True(vm.IsVisible);
        vm.SetFullscreenHidden(true);
        Assert.False(vm.IsVisible);
        vm.SetFullscreenHidden(false);
        Assert.True(vm.IsVisible);

        hub.Update(new ActivityDescriptor("agents:Antigravity:a1", "agents", "WindowsTools", "Antigravity · Working", "\uE99A", ActivityPriority.High, ActivityState.Active));
        hub.Update(new ActivityDescriptor("agents:OpenCode:o1", "agents", "MyApp", "OpenCode · Working · bash", "\uE99A", ActivityPriority.High, ActivityState.Active));
        hub.Update(new ActivityDescriptor("agents:ZCode:z1", "agents", "Auth", "ZCode · Needs you", "\uE99A", ActivityPriority.Critical, ActivityState.WaitingForUser));

        var summary = AgentSessionSummary.From(vm.AgentSessions);
        Assert.Equal(3, summary.Total);
        Assert.Equal(1, summary.Waiting);
        Assert.Equal(2, summary.Working);
        Assert.Equal("agents:ZCode:z1", vm.AgentSessions[0].Id);
    }

    /// <summary>
    /// Verifies duplicate sessions from the same project and provider collapse into one group with worst status.
    /// </summary>
    [Fact]
    public void GrouperCollapsesRepeatedProjectSessionsAndPreservesDistinctOnes()
    {
        var now = new DateTimeOffset(2026, 12, 14, 16, 0, 0, TimeSpan.Zero);
        AgentSessionView[] sessions =
        [
            new("a1", "zoom_bridge_agy_cwd", "Antigravity · Working", null, AgentIslandStatus.Working, now, null),
            new("a2", "zoom_bridge_agy_cwd", "Antigravity · Waiting", null, AgentIslandStatus.Waiting, now.AddSeconds(5), null),
            new("a3", "zoom_bridge_agy_cwd", "Antigravity · Idle", null, AgentIslandStatus.Idle, now.AddSeconds(10), null),
            new("c1", "zoom_bridge_agy_cwd", "Claude Code · Working", null, AgentIslandStatus.Working, now, null),
            new("o1", "MyApp", "OpenCode · Working", null, AgentIslandStatus.Working, now, null),
        ];

        var groups = AgentSessionGrouper.Group(sessions);

        Assert.Equal(3, groups.Count);
        Assert.True(groups[0].IsGroup);
        Assert.Equal(3, groups[0].Sessions.Count);
        Assert.Equal("Antigravity", groups[0].Provider);
        Assert.Equal(AgentIslandStatus.Waiting, groups[0].PrimaryStatus);

        Assert.False(groups[1].IsGroup);
        Assert.Equal("Claude Code", groups[1].Provider);
        Assert.False(groups[2].IsGroup);
        Assert.Equal("OpenCode", groups[2].Provider);
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
