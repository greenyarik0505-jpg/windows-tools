using Windows.Win32;
using Windows.Win32.System.Power;

namespace WindowsTools.Interop;

/// <summary>
/// Abstraction over Win32 thread execution state for keeping the system and display awake.
/// </summary>
public interface IPowerExecutionInterop
{
    /// <summary>
    /// Prevents the system from entering sleep, and optionally prevents the display from turning off.
    /// </summary>
    /// <param name="keepDisplayOn">Whether to also keep the display awake.</param>
    /// <returns><c>true</c> if the execution state was updated successfully.</returns>
    bool PreventSleep(bool keepDisplayOn);

    /// <summary>
    /// Restores the default thread execution state, allowing normal sleep behavior.
    /// </summary>
    /// <returns><c>true</c> if the execution state was restored successfully.</returns>
    bool RestoreDefault();
}

/// <summary>
/// CsWin32-backed implementation of <see cref="IPowerExecutionInterop"/>.
/// </summary>
public sealed class PowerExecutionInterop : IPowerExecutionInterop
{
    /// <inheritdoc />
    public bool PreventSleep(bool keepDisplayOn)
    {
        var flags = EXECUTION_STATE.ES_CONTINUOUS | EXECUTION_STATE.ES_SYSTEM_REQUIRED;
        if (keepDisplayOn)
        {
            flags |= EXECUTION_STATE.ES_DISPLAY_REQUIRED;
        }

        return PInvoke.SetThreadExecutionState(flags) != 0;
    }

    /// <inheritdoc />
    public bool RestoreDefault() =>
        PInvoke.SetThreadExecutionState(EXECUTION_STATE.ES_CONTINUOUS) != 0;
}
