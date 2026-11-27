namespace WindowsTools.Core.Commands;

/// <summary>
/// Describes a user-invokable command registered by an enabled module.
/// </summary>
/// <param name="Id">Unique command identifier (for example, <c>tools.keep-awake.toggle</c>).</param>
/// <param name="ModuleId">Identifier of the owning module.</param>
/// <param name="Title">Localized display title.</param>
/// <param name="Subtitle">Optional secondary description or category.</param>
/// <param name="Keywords">Searchable keywords for fuzzy matching.</param>
/// <param name="ExecuteAsync">Asynchronous callback invoked when the user triggers the command.</param>
public sealed record AppCommandDescriptor(
    string Id,
    string ModuleId,
    string Title,
    string? Subtitle,
    IReadOnlyList<string> Keywords,
    Func<CancellationToken, Task> ExecuteAsync);

/// <summary>
/// Central registry of commands exposed by active modules for Command Bar and Radial Menu.
/// </summary>
public interface ICommandRegistry
{
    /// <summary>
    /// Occurs when commands are registered, unregistered, or executed.
    /// </summary>
    event EventHandler? CommandsChanged;

    /// <summary>
    /// Gets all currently registered commands.
    /// </summary>
    IReadOnlyList<AppCommandDescriptor> Commands { get; }

    /// <summary>
    /// Gets recently executed command identifiers ordered from most recent to oldest.
    /// </summary>
    IReadOnlyList<string> RecentCommandIds { get; }

    /// <summary>
    /// Registers a command. Dispose the returned handle to unregister when the module stops.
    /// </summary>
    IDisposable RegisterCommand(AppCommandDescriptor command);

    /// <summary>
    /// Searches registered commands using fuzzy matching and ranks recent commands higher.
    /// </summary>
    IReadOnlyList<AppCommandDescriptor> Search(string query);

    /// <summary>
    /// Executes a command by identifier and records it in the recent list.
    /// </summary>
    Task<bool> ExecuteAsync(string commandId, CancellationToken ct = default);
}
