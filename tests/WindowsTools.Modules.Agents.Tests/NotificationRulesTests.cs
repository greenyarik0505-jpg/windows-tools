using System.Globalization;
using WindowsTools.Modules.Agents.Notifications;
using Xunit;

namespace WindowsTools.Modules.Agents.Tests;

/// <summary>
/// Tests for deciding which agent toasts to show.
/// </summary>
public sealed class NotificationRulesTests
{
    private static readonly DateTimeOffset _t0 = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
    private static readonly AgentNotificationSettings _all = new();

    /// <summary>Sessions already waiting and limits already high at startup are not announced.</summary>
    [Fact]
    public void FirstSnapshotIsBaseline()
    {
        var rules = new AgentNotificationRules();

        var result = rules.Evaluate([Session("a", AgentSessionState.WaitingForUser)], [Limits(90)], _all, _t0);

        Assert.Empty(result);
        Assert.Empty(rules.Evaluate([Session("a", AgentSessionState.WaitingForUser)], [Limits(90)], _all, _t0.AddSeconds(2)));
    }

    /// <summary>Entering "needs you" notifies once, not on every poll that still sees it.</summary>
    [Fact]
    public void WaitingNotifiesOncePerTransition()
    {
        var rules = Baseline(Session("a", AgentSessionState.Working));

        var first = rules.Evaluate([Session("a", AgentSessionState.WaitingForUser)], [], _all, _t0.AddSeconds(2));
        var again = rules.Evaluate([Session("a", AgentSessionState.WaitingForUser)], [], _all, _t0.AddSeconds(4));

        var toast = Assert.Single(first);
        Assert.Equal(AgentNotificationKind.NeedsYou, toast.Kind);
        Assert.Equal("a", toast.Session!.SessionId);
        Assert.Empty(again);
    }

    /// <summary>A session that flaps back into "needs you" within the cooldown stays quiet; later it notifies again.</summary>
    [Fact]
    public void FlappingIsDebounced()
    {
        var rules = Baseline(Session("a", AgentSessionState.Working));
        rules.Evaluate([Session("a", AgentSessionState.WaitingForUser)], [], _all, _t0.AddSeconds(2));
        rules.Evaluate([Session("a", AgentSessionState.Working)], [], _all, _t0.AddSeconds(4));

        Assert.Empty(rules.Evaluate([Session("a", AgentSessionState.WaitingForUser)], [], _all, _t0.AddSeconds(6)));

        rules.Evaluate([Session("a", AgentSessionState.Working)], [], _all, _t0.AddSeconds(40));
        Assert.Single(rules.Evaluate([Session("a", AgentSessionState.WaitingForUser)], [], _all, _t0.AddSeconds(42)));
    }

    /// <summary>A new session that appears already waiting is a transition too.</summary>
    [Fact]
    public void NewWaitingSessionNotifies()
    {
        var rules = Baseline();

        Assert.Single(rules.Evaluate([Session("b", AgentSessionState.WaitingForUser)], [], _all, _t0.AddSeconds(2)));
    }

    /// <summary>Only turns that ran at least the configured time are announced when they finish.</summary>
    [Fact]
    public void FinishedNeedsMinimumDuration()
    {
        var rules = Baseline(Session("short", AgentSessionState.Idle), Session("long", AgentSessionState.Idle));
        rules.Evaluate([Session("short", AgentSessionState.Idle), Session("long", AgentSessionState.Working)], [], _all, _t0.AddSeconds(10));
        rules.Evaluate([Session("short", AgentSessionState.Working), Session("long", AgentSessionState.Working)], [], _all, _t0.AddSeconds(50));

        var result = rules.Evaluate([Session("short", AgentSessionState.Idle), Session("long", AgentSessionState.Idle)], [], _all, _t0.AddSeconds(80));

        var toast = Assert.Single(result);
        Assert.Equal(AgentNotificationKind.TurnFinished, toast.Kind);
        Assert.Equal("long", toast.Session!.SessionId);
        Assert.Equal(TimeSpan.FromSeconds(70), toast.TurnDuration);
    }

    /// <summary>Waiting for a permission in the middle of a turn does not restart the turn's clock.</summary>
    [Fact]
    public void FinishedCountsWholeTurnIncludingWaits()
    {
        var rules = Baseline(Session("a", AgentSessionState.Idle));
        rules.Evaluate([Session("a", AgentSessionState.Working)], [], _all, _t0.AddSeconds(1));
        rules.Evaluate([Session("a", AgentSessionState.WaitingForUser)], [], _all, _t0.AddSeconds(30));
        rules.Evaluate([Session("a", AgentSessionState.Working)], [], _all, _t0.AddSeconds(50));

        var toast = Assert.Single(rules.Evaluate([Session("a", AgentSessionState.Idle)], [], _all, _t0.AddSeconds(61)));

        Assert.Equal(TimeSpan.FromSeconds(60), toast.TurnDuration);
    }

    /// <summary>A turn already running at startup counts from its last state change.</summary>
    [Fact]
    public void TurnRunningAtStartupCountsFromUpdatedAt()
    {
        var rules = Baseline(Session("a", AgentSessionState.Working, updatedAt: _t0.AddMinutes(-5)));

        var toast = Assert.Single(rules.Evaluate([Session("a", AgentSessionState.Idle)], [], _all, _t0.AddSeconds(2)));

        Assert.Equal(TimeSpan.FromSeconds(302), toast.TurnDuration);
    }

    /// <summary>Each kind of toast can be turned off on its own.</summary>
    [Fact]
    public void DisabledKindsStayQuiet()
    {
        var off = new AgentNotificationSettings { NeedsYou = false, TurnFinished = false, PlanLimits = false };
        var rules = Baseline(Session("a", AgentSessionState.Working, updatedAt: _t0.AddMinutes(-5)), Session("b", AgentSessionState.Idle));

        var result = rules.Evaluate(
            [Session("a", AgentSessionState.Idle), Session("b", AgentSessionState.WaitingForUser)],
            [Limits(96)],
            off,
            _t0.AddSeconds(2));

        Assert.Empty(result);
    }

    /// <summary>A limit toast comes at 80 % and again at 95 %, not on every poll, and again after the window resets.</summary>
    [Fact]
    public void LimitNotifiesOnEachRise()
    {
        var rules = Baseline();

        Assert.Equal(PlanLimitLevel.Near, Assert.Single(rules.Evaluate([], [Limits(81)], _all, _t0.AddSeconds(2))).Level);
        Assert.Empty(rules.Evaluate([], [Limits(85)], _all, _t0.AddSeconds(4)));
        Assert.Equal(PlanLimitLevel.Critical, Assert.Single(rules.Evaluate([], [Limits(95)], _all, _t0.AddSeconds(6))).Level);
        Assert.Empty(rules.Evaluate([], [Limits(10)], _all, _t0.AddSeconds(8)));
        Assert.Single(rules.Evaluate([], [Limits(82)], _all, _t0.AddSeconds(10)));
    }

    /// <summary>Toast text names the session and agent only.</summary>
    [Fact]
    public void TextUsesTitleAgentAndDuration()
    {
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        try
        {
            var session = Session("a", AgentSessionState.Idle);

            Assert.Equal(("project-a", "Claude Code needs you"), AgentNotificationText.Build(new(AgentNotificationKind.NeedsYou, AgentKind.ClaudeCode, session)));
            Assert.Equal(("project-a", "Claude Code finished after 3 min"), AgentNotificationText.Build(new(AgentNotificationKind.TurnFinished, AgentKind.ClaudeCode, session, TimeSpan.FromSeconds(200))));
            Assert.Equal("45 s", AgentNotificationText.Duration(TimeSpan.FromSeconds(45)));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    private static AgentNotificationRules Baseline(params AgentSession[] sessions)
    {
        var rules = new AgentNotificationRules();
        Assert.Empty(rules.Evaluate(sessions, [], _all, _t0));
        return rules;
    }

    private static AgentSession Session(string id, AgentSessionState state, DateTimeOffset? updatedAt = null) => new(
        AgentKind.ClaudeCode, id, "project-" + id, @"C:\src\" + id, state, null, null, default, _t0.AddHours(-1), updatedAt ?? _t0);

    private static PlanLimits Limits(double used) =>
        new(AgentKind.Codex, [new PlanLimitWindow("primary", used, 300, _t0.AddHours(3), _t0)]);
}
