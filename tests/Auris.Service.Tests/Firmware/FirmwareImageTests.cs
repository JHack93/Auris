using Auris.Contracts.Firmware;
using Auris.Service.Firmware;

namespace Auris.Service.Tests.Firmware;

/// <summary>docs/service/23-pod-firmware-update.md §23.5 — a staged image is checked before any Pod is touched.</summary>
public class FirmwareImageTests
{
    [Fact]
    public void ValidImage_IsAccepted_AndTheAbsoluteBlockInTheSettingsRegionIsNotKept()
    {
        var image = TestImages.Image(sectors: 3);

        var parsed = FirmwareImage.Parse(TestImages.Uf2(image), "0.6.0");

        Assert.Equal(image, parsed.Bytes);
        Assert.Equal(3, parsed.SectorCount);
        Assert.Equal("0.6.0", parsed.Version);
        Assert.Equal(1, parsed.SkippedBlocks);
    }

    [Fact]
    public void ImageEndingMidSector_IsPaddedWithErasedBytes()
    {
        var image = TestImages.Image(sectors: 2)[..5000];

        var parsed = FirmwareImage.Parse(TestImages.Uf2(image), "0.6.0");

        Assert.Equal(2, parsed.SectorCount);
        Assert.All(parsed.Bytes[5000..], b => Assert.Equal(0xFF, b));
    }

    [Fact]
    public void ImageThatIsNotTryBeforeYouBuy_IsRefused()
    {
        var error = Assert.Throws<FirmwareImageException>(() => FirmwareImage.Parse(TestImages.Uf2(TestImages.Image(tbyb: false)), "0.6.0"));
        Assert.Contains("try-before-you-buy", error.Message);
    }

    [Fact]
    public void ImageOfAnotherVersion_IsRefused()
    {
        var error = Assert.Throws<FirmwareImageException>(() => FirmwareImage.Parse(TestImages.Uf2(TestImages.Image("0.5.9")), "0.6.0"));
        Assert.Contains("0.5.9", error.Message);
    }

    /// <summary>Auris Nexus's "Install from file" (docs/nexus/11-updates.md §11) reads the version it then names to Service.</summary>
    [Fact]
    public void ReadVersion_ReportsWhatTheImageDeclares_AfterTheSameChecks()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, TestImages.Uf2(TestImages.Image("0.7.1")));
            Assert.Equal("0.7.1", FirmwareImage.ReadVersion(path));

            File.WriteAllBytes(path, TestImages.Uf2(TestImages.Image(tbyb: false)));
            Assert.Throws<FirmwareImageException>(() => FirmwareImage.ReadVersion(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ImageWithoutAVersion_IsRefused() =>
        Assert.Throws<FirmwareImageException>(() => FirmwareImage.Parse(TestImages.Uf2(TestImages.Image(withVersion: false)), "0.6.0"));

    [Fact]
    public void ImageReachingPastOneSlot_IsRefused()
    {
        var huge = new byte[PodFlashLayout.SlotBytes + 4096];
        TestImages.Image().CopyTo(huge, 0);

        var error = Assert.Throws<FirmwareImageException>(() => FirmwareImage.Parse(TestImages.Uf2(huge), "0.6.0"));
        Assert.Contains("slot", error.Message);
    }

    [Fact]
    public void ArmBlockAddressedIntoTheSettingsRegion_IsRefused_NotSkipped()
    {
        var blocks = new List<(uint, byte[], uint)>
        {
            (PodFlashLayout.XipBase, TestImages.Image()[..256], FirmwareImage.FamilyRp2350ArmSecure),
            (0x10FF0000, new byte[256], FirmwareImage.FamilyRp2350ArmSecure),
        };

        Assert.Throws<FirmwareImageException>(() => FirmwareImage.Parse(TestImages.Uf2Blocks(blocks), "0.6.0"));
    }

    [Fact]
    public void ImageWithAGap_IsRefused()
    {
        var image = TestImages.Image(sectors: 2);
        var blocks = new List<(uint, byte[], uint)>
        {
            (PodFlashLayout.XipBase, image[..256], FirmwareImage.FamilyRp2350ArmSecure),
            (PodFlashLayout.XipBase + 512, image[512..768], FirmwareImage.FamilyRp2350ArmSecure),
        };

        var error = Assert.Throws<FirmwareImageException>(() => FirmwareImage.Parse(TestImages.Uf2Blocks(blocks), "0.6.0"));
        Assert.Contains("gap", error.Message);
    }

    [Fact]
    public void ImageNotStartingAtTheBaseOfFlash_IsRefused() =>
        Assert.Throws<FirmwareImageException>(() =>
            FirmwareImage.Parse(TestImages.Uf2(TestImages.Image(), baseAddress: PodFlashLayout.XipBase + 0x1000), "0.6.0"));

    [Fact]
    public void UF2WithNoArmImage_IsRefused() =>
        Assert.Throws<FirmwareImageException>(() =>
            FirmwareImage.Parse(TestImages.Uf2(TestImages.Image(), family: TestImages.FamilyAbsolute), "0.6.0"));

    [Fact]
    public void FileThatIsNotUF2_IsRefused() =>
        Assert.Throws<FirmwareImageException>(() => FirmwareImage.Parse(new byte[1000], "0.6.0"));

    [Fact]
    public void ThePartitionTable_DoesNotReadAsAnImage() =>
        Assert.False(PicobinImage.ReadImageDef(PodPartitionTable.Bytes.Span).Present);

}
