using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Auris.Contracts.Pipe;
using Auris.Service.Audio;
using Auris.Service.Settings;
using Windows.Win32;
using Windows.Win32.Devices.DeviceAndDriverInstallation;
using Windows.Win32.Devices.Properties;
using Windows.Win32.Foundation;
using Windows.Win32.Media.Audio;
using Windows.Win32.Media.Audio.Endpoints;
using Windows.Win32.System.Com;
using Windows.Win32.System.Com.StructuredStorage;
using Windows.Win32.UI.Shell.PropertiesSystem;

namespace Auris.Service.Discovery.CoreAudio;

/// <summary>
/// MMDevice API and Configuration Manager access behind <see cref="ICoreAudioSystem"/> (docs/service/03-macro-architecture.md §3.3,
/// §3.5, docs/service/17-audio-endpoint-identity.md §17). COM objects are created in, and used from, the multithreaded apartment: every thread that touches them is
/// a thread-pool thread (MTA by default in .NET) and a Windows Service has no message pump an STA would need.
/// </summary>
[SupportedOSPlatform("windows6.0.6000")] // MMDevice API (Vista); the .NET 10 runtime itself already requires Windows 10
internal sealed unsafe class WindowsCoreAudioSystem : ICoreAudioSystem
{
    /// <summary>Instance-ID prefix of the software device Windows creates for every audio endpoint.</summary>
    private const string EndpointDevicePrefix = @"SWD\MMDEVAPI\";

    /// <summary>A composite USB audio device sits at most two levels up (endpoint → interface → device); spare headroom.</summary>
    public const int DefaultMaxAncestorDepth = 4;

    /// <summary>
    /// Fixed for this instance's life — a developer setting read from the startup snapshot, because the lineage is part of
    /// an endpoint's identity (docs/service/17-audio-endpoint-identity.md §17.3) and must describe every endpoint of one run the same way.
    /// </summary>
    private readonly int _maxAncestorDepth;

    public WindowsCoreAudioSystem(ISettingsManager? settings = null) =>
        _maxAncestorDepth = settings?.Startup.AudioLineageDepth ?? DefaultMaxAncestorDepth;

    private readonly Lock _gate = new();
    private IMMDeviceEnumerator? _enumerator;
    private NotificationClient? _client;
    private bool _disposed;

    public void Start(ICoreAudioNotificationHandler handler)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_client is not null)
            {
                throw new InvalidOperationException("Core Audio notifications are already registered.");
            }

            var client = new NotificationClient(handler);
            EnumeratorLocked().RegisterEndpointNotificationCallback(client);
            _client = client;
        }
    }

    public IReadOnlyList<string> EnumerateActiveEndpointIds()
    {
        Enumerator().EnumAudioEndpoints(EDataFlow.eAll, DEVICE_STATE.DEVICE_STATE_ACTIVE, out var collection);
        try
        {
            collection.GetCount(out var count);
            var ids = new List<string>((int)count);
            for (uint i = 0; i < count; i++)
            {
                collection.Item(i, out var device);
                try
                {
                    ids.Add(GetId(device));
                }
                finally
                {
                    Release(device);
                }
            }

            return ids;
        }
        finally
        {
            Release(collection);
        }
    }

    public AudioEndpointInfo? TryDescribeActive(string endpointId) => TryDescribeActive(endpointId, endpointNodeFallback: true);

    /// <param name="endpointNodeFallback">
    /// Whether a lineage fact the arrival-safe sources could not give is read from the endpoint's own device node instead.
    /// Off only in tests, to show what the arrival-safe sources give on their own.
    /// </param>
    internal AudioEndpointInfo? TryDescribeActive(string endpointId, bool endpointNodeFallback)
    {
        IMMDevice device;
        try
        {
            Enumerator().GetDevice(endpointId, out device);
        }
        catch (COMException)
        {
            return null; // E_NOTFOUND: removed since the notification was queued
        }

        try
        {
            device.GetState(out var state);
            if (state != DEVICE_STATE.DEVICE_STATE_ACTIVE)
            {
                return null;
            }

            ((IMMEndpoint)device).GetDataFlow(out var dataFlow);
            var flow = dataFlow == EDataFlow.eCapture ? AudioFlow.Capture : AudioFlow.Render;

            string? friendlyName, endpointName, adapterName, instanceId;
            uint? formFactor;
            Guid? containerId;
            device.OpenPropertyStore(STGM.STGM_READ, out var store);
            try
            {
                // Windows composes FriendlyName as "<DeviceDesc> (<interface friendly name>)"; the halves are read as
                // they are stored rather than parsed back out of that display format.
                friendlyName = ReadString(store, PInvoke.PKEY_Device_FriendlyName);
                endpointName = ReadString(store, PInvoke.PKEY_Device_DeviceDesc);
                adapterName = ReadString(store, PInvoke.PKEY_DeviceInterface_FriendlyName);
                instanceId = ReadString(store, PInvoke.PKEY_Device_InstanceId);
                formFactor = ReadUInt32(store, PInvoke.PKEY_AudioEndpoint_FormFactor);

                // The endpoint's own Container ID, which can differ from its hardware node's: an HDMI endpoint belongs to
                // the monitor, its HD Audio function to the PC. Kept with the endpoint, so readable on arrival (docs/service/17-audio-endpoint-identity.md §17.3).
                containerId = ReadGuid(store, PInvoke.PKEY_Device_ContainerId);
            }
            finally
            {
                Release(store);
            }

            // docs/service/17-audio-endpoint-identity.md §17.3, finding A of the 2026-10-01 live run: Core Audio announces an arriving endpoint before its own
            // device node (SWD\MMDEVAPI\…) exists, so the hardware is found from the topology filter it is wired to,
            // which belongs to the hardware function and is already there. The endpoint node is the fallback.
            var (slot, filterInterface) = ReadTopology(device);
            var hardwareInstanceId = filterInterface is null ? null : ReadFilterHardware(filterInterface);
            if (endpointNodeFallback && (hardwareInstanceId is null || containerId is null))
            {
                var fromNode = ReadLineage(instanceId ?? EndpointDevicePrefix + endpointId);
                hardwareInstanceId ??= fromNode.HardwareInstanceId;
                containerId ??= fromNode.ContainerId;
            }

            return new AudioEndpointInfo(
                endpointId, friendlyName ?? endpointId, flow, hardwareInstanceId, containerId, endpointName, adapterName, slot, formFactor);
        }
        catch (COMException)
        {
            return null; // the endpoint went away while being described
        }
        finally
        {
            Release(device);
        }
    }

    /// <summary>
    /// Where an endpoint sits inside its device, through the documented Device Topology API: the kernel-streaming filter
    /// interface its endpoint connector is wired to (the reference string at its end, e.g. <c>\waveout2</c>, names the
    /// filter within the device) and the local ID of the filter pin it connects to. Also returns that filter interface
    /// path, which leads to the hardware (<see cref="ReadFilterHardware"/>). Both null when unreadable.
    /// </summary>
    internal static (AudioEndpointSlot? Slot, string? FilterInterface) ReadTopology(IMMDevice device)
    {
        try
        {
            device.Activate(typeof(IDeviceTopology).GUID, CLSCTX.CLSCTX_ALL, null, out var activated);
            var topology = (IDeviceTopology)activated;
            try
            {
                topology.GetConnector(0, out var endpointConnector);
                try
                {
                    endpointConnector.GetDeviceIdConnectedTo(out var filterId);
                    string filter;
                    try
                    {
                        filter = filterId.ToString();
                    }
                    finally
                    {
                        PInvoke.CoTaskMemFree(filterId.Value);
                    }

                    endpointConnector.GetConnectedTo(out var pin);
                    try
                    {
                        ((IPart)pin).GetLocalId(out var localId);
                        return (AudioEndpointSlot.FromFilterInterface(filter, localId), filter);
                    }
                    finally
                    {
                        Release(pin);
                    }
                }
                finally
                {
                    Release(endpointConnector);
                }
            }
            finally
            {
                Release(topology);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            return (null, null); // e.g. an endpoint whose connector is not wired to a filter
        }
    }

    public IAudioEndpointControl Open(string endpointId)
    {
        try
        {
            Enumerator().GetDevice(endpointId, out var device);
            try
            {
                device.GetState(out var state);
                if (state != DEVICE_STATE.DEVICE_STATE_ACTIVE)
                {
                    throw new AudioEndpointUnavailableException(endpointId);
                }

                device.Activate(typeof(IAudioEndpointVolume).GUID, CLSCTX.CLSCTX_ALL, null, out var activated);
                return new CoreAudioEndpointControl(endpointId, (IAudioEndpointVolume)activated);
            }
            finally
            {
                Release(device);
            }
        }
        // ArgumentException too: the runtime maps E_INVALIDARG to it rather than to COMException, and GetDevice
        // answers E_INVALIDARG for an id that is not an MMDevice id at all — which is every id belonging to another
        // backend. With simulation running beside real Core Audio, CompositeAudioEndpointProvider asks this backend
        // first, so a simulated endpoint's open threw here, escaped the provider chain, and left its pair suspended
        // for good with both sides present.
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException)
        {
            throw new AudioEndpointUnavailableException(endpointId, ex);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_client is not null && _enumerator is not null)
            {
                try
                {
                    _enumerator.UnregisterEndpointNotificationCallback(_client); // never from inside a callback
                }
                catch (COMException)
                {
                }

                _client.Detach();
                _client = null;
            }

            if (_enumerator is not null)
            {
                Release(_enumerator);
                _enumerator = null;
            }
        }
    }

    /// <summary>
    /// Reads the endpoint's Container ID and walks its PnP ancestry to the hardware node (docs/service/17-audio-endpoint-identity.md §17.3), starting from the
    /// endpoint's own software device (<c>SWD\MMDEVAPI\…</c>). Only the fallback: that node does not exist yet when an
    /// endpoint arrives (<see cref="ReadFilterHardware"/>).
    /// </summary>
    internal (string? HardwareInstanceId, Guid? ContainerId) ReadLineage(string endpointInstanceId)
    {
        uint devInst;
        fixed (char* id = endpointInstanceId)
        {
            if (PInvoke.CM_Locate_DevNode(out devInst, new PWSTR(id), CM_LOCATE_DEVNODE_FLAGS.CM_LOCATE_DEVNODE_NORMAL) != CONFIGRET.CR_SUCCESS)
            {
                return (null, null);
            }
        }

        var containerId = ReadGuidProperty(devInst, PInvoke.DEVPKEY_Device_ContainerId);
        return (AudioHardwareLineage.SelectHardwareInstance(Ancestors(devInst, [])), containerId);
    }

    /// <summary>
    /// The hardware node behind a kernel-streaming filter interface: the filter's own device — the endpoint node's parent
    /// — then up as <see cref="ReadLineage"/> walks, so both give the same answer for the same endpoint. Null when the
    /// interface or its device cannot be resolved.
    /// </summary>
    internal string? ReadFilterHardware(string filterInterface)
    {
        // The topology API names the filter as "{2}.\\?\…": a device-ID prefix ahead of the interface path itself.
        var pathStart = filterInterface.IndexOf(@"\\?\", StringComparison.Ordinal);
        if (pathStart < 0 || ReadInterfaceDeviceInstance(filterInterface[pathStart..]) is not { } filterDevice)
        {
            return null;
        }

        uint devInst;
        fixed (char* id = filterDevice)
        {
            if (PInvoke.CM_Locate_DevNode(out devInst, new PWSTR(id), CM_LOCATE_DEVNODE_FLAGS.CM_LOCATE_DEVNODE_NORMAL) != CONFIGRET.CR_SUCCESS)
            {
                return null;
            }
        }

        // Read back from the node: the interface property keeps the interface path's casing, and an identity must be
        // spelled the way the node walk spells it (docs/service/17-audio-endpoint-identity.md §17).
        return ReadDeviceId(devInst) is { } canonical
            ? AudioHardwareLineage.SelectHardwareInstance(Ancestors(devInst, [canonical]))
            : null;
    }

    /// <summary>Appends <paramref name="devInst"/>'s ancestors, nearest first, up to the lineage depth in total.</summary>
    private List<string> Ancestors(uint devInst, List<string> ancestors)
    {
        var current = devInst;
        while (ancestors.Count < _maxAncestorDepth && PInvoke.CM_Get_Parent(out var parent, current, 0) == CONFIGRET.CR_SUCCESS)
        {
            if (ReadDeviceId(parent) is not { } parentId)
            {
                break;
            }

            ancestors.Add(parentId);
            current = parent;
        }

        return ancestors;
    }

    private static string? ReadInterfaceDeviceInstance(string deviceInterface)
    {
        Span<byte> buffer = stackalloc byte[512];
        var size = (uint)buffer.Length;
        var result = PInvoke.CM_Get_Device_Interface_Property(deviceInterface, in PInvoke.DEVPKEY_Device_InstanceId, out var type, buffer, ref size, 0);
        if (result != CONFIGRET.CR_SUCCESS || type != DEVPROPTYPE.DEVPROP_TYPE_STRING || size < 2)
        {
            return null;
        }

        var text = MemoryMarshal.Cast<byte, char>(buffer[..(int)size]);
        var end = text.IndexOf('\0');
        return end == 0 ? null : new string(end < 0 ? text : text[..end]);
    }

    private static string? ReadDeviceId(uint devInst)
    {
        if (PInvoke.CM_Get_Device_ID_Size(out var length, devInst, 0) != CONFIGRET.CR_SUCCESS)
        {
            return null;
        }

        Span<char> buffer = stackalloc char[(int)length + 1];
        if (PInvoke.CM_Get_Device_IDW(devInst, buffer, 0) != CONFIGRET.CR_SUCCESS)
        {
            return null;
        }

        var end = buffer.IndexOf('\0');
        return new string(end < 0 ? buffer : buffer[..end]);
    }

    private static Guid? ReadGuidProperty(uint devInst, in DEVPROPKEY key)
    {
        Span<byte> buffer = stackalloc byte[16];
        var size = (uint)buffer.Length;
        var result = PInvoke.CM_Get_DevNode_Property(devInst, in key, out var type, buffer, ref size, 0);
        return result == CONFIGRET.CR_SUCCESS && type == DEVPROPTYPE.DEVPROP_TYPE_GUID && size == 16 ? new Guid(buffer) : null;
    }

    private static string? ReadString(IPropertyStore store, in PROPERTYKEY key)
    {
        store.GetValue(in key, out var value);
        try
        {
            if (PInvoke.PropVariantToStringAlloc(in value, out var text).Failed)
            {
                return null;
            }

            try
            {
                return text.ToString() is { Length: > 0 } s ? s : null;
            }
            finally
            {
                PInvoke.CoTaskMemFree(text.Value);
            }
        }
        finally
        {
            PInvoke.PropVariantClear(ref value);
        }
    }

    private static Guid? ReadGuid(IPropertyStore store, in PROPERTYKEY key)
    {
        store.GetValue(in key, out var value);
        try
        {
            return PInvoke.PropVariantToGUID(in value, out var guid).Succeeded ? guid : null;
        }
        finally
        {
            PInvoke.PropVariantClear(ref value);
        }
    }

    private static uint? ReadUInt32(IPropertyStore store, in PROPERTYKEY key)
    {
        store.GetValue(in key, out var value);
        try
        {
            return PInvoke.PropVariantToUInt32(in value, out var number).Succeeded ? number : null;
        }
        finally
        {
            PInvoke.PropVariantClear(ref value);
        }
    }

    private static string GetId(IMMDevice device)
    {
        device.GetId(out var id);
        try
        {
            return id.ToString();
        }
        finally
        {
            PInvoke.CoTaskMemFree(id.Value);
        }
    }

    private static void Release(object comObject)
    {
        if (Marshal.IsComObject(comObject))
        {
            Marshal.ReleaseComObject(comObject);
        }
    }

    private IMMDeviceEnumerator Enumerator()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return EnumeratorLocked();
        }
    }

    private IMMDeviceEnumerator EnumeratorLocked() => _enumerator ??= (IMMDeviceEnumerator)new MMDeviceEnumerator();

    /// <summary><c>IMMNotificationClient</c>: non-blocking by contract, so it only forwards to a handler that enqueues.</summary>
    private sealed class NotificationClient(ICoreAudioNotificationHandler handler) : IMMNotificationClient
    {
        private volatile ICoreAudioNotificationHandler? _handler = handler;

        public void Detach() => _handler = null;

        public void OnDeviceStateChanged(PCWSTR pwstrDeviceId, DEVICE_STATE dwNewState) =>
            Forward(pwstrDeviceId, (h, id) => h.OnDeviceStateChanged(id, dwNewState == DEVICE_STATE.DEVICE_STATE_ACTIVE));

        public void OnDeviceAdded(PCWSTR pwstrDeviceId) => Forward(pwstrDeviceId, static (h, id) => h.OnDeviceAdded(id));

        public void OnDeviceRemoved(PCWSTR pwstrDeviceId) => Forward(pwstrDeviceId, static (h, id) => h.OnDeviceRemoved(id));

        public void OnDefaultDeviceChanged(EDataFlow flow, ERole role, PCWSTR pwstrDefaultDeviceId)
        {
            // Out of scope: an association is always to one fixed endpoint, never to "the default device".
        }

        public void OnPropertyValueChanged(PCWSTR pwstrDeviceId, PROPERTYKEY key)
        {
            if (Is(key, PInvoke.PKEY_Device_FriendlyName) || Is(key, PInvoke.PKEY_Device_DeviceDesc))
            {
                Forward(pwstrDeviceId, static (h, id) => h.OnNameChanged(id));
            }

            static bool Is(in PROPERTYKEY key, in PROPERTYKEY expected) => key.fmtid == expected.fmtid && key.pid == expected.pid;
        }

        private void Forward(PCWSTR deviceId, Action<ICoreAudioNotificationHandler, string> forward)
        {
            if (_handler is not { } h || deviceId.Value is null)
            {
                return;
            }

            try
            {
                forward(h, deviceId.ToString());
            }
            catch
            {
                // Never let an exception cross back into the audio service's RPC thread.
            }
        }
    }
}

/// <summary>
/// One opened <c>IAudioEndpointVolume</c>. Every COM failure means the endpoint can no longer be used and is surfaced as
/// <see cref="AudioEndpointUnavailableException"/>.
/// </summary>
[SupportedOSPlatform("windows6.0.6000")] // MMDevice API (Vista); the .NET 10 runtime itself already requires Windows 10
internal sealed unsafe class CoreAudioEndpointControl(string endpointId, IAudioEndpointVolume volume) : IAudioEndpointControl
{
    private readonly Lock _gate = new();
    private readonly List<VolumeCallback> _callbacks = [];
    private bool _disposed;

    public string EndpointId { get; } = endpointId;

    public AudioState GetState()
    {
        try
        {
            volume.GetMasterVolumeLevelScalar(out var level);
            volume.GetMute(out var muted);
            return new AudioState(level, muted);
        }
        catch (Exception ex) when (IsEndpointFailure(ex))
        {
            throw new AudioEndpointUnavailableException(EndpointId, ex);
        }
    }

    public void SetVolume(float level, Guid eventContext)
    {
        try
        {
            volume.SetMasterVolumeLevelScalar(level, in eventContext);
        }
        catch (Exception ex) when (IsEndpointFailure(ex))
        {
            throw new AudioEndpointUnavailableException(EndpointId, ex);
        }
    }

    public void SetMute(bool muted, Guid eventContext)
    {
        try
        {
            volume.SetMute(muted, in eventContext);
        }
        catch (Exception ex) when (IsEndpointFailure(ex))
        {
            throw new AudioEndpointUnavailableException(EndpointId, ex);
        }
    }

    public IDisposable Subscribe(Action<AudioChange> onChanged)
    {
        var callback = new VolumeCallback(this, onChanged);
        try
        {
            volume.RegisterControlChangeNotify(callback);
        }
        catch (Exception ex) when (IsEndpointFailure(ex))
        {
            throw new AudioEndpointUnavailableException(EndpointId, ex);
        }

        lock (_gate)
        {
            _callbacks.Add(callback);
        }

        return callback;
    }

    public void Dispose()
    {
        VolumeCallback[] callbacks;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            callbacks = [.. _callbacks];
        }

        foreach (var callback in callbacks)
        {
            callback.Dispose(); // unregisters while the interface is still alive
        }

        Marshal.ReleaseComObject(volume);
    }

    private void Unregister(VolumeCallback callback)
    {
        lock (_gate)
        {
            if (!_callbacks.Remove(callback))
            {
                return;
            }
        }

        try
        {
            volume.UnregisterControlChangeNotify(callback);
        }
        catch (Exception ex) when (IsEndpointFailure(ex))
        {
            // Already invalidated: there is nothing left to unregister from.
        }
    }

    private static bool IsEndpointFailure(Exception ex) => ex is COMException or InvalidComObjectException;

    private sealed class VolumeCallback(CoreAudioEndpointControl owner, Action<AudioChange> onChanged) : IAudioEndpointVolumeCallback, IDisposable
    {
        private Action<AudioChange>? _onChanged = onChanged;

        public void OnNotify(AUDIO_VOLUME_NOTIFICATION_DATA* pNotify)
        {
            if (Volatile.Read(ref _onChanged) is not { } handler || pNotify is null)
            {
                return;
            }

            try
            {
                handler(new AudioChange(new AudioState(pNotify->fMasterVolume, pNotify->bMuted), pNotify->guidEventContext));
            }
            catch
            {
                // Never let an exception cross back into the audio service's RPC thread.
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _onChanged, null) is not null)
            {
                owner.Unregister(this);
            }
        }
    }
}
