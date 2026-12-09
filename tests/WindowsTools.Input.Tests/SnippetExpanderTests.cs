using WindowsTools.Modules.Input;

namespace WindowsTools.Input.Tests;

public sealed class SnippetExpanderTests
{
    [Fact]
    public void OnCharacterTyped_ExpandsMatchingTrigger_AndResetsBuffer()
    {
        var expander = new SnippetExpander([new TextSnippet(";sig", "Best regards,")]);

        Assert.Null(expander.OnCharacterTyped(';'));
        Assert.Null(expander.OnCharacterTyped('s'));
        Assert.Null(expander.OnCharacterTyped('i'));
        var match = expander.OnCharacterTyped('g');

        Assert.NotNull(match);
        Assert.Equal("Best regards,", match.Expansion);
    }

    [Fact]
    public void Backspace_RemovesLastCharacterFromBuffer()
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
}
