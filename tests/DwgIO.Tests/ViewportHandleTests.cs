using DwgIO.Internal.Container;
using DwgIO.Internal.Parsing;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

public class ViewportHandleTests
{
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void ReadsOnlyCompleteFrozenLayerListsAfterCommonHandles(byte declaredCount)
    {
        var w = new RecordBitWriter();
        w.WriteRawByte(0); // Handle stream length, filled below.
        w.WriteTwoBits(0);
        w.WriteRawByte(0x22);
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

        for (int i = 0; i < 17; i++) w.WriteTwoBits(1); // Viewport doubles, all 1.
        for (int i = 0; i < 8; i++) w.WriteRawDouble(0);
        w.WriteTwoBits(2); // Circle zoom.
        w.WriteTwoBits(2); // Grid major.
        w.WriteTwoBits(1);
        w.WriteRawByte(declaredCount);
        w.WriteTwoBits(2); // Status flags.
        w.WriteBit(false); // No strings.

        int start = w.BitsUsed;
        w.WriteRawByte(0x41); w.WriteRawByte(0x20); // Owner.
        w.WriteRawByte(0x51); w.WriteRawByte(0x22); // Entity layer, not frozen.
        w.WriteRawByte(0x41); w.WriteRawByte(0x35); // Frozen layer.
        w.WriteRawByte(0xA1); w.WriteRawByte(0x30); // Relative frozen layer.
        byte[] payload = w.ToArray();
        payload[0] = (byte)(payload.Length * 8 - start);
        var info = new DwgObjectInfo
        {
            StreamOffset = 0, SizeBytes = 2, TypeCode = 0x22, Handle = 0x10,
            StreamHandle = new DwgHandle(0, 1, 0x10), BitsStart = 0, BitsLength = payload.Length,
        };

        var viewport = Assert.IsType<DwgEntity>(EntityDecoder.Decode(info, payload, year: 2018));
        Assert.Equal(0x22UL, viewport.LayerHandle);
        var data = Assert.IsType<DwgViewportData>(viewport.Viewport);
        Assert.Equal(declaredCount == 2 ? [0x35UL, 0x40UL] : [], data.FrozenLayerHandles);
    }
}
