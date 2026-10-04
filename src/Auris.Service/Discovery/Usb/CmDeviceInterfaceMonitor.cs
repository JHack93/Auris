using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Windows.Win32;
using Windows.Win32.Devices.DeviceAndDriverInstallation;

namespace Auris.Service.Discovery.Usb;

/// <summary>
/// Configuration Manager device-interface notifications (docs/service/03-macro-architecture.md §3.2): event-driven, and unlike
/// <c>WM_DEVICECHANGE</c> needs no window or message loop, so it works inside a Windows Service.
/// </summary>
[SupportedOSPlatform("windows8.0")] // CM_Register_Notification; the .NET 10 runtime itself already requires Windows 10
internal sealed unsafe class CmDeviceInterfaceMonitor : IUsbDeviceInterfaceMonitor
{
    private readonly Lock _gate = new();
    private readonly PCM_NOTIFY_CALLBACK _callback; // rooted: native code holds a pointer to it
    private CM_Unregister_NotificationSafeHandle? _registration;
    private GCHandle _self;
    private Action<string>? _arrived;
    private Action<string>? _removed;

    public CmDeviceInterfaceMonitor() => _callback = OnNotification;

    public void Start(Guid interfaceClass, Action<string> arrived, Action<string> removed)
    {
        lock (_gate)
        {
            if (_registration is not null)
            {
                throw new InvalidOperationException("The device interface monitor is already started.");
            }

            _arrived = arrived;
            _removed = removed;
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
                throw new InvalidOperationException($"CM_Register_Notification failed: {result}.");
            }

            _registration = registration;
        }
    }

    public IReadOnlyList<string> EnumeratePresent(Guid interfaceClass)
    {
        while (true)
        {
            var result = PInvoke.CM_Get_Device_Interface_List_Size(
                out var length, in interfaceClass, default, CM_GET_DEVICE_INTERFACE_LIST_FLAGS.CM_GET_DEVICE_INTERFACE_LIST_PRESENT);
            if (result != CONFIGRET.CR_SUCCESS)
            {
                throw new InvalidOperationException($"CM_Get_Device_Interface_List_Size failed: {result}.");
            }

            var buffer = new char[Math.Max(length, 1)];
            fixed (char* chars = buffer)
            {
                result = PInvoke.CM_Get_Device_Interface_List(
                    in interfaceClass, default, chars, (uint)buffer.Length, CM_GET_DEVICE_INTERFACE_LIST_FLAGS.CM_GET_DEVICE_INTERFACE_LIST_PRESENT);
            }

            if (result == CONFIGRET.CR_BUFFER_SMALL)
            {
                continue; // an interface arrived between the two calls
            }

            if (result != CONFIGRET.CR_SUCCESS)
            {
                throw new InvalidOperationException($"CM_Get_Device_Interface_List failed: {result}.");
            }

            return ParseMultiString(buffer);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            // CM_Unregister_Notification waits for callbacks already running; it must never be called from inside one.
            _registration?.Dispose();
            _registration = null;
            if (_self.IsAllocated)
            {
                _self.Free();
            }
        }
    }

    internal static IReadOnlyList<string> ParseMultiString(ReadOnlySpan<char> buffer)
    {
        var paths = new List<string>();
        while (!buffer.IsEmpty && buffer[0] != '\0')
        {
            var end = buffer.IndexOf('\0');
            if (end < 0)
            {
                end = buffer.Length;
            }

            paths.Add(new string(buffer[..end]));
            buffer = buffer[Math.Min(end + 1, buffer.Length)..];
        }

        return paths;
    }

    private static uint OnNotification(HCMNOTIFICATION notification, void* context, CM_NOTIFY_ACTION action, CM_NOTIFY_EVENT_DATA* data, uint size)
    {
        if (GCHandle.FromIntPtr((nint)context).Target is not CmDeviceInterfaceMonitor self
            || data->FilterType != CM_NOTIFY_FILTER_TYPE.CM_NOTIFY_FILTER_TYPE_DEVICEINTERFACE)
        {
            return 0;
        }

        // SymbolicLink is a null-terminated variable-length array at the end of the event data.
        var path = new string((char*)Unsafe.AsPointer(ref data->u.DeviceInterface.SymbolicLink.e0));
        switch (action)
        {
            case CM_NOTIFY_ACTION.CM_NOTIFY_ACTION_DEVICEINTERFACEARRIVAL:
                self._arrived?.Invoke(path);
                break;
            case CM_NOTIFY_ACTION.CM_NOTIFY_ACTION_DEVICEINTERFACEREMOVAL:
                self._removed?.Invoke(path);
                break;
        }

        return 0; // ERROR_SUCCESS
    }
}
