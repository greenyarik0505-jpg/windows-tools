using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WindowsTools.Core.Hotkeys;
using WindowsTools.Core.Modules;

namespace WindowsTools.Modules.Clipboard;

/// <summary>
/// Event data raised when the system clipboard changes.
/// </summary>
/// <param name="Text">The copied text, if available.</param>
/// <param name="IsExcludedFromHistory">
/// <see langword="true"/> when the source app (e.g. a password manager) marked the content as excluded from history.
/// </param>
public sealed record ClipboardChangedEventArgs(string? Text, bool IsExcludedFromHistory);

/// <summary>
/// Platform backend for listening to clipboard updates and pasting text.
/// </summary>
public interface IClipboardBackend : IDisposable
{
    event Action<ClipboardChangedEventArgs>? ClipboardChanged;
    void StartListening();
    void StopListening();
    void PasteText(string text);
}

/// <summary>
/// Local clipboard text history module with search, pause, clear, and excluded-content protection.
/// </summary>
public sealed class ClipboardModule(
    IHotkeyService hotkeyService,
    IClipboardBackend backend,
    ClipboardHistoryStore store,
    ILogger<ClipboardModule> logger) : IModule
{
    /// <summary>
    /// Occurs when the user triggers the clipboard history hotkey.
    /// </summary>
    public event Action? HistoryRequested;

    /// <inheritdoc />
    public string Id => "clipboard";

    /// <inheritdoc />
    public ModuleMetadata Metadata { get; } = new(
        Id: "clipboard",
        DisplayName: "Clipboard History",
        Description: "Local searchable text clipboard history with paste and privacy exclusions.");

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
            logger.LogWarning("Could not register clipboard hotkey: {Error}", result.ErrorMessage);
        }

        logger.LogInformation("Clipboard module started.");
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken ct)
    {
        backend.ClipboardChanged -= OnClipboardChanged;
        backend.StopListening();
        hotkeyService.UnregisterModule(Id);
        logger.LogInformation("Clipboard module stopped.");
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

    private void OnClipboardChanged(ClipboardChangedEventArgs args)
    {
        if (args.IsExcludedFromHistory || string.IsNullOrEmpty(args.Text))
        {
            return;
        }

        store.Add(args.Text);
    }
}
