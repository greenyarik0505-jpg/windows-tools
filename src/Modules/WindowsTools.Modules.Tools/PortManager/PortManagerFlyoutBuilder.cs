using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowsTools.Core.Localization;

namespace WindowsTools.Modules.Tools.PortManager;

/// <summary>
/// Builds the Port Manager section UI for the Tools tray flyout.
/// </summary>
internal static class PortManagerFlyoutBuilder
{
    public static UIElement Build(PortManagerController controller, ILocalizationService localization)
    {
        var container = new StackPanel { Spacing = 8 };

        var header = new TextBlock
        {
            Text = localization.GetString(ToolsModule.ModuleId, "PortManager_Title"),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        };

        var searchRow = new Grid { ColumnSpacing = 6 };
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var searchBox = new TextBox
        {
            PlaceholderText = localization.GetString(ToolsModule.ModuleId, "PortManager_SearchPlaceholder")
        };
        var refreshButton = new Button
        {
            Content = localization.GetString(ToolsModule.ModuleId, "PortManager_Refresh")
        };
        Grid.SetColumn(searchBox, 0);
        Grid.SetColumn(refreshButton, 1);
        searchRow.Children.Add(searchBox);
        searchRow.Children.Add(refreshButton);

        var listPanel = new StackPanel { Spacing = 4 };
        var scrollViewer = new ScrollViewer
        {
            MaxHeight = 220,
            Content = listPanel
        };

        var reloadGeneration = 0;

        async Task ReloadAsync()
        {
            var generation = ++reloadGeneration;
            var items = await controller.SearchAsync(searchBox.Text);
            if (generation != reloadGeneration)
            {
                return;
            }

            listPanel.Children.Clear();

            if (items.Count == 0)
            {
                listPanel.Children.Add(new TextBlock
                {
                    Text = localization.GetString(ToolsModule.ModuleId, "PortManager_Empty"),
                    Opacity = 0.7
                });
                return;
            }

            foreach (var port in items.Take(30))
            {
                var stateLabel = localization.GetString(ToolsModule.ModuleId, port.StateResourceKey);
                var procSuffix = string.IsNullOrWhiteSpace(port.ProcessName)
                    ? string.Empty
                    : $" — {port.ProcessName} ({port.ProcessId})";
                listPanel.Children.Add(new TextBlock
                {
                    Text = $"{port.Protocol} {port.LocalAddress}:{port.Port} ({stateLabel}){procSuffix}",
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }
        }

        searchBox.TextChanged += async (_, _) => await ReloadAsync();
        refreshButton.Click += async (_, _) => await ReloadAsync();

        container.Children.Add(header);
        container.Children.Add(searchRow);
        container.Children.Add(scrollViewer);

        _ = ReloadAsync();
        return container;
    }
}
