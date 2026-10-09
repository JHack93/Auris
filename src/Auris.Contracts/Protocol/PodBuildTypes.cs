namespace Auris.Contracts.Protocol;

/// <summary>
/// Reading a <see cref="PodBuildType"/> the way every side must (docs/root/05-interoperability.md §5.7): anything not declared, or not known
/// to this code, is <see cref="PodBuildType.Release"/>, the build without developer features.
/// </summary>
public static class PodBuildTypes
{
    /// <summary>The build type a Handshake byte or a binary-info value names; null or unknown is Release.</summary>
    public static PodBuildType FromWire(uint? value) =>
        value is { } v && v <= byte.MaxValue && Enum.IsDefined((PodBuildType)(byte)v) ? (PodBuildType)(byte)v : PodBuildType.Release;

    /// <summary>Whether the firmware carries the developer tools: every build but Release (docs/pod/07-toolchain-build.md §7.2).</summary>
    public static bool HasDevTools(this PodBuildType buildType) => buildType != PodBuildType.Release;
}
