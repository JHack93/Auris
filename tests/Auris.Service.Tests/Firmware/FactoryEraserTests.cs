using Auris.Contracts.Firmware;
using Auris.Service.Firmware;

namespace Auris.Service.Tests.Firmware;

public class FactoryEraserTests
{
    private const uint Block = 256 * 1024;
    private const uint Sector = PodFlashLayout.SectorSize;

    private static FactoryEraser Eraser(FakePicoboot loader) => new(loader, FakePicoboot.FlashSize, Block);

    private static byte[] Dirty(int length)
    {
        var bytes = new byte[length];
        Array.Fill(bytes, (byte)0x5A);
        return bytes;
    }

    [Fact]
    public async Task EveryByteEndsErased()
    {
        var loader = new FakePicoboot();
        loader.Place(0x0, Dirty(0x3000));                                // table and slot A start
        loader.Place(0x40_0000, Dirty(3 * (int)Sector));                 // inside the image area
        loader.Place(PodFlashLayout.ProtectedStart + 0x10_0000, Dirty(1)); // settings/blob: erased too
        loader.Place((uint)FakePicoboot.FlashSize - 1, [0x00]);           // the very last byte

        await Eraser(loader).EraseAsync(null, default);

        Assert.DoesNotContain(loader.Flash, b => b != 0xFF);
    }

    [Fact]
    public async Task TheBootableRangeIsErasedFirst()
    {
        var loader = new FakePicoboot();
        loader.Place(0x50_0000, Dirty((int)Sector));

        await Eraser(loader).EraseAsync(null, default);

        Assert.Equal(("erase", PodFlashLayout.XipBase, (int)(PodFlashLayout.SlotAOffset + Sector)), loader.Log[0]);
    }

    [Fact]
    public async Task BlankSectorsAreNotErased()
    {
        var loader = new FakePicoboot();

        await Eraser(loader).EraseAsync(null, default);

        Assert.Single(loader.Log); // only the unconditional bootable range
    }

    [Fact]
    public async Task ConsecutiveDirtySectorsShareOneCommandWithinABlock()
    {
        var loader = new FakePicoboot();
        loader.Place(0x40_0000 + Sector, Dirty(2 * (int)Sector));        // sectors 1–2 of a block
        loader.Place(0x40_0000 + 5 * Sector, Dirty(1));                  // sector 5
        loader.Place(0x40_0000 + Block - Sector, Dirty(2 * (int)Sector)); // straddles into the next block

        await Eraser(loader).EraseAsync(null, default);

        var b = PodFlashLayout.XipBase + 0x40_0000;
        Assert.Equal(
            [("erase", b + Sector, 2 * (int)Sector), ("erase", b + 5 * Sector, (int)Sector), ("erase", b + Block - Sector, (int)Sector), ("erase", b + Block, (int)Sector)],
            loader.Log.Skip(1));
    }

    [Fact]
    public async Task NoEraseCommandSpansMoreThanABlock()
    {
        var loader = new FakePicoboot();
        Array.Fill(loader.Flash, (byte)0x00);

        await Eraser(loader).EraseAsync(null, default);

        Assert.All(loader.Log, op => Assert.InRange(op.Length, 1, (int)Block));
        Assert.DoesNotContain(loader.Flash, b => b != 0xFF);
    }

    [Fact]
    public async Task ProgressEndsAtOneHundred()
    {
        var loader = new FakePicoboot();
        var reports = new List<int>();

        await Eraser(loader).EraseAsync(new SyncProgress(reports.Add), default);

        Assert.Equal(FakePicoboot.FlashSize / (int)Block, reports.Count);
        Assert.Equal(100, reports[^1]);
        Assert.Equal(reports.Order(), reports);
    }

    [Fact]
    public async Task AnInterruptionLeavesNothingBootable()
    {
        var loader = new FakePicoboot();
        var image = TestImages.Image();
        loader.Place(PodFlashLayout.SlotAOffset, image);
        loader.Place(0x40_0000, Dirty((int)Sector));
        loader.FailAtOperation = 1; // the bootable range is erased, the next erase fails

        await Assert.ThrowsAsync<IOException>(() => Eraser(loader).EraseAsync(null, default));

        Assert.DoesNotContain(loader.At(0x0, (int)(PodFlashLayout.SlotAOffset + Sector)), b => b != 0xFF);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(1000u)]
    public async Task ABlockThatIsNotWholeSectorsIsRefused(uint block)
    {
        var loader = new FakePicoboot();

        await Assert.ThrowsAsync<ArgumentException>(() => new FactoryEraser(loader, FakePicoboot.FlashSize, block).EraseAsync(null, default));
        Assert.Empty(loader.Log);
    }

    /// <summary><see cref="Progress{T}"/> posts to the thread pool; this reports inline so the test sees every value.</summary>
    private sealed class SyncProgress(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }
}
