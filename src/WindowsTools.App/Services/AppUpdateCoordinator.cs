using System.ComponentModel;
using Microsoft.Extensions.Logging;
using WindowsTools.Core.Settings;
using WindowsTools.Core.Updates;

namespace WindowsTools.App.Services;

/// <summary>
/// Represents the current state of the application auto-updater UI.
/// </summary>
public enum UpdateStatusKind
{
    /// <summary>No check has completed in this session.</summary>
    Idle = 0,

    /// <summary>Currently querying GitHub Releases.</summary>
    Checking = 1,

    /// <summary>Installed version is already the latest release.</summary>
    UpToDate = 2,

    /// <summary>A newer release is available for download.</summary>
    UpdateAvailable = 3,

    /// <summary>Downloading, verifying SHA-256, and staging the update.</summary>
    Installing = 4,

    /// <summary>Current installation directory is not writable without elevation.</summary>
    ReadOnlyDirectory = 5,

    /// <summary>Last update check or installation failed.</summary>
    Error = 6
}

/// <summary>
/// Coordinates persisted update preferences, background release checks, and verified update installation.
/// </summary>
public sealed partial class AppUpdateCoordinator : IDisposable
{
    internal const string SettingsSectionId = "updates";

    private readonly IUpdateService _updateService;
    private readonly ISettingsStore _settingsStore;
    private readonly ILogger<AppUpdateCoordinator> _logger;
    private readonly string _stagingDirectory;
    private readonly string _scriptsDirectory;
    private readonly string _installDirectory;
    private readonly Func<Task> _shutdownAppAsync;

    private UpdateSettings _settings = new();
    private CancellationTokenSource? _activeOperationCts;

    /// <summary>
    /// Initializes a new instance of the <see cref="AppUpdateCoordinator"/> class.
    /// </summary>
    public AppUpdateCoordinator(
        IUpdateService updateService,
        ISettingsStore settingsStore,
        ILogger<AppUpdateCoordinator> logger,
        Func<Task> shutdownAppAsync)
    {
        ArgumentNullException.ThrowIfNull(updateService);
        ArgumentNullException.ThrowIfNull(settingsStore);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(shutdownAppAsync);

        _updateService = updateService;
        _settingsStore = settingsStore;
        _logger = logger;
        _shutdownAppAsync = shutdownAppAsync;

        var updatesRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "WindowsTools",
            "updates");
        _stagingDirectory = Path.Combine(updatesRoot, "staging");
        _scriptsDirectory = Path.Combine(updatesRoot, "scripts");
        _installDirectory = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    /// <summary>
    /// Occurs whenever updater state, status text, or available release changes.
    /// </summary>
    public event EventHandler? StateChanged;

    /// <summary>
    /// Gets the normalized version of the running application.
    /// </summary>
    public Version CurrentVersion => _updateService.CurrentVersion;

    /// <summary>
    /// Gets whether automatic update checking on startup is enabled.
    /// </summary>
    public bool AutoCheckEnabled => _settings.AutoCheckEnabled;

    /// <summary>
    /// Gets whether a check or installation is currently running.
    /// </summary>
    public bool IsBusy => StatusKind is UpdateStatusKind.Checking or UpdateStatusKind.Installing;

    /// <summary>
    /// Gets the current updater workflow state.
    /// </summary>
    public UpdateStatusKind StatusKind { get; private set; } = UpdateStatusKind.Idle;

    /// <summary>
    /// Gets the latest discovered update release, when one is newer than <see cref="CurrentVersion"/>.
    /// </summary>
    public UpdateReleaseInfo? AvailableRelease { get; private set; }

    /// <summary>
    /// Loads update preferences and triggers one background check when <see cref="AutoCheckEnabled"/> is enabled.
    /// </summary>
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        _settings = await _settingsStore
            .LoadAsync(SettingsSectionId, new UpdateSettings(), ct)
            .ConfigureAwait(false);

        if (_settings.AutoCheckEnabled)
        {
            _ = CheckForUpdatesAsync();
        }
    }

    /// <summary>
    /// Persists whether automatic update checks run on startup and cancels any in-flight check when disabled.
    /// </summary>
    public async Task SetAutoCheckEnabledAsync(bool enabled, CancellationToken ct = default)
    {
        _settings.AutoCheckEnabled = enabled;
        await _settingsStore.SaveAsync(SettingsSectionId, _settings, ct).ConfigureAwait(false);

        if (!enabled)
        {
            CancelActiveOperation();
            if (StatusKind == UpdateStatusKind.Checking)
            {
                StatusKind = UpdateStatusKind.Idle;
            }
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Queries GitHub Releases for a newer version.
    /// </summary>
    public async Task CheckForUpdatesAsync()
    {
        if (IsBusy)
        {
            return;
        }

        var cts = ReplaceActiveOperationCts();
        StatusKind = UpdateStatusKind.Checking;
        StateChanged?.Invoke(this, EventArgs.Empty);

        try
        {
            var result = await _updateService.CheckForUpdateAsync(cts.Token).ConfigureAwait(false);
            if (result.IsUpdateAvailable && result.LatestRelease is not null)
            {
                AvailableRelease = result.LatestRelease;
                StatusKind = UpdateStatusKind.UpdateAvailable;
            }
            else
            {
                AvailableRelease = null;
                StatusKind = UpdateStatusKind.UpToDate;
            }
        }
        catch (OperationCanceledException)
        {
            StatusKind = AvailableRelease is not null ? UpdateStatusKind.UpdateAvailable : UpdateStatusKind.Idle;
        }
        catch (HttpRequestException ex)
        {
            LogUpdateCheckFailed(_logger, ex);
            StatusKind = UpdateStatusKind.Error;
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException or TaskCanceledException)
        {
            LogUpdateCheckFailed(_logger, ex);
            StatusKind = UpdateStatusKind.Error;
        }
        finally
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Downloads, verifies SHA-256 integrity, stages the release, and launches the background swap before shutting down.
    /// </summary>
    public async Task InstallAvailableUpdateAsync()
    {
        if (IsBusy || AvailableRelease is not { } release)
        {
            return;
        }

        if (!GitHubUpdateService.CanWriteToDirectory(_installDirectory))
        {
            StatusKind = UpdateStatusKind.ReadOnlyDirectory;
            StateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        var cts = ReplaceActiveOperationCts();
        StatusKind = UpdateStatusKind.Installing;
        StateChanged?.Invoke(this, EventArgs.Empty);

        try
        {
            var stagedDirectory = await _updateService
                .DownloadAndVerifyAsync(release, _stagingDirectory, cts.Token)
                .ConfigureAwait(false);

            using var installerProcess = GitHubUpdateService.LaunchStagedUpdateInstaller(
                stagedDirectory,
                _installDirectory,
                Environment.ProcessId,
                _scriptsDirectory);

            await _shutdownAppAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            StatusKind = AvailableRelease is not null ? UpdateStatusKind.UpdateAvailable : UpdateStatusKind.Idle;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException or TaskCanceledException or Win32Exception or InvalidOperationException)
        {
            LogUpdateInstallFailed(_logger, ex);
            StatusKind = UpdateStatusKind.Error;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        CancelActiveOperation();
        _activeOperationCts?.Dispose();
        _activeOperationCts = null;
    }

    private CancellationTokenSource ReplaceActiveOperationCts()
    {
        _activeOperationCts?.Cancel();
        _activeOperationCts?.Dispose();
        _activeOperationCts = new CancellationTokenSource();
        return _activeOperationCts;
    }

    private void CancelActiveOperation()
    {
        _activeOperationCts?.Cancel();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Update check failed.")]
    private static partial void LogUpdateCheckFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Error, Message = "Update download or installation failed.")]
    private static partial void LogUpdateInstallFailed(ILogger logger, Exception ex);
}
