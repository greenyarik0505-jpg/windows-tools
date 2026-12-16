using WindowsTools.Core.Activities;
using WindowsTools.Modules.Island.Downloads;
using Xunit;

namespace WindowsTools.Modules.Island.Tests;

/// <summary>Unit tests for Island downloads classification, watcher lifecycle, temp filtering, and clean teardown.</summary>
public sealed class IslandDownloadsTests
{
    /// <summary>Verifies temporary browser files and system metadata are ignored as finished downloads.</summary>
    [Theory]
    [InlineData("installer.exe.crdownload", true)]
    [InlineData("archive.zip.PART", true)]
    [InlineData("bundle.tar.opdownload", true)]
    [InlineData("~$document.docx", true)]
    [InlineData("desktop.ini", true)]
    [InlineData("", true)]
    [InlineData("report.pdf", false)]
    public void ClassifiesTemporaryAndIgnoredFilesCorrectly(string fileName, bool expectedIgnored) =>
        Assert.Equal(expectedIgnored, DownloadFileClassifier.IsTemporaryOrIgnored(fileName));

    /// <summary>Verifies final file names, byte formatting, progress math, and folder resolution.</summary>
    [Fact]
    public void ClassifierFormatsSizesResolvesNamesAndComputesProgress()
    {
        Assert.Equal("setup.exe", DownloadFileClassifier.ResolveFinalTargetName(@"C:\Downloads\setup.exe.crdownload"));
        Assert.Null(DownloadFileClassifier.ResolveFinalTargetName("report.pdf"));
        Assert.Equal("0 B", DownloadFileClassifier.FormatByteSize(0));
        Assert.Equal("1.5 KB", DownloadFileClassifier.FormatByteSize(1536));
        Assert.Equal("2.5 GB", DownloadFileClassifier.FormatByteSize(2684354560));

        var now = DateTimeOffset.UtcNow;
        var settings = new DownloadMonitorSettings();
        Assert.True(settings.IsEnabled);
        Assert.Equal(1, settings.SchemaVersion);

        var active = new TrackedDownloadItem("1", @"C:\dl\iso.part", "iso", DownloadItemStage.InProgress, 500, 1000, 250, now, now, null);
        Assert.Equal(0.5, active.Progress);
        Assert.Null((active with { TotalBytes = null }).Progress);
        Assert.Equal(1.0, (active with { Stage = DownloadItemStage.Completed, TotalBytes = null, CompletedAtUtc = now }).Progress);
        Assert.Equal(@"D:\CustomDownloads", DownloadFileClassifier.ResolveWatchFolder(@" D:\CustomDownloads "));
        Assert.False(string.IsNullOrWhiteSpace(DownloadFileClassifier.ResolveWatchFolder("   ")));
    }

    /// <summary>Verifies temp files stay active with speed tracking until renamed to completed.</summary>
    [Fact]
    public void TemporaryDownloadTransitionsCleanlyOnRenameWithSpeedTracking()
    {
        long size = 1024;
        var (clock, hub, watcher, dir) = CreateHarness(_ => size);
        using (watcher)
        {
            var temp = Path.Combine(dir, "archive.zip.crdownload");
            var final = Path.Combine(dir, "archive.zip");
            watcher.HandleFileCreated(temp);
            Assert.Equal("archive.zip", Assert.Single(watcher.GetItems()).FileName);
            Assert.Equal(ActivityState.Active, hub.PrimaryActivity?.State);

            clock.Advance(TimeSpan.FromSeconds(2));
            size = 5120;
            watcher.HandleFileChanged(temp);
            Assert.Equal(2048, Assert.Single(watcher.GetItems()).BytesPerSecond);
            Assert.Contains("KB/s", hub.PrimaryActivity?.Subtitle, StringComparison.Ordinal);

            watcher.HandleFileRenamed(temp, final);
            var done = Assert.Single(watcher.GetItems());
            Assert.Equal(DownloadItemStage.Completed, done.Stage);
            Assert.Equal(1.0, done.Progress);
            Assert.Equal(ActivityState.Completed, hub.PrimaryActivity?.State);
        }
    }

    /// <summary>Verifies Firefox 0-byte placeholders next to active .part files stay suppressed until rename.</summary>
    [Fact]
    public void SuppressesZeroBytePlaceholderWhilePartFileIsActive()
    {
        var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var (_, _, watcher, dir) = CreateHarness(p => sizes.GetValueOrDefault(p));
        using (watcher)
        {
            var part = Path.Combine(dir, "video.mp4.part");
            var final = Path.Combine(dir, "video.mp4");
            sizes[part] = 4096;
            sizes[final] = 0;
            watcher.HandleFileCreated(part);
            watcher.HandleFileCreated(final);
            Assert.Equal(DownloadItemStage.InProgress, Assert.Single(watcher.GetItems()).Stage);

            sizes[final] = 8192;
            watcher.HandleFileRenamed(part, final);
            Assert.Equal(DownloadItemStage.Completed, Assert.Single(watcher.GetItems()).Stage);
            Assert.Equal(8192, Assert.Single(watcher.GetItems()).BytesReceived);
        }
    }

    /// <summary>Verifies completed items auto-expire cleanly and Dispose prevents ghost resurrection.</summary>
    [Fact]
    public void CompletedDownloadsAutoExpireAndStopLeavesNoGhosts()
    {
        var (clock, hub, watcher, dir) = CreateHarness(_ => 2048, TimeSpan.FromSeconds(30));
        using (watcher)
        {
            watcher.HandleFileCreated(Path.Combine(dir, "notes.txt"));
            Assert.NotNull(hub.PrimaryActivity);

            clock.Advance(TimeSpan.FromSeconds(30));
            Assert.Empty(watcher.GetItems());
            Assert.Null(hub.PrimaryActivity);

            var second = Path.Combine(dir, "setup.exe");
            watcher.HandleFileCreated(second);
            Assert.NotNull(hub.PrimaryActivity);

            watcher.Dispose();
            watcher.HandleFileCreated(Path.Combine(dir, "after-dispose.txt"));
            watcher.HandleFileChanged(second);
            Assert.Empty(watcher.GetItems());
            Assert.Null(hub.PrimaryActivity);
        }
    }

    /// <summary>Verifies real FileSystemWatcher events track created and renamed downloads cleanly.</summary>
    [Fact]
    public async Task RealFileSystemWatcherTracksCreatedAndRenamedDownloadAsync()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"wt_dl_real_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var hub = new ActivityHub();
            using var watcher = new DownloadsWatcherService(hub);
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            watcher.StateChanged += (_, _) => { if (watcher.GetItems().Any(i => i.Stage == DownloadItemStage.Completed && i.FileName == "real-download.txt")) { done.TrySetResult(); } };

            watcher.StartWatching(tempDir);
            var temp = Path.Combine(tempDir, "real-download.txt.crdownload");
            var final = Path.Combine(tempDir, "real-download.txt");
            await File.WriteAllTextAsync(temp, "hello world");
            File.Move(temp, final);

            Assert.Same(done.Task, await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(5))));
            Assert.Equal(DownloadItemStage.Completed, Assert.Single(watcher.GetItems()).Stage);
            watcher.StopWatching();
            Assert.Null(hub.PrimaryActivity);
        }
        finally
        {
            if (Directory.Exists(tempDir)) { new DirectoryInfo(tempDir).Delete(recursive: true); }
        }
    }

    private static (FakeClock Clock, ActivityHub Hub, DownloadsWatcherService Watcher, string Dir) CreateHarness(Func<string, long?> probe, TimeSpan? ttl = null)
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));
        var hub = new ActivityHub();
        var watcher = new DownloadsWatcherService(hub, timeProvider: clock, completedVisibility: ttl, fileSizeProbe: probe);
        var dir = Path.Combine(Path.GetTempPath(), $"wt_dl_{Guid.NewGuid():N}");
        watcher.StartWatching(dir);
        return (clock, hub, watcher, dir);
    }

    private sealed class FakeClock(DateTimeOffset utcNow) : TimeProvider
    {
        private readonly object _sync = new();
        private readonly List<FakeTimer> _timers = [];
        private DateTimeOffset _utcNow = utcNow;
        public override DateTimeOffset GetUtcNow() { lock (_sync) { return _utcNow; } }
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var t = new FakeTimer(this, callback, state, period);
            lock (_sync) { _timers.Add(t); }
            return t;
        }
        public void Advance(TimeSpan delta)
        {
            FakeTimer[] copy;
            lock (_sync) { _utcNow += delta; copy = [.. _timers]; }
            foreach (var t in copy) { t.Fire(); }
        }
        private sealed class FakeTimer(FakeClock owner, TimerCallback callback, object? state, TimeSpan period) : ITimer
        {
            private bool _disposed;
            public void Fire() { if (!_disposed && period != Timeout.InfiniteTimeSpan) { callback(state); } }
            public bool Change(TimeSpan d, TimeSpan p) => !_disposed;
            public void Dispose() { _disposed = true; lock (owner._sync) { owner._timers.Remove(this); } }
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
