using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Modules;
using WindowsTools.Core.Settings;
using WindowsTools.Core.Tray;
using WindowsTools.Interop;
using WindowsTools.Modules.Tools.KeepAwake;
using WindowsTools.Modules.Tools.QuickPanel;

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

    private readonly Lock _trayGate = new();

    private IServiceProvider? _services;
    private IDisposable? _traySectionRegistration;
    private EventHandler? _languageChangedHandler;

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
        services.TryAddSingleton<QuickPanelController>();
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
        RegisterKeepAwakeSection(trayHost, controller, quickPanel, settingsStore, localization, settings);

        _languageChangedHandler = (_, _) =>
            RegisterKeepAwakeSection(trayHost, controller, quickPanel, settingsStore, localization, settings);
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

        lock (_trayGate)
        {
            _traySectionRegistration?.Dispose();
            _traySectionRegistration = null;
        }

        if (_services?.GetService<KeepAwakeController>() is { } controller)
        {
            controller.Disable();
        }

        return Task.CompletedTask;
    }

    private void RegisterKeepAwakeSection(
        ITrayHost trayHost,
        KeepAwakeController controller,
        QuickPanelController quickPanel,
        ISettingsStore settingsStore,
        ILocalizationService localization,
        KeepAwakeSettings settings)
    {
        lock (_trayGate)
        {
            _traySectionRegistration?.Dispose();
            _traySectionRegistration = trayHost.RegisterSection(new TraySectionDescriptor(
                ModuleId,
                localization.GetString(ModuleId, "KeepAwake_Title"),
                Order: 10,
                () => BuildFlyoutContent(controller, quickPanel, settingsStore, localization, settings)));
        }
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
        QuickPanelController quickPanel,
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
        panel.Children.Add(new MenuFlyoutSeparator());
        panel.Children.Add(QuickPanelFlyoutBuilder.Build(quickPanel, localization));
        return panel;
    }
}
