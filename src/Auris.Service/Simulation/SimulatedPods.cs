using System.Collections.Concurrent;
using System.Threading.Channels;
using Auris.Contracts.Protocol;
using Auris.Service.Hosting;
using Auris.Service.Pods;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Auris.Service.Simulation;

/// <summary>
/// Host side of an in-memory frame channel. Frames still go through <see cref="ControlFrame"/> encode/decode,
/// so the simulation exercises the same byte path real hardware will.
/// </summary>
internal sealed class InMemoryPodTransport(ChannelReader<byte[]> fromDevice, ChannelWriter<byte[]> toDevice, TimeSpan handshakeTimeout)
    : IPodTransport
{
    public TimeSpan HandshakeTimeout { get; } = handshakeTimeout;

    public async ValueTask<int> ReadFrameAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        while (await fromDevice.WaitToReadAsync(cancellationToken))
        {
            if (fromDevice.TryRead(out var frame) && frame.Length > 0)
            {
                var length = Math.Min(frame.Length, buffer.Length);
                frame.AsSpan(0, length).CopyTo(buffer.Span);
                return length;
            }
        }

        return 0;
    }

    public ValueTask WriteFrameAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken) =>
        toDevice.TryWrite(frame.ToArray()) ? ValueTask.CompletedTask : ValueTask.FromException(new IOException("Simulated Pod disconnected."));

    // The simulated Pod is the control channel only: its tunables transfers are tested through the debug bridge.
    public bool HasDataChannel => false;

    public ValueTask<int> ReadDataAsync(Memory<byte> buffer, CancellationToken cancellationToken) => NoDataChannel.Read();

    public ValueTask WriteDataAsync(ReadOnlyMemory<byte> packet, CancellationToken cancellationToken) => NoDataChannel.Write();

    public ValueTask DisposeAsync()
    {
        toDevice.TryComplete();
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Device-side stand-in for Auris Pod firmware, for fast in-process tests. Optionally answers the handshake, records
/// every frame it receives, and emits touch events only when a test or developer calls the touch methods — never in
/// reaction to a StateSync (the hard invariant of docs/service/03-macro-architecture.md §3.6).
/// </summary>
public sealed class SimulatedPodDevice
{
    private readonly Channel<byte[]> _toHost = Channel.CreateUnbounded<byte[]>();
    private readonly Channel<byte[]> _toDevice = Channel.CreateUnbounded<byte[]>();
    private readonly ConcurrentDictionary<ControlMessageId, Channel<byte[]>> _received = new();
    private readonly List<ControlMessageId> _receivedIds = [];
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _stateSyncCount;

    public SimulatedPodDevice(
        string serial,
        TimeSpan handshakeTimeout,
        ushort protocolVersion = ProtocolInfo.Version,
        FirmwareVersion firmwareVersion = default,
        bool autoHandshake = true,
        PodBuildType buildType = PodBuildType.Release)
    {
        Serial = serial;
        BuildType = buildType;
        ProtocolVersion = protocolVersion;
        FirmwareVersion = firmwareVersion;
        AutoHandshake = autoHandshake;
        HostTransport = new InMemoryPodTransport(_toHost.Reader, _toDevice.Writer, handshakeTimeout);
        _ = Task.Run(RunFirmwareLoopAsync);
    }

    public string Serial { get; }

    public ushort ProtocolVersion { get; }

    public FirmwareVersion FirmwareVersion { get; }

    /// <summary>The build reported in the Handshake: Release unless asked otherwise (docs/root/05-interoperability.md §5.7).</summary>
    public PodBuildType BuildType { get; }

    /// <summary>When false the device never answers <see cref="HandshakeRequest"/> on its own; call <see cref="SendHandshake"/>.</summary>
    public bool AutoHandshake { get; }

    internal IPodTransport HostTransport { get; }

    /// <summary>What the Pod's display currently shows.</summary>
    public StateSync? Display { get; private set; }

    public int StateSyncCount => _stateSyncCount;

    /// <summary>Completes when Auris Service closes its side of the transport.</summary>
    public Task Closed => _closed.Task;

    /// <summary>IDs of every frame received so far, in arrival order.</summary>
    public IReadOnlyList<ControlMessageId> ReceivedIds
    {
        get
        {
            lock (_receivedIds)
            {
                return [.. _receivedIds];
            }
        }
    }

    public void TouchVolume(float volume) => Send(new VolumeChanged { Volume = VolumeScale.ToWire(volume) });

    public void TouchMute(bool muted) => Send(new MuteToggled { Muted = muted ? (byte)1 : (byte)0 });

    public void BeginChange() => Send(new ChangeStart());

    public void EndChange() => Send(new ChangeEnd());

    /// <summary>docs/service/16-pod-protocol.md §16.6: asks Service for the state the Pod never received.</summary>
    public void RequestResync() => Send(new ResyncRequest());

    /// <summary>docs/service/16-pod-protocol.md §16.5: asks Service for a fresh session, as a Pod that concluded Service was gone does.</summary>
    public void RequestReconnect() => Send(new ReconnectRequest());

    public void SendHandshake(ushort? protocolVersion = null, FirmwareVersion? firmwareVersion = null) =>
        Send(new Handshake { ProtocolVersion = protocolVersion ?? ProtocolVersion, FirmwareVersion = firmwareVersion ?? FirmwareVersion, BuildType = BuildType });

    public void SendRaw(byte[] frame) => _toHost.Writer.TryWrite(frame);

    /// <summary>Next received message of type <typeparamref name="T"/>, in arrival order among messages of that type.</summary>
    public async Task<T> NextAsync<T>(TimeSpan? timeout = null)
        where T : unmanaged, IControlMessage
    {
        var frame = await Queue(T.Id).Reader.ReadAsync().AsTask().WaitAsync(timeout ?? TimeSpan.FromSeconds(5));
        return Decode<T>(frame);
    }

    public bool TryTake<T>(out T message)
        where T : unmanaged, IControlMessage
    {
        if (Queue(T.Id).Reader.TryRead(out var frame))
        {
            message = Decode<T>(frame);
            return true;
        }

        message = default;
        return false;
    }

    public Task<StateSync> NextStateSyncAsync(TimeSpan? timeout = null) => NextAsync<StateSync>(timeout);

    public bool TryTakeStateSync(out StateSync sync) => TryTake(out sync);

    internal void Disconnect() => _toHost.Writer.TryComplete();

    private static T Decode<T>(byte[] frame)
        where T : unmanaged, IControlMessage =>
        ControlFrame.TryDecode<T>(frame, out var message)
            ? message
            : throw new InvalidDataException($"Malformed {T.Id} frame from Auris Service ({frame.Length} bytes).");

    private Channel<byte[]> Queue(ControlMessageId id) => _received.GetOrAdd(id, static _ => Channel.CreateUnbounded<byte[]>());

    private void Send<T>(T message)
        where T : unmanaged, IControlMessage =>
        _toHost.Writer.TryWrite(ControlFrame.Encode(in message));

    private async Task RunFirmwareLoopAsync()
    {
        await foreach (var frame in _toDevice.Reader.ReadAllAsync())
        {
            if (!ControlFrame.TryReadId(frame, out var id))
            {
                continue;
            }

            lock (_receivedIds)
            {
                _receivedIds.Add(id);
            }

            if (id == ControlMessageId.StateSync && ControlFrame.TryDecode<StateSync>(frame, out var sync))
            {
                Display = sync; // receive-only: render, never echo
                Interlocked.Increment(ref _stateSyncCount);
            }

            Queue(id).Writer.TryWrite(frame);

            if (id == ControlMessageId.HandshakeRequest && AutoHandshake)
            {
                SendHandshake();
            }
        }

        _closed.TrySetResult();
    }
}

/// <summary>In-process discovery source for simulated Pods (fast tests and simulation runs; not the debug bridge, docs/service/09-debug-bridge.md §9).</summary>
public sealed class SimulatedPodDiscovery : IPodDiscoverySource
{
    private readonly ConcurrentDictionary<string, SimulatedPodDevice> _devices = new(StringComparer.Ordinal);
    private readonly TimeSpan _handshakeTimeout;
    private readonly ILogger<SimulatedPodDiscovery> _logger;
    private IPodDiscoverySink? _sink;

    public SimulatedPodDiscovery(IOptions<AurisOptions> options, ILogger<SimulatedPodDiscovery> logger)
    {
        _logger = logger;
        _handshakeTimeout = options.Value.Pod.HandshakeTimeout;
        foreach (var pod in options.Value.Simulation.Pods)
        {
            PlugIn(pod.Serial, pod.ProtocolVersion, buildType: pod.BuildType);
        }
    }

    public string Name => "simulation";

    public IReadOnlyCollection<SimulatedPodDevice> Devices => _devices.Values.ToArray();

    public Task StartAsync(IPodDiscoverySink sink, CancellationToken cancellationToken)
    {
        // Live registration first, then enumeration (docs/service/07-startup.md §7 step 2); the Orchestrator's upsert dedupes any overlap.
        _sink = sink;
        foreach (var device in _devices.Values)
        {
            sink.OnPodArrived(device.Serial, device.HostTransport);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _sink = null;
        return Task.CompletedTask;
    }

    public SimulatedPodDevice PlugIn(
        string serial,
        ushort protocolVersion = ProtocolInfo.Version,
        FirmwareVersion firmwareVersion = default,
        bool autoHandshake = true,
        TimeSpan? handshakeTimeout = null,
        PodBuildType buildType = PodBuildType.Release)
    {
        var device = new SimulatedPodDevice(serial, handshakeTimeout ?? _handshakeTimeout, protocolVersion, firmwareVersion, autoHandshake, buildType);
        if (!_devices.TryAdd(serial, device))
        {
            throw new InvalidOperationException($"Simulated Pod {serial} is already plugged in.");
        }

        _logger.LogInformation("Simulated Pod {Serial} plugged in (protocol v{Version})", serial, protocolVersion);
        _sink?.OnPodArrived(serial, device.HostTransport);
        return device;
    }

    public void Unplug(string serial)
    {
        if (_devices.TryRemove(serial, out var device))
        {
            device.Disconnect();
            _sink?.OnPodDeparted(serial, device.HostTransport);
        }
    }
}
