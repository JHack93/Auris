using System.Buffers;
using System.Threading.Channels;
using Auris.Contracts.Protocol;
using Auris.Service.Orchestration;
using Microsoft.Extensions.Logging;

namespace Auris.Service.Pods;

/// <summary>
/// Live link to one known Pod (src/Auris.Service/CLAUDE.md §3.4). Exactly one implementation regardless of
/// transport. Survives disconnect/reconnect: a transport is attached per physical session, so AurisPair
/// references stay stable. Attach/Detach are called only from the Orchestrator's thread; the session loop
/// owns protocol state and reports it back as immutable <see cref="PodSessionChanged"/> messages.
/// </summary>
public sealed class PodLink : IAsyncDisposable
{
    private readonly IOrchestratorInbox _inbox;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _handshakeTimeout;
    private readonly ILogger _logger;
    private IPodInputSink? _sink;
    private Session? _session;
    private int _sessionId;

    public PodLink(string serial, IOrchestratorInbox inbox, TimeProvider timeProvider, TimeSpan handshakeTimeout, ILogger logger)
    {
        Serial = serial;
        _inbox = inbox;
        _timeProvider = timeProvider;
        _handshakeTimeout = handshakeTimeout;
        _logger = logger;
    }

    public string Serial { get; }

    public bool IsAttached => Volatile.Read(ref _session) is not null;

    public int SessionId => _sessionId;

    /// <summary>Set by Pairing Manager: the AurisPair when paired, null when orphan.</summary>
    public void SetInputSink(IPodInputSink? sink) => Volatile.Write(ref _sink, sink);

    public void Attach(IPodTransport transport)
    {
        if (_session is not null)
        {
            throw new InvalidOperationException($"Pod {Serial} already has an attached transport.");
        }

        var session = new Session(this, transport, ++_sessionId);
        Volatile.Write(ref _session, session);
        session.Start();
    }

    public async ValueTask DetachAsync()
    {
        var session = Interlocked.Exchange(ref _session, null);
        if (session is not null)
        {
            await session.DisposeAsync();
        }
    }

    /// <summary>Non-blocking enqueue of one outbound frame. Safe from any thread. False when detached or saturated.</summary>
    public bool TrySend<T>(in T message)
        where T : unmanaged, IControlMessage =>
        Volatile.Read(ref _session)?.TrySend(in message) ?? false;

    public ValueTask DisposeAsync() => DetachAsync();

    private sealed class Session : IAsyncDisposable
    {
        private readonly PodLink _owner;
        private readonly IPodTransport _transport;
        private readonly int _id;
        private readonly Channel<byte[]> _outbound;
        private readonly CancellationTokenSource _cts = new();
        private readonly Lock _reportGate = new();
        private Task _run = Task.CompletedTask;
        private PodSessionState _state = PodSessionState.Detached;
        private ushort? _protocolVersion;
        private volatile bool _compatible;
        private bool _disposing;

        public Session(PodLink owner, IPodTransport transport, int id)
        {
            _owner = owner;
            _transport = transport;
            _id = id;
            _outbound = Channel.CreateBounded<byte[]>(
                new BoundedChannelOptions(64) { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest },
                static dropped => ArrayPool<byte>.Shared.Return(dropped));
        }

        public void Start() => _run = Task.Run(RunAsync);

        public bool TrySend<T>(in T message)
            where T : unmanaged, IControlMessage
        {
            var frame = ArrayPool<byte>.Shared.Rent(ProtocolInfo.FrameSize);
            ControlFrame.Encode(in message, frame);
            if (_outbound.Writer.TryWrite(frame))
            {
                return true;
            }

            ArrayPool<byte>.Shared.Return(frame);
            return false;
        }

        public async ValueTask DisposeAsync()
        {
            _disposing = true;
            _outbound.Writer.TryComplete();
            await _cts.CancelAsync();
            await _run;
            await _transport.DisposeAsync();
            _cts.Dispose();
        }

        private async Task RunAsync()
        {
            var ct = _cts.Token;
            var writer = WriteLoopAsync(ct);
            try
            {
                await ReadLoopAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                _owner._logger.LogWarning(ex, "Pod {Serial} session {SessionId} transport faulted", _owner.Serial, _id);
            }
            finally
            {
                _outbound.Writer.TryComplete();
                await _cts.CancelAsync();
                try
                {
                    await writer;
                }
                catch (Exception ex)
                {
                    _owner._logger.LogDebug(ex, "Pod {Serial} session {SessionId} writer stopped", _owner.Serial, _id);
                }

                if (!_disposing)
                {
                    Report(PodSessionState.Closed, "transport closed");
                }
            }
        }

        private async Task ReadLoopAsync(CancellationToken ct)
        {
            TrySend(new HandshakeRequest());
            Report(PodSessionState.Handshaking, null);

            using var handshakeTimer = new CancellationTokenSource(_owner._handshakeTimeout, _owner._timeProvider);
            await using var timeoutRegistration = handshakeTimer.Token.Register(() =>
            {
                if (!_compatible && _state == PodSessionState.Handshaking)
                {
                    Report(PodSessionState.Warning, "handshake timeout");
                }
            });

            var buffer = new byte[ProtocolInfo.FrameSize];
            while (true)
            {
                var read = await _transport.ReadFrameAsync(buffer, ct);
                if (read == 0)
                {
                    return;
                }

                var frame = buffer.AsSpan(0, read);
                if (!ControlFrame.TryReadId(frame, out var id))
                {
                    // §10.4: malformed input is a soft error scoped to this Pod.
                    Report(PodSessionState.Warning, $"malformed frame ({read} bytes, id 0x{(read > 0 ? buffer[0] : 0):X2})");
                    continue;
                }

                HandleFrame(id, frame);
            }
        }

        private void HandleFrame(ControlMessageId id, ReadOnlySpan<byte> frame)
        {
            switch (id)
            {
                case ControlMessageId.Handshake when ControlFrame.TryDecode<Handshake>(frame, out var handshake):
                    HandleHandshake(in handshake);
                    return;

                case ControlMessageId.VolumeChanged when ControlFrame.TryDecode<VolumeChanged>(frame, out var volume):
                    Forward(new PodInput(PodInputKind.VolumeChanged, Volume: VolumeScale.ToScalar(volume.VolumeBasisPoints)));
                    return;

                case ControlMessageId.MuteToggled when ControlFrame.TryDecode<MuteToggled>(frame, out var mute):
                    Forward(new PodInput(PodInputKind.MuteToggled, Muted: mute.Muted != 0));
                    return;

                case ControlMessageId.GestureStart:
                    Forward(new PodInput(PodInputKind.GestureStart));
                    return;

                case ControlMessageId.GestureEnd:
                    Forward(new PodInput(PodInputKind.GestureEnd));
                    return;

                default:
                    Report(PodSessionState.Warning, $"unexpected message {id} from Pod");
                    return;
            }
        }

        private void HandleHandshake(in Handshake handshake)
        {
            var reportedSerial = SerialNumber.ToString(in handshake.Serial);
            if (!string.Equals(reportedSerial, _owner.Serial, StringComparison.Ordinal))
            {
                Report(PodSessionState.Warning, $"handshake serial '{reportedSerial}' does not match discovered serial");
                return;
            }

            // §5.6 compatibility policy step — today: exact match only.
            _compatible = PodCompatibilityPolicy.IsCompatible(handshake.ProtocolVersion);
            Report(_compatible ? PodSessionState.Compatible : PodSessionState.Incompatible, null, handshake.ProtocolVersion);
        }

        private void Forward(PodInput input)
        {
            if (!_compatible)
            {
                return;
            }

            Volatile.Read(ref _owner._sink)?.OnPodInput(input);
        }

        private void Report(PodSessionState state, string? detail, ushort? protocolVersion = null)
        {
            // Called from the read loop and from the handshake timer callback.
            lock (_reportGate)
            {
                if (state == _state && detail is null && protocolVersion is null)
                {
                    return;
                }

                _state = state;
                _protocolVersion = protocolVersion ?? _protocolVersion;
                var isLive = _compatible && state is PodSessionState.Compatible or PodSessionState.Warning;
                if (detail is not null)
                {
                    _owner._logger.LogWarning("Pod {Serial} session {SessionId}: {State} — {Detail}", _owner.Serial, _id, state, detail);
                }

                _owner._inbox.Post(new PodSessionChanged(_owner.Serial, _id, state, isLive, _protocolVersion, detail));
            }
        }

        private async Task WriteLoopAsync(CancellationToken ct)
        {
            await foreach (var frame in _outbound.Reader.ReadAllAsync(ct))
            {
                try
                {
                    await _transport.WriteFrameAsync(frame.AsMemory(0, ProtocolInfo.FrameSize), ct);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(frame);
                }
            }
        }
    }
}

/// <summary>The single isolated compatibility policy step (root CLAUDE.md §5.6).</summary>
public static class PodCompatibilityPolicy
{
    public static bool IsCompatible(ushort podProtocolVersion) => podProtocolVersion == ProtocolInfo.Version;
}
