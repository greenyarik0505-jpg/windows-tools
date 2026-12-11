using System.Globalization;
using System.Text.Json.Serialization;

namespace WindowsTools.Core.Hotkeys;

/// <summary>
/// Represents a serializable global hotkey combination of modifiers and a Win32 virtual key code.
/// </summary>
/// <param name="Modifiers">Modifier keys held for the hotkey.</param>
/// <param name="VirtualKey">Win32 virtual key code (for example, <c>0x56</c> for <c>V</c>).</param>
public sealed record HotkeyGesture(HotkeyModifiers Modifiers, int VirtualKey)
{
    /// <summary>
    /// Gets an empty hotkey gesture representing an unassigned shortcut.
    /// </summary>
    public static HotkeyGesture Empty { get; } = new(HotkeyModifiers.None, 0);

    /// <summary>
    /// Gets a value indicating whether this gesture has no key assigned.
    /// </summary>
    [JsonIgnore]
    public bool IsEmpty => VirtualKey <= 0;

    /// <summary>
    /// Formats the gesture as a human-readable string such as <c>Ctrl+Shift+V</c>.
    /// </summary>
    public override string ToString()
    {
        if (IsEmpty)
        {
            return string.Empty;
        }

        var parts = new List<string>(5);
        if (Modifiers.HasFlag(HotkeyModifiers.Control))
        {
            parts.Add("Ctrl");
        }

        if (Modifiers.HasFlag(HotkeyModifiers.Alt))
        {
            parts.Add("Alt");
        }

        if (Modifiers.HasFlag(HotkeyModifiers.Shift))
        {
            parts.Add("Shift");
        }

        if (Modifiers.HasFlag(HotkeyModifiers.Win))
        {
            parts.Add("Win");
        }

        parts.Add(FormatVirtualKey(VirtualKey));
        return string.Join('+', parts);
    }

    /// <summary>
    /// Parses a string representation such as <c>Ctrl+Shift+V</c> into a <see cref="HotkeyGesture"/>.
    /// </summary>
    /// <param name="value">The string to parse.</param>
    /// <param name="gesture">When this method returns, contains the parsed gesture if successful.</param>
    /// <returns><see langword="true"/> if parsing succeeded; otherwise <see langword="false"/>.</returns>
    public static bool TryParse(string? value, out HotkeyGesture? gesture)
    {
        gesture = null;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var tokens = value.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
        {
            return false;
        }

        var modifiers = HotkeyModifiers.None;
        var virtualKey = 0;

        foreach (var token in tokens)
        {
            if (token.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("Control", StringComparison.OrdinalIgnoreCase))
            {
                modifiers |= HotkeyModifiers.Control;
            }
            else if (token.Equals("Alt", StringComparison.OrdinalIgnoreCase))
            {
                modifiers |= HotkeyModifiers.Alt;
            }
            else if (token.Equals("Shift", StringComparison.OrdinalIgnoreCase))
            {
                modifiers |= HotkeyModifiers.Shift;
            }
            else if (token.Equals("Win", StringComparison.OrdinalIgnoreCase) ||
                     token.Equals("Windows", StringComparison.OrdinalIgnoreCase))
            {
                modifiers |= HotkeyModifiers.Win;
            }
            else if (virtualKey == 0 && TryParseVirtualKey(token, out var parsedVk))
            {
                virtualKey = parsedVk;
            }
            else
            {
                return false;
            }
        }

        if (virtualKey <= 0)
        {
            return false;
        }

        gesture = new HotkeyGesture(modifiers, virtualKey);
        return true;
    }

    private static string FormatVirtualKey(int vk) => vk switch
    {
        >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        >= 0x30 and <= 0x39 => ((char)vk).ToString(),
        >= 0x70 and <= 0x87 => $"F{vk - 0x6F}",
        0x20 => "Space",
        0x0D => "Enter",
        0x1B => "Esc",
        0x09 => "Tab",
        0x08 => "Backspace",
        0x2E => "Delete",
        0x2D => "Insert",
        0x24 => "Home",
        0x23 => "End",
        0x21 => "PageUp",
        0x22 => "PageDown",
        0x25 => "Left",
        0x26 => "Up",
        0x27 => "Right",
        0x28 => "Down",
        _ => $"VK_0x{vk:X2}"
    };

    private static bool TryParseVirtualKey(string token, out int vk)
    {
        vk = 0;

        if (token.Length == 1)
        {
            var ch = char.ToUpperInvariant(token[0]);
            if (ch is (>= 'A' and <= 'Z') or (>= '0' and <= '9'))
            {
                vk = ch;
                return true;
            }
        }

        if ((token.StartsWith('F') || token.StartsWith('f')) &&
            int.TryParse(token[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var fNum) &&
            fNum is >= 1 and <= 24)
        {
            vk = 0x6F + fNum;
            return true;
        }

        if (token.StartsWith("VK_0x", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(token[5..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hexVk) &&
            hexVk > 0)
        {
            vk = hexVk;
            return true;
        }

        vk = token.ToUpperInvariant() switch
        {
            "SPACE" => 0x20,
            "ENTER" or "RETURN" => 0x0D,
            "ESC" or "ESCAPE" => 0x1B,
            "TAB" => 0x09,
            "BACKSPACE" or "BACK" => 0x08,
            "DELETE" or "DEL" => 0x2E,
            "INSERT" or "INS" => 0x2D,
            "HOME" => 0x24,
            "END" => 0x23,
            "PAGEUP" or "PGUP" => 0x21,
            "PAGEDOWN" or "PGDN" => 0x22,
            "LEFT" => 0x25,
            "UP" => 0x26,
            "RIGHT" => 0x27,
            "DOWN" => 0x28,
            _ => 0
        };

        return vk > 0;
    }
}
