using Microsoft.VisualBasic.FileIO;

namespace WindowsTools.Modules.Cleaner.Cleanup;

/// <summary>
/// Declarative rule describing an allowed cleanup location.
/// </summary>
public sealed record CleanupRule(
    string Id,
    string TitleKey,
    string RootPath,
    string SearchPattern = "*",
    TimeSpan? MinAge = null);

/// <summary>
/// Represents a file discovered by <see cref="CleanupScanner"/> awaiting user review.
/// </summary>
public sealed record CleanupCandidate(
    string RuleId,
    string FilePath,
    long SizeBytes,
    DateTimeOffset LastWriteUtc);

/// <summary>
/// Outcome of deleting reviewed cleanup candidates.
/// </summary>
/// <param name="DeletedCount">Number of files removed successfully.</param>
/// <param name="FailedPaths">Files that could not be removed.</param>
public sealed record CleanupDeleteResult(int DeletedCount, IReadOnlyList<string> FailedPaths);

/// <summary>
/// Scans declarative cleanup locations and enforces strict rule-root boundaries before deletion.
/// </summary>
public sealed class CleanupScanner
{
    /// <summary>
    /// Returns the default declarative cleanup rules for the current user profile.
    /// </summary>
    public static IReadOnlyList<CleanupRule> GetDefaultRules()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        return
        [
            new CleanupRule("user-temp", "Cleanup_Title", Path.GetTempPath()),
            new CleanupRule(
                "edge-cache",
                "Cleanup_Title",
                Path.Combine(localAppData, "Microsoft", "Edge", "User Data", "Default", "Cache")),
            new CleanupRule(
                "chrome-cache",
                "Cleanup_Title",
                Path.Combine(localAppData, "Google", "Chrome", "User Data", "Default", "Cache")),
            new CleanupRule(
                "old-downloads",
                "Cleanup_Title",
                Path.Combine(userProfile, "Downloads"),
                "*",
                TimeSpan.FromDays(30))
        ];
    }

    /// <summary>
    /// Verifies that <paramref name="candidatePath"/> resides inside one of the declared <paramref name="rules"/>.
    /// </summary>
    public static bool IsPathAllowed(string candidatePath, IReadOnlyList<CleanupRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        if (string.IsNullOrWhiteSpace(candidatePath))
        {
            return false;
        }

        var fullCandidate = Path.GetFullPath(candidatePath);
        foreach (var rule in rules)
        {
            if (string.IsNullOrWhiteSpace(rule.RootPath))
            {
                continue;
            }

            var fullRoot = Path.GetFullPath(rule.RootPath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            if (fullCandidate.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Scans all specified rules asynchronously without modifying any files.
    /// </summary>
    public static Task<IReadOnlyList<CleanupCandidate>> ScanAsync(
        IReadOnlyList<CleanupRule> rules,
        TimeProvider? timeProvider = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rules);
        var clock = timeProvider ?? TimeProvider.System;

        return Task.Run<IReadOnlyList<CleanupCandidate>>(() =>
        {
            var results = new List<CleanupCandidate>();
            var now = clock.GetUtcNow();

            // Reparse points (junctions/symlinks) must not be followed: they could lead
            // outside the rule root while every enumerated path still looks allowed.
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
            };

            foreach (var rule in rules)
            {
                ct.ThrowIfCancellationRequested();
                if (!Directory.Exists(rule.RootPath))
                {
                    continue;
                }

                foreach (var file in Directory.EnumerateFiles(rule.RootPath, rule.SearchPattern, options))
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var info = new FileInfo(file);
                        var lastWrite = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);
                        if (rule.MinAge is { } minAge && (now - lastWrite) < minAge)
                        {
                            continue;
                        }

                        results.Add(new CleanupCandidate(rule.Id, info.FullName, info.Length, lastWrite));
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                }
            }

            return results;
        }, ct);
    }

    /// <summary>
    /// Deletes reviewed candidates only when <paramref name="confirmed"/> is <c>true</c> and each path is within <paramref name="rules"/>.
    /// Files go to the Recycle Bin by default; pass <paramref name="deleteFile"/> to override (used by tests).
    /// </summary>
    /// <param name="candidates">Files the user reviewed and selected.</param>
    /// <param name="rules">Declared cleanup rules that bound every deletion.</param>
    /// <param name="confirmed">Whether the user explicitly confirmed the deletion.</param>
    /// <param name="deleteFile">Optional custom deleter; defaults to the Recycle Bin.</param>
    public static CleanupDeleteResult DeleteReviewed(
        IEnumerable<CleanupCandidate> candidates,
        IReadOnlyList<CleanupRule> rules,
        bool confirmed,
        Action<string>? deleteFile = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(rules);

        if (!confirmed)
        {
            return new CleanupDeleteResult(0, []);
        }

        var remove = deleteFile ?? SendToRecycleBin;
        var deletedCount = 0;
        var failed = new List<string>();
        foreach (var candidate in candidates)
        {
            if (!IsPathAllowed(candidate.FilePath, rules))
            {
                throw new UnauthorizedAccessException($"Path '{candidate.FilePath}' is outside declared cleanup rules.");
            }

            if (!File.Exists(candidate.FilePath))
            {
                continue;
            }

            try
            {
                remove(candidate.FilePath);
                deletedCount++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                failed.Add(candidate.FilePath);
            }
        }

        return new CleanupDeleteResult(deletedCount, failed);
    }

    private static void SendToRecycleBin(string path)
    {
        // The shell shows a modal "file in use" dialog for locked files, which would block the
        // settings window. Detect the common case first and report it as a normal failure.
        if (IsLocked(path))
        {
            throw new IOException($"The file '{path}' is in use.");
        }

        FileSystem.DeleteFile(
            path,
            UIOption.OnlyErrorDialogs,
            RecycleOption.SendToRecycleBin,
            UICancelOption.DoNothing);
    }

    private static bool IsLocked(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            // Let the shell delete report permission problems; this is not a sharing violation.
            return false;
        }
    }
}
