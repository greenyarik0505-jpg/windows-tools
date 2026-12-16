using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using WindowsTools.Interop;

namespace WindowsTools.Modules.Agents.Terminal;

/// <summary>
/// What is known about one process in the chain from the agent up to its terminal.
/// </summary>
/// <param name="Pid">Process id.</param>
/// <param name="ParentPid">Parent process id, or <c>null</c> when it cannot be read.</param>
/// <param name="StartTime">When the process started; guards against a reused parent id.</param>
/// <param name="MainWindow">Visible top-level window of the process, or 0.</param>
internal sealed record ProcessNode(int Pid, int? ParentPid, DateTime StartTime, nint MainWindow);

/// <summary>What a click on a session did.</summary>
internal enum JumpResult
{
    /// <summary>Nothing could be done.</summary>
    None,

    /// <summary>The window hosting the agent was brought to the front.</summary>
    Window,

    /// <summary>No window was found, so the project folder was opened.</summary>
    Folder,
}

/// <summary>
/// Brings the terminal that hosts an agent session to the front: walks from the agent process up its parents to the
/// first one that owns a visible window (Windows Terminal, the classic console, VS Code). When there is no window,
/// opens the project folder instead. Windows Terminal keeps all tabs in one window, so the window comes up but the
/// tab is not selected.
/// </summary>
internal sealed partial class TerminalJump
{
    private const int _maxDepth = 16;

    private readonly Func<int, ProcessNode?> _lookup;
    private readonly Func<nint, bool> _activate;
    private readonly Func<string, bool> _openFolder;
    private readonly ILogger _logger;

    public TerminalJump(ILogger logger, Func<int, ProcessNode?>? lookup = null, Func<nint, bool>? activate = null, Func<string, bool>? openFolder = null)
    {
        _logger = logger;
        _lookup = lookup ?? LookupProcess;
        _activate = activate ?? WindowPlacementInterop.BringToForeground;
        _openFolder = openFolder ?? OpenFolder;
    }

    /// <summary>Finds the nearest process, starting with the agent itself, that owns a window.</summary>
    public static nint FindWindow(int pid, Func<int, ProcessNode?> lookup)
    {
        var node = lookup(pid);
        var visited = new HashSet<int>();
        for (var depth = 0; node is not null && depth < _maxDepth && visited.Add(node.Pid); depth++)
        {
            if (node.MainWindow != 0)
            {
                return node.MainWindow;
            }

            if (node.ParentPid is not { } parentPid || lookup(parentPid) is not { } parent)
            {
                break;
            }

            // A parent that started after its child is a new process that reused the id of the real, exited parent.
            if (parent.StartTime > node.StartTime)
            {
                break;
            }

            node = parent;
        }

        return 0;
    }

    /// <summary>Activates the session's terminal, or opens its folder. Never throws.</summary>
    public JumpResult Activate(AgentSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        try
        {
            if (session.ProcessId is { } pid)
            {
                var window = FindWindow(pid, _lookup);
                if (window != 0 && _activate(window))
                {
                    return JumpResult.Window;
                }
            }

            return !string.IsNullOrEmpty(session.ProjectPath) && _openFolder(session.ProjectPath)
                ? JumpResult.Folder
                : JumpResult.None;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or COMException or IOException or UnauthorizedAccessException)
        {
            LogJumpFailed(_logger, session.Agent, ex);
            return JumpResult.None;
        }
    }

    // The parent id needs a Win32 call that WindowsTools.Interop does not wrap yet, so the walk stops at the agent
    // process itself; that finds the window only when the agent owns one (a classic console started for it).
    private static ProcessNode? LookupProcess(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return new ProcessNode(pid, ParentPid: null, process.StartTime, process.MainWindowHandle);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static bool OpenFolder(string path)
    {
        if (!Directory.Exists(path))
        {
            return false;
        }

        var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
        start.ArgumentList.Add(path);
        using var process = Process.Start(start);
        return true;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not bring the {Agent} session's terminal to the front.")]
    private static partial void LogJumpFailed(ILogger logger, AgentKind agent, Exception exception);
}
