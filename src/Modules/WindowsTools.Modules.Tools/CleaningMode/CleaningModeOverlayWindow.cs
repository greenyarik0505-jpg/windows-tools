using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WindowsTools.Core.Localization;

namespace WindowsTools.Modules.Tools.CleaningMode;

/// <summary>
/// Full-screen dark overlay shown while Cleaning Mode is active, with an on-screen unlock hint.
/// </summary>
internal sealed class CleaningModeOverlayWindow : Window
{
    public CleaningModeOverlayWindow(ILocalizationService localization)
    {
        Title = localization.GetString(ToolsModule.ModuleId, "CleaningMode_Title");

        var content = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 16,
            Padding = new Thickness(40)
        };
        content.Children.Add(new TextBlock
        {
            Text = localization.GetString(ToolsModule.ModuleId, "CleaningMode_Title"),
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            FontSize = 32,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        content.Children.Add(new TextBlock
        {
            Text = localization.GetString(ToolsModule.ModuleId, "CleaningMode_UnlockHint"),
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            FontSize = 18,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            MaxWidth = 640
        });

        Content = new Grid
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Black),
            Children = { content }
        };

        AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
    }
}
