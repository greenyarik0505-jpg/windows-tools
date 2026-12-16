using System.Globalization;
using WindowsTools.Core.Activities;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Settings;
using WindowsTools.Modules.Monitor.Power;

namespace WindowsTools.Modules.Monitor.Widgets;

/// <summary>Samples Monitor metrics, stores pinned widget history, and optionally publishes an Island summary.</summary>
public sealed class MonitorWidgetsService : IAsyncDisposable
{
    /// <summary>Activity hub identifier published when Island pinning is enabled.</summary>
    public const string IslandActivityId = "monitor.widget";
    internal const string SettingsSectionId = "monitor.widgets";

    private readonly PowerMonitorService _powerService;
    private readonly ILocalizationService _localization;
    private readonly ISettingsStore? _settingsStore;
    private readonly IActivityHub? _activityHub;
    private readonly TimeProvider _timeProvider;
    private readonly Func<MonitorWidgetsService, object>? _expandedFactory;
    private readonly Dictionary<PinnedMetricId, MetricHistorySeries> _series = new()
    {
        [PinnedMetricId.MemoryLoad] = new(),
        [PinnedMetricId.ProcessMemory] = new(),
        [PinnedMetricId.BatteryCharge] = new(),
        [PinnedMetricId.PowerRate] = new()
    };
    private readonly Dictionary<PinnedMetricId, MonitorMetricSample> _latest = [];

    private MonitorWidgetSettings _settings = new();
    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private bool _isFlyoutVisible;
    private string? _lastPublishedIslandTitle;

    /// <summary>Initializes a new instance of the <see cref="MonitorWidgetsService"/> class.</summary>
    public MonitorWidgetsService(
        PowerMonitorService powerService,
        ILocalizationService localization,
        ISettingsStore? settingsStore = null,
        IActivityHub? activityHub = null,
        TimeProvider? timeProvider = null,
        Func<MonitorWidgetsService, object>? expandedFactory = null)
    {
        ArgumentNullException.ThrowIfNull(powerService);
        ArgumentNullException.ThrowIfNull(localization);
        _powerService = powerService;
        _localization = localization;
        _settingsStore = settingsStore;
        _activityHub = activityHub;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _expandedFactory = expandedFactory;
    }

    /// <summary>Raised when new widget samples or pinned selections become available.</summary>
    public event EventHandler? Updated;

    /// <summary>Gets current persisted pinning settings.</summary>
    public MonitorWidgetSettings Settings => _settings;

    /// <summary>Gets whether the flyout widget surface is currently visible.</summary>
    public bool IsFlyoutVisible => _isFlyoutVisible;

    /// <summary>Starts loading saved preferences and sampling metrics.</summary>
    public async Task StartAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_settingsStore is not null)
        {
            _settings = await _settingsStore.LoadAsync(SettingsSectionId, new MonitorWidgetSettings(), ct).ConfigureAwait(false);
        }

        _loopCts = new CancellationTokenSource();
        SampleNow();
        _loopTask = PollLoopAsync(_loopCts.Token);
    }

    /// <summary>Stops sampling timers cleanly and removes any Island widget activity.</summary>
    public async Task StopAsync()
    {
        if (Interlocked.Exchange(ref _loopCts, null) is { } cts)
        {
            await cts.CancelAsync().ConfigureAwait(false);
            cts.Dispose();
        }

        if (_loopTask is not null)
        {
            try { await _loopTask.ConfigureAwait(false); }
            catch (OperationCanceledException) { /* Expected on module shutdown. */ }
            _loopTask = null;
        }

        _activityHub?.Remove(IslandActivityId);
    }

    /// <summary>Records whether the flyout chart container is currently visible to the user.</summary>
    public void SetFlyoutVisible(bool visible)
    {
        _isFlyoutVisible = visible;
        if (visible)
        {
            SampleNow();
        }
    }

    /// <summary>Returns whether <paramref name="metric"/> is pinned in the flyout.</summary>
    public bool IsPinned(PinnedMetricId metric) => _settings.PinnedInFlyout.Contains(metric);

    /// <summary>Gets the recorded history points and latest sample for <paramref name="metric"/>.</summary>
    public (MonitorMetricSample? Sample, IReadOnlyList<double> History) GetMetricData(PinnedMetricId metric)
    {
        _latest.TryGetValue(metric, out var sample);
        return (sample, _series[metric].Values.ToList());
    }

    /// <summary>Toggles a metric in the flyout widget panel and saves settings.</summary>
    public Task ToggleFlyoutPinAsync(PinnedMetricId metric, CancellationToken ct = default)
    {
        var next = new HashSet<PinnedMetricId>(_settings.PinnedInFlyout);
        if (!next.Add(metric))
        {
            next.Remove(metric);
        }

        return SaveSettingsAsync(next, _settings.PublishToIsland, _settings.IslandMetric, ct);
    }

    /// <summary>Updates Island widget pinning options and saves settings.</summary>
    public Task SetIslandWidgetAsync(bool publishToIsland, PinnedMetricId metric, CancellationToken ct = default) =>
        SaveSettingsAsync(new HashSet<PinnedMetricId>(_settings.PinnedInFlyout), publishToIsland, metric, ct);

    /// <summary>Collects one sample snapshot synchronously and updates Island when enabled.</summary>
    public void SampleNow()
    {
        var mem = GC.GetGCMemoryInfo();
        var memPct = mem.TotalAvailableMemoryBytes > 0
            ? Math.Clamp(mem.MemoryLoadBytes * 100.0 / mem.TotalAvailableMemoryBytes, 0, 100)
            : 0;
        RecordSample(new MonitorMetricSample(PinnedMetricId.MemoryLoad, $"{memPct:0}%", memPct, 0, 100));

        var workingMb = Environment.WorkingSet / (1024.0 * 1024.0);
        RecordSample(new MonitorMetricSample(PinnedMetricId.ProcessMemory, string.Create(CultureInfo.CurrentCulture, $"{workingMb:0} MB"), workingMb, 0, 256));

        var powerSnap = _powerService.LatestSnapshot;
        if (powerSnap.System.ChargePercent is int pct)
        {
            RecordSample(new MonitorMetricSample(PinnedMetricId.BatteryCharge, $"{pct}%", pct, 0, 100));
        }

        if (powerSnap.Battery.PowerWatts is double watts)
        {
            var absWatts = Math.Abs(watts);
            RecordSample(new MonitorMetricSample(PinnedMetricId.PowerRate, string.Create(CultureInfo.CurrentCulture, $"{absWatts:0.0} W"), absWatts, 0, 65));
        }

        PublishToIslandIfEnabled();
        if (_isFlyoutVisible)
        {
            Updated?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Stops timers and disposes service resources.</summary>
    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    internal string GetMetricTitle(PinnedMetricId metric) => metric switch
    {
        PinnedMetricId.MemoryLoad => _localization.GetString(MonitorModule.ModuleId, "Widget_Metric_Memory"),
        PinnedMetricId.ProcessMemory => _localization.GetString(MonitorModule.ModuleId, "Widget_Metric_AppRam"),
        PinnedMetricId.BatteryCharge => _localization.GetString(MonitorModule.ModuleId, "Widget_Metric_Battery"),
        PinnedMetricId.PowerRate => _localization.GetString(MonitorModule.ModuleId, "Widget_Metric_Power"),
        _ => metric.ToString()
    };

    private async Task SaveSettingsAsync(
        HashSet<PinnedMetricId> pinned,
        bool publishToIsland,
        PinnedMetricId islandMetric,
        CancellationToken ct)
    {
        _settings = new MonitorWidgetSettings
        {
            PinnedInFlyout = pinned,
            PublishToIsland = publishToIsland,
            IslandMetric = islandMetric
        };

        if (_settingsStore is not null)
        {
            await _settingsStore.SaveAsync(SettingsSectionId, _settings, ct).ConfigureAwait(false);
        }

        PublishToIslandIfEnabled();
        if (_isFlyoutVisible)
        {
            Updated?.Invoke(this, EventArgs.Empty);
        }
    }

    private void RecordSample(MonitorMetricSample sample)
    {
        _latest[sample.Id] = sample;
        _series[sample.Id].Record(sample.NumericValue);
    }

    private void PublishToIslandIfEnabled()
    {
        if (_activityHub is null)
        {
            return;
        }

        if (!_settings.PublishToIsland)
        {
            if (_lastPublishedIslandTitle is not null)
            {
                _lastPublishedIslandTitle = null;
                _activityHub.Remove(IslandActivityId);
            }
            return;
        }

        var valueText = _latest.TryGetValue(_settings.IslandMetric, out var sample)
            ? sample.ValueText
            : _localization.GetString(MonitorModule.ModuleId, "Widget_MetricUnavailable");

        var title = $"{GetMetricTitle(_settings.IslandMetric)}: {valueText}";
        if (string.Equals(title, _lastPublishedIslandTitle, StringComparison.Ordinal))
        {
            return;
        }

        _lastPublishedIslandTitle = title;
        _activityHub.Update(new ActivityDescriptor(
            IslandActivityId,
            MonitorModule.ModuleId,
            title,
            _localization.GetString(MonitorModule.ModuleId, "Widget_Island_Subtitle"),
            "\uE9D9",
            ActivityPriority.Low,
            ActivityState.Active,
            CreateExpandedContent: _expandedFactory is null ? null : () => _expandedFactory(this)));
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2), _timeProvider);
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
        {
            if (_isFlyoutVisible || _settings.PublishToIsland)
            {
                SampleNow();
            }
        }
    }
}
