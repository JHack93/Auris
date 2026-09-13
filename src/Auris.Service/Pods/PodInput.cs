using Auris.Contracts.Protocol;

namespace Auris.Service.Pods;

public enum PodInputKind : byte
{
    VolumeChanged,
    MuteToggled,
    ChangeStart,
    ChangeEnd,
}

/// <summary>A user-touch-originated event from a Pod. Value type: this is the hot path (§4.1).</summary>
public readonly record struct PodInput(PodInputKind Kind, float Volume = 0, bool Muted = false);

/// <summary>Receives a Pod's touch input. Implemented by AurisPair; an orphan Pod has no sink.</summary>
public interface IPodInputSink
{
    void OnPodInput(PodInput input);
}

/// <summary>
/// What a PodLink's own session knows (src/Auris.Service/CLAUDE.md §6.2): connectivity and handshake facts only.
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
}

public static class VolumeScale
{
    public static ushort ToWire(float scalar) =>
        (ushort)MathF.Round(Math.Clamp(scalar, 0f, 1f) * ProtocolInfo.VolumeFullScale);

    public static float ToScalar(ushort wire) =>
        Math.Min(wire, ProtocolInfo.VolumeFullScale) / (float)ProtocolInfo.VolumeFullScale;
}
