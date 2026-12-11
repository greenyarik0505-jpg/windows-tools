using System.Globalization;
using WindowsTools.Core.Activities;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Settings;
using WindowsTools.Core.Tray;
using WindowsTools.Modules.Island.Timers;
using Xunit;

namespace WindowsTools.Modules.Island.Tests;

/// <summary>
/// Unit tests for Island timers, stopwatch, focus sessions, sleep accuracy, persistence, and clean shutdown.
/// </summary>
public sealed class IslandTimerTests
{
    /// <inheritdoc/>
    [Fact]
    public async Task MultipleCountdownsPrioritizeNearestAndAlertOnCompletionAsync()
    {
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero));
        var hub = new ActivityHub();
        var alerts = new RecordingAlertPlayer();
        await using var service = new IslandTimerService(hub, alertPlayer: alerts, timeProvider: clock);
        await service.StartAsync();

        var longId = await service.StartCountdownAsync(TimeSpan.FromMinutes(15), "Tea");
        var shortId = await service.StartCountdownAsync(TimeSpan.FromMinutes(5), "Coffee");

        Assert.Equal(2, service.GetSnapshots().Count);
        Assert.NotNull(hub.PrimaryActivity);
        Assert.Contains("05:00 · Coffee", hub.PrimaryActivity.Title, StringComparison.Ordinal);

        // Simulate PC sleep for 6 minutes while timer is running.
        clock.Advance(TimeSpan.FromMinutes(6));
        service.EvaluateAndPublish();

        Assert.Single(alerts.Completed);
        Assert.Equal(shortId, alerts.Completed[0].Id);
        Assert.Equal(ActivityState.WaitingForUser, hub.PrimaryActivity?.State);
        Assert.Equal(ActivityPriority.High, hub.PrimaryActivity?.Priority);

        await service.RemoveAsync(shortId);
        Assert.Equal(ActivityState.Active, hub.PrimaryActivity?.State);
        Assert.Contains("09:00 · Tea", hub.PrimaryActivity?.Title, StringComparison.Ordinal);

        await service.RemoveAsync(longId);
        Assert.Null(hub.PrimaryActivity);
    }

    /// <inheritdoc/>
    [Fact]
    public async Task TimersSurviveRestartWithUtcDeadlinesAsync()
    {
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        var store = new InMemorySettingsStore();
        var hub1 = new ActivityHub();

        await using (var service1 = new IslandTimerService(hub1, store, timeProvider: clock))
        {
            await service1.StartAsync();
            await service1.StartCountdownAsync(TimeSpan.FromMinutes(10), "Restored");
            await service1.StopAsync();
            Assert.False(service1.IsTickLoopActive);
            Assert.Null(hub1.PrimaryActivity);
        }

        // Simulate 4 minutes passing while application was closed.
        clock.Advance(TimeSpan.FromMinutes(4));

        var hub2 = new ActivityHub();
        await using var service2 = new IslandTimerService(hub2, store, timeProvider: clock);
        await service2.StartAsync();

        var snapshots = service2.GetSnapshots();
        Assert.Single(snapshots);
        Assert.Equal("Restored", snapshots[0].Label);
        Assert.Equal(TimeSpan.FromMinutes(6), snapshots[0].DisplayDuration);
        Assert.Contains("06:00 · Restored", hub2.PrimaryActivity?.Title, StringComparison.Ordinal);
    }

    /// <inheritdoc/>
    [Fact]
    public async Task StopwatchMeasuresPauseAndResumeAccuratelyAsync()
    {
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.Zero));
        var hub = new ActivityHub();
        await using var service = new IslandTimerService(hub, timeProvider: clock);
        await service.StartAsync();

        var id = await service.StartOrToggleStopwatchAsync();
        clock.Advance(TimeSpan.FromSeconds(35));
        service.EvaluateAndPublish();

        Assert.Equal(TimeSpan.FromSeconds(35), service.GetSnapshots()[0].DisplayDuration);
        Assert.Contains("00:35", hub.PrimaryActivity?.Title, StringComparison.Ordinal);

        // Toggle pause via hotkey command and advance clock while paused.
        await service.TogglePrimaryAsync();
        clock.Advance(TimeSpan.FromMinutes(5));
        service.EvaluateAndPublish();

        Assert.Equal(ClockSessionState.Paused, service.GetSnapshots()[0].State);
        Assert.Equal(TimeSpan.FromSeconds(35), service.GetSnapshots()[0].DisplayDuration);
        Assert.False(service.IsTickLoopActive);

        // Resume and advance another 10s.
        await service.ResumeAsync(id);
        clock.Advance(TimeSpan.FromSeconds(10));
        service.EvaluateAndPublish();
        Assert.Equal(TimeSpan.FromSeconds(45), service.GetSnapshots()[0].DisplayDuration);
    }

    /// <inheritdoc/>
    [Fact]
    public async Task FocusSessionTransitionsFromWorkToBreakAsync()
    {
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero));
        var hub = new ActivityHub();
        var alerts = new RecordingAlertPlayer();
        await using var service = new IslandTimerService(hub, alertPlayer: alerts, timeProvider: clock);
        await service.StartAsync();

        var id = await service.StartFocusSessionAsync(TimeSpan.FromMinutes(25), TimeSpan.FromMinutes(5));
        Assert.Equal(ClockMode.FocusWork, service.GetSnapshots()[0].Mode);

        clock.Advance(TimeSpan.FromMinutes(25));
        service.EvaluateAndPublish();

        Assert.Single(alerts.Completed);
        Assert.Equal(1, service.GetSnapshots()[0].CompletedFocusCycles);
        Assert.Equal(ClockSessionState.Completed, service.GetSnapshots()[0].State);

        // TogglePrimaryAsync (or Next Phase) starts the break automatically.
        await service.TogglePrimaryAsync();
        var breakSnapshot = service.GetSnapshots()[0];
        Assert.Equal(id, breakSnapshot.Id);
        Assert.Equal(ClockMode.FocusBreak, breakSnapshot.Mode);
        Assert.Equal(ClockSessionState.Running, breakSnapshot.State);
        Assert.Equal(TimeSpan.FromMinutes(5), breakSnapshot.DisplayDuration);
    }

    /// <inheritdoc/>
    [Fact]
    public async Task IslandModuleStopsTimersAndUnregistersTraySectionCleanlyAsync()
    {
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 1, 1, 14, 0, 0, TimeSpan.Zero));
        var hub = new ActivityHub();
        var tray = new FakeTrayHost();
        var store = new InMemorySettingsStore();

        await using var module = new IslandModule(
            hub,
            dispatcherQueue: null,
            logger: null,
            settingsStore: store,
            trayHost: tray,
            localization: null,
            alertPlayer: new RecordingAlertPlayer(),
            timeProvider: clock);

        await module.StartAsync(CancellationToken.None);
        Assert.Single(tray.Sections);
        Assert.NotNull(module.TimerService);

        await module.TimerService.StartCountdownAsync(TimeSpan.FromMinutes(10));
        Assert.True(module.TimerService.IsTickLoopActive);
        Assert.NotNull(hub.PrimaryActivity);

        await module.StopAsync(CancellationToken.None);
        Assert.Empty(tray.Sections);
        Assert.Null(module.TimerService);
        Assert.Null(hub.PrimaryActivity);
    }

    /// <inheritdoc/>
    [Fact]
    public async Task ExpiredTimersLoadedOnStartupDoNotTriggerAlertBurstAsync()
    {
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero));
        var store = new InMemorySettingsStore();
        var hub1 = new ActivityHub();

        await using (var s1 = new IslandTimerService(hub1, store, new RecordingAlertPlayer(), clock))
        {
            await s1.StartAsync();
            await s1.StartCountdownAsync(TimeSpan.FromMinutes(2));
            await s1.StartCountdownAsync(TimeSpan.FromMinutes(5));
            await s1.StopAsync();
        }

        // Advance clock past both timers while app was closed.
        clock.Advance(TimeSpan.FromMinutes(10));

        var hub2 = new ActivityHub();
        var alerts = new RecordingAlertPlayer();
        await using var s2 = new IslandTimerService(hub2, store, alerts, clock);
        await s2.StartAsync();

        Assert.Empty(alerts.Completed);
        Assert.All(s2.GetSnapshots(), static snap => Assert.Equal(ClockSessionState.Completed, snap.State));
    }

    /// <inheritdoc/>
    [Fact]
    public async Task DefaultTimerLabelsUpdateDynamicallyWhenLanguageChangesAsync()
    {
        var clock = new TestTimeProvider(new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.Zero));
        var localization = new LocalizationService(
            new InMemorySettingsStore(),
            () => CultureInfo.GetCultureInfo("en-US"));
        await localization.InitializeAsync();
        localization.RegisterProvider(
            new ReswStringResourceProvider("island", typeof(IslandModule).Assembly, "WindowsTools.Modules.Island"));

        var hub = new ActivityHub();
        await using var service = new IslandTimerService(hub, timeProvider: clock, localization: localization);
        await service.StartAsync();

        await service.StartCountdownAsync(TimeSpan.FromMinutes(5));
        Assert.Equal("Timer", service.GetSnapshots()[0].Label);

        await localization.SetLanguageAsync(AppLanguage.UkUa);
        service.EvaluateAndPublish(suppressAlerts: true);

        Assert.Equal("Таймер", service.GetSnapshots()[0].Label);
        Assert.Contains("Таймер", hub.PrimaryActivity?.Title, StringComparison.Ordinal);
    }

    private sealed class TestTimeProvider(DateTimeOffset initialUtc) : TimeProvider
    {
        private DateTimeOffset _utcNow = initialUtc;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan delta) => _utcNow += delta;
    }

    private sealed class RecordingAlertPlayer : ITimerAlertPlayer
    {
        public List<TimerSessionRecord> Completed { get; } = [];

        public void PlayCompletedCue(TimerSessionRecord completedSession) => Completed.Add(completedSession);

        public void Dispose()
        {
        }
    }

    private sealed class InMemorySettingsStore : ISettingsStore
    {
        private readonly Dictionary<string, object> _sections = new(StringComparer.Ordinal);

        public event EventHandler<SettingsChangedEventArgs>? SettingsChanged;

        public Task<T> LoadAsync<T>(string sectionId, T defaultValue, CancellationToken ct = default)
            where T : class
        {
            if (_sections.TryGetValue(sectionId, out var value) && value is T typed)
            {
                return Task.FromResult(typed);
            }

            return Task.FromResult(defaultValue);
        }

        public Task SaveAsync<T>(string sectionId, T value, CancellationToken ct = default)
            where T : class
        {
            _sections[sectionId] = value;
            SettingsChanged?.Invoke(this, new SettingsChangedEventArgs(sectionId));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeTrayHost : ITrayHost
    {
        public event EventHandler? SectionsChanged;
        public event EventHandler? SettingsRequested;

        public List<TraySectionDescriptor> Sections { get; } = [];

        IReadOnlyList<TraySectionDescriptor> ITrayHost.Sections => Sections;

        public IDisposable RegisterSection(TraySectionDescriptor section)
        {
            Sections.Add(section);
            SectionsChanged?.Invoke(this, EventArgs.Empty);
            return new ActionDisposable(() => Sections.Remove(section));
        }

        public void RequestSettings() => SettingsRequested?.Invoke(this, EventArgs.Empty);

        public void NotifySectionUpdated(string moduleId) => SectionsChanged?.Invoke(this, EventArgs.Empty);
    }

    private sealed class ActionDisposable(Action dispose) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            dispose();
        }
    }
}
