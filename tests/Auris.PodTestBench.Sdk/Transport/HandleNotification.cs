using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Devices.DeviceAndDriverInstallation;
using Windows.Win32.Foundation;

namespace Auris.PodTestBench.Transport;

/// <summary>
/// Windows asking the holder of an open Pod handle whether it will let the device go — a disable in Device Manager,
/// an eject. Unanswered, Windows cannot revoke the handle and asks the user to restart instead, and the disable never
/// reaches the Pod: found on the first hardware run, where the bench saw nothing and the user got the restart prompt.
/// Auris Service answers the same question the same way (docs/service/03-macro-architecture.md §3.2).
/// </summary>
/// <remarks>
/// The callback blocks the removal until it returns, so it does only what makes "yes" true — cancel I/O, close the
/// handle. It must never unregister itself (that waits for running callbacks and deadlocks): disposal happens on the
/// transport's own teardown.
/// </remarks>
[SupportedOSPlatform("windows8.0")]
internal sealed unsafe class HandleNotification : IDisposable
{
    private readonly PCM_NOTIFY_CALLBACK _callback; // rooted: native code holds a pointer to it
    private readonly Action<string> _onRelease;
    private readonly Lock _gate = new();
    private CM_Unregister_NotificationSafeHandle? _registration;
    private GCHandle _self;

    private HandleNotification(Action<string> onRelease)
    {
        _onRelease = onRelease;
        _callback = OnNotification;
    }

    /// <summary>Registers on <paramref name="file"/>; null when refused (the bench then only costs Windows a restart prompt on a disable).</summary>
    public static HandleNotification? TryRegister(SafeFileHandle file, Action<string> onRelease)
    {
        var notification = new HandleNotification(onRelease);
        notification._self = GCHandle.Alloc(notification);
        var addedRef = false;
        try
        {
            file.DangerousAddRef(ref addedRef);
            var filter = new CM_NOTIFY_FILTER
            {
                cbSize = (uint)sizeof(CM_NOTIFY_FILTER),
                FilterType = CM_NOTIFY_FILTER_TYPE.CM_NOTIFY_FILTER_TYPE_DEVICEHANDLE,
            };
            filter.u.DeviceHandle.hTarget = (HANDLE)file.DangerousGetHandle();

            if (PInvoke.CM_Register_Notification(in filter, (void*)GCHandle.ToIntPtr(notification._self), notification._callback, out var registration) != CONFIGRET.CR_SUCCESS)
            {
                registration.Dispose();
                notification._self.Free();
                return null;
            }

            notification._registration = registration;
            return notification;
        }
        finally
        {
            if (addedRef)
            {
                file.DangerousRelease();
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _registration?.Dispose(); // waits for a callback already running; never called from inside one
            _registration = null;
            if (_self.IsAllocated)
            {
                _self.Free();
            }
        }
    }

    private static uint OnNotification(HCMNOTIFICATION notification, void* context, CM_NOTIFY_ACTION action, CM_NOTIFY_EVENT_DATA* data, uint size)
    {
        if (GCHandle.FromIntPtr((nint)context).Target is HandleNotification self)
        {
            switch (action)
            {
                case CM_NOTIFY_ACTION.CM_NOTIFY_ACTION_DEVICEQUERYREMOVE:
                    self._onRelease("Windows asked to remove or disable the Pod; the bench let it go");
                    break;
                case CM_NOTIFY_ACTION.CM_NOTIFY_ACTION_DEVICEREMOVEPENDING:
                    self._onRelease("the Pod is being removed");
                    break;
            }
        }

        // Consent, and honest only because the handle is already closed above; anything else vetoes the removal.
        return 0;
    }
}
