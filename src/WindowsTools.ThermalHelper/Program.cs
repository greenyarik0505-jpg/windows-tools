using System.Diagnostics;
using WindowsTools.ThermalHelper;

var options = ThermalHelperCliParser.Parse(args);
using var instanceMutex = new Mutex(initiallyOwned: true, $@"Local\WindowsTools.ThermalHelper.{options.PipeName}", out var createdNew);
if (!createdNew)
{
    return;
}

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

var parentWatchTask = WatchParentProcessAsync(options.ParentPid, cts);

try
{
    var source = new WmiThermalSensorSource();
    using var server = new ThermalPipeServer(source, options.PipeName, options.ClientSid);
    await server.RunAsync(cts.Token).ConfigureAwait(false);
}
catch (OperationCanceledException)
{
    // Expected shutdown when cancelled or parent process exits.
}
finally
{
    await cts.CancelAsync().ConfigureAwait(false);
    await parentWatchTask.ConfigureAwait(false);
}

static async Task WatchParentProcessAsync(int? parentPid, CancellationTokenSource cts)
{
    if (parentPid is not int pid)
    {
        return;
    }

    try
    {
        using var parent = Process.GetProcessById(pid);
        await parent.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        await cts.CancelAsync().ConfigureAwait(false);
    }
    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OperationCanceledException)
    {
        await cts.CancelAsync().ConfigureAwait(false);
    }
}
