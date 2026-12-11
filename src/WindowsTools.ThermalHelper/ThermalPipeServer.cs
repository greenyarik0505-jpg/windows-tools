using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using WindowsTools.Core.Telemetry;

namespace WindowsTools.ThermalHelper;

/// <summary>Serves thermal snapshots over a user-scoped named pipe consumed by <see cref="NamedPipeThermalSource"/>.</summary>
[SupportedOSPlatform("windows")]
public sealed class ThermalPipeServer : IDisposable
{
    private readonly ISystemThermalSource _source;
    private readonly string _pipeName;
    private readonly string? _clientSid;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _snapshotGate = new(1, 1);

    private SystemThermalSnapshot? _cachedSnapshot;
    private DateTimeOffset _cachedAtUtc = DateTimeOffset.MinValue;

    /// <summary>Initializes a new instance of the <see cref="ThermalPipeServer"/> class.</summary>
    public ThermalPipeServer(
        ISystemThermalSource source,
        string pipeName = NamedPipeThermalSource.DefaultPipeName,
        string? clientSid = null,
        TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);

        _source = source;
        _pipeName = pipeName;
        _clientSid = clientSid;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Runs the pipe accept loop until <paramref name="ct"/> is cancelled.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        var pipeSecurity = BuildPipeSecurity(_clientSid);

        while (!ct.IsCancellationRequested)
        {
            await using var server = NamedPipeServerStreamAcl.Create(
                _pipeName,
                PipeDirection.InOut,
                NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous,
                0,
                0,
                pipeSecurity);

            await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
            try
            {
                var snapshot = await GetCachedOrFreshSnapshotAsync(ct).ConfigureAwait(false);
                await JsonSerializer.SerializeAsync(server, snapshot, cancellationToken: ct).ConfigureAwait(false);
                await server.FlushAsync(ct).ConfigureAwait(false);
            }
            catch (IOException)
            {
                // Client disconnected or timed out mid-transfer; continue serving next request.
            }
        }
    }

    /// <summary>Builds a discretionary ACL restricting pipe access to the helper user and optional caller SID.</summary>
    internal static PipeSecurity BuildPipeSecurity(string? clientSid)
    {
        var security = new PipeSecurity();
        var currentUser = WindowsIdentity.GetCurrent().User;
        if (currentUser is not null)
        {
            security.AddAccessRule(new PipeAccessRule(currentUser, PipeAccessRights.FullControl, AccessControlType.Allow));
        }

        if (!string.IsNullOrWhiteSpace(clientSid))
        {
            try
            {
                var sid = new SecurityIdentifier(clientSid);
                if (currentUser is null || !sid.Equals(currentUser))
                {
                    security.AddAccessRule(new PipeAccessRule(sid, PipeAccessRights.FullControl, AccessControlType.Allow));
                }
            }
            catch (ArgumentException)
            {
                // Ignore malformed SID strings from untrusted CLI inputs.
            }
        }

        return security;
    }

    private async Task<SystemThermalSnapshot> GetCachedOrFreshSnapshotAsync(CancellationToken ct)
    {
        await _snapshotGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = _timeProvider.GetUtcNow();
            if (_cachedSnapshot is not null && (now - _cachedAtUtc) < TimeSpan.FromSeconds(1))
            {
                return _cachedSnapshot;
            }

            var snapshot = await _source.ReadSnapshotAsync(ct).ConfigureAwait(false);
            _cachedSnapshot = snapshot;
            _cachedAtUtc = _timeProvider.GetUtcNow();
            return snapshot;
        }
        finally
        {
            _snapshotGate.Release();
        }
    }

    /// <summary>Releases pipe synchronization resources.</summary>
    public void Dispose() => _snapshotGate.Dispose();
}
