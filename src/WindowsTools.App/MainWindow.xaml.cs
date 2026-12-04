using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowsTools.App.Services;
using WindowsTools.Core.Localization;

namespace WindowsTools.App;

/// <summary>
/// Application settings window opened on demand from the tray.
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly ILocalizationService _localizationService;
    private readonly ThemeService _themeService;
    private readonly AppUpdateCoordinator _updateCoordinator;
    private bool _isUpdatingSelections;

    /// <summary>
    /// Initializes a new instance of the <see cref="MainWindow"/> class.
    /// </summary>
    /// <param name="localizationService">Localization service managing UI language.</param>
    /// <param name="themeService">Theme service managing light/dark/system appearance.</param>
    /// <param name="updateCoordinator">Coordinator managing update checks and installations.</param>
    public MainWindow(
        ILocalizationService localizationService,
        ThemeService themeService,
        AppUpdateCoordinator updateCoordinator)
    {
        ArgumentNullException.ThrowIfNull(localizationService);
        ArgumentNullException.ThrowIfNull(themeService);
        ArgumentNullException.ThrowIfNull(updateCoordinator);
        _localizationService = localizationService;
        _themeService = themeService;
        _updateCoordinator = updateCoordinator;

        InitializeComponent();
        _themeService.RegisterWindow(this, useAcrylicBackdrop: false);
        ApplyLocalizedStrings();
        SyncSelections();

        _localizationService.LanguageChanged += OnLanguageChanged;
        _updateCoordinator.StateChanged += OnUpdateStateChanged;
        Closed += OnWindowClosed;
    }

    private void ApplyLocalizedStrings()
    {
        var title = AppStrings.Get("SettingsPlaceholder_Title", "WindowsTools Settings");
        Title = title;
        HeaderText.Text = title;
        GeneralSectionHeader.Text = AppStrings.Get("Settings_General_Title", "General");
        LanguageLabel.Text = AppStrings.Get("Settings_Language_Label", "Language");
        LanguageSystemItem.Content = AppStrings.Get("Settings_Language_System", "System default");
        LanguageUkItem.Content = AppStrings.Get("Settings_Language_Ukrainian", "Українська");
        LanguageEnItem.Content = AppStrings.Get("Settings_Language_English", "English");
        ThemeLabel.Text = AppStrings.Get("Settings_Theme_Label", "Theme");
        ThemeSystemItem.Content = AppStrings.Get("Settings_Theme_System", "System default");
        ThemeLightItem.Content = AppStrings.Get("Settings_Theme_Light", "Light");
        ThemeDarkItem.Content = AppStrings.Get("Settings_Theme_Dark", "Dark");
        UpdatesSectionHeader.Text = AppStrings.Get("Settings_Updates_Title", "Updates");
        CurrentVersionText.Text = AppStrings
            .Get("Settings_Updates_CurrentVersion", "Current version: {0}")
            .Replace("{0}", _updateCoordinator.CurrentVersion.ToString(3), StringComparison.Ordinal);
        AutoCheckUpdatesToggle.Header = AppStrings.Get("Settings_Updates_AutoCheck", "Check for updates automatically");
        CheckUpdatesButton.Content = AppStrings.Get("Settings_Updates_CheckNow", "Check for updates");
        InstallUpdateButton.Content = AppStrings.Get("Settings_Updates_InstallNow", "Install update and restart");
        BodyText.Text = AppStrings.Get("SettingsPlaceholder_Body", "Module settings will appear here once configured.");
        SyncUpdateState();
    }

    private void SyncSelections()
    {
        _isUpdatingSelections = true;
        try
        {
            LanguageComboBox.SelectedIndex = _localizationService.CurrentLanguage switch
            {
                AppLanguage.UkUa => 1,
                AppLanguage.EnUs => 2,
                _ => 0
            };

            ThemeComboBox.SelectedIndex = _themeService.CurrentTheme switch
            {
                AppTheme.Light => 1,
                AppTheme.Dark => 2,
                _ => 0
            };

            AutoCheckUpdatesToggle.IsOn = _updateCoordinator.AutoCheckEnabled;
        }
        finally
        {
            _isUpdatingSelections = false;
        }

        SyncUpdateState();
    }

    private void SyncUpdateState()
    {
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

    private async void OnLanguageSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingSelections)
        {
            return;
        }

        var selected = LanguageComboBox.SelectedIndex switch
        {
            1 => AppLanguage.UkUa,
            2 => AppLanguage.EnUs,
            _ => AppLanguage.System
        };

        if (selected != _localizationService.CurrentLanguage)
        {
            await _localizationService.SetLanguageAsync(selected);
        }
    }

    private async void OnThemeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingSelections)
        {
            return;
        }

        var selected = ThemeComboBox.SelectedIndex switch
        {
            1 => AppTheme.Light,
            2 => AppTheme.Dark,
            _ => AppTheme.System
        };

        if (selected != _themeService.CurrentTheme)
        {
            await _themeService.SetThemeAsync(selected);
        }
    }

    private async void OnAutoCheckUpdatesToggled(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingSelections)
        {
            return;
        }

        await _updateCoordinator.SetAutoCheckEnabledAsync(AutoCheckUpdatesToggle.IsOn);
    }

    private async void OnCheckUpdatesClicked(object sender, RoutedEventArgs e)
    {
        await _updateCoordinator.CheckForUpdatesAsync();
    }

    private async void OnInstallUpdateClicked(object sender, RoutedEventArgs e)
    {
        await _updateCoordinator.InstallAvailableUpdateAsync();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            ApplyLocalizedStrings();
            SyncSelections();
        });
    }

    private void OnUpdateStateChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(SyncUpdateState);
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _localizationService.LanguageChanged -= OnLanguageChanged;
        _updateCoordinator.StateChanged -= OnUpdateStateChanged;
        Closed -= OnWindowClosed;
    }
}
