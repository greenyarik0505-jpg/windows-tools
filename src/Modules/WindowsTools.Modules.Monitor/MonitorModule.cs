using System.Globalization;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Modules;
using WindowsTools.Core.Settings;
using WindowsTools.Core.Telemetry;
using WindowsTools.Core.Tray;
using WindowsTools.Modules.Monitor.Power;
using WindowsTools.Modules.Monitor.Thermal;

namespace WindowsTools.Modules.Monitor;

/// <summary>
/// System monitoring module providing event-driven power mode and battery telemetry in the tray flyout.
/// </summary>
public sealed class MonitorModule : IModule, IDisposable
{
    internal const string ModuleId = "monitor";

    private readonly Lock _trayGate = new();
    private IServiceProvider? _services;
    private IDisposable? _traySectionRegistration;
    private EventHandler? _languageChangedHandler;

    /// <inheritdoc />
    public string Id => ModuleId;

    /// <inheritdoc />
    public ModuleMetadata Metadata { get; } = new(
        Name: "System Monitor",
        Description: "Power status, battery health, and power mode monitor.",
        IconGlyph: "\uEBA3",
        IsExperimental: false,
        RequiresAdmin: false,
        EnabledByDefault: true);

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IPowerTelemetrySource, WindowsPowerTelemetrySource>();
        services.TryAddSingleton<PowerMonitorService>();
        services.TryAddSingleton(sp => new ThermalMonitorService(
            sp.GetService<ISystemThermalSource>() ?? new NamedPipeThermalSource(),
            sp.GetRequiredService<PowerMonitorService>(),
            sp.GetService<ITrayHost>(),
            sp.GetService<ISettingsStore>()));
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
            new ReswStringResourceProvider(ModuleId, typeof(MonitorModule).Assembly, "WindowsTools.Modules.Monitor"));

        var monitorService = _services.GetRequiredService<PowerMonitorService>();
        await monitorService.StartAsync(ct).ConfigureAwait(false);

        var thermalService = _services.GetService<ThermalMonitorService>();
        if (thermalService is not null)
        {
            await thermalService.StartAsync(ct).ConfigureAwait(false);
        }

        var trayHost = _services.GetRequiredService<ITrayHost>();
        RegisterPowerSection(trayHost, monitorService, thermalService, localization);

        _languageChangedHandler = (_, _) => RegisterPowerSection(trayHost, monitorService, thermalService, localization);
        localization.LanguageChanged += _languageChangedHandler;
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken ct)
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

        if (_services?.GetService<ThermalMonitorService>() is { } thermalService)
        {
            await thermalService.StopAsync().ConfigureAwait(false);
        }

        _services?.GetService<PowerMonitorService>()?.Stop();
    }

    /// <summary>
    /// Attaches the built service provider so the module can resolve registered services during lifecycle calls.
    /// </summary>
    public void AttachServices(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_trayGate)
        {
            _traySectionRegistration?.Dispose();
            _traySectionRegistration = null;
        }
    }

    private void RegisterPowerSection(
        ITrayHost trayHost,
        PowerMonitorService monitorService,
        ThermalMonitorService? thermalService,
        ILocalizationService localization)
    {
        lock (_trayGate)
        {
            _traySectionRegistration?.Dispose();
            _traySectionRegistration = trayHost.RegisterSection(new TraySectionDescriptor(
                ModuleId,
                localization.GetString(ModuleId, "Power_SectionTitle"),
                Order: 20,
                () => BuildFlyoutContent(monitorService, thermalService, localization)));
        }
    }

    private static StackPanel BuildFlyoutContent(
        PowerMonitorService service,
        ThermalMonitorService? thermalService,
        ILocalizationService localization)
    {
        var panel = new StackPanel { Spacing = 8 };

        // Battery telemetry panel — collapsed cleanly on desktop PCs without a battery.
        var batteryPanel = new StackPanel { Spacing = 6 };

        var chargeValueText = new TextBlock
        {
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        };
        var stateBadgeText = new TextBlock
        {
            Opacity = 0.75,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right
        };

        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(chargeValueText, 0);
        Grid.SetColumn(stateBadgeText, 1);
        headerGrid.Children.Add(chargeValueText);
        headerGrid.Children.Add(stateBadgeText);

        var chargeBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100
        };

        var timeLabelText = new TextBlock { Opacity = 0.75 };
        var timeValueText = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right };
        var timeRow = CreateMetricRow(timeLabelText, timeValueText);

        var powerRateValueText = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right };
        var powerRateRow = CreateMetricRow(
            new TextBlock
            {
                Text = localization.GetString(ModuleId, "Power_RateLabel"),
                Opacity = 0.75
            },
            powerRateValueText);

        var healthValueText = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right };
        var healthRow = CreateMetricRow(
            new TextBlock
            {
                Text = localization.GetString(ModuleId, "Power_HealthLabel"),
                Opacity = 0.75
            },
            healthValueText);

        batteryPanel.Children.Add(headerGrid);
        batteryPanel.Children.Add(chargeBar);
        batteryPanel.Children.Add(timeRow);
        batteryPanel.Children.Add(powerRateRow);
        batteryPanel.Children.Add(healthRow);

        var modeValueText = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right
        };

        var refreshButton = new Button
        {
            Padding = new Thickness(6, 4, 6, 4),
            Content = new FontIcon { Glyph = "\uE72C", FontSize = 13 }
        };
        ToolTipService.SetToolTip(refreshButton, localization.GetString(ModuleId, "Power_RefreshTooltip"));

        var modeRow = new Grid { ColumnSpacing = 8 };
        modeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        modeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        modeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var modeLabel = new TextBlock
        {
            Text = localization.GetString(ModuleId, "Power_ModeLabel"),
            Opacity = 0.75,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(modeLabel, 0);
        Grid.SetColumn(modeValueText, 1);
        Grid.SetColumn(refreshButton, 2);
        modeRow.Children.Add(modeLabel);
        modeRow.Children.Add(modeValueText);
        modeRow.Children.Add(refreshButton);

        var energySaverBadge = new TextBlock
        {
            Text = localization.GetString(ModuleId, "Power_EnergySaverActive"),
            Visibility = Visibility.Collapsed,
            Foreground = (Brush)Application.Current.Resources["SystemFillColorCautionBrush"]
        };

        void ApplySnapshot(PowerStatusSnapshot snapshot)
        {
            batteryPanel.Visibility = snapshot.ShouldShowBatteryDetails
                ? Visibility.Visible
                : Visibility.Collapsed;

            if (snapshot.ShouldShowBatteryDetails)
            {
                var charge = snapshot.System.ChargePercent;
                chargeValueText.Text = charge is int pct
                    ? string.Create(CultureInfo.CurrentCulture, $"{pct}%")
                    : localization.GetString(ModuleId, "Power_UnknownValue");
                chargeBar.Value = charge ?? 0;

                stateBadgeText.Text = snapshot.System.IsCharging
                    ? localization.GetString(ModuleId, "Power_State_Charging")
                    : snapshot.System.IsOnAcPower
                        ? localization.GetString(ModuleId, "Power_State_PluggedIn")
                        : localization.GetString(ModuleId, "Power_State_OnBattery");

                timeLabelText.Text = snapshot.System.IsCharging
                    ? localization.GetString(ModuleId, "Power_TimeToFullLabel")
                    : localization.GetString(ModuleId, "Power_TimeRemainingLabel");
                timeValueText.Text = FormatDuration(snapshot.EffectiveTimeEstimate, localization);

                powerRateValueText.Text = snapshot.Battery.PowerWatts is double watts
                    ? FormatWatts(watts, localization)
                    : localization.GetString(ModuleId, "Power_UnknownValue");

                healthValueText.Text = FormatHealth(snapshot.Battery, localization);
            }

            modeValueText.Text = FormatPowerMode(snapshot.System, localization);
            energySaverBadge.Visibility = snapshot.System.IsEnergySaverOn
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        async Task SafeRefreshAsync()
        {
            try
            {
                await service.RefreshAsync();
            }
            catch (Exception ex) when (ex is ObjectDisposedException or OperationCanceledException)
            {
            }
        }

        void OnSnapshotChanged(object? sender, EventArgs e)
        {
            if (panel.XamlRoot?.IsHostVisible != true)
            {
                return;
            }

            panel.DispatcherQueue?.TryEnqueue(() => ApplySnapshot(service.LatestSnapshot));
        }

        XamlRoot? trackedRoot = null;
        var wasHostVisible = false;

        async void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
        {
            var isVisible = sender.IsHostVisible;
            if (isVisible && !wasHostVisible)
            {
                ApplySnapshot(service.LatestSnapshot);
                await SafeRefreshAsync();
            }

            wasHostVisible = isVisible;
        }

        refreshButton.Click += async (_, _) => await SafeRefreshAsync();

        panel.Loaded += async (_, _) =>
        {
            service.SnapshotChanged += OnSnapshotChanged;
            if (panel.XamlRoot is not null)
            {
                trackedRoot = panel.XamlRoot;
                wasHostVisible = trackedRoot.IsHostVisible;
                trackedRoot.Changed += OnXamlRootChanged;
            }

            ApplySnapshot(service.LatestSnapshot);
            await SafeRefreshAsync();
        };

        panel.Unloaded += (_, _) =>
        {
            service.SnapshotChanged -= OnSnapshotChanged;
            if (trackedRoot is not null)
            {
                trackedRoot.Changed -= OnXamlRootChanged;
                trackedRoot = null;
            }
        };

        panel.Children.Add(batteryPanel);
        panel.Children.Add(energySaverBadge);
        panel.Children.Add(modeRow);
        if (thermalService is not null)
        {
            panel.Children.Add(BuildThermalAndBadgeSection(thermalService, localization));
        }

        return panel;
    }

    private static StackPanel BuildThermalAndBadgeSection(ThermalMonitorService thermalService, ILocalizationService localization)
    {
        var box = new StackPanel { Spacing = 6 };
        var badgePicker = new ComboBox
        {
            Header = localization.GetString(ModuleId, "Thermal_TrayBadgeHeader"),
            ItemsSource = new[]
            {
                localization.GetString(ModuleId, "Thermal_Badge_Off"),
                localization.GetString(ModuleId, "Thermal_Badge_Battery"),
                localization.GetString(ModuleId, "Thermal_Badge_Temp")
            },
            SelectedIndex = (int)thermalService.BadgeMetric
        };
        badgePicker.SelectionChanged += async (_, _) =>
        {
            if (badgePicker.SelectedIndex >= 0)
            {
                await thermalService.SetBadgeMetricAsync((TrayBadgeMetric)badgePicker.SelectedIndex);
            }
        };

        var sensorsPanel = new StackPanel { Spacing = 3 };
        var launchHelperBtn = new Button
        {
            Content = localization.GetString(ModuleId, "Thermal_LaunchHelper"),
            Padding = new Thickness(8, 4, 8, 4)
        };
        var helperHintText = new TextBlock
        {
            Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };
        launchHelperBtn.Click += (_, _) =>
        {
            if (!ThermalMonitorService.TryLaunchElevatedHelper())
            {
                helperHintText.Text = localization.GetString(ModuleId, "Thermal_HelperMissing");
                helperHintText.Visibility = Visibility.Visible;
            }
        };

        void Render()
        {
            sensorsPanel.Children.Clear();
            var snap = thermalService.LatestSnapshot;
            if (!snap.HelperAvailable)
            {
                sensorsPanel.Children.Add(new TextBlock
                {
                    Text = localization.GetString(ModuleId, "Thermal_Unavailable"),
                    Opacity = 0.75,
                    TextWrapping = TextWrapping.Wrap
                });
                launchHelperBtn.Visibility = Visibility.Visible;
                return;
            }

            launchHelperBtn.Visibility = Visibility.Collapsed;
            helperHintText.Visibility = Visibility.Collapsed;
            foreach (var r in snap.Readings.Take(4))
            {
                sensorsPanel.Children.Add(CreateMetricRow(
                    new TextBlock { Text = r.Name, Opacity = 0.75 },
                    new TextBlock { Text = string.Create(CultureInfo.CurrentCulture, $"{r.Value:0.#} {r.Unit}"), HorizontalAlignment = HorizontalAlignment.Right }));
            }
        }

        void OnUpdated(object? sender, EventArgs e) => box.DispatcherQueue?.TryEnqueue(Render);
        box.Loaded += async (_, _) =>
        {
            thermalService.Updated += OnUpdated;
            Render();
            await thermalService.SetFlyoutVisibleAsync(true);
        };
        box.Unloaded += async (_, _) =>
        {
            thermalService.Updated -= OnUpdated;
            await thermalService.SetFlyoutVisibleAsync(false);
        };

        box.Children.Add(new TextBlock { Text = localization.GetString(ModuleId, "Thermal_Header"), FontWeight = FontWeights.SemiBold, Opacity = 0.8 });
        box.Children.Add(sensorsPanel);
        box.Children.Add(launchHelperBtn);
        box.Children.Add(helperHintText);
        box.Children.Add(badgePicker);
        Render();
        return box;
    }

    private static Grid CreateMetricRow(TextBlock label, TextBlock value)
    {
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(label, 0);
        Grid.SetColumn(value, 1);
        row.Children.Add(label);
        row.Children.Add(value);
        return row;
    }

    internal static string FormatPowerMode(SystemPowerSnapshot system, ILocalizationService localization)
    {
        if (system.PowerMode == PowerEfficiencyMode.EnergySaver)
        {
            return localization.GetString(ModuleId, "Power_Mode_EnergySaver");
        }

        return system.IsOnAcPower
            ? localization.GetString(ModuleId, "Power_State_PluggedIn")
            : localization.GetString(ModuleId, "Power_Mode_Standard");
    }

    internal static string FormatDuration(TimeSpan? duration, ILocalizationService localization)
    {
        if (duration is not TimeSpan value || value <= TimeSpan.Zero)
        {
            return localization.GetString(ModuleId, "Power_UnknownValue");
        }

        var hours = (int)value.TotalHours;
        if (hours > 0)
        {
            var format = CompositeFormat.Parse(localization.GetString(ModuleId, "Power_DurationHoursMinutesFormat"));
            return string.Format(CultureInfo.CurrentCulture, format, hours, value.Minutes);
        }

        var minutesFormat = CompositeFormat.Parse(localization.GetString(ModuleId, "Power_DurationMinutesFormat"));
        return string.Format(CultureInfo.CurrentCulture, minutesFormat, Math.Max(1, value.Minutes));
    }

    internal static string FormatWatts(double watts, ILocalizationService localization)
    {
        var format = CompositeFormat.Parse(localization.GetString(ModuleId, "Power_WattsFormat"));
        return string.Format(CultureInfo.CurrentCulture, format, watts);
    }

    internal static string FormatHealth(BatteryDetailsSnapshot battery, ILocalizationService localization)
    {
        if (battery.HealthPercent is not double health || battery.WearPercent is not double wear)
        {
            return localization.GetString(ModuleId, "Power_UnknownValue");
        }

        var format = CompositeFormat.Parse(localization.GetString(ModuleId, "Power_HealthWearFormat"));
        return string.Format(CultureInfo.CurrentCulture, format, health, wear);
    }
}
