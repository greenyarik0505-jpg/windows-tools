using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Settings;
using WinRT.Interop;

namespace WindowsTools.Modules.Tools.Wallpaper;

/// <summary>
/// Builds the Wallpaper switcher tray flyout section.
/// </summary>
internal static class WallpaperFlyoutBuilder
{
    public static UIElement Build(
        WallpaperController controller,
        ISettingsStore settingsStore,
        WallpaperSettings settings,
        ILocalizationService localization)
    {
        var container = new StackPanel { Spacing = 8 };

        var folderLabel = new TextBlock { Opacity = 0.8, TextWrapping = TextWrapping.WrapWholeWords };
        var browseBtn = new Button
        {
            Content = localization.GetString(ToolsModule.ModuleId, "Wallpaper_ChooseFolder"),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        var searchBox = new TextBox
        {
            PlaceholderText = localization.GetString(ToolsModule.ModuleId, "Wallpaper_SearchPlaceholder"),
            IsEnabled = false
        };

        var listPanel = new StackPanel { Spacing = 4 };
        var scrollViewer = new ScrollViewer
        {
            MaxHeight = 180,
            Content = listPanel
        };

        var loadingText = new TextBlock
        {
            Text = localization.GetString(ToolsModule.ModuleId, "Wallpaper_Loading"),
            Opacity = 0.7,
            Visibility = Visibility.Collapsed
        };

        void UpdateFolderLabel()
        {
            folderLabel.Text = string.IsNullOrWhiteSpace(settings.FolderPath)
                ? localization.GetString(ToolsModule.ModuleId, "Wallpaper_NoFolder")
                : settings.FolderPath;
            searchBox.IsEnabled = !string.IsNullOrWhiteSpace(settings.FolderPath);
        }

        void RenderList()
        {
            listPanel.Children.Clear();
            var items = controller.FilterCached(searchBox.Text);

            if (string.IsNullOrWhiteSpace(settings.FolderPath))
            {
                listPanel.Children.Add(new TextBlock
                {
                    Text = localization.GetString(ToolsModule.ModuleId, "Wallpaper_PickFolderHint"),
                    Opacity = 0.7,
                    TextWrapping = TextWrapping.WrapWholeWords
                });
                return;
            }

            if (items.Count == 0)
            {
                listPanel.Children.Add(new TextBlock
                {
                    Text = localization.GetString(ToolsModule.ModuleId, "Wallpaper_Empty"),
                    Opacity = 0.7
                });
                return;
            }

            foreach (var item in items)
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

        async Task LoadFromFolderAsync(bool forceRescan)
        {
            if (forceRescan)
            {
                controller.InvalidateCache();
            }

            if (string.IsNullOrWhiteSpace(settings.FolderPath))
            {
                RenderList();
                return;
            }

            loadingText.Visibility = Visibility.Visible;
            try
            {
                await controller.RefreshCacheAsync(settings.FolderPath);
            }
            finally
            {
                loadingText.Visibility = Visibility.Collapsed;
            }

            RenderList();
        }

        browseBtn.Click += async (_, _) =>
        {
            if (container.XamlRoot?.ContentIslandEnvironment?.AppWindowId is not { Value: not 0 } appWindowId)
            {
                return;
            }

            var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(
                picker,
                Microsoft.UI.Win32Interop.GetWindowFromWindowId(appWindowId));

            var folder = await picker.PickSingleFolderAsync();
            if (folder is null || string.IsNullOrWhiteSpace(folder.Path))
            {
                return;
            }

            settings.FolderPath = folder.Path;
            await settingsStore.SaveAsync(WallpaperModuleSections.Wallpaper, settings);
            UpdateFolderLabel();
            await LoadFromFolderAsync(forceRescan: true);
        };

        searchBox.TextChanged += (_, _) => RenderList();

        UpdateFolderLabel();
        container.Children.Add(folderLabel);
        container.Children.Add(browseBtn);
        container.Children.Add(searchBox);
        container.Children.Add(loadingText);
        container.Children.Add(scrollViewer);

        _ = LoadFromFolderAsync(forceRescan: false);
        return container;
    }
}

/// <summary>
/// Settings section id for wallpaper switcher.
/// </summary>
internal static class WallpaperModuleSections
{
    internal const string Wallpaper = "tools.wallpaper";
}
