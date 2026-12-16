using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowsTools.Core.Localization;

namespace WindowsTools.Modules.Tools.Scratchpad;

/// <summary>
/// Builds the Scratchpad tray section UI.
/// </summary>
internal static class ScratchpadFlyoutBuilder
{
    public static UIElement Build(
        ScratchpadController controller,
        ScratchpadWindowService windowService,
        ILocalizationService localization)
    {
        ArgumentNullException.ThrowIfNull(controller);
        ArgumentNullException.ThrowIfNull(windowService);
        ArgumentNullException.ThrowIfNull(localization);

        var container = new StackPanel { Spacing = 8 };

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

        var notesPanel = new StackPanel { Spacing = 8 };
        var scrollViewer = new ScrollViewer
        {
            MaxHeight = 240,
            Content = notesPanel
        };

        async Task SafeExecuteAsync(Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                // A failed disk write must not crash the tray flyout; the next edit retries the save.
            }
        }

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
                notesPanel.Children.Add(CreateNoteRow(note, controller, windowService, localization, RefreshList, SafeExecuteAsync));
            }
        }

        addButton.Click += async (_, _) =>
        {
            var content = inputBox.Text.Trim();
            if (content.Length == 0)
            {
                return;
            }

            await SafeExecuteAsync(async () =>
            {
                await controller.AddNoteAsync(DeriveTitle(content), content);
                inputBox.Text = string.Empty;
                RefreshList();
            });
        };

        container.Children.Add(inputBox);
        container.Children.Add(addButton);
        container.Children.Add(scrollViewer);

        RefreshList();
        return container;
    }

    private static Border CreateNoteRow(
        ScratchpadNote note,
        ScratchpadController controller,
        ScratchpadWindowService windowService,
        ILocalizationService localization,
        Action refreshList,
        Func<Func<Task>, Task> safeExecuteAsync)
    {
        var card = new Border
        {
            Padding = new Thickness(8),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"]
        };

        var layout = new StackPanel { Spacing = 6 };

        var editor = new TextBox
        {
            Text = note.Content,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 40
        };

        // Every keystroke updates the in-memory note; the controller coalesces and persists snapshots.
        editor.TextChanged += async (_, _) =>
            await safeExecuteAsync(() => controller.UpdateContentAsync(note.Id, editor.Text));

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            HorizontalAlignment = HorizontalAlignment.Right
        };

        var pinButton = new Button
        {
            Content = localization.GetString(
                ToolsModule.ModuleId,
                note.IsPinned ? "Scratchpad_Unpin" : "Scratchpad_Pin"),
            Padding = new Thickness(6, 2, 6, 2)
        };
        pinButton.Click += async (_, _) =>
            await safeExecuteAsync(async () =>
            {
                await controller.TogglePinAsync(note.Id);
                refreshList();
            });

        var openButton = new Button
        {
            Content = localization.GetString(ToolsModule.ModuleId, "Scratchpad_OpenWindow"),
            Padding = new Thickness(6, 2, 6, 2)
        };
        openButton.Click += (_, _) => windowService.OpenNote(note);

        var deleteButton = new Button
        {
            Content = localization.GetString(ToolsModule.ModuleId, "Scratchpad_Delete"),
            Padding = new Thickness(6, 2, 6, 2)
        };
        deleteButton.Click += async (_, _) =>
            await safeExecuteAsync(async () =>
            {
                await controller.DeleteNoteAsync(note.Id);
                windowService.CloseNote(note.Id);
                refreshList();
            });

        actions.Children.Add(pinButton);
        actions.Children.Add(openButton);
        actions.Children.Add(deleteButton);

        layout.Children.Add(editor);
        layout.Children.Add(actions);
        card.Child = layout;
        return card;
    }

    private static string DeriveTitle(string content)
    {
        var firstLine = content
            .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault();

        return string.IsNullOrWhiteSpace(firstLine) ? content.Trim() : firstLine;
    }
}
