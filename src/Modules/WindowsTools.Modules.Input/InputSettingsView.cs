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
    private readonly CheckBox _debounce;
    private readonly CheckBox _invertScroll;
    private readonly CheckBox _horizontalWithShift;
    private readonly CheckBox _smoothScroll;
    private readonly CheckBox _superKey;
    private readonly CheckBox _snippets;
    private readonly TextBox _snippetLines = new()
    {
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        Height = 96,
    };
    private readonly TextBox _mouseBack = new();
    private readonly TextBox _mouseForward = new();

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
        _debounce = new CheckBox
        {
            Content = L("Input_Debounce"),
            IsChecked = settings.Debounce
        };
        _invertScroll = new CheckBox
        {
            Content = L("Input_InvertScroll"),
            IsChecked = settings.InvertScroll
        };
        _horizontalWithShift = new CheckBox
        {
            Content = L("Input_HorizontalWithShift"),
            IsChecked = settings.HorizontalWithShift
        };
        _smoothScroll = new CheckBox
        {
            Content = L("Input_SmoothScroll"),
            IsChecked = settings.SmoothScroll
        };
        _superKey = new CheckBox
        {
            Content = L("Input_SuperKey"),
            IsChecked = settings.SuperKey
        };
        _snippets = new CheckBox
        {
            Content = L("Input_Snippets"),
            IsChecked = settings.Snippets
        };
        _snippetLines.Header = L("Input_SnippetLines");
        _snippetLines.Text = settings.SnippetLines;
        _mouseBack.Header = L("Input_MouseBack");
        _mouseBack.Text = settings.MouseBack;
        _mouseForward.Header = L("Input_MouseForward");
        _mouseForward.Text = settings.MouseForward;
    }

    public UIElement Create()
    {
        _focusFollowsMouse.Checked += OnChanged;
        _focusFollowsMouse.Unchecked += OnChanged;
        _disablePointerAcceleration.Checked += OnChanged;
        _disablePointerAcceleration.Unchecked += OnChanged;
        _closeProtection.Checked += OnChanged;
        _closeProtection.Unchecked += OnChanged;
        _debounce.Checked += OnChanged;
        _debounce.Unchecked += OnChanged;
        _invertScroll.Checked += OnChanged;
        _invertScroll.Unchecked += OnChanged;
        _horizontalWithShift.Checked += OnChanged;
        _horizontalWithShift.Unchecked += OnChanged;
        _smoothScroll.Checked += OnChanged;
        _smoothScroll.Unchecked += OnChanged;
        _superKey.Checked += OnChanged;
        _superKey.Unchecked += OnChanged;
        _snippets.Checked += OnChanged;
        _snippets.Unchecked += OnChanged;
        _snippetLines.LostFocus += OnSnippetsChanged;
        _mouseBack.LostFocus += OnMouseMappingChanged;
        _mouseForward.LostFocus += OnMouseMappingChanged;

        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(_focusFollowsMouse);
        panel.Children.Add(_disablePointerAcceleration);
        panel.Children.Add(_closeProtection);
        panel.Children.Add(_debounce);
        panel.Children.Add(_invertScroll);
        panel.Children.Add(_horizontalWithShift);
        panel.Children.Add(_smoothScroll);
        panel.Children.Add(_superKey);
        panel.Children.Add(_snippets);
        panel.Children.Add(_snippetLines);
        panel.Children.Add(_mouseBack);
        panel.Children.Add(_mouseForward);
        panel.Children.Add(new TextBlock
        {
            Text = L("Input_MouseHint"),
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.75
        });
        return panel;
    }

    private string L(string key) => _localization.GetString(InputModule.ModuleId, key);

    private async void OnChanged(object sender, RoutedEventArgs e)
    {
        _settings.FocusFollowsMouse = _focusFollowsMouse.IsChecked == true;
        _settings.DisablePointerAcceleration = _disablePointerAcceleration.IsChecked == true;
        _settings.CloseProtection = _closeProtection.IsChecked == true;
        _settings.Debounce = _debounce.IsChecked == true;
        _settings.InvertScroll = _invertScroll.IsChecked == true;
        _settings.HorizontalWithShift = _horizontalWithShift.IsChecked == true;
        _settings.SmoothScroll = _smoothScroll.IsChecked == true;
        _settings.SuperKey = _superKey.IsChecked == true;
        await _apply(_settings);
    }

    private async void OnSnippetsChanged(object sender, RoutedEventArgs e)
    {
        _settings.Snippets = _snippets.IsChecked == true;
        _settings.SnippetLines = _snippetLines.Text;
        await _apply(_settings);
    }

    private async void OnMouseMappingChanged(object sender, RoutedEventArgs e)
    {
        _settings.MouseBack = _mouseBack.Text;
        _settings.MouseForward = _mouseForward.Text;
        await _apply(_settings);
    }
}
