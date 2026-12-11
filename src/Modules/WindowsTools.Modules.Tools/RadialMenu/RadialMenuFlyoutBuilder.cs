using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowsTools.Core.Localization;

namespace WindowsTools.Modules.Tools.RadialMenu;

/// <summary>
/// Builds the Radial Menu section UI for the Tools tray flyout.
/// </summary>
internal static class RadialMenuFlyoutBuilder
{
    public static UIElement Build(RadialMenuController controller, ILocalizationService localization)
    {
        var container = new StackPanel { Spacing = 8 };

        var header = new TextBlock
        {
            Text = localization.GetString(ToolsModule.ModuleId, "RadialMenu_Title"),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        };

        var actionsPanel = new StackPanel { Spacing = 4 };
        if (controller.Actions.Count == 0)
        {
            actionsPanel.Children.Add(new TextBlock
            {
                Text = localization.GetString(ToolsModule.ModuleId, "RadialMenu_Empty"),
                Opacity = 0.7
            });
        }
        else
        {
            foreach (var action in controller.Actions)
            {
                var btn = new Button
                {
                    Content = action.Title,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left
                };
                btn.Click += (_, _) => action.Execute();
                actionsPanel.Children.Add(btn);
            }
        }

        container.Children.Add(header);
        container.Children.Add(actionsPanel);
        return container;
    }
}
