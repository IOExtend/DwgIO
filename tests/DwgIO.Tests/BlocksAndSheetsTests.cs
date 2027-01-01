using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using DwgIO.Cli;
using DwgIO.Export;
using DwgIO.Model;
using DwgIO.Scene;
using IOScene;
using IOScene.Formats;
using Xunit;

namespace DwgIO.Tests;

public class BlocksAndSheetsTests
{
    private static readonly DwgFileHeader TestHeader = new()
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

    [Theory]
    [InlineData(0x01000000, 0x01000000, 64)]
    [InlineData(0x02000080, 0x01000000, 128)]
    [InlineData(0x01000000, 0x02000000, 0)]
    [InlineData(0x01000000, 0x030000FF, 255)]
    [InlineData(0, 0x01000000, 255)]
    [InlineData(0x01000000, 0, 255)]
    [InlineData(0x01000000, 0x02000140, 255)]
    public void NestedInserts_ResolveOpacityIndependentlyOfColor(int inner, int leaf, int expected)
    {
        DwgBlockInfo[] blocks =
        [
            new() { Handle = 1, Name = "*Model_Space", OwnedEntityHandles = [11] },
            new() { Handle = 2, Name = "Outer", OwnedEntityHandles = [12] },
            new() { Handle = 3, Name = "Inner", OwnedEntityHandles = [13] },
        ];
        DwgEntity Insert(ulong owner, uint transparency) => new()
        {
            Handle = 10 + owner, TypeCode = 7, TypeName = "INSERT", Kind = DwgEntityKind.Insert,
            OwnerHandle = owner, BlockHeaderHandle = owner + 1, IsModelSpace = owner == 1,
            ColorIndex = 1, Transparency = transparency,
            Geometry = [0, 0, 0, 1, 1, 1, 0, 0, 0, 1, 1, 1, 0, 0],
        };
        var line = new DwgEntity
        {
            Handle = 13, TypeCode = 0x13, TypeName = "LINE", Kind = DwgEntityKind.Line,
            OwnerHandle = 3, IsModelSpace = false, ColorIndex = 3, Transparency = (uint)leaf,
            Geometry = [0, 0, 0, 1, 0, 0],
        };
        var doc = new DwgDocument("opacity.dwg", TestHeader,
            [Insert(1, 0x03000040), Insert(2, (uint)inner), line], blocks: blocks);
        var scene = DwgSceneReader.Read(doc, new DwgSceneOptions { LengthUnit = "m", ModelKey = "opacity" }).Document;
        Assert.Equal(new RgbaColor(0, 255, 0, (byte)expected), Assert.Single(scene.Instances).Color);
    }

    [Fact]
    public void Scene_PreservesPublicTrueColorLineOpacity()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing("ac1021/basic-entities-ac1021.dwg"));
        var scene = DwgSceneReader.Read(doc, new DwgSceneOptions { LengthUnit = "m", ModelKey = "opacity" }).Document;
        var line = Assert.Single(scene.Instances, i => i.Color is { R: 23, G: 145, B: 201 });
        Assert.Equal(new RgbaColor(23, 145, 201, 150), line.Color);
    }

    [Fact]
    public void Insert_ExpandsBlockGeometry_WithTransformBasePointAndByBlockColor()
    {
        const ulong modelHandle = 0x1F;
        const ulong doorBlockHandle = 0x50;

        var blocks = new DwgBlockInfo[]
        {
            new()
            {
                Handle = modelHandle,
                Name = "*Model_Space",
                OwnedEntityHandles = [0x101],
            },
            new()
            {
                Handle = doorBlockHandle,
                Name = "DoorBlock",
                BasePoint = new DwgPoint3D(1, 0, 0),
                OwnedEntityHandles = [0x102],
            },
        };

        var entities = new DwgEntity[]
        {
            new()
            {
                Handle = 0x102,
                TypeCode = 0x13,
                TypeName = "LINE",
                Kind = DwgEntityKind.Line,
                IsModelSpace = false,
                OwnerHandle = doorBlockHandle,
                ColorIndex = 0, // BYBLOCK -> should inherit INSERT red (ACI 1)
                Geometry = [1.0, 0.0, 0.0, 2.0, 0.0, 0.0],
            },
            new()
            {
                Handle = 0x101,
                TypeCode = 0x07,
                TypeName = "INSERT",
                Kind = DwgEntityKind.Insert,
                IsModelSpace = true,
                OwnerHandle = modelHandle,
                BlockHeaderHandle = doorBlockHandle,
                ColorIndex = 1, // ACI 1 = Red
                Geometry = [10.0, 5.0, 0.0, 2.0, 1.0, 1.0, 0.0, 0.0, 0.0, 1.0, 1.0, 1.0, 0.0, 0.0],
            },
        };

        var doc = new DwgDocument("blocks.dwg", TestHeader, entities, blocks: blocks);
        var result = DwgSceneReader.Read(doc, new DwgSceneOptions { LengthUnit = "m", ModelKey = "blocks.dwg" });

        Assert.Single(result.Document.Geometries);
        var geom = result.Document.Geometries[0];
        Assert.Equal(SceneTopology.Lines, geom.Topology);
        // BasePoint (1,0,0) subtracted -> [0..1] on X; scaled by sx=2 -> [0..2]; translated by (10,5,0) -> (10,5,0)..(12,5,0)
        Assert.Equal(new Vector3d(10, 5, 0), geom.Vertices[0]);
        Assert.Equal(new Vector3d(12, 5, 0), geom.Vertices[1]);

        var inst = Assert.Single(result.Document.Instances);
        Assert.Equal(new RgbaColor(255, 0, 0), inst.Color);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MeshInsert_KeepsLocalQuadDiagonalAfterNonuniformScaling(bool polygon)
    {
        const ulong model = 0x1F, block = 0x50;
        var mesh = new DwgEntity
        {
            Handle = 0x102, TypeCode = polygon ? (ushort)0x1E : (ushort)0x1D, TypeName = polygon ? "POLYLINE_MESH" : "POLYLINE_PFACE",
            Kind = polygon ? DwgEntityKind.PolygonMesh : DwgEntityKind.PolyfaceMesh,
            IsModelSpace = false, OwnerHandle = block, ColorIndex = 0,
            PolyfaceMesh = polygon ? null : new()
            {
                Vertices = [new(0, 0, 0), new(4, 0, 1), new(4, 3, -2), new(0, 3, 0)],
                Faces = [new(1, 2, 3, 4)],
            },
            PolygonMesh = !polygon ? null : new()
            {
                Flags = 16, MVertexCount = 2, NVertexCount = 2,
                Vertices = [new(0, 0, 0), new(0, 3, 0), new(4, 0, 1), new(4, 3, -2)],
                VertexFlags = [64, 64, 64, 64],
            },
        };
        var insert = new DwgEntity
        {
            Handle = 0x101, TypeCode = 0x07, TypeName = "INSERT", Kind = DwgEntityKind.Insert,
            OwnerHandle = model, BlockHeaderHandle = block, ColorIndex = 1,
            Geometry = [10, 5, 0, 1, 1, 10, 0, 0, 0, 1, 1, 1, 0, 0],
        };
        var doc = new DwgDocument("mesh.dwg", TestHeader, [mesh, insert], blocks:
        [
            new() { Handle = model, Name = "*Model_Space", OwnedEntityHandles = [0x101] },
            new() { Handle = block, Name = "Mesh", OwnedEntityHandles = [0x102] },
        ]);
        var scene = DwgSceneReader.Read(doc, new DwgSceneOptions { ModelKey = "mesh", LengthUnit = "m" }).Document;
        var geometry = Assert.Single(scene.Geometries);
        Assert.Equal([new(10, 5, 0), new(14, 5, 10), new(14, 8, -20), new(10, 8, 0)], geometry.Vertices);
        Assert.Equal([0, 1, 2, 0, 2, 3], geometry.Indices);
        Assert.Equal(new RgbaColor(255, 0, 0), Assert.Single(scene.Instances).Color);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PolygonMeshInsert_DoesNotReplaceMateriallyCollapsedCellWithATriangle(bool translate)
    {
        const ulong model = 0x1F, block = 0x50;
        double u = Math.ScaleB(1, -7);
        var mesh = new DwgEntity
        {
            Handle = 0x102, TypeCode = 0x1E, TypeName = "POLYLINE_MESH", Kind = DwgEntityKind.PolygonMesh,
            IsModelSpace = false, OwnerHandle = block,
            PolygonMesh = new()
            {
                Flags = 16, MVertexCount = 2, NVertexCount = 2,
                Vertices = [new(0, 0, 0), new(0, 0.49 * u, 0), new(2, 0, 0), new(2, 2 * u, 0)],
                VertexFlags = [64, 64, 64, 64],
            },
        };
        var insert = new DwgEntity
        {
            Handle = 0x101, TypeCode = 0x07, TypeName = "INSERT", Kind = DwgEntityKind.Insert,
            OwnerHandle = model, BlockHeaderHandle = block,
            Geometry = [0, translate ? Math.ScaleB(1, 45) : 0, 0, 1, 1, 1, 0, 0, 0, 1, 1, 1, 0, 0],
        };
        var doc = new DwgDocument("mesh.dwg", TestHeader, [mesh, insert], blocks:
        [
            new() { Handle = model, Name = "*Model_Space", OwnedEntityHandles = [0x101] },
            new() { Handle = block, Name = "Mesh", OwnedEntityHandles = [0x102] },
        ]);
        var scene = DwgSceneReader.Read(doc, new DwgSceneOptions { ModelKey = "mesh", LengthUnit = "m" }).Document;
        if (translate)
            Assert.Empty(scene.Geometries);
        else
            Assert.Equal(6, Assert.Single(scene.Geometries).Indices.Count);
    }

    [Theory]
    [InlineData(1.0, 0.0, 1.0, false, new[] { 0, 1, 2, 0, 2, 3 })]
    [InlineData(0.49 / 128, 0.0, 2.0 / 128, true, new int[0])]
    [InlineData(1.0 / 128, 1.0 / 2048, 1.0 / 512, true, new[] { 0, 1, 3, 1, 2, 3 })]
    public void PolygonMeshInsert_TriesBothSplitsAndNeverDropsMaterialArea(
        double width, double farBottom, double farTop, bool translate, int[] indices)
    {
        // The far side runs mostly along X, so the near side is relatively short without being a pole.
        double length = Math.ScaleB(1, 41);
        var scene = ReadPlacedCell(
            [new(0, 0, 0), new(length, farBottom, 0), new(2 * length, farTop, 0), new(0, width, 0)],
            y: translate ? Math.ScaleB(1, 45) : 0);

        if (indices.Length == 0)
            Assert.Empty(scene.Geometries);
        else
            Assert.Equal(indices, Assert.Single(scene.Geometries).Indices);
        if (!translate)
            Assert.Equal(1.5 * length, SurfaceArea(Assert.Single(scene.Geometries)));
    }

    [Theory]
    [InlineData(1.0 / 2048, 3)]
    [InlineData(1.0 / 128, 0)]
    public void PolygonMeshInsert_DrawsOneTriangleOnlyWhenTheSideRoundsAway(double width, int indices)
    {
        // A folded cell keeps its stored diagonal. The sliver along it rounds flat, while the
        // short side lies along X, where the placement does not move it.
        double length = Math.ScaleB(1, 41), t = Math.ScaleB(1, -10), far = Math.ScaleB(1, 45);
        var scene = ReadPlacedCell(
            [new(0, 0, 0), new(length, -length, 0), new(length, -t, t), new(width, 0, 0)], y: far, z: far);

        if (indices == 0)
            Assert.Empty(scene.Geometries);
        else
            Assert.Equal(indices, Assert.Single(scene.Geometries).Indices.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void PolygonMeshInsert_DrawsTheTriangleLeftByAnyRoundedSide(int firstCorner)
    {
        DwgPoint3D[] cycle = [new(0, 0, 0), new(2, -1, 0), new(2, 1, 0), new(0, Math.ScaleB(1, -43), 0)];
        var scene = ReadPlacedCell(
            [.. Enumerable.Range(firstCorner, 4).Select(i => cycle[i % 4])], y: Math.ScaleB(1, 20));

        var geometry = Assert.Single(scene.Geometries);
        Assert.Equal(3, geometry.Indices.Count);
        Assert.Equal(2, SurfaceArea(geometry));
    }

    [Fact]
    public void PolygonMeshInsert_RejectsRoundedSideWithMaterialAreaAfterScaling()
    {
        DwgPoint3D[] corners = [new(0, 0, 0), new(0, 1, 0), new(1, 0, 0), new(0, 0, Math.ScaleB(1, -43))];
        double stretch = Math.ScaleB(1, 43), offset = Math.ScaleB(1, 54);

        var scaled = Assert.Single(ReadPlacedCell(corners, zScale: stretch).Geometries);
        Assert.Equal(6, scaled.Indices.Count);
        Assert.Equal(1, SurfaceArea(scaled));

        var roundedSliver = Assert.Single(ReadPlacedCell(corners, z: offset).Geometries);
        Assert.Equal(3, roundedSliver.Indices.Count);
        Assert.Equal(0.5, SurfaceArea(roundedSliver));

        Assert.Empty(ReadPlacedCell(corners, z: offset, zScale: stretch).Geometries);
    }

    [Fact]
    public void PolygonMeshInsert_KeepsGridWhenNearPoleStraddlesRoundingMidpoint()
    {
        const double shift = 1.25;
        double midpoint = Math.ScaleB(1, -53);
        DwgPoint3D[] points =
        [
            new(midpoint, 0, 0), new(Math.BitIncrement(midpoint), Math.ScaleB(1, -60), 0),
            new(2, 0.25, 0), new(2, 0.375, 0),
            new(4, 0.25, 0), new(4, 0.375, 0),
        ];

        var coincident = Assert.Single(ReadPlacedGrid(points, x: Math.BitIncrement(shift), y: shift).Geometries);
        Assert.Equal(coincident.Vertices[0], coincident.Vertices[3]);
        Assert.Equal(9, coincident.Indices.Count);
        Assert.Equal(0.375, SurfaceArea(coincident), 1e-15);

        var adjacent = Assert.Single(ReadPlacedGrid(points, x: shift, y: shift).Geometries);
        Assert.Equal(Math.BitIncrement(adjacent.Vertices[0].X), adjacent.Vertices[3].X);
        Assert.Equal(adjacent.Vertices[0].Y, adjacent.Vertices[3].Y);
        Assert.Equal(coincident.Indices, adjacent.Indices);
        Assert.Equal(0.375, SurfaceArea(adjacent), 1e-15);
    }

    // One polygon-grid cell with corners in boundary order.
    private static SceneDocument ReadPlacedCell(DwgPoint3D[] corners, double y = 0, double z = 0, double zScale = 1)
        => ReadPlacedGrid([corners[0], corners[3], corners[1], corners[2]], y: y, z: z, zScale: zScale);

    // An open two-column grid, stored row by row.
    private static SceneDocument ReadPlacedGrid(DwgPoint3D[] points, double x = 0, double y = 0, double z = 0, double zScale = 1)
    {
        const ulong model = 0x1F, block = 0x50;
        var mesh = new DwgEntity
        {
            Handle = 0x102, TypeCode = 0x1E, TypeName = "POLYLINE_MESH", Kind = DwgEntityKind.PolygonMesh,
            IsModelSpace = false, OwnerHandle = block,
            PolygonMesh = new()
            {
                Flags = 16, MVertexCount = points.Length / 2, NVertexCount = 2,
                Vertices = points, VertexFlags = Enumerable.Repeat((byte)64, points.Length).ToArray(),
            },
        };
        var insert = new DwgEntity
        {
            Handle = 0x101, TypeCode = 0x07, TypeName = "INSERT", Kind = DwgEntityKind.Insert,
            OwnerHandle = model, BlockHeaderHandle = block,
            Geometry = [x, y, z, 1, 1, zScale, 0, 0, 0, 1, 1, 1, 0, 0],
        };
        var doc = new DwgDocument("mesh.dwg", TestHeader, [mesh, insert], blocks:
        [
            new() { Handle = model, Name = "*Model_Space", OwnedEntityHandles = [0x101] },
            new() { Handle = block, Name = "Mesh", OwnedEntityHandles = [0x102] },
        ]);
        return DwgSceneReader.Read(doc, new DwgSceneOptions { ModelKey = "mesh", LengthUnit = "m" }).Document;
    }

    private static double SurfaceArea(SceneGeometry geometry)
    {
        double area = 0;
        for (int i = 0; i < geometry.Indices.Count; i += 3)
        {
            var a = geometry.Vertices[geometry.Indices[i]];
            var b = geometry.Vertices[geometry.Indices[i + 1]];
            var c = geometry.Vertices[geometry.Indices[i + 2]];
            area += Vector3d.Cross(b - a, c - a).Length * 0.5;
        }

        return area;
    }

    [Fact]
    public void PolygonMeshInsert_RoundsNearPointPolesWithoutDroppingTheGridOrPaperWire()
    {
        // Nothing rounds at the origin, so the near poles keep both triangles of their cells.
        var atOrigin = ReadPoleGrid(0, 0, exact: false, paper: false);
        var whole = Assert.Single(atOrigin.Document.Geometries);
        Assert.Equal(96 * 3, whole.Indices.Count);
        foreach (var (x, y) in new[] { (1000d, 0d), (0d, 500d), (-1000d, 0d), (10d, 0d) })
        {
            var rotated = ReadPoleGrid(x, y, exact: false, paper: false, rotation: Math.PI / 6);
            var geometry = Assert.Single(rotated.Document.Geometries);
            Assert.InRange(geometry.Indices.Count, 80 * 3, 96 * 3);
            Assert.Equal(SurfaceArea(whole), SurfaceArea(geometry), 1e-6);
        }
        var exact = ReadPoleGrid(1000, 500, exact: true, paper: true);
        var near = ReadPoleGrid(1000, 500, exact: false, paper: true);
        var exactMesh = Assert.Single(exact.Document.Geometries, g => g.Topology == SceneTopology.Triangles);
        var nearMesh = Assert.Single(near.Document.Geometries, g => g.Topology == SceneTopology.Triangles);
        Assert.Equal(80 * 3, nearMesh.Indices.Count);
        Assert.Equal(exactMesh.Vertices, nearMesh.Vertices);
        Assert.Equal(exactMesh.Indices, nearMesh.Indices);
        var exactPaper = Assert.Single(exact.Document.Geometries, g => g.Topology == SceneTopology.Lines);
        var nearPaper = Assert.Single(near.Document.Geometries, g => g.Topology == SceneTopology.Lines);
        Assert.NotEmpty(nearPaper.Vertices);
        Assert.Equal(exactPaper.Vertices, nearPaper.Vertices);
        Assert.Equal(exactPaper.Indices, nearPaper.Indices);

        static DwgSceneResult ReadPoleGrid(double x, double y, bool exact, bool paper, double rotation = 0)
        {
            const ulong model = 0x1F, block = 0x50;
            const int rows = 7, columns = 8;
            var vertices = new DwgPoint3D[rows * columns];
            for (int m = 0; m < rows; m++)
            {
                double latitude = -Math.PI / 2 + m * Math.PI / 6;
                double ring = exact && (m == 0 || m == rows - 1) ? 0 : 5 * Math.Cos(latitude);
                for (int n = 0; n < columns; n++)
                {
                    double angle = n * Math.Tau / columns;
                    vertices[m * columns + n] = new(ring * Math.Cos(angle), ring * Math.Sin(angle), 5 * Math.Sin(latitude));
                }
            }

            var mesh = new DwgEntity
            {
                Handle = 0x111, TypeCode = 0x1E, TypeName = "POLYLINE_MESH", Kind = DwgEntityKind.PolygonMesh,
                IsModelSpace = false, OwnerHandle = block,
                PolygonMesh = new()
                {
                    Flags = 48, MVertexCount = rows, NVertexCount = columns,
                    Vertices = vertices, VertexFlags = Enumerable.Repeat((byte)64, vertices.Length).ToArray(),
                },
            };
            var insert = new DwgEntity
            {
                Handle = 0x110, TypeCode = 0x07, TypeName = "INSERT", Kind = DwgEntityKind.Insert,
                IsModelSpace = true, OwnerHandle = model, BlockHeaderHandle = block,
                Geometry = [x, y, 0, 1, 1, 1, rotation, 0, 0, 1, 1, 1, 0, 0],
            };
            var gridBlock = new DwgBlockInfo { Handle = block, Name = "Grid", OwnedEntityHandles = [0x111] };
            if (!paper)
                return DwgSceneReader.Read(new DwgDocument("grid.dwg", TestHeader, [mesh, insert], blocks:
                    [new() { Handle = model, Name = "*Model_Space", OwnedEntityHandles = [0x110] }, gridBlock]),
                    new DwgSceneOptions { ModelKey = "grid", LengthUnit = "m" });

            var original = DrawingWithViewport(singleFace: [-1, -0.75, 1, 1, -0.75, 1, 1, 0, 1, -1, 0, 1]);
            var viewport = new DwgEntity
            {
                Handle = 0x103, TypeCode = 0x22, TypeName = "VIEWPORT", Kind = DwgEntityKind.Viewport,
                IsModelSpace = false, OwnerHandle = 0x20,
                Viewport = new()
                {
                    Center = new(10, 5, 0), Width = 12, Height = 12, ViewHeight = 12,
                    ViewTarget = new(x, y, 0), ViewDirection = new(0, 0, 1), ViewCenter = new(0, 0),
                    StatusFlags = 0,
                },
            };
            var drawing = new DwgDocument("grid.dwg", TestHeader,
                [.. original.Entities.Where(e => e.Handle != 0x110 && e.Handle != 0x103), mesh, insert, viewport],
                blocks: [.. original.Blocks, gridBlock], layouts: original.Layouts, layers: original.Layers);
            return DwgSceneReader.Read(drawing, new DwgSceneOptions { ModelKey = "grid", LengthUnit = "m", IncludePaperSpace = true });
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PolygonMesh_KeepsBothTrianglesOfLongThinStrip(bool identityInsert)
    {
        const ulong model = 0x1F, block = 0x50;
        double longSide = Math.ScaleB(1, 41);
        var mesh = new DwgEntity
        {
            Handle = 0x102, TypeCode = 0x1E, TypeName = "POLYLINE_MESH", Kind = DwgEntityKind.PolygonMesh,
            IsModelSpace = !identityInsert, OwnerHandle = identityInsert ? block : model,
            PolygonMesh = new()
            {
                Flags = 16, MVertexCount = 2, NVertexCount = 2,
                Vertices = [new(0, 0, 0), new(0, 1, 0), new(longSide, 0, 0), new(longSide, 1, 0)],
                VertexFlags = [64, 64, 64, 64],
            },
        };
        var entities = new List<DwgEntity> { mesh };
        var blocks = new List<DwgBlockInfo>
        {
            new() { Handle = model, Name = "*Model_Space", OwnedEntityHandles = identityInsert ? [0x101] : [0x102] },
        };
        if (identityInsert)
        {
            entities.Add(new DwgEntity
            {
                Handle = 0x101, TypeCode = 0x07, TypeName = "INSERT", Kind = DwgEntityKind.Insert,
                IsModelSpace = true, OwnerHandle = model, BlockHeaderHandle = block,
                Geometry = [0, 0, 0, 1, 1, 1, 0, 0, 0, 1, 1, 1, 0, 0],
            });
            blocks.Add(new() { Handle = block, Name = "Mesh", OwnedEntityHandles = [0x102] });
        }
        var scene = DwgSceneReader.Read(new DwgDocument("mesh.dwg", TestHeader, entities, blocks: blocks),
            new DwgSceneOptions { ModelKey = "mesh", LengthUnit = "m" }).Document;
        var geometry = Assert.Single(scene.Geometries);
        Assert.Equal(SceneTopology.Triangles, geometry.Topology);
        Assert.Equal(6, geometry.Indices.Count);
        double area = 0;
        for (int i = 0; i < geometry.Indices.Count; i += 3)
        {
            var a = geometry.Vertices[geometry.Indices[i]];
            var b = geometry.Vertices[geometry.Indices[i + 1]];
            var c = geometry.Vertices[geometry.Indices[i + 2]];
            area += Math.Abs(Vector3d.Cross(b - a, c - a).Z) * 0.5;
        }
        Assert.Equal(longSide, area);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PolygonMeshInsert_DoesNotTreatTrapezoidRowsAsPoles(bool narrowRowFirst)
    {
        const ulong model = 0x1F, block = 0x50;
        double longSide = Math.ScaleB(1, 42);
        double wide = 2.0 / 128, narrow = 0.49 / 128;
        double first = narrowRowFirst ? narrow : wide, second = narrowRowFirst ? wide : narrow;
        var mesh = new DwgEntity
        {
            Handle = 0x102, TypeCode = 0x1E, TypeName = "POLYLINE_MESH", Kind = DwgEntityKind.PolygonMesh,
            IsModelSpace = false, OwnerHandle = block,
            PolygonMesh = new()
            {
                Flags = 16, MVertexCount = 2, NVertexCount = 2,
                Vertices = [new(0, 0, 0), new(0, first, 0), new(longSide, 0, 0), new(longSide, second, 0)],
                VertexFlags = [64, 64, 64, 64],
            },
        };
        var insert = new DwgEntity
        {
            Handle = 0x101, TypeCode = 0x07, TypeName = "INSERT", Kind = DwgEntityKind.Insert,
            OwnerHandle = model, BlockHeaderHandle = block,
            Geometry = [0, Math.ScaleB(1, 45), 0, 1, 1, 1, 0, 0, 0, 1, 1, 1, 0, 0],
        };
        var doc = new DwgDocument("mesh.dwg", TestHeader, [mesh, insert], blocks:
        [
            new() { Handle = model, Name = "*Model_Space", OwnedEntityHandles = [0x101] },
            new() { Handle = block, Name = "Mesh", OwnedEntityHandles = [0x102] },
        ]);
        var scene = DwgSceneReader.Read(doc, new DwgSceneOptions { ModelKey = "mesh", LengthUnit = "m" }).Document;
        Assert.Empty(scene.Geometries);
    }

    [Theory]
    [InlineData(false, false, 0)]
    [InlineData(false, true, 0)]
    [InlineData(true, false, 6)]
    [InlineData(true, true, 3)]
    public void PolygonMesh_ApproximatePoleRequiresNonCrossingStoredBoundary(
        bool convexControl, bool roundSide, int indices)
    {
        double shortSide = Math.ScaleB(1, -43), far = convexControl ? 1 : -1;
        var scene = ReadPlacedCell(
            [new(0, 0, 0), new(2, -far, 0), new(2, far, 0), new(0, shortSide, 0)],
            y: roundSide ? Math.ScaleB(1, 20) : 0);

        if (indices == 0)
            Assert.Empty(scene.Geometries);
        else
            Assert.Equal(indices, Assert.Single(scene.Geometries).Indices.Count);
    }

    [Fact]
    public void PaperSpaceViewport_PolygonMeshKeepsShortSideOfALargeCell()
    {
        const ulong model = 0x1F;
        double longSide = Math.ScaleB(1, 44);
        var original = DrawingWithViewport(singleFace: [-1, -0.75, 1, 1, -0.75, 1, 1, 0, 1, -1, 0, 1]);
        var mesh = new DwgEntity
        {
            Handle = 0x110, TypeCode = 0x1E, TypeName = "POLYLINE_MESH", Kind = DwgEntityKind.PolygonMesh,
            IsModelSpace = true, OwnerHandle = model, LayerName = "Face",
            PolygonMesh = new()
            {
                Flags = 16, MVertexCount = 2, NVertexCount = 2,
                Vertices = [new(0, 0, 0), new(0, 1, 0), new(longSide, 0, 0), new(longSide, longSide, 0)],
                VertexFlags = [64, 64, 64, 64],
            },
        };
        var viewport = new DwgEntity
        {
            Handle = 0x103, TypeCode = 0x22, TypeName = "VIEWPORT", Kind = DwgEntityKind.Viewport,
            IsModelSpace = false, OwnerHandle = 0x20,
            Viewport = new()
            {
                Center = new(10, 5, 0), Width = 4, Height = 4, ViewHeight = 4,
                ViewTarget = new(0, 0, 0), ViewDirection = new(0, 0, 1), ViewCenter = new(0, 0),
                StatusFlags = 0,
            },
        };
        var drawing = new DwgDocument("sheets.dwg", TestHeader,
            [.. original.Entities.Where(e => e.Kind != DwgEntityKind.Face3d && e.Handle != 0x103), mesh, viewport],
            blocks: original.Blocks, layouts: original.Layouts, layers: original.Layers);
        var result = DwgSceneReader.Read(drawing, new DwgSceneOptions
        {
            ModelKey = "sheets", LengthUnit = "m", IncludePaperSpace = true,
        });
        var modelSheet = Assert.Single(result.Sheets, s => s.IsModelSpace);
        var modelInstance = Assert.Single(result.Document.Instances, i => modelSheet.ElementIds.Contains(i.ElementId));
        Assert.Equal(6, result.Document.Geometries.Single(g => g.Id == modelInstance.GeometryId).Indices.Count);

        var sheet = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        var projected = Assert.Single(result.Document.Instances, i => sheet.ElementIds.Contains(i.ElementId));
        var edges = result.Document.Geometries.Single(g => g.Id == projected.GeometryId);
        Assert.Equal(SceneTopology.Lines, edges.Topology);
        var segments = edges.Vertices.Chunk(2).ToArray();
        Assert.Equal(3, segments.Length);
        Assert.True(HasSegment(new(10, 5, 0), new(10, 6, 0)));
        Assert.True(HasSegment(new(10, 5, 0), new(12, 5, 0)));
        Assert.True(HasSegment(new(10, 6, 0), new(11, 7, 0)));

        bool HasSegment(Vector3d from, Vector3d to) => segments.Any(segment =>
            ((segment[0] - from).Length < 1e-9 && (segment[1] - to).Length < 1e-9)
            || ((segment[0] - to).Length < 1e-9 && (segment[1] - from).Length < 1e-9));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void PolyfaceInsert_RejectsReversedRoundedTrianglesButKeepsReflections(bool translate, bool reflect)
    {
        const ulong model = 0x1F, block = 0x50;
        double u = Math.ScaleB(1, -7);
        var mesh = new DwgEntity
        {
            Handle = 0x102, TypeCode = 0x1D, TypeName = "POLYLINE_PFACE", Kind = DwgEntityKind.PolyfaceMesh,
            IsModelSpace = false, OwnerHandle = block,
            PolyfaceMesh = new()
            {
                Vertices = [new(0, 0, 0), new(2, 0.49 * u, 0), new(3, 0.51 * u, 0), new(1, 0.02 * u, 0)],
                Faces = [new(1, 2, 3, 4)],
            },
        };
        var insert = new DwgEntity
        {
            Handle = 0x101, TypeCode = 0x07, TypeName = "INSERT", Kind = DwgEntityKind.Insert,
            OwnerHandle = model, BlockHeaderHandle = block,
            Geometry = [0, translate ? Math.ScaleB(1, 45) : 0, 0, reflect ? -1 : 1, 1, 1, 0, 0, 0, 1, 1, 1, 0, 0],
        };
        var doc = new DwgDocument("mesh.dwg", TestHeader, [mesh, insert], blocks:
        [
            new() { Handle = model, Name = "*Model_Space", OwnedEntityHandles = [0x101] },
            new() { Handle = block, Name = "Mesh", OwnedEntityHandles = [0x102] },
        ]);
        var scene = DwgSceneReader.Read(doc, new DwgSceneOptions { ModelKey = "mesh", LengthUnit = "m" }).Document;
        if (translate)
            Assert.Empty(scene.Geometries);
        else
        {
            var geometry = Assert.Single(scene.Geometries);
            Assert.Equal([0, 1, 2, 0, 2, 3], geometry.Indices);
            Assert.Equal(reflect ? 1 : -1, Math.Sign(Vector3d.Cross(geometry.Vertices[1] - geometry.Vertices[0],
                geometry.Vertices[2] - geometry.Vertices[0]).Z));
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void PolyfaceInsert_RejectsCoplanarOverlapOfPlacedFold(bool alternate, bool translate)
    {
        DwgPoint3D[] corners = alternate
            ? [new(1, -0.125, 0.5), new(3, -0.25, 0.5), new(2, 0.125, 0.75), new(2, -0.125, 0.25)]
            : [new(0, 0, 0), new(1, -0.125, 1), new(2, 0, 0), new(1, 0.125, 0.875)];
        var scene = PlacePolyface(corners, new(1, 2, 3, 4), translate ? Math.ScaleB(1, 53) : 0);
        if (translate)
            Assert.Empty(scene.Geometries);
        else
        {
            int[] expected = alternate ? [0, 1, 3, 1, 2, 3] : [0, 1, 2, 0, 2, 3];
            Assert.Equal(expected, Assert.Single(scene.Geometries).Indices);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PolyfaceInsert_PlanarQuadCanUseOtherDiagonalAfterRounding(bool rotate)
    {
        DwgPoint3D[] corners = [new(0, 0, 0), new(1, -Math.ScaleB(1, -10), 0), new(2, 0, 0), new(0, Math.ScaleB(1, -6), 0)];
        var scene = PlacePolyface(corners, rotate ? new(2, 3, 4, 1) : new(1, 2, 3, 4), Math.ScaleB(1, 45));
        var geometry = Assert.Single(scene.Geometries);
        int[] expected = rotate ? [0, 1, 2, 0, 2, 3] : [0, 1, 3, 1, 2, 3];
        Assert.Equal(expected, geometry.Indices);
        for (int i = 0; i < geometry.Indices.Count; i += 3)
        {
            var a = geometry.Vertices[geometry.Indices[i]];
            var b = geometry.Vertices[geometry.Indices[i + 1]];
            var c = geometry.Vertices[geometry.Indices[i + 2]];
            Assert.Equal(Math.ScaleB(1, -6), Vector3d.Cross(b - a, c - a).Z);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PolyfaceInsert_PreservesTranslatedFractionalGrid(bool tilted)
    {
        DwgPoint3D Point(double x, double y) => new(x, y, tilted ? x : 0);
        DwgPoint3D[] corners = [Point(.03, .07), Point(1.23, .07), Point(1.23, .89), Point(.03, .89)];
        var scene = PlacePolyface(corners, new(1, 2, 3, 4), 16);
        var geometry = Assert.Single(scene.Geometries);
        Assert.Equal([0, 1, 2, 0, 2, 3], geometry.Indices);
        Assert.Equal(corners.Select(c => new Vector3d(c.X, c.Y + 16, c.Z)), geometry.Vertices);
    }

    [Theory]
    [InlineData(1, 1, 2, 0, false)]
    [InlineData(2, 3, 4, 0.5235987755982988, false)]
    [InlineData(-2, 3, 4, 0.5235987755982988, true)]
    [InlineData(2, 3, 4, 0.5235987755982988, true)]
    public void PolyfaceInsert_PreservesWindingUnderScaledRotations(double sx, double sy, double sz, double rotation, bool tilted)
    {
        DwgPoint3D Point(double x, double y) => new(x, y, tilted ? x : 0);
        DwgPoint3D[] corners = [Point(.03, .07), Point(1.23, .07), Point(1.23, .89), Point(.03, .89)];
        var scene = PlacePolyface(corners, new(1, 2, 3, 4), 16, sx, sy, sz, rotation);
        var geometry = Assert.Single(scene.Geometries);
        Assert.Equal([0, 1, 2, 0, 2, 3], geometry.Indices);
        var (sin, cos) = Math.SinCos(rotation);
        for (int i = 0; i < corners.Length; i++)
        {
            var p = corners[i];
            var expected = new Vector3d(sx * p.X * cos - sy * p.Y * sin,
                16 + sx * p.X * sin + sy * p.Y * cos, sz * p.Z);
            Assert.True((expected - geometry.Vertices[i]).Length < 1e-12);
        }
        var normal = Vector3d.Cross(geometry.Vertices[1] - geometry.Vertices[0],
            geometry.Vertices[2] - geometry.Vertices[0]);
        Assert.Equal(Math.Sign(sx), Math.Sign(normal.Z));
    }

    [Fact]
    public void PolyfaceInsert_PreservesObtuseNoncoplanarFoldUnderScale()
    {
        DwgPoint3D[] corners = [new(0, 0, 0), new(1, -1, 1), new(2, 0, 0), new(1, 1, 1)];
        var scene = PlacePolyface(corners, new(1, 2, 3, 4), 0, 2, 3, 4);
        var geometry = Assert.Single(scene.Geometries);
        Assert.Equal([0, 1, 2, 0, 2, 3], geometry.Indices);
        var first = Vector3d.Cross(geometry.Vertices[1] - geometry.Vertices[0],
            geometry.Vertices[2] - geometry.Vertices[0]);
        var second = Vector3d.Cross(geometry.Vertices[2] - geometry.Vertices[0],
            geometry.Vertices[3] - geometry.Vertices[0]);
        Assert.Equal(new Vector3d(0, 16, 12), first);
        Assert.Equal(new Vector3d(0, -16, 12), second);
        Assert.True(Vector3d.Dot(first, second) < 0);
    }

    [Fact]
    public void PolyfaceInsert_PreservesObtuseNoncoplanarFoldUnderTiltedExtrusion()
    {
        DwgPoint3D[] corners = [new(0, 0, 0), new(1, -1, 1), new(2, 0, 0), new(1, 1, 1)];
        var scene = PlacePolyface(corners, new(1, 2, 3, 4), 0, 2, 3, 4, 0, 0, 1, 1);
        var geometry = Assert.Single(scene.Geometries);
        Assert.Equal([0, 1, 2, 0, 2, 3], geometry.Indices);
        var first = Vector3d.Cross(geometry.Vertices[1] - geometry.Vertices[0],
            geometry.Vertices[2] - geometry.Vertices[0]);
        var second = Vector3d.Cross(geometry.Vertices[2] - geometry.Vertices[0],
            geometry.Vertices[3] - geometry.Vertices[0]);
        Assert.True(Vector3d.Dot(first, second) < 0);
        Assert.NotEqual(Vector3d.Zero, Vector3d.Cross(first, second));
    }

    [Fact]
    public void PolyfaceInsert_UsesAlternateSplitForScaledConcaveQuad()
    {
        DwgPoint3D[] corners = [new(0, 0, 0), new(4, 0, 0), new(4, 4, 0), new(3, 1, 0)];
        var scene = PlacePolyface(corners, new(1, 2, 3, 4), 0, 2, 3, 4);
        var geometry = Assert.Single(scene.Geometries);
        Assert.Equal([0, 1, 3, 1, 2, 3], geometry.Indices);
        var first = Vector3d.Cross(geometry.Vertices[1] - geometry.Vertices[0],
            geometry.Vertices[3] - geometry.Vertices[0]);
        var second = Vector3d.Cross(geometry.Vertices[2] - geometry.Vertices[1],
            geometry.Vertices[3] - geometry.Vertices[1]);
        Assert.Equal(new Vector3d(0, 0, 24), first);
        Assert.Equal(new Vector3d(0, 0, 24), second);
    }

    [Fact]
    public void PolyfaceInsert_UsesAlternateSplitForInclinedConcaveQuad()
    {
        DwgPoint3D[] corners = [new(0, 0, 0), new(4, 0, 4), new(4, 4, 4), new(3, 1, 3)];
        var scene = PlacePolyface(corners, new(1, 2, 3, 4), 0, 2, 3, 4);
        var geometry = Assert.Single(scene.Geometries);
        Assert.Equal([0, 1, 3, 1, 2, 3], geometry.Indices);
        var first = Vector3d.Cross(geometry.Vertices[1] - geometry.Vertices[0],
            geometry.Vertices[3] - geometry.Vertices[0]);
        var second = Vector3d.Cross(geometry.Vertices[2] - geometry.Vertices[1],
            geometry.Vertices[3] - geometry.Vertices[1]);
        Assert.Equal(new Vector3d(-48, 0, 24), first);
        Assert.Equal(new Vector3d(-48, 0, 24), second);
    }

    [Fact]
    public void PolyfaceInsert_KeepsRotatedAxisAlignedGridOnFilteredPath()
    {
        const int Columns = 100, Rows = 80;
        var vertices = new List<DwgPoint3D>((Columns + 1) * (Rows + 1));
        for (int row = 0; row <= Rows; row++)
            for (int column = 0; column <= Columns; column++)
                vertices.Add(new DwgPoint3D(0, 0.125 + 4 * column, 0.375 + 4 * row));
        var faces = new List<DwgPolyfaceFace>(Columns * Rows);
        for (int row = 0; row < Rows; row++)
            for (int column = 0; column < Columns; column++)
            {
                short a = (short)(row * (Columns + 1) + column + 1);
                short b = (short)(a + 1);
                short c = (short)(b + Columns + 1);
                short d = (short)(a + Columns + 1);
                faces.Add(new DwgPolyfaceFace(a, b, c, d));
            }

        var doc = RotatedPolyfaceDrawing(vertices, faces);
        var options = new DwgSceneOptions { ModelKey = "mesh", LengthUnit = "m" };
        _ = DwgSceneReader.Read(doc, options);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var scene = DwgSceneReader.Read(doc, options).Document;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        var geometry = Assert.Single(scene.Geometries);
        Assert.Equal(Columns * Rows * 6, geometry.Indices.Count);
        Assert.Equal(new Vector3d(0, 192, 0),
            Vector3d.Cross(geometry.Vertices[1] - geometry.Vertices[0], geometry.Vertices[2] - geometry.Vertices[0]));
        Assert.Equal(new Vector3d(0, 192, 0),
            Vector3d.Cross(geometry.Vertices[2] - geometry.Vertices[0], geometry.Vertices[3] - geometry.Vertices[0]));
        Assert.True(allocated < 12 * 1024 * 1024, $"Rotated axis-aligned grid allocated {allocated} bytes.");
    }

    [Theory]
    [InlineData(20)]
    [InlineData(80)]
    public void PolyfaceInsert_KeepsRotatedConcaveGridOnFilteredPath(int rows)
    {
        const int Columns = 100;
        int faceCount = Columns * rows;
        var vertices = new List<DwgPoint3D>(4 * faceCount);
        var faces = new List<DwgPolyfaceFace>(faceCount);
        for (int row = 0; row < rows; row++)
            for (int column = 0; column < Columns; column++)
            {
                double y = 0.125 + 5 * column, z = 0.375 + 5 * row;
                short a = (short)(vertices.Count + 1);
                vertices.Add(new(0, y, z));
                vertices.Add(new(0, y + 4, z));
                vertices.Add(new(0, y + 4, z + 4));
                vertices.Add(new(0, y + 3, z + 1));
                faces.Add(new(a, (short)(a + 1), (short)(a + 2), (short)(a + 3)));
            }

        var doc = RotatedPolyfaceDrawing(vertices, faces);
        var options = new DwgSceneOptions { ModelKey = "mesh", LengthUnit = "m" };
        _ = DwgSceneReader.Read(doc, options);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var scene = DwgSceneReader.Read(doc, options).Document;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        var geometry = Assert.Single(scene.Geometries);
        Assert.Equal(4 * faceCount, geometry.Vertices.Count);
        Assert.Equal(6 * faceCount, geometry.Indices.Count);
        for (int i = 0; i < faceCount; i++)
        {
            int a = 4 * i, j = 6 * i;
            Assert.Equal([a, a + 1, a + 3, a + 1, a + 2, a + 3], geometry.Indices.Skip(j).Take(6));
        }
        Assert.Equal(new Vector3d(0, 48, 0),
            Vector3d.Cross(geometry.Vertices[1] - geometry.Vertices[0], geometry.Vertices[3] - geometry.Vertices[0]));
        Assert.Equal(new Vector3d(0, 48, 0),
            Vector3d.Cross(geometry.Vertices[2] - geometry.Vertices[1], geometry.Vertices[3] - geometry.Vertices[1]));
        Assert.True(allocated < 1600L * faceCount, $"Rotated concave grid allocated {allocated} bytes.");
    }

    [Theory]
    [InlineData(0.0, 0.0)]
    [InlineData(0.1, 0.3)]
    public void PolyfaceInsert_KeepsInclinedConcaveGridOnFilteredPath(double offsetX, double offsetZ)
    {
        const int Columns = 100, Rows = 80;
        int faceCount = Columns * Rows;
        var vertices = new List<DwgPoint3D>(4 * faceCount);
        var faces = new List<DwgPolyfaceFace>(faceCount);
        for (int row = 0; row < Rows; row++)
            for (int column = 0; column < Columns; column++)
            {
                double x = offsetX + 6 * column, z = offsetZ + 6 * row;
                short a = (short)(vertices.Count + 1);
                vertices.Add(new(x, 0, z));
                vertices.Add(new(x + 4, 0, z + 4));
                vertices.Add(new(x + 4, 4, z + 4));
                vertices.Add(new(x + 3, 1, z + 3));
                faces.Add(new(a, (short)(a + 1), (short)(a + 2), (short)(a + 3)));
            }

        var doc = RotatedPolyfaceDrawing(vertices, faces, 0);
        var options = new DwgSceneOptions { ModelKey = "mesh", LengthUnit = "m" };
        _ = DwgSceneReader.Read(doc, options);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var scene = DwgSceneReader.Read(doc, options).Document;
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        var geometry = Assert.Single(scene.Geometries);
        Assert.Equal(4 * faceCount, geometry.Vertices.Count);
        Assert.Equal(6 * faceCount, geometry.Indices.Count);
        for (int i = 0; i < faceCount; i++)
        {
            int a = 4 * i, j = 6 * i;
            Assert.Equal([a, a + 1, a + 3, a + 1, a + 2, a + 3], geometry.Indices.Skip(j).Take(6));
        }
        var expected = new Vector3d(-48, 0, 24);
        Assert.True((Vector3d.Cross(geometry.Vertices[1] - geometry.Vertices[0],
            geometry.Vertices[3] - geometry.Vertices[0]) - expected).Length < 1e-9);
        Assert.True((Vector3d.Cross(geometry.Vertices[2] - geometry.Vertices[1],
            geometry.Vertices[3] - geometry.Vertices[1]) - expected).Length < 1e-9);
        Assert.True(allocated < 1000L * faceCount, $"Inclined concave grid allocated {allocated} bytes.");
    }

    private static DwgDocument RotatedPolyfaceDrawing(List<DwgPoint3D> vertices, List<DwgPolyfaceFace> faces,
        double rotation = Math.PI / 2)
    {
        const ulong model = 0x1F, block = 0x50;
        var mesh = new DwgEntity
        {
            Handle = 0x102, TypeCode = 0x1D, TypeName = "POLYLINE_PFACE", Kind = DwgEntityKind.PolyfaceMesh,
            IsModelSpace = false, OwnerHandle = block,
            PolyfaceMesh = new() { Vertices = vertices, Faces = faces },
        };
        var insert = new DwgEntity
        {
            Handle = 0x101, TypeCode = 0x07, TypeName = "INSERT", Kind = DwgEntityKind.Insert,
            OwnerHandle = model, BlockHeaderHandle = block,
            Geometry = [16, 16, 0, 2, 3, 4, rotation, 0, 0, 1, 1, 1, 0, 0],
        };
        return new DwgDocument("mesh.dwg", TestHeader, [mesh, insert], blocks:
        [
            new() { Handle = model, Name = "*Model_Space", OwnedEntityHandles = [0x101] },
            new() { Handle = block, Name = "Mesh", OwnedEntityHandles = [0x102] },
        ]);
    }

    private static SceneDocument PlacePolyface(DwgPoint3D[] corners, DwgPolyfaceFace face, double y,
        double sx = 1, double sy = 1, double sz = 1, double rotation = 0,
        double ex = 0, double ey = 0, double ez = 1)
    {
        const ulong model = 0x1F, block = 0x50;
        var mesh = new DwgEntity
        {
            Handle = 0x102, TypeCode = 0x1D, TypeName = "POLYLINE_PFACE", Kind = DwgEntityKind.PolyfaceMesh,
            IsModelSpace = false, OwnerHandle = block,
            PolyfaceMesh = new() { Vertices = corners, Faces = [face] },
        };
        var insert = new DwgEntity
        {
            Handle = 0x101, TypeCode = 0x07, TypeName = "INSERT", Kind = DwgEntityKind.Insert,
            OwnerHandle = model, BlockHeaderHandle = block,
            Geometry = [0, y, 0, sx, sy, sz, rotation, ex, ey, ez, 1, 1, 1, 0, 0],
        };
        var doc = new DwgDocument("mesh.dwg", TestHeader, [mesh, insert], blocks:
        [
            new() { Handle = model, Name = "*Model_Space", OwnedEntityHandles = [0x101] },
            new() { Handle = block, Name = "Mesh", OwnedEntityHandles = [0x102] },
        ]);
        return DwgSceneReader.Read(doc, new DwgSceneOptions { ModelKey = "mesh", LengthUnit = "m" }).Document;
    }

    [Fact]
    public void NestedInserts_ResolveLayerZeroByLayerSeparatelyFromByBlock()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing("nested-block-colors-ac1032.dwg"));
        var scene = DwgSceneReader.Read(doc, new DwgSceneOptions { LengthUnit = "m", ModelKey = "nested-block-colors" }).Document;
        Assert.Equal(17, scene.Instances.Count);

        var geometries = scene.Geometries.ToDictionary(g => g.Id);
        var lines = scene.Instances.ToDictionary(i => geometries[i.GeometryId].Vertices[0]);
        var red = new RgbaColor(255, 0, 0);
        var blue = new RgbaColor(0, 0, 255);
        var teal = new RgbaColor(25, 115, 169);
        var yellow = new RgbaColor(255, 255, 0);
        var cyan = new RgbaColor(0, 255, 255);
        var green = new RgbaColor(0, 255, 0);

        // Expected positions and colours are independently checked against the authored DXF.
        CheckBlock(12, 0, red, blue);
        CheckBlock(12, 10, red, red);
        CheckBlock(22, 0, teal, yellow);
        CheckBlock(22, 10, teal, teal);
        CheckLine(30, 0, cyan);

        void CheckBlock(double x, double y, RgbaColor layerColor, RgbaColor blockColor)
        {
            CheckLine(x, y, layerColor);
            CheckLine(x, y + 1, blockColor);
            CheckLine(x, y + 2, cyan);
            CheckLine(x, y + 3, green);
        }

        void CheckLine(double x, double y, RgbaColor color)
        {
            var line = lines[new Vector3d(x, y, 0)];
            Assert.Equal(color, line.Color);
            var geometry = geometries[line.GeometryId];
            Assert.Equal(SceneTopology.Lines, geometry.Topology);
            Assert.Equal([new Vector3d(x, y, 0), new Vector3d(x + 3, y, 0)], geometry.Vertices);
        }
    }

    [Fact]
    public void Insert_TransformsTiltedLwPolylineAfterApplyingItsOcs()
    {
        const ulong modelHandle = 0x1F;
        const ulong blockHandle = 0x50;
        var blocks = new DwgBlockInfo[]
        {
            new() { Handle = modelHandle, Name = "*Model_Space", OwnedEntityHandles = [0x101] },
            new() { Handle = blockHandle, Name = "Boundary", OwnedEntityHandles = [0x102] },
        };
        var entities = new DwgEntity[]
        {
            new()
            {
                Handle = 0x102,
                TypeCode = 0x4D,
                TypeName = "LWPOLYLINE",
                Kind = DwgEntityKind.Polyline,
                IsModelSpace = false,
                OwnerHandle = blockHandle,
                PolylineExtrusion = new DwgPoint3D(0, 0.6, 0.8),
                Geometry = [0, 5, 1, 2, 1, 4, 2, 0, 4, 3, 0],
            },
            new()
            {
                Handle = 0x101,
                TypeCode = 0x07,
                TypeName = "INSERT",
                Kind = DwgEntityKind.Insert,
                IsModelSpace = true,
                OwnerHandle = modelHandle,
                BlockHeaderHandle = blockHandle,
                Geometry = [10, 5, 0, 2, 3, 4, Math.PI / 2, 0, 0, 1, 1, 1, 0, 0],
            },
        };
        var doc = new DwgDocument("blocks.dwg", TestHeader, entities, blocks: blocks);
        var scene = DwgSceneReader.Read(doc, new DwgSceneOptions { ModelKey = "blocks.dwg" }).Document;
        var geometry = Assert.Single(scene.Geometries);
        Assert.Equal(SceneTopology.Lines, geometry.Topology);

        // Lift from OCS with (-x, 3 - 0.8*y, 4 + 0.6*y), scale, rotate 90 degrees, then translate.
        Vector3d[] expected =
        [
            new(5.8, 3, 20.8),
            new(2.2, 0, 17.2), // midpoint of the semicircle
            new(5.8, -3, 20.8),
            new(8.2, -3, 23.2),
        ];
        foreach (var point in expected)
        {
            Assert.Contains(geometry.Vertices, vertex => (vertex - point).Length < 1e-9);
        }
    }

    private static DwgDocument DrawingWithViewport(
        bool includePoints = false, bool freezeSurvey = false, bool includeUnfrozenContent = true, bool includeFaces = false, bool includeConstruction = false,
        DwgPoint3D? viewDirection = null, double constructionBaseX = 3, double[]? singleFace = null, bool missingClipBoundary = false, double paperX = 10,
        ulong? viewportLayerHandle = null, string? viewportLayerName = null, IReadOnlyList<DwgLayerInfo>? layers = null,
        bool deactivateViewport = false, bool includePaperMarker = false)
    {
        const ulong modelHandle = 0x1F;
        const ulong paperHandle = 0x20;
        bool includeThawedViewport = freezeSurvey && includeUnfrozenContent;

        var blocks = new DwgBlockInfo[]
        {
            new()
            {
                Handle = modelHandle,
                Name = "*Model_Space",
                LayoutHandle = 0x200,
                OwnedEntityHandles = singleFace is not null ? [0x110]
                    : includeFaces ? [0x101, 0x110, 0x111, 0x112]
                    : includeConstruction ? [0x101, 0x107, 0x108, 0x109, 0x10A, 0x10B]
                    : !includeUnfrozenContent ? [0x104, 0x105]
                    : includePoints ? [0x101, 0x104, 0x105] : [0x101],
            },
            new()
            {
                Handle = paperHandle,
                Name = "*Paper_Space",
                LayoutHandle = 0x201,
                OwnedEntityHandles = includeThawedViewport ? [0x102, 0x103, 0x106] : [0x102, 0x103],
            },
        };

        var layouts = new DwgLayoutInfo[]
        {
            new()
            {
                Handle = 0x200,
                Name = "Model",
                BlockHeaderHandle = modelHandle,
                IsModelSpace = true,
            },
            new()
            {
                Handle = 0x201,
                Name = "A102 - Plans",
                BlockHeaderHandle = paperHandle,
                OverallViewportHandle = 0x102,
                SheetViewportHandle = 0x102,
                ViewportHandles = includeThawedViewport ? [0x102, 0x103, 0x106] : [0x102, 0x103],
                IsModelSpace = false,
            },
        };

        var entities = new DwgEntity[]
        {
            // Long model-space horizontal line from X=-20 to X=20 along Y=0
            new()
            {
                Handle = 0x101,
                TypeCode = 0x13,
                TypeName = "LINE",
                Kind = DwgEntityKind.Line,
                IsModelSpace = true,
                OwnerHandle = modelHandle,
                ColorIndex = 7,
                Geometry = [-20.0, 0.0, 0.0, 20.0, 0.0, 0.0],
            },
            // Paper space overall viewport (#1, skipped as portal)
            new()
            {
                Handle = 0x102,
                TypeCode = 0x22,
                TypeName = "VIEWPORT",
                Kind = DwgEntityKind.Viewport,
                IsModelSpace = false,
                OwnerHandle = paperHandle,
                Viewport = new DwgViewportData
                {
                    Center = new DwgPoint3D(10, 5, 0),
                    Width = 30,
                    Height = 20,
                    ViewHeight = 20,
                    StatusFlags = 0,
                },
            },
            // Floating viewport centered on paper at (10, 5), paper box [8..12, 4..6], looking at model (0,0) with ViewHeight=2 -> 1:1 scale
            new()
            {
                Handle = 0x103,
                TypeCode = 0x22,
                TypeName = "VIEWPORT",
                Kind = DwgEntityKind.Viewport,
                IsModelSpace = false,
                OwnerHandle = paperHandle,
                LayerHandle = viewportLayerHandle,
                LayerName = viewportLayerName,
                Viewport = new DwgViewportData
                {
                    Center = new DwgPoint3D(paperX, 5, 0),
                    FrozenLayerHandles = freezeSurvey ? [0x55UL] : [],
                    Width = 4,
                    Height = 2,
                    ViewTarget = new DwgPoint3D(0, 0, 0),
                    ViewDirection = viewDirection ?? new DwgPoint3D(0, 0, 1),
                    ViewCenter = new DwgPoint2D(0, 0),
                    ViewHeight = 2,
                    StatusFlags = (missingClipBoundary ? 0x10000u : 0) | (deactivateViewport ? 0x20000u : 0),
                    ClipBoundaryHandle = missingClipBoundary ? 0x777UL : null,
                },
            },
        };

        if (includePaperMarker)
        {
            entities = [.. entities, new DwgEntity
            {
                Handle = 0x120,
                TypeCode = 0x13,
                TypeName = "LINE",
                Kind = DwgEntityKind.Line,
                IsModelSpace = false,
                OwnerHandle = paperHandle,
                Geometry = [30.0, 5.0, 0.0, 31.0, 5.0, 0.0],
            }];
        }

        if (!includeUnfrozenContent)
        {
            entities = entities.Where(entity => entity.Handle != 0x101).ToArray();
        }

        if (includeThawedViewport)
        {
            entities = [.. entities, new DwgEntity
            {
                Handle = 0x106,
                TypeCode = 0x22,
                TypeName = "VIEWPORT",
                Kind = DwgEntityKind.Viewport,
                OwnerHandle = paperHandle,
                Viewport = new DwgViewportData
                {
                    Center = new DwgPoint3D(20, 5, 0),
                    Width = 4,
                    Height = 2,
                    ViewDirection = new DwgPoint3D(0, 0, 1),
                    ViewHeight = 2,
                },
            }];
        }

        if (includePoints)
        {
            entities = [.. entities, Point(0x104, 1, 0.5, 1), Point(0x105, 2.25, 0.5, 3)];
        }

        if (includeConstruction)
        {
            var parallel = viewDirection ?? new DwgPoint3D(0, 0, 1);
            entities = [.. entities,
                Construction(0x107, DwgEntityKind.Ray, "Forward", [0, -0.5, 2, 1, 0, 0]),
                Construction(0x108, DwgEntityKind.XLine, "Through", [constructionBaseX, 0.5, 2, 1, 0, 0]),
                Construction(0x109, DwgEntityKind.Ray, "Away", [constructionBaseX, 0, 0, 1, 0, 0]),
                Construction(0x10A, DwgEntityKind.Ray, "Entering", [constructionBaseX, 0.75, 0, -1, 0, 0]),
                Construction(0x10B, DwgEntityKind.XLine, "ViewParallel", [0, 0, 0, parallel.X, parallel.Y, parallel.Z])];
        }

        if (includeFaces)
        {
            entities = [.. entities,
                Face(0x110, "Quad", 2, [-3, -0.75, 1, 1, -0.75, 1, 1, 0, 2, -3, 0, 2]),
                Face(0x111, "Triangle", 8, [-1, 0.25, 1, 1, 0.25, 1, 0, 0.75, 2, 0, 0.75, 2]),
                Face(0x112, "Hidden", 15, [-1, -0.75, 2, 1, -0.75, 2, 1, 0, 3, -1, 0, 3])];
        }

        if (singleFace is not null)
        {
            // Leave only the first edge visible so the viewport depends on its projection.
            entities = [.. entities.Where(e => e.Kind == DwgEntityKind.Viewport), Face(0x110, "Face", 14, singleFace)];
        }

        return new DwgDocument("sheets.dwg", TestHeader, entities, blocks: blocks, layouts: layouts, layers: layers);

        static DwgEntity Face(ulong handle, string layer, byte invisibleEdges, double[] geometry) => new()
        {
            Handle = handle, TypeCode = 0x1C, TypeName = "3DFACE", Kind = DwgEntityKind.Face3d,
            Geometry = geometry, FaceInvisibleEdges = invisibleEdges, LayerName = layer,
            OwnerHandle = modelHandle, IsModelSpace = true,
        };

        static DwgEntity Construction(ulong handle, DwgEntityKind kind, string layer, double[] geometry) => new()
        {
            Handle = handle,
            TypeCode = kind == DwgEntityKind.Ray ? (ushort)0x28 : (ushort)0x29,
            TypeName = kind == DwgEntityKind.Ray ? "RAY" : "XLINE",
            LayerName = layer,
            Kind = kind,
            Geometry = geometry,
            OwnerHandle = modelHandle,
            IsModelSpace = true,
        };

        static DwgEntity Point(ulong handle, double x, double y, int color) => new()
        {
            Handle = handle,
            TypeCode = 0x1B,
            TypeName = "POINT",
            Kind = DwgEntityKind.Point,
            IsModelSpace = true,
            OwnerHandle = modelHandle,
            LayerName = "Survey",
            LayerHandle = 0x55,
            ColorIndex = color,
            Geometry = [x, y, 3],
        };
    }

    [Fact]
    public void PaperSpaceLayoutAndViewport_ProjectAndClipModelSpaceGeometryIntoSheet()
    {
        var doc = DrawingWithViewport();
        var result = DwgSceneReader.Read(doc, new DwgSceneOptions
        {
            LengthUnit = "m",
            ModelKey = "sheets.dwg",
            IncludePaperSpace = true,
        });

        Assert.Equal(2, result.Sheets.Count);
        Assert.False(result.Sheets[0].IsModelSpace);
        Assert.Equal("A102 - Plans", result.Sheets[0].Name);
        Assert.True(result.Sheets[1].IsModelSpace);

        // Projected line inside viewport must be clipped strictly inside paper box X=[8..12], Y=5
        var sheetIds = result.Sheets[0].ElementIds.ToHashSet();
        var sheetGeomIds = result.Document.Instances
            .Where(i => sheetIds.Contains(i.ElementId))
            .Select(i => i.GeometryId)
            .ToHashSet();
        var sheetVerts = result.Document.Geometries
            .Where(g => sheetGeomIds.Contains(g.Id))
            .SelectMany(g => g.Vertices)
            .ToArray();

        Assert.True(sheetVerts.Length >= 2);
        Assert.All(sheetVerts, v =>
        {
            Assert.InRange(v.X, 7.999, 12.001);
            Assert.InRange(v.Y, 3.999, 6.001);
        });

        using var defaultStream = new MemoryStream();
        Export.DwgViewerExport.ExportToStream(doc, defaultStream);
        string defaultHtml = Encoding.UTF8.GetString(defaultStream.ToArray());
        Assert.Contains("\"initialSheet\":\"model\"", defaultHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("\"initial2DMode\":true", defaultHtml, StringComparison.Ordinal);

        using var autoStream = new MemoryStream();
        Export.DwgViewerExport.ExportToStream(doc, autoStream, new DwgViewerOptions { Mode = DwgViewerMode.Auto });
        string autoHtml = Encoding.UTF8.GetString(autoStream.ToArray());
        Assert.Contains("\"initialSheet\":\"sheet:201\"", autoHtml, StringComparison.Ordinal);
        Assert.Contains("\"initial2DMode\":true", autoHtml, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(1e18)]
    public void PaperSpaceViewport_ClipsRaysAndConstructionLinesWithoutExtendingModelSpace(double constructionBaseX)
    {
        var drawing = DrawingWithViewport(includeConstruction: true, constructionBaseX: constructionBaseX);
        var result = DwgSceneReader.Read(drawing, new DwgSceneOptions
        {
            ModelKey = "sheets.dwg", LengthUnit = "m", IncludePaperSpace = true,
        });

        var model = Assert.Single(result.Sheets, sheet => sheet.IsModelSpace);
        Assert.Single(result.Document.Instances, instance => model.ElementIds.Contains(instance.ElementId));
        var sheet = Assert.Single(result.Sheets, sheet => !sheet.IsModelSpace);
        var layers = result.Document.Elements.Where(e => sheet.ElementIds.Contains(e.Id)).ToDictionary(e => e.Category!);
        Assert.Equal(4, layers.Count);
        AssertSegment("Forward", new(10, 4.5, 0), new(12, 4.5, 0));
        AssertSegment("Through", new(8, 5.5, 0), new(12, 5.5, 0));
        AssertSegment("Entering", new(12, 5.75, 0), new(8, 5.75, 0));
        Assert.DoesNotContain("Away", layers.Keys);
        Assert.DoesNotContain("ViewParallel", layers.Keys);

        void AssertSegment(string layer, Vector3d from, Vector3d to)
        {
            var instance = Assert.Single(result.Document.Instances, i => i.ElementId == layers[layer].Id);
            var geometry = Assert.Single(result.Document.Geometries, g => g.Id == instance.GeometryId);
            Assert.Equal(SceneTopology.Lines, geometry.Topology);
            Assert.Collection(geometry.Vertices, p => Assert.Equal(from, p), p => Assert.Equal(to, p));
        }
    }

    [Theory]
    [InlineData(1, 2, 3)]
    [InlineData(2, 3, 6)]
    public void PaperSpaceViewport_OmitsXLineAlongTiltedViewDirection(double x, double y, double z)
    {
        double length = Math.Sqrt(x * x + y * y + z * z);
        var direction = new DwgPoint3D(x / length, y / length, z / length);
        var drawing = DrawingWithViewport(includeConstruction: true, viewDirection: direction);
        var result = DwgSceneReader.Read(drawing, new DwgSceneOptions
        {
            ModelKey = "sheets.dwg", LengthUnit = "m", IncludePaperSpace = true,
        });

        var sheet = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        var elements = result.Document.Elements.Where(e => sheet.ElementIds.Contains(e.Id));
        Assert.Contains(elements, e => e.Category == "Through");
        Assert.DoesNotContain(elements, e => e.Category == "ViewParallel");
    }

    [Fact]
    public void PaperSpaceViewport_UsesVisibleFaceEdgesNotTriangulation()
    {
        var result = DwgSceneReader.Read(DrawingWithViewport(includeFaces: true), new DwgSceneOptions
        {
            ModelKey = "sheets.dwg", LengthUnit = "m", IncludePaperSpace = true,
        });

        var geometries = result.Document.Geometries.ToDictionary(g => g.Id);
        var model = Assert.Single(result.Sheets, sheet => sheet.IsModelSpace);
        Assert.Equal(3, result.Document.Instances.Count(i =>
            model.ElementIds.Contains(i.ElementId) && geometries[i.GeometryId].Topology == SceneTopology.Triangles));
        var sheet = Assert.Single(result.Sheets, sheet => !sheet.IsModelSpace);
        var layers = result.Document.Elements.Where(e => sheet.ElementIds.Contains(e.Id)).ToDictionary(e => e.Category!);
        Assert.Equal(3, layers.Count);
        Assert.DoesNotContain("Hidden", layers.Keys);
        Assert.Equal([new(8, 4.25, 0), new(11, 4.25, 0), new(11, 5, 0), new(8, 5, 0)], Edges("Quad"));
        Assert.Equal([new(9, 5.25, 0), new(11, 5.25, 0), new(11, 5.25, 0), new(10, 5.75, 0)], Edges("Triangle"));

        IReadOnlyList<Vector3d> Edges(string layer)
        {
            var instance = Assert.Single(result.Document.Instances, i => i.ElementId == layers[layer].Id);
            var geometry = geometries[instance.GeometryId];
            Assert.Equal(SceneTopology.Lines, geometry.Topology);
            return geometry.Vertices;
        }
    }

    [Fact]
    public void PaperSpaceViewport_PolygonMeshBoundsWireAllocationsOnALargeGrid()
    {
        const int Size = 512;
        var vertices = new DwgPoint3D[Size * Size];
        for (int row = 0; row < Size; row++)
            for (int col = 0; col < Size; col++)
                vertices[row * Size + col] = new((col - Size / 2 + 0.5) / 4, (row - Size / 2 + 0.5) / 4, 1);
        var drawing = PolygonMeshViewportDrawing(16, Size, Size, vertices);
        var modelOnly = new DwgSceneOptions { ModelKey = "grid", LengthUnit = "m", IncludePaperSpace = false };
        var withPaper = new DwgSceneOptions { ModelKey = "grid", LengthUnit = "m", IncludePaperSpace = true };
        _ = DwgSceneReader.Read(drawing, modelOnly);
        _ = DwgSceneReader.Read(drawing, withPaper);

        long start = GC.GetAllocatedBytesForCurrentThread();
        var model = DwgSceneReader.Read(drawing, modelOnly);
        long modelBytes = GC.GetAllocatedBytesForCurrentThread() - start;
        start = GC.GetAllocatedBytesForCurrentThread();
        var result = DwgSceneReader.Read(drawing, withPaper);
        long paperBytes = GC.GetAllocatedBytesForCurrentThread() - start - modelBytes;

        var mesh = Assert.Single(result.Document.Geometries, g => g.Topology == SceneTopology.Triangles);
        Assert.Equal(Size * Size, mesh.Vertices.Count);
        Assert.Equal(6 * (Size - 1) * (Size - 1), mesh.Indices.Count);
        var control = Assert.Single(model.Document.Geometries, g => g.Topology == SceneTopology.Triangles);
        Assert.True(mesh.Vertices.SequenceEqual(control.Vertices));
        Assert.True(mesh.Indices.SequenceEqual(control.Indices));
        var wires = Assert.Single(result.Document.Geometries, g => g.Topology == SceneTopology.Lines);
        // The centred viewport cuts 8 horizontal wires into 17 segments each, and
        // 16 vertical wires into 9 segments each, including the clipped end segments.
        Assert.Equal(2 * (8 * 17 + 16 * 9), wires.Vertices.Count);
        Assert.Contains(new Vector3d(8, 4.125, 0), wires.Vertices);
        Assert.Contains(new Vector3d(8.125, 4, 0), wires.Vertices);
        // Leave room for the viewport segment list, but not a second buffer of
        // interior wires and a position-pair hash set for the whole grid.
        Assert.True(paperBytes < 520L * vertices.Length, $"Paper viewport allocated {paperBytes} extra bytes.");
    }

    [Fact]
    public void PaperSpaceViewport_PolygonMeshProjectsGridEdgesWithoutTriangulationDiagonalsOrDuplicates()
    {
        var drawing = PolygonMeshViewportDrawing(16, 2, 3,
            [new(-1, -0.75, 1), new(0, -0.75, 1), new(1, -0.75, 1),
                new(-1, 0, 1), new(0, 0, 1), new(1, 0, 1)]);
        var result = DwgSceneReader.Read(drawing, new DwgSceneOptions { ModelKey = "grid", LengthUnit = "m", IncludePaperSpace = true });
        var model = Assert.Single(result.Sheets, s => s.IsModelSpace);
        var modelInstance = Assert.Single(result.Document.Instances, i => model.ElementIds.Contains(i.ElementId));
        Assert.Equal(12, result.Document.Geometries.Single(g => g.Id == modelInstance.GeometryId).Indices.Count);
        var sheet = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        var projected = Assert.Single(result.Document.Instances, i => sheet.ElementIds.Contains(i.ElementId));
        var edges = result.Document.Geometries.Single(g => g.Id == projected.GeometryId);
        Assert.Equal(SceneTopology.Lines, edges.Topology);
        Assert.Equal(14, edges.Vertices.Count);
        var lines = edges.Vertices.Chunk(2).Select(pair =>
        {
            Assert.True(pair[0].X == pair[1].X || pair[0].Y == pair[1].Y);
            return pair[0].X < pair[1].X || (pair[0].X == pair[1].X && pair[0].Y < pair[1].Y)
                ? (pair[0], pair[1]) : (pair[1], pair[0]);
        }).ToHashSet();
        Assert.Equal(7, lines.Count);
        Assert.Contains((new Vector3d(10, 4.25, 0), new Vector3d(10, 5, 0)), lines);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void PaperSpaceViewport_PolygonMeshKeepsTheEdgeSharedWithACollapsedCell(bool collapsedFirst, bool transposed)
    {
        // Three rows of two: one rectangular cell, and one whose corners all lie on the line of its X = 0 side.
        DwgPoint3D[][] rows =
        [
            [new(-1, -0.75, 1), new(-1, 0, 1)],
            [new(0, -0.75, 1), new(0, 0, 1)],
            [new(0, -0.5, 1), new(0, -0.25, 1)],
        ];
        if (collapsedFirst)
            Array.Reverse(rows);
        DwgPoint3D[] vertices = transposed
            ? [.. Enumerable.Range(0, 2).SelectMany(column => rows.Select(row => row[column]))]
            : [.. rows.SelectMany(row => row)];

        AssertPolygonMeshPaperSegments(16, transposed ? 2 : 3, transposed ? 3 : 2, vertices,
            (new(9, 4.25, 0), new(10, 4.25, 0)), (new(10, 4.25, 0), new(10, 5, 0)),
            (new(10, 5, 0), new(9, 5, 0)), (new(9, 5, 0), new(9, 4.25, 0)));
    }

    [Theory]
    [InlineData(16)]
    [InlineData(48)]
    public void PaperSpaceViewport_PolygonMeshDrawsARepeatedSeamWireOnce(int flags)
    {
        // Two rings store the first column twice; with N closure the wrapping cell spans only a line.
        DwgPoint3D[] vertices =
        [
            new(-1, -0.75, 1), new(1, -0.75, 1), new(1, 0, 1), new(-1, 0, 1), new(-1, -0.75, 1),
            new(-0.5, -0.5, 1), new(0.5, -0.5, 1), new(0.5, -0.25, 1), new(-0.5, -0.25, 1), new(-0.5, -0.5, 1),
        ];

        AssertPolygonMeshPaperSegments(flags, 2, 5, vertices,
            (new(9, 4.25, 0), new(11, 4.25, 0)), (new(11, 4.25, 0), new(11, 5, 0)),
            (new(11, 5, 0), new(9, 5, 0)), (new(9, 5, 0), new(9, 4.25, 0)),
            (new(9.5, 4.5, 0), new(10.5, 4.5, 0)), (new(10.5, 4.5, 0), new(10.5, 4.75, 0)),
            (new(10.5, 4.75, 0), new(9.5, 4.75, 0)), (new(9.5, 4.75, 0), new(9.5, 4.5, 0)),
            (new(9, 4.25, 0), new(9.5, 4.5, 0)), (new(11, 4.25, 0), new(10.5, 4.5, 0)),
            (new(11, 5, 0), new(10.5, 4.75, 0)), (new(9, 5, 0), new(9.5, 4.75, 0)));
    }

    // Each expected segment appears exactly once, in either direction, in the sheet of DrawingWithViewport.
    private static void AssertPolygonMeshPaperSegments(int flags, int m, int n, DwgPoint3D[] vertices,
        params (Vector3d From, Vector3d To)[] expected)
    {
        var drawing = PolygonMeshViewportDrawing(flags, m, n, vertices);
        var result = DwgSceneReader.Read(drawing, new DwgSceneOptions { ModelKey = "grid", LengthUnit = "m", IncludePaperSpace = true });
        var sheet = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        var projected = Assert.Single(result.Document.Instances, i => sheet.ElementIds.Contains(i.ElementId));
        var edges = result.Document.Geometries.Single(g => g.Id == projected.GeometryId);
        Assert.Equal(SceneTopology.Lines, edges.Topology);
        Assert.Equal(expected.Length * 2, edges.Vertices.Count);
        var drawn = edges.Vertices.Chunk(2).Select(pair => (pair[0], pair[1])).ToHashSet();
        Assert.All(expected, segment => Assert.True(
            drawn.Contains((segment.From, segment.To)) || drawn.Contains((segment.To, segment.From)), segment.ToString()));
    }

    private static DwgDocument PolygonMeshViewportDrawing(int flags, int m, int n, DwgPoint3D[] vertices)
    {
        var original = DrawingWithViewport(singleFace: [-1, -0.75, 1, 1, -0.75, 1, 1, 0, 1, -1, 0, 1]);
        var mesh = new DwgEntity
        {
            Handle = 0x110, TypeCode = 0x1E, TypeName = "POLYLINE_MESH", Kind = DwgEntityKind.PolygonMesh,
            IsModelSpace = true, OwnerHandle = 0x1F, LayerName = "Face",
            PolygonMesh = new()
            {
                Flags = flags, MVertexCount = m, NVertexCount = n,
                Vertices = vertices, VertexFlags = Enumerable.Repeat((byte)64, vertices.Length).ToArray(),
            },
        };
        return new DwgDocument("sheets.dwg", TestHeader,
            [.. original.Entities.Where(e => e.Kind != DwgEntityKind.Face3d), mesh],
            blocks: original.Blocks, layouts: original.Layouts, layers: original.Layers);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // two triangles that repeat their third vertex; the fourth index holds the flag of the closing edge
    public void PaperSpaceViewport_PolyfaceUsesOnlyVisibleBoundaryEdges(bool triangles)
    {
        var original = DrawingWithViewport(singleFace: [-1, -0.75, 1, 1, -0.75, 1, 1, 0, 1, -1, 0, 1]);
        var mesh = new DwgEntity
        {
            Handle = 0x110, TypeCode = 0x1D, TypeName = "POLYLINE_PFACE", Kind = DwgEntityKind.PolyfaceMesh,
            IsModelSpace = true, OwnerHandle = 0x1F, LayerName = "Face",
            PolyfaceMesh = new()
            {
                Vertices = [new(-1, -0.75, 1), new(1, -0.75, 1), new(1, 0, 1), new(-1, 0, 1)],
                Faces = triangles ? [new(1, -2, 3, -3), new(-1, -3, 4, -4)] : [new(1, -2, -3, -4)],
            },
        };
        var drawing = new DwgDocument("sheets.dwg", TestHeader,
            [.. original.Entities.Where(e => e.Kind != DwgEntityKind.Face3d), mesh],
            blocks: original.Blocks, layouts: original.Layouts, layers: original.Layers);
        var result = DwgSceneReader.Read(drawing, new DwgSceneOptions { ModelKey = "mesh", LengthUnit = "m", IncludePaperSpace = true });
        var model = Assert.Single(result.Sheets, s => s.IsModelSpace);
        var modelInstance = Assert.Single(result.Document.Instances, i => model.ElementIds.Contains(i.ElementId));
        Assert.Equal(6, result.Document.Geometries.Single(g => g.Id == modelInstance.GeometryId).Indices.Count);
        var sheet = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        var projected = Assert.Single(result.Document.Instances, i => sheet.ElementIds.Contains(i.ElementId));
        var edges = result.Document.Geometries.Single(g => g.Id == projected.GeometryId);
        Assert.Equal(SceneTopology.Lines, edges.Topology);
        Assert.Equal([new(9, 4.25, 0), new(11, 4.25, 0)], edges.Vertices);
    }

    [Theory]
    [InlineData((ushort)0x0C, "VERTEX_MESH")]
    [InlineData((ushort)0x0D, "VERTEX_PFACE")]
    [InlineData((ushort)0x0E, "VERTEX_PFACE_FACE")]
    public void Read_TheRecordsOfAMeshAreNotContentOfAPaperSheet(ushort typeCode, string typeName)
    {
        const ulong model = 0x1F, paper = 0x20;
        var mesh = new DwgEntity
        {
            Handle = 0x110, TypeCode = 0x1D, TypeName = "POLYLINE_PFACE", Kind = DwgEntityKind.PolyfaceMesh,
            IsModelSpace = true, OwnerHandle = model,
            PolyfaceMesh = new() { Vertices = [new(0, 0, 0), new(1, 0, 0), new(0, 1, 0)], Faces = [new(1, 2, 3, 0)] },
        };
        // The mesh owns the record, so it belongs to no space of its own.
        var record = new DwgEntity
        {
            Handle = 0x111, TypeCode = typeCode, TypeName = typeName, Kind = DwgEntityKind.Vertex, OwnerHandle = mesh.Handle,
            IsModelSpace = false,
        };
        var label = new DwgEntity
        {
            Handle = 0x112, TypeCode = 0x01, TypeName = "TEXT", Kind = DwgEntityKind.Text, IsModelSpace = true, OwnerHandle = model,
            Text = "Label", Geometry = [0, 0, 0, 1, 0],
        };
        var drawing = new DwgDocument("mesh.dwg", TestHeader, [mesh, record, label],
            blocks: [new() { Handle = model, Name = "*Model_Space", LayoutHandle = 0x200 }, new() { Handle = paper, Name = "*Paper_Space", LayoutHandle = 0x201 }],
            layouts:
            [
                new() { Handle = 0x200, Name = "Model", BlockHeaderHandle = model, IsModelSpace = true },
                new() { Handle = 0x201, Name = "Layout1", BlockHeaderHandle = paper },
            ]);

        var result = DwgSceneReader.Read(drawing, new DwgSceneOptions { ModelKey = "mesh", LengthUnit = "m", IncludePaperSpace = true });

        Assert.DoesNotContain(result.Sheets, sheet => !sheet.IsModelSpace);
        Assert.Null(Assert.Single(result.Annotations).SheetKey);   // there is no sheet to put it on
        Assert.DoesNotContain(result.Document.Elements, element => element.SourceId == "111");
        Assert.Single(result.Document.Instances);
    }

    [Fact]
    public void Read_MeshOnlyPaperLayoutWithAnEmptyViewportClearsTheModelAnnotationKey()
    {
        const ulong model = 0x1F, paper = 0x20;
        // The paper layout's only content is the vertex record of a model-space mesh, far from the viewport's view.
        var mesh = new DwgEntity
        {
            Handle = 0x110, TypeCode = 0x1D, TypeName = "POLYLINE_PFACE", Kind = DwgEntityKind.PolyfaceMesh,
            IsModelSpace = true, OwnerHandle = model,
            PolyfaceMesh = new() { Vertices = [new(100, 100, 0), new(101, 100, 0), new(100, 101, 0)], Faces = [new(1, 2, 3, 0)] },
        };
        var record = new DwgEntity
        {
            Handle = 0x111, TypeCode = 0x0D, TypeName = "VERTEX_PFACE", Kind = DwgEntityKind.Vertex, OwnerHandle = mesh.Handle,
            IsModelSpace = false,
        };
        var sheetViewport = new DwgEntity
        {
            Handle = 0x102, TypeCode = 0x22, TypeName = "VIEWPORT", Kind = DwgEntityKind.Viewport, IsModelSpace = false, OwnerHandle = paper,
            Viewport = new DwgViewportData { Center = new DwgPoint3D(10, 5, 0), Width = 30, Height = 20, ViewHeight = 20, StatusFlags = 0 },
        };
        var activeViewport = new DwgEntity
        {
            Handle = 0x103, TypeCode = 0x22, TypeName = "VIEWPORT", Kind = DwgEntityKind.Viewport, IsModelSpace = false, OwnerHandle = paper,
            Viewport = new DwgViewportData { Center = new DwgPoint3D(10, 5, 0), Width = 4, Height = 2, ViewHeight = 2, StatusFlags = 0 },
        };
        // The text anchor lies far outside the viewport's view of the origin.
        var label = new DwgEntity
        {
            Handle = 0x112, TypeCode = 0x01, TypeName = "TEXT", Kind = DwgEntityKind.Text, IsModelSpace = true, OwnerHandle = model,
            Text = "Far", Geometry = [100, 100, 0, 1, 0],
        };
        var drawing = new DwgDocument("mesh-viewport.dwg", TestHeader, [mesh, record, sheetViewport, activeViewport, label],
            blocks: [new() { Handle = model, Name = "*Model_Space", LayoutHandle = 0x200 }, new() { Handle = paper, Name = "*Paper_Space", LayoutHandle = 0x201 }],
            layouts:
            [
                new() { Handle = 0x200, Name = "Model", BlockHeaderHandle = model, IsModelSpace = true },
                new()
                {
                    Handle = 0x201, Name = "Layout1", BlockHeaderHandle = paper,
                    OverallViewportHandle = 0x102, SheetViewportHandle = 0x102, ViewportHandles = [0x102, 0x103],
                },
            ]);

        var result = DwgSceneReader.Read(drawing, new DwgSceneOptions { ModelKey = "mesh", LengthUnit = "m", IncludePaperSpace = true });

        Assert.Empty(result.Sheets);
        Assert.Null(result.InitialSheetKey);
        Assert.Null(Assert.Single(result.Annotations).SheetKey);   // the "model" sheet was not returned, so its key is cleared
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PaperSpaceViewport_AFaceEdgeProjectedToAPointDoesNotCreateAnInitialPaperSheet(bool touchesCorner)
    {
        var drawing = DrawingWithViewport(singleFace: touchesCorner
            ? [-3, 0, 0, -2, 1, 0, -1, 1.5, 1, -1, 1.5, 1]
            : [0, 0, 0, 0, 0, 2, 1, 0.5, 2, 1, 0.5, 2]);
        var result = DwgSceneReader.Read(drawing, new DwgSceneOptions
        {
            ModelKey = "sheets.dwg", LengthUnit = "m", IncludePaperSpace = true,
        });

        Assert.Single(result.Document.Instances);
        Assert.DoesNotContain(result.Sheets, sheet => !sheet.IsModelSpace);
        using var stream = new MemoryStream();
        Export.DwgViewerExport.ExportToStream(drawing, stream, new DwgViewerOptions { Mode = DwgViewerMode.Auto });
        Assert.DoesNotContain("\"initial2DMode\":true", Encoding.UTF8.GetString(stream.ToArray()), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(3, false)]
    [InlineData(1e18, false)]
    [InlineData(1e18, true)]
    public void PaperSpaceViewport_ClipsLongFaceEdgeToBothViewportBoundaries(double extent, bool vertical)
    {
        var drawing = DrawingWithViewport(singleFace: vertical
            ? [0, extent, 0, 0, -extent, 0, 1, 0.5, 2, 1, 0.5, 2]
            : [-extent, 0, 0, extent, 0, 0, 1, 0.5, 2, 1, 0.5, 2]);
        var result = DwgSceneReader.Read(drawing, new DwgSceneOptions
        {
            ModelKey = "sheets.dwg", LengthUnit = "m", IncludePaperSpace = true,
        });

        var sheet = Assert.Single(result.Sheets, sheet => !sheet.IsModelSpace);
        var instance = Assert.Single(result.Document.Instances, i => sheet.ElementIds.Contains(i.ElementId));
        var geometry = Assert.Single(result.Document.Geometries, g => g.Id == instance.GeometryId);
        Assert.Equal(SceneTopology.Lines, geometry.Topology);
        Vector3d[] expected = vertical ? [new(10, 6, 0), new(10, 4, 0)] : [new(8, 5, 0), new(12, 5, 0)];
        Assert.Equal(expected, geometry.Vertices);
    }

    [Fact]
    public void PaperSpaceViewport_ClipsLongFaceEdgeWithoutExtendingItsInteriorEndpoint()
    {
        var drawing = DrawingWithViewport(singleFace: [1e18, 1e18, 0, 0.5, 0.25, 0, 1, 0.5, 2, 1, 0.5, 2]);
        var result = DwgSceneReader.Read(drawing, new DwgSceneOptions
        {
            ModelKey = "sheets.dwg", LengthUnit = "m", IncludePaperSpace = true,
        });

        var sheet = Assert.Single(result.Sheets, sheet => !sheet.IsModelSpace);
        var instance = Assert.Single(result.Document.Instances, i => sheet.ElementIds.Contains(i.ElementId));
        var geometry = Assert.Single(result.Document.Geometries, g => g.Id == instance.GeometryId);
        Assert.Equal([new(11.25, 6, 0), new(10.5, 5.25, 0)], geometry.Vertices);
    }

    [Fact]
    public void PaperSpaceViewport_ProjectsSingleVisibleModelPointAndKeepsItsColour()
    {
        var result = DwgSceneReader.Read(DrawingWithViewport(includePoints: true), new DwgSceneOptions
        {
            LengthUnit = "m",
            ModelKey = "sheets.dwg",
            IncludePaperSpace = true,
        });

        var sheet = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        var model = Assert.Single(result.Sheets, s => s.IsModelSpace);
        var geometries = result.Document.Geometries.ToDictionary(g => g.Id);
        var points = result.Document.Instances.Where(i => geometries[i.GeometryId].Topology == SceneTopology.Points).ToArray();
        var modelPoints = points.Where(i => model.ElementIds.Contains(i.ElementId)).ToArray();
        Assert.Equal(2, modelPoints.Length);

        var projection = Assert.Single(points, i => sheet.ElementIds.Contains(i.ElementId));
        var projected = geometries[projection.GeometryId];
        Assert.Equal(new Vector3d(11, 5.5, 0), Assert.Single(projected.Vertices));
        Assert.Empty(projected.Indices);
        Assert.Equal("Survey", Assert.Single(result.Document.Elements, e => e.Id == projection.ElementId).Category);
        var source = Assert.Single(modelPoints, i => geometries[i.GeometryId].Vertices[0].X == 1);
        Assert.NotNull(source.Color);
        Assert.Equal(source.Color, projection.Color);
    }

    [Theory]
    [InlineData(1e16)]
    [InlineData(-1e16)]
    public void PaperSpaceViewport_ClipsPointsBeforeRoundingLargeSheetCoordinates(double paperX)
    {
        var drawing = DrawingWithViewport(includePoints: true, includeUnfrozenContent: false, paperX: paperX);
        var result = DwgSceneReader.Read(drawing, new DwgSceneOptions
        {
            LengthUnit = "m", ModelKey = "sheets.dwg", IncludePaperSpace = true,
        });

        var sheet = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        var model = Assert.Single(result.Sheets, s => s.IsModelSpace);
        var projection = Assert.Single(result.Document.Instances, i => sheet.ElementIds.Contains(i.ElementId));
        var geometry = Assert.Single(result.Document.Geometries, g => g.Id == projection.GeometryId);
        Assert.Equal(SceneTopology.Points, geometry.Topology);
        Assert.Equal(new Vector3d(paperX + 1, 5.5, 0), Assert.Single(geometry.Vertices));
        Assert.Equal(2, result.Document.Instances.Count(i => model.ElementIds.Contains(i.ElementId)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1e16)]
    [InlineData(-1e16)]
    public void PaperSpaceViewport_ClipsGeometryAndLabelsBeforeRoundingSheetCoordinates(double paperX)
    {
        var fixture = DrawingWithViewport();
        DwgEntity[] entities =
        [
            Assert.Single(fixture.Entities, e => e.Handle == 0x102),
            new() { Handle = 0x103, OwnerHandle = 0x20, IsModelSpace = false,
                Kind = DwgEntityKind.Viewport, TypeName = "VIEWPORT", TypeCode = 0x22,
                Viewport = new DwgViewportData
                {
                    Center = new(paperX, 5, 0), Width = 14, Height = 8, ViewHeight = 8,
                    ViewDirection = new(0, 0, 1),
                },
            },
            new() { Handle = 0x101, OwnerHandle = 0x1F, Kind = DwgEntityKind.Line,
                TypeName = "LINE", TypeCode = 0x13, LayerName = "Edge", Geometry = [7, -1, 0, 7, 1, 0] },
            new() { Handle = 0x110, OwnerHandle = 0x1F, Kind = DwgEntityKind.Line,
                TypeName = "LINE", TypeCode = 0x13, LayerName = "Outside line", Geometry = [7.5, -1, 0, 7.5, 1, 0] },
            new() { Handle = 0x111, OwnerHandle = 0x1F, Kind = DwgEntityKind.XLine,
                TypeName = "XLINE", TypeCode = 0x29, LayerName = "Outside xline", Geometry = [7.5, 0, 0, 0, 1, 0] },
            new() { Handle = 0x112, OwnerHandle = 0x1F, Kind = DwgEntityKind.Solid,
                TypeName = "SOLID", TypeCode = 0x1F, LayerName = "Outside fill",
                Geometry = [7.25, 0, 0, 7.75, 0, 0, 7.25, 1, 0, 7.25, 1, 0] },
            new() { Handle = 0x113, OwnerHandle = 0x1F, Kind = DwgEntityKind.Text,
                TypeName = "TEXT", TypeCode = 0x01, Text = "At the edge", Geometry = [7, 1, 0, 1, 0] },
            new() { Handle = 0x114, OwnerHandle = 0x1F, Kind = DwgEntityKind.Text,
                TypeName = "TEXT", TypeCode = 0x01, Text = "Outside", Geometry = [7.5, 1, 0, 1, 0] },
        ];
        var drawing = new DwgDocument("rectangle-edge.dwg", TestHeader, entities, blocks: fixture.Blocks, layouts: fixture.Layouts);
        var result = DwgSceneReader.Read(drawing, new DwgSceneOptions
        {
            LengthUnit = "m", ModelKey = "sheets.dwg", IncludePaperSpace = true,
        });

        var paper = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        var model = Assert.Single(result.Sheets, s => s.IsModelSpace);
        var projected = result.Document.Elements.Where(e => paper.ElementIds.Contains(e.Id)).Select(e => e.Category);
        Assert.Equal("Edge", Assert.Single(projected));
        Assert.Contains(result.Document.Elements, e => model.ElementIds.Contains(e.Id) && e.Category == "Outside line");
        Assert.Contains(result.Document.Elements, e => model.ElementIds.Contains(e.Id) && e.Category == "Outside fill");
        Assert.Equal("At the edge", Assert.Single(result.Annotations, a => a.SheetKey == paper.Key).Text);
        Assert.Contains(result.Annotations, a => a.SheetKey == model.Key && a.Text == "Outside");
    }

    [Theory]
    [InlineData(1e16, 7, 12.5)]
    [InlineData(-1e16, 7, -12.5)]
    [InlineData(1e16, 5, 8.928571428571427)] // Largest double below the exact half-width, 125/14.
    public void PaperSpaceViewport_KeepsLinesAndAnchorsOnZoomedRectangleEdge(double paperX, double width, double modelX)
    {
        var fixture = DrawingWithViewport();
        double outsideX = Math.CopySign(Math.BitIncrement(Math.Abs(modelX)), modelX);
        var entities = new DwgEntity[]
        {
            Assert.Single(fixture.Entities, e => e.Handle == 0x102),
            new() { Handle = 0x103, OwnerHandle = 0x20, IsModelSpace = false, Kind = DwgEntityKind.Viewport, TypeName = "VIEWPORT", TypeCode = 0x22,
                Viewport = new DwgViewportData
                {
                    Center = new(paperX, 5, 0), Width = width, Height = 7, ViewHeight = 25, ViewDirection = new(0, 0, 1),
                },
            },
            new() { Handle = 0x101, OwnerHandle = 0x1F, Kind = DwgEntityKind.Line,
                TypeName = "LINE", TypeCode = 0x13, LayerName = "Edge line", Geometry = [modelX, -1, 0, modelX, 1, 0] },
            new() { Handle = 0x110, OwnerHandle = 0x1F, Kind = DwgEntityKind.XLine,
                TypeName = "XLINE", TypeCode = 0x29, LayerName = "Edge xline", Geometry = [modelX, 0, 0, 0, 1, 0] },
            new() { Handle = 0x111, OwnerHandle = 0x1F, Kind = DwgEntityKind.Point,
                TypeName = "POINT", TypeCode = 0x1B, LayerName = "Edge point", Geometry = [modelX, 1, 0] },
            new() { Handle = 0x113, OwnerHandle = 0x1F, Kind = DwgEntityKind.Line,
                TypeName = "LINE", TypeCode = 0x13, LayerName = "Outside line", Geometry = [outsideX, -1, 0, outsideX, 1, 0] },
            new() { Handle = 0x112, OwnerHandle = 0x1F, Kind = DwgEntityKind.Text,
                TypeName = "TEXT", TypeCode = 0x01, Text = "Edge label", Geometry = [modelX, -1, 0, 1, 0] },
        };
        var drawing = new DwgDocument("zoomed-line-edge.dwg", TestHeader, entities, blocks: fixture.Blocks, layouts: fixture.Layouts);
        var result = DwgSceneReader.Read(drawing, new DwgSceneOptions
        {
            ModelKey = "zoomed-line-edge", LengthUnit = "m", IncludePaperSpace = true,
        });
        var paper = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        Assert.Contains(result.Annotations, a => a.SheetKey == paper.Key && a.Text == "Edge label");
        var layers = result.Document.Elements.Where(e => paper.ElementIds.Contains(e.Id))
            .Select(e => e.Category).Order(StringComparer.Ordinal);
        Assert.Equal<string?>(["Edge line", "Edge point", "Edge xline"], layers);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1e16, false)]
    [InlineData(-1e16, false)]
    public void PaperSpaceViewport_SelectsTheSheetOnlyForARepresentableFill(double paperX, bool visible)
    {
        var fixture = DrawingWithViewport();
        var entities = new DwgEntity[]
        {
            Assert.Single(fixture.Entities, e => e.Handle == 0x102),
            new() { Handle = 0x103, OwnerHandle = 0x20, IsModelSpace = false, Kind = DwgEntityKind.Viewport, TypeName = "VIEWPORT", TypeCode = 0x22,
                Viewport = new DwgViewportData
                {
                    Center = new(paperX, 0, 0), Width = 1, Height = 8, ViewHeight = 8, ViewDirection = new(0, 0, 1),
                },
            },
            new() { Handle = 0x101, OwnerHandle = 0x1F, Kind = DwgEntityKind.Solid,
                TypeName = "SOLID", TypeCode = 0x1F,
                Geometry = [-0.4, -1, 0, 0.4, -1, 0, -0.4, 1, 0, -0.4, 1, 0] },
        };
        var drawing = new DwgDocument("collapsed-paper-fill.dwg", TestHeader, entities, blocks: fixture.Blocks, layouts: fixture.Layouts);
        var result = DwgSceneReader.Read(drawing, new DwgSceneOptions
        {
            ModelKey = "collapsed-paper-fill", LengthUnit = "m", IncludePaperSpace = true,
        });
        if (!visible)
        {
            Assert.DoesNotContain(result.Sheets, s => !s.IsModelSpace);
            Assert.Null(result.InitialSheetKey);
            return;
        }

        var paper = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        Assert.Equal(paper.Key, result.InitialSheetKey);
        var fill = Assert.Single(result.Document.Instances, i => paper.ElementIds.Contains(i.ElementId));
        var geom = Assert.Single(result.Document.Geometries, g => g.Id == fill.GeometryId);
        Assert.Equal(SceneTopology.Triangles, geom.Topology);
        Assert.Equal<double>([-0.4, 0.4], geom.Vertices.Select(v => v.X).Distinct().Order());
    }

    [Theory]
    [InlineData(-1e-20, 0)]
    [InlineData(1, double.NaN)]
    public void PaperSpaceViewport_FallsBackForLegacyMasksWithInvalidPlanes(double normalZ, double elevation)
    {
        var fixture = DrawingWithViewport();
        var blocks = new DwgBlockInfo[]
        {
            Assert.Single(fixture.Blocks, b => b.Handle == 0x1F),
            new() { Handle = 0x20, Name = "*Paper_Space", LayoutHandle = 0x201, OwnedEntityHandles = [0x102, 0x103, 0x111] },
        };
        var entities = new DwgEntity[]
        {
            Assert.Single(fixture.Entities, e => e.Handle == 0x102),
            new() { Handle = 0x103, OwnerHandle = 0x20, IsModelSpace = false, Kind = DwgEntityKind.Viewport, TypeName = "VIEWPORT", TypeCode = 0x22,
                Viewport = new DwgViewportData
                {
                    Center = new(0, 0, 0), Width = 10, Height = 10, ViewHeight = 10, ViewDirection = new(0, 0, 1),
                    StatusFlags = 0x10000, ClipBoundaryHandle = 0x111,
                },
            },
            new() { Handle = 0x111, OwnerHandle = 0x20, IsModelSpace = false,
                Kind = DwgEntityKind.Polyline, TypeName = "POLYLINE_2D", TypeCode = 0x0F,
                Geometry = [1, elevation, 1, -2, 0, 4, -2, 0, 4, 2, 0, 1, 2, 0], PolylineExtrusion = new(0, 0, normalZ),
            },
            new() { Handle = 0x101, OwnerHandle = 0x1F, Kind = DwgEntityKind.Line,
                TypeName = "LINE", TypeCode = 0x13, LayerName = "Positive X", Geometry = [2, -1, 0, 2, 1, 0] },
            new() { Handle = 0x112, OwnerHandle = 0x1F, Kind = DwgEntityKind.Line,
                TypeName = "LINE", TypeCode = 0x13, LayerName = "Negative X", Geometry = [-2, -1, 0, -2, 1, 0] },
        };
        var drawing = new DwgDocument("invalid-legacy-mask.dwg", TestHeader, entities, blocks: blocks, layouts: fixture.Layouts);
        var result = DwgSceneReader.Read(drawing, new DwgSceneOptions
        {
            ModelKey = "invalid-legacy-mask", LengthUnit = "m", IncludePaperSpace = true,
        });
        var paper = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        var projected = result.Document.Elements.Where(e => paper.ElementIds.Contains(e.Id)
            && e.TypeName == "VIEWPORT_CONTENT").Select(e => e.Category).Order(StringComparer.Ordinal).ToArray();
        Assert.Single(result.Diagnostics, d => d.Code == "unsupported-viewport-clip");
        Assert.Collection(projected,
            layer => Assert.Equal("Negative X", layer),
            layer => Assert.Equal("Positive X", layer));
    }

    [Theory]
    [InlineData(24, 12, true)]
    [InlineData(25, 12.5, true)]
    [InlineData(-25, -12.5, true)]
    [InlineData(0, 12.500000000000002, false)]
    [InlineData(25.000000000000004, 0, false)]
    public void PaperSpaceViewport_KeepsPointsOnZoomedRectangleEdges(double x, double y, bool visible)
    {
        var fixture = DrawingWithViewport();
        var entities = new DwgEntity[]
        {
            Assert.Single(fixture.Entities, e => e.Handle == 0x102),
            new() { Handle = 0x103, OwnerHandle = 0x20, IsModelSpace = false,
                Kind = DwgEntityKind.Viewport, TypeName = "VIEWPORT", TypeCode = 0x22,
                Viewport = new DwgViewportData
                {
                    Center = new(10, 16, 0), Width = 14, Height = 7, ViewHeight = 25,
                    ViewDirection = new(0, 0, 1),
                },
            },
            new() { Handle = 0x101, OwnerHandle = 0x1F, Kind = DwgEntityKind.Point,
                TypeName = "POINT", TypeCode = 0x1B, Geometry = [x, y, 0],
            },
        };
        var drawing = new DwgDocument("point-edge.dwg", TestHeader, entities, blocks: fixture.Blocks, layouts: fixture.Layouts);
        var result = DwgSceneReader.Read(drawing, new DwgSceneOptions
        {
            ModelKey = "point-edge", LengthUnit = "m", IncludePaperSpace = true,
        });
        if (!visible)
        {
            Assert.DoesNotContain(result.Sheets, s => !s.IsModelSpace);
            return;
        }

        var paper = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        var projected = Assert.Single(result.Document.Instances, i => paper.ElementIds.Contains(i.ElementId));
        var geometry = Assert.Single(result.Document.Geometries, g => g.Id == projected.GeometryId);
        Assert.Equal(SceneTopology.Points, geometry.Topology);
        const double zoom = 7.0 / 25.0;
        Assert.Equal(new Vector3d(10 + x * zoom, 16 + y * zoom, 0), Assert.Single(geometry.Vertices));
    }

    [Theory]
    [InlineData(1, true, false)]
    [InlineData(1, true, true)]
    [InlineData(3, false, false)]
    public void PaperSpaceViewport_KeepsSheetWithOnlyProjectedAnnotations(double x, bool visible, bool hasRegion)
    {
        var fixture = DrawingWithViewport();
        var label = new DwgEntity
        {
            Handle = 0x101, OwnerHandle = 0x1F, Kind = DwgEntityKind.Text,
            TypeName = "TEXT", TypeCode = 0x01, Text = "Sheet note", Geometry = [x, 0, 0, 0.5, 0],
        };
        DwgEntity[] entities = [.. fixture.Entities.Where(e => e.Handle != 0x101), label];
        if (hasRegion)
        {
            entities = [.. entities, new DwgEntity
            {
                Handle = 0x121, OwnerHandle = 0x20, IsModelSpace = false,
                Kind = DwgEntityKind.Unknown, TypeName = "REGION", TypeCode = 0x25,
            }];
        }

        var drawing = new DwgDocument("annotation-sheet.dwg", TestHeader, entities, blocks: fixture.Blocks, layouts: fixture.Layouts);
        var result = DwgSceneReader.Read(drawing, new DwgSceneOptions
        {
            LengthUnit = "m", ModelKey = "annotation-sheet", IncludePaperSpace = true,
        });

        // A "model" key is kept only while a Model sheet is returned; otherwise it names nothing.
        string? modelKey = result.Sheets.Any(sheet => sheet.Key == "model") ? "model" : null;
        Assert.Contains(result.Annotations, a => a.SheetKey == modelKey && a.Text == "Sheet note");
        if (!visible)
        {
            Assert.DoesNotContain(result.Sheets, sheet => !sheet.IsModelSpace);
            Assert.Single(result.Annotations);
            return;
        }

        var paper = Assert.Single(result.Sheets, sheet => !sheet.IsModelSpace);
        Assert.Equal(paper.Key, result.InitialSheetKey);
        Assert.Empty(result.Document.Instances);
        if (hasRegion)
        {
            var region = Assert.Single(result.Document.Elements, e => e.TypeName == "REGION");
            Assert.Equal(region.Id, Assert.Single(paper.ElementIds));
        }
        else
        {
            Assert.Empty(paper.ElementIds);
        }

        var bounds = Assert.IsType<BoundingBox3d>(paper.PaperBounds);
        Assert.Equal(new Vector3d(8, 4, 0), bounds.Min);
        Assert.Equal(new Vector3d(12, 6, 0), bounds.Max);
        var projected = Assert.Single(result.Annotations, a => a.SheetKey == paper.Key);
        Assert.Equal("Sheet note", projected.Text);
        Assert.Equal(new Vector3d(11, 5, 0), projected.Position);

        using var stream = new MemoryStream();
        Export.DwgViewerExport.ExportToStream(drawing, stream, new DwgViewerOptions { Mode = DwgViewerMode.Auto });
        string html = Encoding.UTF8.GetString(stream.ToArray());
        Assert.Contains("\"initialSheet\":\"sheet:201\"", html, StringComparison.Ordinal);
        Assert.Contains("\"initial2DMode\":true", html, StringComparison.Ordinal);
    }

    [Fact]
    public void PaperSpaceViewport_KeepsSheetWhenAllProjectedGeometryIsFrozen()
    {
        var doc = DrawingWithViewport(includePoints: true, freezeSurvey: true, includeUnfrozenContent: false);
        var result = DwgSceneReader.Read(doc, new DwgSceneOptions
        {
            LengthUnit = "m",
            ModelKey = "sheets.dwg",
            IncludePaperSpace = true,
        });

        var paper = Assert.Single(result.Sheets, sheet => !sheet.IsModelSpace);
        Assert.Equal(paper.Key, result.InitialSheetKey);
        Assert.Empty(paper.ElementIds);
        var bounds = Assert.IsType<BoundingBox3d>(paper.PaperBounds);
        Assert.Equal(new Vector3d(8, 4, 0), bounds.Min);
        Assert.Equal(new Vector3d(12, 6, 0), bounds.Max);
        var model = Assert.Single(result.Sheets, sheet => sheet.IsModelSpace);
        Assert.Equal(2, model.ElementIds.Count);
        Assert.Equal(2, result.Document.Instances.Count);

        using var stream = new MemoryStream();
        Export.DwgViewerExport.ExportToStream(doc, stream, new DwgViewerOptions { Mode = DwgViewerMode.Auto });
        string html = Encoding.UTF8.GetString(stream.ToArray());
        Assert.Contains("\"initialSheet\":\"sheet:201\"", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1e-12)]
    [InlineData(1e-15)]
    public void PaperSpaceViewport_PreservesTextWithANonzeroSideViewBaseline(double angle)
    {
        var fixture = DrawingWithViewport(viewDirection: new DwgPoint3D(1, 0, 0));
        var entities = fixture.Entities.Where(e => e.Handle != 0x101).Concat(new DwgEntity[]
        {
            new() { Handle = 0x101, OwnerHandle = 0x1F, Kind = DwgEntityKind.Line, TypeName = "LINE",
                TypeCode = 0x13, LayerName = "Guide", Geometry = [0, -1, 0, 1 / Math.Tan(angle), 0, 0] },
            new() { Handle = 0x111, OwnerHandle = 0x1F, Kind = DwgEntityKind.Text, TypeName = "TEXT",
                TypeCode = 0x01, Text = "Guide label", Geometry = [0, -1, 0, 1, angle] },
        }).ToArray();
        var drawing = new DwgDocument("small-annotation-angle.dwg", TestHeader, entities,
            blocks: fixture.Blocks, layouts: fixture.Layouts);
        var scene = DwgSceneReader.Read(drawing, new DwgSceneOptions
        {
            ModelKey = "small-annotation-angle", LengthUnit = "m", IncludePaperSpace = true
        });
        var paper = Assert.Single(scene.Sheets, s => !s.IsModelSpace);
        var line = Assert.Single(scene.Document.Instances, i => paper.ElementIds.Contains(i.ElementId));
        var geometry = Assert.Single(scene.Document.Geometries, g => g.Id == line.GeometryId);
        Assert.Equal([new(9, 5, 0), new(10, 5, 0)], geometry.Vertices);
        Assert.Contains(scene.Annotations, a => a.SheetKey == "model" && a.Text == "Guide label");
        var label = Assert.Single(scene.Annotations, a => a.SheetKey == paper.Key && a.Text == "Guide label");
        Assert.Equal(geometry.Vertices[0], label.Position);
        Assert.Equal(0, label.RotationRadians, 12);
    }

    [Fact]
    public void PaperSpaceViewport_ClipsNativeConcaveMasksWithOrWithoutFrozenLayers()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing("concave-viewport-ac1032.dwg"));
        var viewports = doc.Entities.Where(e => e.Viewport?.ViewHeight == 10)
            .Select(e => e.Viewport!).OrderBy(v => v.Center.X).ToArray();
        Assert.Equal(3, viewports.Length);
        Assert.All(viewports[..2], v =>
        {
            ulong handle = Assert.IsType<ulong>(v.ClipBoundaryHandle);
            Assert.Equal("LWPOLYLINE", Assert.Single(doc.Entities, e => e.Handle == handle).TypeName);
        });
        Assert.Empty(viewports[0].FrozenLayerHandles);
        Assert.Single(viewports[1].FrozenLayerHandles);
        Assert.Null(viewports[2].ClipBoundaryHandle);

        var result = DwgSceneReader.Read(doc, new DwgSceneOptions
        {
            LengthUnit = "m", ModelKey = "concave-viewport", IncludePaperSpace = true,
        });
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "unsupported-viewport-clip");
        var sheet = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        var geometry = result.Document.Geometries.ToDictionary(g => g.Id);
        var elements = result.Document.Elements.ToDictionary(e => e.Id);
        var projected = result.Document.Instances.Where(i => sheet.ElementIds.Contains(i.ElementId)
            && elements[i.ElementId].TypeName == "VIEWPORT_CONTENT").ToArray();
        Vector3d[] Vertices(string layer, SceneTopology topology) => projected
            .Where(i => elements[i.ElementId].Category == layer && geometry[i.GeometryId].Topology == topology)
            .SelectMany(i => geometry[i.GeometryId].Vertices).ToArray();

        var lines = Vertices("Crossing", SceneTopology.Lines);
        Assert.Equal(new double[] { 0, 3, 7, 10, 15, 18, 22, 25, 30, 40 }, lines.Select(p => p.X).Order());
        Assert.All(lines, p => Assert.Equal(6, p.Y));
        Assert.Equal(new double[] { 0, 3, 7, 10, 30, 40 },
            Vertices("Frozen", SceneTopology.Lines).Select(p => p.X).Order());
        Assert.Equal(new double[] { 1, 16, 31, 35 },
            Vertices("Points", SceneTopology.Points).Select(p => p.X).Order());

        var triangles = Vertices("Fill", SceneTopology.Triangles).Chunk(3).ToArray();
        foreach (var (left, area) in new[] { (0, 72d), (15, 72d), (30, 100d) })
        {
            double total = 0;
            foreach (var triangle in triangles.Where(t => t[0].X >= left && t[0].X <= left + 10))
            {
                var (a, b, c) = (triangle[0], triangle[1], triangle[2]);
                total += ((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) / 2;
                Assert.All(triangle, p =>
                {
                    Assert.InRange(p.X, left - 1e-10, left + 10 + 1e-10);
                    Assert.InRange(p.Y, -1e-10, 10 + 1e-10);
                });
                if (left != 30)
                    Assert.True(triangle.Max(p => p.Y) <= 3 + 1e-10
                        || triangle.Max(p => p.X) <= left + 3 + 1e-10
                        || triangle.Min(p => p.X) >= left + 7 - 1e-10);
            }
            Assert.Equal(area, total, 9);
        }
    }

    [Fact]
    public void PaperSpaceViewport_TextRotationMatchesTheProjectedSpatialBaseline()
    {
        var drawing = DwgDocument.Open(TestFiles.PublicDrawing("tilted-text-viewport-ac1032.dwg"));
        var authored = Assert.Single(drawing.Entities, e => e.PlainText == "Raised");
        Assert.Equal(new DwgPoint3D(0, -1, 0), authored.TextExtrusion);
        Assert.Equal(Math.Atan2(4, 3), authored.Geometry![4], 12);

        var result = DwgSceneReader.Read(drawing, new DwgSceneOptions
        {
            ModelKey = "tilted-text-viewport", LengthUnit = "m", IncludePaperSpace = true,
        });
        var sheet = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        var raised = result.Annotations.Where(a => a.SheetKey == sheet.Key && a.Text == "Raised")
            .OrderBy(a => a.Position.X).ToArray();
        Assert.Equal(3, raised.Length);
        Assert.Equal([5d, 20d, 35d], raised.Select(a => a.Position.X));
        Assert.All(raised, a => Assert.Equal(1d, a.Height));

        var geometries = result.Document.Geometries.ToDictionary(g => g.Id);
        var guideIds = result.Document.Elements.Where(e => e.Category == "Guides" && sheet.ElementIds.Contains(e.Id))
            .Select(e => e.Id).ToHashSet();
        var guides = result.Document.Instances.Where(i => guideIds.Contains(i.ElementId))
            .Select(i => geometries[i.GeometryId].Vertices).OrderBy(v => v[0].X).ToArray();
        Assert.Equal(3, guides.Length);
        for (int i = 0; i < raised.Length; i++)
        {
            var d = guides[i][1] - guides[i][0];
            Assert.Equal(Math.Atan2(d.Y, d.X), raised[i].RotationRadians, 12);
        }

        var parallel = result.Annotations.Where(a => a.SheetKey == sheet.Key && a.Text == "Along view").ToArray();
        Assert.Equal(2, parallel.Length);
        Assert.DoesNotContain(parallel, a => a.Position.X is > 15 and < 25);
        var frozen = result.Annotations.Where(a => a.SheetKey == sheet.Key && a.Text == "Frozen").ToArray();
        Assert.Equal(2, frozen.Length);
        Assert.DoesNotContain(frozen, a => a.Position.X > 30);
        Assert.Contains(result.Annotations, a => a.Text == "Raised" && a.SheetKey != sheet.Key && a.RotationRadians == 0);
    }

    [Fact]
    public void PaperSpaceViewport_MTextProjectsItsStoredBaselineWithoutMovingItsAnchor()
    {
        var fixture = DrawingWithViewport(viewDirection: new(0, -1, 0));
        var entities = fixture.Entities.Concat(new DwgEntity[]
        {
            new()
            {
                Handle = 0x121, OwnerHandle = 0x1F, Kind = DwgEntityKind.MText,
                TypeName = "MTEXT", TypeCode = 0x2C, Text = "Tilted",
                Geometry = [1, 0.75, -0.5, 1, 0, 0, 1], MTextXAxis = new(0.6, 0, 0.8),
            },
        }).ToArray();
        var drawing = new DwgDocument("mtext-orientation.dwg", TestHeader, entities,
            blocks: fixture.Blocks, layouts: fixture.Layouts);
        var result = DwgSceneReader.Read(drawing, new DwgSceneOptions
        {
            ModelKey = "mtext-orientation", LengthUnit = "m", IncludePaperSpace = true,
        });
        var sheet = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        var projected = Assert.Single(result.Annotations, a => a.SheetKey == sheet.Key && a.Text == "Tilted");
        Assert.Equal(new Vector3d(11, 4.5, 0), projected.Position);
        Assert.Equal(Math.Atan2(4, 3), projected.RotationRadians, 12);
        var model = Assert.Single(result.Annotations, a => a.SheetKey != sheet.Key && a.Text == "Tilted");
        Assert.Equal(new Vector3d(1, 0.75, -0.5), model.Position);
        Assert.Equal(0d, model.RotationRadians);
    }

    [Theory]
    [InlineData(1, 0, 1)]
    [InlineData(1e308, 0, 1)]
    [InlineData(1e308, Math.PI / 4, 1)]
    [InlineData(double.Epsilon, 0, 0.25)]
    public void PaperSpaceViewport_MTextDirectionMagnitudeDoesNotAffectBlockProjection(
        double magnitude, double blockRotation, double blockZScale)
    {
        var fixture = DrawingWithViewport(viewDirection: new(0, -1, 0));
        const ulong blockHandle = 0x50;
        double component = 0.8 * magnitude;
        DwgEntity[] entities =
        [
            .. fixture.Entities,
            new() { Handle = 0x121, OwnerHandle = blockHandle, IsModelSpace = false, Kind = DwgEntityKind.MText,
                TypeName = "MTEXT", TypeCode = 0x2C, Text = "Block note",
                Geometry = [0, 0, 0, 0.5, Math.PI / 4, 0, 1], MTextXAxis = new(component, component, component) },
            new() { Handle = 0x122, OwnerHandle = blockHandle, IsModelSpace = false, Kind = DwgEntityKind.Line,
                TypeName = "LINE", TypeCode = 0x13, LayerName = "Note guide",
                Geometry = [0, 0, 0, 1, 1, 1] },
            new() { Handle = 0x123, OwnerHandle = 0x1F, BlockHeaderHandle = blockHandle, Kind = DwgEntityKind.Insert,
                TypeName = "INSERT", TypeCode = 0x07,
                Geometry = [0, 0, 0, 4, 4, blockZScale, blockRotation, 0, 0, 1, 1, 1, 0, 0] },
        ];
        DwgBlockInfo[] blocks = [.. fixture.Blocks,
            new DwgBlockInfo { Handle = blockHandle, Name = "Notes", OwnedEntityHandles = [0x121, 0x122] }];
        var drawing = new DwgDocument("mtext-block-direction.dwg", TestHeader, entities, blocks: blocks, layouts: fixture.Layouts);
        var result = DwgSceneReader.Read(drawing, new DwgSceneOptions
        {
            ModelKey = "mtext-block-direction", LengthUnit = "m", IncludePaperSpace = true,
        });
        var paper = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        var guide = Assert.Single(result.Document.Elements, e => paper.ElementIds.Contains(e.Id) && e.Category == "Note guide");
        var instance = Assert.Single(result.Document.Instances, i => i.ElementId == guide.Id);
        var line = Assert.Single(result.Document.Geometries, g => g.Id == instance.GeometryId);
        Assert.Equal(2, line.Vertices.Count);
        var direction = line.Vertices[1] - line.Vertices[0];
        var projected = Assert.Single(result.Annotations, a => a.SheetKey == paper.Key && a.Text == "Block note");
        Assert.Equal(line.Vertices[0], projected.Position);
        Assert.Equal(Math.Atan2(direction.Y, direction.X), projected.RotationRadians, 12);

        using var stream = new MemoryStream();
        Export.DwgViewerExport.ExportToStream(drawing, stream, new DwgViewerOptions { Mode = DwgViewerMode.Auto });
        Assert.Contains("Block note", Encoding.UTF8.GetString(stream.ToArray()), StringComparison.Ordinal);
    }

    [Fact]
    public void PaperSpaceViewport_MTextFallsBackToItsPlanarRotationForANonFiniteAxis()
    {
        var fixture = DrawingWithViewport(viewDirection: new(0, -1, 0));
        DwgEntity[] entities =
        [
            .. fixture.Entities,
            new() { Handle = 0x121, OwnerHandle = 0x1F, Kind = DwgEntityKind.MText, TypeName = "MTEXT",
                TypeCode = 0x2C, Text = "Planar fallback", Geometry = [0, 0, 0, 0.5, 0, 0, 1],
                MTextXAxis = new(double.NaN, 0, 0.8) },
        ];
        var drawing = new DwgDocument("invalid-mtext-axis.dwg", TestHeader, entities, blocks: fixture.Blocks, layouts: fixture.Layouts);
        var result = DwgSceneReader.Read(drawing, new DwgSceneOptions
        {
            ModelKey = "invalid-mtext-axis", LengthUnit = "m", IncludePaperSpace = true,
        });
        var paper = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        var model = Assert.Single(result.Annotations, a => a.SheetKey == "model" && a.Text == "Planar fallback");
        var projected = Assert.Single(result.Annotations, a => a.SheetKey == paper.Key && a.Text == "Planar fallback");
        Assert.Equal(0d, model.RotationRadians);
        Assert.Equal(0d, projected.RotationRadians);
    }

    [Fact]
    public void PaperSpaceViewport_DimensionLabelUsesItsProjectedOcsXAxis()
    {
        var fixture = DrawingWithViewport(viewDirection: new(1, 1, 1));
        var entities = fixture.Entities.Append(new DwgEntity
        {
            Handle = 0x121, OwnerHandle = 0x1F, IsModelSpace = true, Kind = DwgEntityKind.Dimension,
            TypeName = "DIMENSION_LINEAR", TypeCode = 0x15,
            Dimension = new DwgDimensionData { UserText = "Projected dimension" },
        }).ToArray();
        var drawing = new DwgDocument("dimension-orientation.dwg", TestHeader, entities,
            blocks: fixture.Blocks, layouts: fixture.Layouts);

        var result = DwgSceneReader.Read(drawing, new DwgSceneOptions { ModelKey = "dimension-orientation", LengthUnit = "m", IncludePaperSpace = true });
        var sheet = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        var annotation = Assert.Single(result.Annotations, a => a.SheetKey == sheet.Key);
        Assert.Equal("Projected dimension", annotation.Text);
        Assert.Equal(-5 * Math.PI / 6, annotation.RotationRadians, 12);
    }

    [Fact]
    public void PaperSpaceViewport_ClipsBothOrientationsOfARotatedEllipse()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing("ellipse-viewport-ac1032.dwg"));
        var viewports = doc.Entities.Where(e => e.Viewport?.ViewHeight == 10)
            .Select(e => e.Viewport!).OrderBy(v => v.Center.X).ToArray();
        Assert.Equal(3, viewports.Length);
        for (int i = 0; i < 2; i++)
        {
            var outline = Assert.Single(doc.Entities, e => e.Handle == viewports[i].ClipBoundaryHandle);
            Assert.Equal(DwgEntityKind.Ellipse, outline.Kind);
            Assert.Equal(0.5, outline.Geometry![6]);
            Assert.Equal(i == 0 ? 1 : -1, outline.Geometry[11]);
        }
        Assert.Empty(viewports[0].FrozenLayerHandles);
        Assert.Single(viewports[1].FrozenLayerHandles);
        Assert.Null(viewports[2].ClipBoundaryHandle);

        var result = DwgSceneReader.Read(doc, new DwgSceneOptions
        {
            LengthUnit = "m", ModelKey = "ellipse-viewport", IncludePaperSpace = true,
        });
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "unsupported-viewport-clip");
        var sheet = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        var geometry = result.Document.Geometries.ToDictionary(g => g.Id);
        var elements = result.Document.Elements.ToDictionary(e => e.Id);
        var projected = result.Document.Instances.Where(i => sheet.ElementIds.Contains(i.ElementId)
            && elements[i.ElementId].TypeName == "VIEWPORT_CONTENT").ToArray();
        Vector3d[] Vertices(string layer) => projected.Where(i => elements[i.ElementId].Category == layer)
            .SelectMany(i => geometry[i.GeometryId].Vertices).ToArray();

        var lines = Vertices("Crossing").OrderBy(p => p.X).ToArray();
        Assert.Equal(6, lines.Length);
        Assert.All(lines, p => Assert.Equal(8, p.Y, 10));
        Assert.Equal(30, lines[4].X);
        Assert.Equal(40, lines[5].X);
        Assert.Equal(lines[0].X + 15, lines[2].X, 10);
        Assert.Equal(lines[1].X + 15, lines[3].X, 10);
        Assert.Equal(4, Vertices("Frozen").Length);
        Assert.DoesNotContain(Vertices("Frozen"), p => p.X is > 15 and < 25);

        Assert.Collection(Vertices("Points").Select(p => p.X).Order(),
            x => Assert.Equal(7.5, x), x => Assert.Equal(22.5, x),
            x => Assert.Equal(37.5, x), x => Assert.Equal(39.8, x, 10));
        var area = new double[3];
        foreach (var face in Vertices("Fill").Chunk(3))
        {
            var (a, b, c) = (face[0], face[1], face[2]);
            int window = (int)(a.X / 15);
            area[window] += ((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) / 2;
            if (window < 2)
                Assert.All(face, p => Assert.InRange(EllipseEquation(p, 5 + 15 * window), 0, 1 + 1e-10));
        }
        double inscribedArea = 32 * 5 * 2.5 * Math.Sin(Math.Tau / 64);
        Assert.Equal(inscribedArea, area[0], 9);
        Assert.Equal(inscribedArea, area[1], 9);
        Assert.Equal(100, area[2], 9);
        for (int i = 0; i < 4; i++)
            Assert.InRange(EllipseEquation(lines[i], i < 2 ? 5 : 20), 0.997, 1 + 1e-10);

        static double EllipseEquation(Vector3d paper, double center)
        {
            double x = paper.X - center, y = paper.Y - 5;
            double u = (4 * x + 3 * y) / 25, v = (-3 * x + 4 * y) / 12.5;
            return u * u + v * v;
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0.5)]
    [InlineData(5e-10)]
    [InlineData(8.881784197001252e-16)]
    public void PaperSpaceViewport_OpenEllipticalMaskUsesTheRectangularFallback(double gap)
    {
        var point = new DwgEntity
        {
            Handle = 0x101, OwnerHandle = 0x1F, Kind = DwgEntityKind.Point, TypeName = "POINT",
            TypeCode = 0x1B, LayerName = "Probe", Geometry = [4.5, 4.5, 0],
        };
        var result = RenderEllipticalViewport(0, 4, 0, 0.75, Math.Tau - gap, point);
        var sheet = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        var projected = result.Document.Elements.Any(e => sheet.ElementIds.Contains(e.Id) && e.TypeName == "VIEWPORT_CONTENT");
        bool fallback = result.Diagnostics.Any(d => d.Code == "unsupported-viewport-clip");
        Assert.True(projected == (gap > 0) && fallback == (gap > 0),
            $"Gap {gap:R}; fallback warning={fallback}; point in rectangular corner projected={projected}.");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1e15)]
    public void PaperSpaceViewport_HatchMatchesTheVisibleThinEllipticalMask(double paperX)
    {
        var hatch = new DwgEntity
        {
            Handle = 0x101, OwnerHandle = 0x1F, Kind = DwgEntityKind.Hatch, TypeName = "HATCH", TypeCode = 0x4E,
            LayerName = "Probe", Hatch = new DwgHatchData
            {
                IsSolidFill = true, Loops = [new DwgHatchLoop { Flags = 3, Points = [new(-6, -6), new(6, -6), new(6, 6), new(-6, 6)] }],
            },
        };
        var result = RenderEllipticalViewport(paperX, 4, 3, 0.05, Math.Tau, hatch);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "unsupported-viewport-clip");
        var sheet = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        var elems = result.Document.Elements.ToDictionary(e => e.Id);
        var geoms = result.Document.Geometries.ToDictionary(g => g.Id);
        var instances = result.Document.Instances.Where(i => sheet.ElementIds.Contains(i.ElementId)).ToArray();
        var border = Assert.Single(instances, i => elems[i.ElementId].TypeName == "ELLIPSE");
        var fill = Assert.Single(instances, i => elems[i.ElementId].TypeName == "VIEWPORT_CONTENT"
            && geoms[i.GeometryId].Topology == SceneTopology.Triangles);
        var contour = geoms[border.GeometryId].Vertices;
        var translation = (fill.Transform ?? Transform3d.Identity).Translation - new Vector3d(paperX, 0, 0);
        var fillVertices = geoms[fill.GeometryId].Vertices.Select(vertex => vertex + translation);
        double outlineArea = 0;
        int negativeWedges = 0;
        for (int i = 0; i < contour.Count; i++)
        {
            var a = contour[i];
            var b = contour[(i + 1) % contour.Count];
            double wedge = ((a.X - paperX) * b.Y - (b.X - paperX) * a.Y) / 2;
            outlineArea += wedge;
            if (wedge < 0) negativeWedges++;
        }
        double fillArea = fillVertices.Chunk(3).Sum(t =>
            ((t[1].X - t[0].X) * (t[2].Y - t[0].Y) - (t[2].X - t[0].X) * (t[1].Y - t[0].Y)) / 2);
        Assert.True(Math.Abs(fillArea - outlineArea) < 1e-9,
            $"Visible outline area={outlineArea:R}; projected hatch area={fillArea:R}; reversed wedges={negativeWedges}.");
    }

    private static DwgSceneResult RenderEllipticalViewport(
        double paperX, double mx, double my, double ratio, double end, DwgEntity subject)
    {
        var fixture = DrawingWithViewport();
        var blocks = new DwgBlockInfo[]
        {
            Assert.Single(fixture.Blocks, b => b.Handle == 0x1F),
            new() { Handle = 0x20, Name = "*Paper_Space", LayoutHandle = 0x201, OwnedEntityHandles = [0x102, 0x103, 0x111] },
        };
        var entities = new DwgEntity[]
        {
            Assert.Single(fixture.Entities, e => e.Handle == 0x102),
            new() { Handle = 0x103, OwnerHandle = 0x20, IsModelSpace = false, Kind = DwgEntityKind.Viewport, TypeName = "VIEWPORT", TypeCode = 0x22,
                Viewport = new DwgViewportData
                {
                    Center = new(paperX, 0, 0), Width = 10, Height = 10, ViewHeight = 10, ViewDirection = new(0, 0, 1),
                    StatusFlags = 0x10000, ClipBoundaryHandle = 0x111,
                },
            },
            new() { Handle = 0x111, OwnerHandle = 0x20, IsModelSpace = false, Kind = DwgEntityKind.Ellipse, TypeName = "ELLIPSE", TypeCode = 0x23,
                Geometry = [paperX, 0, 0, mx, my, 0, ratio, 0, end, 0, 0, 1],
            },
            subject,
        };
        var doc = new DwgDocument("ellipse-clip.dwg", TestHeader, entities, blocks: blocks, layouts: fixture.Layouts);
        return DwgSceneReader.Read(doc, new DwgSceneOptions
        {
            ModelKey = "ellipse-clip", LengthUnit = "m", IncludePaperSpace = true,
        });
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(129, false)]
    [InlineData(1, true)]
    public void PaperSpaceViewport_ClipsBulgesOnClosingSegmentsInEitherOcsDirection(int startVertexCopies, bool legacy)
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing("bulged-viewport-ac1032.dwg"));
        var viewports = doc.Entities.Where(e => e.Viewport?.ViewHeight == 10)
            .Select(e => e.Viewport!).OrderBy(v => v.Center.X).ToArray();
        Assert.Equal(3, viewports.Length);
        Assert.Null(viewports[2].ClipBoundaryHandle);
        for (int i = 0; i < 2; i++)
        {
            var border = Assert.Single(doc.Entities, e => e.Handle == viewports[i].ClipBoundaryHandle);
            Assert.Equal(0x4D, border.TypeCode);
            Assert.Equal(new double[] { 1, 0, (i == 0 ? 5 : -20), 0, 0, (i == 0 ? 5 : -20), 10, 1 }, border.Geometry);
            Assert.Equal(i == 0 ? 1 : -1, border.PolylineExtrusion?.Z ?? 1);
        }

        if (startVertexCopies > 1 || legacy)
        {
            // Legacy POLYLINE_2D has the same assembled OCS vertex/bulge payload.
            var borders = viewports[..2].Select(viewport => viewport.ClipBoundaryHandle!.Value).ToHashSet();
            doc = new DwgDocument("variant-bulge-mask.dwg", doc.FileHeader, doc.Entities.Select(entity =>
            {
                if (!borders.Contains(entity.Handle)) return entity;
                var g = entity.Geometry!;
                var start = g[2..5];
                return new DwgEntity
                {
                    Handle = entity.Handle, OwnerHandle = entity.OwnerHandle, IsModelSpace = false,
                    LayerName = entity.LayerName, LayerHandle = entity.LayerHandle, ColorIndex = entity.ColorIndex,
                    TypeCode = legacy ? (ushort)0x0F : entity.TypeCode, TypeName = legacy ? "POLYLINE_2D" : entity.TypeName,
                    Kind = entity.Kind, PolylineExtrusion = entity.PolylineExtrusion,
                    // Repeated start vertices leave the rendered semicircle unchanged.
                    Geometry = [.. g[..2], .. Enumerable.Range(0, startVertexCopies).SelectMany(_ => start), .. g[5..]],
                };
            }).ToArray(), layers: doc.Layers, blocks: doc.Blocks, layouts: doc.Layouts);
        }

        var result = DwgSceneReader.Read(doc, new DwgSceneOptions
        {
            LengthUnit = "m", ModelKey = "bulged-viewport", IncludePaperSpace = true,
        });
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "unsupported-viewport-clip");
        var sheet = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        var geometries = result.Document.Geometries.ToDictionary(g => g.Id);
        var elements = result.Document.Elements.ToDictionary(e => e.Id);
        var projected = result.Document.Instances.Where(i => sheet.ElementIds.Contains(i.ElementId)
            && elements[i.ElementId].TypeName == "VIEWPORT_CONTENT").ToArray();
        Vector3d[] Vertices(string layer) => projected.Where(i => elements[i.ElementId].Category == layer)
            .SelectMany(i => geometries[i.GeometryId].Vertices.Select(v =>
                v + (i.Transform ?? Transform3d.Identity).Translation)).ToArray();

        var lines = Vertices("Crossing").OrderBy(p => p.X).ToArray();
        Assert.Equal(6, lines.Length);
        Assert.All(lines, p => Assert.Equal(8, p.Y, 10));
        Assert.InRange(lines[0].X, 1 - 1e-9, 1.01);
        Assert.Equal(5, lines[1].X, 10);
        Assert.Equal(20, lines[2].X, 10);
        Assert.InRange(lines[3].X, 23.99, 24 + 1e-9);
        Assert.Equal(30, lines[4].X, 10);
        Assert.Equal(40, lines[5].X, 10);
        Assert.Equal(new double[] { 0, 5, 30, 40 }, Vertices("Frozen").Select(p => p.X).Order());
        Assert.Equal(new double[] { 3, 22, 33, 37 }, Vertices("Points").Select(p => p.X).Order());

        var area = new double[3];
        foreach (var t in Vertices("Fill").Chunk(3))
        {
            var (a, b, c) = (t[0], t[1], t[2]);
            area[(int)(a.X / 15)] += ((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) / 2;
        }
        double semicircle = 18 * 25 * Math.Sin(Math.PI / 36);
        Assert.Equal(semicircle, area[0], 9);
        Assert.Equal(semicircle, area[1], 9);
        Assert.Equal(100, area[2], 9);
    }

    [Fact]
    public void PaperSpaceViewport_ClipsCircularMasksInEitherOcsDirection()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing("circle-viewport-ac1032.dwg"));
        var viewports = doc.Entities.Where(e => e.Viewport?.ViewHeight == 10)
            .Select(e => e.Viewport!).OrderBy(v => v.Center.X).ToArray();
        Assert.Equal(3, viewports.Length);
        Assert.Null(viewports[2].ClipBoundaryHandle);
        for (int i = 0; i < 2; i++)
        {
            var circle = Assert.Single(doc.Entities, e => e.Handle == viewports[i].ClipBoundaryHandle);
            Assert.Equal(DwgEntityKind.Circle, circle.Kind);
            Assert.Equal(i == 0 ? 5 : -20, circle.Geometry![0]);
            Assert.Equal(i == 0 ? 1 : -1, circle.CircularExtrusion?.Z ?? 1);
        }
        Assert.Empty(viewports[0].FrozenLayerHandles);
        Assert.Single(viewports[1].FrozenLayerHandles);

        var result = DwgSceneReader.Read(doc, new DwgSceneOptions
        {
            LengthUnit = "m", ModelKey = "circle-viewport", IncludePaperSpace = true,
        });
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "unsupported-viewport-clip");
        var sheet = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        var geometry = result.Document.Geometries.ToDictionary(g => g.Id);
        var elements = result.Document.Elements.ToDictionary(e => e.Id);
        var projected = result.Document.Instances.Where(i => sheet.ElementIds.Contains(i.ElementId)
            && elements[i.ElementId].TypeName == "VIEWPORT_CONTENT").ToArray();
        Vector3d[] Vertices(string layer) => projected.Where(i => elements[i.ElementId].Category == layer)
            .SelectMany(i => geometry[i.GeometryId].Vertices).ToArray();

        var lines = Vertices("Crossing").OrderBy(p => p.X).ToArray();
        Assert.Equal(6, lines.Length);
        Assert.All(lines, p => Assert.Equal(8, p.Y, 10));
        for (int i = 0; i < 2; i++)
        {
            double center = 5 + i * 15;
            // Exact circle chord endpoints are ±4. The visible inscribed outline stops slightly inside.
            Assert.InRange(lines[2 * i].X, center - 4 - 1e-10, center - 3.99);
            Assert.InRange(lines[2 * i + 1].X, center + 3.99, center + 4 + 1e-10);
        }
        Assert.Equal(new Vector3d(30, 8, 0), lines[4]);
        Assert.Equal(new Vector3d(40, 8, 0), lines[5]);
        Assert.Equal(new double[] { 0, 10, 30, 40 }, Vertices("Frozen").Select(p => p.X).Order());
        Assert.Equal(new double[] { 4, 19, 34, 39.5 }, Vertices("Points").Select(p => p.X).Order());

        var triangles = Vertices("Fill").Chunk(3);
        var areas = new double[3];
        foreach (var triangle in triangles)
        {
            var (a, b, c) = (triangle[0], triangle[1], triangle[2]);
            int window = (int)(a.X / 15);
            double area = ((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) / 2;
            areas[window] += area;
            if (window < 2)
                Assert.All(triangle, p =>
                {
                    double dx = p.X - (5 + window * 15), dy = p.Y - 5;
                    Assert.InRange(dx * dx + dy * dy, 0, 25 + 1e-9);
                });
        }
        double disk = 32 * 25 * Math.Sin(Math.Tau / 64);
        Assert.Equal(disk, areas[0], 9);
        Assert.Equal(disk, areas[1], 9);
        Assert.Equal(100, areas[2], 9);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(-1, 1)]
    [InlineData(-1, 9)]
    public void PaperSpaceViewport_CircleMaskKeepsPointsOnTheVisibleOutline(double normalZ, int vertex)
    {
        var (outline, _) = RenderCircularViewport(0, normalZ, DwgEntityKind.Point, [0, 0, 0]);
        var point = outline.Vertices[vertex];
        var (_, projected) = RenderCircularViewport(0, normalZ, DwgEntityKind.Point, [point.X, point.Y, 0]);
        Assert.True(projected is not null, $"Point on visible circle outline rejected: ({point.X:R}, {point.Y:R}).");
        Assert.Equal(point, Assert.Single(projected!.Vertices));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1e16)]
    public void PaperSpaceViewport_CircleMaskKeepsTranslatedLineInsideTheVisibleOutline(double paperX)
    {
        const double y = 3.9;
        var (outline, projected) = RenderCircularViewport(paperX, 1, DwgEntityKind.Line, [-6, y, 0, 6, y, 0]);
        var vertices = Assert.IsType<SceneGeometry>(projected).Vertices;
        Assert.Equal(2, vertices.Count);
        var cuts = new List<double>();
        for (int i = 0; i < outline.Vertices.Count; ++i)
        {
            var a = outline.Vertices[i];
            var b = outline.Vertices[(i + 1) % outline.Vertices.Count];
            if ((a.Y > y) != (b.Y > y))
                cuts.Add(a.X - paperX + (b.X - a.X) * (y - a.Y) / (b.Y - a.Y));
        }
        Assert.Equal(2, cuts.Count);
        Assert.All(vertices, p => Assert.InRange(p.X - paperX, cuts.Min() - 1e-10, cuts.Max() + 1e-10));
        Assert.True(vertices[0].X < paperX && vertices[1].X > paperX);
    }

    private static (SceneGeometry Outline, SceneGeometry? Probe) RenderCircularViewport(
        double paperX, double normalZ, DwgEntityKind probeKind, double[] probeGeometry)
    {
        var fixture = DrawingWithViewport();
        var blocks = new DwgBlockInfo[]
        {
            Assert.Single(fixture.Blocks, b => b.Handle == 0x1F),
            new() { Handle = 0x20, Name = "*Paper_Space", LayoutHandle = 0x201, OwnedEntityHandles = [0x102, 0x103, 0x111] },
        };
        var entities = new DwgEntity[]
        {
            Assert.Single(fixture.Entities, e => e.Handle == 0x102),
            new() { Handle = 0x103, OwnerHandle = 0x20, IsModelSpace = false, Kind = DwgEntityKind.Viewport, TypeName = "VIEWPORT", TypeCode = 0x22,
                Viewport = new DwgViewportData
                {
                    Center = new(paperX, 0, 0), Width = 10, Height = 10, ViewHeight = 10, ViewDirection = new(0, 0, 1),
                    StatusFlags = 0x10000, ClipBoundaryHandle = 0x111,
                },
            },
            new() { Handle = 0x111, OwnerHandle = 0x20, IsModelSpace = false, Kind = DwgEntityKind.Circle, TypeName = "CIRCLE", TypeCode = 0x12,
                Geometry = [paperX * normalZ, 0, 0, 5], CircularExtrusion = new(0, 0, normalZ),
            },
            new() { Handle = 0x101, OwnerHandle = 0x1F, IsModelSpace = true, Kind = probeKind,
                TypeName = probeKind == DwgEntityKind.Line ? "LINE" : "POINT",
                TypeCode = probeKind == DwgEntityKind.Line ? (ushort)0x13 : (ushort)0x1B,
                LayerName = "Probe", Geometry = probeGeometry,
            },
        };
        var doc = new DwgDocument("circle-clip.dwg", TestHeader, entities, blocks: blocks, layouts: fixture.Layouts);
        var result = DwgSceneReader.Read(doc, new DwgSceneOptions
        {
            ModelKey = "circle-clip", LengthUnit = "m", IncludePaperSpace = true,
        });
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "unsupported-viewport-clip");
        var sheet = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        var geometry = result.Document.Geometries.ToDictionary(g => g.Id);
        var elements = result.Document.Elements.ToDictionary(e => e.Id);
        var instances = result.Document.Instances.Where(i => sheet.ElementIds.Contains(i.ElementId)).ToArray();
        var outline = Assert.Single(instances, i => elements[i.ElementId].TypeName == "CIRCLE");
        var probe = instances.SingleOrDefault(i => elements[i.ElementId].TypeName == "VIEWPORT_CONTENT"
            && elements[i.ElementId].Category == "Probe");
        return (geometry[outline.GeometryId], probe is null ? null : geometry[probe.GeometryId]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PaperSpaceViewport_CircleMaskKeepsLinesAlongItsVisibleEdges(bool reversed)
    {
        var (outline, _) = RenderCircularViewport(0, 1, DwgEntityKind.Point, [0, 0, 0]);
        var changed = new List<int>();
        for (int i = 0; i < outline.Vertices.Count; i++)
        {
            var a = outline.Vertices[i];
            var b = outline.Vertices[(i + 1) % outline.Vertices.Count];
            if (reversed) (a, b) = (b, a);
            var (_, projected) = RenderCircularViewport(0, 1, DwgEntityKind.Line, [a.X, a.Y, 0, b.X, b.Y, 0]);
            if (projected is null || !projected.Vertices.SequenceEqual([a, b])) changed.Add(i);
        }
        Assert.True(changed.Count == 0, $"Lines on the following visible polygon edges were lost or shortened: {string.Join(", ", changed)}.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PaperSpaceViewport_ProjectsAndClipsPlanarSolids(bool useTrace)
    {
        var fixture = DwgDocument.Open(TestFiles.PublicDrawing("planar-solids-viewports-ac1032.dwg"));
        var original = Assert.Single(fixture.Entities, e => e.Kind == DwgEntityKind.Solid && e.LayerName == "TiltedSolid");
        // TRACE shares the SOLID representation after its own type code is decoded.
        var trace = new DwgEntity
        {
            Handle = original.Handle, OwnerHandle = original.OwnerHandle, IsModelSpace = true,
            TypeCode = 0x20, TypeName = "TRACE", Kind = original.Kind, LayerName = original.LayerName,
            LayerHandle = original.LayerHandle, Geometry = original.Geometry, SolidExtrusion = original.SolidExtrusion,
            ColorIndex = original.ColorIndex,
        };
        var drawing = useTrace
            ? new DwgDocument("trace.dwg", fixture.FileHeader,
                fixture.Entities.Select(e => e.Handle == trace.Handle ? trace : e).ToArray(),
                layers: fixture.Layers, blocks: fixture.Blocks, layouts: fixture.Layouts)
            : fixture;
        var result = DwgSceneReader.Read(drawing, new DwgSceneOptions
        {
            ModelKey = "planar-solids", LengthUnit = "m", IncludePaperSpace = true,
        });
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "unsupported-viewport-clip");
        var sheet = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        var model = Assert.Single(result.Sheets, s => s.IsModelSpace);
        var geoms = result.Document.Geometries.ToDictionary(g => g.Id);
        var elements = result.Document.Elements.ToDictionary(e => e.Id);
        var modelFills = result.Document.Instances.Where(i => model.ElementIds.Contains(i.ElementId)
            && geoms[i.GeometryId].Topology == SceneTopology.Triangles).ToArray();
        Assert.Equal(3, modelFills.Length);

        var projected = result.Document.Instances.Where(i => sheet.ElementIds.Contains(i.ElementId)
            && geoms[i.GeometryId].Topology == SceneTopology.Triangles).ToArray();
        Assert.Equal(5, projected.Length);
        Assert.DoesNotContain(projected, i => elements[i.ElementId].Category == "EdgeOnSolid");
        var areas = new Dictionary<(string Layer, int Window), double>();
        foreach (var instance in projected)
        {
            string layer = Assert.IsType<string>(elements[instance.ElementId].Category);
            Assert.Equal(Assert.Single(modelFills, i => elements[i.ElementId].Category == layer).Color, instance.Color);
            var vertices = geoms[instance.GeometryId].Vertices;
            Assert.All(vertices, p => Assert.InRange(p.Z, -0.000501, -0.000499));
            int window = (int)(vertices[0].X / 15);
            double left = 15 * window;
            double area = 0;
            foreach (var triangle in vertices.Chunk(3))
            {
                var (a, b, c) = (triangle[0], triangle[1], triangle[2]);
                double signedArea = ((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) / 2;
                Assert.True(signedArea > 0);
                area += signedArea;
                Assert.All(triangle, p => Assert.InRange(p.X, left - 1e-10, left + 10 + 1e-10));
                if (layer == "RectSolid")
                {
                    Assert.All(triangle, p => Assert.InRange(p.Y, 5 - 1e-10, 7 + 1e-10));
                    if (window == 0)
                        Assert.True(triangle.Max(p => p.X) <= left + 3 + 1e-10 || triangle.Min(p => p.X) >= left + 7 - 1e-10);
                }
            }
            areas.Add((layer, window), area);
        }
        Assert.Equal(12, areas[("RectSolid", 0)], 9);
        Assert.False(areas.ContainsKey(("RectSolid", 1)));
        Assert.Equal(20, areas[("RectSolid", 2)], 9);
        for (int window = 0; window < 3; window++)
            Assert.Equal(window == 2 ? 3.2 : 2.4, areas[("TiltedSolid", window)], 9);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void PaperSpaceViewport_EdgeOnPlanarFillInTiltedViewDoesNotCreateAnInitialSheet(bool useTrace, bool useInsert)
    {
        var drawing = DrawingWithTiltedPlanarFill(useTrace, useInsert, viewZ: 1);
        var result = DwgSceneReader.Read(drawing, new DwgSceneOptions
        {
            ModelKey = "sheets", LengthUnit = "m", IncludePaperSpace = true,
        });

        Assert.Single(result.Document.Geometries, g => g.Topology == SceneTopology.Triangles);
        Assert.DoesNotContain(result.Sheets, s => !s.IsModelSpace);
        using var stream = new MemoryStream();
        Export.DwgViewerExport.ExportToStream(drawing, stream, new DwgViewerOptions { Mode = DwgViewerMode.Auto });
        Assert.DoesNotContain("\"initial2DMode\":true", Encoding.UTF8.GetString(stream.ToArray()), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PaperSpaceViewport_RetainsANarrowPlanarFillWithNonzeroProjectedArea(bool useInsert)
    {
        var drawing = DrawingWithTiltedPlanarFill(useTrace: false, useInsert, viewZ: 1 + 1e-8);
        var result = DwgSceneReader.Read(drawing, new DwgSceneOptions
        {
            ModelKey = "sheets", LengthUnit = "m", IncludePaperSpace = true,
        });

        var sheet = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        var instance = Assert.Single(result.Document.Instances, i => sheet.ElementIds.Contains(i.ElementId));
        var geometry = Assert.Single(result.Document.Geometries, g => g.Id == instance.GeometryId);
        Assert.Equal(SceneTopology.Triangles, geometry.Topology);
        Assert.Equal(3, geometry.Vertices.Count);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    [InlineData(false, 1 + 1e-8)]
    [InlineData(true, 1 + 1e-8)]
    public void PaperSpaceViewport_ProjectsOnlyHatchFillsThatHaveArea(bool useInsert, double viewZ)
    {
        var drawing = DrawingWithTiltedPlanarFill(useTrace: false, useInsert, viewZ, useHatch: true);
        var result = DwgSceneReader.Read(drawing, new DwgSceneOptions
        {
            ModelKey = "sheets", LengthUnit = "m", IncludePaperSpace = true,
        });
        // Model space retains the fill. On paper, the outline remains visible even when the fill is edge-on.
        var sheet = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        var paperGeometryIds = result.Document.Instances
            .Where(i => sheet.ElementIds.Contains(i.ElementId)).Select(i => i.GeometryId).ToHashSet();
        var paperGeometries = result.Document.Geometries.Where(g => paperGeometryIds.Contains(g.Id)).ToArray();
        Assert.Contains(paperGeometries, g => g.Topology == SceneTopology.Lines);
        if (viewZ == 1)
        {
            Assert.DoesNotContain(paperGeometries, g => g.Topology == SceneTopology.Triangles);
            Assert.Single(result.Document.Geometries, g => g.Topology == SceneTopology.Triangles);
        }
        else
        {
            Assert.Single(paperGeometries, g => g.Topology == SceneTopology.Triangles);
        }
    }

    private static DwgDocument DrawingWithTiltedPlanarFill(bool useTrace, bool useInsert, double viewZ, bool useHatch = false)
    {
        const ulong modelHandle = 0x1F;
        const ulong blockHandle = 0x50;
        // With a 2x INSERT scale on X, the plane normal becomes proportional to (1, 0, -2).
        var fixture = DrawingWithViewport(viewDirection: new DwgPoint3D(useInsert ? 2 : 1, 1, viewZ));
        var fill = new DwgEntity
        {
            Handle = useInsert ? 0x104UL : 0x101UL,
            OwnerHandle = useInsert ? blockHandle : modelHandle,
            IsModelSpace = !useInsert,
            TypeCode = useTrace ? (ushort)0x20 : (ushort)0x1F,
            TypeName = useTrace ? "TRACE" : "SOLID",
            Kind = DwgEntityKind.Solid,
            Geometry = [0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 1, 0],
            SolidExtrusion = new DwgPoint3D(1, 0, -1),
        };
        if (useHatch)
        {
            fill = new DwgEntity
            {
                Handle = fill.Handle, OwnerHandle = fill.OwnerHandle, IsModelSpace = fill.IsModelSpace,
                TypeCode = 0x4E, TypeName = "HATCH", Kind = DwgEntityKind.Hatch,
                Hatch = new DwgHatchData
                {
                    IsSolidFill = true, Extrusion = new(1, 0, -1),
                    Loops = [new DwgHatchLoop { Flags = 1, Points = [new(0, 0), new(1, 0), new(0, 1)] }],
                },
            };
        }
        DwgEntity[] entities = [.. fixture.Entities.Where(e => e.Handle != 0x101), fill];
        var blocks = fixture.Blocks;
        if (useInsert)
        {
            entities = [.. entities, new DwgEntity
            {
                Handle = 0x101, OwnerHandle = modelHandle, BlockHeaderHandle = blockHandle, IsModelSpace = true,
                TypeCode = 0x07, TypeName = "INSERT", Kind = DwgEntityKind.Insert,
                Geometry = [0, 0, 0, 2, 1, 1, 0, 0, 0, 1, 1, 1, 0, 0],
            }];
            blocks = [.. blocks, new DwgBlockInfo { Handle = blockHandle, Name = "PlanarFill", OwnedEntityHandles = [fill.Handle] }];
        }

        return new DwgDocument("planar-fill.dwg", TestHeader, entities, blocks: blocks, layouts: fixture.Layouts);
    }

    [Fact]
    public void PaperSpaceViewport_KeepsHatchWhenViewDirectionIsOneStepFromEdgeOn()
    {
        var fixture = DrawingWithViewport();
        double viewZ = Math.BitIncrement(1d);
        var entities = new DwgEntity[]
        {
            Assert.Single(fixture.Entities, e => e.Handle == 0x102),
            new() { Handle = 0x103, OwnerHandle = 0x20, IsModelSpace = false,
                Kind = DwgEntityKind.Viewport, TypeName = "VIEWPORT", TypeCode = 0x22,
                Viewport = new DwgViewportData
                {
                    Center = new(0, 0, 0), Width = 4, Height = 4, ViewHeight = 4, ViewDirection = new(1, 0, viewZ),
                },
            },
            new() { Handle = 0x101, OwnerHandle = 0x1F, Kind = DwgEntityKind.Hatch, TypeName = "HATCH", TypeCode = 0x4E,
                Hatch = new DwgHatchData
                {
                    IsSolidFill = true, Extrusion = new(1, 0, -1),
                    Loops = [new DwgHatchLoop { Flags = 1, Points = [new(0, 0), new(1, 0), new(0, 1)] }],
                },
            },
        };
        var drawing = new DwgDocument("near-edge-hatch.dwg", TestHeader, entities, blocks: fixture.Blocks, layouts: fixture.Layouts);
        var scene = DwgSceneReader.Read(drawing, new DwgSceneOptions
            { LengthUnit = "m", ModelKey = "near-edge-hatch", IncludePaperSpace = true });
        var paper = Assert.Single(scene.Sheets, s => !s.IsModelSpace);
        var ids = scene.Document.Instances.Where(i => paper.ElementIds.Contains(i.ElementId)).Select(i => i.GeometryId).ToHashSet();
        var fill = Assert.Single(scene.Document.Geometries, g => ids.Contains(g.Id) && g.Topology == SceneTopology.Triangles);
        Assert.True(fill.Vertices.Max(p => p.Y) > fill.Vertices.Min(p => p.Y));
    }

    [Fact]
    public void PaperSpaceViewport_WarnsAndUsesRectangleForMissingClipBoundary()
    {
        var result = DwgSceneReader.Read(DrawingWithViewport(missingClipBoundary: true), new DwgSceneOptions
        {
            LengthUnit = "m", ModelKey = "missing-clip", IncludePaperSpace = true,
        });
        Assert.Single(result.Diagnostics, d => d.Code == "unsupported-viewport-clip");
        var sheet = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        var instance = Assert.Single(result.Document.Instances, i => sheet.ElementIds.Contains(i.ElementId));
        var line = Assert.Single(result.Document.Geometries, g => g.Id == instance.GeometryId);
        Assert.Equal(new[] { new Vector3d(8, 5, 0), new Vector3d(12, 5, 0) }, line.Vertices);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PaperSpaceViewport_EmptyRectangleFallbackDoesNotBecomeTheInitialSheet(bool missingClipBoundary)
    {
        var drawing = DrawingWithViewport(missingClipBoundary: missingClipBoundary,
            singleFace: [0, 0, 0, 0, 0, 2, 1, 0.5, 2, 1, 0.5, 2]);
        var result = DwgSceneReader.Read(drawing, new DwgSceneOptions
        {
            ModelKey = "sheets", LengthUnit = "m", IncludePaperSpace = true,
        });

        Assert.Equal(missingClipBoundary ? 1 : 0, result.Diagnostics.Count(d => d.Code == "unsupported-viewport-clip"));
        Assert.Single(result.Document.Instances);
        Assert.DoesNotContain(result.Sheets, sheet => !sheet.IsModelSpace);
        using var stream = new MemoryStream();
        Export.DwgViewerExport.ExportToStream(drawing, stream, new DwgViewerOptions { Mode = DwgViewerMode.Auto });
        Assert.DoesNotContain("\"initial2DMode\":true", Encoding.UTF8.GetString(stream.ToArray()), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(6, false)]
    [InlineData(1e18, false)]
    [InlineData(6, true)]
    [InlineData(1e18, true)]
    public void PaperSpaceViewport_ClipsLargeHatchToWindowAndMask(double extent, bool diagonal)
    {
        var fixture = DwgDocument.Open(TestFiles.PublicDrawing("concave-viewport-ac1032.dwg"));
        var original = Assert.Single(fixture.Entities, e => e.Kind == DwgEntityKind.Hatch);
        var hatch = new DwgEntity
        {
            Handle = original.Handle, OwnerHandle = original.OwnerHandle, IsModelSpace = true,
            TypeCode = original.TypeCode, TypeName = original.TypeName, Kind = original.Kind, LayerName = "Fill",
            Hatch = new DwgHatchData
            {
                IsSolidFill = true, PatternName = "SOLID",
                Loops = [new DwgHatchLoop
                {
                    Flags = 3,
                    Points = diagonal ? [new(-extent, -extent), new(extent, -extent), new(-extent, extent)]
                        : [new(-extent, -extent), new(extent, -extent), new(extent, extent), new(-extent, extent)],
                }],
            },
        };
        var drawing = new DwgDocument("large-hatch.dwg", fixture.FileHeader,
            fixture.Entities.Select(e => e.Handle == hatch.Handle ? hatch : e).ToArray(),
            layers: fixture.Layers, blocks: fixture.Blocks, layouts: fixture.Layouts);
        var result = DwgSceneReader.Read(drawing, new DwgSceneOptions
        {
            ModelKey = "large-hatch", LengthUnit = "m", IncludePaperSpace = true,
        });

        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "unsupported-viewport-clip");
        var sheet = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        var geometries = result.Document.Geometries.ToDictionary(g => g.Id);
        var triangles = result.Document.Instances
            .Where(i => sheet.ElementIds.Contains(i.ElementId) && geometries[i.GeometryId].Topology == SceneTopology.Triangles)
            .SelectMany(i => geometries[i.GeometryId].Vertices).Chunk(3).ToArray();
        double maskedArea = diagonal ? 42 : 72;
        double rectangleArea = diagonal ? 50 : 100;
        foreach (var (left, expectedArea) in new[] { (0, maskedArea), (15, maskedArea), (30, rectangleArea) })
        {
            double area = 0;
            foreach (var triangle in triangles.Where(t => t[0].X >= left && t[0].X <= left + 10))
            {
                var (a, b, c) = (triangle[0], triangle[1], triangle[2]);
                area += ((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) / 2;
                Assert.All(triangle, p =>
                {
                    Assert.InRange(p.X, left - 1e-10, left + 10 + 1e-10);
                    Assert.InRange(p.Y, -1e-10, 10 + 1e-10);
                    if (diagonal) Assert.True(p.X - (left + 5) + (p.Y - 5) <= 1e-10);
                });
                if (left != 30)
                    Assert.True(triangle.Max(p => p.Y) <= 3 + 1e-10
                        || triangle.Max(p => p.X) <= left + 3 + 1e-10
                        || triangle.Min(p => p.X) >= left + 7 - 1e-10);
            }
            Assert.Equal(expectedArea, area, 9);
        }
    }

    [Fact]
    public void PaperSpaceViewport_FreezeIsLocalToOneViewport()
    {
        var result = DwgSceneReader.Read(DrawingWithViewport(includePoints: true, freezeSurvey: true), new DwgSceneOptions
        {
            LengthUnit = "m",
            ModelKey = "sheets.dwg",
            IncludePaperSpace = true,
        });

        var sheet = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        var model = Assert.Single(result.Sheets, s => s.IsModelSpace);
        var geometries = result.Document.Geometries.ToDictionary(g => g.Id);
        var modelGeometries = result.Document.Instances.Where(i => model.ElementIds.Contains(i.ElementId)).Select(i => geometries[i.GeometryId]);
        Assert.Equal(2, modelGeometries.Count(g => g.Topology == SceneTopology.Points));

        var projected = result.Document.Instances.Where(i => sheet.ElementIds.Contains(i.ElementId)).Select(i => geometries[i.GeometryId]).ToArray();
        var point = Assert.Single(projected, g => g.Topology == SceneTopology.Points);
        Assert.Equal(new Vector3d(21, 5.5, 0), Assert.Single(point.Vertices));
        Assert.Collection(projected.Where(g => g.Topology == SceneTopology.Lines)
            .Select(g => g.Vertices.Min(v => v.X)).OrderBy(x => x),
            x => Assert.Equal(8.0, x), x => Assert.Equal(18.0, x));
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, true)]
    public void PaperSpaceViewport_ProjectsThroughHiddenFrameUnlessViewportIsInactive(
        bool isOff, bool isFrozen, bool deactivateViewport)
    {
        const ulong viewportLayer = 0x70;
        DwgLayerInfo[] layers =
        [
            new() { Handle = viewportLayer, Name = "ViewportFrame", IsOff = isOff, IsFrozen = isFrozen },
        ];
        var doc = DrawingWithViewport(viewportLayerHandle: viewportLayer, viewportLayerName: "ViewportFrame",
            layers: layers, deactivateViewport: deactivateViewport, includePaperMarker: true);

        var result = DwgSceneReader.Read(doc, new DwgSceneOptions
        {
            LengthUnit = "m",
            ModelKey = "sheets.dwg",
            IncludePaperSpace = true,
            HideInvisibleLayers = true,
        });
        var sheet = Assert.Single(result.Sheets, s => !s.IsModelSpace);
        var geometries = result.Document.Geometries.ToDictionary(g => g.Id);
        var starts = result.Document.Instances.Where(i => sheet.ElementIds.Contains(i.ElementId))
            .Select(i => geometries[i.GeometryId]).Where(g => g.Topology == SceneTopology.Lines)
            .Select(g => g.Vertices.Min(v => v.X)).OrderBy(x => x).ToArray();

        // X=30 is the paper marker; X=8 is the clipped model-space line.
        double[] expected = deactivateViewport ? [30.0] : [8.0, 30.0];
        Assert.Equal(expected, starts);
    }

    [Theory]
    [InlineData(".obj")]
    [InlineData(".glb")]
    public void DirectExchangeExport_WritesModelLineWithoutProjectedViewportCopy(string extension)
    {
        AssertDirectExchangeWritesModelLine(DrawingWithViewport(), extension);
    }

    [Theory]
    [InlineData(".obj")]
    [InlineData(".glb")]
    public void DirectExchangeExport_ExcludesPaperLineWithoutBlockAndLayoutTables(string extension)
    {
        var document = new DwgDocument("spaces.dwg", TestHeader,
        [
            new DwgEntity
            {
                Handle = 0x101, TypeCode = 0x13, TypeName = "LINE", Kind = DwgEntityKind.Line,
                IsModelSpace = true, Geometry = [-20.0, 0.0, 0.0, 20.0, 0.0, 0.0],
            },
            new DwgEntity
            {
                Handle = 0x102, TypeCode = 0x13, TypeName = "LINE", Kind = DwgEntityKind.Line,
                IsModelSpace = false, Geometry = [100.0, 0.0, 0.0, 110.0, 0.0, 0.0],
            },
        ]);

        var fullScene = DwgSceneReader.Read(document, new DwgSceneOptions { ModelKey = "spaces.dwg" });
        Assert.Equal(2, fullScene.Document.Instances.Count);
        AssertDirectExchangeWritesModelLine(document, extension);
    }

    private static void AssertDirectExchangeWritesModelLine(DwgDocument document, string extension)
    {
        using var directory = new TemporaryDirectory();
        string path = Path.Combine(directory.Path, "model" + extension);

        Assert.Equal(DwgExitCodes.Ok, Program.ExportDocument(document, path, TextWriter.Null, TextWriter.Null));

        if (extension == ".obj")
        {
            string[] lines = File.ReadAllLines(path);
            Assert.Single(lines, line => line.StartsWith("l ", StringComparison.Ordinal));
            Assert.Collection(lines.Where(line => line.StartsWith("v ", StringComparison.Ordinal)).Order(StringComparer.Ordinal),
                vertex => Assert.Equal("v -20 0 0", vertex),
                vertex => Assert.Equal("v 20 0 0", vertex));
        }
        else
        {
            var scene = GlbSceneReader.Load(path);
            var instance = Assert.Single(scene.Instances);
            var geometry = Assert.Single(scene.Geometries, g => g.Id == instance.GeometryId);
            Assert.Equal(SceneTopology.Lines, geometry.Topology);
            var vertices = geometry.Vertices.Select((instance.Transform ?? Transform3d.Identity).Apply).OrderBy(v => v.X).ToArray();
            Assert.Equal(new[] { new Vector3d(-20, 0, 0), new Vector3d(20, 0, 0) }, vertices);
        }
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("dwgio-sheet-").FullName;

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExternalReferenceRequiresOptIn(bool resolveXrefs)
    {
        var doc = new DwgDocument("drawing.dwg", TestHeader,
        [
            new DwgEntity
            {
                Handle = 0x101,
                TypeCode = 0x07,
                TypeName = "INSERT",
                Kind = DwgEntityKind.Insert,
                IsModelSpace = true,
                OwnerHandle = 0x1F,
                BlockHeaderHandle = 0x50,
                Geometry = [0, 0, 0, 1, 1, 1, 0, 0, 0, 1, 1, 1, 0, 0],
            },
        ], blocks:
        [
            new DwgBlockInfo { Handle = 0x1F, Name = "*Model_Space", OwnedEntityHandles = [0x101] },
            new DwgBlockInfo { Handle = 0x50, Name = "Reference", IsXref = true, XrefPath = "reference.dwg" },
        ]);

        var options = new DwgSceneOptions { ModelKey = "drawing.dwg" };
        if (resolveXrefs) options.ResolveXrefs = true;
        var result = DwgSceneReader.Read(doc, options);

        Assert.Equal(resolveXrefs, result.Diagnostics.Any(d => d.Code == "missing-xref"));
    }

    [SkippableTheory]
    [InlineData("Reference.dwg", "Other.dwg")]
    [InlineData("Reference.dwg", "reference.dwg")]
    [InlineData("reference.dwg", "Reference.dwg")]
    [InlineData("Ref?.dwg", "Ref*.dwg")]
    public void ExternalReferences_ReadDistinctSiblingDrawings(string first, string second)
    {
        if (first.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new SkipException("This platform does not allow literal wildcard characters in filenames.");
        using var directory = new TemporaryDirectory();
        string firstPath = Path.Combine(directory.Path, first);
        string secondPath = Path.Combine(directory.Path, second);
        File.Copy(TestFiles.PublicDrawing("primitives-ac1032.dwg"), firstPath);
        if (File.Exists(secondPath))
            throw new SkipException("The temporary directory does not distinguish these filenames by case.");
        File.Copy(TestFiles.PublicDrawing("curves-ac1032.dwg"), secondPath);

        // Get the expected geometry without using the XREF resolver as the oracle.
        var expectedFirst = ReadXrefGeometry(firstPath);
        var expectedSecond = ReadXrefGeometry(secondPath);
        Assert.NotEmpty(expectedFirst);
        Assert.NotEmpty(expectedSecond);
        Assert.False(expectedFirst.SequenceEqual(expectedSecond));
        Assert.Equal(expectedFirst, ReadHost(first));
        Assert.Equal(expectedSecond, ReadHost(second));

        var actual = ReadHost(first, second, first);
        Assert.Equal(expectedFirst.Concat(expectedSecond).Concat(expectedFirst), actual);

        // Distinct siblings must not be treated as a recursive reference either.
        WriteXrefHost(firstPath, second);
        Assert.Equal(expectedSecond, ReadHost(first));

        string[] ReadHost(params string[] references)
        {
            string path = Path.Combine(directory.Path, "host.dwg");
            WriteXrefHost(path, references);
            var doc = DwgDocument.Open(path);
            Assert.Equal(references, doc.Blocks.Where(b => b.IsXref).Select(b => b.XrefPath));
            return ReadXrefGeometry(path);
        }
    }

    [SkippableFact]
    public void ExternalReferences_ReadKnownSiblingsWithoutDirectoryListingAccess()
    {
        using var directory = new TemporaryDirectory();
        string first = Path.Combine(directory.Path, "first.dwg");
        string second = Path.Combine(directory.Path, "second.dwg");
        string host = Path.Combine(directory.Path, "host.dwg");
        File.Copy(TestFiles.PublicDrawing("primitives-ac1032.dwg"), first);
        File.Copy(TestFiles.PublicDrawing("curves-ac1032.dwg"), second);
        WriteXrefHost(host, "first.dwg", "second.dwg");
        var expected = ReadXrefGeometry(first).Concat(ReadXrefGeometry(second)).ToArray();
        Assert.NotEmpty(expected);
        using var denial = new DirectoryListingDenial(directory.Path);
        Assert.Equal(expected, ReadXrefGeometry(host));
    }

    [SkippableFact]
    public void ExternalReferences_ReadCaseDistinctSiblingsOfEqualLength()
    {
        using var directory = new TemporaryDirectory();
        string first = Path.Join(directory.Path, "Reference.dwg");
        string second = Path.Join(directory.Path, "reference.dwg");
        WriteXrefHost(first, "aaa.dwg");
        if (File.Exists(second))
            throw new SkipException("The temporary directory does not distinguish these filenames by case.");
        WriteXrefHost(second, "bbb.dwg");
        Assert.Equal(new FileInfo(first).Length, new FileInfo(second).Length);
        string firstTarget = Path.Join(directory.Path, "aaa.dwg");
        string secondTarget = Path.Join(directory.Path, "bbb.dwg");
        File.Copy(TestFiles.PublicDrawing("primitives-ac1032.dwg"), firstTarget);
        File.Copy(TestFiles.PublicDrawing("curves-ac1032.dwg"), secondTarget);
        string host = Path.Join(directory.Path, "host.dwg");
        WriteXrefHost(host, "Reference.dwg", "reference.dwg");

        Assert.Equal(ReadXrefGeometry(firstTarget).Concat(ReadXrefGeometry(secondTarget)), ReadXrefGeometry(host));
    }

    [SkippableFact]
    public void ExternalReferences_ExpandByteIdenticalCaseDistinctSiblingBeforeStoppingItsSelfReference()
    {
        using var directory = new TemporaryDirectory();
        string first = Path.Join(directory.Path, "Reference.dwg");
        string second = Path.Join(directory.Path, "reference.dwg");
        WriteXrefSibling(first, "reference.dwg", x: 100);
        if (File.Exists(second))
            throw new SkipException("The temporary directory does not distinguish these filenames by case.");
        File.Copy(first, second);

        string host = Path.Join(directory.Path, "host.dwg");
        WriteXrefHost(host, "Reference.dwg");

        var result = DwgSceneReader.Read(host, new DwgSceneOptions { ResolveXrefs = true, IncludePaperSpace = false });
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code is "missing-xref" or "xref-load-failed");
        Assert.Collection(result.Document.Geometries,
            g => Assert.Equal(new[] { new Vector3d(1, 2, 0), new Vector3d(3, 2, 0) }, g.Vertices),
            g => Assert.Equal(new[] { new Vector3d(101, 2, 0), new Vector3d(103, 2, 0) }, g.Vertices));
    }

    /// <summary>Keeps a directory searchable and its files readable while its entries cannot be listed.</summary>
    private sealed class DirectoryListingDenial : IDisposable
    {
        private readonly Action _restore;

        public DirectoryListingDenial(string path)
        {
            _restore = OperatingSystem.IsWindows() ? DenyOnWindows(path) : DenyOnUnix(path);
            try
            {
                Directory.GetFileSystemEntries(path);
            }
            catch (UnauthorizedAccessException)
            {
                return;
            }

            _restore();
            throw new SkipException("The test process can list a directory without permission to do so.");
        }

        public void Dispose() => _restore();

        [SupportedOSPlatform("windows")]
        private static Action DenyOnWindows(string path)
        {
            var directory = new DirectoryInfo(path);
            var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!,
                FileSystemRights.ListDirectory, AccessControlType.Deny);
            var security = directory.GetAccessControl();
            security.AddAccessRule(rule);
            directory.SetAccessControl(security);
            return () =>
            {
                security.RemoveAccessRule(rule);
                directory.SetAccessControl(security);
            };
        }

        [UnsupportedOSPlatform("windows")]
        private static Action DenyOnUnix(string path)
        {
            var mode = File.GetUnixFileMode(path);
            File.SetUnixFileMode(path, UnixFileMode.UserExecute);
            return () => File.SetUnixFileMode(path, mode);
        }
    }

    private static void WriteXrefHost(string path, params string[] references)
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        for (int i = 0; i < references.Length; i++)
            builder.AddInsertRecord((ulong)(0x30 + i), (ulong)(0x50 + i), hasAttributes: false);
        builder.AddBlockRecord(0x41, "*Model_Space", 0x30, (ulong)(0x30 + references.Length - 1));
        for (int i = 0; i < references.Length; i++)
            builder.AddBlockRecord((ulong)(0x50 + i), $"Reference{i}", xrefPath: references[i]);
        builder.AddMap();
        File.WriteAllBytes(path, builder.Build());
    }

    private static string[] ReadXrefGeometry(string path)
    {
        var result = DwgSceneReader.Read(path, new DwgSceneOptions { ResolveXrefs = true, IncludePaperSpace = false });
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Code is "missing-xref" or "xref-load-failed");
        return result.Document.Geometries.Select(g => $"{g.Topology}:{string.Join(";", g.Vertices)}:{string.Join(",", g.Indices)}").ToArray();
    }

    [SkippableTheory]
    [InlineData("Reference.dwg", false)]
    [InlineData("reference.dwg", false)]
    [InlineData("Reference.dwg", true)]
    [InlineData("reference.dwg", true)]
    public void ExternalReferences_SelfReferenceSpellingDoesNotDuplicateGeometry(string selfReference, bool denyListing)
    {
        using var directory = new TemporaryDirectory();
        string sibling = Path.Combine(directory.Path, "Reference.dwg");
        bool caseInsensitive = IsCaseInsensitiveVolume(directory.Path);
        if (selfReference != "Reference.dwg" && !caseInsensitive)
            throw new SkipException("The temporary directory treats the lowercase spelling as a different file.");

        WriteXrefSibling(sibling, reference: null);
        var expected = ReadHost("Reference.dwg");
        Assert.NotEmpty(expected);

        WriteXrefSibling(sibling, reference: selfReference);
        using var denial = denyListing ? new DirectoryListingDenial(directory.Path) : null;
        var actual = ReadHost("Reference.dwg");
        Assert.Equal(expected, actual);

        string[] ReadHost(string reference)
        {
            string path = Path.Combine(directory.Path, "host.dwg");
            WriteXrefHost(path, reference);
            return ReadXrefGeometry(path);
        }

        static bool IsCaseInsensitiveVolume(string directoryPath)
        {
            string probe = Path.Combine(directoryPath, "case-probe.tmp");
            File.WriteAllText(probe, "");
            bool insensitive = File.Exists(Path.Combine(directoryPath, "CASE-PROBE.TMP"));
            File.Delete(probe);
            return insensitive;
        }
    }

    private static void WriteXrefSibling(string path, string? reference, double x = 0)
    {
        var builder = new FlatDrawingBuilder("AC1015", 3);
        builder.AddSection(0, new byte[4]);
        builder.AddSection(1, new byte[4]);
        builder.AddOwnedLineRecord(0x30, owner: 0x41, endX: 3);
        builder.AddInsertRecord(0x31, 0x50, hasAttributes: false, x: x);
        builder.AddBlockRecord(0x41, "*Model_Space", 0x30, 0x31);
        builder.AddBlockRecord(0x50, "Reference0", xrefPath: reference);
        builder.AddMap();
        File.WriteAllBytes(path, builder.Build());
    }

    [Fact]
    public void Polyline3dAndSpline_ConvertToLines_AndAutoModeDetects2dVs3d()
    {
        var flatDoc = new DwgDocument("flat.dwg", TestHeader,
        [
            new DwgEntity
            {
                Handle = 0x301,
                TypeCode = 0x11,
                TypeName = "SPLINE",
                Kind = DwgEntityKind.Spline,
                ColorIndex = 3,
                Geometry = [0.0, 0.0, 0.0, 0.0, 5.0, 2.0, 0.0, 10.0, 0.0, 0.0],
            },
        ]);

        var terrainDoc = new DwgDocument("terrain.dwg", TestHeader,
        [
            new DwgEntity
            {
                Handle = 0x302,
                TypeCode = 0x10,
                TypeName = "POLYLINE_3D",
                Kind = DwgEntityKind.Polyline3d,
                ColorIndex = 5,
                Geometry = [0.0, 0.0, 0.0, 0.0, 5.0, 0.0, 12.0, 10.0, 5.0, 2.0],
            },
        ]);

        using var flatStream = new MemoryStream();
        Export.DwgViewerExport.ExportToStream(flatDoc, flatStream, new DwgViewerOptions { Mode = DwgViewerMode.Auto }, "m");
        string flatHtml = Encoding.UTF8.GetString(flatStream.ToArray());
        Assert.Contains("\"initial2DMode\":true", flatHtml, StringComparison.Ordinal);

        using var terrainStream = new MemoryStream();
        Export.DwgViewerExport.ExportToStream(terrainDoc, terrainStream, new DwgViewerOptions { Mode = DwgViewerMode.Auto }, "m");
        string terrainHtml = Encoding.UTF8.GetString(terrainStream.ToArray());
        Assert.DoesNotContain("\"initial2DMode\":true", terrainHtml, StringComparison.Ordinal);
    }

    [Fact]
    public void RotatedMInsert_RotatesArraySpacingWithoutScalingIt()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing("rotated-minsert-ac1032.dwg"));
        Assert.Equal(3, doc.Entities.Count(e => e.TypeCode == 0x08));

        var scene = DwgSceneReader.Read(doc,
            new DwgSceneOptions { LengthUnit = "m", ModelKey = "rotated-minsert" }).Document;
        // World-space endpoints from the matching DXF's expanded INSERTs.
        (Vector3d Start, Vector3d End)[] expected =
        [
            (new(10, 20, 30), new(7, 24, 34)),
            (new(10, 27, 30), new(7, 31, 34)),
            (new(-1, 20, 30), new(-4, 24, 34)),
            (new(-1, 27, 30), new(-4, 31, 34)),
            (new(-40, -4, 78), new(-43, 1.6, 78.8)),
            (new(-40, 1.6, 73.8), new(-43, 7.2, 74.6)),
            (new(-51, -4, 78), new(-54, 1.6, 78.8)),
            (new(-51, 1.6, 73.8), new(-54, 7.2, 74.6)),
            (new(70, 80, 90), new(74, 83, 94)),
            (new(77, 80, 90), new(81, 83, 94)),
            (new(70, 91, 90), new(74, 94, 94)),
            (new(77, 91, 90), new(81, 94, 94)),
            (new(100, 110, 120), new(99, 112, 121)),
        ];

        Assert.Equal(expected.Length, scene.Instances.Count);
        var geometry = scene.Geometries.ToDictionary(g => g.Id);
        var lines = scene.Instances.Select(instance => geometry[instance.GeometryId]).ToArray();
        foreach (var line in lines)
        {
            Assert.Equal(SceneTopology.Lines, line.Topology);
            Assert.Equal(2, line.Vertices.Count);
            var match = Assert.Single(expected, e => (e.Start - line.Vertices[0]).Length < 1e-9);
            Assert.True((match.End - line.Vertices[1]).Length < 1e-9);
        }

        foreach (var (start, _) in expected)
            Assert.Single(lines, l => (start - l.Vertices[0]).Length < 1e-9);
    }
}
