using System.Text;
using System.Text.Json;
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

    [Theory]
    [InlineData(@"{\pxi-2,l2;Ось\PРазмер}", "Ось\nРазмер")]
    [InlineData(@"\pxqc,t1,r5,c8;A\P\pi*,l*,r*,q*,t;B", "A\nB")]
    [InlineData(@"\U+041E\U+0441\U+044C\PРазмер", "Ось\nРазмер")]
    [InlineData(@"\\pxi-2,l2;Ось", @"\pxi-2,l2;Ось")]
    [InlineData(@"before\pafter\Pline; end", "before\\pafter\nline; end")]
    [InlineData(@"Диаметр\p45 мм; допуск 0.5", @"Диаметр\p45 мм; допуск 0.5")]
    [InlineData(@"До\pxi-2,l2 подпись; после", @"До\pxi-2,l2 подпись; после")]
    [InlineData(@"\pxi-3,l4t4;1. Первый\P2. Второй", "1. Первый\n2. Второй")]
    [InlineData(@"\pxb0.5,a1,se2,tD3,4,qr;A\P\ptz;B", "A\nB")]
    public void PlainText_DistinguishesParagraphPropertiesFromParagraphBreaks(string raw, string expected)
    {
        var mtext = new DwgEntity
        {
            Handle = 0x10,
            TypeCode = 0x2C,
            TypeName = "MTEXT",
            Kind = DwgEntityKind.MText,
            Text = raw,
            Geometry = [0, 0, 0, 1, 0, 5, 1],
        };
        Assert.Equal(raw, mtext.Text);
        Assert.Equal(expected, mtext.PlainText);

        var doc = new DwgDocument("paragraph.dwg", Header2018, [mtext]);
        var scene = DwgSceneReader.Read(doc, new DwgSceneOptions { ModelKey = "paragraph" });
        Assert.Equal(expected, Assert.Single(scene.Annotations).Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Hatch_EmitsOutlineAndFillsOnlyNonGradientSolids(bool gradient)
    {
        var hatch = new DwgEntity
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
                IsGradient = gradient,
                Gradient = gradient ? new DwgHatchGradient
                {
                    Name = "LINEAR", AngleRadians = 0.75, Shift = 0.25,
                    IsSingleColor = true, Tint = 0.5,
                    Stops = [new(0, 3, 0xC200FF00, 0), new(1, 5, 0xC20000FF, 1)],
                } : null,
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

        var doc = new DwgDocument("hatch.dwg", Header2018, [hatch]);
        var scene = DwgSceneReader.Read(doc, new DwgSceneOptions { LengthUnit = "m", ModelKey = "hatch.dwg" });

        Assert.StartsWith(gradient ? "HATCH 20: GRADIENT" : "HATCH 20: SOLID", hatch.ToString(), StringComparison.Ordinal);
        Assert.Single(scene.Document.Geometries, g => g.Topology == SceneTopology.Lines);
        var fills = scene.Document.Geometries.Where(g => g.Topology == SceneTopology.Triangles);
        if (gradient)
        {
            Assert.Empty(fills);
        }
        else
        {
            var fill = Assert.Single(fills);
            Assert.Equal(9, TriangleArea(fill), precision: 9);
            Assert.All(fill.Vertices, v => Assert.InRange(v.Z, -0.001, 0.0));
        }

        using var htmlStream = new MemoryStream();
        Export.DwgViewerExport.ExportToStream(doc, htmlStream, new DwgViewerOptions { Mode = DwgViewerMode.Auto }, "m");
        string html = Encoding.UTF8.GetString(htmlStream.ToArray());
        Assert.Contains("\"initial2DMode\":true", html, StringComparison.Ordinal);

        using var svg = new MemoryStream();
        DwgSvgExporter.Write(doc, svg);
        svg.Position = 0;
        var svgPath = Assert.Single(XDocument.Load(svg).Descendants(XName.Get("path", "http://www.w3.org/2000/svg")));
        Assert.Equal("#00FF00", (string?)svgPath.Attribute("stroke"));
        Assert.Equal(gradient ? null : "#00FF00", (string?)svgPath.Attribute("fill"));
        Assert.Equal(gradient ? null : "evenodd", (string?)svgPath.Attribute("fill-rule"));

        using var json = JsonDocument.Parse(ToJson(doc));
        var hatchJson = json.RootElement.GetProperty("entities")[0].GetProperty("hatch");
        Assert.Equal("SOLID", hatchJson.GetProperty("patternName").GetString());
        Assert.True(hatchJson.GetProperty("isSolidFill").GetBoolean());
        Assert.Equal(gradient, hatchJson.TryGetProperty("isGradient", out var marker));
        if (gradient)
        {
            Assert.True(marker.GetBoolean());
            var settings = hatchJson.GetProperty("gradient");
            Assert.Equal("LINEAR", settings.GetProperty("name").GetString());
            Assert.Equal(0.75, settings.GetProperty("angleRadians").GetDouble());
            Assert.Equal(0.25, settings.GetProperty("shift").GetDouble());
            Assert.True(settings.GetProperty("isSingleColor").GetBoolean());
            Assert.Equal(0.5, settings.GetProperty("tint").GetDouble());
            var stops = settings.GetProperty("stops");
            Assert.Equal(2, stops.GetArrayLength());
            Assert.Equal(0, stops[0].GetProperty("position").GetDouble());
            Assert.Equal(3, stops[0].GetProperty("colorIndex").GetInt32());
            Assert.Equal(0xC200FF00u, stops[0].GetProperty("packedColor").GetUInt32());
            Assert.Equal(0x00FF00u, stops[0].GetProperty("rgb").GetUInt32());
            Assert.Equal(1, stops[1].GetProperty("position").GetDouble());
            Assert.Equal(5, stops[1].GetProperty("colorIndex").GetInt32());
            Assert.Equal(0x0000FFu, stops[1].GetProperty("rgb").GetUInt32());
            Assert.Equal(1, stops[1].GetProperty("colorByte").GetInt32());
        }
        else
        {
            Assert.False(hatchJson.TryGetProperty("gradient", out _));
        }
    }

    [Theory]
    [InlineData(0, 88, 24)]
    [InlineData(1, 84, 20)]
    [InlineData(2, 100, 36)]
    public void Hatch_FillRespectsIslandsAndClipsToPaperViewport(int style, double modelArea, double paperArea)
    {
        const ulong model = 0x1F;
        const ulong paper = 0x20;
        DwgHatchLoop Square(double min, double max, uint flags) => new()
        {
            Flags = flags,
            Points = [new(min, min), new(max, min), new(max, max), new(min, max)],
        };
        var doc = new DwgDocument("hatch-sheet.dwg", Header2018,
        [
            new DwgEntity
            {
                Handle = 0x101,
                TypeCode = 0x4E,
                TypeName = "HATCH",
                Kind = DwgEntityKind.Hatch,
                IsModelSpace = true,
                Hatch = new DwgHatchData
                {
                    IsSolidFill = true,
                    Style = style,
                    Loops = [Square(0, 10, 1), Square(3, 7, 16), Square(4, 6, 0)],
                },
            },
            new DwgEntity
            {
                Handle = 0x102,
                TypeCode = 0x22,
                TypeName = "VIEWPORT",
                Kind = DwgEntityKind.Viewport,
                IsModelSpace = false,
                OwnerHandle = paper,
                Viewport = new DwgViewportData
                {
                    Center = new(100, 200, 0),
                    Width = 6,
                    Height = 6,
                    ViewHeight = 6,
                    ViewTarget = new(5, 5, 0),
                    ViewDirection = new(0, 0, 1),
                },
            },
        ], blocks:
        [
            new DwgBlockInfo { Handle = model, Name = "*Model_Space" },
            new DwgBlockInfo { Handle = paper, Name = "*Paper_Space" },
        ], layouts:
        [
            new DwgLayoutInfo { Handle = 0x201, Name = "Plot", BlockHeaderHandle = paper, ViewportHandles = [0x102] },
        ]);

        var scene = DwgSceneReader.Read(doc, new DwgSceneOptions { ModelKey = "hatch-sheet" });
        var modelFill = FillForSheet(scene, isModelSpace: true);
        var paperFill = FillForSheet(scene, isModelSpace: false);

        Assert.Equal(modelArea, TriangleArea(modelFill), precision: 9);
        Assert.Equal(paperArea, TriangleArea(paperFill), precision: 9);
        Assert.All(paperFill.Vertices, point =>
        {
            Assert.InRange(point.X, 97, 103);
            Assert.InRange(point.Y, 197, 203);
        });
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

        // Without *D the decoded midpoint and measurement still produce a label.
        var fallbackDoc = new DwgDocument("dim-fallback.dwg", Header2018, [entities[0]]);
        var fallbackScene = DwgSceneReader.Read(fallbackDoc, new DwgSceneOptions { LengthUnit = "m", ModelKey = "dim-fallback.dwg" });
        Assert.Single(fallbackScene.Document.Geometries, g => g.Topology == SceneTopology.Lines);
        var fallbackLabel = Assert.Single(fallbackScene.Annotations);
        Assert.Equal("3000", fallbackLabel.Text);
        Assert.Equal(new Vector3d(5, 2, 0), fallbackLabel.Position);
        Assert.Equal(Assert.Single(fallbackScene.Document.Instances).ElementId, fallbackLabel.ElementId);

        var missingGraphicsDoc = new DwgDocument("dim-empty-block.dwg", Header2018, [entities[0]], blocks: blocks);
        var missingGraphics = DwgSceneReader.Read(missingGraphicsDoc, new DwgSceneOptions { ModelKey = "dim-empty-block" });
        Assert.Equal("3000", Assert.Single(missingGraphics.Annotations).Text);
    }

    [Theory]
    [InlineData("Ten metres", "Ten metres")]
    [InlineData("<> m", "10 m")]
    [InlineData(" ", null)]
    public void DimensionWithoutBlock_UsesOverrideMeasurementOrSuppression(string userText, string? expected)
    {
        var doc = new DwgDocument("dimension.dwg", Header2018,
        [
            new DwgEntity
            {
                Handle = 0x14,
                TypeCode = 0x16,
                TypeName = "DIMENSION_ALIGNED",
                Kind = DwgEntityKind.Dimension,
                Text = userText,
                Dimension = new DwgDimensionData { UserText = userText, ActualMeasurement = 10 },
            },
        ]);

        var scene = DwgSceneReader.Read(doc, new DwgSceneOptions { ModelKey = "dimension" });
        if (expected is null)
        {
            Assert.Empty(scene.Annotations);
        }
        else
        {
            Assert.Equal(expected, Assert.Single(scene.Annotations).Text);
        }
    }

    [Fact]
    public void AttribFollowsOwningInsert_AndInvisibleAttribIsOmitted_InSceneAndSvg()
    {
        var entities = new DwgEntity[]
        {
            new() { Handle = 0x30, TypeCode = 0x04, TypeName = "BLOCK", Kind = DwgEntityKind.Block },
            new() { Handle = 0x31, TypeCode = 0x05, TypeName = "ENDBLK", Kind = DwgEntityKind.EndBlk },
            new() { Handle = 0x32, TypeCode = 0x06, TypeName = "SEQEND", Kind = DwgEntityKind.SeqEnd },
            new()
            {
                Handle = 0x36, TypeCode = 0x07, TypeName = "INSERT", Kind = DwgEntityKind.Insert,
                BlockHeaderHandle = 0x50, ColorIndex = 1,
                Geometry = [30, 40, 0, 1, 1, 1, 0, 0, 0, 1, 1, 1, 0, 0],
            },
            new()
            {
                Handle = 0x33,
                TypeCode = 0x02,
                TypeName = "ATTRIB",
                Kind = DwgEntityKind.Attrib,
                IsModelSpace = false,
                OwnerHandle = 0x36,
                ColorIndex = 0,
                Geometry = [31, 42, 0, 0.5, 0, 1, 0, 2, 0],
                Text = "VISIBLE_VAL",
                Attrib = new DwgAttribData { Tag = "SHEET", Flags = 0 },
            },
            new()
            {
                Handle = 0x34,
                TypeCode = 0x02,
                TypeName = "ATTRIB",
                Kind = DwgEntityKind.Attrib,
                IsModelSpace = false,
                OwnerHandle = 0x36,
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
            new()
            {
                Handle = 0x37, TypeCode = 0x13, TypeName = "LINE", Kind = DwgEntityKind.Line,
                IsModelSpace = false, OwnerHandle = 0x20, Geometry = [0, 0, 0, 1, 1, 0],
            },
        };

        var doc = new DwgDocument("attribs.dwg", Header2018, entities, blocks:
        [
            new DwgBlockInfo { Handle = 0x1F, Name = "*Model_Space" },
            new DwgBlockInfo { Handle = 0x20, Name = "*Paper_Space" },
            new DwgBlockInfo { Handle = 0x50, Name = "Tag" },
        ], layouts:
        [
            new DwgLayoutInfo { Handle = 0x201, Name = "Plot", BlockHeaderHandle = 0x20 },
        ]);
        var scene = DwgSceneReader.Read(doc, new DwgSceneOptions { LengthUnit = "m", ModelKey = "attribs.dwg" });

        Assert.Equal(0, scene.EntitiesWithoutGeometry);
        var ann = Assert.Single(scene.Annotations);
        Assert.Equal("VISIBLE_VAL", ann.Text);
        Assert.Equal("model", ann.SheetKey);
        Assert.Equal(new Vector3d(31, 42, 0), ann.Position);
        Assert.Equal(new RgbaColor(255, 0, 0), ann.Color);
        Assert.Single(scene.Document.Geometries, g => g.Topology == SceneTopology.Lines && g.Vertices.Count == 3);

        string json = ToJson(doc);
        Assert.Contains("\"tag\":\"SHEET\"", json, StringComparison.Ordinal);

        using var svg = new MemoryStream();
        DwgSvgExporter.Write(doc, svg);
        svg.Position = 0;
        var svgDoc = XDocument.Load(svg);
        var svgText = Assert.Single(svgDoc.Descendants(XName.Get("text", "http://www.w3.org/2000/svg")));
        Assert.Equal("VISIBLE_VAL", svgText.Value);
        Assert.Equal("end", (string?)svgText.Attribute("text-anchor"));
        Assert.Equal("#FF0000", (string?)svgText.Attribute("fill"), ignoreCase: true);
        Assert.Single(svgDoc.Descendants(XName.Get("path", "http://www.w3.org/2000/svg")));

        var documentWithoutTables = new DwgDocument("attribs.dwg", Header2018, entities);
        var modelOnly = DwgSceneReader.Read(documentWithoutTables, new DwgSceneOptions
        {
            ModelKey = "attribs.dwg",
            IncludePaperSpace = false,
        });
        Assert.Equal("VISIBLE_VAL", Assert.Single(modelOnly.Annotations).Text);
        Assert.Single(modelOnly.Document.Geometries, geometry => geometry.Topology == SceneTopology.Lines);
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

    private static SceneGeometry FillForSheet(DwgSceneResult scene, bool isModelSpace)
    {
        var ids = Assert.Single(scene.Sheets, s => s.IsModelSpace == isModelSpace).ElementIds.ToHashSet();
        var geometryIds = scene.Document.Instances.Where(i => ids.Contains(i.ElementId)).Select(i => i.GeometryId).ToHashSet();
        return Assert.Single(scene.Document.Geometries, g => geometryIds.Contains(g.Id) && g.Topology == SceneTopology.Triangles);
    }

    private static double TriangleArea(SceneGeometry fill)
    {
        double area = 0;
        for (int i = 0; i < fill.Indices.Count; i += 3)
        {
            var a = fill.Vertices[fill.Indices[i]];
            var b = fill.Vertices[fill.Indices[i + 1]];
            var c = fill.Vertices[fill.Indices[i + 2]];
            area += Math.Abs((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) / 2;
        }

        return area;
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
