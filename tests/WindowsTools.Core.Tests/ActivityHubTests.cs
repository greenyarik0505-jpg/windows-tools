using WindowsTools.Core.Activities;
using Xunit;

namespace WindowsTools.Core.Tests;

/// <summary>
/// Tests for <see cref="ActivityHub"/>.
/// </summary>
public sealed class ActivityHubTests
{
    /// <summary>
    /// Verifies that activities are ordered by priority, WaitingForUser state, and recency.
    /// </summary>
    [Fact]
    public void HubOrdersByPriorityThenWaitingForUserThenRecency()
    {
        var hub = new ActivityHub();
        var notifications = 0;
        hub.ActivitiesChanged += (_, _) => notifications++;

        using var low = hub.Publish(new ActivityDescriptor("low", "mod-a", "Low"));
        using var normalActive = hub.Publish(new ActivityDescriptor("n1", "mod-b", "Normal Active", Priority: ActivityPriority.Normal));
        using var normalWaiting = hub.Publish(new ActivityDescriptor("n2", "mod-b", "Normal Waiting", Priority: ActivityPriority.Normal, State: ActivityState.WaitingForUser));
        using var high = hub.Publish(new ActivityDescriptor("high", "mod-c", "High", Priority: ActivityPriority.High));

        Assert.Equal(4, notifications);
        Assert.Equal("high", hub.PrimaryActivity?.Id);
        Assert.Equal(["high", "n2", "n1", "low"], hub.Activities.Select(static a => a.Id));
    }

    /// <summary>
    /// Verifies that updating an existing activity preserves ordering when priority and state do not change.
    /// </summary>
    [Fact]
    public void UpdatePreservesOrderWhenPriorityAndStateAreUnchanged()
    {
        var hub = new ActivityHub();
        using var first = hub.Publish(new ActivityDescriptor("a1", "agents", "First", Priority: ActivityPriority.High, Progress: 0.1));
        using var second = hub.Publish(new ActivityDescriptor("a2", "agents", "Second", Priority: ActivityPriority.High, Progress: 0.2));

        Assert.Equal(["a2", "a1"], hub.Activities.Select(static a => a.Id));

        hub.Update(new ActivityDescriptor("a1", "agents", "First", Priority: ActivityPriority.High, Progress: 0.5));
        Assert.Equal(["a2", "a1"], hub.Activities.Select(static a => a.Id));
    }

    /// <summary>
    /// Verifies that disposing an older handle does not remove a newer publication with the same key.
    /// </summary>
    [Fact]
    public void StaleHandleDisposeDoesNotRemoveNewerPublication()
    {
        var hub = new ActivityHub();
        var oldHandle = hub.Publish(new ActivityDescriptor("x", "tools", "Old"));
        using var newHandle = hub.Publish(new ActivityDescriptor("x", "tools", "New"));

        oldHandle.Dispose();

        Assert.Single(hub.Activities);
        Assert.Equal("New", hub.PrimaryActivity?.Title);

        newHandle.Dispose();
        Assert.Empty(hub.Activities);
    }

    /// <summary>
    /// Verifies that activities with identical IDs in different modules do not collide.
    /// </summary>
    [Fact]
    public void DifferentModulesWithSameActivityIdDoNotCollide()
    {
        var hub = new ActivityHub();
        using var fromTools = hub.Publish(new ActivityDescriptor("status", "tools", "Tools Status"));
        using var fromAgents = hub.Publish(new ActivityDescriptor("status", "agents", "Agents Status", Priority: ActivityPriority.High));

        Assert.Equal(2, hub.Activities.Count);

        hub.Remove("tools", "status");
        Assert.Single(hub.Activities);
        Assert.Equal("agents", hub.PrimaryActivity?.ModuleId);
    }

    /// <summary>
    /// Verifies that removing an unknown identifier is a safe no-op and subscriber exceptions are isolated.
    /// </summary>
    [Fact]
    public void RemoveUnknownIsNoOpAndSubscriberExceptionsAreIsolated()
    {
        var hub = new ActivityHub();
        var secondCalled = false;
        hub.ActivitiesChanged += (_, _) => throw new InvalidOperationException("Boom");
        hub.ActivitiesChanged += (_, _) => secondCalled = true;

        hub.Remove("missing");
        using var reg = hub.Publish(new ActivityDescriptor("a1", "agents", "Running"));

        Assert.True(secondCalled);
        Assert.Single(hub.Activities);
    }

    /// <summary>
    /// Verifies thread safety under concurrent Publish, Update, and Remove operations.
    /// </summary>
    [Fact]
    public async Task ConcurrentPublishUpdateAndRemoveAreThreadSafe()
    {
        var hub = new ActivityHub();
        var tasks = Enumerable.Range(0, 16).Select(i => Task.Run(() =>
        {
            for (var j = 0; j < 25; j++)
            {
                var id = $"item-{j % 5}";
                var moduleId = $"mod-{i}";
                using var handle = hub.Publish(new ActivityDescriptor(id, moduleId, $"Title {j}"));
                hub.Update(new ActivityDescriptor(id, moduleId, $"Updated {j}", Progress: 0.5));
                _ = hub.Activities;
                _ = hub.PrimaryActivity;
            }
        }));

        await Task.WhenAll(tasks);
        Assert.Empty(hub.Activities);
    }

    /// <summary>
    /// Verifies that TryUpdate changes a published activity in place and keeps its publication handle working.
    /// </summary>
    [Fact]
    public void TryUpdateChangesPublishedActivity()
    {
        var hub = new ActivityHub();
        var handle = hub.Publish(new ActivityDescriptor("t1", "island", "00:10"));

        var updated = hub.TryUpdate(new ActivityDescriptor("t1", "island", "00:09"));

        Assert.True(updated);
        Assert.Equal("00:09", hub.PrimaryActivity?.Title);
        handle.Dispose();
        Assert.Empty(hub.Activities);
    }

    /// <summary>
    /// Regression: a late tick after removal must not bring the activity back as an orphan nobody can remove.
    /// </summary>
    [Fact]
    public void TryUpdateDoesNotResurrectRemovedActivity()
    {
        var hub = new ActivityHub();
        var notifications = 0;
        hub.Publish(new ActivityDescriptor("t1", "island", "00:10")).Dispose();
        hub.ActivitiesChanged += (_, _) => notifications++;

        var updated = hub.TryUpdate(new ActivityDescriptor("t1", "island", "00:09"));

        Assert.False(updated);
        Assert.Empty(hub.Activities);
        Assert.Equal(0, notifications);
    }

    /// <summary>
    /// Verifies that TryUpdate is scoped by module, so another module's activity with the same id is not touched.
    /// </summary>
    [Fact]
    public void TryUpdateIsScopedByModule()
    {
        var hub = new ActivityHub();
        using var media = hub.Publish(new ActivityDescriptor("now", "media", "Song"));

        Assert.False(hub.TryUpdate(new ActivityDescriptor("now", "timers", "00:05")));
        Assert.Equal("Song", Assert.Single(hub.Activities).Title);
    }
}
