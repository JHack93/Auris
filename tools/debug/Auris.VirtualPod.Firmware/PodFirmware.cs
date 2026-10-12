using Auris.VirtualPod.Firmware.Board;
using Auris.VirtualPod.Firmware.Core0;
using Auris.VirtualPod.Firmware.Core1;
using Auris.VirtualPod.Firmware.Ipc;

namespace Auris.VirtualPod.Firmware;

/// <summary>
/// One emulated Auris Pod, as src/Auris.Pod/src/main.c composes it: settings loaded before anything else, the rings and
/// the mirror, Core 1's loop, the control link and the Bulk transfers. Threadless — the members are grouped by the core that owns them, and a
/// runtime calls each group from that core's thread only (one thread per core, docs/service/09-debug-bridge.md §9.2).
/// Tests call them from one thread, in any interleaving they want to pin.
/// </summary>
public sealed class PodFirmware
{
    public PodFirmware(PodIdentityInfo identity, IUsbPort port, IPodFlash flash, IPodChip chip, IPodClock clock, IPodTrace? trace = null)
    {
        Identity = identity;
        Clock = clock;
        Trace = trace ?? NullPodTrace.Instance;

        Settings = new PodSettings(flash);
        Intents = new EventRing<IntentEvent>();
        Injections = new EventRing<InjectEvent>();
        RenderMailbox = new Mailbox<RenderState>(RenderState.Zero);
        DiagMailbox = new Mailbox<DiagState>(new DiagState { RingCapacity = Intents.Capacity });
        DiagControl = new DiagControl();
        ScreenMailbox = new Mailbox<ScreenModel>(new ScreenModel { Settings = Settings.Values });

        Tunables = new Tunables();
        var input = new InputTunables();
        TunableSet = new TunableSet(Tunables, input);
        State = new PodState(RenderMailbox);
        Link = new Link(port, clock, DiagControl);
        Bulk = new BulkTransfer(State, Link, Tunables, TunableSet, clock, Trace);
        ControlLink = new ControlLink(State, Link, Tunables, identity, clock, chip, Intents, Injections, DiagMailbox, DiagControl, Trace, Bulk);
        Core1 = new Core1Loop(RenderMailbox, Intents, Injections, ScreenMailbox, Settings, input, identity.DevTools, DiagControl, Trace);

        // main.c: so Core 1 has a first snapshot even before any Service traffic arrives.
        State.Publish();
    }

    public PodIdentityInfo Identity { get; }
    public IPodClock Clock { get; }
    public IPodTrace Trace { get; }

    // Shared between the cores, each through its own discipline.
    public PodSettings Settings { get; }
    public EventRing<IntentEvent> Intents { get; }
    public EventRing<InjectEvent> Injections { get; }
    public Mailbox<RenderState> RenderMailbox { get; }
    public Mailbox<DiagState> DiagMailbox { get; }
    public DiagControl DiagControl { get; }
    public Mailbox<ScreenModel> ScreenMailbox { get; }

    // Core 0.
    public Tunables Tunables { get; }
    public TunableSet TunableSet { get; }
    public PodState State { get; }
    public Link Link { get; }
    public BulkTransfer Bulk { get; }
    public ControlLink ControlLink { get; }

    // Core 1.
    public Core1Loop Core1 { get; }

    /// <summary>Core 0: one completed Interrupt OUT transfer, inside <c>tud_task</c>.</summary>
    public void OnControlTransfer(ReadOnlySpan<byte> data) => ControlLink.OnControlTransfer(data);

    /// <summary>Core 0: the host took the IN transfer in flight.</summary>
    public void OnInTransferComplete()
    {
        Link.OnInTransferComplete();
        ControlLink.OnTxDelivered();
    }

    /// <summary>Core 0: one completed Bulk OUT transfer (one packet), inside <c>tud_task</c>.</summary>
    public void OnDataTransfer(ReadOnlySpan<byte> data) => Bulk.OnPacket(data);

    /// <summary>Core 0: the host read the Bulk IN packet in flight.</summary>
    public void OnDataInTransferComplete()
    {
        Link.OnDataInTransferComplete();
        Bulk.OnPacketRead();
    }

    /// <summary>Core 0: the rest of main.c's loop body after <c>tud_task</c>.</summary>
    public void Core0Poll()
    {
        ControlLink.Poll();
        Settings.ServiceCommitRequest();
    }

    /// <summary>Core 1: one loop iteration.</summary>
    public void Core1Tick() => Core1.Tick(Clock.NowMs);
}
