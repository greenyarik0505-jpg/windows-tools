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

    /// <summary>
    /// Sends one wheel step.
    /// </summary>
    /// <param name="delta">Wheel delta; positive means up for vertical and left for horizontal.</param>
    /// <param name="horizontal">Whether to scroll horizontally.</param>
    /// <returns><see langword="true"/> when Windows accepted the event.</returns>
    public static unsafe bool SendMouseWheel(int delta, bool horizontal)
    {
        var input = new INPUT
        {
            type = INPUT_TYPE.INPUT_MOUSE,
            Anonymous = new INPUT._Anonymous_e__Union
            {
                mi = new MOUSEINPUT
                {
                    mouseData = (uint)delta,
                    dwFlags = horizontal ? MOUSE_EVENT_FLAGS.MOUSEEVENTF_HWHEEL : MOUSE_EVENT_FLAGS.MOUSEEVENTF_WHEEL,
                },
            },
        };

        return PInvoke.SendInput(1, &input, Marshal.SizeOf<INPUT>()) == 1;
    }

    /// <summary>
    /// Sends one key press or release.
    /// </summary>
    public static unsafe bool SendKey(int virtualKey, bool down)
    {
        var input = KeyInput(virtualKey, down);
        return PInvoke.SendInput(1, &input, Marshal.SizeOf<INPUT>()) == 1;
    }

    /// <summary>
    /// Types text as Unicode characters, independent of the active keyboard layout.
    /// </summary>
    public static unsafe bool SendText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0)
        {
            return true;
        }

        var inputs = new INPUT[text.Length * 2];
        var index = 0;
        foreach (var ch in text)
        {
            inputs[index++] = UnicodeInput(ch, down: true);
            inputs[index++] = UnicodeInput(ch, down: false);
        }

        fixed (INPUT* pointer = inputs)
        {
            return PInvoke.SendInput((uint)inputs.Length, pointer, Marshal.SizeOf<INPUT>()) == inputs.Length;
        }
    }

    /// <summary>
    /// Sends <paramref name="count"/> Backspace presses.
    /// </summary>
    public static bool SendBackspaces(int count)
    {
        for (var i = 0; i < count; i++)
        {
            if (!SendKeyChord([0x08]))
            {
                return false;
            }
        }

        return true;
    }

    private static INPUT UnicodeInput(char ch, bool down) => new()
    {
        type = INPUT_TYPE.INPUT_KEYBOARD,
        Anonymous = new INPUT._Anonymous_e__Union
        {
            ki = new KEYBDINPUT
            {
                wVk = (VIRTUAL_KEY)0,
                wScan = ch,
                dwFlags = KEYBD_EVENT_FLAGS.KEYEVENTF_UNICODE |
                    (down ? 0 : KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP),
            },
        },
    };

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
