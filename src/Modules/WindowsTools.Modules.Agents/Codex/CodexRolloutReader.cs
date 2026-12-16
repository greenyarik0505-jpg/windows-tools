using System.Buffers;
using System.Globalization;
using System.Text.Json;

namespace WindowsTools.Modules.Agents.Codex;

/// <summary>
/// Incrementally reads one Codex rollout (<c>sessions/YYYY/MM/DD/rollout-*.jsonl</c>) and keeps only metadata:
/// working directory, model, cumulative tokens, turn state and the tool in progress. Message text, tool
/// arguments and outputs are never retained.
/// </summary>
internal sealed class CodexRolloutReader
{
    private const int _chunkSize = 256 * 1024;

    // Codex itself refuses rollout lines above 16 MiB; anything larger is not a record we can use.
    private const int _maxLineBytes = 16 * 1024 * 1024;

    // The first line (session_meta) carries the system prompt, so it can be tens of kilobytes.
    private const int _maxFirstLineBytes = 1024 * 1024;

    private readonly long _initialTailBytes;
    private long _offset;
    private bool _started;
    private bool _skipToNextLine;

    /// <param name="path">Rollout path.</param>
    /// <param name="initialTailBytes">
    /// On the first read of a large rollout only this many trailing bytes are parsed. Tokens are cumulative
    /// and state is taken from the latest turn events, so older lines add nothing.
    /// </param>
    public CodexRolloutReader(string path, long initialTailBytes = 4 * 1024 * 1024)
    {
        Path = path;
        _initialTailBytes = initialTailBytes;
    }

    public string Path { get; }

    public string? Cwd { get; private set; }

    public string? Model { get; private set; }

    public TokenUsage Tokens { get; private set; }

    /// <summary>Gets a value indicating whether a turn has started and not yet completed or been aborted.</summary>
    public bool IsWorking { get; private set; }

    /// <summary>Gets the tool the model called and whose output has not been written yet.</summary>
    public string? PendingTool { get; private set; }

    /// <summary>Gets a value indicating whether the thread was spawned by another thread (a sub-agent).</summary>
    public bool IsSubagent { get; private set; }

    public DateTimeOffset? StartedAt { get; private set; }

    /// <summary>Gets the plan limit windows from the latest <c>token_count</c> event that carried them.</summary>
    public IReadOnlyList<PlanLimitWindow>? RateLimits { get; private set; }

    public DateTimeOffset? LastEventAt { get; private set; }

    /// <summary>
    /// Reads lines appended since the previous call. A partially written last line is left for the next call.
    /// </summary>
    public void ReadNewLines()
    {
        using var stream = new FileStream(
            Path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 0);

        var length = stream.Length;
        if (length < _offset)
        {
            // Rewritten (for example compacted or rolled back); start over.
            Reset();
        }

        if (!_started)
        {
            _started = true;
            if (length > _initialTailBytes)
            {
                ReadFirstLine(stream);
                _offset = length - _initialTailBytes;
                _skipToNextLine = true;
            }
        }

        if (length == _offset)
        {
            return;
        }

        stream.Seek(_offset, SeekOrigin.Begin);
        var chunk = ArrayPool<byte>.Shared.Rent(_chunkSize);
        var line = new ArrayBufferWriter<byte>();
        var position = _offset;
        var consumed = _offset;
        var oversized = false;
        try
        {
            int read;
            while ((read = stream.Read(chunk, 0, _chunkSize)) > 0)
            {
                var span = chunk.AsSpan(0, read);
                while (!span.IsEmpty)
                {
                    var newline = span.IndexOf((byte)'\n');
                    var part = newline < 0 ? span : span[..newline];
                    if (!_skipToNextLine && !oversized)
                    {
                        if (line.WrittenCount + part.Length > _maxLineBytes)
                        {
                            oversized = true;
                            line.Clear();
                        }
                        else if (newline >= 0 && line.WrittenCount == 0)
                        {
                            ProcessLine(part);
                        }
                        else
                        {
                            line.Write(part);
                            if (newline >= 0)
                            {
                                ProcessLine(line.WrittenSpan);
                            }
                        }
                    }

                    if (newline < 0)
                    {
                        position += span.Length;
                        break;
                    }

                    line.Clear();
                    oversized = false;
                    _skipToNextLine = false;
                    position += newline + 1;
                    consumed = position;
                    span = span[(newline + 1)..];
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }

        _offset = consumed;
    }

    internal void ProcessLine(ReadOnlySpan<byte> utf8Line)
    {
        JsonDocument doc;
        try
        {
            var reader = new Utf8JsonReader(utf8Line);
            doc = JsonDocument.ParseValue(ref reader);
        }
        catch (JsonException)
        {
            // Unknown or corrupted line: skip it, never fail the whole rollout.
            return;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("payload", out var payload)
                || payload.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            if (TryGetTimestamp(root, "timestamp") is { } timestamp)
            {
                LastEventAt = timestamp;
            }

            switch (GetString(root, "type"))
            {
                case "session_meta":
                    Cwd ??= GetString(payload, "cwd");
                    StartedAt ??= TryGetTimestamp(payload, "timestamp");
                    IsSubagent = !string.IsNullOrEmpty(GetString(payload, "parent_thread_id"));
                    break;
                case "turn_context":
                    Cwd = GetString(payload, "cwd") ?? Cwd;
                    Model = GetString(payload, "model") ?? Model;
                    break;
                case "token_usage_record":
                    Model = GetString(payload, "model") ?? Model;
                    ReadUsage(payload, "thread_token_usage");
                    break;
                case "event_msg":
                    ProcessEvent(payload);
                    break;
                case "response_item":
                    ProcessResponseItem(payload);
                    break;
                default:
                    break;
            }
        }
    }

    private void ProcessEvent(JsonElement payload)
    {
        switch (GetString(payload, "type"))
        {
            // Older Codex versions wrote "task_*"; newer ones accept "turn_*" as aliases.
            case "task_started" or "turn_started":
                IsWorking = true;
                PendingTool = null;
                break;
            case "task_complete" or "turn_complete" or "turn_aborted":
                IsWorking = false;
                PendingTool = null;
                break;
            case "token_count":
                if (payload.TryGetProperty("info", out var info) && info.ValueKind == JsonValueKind.Object)
                {
                    ReadUsage(info, "total_token_usage");
                }

                ReadRateLimits(payload);
                break;
            default:
                break;
        }
    }

    private void ProcessResponseItem(JsonElement payload)
    {
        var type = GetString(payload, "type");
        if (type is "function_call" or "custom_tool_call")
        {
            // Only the tool name; "arguments" and "input" hold command text and are never read.
            PendingTool = GetString(payload, "name") ?? PendingTool;
        }
        else if (type is "function_call_output" or "custom_tool_call_output")
        {
            PendingTool = null;
        }
    }

    // Codex counts are cumulative for the thread. Input includes cached input, so it is split here
    // to match the Claude convention where the cache counters are separate.
    private void ReadUsage(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var usage) || usage.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var input = GetLong(usage, "input_tokens");
        var cached = Math.Max(0, GetLong(usage, "cached_input_tokens"));
        Tokens = new TokenUsage(
            Input: Math.Max(0, input - cached),
            Output: Math.Max(0, GetLong(usage, "output_tokens")),
            CacheCreation: 0,
            CacheRead: cached);
    }

    // Codex writes the plan's own limits ("codex", or no id in older versions) and sometimes extra per-model limits;
    // only the plan's own are shown. See RateLimitSnapshot in codex-rs/protocol/src/protocol.rs.
    private void ReadRateLimits(JsonElement payload)
    {
        if (!payload.TryGetProperty("rate_limits", out var limits) || limits.ValueKind != JsonValueKind.Object
            || GetString(limits, "limit_id") is { } limitId && limitId != "codex")
        {
            return;
        }

        var observed = LastEventAt ?? DateTimeOffset.UtcNow;
        var windows = new List<PlanLimitWindow>(2);
        foreach (var id in (ReadOnlySpan<string>)["primary", "secondary"])
        {
            if (!limits.TryGetProperty(id, out var window) || window.ValueKind != JsonValueKind.Object
                || !window.TryGetProperty("used_percent", out var used) || !used.TryGetDouble(out var usedPercent))
            {
                continue;
            }

            // Newer versions write an absolute "resets_at" (Unix seconds); older ones "resets_in_seconds".
            DateTimeOffset? resetsAt = GetLong(window, "resets_at") is > 0 and var at ? DateTimeOffset.FromUnixTimeSeconds(at)
                : GetLong(window, "resets_in_seconds") is > 0 and var inSeconds ? observed.AddSeconds(inSeconds)
                : null;
            var minutes = GetLong(window, "window_minutes");
            windows.Add(new PlanLimitWindow(id, usedPercent, minutes is > 0 and <= int.MaxValue ? (int)minutes : null, resetsAt, observed));
        }

        if (windows.Count > 0)
        {
            RateLimits = windows;
        }
    }

    private void ReadFirstLine(FileStream stream)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(_maxFirstLineBytes);
        try
        {
            stream.Seek(0, SeekOrigin.Begin);
            var read = stream.ReadAtLeast(buffer.AsSpan(0, _maxFirstLineBytes), _maxFirstLineBytes, throwOnEndOfStream: false);
            var newline = buffer.AsSpan(0, read).IndexOf((byte)'\n');
            if (newline > 0)
            {
                ProcessLine(buffer.AsSpan(0, newline));
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private void Reset()
    {
        _offset = 0;
        _started = false;
        _skipToNextLine = false;
        Cwd = null;
        Model = null;
        Tokens = default;
        IsWorking = false;
        PendingTool = null;
        IsSubagent = false;
        StartedAt = null;
        LastEventAt = null;
        RateLimits = null;
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long GetLong(JsonElement element, string name) =>
        element.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var l) ? l : 0;

    private static DateTimeOffset? TryGetTimestamp(JsonElement element, string name) =>
        DateTimeOffset.TryParse(GetString(element, name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var value)
            ? value
            : null;
}
