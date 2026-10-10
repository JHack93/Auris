using Auris.PodTestBench.Shaping;

namespace Auris.PodTestBench.Tests;

public class ShaperTests
{
    private static readonly byte[] A = [0x02, 1, 0, 0, 3];
    private static readonly byte[] B = [0x07];

    [Fact]
    public void Drop_CountsDown_AndGoes()
    {
        var shaper = new OutboundShaper();
        shaper.Add("StateSync", ShapeAction.Drop, count: 1);

        Assert.Empty(shaper.Apply(A, "StateSync"));
        Assert.Single(shaper.Apply(A, "StateSync"));
        Assert.Empty(shaper.Rules);
    }

    [Fact]
    public void ARuleMatchesOnlyItsMessage()
    {
        var shaper = new OutboundShaper();
        shaper.Add("StateSync", ShapeAction.Drop, count: null);

        Assert.Single(shaper.Apply(B, "ServiceStopping"));
        Assert.Empty(shaper.Apply(A, "StateSync"));
        Assert.Single(shaper.Rules); // standing
    }

    [Fact]
    public void Delay_And_Duplicate()
    {
        var shaper = new OutboundShaper();
        shaper.Add("*", ShapeAction.Delay, count: 1, delayMs: 250);
        shaper.Add("*", ShapeAction.Duplicate, count: 1);

        Assert.Equal(250, Assert.Single(shaper.Apply(A, "StateSync")).DelayMs);
        Assert.Equal(2, shaper.Apply(A, "StateSync").Count);
    }

    [Fact]
    public void Hold_SwapsAFrameWithTheNextOne()
    {
        var shaper = new OutboundShaper();
        shaper.Add("StateSync", ShapeAction.Hold, count: 1);

        Assert.Empty(shaper.Apply(A, "StateSync"));
        Assert.True(shaper.Holding);

        var out2 = shaper.Apply(B, "ServiceStopping");

        Assert.Equal(["ServiceStopping", "StateSync"], out2.Select(e => e.Name));
        Assert.False(shaper.Holding);
    }

    [Fact]
    public void ACountMustBePositive()
    {
        Assert.Throws<BenchException>(() => new OutboundShaper().Add("*", ShapeAction.Drop, count: 0));
    }
}
