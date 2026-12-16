using WindowsTools.Core.Settings;

namespace WindowsTools.Modules.Display;

/// <summary>
/// Persisted settings of the Display module under the <c>display</c> section.
/// </summary>
public sealed class DisplaySettings : IVersionedSettings
{
    /// <inheritdoc />
    public int SchemaVersion { get; set; } = 1;

    /// <summary>
    /// Gets or sets whether Bluetooth is turned off while the PC sleeps. Off by default.
    /// </summary>
    public bool TurnOffBluetoothDuringSleep { get; set; }
}
