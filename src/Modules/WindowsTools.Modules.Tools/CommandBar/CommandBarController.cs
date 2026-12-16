namespace WindowsTools.Modules.Tools.CommandBar;

/// <summary>
/// Represents an executable command in the Command Bar.
/// </summary>
public sealed record CommandEntry(
    string Id,
    string Title,
    string Category,
    Func<Task> ExecuteAsync);

/// <summary>
/// Coordinates command registration, search, and execution for the Command Bar.
/// </summary>
public sealed class CommandBarController
{
    private readonly List<CommandEntry> _commands = [];

    /// <summary>
    /// Registered commands.
    /// </summary>
    public IReadOnlyList<CommandEntry> Commands => _commands;

    /// <summary>
    /// Registers or replaces a command entry.
    /// </summary>
    public void RegisterCommand(CommandEntry command)
    {
        ArgumentNullException.ThrowIfNull(command);
        _commands.RemoveAll(c => c.Id == command.Id);
        _commands.Add(command);
    }

    /// <summary>
    /// Searches commands by title or category.
    /// </summary>
    public IReadOnlyList<CommandEntry> Search(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return _commands;
        }

        var trimmed = query.Trim();
        return _commands
            .Where(c =>
                c.Title.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                c.Category.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(c => c.Title.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase))
            .ThenBy(c => c.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Executes the command with the given identifier.
    /// </summary>
    public async Task<bool> ExecuteAsync(string id)
    {
        var command = _commands.FirstOrDefault(c => c.Id == id);
        if (command is null)
        {
            return false;
        }

        await command.ExecuteAsync().ConfigureAwait(false);
        return true;
    }
}
