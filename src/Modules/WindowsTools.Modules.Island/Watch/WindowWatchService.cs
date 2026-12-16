using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using WindowsTools.Core.Activities;
using WindowsTools.Interop;

namespace WindowsTools.Modules.Island.Watch;

/// <summary>Watches a user-selected window region via Windows.Graphics.Capture and publishes status/alerts to Island.</summary>
public sealed class IslandWatchService : IAsyncDisposable
{
    /// <summary>Activity hub identifier published by the Watch service.</summary>
    public const string ActivityId = "island.watch";
    private static readonly TimeSpan _minSampleInterval = TimeSpan.FromMilliseconds(1500);

    private readonly IActivityHub _activityHub;
    private readonly TimeProvider _timeProvider;
    private readonly WatchEvaluator _evaluator = new();

    private WatchConfig? _config;
    private IDirect3DDevice? _d3dDevice;
    private GraphicsCaptureItem? _item;
    private Direct3D11CaptureFramePool? _framePool;
    private GraphicsCaptureSession? _session;
    private OcrEngine? _ocrEngine;
    private DateTimeOffset _lastProcessedUtc = DateTimeOffset.MinValue;
    private string _statusMessage = string.Empty;
    private bool _triggered;
    private int _processing;

    /// <summary>Initializes a new instance of the <see cref="IslandWatchService"/> class.</summary>
    public IslandWatchService(IActivityHub activityHub, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(activityHub);
        _activityHub = activityHub;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Raised when Watch state changes.</summary>
    public event EventHandler? StateChanged;

    /// <summary>Gets whether a window region is currently being watched.</summary>
    public bool IsWatching => _config is not null;

    /// <summary>Gets active watch configuration, if any.</summary>
    public WatchConfig? ActiveConfig => _config;

    /// <summary>Gets visible top-level candidate windows for picking without manual handle entry.</summary>
    public static IReadOnlyList<WatchCandidateWindow> ListCandidateWindows()
    {
        var currentPid = Environment.ProcessId;
        var list = new List<WatchCandidateWindow>();
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                if (proc.Id != currentPid && proc.MainWindowHandle != 0 && !string.IsNullOrWhiteSpace(proc.MainWindowTitle))
                {
                    list.Add(new WatchCandidateWindow(proc.MainWindowHandle, proc.MainWindowTitle));
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { /* Ignore exiting processes. */ }
            finally { proc.Dispose(); }
        }

        return list.OrderBy(w => w.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Starts low-frequency capture of <paramref name="config"/>.</summary>
    public Task<bool> StartWatchAsync(WatchConfig config, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        ct.ThrowIfCancellationRequested();
        StopWatch();

        var item = WindowCaptureInterop.TryCreateItemForWindow(config.WindowHwnd);
        if (item is null) { return Task.FromResult(false); }

        try
        {
            _d3dDevice = WindowCaptureInterop.CreateDirect3DDevice();
            _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                _d3dDevice,
                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                1,
                item.Size);
            _session = _framePool.CreateCaptureSession(item);
            _item = item;
            _config = config;
            _triggered = false;
            _evaluator.Reset();
            _statusMessage = IslandStrings.Get("Island_Watch_Monitoring", "Watching region");

            if (config.Mode == WatchTriggerMode.TextAppears)
            {
                _ocrEngine ??= OcrEngine.TryCreateFromUserProfileLanguages();
            }

            _item.Closed += OnCapturedWindowClosed;
            _framePool.FrameArrived += OnFrameArrived;
            _session.StartCapture();

            PublishActivity(ActivityPriority.Normal, ActivityState.Active);
            StateChanged?.Invoke(this, EventArgs.Empty);
            return Task.FromResult(true);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or PlatformNotSupportedException)
        {
            StopWatch();
            return Task.FromResult(false);
        }
    }

    /// <summary>Stops capture and releases all Direct3D11 and WinRT capture objects cleanly.</summary>
    public void StopWatch()
    {
        if (_item is not null) { _item.Closed -= OnCapturedWindowClosed; }
        if (_framePool is not null) { _framePool.FrameArrived -= OnFrameArrived; }
        _session?.Dispose();
        _framePool?.Dispose();
        _d3dDevice?.Dispose();
        _session = null;
        _framePool = null;
        _item = null;
        _d3dDevice = null;
        _config = null;
        _triggered = false;
        _activityHub.Remove(ActivityId);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync()
    {
        StopWatch();
        return ValueTask.CompletedTask;
    }

    private void OnCapturedWindowClosed(GraphicsCaptureItem sender, object args) => StopWatch();

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        using var frame = sender.TryGetNextFrame();
        var cfg = _config;
        if (frame is null || cfg is null) { return; }

        var now = _timeProvider.GetUtcNow();
        if (now - _lastProcessedUtc < _minSampleInterval) { return; }
        if (Interlocked.CompareExchange(ref _processing, 1, 0) != 0) { return; }

        _lastProcessedUtc = now;
        _ = ProcessFrameAsync(frame, cfg, now);
    }

    private async Task ProcessFrameAsync(Direct3D11CaptureFrame frame, WatchConfig cfg, DateTimeOffset now)
    {
        try
        {
            using var bitmap = await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface);
            if (_config is null) { return; }

            var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
            bitmap.CopyToBuffer(pixels.AsBuffer());

            string? ocrText = null;
            if (cfg.Mode == WatchTriggerMode.TextAppears && _ocrEngine is not null)
            {
                var ocr = await _ocrEngine.RecognizeAsync(bitmap);
                ocrText = ocr.Text;
            }

            var (_, hit) = _evaluator.Evaluate(pixels, bitmap.PixelWidth, bitmap.PixelHeight, cfg, ocrText, now);
            if (hit && !_triggered)
            {
                _triggered = true;
                _statusMessage = IslandStrings.Get("Island_Watch_Triggered", "Condition met!");
                PublishActivity(ActivityPriority.High, ActivityState.WaitingForUser);
                StateChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { /* Frame surface invalidated as window closed. */ }
        finally
        {
            Interlocked.Exchange(ref _processing, 0);
        }
    }

    private void PublishActivity(ActivityPriority priority, ActivityState state)
    {
        var cfg = _config;
        if (cfg is null) { return; }

        _activityHub.Update(new ActivityDescriptor(
            ActivityId,
            IslandModule.ModuleId,
            cfg.WindowTitle,
            _statusMessage,
            "\uE7B3",
            priority,
            state,
            OnPrimaryAction: StopWatch));
    }
}
