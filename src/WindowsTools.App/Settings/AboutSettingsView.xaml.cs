using System.Diagnostics;
using System.Reflection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowsTools.App.Services;
using WindowsTools.Core.Installing;

namespace WindowsTools.App.Settings;

/// <summary>
/// "About" settings page: version, updates, links and quick access to logs and settings files.
/// </summary>
public sealed partial class AboutSettingsView : UserControl
{
    private static readonly string _appDataRoot =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WindowsTools");

    // The product name is a brand and is not translated.
    private const string _productName = "WindowsTools";

    private ILogger? _logger;
    private AppUpdateCoordinator? _updateCoordinator;
    private AppInstallerService? _installerService;
    private Func<Task>? _shutdownAppAsync;
    private bool _isSyncing;

    /// <summary>
    /// Initializes a new instance of the <see cref="AboutSettingsView"/> class.
    /// </summary>
    public AboutSettingsView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Connects the page to its logger and update coordinator. Called once by the settings window.
    /// </summary>
    /// <param name="logger">Logger for failures when opening folders or updating.</param>
    /// <param name="updateCoordinator">Coordinator handling app update checks and installation.</param>
    /// <param name="installerService">Optional per-user installer and uninstaller service.</param>
    /// <param name="shutdownAppAsync">Optional callback shutting down the application after uninstall.</param>
    public void Initialize(
        ILogger logger,
        AppUpdateCoordinator updateCoordinator,
        AppInstallerService? installerService = null,
        Func<Task>? shutdownAppAsync = null)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(updateCoordinator);
        _logger = logger;
        _installerService = installerService;
        _shutdownAppAsync = shutdownAppAsync;
        if (_updateCoordinator is not null)
        {
            _updateCoordinator.StateChanged -= OnUpdateStateChanged;
        }

        _updateCoordinator = updateCoordinator;
        _updateCoordinator.StateChanged += OnUpdateStateChanged;

        _isSyncing = true;
        try
        {
            AutoCheckUpdatesToggle.IsOn = _updateCoordinator.AutoCheckEnabled;
        }
        finally
        {
            _isSyncing = false;
        }

        ApplyLocalizedStrings();
    }

    /// <summary>
    /// Unsubscribes from update notifications when the host window closes.
    /// </summary>
    public void Detach()
    {
        if (_updateCoordinator is not null)
        {
            _updateCoordinator.StateChanged -= OnUpdateStateChanged;
        }
    }

    /// <summary>
    /// Updates every visible text for the current language.
    /// </summary>
    public void ApplyLocalizedStrings()
    {
        HeaderText.Text = AppStrings.Get("Settings_About_Title", "About");
        ProductNameText.Text = _productName;
        VersionText.Text = AppStrings.Get("Settings_About_Version", "Version {0}").Replace("{0}", GetVersion(), StringComparison.Ordinal);
        DescriptionText.Text = AppStrings.Get("Settings_About_Description", "A free, open-source toolbox for Windows 11 that lives in the tray.");
        LicenseText.Text = AppStrings.Get("Settings_About_License", "MIT license. No telemetry: nothing is sent anywhere unless you ask.");
        RepositoryLink.Content = AppStrings.Get("Settings_About_Repository", "Source code on GitHub");
        IssuesLink.Content = AppStrings.Get("Settings_About_ReportIssue", "Report a problem");
        UpdatesSectionHeader.Text = AppStrings.Get("Settings_Updates_Title", "Updates");
        CurrentVersionText.Text = AppStrings
            .Get("Settings_Updates_CurrentVersion", "Current version: {0}")
            .Replace("{0}", _updateCoordinator?.CurrentVersion.ToString(3) ?? GetVersion(), StringComparison.Ordinal);
        AutoCheckUpdatesLabel.Text = AppStrings.Get("Settings_Updates_AutoCheck", "Check for updates automatically");
        AutoCheckUpdatesToggle.OnContent = AppStrings.Get("Settings_Toggle_On", "On");
        AutoCheckUpdatesToggle.OffContent = AppStrings.Get("Settings_Toggle_Off", "Off");
        CheckUpdatesButton.Content = AppStrings.Get("Settings_Updates_CheckNow", "Check for updates");
        InstallUpdateButton.Content = AppStrings.Get("Settings_Updates_InstallNow", "Install update and restart");
        TroubleshootingHeader.Text = AppStrings.Get("Settings_About_Troubleshooting", "Troubleshooting");
        OpenLogsButton.Content = AppStrings.Get("Settings_About_OpenLogs", "Open logs folder");
        OpenSettingsFolderButton.Content = AppStrings.Get("Settings_About_OpenSettings", "Open settings folder");
        InstallAppButton.Content = AppStrings.Get("Install_Action_Install", "Install to user profile");
        UninstallAppButton.Content = AppStrings.Get("Install_Action_Uninstall", "Uninstall...");
        SyncInstallState();
        SyncUpdateState();
    }

    private void SyncInstallState()
    {
        var installed = _installerService?.IsInstalled() == true;
        InstallAppButton.Visibility = _installerService is null || installed ? Visibility.Collapsed : Visibility.Visible;
        UninstallAppButton.Visibility = _installerService is not null && installed ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OnInstallAppClicked(object sender, RoutedEventArgs e)
    {
        if (_installerService is null)
        {
            return;
        }

        await _installerService.InstallAsync(
            AppContext.BaseDirectory,
            "WindowsTools.App.exe",
            GetVersion(),
            createDesktopShortcut: true);
        InstallStatusText.Text = AppStrings.Get("Install_Status_Installed", "Installed to your user profile and registered in Apps & Features.");
        SyncInstallState();
    }

    private async void OnUninstallAppClicked(object sender, RoutedEventArgs e)
    {
        if (_installerService is null || XamlRoot is null)
        {
            return;
        }

        var removed = await InstallerDialogHelper.RunUninstallFlowAsync(
            XamlRoot,
            _installerService,
            _shutdownAppAsync);
        if (removed)
        {
            SyncInstallState();
        }
    }

    private static string GetVersion()
    {
        var informational = typeof(AboutSettingsView).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

        // Drop the "+<commit>" build metadata; users only need the release number.
        var version = informational?.Split('+')[0];
        return string.IsNullOrWhiteSpace(version)
            ? typeof(AboutSettingsView).Assembly.GetName().Version?.ToString(3) ?? "?"
            : version;
    }

    private void OnOpenLogsClicked(object sender, RoutedEventArgs e) => OpenFolder(Path.Combine(_appDataRoot, "logs"));

    private void OnOpenSettingsFolderClicked(object sender, RoutedEventArgs e) => OpenFolder(Path.Combine(_appDataRoot, "settings"));

    private void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            using var process = Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            if (_logger is not null)
            {
                SettingsLog.OpenFailed(_logger, path, ex);
            }
        }
    }

    private void SyncUpdateState()
    {
        if (_updateCoordinator is null)
        {
            CheckUpdatesButton.IsEnabled = false;
            InstallUpdateButton.Visibility = Visibility.Collapsed;
            UpdateStatusText.Text = string.Empty;
            return;
        }

        CheckUpdatesButton.IsEnabled = !_updateCoordinator.IsBusy;
        var hasRelease = _updateCoordinator.AvailableRelease is not null;
        InstallUpdateButton.Visibility = hasRelease ? Visibility.Visible : Visibility.Collapsed;
        InstallUpdateButton.IsEnabled = hasRelease && !_updateCoordinator.IsBusy;

        UpdateStatusText.Text = _updateCoordinator.StatusKind switch
        {
            UpdateStatusKind.Checking => AppStrings.Get("Settings_Updates_Status_Checking", "Checking for updates..."),
            UpdateStatusKind.UpToDate => AppStrings.Get("Settings_Updates_Status_UpToDate", "You are running the latest version."),
            UpdateStatusKind.UpdateAvailable when _updateCoordinator.AvailableRelease is { } available => AppStrings
                .Get("Settings_Updates_Status_Available", "New version available: {0}")
                .Replace("{0}", available.TagName, StringComparison.Ordinal),
            UpdateStatusKind.Installing => AppStrings.Get("Settings_Updates_Status_Installing", "Downloading and verifying update..."),
            UpdateStatusKind.ReadOnlyDirectory => AppStrings.Get("Settings_Updates_Status_ReadOnly", "Automatic installation requires a user-writable folder."),
            UpdateStatusKind.Error => AppStrings.Get("Settings_Updates_Status_Error", "Update check or verification failed."),
            _ => string.Empty
        };
    }

    private async void OnAutoCheckUpdatesToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncing || _updateCoordinator is null)
        {
            return;
        }

        try
        {
            await _updateCoordinator.SetAutoCheckEnabledAsync(AutoCheckUpdatesToggle.IsOn);
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                LogUpdateActionFailed(_logger, ex);
            }
        }
    }

    private async void OnCheckUpdatesClicked(object sender, RoutedEventArgs e)
    {
        if (_updateCoordinator is null)
        {
            return;
        }

        try
        {
            await _updateCoordinator.CheckForUpdatesAsync();
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                LogUpdateActionFailed(_logger, ex);
            }
        }
    }

    private async void OnInstallUpdateClicked(object sender, RoutedEventArgs e)
    {
        if (_updateCoordinator is null)
        {
            return;
        }

        try
        {
            await _updateCoordinator.InstallAvailableUpdateAsync();
        }
        catch (Exception ex)
        {
            if (_logger is not null)
            {
                LogUpdateActionFailed(_logger, ex);
            }
        }
    }

    private void OnUpdateStateChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(SyncUpdateState);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Update action failed.")]
    private static partial void LogUpdateActionFailed(ILogger logger, Exception exception);
}
