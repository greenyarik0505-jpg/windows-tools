namespace WindowsTools.Core.Updates;

/// <summary>
/// Metadata for a downloadable GitHub release archive matching the current architecture.
/// </summary>
/// <param name="Version">Parsed semantic version of the release.</param>
/// <param name="TagName">Git tag name (for example <c>v0.2.0</c>).</param>
/// <param name="ArchiveUri">Download URI for the release <c>.zip</c> archive.</param>
/// <param name="Sha256Uri">Download URI for the companion <c>.sha256</c> checksum file.</param>
/// <param name="AssetName">Expected filename of the release archive.</param>
/// <param name="ReleaseNotesUri">Optional browser URL of the GitHub release page.</param>
/// <param name="ExpectedSizeBytes">Optional expected archive size in bytes reported by GitHub Releases.</param>
public sealed record UpdateReleaseInfo(
    Version Version,
    string TagName,
    Uri ArchiveUri,
    Uri Sha256Uri,
    string AssetName,
    Uri? ReleaseNotesUri = null,
    long? ExpectedSizeBytes = null);

/// <summary>
/// Result of checking GitHub Releases for a newer WindowsTools version.
/// </summary>
/// <param name="IsUpdateAvailable">Whether a newer version with valid assets is available.</param>
/// <param name="CurrentVersion">Version of the currently running application.</param>
/// <param name="LatestRelease">Latest matching release metadata, when available.</param>
public sealed record UpdateCheckResult(
    bool IsUpdateAvailable,
    Version CurrentVersion,
    UpdateReleaseInfo? LatestRelease);
