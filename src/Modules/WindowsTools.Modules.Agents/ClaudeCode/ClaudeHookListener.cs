using System.IO.Pipes;
using System.Text;
using Microsoft.Extensions.Logging;

namespace WindowsTools.Modules.Agents.ClaudeCode;

/// <summary>
/// Receives Claude Code hook events on a named pipe that only the current Windows user can open.
/// Runs only while the Agents module is running; <see cref="StopAsync"/> closes the pipe and ends the loop.
/// </summary>
public sealed partial class ClaudeHookListener : IAsyncDisposable
{
    // The script sends a few short fields; anything bigger is not ours and is dropped unread.
    private const int _maxPayloadBytes = 16 * 1024;

    private readonly string _pipeName;
    private readonly Action<ClaudeHookEvent> _onEvent;
    private readonly ILogger _logger;
    private readonly TimeProvider _time;

    private CancellationTokenSource? _cts;
    private Task? _loop;

    /// <summary>
    /// Initializes a new instance of the <see cref="ClaudeHookListener"/> class.
    /// </summary>
    /// <param name="onEvent">Called on a background thread for each recognized event.</param>
    /// <param name="logger">Logger; never receives payload text.</param>
    /// <param name="pipeName">Pipe name; defaults to the per-user name the hook script uses.</param>
    /// <param name="time">Clock; tests pass a fake one.</param>
    public ClaudeHookListener(Action<ClaudeHookEvent> onEvent, ILogger<ClaudeHookListener> logger, string? pipeName = null, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(onEvent);
        ArgumentNullException.ThrowIfNull(logger);
        _onEvent = onEvent;
        _logger = logger;
        _pipeName = pipeName ?? ClaudePaths.PipeName;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Starts accepting connections.</summary>
    public void Start()
    {
        if (_loop is not null)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => RunAsync(_cts.Token));
    }

    /// <summary>Stops accepting connections and closes the pipe.</summary>
    public async Task StopAsync()
    {
        if (_cts is null || _loop is null)
        {
            return;
        }

        await _cts.CancelAsync().ConfigureAwait(false);
        try
        {
            await _loop.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected on shutdown.
        }

        _cts.Dispose();
        _cts = null;
        _loop = null;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                // CurrentUserOnly: Windows denies the pipe to every other account, including other users' processes.
                await using var server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.In,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                var payload = await ReadPayloadAsync(server, ct).ConfigureAwait(false);
                if (payload is null)
                {
                    continue;
                }

                var hookEvent = ClaudeHookEvent.Parse(payload, _time.GetUtcNow());
                if (hookEvent is not null)
                {
                    _onEvent(hookEvent);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (IOException ex)
            {
                // A client that disconnects early, or another process holding the name; retry after a pause.
                LogPipeFailed(_logger, ex);
                await Task.Delay(TimeSpan.FromSeconds(1), ct).ConfigureAwait(false);
            }
            catch (UnauthorizedAccessException ex)
            {
                LogPipeFailed(_logger, ex);
                await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            }
        }
    }

    private static async Task<string?> ReadPayloadAsync(Stream stream, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));

        var buffer = new byte[_maxPayloadBytes + 1];
        var total = 0;
        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(total), timeout.Token).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > _maxPayloadBytes)
                {
                    return null;
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // A client that connects and never writes must not stall the loop.
            return null;
        }

        return Encoding.UTF8.GetString(buffer, 0, total);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Claude Code hook pipe failed; retrying.")]
    private static partial void LogPipeFailed(ILogger logger, Exception exception);
}
