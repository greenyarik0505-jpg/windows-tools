using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowsTools.Core.Localization;

namespace WindowsTools.Modules.Tools.CommandBar;

/// <summary>
/// Builds the Command Bar section UI for the Tools tray flyout.
/// </summary>
internal static class CommandBarFlyoutBuilder
{
    public static UIElement Build(CommandBarController controller, ILocalizationService localization)
    {
        var container = new StackPanel { Spacing = 8 };

        var header = new TextBlock
        {
            Text = localization.GetString(ToolsModule.ModuleId, "CommandBar_Title"),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        };

        var searchBox = new TextBox
        {
            PlaceholderText = localization.GetString(ToolsModule.ModuleId, "CommandBar_SearchPlaceholder")
        };

        var resultsPanel = new StackPanel { Spacing = 4 };
        var scrollViewer = new ScrollViewer
        {
            MaxHeight = 160,
            Content = resultsPanel
        };

        void Refresh()
        {
            resultsPanel.Children.Clear();
            var matches = controller.Search(searchBox.Text);
            if (matches.Count == 0)
            {
                resultsPanel.Children.Add(new TextBlock
                {
                    Text = localization.GetString(ToolsModule.ModuleId, "CommandBar_Empty"),
                    Opacity = 0.7
                });
                return;
            }

            foreach (var cmd in matches.Take(15))
            {
                var btn = new Button
                {
                    Content = $"{cmd.Category}: {cmd.Title}",
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left
                };
                btn.Click += async (_, _) => await controller.ExecuteAsync(cmd.Id);
                resultsPanel.Children.Add(btn);
            }
        }

        searchBox.TextChanged += (_, _) => Refresh();

        container.Children.Add(header);
        container.Children.Add(searchBox);
        container.Children.Add(scrollViewer);

        Refresh();
        return container;
    }
}
