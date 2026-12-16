namespace WindowsTools.Core.Hooks;

/// <summary>
/// Provides shared, reference-counted global keyboard, mouse, and WinEvent hooks.
/// Hooks are installed only while at least one subscriber is active, and callbacks
/// are dispatched asynchronously off the hook thread.
/// </summary>
public interface IHookService
{
    /// <summary>
    /// Gets the current number of active keyboard hook subscribers.
    /// </summary>
    int KeyboardSubscriberCount { get; }

    /// <summary>
    /// Gets the current number of active mouse hook subscribers.
    /// </summary>
    int MouseSubscriberCount { get; }

    /// <summary>
    /// Gets the current number of active WinEvent hook subscribers.
    /// </summary>
    int WinEventSubscriberCount { get; }

    /// <summary>
    /// Subscribes to global low-level keyboard events.
    /// </summary>
    /// <param name="handler">The handler invoked asynchronously for each keyboard event.</param>
    /// <returns>A disposable subscription token.</returns>
    /// <exception cref="System.Exception">
    /// Rethrows the backend error when the hook could not be installed; the handler is then not subscribed.
    /// </exception>
    IDisposable SubscribeKeyboard(Action<KeyboardHookEvent> handler);

    /// <summary>
    /// Subscribes to global low-level mouse events.
    /// </summary>
    /// <param name="handler">The handler invoked asynchronously for each mouse event.</param>
    /// <returns>A disposable subscription token.</returns>
    /// <exception cref="System.Exception">
    /// Rethrows the backend error when the hook could not be installed; the handler is then not subscribed.
    /// </exception>
    IDisposable SubscribeMouse(Action<MouseHookEvent> handler);

    /// <summary>
    /// Subscribes to global WinEvent notifications.
    /// </summary>
    /// <param name="handler">The handler invoked asynchronously for each WinEvent.</param>
    /// <returns>A disposable subscription token.</returns>
    /// <exception cref="System.Exception">
    /// Rethrows the backend error when the hook could not be installed; the handler is then not subscribed.
    /// </exception>
    IDisposable SubscribeWinEvent(Action<WinEventHookEvent> handler);

    /// <summary>
    /// Subscribes to keyboard events synchronously, before they reach the focused application.
    /// </summary>
    /// <param name="interceptor">
    /// Runs on the hook thread and must return within milliseconds. Return <see langword="true"/>
    /// to swallow the event; it is then not passed to the application.
    /// </param>
    /// <returns>A disposable subscription token.</returns>
    /// <exception cref="System.Exception">
    /// Rethrows the backend error when the hook could not be installed; the handler is then not subscribed.
    /// </exception>
    IDisposable SubscribeKeyboardInterception(Func<KeyboardHookEvent, bool> interceptor);

    /// <summary>
    /// Subscribes to mouse events synchronously, before they reach the focused application.
    /// </summary>
    /// <param name="interceptor">
    /// Runs on the hook thread and must return within milliseconds. Return <see langword="true"/>
    /// to swallow the event; it is then not passed to the application.
    /// </param>
    /// <returns>A disposable subscription token.</returns>
    /// <exception cref="System.Exception">
    /// Rethrows the backend error when the hook could not be installed; the handler is then not subscribed.
    /// </exception>
    IDisposable SubscribeMouseInterception(Func<MouseHookEvent, bool> interceptor);
}
