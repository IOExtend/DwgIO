using DwgIO.Internal.Container;
using DwgIO.Internal.Parsing;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

public class EntityFieldReaderTests
{
    private const int CountBits = 2 + 32; // a packed integer in its 32-bit form

    [Theory]
    [InlineData(0u, 0, 0)] // zero fits even when nothing follows
    [InlineData(4u, 40, 4)] // exact fit
    [InlineData(4u, 47, 4)]
    [InlineData(100u, 1000, 100)] // equal to the cap
    public void ReadCount_AcceptsWhatFits(uint stored, int remainingBits, int expected)
    {
        var reader = CountReader(stored);

        Assert.Equal(expected, EntityDecoder.ReadCount(reader, "TEST", 10, cap: 100, CountBits + remainingBits));
        Assert.Equal(CountBits, reader.PositionBit);
    }

    [Theory]
    [InlineData(4u, 39)] // one bit short
    [InlineData(5u, 40)] // one element too many
    [InlineData(1u, 0)]
    [InlineData(0u, -1)] // the count itself crosses the end of the body
    public void ReadCount_RejectsWhatDoesNotFit(uint stored, int remainingBits)
    {
        var error = Assert.Throws<DwgException>(
            () => EntityDecoder.ReadCount(CountReader(stored), "TEST", 10, cap: 100, CountBits + remainingBits));

        Assert.Contains("does not fit", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(101u)]
    [InlineData(0x80000000u)]
    [InlineData(uint.MaxValue)]
    public void ReadCount_RejectsACountAboveTheCap(uint stored)
    {
        var error = Assert.Throws<DwgException>(
            () => EntityDecoder.ReadCount(CountReader(stored), "TEST", 10, cap: 100, int.MaxValue));

        Assert.Contains(stored.ToString(System.Globalization.CultureInfo.InvariantCulture), error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0x20000000u, 8)] // 2^32 bits: zero in 32-bit arithmetic
    [InlineData(int.MaxValue, 192)]
    public void ReadCount_DoesNotOverflow(uint stored, int minBitsPerItem)
    {
        Assert.Throws<DwgException>(
            () => EntityDecoder.ReadCount(CountReader(stored), "TEST", minBitsPerItem, cap: int.MaxValue, int.MaxValue));
    }

    [Fact]
    public void EnsureWithinBody_AllowsTheExactEndOnly()
    {
        var reader = new BitReaderMsb([0, 0]);
        reader.SeekBit(9);

        EntityDecoder.EnsureWithinBody(reader, 9, "TEST tail");
        var error = Assert.Throws<DwgException>(() => EntityDecoder.EnsureWithinBody(reader, 8, "TEST tail"));

        Assert.StartsWith("TEST tail", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PointReadersKeepTheComponentOrder()
    {
        var w = new RecordBitWriter();
        w.WriteRawDouble(1.5);
        w.WriteRawDouble(-2.5);
        w.WriteTwoBits(0);
        w.WriteRawDouble(3.5);
        w.WriteTwoBits(1); // 1.0
        var reader = new BitReaderMsb(w.ToArray());

        Assert.Equal(new DwgPoint2D(1.5, -2.5), EntityDecoder.ReadRawPoint2d(reader));
        Assert.Equal(new DwgPoint2D(3.5, 1), EntityDecoder.ReadPackedPoint2d(reader));
        Assert.Equal(w.BitsUsed, reader.PositionBit);
    }

    [Theory]
    [InlineData(2004, 0)]
    [InlineData(2004, 1)]
    [InlineData(2004, 2)]
    [InlineData(2004, 3)]
    [InlineData(2010, 0)]
    [InlineData(2010, 1)]
    [InlineData(2010, 2)]
    [InlineData(2010, 3)]
    [InlineData(2013, 3)]
    [InlineData(2018, 0)]
    [InlineData(2018, 1)]
    [InlineData(2018, 2)]
    [InlineData(2018, 3)]
    public void ReadCmc_ConsumesTheNamesTheColourByteAnnounces(int year, byte colorByte)
    {
        var builder = new EntityRecordBuilder(year, 0x06);
        builder.Body.WritePackedShortRaw(7);
        builder.Body.WriteTwoBits(0);
        builder.Body.WriteRawUInt32(0xC2123456);
        builder.Body.WriteRawByte(colorByte);
        if ((colorByte & 1) != 0)
        {
            builder.AddString("name");
        }

        if ((colorByte & 2) != 0)
        {
            builder.AddString("book");
        }

        builder.AddString("next");
        var (reader, strings) = builder.Build().OpenBody();

        var color = EntityDecoder.ReadCmc(reader, strings, year);

        Assert.Equal(new DwgStoredColor(7, 0xC2123456, colorByte), color);
        Assert.Equal(0x123456u, color.Rgb);
        Assert.Equal("next", strings.Read(reader, "TEST", year));
        Assert.Equal(strings.BodyEndBit, reader.PositionBit);
    }

    private static BitReaderMsb CountReader(uint stored)
    {
        var w = new RecordBitWriter();
        w.WriteTwoBits(0);
        w.WriteRawUInt32(stored);
        return new BitReaderMsb(w.ToArray());
    }
}
