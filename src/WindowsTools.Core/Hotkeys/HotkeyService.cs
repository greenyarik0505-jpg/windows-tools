using Microsoft.Extensions.Logging;

namespace WindowsTools.Core.Hotkeys;

/// <summary>
/// Default implementation of <see cref="IHotkeyService"/> with module/system conflict detection
/// and UI-thread callback dispatch.
/// </summary>
/// <remarks>
/// The backend may marshal <c>Register</c>/<c>Unregister</c> to its message thread and wait for it,
/// while that same thread raises <see cref="IHotkeyBackend.HotkeyPressed"/>. The press path therefore
/// never takes <c>_gate</c>: it reads an immutable id-to-entry snapshot that is republished under the lock.
/// </remarks>
public sealed partial class HotkeyService : IHotkeyService, IDisposable
{
    private readonly IHotkeyBackend _backend;
    private readonly ILogger<HotkeyService> _logger;
    private readonly SynchronizationContext? _uiContext;
    private readonly Lock _gate = new();
    private readonly Dictionary<(string ModuleId, string ActionId), RegistrationEntry> _byKey = [];
    private Dictionary<int, RegistrationEntry> _byId = [];
    private int _nextId = 1;
    private volatile bool _disposed;

    /// <summary>
    /// Initializes a new instance of <see cref="HotkeyService"/>.
    /// </summary>
    /// <param name="backend">The platform hotkey backend.</param>
    /// <param name="logger">Logger instance.</param>
    /// <param name="uiContext">
    /// Optional UI <see cref="SynchronizationContext"/> used to dispatch hotkey callbacks.
    /// Defaults to <see cref="SynchronizationContext.Current"/> when omitted.
    /// </param>
    public HotkeyService(
        IHotkeyBackend backend,
        ILogger<HotkeyService> logger,
        SynchronizationContext? uiContext = null)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _uiContext = uiContext ?? SynchronizationContext.Current;
        _backend.HotkeyPressed += OnBackendHotkeyPressed;
    }

    /// <inheritdoc />
    public HotkeyRegistrationResult Register(string moduleId, string actionId, HotkeyGesture gesture, Action callback)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);
        ArgumentNullException.ThrowIfNull(gesture);
        ArgumentNullException.ThrowIfNull(callback);

        if (gesture.IsEmpty)
        {
            return HotkeyRegistrationResult.Invalid("Hotkey gesture cannot be empty.");
        }

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var key = (moduleId, actionId);
            if (FindModuleConflict(moduleId, actionId, gesture) is { } conflictModuleId)
            {
                LogModuleConflict(_logger, gesture, moduleId, actionId, conflictModuleId);
                return HotkeyRegistrationResult.ModuleConflict(conflictModuleId, gesture);
            }

            if (_byKey.TryGetValue(key, out var existing))
            {
                if (existing.Gesture == gesture)
                {
                    _byKey[key] = existing with { Callback = callback };
                    SetById(existing.Id, _byKey[key]);
                    return HotkeyRegistrationResult.Ok();
                }

                _backend.Unregister(existing.Id);
                RemoveById(existing.Id);
                _byKey.Remove(key);
            }

            var id = _nextId++;
            if (!_backend.Register(id, gesture.Modifiers, gesture.VirtualKey))
            {
                LogSystemConflict(_logger, gesture, moduleId, actionId);
                return HotkeyRegistrationResult.SystemConflict(gesture);
            }

            var entry = new RegistrationEntry(id, moduleId, actionId, gesture, callback);
            _byKey[key] = entry;
            SetById(id, entry);
            LogRegistered(_logger, gesture, moduleId, actionId);
            return HotkeyRegistrationResult.Ok();
        }
    }

    /// <inheritdoc />
    public bool Unregister(string moduleId, string actionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);

        lock (_gate)
        {
            if (!_byKey.Remove((moduleId, actionId), out var entry))
            {
                return false;
            }

            RemoveById(entry.Id);
            _backend.Unregister(entry.Id);
            LogUnregistered(_logger, entry.Gesture, moduleId, actionId);
            return true;
        }
    }

    /// <inheritdoc />
    public int UnregisterModule(string moduleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);

        lock (_gate)
        {
            var toRemove = _byKey
                .Where(pair => pair.Key.ModuleId.Equals(moduleId, StringComparison.Ordinal))
                .Select(pair => pair.Value)
                .ToList();

            foreach (var entry in toRemove)
            {
                _byKey.Remove((entry.ModuleId, entry.ActionId));
                RemoveById(entry.Id);
                _backend.Unregister(entry.Id);
            }

            if (toRemove.Count > 0)
            {
                LogModuleUnregistered(_logger, toRemove.Count, moduleId);
            }

            return toRemove.Count;
        }
    }

    /// <inheritdoc />
    public HotkeyRegistrationResult CheckConflict(string moduleId, string actionId, HotkeyGesture gesture)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        ArgumentException.ThrowIfNullOrWhiteSpace(actionId);
        ArgumentNullException.ThrowIfNull(gesture);

        if (gesture.IsEmpty)
        {
            return HotkeyRegistrationResult.Invalid("Hotkey gesture cannot be empty.");
        }

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (FindModuleConflict(moduleId, actionId, gesture) is { } conflictModuleId)
            {
                return HotkeyRegistrationResult.ModuleConflict(conflictModuleId, gesture);
            }

            if (_byKey.TryGetValue((moduleId, actionId), out var existing) && existing.Gesture == gesture)
            {
                return HotkeyRegistrationResult.Ok();
            }

            var probeId = _nextId++;
            if (!_backend.Register(probeId, gesture.Modifiers, gesture.VirtualKey))
            {
                return HotkeyRegistrationResult.SystemConflict(gesture);
            }

            _backend.Unregister(probeId);
            return HotkeyRegistrationResult.Ok();
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<HotkeyRegistrationInfo> GetRegisteredHotkeys()
    {
        lock (_gate)
        {
            return _byKey.Values
                .Select(entry => new HotkeyRegistrationInfo(entry.ModuleId, entry.ActionId, entry.Gesture))
                .ToList();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _backend.HotkeyPressed -= OnBackendHotkeyPressed;

            foreach (var entry in _byId.Values)
            {
                _backend.Unregister(entry.Id);
            }

            _byKey.Clear();
            Volatile.Write(ref _byId, []);
        }
    }

    private string? FindModuleConflict(string moduleId, string actionId, HotkeyGesture gesture)
    {
        foreach (var entry in _byKey.Values)
        {
            if (entry.Gesture == gesture &&
                (!entry.ModuleId.Equals(moduleId, StringComparison.Ordinal) ||
                 !entry.ActionId.Equals(actionId, StringComparison.Ordinal)))
            {
                return entry.ModuleId;
            }
        }

        return null;
    }

    // Copy-on-write so OnBackendHotkeyPressed can read without the lock. Callers hold _gate.
    private void SetById(int id, RegistrationEntry entry) =>
        Volatile.Write(ref _byId, new Dictionary<int, RegistrationEntry>(_byId) { [id] = entry });

    private void RemoveById(int id)
    {
        if (!_byId.ContainsKey(id))
        {
            return;
        }

        var next = new Dictionary<int, RegistrationEntry>(_byId);
        next.Remove(id);
        Volatile.Write(ref _byId, next);
    }

    private void OnBackendHotkeyPressed(int id)
    {
        if (_disposed || !Volatile.Read(ref _byId).TryGetValue(id, out var entry))
        {
            return;
        }

        if (_uiContext is not null)
        {
            _uiContext.Post(static state => ((InvocationState)state!).Invoke(), new InvocationState(this, entry));
        }
        else
        {
            InvokeCallback(entry);
        }
    }

    // A throwing module callback must not crash the UI thread or the backend message loop.
    private void InvokeCallback(RegistrationEntry entry)
    {
        try
        {
            entry.Callback();
        }
        catch (Exception ex)
        {
            LogCallbackFailed(_logger, entry.Gesture, entry.ModuleId, entry.ActionId, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Hotkey {Gesture} for {ModuleId}.{ActionId} conflicts with {ConflictModuleId}.")]
    private static partial void LogModuleConflict(ILogger logger, HotkeyGesture gesture, string moduleId, string actionId, string conflictModuleId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "System hotkey conflict for {Gesture} ({ModuleId}.{ActionId}).")]
    private static partial void LogSystemConflict(ILogger logger, HotkeyGesture gesture, string moduleId, string actionId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Registered hotkey {Gesture} for {ModuleId}.{ActionId}.")]
    private static partial void LogRegistered(ILogger logger, HotkeyGesture gesture, string moduleId, string actionId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Unregistered hotkey {Gesture} for {ModuleId}.{ActionId}.")]
    private static partial void LogUnregistered(ILogger logger, HotkeyGesture gesture, string moduleId, string actionId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Unregistered {Count} hotkeys for module {ModuleId}.")]
    private static partial void LogModuleUnregistered(ILogger logger, int count, string moduleId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Hotkey callback for {Gesture} ({ModuleId}.{ActionId}) threw an exception.")]
    private static partial void LogCallbackFailed(ILogger logger, HotkeyGesture gesture, string moduleId, string actionId, Exception exception);

    private sealed record InvocationState(HotkeyService Service, RegistrationEntry Entry)
    {
        public void Invoke() => Service.InvokeCallback(Entry);
    }

    private sealed record RegistrationEntry(
        int Id,
        string ModuleId,
        string ActionId,
        HotkeyGesture Gesture,
        Action Callback);
}
