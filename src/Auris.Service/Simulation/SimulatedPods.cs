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
internal sealed class InMemoryPodTransport(ChannelReader<byte[]> fromDevice, ChannelWriter<byte[]> toDevice) : IPodTransport
{
    public async ValueTask<int> ReadFrameAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        while (await fromDevice.WaitToReadAsync(cancellationToken))
        {
            if (fromDevice.TryRead(out var frame))
            {
                frame.CopyTo(buffer);
                return frame.Length;
            }
        }

        return 0;
    }

    public ValueTask WriteFrameAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken) =>
        toDevice.TryWrite(frame.ToArray()) ? ValueTask.CompletedTask : ValueTask.FromException(new IOException("Simulated Pod disconnected."));

    public ValueTask DisposeAsync()
    {
        toDevice.TryComplete();
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Device-side stand-in for Auris Pod firmware. Answers the handshake, renders every StateSync it receives,
/// and emits touch events only when a test or developer calls the touch methods — never in reaction to a
/// StateSync (the hard invariant of src/Auris.Service/CLAUDE.md §3.6).
/// </summary>
public sealed class SimulatedPodDevice
{
    private readonly Channel<byte[]> _toHost = Channel.CreateUnbounded<byte[]>();
    private readonly Channel<byte[]> _toDevice = Channel.CreateUnbounded<byte[]>();
    private readonly Channel<StateSync> _observedSyncs = Channel.CreateUnbounded<StateSync>();
    private int _stateSyncCount;

    public SimulatedPodDevice(string serial, ushort protocolVersion = ProtocolInfo.Version)
    {
        Serial = serial;
        ProtocolVersion = protocolVersion;
        HostTransport = new InMemoryPodTransport(_toHost.Reader, _toDevice.Writer);
        _ = Task.Run(RunFirmwareLoopAsync);
    }

    public string Serial { get; }

    public ushort ProtocolVersion { get; }

    internal IPodTransport HostTransport { get; }

    /// <summary>What the Pod's display currently shows.</summary>
    public StateSync? Display { get; private set; }

    public int StateSyncCount => _stateSyncCount;

    public void TouchVolume(float volume) => Send(new VolumeChanged { VolumeBasisPoints = VolumeScale.ToBasisPoints(volume) });

    public void TouchMute(bool muted) => Send(new MuteToggled { Muted = muted ? (byte)1 : (byte)0 });

    public void BeginGesture() => Send(new GestureStart());

    public void EndGesture() => Send(new GestureEnd());

    public void SendRaw(byte[] frame) => _toHost.Writer.TryWrite(frame);

    /// <summary>Next StateSync received, in arrival order.</summary>
    public async Task<StateSync> NextStateSyncAsync(TimeSpan? timeout = null) =>
        await _observedSyncs.Reader.ReadAsync().AsTask().WaitAsync(timeout ?? TimeSpan.FromSeconds(5));

    public bool TryTakeStateSync(out StateSync sync) => _observedSyncs.Reader.TryRead(out sync);

    internal void Disconnect() => _toHost.Writer.TryComplete();

    private void Send<T>(T message)
        where T : unmanaged, IControlMessage
    {
        var frame = new byte[ProtocolInfo.FrameSize];
        ControlFrame.Encode(in message, frame);
        _toHost.Writer.TryWrite(frame);
    }

    private async Task RunFirmwareLoopAsync()
    {
        await foreach (var frame in _toDevice.Reader.ReadAllAsync())
        {
            if (!ControlFrame.TryReadId(frame, out var id))
            {
                continue;
            }

            switch (id)
            {
                case ControlMessageId.HandshakeRequest:
                    Send(new Handshake { ProtocolVersion = ProtocolVersion, Serial = SerialNumber.FromString(Serial) });
                    break;

                case ControlMessageId.StateSync when ControlFrame.TryDecode<StateSync>(frame, out var sync):
                    Display = sync; // receive-only: render, never echo
                    Interlocked.Increment(ref _stateSyncCount);
                    _observedSyncs.Writer.TryWrite(sync);
                    break;
            }
        }
    }
}

/// <summary>Simulated counterpart of the future WinUSB discovery source.</summary>
public sealed class SimulatedPodDiscovery : IPodDiscoverySource
{
    private readonly ConcurrentDictionary<string, SimulatedPodDevice> _devices = new(StringComparer.Ordinal);
    private readonly ILogger<SimulatedPodDiscovery> _logger;
    private IPodDiscoverySink? _sink;

    public SimulatedPodDiscovery(IOptions<AurisOptions> options, ILogger<SimulatedPodDiscovery> logger)
    {
        _logger = logger;
        foreach (var pod in options.Value.Simulation.Pods)
        {
            PlugIn(pod.Serial, pod.ProtocolVersion);
        }
    }

    public string Name => "simulation";

    public IReadOnlyCollection<SimulatedPodDevice> Devices => _devices.Values.ToArray();

    public Task StartAsync(IPodDiscoverySink sink, CancellationToken cancellationToken)
    {
        // Live registration first, then enumeration (§7 step 2); the Orchestrator's upsert dedupes any overlap.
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

    public SimulatedPodDevice PlugIn(string serial, ushort protocolVersion = ProtocolInfo.Version)
    {
        var device = new SimulatedPodDevice(serial, protocolVersion);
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
            _sink?.OnPodDeparted(serial);
        }
    }
}
