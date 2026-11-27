using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowsTools.Core.Commands;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Modules;
using WindowsTools.Core.Settings;
using WindowsTools.Core.Tray;
using WindowsTools.Interop;
using WindowsTools.Modules.Tools.CleaningMode;
using WindowsTools.Modules.Tools.ColorPicker;
using WindowsTools.Modules.Tools.KeepAwake;
using WindowsTools.Modules.Tools.PortManager;
using WindowsTools.Modules.Tools.ProcessManager;
using WindowsTools.Modules.Tools.QuickPanel;
using WindowsTools.Modules.Tools.RadialMenu;
using WindowsTools.Modules.Tools.Scratchpad;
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

    private IServiceProvider? _services;
    private readonly List<IDisposable> _registrations = [];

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
        services.TryAddSingleton<IScreenColorInterop, ScreenColorInterop>();
        services.TryAddSingleton<KeepAwakeController>();
        services.TryAddSingleton<ColorPickerService>();
        services.TryAddSingleton<QuickPanelService>();
        services.TryAddSingleton<RadialMenuService>();
        services.TryAddSingleton<ScratchpadService>();
        services.TryAddSingleton<CleaningModeController>();
        services.TryAddSingleton<WallpaperService>();
        services.TryAddSingleton<ProcessManagerService>();
        services.TryAddSingleton<PortManagerService>();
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

        var quickPanel = _services.GetRequiredService<QuickPanelService>();
        await quickPanel.InitializeAsync(ct).ConfigureAwait(false);

        var commandRegistry = _services.GetRequiredService<ICommandRegistry>();
        _registrations.Add(commandRegistry.RegisterCommand(new AppCommandDescriptor(
            "tools.keep-awake.toggle",
            ModuleId,
            localization.GetString(ModuleId, "KeepAwake_Title"),
            localization.GetString(ModuleId, "KeepAwake_Toggle"),
            (string[])["keep", "awake", "sleep", "caffeine"],
            _ =>
            {
                controller.Toggle(settings.KeepDisplayOn, settings.Duration);
                return Task.CompletedTask;
            })));

        var toggleRegistry = _services.GetRequiredService<IQuickToggleRegistry>();
        _registrations.Add(toggleRegistry.RegisterToggle(new WindowsDarkThemeToggle()));

        var trayHost = _services.GetRequiredService<ITrayHost>();
        _registrations.Add(trayHost.RegisterSection(new TraySectionDescriptor(
            ModuleId,
            localization.GetString(ModuleId, "KeepAwake_Title"),
            Order: 10,
            () => BuildFlyoutContent(controller, settingsStore, localization, settings))));
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken ct)
    {
        foreach (var registration in _registrations)
        {
            registration.Dispose();
        }

        _registrations.Clear();

        if (_services?.GetService<KeepAwakeController>() is { } controller)
        {
            controller.Disable();
        }

        if (_services?.GetService<CleaningModeController>() is { } cleaningMode)
        {
            cleaningMode.Exit();
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Attaches the built service provider so the module can resolve registered services during lifecycle calls.
    /// </summary>
    public void AttachServices(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
    }

    private static StackPanel BuildFlyoutContent(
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

        toggle.Toggled += async (_, _) => await PersistAndApplyAsync();
        keepScreenCheck.Checked += async (_, _) => await PersistAndApplyAsync();
        keepScreenCheck.Unchecked += async (_, _) => await PersistAndApplyAsync();
        durationCombo.SelectionChanged += async (_, _) => await PersistAndApplyAsync();

        panel.Children.Add(toggle);
        panel.Children.Add(keepScreenCheck);
        panel.Children.Add(durationCombo);
        return panel;
    }
}
