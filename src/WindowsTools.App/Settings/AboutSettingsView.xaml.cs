using System.Diagnostics;
using System.Reflection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace WindowsTools.App.Settings;

/// <summary>
/// "About" settings page: version, links and quick access to logs and settings files.
/// </summary>
public sealed partial class AboutSettingsView : UserControl
{
    private static readonly string _appDataRoot =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WindowsTools");

    // The product name is a brand and is not translated.
    private const string _productName = "WindowsTools";

    private ILogger? _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="AboutSettingsView"/> class.
    /// </summary>
    public AboutSettingsView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Connects the page to its logger. Called once by the settings window.
    /// </summary>
    /// <param name="logger">Logger for failures when opening folders.</param>
    public void Initialize(ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
        ApplyLocalizedStrings();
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
        TroubleshootingHeader.Text = AppStrings.Get("Settings_About_Troubleshooting", "Troubleshooting");
        OpenLogsButton.Content = AppStrings.Get("Settings_About_OpenLogs", "Open logs folder");
        OpenSettingsFolderButton.Content = AppStrings.Get("Settings_About_OpenSettings", "Open settings folder");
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
}
