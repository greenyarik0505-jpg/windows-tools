using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowsTools.Core.Localization;

namespace WindowsTools.Modules.Tools.RadialMenu;

/// <summary>
/// Builds the Radial Menu tray flyout section.
/// </summary>
internal static class RadialMenuFlyoutBuilder
{
    public static UIElement Build(
        RadialMenuController controller,
        RadialMenuHost host,
        ILocalizationService localization)
    {
        var container = new StackPanel { Spacing = 8 };

        container.Children.Add(new TextBlock
        {
            Text = localization.GetString(ToolsModule.ModuleId, "RadialMenu_HotkeyHint"),
            Opacity = 0.75,
            TextWrapping = TextWrapping.WrapWholeWords
        });

        var openBtn = new Button
        {
            Content = localization.GetString(ToolsModule.ModuleId, "RadialMenu_Open"),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        openBtn.Click += (_, _) => host.Show(controller, localization);

        var actionsPanel = new StackPanel { Spacing = 4 };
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

        if (controller.Actions.Count == 0)
        {
            actionsPanel.Children.Add(new TextBlock
            {
                Text = localization.GetString(ToolsModule.ModuleId, "RadialMenu_Empty"),
                Opacity = 0.7
            });
        }

        container.Children.Add(openBtn);
        container.Children.Add(actionsPanel);
        return container;
    }
}
