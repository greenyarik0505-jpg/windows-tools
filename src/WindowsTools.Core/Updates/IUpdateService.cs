namespace WindowsTools.Core.Updates;

/// <summary>
/// Checks GitHub Releases for application updates, verifies SHA-256 integrity, and stages installations.
/// </summary>
public interface IUpdateService : IDisposable
{
    /// <summary>
    /// Gets the normalized version of the currently running application.
    /// </summary>
    Version CurrentVersion { get; }

    /// <summary>
    /// Checks for a newer release matching the specified processor architecture.
    /// </summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Check result indicating whether a newer release is available.</returns>
    Task<UpdateCheckResult> CheckForUpdateAsync(CancellationToken ct = default);

    /// <summary>
    /// Downloads the release archive and companion checksum, verifies SHA-256, and extracts to a staging folder.
    /// </summary>
    /// <param name="release">Release metadata returned by <see cref="CheckForUpdateAsync"/>.</param>
    /// <param name="stagingRoot">Root directory where staged update files will be placed.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Directory containing the verified extracted application payload.</returns>
    Task<string> DownloadAndVerifyAsync(
        UpdateReleaseInfo release,
        string stagingRoot,
        CancellationToken ct = default);
}
