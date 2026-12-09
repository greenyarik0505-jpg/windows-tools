using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace WindowsTools.Core.Settings;

/// <summary>
/// JSON-backed <see cref="ISettingsStore"/> that persists one file per section, replaces files atomically,
/// upgrades older files through <see cref="ISettingsMigration"/> steps and never silently discards an unreadable file.
/// </summary>
public sealed partial class FileSettingsStore : ISettingsStore, IDisposable
{
    private const string _versionProperty = "SchemaVersion";

    private static readonly JsonSerializerOptions _serializerOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _directoryPath;
    private readonly ILogger<FileSettingsStore> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _sectionLocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SortedDictionary<int, ISettingsMigration>> _migrations = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Initializes a new instance of the <see cref="FileSettingsStore"/> class.
    /// </summary>
    /// <param name="directoryPath">Directory where section JSON files are stored.</param>
    /// <param name="logger">Logger used to report read, parse and migration problems.</param>
    /// <param name="migrations">Upgrade steps for versioned sections.</param>
    /// <param name="timeProvider">Clock used to name backups of unreadable files.</param>
    public FileSettingsStore(
        string directoryPath,
        ILogger<FileSettingsStore> logger,
        IEnumerable<ISettingsMigration>? migrations = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        ArgumentNullException.ThrowIfNull(logger);

        _directoryPath = directoryPath;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;

        foreach (var migration in migrations ?? [])
        {
            ArgumentNullException.ThrowIfNull(migration);
            ArgumentException.ThrowIfNullOrWhiteSpace(migration.SectionId);
            ArgumentOutOfRangeException.ThrowIfLessThan(migration.FromVersion, 1);

            if (!_migrations.TryGetValue(migration.SectionId, out var steps))
            {
                steps = [];
                _migrations[migration.SectionId] = steps;
            }

            if (!steps.TryAdd(migration.FromVersion, migration))
            {
                throw new ArgumentException(
                    $"Duplicate settings migration for section '{migration.SectionId}' from version {migration.FromVersion}.",
                    nameof(migrations));
            }
        }
    }

    /// <inheritdoc />
    public event EventHandler<SettingsChangedEventArgs>? SettingsChanged;

    /// <inheritdoc />
    public async Task<T> LoadAsync<T>(string sectionId, T defaultValue, CancellationToken ct = default)
        where T : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionId);
        ArgumentNullException.ThrowIfNull(defaultValue);

        var filePath = GetSectionPath(sectionId);
        var targetVersion = defaultValue is IVersionedSettings versioned ? Math.Max(1, versioned.SchemaVersion) : 1;
        var gate = _sectionLocks.GetOrAdd(sectionId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!File.Exists(filePath))
            {
                return defaultValue;
            }

            var text = await File.ReadAllTextAsync(filePath, ct).ConfigureAwait(false);
            if (JsonNode.Parse(text) is not JsonObject section)
            {
                throw new JsonException("Settings file does not contain a JSON object.");
            }

            var storedVersion = ReadVersion(section);
            if (storedVersion > targetVersion)
            {
                // Written by a newer release (for example after a downgrade): read what we understand, keep the file.
                LogNewerSchema(_logger, sectionId, storedVersion, targetVersion);
                return section.Deserialize<T>(_serializerOptions) ?? defaultValue;
            }

            if (storedVersion < targetVersion)
            {
                if (!TryMigrate(sectionId, section, storedVersion, targetVersion))
                {
                    LogMigrationMissing(_logger, sectionId, storedVersion, targetVersion);
                    BackUpUnreadable(filePath, sectionId);
                    return defaultValue;
                }

                await WriteAtomicallyAsync(filePath, section.ToJsonString(_serializerOptions), ct).ConfigureAwait(false);
                LogMigrated(_logger, sectionId, storedVersion, targetVersion);
            }

            return section.Deserialize<T>(_serializerOptions) ?? defaultValue;
        }
        catch (JsonException ex)
        {
            LogLoadFailed(_logger, sectionId, ex);
            BackUpUnreadable(filePath, sectionId);
            return defaultValue;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogLoadFailed(_logger, sectionId, ex);
            return defaultValue;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task SaveAsync<T>(string sectionId, T value, CancellationToken ct = default)
        where T : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sectionId);
        ArgumentNullException.ThrowIfNull(value);

        var filePath = GetSectionPath(sectionId);
        var gate = _sectionLocks.GetOrAdd(sectionId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await WriteAtomicallyAsync(filePath, JsonSerializer.Serialize(value, _serializerOptions), ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }

        SettingsChanged?.Invoke(this, new SettingsChangedEventArgs(sectionId));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var entry in _sectionLocks.Values)
        {
            entry.Dispose();
        }

        _sectionLocks.Clear();
    }

    private static int ReadVersion(JsonObject section) =>
        section[_versionProperty] is JsonValue value && value.TryGetValue<int>(out var version) && version >= 1
            ? version
            : 1;

    private bool TryMigrate(string sectionId, JsonObject section, int fromVersion, int toVersion)
    {
        if (!_migrations.TryGetValue(sectionId, out var steps))
        {
            return false;
        }

        for (var version = fromVersion; version < toVersion; version++)
        {
            if (!steps.TryGetValue(version, out var step))
            {
                return false;
            }

            step.Migrate(section);
            section[_versionProperty] = version + 1;
        }

        return true;
    }

    private async Task WriteAtomicallyAsync(string filePath, string json, CancellationToken ct)
    {
        Directory.CreateDirectory(_directoryPath);
        var tempPath = $"{filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllTextAsync(tempPath, json, ct).ConfigureAwait(false);
            File.Move(tempPath, filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    // Keeps an unreadable file next to the section so the next save does not destroy the user's data.
    private void BackUpUnreadable(string filePath, string sectionId)
    {
        try
        {
            var stamp = _timeProvider.GetLocalNow().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            var backupPath = Path.Combine(_directoryPath, $"{sectionId}.unreadable-{stamp}.json");
            File.Copy(filePath, backupPath, overwrite: true);
            LogBackedUp(_logger, sectionId, Path.GetFileName(backupPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogBackupFailed(_logger, sectionId, ex);
        }
    }

    private string GetSectionPath(string sectionId)
    {
        foreach (var ch in Path.GetInvalidFileNameChars())
        {
            if (sectionId.Contains(ch))
            {
                throw new ArgumentException($"Settings section id '{sectionId}' contains invalid file name character '{ch}'.", nameof(sectionId));
            }
        }

        return Path.Combine(_directoryPath, $"{sectionId}.json");
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to load settings section {SectionId}; falling back to defaults.")]
    private static partial void LogLoadFailed(ILogger logger, string sectionId, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Migrated settings section {SectionId} from schema {From} to {To}.")]
    private static partial void LogMigrated(ILogger logger, string sectionId, int from, int to);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No migration path for settings section {SectionId} from schema {From} to {To}; using defaults.")]
    private static partial void LogMigrationMissing(ILogger logger, string sectionId, int from, int to);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Settings section {SectionId} has newer schema {Stored} than supported {Supported}; loading known fields only.")]
    private static partial void LogNewerSchema(ILogger logger, string sectionId, int stored, int supported);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Kept unreadable settings section {SectionId} as {BackupFile}.")]
    private static partial void LogBackedUp(ILogger logger, string sectionId, string backupFile);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not back up unreadable settings section {SectionId}.")]
    private static partial void LogBackupFailed(ILogger logger, string sectionId, Exception exception);
}
