using DwgIO.Internal.Container;
using Xunit;

namespace DwgIO.Tests;

public sealed class R2007ChecksumTests
{
    // Expected values come from a separate bit-by-bit implementation of the documented algorithms.
    [Theory]
    [InlineData(0, 0x00269f411e278e7a, 0xe1d87185ffd9613c, 0xe3e3396affcf9545, 0x00269ec3)]
    [InlineData(3, 0xc7ff1d73e645d3eb, 0xebfda27c911bec01, 0x4fee78e536119eca, 0x40896acf)]
    [InlineData(5, 0x9d20c74d319a6eb1, 0x041817a48b5d39ed, 0x216f394b7c4e2fb0, 0xbebaf2fa)]
    [InlineData(7, 0x34c0a2c743ee7174, 0x920396e1cd684758, 0x0b62d0104ea37bec, 0x5cec7b41)]
    [InlineData(16, 0x4e6a965658ffe903, 0x693ecc90d22441fb, 0x3f8aa63f78b74c13, 0x0154e1db)]
    [InlineData(6000, 0x693abb60882d833d, 0xb2e1253d99e48e7e, 0xce07789db792a3d1, 0x3234c4a0)]
    public void MatchesIndependentValues(int length, ulong header, ulong page, ulong seededPage, uint checksum)
    {
        byte[] data = [.. Enumerable.Range(0, length).Select(i => (byte)((i * 7) + (i >> 8)))];

        Assert.Equal(header, R2007Checksum.HeaderCrc(data));
        Assert.Equal(page, R2007Checksum.PageCrc(data, 0));
        Assert.Equal(seededPage, R2007Checksum.PageCrc(data, 3));
        Assert.Equal(checksum, R2007Checksum.PageChecksum(data, 0));
    }

    [Fact]
    public void ExtractsTheSeedFromItsTenBits()
    {
        Assert.Equal(0UL, R2007Checksum.DecodeSeed(0xf7df7df7df7df7df & ~(1UL << 35) & ~(1UL << 41) & ~(1UL << 47) & ~(1UL << 53) & ~(1UL << 59)));
        Assert.Equal(0x200UL, R2007Checksum.DecodeSeed(1UL << 5));
        Assert.Equal(0x001UL, R2007Checksum.DecodeSeed(1UL << 59));
        Assert.Equal(0x3ffUL, R2007Checksum.DecodeSeed(ulong.MaxValue));
    }
}
