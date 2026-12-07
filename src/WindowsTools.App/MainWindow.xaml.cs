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
    private bool _isUpdatingSelections;

    /// <summary>
    /// Initializes a new instance of the <see cref="MainWindow"/> class.
    /// </summary>
    /// <param name="localizationService">Localization service managing UI language.</param>
    /// <param name="themeService">Theme service managing light/dark/system appearance.</param>
    public MainWindow(ILocalizationService localizationService, ThemeService themeService)
    {
        ArgumentNullException.ThrowIfNull(localizationService);
        ArgumentNullException.ThrowIfNull(themeService);
        _localizationService = localizationService;
        _themeService = themeService;

        InitializeComponent();
        _themeService.RegisterWindow(this, useAcrylicBackdrop: false);
        ApplyLocalizedStrings();
        SyncSelections();

        _localizationService.LanguageChanged += OnLanguageChanged;
        Closed += OnWindowClosed;
    }

    private void ApplyLocalizedStrings()
    {
        var title = AppStrings.Get("SettingsPlaceholder_Title", "WindowsTools Settings");
        Title = title;
        if (AppWindow is not null)
        {
            AppWindow.Title = title;
        }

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
        BodyText.Text = AppStrings.Get("SettingsPlaceholder_Body", "Module settings will appear here once configured.");
    }

    private void SyncSelections()
    {
        _isUpdatingSelections = true;
        try
        {
            var langIndex = _localizationService.CurrentLanguage switch
            {
                AppLanguage.UkUa => 1,
                AppLanguage.EnUs => 2,
                _ => 0
            };

            // Toggle index once so WinUI ComboBox redraws updated ComboBoxItem text while closed.
            LanguageComboBox.SelectedIndex = -1;
            LanguageComboBox.SelectedIndex = langIndex;

            var themeIndex = _themeService.CurrentTheme switch
            {
                AppTheme.Light => 1,
                AppTheme.Dark => 2,
                _ => 0
            };

            ThemeComboBox.SelectedIndex = -1;
            ThemeComboBox.SelectedIndex = themeIndex;
        }
        finally
        {
            _isUpdatingSelections = false;
        }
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

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            ApplyLocalizedStrings();
            SyncSelections();
        });
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _localizationService.LanguageChanged -= OnLanguageChanged;
        Closed -= OnWindowClosed;
    }
}
