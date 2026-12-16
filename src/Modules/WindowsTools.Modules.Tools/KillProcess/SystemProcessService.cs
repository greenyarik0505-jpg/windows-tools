using System.ComponentModel;
using System.Diagnostics;

namespace WindowsTools.Modules.Tools.KillProcess;

/// <summary>
/// Default <see cref="IProcessService"/> implementation backed by <see cref="Process"/>.
/// </summary>
public sealed class SystemProcessService : IProcessService
{
    /// <inheritdoc />
    public Task<IReadOnlyList<ProcessEntry>> GetProcessesAsync(CancellationToken ct = default)
    {
        return Task.Run<IReadOnlyList<ProcessEntry>>(() =>
        {
            ct.ThrowIfCancellationRequested();
            var processes = Process.GetProcesses();
            var list = new List<ProcessEntry>(processes.Length);

            foreach (var proc in processes)
            {
                try
                {
                    ct.ThrowIfCancellationRequested();
                    string? path = null;
                    try
                    {
                        path = proc.MainModule?.FileName;
                    }
                    catch (Win32Exception)
                    {
                        // Access denied for elevated or system processes.
                    }
                    catch (InvalidOperationException)
                    {
                        // Process exited while querying.
                    }

                    string? title = null;
                    try
                    {
                        title = string.IsNullOrWhiteSpace(proc.MainWindowTitle) ? null : proc.MainWindowTitle;
                    }
                    catch (InvalidOperationException)
                    {
                        // Process exited.
                    }

                    var isProtected = KillProcessController.IsProtectedProcess(proc.Id, proc.ProcessName);
                    list.Add(new ProcessEntry(proc.Id, proc.ProcessName, title, path, isProtected));
                }
                finally
                {
                    proc.Dispose();
                }
            }

            return list
                .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(p => p.Id)
                .ToList();
        }, ct);
    }

    /// <inheritdoc />
    public Task<ProcessActionResult> KillAsync(int processId, CancellationToken ct = default) =>
        TerminateAsync(processId, entireProcessTree: false, ct);

    /// <inheritdoc />
    public Task<ProcessActionResult> KillTreeAsync(int processId, CancellationToken ct = default) =>
        TerminateAsync(processId, entireProcessTree: true, ct);

    /// <inheritdoc />
    public async Task<ProcessActionResult> RestartAsync(int processId, CancellationToken ct = default)
    {
        string? executablePath;
        try
        {
            using var proc = Process.GetProcessById(processId);
            executablePath = proc.MainModule?.FileName;
        }
        catch (Exception ex) when (ex is ArgumentException or Win32Exception or InvalidOperationException)
        {
            return new ProcessActionResult(false, ex.Message);
        }

        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return new ProcessActionResult(false, "Executable path is unavailable.");
        }

        var killResult = await KillAsync(processId, ct).ConfigureAwait(false);
        if (!killResult.Success)
        {
            return killResult;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = executablePath,
                UseShellExecute = true
            });
            return new ProcessActionResult(true);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return new ProcessActionResult(false, ex.Message);
        }
    }

    private static Task<ProcessActionResult> TerminateAsync(int processId, bool entireProcessTree, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var proc = Process.GetProcessById(processId);
                proc.Kill(entireProcessTree);
                return new ProcessActionResult(true);
            }
            catch (Exception ex) when (ex is ArgumentException or Win32Exception or InvalidOperationException or NotSupportedException)
            {
                return new ProcessActionResult(false, ex.Message);
            }
        }, ct);
    }
}
