using WindowsTools.Modules.Tools.KillProcess;
using Xunit;

namespace WindowsTools.Modules.Tools.Tests;

public sealed class KillProcessControllerTests
{
    private sealed class FakeProcessService : IProcessService
    {
        public List<ProcessEntry> Processes { get; } =
        [
            new ProcessEntry(4, "System", null, null, true),
            new ProcessEntry(1024, "notepad", "Untitled - Notepad", @"C:\Windows\System32\notepad.exe", false),
            new ProcessEntry(2048, "code", "Visual Studio Code", @"C:\Program Files\VSCode\Code.exe", false),
            new ProcessEntry(512, "csrss", null, null, true)
        ];

        public int? LastKilledId { get; private set; }
        public int? LastKilledTreeId { get; private set; }
        public int? LastRestartedId { get; private set; }

        public Task<IReadOnlyList<ProcessEntry>> GetProcessesAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ProcessEntry>>(Processes);

        public Task<ProcessActionResult> KillAsync(int processId, CancellationToken ct = default)
        {
            LastKilledId = processId;
            return Task.FromResult(new ProcessActionResult(true));
        }

        public Task<ProcessActionResult> KillTreeAsync(int processId, CancellationToken ct = default)
        {
            LastKilledTreeId = processId;
            return Task.FromResult(new ProcessActionResult(true));
        }

        public Task<ProcessActionResult> RestartAsync(int processId, CancellationToken ct = default)
        {
            LastRestartedId = processId;
            return Task.FromResult(new ProcessActionResult(true));
        }
    }

    [Fact]
    public void IsProtectedProcessProtectsSystemAndCurrentProcess()
    {
        Assert.True(KillProcessController.IsProtectedProcess(0, "Idle"));
        Assert.True(KillProcessController.IsProtectedProcess(4, "System"));
        Assert.True(KillProcessController.IsProtectedProcess(500, "csrss"));
        Assert.True(KillProcessController.IsProtectedProcess(501, "LSASS"));
        Assert.True(KillProcessController.IsProtectedProcess(Environment.ProcessId, "testhost"));
        Assert.False(KillProcessController.IsProtectedProcess(1024, "notepad"));
    }

    [Fact]
    public async Task SearchAsyncFiltersByNameTitleOrPid()
    {
        var service = new FakeProcessService();
        var controller = new KillProcessController(service);

        var byName = await controller.SearchAsync("note");
        Assert.Single(byName);
        Assert.Equal(1024, byName[0].Id);

        var byTitle = await controller.SearchAsync("Visual Studio");
        Assert.Single(byTitle);
        Assert.Equal(2048, byTitle[0].Id);

        var byPid = await controller.SearchAsync("2048");
        Assert.Single(byPid);
        Assert.Equal("code", byPid[0].Name);
    }

    [Fact]
    public async Task KillAndKillTreeAndRestartRejectProtectedProcesses()
    {
        var service = new FakeProcessService();
        var controller = new KillProcessController(service);
        var protectedProc = service.Processes[0];

        var killResult = await controller.KillAsync(protectedProc);
        var treeResult = await controller.KillTreeAsync(protectedProc);
        var restartResult = await controller.RestartAsync(protectedProc);

        Assert.False(killResult.Success);
        Assert.False(treeResult.Success);
        Assert.False(restartResult.Success);
        Assert.Null(service.LastKilledId);
        Assert.Null(service.LastKilledTreeId);
        Assert.Null(service.LastRestartedId);
    }

    [Fact]
    public async Task KillAndKillTreeAndRestartInvokeServiceForUnprotectedProcesses()
    {
        var service = new FakeProcessService();
        var controller = new KillProcessController(service);
        var notepad = service.Processes[1];

        Assert.True((await controller.KillAsync(notepad)).Success);
        Assert.Equal(1024, service.LastKilledId);

        Assert.True((await controller.KillTreeAsync(notepad)).Success);
        Assert.Equal(1024, service.LastKilledTreeId);

        Assert.True((await controller.RestartAsync(notepad)).Success);
        Assert.Equal(1024, service.LastRestartedId);
    }
}
