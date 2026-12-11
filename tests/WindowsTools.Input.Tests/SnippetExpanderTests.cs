using WindowsTools.Modules.Input;
using Xunit;

namespace WindowsTools.Input.Tests;

/// <summary>
/// Tests for SnippetExpander.
/// </summary>
public sealed class SnippetExpanderTests
{
    /// <summary>
    /// Verifies: On character typed expands matching trigger and resets buffer.
    /// </summary>
    [Fact]
    public void OnCharacterTypedExpandsMatchingTriggerAndResetsBuffer()
    {
        var expander = new SnippetExpander([new TextSnippet(";sig", "Best regards,")]);

        Assert.Null(expander.OnCharacterTyped(';'));
        Assert.Null(expander.OnCharacterTyped('s'));
        Assert.Null(expander.OnCharacterTyped('i'));
        var match = expander.OnCharacterTyped('g');

        Assert.NotNull(match);
        Assert.Equal("Best regards,", match.Expansion);
    }

    /// <summary>
    /// Verifies: Backspace removes last character from buffer.
    /// </summary>
    [Fact]
    public void BackspaceRemovesLastCharacterFromBuffer()
    {
        var expander = new SnippetExpander([new TextSnippet(";hi", "Hello")]);

        expander.OnCharacterTyped(';');
        expander.OnCharacterTyped('x');
        expander.OnCharacterTyped('\b');
        expander.OnCharacterTyped('h');
        var match = expander.OnCharacterTyped('i');

        Assert.NotNull(match);
        Assert.Equal("Hello", match.Expansion);
    }

    /// <summary>
    /// Verifies: Constructor rejects empty or too long triggers.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("this-trigger-is-way-too-long")]
    public void ConstructorRejectsEmptyOrTooLongTriggers(string trigger)
    {
        Assert.Throws<ArgumentException>(() => new SnippetExpander([new TextSnippet(trigger, "x")], maxBufferLength: 8));
    }

    /// <summary>
    /// Verifies: Trigger as long as buffer still matches.
    /// </summary>
    [Fact]
    public void TriggerAsLongAsBufferStillMatches()
    {
        var expander = new SnippetExpander([new TextSnippet("12345678", "ok")], maxBufferLength: 8);
        TextSnippet? match = null;
        foreach (var ch in "0012345678")
        {
            match = expander.OnCharacterTyped(ch);
        }

        Assert.NotNull(match);
    }
}
