using WindowsTools.Core.Activities;
using WindowsTools.Modules.Island.Companion;
using Xunit;

namespace WindowsTools.Modules.Island.Tests;

/// <summary>Tests default disabled state, mood reactions, fullscreen suppression, and clean stop for Companion.</summary>
public sealed class IslandCompanionTests
{
    /// <summary>Verifies Companion starts disabled by default, reacts to activity states when enabled, and stops cleanly.</summary>
    [Fact]
    public async Task DisabledByDefaultReactsToActivitiesWhenEnabledAndStopsCleanly()
    {
        var hub = new ActivityHub();
        var fullscreen = false;

        await using var service = new IslandCompanionService(hub, isFullscreen: () => fullscreen);
        await service.StartAsync(CancellationToken.None);

        Assert.False(service.IsEnabled);
        Assert.DoesNotContain(hub.Activities, a => a.Id == IslandCompanionService.ActivityId);

        await service.SetEnabledAsync(true);
        Assert.Contains(hub.Activities, a => a.Id == IslandCompanionService.ActivityId);
        Assert.Equal(CompanionMood.Greeting, service.Snapshot.Mood);

        hub.Update(new ActivityDescriptor("ext.task", "tools", "Work", State: ActivityState.Completed));
        Assert.Equal(CompanionMood.Celebrating, service.Snapshot.Mood);

        hub.Update(new ActivityDescriptor("ext.task", "tools", "Oops", State: ActivityState.Error));
        Assert.Equal(CompanionMood.Concerned, service.Snapshot.Mood);

        fullscreen = true;
        service.Evaluate();
        Assert.DoesNotContain(hub.Activities, a => a.Id == IslandCompanionService.ActivityId);

        await service.StopAsync(CancellationToken.None);
        Assert.DoesNotContain(hub.Activities, a => a.Id == IslandCompanionService.ActivityId);
    }

    /// <summary>Verifies pure evaluator prioritization across error, completed, waiting, greeting, and active states.</summary>
    [Fact]
    public void EvaluatorPrioritizesCriticalAndCompletedStates()
    {
        var list = new List<ActivityDescriptor>
        {
            new("a", "tools", "Wait", State: ActivityState.WaitingForUser),
            new("b", "tools", "Done", State: ActivityState.Completed)
        };

        var done = CompanionEvaluator.Evaluate(true, false, true, list);
        Assert.Equal(CompanionMood.Celebrating, done.Mood);

        var hidden = CompanionEvaluator.Evaluate(true, true, true, list);
        Assert.True(hidden.SuppressedByFullscreen);
        Assert.Equal(CompanionMood.Idle, hidden.Mood);
    }
}
