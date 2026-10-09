using System.Buffers;
using System.Threading.Channels;
using Auris.Contracts.Protocol;
using Auris.Service.Orchestration;
using Microsoft.Extensions.Logging;

namespace Auris.Service.Pods;

/// <summary>
/// Live link to one known Pod (docs/service/03-macro-architecture.md §3.4). Exactly one implementation regardless of
/// transport. Survives disconnect/reconnect: a transport is attached per physical session, so AurisPair
/// references stay stable. Attach/Detach are called only from the Orchestrator's thread; the session loop
/// owns protocol state and reports it back as immutable <see cref="PodSessionChanged"/> messages.
/// </summary>
public sealed class PodLink : IAsyncDisposable
{
    public const int DefaultSendQueueCapacity = 64;
    public static readonly TimeSpan DefaultDetachDrain = TimeSpan.FromSeconds(1);

    private readonly IOrchestratorInbox _inbox;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;
    private readonly int _sendQueueCapacity;
    private readonly Func<TimeSpan> _detachDrain;
    private IPodInputSink? _sink;
    private Session? _session;
    private int _sessionId;

    /// <param name="sendQueueCapacity">Frames queued per session before the oldest is dropped — fixed for this link's life.</param>
    /// <param name="detachDrain">
    /// Bound on flushing queued frames (e.g. <see cref="ServiceStopping"/>) when a session is detached; read each time.
    /// </param>
    public PodLink(
        string serial,
        IOrchestratorInbox inbox,
        TimeProvider timeProvider,
        ILogger logger,
        int sendQueueCapacity = DefaultSendQueueCapacity,
        Func<TimeSpan>? detachDrain = null)
    {
        Serial = serial;
        _inbox = inbox;
        _timeProvider = timeProvider;
        _logger = logger;
        _sendQueueCapacity = sendQueueCapacity;
        _detachDrain = detachDrain ?? (() => DefaultDetachDrain);
    }

    public string Serial { get; }

    public bool IsAttached => Volatile.Read(ref _session) is not null;

    public int SessionId => _sessionId;

    public bool IsAttachedTo(IPodTransport transport) => ReferenceEquals(Volatile.Read(ref _session)?.Transport, transport);

    /// <summary>Set by Pairing Manager: the AurisPair when paired, null when orphan.</summary>
    public void SetInputSink(IPodInputSink? sink) => Volatile.Write(ref _sink, sink);

    /// <summary>Starts a fresh session on <paramref name="transport"/>; its first act is always <see cref="HandshakeRequest"/> (docs/service/16-pod-protocol.md §16.2).</summary>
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

    /// <summary>Flushes what is already queued (bounded), then closes the session and disposes its transport.</summary>
    public async ValueTask DetachAsync()
    {
        var session = Interlocked.Exchange(ref _session, null);
        if (session is not null)
        {
            await session.DisposeAsync();
        }
    }

    /// <summary>
    /// Non-blocking enqueue of one outbound frame. Safe from any thread. False when detached, saturated, or when the
    /// Pod has not (yet) passed the compatibility check — an unverified Pod is only ever sent the pinned handshake
    /// messages (docs/service/16-pod-protocol.md §16.2), which the session sends itself.
    /// </summary>
    public bool TrySend<T>(in T message)
        where T : unmanaged, IControlMessage =>
        Volatile.Read(ref _session) is { IsCompatible: true } session && session.Enqueue(in message);

    /// <summary>
    /// Re-sends <see cref="HandshakeRequest"/> on the transport already attached, as if the Pod had just arrived
    /// (docs/service/16-pod-protocol.md §16.2, `reconnect-pod`): the way to recover a Pod that concluded Service was gone
    /// while this side still sees a healthy link, short of a replug. The session goes back to Handshaking and is not
    /// live until the Pod answers, so everything a fresh session sends on becoming live is sent again. False when
    /// nothing is attached. Orchestrator thread only.
    /// </summary>
    public bool RestartHandshake() => Volatile.Read(ref _session) is { } session && session.RestartHandshake();

    /// <summary>
    /// Queues <see cref="EnterLoader"/> (docs/service/23-pod-firmware-update.md §23.1): the Pod shows its updating screen, answers
    /// <see cref="EnterLoaderAck"/> — reported as <see cref="PodLoaderAcknowledged"/> — and reboots into its loader.
    /// Pinned, so it goes out whatever protocol version the session negotiated, an incompatible one included (root
    /// docs/root/05-interoperability.md §5.7); it needs only a Handshake to have arrived, so the Pod is known to be listening. Safe from any thread.
    /// </summary>
    public bool TrySendEnterLoader() =>
        Volatile.Read(ref _session) is { HandshakeSeen: true } session && session.Enqueue(new EnterLoader());

    public ValueTask DisposeAsync() => DetachAsync();

    private sealed class Session : IAsyncDisposable
    {
        private readonly PodLink _owner;
        private readonly int _id;
        private readonly Channel<OutboundFrame> _outbound;
        private readonly CancellationTokenSource _cts = new();
        private readonly Lock _reportGate = new();
        private readonly ITimer _handshakeTimer;
        private Task _reader = Task.CompletedTask;
        private Task _writer = Task.CompletedTask;
        private PodSessionState _state = PodSessionState.Detached;
        private ushort? _protocolVersion;
        private FirmwareVersion? _firmwareVersion;
        private PodBuildType? _buildType;
        private volatile bool _compatible;

        /// <summary>A <see cref="Handshake"/> whose version prefix was readable has arrived — compatible or not (docs/service/16-pod-protocol.md §16.2).</summary>
        private volatile bool _handshakeSeen;

        private volatile bool _disposing;

        public Session(PodLink owner, IPodTransport transport, int id)
        {
            _owner = owner;
            Transport = transport;
            _id = id;
            _outbound = Channel.CreateBounded<OutboundFrame>(
                new BoundedChannelOptions(owner._sendQueueCapacity) { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest },
                static dropped => ArrayPool<byte>.Shared.Return(dropped.Buffer));
            _handshakeTimer = owner._timeProvider.CreateTimer(
                static state => ((Session)state!).OnHandshakeTimeout(),
                this,
                Timeout.InfiniteTimeSpan,
                Timeout.InfiniteTimeSpan);
        }

        public IPodTransport Transport { get; }

        public bool IsCompatible => _compatible;

        public bool HandshakeSeen => _handshakeSeen;

        public void Start()
        {
            _writer = Task.Run(WriteLoopAsync);
            _reader = Task.Run(RunAsync);
        }

        public bool Enqueue<T>(in T message)
            where T : unmanaged, IControlMessage
        {
            var buffer = ArrayPool<byte>.Shared.Rent(ControlFrame.SizeOf<T>());
            var length = ControlFrame.Encode(in message, buffer);
            if (_outbound.Writer.TryWrite(new OutboundFrame(buffer, length)))
            {
                return true;
            }

            ArrayPool<byte>.Shared.Return(buffer);
            return false;
        }

        public async ValueTask DisposeAsync()
        {
            _disposing = true;
            _outbound.Writer.TryComplete();
            await _writer.WaitAsync(_owner._detachDrain()).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await _cts.CancelAsync();
            await _reader;
            await _writer.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            await _handshakeTimer.DisposeAsync();
            await Transport.DisposeAsync();
            _cts.Dispose();
        }

        /// <summary>
        /// The same opening <see cref="RunAsync"/> makes, on a session already running. The Pod treats every
        /// HandshakeRequest as a session boundary (docs/pod/02-usb-transport.md §2.7), so this side forgets the previous
        /// handshake before asking: until the answer, nothing is sent to the Pod but the pinned handshake messages
        /// (<see cref="TrySend{T}"/> checks compatibility) and whatever it still sends from the old session is dropped as
        /// arriving before the Handshake (docs/service/16-pod-protocol.md §16.2) — exactly what a fresh session does with a dead one's leftovers.
        /// </summary>
        public bool RestartHandshake()
        {
            if (_disposing)
            {
                return false;
            }

            _compatible = false;
            _handshakeSeen = false;

            // Reported before the request is queued, never after. Unlike RunAsync, this runs beside a read loop that is
            // already going: a quick Pod can answer before the next line here, and a Handshaking reported after its
            // Compatible would leave the session stuck in Handshaking with the Pod live (found by ReconnectPodTests).
            _owner._logger.LogInformation("Pod {Serial} session {SessionId}: handshake restarted on request", _owner.Serial, _id);
            Report(PodSessionState.Handshaking, null);

            // Armed before sending, as in RunAsync: the Pod's reply deadline runs from when it can see the request.
            _handshakeTimer.Change(Transport.HandshakeTimeout, Timeout.InfiniteTimeSpan);
            if (!Enqueue(new HandshakeRequest()))
            {
                return false; // the writer has already stopped: the transport is going, and its closure is reported
            }

            return true;
        }

        private async Task RunAsync()
        {
            var ct = _cts.Token;
            try
            {
                // Armed first: once a Pod has seen HandshakeRequest, its reply deadline is already running.
                _handshakeTimer.Change(Transport.HandshakeTimeout, Timeout.InfiniteTimeSpan);
                Enqueue(new HandshakeRequest());
                Report(PodSessionState.Handshaking, null);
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
                _handshakeTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                if (!_disposing)
                {
                    _outbound.Writer.TryComplete();
                    Report(PodSessionState.Closed, "transport closed");
                }
            }
        }

        private async Task ReadLoopAsync(CancellationToken ct)
        {
            var buffer = new byte[PodTransport.ReadBufferSize];
            while (true)
            {
                var read = await Transport.ReadFrameAsync(buffer, ct);
                if (read == 0)
                {
                    return;
                }

                var frame = buffer.AsSpan(0, read);
                if (!ControlFrame.TryReadId(frame, out var id))
                {
                    if (!_handshakeSeen)
                    {
                        DropBeforeHandshake($"malformed frame ({read} bytes, first byte 0x{buffer[0]:X2})");
                        continue;
                    }

                    // docs/service/10-security.md §10.4: malformed input is a soft error scoped to this Pod.
                    Report(PodSessionState.Warning, $"malformed frame ({read} bytes, first byte 0x{buffer[0]:X2})");
                    continue;
                }

                if (!_handshakeSeen && id != ControlMessageId.Handshake)
                {
                    DropBeforeHandshake(id.ToString());
                    continue;
                }

                HandleFrame(id, frame);
            }
        }

        /// <summary>
        /// docs/service/16-pod-protocol.md §16.2: a frame the endpoint hardware was already holding when the previous Service process died arrives on
        /// this session — possibly even ahead of our own <see cref="HandshakeRequest"/>, since the Pod cannot recall it.
        /// It belongs to a session that is over, so it is neither dispatched nor allowed to report anything: a dead
        /// session's leftovers must not make a fresh session look faulty.
        /// </summary>
        private void DropBeforeHandshake(string what) =>
            _owner._logger.LogDebug("Pod {Serial} session {SessionId}: dropped {What} arriving before the Handshake",
                _owner.Serial, _id, what);

        private void HandleFrame(ControlMessageId id, ReadOnlySpan<byte> frame)
        {
            switch (id)
            {
                case ControlMessageId.Handshake:
                    HandleHandshake(frame);
                    return;

                case ControlMessageId.VolumeChanged when ControlFrame.TryDecode<VolumeChanged>(frame, out var volume):
                    Forward(new PodInput(PodInputKind.VolumeChanged, Volume: VolumeScale.ToScalar(volume.Volume)));
                    return;

                case ControlMessageId.MuteToggled when ControlFrame.TryDecode<MuteToggled>(frame, out var mute):
                    Forward(new PodInput(PodInputKind.MuteToggled, Muted: mute.Muted != 0));
                    return;

                case ControlMessageId.ChangeStart when ControlFrame.TryDecode<ChangeStart>(frame, out _):
                    Forward(new PodInput(PodInputKind.ChangeStart));
                    return;

                case ControlMessageId.ChangeEnd when ControlFrame.TryDecode<ChangeEnd>(frame, out _):
                    Forward(new PodInput(PodInputKind.ChangeEnd));
                    return;

                case ControlMessageId.ResyncRequest when ControlFrame.TryDecode<ResyncRequest>(frame, out _):
                    Forward(new PodInput(PodInputKind.ResyncRequest));
                    return;

                // docs/service/23-pod-firmware-update.md §23.1: the Pod's updating screen is on its panel and it is rebooting into its loader. Pinned, so it is
                // taken from an incompatible session too — that is the session most likely to be updated.
                case ControlMessageId.EnterLoaderAck when ControlFrame.TryDecode<EnterLoaderAck>(frame, out _):
                    _owner._logger.LogInformation("Pod {Serial} session {SessionId}: entering its loader", _owner.Serial, _id);
                    _owner._inbox.Post(new PodLoaderAcknowledged(_owner.Serial, _id));
                    return;

                case ControlMessageId.VolumeChanged or ControlMessageId.MuteToggled or ControlMessageId.ChangeStart
                    or ControlMessageId.ChangeEnd or ControlMessageId.ResyncRequest or ControlMessageId.EnterLoaderAck:
                    Report(PodSessionState.Warning, $"malformed {id} ({frame.Length} bytes)");
                    return;

                default:
                    Report(PodSessionState.Warning, $"unexpected message {id} from Pod");
                    return;
            }
        }

        private void HandleHandshake(ReadOnlySpan<byte> frame)
        {
            if (!ControlFrame.TryReadHandshakeVersion(frame, out var version))
            {
                Report(PodSessionState.Warning, $"malformed Handshake ({frame.Length} bytes)");
                return;
            }

            // The version prefix read: this session has its Handshake, so the docs/service/16-pod-protocol.md §16.2 pre-handshake drop lifts from here —
            // including for an incompatible Pod, whose own later frames are then answered by the dispatcher as usual.
            _handshakeSeen = true;

            // docs/root/05-interoperability.md §5.6: the single isolated compatibility policy step. The version prefix is pinned (docs/service/16-pod-protocol.md §16.2), so a Pod of
            // any other version can always be told which version this Service expects, whatever the rest of its layout.
            if (!PodCompatibilityPolicy.IsCompatible(version))
            {
                _compatible = false;
                _handshakeTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
                Enqueue(new HandshakeRejected { ExpectedProtocolVersion = ProtocolInfo.Version });

                // Handshake is pinned (docs/service/16-pod-protocol.md §16.2): its firmware version sits at the same offset at every protocol version,
                // so it is readable here even though the rest of this Pod's protocol is not. A firmware update needs
                // it — it is what tells a Pod that can be put into its loader from one that needs the button (docs/service/23-pod-firmware-update.md §23.4).
                FirmwareVersion? firmware = frame.Length >= 6 ? new FirmwareVersion(frame[3], frame[4], frame[5]) : null;
                // The build type follows at a fixed offset too (protocol v4 on); a Pod older than that has none, and none is Release
                // (docs/root/05-interoperability.md §5.7) — what an update offer for it then follows.
                var buildType = PodBuildTypes.FromWire(frame.Length >= 7 ? frame[6] : null);
                Report(PodSessionState.Incompatible, $"protocol v{version}, expected v{ProtocolInfo.Version}", version, firmware, buildType);
                return;
            }

            if (!ControlFrame.TryDecode<Handshake>(frame, out var handshake))
            {
                Report(PodSessionState.Warning, $"malformed Handshake for protocol v{version} ({frame.Length} bytes)");
                return;
            }

            // A Handshake after a timeout Warning still completes the session: a slow Pod recovers rather than lingering.
            _compatible = true;
            _handshakeTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            Report(PodSessionState.Compatible, null, version, handshake.FirmwareVersion, PodBuildTypes.FromWire((byte)handshake.BuildType));
        }

        private void OnHandshakeTimeout()
        {
            lock (_reportGate)
            {
                if (_state != PodSessionState.Handshaking || _disposing)
                {
                    return;
                }
            }

            Report(PodSessionState.Warning, $"no Handshake within {Transport.HandshakeTimeout}");
        }

        private void Forward(PodInput input)
        {
            if (!_compatible)
            {
                _owner._logger.LogDebug("Pod {Serial} session {SessionId}: {Kind} before a compatible Handshake ignored", _owner.Serial, _id, input.Kind);
                return;
            }

            Volatile.Read(ref _owner._sink)?.OnPodInput(input);
        }

        private void Report(PodSessionState state, string? detail, ushort? protocolVersion = null, FirmwareVersion? firmwareVersion = null,
            PodBuildType? buildType = null)
        {
            // Called from the read loop and from the handshake timer callback.
            lock (_reportGate)
            {
                if (state == _state && detail is null && protocolVersion is null)
                {
                    return;
                }

                _state = state;
                if (protocolVersion is not null)
                {
                    _protocolVersion = protocolVersion;
                    _firmwareVersion = firmwareVersion;
                    _buildType = buildType;
                }

                if (detail is not null)
                {
                    var level = state is PodSessionState.Warning or PodSessionState.Incompatible ? LogLevel.Warning : LogLevel.Information;
                    _owner._logger.Log(level, "Pod {Serial} session {SessionId}: {State} — {Detail}", _owner.Serial, _id, state, detail);
                }

                var isLive = _compatible && state is PodSessionState.Compatible or PodSessionState.Warning;
                _owner._inbox.Post(new PodSessionChanged(_owner.Serial, _id, state, isLive, _protocolVersion, _firmwareVersion, _buildType, detail));
            }
        }

        private async Task WriteLoopAsync()
        {
            var ct = _cts.Token;
            try
            {
                await foreach (var frame in _outbound.Reader.ReadAllAsync(ct))
                {
                    try
                    {
                        await Transport.WriteFrameAsync(frame.Buffer.AsMemory(0, frame.Length), ct);
                    }
                    finally
                    {
                        ArrayPool<byte>.Shared.Return(frame.Buffer);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                // A write failure means the transport is gone; the read loop observes the same closure.
                _outbound.Writer.TryComplete();
                _owner._logger.LogDebug(ex, "Pod {Serial} session {SessionId} writer stopped", _owner.Serial, _id);
            }
            finally
            {
                while (_outbound.Reader.TryRead(out var abandoned))
                {
                    ArrayPool<byte>.Shared.Return(abandoned.Buffer);
                }
            }
        }

        private readonly record struct OutboundFrame(byte[] Buffer, int Length);
    }
}

/// <summary>The single isolated compatibility policy step (docs/root/05-interoperability.md §5.6). Today: exact match only.</summary>
public static class PodCompatibilityPolicy
{
    public static bool IsCompatible(ushort podProtocolVersion) => podProtocolVersion == ProtocolInfo.Version;
}
