using Auris.Contracts.Firmware;
using Auris.Service.Firmware;

namespace Auris.Service.Tests.Firmware;

/// <summary>docs/service/23-pod-firmware-update.md §23.3 — which slot an update may overwrite, read from the flash alone.</summary>
public class SlotPlannerTests
{
    private static readonly byte[] Table = PodPartitionTable.Bytes.ToArray();

    private static byte[] PartitionedStart()
    {
        var start = TestImages.Erased(PicobinImage.SearchWindow);
        Table.CopyTo(start, 0);
        return start;
    }

    private static SlotPlan Plan(byte[] start, byte[] a, byte[] b, int lastBooted = -1) =>
        SlotPlanner.Plan(start, a, b, new LoaderBootInfo(lastBooted), Table);

    [Fact]
    public void SingleImageLayout_MovesToSlots_IntoSlotA()
    {
        var start = TestImages.Image(sectors: 1); // an image at 0x0, as on every Pod up to 0.5.0

        var plan = Plan(start, TestImages.Erased(4096), TestImages.Erased(4096));

        Assert.Equal(new SlotPlan(0, true, plan.Reason), plan);
    }

    [Fact]
    public void ErasedFlash_MovesToSlots_IntoSlotA() =>
        Assert.True(Plan(TestImages.Erased(4096), TestImages.Erased(4096), TestImages.Erased(4096)).WritePartitionTable);

    [Fact]
    public void UnknownContentAtTheStartOfFlash_IsRefused()
    {
        var start = TestImages.Erased(4096);
        start[0] = 0x12;

        Assert.Throws<FirmwareImageException>(() => Plan(start, TestImages.Erased(4096), TestImages.Erased(4096)));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    public void AnUnconfirmedImage_IsOverwritten_WhateverBootedLast(int lastBooted)
    {
        // Entered straight from a trial, the last-booted slot is the trial one: the good image is in the other.
        var plan = Plan(PartitionedStart(), TestImages.SlotStart(present: true), TestImages.SlotStart(present: true, tbyb: true), lastBooted);

        Assert.Equal(1, plan.Slot);
        Assert.False(plan.WritePartitionTable);
    }

    [Fact]
    public void AnUnconfirmedImageInSlotA_IsOverwritten() =>
        Assert.Equal(0, Plan(PartitionedStart(), TestImages.SlotStart(present: true, tbyb: true), TestImages.SlotStart(present: true), lastBooted: 0).Slot);

    [Fact]
    public void AnEmptySlot_IsWritten() =>
        Assert.Equal(1, Plan(PartitionedStart(), TestImages.SlotStart(present: true), TestImages.SlotStart(present: false), lastBooted: -1).Slot);

    [Fact]
    public void BothSlotsEmpty_WritesSlotA() =>
        Assert.Equal(0, Plan(PartitionedStart(), TestImages.SlotStart(present: false), TestImages.SlotStart(present: false)).Slot);

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    public void BothSlotsConfirmed_WritesTheOneThatDidNotBootLast(int lastBooted, int expected) =>
        Assert.Equal(expected, Plan(PartitionedStart(), TestImages.SlotStart(present: true), TestImages.SlotStart(present: true), lastBooted).Slot);

    [Fact]
    public void BothSlotsConfirmed_AndNoBootInfo_IsRefused() =>
        Assert.Throws<FirmwareImageException>(() =>
            Plan(PartitionedStart(), TestImages.SlotStart(present: true), TestImages.SlotStart(present: true), lastBooted: -1));
}
