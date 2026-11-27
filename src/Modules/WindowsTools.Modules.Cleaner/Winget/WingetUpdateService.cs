using System.Diagnostics;
using WindowsTools.Core.Settings;

namespace WindowsTools.Modules.Cleaner.Winget;

/// <summary>
/// Represents an available package update reported by <c>winget</c>.
/// </summary>
public sealed record WingetPackageUpdate(
    string Id,
    string Name,
    string CurrentVersion,
    string AvailableVersion,
    string Source);

/// <summary>
/// Persisted winget exclusion list stored under <c>cleaner.winget</c>.
/// </summary>
public sealed class WingetSettings
{
    /// <summary>
    /// Gets or sets the schema version of the settings payload.
    /// </summary>
    public int SchemaVersion { get; set; } = 1;

    /// <summary>
    /// Gets or sets package identifiers excluded from updates.
    /// </summary>
    public List<string> ExcludedPackageIds { get; set; } = [];
}

/// <summary>
/// Queries and parses <c>winget upgrade</c> output resiliently across Windows UI languages.
/// </summary>
public sealed class WingetUpdateService
{
    private const string _settingsSection = "cleaner.winget";

    private readonly ISettingsStore _settingsStore;
    private WingetSettings _settings = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="WingetUpdateService"/> class.
    /// </summary>
    public WingetUpdateService(ISettingsStore settingsStore)
    {
        ArgumentNullException.ThrowIfNull(settingsStore);
        _settingsStore = settingsStore;
    }

    /// <summary>
    /// Loads excluded package identifiers from settings.
    /// </summary>
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        _settings = await _settingsStore
            .LoadAsync(_settingsSection, new WingetSettings(), ct)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Excludes a package identifier from future updates.
    /// </summary>
    public async Task ExcludePackageAsync(string packageId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageId);
        if (!_settings.ExcludedPackageIds.Contains(packageId, StringComparer.OrdinalIgnoreCase))
        {
            _settings.ExcludedPackageIds.Add(packageId);
            await _settingsStore.SaveAsync(_settingsSection, _settings, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Filters updates to omit user-excluded package identifiers.
    /// </summary>
    public IReadOnlyList<WingetPackageUpdate> FilterExcluded(IEnumerable<WingetPackageUpdate> updates)
    {
        ArgumentNullException.ThrowIfNull(updates);
        var excluded = _settings.ExcludedPackageIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return updates.Where(u => !excluded.Contains(u.Id)).ToList();
    }

    /// <summary>
    /// Checks whether <c>winget.exe</c> is available on the system.
    /// </summary>
    public static async Task<bool> IsWingetAvailableAsync(CancellationToken ct = default)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "winget",
                Arguments = "--version",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            });

            if (process is null)
            {
                return false;
            }

            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            return process.ExitCode == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Parses <c>winget upgrade</c> tabular output independently of localized column headers.
    /// </summary>
    public static IReadOnlyList<WingetPackageUpdate> ParseUpgradeTable(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return [];
        }

        var lines = output.Split(["\r\n", "\n"], StringSplitOptions.None);
        var separatorIndex = Array.FindIndex(lines, static l => l.TrimStart().StartsWith("---", StringComparison.Ordinal));
        if (separatorIndex <= 0)
        {
            return [];
        }

        var header = lines[separatorIndex - 1];
        var results = new List<WingetPackageUpdate>();

        for (var i = separatorIndex + 1; i < lines.Length; i++)
        {
            var line = lines[i];
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 4)
            {
                continue;
            }

            var source = parts[^1];
            var available = parts[^2];
            var current = parts[^3];
            var id = parts[^4];
            var name = parts.Length > 4 ? string.Join(' ', parts[..^4]) : id;

            if (string.Equals(header, line, StringComparison.Ordinal))
            {
                continue;
            }

            results.Add(new WingetPackageUpdate(id, name, current, available, source));
        }

        return results;
    }
}
