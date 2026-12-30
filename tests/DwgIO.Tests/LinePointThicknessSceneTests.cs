using DwgIO.Model;
using DwgIO.Scene;
using IOScene;
using Xunit;

namespace DwgIO.Tests;

public class LinePointThicknessSceneTests
{
    private static readonly DwgFileHeader Header = new()
    {
        Version = new DwgVersionInfo { Magic = "AC1032", Release = "R2018", Family = DwgContainerFamily.R2004Family, Year = 2018 },
        MaintenanceVersion = 0, PreviewOffset = 0, Codepage = 30,
    };

    private static readonly DwgSceneOptions Options = new() { ModelKey = "thickness", LengthUnit = "m", IncludePaperSpace = true };

    [Fact]
    public void PublicDrawing_PreservesSignedThicknessAndWcsAnchors()
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("line-point-thickness-ac1032.dwg"));
        var result = DwgSceneReader.Read(document, Options);
        var entities = document.Entities.Where(e => e.IsModelSpace && e.Kind is DwgEntityKind.Line or DwgEntityKind.Point).ToArray();
        var line1 = Geometry(result, entities.Single(e => e.Geometry![0] == 1).Handle);
        var line2 = Geometry(result, entities.Single(e => e.Geometry![0] == 10).Handle);
        var point1 = Geometry(result, entities.Single(e => e.Geometry![0] == 3).Handle);
        var point2 = Geometry(result, entities.Single(e => e.Geometry![0] == 13).Handle);

        Assert.Equal(SceneTopology.Triangles, line1.Topology);
        Assert.Equal([0, 1, 2, 0, 2, 3], line1.Indices);
        AssertVertices(line1, [new(1, 2, 3), new(4, 6, 8), new(4, 7.5, 10), new(1, 3.5, 5)]);
        Assert.Equal(SceneTopology.Triangles, line2.Topology);
        AssertVertices(line2, [new(10, 2, 3), new(14, 6, 8), new(14, 6, 9.5), new(10, 2, 4.5)]);
        Assert.Equal(SceneTopology.Lines, point1.Topology);
        AssertVertices(point1, [new(3, 4, 5), new(3.75, 4, 6)]);
        Assert.Equal(SceneTopology.Lines, point2.Topology);
        AssertVertices(point2, [new(13, 4, 5), new(13, 4, 8.5)]);

        var line0 = Geometry(result, entities.Single(e => e.Geometry![0] == 20).Handle);
        Assert.Equal(SceneTopology.Lines, line0.Topology);
        AssertVertices(line0, [new(20, 2, 3), new(24, 6, 8)]);
        var point0 = Geometry(result, entities.Single(e => e.Geometry![0] == 23).Handle);
        Assert.Equal(SceneTopology.Points, point0.Topology);
        AssertVertices(point0, [new(23, 4, 5)]);
    }

    [Fact]
    public void Insert_TransformsThicknessAsVectorBeforeNonuniformScaleAndRotation()
    {
        var entities = new DwgEntity[]
        {
            new() { Handle = 0x101, TypeCode = 0x13, TypeName = "LINE", Kind = DwgEntityKind.Line,
                OwnerHandle = 0x50, IsModelSpace = false, Geometry = [1, 2, 3, 4, 6, 8],
                LinePointExtrusion = new(0, 3, 4), LinePointThickness = 5, ColorIndex = 0 },
            new() { Handle = 0x102, TypeCode = 0x07, TypeName = "INSERT", Kind = DwgEntityKind.Insert,
                OwnerHandle = 0x1F, IsModelSpace = true, BlockHeaderHandle = 0x50,
                Geometry = [10, 5, 0, 2, 3, 4, Math.PI / 2, 0, 0, 1, 1, 1, 0, 0], ColorIndex = 1 },
        };
        var document = new DwgDocument("block.dwg", Header, entities, blocks:
        [
            new() { Handle = 0x1F, Name = "*Model_Space", OwnedEntityHandles = [0x102] },
            new() { Handle = 0x50, Name = "ThickLine", OwnedEntityHandles = [0x101] },
        ]);
        var result = DwgSceneReader.Read(document, Options);
        var geometry = Geometry(result, 0x101);
        Assert.Equal(SceneTopology.Triangles, geometry.Topology);
        // The source positions are WCS, the displacement is (0,3,4), not a transformed point.
        AssertVertices(geometry, [new(4, 7, 12), new(-8, 13, 32), new(-17, 13, 48), new(-5, 7, 28)]);
        Assert.Equal(new RgbaColor(255, 0, 0), Assert.Single(result.Document.Instances).Color);
    }

    [Theory]
    [InlineData(3, 0, 5)]
    [InlineData(-3, -3, 2)]
    public void ParallelLine_ProducesTheExtendedSegmentNotDegenerateTriangles(double thickness, double min, double max)
    {
        var line = Line(1, [0, 0, 0, 0, 0, 2], thickness);
        var result = DwgSceneReader.Read(new DwgDocument("parallel.dwg", Header, [line]), Options);
        var geometry = Geometry(result, 1);
        Assert.Equal(SceneTopology.Lines, geometry.Topology);
        AssertVertices(geometry, [new(0, 0, min), new(0, 0, max)]);
    }

    [Fact]
    public void InvalidThicknessOrNormal_DoesNotInventGeometry()
    {
        var entities = new[]
        {
            Line(1, [0,0,0,1,0,0], double.NaN),
            Line(2, [0,0,0,1,0,0], 2, new(0,0,0)),
            Line(3, [0,0,0,1,0,0], 0, new(0,0,0)),
        };
        var result = DwgSceneReader.Read(new DwgDocument("invalid.dwg", Header, entities), Options);
        Assert.Equal(3, result.ElementCount);
        Assert.Equal(1, result.ElementsWithGeometry);
        Assert.Equal(2, result.EntitiesWithoutGeometry);
        Assert.Contains(result.Diagnostics, d => d.Code == "non-finite-geometry" && d.Severity == SceneSeverity.Warning);
        Assert.Contains(result.Diagnostics, d => d.Code == "invalid-line-point-extrusion" && d.Severity == SceneSeverity.Warning);
        AssertVertices(Geometry(result, 3), [new(0,0,0),new(1,0,0)]);
    }

    [Fact]
    public void PaperViewport_ProjectsAllFourThickLineEdgesWithoutDiagonal()
    {
        var line = new DwgEntity { Handle = 0x101, TypeCode = 0x13, TypeName = "LINE", Kind = DwgEntityKind.Line,
            IsModelSpace = true, OwnerHandle = 0x1F, Geometry = [-1,0,-1,1,0,-1], LinePointThickness = 2 };
        var viewport = new DwgEntity { Handle = 0x102, TypeCode = 0x22, TypeName = "VIEWPORT", Kind = DwgEntityKind.Viewport,
            OwnerHandle = 0x20, Viewport = new() { Center = new(10,5,0), Width = 6, Height = 6,
                ViewDirection = new(0,-1,0), ViewTarget = new(0,0,0), ViewCenter = new(0,0), ViewHeight = 6 } };
        var document = new DwgDocument("sheet.dwg", Header, [line, viewport], blocks:
        [
            new() { Handle = 0x1F, Name = "*Model_Space", LayoutHandle = 0x200, OwnedEntityHandles = [0x101] },
            new() { Handle = 0x20, Name = "*Paper_Space", LayoutHandle = 0x201, OwnedEntityHandles = [0x102] },
        ], layouts:
        [
            new() { Handle = 0x200, Name = "Model", BlockHeaderHandle = 0x1F, IsModelSpace = true },
            new() { Handle = 0x201, Name = "Side", BlockHeaderHandle = 0x20, ViewportHandles = [0x102] },
        ]);
        var result = DwgSceneReader.Read(document, Options);
        var sheet = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        var geometryIds = result.Document.Instances.Where(i => sheet.ElementIds.Contains(i.ElementId)).Select(i => i.GeometryId).ToHashSet();
        var segments = result.Document.Geometries.Where(g => geometryIds.Contains(g.Id) && g.Topology == SceneTopology.Lines)
            .SelectMany(g => (g.Indices.Count > 0 ? g.Indices.Select(i => g.Vertices[i]) : g.Vertices).Chunk(2)).ToArray();
        Assert.Equal(4, segments.Length);
        Assert.All(segments, segment => Assert.True(Math.Abs(segment[0].X - segment[1].X) < 1e-9
            || Math.Abs(segment[0].Y - segment[1].Y) < 1e-9));
        Assert.Equal(4, segments.SelectMany(s => s).Distinct().Count());
    }

    private static DwgEntity Line(ulong handle, double[] geometry, double thickness, DwgPoint3D? normal = null) => new()
    {
        Handle = handle, TypeCode = 0x13, TypeName = "LINE", Kind = DwgEntityKind.Line,
        Geometry = geometry, LinePointThickness = thickness, LinePointExtrusion = normal, IsModelSpace = true,
    };

    private static SceneGeometry Geometry(DwgSceneResult result, ulong handle)
    {
        var element = Assert.Single(result.Document.Elements, e => e.SourceId == handle.ToString("X", System.Globalization.CultureInfo.InvariantCulture));
        var instance = Assert.Single(result.Document.Instances, i => i.ElementId == element.Id);
        return Assert.Single(result.Document.Geometries, g => g.Id == instance.GeometryId);
    }

    private static void AssertVertices(SceneGeometry geometry, Vector3d[] expected)
    {
        Assert.Equal(expected.Length, geometry.Vertices.Count);
        for (int i = 0; i < expected.Length; i++)
            Assert.True((geometry.Vertices[i] - expected[i]).Length < 1e-9, $"Vertex {i}: {geometry.Vertices[i]} != {expected[i]}");
    }
}
