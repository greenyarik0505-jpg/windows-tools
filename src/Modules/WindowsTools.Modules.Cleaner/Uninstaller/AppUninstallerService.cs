using System.Diagnostics;
using Microsoft.VisualBasic.FileIO;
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
/// Scans installed applications, runs their official uninstaller, and locates potential
/// leftover files and registry keys for review.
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
    /// Starts the application's official uninstaller and returns the process, or <c>null</c>
    /// when the command is empty or cannot be started.
    /// </summary>
    public static Process? StartUninstaller(InstalledAppEntry app)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (string.IsNullOrWhiteSpace(app.UninstallCommand))
        {
            return null;
        }

        var (fileName, arguments) = SplitCommand(app.UninstallCommand);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        try
        {
            return Process.Start(new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = true
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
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

        var tokens = GetMatchTokens(app);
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
                // Look one level deeper as well: leftovers often live in Vendor\AppName.
                var match = MatchDirectory(dir, tokens);
                if (match is not null)
                {
                    results.Add(match);
                    continue;
                }

                foreach (var nested in Directory.EnumerateDirectories(dir))
                {
                    match = MatchDirectory(nested, tokens);
                    if (match is not null)
                    {
                        results.Add(match);
                    }
                }
            }
        }

        return results;
    }

    /// <summary>
    /// Finds Uninstall registry keys that belong to the application.
    /// All returned items have <see cref="LeftoverCandidate.IsSelected"/> set to <c>false</c>.
    /// </summary>
    public static IReadOnlyList<LeftoverCandidate> FindLeftoverRegistryKeys(InstalledAppEntry app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var tokens = GetMatchTokens(app);
        if (tokens.Length == 0)
        {
            return [];
        }

        var results = new List<LeftoverCandidate>();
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
                if (string.IsNullOrWhiteSpace(displayName) ||
                    !tokens.Any(t => displayName.Contains(t, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                results.Add(new LeftoverCandidate
                {
                    TargetPath = $"{GetHivePrefix(hive)}\\{subKey}\\{name}",
                    IsRegistryKey = true,
                    IsSelected = false
                });
            }
        }

        return results;
    }

    /// <summary>
    /// Exports every selected registry key to a <c>.reg</c> file before any removal.
    /// </summary>
    /// <returns>The number of keys exported successfully.</returns>
    public static int ExportRegistryBackups(IEnumerable<LeftoverCandidate> candidates, string backupDirectory)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentException.ThrowIfNullOrWhiteSpace(backupDirectory);
        Directory.CreateDirectory(backupDirectory);

        var exported = 0;
        foreach (var candidate in candidates.Where(static c => c.IsRegistryKey))
        {
            var safeName = string.Concat(candidate.TargetPath.Select(static ch => char.IsLetterOrDigit(ch) ? ch : '_'));
            var backupPath = Path.Combine(backupDirectory, $"{safeName}.reg");
            if (ExportRegistryKey(candidate.TargetPath, backupPath))
            {
                exported++;
            }
        }

        return exported;
    }

    /// <summary>
    /// Removes the selected leftovers after exporting registry keys to <paramref name="backupDirectory"/>.
    /// Nothing is removed unless <paramref name="confirmed"/> is <c>true</c> and every registry key was backed up.
    /// </summary>
    /// <returns>The number of removed leftovers.</returns>
    public static int RemoveSelectedLeftovers(
        IEnumerable<LeftoverCandidate> candidates,
        string backupDirectory,
        bool confirmed)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentException.ThrowIfNullOrWhiteSpace(backupDirectory);
        if (!confirmed)
        {
            return 0;
        }

        var selected = candidates.Where(static c => c.IsSelected).ToList();
        var registryItems = selected.Where(static c => c.IsRegistryKey).ToList();
        if (registryItems.Count > 0)
        {
            Directory.CreateDirectory(backupDirectory);
            foreach (var item in registryItems)
            {
                var safeName = string.Concat(item.TargetPath.Select(static ch => char.IsLetterOrDigit(ch) ? ch : '_'));
                if (!ExportRegistryKey(item.TargetPath, Path.Combine(backupDirectory, $"{safeName}.reg")))
                {
                    // Never delete a registry key without a working backup.
                    return 0;
                }
            }
        }

        var removed = 0;
        foreach (var item in selected)
        {
            try
            {
                if (item.IsRegistryKey)
                {
                    if (TryParseRegistryPath(item.TargetPath, out var hive, out var subKey))
                    {
                        using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
                        baseKey.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false);
                        removed++;
                    }
                }
                else if (Directory.Exists(item.TargetPath))
                {
                    FileSystem.DeleteDirectory(
                        item.TargetPath,
                        UIOption.OnlyErrorDialogs,
                        RecycleOption.SendToRecycleBin,
                        UICancelOption.DoNothing);
                    removed++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                // Skip an item that is locked or already gone; the rest still get processed.
            }
        }

        return removed;
    }

    private static LeftoverCandidate? MatchDirectory(string path, string[] tokens)
    {
        var name = Path.GetFileName(path);
        return tokens.Any(t => name.Contains(t, StringComparison.OrdinalIgnoreCase))
            ? new LeftoverCandidate { TargetPath = path, IsRegistryKey = false, IsSelected = false }
            : null;
    }

    // Only the app's own name is used. A publisher such as "Microsoft" would match
    // thousands of unrelated folders, and the user could delete the wrong ones.
    private static string[] GetMatchTokens(InstalledAppEntry app)
    {
        if (string.IsNullOrWhiteSpace(app.DisplayName))
        {
            return [];
        }

        var tokens = new List<string> { app.DisplayName };
        tokens.AddRange(app.DisplayName
            .Split([' ', '-', '_', '.', '(', ')', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(static word => word.Length >= 4));

        return tokens.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static (string FileName, string Arguments) SplitCommand(string command)
    {
        var trimmed = command.Trim();
        if (trimmed.StartsWith('"'))
        {
            var closing = trimmed.IndexOf('"', 1);
            if (closing > 0)
            {
                return (trimmed[1..closing], trimmed[(closing + 1)..].Trim());
            }
        }

        var space = trimmed.IndexOf(' ', StringComparison.Ordinal);
        return space < 0
            ? (trimmed, string.Empty)
            : (trimmed[..space], trimmed[(space + 1)..].Trim());
    }

    private static string GetHivePrefix(RegistryHive hive) => hive switch
    {
        RegistryHive.CurrentUser => "HKCU",
        RegistryHive.LocalMachine => "HKLM",
        RegistryHive.ClassesRoot => "HKCR",
        RegistryHive.Users => "HKU",
        _ => throw new ArgumentOutOfRangeException(nameof(hive))
    };

    private static bool ExportRegistryKey(string registryPath, string backupPath)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "reg.exe",
                ArgumentList = { "export", registryPath, backupPath, "/y" },
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });

            if (process is null)
            {
                return false;
            }

            process.WaitForExit();
            return process.ExitCode == 0 && File.Exists(backupPath);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool TryParseRegistryPath(string path, out RegistryHive hive, out string subKey)
    {
        hive = default;
        subKey = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var separator = path.IndexOf('\\', StringComparison.Ordinal);
        if (separator <= 0)
        {
            return false;
        }

        var prefix = path[..separator];
        var candidateSubKey = path[(separator + 1)..];
        // RegistryHive values are negative ints, so a numeric range check cannot detect "unknown".
        RegistryHive? parsed = prefix.ToUpperInvariant() switch
        {
            "HKCU" or "HKEY_CURRENT_USER" => RegistryHive.CurrentUser,
            "HKLM" or "HKEY_LOCAL_MACHINE" => RegistryHive.LocalMachine,
            "HKCR" or "HKEY_CLASSES_ROOT" => RegistryHive.ClassesRoot,
            "HKU" or "HKEY_USERS" => RegistryHive.Users,
            _ => null
        };

        if (parsed is not { } parsedHive)
        {
            subKey = string.Empty;
            return false;
        }

        hive = parsedHive;
        subKey = candidateSubKey;
        return true;
    }
}
