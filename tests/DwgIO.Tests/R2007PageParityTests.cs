using DwgIO.Internal.Container;
using Xunit;

namespace DwgIO.Tests;

public sealed class R2007PageParityTests
{
    [Theory]
    [InlineData(239)]
    [InlineData(251)]
    public void DetectsAccidentalChangesInEitherInterleavedLane(int dataBytes)
    {
        var page = new byte[510];
        R2007PageParity.Verify(page, 2, dataBytes);

        for (int lane = 0; lane < 2; lane++)
        {
            page[400 + lane] = 0x5a;
            Assert.Throws<DwgException>(() => R2007PageParity.Verify(page, 2, dataBytes));
            page[400 + lane] = 0;
        }
    }

    [Fact]
    public void RejectsIncompleteCodeword()
    {
        Assert.Throws<DwgException>(() => R2007PageParity.Verify(new byte[254], 1, 239));
    }
}
