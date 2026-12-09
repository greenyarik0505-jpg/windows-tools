using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WindowsTools.Core.Hooks;
using WindowsTools.Core.Modules;

namespace WindowsTools.Modules.Switcher;

/// <summary>
/// Platform backend for enumerating windows, activating a chosen window, and registering DWM thumbnails.
/// </summary>
public interface ISwitcherBackend
{
    IReadOnlyList<SwitcherWindowItem> EnumerateWindows();
    void ActivateWindow(nint hwnd);
}

/// <summary>
/// Custom Alt+Tab window switcher module with live preview support and search filtering.
/// </summary>
public sealed class SwitcherModule(
    IHookService hookService,
    ISwitcherBackend backend,
    ILogger<SwitcherModule> logger) : IModule
{
    private const int VkTab = 0x09;
    private const int VkMenu = 0x12;

    private IDisposable? _keyboardSubscription;
    private bool _altDown;
    private IReadOnlyList<SwitcherWindowItem> _items = [];
    private int _selectedIndex;

    /// <inheritdoc />
    public string Id => "switcher";

    /// <inheritdoc />
    public ModuleMetadata Metadata { get; } = new(
        Id: "switcher",
        DisplayName: "Window Switcher",
        Description: "Custom Alt+Tab window switcher with live previews and search.");

    /// <summary>
    /// Gets the currently active switcher items.
    /// </summary>
    public IReadOnlyList<SwitcherWindowItem> CurrentItems => _items;

    /// <summary>
    /// Gets the index of the currently highlighted window.
    /// </summary>
    public int SelectedIndex => _selectedIndex;

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken ct)
    {
        _keyboardSubscription = hookService.SubscribeKeyboard(OnKeyboardEvent);
        logger.LogInformation("Switcher module started.");
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken ct)
    {
        _keyboardSubscription?.Dispose();
        _keyboardSubscription = null;
        _altDown = false;
        _items = [];
        _selectedIndex = 0;
        logger.LogInformation("Switcher module stopped.");
        return Task.CompletedTask;
    }

    /// <summary>
    /// Refreshes the switcher list, optionally filtered by <paramref name="searchQuery"/>.
    /// </summary>
    public void RefreshItems(string? searchQuery = null)
    {
        var eligible = WindowFilter.FilterAltTabWindows(backend.EnumerateWindows());
        _items = WindowFilter.Search(eligible, searchQuery);
        _selectedIndex = _items.Count > 1 ? 1 : 0;
    }

    /// <summary>
    /// Moves the selection forward or backward, wrapping around.
    /// </summary>
    public void MoveSelection(int step)
    {
        if (_items.Count == 0)
        {
            _selectedIndex = 0;
            return;
        }

        _selectedIndex = ((_selectedIndex + step) % _items.Count + _items.Count) % _items.Count;
    }

    /// <summary>
    /// Activates the currently selected window and clears the session.
    /// </summary>
    public void CommitSelection()
    {
        if (_items.Count > 0 && _selectedIndex >= 0 && _selectedIndex < _items.Count)
        {
            backend.ActivateWindow(_items[_selectedIndex].Hwnd);
        }

        _items = [];
        _selectedIndex = 0;
    }

    private void OnKeyboardEvent(KeyboardHookEventArgs args)
    {
        if (args.VirtualKey == VkMenu)
        {
            if (!args.IsKeyDown && _altDown)
            {
                _altDown = false;
                CommitSelection();
            }
            else if (args.IsKeyDown)
            {
                _altDown = true;
            }

            return;
        }

        if (args.VirtualKey == VkTab && args.IsKeyDown && _altDown)
        {
            if (_items.Count == 0)
            {
                RefreshItems();
            }
            else
            {
                MoveSelection(1);
            }
        }
    }
}
