using Microsoft.Extensions.Logging;

namespace WindowsTools.Modules.Agents;

/// <summary>
/// Log messages of the Agents module that are not tied to one class.
/// </summary>
internal static partial class AgentsLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not change Claude Code hooks.")]
    public static partial void HooksChangeFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not load or save agent notification settings.")]
    public static partial void NotificationSettingsFailed(ILogger logger, Exception exception);
}
