using System.Globalization;
using Microsoft.Win32;
using WindowsTools.Core.Settings;

namespace WindowsTools.Modules.Island.Downloads;

/// <summary>Persisted configuration for Island download folder monitoring.</summary>
public sealed class DownloadMonitorSettings : IVersionedSettings
{
    /// <inheritdoc />
    public int SchemaVersion { get; set; } = 1;

    /// <summary>Whether watching the selected folder is enabled.</summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>Custom folder path to watch; empty uses the user's Downloads folder.</summary>
    public string? WatchFolderPath { get; set; }
}

/// <summary>Lifecycle stage of a tracked download in the watched folder.</summary>
public enum DownloadItemStage
{
    /// <summary>File transfer is still in progress.</summary>
    InProgress = 0,

    /// <summary>File finished downloading and is ready to open.</summary>
    Completed = 1
}

/// <summary>Snapshot representing an active or completed download tracked for Island.</summary>
public sealed record TrackedDownloadItem(
    string Id, string FilePath, string FileName, DownloadItemStage Stage,
    long BytesReceived, long? TotalBytes, double BytesPerSecond,
    DateTimeOffset DiscoveredAtUtc, DateTimeOffset LastUpdatedUtc, DateTimeOffset? CompletedAtUtc)
{
    /// <summary>Normalized completion progress in [0, 1] when known.</summary>
    public double? Progress =>
        Stage == DownloadItemStage.Completed ? 1.0 :
        TotalBytes is > 0 and var total ? Math.Clamp((double)BytesReceived / total, 0.0, 1.0) : null;
}

/// <summary>Classifies browser temporary files and resolves default Windows Downloads paths.</summary>
public static class DownloadFileClassifier
{
    private const string _downloadsGuid = "{374DE290-123F-4565-9164-39C4925E467B}";
    private const string _shellFoldersKey = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders";
    private static readonly string[] _tempExts = [".crdownload", ".part", ".tmp", ".opdownload", ".partial", ".download", ".!ut", ".bc!", ".filepart"];
    private static readonly string[] _ignoredNames = ["desktop.ini", "thumbs.db", ".ds_store"];

    /// <summary>Returns <see langword="true"/> for incomplete browser download files.</summary>
    public static bool IsTemporaryDownloadFile(string? path)
    {
        var name = ExtractFileName(path);
        return !string.IsNullOrEmpty(name) && _tempExts.Any(ext => name.EndsWith(ext, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Returns <see langword="true"/> when a file should never surface as a completed download.</summary>
    public static bool IsTemporaryOrIgnored(string? path)
    {
        var name = ExtractFileName(path);
        return string.IsNullOrEmpty(name) || IsTemporaryDownloadFile(name) ||
            name.StartsWith("~$", StringComparison.Ordinal) ||
            _ignoredNames.Any(ignored => string.Equals(name, ignored, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Strips a known browser temporary suffix, returning <see langword="null"/> if none matches.</summary>
    public static string? ResolveFinalTargetName(string? tempPath)
    {
        var name = ExtractFileName(tempPath);
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        var ext = _tempExts.FirstOrDefault(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase) && name.Length > e.Length);
        return ext is null ? null : name[..^ext.Length];
    }

    /// <summary>Formats a byte count into readable B/KB/MB/GB text using invariant culture.</summary>
    public static string FormatByteSize(long bytes)
    {
        var safe = Math.Max(0, bytes);
        if (safe < 1024)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{safe} B");
        }

        string[] units = ["KB", "MB", "GB", "TB"];
        var value = safe / 1024.0;
        var unit = 0;
        while (value >= 1024.0 && unit < units.Length - 1)
        {
            value /= 1024.0;
            unit++;
        }

        return string.Create(CultureInfo.InvariantCulture, $"{value:0.#} {units[unit]}");
    }

    /// <summary>Resolves the active watch folder, falling back to the user's Downloads folder.</summary>
    public static string ResolveWatchFolder(string? configuredPath) =>
        !string.IsNullOrWhiteSpace(configuredPath) ? configuredPath.Trim() : GetDefaultDownloadsFolder();

    /// <summary>Returns the user's Windows Downloads folder path.</summary>
    public static string GetDefaultDownloadsFolder()
    {
        try
        {
            if (Registry.GetValue(_shellFoldersKey, _downloadsGuid, null) is string raw && !string.IsNullOrWhiteSpace(raw))
            {
                return Environment.ExpandEnvironmentVariables(raw);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Fall back cleanly when registry shell folder lookup is unavailable.
        }

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrWhiteSpace(profile) ? Path.Combine(Path.GetTempPath(), "Downloads") : Path.Combine(profile, "Downloads");
    }

    private static string ExtractFileName(string? path) =>
        string.IsNullOrWhiteSpace(path) ? string.Empty : Path.GetFileName(path.Trim());
}
