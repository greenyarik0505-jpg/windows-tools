using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowsTools.App.Services;
using WindowsTools.Core.Hotkeys;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Startup;

namespace WindowsTools.App.Settings;

/// <summary>
/// "General" settings page: language, theme and start with Windows.
/// </summary>
public sealed partial class GeneralSettingsView : UserControl
{
    private ILocalizationService? _localizationService;
    private ThemeService? _themeService;
    private IAutostartService? _autostartService;
    private IHotkeyService? _hotkeyService;
    private bool _autostartFailed;
    private bool _isSyncing;

    /// <summary>
    /// Initializes a new instance of the <see cref="GeneralSettingsView"/> class.
    /// </summary>
    public GeneralSettingsView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Connects the page to its services. Called once by the settings window.
    /// </summary>
    /// <param name="localizationService">Localization service managing UI language.</param>
    /// <param name="themeService">Theme service managing light/dark/system appearance.</param>
    /// <param name="autostartService">Service that turns start-with-Windows on and off.</param>
    /// <param name="hotkeyService">Service used by the shortcut test field.</param>
    public void Initialize(
        ILocalizationService localizationService,
        ThemeService themeService,
        IAutostartService autostartService,
        IHotkeyService hotkeyService)
    {
        ArgumentNullException.ThrowIfNull(localizationService);
        ArgumentNullException.ThrowIfNull(themeService);
        ArgumentNullException.ThrowIfNull(autostartService);
        ArgumentNullException.ThrowIfNull(hotkeyService);
        _localizationService = localizationService;
        _themeService = themeService;
        _autostartService = autostartService;
        _hotkeyService = hotkeyService;
        ApplyLocalizedStrings();
        Refresh();
    }

    /// <summary>
    /// Updates every visible text for the current language.
    /// </summary>
    public void ApplyLocalizedStrings()
    {
        HeaderText.Text = AppStrings.Get("Settings_General_Title", "General");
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
        HotkeyLabel.Text = AppStrings.Get("Settings_Hotkey_Label", "Test shortcut");
        HotkeyInput.ApplyLocalizedStrings();
        UpdateHotkeyStatus(HotkeyInput.Gesture);
    }

    /// <summary>
    /// Re-reads the current values, including the real autostart state from Windows.
    /// </summary>
    public void Refresh()
    {
        if (_localizationService is null || _themeService is null)
        {
            return;
        }

        _isSyncing = true;
        try
        {
            // Toggle the index once so a closed ComboBox redraws item text after a language change.
            LanguageComboBox.SelectedIndex = -1;
            LanguageComboBox.SelectedIndex = _localizationService.CurrentLanguage switch
            {
                AppLanguage.UkUa => 1,
                AppLanguage.EnUs => 2,
                _ => 0
            };

            ThemeComboBox.SelectedIndex = -1;
            ThemeComboBox.SelectedIndex = _themeService.CurrentTheme switch
            {
                AppTheme.Light => 1,
                AppTheme.Dark => 2,
                _ => 0
            };

            SyncAutostart();
        }
        finally
        {
            _isSyncing = false;
        }
    }

    // Reads the real system state, so an entry removed in Task Manager or regedit shows as off.
    private void SyncAutostart()
    {
        if (_autostartService is null)
        {
            return;
        }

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

    private async void OnLanguageSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncing || _localizationService is null || LanguageComboBox.SelectedIndex < 0)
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
        if (_isSyncing || _themeService is null || ThemeComboBox.SelectedIndex < 0)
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

    private void OnHotkeyGestureChanged(object? sender, HotkeyGesture gesture) => UpdateHotkeyStatus(gesture);

    private void UpdateHotkeyStatus(HotkeyGesture? gesture)
    {
        if (gesture is null || gesture.IsEmpty)
        {
            HotkeyStatus.Text = AppStrings.Get("Settings_Hotkey_Hint", "Press a combination to check if it is free.");
            return;
        }

        if (gesture.Modifiers == HotkeyModifiers.None || _hotkeyService is null)
        {
            HotkeyStatus.Text = AppStrings.Get("Settings_Hotkey_Invalid", "Press a modifier (Ctrl, Alt, Shift or Win) plus a key.");
            return;
        }

        var result = _hotkeyService.CheckConflict("settings", "shortcut-test", gesture);
        HotkeyStatus.Text = result.ConflictKind switch
        {
            HotkeyConflictKind.None => AppStrings.Get("Settings_Hotkey_Available", "This combination is available."),
            HotkeyConflictKind.ModuleConflict => AppStrings
                .Get("Settings_Hotkey_ModuleConflict", "Already used by module \"{0}\".")
                .Replace("{0}", result.ConflictingModuleId ?? string.Empty, StringComparison.Ordinal),
            HotkeyConflictKind.SystemConflict => AppStrings.Get("Settings_Hotkey_SystemConflict", "Already used by Windows or another app."),
            _ => AppStrings.Get("Settings_Hotkey_Invalid", "Press a modifier (Ctrl, Alt, Shift or Win) plus a key."),
        };
    }

    private void OnAutostartToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncing || _autostartService is null)
        {
            return;
        }

        _autostartFailed = !_autostartService.TrySetEnabled(AutostartToggle.IsOn);
        _isSyncing = true;
        try
        {
            SyncAutostart();
        }
        finally
        {
            _isSyncing = false;
        }
    }
}
