using Auris.Contracts.Protocol;
using Auris.VirtualPod.Firmware.Ipc;

namespace Auris.VirtualPod.Firmware.Core0;

/// <summary>
/// src/Auris.Pod/src/pod_state.c: Core 0's mirror of what Service last confirmed — a read cache, never a source of truth
/// (root CLAUDE.md §4.2). Every change publishes a whole snapshot to Core 1's mailbox. There is deliberately no
/// volume/mute setter: those change only through a whole StateSync (docs/root/05-interoperability.md §5.1).
/// </summary>
public sealed class PodState(Mailbox<RenderState> mailbox)
{
    public ushort Volume { get; private set; }
    public bool Muted { get; private set; }
    public PodLinkState LinkState { get; private set; } = PodLinkState.WaitingHandshake;
    public PodSyncState SyncState { get; private set; } = PodSyncState.Confirmed;

    /// <summary>Starts at 1 so the first publish differs from the zeroed mailbox Core 1 reads before Core 0 has spoken.</summary>
    public uint ConfirmSeq { get; private set; } = 1;

    /// <summary>Bumped by <see cref="ApplySyncVolumeOnly"/>; starts at 0 like Core 1's copy.</summary>
    public uint VolumeSeq { get; private set; }

    /// <summary>Bumped by <see cref="ApplySyncMutedOnly"/>.</summary>
    public uint MutedSeq { get; private set; }

    public StateSyncFlags Flags { get; private set; }
    public bool FlagsKnown { get; private set; }
    public AudioNameFlow AudioFlow { get; private set; } = AudioNameFlow.Capture;
    public bool AudioIdentityKnown { get; private set; }
    public string AudioAlias { get; private set; } = "";
    public string PodName { get; private set; } = "";
    public bool BusSuspended { get; private set; }

    /// <summary>A Bulk transfer holds normal operation off (bulk_transfer.h).</summary>
    public bool TransferBusy { get; private set; }

    /// <summary>Which side a rejected handshake blames (<see cref="SetRejected"/>); false in every other link state.</summary>
    public bool PcOutdated { get; private set; }

    /// <summary><c>pod_state_is_controllable</c>: link up, told where we stand, and the answer was "paired, audio present".</summary>
    public bool IsControllable =>
        LinkState == PodLinkState.Active && FlagsKnown && !BusSuspended && !TransferBusy
        && (Flags & (StateSyncFlags.Paired | StateSyncFlags.AudioAvailable)) == (StateSyncFlags.Paired | StateSyncFlags.AudioAvailable);

    public void Publish() => mailbox.Publish(new RenderState
    {
        Volume = Volume,
        Muted = Muted,
        LinkState = LinkState,
        Flags = Flags,
        FlagsKnown = FlagsKnown,
        Controllable = IsControllable,
        BusSuspended = BusSuspended,
        TransferBusy = TransferBusy,
        PcOutdated = PcOutdated,
        SyncState = SyncState,
        ConfirmSeq = ConfirmSeq,
        VolumeSeq = VolumeSeq,
        MutedSeq = MutedSeq,
        AudioFlow = AudioFlow,
        AudioIdentityKnown = AudioIdentityKnown,
        AudioAlias = AudioAlias,
        PodName = PodName,
    });

    /// <summary>Every call is a session boundary, ACTIVE → ACTIVE included (hardware-confirmed 2026-09-19).</summary>
    public void SetLink(PodLinkState linkState)
    {
        EnterLink(linkState);
        Publish();
    }

    /// <summary><c>pod_state_set_rejected</c>: the Rejected boundary, carrying which side the expected version blames, in one publish.</summary>
    public void SetRejected(ushort expectedProtocolVersion, ushort ownProtocolVersion)
    {
        EnterLink(PodLinkState.Rejected);
        PcOutdated = expectedProtocolVersion < ownProtocolVersion;
        Publish();
    }

    private void EnterLink(PodLinkState linkState)
    {
        LinkState = linkState;
        Flags = 0;
        FlagsKnown = false;
        SyncState = PodSyncState.Confirmed;
        ClearAudioIdentity();
        PodName = "";
        TransferBusy = false;
        PcOutdated = false;
    }

    public void ApplyPodName(in PodNameText name)
    {
        PodName = PodNameText.ToString(in name);
        Publish();
    }

    /// <summary>Does not bump <see cref="ConfirmSeq"/>: an identity confirms nothing about volume or mute.</summary>
    public void ApplyAudioName(AudioNameFlow flow, in AudioAlias alias)
    {
        AudioFlow = flow;
        AudioAlias = Contracts.Protocol.AudioAlias.ToString(in alias);
        AudioIdentityKnown = true;
        Publish();
    }

    /// <summary>Mid-bracket: volume and mute would fight the gesture; the flags must land at once.</summary>
    public void ApplySyncFlagsOnly(StateSyncFlags flags)
    {
        Flags = flags;
        FlagsKnown = true;
        Publish();
    }

    /// <summary>
    /// Mid-bracket, during a mute bracket: the volume is the field the gesture is not editing, so it lands with the flags
    /// (docs/pod/02-usb-transport.md §2.7). No confirmation: <see cref="ConfirmSeq"/> and <see cref="SyncState"/> stay.
    /// </summary>
    public void ApplySyncVolumeOnly(ushort volume, StateSyncFlags flags)
    {
        Volume = volume;
        VolumeSeq++;
        ApplySyncFlagsOnly(flags);
    }

    /// <summary>Mid-bracket, during a volume bracket: the same for mute.</summary>
    public void ApplySyncMutedOnly(bool muted, StateSyncFlags flags)
    {
        Muted = muted;
        MutedSeq++;
        ApplySyncFlagsOnly(flags);
    }

    /// <summary>The only way out of UNANSWERED (docs/pod/02-usb-transport.md §2.8).</summary>
    public void ApplySync(ushort volume, bool muted, StateSyncFlags flags)
    {
        Volume = volume;
        Muted = muted;
        Flags = flags;
        FlagsKnown = true;
        SyncState = PodSyncState.Confirmed;
        ConfirmSeq++;
        Publish();
    }

    public void SetBusSuspended(bool suspended)
    {
        if (BusSuspended == suspended)
        {
            return;
        }

        BusSuspended = suspended;
        Publish();
    }

    /// <summary>Not a session boundary: the session, its pairing and its values carry on through a transfer.</summary>
    public void SetTransferBusy(bool busy)
    {
        if (TransferBusy == busy)
        {
            return;
        }

        TransferBusy = busy;
        Publish();
    }

    public void SetSyncState(PodSyncState syncState)
    {
        if (SyncState == syncState)
        {
            return;
        }

        SyncState = syncState;
        Publish();
    }

    private void ClearAudioIdentity()
    {
        AudioFlow = AudioNameFlow.Capture;
        AudioIdentityKnown = false;
        AudioAlias = "";
    }
}
