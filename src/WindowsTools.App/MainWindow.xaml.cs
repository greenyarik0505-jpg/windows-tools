using System.Reflection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;
using WindowsTools.App.Services;
using WindowsTools.App.Styles;
using WindowsTools.Core.Hotkeys;
using WindowsTools.Core.Installing;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Modules;
using WindowsTools.Core.Startup;
using WindowsTools.Interop;
using WinRT.Interop;

namespace WindowsTools.App;

/// <summary>
/// Settings window opened from the tray: General, Modules and About pages.
/// </summary>
public sealed partial class MainWindow : Window
{
    private const int _defaultWidth = 960;
    private const int _defaultHeight = 680;
    private const double _pageEntranceOffset = 28;
    private const double _cardEntranceOffset = 16;

    private readonly ILocalizationService _localizationService;

    /// <summary>
    /// Initializes a new instance of the <see cref="MainWindow"/> class.
    /// </summary>
    /// <param name="localizationService">Localization service managing UI language.</param>
    /// <param name="themeService">Theme service managing light/dark/system appearance.</param>
    /// <param name="autostartService">Service that turns start-with-Windows on and off.</param>
    /// <param name="moduleManager">Manager that starts and stops modules.</param>
    /// <param name="hotkeyService">Service used by the shortcut test field.</param>
    /// <param name="updateCoordinator">Coordinator handling app update checks and installation.</param>
    /// <param name="logger">Logger for settings window failures.</param>
    /// <param name="installerService">Optional per-user installer and uninstaller service.</param>
    /// <param name="shutdownAppAsync">Optional shutdown callback invoked after interactive uninstallation.</param>
    public MainWindow(
        ILocalizationService localizationService,
        ThemeService themeService,
        IAutostartService autostartService,
        IModuleManager moduleManager,
        IHotkeyService hotkeyService,
        AppUpdateCoordinator updateCoordinator,
        ILogger<MainWindow> logger,
        AppInstallerService? installerService = null,
        Func<Task>? shutdownAppAsync = null)
    {
        ArgumentNullException.ThrowIfNull(localizationService);
        ArgumentNullException.ThrowIfNull(themeService);
        ArgumentNullException.ThrowIfNull(autostartService);
        ArgumentNullException.ThrowIfNull(moduleManager);
        ArgumentNullException.ThrowIfNull(hotkeyService);
        ArgumentNullException.ThrowIfNull(updateCoordinator);
        ArgumentNullException.ThrowIfNull(logger);
        _localizationService = localizationService;

        InitializeComponent();

        // Must happen before RegisterWindow: the theme service keeps caption buttons transparent for extended title bars.
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        if (AppWindow is not null)
        {
            AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "WindowsTools.ico");
            if (File.Exists(iconPath))
            {
                AppWindow.SetIcon(iconPath);
            }
        }

        themeService.RegisterWindow(this, useAcrylicBackdrop: false);
        ResizeForCurrentDpi();
        _ = WindowPlacementInterop.SetRoundedCorners(WindowNative.GetWindowHandle(this));

        GeneralView.Initialize(localizationService, themeService, autostartService, hotkeyService);
        ModulesView.Initialize(moduleManager, logger);
        AboutView.Initialize(logger, updateCoordinator, installerService, shutdownAppAsync);
        AppVersionBadge.Text = FormatBadgeVersion();
        ApplyLocalizedStrings();
        Navigation.SelectedItem = GeneralNavItem;

        _localizationService.LanguageChanged += OnLanguageChanged;
        Activated += OnWindowActivated;
        Closed += OnWindowClosed;
    }

    /// <summary>
    /// Shows the "Modules" page, for example when the user opens settings from a module.
    /// </summary>
    public void ShowModulesPage() => Navigation.SelectedItem = ModulesNavItem;

    private static string FormatBadgeVersion()
    {
        var info = typeof(MainWindow).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var clean = info?.Split('+')[0];
        if (string.IsNullOrWhiteSpace(clean))
        {
            clean = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "0.3.0";
        }

        return $"v{clean}";
    }

    private void ApplyLocalizedStrings()
    {
        var title = AppStrings.Get("SettingsPlaceholder_Title", "WindowsTools Settings");
        Title = title;
        AppTitleText.Text = title;
        if (AppWindow is not null)
        {
            AppWindow.Title = title;
        }

        GeneralNavItem.Content = AppStrings.Get("Settings_General_Title", "General");
        ModulesNavItem.Content = AppStrings.Get("Settings_Modules_Title", "Modules");
        AboutNavItem.Content = AppStrings.Get("Settings_About_Title", "About");
        GeneralView.ApplyLocalizedStrings();
        ModulesView.ApplyLocalizedStrings();
        AboutView.ApplyLocalizedStrings();
    }

    private void ResizeForCurrentDpi()
    {
        if (AppWindow is null)
        {
            return;
        }

        // AppWindow sizes are physical pixels; scale so the window looks the same at 100 % and 200 %.
        var dpi = WindowPlacementInterop.GetWindowDpi(WindowNative.GetWindowHandle(this));
        var scale = dpi == 0 ? 1.0 : dpi / 96.0;
        AppWindow.Resize(new SizeInt32((int)(_defaultWidth * scale), (int)(_defaultHeight * scale)));
    }

    private void OnNavigationSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        var tag = (args.SelectedItem as NavigationViewItem)?.Tag as string;
        GeneralView.Visibility = tag is "General" or null ? Visibility.Visible : Visibility.Collapsed;
        ModulesView.Visibility = tag == "Modules" ? Visibility.Visible : Visibility.Collapsed;
        AboutView.Visibility = tag == "About" ? Visibility.Visible : Visibility.Collapsed;
        PageScroller.ChangeView(null, 0, null, disableAnimation: true);

        UIElement page = tag switch
        {
            "Modules" => ModulesView,
            "About" => AboutView,
            _ => GeneralView,
        };
        Motion.PlayEntrance(page, _pageEntranceOffset);

        if (tag == "Modules")
        {
            ModulesView.Rebuild();
            Motion.PlayStaggeredEntrance(ModulesView.Cards, _cardEntranceOffset);
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            ApplyLocalizedStrings();
            GeneralView.Refresh();
        });
    }

    // Windows state can change while the window is in the background (Task Manager, regedit), so re-read it.
    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != WindowActivationState.Deactivated)
        {
            GeneralView.Refresh();
        }
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _localizationService.LanguageChanged -= OnLanguageChanged;
        ModulesView.Detach();
        AboutView.Detach();
        Activated -= OnWindowActivated;
        Closed -= OnWindowClosed;
    }
}
