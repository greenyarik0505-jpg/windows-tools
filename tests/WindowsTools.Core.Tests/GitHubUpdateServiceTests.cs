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
    /// Verifies version comparison (older, equal, prerelease, null flags) and missing checksum asset handling.
    /// </summary>
    [Fact]
    public async Task CheckForUpdateAsyncHandlesVersionsNullFlagsAndMissingSha256()
    {
        const string jsonWithNullsAndSize = """
        {
          "tag_name": "v0.2.0",
          "draft": null,
          "prerelease": null,
          "assets": [
            {
              "name": "WindowsTools-v0.2.0-win-x64.zip",
              "size": 1234,
              "browser_download_url": "https://github.com/greenyarik0505-jpg/windows-tools/releases/download/v0.2.0/WindowsTools-v0.2.0-win-x64.zip"
            },
            {
              "name": "WindowsTools-v0.2.0-win-x64.zip.sha256",
              "size": 100,
              "browser_download_url": "https://github.com/greenyarik0505-jpg/windows-tools/releases/download/v0.2.0/WindowsTools-v0.2.0-win-x64.zip.sha256"
            }
          ]
        }
        """;

        using var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(jsonWithNullsAndSize, Encoding.UTF8, "application/json")
        });

        using var olderApp = new GitHubUpdateService(new Version(0, 3, 0), httpMessageHandler: handler, architecture: Architecture.X64);
        var downgraded = await olderApp.CheckForUpdateAsync();
        Assert.False(downgraded.IsUpdateAvailable);

        using var equalApp = new GitHubUpdateService(new Version(0, 2, 0), httpMessageHandler: handler, architecture: Architecture.X64);
        var equal = await equalApp.CheckForUpdateAsync();
        Assert.False(equal.IsUpdateAvailable);

        using var newerAvailable = new GitHubUpdateService(new Version(0, 1, 0), httpMessageHandler: handler, architecture: Architecture.X64);
        var valid = await newerAvailable.CheckForUpdateAsync();
        Assert.True(valid.IsUpdateAvailable);
        Assert.Equal(1234, valid.LatestRelease?.ExpectedSizeBytes);

        const string prereleaseJson = """
        {
          "tag_name": "v0.3.0-beta.1",
          "draft": false,
          "prerelease": true,
          "assets": []
        }
        """;
        using var preHandler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(prereleaseJson, Encoding.UTF8, "application/json")
        });
        using var preService = new GitHubUpdateService(new Version(0, 1, 0), httpMessageHandler: preHandler, architecture: Architecture.X64);
        var preResult = await preService.CheckForUpdateAsync();
        Assert.False(preResult.IsUpdateAvailable);

        const string missingShaJson = """
        {
          "tag_name": "v0.2.0",
          "draft": false,
          "prerelease": false,
          "assets": [
            {
              "name": "WindowsTools-v0.2.0-win-x64.zip",
              "size": 100,
              "browser_download_url": "https://github.com/greenyarik0505-jpg/windows-tools/releases/download/v0.2.0/WindowsTools-v0.2.0-win-x64.zip"
            }
          ]
        }
        """;
        using var missingShaHandler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(missingShaJson, Encoding.UTF8, "application/json")
        });
        using var missingShaService = new GitHubUpdateService(new Version(0, 1, 0), httpMessageHandler: missingShaHandler, architecture: Architecture.X64);
        var missingShaResult = await missingShaService.CheckForUpdateAsync();
        Assert.False(missingShaResult.IsUpdateAvailable);
    }

    /// <summary>
    /// Verifies rejection of HTTP URLs, untrusted download/redirect hosts, and mismatched archive sizes.
    /// </summary>
    [Fact]
    public async Task DownloadAndVerifyAsyncRejectsHttpUntrustedHostsAndSizeMismatch()
    {
        using var dummyHandler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var service = new GitHubUpdateService(new Version(0, 1, 0), httpMessageHandler: dummyHandler);

        var httpRelease = new UpdateReleaseInfo(
            new Version(0, 2, 0),
            "v0.2.0",
            new Uri("http://github.com/example/app.zip"),
            new Uri("https://github.com/example/app.zip.sha256"),
            "WindowsTools-v0.2.0-win-x64.zip");
        await Assert.ThrowsAsync<InvalidDataException>(
            () => service.DownloadAndVerifyAsync(httpRelease, Path.Combine(_tempDir, "staging-http")));

        var untrustedHostRelease = new UpdateReleaseInfo(
            new Version(0, 2, 0),
            "v0.2.0",
            new Uri("https://evil.example.com/app.zip"),
            new Uri("https://github.com/example/app.zip.sha256"),
            "WindowsTools-v0.2.0-win-x64.zip");
        await Assert.ThrowsAsync<InvalidDataException>(
            () => service.DownloadAndVerifyAsync(untrustedHostRelease, Path.Combine(_tempDir, "staging-host")));

        var zipBytes = CreateZipBytes([("WindowsTools.App.exe", "binary")]);
        var hashHex = Convert.ToHexString(SHA256.HashData(zipBytes)).ToLowerInvariant();

        using var redirectHandler = new StubHttpMessageHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith(".sha256", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(hashHex) };
            }

            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            redirect.Headers.Location = new Uri("https://evil.example.net/payload.zip");
            return redirect;
        });
        using var redirectService = new GitHubUpdateService(new Version(0, 1, 0), httpMessageHandler: redirectHandler);
        var validRelease = new UpdateReleaseInfo(
            new Version(0, 2, 0),
            "v0.2.0",
            new Uri("https://github.com/example/app.zip"),
            new Uri("https://github.com/example/app.zip.sha256"),
            "WindowsTools-v0.2.0-win-x64.zip");
        await Assert.ThrowsAsync<InvalidDataException>(
            () => redirectService.DownloadAndVerifyAsync(validRelease, Path.Combine(_tempDir, "staging-redirect")));

        using var okHandler = new StubHttpMessageHandler(req =>
            req.RequestUri!.AbsolutePath.EndsWith(".sha256", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(hashHex) }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zipBytes) });
        using var sizeService = new GitHubUpdateService(new Version(0, 1, 0), httpMessageHandler: okHandler);
        var mismatchSizeRelease = validRelease with { ExpectedSizeBytes = zipBytes.Length + 50 };
        await Assert.ThrowsAsync<InvalidDataException>(
            () => sizeService.DownloadAndVerifyAsync(mismatchSizeRelease, Path.Combine(_tempDir, "staging-size")));
    }

    /// <summary>
    /// Verifies that the atomic swap script upgrades files cleanly and cleans up staging directories.
    /// </summary>
    [Fact]
    public async Task LaunchStagedUpdateInstallerSwapsFilesAtomically()
    {
        var stagedDir = Path.Combine(_tempDir, "staged-v2");
        var targetDir = Path.Combine(_tempDir, "install-dir");
        var scriptsDir = Path.Combine(_tempDir, "scripts");
        var logDir = Path.Combine(_tempDir, "logs");

        Directory.CreateDirectory(stagedDir);
        Directory.CreateDirectory(targetDir);
        File.WriteAllText(Path.Combine(targetDir, "WindowsTools.App.exe"), "v0.1.0");
        File.WriteAllText(Path.Combine(stagedDir, "WindowsTools.App.exe"), "v0.2.0");

        using var dummyProcess = Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = "/c exit 0",
            CreateNoWindow = true,
            UseShellExecute = false
        })!;
        await dummyProcess.WaitForExitAsync();

        using var installer = GitHubUpdateService.LaunchStagedUpdateInstaller(
            stagedDir,
            targetDir,
            dummyProcess.Id,
            scriptsDir,
            relaunchAfterInstall: false,
            logDirectory: logDir);

        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await installer.WaitForExitAsync(timeoutCts.Token);

        Assert.Equal(0, installer.ExitCode);
        Assert.Equal("v0.2.0", File.ReadAllText(Path.Combine(targetDir, "WindowsTools.App.exe")));
        Assert.False(Directory.Exists(stagedDir));
        Assert.False(Directory.Exists($"{targetDir}.new"));
        Assert.False(Directory.Exists($"{targetDir}.old"));
        Assert.True(File.Exists(Path.Combine(logDir, "updater.log")));
    }

    /// <summary>
    /// Verifies that a locked installation preserves the existing binaries cleanly and writes a diagnostic log entry.
    /// </summary>
    [Fact]
    public async Task LaunchStagedUpdateInstallerPreservesOriginalFilesWhenSwapFails()
    {
        var stagedDir = Path.Combine(_tempDir, "staged-fail");
        var targetDir = Path.Combine(_tempDir, "install-locked");
        var scriptsDir = Path.Combine(_tempDir, "scripts-fail");
        var logDir = Path.Combine(_tempDir, "logs-fail");

        Directory.CreateDirectory(stagedDir);
        Directory.CreateDirectory(targetDir);
        var lockedPath = Path.Combine(targetDir, "WindowsTools.App.exe");
        File.WriteAllText(lockedPath, "v0.1.0");
        File.WriteAllText(Path.Combine(stagedDir, "WindowsTools.App.exe"), "v0.2.0");

        // Hold an open handle inside targetDir so moving targetDir fails cleanly without partial writes.
        await using var lockStream = new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None);

        using var dummyProcess = Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = "/c exit 0",
            CreateNoWindow = true,
            UseShellExecute = false
        })!;
        await dummyProcess.WaitForExitAsync();

        using var installer = GitHubUpdateService.LaunchStagedUpdateInstaller(
            stagedDir,
            targetDir,
            dummyProcess.Id,
            scriptsDir,
            relaunchAfterInstall: false,
            logDirectory: logDir);

        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await installer.WaitForExitAsync(timeoutCts.Token);

        Assert.NotEqual(0, installer.ExitCode);
        Assert.True(Directory.Exists(targetDir));
        Assert.False(Directory.Exists($"{targetDir}.new"));
        Assert.True(File.Exists(Path.Combine(logDir, "updater.log")));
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
