using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowsTools.Core.Localization;

namespace WindowsTools.Modules.Tools.Wallpaper;

/// <summary>
/// Builds the Wallpaper switcher section UI for the Tools tray flyout.
/// </summary>
internal static class WallpaperFlyoutBuilder
{
    public static UIElement Build(WallpaperController controller, ILocalizationService localization)
    {
        var container = new StackPanel { Spacing = 8 };

        var header = new TextBlock
        {
            Text = localization.GetString(ToolsModule.ModuleId, "Wallpaper_Title"),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        };

        var searchBox = new TextBox
        {
            PlaceholderText = localization.GetString(ToolsModule.ModuleId, "Wallpaper_SearchPlaceholder")
        };

        var listPanel = new StackPanel { Spacing = 4 };
        var scrollViewer = new ScrollViewer
        {
            MaxHeight = 180,
            Content = listPanel
        };

        async Task ReloadAsync()
        {
            var items = await controller.GetWallpapersAsync(query: searchBox.Text);
            listPanel.Children.Clear();

            if (items.Count == 0)
            {
                listPanel.Children.Add(new TextBlock
                {
                    Text = localization.GetString(ToolsModule.ModuleId, "Wallpaper_Empty"),
                    Opacity = 0.7
                });
                return;
            }

            foreach (var item in items.Take(20))
            {
                var btn = new Button
                {
                    Content = item.Name,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left
                };
                btn.Click += async (_, _) => await controller.ApplyAsync(item);
                listPanel.Children.Add(btn);
            }
        }

        searchBox.TextChanged += async (_, _) => await ReloadAsync();

        container.Children.Add(header);
        container.Children.Add(searchBox);
        container.Children.Add(scrollViewer);

        _ = ReloadAsync();
        return container;
    }
}
