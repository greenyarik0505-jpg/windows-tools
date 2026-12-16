using System.Globalization;
using WindowsTools.Core.Telemetry;

namespace WindowsTools.ThermalHelper;

/// <summary>Parsed command-line configuration for the elevated thermal helper process.</summary>
public sealed record ThermalHelperOptions(
    string PipeName,
    int? ParentPid,
    string? ClientSid);

/// <summary>Parses command-line switches for <c>WindowsTools.ThermalHelper</c>.</summary>
public static class ThermalHelperCliParser
{
    /// <summary>Extracts pipe name, parent PID, and optional allowed client SID from <paramref name="args"/>.</summary>
    public static ThermalHelperOptions Parse(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var pipeName = NamedPipeThermalSource.DefaultPipeName;
        int? parentPid = null;
        string? clientSid = null;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i].Trim();
            if (arg.Equals("--pipe", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                var candidate = args[++i].Trim();
                if (!string.IsNullOrWhiteSpace(candidate))
                {
                    pipeName = candidate;
                }
            }
            else if (arg.Equals("--parent-pid", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                if (int.TryParse(args[++i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0)
                {
                    parentPid = parsed;
                }
            }
            else if (arg.Equals("--client-sid", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                var candidate = args[++i].Trim();
                if (!string.IsNullOrWhiteSpace(candidate))
                {
                    clientSid = candidate;
                }
            }
        }

        return new ThermalHelperOptions(pipeName, parentPid, clientSid);
    }
}
