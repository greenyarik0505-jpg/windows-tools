using Microsoft.Extensions.Logging;

namespace WindowsTools.App.Settings;

/// <summary>
/// Log messages of the settings window.
/// </summary>
internal static partial class SettingsLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "Settings page of module {ModuleId} failed to load.")]
    public static partial void ModuleSettingsFailed(ILogger logger, string moduleId, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not open {Target}.")]
    public static partial void OpenFailed(ILogger logger, string target, Exception exception);
}
