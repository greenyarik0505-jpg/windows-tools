using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Settings;
using WindowsTools.Core.Telemetry;

namespace WindowsTools.Modules.Monitor.Fans;

/// <summary>Fan control operating modes with mandatory thermal safety bounds.</summary>
public enum FanControlMode
{
    /// <summary>Controlled automatically by firmware/motherboard.</summary>
    SystemAuto = 0,
    /// <summary>Fixed manual duty percentage above the safety floor.</summary>
    ManualPercent = 1,
    /// <summary>Interpolated linear temperature-to-duty curve.</summary>
    TemperatureCurve = 2
}

/// <summary>Point on a temperature-to-fan-speed curve.</summary>
public sealed record FanCurvePoint(double TemperatureC, int DutyPercent);

/// <summary>Persisted fan control configuration.</summary>
public sealed class FanControlSettings
{
    /// <summary>Gets or sets the active control mode.</summary>
    public FanControlMode Mode { get; set; } = FanControlMode.SystemAuto;
    /// <summary>Gets or sets manual duty percentage (clamped to [25, 100]).</summary>
    public int ManualDutyPercent { get; set; } = 50;
    /// <summary>Gets or sets ordered temperature curve points.</summary>
    public List<FanCurvePoint> CurvePoints { get; set; } =
    [
        new(40, 30),
        new(60, 55),
        new(75, 80),
        new(85, 100)
    ];
}

/// <summary>Evaluated fan target command honoring safety floors and overheat auto-revert.</summary>
public sealed record FanTargetCommand(bool ReturnToSystemAuto, int TargetDutyPercent, bool EmergencyThermalOverride);

/// <summary>Pure safety evaluator for manual fan speed and temperature curves.</summary>
public static class FanCurveEvaluator
{
    /// <summary>Minimum allowed non-auto duty cycle to avoid stalling fans.</summary>
    public const int MinSafeDutyPercent = 25;

    /// <summary>Critical temperature threshold forcing immediate return to system automatic control.</summary>
    public const double EmergencyAutoTemperatureC = 85.0;

    /// <summary>Computes a safe fan command from <paramref name="settings"/> and current maximum temperature.</summary>
    public static FanTargetCommand Evaluate(FanControlSettings settings, double currentTempC)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (currentTempC >= EmergencyAutoTemperatureC)
        {
            return new FanTargetCommand(ReturnToSystemAuto: true, TargetDutyPercent: 100, EmergencyThermalOverride: true);
        }

        if (settings.Mode == FanControlMode.SystemAuto)
        {
            return new FanTargetCommand(ReturnToSystemAuto: true, TargetDutyPercent: 0, EmergencyThermalOverride: false);
        }

        if (settings.Mode == FanControlMode.ManualPercent)
        {
            return new FanTargetCommand(false, Math.Clamp(settings.ManualDutyPercent, MinSafeDutyPercent, 100), false);
        }

        var duty = InterpolateCurve(settings.CurvePoints, currentTempC);
        return new FanTargetCommand(false, Math.Clamp(duty, MinSafeDutyPercent, 100), false);
    }

    private static int InterpolateCurve(List<FanCurvePoint> rawPoints, double tempC)
    {
        if (rawPoints.Count == 0) { return MinSafeDutyPercent; }
        var pts = rawPoints.OrderBy(p => p.TemperatureC).ToList();
        if (tempC <= pts[0].TemperatureC) { return pts[0].DutyPercent; }
        if (tempC >= pts[^1].TemperatureC) { return pts[^1].DutyPercent; }

        for (var i = 0; i < pts.Count - 1; i++)
        {
            var a = pts[i];
            var b = pts[i + 1];
            if (tempC >= a.TemperatureC && tempC <= b.TemperatureC)
            {
                var span = Math.Max(0.1, b.TemperatureC - a.TemperatureC);
                var t = (tempC - a.TemperatureC) / span;
                return (int)Math.Round(a.DutyPercent + ((b.DutyPercent - a.DutyPercent) * t));
            }
        }

        return MinSafeDutyPercent;
    }
}

/// <summary>Applies safe fan curve policies and always returns control to the system when disabled.</summary>
public sealed class FanControlService : IAsyncDisposable
{
    internal const string SettingsSectionId = "monitor.fans";
    private readonly ISystemThermalSource _thermalSource;
    private readonly ISettingsStore? _settingsStore;
    private readonly Action<FanTargetCommand> _applyCommand;

    private FanControlSettings _settings = new();
    private SystemThermalSnapshot _snapshot = SystemThermalSnapshot.Unavailable;
    private FanTargetCommand _lastCommand = new(true, 0, false);

    /// <summary>Initializes a new instance of the <see cref="FanControlService"/> class.</summary>
    public FanControlService(
        ISystemThermalSource thermalSource,
        ISettingsStore? settingsStore = null,
        Action<FanTargetCommand>? applyCommand = null)
    {
        ArgumentNullException.ThrowIfNull(thermalSource);
        _thermalSource = thermalSource;
        _settingsStore = settingsStore;
        _applyCommand = applyCommand ?? (_ => { });
    }

    /// <summary>Raised when fan hardware availability or target speeds update.</summary>
    public event EventHandler? Updated;

    /// <summary>Gets whether hardware fan sensors and elevated control are available.</summary>
    public bool IsHardwareSupported =>
        _snapshot.HelperAvailable && _snapshot.Readings.Any(r => r.Kind == ThermalSensorKind.FanRpm);

    /// <summary>Gets current fan settings.</summary>
    public FanControlSettings Settings => _settings;

    /// <summary>Gets latest evaluated command.</summary>
    public FanTargetCommand LastCommand => _lastCommand;

    /// <summary>Gets latest observed fan RPM readings.</summary>
    public IReadOnlyList<ThermalSensorReading> FanReadings =>
        _snapshot.Readings.Where(r => r.Kind == ThermalSensorKind.FanRpm).ToList();

    /// <summary>Loads persisted fan settings and probes hardware support.</summary>
    public async Task StartAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_settingsStore is not null)
        {
            _settings = await _settingsStore.LoadAsync(SettingsSectionId, new FanControlSettings(), ct).ConfigureAwait(false);
        }

        await RefreshAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Evaluates sensors and updates fan target safely when supported.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        _snapshot = await _thermalSource.ReadSnapshotAsync(ct).ConfigureAwait(false);
        ApplyPolicy();
        Updated?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Updates fan mode or manual duty percentage and saves settings.</summary>
    public async Task UpdateSettingsAsync(FanControlMode mode, int manualDutyPercent, CancellationToken ct = default)
    {
        _settings = new FanControlSettings
        {
            Mode = mode,
            ManualDutyPercent = Math.Clamp(manualDutyPercent, FanCurveEvaluator.MinSafeDutyPercent, 100),
            CurvePoints = _settings.CurvePoints
        };
        if (_settingsStore is not null)
        {
            await _settingsStore.SaveAsync(SettingsSectionId, _settings, ct).ConfigureAwait(false);
        }

        ApplyPolicy();
        Updated?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Returns fan control to system firmware on module stop or exit.</summary>
    public Task StopAsync()
    {
        _lastCommand = new FanTargetCommand(true, 0, false);
        _applyCommand(_lastCommand);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private void ApplyPolicy()
    {
        if (!IsHardwareSupported)
        {
            _lastCommand = new FanTargetCommand(true, 0, false);
            return;
        }

        var maxTemp = _snapshot.Readings
            .Where(r => r.Kind is ThermalSensorKind.Cpu or ThermalSensorKind.Gpu)
            .Select(r => r.Value)
            .DefaultIfEmpty(45)
            .Max();

        _lastCommand = FanCurveEvaluator.Evaluate(_settings, maxTemp);
        _applyCommand(_lastCommand);
    }
}

/// <summary>Compact fan controls panel that hides controls with an explanation on unsupported hardware.</summary>
internal sealed class FanControlPanel : StackPanel
{
    public FanControlPanel(FanControlService service, ILocalizationService localization)
    {
        Spacing = 6;
        var header = new TextBlock { Text = localization.GetString(MonitorModule.ModuleId, "Fan_SectionHeader"), FontWeight = FontWeights.SemiBold, Opacity = 0.8 };
        var unsupportedText = new TextBlock { Text = localization.GetString(MonitorModule.ModuleId, "Fan_UnsupportedHelp"), Opacity = 0.75, TextWrapping = TextWrapping.Wrap };
        var controlsBox = new StackPanel { Spacing = 6, Visibility = Visibility.Collapsed };

        var rpmText = new TextBlock { Opacity = 0.8 };
        var modeBox = new ComboBox
        {
            ItemsSource = new[]
            {
                localization.GetString(MonitorModule.ModuleId, "Fan_Mode_Auto"),
                localization.GetString(MonitorModule.ModuleId, "Fan_Mode_Manual"),
                localization.GetString(MonitorModule.ModuleId, "Fan_Mode_Curve")
            },
            SelectedIndex = (int)service.Settings.Mode
        };
        var dutySlider = new Slider { Minimum = FanCurveEvaluator.MinSafeDutyPercent, Maximum = 100, Value = service.Settings.ManualDutyPercent };
        var targetText = new TextBlock { Opacity = 0.75 };

        modeBox.SelectionChanged += async (_, _) =>
        {
            if (modeBox.SelectedIndex >= 0) { await service.UpdateSettingsAsync((FanControlMode)modeBox.SelectedIndex, (int)dutySlider.Value); }
        };
        dutySlider.ValueChanged += async (_, _) =>
        {
            if (modeBox.SelectedIndex == (int)FanControlMode.ManualPercent) { await service.UpdateSettingsAsync(FanControlMode.ManualPercent, (int)dutySlider.Value); }
        };

        controlsBox.Children.Add(rpmText);
        controlsBox.Children.Add(modeBox);
        controlsBox.Children.Add(dutySlider);
        controlsBox.Children.Add(targetText);
        Children.Add(header);
        Children.Add(unsupportedText);
        Children.Add(controlsBox);

        void Render()
        {
            var supported = service.IsHardwareSupported;
            unsupportedText.Visibility = supported ? Visibility.Collapsed : Visibility.Visible;
            controlsBox.Visibility = supported ? Visibility.Visible : Visibility.Collapsed;
            if (!supported) { return; }

            rpmText.Text = string.Join(" · ", service.FanReadings.Take(3).Select(f => string.Create(CultureInfo.CurrentCulture, $"{f.Name}: {f.Value:0} {f.Unit}")));
            dutySlider.Visibility = service.Settings.Mode == FanControlMode.ManualPercent ? Visibility.Visible : Visibility.Collapsed;
            var cmd = service.LastCommand;
            targetText.Text = cmd.ReturnToSystemAuto
                ? (cmd.EmergencyThermalOverride ? localization.GetString(MonitorModule.ModuleId, "Fan_EmergencyAuto") : localization.GetString(MonitorModule.ModuleId, "Fan_Mode_Auto"))
                : string.Create(CultureInfo.CurrentCulture, $"{cmd.TargetDutyPercent}%");
        }

        void OnUpdated(object? sender, EventArgs e) => DispatcherQueue?.TryEnqueue(() =>
        {
            if (XamlRoot?.IsHostVisible == true)
            {
                Render();
            }
        });

        XamlRoot? trackedRoot = null;
        async void OnRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
        {
            if (sender.IsHostVisible)
            {
                Render();
                await service.RefreshAsync();
            }
        }

        Loaded += async (_, _) =>
        {
            service.Updated += OnUpdated;
            if (XamlRoot is not null)
            {
                trackedRoot = XamlRoot;
                trackedRoot.Changed += OnRootChanged;
            }

            Render();
            if (XamlRoot?.IsHostVisible ?? true)
            {
                await service.RefreshAsync();
            }
        };
        Unloaded += (_, _) =>
        {
            service.Updated -= OnUpdated;
            if (trackedRoot is not null)
            {
                trackedRoot.Changed -= OnRootChanged;
                trackedRoot = null;
            }
        };
        Render();
    }
}
