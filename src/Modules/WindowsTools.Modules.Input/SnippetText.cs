namespace WindowsTools.Modules.Input;

/// <summary>
/// Parses the user's snippet text: one <c>trigger=expansion</c> per line (#76).
/// </summary>
public static class SnippetParser
{
    /// <summary>
    /// Parses lines of <c>trigger=expansion</c>. Empty lines and lines starting with <c>#</c> are
    /// skipped, and lines without <c>=</c> or with an empty trigger are ignored.
    /// </summary>
    public static IReadOnlyList<TextSnippet> Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var snippets = new List<TextSnippet>();
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#'))
            {
                continue;
            }

            var separator = line.IndexOf('=', StringComparison.Ordinal);
            if (separator <= 0)
            {
                continue;
            }

            var trigger = line[..separator].Trim();
            if (trigger.Length == 0)
            {
                continue;
            }

            snippets.Add(new TextSnippet(trigger, line[(separator + 1)..]));
        }

        return snippets;
    }
}

/// <summary>
/// Maps a key press to the character it would type, for the snippet buffer (#76).
/// Only characters that are the same on every keyboard layout are mapped.
/// </summary>
public static class TypedCharacterMap
{
    /// <summary>
    /// Returns the character for a virtual key, or <see langword="null"/> when it is not tracked.
    /// </summary>
    /// <param name="virtualKey">Win32 virtual-key code.</param>
    /// <param name="shiftHeld">Whether Shift is held.</param>
    public static char? GetCharacter(int virtualKey, bool shiftHeld) => virtualKey switch
    {
        >= 0x41 and <= 0x5A => shiftHeld
            ? char.ToUpperInvariant((char)virtualKey)
            : char.ToLowerInvariant((char)virtualKey),
        >= 0x30 and <= 0x39 => (char)virtualKey,
        0x20 => ' ',
        _ => null
    };
}
