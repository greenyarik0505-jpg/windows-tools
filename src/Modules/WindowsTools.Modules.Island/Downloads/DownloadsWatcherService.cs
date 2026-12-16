using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using WindowsTools.Core.Activities;

namespace WindowsTools.Modules.Island.Downloads;

/// <summary>Watches a configured folder using <see cref="FileSystemWatcher"/> and publishes downloads to <see cref="IActivityHub"/>.</summary>
public sealed class DownloadsWatcherService : IDisposable
{
    internal const string ActivityId = "downloads";
    internal const string ModuleId = "island";
    private static readonly TimeSpan _defaultCompletedVisibility = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan _maintenanceInterval = TimeSpan.FromSeconds(1);

    private readonly IActivityHub _activityHub;
    private readonly Func<DownloadsWatcherService, object>? _expandedContentFactory;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _completedVisibility;
    private readonly Func<string, long?> _fileSizeProbe;
    private readonly object _sync = new();
    private readonly Lock _hubSync = new();
    private readonly Dictionary<string, TrackedDownloadItem> _items = new(StringComparer.OrdinalIgnoreCase);

    private FileSystemWatcher? _watcher;
    private ITimer? _maintenanceTimer;
    private IDisposable? _registration;
    private string? _watchedFolder;
    private bool _disposed;

    /// <inheritdoc/>
    public DownloadsWatcherService(
        IActivityHub activityHub,
        Func<DownloadsWatcherService, object>? expandedContentFactory = null,
        TimeProvider? timeProvider = null,
        TimeSpan? completedVisibility = null,
        Func<string, long?>? fileSizeProbe = null)
    {
        ArgumentNullException.ThrowIfNull(activityHub);
        _activityHub = activityHub;
        _expandedContentFactory = expandedContentFactory;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _completedVisibility = completedVisibility ?? _defaultCompletedVisibility;
        _fileSizeProbe = fileSizeProbe ?? TryGetFileSize;
    }

    /// <summary>Occurs when tracked downloads or the watched folder change.</summary>
    public event EventHandler? StateChanged;

    /// <summary>Gets the watched folder path, or <see langword="null"/> when stopped.</summary>
    public string? WatchedFolder { get { lock (_sync) { return _watchedFolder; } } }

    /// <summary>Returns active downloads first, then recently completed downloads.</summary>
    public IReadOnlyList<TrackedDownloadItem> GetItems()
    {
        lock (_sync)
        {
            return [.. _items.Values.OrderBy(i => i.Stage).ThenByDescending(i => i.LastUpdatedUtc)];
        }
    }

    /// <summary>Starts watching <paramref name="folderPath"/> cleanly.</summary>
    public void StartWatching(string folderPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderPath);
        lock (_sync)
        {
            if (_disposed) { return; }
            TearDownWatcherAndClearLocked();
            _watchedFolder = folderPath.Trim();
            if (Directory.Exists(_watchedFolder))
            {
                try
                {
                    var w = new FileSystemWatcher(_watchedFolder)
                    {
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite,
                        IncludeSubdirectories = false,
                        EnableRaisingEvents = true
                    };
                    w.Created += OnWatcherCreated;
                    w.Changed += OnWatcherChanged;
                    w.Renamed += OnWatcherRenamed;
                    w.Deleted += OnWatcherDeleted;
                    w.Error += OnWatcherError;
                    _watcher = w;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    _watcher = null;
                }
            }
        }

        PublishAndNotify();
    }

    /// <summary>Stops watching and clears all tracked items and Island activities.</summary>
    public void StopWatching()
    {
        lock (_sync) { TearDownWatcherAndClearLocked(); _watchedFolder = null; }
        PublishAndNotify();
    }

    /// <summary>Refreshes localized Island labels after a language switch.</summary>
    public void RefreshLocalization() => PublishAndNotify();

    /// <summary>Dismisses a single tracked download item.</summary>
    public void Dismiss(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) { return; }
        var removed = false;
        lock (_sync)
        {
            var key = _items.FirstOrDefault(p => string.Equals(p.Value.Id, id, StringComparison.Ordinal)).Key;
            if (key is not null) { removed = _items.Remove(key); SyncMaintenanceTimerLocked(); }
        }

        if (removed) { PublishAndNotify(); }
    }

    /// <summary>Launches the downloaded file via the Windows default handler.</summary>
    public static bool TryOpenFile(string? filePath) => StartShellTarget(filePath, filePath);

    /// <summary>Reveals the downloaded file in Windows File Explorer.</summary>
    public static bool TryRevealInExplorer(string? filePath) =>
        StartShellTarget(filePath, "explorer.exe", filePath is null ? null : $"/select,\"{filePath}\"");

    /// <summary>Processes a file creation notification.</summary>
    public void HandleFileCreated(string fullPath) => ProcessFileEvent(fullPath, null, false);

    /// <summary>Processes a file size or modification notification.</summary>
    public void HandleFileChanged(string fullPath) => ProcessFileEvent(fullPath, null, true);

    /// <summary>Processes a file rename notification.</summary>
    public void HandleFileRenamed(string? oldPath, string newPath) => ProcessFileEvent(newPath, oldPath, false);

    /// <summary>Processes a file deletion notification.</summary>
    public void HandleFileDeleted(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) { return; }
        bool changed;
        lock (_sync) { changed = _items.Remove(fullPath); SyncMaintenanceTimerLocked(); }
        if (changed) { PublishAndNotify(); }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) { return; }
            _disposed = true;
            TearDownWatcherAndClearLocked();
            _watchedFolder = null;
        }

        lock (_hubSync) { ClearHubActivityLocked(); }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RunMaintenance()
    {
        var now = _timeProvider.GetUtcNow();
        var changed = false;
        lock (_sync)
        {
            if (_disposed || _watchedFolder is null || _items.Count == 0) { return; }
            foreach (var pair in _items.ToArray())
            {
                var item = pair.Value;
                if (item.Stage == DownloadItemStage.Completed && item.CompletedAtUtc is { } done && now - done >= _completedVisibility)
                {
                    changed |= _items.Remove(pair.Key);
                }
                else if (item.Stage == DownloadItemStage.InProgress && _fileSizeProbe(pair.Key) is long size)
                {
                    changed |= UpdateInProgressSizeLocked(pair.Key, item, size, now);
                }
            }

            SyncMaintenanceTimerLocked();
        }

        if (changed) { PublishAndNotify(); }
    }

    private void ProcessFileEvent(string fullPath, string? previousPath, bool requireExistingSize)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) { return; }
        var now = _timeProvider.GetUtcNow();
        var changed = false;
        lock (_sync)
        {
            if (_disposed || _watchedFolder is null) { return; }
            TrackedDownloadItem? previous = null;
            if (!string.IsNullOrWhiteSpace(previousPath) && _items.Remove(previousPath, out var renamedFrom))
            {
                previous = renamedFrom;
                changed = true;
            }

            var probed = _fileSizeProbe(fullPath);
            if (!requireExistingSize || probed is not null)
            {
                var size = probed ?? previous?.BytesReceived ?? 0;
                if (DownloadFileClassifier.IsTemporaryDownloadFile(fullPath))
                {
                    if (_items.TryGetValue(fullPath, out var existing)) { changed |= UpdateInProgressSizeLocked(fullPath, existing, size, now); }
                    else
                    {
                        var name = DownloadFileClassifier.ResolveFinalTargetName(fullPath) ?? Path.GetFileName(fullPath);
                        _items[fullPath] = new TrackedDownloadItem(previous?.Id ?? Guid.NewGuid().ToString("N"), fullPath, name, DownloadItemStage.InProgress, size, null, 0, now, now, null);
                        changed = true;
                    }
                }
                else if (!DownloadFileClassifier.IsTemporaryOrIgnored(fullPath))
                {
                    var fileName = Path.GetFileName(fullPath);
                    // Firefox creates a 0-byte placeholder next to "<name>.part"; wait for rename or data.
                    if (previous is null && size == 0 && _items.Values.Any(v => v.Stage == DownloadItemStage.InProgress && string.Equals(v.FileName, fileName, StringComparison.OrdinalIgnoreCase))) { return; }
                    if (previous is not null)
                    {
                        foreach (var k in _items.Where(p => p.Value.Stage == DownloadItemStage.InProgress && string.Equals(p.Value.FileName, fileName, StringComparison.OrdinalIgnoreCase)).Select(p => p.Key).ToArray()) { _items.Remove(k); }
                    }

                    if (_items.TryGetValue(fullPath, out var existing) && previous is null)
                    {
                        if (existing.BytesReceived != size) { _items[fullPath] = existing with { BytesReceived = size, TotalBytes = size > 0 ? size : null, LastUpdatedUtc = now }; changed = true; }
                    }
                    else
                    {
                        _items[fullPath] = new TrackedDownloadItem(previous?.Id ?? existing?.Id ?? Guid.NewGuid().ToString("N"), fullPath, fileName, DownloadItemStage.Completed, size, size > 0 ? size : null, 0, existing?.DiscoveredAtUtc ?? now, now, now);
                        changed = true;
                    }
                }
            }

            if (changed) { SyncMaintenanceTimerLocked(); }
        }

        if (changed) { PublishAndNotify(); }
    }

    private bool UpdateInProgressSizeLocked(string fullPath, TrackedDownloadItem existing, long size, DateTimeOffset now)
    {
        var elapsed = now - existing.LastUpdatedUtc;
        var delta = size - existing.BytesReceived;
        var speed = delta <= 0 ? 0 : elapsed.TotalSeconds >= 0.25 ? delta / elapsed.TotalSeconds : existing.BytesPerSecond;
        if (size == existing.BytesReceived && Math.Abs(speed - existing.BytesPerSecond) <= 1.0) { return false; }
        _items[fullPath] = existing with { BytesReceived = size, BytesPerSecond = speed, LastUpdatedUtc = now };
        return true;
    }

    private void OnWatcherCreated(object sender, FileSystemEventArgs e) => HandleFileCreated(e.FullPath);
    private void OnWatcherChanged(object sender, FileSystemEventArgs e) => HandleFileChanged(e.FullPath);
    private void OnWatcherRenamed(object sender, RenamedEventArgs e) => HandleFileRenamed(e.OldFullPath, e.FullPath);
    private void OnWatcherDeleted(object sender, FileSystemEventArgs e) => HandleFileDeleted(e.FullPath);
    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        string? folder;
        lock (_sync) { if (_disposed) { return; } folder = _watchedFolder; }
        if (!string.IsNullOrWhiteSpace(folder)) { StartWatching(folder); }
    }

    private void SyncMaintenanceTimerLocked()
    {
        if (_disposed || _items.Count == 0 || _watchedFolder is null) { _maintenanceTimer?.Dispose(); _maintenanceTimer = null; return; }
        _maintenanceTimer ??= _timeProvider.CreateTimer(static s => ((DownloadsWatcherService)s!).RunMaintenance(), this, _maintenanceInterval, _maintenanceInterval);
    }

    private void TearDownWatcherAndClearLocked()
    {
        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Created -= OnWatcherCreated;
            _watcher.Changed -= OnWatcherChanged;
            _watcher.Renamed -= OnWatcherRenamed;
            _watcher.Deleted -= OnWatcherDeleted;
            _watcher.Error -= OnWatcherError;
            _watcher.Dispose();
            _watcher = null;
        }

        _maintenanceTimer?.Dispose();
        _maintenanceTimer = null;
        _items.Clear();
    }

    private void PublishAndNotify()
    {
        TrackedDownloadItem[] snapshot;
        lock (_sync) { snapshot = _disposed ? [] : [.. _items.Values.OrderBy(i => i.Stage).ThenByDescending(i => i.LastUpdatedUtc)]; }

        var cleared = false;
        lock (_hubSync)
        {
            lock (_sync) { if (_disposed || snapshot.Length == 0 || _items.Count == 0) { ClearHubActivityLocked(); cleared = true; } }
            if (!cleared)
            {
                var descriptor = BuildDescriptor(snapshot);
                if (_registration is null || !_activityHub.TryUpdate(descriptor)) { _registration?.Dispose(); _registration = _activityHub.Publish(descriptor); }
            }
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ClearHubActivityLocked()
    {
        _registration?.Dispose();
        _registration = null;
        _activityHub.Remove(ModuleId, ActivityId);
    }

    private ActivityDescriptor BuildDescriptor(TrackedDownloadItem[] items)
    {
        var primary = items[0];
        var inProgressCount = items.Count(item => item.Stage == DownloadItemStage.InProgress);
        var sizeText = DownloadFileClassifier.FormatByteSize(primary.BytesReceived);
        string subtitle = inProgressCount > 0
            ? primary.BytesPerSecond >= 1.0
                ? string.Concat(sizeText, " · ", DownloadFileClassifier.FormatByteSize((long)primary.BytesPerSecond), "/s")
                : primary.BytesReceived > 0 ? $"{IslandStrings.Get("Island_Downloads_Downloading", "Downloading...")} ({sizeText})" : IslandStrings.Get("Island_Downloads_Downloading", "Downloading...")
            : items.Length == 1
                ? primary.BytesReceived > 0 ? $"{IslandStrings.Get("Island_Downloads_Ready", "Downloaded")} · {sizeText}" : IslandStrings.Get("Island_Downloads_Ready", "Downloaded")
                : IslandStrings.Get("Island_Downloads_MultipleReady", "{0} files downloaded").Replace("{0}", items.Length.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);

        return new ActivityDescriptor(
            ActivityId, ModuleId, primary.FileName, subtitle, "\uE896",
            inProgressCount > 0 ? ActivityPriority.Normal : ActivityPriority.Low,
            inProgressCount > 0 ? ActivityState.Active : ActivityState.Completed,
            primary.Progress,
            _expandedContentFactory is null ? null : () => _expandedContentFactory(this),
            primary.Stage == DownloadItemStage.Completed ? () => TryOpenFile(primary.FilePath) : null);
    }

    private static bool StartShellTarget(string? filePath, string? target, string? arguments = null)
    {
        if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(target) || !File.Exists(filePath)) { return false; }
        try
        {
            var psi = arguments is null ? new ProcessStartInfo(target) { UseShellExecute = true } : new ProcessStartInfo(target, arguments) { UseShellExecute = true };
            using var process = Process.Start(psi);
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException) { return false; }
    }

    private static long? TryGetFileSize(string filePath)
    {
        try { var info = new FileInfo(filePath); return info.Exists ? info.Length : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }
}
