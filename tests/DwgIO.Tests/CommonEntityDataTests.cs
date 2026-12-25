using DwgIO.Internal.Container;
using DwgIO.Internal.Parsing;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

/// <summary>
/// The common entity data differs between releases. Each record here is written in the layout of one release
/// with every release-dependent field of that release, so a field read for the wrong release moves everything
/// that follows it. Extended data, transparency and colour book references are left out.
/// </summary>
public class CommonEntityDataTests
{
    private const byte Insert = 0x07;
    private const byte LinearDimension = 0x15;
    private const ulong EntityHandle = 0x10;
    private const ulong OwnerHandle = 0x20;
    private const ulong LayerHandle = 0x22;
    private const ulong BlockHandle = 0x2A;

    [Theory]
    [InlineData(2004)] // XDic missing flag; no material, shadow, visual style or DS data fields
    [InlineData(2010)] // adds material, shadow and visual style fields
    [InlineData(2013)] // adds the DS binary data flag
    [InlineData(2018)]
    public void ReadsTheFieldsOfTheRelease(int year)
    {
        var (payload, commonEndBit) = WriteRecord(year);
        var reader = new BitReaderMsb(payload);
        ObjectRecordPreamble.ReadUpToHandle(reader, year, payload.Length * 8);

        var common = EntityDecoder.ReadCommonEntityData(reader, year, EntityHandle);

        Assert.Equal(commonEndBit, reader.PositionBit);
        Assert.Equal(
            new EntityDecoder.CommonEntityData(
                EntityMode: 0,
                ReactorCount: 1,
                NoXDictionary: false,
                ColorIndex: 5,
                HasBookColor: false,
                TrueColorRgb: 0x123456,
                LineTypeScale: 2.5,
                LineTypeFlags: 3,
                PlotStyleFlags: 3,
                MaterialFlags: year >= 2007 ? 3u : 0u,
                HasFullVisualStyle: year >= 2010,
                HasFaceVisualStyle: year >= 2010,
                HasEdgeVisualStyle: year >= 2010,
                IsInvisible: true,
                LineWeight: 35),
            common);
    }

    [Theory]
    [InlineData(2004)]
    [InlineData(2010)]
    [InlineData(2013)]
    [InlineData(2018)]
    public void KeepsTheBodyAndHandleStreamAligned(int year)
    {
        var entity = DecodeRecord(year);

        Assert.Equal([1.25, -2.5, 3.75, 1, 1, 1, 0.5, 0, 0, 1, 1, 1, 0, 0], Assert.IsType<double[]>(entity.Geometry));
        Assert.Equal(5, entity.ColorIndex);
        Assert.Equal(0x123456u, entity.TrueColorRgb);
        Assert.Equal(2.5, entity.LineTypeScale);
        Assert.Equal((short)35, entity.LineWeight);
        Assert.True(entity.IsInvisible);
        Assert.False(entity.IsModelSpace);
        Assert.Equal(OwnerHandle, entity.OwnerHandle);
        Assert.Equal(LayerHandle, entity.LayerHandle);
        // The last handle: it resolves only when every optional one before it was consumed.
        Assert.Equal(BlockHandle, entity.BlockHeaderHandle);
    }

    [Theory]
    [InlineData(2004, false, false)]
    [InlineData(2004, false, true)]
    [InlineData(2010, false, false)]
    [InlineData(2010, false, true)]
    [InlineData(2010, true, false)]
    [InlineData(2010, true, true)]
    [InlineData(2013, false, false)]
    [InlineData(2013, false, true)]
    [InlineData(2013, true, false)]
    [InlineData(2013, true, true)]
    [InlineData(2018, false, false)]
    [InlineData(2018, false, true)]
    [InlineData(2018, true, false)]
    [InlineData(2018, true, true)]
    public void ResolvesTheBlockAfterMaterialAndPlotStyleHandles(int year, bool hasMaterial, bool hasPlotStyle)
    {
        var insert = DecodeRecord(year, Insert, hasMaterial, hasPlotStyle);
        var dimension = DecodeRecord(year, LinearDimension, hasMaterial, hasPlotStyle);

        Assert.Equal(DwgEntityKind.Insert, insert.Kind);
        Assert.Equal(LayerHandle, insert.LayerHandle);
        Assert.Equal(BlockHandle, insert.BlockHeaderHandle);
        Assert.Equal(DwgEntityKind.Dimension, dimension.Kind);
        Assert.Equal(12.5, Assert.IsType<DwgDimensionData>(dimension.Dimension).ActualMeasurement);
        Assert.Equal(LayerHandle, dimension.LayerHandle);
        Assert.Equal(BlockHandle, dimension.BlockHeaderHandle);
    }

    private static DwgEntity DecodeRecord(
        int year, byte typeCode = Insert, bool hasMaterial = true, bool hasPlotStyle = true)
    {
        var (payload, _) = WriteRecord(year, typeCode, hasMaterial, hasPlotStyle);
        var info = new DwgObjectInfo
        {
            StreamOffset = 0,
            SizeBytes = 2,
            TypeCode = typeCode,
            Handle = EntityHandle,
            StreamHandle = new DwgHandle(0, 1, EntityHandle),
            BitsStart = 0,
            BitsLength = payload.Length,
        };

        return Assert.IsType<DwgEntity>(EntityDecoder.Decode(info, payload, year));
    }

    /// <summary>
    /// Writes an INSERT or linear DIMENSION record payload in the layout of <paramref name="year"/> and returns
    /// it with the bit offset at which the common entity data ends. R2004 stores no material.
    /// </summary>
    private static (byte[] Payload, int CommonEndBit) WriteRecord(
        int year, byte typeCode = Insert, bool hasMaterial = true, bool hasPlotStyle = true)
    {
        var w = new RecordBitWriter();
        int objectSizeBit = 0;
        if (year >= 2010)
        {
            w.WriteRawByte(0x80); // handle-stream size VarUInt, two bytes, patched below
            w.WriteRawByte(0);
            w.WriteTwoBits(0);    // object type: tag 00 → next byte
        }
        else
        {
            w.WriteTwoBits(1);    // object type: packed short, 8-bit form
        }

        w.WriteRawByte(typeCode);
        if (year < 2010)
        {
            objectSizeBit = w.BitsUsed;
            w.WriteRawUInt32(0);  // object size in bits, patched below
        }

        w.WriteHandle(0, 1, EntityHandle);

        // Common entity data.
        w.WriteTwoBits(2);        // no extended data
        w.WriteBit(true);         // graphics present
        if (year >= 2010)
        {
            w.WriteBits(1, 3);    // size as BLL: one byte follows
            w.WriteRawByte(2);
        }
        else
        {
            w.WriteRawUInt32(2);  // size as RL
        }

        w.WriteRawByte(0xFF);
        w.WriteRawByte(0xFF);
        w.WriteTwoBits(0);        // entity mode: an owner handle is stored
        w.WriteTwoBits(1);        // reactor count: 8-bit form
        w.WriteRawByte(1);
        w.WriteBit(false);        // an extension dictionary handle is stored
        if (year >= 2013)
        {
            w.WriteBit(true);     // has DS binary data
        }

        w.WritePackedShortRaw(0x8005); // colour: inline RGB, ACI 5
        w.WriteTwoBits(0);        // RGB: 32-bit form
        w.WriteRawUInt32(0xC2123456);
        w.WriteTwoBits(0);        // linetype scale
        w.WriteRawDouble(2.5);
        w.WriteTwoBits(3);        // linetype handle stored
        if (year >= 2007)
        {
            w.WriteTwoBits(hasMaterial ? 3u : 0u);
            w.WriteRawByte(1);    // shadow flags: unlike the flags around them, so a wrong order is noticed
        }

        w.WriteTwoBits(hasPlotStyle ? 3u : 0u);

        if (year >= 2010)
        {
            w.WriteBit(true);     // full visual style
            w.WriteBit(true);     // face visual style
            w.WriteBit(true);     // edge visual style
        }

        w.WriteTwoBits(1);        // invisibility: 8-bit form
        w.WriteRawByte(1);
        w.WriteRawByte(9);        // lineweight index of 0.35 mm
        int commonEndBit = w.BitsUsed;

        if (typeCode == Insert)
        {
            WriteInsertData(w);
        }
        else
        {
            WriteLinearDimensionData(w, year);
        }

        if (year >= 2007)
        {
            w.WriteBit(false);    // no string stream
        }

        // Handle stream.
        int dataEndBit = w.BitsUsed;
        w.WriteHandle(4, 1, OwnerHandle);
        w.WriteHandle(4, 1, 0x30); // reactor
        w.WriteHandle(3, 1, 0x31); // extension dictionary
        w.WriteHandle(5, 1, LayerHandle);
        w.WriteHandle(5, 1, 0x32); // linetype
        if (year >= 2007 && hasMaterial)
        {
            w.WriteHandle(5, 1, 0x33); // material
        }

        if (hasPlotStyle)
        {
            w.WriteHandle(5, 1, 0x34); // plot style
        }

        if (year >= 2010)
        {
            w.WriteHandle(5, 1, 0x35); // visual styles
            w.WriteHandle(5, 1, 0x36);
            w.WriteHandle(5, 1, 0x37);
        }

        if (typeCode == LinearDimension)
        {
            w.WriteHandle(5, 1, 0x38); // dimension style
        }

        w.WriteHandle(5, 1, BlockHandle);

        if (year >= 2010)
        {
            int handleStreamBits = w.BytesUsed * 8 - dataEndBit;
            w.PatchRawByte(0, (byte)(0x80 | (handleStreamBits & 0x7F)));
            w.PatchRawByte(1, (byte)(handleStreamBits >> 7));
        }
        else
        {
            w.PatchRawUInt32(objectSizeBit, (uint)dataEndBit);
        }

        return (w.ToArray(), commonEndBit);
    }

    private static void WriteInsertData(RecordBitWriter w)
    {
        foreach (double coordinate in (double[])[1.25, -2.5, 3.75])
        {
            w.WriteTwoBits(0);
            w.WriteRawDouble(coordinate);
        }

        w.WriteTwoBits(3);        // unit scale
        w.WriteTwoBits(0);        // rotation
        w.WriteRawDouble(0.5);
        w.WriteTwoBits(2);        // extrusion (0, 0, 1)
        w.WriteTwoBits(2);
        w.WriteTwoBits(1);
        w.WriteBit(false);        // no attributes
    }

    private static void WriteLinearDimensionData(RecordBitWriter w, int year)
    {
        if (year >= 2010)
        {
            w.WriteRawByte(0);    // class version
        }

        WriteZeroDoubles(w, 2);   // extrusion (0, 0, 1)
        w.WriteTwoBits(1);
        w.WriteRawDouble(0);      // text midpoint
        w.WriteRawDouble(0);
        WriteZeroDoubles(w, 1);   // elevation
        w.WriteRawByte(0);        // flags
        if (year < 2007)
        {
            w.WriteTwoBits(2);    // user text: length 0
        }

        WriteZeroDoubles(w, 6);   // text rotation, horizontal direction, insertion scale and rotation
        w.WriteTwoBits(2);        // attachment point
        w.WriteTwoBits(2);        // line spacing style
        w.WriteTwoBits(1);        // line spacing factor
        w.WriteTwoBits(0);        // measurement
        w.WriteRawDouble(12.5);
        if (year >= 2007)
        {
            w.WriteBits(0, 3);    // unknown bit and the two arrow flips
        }

        w.WriteRawDouble(0);      // block insertion point
        w.WriteRawDouble(0);
        WriteZeroDoubles(w, 11);  // three points, oblique angle and rotation
    }

    private static void WriteZeroDoubles(RecordBitWriter w, int count)
    {
        for (int i = 0; i < count; i++)
        {
            w.WriteTwoBits(2);
        }
    }
}
