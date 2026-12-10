using Microsoft.Extensions.Logging.Abstractions;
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
}
