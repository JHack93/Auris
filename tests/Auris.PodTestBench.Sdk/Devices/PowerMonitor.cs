using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Power;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Auris.PodTestBench.Devices;

/// <summary>
/// The PC going to sleep and waking, through <c>PowerRegisterSuspendResumeNotification</c> with a callback: no window,
/// no polling. A sleep suspends the Pod's bus; a wake resumes the same session (docs/pod/02-usb-transport.md §2.7).
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows8.0")] // created only behind DeviceWatcher's OS check
internal sealed unsafe class PowerMonitor : IDisposable
{
    private const uint PbtSuspend = 0x4;          // PBT_APMSUSPEND
    private const uint PbtResumeSuspend = 0x7;    // PBT_APMRESUMESUSPEND
    private const uint PbtResumeAutomatic = 0x12; // PBT_APMRESUMEAUTOMATIC

    private readonly Action<bool> _onChange;
    private GCHandle _self;
    private SubscribeParameters* _parameters;
    private void* _registration;

    /// <param name="onChange">True when the PC is going to sleep, false when it woke.</param>
    public PowerMonitor(Action<bool> onChange)
    {
        _onChange = onChange;
        _self = GCHandle.Alloc(this);

        // DEVICE_NOTIFY_SUBSCRIBE_PARAMETERS, laid out by hand: the generated one holds a managed delegate, which
        // cannot live in native memory. The parameters must outlive the registration.
        _parameters = (SubscribeParameters*)NativeMemory.Alloc((nuint)sizeof(SubscribeParameters));
        _parameters->Callback = &OnNotification;
        _parameters->Context = (void*)GCHandle.ToIntPtr(_self);

        void* registration;
        var result = PInvoke.PowerRegisterSuspendResumeNotification(REGISTER_NOTIFICATION_FLAGS.DEVICE_NOTIFY_CALLBACK, new HANDLE(_parameters), &registration);
        if (result != WIN32_ERROR.ERROR_SUCCESS)
        {
            NativeMemory.Free(_parameters);
            _parameters = null;
            _self.Free();
            throw new BenchException($"sleep notifications could not be registered: {result}");
        }

        _registration = registration;
    }

    public void Dispose()
    {
        if (_registration is not null)
        {
            PInvoke.PowerUnregisterSuspendResumeNotification((HPOWERNOTIFY)(nint)_registration);
            _registration = null;
        }

        if (_parameters is not null)
        {
            NativeMemory.Free(_parameters);
            _parameters = null;
        }

        if (_self.IsAllocated)
        {
            _self.Free();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint OnNotification(void* context, uint type, void* setting)
    {
        if (GCHandle.FromIntPtr((nint)context).Target is PowerMonitor self)
        {
            switch (type)
            {
                case PbtSuspend:
                    self._onChange(true);
                    break;
                case PbtResumeSuspend or PbtResumeAutomatic:
                    self._onChange(false);
                    break;
            }
        }

        return 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SubscribeParameters
    {
        public delegate* unmanaged[Stdcall]<void*, uint, void*, uint> Callback;
        public void* Context;
    }
}
