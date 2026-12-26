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

    /// <summary>
    /// Closes the window with the given handle (sends WM_CLOSE).
    /// </summary>
    void CloseWindow(nint hwnd);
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
    private const int VkShift = 0x10;
    private const int VkBack = 0x08;
    private const int VkReturn = 0x0D;
    private const int VkSpace = 0x20;
    private const int VkG = 0x47;
    private const int VkW = 0x57;

    private const uint EventObjectDestroy = 0x8001;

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
    private IDisposable? _winEventSubscription;
    private bool _altDown;
    private bool _shiftDown;
    private string _searchQuery = "";
    private bool _isGrouped;
    private string? _expandedProcessName;
    private IReadOnlyList<SwitcherWindowItem> _items = [];
    private IReadOnlyList<AppWindowGroup> _groups = [];
    private int _selectedIndex;
    private ProcessIconService? _iconService;
    private RecentlyClosedService? _recentlyClosedService;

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
    /// Gets the currently active window groups when grouping is enabled.
    /// </summary>
    public IReadOnlyList<AppWindowGroup> CurrentGroups => _groups;

    /// <summary>
    /// Gets whether window grouping is currently enabled.
    /// </summary>
    public bool IsGrouped => _isGrouped;

    /// <summary>
    /// Gets the process name of the currently expanded group, or null if no group is expanded.
    /// </summary>
    public string? ExpandedProcessName => _expandedProcessName;

    /// <summary>
    /// Gets the recently closed windows service.
    /// </summary>
    public IRecentlyClosedService? RecentlyClosedService => _recentlyClosedService;

    /// <summary>
    /// Gets the index of the currently highlighted window or group.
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
        _winEventSubscription = hookService.SubscribeWinEvent(OnWinEvent);
        _startedLog(logger, null);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Attaches the built service provider so the module can resolve registered services during lifecycle calls.
    /// </summary>
    public void AttachServices(IServiceProvider services)
    {
        _iconService = new ProcessIconService();
        _recentlyClosedService = new RecentlyClosedService();
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken ct)
    {
        _keyboardSubscription?.Dispose();
        _keyboardSubscription = null;
        _winEventSubscription?.Dispose();
        _winEventSubscription = null;
        _altDown = false;
        _shiftDown = false;
        _items = [];
        _groups = [];
        _selectedIndex = 0;
        _searchQuery = "";
        _isGrouped = false;
        _expandedProcessName = null;
        _stoppedLog(logger, null);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Refreshes the switcher list, optionally filtered by <paramref name="searchQuery"/>.
    /// </summary>
    public void RefreshItems(string? searchQuery = null)
    {
        var eligible = WindowFilter.FilterAltTabWindows(backend.EnumerateWindows());
        var filtered = WindowFilter.Search(eligible, searchQuery);

        if (_isGrouped && string.IsNullOrEmpty(_expandedProcessName))
        {
            _groups = SwitcherGrouping.GroupByApp(filtered);
            _items = _groups
                .Select(g => g.Windows.Count > 0 ? g.Windows[^1] : null)
                .Where(w => w is not null)
                .Cast<SwitcherWindowItem>()
                .ToList();
        }
        else if (_isGrouped && _expandedProcessName is not null)
        {
            _groups = [];
            _items = SwitcherGrouping.FilterByProcess(filtered, _expandedProcessName);
        }
        else
        {
            _groups = [];
            _items = filtered;
        }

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
    /// Activates the currently selected window or group and clears the session.
    /// </summary>
    public void CommitSelection()
    {
        if (_items.Count > 0 && _selectedIndex >= 0 && _selectedIndex < _items.Count)
        {
            backend.ActivateWindow(_items[_selectedIndex].Hwnd);
        }

        _items = [];
        _groups = [];
        _selectedIndex = 0;
        _searchQuery = "";
        _isGrouped = false;
        _expandedProcessName = null;
    }

    /// <summary>
    /// Toggles window grouping on or off.
    /// </summary>
    public void ToggleGrouping()
    {
        _isGrouped = !_isGrouped;
        _expandedProcessName = null;
        RefreshItems(_searchQuery);
    }

    /// <summary>
    /// Expands a group to show individual windows of the given process.
    /// </summary>
    /// <param name="processName">The process name of the group to expand.</param>
    public void ExpandGroup(string processName)
    {
        if (!_isGrouped)
        {
            return;
        }

        _expandedProcessName = processName;
        RefreshItems(_searchQuery);
    }

    /// <summary>
    /// Collapses an expanded group back to the grouped view.
    /// </summary>
    public void CollapseGroup()
    {
        _expandedProcessName = null;
        RefreshItems(_searchQuery);
    }

    /// <summary>
    /// Closes the currently selected window (sends WM_CLOSE).
    /// </summary>
    public bool CloseSelectedWindow()
    {
        if (_items.Count == 0 || _selectedIndex < 0 || _selectedIndex >= _items.Count)
        {
            return false;
        }

        var hwnd = _items[_selectedIndex].Hwnd;
        backend.CloseWindow(hwnd);

        // Remove the closed window from the list
        var newItems = _items.Where((_, i) => i != _selectedIndex).ToList();
        _items = newItems;

        if (_items.Count == 0)
        {
            _selectedIndex = 0;
        }
        else
        {
            _selectedIndex = Math.Clamp(_selectedIndex, 0, _items.Count - 1);
        }

        return true;
    }

    /// <summary>
    /// Restores a recently closed window by index.
    /// </summary>
    /// <param name="index">Zero-based index from <see cref="IRecentlyClosedService.GetRecent"/>.</param>
    /// <returns><see langword="true"/> if the window was restored.</returns>
    public bool RestoreRecentlyClosed(int index)
    {
        if (_recentlyClosedService is null || !_recentlyClosedService.CanRestore(index))
        {
            return false;
        }

        var hwnd = _recentlyClosedService.GetHwnd(index);
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        backend.ActivateWindow(hwnd);
        return true;
    }

    private void OnWinEvent(WinEventHookEvent args)
    {
        if (args.EventType != EventObjectDestroy)
        {
            return;
        }

        if (_recentlyClosedService is null)
        {
            return;
        }

        // We don't have title/process info from the WinEvent, so record with empty values.
        // The process ID cannot be obtained from the WinEvent alone without additional Win32 calls.
        _recentlyClosedService.Add(args.Hwnd, "", "", 0);
    }

    private void OnKeyboardEvent(KeyboardHookEvent args)
    {
        if (args.VirtualKey == VkShift)
        {
            _shiftDown = args.IsKeyDown;
            return;
        }

        if (args.VirtualKey == VkMenu)
        {
            if (!args.IsKeyDown && _altDown)
            {
                _altDown = false;
                _shiftDown = false;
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

        if (_altDown && _shiftDown && args.VirtualKey == VkTab && args.IsKeyDown)
        {
            ShowRecentlyClosed();
            return;
        }

        if (_altDown && args.VirtualKey == VkW && args.IsKeyDown)
        {
            CloseSelectedWindow();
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
    /// Shows the list of recently closed windows (Shift+Alt+Tab).
    /// </summary>
    private void ShowRecentlyClosed()
    {
        if (_recentlyClosedService is null)
        {
            return;
        }

        var recent = _recentlyClosedService.GetRecent();
        var restorable = recent
            .Select((w, i) => new { Window = w, Index = i, CanRestore = _recentlyClosedService.CanRestore(i) })
            .Where(x => x.CanRestore)
            .ToList();

        if (restorable.Count == 0)
        {
            return;
        }

        // Restore the most recently closed restorable window
        var first = restorable[0];
        backend.ActivateWindow(_recentlyClosedService.GetHwnd(first.Index));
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
                _groups = [];
                _selectedIndex = 0;
                _searchQuery = "";
                _isGrouped = false;
                _expandedProcessName = null;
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
