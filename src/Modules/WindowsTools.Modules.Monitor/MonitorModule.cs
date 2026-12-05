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
using WindowsTools.Core.Tray;
using WindowsTools.Interop;
using WindowsTools.Modules.Monitor.Power;

namespace WindowsTools.Modules.Monitor;

/// <summary>
/// System monitoring module providing live power mode and battery telemetry in the tray flyout.
/// </summary>
public sealed class MonitorModule : IModule, IDisposable
{
    internal const string ModuleId = "monitor";

    private IServiceProvider? _services;
    private IDisposable? _traySectionRegistration;

    /// <inheritdoc />
    public ModuleMetadata Metadata { get; } = new(
        Name: "System Monitor",
        Description: "Power status, battery health, and power mode monitor.",
        IconGlyph: "\uEBA3",
        IsExperimental: false,
        RequiresAdmin: false,
        EnabledByDefault: true);

    /// <inheritdoc />
    public string Id => ModuleId;

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IPowerStatusInterop, PowerStatusInterop>();
        services.TryAddSingleton<IBatteryReportReader, WindowsBatteryReportReader>();
        services.TryAddSingleton<PowerMonitorService>();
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
        await monitorService.RefreshAsync(ct).ConfigureAwait(false);

        var trayHost = _services.GetRequiredService<ITrayHost>();
        _traySectionRegistration = trayHost.RegisterSection(new TraySectionDescriptor(
            ModuleId,
            localization.GetString(ModuleId, "Power_SectionTitle"),
            Order: 20,
            () => BuildFlyoutContent(monitorService, localization)));
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken ct)
    {
        _traySectionRegistration?.Dispose();
        _traySectionRegistration = null;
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

    /// <inheritdoc />
    public void Dispose()
    {
        _traySectionRegistration?.Dispose();
        _traySectionRegistration = null;
    }

    private static StackPanel BuildFlyoutContent(
        PowerMonitorService service,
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

        // Power plan controls — always shown for laptops and desktops.
        var planCombo = new ComboBox
        {
            Header = localization.GetString(ModuleId, "Power_ModeLabel"),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var planItems = new (PowerPlanKind Kind, string Text)[]
        {
            (PowerPlanKind.PowerSaver, localization.GetString(ModuleId, "Power_Plan_PowerSaver")),
            (PowerPlanKind.Balanced, localization.GetString(ModuleId, "Power_Plan_Balanced")),
            (PowerPlanKind.HighPerformance, localization.GetString(ModuleId, "Power_Plan_HighPerformance"))
        };
        foreach (var (_, text) in planItems)
        {
            planCombo.Items.Add(text);
        }

        var refreshButton = new Button
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Padding = new Thickness(8, 6, 8, 6),
            Content = new FontIcon { Glyph = "\uE72C", FontSize = 14 }
        };
        ToolTipService.SetToolTip(refreshButton, localization.GetString(ModuleId, "Power_RefreshTooltip"));

        var controlsGrid = new Grid { ColumnSpacing = 8 };
        controlsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        controlsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(planCombo, 0);
        Grid.SetColumn(refreshButton, 1);
        controlsGrid.Children.Add(planCombo);
        controlsGrid.Children.Add(refreshButton);

        var energySaverBadge = new TextBlock
        {
            Text = localization.GetString(ModuleId, "Power_EnergySaverActive"),
            Visibility = Visibility.Collapsed,
            Foreground = (Brush)Application.Current.Resources["SystemFillColorCautionBrush"]
        };

        var customPlanNote = new TextBlock
        {
            Opacity = 0.75,
            Visibility = Visibility.Collapsed
        };

        var isSyncingPlan = false;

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

            energySaverBadge.Visibility = snapshot.System.IsEnergySaverOn
                ? Visibility.Visible
                : Visibility.Collapsed;

            isSyncingPlan = true;
            try
            {
                var matchedIndex = -1;
                for (var i = 0; i < planItems.Length; i++)
                {
                    if (planItems[i].Kind == snapshot.System.PowerPlan)
                    {
                        matchedIndex = i;
                        break;
                    }
                }

                planCombo.SelectedIndex = matchedIndex;
                if (matchedIndex < 0 && snapshot.System.PowerPlan != PowerPlanKind.Unknown)
                {
                    var customFormat = CompositeFormat.Parse(localization.GetString(ModuleId, "Power_Plan_ActiveCustomFormat"));
                    customPlanNote.Text = string.Format(
                        CultureInfo.CurrentCulture,
                        customFormat,
                        localization.GetString(ModuleId, "Power_Plan_Custom"));
                    customPlanNote.Visibility = Visibility.Visible;
                }
                else
                {
                    customPlanNote.Visibility = Visibility.Collapsed;
                }
            }
            finally
            {
                isSyncingPlan = false;
            }
        }

        planCombo.SelectionChanged += async (_, _) =>
        {
            if (isSyncingPlan || planCombo.SelectedIndex < 0 || planCombo.SelectedIndex >= planItems.Length)
            {
                return;
            }

            var targetPlan = planItems[planCombo.SelectedIndex].Kind;
            await service.SetPowerPlanAsync(targetPlan);
        };

        refreshButton.Click += async (_, _) => await service.RefreshAsync();

        var pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };

        void OnSnapshotChanged(object? sender, EventArgs e)
        {
            panel.DispatcherQueue?.TryEnqueue(() => ApplySnapshot(service.LatestSnapshot));
        }

        void OnPollTick(object? sender, object e)
        {
            _ = service.RefreshAsync();
        }

        panel.Loaded += async (_, _) =>
        {
            service.SnapshotChanged += OnSnapshotChanged;
            pollTimer.Tick += OnPollTick;
            pollTimer.Start();
            ApplySnapshot(service.LatestSnapshot);
            await service.RefreshAsync();
        };

        panel.Unloaded += (_, _) =>
        {
            pollTimer.Stop();
            pollTimer.Tick -= OnPollTick;
            service.SnapshotChanged -= OnSnapshotChanged;
        };

        panel.Children.Add(batteryPanel);
        panel.Children.Add(energySaverBadge);
        panel.Children.Add(controlsGrid);
        panel.Children.Add(customPlanNote);
        return panel;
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
