using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using WindowsTools.Modules.Agents.ClaudeCode;
using Xunit;

namespace WindowsTools.Modules.Agents.Tests;

/// <summary>
/// Tests for Claude Code hook support: config merging, event parsing, state precedence, the pipe and the script.
/// </summary>
public sealed class ClaudeHooksTests : IDisposable
{
    internal const string ScriptPath = @"C:\Users\demo\AppData\Roaming\WindowsTools\hooks\windowstools-claude-hook.ps1";

    // A realistic user config: other settings, a user's own hooks on the same events, and an empty array they keep.
    internal const string UserSettings = """
        {
          "model": "opus",
          "permissions": { "allow": ["Bash(git status)"] },
          "hooks": {
            "Stop": [
              { "hooks": [ { "type": "command", "command": "say done" } ] }
            ],
            "PreToolUse": [
              { "matcher": "Bash", "hooks": [ { "type": "command", "command": "check.sh" } ] }
            ],
            "SessionStart": []
          },
          "statusLine": { "type": "command", "command": "my-status" }
        }
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "wt-hooks-" + Guid.NewGuid().ToString("N"));

    /// <summary>Installing adds our hooks next to the user's and keeps every other setting.</summary>
    [Fact]
    public void AddHooksKeepsUserSettingsAndHooks()
    {
        var merged = JsonNode.Parse(ClaudeHookInstaller.AddHooks(UserSettings, ScriptPath))!.AsObject();

        Assert.Equal("opus", (string?)merged["model"]);
        Assert.Equal("Bash(git status)", (string?)merged["permissions"]!["allow"]![0]);
        Assert.Equal("my-status", (string?)merged["statusLine"]!["command"]);

        var hooks = merged["hooks"]!.AsObject();
        Assert.Equal("say done", (string?)hooks["Stop"]![0]!["hooks"]![0]!["command"]);
        Assert.Equal(2, hooks["Stop"]!.AsArray().Count);
        Assert.Equal("check.sh", (string?)hooks["PreToolUse"]![0]!["hooks"]![0]!["command"]);
        Assert.Equal("AskUserQuestion", (string?)hooks["PreToolUse"]![1]!["matcher"]);
        Assert.NotNull(hooks["PermissionRequest"]);
        Assert.NotNull(hooks["Notification"]);
        Assert.Empty(hooks["SessionStart"]!.AsArray());

        var ours = hooks["PermissionRequest"]![0]!["hooks"]![0]!;
        Assert.Equal("powershell.exe", (string?)ours["command"]);
        Assert.Equal(ScriptPath, (string?)ours["args"]!.AsArray().Last());
        Assert.True((bool)ours["async"]!);
        Assert.Equal("continue", (string?)ours["onFailure"]);
    }

    /// <summary>Installing twice does not duplicate hooks.</summary>
    [Fact]
    public void AddHooksIsIdempotent()
    {
        var once = ClaudeHookInstaller.AddHooks(UserSettings, ScriptPath);
        var twice = ClaudeHookInstaller.AddHooks(once, ScriptPath);

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(once), JsonNode.Parse(twice)));
    }

    /// <summary>Install then remove gives back exactly the user's config, including their empty array.</summary>
    [Fact]
    public void RemoveHooksRestoresOriginalConfig()
    {
        var installed = ClaudeHookInstaller.AddHooks(UserSettings, ScriptPath);
        var removed = ClaudeHookInstaller.RemoveHooks(installed, out var changed);

        Assert.True(changed);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(UserSettings), JsonNode.Parse(removed)));
    }

    /// <summary>A config with only our hooks loses the whole hooks section on removal.</summary>
    [Fact]
    public void RemoveHooksDropsSectionsThatOnlyHeldOurHooks()
    {
        var installed = ClaudeHookInstaller.AddHooks("{ \"model\": \"opus\" }", ScriptPath);
        var removed = JsonNode.Parse(ClaudeHookInstaller.RemoveHooks(installed, out _))!.AsObject();

        Assert.False(removed.ContainsKey("hooks"));
        Assert.Equal("opus", (string?)removed["model"]);
    }

    /// <summary>Removing from a config without our hooks changes nothing, not even formatting.</summary>
    [Fact]
    public void RemoveHooksLeavesForeignConfigUntouched()
    {
        var result = ClaudeHookInstaller.RemoveHooks(UserSettings, out var changed);

        Assert.False(changed);
        Assert.Same(UserSettings, result);
    }

    /// <summary>Invalid settings are refused instead of overwritten.</summary>
    [Theory]
    [InlineData("{ not json")]
    [InlineData("[1, 2]")]
    public void AddHooksRejectsInvalidSettings(string settings)
    {
        Assert.Throws<InvalidDataException>(() => ClaudeHookInstaller.AddHooks(settings, ScriptPath));
    }

    /// <summary>Install writes the script and a backup; uninstall removes both our hooks and the script.</summary>
    [Fact]
    public void InstallAndUninstallWorkOnFiles()
    {
        var settingsPath = Path.Combine(_root, "claude", "settings.json");
        var scriptPath = Path.Combine(_root, "hooks", "windowstools-claude-hook.ps1");
        Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
        File.WriteAllText(settingsPath, UserSettings);
        var installer = new ClaudeHookInstaller(settingsPath, scriptPath, "test-pipe");

        Assert.False(installer.IsInstalled());
        installer.Install();

        Assert.True(installer.IsInstalled());
        Assert.True(File.Exists(scriptPath));
        Assert.Contains("'test-pipe'", File.ReadAllText(scriptPath), StringComparison.Ordinal);
        Assert.Equal(UserSettings, File.ReadAllText(settingsPath + ".windowstools-backup"));

        installer.Uninstall();

        Assert.False(installer.IsInstalled());
        Assert.False(File.Exists(scriptPath));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(UserSettings), JsonNode.Parse(File.ReadAllText(settingsPath))));
    }

    /// <summary>A broken settings file is never overwritten.</summary>
    [Fact]
    public void InstallLeavesInvalidSettingsFileUntouched()
    {
        var settingsPath = Path.Combine(_root, "settings.json");
        Directory.CreateDirectory(_root);
        File.WriteAllText(settingsPath, "{ broken");
        var installer = new ClaudeHookInstaller(settingsPath, Path.Combine(_root, "hook.ps1"), "test-pipe");

        Assert.Throws<InvalidDataException>(installer.Install);
        Assert.Equal("{ broken", File.ReadAllText(settingsPath));
    }

    /// <summary>Events that need the user, or end a turn, are recognized; everything else is ignored.</summary>
    [Theory]
    [InlineData("""{"session_id":"s1","hook_event_name":"PermissionRequest","tool_name":"Bash"}""", AgentSessionState.WaitingForUser, "Bash")]
    [InlineData("""{"session_id":"s1","hook_event_name":"PreToolUse","tool_name":"AskUserQuestion"}""", AgentSessionState.WaitingForUser, "AskUserQuestion")]
    [InlineData("""{"session_id":"s1","hook_event_name":"Notification","notification_type":"permission_prompt","tool_name":""}""", AgentSessionState.WaitingForUser, null)]
    [InlineData("""{"session_id":"s1","hook_event_name":"Stop","tool_name":""}""", AgentSessionState.Idle, null)]
    public void ParseRecognizesStateChanges(string json, AgentSessionState state, string? tool)
    {
        var parsed = ClaudeHookEvent.Parse(json, DateTimeOffset.UnixEpoch);

        Assert.NotNull(parsed);
        Assert.Equal("s1", parsed.SessionId);
        Assert.Equal(state, parsed.State);
        Assert.Equal(tool, parsed.ToolName);
    }

    /// <summary>Unrelated events and broken payloads produce nothing.</summary>
    [Theory]
    [InlineData("""{"session_id":"s1","hook_event_name":"PreToolUse","tool_name":"Bash"}""")]
    [InlineData("""{"session_id":"s1","hook_event_name":"Notification","notification_type":"idle_prompt"}""")]
    [InlineData("""{"session_id":"s1","hook_event_name":"UserPromptSubmit"}""")]
    [InlineData("""{"hook_event_name":"Stop"}""")]
    [InlineData("not json")]
    [InlineData("[]")]
    public void ParseIgnoresOtherPayloads(string json)
    {
        Assert.Null(ClaudeHookEvent.Parse(json, DateTimeOffset.UnixEpoch));
    }

    /// <summary>A hook event wins over polling until the session shows newer activity.</summary>
    [Fact]
    public void HookStateWinsOnlyUntilNewerActivity()
    {
        var at = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
        var polled = new AgentSession(AgentKind.ClaudeCode, "s1", "demo", @"C:\demo", AgentSessionState.Working, null, null, default, at, at);
        var waiting = new ClaudeHookEvent("s1", AgentSessionState.WaitingForUser, "Bash", at.AddSeconds(1));

        var merged = AgentHub.Merge(polled, waiting);
        Assert.Equal(AgentSessionState.WaitingForUser, merged.State);
        Assert.Equal("Bash", merged.CurrentAction);

        // The user approved: the transcript got a new line after the event, so polling is right again.
        var moved = polled with { UpdatedAt = at.AddSeconds(5) };
        Assert.Equal(AgentSessionState.Working, AgentHub.Merge(moved, waiting).State);
        Assert.Same(polled, AgentHub.Merge(polled, null));
    }

    /// <summary>An event written to the pipe reaches the callback quickly, and stopping closes the pipe.</summary>
    [Fact]
    public async Task ListenerDeliversEventsFromPipe()
    {
        var pipeName = "wt-test-" + Guid.NewGuid().ToString("N");
        var received = new TaskCompletionSource<ClaudeHookEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        var listener = new ClaudeHookListener(e => received.TrySetResult(e), NullLogger<ClaudeHookListener>.Instance, pipeName);
        listener.Start();
        try
        {
            await SendAsync(pipeName, """{"session_id":"s1","hook_event_name":"PermissionRequest","tool_name":"Edit"}""");

            var hookEvent = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(AgentSessionState.WaitingForUser, hookEvent.State);
            Assert.Equal("Edit", hookEvent.ToolName);
        }
        finally
        {
            await listener.StopAsync();
        }

        await Assert.ThrowsAsync<TimeoutException>(() => SendAsync(pipeName, "{}", connectTimeoutMs: 300));
    }

    /// <summary>The real hook script forwards ids and names only: tool input (commands, file contents) never leaves it.</summary>
    [Fact]
    public async Task HookScriptForwardsOnlyMetadata()
    {
        Directory.CreateDirectory(_root);
        var pipeName = "wt-test-" + Guid.NewGuid().ToString("N");
        var scriptPath = Path.Combine(_root, "hook.ps1");
        File.WriteAllText(scriptPath, ClaudeHookInstaller.BuildScript(pipeName), new UTF8Encoding(true));

        await using var server = new NamedPipeServerStream(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var connected = server.WaitForConnectionAsync();

        using var process = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{scriptPath}\"")
        {
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
        await process.StandardInput.WriteAsync(
            """{"session_id":"s1","hook_event_name":"PermissionRequest","tool_name":"Bash","tool_input":{"command":"echo TOP-SECRET"},"cwd":"C:\\private"}""");
        process.StandardInput.Close();

        await connected.WaitAsync(TimeSpan.FromSeconds(20));
        using var reader = new StreamReader(server, Encoding.UTF8);
        var payload = await reader.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(0, process.ExitCode);
        Assert.DoesNotContain("TOP-SECRET", payload, StringComparison.Ordinal);
        Assert.DoesNotContain("private", payload, StringComparison.Ordinal);
        var parsed = ClaudeHookEvent.Parse(payload, DateTimeOffset.UnixEpoch);
        Assert.NotNull(parsed);
        Assert.Equal("Bash", parsed.ToolName);
    }

    /// <summary>Regression: stdin with a UTF-8 BOM or non-ASCII text used to fail to parse, so no event was sent.</summary>
    [Fact]
    public async Task HookScriptReadsUtf8WithBom()
    {
        Directory.CreateDirectory(_root);
        var pipeName = "wt-test-" + Guid.NewGuid().ToString("N");
        var scriptPath = Path.Combine(_root, "hook.ps1");
        File.WriteAllText(scriptPath, ClaudeHookInstaller.BuildScript(pipeName), new UTF8Encoding(true));

        await using var server = new NamedPipeServerStream(pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var connected = server.WaitForConnectionAsync();

        using var process = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{scriptPath}\"")
        {
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
        var bytes = new UTF8Encoding(true).GetPreamble()
            .Concat(Encoding.UTF8.GetBytes("""{"session_id":"s1","hook_event_name":"PermissionRequest","tool_name":"mcp__пошта__send"}"""))
            .ToArray();
        await process.StandardInput.BaseStream.WriteAsync(bytes);
        process.StandardInput.Close();

        await connected.WaitAsync(TimeSpan.FromSeconds(20));
        using var reader = new StreamReader(server, Encoding.UTF8);
        var parsed = ClaudeHookEvent.Parse(await reader.ReadToEndAsync(), DateTimeOffset.UnixEpoch);
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));

        Assert.NotNull(parsed);
        Assert.Equal("mcp__пошта__send", parsed.ToolName);
    }

    /// <summary>Without WindowsTools running, the script still exits 0 so Claude Code is never affected.</summary>
    [Fact]
    public async Task HookScriptExitsCleanlyWhenAppIsNotRunning()
    {
        Directory.CreateDirectory(_root);
        var scriptPath = Path.Combine(_root, "hook.ps1");
        File.WriteAllText(scriptPath, ClaudeHookInstaller.BuildScript("wt-test-nobody-" + Guid.NewGuid().ToString("N")), new UTF8Encoding(true));

        using var process = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"{scriptPath}\"")
        {
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
        await process.StandardInput.WriteAsync("""{"session_id":"s1","hook_event_name":"Stop"}""");
        process.StandardInput.Close();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(0, process.ExitCode);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static async Task SendAsync(string pipeName, string payload, int connectTimeoutMs = 3000)
    {
        await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(connectTimeoutMs);
        var bytes = Encoding.UTF8.GetBytes(payload);
        await client.WriteAsync(bytes);
        await client.FlushAsync();
    }
}
