using System.Globalization;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using WindowsTools.Core.Activities;
using WindowsTools.Modules.Agents.Codex;
using Xunit;

namespace WindowsTools.Modules.Agents.Tests;

/// <summary>
/// Tests for plan limits. Codex fixtures are synthetic; their shape follows <c>RateLimitSnapshot</c> in the Codex source.
/// </summary>
public sealed class PlanLimitsTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

    /// <summary>The plan's windows are read from token_count events, also when the token info is null.</summary>
    [Fact]
    public void ReaderReadsRateLimits()
    {
        var reader = new CodexRolloutReader("unused");

        Process(reader, TokenCount("2026-12-09T10:00:00Z", """{"limit_id":"codex","primary":{"used_percent":42.5,"window_minutes":300,"resets_at":1796817600},"secondary":{"used_percent":10,"window_minutes":10080,"resets_at":1797300000}}"""));

        Assert.NotNull(reader.RateLimits);
        Assert.Collection(
            reader.RateLimits,
            w =>
            {
                Assert.Equal("primary", w.Id);
                Assert.Equal(42.5, w.UsedPercent);
                Assert.Equal(300, w.WindowMinutes);
                Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1796817600), w.ResetsAt);
                Assert.Equal(_now, w.ObservedAt);
            },
            w => Assert.Equal(10080, w.WindowMinutes));
    }

    /// <summary>Older Codex wrote a relative reset; other limit ids (per-model limits) are ignored.</summary>
    [Fact]
    public void ReaderHandlesOldFormatAndIgnoresOtherLimits()
    {
        var reader = new CodexRolloutReader("unused");

        Process(reader, TokenCount("2026-12-09T10:00:00Z", """{"primary":{"used_percent":5,"window_minutes":300,"resets_in_seconds":3600}}"""));
        Process(reader, TokenCount("2026-12-09T10:01:00Z", """{"limit_id":"codex_other","primary":{"used_percent":99,"window_minutes":300}}"""));
        Process(reader, TokenCount("2026-12-09T10:02:00Z", "null"));

        var window = Assert.Single(reader.RateLimits!);
        Assert.Equal(5, window.UsedPercent);
        Assert.Equal(_now.AddHours(1), window.ResetsAt);
    }

    /// <summary>A fresh reading is exact; an old one is an estimate; after the reset time usage is an estimated zero.</summary>
    [Fact]
    public void UsageAtMarksEstimates()
    {
        var window = new PlanLimitWindow("primary", 60, 300, _now.AddHours(2), _now);

        Assert.Equal((60d, false), window.UsageAt(_now.AddMinutes(5)));
        Assert.Equal((60d, true), window.UsageAt(_now.AddMinutes(30)));
        Assert.Equal((0d, true), window.UsageAt(_now.AddHours(2)));
    }

    /// <summary>Levels change at 80 % and 95 %.</summary>
    [Theory]
    [InlineData(79.9, PlanLimitLevel.Normal)]
    [InlineData(80, PlanLimitLevel.Near)]
    [InlineData(94.9, PlanLimitLevel.Near)]
    [InlineData(95, PlanLimitLevel.Critical)]
    [InlineData(120, PlanLimitLevel.Critical)]
    public void LevelFollowsThresholds(double used, PlanLimitLevel expected) =>
        Assert.Equal(expected, PlanLimitWindow.LevelOf(used));

    /// <summary>
    /// The reset shows only the time on the same local day and adds the weekday after midnight. The day is
    /// decided in the user's zone, so the same instants can be "today" in one zone and "tomorrow" in another.
    /// </summary>
    [Fact]
    public void FormatResetCrossesMidnightInLocalZone()
    {
        var culture = CultureInfo.GetCultureInfo("en-US");
        var kyiv = TimeZoneInfo.CreateCustomTimeZone("UTC+2", TimeSpan.FromHours(2), "UTC+2", "UTC+2");
        var now = new DateTimeOffset(2026, 12, 9, 20, 0, 0, TimeSpan.Zero);
        var reset = new DateTimeOffset(2026, 12, 9, 23, 30, 0, TimeSpan.Zero);

        Assert.Equal("11:30 PM", PlanLimitWindow.FormatReset(reset, now, TimeZoneInfo.Utc, culture));
        Assert.Equal("Thu 1:30 AM", PlanLimitWindow.FormatReset(reset, now, kyiv, culture));
    }

    /// <summary>
    /// Crossing 80 % and 95 % raises one event each; staying high raises nothing; after the reset and a refill the
    /// event comes again. The limits stay visible as one activity with a progress bar.
    /// </summary>
    [Fact]
    public async Task HubRaisesThresholdEventsOncePerRise()
    {
        var time = new MutableTime(_now);
        var provider = new LimitProvider();
        var activities = new ActivityHub();
        await using var hub = new AgentHub([provider], activities, NullLogger<AgentHub>.Instance, time: time);
        var events = new List<PlanLimitThresholdCrossed>();
        hub.LimitThresholdCrossed += (_, e) => events.Add(e);

        async Task PollAsync(double used, int resetHours = 5)
        {
            provider.PlanLimits = new PlanLimits(AgentKind.Codex, [new PlanLimitWindow("primary", used, 300, _now.AddHours(resetHours), time.GetUtcNow())]);
            await hub.PollOnceAsync(CancellationToken.None);
        }

        await PollAsync(50);
        await PollAsync(81);
        await PollAsync(85);
        await PollAsync(96);
        Assert.Equal([PlanLimitLevel.Near, PlanLimitLevel.Critical], events.Select(e => e.Level));

        var activity = Assert.Single(activities.Activities);
        Assert.Equal("agents:limits:Codex", activity.Id);
        Assert.Equal(0.96, activity.Progress!.Value, 3);
        Assert.Equal(ActivityPriority.High, activity.Priority);

        time.Now = _now.AddHours(5);
        await PollAsync(10, resetHours: 10);
        await PollAsync(82, resetHours: 10);
        Assert.Equal(3, events.Count);
        Assert.Equal(PlanLimitLevel.Near, events[^1].Level);
    }

    /// <summary>An exact value and an estimate look different.</summary>
    [Fact]
    public void ActivityMarksEstimates()
    {
        var previous = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        try
        {
            var limits = new PlanLimits(AgentKind.Codex, [new PlanLimitWindow("primary", 40, 300, _now.AddHours(1), _now)]);

            var exact = AgentHub.ToLimitActivity(limits, _now, TimeZoneInfo.Utc).Subtitle!;
            var estimate = AgentHub.ToLimitActivity(limits, _now.AddMinutes(30), TimeZoneInfo.Utc).Subtitle!;

            Assert.StartsWith("5 h: 40% used, 60% left, resets ", exact, StringComparison.Ordinal);
            Assert.StartsWith("5 h: ≈40% used, ≈60% left", estimate, StringComparison.Ordinal);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    private static void Process(CodexRolloutReader reader, string line) => reader.ProcessLine(Encoding.UTF8.GetBytes(line));

    private static string TokenCount(string timestamp, string rateLimits) =>
        $$$"""{"timestamp":"{{{timestamp}}}","type":"event_msg","payload":{"type":"token_count","info":null,"rate_limits":{{{rateLimits}}}}}""";

    private sealed class LimitProvider : IAgentProvider, IPlanLimitSource
    {
        public AgentKind Agent => AgentKind.Codex;

        public PlanLimits? PlanLimits { get; set; }

        public Task<IReadOnlyList<AgentSession>> GetSessionsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<AgentSession>>([]);
    }

    private sealed class MutableTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
