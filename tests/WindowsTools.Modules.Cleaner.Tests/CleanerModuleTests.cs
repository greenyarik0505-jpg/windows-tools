using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;
using WindowsTools.Core.Settings;
using WindowsTools.Modules.Cleaner.Cleanup;
using WindowsTools.Modules.Cleaner.Uninstaller;
using WindowsTools.Modules.Cleaner.Winget;
using Xunit;

namespace WindowsTools.Modules.Cleaner.Tests;

public sealed class CleanerModuleTests : IDisposable
{
    private readonly string _tempDir;

    public CleanerModuleTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"wt-cleaner-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task CleanupScannerScansAndRequiresConfirmationAndBlocksOutsidePaths()
    {
        var cacheDir = Path.Combine(_tempDir, "cache");
        var outsideDir = Path.Combine(_tempDir, "system");
        Directory.CreateDirectory(cacheDir);
        Directory.CreateDirectory(outsideDir);

        var tempFile = Path.Combine(cacheDir, "item.tmp");
        var systemFile = Path.Combine(outsideDir, "important.dll");
        await File.WriteAllTextAsync(tempFile, "abc");
        await File.WriteAllTextAsync(systemFile, "xyz");

        var rules = new[] { new CleanupRule("test-cache", "Cleanup_Title", cacheDir) };
        var found = await CleanupScanner.ScanAsync(rules);

        Assert.Single(found);
        Assert.Equal(0, CleanupScanner.DeleteReviewed(found, rules, confirmed: false).DeletedCount);
        Assert.True(File.Exists(tempFile));

        var requestedDeletions = new List<string>();
        var deleted = CleanupScanner.DeleteReviewed(found, rules, confirmed: true, requestedDeletions.Add);
        Assert.Equal(1, deleted.DeletedCount);
        Assert.Single(requestedDeletions);
        Assert.Empty(deleted.FailedPaths);

        var failed = CleanupScanner.DeleteReviewed(
            found,
            rules,
            confirmed: true,
            _ => throw new IOException("locked"));
        Assert.Equal(0, failed.DeletedCount);
        Assert.Single(failed.FailedPaths);

        var outsideCandidate = new CleanupCandidate("test-cache", systemFile, 3, DateTimeOffset.UtcNow);
        Assert.Throws<UnauthorizedAccessException>(() =>
            CleanupScanner.DeleteReviewed([outsideCandidate], rules, confirmed: true));
    }

    [Fact]
    public async Task LockedFileIsReportedAndNotDeleted()
    {
        var root = Path.Combine(_tempDir, "cache");
        Directory.CreateDirectory(root);
        var locked = Path.Combine(root, "locked.tmp");
        await File.WriteAllTextAsync(locked, "busy");

        var rules = new[] { new CleanupRule("test-cache", "Cleanup_Title", root) };
        var found = await CleanupScanner.ScanAsync(rules);
        using var stream = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var result = CleanupScanner.DeleteReviewed(found, rules, confirmed: true);

        Assert.Equal(0, result.DeletedCount);
        Assert.Single(result.FailedPaths);
        Assert.True(File.Exists(locked));
    }

    [Fact]
    public void PathAllowListRejectsSiblingDirectoryWithSamePrefix()
    {
        var cacheRoot = Path.Combine(_tempDir, "cache");
        var rules = new[] { new CleanupRule("test-cache", "Cleanup_Title", cacheRoot) };

        Assert.False(CleanupScanner.IsPathAllowed(Path.Combine(_tempDir, "cache-evil", "item.tmp"), rules));
        Assert.True(CleanupScanner.IsPathAllowed(Path.Combine(cacheRoot, "sub", "item.tmp"), rules));
    }

    [Fact]
    public async Task ScanSkipsFilesYoungerThanMinAge()
    {
        var root = Path.Combine(_tempDir, "downloads");
        Directory.CreateDirectory(root);
        var fresh = Path.Combine(root, "fresh.tmp");
        var old = Path.Combine(root, "old.tmp");
        await File.WriteAllTextAsync(fresh, "new");
        await File.WriteAllTextAsync(old, "old");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-40));

        var rules = new[] { new CleanupRule("downloads", "Cleanup_Title", root, "*", TimeSpan.FromDays(30)) };
        var found = await CleanupScanner.ScanAsync(rules);

        Assert.Single(found);
        Assert.Equal(old, found[0].FilePath);
    }

    [Fact]
    public void LeftoverFinderLeavesAllCandidatesUncheckedByDefault()
    {
        var appDir = Path.Combine(_tempDir, "MyCoolApp");
        Directory.CreateDirectory(appDir);

        var app = new InstalledAppEntry("id1", "MyCoolApp", "Acme", "1.0", "uninstall.exe", false);
        var leftovers = AppUninstallerService.FindLeftoverDirectories(app, [_tempDir]);

        Assert.Single(leftovers);
        Assert.False(leftovers[0].IsSelected);
    }

    [Fact]
    public async Task WingetParserHandlesLocalizedHeadersAndExclusions()
    {
        const string sampleOutput = """
            Назва                  Ідентифікатор      Версія   Доступно Джерело
            -------------------------------------------------------------------
            Visual Studio Code     Microsoft.VSCode   1.90.0   1.91.0   winget
            Git                    Git.Git            2.44.0   2.45.0   winget
            """;

        var parsed = WingetUpdateService.ParseUpgradeTable(sampleOutput);
        Assert.Equal(2, parsed.Count);
        Assert.Equal("Microsoft.VSCode", parsed[0].Id);
        Assert.Equal("Git.Git", parsed[1].Id);

        var store = new FileSettingsStore(_tempDir, NullLogger<FileSettingsStore>.Instance);
        var service = new WingetUpdateService(store);
        await service.InitializeAsync();
        await service.ExcludePackageAsync("Git.Git");

        var filtered = service.FilterExcluded(parsed);
        Assert.Single(filtered);
        Assert.Equal("Microsoft.VSCode", filtered[0].Id);
    }

    [Fact]
    public void LeftoverFinderIgnoresPublisherOnlyFoldersAndFindsNestedAppFolders()
    {
        Directory.CreateDirectory(Path.Combine(_tempDir, "Acme"));
        Directory.CreateDirectory(Path.Combine(_tempDir, "Acme", "MyCoolApp"));

        var app = new InstalledAppEntry("id1", "MyCoolApp", "Acme", "1.0", "uninstall.exe", false);
        var leftovers = AppUninstallerService.FindLeftoverDirectories(app, [_tempDir]);

        Assert.Single(leftovers);
        Assert.EndsWith(@"Acme\MyCoolApp", leftovers[0].TargetPath, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RegistryLeftoversAreBackedUpBeforeRemoval()
    {
        const string keyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\WindowsToolsTestApp";
        using (var key = Registry.CurrentUser.CreateSubKey(keyPath)
            ?? throw new InvalidOperationException("Could not create the test registry key."))
        {
            key.SetValue("DisplayName", "WindowsTools Test App");
            key.SetValue("Publisher", "WindowsToolsTests");
        }

        try
        {
            var app = new InstalledAppEntry(
                "WindowsToolsTestApp", "WindowsTools Test App", "WindowsToolsTests", "1.0", "uninstall.exe", false);

            var leftovers = AppUninstallerService.FindLeftoverRegistryKeys(app);
            Assert.Contains(
                leftovers,
                leftover => leftover.IsRegistryKey &&
                            leftover.TargetPath.EndsWith("WindowsToolsTestApp", StringComparison.OrdinalIgnoreCase));

            foreach (var leftover in leftovers)
            {
                leftover.IsSelected = true;
            }

            var backupDir = Path.Combine(_tempDir, "registry-backup");
            var removed = AppUninstallerService.RemoveSelectedLeftovers(leftovers, backupDir, confirmed: true);

            Assert.True(removed >= 1);
            Assert.NotEmpty(Directory.GetFiles(backupDir, "*.reg"));
            using var check = Registry.CurrentUser.OpenSubKey(keyPath);
            Assert.Null(check);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(keyPath, throwOnMissingSubKey: false);
        }
    }
}
