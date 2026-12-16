using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WindowsTools.Core.Hooks;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Modules;

namespace WindowsTools.Modules.Switcher;

/// <summary>
/// Platform backend for enumerating windows, activating a chosen window, and registering DWM thumbnails.
/// </summary>
public interface ISwitcherBackend
{
    /// <summary>Returns the current top-level windows in Z-order.</summary>
    IReadOnlyList<SwitcherWindowItem> EnumerateWindows();

    /// <summary>Brings <paramref name="hwnd"/> to the foreground.</summary>
    void ActivateWindow(nint hwnd);
}

/// <summary>
/// Custom Alt+Tab window switcher module with live preview support and search filtering.
/// </summary>
/// <remarks>
/// TODO: the system Alt+Tab is still shown as well. Swallowing Alt+Tab needs a synchronous
/// "handled" contract on the low-level keyboard hook in Core (IHookService only dispatches
/// asynchronously). That contract belongs to the Core owner and is not invented here.
/// </remarks>
/// <param name="hookService">Shared hook service used for keyboard events.</param>
/// <param name="backend">Window enumeration and activation backend.</param>
/// <param name="logger">Logger instance.</param>
/// <param name="localization">Optional localization service for UI strings.</param>
public sealed partial class SwitcherModule(
    IHookService hookService,
    ISwitcherBackend backend,
    ILogger<SwitcherModule> logger,
    ILocalizationService? localization = null) : IModule
{
    /// <summary>
    /// Stable module identifier, also used as the localization scope.
    /// </summary>
    public const string ModuleId = "switcher";

    // Virtual-key codes (winuser.h). Low-level keyboard hooks report the left/right-specific
    // codes (VK_LMENU/VK_RMENU, VK_LSHIFT/VK_RSHIFT), so the generic ones alone are not enough.
    private const int _vkTab = 0x09;
    private const int _vkShift = 0x10;
    private const int _vkMenu = 0x12;
    private const int _vkEscape = 0x1B;
    private const int _vkLShift = 0xA0;
    private const int _vkRShift = 0xA1;
    private const int _vkLMenu = 0xA4;
    private const int _vkRMenu = 0xA5;

    // Hook events arrive on the hook dispatch thread while the public API may be called from the UI
    // thread, so all session state is guarded by this lock.
    private readonly Lock _gate = new();
    private IDisposable? _keyboardSubscription;
    private bool _altDown;
    private bool _shiftDown;
    private IReadOnlyList<SwitcherWindowItem> _items = [];
    private int _selectedIndex;
    private bool _stringsRegistered;

    /// <inheritdoc />
    public string Id => ModuleId;

    /// <inheritdoc />
    public ModuleMetadata Metadata => new(
        GetString("Module_Name", "Window Switcher"),
        GetString("Module_Description", "Custom Alt+Tab window switcher with live previews and search."));

    /// <summary>
    /// Gets the currently active switcher items.
    /// </summary>
    public IReadOnlyList<SwitcherWindowItem> CurrentItems
    {
        get
        {
            lock (_gate)
            {
                return _items;
            }
        }
    }

    /// <summary>
    /// Gets the index of the currently highlighted window.
    /// </summary>
    public int SelectedIndex
    {
        get
        {
            lock (_gate)
            {
                return _selectedIndex;
            }
        }
    }

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken ct)
    {
        _keyboardSubscription = hookService.SubscribeKeyboard(OnKeyboardEvent);
        LogStarted(logger);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken ct)
    {
        _keyboardSubscription?.Dispose();
        _keyboardSubscription = null;
        lock (_gate)
        {
            _altDown = false;
            _shiftDown = false;
            _items = [];
            _selectedIndex = 0;
        }

        LogStopped(logger);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Refreshes the switcher list, optionally filtered by <paramref name="searchQuery"/>.
    /// </summary>
    public void RefreshItems(string? searchQuery = null)
    {
        var eligible = WindowFilter.FilterAltTabWindows(backend.EnumerateWindows());
        var items = WindowFilter.Search(eligible, searchQuery);
        lock (_gate)
        {
            _items = items;
            _selectedIndex = items.Count > 1 ? 1 : 0;
        }
    }

    /// <summary>
    /// Moves the selection forward or backward, wrapping around.
    /// </summary>
    public void MoveSelection(int step)
    {
        lock (_gate)
        {
            if (_items.Count == 0)
            {
                _selectedIndex = 0;
                return;
            }

            _selectedIndex = (((_selectedIndex + step) % _items.Count) + _items.Count) % _items.Count;
        }
    }

    /// <summary>
    /// Activates the currently selected window and clears the session.
    /// </summary>
    public void CommitSelection()
    {
        nint target = 0;
        lock (_gate)
        {
            if (_selectedIndex >= 0 && _selectedIndex < _items.Count)
            {
                target = _items[_selectedIndex].Hwnd;
            }

            _items = [];
            _selectedIndex = 0;
        }

        if (target != 0)
        {
            backend.ActivateWindow(target);
        }
    }

    /// <summary>
    /// Closes the switcher session without activating any window.
    /// </summary>
    public void CancelSelection()
    {
        lock (_gate)
        {
            _items = [];
            _selectedIndex = 0;
        }
    }

    private static bool IsAlt(int vk) => vk is _vkMenu or _vkLMenu or _vkRMenu;

    private static bool IsShift(int vk) => vk is _vkShift or _vkLShift or _vkRShift;

    internal void OnKeyboardEvent(KeyboardHookEvent args)
    {
        var vk = args.VirtualKey;
        bool altDown;
        bool shiftDown;
        bool hasSession;
        lock (_gate)
        {
            if (IsShift(vk))
            {
                _shiftDown = args.IsKeyDown;
                return;
            }

            if (IsAlt(vk))
            {
                var released = !args.IsKeyDown && _altDown;
                _altDown = args.IsKeyDown;
                if (!released)
                {
                    return;
                }
            }

            altDown = _altDown;
            shiftDown = _shiftDown;
            hasSession = _items.Count > 0;
        }

        if (IsAlt(vk))
        {
            // Alt released: activate the highlighted window.
            CommitSelection();
            return;
        }

        if (!args.IsKeyDown || !altDown)
        {
            return;
        }

        if (vk == _vkEscape)
        {
            CancelSelection();
        }
        else if (vk == _vkTab)
        {
            if (!hasSession)
            {
                RefreshItems();
                if (shiftDown)
                {
                    // Alt+Shift+Tab starts on the last window instead of the previous one.
                    MoveSelection(-2);
                }
            }
            else
            {
                MoveSelection(shiftDown ? -1 : 1);
            }
        }
    }

    private string GetString(string key, string fallback)
    {
        if (localization is null)
        {
            return fallback;
        }

        if (!_stringsRegistered)
        {
            localization.RegisterProvider(
                new ReswStringResourceProvider(ModuleId, typeof(SwitcherModule).Assembly, "WindowsTools.Modules.Switcher"));
            _stringsRegistered = true;
        }

        var value = localization.GetString(ModuleId, key);
        return string.Equals(value, key, StringComparison.Ordinal) ? fallback : value;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Switcher module started.")]
    private static partial void LogStarted(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Switcher module stopped.")]
    private static partial void LogStopped(ILogger logger);
}
