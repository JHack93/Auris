using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Devices.DeviceAndDriverInstallation;

namespace Auris.PodTestBench.Devices;

/// <summary>
/// Arrivals and removals of one device interface class, through <c>CM_Register_Notification</c>: event-driven, no window
/// and no polling (root CLAUDE.md §4.1). The callback runs on a system thread and must stay short.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows8.0")] // created only behind DeviceWatcher's OS check
internal sealed unsafe class InterfaceMonitor : IDisposable
{
    private readonly PCM_NOTIFY_CALLBACK _callback; // rooted: native code holds a pointer to it
    private readonly Action<string, bool> _onChange;
    private CM_Unregister_NotificationSafeHandle? _registration;
    private GCHandle _self;

    /// <param name="onChange">The interface path, and whether it arrived (true) or was removed.</param>
    public InterfaceMonitor(Guid interfaceClass, Action<string, bool> onChange)
    {
        _onChange = onChange;
        _callback = OnNotification;
        _self = GCHandle.Alloc(this);

        var filter = new CM_NOTIFY_FILTER
        {
            cbSize = (uint)sizeof(CM_NOTIFY_FILTER),
            FilterType = CM_NOTIFY_FILTER_TYPE.CM_NOTIFY_FILTER_TYPE_DEVICEINTERFACE,
        };
        filter.u.DeviceInterface.ClassGuid = interfaceClass;

        var result = PInvoke.CM_Register_Notification(in filter, (void*)GCHandle.ToIntPtr(_self), _callback, out var registration);
        if (result != CONFIGRET.CR_SUCCESS)
        {
            registration.Dispose();
            _self.Free();
            throw new BenchException($"device notifications for {interfaceClass} could not be registered: {result}");
        }

        _registration = registration;
    }

    public void Dispose()
    {
        // Waits for callbacks already running; never called from inside one.
        _registration?.Dispose();
        _registration = null;
        if (_self.IsAllocated)
        {
            _self.Free();
        }
    }

    private static uint OnNotification(HCMNOTIFICATION notification, void* context, CM_NOTIFY_ACTION action, CM_NOTIFY_EVENT_DATA* data, uint size)
    {
        if (GCHandle.FromIntPtr((nint)context).Target is not InterfaceMonitor self
            || data->FilterType != CM_NOTIFY_FILTER_TYPE.CM_NOTIFY_FILTER_TYPE_DEVICEINTERFACE)
        {
            return 0;
        }

        // SymbolicLink is a null-terminated variable-length array at the end of the event data.
        var path = new string((char*)Unsafe.AsPointer(ref data->u.DeviceInterface.SymbolicLink.e0));
        switch (action)
        {
            case CM_NOTIFY_ACTION.CM_NOTIFY_ACTION_DEVICEINTERFACEARRIVAL:
                self._onChange(path, true);
                break;
            case CM_NOTIFY_ACTION.CM_NOTIFY_ACTION_DEVICEINTERFACEREMOVAL:
                self._onChange(path, false);
                break;
        }

        return 0;
    }
}
