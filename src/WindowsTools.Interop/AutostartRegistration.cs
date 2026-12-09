using Microsoft.Win32;

namespace WindowsTools.Interop;

/// <summary>
/// Per-user "run at sign-in" entry under HKCU. Needs no administrator rights.
/// </summary>
/// <remarks>
/// Task Manager and Settings › Apps › Startup do not delete the Run value when the user turns an app off;
/// they write a flag under <c>Explorer\StartupApproved\Run</c>. An odd first byte there means "turned off".
/// </remarks>
public sealed class AutostartRegistration
{
    /// <summary>Default Run key path under HKCU.</summary>
    public const string DefaultRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>Default StartupApproved key path under HKCU.</summary>
    public const string DefaultApprovedKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    private readonly string _valueName;
    private readonly string _runKeyPath;
    private readonly string _approvedKeyPath;

    /// <summary>
    /// Initializes a new instance of the <see cref="AutostartRegistration"/> class.
    /// </summary>
    /// <param name="valueName">Registry value name for this app.</param>
    /// <param name="runKeyPath">Run key path under HKCU; tests pass a private key.</param>
    /// <param name="approvedKeyPath">StartupApproved key path under HKCU; tests pass a private key.</param>
    public AutostartRegistration(
        string valueName,
        string runKeyPath = DefaultRunKeyPath,
        string approvedKeyPath = DefaultApprovedKeyPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(valueName);
        ArgumentException.ThrowIfNullOrWhiteSpace(runKeyPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(approvedKeyPath);
        _valueName = valueName;
        _runKeyPath = runKeyPath;
        _approvedKeyPath = approvedKeyPath;
    }

    /// <summary>Reads the registered command line, or <c>null</c> when there is none.</summary>
    public string? ReadCommand()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_runKeyPath, writable: false);
        return key?.GetValue(_valueName) is string command && command.Length > 0 ? command : null;
    }

    /// <summary>Returns <c>false</c> when the user turned the entry off in Task Manager or Settings.</summary>
    public bool IsApprovedBySystem()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_approvedKeyPath, writable: false);
        return key?.GetValue(_valueName) is not byte[] { Length: > 0 } flags || (flags[0] & 1) == 0;
    }

    /// <summary>Writes the command line and clears the "turned off" flag.</summary>
    /// <param name="command">Full command line.</param>
    public void WriteCommand(string command)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        using (var key = Registry.CurrentUser.CreateSubKey(_runKeyPath, writable: true))
        {
            key.SetValue(_valueName, command, RegistryValueKind.String);
        }

        DeleteApprovalFlag();
    }

    /// <summary>Removes the entry and the "turned off" flag.</summary>
    public void Delete()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(_runKeyPath, writable: true))
        {
            key?.DeleteValue(_valueName, throwOnMissingValue: false);
        }

        DeleteApprovalFlag();
    }

    private void DeleteApprovalFlag()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_approvedKeyPath, writable: true);
        key?.DeleteValue(_valueName, throwOnMissingValue: false);
    }
}
