using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WindowsTools.Core.Updates;

/// <summary>
/// Default <see cref="IUpdateService"/> implementation using GitHub Releases and SHA-256 verification.
/// </summary>
public sealed class GitHubUpdateService : IUpdateService
{
    /// <summary>
    /// Default GitHub Releases latest endpoint for WindowsTools.
    /// </summary>
    public static readonly Uri DefaultLatestReleaseUri =
        new("https://api.github.com/repos/greenyarik0505-jpg/windows-tools/releases/latest");

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly Uri _latestReleaseUri;
    private readonly string _runtimeIdentifier;
    private readonly string _expectedExecutableName;

    /// <summary>
    /// Initializes a new instance of the <see cref="GitHubUpdateService"/> class.
    /// </summary>
    /// <param name="currentVersion">Optional explicit current version; defaults to entry assembly version.</param>
    /// <param name="latestReleaseUri">Optional GitHub latest-release API URI.</param>
    /// <param name="httpMessageHandler">Optional HTTP message handler for testing.</param>
    /// <param name="architecture">Optional target architecture; defaults to current process architecture.</param>
    /// <param name="expectedExecutableName">Executable filename expected inside extracted update archives.</param>
    public GitHubUpdateService(
        Version? currentVersion = null,
        Uri? latestReleaseUri = null,
        HttpMessageHandler? httpMessageHandler = null,
        Architecture? architecture = null,
        string expectedExecutableName = "WindowsTools.App.exe")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedExecutableName);

        CurrentVersion = NormalizeVersion(currentVersion ?? ResolveEntryAssemblyVersion());
        _latestReleaseUri = latestReleaseUri ?? DefaultLatestReleaseUri;
        _runtimeIdentifier = (architecture ?? RuntimeInformation.ProcessArchitecture) == Architecture.Arm64
            ? "win-arm64"
            : "win-x64";
        _expectedExecutableName = expectedExecutableName;

        _ownsHttpClient = httpMessageHandler is null;
        _httpClient = httpMessageHandler is not null
            ? new HttpClient(httpMessageHandler, disposeHandler: false)
            : new HttpClient();

        _httpClient.Timeout = TimeSpan.FromSeconds(30);
        _httpClient.DefaultRequestHeaders.UserAgent.Clear();
        _httpClient.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue("WindowsTools", CurrentVersion.ToString(3)));
        _httpClient.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }

    /// <inheritdoc />
    public Version CurrentVersion { get; }

    /// <inheritdoc />
    public async Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default)
    {
        using var response = await _httpClient
            .GetAsync(_latestReleaseUri, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        var root = document.RootElement;
        if (root.TryGetProperty("draft", out var draftProp) && draftProp.GetBoolean())
        {
            return new UpdateCheckResult(false, CurrentVersion, null);
        }

        if (root.TryGetProperty("prerelease", out var preProp) && preProp.GetBoolean())
        {
            return new UpdateCheckResult(false, CurrentVersion, null);
        }

        if (!root.TryGetProperty("tag_name", out var tagProp) || tagProp.GetString() is not { } tagName)
        {
            return new UpdateCheckResult(false, CurrentVersion, null);
        }

        if (!TryParseReleaseVersion(tagName, out var latestVersion))
        {
            return new UpdateCheckResult(false, CurrentVersion, null);
        }

        Uri? releaseNotesUri = null;
        if (root.TryGetProperty("html_url", out var htmlProp) &&
            htmlProp.GetString() is { } htmlUrl &&
            Uri.TryCreate(htmlUrl, UriKind.Absolute, out var parsedHtml))
        {
            releaseNotesUri = parsedHtml;
        }

        var expectedArchiveName = $"WindowsTools-{tagName}-{_runtimeIdentifier}.zip";
        var expectedShaName = $"{expectedArchiveName}.sha256";
        Uri? archiveUri = null;
        Uri? shaUri = null;

        if (root.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assetsProp.EnumerateArray())
            {
                if (!asset.TryGetProperty("name", out var nameProp) ||
                    !asset.TryGetProperty("browser_download_url", out var urlProp))
                {
                    continue;
                }

                var name = nameProp.GetString();
                var downloadUrl = urlProp.GetString();
                if (string.IsNullOrWhiteSpace(name) ||
                    string.IsNullOrWhiteSpace(downloadUrl) ||
                    !Uri.TryCreate(downloadUrl, UriKind.Absolute, out var assetUri) ||
                    assetUri.Scheme != Uri.UriSchemeHttps)
                {
                    continue;
                }

                if (string.Equals(name, expectedArchiveName, StringComparison.OrdinalIgnoreCase))
                {
                    archiveUri = assetUri;
                }
                else if (string.Equals(name, expectedShaName, StringComparison.OrdinalIgnoreCase))
                {
                    shaUri = assetUri;
                }
            }
        }

        if (archiveUri is null || shaUri is null)
        {
            return new UpdateCheckResult(false, CurrentVersion, null);
        }

        var release = new UpdateReleaseInfo(
            latestVersion,
            tagName,
            archiveUri,
            shaUri,
            expectedArchiveName,
            releaseNotesUri);

        return new UpdateCheckResult(latestVersion > CurrentVersion, CurrentVersion, release);
    }

    /// <inheritdoc />
    public async Task<string> DownloadAndVerifyAsync(
        UpdateReleaseInfo release,
        string stagingRoot,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(release);
        ArgumentException.ThrowIfNullOrWhiteSpace(stagingRoot);

        if (release.ArchiveUri.Scheme != Uri.UriSchemeHttps || release.Sha256Uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new InvalidDataException("Update download URLs must use HTTPS.");
        }

        Directory.CreateDirectory(stagingRoot);

        var shaContent = await DownloadStringAsync(release.Sha256Uri, ct).ConfigureAwait(false);
        var expectedHash = ParseSha256Checksum(shaContent);

        var tempZipPath = Path.Combine(stagingRoot, $"{release.TagName}-{Guid.NewGuid():N}.zip");
        var stagedDir = Path.Combine(stagingRoot, release.TagName);

        try
        {
            using (var response = await _httpClient
                       .GetAsync(release.ArchiveUri, HttpCompletionOption.ResponseHeadersRead, ct)
                       .ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                await using var sourceStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var fileStream = new FileStream(
                    tempZipPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 81920,
                    useAsync: true);
                await sourceStream.CopyToAsync(fileStream, ct).ConfigureAwait(false);
            }

            byte[] actualHash;
            await using (var verifyStream = File.OpenRead(tempZipPath))
            {
                actualHash = await SHA256.HashDataAsync(verifyStream, ct).ConfigureAwait(false);
            }

            if (!CryptographicOperations.FixedTimeEquals(expectedHash, actualHash))
            {
                throw new InvalidDataException("Downloaded update archive failed SHA-256 integrity verification.");
            }

            if (Directory.Exists(stagedDir))
            {
                Directory.Delete(stagedDir, recursive: true);
            }

            Directory.CreateDirectory(stagedDir);
            ExtractValidatedArchive(tempZipPath, stagedDir);

            var expectedExePath = Path.Combine(stagedDir, _expectedExecutableName);
            if (!File.Exists(expectedExePath))
            {
                throw new InvalidDataException(
                    $"Extracted update archive does not contain required executable '{_expectedExecutableName}'.");
            }

            return stagedDir;
        }
        catch
        {
            if (Directory.Exists(stagedDir))
            {
                try
                {
                    Directory.Delete(stagedDir, recursive: true);
                }
                catch (IOException)
                {
                }
            }

            throw;
        }
        finally
        {
            if (File.Exists(tempZipPath))
            {
                try
                {
                    File.Delete(tempZipPath);
                }
                catch (IOException)
                {
                }
            }
        }
    }

    /// <summary>
    /// Checks whether the current user can write into <paramref name="directoryPath"/> without elevation.
    /// </summary>
    public static bool CanWriteToDirectory(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
        {
            return false;
        }

        var probePath = Path.Combine(directoryPath, $".wt-write-probe-{Guid.NewGuid():N}");
        try
        {
            using (File.Create(probePath))
            {
            }

            File.Delete(probePath);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// Launches a non-elevated background PowerShell updater script that swaps staged files after exit and restarts the app.
    /// </summary>
    public static Process LaunchStagedUpdateInstaller(
        string stagedDirectory,
        string targetDirectory,
        int processId,
        string scriptDirectory,
        string executableName = "WindowsTools.App.exe",
        bool relaunchAfterInstall = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stagedDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(scriptDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(executableName);

        Directory.CreateDirectory(scriptDirectory);
        var scriptPath = Path.Combine(scriptDirectory, $"apply-update-{Guid.NewGuid():N}.ps1");
        var scriptContent = BuildUpdateScript(stagedDirectory, targetDirectory, processId, executableName, relaunchAfterInstall);
        File.WriteAllText(scriptPath, scriptContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetTempPath()
        };

        return Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start background update installer process.");
    }

    internal static string BuildUpdateScript(
        string stagedDirectory,
        string targetDirectory,
        int processId,
        string executableName,
        bool relaunchAfterInstall)
    {
        var stagedEscaped = EscapePowerShellSingleQuoted(Path.GetFullPath(stagedDirectory));
        var targetEscaped = EscapePowerShellSingleQuoted(Path.GetFullPath(targetDirectory));
        var exeEscaped = EscapePowerShellSingleQuoted(executableName);
        var relaunchLine = relaunchAfterInstall
            ? "$exePath = Join-Path $target $exeName; if (Test-Path $exePath) { Start-Process -FilePath $exePath -WorkingDirectory $target }"
            : string.Empty;

        return string.Join(Environment.NewLine, [
            "$ErrorActionPreference = 'Stop'",
            $"$pidToWait = {processId}",
            $"$staged = '{stagedEscaped}'",
            $"$target = '{targetEscaped}'",
            $"$exeName = '{exeEscaped}'",
            "for ($i = 0; $i -lt 120; $i++) {",
            "    if (-not (Get-Process -Id $pidToWait -ErrorAction SilentlyContinue)) { break }",
            "    Start-Sleep -Milliseconds 250",
            "}",
            "Start-Sleep -Milliseconds 300",
            "Copy-Item -Path (Join-Path $staged '*') -Destination $target -Recurse -Force",
            relaunchLine,
            "Remove-Item -Path $staged -Recurse -Force -ErrorAction SilentlyContinue",
            "Remove-Item -Path $PSCommandPath -Force -ErrorAction SilentlyContinue"
        ]);
    }

    internal static bool TryParseReleaseVersion(string tagName, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(tagName))
        {
            return false;
        }

        var trimmed = tagName.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..];
        }

        if (trimmed.Contains('-', StringComparison.Ordinal))
        {
            // Ignore pre-release suffixes; pre-releases are already filtered out above.
            return false;
        }

        if (!Version.TryParse(trimmed, out var parsed))
        {
            return false;
        }

        version = NormalizeVersion(parsed);
        return true;
    }

    internal static byte[] ParseSha256Checksum(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            throw new InvalidDataException("SHA-256 checksum file is empty.");
        }

        var tokens = content.Trim().Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0 || tokens[0].Length != 64)
        {
            throw new InvalidDataException("SHA-256 checksum format is invalid.");
        }

        try
        {
            return Convert.FromHexString(tokens[0]);
        }
        catch (FormatException ex)
        {
            throw new InvalidDataException("SHA-256 checksum contains invalid hex characters.", ex);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }
    }

    private async Task<string> DownloadStringAsync(Uri uri, CancellationToken ct)
    {
        using var response = await _httpClient
            .GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    private static void ExtractValidatedArchive(string archivePath, string destinationDirectory)
    {
        var fullDestination = Path.GetFullPath(destinationDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;

        using var archive = ZipFile.OpenRead(archivePath);
        foreach (var entry in archive.Entries)
        {
            var destinationPath = Path.GetFullPath(Path.Combine(destinationDirectory, entry.FullName));
            if (!destinationPath.StartsWith(fullDestination, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Update archive entry '{entry.FullName}' escapes target directory.");
            }

            if (string.IsNullOrEmpty(entry.Name))
            {
                Directory.CreateDirectory(destinationPath);
                continue;
            }

            var parentDir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            entry.ExtractToFile(destinationPath, overwrite: true);
        }
    }

    private static Version ResolveEntryAssemblyVersion()
    {
        return Assembly.GetEntryAssembly()?.GetName().Version
            ?? typeof(GitHubUpdateService).Assembly.GetName().Version
            ?? new Version(0, 1, 0);
    }

    private static Version NormalizeVersion(Version version)
    {
        var major = Math.Max(0, version.Major);
        var minor = Math.Max(0, version.Minor);
        var build = Math.Max(0, version.Build);
        return new Version(major, minor, build);
    }

    private static string EscapePowerShellSingleQuoted(string value) =>
        value.Replace("'", "''", StringComparison.Ordinal);
}
