using DwgIO.Internal.Parsing;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

public class EntityRecordBuilderTests
{
    private const byte LinearDimension = 0x15;
    private const ulong BlockHandle = 0x1A2B;

    public static TheoryData<int> Years => new() { 2004, 2007, 2010, 2013, 2018 };

    [Theory]
    [MemberData(nameof(Years))]
    public void ALinearDimensionDecodesWithItsTextPointsAndHandles(int year)
    {
        var entity = LinearDimensionRecord(year, "about 5").Decode();

        Assert.Equal(DwgEntityKind.Dimension, entity.Kind);
        Assert.Equal(EntityRecordBuilder.OwnerHandle, entity.OwnerHandle);
        Assert.Equal(EntityRecordBuilder.LayerHandle, entity.LayerHandle);
        Assert.Equal(BlockHandle, entity.BlockHeaderHandle); // the last reference of the record
        var dimension = Assert.IsType<DwgDimensionData>(entity.Dimension);
        Assert.Equal("about 5", dimension.UserText);
        Assert.Equal(12.5, dimension.ActualMeasurement);
        Assert.Equal(new DwgPoint2D(1.5, 2.5), dimension.TextMidPoint);
        Assert.Equal(new DwgPoint3D(10, 11, 12), dimension.XLine1Point);
        Assert.Equal(new DwgPoint3D(20, 21, 22), dimension.XLine2Point);
        Assert.Equal(new DwgPoint3D(30, 31, 32), dimension.DefinitionPoint);
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void TheDimensionBodyEndsWhereTheRecordSaysItEnds(int year)
    {
        // The second text needs the extended length of the string stream (32768 bits and more).
        foreach (string text in (string[])["about 5", new string('x', 3000)])
        {
            var record = LinearDimensionRecord(year, text);
            var (reader, strings) = record.OpenBody();

            Assert.Equal(record.BodyStartBit, reader.PositionBit);
            Assert.Equal(record.BodyEndBit, strings.BodyEndBit);
            EntityDecoder.DecodeDimension(reader, strings, EntityDecoder.DimensionVariant.Linear, year, out var dimension);

            Assert.Equal(text, dimension.UserText);
            Assert.Equal(strings.BodyEndBit, reader.PositionBit);
        }
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void ABodyWithoutStringsEndsBeforeTheHasStringsBit(int year)
    {
        var builder = new EntityRecordBuilder(year, 0x06);
        builder.Body.WriteBits(0x1FF, 9); // set bits, so an end that is one bit off is noticed
        var record = builder.Build();

        var (_, strings) = record.OpenBody();

        Assert.Equal(record.BodyStartBit + 9, strings.BodyEndBit);
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void AClassCodeIsKept(int year)
    {
        var entity = new EntityRecordBuilder(year, 503).Build().Decode("SOME_CLASS");

        Assert.Equal(503, entity.TypeCode);
        Assert.Equal("SOME_CLASS", entity.TypeName);
        Assert.Equal(DwgEntityKind.Unknown, entity.Kind);
    }

    private static EntityRecord LinearDimensionRecord(int year, string text)
    {
        var builder = new EntityRecordBuilder(year, LinearDimension);
        var w = builder.Body;
        if (year >= 2010)
        {
            w.WriteRawByte(0); // class version
        }

        WriteDoubles(w, 0, 0, 1); // extrusion
        w.WriteRawDouble(1.5); // text midpoint
        w.WriteRawDouble(2.5);
        WriteDoubles(w, 3); // elevation
        w.WriteRawByte(0); // flags
        builder.AddString(text);
        WriteDoubles(w, 0, 0, 1, 1, 1, 0); // text rotation, horizontal direction, block scale and rotation
        w.WritePackedShortRaw(5); // attachment point
        w.WritePackedShortRaw(1); // line spacing style
        WriteDoubles(w, 1, 12.5); // line spacing factor, measurement
        if (year >= 2007)
        {
            w.WriteBits(0, 3); // unknown bit and the two arrow flips
        }

        w.WriteRawDouble(0); // block insertion point
        w.WriteRawDouble(0);
        WriteDoubles(w, 10, 11, 12, 20, 21, 22, 30, 31, 32, 0, 0.5); // three points, oblique angle, rotation
        return builder.AddHandle(5, 0x38).AddHandle(5, BlockHandle).Build();
    }

    private static void WriteDoubles(RecordBitWriter w, params double[] values)
    {
        foreach (double value in values)
        {
            w.WriteTwoBits(0);
            w.WriteRawDouble(value);
        }
    }
}
