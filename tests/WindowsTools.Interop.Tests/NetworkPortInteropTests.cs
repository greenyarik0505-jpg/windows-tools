using Xunit;

namespace WindowsTools.Interop.Tests;

/// <summary>
/// Smoke tests for <see cref="NetworkPortInterop"/>.
/// </summary>
public sealed class NetworkPortInteropTests
{
    /// <summary>Ensures the IP helper query returns without throwing on Windows.</summary>
    [Fact]
    public void QueryOwnedEndpoints_ReturnsSnapshot()
    {
        var interop = new NetworkPortInterop();
        var endpoints = interop.QueryOwnedEndpoints();
        Assert.NotNull(endpoints);
    }
}
