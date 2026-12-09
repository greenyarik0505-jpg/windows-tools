using Microsoft.Win32;
using Xunit;

namespace WindowsTools.Interop.Tests;

/// <summary>
/// Exercises <see cref="AutostartRegistration"/> against a private HKCU key, never the real Run key.
/// </summary>
public sealed class AutostartRegistrationTests : IDisposable
{
    internal const string TestValueName = "WindowsToolsTest";
    private readonly string _root = $@"Software\WindowsTools.Tests\{Guid.NewGuid():N}";

    private string RunKey => _root + @"\Run";

    private string ApprovedKey => _root + @"\StartupApproved";

    /// <summary>Write, read back a path with spaces, then delete without leaving the value behind.</summary>
    [Fact]
    public void WriteReadAndDelete()
    {
        var registration = new AutostartRegistration(TestValueName, RunKey, ApprovedKey);
        const string command = "\"C:\\Program Files\\Windows Tools\\WindowsTools.App.exe\" --autostart";

        Assert.Null(registration.ReadCommand());

        registration.WriteCommand(command);
        Assert.Equal(command, registration.ReadCommand());

        registration.Delete();
        Assert.Null(registration.ReadCommand());
        registration.Delete();
    }

    /// <summary>The Task Manager "turned off" flag is read, and writing the entry again clears it.</summary>
    [Fact]
    public void ApprovalFlagIsReadAndClearedOnWrite()
    {
        var registration = new AutostartRegistration(TestValueName, RunKey, ApprovedKey);
        registration.WriteCommand("\"C:\\x.exe\"");
        Assert.True(registration.IsApprovedBySystem());

        using (var key = Registry.CurrentUser.CreateSubKey(ApprovedKey, writable: true))
        {
            key.SetValue(TestValueName, new byte[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, RegistryValueKind.Binary);
        }

        Assert.False(registration.IsApprovedBySystem());

        registration.WriteCommand("\"C:\\x.exe\"");
        Assert.True(registration.IsApprovedBySystem());
    }

    /// <inheritdoc />
    public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(_root, throwOnMissingSubKey: false);
}
