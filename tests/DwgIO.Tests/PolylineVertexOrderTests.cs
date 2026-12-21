using DwgIO.Internal.Container;
using DwgIO.Internal.Parsing;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

public class PolylineVertexOrderTests
{
    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void ReadsOnlyCompleteVertexReferencesInStoredOrder(byte declaredCount)
    {
        var w = new RecordBitWriter();
        w.WriteRawByte(0); // Handle stream length, filled below.
        w.WriteTwoBits(0);
        w.WriteRawByte(0x10);
        w.WriteHandle(0, 0);
        w.WriteTwoBits(2); // No extended data.
        w.WriteBit(false); // No graphics.
        w.WriteTwoBits(0); // Explicit owner.
        w.WriteTwoBits(2); // No reactors.
        w.WriteBit(true); // No extension dictionary.
        w.WriteBit(false); // No AcDs data.
        w.WritePackedShortTag3();
        w.WriteTwoBits(1); // Linetype scale 1.
        w.WriteTwoBits(0); // Default linetype.
        w.WriteTwoBits(0); // Default plotstyle.
        w.WriteTwoBits(0); // Default material.
        w.WriteRawByte(0);
        w.WriteBit(false);
        w.WriteBit(false);
        w.WriteBit(false);
        w.WriteTwoBits(2);
        w.WriteRawByte(0);
        w.WriteRawByte(0); // Spline flags.
        w.WriteRawByte(1); // Closed.
        w.WriteTwoBits(1); // Owned-object count is a byte here.
        w.WriteRawByte(declaredCount);
        int start = w.BitsUsed;
        w.WriteRawByte(0x41); w.WriteRawByte(0x20); // Owner.
        w.WriteRawByte(0x51); w.WriteRawByte(0x22); // Layer.
        w.WriteRawByte(0x31); w.WriteRawByte(0x35);
        w.WriteRawByte(0x31); w.WriteRawByte(0x36);
        w.WriteRawByte(0x31); w.WriteRawByte(0x31);
        w.WriteRawByte(0x31); w.WriteRawByte(0x34); // SEQEND.
        byte[] payload = w.ToArray();
        payload[0] = (byte)(payload.Length * 8 - start);
        var info = new DwgObjectInfo
        {
            StreamOffset = 0, SizeBytes = 2, TypeCode = 0x10, Handle = 0x30,
            StreamHandle = new DwgHandle(0, 1, 0x30), BitsStart = 0, BitsLength = payload.Length,
        };
        var entity = Assert.IsType<DwgEntity>(EntityDecoder.Decode(info, payload, 2018, out var handles));
        Assert.Equal(DwgEntityKind.Polyline3d, entity.Kind);
        Assert.NotNull(entity.Geometry);
        Assert.Equal([1.0], entity.Geometry);
        Assert.Equal(declaredCount == 3 ? [0x35UL, 0x36UL, 0x31UL] : null, handles);
    }

    [Fact]
    public void Polyline3dUsesReferenceOrderNotVertexHandleOrder()
    {
        var payload = DwgDocument.AssemblePolyline3d(9, 1, [12, 14, 10, 11], Vertices());

        Assert.NotNull(payload);
        Assert.Equal([1, 2, 7, 3, 4, 0, 0, 0, 1, 9, 1, -1, 2], payload);
    }

    [Fact]
    public void Polyline3dRejectsMissingDuplicateAndForeignVertexReferences()
    {
        var vertices = Vertices();
        Assert.Null(DwgDocument.AssemblePolyline3d(9, 0, [12, 99], vertices));
        Assert.Null(DwgDocument.AssemblePolyline3d(9, 0, [12, 12], vertices));
        Assert.Null(DwgDocument.AssemblePolyline3d(9, 0, [12, 13], vertices));
        Assert.Null(DwgDocument.AssemblePolyline3d(9, 0, [12], vertices));
    }

    private static Dictionary<ulong, (ulong? Owner, DwgPoint3D Point)> Vertices() => new()
    {
        [10] = (9, new(0, 1, 9)),
        [11] = (9, new(1, -1, 2)),
        [12] = (9, new(2, 7, 3)),
        [13] = (19, new(3, 1, 2)),
        [14] = (null, new(4, 0, 0)),
    };
}
