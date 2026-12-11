using System.Diagnostics;

namespace WindowsTools.Core.Installing;

/// <summary>User-profile filesystem locations managed by the WindowsTools installer and uninstaller.</summary>
public sealed record InstallPaths(
    string InstallDirectory,
    string DataDirectory,
    string LocalDataDirectory,
    string StartMenuShortcutPath,
    string DesktopShortcutPath)
{
    /// <summary>Builds standard per-user (no-admin) installation paths for the active Windows profile.</summary>
    public static InstallPaths CreateDefault() => new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "WindowsTools"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WindowsTools"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WindowsTools"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "Windows", "Start Menu", "Programs", "WindowsTools.lnk"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "WindowsTools.lnk"));
}

/// <summary>Metadata registered under HKCU Add/Remove Programs during per-user installation.</summary>
public sealed record InstallEntryMetadata(
    string DisplayName,
    string DisplayVersion,
    string Publisher,
    string InstallLocation,
    string DisplayIcon,
    string UninstallCommand,
    int EstimatedSizeKb);

/// <summary>Persists per-user uninstall entries and Start Menu/Desktop shortcuts.</summary>
public interface IInstallRegistrationStore
{
    /// <summary>Writes or updates the per-user Apps &amp; Features uninstall entry.</summary>
    void WriteUninstallEntry(InstallEntryMetadata entry);

    /// <summary>Deletes the per-user Apps &amp; Features uninstall entry if present.</summary>
    void DeleteUninstallEntry();

    /// <summary>Returns whether a valid uninstall entry currently points to <paramref name="installDirectory"/>.</summary>
    bool IsRegistered(string installDirectory);

    /// <summary>Creates a standard Windows shell shortcut pointing to <paramref name="targetExePath"/>.</summary>
    void CreateShortcut(string shortcutPath, string targetExePath, string description);

    /// <summary>Removes an existing shortcut file if present.</summary>
    void RemoveShortcut(string shortcutPath);
}

/// <summary>CLI modes recognized by WindowsTools when invoked as an installer or uninstaller.</summary>
public enum InstallCliMode
{
    /// <summary>Normal tray application launch.</summary>
    None = 0,
    /// <summary>Install into current user's LocalAppData profile without admin rights.</summary>
    Install = 1,
    /// <summary>Uninstall from current user's profile with optional settings preservation.</summary>
    Uninstall = 2
}

/// <summary>Parsed installer/uninstaller command-line options.</summary>
public sealed record InstallCliOptions(InstallCliMode Mode, bool? KeepSettings = null);

/// <summary>Parses command-line flags for per-user install and uninstall workflows.</summary>
public static class InstallCliParser
{
    /// <summary>Extracts installer or uninstaller switches from command-line arguments.</summary>
    public static InstallCliOptions Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var mode = InstallCliMode.None;
        bool? keepSettings = null;

        foreach (var raw in args)
        {
            var arg = raw.Trim();
            if (arg.Equals("--install", StringComparison.OrdinalIgnoreCase)) { mode = InstallCliMode.Install; }
            else if (arg.Equals("--uninstall", StringComparison.OrdinalIgnoreCase)) { mode = InstallCliMode.Uninstall; }
            else if (arg.Equals("--keep-settings", StringComparison.OrdinalIgnoreCase)) { keepSettings = true; }
            else if (arg.Equals("--wipe-settings", StringComparison.OrdinalIgnoreCase)) { keepSettings = false; }
        }

        return new InstallCliOptions(mode, keepSettings);
    }
}

/// <summary>Coordinates per-user installation and uninstallation without requiring Administrator privileges.</summary>
public sealed class AppInstallerService
{
    private readonly IInstallRegistrationStore _registrationStore;

    /// <summary>Initializes a new instance of the <see cref="AppInstallerService"/> class.</summary>
    public AppInstallerService(IInstallRegistrationStore registrationStore)
    {
        ArgumentNullException.ThrowIfNull(registrationStore);
        _registrationStore = registrationStore;
    }

    /// <summary>Returns whether WindowsTools is registered as installed in <paramref name="paths"/>.</summary>
    public bool IsInstalled(InstallPaths? paths = null)
    {
        var resolved = paths ?? InstallPaths.CreateDefault();
        return Directory.Exists(resolved.InstallDirectory) && _registrationStore.IsRegistered(resolved.InstallDirectory);
    }

    /// <summary>Copies application files into user's LocalAppData, registers Apps &amp; Features entry, and creates shortcuts.</summary>
    public Task<string> InstallAsync(
        string sourceDirectory,
        string executableName,
        string displayVersion,
        InstallPaths? paths = null,
        bool createDesktopShortcut = false,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(executableName);
        ct.ThrowIfCancellationRequested();

        var resolved = paths ?? InstallPaths.CreateDefault();
        var srcFull = Path.GetFullPath(sourceDirectory).TrimEnd(Path.DirectorySeparatorChar);
        var dstFull = Path.GetFullPath(resolved.InstallDirectory).TrimEnd(Path.DirectorySeparatorChar);

        if (!string.Equals(srcFull, dstFull, StringComparison.OrdinalIgnoreCase))
        {
            CopyDirectory(srcFull, dstFull, ct);
        }

        var installedExe = Path.Combine(dstFull, executableName);
        var sizeBytes = Directory.EnumerateFiles(dstFull, "*", SearchOption.AllDirectories)
            .Sum(f => new FileInfo(f).Length);
        var sizeKb = (int)Math.Max(1, sizeBytes / 1024);

        _registrationStore.CreateShortcut(resolved.StartMenuShortcutPath, installedExe, "WindowsTools");
        if (createDesktopShortcut)
        {
            _registrationStore.CreateShortcut(resolved.DesktopShortcutPath, installedExe, "WindowsTools");
        }

        _registrationStore.WriteUninstallEntry(new InstallEntryMetadata(
            DisplayName: "WindowsTools",
            DisplayVersion: string.IsNullOrWhiteSpace(displayVersion) ? "1.0.0" : displayVersion,
            Publisher: "WindowsTools",
            InstallLocation: dstFull,
            DisplayIcon: installedExe,
            UninstallCommand: $"\"{installedExe}\" --uninstall",
            EstimatedSizeKb: sizeKb));

        return Task.FromResult(installedExe);
    }

    /// <summary>
    /// Unregisters WindowsTools, removes shortcuts and binaries, and either preserves or erases user settings.
    /// </summary>
    public Task UninstallAsync(
        InstallPaths? paths = null,
        bool keepSettings = true,
        string? runningBaseDirectory = null,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var resolved = paths ?? InstallPaths.CreateDefault();

        _registrationStore.DeleteUninstallEntry();
        _registrationStore.RemoveShortcut(resolved.StartMenuShortcutPath);
        _registrationStore.RemoveShortcut(resolved.DesktopShortcutPath);

        if (!keepSettings)
        {
            DeleteDirectorySafe(resolved.DataDirectory);
            DeleteDirectorySafe(resolved.LocalDataDirectory);
        }

        var dstFull = Path.GetFullPath(resolved.InstallDirectory).TrimEnd(Path.DirectorySeparatorChar);
        var runningFull = string.IsNullOrWhiteSpace(runningBaseDirectory)
            ? string.Empty
            : Path.GetFullPath(runningBaseDirectory).TrimEnd(Path.DirectorySeparatorChar);

        if (!string.IsNullOrEmpty(runningFull) && string.Equals(runningFull, dstFull, StringComparison.OrdinalIgnoreCase))
        {
            ScheduleSelfDeleteAfterExit(dstFull);
        }
        else
        {
            DeleteDirectorySafe(dstFull);
        }

        return Task.CompletedTask;
    }

    private static void CopyDirectory(string sourceDir, string targetDir, CancellationToken ct)
    {
        Directory.CreateDirectory(targetDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            ct.ThrowIfCancellationRequested();
            var dest = Path.Combine(targetDir, Path.GetFileName(file));
            File.Copy(file, dest, overwrite: true);
        }

        foreach (var subDir in Directory.EnumerateDirectories(sourceDir))
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(subDir);
            CopyDirectory(subDir, Path.Combine(targetDir, name), ct);
        }
    }

    private static void DeleteDirectorySafe(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return;
        }

        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A running executable or locked log handle cannot be unlinked synchronously.
        }
    }

    private static void ScheduleSelfDeleteAfterExit(string directory)
    {
        var escaped = directory.Replace("\"", string.Empty, StringComparison.Ordinal);
        Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c ping -n 2 127.0.0.1 >nul & rmdir /s /q \"{escaped}\"",
            CreateNoWindow = true,
            UseShellExecute = false
        });
    }
}
