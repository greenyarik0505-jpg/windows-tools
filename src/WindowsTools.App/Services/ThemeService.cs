using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;
using WindowsTools.Core.Settings;
using WindowsTools.Core.Theming;

namespace WindowsTools.App.Services;

/// <summary>
/// Supported application color themes.
/// </summary>
public enum AppTheme
{
    /// <summary>
    /// Follow the Windows light or dark mode setting.
    /// </summary>
    System = 0,

    /// <summary>
    /// Always use the light theme.
    /// </summary>
    Light = 1,

    /// <summary>
    /// Always use the dark theme.
    /// </summary>
    Dark = 2
}

/// <summary>
/// Persisted theme preference stored under the <c>theme</c> settings section.
/// </summary>
public sealed class ThemeSettings
{
    /// <summary>
    /// Gets or sets the schema version of the settings payload.
    /// </summary>
    public int SchemaVersion { get; set; } = 1;

    /// <summary>
    /// Gets or sets the selected application theme.
    /// </summary>
    public AppTheme Theme { get; set; } = AppTheme.System;
}

/// <summary>
/// Manages application theme persistence, live system theme updates, and window chrome styling.
/// </summary>
public sealed class ThemeService : IAppThemeProvider, IDisposable
{
    internal const string SettingsSectionId = "theme";

    private readonly ISettingsStore _settingsStore;
    private readonly UISettings _uiSettings = new();
    private readonly AccessibilitySettings _accessibilitySettings = new();
    private readonly List<WeakReference<Window>> _windows = [];

    private AppTheme _currentTheme = AppTheme.System;

    /// <summary>
    /// Initializes a new instance of the <see cref="ThemeService"/> class.
    /// </summary>
    /// <param name="settingsStore">Settings store for persisting theme preference.</param>
    public ThemeService(ISettingsStore settingsStore)
    {
        ArgumentNullException.ThrowIfNull(settingsStore);
        _settingsStore = settingsStore;

        _uiSettings.ColorValuesChanged += OnSystemColorValuesChanged;

        // AccessibilitySettings.HighContrastChanged throws COMException (0x80070490) in unpackaged WinUI 3 apps without a CoreWindow.
        try
        {
            _accessibilitySettings.HighContrastChanged += OnHighContrastChanged;
        }
        catch (COMException)
        {
        }
    }

    /// <summary>
    /// Occurs when the effective theme or system high-contrast state changes.
    /// </summary>
    public event EventHandler? ThemeChanged;

    /// <summary>
    /// Gets whether dark mode is currently active.
    /// </summary>
    public bool IsDarkTheme => ResolveElementTheme() == ElementTheme.Dark;

    /// <summary>
    /// Gets the configured theme preference.
    /// </summary>
    public AppTheme CurrentTheme => _currentTheme;

    /// <summary>
    /// Gets whether Windows high-contrast mode is currently enabled.
    /// </summary>
    public bool IsHighContrast
    {
        get
        {
            try
            {
                return _accessibilitySettings.HighContrast;
            }
            catch (COMException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Loads the persisted theme preference.
    /// </summary>
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        var settings = await _settingsStore
            .LoadAsync(SettingsSectionId, new ThemeSettings(), ct)
            .ConfigureAwait(false);

        _currentTheme = settings.Theme;
    }

    /// <summary>
    /// Updates and persists the selected theme, applying it to all registered windows.
    /// </summary>
    public async Task SetThemeAsync(AppTheme theme, CancellationToken ct = default)
    {
        _currentTheme = theme;
        await _settingsStore
            .SaveAsync(SettingsSectionId, new ThemeSettings { Theme = theme }, ct)
            .ConfigureAwait(false);

        ApplyToRegisteredWindows();
        ThemeChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Registers a window for automatic theme, title bar, and backdrop updates.
    /// </summary>
    public void RegisterWindow(Window window, bool useAcrylicBackdrop = false)
    {
        ArgumentNullException.ThrowIfNull(window);
        _windows.Add(new WeakReference<Window>(window));
        ApplyToWindow(window, useAcrylicBackdrop);
    }

    /// <summary>
    /// Resolves the effective <see cref="ElementTheme"/> for XAML roots.
    /// </summary>
    public ElementTheme ResolveElementTheme()
    {
        if (IsHighContrast)
        {
            return ElementTheme.Default;
        }

        return _currentTheme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => IsSystemDarkMode() ? ElementTheme.Dark : ElementTheme.Light
        };
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _uiSettings.ColorValuesChanged -= OnSystemColorValuesChanged;

        try
        {
            _accessibilitySettings.HighContrastChanged -= OnHighContrastChanged;
        }
        catch (COMException)
        {
        }
    }

    private void OnSystemColorValuesChanged(UISettings sender, object args)
    {
        if (_currentTheme == AppTheme.System || IsHighContrast)
        {
            ApplyToRegisteredWindows();
            ThemeChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnHighContrastChanged(AccessibilitySettings sender, object args)
    {
        ApplyToRegisteredWindows();
        ThemeChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ApplyToRegisteredWindows()
    {
        for (var i = _windows.Count - 1; i >= 0; i--)
        {
            if (!_windows[i].TryGetTarget(out var window))
            {
                _windows.RemoveAt(i);
                continue;
            }

            var useAcrylic = window is TrayFlyoutWindow;
            window.DispatcherQueue.TryEnqueue(() => ApplyToWindow(window, useAcrylic));
        }
    }

    private void ApplyToWindow(Window window, bool useAcrylicBackdrop)
    {
        var elementTheme = ResolveElementTheme();
        if (window.Content is FrameworkElement root)
        {
            root.RequestedTheme = elementTheme;
        }

        if (IsHighContrast)
        {
            window.SystemBackdrop = null;
        }
        else
        {
            window.SystemBackdrop = useAcrylicBackdrop
                ? new DesktopAcrylicBackdrop()
                : new MicaBackdrop
                {
                    Kind = elementTheme == ElementTheme.Dark ? MicaKind.BaseAlt : MicaKind.Base
                };
        }

        if (AppWindowTitleBar.IsCustomizationSupported() && window.AppWindow?.TitleBar is { } titleBar)
        {
            var isDark = elementTheme == ElementTheme.Dark;
            var barBg = isDark ? Color.FromArgb(255, 7, 10, 16) : Color.FromArgb(255, 244, 242, 237);
            var fg = isDark ? Colors.White : Colors.Black;
            var inactiveFg = isDark ? Color.FromArgb(255, 160, 160, 160) : Color.FromArgb(255, 110, 110, 110);

            titleBar.BackgroundColor = barBg;
            titleBar.InactiveBackgroundColor = barBg;
            titleBar.ForegroundColor = fg;
            titleBar.InactiveForegroundColor = inactiveFg;
            // Windows that draw their own title bar let the Mica backdrop show behind the caption buttons.
            var buttonBg = window.ExtendsContentIntoTitleBar ? Colors.Transparent : barBg;
            titleBar.ButtonBackgroundColor = buttonBg;
            titleBar.ButtonInactiveBackgroundColor = buttonBg;
            titleBar.ButtonForegroundColor = fg;
            titleBar.ButtonInactiveForegroundColor = inactiveFg;
            titleBar.ButtonHoverForegroundColor = fg;
            titleBar.ButtonHoverBackgroundColor = isDark
                ? Color.FromArgb(24, 255, 255, 255)
                : Color.FromArgb(16, 0, 0, 0);
        }
    }

    private bool IsSystemDarkMode()
    {
        var foreground = _uiSettings.GetColorValue(UIColorType.Foreground);
        var luminance = (0.299 * foreground.R) + (0.587 * foreground.G) + (0.114 * foreground.B);
        return luminance > 128;
    }
}
