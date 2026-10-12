using Auris.Contracts.Protocol;
using Auris.VirtualPod.Firmware;
using Auris.VirtualPod.Firmware.Board;
using Auris.VirtualPod.Firmware.Core1;
using Auris.VirtualPod.Firmware.Ipc;

namespace Auris.VirtualPod.Tests;

/// <summary>
/// The emulated firmware on one thread, with a hand-driven clock and bus: the host completes transfers only when told to,
/// so delivery, stalls and ordering are exact. <see cref="Run"/> plays the two cores the way the runtime does, until
/// nothing moves.
/// </summary>
internal sealed class FirmwareHarness : IUsbPort, IPodClock, IPodChip
{
    private readonly Queue<byte[]> _inflight = new();

    public FirmwareHarness(PodBuildType build = PodBuildType.DevRelease, RamPodFlash? flash = null)
    {
        Flash = flash ?? new RamPodFlash();
        Firmware = new PodFirmware(
            new PodIdentityInfo("TEST-1", ProtocolInfo.Version, new FirmwareVersion(0, 8, 0), build), this, Flash, this, this);
        Firmware.Link.Transmitting += f => Transmitted.Add(f);
    }

    public PodFirmware Firmware { get; }

    public RamPodFlash Flash { get; }

    public long NowMs { get; set; }

    /// <summary>Mounted and awake (<c>tud_ready</c>).</summary>
    public bool Ready { get; set; } = true;

    /// <summary>Whether the host reads IN transfers as soon as they start.</summary>
    public bool HostReading { get; set; } = true;

    /// <summary>Every frame handed to the endpoint, in order — what Service would read, once delivered.</summary>
    public List<byte[]> Transmitted { get; } = [];

    public bool RebootedToLoader { get; private set; }

    public ScreenModel Screen => Firmware.ScreenMailbox.Read();

    public RenderState Mirror => Firmware.RenderMailbox.Read();

    public DiagState Diag => Firmware.DiagMailbox.Read();

    public void StartInTransfer(byte[] frame) => _inflight.Enqueue(frame);

    // ---------------------------------------------------------------- the Data channel

    private readonly Queue<byte[]> _dataInflight = new();

    /// <summary>Whether the host reads Bulk IN packets as soon as they start.</summary>
    public bool HostReadingData { get; set; } = true;

    /// <summary>Every Bulk IN packet the host has read, in order.</summary>
    public List<byte[]> DataReceived { get; } = [];

    public void StartDataInTransfer(byte[] packet) => _dataInflight.Enqueue(packet);

    /// <summary>Service → Pod on the Data channel: <paramref name="transfer"/> cut into 64-byte packets, each followed by a run.</summary>
    public void ReceiveData(byte[] transfer)
    {
        for (var o = 0; o < transfer.Length; o += BulkProtocolInfo.PacketSize)
        {
            Firmware.OnDataTransfer(transfer.AsSpan(o, Math.Min(BulkProtocolInfo.PacketSize, transfer.Length - o)));
            Run();
        }
    }

    /// <summary>The Bulk IN packets read since the last call, joined: one reply, if it has all arrived.</summary>
    public byte[] TakeDataReceived()
    {
        var joined = DataReceived.SelectMany(p => p).ToArray();
        DataReceived.Clear();
        return joined;
    }

    public void RebootToLoader() => RebootedToLoader = true;

    /// <summary>Service → Pod: one transfer, then both cores run.</summary>
    public void Receive<T>(T message)
        where T : unmanaged, IControlMessage
    {
        Firmware.OnControlTransfer(ControlFrame.Encode(in message));
        Run();
    }

    public void ReceiveRaw(params byte[] transfer)
    {
        Firmware.OnControlTransfer(transfer);
        Run();
    }

    /// <summary>Lets time pass, then runs both cores (Core 0's nudge wakes it at least every 500 ms).</summary>
    public void Advance(long ms)
    {
        NowMs += ms;
        Run();
    }

    /// <summary>Alternates Core 1 ticks, deliveries and Core 0 polls until nothing more happens.</summary>
    public void Run()
    {
        for (var i = 0; i < 20; i++)
        {
            Firmware.Core1Tick();
            Deliver();
            Firmware.Core0Poll();
            Deliver();
        }
    }

    public void Touch(int x, int y, bool pressed)
    {
        Firmware.Core1.QueueTouch(new TouchSample(x, y, pressed, NowMs));
        Run();
    }

    public void Tap(int x, int y)
    {
        Touch(x, y, true);
        NowMs += 60;
        Touch(x, y, false);
    }

    public void TapMute() => Tap(PanelGeometry.Center, PanelGeometry.Center);

    public void PressArc(int percent)
    {
        var (x, y) = PanelGeometry.ArcPoint(percent);
        Touch(x, y, true);
    }

    public void ReleaseAt(int x, int y) => Touch(x, y, false);

    /// <summary>The ids of everything transmitted since the last call.</summary>
    public List<string> TakeSent()
    {
        var sent = Transmitted.Select(f => ControlFrameFormatter.Describe(f)).ToList();
        Transmitted.Clear();
        return sent;
    }

    /// <summary>Handshake, then a StateSync — the shape of a Pod Service has just paired and confirmed.</summary>
    public void BecomeLive(ushort volume = 5000, bool muted = false, StateSyncFlags flags = StateSyncFlags.Paired | StateSyncFlags.AudioAvailable)
    {
        Receive(new HandshakeRequest());
        Receive(new StateSync { Volume = volume, Muted = muted ? (byte)1 : (byte)0, Flags = flags });
        TakeSent();
    }

    private void Deliver()
    {
        while (HostReading && _inflight.Count > 0)
        {
            _inflight.Dequeue();
            Firmware.OnInTransferComplete();
        }

        while (HostReadingData && _dataInflight.Count > 0)
        {
            DataReceived.Add(_dataInflight.Dequeue());
            Firmware.OnDataInTransferComplete();
        }
    }
}
