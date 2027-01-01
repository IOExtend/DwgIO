using System.Text.Json;
using DwgIO.Dxf;
using DwgIO.Internal.Container;
using DwgIO.Internal.Parsing;
using DwgIO.Json;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

/// <summary>Synthetic entity records, bit-built, exercising the common entity data (#40).</summary>
public class EntityColourTests
{
    [Fact]
    public void ShortConstantColour256_DecodesAsByLayer()
    {
        var entity = DecodeLine(writer => writer.WritePackedShortTag3(), expectTransparency: false);

        Assert.Equal(256, entity.ColorIndex);
        Assert.Null(entity.Transparency);
    }

    [Fact]
    public void FullWidthColour0x2100_DecodesAsByLayerWithTransparency()
    {
        var entity = DecodeLine(writer => writer.WritePackedShortRaw(0x2100), expectTransparency: true);

        // 0x2100 = index 256 in the low 9 bits, transparency flag in the upper byte.
        Assert.Equal(256, entity.ColorIndex);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(0x02000080u)]
    [InlineData(0xFFFFFFFFu)]
    public void TransparencyFollowsTrueColourWithoutShiftingTheLine(uint word)
    {
        var entity = DecodeLine(writer =>
        {
            writer.WritePackedShortRaw(0xA005);
            writer.WriteTwoBits(0);
            writer.WriteRawUInt32(0xC2123456);
        }, expectTransparency: true, withHandles: true, word: word);

        Assert.Equal(5, entity.ColorIndex);
        Assert.Equal(0x123456u, entity.TrueColorRgb);
        Assert.Equal(word, entity.Transparency);
        Assert.Equal(1d, entity.LineTypeScale);
        Assert.Equal(0x22UL, entity.LayerHandle);
        Assert.Equal(new double[] { 1, 2, 0, 1, 2, 0 }, entity.Geometry);
    }

    [Fact]
    public void ReservedTransparencyTagDoesNotInventZeroOrShiftGeometry()
    {
        var messages = new List<string>();
        var entity = DecodeLine(writer => writer.WritePackedShortRaw(0x2100), expectTransparency: true,
            withHandles: true, transparencyTag: 3, report: messages.Add);

        Assert.Null(entity.Transparency);
        Assert.Contains(messages, message => message.Contains("transparency", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(256, entity.ColorIndex);
        Assert.Equal(1d, entity.LineTypeScale);
        Assert.Equal(0x22UL, entity.LayerHandle);
        Assert.Equal(new double[] { 1, 2, 0, 1, 2, 0 }, entity.Geometry);
    }

    [Fact]
    public void FullWidthColourWithTransparencyKeepsTheIndexByte()
    {
        // 0x2005 = transparency flag (raw bit 13) plus index 5 in the low 9 bits.
        var entity = DecodeLine(writer => writer.WritePackedShortRaw(0x2005), expectTransparency: true);

        Assert.Equal(5, entity.ColorIndex);
    }

    [Theory]
    [InlineData(0xC02A, false)]
    [InlineData(0xE02A, true)]
    public void ColourBookReference_DoesNotShiftLayerHandle(ushort colour, bool transparency)
    {
        var layers = new Dictionary<ulong, DwgLayerInfo>
        {
            [0x22] = new() { Handle = 0x22, Name = "Walls", ColorIndex = 3 },
        };
        var entity = DecodeLine(writer => writer.WritePackedShortRaw(colour), transparency, withBookReference: true, layers);
        Assert.Equal(42, entity.ColorIndex);
        Assert.Null(entity.TrueColorRgb);
        Assert.Equal(transparency ? 0u : (uint?)null, entity.Transparency);
        Assert.Equal(0x20UL, entity.OwnerHandle);
        Assert.Equal(0x21UL, entity.ColorBookHandle);
        Assert.Equal(0x22UL, entity.LayerHandle);
        Assert.Equal("Walls", entity.LayerName);
        Assert.Equal(3, entity.LayerColorIndex);
        Assert.Equal(new double[] { 1, 2, 0, 1, 2, 0 }, entity.Geometry);
    }

    [Fact]
    public void IndexedColour_ReadsLayerWithoutColourBookHandle()
    {
        var entity = DecodeLine(writer => writer.WritePackedShortRaw(42), expectTransparency: false, withHandles: true);
        Assert.Equal(42, entity.ColorIndex);
        Assert.Null(entity.ColorBookHandle);
        Assert.Equal(0x20UL, entity.OwnerHandle);
        Assert.Equal(0x22UL, entity.LayerHandle);
    }

    [Fact]
    public void Exports_KeepColourAndTransparencySeparate()
    {
        var document = new DwgDocument(
            "synthetic.dwg",
            new DwgFileHeader
            {
                Version = new DwgVersionInfo
                {
                    Magic = "AC1024",
                    Release = "R2010",
                    Family = DwgContainerFamily.R2004Family,
                    Year = 2010,
                },
                MaintenanceVersion = 0,
                PreviewOffset = 0,
                Codepage = 30,
            },
            [
                new DwgEntity { Handle = 0x2A, TypeCode = 0x13, TypeName = "LINE", Kind = DwgEntityKind.Line, Geometry = [0, 0, 0, 1, 0, 0], ColorIndex = 0 },
                new DwgEntity { Handle = 0x2B, TypeCode = 0x13, TypeName = "LINE", Kind = DwgEntityKind.Line, Geometry = [0, 0, 0, 2, 0, 0], ColorIndex = 256, Transparency = 0 },
                new DwgEntity { Handle = 0x2C, TypeCode = 0x13, TypeName = "LINE", Kind = DwgEntityKind.Line, Geometry = [0, 0, 0, 3, 0, 0], ColorIndex = 42, Transparency = uint.MaxValue, ColorBookHandle = 0x21, LayerHandle = 0x22 },
                new DwgEntity { Handle = 0x2D, TypeCode = 0x13, TypeName = "LINE", Kind = DwgEntityKind.Line, Geometry = [0, 0, 0, 4, 0, 0], Transparency = 0x01000000 },
                new DwgEntity { Handle = 0x2E, TypeCode = 0x13, TypeName = "LINE", Kind = DwgEntityKind.Line, Geometry = [0, 0, 0, 5, 0, 0], Transparency = 0x02000096 },
                new DwgEntity { Handle = 0x2F, TypeCode = 0x13, TypeName = "LINE", Kind = DwgEntityKind.Line, Geometry = [0, 0, 0, 6, 0, 0], Transparency = 0x02000000 },
            ]);

        using var stream = new MemoryStream();
        DwgJsonExporter.Write(document, stream, DwgJsonExportOptions.Default);

        using var json = JsonDocument.Parse(stream.ToArray());
        var entities = json.RootElement.GetProperty("entities");
        Assert.Equal(0, entities[0].GetProperty("colorIndex").GetInt32());
        Assert.Equal(256, entities[1].GetProperty("colorIndex").GetInt32());
        Assert.False(entities[0].TryGetProperty("transparency", out _));
        Assert.Equal(0u, entities[1].GetProperty("transparency").GetUInt32());
        Assert.Equal(uint.MaxValue, entities[2].GetProperty("transparency").GetUInt32());
        Assert.False(entities[0].TryGetProperty("colorBookHandle", out _));
        Assert.Equal("21", entities[2].GetProperty("colorBookHandle").GetString());
        Assert.Equal("22", entities[2].GetProperty("layerHandle").GetString());
        Assert.False(entities[2].TryGetProperty("trueColorRgb", out _));

        string[] expected = ["16777216", "33554582", "33554432"];
        foreach (bool whole in new[] { false, true })
        {
            using var output = new MemoryStream();
            if (whole) DwgDxfExporter.WriteDrawing(document, output);
            else DwgDxfExporter.Write(document, output);
            string[] lines = System.Text.Encoding.UTF8.GetString(output.ToArray()).Split("\r\n");
            var values = lines.Chunk(2).Where(pair => pair[0].Trim() == "440").Select(pair => pair[1]);
            Assert.Equal(expected, values);
        }
    }

    [Theory]
    [InlineData(0x03000080u, "33554560")]
    [InlineData(0x03000000u, "33554432")]
    [InlineData(0x02000080u, "33554560")]
    [InlineData(0u, null)]
    public void Exports_TranslateDwgLineAlphaToDxfWithoutChangingJson(uint word, string? group440)
    {
        var layer = new DwgLayerInfo { Handle = 0x22, Name = "Walls", ColorIndex = 3 };
        var entity = DecodeLine(writer => writer.WritePackedShortRaw(0x2100), expectTransparency: true,
            layers: new Dictionary<ulong, DwgLayerInfo> { [layer.Handle] = layer }, withHandles: true, word: word,
            modelSpace: true);
        var document = DxfDrawingExportTests.Drawing([entity], layers: [layer]);

        using var jsonOutput = new MemoryStream();
        DwgJsonExporter.Write(document, jsonOutput, DwgJsonExportOptions.Default);
        using var json = JsonDocument.Parse(jsonOutput.ToArray());
        Assert.Equal(word, json.RootElement.GetProperty("entities")[0].GetProperty("transparency").GetUInt32());

        foreach (bool whole in new[] { false, true })
        {
            using var output = new MemoryStream();
            if (whole) DwgDxfExporter.WriteDrawing(document, output);
            else DwgDxfExporter.Write(document, output);
            output.Position = 0;
            var line = Assert.Single(DxfReader.Read(output).Entities);
            Assert.Equal("LINE", line.Type);
            Assert.Equal("Walls", line.Value(8));
            Assert.Equal(new DxfPoint(1, 2, 0), line.Point());
            Assert.Equal(group440 is null ? [] : new[] { group440 }, line.Values(440));
        }
    }

    [Fact]
    public void Exports_TakeRebuiltVertexTransparencyFromItsOwnSourceRecord()
    {
        static DwgEntity Vertex(ulong handle, ushort type, ulong owner, uint? transparency) => new()
        {
            Handle = handle,
            TypeCode = type,
            TypeName = "VERTEX",
            Kind = DwgEntityKind.Vertex,
            OwnerHandle = owner,
            Transparency = transparency,
        };

        var polyline2d = new DwgEntity
        {
            Handle = 0x10,
            TypeCode = 0x0F,
            TypeName = "POLYLINE_2D",
            Kind = DwgEntityKind.Polyline,
            Geometry = [0, 0, 1, 0, 0, 2, 0, 0, 3, 0, 0],
            Transparency = 0x02000096,
            Polyline2dFlags = 0,
            Polyline2dCurveType = 0,
            Polyline2dVertexFlags = [0, 0, 0],
            Polyline2dChildHandles = [0x11, 0x12, 0x13, 0x19],
        };
        var polyline3d = new DwgEntity
        {
            Handle = 0x20,
            TypeCode = 0x10,
            TypeName = "POLYLINE_3D",
            Kind = DwgEntityKind.Polyline3d,
            Geometry = [0, 1, 0, 0, 2, 0, 0, 3, 0, 0],
            Transparency = 0x02000096,
            Polyline3dChildHandles = [0x21, 0x22, 0x23, 0x29],
        };
        var polyface = new DwgEntity
        {
            Handle = 0x30,
            TypeCode = 0x1D,
            TypeName = "POLYLINE_PFACE",
            Kind = DwgEntityKind.PolyfaceMesh,
            Transparency = 0x02000096,
            AssembledChildHandles = [0x31, 0x32, 0x33, 0x34, 0x39],
            PolyfaceMesh = new DwgPolyfaceMeshData
            {
                Vertices = [new(0, 0, 0), new(1, 0, 0), new(0, 1, 0)],
                Faces = [new DwgPolyfaceFace(1, 2, 3, 0)],
            },
        };
        DwgEntity PolygonMesh(ulong handle, ulong[] children) => new()
        {
            Handle = handle,
            TypeCode = 0x1E,
            TypeName = "POLYLINE_MESH",
            Kind = DwgEntityKind.PolygonMesh,
            Transparency = 0x02000096,
            AssembledChildHandles = children,
            PolygonMesh = new DwgPolygonMeshData
            {
                MVertexCount = 2,
                NVertexCount = 1,
                Vertices = [new(0, 0, 0), new(1, 0, 0)],
                VertexFlags = [0, 0],
            },
        };

        var document = new DwgDocument(
            "synthetic.dwg",
            new DwgFileHeader
            {
                Version = new DwgVersionInfo
                {
                    Magic = "AC1032",
                    Release = "R2018",
                    Family = DwgContainerFamily.R2004Family,
                    Year = 2018,
                },
                MaintenanceVersion = 0,
                PreviewOffset = 0,
                Codepage = 30,
            },
            [
                polyline2d, polyline3d, polyface,
                PolygonMesh(0x40, [0x41, 0x42, 0x49]),
                PolygonMesh(0x50, [0x51, 0x52, 0x59]), // 0x51 is not in the drawing.
                Vertex(0x11, 0x0A, 0x10, 0x02000010), Vertex(0x12, 0x0A, 0x10, null), Vertex(0x13, 0x0A, 0x10, 0),
                // 0x21 is not in the drawing and 0x22 belongs to another polyline.
                Vertex(0x22, 0x0B, 0x10, 0x02000020), Vertex(0x23, 0x0B, 0x20, 0x02000030),
                Vertex(0x31, 0x0D, 0x30, 0x02000040), Vertex(0x32, 0x0E, 0x30, 0x02000050),
                Vertex(0x33, 0x0D, 0x30, null), Vertex(0x34, 0x0D, 0x30, 0x02000060),
                Vertex(0x41, 0x0C, 0x40, null), Vertex(0x42, 0x0C, 0x40, 0x01000000),
                Vertex(0x52, 0x0C, 0x50, 0x02000070),
            ]);

        string?[] polylines = ["33554448", null, null, null, null, "33554480"];
        string?[] meshes = ["33554496", null, "33554528", "33554512", null, "16777216", null, null];
        foreach (bool whole in new[] { false, true })
        {
            using var output = new MemoryStream();
            if (whole) DwgDxfExporter.WriteDrawing(document, output);
            else DwgDxfExporter.Write(document, output);
            string[] lines = System.Text.Encoding.UTF8.GetString(output.ToArray()).Split("\r\n");
            var values = new List<string?>();
            bool inVertex = false;
            foreach (var pair in lines.Chunk(2).Where(pair => pair.Length == 2))
            {
                if (pair[0].Trim() == "0")
                {
                    inVertex = pair[1] == "VERTEX";
                    if (inVertex) values.Add(null);
                }
                else if (inVertex && pair[0].Trim() == "440")
                {
                    values[^1] = pair[1];
                }
            }

            // Only the whole-drawing export writes meshes.
            Assert.Equal(whole ? [.. polylines, .. meshes] : polylines, values);
        }
    }

    private static DwgEntity DecodeLine(Action<RecordBitWriter> writeColour, bool expectTransparency,
        bool withBookReference = false, IReadOnlyDictionary<ulong, DwgLayerInfo>? layers = null, bool withHandles = false, uint? word = null,
        uint transparencyTag = 2, Action<string>? report = null, bool modelSpace = false)
    {
        var writer = new RecordBitWriter();
        writer.WriteRawByte(0x00);              // R2010+ record-size VarUInt placeholder
        writer.WriteTwoBits(0);                 // object type: tag 00 → next byte
        writer.WriteRawByte(0x13);              // LINE
        writer.WriteHandle(code: 0, count: 0);  // handle 0
        writer.WriteTwoBits(2);                 // extended data: packed short tag 10 → 0 (end)
        writer.WriteBit(false);                 // no graphics preview
        writer.WriteTwoBits(modelSpace ? 2u : 0u); // direct model space or explicit owner
        writer.WriteTwoBits(2);                 // reactors: packed int tag 10 → 0
        writer.WriteBit(withBookReference || withHandles); // no extension dictionary for the complete handle stream
        writer.WriteBit(false);                 // no AcDs data (R2013+)
        writeColour(writer);
        if (word is uint raw)
        {
            writer.WriteTwoBits(0);
            writer.WriteRawUInt32(raw);
        }
        else if (expectTransparency)
        {
            writer.WriteTwoBits(transparencyTag);
        }

        writer.WriteTwoBits(1);                 // linetype scale: packed double tag 01 → 1.0
        writer.WriteTwoBits(0);                 // linetype flags
        writer.WriteTwoBits(0);                 // plot-style flags
        writer.WriteTwoBits(0);                 // material flag (R2007+)
        writer.WriteRawByte(0);                 // shadow flags (R2007+)
        writer.WriteBit(false);                 // full visual style (R2010+)
        writer.WriteBit(false);                 // face visual style
        writer.WriteBit(false);                 // edge visual style
        writer.WriteTwoBits(2);                 // invisibility → 0
        writer.WriteRawByte(0);                 // lineweight
        // LINE body
        writer.WriteBit(true);                  // z is zero
        writer.WriteRawDouble(1.0);
        writer.WriteTwoBits(0);                 // end x = start x
        writer.WriteRawDouble(2.0);
        writer.WriteTwoBits(0);                 // end y = start y
        writer.WriteBit(true);                  // thickness → 0.0
        writer.WriteBit(true);                  // extrusion → default

        int handleBits = 0;
        if (withBookReference || withHandles)
        {
            writer.WriteBit(false); // R2010+ record string-stream marker (no strings)
            int start = writer.BitsUsed;
            if (!modelSpace)
            {
                writer.WriteRawByte(0x41); writer.WriteRawByte(0x20); // owner pointer
            }
            if (withBookReference)
            {
                writer.WriteRawByte(0x51); writer.WriteRawByte(0x21); // color book pointer
            }
            writer.WriteRawByte(0x51); writer.WriteRawByte(0x22); // layer pointer
            handleBits = writer.BitsUsed - start + (8 - writer.BitsUsed % 8) % 8;
        }
        byte[] payload = writer.ToArray();
        payload[0] = (byte)handleBits;
        var info = new DwgObjectInfo
        {
            StreamOffset = 0,
            SizeBytes = 2,
            TypeCode = 0x13,
            Handle = 0x10,
            StreamHandle = new DwgHandle(0, 1, 0x10),
            BitsStart = 0,
            BitsLength = (writer.BitsUsed + 7) / 8,
        };

        var entity = EntityDecoder.Decode(info, payload, 2018, out _, out _, report: report, layersByHandle: layers);
        Assert.NotNull(entity);
        Assert.Equal(DwgEntityKind.Line, entity.Kind);
        return entity;
    }

}
