using WindowsTools.Interop;

namespace WindowsTools.Modules.Input;

/// <summary>
/// Turns pointer acceleration off while enabled and restores the user's original values afterwards (#79).
/// </summary>
public sealed class PointerAccelerationService
{
    private (int Threshold1, int Threshold2, int Acceleration)? _original;

    /// <summary>
    /// Gets a value indicating whether acceleration is currently turned off by this service.
    /// </summary>
    public bool IsApplied => _original is not null;

    /// <summary>
    /// Remembers the current acceleration and turns it off.
    /// </summary>
    public void Apply()
    {
        if (_original is not null)
        {
            return;
        }

        var current = PointerInterop.GetAcceleration();
        _original = current;
        if (current.Acceleration != 0)
        {
            _ = PointerInterop.SetAcceleration(current.Threshold1, current.Threshold2, 0);
        }
    }

    /// <summary>
    /// Restores the acceleration values that were active before <see cref="Apply"/>.
    /// </summary>
    public void Restore()
    {
        if (_original is not { } original)
        {
            return;
        }

        _ = PointerInterop.SetAcceleration(original.Threshold1, original.Threshold2, original.Acceleration);
        _original = null;
    }
}
