using DwgIO.Model;
using DwgIO.Scene;
using IOScene;
using Xunit;
using Vector3d = IOScene.Vector3d;

namespace DwgIO.Tests;

public class DwgSceneReaderTests
{
    private static DwgDocument CreateDocument(params DwgEntity[] entities) => CreateDocument(entities, []);

    private static DwgDocument CreateDocument(DwgEntity[] entities, string[] diagnostics, DwgBlockInfo[]? blocks = null) =>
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
            entities,
            diagnostics: diagnostics, blocks: blocks);

    private static DwgEntity Entity(ulong handle, DwgEntityKind kind, string typeName, double[] geometry, int colorIndex = 256) =>
        new()
        {
            Handle = handle,
            TypeCode = 0x13,
            TypeName = typeName,
            Kind = kind,
            Geometry = geometry,
            ColorIndex = colorIndex,
        };

    [Theory]
    [InlineData(false, "0", 256, 255, 0, 0)]
    [InlineData(true, "0", 256, 255, 0, 0)]
    [InlineData(false, "0", 0, 255, 0, 255)]
    [InlineData(true, "0", 0, 255, 0, 255)]
    [InlineData(false, "Labels", 256, 0, 255, 0)]
    [InlineData(true, "0", 2, 255, 255, 0)]
    public void Read_UnstructuredOwnedAttributesResolveInsertionColors(
        bool hideInvisible, string layer, int color, byte red, byte green, byte blue)
    {
        var insert = new DwgEntity
        {
            Handle = 1, Kind = DwgEntityKind.Insert, TypeName = "INSERT", TypeCode = 0x07,
            IsModelSpace = true, ColorIndex = 6, LayerName = "Placement", LayerColorIndex = 1,
        };
        var attribute = new DwgEntity
        {
            Handle = 2, Kind = DwgEntityKind.Attrib, TypeName = "ATTRIB", TypeCode = 0x02,
            OwnerHandle = insert.Handle, IsModelSpace = false, ColorIndex = color,
            LayerName = layer, LayerColorIndex = 3, Text = "Label", Geometry = [2, 3, 4, 1, 0],
        };
        var result = DwgSceneReader.Read(CreateDocument(insert, attribute), new DwgSceneOptions
        {
            ModelKey = "unstructured", HideInvisibleLayers = hideInvisible, HideInvisibleEntities = hideInvisible,
        });
        var annotation = Assert.Single(result.Annotations);
        Assert.Equal(new RgbaColor(red, green, blue), annotation.Color);
        Assert.Equal(new Vector3d(2, 3, 4), annotation.Position);
        Assert.Equal("2", Assert.Single(result.Document.Elements, e => e.Id == annotation.ElementId).SourceId);
    }

    [Theory]
    [InlineData(false, null, 256, null)]
    [InlineData(true, null, 256, null)]
    [InlineData(false, 1, 256, 0xFF0000)]
    [InlineData(true, null, 2, 0xFFFF00)]
    public void Read_FlatAttributeLayerMatchesStructuredOwner(
        bool hideInvisible, int? insertionLayerColor, int attributeColor, int? expectedRgb)
    {
        var insert = new DwgEntity
        {
            Handle = 1, Kind = DwgEntityKind.Insert, TypeName = "INSERT", TypeCode = 0x07,
            IsModelSpace = true, OwnerHandle = 10, ColorIndex = 6,
            LayerName = "Placement", LayerColorIndex = insertionLayerColor,
        };
        var attribute = new DwgEntity
        {
            Handle = 2, Kind = DwgEntityKind.Attrib, TypeName = "ATTRIB", TypeCode = 0x02,
            OwnerHandle = 1, ColorIndex = attributeColor, LayerName = "0", LayerColorIndex = 3,
            Text = "Label", Geometry = [2, 3, 4, 1, 0],
        };
        var options = new DwgSceneOptions
        {
            ModelKey = "layer", HideInvisibleLayers = hideInvisible, HideInvisibleEntities = hideInvisible,
        };
        var flat = DwgSceneReader.Read(CreateDocument(insert, attribute), options);
        var structured = DwgSceneReader.Read(CreateDocument([insert, attribute], [],
            [new() { Handle = 10, Name = "*Model_Space", OwnedEntityHandles = [1] }]), options);
        RgbaColor? expected = expectedRgb is int rgb
            ? new((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb) : null;
        Assert.Equal(expected, Assert.Single(structured.Annotations).Color);
        Assert.Equal(expected, Assert.Single(flat.Annotations).Color);
        Assert.Equal(new Vector3d(2, 3, 4), Assert.Single(flat.Annotations).Position);
    }

    [Fact]
    public void Read_FlatOwnerLookupAllocatesByReferencedHandlesRatherThanEntityCount()
    {
        // Excluded paper-space lines exercise the lookup without unrelated mesh allocations.
        var entities = new DwgEntity[100_002];
        entities[0] = new()
        {
            Handle = 1, Kind = DwgEntityKind.Insert, TypeName = "INSERT", TypeCode = 0x07,
            IsModelSpace = true, ColorIndex = 1,
        };
        double[] geometry = [0, 0, 0, 1, 0, 0];
        for (int i = 2; i < entities.Length; i++)
            entities[i] = new()
            {
                Handle = (ulong)(i + 1), Kind = DwgEntityKind.Line, TypeName = "LINE", TypeCode = 0x13,
                IsModelSpace = false, Geometry = geometry,
            };
        DwgDocument Drawing(ulong? owner, int entityCount)
        {
            entities[1] = new()
            {
                Handle = 2, Kind = DwgEntityKind.Attrib, TypeName = "ATTRIB", TypeCode = 0x02,
                OwnerHandle = owner, IsModelSpace = true, ColorIndex = 0, Text = "Label",
                Geometry = [2, 3, 4, 1, 0],
            };
            return CreateDocument([.. entities.AsSpan(0, entityCount)]);
        }
        var linked = Drawing(1, entities.Length);
        var control = Drawing(null, entities.Length);
        var small = Drawing(1, 2);
        var options = new DwgSceneOptions { ModelKey = "lookup", IncludePaperSpace = false };
        _ = DwgSceneReader.Read(linked, options);
        _ = DwgSceneReader.Read(control, options);
        _ = DwgSceneReader.Read(small, options);

        long start = GC.GetAllocatedBytesForCurrentThread();
        var result = DwgSceneReader.Read(linked, options);
        long linkedBytes = GC.GetAllocatedBytesForCurrentThread() - start;
        start = GC.GetAllocatedBytesForCurrentThread();
        var unlinked = DwgSceneReader.Read(control, options);
        long controlBytes = GC.GetAllocatedBytesForCurrentThread() - start;
        start = GC.GetAllocatedBytesForCurrentThread();
        var smallResult = DwgSceneReader.Read(small, options);
        long smallBytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.Equal(new RgbaColor(255, 0, 0), Assert.Single(result.Annotations).Color);
        Assert.Null(Assert.Single(unlinked.Annotations).Color);
        Assert.Empty(result.Document.Instances);
        Assert.Equal(Assert.Single(result.Annotations), Assert.Single(smallResult.Annotations));
        Assert.Empty(smallResult.Document.Instances);
        Assert.True(linkedBytes - smallBytes < 64 * 1024,
            $"Excluded entities add {linkedBytes - smallBytes:N0} allocation bytes.");
        Assert.True(linkedBytes - controlBytes < 64 * 1024,
            $"One attribute owner adds {linkedBytes - controlBytes:N0} allocation bytes.");
    }

    [Fact]
    public void SceneAdapterDependsOnlyOnEngineAndIoScene()
    {
        var adapter = typeof(DwgSceneReader).Assembly;
        Assert.Equal("DwgIO.Scene.Adapter", adapter.GetName().Name);
        var references = adapter.GetReferencedAssemblies().Select(a => a.Name).ToArray();
        Assert.Contains("DwgIO", references);
        Assert.Contains("IOScene", references);
        Assert.DoesNotContain(references, name => name is "IOScene.Formats" or "IOViewer");
    }

    [Fact]
    public void Read_FromStream_ProducesSameSceneAsPath()
    {
        string path = TestFiles.PublicDrawing("primitives-ac1032.dwg");
        var fromPath = DwgSceneReader.Read(path, new DwgSceneOptions { ModelKey = "fixture", LengthUnit = "mm" });

        using var stream = File.OpenRead(path);
        var fromStream = DwgSceneReader.Read(stream, "fixture.dwg", new DwgSceneOptions { ModelKey = "fixture", LengthUnit = "mm" });

        Assert.True(stream.CanRead);
        Assert.Equal(fromPath.ElementCount, fromStream.ElementCount);
        Assert.Equal(fromPath.ElementsWithGeometry, fromStream.ElementsWithGeometry);
        Assert.Null(fromStream.Document.Models[0].Path);
        fromPath.Document.Models[0].Path = null;
        Assert.Equal(SceneJson.Write(fromPath.Document), SceneJson.Write(fromStream.Document));
    }

    [Fact]
    public void Read_ForwardsProgressUpdates()
    {
        string path = TestFiles.PublicDrawing("primitives-ac1032.dwg");
        var phases = new List<string>();
        var progress = new SyncProgress<DwgReadProgress>(p => phases.Add(p.Phase));

        DwgSceneReader.Read(path, new DwgSceneOptions { ReadProgress = progress });

        Assert.Contains("header", phases);
        Assert.Contains("complete", phases);
    }

    private sealed class SyncProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }

    [Fact]
    public void Read_ConvertsLineAndPointToSceneGeometries()
    {
        var document = CreateDocument(
            Entity(0x2A, DwgEntityKind.Line, "LINE", [1.0, 2.0, 3.0, 4.0, 5.0, 6.0]),
            Entity(0x2B, DwgEntityKind.Point, "POINT", [7.0, 8.0, 9.0]));

        var result = DwgSceneReader.Read(document, new DwgSceneOptions { ModelKey = "synthetic" });

        var scene = result.Document;
        var model = Assert.Single(scene.Models);
        Assert.Equal("synthetic", model.Key);
        Assert.Equal("dwg", model.SourceFormat);
        Assert.Equal("m", model.SourceLengthUnit);
        Assert.Equal(2, result.ElementCount);
        Assert.Equal(2, result.ElementsWithGeometry);

        var line = scene.Elements[0];
        Assert.Equal("2A", line.SourceId);
        Assert.Equal("LINE 2A", line.Name);
        Assert.Equal("LINE", line.Category);
        Assert.Equal(SceneNodeKind.Element, line.Kind);

        var lineInstance = Assert.Single(scene.Instances, i => i.ElementId == line.Id);
        var lineGeometry = scene.Geometries.Single(g => g.Id == lineInstance.GeometryId);
        Assert.Equal(SceneTopology.Lines, lineGeometry.Topology);
        Assert.Equal(2, lineGeometry.Vertices.Count);
        Assert.Equal(new Vector3d(1.0, 2.0, 3.0), lineGeometry.Vertices[0]);
        Assert.Equal(new Vector3d(4.0, 5.0, 6.0), lineGeometry.Vertices[1]);

        var point = scene.Elements[1];
        var pointInstance = Assert.Single(scene.Instances, i => i.ElementId == point.Id);
        var pointGeometry = scene.Geometries.Single(g => g.Id == pointInstance.GeometryId);
        Assert.Equal(SceneTopology.Points, pointGeometry.Topology);
        Assert.Equal(new Vector3d(7.0, 8.0, 9.0), Assert.Single(pointGeometry.Vertices));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Read_TriangularSolidAndFace_EmitExpectedTopology(int index)
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("triangular-faces-ac1032.dwg"));
        var faces = document.Entities.Where(e => e.Kind is DwgEntityKind.Solid or DwgEntityKind.Face3d)
            .OrderBy(e => e.Handle).ToArray();
        Assert.Equal(4, faces.Length);
        Assert.Equal(DwgEntityKind.Solid, faces[0].Kind);
        Assert.Equal(DwgEntityKind.Face3d, faces[1].Kind);
        Assert.Equal(DwgEntityKind.Solid, faces[2].Kind);
        Assert.Equal(DwgEntityKind.Face3d, faces[3].Kind);

        // The triangular records repeat the third corner in the fourth slot.
        foreach (var face in faces.Take(2))
        {
            var corners = Assert.IsType<double[]>(face.Geometry);
            Assert.Equal(corners[6..9], corners[9..12]);
        }

        var scene = DwgSceneReader.Read(document, new DwgSceneOptions { ModelKey = "triangular-faces", LengthUnit = "m" }).Document;
        Vector3d[][] expected =
        [
            [new(-1, 1.4, 5.2), new(-4, 1.4, 5.2), new(-1, -1.8, 7.6)],
            [new(10, 0, 2), new(13, 0, 2), new(10, 0, 6)],
            [new(20, 0, 0), new(23, 0, 0), new(23, 4, 0), new(20, 4, 0)],
            [new(30, 0, 2), new(33, 0, 2), new(33, 4, 2), new(30, 4, 2)],
        ];
        var element = Assert.Single(scene.Elements, e => e.SourceId == faces[index].Handle.ToString("X", System.Globalization.CultureInfo.InvariantCulture));
        var instance = Assert.Single(scene.Instances, j => j.ElementId == element.Id);
        var geometry = Assert.Single(scene.Geometries, g => g.Id == instance.GeometryId);
        Assert.Equal(SceneTopology.Triangles, geometry.Topology);
        Assert.Equal(expected[index].Length, geometry.Vertices.Count);
        for (int j = 0; j < expected[index].Length; j++)
            Assert.True((expected[index][j] - geometry.Vertices[j]).Length < 1e-9);
        int[] expectedIndices = index < 2 ? [0, 1, 2] : [0, 1, 2, 0, 2, 3];
        Assert.Equal(expectedIndices, geometry.Indices);
    }

    [Theory]
    [InlineData(16, 6)]
    [InlineData(17, 9)]
    [InlineData(48, 8)]
    [InlineData(49, 12)]
    public void Read_PolygonMeshDrawsStoredGridWithIndependentClosure(int flags, int faceCount)
    {
        var points = new DwgPoint3D[12];
        for (int m = 0; m < 3; m++)
        {
            double major = m * (2 * Math.PI / 3);
            for (int n = 0; n < 4; n++)
            {
                double minor = n * (Math.PI / 2);
                double radius = 5 + Math.Cos(minor) * (1 + m * 0.1);
                points[m * 4 + n] = new(1000 * radius * Math.Cos(major), 1000 * radius * Math.Sin(major),
                    1000 * Math.Sin(minor) * (1 + m * 0.1));
            }
        }
        var mesh = Polygon(points, flags, 3, 4);
        var result = DwgSceneReader.Read(CreateDocument(mesh), new DwgSceneOptions { ModelKey = "grid", LengthUnit = "mm" });
        var geometry = Assert.Single(result.Document.Geometries);
        Assert.Equal(SceneTopology.Triangles, geometry.Topology);
        Assert.Equal(12, geometry.Vertices.Count);
        Assert.Equal(faceCount * 6, geometry.Indices.Count);
        Assert.Equal("52", Assert.Single(result.Document.Elements).SourceId);
        Assert.Equal(new RgbaColor(255, 0, 0), Assert.Single(result.Document.Instances).Color);

        // Map every triangle back to its stored grid vertex. Adjacent cells share
        // corners even when one or both dimensions wrap.
        int[] source = geometry.Vertices.Select(p => Array.FindIndex(points,
            q => (new Vector3d(q.X, q.Y, q.Z) * 0.001 - p).Length < 1e-9)).ToArray();
        Assert.Equal(Enumerable.Range(0, 12), source.Order());
        int cell = 0;
        for (int m = 0; m < ((flags & 1) != 0 ? 3 : 2); m++)
        for (int n = 0; n < ((flags & 32) != 0 ? 4 : 3); n++)
        {
            int a = m * 4 + n, b = ((m + 1) % 3) * 4 + n;
            int c = ((m + 1) % 3) * 4 + ((n + 1) % 4), d = m * 4 + ((n + 1) % 4);
            int[] actual = geometry.Indices.Skip(cell++ * 6).Take(6).Select(i => source[i]).ToArray();
            Assert.True(actual.SequenceEqual([a, b, c, a, c, d]) || actual.SequenceEqual([a, b, d, b, c, d]));
        }
    }

    [Theory]
    [InlineData("m")]
    [InlineData("mm")]
    public void Read_PolygonMeshDrawsCoincidentApexAsTrianglesWithoutDroppingLowerBand(string unit)
    {
        // Two square rings and four distinct vertex records at the same apex, closed in N.
        double[] x = [2, 0, -2, 0], y = [0, 2, 0, -2];
        var points = new DwgPoint3D[12];
        for (int n = 0; n < 4; n++)
        {
            points[n] = new(x[n], y[n], 0);
            points[4 + n] = new(x[n] / 2, y[n] / 2, 1);
            points[8 + n] = new(0, 0, 2);
        }

        var geometry = Assert.Single(DwgSceneReader.Read(CreateDocument(Polygon(points, 48, 3, 4)),
            new DwgSceneOptions { ModelKey = "apex", LengthUnit = unit }).Document.Geometries);
        Assert.Equal(SceneTopology.Triangles, geometry.Topology);
        Assert.Equal(12, geometry.Vertices.Count);
        Assert.Equal(36, geometry.Indices.Count);
        Assert.Equal(12, geometry.Indices.Distinct().Count());

        double scale = unit == "mm" ? .001 : 1;
        var apex = new Vector3d(0, 0, 2 * scale);
        Assert.Equal(4, geometry.Vertices.Count(p => p == apex));
        int tip = 0, lower = 0;
        for (int i = 0; i < geometry.Indices.Count; i += 3)
        {
            Vector3d a = geometry.Vertices[geometry.Indices[i]];
            Vector3d b = geometry.Vertices[geometry.Indices[i + 1]];
            Vector3d c = geometry.Vertices[geometry.Indices[i + 2]];
            Assert.True(Vector3d.Cross(b - a, c - a).Length > 0);
            Vector3d[] corners = [a, b, c];
            int apexCount = corners.Count(p => p == apex);
            if (apexCount == 1)
            {
                // Each pole cell contributes one triangle from the second ring to the apex.
                Vector3d[] others = [.. corners.Where(p => p != apex)];
                Assert.All(others, p => Assert.Equal(scale, p.Z));
                Assert.NotEqual(others[0], others[1]);
                tip++;
            }
            else
            {
                // The lower band keeps both triangles of every quad between the two rings.
                Assert.Equal(0, apexCount);
                Assert.Contains(corners, p => p.Z == 0);
                Assert.Contains(corners, p => p.Z == scale);
                lower++;
            }
        }

        Assert.Equal(4, tip);
        Assert.Equal(8, lower);
    }

    [Theory]
    [InlineData("m")]
    [InlineData("mm")]
    public void Read_PolygonMeshSkipsRepeatedSeamCellBesideValidCells(string unit)
    {
        // Two closed rings store the first column twice; the wrapping cell spans only a line.
        double[] x = [0, 4, 4, 0, 0], y = [0, 0, 4, 4, 0];
        var points = new DwgPoint3D[10];
        for (int n = 0; n < 5; n++)
        {
            points[n] = new(x[n], y[n], 0);
            points[5 + n] = new(1 + x[n] / 2, 1 + y[n] / 2, 1);
        }

        var geometry = Assert.Single(DwgSceneReader.Read(CreateDocument(Polygon(points, 48, 2, 5)),
            new DwgSceneOptions { ModelKey = "seam", LengthUnit = unit }).Document.Geometries);
        Assert.Equal(SceneTopology.Triangles, geometry.Topology);
        Assert.Equal(10, geometry.Vertices.Count);
        Assert.Equal(24, geometry.Indices.Count);
        for (int i = 0; i < geometry.Indices.Count; i += 3)
        {
            Vector3d a = geometry.Vertices[geometry.Indices[i]];
            Vector3d b = geometry.Vertices[geometry.Indices[i + 1]];
            Vector3d c = geometry.Vertices[geometry.Indices[i + 2]];
            Assert.True(Vector3d.Cross(b - a, c - a).Length > 0);
        }
    }

    [Theory]
    [InlineData(1, 2, 3)] // every point on one line
    [InlineData(0, 0, 0)] // every point in one place
    public void Read_PolygonMeshWithOnlyCollapsedCellsHasNoGeometry(double x1, double x2, double x3)
    {
        var points = new DwgPoint3D[] { new(0, 0, 0), new(x1, 0, 0), new(x2, 0, 0), new(x3, 0, 0) };
        var result = DwgSceneReader.Read(CreateDocument(Polygon(points, 16, 2, 2)),
            new DwgSceneOptions { ModelKey = "flat-grid", LengthUnit = "m" });
        Assert.Equal("52", Assert.Single(result.Document.Elements).SourceId);
        Assert.Empty(result.Document.Geometries);
        Assert.Empty(result.Document.Instances);
        Assert.Equal(0, result.ElementsWithGeometry);
        Assert.Equal(1, result.EntitiesWithoutGeometry);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(32)]
    public void Read_PolygonMeshDeduplicatesClosedTwoRowGridWithoutReversedSurface(int closure)
    {
        // Warped patch: a reversed duplicate would triangulate the opposite diagonal and close a tetrahedron.
        var points = new DwgPoint3D[] { new(0, 0, 0), new(0, 1, 0), new(1, 0, 0), new(1, 1, 1) };
        var open = Assert.Single(DwgSceneReader.Read(CreateDocument(Polygon(points, 16, 2, 2)),
            new DwgSceneOptions { ModelKey = "patch", LengthUnit = "m" }).Document.Geometries);
        Assert.NotEqual(0, Vector3d.Dot(Vector3d.Cross(open.Vertices[1] - open.Vertices[0],
            open.Vertices[2] - open.Vertices[0]), open.Vertices[3] - open.Vertices[0]));

        var closed = Assert.Single(DwgSceneReader.Read(CreateDocument(Polygon(points, 16 | closure, 2, 2)),
            new DwgSceneOptions { ModelKey = "patch", LengthUnit = "m" }).Document.Geometries);
        Assert.Equal(SceneTopology.Triangles, closed.Topology);
        Assert.Equal(open.Vertices, closed.Vertices);
        Assert.Equal(open.Indices, closed.Indices);
        Assert.Equal(6, closed.Indices.Count);
    }

    [Theory]
    [InlineData(20, 0, 2, 2, 64, 4)] // smooth flag
    [InlineData(16, 6, 2, 2, 64, 4)] // fitted curve type
    [InlineData(16, 0, 2, 2, 72, 4)] // surface point role
    [InlineData(16, 0, 2, 3, 64, 4)] // incomplete grid
    [InlineData(16, 0, 1, 4, 64, 4)] // no cells
    [InlineData(16, 0, 2, 2, 64, 3)] // incomplete roles
    public void Read_PolygonMeshDoesNotInferSurfaceFromUnconfirmedGrid(int flags, int curve, int m, int n, byte role, int roleCount)
    {
        var points = new DwgPoint3D[] { new(0, 0, 0), new(0, 2, 0), new(3, 0, 0), new(3, 2, 0) };
        var result = DwgSceneReader.Read(CreateDocument(Polygon(points, flags, m, n, curve, role, roleCount)), new DwgSceneOptions { ModelKey = "invalid-grid", LengthUnit = "m" });
        Assert.Equal("52", Assert.Single(result.Document.Elements).SourceId);
        Assert.Empty(result.Document.Geometries);
        Assert.Empty(result.Document.Instances);
        Assert.Equal(1, result.EntitiesWithoutGeometry);
    }

    [Fact]
    public void Read_PolygonMeshIndicesCanExceedSignedShortRange()
    {
        // A rectangular grid is not subject to the signed-short limit on stored polyface face indices.
        const int m = 2, n = 16_385;
        var points = Enumerable.Range(0, m * n).Select(i => new DwgPoint3D(i / n, i % n, 0)).ToArray();
        var geometry = Assert.Single(DwgSceneReader.Read(CreateDocument(Polygon(points, 16, m, n)),
            new DwgSceneOptions { ModelKey = "large-grid", LengthUnit = "m" }).Document.Geometries);
        Assert.Equal(m * n, geometry.Vertices.Count);
        Assert.Equal((n - 1) * 6, geometry.Indices.Count);
        Assert.Equal(m * n - 1, geometry.Indices.Max());
    }

    private static DwgEntity Polygon(DwgPoint3D[] points, int flags, int m, int n, int curve = 0, byte role = 64, int? roleCount = null) => new()
    {
        Handle = 0x52, TypeCode = 0x1E, TypeName = "POLYLINE_MESH", Kind = DwgEntityKind.PolygonMesh, ColorIndex = 1,
        PolygonMesh = new()
        {
            Flags = flags, CurveType = curve, MVertexCount = m, NVertexCount = n,
            Vertices = points, VertexFlags = Enumerable.Repeat(role, roleCount ?? points.Length).ToArray(),
        },
    };

    [Fact]
    public void Read_PolyfaceMeshPreservesSignedIndicesUnitsAndReferencedBounds()
    {
        var mesh = new DwgEntity
        {
            Handle = 0x52, TypeCode = 0x1D, TypeName = "POLYLINE_PFACE", Kind = DwgEntityKind.PolyfaceMesh,
            ColorIndex = 1,
            PolyfaceMesh = new()
            {
                Vertices = [new(0, 0, 0), new(4000, 0, 0), new(4000, 3000, 0), new(0, 3000, 0), new(0, 3000, 4000), new(99999, 99999, 99999)],
                Faces = [new(1, -2, 3, 4), new(1, 4, 5, 0)],
            },
        };
        var result = DwgSceneReader.Read(CreateDocument(mesh), new DwgSceneOptions { ModelKey = "polyface", LengthUnit = "mm" });
        var geometry = Assert.Single(result.Document.Geometries);
        Assert.Equal(SceneTopology.Triangles, geometry.Topology);
        Assert.Equal([new(0, 0, 0), new(4, 0, 0), new(4, 3, 0), new(0, 3, 0), new(0, 3, 4)], geometry.Vertices);
        Assert.Equal([0, 1, 2, 0, 2, 3, 0, 3, 4], geometry.Indices);
        Assert.Equal("52", Assert.Single(result.Document.Elements).SourceId);
        Assert.Equal(new RgbaColor(255, 0, 0), Assert.Single(result.Document.Instances).Color);
    }

    [Fact]
    public void Read_PolyfaceConcaveQuadUsesInteriorDiagonal()
    {
        var result = DwgSceneReader.Read(CreateDocument(new DwgEntity
        {
            Handle = 0x52, TypeCode = 0x1D, TypeName = "POLYLINE_PFACE", Kind = DwgEntityKind.PolyfaceMesh,
            PolyfaceMesh = new()
            {
                Vertices = [new(0, 0, 0), new(1, 1, 0), new(4, 0, 0), new(0, 4, 0)],
                Faces = [new(1, 2, 3, 4)],
            },
        }), new DwgSceneOptions { ModelKey = "concave", LengthUnit = "m" });
        Assert.Equal([0, 1, 3, 1, 2, 3], Assert.Single(result.Document.Geometries).Indices);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Read_PolyfaceFoldedQuadUsesConsistentProjectedWinding(bool reverse)
    {
        var mesh = new DwgEntity
        {
            Handle = 0x52, TypeCode = 0x1D, TypeName = "POLYLINE_PFACE", Kind = DwgEntityKind.PolyfaceMesh,
            PolyfaceMesh = new()
            {
                Vertices = [new(0, 0, 1), new(1, 0, -1), new(1, 1, 1), new(0, 1, -1)],
                Faces = reverse ? [new(4, 3, 2, 1)] : [new(1, 2, 3, 4)],
            },
        };
        var result = DwgSceneReader.Read(CreateDocument(mesh), new DwgSceneOptions { ModelKey = "folded", LengthUnit = "m" });
        var geometry = Assert.Single(result.Document.Geometries);
        Assert.Equal([0, 1, 2, 0, 2, 3], geometry.Indices);
        for (int i = 0; i < geometry.Indices.Count; i += 3)
        {
            var a = geometry.Vertices[geometry.Indices[i]];
            var b = geometry.Vertices[geometry.Indices[i + 1]];
            var c = geometry.Vertices[geometry.Indices[i + 2]];
            Assert.Equal(reverse ? -1 : 1, Vector3d.Cross(b - a, c - a).Z);
        }
    }

    [Theory]
    [InlineData(false, "m")]
    [InlineData(false, "mm")]
    [InlineData(true, "m")]
    [InlineData(true, "mm")]
    public void Read_PolyfaceFoldUsesAnotherProjectionWhenDominantCrosses(bool reverse, string unit)
    {
        var mesh = new DwgEntity
        {
            Handle = 0x52, TypeCode = 0x1D, TypeName = "POLYLINE_PFACE", Kind = DwgEntityKind.PolyfaceMesh,
            PolyfaceMesh = new()
            {
                Vertices = [new(0, 0, 0), new(6, 0, -1), new(0, 2, -1), new(3, 2, 0)],
                Faces = reverse ? [new(4, 3, 2, 1)] : [new(1, 2, 3, 4)],
            },
        };
        var result = DwgSceneReader.Read(CreateDocument(mesh), new DwgSceneOptions { ModelKey = "fold", LengthUnit = unit });
        var geometry = Assert.Single(result.Document.Geometries);
        Assert.Equal(6, geometry.Indices.Count);
        for (int i = 0; i < geometry.Indices.Count; i += 3)
        {
            var a = geometry.Vertices[geometry.Indices[i]];
            var b = geometry.Vertices[geometry.Indices[i + 1]];
            var c = geometry.Vertices[geometry.Indices[i + 2]];
            Assert.Equal(reverse ? -1 : 1, Math.Sign(Vector3d.Cross(b - a, c - a).X));
        }
    }

    [Theory]
    [InlineData(false, "m")]
    [InlineData(false, "mm")]
    [InlineData(true, "m")]
    [InlineData(true, "mm")]
    public void Read_PolyfaceSharpFoldWithoutConsistentCoordinateProjection(bool reverse, string unit)
    {
        var mesh = new DwgEntity
        {
            Handle = 0x52, TypeCode = 0x1D, TypeName = "POLYLINE_PFACE", Kind = DwgEntityKind.PolyfaceMesh,
            PolyfaceMesh = new()
            {
                Vertices = [new(0, 0, 0), new(0, 0, 1), new(0, 1, 0), new(1, 0, 0)],
                Faces = reverse ? [new(1, 4, 3, 2)] : [new(1, 2, 3, 4)],
            },
        };
        var scene = DwgSceneReader.Read(CreateDocument(mesh), new DwgSceneOptions { ModelKey = "sharp", LengthUnit = unit }).Document;
        var geometry = Assert.Single(scene.Geometries);
        Assert.Equal([0, 1, 2, 0, 2, 3], geometry.Indices);
        double scale = unit == "mm" ? .001 : 1;
        var first = Vector3d.Cross(geometry.Vertices[1] - geometry.Vertices[0], geometry.Vertices[2] - geometry.Vertices[0]);
        var second = Vector3d.Cross(geometry.Vertices[2] - geometry.Vertices[0], geometry.Vertices[3] - geometry.Vertices[0]);
        Assert.Equal(reverse ? Vector3d.UnitZ * (scale * scale) : Vector3d.UnitX * (-scale * scale), first);
        Assert.Equal(reverse ? Vector3d.UnitX * (scale * scale) : Vector3d.UnitZ * (-scale * scale), second);
    }

    [Fact]
    public void Read_PolyfaceFoldCrossingAMinorProjectionStaysOnFilteredPath()
    {
        // The first-to-third split agrees in the dominant XZ projection; only the other diagonal agrees in XY.
        const int Columns = 100, Rows = 80;
        DwgPoint3D[] fold = [new(0, 0, 0), new(4, 0, 0), new(-2, -2, -2), new(0, -1, 2)];
        var vertices = new List<DwgPoint3D>(Columns * Rows * 4);
        var faces = new List<DwgPolyfaceFace>(Columns * Rows);
        var expected = new List<int>(Columns * Rows * 6);
        for (int row = 0; row < Rows; row++)
            for (int column = 0; column < Columns; column++)
            {
                int first = vertices.Count;
                vertices.AddRange(fold.Select(p =>
                    new DwgPoint3D(8.0 * column + .03 + p.X, 8.0 * row + .07 + p.Y, .19 + p.Z)));
                faces.Add(new DwgPolyfaceFace((short)(first + 1), (short)(first + 2),
                    (short)(first + 3), (short)(first + 4)));
                expected.AddRange([first, first + 1, first + 2, first, first + 2, first + 3]);
            }

        var document = CreateDocument(new DwgEntity
        {
            Handle = 0x52, TypeCode = 0x1D, TypeName = "POLYLINE_PFACE", Kind = DwgEntityKind.PolyfaceMesh,
            PolyfaceMesh = new() { Vertices = vertices, Faces = faces },
        });
        var options = new DwgSceneOptions { ModelKey = "fold-grid", LengthUnit = "m" };
        _ = DwgSceneReader.Read(document, options);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var scene = DwgSceneReader.Read(document, options).Document;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(expected, Assert.Single(scene.Geometries).Indices);
        Assert.True(allocated < 12 * 1024 * 1024, $"Folded grid allocated {allocated} bytes.");
    }

    [Theory]
    [InlineData(1, 1, 2, 3)]
    [InlineData(1, 2, 2, 3)]
    [InlineData(1, 2, 3, -1)]
    [InlineData(1, 2, -1, 3)]
    public void Read_PolyfaceRejectsRepeatedQuadIndicesConsistently(int a, int b, int c, int d)
    {
        var mesh = new DwgEntity
        {
            Handle = 0x52, TypeCode = 0x1D, TypeName = "POLYLINE_PFACE", Kind = DwgEntityKind.PolyfaceMesh,
            PolyfaceMesh = new()
            {
                Vertices = [new(0, 0, 0), new(1, 0, 0), new(0, 1, 0)],
                Faces = [new((short)a, (short)b, (short)c, (short)d)],
            },
        };
        var result = DwgSceneReader.Read(CreateDocument(mesh), new DwgSceneOptions { ModelKey = "repeat", LengthUnit = "m" });
        Assert.Empty(result.Document.Geometries);
    }

    [Theory]
    [InlineData(3, 3)]
    [InlineData(-3, -3)]
    public void Read_PolyfaceFaceThatRepeatsItsThirdVertexIsATriangle(short third, short fourth)
    {
        var mesh = new DwgEntity
        {
            Handle = 0x52, TypeCode = 0x1D, TypeName = "POLYLINE_PFACE", Kind = DwgEntityKind.PolyfaceMesh,
            PolyfaceMesh = new()
            {
                Vertices = [new(0, 0, 0), new(1, 0, 0), new(1, 1, 0), new(0, 1, 0)],
                Faces = [new(1, 2, third, fourth), new(-1, 3, 4, 4)],
            },
        };
        var result = DwgSceneReader.Read(CreateDocument(mesh), new DwgSceneOptions { ModelKey = "repeat", LengthUnit = "m" });
        Assert.Equal([0, 1, 2, 0, 2, 3], Assert.Single(result.Document.Geometries).Indices);
    }

    [Theory]
    [InlineData(false, 1, 2, 3)]
    [InlineData(false, 2, 3, 1)]
    [InlineData(false, 3, 1, 2)]
    [InlineData(true, 1, 2, 3)]
    [InlineData(true, 2, 3, 1)]
    [InlineData(true, 3, 1, 2)]
    public void Read_PolyfaceAreaIsIndependentOfCornerOrder(bool collinear, int a, int b, int c)
    {
        double n = Math.ScaleB(1, 52);
        var mesh = new DwgEntity
        {
            Handle = 0x52, TypeCode = 0x1D, TypeName = "POLYLINE_PFACE", Kind = DwgEntityKind.PolyfaceMesh,
            PolyfaceMesh = new()
            {
                Vertices = collinear ? [new(n, 3 * n, 0), new(0, 0, 0), new(1, 3, 0)]
                    : [new(-2 * n, 0, 0), new(0, 1, 0), new(1, 1, 0)],
                Faces = [new((short)a, (short)b, (short)c, 0)],
            },
        };
        var result = DwgSceneReader.Read(CreateDocument(mesh), new DwgSceneOptions { ModelKey = "area", LengthUnit = "m" });
        if (collinear)
            Assert.Empty(result.Document.Geometries);
        else
            Assert.Equal([0, 1, 2], Assert.Single(result.Document.Geometries).Indices);
    }

    [Theory]
    [InlineData(0, "m")]
    [InlineData(1, "m")]
    [InlineData(2, "m")]
    [InlineData(0, "mm")]
    [InlineData(1, "mm")]
    [InlineData(2, "mm")]
    public void Read_PolyfacePlanarFractionalQuadWorksInEachCoordinatePlane(int axis, string unit)
    {
        DwgPoint3D Point(double x, double y) => axis switch
        {
            0 => new(7, x, y),
            1 => new(y, 7, x),
            _ => new(x, y, 7),
        };
        var mesh = new DwgEntity
        {
            Handle = 0x52, TypeCode = 0x1D, TypeName = "POLYLINE_PFACE", Kind = DwgEntityKind.PolyfaceMesh,
            PolyfaceMesh = new()
            {
                Vertices = [Point(0.03, 0.07), Point(1.23, 0.07), Point(1.23, 0.89), Point(0.03, 0.89)],
                Faces = [new(1, 2, 3, 4)],
            },
        };
        var result = DwgSceneReader.Read(CreateDocument(mesh), new DwgSceneOptions { ModelKey = "flat", LengthUnit = unit });
        var geometry = Assert.Single(result.Document.Geometries);
        Assert.Equal([0, 1, 2, 0, 2, 3], geometry.Indices);
    }

    [Fact]
    public void Read_PolyfaceCrossingQuadIsNotFilled()
    {
        var mesh = new DwgEntity
        {
            Handle = 0x52, TypeCode = 0x1D, TypeName = "POLYLINE_PFACE", Kind = DwgEntityKind.PolyfaceMesh,
            PolyfaceMesh = new()
            {
                Vertices = [new(0, 0, 0), new(4, 3, 0), new(0, 3, 0), new(4, 0, 0)],
                Faces = [new(1, 2, 3, 4)],
            },
        };
        var result = DwgSceneReader.Read(CreateDocument(mesh), new DwgSceneOptions { ModelKey = "crossing", LengthUnit = "m" });
        Assert.Empty(result.Document.Geometries);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(4, 0)]
    [InlineData(-32768, 0)]
    [InlineData(2, 0)]
    [InlineData(3, 9)]
    public void Read_PolyfaceWithInvalidFaceKeepsElementWithoutPartialGeometry(int third, int fourth)
    {
        var result = DwgSceneReader.Read(CreateDocument(new DwgEntity
        {
            Handle = 0x52, TypeCode = 0x1D, TypeName = "POLYLINE_PFACE", Kind = DwgEntityKind.PolyfaceMesh,
            PolyfaceMesh = new()
            {
                Vertices = [new(0, 0, 0), new(4, 0, 0), new(0, 3, 0)],
                Faces = [new(1, 2, 3, 0), new(1, 2, (short)third, (short)fourth)],
            },
        }), new DwgSceneOptions { ModelKey = "invalid", LengthUnit = "m" });
        Assert.Single(result.Document.Elements);
        Assert.Empty(result.Document.Geometries);
        Assert.Empty(result.Document.Instances);
        Assert.Contains(result.Diagnostics, d => d.Code == "entities-without-geometry");
    }

    [Fact]
    public void Read_TessellatesCircleAndArc()
    {
        var document = CreateDocument(
            Entity(0x31, DwgEntityKind.Circle, "CIRCLE", [10.0, 20.0, 0.0, 5.0]),
            Entity(0x32, DwgEntityKind.Arc, "ARC", [10.0, 20.0, 0.0, 5.0, 0.0, Math.PI]));

        var result = DwgSceneReader.Read(document, new DwgSceneOptions { ModelKey = "synthetic" });

        var circleGeometry = result.Document.Geometries[0];
        Assert.Equal(SceneTopology.Lines, circleGeometry.Topology);
        Assert.Equal(64, circleGeometry.Vertices.Count);
        // Vertex 0 sits at angle 0, so one radius to the right of the centre.
        Assert.Equal(15.0, circleGeometry.Vertices[0].X, 9);
        Assert.Equal(20.0, circleGeometry.Vertices[0].Y, 9);

        var arcGeometry = result.Document.Geometries[1];
        Assert.True(arcGeometry.Vertices.Count >= 9);
        Assert.Equal(15.0, arcGeometry.Vertices[0].X, 9);
        var last = arcGeometry.Vertices[^1];
        Assert.Equal(5.0, last.X, 9); // centre - radius at PI
        Assert.Equal(20.0, last.Y, 9);
    }

    [Fact]
    public void Read_MapsAciColourOntoInstances()
    {
        var document = CreateDocument(
            Entity(0x2A, DwgEntityKind.Line, "LINE", [0, 0, 0, 1, 0, 0], colorIndex: 1),
            Entity(0x2B, DwgEntityKind.Line, "LINE", [0, 0, 0, 1, 0, 0], colorIndex: 256),
            Entity(0x2C, DwgEntityKind.Line, "LINE", [0, 0, 0, 1, 0, 0], colorIndex: 0));

        var result = DwgSceneReader.Read(document, new DwgSceneOptions { ModelKey = "synthetic" });

        Assert.Equal(new RgbaColor(255, 0, 0), result.Document.Instances[0].Color);
        // BYLAYER (256) and BYBLOCK (0) have no colour of their own until layers are decoded.
        Assert.Null(result.Document.Instances[1].Color);
        Assert.Null(result.Document.Instances[2].Color);
    }

    [Fact]
    public void Read_UnitOptionScalesCoordinates()
    {
        var document = CreateDocument(Entity(0x2A, DwgEntityKind.Line, "LINE", [1000.0, 0.0, 0.0, 2000.0, 0.0, 0.0]));

        var result = DwgSceneReader.Read(document, new DwgSceneOptions { ModelKey = "synthetic", LengthUnit = "mm" });

        Assert.Equal("mm", result.LengthUnit);
        Assert.Equal(0.001, result.MetresPerUnit);
        Assert.Equal(1.0, result.Document.Geometries[0].Vertices[0].X, 9);
        Assert.Equal(2.0, result.Document.Geometries[0].Vertices[1].X, 9);
    }

    [Fact]
    public void Read_UnknownUnit_Throws()
    {
        var document = CreateDocument();

        Assert.Throws<ArgumentException>(() => DwgSceneReader.Read(document, new DwgSceneOptions { ModelKey = "synthetic", LengthUnit = "parsec" }));
        Assert.False(DwgSceneReader.IsSupportedUnit("parsec"));
    }

    [Fact]
    public void Read_MemoryDocumentWithoutModelKey_Throws()
    {
        var document = CreateDocument();

        Assert.Throws<ArgumentException>(() => DwgSceneReader.Read(document, new DwgSceneOptions()));
    }

    [Fact]
    public void Read_ForwardsDocumentDiagnostics()
    {
        var document = CreateDocument([], ["AcDb:Handles: unexpected end"]);

        var result = DwgSceneReader.Read(document, new DwgSceneOptions { ModelKey = "synthetic" });

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(SceneSeverity.Warning, diagnostic.Severity);
        Assert.Equal("document", diagnostic.Code);
        Assert.Contains("AcDb:Handles", diagnostic.Message);
    }

    [Fact]
    public void Read_EntityWithoutGeometry_CountsAndDiagnoses()
    {
        var document = CreateDocument(
            Entity(0x2A, DwgEntityKind.Unknown, "TEXT", []),
            Entity(0x2B, DwgEntityKind.Unknown, "TEXT", []),
            Entity(0x2C, DwgEntityKind.Unknown, "INSERT", []));

        var result = DwgSceneReader.Read(document, new DwgSceneOptions { ModelKey = "synthetic" });

        Assert.Equal(3, result.ElementCount);
        Assert.Equal(0, result.ElementsWithGeometry);
        Assert.Equal(3, result.EntitiesWithoutGeometry);
        var diagnostic = Assert.Single(result.Diagnostics, d => d.Code == "entities-without-geometry");
        Assert.Contains("TEXT 2", diagnostic.Message);
    }

    [Fact]
    public void Read_ArcWithInvalidAnglesReturnsWithoutGeometry()
    {
        var document = CreateDocument(Entity(1, DwgEntityKind.Arc, "ARC", [0, 0, 0, 5, double.PositiveInfinity, 0]));

        var result = DwgSceneReader.Read(document, new DwgSceneOptions { ModelKey = "synthetic" });

        Assert.Empty(result.Document.Geometries);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == "non-finite-geometry");
    }

    [Theory]
    [InlineData(DwgEntityKind.Arc, double.NaN)]
    [InlineData(DwgEntityKind.Circle, 0.0)]
    public void CircularEntity_WithInvalidExtrusion_SkipsGeometryAndReports(DwgEntityKind kind, double normalX)
    {
        bool isArc = kind == DwgEntityKind.Arc;
        var document = CreateDocument(new DwgEntity
        {
            Handle = 1,
            TypeCode = isArc ? (ushort)0x11 : (ushort)0x12,
            TypeName = isArc ? "ARC" : "CIRCLE",
            Kind = kind,
            Geometry = isArc ? [2, 3, 5, 4, 0, Math.PI / 2] : [2, 3, 5, 4],
            CircularExtrusion = new DwgPoint3D(normalX, 0, 0),
        });
        var result = DwgSceneReader.Read(document, new DwgSceneOptions { ModelKey = "synthetic" });

        Assert.Empty(result.Document.Geometries);
        Assert.Empty(result.Document.Instances);
        Assert.Equal(1, result.ElementCount);
        Assert.Equal(1, result.EntitiesWithoutGeometry);
        var diagnostic = Assert.Single(result.Diagnostics, d => d.Code == "invalid-circular-extrusion");
        Assert.Equal(SceneSeverity.Warning, diagnostic.Severity);

        using var svg = new MemoryStream();
        var warnings = new List<string>();
        DwgSvgExporter.Write(document, svg, new DwgSvgOptions { ReportDiagnostic = warnings.Add });
        svg.Position = 0;
        var svgDocument = System.Xml.Linq.XDocument.Load(svg);
        Assert.Empty(svgDocument.Descendants("{http://www.w3.org/2000/svg}circle"));
        Assert.Empty(svgDocument.Descendants("{http://www.w3.org/2000/svg}path"));
        Assert.Contains("invalid circular geometry", Assert.Single(warnings), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0x1F, "SOLID", 0.0)]
    [InlineData(0x20, "TRACE", double.NaN)]
    public void PlanarSolid_WithInvalidExtrusion_SkipsGeometryAndReports(ushort typeCode, string typeName, double normalX)
    {
        var document = CreateDocument(new DwgEntity
        {
            Handle = 1,
            TypeCode = typeCode,
            TypeName = typeName,
            Kind = DwgEntityKind.Solid,
            Geometry = [0, 0, 4, 1, 0, 4, 0, 1, 4, 1, 1, 4],
            SolidExtrusion = new DwgPoint3D(normalX, 0, 0),
        });
        var result = DwgSceneReader.Read(document, new DwgSceneOptions { ModelKey = "synthetic" });

        Assert.Empty(result.Document.Geometries);
        Assert.Empty(result.Document.Instances);
        Assert.Equal(1, result.ElementCount);
        Assert.Equal(1, result.EntitiesWithoutGeometry);
        var diagnostic = Assert.Single(result.Diagnostics, d => d.Code == "invalid-solid-extrusion");
        Assert.Equal(SceneSeverity.Warning, diagnostic.Severity);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void PolylineAndHatchWithUnreadablePlane_DoNotDrawOnDefaultPlane(double normalX)
    {
        var normal = new DwgPoint3D(normalX, 0, 0);
        var polyline = new DwgEntity
        {
            Handle = 1, TypeCode = 0x4D, TypeName = "LWPOLYLINE", Kind = DwgEntityKind.Polyline,
            Geometry = [0, 4, 2, 3, 0, 5, 3, 0], PolylineExtrusion = normal,
        };
        var hatch = new DwgEntity
        {
            Handle = 2, TypeCode = 0x4E, TypeName = "HATCH", Kind = DwgEntityKind.Hatch,
            Hatch = new DwgHatchData
            {
                Elevation = 4, Extrusion = normal, IsSolidFill = true,
                Loops = [new() { Flags = 1, Points = [new(2, 3), new(5, 3), new(2, 7)] }],
            },
        };
        var control = Entity(3, DwgEntityKind.Line, "LINE", [0, 0, 0, 1, 0, 0]);
        var document = CreateDocument(polyline, hatch, control);
        var result = DwgSceneReader.Read(document, new DwgSceneOptions { ModelKey = "synthetic", LengthUnit = "m" });

        Assert.Equal(3, result.ElementCount);
        Assert.Equal(1, result.ElementsWithGeometry);
        Assert.Equal(2, result.EntitiesWithoutGeometry);
        var instance = Assert.Single(result.Document.Instances);
        var geometry = Assert.Single(result.Document.Geometries);
        Assert.Equal(geometry.Id, instance.GeometryId);
        Assert.Equal(new[] { Vector3d.Zero, Vector3d.UnitX }, geometry.Vertices);
        Assert.Equal(SceneSeverity.Warning, Assert.Single(result.Diagnostics, d => d.Code == "invalid-polyline-extrusion").Severity);
        Assert.Equal(SceneSeverity.Warning, Assert.Single(result.Diagnostics, d => d.Code == "invalid-hatch-extrusion").Severity);

        using var svg = new MemoryStream();
        DwgSvgExporter.Write(document, svg);
        svg.Position = 0;
        var svgDocument = System.Xml.Linq.XDocument.Load(svg);
        Assert.Empty(svgDocument.Descendants("{http://www.w3.org/2000/svg}path"));
        Assert.Single(svgDocument.Descendants("{http://www.w3.org/2000/svg}line"));
    }

    [Fact]
    public void Read_NonFiniteGeometry_DropsGeometryAndReports()
    {
        var document = CreateDocument(Entity(0x2A, DwgEntityKind.Line, "LINE", [0.0, 0.0, 0.0, double.NaN, 0.0, 0.0]));

        var result = DwgSceneReader.Read(document, new DwgSceneOptions { ModelKey = "synthetic" });

        Assert.Empty(result.Document.Geometries);
        Assert.Empty(result.Document.Instances);
        Assert.Equal(1, result.ElementCount);
        Assert.Equal(0, result.ElementsWithGeometry);
        Assert.Equal(1, result.EntitiesWithoutGeometry);
        var diagnostic = Assert.Single(result.Diagnostics, d => d.Code == "non-finite-geometry");
        Assert.Equal(SceneSeverity.Warning, diagnostic.Severity);
    }

    [Fact]
    public void Read_ScenePassesTheIosceneContract()
    {
        var document = CreateDocument(
            Entity(0x2A, DwgEntityKind.Line, "LINE", [1, 2, 3, 4, 5, 6], colorIndex: 1),
            Entity(0x2B, DwgEntityKind.Arc, "ARC", [0, 0, 0, 2, 0.5, 1.5], colorIndex: 40),
            Entity(0x2C, DwgEntityKind.Point, "POINT", [0, 0, 0]));

        var result = DwgSceneReader.Read(document, new DwgSceneOptions { ModelKey = "synthetic" });

        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == SceneSeverity.Error);
        Assert.DoesNotContain(result.Document.Validate(), d => d.Severity == SceneSeverity.Error);
    }

    [Fact]
    public void Read_SerializedScene_IsAnIosceneDocument()
    {
        var document = CreateDocument(Entity(0x2A, DwgEntityKind.Line, "LINE", [1, 2, 3, 4, 5, 6]));

        var result = DwgSceneReader.Read(document, new DwgSceneOptions { ModelKey = "synthetic" });
        string json = SceneJson.Write(result.Document);

        using var parsed = System.Text.Json.JsonDocument.Parse(json);
        Assert.Equal("ioscene", parsed.RootElement.GetProperty("Kind").GetString());
        Assert.Equal(1, parsed.RootElement.GetProperty("Format").GetInt32());

        var roundTrip = SceneJson.Read(json);
        Assert.Equal(result.Document.Models[0].Key, roundTrip.Models[0].Key);
        Assert.Equal(result.Document.Instances.Count, roundTrip.Instances.Count);
    }
}
