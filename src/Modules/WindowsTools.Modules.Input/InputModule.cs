using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WindowsTools.Core.Hooks;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Modules;
using WindowsTools.Core.Settings;
using WindowsTools.Interop;

namespace WindowsTools.Modules.Input;

/// <summary>
/// Input module: focus follows mouse and pointer acceleration.
/// </summary>
public sealed class InputModule : IModule, IModuleSettingsProvider
{
    /// <summary>
    /// Stable module identifier.
    /// </summary>
    public const string ModuleId = "input";

    private const string _settingsSection = "input";

    private readonly HashSet<int> _swallowedButtons = [];

    private IServiceProvider? _services;
    private InputSettings? _settings;
    private IDisposable? _mouseInterception;
    private IDisposable? _keyboardInterception;
    private InputDebounceFilter _debounce = new(TimeSpan.FromMilliseconds(30));
    private SnippetExpander _snippets = new();
    private bool _snippetsEnabled;
    private readonly Lock _smoothGate = new();
    private readonly Queue<(int Delta, bool Horizontal)> _smoothSteps = new();
    private Timer? _smoothTimer;

    /// <inheritdoc />
    public string Id => ModuleId;

    /// <inheritdoc />
    public ModuleMetadata Metadata => new(
        Name: "Input",
        Description: "Mouse and keyboard helpers.",
        IconGlyph: "\uE961",
        EnabledByDefault: false);

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<PointerAccelerationService>();
        services.TryAddSingleton<FocusFollowsMouseService>();
        services.TryAddSingleton<CloseProtectionService>();
        services.TryAddSingleton<SuperKeyService>();
    }

    /// <summary>
    /// Attaches the built service provider so the module can resolve services during lifecycle calls.
    /// </summary>
    public void AttachServices(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
    }

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken ct)
    {
        if (_services is null)
        {
            return;
        }

        _services.GetRequiredService<ILocalizationService>().RegisterProvider(
            new ReswStringResourceProvider(ModuleId, typeof(InputModule).Assembly, "WindowsTools.Modules.Input"));

        _settings = await _services
            .GetRequiredService<ISettingsStore>()
            .LoadAsync(_settingsSection, new InputSettings(), ct)
            .ConfigureAwait(false);

        Apply(_settings);
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken ct)
    {
        _services?.GetService<PointerAccelerationService>()?.Restore();
        _services?.GetService<FocusFollowsMouseService>()?.Stop();
        _services?.GetService<CloseProtectionService>()?.Stop();
        _services?.GetService<SuperKeyService>()?.Stop();
        _mouseInterception?.Dispose();
        _mouseInterception = null;
        _swallowedButtons.Clear();
        _keyboardInterception?.Dispose();
        _keyboardInterception = null;
        _debounce = new InputDebounceFilter(TimeSpan.FromMilliseconds(30));
        _snippets = new SnippetExpander();
        _snippetsEnabled = false;
        lock (_smoothGate)
        {
            _smoothTimer?.Dispose();
            _smoothTimer = null;
            _smoothSteps.Clear();
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public object CreateSettingsContent()
    {
        if (_services is null || _settings is null)
        {
            throw new InvalidOperationException("The Input module is not running.");
        }

        return new InputSettingsView(
            _settings,
            ApplyAndSaveAsync,
            _services.GetRequiredService<ILocalizationService>()).Create();
    }

    private void Apply(InputSettings settings)
    {
        if (_services is null)
        {
            return;
        }

        var acceleration = _services.GetRequiredService<PointerAccelerationService>();
        if (settings.DisablePointerAcceleration)
        {
            acceleration.Apply();
        }
        else
        {
            acceleration.Restore();
        }

        var focusFollowsMouse = _services.GetRequiredService<FocusFollowsMouseService>();
        if (settings.FocusFollowsMouse)
        {
            focusFollowsMouse.Start();
        }
        else
        {
            focusFollowsMouse.Stop();
        }

        var closeProtection = _services.GetRequiredService<CloseProtectionService>();
        if (settings.CloseProtection)
        {
            closeProtection.Start();
        }
        else
        {
            closeProtection.Stop();
        }

        ApplyMouseButtons(settings);

        var superKey = _services.GetRequiredService<SuperKeyService>();
        if (settings.SuperKey)
        {
            superKey.Start();
        }
        else
        {
            superKey.Stop();
        }

        _snippetsEnabled = settings.Snippets;
        _snippets = new SnippetExpander(SnippetParser.Parse(settings.SnippetLines));

        if (settings.Debounce || settings.Snippets)
        {
            _keyboardInterception ??= _services.GetRequiredService<IHookService>().SubscribeKeyboardInterception(OnKeyboard);
        }
        else
        {
            _keyboardInterception?.Dispose();
            _keyboardInterception = null;
            _debounce = new InputDebounceFilter(TimeSpan.FromMilliseconds(30));
        }
    }

    private bool OnKeyboard(KeyboardHookEvent args)
    {
        if (args.IsInjected)
        {
            return false;
        }

        if (_snippetsEnabled && args.IsKeyDown && TryExpandSnippet(args))
        {
            return true;
        }

        return !_debounce.ShouldAllow(args.VirtualKey, args.IsKeyDown);
    }

    private bool TryExpandSnippet(KeyboardHookEvent args)
    {
        if (args.VirtualKey == 0x08)
        {
            _ = _snippets.OnCharacterTyped('\b');
            return false;
        }

        var shiftHeld =
            PointerInterop.IsKeyDown(0x10) ||
            PointerInterop.IsKeyDown(0xA0) ||
            PointerInterop.IsKeyDown(0xA1);
        if (TypedCharacterMap.GetCharacter(args.VirtualKey, shiftHeld) is not { } character)
        {
            return false;
        }

        var matched = _snippets.OnCharacterTyped(character);
        if (matched is null)
        {
            return false;
        }

        // The last trigger character is swallowed below, so only the already typed ones are erased.
        InputInjectionInterop.SendBackspaces(matched.Trigger.Length - 1);
        InputInjectionInterop.SendText(matched.Expansion);
        return true;
    }

    private void ApplyMouseButtons(InputSettings settings)
    {
        if (_services is null)
        {
            return;
        }

        var needsMouseHook =
            settings.InvertScroll ||
            settings.HorizontalWithShift ||
            settings.SmoothScroll ||
            MouseButtonMapping.Resolve(MouseButtonMapping.BackButton, settings.MouseBack, settings.MouseForward) is not null ||
            MouseButtonMapping.Resolve(MouseButtonMapping.ForwardButton, settings.MouseBack, settings.MouseForward) is not null;

        if (needsMouseHook)
        {
            _mouseInterception ??= _services.GetRequiredService<IHookService>().SubscribeMouseInterception(OnMouseButton);
        }
        else
        {
            _mouseInterception?.Dispose();
            _mouseInterception = null;
            _swallowedButtons.Clear();
        }
    }

    private bool OnMouseButton(MouseHookEvent args)
    {
        const int wmXButtonDown = 0x020B;
        const int wmXButtonUp = 0x020C;
        if (args.IsInjected)
        {
            return false;
        }

        if (args.Message == MouseWheelRouter.VerticalWheelMessage)
        {
            return OnWheel(args);
        }

        if (args.Message is not (wmXButtonDown or wmXButtonUp))
        {
            return false;
        }

        var button = (int)((uint)args.MouseData >> 16);
        if (args.Message == wmXButtonDown)
        {
            var gesture = _settings is { } settings
                ? MouseButtonMapping.Resolve(button, settings.MouseBack, settings.MouseForward)
                : null;
            if (gesture is null)
            {
                return false;
            }

            InputInjectionInterop.SendKeyChord(MouseButtonMapping.ToVirtualKeys(gesture));
            _swallowedButtons.Add(button);
            return true;
        }

        return _swallowedButtons.Remove(button);
    }

    private bool OnWheel(MouseHookEvent args)
    {
        if (_settings is not { } settings)
        {
            return false;
        }

        var delta = (short)((uint)args.MouseData >> 16);
        var shiftHeld =
            PointerInterop.IsKeyDown(0x10) ||
            PointerInterop.IsKeyDown(0xA0) ||
            PointerInterop.IsKeyDown(0xA1);

        var transform = MouseWheelRouter.Decide(
            args.Message,
            delta,
            shiftHeld,
            settings.InvertScroll,
            settings.HorizontalWithShift);

        var horizontal = transform == WheelTransform.Horizontal;
        var targetDelta = transform == WheelTransform.InvertVertical ? -delta : delta;

        if (settings.SmoothScroll)
        {
            EnqueueSmoothScroll(targetDelta, horizontal);
            return true;
        }

        return transform switch
        {
            WheelTransform.Horizontal => InputInjectionInterop.SendMouseWheel(delta, horizontal: true),
            WheelTransform.InvertVertical => InputInjectionInterop.SendMouseWheel(-delta, horizontal: false),
            _ => false,
        };
    }

    private void EnqueueSmoothScroll(int delta, bool horizontal)
    {
        lock (_smoothGate)
        {
            foreach (var step in new SmoothScrollInterpolator().SplitDelta(delta))
            {
                _smoothSteps.Enqueue((step, horizontal));
            }

            _smoothTimer ??= new Timer(PumpSmoothScroll, null, dueTime: 0, period: 15);
        }
    }

    private void PumpSmoothScroll(object? state)
    {
        lock (_smoothGate)
        {
            if (_smoothSteps.Count == 0)
            {
                _smoothTimer?.Dispose();
                _smoothTimer = null;
                return;
            }

            var (delta, horizontal) = _smoothSteps.Dequeue();
            _ = InputInjectionInterop.SendMouseWheel(delta, horizontal);
        }
    }

    private async Task ApplyAndSaveAsync(InputSettings settings)
    {
        Apply(settings);
        if (_services is not null)
        {
            await _services.GetRequiredService<ISettingsStore>()
                .SaveAsync(_settingsSection, settings)
                .ConfigureAwait(false);
        }
    }
}
