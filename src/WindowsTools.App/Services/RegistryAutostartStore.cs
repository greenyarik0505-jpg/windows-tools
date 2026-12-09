using WindowsTools.Core.Startup;
using WindowsTools.Interop;

namespace WindowsTools.App.Services;

/// <summary>
/// Connects the Core autostart logic to the HKCU Run key.
/// </summary>
internal sealed class RegistryAutostartStore : IAutostartStore
{
    private readonly AutostartRegistration _registration = new("WindowsTools");

    public string? ReadCommand() => _registration.ReadCommand();

    public bool IsApprovedBySystem() => _registration.IsApprovedBySystem();

    public void WriteCommand(string command) => _registration.WriteCommand(command);

    public void Delete() => _registration.Delete();
}
