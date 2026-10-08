using Auris.Contracts.Firmware;
using Auris.Service.Firmware;

namespace Auris.Service.Tests.Firmware;

/// <summary>
/// A Pod's 16 MB of flash behind the loader's commands. Programming clears bits only, as real NOR flash does, so a write
/// over flash that was not erased shows up as corrupted content rather than passing silently. Every erase and write is
/// logged in order.
/// </summary>
internal sealed class FakePicoboot : IPicoboot
{
    public const int FlashSize = 16 * 1024 * 1024;

    public byte[] Flash { get; } = TestImages.Erased(FlashSize);

    public List<(string Op, uint Address, int Length)> Log { get; } = [];

    public LoaderBootInfo BootInfo { get; set; } = new(-1);

    public LoaderChipInfo ChipInfo { get; set; } = new(0x716f4da814d79f65, 16L * 1024 * 1024);

    /// <summary>Flips a byte in what <see cref="ReadAsync"/> returns for this address, to make a verify fail.</summary>
    public uint? CorruptReadAt { get; set; }

    /// <summary>Throws on the erase or write with this index (0-based), as an interrupted transfer would.</summary>
    public int? FailAtOperation { get; set; }

    public (uint Flags, uint Param0)? Rebooted { get; private set; }

    /// <summary>Every read, in order; kept apart from <see cref="Log"/> so reads do not shift <see cref="FailAtOperation"/>.</summary>
    public List<(uint Address, int Length)> Reads { get; } = [];

    public Task ExclusiveAccessAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task ExitXipAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task EraseAsync(uint address, uint size, CancellationToken cancellationToken)
    {
        Record("erase", address, (int)size);
        Assert.Equal(0u, address % PodFlashLayout.SectorSize);
        Assert.Equal(0u, size % PodFlashLayout.SectorSize);
        Array.Fill(Flash, (byte)0xFF, Offset(address), (int)size);
        return Task.CompletedTask;
    }

    public Task WriteAsync(uint address, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        Record("write", address, data.Length);
        Assert.Equal(0, data.Length % 256);
        var offset = Offset(address);
        var span = data.Span;
        for (var i = 0; i < span.Length; i++)
        {
            Flash[offset + i] &= span[i];
        }

        return Task.CompletedTask;
    }

    public Task<byte[]> ReadAsync(uint address, uint size, CancellationToken cancellationToken)
    {
        Reads.Add((address, (int)size));
        var bytes = Flash.AsSpan(Offset(address), (int)size).ToArray();
        if (CorruptReadAt is { } corrupt && corrupt >= address && corrupt < address + size)
        {
            bytes[corrupt - address] ^= 0x01;
        }

        return Task.FromResult(bytes);
    }

    public Task<LoaderBootInfo> GetBootInfoAsync(CancellationToken cancellationToken) => Task.FromResult(BootInfo);

    public Task<LoaderChipInfo> GetChipInfoAsync(CancellationToken cancellationToken) => Task.FromResult(ChipInfo);

    public Task RebootAsync(uint flags, uint delayMs, uint param0, uint param1, CancellationToken cancellationToken)
    {
        Rebooted = (flags, param0);
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public void Place(uint offset, byte[] bytes) => bytes.CopyTo(Flash, (int)offset);

    public byte[] At(uint offset, int length) => Flash.AsSpan((int)offset, length).ToArray();

    private void Record(string op, uint address, int length)
    {
        if (FailAtOperation == Log.Count)
        {
            throw new IOException("transfer interrupted");
        }

        Log.Add((op, address, length));
    }

    private static int Offset(uint address)
    {
        Assert.InRange(address, PodFlashLayout.XipBase, PodFlashLayout.XipBase + (uint)FlashSize - 1);
        return (int)(address - PodFlashLayout.XipBase);
    }
}
