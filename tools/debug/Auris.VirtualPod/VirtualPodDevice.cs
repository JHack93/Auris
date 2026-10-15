using System.Collections.Concurrent;
using System.IO.Pipes;
using Auris.Contracts.DebugBridge;
using Auris.Contracts.Protocol;
using Auris.VirtualPod.Firmware;
using Auris.VirtualPod.Firmware.Board;
using Auris.VirtualPod.Firmware.Core1;
using Auris.VirtualPod.Firmware.Ipc;

namespace Auris.VirtualPod;

public enum PodPower
{
    Off,
    Running,

    /// <summary>Rebooted into the boot ROM's loader after <c>EnterLoader</c>; the loader itself is not emulated.</summary>
    Loader,
}

/// <summary>What the emulated USB cable and host controller are doing, as the device would observe it.</summary>
public sealed record BusState(
    PodPower Power,
    bool Enabled,
    bool Mounted,
    bool Suspended,
    bool HoldTx,
    bool ServiceConnected,
    bool TransferInFlight,
    bool HoldData,
    bool DataConnected,
    bool DataInFlight);

/// <summary>
/// One emulated Auris Pod with its board around it (docs/service/09-debug-bridge.md §9.2): the firmware's two cores on two
/// threads, and a USB bus whose host side is Auris Service's debug pipe.
///
/// The bus keeps USB's semantics rather than the pipe's. A Service that dies breaks the pipe but not the bus: the device
/// stays mounted, a frame in flight stays in flight (no host read, no IN token), and the next Service's connection
/// receives it first — the orphan frame of docs/service/16-pod-protocol.md §16.2. Only a re-enumeration (power, enable)
/// raises a new mount. Everything that touches the firmware runs on Core 0's thread, as TinyUSB's callbacks do.
/// </summary>
public sealed class VirtualPodDevice : IUsbPort, IPodChip, IAsyncDisposable
{
    private static readonly TimeSpan ConnectAttempt = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan DataConnectAttempt = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan Nudge = TimeSpan.FromMilliseconds(500); // the watchdog nudge alarm (docs/pod/03-multicore.md §3.4)

    private readonly PodIdentity _usbIdentity;
    private readonly string _commandPipe;
    private readonly IPodFlash _flash;
    private readonly TraceHub _trace;
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly Lock _powerGate = new();

    private Session? _session;

    // Bus state. Written on Core 0's thread (or before the cores start), read anywhere.
    private volatile bool _enabled = true;
    private volatile bool _mounted;
    private volatile bool _mountPending;
    private volatile bool _suspended;
    private volatile bool _holdTx;
    private volatile bool _connected;
    private volatile byte[]? _inflight;
    private bool _writing;

    // The Data channel: one Bulk IN packet in flight, written to the data pipe when it is connected and read.
    private volatile bool _holdData;
    private volatile byte[]? _dataInflight;
    private bool _dataWriting;

    public VirtualPodDevice(PodIdentityInfo identity, PodIdentity usbIdentity, string commandPipe, IPodFlash flash, TraceHub trace)
    {
        Identity = identity;
        _usbIdentity = usbIdentity;
        _commandPipe = commandPipe;
        _flash = flash;
        _trace = trace;
    }

    public PodIdentityInfo Identity { get; }

    public PodPower Power { get; private set; }

    /// <summary>The running firmware; null while powered off or in the loader.</summary>
    public PodFirmware? Firmware => _session?.Firmware;

    /// <summary>Anything observable changed: a mirror publish, a screen publish, the bus. Fires on any thread.</summary>
    public event Action? Changed;

    public BusState Bus => new(
        Power, _enabled, _mounted, _suspended, _holdTx, _connected, _inflight is not null,
        _holdData, _session?.DataConnected ?? false, _dataInflight is not null);

    /// <summary>The time base touch samples are stamped with: the running firmware's clock.</summary>
    public long NowMs => _session?.Firmware.Clock.NowMs ?? 0;

    // ---------------------------------------------------------------- power

    public void PowerOn()
    {
        lock (_powerGate)
        {
            if (Power == PodPower.Running)
            {
                return;
            }

            _mounted = false;
            _suspended = false;
            _connected = false;
            _inflight = null;
            _writing = false;
            _dataInflight = null;
            _dataWriting = false;
            _mountPending = true;
            _enabled = true;

            var firmware = new PodFirmware(Identity, this, _flash, this, new SystemPodClock(), _trace);
            _session = new Session(this, firmware);
            Power = PodPower.Running;
            _trace.Write(TraceSource.Bus, "power", $"on: firmware {Identity.FirmwareVersion} {Identity.BuildType}, protocol {Identity.ProtocolVersion}");
            _session.Start();
        }

        Changed?.Invoke();
    }

    public async Task PowerOffAsync(PodPower to = PodPower.Off)
    {
        Session? session;
        lock (_powerGate)
        {
            session = _session;
            _session = null;
            if (session is null && Power == to)
            {
                return;
            }

            Power = to;
            _mounted = false;
            _connected = false;
            _inflight = null;
            _dataInflight = null;
        }

        if (session is not null)
        {
            await session.StopAsync();
        }

        _trace.Write(TraceSource.Bus, "power", to == PodPower.Loader ? "rebooted into the loader (not emulated): off the debug pipe" : "off");
        Changed?.Invoke();
    }

    public async Task PowerCycleAsync()
    {
        await PowerOffAsync();
        PowerOn();
    }

    // Called on Core 0's thread, which the stop joins, so it is handed off rather than awaited here.
    void IPodChip.RebootToLoader() => _ = Task.Run(() => PowerOffAsync(PodPower.Loader));

    public ValueTask DisposeAsync() => new(PowerOffAsync());

    // ---------------------------------------------------------------- touch and Core 1

    /// <summary>Queues a touch sample for Core 1 (the FT6146 interrupt) and wakes it.</summary>
    public void Touch(TouchSample sample)
    {
        var session = RunningSession();
        session.Firmware.Core1.QueueTouch(sample);
        session.WakeCore1();
    }

    /// <summary>Runs an action on Core 1 at its next tick: the settings panel's semantic actions, input tunables.</summary>
    public void PostCore1(Action<PodFirmware> action)
    {
        var session = RunningSession();
        session.Firmware.Core1.Post(() => action(session.Firmware));
        session.WakeCore1();
    }

    /// <summary>Runs on Core 0 at its next wake: protocol tunables, barriers.</summary>
    public void PostCore0(Action<PodFirmware> action) => OnCore0(s => action(s.Firmware));

    private Session RunningSession() => _session ?? throw new InvalidOperationException($"the Pod is {Power.ToString().ToLowerInvariant()}");

    // ---------------------------------------------------------------- bus events (run on Core 0)

    /// <summary>Device Manager's disable: Windows suspends the bus, and the handle goes away (measured 2026-10-01, docs/pod/02-usb-transport.md §2.7).</summary>
    public void Disable() => OnCore0(s =>
    {
        _enabled = false;
        _suspended = true;
        s.Firmware.ControlLink.OnSuspend();
        s.Disconnect();
    });

    /// <summary>Re-enabled: a new mount with no resume between, and a new session (docs/pod/02-usb-transport.md §2.7).</summary>
    public void Enable() => OnCore0(s =>
    {
        _enabled = true;
        _mountPending = true;
        s.SignalEnabled();
    });

    /// <summary>The PC goes to sleep: suspend, same session.</summary>
    public void Suspend() => OnCore0(s =>
    {
        _suspended = true;
        s.Firmware.ControlLink.OnSuspend();
    });

    public void Resume() => OnCore0(s =>
    {
        _suspended = false;
        s.Firmware.ControlLink.OnResume();
        TryWriteInflight(s);
        TryWriteDataInflight(s);
    });

    /// <summary>The host stops (or resumes) reading the Control IN endpoint: no IN tokens, so nothing completes.</summary>
    public void HoldTx(bool hold) => OnCore0(s =>
    {
        _holdTx = hold;
        TryWriteInflight(s);
    });

    /// <summary>The same for the Bulk IN endpoint: a reply's packet stays in flight and the send timeout runs.</summary>
    public void HoldData(bool hold) => OnCore0(s =>
    {
        _holdData = hold;
        TryWriteDataInflight(s);
    });

    private void OnCore0(Action<Session> action)
    {
        var session = RunningSession();
        session.Post(() =>
        {
            action(session);
            Changed?.Invoke();
        });
    }

    // ---------------------------------------------------------------- IUsbPort (called on Core 0)

    bool IUsbPort.Ready => _mounted && !_suspended;

    void IUsbPort.StartInTransfer(byte[] frame)
    {
        _inflight = frame;
        if (_session is { } session)
        {
            TryWriteInflight(session);
        }
    }

    private void TryWriteInflight(Session session)
    {
        if (_inflight is not { } frame || _writing || !_connected || _holdTx || _suspended)
        {
            return;
        }

        _writing = true;
        _ = WriteAsync(session, frame);
    }

    private async Task WriteAsync(Session session, byte[] frame)
    {
        var delivered = await session.TryWriteAsync(frame);
        session.Post(() =>
        {
            _writing = false;
            if (!delivered || !ReferenceEquals(_inflight, frame))
            {
                return; // the host never took it: it stays in flight, and the stall clock runs
            }

            _inflight = null;
            _trace.Write(TraceSource.Bus, "tx", ControlFrameFormatter.Describe(frame));
            session.Firmware.OnInTransferComplete();
        });
    }

    void IUsbPort.StartDataInTransfer(byte[] packet)
    {
        _dataInflight = packet;
        if (_session is { } session)
        {
            TryWriteDataInflight(session);
        }
    }

    private void TryWriteDataInflight(Session session)
    {
        if (_dataInflight is not { } packet || _dataWriting || !session.DataConnected || _holdData || _suspended)
        {
            return;
        }

        _dataWriting = true;
        _ = WriteDataAsync(session, packet);
    }

    private async Task WriteDataAsync(Session session, byte[] packet)
    {
        var delivered = await session.TryWriteDataAsync(packet);
        session.Post(() =>
        {
            _dataWriting = false;
            if (!delivered || !ReferenceEquals(_dataInflight, packet))
            {
                return; // no host read: it stays in flight, and the send timeout runs
            }

            _dataInflight = null;
            _trace.Write(TraceSource.Bus, "data-tx", $"{packet.Length} bytes {Convert.ToHexString(packet)}");
            session.Firmware.OnDataInTransferComplete();
        });
    }

    /// <summary>Bytes straight onto the pipe, bypassing the firmware: a bus analyser's injection, for malformed input.</summary>
    public async Task SendRawAsync(byte[] bytes)
    {
        var session = RunningSession();
        if (!await session.TryWriteAsync(bytes))
        {
            throw new InvalidOperationException("Service is not connected");
        }

        _trace.Write(TraceSource.Bus, "tx-raw", ControlFrameFormatter.Describe(bytes));
    }

    // ---------------------------------------------------------------- one power-on

    /// <summary>Everything that lives from one power-on to the next power-off: the firmware, its two cores, the host link.</summary>
    private sealed class Session(VirtualPodDevice device, PodFirmware firmware)
    {
        private readonly BlockingCollection<Action> _core0Queue = new();
        private readonly AutoResetEvent _core1Wake = new(false);
        private readonly CancellationTokenSource _stop = new();
        private readonly SemaphoreSlim _enabledSignal = new(0);
        private Thread? _core0;
        private Thread? _core1;
        private Task? _hostLink;
        private NamedPipeClientStream? _pipe;
        private ScreenModel? _lastScreen;

        public PodFirmware Firmware { get; } = firmware;

        public void Start()
        {
            Firmware.Intents.Doorbell += WakeCore0;
            Firmware.Settings.CommitRequested += WakeCore0;
            Firmware.DiagControl.Signalled += WakeCore0;
            Firmware.RenderMailbox.Published += OnMirror;
            Firmware.ScreenMailbox.Published += OnScreen;
            Firmware.DiagMailbox.Published += _ => device.Changed?.Invoke();
            Firmware.Settings.Committed += v => device._trace.Write(TraceSource.Core0, "flash", $"settings committed: {v}");

            // Core 1 first, per the boot order of docs/pod/03-multicore.md §3.4.
            _core1 = new Thread(Core1Main) { IsBackground = true, Name = $"{device.Identity.Serial} core1" };
            _core0 = new Thread(Core0Main) { IsBackground = true, Name = $"{device.Identity.Serial} core0" };
            _core1.Start();
            _core0.Start();
            _hostLink = Task.Run(HostLinkAsync);
        }

        public async Task StopAsync()
        {
            await _stop.CancelAsync();
            _enabledSignal.Release();
            _core1Wake.Set();
            Disconnect();

            if (_hostLink is not null)
            {
                await _hostLink.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }

            foreach (var core in new[] { _core0, _core1 })
            {
                if (core is not null && core != Thread.CurrentThread)
                {
                    core.Join();
                }
            }
        }

        public void Post(Action action)
        {
            if (!_stop.IsCancellationRequested)
            {
                _core0Queue.Add(action);
            }
        }

        public void WakeCore1() => _core1Wake.Set();

        public void SignalEnabled() => _enabledSignal.Release();

        private void WakeCore0() => Post(static () => { });

        private void OnMirror(RenderState s)
        {
            device._trace.Write(TraceSource.Core0, "mirror",
                $"link={s.LinkState} sync={s.SyncState} flags={(s.FlagsKnown ? s.Flags.ToString() : "unknown")} vol={s.Volume} muted={s.Muted} seq={s.ConfirmSeq}"
                + (s.BusSuspended ? " suspended" : "") + (s.AudioIdentityKnown ? $" audio={s.AudioFlow}:\"{s.AudioAlias}\"" : "")
                + (s.PodName.Length > 0 ? $" name=\"{s.PodName}\"" : ""));
            _core1Wake.Set();
            device.Changed?.Invoke();
        }

        private void OnScreen(ScreenModel m)
        {
            var last = _lastScreen;
            _lastScreen = m;
            if (last is null || last.View != m.View || last.VolumePercent != m.VolumePercent || last.Muted != m.Muted
                || last.Panel != m.Panel || last.Page != m.Page || last.Settings != m.Settings || last.Dimmed != m.Dimmed
                || last.Dark != m.Dark)
            {
                device._trace.Write(TraceSource.Core1, "screen",
                    $"view={m.View} vol={m.VolumePercent}% muted={m.Muted} panel={m.Panel}" + (m.Page != PanelPage.None ? $"/{m.Page}" : "")
                    + (m.Dimmed ? " dimmed" : "") + (m.Dark ? " dark" : ""));
            }

            device.Changed?.Invoke();
        }

        // Core 0: sleep until the USB "IRQ", the intent ring's doorbell or the 500 ms nudge, then tud_task + poll.
        private void Core0Main()
        {
            var token = _stop.Token;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (_core0Queue.TryTake(out var first, (int)Nudge.TotalMilliseconds, token))
                    {
                        first();
                        while (_core0Queue.TryTake(out var next))
                        {
                            next();
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                if (!token.IsCancellationRequested)
                {
                    Firmware.Core0Poll();
                }
            }
        }

        // Core 1: LVGL's loop, ticking at input_tunables' tick_ms, woken early by touch and by a new mirror.
        private void Core1Main()
        {
            var token = _stop.Token;
            while (!token.IsCancellationRequested)
            {
                Firmware.Core1Tick();
                _core1Wake.WaitOne(Firmware.Core1.Input.TickMs);
            }
        }

        // The host side: Service's debug pipe, connected while the device is enabled and a Service is listening.
        private async Task HostLinkAsync()
        {
            var token = _stop.Token;
            var pipeName = DebugBridgeProtocol.PipeNameFor(device._commandPipe);
            var waitingLogged = false;

            while (!token.IsCancellationRequested)
            {
                if (!device._enabled)
                {
                    await _enabledSignal.WaitAsync(CancellationToken.None);
                    continue;
                }

                var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                NamedPipeClientStream? dataPipe = null;
                try
                {
                    await pipe.ConnectAsync((int)ConnectAttempt.TotalMilliseconds, token);
                    pipe.ReadMode = PipeTransmissionMode.Message;

                    // The data pipe before the control preamble: the preamble is what makes Service see the Pod and send
                    // its HandshakeRequest, and by then the Data channel must already be there to carry the transfer. The
                    // preamble says so, since Service accepts the two pipes independently and waits for this one.
                    dataPipe = await TryConnectDataAsync(token);
                    await pipe.WriteAsync(DebugBridgeProtocol.EncodePreamble(device._usbIdentity, withDataPipe: dataPipe is not null), token);
                }
                catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException or OperationCanceledException)
                {
                    await pipe.DisposeAsync();
                    if (dataPipe is not null)
                    {
                        await dataPipe.DisposeAsync();
                    }

                    if (!waitingLogged && !token.IsCancellationRequested)
                    {
                        device._trace.Write(TraceSource.Bus, "host", $"waiting for \\\\.\\pipe\\{pipeName}");
                        waitingLogged = true;
                    }

                    continue;
                }

                waitingLogged = false;
                _pipe = pipe;
                Post(() =>
                {
                    device._connected = true;
                    device._trace.Write(TraceSource.Bus, "host", "Service connected");
                    if (device._mountPending)
                    {
                        // A (re-)enumeration: the bus reset clears the transport, then the mount callback runs.
                        device._mountPending = false;
                        device._mounted = true;
                        device._suspended = false;
                        device._inflight = null;
                        device._writing = false;
                        device._dataInflight = null;
                        device._dataWriting = false;
                        Firmware.Link.ResetTransport();
                        device._trace.Write(TraceSource.Bus, "usb", "mounted");
                        Firmware.ControlLink.OnMount();
                    }

                    device.TryWriteInflight(this);
                    device.Changed?.Invoke();
                });

                // The Data channel lives as long as this connection: the same Service, on its parallel pipe.
                using var dataStop = CancellationTokenSource.CreateLinkedTokenSource(token);
                var dataLink = dataPipe is null ? Task.CompletedTask : DataLinkAsync(dataPipe, dataStop.Token);

                await ReadLoopAsync(pipe, token);

                await dataStop.CancelAsync();
                await dataLink.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                _pipe = null;
                await pipe.DisposeAsync();
                Post(() =>
                {
                    device._connected = false;
                    device._trace.Write(TraceSource.Bus, "host", device._enabled ? "Service gone (the device stays mounted)" : "handle closed (device disabled)");
                    device.Changed?.Invoke();
                });
            }
        }

        private async Task ReadLoopAsync(NamedPipeClientStream pipe, CancellationToken token)
        {
            var buffer = new byte[ProtocolInfo.MaxFrameSize + 1];
            try
            {
                while (!token.IsCancellationRequested)
                {
                    var read = await pipe.ReadAsync(buffer, token);
                    if (read == 0)
                    {
                        if (!pipe.IsConnected)
                        {
                            return;
                        }

                        continue;
                    }

                    var transfer = buffer.AsSpan(0, read).ToArray();
                    while (!pipe.IsMessageComplete && await pipe.ReadAsync(buffer, token) > 0)
                    {
                        // Longer than a USB transfer can be: the endpoint would have truncated it.
                    }

                    Post(() =>
                    {
                        device._trace.Write(TraceSource.Bus, "rx", ControlFrameFormatter.Describe(transfer));
                        if (!device._suspended)
                        {
                            Firmware.OnControlTransfer(transfer);
                        }
                    });
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
            {
            }
        }

        public void Disconnect()
        {
            try
            {
                _pipe?.Dispose();
                _dataPipe?.Dispose();
            }
            catch (IOException)
            {
            }
        }

        // ---------------------------------------------------------------- the Data channel's pipe

        private NamedPipeClientStream? _dataPipe;

        public bool DataConnected => _dataPipe is not null;

        /// <summary>
        /// The data pipe, with its preamble written, or null when the host has none (a test bench, an older Service): that
        /// host simply never reads the Bulk IN endpoint, as a host with no read pending would not. A short attempt, since a
        /// Service that has one has had it since it started.
        /// </summary>
        private async Task<NamedPipeClientStream?> TryConnectDataAsync(CancellationToken token)
        {
            var pipe = new NamedPipeClientStream(".", DebugBridgeProtocol.DataPipeNameFor(device._commandPipe), PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync((int)DataConnectAttempt.TotalMilliseconds, token);
                pipe.ReadMode = PipeTransmissionMode.Message;
                await pipe.WriteAsync(DebugBridgeProtocol.EncodePreamble(device._usbIdentity), token);
                return pipe;
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
            {
                await pipe.DisposeAsync();
                device._trace.Write(TraceSource.Bus, "host", "no data pipe: the Bulk channel is not read");
                return null;
            }
        }

        /// <summary>Reads the data pipe for as long as the control connection lasts.</summary>
        private async Task DataLinkAsync(NamedPipeClientStream pipe, CancellationToken token)
        {
            _dataPipe = pipe;
            Post(() =>
            {
                device._trace.Write(TraceSource.Bus, "host", "data pipe connected");
                device.TryWriteDataInflight(this);
                device.Changed?.Invoke();
            });

            await DataReadLoopAsync(pipe, token);

            _dataPipe = null;
            await pipe.DisposeAsync();
            Post(() =>
            {
                device._trace.Write(TraceSource.Bus, "host", "data pipe gone");
                device.Changed?.Invoke();
            });
        }

        private async Task DataReadLoopAsync(NamedPipeClientStream pipe, CancellationToken token)
        {
            var buffer = new byte[BulkProtocolInfo.PacketSize + 1];
            try
            {
                while (!token.IsCancellationRequested)
                {
                    var read = await pipe.ReadAsync(buffer, token);
                    if (read == 0)
                    {
                        if (!pipe.IsConnected)
                        {
                            return;
                        }

                        continue;
                    }

                    // One message is one Bulk packet: anything past 64 bytes would not have fitted one.
                    var packet = buffer.AsSpan(0, Math.Min(read, BulkProtocolInfo.PacketSize)).ToArray();
                    while (!pipe.IsMessageComplete && await pipe.ReadAsync(buffer, token) > 0)
                    {
                    }

                    Post(() =>
                    {
                        device._trace.Write(TraceSource.Bus, "data-rx", $"{packet.Length} bytes {Convert.ToHexString(packet)}");
                        if (!device._suspended)
                        {
                            Firmware.OnDataTransfer(packet);
                        }
                    });
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
            {
            }
        }

        public async Task<bool> TryWriteDataAsync(byte[] packet)
        {
            var pipe = _dataPipe;
            if (pipe is null)
            {
                return false;
            }

            try
            {
                await pipe.WriteAsync(packet);
                return true;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                return false;
            }
        }

        public async Task<bool> TryWriteAsync(byte[] bytes)
        {
            var pipe = _pipe;
            if (pipe is null)
            {
                return false;
            }

            await device._writeGate.WaitAsync();
            try
            {
                await pipe.WriteAsync(bytes);
                return true;
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                return false;
            }
            finally
            {
                device._writeGate.Release();
            }
        }
    }
}
