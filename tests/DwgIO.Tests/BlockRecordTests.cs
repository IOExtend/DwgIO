using DwgIO.Internal.Parsing;
using DwgIO.Model;
using DwgIO.Scene;
using IOScene;
using Xunit;

namespace DwgIO.Tests;

public class BlockRecordTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void R2004Block_ReadsXrefIndexAndOwnedEntityHandles(bool hasExtensionDictionary, bool flag64)
    {
        const byte blockHandle = 0x40;
        const byte layoutHandle = 0x22;
        var writer = new RecordBitWriter();
        writer.WritePackedShortRaw(BlockRecordParser.BlockRecordTypeCode);
        int objectSizeBit = writer.BitsUsed;
        writer.WriteRawUInt32(0);
        WritePointer(0, blockHandle);
        writer.WriteTwoBits(2); // end of XDATA
        writer.WriteTwoBits(2); // zero reactors
        writer.WriteBit(!hasExtensionDictionary);
        writer.WritePackedShortRaw(2);
        writer.WriteRawByte((byte)'*');
        writer.WriteRawByte((byte)'U');
        writer.WriteBit(flag64);
        writer.WritePackedShortRaw(2); // R2004 stores xref index + 1 for either flag value.
        writer.WriteBit(true); // xref dependent
        writer.WriteBit(true); // anonymous
        writer.WriteBit(true); // has attributes
        writer.WriteBit(false); // is XREF
        writer.WriteBit(false); // is XREF overlay
        writer.WriteBit(true); // loaded
        writer.WriteTwoBits(1);
        writer.WriteRawByte(2); // owned object count
        writer.WriteTwoBits(1); // base X = 1
        writer.WriteTwoBits(0);
        writer.WriteRawDouble(-2.5); // base Y
        writer.WriteTwoBits(2); // base Z
        writer.WriteTwoBits(2); // empty XREF path
        writer.WriteRawByte(1); // one insert references this definition
        writer.WriteRawByte(0); // insert count terminator
        writer.WriteTwoBits(2); // empty description
        writer.WriteTwoBits(2); // no preview
        writer.PatchRawUInt32(objectSizeBit, (uint)writer.BitsUsed);

        WritePointer(4, 0x01); // BLOCK_CONTROL
        if (hasExtensionDictionary)
        {
            WritePointer(3, 0x42);
        }
        writer.WriteHandle(code: 5, count: 0); // NULL
        WritePointer(3, 0x43); // BLOCK
        WritePointer(3, 0x44); // first owned entity
        WritePointer(3, 0x45); // second owned entity
        WritePointer(3, 0x46); // ENDBLK
        WritePointer(4, 0x47); // INSERT that references the block
        WritePointer(5, layoutHandle);

        byte[] payload = writer.ToArray();
        var info = new DwgObjectInfo
        {
            StreamOffset = 0,
            SizeBytes = (uint)payload.Length,
            TypeCode = BlockRecordParser.BlockRecordTypeCode,
            Handle = blockHandle,
            StreamHandle = new DwgHandle(0, 1, blockHandle),
            BitsStart = 0,
            BitsLength = payload.Length,
        };
        var block = BlockRecordParser.Parse(info, payload, year: 2004, codepage: 30, knownLayoutHandles: new HashSet<ulong> { layoutHandle });

        Assert.Equal("*U", block.Name);
        Assert.True(block.IsAnonymous);
        Assert.True(block.HasAttributes);
        Assert.Equal(new DwgPoint3D(1, -2.5, 0), block.BasePoint);
        Assert.False(block.IsXref);
        Assert.Equal((ulong)layoutHandle, block.LayoutHandle);
        Assert.Collection(block.OwnedEntityHandles, h => Assert.Equal(0x44UL, h), h => Assert.Equal(0x45UL, h));

        void WritePointer(byte code, byte handle)
        {
            writer.WriteRawByte((byte)((code << 4) | 1));
            writer.WriteRawByte(handle);
        }
    }

    [Fact]
    public void BlockRecord_NonzeroBasePointPlacesEachInsertInWorldSpace()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing("nonzero-block-base-ac1032.dwg"));
        var block = Assert.Single(doc.Blocks, b => b.Name == "Marker");
        Assert.Equal(new DwgPoint3D(1, -2, 3), block.BasePoint);

        var scene = DwgSceneReader.Read(doc,
            new DwgSceneOptions { ModelKey = "nonzero-block-base", LengthUnit = "m" }).Document;
        (Vector3d Start, Vector3d End)[] expected =
        [
            (new(10, 20, 30), new(12, 21, 31)),
            (new(40, 50, 60), new(37, 54, 64)),
            (new(70, 80, 90), new(72, 81, 91)),
        ];

        Assert.Equal(expected.Length, scene.Instances.Count);
        var geometries = scene.Geometries.ToDictionary(g => g.Id);
        foreach (var (start, end) in expected)
        {
            var line = Assert.Single(scene.Instances.Select(i => geometries[i.GeometryId]),
                g => (g.Vertices[0] - start).Length < 1e-9);
            Assert.Equal(SceneTopology.Lines, line.Topology);
            Assert.Equal(2, line.Vertices.Count);
            Assert.True((line.Vertices[1] - end).Length < 1e-9);
        }
    }
}
