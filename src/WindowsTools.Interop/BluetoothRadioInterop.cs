using Windows.Devices.Radios;

namespace WindowsTools.Interop;

/// <summary>
/// Reads and switches the Bluetooth radio, the same switch as in Quick Settings.
/// </summary>
public interface IBluetoothRadioInterop
{
    /// <summary>
    /// Gets whether the Bluetooth radio is on, or <c>null</c> when the PC has no Bluetooth radio.
    /// </summary>
    Task<bool?> GetIsOnAsync(CancellationToken ct = default);

    /// <summary>
    /// Turns the Bluetooth radio on or off.
    /// </summary>
    /// <returns><c>true</c> if Windows accepted the change; <c>false</c> if there is no radio or access was denied.</returns>
    Task<bool> SetIsOnAsync(bool isOn, CancellationToken ct = default);
}

/// <summary>
/// <c>Windows.Devices.Radios</c>-backed implementation of <see cref="IBluetoothRadioInterop"/>.
/// </summary>
/// <remarks>
/// Works in the unpackaged app: reading needs no permission, and <c>RequestAccessAsync</c> answers from the
/// user's radio privacy setting. When the user denies radio control the change returns <c>false</c>.
/// </remarks>
public sealed class BluetoothRadioInterop : IBluetoothRadioInterop
{
    /// <inheritdoc />
    public async Task<bool?> GetIsOnAsync(CancellationToken ct = default)
    {
        var radio = await FindRadioAsync(ct).ConfigureAwait(false);
        return radio is null ? null : radio.State == RadioState.On;
    }

    /// <inheritdoc />
    public async Task<bool> SetIsOnAsync(bool isOn, CancellationToken ct = default)
    {
        var access = await Radio.RequestAccessAsync().AsTask(ct).ConfigureAwait(false);
        if (access != RadioAccessStatus.Allowed)
        {
            return false;
        }

        var radio = await FindRadioAsync(ct).ConfigureAwait(false);
        if (radio is null)
        {
            return false;
        }

        var result = await radio.SetStateAsync(isOn ? RadioState.On : RadioState.Off).AsTask(ct).ConfigureAwait(false);
        return result == RadioAccessStatus.Allowed;
    }

    private static async Task<Radio?> FindRadioAsync(CancellationToken ct)
    {
        var radios = await Radio.GetRadiosAsync().AsTask(ct).ConfigureAwait(false);
        return radios.FirstOrDefault(radio => radio.Kind == RadioKind.Bluetooth);
    }
}
