namespace WindowsTools.Modules.Monitor.Widgets;

/// <summary>Telemetry metrics available for pinning as Monitor mini-charts and Island widgets.</summary>
public enum PinnedMetricId
{
    /// <summary>System physical memory load percentage.</summary>
    MemoryLoad = 0,
    /// <summary>Current WindowsTools working-set memory in MiB.</summary>
    ProcessMemory = 1,
    /// <summary>System battery charge percentage (when battery is present).</summary>
    BatteryCharge = 2,
    /// <summary>System battery charge/discharge wattage (when battery is present).</summary>
    PowerRate = 3
}

/// <summary>Persisted widget pinning preferences for Monitor flyout and Island.</summary>
public sealed class MonitorWidgetSettings
{
    /// <summary>Gets or sets metrics pinned as mini-charts inside the Monitor flyout.</summary>
    public HashSet<PinnedMetricId> PinnedInFlyout { get; set; } = [PinnedMetricId.MemoryLoad, PinnedMetricId.BatteryCharge];

    /// <summary>Gets or sets whether a pinned summary widget is published to Island.</summary>
    public bool PublishToIsland { get; set; }

    /// <summary>Gets or sets which metric is surfaced in Island when <see cref="PublishToIsland"/> is enabled.</summary>
    public PinnedMetricId IslandMetric { get; set; } = PinnedMetricId.MemoryLoad;
}

/// <summary>Single formatted metric sample with numeric chart bounds.</summary>
public sealed record MonitorMetricSample(
    PinnedMetricId Id,
    string ValueText,
    double NumericValue,
    double MinRange,
    double MaxRange);

/// <summary>Bounded history ring buffer and coordinate projection helpers for the shared sparkline component.</summary>
public sealed class MetricHistorySeries
{
    private readonly List<double> _values = [];
    private readonly int _capacity;

    /// <summary>Initializes a new instance of the <see cref="MetricHistorySeries"/> class.</summary>
    public MetricHistorySeries(int capacity = 24)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 2);
        _capacity = capacity;
    }

    /// <summary>Gets recorded sample values oldest-to-newest.</summary>
    public IReadOnlyList<double> Values => _values;

    /// <summary>Appends a new finite sample and trims oldest values beyond capacity.</summary>
    public void Record(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return;
        }

        _values.Add(value);
        if (_values.Count > _capacity)
        {
            _values.RemoveAt(0);
        }
    }

    /// <summary>Maps recorded values to normalized pixel coordinates within <paramref name="width"/> x <paramref name="height"/>.</summary>
    public static IReadOnlyList<(double X, double Y)> ComputeCoordinates(
        IReadOnlyList<double> values,
        double width,
        double height,
        double minRange,
        double maxRange)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0 || width <= 0 || height <= 0)
        {
            return [];
        }

        var observedMin = Math.Min(minRange, values.Min());
        var observedMax = Math.Max(maxRange, values.Max());
        var span = Math.Max(1e-6, observedMax - observedMin);
        var coords = new List<(double X, double Y)>(values.Count);

        if (values.Count == 1)
        {
            var ratio = Math.Clamp((values[0] - observedMin) / span, 0, 1);
            var y = height - ratio * (height - 4) - 2;
            coords.Add((0, y));
            coords.Add((width, y));
            return coords;
        }

        var step = width / (values.Count - 1);
        for (var i = 0; i < values.Count; i++)
        {
            var ratio = Math.Clamp((values[i] - observedMin) / span, 0, 1);
            var y = height - ratio * (height - 4) - 2;
            coords.Add((i * step, y));
        }

        return coords;
    }
}
