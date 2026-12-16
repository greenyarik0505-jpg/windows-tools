using System.Globalization;
using WindowsTools.Core.Activities;
using Xunit;

namespace WindowsTools.Core.Tests;

/// <summary>
/// Tests for <see cref="ActivityDescriptor.Metadata"/> and <see cref="ActivityMetadata"/>.
/// </summary>
public sealed class ActivityMetadataTests
{
    /// <summary>
    /// Verifies that the descriptor keeps its own copy, so a publisher mutating its dictionary cannot change it.
    /// </summary>
    [Fact]
    public void MetadataIsCopiedAndImmutable()
    {
        var source = new Dictionary<string, string> { [ActivityMetadataKeys.Model] = "model-a" };
        var activity = new ActivityDescriptor("a1", "agents", "Session", Metadata: source);
        var changed = activity with { Metadata = source };

        source[ActivityMetadataKeys.Model] = "model-b";

        Assert.Equal("model-a", activity.Metadata?[ActivityMetadataKeys.Model]);
        Assert.Equal("model-a", changed.Metadata?[ActivityMetadataKeys.Model]);
        Assert.False(activity.Metadata is IDictionary<string, string> { IsReadOnly: false });
    }

    /// <summary>
    /// Verifies value equality over metadata content, so pollers can skip unchanged snapshots with <c>==</c>.
    /// </summary>
    [Fact]
    public void EqualityComparesMetadataByContent()
    {
        static ActivityDescriptor Create(string tokens) => new(
            "a1",
            "agents",
            "Session",
            Metadata: new Dictionary<string, string> { [ActivityMetadataKeys.InputTokens] = tokens });

        Assert.Equal(Create("10"), Create("10"));
        Assert.Equal(Create("10").GetHashCode(), Create("10").GetHashCode());
        Assert.NotEqual(Create("10"), Create("11"));
        Assert.NotEqual(Create("10"), new ActivityDescriptor("a1", "agents", "Session"));
        Assert.Equal(new ActivityDescriptor("a1", "agents", "Session"), new ActivityDescriptor("a1", "agents", "Session"));
        Assert.NotEqual(new ActivityDescriptor("a1", "agents", "Session"), new ActivityDescriptor("a1", "agents", "Other"));
    }

    /// <summary>
    /// Verifies that typed readers parse invariant values regardless of the current culture.
    /// </summary>
    [Fact]
    public void TypedReadersParseInvariantValues()
    {
        var startedAt = new DateTimeOffset(2026, 12, 9, 10, 30, 0, TimeSpan.FromHours(2));
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("uk-UA");
        try
        {
            var activity = new ActivityDescriptor("a1", "agents", "Session", Metadata: new Dictionary<string, string>
            {
                [ActivityMetadataKeys.Kind] = ActivityKinds.AgentSession,
                [ActivityMetadataKeys.OutputTokens] = "12345",
                [ActivityMetadataKeys.CostUsd] = "1.25",
                [ActivityMetadataKeys.CostIsEstimate] = "true",
                [ActivityMetadataKeys.StartedAt] = startedAt.ToString("O", CultureInfo.InvariantCulture),
            });

            Assert.True(activity.IsKind(ActivityKinds.AgentSession));
            Assert.False(activity.IsKind(ActivityKinds.DailySummary));
            Assert.True(activity.TryGetInt64(ActivityMetadataKeys.OutputTokens, out var tokens));
            Assert.Equal(12345, tokens);
            Assert.True(activity.TryGetDecimal(ActivityMetadataKeys.CostUsd, out var cost));
            Assert.Equal(1.25m, cost);
            Assert.True(activity.TryGetBoolean(ActivityMetadataKeys.CostIsEstimate, out var isEstimate));
            Assert.True(isEstimate);
            Assert.True(activity.TryGetDateTimeOffset(ActivityMetadataKeys.StartedAt, out var parsed));
            Assert.Equal(startedAt, parsed);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    /// <summary>
    /// Verifies that readers fail safely on missing metadata, missing keys and malformed values.
    /// </summary>
    [Fact]
    public void TypedReadersRejectMissingOrMalformedValues()
    {
        var empty = new ActivityDescriptor("a1", "agents", "Session");
        var malformed = empty with { Metadata = new Dictionary<string, string> { [ActivityMetadataKeys.InputTokens] = "1,5" } };

        Assert.False(empty.TryGetInt64(ActivityMetadataKeys.InputTokens, out _));
        Assert.False(empty.IsKind(ActivityKinds.AgentSession));
        Assert.False(malformed.TryGetInt64(ActivityMetadataKeys.InputTokens, out _));
        Assert.False(malformed.TryGetDecimal(ActivityMetadataKeys.CostUsd, out _));
        Assert.False(malformed.TryGetDateTimeOffset(ActivityMetadataKeys.InputTokens, out _));
    }

    /// <summary>
    /// Verifies that a daily summary stays in the hub independently of session activities and is refreshed in place.
    /// </summary>
    [Fact]
    public void DailySummaryOutlivesClosedSessions()
    {
        var hub = new ActivityHub();
        var summaryMetadata = new Dictionary<string, string>
        {
            [ActivityMetadataKeys.Kind] = ActivityKinds.DailySummary,
            [ActivityMetadataKeys.SessionCount] = "1",
        };
        using var summary = hub.Publish(new ActivityDescriptor(
            "today", "agents", "Today", Priority: ActivityPriority.Low, State: ActivityState.Completed, Metadata: summaryMetadata));
        var session = hub.Publish(new ActivityDescriptor("s1", "agents", "Session", Priority: ActivityPriority.High));

        session.Dispose();
        summaryMetadata[ActivityMetadataKeys.SessionCount] = "2";
        Assert.True(hub.TryUpdate(new ActivityDescriptor(
            "today", "agents", "Today", Priority: ActivityPriority.Low, State: ActivityState.Completed, Metadata: summaryMetadata)));

        var remaining = Assert.Single(hub.Activities);
        Assert.True(remaining.IsKind(ActivityKinds.DailySummary));
        Assert.True(remaining.TryGetInt64(ActivityMetadataKeys.SessionCount, out var count));
        Assert.Equal(2, count);
    }
}
