using Microsoft.Extensions.Logging;

namespace WindowsTools.Core.Startup;

/// <summary>
/// Whether WindowsTools starts when the user signs in to Windows.
/// </summary>
public enum AutostartState
{
    /// <summary>No startup entry exists.</summary>
    Disabled = 0,

    /// <summary>The startup entry exists and Windows allows it to run.</summary>
    Enabled = 1,

    /// <summary>The entry exists, but the user turned it off in Task Manager or Settings › Apps › Startup.</summary>
    DisabledBySystem = 2,
}

/// <summary>
/// Raw access to the per-user startup entry. Implemented over the registry by the shell; faked in tests.
/// </summary>
public interface IAutostartStore
{
    /// <summary>Reads the registered command line, or <c>null</c> when there is no entry.</summary>
    string? ReadCommand();

    /// <summary>Returns <c>false</c> when Windows marks the entry as turned off by the user.</summary>
    bool IsApprovedBySystem();

    /// <summary>Creates or replaces the entry and clears any "turned off" mark so it runs at next sign-in.</summary>
    /// <param name="command">Full command line to run.</param>
    void WriteCommand(string command);

    /// <summary>Removes the entry and its "turned off" mark. Does nothing when they do not exist.</summary>
    void Delete();
}

/// <summary>
/// Turns "start with Windows" on and off and keeps the entry pointing at the running executable.
/// </summary>
public interface IAutostartService
{
    /// <summary>Reads the current state from the system, so manual changes outside the app are reflected.</summary>
    AutostartState GetState();

    /// <summary>Turns autostart on or off.</summary>
    /// <param name="enabled">Whether WindowsTools should start at sign-in.</param>
    /// <returns><c>true</c> when the change was applied; <c>false</c> when the system refused it (details are logged).</returns>
    bool TrySetEnabled(bool enabled);

    /// <summary>
    /// Re-points an existing entry at the running executable when the registered one no longer exists,
    /// for example after the app folder was moved. Entries that point at another existing copy are left alone.
    /// </summary>
    /// <returns><c>true</c> when the entry was rewritten.</returns>
    bool RepairIfMoved();
}

/// <summary>
/// Builds and parses the command line stored in the startup entry.
/// </summary>
public static class AutostartCommand
{
    /// <summary>Argument that marks a launch made by Windows at sign-in.</summary>
    public const string LaunchArgument = "--autostart";

    /// <summary>Builds a command line that survives spaces in the path.</summary>
    /// <param name="executablePath">Full path of the executable.</param>
    public static string Build(string executablePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        return $"\"{executablePath}\" {LaunchArgument}";
    }

    /// <summary>Extracts the executable path from a stored command line, quoted or not.</summary>
    /// <param name="command">Stored command line.</param>
    /// <param name="executablePath">Extracted path.</param>
    public static bool TryGetExecutablePath(string? command, out string executablePath)
    {
        executablePath = string.Empty;
        var trimmed = command?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        if (trimmed[0] == '"')
        {
            var closing = trimmed.IndexOf('"', 1);
            if (closing <= 1)
            {
                return false;
            }

            executablePath = trimmed[1..closing];
            return true;
        }

        // Unquoted entries can only be trusted up to ".exe"; anything after it is arguments.
        var exeEnd = trimmed.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        executablePath = exeEnd > 0 ? trimmed[..(exeEnd + 4)] : trimmed;
        return true;
    }

    /// <summary>Returns <c>true</c> when the process was started by Windows at sign-in.</summary>
    /// <param name="arguments">Process command-line arguments.</param>
    public static bool IsAutostartLaunch(IEnumerable<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        return arguments.Any(static a => string.Equals(a, LaunchArgument, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>
/// Default <see cref="IAutostartService"/> over an <see cref="IAutostartStore"/>.
/// </summary>
public sealed partial class AutostartService : IAutostartService
{
    private readonly IAutostartStore _store;
    private readonly string _executablePath;
    private readonly ILogger<AutostartService> _logger;
    private readonly Func<string, bool> _fileExists;

    /// <summary>
    /// Initializes a new instance of the <see cref="AutostartService"/> class.
    /// </summary>
    /// <param name="store">Startup entry storage.</param>
    /// <param name="executablePath">Full path of the running executable.</param>
    /// <param name="logger">Logger for refused changes.</param>
    /// <param name="fileExists">File existence check; defaults to <see cref="File.Exists(string?)"/>.</param>
    public AutostartService(
        IAutostartStore store,
        string executablePath,
        ILogger<AutostartService> logger,
        Func<string, bool>? fileExists = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        ArgumentNullException.ThrowIfNull(logger);
        _store = store;
        _executablePath = Path.GetFullPath(executablePath);
        _logger = logger;
        _fileExists = fileExists ?? File.Exists;
    }

    /// <inheritdoc />
    public AutostartState GetState()
    {
        try
        {
            if (_store.ReadCommand() is null)
            {
                return AutostartState.Disabled;
            }

            return _store.IsApprovedBySystem() ? AutostartState.Enabled : AutostartState.DisabledBySystem;
        }
        catch (Exception ex) when (IsSystemRefusal(ex))
        {
            LogReadFailed(_logger, ex);
            return AutostartState.Disabled;
        }
    }

    /// <inheritdoc />
    public bool TrySetEnabled(bool enabled)
    {
        try
        {
            if (enabled)
            {
                _store.WriteCommand(AutostartCommand.Build(_executablePath));
            }
            else
            {
                _store.Delete();
            }

            return true;
        }
        catch (Exception ex) when (IsSystemRefusal(ex))
        {
            LogChangeFailed(_logger, enabled, ex);
            return false;
        }
    }

    /// <inheritdoc />
    public bool RepairIfMoved()
    {
        try
        {
            var command = _store.ReadCommand();
            if (!AutostartCommand.TryGetExecutablePath(command, out var registered))
            {
                return false;
            }

            if (string.Equals(registered, _executablePath, StringComparison.OrdinalIgnoreCase) ||
                _fileExists(registered))
            {
                return false;
            }

            // Keep the user's Task Manager choice: a turned-off entry stays turned off after the path fix.
            var approved = _store.IsApprovedBySystem();
            if (!approved)
            {
                return false;
            }

            _store.WriteCommand(AutostartCommand.Build(_executablePath));
            LogRepaired(_logger, registered, _executablePath);
            return true;
        }
        catch (Exception ex) when (IsSystemRefusal(ex))
        {
            LogReadFailed(_logger, ex);
            return false;
        }
    }

    private static bool IsSystemRefusal(Exception ex) =>
        ex is UnauthorizedAccessException or IOException or System.Security.SecurityException;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not read the startup entry.")]
    private static partial void LogReadFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not change the startup entry (enable: {Enabled}).")]
    private static partial void LogChangeFailed(ILogger logger, bool enabled, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Startup entry pointed at a missing executable {OldPath}; updated to {NewPath}.")]
    private static partial void LogRepaired(ILogger logger, string oldPath, string newPath);
}
