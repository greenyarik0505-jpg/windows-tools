using Microsoft.Extensions.Logging.Abstractions;
using WindowsTools.Core.Activities;
using Xunit;

namespace WindowsTools.Modules.Agents.Tests;

/// <summary>Tests for the tray flyout summary and the per-agent on/off toggles.</summary>
public sealed class AgentsFlyoutTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Sessions that need the user come first, then working ones, newest first within a state.</summary>
    [Fact]
    public void SummaryOrdersRowsByUrgency()
    {
        var summary = AgentsFlyoutSummary.Build(
            [
                Session("idle", AgentSessionState.Idle, _now),
                Session("old-work", AgentSessionState.Working, _now.AddMinutes(-5)),
                Session("waiting", AgentSessionState.WaitingForUser, _now.AddMinutes(-9)) with { CurrentAction = "Bash" },
                Session("new-work", AgentSessionState.Working, _now),
            ],
            [],
            _now,
            TimeZoneInfo.Utc);

        Assert.Equal(["waiting", "new-work", "old-work", "idle"], summary.Rows.Select(r => r.Title));
        Assert.Equal("ClaudeCode:waiting", summary.Rows[0].Key);
        Assert.EndsWith("· Bash", summary.Rows[0].Status, StringComparison.Ordinal);
        Assert.True(summary.HasContent);
    }

    /// <summary>A known cost is shown; an unknown one is left out instead of showing zero.</summary>
    [Fact]
    public void SummaryShowsCostOnlyWhenKnown()
    {
        var summary = AgentsFlyoutSummary.Build(
            [Session("a", AgentSessionState.Idle, _now) with { EstimatedCostUsd = 1.5m }, Session("b", AgentSessionState.Idle, _now.AddSeconds(-1))],
            [],
            _now,
            TimeZoneInfo.Utc);

        Assert.Contains("1", summary.Rows[0].Cost, StringComparison.Ordinal);
        Assert.Null(summary.Rows[1].Cost);
    }

    /// <summary>Each limit window becomes a bar with its level; nothing at all means no section.</summary>
    [Fact]
    public void SummaryMapsLimitWindowsToBars()
    {
        var limits = new PlanLimits(AgentKind.Codex, [new PlanLimitWindow("primary", 96, 300, _now.AddHours(1), _now), new PlanLimitWindow("secondary", 20, 10_080, null, _now)]);

        var summary = AgentsFlyoutSummary.Build([], [limits], _now, TimeZoneInfo.Utc);

        Assert.Collection(
            summary.Limits,
            bar =>
            {
                Assert.Equal(0.96, bar.Fraction, 3);
                Assert.Equal(PlanLimitLevel.Critical, bar.Level);
                Assert.StartsWith("Codex", bar.Label, StringComparison.Ordinal);
            },
            bar => Assert.Equal(PlanLimitLevel.Normal, bar.Level));
        Assert.True(summary.HasContent);
        Assert.False(AgentsFlyoutSummary.Build([], [], _now, TimeZoneInfo.Utc).HasContent);
    }

    /// <summary>The "today" line counts only sessions started on the local day and is hidden when there are none.</summary>
    [Fact]
    public void TodayLineCountsSessionsStartedToday()
    {
        var yesterday = Session("y", AgentSessionState.Idle, _now) with { StartedAt = _now.AddDays(-1), EstimatedCostUsd = 9m };
        var today = Session("t", AgentSessionState.Idle, _now) with { StartedAt = _now.AddHours(-1), EstimatedCostUsd = 2m };

        Assert.Null(AgentsFlyoutSummary.Build([yesterday], [], _now, TimeZoneInfo.Utc).Today);
        var line = AgentsFlyoutSummary.Build([yesterday, today], [], _now, TimeZoneInfo.Utc).Today;
        Assert.NotNull(line);
        Assert.Contains("2", line, StringComparison.Ordinal);
        Assert.DoesNotContain("9", line, StringComparison.Ordinal);
    }

    /// <summary>Only turned-off agents are reported as disabled.</summary>
    [Fact]
    public void ProviderSettingsListDisabledAgents()
    {
        var settings = new AgentProviderSettings { Codex = false };

        Assert.Equal([AgentKind.Codex], settings.Disabled());
        Assert.True(settings.IsEnabled(AgentKind.ClaudeCode));
        Assert.Empty(new AgentProviderSettings().Disabled());
    }

    /// <summary>A turned-off agent is not polled, its sessions and hook events disappear, and it returns when turned on.</summary>
    [Fact]
    public async Task HubHonoursDisabledAgents()
    {
        var activities = new ActivityHub();
        var claude = new CountingProvider(AgentKind.ClaudeCode, [Session("c", AgentSessionState.Working, _now)]);
        var codex = new CountingProvider(AgentKind.Codex, [Session("x", AgentSessionState.Working, _now) with { Agent = AgentKind.Codex }]);
        await using var hub = new AgentHub([claude, codex], activities, NullLogger<AgentHub>.Instance);

        await hub.PollOnceAsync(CancellationToken.None);
        Assert.Equal(2, hub.Sessions.Count);

        hub.SetDisabledAgents([AgentKind.ClaudeCode]);
        Assert.Equal(AgentKind.Codex, Assert.Single(hub.Sessions).Agent);
        Assert.Single(activities.Activities);

        await hub.PollOnceAsync(CancellationToken.None);
        hub.ApplyHookEvent(new ClaudeCode.ClaudeHookEvent("c", AgentSessionState.WaitingForUser, null, _now.AddYears(1)));
        Assert.Equal(1, claude.Polls);
        Assert.Single(hub.Sessions);

        hub.SetDisabledAgents([]);
        await hub.PollOnceAsync(CancellationToken.None);
        Assert.Equal(2, hub.Sessions.Count);
    }

    private static AgentSession Session(string id, AgentSessionState state, DateTimeOffset updated) => new(
        AgentKind.ClaudeCode, id, id, @"C:\x", state, null, null, default, _now.AddDays(-2), updated);

    private sealed class CountingProvider(AgentKind agent, IReadOnlyList<AgentSession> sessions) : IAgentProvider
    {
        public int Polls { get; private set; }

        public AgentKind Agent { get; } = agent;

        public Task<IReadOnlyList<AgentSession>> GetSessionsAsync(CancellationToken ct)
        {
            Polls++;
            return Task.FromResult(sessions);
        }
    }
}
