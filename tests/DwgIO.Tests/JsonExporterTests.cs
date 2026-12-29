using System.Text.Json;
using DwgIO.Json;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

public class JsonExporterTests
{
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

    private static DwgEntity CreateEntity(double[] geometry) =>
        new()
        {
            Handle = 0x2A,
            TypeCode = 0x04,
            TypeName = "LINE",
            Kind = DwgEntityKind.Line,
            Geometry = geometry,
        };

    [Fact]
    public void Write_PreservesViewportSolidThicknessAndFittedPolylineMetadata()
    {
        var viewport = new DwgViewportData
        {
            Center = new(1, 2, 3), Width = 4.123456789, Height = 5, ViewTarget = new(6, 7, 8),
            ViewDirection = new(0, 1, 0), ViewCenter = new(9, 10), ViewHeight = 11,
            TwistAngleRadians = 0.123456789, LensLength = 50, StatusFlags = 0x10000,
            FrozenLayerHandles = [0xAB, 0x1234], ClipBoundaryHandle = 0xCD,
        };
        var document = CreateDocument(
            new DwgEntity { Handle = 1, TypeCode = 0x22, TypeName = "VIEWPORT", Kind = DwgEntityKind.Viewport, Viewport = viewport },
            new DwgEntity { Handle = 2, TypeCode = 0x1F, TypeName = "SOLID", Kind = DwgEntityKind.Solid, SolidThickness = -0.123456789 },
            new DwgEntity { Handle = 3, TypeCode = 0x20, TypeName = "TRACE", Kind = DwgEntityKind.Solid, SolidThickness = 0 },
            new DwgEntity { Handle = 4, TypeCode = 0x10, TypeName = "POLYLINE_3D", Kind = DwgEntityKind.Polyline3d, IsPolyline3dFitted = true },
            CreateEntity([0, 0, 0, 1, 1, 1]));
        using var stream = new MemoryStream();
        DwgJsonExporter.Write(document, stream, DwgJsonExportOptions.Default);
        using var json = JsonDocument.Parse(stream.ToArray());
        var entities = json.RootElement.GetProperty("entities");
        var view = entities[0].GetProperty("viewport");
        Assert.Equal([1d, 2d, 3d], view.GetProperty("center").EnumerateArray().Select(v => v.GetDouble()));
        Assert.Equal(viewport.Width, view.GetProperty("width").GetDouble());
        Assert.Equal(viewport.Height, view.GetProperty("height").GetDouble());
        Assert.Equal([6d, 7d, 8d], view.GetProperty("viewTarget").EnumerateArray().Select(v => v.GetDouble()));
        Assert.Equal([0d, 1d, 0d], view.GetProperty("viewDirection").EnumerateArray().Select(v => v.GetDouble()));
        Assert.Equal([9d, 10d], view.GetProperty("viewCenter").EnumerateArray().Select(v => v.GetDouble()));
        Assert.Equal(viewport.ViewHeight, view.GetProperty("viewHeight").GetDouble());
        Assert.Equal(viewport.TwistAngleRadians, view.GetProperty("twistAngleRadians").GetDouble());
        Assert.Equal(viewport.LensLength, view.GetProperty("lensLength").GetDouble());
        Assert.Equal(viewport.StatusFlags, view.GetProperty("statusFlags").GetUInt32());
        Assert.Equal(["AB", "1234"], view.GetProperty("frozenLayerHandles").EnumerateArray().Select(v => v.GetString()));
        Assert.Equal("CD", view.GetProperty("clipBoundaryHandle").GetString());
        Assert.Equal(-0.123456789, entities[1].GetProperty("solidThickness").GetDouble());
        Assert.False(entities[2].TryGetProperty("solidThickness", out _));
        Assert.True(entities[3].GetProperty("isPolyline3dFitted").GetBoolean());
        Assert.All(entities.EnumerateArray().Skip(1), e => Assert.False(e.TryGetProperty("viewport", out _)));
        Assert.False(entities[4].TryGetProperty("isPolyline3dFitted", out _));
    }

    [Fact]
    public void Write_ReportsNonFiniteViewportAndThicknessValuesWithoutInventingZero()
    {
        var document = CreateDocument(
            new DwgEntity { Handle = 1, TypeCode = 0x22, TypeName = "VIEWPORT", Kind = DwgEntityKind.Viewport,
                Viewport = new DwgViewportData { Width = double.NaN, ViewTarget = new(1, double.PositiveInfinity, 2) } },
            new DwgEntity { Handle = 2, TypeCode = 0x20, TypeName = "TRACE", Kind = DwgEntityKind.Solid, SolidThickness = double.NegativeInfinity });
        var diagnostics = new List<string>();
        using var stream = new MemoryStream();
        DwgJsonExporter.Write(document, stream, new DwgJsonExportOptions { ReportDiagnostic = diagnostics.Add });
        using var json = JsonDocument.Parse(stream.ToArray());
        var entities = json.RootElement.GetProperty("entities");
        var view = entities[0].GetProperty("viewport");
        Assert.Equal(JsonValueKind.Null, view.GetProperty("width").ValueKind);
        Assert.Equal(JsonValueKind.Null, view.GetProperty("viewTarget")[1].ValueKind);
        Assert.Equal(JsonValueKind.Null, entities[1].GetProperty("solidThickness").ValueKind);
        Assert.False(view.TryGetProperty("frozenLayerHandles", out _));
        Assert.False(view.TryGetProperty("clipBoundaryHandle", out _));
        Assert.Equal(2, diagnostics.Count);
        Assert.Contains("2 non-finite viewport", diagnostics[0]);
        Assert.Contains("1 non-finite solidThickness", diagnostics[1]);
    }

    [Fact]
    public void Write_StreamsLargeGeometryInBoundedChunks()
    {
        double[] coordinates = Enumerable.Range(0, 25_000).Select(i => i + 0.123456).ToArray();
        var document = CreateDocument(CreateEntity(coordinates));
        using var stream = new WriteRecordingStream();
        DwgJsonExporter.Write(document, stream, DwgJsonExportOptions.Default);

        Assert.True(stream.Writes.Count >= 3);
        Assert.All(stream.Writes, length => Assert.InRange(length, 1, 70 * 1024));
        stream.Position = 0;
        using var json = JsonDocument.Parse(stream);
        var geometry = json.RootElement.GetProperty("entities")[0].GetProperty("geometry");
        Assert.Equal(coordinates.Length, geometry.GetArrayLength());
        Assert.Equal(coordinates[0], geometry[0].GetDouble(), 6);
        Assert.Equal(coordinates[^1], geometry[coordinates.Length - 1].GetDouble(), 6);
    }

    [Fact]
    public void Write_StreamsLargeLayerTableInBoundedChunks()
    {
        var layers = Enumerable.Range(1, 10_000)
            .Select(i => new DwgLayerInfo { Handle = (ulong)i, Name = $"Layer-{i:D6}" })
            .ToArray();
        var document = new DwgDocument("layers.dwg", CreateDocument().FileHeader, [], layers: layers);
        using var stream = new WriteRecordingStream();
        DwgJsonExporter.Write(document, stream, DwgJsonExportOptions.Default);

        Assert.All(stream.Writes, length => Assert.InRange(length, 1, 70 * 1024));
        Assert.True(stream.Writes.Count > 1);
        stream.Position = 0;
        using var json = JsonDocument.Parse(stream);
        var serializedLayers = json.RootElement.GetProperty("layers").EnumerateArray();
        Assert.Equal(layers.Select(layer => layer.Name),
            serializedLayers.Select(layer => layer.GetProperty("name").GetString()));
    }

    private sealed class WriteRecordingStream : MemoryStream
    {
        public List<int> Writes { get; } = [];

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            // Use the base array overload to avoid counting delegating MemoryStream overloads twice.
            var data = buffer.ToArray();
            Write(data, 0, data.Length);
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (count != 0) Writes.Add(count);
            base.Write(buffer, offset, count);
        }
    }

    [Fact]
    public void Write_LeavesObjectTypeCodesAndAddsNames()
    {
        var header = new DwgFileHeader
        {
            Version = DwgVersionInfo.FromMagic("AC1032"u8.ToArray()),
            Codepage = 30, MaintenanceVersion = 0, PreviewOffset = 0,
        };
        var item = new DwgObjectInfo
        {
            TypeCode = 0x13, Handle = 1, StreamHandle = new DwgHandle(0, 1, 1),
            StreamOffset = 4, SizeBytes = 2, BitsStart = 6, BitsLength = 16,
        };
        var document = new DwgDocument("synthetic.dwg", header, [], objects: [item]);
        using var buffer = new MemoryStream();
        DwgJsonExporter.Write(document, buffer, DwgJsonExportOptions.Default);
        using var json = JsonDocument.Parse(buffer.ToArray());
        var objects = json.RootElement.GetProperty("objects");

        Assert.Equal(1, objects.GetProperty("byType").GetProperty("13").GetInt32());
        Assert.Equal(1, objects.GetProperty("byTypeName").GetProperty("LINE").GetInt32());
    }

    [Fact]
    public void Write_NonFiniteGeometry_WritesNullAndRecordsDiagnostic()
    {
        var document = CreateDocument(CreateEntity(
            [double.NaN, double.PositiveInfinity, 1.5, double.NegativeInfinity, -2.25, 0.0]));

        var diagnostics = new List<string>();
        using var stream = new MemoryStream();
        DwgJsonExporter.Write(document, stream, new DwgJsonExportOptions { ReportDiagnostic = diagnostics.Add });

        using var json = JsonDocument.Parse(stream.ToArray());
        var geometry = json.RootElement.GetProperty("entities")[0].GetProperty("geometry");
        Assert.Equal(JsonValueKind.Null, geometry[0].ValueKind);
        Assert.Equal(JsonValueKind.Null, geometry[1].ValueKind);
        Assert.Equal(1.5, geometry[2].GetDouble());
        Assert.Equal(JsonValueKind.Null, geometry[3].ValueKind);
        Assert.Equal(-2.25, geometry[4].GetDouble());
        Assert.Equal(0.0, geometry[5].GetDouble());
        var diagnostic = Assert.Single(diagnostics);
        Assert.StartsWith("entity 2A:", diagnostic, StringComparison.Ordinal);
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void PublicDrawing_InvisibilityIsStoredOnTheInsertNotInheritedByItsAttributes()
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("insert-owned-attribs-ac1032.dwg"));
        var hidden = Assert.Single(document.Entities, e => e.Kind == DwgEntityKind.Insert && e.IsInvisible);
        var visible = Assert.Single(document.Entities, e => e.Kind == DwgEntityKind.Insert && !e.IsInvisible);
        var attributes = document.Entities.Where(e => e.Kind == DwgEntityKind.Attrib).ToArray();
        using var stream = new MemoryStream();
        DwgJsonExporter.Write(document, stream, DwgJsonExportOptions.Default);
        using var json = JsonDocument.Parse(stream.ToArray());
        var entities = json.RootElement.GetProperty("entities").EnumerateArray().ToArray();
        JsonElement ByHandle(DwgEntity entity) => Assert.Single(entities, e =>
            e.GetProperty("handle").GetString() == entity.Handle.ToString("X", System.Globalization.CultureInfo.InvariantCulture));

        Assert.True(ByHandle(hidden).GetProperty("isInvisible").GetBoolean());
        Assert.False(ByHandle(visible).TryGetProperty("isInvisible", out _));
        Assert.Equal(4, attributes.Length);
        foreach (var attribute in attributes)
        {
            Assert.False(attribute.IsInvisible);
            Assert.False(ByHandle(attribute).TryGetProperty("isInvisible", out _));
            Assert.Equal(attribute.Text, ByHandle(attribute).GetProperty("text").GetString());
        }
    }

    [Fact]
    public void PublicDrawing_OffAndFrozenLayersDoNotSetTheEntityInvisibilityFlag()
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("global-layer-visibility-ac1032.dwg"));
        using var stream = new MemoryStream();
        DwgJsonExporter.Write(document, stream, DwgJsonExportOptions.Default);
        using var json = JsonDocument.Parse(stream.ToArray());
        var layers = json.RootElement.GetProperty("layers").EnumerateArray().ToArray();
        Assert.False(Assert.Single(layers, l => l.GetProperty("name").GetString() == "SwitchOff").GetProperty("isOn").GetBoolean());
        Assert.True(Assert.Single(layers, l => l.GetProperty("name").GetString() == "Frozen").GetProperty("isFrozen").GetBoolean());
        var lines = json.RootElement.GetProperty("entities").EnumerateArray()
            .Where(e => e.GetProperty("type").GetString() == "LINE").ToArray();
        var off = Assert.Single(lines, e => e.GetProperty("geometry")[0].GetDouble() == 100);
        var frozen = Assert.Single(lines, e => e.GetProperty("geometry")[0].GetDouble() == 200);
        Assert.False(off.TryGetProperty("isInvisible", out _));
        Assert.False(frozen.TryGetProperty("isInvisible", out _));
    }

    [Theory]
    [InlineData("entity-lineweights-ac1024.dwg")]
    [InlineData("entity-lineweights-ac1032.dwg")]
    public void PublicDrawing_EntityLineweightsPreserveExplicitAndInheritedValues(string file)
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing(file));
        int[] expected = [-3, -2, -1, 0, 5, 9, 13, 15, 18, 20, 25, 30, 35, 40, 50, 53,
            60, 70, 80, 90, 100, 106, 120, 140, 158, 200, 211];
        var lines = document.Entities.Where(e => e.Kind == DwgEntityKind.Line)
            .OrderBy(e => e.Geometry![1]).ToArray();
        Assert.Equal(expected.Length, lines.Length);
        using var stream = new MemoryStream();
        DwgJsonExporter.Write(document, stream, DwgJsonExportOptions.Default);
        using var json = JsonDocument.Parse(stream.ToArray());
        var exported = json.RootElement.GetProperty("entities").EnumerateArray()
            .Where(e => e.GetProperty("type").GetString() == "LINE")
            .OrderBy(e => e.GetProperty("geometry")[1].GetDouble()).ToArray();
        Assert.Equal(expected.Length, exported.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i] + 10, lines[i].Geometry![1]);
            Assert.Equal((short)expected[i], lines[i].LineWeight);
            Assert.Equal(expected[i] + 10, exported[i].GetProperty("geometry")[1].GetDouble());
            Assert.Equal(expected[i], exported[i].GetProperty("lineWeight").GetInt32());
        }
    }

    [Fact]
    public void Write_UnknownEntityLineweightIsNotReportedAsAnInheritedOrExplicitValue()
    {
        var document = CreateDocument(CreateEntity([1, 2, 3, 4, 5, 6]));
        Assert.Null(document.Entities[0].LineWeight);
        using var stream = new MemoryStream();
        DwgJsonExporter.Write(document, stream, DwgJsonExportOptions.Default);
        using var json = JsonDocument.Parse(stream.ToArray());
        var entity = json.RootElement.GetProperty("entities")[0];
        Assert.False(entity.TryGetProperty("lineWeight", out _));
        Assert.Equal(2, entity.GetProperty("geometry")[1].GetDouble());
    }

    [Fact]
    public void PublicDrawing_EntityLinetypeScalePreservesAssembledPolylineAndDefault()
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("entity-linetype-scale-ac1032.dwg"));
        var line = Assert.Single(document.Entities, e => e.Kind == DwgEntityKind.Line && e.Geometry![0] == 1);
        var circle = Assert.Single(document.Entities, e => e.Kind == DwgEntityKind.Circle);
        var polyline = Assert.Single(document.Entities, e => e.Kind == DwgEntityKind.Polyline);
        Assert.Equal(0.125, line.LineTypeScale);
        Assert.Equal(3.5, circle.LineTypeScale);
        Assert.Equal(2.25, polyline.LineTypeScale);
        using var stream = new MemoryStream();
        DwgJsonExporter.Write(document, stream, DwgJsonExportOptions.Default);
        using var json = JsonDocument.Parse(stream.ToArray());
        var entities = json.RootElement.GetProperty("entities").EnumerateArray().ToArray();
        JsonElement ByHandle(DwgEntity entity) => Assert.Single(entities, e =>
            e.GetProperty("handle").GetString() == entity.Handle.ToString("X", System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(0.125, ByHandle(line).GetProperty("lineTypeScale").GetDouble());
        Assert.Equal(3.5, ByHandle(circle).GetProperty("lineTypeScale").GetDouble());
        Assert.Equal(2.25, ByHandle(polyline).GetProperty("lineTypeScale").GetDouble());
        var defaultLine = Assert.Single(document.Entities, e => e.Kind == DwgEntityKind.Line && e.Geometry![0] == 30);
        Assert.Equal(1, defaultLine.LineTypeScale);
        Assert.False(ByHandle(defaultLine).TryGetProperty("lineTypeScale", out _));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Write_MTextLayoutOmitsNonFiniteSpacingFactorButKeepsCodes(double factor)
    {
        var entity = new DwgEntity
        {
            Handle = 0x2A,
            TypeCode = 0x2C,
            TypeName = "MTEXT",
            Kind = DwgEntityKind.MText,
            Geometry = [1, 2, 3, 2, 0, 30, 1],
            Text = "Label",
            MTextLayout = new DwgMTextLayout(3, 2, factor),
        };
        using var stream = new MemoryStream();
        DwgJsonExporter.Write(CreateDocument(entity), stream, DwgJsonExportOptions.Default);
        using var json = JsonDocument.Parse(stream.ToArray());
        var layout = json.RootElement.GetProperty("entities")[0].GetProperty("mtextLayout");
        Assert.Equal(3u, layout.GetProperty("drawingDirection").GetUInt32());
        Assert.Equal(2u, layout.GetProperty("lineSpacingStyle").GetUInt32());
        Assert.False(layout.TryGetProperty("lineSpacingFactor", out _));
    }

    [Fact]
    public void PublicDrawing_PointRotationUsesStoredRadiansWithoutChangingPosition()
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("point-rotation-ac1032.dwg"));
        var points = document.Entities.Where(e => e.Kind == DwgEntityKind.Point).OrderBy(e => e.Geometry![0]).ToArray();
        Assert.Equal(3, points.Length);
        Assert.Equal(Math.PI / 6, points[0].PointRotation, 12);
        Assert.Equal(-Math.PI / 4, points[1].PointRotation, 12);
        Assert.Equal(0, points[2].PointRotation);
        Assert.Equal([3d, 4d, 5d], points[0].Geometry!);
        Assert.Equal([13d, 4d, 5d], points[1].Geometry!);
        Assert.Equal([23d, 4d, 5d], points[2].Geometry!);
        Assert.Equal(1.25, points[0].LinePointThickness);
        Assert.Equal(-3.5, points[1].LinePointThickness);
        using var stream = new MemoryStream();
        DwgJsonExporter.Write(document, stream, DwgJsonExportOptions.Default);
        using var json = JsonDocument.Parse(stream.ToArray());
        var entities = json.RootElement.GetProperty("entities").EnumerateArray()
            .Where(e => e.GetProperty("type").GetString() is "POINT" or "LINE").ToArray();
        Assert.Equal(4, entities.Length);
        JsonElement At(double x) => Assert.Single(entities, e => e.GetProperty("geometry")[0].GetDouble() == x);
        Assert.Equal(Math.PI / 6, At(3).GetProperty("pointRotation").GetDouble(), 12);
        Assert.Equal(-Math.PI / 4, At(13).GetProperty("pointRotation").GetDouble(), 12);
        Assert.False(At(23).TryGetProperty("pointRotation", out _));
        Assert.False(At(30).TryGetProperty("pointRotation", out _));
    }

    [Fact]
    public void PublicDrawing_LineAndPointExtrusionAndThickness_ArePreserved()
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("line-point-thickness-ac1032.dwg"));
        using var stream = new MemoryStream();
        DwgJsonExporter.Write(document, stream, DwgJsonExportOptions.Default);

        using var json = JsonDocument.Parse(stream.ToArray());
        var entities = json.RootElement.GetProperty("entities").EnumerateArray()
            .Where(e => e.GetProperty("type").GetString() is "LINE" or "POINT").ToArray();
        Assert.Equal(6, entities.Length);
        var expected = new (double X, double Thickness, DwgPoint3D Normal)[]
        {
            (1, 2.5, new(0, 0.6, 0.8)),
            (10, -1.5, new(0, 0, -1)),
            (3, 1.25, new(0.6, 0, 0.8)),
            (13, -3.5, new(0, 0, -1)),
            (20, 0, new(0, 0, 1)),
            (23, 0, new(0, 0, 1)),
        };
        foreach (var value in expected)
        {
            var entity = Assert.Single(entities, e => e.GetProperty("geometry")[0].GetDouble() == value.X);
            if (value.Thickness == 0)
            {
                Assert.False(entity.TryGetProperty("linePointExtrusion", out _));
                Assert.False(entity.TryGetProperty("linePointThickness", out _));
                continue;
            }

            Assert.Equal(value.Thickness, entity.GetProperty("linePointThickness").GetDouble());
            var normal = entity.GetProperty("linePointExtrusion");
            Assert.Equal(value.Normal.X, normal.GetProperty("x").GetDouble(), 12);
            Assert.Equal(value.Normal.Y, normal.GetProperty("y").GetDouble(), 12);
            Assert.Equal(value.Normal.Z, normal.GetProperty("z").GetDouble(), 12);
        }
    }

    [Fact]
    public void Write_NonFiniteLineAndPointThicknessAndExtrusion_AreOmitted()
    {
        static DwgEntity Line(double thickness, DwgPoint3D? extrusion) => new()
        {
            Handle = 0x31, TypeCode = 0x19, TypeName = "LINE", Kind = DwgEntityKind.Line,
            Geometry = [1, 2, 3, 4, 5, 6], LinePointThickness = thickness, LinePointExtrusion = extrusion,
        };
        static DwgEntity Point(double thickness, DwgPoint3D? extrusion) => new()
        {
            Handle = 0x32, TypeCode = 0x1B, TypeName = "POINT", Kind = DwgEntityKind.Point,
            Geometry = [7, 8, 9], LinePointThickness = thickness, LinePointExtrusion = extrusion,
        };
        var document = CreateDocument(
            Line(double.NaN, new(0, double.PositiveInfinity, 1)),
            Line(-2.5, new(0, 0, -1)),
            Point(double.NegativeInfinity, null),
            Point(3.5, new(double.NaN, 0, 1)));

        using var stream = new MemoryStream();
        DwgJsonExporter.Write(document, stream, DwgJsonExportOptions.Default);

        using var json = JsonDocument.Parse(stream.ToArray());
        var entities = json.RootElement.GetProperty("entities").EnumerateArray().ToArray();
        Assert.Equal(4, entities.Length);
        Assert.Equal(6, entities[0].GetProperty("geometry").GetArrayLength());
        Assert.Equal(6, entities[1].GetProperty("geometry").GetArrayLength());
        Assert.Equal(3, entities[2].GetProperty("geometry").GetArrayLength());
        Assert.Equal(3, entities[3].GetProperty("geometry").GetArrayLength());

        Assert.False(entities[0].TryGetProperty("linePointExtrusion", out _));
        Assert.False(entities[0].TryGetProperty("linePointThickness", out _));
        Assert.Equal(-2.5, entities[1].GetProperty("linePointThickness").GetDouble());
        Assert.Equal(-1, entities[1].GetProperty("linePointExtrusion").GetProperty("z").GetDouble());
        Assert.False(entities[2].TryGetProperty("linePointExtrusion", out _));
        Assert.False(entities[2].TryGetProperty("linePointThickness", out _));
        Assert.False(entities[3].TryGetProperty("linePointExtrusion", out _));
        Assert.Equal(3.5, entities[3].GetProperty("linePointThickness").GetDouble());
    }

    [Fact]
    public void Write_NonFiniteHeaderVariables_WritesNullAndRecordsDiagnostic()
    {
        // A header double is stored as raw bits, so a damaged or unusual drawing can hold NaN or infinity there.
        var header = new DwgFileHeader
        {
            Version = DwgVersionInfo.FromMagic("AC1032"u8.ToArray()),
            Codepage = 30, MaintenanceVersion = 0, PreviewOffset = 0,
        };
        var variables = new DwgHeaderVariables
        {
            LtScale = double.NaN,
            Thickness = double.PositiveInfinity,
            PlineWid = double.NaN,
            TextSize = 2.5,
            DimScale = double.PositiveInfinity,
            ExtMin = new DwgPoint3D(1, double.NegativeInfinity, 3),
            LimMax = new DwgPoint2D(double.NaN, 297),
        };
        var document = new DwgDocument("synthetic.dwg", header, [], headerVariables: variables);

        var diagnostics = new List<string>();
        using var stream = new MemoryStream();
        DwgJsonExporter.Write(document, stream, new DwgJsonExportOptions { ReportDiagnostic = diagnostics.Add });

        using var json = JsonDocument.Parse(stream.ToArray());
        var written = json.RootElement.GetProperty("headerVariables");
        Assert.Equal(JsonValueKind.Null, written.GetProperty("ltScale").ValueKind);
        Assert.Equal(2.5, written.GetProperty("textSize").GetDouble());
        Assert.Equal(JsonValueKind.Null, written.GetProperty("thickness").ValueKind);
        Assert.Equal(JsonValueKind.Null, written.GetProperty("plineWid").ValueKind);
        Assert.Equal(JsonValueKind.Null, written.GetProperty("dimScale").ValueKind);
        Assert.Equal(1, written.GetProperty("extMin").GetProperty("x").GetDouble());
        Assert.Equal(JsonValueKind.Null, written.GetProperty("extMin").GetProperty("y").ValueKind);
        Assert.Equal(3, written.GetProperty("extMin").GetProperty("z").GetDouble());
        Assert.Equal(JsonValueKind.Null, written.GetProperty("limMax").GetProperty("x").ValueKind);
        Assert.Equal(297, written.GetProperty("limMax").GetProperty("y").GetDouble());
        Assert.Equal("headerVariables: 6 non-finite value(s) written as null", Assert.Single(diagnostics));
    }

    [Fact]
    public void Write_FiniteGeometry_RoundsWithoutDiagnostics()
    {
        var document = CreateDocument(CreateEntity([1.12345678, 2.0, 3.0, 4.0, 5.0, 6.0]));

        using var stream = new MemoryStream();
        DwgJsonExporter.Write(document, stream, DwgJsonExportOptions.Default);

        using var json = JsonDocument.Parse(stream.ToArray());
        var geometry = json.RootElement.GetProperty("entities")[0].GetProperty("geometry");
        Assert.Equal(1.123457, geometry[0].GetDouble());
        Assert.Empty(document.Diagnostics);
    }

    [Fact]
    public void WriteFile_WritesFileAndLeavesNoTemporaryFile()
    {
        var document = CreateDocument(CreateEntity([1.0, 2.0, 3.0, 4.0, 5.0, 6.0]));
        var directory = Path.Combine(Path.GetTempPath(), "dwgio-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var target = Path.Combine(directory, "out.json");

            DwgJsonExporter.WriteFile(document, target, DwgJsonExportOptions.Default);

            Assert.True(File.Exists(target));
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
            using var json = JsonDocument.Parse(File.ReadAllBytes(target));
            Assert.Equal(1, json.RootElement.GetProperty("entityCount").GetInt32());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WriteFile_Overwrite_PreservesExistingAccessRules(bool denyAclChanges)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var document = CreateDocument(CreateEntity([1.0, 2.0, 3.0, 4.0, 5.0, 6.0]));
        var directory = Path.Combine(Path.GetTempPath(), "dwgio-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var target = Path.Combine(directory, "out.json");
            DwgJsonExporter.WriteFile(document, target, DwgJsonExportOptions.Default);

            var acl = new FileInfo(target).GetAccessControl();
            acl.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            acl.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                System.Security.Principal.WindowsIdentity.GetCurrent().User!,
                System.Security.AccessControl.FileSystemRights.FullControl,
                System.Security.AccessControl.AccessControlType.Allow));
            if (denyAclChanges)
            {
                acl.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                    System.Security.Principal.WindowsIdentity.GetCurrent().User!,
                    System.Security.AccessControl.FileSystemRights.ChangePermissions,
                    System.Security.AccessControl.AccessControlType.Deny));
                // OWNER RIGHTS suppresses the owner's implicit permission to change the ACL.
                acl.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                    new System.Security.Principal.SecurityIdentifier("S-1-3-4"),
                    System.Security.AccessControl.FileSystemRights.ReadPermissions,
                    System.Security.AccessControl.AccessControlType.Allow));
            }

            new FileInfo(target).SetAccessControl(acl);
            var expectedAcl = new FileInfo(target).GetAccessControl().GetSecurityDescriptorSddlForm(
                System.Security.AccessControl.AccessControlSections.Access);

            DwgJsonExporter.WriteFile(document, target, DwgJsonExportOptions.Default);

            Assert.Equal(expectedAcl, new FileInfo(target).GetAccessControl().GetSecurityDescriptorSddlForm(
                System.Security.AccessControl.AccessControlSections.Access));
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
            using var json = JsonDocument.Parse(File.ReadAllBytes(target));
            Assert.Equal(1, json.RootElement.GetProperty("entityCount").GetInt32());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void WriteFile_UnreadableAcl_AbortsWithoutReplacing()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var document = CreateDocument(CreateEntity([1.0, 2.0, 3.0, 4.0, 5.0, 6.0]));
        var directory = Path.Combine(Path.GetTempPath(), "dwgio-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, "out.json");
        File.WriteAllText(target, "KEEP ORIGINAL");
        var fileInfo = new FileInfo(target);

        var deny = new System.Security.AccessControl.FileSecurity();
        deny.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var user = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        deny.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
            user,
            System.Security.AccessControl.FileSystemRights.ReadPermissions,
            System.Security.AccessControl.AccessControlType.Deny));
        deny.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
            user,
            System.Security.AccessControl.FileSystemRights.FullControl,
            System.Security.AccessControl.AccessControlType.Allow));
        deny.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
            new System.Security.Principal.SecurityIdentifier("S-1-3-4"),
            System.Security.AccessControl.FileSystemRights.ChangePermissions,
            System.Security.AccessControl.AccessControlType.Allow));
        fileInfo.SetAccessControl(deny);

        try
        {
            bool readDenied;
            try
            {
                fileInfo.GetAccessControl();
                readDenied = false;
            }
            catch (UnauthorizedAccessException)
            {
                readDenied = true;
            }

            Assert.True(readDenied, "probe invalid: reading the ACL was not denied");

            var exception = Record.Exception(() => DwgJsonExporter.WriteFile(document, target, DwgJsonExportOptions.Default));

            Assert.NotNull(exception);
            Assert.True(exception is UnauthorizedAccessException or IOException, exception.ToString());
            // READ_CONTROL is denied, so contents cannot be opened for reading
            // (GENERIC_READ includes READ_CONTROL); the directory-reported length
            // still proves the original 13-byte file was not replaced.
            Assert.Equal(13, new FileInfo(target).Length);
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        }
        finally
        {
            // The deny ACL blocks READ_CONTROL, so it cannot be restored in-process;
            // deleting only needs DELETE, which FullControl still allows.
            try
            {
                File.Delete(target);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void WriteFile_FailedMove_LeavesNoTargetFileOrTemporaryFile()
    {
        var document = CreateDocument(CreateEntity([1.0, 2.0, 3.0, 4.0, 5.0, 6.0]));
        var directory = Path.Combine(Path.GetTempPath(), "dwgio-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var target = Path.Combine(directory, "out.json");
            // A directory at the target path makes the final move fail after the temporary file was written.
            Directory.CreateDirectory(target);

            var exception = Record.Exception(() => DwgJsonExporter.WriteFile(document, target, DwgJsonExportOptions.Default));

            Assert.NotNull(exception);
            Assert.True(exception is IOException or UnauthorizedAccessException, exception.ToString());
            Assert.False(File.Exists(target));
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
