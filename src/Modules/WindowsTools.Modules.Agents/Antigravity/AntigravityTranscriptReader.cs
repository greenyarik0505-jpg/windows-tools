using System.Text.Json;

namespace WindowsTools.Modules.Agents.Antigravity;

/// <summary>
/// Incrementally reads an Antigravity <c>transcript.jsonl</c> metadata log and keeps only
/// token counts, model identifier, and active tool name. Prompt, response, and thinking text are never retained.
/// </summary>
internal sealed class AntigravityTranscriptReader
{
    private readonly HashSet<long> _countedSteps = [];
    private long _offset;

    public AntigravityTranscriptReader(string path)
    {
        Path = path;
    }

    public string Path { get; }

    public TokenUsage Tokens { get; private set; }

    public string? Model { get; private set; }

    public string? PendingTool { get; private set; }

    /// <summary>
    /// Reads only lines appended since the previous call; a partial trailing line waits for the next poll.
    /// </summary>
    public void ReadNewLines()
    {
        using var stream = new FileStream(
            Path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 64 * 1024);

        if (stream.Length < _offset)
        {
            Reset();
        }

        if (stream.Length == _offset)
        {
            return;
        }

        stream.Seek(_offset, SeekOrigin.Begin);
        var buffer = new byte[stream.Length - _offset];
        var read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
        if (read <= 0)
        {
            return;
        }

        var lastNewline = Array.LastIndexOf(buffer, (byte)'\n', read - 1);
        if (lastNewline < 0)
        {
            return;
        }

        var start = 0;
        for (var i = 0; i <= lastNewline; i++)
        {
            if (buffer[i] != (byte)'\n')
            {
                continue;
            }

            var lineOffset = _offset + start;
            var lineSpan = buffer.AsSpan(start, i - start);
            if (!lineSpan.IsEmpty && lineSpan[^1] == (byte)'\r')
            {
                lineSpan = lineSpan[..^1];
            }

            if (!lineSpan.IsEmpty)
            {
                ParseLine(lineSpan, lineOffset);
            }

            start = i + 1;
        }

        _offset += lastNewline + 1;
    }

    private void Reset()
    {
        _offset = 0;
        _countedSteps.Clear();
        Tokens = default;
        Model = null;
        PendingTool = null;
    }

    private void ParseLine(ReadOnlySpan<byte> lineUtf8, long fallbackStepKey)
    {
        try
        {
            using var doc = JsonDocument.Parse(lineUtf8.ToArray());
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            if (root.TryGetProperty("model", out var modelProp) && modelProp.ValueKind == JsonValueKind.String)
            {
                var model = modelProp.GetString();
                if (!string.IsNullOrWhiteSpace(model))
                {
                    Model = model.Trim();
                }
            }

            var stepKey = root.TryGetProperty("step_index", out var stepProp) && stepProp.TryGetInt64(out var parsedStep)
                ? parsedStep
                : -fallbackStepKey - 1;

            var input = ReadNonNegativeInt64(root, "input_tokens");
            var output = ReadNonNegativeInt64(root, "output_tokens");
            var cacheRead = ReadNonNegativeInt64(root, "cache_read_tokens");
            if ((input > 0 || output > 0 || cacheRead > 0) && _countedSteps.Add(stepKey))
            {
                Tokens += new TokenUsage(input, output, 0, cacheRead);
            }

            var type = root.TryGetProperty("type", out var typeProp) && typeProp.ValueKind == JsonValueKind.String
                ? typeProp.GetString()
                : null;
            var status = root.TryGetProperty("status", out var statusProp) && statusProp.ValueKind == JsonValueKind.String
                ? statusProp.GetString()
                : null;

            string? lastTool = null;
            if (root.TryGetProperty("tool_calls", out var toolsProp) && toolsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var tool in toolsProp.EnumerateArray())
                {
                    if (tool.ValueKind == JsonValueKind.Object &&
                        tool.TryGetProperty("name", out var nameProp) &&
                        nameProp.ValueKind == JsonValueKind.String)
                    {
                        var name = nameProp.GetString();
                        if (!string.IsNullOrWhiteSpace(name))
                        {
                            lastTool = name.Trim();
                        }
                    }
                }
            }

            if (!string.IsNullOrEmpty(lastTool) && !string.Equals(status, "DONE", StringComparison.OrdinalIgnoreCase))
            {
                PendingTool = lastTool;
            }
            else if (string.Equals(type, "USER_INPUT", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(status, "DONE", StringComparison.OrdinalIgnoreCase))
            {
                PendingTool = null;
            }
        }
        catch (JsonException)
        {
            // Ignore malformed or partial JSONL lines.
        }
    }

    private static long ReadNonNegativeInt64(JsonElement obj, string name)
    {
        if (obj.TryGetProperty(name, out var prop) && prop.TryGetInt64(out var value))
        {
            return Math.Max(0, value);
        }

        return 0;
    }
}
