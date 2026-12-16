using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowsTools.Core.Hotkeys;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Modules;
using WindowsTools.Core.Settings;
using WindowsTools.Core.Tray;
using WindowsTools.Interop;
using WindowsTools.Modules.Tools.CleaningMode;
using WindowsTools.Modules.Tools.CommandBar;
using WindowsTools.Modules.Tools.KeepAwake;
using WindowsTools.Modules.Tools.KillProcess;
using WindowsTools.Modules.Tools.PortManager;
using WindowsTools.Modules.Tools.QuickPanel;
using WindowsTools.Modules.Tools.Scratchpad;
using WindowsTools.Modules.Tools.ColorPicker;
using WindowsTools.Modules.Tools.RadialMenu;
using WindowsTools.Modules.Tools.Wallpaper;

namespace WindowsTools.Modules.Tools;

/// <summary>
/// Reference Tools module providing Keep Awake functionality.
/// </summary>
public sealed class ToolsModule : IModule
{
    /// <summary>
    /// Stable module identifier.
    /// </summary>
    public const string ModuleId = "tools";

    private const string _keepAwakeSettingsSection = "tools.keep-awake";
    private const string _scratchpadSectionId = $"{ModuleId}.scratchpad";

    private readonly Lock _trayGate = new();
    private readonly List<IDisposable> _traySectionRegistrations = [];

    private IServiceProvider? _services;
    private EventHandler? _languageChangedHandler;
    private EventHandler<bool>? _cleaningModeStateHandler;
    private CleaningModeOverlayWindow? _cleaningOverlay;

    /// <inheritdoc />
    public string Id => ModuleId;

    /// <inheritdoc />
    public ModuleMetadata Metadata => new(
        Name: "Tools",
        Description: "Everyday utilities including keep-awake.",
        IconGlyph: "\uE708",
        EnabledByDefault: true);

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IPowerExecutionInterop, PowerExecutionInterop>();
        services.TryAddSingleton<KeepAwakeController>();
        services.TryAddSingleton<CleaningModeController>();
        services.TryAddSingleton<ScratchpadController>();
        services.TryAddSingleton<ScratchpadWindowService>();
        services.TryAddSingleton<CommandBarController>();
        services.TryAddSingleton<QuickPanelController>();
        services.TryAddSingleton<IProcessService, SystemProcessService>();
        services.TryAddSingleton<KillProcessController>();
        services.TryAddSingleton<INetworkPortInterop, NetworkPortInterop>();
        services.TryAddSingleton<IPortService, SystemPortService>();
        services.TryAddSingleton<PortManagerController>();
        services.TryAddSingleton<IWallpaperService, SystemWallpaperService>();
        services.TryAddSingleton<WallpaperController>();
        services.TryAddSingleton<IScreenColorSamplerInterop, ScreenColorSamplerInterop>();
        services.TryAddSingleton<ColorPickerController>();
        services.TryAddSingleton<RadialMenuController>();
        services.TryAddSingleton<RadialMenuHost>();
    }

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken ct)
    {
        if (_services is null)
        {
            return;
        }

        var localization = _services.GetRequiredService<ILocalizationService>();
        localization.RegisterProvider(
            new ReswStringResourceProvider(ModuleId, typeof(ToolsModule).Assembly, "WindowsTools.Modules.Tools"));

        var settingsStore = _services.GetRequiredService<ISettingsStore>();
        var settings = await settingsStore
            .LoadAsync(_keepAwakeSettingsSection, new KeepAwakeSettings(), ct)
            .ConfigureAwait(false);

        var controller = _services.GetRequiredService<KeepAwakeController>();
        if (settings.IsEnabled)
        {
            controller.Enable(settings.KeepDisplayOn, settings.Duration);
        }

        var cleaningMode = _services.GetRequiredService<CleaningModeController>();
        var scratchpad = _services.GetRequiredService<ScratchpadController>();
        await scratchpad.LoadAsync(ct).ConfigureAwait(false);

        var commandBar = _services.GetRequiredService<CommandBarController>();
        commandBar.RegisterCommand(new CommandEntry(
            "keep-awake-toggle",
            localization.GetString(ModuleId, "KeepAwake_Toggle"),
            localization.GetString(ModuleId, "Module_Name"),
            () =>
            {
                if (controller.IsActive)
                {
                    controller.Disable();
                }
                else
                {
                    controller.Enable(settings.KeepDisplayOn, settings.Duration);
                }

                return Task.CompletedTask;
            }));

        var quickPanel = _services.GetRequiredService<QuickPanelController>();
        quickPanel.RegisterToggle(new QuickToggleItem(
            "keep-awake",
            localization.GetString(ModuleId, "KeepAwake_Title"),
            () => controller.IsActive,
            async enable =>
            {
                settings.IsEnabled = enable;
                if (enable)
                {
                    controller.Enable(settings.KeepDisplayOn, settings.Duration);
                }
                else
                {
                    controller.Disable();
                }

                await settingsStore.SaveAsync(_keepAwakeSettingsSection, settings);
            }));

        var trayHost = _services.GetRequiredService<ITrayHost>();
        var radialMenu = _services.GetRequiredService<RadialMenuController>();
        var radialHost = _services.GetRequiredService<RadialMenuHost>();
        ConfigureRadialMenu(radialMenu, controller, cleaningMode, trayHost, settings, localization);

        var hotkeyService = _services.GetRequiredService<IHotkeyService>();
        hotkeyService.Register(
            ModuleId,
            "radial-menu",
            new HotkeyGesture(HotkeyModifiers.Control | HotkeyModifiers.Shift, 0x52),
            () => radialHost.Show(radialMenu, localization));

        RegisterSections(trayHost, controller, settingsStore, localization, settings);

        _cleaningModeStateHandler = (_, active) => SetCleaningOverlay(active, localization);
        cleaningMode.StateChanged += _cleaningModeStateHandler;
        if (cleaningMode.IsActive)
        {
            SetCleaningOverlay(true, localization);
        }

        _languageChangedHandler = (_, _) =>
        {
            ConfigureRadialMenu(radialMenu, controller, cleaningMode, trayHost, settings, localization);
            RegisterSections(trayHost, controller, settingsStore, localization, settings);
        };
        localization.LanguageChanged += _languageChangedHandler;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken ct)
    {
        if (_languageChangedHandler is not null &&
            _services?.GetService<ILocalizationService>() is { } localization)
        {
            localization.LanguageChanged -= _languageChangedHandler;
            _languageChangedHandler = null;
        }

        _services?.GetService<ScratchpadWindowService>()?.CloseAll();

        lock (_trayGate)
        {
            DisposeSectionsLocked();
        }

        if (_services?.GetService<KeepAwakeController>() is { } controller)
        {
            controller.Disable();
        }

        if (_services?.GetService<CleaningModeController>() is { } cleaningMode)
        {
            if (_cleaningModeStateHandler is not null)
            {
                cleaningMode.StateChanged -= _cleaningModeStateHandler;
                _cleaningModeStateHandler = null;
            }

            cleaningMode.Disable();
        }

        CloseCleaningOverlay();

        _services?.GetService<IHotkeyService>()?.UnregisterModule(ModuleId);
        _services?.GetService<RadialMenuHost>()?.Close();

        return Task.CompletedTask;
    }

    private static void ConfigureRadialMenu(
        RadialMenuController radialMenu,
        KeepAwakeController keepAwake,
        CleaningModeController cleaningMode,
        ITrayHost trayHost,
        KeepAwakeSettings settings,
        ILocalizationService localization)
    {
        radialMenu.ClearActions();
        radialMenu.RegisterAction(new RadialAction(
            "keep-awake",
            localization.GetString(ModuleId, "KeepAwake_Title"),
            () =>
            {
                if (keepAwake.IsActive)
                {
                    keepAwake.Disable();
                }
                else
                {
                    keepAwake.Enable(settings.KeepDisplayOn, settings.Duration);
                }
            }));
        radialMenu.RegisterAction(new RadialAction(
            "open-settings",
            localization.GetString(ModuleId, "RadialMenu_OpenSettings"),
            () => trayHost.RequestSettings()));
        radialMenu.RegisterAction(new RadialAction(
            "cleaning-mode",
            localization.GetString(ModuleId, "CleaningMode_Title"),
            () =>
            {
                if (cleaningMode.IsActive)
                {
                    cleaningMode.Disable();
                }
                else
                {
                    cleaningMode.Enable(TimeSpan.FromMinutes(1));
                }
            }));
    }

    private void RegisterSections(
        ITrayHost trayHost,
        KeepAwakeController controller,
        ISettingsStore settingsStore,
        ILocalizationService localization,
        KeepAwakeSettings settings)
    {
        var services = _services;
        if (services is null)
        {
            return;
        }

        var cleaningMode = services.GetRequiredService<CleaningModeController>();
        var scratchpad = services.GetRequiredService<ScratchpadController>();
        var scratchpadWindows = services.GetRequiredService<ScratchpadWindowService>();
        var commandBar = services.GetRequiredService<CommandBarController>();
        var quickPanel = services.GetRequiredService<QuickPanelController>();
        var killProcess = services.GetRequiredService<KillProcessController>();
        var portManager = services.GetRequiredService<PortManagerController>();
        var wallpaper = services.GetRequiredService<WallpaperController>();
        var colorPicker = services.GetRequiredService<ColorPickerController>();
        var screenSampler = services.GetRequiredService<IScreenColorSamplerInterop>();
        var radialMenu = services.GetRequiredService<RadialMenuController>();
        var radialHost = services.GetRequiredService<RadialMenuHost>();

        lock (_trayGate)
        {
            DisposeSectionsLocked();

            _traySectionRegistrations.Add(trayHost.RegisterSection(new TraySectionDescriptor(
                $"{ModuleId}.keep-awake",
                localization.GetString(ModuleId, "KeepAwake_Title"),
                Order: 10,
                () => BuildKeepAwakeFlyoutContent(controller, settingsStore, localization, settings))));

            _traySectionRegistrations.Add(trayHost.RegisterSection(new TraySectionDescriptor(
                $"{ModuleId}.cleaning-mode",
                localization.GetString(ModuleId, "CleaningMode_Title"),
                Order: 11,
                () => CleaningModeFlyoutBuilder.Build(cleaningMode, localization))));

            _traySectionRegistrations.Add(trayHost.RegisterSection(new TraySectionDescriptor(
                _scratchpadSectionId,
                localization.GetString(ModuleId, "Scratchpad_Title"),
                Order: 12,
                () => ScratchpadFlyoutBuilder.Build(scratchpad, scratchpadWindows, localization))));

            _traySectionRegistrations.Add(trayHost.RegisterSection(new TraySectionDescriptor(
                $"{ModuleId}.command-bar",
                localization.GetString(ModuleId, "CommandBar_Title"),
                Order: 13,
                () => CommandBarFlyoutBuilder.Build(commandBar, localization))));

            _traySectionRegistrations.Add(trayHost.RegisterSection(new TraySectionDescriptor(
                $"{ModuleId}.quick-panel",
                localization.GetString(ModuleId, "QuickPanel_Title"),
                Order: 14,
                () => QuickPanelFlyoutBuilder.Build(quickPanel, localization))));

            _traySectionRegistrations.Add(trayHost.RegisterSection(new TraySectionDescriptor(
                $"{ModuleId}.kill-process",
                localization.GetString(ModuleId, "KillProcess_Title"),
                Order: 15,
                () => KillProcessFlyoutBuilder.Build(killProcess, localization))));

            _traySectionRegistrations.Add(trayHost.RegisterSection(new TraySectionDescriptor(
                $"{ModuleId}.port-manager",
                localization.GetString(ModuleId, "PortManager_Title"),
                Order: 16,
                () => PortManagerFlyoutBuilder.Build(portManager, localization))));

            _traySectionRegistrations.Add(trayHost.RegisterSection(new TraySectionDescriptor(
                $"{ModuleId}.wallpaper",
                localization.GetString(ModuleId, "Wallpaper_Title"),
                Order: 17,
                () => WallpaperFlyoutBuilder.Build(wallpaper, localization))));

            _traySectionRegistrations.Add(trayHost.RegisterSection(new TraySectionDescriptor(
                $"{ModuleId}.color-picker",
                localization.GetString(ModuleId, "ColorPicker_Title"),
                Order: 18,
                () => ColorPickerFlyoutBuilder.Build(colorPicker, screenSampler, localization))));

            _traySectionRegistrations.Add(trayHost.RegisterSection(new TraySectionDescriptor(
                $"{ModuleId}.radial-menu",
                localization.GetString(ModuleId, "RadialMenu_Title"),
                Order: 19,
                () => RadialMenuFlyoutBuilder.Build(radialMenu, radialHost, localization))));
        }
    }

    private void DisposeSectionsLocked()
    {
        foreach (var registration in _traySectionRegistrations)
        {
            registration.Dispose();
        }

        _traySectionRegistrations.Clear();
    }

    private void SetCleaningOverlay(bool active, ILocalizationService localization)
    {
        if (active)
        {
            if (_cleaningOverlay is null)
            {
                _cleaningOverlay = new CleaningModeOverlayWindow(localization);
            }

            _cleaningOverlay.Activate();
            return;
        }

        CloseCleaningOverlay();
    }

    private void CloseCleaningOverlay()
    {
        if (_cleaningOverlay is null)
        {
            return;
        }

        _cleaningOverlay.Close();
        _cleaningOverlay = null;
    }

    /// <summary>
    /// Attaches the built service provider so the module can resolve registered services during lifecycle calls.
    /// </summary>
    public void AttachServices(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
    }

    private static StackPanel BuildKeepAwakeFlyoutContent(
        KeepAwakeController controller,
        ISettingsStore settingsStore,
        ILocalizationService localization,
        KeepAwakeSettings settings)
    {
        var panel = new StackPanel { Spacing = 8 };

        var toggle = new ToggleSwitch
        {
            Header = localization.GetString(ModuleId, "KeepAwake_Toggle"),
            IsOn = controller.IsActive
        };

        var keepScreenCheck = new CheckBox
        {
            Content = localization.GetString(ModuleId, "KeepAwake_KeepDisplayOn"),
            IsChecked = settings.KeepDisplayOn
        };

        var durationCombo = new ComboBox
        {
            Header = localization.GetString(ModuleId, "KeepAwake_Duration_Label"),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        durationCombo.Items.Add(localization.GetString(ModuleId, "KeepAwake_Duration_Indefinite"));
        durationCombo.Items.Add(localization.GetString(ModuleId, "KeepAwake_Duration_30Min"));
        durationCombo.Items.Add(localization.GetString(ModuleId, "KeepAwake_Duration_1Hour"));
        durationCombo.Items.Add(localization.GetString(ModuleId, "KeepAwake_Duration_2Hours"));
        durationCombo.SelectedIndex = (int)settings.Duration;

        async Task PersistAndApplyAsync()
        {
            settings.IsEnabled = toggle.IsOn;
            settings.KeepDisplayOn = keepScreenCheck.IsChecked == true;
            settings.Duration = (KeepAwakeDuration)Math.Clamp(durationCombo.SelectedIndex, 0, 3);

            if (settings.IsEnabled)
            {
                controller.Enable(settings.KeepDisplayOn, settings.Duration);
            }
            else
            {
                controller.Disable();
            }

            await settingsStore.SaveAsync(_keepAwakeSettingsSection, settings);
        }

        async Task SafePersistAndApplyAsync()
        {
            try
            {
                await PersistAndApplyAsync();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                // A failed settings write must not crash the tray flyout; the next toggle retries the save.
            }
        }

        toggle.Toggled += async (_, _) => await SafePersistAndApplyAsync();
        keepScreenCheck.Checked += async (_, _) => await SafePersistAndApplyAsync();
        keepScreenCheck.Unchecked += async (_, _) => await SafePersistAndApplyAsync();
        durationCombo.SelectionChanged += async (_, _) => await SafePersistAndApplyAsync();

        panel.Children.Add(toggle);
        panel.Children.Add(keepScreenCheck);
        panel.Children.Add(durationCombo);
        return panel;
    }
}
