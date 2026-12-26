using System.Diagnostics;

namespace WindowsTools.Modules.Switcher;

/// <summary>
/// Represents a recently closed window.
/// </summary>
/// <param name="Hwnd">Window handle.</param>
/// <param name="Title">Window title.</param>
/// <param name="ProcessName">Process name.</param>
/// <param name="ProcessId">Process identifier.</param>
/// <param name="ClosedAt">Time when the window was closed.</param>
public sealed record RecentlyClosedWindow(
    nint Hwnd,
    string Title,
    string ProcessName,
    uint ProcessId,
    DateTimeOffset ClosedAt);

/// <summary>
/// Service that tracks recently closed windows in a circular buffer.
/// </summary>
public interface IRecentlyClosedService
{
    /// <summary>
    /// Maximum number of entries in the buffer.
    /// </summary>
    int MaxEntries { get; }

    /// <summary>
    /// Gets the list of recently closed windows, newest first.
    /// </summary>
    IReadOnlyList<RecentlyClosedWindow> GetRecent();

    /// <summary>
    /// Records a window as recently closed.
    /// </summary>
    /// <param name="hwnd">Window handle.</param>
    /// <param name="title">Window title.</param>
    /// <param name="processName">Process name.</param>
    /// <param name="processId">Process identifier.</param>
    void Add(nint hwnd, string title, string processName, uint processId);

    /// <summary>
    /// Checks whether the entry at <paramref name="index"/> can be restored
    /// (its process is still running).
    /// </summary>
    /// <param name="index">Zero-based index from GetRecent().</param>
    /// <returns><see langword="true"/> if the process is still alive.</returns>
    bool CanRestore(int index);

    /// <summary>
    /// Gets the window handle for the entry at <paramref name="index"/>.
    /// </summary>
    /// <param name="index">Zero-based index from GetRecent().</param>
    /// <returns>Window handle, or IntPtr.Zero if index is out of range.</returns>
    nint GetHwnd(int index);
}

/// <summary>
/// Circular buffer of the most recently closed windows.
/// </summary>
public sealed class RecentlyClosedService : IRecentlyClosedService
{
    private const int DefaultMaxEntries = 5;

    private readonly RecentlyClosedWindow[] _buffer;
    private int _head;
    private int _count;

    /// <inheritdoc />
    public int MaxEntries { get; }

    /// <summary>
    /// Creates a new instance with a buffer of <paramref name="maxEntries"/>.
    /// </summary>
    /// <param name="maxEntries">Maximum number of entries (default 5).</param>
    public RecentlyClosedService(int maxEntries = DefaultMaxEntries)
    {
        MaxEntries = maxEntries;
        _buffer = new RecentlyClosedWindow[maxEntries];
        _head = 0;
        _count = 0;
    }

    /// <inheritdoc />
    public IReadOnlyList<RecentlyClosedWindow> GetRecent()
    {
        var result = new List<RecentlyClosedWindow>(_count);
        for (int i = 0; i < _count; i++)
        {
            var index = (_head - i + _buffer.Length) % _buffer.Length;
            result.Add(_buffer[index]);
        }

        return result;
    }

    /// <inheritdoc />
    public void Add(nint hwnd, string title, string processName, uint processId)
    {
        _head = (_head + 1) % _buffer.Length;
        _buffer[_head] = new RecentlyClosedWindow(hwnd, title, processName, processId, DateTimeOffset.UtcNow);
        if (_count < _buffer.Length)
        {
            _count++;
        }
    }

    /// <inheritdoc />
    public bool CanRestore(int index)
    {
        if (index < 0 || index >= _count)
        {
            return false;
        }

        var bufferIndex = (_head - index + _buffer.Length) % _buffer.Length;
        var entry = _buffer[bufferIndex];

        try
        {
            var process = Process.GetProcessById((int)entry.ProcessId);
            return !process.HasExited;
        }
        catch
        {
            return false;
        }
    }

    /// <inheritdoc />
    public nint GetHwnd(int index)
    {
        if (index < 0 || index >= _count)
        {
            return IntPtr.Zero;
        }

        var bufferIndex = (_head - index + _buffer.Length) % _buffer.Length;
        return _buffer[bufferIndex].Hwnd;
    }
}
