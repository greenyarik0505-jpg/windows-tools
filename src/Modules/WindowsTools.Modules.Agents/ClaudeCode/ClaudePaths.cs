using System.Security.Principal;

namespace WindowsTools.Modules.Agents.ClaudeCode;

/// <summary>
/// Locations shared by the provider, the hook installer and the hook listener.
/// </summary>
internal static class ClaudePaths
{
    /// <summary>File name of the hook script; also the marker that identifies hooks WindowsTools installed.</summary>
    public const string HookScriptName = "windowstools-claude-hook.ps1";

    /// <summary>
    /// Gets the Claude Code data folder. Claude Code itself honors <c>CLAUDE_CONFIG_DIR</c>, so we do too.
    /// </summary>
    public static string ClaudeRoot
    {
        get
        {
            var custom = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            return !string.IsNullOrWhiteSpace(custom)
                ? custom
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
        }
    }

    /// <summary>Gets the default path of the hook script.</summary>
    public static string HookScriptPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WindowsTools", "hooks", HookScriptName);

    /// <summary>
    /// Gets the pipe name for the current Windows user. The user's SID keeps two signed-in users from colliding;
    /// access is still limited with <see cref="System.IO.Pipes.PipeOptions.CurrentUserOnly"/>.
    /// </summary>
    public static string PipeName
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return "WindowsTools.Agents.ClaudeHooks." + (identity.User?.Value ?? Environment.UserName);
        }
    }
}
