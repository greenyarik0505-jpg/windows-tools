namespace WindowsTools.Modules.Clipboard;

/// <summary>
/// Temporary drag-and-drop file shelf for staging files across windows and folders.
/// </summary>
public sealed class FileShelfStore
{
    private readonly List<string> _files = [];
    private readonly Lock _gate = new();

    /// <summary>
    /// Adds file paths to the shelf, ignoring duplicates and empty paths.
    /// </summary>
    public int AddFiles(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var added = 0;

        lock (_gate)
        {
            foreach (var path in paths)
            {
                if (string.IsNullOrWhiteSpace(path))
                {
                    continue;
                }

                if (!_files.Any(existing => existing.Equals(path, StringComparison.OrdinalIgnoreCase)))
                {
                    _files.Add(path);
                    added++;
                }
            }
        }

        return added;
    }

    /// <summary>
    /// Removes a file path from the shelf.
    /// </summary>
    public bool RemoveFile(string path)
    {
        lock (_gate)
        {
            var idx = _files.FindIndex(f => f.Equals(path, StringComparison.OrdinalIgnoreCase));
            if (idx < 0)
            {
                return false;
            }

            _files.RemoveAt(idx);
            return true;
        }
    }

    /// <summary>
    /// Clears all staged files from the shelf.
    /// </summary>
    public void Clear()
    {
        lock (_gate)
        {
            _files.Clear();
        }
    }

    /// <summary>
    /// Returns a snapshot of staged file paths.
    /// </summary>
    public IReadOnlyList<string> GetFiles()
    {
        lock (_gate)
        {
            return [.. _files];
        }
    }
}
