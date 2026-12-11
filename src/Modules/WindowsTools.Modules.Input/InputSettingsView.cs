using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowsTools.Core.Localization;

namespace WindowsTools.Modules.Input;

/// <summary>
/// Settings UI for the Input module: focus follows mouse and pointer acceleration.
/// Built in code so the module needs no XAML compiler.
/// </summary>
internal sealed class InputSettingsView
{
    private readonly InputSettings _settings;
    private readonly Func<InputSettings, Task> _apply;
    private readonly ILocalizationService _localization;
    private readonly CheckBox _focusFollowsMouse;
    private readonly CheckBox _disablePointerAcceleration;
    private readonly CheckBox _closeProtection;

    public InputSettingsView(
        InputSettings settings,
        Func<InputSettings, Task> apply,
        ILocalizationService localization)
    {
        _settings = settings;
        _apply = apply;
        _localization = localization;
        _focusFollowsMouse = new CheckBox
        {
            Content = L("Input_FocusFollowsMouse"),
            IsChecked = settings.FocusFollowsMouse
        };
        _disablePointerAcceleration = new CheckBox
        {
            Content = L("Input_DisablePointerAcceleration"),
            IsChecked = settings.DisablePointerAcceleration
        };
        _closeProtection = new CheckBox
        {
            Content = L("Input_CloseProtection"),
            IsChecked = settings.CloseProtection
        };
    }

    public UIElement Create()
    {
        _focusFollowsMouse.Checked += OnChanged;
        _focusFollowsMouse.Unchecked += OnChanged;
        _disablePointerAcceleration.Checked += OnChanged;
        _disablePointerAcceleration.Unchecked += OnChanged;
        _closeProtection.Checked += OnChanged;
        _closeProtection.Unchecked += OnChanged;

        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(_focusFollowsMouse);
        panel.Children.Add(_disablePointerAcceleration);
        panel.Children.Add(_closeProtection);
        return panel;
    }

    private string L(string key) => _localization.GetString(InputModule.ModuleId, key);

    private async void OnChanged(object sender, RoutedEventArgs e)
    {
        _settings.FocusFollowsMouse = _focusFollowsMouse.IsChecked == true;
        _settings.DisablePointerAcceleration = _disablePointerAcceleration.IsChecked == true;
        _settings.CloseProtection = _closeProtection.IsChecked == true;
        await _apply(_settings);
    }
}
