using System.Globalization;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WindowsTools.Core.Activities;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Modules;
using WindowsTools.Core.Settings;
using WindowsTools.Core.Telemetry;
using WindowsTools.Core.Tray;
using WindowsTools.Modules.Monitor.Fans;
using WindowsTools.Modules.Monitor.Gpu;
using WindowsTools.Modules.Monitor.NetworkDisk;
using WindowsTools.Modules.Monitor.Power;
using WindowsTools.Modules.Monitor.SystemMetrics;
using WindowsTools.Modules.Monitor.Thermal;
using WindowsTools.Modules.Monitor.Usb;
using WindowsTools.Modules.Monitor.Widgets;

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
        services.TryAddSingleton(sp => new FanControlService(
            sp.GetService<ISystemThermalSource>() ?? new NamedPipeThermalSource(),
            sp.GetService<ISettingsStore>()));
        services.TryAddSingleton(sp => new MonitorWidgetsService(
            sp.GetRequiredService<PowerMonitorService>(),
            sp.GetRequiredService<ILocalizationService>(),
            sp.GetService<ISettingsStore>(),
            sp.GetService<IActivityHub>(),
            expandedFactory: svc => new MonitorWidgetsPanel(svc, sp.GetRequiredService<ILocalizationService>())));
        services.TryAddSingleton<ISystemMetricsSource, WindowsSystemMetricsSource>();
        services.TryAddSingleton<SystemMetricsService>();
        services.TryAddSingleton<INetworkDiskSource, WindowsNetworkDiskSource>();
        services.TryAddSingleton<NetworkDiskService>();
        services.TryAddSingleton<IGpuMetricsSource, WindowsGpuMetricsSource>();
        services.TryAddSingleton<GpuMonitorService>();
        services.TryAddSingleton<IUsbDeviceSource, WindowsUsbDeviceSource>();
        services.TryAddSingleton<UsbMonitorService>(sp => new UsbMonitorService(
            sp.GetRequiredService<IUsbDeviceSource>(),
            sp.GetService<IActivityHub>(),
            sp.GetService<ILocalizationService>()));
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

        var widgetsService = _services.GetService<MonitorWidgetsService>();
        if (widgetsService is not null)
        {
            await widgetsService.StartAsync(ct).ConfigureAwait(false);
        }

        var thermalService = _services.GetService<ThermalMonitorService>();
        if (thermalService is not null)
        {
            await thermalService.StartAsync(ct).ConfigureAwait(false);
        }

        var fanService = _services.GetService<FanControlService>();
        if (fanService is not null)
        {
            await fanService.StartAsync(ct).ConfigureAwait(false);
        }

        var metricsService = _services.GetService<SystemMetricsService>();
        var netDiskService = _services.GetService<NetworkDiskService>();
        var gpuService = _services.GetService<GpuMonitorService>();

        var usbService = _services.GetService<UsbMonitorService>();
        if (usbService is not null)
        {
            await usbService.StartAsync(ct).ConfigureAwait(false);
        }

        var trayHost = _services.GetRequiredService<ITrayHost>();
        RegisterSections(trayHost, monitorService, metricsService, netDiskService, usbService, gpuService, widgetsService, thermalService, fanService, localization);

        _languageChangedHandler = (_, _) => RegisterSections(trayHost, monitorService, metricsService, netDiskService, usbService, gpuService, widgetsService, thermalService, fanService, localization);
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

        if (_services?.GetService<FanControlService>() is { } fanService)
        {
            await fanService.StopAsync().ConfigureAwait(false);
        }

        if (_services?.GetService<ThermalMonitorService>() is { } thermalService)
        {
            await thermalService.StopAsync().ConfigureAwait(false);
        }

        if (_services?.GetService<MonitorWidgetsService>() is { } widgetsService)
        {
            await widgetsService.StopAsync().ConfigureAwait(false);
        }

        _services?.GetService<PowerMonitorService>()?.Stop();
        _services?.GetService<SystemMetricsService>()?.Stop();
        _services?.GetService<NetworkDiskService>()?.Stop();
        _services?.GetService<GpuMonitorService>()?.Stop();
        if (_services?.GetService<UsbMonitorService>() is { } usbService)
        {
            await usbService.StopAsync(ct).ConfigureAwait(false);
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

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_trayGate)
        {
            _traySectionRegistration?.Dispose();
            _traySectionRegistration = null;
        }
    }

    private void RegisterSections(
        ITrayHost trayHost,
        PowerMonitorService monitorService,
        SystemMetricsService? metricsService,
        NetworkDiskService? netDiskService,
        UsbMonitorService? usbService,
        GpuMonitorService? gpuService,
        MonitorWidgetsService? widgetsService,
        ThermalMonitorService? thermalService,
        FanControlService? fanService,
        ILocalizationService localization)
    {
        lock (_trayGate)
        {
            _traySectionRegistration?.Dispose();
            _traySectionRegistration = trayHost.RegisterSection(new TraySectionDescriptor(
                ModuleId,
                localization.GetString(ModuleId, "Power_SectionTitle"),
                Order: 20,
                () => BuildFlyoutContent(monitorService, metricsService, netDiskService, usbService, gpuService, widgetsService, thermalService, fanService, localization)));
        }
    }

    private static StackPanel BuildFlyoutContent(
        PowerMonitorService service,
        SystemMetricsService? metricsService,
        NetworkDiskService? netDiskService,
        UsbMonitorService? usbService,
        GpuMonitorService? gpuService,
        MonitorWidgetsService? widgetsService,
        ThermalMonitorService? thermalService,
        FanControlService? fanService,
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
            // Raised on a thread-pool timer: XamlRoot may only be read on the UI thread.
            panel.DispatcherQueue?.TryEnqueue(() =>
            {
                if (panel.XamlRoot?.IsHostVisible == true)
                {
                    ApplySnapshot(service.LatestSnapshot);
                }
            });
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
        if (widgetsService is not null)
        {
            panel.Children.Add(new MonitorWidgetsPanel(widgetsService, localization));
        }

        if (thermalService is not null)
        {
            panel.Children.Add(BuildThermalAndBadgeSection(thermalService, localization));
        }

        if (fanService is not null)
        {
            panel.Children.Add(new FanControlPanel(fanService, localization));
        }

        if (metricsService is not null)
        {
            panel.Children.Add(new Border
            {
                Height = 1,
                Margin = new Thickness(0, 2, 0, 2),
                Background = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"]
            });
            panel.Children.Add(BuildMetricsFlyoutContent(metricsService, localization));
        }

        if (netDiskService is not null)
        {
            panel.Children.Add(new Border
            {
                Height = 1,
                Margin = new Thickness(0, 2, 0, 2),
                Background = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"]
            });
            panel.Children.Add(BuildNetworkDiskPanel(netDiskService, localization));
        }

        if (usbService is not null)
        {
            panel.Children.Add(new Border
            {
                Height = 1,
                Margin = new Thickness(0, 2, 0, 2),
                Background = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"]
            });
            panel.Children.Add(BuildUsbPanel(usbService, localization));
        }

        if (gpuService is not null)
        {
            panel.Children.Add(new Border
            {
                Height = 1,
                Margin = new Thickness(0, 2, 0, 2),
                Background = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"]
            });
            panel.Children.Add(BuildGpuPanel(gpuService, localization));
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
        launchHelperBtn.Click += async (_, _) =>
        {
            if (ThermalMonitorService.TryLaunchElevatedHelper())
            {
                helperHintText.Visibility = Visibility.Collapsed;
                await Task.Delay(750);
                await thermalService.RefreshOnceAsync();
                return;
            }

            helperHintText.Text = ThermalMonitorService.IsHelperInstalled()
                ? localization.GetString(ModuleId, "Thermal_HelperDenied")
                : localization.GetString(ModuleId, "Thermal_HelperMissing");
            helperHintText.Visibility = Visibility.Visible;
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
            if (snap.Readings.Count == 0)
            {
                sensorsPanel.Children.Add(new TextBlock
                {
                    Text = localization.GetString(ModuleId, "Thermal_NoSensors"),
                    Opacity = 0.75,
                    TextWrapping = TextWrapping.Wrap
                });
                return;
            }

            foreach (var r in snap.Readings.Take(4))
            {
                sensorsPanel.Children.Add(CreateMetricRow(
                    new TextBlock { Text = r.Name, Opacity = 0.75 },
                    new TextBlock { Text = string.Create(CultureInfo.CurrentCulture, $"{r.Value:0.#} {r.Unit}"), HorizontalAlignment = HorizontalAlignment.Right }));
            }
        }

        void OnUpdated(object? sender, EventArgs e) => box.DispatcherQueue?.TryEnqueue(() =>
        {
            if (box.XamlRoot?.IsHostVisible == true)
            {
                Render();
            }
        });

        XamlRoot? trackedRoot = null;
        var thermalVisible = false;
        async Task UpdateThermalVisibilityAsync(bool isVisible)
        {
            if (isVisible == thermalVisible)
            {
                return;
            }

            thermalVisible = isVisible;
            await thermalService.SetFlyoutVisibleAsync(isVisible);
        }

        async void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
        {
            await UpdateThermalVisibilityAsync(sender.IsHostVisible);
            if (sender.IsHostVisible)
            {
                Render();
            }
        }

        box.Loaded += async (_, _) =>
        {
            thermalService.Updated += OnUpdated;
            if (box.XamlRoot is not null)
            {
                trackedRoot = box.XamlRoot;
                trackedRoot.Changed += OnRootChanged;
                await UpdateThermalVisibilityAsync(trackedRoot.IsHostVisible);
            }
            else
            {
                await UpdateThermalVisibilityAsync(true);
            }

            Render();
        };
        box.Unloaded += async (_, _) =>
        {
            thermalService.Updated -= OnUpdated;
            if (trackedRoot is not null)
            {
                trackedRoot.Changed -= OnRootChanged;
                trackedRoot = null;
            }

            await UpdateThermalVisibilityAsync(false);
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

    private static StackPanel BuildMetricsFlyoutContent(
        SystemMetricsService service,
        ILocalizationService localization)
    {
        var panel = new StackPanel { Spacing = 8 };

        var cpuLabel = new TextBlock { Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center };
        var cpuValue = new TextBlock { FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right };
        var refreshBtn = new Button
        {
            Padding = new Thickness(6, 4, 6, 4),
            Content = new FontIcon { Glyph = "\uE72C", FontSize = 13 }
        };
        ToolTipService.SetToolTip(refreshBtn, localization.GetString(ModuleId, "System_RefreshTooltip"));

        var cpuHeader = new Grid { ColumnSpacing = 8 };
        cpuHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cpuHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        cpuHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(cpuLabel, 0);
        Grid.SetColumn(cpuValue, 1);
        Grid.SetColumn(refreshBtn, 2);
        cpuHeader.Children.Add(cpuLabel);
        cpuHeader.Children.Add(cpuValue);
        cpuHeader.Children.Add(refreshBtn);

        var cpuBar = new ProgressBar { Minimum = 0, Maximum = 100 };

        var memLabel = new TextBlock { Text = localization.GetString(ModuleId, "System_MemoryLabel"), Opacity = 0.75 };
        var memValue = new TextBlock { FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right };
        var memHeader = CreateMetricRow(memLabel, memValue);
        var memBar = new ProgressBar { Minimum = 0, Maximum = 100 };

        var procHeader = new TextBlock
        {
            Text = localization.GetString(ModuleId, "System_TopProcessesLabel"),
            Opacity = 0.75,
            Margin = new Thickness(0, 2, 0, 0)
        };
        var procListPanel = new StackPanel { Spacing = 4 };

        void ApplyMetrics(SystemMetricsSnapshot snap)
        {
            var cpuFmt = CompositeFormat.Parse(localization.GetString(ModuleId, "System_CpuLabel"));
            cpuLabel.Text = string.Format(CultureInfo.CurrentCulture, cpuFmt, snap.LogicalProcessors);
            cpuValue.Text = string.Create(CultureInfo.CurrentCulture, $"{snap.CpuUsagePercent:0.#}%");
            cpuBar.Value = snap.CpuUsagePercent;

            var memFmt = CompositeFormat.Parse(localization.GetString(ModuleId, "System_MemoryFormat"));
            memValue.Text = snap.TotalMemoryBytes > 0
                ? string.Format(
                    CultureInfo.CurrentCulture,
                    memFmt,
                    SystemMetricsCalculator.FormatMemorySize(snap.UsedMemoryBytes),
                    SystemMetricsCalculator.FormatMemorySize(snap.TotalMemoryBytes),
                    snap.MemoryUsagePercent)
                : localization.GetString(ModuleId, "Power_UnknownValue");
            memBar.Value = snap.MemoryUsagePercent;

            procListPanel.Children.Clear();
            var procFmt = CompositeFormat.Parse(localization.GetString(ModuleId, "System_ProcessFormat"));
            foreach (var proc in snap.TopProcesses)
            {
                var nameText = new TextBlock { Text = proc.Name, TextTrimming = TextTrimming.CharacterEllipsis };
                var valText = new TextBlock
                {
                    Opacity = 0.8,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Text = string.Format(
                        CultureInfo.CurrentCulture,
                        procFmt,
                        proc.CpuPercent,
                        SystemMetricsCalculator.FormatMemorySize(proc.WorkingSetBytes))
                };
                procListPanel.Children.Add(CreateMetricRow(nameText, valText));
            }
        }

        void OnMetricsChanged(object? sender, EventArgs e)
        {
            // Raised on a thread-pool timer: XamlRoot may only be read on the UI thread.
            panel.DispatcherQueue?.TryEnqueue(() =>
            {
                if (panel.XamlRoot?.IsHostVisible == true)
                {
                    ApplyMetrics(service.LatestSnapshot);
                }
            });
        }

        XamlRoot? trackedRoot = null;
        var viewerRegistered = false;

        void UpdateViewerState(bool isVisible)
        {
            if (isVisible == viewerRegistered)
            {
                return;
            }

            viewerRegistered = isVisible;
            service.SetViewerActive(isVisible, sampleSynchronously: false);
        }

        void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
        {
            UpdateViewerState(sender.IsHostVisible);
            if (sender.IsHostVisible)
            {
                ApplyMetrics(service.LatestSnapshot);
            }
        }

        refreshBtn.Click += (_, _) => _ = Task.Run(service.SampleNow);

        panel.Loaded += (_, _) =>
        {
            service.SnapshotChanged += OnMetricsChanged;
            if (panel.XamlRoot is not null)
            {
                trackedRoot = panel.XamlRoot;
                trackedRoot.Changed += OnRootChanged;
                UpdateViewerState(trackedRoot.IsHostVisible);
            }
            else
            {
                UpdateViewerState(true);
            }

            ApplyMetrics(service.LatestSnapshot);
        };

        panel.Unloaded += (_, _) =>
        {
            service.SnapshotChanged -= OnMetricsChanged;
            if (trackedRoot is not null)
            {
                trackedRoot.Changed -= OnRootChanged;
                trackedRoot = null;
            }

            UpdateViewerState(false);
        };

        panel.Children.Add(cpuHeader);
        panel.Children.Add(cpuBar);
        panel.Children.Add(memHeader);
        panel.Children.Add(memBar);
        panel.Children.Add(procHeader);
        panel.Children.Add(procListPanel);
        return panel;
    }

    private static StackPanel BuildNetworkDiskPanel(
        NetworkDiskService service,
        ILocalizationService localization)
    {
        var panel = new StackPanel { Spacing = 8 };

        var adapterBox = new ComboBox { MinWidth = 140, HorizontalAlignment = HorizontalAlignment.Right };
        var speedText = new TextBlock { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var refreshBtn = new Button
        {
            Padding = new Thickness(6, 4, 6, 4),
            Content = new FontIcon { Glyph = "\uE72C", FontSize = 13 }
        };
        ToolTipService.SetToolTip(refreshBtn, localization.GetString(ModuleId, "NetDisk_RefreshTooltip"));

        var netHeader = new Grid { ColumnSpacing = 8 };
        netHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        netHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        netHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var netLabel = new TextBlock
        {
            Text = localization.GetString(ModuleId, "NetDisk_NetworkLabel"),
            Opacity = 0.75,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(netLabel, 0);
        Grid.SetColumn(adapterBox, 1);
        Grid.SetColumn(refreshBtn, 2);
        netHeader.Children.Add(netLabel);
        netHeader.Children.Add(adapterBox);
        netHeader.Children.Add(refreshBtn);

        var drivesLabel = new TextBlock { Text = localization.GetString(ModuleId, "NetDisk_DisksLabel"), Opacity = 0.75 };
        var drivesPanel = new StackPanel { Spacing = 6 };
        var syncingAdapters = false;
        string? lastAdapterSignature = null;

        void ApplySnapshot(NetworkDiskSnapshot snap)
        {
            var speedFmt = CompositeFormat.Parse(localization.GetString(ModuleId, "NetDisk_SpeedFormat"));
            speedText.Text = string.Format(
                CultureInfo.CurrentCulture,
                speedFmt,
                NetworkDiskCalculator.FormatThroughput(snap.DownloadBytesPerSec),
                NetworkDiskCalculator.FormatThroughput(snap.UploadBytesPerSec));

            var signature = string.Join("|", snap.Adapters.Select(a => $"{a.Id}:{a.Name}"));
            if (!string.Equals(signature, lastAdapterSignature, StringComparison.Ordinal))
            {
                lastAdapterSignature = signature;
                syncingAdapters = true;
                try
                {
                    adapterBox.Items.Clear();
                    adapterBox.Items.Add(new ComboBoxItem
                    {
                        Content = localization.GetString(ModuleId, "NetDisk_AllAdapters"),
                        Tag = string.Empty
                    });

                    var selectedIndex = 0;
                    for (var i = 0; i < snap.Adapters.Count; i++)
                    {
                        var adapter = snap.Adapters[i];
                        adapterBox.Items.Add(new ComboBoxItem { Content = adapter.Name, Tag = adapter.Id });
                        if (string.Equals(adapter.Id, snap.SelectedAdapterId, StringComparison.Ordinal))
                        {
                            selectedIndex = i + 1;
                        }
                    }

                    adapterBox.SelectedIndex = selectedIndex;
                }
                finally
                {
                    syncingAdapters = false;
                }
            }

            drivesPanel.Children.Clear();
            var driveFmt = CompositeFormat.Parse(localization.GetString(ModuleId, "NetDisk_DriveFreeFormat"));
            var removableSuffix = localization.GetString(ModuleId, "NetDisk_RemovableSuffix");
            foreach (var d in snap.Drives)
            {
                var rootName = d.RootPath.TrimEnd('\\');
                var title = string.IsNullOrWhiteSpace(d.Label) ? rootName : $"{d.Label} ({rootName})";
                if (d.DriveType == DriveType.Removable)
                {
                    title += removableSuffix;
                }

                var freeText = string.Format(
                    CultureInfo.CurrentCulture,
                    driveFmt,
                    NetworkDiskCalculator.FormatStorageSize(d.FreeBytes),
                    NetworkDiskCalculator.FormatStorageSize(d.TotalBytes));

                var rowPanel = new StackPanel { Spacing = 2 };
                rowPanel.Children.Add(CreateMetricRow(
                    new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = freeText, Opacity = 0.8, HorizontalAlignment = HorizontalAlignment.Right }));
                rowPanel.Children.Add(new ProgressBar { Minimum = 0, Maximum = 100, Value = d.UsedPercent });
                drivesPanel.Children.Add(rowPanel);
            }
        }

        adapterBox.SelectionChanged += (_, _) =>
        {
            if (syncingAdapters || adapterBox.SelectedItem is not ComboBoxItem item)
            {
                return;
            }

            var tag = item.Tag as string;
            service.SelectAdapter(string.IsNullOrEmpty(tag) ? null : tag);
        };

        void OnChanged(object? sender, EventArgs e)
        {
            // Raised on a thread-pool timer: XamlRoot may only be read on the UI thread.
            panel.DispatcherQueue?.TryEnqueue(() =>
            {
                if (panel.XamlRoot?.IsHostVisible == true)
                {
                    ApplySnapshot(service.LatestSnapshot);
                }
            });
        }

        XamlRoot? trackedRoot = null;
        var viewerRegistered = false;

        void UpdateViewerState(bool isVisible)
        {
            if (isVisible == viewerRegistered)
            {
                return;
            }

            viewerRegistered = isVisible;
            service.SetViewerActive(isVisible, sampleSynchronously: false);
        }

        void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
        {
            UpdateViewerState(sender.IsHostVisible);
            if (sender.IsHostVisible)
            {
                ApplySnapshot(service.LatestSnapshot);
            }
        }

        refreshBtn.Click += (_, _) => _ = Task.Run(service.SampleNow);

        panel.Loaded += (_, _) =>
        {
            service.SnapshotChanged += OnChanged;
            if (panel.XamlRoot is not null)
            {
                trackedRoot = panel.XamlRoot;
                trackedRoot.Changed += OnRootChanged;
                UpdateViewerState(trackedRoot.IsHostVisible);
            }
            else
            {
                UpdateViewerState(true);
            }

            ApplySnapshot(service.LatestSnapshot);
        };

        panel.Unloaded += (_, _) =>
        {
            service.SnapshotChanged -= OnChanged;
            if (trackedRoot is not null)
            {
                trackedRoot.Changed -= OnRootChanged;
                trackedRoot = null;
            }

            UpdateViewerState(false);
        };

        panel.Children.Add(netHeader);
        panel.Children.Add(speedText);
        panel.Children.Add(drivesLabel);
        panel.Children.Add(drivesPanel);
        return panel;
    }

    private static StackPanel BuildUsbPanel(UsbMonitorService usbService, ILocalizationService localization)
    {
        var panel = new StackPanel { Spacing = 4 };
        var headerText = new TextBlock { Opacity = 0.75 };
        var noticeText = new TextBlock { FontWeight = FontWeights.SemiBold, Visibility = Visibility.Collapsed };
        var listPanel = new StackPanel { Spacing = 2 };

        void RenderUsb()
        {
            var devices = usbService.GetDevices();
            var fmt = CompositeFormat.Parse(localization.GetString(ModuleId, "Usb_HeaderFormat"));
            headerText.Text = string.Format(CultureInfo.CurrentCulture, fmt, devices.Count);

            if (usbService.LastNotice is { } notice)
            {
                var status = notice.IsConnected
                    ? localization.GetString(ModuleId, "Usb_ConnectedNotice")
                    : localization.GetString(ModuleId, "Usb_DisconnectedNotice");
                noticeText.Text = $"{status}: {notice.Device.Name}";
                noticeText.Visibility = Visibility.Visible;
            }
            else
            {
                noticeText.Visibility = Visibility.Collapsed;
            }

            listPanel.Children.Clear();
            if (devices.Count == 0)
            {
                listPanel.Children.Add(new TextBlock
                {
                    Text = localization.GetString(ModuleId, "Usb_NoneConnected"),
                    Opacity = 0.65,
                    TextWrapping = TextWrapping.Wrap
                });
                return;
            }

            foreach (var d in devices)
            {
                var tag = UsbDeviceClassifier.ExtractHardwareIdTag(d.InstanceId);
                listPanel.Children.Add(CreateMetricRow(
                    new TextBlock { Text = d.Name, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = tag ?? d.Manufacturer ?? string.Empty, Opacity = 0.65, HorizontalAlignment = HorizontalAlignment.Right }));
            }
        }

        void OnUsbChanged(object? sender, EventArgs e)
        {
            // Raised on a thread-pool timer: XamlRoot may only be read on the UI thread.
            panel.DispatcherQueue?.TryEnqueue(() =>
            {
                if (panel.XamlRoot?.IsHostVisible == true)
                {
                    RenderUsb();
                }
            });
        }

        panel.Loaded += (_, _) =>
        {
            usbService.StateChanged += OnUsbChanged;
            RenderUsb();
        };

        panel.Unloaded += (_, _) => usbService.StateChanged -= OnUsbChanged;

        panel.Children.Add(headerText);
        panel.Children.Add(noticeText);
        panel.Children.Add(listPanel);
        return panel;
    }

    private static StackPanel BuildGpuPanel(GpuMonitorService gpuService, ILocalizationService localization)
    {
        var panel = new StackPanel { Spacing = 6 };
        var headerText = new TextBlock { Text = localization.GetString(ModuleId, "Gpu_Header"), Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center };
        var refreshBtn = new Button
        {
            Padding = new Thickness(6, 4, 6, 4),
            Content = new FontIcon { Glyph = "\uE72C", FontSize = 13 }
        };
        ToolTipService.SetToolTip(refreshBtn, localization.GetString(ModuleId, "Gpu_RefreshTooltip"));

        var headerRow = new Grid { ColumnSpacing = 8 };
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerRow.Children.Add(headerText);
        Grid.SetColumn(refreshBtn, 1);
        headerRow.Children.Add(refreshBtn);

        var adaptersPanel = new StackPanel { Spacing = 6 };

        void ApplyGpu(GpuSnapshot snap)
        {
            adaptersPanel.Children.Clear();
            if (snap.Adapters.Count == 0)
            {
                adaptersPanel.Children.Add(new TextBlock { Text = localization.GetString(ModuleId, "Gpu_NoneDetected"), Opacity = 0.65 });
                return;
            }

            var vramFmt = CompositeFormat.Parse(localization.GetString(ModuleId, "Gpu_VramFormat"));
            var sharedFmt = CompositeFormat.Parse(localization.GetString(ModuleId, "Gpu_SharedOnlyVramFormat"));
            foreach (var gpu in snap.Adapters)
            {
                var kind = gpu.IsIntegrated
                    ? localization.GetString(ModuleId, "Gpu_IntegratedTag")
                    : localization.GetString(ModuleId, "Gpu_DiscreteTag");
                var titleText = new TextBlock { Text = $"{gpu.Name} ({kind})", TextTrimming = TextTrimming.CharacterEllipsis };
                var utilText = new TextBlock
                {
                    Text = string.Create(CultureInfo.CurrentCulture, $"{gpu.UtilizationPercent:0.#}%"),
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Right
                };

                var vramText = gpu.DedicatedTotalBytes > 0
                    ? string.Format(
                        CultureInfo.CurrentCulture,
                        vramFmt,
                        GpuMetricsCalculator.FormatVramSize(gpu.DedicatedUsedBytes),
                        GpuMetricsCalculator.FormatVramSize(gpu.DedicatedTotalBytes),
                        GpuMetricsCalculator.FormatVramSize(gpu.SharedUsedBytes))
                    : string.Format(
                        CultureInfo.CurrentCulture,
                        sharedFmt,
                        GpuMetricsCalculator.FormatVramSize(gpu.DedicatedUsedBytes),
                        GpuMetricsCalculator.FormatVramSize(gpu.SharedUsedBytes));

                var card = new StackPanel { Spacing = 2 };
                card.Children.Add(CreateMetricRow(titleText, utilText));
                card.Children.Add(new ProgressBar { Minimum = 0, Maximum = 100, Value = gpu.UtilizationPercent });
                card.Children.Add(new TextBlock { Text = vramText, Opacity = 0.72, TextWrapping = TextWrapping.Wrap });
                adaptersPanel.Children.Add(card);
            }
        }

        void OnGpuChanged(object? sender, EventArgs e)
        {
            // Raised on a thread-pool timer: XamlRoot may only be read on the UI thread.
            panel.DispatcherQueue?.TryEnqueue(() =>
            {
                if (panel.XamlRoot?.IsHostVisible == true)
                {
                    ApplyGpu(gpuService.LatestSnapshot);
                }
            });
        }

        XamlRoot? trackedRoot = null;
        var viewerRegistered = false;
        void UpdateViewer(bool visible)
        {
            if (visible == viewerRegistered) { return; }
            viewerRegistered = visible;
            gpuService.SetViewerActive(visible, sampleSynchronously: false);
        }

        void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
        {
            UpdateViewer(sender.IsHostVisible);
            if (sender.IsHostVisible) { ApplyGpu(gpuService.LatestSnapshot); }
        }

        refreshBtn.Click += (_, _) => _ = Task.Run(gpuService.SampleNow);
        panel.Loaded += (_, _) =>
        {
            gpuService.SnapshotChanged += OnGpuChanged;
            if (panel.XamlRoot is not null)
            {
                trackedRoot = panel.XamlRoot;
                trackedRoot.Changed += OnRootChanged;
                UpdateViewer(trackedRoot.IsHostVisible);
            }
            else
            {
                UpdateViewer(true);
            }

            ApplyGpu(gpuService.LatestSnapshot);
        };

        panel.Unloaded += (_, _) =>
        {
            gpuService.SnapshotChanged -= OnGpuChanged;
            if (trackedRoot is not null) { trackedRoot.Changed -= OnRootChanged; trackedRoot = null; }
            UpdateViewer(false);
        };

        panel.Children.Add(headerRow);
        panel.Children.Add(adaptersPanel);
        return panel;
    }
}
