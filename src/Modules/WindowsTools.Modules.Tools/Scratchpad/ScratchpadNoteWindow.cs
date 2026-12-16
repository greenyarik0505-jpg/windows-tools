using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;
using WindowsTools.Core.Localization;

namespace WindowsTools.Modules.Tools.Scratchpad;

/// <summary>
/// Floating always-on-top editor for a single scratchpad note.
/// </summary>
internal sealed class ScratchpadNoteWindow : Window
{
    private readonly string _noteId;
    private readonly ScratchpadController _controller;
    private readonly Action<string, ScratchpadNoteWindow> _onClosed;
    private int _closed;

    public ScratchpadNoteWindow(
        ScratchpadNote note,
        ScratchpadController controller,
        ILocalizationService localization,
        Action<string, ScratchpadNoteWindow> onClosed)
    {
        ArgumentNullException.ThrowIfNull(note);
        ArgumentNullException.ThrowIfNull(controller);
        ArgumentNullException.ThrowIfNull(localization);
        ArgumentNullException.ThrowIfNull(onClosed);

        _noteId = note.Id;
        _controller = controller;
        _onClosed = onClosed;

        Title = note.Title.Length > 80 ? note.Title[..80] : note.Title;
        AppWindow.Resize(new SizeInt32(360, 280));

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = true;
        }

        var layout = new Grid
        {
            Padding = new Thickness(12),
            RowSpacing = 8
        };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var alwaysOnTopToggle = new ToggleSwitch
        {
            Header = localization.GetString(ToolsModule.ModuleId, "Scratchpad_AlwaysOnTop"),
            IsOn = true,
            MinWidth = 0
        };
        alwaysOnTopToggle.Toggled += (_, _) =>
        {
            if (AppWindow.Presenter is OverlappedPresenter activePresenter)
            {
                activePresenter.IsAlwaysOnTop = alwaysOnTopToggle.IsOn;
            }
        };
        layout.Children.Add(alwaysOnTopToggle);

        var editor = new TextBox
        {
            Text = note.Content,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        ScrollViewer.SetVerticalScrollBarVisibility(editor, ScrollBarVisibility.Auto);
        Grid.SetRow(editor, 1);
        layout.Children.Add(editor);

        editor.TextChanged += async (_, _) =>
        {
            try
            {
                await _controller.UpdateContentAsync(_noteId, editor.Text);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                // Keep the window usable when the settings file is temporarily unavailable.
            }
        };

        Closed += OnWindowClosed;
        Content = layout;
    }

    /// <summary>
    /// Closes the window on the UI thread.
    /// </summary>
    public void Shutdown()
    {
        if (DispatcherQueue.HasThreadAccess)
        {
            ShutdownCore();
            return;
        }

        DispatcherQueue.TryEnqueue(ShutdownCore);
    }

    private void ShutdownCore()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }

        Closed -= OnWindowClosed;
        Close();
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }

        Closed -= OnWindowClosed;
        _onClosed(_noteId, this);
    }
}
