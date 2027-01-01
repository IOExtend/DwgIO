using System.Text;
using System.Xml;
using DwgIO.Scene;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

public class DwgSvgExporterTests
{
    [Theory]
    [InlineData(0x02000000, 0)]
    [InlineData(0x02000080, 128)]
    [InlineData(0x03000040, 64)]
    [InlineData(0x020000FF, 255)]
    [InlineData(0x01000000, 255)]
    [InlineData(0x02000140, 255)]
    [InlineData(0, 255)]
    public void Write_UsesOnlyExplicitOpacityWithoutChangingBounds(int word, int alpha)
    {
        DwgEntity Line(uint? value) => new()
        {
            Handle = 1, TypeCode = 0x13, TypeName = "LINE", Kind = DwgEntityKind.Line,
            Geometry = [0, 0, 0, 10, 0, 0], Transparency = value,
        };
        var control = WriteToString(CreateDocument(Line(null)));
        var output = WriteToString(CreateDocument(Line((uint)word)));
        var svg = System.Xml.Linq.XDocument.Parse(output);
        var line = Assert.Single(svg.Descendants(XName("line")));
        if (alpha == 255)
            Assert.Equal(control, output);
        else
            Assert.Equal(alpha / 255d, (double)line.Attribute("opacity")!, 12);
        Assert.Equal((string?)System.Xml.Linq.XDocument.Parse(control).Root!.Attribute("viewBox"),
            (string?)svg.Root!.Attribute("viewBox"));
    }

    [Theory]
    [InlineData(0x01000000, 64)]
    [InlineData(0x02000080, 128)]
    [InlineData(0, 255)]
    public void Write_OnlyByBlockAttributesInheritInsertOpacity(int word, int alpha)
    {
        var insert = new DwgEntity
        {
            Handle = 1, Kind = DwgEntityKind.Insert, TypeCode = 0x07, TypeName = "INSERT",
            Transparency = 0x03000040,
        };
        var attribute = new DwgEntity
        {
            Handle = 2, Kind = DwgEntityKind.Attrib, TypeCode = 0x02, TypeName = "ATTRIB",
            OwnerHandle = 1, IsModelSpace = false, Transparency = (uint)word,
            Geometry = [0, 0, 0, 2, 0], Text = "Label",
        };
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(insert, attribute)));
        var label = Assert.Single(svg.Descendants(XName("text")));
        Assert.Equal(alpha / 255d, (double?)label.Attribute("opacity") ?? 1, 12);
    }

    private static DwgDocument CreateDocument(params DwgEntity[] entities) =>
        new(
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
            entities);

    private static DwgEntity Entity(ulong handle, DwgEntityKind kind, string typeName, double[] geometry, int colorIndex = 256, DwgPoint3D? normal = null, byte hidden = 0) =>
        new()
        {
            Handle = handle,
            TypeCode = 0x13,
            TypeName = typeName,
            Kind = kind,
            Geometry = geometry,
            ColorIndex = colorIndex,
            PolylineExtrusion = normal,
            FaceInvisibleEdges = hidden,
        };

    [Fact]
    public void Write_HidesGloballyInvisibleLayersWithoutChangingTheViewBox()
    {
        DwgEntity Line(ulong handle, ulong layer, double x) => new()
        {
            Handle = handle,
            Kind = DwgEntityKind.Line,
            TypeCode = 0x13,
            TypeName = "LINE",
            Geometry = [x, 0, 0, x + 10, 5, 0],
            LayerHandle = layer,
        };

        var visible = Line(1, 10, 0);
        var unknown = Line(2, 99, 20);
        var control = CreateDocument(visible, unknown);
        var drawing = new DwgDocument(control.Path, control.FileHeader,
            [visible, unknown, Line(3, 11, 1000), Line(4, 12, -1000)],
            layers:
            [
                new() { Handle = 10, Name = "Visible", IsLocked = true, IsPlottable = false, IsFrozenInNewViewports = true },
                new() { Handle = 11, Name = "Off", IsOff = true },
                new() { Handle = 12, Name = "Frozen", IsFrozen = true },
            ]);

        Assert.Equal(WriteToString(control), WriteToString(drawing));
    }

    [Theory]
    [InlineData("0", true, false, false, true)]
    [InlineData("0", false, true, false, false)]
    [InlineData("0", false, false, true, false)]
    [InlineData("Labels", false, true, false, true)]
    [InlineData("Labels", false, false, true, false)]
    public void Write_ResolvesLayerVisibilityOfOwnedAttributes(
        string attributeLayer, bool zeroOff, bool insertOff, bool insertFrozen, bool expectedVisible)
    {
        var line = Entity(1, DwgEntityKind.Line, "LINE", [0, 0, 0, 10, 5, 0]);
        var insert = new DwgEntity
        {
            Handle = 2,
            Kind = DwgEntityKind.Insert,
            TypeCode = 0x07,
            TypeName = "INSERT",
            LayerHandle = 10,
        };
        var attribute = new DwgEntity
        {
            Handle = 3,
            Kind = DwgEntityKind.Attrib,
            TypeCode = 0x02,
            TypeName = "ATTRIB",
            IsModelSpace = false,
            OwnerHandle = insert.Handle,
            LayerHandle = attributeLayer == "0" ? 11UL : 12UL,
            Geometry = [1000, 0, 0, 2, 0],
            Text = "BLOCK_LABEL",
        };
        var control = CreateDocument(line);
        var drawing = new DwgDocument(control.Path, control.FileHeader, [line, insert, attribute], layers:
        [
            new() { Handle = 10, Name = "Placement", IsOff = insertOff, IsFrozen = insertFrozen },
            new() { Handle = 11, Name = "0", IsOff = zeroOff },
            new() { Handle = 12, Name = "Labels" },
        ]);

        var svg = WriteToString(drawing);
        if (expectedVisible)
        {
            var root = System.Xml.Linq.XDocument.Parse(svg).Root!;
            Assert.Equal("BLOCK_LABEL", Assert.Single(root.Descendants(root.Name.Namespace + "text")).Value);
        }
        else
        {
            Assert.Equal(WriteToString(control), svg);
        }
    }

    [Theory]
    [InlineData(0, 256, 1, null, null, "#FF0000")]
    [InlineData(0, 256, 5, 0x2D71CB, null, "#2D71CB")]
    [InlineData(0, 256, null, null, null, "#00FF00")]
    [InlineData(0, 0, 1, null, null, "#FF00FF")]
    [InlineData(1, 256, 1, null, null, "#00FFFF")]
    [InlineData(0, 256, 1, null, 0xE8A02F, "#E8A02F")]
    [InlineData(0, 2, 1, null, null, "#FFFF00")]
    public void Write_ResolvesColorsOfOwnedAttributes(
        int attributeLayer, int color, int? insertLayerColor, int? insertLayerRgb, int? trueColor, string expected)
    {
        var insert = new DwgEntity
        {
            Handle = 1, Kind = DwgEntityKind.Insert, TypeCode = 0x07, TypeName = "INSERT",
            LayerHandle = 10, LayerColorIndex = insertLayerColor, LayerTrueColorRgb = (uint?)insertLayerRgb,
            ColorIndex = 6,
        };
        var attribute = new DwgEntity
        {
            Handle = 2, Kind = DwgEntityKind.Attrib, TypeCode = 0x02, TypeName = "ATTRIB",
            OwnerHandle = insert.Handle, IsModelSpace = false,
            LayerHandle = attributeLayer == 0 ? 11UL : 12UL, LayerColorIndex = attributeLayer == 0 ? 3 : 4,
            ColorIndex = color, TrueColorRgb = (uint?)trueColor, Geometry = [0, 0, 0, 2, 0], Text = "Label",
        };
        var control = CreateDocument();
        var drawing = new DwgDocument(control.Path, control.FileHeader, [insert, attribute], layers:
        [
            new() { Handle = 10, Name = "Placement", ColorIndex = insertLayerColor ?? 7, TrueColorRgb = (uint?)insertLayerRgb },
            new() { Handle = 11, Name = "0", ColorIndex = 3 },
            new() { Handle = 12, Name = "Labels", ColorIndex = 4 },
        ]);

        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(drawing));
        Assert.Equal(expected, (string?)Assert.Single(svg.Descendants(XName("text"))).Attribute("fill"));
    }

    private static string WriteToString(DwgDocument document, DwgSvgOptions? options = null)
    {
        using var stream = new MemoryStream();
        DwgSvgExporter.Write(document, stream, options);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string SingleLineSvg() => WriteToString(CreateDocument(
        Entity(0x2A, DwgEntityKind.Line, "LINE", [10.0, 20.0, 0.0, 30.0, 20.0, 0.0], colorIndex: 1)));

    [Theory]
    [InlineData(DwgEntityKind.Text, "TEXT", 0x01)]
    [InlineData(DwgEntityKind.MText, "MTEXT", 0x2C)]
    [InlineData(DwgEntityKind.Attrib, "ATTRIB", 0x02)]
    public void Write_ReplacesInvalidXmlCharactersWithoutChangingValidText(DwgEntityKind kind, string type, int typeCode)
    {
        DwgDocument Drawing(string text) => CreateDocument(new DwgEntity
        {
            Handle = 0x2A, Kind = kind, TypeName = type, TypeCode = (ushort)typeCode,
            Geometry = [0, 0, 0, 2, 0], Text = text,
        });

        const string input = "A\u001FB\u0002\tC\U0001F680\rD\nE\u001EF\uD800G\uDC00H\uFFFEI\uFFFFJ\u0000";
        const string expected = "A\uFFFDB\uFFFD\tC\U0001F680\rD\nE\uFFFDF\uFFFDG\uFFFDH\uFFFDI\uFFFDJ\uFFFD";
        var diagnostics = new List<string>();
        var options = new DwgSvgOptions { ReportDiagnostic = diagnostics.Add };
        string svg = WriteToString(Drawing(input), options);
        var root = System.Xml.Linq.XDocument.Parse(svg).Root!;
        var label = Assert.Single(root.Descendants(XName("text")));
        Assert.Equal(["A\uFFFDB\uFFFD\tC\U0001F680\nD", "E\uFFFDF\uFFFDG\uFFFDH\uFFFDI\uFFFDJ\uFFFD"],
            label.Elements(XName("tspan")).Select(line => line.Value));
        Assert.Equal($"svg: entity 2A ({type}): replaced invalid XML characters in text", Assert.Single(diagnostics));

        diagnostics.Clear();
        Assert.Equal(WriteToString(Drawing(expected), options), svg);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public void Write_ReplacesInvalidXmlCharactersInBackgroundAttribute()
    {
        var diagnostics = new List<string>();
        var options = new DwgSvgOptions { Background = "wh\u001Fite", ReportDiagnostic = diagnostics.Add };
        var root = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(), options)).Root!;
        Assert.Equal("wh\uFFFDite", (string?)Assert.Single(root.Elements(XName("rect"))).Attribute("fill"));
        Assert.Equal("svg: replaced invalid XML characters in the background option", Assert.Single(diagnostics));
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 1.1)]
    [InlineData(true, 1.1)]
    public void Write_ClipsConstructionDiagonalsFromDistantAnchors(bool ray, double scale)
    {
        var border = Entity(1, DwgEntityKind.Line, "LINE", [0, 0, 0, 4, 2, 0]);
        var construction = Entity(2, ray ? DwgEntityKind.Ray : DwgEntityKind.XLine, ray ? "RAY" : "XLINE",
            [3e18, 1e18, 0, -3, -1, 0], colorIndex: 1);
        var root = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(border, construction), new DwgSvgOptions { Scale = scale })).Root!;
        var segment = Assert.Single(root.Descendants(root.Name.Namespace + "line"), s => (string?)s.Attribute("stroke") == "#FF0000");
        double right = 4 * scale + 8;
        Assert.Equal(-8d, (double)segment.Attribute("x1")!);
        Assert.Equal(8d / 3, (double)segment.Attribute("y1")!, 6);
        Assert.Equal(right, (double)segment.Attribute("x2")!, 6);
        Assert.Equal(-right / 3, (double)segment.Attribute("y2")!, 6);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(1e18)]
    [InlineData(-1e18)]
    public void Write_DrawsConstructionOnlySheetAtDistantAnchor(double x)
    {
        var construction = Entity(1, DwgEntityKind.Ray, "RAY", [x, 20, 0, 1, 0, 0]);
        var root = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(construction))).Root!;
        var segment = Assert.Single(root.Descendants(root.Name.Namespace + "line"));
        Assert.Equal(8d, (double)segment.Attribute("x2")! - (double)segment.Attribute("x1")!);
    }

    [Fact]
    public void Write_KeepsVisibleFaceEdgeWhenOnlyHiddenCornersOverflow()
    {
        var face = new DwgEntity
        {
            Handle = 1, TypeCode = 0x1C, TypeName = "3DFACE", Kind = DwgEntityKind.Face3d,
            Geometry = [0, 0, 0, 1, 0, 0, 1e307, 1, 0, 1e307, 0, 0],
            FaceInvisibleEdges = 14,
        };
        var warnings = new List<string>();
        var root = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(face),
            new DwgSvgOptions { Scale = 20, ReportDiagnostic = warnings.Add })).Root!;
        var edge = Assert.Single(root.Descendants(root.Name.Namespace + "path"));
        Assert.Equal("M 0 0 L 20 0", (string?)edge.Attribute("d"));
        Assert.Equal("-8 -8 36 16", (string?)root.Attribute("viewBox"));
        Assert.Empty(warnings);
    }

    [Fact]
    public void Write_ViewBoxContainsThickStrokeAndRoundCaps()
    {
        var line = Entity(1, DwgEntityKind.Line, "LINE", [0, 0, 0, 30, 0, 0]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(line), new DwgSvgOptions { StrokeWidth = 40 }));

        Assert.Equal("-20 -20 70 40", (string?)svg.Root!.Attribute("viewBox"));
    }

    [Fact]
    public void Write_ViewBoxAllowsMiteredJoinsOnThickPaths()
    {
        var polyline = Entity(1, DwgEntityKind.Polyline, "LWPOLYLINE", [0, 0, 30, -10, 0, 0, 0, 0, 30, 10, 0]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(polyline), new DwgSvgOptions { StrokeWidth = 12 }));

        // The acute corner at the origin has an outside miter extending 6 * sqrt(10) past the path.
        Assert.Equal("-24 -34 78 68", (string?)svg.Root!.Attribute("viewBox"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1e8)]
    [InlineData(1e18)]
    [InlineData(-1e18)]
    public void Write_ViewBoxRetainsThickStrokeAtDistantCoordinates(double x)
    {
        var line = Entity(1, DwgEntityKind.Line, "LINE", [x, -5, 0, x, 5, 0]);
        var root = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(line), new DwgSvgOptions { StrokeWidth = 40 })).Root!;
        var viewBox = root.Attribute("viewBox")!.Value.Split(' ')
            .Select(s => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        var drawn = Assert.Single(root.Descendants(root.Name.Namespace + "line"));
        double lineX = (double)drawn.Attribute("x1")!;
        double leftPadding = lineX - viewBox[0];
        Assert.True(leftPadding >= 20 && viewBox[2] - leftPadding >= 20,
            $"line x={lineX:R}, viewBox left={viewBox[0]:R}, width={viewBox[2]:R}, left padding={leftPadding:R}");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1e8)]
    [InlineData(1e18)]
    [InlineData(-1e18)]
    public void Write_KeepsPointMarkerVisibleAtDistantCoordinates(double x)
    {
        var point = Entity(1, DwgEntityKind.Point, "POINT", [x, x, 0], colorIndex: 1);
        var root = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(point))).Root!;
        var viewBox = root.Attribute("viewBox")!.Value.Split(' ')
            .Select(s => (double)float.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        var marker = Assert.Single(root.Descendants(root.Name.Namespace + "circle"));
        double cx = (float)(double)marker.Attribute("cx")!;
        double cy = (float)(double)marker.Attribute("cy")!;
        double radius = (double)marker.Attribute("r")!;

        // The circle must survive single-precision coordinate rounding during painting.
        Assert.True((float)(cx - radius) < (float)(cx + radius));
        Assert.True((float)(cy - radius) < (float)(cy + radius));
        Assert.InRange(cx - viewBox[0], radius, viewBox[2] - radius);
        Assert.InRange(cy - viewBox[1], radius, viewBox[3] - radius);
    }

    [Fact]
    public void Write_KeepsPointMarkerOnScaledDistantLineEndpoint()
    {
        string Draw(double x) => WriteToString(CreateDocument(
            Entity(1, DwgEntityKind.Line, "LINE", [x, 0, 0, x + 128, 0, 0]),
            Entity(2, DwgEntityKind.Point, "POINT", [x + 128, 0, 0])), new DwgSvgOptions { Scale = 1.5 });

        string distant = Draw(1e18);
        Assert.Contains("x2=\"192\"", distant, StringComparison.Ordinal);
        Assert.Contains("cx=\"192\"", distant, StringComparison.Ordinal);
        Assert.Equal(Draw(0), distant);
    }

    [Fact]
    public void Write_KeepsDistantPointMarkersInsideTheViewport()
    {
        string WriteMarkers(double x) => WriteToString(CreateDocument(
            Entity(1, DwgEntityKind.Point, "POINT", [x, 0, 0], colorIndex: 1),
            Entity(2, DwgEntityKind.Point, "POINT", [x, 300, 0], colorIndex: 1)));

        var root = System.Xml.Linq.XDocument.Parse(WriteMarkers(100_000_004)).Root!;
        var viewBox = root.Attribute("viewBox")!.Value.Split(' ').Select(Parse).ToArray();
        Assert.Equal(16d, viewBox[2]);
        Assert.Equal(316d, viewBox[3]);

        var markers = root.Descendants(root.Name.Namespace + "circle").ToArray();
        Assert.Equal(2, markers.Length);
        Assert.Equal(308d, (float)(double)markers[0].Attribute("cy")! - viewBox[1]);
        Assert.Equal(8d, (float)(double)markers[1].Attribute("cy")! - viewBox[1]);
        Assert.All(markers, marker =>
        {
            Assert.Equal(8d, (float)(double)marker.Attribute("cx")! - (float)viewBox[0]);
            Assert.Equal(4.5, (double)marker.Attribute("r")!);
        });
    }

    [Fact]
    public void Write_DrawsLineWithFlippedYAndAciColour()
    {
        string svg = SingleLineSvg();

        // The Y flip puts the line at y = -20, and ACI 1 is pure red.
        Assert.Contains("<line x1=\"10\" y1=\"-20\" x2=\"30\" y2=\"-20\" stroke=\"#FF0000\" />", svg, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_ClipsConstructionGeometryWithoutChangingFiniteBounds()
    {
        var line = Entity(1, DwgEntityKind.Line, "LINE", [0, 0, 0, 30, 20, 0]);
        var ray = Entity(2, DwgEntityKind.Ray, "RAY", [5, 10, 0, -1, 0, 0], colorIndex: 1);
        var xline = Entity(3, DwgEntityKind.XLine, "XLINE", [20, 10000, 0, 0, 1, 0], colorIndex: 5);
        var away = Entity(4, DwgEntityKind.Ray, "RAY", [100, 10, 0, 1, 0, 0]);
        var endOn = Entity(5, DwgEntityKind.XLine, "XLINE", [5, 5, 0, 0, 0, 1]);
        var diagonal = Entity(6, DwgEntityKind.XLine, "XLINE", [0, 0, 0, 1, 1, 0], colorIndex: 3);

        var root = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(line, ray, xline, away, endOn, diagonal))).Root!;
        var lines = root.Descendants(root.Name.Namespace + "line").ToArray();
        Assert.Equal("-8 -28 46 36", (string?)root.Attribute("viewBox"));
        Assert.Equal(4, lines.Length);
        Assert.Equal(("-8", "-10", "5", "-10", "#FF0000"), ReadLine(1));
        Assert.Equal(("20", "-28", "20", "8", "#0000FF"), ReadLine(2));
        Assert.Equal(("-8", "8", "28", "-28", "#00FF00"), ReadLine(3));

        (string?, string?, string?, string?, string?) ReadLine(int i) =>
            ((string?)lines[i].Attribute("x1"), (string?)lines[i].Attribute("y1"),
                (string?)lines[i].Attribute("x2"), (string?)lines[i].Attribute("y2"), (string?)lines[i].Attribute("stroke"));
    }

    [Fact]
    public void Write_UsesConstructionAnchorWhenNoFiniteGeometryExists()
    {
        var ray = Entity(1, DwgEntityKind.Ray, "RAY", [100, 20, 0, 1, 0, 0]);
        var root = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(ray))).Root!;
        var segment = Assert.Single(root.Descendants(root.Name.Namespace + "line"));
        Assert.Equal("92 -28 16 16", (string?)root.Attribute("viewBox"));
        Assert.Equal("100", (string?)segment.Attribute("x1"));
        Assert.Equal("108", (string?)segment.Attribute("x2"));
    }

    [Fact]
    public void Write_SkipsOverflowingSolidProjectionAndKeepsOtherGeometry()
    {
        var solid = new DwgEntity
        {
            Handle = 1,
            TypeCode = 0x1F,
            TypeName = "SOLID",
            Kind = DwgEntityKind.Solid,
            Geometry = [0, 0, 4, 1, 0, 4, 0, 1, 4, 1, 1, 4],
            SolidExtrusion = new DwgPoint3D(0, 0.6, 0.8),
        };
        var line = Entity(2, DwgEntityKind.Line, "LINE", [0, 0, 0, 0.25, 0.25, 0]);
        var warnings = new List<string>();
        // The SOLID elevation shifts its projected Y beyond the finite range at this scale.
        string svg = WriteToString(CreateDocument(solid, line),
            new DwgSvgOptions { Scale = 1e308, ReportDiagnostic = warnings.Add });

        var root = System.Xml.Linq.XDocument.Parse(svg);
        Assert.Single(root.Descendants(XName("line")));
        Assert.Empty(root.Descendants(XName("path")));
        Assert.Contains("SOLID) skipped: non-finite coordinates", Assert.Single(warnings), StringComparison.Ordinal);
    }

    [Fact]
    public void Write_OmitsInvisibleEntitiesAndLabelsOwnedByInvisibleInserts()
    {
        var visible = Entity(1, DwgEntityKind.Line, "LINE", [0, 0, 0, 10, 5, 0]);
        var hidden = new DwgEntity
        {
            Handle = 2, Kind = DwgEntityKind.Line, TypeCode = 0x13, TypeName = "LINE",
            Geometry = [1000, 500, 0, 1050, 550, 0], IsInvisible = true,
        };
        var insert = new DwgEntity { Handle = 3, Kind = DwgEntityKind.Insert, TypeCode = 0x07, TypeName = "INSERT", IsInvisible = true };
        var attribute = new DwgEntity
        {
            Handle = 4, Kind = DwgEntityKind.Attrib, TypeCode = 0x02, TypeName = "ATTRIB",
            OwnerHandle = insert.Handle, IsModelSpace = false,
            Geometry = [2000, 0, 0, 2, 0], Text = "HIDDEN_LABEL",
        };

        Assert.Equal(WriteToString(CreateDocument(visible)),
            WriteToString(CreateDocument(visible, hidden, insert, attribute)));
    }

    [Fact]
    public void Write_ViewBoxContainsEveryEntity()
    {
        var document = CreateDocument(
            Entity(0x2A, DwgEntityKind.Line, "LINE", [10.0, 20.0, 0.0, 30.0, 20.0, 0.0]),
            Entity(0x2B, DwgEntityKind.Circle, "CIRCLE", [-50.0, 0.0, 0.0, 5.0]),
            Entity(0x2C, DwgEntityKind.Arc, "ARC", [0.0, 0.0, 0.0, 40.0, 0.1, 1.7]),
            Entity(0x2D, DwgEntityKind.Point, "POINT", [100.0, -60.0, 0.0]));

        string svg = WriteToString(document);

        string viewBox = Between(svg, "viewBox=\"", "\"");
        string[] parts = viewBox.Split(' ');
        double minX = Parse(parts[0]);
        double minY = Parse(parts[1]);
        double width = Parse(parts[2]);
        double height = Parse(parts[3]);
        // Every coordinate the entities occupy after the y flip: the circle's left edge (-55), the arc's top
        // extreme at angle 90° (y -40), the point at x 100 (flipped to y 60).
        Assert.True(minX <= -55);
        Assert.True(minY <= -40);
        Assert.True(minX + width >= 100);
        Assert.True(minY + height >= 60);
    }

    [Fact]
    public void Write_ArcPathIsWellFormedAndContinuous()
    {
        // An arc through the top cardinal: from 10° to 170° around (0,0) with r 40 passes (0, 40).
        var document = CreateDocument(Entity(0x2A, DwgEntityKind.Arc, "ARC", [0.0, 0.0, 0.0, 40.0, 10.0 * Math.PI / 180.0, 170.0 * Math.PI / 180.0]));

        string svg = WriteToString(document);

        string path = Between(svg, "<path d=\"", "\"");
        string[] tokens = path.Split(' ');
        // M x y A rx ry 0 large-arc sweep x y; a 160° span is below half a circle and the y flip makes the
        // drawing's CCW arc trace with sweep 0.
        Assert.Equal("M", tokens[0]);
        Assert.Equal("A", tokens[3]);
        Assert.Equal("40", tokens[4]);
        Assert.Equal("40", tokens[5]);
        Assert.Equal("0", tokens[7]);
        Assert.Equal("0", tokens[8]);
        Assert.StartsWith("-39.39", tokens[9], StringComparison.Ordinal);
        Assert.StartsWith("-6.94", tokens[2], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(4, "-64.25 -8 228.5 216", "M 0 0 A 106.25 106.25 0 1 0 100 0")]
    [InlineData(-4, "-64.25 -208 228.5 216", "M 0 0 A 106.25 106.25 0 1 1 100 0")]
    [InlineData(0.5, "-8 -8 116 41", "M 0 0 A 62.5 62.5 0 0 0 100 0")]
    [InlineData(-0.5, "-8 -33 116 41", "M 0 0 A 62.5 62.5 0 0 1 100 0")]
    public void Write_ViewBoxContainsBulgedPolylineWithoutUnusedCircleBounds(
        double bulge, string viewBox, string expectedPath)
    {
        var poly = Entity(1, DwgEntityKind.Polyline, "LWPOLYLINE", [0, 0, 0, 0, bulge, 100, 0, 0]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(poly)));
        Assert.Equal(viewBox, (string?)svg.Root!.Attribute("viewBox"));
        var path = Assert.Single(svg.Descendants(XName("path")));
        Assert.Equal(expectedPath, (string?)path.Attribute("d"));
    }

    [Theory]
    [InlineData(1, "0", "-8 -8 116 56")]
    [InlineData(-1, "1", "-8 -48 116 56")]
    public void Write_TiltedPolylineBulgeUsesAnExactEllipse(double bulge, string sweep, string viewBox)
    {
        var poly = Entity(1, DwgEntityKind.Polyline, "LWPOLYLINE", [0, 0, 0, 0, bulge, -100, 0, 0], normal: new DwgPoint3D(0, 0.6, 0.8));
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(poly)));
        var path = Assert.Single(svg.Descendants(XName("path")));
        string[] tokens = path.Attribute("d")!.Value.Split(' ');

        Assert.Equal(viewBox, (string?)svg.Root!.Attribute("viewBox"));
        Assert.Equal(19, tokens.Length);
        Assert.Equal("A", tokens[3]);
        Assert.Equal("A", tokens[11]);
        Assert.Equal(50, Parse(tokens[4]), 10);
        Assert.Equal(40, Parse(tokens[5]), 10);
        Assert.Equal(sweep, tokens[8]);
        Assert.Equal(50, Parse(tokens[9]), 10);
        Assert.Equal(40 * bulge, Parse(tokens[10]), 10);
        Assert.Equal(100, Parse(tokens[17]), 10);
        Assert.Equal(0, Parse(tokens[18]), 10);
    }

    [Theory]
    [InlineData(1e8, 0, 0, "matrix(1 0 0 1 0 -100000000)", "-20 -100000020 1040 40")]
    [InlineData(0, -1e8, -1e8 / 1.5e-11, "matrix(1 0 0 1 100000000 -100000000)", "99999980 -100000020 1040 40")]
    public void Write_NearlyEdgeOnBulgeKeepsArcInsideViewBoxAtLargeOffset(
        double elevation, double x, double y, string translation, string viewBox)
    {
        var poly = Entity(1, DwgEntityKind.Polyline, "LWPOLYLINE", [0, elevation, x, y, 1, x - 1000, y, 0],
            normal: new DwgPoint3D(0, 1, 1.5e-11));
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(poly)));
        var path = Assert.Single(svg.Descendants(XName("path")));
        string[] tokens = path.Attribute("d")!.Value.Split(' ');

        Assert.Equal(19, tokens.Length);
        Assert.Equal("A", tokens[3]);
        Assert.Equal("A", tokens[11]);
        Assert.Equal(500, Parse(tokens[4]), 10);
        Assert.Equal(500, Parse(tokens[9]), 10);
        Assert.Equal(1.0, (Parse(tokens[10]) - Parse(tokens[2])) / Parse(tokens[5]), 10);
        Assert.Equal(1.0, (Parse(tokens[10]) - Parse(tokens[18])) / Parse(tokens[13]), 10);
        Assert.Equal(1000, Parse(tokens[17]), 10);
        Assert.Equal(translation, (string?)path.Attribute("transform"));
        Assert.Equal(viewBox, (string?)svg.Root!.Attribute("viewBox"));
    }

    [Fact]
    public void Write_TiltedBulgeRetainsShortChordAfterLongStraightSegment()
    {
        var poly = Entity(1, DwgEntityKind.Polyline, "LWPOLYLINE", [0, 0, 1e10, 0, 0, 0, 0, 8e8, 1e-7, 0, 0],
            normal: new DwgPoint3D(0, 0.6, 0.8));
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(poly)));
        var path = Assert.Single(svg.Descendants(XName("path")));
        string data = path.Attribute("d")!.Value;

        Assert.StartsWith("M -10000000000 -0 L 0 -0 A ", data, StringComparison.Ordinal);
        Assert.EndsWith("-1E-07 -0", data, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_EdgeOnClosingBulgePreservesTheTurnAndClosesThePath()
    {
        var poly = Entity(1, DwgEntityKind.Polyline, "LWPOLYLINE", [1, 0, 0, 0, 0, 0, 100, 1], normal: new DwgPoint3D(0, 1, 0));
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(poly)));
        var path = Assert.Single(svg.Descendants(XName("path")));
        var tokens = path.Attribute("d")!.Value.Split(' ');

        Assert.Equal("MLLZ", string.Concat(tokens.Where(t => t is "M" or "L" or "A" or "Z")));
        Assert.Equal(50, Math.Abs(Parse(tokens[4])), 10);
        Assert.Equal(0, Parse(tokens[7]), 10);
    }

    [Fact]
    public void Write_ViewBoxIncludesBulgeInClosingPolylineSegment()
    {
        var poly = Entity(1, DwgEntityKind.Polyline, "LWPOLYLINE", [1, 0, 0, 0, 0, 100, 0, 4]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(poly)));
        Assert.Equal("-64.25 -208 228.5 216", (string?)svg.Root!.Attribute("viewBox"));
        var path = Assert.Single(svg.Descendants(XName("path")));
        Assert.Equal("M 0 0 L 100 0 A 106.25 106.25 0 1 0 0 0 Z", (string?)path.Attribute("d"));
    }

    [Fact]
    public void Write_ViewBoxContainsBulgedPolylineWithShortObliqueChord()
    {
        // Six-decimal coordinates would turn the oblique chord into a horizontal one.
        var poly = Entity(1, DwgEntityKind.Polyline, "LWPOLYLINE",
            [0, 0, 0, 0, 0, 0.49e-6, 0, 8e8, 0.51e-6, 0.49e-6, 0]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(poly)));
        var path = Assert.Single(svg.Descendants(XName("path")));
        string[] tokens = path.Attribute("d")!.Value.Split(' ');

        Assert.Equal("L", tokens[3]);
        Assert.Equal(0.49e-6, Parse(tokens[4]));
        Assert.Equal(0.0, Parse(tokens[5]));
        Assert.Equal("A", tokens[6]);
        Assert.Equal(98.0815986819, Parse(tokens[7]), 10);
        Assert.Equal(0.51e-6, Parse(tokens[12]));
        Assert.Equal(-0.49e-6, Parse(tokens[13]));
        Assert.Equal("-8.081598 -102.081599 212.163197 212.163197", (string?)svg.Root!.Attribute("viewBox"));
    }

    [Fact]
    public void Write_KeepsDistinctBulgedPolylineEndpointsThatWouldRoundToTheSamePoint()
    {
        // An SVG arc with identical endpoints is omitted, even with the large-arc flag set.
        var poly = Entity(1, DwgEntityKind.Polyline, "LWPOLYLINE", [0, 0, 0, 0, 8e8, 1e-7, 0, 0]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(poly)));
        var path = Assert.Single(svg.Descendants(XName("path")));
        string[] tokens = path.Attribute("d")!.Value.Split(' ');

        Assert.Equal("A", tokens[3]);
        Assert.Equal(20.0, Parse(tokens[4]));
        Assert.Equal("1", tokens[7]);
        Assert.Equal(0.0, Parse(tokens[1]));
        Assert.Equal(1e-7, Parse(tokens[9]));
        Assert.Equal("-28 -8 56 56", (string?)svg.Root!.Attribute("viewBox"));
    }

    [Fact]
    public void Write_BulgedPolylineWithIdenticalVerticesHasNoArcBounds()
    {
        var poly = Entity(1, DwgEntityKind.Polyline, "LWPOLYLINE", [0, 0, 0, 0, 8e8, 0, 0, 0]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(poly)));
        var path = Assert.Single(svg.Descendants(XName("path")));

        Assert.Equal("M 0 0 L 0 0", (string?)path.Attribute("d"));
        Assert.Equal("-8 -8 16 16", (string?)svg.Root!.Attribute("viewBox"));
    }

    [Theory]
    [InlineData(0, 1e-8, "-8 -8 16 16")]
    [InlineData(1e8, 1, "-6.039867 -8.397339 16.029875 16.197672")]
    [InlineData(1e16, 1, "-6.039867 -8.397339 16.029875 16.197672")]
    public void Write_FlatArcsWithRoundedCoincidentEndpointsRemainVisible(
        double center, double scale, string viewBox)
    {
        var arc = Entity(1, DwgEntityKind.Arc, "ARC", [center, center, 0, 2, 0.1, 0.2]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(arc), new DwgSvgOptions { Scale = scale }));
        var path = Assert.Single(svg.Descendants(XName("path")));
        string[] tokens = path.Attribute("d")!.Value.Split(' ');
        double radius = 2 * scale;
        double tolerance = radius * 1e-12;

        Assert.Equal("A", tokens[3]);
        Assert.Equal(radius, Parse(tokens[4]));
        Assert.Equal(radius, Parse(tokens[5]));
        Assert.Equal(radius * Math.Cos(0.1), Parse(tokens[1]), tolerance);
        Assert.Equal(-radius * Math.Sin(0.1), Parse(tokens[2]), tolerance);
        Assert.Equal(radius * Math.Cos(0.2), Parse(tokens[^2]), tolerance);
        Assert.Equal(-radius * Math.Sin(0.2), Parse(tokens[^1]), tolerance);
        Assert.Null(path.Attribute("transform"));
        Assert.Equal(viewBox, (string?)svg.Root!.Attribute("viewBox"));
    }

    [Fact]
    public void Write_FlatArcRetainsEndpointsThatRoundToOppositeSignedZeros()
    {
        var arc = Entity(1, DwgEntityKind.Arc, "ARC", [0, -2, 0, 2, Math.PI / 2 - 1e-7, Math.PI / 2 + 1e-7]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(arc)));
        var path = Assert.Single(svg.Descendants(XName("path")));
        string[] tokens = path.Attribute("d")!.Value.Split(' ');

        Assert.Equal("A", tokens[3]);
        Assert.Equal(2e-7, Parse(tokens[1]), 1e-14);
        Assert.Equal(-2e-7, Parse(tokens[^2]), 1e-14);
    }

    [Theory]
    [InlineData(1e10, false)]
    [InlineData(-1e18, false)]
    [InlineData(1e18, true)]
    public void Write_KeepsDistantTextFramedLikeTextAtOrigin(double offset, bool projected)
    {
        System.Xml.Linq.XElement WriteText(double x) => System.Xml.Linq.XDocument.Parse(
            WriteToString(CreateDocument(new DwgEntity
            {
                Handle = 1, TypeCode = 1, TypeName = "TEXT", Kind = DwgEntityKind.Text,
                Geometry = [x, -x, 0, 24, 0], Text = "North wing",
                TextExtrusion = projected ? new DwgPoint3D(0, 0, 1) : null,
            }))).Root!;

        var local = WriteText(0);
        var distant = WriteText(offset);
        foreach (var name in new[] { "viewBox", "width", "height" })
            Assert.Equal((string?)local.Attribute(name), (string?)distant.Attribute(name));
        Assert.Equal(Assert.Single(local.Descendants(local.Name.Namespace + "text")).ToString(),
            Assert.Single(distant.Descendants(distant.Name.Namespace + "text")).ToString());
    }

    [Theory]
    [InlineData(0, 0, 0, 456)]
    [InlineData(1, 0, -228, 228)]
    [InlineData(2, 0, -456, 0)]
    [InlineData(0, Math.PI / 2, -456, 0)]
    public void Write_LeavesRoomForWideText(int column, double rotation, double inkStart, double inkEnd)
    {
        var label = new DwgEntity
        {
            Handle = 1, TypeCode = 1, TypeName = "TEXT", Kind = DwgEntityKind.Text,
            Geometry = [0, 0, 0, 24, rotation, 0, 0, column, 0],
            Text = new string('W', 20),
        };

        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(label)));
        var box = svg.Root!.Attribute("viewBox")!.Value.Split(' ').Select(Parse).ToArray();
        int axis = rotation == 0 ? 0 : 1;
        Assert.True(box[axis] <= inkStart);
        Assert.True(box[axis] + box[axis + 2] >= inkEnd);
        var text = Assert.Single(svg.Descendants(XName("text")));
        Assert.Equal(label.Text, text.Value);
        Assert.Equal(column switch { 1 => "middle", 2 => "end", _ => "start" },
            (string?)text.Attribute("text-anchor"));
    }

    [Theory]
    [InlineData(DwgEntityKind.Text, 2, 0, 0, false, 2, 0, 0, 1)]
    [InlineData(DwgEntityKind.Text, 0.5, Math.PI / 2, 0, false, 0, -0.5, 1, 0)]
    [InlineData(DwgEntityKind.Attrib, 2, 0, Math.PI / 4, true, -2, 0, 1, -0.8)]
    [InlineData(DwgEntityKind.Text, 2, Math.PI / 2, Math.PI / 4, false, 0, -2, 1, 1)]
    public void Write_PreservesSingleLineWidthFactorBeforeSlantAndPlaneProjection(DwgEntityKind kind,
        double width, double rotation, double oblique, bool tilted, double a, double b, double c, double d)
    {
        var label = new DwgEntity
        {
            Handle = 1, TypeCode = (ushort)(kind == DwgEntityKind.Attrib ? 2 : 1), TypeName = kind.ToString(), Kind = kind,
            Geometry = [20, 30, 0, 24, rotation, width, oblique, 2, 0], Text = new string('W', 20),
            TextExtrusion = tilted ? new DwgPoint3D(0, 0.6, 0.8) : null,
        };
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(label)));
        var text = Assert.Single(svg.Descendants(XName("text")));
        var transform = Assert.IsType<string>((string?)text.Attribute("transform"));
        Assert.StartsWith("matrix(", transform);
        var m = transform[7..^1].Split(' ').Select(Parse).ToArray();
        double anchorX = tilted ? -20 : 20, anchorY = tilted ? 24 : -30;
        var expected = new[] { a, b, c, d, anchorX, anchorY };
        for (int j = 0; j < expected.Length; j++) Assert.Equal(expected[j], m[j], 6);
        Assert.Equal("0", (string?)text.Attribute("x"));
        Assert.Equal("0", (string?)text.Attribute("y"));
        Assert.Equal("end", (string?)text.Attribute("text-anchor"));
        var box = svg.Root!.Attribute("viewBox")!.Value.Split(' ').Select(Parse).ToArray();
        foreach (double x in new[] { -456.0, 0.0 })
            foreach (double y in new[] { -24.0, 0.0 })
            {
                Assert.InRange(anchorX + a * x + c * y, box[0], box[0] + box[2]);
                Assert.InRange(anchorY + b * x + d * y, box[1], box[1] + box[3]);
            }
    }

    [Theory]
    [InlineData(DwgEntityKind.Text, 0, 0)]
    [InlineData(DwgEntityKind.Text, -2, 0)]
    [InlineData(DwgEntityKind.Text, double.NaN, 0)]
    [InlineData(DwgEntityKind.Text, 1, 0)]
    [InlineData(DwgEntityKind.Text, double.MaxValue, 0)]
    [InlineData(DwgEntityKind.MText, 2, 0)]
    [InlineData(DwgEntityKind.Text, 2, 3)]
    [InlineData(DwgEntityKind.Text, 2, 5)]
    public void Write_KeepsUnitWidthInvalidWidthsAndMTextBoxWidthsUnscaled(DwgEntityKind kind, double width, int alignment)
    {
        var label = new DwgEntity
        {
            Handle = 1, TypeCode = 1, TypeName = kind.ToString(), Kind = kind,
            Geometry = [20, 30, 0, 20, 0, width, 0, alignment, 0], Text = "Text",
        };
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(label)));
        var text = Assert.Single(svg.Descendants(XName("text")));
        Assert.Null(text.Attribute("transform"));
        Assert.Equal("20", (string?)text.Attribute("x"));
        Assert.Equal("-30", (string?)text.Attribute("y"));
    }

    [Theory]
    [InlineData(0, 2, "DOOR", 16776700.5, 0)]
    [InlineData(33554432, 1, "DOOR", 16776700.5, 0)]
    [InlineData(33554432, 1, "\u2E3B", 16776448.5, Math.PI / 12)]
    [InlineData(33554432, 2, "DOOR", 16776700.5, 0)]
    public void Write_WidthScaleDoesNotCollapseShortLine(double start, double factor, string glyphs, double span, double oblique)
    {
        double far = start + span;
        var label = new DwgEntity
        {
            Handle = 3,
            TypeCode = 1,
            TypeName = "TEXT",
            Kind = DwgEntityKind.Text,
            Geometry = [far, 0, 0, 101, 0, factor, oblique, 0, 0],
            Text = glyphs,
        };
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(
            Entity(1, DwgEntityKind.Line, "LINE", [start, 0, 0, start + 1, 0, 0]),
            Entity(2, DwgEntityKind.Line, "LINE", [start, 0, 0, far, 0, 0]), label)));
        var lines = svg.Descendants(XName("line")).ToArray();
        Assert.Equal(2, lines.Length);
        var shortLine = lines[0];
        float x1 = (float)Parse(shortLine.Attribute("x1")!.Value);
        float x2 = (float)Parse(shortLine.Attribute("x2")!.Value);
        Assert.Equal(1, (double)x2 - x1);
        if (factor != 1)
            Assert.StartsWith("matrix(2 0 0 1 ", (string?)Assert.Single(svg.Descendants(XName("text"))).Attribute("transform"));
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(33554432, 1)]
    [InlineData(33554432, 2)]
    public void Write_WidthScaleDoesNotChangeArcChord(double start, double factor)
    {
        double far = start + 16776700.5;
        var label = new DwgEntity
        {
            Handle = 3,
            TypeCode = 1,
            TypeName = "TEXT",
            Kind = DwgEntityKind.Text,
            Geometry = [far, 0, 0, 101, 0, factor, 0, 0, 0],
            Text = "DOOR",
        };
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(
            Entity(1, DwgEntityKind.Line, "LINE", [start, 0, 0, far, 0, 0]),
            Entity(2, DwgEntityKind.Arc, "ARC", [start + 2.5, 0, 0, 1, Math.PI / 3, 2 * Math.PI / 3]), label)));
        var arc = Assert.Single(svg.Descendants(XName("path"))).Attribute("d")!.Value.Split(' ');
        Assert.Equal(1, Math.Abs((double)(float)Parse(arc[^2]) - (float)Parse(arc[1])), 6);
        Assert.Equal((float)Parse(arc[2]), (float)Parse(arc[^1]));
        Assert.Equal(1, (float)Parse(arc[4]));
        if (factor != 1)
            Assert.StartsWith("matrix(2 0 0 1 ", (string?)Assert.Single(svg.Descendants(XName("text"))).Attribute("transform"));
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(33554432, 1)]
    [InlineData(33554432, 2)]
    public void Write_WidthScaleDoesNotStretchShortLine(double start, double factor)
    {
        double far = start + 16776701.5;
        var label = new DwgEntity
        {
            Handle = 3,
            TypeCode = 1,
            TypeName = "TEXT",
            Kind = DwgEntityKind.Text,
            Geometry = [far, 0, 0, 102, 0, factor, 0, 0, 0],
            Text = "DOOR",
        };
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(
            Entity(1, DwgEntityKind.Line, "LINE", [start, 0, 0, start + 1, 0, 0]),
            Entity(2, DwgEntityKind.Line, "LINE", [start, 0, 0, far, 0, 0]), label)));
        var lines = svg.Descendants(XName("line")).ToArray();
        Assert.Equal(2, lines.Length);
        Assert.Equal(1, (double)(float)Parse(lines[0].Attribute("x2")!.Value) - (float)Parse(lines[0].Attribute("x1")!.Value));
    }

    [Theory]
    [InlineData(2.2e38, 0)]
    [InlineData(1e-50, 0)]
    [InlineData(1e-50, Math.PI / 4)]
    [InlineData(1.35e308, 0)]
    [InlineData(1.45e308, 0)]
    [InlineData(1.45e308, Math.PI / 4)]
    public void Write_WidthScaleWithUnusablePaddedBoundsKeepsTheDrawing(double factor, double oblique)
    {
        var line = Entity(1, DwgEntityKind.Line, "LINE", [0, 2, 0, 10, 2, 0]);
        var label = new DwgEntity
        {
            Handle = 2,
            TypeCode = 1,
            TypeName = "TEXT",
            Kind = DwgEntityKind.Text,
            Geometry = [0, 0, 0, 1, 0, factor, oblique, 0, 0],
            Text = "W",
        };
        string output = WriteToString(CreateDocument(line, label));
        label.Geometry![5] = 1;
        Assert.Equal(WriteToString(CreateDocument(line, label)), output);
    }

    [Theory]
    [InlineData("\u2E3A", 16)]
    [InlineData("\u2E3B", 24)]
    public void Write_WidthScaleIncludesMultiEmDash(string glyph, double advance)
    {
        var label = new DwgEntity
        {
            Handle = 1,
            TypeCode = 1,
            TypeName = "TEXT",
            Kind = DwgEntityKind.Text,
            Geometry = [0, 0, 0, 2, 0, 4, 0, 0, 0],
            Text = glyph,
        };
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(label)));
        var view = svg.Root!.Attribute("viewBox")!.Value.Split(' ').Select(Parse).ToArray();
        Assert.True(view[0] + view[2] >= advance);
        Assert.StartsWith("matrix(4 0 0 1 ", (string?)Assert.Single(svg.Descendants(XName("text"))).Attribute("transform"));
    }

    [Fact]
    public void Write_WidthScalePreservesLocalInkBeforeTranslating()
    {
        var origin = new DwgEntity
        {
            Handle = 1,
            TypeCode = 1,
            TypeName = "TEXT",
            Kind = DwgEntityKind.Text,
            Geometry = [-18014398509481984d, 0, 0, 1, 0, 1, 0, 0, 0],
            Text = "W",
        };
        var label = new DwgEntity
        {
            Handle = 2,
            TypeCode = 1,
            TypeName = "TEXT",
            Kind = DwgEntityKind.Text,
            Geometry = [0, 0, 0, 1, 0, 1e17, 0, 0, 0],
            Text = "W",
        };
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(origin, label)));
        var view = svg.Root!.Attribute("viewBox")!.Value.Split(' ').Select(Parse).ToArray();
        var text = svg.Descendants(XName("text")).Last();
        var matrix = text.Attribute("transform")!.Value[7..^1].Split(' ').Select(Parse).ToArray();
        Assert.Equal(1e17, matrix[0]);
        Assert.True(view[0] + view[2] >= matrix[4] + matrix[0]);
    }

    [Theory]
    [InlineData(8e307)]
    [InlineData(1.5e38)]
    [InlineData(2.2e38)]
    public void Write_WidthScaleWithUnusableCombinedBoundsKeepsTheDrawing(double factor)
    {
        var line = Entity(1, DwgEntityKind.Line, "LINE", [0, 2, 0, 10, 2, 0]);
        var left = new DwgEntity
        {
            Handle = 2,
            TypeCode = 1,
            TypeName = "TEXT",
            Kind = DwgEntityKind.Text,
            Geometry = [0, 0, 0, 1, 0, factor, 0, 0, 0],
            Text = "W",
        };
        var right = new DwgEntity
        {
            Handle = 3,
            TypeCode = 1,
            TypeName = "TEXT",
            Kind = DwgEntityKind.Text,
            Geometry = [0, 0, 0, 1, 0, factor, 0, 2, 0],
            Text = "W",
        };
        var ordinary = new DwgEntity
        {
            Handle = 4,
            TypeCode = 1,
            TypeName = "TEXT",
            Kind = DwgEntityKind.Text,
            Geometry = [0, 20, 0, 24, 0, 2, 0, 0, 0],
            Text = "DOOR",
        };
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(line, left, right, ordinary)));
        var labels = svg.Descendants(XName("text")).ToArray();
        Assert.Equal(3, labels.Length);
        Assert.StartsWith("matrix(2 0 0 1 ", (string?)labels[2].Attribute("transform"));
        Assert.Contains(labels.Take(2), label => label.Attribute("transform") is null);
        Assert.All(svg.Root!.Attribute("viewBox")!.Value.Split(' '), value => Assert.True(float.IsFinite((float)Parse(value))));
        Assert.Single(svg.Descendants(XName("line")));
    }

    [Fact]
    public void Write_WidthScaleFallbackKeepsExplicitTextOpacity()
    {
        // Both labels are fully transparent and use the unusable width factor from the
        // fallback test above, so the fallback copy must carry the same opacity.
        DwgEntity Label(ulong handle, double align) => new()
        {
            Handle = handle, TypeCode = 1, TypeName = "TEXT", Kind = DwgEntityKind.Text,
            Geometry = [0, 0, 0, 1, 0, 1.5e38, 0, align, 0], Text = "W",
            Transparency = 0x02000000,
        };
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(Label(2, 0), Label(3, 2))));
        var labels = svg.Descendants(XName("text")).ToArray();
        Assert.Equal(2, labels.Length);
        Assert.All(labels, label => Assert.Equal("0", (string?)label.Attribute("opacity")));
        Assert.Contains(labels, label => label.Attribute("transform") is null);
    }

    [Fact]
    public void Write_DoesNotRoundNarrowTextWidthAxisToZero()
    {
        var label = new DwgEntity
        {
            Handle = 1, TypeCode = 1, TypeName = "TEXT", Kind = DwgEntityKind.Text,
            Geometry = [0, 0, 0, 1e7, 0, 1e-7, 0, 0, 0], Text = "W",
        };
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(label)));
        var text = Assert.Single(svg.Descendants(XName("text")));
        var m = Assert.IsType<string>((string?)text.Attribute("transform"))[7..^1].Split(' ').Select(Parse).ToArray();
        Assert.Equal(1e-7, m[0]);
        Assert.Equal(1, m[3]);
    }

    [Theory]
    [InlineData(DwgEntityKind.Text, Math.PI / 4, 0, false, 1, 0, -1, 1)]
    [InlineData(DwgEntityKind.Text, 7 * Math.PI / 4, 0, false, 1, 0, 1, 1)]
    [InlineData(DwgEntityKind.Text, Math.PI / 4, Math.PI / 2, false, 0, -1, 1, 1)]
    [InlineData(DwgEntityKind.Attrib, Math.PI / 4, 0, true, -1, 0, 1, -0.8)]
    public void Write_ShearsSingleLineTextBeforePlaneProjection(DwgEntityKind kind, double oblique, double rotation,
        bool tilted, double a, double b, double c, double d)
    {
        var label = new DwgEntity
        {
            Handle = 1, TypeCode = (ushort)(kind == DwgEntityKind.Attrib ? 2 : 1), TypeName = kind.ToString(), Kind = kind,
            Geometry = [20, 30, 0, 20, rotation, 1, oblique, 0, 0], Text = "W",
            TextExtrusion = tilted ? new DwgPoint3D(0, 0.6, 0.8) : null,
        };

        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(label)));
        var text = Assert.Single(svg.Descendants(XName("text")));
        var transform = Assert.IsType<string>((string?)text.Attribute("transform"));
        Assert.StartsWith("matrix(", transform);
        var m = transform[7..^1].Split(' ').Select(Parse).ToArray();
        double anchorX = tilted ? -20 : 20, anchorY = tilted ? 24 : -30;
        Assert.Equal(new[] { a, b, c, d, anchorX, anchorY }, m);
        Assert.Equal("0", (string?)text.Attribute("x"));
        Assert.Equal("0", (string?)text.Attribute("y"));

        var box = svg.Root!.Attribute("viewBox")!.Value.Split(' ').Select(Parse).ToArray();
        foreach (double x in new[] { 0.0, 20.0 })
            foreach (double y in new[] { -20.0, 0.0 })
            {
                Assert.InRange(anchorX + a * x + c * y, box[0], box[0] + box[2]);
                Assert.InRange(anchorY + b * x + d * y, box[1], box[1] + box[3]);
            }
    }

    [Theory]
    [InlineData(DwgEntityKind.Text, 0)]
    [InlineData(DwgEntityKind.Text, Math.PI / 2)]
    [InlineData(DwgEntityKind.Text, double.NaN)]
    [InlineData(DwgEntityKind.MText, 7)]
    public void Write_DoesNotTreatInvalidSlantOrMTextAttachmentAsShear(DwgEntityKind kind, double slot)
    {
        var label = new DwgEntity
        {
            Handle = 1, TypeCode = 1, TypeName = kind.ToString(), Kind = kind,
            Geometry = [20, 30, 0, 20, 0, 1, slot, 0, 0], Text = "Text",
        };

        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(label)));
        var text = Assert.Single(svg.Descendants(XName("text")));
        Assert.Null(text.Attribute("transform"));
        Assert.Equal("20", (string?)text.Attribute("x"));
        Assert.Equal("-30", (string?)text.Attribute("y"));
        Assert.Equal(kind == DwgEntityKind.MText ? "text-after-edge" : "alphabetic",
            (string?)text.Attribute("dominant-baseline"));
    }

    [Fact]
    public void Write_ViewBoxIncludesShearedDescenders()
    {
        const double angle = 75 * Math.PI / 180;
        var label = new DwgEntity
        {
            Handle = 1, TypeCode = 1, TypeName = "TEXT", Kind = DwgEntityKind.Text,
            Geometry = [20, 30, 0, 36, 0, 1, angle, 0, 0], Text = "j",
        };

        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(label)));
        var text = Assert.Single(svg.Descendants(XName("text")));
        var m = Assert.IsType<string>((string?)text.Attribute("transform"))[7..^1].Split(' ').Select(Parse).ToArray();
        var box = svg.Root!.Attribute("viewBox")!.Value.Split(' ').Select(Parse).ToArray();

        // Descenders extend below the baseline, where the shear moves them left of the baseline box.
        double descender = 36 * 0.25;
        foreach (double dx in new[] { 0.0, 36 * 0.6 })
            foreach (double dy in new[] { -36.0, descender })
            {
                Assert.InRange(m[4] + m[0] * dx + m[2] * dy, box[0], box[0] + box[2]);
                Assert.InRange(m[5] + m[1] * dx + m[3] * dy, box[1], box[1] + box[3]);
            }

        Assert.True(box[0] < 20 - Math.Tan(angle) * descender);
    }

    [Theory]
    [InlineData("j", 36, 75, 3, "text-before-edge")]
    [InlineData("\u00C5", 100, 85, 1, "text-after-edge")]
    [InlineData("j", 36, 75, 2, "central")]
    [InlineData("j", 36, 75, 0, "alphabetic")]
    public void Write_ViewBoxIncludesShearedInkAroundAlignedLabels(
        string value, double height, double slantDegrees, double vertical, string baseline)
    {
        double angle = slantDegrees * Math.PI / 180;
        var label = new DwgEntity
        {
            Handle = 1, TypeCode = 1, TypeName = "TEXT", Kind = DwgEntityKind.Text,
            Geometry = [20, 30, 0, height, 0, 1, angle, 0, vertical], Text = value,
        };

        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(label)));
        var text = Assert.Single(svg.Descendants(XName("text")));
        Assert.Equal(baseline, (string?)text.Attribute("dominant-baseline"));
        var m = Assert.IsType<string>((string?)text.Attribute("transform"))[7..^1].Split(' ').Select(Parse).ToArray();
        var box = svg.Root!.Attribute("viewBox")!.Value.Split(' ').Select(Parse).ToArray();

        double width = height * 0.6;
        double top = vertical switch { 3 => 0, 2 => -height / 2, _ => -height };
        double overhang = height * 0.25;
        foreach (double dx in new[] { 0.0, width })
            foreach (double dy in new[] { top - overhang, top + height + overhang })
            {
                Assert.InRange(m[4] + m[0] * dx + m[2] * dy, box[0], box[0] + box[2]);
                Assert.InRange(m[5] + m[1] * dx + m[3] * dy, box[1], box[1] + box[3]);
            }
    }

    [Theory]
    [InlineData(Math.PI / 4, 0, 0.0)]
    [InlineData(Math.PI / 4, 1, -150.0)]
    [InlineData(Math.PI / 4, 2, -300.0)]
    [InlineData(7 * Math.PI / 4, 0, 0.0)]
    [InlineData(7 * Math.PI / 4, 1, -150.0)]
    [InlineData(7 * Math.PI / 4, 2, -300.0)]
    [InlineData(0.0, 1, -150.0)]
    public void Write_ViewBoxIncludesShearedInkWiderThanTheEstimatedRun(double rotation, double horizontal, double inkLeft)
    {
        // A 45 degree turn with a 45 degree slant leaves one local axis without any
        // reach along one screen axis, so the run's own width has to cover its ink.
        const double height = 100, inkWidth = 300, capHeight = 72;
        var label = new DwgEntity
        {
            Handle = 1, TypeCode = 1, TypeName = "TEXT", Kind = DwgEntityKind.Text,
            Geometry = [20, 30, 0, height, rotation, 1, Math.PI / 4, horizontal, 0], Text = "DOOR",
        };

        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(label)));
        var text = Assert.Single(svg.Descendants(XName("text")));
        var m = Assert.IsType<string>((string?)text.Attribute("transform"))[7..^1].Split(' ').Select(Parse).ToArray();
        var box = svg.Root!.Attribute("viewBox")!.Value.Split(' ').Select(Parse).ToArray();

        // Capital letters of a common sans-serif face advance about three ems for this word,
        // which is wider than the four-character estimate used for plain text bounds.
        foreach (double dx in new[] { inkLeft, inkLeft + inkWidth })
            foreach (double dy in new[] { -capHeight, 0.0 })
            {
                Assert.InRange(m[4] + m[0] * dx + m[2] * dy, box[0], box[0] + box[2]);
                Assert.InRange(m[5] + m[1] * dx + m[3] * dy, box[1], box[1] + box[3]);
            }
    }

    [Fact]
    public void Write_ProjectsMTextPlanesWithoutMovingWorldAnchors()
    {
        var drawing = DwgDocument.Open(TestFiles.PublicDrawing("mtext-plane-ac1032.dwg"));
        var input = drawing.Entities.Where(e => e.Kind == DwgEntityKind.MText)
            .ToDictionary(e => e.PlainText!);
        Assert.Equal(new DwgPoint3D(0, 0.6, 0.8), input["TILTED"].MTextExtrusion);
        Assert.Equal(new DwgPoint3D(0, 0, -1), input["MIRRORED"].MTextExtrusion);
        Assert.Equal(new DwgPoint3D(0, 1, 0), input["EDGE"].MTextExtrusion);

        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(drawing));
        var labels = svg.Descendants(XName("text")).ToDictionary(e => e.Value);
        Assert.Equal(2, labels.Count);
        Assert.Equal("matrix(1 0 0 0.8 20 -30)", (string?)labels["TILTED"].Attribute("transform"));
        Assert.Equal("matrix(1 0 0 -1 70 -30)", (string?)labels["MIRRORED"].Attribute("transform"));
        Assert.Single(svg.Descendants(XName("line")));
    }

    [Fact]
    public void Write_UsesTheSpatialMTextBaseline()
    {
        var label = new DwgEntity
        {
            Handle = 1, TypeCode = 0x2C, TypeName = "MTEXT", Kind = DwgEntityKind.MText,
            Geometry = [20, 30, 7, 10, Math.PI / 2, 0, 1], Text = "SLOPED",
            MTextExtrusion = new(0, 0.6, 0.8), MTextXAxis = new(0, 0.8, -0.6),
        };

        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(label)));
        var text = Assert.Single(svg.Descendants(XName("text")));
        Assert.Equal("matrix(0 -0.8 1 0 20 -30)", (string?)text.Attribute("transform"));
    }

    [Fact]
    public void Write_KeepsSmallDistantTextVisibleWhenTheMarginSurvivesRounding()
    {
        string WriteText(double x) => WriteToString(CreateDocument(new DwgEntity
        {
            Handle = 1, TypeCode = 1, TypeName = "TEXT", Kind = DwgEntityKind.Text,
            Geometry = [x, 0, 0, 2, 0], Text = "A",
        }));

        Assert.Equal(WriteText(0), WriteText(100_000_000));
    }

    [Fact]
    public void Write_FullTurnArcUsesACircle()
    {
        var document = CreateDocument(Entity(1, DwgEntityKind.Arc, "ARC", [0, 0, 0, 5, 0, 0]));

        string svg = WriteToString(document);

        Assert.Single(System.Xml.Linq.XDocument.Parse(svg).Descendants(XName("circle")));
    }

    [Theory]
    [InlineData(0, 1, 5, "M 1 -2 L 4 -2 L 4 -3 L 1 -3 Z", 1, 4, 2, "-7 -11 19 17")]
    [InlineData(0, -1, 5, "M -1 -2 L -4 -2 L -4 -3 L -1 -3 Z", -1, -4, 2, "-12 -11 19 17")]
    [InlineData(0.6, 0.8, 5, "M -1 -1.4 L -4 -1.4 L -4 -0.6 L -1 -0.6 Z", -1, -4, 1.4, "-12 -9.4 19 16.8")]
    public void Write_ProjectsHatchOcsIntoWorldTopView(
        double normalY, double normalZ, double elevation, string expectedPath,
        double lineX1, double lineX2, double lineY, string expectedViewBox)
    {
        var hatch = new DwgEntity
        {
            Handle = 1, TypeCode = 0x4E, TypeName = "HATCH", Kind = DwgEntityKind.Hatch,
            ColorIndex = 3,
            Hatch = new DwgHatchData
            {
                PatternName = "SOLID",
                IsSolidFill = true,
                Elevation = elevation,
                Extrusion = new(0, normalY, normalZ),
                Loops = [new DwgHatchLoop
                {
                    Flags = 2,
                    Points = [new(1, 2), new(4, 2), new(4, 3), new(1, 3)],
                }],
            },
        };

        // WCS line coincides with the first projected hatch edge.
        var line = Entity(2, DwgEntityKind.Line, "LINE", [lineX1, lineY, 0, lineX2, lineY, 0]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(hatch, line)));
        var path = Assert.Single(svg.Descendants(XName("path")));
        Assert.Equal(expectedPath, (string?)path.Attribute("d"));
        Assert.Equal("evenodd", (string?)path.Attribute("fill-rule"));
        Assert.Equal(expectedViewBox, (string?)svg.Root!.Attribute("viewBox"));
        var control = Assert.Single(svg.Descendants(XName("line")));
        Assert.Equal(lineX1, Parse((string)control.Attribute("x1")!));
        Assert.Equal(lineX2, Parse((string)control.Attribute("x2")!));
        Assert.Equal(-lineY, Parse((string)control.Attribute("y1")!));
        Assert.Equal(-lineY, Parse((string)control.Attribute("y2")!));
    }

    [Fact]
    public void Write_TiltedCircleKeepsItsProjectedCenterAndRadii()
    {
        var entity = new DwgEntity
        {
            Handle = 1, TypeCode = 0x12, TypeName = "CIRCLE", Kind = DwgEntityKind.Circle,
            Geometry = [2, 3, 5, 4], CircularExtrusion = new(0, 0.6, 0.8),
        };
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(entity)));
        var path = Assert.Single(svg.Descendants(XName("path")));
        Assert.Equal("matrix(1 0 0 1 -2 -0.5999999999999996)", (string?)path.Attribute("transform"));
        string[] tokens = path.Attribute("d")!.Value.Split(' ');
        Assert.Equal(4, tokens.Count(t => t == "A"));
        Assert.Equal(-4, Parse(tokens[1]), 9);
        Assert.Equal(0, Parse(tokens[2]), 9);
        Assert.Equal(4, Parse(tokens[4]), 9);
        Assert.Equal(3.2, Parse(tokens[5]), 9);
        Assert.Equal("Z", tokens[^1]);
    }

    [Fact]
    public void Write_TiltedArcKeepsDistinctLocalEndpointsAtLargeWorldOffset()
    {
        var entity = new DwgEntity
        {
            Handle = 1, TypeCode = 0x11, TypeName = "ARC", Kind = DwgEntityKind.Arc,
            Geometry = [100_000_000, 0, 100_000_000, 8, -0.2, 0.2],
            CircularExtrusion = new(0, 1, 1e-9),
        };
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(entity)));
        var path = Assert.Single(svg.Descendants(XName("path")));
        Assert.Null(path.Attribute("transform"));
        Assert.Equal("-16 -8 16.159467 16", (string?)svg.Root!.Attribute("viewBox"));
        string[] tokens = path.Attribute("d")!.Value.Split(' ');
        Assert.Single(tokens, t => t == "A");
        Assert.Equal(-8 * Math.Cos(0.2), Parse(tokens[1]), 12);
        Assert.Equal(8e-9 * -Math.Sin(0.2), Parse(tokens[2]), 15);
        Assert.Equal(8e-9 * Math.Sin(0.2), Parse(tokens[^1]), 15);
        Assert.Equal(8e-9, Parse(tokens[5]), 15);
    }

    [Theory]
    [InlineData(1, "0")]
    [InlineData(-1, "1")]
    public void Write_EllipseUsesTrueArcsAndKeepsProjectionDirection(double normalZ, string sweep)
    {
        var entity = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE", [0, 0, 0, 8, 0, 0, 0.5, 0, Math.PI * 1.5, 0, 0, normalZ]);
        string svg = WriteToString(CreateDocument(entity));
        string[] tokens = Between(svg, "<path d=\"", "\"").Split(' ');

        Assert.Equal(3, tokens.Count(t => t == "A"));
        Assert.DoesNotContain("L", tokens);
        Assert.DoesNotContain("Z", tokens);
        Assert.Equal("M", tokens[0]);
        Assert.Equal(8, Parse(tokens[1]), 10);
        Assert.Equal(0, Parse(tokens[2]), 10);
        for (int i = 3; i < tokens.Length; i += 8)
        {
            Assert.Equal(8, Parse(tokens[i + 1]), 10);
            Assert.Equal(4, Parse(tokens[i + 2]), 10);
            Assert.Equal("0", tokens[i + 4]); // No individual segment spans more than a quarter turn.
            Assert.Equal(sweep, tokens[i + 5]);
        }
        Assert.Equal(0, Parse(tokens[^2]), 10);
        Assert.Equal(4 * normalZ, Parse(tokens[^1]), 10);
    }

    [Fact]
    public void Write_FullObliqueEllipseClosesWithFourArcs()
    {
        var entity = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE",
            [4, 7, 0, 8, 4, -3, 0.65, 0, Math.Tau, 0, 0.6, 0.8]);
        string[] tokens = Between(WriteToString(CreateDocument(entity)), "<path d=\"", "\"").Split(' ');
        Assert.Equal(4, tokens.Count(t => t == "A"));
        Assert.Equal("Z", tokens[^1]);
        Assert.Equal(tokens[1], tokens[^3]);
        Assert.Equal(tokens[2], tokens[^2]);
        // The projected conjugate axes aren't orthogonal: neither their lengths nor the
        // angle of the projected 3D major vector can directly serve as SVG arc parameters.
        Assert.NotEqual(Math.Sqrt(80), Parse(tokens[4]), 6);
        Assert.NotEqual(-Math.Atan2(4, 8) * 180 / Math.PI, Parse(tokens[6]), 6);
    }

    [Fact]
    public void Write_EdgeOnEllipseKeepsTheInteriorTurningPoint()
    {
        var entity = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE",
            [0, 0, 0, 7, 0, 0, 0.5, Math.PI / 2, Math.PI * 1.5, 0, 1, 0]);
        string[] tokens = Between(WriteToString(CreateDocument(entity)), "<path d=\"", "\"").Split(' ');
        Assert.DoesNotContain("A", tokens);
        Assert.Contains("L", tokens);
        Assert.Equal(-7, Enumerable.Range(0, tokens.Length / 3).Min(i => Parse(tokens[i * 3 + 1])), 10);
        Assert.Equal(0, Parse(tokens[1]), 10);
        Assert.Equal(0, Parse(tokens[^2]), 10);
    }

    [Fact]
    public void Write_ViewBoxContainsEllipticalArcAtLargeWorldOffset()
    {
        var ellipse = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE",
            [1e18, 0, 0, 32, 0, 0, 0.5, Math.Tau - 0.4, 0.4, 0, 0, 1]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(ellipse)));
        var path = Assert.Single(svg.Descendants(XName("path")));
        string[] tokens = path.Attribute("d")!.Value.Split(' ');

        Assert.Equal("A", tokens[3]);
        Assert.Equal(32 * Math.Cos(0.4), Parse(tokens[1]), 10);
        Assert.Equal(32, Parse(tokens[4]), 10);
        // The drawing offset is shared by the viewport and all of its content.
        Assert.Equal("21.473952 -14.230693 18.526048 28.461387", (string?)svg.Root!.Attribute("viewBox"));
        Assert.Null(path.Parent!.Attribute("transform"));
        Assert.Null(path.Attribute("transform"));
    }

    [Fact]
    public void Write_RebasedViewBoxAlsoContainsOtherGeometry()
    {
        double centerX = Math.BitIncrement(1e18);
        var ellipse = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE",
            [centerX, 0, 0, 32, 0, 0, 0.5, Math.Tau - 0.4, 0.4, 0, 0, 1]);
        var line = Entity(2, DwgEntityKind.Line, "LINE", [centerX, -25, 0, centerX, 25, 0]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(ellipse, line)));
        var path = Assert.Single(svg.Descendants(XName("path")));
        var svgLine = Assert.Single(svg.Descendants(XName("line")));

        Assert.Equal("-8 -33 48 66", (string?)svg.Root!.Attribute("viewBox"));
        Assert.Same(path.Parent, svgLine.Parent);
        Assert.Null(path.Attribute("transform"));
        Assert.Equal("0", (string?)svgLine.Attribute("x1"));
        Assert.Equal("0", (string?)svgLine.Attribute("x2"));
    }

    [Fact]
    public void Write_EllipseKeepsDistinctLocalEndpointsAtLargeWorldOffset()
    {
        var entity = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE",
            [100_000_000, 100_000_000, 0, 100, 0, 0, 0.5, Math.PI - 0.4, Math.PI + 0.4, 0, 1, 1e-10]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(entity)));
        var path = Assert.Single(svg.Descendants(XName("path")));
        Assert.Null(path.Attribute("transform"));
        Assert.Equal("-108 -8 23.893901 16", (string?)svg.Root!.Attribute("viewBox"));
        string[] tokens = path.Attribute("d")!.Value.Split(' ');

        Assert.Single(tokens, t => t == "A");
        Assert.Equal(-100 * Math.Cos(0.4), Parse(tokens[1]), 11);
        Assert.Equal(-5e-9 * Math.Sin(0.4), Parse(tokens[2]), 15);
        Assert.Equal(5e-9 * Math.Sin(0.4), Parse(tokens[^1]), 15);
        Assert.Equal(5e-9, Parse(tokens[5]), 15);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1e8)]
    [InlineData(1e18)]
    [InlineData(-1e18)]
    public void Write_PreservesCircleDiameterAndFramingAtDistantCoordinates(double offset)
    {
        var circle = Entity(1, DwgEntityKind.Circle, "CIRCLE", [offset, offset, 0, 3]);
        var root = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(circle))).Root!;
        var shape = Assert.Single(root.Descendants(root.Name.Namespace + "circle"));
        var view = root.Attribute("viewBox")!.Value.Split(' ').Select(Parse).ToArray();
        double cx = (float)(double)shape.Attribute("cx")!;
        double cy = (float)(double)shape.Attribute("cy")!;
        double r = (double)shape.Attribute("r")!;

        Assert.Equal(6d, (double)(float)(cx + r) - (float)(cx - r));
        Assert.Equal(6d, (double)(float)(cy + r) - (float)(cy - r));
        Assert.Equal(22d, view[2]);
        Assert.Equal(22d, view[3]);
        Assert.Equal(11d, cx - (float)view[0]);
        Assert.Equal(11d, cy - (float)view[1]);
    }

    [Fact]
    public void Write_PreservesCircleWhenItsCenterRoundsBeforeTheRadiusIsApplied()
    {
        string WriteCircle(double x) => WriteToString(CreateDocument(
            Entity(1, DwgEntityKind.Circle, "CIRCLE", [x, 0, 0, 1])));

        Assert.Equal(WriteCircle(0), WriteCircle(100_000_004));
    }

    [Theory]
    [InlineData(1e8, 4, false, false)]
    [InlineData(1e18, 256, false, false)]
    [InlineData(-1e18, 256, true, false)]
    [InlineData(1e18, 4, true, true)]
    public void Write_DistantHatchMatchesTheSameHatchAtTheOrigin(double world, double step, bool gradient, bool tilted)
    {
        string Draw(double offset)
        {
            double xy = tilted ? 0 : offset;
            DwgHatchLoop Square(double near, double far, uint flags) => new()
            {
                Flags = flags,
                Points = [new(xy + near, xy + near), new(xy + far, xy + near),
                    new(xy + far, xy + far), new(xy + near, xy + far)],
            };
            var hatch = new DwgEntity
            {
                Handle = 1, TypeCode = 0x4E, TypeName = "HATCH", Kind = DwgEntityKind.Hatch,
                Hatch = new DwgHatchData
                {
                    IsSolidFill = true, IsGradient = gradient,
                    Gradient = gradient ? GradientHatch("LINEAR", 0).Hatch!.Gradient : null,
                    Elevation = tilted ? offset : 0,
                    Extrusion = tilted ? new DwgPoint3D(0, 0.6, 0.8) : new DwgPoint3D(0, 0, 1),
                    Loops = [Square(0, 4 * step, 1), Square(step, 3 * step, 0)],
                },
            };
            return WriteToString(CreateDocument(hatch));
        }

        Assert.Equal(Draw(0), Draw(world));
    }

    [Theory]
    [InlineData(true, 16, 0, 32, 1, "M 0 25.6 ")]
    [InlineData(false, 128, 128, 0, 1.5, "M 192 0 ")]
    public void Write_DistantCoplanarHatchesKeepTheirSpacing(
        bool tilted, double size, double dx, double dy, double scale, string secondStart)
    {
        string Draw(double offset)
        {
            DwgEntity Square(ulong handle, double x, double y) => new()
            {
                Handle = handle, TypeCode = 0x4E, TypeName = "HATCH", Kind = DwgEntityKind.Hatch,
                Hatch = new DwgHatchData
                {
                    IsSolidFill = true,
                    Elevation = tilted ? offset : 0,
                    Extrusion = tilted ? new(0, 0.6, 0.8) : new(0, 0, 1),
                    Loops = [new DwgHatchLoop
                    {
                        Flags = 1,
                        Points = [new(x, y), new(x + size, y), new(x + size, y + size), new(x, y + size)],
                    }],
                },
            };
            double start = tilted ? 0 : offset;
            return WriteToString(CreateDocument(Square(1, start, 0), Square(2, start + dx, dy)),
                new DwgSvgOptions { Scale = scale });
        }

        string control = Draw(0);
        var paths = System.Xml.Linq.XDocument.Parse(control).Descendants(XName("path")).ToArray();
        Assert.Equal(2, paths.Length);
        Assert.StartsWith(secondStart, (string)paths[1].Attribute("d")!, StringComparison.Ordinal);
        Assert.Equal(control, Draw(1e18));
    }

    [Theory]
    [InlineData(DwgEntityKind.Hatch)]
    [InlineData(DwgEntityKind.Line)]
    [InlineData(DwgEntityKind.XLine)]
    public void Write_DistantHatchSharesItsScaledEdgeWithOtherGeometry(DwgEntityKind kind)
    {
        string Draw(double x)
        {
            DwgEntity Square(ulong handle, double left, double elevation) => new()
            {
                Handle = handle, TypeCode = 0x4E, TypeName = "HATCH", Kind = DwgEntityKind.Hatch,
                Hatch = new DwgHatchData
                {
                    IsSolidFill = true, Elevation = elevation, Extrusion = new(0, 0, 1),
                    Loops = [new DwgHatchLoop
                    {
                        Flags = 1,
                        Points = [new(left, 0), new(left + 128, 0), new(left + 128, 128), new(left, 128)],
                    }],
                },
            };
            var adjacent = kind switch
            {
                DwgEntityKind.Line => Entity(2, kind, "LINE", [x + 128, 0, 0, x + 128, 128, 0]),
                DwgEntityKind.XLine => Entity(2, kind, "XLINE", [x + 128, 0, 0, 0, 1, 0]),
                _ => Square(2, x + 128, 1),
            };
            return WriteToString(CreateDocument(Square(1, x, 0), adjacent), new DwgSvgOptions { Scale = 1.5 });
        }

        string control = Draw(0);
        Assert.Contains(kind == DwgEntityKind.Hatch ? "M 192 0 " : "x1=\"192\"", control, StringComparison.Ordinal);
        Assert.Equal(control, Draw(1e18));
    }

    [Theory]
    [InlineData(1e8)]
    [InlineData(1e18)]
    public void Write_WideHatchDoesNotLoseAHoleNearItsOriginalOrigin(double width)
    {
        var hatch = SolidTestHatch([new(0, 0), new(width, 0), new(width, 10), new(0, 10)],
            [new(1, 4), new(3, 4), new(3, 6), new(1, 6)]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(hatch)));
        var path = Assert.Single(svg.Descendants(XName("path")));
        string[] hole = path.Attribute("d")!.Value.Split('M')[2].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2f, (float)Parse(hole[3]) - (float)Parse(hole[0]));
    }

    [Fact]
    public void Write_WideHatchPreservesSlantedHoleAreaAfterFloatConversion()
    {
        var hatch = SolidTestHatch([new(0, 0), new(1e8, 0), new(1e8, 20), new(0, 20)],
            [new(1, 2), new(5, 10), new(15, 18), new(11, 10)]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(hatch)));
        string[] hole = Assert.Single(svg.Descendants(XName("path"))).Attribute("d")!
            .Value.Split('M')[2].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var vertices = Enumerable.Range(0, 4).Select(i =>
            (X: (double)(float)Parse(hole[i * 3]), Y: (double)(float)Parse(hole[i * 3 + 1]))).ToArray();
        double area2 = 0;
        for (int i = 1; i < 3; i++)
        {
            var a = vertices[i];
            var b = vertices[i + 1];
            var o = vertices[0];
            area2 += (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        }
        Assert.Equal(48, Math.Abs(area2) / 2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Write_ScaledDistantVerticalConstructionLineRemainsVisible(bool withPoint)
    {
        string Draw(double x)
        {
            var line = Entity(1, DwgEntityKind.XLine, "XLINE", [x, 0, 0, 0, 1, 0]);
            var point = Entity(2, DwgEntityKind.Point, "POINT", [x, 0, 0]);
            return WriteToString(withPoint ? CreateDocument(line, point) : CreateDocument(line),
                new DwgSvgOptions { Scale = 1.5 });
        }

        string near = Draw(0);
        Assert.Contains("x1=\"0\"", near, StringComparison.Ordinal);
        Assert.Equal(near, Draw(1e18 + 128));
    }

    [Theory]
    [InlineData(1e18, 0)]
    [InlineData(-1e18, 0)]
    [InlineData(1e18, 1)]
    [InlineData(-1e18, -1)]
    public void Write_ScaledDistantFlatPolylineKeepsItsShapeAndJoinsTheLine(double x, double bulge)
    {
        string Draw(double origin)
        {
            var polyline = Entity(1, DwgEntityKind.Polyline, "LWPOLYLINE",
                [0, 0, origin, 0, bulge, origin + 128, 0, 0, origin + 128, 128, 0]);
            var line = Entity(2, DwgEntityKind.Line, "LINE", [origin + 128, 128, 0, origin + 256, 128, 0]);
            return WriteToString(CreateDocument(polyline, line), new DwgSvgOptions { Scale = 1.5 });
        }

        string near = Draw(0);
        Assert.Contains("L 192 -192", near, StringComparison.Ordinal);
        Assert.Equal(near, Draw(x));
    }

    [Theory]
    [InlineData(DwgEntityKind.Solid, 0, 1e18)]
    [InlineData(DwgEntityKind.Face3d, 0, -1e18)]
    [InlineData(DwgEntityKind.Face3d, 2, 1e18)]
    public void Write_ScaledDistantFlatQuadMatchesOrigin(DwgEntityKind kind, int hidden, double offset)
    {
        string Draw(double x)
        {
            double topLeft = kind == DwgEntityKind.Solid ? x : x + 128;
            double topRight = kind == DwgEntityKind.Solid ? x + 128 : x;
            var entity = Entity(1, kind, kind == DwgEntityKind.Solid ? "SOLID" : "3DFACE",
                [x, 0, 0, x + 128, 0, 0, topLeft, 128, 0, topRight, 128, 0], hidden: (byte)hidden);
            return WriteToString(CreateDocument(entity), new DwgSvgOptions { Scale = 1.5 });
        }

        string near = Draw(0);
        Assert.Contains("192 -192", near, StringComparison.Ordinal);
        Assert.Equal(near, Draw(offset));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1e18)]
    public void Write_XLineStaysOnDistantSolidEdgeRegardlessOfAnchor(double anchorY)
    {
        const double x = 1e18;
        var solid = Entity(1, DwgEntityKind.Solid, "SOLID",
            [x, x, 0, x + 128, x, 0, x, x + 128, 0, x + 128, x + 128, 0]);
        var xline = Entity(2, DwgEntityKind.XLine, "XLINE", [x + 128, anchorY, 0, 0, 1, 0]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(solid, xline), new DwgSvgOptions { Scale = 1.5 }));

        var line = Assert.Single(svg.Descendants(XName("line")));
        Assert.Equal(192, (double)line.Attribute("x1")!);
        Assert.Equal(192, (double)line.Attribute("x2")!);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Write_ClippedRayAnchorDoesNotMoveDistantSolidEdge(bool incoming)
    {
        const double x = 1e18;
        var solid = Entity(1, DwgEntityKind.Solid, "SOLID",
            [x, x, 0, x + 128, x, 0, x, x + 128, 0, x + 128, x + 128, 0]);
        var document = incoming
            ? CreateDocument(solid, Entity(2, DwgEntityKind.Ray, "RAY", [x + 128, 0, 0, 0, 1, 0]))
            : CreateDocument(solid, Entity(2, DwgEntityKind.XLine, "XLINE", [x + 128, 0, 0, 0, 1, 0]),
                Entity(3, DwgEntityKind.Ray, "RAY", [0, 0, 0, 0, -1, 0]));
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(document, new DwgSvgOptions { Scale = 1.5 }));

        var line = Assert.Single(svg.Descendants(XName("line")));
        Assert.Equal(192, (double)line.Attribute("x1")!);
        Assert.Equal(192, (double)line.Attribute("x2")!);
        Assert.Equal(-200, (double)line.Attribute("y1")!);
        Assert.Equal(8, (double)line.Attribute("y2")!);
    }

    [Theory]
    [InlineData(8000000.5, 9000000)]
    [InlineData(8000001.5, 8999999)]
    public void Write_WideSolidKeepsFilledAreaAfterFloatConversion(double x, double y)
    {
        var solid = Entity(1, DwgEntityKind.Solid, "SOLID",
            [17000000, 0, 0, x, y, 0, x - 1, y, 0, 1000000, 16000000, 0]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(solid), new DwgSvgOptions { Scale = 1 }));

        var vertices = Assert.Single(svg.Descendants(XName("path"))).Attribute("d")!.Value
            .Split(['M', 'L', 'Z', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(value => (double)(float)Parse(value)).Chunk(2).ToArray();
        Assert.Equal(4, vertices.Length);
        double twiceArea = 0;
        for (int i = 0; i < vertices.Length; i++)
        {
            var a = vertices[i];
            var b = vertices[(i + 1) % vertices.Length];
            twiceArea += a[0] * b[1] - a[1] * b[0];
        }
        Assert.Equal(8000000, Math.Abs(twiceArea) / 2);
    }

    [Theory]
    [InlineData(1000000.5)]
    [InlineData(1000001.5)]
    public void Write_WideFaceKeepsOnePixelVisibleEdgeAfterFloatConversion(double x)
    {
        var face = Entity(1, DwgEntityKind.Face3d, "3DFACE",
            [16777216, 0, 0, 16777248, 0, 0, x, 100, 0, x - 1, 100, 0], hidden: 10);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(face), new DwgSvgOptions { Scale = 1 }));

        string[] edge = Assert.Single(svg.Descendants(XName("path"))).Attribute("d")!.Value.Split('M')[1]
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(1f, (float)Parse(edge[0]) - (float)Parse(edge[3]));
    }

    [Fact]
    public void Write_DistantFlatPolylineKeepsNearbyLineLength()
    {
        var polyline = Entity(1, DwgEntityKind.Polyline, "LWPOLYLINE",
            [0, 0, 1e18, 0, 0, 1e18 + 128, 0, 0]);
        var line = Entity(2, DwgEntityKind.Line, "LINE", [1, 2, 0, 5, 2, 0]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(polyline, line)));

        var segment = Assert.Single(svg.Descendants(XName("line")));
        Assert.Equal(4, (double)segment.Attribute("x2")! - (double)segment.Attribute("x1")!);
        var path = Assert.Single(svg.Descendants(XName("path")));
        Assert.Equal("M 0 0 L 128 0", (string?)path.Attribute("d"));
        Assert.StartsWith("matrix(1 0 0 1 1E+18 ", (string?)path.Attribute("transform"), StringComparison.Ordinal);
    }

    [Fact]
    public void Write_FlatPolylinePreservesHalfIntegerLineEndpoints()
    {
        var polyline = Entity(1, DwgEntityKind.Polyline, "LWPOLYLINE",
            [0, 0, 16_777_216, 0, 0, 16_777_248, 0, 0]);
        var line = Entity(2, DwgEntityKind.Line, "LINE", [999_999.5, 0, 0, 1_000_000.5, 0, 0]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(polyline, line)));

        var segment = Assert.Single(svg.Descendants(XName("line")));
        Assert.Equal(1f, (float)segment.Attribute("x2")! - (float)segment.Attribute("x1")!);
        var path = Assert.Single(svg.Descendants(XName("path")));
        Assert.StartsWith("matrix(1 0 0 1 16777216 ", (string?)path.Attribute("transform"), StringComparison.Ordinal);
    }

    [Fact]
    public void Write_FlatPolylineDoesNotMergeLineEndpointsAtAFinerFloatSpacing()
    {
        var polyline = Entity(1, DwgEntityKind.Polyline, "LWPOLYLINE",
            [0, 0, 16_777_216.45, 0, 0, 16_777_248.45, 0, 0]);
        var line = Entity(2, DwgEntityKind.Line, "LINE",
            [8_400_000.45, 0, 0, 8_400_000.55, 0, 0]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(polyline, line)));

        var segment = Assert.Single(svg.Descendants(XName("line")));
        Assert.Equal(1f, (float)segment.Attribute("x2")! - (float)segment.Attribute("x1")!);
    }

    [Fact]
    public void Write_FlatPolylineSharesViewportAxesWithCircle()
    {
        var polyline = Entity(1, DwgEntityKind.Polyline, "LWPOLYLINE",
            [0, 0, 100_000_000, 16_777_215, 0, 100_000_032, 16_777_215, 0]);
        var circle = Entity(2, DwgEntityKind.Circle, "CIRCLE", [100_000_032, 16_777_220, 0, 1]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(polyline, circle)));

        var disk = Assert.Single(svg.Descendants(XName("circle")));
        float y = (float)disk.Attribute("cy")!, radius = (float)disk.Attribute("r")!;
        Assert.Equal(2f, (y + radius) - (y - radius));
        Assert.Equal(32f, (float)disk.Attribute("cx")!);
    }

    [Fact]
    public void Write_FlatPolylineSharesViewportAxesWithVerticalLine()
    {
        var polyline = Entity(1, DwgEntityKind.Polyline, "LWPOLYLINE",
            [0, 0, 100_000_000, 16_777_215, 0, 100_000_032, 16_777_215, 0]);
        var line = Entity(2, DwgEntityKind.Line, "LINE", [100_000_032, 16_777_216, 0, 100_000_032, 16_777_217, 0]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(polyline, line)));

        var segment = Assert.Single(svg.Descendants(XName("line")));
        float y = (float)segment.Attribute("y1")!;
        Assert.Equal(1f, y - (float)segment.Attribute("y2")!);
        var path = Assert.Single(svg.Descendants(XName("path")));
        string[] points = path.Attribute("d")!.Value.Split(' ');
        string[] matrix = path.Attribute("transform")!.Value.TrimEnd(')').Split(' ');
        Assert.Equal(32f, (float)Parse(points[4]) - (float)Parse(points[1]));
        Assert.Equal((float)segment.Attribute("x1")!, (float)Parse(points[4]) + (float)Parse(matrix[4]));
        Assert.Equal(y + 1, (float)Parse(points[5]) + (float)Parse(matrix[5]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1e8)]
    public void Write_FlatPolylineKeepsShortArcChordOnPreciseAxis(double y)
    {
        Assert.Equal(1e-7f, FlatArcChordX([0, 0, -10, y, 0, 0, y, 8e8, 1e-7, y, 0]));
    }

    [Theory]
    [InlineData(1, 1.0000000001, 8e15)]
    [InlineData(1_000_000, 1_000_000.25, 8e6)]
    public void Write_FlatPolylineRejectsOriginThatCollapsesArcChord(double start, double end, double bulge)
    {
        var polyline = Entity(1, DwgEntityKind.Polyline, "LWPOLYLINE",
            [0, 0, 16_777_216, 0, 0, start, 0, bulge, end, 0, 0]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(polyline)));
        string[] tokens = Assert.Single(svg.Descendants(XName("path"))).Attribute("d")!.Value.Split(' ');
        Assert.Equal("A", tokens[6]);
        Assert.Equal(end - start, Parse(tokens[12]) - Parse(tokens[4]));
        Assert.Equal((float)end - (float)start, (float)Parse(tokens[12]) - (float)Parse(tokens[4]));
        Assert.True(Parse(svg.Root!.Attribute("viewBox")!.Value.Split(' ')[3]) >= 399_999);
    }

    [Fact]
    public void Write_FlatPolylineKeepsReconstructedMajorArcInsideViewport()
    {
        var polyline = Entity(1, DwgEntityKind.Polyline, "LWPOLYLINE",
            [0, 0, 16_777_216, 0, 0, 4_000_000.5, 0, 8e6, 4_000_001.5, 1, 0]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(polyline)));
        string[] tokens = Assert.Single(svg.Descendants(XName("path"))).Attribute("d")!.Value.Split(' ');
        AssertMajorArcInsideViewport(svg, tokens[4..], -1);
    }

    [Fact]
    public void Write_DistantSolidKeepsReconstructedMajorArcInsideViewport()
    {
        const double x = 20000000.5;
        var solid = Entity(1, DwgEntityKind.Solid, "SOLID",
            [x, 0, 0, x + 128, 0, 0, x, 128, 0, x + 128, 128, 0]);
        var arc = Entity(2, DwgEntityKind.Arc, "ARC",
            [9585787.937626993, 0, 0, 2000000, 0.7853985169508388, 0.7853978098440577]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(solid, arc), new DwgSvgOptions { Scale = 1 }));
        var paths = svg.Descendants(XName("path"));
        var data = Assert.Single(paths, p => p.Attribute("d")!.Value.Contains(" A ", StringComparison.Ordinal));
        AssertMajorArcInsideViewport(svg, data.Attribute("d")!.Value.Split(' ')[1..], 1);
        Assert.NotNull(Assert.Single(paths, p => p != data).Attribute("transform"));
    }

    [Theory]
    [InlineData(0.7853966633974483)]
    [InlineData(0.7853963633974483)]
    public void Write_NearFullArcWithShortRoundedChordKeepsItsCenter(double end)
    {
        // The chord spans several float steps, yet is too short for a renderer to recover the center from it.
        const double cx = 1044764.2456017268, radius = 2000000;
        var arc = Entity(1, DwgEntityKind.Arc, "ARC", [cx, 0, 0, radius, 0.7853996633974483, end]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(arc)));
        string[] tokens = Assert.Single(svg.Descendants(XName("path"))).Attribute("d")!.Value.Split(' ')[1..];
        Assert.Equal(26, tokens.Length);
        for (int i = 0; i < 24; i += 8)
        {
            var (x, y, r) = RoundedArcCenter(tokens, i);
            Assert.InRange(x, cx - 1, cx + 1);
            Assert.InRange(y, -1, 1);
            Assert.Equal(radius, r);
        }

        AssertArcInsideViewport(svg, tokens);
    }

    [Fact]
    public void Write_NearFullArcKeepsItsCenterBesideEdgeOnEllipse()
    {
        const double cx = 9585787.937626993, radius = 2000000;
        var ellipse = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE",
            [20000000.5, 0, 0, 0.4, 0, 0, 0.5, 0, Math.Tau, 0, 1, 0]);
        var arc = Entity(2, DwgEntityKind.Arc, "ARC",
            [cx, 0, 0, radius, 0.7853985169508388, 0.7853978098440577]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(ellipse, arc)));
        string[] tokens = svg.Descendants(XName("path")).Last().Attribute("d")!.Value.Split(' ')[1..];
        Assert.Equal(26, tokens.Length);
        for (int i = 0; i < 24; i += 8)
        {
            Assert.Equal("0", tokens[i + 6]);
            var (x, y, r) = RoundedArcCenter(tokens, i);
            Assert.InRange(x, cx - 1, cx + 1);
            Assert.InRange(y, -1, 1);
            Assert.Equal(radius, r);
        }

        AssertMajorArcInsideViewport(svg, tokens, 1);
    }

    [Fact]
    public void Write_NearFullArcKeepsSplitBesideMovedVerticalLine()
    {
        const double cx = 9585787.937626993, radius = 2000000;
        foreach (double lineX in new[] { 1900000000.0, 2000000000.0 })
        {
            var arc = Entity(1, DwgEntityKind.Arc, "ARC",
                [cx, 0, 0, radius, 0.7853985169508388, 0.7853978098440577]);
            var line = Entity(2, DwgEntityKind.Line, "LINE", [lineX, 3, 0, lineX, 4, 0]);
            var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(arc, line)));
            var path = Assert.Single(svg.Descendants(XName("path")),
                p => p.Attribute("d")!.Value.Contains(" A ", StringComparison.Ordinal));
            string[] tokens = path.Attribute("d")!.Value.Split(' ')[1..];
            Assert.Equal(26, tokens.Length);
            for (int i = 0; i < 24; i += 8)
            {
                Assert.Equal("0", tokens[i + 6]);
                var (x, y, r) = RoundedArcCenter(tokens, i);
                Assert.InRange(x, cx - 1, cx + 1);
                Assert.InRange(y, -1, 1);
                Assert.Equal(radius, r);
            }

            AssertMajorArcInsideViewport(svg, tokens, 1);
        }
    }

    [Fact]
    public void Write_NearFullArcKeepsSingleCommandOnTangentXLine()
    {
        const double cx = 805306368, radius = 14144;
        double start = Math.Asin(64.0 / radius);
        var arc = Entity(1, DwgEntityKind.Arc, "ARC", [cx, 0, 0, radius, start, -start]);
        var xline = Entity(2, DwgEntityKind.XLine, "XLINE", [0, radius, 0, 1, 0, 0]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(arc, xline)));
        string[] tokens = svg.Descendants(XName("path")).Last().Attribute("d")!.Value.Split(' ')[1..];
        Assert.Equal(10, tokens.Length);
        Assert.Equal("1", tokens[6]);
        var (x, y, r) = RoundedArcCenter(tokens, 0);
        Assert.InRange(x, cx - 0.2, cx + 0.2);
        Assert.InRange(y, -0.2, 0.2);
        Assert.Equal(radius, r);
        AssertArcInsideViewport(svg, tokens);
    }

    [Theory]
    [InlineData(0, 1, 0)]
    [InlineData(10000000, 0, 1)]
    public void Write_DistantEllipseKeepsReconstructedMajorArcInsideViewport(double y, double normalY, double normalZ)
    {
        var ellipse = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE",
            [20000000.5, y, 0, 0.4, 0, 0, 0.5, 0, Math.Tau, 0, normalY, normalZ]);
        var arc = Entity(2, DwgEntityKind.Arc, "ARC",
            [9585787.937626993, 0, 0, 2000000, 0.7853985169508388, 0.7853978098440577]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(ellipse, arc)));
        var paths = svg.Descendants(XName("path")).ToArray();
        Assert.Equal(2, paths.Length);
        AssertMajorArcInsideViewport(svg, paths[1].Attribute("d")!.Value.Split(' ')[1..], 1);
        Assert.NotNull(paths[0].Attribute("transform"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Write_FallbackBesideEdgeOnEllipseDoesNotRotateMajorArcChord(bool isCircle)
    {
        var ellipse = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE",
            [20000000, 0, 0, 0.4, 0, 0, 0.5, 0, Math.Tau, 0, 1, 0]);
        var arc = Entity(2, DwgEntityKind.Arc, "ARC",
            [7585787.937626993, 0, 0, 2000000, 0.7853985169508388, 0.7853978098440577]);
        var other = isCircle
            ? Entity(3, DwgEntityKind.Circle, "CIRCLE", [20000000.5, 0, 0, 1])
            : Entity(3, DwgEntityKind.Line, "LINE", [20000000.5, 0, 0, 20000000.5, 1, 0]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(ellipse, arc, other)));
        var path = svg.Descendants(XName("path")).Last();
        AssertMajorArcInsideViewport(svg, path.Attribute("d")!.Value.Split(' ')[1..], 1);
        if (isCircle)
            Assert.Equal(1, (double)Assert.Single(svg.Descendants(XName("circle"))).Attribute("r")!);
        else
            Assert.Equal(1, Math.Abs((double)Assert.Single(svg.Descendants(XName("line"))).Attribute("y2")!));
    }

    [Fact]
    public void Write_CoarserArcCenterKeepsMajorArcChordBesideEdgeOnEllipse()
    {
        var ellipse = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE",
            [20000000.5, 0, 0, 0.4, 0, 0, 0.5, 0, Math.Tau, 0, 1, 0]);
        var arc = Entity(2, DwgEntityKind.Arc, "ARC",
            [7585788.437626993, 0, 0, 2000000, 0.7853985169508388, 0.7853978098440577]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(ellipse, arc)));
        var path = svg.Descendants(XName("path")).Last();
        AssertMajorArcInsideViewport(svg, path.Attribute("d")!.Value.Split(' ')[1..], 1);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1e15)]
    public void Write_WideEllipseKeepsItsCenterInsideRoundedViewport(double x)
    {
        var ellipse = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE",
            [x, 0, 0, 10000000, 0, 0, 0.5, 0, Math.Tau, 0, 0, 1]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(ellipse)));
        var path = Assert.Single(svg.Descendants(XName("path")));
        var matrix = path.Attribute("transform")?.Value.Split(' ');
        float center = matrix is null ? 0 : (float)Parse(matrix[4]);
        string[] view = svg.Root!.Attribute("viewBox")!.Value.Split(' ');
        Assert.Equal(10400000f, center - (float)Parse(view[0]));
        Assert.Equal(20800000f, (float)Parse(view[2]));
    }

    [Theory]
    [InlineData(10_000_000, null)]
    [InlineData(2_000_000, DwgEntityKind.Circle)]
    [InlineData(10_000_000, DwgEntityKind.Line)]
    public void Write_WideMajorArcBesideCollapsedEllipseStaysInsideViewport(double radius, DwgEntityKind? extra)
    {
        const double x = 100_000_000;
        double angle = Math.Asin(1 / Math.Sqrt(2) / radius);
        var ellipse = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE",
            [x, 0, 0, 2, 0, 0, 0.5, 0, Math.Tau, 0, 1, 0]);
        var arc = Entity(2, DwgEntityKind.Arc, "ARC",
            [x, 0, 0, radius, Math.PI / 4 + angle, Math.PI / 4 - angle]);
        var document = extra switch
        {
            DwgEntityKind.Circle => CreateDocument(ellipse, arc, Entity(3, DwgEntityKind.Circle, "CIRCLE", [x, 20_000_000, 0, 10])),
            DwgEntityKind.Line => CreateDocument(ellipse, arc, Entity(3, DwgEntityKind.Line, "LINE", [x, 0, 0, 0, 0, 0])),
            _ => CreateDocument(ellipse, arc),
        };
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(document));
        var path = svg.Descendants(XName("path")).Last();
        AssertMajorArcInsideViewport(svg, path.Attribute("d")!.Value.Split(' ')[1..], 1);
        if (extra == DwgEntityKind.Line)
        {
            var line = Assert.Single(svg.Descendants(XName("line")));
            Assert.Equal(0, (float)line.Attribute("x1")!);
            Assert.Equal(-x, (float)line.Attribute("x2")!);
            Assert.Equal(0, (float)line.Attribute("y1")!);
            Assert.Equal(0, (float)line.Attribute("y2")!);
        }
    }

    [Fact]
    public void Write_UnitSpacingKeepsMajorArcChordAcrossHalfPixelTies()
    {
        const double x = 9_000_000, radius = 100;
        double angle = Math.Asin(1 / (Math.Sqrt(2) * radius));
        // The world endpoints round in opposite directions at X + 70.5 and X + 71.5.
        double center = x + 71 - Math.Sqrt(4999.75);
        var ellipse = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE",
            [x, 1, 0, 0.25, 0, 0, 0.5, 0, Math.Tau, 0, 1, 0]);
        var arc = Entity(2, DwgEntityKind.Arc, "ARC",
            [center, 0, 0, radius, Math.PI / 4 + angle, Math.PI / 4 - angle]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(ellipse, arc)));
        var path = svg.Descendants(XName("path")).Last();
        AssertMajorArcInsideViewport(svg, path.Attribute("d")!.Value.Split(' ')[1..], 1);
    }

    [Fact]
    public void Write_OffsetEdgeOnEllipseKeepsNearbyMajorArcInsideViewport()
    {
        var ellipse = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE",
            [100000000, 1, 0, 2, 0, 0, 0.5, 0, Math.Tau, 0, 1, 0]);
        var arc = Entity(2, DwgEntityKind.Arc, "ARC",
            [100000000, 0, 0, 100, Math.PI / 4 + 0.007071, Math.PI / 4 - 0.007071]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(ellipse, arc)));
        var path = svg.Descendants(XName("path")).Last();
        AssertMajorArcInsideViewport(svg, path.Attribute("d")!.Value.Split(' ')[1..], 1, 0.001);
    }

    [Fact]
    public void Write_FallbackKeepsMajorArcEndpointsDistinctBesideEdgeOnEllipseAndLine()
    {
        var ellipse = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE",
            [20000000, -20000000, 0, 0.4, 0, 0, 0.5, 0, Math.Tau, 0, 1, 0]);
        var arc = Entity(2, DwgEntityKind.Arc, "ARC",
            [7585787.937626993, -10414215.062373007, 0, 2000000, 0.7853985169508388, 0.7853978098440577]);
        var line = Entity(3, DwgEntityKind.Line, "LINE", [20000001.5, -20000001.5, 0, 20000001.5, -20000000.5, 0]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(ellipse, arc, line)));
        var tokens = svg.Descendants(XName("path")).Last().Attribute("d")!.Value.Split(' ')[1..];
        Assert.NotEqual(((float)Parse(tokens[0]), (float)Parse(tokens[1])), ((float)Parse(tokens[^2]), (float)Parse(tokens[^1])));
        AssertMajorArcInsideViewport(svg, tokens, 1);
    }

    [Fact]
    public void Write_FullEllipseAndWideMajorArcStayInsideRoundedViewport()
    {
        const double x = 1e15;
        var ellipse = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE", [x, 0, 0, 2, 0, 0, 0.5, 0, Math.Tau, 0, 0, 1]);
        var arc = Entity(2, DwgEntityKind.Arc, "ARC", [x, 0, 0, 10000001.5, 0, -0.00025]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(ellipse, arc)));
        var paths = svg.Descendants(XName("path")).ToArray();
        string[] view = svg.Root!.Attribute("viewBox")!.Value.Split(' ');
        var matrix = paths[0].Attribute("transform")?.Value.Split(' ');
        float center = matrix is null ? 0 : (float)Parse(matrix[4]);
        // The ellipse stays clear of the left edge of the rounded viewBox.
        Assert.True(center - (float)Parse(view[0]) > 1);
        AssertArcInsideViewport(svg, paths[1].Attribute("d")!.Value.Split(' ')[1..]);
    }

    [Theory]
    [InlineData(DwgEntityKind.Line)]
    [InlineData(DwgEntityKind.Circle)]
    [InlineData(DwgEntityKind.Point)]
    public void Write_WideMajorArcKeepsChordBesideShapesThatDoNotNeedTheViewport(DwgEntityKind extra)
    {
        const double x = 100_000_000, radius = 10_000_000;
        double angle = Math.Asin(1 / Math.Sqrt(2) / radius);
        var ellipse = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE", [x, 0, 0, 2, 0, 0, 0.5, 0, Math.Tau, 0, 1, 0]);
        var arc = Entity(2, DwgEntityKind.Arc, "ARC", [x, 0, 0, radius, Math.PI / 4 + angle, Math.PI / 4 - angle]);
        var other = extra switch
        {
            // 0.1 has no exact float, but the same value is written in either frame.
            DwgEntityKind.Line => Entity(3, DwgEntityKind.Line, "LINE", [x, 0.1, 0, 0, 0.1, 0]),
            DwgEntityKind.Circle => Entity(3, DwgEntityKind.Circle, "CIRCLE", [0, 0, 0, 1024]),
            _ => Entity(3, DwgEntityKind.Point, "POINT", [0, 0, 0]),
        };
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(ellipse, arc, other)));
        var path = svg.Descendants(XName("path")).Last();
        AssertMajorArcInsideViewport(svg, path.Attribute("d")!.Value.Split(' ')[1..], 1);
    }

    [Fact]
    public void Write_ConcentricMajorArcsKeepTheirCentersBesideEdgeOnEllipse()
    {
        var ellipse = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE",
            [20000000.5, 0, 0, 0.4, 0, 0, 0.5, 0, Math.Tau, 0, 1, 0]);
        var outer = Entity(2, DwgEntityKind.Arc, "ARC",
            [9585787.937626993, 0, 0, 2000000, 0.7853985169508388, 0.7853978098440577]);
        var inner = Entity(3, DwgEntityKind.Arc, "ARC",
            [9585787.937626993, 0, 0, 585785.7305204256, 0.7853993705056865, 0.78539695628921]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(ellipse, outer, inner)));
        foreach (var path in svg.Descendants(XName("path")).Skip(1))
            AssertMajorArcInsideViewport(svg, path.Attribute("d")!.Value.Split(' ')[1..], 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Write_RepeatedEllipseOriginsDoNotUseUpTheSearchBesideMajorArc(bool arcOriginFirst)
    {
        var entities = new List<DwgEntity>();
        for (int i = 0; i < 8; i++)
            entities.Add(Entity((ulong)(i + 1), DwgEntityKind.Ellipse, "ELLIPSE",
                [20000000, 0, 0, 0.4 - i * 0.01, 0, 0, 0.5, 0, Math.Tau, 0, 1, 0]));
        var sharedCenter = Entity(20, DwgEntityKind.Ellipse, "ELLIPSE",
            [9585787.437626993, 0, 0, 15, 0, 0, 0.5, 0, Math.Tau, 0, 1, 0]);
        if (arcOriginFirst) entities.Insert(0, sharedCenter);
        else entities.Add(sharedCenter);
        entities.Add(Entity(30, DwgEntityKind.Arc, "ARC",
            [9585787.437626993, 0, 0, 2000000, 0.7853985169508388, 0.7853978098440577]));
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(entities.ToArray())));
        AssertMajorArcInsideViewport(svg, svg.Descendants(XName("path")).Last().Attribute("d")!.Value.Split(' ')[1..], 1);
    }

    [Fact]
    public void Write_ClippedRayBesideDistantEllipseKeepsItsRun()
    {
        var ellipse = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE", [1e9, 0, 0, 0.4, 0, 0, 0.5, 0, Math.Tau, 0, 1, 0]);
        var line = Entity(2, DwgEntityKind.Line, "LINE", [1, 0, 0, 5, 0, 0]);
        var ray = Entity(3, DwgEntityKind.Ray, "RAY", [1019999980, 0, 0, 1, 0, 0]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(ellipse, line, ray)));
        var clipped = svg.Descendants(XName("line")).Last();
        Assert.True((float)Parse(clipped.Attribute("x2")!.Value) - (float)Parse(clipped.Attribute("x1")!.Value) >= 1);
    }

    [Fact]
    public void Write_UnitSemicircleKeepsItsRadiusBesideDistantEllipseAndLine()
    {
        var ellipse = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE", [1e9, 0, 0, 0.4, 0, 0, 0.5, 0, Math.Tau, 0, 1, 0]);
        var line = Entity(2, DwgEntityKind.Line, "LINE", [0, 0, 0, 66, 0, 0]);
        var arc = Entity(3, DwgEntityKind.Arc, "ARC", [1000000032, 0, 0, 1, 0, Math.PI]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(ellipse, line, arc)));
        var tokens = svg.Descendants(XName("path")).Last().Attribute("d")!.Value.Split(' ');
        // A chord longer than twice the radius makes the renderer enlarge the radius.
        Assert.True(Math.Abs((float)Parse(tokens[9]) - (float)Parse(tokens[1])) <= 2);
    }

    [Fact]
    public void Write_SeparateLinesAndEllipsesStayApartBesideHugeEllipseAndCircle()
    {
        var huge = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE", [1e18, 0, 0, 1e11, 0, 0, 0.5, 0, Math.Tau, 0, 0, 1]);
        var circle = Entity(2, DwgEntityKind.Circle, "CIRCLE", [1e18, 0, 0, 1]);
        var first = Entity(3, DwgEntityKind.Line, "LINE", [1, 0, 0, 1, 30, 0]);
        var second = Entity(4, DwgEntityKind.Line, "LINE", [20, 0, 0, 20, 30, 0]);
        var firstEllipse = Entity(5, DwgEntityKind.Ellipse, "ELLIPSE", [1, 0, 0, 0.4, 0, 0, 0.5, 0, Math.Tau, 0, 1, 0]);
        var secondEllipse = Entity(6, DwgEntityKind.Ellipse, "ELLIPSE", [20, 0, 0, 0.4, 0, 0, 0.5, 0, Math.Tau, 0, 1, 0]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(
            CreateDocument(huge, circle, first, second, firstEllipse, secondEllipse)));
        var xs = svg.Descendants(XName("line")).Select(l => (float)Parse(l.Attribute("x1")!.Value)).ToArray();
        Assert.Equal(2, xs.Length);
        Assert.True(Math.Abs(xs[1] - xs[0]) >= 1);
        // The two small ellipses keep different matrix offsets, or one of them sits at the frame origin.
        var offsets = svg.Descendants(XName("path")).Skip(1)
            .Select(p => p.Attribute("transform")?.Value.Split(' ') is { } m ? (float)Parse(m[4]) : 0f).ToArray();
        Assert.Equal(2, offsets.Length);
        Assert.True(Math.Abs(offsets[1] - offsets[0]) >= 1);
    }

    [Fact]
    public void Write_RayKeepsLengthInsideTheRoundedViewBoxBesideDistantEllipse()
    {
        var ellipse = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE", [1000000094, 0, 0, 0.4, 0, 0, 0.5, 0, Math.Tau, 0, 1, 0]);
        var line = Entity(2, DwgEntityKind.Line, "LINE", [0, 0, 0, 66, 0, 0]);
        var far = Entity(3, DwgEntityKind.Line, "LINE", [-2e9, 0, 0, -2e9, 5, 0]);
        var ray = Entity(4, DwgEntityKind.Ray, "RAY", [1060000084, 0, 0, 1, 0, 0]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(ellipse, line, far, ray)));
        string[] view = svg.Root!.Attribute("viewBox")!.Value.Split(' ');
        double left = (float)Parse(view[0]), right = left + (float)Parse(view[2]);
        var clipped = svg.Descendants(XName("line")).Last();
        double x1 = (float)Parse(clipped.Attribute("x1")!.Value), x2 = (float)Parse(clipped.Attribute("x2")!.Value);
        Assert.True(Math.Min(Math.Max(x1, x2), right) - Math.Max(Math.Min(x1, x2), left) >= 1);
    }

    [Fact]
    public void Write_MajorArcStaysInsideRoundedViewBoxWhenALineWouldGainFromAMoreDistantFrame()
    {
        // The arc keeps all four extrema inside in the frame chosen without scoring; a frame that
        // fixes the line shortens its float chord and pushes the rebuilt arc past the left edge.
        var ellipse = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE", [200000000, 0, 0, 0.4, 0, 0, 0.5, 0, Math.Tau, 0, 1, 0]);
        var line = Entity(2, DwgEntityKind.Line, "LINE", [0, 0, 0, 18, 0, 0]);
        var arc = Entity(3, DwgEntityKind.Arc, "ARC",
            [-125400000, 0, 0, 56400000, 1.256637157180598, 1.2566369656912364]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(ellipse, line, arc)));
        AssertArcInsideViewport(svg, svg.Descendants(XName("path")).Last().Attribute("d")!.Value.Split(' ')[1..]);
    }

    [Fact]
    public void Write_MinorArcKeepsItsChordLengthBesideDistantEllipseAndLine()
    {
        var ellipse = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE", [1e9, 0, 0, 0.4, 0, 0, 0.5, 0, Math.Tau, 0, 1, 0]);
        var line = Entity(2, DwgEntityKind.Line, "LINE", [0, 0, 0, 66, 0, 0]);
        double half = Math.Asin(1e-5);
        var arc = Entity(3, DwgEntityKind.Arc, "ARC", [1000000032, 0, 0, 100000, Math.PI / 2 - half, Math.PI / 2 + half]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(ellipse, line, arc)));
        var tokens = svg.Descendants(XName("path")).Last().Attribute("d")!.Value.Split(' ')[1..];
        // The drawn chord is two units long; float rounding may not stretch it to dozens of pixels.
        Assert.True(Math.Abs((float)Parse(tokens[8]) - (float)Parse(tokens[0])) <= 3);
    }

    [Theory]
    [InlineData(19, false, 0)]
    [InlineData(19, true, 0)]
    [InlineData(1, false, 0)]
    [InlineData(1, true, 0)]
    [InlineData(19, false, 1)]
    [InlineData(19, true, 1)]
    public void Write_ParallelLinesStayApartWhicheverWayTheyAreDrawn(double gap, bool reversed, double inset)
    {
        var ellipse = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE", [1e9, 0, 0, 1000, 0, 0, 0.5, 0, Math.Tau, 0, 0, 1]);
        var circle = Entity(2, DwgEntityKind.Circle, "CIRCLE", [1e9, 0, 0, 1]);
        var first = Entity(3, DwgEntityKind.Line, "LINE", [1, 0, 0, 1, 30, 0]);
        var second = Entity(4, DwgEntityKind.Line, "LINE",
            reversed ? [1 + gap, 30 - inset, 0, 1 + gap, inset, 0] : [1 + gap, inset, 0, 1 + gap, 30 - inset, 0]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(ellipse, circle, first, second)));
        var lines = svg.Descendants(XName("line")).ToArray();
        Assert.Equal(2, lines.Length);
        Assert.Equal(gap, (float)Parse(lines[1].Attribute("x1")!.Value) - (float)Parse(lines[0].Attribute("x1")!.Value));
        Assert.Equal(gap, (float)Parse(lines[1].Attribute("x2")!.Value) - (float)Parse(lines[0].Attribute("x2")!.Value));
    }

    [Theory]
    [InlineData(1e9, 1000)]
    [InlineData(1e18, 1e11)]
    public void Write_ClippedConstructionLinesStayApartBesideDistantEllipse(double center, double radius)
    {
        var ellipse = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE", [center, 0, 0, radius, 0, 0, 0.5, 0, Math.Tau, 0, 0, 1]);
        var circle = Entity(2, DwgEntityKind.Circle, "CIRCLE", [center, 0, 0, 1]);
        var line = Entity(3, DwgEntityKind.Line, "LINE", [0, 0, 0, 0, 30, 0]);
        var first = Entity(4, DwgEntityKind.XLine, "XLINE", [1, 0, 0, 0, 1, 0]);
        var second = Entity(5, DwgEntityKind.XLine, "XLINE", [20, 0, 0, 0, 1, 0]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(ellipse, circle, line, first, second)));
        var lines = svg.Descendants(XName("line")).Skip(1).ToArray();
        Assert.Equal(2, lines.Length);
        foreach (string attribute in new[] { "x1", "x2" })
        {
            Assert.Equal(1, Parse(lines[0].Attribute(attribute)!.Value));
            Assert.Equal(20, Parse(lines[1].Attribute(attribute)!.Value));
        }
    }

    [Fact]
    public void Write_ClippedRayKeepsItsVisibleLengthAfterRounding()
    {
        var ellipse = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE", [1000000031, 0, 0, 0.4, 0, 0, 0.5, 0, Math.Tau, 0, 1, 0]);
        var line = Entity(2, DwgEntityKind.Line, "LINE", [0, 0, 0, 66, 0, 0]);
        var ray = Entity(3, DwgEntityKind.Ray, "RAY", [1020000028.028, 0, 0, 1, 0, 0]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(ellipse, line, ray)));
        string[] view = svg.Root!.Attribute("viewBox")!.Value.Split(' ');
        double left = (float)Parse(view[0]), right = left + (float)Parse(view[2]);
        var clipped = svg.Descendants(XName("line")).Last();
        double x1 = (float)Parse(clipped.Attribute("x1")!.Value), x2 = (float)Parse(clipped.Attribute("x2")!.Value);
        Assert.Equal(4, Math.Min(x2, right) - Math.Max(x1, left));
    }

    [Fact]
    public void Write_LineStaysJoinedToTranslatedEllipseTip()
    {
        var edge = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE", [1000000031, 0, 0, 0.4, 0, 0, 0.5, 0, Math.Tau, 0, 1, 0]);
        var outer = Entity(2, DwgEntityKind.Ellipse, "ELLIPSE", [1000000031, 0, 0, 20, 0, 0, 0.5, 0, Math.Tau, 0, 0, 1]);
        var near = Entity(3, DwgEntityKind.Line, "LINE", [0, 0, 0, 66, 0, 0]);
        var joined = Entity(4, DwgEntityKind.Line, "LINE", [1000000051, 0, 0, 1000000051, 10, 0]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(edge, outer, near, joined)));
        var path = svg.Descendants(XName("path")).Last();
        double offset = path.Attribute("transform") is { } matrix ? (float)Parse(matrix.Value.Split(' ')[4]) : 0;
        double tip = offset + (float)Parse(path.Attribute("d")!.Value.Split(' ')[1]);
        Assert.Equal(tip, (float)Parse(svg.Descendants(XName("line")).Last().Attribute("x1")!.Value));
    }

    [Fact]
    public void Write_DiagonalLinesDoNotLieOnOneAnotherBesideDistantEllipse()
    {
        var ellipse = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE", [1e9, 0, 0, 1000, 0, 0, 0.5, 0, Math.Tau, 0, 0, 1]);
        var circle = Entity(2, DwgEntityKind.Circle, "CIRCLE", [1e9, 0, 0, 1]);
        var longer = Entity(3, DwgEntityKind.Line, "LINE", [1, 0, 0, 257, 256, 0]);
        var shorter = Entity(4, DwgEntityKind.Line, "LINE", [84, 64, 0, 212, 192, 0]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(ellipse, circle, longer, shorter)));
        var lines = svg.Descendants(XName("line")).ToArray();
        Assert.Equal(2, lines.Length);
        // Both run along x + y = const; the constants are 1 and 20 on the drawing.
        double Offset(System.Xml.Linq.XElement line) =>
            (float)Parse(line.Attribute("x1")!.Value) + (float)Parse(line.Attribute("y1")!.Value);
        Assert.True(Math.Abs(Offset(lines[1]) - Offset(lines[0])) >= 1);
    }

    [Fact]
    public void Write_LineKeepsItsLengthWithinTheBaselineErrorBesideDistantEllipse()
    {
        var ellipse = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE", [1e9, 0, 0, 1000, 0, 0, 0.5, 0, Math.Tau, 0, 0, 1]);
        var circle = Entity(2, DwgEntityKind.Circle, "CIRCLE", [1e9, 0, 0, 1]);
        var line = Entity(3, DwgEntityKind.Line, "LINE", [-1000000000, 0, 0, -999999934, 0, 0]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(ellipse, circle, line)));
        var written = svg.Descendants(XName("line")).Single();
        double run = (float)Parse(written.Attribute("x2")!.Value) - (float)Parse(written.Attribute("x1")!.Value);
        // The line is 66 long; one float step at this distance is 64, and two would double it.
        Assert.InRange(run, 64, 66 + 2);
    }

    [Fact]
    public void Write_LineStaysJoinedToTheEdgeOfACircleBesideDistantEllipse()
    {
        var ellipse = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE", [1000000031, 0, 0, 0.4, 0, 0, 0.5, 0, Math.Tau, 0, 1, 0]);
        var circle = Entity(2, DwgEntityKind.Circle, "CIRCLE", [1000000031, 0, 0, 84]);
        var near = Entity(3, DwgEntityKind.Line, "LINE", [0, 0, 0, 66, 0, 0]);
        var tangent = Entity(4, DwgEntityKind.Line, "LINE", [1000000115, 0, 0, 1000000115, 10, 0]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(ellipse, circle, near, tangent)));
        var disk = svg.Descendants(XName("circle")).Single();
        double edge = (float)Parse(disk.Attribute("cx")!.Value) + (float)Parse(disk.Attribute("r")!.Value);
        Assert.Equal(edge, (float)Parse(svg.Descendants(XName("line")).Last().Attribute("x1")!.Value));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Write_ManyLinesStayJoinedToTheTipOfAnEllipseWhicheverComesFirst(bool ellipseFirst)
    {
        var entities = new List<DwgEntity>
        {
            Entity(1, DwgEntityKind.Ellipse, "ELLIPSE", [1000000031, 0, 0, 0.4, 0, 0, 0.5, 0, Math.Tau, 0, 1, 0]),
            Entity(2, DwgEntityKind.Line, "LINE", [0, 0, 0, 66, 0, 0]),
        };
        var outer = Entity(3, DwgEntityKind.Ellipse, "ELLIPSE", [1000000031, 0, 0, 20, 0, 0, 0.5, 0, Math.Tau, 0, 0, 1]);
        if (ellipseFirst) entities.Insert(0, outer);
        for (int i = 1; i <= 16; i++)
            entities.Add(Entity((ulong)(10 + i), DwgEntityKind.Line, "LINE", [1000000051, 0, 0, 1000000051, 10 * i, 0]));
        if (!ellipseFirst) entities.Add(outer);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(entities.ToArray())));
        var path = svg.Descendants(XName("path")).Single(p => p.Attribute("d")!.Value.StartsWith("M 20 ", StringComparison.Ordinal));
        double offset = path.Attribute("transform") is { } matrix ? (float)Parse(matrix.Value.Split(' ')[4]) : 0;
        double tip = offset + 20;
        foreach (var line in svg.Descendants(XName("line")).Skip(1))
            Assert.Equal(tip, (float)Parse(line.Attribute("x1")!.Value));
    }

    [Fact]
    public void Write_LineStaysJoinedToAVertexInTheMiddleOfAPolylineBesideDistantEllipse()
    {
        const double x = 1000000031;
        var ellipse = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE", [x, 0, 0, 0.4, 0, 0, 0.5, 0, Math.Tau, 0, 1, 0]);
        var geometry = new List<double> { 0, 0 };
        for (int i = 0; i <= 8; i++) geometry.AddRange([x + 5 * i, i == 4 ? 0 : 5, 0]);
        var polyline = Entity(2, DwgEntityKind.Polyline, "LWPOLYLINE", geometry.ToArray());
        var near = Entity(3, DwgEntityKind.Line, "LINE", [0, 0, 0, 66, 0, 0]);
        var joined = Entity(4, DwgEntityKind.Line, "LINE", [x + 20, 0, 0, x + 20, -10, 0]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(ellipse, polyline, near, joined)));
        var path = svg.Descendants(XName("path")).Last();
        double offset = path.Attribute("transform") is { } matrix ? (float)Parse(matrix.Value.Split(' ')[4]) : 0;
        // The path reads "M x y L x y ...": the x of the fifth vertex, which sits on the line, is token 13.
        double vertex = offset + Parse(path.Attribute("d")!.Value.Split(' ')[13]);
        Assert.Equal(vertex, (float)Parse(svg.Descendants(XName("line")).Last().Attribute("x1")!.Value), 2);
    }

    [Fact]
    public void Write_ManyDisjointRunsDoNotSlowTheViewportSearch()
    {
        // Twelve distant edge-on ellipses and an ARC that one of the frames would fix, beside 19,000 short lines.
        var entities = new List<DwgEntity>();
        for (int i = 0; i < 12; i++)
            entities.Add(Entity((ulong)(i + 1), DwgEntityKind.Ellipse, "ELLIPSE", [20000000.5 + 7000 * i, 0, 0, 0.4, 0, 0, 0.5, 0, Math.Tau, 0, 1, 0]));
        entities.Add(Entity(50, DwgEntityKind.Arc, "ARC", [9585787.937626993, 0, 0, 2000000, 0.7853985169508388, 0.7853978098440577]));
        for (int i = 0; i < 19_000; i++)
            entities.Add(Entity((ulong)(1000 + i), DwgEntityKind.Line, "LINE", [1, 3 * i, 0, 1, 3 * i + 1, 0]));
        var document = CreateDocument(entities.ToArray());
        var clock = System.Diagnostics.Stopwatch.StartNew();
        string svg = WriteToString(document);
        clock.Stop();
        Assert.NotEmpty(svg);
        // Takes about a second alone; busy CI runners needed up to 13 seconds. The old search was several times slower.
        Assert.True(clock.ElapsedMilliseconds < 30_000, $"took {clock.ElapsedMilliseconds} ms");
    }

    // A drawing with a full ellipse (semiaxes 1000 and 500) and a unit circle a billion units away.
    // An ARC whose chord this frame rounds into a rotated one is what lets another frame be tried at all.
    private static DwgEntity[] FullEllipseAndDistantCircle(params double[] arc) =>
    [
        Entity(1, DwgEntityKind.Ellipse, "ELLIPSE", [0, 0, 0, 1000, 0, 0, 0.5, 0, Math.Tau, 0, 0, 1]),
        Entity(5, DwgEntityKind.Arc, "ARC", arc),
        Entity(2, DwgEntityKind.Circle, "CIRCLE", [1e9, 0, 0, 1]),
    ];

    private static (double Offset, string[] Tokens) PathOutline(System.Xml.Linq.XElement path)
    {
        double offset = path.Attribute("transform") is { } matrix ? (float)Parse(matrix.Value.Split(' ')[4]) : 0;
        return (offset, path.Attribute("d")!.Value.Split(' '));
    }

    [Fact]
    public void Write_LinesBeyondSingleRangeAreWrittenBesideEllipseAndArc()
    {
        // Rounded to single precision these ends are infinite: the drawing cannot be scored and keeps its frame.
        var entities = FullEllipseAndDistantCircle(0, 0, 0, 100, 0, 1).Concat([
            Entity(3, DwgEntityKind.Line, "LINE", [0, 0, 0, 1e39, 0, 0]),
            Entity(4, DwgEntityKind.Line, "LINE", [0, 2, 0, 1e39, 2, 0]),
        ]);
        string svg = WriteToString(CreateDocument(entities.ToArray()));
        Assert.Contains("<svg", svg);
    }

    [Fact]
    public void Write_LineStaysJoinedToTheEndOfAPolylineWhoseLocalVertexRoundsAgain()
    {
        var polyline = Entity(3, DwgEntityKind.Polyline, "LWPOLYLINE", [0, 0, 0, 50, 0, 1000000020, 30, 0]);
        var line = Entity(4, DwgEntityKind.Line, "LINE", [1000000020, 30, 0, 1000000020, 10, 0]);
        var arc = FullEllipseAndDistantCircle(-8621883.07, 0, 0, 100, 5.251336389696037, 5.237194136218525);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(arc.Concat([polyline, line]).ToArray())));
        var (offset, tokens) = PathOutline(svg.Descendants(XName("path")).Last());
        double pathEnd = offset + (float)Parse(tokens[4]);
        Assert.InRange(Math.Abs(pathEnd - (float)Parse(svg.Descendants(XName("line")).Last().Attribute("x1")!.Value)), 0, 1);
    }

    [Fact]
    public void Write_StraightPolylineRunKeepsItsDistanceFromAShorterLineBesideDistantCircle()
    {
        var polyline = Entity(3, DwgEntityKind.Polyline, "LWPOLYLINE", [0, 0, 0, 0, 0, 0, 30, 0]);
        var line = Entity(4, DwgEntityKind.Line, "LINE", [20, 1, 0, 20, 29, 0]);
        var arc = FullEllipseAndDistantCircle(-740883180.8, 0, 0, 100, 0.7924692901362047, 0.7783270366586919);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(arc.Concat([polyline, line]).ToArray())));
        var (offset, tokens) = PathOutline(svg.Descendants(XName("path")).Last());
        double pathX = offset + (float)Parse(tokens[1]);
        double lineX = (float)Parse(svg.Descendants(XName("line")).Last().Attribute("x1")!.Value);
        // They were 20 pixels apart; the shorter line may not land on the run and hide under it.
        Assert.True(Math.Abs(lineX - pathX) >= 1, $"{lineX} {pathX}");
    }

    [Fact]
    public void Write_LineStaysOnTheCircumferenceOfACircleAtAnyAngle()
    {
        const double x = 1000000031;
        var ellipse = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE", [x, 0, 0, 0.4, 0, 0, 0.5, 0, Math.Tau, 0, 1, 0]);
        var circle = Entity(2, DwgEntityKind.Circle, "CIRCLE", [x, 0, 0, 100]);
        var near = Entity(3, DwgEntityKind.Line, "LINE", [0, 0, 0, 66, 0, 0]);
        var joined = Entity(4, DwgEntityKind.Line, "LINE", [x + 80, 60, 0, x + 80, 70, 0]);
        var arc = Entity(5, DwgEntityKind.Arc, "ARC", [-14574, -2319, 0, 100, 4.743505567147426, 4.729363313669913]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(ellipse, circle, near, joined, arc)));
        var disk = Assert.Single(svg.Descendants(XName("circle")));
        var line = svg.Descendants(XName("line")).Last();
        double dx = (float)Parse(line.Attribute("x1")!.Value) - (float)Parse(disk.Attribute("cx")!.Value);
        double dy = (float)Parse(line.Attribute("y1")!.Value) - (float)Parse(disk.Attribute("cy")!.Value);
        Assert.InRange(Math.Abs(double.Hypot(dx, dy) - (float)Parse(disk.Attribute("r")!.Value)), 0, 20);
    }

    [Fact]
    public void Write_LineKeepsItsLengthBesideDistantCircleWhichever54PixelRunItIs()
    {
        var line = Entity(3, DwgEntityKind.Line, "LINE", [-999999985, 0, 0, -999999931, 0, 0]);
        var arc = FullEllipseAndDistantCircle(-720553351.4, 0, 0, 10, 3.912382201555777, 3.7708427282313495);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(arc.Concat([line]).ToArray())));
        var written = svg.Descendants(XName("line")).Last();
        double span = (float)Parse(written.Attribute("x2")!.Value) - (float)Parse(written.Attribute("x1")!.Value);
        Assert.InRange(span, 54 - 10, 54 + 10);
    }

    [Fact]
    public void Write_LineStaysOnTheMiddleOfAPolylineRun()
    {
        const double x = 1000000031;
        var ellipse = Entity(1, DwgEntityKind.Ellipse, "ELLIPSE", [x, 0, 0, 0.4, 0, 0, 0.5, 0, Math.Tau, 0, 1, 0]);
        var polyline = Entity(2, DwgEntityKind.Polyline, "LWPOLYLINE", [0, 0, x, 5, 0, x + 40, 5, 0]);
        var near = Entity(3, DwgEntityKind.Line, "LINE", [0, 0, 0, 66, 0, 0]);
        var joined = Entity(4, DwgEntityKind.Line, "LINE", [x + 20, 5, 0, x + 20, 15, 0]);
        var arc = Entity(5, DwgEntityKind.Arc, "ARC", [3781397.6, -422620, 0, 585785.7305204256, 0.7853993705056865, 0.78539695628921]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(ellipse, arc, polyline, near, joined)));
        var (offset, tokens) = PathOutline(svg.Descendants(XName("path")).Last());
        double from = offset + (float)Parse(tokens[1]), to = offset + (float)Parse(tokens[4]);
        double lineX = (float)Parse(svg.Descendants(XName("line")).Last().Attribute("x1")!.Value);
        Assert.InRange(lineX, Math.Min(from, to) - 1, Math.Max(from, to) + 1);
    }

    private static void AssertMajorArcInsideViewport(System.Xml.Linq.XDocument svg, string[] tokens, double expectedDy, double tolerance = 0)
    {
        AssertArcInsideViewport(svg, tokens);
        double dx = (float)Parse(tokens[^2]) - (float)Parse(tokens[0]);
        double dy = (float)Parse(tokens[^1]) - (float)Parse(tokens[1]);
        Assert.Equal(1, dx, tolerance);
        Assert.Equal(expectedDy, dy, tolerance);
    }

    private static void AssertArcInsideViewport(System.Xml.Linq.XDocument svg, string[] tokens)
    {
        string[] view = svg.Root!.Attribute("viewBox")!.Value.Split(' ');
        for (int i = 0; i + 9 < tokens.Length; i += 8)
        {
            var (centerX, centerY, radius) = RoundedArcCenter(tokens, i);
            double from = Math.Atan2((float)Parse(tokens[i + 1]) - centerY, (float)Parse(tokens[i]) - centerX);
            double to = Math.Atan2((float)Parse(tokens[i + 9]) - centerY, (float)Parse(tokens[i + 8]) - centerX);
            for (int k = 0; k < 4; k++)
            {
                double angle = k * Math.PI / 2;
                if (tokens.Length != 10 && Positive(from - angle) > Positive(from - to)) continue;
                Assert.InRange(centerX + radius * Math.Cos(angle), Parse(view[0]), Parse(view[0]) + Parse(view[2]));
                Assert.InRange(centerY + radius * Math.Sin(angle), Parse(view[1]), Parse(view[1]) + Parse(view[3]));
            }
        }

        static double Positive(double angle) => (angle + Math.Tau) % Math.Tau;
    }

    // Rebuild the center of a counterclockwise arc from its float-rounded chord.
    private static (double X, double Y, double Radius) RoundedArcCenter(string[] tokens, int i)
    {
        Assert.Equal("A", tokens[i + 2]);
        Assert.Equal("0", tokens[i + 7]);
        double x1 = (float)Parse(tokens[i]), x2 = (float)Parse(tokens[i + 8]);
        double y1 = (float)Parse(tokens[i + 1]), y2 = (float)Parse(tokens[i + 9]);
        double radius = (float)Parse(tokens[i + 3]);
        double dx = x2 - x1, dy = y2 - y1;
        double chord = double.Hypot(dx, dy);
        Assert.NotEqual(0, chord);
        double offset = Math.Sqrt(radius * radius - chord * chord / 4) / chord * (tokens[i + 6] == "1" ? 1 : -1);
        return ((x1 + x2) / 2 - dy * offset, (y1 + y2) / 2 + dx * offset, radius);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Write_FlatPolylineDoesNotCollapseNearbyCircleOrArc(bool isCircle)
    {
        var polyline = Entity(1, DwgEntityKind.Polyline, "LWPOLYLINE",
            [0, 0, 16_777_216, 0, 0, 16_777_248, 0, 0]);
        var other = isCircle
            ? Entity(2, DwgEntityKind.Circle, "CIRCLE", [1_000_000.25, 0, 0, 0.25])
            : Entity(2, DwgEntityKind.Arc, "ARC", [1_000_000, 0, 0, 10_000,
                Math.PI / 2 + 0.00005, Math.PI / 2 - 0.00005]);

        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(polyline, other)));
        if (isCircle)
        {
            var disk = Assert.Single(svg.Descendants(XName("circle")));
            float x = (float)disk.Attribute("cx")!, r = (float)disk.Attribute("r")!;
            Assert.Equal(0.5f, (x + r) - (x - r));
        }
        else
        {
            string[] tokens = Assert.Single(svg.Descendants(XName("path")),
                p => p.Attribute("d")!.Value.Contains(" A ", StringComparison.Ordinal))
                .Attribute("d")!.Value.Split(' ');
            Assert.Equal(1f, (float)Parse(tokens[^2]) - (float)Parse(tokens[1]));
        }

        Assert.Contains(svg.Descendants(XName("path")), p => p.Attribute("transform") is not null);
    }

    [Fact]
    public void Write_FlatPolylinePreservesArcAcrossFloatBoundaryInBothDirections()
    {
        const double x = 16_777_216;
        Assert.Equal(1f, FlatArcChordX([0, 0, x - 1, 0, 0, x, 0, 80, x + 1, 0, 0]));
        Assert.Equal(-1f, FlatArcChordX([0, 0, x + 1, 0, -80, x, 0, 0, x - 1, 0, 0]));
    }

    private static float FlatArcChordX(double[] geometry)
    {
        var polyline = Entity(1, DwgEntityKind.Polyline, "LWPOLYLINE", geometry);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(polyline)));
        var path = Assert.Single(svg.Descendants(XName("path")));
        string[] tokens = path.Attribute("d")!.Value.Split(' ');
        int arc = Array.IndexOf(tokens, "A");
        Assert.True(arc >= 3);
        return (float)Parse(tokens[arc + 6]) - (float)Parse(tokens[arc - 2]);
    }

    [Fact]
    public void Write_WideFlatPolylineKeepsSmallWorldCoordinates()
    {
        var polyline = Entity(1, DwgEntityKind.Polyline, "LWPOLYLINE",
            [0, 0, 1e8, 0, 0, 1, 2, 0, 5, 10, 0]);

        string svg = WriteToString(CreateDocument(polyline));
        Assert.Contains("L 1 -2 L 5 -10", svg, StringComparison.Ordinal);
        Assert.DoesNotContain("transform=", svg, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_ScaledDistantProjectedPolylineMeetsHatchAndLine()
    {
        string Draw(double x)
        {
            var hatch = SolidTestHatch([new(x, 0), new(x + 128, 0), new(x + 128, 128), new(x, 128)]);
            var line = Entity(2, DwgEntityKind.Line, "LINE", [x, 0, 0, x + 128, 0, 0]);
            var polyline = Entity(3, DwgEntityKind.Polyline, "LWPOLYLINE",
                [0, 0, -(x + 128), 0, 1, -(x + 256), 0, 0], normal: new(0, 0.6, 0.8));
            return WriteToString(CreateDocument(hatch, line, polyline), new DwgSvgOptions { Scale = 1.5 });
        }

        string near = Draw(0).Replace("matrix(1 0 0 1 192 -0)", "matrix(1 0 0 1 192 0)", StringComparison.Ordinal);
        string far = Draw(1e18).Replace("matrix(1 0 0 1 192 -0)", "matrix(1 0 0 1 192 0)", StringComparison.Ordinal);
        Assert.Contains("matrix(1 0 0 1 192 0)", near, StringComparison.Ordinal);
        Assert.Equal(near, far);
    }

    [Fact]
    public void Write_DistantConstructionAnchorDoesNotMoveLineAcrossHatch()
    {
        const double x = 100_000_000, y = 100_000_048;
        var hatch = SolidTestHatch([new(x, y), new(x + 16, y), new(x + 16, y + 16), new(x, y + 16)]);
        string Draw(double a) => WriteToString(CreateDocument(hatch,
            Entity(2, DwgEntityKind.XLine, "XLINE", [a, a, 0, 1, 1, 0])));
        string control = Draw(0);
        Assert.DoesNotContain("<line ", control, StringComparison.Ordinal);
        Assert.Equal(control, Draw(1e18));
    }

    [Fact]
    public void Write_ScaledDistantLineEndpointMatchesCircleAndTextAnchors()
    {
        string Draw(double x) => WriteToString(CreateDocument(
            Entity(1, DwgEntityKind.Line, "LINE", [x, 0, 0, x + 128, 0, 0]),
            Entity(2, DwgEntityKind.Circle, "CIRCLE", [x + 128, 0, 0, 8]),
            new DwgEntity { Handle = 3, TypeCode = 1, TypeName = "TEXT", Kind = DwgEntityKind.Text,
                Geometry = [x + 128, 0, 0, 2, 0], Text = "A" }), new DwgSvgOptions { Scale = 1.5 });
        Assert.Equal(Draw(0), Draw(1e18));
    }

    [Fact]
    public void Write_ScaledDistantArcKeepsItsCenterAtTheLineEndpoint()
    {
        string Draw(double x) => WriteToString(CreateDocument(
            Entity(1, DwgEntityKind.Line, "LINE", [x, 0, 0, x + 128, 0, 0]),
            Entity(2, DwgEntityKind.Arc, "ARC", [x + 128, 0, 0, 8, 0, Math.PI / 2])),
            new DwgSvgOptions { Scale = 1.5 });
        // The far arc may use a translated path, but its extents must be identical.
        var near = System.Xml.Linq.XDocument.Parse(Draw(0));
        var far = System.Xml.Linq.XDocument.Parse(Draw(1e18));
        Assert.Equal(near.Root!.Attribute("viewBox")!.Value, far.Root!.Attribute("viewBox")!.Value);
        var path = Assert.Single(far.Descendants(XName("path")));
        Assert.StartsWith("M 204 0 ", path.Attribute("d")!.Value, StringComparison.Ordinal);
    }

    private static DwgEntity SolidTestHatch(DwgPoint2D[] outer, DwgPoint2D[]? hole = null) => new()
    {
        Handle = 1, TypeCode = 0x4E, TypeName = "HATCH", Kind = DwgEntityKind.Hatch,
        Hatch = new DwgHatchData
        {
            IsSolidFill = true,
            Loops = hole is null ? [new() { Flags = 1, Points = outer }]
                : [new() { Flags = 1, Points = outer }, new() { Points = hole }],
        },
    };

    [Fact]
    public void Write_HatchCrossingFloatBoundaryKeepsTwoPixelHole()
    {
        const double x = 16_777_215;
        var hatch = new DwgEntity
        {
            Handle = 1, TypeCode = 0x4E, TypeName = "HATCH", Kind = DwgEntityKind.Hatch,
            Hatch = new DwgHatchData
            {
                IsSolidFill = true, Extrusion = new(0, 0, 1),
                Loops =
                [
                    new DwgHatchLoop { Flags = 1, Points = [new(x, 0), new(x + 10, 0), new(x + 10, 10), new(x, 10)] },
                    new DwgHatchLoop { Points = [new(x + 4, 4), new(x + 6, 4), new(x + 6, 6), new(x + 4, 6)] },
                ],
            },
        };
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(hatch)));
        var path = Assert.Single(svg.Descendants(XName("path")));
        Assert.Equal("evenodd", (string?)path.Attribute("fill-rule"));
        string[] hole = ((string)path.Attribute("d")!).Split('M')[2].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2f, (float)Parse(hole[3]) - (float)Parse(hole[0]));
    }

    [Fact]
    public void Write_LinearHatchGradientUsesOcsAngleAndKeepsTheIslandOpen()
    {
        var hatch = GradientHatch("LINEAR", 0);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(hatch)));
        var gradient = Assert.Single(svg.Descendants(XName("linearGradient")));
        Assert.Equal("userSpaceOnUse", (string?)gradient.Attribute("gradientUnits"));
        Assert.Equal(2, Parse((string)gradient.Attribute("x1")!), 8);
        Assert.Equal(6, Parse((string)gradient.Attribute("x2")!), 8);
        Assert.Equal(0, Parse((string)gradient.Attribute("y1")!), 8);
        Assert.Equal(0, Parse((string)gradient.Attribute("y2")!), 8);
        string matrix = (string)gradient.Attribute("gradientTransform")!;
        Assert.StartsWith("matrix(", matrix, StringComparison.Ordinal);
        double[] expected = [0, 0.8, 1, 0, 0, -3];
        double[] actual = matrix[7..^1].Split(' ').Select(Parse).ToArray();
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
            Assert.Equal(expected[i], actual[i], 8);

        Assert.Collection(gradient.Elements(XName("stop")),
            stop =>
            {
                Assert.Equal("#FF0000", (string?)stop.Attribute("stop-color"));
                Assert.Equal("0", (string?)stop.Attribute("offset"));
            },
            stop =>
            {
                Assert.Equal("#0000FF", (string?)stop.Attribute("stop-color"));
                Assert.Equal("1", (string?)stop.Attribute("offset"));
            });
        var path = Assert.Single(svg.Descendants(XName("path")));
        Assert.Equal($"url(#{(string?)gradient.Attribute("id")})", (string?)path.Attribute("fill"));
        Assert.Equal("evenodd", (string?)path.Attribute("fill-rule"));
        Assert.Equal(2, ((string)path.Attribute("d")!).Count(c => c == 'Z'));
    }

    [Theory]
    [InlineData("CYLINDER", 0)]
    [InlineData("LINEAR", 1)]
    public void Write_UnsupportedHatchGradientsRemainOutlines(string name, double shift)
    {
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(GradientHatch(name, shift))));
        Assert.Empty(svg.Descendants(XName("linearGradient")));
        Assert.Null(Assert.Single(svg.Descendants(XName("path"))).Attribute("fill"));
    }

    private static DwgEntity GradientHatch(string name, double shift) => new()
    {
        Handle = 1, TypeCode = 0x4E, TypeName = "HATCH", Kind = DwgEntityKind.Hatch,
        ColorIndex = 7,
        Hatch = new DwgHatchData
        {
            PatternName = "SOLID", IsSolidFill = true, IsGradient = true,
            Elevation = 5, Extrusion = new(0, 0.6, 0.8),
            Gradient = new DwgHatchGradient
            {
                Name = name, Shift = shift, AngleRadians = Math.PI / 2,
                Stops = [new(0, 1, 0xC2FF0000, 0), new(1, 5, 0xC20000FF, 0)],
            },
            Loops =
            [
                new DwgHatchLoop { Flags = 1, Points = [new(1, 2), new(9, 2), new(9, 6), new(1, 6)] },
                new DwgHatchLoop { Points = [new(3, 3), new(7, 3), new(7, 5), new(3, 5)] },
            ],
        },
    };

    [Theory]
    [InlineData(1, @"AAA\P\PAAA", -20, 30)]
    [InlineData(4, @"AAA\P \PAAA", -45, 5)]
    [InlineData(7, @"\PAAA\P\PAAA\P", -95, -45)]
    public void Write_KeepsBlankMTextRows(int attachment, string value, double firstY, double lastY)
    {
        var text = new DwgEntity
        {
            Handle = 1,
            Kind = DwgEntityKind.MText,
            TypeCode = 0x2C,
            TypeName = "MTEXT",
            Text = value,
            Geometry = [10, 20, 0, 20, 0, 100, attachment],
        };
        var root = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(text))).Root!;
        var spans = root.Descendants(root.Name.Namespace + "tspan").Where(s => s.Value == "AAA").ToArray();
        Assert.Equal(2, spans.Length);
        Assert.Equal(firstY, (double?)spans[0].Attribute("y"));
        Assert.Equal(lastY, (double?)spans[1].Attribute("y"));
    }

    [Fact]
    public void Write_PublicMTextExactSpacingUsesStoredFactors()
    {
        var drawing = DwgDocument.Open(TestFiles.PublicDrawing("mtext-exact-spacing-ac1032.dwg"));
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(drawing));
        var labels = svg.Descendants(XName("text")).ToArray();
        Assert.Equal(3, labels.Length);
        Assert.Equal(10, (double?)labels[0].Elements(XName("tspan")).Last().Attribute("dy"));
        Assert.Equal(20, (double?)labels[1].Elements(XName("tspan")).Last().Attribute("dy"));
        var spans = labels[2].Elements(XName("tspan")).ToArray();
        Assert.Equal(2, spans.Length);
        Assert.Equal(60, (double)spans[1].Attribute("y")! - (double)spans[0].Attribute("y")!);
    }

    [Theory]
    [InlineData(1, 2, 1, 10)]
    [InlineData(1, 2, 2, 20)]
    [InlineData(1, 2, 4, 40)]
    [InlineData(1, 1, 2, 7.5)]
    [InlineData(3, 2, 2, 7.5)]
    [InlineData(1, 2, 0, 7.5)]
    [InlineData(1, 2, 5, 7.5)]
    [InlineData(1, 2, double.NaN, 7.5)]
    public void Write_UsesExactHorizontalMTextLineSpacing(uint direction, uint style, double factor, double expected)
    {
        var label = new DwgEntity
        {
            Handle = 1,
            TypeCode = 0x2C,
            TypeName = "MTEXT",
            Kind = DwgEntityKind.MText,
            Text = @"AAA\PAAA",
            Geometry = [0, 0, 0, 6, 0, 100, 1],
            MTextLayout = new(direction, style, factor),
        };
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(label)));
        var spans = svg.Descendants(XName("tspan")).ToArray();
        Assert.Equal(2, spans.Length);
        Assert.Equal(expected, (double?)spans[1].Attribute("dy"));
        var view = svg.Root!.Attribute("viewBox")!.Value.Split(' ').Select(Parse).ToArray();
        Assert.True(view[1] + view[3] >= expected + 6);
    }

    [Theory]
    [InlineData(1, 0, 40)]
    [InlineData(4, -20, 20)]
    [InlineData(7, -40, 0)]
    public void Write_ExactSpacingKeepsBlankRowsAndAttachment(int attachment, double first, double last)
    {
        var label = new DwgEntity
        {
            Handle = 1,
            TypeCode = 0x2C,
            TypeName = "MTEXT",
            Kind = DwgEntityKind.MText,
            Text = @"AAA\P\PAAA",
            Geometry = [0, 0, 0, 6, 0, 100, attachment],
            MTextLayout = new(1, 2, 2),
        };
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(label)));
        var spans = svg.Descendants(XName("tspan")).ToArray();
        Assert.Equal(2, spans.Length);
        Assert.Equal(first, (double?)spans[0].Attribute("y"));
        Assert.Equal(last, (double?)spans[1].Attribute("y"));
        var view = svg.Root!.Attribute("viewBox")!.Value.Split(' ').Select(Parse).ToArray();
        int row = (attachment - 1) / 3;
        Assert.True(view[1] <= first - 3 * row);
        Assert.True(view[1] + view[3] >= last + 6 - 3 * row);
    }

    [Fact]
    public void Write_IgnoresGeometryOutsideModelSpace()
    {
        var paperLine = new DwgEntity
        {
            Handle = 1, TypeCode = 0x13, TypeName = "LINE", Kind = DwgEntityKind.Line,
            Geometry = [0, 0, 0, 5, 0, 0], IsModelSpace = false,
        };

        Assert.DoesNotContain("<line", WriteToString(CreateDocument(paperLine)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(double.NaN, 0, 1)]
    [InlineData(5, double.NaN, 1)]
    [InlineData(5, double.PositiveInfinity, 1)]
    [InlineData(5, 0, 0)]
    public void Write_ReportsSkippedHatchWithInvalidPlane(double elevation, double normalY, double normalZ)
    {
        var hatch = new DwgEntity
        {
            Handle = 0x2A,
            TypeCode = 0x4E,
            TypeName = "HATCH",
            Kind = DwgEntityKind.Hatch,
            Hatch = new DwgHatchData
            {
                IsSolidFill = true,
                Elevation = elevation,
                Extrusion = new(0, normalY, normalZ),
                Loops = [new DwgHatchLoop { Flags = 2, Points = [new(1, 2), new(4, 2), new(4, 3)] }],
            },
        };
        var diagnostics = new List<string>();
        var line = Entity(2, DwgEntityKind.Line, "LINE", [0, 0, 0, 1, 1, 0]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(
            CreateDocument(hatch, line), new DwgSvgOptions { ReportDiagnostic = diagnostics.Add }));

        Assert.Empty(svg.Descendants(XName("path")));
        Assert.Single(svg.Descendants(XName("line")));
        Assert.Equal("svg: entity 2A (HATCH) skipped: invalid plane", Assert.Single(diagnostics));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Write_RejectsNonFiniteScale(double scale)
    {
        Assert.Throws<ArgumentException>(() => WriteToString(CreateDocument(), new DwgSvgOptions { Scale = scale }));
    }

    [Fact]
    public void Write_EmptyDrawing_ProducesValidSvg()
    {
        string svg = WriteToString(CreateDocument());

        Assert.Contains("<svg", svg, StringComparison.Ordinal);
        Assert.DoesNotContain("<line", svg, StringComparison.Ordinal);
        var document = new XmlDocument();
        document.LoadXml(svg);
    }

    [Fact]
    public void Write_NonFiniteGeometry_SkipsAndReports()
    {
        var document = CreateDocument(
            Entity(0x2A, DwgEntityKind.Line, "LINE", [0.0, 0.0, 0.0, double.NaN, 0.0, 0.0]),
            Entity(0x2B, DwgEntityKind.Line, "LINE", [0.0, 0.0, 0.0, 5.0, 0.0, 0.0]));

        var diagnostics = new List<string>();
        string svg = WriteToString(document, new DwgSvgOptions { ReportDiagnostic = diagnostics.Add });

        Assert.Single(System.Xml.Linq.XDocument.Parse(svg).Descendants(XName("line")));
        Assert.Empty(document.Diagnostics);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Contains("entity 2A", diagnostic, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(DwgEntityKind.Polyline3d, "POLYLINE_3D")]
    [InlineData(DwgEntityKind.Spline, "SPLINE")]
    [InlineData(DwgEntityKind.Leader, "LEADER")]
    [InlineData(DwgEntityKind.Solid, "SOLID")]
    [InlineData(DwgEntityKind.Face3d, "3DFACE")]
    public void Write_SkipsScaledPathOverflowWithoutLosingFiniteLine(DwgEntityKind kind, string typeName)
    {
        double[] geometry = kind is DwgEntityKind.Solid or DwgEntityKind.Face3d
            ? [1e307, 0, 0, 1e307, 1, 0, 1e307, 1, 1, 1e307, 0, 1]
            : [0, 2, 3, 0, 1e307, 0, 0];
        var warnings = new List<string>();
        var document = CreateDocument(
            Entity(0x2A, kind, typeName, geometry),
            Entity(0x2B, DwgEntityKind.Line, "LINE", [0, 0, 0, 2, 1, 0]));

        string svg = WriteToString(document, new DwgSvgOptions { Scale = 20, ReportDiagnostic = warnings.Add });
        var root = System.Xml.Linq.XDocument.Parse(svg);
        Assert.Single(root.Descendants(XName("line")));
        Assert.Empty(root.Descendants(XName("path")));
        Assert.Contains($"entity 2A ({typeName}) skipped", Assert.Single(warnings), StringComparison.Ordinal);
    }

    [Fact]
    public void Write_Color7AndByLayerRenderBlackOnLightBackground()
    {
        var document = CreateDocument(
            Entity(0x2A, DwgEntityKind.Line, "LINE", [0, 0, 0, 1, 0, 0], colorIndex: 7),
            Entity(0x2B, DwgEntityKind.Line, "LINE", [0, 0, 0, 2, 0, 0], colorIndex: 256),
            Entity(0x2C, DwgEntityKind.Line, "LINE", [0, 0, 0, 3, 0, 0], colorIndex: 0),
            Entity(0x2D, DwgEntityKind.Line, "LINE", [0, 0, 0, 4, 0, 0], colorIndex: 250));

        string svg = WriteToString(document);

        Assert.Contains("stroke=\"#000000\" />", svg, StringComparison.Ordinal);
        Assert.Contains("stroke=\"#545454\" />", svg, StringComparison.Ordinal);
        Assert.Equal(3, svg.Split("stroke=\"#000000\" />").Length - 1);
    }

    [Fact]
    public void Write_FaceBoundsOnlyIncludeVisibleEdges()
    {
        var face = new DwgEntity
        {
            Handle = 0x2A,
            TypeCode = 0x1C,
            TypeName = "3DFACE",
            Kind = DwgEntityKind.Face3d,
            Geometry = [0, 0, 0, 10, 0, 0, 10, 1000, 0, 0, 1000, 0],
            FaceInvisibleEdges = 14,
        };
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(face)));
        var path = Assert.Single(svg.Descendants(XName("path")));

        Assert.Equal("M 0 0 L 10 0", (string?)path.Attribute("d"));
        Assert.Equal("-8 -8 26 16", (string?)svg.Root!.Attribute("viewBox"));
    }

    [Fact]
    public void Write_ScaleMultipliesWidthAndHeight()
    {
        string svg = WriteToString(CreateDocument(Entity(0x2A, DwgEntityKind.Line, "LINE", [0.0, 0.0, 0.0, 10.0, 0.0, 0.0])), new DwgSvgOptions { Scale = 2.5 });

        // 10 units × 2.5 px/unit = 25 px, plus the 8 px margin on every side.
        Assert.Equal("41", Between(svg, "width=\"", "\""));
    }

    [Fact]
    public void WriteFile_IsAtomicAndLeavesNoTemporaryFile()
    {
        string directory = Path.Combine(Path.GetTempPath(), "dwgio-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string path = Path.Combine(directory, "drawing.svg");
            DwgSvgExporter.WriteFile(SingleLineSvgDocument(), path, null);

            Assert.Contains("<svg", File.ReadAllText(path), StringComparison.Ordinal);
            Assert.Empty(Directory.EnumerateFiles(directory, ".dwgio-*"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(0, 2, 1)]
    [InlineData(1e8, 2, 1)]
    [InlineData(1e18, 512, 256)]
    [InlineData(-1e18, 512, 256)]
    public void Write_PreservesShortLineSlopeAtDistantCoordinates(double offset, double dx, double dy)
    {
        var line = Entity(1, DwgEntityKind.Line, "LINE", [offset, offset, 0, offset + dx, offset + dy, 0]);
        var root = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(line))).Root!;
        var segment = Assert.Single(root.Descendants(root.Name.Namespace + "line"));
        Assert.Equal(dx, (double)ScreenCoordinate("x2") - ScreenCoordinate("x1"));
        Assert.Equal(-dy, (double)ScreenCoordinate("y2") - ScreenCoordinate("y1"));

        float ScreenCoordinate(string name) => (float)(double)segment.Attribute(name)!;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public void Write_PreservesArcBesideDistantText(double slantDegrees)
    {
        const double start = 33554432, far = 49686434.5;
        var label = new DwgEntity
        {
            Handle = 3, TypeCode = 1, TypeName = "TEXT", Kind = DwgEntityKind.Text,
            Geometry = [far, 30, 0, 100, 0, 1, slantDegrees * Math.PI / 180, 0, 0], Text = "DOOR",
        };
        var arc = Entity(4, DwgEntityKind.Arc, "ARC",
            [49686374, 70, 0, 40, Math.PI / 2 + 0.006, Math.PI / 2 - 0.006]);
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(
            Entity(1, DwgEntityKind.Line, "LINE", [start + 0.5, 0, 0, far, 0, 0]),
            Entity(2, DwgEntityKind.Line, "LINE", [start, 10, 0, start + 1, 10, 0]), label, arc)));
        var coordinates = Assert.Single(svg.Descendants(XName("path"))).Attribute("d")!.Value.Split(' ');

        Assert.NotEqual(((float)Parse(coordinates[1]), (float)Parse(coordinates[2])),
            ((float)Parse(coordinates[^2]), (float)Parse(coordinates[^1])));
    }

    [Fact]
    public void Write_PreservesLineAcrossTheRendererRoundingBoundary()
    {
        string WriteLine(double x) => WriteToString(CreateDocument(
            Entity(1, DwgEntityKind.Line, "LINE", [x, 0, 0, x + 2, 2, 0])));

        Assert.Equal(WriteLine(0), WriteLine(100_000_004));
    }

    [Fact]
    public void Write_SlantedUnitWidthMultiEmDashFitsViewport()
    {
        var label = new DwgEntity
        {
            Handle = 1, TypeCode = 1, TypeName = "TEXT", Kind = DwgEntityKind.Text,
            Geometry = [0, 0, 0, 101, 0, 1, 15 * Math.PI / 180, 0, 0], Text = "\u2E3B",
        };
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(label)));
        var box = svg.Root!.Attribute("viewBox")!.Value.Split(' ').Select(Parse).ToArray();
        var text = Assert.Single(svg.Descendants(XName("text")));
        Assert.StartsWith("matrix(1 0 -0.267949 1 0 0)", (string?)text.Attribute("transform"));
        // The viewport includes the multi-em dash advance, not just one em.
        Assert.True(box[0] + box[2] >= 3 * 101);
    }

    [Fact]
    public void Write_SlantedUnitWidthDashKeepsShortLinesOnBothAxes()
    {
        var label = new DwgEntity
        {
            Handle = 4, TypeCode = 1, TypeName = "TEXT", Kind = DwgEntityKind.Text,
            Geometry = [50330880.625, 0, 0, 100.5, 0, 1, 15 * Math.PI / 180, 0, 0], Text = "\u2E3B",
        };
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(
            Entity(1, DwgEntityKind.Line, "LINE", [33554432, 33554432, 0, 33554433, 33554432, 0]),
            Entity(2, DwgEntityKind.Line, "LINE", [33554432, 33554432, 0, 50330880.625, 33554432, 0]),
            Entity(3, DwgEntityKind.Line, "LINE", [33554432, 0, 0, 33554432, 1, 0]),
            label)));
        var lines = svg.Descendants(XName("line")).ToArray();
        Assert.Equal(3, lines.Length);
        Assert.Equal(1, (double)(float)Parse(lines[0].Attribute("x2")!.Value) - (float)Parse(lines[0].Attribute("x1")!.Value));
        Assert.Equal(1, Math.Abs((double)(float)Parse(lines[2].Attribute("y2")!.Value) - (float)Parse(lines[2].Attribute("y1")!.Value)));
    }

    [Fact]
    public void Write_DistantShortLinesKeepBothAxesInTheFrame()
    {
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(
            Entity(1, DwgEntityKind.Line, "LINE", [33554432, 8388608.5, 0, 33554433, 8388608.5, 0]),
            Entity(2, DwgEntityKind.Line, "LINE", [33554432, 8388608.75, 0, 33554432, 8388609.25, 0]))));
        var lines = svg.Descendants(XName("line")).ToArray();
        Assert.Equal(2, lines.Length);
        Assert.Equal(1, (double)(float)Parse(lines[0].Attribute("x2")!.Value) - (float)Parse(lines[0].Attribute("x1")!.Value));
        Assert.Equal(0.5, Math.Abs((double)(float)Parse(lines[1].Attribute("y2")!.Value) - (float)Parse(lines[1].Attribute("y1")!.Value)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Write_ShortLineSurvivesWithoutStretchingLongerRuns(bool vertical)
    {
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(
            AxisLine(1, vertical, 16777216, 16777217, 0),
            AxisLine(2, vertical, 1048576.5, 1048677.5, 2),
            AxisLine(3, vertical, 1048576.5, 1048677.5, 4))));

        Assert.Equal([1, 101, 101], svg.Descendants(XName("line")).Select(line => RenderedLength(line, vertical ? "y" : "x")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Write_RebasedFrameKeepsTheGapBetweenShortLines(bool vertical)
    {
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(
            AxisLine(1, vertical, 33554432, 33554433, 16777219),
            AxisLine(2, vertical, 33554432, 33554433, 16777221),
            AxisLine(3, !vertical, 0, 1, 33554432))));
        var lines = svg.Descendants(XName("line")).ToArray();
        string along = vertical ? "y" : "x", across = vertical ? "x" : "y";

        Assert.Equal([1, 1], lines.Take(2).Select(line => RenderedLength(line, along)));
        Assert.Equal(2, Math.Abs((double)(float)Parse(lines[1].Attribute(across + "1")!.Value)
            - (float)Parse(lines[0].Attribute(across + "1")!.Value)));
        Assert.Equal(1, RenderedLength(lines[2], across));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-8912898, 1)]
    [InlineData(0, .5)]
    [InlineData(-8912898, .5)]
    [InlineData(0, .25)]
    [InlineData(-8912898, .25)]
    public void Write_RebasedFrameKeepsTheGapBetweenClippedConstructionLines(double dy, double gap)
    {
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(
            AxisLine(1, false, 33554432, 33554433, 16777220 + dy),
            AxisLine(2, true, 1048576.5 + dy, 1048677.5 + dy, 33554432),
            Entity(3, DwgEntityKind.XLine, "XLINE", [33554432, 16777220 + dy, 0, 1, 0, 0]),
            Entity(4, DwgEntityKind.XLine, "XLINE", [33554432, 16777220 + gap + dy, 0, 1, 0, 0]))));
        var lines = svg.Descendants(XName("line")).ToArray();
        Assert.Equal(4, lines.Length);
        Assert.Equal(1, RenderedLength(lines[0], "x"));
        Assert.Equal(101, RenderedLength(lines[1], "y"));
        double actual = Math.Abs((double)(float)Parse(lines[3].Attribute("y1")!.Value)
            - (float)Parse(lines[2].Attribute("y1")!.Value));
        if (dy == 0 || gap >= .5)
            Assert.Equal(gap, actual);
        else
            Assert.InRange(actual, .25, .5); // At the shifted origin the gap is already visible, but rounds to half pixels.
    }

    [Fact]
    public void Write_RebasedArcSurvivesSeparateIntegerAndFractionRounding()
    {
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(
            AxisLine(1, false, 33554432, 33554433, 16777220),
            AxisLine(2, true, 1048576.5, 1048677.5, 33554432),
            Entity(3, DwgEntityKind.Arc, "ARC", [33554435, 16777221, 0, 1, -Math.PI / 6, Math.PI / 6]))));
        var lines = svg.Descendants(XName("line")).ToArray();
        Assert.Equal(1, RenderedLength(lines[0], "x"));
        Assert.Equal(101, RenderedLength(lines[1], "y"));
        var arc = Assert.Single(svg.Descendants(XName("path"))).Attribute("d")!.Value.Split(' ');
        AssertUnitArcChord(svg);
        double dx = (double)ReadPathNumber(arc[^2]) - ReadPathNumber(arc[1]);
        double dy = (double)ReadPathNumber(arc[^1]) - ReadPathNumber(arc[2]);
        Assert.Equal(1, double.Hypot(dx, dy), 5);

        static float ReadPathNumber(string token)
        {
            double value = Parse(token);
            double integer = Math.Truncate(value);
            return (float)integer + (float)(value - integer);
        }
    }

    [Fact]
    public void Write_ArcFallbackKeepsOtherVisibleArc()
    {
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(
            AxisLine(1, false, 33554442, 33554442.25, 16777220.375),
            AxisLine(2, true, 1048583.375, 1048685.125, 33554442.625),
            Entity(3, DwgEntityKind.Arc, "ARC", [33554444.375, 16777217.25, 0, .5, Math.PI / 2, 3 * Math.PI / 2]),
            Entity(4, DwgEntityKind.Arc, "ARC", [33554443, 1048586.375, 0, .5, Math.PI / 2, 3 * Math.PI / 2]))));
        var arcs = svg.Descendants(XName("path")).Select(p => p.Attribute("d")!.Value.Split(' ')).ToArray();
        Assert.Equal(2, arcs.Length);
        Assert.True(PathChordVisible(arcs[1]));
    }

    [Fact]
    public void Write_ArcFallbackKeepsOtherVisibleLine()
    {
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(
            AxisLine(1, false, 33554421, 33554422, 16777219.625),
            AxisLine(2, true, 1048572.25, 1048674, 33554421.5),
            AxisLine(3, false, 1048572.875, 1048573.875, 1048572),
            Entity(4, DwgEntityKind.Arc, "ARC", [33554423.125, 16777223.25, 0, .75, -3.485204350076177, 1.129009859883832]),
            Entity(5, DwgEntityKind.Arc, "ARC", [33554421.375, 1048571.25, 0, .75, -3.485204350076177, 1.129009859883832]))));
        var lines = svg.Descendants(XName("line")).ToArray();
        Assert.Equal(1, RenderedLength(lines[2], "x"));
    }

    [Fact]
    public void Write_RebasedFrameKeepsExistingConstructionGapWithUnrelatedEndpoints()
    {
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(
            AxisLine(1, false, 33554438.5, 33554438.75, 16777225),
            AxisLine(2, true, 1048571, 1048671.25, 33554434.875),
            AxisLine(3, false, 1048571.5, 1048571.75, 1048571.5),
            Entity(4, DwgEntityKind.XLine, "XLINE", [33554438.5, 16777229.25, 0, 1, 0, 0]),
            Entity(5, DwgEntityKind.XLine, "XLINE", [33554438.5, 16777230.0625, 0, 1, 0, 0]),
            Entity(6, DwgEntityKind.XLine, "XLINE", [33554438.5, 1048571.0625, 0, 1, 0, 0]))));
        var lines = svg.Descendants(XName("line")).ToArray();
        Assert.Equal(.8125, Math.Abs((double)(float)Parse(lines[3].Attribute("y1")!.Value)
            - (float)Parse(lines[4].Attribute("y1")!.Value)));
    }

    [Fact]
    public void Write_OneArcDoesNotAllocateAnotherSetOfLineCoordinates()
    {
        const int count = 50_000;
        var lines = Enumerable.Range(0, count).Select(i => Entity((ulong)i + 100,
            DwgEntityKind.Line, "LINE", [i * .125 + .12345678, i * .03125 + .23456789, 0,
                i * .125 + 4.23456789, i * .03125 + 1.34567891, 0])).ToArray();
        var drawing = CreateDocument(lines);
        var mixed = CreateDocument([.. lines,
            Entity(1, DwgEntityKind.Arc, "ARC", [100, 100, 0, 1, 0, Math.PI / 2])]);
        DwgSvgExporter.Write(drawing, Stream.Null);
        DwgSvgExporter.Write(mixed, Stream.Null);
        long plainBytes = Allocated(drawing), mixedBytes = Allocated(mixed);
        // Permit the ARC and differences in viewport bookkeeping, but not a
        // second string allocation for each ordinary line coordinate.
        Assert.True(mixedBytes < plainBytes + 1024 * 1024,
            $"Plain SVG allocated {plainBytes}; with one arc it allocated {mixedBytes}.");

        static long Allocated(DwgDocument document)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            DwgSvgExporter.Write(document, Stream.Null);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    [Fact]
    public void Write_LocalFrameKeepsBothShortLinesAndArcs()
    {
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(
            AxisLine(1, false, 33554437.25, 33554439.125, 16777218.625),
            AxisLine(2, false, 1048567.5, 1048568, 1048564.375),
            Entity(3, DwgEntityKind.Arc, "ARC", [33554428.25, 16777216.75, 0, .5, Math.PI / 2, 3 * Math.PI / 2]),
            Entity(4, DwgEntityKind.Arc, "ARC", [33554445.75, 1048578.75, 0, .125, -3.485204350076177, 1.129009859883832]))));
        var lines = svg.Descendants(XName("line")).ToArray();
        Assert.Equal(1.875, RenderedLength(lines[0], "x"));
        Assert.Equal(.5, RenderedLength(lines[1], "x"));
        var arcs = svg.Descendants(XName("path")).Select(p => p.Attribute("d")!.Value.Split(' ')).ToArray();
        Assert.Equal(2, arcs.Length);
        Assert.InRange(RenderedArcLength(arcs[0]), 1.56, 1.58);
        Assert.InRange(RenderedArcLength(arcs[1]), .20, .79);
    }

    [Fact]
    public void Write_LocalArcDoesNotDoubleAnotherLine()
    {
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(
            AxisLine(1, false, 33554434.125, 33554434.875, 16777221.25),
            AxisLine(2, false, 1048583.125, 1048584.125, 1048571.125),
            Entity(3, DwgEntityKind.Arc, "ARC", [33554431.375, 16777220.875, 0, .75, Math.PI / 2, 3 * Math.PI / 2]),
            Entity(4, DwgEntityKind.Arc, "ARC", [33554439.875, 1048576.75, 0, .375, -3.485204350076177, 1.129009859883832]))));
        var lines = svg.Descendants(XName("line")).ToArray();
        Assert.Equal(1, RenderedLength(lines[1], "x"));
        var paths = svg.Descendants(XName("path")).ToArray();
        Assert.InRange(RenderedArcLength(paths[0].Attribute("d")!.Value.Split(' ')), 2.35, 2.37);
        Assert.NotNull(paths[0].Attribute("transform"));
        Assert.True(PathChordVisible(paths[1].Attribute("d")!.Value.Split(' ')));
    }

    [Fact]
    public void Write_ConstructionGapRescueDoesNotEraseAnotherArc()
    {
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(
            AxisLine(1, false, 33554426.125, 33554426.5, 16777219.5),
            AxisLine(2, false, 1048583.625, 1048585.125, 1048573),
            AxisLine(3, true, 1048580, 1048687.625, 33554432.625),
            Entity(4, DwgEntityKind.XLine, "XLINE", [33554426.125, 16777219.5, 0, 1, 0, 0]),
            Entity(5, DwgEntityKind.XLine, "XLINE", [33554426.125, 16777220.25, 0, 1, 0, 0]),
            Entity(6, DwgEntityKind.Arc, "ARC", [33554418.625, 16777220.75, 0, .375, Math.PI / 2, 3 * Math.PI / 2]),
            Entity(7, DwgEntityKind.Arc, "ARC", [33554434.125, 1048576.625, 0, .125, -Math.PI / 6, Math.PI / 6]))));
        var arcs = svg.Descendants(XName("path")).Select(p => p.Attribute("d")!.Value.Split(' ')).ToArray();
        Assert.All(arcs, a => Assert.True(PathChordVisible(a)));
        Assert.InRange(RenderedArcLength(arcs[1]), .12, .8);
    }

    [Fact]
    public void Write_ConstructionGapRescueKeepsFinitePairAndRunLength()
    {
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(
            AxisLine(1, false, 33554435.375, 33554436, 16777228.75),
            AxisLine(2, false, 1048572.375, 1048573.375, 1048574.875),
            AxisLine(3, false, 1048572.375, 1048573.375, 1048575.625),
            AxisLine(4, true, 1048571.5, 1048572.125, 33554439),
            Entity(5, DwgEntityKind.XLine, "XLINE", [33554435.375, 16777221.5, 0, 1, 0, 0]),
            Entity(6, DwgEntityKind.XLine, "XLINE", [33554435.375, 16777221.6875, 0, 1, 0, 0]))));
        var lines = svg.Descendants(XName("line")).ToArray();
        double Gap(int a, int b) => Math.Abs((double)(float)Parse(lines[a].Attribute("y1")!.Value)
            - (float)Parse(lines[b].Attribute("y1")!.Value));
        Assert.Equal(.5, Gap(1, 2));
        Assert.Equal(.5, RenderedLength(lines[3], "y"));
        // Do not sacrifice the finite pair to recover the construction-only gap.
        Assert.Equal(0, Gap(4, 5));
    }

    [Theory]
    // The shared frame that opens the XLINE gap would round the far ARC's chord to a whole pixel.
    [InlineData(1048574.875, .875, 2 * Math.PI / 3, 19 * Math.PI / 24, .2, .4, 0)]
    // Here it would round a semicircle's chord short of the diameter and move its center away.
    [InlineData(1048574.75, .625, Math.PI / 2, 3 * Math.PI / 2, 1.9, 2.4, 0)]
    // An ARC it draws exactly leaves the gap open.
    [InlineData(1048575, 2, Math.PI / 2, 3 * Math.PI / 2, 6.2, 6.3, .4375)]
    public void Write_ConstructionGapRescueDoesNotDistortAnArc(
        double arcY, double radius, double start, double end, double shortest, double longest, double gap)
    {
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(
            AxisLine(1, false, 33554429, 33554429.25, 16777218.5),
            AxisLine(2, true, 1048572, 1048667, 33554431),
            Entity(3, DwgEntityKind.Arc, "ARC", [33554427.375, arcY, 0, radius, start, end]),
            Entity(4, DwgEntityKind.XLine, "XLINE", [33554429, 16777218.75, 0, 1, 0, 0]),
            Entity(5, DwgEntityKind.XLine, "XLINE", [33554429, 16777219.1875, 0, 1, 0, 0]))));
        var arc = Assert.Single(svg.Descendants(XName("path"))).Attribute("d")!.Value.Split(' ');
        var lines = svg.Descendants(XName("line")).ToArray();
        Assert.InRange(RenderedArcLength(arc), shortest, longest);
        Assert.Equal(gap, Math.Abs((double)(float)Parse(lines[3].Attribute("y1")!.Value)
            - (float)Parse(lines[2].Attribute("y1")!.Value)));
    }

    [Fact]
    public void Write_ConstructionGapRescueKeepsArcReadbackWhenRadiusRebuildLosesPrecision()
    {
        DwgEntity[] fixedShapes =
        [
            AxisLine(1, false, 33554434.625, 33554435.5, 16777219),
            AxisLine(2, true, 1048569.5, 1048676.5, 33554429.875),
            Entity(3, DwgEntityKind.Arc, "ARC", [33554432.75, 1048574.75, 0, 0.4375, 7 * Math.PI / 6, 3 * Math.PI / 2]),
            Entity(4, DwgEntityKind.XLine, "XLINE", [33554432, 16777214, 0, 1, 0, 0]),
        ];
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(
            [.. fixedShapes, Entity(5, DwgEntityKind.XLine, "XLINE", [33554432, 16777214.0625, 0, 1, 0, 0])])));
        var baseline = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument(fixedShapes)));
        var lines = svg.Descendants(XName("line")).ToArray();
        Assert.Equal(0, Math.Abs((double)(float)Parse(lines[3].Attribute("y1")!.Value)
            - (float)Parse(lines[2].Attribute("y1")!.Value)));
        // A renderer rebuilding the center in single precision would distort this arc.
        // Keep the curve exactly as the frame without the constructed gap renders it.
        Assert.Equal(
            Assert.Single(baseline.Descendants(XName("path"))).Attribute("d")!.Value,
            Assert.Single(svg.Descendants(XName("path"))).Attribute("d")!.Value);
    }

    private static double RenderedArcLength(string[] arc)
    {
        if (!PathChordVisible(arc)) return 0;
        double chord = double.Hypot((double)ReadPathCoordinate(arc[^2]) - ReadPathCoordinate(arc[1]),
            (double)ReadPathCoordinate(arc[^1]) - ReadPathCoordinate(arc[2]));
        double r = Math.Max((float)Parse(arc[4]), chord / 2);
        double span = 2 * Math.Asin(Math.Min(1, chord / (2 * r)));
        return r * (arc[7] == "1" ? Math.Tau - span : span);
    }

    private static bool PathChordVisible(string[] arc) =>
        ReadPathCoordinate(arc[^2]) != ReadPathCoordinate(arc[1]) || ReadPathCoordinate(arc[^1]) != ReadPathCoordinate(arc[2]);

    private static float ReadPathCoordinate(string token)
    {
        double value = Parse(token);
        double integer = Math.Truncate(value);
        return (float)integer + (float)(value - integer);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(19_996)]
    public void Write_RebasedFrameDoesNotCollapsePreviouslyDrawableArc(int shortLines)
    {
        DwgEntity[] drawn =
        [
            AxisLine(1, false, 33554432, 33554433, 16777219),
            AxisLine(2, false, 33554432, 33554433, 16777221),
            AxisLine(3, true, 0, 1, 33554432),
            AxisLine(4, false, 33554432, 33554433, 16777222),
            Entity(5, DwgEntityKind.Arc, "ARC", [33554435, 16777221, 0, 1, -Math.PI / 6, Math.PI / 6]),
        ];
        var filler = Enumerable.Range(0, shortLines).Select(i =>
            AxisLine((ulong)(100 + i), true, 16.0 * i, 16.0 * i + 8, 33554432));
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument([.. drawn, .. filler])));
        AssertUnitArcChord(svg);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(15, 0)]
    [InlineData(15, 19_996)]
    [InlineData(15, 19_997)]
    public void Write_SlantedUnitWidthDashKeepsArcChord(double slantDegrees, int shortLines)
    {
        var label = new DwgEntity
        {
            Handle = 4, TypeCode = 1, TypeName = "TEXT", Kind = DwgEntityKind.Text,
            Geometry = [50330880.5, 0, 0, 101, 0, 1, slantDegrees * Math.PI / 180, 0, 0], Text = "\u2E3B",
        };
        DwgEntity[] drawn =
        [
            Entity(1, DwgEntityKind.Line, "LINE", [33554432, 0, 0, 33554433, 0, 0]),
            Entity(2, DwgEntityKind.Line, "LINE", [33554432, 0, 0, 50330880.5, 0, 0]),
            label,
            Entity(3, DwgEntityKind.Arc, "ARC", [41943042, 4, 0, 1, Math.PI / 3, 2 * Math.PI / 3]),
        ];
        // Short lines inside the same extents push the drawing past the frame scoring budget.
        var filler = Enumerable.Range(0, shortLines).Select(i =>
            Entity((ulong)(100 + i), DwgEntityKind.Line, "LINE", [33600000 + 16.0 * i, -8, 0, 33600008 + 16.0 * i, -7, 0]));
        var svg = System.Xml.Linq.XDocument.Parse(WriteToString(CreateDocument([.. drawn, .. filler])));
        var lines = svg.Descendants(XName("line")).ToArray();
        if (slantDegrees > 0)
            Assert.Equal(1, RenderedLength(lines[0], "x"));
        AssertUnitArcChord(svg);
    }

    private static void AssertUnitArcChord(System.Xml.Linq.XDocument svg)
    {
        var arc = Assert.Single(svg.Descendants(XName("path"))).Attribute("d")!.Value.Split(' ');
        double dx = (double)(float)Parse(arc[^2]) - (float)Parse(arc[1]);
        double dy = (double)(float)Parse(arc[^1]) - (float)Parse(arc[2]);
        Assert.Equal(1, double.Hypot(dx, dy), 5);
    }

    // A LINE along X at the given Y, or along Y at the given X.
    private static DwgEntity AxisLine(ulong handle, bool vertical, double from, double to, double at) =>
        Entity(handle, DwgEntityKind.Line, "LINE", vertical ? [at, from, 0, at, to, 0] : [from, at, 0, to, at, 0]);

    // The extent of a line along one axis as a renderer reading floats draws it.
    private static double RenderedLength(System.Xml.Linq.XElement line, string axis) => Math.Abs(
        (double)(float)Parse(line.Attribute(axis + "2")!.Value) - (float)Parse(line.Attribute(axis + "1")!.Value));

    private static DwgDocument SingleLineSvgDocument() => CreateDocument(
        Entity(0x2A, DwgEntityKind.Line, "LINE", [0.0, 0.0, 0.0, 10.0, 0.0, 0.0]));

    private static System.Xml.Linq.XName XName(string local) => System.Xml.Linq.XName.Get(local, "http://www.w3.org/2000/svg");

    private static string Between(string text, string start, string end)
    {
        int from = text.IndexOf(start, StringComparison.Ordinal) + start.Length;
        int to = text.IndexOf(end, from, StringComparison.Ordinal);
        return text[from..to];
    }

    private static double Parse(string value) =>
        double.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
}
