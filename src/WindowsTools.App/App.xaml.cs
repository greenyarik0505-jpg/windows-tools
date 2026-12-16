using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using WindowsTools.App.Services;
using WindowsTools.Core;
using WindowsTools.Core.Activities;
using WindowsTools.Core.Hooks;
using WindowsTools.Core.Hotkeys;
using WindowsTools.Core.Installing;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Modules;
using WindowsTools.Core.Settings;
using WindowsTools.Core.Startup;
using WindowsTools.Core.Theming;
using WindowsTools.Core.Tray;
using WindowsTools.Core.Updates;
using WindowsTools.Interop;
using WindowsTools.Modules.Agents;
using WindowsTools.Modules.Cleaner;
using WindowsTools.Modules.Display;
using WindowsTools.Modules.Input;
using WindowsTools.Modules.Island;
using WindowsTools.Modules.Monitor;
using WindowsTools.Modules.Snap;
using WindowsTools.Modules.Tools;
using WinRT.Interop;

namespace WindowsTools.App;

/// <summary>
/// Application entry point and composition root for WindowsTools.
/// </summary>
public partial class App : Application, IDisposable
{
    private readonly ServiceProvider _services;

    private SingleInstanceGuard? _singleInstanceGuard;
    private TrayIconHost? _trayIconHost;
    private TrayFlyoutWindow? _trayFlyoutWindow;
    private MainWindow? _settingsWindow;
    private bool _isExiting;

    /// <summary>
    /// Initializes a new instance of the <see cref="App"/> class and builds the DI container.
    /// </summary>
    public App()
    {
        InitializeComponent();

        var uiDispatcher = DispatcherQueue.GetForCurrentThread();
        var collection = new ServiceCollection();
        var modules = CreateModules();

        // Backends first: the container disposes services in reverse order, so hooks and
        // hotkeys are released before the Win32 backends that own their threads.
        collection.AddSingleton<IHookBackend, GlobalHookBackend>();
        collection.AddSingleton<IHotkeyBackend, GlobalHotkeyBackend>();
        collection.AddSingleton<ISnapWindowBackend, Win32SnapWindowBackend>();
        collection.AddWindowsToolsCore(modules);
        collection.AddSingleton<ThemeService>();
        collection.AddSingleton<IAppThemeProvider>(sp => sp.GetRequiredService<ThemeService>());
        collection.AddSingleton<IInstallRegistrationStore, WindowsInstallStore>();
        collection.AddSingleton<AppInstallerService>();
        collection.AddSingleton<IAutostartStore, RegistryAutostartStore>();
        collection.AddSingleton<IAutostartService>(sp =>
            new AutostartService(
                sp.GetRequiredService<IAutostartStore>(),
                Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "WindowsTools.App.exe"),
                sp.GetRequiredService<ILogger<AutostartService>>()));
        collection.AddSingleton<AppUpdateCoordinator>(sp =>
            new AppUpdateCoordinator(
                sp.GetRequiredService<IUpdateService>(),
                sp.GetRequiredService<ISettingsStore>(),
                sp.GetRequiredService<ILogger<AppUpdateCoordinator>>(),
                () =>
                {
                    var tcs = new TaskCompletionSource();
                    uiDispatcher.TryEnqueue(async () =>
                    {
                        try
                        {
                            if (!_isExiting)
                            {
                                _isExiting = true;
                                await ShutdownApplicationAsync();
                            }

                            tcs.TrySetResult();
                        }
                        catch (Exception ex)
                        {
                            tcs.TrySetException(ex);
                        }
                    });
                    return tcs.Task;
                }));
        collection.AddSingleton<IModule>(sp =>
            new IslandModule(
                sp.GetRequiredService<IActivityHub>(),
                uiDispatcher,
                sp.GetService<ILogger<IslandOverlayWindow>>(),
                sp.GetService<ISettingsStore>(),
                sp.GetService<ITrayHost>(),
                sp.GetService<ILocalizationService>(),
                themeProvider: sp.GetService<IAppThemeProvider>()));
        collection.AddSingleton<IModule>(sp =>
            new AgentsModule(
                sp.GetRequiredService<IActivityHub>(),
                sp.GetRequiredService<ILoggerFactory>(),
                settingsStore: sp.GetRequiredService<ISettingsStore>(),
                trayHost: sp.GetRequiredService<ITrayHost>()));
        collection.AddSingleton<IModule>(sp =>
            new DisplayModule(
                sp.GetRequiredService<ILocalizationService>(),
                sp.GetRequiredService<ITrayHost>(),
                sp.GetRequiredService<ISettingsStore>(),
                sp.GetRequiredService<ILogger<DisplayModule>>()));
        collection.AddSingleton<IModule>(sp =>
            new SnapModule(
                sp.GetRequiredService<IHotkeyService>(),
                sp.GetRequiredService<IHookService>(),
                sp.GetRequiredService<ISnapWindowBackend>(),
                sp.GetRequiredService<ILogger<SnapModule>>(),
                sp.GetService<ILocalizationService>(),
                sp.GetRequiredService<ISettingsStore>()));
        _services = collection.BuildServiceProvider();

        foreach (var module in modules)
        {
            if (module is ToolsModule toolsModule)
            {
                toolsModule.AttachServices(_services);
            }
            else if (module is MonitorModule monitorModule)
            {
                monitorModule.AttachServices(_services);
            }
            else if (module is CleanerModule cleanerModule)
            {
                cleanerModule.AttachServices(_services);
            }
            else if (module is InputModule inputModule)
            {
                inputModule.AttachServices(_services);
            }
        }
    }

    /// <inheritdoc />
    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        var localizationService = _services.GetRequiredService<ILocalizationService>();
        AppStrings.Configure(localizationService);

        var cli = InstallCliParser.Parse(Environment.GetCommandLineArgs());
        if (cli.Mode != InstallCliMode.None)
        {
            await localizationService.InitializeAsync();
            await HandleInstallerCliAsync(cli);
            return;
        }

        _singleInstanceGuard = SingleInstanceGuard.Acquire();
        if (!_singleInstanceGuard.IsPrimaryInstance)
        {
            // A sign-in launch while the app already runs must stay silent instead of popping the flyout.
            if (!AutostartCommand.IsAutostartLaunch(Environment.GetCommandLineArgs()))
            {
                SingleInstanceGuard.NotifyPrimaryInstance();
            }

            _singleInstanceGuard.Dispose();
            _singleInstanceGuard = null;
            await _services.DisposeAsync();
            Exit();
            return;
        }

        var logger = _services.GetRequiredService<ILogger<App>>();
        LogAppLaunching(logger);

        await localizationService.InitializeAsync();

        var themeService = _services.GetRequiredService<ThemeService>();
        await themeService.InitializeAsync();

        _services.GetRequiredService<IAutostartService>().RepairIfMoved();

        var updateCoordinator = _services.GetRequiredService<AppUpdateCoordinator>();
        await updateCoordinator.InitializeAsync();

        var moduleManager = _services.GetRequiredService<IModuleManager>();
        await moduleManager.InitializeAsync();

        var trayHost = _services.GetRequiredService<ITrayHost>();
        trayHost.SettingsRequested += OnSettingsRequested;
        trayHost.BadgeChanged += OnTrayBadgeChanged;

        _trayFlyoutWindow = new TrayFlyoutWindow(trayHost, localizationService, themeService);
        _trayIconHost = new TrayIconHost(
            AppStrings.Get("TrayTooltip", "WindowsTools"),
            AppStrings.Get("TrayMenu_Settings", "Settings"),
            AppStrings.Get("TrayMenu_Exit", "Exit"));

        _trayIconHost.PrimaryClicked += OnTrayPrimaryClicked;
        _trayIconHost.SecondInstanceActivated += OnSecondInstanceActivated;
        _trayIconHost.SettingsClicked += OnTraySettingsClicked;
        _trayIconHost.ExitClicked += OnTrayExitClicked;
        _trayIconHost.SetBadgeText(trayHost.BadgeText);
        localizationService.LanguageChanged += OnLanguageChanged;
    }

    private void OnTrayBadgeChanged(object? sender, EventArgs e)
    {
        if (sender is not ITrayHost trayHost)
        {
            return;
        }

        _trayFlyoutWindow?.DispatcherQueue.TryEnqueue(() => _trayIconHost?.SetBadgeText(trayHost.BadgeText));
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        _trayFlyoutWindow?.DispatcherQueue.TryEnqueue(() =>
        {
            _trayIconHost?.UpdateLabels(
                AppStrings.Get("TrayTooltip", "WindowsTools"),
                AppStrings.Get("TrayMenu_Settings", "Settings"),
                AppStrings.Get("TrayMenu_Exit", "Exit"));
        });
    }

    private static IReadOnlyList<IModule> CreateModules() =>
        (IModule[])[new ToolsModule(), new MonitorModule(), new CleanerModule(), new InputModule()];

    private void OnTrayPrimaryClicked(object? sender, (int X, int Y) anchor)
    {
        _trayFlyoutWindow?.DispatcherQueue.TryEnqueue(() => _trayFlyoutWindow.ToggleAt(anchor.X, anchor.Y));
    }

    private void OnSecondInstanceActivated(object? sender, (int X, int Y) anchor)
    {
        _trayFlyoutWindow?.DispatcherQueue.TryEnqueue(() => _trayFlyoutWindow.ShowAt(anchor.X, anchor.Y));
    }

    private void OnTraySettingsClicked(object? sender, EventArgs e)
    {
        _trayFlyoutWindow?.DispatcherQueue.TryEnqueue(OpenOrActivateSettingsWindow);
    }

    private void OnSettingsRequested(object? sender, EventArgs e)
    {
        _trayFlyoutWindow?.DispatcherQueue.TryEnqueue(OpenOrActivateSettingsWindow);
    }

    private async void OnTrayExitClicked(object? sender, EventArgs e)
    {
        if (_isExiting)
        {
            return;
        }

        _isExiting = true;
        await ShutdownApplicationAsync();
    }

    private void OpenOrActivateSettingsWindow()
    {
        if (_settingsWindow is null)
        {
            _settingsWindow = new MainWindow(
                _services.GetRequiredService<ILocalizationService>(),
                _services.GetRequiredService<ThemeService>(),
                _services.GetRequiredService<IAutostartService>(),
                _services.GetRequiredService<IModuleManager>(),
                _services.GetRequiredService<IHotkeyService>(),
                _services.GetRequiredService<AppUpdateCoordinator>(),
                _services.GetRequiredService<ILogger<MainWindow>>(),
                _services.GetRequiredService<AppInstallerService>(),
                async () => await ShutdownApplicationAsync());
            _settingsWindow.Closed += OnSettingsWindowClosed;
        }

        _settingsWindow.Activate();
        var hwnd = WindowNative.GetWindowHandle(_settingsWindow);
        WindowPlacementInterop.BringToForeground(hwnd);
    }

    private void OnSettingsWindowClosed(object sender, WindowEventArgs args)
    {
        if (_settingsWindow is not null)
        {
            _settingsWindow.Closed -= OnSettingsWindowClosed;
            _settingsWindow = null;
        }
    }

    private async Task HandleInstallerCliAsync(InstallCliOptions cli)
    {
        var installer = _services.GetRequiredService<AppInstallerService>();
        if (cli.Mode == InstallCliMode.Install)
        {
            var version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
            var installedExe = await installer.InstallAsync(
                AppContext.BaseDirectory,
                "WindowsTools.App.exe",
                version,
                createDesktopShortcut: true);

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = installedExe,
                UseShellExecute = true
            });
            await _services.DisposeAsync();
            Exit();
            return;
        }

        if (cli.Mode == InstallCliMode.Uninstall)
        {
            if (cli.KeepSettings is bool keep)
            {
                await installer.UninstallAsync(keepSettings: keep, runningBaseDirectory: AppContext.BaseDirectory);
                await _services.DisposeAsync();
                Exit();
                return;
            }

            var hostWindow = new Window { Title = AppStrings.Get("Install_UninstallDialog_Title", "Uninstall WindowsTools") };
            hostWindow.Content = new Microsoft.UI.Xaml.Controls.Grid();
            hostWindow.Activate();
            _ = await InstallerDialogHelper.RunUninstallFlowAsync(hostWindow.Content.XamlRoot, installer);
            hostWindow.Close();
            await _services.DisposeAsync();
            Exit();
        }
    }

    private async Task ShutdownApplicationAsync()
    {
        var logger = _services.GetRequiredService<ILogger<App>>();
        LogAppShuttingDown(logger);

        if (_trayIconHost is not null)
        {
            _trayIconHost.PrimaryClicked -= OnTrayPrimaryClicked;
            _trayIconHost.SecondInstanceActivated -= OnSecondInstanceActivated;
            _trayIconHost.SettingsClicked -= OnTraySettingsClicked;
            _trayIconHost.ExitClicked -= OnTrayExitClicked;
            _trayIconHost.Dispose();
            _trayIconHost = null;
        }

        var trayHost = _services.GetService<ITrayHost>();
        if (trayHost is not null)
        {
            trayHost.SettingsRequested -= OnSettingsRequested;
            trayHost.BadgeChanged -= OnTrayBadgeChanged;
        }

        var localizationService = _services.GetService<ILocalizationService>();
        if (localizationService is not null)
        {
            localizationService.LanguageChanged -= OnLanguageChanged;
        }

        try
        {
            var moduleManager = _services.GetRequiredService<IModuleManager>();
            await moduleManager.ShutdownAsync();
        }
        finally
        {
            _settingsWindow?.Close();
            _trayFlyoutWindow?.Close();
            _singleInstanceGuard?.Dispose();
            _singleInstanceGuard = null;
            await _services.DisposeAsync();
            Exit();
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "WindowsTools application launching into tray.")]
    private static partial void LogAppLaunching(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "WindowsTools application shutting down.")]
    private static partial void LogAppShuttingDown(ILogger logger);

    /// <inheritdoc />
    public void Dispose()
    {
        _trayIconHost?.Dispose();
        _trayIconHost = null;
        _singleInstanceGuard?.Dispose();
        _singleInstanceGuard = null;
        _services.Dispose();
        GC.SuppressFinalize(this);
    }
}
