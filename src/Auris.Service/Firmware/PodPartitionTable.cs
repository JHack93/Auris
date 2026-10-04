namespace Auris.Service.Firmware;

/// <summary>
/// The A/B partition table Service writes at <c>0x0</c> when a Pod moves from the single-image layout onto the slots
/// (docs/pod/10-firmware-update.md §10.4). The layout is a contract with the field, so Service carries it as a fixed resource
/// (docs/service/23-pod-firmware-update.md §23.3): a copy of the <c>pt.bin</c> the Pod build generates from <c>src/Auris.Pod/pt.json</c>.
/// </summary>
public static class PodPartitionTable
{
    private const string ResourceName = "Auris.Service.Firmware.pod-partition-table.bin";

    private static readonly Lazy<byte[]> Table = new(Load);

    public static ReadOnlyMemory<byte> Bytes => Table.Value;

    private static byte[] Load()
    {
        using var stream = typeof(PodPartitionTable).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource {ResourceName} is missing.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }
}
