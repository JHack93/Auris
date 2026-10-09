using Auris.Contracts.Firmware;
using Auris.Contracts.Protocol;
using Auris.Service.Firmware;

namespace Auris.Service.Tests.Firmware;

/// <summary>
/// docs/root/05-interoperability.md §5.8 — a board is an Auris Pod when either slot holds an Auris image: one that declares the
/// Pod's USB ID, or, before that entry existed, Auris's program name. Read through the loader a page at a time.
/// </summary>
public class PodImageProbeTests
{
    [Fact]
    public void AWholeImage_GivesItsNameVersionAndUsbId()
    {
        var scan = PicobinImage.ScanBinaryInfo(PartialImage.Whole(TestImages.Image("0.9.0")));

        Assert.Null(scan.MissingOffset);
        var info = Assert.IsType<PicobinImage.BinaryInfo>(scan.Info);
        Assert.Equal("auris_pod", info.ProgramName);
        Assert.Equal("0.9.0", info.ProgramVersion);
        Assert.Equal(0x1209_4155u, info.UsbId);
        Assert.True(info.IsAuris);
    }

    [Theory]
    [InlineData("auris_pod", null, true)] // 0.6.0 up to the USB ID entry: the name alone
    [InlineData("other_app", 0x1209_4155u, true)] // the USB ID decides, whatever the name
    [InlineData("other_app", null, false)]
    [InlineData(null, null, false)]
    [InlineData("auris_pod_x", 0x2e8a_000au, false)]
    public void IsAuris_FollowsTheUsbIdOrTheName(string? name, uint? usbId, bool expected)
    {
        var info = PicobinImage.ScanBinaryInfo(PartialImage.Whole(TestImages.Image(programName: name, usbId: usbId))).Info;

        Assert.Equal(expected, info?.IsAuris ?? false);
    }

    /// <summary>docs/root/05-interoperability.md §5.7: the image declares its build; one that does not (up to 0.7.0) is Release.</summary>
    [Theory]
    [InlineData(null, PodBuildType.Release)]
    [InlineData(0u, PodBuildType.Release)]
    [InlineData(1u, PodBuildType.DevRelease)]
    [InlineData(2u, PodBuildType.Debug)]
    [InlineData(9u, PodBuildType.Release)]
    public void BuildType_IsReadFromTheImage_AndMissingIsRelease(uint? declared, PodBuildType expected)
    {
        var info = PicobinImage.ScanBinaryInfo(PartialImage.Whole(TestImages.Image(buildType: declared))).Info;

        Assert.Equal(declared, info?.BuildTypeId);
        Assert.Equal(expected, info?.BuildType);
    }

    [Fact]
    public void APartialImage_AsksForEachMissingPage_UntilItKnowsAsMuchAsTheWholeOne()
    {
        var bytes = TestImages.Image("0.9.0", buildType: 1);
        var partial = PartialImage.Empty(bytes.Length);
        var asked = new List<uint>();

        PicobinImage.BinaryInfoScan scan;
        while ((scan = PicobinImage.ScanBinaryInfo(partial)).MissingOffset is { } missing)
        {
            Assert.DoesNotContain(missing, asked); // never asks twice for the same page
            asked.Add(missing);
            partial.Add(missing, bytes.AsSpan((int)missing, PartialImage.PageSize));
        }

        Assert.Equal(PicobinImage.ScanBinaryInfo(PartialImage.Whole(bytes)).Info, scan.Info);
        Assert.Contains(0x2000u, asked); // the name straddles 0x2100: both its pages were fetched
        Assert.Contains(0x2100u, asked);
    }

    [Fact]
    public async Task AnAurisImageInSlotA_IsFound_WithAFewSmallReads()
    {
        var board = new FakePicoboot();
        board.Place(PodFlashLayout.SlotAOffset, TestImages.Image("0.9.0"));

        var info = await PodImageProbe.ReadAsync(board, CancellationToken.None);

        Assert.Equal("0.9.0", info?.ProgramVersion);
        Assert.All(board.Reads, r => Assert.True(r.Length <= PicobinImage.SearchWindow));
        Assert.True(board.Reads.Count < 10, $"{board.Reads.Count} reads");
    }

    [Fact]
    public async Task AnAurisImageInSlotBOnly_Counts()
    {
        var board = new FakePicoboot();
        board.Place(PodFlashLayout.SlotBOffset, TestImages.Image("0.9.0"));

        Assert.NotNull(await PodImageProbe.ReadAsync(board, CancellationToken.None));
    }

    [Fact]
    public async Task AnotherProgramInSlotA_AndAurisInSlotB_StillCounts()
    {
        var board = new FakePicoboot();
        board.Place(PodFlashLayout.SlotAOffset, TestImages.Image(programName: "blink", usbId: null));
        board.Place(PodFlashLayout.SlotBOffset, TestImages.Image("0.9.0"));

        Assert.Equal("0.9.0", (await PodImageProbe.ReadAsync(board, CancellationToken.None))?.ProgramVersion);
    }

    [Fact]
    public async Task AnErasedBoard_OrAnotherProgram_IsNoPod()
    {
        Assert.Null(await PodImageProbe.ReadAsync(new FakePicoboot(), CancellationToken.None));

        var other = new FakePicoboot();
        other.Place(PodFlashLayout.SlotAOffset, TestImages.Image(programName: "blink", usbId: null));
        Assert.Null(await PodImageProbe.ReadAsync(other, CancellationToken.None));
    }

    [Fact]
    public async Task AnImageWithNoBinaryInfo_IsNoPod_AndCostsOnlyItsFirstSectors()
    {
        var board = new FakePicoboot();
        board.Place(PodFlashLayout.SlotAOffset, TestImages.Image(withVersion: false));

        Assert.Null(await PodImageProbe.ReadAsync(board, CancellationToken.None));
        Assert.Equal(2, board.Reads.Count); // each slot's first 4 KB, nothing more
    }
}
