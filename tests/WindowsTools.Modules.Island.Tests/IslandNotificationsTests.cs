using WindowsTools.Core.Activities;
using WindowsTools.Modules.Island.Notifications;
using Xunit;

namespace WindowsTools.Modules.Island.Tests;

/// <summary>Tests filtering, Do Not Disturb respect, permission notices, and teardown for Island notifications.</summary>
public sealed class IslandNotificationsTests
{
    /// <summary>Verifies app exclusion filtering, notification publishing, and clean listener detachment on stop.</summary>
    [Fact]
    public async Task PublishesNewNotificationsAppliesAppFilterAndStopsCleanly()
    {
        var hub = new ActivityHub();
        var source = new FakeNotificationSource { AccessState = NotificationAccessState.Allowed };

        await using var module = new IslandModule(hub, mediaSessionSource: null, notificationSource: source);
        await module.StartAsync(CancellationToken.None);

        var service = module.NotificationService;
        Assert.NotNull(service);
        await service.UpdateSettingsAsync(true, true, ["Teams"]);

        source.Items.Add(new SystemNotificationItem(101, "com.teams", "Microsoft Teams", "Standup", "Starting", DateTimeOffset.UtcNow));
        source.RaiseChanged();
        await WaitUntilAsync(() => source.FetchCount >= 2);
        Assert.DoesNotContain(hub.Activities, a => a.Id == IslandNotificationService.ActivityId);

        source.Items.Add(new SystemNotificationItem(102, "com.mail", "Mail", "Invoice", "Paid", DateTimeOffset.UtcNow));
        source.RaiseChanged();
        await WaitUntilAsync(() => hub.Activities.Any(a => a.Id == IslandNotificationService.ActivityId));

        var activity = Assert.Single(hub.Activities, a => a.Id == IslandNotificationService.ActivityId);
        Assert.Equal("Invoice", activity.Title);

        await module.StopAsync(CancellationToken.None);
        Assert.False(source.IsStarted);
        Assert.Equal(0, source.SubscriberCount);
        Assert.DoesNotContain(hub.Activities, a => a.Id == IslandNotificationService.ActivityId);
    }

    /// <summary>Verifies Do Not Disturb suppression and guidance notice when Windows permission is denied.</summary>
    [Fact]
    public async Task RespectsDoNotDisturbAndExplainsDeniedPermission()
    {
        var hub = new ActivityHub();
        var source = new FakeNotificationSource { AccessState = NotificationAccessState.Denied };

        await using var service = new IslandNotificationService(hub, source);
        await service.StartAsync(CancellationToken.None);

        var permissionActivity = Assert.Single(hub.Activities, a => a.Id == IslandNotificationService.ActivityId);
        Assert.Equal(ActivityState.WaitingForUser, permissionActivity.State);

        source.AccessState = NotificationAccessState.Allowed;
        source.DoNotDisturb = true;
        source.Items.Add(new SystemNotificationItem(201, "com.chat", "Slack", "Ping", "Hey", DateTimeOffset.UtcNow));
        await service.RefreshAsync(isInitialBaseline: false);
        Assert.DoesNotContain(hub.Activities, a => a.Id == IslandNotificationService.ActivityId);

        source.DoNotDisturb = false;
        source.Items.Add(new SystemNotificationItem(202, "com.chat", "Slack", "Urgent", "Check PR", DateTimeOffset.UtcNow));
        await service.RefreshAsync(isInitialBaseline: false);
        var active = Assert.Single(hub.Activities, a => a.Id == IslandNotificationService.ActivityId);
        Assert.Equal("Urgent", active.Title);

        await service.StopAsync(CancellationToken.None);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 40 && !condition(); i++)
        {
            await Task.Delay(25);
        }
    }

    private sealed class FakeNotificationSource : ISystemNotificationSource
    {
        private EventHandler? _changed;
        public NotificationAccessState AccessState { get; set; } = NotificationAccessState.Allowed;
        public bool DoNotDisturb { get; set; }
        public bool IsStarted { get; private set; }
        public int FetchCount { get; private set; }
        public int SubscriberCount { get; private set; }
        public List<SystemNotificationItem> Items { get; } = [];

        public event EventHandler? Changed
        {
            add { _changed += value; SubscriberCount++; }
            remove { _changed -= value; SubscriberCount = Math.Max(0, SubscriberCount - 1); }
        }

        public void RaiseChanged() => _changed?.Invoke(this, EventArgs.Empty);
        public NotificationAccessState GetAccessState() => AccessState;
        public Task<NotificationAccessState> RequestAccessAsync(CancellationToken ct) => Task.FromResult(AccessState);
        public bool IsDoNotDisturbActive() => DoNotDisturb;

        public Task<IReadOnlyList<SystemNotificationItem>> GetNotificationsAsync(CancellationToken ct)
        {
            FetchCount++;
            return Task.FromResult<IReadOnlyList<SystemNotificationItem>>(Items.OrderByDescending(i => i.ReceivedAtUtc).ToList());
        }

        public Task StartAsync(CancellationToken ct) { IsStarted = true; return Task.CompletedTask; }
        public Task StopAsync(CancellationToken ct) { IsStarted = false; return Task.CompletedTask; }
        public ValueTask DisposeAsync() => new(StopAsync(CancellationToken.None));
    }
}
