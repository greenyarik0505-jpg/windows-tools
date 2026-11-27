using Microsoft.Win32;

namespace WindowsTools.Modules.Cleaner.Uninstaller;

/// <summary>
/// Represents an installed application discovered from Windows Uninstall registry keys.
/// </summary>
public sealed record InstalledAppEntry(
    string Id,
    string DisplayName,
    string Publisher,
    string Version,
    string UninstallCommand,
    bool IsSystemComponent);

/// <summary>
/// Represents a potential leftover file, folder, or registry key requiring user confirmation.
/// </summary>
public sealed class LeftoverCandidate
{
    /// <summary>
    /// Gets or sets the full file system or registry path.
    /// </summary>
    public required string TargetPath { get; init; }

    /// <summary>
    /// Gets or sets whether this candidate is a registry key.
    /// </summary>
    public bool IsRegistryKey { get; init; }

    /// <summary>
    /// Gets or sets whether the user has checked this item for removal (always <c>false</c> by default).
    /// </summary>
    public bool IsSelected { get; set; }
}

/// <summary>
/// Scans installed applications and locates potential leftover files and registry keys for review.
/// </summary>
public sealed class AppUninstallerService
{
    private static readonly (RegistryHive Hive, string SubKey)[] _uninstallRoots =
    [
        (RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
        (RegistryHive.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
        (RegistryHive.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall")
    ];

    /// <summary>
    /// Enumerates installed applications, hiding system components by default.
    /// </summary>
    public static IReadOnlyList<InstalledAppEntry> ScanInstalledApps(bool includeSystemComponents = false)
    {
        var results = new List<InstalledAppEntry>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (hive, subKey) in _uninstallRoots)
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
            using var uninstallKey = baseKey.OpenSubKey(subKey, writable: false);
            if (uninstallKey is null)
            {
                continue;
            }

            foreach (var name in uninstallKey.GetSubKeyNames())
            {
                using var appKey = uninstallKey.OpenSubKey(name, writable: false);
                if (appKey is null)
                {
                    continue;
                }

                var displayName = appKey.GetValue("DisplayName") as string;
                var uninstallCmd = appKey.GetValue("UninstallString") as string;
                if (string.IsNullOrWhiteSpace(displayName) || string.IsNullOrWhiteSpace(uninstallCmd))
                {
                    continue;
                }

                var isSystem = appKey.GetValue("SystemComponent") is int sys && sys == 1;
                if (isSystem && !includeSystemComponents)
                {
                    continue;
                }

                if (!seenIds.Add(name))
                {
                    continue;
                }

                results.Add(new InstalledAppEntry(
                    name,
                    displayName,
                    appKey.GetValue("Publisher") as string ?? string.Empty,
                    appKey.GetValue("DisplayVersion") as string ?? string.Empty,
                    uninstallCmd,
                    isSystem));
            }
        }

        return results.OrderBy(static a => a.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>
    /// Finds candidate leftover directories matching the application name or publisher under specified roots.
    /// All returned items have <see cref="LeftoverCandidate.IsSelected"/> set to <c>false</c>.
    /// </summary>
    public static IReadOnlyList<LeftoverCandidate> FindLeftoverDirectories(
        InstalledAppEntry app,
        IEnumerable<string> searchRoots)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(searchRoots);

        var tokens = new[] { app.DisplayName, app.Publisher }
            .Where(static t => !string.IsNullOrWhiteSpace(t) && t.Length >= 3)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (tokens.Length == 0)
        {
            return [];
        }

        var results = new List<LeftoverCandidate>();
        foreach (var root in searchRoots)
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                var dirName = Path.GetFileName(dir);
                if (tokens.Any(t => dirName.Contains(t, StringComparison.OrdinalIgnoreCase)))
                {
                    results.Add(new LeftoverCandidate
                    {
                        TargetPath = dir,
                        IsRegistryKey = false,
                        IsSelected = false
                    });
                }
            }
        }

        return results;
    }
}
