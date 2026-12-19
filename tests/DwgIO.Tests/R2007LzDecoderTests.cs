using DwgIO.Internal.Container;
using Xunit;

namespace DwgIO.Tests;

public sealed class R2007LzDecoderTests
{
    [Fact]
    public void RestoresLiteralOrderAcrossFullAndResidualBlocks()
    {
        byte[] bytes = [15, 11, .. Enumerable.Range(0, 34).Select(i => (byte)i)];
        byte[] decoded = new byte[34];

        R2007LzDecoder.Decode(bytes, decoded);

        byte[] expected =
        [
            24, 25, 26, 27, 28, 29, 30, 31,
            16, 17, 18, 19, 20, 21, 22, 23,
             8,  9, 10, 11, 12, 13, 14, 15,
             0,  1,  2,  3,  4,  5,  6,  7,
            33, 32,
        ];
        Assert.Equal(expected, decoded);
    }

    [Fact]
    public void MatchCanOverlapTheBytesItProduces()
    {
        byte[] decoded = new byte[8];

        R2007LzDecoder.Decode([0x20, 0, 0, 2, (byte)'B', (byte)'A', 0x61, 0], decoded);

        Assert.Equal("ABABABAB"u8.ToArray(), decoded);
    }

    [Fact]
    public void RejectsAnIncompleteLiteralStream()
    {
        Assert.Throws<DwgException>(() => R2007LzDecoder.Decode([0, 1, 2], new byte[8]));
    }

    [Fact]
    public void RejectsATruncatedLiteralTailAfterAFullMatch()
    {
        byte[] zeroTail = [0x20, 0, 0, 2, (byte)'B', (byte)'A', 0x81, 0];
        byte[] decoded = new byte[10];
        R2007LzDecoder.Decode(zeroTail, decoded);
        Assert.Equal("ABABABABAB"u8.ToArray(), decoded);

        byte[] oneTail = [0x20, 0, 0, 2, (byte)'B', (byte)'A', 0x81, 1, (byte)'X'];
        decoded = new byte[11];
        R2007LzDecoder.Decode(oneTail, decoded);
        Assert.Equal("ABABABABABX"u8.ToArray(), decoded);

        byte[] truncated = [0x20, 0, 0, 2, (byte)'B', (byte)'A', 0x81, 1];
        Assert.Throws<DwgException>(() => R2007LzDecoder.Decode(truncated, new byte[10]));
    }

    [Fact]
    public void RejectsTrailingInput()
    {
        Assert.Throws<DwgException>(() => R2007LzDecoder.Decode([0x20, 0, 0, 1, 42, 1], new byte[1]));
    }
}
