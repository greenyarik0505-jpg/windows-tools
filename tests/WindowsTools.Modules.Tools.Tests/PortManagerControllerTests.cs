using WindowsTools.Modules.Tools.PortManager;
using Xunit;

namespace WindowsTools.Modules.Tools.Tests;

public sealed class PortManagerControllerTests
{
    private sealed class FakePortService : IPortService
    {
        public Task<IReadOnlyList<PortEntry>> GetActivePortsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<PortEntry>>(
            [
                new PortEntry("TCP", "127.0.0.1", 5000, "PortManager_State_Listen", 1234, "dotnet"),
                new PortEntry("UDP", "0.0.0.0", 5353, "PortManager_State_UdpListen", 456, "mDNS")
            ]);
    }

    [Fact]
    public async Task SearchAsync_FiltersByPortProtocolOrProcess()
    {
        var controller = new PortManagerController(new FakePortService());

        var byPort = await controller.SearchAsync("5000");
        Assert.Single(byPort);
        Assert.Equal("dotnet", byPort[0].ProcessName);

        var byProtocol = await controller.SearchAsync("udp");
        Assert.Single(byProtocol);
        Assert.Equal(5353, byProtocol[0].Port);
    }
}
