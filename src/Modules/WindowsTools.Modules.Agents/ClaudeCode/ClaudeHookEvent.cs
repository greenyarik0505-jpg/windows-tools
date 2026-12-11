using System.Text.Json;

namespace WindowsTools.Modules.Agents.ClaudeCode;

/// <summary>
/// A state change reported by a Claude Code hook. Carries only identifiers and a tool name, never prompt,
/// command or response text.
/// </summary>
/// <param name="SessionId">Claude Code session identifier.</param>
/// <param name="State">State the session entered.</param>
/// <param name="ToolName">Tool the session is waiting on, if any (for example <c>Bash</c>).</param>
/// <param name="ReceivedAt">When the app received the event.</param>
public sealed record ClaudeHookEvent(string SessionId, AgentSessionState State, string? ToolName, DateTimeOffset ReceivedAt)
{
    // Notification types that mean "a person must act now". idle_prompt is left out: it fires a minute after a
    // finished turn, which Stop already reported.
    private static readonly HashSet<string> _waitingNotifications = new(StringComparer.Ordinal)
    {
        "permission_prompt",
        "elicitation_dialog",
        "elicitation_url_dialog",
    };

    /// <summary>
    /// Parses the payload the hook script sends. Returns <c>null</c> for invalid JSON, a missing session id or an
    /// event that does not change what the user should see.
    /// </summary>
    /// <param name="json">Payload with <c>session_id</c>, <c>hook_event_name</c>, <c>tool_name</c>, <c>notification_type</c>.</param>
    /// <param name="receivedAt">When the payload arrived.</param>
    public static ClaudeHookEvent? Parse(string json, DateTimeOffset receivedAt)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var sessionId = GetString(root, "session_id");
            var eventName = GetString(root, "hook_event_name");
            var toolName = GetString(root, "tool_name");
            if (string.IsNullOrEmpty(sessionId) || string.IsNullOrEmpty(eventName))
            {
                return null;
            }

            AgentSessionState? state = eventName switch
            {
                "PermissionRequest" => AgentSessionState.WaitingForUser,

                // The question tool needs no permission, so it never raises PermissionRequest.
                "PreToolUse" when toolName == "AskUserQuestion" => AgentSessionState.WaitingForUser,
                "Notification" when _waitingNotifications.Contains(GetString(root, "notification_type") ?? string.Empty)
                    => AgentSessionState.WaitingForUser,
                "Stop" => AgentSessionState.Idle,
                _ => null,
            };

            if (state is null)
            {
                return null;
            }

            return new ClaudeHookEvent(
                sessionId,
                state.Value,
                state == AgentSessionState.WaitingForUser && !string.IsNullOrEmpty(toolName) ? toolName : null,
                receivedAt);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
