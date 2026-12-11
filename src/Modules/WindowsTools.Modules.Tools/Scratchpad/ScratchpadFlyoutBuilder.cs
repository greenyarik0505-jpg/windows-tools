using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowsTools.Core.Localization;

namespace WindowsTools.Modules.Tools.Scratchpad;

/// <summary>
/// Builds the Scratchpad section UI for the Tools tray flyout.
/// </summary>
internal static class ScratchpadFlyoutBuilder
{
    public static UIElement Build(ScratchpadController controller, ILocalizationService localization)
    {
        var container = new StackPanel { Spacing = 8 };

        var header = new TextBlock
        {
            Text = localization.GetString(ToolsModule.ModuleId, "Scratchpad_Title"),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
        };

        var inputBox = new TextBox
        {
            PlaceholderText = localization.GetString(ToolsModule.ModuleId, "Scratchpad_Placeholder"),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 60
        };

        var addButton = new Button
        {
            Content = localization.GetString(ToolsModule.ModuleId, "Scratchpad_Add"),
            HorizontalAlignment = HorizontalAlignment.Right
        };

        var notesPanel = new StackPanel { Spacing = 6 };
        var scrollViewer = new ScrollViewer
        {
            MaxHeight = 180,
            Content = notesPanel
        };

        void RefreshList()
        {
            notesPanel.Children.Clear();
            var notes = controller.Notes;
            if (notes.Count == 0)
            {
                notesPanel.Children.Add(new TextBlock
                {
                    Text = localization.GetString(ToolsModule.ModuleId, "Scratchpad_Empty"),
                    Opacity = 0.7
                });
                return;
            }

            foreach (var note in notes)
            {
                var row = new Grid { ColumnSpacing = 6 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var text = new TextBlock
                {
                    Text = note.Content,
                    TextWrapping = TextWrapping.Wrap,
                    MaxLines = 3,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(text, 0);
                row.Children.Add(text);

                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
                var pinBtn = new Button
                {
                    Content = localization.GetString(
                        ToolsModule.ModuleId,
                        note.IsPinned ? "Scratchpad_Unpin" : "Scratchpad_Pin"),
                    Padding = new Thickness(6, 2, 6, 2)
                };
                pinBtn.Click += async (_, _) =>
                {
                    await controller.TogglePinAsync(note.Id);
                    RefreshList();
                };

                var deleteBtn = new Button
                {
                    Content = localization.GetString(ToolsModule.ModuleId, "Scratchpad_Delete"),
                    Padding = new Thickness(6, 2, 6, 2)
                };
                deleteBtn.Click += async (_, _) =>
                {
                    await controller.DeleteNoteAsync(note.Id);
                    RefreshList();
                };

                actions.Children.Add(pinBtn);
                actions.Children.Add(deleteBtn);
                Grid.SetColumn(actions, 1);
                row.Children.Add(actions);

                notesPanel.Children.Add(row);
            }
        }

        addButton.Click += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(inputBox.Text))
            {
                return;
            }

            await controller.AddNoteAsync("Note", inputBox.Text.Trim());
            inputBox.Text = string.Empty;
            RefreshList();
        };

        container.Children.Add(header);
        container.Children.Add(inputBox);
        container.Children.Add(addButton);
        container.Children.Add(scrollViewer);

        RefreshList();
        return container;
    }
}
