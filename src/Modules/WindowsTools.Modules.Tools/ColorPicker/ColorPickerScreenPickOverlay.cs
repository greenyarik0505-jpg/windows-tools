using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using WindowsTools.Core.Localization;
using WindowsTools.Interop;

namespace WindowsTools.Modules.Tools.ColorPicker;

/// <summary>
/// Full-screen overlay that samples a pixel when the user clicks.
/// </summary>
internal sealed class ColorPickerScreenPickOverlay : Window
{
    private readonly IScreenColorSamplerInterop _sampler;
    private readonly TaskCompletionSource<ColorSample?> _completion;

    public ColorPickerScreenPickOverlay(
        IScreenColorSamplerInterop sampler,
        ILocalizationService localization,
        TaskCompletionSource<ColorSample?> completion)
    {
        _sampler = sampler;
        _completion = completion;

        Title = localization.GetString(ToolsModule.ModuleId, "ColorPicker_Title");

        var hint = new TextBlock
        {
            Text = localization.GetString(ToolsModule.ModuleId, "ColorPicker_PickScreenHint"),
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            FontSize = 20,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.WrapWholeWords,
            MaxWidth = 480
        };

        var root = new Grid
        {
            Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(32, 0, 0, 0)),
            Children = { hint }
        };
        root.PointerPressed += OnPointerPressed;
        root.KeyDown += OnKeyDown;

        Content = root;
        AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape)
        {
            Complete(null);
        }
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var (x, y) = WindowPlacementInterop.GetCursorPosition();
        if (_sampler.TryGetRgbAt(x, y, out var r, out var g, out var b))
        {
            Complete(new ColorSample(r, g, b));
            return;
        }

        Complete(null);
    }

    private void Complete(ColorSample? sample)
    {
        if (!_completion.Task.IsCompleted)
        {
            _completion.TrySetResult(sample);
        }

        Close();
    }
}
