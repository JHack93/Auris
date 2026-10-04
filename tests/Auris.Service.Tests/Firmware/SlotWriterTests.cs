using Auris.Contracts.Firmware;
using Auris.Service.Firmware;

namespace Auris.Service.Tests.Firmware;

/// <summary>docs/service/23-pod-firmware-update.md §23.3 — the writer rules the loader itself does not enforce.</summary>
public class SlotWriterTests
{
    private const uint SettingsOffset = 0xFF0000;
    private static readonly byte[] Table = PodPartitionTable.Bytes.ToArray();

    private static FirmwareImage Image(int sectors = 4) =>
        FirmwareImage.Parse(TestImages.Uf2(TestImages.Image(sectors: sectors)), "0.6.0");

    /// <summary>A Pod already on the slots: table at 0x0, a confirmed image in slot A, which booted last.</summary>
    private static FakePicoboot PartitionedPod()
    {
        var pod = new FakePicoboot { BootInfo = new LoaderBootInfo(0) };
        pod.Place(0, Table);
        pod.Place(PodFlashLayout.SlotAOffset, TestImages.SlotStart(present: true));
        pod.Place(SettingsOffset, [1, 2, 3, 4]);
        return pod;
    }

    /// <summary>A Pod on the single-image layout, as every Pod up to 0.5.0 is.</summary>
    private static FakePicoboot SingleImagePod()
    {
        var pod = new FakePicoboot();
        pod.Place(0, TestImages.Image(sectors: 4));
        pod.Place(SettingsOffset, [1, 2, 3, 4]);
        return pod;
    }

    private static async Task<SlotPlan> UpdateAsync(FakePicoboot pod, FirmwareImage image, IProgress<WriteProgress>? progress = null)
    {
        var writer = new SlotWriter(pod, Table);
        var plan = await writer.PlanAsync(CancellationToken.None);
        await writer.WriteAsync(plan, image, progress, CancellationToken.None);
        return plan;
    }

    [Fact]
    public async Task Update_WritesTheInactiveSlot_AndBootsItAsATrial()
    {
        var pod = PartitionedPod();
        var image = Image();

        var plan = await UpdateAsync(pod, image);

        Assert.Equal(1, plan.Slot);
        Assert.Equal(image.Bytes, pod.At(PodFlashLayout.SlotBOffset, image.Bytes.Length));
        Assert.Equal((PicobootReboot.TypeFlashUpdate, PodFlashLayout.XipBase + PodFlashLayout.SlotBOffset), pod.Rebooted);
    }

    [Fact]
    public async Task Update_NeverTouchesTheRunningSlot_TheTable_OrTheSettings()
    {
        var pod = PartitionedPod();
        var before = pod.At(0, (int)PodFlashLayout.SlotBOffset);

        await UpdateAsync(pod, Image());

        Assert.Equal(before, pod.At(0, (int)PodFlashLayout.SlotBOffset)); // table + slot A, byte for byte
        Assert.Equal([1, 2, 3, 4], pod.At(SettingsOffset, 4));
        Assert.All(pod.Log, op => Assert.InRange(op.Address, PodFlashLayout.XipBase + PodFlashLayout.SlotBOffset,
            PodFlashLayout.XipBase + PodFlashLayout.SlotBOffset + PodFlashLayout.SlotBytes - 1));
    }

    [Fact]
    public async Task TheSlotsFirstSector_IsErasedFirst_AndWrittenLast()
    {
        var pod = PartitionedPod();
        var slot = PodFlashLayout.XipBase + PodFlashLayout.SlotBOffset;

        await UpdateAsync(pod, Image());

        Assert.Equal(("erase", slot, (int)PodFlashLayout.SectorSize), pod.Log[0]);
        Assert.Equal(("write", slot, (int)PodFlashLayout.SectorSize), pod.Log[^1]);
        Assert.Single(pod.Log, op => op.Op == "write" && op.Address == slot);
    }

    [Fact]
    public async Task OnlyTheImagesSectorsAreErased()
    {
        var pod = PartitionedPod();
        var image = Image(sectors: 3);

        await UpdateAsync(pod, image);

        Assert.Equal(image.SectorCount, pod.Log.Count(op => op.Op == "erase"));
        Assert.All(pod.Log.Where(op => op.Op == "erase"), op => Assert.Equal((int)PodFlashLayout.SectorSize, op.Length));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(6)]
    public async Task AnInterruptedWrite_NeverLeavesABootableHalfImage(int failAt)
    {
        var pod = PartitionedPod();
        pod.FailAtOperation = failAt;

        await Assert.ThrowsAsync<IOException>(() => UpdateAsync(pod, Image()));

        Assert.False(PicobinImage.ReadImageDef(pod.At(PodFlashLayout.SlotBOffset, 4096)).Present);
        Assert.True(PicobinImage.ReadImageDef(pod.At(PodFlashLayout.SlotAOffset, 4096)).Present); // the fallback is intact
        Assert.Null(pod.Rebooted);
    }

    [Fact]
    public async Task AVerifyMismatch_FailsBeforeTheReboot_AndLeavesTheSlotUnbootable()
    {
        var pod = PartitionedPod();
        pod.CorruptReadAt = PodFlashLayout.XipBase + PodFlashLayout.SlotBOffset + 2 * PodFlashLayout.SectorSize + 10;

        var error = await Assert.ThrowsAsync<IOException>(() => UpdateAsync(pod, Image()));

        Assert.Contains("Verification failed", error.Message);
        Assert.Null(pod.Rebooted);
        Assert.False(PicobinImage.ReadImageDef(pod.At(PodFlashLayout.SlotBOffset, 4096)).Present);
    }

    [Fact]
    public async Task SingleImagePod_GetsThePartitionTable_ThenTheImageInSlotA()
    {
        var pod = SingleImagePod();
        var image = Image();

        var plan = await UpdateAsync(pod, image);

        Assert.True(plan.WritePartitionTable);
        Assert.Equal(Table, pod.At(0, Table.Length));
        Assert.Equal(image.Bytes, pod.At(PodFlashLayout.SlotAOffset, image.Bytes.Length));
        Assert.Equal([1, 2, 3, 4], pod.At(SettingsOffset, 4));
        Assert.Equal((PicobootReboot.TypeFlashUpdate, PodFlashLayout.XipBase + PodFlashLayout.SlotAOffset), pod.Rebooted);
    }

    [Fact]
    public async Task SingleImagePod_LosesItsOldImageDefBeforeAnythingElseIsTouched()
    {
        // docs/pod/10-firmware-update.md §10.4: damaging the old image's body while its IMAGE_DEF still made it bootable is what left a Pod stuck.
        var pod = SingleImagePod();

        await UpdateAsync(pod, Image());

        Assert.Equal(("erase", PodFlashLayout.XipBase, (int)PodFlashLayout.PartitionTableBytes), pod.Log[0]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    public async Task SingleImagePod_InterruptedAnywhere_HasNoBootableImage(int failAt)
    {
        var pod = SingleImagePod();
        pod.FailAtOperation = failAt;

        await Assert.ThrowsAsync<IOException>(() => UpdateAsync(pod, Image()));

        Assert.False(PicobinImage.ReadImageDef(pod.At(0, 4096)).Present);
        Assert.False(PicobinImage.ReadImageDef(pod.At(PodFlashLayout.SlotAOffset, 4096)).Present);
    }

    [Fact]
    public async Task Progress_RunsFromWritingThroughVerifying_To100()
    {
        var pod = PartitionedPod();
        var reports = new List<WriteProgress>();

        await UpdateAsync(pod, Image(), new SyncProgress(reports));

        Assert.Equal(100, reports[^1].Percent);
        Assert.True(reports[^1].Verifying);
        Assert.Equal(reports.Select(r => r.Percent).Order(), reports.Select(r => r.Percent));
    }

    private sealed class SyncProgress(List<WriteProgress> reports) : IProgress<WriteProgress>
    {
        public void Report(WriteProgress value) => reports.Add(value);
    }
}
