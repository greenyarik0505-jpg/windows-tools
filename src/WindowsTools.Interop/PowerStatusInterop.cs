using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Power;

namespace WindowsTools.Interop;

/// <summary>
/// Recognized Windows power plan presets.
/// </summary>
public enum PowerPlanKind
{
    /// <inheritdoc/>
    Unknown = 0,
    /// <inheritdoc/>
    PowerSaver = 1,
    /// <inheritdoc/>
    Balanced = 2,
    /// <inheritdoc/>
    HighPerformance = 3,
    /// <inheritdoc/>
    Custom = 4
}

/// <summary>
/// Snapshot of system AC/battery state and active power plan.
/// </summary>
public sealed record SystemPowerSnapshot(
    bool HasBattery,
    bool IsOnAcPower,
    bool IsCharging,
    bool IsEnergySaverOn,
    int? ChargePercent,
    TimeSpan? TimeRemaining,
    PowerPlanKind PowerPlan)
{
    /// <summary>
    /// Unknown/unavailable power status snapshot.
    /// </summary>
    public static SystemPowerSnapshot Unknown { get; } = new(
        HasBattery: false,
        IsOnAcPower: true,
        IsCharging: false,
        IsEnergySaverOn: false,
        ChargePercent: null,
        TimeRemaining: null,
        PowerPlan: PowerPlanKind.Unknown);
}

/// <summary>
/// Abstraction over Win32 system power status and active power scheme queries.
/// </summary>
public interface IPowerStatusInterop
{
    /// <summary>
    /// Reads the current system power and battery status.
    /// </summary>
    SystemPowerSnapshot GetSystemPowerStatus();

    /// <summary>
    /// Attempts to switch the active Windows power plan preset.
    /// </summary>
    /// <param name="plan">Target power plan preset.</param>
    /// <returns><c>true</c> if Windows accepted the power scheme change; otherwise <c>false</c>.</returns>
    bool TrySetPowerPlan(PowerPlanKind plan);
}

/// <summary>
/// CsWin32-backed implementation of <see cref="IPowerStatusInterop"/>.
/// </summary>
public sealed class PowerStatusInterop : IPowerStatusInterop
{
    private static readonly Guid _powerSaverGuid = new("a1841308-3541-4fab-bc81-f71556f20b4a");
    private static readonly Guid _balancedGuid = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    private static readonly Guid _highPerformanceGuid = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");

    /// <inheritdoc />
    public SystemPowerSnapshot GetSystemPowerStatus()
    {
        if (!PInvoke.GetSystemPowerStatus(out SYSTEM_POWER_STATUS status))
        {
            return SystemPowerSnapshot.Unknown with { PowerPlan = ReadActivePowerPlan() };
        }

        var hasBattery = status.BatteryFlag != 128 &&
                         (status.BatteryFlag != 255 || status.BatteryLifePercent <= 100);
        var isOnAc = status.ACLineStatus == 1;
        var isCharging = hasBattery && (status.BatteryFlag & 8) != 0;
        var isEnergySaver = status.SystemStatusFlag != 0;
        int? chargePercent = hasBattery && status.BatteryLifePercent <= 100
            ? status.BatteryLifePercent
            : null;
        TimeSpan? timeRemaining = hasBattery && status.BatteryLifeTime != uint.MaxValue
            ? TimeSpan.FromSeconds(status.BatteryLifeTime)
            : null;

        return new SystemPowerSnapshot(
            HasBattery: hasBattery,
            IsOnAcPower: isOnAc,
            IsCharging: isCharging,
            IsEnergySaverOn: isEnergySaver,
            ChargePercent: chargePercent,
            TimeRemaining: timeRemaining,
            PowerPlan: ReadActivePowerPlan());
    }

    /// <inheritdoc />
    public bool TrySetPowerPlan(PowerPlanKind plan)
    {
        var guid = plan switch
        {
            PowerPlanKind.PowerSaver => _powerSaverGuid,
            PowerPlanKind.Balanced => _balancedGuid,
            PowerPlanKind.HighPerformance => _highPerformanceGuid,
            _ => Guid.Empty
        };

        if (guid == Guid.Empty)
        {
            return false;
        }

        var result = PInvoke.PowerSetActiveScheme(UserRootPowerKey: null, guid);
        return result == WIN32_ERROR.ERROR_SUCCESS;
    }

    private static unsafe PowerPlanKind ReadActivePowerPlan()
    {
        var result = PInvoke.PowerGetActiveScheme(UserRootPowerKey: null, out var activePtr);
        if (result != WIN32_ERROR.ERROR_SUCCESS || activePtr is null)
        {
            return PowerPlanKind.Unknown;
        }

        try
        {
            var active = *activePtr;
            if (active == _powerSaverGuid)
            {
                return PowerPlanKind.PowerSaver;
            }

            if (active == _balancedGuid)
            {
                return PowerPlanKind.Balanced;
            }

            if (active == _highPerformanceGuid)
            {
                return PowerPlanKind.HighPerformance;
            }

            return PowerPlanKind.Custom;
        }
        finally
        {
            PInvoke.LocalFree((HLOCAL)(void*)activePtr);
        }
    }
}
