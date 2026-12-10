using System.Diagnostics;
using System.Text;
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
/// Result of updating one package through <c>winget</c>.
/// </summary>
/// <param name="PackageId">The package identifier.</param>
/// <param name="Success">Whether <c>winget</c> reported success.</param>
/// <param name="Message">Short output summary for the user.</param>
public sealed record WingetUpdateResult(string PackageId, bool Success, string Message);

/// <summary>
/// Progress notification emitted after each package update.
/// </summary>
/// <param name="UpdateResult">The result of the package that just finished.</param>
/// <param name="Completed">How many packages have finished.</param>
/// <param name="Total">How many packages were requested.</param>
public sealed record WingetUpdateProgress(WingetUpdateResult UpdateResult, int Completed, int Total);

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
    /// Queries available updates and hides excluded packages.
    /// </summary>
    public async Task<IReadOnlyList<WingetPackageUpdate>> GetUpdatesAsync(CancellationToken ct = default)
    {
        var (_, output) = await RunWingetAsync(["upgrade", "--include-unknown"], ct).ConfigureAwait(false);
        return FilterExcluded(ParseUpgradeTable(output));
    }

    /// <summary>
    /// Updates one package silently and returns its result.
    /// </summary>
    public static async Task<WingetUpdateResult> UpdatePackageAsync(WingetPackageUpdate package, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(package);

        var (exitCode, output) = await RunWingetAsync(
            [
                "upgrade", "--id", package.Id, "-e", "--silent",
                "--accept-package-agreements", "--accept-source-agreements"
            ],
            ct).ConfigureAwait(false);

        return new WingetUpdateResult(package.Id, exitCode == 0, Summarize(output, exitCode == 0));
    }

    /// <summary>
    /// Updates packages one by one and reports progress after each one.
    /// A failure of one package does not stop the others.
    /// </summary>
    public static async Task<IReadOnlyList<WingetUpdateResult>> UpdateManyAsync(
        IEnumerable<WingetPackageUpdate> packages,
        IProgress<WingetUpdateProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(packages);
        var list = packages.ToList();
        var results = new List<WingetUpdateResult>(list.Count);
        for (var i = 0; i < list.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            WingetUpdateResult result;
            try
            {
                result = await UpdatePackageAsync(list[i], ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                result = new WingetUpdateResult(list[i].Id, false, ex.Message);
            }

            results.Add(result);
            progress?.Report(new WingetUpdateProgress(result, i + 1, list.Count));
        }

        return results;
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

    private static async Task<(int ExitCode, string Output)> RunWingetAsync(
        IReadOnlyList<string> arguments,
        CancellationToken ct)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "winget",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            return (-1, string.Empty);
        }

        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct).ConfigureAwait(false);
        var output = (await stdout.ConfigureAwait(false)) + (await stderr.ConfigureAwait(false));
        return (process.ExitCode, output);
    }

    private static string Summarize(string output, bool success)
    {
        var line = output
            .Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .LastOrDefault(static l => !l.StartsWith('-'));

        if (string.IsNullOrWhiteSpace(line))
        {
            return success ? "OK" : "winget reported an error.";
        }

        return line.Length > 160 ? line[..160] : line;
    }
}
