using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WindowsTools.Modules.Agents.ClaudeCode;

/// <summary>
/// Adds and removes the WindowsTools hooks in Claude Code's user <c>settings.json</c>. Only entries that run the
/// WindowsTools hook script are ever touched; every other setting and hook stays exactly as the user had it.
/// </summary>
public sealed class ClaudeHookInstaller
{
    // Event, matcher (null = every occurrence). Only rare events: a hook here starts PowerShell each time it fires.
    private static readonly (string Event, string? Matcher)[] _hookedEvents =
    [
        ("PermissionRequest", null),
        ("PreToolUse", "AskUserQuestion"),
        ("Notification", "permission_prompt|elicitation_dialog|elicitation_url_dialog"),
        ("Stop", null),
    ];

    private static readonly JsonSerializerOptions _writeOptions = new()
    {
        WriteIndented = true,

        // Keep non-ASCII characters (for example Cyrillic paths) readable in the user's file.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string _settingsPath;
    private readonly string _scriptPath;
    private readonly string _pipeName;

    /// <summary>
    /// Initializes a new instance of the <see cref="ClaudeHookInstaller"/> class.
    /// </summary>
    /// <param name="settingsPath">Claude Code user settings file; defaults to <c>settings.json</c> in the Claude data folder.</param>
    /// <param name="scriptPath">Where the hook script is written; defaults to the WindowsTools data folder.</param>
    /// <param name="pipeName">Pipe the script writes to; defaults to the per-user pipe name.</param>
    public ClaudeHookInstaller(string? settingsPath = null, string? scriptPath = null, string? pipeName = null)
    {
        _settingsPath = settingsPath ?? Path.Combine(ClaudePaths.ClaudeRoot, "settings.json");
        _scriptPath = scriptPath ?? ClaudePaths.HookScriptPath;
        _pipeName = pipeName ?? ClaudePaths.PipeName;
    }

    /// <summary>Gets the settings file this installer edits.</summary>
    public string SettingsPath => _settingsPath;

    /// <summary>Gets a value indicating whether the settings file contains WindowsTools hooks.</summary>
    public bool IsInstalled()
    {
        var text = ReadSettings();
        return text is not null && TryParse(text) is { } root && ContainsOurHooks(root);
    }

    /// <summary>
    /// Returns the exact JSON that installing adds to the <c>hooks</c> section, for the user to review before agreeing.
    /// </summary>
    public string DescribeAddition()
    {
        var hooks = new JsonObject();
        foreach (var (eventName, matcher) in _hookedEvents)
        {
            hooks[eventName] = new JsonArray(CreateGroup(matcher, _scriptPath));
        }

        return new JsonObject { ["hooks"] = hooks }.ToJsonString(_writeOptions);
    }

    /// <summary>
    /// Writes the hook script and adds the hooks. Keeps a copy of the previous settings next to the file.
    /// </summary>
    /// <exception cref="InvalidDataException">The settings file is not valid JSON; it is left untouched.</exception>
    public void Install()
    {
        var existing = ReadSettings();
        var updated = AddHooks(existing, _scriptPath);

        Directory.CreateDirectory(Path.GetDirectoryName(_scriptPath)!);
        File.WriteAllText(_scriptPath, BuildScript(_pipeName), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        WriteSettings(existing, updated);
    }

    /// <summary>
    /// Removes the WindowsTools hooks and the hook script. Other hooks and settings are kept.
    /// </summary>
    /// <exception cref="InvalidDataException">The settings file is not valid JSON; it is left untouched.</exception>
    public void Uninstall()
    {
        var existing = ReadSettings();
        if (existing is not null)
        {
            var updated = RemoveHooks(existing, out var changed);
            if (changed)
            {
                WriteSettings(existing, updated);
            }
        }

        if (File.Exists(_scriptPath))
        {
            File.Delete(_scriptPath);
        }
    }

    /// <summary>
    /// Returns the settings text with the WindowsTools hooks added (replacing any older copy of them).
    /// </summary>
    /// <param name="settingsJson">Current file content, or <c>null</c> when the file does not exist.</param>
    /// <param name="scriptPath">Path of the hook script the hooks run.</param>
    /// <exception cref="InvalidDataException"><paramref name="settingsJson"/> is not a JSON object.</exception>
    internal static string AddHooks(string? settingsJson, string scriptPath)
    {
        var root = string.IsNullOrWhiteSpace(settingsJson)
            ? new JsonObject()
            : TryParse(settingsJson) ?? throw new InvalidDataException("Claude Code settings.json is not a JSON object.");

        RemoveOurHooks(root);

        if (root["hooks"] is not JsonObject hooks)
        {
            hooks = new JsonObject();
            root["hooks"] = hooks;
        }

        foreach (var (eventName, matcher) in _hookedEvents)
        {
            if (hooks[eventName] is not JsonArray groups)
            {
                groups = new JsonArray();
                hooks[eventName] = groups;
            }

            groups.Add(CreateGroup(matcher, scriptPath));
        }

        return root.ToJsonString(_writeOptions);
    }

    /// <summary>
    /// Returns the settings text without the WindowsTools hooks. Containers are removed only when they became
    /// empty because of this removal.
    /// </summary>
    /// <exception cref="InvalidDataException"><paramref name="settingsJson"/> is not a JSON object.</exception>
    internal static string RemoveHooks(string settingsJson, out bool changed)
    {
        var root = TryParse(settingsJson) ?? throw new InvalidDataException("Claude Code settings.json is not a JSON object.");
        changed = RemoveOurHooks(root);
        return changed ? root.ToJsonString(_writeOptions) : settingsJson;
    }

    /// <summary>Builds the PowerShell hook script. It forwards ids and names only and always exits 0.</summary>
    internal static string BuildScript(string pipeName) =>
        $$"""
        # Installed by WindowsTools. Sends Claude Code hook events to the WindowsTools tray app so it can show
        # "needs you" at once. Only the session id, event name, tool name and notification type are sent;
        # prompts, commands and answers never leave Claude Code. Remove it in WindowsTools settings > Modules.
        $ErrorActionPreference = 'Stop'
        try {
            # Read raw bytes as UTF-8: Console.In would decode with the OEM code page and choke on a BOM.
            $stdin = New-Object System.IO.MemoryStream
            [Console]::OpenStandardInput().CopyTo($stdin)
            $hook = [Text.Encoding]::UTF8.GetString($stdin.ToArray()).TrimStart([char]0xFEFF) | ConvertFrom-Json
            $payload = [ordered]@{
                session_id        = [string]$hook.session_id
                hook_event_name   = [string]$hook.hook_event_name
                tool_name         = [string]$hook.tool_name
                notification_type = [string]$hook.notification_type
            } | ConvertTo-Json -Compress
            $bytes = [Text.Encoding]::UTF8.GetBytes($payload)
            $pipe = New-Object System.IO.Pipes.NamedPipeClientStream('.', '{{pipeName}}', [System.IO.Pipes.PipeDirection]::Out)
            try {
                # WindowsTools may not be running; give up quickly instead of slowing anything down.
                $pipe.Connect(500)
                $pipe.Write($bytes, 0, $bytes.Length)
                $pipe.Flush()
            } finally {
                $pipe.Dispose()
            }
        } catch {
        }
        exit 0
        """;

    private static JsonObject CreateGroup(string? matcher, string scriptPath)
    {
        var hook = new JsonObject
        {
            ["type"] = "command",

            // Exec form: no shell, so quoting and Git Bash availability do not matter.
            ["command"] = "powershell.exe",
            ["args"] = new JsonArray("-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", scriptPath),

            // Never delay or block Claude Code: run in the background and let the action go ahead if we fail.
            ["async"] = true,
            ["onFailure"] = "continue",
        };

        var group = new JsonObject();
        if (matcher is not null)
        {
            group["matcher"] = matcher;
        }

        group["hooks"] = new JsonArray(hook);
        return group;
    }

    private static bool ContainsOurHooks(JsonObject root) =>
        root["hooks"] is JsonObject hooks
        && hooks.Any(e => e.Value is JsonArray groups
            && groups.Any(g => g is JsonObject { } go && go["hooks"] is JsonArray list && list.Any(IsOurHook)));

    private static bool RemoveOurHooks(JsonObject root)
    {
        if (root["hooks"] is not JsonObject hooks)
        {
            return false;
        }

        var changed = false;
        foreach (var eventName in hooks.Select(p => p.Key).ToList())
        {
            if (hooks[eventName] is not JsonArray groups)
            {
                continue;
            }

            var changedEvent = false;
            for (var g = groups.Count - 1; g >= 0; g--)
            {
                if (groups[g] is not JsonObject group || group["hooks"] is not JsonArray list)
                {
                    continue;
                }

                var removedHere = false;
                for (var h = list.Count - 1; h >= 0; h--)
                {
                    if (IsOurHook(list[h]))
                    {
                        list.RemoveAt(h);
                        removedHere = true;
                    }
                }

                if (removedHere && list.Count == 0)
                {
                    groups.RemoveAt(g);
                }

                changedEvent |= removedHere;
            }

            changed |= changedEvent;
            if (changedEvent && groups.Count == 0)
            {
                hooks.Remove(eventName);
            }
        }

        if (changed && hooks.Count == 0)
        {
            root.Remove("hooks");
        }

        return changed;
    }

    // Ours = any hook whose command or arguments name the WindowsTools script, wherever it lives.
    private static bool IsOurHook(JsonNode? node)
    {
        if (node is not JsonObject hook)
        {
            return false;
        }

        if (hook["command"] is JsonValue command && Mentions(command))
        {
            return true;
        }

        return hook["args"] is JsonArray args && args.Any(a => a is JsonValue v && Mentions(v));

        static bool Mentions(JsonValue value) =>
            value.TryGetValue<string>(out var text)
            && text.Contains(ClaudePaths.HookScriptName, StringComparison.OrdinalIgnoreCase);
    }

    private static JsonObject? TryParse(string json)
    {
        try
        {
            return JsonNode.Parse(json, documentOptions: new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            }) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private string? ReadSettings() => File.Exists(_settingsPath) ? File.ReadAllText(_settingsPath) : null;

    private void WriteSettings(string? previous, string updated)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)!);
        if (previous is not null)
        {
            File.WriteAllText(_settingsPath + ".windowstools-backup", previous);
        }

        // Write next to the target and swap, so a crash never leaves Claude Code with half a settings file.
        var temp = _settingsPath + ".windowstools-tmp";
        File.WriteAllText(temp, updated + Environment.NewLine, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(temp, _settingsPath, overwrite: true);
    }
}
