using DwgIO.Dxf;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

/// <summary>
/// What the committed R13, R14 and R2000 drawings hold, for what DwgIO supports in these releases: the container,
/// the object inventory and the classes, and for R2000 the header variables and tables. No expected value was read
/// with DwgIO. Section sizes and handles come from each file's own locator table and object map, R13 and R14 records
/// from ACadSharp 3.8.35 and the type codes of the records, and R2000 values from AutoCAD's DXF export of the source
/// drawing (test-files/public/README.md).
/// </summary>
[Trait("Category", "Fixtures")]
public class LegacyFixtureTests
{
    private const string R13 = DwgFixtureTests.R13Drawing;
    private const string R14 = DwgFixtureTests.R14Drawing;
    private const string R2000 = DwgFixtureTests.R2000Drawing;

    // Inventory-only for R13/R14; their header variables and some entity types are still unread.
    private static DwgDocument Open(string fileName) => DwgDocument.Open(TestFiles.PublicDrawing(fileName),
        new DwgReaderOptions { VerifyChecksums = true, ReadEntities = fileName == R2000, ReadHeader = fileName == R2000 });

    [Theory]
    [InlineData(R13, "AC1012", "Header:495 Classes:38 Handles:286 ObjFreeSpace:53 Preview:3259")]
    [InlineData(R14, "AC1014", "Header:356 Classes:332 Handles:207 ObjFreeSpace:53 Template:4 AuxHeader:123 Preview:37")]
    [InlineData(R2000, "AC1015", "Header:555 Classes:1256 Handles:1105 Template:4 AuxHeader:123 Preview:24199")]
    public void Container_ListsTheSections(string fileName, string magic, string sections)
    {
        var doc = Open(fileName);

        Assert.Equal(magic, doc.Version.Magic);
        Assert.Equal(DwgContainerFamily.R13R15, doc.Version.Family);
        // The object area has no locator record.
        Assert.Single(doc.Sections, section => section.Name == "AcDb:AcDbObjects");
        var located = doc.Sections.Where(section => section.Name != "AcDb:AcDbObjects")
            .Select(section => $"{section.Name["AcDb:".Length..]}:{section.Size}");
        Assert.Equal(sections.Split(' ').Order(), located.Order());
    }

    // The R14 drawing has no thumbnail and other drawings may have none, so only these two must give a bitmap.
    // The offsets and sizes are the bitmap entries of the files' own preview directories.
    [Theory]
    [InlineData(R13, 9033, 3124)]
    [InlineData(R2000, 339, 24064)]
    public void Preview_IsTheStoredBitmap(string fileName, int start, int size)
    {
        var preview = Assert.IsType<DwgPreview>(Open(fileName).Preview);

        Assert.Equal(DwgPreviewImageKind.Bmp, preview.ImageKind);
        // The reader puts a 14-byte BMP file header before the stored bitmap.
        Assert.Equal("BM"u8.ToArray(), preview.ImageBytes[..2]);
        Assert.Equal(File.ReadAllBytes(TestFiles.PublicDrawing(fileName))[start..(start + size)], preview.ImageBytes[14..]);
    }

    [Theory]
    [InlineData(R13, 116, "1-3 5-15 18 1B-1E 20-25 27-7A 9B")]
    [InlineData(R14, 79, "1-4F")]
    [InlineData(R2000, 343, "1-3 5-A C-12 14-1A 1F-22 27 5E-5F 63 6A-6B 7E-7F 84 9E D2-D5 EA EC-FF 10C-10D 12D-12E "
        + "132-137 13B-13C 145-146 162 165 173-177 1AE-1B0 1BE-1CE 1E4-1E6 1EF-1F3 1F7-1FB 1FF-200 205 216-217 "
        + "219-21C 227-228 259-25A 2D7-2DF 2E1-31A 321-32C 335-342 34C-35F 362-364 370 381-383 385-387 38F 39F-3A3 "
        + "481 51D-520 565-5B4")]
    public void Inventory_ListsEveryMappedObject(string fileName, int count, string handles)
    {
        var doc = Open(fileName);
        var expected = Handles(handles);

        Assert.Equal(count, expected.Count);
        Assert.Equal(expected, doc.Objects.Select(o => o.Handle).Order());
        Assert.Equal(expected, doc.HandleMap!.Entries.Select(entry => entry.Handle).Order());
    }

    [Theory]
    [InlineData(R13, "BLOCK_CONTROL", "1")]
    [InlineData(R13, "LAYER_CONTROL", "2")]
    [InlineData(R13, "LAYER", "F 1D-1E 20-21")]
    [InlineData(R13, "LTYPE", "12-14")]
    [InlineData(R13, "STYLE", "10 1C")]
    [InlineData(R13, "BLOCK_RECORD", "15 18")]
    [InlineData(R13, "BLOCK", "22 24")]
    [InlineData(R13, "ENDBLK", "23 25")]
    [InlineData(R13, "POLYLINE_2D", "27")]
    [InlineData(R13, "VERTEX_2D", "28-2B")]
    [InlineData(R13, "SEQEND", "2C")]
    [InlineData(R13, "LINE", "2D-60 65-66 68 6B 6D 6F 75-79")]
    [InlineData(R13, "TEXT", "61-64 6C 6E 70-74")]
    [InlineData(R13, "TRACE", "67 69-6A")] // object type 32 in the records; ACadSharp lists them as SOLID
    [InlineData(R14, "LAYER", "3C 48")]
    [InlineData(R14, "LTYPE", "2B 3A-3B")]
    [InlineData(R14, "STYLE", "2D 49")]
    [InlineData(R14, "BLOCK_RECORD", "40 44 4A")]
    [InlineData(R14, "BLOCK", "41 45 4B")]
    [InlineData(R14, "ENDBLK", "42 46 4C")]
    [InlineData(R14, "VIEWPORT", "47")]
    [InlineData(R14, "CIRCLE", "4D")]
    [InlineData(R14, "LINE", "4E")]
    [InlineData(R2000, "BLOCK_CONTROL", "1")]
    [InlineData(R2000, "LAYER_CONTROL", "2")]
    [InlineData(R2000, "LAYER", "10 2D7-2D9 2E2")]
    [InlineData(R2000, "LTYPE", "14-16")]
    [InlineData(R2000, "STYLE", "11 132")]
    [InlineData(R2000, "APPID", "12 9E 133-136 165 217 316")]
    [InlineData(R2000, "DIMSTYLE", "27 137 1B0")]
    [InlineData(R2000, "VPORT", "EA")]
    [InlineData(R2000, "LAYOUT", "22 D3")]
    [InlineData(R2000, "BLOCK_RECORD", "1F D2 2E3 2F0 2FD 30A 318 32A 340 358")]
    [InlineData(R2000, "LWPOLYLINE", "2DA")]
    [InlineData(R2000, "CIRCLE", "2DD")]
    [InlineData(R2000, "ARC", "34D")]
    [InlineData(R2000, "VIEWPORT", "362 381 385")]
    public void Inventory_NamesTheObjectTypes(string fileName, string typeName, string handles)
    {
        var doc = Open(fileName);

        Assert.Equal(Handles(handles), doc.Objects.Where(o => o.TypeName == typeName).Select(o => o.Handle).Order());
    }

    [Theory]
    [InlineData("LINE", 21)]
    [InlineData("POINT", 24)]
    [InlineData("SOLID", 14)]
    [InlineData("MTEXT", 8)]
    [InlineData("DIMENSION_", 8)]
    [InlineData("BLOCK", 10)]
    [InlineData("ENDBLK", 10)]
    [InlineData("MATERIAL", 3)]
    [InlineData("DIMASSOC", 3)]
    [InlineData("SCALE", 17)]
    [InlineData("VISUALSTYLE", 24)]
    public void R2000Inventory_CountsTheObjectsAutoCadExported(string typeName, int count)
    {
        var doc = Open(R2000);

        // The DXF has one DIMENSION record type; DwgIO names each dimension variant.
        Assert.Equal(count, doc.Objects.Count(o => typeName.EndsWith('_')
            ? o.TypeName.StartsWith(typeName, StringComparison.Ordinal)
            : o.TypeName == typeName));
    }

    [Theory]
    [InlineData(R13, "F:0:7", "1D:BORDER:7", "1E:TEXT:2", "20:GRAPH:7", "21:BLOCKS:7")]
    [InlineData(R14, "3C:0:7", "48:Walls:1")]
    public void LegacyLayers_MatchIndependentReader(string fileName, params string[] expected)
    {
        var doc = Open(fileName);
        Assert.Equal(expected, doc.Layers.OrderBy(l => l.Handle).Select(l => $"{l.Handle:X}:{l.Name}:{l.ColorIndex}"));
        Assert.All(doc.Layers, l =>
        {
            Assert.True(l.IsOn && l.IsPlottable);
            Assert.False(l.IsFrozen || l.IsLocked || l.IsFrozenInNewViewports);
            Assert.Equal(-3, l.LineWeight);
            Assert.Equal(fileName == R13 ? 0x14ul : 0x3Bul, l.References!.Linetype!.Value.Target);
            Assert.Null(l.References!.PlotStyle);
        });
    }

    [Theory]
    [InlineData(0x67ul, 1.75, 3.0, 1.0, 1.1)]
    [InlineData(0x69ul, 3.0, 5.0, 1.1, 1.2)]
    [InlineData(0x6Aul, 5.0, 7.0, 1.0, 1.1)]
    public void R13Traces_MatchStoredCorners(ulong handle, double left, double right, double bottom, double top)
    {
        // Expected corners read directly from the CRC-verified R13 records using
        // the documented explicit thickness/elevation, raw XY pairs and extrusion.
        var doc = DwgDocument.Open(TestFiles.PublicDrawing(R13),
            new DwgReaderOptions { VerifyChecksums = true, ReadHeader = false });
        var trace = Assert.Single(doc.Entities, e => e.Handle == handle);
        Assert.Equal("TRACE", trace.TypeName);
        Assert.Equal(DwgEntityKind.Solid, trace.Kind);
        double[] expected = [left, top, 0, left, bottom, 0, right, top, 0, right, bottom, 0];
        Assert.Equal(expected.Length, trace.Geometry!.Length);
        for (int i = 0; i < expected.Length; i++)
            Assert.Equal(expected[i], trace.Geometry[i], 12);
        Assert.Equal(0, trace.SolidThickness);
        Assert.Null(trace.SolidExtrusion);
        Assert.Equal(0x1Eul, trace.LayerHandle);
        Assert.False(trace.LayerUnread);
    }

    [Fact]
    public void R13Polyline_MatchesStoredHeaderAndVertexSequence()
    {
        // The header and four linked vertices are read independently from the
        // committed drawing's CRC-verified R13 records.
        var doc = DwgDocument.Open(TestFiles.PublicDrawing(R13),
            new DwgReaderOptions { VerifyChecksums = true, ReadHeader = false });
        var polyline = Assert.Single(doc.Entities, e => e.Handle == 0x27);
        Assert.Equal("POLYLINE_2D", polyline.TypeName);
        Assert.Equal(DwgEntityKind.Polyline, polyline.Kind);
        Assert.Equal([1, 0, 1.5, 10.5, 0, 16.5, 10.5, 0, 16.5, 0.5, 0, 1.5, 0.5, 0], polyline.Geometry!);
        Assert.Equal(1u, polyline.Polyline2dFlags);
        Assert.Equal(0u, polyline.Polyline2dCurveType);
        Assert.Equal(0, polyline.PolylineThickness);
        Assert.Null(polyline.PolylineDefaultWidths);
        Assert.Null(polyline.PolylineExtrusion);
        Assert.Equal(0x1Dul, polyline.LayerHandle);
        Assert.Equal("BORDER", polyline.Layer?.Name);
        Assert.False(polyline.LayerUnread);

        using var partial = new MemoryStream();
        DwgDxfExporter.Write(doc, partial);
        CheckDxf(partial);
        using var whole = new MemoryStream();
        DwgDxfExporter.WriteDrawing(doc, whole);
        CheckDxf(whole);

        static void CheckDxf(MemoryStream stream)
        {
            stream.Position = 0;
            var dxf = DxfReader.Read(stream);
            var header = Assert.Single(dxf.ModelSpace, e => e.Type == "POLYLINE" && e.Layer == "BORDER");
            Assert.Equal(0, header.Double(30));
            Assert.Equal(1, header.Int(70) & 1);
            Assert.Equal(new[] { (1.5, 10.5, 0d), (16.5, 10.5, 0d), (16.5, 0.5, 0d), (1.5, 0.5, 0d) },
                header.Children.Select(vertex => (vertex.Double(10), vertex.Double(20), vertex.Double(30))));
            Assert.NotNull(header.SequenceEnd);
        }
    }

    [Fact]
    public void R13Text_MatchesIndependentReader()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing(R13),
            new DwgReaderOptions { VerifyChecksums = true, ReadHeader = false });
        var texts = doc.Entities.Where(e => e.Kind == DwgEntityKind.Text).ToArray();
        Assert.Equal(Handles("61-64 6C 6E 70-74"), texts.Select(e => e.Handle).Order());
        var title = Assert.Single(texts, e => e.Handle == 0x61);
        Assert.Equal("BAR GRAPH", title.Text);
        Assert.Equal([9, 9.25, 0, 0.37, 0, 1, 0, 1, 0], title.Geometry!);
        AssertPoint(7.3966666666666665, 9.25, 0, Assert.IsType<DwgPoint3D>(title.TextInsertionPoint));
        Assert.Equal(new DwgPoint3D(9, 9.25, 0), title.TextAlignmentPoint);
        Assert.Equal(0x1Cul, title.TextStyleHandle);
        Assert.Equal(0x1Eul, title.LayerHandle);
        Assert.Equal("TEXT", title.Layer?.Name);
        Assert.Equal(256, title.ColorIndex);
        Assert.True(title.IsModelSpace);
        var label = Assert.Single(texts, e => e.Handle == 0x71);
        Assert.Equal("PROJECT", label.Text);
        Assert.Null(label.TextAlignmentPoint);
        AssertPoint(14.081258915075269, 10.333285740043204, 0, Assert.IsType<DwgPoint3D>(label.TextInsertionPoint));
    }

    [Fact]
    public void R14Text_MatchesStoredPlacementAndCommonData()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing("text-ac1014.dwg"),
            new DwgReaderOptions { VerifyChecksums = true, ReadHeader = false });
        Assert.Equal("AC1014", doc.Version.Magic);
        var text = Assert.Single(doc.Entities, e => e.Kind == DwgEntityKind.Text);
        Assert.Equal(0x49ul, text.Handle);
        Assert.Equal("Legacy label", text.Text);
        Assert.Equal([8.5, -6.25, 3.25, 1.5, 0.4, 0.75, 0.2, 1, 0], text.Geometry!);
        Assert.Equal(new DwgTextPlacement(new(1.25, 2.5, 3.25), new(8.5, -6.25, 3.25), -0.5, 0), text.TextPlacement);
        Assert.Null(text.TextExtrusion);
        Assert.Equal(0x2Dul, text.TextStyleHandle);
        Assert.Equal(0x48ul, text.LayerHandle);
        Assert.Equal("Notes", text.Layer?.Name);
        Assert.Equal(6, text.ColorIndex);
        Assert.Equal(2.5, text.LineTypeScale);
        // R14 does not yet read the LTYPE table, so check the stored BYLAYER record reference itself.
        Assert.Equal(0x2Bul, text.CommonHandles?.Linetype?.TargetOrNull);
        Assert.False(text.IsInvisible);
        Assert.True(text.IsModelSpace);
    }

    [Theory]
    [InlineData(R13, 0x18ul, 0x15ul, "*MODEL_SPACE", "*PAPER_SPACE", 2)]
    [InlineData(R14, 0x40ul, 0x44ul, "*Model_Space", "*Paper_Space", 3)]
    public void LegacyBlockTablesPreserveStoredNamesAndControlReferences(string fileName,
        ulong model, ulong paper, string modelName, string paperName, int count)
    {
        // The handles and delimiter names are independently available in the
        // CRC-verified public fixture records and their BLOCK_CONTROL.
        var doc = Open(fileName);
        Assert.Equal(count, doc.Blocks.Count);
        Assert.Equal(model, doc.BlockTable.ModelSpaceHandle);
        Assert.Equal(paper, doc.BlockTable.PaperSpaceHandle);
        var modelBlock = Assert.Single(doc.Blocks, b => b.Handle == model);
        var paperBlock = Assert.Single(doc.Blocks, b => b.Handle == paper);
        Assert.Equal((modelName, DwgSpace.Model), (modelBlock.Name, modelBlock.Space));
        Assert.Equal((paperName, DwgSpace.Paper), (paperBlock.Name, paperBlock.Space));
        Assert.All(doc.BlockTable.Records, b => Assert.True(b.IsComplete));
        Assert.All(doc.Blocks, b => Assert.Null(b.LayoutHandle)); // No layout reference is stored in R13/R14.
        Assert.Empty(modelBlock.OwnedEntityHandles); // Inventory-only here; no decoded entity order.
        if (fileName == R14)
        {
            var mark = Assert.Single(doc.Blocks, b => b.Handle == 0x4A);
            Assert.Equal(("Mark", DwgSpace.BlockDefinition), (mark.Name, mark.Space));
        }
    }

    [Fact]
    public void R14BlockMembershipSeparatesModelPaperAndDefinitionGeometry()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing(R14),
            new DwgReaderOptions { VerifyChecksums = true, ReadHeader = false });
        var mark = Assert.Single(doc.Blocks, b => b.Name == "Mark");
        Assert.Equal([0x4Dul], mark.OwnedEntityHandles);
        Assert.Equal(DwgSpace.BlockDefinition, Assert.Single(doc.Entities, e => e.Handle == 0x4D).Space);
        Assert.Equal([0x4Eul], Assert.Single(doc.Blocks, b => b.Space == DwgSpace.Model).OwnedEntityHandles);
        var paper = Assert.Single(doc.BlockTable.Records, b => b.Info.Space == DwgSpace.Paper);
        // R14 VIEWPORT is not decoded yet; preserve the stored sequence, not fictitious geometry.
        Assert.Equal(0x47ul, paper.FirstEntity!.Value.Target);
        Assert.Equal(0x47ul, paper.LastEntity!.Value.Target);
        Assert.Empty(paper.Info.OwnedEntityHandles);
        Assert.Contains(doc.Objects, o => o.Handle == 0x47);
        Assert.DoesNotContain(doc.Entities, e => e.Handle == 0x47);
    }

    [Fact]
    public void R13AndR14Drawings_ReportNothingButTheUnreadTables()
    {
        foreach (string fileName in new[] { R13, R14 })
        {
            Assert.All(Open(fileName).Diagnostics,
                diagnostic => Assert.True(diagnostic.StartsWith("R13-R14 table records are not read", StringComparison.Ordinal)
                    || diagnostic.StartsWith("R13-R2000 block membership is not read", StringComparison.Ordinal), diagnostic));
        }
    }

    [Fact]
    public void R13Classes_AreEmpty() => Assert.Empty(Open(R13).Classes);

    [Theory]
    [InlineData(R14, "500 SCALE AcDbScale 1153", "501 MLEADERSTYLE AcDbMLeaderStyle 4095",
        "502 TABLESTYLE AcDbTableStyle 4095", "503 DICTIONARYVAR AcDbDictionaryVar 0",
        "504 MATERIAL AcDbMaterial 1153", "505 LAYOUT AcDbLayout 0")]
    [InlineData(R2000, "500 ACDBDICTIONARYWDFLT AcDbDictionaryWithDefault 0", "501 ACDBPLACEHOLDER AcDbPlaceHolder 0",
        "502 LAYOUT AcDbLayout 0", "503 DICTIONARYVAR AcDbDictionaryVar 0", "504 TABLESTYLE AcDbTableStyle 4095",
        "505 MATERIAL AcDbMaterial 1153", "506 VISUALSTYLE AcDbVisualStyle 4095", "507 SCALE AcDbScale 1153",
        "508 MLEADERSTYLE AcDbMLeaderStyle 4095", "509 CELLSTYLEMAP AcDbCellStyleMap 1152",
        "510 EXACXREFPANELOBJECT ExAcXREFPanelObject 33793",
        "511 NPOCOLLECTION AcDbImpNonPersistentObjectsCollection 33921", "512 LAYER_INDEX AcDbLayerIndex 32768",
        "513 SPATIAL_INDEX AcDbSpatialIndex 32768", "514 IDBUFFER AcDbIdBuffer 32768",
        "515 ACDBSECTIONVIEWSTYLE AcDbSectionViewStyle 1025", "516 ACDBDETAILVIEWSTYLE AcDbDetailViewStyle 1025",
        "517 DIMASSOC AcDbDimAssoc 0", "518 RASTERVARIABLES AcDbRasterVariables 0")]
    public void Classes_AreListed(string fileName, params string[] classes)
    {
        var doc = Open(fileName);

        Assert.Equal(classes, doc.Classes.Select(c => $"{c.ClassNumber} {c.DxfName} {c.CppClassName} {c.ProxyFlags}"));
    }

    [Fact]
    public void R2000HeaderVariables_MatchAutoCadsDxf()
    {
        var doc = Open(R2000);

        Assert.Empty(doc.Diagnostics);
        var header = Assert.IsType<DwgHeaderVariables>(doc.HeaderVariables);
        Assert.Equal(DwgInsUnits.Millimeters, header.InsUnits);
        Assert.Equal(1, header.Measurement);
        Assert.Equal((2, 4, 0), (header.LUnits, header.LUprec, header.AUnits));
        AssertPoint(-991.4648703956348, -862.5, 0, header.ExtMin);
        AssertPoint(11213.1565484311, 6991.464870395635, 0, header.ExtMax);
        AssertPoint(20, 20, 0, header.PExtMin);
        Assert.Equal((420.0, 297.0), (header.LimMax.X, header.LimMax.Y));
        Assert.Equal((412.5, 277.0), (header.PLimMax.X, header.PLimMax.Y));
        Assert.Equal((1.0, 1.0, 2.5, 50.0), (header.LtScale, header.CeLtScale, header.TextSize, header.DimScale));
        Assert.Equal((true, true, false, false), (header.PsLtScale, header.FillMode, header.MirrText, header.OrthoMode));
        Assert.Equal((256, -1), (header.CeColorIndex, header.CeLWeight));
        Assert.Equal(".", header.MenuName);
        Assert.Equal("{AEEB0712-6C5E-2040-869E-DE74C28F177E}", header.FingerprintGuid);
        var created = Assert.IsType<DateTime>(header.CreatedUtc);
        Assert.InRange((created - new DateTime(2026, 11, 20, 6, 31, 19, DateTimeKind.Utc)).Duration(),
            TimeSpan.Zero, TimeSpan.FromSeconds(1));
        // One past the highest handle of the object map. The DXF was saved later and has a later seed.
        Assert.Equal(0x5B5ul, header.Handseed);

        var handles = header.Handles;
        Assert.Equal((0x2D9ul, 0x11ul, 0x15ul, 0x27ul),
            (handles.CurrentLayer, handles.CurrentTextStyle, handles.CurrentLinetype, handles.CurrentDimStyle));
        Assert.Equal((0x1Ful, 0xD2ul, 0xCul), (handles.ModelSpaceBlockRecord, handles.PaperSpaceBlockRecord,
            handles.NamedObjectsDictionary));
        Assert.Equal((0x14ul, 0x15ul, 0x16ul),
            (handles.ByBlockLinetype, handles.ByLayerLinetype, handles.ContinuousLinetype));
    }

    [Fact]
    public void R2000Tables_MatchAutoCadsDxf()
    {
        var doc = Open(R2000);

        Assert.Equal(
            [(0x10ul, "0", 7, true), (0x2D7ul, "A-WALL", 7, true), (0x2D8ul, "A-DIMS", 1, true),
                (0x2D9ul, "A-VPORT", 8, true), (0x2E2ul, "Defpoints", 7, false)],
            doc.Layers.OrderBy(l => l.Handle).Select(l => (l.Handle, l.Name, (int)l.ColorIndex, l.IsPlottable)));
        Assert.All(doc.Layers, layer => Assert.Equal((true, false, false, -3),
            (layer.IsOn, layer.IsFrozen, layer.IsLocked, (int)layer.LineWeight)));
        Assert.Equal([(0x14ul, "ByBlock", ""), (0x15ul, "ByLayer", ""), (0x16ul, "Continuous", "Solid line")],
            doc.Linetypes.OrderBy(l => l.Handle).Select(l => (l.Handle, l.Name, l.Description)));
        Assert.Equal([(0x11ul, "Standard", "Arial.ttf", 1.0), (0x132ul, "Annotative", "Arial.ttf", 1.0)],
            doc.TextStyles.OrderBy(s => s.Handle).Select(s => (s.Handle, s.Name, s.FontFile, s.WidthFactor)));

        var blocks = doc.Blocks.ToDictionary(block => block.Handle);
        Assert.Equal(Handles("1F D2 2E3 2F0 2FD 30A 318 32A 340 358"), blocks.Keys.Order());
        Assert.Equal("*Model_Space", blocks[0x1F].Name);
        Assert.Equal("*Paper_Space", blocks[0xD2].Name);
        Assert.Equal(8, blocks.Values.Count(block => block.IsAnonymous));
        Assert.Equal(Handles("2DA-2DF 2E1 2EF 2FC 309 317 329 33F 357"), blocks[0x1F].OwnedEntityHandles);
        Assert.Equal(Handles("362 381 385"), blocks[0xD2].OwnedEntityHandles);
    }

    // Every R2000 drawing, private ones included, must give the header and the records its header points at.
    [Fact]
    public void R2000_ReadsHeaderVariablesAndTables() => DwgFixtureTests.CheckAll("AC1015", path =>
    {
        var doc = DwgDocument.Open(path, new DwgReaderOptions { ReadEntities = false });

        Assert.True(doc.HeaderVariables is not null, $"header not read; diagnostics: {string.Join(" | ", doc.Diagnostics)}");
        var handles = doc.HeaderVariables.Handles;
        Assert.Contains(doc.Layers, layer => layer.Name == "0");
        Assert.Contains(doc.Layers, layer => layer.Handle == handles.CurrentLayer);
        Assert.Contains(doc.TextStyles, style => style.Handle == handles.CurrentTextStyle);
        Assert.Contains(doc.Linetypes, linetype => linetype.Handle == handles.ContinuousLinetype);
        Assert.Contains(doc.Blocks, block => block.Handle == handles.ModelSpaceBlockRecord);
        return true;
    }, "header variables and tables");

    private static void AssertPoint(double x, double y, double z, DwgPoint3D actual)
    {
        Assert.Equal(x, actual.X, 9);
        Assert.Equal(y, actual.Y, 9);
        Assert.Equal(z, actual.Z, 9);
    }

    /// <summary>Expands a list of hexadecimal handles and ranges, such as "1-3 5", in the order written.</summary>
    private static List<ulong> Handles(string ranges)
    {
        var handles = new List<ulong>();
        foreach (string[] ends in ranges.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(range => range.Split('-')))
        {
            ulong last = Convert.ToUInt64(ends[^1], 16);
            for (ulong handle = Convert.ToUInt64(ends[0], 16); handle <= last; handle++)
            {
                handles.Add(handle);
            }
        }

        return handles;
    }
}
