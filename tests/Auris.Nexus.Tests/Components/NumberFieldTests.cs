using Auris.Nexus.Components;

namespace Auris.Nexus.Tests.Components;

public class NumberFieldTests
{
    [Theory]
    [InlineData(250d, 60_000d, "num-5")]    // widest value is the max
    [InlineData(1_000d, 300_000d, "num-6")]
    [InlineData(-10_000d, 10d, "num-6")]    // a negative min counts its sign
    [InlineData(1d, 10d, "num-4")]          // floor: room for "1.75"
    [InlineData(0d, 1e12, "num-8")]         // ceiling
    [InlineData(null, null, "num-4")]       // no range at all
    public void WidthFitsTheLongestValueInTheRange(double? min, double? max, string expected) =>
        Assert.Equal(expected, NumberField.WidthClass(min, max));
}
