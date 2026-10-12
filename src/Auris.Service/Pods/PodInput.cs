using Auris.Contracts.Protocol;

namespace Auris.Service.Pods;

public enum PodInputKind : byte
{
    VolumeChanged,
    MuteToggled,
    ChangeStart,
    ChangeEnd,

    /// <summary>docs/service/16-pod-protocol.md §16.6: the Pod asking for state it never received. Not touch-originated, and never inside a bracket.</summary>
    ResyncRequest,
}

/// <summary>An inbound Pod event — user touch, or the Pod's own <c>ResyncRequest</c>. Value type: this is the hot path (docs/service/04-concurrency.md §4.1).</summary>
public readonly record struct PodInput(PodInputKind Kind, float Volume = 0, bool Muted = false);

/// <summary>Receives a Pod's inbound events. Implemented by AurisPair; an orphan Pod has no sink.</summary>
public interface IPodInputSink
{
    void OnPodInput(PodInput input);
}

/// <summary>
/// What a PodLink's own session knows (docs/service/06-entity-lifecycle.md §6.2): connectivity and handshake facts only.
/// <c>Orphaned</c>/<c>Paired</c>/<c>PairedAudioUnavailable</c> are never stored here — Device Registry derives them from
/// <see cref="Compatible"/> plus the pairing.
/// </summary>
public enum PodSessionState
{
    Detached,
    Handshaking,
    Compatible,
    Incompatible,
    Warning,
    Closed,

    /// <summary>
    /// A Bulk transfer is running (docs/root/05-interoperability.md §5.3): compatible, but not live — nothing is sent to the Pod and
    /// its input is ignored until the transfer ends, when the session goes live again and is re-introduced.
    /// </summary>
    Configuring,
}

public static class VolumeScale
{
    public static ushort ToWire(float scalar) =>
        (ushort)MathF.Round(Math.Clamp(scalar, 0f, 1f) * ProtocolInfo.VolumeFullScale);

    public static float ToScalar(ushort wire) =>
        Math.Min(wire, ProtocolInfo.VolumeFullScale) / (float)ProtocolInfo.VolumeFullScale;
}
