using WindowsTools.Core.Settings;

namespace WindowsTools.Modules.Snap;

/// <summary>
/// Persisted custom snap zones, one list per monitor configuration.
/// </summary>
public sealed class CustomZoneSettings
{
    /// <summary>
    /// Gets or sets the schema version of the settings payload.
    /// </summary>
    public int SchemaVersion { get; set; } = 1;

    /// <summary>
    /// Gets or sets the layouts keyed by <see cref="MonitorLayoutKey.ToStorageKey"/>.
    /// </summary>
    public Dictionary<string, List<NormalizedZone>> Layouts { get; set; } = [];
}

/// <summary>
/// Loads and saves <see cref="CustomZoneLayout"/> entries through <see cref="ISettingsStore"/>.
/// </summary>
public sealed class CustomZoneStore(ISettingsStore settingsStore)
{
    private const string _section = "snap.zones";

    private CustomZoneSettings _settings = new();

    /// <summary>
    /// Loads saved layouts.
    /// </summary>
    public async Task InitializeAsync(CancellationToken ct = default) =>
        _settings = await settingsStore
            .LoadAsync(_section, new CustomZoneSettings(), ct)
            .ConfigureAwait(false);

    /// <summary>
    /// Returns the zones saved for the monitor configuration, or an empty list.
    /// </summary>
    public IReadOnlyList<NormalizedZone> GetZones(MonitorLayoutKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return _settings.Layouts.TryGetValue(key.ToStorageKey(), out var zones) ? zones : [];
    }

    /// <summary>
    /// Replaces the zones for the monitor configuration; an empty list removes the entry.
    /// </summary>
    public async Task SetZonesAsync(
        MonitorLayoutKey key,
        IReadOnlyList<NormalizedZone> zones,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(zones);

        var storageKey = key.ToStorageKey();
        if (zones.Count == 0)
        {
            _settings.Layouts.Remove(storageKey);
        }
        else
        {
            _settings.Layouts[storageKey] = [.. zones];
        }

        await settingsStore.SaveAsync(_section, _settings, ct).ConfigureAwait(false);
    }
}

/// <summary>
/// Picks the next custom zone, wrapping around.
/// </summary>
public static class CustomZoneCycler
{
    /// <summary>
    /// Returns the next index for <paramref name="count"/> zones, or <c>-1</c> when there are none.
    /// </summary>
    public static int Next(int current, int count) => count <= 0 ? -1 : (current + 1) % count;
}
