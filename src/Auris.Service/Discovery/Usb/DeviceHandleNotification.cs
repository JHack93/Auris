using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Devices.DeviceAndDriverInstallation;
using Windows.Win32.Foundation;

namespace Auris.Service.Discovery.Usb;

/// <summary>
/// A <c>CM_NOTIFY_FILTER_TYPE_DEVICEHANDLE</c> registration on one open device handle (docs/service/03-macro-architecture.md §3.2).
///
/// Separate from <see cref="CmDeviceInterfaceMonitor"/>, which watches the interface *class* and reports arrivals and
/// removals for every Pod. This one watches a single handle we hold, and exists for the question only the handle's
/// owner can answer: when something asks to remove or disable the device, Windows asks each process holding a handle
/// whether it will let go. Without an answer it cannot revoke the handle, so it falls back to telling the user to
/// reboot — which is what "Disable device" in Device Manager did to Auris before this existed. An ordinary unplug
/// never asks: the device is already gone, and the interface removal reports it.
///
/// Two rules the Win32 contract imposes, both load-bearing here:
/// <list type="bullet">
/// <item>The callback must answer promptly. It is a PnP callback; the removal is blocked until it returns, so the
/// work done inside it is the minimum that makes the answer true — cancel I/O, close the handle — and everything
/// else is queued for another thread.</item>
/// <item>It must never unregister itself. <c>CM_Unregister_Notification</c> waits for running callbacks, so calling
/// it from inside one deadlocks. Disposal is therefore the transport's job, on the transport's own thread.</item>
/// </list>
/// </summary>
[SupportedOSPlatform("windows8.0")]
internal sealed unsafe class DeviceHandleNotification : IDisposable
{
    private readonly PCM_NOTIFY_CALLBACK _callback; // rooted: native code holds a pointer to it
    private readonly Action<UsbDeviceLifecycle> _onEvent;
    private readonly Lock _gate = new();
    private CM_Unregister_NotificationSafeHandle? _registration;
    private GCHandle _self;

    private DeviceHandleNotification(Action<UsbDeviceLifecycle> onEvent)
    {
        _onEvent = onEvent;
        _callback = OnNotification;
    }

    /// <summary>
    /// Registers, or returns null when the registration is refused. Best-effort on purpose: failing here costs only
    /// the reboot prompt this class exists to avoid, and that is not worth refusing an otherwise working Pod over.
    /// </summary>
    public static DeviceHandleNotification? TryRegister(SafeFileHandle file, Action<UsbDeviceLifecycle> onEvent, out CONFIGRET result)
    {
        var notification = new DeviceHandleNotification(onEvent);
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

            result = PInvoke.CM_Register_Notification(
                in filter, (void*)GCHandle.ToIntPtr(notification._self), notification._callback, out var registration);
            if (result != CONFIGRET.CR_SUCCESS)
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

    /// <summary>Unregisters. Must be called from a thread that is not inside the callback — see the type remarks.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _registration?.Dispose(); // waits for callbacks already running
            _registration = null;
            if (_self.IsAllocated)
            {
                _self.Free();
            }
        }
    }

    private static uint OnNotification(HCMNOTIFICATION notification, void* context, CM_NOTIFY_ACTION action, CM_NOTIFY_EVENT_DATA* data, uint size)
    {
        if (GCHandle.FromIntPtr((nint)context).Target is not DeviceHandleNotification self)
        {
            return 0;
        }

        var lifecycle = action switch
        {
            CM_NOTIFY_ACTION.CM_NOTIFY_ACTION_DEVICEQUERYREMOVE => UsbDeviceLifecycle.QueryRemove,
            CM_NOTIFY_ACTION.CM_NOTIFY_ACTION_DEVICEQUERYREMOVEFAILED => UsbDeviceLifecycle.QueryRemoveFailed,
            CM_NOTIFY_ACTION.CM_NOTIFY_ACTION_DEVICEREMOVEPENDING => UsbDeviceLifecycle.RemovePending,
            _ => (UsbDeviceLifecycle?)null, // DEVICEREMOVECOMPLETE and custom events say nothing we act on
        };

        if (lifecycle is { } kind)
        {
            self._onEvent(kind);
        }

        // ERROR_SUCCESS. For a query-remove this is consent, and it is only honest because the handler above has
        // already closed the handle; returning anything else here would veto the removal and earn the reboot prompt.
        return 0;
    }
}
