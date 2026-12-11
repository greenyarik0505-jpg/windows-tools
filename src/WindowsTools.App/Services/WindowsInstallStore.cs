using System.Runtime.InteropServices;
using Microsoft.Win32;
using WindowsTools.Core.Installing;

namespace WindowsTools.App.Services;

/// <summary>HKCU uninstall registry and shell shortcut registration requiring no elevation.</summary>
public sealed class WindowsInstallStore : IInstallRegistrationStore
{
    private const string _uninstallSubKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\WindowsTools";

    /// <inheritdoc />
    public void WriteUninstallEntry(InstallEntryMetadata entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        using var key = Registry.CurrentUser.CreateSubKey(_uninstallSubKey);
        if (key is null)
        {
            return;
        }

        key.SetValue("DisplayName", entry.DisplayName, RegistryValueKind.String);
        key.SetValue("DisplayVersion", entry.DisplayVersion, RegistryValueKind.String);
        key.SetValue("Publisher", entry.Publisher, RegistryValueKind.String);
        key.SetValue("InstallLocation", entry.InstallLocation, RegistryValueKind.String);
        key.SetValue("DisplayIcon", entry.DisplayIcon, RegistryValueKind.String);
        key.SetValue("UninstallString", entry.UninstallCommand, RegistryValueKind.String);
        key.SetValue("EstimatedSize", entry.EstimatedSizeKb, RegistryValueKind.DWord);
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
    }

    /// <inheritdoc />
    public void DeleteUninstallEntry()
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(_uninstallSubKey, throwOnMissingSubKey: false);
        }
        catch (UnauthorizedAccessException)
        {
            // Key already inaccessible or removed.
        }
    }

    /// <inheritdoc />
    public bool IsRegistered(string installDirectory)
    {
        using var key = Registry.CurrentUser.OpenSubKey(_uninstallSubKey);
        var registered = key?.GetValue("InstallLocation") as string;
        if (string.IsNullOrWhiteSpace(registered))
        {
            return false;
        }

        return string.Equals(
            Path.GetFullPath(registered).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(installDirectory).TrimEnd(Path.DirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);
    }

    /// <inheritdoc />
    public void CreateShortcut(string shortcutPath, string targetExePath, string description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(shortcutPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetExePath);

        var parent = Path.GetDirectoryName(shortcutPath);
        if (!string.IsNullOrWhiteSpace(parent))
        {
            Directory.CreateDirectory(parent);
        }

        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is null)
        {
            return;
        }

        object? shell = null;
        try
        {
            shell = Activator.CreateInstance(shellType);
            if (shell is null)
            {
                return;
            }

            dynamic dShell = shell;
            var shortcut = dShell.CreateShortcut(shortcutPath);
            shortcut.TargetPath = targetExePath;
            shortcut.WorkingDirectory = Path.GetDirectoryName(targetExePath) ?? string.Empty;
            shortcut.Description = description;
            shortcut.IconLocation = targetExePath;
            shortcut.Save();
        }
        catch (COMException)
        {
            // Shell shortcut creation can fail in headless containers without WSH.
        }
        finally
        {
            if (shell is not null && Marshal.IsComObject(shell))
            {
                Marshal.ReleaseComObject(shell);
            }
        }
    }

    /// <inheritdoc />
    public void RemoveShortcut(string shortcutPath)
    {
        if (string.IsNullOrWhiteSpace(shortcutPath) || !File.Exists(shortcutPath))
        {
            return;
        }

        try
        {
            File.Delete(shortcutPath);
        }
        catch (IOException)
        {
            // Ignore transient shell lock during uninstall.
        }
    }
}
