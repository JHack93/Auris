using Auris.Contracts.Protocol;
using Auris.Service.Pods;

namespace Auris.Service.Tests.Flows;

internal static class Sync
{
    public const StateSyncFlags Operational = StateSyncFlags.Paired | StateSyncFlags.AudioAvailable;

    public static void AssertVolume(float expected, StateSync sync) =>
        Assert.Equal(VolumeScale.ToBasisPoints(expected), sync.VolumeBasisPoints);
}
