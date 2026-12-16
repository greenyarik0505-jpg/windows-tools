using System.Globalization;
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

    /// <summary>
    /// Verifies session metadata (model, tokens, estimated cost) and step transitions are tracked,
    /// while <see cref="ActivityKinds.DailySummary"/> is separated from live sessions and does not hijack the pill.
    /// </summary>
    [Fact]
    public void TrackerReadsMetadataStepHistoryAndSeparatesDailySummary()
    {
        var clock = new ManualTimeProvider();
        var hub = new ActivityHub();
        using var vm = new IslandViewModel(hub, clock);

        hub.Update(new ActivityDescriptor(
            "agents:daily-summary",
            "agents",
            "Today",
            Priority: ActivityPriority.Low,
            State: ActivityState.Completed,
            Metadata: new Dictionary<string, string>
            {
                [ActivityMetadataKeys.Kind] = ActivityKinds.DailySummary,
                [ActivityMetadataKeys.SessionCount] = "4",
                [ActivityMetadataKeys.InputTokens] = "12000",
                [ActivityMetadataKeys.OutputTokens] = "3400",
                [ActivityMetadataKeys.CacheReadTokens] = "50000",
                [ActivityMetadataKeys.CacheWriteTokens] = "1000",
                [ActivityMetadataKeys.CostUsd] = "1.85",
                [ActivityMetadataKeys.CostIsEstimate] = "true",
                [ActivityMetadataKeys.SummaryDate] = "2026-12-09",
            }));

        // Daily summary alone must not populate FeaturedActivity or AgentSessions.
        Assert.Null(vm.FeaturedActivity);
        Assert.Empty(vm.SecondaryActivities);
        Assert.Empty(vm.AgentSessions);
        Assert.NotNull(vm.AgentDailySummary);
        Assert.True(vm.AgentDailySummary!.IsFromAgentsModule);
        Assert.Equal(4, vm.AgentDailySummary.SessionCount);
        Assert.Equal(51000, vm.AgentDailySummary.Tokens.CacheTotal);
        Assert.Equal(1.85m, vm.AgentDailySummary.CostUsd);
        Assert.True(vm.AgentDailySummary.CostIsEstimate);
        Assert.Equal("2026-12-09", vm.AgentDailySummary.SummaryDate);

        hub.Update(new ActivityDescriptor(
            "agents:claude:1",
            "agents",
            "WindowsTools",
            "Claude Code · Read",
            "\uE99A",
            ActivityPriority.High,
            ActivityState.Active,
            Metadata: new Dictionary<string, string>
            {
                [ActivityMetadataKeys.Kind] = ActivityKinds.AgentSession,
                [ActivityMetadataKeys.AgentKind] = "ClaudeCode",
                [ActivityMetadataKeys.Model] = "claude-opus-4",
                [ActivityMetadataKeys.InputTokens] = "1500",
                [ActivityMetadataKeys.OutputTokens] = "420",
                [ActivityMetadataKeys.CacheReadTokens] = "8000",
                [ActivityMetadataKeys.CacheWriteTokens] = "200",
                [ActivityMetadataKeys.CostUsd] = "0.24",
                [ActivityMetadataKeys.CostIsEstimate] = "true",
            }));

        clock.Advance(TimeSpan.FromSeconds(15));

        hub.Update(new ActivityDescriptor(
            "agents:claude:1",
            "agents",
            "WindowsTools",
            "Claude Code · Bash",
            "\uE99A",
            ActivityPriority.Critical,
            ActivityState.WaitingForUser,
            Metadata: new Dictionary<string, string>
            {
                [ActivityMetadataKeys.Kind] = ActivityKinds.AgentSession,
                [ActivityMetadataKeys.AgentKind] = "ClaudeCode",
                [ActivityMetadataKeys.Model] = "claude-opus-4",
                [ActivityMetadataKeys.InputTokens] = "1800",
                [ActivityMetadataKeys.OutputTokens] = "500",
            }));

        Assert.Single(vm.AgentSessions);
        var session = vm.AgentSessions[0];
        Assert.Equal("ClaudeCode", session.AgentKind);
        Assert.Equal("claude-opus-4", session.Model);
        Assert.Equal(1800, session.Tokens!.Value.Input);
        Assert.Equal(500, session.Tokens!.Value.Output);
        Assert.NotNull(session.RecentSteps);
        Assert.Equal(2, session.RecentSteps!.Count);
        Assert.Equal(AgentIslandStatus.Waiting, session.RecentSteps[0].Status);
        Assert.Equal("Claude Code · Bash", session.RecentSteps[0].Detail);
        Assert.Equal(AgentIslandStatus.Working, session.RecentSteps[1].Status);
        Assert.Equal("Claude Code · Read", session.RecentSteps[1].Detail);
        Assert.Empty(vm.SecondaryActivities);
    }

    /// <summary>
    /// Verifies step history deduplicates repeated states, caps old entries, and builds/clears a fallback daily summary.
    /// </summary>
    [Fact]
    public void TrackerCapsRecentStepsAndAggregatesFallbackDailySummary()
    {
        var clock = new ManualTimeProvider();
        var tracker = new AgentSessionTracker(clock);

        IReadOnlyList<AgentSessionView> latest = [];
        for (var i = 0; i < 12; i++)
        {
            var step = $"Step {i}";
            // Repeating the same state and detail twice must not record a duplicate entry.
            tracker.Update([Agent("a", ActivityState.Active, subtitle: step)]);
            latest = tracker.Update([Agent("a", ActivityState.Active, subtitle: step)]);
            clock.Advance(TimeSpan.FromSeconds(5));
        }

        Assert.Single(latest);
        Assert.NotNull(latest[0].RecentSteps);
        Assert.Equal(8, latest[0].RecentSteps!.Count);
        Assert.Equal("Step 11", latest[0].RecentSteps![0].Detail);
        Assert.Equal("Step 4", latest[0].RecentSteps![7].Detail);

        // Without an explicit DailySummary activity, fallback aggregates live sessions and marks IsFromAgentsModule false.
        Assert.NotNull(tracker.DailySummary);
        Assert.False(tracker.DailySummary!.IsFromAgentsModule);
        Assert.Equal(1, tracker.DailySummary.SessionCount);

        // Removing all sessions without a published DailySummary clears the summary.
        Assert.Empty(tracker.Update([]));
        Assert.Null(tracker.DailySummary);
    }

    /// <summary>
    /// Verifies compact counters, token breakdowns, cost estimate markers, and daily summary text formatting.
    /// </summary>
    [Fact]
    public void DetailFormatterFormatsTokensCostEstimateAndDailySummary()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            Assert.Equal("950", AgentDetailFormatter.FormatCompactCount(950));
            Assert.Equal("1.5K", AgentDetailFormatter.FormatCompactCount(1_500));
            Assert.Equal("120K", AgentDetailFormatter.FormatCompactCount(120_000));
            Assert.Equal("2.5M", AgentDetailFormatter.FormatCompactCount(2_500_000));

            var tokens = new AgentTokenBreakdown(Input: 1_500, Output: 400, CacheRead: 8_000, CacheWrite: 200);
            Assert.Equal("In: 1.5K · Out: 400 · Cache: 8.2K", AgentDetailFormatter.FormatTokenBreakdown(tokens));
            Assert.Equal("Cache read: 8K · write: 200", AgentDetailFormatter.FormatCacheSplit(tokens));
            Assert.Null(AgentDetailFormatter.FormatCacheSplit(new AgentTokenBreakdown(100, 50, 0, 0)));

            Assert.Equal("~$0.24 (est.)", AgentDetailFormatter.FormatCost(0.24m, isEstimate: true));
            Assert.Equal("$0.24", AgentDetailFormatter.FormatCost(0.24m, isEstimate: false));
            Assert.Equal("$0.004", AgentDetailFormatter.FormatCost(0.004m, isEstimate: false));

            var exactSummary = new AgentDailySummary(
                "Today",
                SessionCount: 3,
                Tokens: tokens,
                CostUsd: 1.50m,
                CostIsEstimate: true,
                SummaryDate: "2026-12-09",
                IsFromAgentsModule: true);
            Assert.Equal("Today: 3 sess. · 10K tok. · ~$1.50 (est.)", AgentDetailFormatter.FormatDailySummaryText(exactSummary));

            var liveFallback = exactSummary with { Title = string.Empty, CostIsEstimate = false, IsFromAgentsModule = false };
            Assert.StartsWith("Today (est.): 3 sess.", AgentDetailFormatter.FormatDailySummaryText(liveFallback), StringComparison.Ordinal);
            Assert.Contains("(est.)", AgentDetailFormatter.FormatDailySummaryText(liveFallback), StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    /// <summary>
    /// Verifies card height reserves space for the daily summary strip and expands for the detail card.
    /// </summary>
    [Fact]
    public void AgentCardHeightAccountsForDailySummaryAndDetailCard()
    {
        var baseHeight = IslandMotion.AgentCardHeight(2, hasIndicators: false);
        var withSummary = IslandMotion.AgentCardHeight(2, hasIndicators: false, hasDailySummary: true);
        var detail = IslandMotion.AgentCardHeight(2, hasIndicators: false, isDetailOpen: true);
        var detailWithIndicators = IslandMotion.AgentCardHeight(2, hasIndicators: true, isDetailOpen: true);

        Assert.True(withSummary > baseHeight);
        Assert.True(detail > baseHeight);
        Assert.True(detailWithIndicators > detail);
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
