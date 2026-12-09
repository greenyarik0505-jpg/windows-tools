using System.Text;

namespace WindowsTools.Modules.Input;

/// <summary>
/// Represents a text snippet trigger and its replacement template.
/// </summary>
public sealed record TextSnippet(string Trigger, string Expansion, bool CaseSensitive = false);

/// <summary>
/// Tracks typed characters in a rolling buffer and expands matching snippet triggers.
/// </summary>
public sealed class SnippetExpander
{
    private readonly List<TextSnippet> _snippets = [];
    private readonly StringBuilder _buffer = new();
    private readonly int _maxBufferLength;

    /// <summary>
    /// Initializes a new instance of <see cref="SnippetExpander"/>.
    /// </summary>
    /// <param name="snippets">The snippets to expand.</param>
    /// <param name="maxBufferLength">Number of recently typed characters to remember (at least 8).</param>
    /// <exception cref="ArgumentException">
    /// A trigger is empty or longer than the buffer. An empty trigger would match after every keystroke,
    /// and a trigger longer than the buffer could never match.
    /// </exception>
    public SnippetExpander(IEnumerable<TextSnippet>? snippets = null, int maxBufferLength = 64)
    {
        _maxBufferLength = Math.Max(8, maxBufferLength);
        if (snippets is null)
        {
            return;
        }

        foreach (var snippet in snippets)
        {
            ArgumentNullException.ThrowIfNull(snippet, nameof(snippets));
            if (string.IsNullOrEmpty(snippet.Trigger))
            {
                throw new ArgumentException("Snippet triggers must not be empty.", nameof(snippets));
            }

            if (snippet.Trigger.Length > _maxBufferLength)
            {
                throw new ArgumentException(
                    $"Snippet trigger '{snippet.Trigger}' is longer than the {_maxBufferLength}-character buffer.",
                    nameof(snippets));
            }

            _snippets.Add(snippet);
        }
    }

    /// <summary>
    /// Appends a typed character and returns the matched snippet if the buffer ends with a trigger.
    /// </summary>
    public TextSnippet? OnCharacterTyped(char ch)
    {
        if (ch == '\b')
        {
            if (_buffer.Length > 0)
            {
                _buffer.Length--;
            }

            return null;
        }

        _buffer.Append(ch);
        if (_buffer.Length > _maxBufferLength)
        {
            _buffer.Remove(0, _buffer.Length - _maxBufferLength);
        }

        var current = _buffer.ToString();
        foreach (var snippet in _snippets)
        {
            var comparison = snippet.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            if (current.EndsWith(snippet.Trigger, comparison))
            {
                _buffer.Clear();
                return snippet;
            }
        }

        return null;
    }

    /// <summary>
    /// Clears the rolling typing buffer (for example, on focus change or mouse click).
    /// </summary>
    public void Reset() => _buffer.Clear();
}
