using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using WindowsTools.Core.Localization;

namespace WindowsTools.Modules.Tools.QuickPanel;

/// <summary>
/// Builds the Quick Panel section UI for the Tools tray flyout.
/// </summary>
internal static class QuickPanelFlyoutBuilder
{
    public static UIElement Build(QuickPanelController controller, ILocalizationService localization)
    {
        var container = new StackPanel { Spacing = 8 };

        var header = new TextBlock
        {
            Text = localization.GetString(ToolsModule.ModuleId, "QuickPanel_Title"),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        };

        var togglesPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6
        };

        if (controller.Toggles.Count == 0)
        {
            togglesPanel.Children.Add(new TextBlock
            {
                Text = localization.GetString(ToolsModule.ModuleId, "QuickPanel_Empty"),
                Opacity = 0.7
            });
        }
        else
        {
            foreach (var item in controller.Toggles)
            {
                var btn = new ToggleButton
                {
                    Content = item.Title,
                    IsChecked = item.GetState()
                };
                btn.Click += async (_, _) =>
                {
                    await controller.ToggleAsync(item.Id);
                    btn.IsChecked = item.GetState();
                };
                togglesPanel.Children.Add(btn);
            }
        }

        container.Children.Add(header);
        container.Children.Add(togglesPanel);
        return container;
    }
}
