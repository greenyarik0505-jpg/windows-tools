using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Power;
using Windows.Win32.UI.WindowsAndMessaging;

namespace WindowsTools.Interop;

/// <summary>
/// A system sleep transition.
/// </summary>
public enum PowerTransition
{
    /// <summary>The system is about to sleep or hibernate.</summary>
    Suspending,

    /// <summary>The system woke up.</summary>
    Resumed,
}

/// <summary>
/// Delivers system sleep and wake notifications without a window.
/// </summary>
public interface ISuspendResumeNotifier
{
    /// <summary>
    /// Subscribes to sleep and wake notifications until the returned object is disposed.
    /// </summary>
    /// <param name="handler">
    /// Called on a system thread. Windows gives about two seconds to handle <see cref="PowerTransition.Suspending"/>
    /// before it sleeps anyway, so the handler must finish quickly.
    /// </param>
    /// <returns>A registration that stops the notifications when disposed.</returns>
    IDisposable Subscribe(Action<PowerTransition> handler);
}

/// <summary>
/// CsWin32-backed implementation of <see cref="ISuspendResumeNotifier"/> using <c>PowerRegisterSuspendResumeNotification</c>.
/// </summary>
public sealed class SuspendResumeNotifier : ISuspendResumeNotifier
{
    /// <inheritdoc />
    public IDisposable Subscribe(Action<PowerTransition> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return new Registration(handler);
    }

    /// <summary>
    /// Maps a <c>PBT_*</c> power broadcast code to a transition, or <c>null</c> for codes that are not sleep or wake.
    /// </summary>
    internal static PowerTransition? Map(uint type) => type switch
    {
        PInvoke.PBT_APMSUSPEND => PowerTransition.Suspending,
        PInvoke.PBT_APMRESUMEAUTOMATIC or PInvoke.PBT_APMRESUMESUSPEND => PowerTransition.Resumed,
        _ => null,
    };

    private sealed unsafe class Registration : IDisposable
    {
        private readonly Lock _gate = new();
        private readonly Action<PowerTransition> _handler;

        // Kept in fields: the system calls the function pointer until unregistration, so neither may be collected.
        private readonly PDEVICE_NOTIFY_CALLBACK_ROUTINE _callback;
        private nint _parameters;
        private void* _registration;

        public Registration(Action<PowerTransition> handler)
        {
            _handler = handler;
            _callback = OnNotification;
            _parameters = Marshal.AllocHGlobal(Marshal.SizeOf<DEVICE_NOTIFY_SUBSCRIBE_PARAMETERS>());
            Marshal.StructureToPtr(new DEVICE_NOTIFY_SUBSCRIBE_PARAMETERS { Callback = _callback }, _parameters, fDeleteOld: false);

            void* registration;
            var error = PInvoke.PowerRegisterSuspendResumeNotification(
                REGISTER_NOTIFICATION_FLAGS.DEVICE_NOTIFY_CALLBACK,
                (HANDLE)_parameters,
                &registration);
            if (error != WIN32_ERROR.ERROR_SUCCESS)
            {
                Marshal.FreeHGlobal(_parameters);
                _parameters = 0;
                throw new System.ComponentModel.Win32Exception((int)error);
            }

            _registration = registration;
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_registration is not null)
                {
                    _ = PInvoke.PowerUnregisterSuspendResumeNotification((HPOWERNOTIFY)(nint)_registration);
                    _registration = null;
                }

                if (_parameters != 0)
                {
                    Marshal.DestroyStructure<DEVICE_NOTIFY_SUBSCRIBE_PARAMETERS>(_parameters);
                    Marshal.FreeHGlobal(_parameters);
                    _parameters = 0;
                }
            }
        }

        private uint OnNotification(void* context, uint type, void* setting)
        {
            if (Map(type) is { } transition)
            {
                try
                {
                    _handler(transition);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // An exception must never cross back into the system callback.
                }
            }

            return (uint)WIN32_ERROR.ERROR_SUCCESS;
        }
    }
}
