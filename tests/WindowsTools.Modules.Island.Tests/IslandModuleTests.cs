using System.Globalization;
using System.Xml.Linq;
using WindowsTools.Core.Activities;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Settings;
using WindowsTools.Core.Tray;
using Xunit;

namespace WindowsTools.Modules.Island.Tests;

/// <summary>
/// Tests for <see cref="IslandViewModel"/>, <see cref="IslandModule"/> lifecycle, placement math, and localization parity.
/// </summary>
public sealed class IslandModuleTests
{
    /// <summary>
    /// Verifies that multiple simultaneous activities show the highest-priority item as featured
    /// and expose the remaining activities as secondary indicators.
    /// </summary>
    [Fact]
    public void SimultaneousActivitiesShowHighestPriorityAndSecondaryIndicators()
    {
        var hub = new ActivityHub();
        using var vm = new IslandViewModel(hub);

        using var a1 = hub.Publish(new ActivityDescriptor("timer", "tools", "Timer", Priority: ActivityPriority.Normal));
        using var a2 = hub.Publish(new ActivityDescriptor("agents", "agents", "Claude Code", Priority: ActivityPriority.High, State: ActivityState.WaitingForUser));
        using var a3 = hub.Publish(new ActivityDescriptor("media", "island", "Music", Priority: ActivityPriority.Low));

        Assert.Equal("agents", vm.FeaturedActivity?.Id);
        Assert.Equal(["timer", "media"], vm.SecondaryActivities.Select(static a => a.Id));

        vm.SelectActivity("timer");
        Assert.True(vm.IsExpanded);
        Assert.Equal("timer", vm.FeaturedActivity?.Id);
        Assert.Equal(["agents", "media"], vm.SecondaryActivities.Select(static a => a.Id));

        vm.Collapse();
        Assert.False(vm.IsExpanded);
        Assert.Equal("agents", vm.FeaturedActivity?.Id);
    }

    /// <summary>
    /// Verifies fullscreen hiding collapses expanded state and restoring makes Island ready again.
    /// </summary>
    [Fact]
    public void SetFullscreenHiddenCollapsesAndRestoresState()
    {
        var hub = new ActivityHub();
        using var vm = new IslandViewModel(hub);
        using var a1 = hub.Publish(new ActivityDescriptor("timer", "tools", "Timer"));

        vm.SelectActivity("timer");
        Assert.True(vm.IsExpanded);

        vm.SetFullscreenHidden(true);
        Assert.True(vm.IsHiddenForFullscreen);
        Assert.False(vm.IsExpanded);

        vm.SetFullscreenHidden(false);
        Assert.False(vm.IsHiddenForFullscreen);
    }

    /// <summary>
    /// Verifies that removing a manually selected activity falls back cleanly to the remaining primary activity.
    /// </summary>
    [Fact]
    public void RemovingSelectedActivityFallsBackToNextPrimaryActivity()
    {
        var hub = new ActivityHub();
        using var vm = new IslandViewModel(hub);

        var selected = hub.Publish(new ActivityDescriptor("timer", "tools", "Timer", Priority: ActivityPriority.Low));
        using var other = hub.Publish(new ActivityDescriptor("agents", "agents", "Agents", Priority: ActivityPriority.High));

        vm.SelectActivity("timer");
        Assert.Equal("timer", vm.FeaturedActivity?.Id);

        selected.Dispose();
        Assert.Equal("agents", vm.FeaturedActivity?.Id);
        Assert.Empty(vm.SecondaryActivities);
    }

    /// <summary>
    /// Verifies that disposing <see cref="IslandViewModel"/> unsubscribes from <see cref="IActivityHub"/>.
    /// </summary>
    [Fact]
    public void DisposingViewModelUnsubscribesFromHub()
    {
        var hub = new ActivityHub();
        var vm = new IslandViewModel(hub);
        var stateEvents = 0;
        vm.StateChanged += (_, _) => stateEvents++;

        vm.Dispose();
        vm.Dispose();
        using var a1 = hub.Publish(new ActivityDescriptor("timer", "tools", "Timer"));

        Assert.Equal(0, stateEvents);
    }

    /// <summary>
    /// Verifies that disabling Island cleanly releases view-model subscriptions, supports restart,
    /// and does not affect other modules using <see cref="IActivityHub"/>.
    /// </summary>
    [Fact]
    public async Task DisablingAndRestartingIslandLeavesHubIntactAndCleansUpResources()
    {
        var hub = new ActivityHub();
        using var externalActivity = hub.Publish(new ActivityDescriptor("rec", "capture", "Recording"));
        var island = new IslandModule(hub);

        await island.StartAsync(CancellationToken.None);
        Assert.NotNull(island.CurrentViewModel);
        Assert.Equal("rec", island.CurrentViewModel.FeaturedActivity?.Id);

        await island.StopAsync(CancellationToken.None);
        Assert.Null(island.CurrentViewModel);

        // Hub and other modules continue operating cleanly when Island is disabled.
        Assert.Single(hub.Activities);
        hub.Update(new ActivityDescriptor("rec", "capture", "Recording updated"));
        Assert.Equal("Recording updated", hub.PrimaryActivity?.Title);

        // Restart cycle works cleanly.
        await island.StartAsync(CancellationToken.None);
        Assert.NotNull(island.CurrentViewModel);
        Assert.Equal("Recording updated", island.CurrentViewModel.FeaturedActivity?.Title);
        await island.StopAsync(CancellationToken.None);
    }

    /// <summary>
    /// Verifies top-center overlay placement across primary, negative multi-monitor, and 200% DPI sizes.
    /// </summary>
    [Theory]
    [InlineData(0, 0, 1920, 1080, 220, 38, 10, 850, 10)]
    [InlineData(-1920, 0, 0, 1080, 440, 76, 20, -1180, 20)]
    [InlineData(0, 0, 300, 200, 400, 38, 10, 0, 10)]
    public void PlacementCalculatorCentersAndClamps(
        int left,
        int top,
        int right,
        int bottom,
        int width,
        int height,
        int topOffset,
        int expectedX,
        int expectedY)
    {
        var bounds = new PixelRect(left, top, right, bottom);
        var pos = IslandPlacementCalculator.ComputeTopCenterPosition(bounds, width, height, topOffset);

        Assert.Equal(expectedX, pos.X);
        Assert.Equal(expectedY, pos.Y);
    }

    /// <summary>
    /// Verifies custom dragged coordinates round-trip, stay centered on the anchor across size changes, and clamp to screen edges.
    /// </summary>
    [Fact]
    public void PlacementCalculatorPreservesCustomDragAnchorAndClampsWithinBounds()
    {
        var bounds = new PixelRect(0, 0, 1920, 1080);

        // Dragging a 220x38 pill near x=1330, y=100 sets center around x=1440 (75% width).
        var anchor = IslandPlacementCalculator.ComputeCustomAnchor(bounds, windowX: 1330, windowY: 100, overlayWidth: 220, scale: 1.0);
        Assert.True(anchor.HasCustomPosition);
        Assert.Equal(0.75, anchor.CenterRatioX, precision: 2);
        Assert.Equal(100, anchor.TopOffsetDip, precision: 1);

        // Expanding width from 220 to 400 keeps center near 1440 (left = 1240, y = 100).
        var expanded = IslandPlacementCalculator.ComputePosition(bounds, overlayWidth: 400, overlayHeight: 220, defaultTopOffsetPx: 8, anchor, scale: 1.0);
        Assert.Equal(1240, expanded.X);
        Assert.Equal(100, expanded.Y);

        // Dragging near the bottom-right corner still clamps inside monitor bounds.
        var clamped = IslandPlacementCalculator.ClampToBounds(bounds, desiredX: 1850, desiredY: 1060, overlayWidth: 400, overlayHeight: 200);
        Assert.Equal(1520, clamped.X);
        Assert.Equal(880, clamped.Y);
    }

    /// <summary>
    /// Verifies that en-US and uk-UA resource files define the exact same localization keys.
    /// </summary>
    [Fact]
    public void LocalizationResourceKeysMatchBetweenEnglishAndUkrainian()
    {
        var repoRoot = FindRepoRoot();
        var enKeys = ReadReswKeys(Path.Combine(repoRoot, "src", "Modules", "WindowsTools.Modules.Island", "Strings", "en-US", "Resources.resw"));
        var ukKeys = ReadReswKeys(Path.Combine(repoRoot, "src", "Modules", "WindowsTools.Modules.Island", "Strings", "uk-UA", "Resources.resw"));

        Assert.NotEmpty(enKeys);
        Assert.Equal(enKeys, ukKeys);
    }

    /// <summary>
    /// Verifies that Island embedded resources switch dynamically between English and Ukrainian.
    /// </summary>
    [Fact]
    public async Task IslandEmbeddedResourcesRespondToLanguageChangesAsync()
    {
        var localization = new LocalizationService(
            new InMemorySettingsStore(),
            () => CultureInfo.GetCultureInfo("en-US"));
        await localization.InitializeAsync();
        const string islandScope = "island";
        localization.RegisterProvider(
            new ReswStringResourceProvider(
                islandScope,
                typeof(IslandModule).Assembly,
                "WindowsTools.Modules.Island"));

        Assert.Equal("No active events", localization.GetString(islandScope, "Island_IdleSubtitle"));

        await localization.SetLanguageAsync(AppLanguage.UkUa);
        Assert.Equal("Немає активних подій", localization.GetString(islandScope, "Island_IdleSubtitle"));

        await localization.SetLanguageAsync(AppLanguage.EnUs);
        Assert.Equal("No active events", localization.GetString(islandScope, "Island_IdleSubtitle"));
    }

    /// <summary>
    /// Verifies that the Island remains visible in idle state and hides only when suppressed by fullscreen.
    /// </summary>
    [Fact]
    public void IslandRemainsVisibleWhenIdleAndHidesOnFullscreen()
    {
        var hub = new ActivityHub();
        using var vm = new IslandViewModel(hub);

        Assert.Null(vm.FeaturedActivity);
        Assert.True(vm.IsVisible);

        vm.SetFullscreenHidden(true);
        Assert.False(vm.IsVisible);

        vm.SetFullscreenHidden(false);
        Assert.True(vm.IsVisible);
    }

    /// <summary>
    /// Verifies that IslandModule loads the persisted animation preset on StartAsync.
    /// </summary>
    [Fact]
    public async Task StartAsyncLoadsSavedAnimationStylePreferenceAsync()
    {
        var hub = new ActivityHub();
        var store = new InMemorySettingsStore();
        await store.SaveAsync("island.animations", new IslandAnimationSettings { SchemaVersion = 1, Style = IslandAnimationStyle.Gentle });

        await using var module = new IslandModule(hub, settingsStore: store);
        await module.StartAsync(CancellationToken.None);
        Assert.Equal(IslandAnimationStyle.Gentle, module.CurrentAnimationStyle);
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

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "WindowsTools.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    private static List<string> ReadReswKeys(string path)
    {
        var doc = XDocument.Load(path);
        return doc.Descendants("data")
            .Select(static el => (string?)el.Attribute("name") ?? string.Empty)
            .OrderBy(static name => name, StringComparer.Ordinal)
            .ToList();
    }
}
