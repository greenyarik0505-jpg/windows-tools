using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowsTools.App.Services;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Startup;

namespace WindowsTools.App;

/// <summary>
/// Application settings window opened on demand from the tray.
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly ILocalizationService _localizationService;
    private readonly ThemeService _themeService;
    private readonly IAutostartService _autostartService;
    private bool _autostartFailed;
    private bool _isUpdatingSelections;

    /// <summary>
    /// Initializes a new instance of the <see cref="MainWindow"/> class.
    /// </summary>
    /// <param name="localizationService">Localization service managing UI language.</param>
    /// <param name="themeService">Theme service managing light/dark/system appearance.</param>
    /// <param name="autostartService">Service that turns start-with-Windows on and off.</param>
    public MainWindow(ILocalizationService localizationService, ThemeService themeService, IAutostartService autostartService)
    {
        ArgumentNullException.ThrowIfNull(localizationService);
        ArgumentNullException.ThrowIfNull(themeService);
        ArgumentNullException.ThrowIfNull(autostartService);
        _localizationService = localizationService;
        _themeService = themeService;
        _autostartService = autostartService;

        InitializeComponent();
        _themeService.RegisterWindow(this, useAcrylicBackdrop: false);
        ApplyLocalizedStrings();
        SyncSelections();

        _localizationService.LanguageChanged += OnLanguageChanged;
        Activated += OnWindowActivated;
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
        AutostartLabel.Text = AppStrings.Get("Settings_Autostart_Label", "Start with Windows");
        AutostartToggle.OnContent = AppStrings.Get("Settings_Toggle_On", "On");
        AutostartToggle.OffContent = AppStrings.Get("Settings_Toggle_Off", "Off");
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

            SyncAutostart();
        }
        finally
        {
            _isUpdatingSelections = false;
        }
    }

    // Reads the real system state, so an entry removed in Task Manager or regedit shows as off.
    private void SyncAutostart()
    {
        var state = _autostartService.GetState();
        AutostartToggle.IsOn = state == AutostartState.Enabled;

        string? hint = null;
        if (_autostartFailed)
        {
            hint = AppStrings.Get("Settings_Autostart_Error", "Couldn't change the startup setting. Details are in the log.");
        }
        else if (state == AutostartState.DisabledBySystem)
        {
            hint = AppStrings.Get("Settings_Autostart_DisabledBySystem", "Turned off in Task Manager › Startup apps. Turn it on here to allow it again.");
        }

        AutostartHint.Text = hint ?? string.Empty;
        AutostartHint.Visibility = hint is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnAutostartToggled(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingSelections)
        {
            return;
        }

        _autostartFailed = !_autostartService.TrySetEnabled(AutostartToggle.IsOn);
        _isUpdatingSelections = true;
        try
        {
            SyncAutostart();
        }
        finally
        {
            _isUpdatingSelections = false;
        }
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated)
        {
            return;
        }

        _isUpdatingSelections = true;
        try
        {
            SyncAutostart();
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
        Activated -= OnWindowActivated;
        Closed -= OnWindowClosed;
    }
}
