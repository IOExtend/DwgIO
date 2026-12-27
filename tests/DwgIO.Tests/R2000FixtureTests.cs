using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using DwgIO.Dxf;
using DwgIO.Internal.Container;
using DwgIO.Internal.Parsing;
using DwgIO.Model;
using DwgIO.Scene;
using Xunit;

namespace DwgIO.Tests;

/// <summary>
/// R2000 (AC1015) drawings saved by AutoCAD, in test-files/public. The expected values come from AutoCAD's own DXF
/// export of each drawing and, for what DXF does not carry (section locators and the object map), from reading the
/// file layout of the Open Design Specification; none was captured from DwgIO. See test-files/public/README.md.
/// </summary>
public class R2000FixtureTests
{
    private const string FloorPlan = "floor-plan-ac1015.dwg";
    private const string Attributes = "attributes-ac1015.dwg";
    private const string PolylineArcs = "polyline-arcs-ac1015.dwg";
    private const string Polylines = "polylines-ac1015.dwg";

    private const ulong ModelSpace = 0x1F;
    private const ulong PaperSpace = 0xD2;

    [Theory]
    [InlineData(FloorPlan, "d7efafab2859f8e2a2bf3973114e151ac7867c297ea9866083b60e77cca6eaa0")]
    [InlineData(Attributes, "13cc52a229e74ce026820a21de9011344da4673872c81749c80e9ce4e413d99f")]
    [InlineData(PolylineArcs, "27d3231e3fd1af160d671d3151fd3923f717a1395c5789a00551f819e712f8e4")]
    public void Fixture_IsTheRecordedAc1015Drawing(string fileName, string sha256)
    {
        byte[] bytes = File.ReadAllBytes(TestFiles.PublicDrawing(fileName));

        Assert.Equal("AC1015"u8.ToArray(), bytes[..6]);
        Assert.Equal(sha256, Convert.ToHexString(SHA256.HashData(bytes)), ignoreCase: true);
    }

    [Theory]
    [InlineData(FloorPlan, 555, 1256, 1105, 149388)]
    [InlineData(Attributes, 496, 1048, 739, 164346)]
    [InlineData(PolylineArcs, 496, 1048, 721, 164015)]
    public void Fixture_IsDetectedAsR2000AndListsItsSections(string fileName, int header, int classes, int handles,
        int objects)
    {
        var doc = Open(fileName);

        Assert.Equal(("AC1015", "R2000", DwgContainerFamily.R13R15, 2000),
            (doc.Version.Magic, doc.Version.Release, doc.Version.Family, doc.Version.Year));
        Assert.Null(doc.ContainerHeader); // R13 to R2000 files have no encrypted file header

        // The locator records name the first five; the thumbnail and the object area have none. These drawings
        // store a null locator for the free space, so it is not listed.
        const uint NoLocator = uint.MaxValue;
        Assert.Equal(
            [
                ("AcDb:Header", header, 0u), ("AcDb:Classes", classes, 1u), ("AcDb:Handles", handles, 2u),
                ("AcDb:Template", 4, 4u), ("AcDb:AuxHeader", 123, 5u), ("AcDb:Preview", 24199, NoLocator),
                ("AcDb:AcDbObjects", objects, NoLocator),
            ],
            doc.Sections.Select(s => (s.Name, checked((int)s.Size), s.SectionId)));
        Assert.All(doc.Sections, s => Assert.Equal(s.Size, doc.ReadSection(s.Name).LongLength));
    }

    [Fact]
    public void FloorPlan_InventoriesEveryObjectOfItsObjectMap()
    {
        var doc = Open(FloorPlan);

        Assert.Equal(343, doc.Objects.Count);
        Assert.Equal(343, doc.Objects.Select(o => o.Handle).Distinct().Count());

        // Fixed type codes and how many records of each the object map reaches.
        var expected = new Dictionary<int, int>
        {
            [4] = 10, [5] = 10, [17] = 1, [18] = 1, [19] = 21, [20] = 1, [21] = 3, [22] = 1, [24] = 1, [25] = 1,
            [26] = 1, [27] = 24, [31] = 14, [34] = 3, [42] = 61, [44] = 8, [48] = 1, [49] = 10, [50] = 1, [51] = 5,
            [52] = 1, [53] = 2, [56] = 1, [57] = 3, [60] = 1, [62] = 1, [64] = 1, [65] = 1, [66] = 1, [67] = 9,
            [68] = 1, [69] = 3, [70] = 1, [71] = 4, [73] = 1, [77] = 1, [79] = 57,
        };
        Assert.Equal(expected.OrderBy(pair => pair.Key).Select(pair => (pair.Key, pair.Value)),
            doc.Objects.Where(o => o.TypeCode < 500).GroupBy(o => (int)o.TypeCode).OrderBy(group => group.Key)
                .Select(group => (group.Key, group.Count())));
        Assert.Equal(76, doc.Objects.Count(o => o.TypeCode >= 500));

        Assert.Equal(2, doc.Objects.Count(o => o.ClassName == "LAYOUT"));
        Assert.Equal(21, doc.Objects.Count(o => o.TypeName == "LINE"));
        Assert.Equal(10, doc.Objects.Count(o => o.TypeName == "BLOCK_RECORD"));
        Assert.Equal(101, doc.Entities.Count);
    }

    [Fact]
    public void FloorPlan_HeaderVariablesMatchAutoCad()
    {
        var header = Assert.IsType<DwgHeaderVariables>(Open(FloorPlan).HeaderVariables);

        Assert.Equal(DwgInsUnits.Millimeters, header.InsUnits);
        Assert.Equal((1.0, 2.5, 50.0), (header.LtScale, header.TextSize, header.DimScale));
        Assert.Equal(0x2D9UL, header.Handles.CurrentLayer); // A-VPORT
        AssertClose([-991.4648703956348, -862.5, 0], [header.ExtMin.X, header.ExtMin.Y, header.ExtMin.Z]);
        AssertClose([11213.1565484311, 6991.464870395635, 0], [header.ExtMax.X, header.ExtMax.Y, header.ExtMax.Z]);
        Assert.Equal("{AEEB0712-6C5E-2040-869E-DE74C28F177E}", header.FingerprintGuid);
    }

    [Fact]
    public void FloorPlan_TablesMatchAutoCad()
    {
        var doc = Open(FloorPlan);

        Assert.Equal(
            [
                (0x10UL, "0", 7, true), (0x2D7UL, "A-WALL", 7, true), (0x2D8UL, "A-DIMS", 1, true),
                (0x2D9UL, "A-VPORT", 8, true), (0x2E2UL, "Defpoints", 7, false),
            ],
            doc.Layers.OrderBy(l => l.Handle).Select(l => (l.Handle, l.Name, l.ColorIndex, l.IsPlottable)));
        Assert.All(doc.Layers, l => Assert.Equal((true, false, false, (short)-3), (l.IsOn, l.IsFrozen, l.IsLocked, l.LineWeight)));
        Assert.Equal([(0x14UL, "ByBlock"), (0x15UL, "ByLayer"), (0x16UL, "Continuous")],
            doc.Linetypes.OrderBy(l => l.Handle).Select(l => (l.Handle, l.Name)));
        Assert.Equal([(0x11UL, "Standard"), (0x132UL, "Annotative")],
            doc.TextStyles.OrderBy(s => s.Handle).Select(s => (s.Handle, s.Name)));
        Assert.Equal([ModelSpace, PaperSpace, 0x2E3UL, 0x2F0UL, 0x2FDUL, 0x30AUL, 0x318UL, 0x32AUL, 0x340UL, 0x358UL],
            doc.Blocks.Select(b => b.Handle).Order());
        Assert.Equal(
            [
                (0x22UL, "Model", ModelSpace, (ulong?)null, ""),
                (0xD3UL, "Layout1", PaperSpace, 0x362UL, "362 381 385"),
            ],
            doc.Layouts.OrderBy(l => l.Handle).Select(l => (l.Handle, l.Name, l.BlockHeaderHandle!.Value,
                l.OverallViewportHandle, string.Join(' ', l.ViewportHandles.Select(h => h.ToString("X", CultureInfo.InvariantCulture))))));
    }

    [Fact]
    public void FloorPlan_ModelSpaceEntitiesMatchAutoCad()
    {
        var doc = Open(FloorPlan);

        // In the order of the block, which R2000 stores as a chain of entity links.
        (ulong Handle, string Type, string Layer)[] expected =
        [
            (0x2DA, "LWPOLYLINE", "A-WALL"), (0x2DB, "LINE", "A-WALL"), (0x2DC, "LINE", "A-WALL"),
            (0x2DD, "CIRCLE", "A-WALL"), (0x2DE, "LINE", "A-WALL"), (0x2DF, "SOLID", "A-WALL"),
            (0x2E1, "DIMENSION_LINEAR", "A-DIMS"), (0x2EF, "DIMENSION_LINEAR", "A-DIMS"),
            (0x2FC, "DIMENSION_LINEAR", "A-DIMS"), (0x309, "DIMENSION_ALIGNED", "A-DIMS"),
            (0x317, "DIMENSION_RADIUS", "A-DIMS"), (0x329, "DIMENSION_DIAMETER", "A-DIMS"),
            (0x33F, "DIMENSION_ANG2LN", "A-DIMS"), (0x357, "DIMENSION_ORDINATE", "A-DIMS"),
        ];
        var model = Assert.Single(doc.Blocks, b => b.Handle == ModelSpace);
        Assert.Equal("*Model_Space", model.Name);
        Assert.Equal(expected.Select(e => e.Handle), model.OwnedEntityHandles);
        var entities = expected.Select(e => Entity(doc, e.Handle)).ToArray();
        Assert.Equal(expected, entities.Select(e => (e.Handle, e.TypeName, e.LayerName!)));
        Assert.All(entities, e => AssertByLayer(e, ModelSpace, DwgSpace.Model));

        AssertClose([1, 0, 0, 0, 0, 10000, 0, 0, 10000, 6000, 0, 0, 6000, 0], Entity(doc, 0x2DA).Geometry);
        AssertClose([6000, 0, 0, 6000, 6000, 0], Entity(doc, 0x2DB).Geometry);
        AssertClose([1000, 1000, 0, 4000, 3000, 0], Entity(doc, 0x2DC).Geometry);
        AssertClose([8000, 3000, 0, 1000], Entity(doc, 0x2DD).Geometry);
        AssertClose([6000, 3000, 0, 7000, 5000, 0], Entity(doc, 0x2DE).Geometry);
        AssertClose([7500, 500, 0, 9500, 500, 0, 7500, 1500, 0, 9500, 1500, 0], Entity(doc, 0x2DF).Geometry);
    }

    [Fact]
    public void FloorPlan_DimensionsNameTheirBlocksAndMeasurements()
    {
        var doc = Open(FloorPlan);
        var dimensions = doc.Entities.Where(e => e.Kind == DwgEntityKind.Dimension).OrderBy(e => e.Handle).ToArray();

        var names = dimensions.Select(d => Assert.Single(doc.Entities,
            e => e.TypeName == "BLOCK" && e.OwnerHandle == d.BlockHeaderHandle).BlockName);
        Assert.Equal(["*D0", "*D1", "*D2", "*D3", "*D4", "*D5", "*D6", "*D7"], names);
        AssertClose([10000, 6000, 4000, 3605.551275463989, 1000, 2000.000000000002, 0.4636476090008059, 6000],
            dimensions.Select(d => d.Dimension!.ActualMeasurement).ToArray());
    }

    [Fact]
    public void FloorPlan_BlockAndSheetEntitiesKeepTheirOwnColourAndLineweight()
    {
        var doc = Open(FloorPlan);

        // A line of the first dimension block: colour and lineweight BYBLOCK, not the BYLAYER of model space.
        var line = Entity(doc, 0x2E6);
        Assert.Equal(("LINE", "A-DIMS", 0, (short?)-2, (ulong?)0x2E3),
            (line.TypeName, line.LayerName!, line.ColorIndex, line.LineWeight, line.OwnerHandle));
        AssertClose([0, -31.25, 0, 0, -862.5, 0], line.Geometry);

        var viewports = new ulong[] { 0x362, 0x381, 0x385 }.Select(handle => Entity(doc, handle)).ToArray();
        Assert.Equal(["0", "A-VPORT", "A-VPORT"], viewports.Select(v => v.LayerName));
        Assert.All(viewports, v => AssertByLayer(v, PaperSpace, DwgSpace.Paper));
        Assert.Equal([(230.0, 257.0), (130.0, 127.0)], viewports[1..].Select(v => (v.Viewport!.Width, v.Viewport.Height)));
        Assert.Equal([new(135, 148.5, 0), new(335, 213.5, 0)], viewports[1..].Select(v => v.Viewport!.Center));
    }

    [Theory]
    [InlineData(0x381UL)]
    [InlineData(0x385UL)]
    public void FloorPlan_ActivatingAFloatingViewportDoesNotChangeSheetProjection(ulong activeViewport)
    {
        const ulong layoutHandle = 0xD3, sheetViewport = 0x362;
        var original = Open(FloorPlan);
        byte[] file = File.ReadAllBytes(TestFiles.PublicDrawing(FloorPlan));
        SetActiveViewport(file, original, activeViewport);
        using var stream = new MemoryStream(file);
        var changed = DwgDocument.Open(stream, options: new() { Strict = true, VerifyChecksums = true });
        var layout = Assert.Single(changed.Layouts, l => l.Handle == layoutHandle);
        Assert.Equal(activeViewport, layout.LastActiveViewportHandle);
        Assert.Equal(sheetViewport, layout.SheetViewportHandle);

        AssertSameSheet(original, changed);
    }

    [Theory]
    [InlineData(0x362UL)] // the sheet viewport itself was active last
    [InlineData(0x381UL)] // a floating viewport was
    [InlineData(0UL)] // none was
    public void FloorPlan_AnUndecodedSheetViewportDoesNotPromoteAFloatingOne(ulong activeViewport)
    {
        const ulong layoutHandle = 0xD3, sheetViewport = 0x362;
        var original = Open(FloorPlan);
        byte[] file = File.ReadAllBytes(TestFiles.PublicDrawing(FloorPlan));
        SetActiveViewport(file, original, activeViewport);
        Damage(file, original, sheetViewport);
        using var stream = new MemoryStream(file);
        var changed = DwgDocument.Open(stream, options: new() { VerifyChecksums = true });

        Assert.Contains(changed.Objects, o => o.Handle == sheetViewport && o.TypeName == "VIEWPORT");
        Assert.DoesNotContain(changed.Entities, e => e.Handle == sheetViewport);
        var layout = Assert.Single(changed.Layouts, l => l.Handle == layoutHandle);
        Assert.Null(layout.SheetViewportHandle);
        Assert.Equal(activeViewport == 0 ? null : activeViewport, layout.OverallViewportHandle);
        Assert.Equal([0x381UL, 0x385UL], layout.ViewportHandles);

        AssertSameSheet(original, changed);
        Assert.DoesNotContain("1", ViewportIds(changed));
    }

    [Theory]
    [InlineData(0x381UL)]
    [InlineData(0x385UL)]
    public void FloorPlan_AnUndecodedFloatingViewportLeavesTheSheetViewportKnown(ulong damaged)
    {
        const ulong layoutHandle = 0xD3, sheetViewport = 0x362;
        var original = Open(FloorPlan);
        byte[] file = File.ReadAllBytes(TestFiles.PublicDrawing(FloorPlan));
        Damage(file, original, damaged);
        using var stream = new MemoryStream(file);
        var changed = DwgDocument.Open(stream, options: new() { VerifyChecksums = true });

        Assert.DoesNotContain(changed.Entities, e => e.Handle == damaged);
        Assert.Equal(sheetViewport, Assert.Single(changed.Layouts, l => l.Handle == layoutHandle).SheetViewportHandle);
        Assert.Equal(["1", "2"], ViewportIds(changed));
    }

    /// <summary>Stores another last active viewport in the floor plan's sheet layout; zero stores none.</summary>
    private static void SetActiveViewport(byte[] file, DwgDocument original, ulong activeViewport)
    {
        const ulong layoutHandle = 0xD3, sheetViewport = 0x362;
        PatchRecord(file, original, layoutHandle, (info, bodyStart) =>
        {
            var payload = new BitReaderMsb(file[bodyStart..(bodyStart + info.BitsLength)]);
            int length = info.BitsLength * 8;
            int handleBits = (int)ObjectRecordPreamble.ReadUpToHandle(payload, 2000, length);
            payload.SeekBit(length - handleBits);
            while (payload.ReadHandle().ResolveTarget(layoutHandle) != PaperSpace) { }
            int activeBit = payload.PositionBit;
            var oldActive = payload.ReadHandle();
            Assert.Equal(sheetViewport, oldActive.ResolveTarget(layoutHandle));
            Assert.Equal(2, payload.PositionBit / 8 - activeBit / 8 - 1); // two-byte target plus code/length byte
            for (int i = 0; i < 16; i++)
            {
                int bit = bodyStart * 8 + activeBit + 8 + i;
                byte mask = (byte)(0x80 >> (bit % 8));
                file[bit / 8] = (activeViewport & (1UL << (15 - i))) != 0 ? (byte)(file[bit / 8] | mask) : (byte)(file[bit / 8] & ~mask);
            }
        });
    }

    /// <summary>Makes a record of the floor plan undecodable past its type and handle, with a valid CRC.</summary>
    private static void Damage(byte[] file, DwgDocument original, ulong handle) =>
        PatchRecord(file, original, handle, (info, bodyStart) =>
            file.AsSpan(bodyStart + 10, info.BitsLength - 10).Fill(0xFF));

    /// <summary>Changes the body of one record of the floor plan and renews the record's CRC.</summary>
    private static void PatchRecord(byte[] file, DwgDocument original, ulong handle, Action<DwgObjectInfo, int> change)
    {
        var info = Assert.Single(original.Objects, o => o.Handle == handle);
        var diskMap = DwgHandleMap.Parse(original.ReadSection("AcDb:Handles")); // absolute on disk before rebasing
        int start = checked((int)diskMap.Find(handle)!.Offset);
        int bodyStart = start + info.BitsStart - checked((int)info.StreamOffset);
        change(info, bodyStart);
        int crc = bodyStart + info.BitsLength;
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(crc), DwgCrc.Crc16(0xC0C1, file.AsSpan(start, crc - start)));
    }

    /// <summary>Asserts that the paper sheet of the scene shows the same projected geometry in both documents.</summary>
    private static void AssertSameSheet(DwgDocument original, DwgDocument changed)
    {
        var options = new DwgSceneOptions { ModelKey = "floor-plan", IncludePaperSpace = true, LengthUnit = "mm" };
        var expected = DwgSceneReader.Read(original, options);
        var actual = DwgSceneReader.Read(changed, options);
        var expectedSheet = Assert.Single(expected.Sheets, s => !s.IsModelSpace);
        var actualSheet = Assert.Single(actual.Sheets, s => !s.IsModelSpace);
        Assert.Equal(9, expectedSheet.ElementIds.Count);
        Assert.Equal(expectedSheet.ElementIds, actualSheet.ElementIds);
        Assert.Equal(expected.Document.Geometries.SelectMany(g => g.Vertices), actual.Document.Geometries.SelectMany(g => g.Vertices));
    }

    /// <summary>The DXF viewport numbers (group 69) of the active paper sheet, where 1 names the sheet viewport.</summary>
    private static string[] ViewportIds(DwgDocument document)
    {
        using var stream = new MemoryStream();
        DwgDxfExporter.WriteDrawing(document, stream);
        stream.Position = 0;
        return [.. DxfReader.Read(stream).Entities.Where(e => e.Type == "VIEWPORT").Select(e => e.Value(69))];
    }

    [Fact]
    public void Attributes_AreListedUnderTheirInsertInStoredOrder()
    {
        var doc = Open(Attributes);

        var insert = Entity(doc, 0x2E4);
        Assert.Equal(("INSERT", "0", "TB"), (insert.TypeName, insert.LayerName!, insert.BlockName!));
        AssertByLayer(insert, ModelSpace, DwgSpace.Model);
        Assert.Equal([(0x2E6UL, "SHEET", "A-02"), (0x2E7UL, "TITLE", "HOUSE")],
            insert.Attributes.Select(a => (a.Handle, a.Attrib!.Tag, a.Text!)));
        Assert.All(insert.Attributes, a => Assert.Equal((0x2E4UL, "0", 256), (a.OwnerHandle!.Value, a.LayerName!, a.ColorIndex)));
        AssertClose([10, 10, 0, 5], insert.Attributes[0].Geometry![..4]);
        AssertClose([10, 25, 0, 5], insert.Attributes[1].Geometry![..4]);
        Assert.Equal(("SEQEND", (ulong?)0x2E4), (Entity(doc, 0x2E5).TypeName, Entity(doc, 0x2E5).OwnerHandle));

        var block = Assert.Single(doc.Blocks, b => b.Name == "TB");
        Assert.Equal([0x2DCUL, 0x2DDUL, 0x2DEUL], block.OwnedEntityHandles);
        Assert.Equal([("SHEET", "A-01"), ("TITLE", "PLAN")],
            new ulong[] { 0x2DD, 0x2DE }.Select(handle => Entity(doc, handle)).Select(a => (a.Attrib!.Tag, a.Text!)));
    }

    [Fact]
    public void PolylineArcs_KeepTheStoredVertexOrderAndBulge()
    {
        var doc = Open(PolylineArcs);

        var polyline = Entity(doc, 0x2D7);
        Assert.Equal(("POLYLINE_2D", "0"), (polyline.TypeName, polyline.LayerName!));
        AssertByLayer(polyline, ModelSpace, DwgSpace.Model);
        AssertClose([1, 0, 0, 0, 0, 100, 0, 0.9999999999999998, 100, 60, 0, 0, 60, 0], polyline.Geometry);
        Assert.All(new ulong[] { 0x2D9, 0x2DA, 0x2DB, 0x2DC },
            handle => Assert.Equal(("VERTEX_2D", (ulong?)0x2D7), (Entity(doc, handle).TypeName, Entity(doc, handle).OwnerHandle)));
    }

    /// <summary>A drawing of an independent writer (ACadSharp): the expected values are the ones it was given.</summary>
    [Fact]
    public void Polylines_HaveTheAuthoredVertices()
    {
        var doc = Open(Polylines);

        Assert.Equal([1, 5, 1, 2, 0.25, 11, 3, -0.5, 12, 14, 0], Single("LWPOLYLINE").Geometry!);
        Assert.Equal([0, 6, 21, 2, 0.75, 31, 4, 0], Single("POLYLINE_2D").Geometry!);
        Assert.Equal([1, 41, 1, 2, 51, 3, 4, 52, 13, 5], Single("POLYLINE_3D").Geometry!);
        var mesh = Single("POLYLINE_MESH").PolygonMesh!;
        Assert.Equal((3, 2, 7, 9), (mesh.MVertexCount, mesh.NVertexCount, mesh.MDensity, mesh.NDensity));
        Assert.Equal([new(81, 1, 0), new(81, 6, 0.5), new(91, 1, 1), new(91, 6, 1.5), new(101, 1, 2), new(101, 6, 2.5)],
            mesh.Vertices);

        DwgEntity Single(string typeName) => Assert.Single(doc.Entities, e => e.TypeName == typeName);
    }

    /// <summary>Opens a committed drawing, which must read without a diagnostic.</summary>
    private static DwgDocument Open(string fileName)
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing(fileName), new DwgReaderOptions { VerifyChecksums = true });
        Assert.Empty(doc.Diagnostics);
        return doc;
    }

    private static DwgEntity Entity(DwgDocument doc, ulong handle) => Assert.Single(doc.Entities, e => e.Handle == handle);

    private static void AssertByLayer(DwgEntity entity, ulong owner, DwgSpace space)
    {
        Assert.Equal(((ulong?)owner, space, 256, (short?)-1, 1.0, false),
            (entity.OwnerHandle, entity.Space, entity.ColorIndex, entity.LineWeight, entity.LineTypeScale, entity.IsInvisible));
        Assert.Equal(DwgLinetypeSource.ByLayer, entity.LinetypeSource);
    }

    private static void AssertClose(double[] expected, double[]? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.InRange(actual[i] - expected[i], -1e-7, 1e-7);
        }
    }
}
