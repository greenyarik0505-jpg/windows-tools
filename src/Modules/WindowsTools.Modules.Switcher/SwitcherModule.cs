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
    /// <summary>
    /// Enumerates all top-level windows eligible for the switcher.
    /// </summary>
    IReadOnlyList<SwitcherWindowItem> EnumerateWindows();

    /// <summary>
    /// Activates (brings to foreground) the window with the given handle.
    /// </summary>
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
    private const int VkBack = 0x08;
    private const int VkReturn = 0x0D;
    private const int VkSpace = 0x20;

    private static readonly Action<ILogger, Exception?> _startedLog =
        LoggerMessage.Define(
            LogLevel.Information,
            EventIds.SwitcherStarted,
            "Switcher module started.");

    private static readonly Action<ILogger, Exception?> _stoppedLog =
        LoggerMessage.Define(
            LogLevel.Information,
            EventIds.SwitcherStopped,
            "Switcher module stopped.");

    private IDisposable? _keyboardSubscription;
    private bool _altDown;
    private string _searchQuery = "";
    private IReadOnlyList<SwitcherWindowItem> _items = [];
    private int _selectedIndex;
    private ProcessIconService? _iconService;

    /// <inheritdoc />
    public string Id => "switcher";

    /// <inheritdoc />
    public ModuleMetadata Metadata { get; } = new(
        Name: "switcher",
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
        _startedLog(logger, null);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Attaches the built service provider so the module can resolve registered services during lifecycle calls.
    /// </summary>
    public void AttachServices(IServiceProvider services)
    {
        _iconService = new ProcessIconService();
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken ct)
    {
        _keyboardSubscription?.Dispose();
        _keyboardSubscription = null;
        _altDown = false;
        _items = [];
        _selectedIndex = 0;
        _searchQuery = "";
        _stoppedLog(logger, null);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Refreshes the switcher list, optionally filtered by <paramref name="searchQuery"/>.
    /// </summary>
    public void RefreshItems(string? searchQuery = null)
    {
        var eligible = WindowFilter.FilterAltTabWindows(backend.EnumerateWindows());
        _items = WindowFilter.Search(eligible, searchQuery);

        if (_iconService is not null)
        {
            var itemsWithIcons = new List<SwitcherWindowItem>(_items.Count);
            foreach (var item in _items)
            {
                var iconData = _iconService.GetProcessIcon(item.ProcessName);
                itemsWithIcons.Add(item with { IconData = iconData });
            }

            _items = itemsWithIcons;
        }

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
        _searchQuery = "";
    }

    private void OnKeyboardEvent(KeyboardHookEvent args)
    {
        if (args.VirtualKey == VkMenu)
        {
            if (!args.IsKeyDown && _altDown)
            {
                _altDown = false;
                _searchQuery = "";
                CommitSelection();
            }
            else if (args.IsKeyDown)
            {
                _altDown = true;
            }

            return;
        }

        if (_altDown && args.IsKeyDown && HandleTextInput(args))
        {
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

    /// <summary>
    /// Maps a virtual key code to a character for search input.
    /// </summary>
    private static char? VirtualKeyToChar(int vk)
    {
        if (vk >= 0x30 && vk <= 0x39)
        {
            return (char)('0' + (vk - 0x30));
        }

        if (vk >= 0x41 && vk <= 0x5A)
        {
            return (char)('A' + (vk - 0x41));
        }

        if (vk == VkSpace)
        {
            return ' ';
        }

        return null;
    }

    /// <summary>
    /// Handles text input while Alt is held: builds the search query,
    /// supports backspace and enter to activate the first result.
    /// </summary>
    private bool HandleTextInput(KeyboardHookEvent args)
    {
        if (args.VirtualKey == VkBack)
        {
            if (_searchQuery.Length > 0)
            {
                _searchQuery = _searchQuery[..^1];
                RefreshItems(_searchQuery);
            }
            return true;
        }

        if (args.VirtualKey == VkReturn)
        {
            if (_items.Count > 0)
            {
                backend.ActivateWindow(_items[0].Hwnd);
                _items = [];
                _selectedIndex = 0;
                _searchQuery = "";
            }
            return true;
        }

        var ch = VirtualKeyToChar(args.VirtualKey);
        if (ch is not null)
        {
            _searchQuery += ch.Value;
            RefreshItems(_searchQuery);
            return true;
        }

        return false;
    }

    private static class EventIds
    {
        public const int SwitcherStarted = 1;
        public const int SwitcherStopped = 2;
    }
}
