using System.Globalization;
using System.Text;
using DwgIO.Dxf;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

public class DxfDrawingExportTests
{
    private const ulong Model = 0x1F, Paper = 0x1B, Sheet = 0x5A, Door = 0x60;

    public static TheoryData<string> PublicDrawings { get; } =
        [.. Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "PublicFixtures"), "*.dwg").Select(f => Path.GetFileName(f)!)];

    [Theory]
    [MemberData(nameof(PublicDrawings))]
    public void WriteDrawing_PublicDrawingIsStructurallyValidAndAccountsForEveryEntity(string file)
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing(file));
        var (dxf, result) = Export(document);

        AssertStructure(dxf);
        Assert.Equal(document.Entities.Count, result.Written + result.Merged + result.Skipped.Count);
        Assert.All(result.Skipped, s => Assert.Equal(DwgDxfSkipReason.NotDecoded, s.Reason));
        Assert.Equal(result.Written, result.WrittenByType.Values.Sum());

        // A record keeps its handle, so each source entity that is not skipped can be found by it.
        var skipped = result.Skipped.Select(s => s.Handle).ToHashSet();
        var written = dxf.Records.Select(r => r.Handle).ToHashSet();
        Assert.All(document.Entities.Where(e => !skipped.Contains(e.Handle) && e.Kind is not (DwgEntityKind.Vertex or DwgEntityKind.SeqEnd)),
            e => Assert.Contains(e.Handle, written));
    }

    [Fact]
    public void WriteDrawing_EmptyDrawingHasRequiredSectionsTablesAndSpaces()
    {
        var (dxf, result) = Export(Drawing([]));

        AssertStructure(dxf);
        Assert.Equal(["HEADER", "CLASSES", "TABLES", "BLOCKS", "ENTITIES", "OBJECTS"], dxf.Sections);
        Assert.Equal(["VPORT", "LTYPE", "LAYER", "STYLE", "VIEW", "UCS", "APPID", "DIMSTYLE", "BLOCK_RECORD"],
            dxf.Records.Where(r => r.Type == "TABLE").Select(r => r[2]));
        Assert.Equal("AC1021", dxf.Header("$ACADVER"));
        Assert.Equal(["ByBlock", "ByLayer", "Continuous"], dxf.Names("LTYPE"));
        Assert.Equal(["0"], dxf.Names("LAYER"));
        Assert.Equal(["Standard"], dxf.Names("STYLE"));
        Assert.Equal(["*Model_Space", "*Paper_Space"], dxf.Names("BLOCK_RECORD"));
        Assert.Equal(["*Model_Space", "*Paper_Space"], dxf.Names("BLOCK"));
        Assert.Equal((0, 0, 0), (result.Written, result.Merged, result.Skipped.Count));
    }

    [Fact]
    public void WriteDrawing_KeepsPrecisionAndNonAsciiText()
    {
        const double x = 123456.78901234567, y = 1e-17;
        const string text = "Дверь 門 😀 ø ^ 50%%d";
        var (dxf, _) = Export(Drawing(
            [Line(0x100, x, y, layer: "Стены"), Text(0x101, text), MText(0x102, "Окно\\P{\\C1;красное}\nвторая ^I строка")]));

        var line = dxf.Single("LINE");
        Assert.Equal(x, line.Number(10));
        Assert.Equal(y, line.Number(20));
        Assert.Equal("Стены", line[8]);
        Assert.Contains("Стены", dxf.Names("LAYER"));
        Assert.Equal("Дверь 門 \\U+D83D\\U+DE00 ø ^  50%%d", dxf.Single("TEXT")[1]);
        Assert.Equal("Окно\\P{\\C1;красное}^Jвторая ^I строка", dxf.Single("MTEXT")[1]);
    }

    [Fact]
    public void WriteDrawing_EscapesCharactersOutsideTheBasicPlaneInEveryString()
    {
        // AutoCAD does not open a file with four-byte UTF-8 characters.
        const string face = "\U0001F600", escaped = "\\U+D83D\\U+DE00";
        var (dxf, _) = Export(Drawing([Line(0x100, 0, 0, layer: face), MText(0x101, face + face)],
            header: new DwgHeaderVariables { HyperlinkBase = face }));

        Assert.Contains(escaped, dxf.Names("LAYER"));
        Assert.Equal(escaped, dxf.Single("LINE")[8]);
        Assert.Equal(escaped + escaped, dxf.Single("MTEXT")[1]);
        Assert.Equal(escaped, dxf.Header("$HYPERLINKBASE"));
    }

    [Fact]
    public void WriteDrawing_IgnoresCurrentCulture()
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            Assert.Equal("1.5", Export(Drawing([Line(0x100, 1.5, 0)])).Dxf.Single("LINE")[10]);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void WriteDrawing_WritesTheSameFileTwiceAndLeavesTheStreamOpen()
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("block-references-ac1032.dwg"));
        using var first = new MemoryStream();
        using var second = new MemoryStream();
        DwgDxfExporter.WriteDrawing(document, first);
        DwgDxfExporter.WriteDrawing(document, second);
        Assert.True(first.CanWrite);
        Assert.Equal(first.ToArray(), second.ToArray());
        Assert.NotEqual(0xEF, first.ToArray()[0]); // no byte order mark
    }

    [Fact]
    public void WriteDrawing_ReportsEverySkipWithTypeHandleAndReason()
    {
        var duplicate = Line(0x104, 1, 1);
        var document = Drawing(
            [
                Line(0x100, 1, 2),
                Line(0x101, double.NaN, 0),
                Entity(0x102, 0x26, "3DSOLID", DwgEntityKind.Unknown),
                Insert(0x103, block: 0x999),
                duplicate,
                Line(0x104, 2, 2),
                Entity(0x105, 0x10, "POLYLINE_3D", DwgEntityKind.Polyline3d, [0, 0, 0, 0, 1, 1, 1], fitted: true),
                Entity(0x106, 0x4E, "HATCH", DwgEntityKind.Hatch),
                Entity(0x107, 0x0B, "VERTEX_3D", DwgEntityKind.Vertex, owner: 0x105),
                Entity(0x108, 0x02, "ATTRIB", DwgEntityKind.Attrib, owner: 0x103),
            ],
            objects: [new DwgObjectInfo { StreamOffset = 0, SizeBytes = 1, BitsStart = 0, BitsLength = 0, TypeCode = 0x13, Handle = 0x200, StreamHandle = new(0, 2, 0x200) }]);

        var (dxf, result) = Export(document);

        AssertStructure(dxf);
        Assert.Equal(2, result.Written);
        Assert.Equal(new Dictionary<string, int> { ["LINE"] = 2 }, result.WrittenByType);
        Assert.Equal(
            [
                (0x101UL, "LINE", DwgDxfSkipReason.InvalidData),
                (0x102UL, "3DSOLID", DwgDxfSkipReason.NotDecoded),
                (0x103UL, "INSERT", DwgDxfSkipReason.MissingReference),
                (0x104UL, "LINE", DwgDxfSkipReason.Superseded),
                (0x105UL, "POLYLINE_3D", DwgDxfSkipReason.UnsupportedVariant),
                (0x106UL, "HATCH", DwgDxfSkipReason.InvalidData),
                (0x107UL, "VERTEX_3D", DwgDxfSkipReason.MissingReference),
                (0x108UL, "ATTRIB", DwgDxfSkipReason.MissingReference),
                (0x200UL, "LINE", DwgDxfSkipReason.DecodingFailed),
            ],
            result.Skipped.Select(s => (s.Handle!.Value, s.TypeName, s.Reason)));
        Assert.All(result.Skipped, s => Assert.NotEmpty(s.Detail));
        Assert.Equal([DwgDxfSkipReason.DecodingFailed, DwgDxfSkipReason.InvalidData, DwgDxfSkipReason.Superseded],
            result.SkippedByType.Where(c => c.TypeName == "LINE").Select(c => c.Reason));
        Assert.All(result.SkippedByType, c => Assert.Equal(1, c.Count));

        // A skipped entity leaves nothing behind, and of two copies the last one is written.
        Assert.Equal(["1", "2"], dxf.Records.Where(r => r.Type == "LINE").Select(r => r[10]));
        Assert.DoesNotContain(dxf.Records, r => r.Type is "INSERT" or "HATCH" or "POLYLINE" or "ATTRIB");
    }

    [Theory]
    [MemberData(nameof(KindsWithoutData))]
    public void WriteDrawing_EntityWithoutItsDataIsSkippedNotThrown(DwgEntityKind kind)
    {
        var (dxf, result) = Export(Drawing([Entity(0x100, 0x77, "TEST", kind), Line(0x101, 0, 0)]));
        AssertStructure(dxf);
        Assert.Equal(1, result.Written);
        Assert.Equal(0x100UL, Assert.Single(result.Skipped).Handle);
    }

    public static TheoryData<DwgEntityKind> KindsWithoutData { get; } = [.. Enum.GetValues<DwgEntityKind>()];

    [Fact]
    public void WriteDrawing_PlacesEntitiesByOwner()
    {
        var blocks = new[]
        {
            Block(Model, "*Model_Space", DwgSpace.Model, 0x101, 0x100),
            Block(Paper, "*Paper_Space", DwgSpace.Paper),
            Block(Sheet, "*Paper_Space", DwgSpace.Paper), // drawings can store the same name for every sheet
            Block(Door, "Door", DwgSpace.BlockDefinition),
        };
        var layouts = new[]
        {
            new DwgLayoutInfo { Handle = 0x300, Name = "Second", BlockHeaderHandle = Sheet },
            new DwgLayoutInfo { Handle = 0x301, Name = "First", BlockHeaderHandle = Paper },
        };
        var (dxf, result) = Export(Drawing(
            [
                Line(0x100, 0, 0, owner: Model), Line(0x101, 0, 0, owner: Model), Line(0x102, 0, 0, owner: Paper),
                Line(0x103, 0, 0, owner: Sheet), Line(0x104, 0, 0, owner: Door), Insert(0x105, Door, owner: Model),
                Line(0x106, 0, 0, owner: 0x999, isModelSpace: false),
            ], blocks: blocks, layouts: layouts));

        AssertStructure(dxf);
        Assert.Equal(["*Model_Space", "*Paper_Space", "*Paper_Space0", "Door"], dxf.Names("BLOCK_RECORD"));
        // Model space follows the drawing order of its block record.
        Assert.Equal([0x101UL, 0x100UL, 0x105UL, 0x102UL], dxf.In("ENTITIES").Select(r => r.Handle));
        Assert.Equal([0x103UL, 0x104UL], dxf.In("BLOCKS").Where(r => r.Type == "LINE").Select(r => r.Handle));
        Assert.Equal([0x103UL, 0x102UL], dxf.Records.Where(r => r.Type == "LINE" && r.Has(67)).Select(r => r.Handle));
        Assert.Equal("Door", dxf.Single("INSERT")[2]);
        Assert.Equal(DwgDxfSkipReason.MissingReference, Assert.Single(result.Skipped).Reason);

        var names = dxf.Records.Where(r => r.Type == "LAYOUT").ToDictionary(r => r.Values(1).Last(), r => r.Values(330).Last());
        Assert.Equal("1F", names["Model"]);
        Assert.Equal("1B", names["First"]);
        Assert.Equal("5A", names["Second"]);
    }

    [Fact]
    public void WriteDrawing_NumbersAnonymousBlockWhoseBlockEntityNamesAnotherBlock()
    {
        const ulong copy = 0x61, numbered = 0x62;
        var (dxf, _) = Export(Drawing(
            [Begin(0x100, "Door", copy), Begin(0x101, "*U7", numbered), Insert(0x102, copy, owner: Model)],
            blocks:
            [
                Block(Model, "*Model_Space", DwgSpace.Model), Block(Door, "Door", DwgSpace.BlockDefinition),
                Block(copy, "*U", DwgSpace.BlockDefinition), Block(numbered, "*U", DwgSpace.BlockDefinition),
            ]));

        AssertStructure(dxf);
        Assert.Equal(["*Model_Space", "*Paper_Space", "Door", "*U1", "*U7"], dxf.Names("BLOCK_RECORD"));
        Assert.Equal("*U1", dxf.Single("INSERT")[2]);
    }

    [Fact]
    public void WriteDrawing_SkipsReferenceThatMakesABlockContainItself()
    {
        const ulong window = 0x61;
        var (dxf, result) = Export(Drawing(
            [Insert(0x100, Door, owner: Model), Insert(0x101, window, owner: Door), Insert(0x102, Door, owner: window)],
            blocks:
            [
                Block(Model, "*Model_Space", DwgSpace.Model), Block(Door, "Door", DwgSpace.BlockDefinition),
                Block(window, "Window", DwgSpace.BlockDefinition),
            ]));

        Assert.Equal([0x101UL, 0x100UL], dxf.Records.Where(r => r.Type == "INSERT").Select(r => r.Handle));
        Assert.Equal((0x102UL, DwgDxfSkipReason.InvalidData), Assert.Single(result.Skipped) is var s ? (s.Handle!.Value, s.Reason) : default);
    }

    [Fact]
    public void WriteDrawing_MakesTableNamesUniqueAndKeepsReferencesConsistent()
    {
        var linetypes = new[]
        {
            new DwgLinetypeInfo { Handle = 0x14, Name = "BYLAYER" },
            new DwgLinetypeInfo { Handle = 0x15, Name = "Dash", PatternLength = 3, Dashes = [new() { Length = 2 }, new() { Length = -1 }] },
        };
        var line = Line(0x100, 0, 0, layerHandle: 0x11);
        line.Linetype = linetypes[1];
        line.LinetypeSource = DwgLinetypeSource.Explicit;
        var (dxf, _) = Export(Drawing([line],
            layers: [new DwgLayerInfo { Handle = 0x10, Name = "Wall" }, new DwgLayerInfo { Handle = 0x11, Name = "WALL" },
                new DwgLayerInfo { Handle = 0x100, Name = "\u0001" }],
            linetypes: linetypes, styles: [new DwgTextStyleInfo { Handle = 0x16, Name = "", IsShapeFile = true, FontFile = "ltypeshp.shx" }],
            header: new DwgHeaderVariables { Handles = new DwgHeaderHandles { CurrentLayer = 0x11, CurrentLinetype = 0x15 } }));

        AssertStructure(dxf);
        Assert.Equal(["Wall", "WALL_1", "^A", "0"], dxf.Names("LAYER"));
        Assert.Equal("WALL_1", dxf.Single("LINE")[8]);
        Assert.Equal("Dash", dxf.Single("LINE")[6]);
        Assert.Equal(["BYLAYER", "Dash", "ByBlock", "Continuous"], dxf.Names("LTYPE"));
        Assert.Equal(["2", "-1"], dxf.Records.Single(r => r.Type == "LTYPE" && r[2] == "Dash").Values(49));
        Assert.Equal(["", "Standard"], dxf.Names("STYLE"));
        Assert.Equal("WALL_1", dxf.Header("$CLAYER"));
        Assert.Equal("Dash", dxf.Header("$CELTYPE"));
    }

    [Fact]
    public void WriteDrawing_WritesHeaderVariables()
    {
        var (dxf, _) = Export(Drawing([], header: new DwgHeaderVariables
        {
            InsUnits = DwgInsUnits.UsSurveyFeet,
            LtScale = 2.5,
            ExtMin = new(1, 2, 3),
            LimMax = new(4, 5),
            CeLWeight = 25,
            TextSize = 0,
            AUnits = 1,
            CreatedUtc = new DateTime(2000, 1, 2, 12, 0, 0, DateTimeKind.Utc),
            HyperlinkBase = "https://example.org/ä",
        }));

        Assert.Equal("2.5", dxf.Header("$LTSCALE"));
        Assert.Equal("1,2,3", dxf.Header("$EXTMIN"));
        Assert.Equal("4,5", dxf.Header("$LIMMAX"));
        Assert.Equal("25", dxf.Header("$CELWEIGHT"));
        Assert.Equal("1", dxf.Header("$AUNITS"));
        // Julian dates of a drawing count their fraction from midnight.
        Assert.Equal("2451546.5", dxf.Header("$TDCREATE"));
        Assert.Equal("2451546.5", dxf.Header("$TDUCREATE"));
        Assert.Equal("https://example.org/ä", dxf.Header("$HYPERLINKBASE"));
        Assert.Equal("0", dxf.Header("$INSUNITS")); // AC1021 has no US survey units
        Assert.Null(dxf.Header("$TEXTSIZE")); // zero is not a valid size
    }

    [Fact]
    public void WriteDrawing_WritesHatchEdgesAsStored()
    {
        var loop = new DwgHatchLoop
        {
            Flags = 1,
            Edges =
            [
                new DwgHatchLineEdge(new(0, 0), new(4, 0)),
                new DwgHatchArcEdge(new(4, 1), 1, Math.PI / 2, Math.Tau, IsCounterClockwise: false),
                new DwgHatchEllipseEdge(new(2, 2), new(2, 0), 0.5, 0, Math.PI, IsCounterClockwise: true),
                new DwgHatchSplineEdge(1, false, false, [0, 0, 1, 1], [new(0, 2), new(0, 0)], null, [], null, null),
            ],
            BoundaryHandles = [0x100],
        };
        var lines = new[] { new DwgHatchPatternLine(Math.PI / 4, new(0, 0), new(-1, 1), [2, -1]) };
        var (dxf, _) = Export(Drawing([Hatch(0x101, loop, lines, 0x100), Line(0x100, 0, 0), Hatch(0x102, loop, lines, 0x100),]));

        // The boundary follows the first hatch, which still refers to it.
        var hatch = dxf.Records.First(r => r.Type == "HATCH");
        Assert.Equal(["1", "2", "3", "4"], hatch.Values(72));
        Assert.Equal(["90", "0"], hatch.Values(50).Select(v => Rounded(v)));
        Assert.Equal(["360", "180"], hatch.Values(51).Select(v => Rounded(v)));
        Assert.Equal("1", hatch[71]);
        Assert.Contains("100", hatch.Values(330));
        Assert.Equal(["2", "-1"], hatch.Values(49));

        static string Rounded(string v) => Math.Round(double.Parse(v, CultureInfo.InvariantCulture), 9).ToString(CultureInfo.InvariantCulture);
    }

    [Theory]
    [InlineData(7, 8, 7 - Math.Tau, 8 - Math.Tau)]
    [InlineData(6, 7, 6, 7 - Math.Tau)] // crosses the start of the turn
    [InlineData(1, 1 + 2 * Math.Tau, 0, Math.Tau)]
    [InlineData(1.1, 1.1 + Math.Tau, 0, Math.Tau)]
    [InlineData(5.3, 5.3 + Math.Tau, 0, Math.Tau)]
    [InlineData(1, 2, 1, 2)]
    [InlineData(-0.7, -0.7 + Math.Tau - 1e-12, 0, Math.Tau)] // a whole turn that rounding left short
    [InlineData(-0.7, -0.7 + Math.Tau + 1e-12, 0, Math.Tau)] // and past
    public void WriteDrawing_KeepsEllipticalArcsStoredBeyondOneTurn(double start, double end, double expectedStart, double expectedEnd)
    {
        var (dxf, result) = Export(Drawing(
            [Entity(0x100, 0x23, "ELLIPSE", DwgEntityKind.Ellipse, [0, 0, 0, 4, 0, 0, 0.5, start, end, 0, 0, 1])]));

        Assert.Empty(result.Skipped);
        Assert.Equal(expectedStart, dxf.Single("ELLIPSE").Number(41), 12);
        Assert.Equal(expectedEnd, dxf.Single("ELLIPSE").Number(42), 12);
    }

    [Theory]
    [InlineData(0x14, "AcDbOrdinateDimension", 6 | 64 | 128)]
    [InlineData(0x15, "AcDbRotatedDimension", 0 | 128)]
    [InlineData(0x16, "AcDbAlignedDimension", 1 | 128)]
    [InlineData(0x17, "AcDb3PointAngularDimension", 5 | 128)]
    [InlineData(0x18, "AcDb2LineAngularDimension", 2 | 128)]
    [InlineData(0x19, "AcDbRadialDimension", 4 | 128)]
    [InlineData(0x1A, "AcDbDiametricDimension", 3 | 128)]
    [InlineData(500, "AcDbArcDimension", 5 | 128)]
    public void WriteDrawing_WritesDimensionVariants(int typeCode, string subclass, int type)
    {
        var entity = Entity(0x100, (ushort)typeCode, "DIMENSION", DwgEntityKind.Dimension, dimension: new DwgDimensionData
        {
            DefinitionPoint = new(1, 2, 3),
            TextMidPoint = new(4, 5),
            Elevation = 6,
            XLine1Point = new(7, 8, 9),
            IsOrdinateX = typeCode == 0x14 ? true : null,
            CurvePoint = typeCode is 0x19 or 0x1A ? new(10, 11, 12) : null,
            ActualMeasurement = 13,
        });
        var (dxf, result) = Export(Drawing([entity]));

        AssertStructure(dxf);
        Assert.Equal(1, result.Written);
        var dimension = dxf.Single(typeCode == 500 ? "ARC_DIMENSION" : "DIMENSION");
        Assert.Equal(subclass, dimension.Values(100).Last());
        Assert.Equal(type.ToString(CultureInfo.InvariantCulture), dimension[70]);
        Assert.Equal((1, 2, 3), (dimension.Number(10), dimension.Number(20), dimension.Number(30)));
        Assert.Equal((4, 5, 6), (dimension.Number(11), dimension.Number(21), dimension.Number(31)));
        Assert.Equal(typeCode is 0x19 or 0x1A ? 10 : 7, dimension.Number(typeCode is 0x19 or 0x1A ? 15 : 13));
        Assert.Equal("Standard", dimension[3]);
    }

    [Fact]
    public void WriteDrawing_LeavesOutDeletedEntitiesThatTheFileStillHolds()
    {
        // 0x100 is listed by its block, 0x102 by the handle map; nothing lists 0x101.
        var (dxf, result) = Export(Drawing([Line(0x100, 0, 0), Line(0x101, 1, 0), Line(0x102, 2, 0)],
            blocks: [Block(Model, "*Model_Space", DwgSpace.Model, 0x100)], mapped: [0x102]));

        AssertStructure(dxf);
        Assert.Equal(2, dxf.Records.Count(r => r.Type == "LINE"));
        var skipped = Assert.Single(result.Skipped);
        Assert.Equal((0x101UL, DwgDxfSkipReason.Erased), (skipped.Handle, skipped.Reason));
    }

    [Fact]
    public void WriteDrawing_WritesTheObliqueAngleWithTheCommonDimensionGroups()
    {
        var (dxf, _) = Export(Drawing([Entity(0x100, 0x15, "DIMENSION_LINEAR", DwgEntityKind.Dimension,
            dimension: new DwgDimensionData { RotationRadians = 0, ExtensionLineAngleRadians = Math.PI / 4 })]));

        var dimension = dxf.Single("DIMENSION");
        Assert.Equal(45, dimension.Number(52), 12);
        // AutoCAD does not open a file that has it after the subclass marker of the aligned dimension.
        Assert.True(dimension.IndexOf(52, "45") < dimension.IndexOf(100, "AcDbAlignedDimension"));
    }

    /// <summary>Checks that hold for every file: pairs, sections, unique handles below the seed, owners and names that exist.</summary>
    private static void AssertStructure(Dxf dxf)
    {
        Assert.Equal("EOF", dxf.LastRecord);
        var handles = dxf.Records.Where(r => r.Handle != 0).Select(r => r.Handle).ToList();
        var known = handles.ToHashSet();
        Assert.Equal(handles.Count, known.Count);
        Assert.True(ulong.Parse(dxf.Header("$HANDSEED")!, NumberStyles.HexNumber, CultureInfo.InvariantCulture) > handles.Max());

        var layers = dxf.Names("LAYER").ToHashSet();
        var linetypes = dxf.Names("LTYPE").ToHashSet();
        var styles = dxf.Names("STYLE").ToHashSet();
        var blocks = dxf.Names("BLOCK_RECORD").ToHashSet();
        Assert.Equal(blocks.Count, dxf.Names("BLOCK_RECORD").Count);
        Assert.Equal(blocks, dxf.Names("BLOCK").ToHashSet());
        foreach (var record in dxf.Records.Where(r => r.Section != "CLASSES"))
        {
            ulong owner = ulong.Parse(record[330], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            Assert.True(owner == 0 || known.Contains(owner), $"{record.Type} {record.Handle:X}: owner {owner:X}");
            if (record.Section is "BLOCKS" or "ENTITIES")
            {
                Assert.Contains(record[8], layers);
                Assert.All(record.Values(6), l => Assert.Contains(l, linetypes));
                Assert.All(record.Values(7), s => Assert.Contains(s, styles));
            }

            if (record.Type is "INSERT" || (record.Type is "DIMENSION" && record.Has(2)))
            {
                Assert.Contains(record[2], blocks);
            }

            if (record.Type == "LAYER")
            {
                Assert.Contains(record[6], linetypes);
            }
        }
    }

    private static (Dxf Dxf, DwgDxfDrawingResult Result) Export(DwgDocument document)
    {
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.WriteDrawing(document, stream);
        return (new Dxf(new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(stream.ToArray())), result);
    }

    private static DwgDocument Drawing(DwgEntity[] entities, DwgBlockInfo[]? blocks = null, DwgLayoutInfo[]? layouts = null,
        DwgLayerInfo[]? layers = null, DwgLinetypeInfo[]? linetypes = null, DwgTextStyleInfo[]? styles = null,
        DwgHeaderVariables? header = null, DwgObjectInfo[]? objects = null, ulong[]? mapped = null) =>
        new("synthetic.dwg", new DwgFileHeader
        {
            Version = new DwgVersionInfo { Magic = "AC1032", Release = "R2018", Year = 2018, Family = DwgContainerFamily.R2004Family },
            MaintenanceVersion = 0,
            PreviewOffset = 0,
            Codepage = 30,
        }, entities, headerVariables: header, layers: layers, blocks: blocks, layouts: layouts, linetypes: linetypes,
            textStyles: styles, objects: objects,
            handleMap: mapped is null ? null : new DwgHandleMap { Entries = [.. mapped.Select(h => new DwgHandleMapEntry(h, 0))] });

    private static DwgBlockInfo Block(ulong handle, string name, DwgSpace space, params ulong[] entities) =>
        new() { Handle = handle, Name = name, Space = space, OwnedEntityHandles = entities };

    private static DwgEntity Entity(ulong handle, ushort typeCode, string type, DwgEntityKind kind, double[]? geometry = null,
        ulong? owner = null, bool fitted = false, DwgDimensionData? dimension = null) => new()
        {
            Handle = handle,
            TypeCode = typeCode,
            TypeName = type,
            Kind = kind,
            Geometry = geometry,
            ColorIndex = 256,
            OwnerHandle = owner,
            IsPolyline3dFitted = fitted,
            Dimension = dimension,
        };

    private static DwgEntity Line(ulong handle, double x, double y, string? layer = null, ulong? layerHandle = null, ulong? owner = null,
        bool isModelSpace = true) => new()
        {
            Handle = handle,
            TypeCode = 0x13,
            TypeName = "LINE",
            Kind = DwgEntityKind.Line,
            Geometry = [x, y, 0, 1, 1, 1],
            ColorIndex = 256,
            LayerName = layer,
            LayerHandle = layerHandle,
            OwnerHandle = owner,
            IsModelSpace = isModelSpace,
        };

    private static DwgEntity Text(ulong handle, string text) => new()
    {
        Handle = handle,
        TypeCode = 1,
        TypeName = "TEXT",
        Kind = DwgEntityKind.Text,
        Geometry = [0, 0, 0, 2.5, 0, 1, 0, 0, 0],
        TextPlacement = new(new(0, 0, 0), null, 0, 0),
        Text = text,
        ColorIndex = 256,
    };

    private static DwgEntity MText(ulong handle, string text) => new()
    {
        Handle = handle,
        TypeCode = 0x2C,
        TypeName = "MTEXT",
        Kind = DwgEntityKind.MText,
        Geometry = [0, 0, 0, 2.5, 0, 0, 1],
        Text = text,
        ColorIndex = 256,
    };

    private static DwgEntity Begin(ulong handle, string name, ulong record) => new()
    {
        Handle = handle,
        TypeCode = 4,
        TypeName = "BLOCK",
        Kind = DwgEntityKind.Block,
        BlockName = name,
        OwnerHandle = record,
    };

    private static DwgEntity Insert(ulong handle, ulong block, ulong? owner = null) => new()
    {
        Handle = handle,
        TypeCode = 7,
        TypeName = "INSERT",
        Kind = DwgEntityKind.Insert,
        BlockHeaderHandle = block,
        OwnerHandle = owner,
        ColorIndex = 256,
        Insert = new() { InsertionPoint = new(1, 2, 3), Scale = new(1, 1, 1), Rotation = 0, Extrusion = new(0, 0, 1), HasAttributes = false },
    };

    private static DwgEntity Hatch(ulong handle, DwgHatchLoop loop, DwgHatchPatternLine[] lines, ulong boundary)
    {
        Assert.Equal([boundary], loop.BoundaryHandles!);
        return new()
        {
            Handle = handle,
            TypeCode = 0x4E,
            TypeName = "HATCH",
            Kind = DwgEntityKind.Hatch,
            ColorIndex = 256,
            Hatch = new() { PatternName = "TEST", IsAssociative = true, Loops = [loop], PatternLines = lines },
        };
    }

    /// <summary>The group pairs of a file, split into records.</summary>
    private sealed class Dxf
    {
        private readonly Dictionary<string, string> _header = [];

        public Dxf(string text)
        {
            string[] lines = text.Split("\r\n");
            Assert.Equal("", lines[^1]);
            Assert.Equal(1, lines.Length % 2);
            string section = "", variable = "";
            for (int i = 0; i + 1 < lines.Length; i += 2)
            {
                int code = int.Parse(lines[i], CultureInfo.InvariantCulture);
                string value = lines[i + 1];
                LastRecord = code == 0 ? value : LastRecord;
                if (code == 0 && value == "SECTION")
                {
                    Assert.Equal("", section);
                    section = lines[i + 3];
                    Sections.Add(section);
                    i += 2;
                }
                else if (code == 0 && value == "ENDSEC")
                {
                    section = "";
                }
                else if (section == "HEADER")
                {
                    if (code == 9)
                    {
                        Assert.False(_header.ContainsKey(value), value);
                        variable = value;
                    }
                    else
                    {
                        _header[variable] = _header.TryGetValue(variable, out string? first) ? $"{first},{value}" : value;
                    }
                }
                else if (code == 0 && value is not ("EOF" or "ENDTAB"))
                {
                    Records.Add(new Record(value, section));
                }
                else if (code != 0)
                {
                    Records[^1].Add(code, value);
                }
            }

            Assert.Equal("", section);
        }

        public List<string> Sections { get; } = [];

        public List<Record> Records { get; } = [];

        public string LastRecord { get; } = "";

        public string? Header(string name) => _header.GetValueOrDefault(name);

        public List<string> Names(string type) => [.. Records.Where(r => r.Type == type).Select(r => r[2])];

        public IEnumerable<Record> In(string section) => Records.Where(r => r.Section == section);

        public Record Single(string type) => Assert.Single(Records, r => r.Type == type);
    }

    private sealed class Record(string type, string section)
    {
        private readonly List<(int Code, string Value)> _groups = [];

        public string Type { get; } = type;

        public string Section { get; } = section;

        public ulong Handle => _groups.Find(g => g.Code == (Type == "DIMSTYLE" ? 105 : 5)).Value is { } handle && Section != "CLASSES"
            ? ulong.Parse(handle, NumberStyles.HexNumber, CultureInfo.InvariantCulture)
            : 0;

        public string this[int code] => _groups.First(g => g.Code == code).Value;

        public bool Has(int code) => _groups.Exists(g => g.Code == code);

        public List<string> Values(int code) => [.. _groups.Where(g => g.Code == code).Select(g => g.Value)];

        public int IndexOf(int code, string value) => _groups.FindIndex(g => g.Code == code && g.Value.StartsWith(value, StringComparison.Ordinal));

        public double Number(int code) => double.Parse(this[code], CultureInfo.InvariantCulture);

        public void Add(int code, string value) => _groups.Add((code, value));
    }
}
