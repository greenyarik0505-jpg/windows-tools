using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace WindowsTools.Interop;

/// <summary>
/// Injects synthetic keyboard input with <c>SendInput</c>, for example when a mouse button is
/// remapped to a key combination.
/// </summary>
public static class InputInjectionInterop
{
    /// <summary>
    /// Sends a chord: every key is pressed in order and released in reverse order.
    /// </summary>
    /// <param name="virtualKeys">Win32 virtual-key codes, modifiers first and the main key last.</param>
    /// <returns><see langword="true"/> when Windows accepted every event.</returns>
    public static unsafe bool SendKeyChord(IReadOnlyList<int> virtualKeys)
    {
        ArgumentNullException.ThrowIfNull(virtualKeys);
        if (virtualKeys.Count == 0)
        {
            return false;
        }

        var inputs = new INPUT[virtualKeys.Count * 2];
        var index = 0;
        foreach (var key in virtualKeys)
        {
            inputs[index++] = KeyInput(key, down: true);
        }

        for (var i = virtualKeys.Count - 1; i >= 0; i--)
        {
            inputs[index++] = KeyInput(virtualKeys[i], down: false);
        }

        fixed (INPUT* pointer = inputs)
        {
            var sent = PInvoke.SendInput((uint)inputs.Length, pointer, Marshal.SizeOf<INPUT>());
            return sent == inputs.Length;
        }
    }

    private static INPUT KeyInput(int virtualKey, bool down) => new()
    {
        type = INPUT_TYPE.INPUT_KEYBOARD,
        Anonymous = new INPUT._Anonymous_e__Union
        {
            ki = new KEYBDINPUT
            {
                wVk = (VIRTUAL_KEY)virtualKey,
                dwFlags = down ? 0 : KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP,
            },
        },
    };
}
