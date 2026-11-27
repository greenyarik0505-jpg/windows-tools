using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowsTools.Core.Localization;

namespace WindowsTools.App;

/// <summary>
/// Application settings window opened on demand from the tray.
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly ILocalizationService _localizationService;
    private bool _isUpdatingLanguageSelection;

    /// <summary>
    /// Initializes a new instance of the <see cref="MainWindow"/> class.
    /// </summary>
    /// <param name="localizationService">Localization service managing UI language.</param>
    public MainWindow(ILocalizationService localizationService)
    {
        ArgumentNullException.ThrowIfNull(localizationService);
        _localizationService = localizationService;

        InitializeComponent();
        ApplyLocalizedStrings();
        SyncLanguageComboBox();

        _localizationService.LanguageChanged += OnLanguageChanged;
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
        BodyText.Text = AppStrings.Get("SettingsPlaceholder_Body", "Module settings will appear here once configured.");
    }

    private void SyncLanguageComboBox()
    {
        _isUpdatingLanguageSelection = true;
        try
        {
            LanguageComboBox.SelectedIndex = _localizationService.CurrentLanguage switch
            {
                AppLanguage.UkUa => 1,
                AppLanguage.EnUs => 2,
                _ => 0
            };
        }
        finally
        {
            _isUpdatingLanguageSelection = false;
        }
    }

    private async void OnLanguageSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingLanguageSelection)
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

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            ApplyLocalizedStrings();
            SyncLanguageComboBox();
        });
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _localizationService.LanguageChanged -= OnLanguageChanged;
        Closed -= OnWindowClosed;
    }
}
