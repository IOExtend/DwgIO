using System.Text;
using System.Xml.Linq;
using DwgIO.Export;
using DwgIO.Internal.Parsing;
using DwgIO.Json;
using DwgIO.Model;
using DwgIO.Scene;
using IOScene;
using Xunit;

namespace DwgIO.Tests;

public class HatchDimensionAttribTests
{
    private static readonly DwgFileHeader Header2018 = new()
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
    };

    [Fact]
    public void PlainText_DecodesUnicodeAndCadSpecialEscapes()
    {
        var mtext = new DwgEntity
        {
            Handle = 0x10,
            TypeCode = 0x2C,
            TypeName = "MTEXT",
            Kind = DwgEntityKind.MText,
            Text = @"{\fArial|b0;73 \U+043C\S2^;}",
        };
        Assert.Equal("73 м2/", mtext.PlainText);

        var attrib = new DwgEntity
        {
            Handle = 0x11,
            TypeCode = 0x02,
            TypeName = "ATTRIB",
            Kind = DwgEntityKind.Attrib,
            Text = @"\U+041E\U+0441\U+044C 45%%d %%p0.5 %%c100 10%%%",
        };
        Assert.Equal("Ось 45° ±0.5 ⌀100 10%", attrib.PlainText);
    }

    [Fact]
    public void Hatch_SolidAndPattern_EmitOutlineAndEarClippedFill_AndStayFlatInAutoMode()
    {
        var solidHatch = new DwgEntity
        {
            Handle = 0x20,
            TypeCode = 0x4E,
            TypeName = "HATCH",
            Kind = DwgEntityKind.Hatch,
            ColorIndex = 3,
            Hatch = new DwgHatchData
            {
                PatternName = "SOLID",
                IsSolidFill = true,
                Elevation = 0,
                Loops =
                [
                    new DwgHatchLoop
                    {
                        Flags = 2,
                        IsClosed = true,
                        Points =
                        [
                            new(0, 0),
                            new(4, 0),
                            new(4, 3),
                            new(2, 1.5),
                            new(0, 3),
                        ],
                    },
                ],
            },
        };

        var doc = new DwgDocument("hatch.dwg", Header2018, [solidHatch]);
        var scene = DwgSceneReader.Read(doc, new DwgSceneOptions { LengthUnit = "m", ModelKey = "hatch.dwg" });

        Assert.Contains(scene.Document.Geometries, g => g.Topology == SceneTopology.Lines);
        var fill = Assert.Single(scene.Document.Geometries, g => g.Topology == SceneTopology.Triangles);
        Assert.Equal(9, fill.Indices.Count); // concave 5-vertex polygon -> 3 triangles
        Assert.All(fill.Vertices, v => Assert.InRange(v.Z, -0.001, 0.0));

        using var htmlStream = new MemoryStream();
        Export.DwgViewerExport.ExportToStream(doc, htmlStream, new DwgViewerOptions { Mode = DwgViewerMode.Auto }, "m");
        string html = Encoding.UTF8.GetString(htmlStream.ToArray());
        Assert.Contains("\"initial2DMode\":true", html, StringComparison.Ordinal);

        using var svg = new MemoryStream();
        DwgSvgExporter.Write(doc, svg);
        svg.Position = 0;
        var svgPath = Assert.Single(XDocument.Load(svg).Descendants(XName.Get("path", "http://www.w3.org/2000/svg")));
        Assert.NotNull(svgPath.Attribute("fill"));

        string json = ToJson(doc);
        Assert.Contains("\"patternName\":\"SOLID\"", json, StringComparison.Ordinal);
        Assert.Contains("\"isSolidFill\":true", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Dimension_ExpandsAnonymousBlock_AndSupportsFallback()
    {
        const ulong modelHandle = 0x1F;
        const ulong dimBlockHandle = 0x60;

        var blocks = new DwgBlockInfo[]
        {
            new() { Handle = modelHandle, Name = "*Model_Space", OwnedEntityHandles = [0x101] },
            new() { Handle = dimBlockHandle, Name = "*D1", OwnedEntityHandles = [0x102, 0x103] },
        };

        var entities = new DwgEntity[]
        {
            new()
            {
                Handle = 0x101,
                TypeCode = 0x15,
                TypeName = "DIMENSION_LINEAR",
                Kind = DwgEntityKind.Dimension,
                IsModelSpace = true,
                OwnerHandle = modelHandle,
                BlockHeaderHandle = dimBlockHandle,
                ColorIndex = 6,
                Dimension = new DwgDimensionData
                {
                    ActualMeasurement = 3000,
                    TextMidPoint = new DwgPoint2D(5, 2),
                    DefinitionPoint = new DwgPoint3D(10, 2, 0),
                    XLine1Point = new DwgPoint3D(0, 0, 0),
                    XLine2Point = new DwgPoint3D(10, 0, 0),
                },
            },
            new()
            {
                Handle = 0x102,
                TypeCode = 0x13,
                TypeName = "LINE",
                Kind = DwgEntityKind.Line,
                IsModelSpace = false,
                OwnerHandle = dimBlockHandle,
                ColorIndex = 0, // BYBLOCK inherits magenta (6)
                Geometry = [0.0, 2.0, 0.0, 10.0, 2.0, 0.0],
            },
            new()
            {
                Handle = 0x103,
                TypeCode = 0x2C,
                TypeName = "MTEXT",
                Kind = DwgEntityKind.MText,
                IsModelSpace = false,
                OwnerHandle = dimBlockHandle,
                ColorIndex = 7,
                Geometry = [5.0, 2.2, 0.0, 0.25, 0.0, 0.0, 5.0],
                Text = "3000",
            },
        };

        var doc = new DwgDocument("dims.dwg", Header2018, entities, blocks: blocks);
        var scene = DwgSceneReader.Read(doc, new DwgSceneOptions { LengthUnit = "m", ModelKey = "dims.dwg" });

        Assert.Single(scene.Document.Geometries, g => g.Topology == SceneTopology.Lines);
        var ann = Assert.Single(scene.Annotations);
        Assert.Equal("3000", ann.Text);

        string json = ToJson(doc);
        Assert.Contains("\"actualMeasurement\":3000", json, StringComparison.Ordinal);

        // Without *D block, dimension falls back cleanly to its XLine1..XLine2 line segment.
        var fallbackDoc = new DwgDocument("dim-fallback.dwg", Header2018, [entities[0]]);
        var fallbackScene = DwgSceneReader.Read(fallbackDoc, new DwgSceneOptions { LengthUnit = "m", ModelKey = "dim-fallback.dwg" });
        Assert.Single(fallbackScene.Document.Geometries, g => g.Topology == SceneTopology.Lines);
    }

    [Fact]
    public void AttribAttDefLeaderAndBlockMarkers_SceneJsonAndSvgIntegration()
    {
        var entities = new DwgEntity[]
        {
            new() { Handle = 0x30, TypeCode = 0x04, TypeName = "BLOCK", Kind = DwgEntityKind.Block },
            new() { Handle = 0x31, TypeCode = 0x05, TypeName = "ENDBLK", Kind = DwgEntityKind.EndBlk },
            new() { Handle = 0x32, TypeCode = 0x06, TypeName = "SEQEND", Kind = DwgEntityKind.SeqEnd },
            new()
            {
                Handle = 0x33,
                TypeCode = 0x02,
                TypeName = "ATTRIB",
                Kind = DwgEntityKind.Attrib,
                Geometry = [1, 2, 0, 0.5, 0, 1, 0, 0, 0],
                Text = "VISIBLE_VAL",
                Attrib = new DwgAttribData { Tag = "SHEET", Flags = 0 },
            },
            new()
            {
                Handle = 0x34,
                TypeCode = 0x02,
                TypeName = "ATTRIB",
                Kind = DwgEntityKind.Attrib,
                Geometry = [1, 3, 0, 0.5, 0, 1, 0, 0, 0],
                Text = "HIDDEN_VAL",
                Attrib = new DwgAttribData { Tag = "INTERNAL", Flags = 1 },
            },
            new()
            {
                Handle = 0x35,
                TypeCode = 0x2D,
                TypeName = "LEADER",
                Kind = DwgEntityKind.Leader,
                Geometry = [0, 0, 0, 0, 3, 2, 0, 5, 2, 0],
            },
        };

        var doc = new DwgDocument("attribs.dwg", Header2018, entities);
        var scene = DwgSceneReader.Read(doc, new DwgSceneOptions { LengthUnit = "m", ModelKey = "attribs.dwg" });

        Assert.Equal(0, scene.EntitiesWithoutGeometry);
        var ann = Assert.Single(scene.Annotations);
        Assert.Equal("VISIBLE_VAL", ann.Text);
        Assert.Single(scene.Document.Geometries, g => g.Topology == SceneTopology.Lines && g.Vertices.Count == 3);

        string json = ToJson(doc);
        Assert.Contains("\"tag\":\"SHEET\"", json, StringComparison.Ordinal);

        using var svg = new MemoryStream();
        DwgSvgExporter.Write(doc, svg);
        svg.Position = 0;
        var svgDoc = XDocument.Load(svg);
        var svgText = Assert.Single(svgDoc.Descendants(XName.Get("text", "http://www.w3.org/2000/svg")));
        Assert.Equal("VISIBLE_VAL", svgText.Value);
        Assert.Single(svgDoc.Descendants(XName.Get("path", "http://www.w3.org/2000/svg")));
    }

    [Fact]
    public void DecodeLeader_SyntheticR2018Stream_DecodesPathAndVertices()
    {
        var w = new RecordBitWriter();
        WriteCommonEntityHeader2018(w, 0x2D, 0x70);
        w.WriteBit(false); // unknown_bit_1
        WritePackedShort(w, 3); // annot_type
        WritePackedShort(w, 0); // path_type (straight)
        WritePackedInt(w, 2); // num_points
        WritePackedDouble(w, 1.0);
        WritePackedDouble(w, 2.0);
        WritePackedDouble(w, 0.0);
        WritePackedDouble(w, 6.0);
        WritePackedDouble(w, 8.0);
        WritePackedDouble(w, 0.0);

        byte[] payload = FinalizeR2018RecordNoStrings(w, layerHandle: 0x3C);
        var info = new DwgObjectInfo
        {
            StreamOffset = 0,
            SizeBytes = (uint)payload.Length,
            TypeCode = 0x2D,
            Handle = 0x70,
            StreamHandle = new DwgHandle(0, 1, 0x70),
            BitsStart = 0,
            BitsLength = payload.Length,
        };

        var decoded = EntityDecoder.Decode(info, payload, year: 2018);
        Assert.NotNull(decoded);
        Assert.Equal(DwgEntityKind.Leader, decoded!.Kind);
        Assert.Equal([0.0, 1.0, 2.0, 0.0, 6.0, 8.0, 0.0], decoded.Geometry!);
    }

    private static void WriteCommonEntityHeader2018(RecordBitWriter w, ushort typeCode, ulong handle)
    {
        w.WriteTwoBits(0);
        w.WriteRawByte((byte)typeCode);
        w.WriteRawByte(0x01);
        w.WriteRawByte((byte)handle);
        w.WriteTwoBits(2); // XDATA end
        w.WriteBit(false);
        w.WriteTwoBits(2u); // Model Space
        w.WriteTwoBits(2); // reactor count = 0
        w.WriteBit(true); // no extension dictionary
        w.WriteBit(false); // hasAcDs
        w.WriteTwoBits(2); // color = 0
        w.WriteTwoBits(1); // ltScale = 1
        w.WriteTwoBits(0);
        w.WriteTwoBits(0);
        w.WriteTwoBits(0);
        w.WriteRawByte(0);
        w.WriteBit(false);
        w.WriteBit(false);
        w.WriteBit(false);
        w.WriteTwoBits(2); // invisibility
        w.WriteRawByte(0); // lineweight
    }

    private static byte[] FinalizeR2018RecordNoStrings(RecordBitWriter data, ulong layerHandle)
    {
        data.WriteBit(false); // hasStrings
        int totalBeforeHandles = data.BitsUsed;
        data.WriteRawByte(0x51);
        data.WriteRawByte((byte)layerHandle);
        int handleBits = (data.BitsUsed - totalBeforeHandles) + ((8 - (data.BitsUsed % 8)) % 8);
        byte[] bodyBytes = data.ToArray();
        byte[] full = new byte[1 + bodyBytes.Length];
        full[0] = (byte)handleBits;
        bodyBytes.CopyTo(full, 1);
        return full;
    }

    private static string ToJson(DwgDocument doc)
    {
        using var ms = new MemoryStream();
        DwgJsonExporter.Write(doc, ms, new DwgJsonExportOptions { Indented = false });
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static void WritePackedShort(RecordBitWriter w, ushort value)
    {
        if (value == 0) { w.WriteTwoBits(2); return; }
        if (value < 256) { w.WriteTwoBits(1); w.WriteRawByte((byte)value); return; }
        w.WriteTwoBits(0);
        w.WriteRawByte((byte)(value & 0xFF));
        w.WriteRawByte((byte)(value >> 8));
    }

    private static void WritePackedInt(RecordBitWriter w, uint value)
    {
        if (value == 0) { w.WriteTwoBits(2); return; }
        w.WriteTwoBits(0);
        for (int i = 0; i < 4; i++) w.WriteRawByte((byte)((value >> (i * 8)) & 0xFF));
    }

    private static void WritePackedDouble(RecordBitWriter w, double value)
    {
        if (value == 0.0) { w.WriteTwoBits(2); return; }
        if (value == 1.0) { w.WriteTwoBits(1); return; }
        w.WriteTwoBits(0);
        foreach (byte b in BitConverter.GetBytes(value)) w.WriteRawByte(b);
    }
}
