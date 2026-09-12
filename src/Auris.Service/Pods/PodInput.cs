using Auris.Contracts.Protocol;

namespace Auris.Service.Pods;

public enum PodInputKind : byte
{
    VolumeChanged,
    MuteToggled,
    GestureStart,
    GestureEnd,
}

/// <summary>A user-touch-originated event from a Pod. Value type: this is the hot path (§4.1).</summary>
public readonly record struct PodInput(PodInputKind Kind, float Volume = 0, bool Muted = false);

/// <summary>Receives a Pod's touch input. Implemented by AurisPair; an orphan Pod has no sink.</summary>
public interface IPodInputSink
{
    void OnPodInput(PodInput input);
}

/// <summary>Session state of a PodLink as reported by its own session loop.</summary>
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
    public static ushort ToBasisPoints(float scalar) =>
        (ushort)MathF.Round(Math.Clamp(scalar, 0f, 1f) * ProtocolInfo.VolumeFullScale);

    public static float ToScalar(ushort basisPoints) =>
        Math.Min(basisPoints, ProtocolInfo.VolumeFullScale) / (float)ProtocolInfo.VolumeFullScale;
}
