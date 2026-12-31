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
        // The sweep and its centreline share the element and its colour.
        Assert.All(result.Document.Instances, i => Assert.Equal(new RgbaColor(255, 0, 0), i.Color));
        Assert.Equal(2, result.Document.Instances.Count);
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

    [Theory]
    [InlineData(3e-201, 4e-201)]
    [InlineData(3e199, 4e199)]
    [InlineData(0.6, 0.8)]
    public void PointThicknessNormal_UsesDirectionNotUnscaledLength(double y, double z)
    {
        var point = new DwgEntity { Handle = 0x101, TypeCode = 0x1B, TypeName = "POINT", Kind = DwgEntityKind.Point,
            IsModelSpace = true, OwnerHandle = 0x1F, Geometry = [3, 4, 5], LinePointThickness = 10,
            LinePointExtrusion = new(0, y, z) };
        var result = DwgSceneReader.Read(new DwgDocument("point-normal.dwg", Header, [point]), Options);
        var geometry = Geometry(result, 0x101);
        Assert.Equal(SceneTopology.Lines, geometry.Topology);
        AssertVertices(geometry, [new(3, 4, 5), new(3, 10, 13)]);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "invalid-line-point-extrusion");
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(75, false)]
    [InlineData(-1, false)]
    [InlineData(-75, false)]
    [InlineData(1, true)]
    [InlineData(75, true)]
    [InlineData(-1, true)]
    [InlineData(-75, true)]
    public void AxisAlignedPointThickness_RespectsTheFiniteLimitAndTiesToEven(double normalZ, bool midpoint)
    {
        double sign = Math.Sign(normalZ);
        double z = midpoint ? sign * 4503599627370496.0 : 0;
        var point = new DwgEntity
        {
            Handle = 1, TypeCode = 0x1B, TypeName = "POINT", Kind = DwgEntityKind.Point,
            Geometry = [0, 0, z], LinePointThickness = midpoint ? 0.5 : double.MaxValue,
            LinePointExtrusion = new(0, 0, normalZ),
        };
        var result = DwgSceneReader.Read(new DwgDocument("axis-point.dwg", Header, [point]), Options);

        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "non-finite-geometry");
        var geometry = Geometry(result, 1);
        Assert.Equal(midpoint ? SceneTopology.Points : SceneTopology.Lines, geometry.Topology);
        var expected = midpoint ? new[] { new Vector3d(0, 0, z) } : [Vector3d.Zero, new Vector3d(0, 0, sign * double.MaxValue)];
        Assert.Equal(expected, geometry.Vertices);
    }

    [Fact]
    public void SweptEndpoints_AreEvaluatedAfterTheInsertTranslation()
    {
        // 2^52 is the last binary64 step where whole units are representable: the base rounds to 2^52,
        // while the swept top 0.98 above the local base lands on 2^52 + 1.
        const double tail = 4503599627370496.0;
        var point = new DwgEntity { Handle = 0x101, TypeCode = 0x1B, TypeName = "POINT", Kind = DwgEntityKind.Point,
            IsModelSpace = false, OwnerHandle = 0x50, Geometry = [0, 0, 0.49], LinePointThickness = 0.49, ColorIndex = 0 };
        var result = DwgSceneReader.Read(InsertedInBlock(point, [0, 0, tail, 1, 1, 1, 0, 0, 0, 1, 1, 1, 0, 0]), Options);
        var geometry = Geometry(result, 0x101);
        Assert.Equal(SceneTopology.Lines, geometry.Topology);
        AssertVertices(geometry, [new(0, 0, tail), new(0, 0, tail + 1)]);
    }

    [Fact]
    public void HugeThickness_IsScaledBeforeTheInsertLinearPart()
    {
        var line = new DwgEntity { Handle = 0x101, TypeCode = 0x13, TypeName = "LINE", Kind = DwgEntityKind.Line,
            IsModelSpace = false, OwnerHandle = 0x50, Geometry = [0, 0, 0, 1, 0, 0], LinePointThickness = 1e308, ColorIndex = 0 };
        var options = new DwgSceneOptions { ModelKey = "huge", LengthUnit = "mm", IncludePaperSpace = true };
        var result = DwgSceneReader.Read(InsertedInBlock(line, [0, 0, 0, 1, 1, 2, 0, 0, 0, 1, 1, 1, 0, 0]), options);
        var geometry = Geometry(result, 0x101);
        Assert.Equal(SceneTopology.Triangles, geometry.Topology);
        // 1e308 mm, doubled by the INSERT Z scale and converted to metres, is 2e305 m, which is finite.
        var top = geometry.Vertices[3];
        Assert.True(double.IsFinite(top.Z) && Math.Abs(top.Z / 2e305 - 1) < 1e-12, $"top {top}");
        Assert.True(Math.Abs(top.X) < 1e-12 && Math.Abs(top.Y) < 1e-12);
        Assert.All(geometry.Vertices, v => Assert.True(double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z)));
    }

    [Fact]
    public void DistantSweep_KeepsTheSourceWindingOfEveryTriangle()
    {
        // Rounding the placed corners folds the first diagonal; the other split keeps the source winding.
        const double tail = 4503599627370496.0;
        var line = Line(0x101, [tail, 0, 0, tail + 1, 1, 0], Math.Sqrt(13) / 4, new(2, 3, 0));
        var result = DwgSceneReader.Read(new DwgDocument("distant.dwg", Header, [line]), Options);
        var geometry = Geometry(result, 0x101);
        Assert.Equal(SceneTopology.Triangles, geometry.Topology);
        Assert.Equal(2, geometry.Indices.Count / 3);
        foreach (var triangle in geometry.Indices.Chunk(3))
        {
            var p = triangle.Select(i => geometry.Vertices[i]).ToArray();
            double cross = (p[1].X - p[0].X) * (p[2].Y - p[0].Y) - (p[1].Y - p[0].Y) * (p[2].X - p[0].X);
            Assert.True(cross > 0, $"Triangle {string.Join(',', triangle)} has winding {cross}.");
        }
    }

    [Fact]
    public void DistantParallelSweep_ProducesConnectedLineworkNotASurface()
    {
        const double tail = 4503599627370496.0;
        var line = Line(0x101, [tail, 0, 0, tail + 1, 1, 0], 2, new(1, 1, 0));
        var result = DwgSceneReader.Read(new DwgDocument("distant-parallel.dwg", Header, [line]), Options);
        var geometry = Geometry(result, 0x101);
        Assert.Equal(SceneTopology.Lines, geometry.Topology);
        Assert.Equal([0, 1, 1, 2], geometry.Indices);
        Assert.Equal(new Vector3d(tail, 0, 0), geometry.Vertices[0]);
        Assert.Equal(new Vector3d(tail + 1, 1, 0), geometry.Vertices[1]);
    }

    [Theory]
    [InlineData(1, true, 2)]
    [InlineData(-1, true, 2)]
    [InlineData(0, true, 1)]
    [InlineData(1, false, 1)]
    [InlineData(-1, false, 1)]
    public void ParallelInsertSweep_KeepsBothPlainLineJoins(double sign, bool distant, int segmentCount)
    {
        double x = distant ? 4503599627370496.0 : 0;
        DwgEntity Child(ulong handle, double[] geometry, double thickness = 0) => new()
        {
            Handle = handle, TypeCode = 0x13, TypeName = "LINE", Kind = DwgEntityKind.Line,
            IsModelSpace = false, OwnerHandle = 0x50, Geometry = geometry, LinePointThickness = thickness,
            LinePointExtrusion = new(1, 1, 0),
        };
        var result = DwgSceneReader.Read(InsertedInBlock(
            [-1.25 * x, 0, 0, 1.25, 1, 1, 0, 0, 0, 1, 1, 1, 0, 0],
            Child(0x101, [x, 0, 0, x + 2, 2, 0], sign * Math.Sqrt(2)),
            Child(0x103, [x, 0, 0, x, 0, 1]),
            Child(0x104, [x + 2, 2, 0, x + 2, 2, 1])), Options);

        var sweep = Geometry(result, 0x101);
        Assert.Equal(SceneTopology.Lines, sweep.Topology);
        var segments = (sweep.Indices.Count > 0 ? sweep.Indices.Select(i => sweep.Vertices[i]) : sweep.Vertices).Chunk(2).ToArray();
        var start = Geometry(result, 0x103).Vertices[0];
        var end = Geometry(result, 0x104).Vertices[0];
        Assert.Equal(Vector3d.Zero, start);
        Assert.Equal(new Vector3d(distant ? 2 : 2.5, 2, 0), end);
        foreach (var join in new[] { start, end })
        {
            double gap = segments.Min(segment =>
            {
                var delta = segment[1] - segment[0];
                double t = Math.Clamp(Vector3d.Dot(join - segment[0], delta) / Vector3d.Dot(delta, delta), 0, 1);
                return (join - (segment[0] + t * delta)).Length;
            });
            Assert.InRange(gap, 0, 1e-12);
        }
        Assert.Equal(segmentCount, segments.Length);
        if (segmentCount == 2)
        {
            Assert.Contains(segments, s => s.Contains(start) && s.Contains(end));
            var top = sign > 0 ? new Vector3d(3.25, 3, 0) : new Vector3d(-1.25, -1, 0);
            var attached = sign > 0 ? end : start;
            Assert.Contains(segments, s => s.Contains(top) && s.Contains(attached));
        }
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "line-point-sweep-outline");
    }

    [Fact]
    public void UnsplittableSweep_IsDrawnAsOutlineAndDiagnosed()
    {
        // The top start rounds onto the base start, so neither triangulation can keep its winding.
        const double tail = 4503599627370496.0;
        var line = Line(0x101, [tail, 0, 0, tail + 1, 1, 0], 0.5, new(1, 0, 0));
        var result = DwgSceneReader.Read(new DwgDocument("outline.dwg", Header, [line]), Options);
        var geometry = Geometry(result, 0x101);
        Assert.Equal(SceneTopology.Lines, geometry.Topology);
        Assert.Equal([0, 1, 1, 2, 2, 3], geometry.Indices);
        var diagnostic = Assert.Single(result.Diagnostics, d => d.Code == "line-point-sweep-outline");
        Assert.Equal(SceneSeverity.Warning, diagnostic.Severity);
    }

    [Fact]
    public void SweptPoint_UnderLargeNegativeTranslation_KeepsShortThickness()
    {
        // The local point is 2^52 and the INSERT translates it back by -2^52. The swept end is
        // 2^52 + 0.49 before the translation, so it must be summed exactly rather than rounded to 2^52 first.
        const double tail = 4503599627370496.0;
        var point = new DwgEntity { Handle = 0x101, TypeCode = 0x1B, TypeName = "POINT", Kind = DwgEntityKind.Point,
            IsModelSpace = false, OwnerHandle = 0x50, Geometry = [0, 0, tail], LinePointThickness = 0.49, ColorIndex = 0 };
        var result = DwgSceneReader.Read(InsertedInBlock(point, [0, 0, -tail, 1, 1, 1, 0, 0, 0, 1, 1, 1, 0, 0]), Options);
        var geometry = Geometry(result, 0x101);
        Assert.Equal(SceneTopology.Lines, geometry.Topology);
        AssertVertices(geometry, [new(0, 0, 0), new(0, 0, 0.49)]);
    }

    [Fact]
    public void SweptPoint_NearTheFiniteLimit_ProducesAFiniteSegment()
    {
        var point = new DwgEntity { Handle = 0x101, TypeCode = 0x1B, TypeName = "POINT", Kind = DwgEntityKind.Point,
            IsModelSpace = true, Geometry = [0, 0, 1e308], LinePointThickness = 1e308 };
        var options = new DwgSceneOptions { ModelKey = "huge-point", LengthUnit = "mm", IncludePaperSpace = true };
        var result = DwgSceneReader.Read(new DwgDocument("huge-point.dwg", Header, [point]), options);
        var geometry = Geometry(result, 0x101);
        Assert.Equal(SceneTopology.Lines, geometry.Topology);
        Assert.Equal(2, geometry.Vertices.Count);
        // 1e308 mm and 2e308 mm are 1e305 m and 2e305 m; both endpoints are finite and must not be dropped.
        Assert.True(Math.Abs(geometry.Vertices[0].Z / 1e305 - 1) < 1e-12, $"base {geometry.Vertices[0]}");
        Assert.True(Math.Abs(geometry.Vertices[1].Z / 2e305 - 1) < 1e-12, $"top {geometry.Vertices[1]}");
        Assert.All(geometry.Vertices, v => Assert.True(double.IsFinite(v.X) && double.IsFinite(v.Y) && double.IsFinite(v.Z)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    [InlineData(2)]
    public void DistantLineParallelToItsNormal_ExtendsTheRoundedBaseEdge(double thickness)
    {
        // (1, 3, 0) is exactly the stored normal, so the sweep is a segment although the corners round.
        // At 2^52 the swept X coordinates can tie with the base ones while Y still extends.
        const double tail = 4503599627370496.0;
        var line = Line(0x101, [tail, 0, 0, tail + 1, 3, 0], thickness, new(1, 3, 0));
        var result = DwgSceneReader.Read(new DwgDocument("distant-normal.dwg", Header, [line]), Options);
        var geometry = Geometry(result, 0x101);
        Assert.Equal(SceneTopology.Lines, geometry.Topology);
        int[] expectedEdges = thickness > 0 ? [0, 1, 1, 2] : [0, 1, 3, 0];
        Assert.Equal(expectedEdges, geometry.Indices);
        Assert.Equal(new Vector3d(tail, 0, 0), geometry.Vertices[0]);
        Assert.Equal(new Vector3d(tail + 1, 3, 0), geometry.Vertices[1]);
        double x = thickness / Math.Sqrt(10), y = 3 * x;
        var (index, top) = thickness > 0
            ? (2, new Vector3d(tail + 1 + x, 3 + y, 0))
            : (3, new Vector3d(tail + x, y, 0));
        Assert.Equal(top.X, geometry.Vertices[index].X);
        Assert.Equal(top.Y, geometry.Vertices[index].Y, 12);
        Assert.Equal(0, geometry.Vertices[index].Z);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void ThickLineAndPoint_StayJoinedToPlainGeometryUnderARoundingInsert(double side)
    {
        // 1.25 * (2^52 + 1) is not representable, so the placement shared by all entities rounds before the
        // translation and differs from the exact value. Thickness must not move the base away from it.
        const double tail = 4503599627370496.0;
        double join = side * (tail + 1);
        DwgEntity Child(ulong handle, DwgEntityKind kind, double[] geometry, double thickness, DwgPoint3D? normal = null) => new()
        {
            Handle = handle, TypeCode = kind == DwgEntityKind.Line ? (ushort)0x13 : (ushort)0x1B,
            TypeName = kind == DwgEntityKind.Line ? "LINE" : "POINT", Kind = kind, IsModelSpace = false,
            OwnerHandle = 0x50, Geometry = geometry, LinePointThickness = thickness, LinePointExtrusion = normal, ColorIndex = 0,
        };
        var result = DwgSceneReader.Read(InsertedInBlock(
            [-side * 1.25 * tail, 0, 0, 1.25, 1, 1, 0, 0, 0, 1, 1, 1, 0, 0],
            Child(0x101, DwgEntityKind.Line, [side * (tail - 3), 0, 0, join, 0, 0], 2),
            Child(0x103, DwgEntityKind.Line, [join, 0, 0, join, 5, 0], 0),
            Child(0x104, DwgEntityKind.Point, [join, 0, 0], 2),
            Child(0x105, DwgEntityKind.Point, [join, 0, 0], 0),
            Child(0x106, DwgEntityKind.Point, [join, 0, 0], 2, new(1, 0, 0))), Options);

        var shared = Geometry(result, 0x103).Vertices[0];
        var thickLine = Geometry(result, 0x101).Vertices;
        var thickPoint = Geometry(result, 0x104).Vertices;
        Assert.Equal(shared, Geometry(result, 0x105).Vertices[0]);
        Assert.Equal(shared, thickLine[1]);
        Assert.Equal(shared, thickPoint[0]);
        // The sweep still runs along the thickness direction from the shared base.
        AssertVertices(Geometry(result, 0x101),
            [thickLine[0], shared, shared + new Vector3d(0, 0, 2), thickLine[0] + new Vector3d(0, 0, 2)]);
        AssertVertices(Geometry(result, 0x104), [shared, shared + new Vector3d(0, 0, 2)]);
        // A sweep along the rounded axis keeps its length from the shared base.
        AssertVertices(Geometry(result, 0x106), [shared, shared + new Vector3d(2.5, 0, 0)]);
    }

    [Fact]
    public void SweptPoint_WhosePlacementOverflowsBeforeTheUnitScale_IsStillDrawn()
    {
        // 1e308 mm doubled by the INSERT overflows before it is converted to metres; the result is finite.
        var point = new DwgEntity { Handle = 0x101, TypeCode = 0x1B, TypeName = "POINT", Kind = DwgEntityKind.Point,
            IsModelSpace = false, OwnerHandle = 0x50, Geometry = [0, 0, 1e308], LinePointThickness = 1e307, ColorIndex = 0 };
        var options = new DwgSceneOptions { ModelKey = "overflow", LengthUnit = "mm", IncludePaperSpace = true };
        var result = DwgSceneReader.Read(InsertedInBlock(point, [0, 0, 0, 1, 1, 2, 0, 0, 0, 1, 1, 1, 0, 0]), options);
        var geometry = Geometry(result, 0x101);
        Assert.Equal(SceneTopology.Lines, geometry.Topology);
        Assert.Equal(2, geometry.Vertices.Count);
        Assert.True(Math.Abs(geometry.Vertices[0].Z / 2e305 - 1) < 1e-12, $"base {geometry.Vertices[0]}");
        Assert.True(Math.Abs(geometry.Vertices[1].Z / 2.2e305 - 1) < 1e-12, $"top {geometry.Vertices[1]}");
    }

    [Theory]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NaN)]
    public void NonFiniteInsert_ReportsThickGeometryInsteadOfPlacingIt(double scaleX)
    {
        var point = new DwgEntity { Handle = 0x101, TypeCode = 0x1B, TypeName = "POINT", Kind = DwgEntityKind.Point,
            IsModelSpace = false, OwnerHandle = 0x50, Geometry = [1, 2, 3], LinePointThickness = 2, ColorIndex = 0 };
        var result = DwgSceneReader.Read(InsertedInBlock(point, [0, 0, 0, scaleX, 1, 1, 0, 0, 0, 1, 1, 1, 0, 0]), Options);
        Assert.Equal(0, result.ElementsWithGeometry);
        Assert.Contains(result.Diagnostics, d => d.Code == "non-finite-geometry");
    }

    [Fact]
    public void TinyNormalComponent_IsKeptUntilTheInsertScalesIt()
    {
        // Normalizing the stored normal alone would drop its X component below the smallest binary64.
        var line = new DwgEntity { Handle = 0x101, TypeCode = 0x13, TypeName = "LINE", Kind = DwgEntityKind.Line,
            IsModelSpace = false, OwnerHandle = 0x50, Geometry = [0, 0, 0, 0, 1, 0], LinePointThickness = 1e308,
            LinePointExtrusion = new(1e-100, 0, 1e308), ColorIndex = 0 };
        var point = new DwgEntity { Handle = 0x103, TypeCode = 0x1B, TypeName = "POINT", Kind = DwgEntityKind.Point,
            IsModelSpace = false, OwnerHandle = 0x50, Geometry = [0, 0, 0], LinePointThickness = 1e308,
            LinePointExtrusion = new(1e-100, 0, 1e308), ColorIndex = 0 };
        var result = DwgSceneReader.Read(InsertedInBlock(
            [0, 0, 0, 1e100, 1, 1e-308, 0, 0, 0, 1, 1, 1, 0, 0], line, point), Options);

        AssertVertices(Geometry(result, 0x103), [new(0, 0, 0), new(1, 0, 1)]);
        var surface = Geometry(result, 0x101);
        Assert.Equal(SceneTopology.Triangles, surface.Topology);
        AssertVertices(surface, [new(0, 0, 0), new(0, 1, 0), new(1, 1, 1), new(1, 0, 1)]);
    }

    [Fact]
    public void LineWithOverflowingEndpointDifference_KeepsItsRectangle()
    {
        // The difference of the endpoints overflows binary64, but the placed rectangle is finite.
        var line = Line(0x101, [-1e308, 0, 0, 1e308, 0, 0], 1);
        var options = new DwgSceneOptions { ModelKey = "wide-line", LengthUnit = "mm", IncludePaperSpace = true };
        var result = DwgSceneReader.Read(new DwgDocument("wide-line.dwg", Header, [line]), options);
        var geometry = Geometry(result, 0x101);
        Assert.Equal(SceneTopology.Triangles, geometry.Topology);
        Assert.Equal([0, 1, 2, 0, 2, 3], geometry.Indices);
        var v = geometry.Vertices;
        Assert.True(Math.Abs(v[0].X / -1e305 - 1) < 1e-12, $"base start {v[0]}");
        Assert.True(Math.Abs(v[1].X / 1e305 - 1) < 1e-12, $"base end {v[1]}");
        Assert.True(Math.Abs(v[2].Z / 0.001 - 1) < 1e-12, $"top end {v[2]}");
        Assert.True(Math.Abs(v[3].Z / 0.001 - 1) < 1e-12, $"top start {v[3]}");
    }

    [Fact]
    public void EdgeOnSweeps_KeepTheirCentrelineOrAnchorOnTheSameElement()
    {
        // Default +Z extrusion: the sweep is vertical, so a top view sees it flat. The second geometry keeps it visible.
        var line = Line(0x101, [1, 2, 3, 4, 6, 8], 2);
        var point = new DwgEntity { Handle = 0x102, TypeCode = 0x1B, TypeName = "POINT", Kind = DwgEntityKind.Point,
            IsModelSpace = true, OwnerHandle = 0x1F, Geometry = [3, 4, 5], LinePointThickness = -2 };
        var result = DwgSceneReader.Read(new DwgDocument("edge-on.dwg", Header, [line, point]), Options);

        var lineParts = Geometries(result, 0x101);
        Assert.Equal([SceneTopology.Triangles, SceneTopology.Lines], lineParts.Select(g => g.Topology));
        Assert.Equal(lineParts[0].Vertices, lineParts[1].Vertices);
        Assert.Equal(8, lineParts[1].Indices.Count);

        var pointParts = Geometries(result, 0x102);
        Assert.Equal([SceneTopology.Lines, SceneTopology.Points], pointParts.Select(g => g.Topology));
        AssertVertices(pointParts[1], [new(3, 4, 5)]);
        // Each element's sweep and second geometry share one colour.
        Assert.All(result.Document.Instances.GroupBy(i => i.ElementId), g => Assert.Single(g.Select(i => i.Color).Distinct()));
    }

    [Theory]
    // Top view along the extrusion: the sweep has no length on the sheet. Side view: it is a segment.
    [InlineData(0, 0, 1, 0, 2, true, false)]
    [InlineData(0, -1, 0, 0, 2, false, true)]
    // Anchor on the top or bottom edge: an outward sweep keeps the mark, an inward one is drawn.
    [InlineData(0, -1, 0, 3, 2, true, false)]
    [InlineData(0, -1, 0, -3, -2, true, false)]
    [InlineData(0, -1, 0, 3, -2, false, true)]
    [InlineData(0, -1, 0, -3, 2, false, true)]
    // Anchor just inside the edge: only a sliver of the outward sweep is left.
    [InlineData(0, -1, 0, 3 - 1e-12, 2, true, false)]
    public void SweptPoint_ShowsItsMarkWhereTheSegmentDoesNotShow(
        double dx, double dy, double dz, double z, double thickness, bool expectMark, bool expectLine)
    {
        var point = new DwgEntity { Handle = 0x101, TypeCode = 0x1B, TypeName = "POINT", Kind = DwgEntityKind.Point,
            IsModelSpace = true, OwnerHandle = 0x1F, Geometry = [0, 0, z], LinePointThickness = thickness };

        var (marks, longestLine) = SheetContent(point, new(dx, dy, dz));

        // In the side view the sheet Y axis is the model Z axis; the top view case has z = 0.
        var anchor = new Vector3d(10, 5 + z, 0);
        Assert.Equal(expectMark, marks.Any(v => (v - anchor).Length < 1e-9));
        Assert.Equal(expectLine, longestLine > 1e-6);
    }

    [Fact]
    public void SweptPoint_SeenAlongAVeryLongSweep_ShowsItsMark()
    {
        // The projection leaves a rounding residue far longer than any window tolerance.
        var point = new DwgEntity { Handle = 0x101, TypeCode = 0x1B, TypeName = "POINT", Kind = DwgEntityKind.Point,
            IsModelSpace = true, OwnerHandle = 0x1F, Geometry = [0, 0, 0], LinePointThickness = 1e12,
            LinePointExtrusion = new(0.3, 0.7, 0.2) };

        var (marks, _) = SheetContent(point, new(0.3, 0.7, 0.2));

        Assert.Contains(marks, v => (v - new Vector3d(10, 5, 0)).Length < 1e-9);
    }

    // The points and the longest line of a 6 by 6 viewport centred at (10, 5) on a paper sheet.
    private static (Vector3d[] Marks, double LongestLine) SheetContent(DwgEntity point, DwgPoint3D viewDirection)
    {
        var viewport = new DwgEntity { Handle = 0x102, TypeCode = 0x22, TypeName = "VIEWPORT", Kind = DwgEntityKind.Viewport,
            OwnerHandle = 0x20, Viewport = new() { Center = new(10, 5, 0), Width = 6, Height = 6,
                ViewDirection = viewDirection, ViewTarget = new(0, 0, 0), ViewCenter = new(0, 0), ViewHeight = 6 } };
        var document = new DwgDocument("sweep-mark.dwg", Header, [point, viewport], blocks:
        [
            new() { Handle = 0x1F, Name = "*Model_Space", LayoutHandle = 0x200, OwnedEntityHandles = [0x101] },
            new() { Handle = 0x20, Name = "*Paper_Space", LayoutHandle = 0x201, OwnedEntityHandles = [0x102] },
        ], layouts:
        [
            new() { Handle = 0x200, Name = "Model", BlockHeaderHandle = 0x1F, IsModelSpace = true },
            new() { Handle = 0x201, Name = "Side", BlockHeaderHandle = 0x20, ViewportHandles = [0x102] },
        ]);
        var result = DwgSceneReader.Read(document, Options);

        var elements = result.Document.Elements.Where(e => e.TypeName == "VIEWPORT_CONTENT").Select(e => e.Id).ToHashSet();
        var ids = result.Document.Instances.Where(i => elements.Contains(i.ElementId)).Select(i => i.GeometryId).ToHashSet();
        var sheet = result.Document.Geometries.Where(g => ids.Contains(g.Id)).ToArray();
        var longestLine = sheet.Where(g => g.Topology == SceneTopology.Lines)
            .SelectMany(g => Enumerable.Range(0, g.Vertices.Count / 2).Select(i => (g.Vertices[2 * i + 1] - g.Vertices[2 * i]).Length))
            .DefaultIfEmpty()
            .Max();
        return (sheet.Where(g => g.Topology == SceneTopology.Points).SelectMany(g => g.Vertices).ToArray(), longestLine);
    }

    private static DwgDocument InsertedInBlock(DwgEntity child, double[] insertGeometry) =>
        InsertedInBlock(insertGeometry, child);

    private static DwgDocument InsertedInBlock(double[] insertGeometry, params DwgEntity[] children) => new(
        "block.dwg", Header, [.. children, new DwgEntity { Handle = 0x102, TypeCode = 0x07, TypeName = "INSERT", Kind = DwgEntityKind.Insert,
            OwnerHandle = 0x1F, IsModelSpace = true, BlockHeaderHandle = 0x50, Geometry = insertGeometry, ColorIndex = 1 }],
        blocks:
        [
            new() { Handle = 0x1F, Name = "*Model_Space", OwnedEntityHandles = [0x102] },
            new() { Handle = 0x50, Name = "Thick", OwnedEntityHandles = [.. children.Select(c => c.Handle)] },
        ]);

    private static DwgEntity Line(ulong handle, double[] geometry, double thickness, DwgPoint3D? normal = null) => new()
    {
        Handle = handle, TypeCode = 0x13, TypeName = "LINE", Kind = DwgEntityKind.Line,
        Geometry = geometry, LinePointThickness = thickness, LinePointExtrusion = normal, IsModelSpace = true,
    };

    private static SceneGeometry Geometry(DwgSceneResult result, ulong handle) => Geometries(result, handle)[0];

    // The first geometry is the swept or main one; any second geometry is the centreline or anchor on the same element.
    private static SceneGeometry[] Geometries(DwgSceneResult result, ulong handle)
    {
        var element = Assert.Single(result.Document.Elements, e => e.SourceId == handle.ToString("X", System.Globalization.CultureInfo.InvariantCulture));
        var ids = result.Document.Instances.Where(i => i.ElementId == element.Id).Select(i => i.GeometryId).ToHashSet();
        return result.Document.Geometries.Where(g => ids.Contains(g.Id)).ToArray();
    }

    private static void AssertVertices(SceneGeometry geometry, Vector3d[] expected)
    {
        Assert.Equal(expected.Length, geometry.Vertices.Count);
        for (int i = 0; i < expected.Length; i++)
            Assert.True((geometry.Vertices[i] - expected[i]).Length < 1e-9, $"Vertex {i}: {geometry.Vertices[i]} != {expected[i]}");
    }
}
