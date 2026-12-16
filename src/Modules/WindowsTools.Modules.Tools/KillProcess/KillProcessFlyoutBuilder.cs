using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowsTools.Core.Localization;

namespace WindowsTools.Modules.Tools.KillProcess;

/// <summary>
/// Builds the Kill Process section UI for the Tools tray flyout.
/// </summary>
internal static class KillProcessFlyoutBuilder
{
    public static UIElement Build(KillProcessController controller, ILocalizationService localization)
    {
        var container = new StackPanel { Spacing = 8 };

        var header = new TextBlock
        {
            Text = localization.GetString(ToolsModule.ModuleId, "KillProcess_Title"),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        };

        var searchRow = new Grid { ColumnSpacing = 6 };
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        searchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var searchBox = new TextBox
        {
            PlaceholderText = localization.GetString(ToolsModule.ModuleId, "KillProcess_SearchPlaceholder")
        };
        var refreshButton = new Button
        {
            Content = localization.GetString(ToolsModule.ModuleId, "KillProcess_Refresh")
        };
        Grid.SetColumn(searchBox, 0);
        Grid.SetColumn(refreshButton, 1);
        searchRow.Children.Add(searchBox);
        searchRow.Children.Add(refreshButton);

        var statusText = new TextBlock
        {
            Visibility = Visibility.Collapsed,
            TextWrapping = TextWrapping.Wrap
        };

        var confirmBar = new StackPanel
        {
            Spacing = 6,
            Visibility = Visibility.Collapsed
        };
        var confirmLabel = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var confirmButtons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6
        };
        var confirmYes = new Button
        {
            Content = localization.GetString(ToolsModule.ModuleId, "KillProcess_Confirm")
        };
        var confirmNo = new Button
        {
            Content = localization.GetString(ToolsModule.ModuleId, "KillProcess_Cancel")
        };
        confirmButtons.Children.Add(confirmYes);
        confirmButtons.Children.Add(confirmNo);
        confirmBar.Children.Add(confirmLabel);
        confirmBar.Children.Add(confirmButtons);

        var listPanel = new StackPanel { Spacing = 4 };
        var scrollViewer = new ScrollViewer
        {
            MaxHeight = 220,
            Content = listPanel
        };

        ProcessEntry? pendingTreeTarget = null;

        async Task ReloadAsync()
        {
            statusText.Visibility = Visibility.Collapsed;
            var items = await controller.SearchAsync(searchBox.Text);
            listPanel.Children.Clear();

            if (items.Count == 0)
            {
                listPanel.Children.Add(new TextBlock
                {
                    Text = localization.GetString(ToolsModule.ModuleId, "KillProcess_Empty"),
                    Opacity = 0.7
                });
                return;
            }

            foreach (var proc in items.Take(25))
            {
                var row = new Grid { ColumnSpacing = 6, Padding = new Thickness(0, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var label = new TextBlock
                {
                    Text = $"{proc.Name} ({proc.Id})",
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                Grid.SetColumn(label, 0);
                row.Children.Add(label);

                var actions = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 4
                };

                if (proc.IsProtected)
                {
                    actions.Children.Add(new TextBlock
                    {
                        Text = localization.GetString(ToolsModule.ModuleId, "KillProcess_Protected"),
                        Opacity = 0.6,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }
                else
                {
                    var killBtn = new Button
                    {
                        Content = localization.GetString(ToolsModule.ModuleId, "KillProcess_Kill"),
                        Padding = new Thickness(6, 2, 6, 2)
                    };
                    killBtn.Click += async (_, _) =>
                    {
                        var result = await controller.KillAsync(proc);
                        if (!result.Success && !string.IsNullOrWhiteSpace(result.ErrorMessage))
                        {
                            statusText.Text = result.ErrorMessage;
                            statusText.Visibility = Visibility.Visible;
                        }
                        await ReloadAsync();
                    };

                    var treeBtn = new Button
                    {
                        Content = localization.GetString(ToolsModule.ModuleId, "KillProcess_KillTree"),
                        Padding = new Thickness(6, 2, 6, 2)
                    };
                    treeBtn.Click += (_, _) =>
                    {
                        pendingTreeTarget = proc;
                        confirmLabel.Text = string.Format(
                            CultureInfo.CurrentCulture,
                            localization.GetString(ToolsModule.ModuleId, "KillProcess_KillTreeConfirm"),
                            proc.Name,
                            proc.Id);
                        confirmBar.Visibility = Visibility.Visible;
                    };

                    var restartBtn = new Button
                    {
                        Content = localization.GetString(ToolsModule.ModuleId, "KillProcess_Restart"),
                        Padding = new Thickness(6, 2, 6, 2)
                    };
                    restartBtn.Click += async (_, _) =>
                    {
                        var result = await controller.RestartAsync(proc);
                        if (!result.Success && !string.IsNullOrWhiteSpace(result.ErrorMessage))
                        {
                            statusText.Text = result.ErrorMessage;
                            statusText.Visibility = Visibility.Visible;
                        }
                        await ReloadAsync();
                    };

                    actions.Children.Add(killBtn);
                    actions.Children.Add(treeBtn);
                    actions.Children.Add(restartBtn);
                }

                Grid.SetColumn(actions, 1);
                row.Children.Add(actions);
                listPanel.Children.Add(row);
            }
        }

        confirmYes.Click += async (_, _) =>
        {
            confirmBar.Visibility = Visibility.Collapsed;
            if (pendingTreeTarget is not null)
            {
                var target = pendingTreeTarget;
                pendingTreeTarget = null;
                var result = await controller.KillTreeAsync(target);
                if (!result.Success && !string.IsNullOrWhiteSpace(result.ErrorMessage))
                {
                    statusText.Text = result.ErrorMessage;
                    statusText.Visibility = Visibility.Visible;
                }
                await ReloadAsync();
            }
        };

        confirmNo.Click += (_, _) =>
        {
            pendingTreeTarget = null;
            confirmBar.Visibility = Visibility.Collapsed;
        };

        searchBox.TextChanged += async (_, _) => await ReloadAsync();
        refreshButton.Click += async (_, _) => await ReloadAsync();

        container.Children.Add(header);
        container.Children.Add(searchRow);
        container.Children.Add(confirmBar);
        container.Children.Add(statusText);
        container.Children.Add(scrollViewer);

        _ = ReloadAsync();
        return container;
    }
}
