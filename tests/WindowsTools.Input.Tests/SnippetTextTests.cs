using WindowsTools.Modules.Input;
using Xunit;

namespace WindowsTools.Input.Tests;

/// <summary>
/// Tests for snippet line parsing and key-to-character mapping.
/// </summary>
public sealed class SnippetTextTests
{
    /// <summary>
    /// Verifies: valid lines are parsed, while comments, empty lines and malformed lines are skipped.
    /// </summary>
    [Fact]
    public void ParserReadsTriggerEqualsExpansion()
    {
        var snippets = SnippetParser.Parse("# comment\nbrb=Be right back\n\nbad line\n=x\nsig=Best,");

        Assert.Equal(2, snippets.Count);
        Assert.Equal("brb", snippets[0].Trigger);
        Assert.Equal("Be right back", snippets[0].Expansion);
        Assert.Equal("sig", snippets[1].Trigger);
        Assert.Equal("Best,", snippets[1].Expansion);
    }

    /// <summary>
    /// Verifies: letters follow Shift, digits and space are mapped, and other keys are ignored.
    /// </summary>
    [Fact]
    public void CharacterMapHandlesLettersDigitsAndSpace()
    {
        Assert.Equal('a', TypedCharacterMap.GetCharacter(0x41, shiftHeld: false));
        Assert.Equal('A', TypedCharacterMap.GetCharacter(0x41, shiftHeld: true));
        Assert.Equal('7', TypedCharacterMap.GetCharacter(0x37, shiftHeld: false));
        Assert.Equal(' ', TypedCharacterMap.GetCharacter(0x20, shiftHeld: false));
        Assert.Null(TypedCharacterMap.GetCharacter(0x0D, shiftHeld: false));
    }
}
