using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WindowsTools.Core.Hotkeys;
using WindowsTools.Core.Localization;
using WindowsTools.Core.Modules;

namespace WindowsTools.Modules.Clipboard;

/// <summary>
/// Privacy markers that the source application placed on the clipboard together with the content.
/// See "Cloud Clipboard and Clipboard History Formats" in the Win32 clipboard documentation.
/// </summary>
/// <param name="ExcludeFromMonitorProcessing">
/// <see langword="true"/> when the <c>ExcludeClipboardContentFromMonitorProcessing</c> format is present.
/// </param>
/// <param name="CanIncludeInClipboardHistory">
/// The DWORD value of the <c>CanIncludeInClipboardHistory</c> format, or <see langword="null"/> when absent.
/// </param>
/// <param name="CanUploadToCloudClipboard">
/// The DWORD value of the <c>CanUploadToCloudClipboard</c> format, or <see langword="null"/> when absent.
/// </param>
public sealed record ClipboardPrivacyFormats(
    bool ExcludeFromMonitorProcessing = false,
    uint? CanIncludeInClipboardHistory = null,
    uint? CanUploadToCloudClipboard = null)
{
    /// <summary>
    /// Gets content without any privacy markers.
    /// </summary>
    public static ClipboardPrivacyFormats None { get; } = new();

    /// <summary>
    /// Gets a value indicating whether the content must not be stored in our history.
    /// Password managers set these formats for secrets, so any of them opts the item out.
    /// </summary>
    public bool ShouldSkipHistory =>
        ExcludeFromMonitorProcessing ||
        CanIncludeInClipboardHistory == 0 ||
        CanUploadToCloudClipboard == 0;
}

/// <summary>
/// Event data raised when the system clipboard changes.
/// </summary>
/// <param name="Text">The copied text, if available.</param>
/// <param name="Privacy">Privacy formats found on the clipboard next to the content.</param>
public sealed record ClipboardChangedEvent(string? Text, ClipboardPrivacyFormats Privacy);

/// <summary>
/// Platform backend for listening to clipboard updates and pasting text.
/// </summary>
public interface IClipboardBackend : IDisposable
{
    /// <summary>
    /// Raised after the clipboard content changed. Implementations must fill
    /// <see cref="ClipboardChangedEvent.Privacy"/> from the clipboard formats.
    /// </summary>
    event Action<ClipboardChangedEvent>? ClipboardChanged;

    /// <summary>Starts listening for clipboard updates.</summary>
    void StartListening();

    /// <summary>Stops listening for clipboard updates.</summary>
    void StopListening();

    /// <summary>Puts <paramref name="text"/> on the clipboard and pastes it into the foreground window.</summary>
    void PasteText(string text);
}

/// <summary>
/// Local clipboard text history module with search, pause, clear, and excluded-content protection.
/// </summary>
/// <param name="hotkeyService">Global hotkey service.</param>
/// <param name="backend">Clipboard listener and paste backend.</param>
/// <param name="store">History store.</param>
/// <param name="logger">Logger instance.</param>
/// <param name="plainTextPaste">
/// Optional plain-text paste service; its transient clipboard changes are not recorded.
/// </param>
/// <param name="localization">Optional localization service for UI strings.</param>
public sealed partial class ClipboardModule(
    IHotkeyService hotkeyService,
    IClipboardBackend backend,
    ClipboardHistoryStore store,
    ILogger<ClipboardModule> logger,
    PlainTextPasteService? plainTextPaste = null,
    ILocalizationService? localization = null) : IModule
{
    /// <summary>
    /// Stable module identifier, also used as the localization scope.
    /// </summary>
    public const string ModuleId = "clipboard";

    private bool _stringsRegistered;

    /// <summary>
    /// Occurs when the user triggers the clipboard history hotkey.
    /// </summary>
    public event Action? HistoryRequested;

    /// <inheritdoc />
    public string Id => ModuleId;

    /// <inheritdoc />
    public ModuleMetadata Metadata => new(
        GetString("Module_Name", "Clipboard History"),
        GetString("Module_Description", "Local searchable text clipboard history with paste and privacy exclusions."));

    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services)
    {
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken ct)
    {
        backend.ClipboardChanged += OnClipboardChanged;
        backend.StartListening();

        var result = hotkeyService.Register(
            Id,
            "open-history",
            new HotkeyGesture(HotkeyModifiers.Control | HotkeyModifiers.Shift, 0x56),
            () => HistoryRequested?.Invoke());

        if (!result.Success)
        {
            LogHotkeyNotRegistered(logger, result.ErrorMessage);
        }

        LogStarted(logger);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken ct)
    {
        backend.ClipboardChanged -= OnClipboardChanged;
        backend.StopListening();
        hotkeyService.UnregisterModule(Id);
        LogStopped(logger);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Pastes the selected text entry.
    /// </summary>
    public void PasteEntry(ClipboardEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        backend.PasteText(entry.Text);
    }

    private void OnClipboardChanged(ClipboardChangedEvent args)
    {
        if (args.Privacy.ShouldSkipHistory ||
            plainTextPaste?.IsSuppressingHistory == true ||
            string.IsNullOrEmpty(args.Text))
        {
            return;
        }

        store.Add(args.Text);
    }

    private string GetString(string key, string fallback)
    {
        if (localization is null)
        {
            return fallback;
        }

        if (!_stringsRegistered)
        {
            localization.RegisterProvider(
                new ReswStringResourceProvider(ModuleId, typeof(ClipboardModule).Assembly, "WindowsTools.Modules.Clipboard"));
            _stringsRegistered = true;
        }

        var value = localization.GetString(ModuleId, key);
        return string.Equals(value, key, StringComparison.Ordinal) ? fallback : value;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Clipboard module started.")]
    private static partial void LogStarted(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Clipboard module stopped.")]
    private static partial void LogStopped(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not register clipboard hotkey: {Error}")]
    private static partial void LogHotkeyNotRegistered(ILogger logger, string? error);
}
