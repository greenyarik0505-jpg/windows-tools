using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using WindowsTools.Core.Updates;
using Xunit;

namespace WindowsTools.Core.Tests;

/// <summary>
/// Unit tests for <see cref="GitHubUpdateService"/> release parsing, SHA-256 verification, and staging.
/// </summary>
public sealed class GitHubUpdateServiceTests : IDisposable
{
    private readonly string _tempDir;

    /// <summary>
    /// Initializes a new instance of the <see cref="GitHubUpdateServiceTests"/> class.
    /// </summary>
    public GitHubUpdateServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"wt-update-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    /// <summary>
    /// Verifies GitHub Releases JSON parsing selects the architecture-matching asset and compares versions accurately.
    /// </summary>
    [Theory]
    [InlineData(Architecture.X64, "win-x64")]
    [InlineData(Architecture.Arm64, "win-arm64")]
    public async Task CheckForUpdateAsyncSelectsArchitectureAsset(Architecture arch, string expectedRid)
    {
        const string json = """
        {
          "tag_name": "v0.2.0",
          "draft": false,
          "prerelease": false,
          "html_url": "https://github.com/greenyarik0505-jpg/windows-tools/releases/tag/v0.2.0",
          "assets": [
            {
              "name": "WindowsTools-v0.2.0-win-x64.zip",
              "browser_download_url": "https://github.com/greenyarik0505-jpg/windows-tools/releases/download/v0.2.0/WindowsTools-v0.2.0-win-x64.zip"
            },
            {
              "name": "WindowsTools-v0.2.0-win-x64.zip.sha256",
              "browser_download_url": "https://github.com/greenyarik0505-jpg/windows-tools/releases/download/v0.2.0/WindowsTools-v0.2.0-win-x64.zip.sha256"
            },
            {
              "name": "WindowsTools-v0.2.0-win-arm64.zip",
              "browser_download_url": "https://github.com/greenyarik0505-jpg/windows-tools/releases/download/v0.2.0/WindowsTools-v0.2.0-win-arm64.zip"
            },
            {
              "name": "WindowsTools-v0.2.0-win-arm64.zip.sha256",
              "browser_download_url": "https://github.com/greenyarik0505-jpg/windows-tools/releases/download/v0.2.0/WindowsTools-v0.2.0-win-arm64.zip.sha256"
            }
          ]
        }
        """;

        using var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        });
        using var service = new GitHubUpdateService(new Version(0, 1, 0), httpMessageHandler: handler, architecture: arch);

        var result = await service.CheckForUpdateAsync();

        Assert.True(result.IsUpdateAvailable);
        Assert.NotNull(result.LatestRelease);
        Assert.Equal(new Version(0, 2, 0), result.LatestRelease.Version);
        Assert.Equal($"WindowsTools-v0.2.0-{expectedRid}.zip", result.LatestRelease.AssetName);

        using var upToDateService = new GitHubUpdateService(new Version(0, 2, 0), httpMessageHandler: handler, architecture: arch);
        var upToDate = await upToDateService.CheckForUpdateAsync();
        Assert.False(upToDate.IsUpdateAvailable);
    }

    /// <summary>
    /// Verifies that a valid release archive matching its SHA-256 checksum is extracted cleanly.
    /// </summary>
    [Fact]
    public async Task DownloadAndVerifyAsyncExtractsVerifiedArchive()
    {
        var zipBytes = CreateZipBytes([("WindowsTools.App.exe", "binary-payload"), ("core.dll", "lib")]);
        var hashHex = Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant();
        var shaText = $"{hashHex}  WindowsTools-v0.2.0-win-x64.zip{Environment.NewLine}";

        var release = new UpdateReleaseInfo(
            new Version(0, 2, 0),
            "v0.2.0",
            new Uri("https://github.com/example/app.zip"),
            new Uri("https://github.com/example/app.zip.sha256"),
            "WindowsTools-v0.2.0-win-x64.zip");

        using var handler = new StubHttpMessageHandler(req =>
            req.RequestUri!.AbsolutePath.EndsWith(".sha256", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(shaText) }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) });

        using var service = new GitHubUpdateService(new Version(0, 1, 0), httpMessageHandler: handler);
        var stagingRoot = Path.Combine(_tempDir, "staging");

        var stagedDir = await service.DownloadAndVerifyAsync(release, stagingRoot);

        Assert.True(File.Exists(Path.Combine(stagedDir, "WindowsTools.App.exe")));
        Assert.True(File.Exists(Path.Combine(stagedDir, "core.dll")));
        Assert.Empty(Directory.GetFiles(stagingRoot, "*.zip"));
    }

    /// <summary>
    /// Verifies that corrupted or tampered archives fail SHA-256 validation and leave no staged payload behind.
    /// </summary>
    [Fact]
    public async Task DownloadAndVerifyAsyncRejectsTamperedArchive()
    {
        var zipBytes = CreateZipBytes([("WindowsTools.App.exe", "tampered")]);
        var wrongHash = new string('a', 64);

        var release = new UpdateReleaseInfo(
            new Version(0, 2, 0),
            "v0.2.0",
            new Uri("https://github.com/example/app.zip"),
            new Uri("https://github.com/example/app.zip.sha256"),
            "WindowsTools-v0.2.0-win-x64.zip");

        using var handler = new StubHttpMessageHandler(req =>
            req.RequestUri!.AbsolutePath.EndsWith(".sha256", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{wrongHash}  app.zip") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) });

        using var service = new GitHubUpdateService(new Version(0, 1, 0), httpMessageHandler: handler);
        var stagingRoot = Path.Combine(_tempDir, "staging-bad");

        await Assert.ThrowsAsync<InvalidDataException>(() => service.DownloadAndVerifyAsync(release, stagingRoot));
        Assert.Empty(Directory.GetFiles(stagingRoot, "*.zip"));
        Assert.False(Directory.Exists(Path.Combine(stagingRoot, "v0.2.0")));
    }

    /// <summary>
    /// Verifies that archives missing the main executable or containing ZipSlip paths are rejected.
    /// </summary>
    [Fact]
    public async Task DownloadAndVerifyAsyncRejectsZipSlipAndMissingExecutable()
    {
        var slipBytes = CreateZipBytes([("../escape.txt", "evil"), ("WindowsTools.App.exe", "exe")]);
        var slipHash = Convert.ToHexString(SHA256.HashData(slipBytes)).ToLowerInvariant();
        var release = new UpdateReleaseInfo(
            new Version(0, 2, 0),
            "v0.2.0",
            new Uri("https://github.com/example/app.zip"),
            new Uri("https://github.com/example/app.zip.sha256"),
            "WindowsTools-v0.2.0-win-x64.zip");

        using var slipHandler = new StubHttpMessageHandler(req =>
            req.RequestUri!.AbsolutePath.EndsWith(".sha256", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(slipHash) }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(slipBytes) });

        using var slipService = new GitHubUpdateService(new Version(0, 1, 0), httpMessageHandler: slipHandler);
        await Assert.ThrowsAsync<InvalidDataException>(
            () => slipService.DownloadAndVerifyAsync(release, Path.Combine(_tempDir, "staging-slip")));
        Assert.False(File.Exists(Path.Combine(_tempDir, "escape.txt")));

        var missingExeBytes = CreateZipBytes([("readme.txt", "no exe")]);
        var missingHash = Convert.ToHexString(SHA256.HashData(missingExeBytes)).ToLowerInvariant();
        using var missingHandler = new StubHttpMessageHandler(req =>
            req.RequestUri!.AbsolutePath.EndsWith(".sha256", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(missingHash) }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(missingExeBytes) });

        using var missingService = new GitHubUpdateService(new Version(0, 1, 0), httpMessageHandler: missingHandler);
        await Assert.ThrowsAsync<InvalidDataException>(
            () => missingService.DownloadAndVerifyAsync(release, Path.Combine(_tempDir, "staging-noexe")));
    }

    /// <summary>
    /// Verifies that the update swap script upgrades target binaries from N to N+1 without deleting user settings.
    /// </summary>
    [Fact]
    public async Task LaunchStagedUpdateInstallerSwapsFilesWithoutTouchingSettings()
    {
        var stagedDir = Path.Combine(_tempDir, "staged-v2");
        var targetDir = Path.Combine(_tempDir, "install-dir");
        var settingsDir = Path.Combine(_tempDir, "appdata-settings");
        var scriptsDir = Path.Combine(_tempDir, "scripts");

        Directory.CreateDirectory(stagedDir);
        Directory.CreateDirectory(targetDir);
        Directory.CreateDirectory(settingsDir);
        File.WriteAllText(Path.Combine(targetDir, "WindowsTools.App.exe"), "v0.1.0");
        File.WriteAllText(Path.Combine(stagedDir, "WindowsTools.App.exe"), "v0.2.0");
        File.WriteAllText(Path.Combine(settingsDir, "tools.json"), """{"keep":true}""");

        using var dummyProcess = Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = "/c exit 0",
            CreateNoWindow = true,
            UseShellExecute = false
        })!;
        await dummyProcess.WaitForExitAsync();

        GitHubUpdateService.LaunchStagedUpdateInstaller(
            stagedDir,
            targetDir,
            dummyProcess.Id,
            scriptsDir,
            relaunchAfterInstall: false);

        for (var i = 0; i < 40; i++)
        {
            if (File.ReadAllText(Path.Combine(targetDir, "WindowsTools.App.exe")) == "v0.2.0" &&
                !Directory.Exists(stagedDir))
            {
                break;
            }

            await Task.Delay(150);
        }

        Assert.Equal("v0.2.0", File.ReadAllText(Path.Combine(targetDir, "WindowsTools.App.exe")));
        Assert.Equal("""{"keep":true}""", File.ReadAllText(Path.Combine(settingsDir, "tools.json")));
        Assert.False(Directory.Exists(stagedDir));
    }

    private static byte[] CreateZipBytes(IEnumerable<(string Name, string Content)> entries)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = archive.CreateEntry(name);
                using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
                writer.Write(content);
            }
        }

        return ms.ToArray();
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }
}
