using System.Runtime.InteropServices;
using Microsoft.Win32;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace WindowsTools.Interop;

/// <summary>
/// Hosts a Win32 system tray icon, DPI/theme-aware icon rendering, and native context menu.
/// </summary>
public sealed unsafe class TrayIconHost : IDisposable
{
    private const uint _trayIconId = 1;
    private const uint _trayCallbackMessage = PInvoke.WM_APP + 1;
    private const uint _ninKeySelect = PInvoke.NIN_SELECT + 1;
    private const uint _menuIdSettings = 1001;
    private const uint _menuIdExit = 1002;

    private readonly string _windowClassName;
    private string _tooltip;
    private string _settingsLabel;
    private string _exitLabel;
    private readonly WNDPROC _wndProcDelegate;
    private readonly uint _taskbarCreatedMessage;
    private readonly uint _activateInstanceMessage;

    private HWND _hwnd;
    private DestroyIconSafeHandle? _currentIcon;
    private string? _badgeText;
    private bool _iconAdded;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="TrayIconHost"/> class and registers the tray icon.
    /// </summary>
    /// <param name="tooltip">Tooltip text displayed when hovering the tray icon.</param>
    /// <param name="settingsLabel">Localized text for the Settings menu item.</param>
    /// <param name="exitLabel">Localized text for the Exit menu item.</param>
    public TrayIconHost(string tooltip, string settingsLabel, string exitLabel)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tooltip);
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsLabel);
        ArgumentException.ThrowIfNullOrWhiteSpace(exitLabel);

        _tooltip = tooltip;
        _settingsLabel = settingsLabel;
        _exitLabel = exitLabel;
        _windowClassName = $"WindowsTools.TrayHost.{Guid.NewGuid():N}";
        _wndProcDelegate = WindowProc;
        _taskbarCreatedMessage = PInvoke.RegisterWindowMessage("TaskbarCreated");
        _activateInstanceMessage = PInvoke.RegisterWindowMessage(SingleInstanceGuard.ActivateMessageName);

        CreateMessageWindow();
        UpdateTrayIcon(add: true);
    }

    /// <summary>
    /// Occurs when the user activates the tray icon with a primary click.
    /// </summary>
    public event EventHandler<(int X, int Y)>? PrimaryClicked;

    /// <summary>
    /// Occurs when the user selects Settings from the tray context menu.
    /// </summary>
    public event EventHandler? SettingsClicked;

    /// <summary>
    /// Occurs when the user selects Exit from the tray context menu.
    /// </summary>
    public event EventHandler? ExitClicked;

    /// <summary>
    /// Occurs when a duplicate launch signals the primary instance to show its UI.
    /// </summary>
    public event EventHandler<(int X, int Y)>? SecondInstanceActivated;

    /// <summary>
    /// Updates the localized tray tooltip and context menu labels.
    /// </summary>
    public void UpdateLabels(string tooltip, string settingsLabel, string exitLabel)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tooltip);
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsLabel);
        ArgumentException.ThrowIfNullOrWhiteSpace(exitLabel);

        if (_disposed)
        {
            return;
        }

        _tooltip = tooltip;
        _settingsLabel = settingsLabel;
        _exitLabel = exitLabel;

        if (_iconAdded && !_hwnd.IsNull)
        {
            UpdateTrayIcon(add: false);
        }
    }

    /// <summary>
    /// Renders or clears a compact status badge over the system tray icon.
    /// </summary>
    public void SetBadgeText(string? badgeText)
    {
        var normalized = string.IsNullOrWhiteSpace(badgeText) ? null : badgeText.Trim();
        if (_disposed || string.Equals(_badgeText, normalized, StringComparison.Ordinal))
        {
            return;
        }

        _badgeText = normalized;
        if (_iconAdded && !_hwnd.IsNull)
        {
            UpdateTrayIcon(add: false);
        }
    }

    /// <summary>
    /// Gets the anchor point of the tray icon in physical screen pixels.
    /// </summary>
    public (int X, int Y) GetAnchorPoint()
    {
        var identifier = new NOTIFYICONIDENTIFIER
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONIDENTIFIER>(),
            hWnd = _hwnd,
            uID = _trayIconId
        };

        if (PInvoke.Shell_NotifyIconGetRect(in identifier, out var rect).Succeeded)
        {
            return ((rect.left + rect.right) / 2, (rect.top + rect.bottom) / 2);
        }

        return WindowPlacementInterop.GetCursorPosition();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_iconAdded && !_hwnd.IsNull)
        {
            var data = CreateNotifyIconData();
            PInvoke.Shell_NotifyIcon(NOTIFY_ICON_MESSAGE.NIM_DELETE, in data);
            _iconAdded = false;
        }

        if (_currentIcon is not null)
        {
            _currentIcon.Dispose();
            _currentIcon = null;
        }

        if (!_hwnd.IsNull)
        {
            PInvoke.DestroyWindow(_hwnd);
            _hwnd = default;
        }

        fixed (char* classNamePtr = _windowClassName)
        {
            PInvoke.UnregisterClass(classNamePtr, HINSTANCE.Null);
        }
    }

    private void CreateMessageWindow()
    {
        fixed (char* classNamePtr = _windowClassName)
        {
            var wndClass = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = _wndProcDelegate,
                lpszClassName = classNamePtr
            };

            if (PInvoke.RegisterClassEx(in wndClass) == 0)
            {
                throw new InvalidOperationException("Failed to register tray host window class.");
            }

            _hwnd = PInvoke.CreateWindowEx(
                0,
                classNamePtr,
                classNamePtr,
                WINDOW_STYLE.WS_OVERLAPPED,
                0,
                0,
                0,
                0,
                HWND.Null,
                HMENU.Null,
                HINSTANCE.Null,
                null);

            if (_hwnd.IsNull)
            {
                throw new InvalidOperationException("Failed to create tray host window.");
            }
        }
    }

    private void UpdateTrayIcon(bool add)
    {
        if (_hwnd.IsNull)
        {
            return;
        }

        var dpi = WindowPlacementInterop.GetWindowDpi(_hwnd);
        var size = Math.Max(16, PInvoke.GetSystemMetricsForDpi(SYSTEM_METRICS_INDEX.SM_CXSMICON, dpi));
        var isLightTaskbar = IsSystemUsingLightTheme();
        var newIcon = CreateAdaptiveTrayIcon(size, isLightTaskbar, _badgeText);

        var previousIcon = _currentIcon;
        _currentIcon = newIcon;

        var data = CreateNotifyIconData();
        data.uFlags = NOTIFY_ICON_DATA_FLAGS.NIF_MESSAGE | NOTIFY_ICON_DATA_FLAGS.NIF_ICON | NOTIFY_ICON_DATA_FLAGS.NIF_TIP;
        data.uCallbackMessage = _trayCallbackMessage;
        data.hIcon = (HICON)_currentIcon.DangerousGetHandle();
        data.szTip = _tooltip;

        var message = add || !_iconAdded
            ? NOTIFY_ICON_MESSAGE.NIM_ADD
            : NOTIFY_ICON_MESSAGE.NIM_MODIFY;

        if (PInvoke.Shell_NotifyIcon(message, in data))
        {
            _iconAdded = true;
        }

        previousIcon?.Dispose();
    }

    private NOTIFYICONDATAW CreateNotifyIconData() => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
        hWnd = _hwnd,
        uID = _trayIconId
    };

    private LRESULT WindowProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        if (msg == _taskbarCreatedMessage && _taskbarCreatedMessage != 0)
        {
            _iconAdded = false;
            UpdateTrayIcon(add: true);
            return new LRESULT(0);
        }

        if (msg == _activateInstanceMessage && _activateInstanceMessage != 0)
        {
            SecondInstanceActivated?.Invoke(this, GetAnchorPoint());
            return new LRESULT(0);
        }

        if (msg == PInvoke.WM_SETTINGCHANGE || msg == PInvoke.WM_DPICHANGED)
        {
            UpdateTrayIcon(add: false);
            return new LRESULT(0);
        }

        if (msg == _trayCallbackMessage)
        {
            var notification = (uint)(lParam.Value & 0xFFFF);
            switch (notification)
            {
                case PInvoke.WM_LBUTTONUP:
                case PInvoke.NIN_SELECT:
                case _ninKeySelect:
                    PrimaryClicked?.Invoke(this, GetAnchorPoint());
                    break;
                case PInvoke.WM_RBUTTONUP:
                case PInvoke.WM_CONTEXTMENU:
                    ShowContextMenu();
                    break;
            }

            return new LRESULT(0);
        }

        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private void ShowContextMenu()
    {
        using var menu = PInvoke.CreatePopupMenu_SafeHandle();
        if (menu.IsInvalid)
        {
            return;
        }

        PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING, _menuIdSettings, _settingsLabel);
        PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_SEPARATOR, 0, null);
        PInvoke.AppendMenu(menu, MENU_ITEM_FLAGS.MF_STRING, _menuIdExit, _exitLabel);

        var (x, y) = WindowPlacementInterop.GetCursorPosition();
        PInvoke.SetForegroundWindow(_hwnd);

        var selected = PInvoke.TrackPopupMenuEx(
            menu,
            (uint)(TRACK_POPUP_MENU_FLAGS.TPM_RETURNCMD | TRACK_POPUP_MENU_FLAGS.TPM_NONOTIFY | TRACK_POPUP_MENU_FLAGS.TPM_RIGHTBUTTON),
            x,
            y,
            _hwnd,
            null);

        PInvoke.PostMessage(_hwnd, PInvoke.WM_NULL, 0, 0);

        if ((uint)selected.Value == _menuIdSettings)
        {
            SettingsClicked?.Invoke(this, EventArgs.Empty);
        }
        else if ((uint)selected.Value == _menuIdExit)
        {
            ExitClicked?.Invoke(this, EventArgs.Empty);
        }
    }

    private static bool IsSystemUsingLightTheme()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        var value = key?.GetValue("SystemUsesLightTheme");
        return value is int intValue && intValue != 0;
    }

    private static DestroyIconSafeHandle CreateAdaptiveTrayIcon(int size, bool isLightTaskbar, string? badgeText = null)
    {
        var bmi = new BITMAPINFO
        {
            bmiHeader = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = size,
                biHeight = -size, // Top-down DIB
                biPlanes = 1,
                biBitCount = 32,
                biCompression = (uint)BI_COMPRESSION.BI_RGB
            }
        };

        void* bitsPtr = null;
        var screenDc = PInvoke.GetDC(HWND.Null);
        DeleteObjectHBITMAPSafeHandle colorBitmap;
        try
        {
            colorBitmap = PInvoke.CreateDIBSection(screenDc, &bmi, DIB_USAGE.DIB_RGB_COLORS, out bitsPtr, null, 0);
        }
        finally
        {
            _ = PInvoke.ReleaseDC(HWND.Null, screenDc);
        }

        using (colorBitmap)
        {
            if (colorBitmap.IsInvalid || bitsPtr is null)
            {
                throw new InvalidOperationException("Failed to create tray icon DIB section.");
            }

            var maskBitmap = PInvoke.CreateBitmap(size, size, 1, 1, null);
            try
            {
                RenderCommandSparkleGlyph((uint*)bitsPtr, size, isLightTaskbar);
                if (!string.IsNullOrEmpty(badgeText))
                {
                    RenderNumericBadge((uint*)bitsPtr, size, badgeText);
                }

                var iconInfo = new ICONINFO
                {
                    fIcon = true,
                    hbmColor = (HBITMAP)colorBitmap.DangerousGetHandle(),
                    hbmMask = maskBitmap
                };

                var icon = PInvoke.CreateIconIndirect(in iconInfo);
                if (icon.IsInvalid)
                {
                    icon.Dispose();
                    throw new InvalidOperationException("Failed to create tray HICON.");
                }

                return icon;
            }
            finally
            {
                if (!maskBitmap.IsNull)
                {
                    PInvoke.DeleteObject(maskBitmap);
                }
            }
        }
    }

    private static void RenderCommandSparkleGlyph(uint* pixels, int size, bool isLightTaskbar)
    {
        const uint fillArgb = 0xFF12131Au;
        uint rimArgb = isLightTaskbar ? 0xFF3F3F46u : 0xFF52525Bu;
        const uint chevronArgb = 0xFFF8FAFCu;
        const uint barArgb = 0xFF38BDF8u;
        const uint sparkleArgb = 0xFFF59E0Bu;

        var rimWidth = Math.Max(1.0 / size, 0.07);
        var chevronRadius = Math.Max(1.1 / size, 0.055);
        var barRadius = Math.Max(1.0 / size, 0.045);

        for (var y = 0; y < size; y++)
        {
            var ny = (y + 0.5) / size;
            for (var x = 0; x < size; x++)
            {
                var nx = (x + 0.5) / size;
                var boxSdf = SignedDistRoundedBox(nx - 0.5, ny - 0.5, 0.44, 0.44, 0.14);
                if (boxSdf > 0)
                {
                    pixels[(y * size) + x] = 0;
                    continue;
                }

                var argb = boxSdf >= -rimWidth ? rimArgb : fillArgb;

                var distChevron = Math.Min(
                    DistanceToSegment(nx, ny, 0.24, 0.41, 0.44, 0.54),
                    DistanceToSegment(nx, ny, 0.44, 0.54, 0.24, 0.67));
                var distBar = DistanceToSegment(nx, ny, 0.50, 0.66, 0.76, 0.66);

                var sdx = Math.Abs(nx - 0.72);
                var sdy = Math.Abs(ny - 0.29);
                var inSparkle = (sdx + sdy <= 0.105) ||
                    (sdx <= 0.032 && sdy <= 0.13) ||
                    (sdy <= 0.032 && sdx <= 0.13);

                if (distChevron <= chevronRadius)
                {
                    argb = chevronArgb;
                }
                else if (distBar <= barRadius)
                {
                    argb = barArgb;
                }
                else if (inSparkle)
                {
                    argb = sparkleArgb;
                }

                pixels[(y * size) + x] = argb;
            }
        }
    }

    private static double SignedDistRoundedBox(double px, double py, double bx, double by, double radius)
    {
        var dx = Math.Abs(px) - (bx - radius);
        var dy = Math.Abs(py) - (by - radius);
        var ox = Math.Max(dx, 0.0);
        var oy = Math.Max(dy, 0.0);
        return Math.Sqrt((ox * ox) + (oy * oy)) + Math.Min(Math.Max(dx, dy), 0.0) - radius;
    }

    private static double DistanceToSegment(double px, double py, double ax, double ay, double bx, double by)
    {
        var abx = bx - ax;
        var aby = by - ay;
        var lenSq = (abx * abx) + (aby * aby);
        var t = lenSq > 0 ? Math.Clamp((((px - ax) * abx) + ((py - ay) * aby)) / lenSq, 0.0, 1.0) : 0.0;
        var cx = ax + (t * abx);
        var cy = ay + (t * aby);
        var dx = px - cx;
        var dy = py - cy;
        return Math.Sqrt((dx * dx) + (dy * dy));
    }

    private static void RenderNumericBadge(uint* pixels, int size, string text)
    {
        var chars = text.Length > 3 ? text[..3] : text;
        var scale = Math.Max(1, size / 16);
        var glyphW = 3 * scale;
        var glyphH = 5 * scale;
        var pad = Math.Max(1, scale);
        var textW = (chars.Length * glyphW) + (Math.Max(0, chars.Length - 1) * scale);
        var pillW = Math.Min(size, textW + (pad * 2));
        var pillH = Math.Min(size, glyphH + (pad * 2));
        var ox = size - pillW;
        var oy = size - pillH;

        for (var y = oy; y < size; y++)
        {
            for (var x = ox; x < size; x++)
            {
                pixels[(y * size) + x] = 0xFF0F6CBDu;
            }
        }

        var cursorX = ox + pad;
        foreach (var ch in chars)
        {
            var mask = GetGlyph3x5(ch);
            for (var row = 0; row < 5; row++)
            {
                for (var col = 0; col < 3; col++)
                {
                    if ((mask & (1 << (14 - ((row * 3) + col)))) == 0)
                    {
                        continue;
                    }

                    for (var sy = 0; sy < scale; sy++)
                    {
                        for (var sx = 0; sx < scale; sx++)
                        {
                            var px = cursorX + (col * scale) + sx;
                            var py = oy + pad + (row * scale) + sy;
                            if (px < size && py < size)
                            {
                                pixels[(py * size) + px] = 0xFFFFFFFFu;
                            }
                        }
                    }
                }
            }

            cursorX += glyphW + scale;
        }
    }

    private static int GetGlyph3x5(char ch) => ch switch
    {
        '0' => 0b111_101_101_101_111,
        '1' => 0b010_110_010_010_111,
        '2' => 0b111_001_111_100_111,
        '3' => 0b111_001_111_001_111,
        '4' => 0b101_101_111_001_001,
        '5' => 0b111_100_111_001_111,
        '6' => 0b111_100_111_101_111,
        '7' => 0b111_001_001_010_010,
        '8' => 0b111_101_111_101_111,
        '9' => 0b111_101_111_001_111,
        '%' => 0b101_001_010_100_101,
        '.' => 0b000_000_000_000_010,
        '-' => 0b000_000_111_000_000,
        _ => 0b000_000_000_000_000
    };
}
