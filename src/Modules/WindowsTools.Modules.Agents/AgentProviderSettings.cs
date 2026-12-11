using WindowsTools.Core.Settings;

namespace WindowsTools.Modules.Agents;

/// <summary>
/// Which agents the user wants to watch. Stored as the <c>agents.providers</c> settings section.
/// A turned-off agent's files are not read at all.
/// </summary>
public sealed class AgentProviderSettings : IVersionedSettings
{
    /// <inheritdoc />
    public int SchemaVersion { get; set; } = 1;

    /// <summary>Gets or sets a value indicating whether Claude Code sessions are watched.</summary>
    public bool ClaudeCode { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether Codex sessions are watched.</summary>
    public bool Codex { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether OpenCode sessions are watched.</summary>
    public bool OpenCode { get; set; } = true;

    /// <summary>Returns whether the agent is watched.</summary>
    public bool IsEnabled(AgentKind agent) => agent switch
    {
        AgentKind.ClaudeCode => ClaudeCode,
        AgentKind.Codex => Codex,
        AgentKind.OpenCode => OpenCode,
        _ => true,
    };

    /// <summary>Gets the agents the user turned off.</summary>
    public IReadOnlySet<AgentKind> Disabled() => Enum.GetValues<AgentKind>().Where(a => !IsEnabled(a)).ToHashSet();

    /// <summary>Returns a copy, so the UI can edit settings without racing the module.</summary>
    public AgentProviderSettings Clone() => (AgentProviderSettings)MemberwiseClone();
}
