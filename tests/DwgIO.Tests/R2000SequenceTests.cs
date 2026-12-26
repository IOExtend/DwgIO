using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

public class R2000SequenceTests
{
    [Theory]
    [InlineData(9, 9)]
    [InlineData(9, 4)]
    [InlineData(4, 9)]
    public void InvalidPolylineEndpointsAreNotStoredNulls(byte firstCode, byte lastCode)
    {
        var file = Drawing();
        Add3dHeader(file, 0x50, 0, 0, 0x5F, firstCode, lastCode);
        AddEntity(file, 0x06, 0x5F, 0x50);
        byte[] bytes = Build(file);
        Assert.Contains(Open(bytes).Diagnostics, d => d.Contains("entity 50:", StringComparison.Ordinal));
        Assert.Throws<DwgException>(() => Open(bytes, strict: true));
    }

    [Fact]
    public void TwoStoredNullPolylineEndpointsDescribeAnEmptySequence()
    {
        var file = Drawing();
        Add3dHeader(file, 0x50, 0, 0, 0x5F);
        AddEntity(file, 0x06, 0x5F, 0x50);
        Assert.Equal([1], Entity(Open(Build(file), strict: true), 0x50).Geometry!);
    }

    [Theory]
    [InlineData("wrong type")]
    [InlineData("missing last")]
    [InlineData("unreachable last")]
    [InlineData("missing terminator")]
    [InlineData("foreign terminator")]
    public void InvalidSequenceCannotTakeOwnerlessVerticesFromAValidPolyline(string damage)
    {
        var file = Drawing();
        const ulong first = 0x51, last = 0x52;
        if (damage == "wrong type")
            file.AddInsertRecord(0x40, block: 0x70, first, last, seqEnd: 0x4F);
        else
            Add3dHeader(file, 0x40, first, damage is "missing last" or "unreachable last" ? 0x54UL : last, 0x4F);
        if (damage != "missing terminator")
            AddEntity(file, 0x06, 0x4F, damage == "foreign terminator" ? 0x50UL : 0x40UL);
        Add3dHeader(file, 0x50, first, last, 0x5F);
        Add3dVertex(file, first, 1);
        Add3dVertex(file, last, 2);
        if (damage == "unreachable last")
            Add3dVertex(file, 0x54, 3); // the implicit link from 0x52 reaches the missing 0x53 instead
        AddEntity(file, 0x06, 0x5F, 0);

        var doc = Open(Build(file));
        Assert.Equal([1, 1, 0, 1, 2, 0, 1], Entity(doc, 0x50).Geometry!);
        string diagnostic = damage == "wrong type" ? "the stored attribute sequence cannot be followed"
            : "incomplete or inconsistent 3D polyline vertices";
        Assert.Contains(doc.Diagnostics, d => d.StartsWith($"entity 40: {diagnostic}", StringComparison.Ordinal));
        Assert.DoesNotContain(doc.Diagnostics, d => d.StartsWith("entity 50:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ConflictingValidSequencesDoNotAssignOwnerlessVerticesOrTerminatorsByRecordOrder(bool reverse, bool sharedTerminator)
    {
        var file = Drawing();
        const ulong first = 0x51, last = 0x52;
        ulong[] parents = reverse ? [0x60, 0x50] : [0x50, 0x60];
        Add3dHeader(file, parents[0], first, last, 0x5F);
        Add3dHeader(file, parents[1], sharedTerminator ? 0UL : first, sharedTerminator ? 0UL : last,
            sharedTerminator ? 0x5FUL : 0x6FUL);
        Add3dVertex(file, first, 1);
        Add3dVertex(file, last, 2);
        AddEntity(file, 0x06, 0x5F, 0);
        if (!sharedTerminator)
            AddEntity(file, 0x06, 0x6F, 0);

        byte[] bytes = Build(file);
        var doc = Open(bytes);
        Assert.All(parents, parent =>
        {
            Assert.Equal([1], Entity(doc, parent).Geometry!);
            Assert.Contains(doc.Diagnostics, d => d.StartsWith($"entity {parent:X}:", StringComparison.Ordinal));
        });
        Assert.Throws<DwgException>(() => Open(bytes, strict: true));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0x50)]
    public void Stored2dSequenceDoesNotDependOnPhysicalVertexOrder(ulong owner)
    {
        var file = Drawing();
        Add2dVertex(file, 0x52, owner, 2);
        Add2dHeader(file, 0x50, 0x51, 0x52, 0x5F);
        Add2dVertex(file, 0x51, owner, 1);
        AddEntity(file, 0x06, 0x5F, 0x50);

        var polyline = Entity(Open(Build(file), strict: true), 0x50);
        Assert.Equal([0, 0, 1, 0, 0, 2, 0, 0], polyline.Geometry!);
        Assert.Equal([0x51UL, 0x52UL, 0x5FUL], polyline.Polyline2dChildHandles!);
    }

    [Fact]
    public void RecordOrderFallbackDoesNotReuseAnotherPolylinesStoredVertices()
    {
        var file = Drawing();
        Add2dHeader(file, 0x40, 0x51, 0x53, 0x4F); // missing last vertex
        Add2dVertex(file, 0x51, 0, 1);
        Add2dVertex(file, 0x52, 0, 2);
        AddEntity(file, 0x06, 0x4F, 0x40);
        Add2dHeader(file, 0x50, 0x51, 0x52, 0x5F);
        AddEntity(file, 0x06, 0x5F, 0x50);

        var doc = Open(Build(file));
        Assert.Equal([0, 0], Entity(doc, 0x40).Geometry!);
        Assert.Equal([0, 0, 1, 0, 0, 2, 0, 0], Entity(doc, 0x50).Geometry!);
        Assert.StartsWith("entity 40:", Assert.Single(doc.Diagnostics), StringComparison.Ordinal);
    }

    [Fact]
    public void StoredPolyfaceSequenceFollowsItsVerticesFacesAndTerminator()
    {
        var file = Drawing();
        AddPolyfaceHeader(file, 0x50, 0x51, 0x54, 0x5F);
        AddPolyfaceVertex(file, 0x51, 0x50, 1, 2, 3);
        AddPolyfaceVertex(file, 0x52, 0x50, 4, 5, 6);
        AddPolyfaceVertex(file, 0x53, 0x50, 7, 8, 9);
        AddPolyfaceFace(file, 0x54, 0x50, 1, -2, 3, 0);
        AddEntity(file, 0x06, 0x5F, 0x50);

        var doc = Open(Build(file), strict: true);

        Assert.Empty(doc.Diagnostics);
        var mesh = Assert.IsType<DwgPolyfaceMeshData>(Entity(doc, 0x50).PolyfaceMesh);
        Assert.Equal(3, mesh.DeclaredVertexCount);
        Assert.Equal(1, mesh.DeclaredFaceCount);
        Assert.Equal([new(1.0, 2.0, 3.0), new(4.0, 5.0, 6.0), new(7.0, 8.0, 9.0)], mesh.Vertices);
        Assert.Equal([new DwgPolyfaceFace(1, -2, 3, 0)], mesh.Faces);
    }

    private static FlatDrawingBuilder Drawing()
    {
        var file = new FlatDrawingBuilder("AC1015", 3);
        file.AddSection(0, new byte[4]);
        file.AddSection(1, new byte[4]);
        return file;
    }

    private static byte[] Build(FlatDrawingBuilder file)
    {
        file.Map.Sort((a, b) => a.Handle.CompareTo(b.Handle));
        file.AddMap();
        return file.Build();
    }

    private static DwgDocument Open(byte[] bytes, bool strict = false)
    {
        using var stream = new MemoryStream(bytes);
        return DwgDocument.Open(stream, options: new()
        {
            ReadHeader = false, ReadMetadata = false, ReadClasses = false, Strict = strict, VerifyChecksums = true,
        });
    }

    private static DwgEntity Entity(DwgDocument doc, ulong handle) => Assert.Single(doc.Entities, e => e.Handle == handle);

    private static void Add2dHeader(FlatDrawingBuilder file, ulong handle, ulong first, ulong last, ulong end) =>
        AddEntity(file, 0x0F, handle, 0, body: w =>
        {
            w.WriteTwoBits(2); // flags
            w.WriteTwoBits(2); // curve type
            w.WriteBits(0b1010, 4); // widths
            w.WriteBit(true); // default thickness
            w.WriteTwoBits(2); // elevation
            w.WriteBit(true); // default extrusion
        }, references: [(4, first), (4, last), (3, end)]);

    private static void Add3dHeader(FlatDrawingBuilder file, ulong handle, ulong first, ulong last, ulong end,
        byte firstCode = 4, byte lastCode = 4) => AddEntity(file, 0x10, handle, 0, body: w =>
        {
            w.WriteRawByte(0); // curve type
            w.WriteRawByte(1); // closed
        }, references: [(firstCode, first), (lastCode, last), (3, end)]);

    private static void Add3dVertex(FlatDrawingBuilder file, ulong handle, double x) => AddEntity(file, 0x0B, handle, 0, body: w =>
    {
        w.WriteRawByte(32);
        Point(w, x, zeroZ: false);
    });

    private static void AddPolyfaceHeader(FlatDrawingBuilder file, ulong handle, ulong first, ulong last, ulong end) =>
        AddEntity(file, 0x1D, handle, 0, body: w =>
        {
            w.WritePackedShortRaw(3); // vertex count
            w.WritePackedShortRaw(1); // face count
        }, references: [(4, first), (4, last), (3, end)]);

    private static void AddPolyfaceVertex(FlatDrawingBuilder file, ulong handle, ulong owner, double x, double y, double z) =>
        AddEntity(file, 0x0D, handle, owner, body: w =>
        {
            w.WriteRawByte(64); // DXF 70 vertex flags
            PackedDouble(w, x);
            PackedDouble(w, y);
            PackedDouble(w, z);
        });

    private static void AddPolyfaceFace(FlatDrawingBuilder file, ulong handle, ulong owner, short v1, short v2, short v3, short v4) =>
        AddEntity(file, 0x0E, handle, owner, body: w =>
        {
            w.WritePackedShortRaw(unchecked((ushort)v1));
            w.WritePackedShortRaw(unchecked((ushort)v2));
            w.WritePackedShortRaw(unchecked((ushort)v3));
            w.WritePackedShortRaw(unchecked((ushort)v4));
        });

    private static void PackedDouble(RecordBitWriter w, double value)
    {
        w.WriteTwoBits(0);
        w.WriteRawDouble(value);
    }

    private static void Add2dVertex(FlatDrawingBuilder file, ulong handle, ulong owner, double x) =>
        AddEntity(file, 0x0A, handle, owner, body: w =>
        {
            w.WriteRawByte(0);
            Point(w, x, zeroZ: true);
            w.WriteBits(0b10101010, 8); // zero widths, bulge and tangent
        });

    private static void Point(RecordBitWriter w, double x, bool zeroZ)
    {
        w.WriteTwoBits(0);
        w.WriteRawDouble(x);
        w.WriteTwoBits(2);
        w.WriteTwoBits(zeroZ ? 2u : 1u);
    }

    private static void AddEntity(FlatDrawingBuilder file, ushort type, ulong handle, ulong owner,
        Action<RecordBitWriter>? body = null, (byte Code, ulong Target)[]? references = null)
    {
        var record = new RecordBitWriter();
        record.WriteRecord(w =>
        {
            w.WritePackedShortRaw(type);
            int size = w.BitsUsed;
            w.WriteRawUInt32(0);
            w.WriteHandle(0, 1, handle);
            w.WriteTwoBits(2); // no extended data
            w.WriteBit(false); // no preview
            w.WriteTwoBits(0); // explicit owner slot
            w.WriteTwoBits(2); // no reactors
            w.WriteBit(true); // links are implicit
            w.WriteTwoBits(2); // colour
            w.WriteTwoBits(1); // linetype scale
            w.WriteBits(0, 4); // linetype and plot-style flags
            w.WriteTwoBits(2); // visible
            w.WriteRawByte(29); // lineweight
            body?.Invoke(w);
            w.PatchRawUInt32(size, (uint)w.BitsUsed);
            w.WriteHandle(4, 1, owner);
            w.WriteHandle(3, 0, 0); // extension dictionary
            w.WriteHandle(5, 0, 0); // layer
            foreach (var (code, target) in references ?? [])
                w.WriteHandle(code, 1, target);
        }, handleSizeBytes: 0);
        file.Map.Add((handle, file.Position));
        file.AddBytes(record.ToArray());
    }
}
