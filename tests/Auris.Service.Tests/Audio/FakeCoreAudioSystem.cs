using Auris.Contracts.Pipe;
using Auris.Service.Audio;
using Auris.Service.Discovery.CoreAudio;

namespace Auris.Service.Tests.Audio;

/// <summary>
/// In-memory stand-in for the MMDevice API behind <see cref="ICoreAudioSystem"/>. Tests change device state and then raise
/// exactly the notifications Windows would, including out-of-order and duplicate ones.
/// </summary>
public sealed class FakeCoreAudioSystem : ICoreAudioSystem
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, FakeDevice> _devices = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _calls = [];

    public ICoreAudioNotificationHandler? Handler { get; private set; }

    public bool Disposed { get; private set; }

    /// <summary>Order of native calls, to check that registration precedes enumeration (docs/service/07-startup.md §7 step 2).</summary>
    public IReadOnlyList<string> Calls
    {
        get
        {
            lock (_gate)
            {
                return [.. _calls];
            }
        }
    }

    /// <summary>Makes <see cref="EnumerateActiveEndpointIds"/> throw, like an audio service that is not running.</summary>
    public bool FailEnumeration { get; set; }

    public FakeDevice Add(string id, string name, AudioFlow flow = AudioFlow.Capture, string? hardware = null, Guid? container = null, bool active = true)
    {
        var device = new FakeDevice(id, name, flow, hardware, container) { Active = active };
        lock (_gate)
        {
            _devices[id] = device;
        }

        return device;
    }

    public void Delete(string id)
    {
        lock (_gate)
        {
            _devices.Remove(id);
        }
    }

    public FakeDevice Get(string id)
    {
        lock (_gate)
        {
            return _devices[id];
        }
    }

    public void Start(ICoreAudioNotificationHandler handler)
    {
        Record("start");
        Handler = handler;
    }

    public IReadOnlyList<string> EnumerateActiveEndpointIds()
    {
        Record("enumerate");
        if (FailEnumeration)
        {
            throw new InvalidOperationException("Audio service unavailable.");
        }

        lock (_gate)
        {
            return _devices.Values.Where(d => d.Active).Select(d => d.Id).ToArray();
        }
    }

    public AudioEndpointInfo? TryDescribeActive(string endpointId)
    {
        lock (_gate)
        {
            return _devices.TryGetValue(endpointId, out var d) && d.Active
                ? new AudioEndpointInfo(d.Id, $"{d.Name} (Fake Adapter)", d.Flow, d.HardwareInstanceId, d.ContainerId, d.Name, "Fake Adapter", d.Slot, d.FormFactor)
                : null;
        }
    }

    public IAudioEndpointControl Open(string endpointId)
    {
        lock (_gate)
        {
            if (_devices.TryGetValue(endpointId, out var d) && d.Active)
            {
                return new FakeControl(d);
            }
        }

        throw new AudioEndpointUnavailableException(endpointId);
    }

    public void Dispose()
    {
        Record("dispose");
        Disposed = true;
    }

    private void Record(string call)
    {
        lock (_gate)
        {
            _calls.Add(call);
        }
    }

    public sealed class FakeDevice(string id, string name, AudioFlow flow, string? hardwareInstanceId, Guid? containerId)
    {
        public string Id { get; } = id;

        public string Name { get; set; } = name;

        public AudioFlow Flow { get; } = flow;

        public string? HardwareInstanceId { get; set; } = hardwareInstanceId;

        public Guid? ContainerId { get; set; } = containerId;

        public AudioEndpointSlot? Slot { get; set; } = new(@"\global", flow == AudioFlow.Capture ? 65538u : 65539u);

        public uint? FormFactor { get; set; }

        public bool Active { get; set; }

        public AudioState State { get; set; } = new(0.5f, false);
    }

    private sealed class FakeControl(FakeDevice device) : IAudioEndpointControl
    {
        public string EndpointId => device.Id;

        public AudioState GetState() => device.Active ? device.State : throw new AudioEndpointUnavailableException(device.Id);

        public void SetVolume(float volume, Guid eventContext) => device.State = GetState() with { Volume = volume };

        public void SetMute(bool muted, Guid eventContext) => device.State = GetState() with { Muted = muted };

        public IDisposable Subscribe(Action<AudioChange> onChanged) => new NoopSubscription();

        public void Dispose()
        {
        }

        private sealed class NoopSubscription : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }
}
