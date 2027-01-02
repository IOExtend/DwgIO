using System.Globalization;
using System.Text;
using DwgIO.Dxf;
using DwgIO.Internal.Parsing;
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
        // R13 and R14 entity data is not decoded reliably yet (#30), so only the file structure is checked.
        if (document.Version.Magic is "AC1012" or "AC1014") return;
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
    public void WriteDrawing_DescriptionIsOnTheBlockBeginOnly()
    {
        var door = new DwgBlockInfo { Handle = Door, Name = "Door", Description = "Дверь Б – 900", Space = DwgSpace.BlockDefinition };
        var (dxf, _) = Export(Drawing([], blocks: [Block(Model, "*Model_Space", DwgSpace.Model), door]));
        var described = Assert.Single(dxf.Records, r => r.Type == "BLOCK" && r.Has(4));
        Assert.Equal("Door", described[2]);
        Assert.Equal(door.Description, described[4]);
        Assert.DoesNotContain(dxf.Records, r => r.Type == "BLOCK_RECORD" && r.Has(4));
    }

    [Theory]
    // Group 4 holds at most 2,049 UTF-8 bytes: 683 three-byte characters fit, 684 do not. With escaping, each
    // supplementary character becomes 14 bytes, so 146 fit (2,044 bytes) and 147 do not (2,058 bytes).
    [InlineData(false, 683, true)]
    [InlineData(false, 684, false)]
    [InlineData(true, 146, true)]
    [InlineData(true, 147, false)]
    public void WriteDrawing_OmitsADescriptionWhoseEncodedGroupIsTooLong(bool escapeSupplementaryCharacters, int count, bool written)
    {
        string unit = escapeSupplementaryCharacters ? "\U0001F600" : "門";
        string description = string.Concat(Enumerable.Repeat(unit, count));
        var door = new DwgBlockInfo { Handle = Door, Name = "Door", Description = description, Space = DwgSpace.BlockDefinition };

        var (dxf, _) = Export(Drawing([], blocks: [Block(Model, "*Model_Space", DwgSpace.Model), door]),
            escapeSupplementaryCharacters);

        var block = Assert.Single(dxf.Records, r => r.Type == "BLOCK" && r[2] == "Door");
        Assert.Equal(written, block.Has(4));
        if (written)
        {
            string stored = escapeSupplementaryCharacters
                ? string.Concat(Enumerable.Repeat(@"\U+D83D\U+DE00", count)) : description;
            Assert.Equal(stored, block[4]);
            Assert.True(Encoding.UTF8.GetByteCount(block[4]) <= 2049);
        }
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
        Assert.Equal("Дверь 門 😀 ø ^  50%%d", dxf.Single("TEXT")[1]);
        Assert.Equal("Окно\\P{\\C1;красное}^Jвторая ^I строка", dxf.Single("MTEXT")[1]);
    }

    [Fact]
    public void WriteDrawing_EscapesCharactersOutsideTheBasicPlaneInEveryString()
    {
        // The DXF reader of Autodesk Navisworks does not open a file with four-byte UTF-8 characters.
        const string face = "\U0001F600", escaped = "\\U+D83D\\U+DE00";
        var (dxf, _) = Export(Drawing([Line(0x100, 0, 0, layer: face), MText(0x101, face + face), Text(0x102, face + "^\t")],
            header: new DwgHeaderVariables { HyperlinkBase = face }), escapeSupplementaryCharacters: true);

        Assert.Contains(escaped, dxf.Names("LAYER"));
        Assert.Equal(escaped, dxf.Single("LINE")[8]);
        Assert.Equal(escaped + escaped, dxf.Single("MTEXT")[1]);
        Assert.Equal(escaped + "^ ^I", dxf.Single("TEXT")[1]);
        Assert.Equal(escaped, dxf.Header("$HYPERLINKBASE"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WriteDrawing_KeepsLongUnchangedRunsBetweenEscapedMTextCharacters(bool escapeSupplementaryCharacters)
    {
        string run = string.Concat(Enumerable.Repeat("Drawing annotation Дверь 門 ", 40));
        string text = "\n" + run + "🙂\t" + run + "\u2028" + run + "\uD800" + run;
        var (dxf, result) = Export(Drawing([MText(0x100, text)]), escapeSupplementaryCharacters);
        var record = dxf.Single("MTEXT");
        string expected = "^J" + run + (escapeSupplementaryCharacters ? @"\U+D83D\U+DE42" : "🙂")
            + "^I" + run + " " + run + "\uFFFD" + run;
        Assert.Empty(result.Skipped);
        Assert.Equal(expected, string.Concat(record.Values(3)) + record[1]);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(249, false)]
    [InlineData(0, true)]
    [InlineData(249, true)]
    public void WriteDrawing_KeepsSupplementaryMText(int prefixLength, bool escapeSupplementaryCharacters)
    {
        string prefix = new('x', prefixLength);
        string label = prefix + "\U0001F600°";
        var (dxf, result) = Export(Drawing([MText(0x101, label)]), escapeSupplementaryCharacters);

        Assert.Empty(result.Skipped);
        var mtext = dxf.Single("MTEXT");
        string stored = string.Concat(mtext.Values(3)) + mtext[1];
        const string escaped = "\\U+D83D\\U+DE00";
        Assert.Equal(prefix + (escapeSupplementaryCharacters ? escaped : "\U0001F600") + "°", stored);
        Assert.Equal(label, stored.Replace(escaped, "\U0001F600", StringComparison.Ordinal));
        if (prefixLength > 0 && !escapeSupplementaryCharacters)
            Assert.Equal(prefix + "\U0001F600", Assert.Single(mtext.Values(3)));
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
    public void WriteDrawing_LegacyAttDefOnAbsentLayerIsSkippedNotWrittenOnLayerZero()
    {
        const ulong absentLayer = 0x99, presentLayer = 0x10, attDef = 0x100;
        DwgEntity Definition(ulong layer) => new()
        {
            Handle = attDef,
            TypeCode = 0x03,
            TypeName = "ATTDEF",
            Kind = DwgEntityKind.AttDef,
            Geometry = [0, 0, 0, 2.5, 0, 1, 0, 0, 0],
            TextPlacement = new(new(0, 0, 0), null, 0, 0),
            Text = "Mark",
            Attrib = new DwgAttribData { Tag = "MARK", Prompt = "Mark?" },
            ColorIndex = 256,
            OwnerHandle = Model,
            LayerHandle = layer,
            IsModelSpace = true,
        };
        var blocks = new[] { Block(Model, "*Model_Space", DwgSpace.Model, attDef), Block(Paper, "*Paper_Space", DwgSpace.Paper) };

        var (dxf, result) = Export(LegacyDrawing([Definition(absentLayer)], blocks, []));
        AssertStructure(dxf);
        Assert.Equal(0, result.Written);
        var skipped = Assert.Single(result.Skipped);
        Assert.Equal((attDef, "ATTDEF", DwgDxfSkipReason.MissingReference), (skipped.Handle!.Value, skipped.TypeName, skipped.Reason));
        Assert.DoesNotContain(dxf.Records, r => r.Type == "ATTDEF");

        // The same definition on a layer that is in the drawing is written.
        var (present, presentResult) = Export(LegacyDrawing([Definition(presentLayer)], blocks,
            [new DwgLayerInfo { Handle = presentLayer, Name = "Notes" }]));
        AssertStructure(present);
        Assert.Equal(1, presentResult.Written);
        Assert.Empty(presentResult.Skipped);
        Assert.Equal("Notes", Assert.Single(present.Records, r => r.Type == "ATTDEF")[8]);
    }

    private static DwgDocument LegacyDrawing(DwgEntity[] entities, DwgBlockInfo[] blocks, DwgLayerInfo[] layers) =>
        new("synthetic.dwg", new DwgFileHeader
        {
            Version = new DwgVersionInfo { Magic = "AC1014", Release = "R14", Year = 1997, Family = DwgContainerFamily.R13R15 },
            MaintenanceVersion = 0,
            PreviewOffset = 0,
            Codepage = 30,
        }, entities, layers: layers, blocks: blocks);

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
    public void WriteDrawing_KeepsPublicModelInsertionBaseInHeaderAndLayout()
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("model-insbase-ac1032.dwg"));
        var (dxf, result) = Export(document);
        Assert.Empty(result.Skipped);
        Assert.Equal("11.25,-7.5,3.125", dxf.Header("$INSBASE"));
        var layout = Assert.Single(dxf.Records, r => r.Type == "LAYOUT" && r.Values(1).Last() == "Model");
        Assert.Equal((11.25, -7.5, 3.125), (layout.Number(12), layout.Number(22), layout.Number(32)));
        var line = dxf.Single("LINE");
        Assert.Equal((11.25, -7.5, 3.125, 13.25, -4.5, 7.125),
            (line.Number(10), line.Number(20), line.Number(30), line.Number(11), line.Number(21), line.Number(31)));
    }

    [Fact]
    public void WriteDrawing_KeepsInsertionBasesOnlyForTheModelAndActiveSheet()
    {
        var (dxf, _) = Export(Drawing([], blocks:
            [
                Block(Model, "*Model_Space", DwgSpace.Model), Block(Paper, "*Paper_Space", DwgSpace.Paper),
                Block(Sheet, "*Paper_Space", DwgSpace.Paper),
            ], layouts:
            [
                new DwgLayoutInfo { Handle = 0x300, Name = "Active", BlockHeaderHandle = Paper },
                new DwgLayoutInfo { Handle = 0x301, Name = "Other", BlockHeaderHandle = Sheet },
            ], header: new DwgHeaderVariables
            {
                InsBase = new(1.25, -2.5, 3.75), PInsBase = new(-18.5, 7.125, 2.5),
                Handles = new DwgHeaderHandles { ModelSpaceBlockRecord = Model, PaperSpaceBlockRecord = Paper },
            }));
        Assert.Equal("1.25,-2.5,3.75", dxf.Header("$INSBASE"));
        Assert.Equal("-18.5,7.125,2.5", dxf.Header("$PINSBASE"));
        var layouts = dxf.Records.Where(r => r.Type == "LAYOUT").ToDictionary(r => r.Values(1).Last());
        Assert.Equal((1.25, -2.5, 3.75), InsertionBase(layouts["Model"]));
        Assert.Equal((-18.5, 7.125, 2.5), InsertionBase(layouts["Active"]));
        Assert.Equal((0.0, 0.0, 0.0), InsertionBase(layouts["Other"]));

        static (double, double, double) InsertionBase(Record layout) =>
            (layout.Number(12), layout.Number(22), layout.Number(32));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WriteDrawing_OmitsInsertionBaseOfFallbackSheetWhenHeaderNamesUnreadPaperSpace(bool reverseOrder)
    {
        const ulong unreadPaper = 0x399, other = 0x5B;
        DwgBlockInfo[] sheets = reverseOrder
            ? [Block(other, "*Paper_Space", DwgSpace.Paper), Block(Sheet, "*Paper_Space", DwgSpace.Paper)]
            : [Block(Sheet, "*Paper_Space", DwgSpace.Paper), Block(other, "*Paper_Space", DwgSpace.Paper)];
        var (dxf, _) = Export(Drawing([], blocks:
            [Block(Model, "*Model_Space", DwgSpace.Model), .. sheets], layouts:
            [
                new DwgLayoutInfo { Handle = 0x300, Name = "First", BlockHeaderHandle = Sheet },
                new DwgLayoutInfo { Handle = 0x301, Name = "Second", BlockHeaderHandle = other },
            ], header: new DwgHeaderVariables
            {
                InsBase = new(1.25, -2.5, 3.75), PInsBase = new(-18.5, 7.125, 2.5),
                PLimMin = new(-4, -5), PLimMax = new(9, 10),
                Handles = new DwgHeaderHandles { ModelSpaceBlockRecord = Model, PaperSpaceBlockRecord = unreadPaper },
            }));
        Assert.Equal("-18.5,7.125,2.5", dxf.Header("$PINSBASE"));
        var layouts = dxf.Records.Where(r => r.Type == "LAYOUT").ToDictionary(r => r.Values(1).Last());
        Assert.Equal((1.25, -2.5, 3.75), InsertionBase(layouts["Model"]));
        Assert.Equal((0.0, 0.0, 0.0), InsertionBase(layouts["First"]));
        Assert.Equal((0.0, 0.0, 0.0), InsertionBase(layouts["Second"]));
        Assert.Equal((0.0, 0.0), (layouts["First"].Number(10), layouts["First"].Number(20)));
        Assert.Equal((0.0, 0.0), (layouts["Second"].Number(10), layouts["Second"].Number(20)));

        static (double, double, double) InsertionBase(Record layout) =>
            (layout.Number(12), layout.Number(22), layout.Number(32));
    }

    [Fact]
    public void WriteDrawing_KeepsFiniteInsertionBaseWhenTheComponentSumOverflows()
    {
        var (dxf, _) = Export(Drawing([], header: new DwgHeaderVariables { InsBase = new(1e308, 1e308, -1e308) }));
        Assert.NotNull(dxf.Header("$INSBASE"));
        var layout = Assert.Single(dxf.Records, r => r.Type == "LAYOUT" && r.Values(1).Last() == "Model");
        Assert.Equal((1e308, 1e308, -1e308), (layout.Number(12), layout.Number(22), layout.Number(32)));
    }

    [Theory]
    [InlineData(double.NaN, 1, 2)]
    [InlineData(1, double.PositiveInfinity, 2)]
    [InlineData(1, 2, double.NegativeInfinity)]
    public void WriteDrawing_KeepsNonFiniteInsertionBasesOutOfTheHeaderAndLayout(double x, double y, double z)
    {
        var (dxf, _) = Export(Drawing([], header: new DwgHeaderVariables { InsBase = new(x, y, z) }));
        Assert.Null(dxf.Header("$INSBASE"));
        var layout = Assert.Single(dxf.Records, r => r.Type == "LAYOUT" && r.Values(1).Last() == "Model");
        Assert.Equal((0.0, 0.0, 0.0), (layout.Number(12), layout.Number(22), layout.Number(32)));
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
    public void WriteDrawing_ReportsBlockDelimitersThatTheFileDoesNotUse()
    {
        var (dxf, result) = Export(Drawing(
            [
                Entity(0x100, 4, "BLOCK", DwgEntityKind.Block, owner: Door), Entity(0x101, 5, "ENDBLK", DwgEntityKind.EndBlk, owner: Door),
                Entity(0x102, 4, "BLOCK", DwgEntityKind.Block, owner: Door), Entity(0x103, 5, "ENDBLK", DwgEntityKind.EndBlk, owner: Door),
            ], blocks: [Block(Model, "*Model_Space", DwgSpace.Model), Block(Door, "Door", DwgSpace.BlockDefinition)]));

        AssertStructure(dxf);
        Assert.Equal([0x100UL, 0x101UL], dxf.In("BLOCKS").Where(r => r[330] == "60").Select(r => r.Handle));
        Assert.Equal(2, result.Merged);
        Assert.Equal([(0x102UL, DwgDxfSkipReason.MissingReference), (0x103UL, DwgDxfSkipReason.MissingReference)],
            result.Skipped.Select(s => (s.Handle!.Value, s.Reason)));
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
    public void WriteDrawing_SkipsReservedSuffixesAndKeepsLayerReferences()
    {
        string[] names = ["Wall_1", "Wall", "WALL", "wall_2", "Wall_4", "wall", "WALL", "Wall_2", "Wall_2_1"];
        var layers = names.Select((name, i) => new DwgLayerInfo { Handle = (ulong)(0x10 + i), Name = name }).ToArray();
        var lines = layers.Select((layer, i) => Line((ulong)(0x100 + i), i, 0, layerHandle: layer.Handle)).ToArray();

        var (dxf, _) = Export(Drawing(lines, layers: layers));

        string[] expected = ["Wall_1", "Wall", "WALL_2", "wall_2_1", "Wall_4", "wall_3", "WALL_5", "Wall_2_2", "Wall_2_1_1"];
        Assert.Equal(expected.Append("0"), dxf.Names("LAYER"));
        Assert.Equal(expected, dxf.In("ENTITIES").Where(r => r.Type == "LINE").Select(r => r[8]));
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

    [Theory]
    [InlineData(2004)]
    [InlineData(2018)]
    public void WriteDrawing_DistinguishesCurrentAppearanceFromDecoderFallbacks(int year)
    {
        DwgHeaderVariables Decode(uint color, byte weight)
        {
            var sample = new HeaderLayoutTests.HeaderSample { CeColor = color, CeColorIndex = 5, CeLWeight = weight };
            return HeaderParser.Parse(HeaderLayoutTests.BuildHeader(year, sample), year, codepage: 30, maintenanceVersion: 6);
        }

        var (rgb, _) = Export(Drawing([], header: Decode(0xC2123456, 7)));
        Assert.Null(rgb.Header("$CECOLOR"));
        Assert.Equal("25", rgb.Header("$CELWEIGHT"));

        var (reserved, _) = Export(Drawing([], header: Decode(0xC3000001, 24)));
        Assert.Equal("1", reserved.Header("$CECOLOR"));
        Assert.Null(reserved.Header("$CELWEIGHT"));

        var (unknown, _) = Export(Drawing([], header: Decode(0xFF000000, 28)));
        Assert.Null(unknown.Header("$CECOLOR"));
        Assert.Null(unknown.Header("$CELWEIGHT"));

        var (explicitSettings, _) = Export(Drawing([], header: Decode(0xC1000000, 31)));
        Assert.Equal("0", explicitSettings.Header("$CECOLOR"));
        Assert.Equal("-3", explicitSettings.Header("$CELWEIGHT"));
    }

    [Fact]
    public void WriteDrawing_OmitsNonstandardCurrentAppearanceValues()
    {
        var (dxf, _) = Export(Drawing([], header: new DwgHeaderVariables { CeColorIndex = 257, CeLWeight = 24 }));
        Assert.Null(dxf.Header("$CECOLOR"));
        Assert.Null(dxf.Header("$CELWEIGHT"));
    }

    [Theory]
    [InlineData(5, -8, 8, 0, 200, 2, 32766)]
    [InlineData(6, 12, 5, 200, 0, 32766, 2)]
    [InlineData(7, -1, 0, 201, 12, 1, 8)]
    [InlineData(5, 0, 6, 8, -1, 20, 32767)]
    public void WriteDrawing_ChecksSplineAndMeshSettingsIndependently(int spline, int segments, int surface,
        int u, int v, int tab1, int tab2)
    {
        var document = Drawing([], header: new DwgHeaderVariables
        {
            DecodedVariables = new Dictionary<string, object>
            {
                ["$SPLFRAME"] = true,
                ["$SPLINETYPE"] = (short)spline,
                ["$SPLINESEGS"] = (short)segments,
                ["$SURFTYPE"] = (short)surface,
                ["$SURFU"] = (short)u,
                ["$SURFV"] = (short)v,
                ["$SURFTAB1"] = (short)tab1,
                ["$SURFTAB2"] = (short)tab2,
            },
        });
        var (dxf, _) = Export(document);

        Assert.Equal("1", dxf.Header("$SPLFRAME"));
        Check("$SPLINETYPE", spline, spline is 5 or 6);
        Check("$SPLINESEGS", segments, segments != 0);
        Check("$SURFTYPE", surface, surface is 5 or 6 or 8);
        Check("$SURFU", u, u is >= 0 and <= 200);
        Check("$SURFV", v, v is >= 0 and <= 200);
        Check("$SURFTAB1", tab1, tab1 is >= 2 and <= 32766);
        Check("$SURFTAB2", tab2, tab2 is >= 2 and <= 32766);

        void Check(string name, int value, bool valid) =>
            Assert.Equal(valid ? value.ToString(CultureInfo.InvariantCulture) : null, dxf.Header(name));
    }

    [Theory]
    [InlineData(1, 0, 0, 0, 0, 0)]
    [InlineData(5, 8, 4, 8, 1, 1)]
    [InlineData(0, -1, -1, -1, -1, -1)]
    [InlineData(6, 9, 5, 9, 2, 65536)]
    [InlineData(4, 9, 5, 3, 1, 0)]
    public void WriteDrawing_ChecksUnitSettingsIndependently(int linear, int linearPrecision,
        int angular, int angularPrecision, int mode, int measurement)
    {
        var (dxf, _) = Export(Drawing([], header: new DwgHeaderVariables
        {
            InsUnits = DwgInsUnits.Inches,
            LUnits = (short)linear,
            LUprec = (short)linearPrecision,
            AUnits = (short)angular,
            AUprec = (short)angularPrecision,
            Measurement = measurement,
            DecodedVariables = new Dictionary<string, object> { ["$UNITMODE"] = (short)mode },
        }));

        Assert.Equal("1", dxf.Header("$INSUNITS"));
        Check("$LUNITS", linear, 1, 5);
        Check("$LUPREC", linearPrecision, 0, 8);
        Check("$AUNITS", angular, 0, 4);
        Check("$AUPREC", angularPrecision, 0, 8);
        Check("$UNITMODE", mode, 0, 1);
        Check("$MEASUREMENT", measurement, 0, 1);

        void Check(string name, int value, int min, int max) =>
            Assert.Equal(value >= min && value <= max ? value.ToString(CultureInfo.InvariantCulture) : null, dxf.Header(name));
    }

    [Theory]
    [InlineData(-1.25, null)]
    [InlineData(0, "0")]
    [InlineData(1.25, "1.25")]
    [InlineData(double.NaN, null)]
    [InlineData(double.PositiveInfinity, null)]
    public void WriteDrawing_FiltersEditingLengthsWithoutChangingSignedDefaults(double value, string? expected)
    {
        var (dxf, _) = Export(Drawing([], header: new DwgHeaderVariables
        {
            TraceWid = value,
            SketchInc = value,
            PlineWid = value,
            FilletRad = value,
            ChamferA = value,
            ChamferB = value,
            ChamferC = value,
            Thickness = -2.5,
            PdSize = -5,
        }));

        Assert.Equal(value > 0 ? expected : null, dxf.Header("$TRACEWID"));
        Assert.Equal(value > 0 ? expected : null, dxf.Header("$SKETCHINC"));
        Assert.Equal(expected, dxf.Header("$PLINEWID"));
        Assert.Equal(expected, dxf.Header("$FILLETRAD"));
        Assert.Equal(expected, dxf.Header("$CHAMFERA"));
        Assert.Equal(expected, dxf.Header("$CHAMFERB"));
        Assert.Equal(expected, dxf.Header("$CHAMFERC"));
        Assert.Equal("-2.5", dxf.Header("$THICKNESS"));
        Assert.Equal("-5", dxf.Header("$PDSIZE"));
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

    [Theory]
    [InlineData("dimensions-ac1032.dwg", 45)]
    [InlineData("ac1021/basic-entities-ac1021.dwg", 90)]
    public void WriteDrawing_RadiusJogAngleUsesRadiansInHeaderAndDegreesInStyle(string file, double degrees)
    {
        var (dxf, _) = Export(DwgDocument.Open(TestFiles.PublicDrawing(file)));
        double radians = double.Parse(dxf.Header("$DIMJOGANG")!, CultureInfo.InvariantCulture);
        Assert.Equal(degrees * Math.PI / 180, radians, 10);
        Assert.Equal(degrees, dxf.Single("DIMSTYLE").Number(50), 10);
    }

    [Theory]
    [InlineData(Math.PI / 36, 5)]
    [InlineData(Math.PI / 3, 60)]
    [InlineData(Math.PI / 2, 90)]
    [InlineData(0, null)]
    [InlineData(Math.PI / 40, null)]
    [InlineData(Math.PI, null)]
    [InlineData(double.MaxValue, null)]
    [InlineData(double.NaN, null)]
    public void WriteDrawing_OnlyWritesValidJogAngles(double radians, int? degrees)
    {
        var (dxf, _) = Export(Drawing([], header: new DwgHeaderVariables
        {
            DecodedVariables = new Dictionary<string, object> { ["$DIMJOGANG"] = radians },
        }));

        var style = dxf.Single("DIMSTYLE");
        if (degrees is int expected)
        {
            Assert.Equal(radians, double.Parse(dxf.Header("$DIMJOGANG")!, CultureInfo.InvariantCulture), 12);
            Assert.Equal(expected, style.Number(50), 10);
        }
        else
        {
            Assert.Null(dxf.Header("$DIMJOGANG"));
            Assert.False(style.Has(50));
        }
    }

    [Fact]
    public void WriteDrawing_DimensionLinetypesReferToExportedRecords()
    {
        var (dxf, _) = Export(Drawing([],
            linetypes:
            [
                new DwgLinetypeInfo { Handle = 0x51, Name = "Dash" },
                new DwgLinetypeInfo { Handle = 0x52, Name = "Dot" },
                new DwgLinetypeInfo { Handle = 0x53, Name = "ByLayer" },
                new DwgLinetypeInfo { Handle = 0x54, Name = "BYLAYER" },
            ],
            header: new DwgHeaderVariables
            {
                DecodedVariables = new Dictionary<string, object>
                {
                    ["$DIMLTYPE"] = 0x51UL,
                    ["$DIMLTEX1"] = 0x52UL,
                    ["$DIMLTEX2"] = 0x54UL, // consolidated with the first ByLayer
                },
            }));

        AssertStructure(dxf);
        var style = dxf.Single("DIMSTYLE");
        foreach (var (variable, code, name) in new[] { ("$DIMLTYPE", 345, "Dash"), ("$DIMLTEX1", 346, "Dot"), ("$DIMLTEX2", 347, "ByLayer") })
        {
            Assert.Equal(name, dxf.Header(variable));
            var record = dxf.Records.Single(r => r.Type == "LTYPE" && r[2] == name);
            Assert.Equal(record.Handle.ToString("X", CultureInfo.InvariantCulture), Assert.Single(style.Values(code)));
        }
    }

    [Fact]
    public void WriteDrawing_DoesNotInventDimensionLinetypesForMissingReferences()
    {
        var (dxf, _) = Export(Drawing([], header: new DwgHeaderVariables
        {
            DecodedVariables = new Dictionary<string, object>
            {
                ["$DIMLTYPE"] = 0UL,
                ["$DIMLTEX1"] = 0xFFFFUL,
            },
        }));

        var style = dxf.Single("DIMSTYLE");
        Assert.Null(dxf.Header("$DIMLTYPE"));
        Assert.Null(dxf.Header("$DIMLTEX1"));
        Assert.Null(dxf.Header("$DIMLTEX2"));
        Assert.False(style.Has(345));
        Assert.False(style.Has(346));
        Assert.False(style.Has(347));
    }

    [Fact]
    public void WriteDrawing_WritesDimensionReferencesFillColorAndHeaderVariables()
    {
        const ulong TextStyle = 0x16, LeaderArrow = 0x64, Arrow1 = 0x61, Arrow2 = 0x62, Arrow3 = 0x63;
        var (dxf, _) = Export(Drawing(
            [],
            blocks:
            [
                Block(LeaderArrow, "Dot", DwgSpace.BlockDefinition), Block(Arrow1, "Arrow1", DwgSpace.BlockDefinition),
                Block(Arrow2, "Arrow2", DwgSpace.BlockDefinition), Block(Arrow3, "Arrow3", DwgSpace.BlockDefinition),
            ],
            styles: [new DwgTextStyleInfo { Handle = TextStyle, Name = "DimText", FontFile = "txt", WidthFactor = 1 }],
            header: new DwgHeaderVariables
            {
                DecodedVariables = new Dictionary<string, object>
                {
                    ["$DIMTXSTY"] = TextStyle,
                    ["$DIMLDRBLK"] = LeaderArrow,
                    ["$DIMBLK"] = Arrow1,
                    ["$DIMBLK1"] = Arrow2,
                    ["$DIMBLK2"] = Arrow3,
                    ["$DIMTFILL"] = (short)2,
                    ["$DIMTFILLCLR"] = (short)3,
                    ["$CEPSNTYPE"] = (short)2,
                    ["$INTERFERECOLOR"] = (short)4,
                    ["$STYLESHEET"] = "sheet.css",
                },
                Handles = new DwgHeaderHandles { CurrentTextStyle = TextStyle },
            }));

        AssertStructure(dxf);
        Assert.Equal("DimText", dxf.Header("$DIMTXSTY"));
        Assert.Equal("Dot", dxf.Header("$DIMLDRBLK"));
        Assert.Equal("Arrow1", dxf.Header("$DIMBLK"));
        Assert.Equal("Arrow2", dxf.Header("$DIMBLK1"));
        Assert.Equal("Arrow3", dxf.Header("$DIMBLK2"));
        Assert.Equal("2", dxf.Header("$DIMTFILL"));
        Assert.Equal("3", dxf.Header("$DIMTFILLCLR"));
        Assert.Equal("2", dxf.Header("$CEPSNTYPE"));
        Assert.Equal("4", dxf.Header("$INTERFERECOLOR"));
        Assert.Equal("sheet.css", dxf.Header("$STYLESHEET"));

        var dimStyle = dxf.Single("DIMSTYLE");
        Assert.Equal("16", dimStyle[340]);
        Assert.Equal("64", dimStyle[341]);
        Assert.Equal("61", dimStyle[342]);
        Assert.Equal("62", dimStyle[343]);
        Assert.Equal("63", dimStyle[344]);
        Assert.Equal(["0", "3"], dimStyle.Values(70)); // style flags, then the text fill colour
    }

    [Fact]
    public void WriteDrawing_OmitsDamagedHeaderAngleAndUsesZeroForTableAngles()
    {
        const ulong TextStyle = 0x16;
        var dash = new DwgLinetypeDash
        {
            Length = 2, Flags = 4, ShapeCode = 1, Scale = 1, RotationRadians = 1e308,
            Style = new HandleReference(5, TextStyle, HandleReferenceKind.HardPointer),
        };
        var (dxf, result) = Export(Drawing(
            [Line(0x100, 0, 0)],
            linetypes: [new DwgLinetypeInfo { Handle = 0x15, Name = "Dash", PatternLength = 2, Dashes = [dash] }],
            styles: [new DwgTextStyleInfo { Handle = TextStyle, Name = "Slanted", FontFile = "txt", WidthFactor = 1, ObliqueAngleRadians = 1e308 }],
            header: new DwgHeaderVariables { DecodedVariables = new Dictionary<string, object> { ["$ANGBASE"] = 1e308 } }));

        AssertStructure(dxf);
        Assert.Equal(1, result.Written);
        Assert.Null(dxf.Header("$ANGBASE"));
        Assert.Equal("0", dxf.Records.Single(r => r.Type == "STYLE" && r[2] == "Slanted")[50]);
        var dashRecord = dxf.Records.Single(r => r.Type == "LTYPE" && r[2] == "Dash");
        Assert.Equal(["2"], dashRecord.Values(49));
        Assert.Equal("0", dashRecord[50]);
    }

    [Fact]
    public void WriteDrawing_WritesInsertAndMInsertWithAttributes()
    {
        const ulong Door = 0x60, InsertHandle = 0x100, AttribHandle = 0x101, EndHandle = 0x102, MInsertHandle = 0x103,
            ExtraEnd = 0x104, EmptyInsertEnd = 0x105;
        var attribute = new DwgEntity
        {
            Handle = AttribHandle,
            TypeCode = 0x02,
            TypeName = "ATTRIB",
            Kind = DwgEntityKind.Attrib,
            Geometry = [3, 4, 5, 2.5, Math.PI / 2, 0.8, Math.PI / 4, 0, 0],
            TextPlacement = new(new DwgPoint3D(3, 4, 5), null, 0, 0),
            Text = "D-101",
            Attrib = new DwgAttribData { Tag = "MARK", Flags = 5 },
            TextStyleHandle = NotesStyle.Handle,
            ColorIndex = 256,
            OwnerHandle = InsertHandle,
        };
        var insert = new DwgEntity
        {
            Handle = InsertHandle,
            SeqEndHandle = EndHandle,
            TypeCode = 0x07,
            TypeName = "INSERT",
            Kind = DwgEntityKind.Insert,
            BlockHeaderHandle = Door,
            ColorIndex = 256,
            Insert = new DwgInsertData
            {
                InsertionPoint = new(1, 2, 3), Scale = new(2, 3, 4), Rotation = Math.PI / 2, Extrusion = new(0, 0, 1),
                HasAttributes = true,
            },
        };
        var minsert = new DwgEntity
        {
            Handle = MInsertHandle,
            SeqEndHandle = EmptyInsertEnd,
            TypeCode = 0x08,
            TypeName = "MINSERT",
            Kind = DwgEntityKind.Insert,
            BlockHeaderHandle = Door,
            ColorIndex = 256,
            Insert = new DwgInsertData
            {
                InsertionPoint = new(5, 6, 0), Scale = new(1, 1, 1), Rotation = 0, Extrusion = new(0, 0, 1),
                HasAttributes = false, ColumnCount = 3, RowCount = 2, ColumnSpacing = 10, RowSpacing = 20,
            },
        };
        var (dxf, result) = Export(Drawing(
            [insert, attribute, minsert, Entity(EndHandle, 6, "SEQEND", DwgEntityKind.SeqEnd, owner: InsertHandle),
                Entity(ExtraEnd, 6, "SEQEND", DwgEntityKind.SeqEnd, owner: InsertHandle),
                Entity(EmptyInsertEnd, 6, "SEQEND", DwgEntityKind.SeqEnd, owner: MInsertHandle)],
            blocks:
            [
                Block(Model, "*Model_Space", DwgSpace.Model, InsertHandle, AttribHandle, MInsertHandle),
                Block(Door, "Door", DwgSpace.BlockDefinition),
            ],
            styles: [NotesStyle]));

        AssertStructure(dxf);
        Assert.Equal(3, result.Written);
        Assert.Equal(1, result.Merged);
        Assert.Equal([ExtraEnd, EmptyInsertEnd], result.Skipped.Select(s => s.Handle));
        var records = dxf.In("ENTITIES").ToList();
        var insertRecord = records.Single(r => r.Type == "INSERT" && r.Handle == InsertHandle);
        Assert.Equal(["AcDbEntity", "AcDbBlockReference"], insertRecord.Values(100));
        Assert.Equal("1", insertRecord[66]);
        Assert.Equal("Door", insertRecord[2]);
        Assert.Equal((1, 2, 3), (insertRecord.Number(10), insertRecord.Number(20), insertRecord.Number(30)));
        Assert.Equal((2, 3, 4), (insertRecord.Number(41), insertRecord.Number(42), insertRecord.Number(43)));
        Assert.Equal(90, insertRecord.Number(50));

        var attribRecord = records.Single(r => r.Type == "ATTRIB");
        Assert.Equal(["AcDbEntity", "AcDbText", "AcDbAttribute"], attribRecord.Values(100));
        Assert.Equal(InsertHandle.ToString("X", CultureInfo.InvariantCulture), attribRecord[330]);
        Assert.Equal("D-101", attribRecord[1]);
        Assert.Equal("MARK", attribRecord[2]);
        Assert.Equal("Notes", attribRecord[7]);
        Assert.Equal("5", attribRecord[70]);
        Assert.Equal((3, 4, 5), (attribRecord.Number(10), attribRecord.Number(20), attribRecord.Number(30)));
        Assert.Equal(2.5, attribRecord.Number(40));
        Assert.Equal(90, attribRecord.Number(50));
        Assert.Equal(0.8, attribRecord.Number(41));
        Assert.Equal(45, attribRecord.Number(51));

        var seqEnd = records.Single(r => r.Type == "SEQEND");
        Assert.Equal(InsertHandle.ToString("X", CultureInfo.InvariantCulture), seqEnd[330]);

        var minsertRecord = records.Single(r => r.Type == "INSERT" && r.Handle == MInsertHandle);
        Assert.Equal(["AcDbEntity", "AcDbMInsertBlock"], minsertRecord.Values(100));
        Assert.Equal("Door", minsertRecord[2]);
        Assert.Equal(("3", "2", "10", "20"), (minsertRecord[70], minsertRecord[71], minsertRecord[44], minsertRecord[45]));
        Assert.Equal((5, 6, 0), (minsertRecord.Number(10), minsertRecord.Number(20), minsertRecord.Number(30)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Write_DoesNotIndexVerticesOfAnUnsupportedMesh(bool withPolyline)
    {
        const int count = 100_000;
        const ulong meshHandle = 0x200;
        var line = Line(0x100, 1, 2);
        var vertices = Enumerable.Range(0, count).Select(i => new DwgEntity
        {
            Handle = meshHandle + (ulong)i + 1, TypeCode = 0x0C, TypeName = "VERTEX_MESH",
            Kind = DwgEntityKind.Vertex, OwnerHandle = meshHandle, IsModelSpace = false,
        }).ToArray();
        var mesh = new DwgEntity
        {
            Handle = meshHandle, TypeCode = 0x1E, TypeName = "POLYLINE_MESH", Kind = DwgEntityKind.PolygonMesh,
            AssembledChildHandles = [.. vertices.Select(v => v.Handle)],
        };
        DwgEntity[] supported = withPolyline
            ? [line, new DwgEntity
            {
                Handle = 0x110, TypeCode = 0x10, TypeName = "POLYLINE_3D", Kind = DwgEntityKind.Polyline3d,
                Geometry = [0, 1, 0, 0, 2, 0, 0], AssembledChildHandles = [0x111, 0x112],
            }, new DwgEntity
            {
                Handle = 0x111, TypeCode = 0x0B, TypeName = "VERTEX_3D", Kind = DwgEntityKind.Vertex,
                OwnerHandle = 0x110, Transparency = 0x02000080,
            }]
            : [line];
        var control = Drawing(supported);
        var document = Drawing([.. supported, mesh, .. vertices]);
        DwgDxfExporter.Write(control, Stream.Null);
        DwgDxfExporter.Write(document, Stream.Null);

        using var controlOutput = new MemoryStream();
        using var output = new MemoryStream();
        long before = GC.GetAllocatedBytesForCurrentThread();
        DwgDxfExporter.Write(control, controlOutput);
        long controlBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        before = GC.GetAllocatedBytesForCurrentThread();
        var result = DwgDxfExporter.Write(document, output);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(withPolyline ? 2 : 1, result.Written);
        Assert.Equal(1, result.UnsupportedByKind[DwgEntityKind.PolygonMesh]);
        controlOutput.Position = output.Position = 0;
        var expected = DxfReader.Read(controlOutput).Entities;
        var actual = DxfReader.Read(output).Entities;
        var writtenLine = Assert.Single(actual, e => e.Type == "LINE");
        Assert.Equal((expected[0].Point(), expected[0].Point(11)), (writtenLine.Point(), writtenLine.Point(11)));
        Assert.Equal(expected.Select(e => e.Type), actual.Select(e => e.Type));
        if (withPolyline)
        {
            var polyline = Assert.Single(actual, e => e.Type == "POLYLINE");
            Assert.Equal(["33554560", null], polyline.Children.Select(e => e.Values(440).SingleOrDefault()));
            Assert.Equal(1, result.UnsupportedByKind[DwgEntityKind.Vertex]);
        }
        Assert.True(bytes - controlBytes < 256 * 1024, $"Partial DXF allocated {bytes} bytes versus {controlBytes} without the mesh.");
    }

    [Fact]
    public void WriteDrawing_DoesNotAllocateEntityTextTwice()
    {
        const int count = 10_000;
        var document = Drawing(Enumerable.Range(0, count).Select(i => new DwgEntity
        {
            Handle = (ulong)i + 0x100, TypeCode = 0x13, TypeName = "LINE", Kind = DwgEntityKind.Line,
            Geometry = [i * 0.125 + 0.012345678901, i * 0.03125 + 2.515625, 1,
                i * 0.125 + 1.51234, i * 0.03125 + 4, 1],
            ColorIndex = 256, IsModelSpace = true,
        }).ToArray());
        DwgDxfExporter.WriteDrawing(document, Stream.Null); // Warm the write path before measuring.

        long before = GC.GetAllocatedBytesForCurrentThread();
        var result = DwgDxfExporter.WriteDrawing(document, Stream.Null);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(count, result.Written);
        Assert.Empty(result.Skipped);
        // The actual output pass still buffers one entity at a time; permit headroom
        // above that pass and drawing bookkeeping, but not a second full set of strings.
        int limit = (Environment.Is64BitProcess ? 32 : 25) * 1024 * 1024;
        Assert.True(allocated < limit, $"Full DXF export allocated {allocated} bytes (limit {limit}).");
    }

    [Fact]
    public void WriteDrawing_ValidationPassKeepsNestedCapturesAndRejectsLateNonFiniteNumbers()
    {
        var valid = Reference(0x100, 2);
        var invalid = Reference(0x110, double.NaN);
        var (dxf, result) = Export(Drawing(
            [valid, Attribute(0x101, valid.Handle), Entity(0x102, 6, "SEQEND", DwgEntityKind.SeqEnd, owner: valid.Handle),
                invalid, Attribute(0x111, invalid.Handle), Entity(0x112, 6, "SEQEND", DwgEntityKind.SeqEnd, owner: invalid.Handle),
                Line(0x120, 5, 6)],
            blocks: [Block(Model, "*Model_Space", DwgSpace.Model, 0x100, 0x110, 0x120),
                Block(Door, "Door", DwgSpace.BlockDefinition)]));

        AssertStructure(dxf);
        Assert.Equal(3, result.Written);
        Assert.Equal(1, result.Merged);
        Assert.Equal([(0x110UL, DwgDxfSkipReason.InvalidData), (0x111UL, DwgDxfSkipReason.MissingReference),
            (0x112UL, DwgDxfSkipReason.MissingReference)], result.Skipped.Select(s => (s.Handle!.Value, s.Reason)));
        var records = dxf.In("ENTITIES").ToList();
        Assert.Equal(0x100UL, Assert.Single(records, r => r.Type == "INSERT").Handle);
        var attribute = Assert.Single(records, r => r.Type == "ATTRIB");
        Assert.Equal(0x101UL, attribute.Handle);
        Assert.Equal("D-101", attribute[1]);
        Assert.Equal("100", attribute[330]);
        Assert.Equal("100", Assert.Single(records, r => r.Type == "SEQEND")[330]);
        Assert.Equal(0x120UL, Assert.Single(records, r => r.Type == "LINE").Handle);

        static DwgEntity Reference(ulong handle, double scale) => new()
        {
            Handle = handle, TypeCode = 7, TypeName = "INSERT", Kind = DwgEntityKind.Insert,
            BlockHeaderHandle = Door, SeqEndHandle = handle + 2, ColorIndex = 256,
            Insert = new() { InsertionPoint = new(1, 2, 3), Scale = new(1, scale, 1), Rotation = 0,
                Extrusion = new(0, 0, 1), HasAttributes = true },
        };

        static DwgEntity Attribute(ulong handle, ulong owner) => new()
        {
            Handle = handle, TypeCode = 2, TypeName = "ATTRIB", Kind = DwgEntityKind.Attrib,
            Geometry = [3, 4, 5, 2.5, 0, 1, 0, 0, 0],
            TextPlacement = new(new DwgPoint3D(3, 4, 5), null, 0, 0),
            Text = "D-101", Attrib = new() { Tag = "MARK" }, ColorIndex = 256, OwnerHandle = owner,
        };
    }

    [Theory]
    [InlineData(false, 0, 2, 3)]
    [InlineData(false, 2, 0, 3)]
    [InlineData(false, 2, 3, -0.0)]
    [InlineData(true, 0, 2, 3)]
    [InlineData(true, 2, 0, 3)]
    [InlineData(true, 2, 3, -0.0)]
    public void WriteDrawing_SkipsZeroScaleBlockReferencesWithoutWritingTheirAttributes(bool array, double x, double y, double z)
    {
        const ulong invalidHandle = 0x120, validHandle = 0x130, attributeHandle = 0x121, endHandle = 0x122;
        DwgEntity Reference(ulong handle, DwgPoint3D scale, bool hasAttributes) => new()
        {
            Handle = handle, TypeCode = array ? (ushort)8 : (ushort)7, TypeName = array ? "MINSERT" : "INSERT",
            Kind = DwgEntityKind.Insert, BlockHeaderHandle = Door, OwnerHandle = Model, ColorIndex = 256,
            SeqEndHandle = hasAttributes ? endHandle : null,
            Insert = new()
            {
                InsertionPoint = new(1, 2, 3), Scale = scale, Rotation = 0, Extrusion = new(0, 0, 1),
                HasAttributes = hasAttributes, RowCount = array ? 2 : 1, ColumnCount = array ? 3 : 1,
                RowSpacing = 10, ColumnSpacing = 20,
            },
        };
        var attribute = new DwgEntity
        {
            Handle = attributeHandle, TypeCode = 2, TypeName = "ATTRIB", Kind = DwgEntityKind.Attrib,
            Geometry = [3, 4, 5, 2.5, 0, 1, 0, 0, 0],
            TextPlacement = new(new DwgPoint3D(3, 4, 5), null, 0, 0), Text = "Tag",
            Attrib = new() { Tag = "MARK" }, ColorIndex = 256, OwnerHandle = invalidHandle,
        };
        var (dxf, result) = Export(Drawing(
            [Reference(invalidHandle, new(x, y, z), true), attribute,
                Entity(endHandle, 6, "SEQEND", DwgEntityKind.SeqEnd, owner: invalidHandle),
                Reference(validHandle, new(-2, 0.125, 3), false)],
            blocks: [Block(Model, "*Model_Space", DwgSpace.Model, invalidHandle, validHandle),
                Block(Door, "Door", DwgSpace.BlockDefinition)]));
        Assert.Equal(1, result.Written);
        Assert.Equal([(invalidHandle, DwgDxfSkipReason.InvalidData), (attributeHandle, DwgDxfSkipReason.MissingReference),
            (endHandle, DwgDxfSkipReason.MissingReference)], result.Skipped.Select(s => (s.Handle!.Value, s.Reason)));
        var insert = dxf.Single("INSERT");
        Assert.Equal(validHandle, insert.Handle);
        Assert.Equal((-2, 0.125, 3), (insert.Number(41), insert.Number(42), insert.Number(43)));
        Assert.DoesNotContain(dxf.Records, r => r.Type is "ATTRIB" or "SEQEND");
        AssertStructure(dxf);
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(2, 0)]
    [InlineData(-1, 2)]
    [InlineData(2, -1)]
    public void WriteDrawing_SkipsNonpositiveBlockArrayCountsWithoutWritingAttributes(int columns, int rows)
    {
        const ulong invalid = 0x120, valid = 0x130, attribute = 0x121, end = 0x122;
        DwgEntity Array(ulong handle, int cols, int rowCount, bool hasAttributes) => new()
        {
            Handle = handle, TypeCode = 8, TypeName = "MINSERT", Kind = DwgEntityKind.Insert,
            BlockHeaderHandle = Door, OwnerHandle = Model, ColorIndex = 256,
            SeqEndHandle = hasAttributes ? end : null,
            Insert = new()
            {
                InsertionPoint = new(1, 2, 3), Scale = new(-2, 0.125, 3), Rotation = 0, Extrusion = new(0, 0, 1),
                HasAttributes = hasAttributes, ColumnCount = cols, RowCount = rowCount,
                ColumnSpacing = -20, RowSpacing = 10,
            },
        };
        var tag = new DwgEntity
        {
            Handle = attribute, TypeCode = 2, TypeName = "ATTRIB", Kind = DwgEntityKind.Attrib,
            Geometry = [3, 4, 5, 2.5, 0, 1, 0, 0, 0],
            TextPlacement = new(new DwgPoint3D(3, 4, 5), null, 0, 0), Text = "Tag",
            Attrib = new() { Tag = "MARK" }, ColorIndex = 256, OwnerHandle = invalid,
        };
        var (dxf, result) = Export(Drawing(
            [Array(invalid, columns, rows, true), tag,
                Entity(end, 6, "SEQEND", DwgEntityKind.SeqEnd, owner: invalid),
                Array(valid, 1, 3, false)],
            blocks: [Block(Model, "*Model_Space", DwgSpace.Model, invalid, valid),
                Block(Door, "Door", DwgSpace.BlockDefinition)]));

        Assert.Equal(1, result.Written);
        Assert.Equal([(invalid, DwgDxfSkipReason.InvalidData), (attribute, DwgDxfSkipReason.MissingReference),
            (end, DwgDxfSkipReason.MissingReference)], result.Skipped.Select(s => (s.Handle!.Value, s.Reason)));
        Assert.Contains("outside 1 through 32767", result.Skipped[0].Detail, StringComparison.Ordinal);
        var insert = dxf.Single("INSERT");
        Assert.Equal(valid, insert.Handle);
        Assert.Equal((1.0, 3.0, -20.0, 10.0), (insert.Number(70), insert.Number(71), insert.Number(44), insert.Number(45)));
        Assert.DoesNotContain(dxf.Records, r => r.Type is "ATTRIB" or "SEQEND");
        AssertStructure(dxf);
    }

    [Theory]
    [InlineData(0, 2, true)]
    [InlineData(2, 0, true)]
    [InlineData(2, 3, false)]
    public void WriteDrawing_DoesNotTreatInvalidBlockArrayAsCycle(int columns, int rows, bool invalid)
    {
        const ulong blockA = 0x61, blockB = 0x62, intoB = 0x110, intoA = 0x120, line = 0x130;
        DwgEntity Reference(ulong handle, ulong target, ulong owner, bool array) => new()
        {
            Handle = handle, TypeCode = array ? (ushort)8 : (ushort)7, TypeName = array ? "MINSERT" : "INSERT",
            Kind = DwgEntityKind.Insert, BlockHeaderHandle = target, OwnerHandle = owner, ColorIndex = 256,
            Insert = new()
            {
                InsertionPoint = new(1, 2, 3), Scale = new(1, 1, 1), Rotation = 0, Extrusion = new(0, 0, 1),
                HasAttributes = false, ColumnCount = array ? columns : 1, RowCount = array ? rows : 1,
                ColumnSpacing = 20, RowSpacing = 10,
            },
        };
        var (dxf, result) = Export(Drawing(
            [Reference(intoB, blockB, blockA, true), Reference(intoA, blockA, blockB, false),
                Line(line, 7, 8, owner: blockA)],
            blocks: [Block(Model, "*Model_Space", DwgSpace.Model),
                Block(blockA, "A", DwgSpace.BlockDefinition, intoB, line),
                Block(blockB, "B", DwgSpace.BlockDefinition, intoA)]));

        AssertStructure(dxf);
        Assert.Equal(2, result.Written);
        var skipped = Assert.Single(result.Skipped);
        Assert.Equal(invalid ? intoB : intoA, skipped.Handle);
        Assert.Equal(DwgDxfSkipReason.InvalidData, skipped.Reason);
        var insert = dxf.Single("INSERT");
        Assert.Equal(invalid ? intoA : intoB, insert.Handle);
        Assert.Equal(invalid ? "A" : "B", insert[2]);
        Assert.Equal(line, dxf.Single("LINE").Handle);
    }

    [Theory]
    [InlineData(65535, 2, true)]
    [InlineData(2, 65535, true)]
    [InlineData(32768, 1, true)]
    [InlineData(1, 32768, true)]
    [InlineData(32767, 1, false)]
    [InlineData(1, 32767, false)]
    [InlineData(2, 3, false)]
    public void WriteDrawing_PackedArrayCountsDoNotCreateFalseCycles(int columns, int rows, bool invalid)
    {
        var array = BlockReferenceRecordTests.DecodeArrayCounts((ushort)columns, (ushort)rows);
        var data = Assert.IsType<DwgInsertData>(array.Insert);
        Assert.Equal((columns, rows), (data.ColumnCount, data.RowCount));
        ulong blockA = array.OwnerHandle!.Value, blockB = array.BlockHeaderHandle!.Value;
        const ulong reverse = 0x120, line = 0x130;
        var back = new DwgEntity
        {
            Handle = reverse, TypeCode = 7, TypeName = "INSERT", Kind = DwgEntityKind.Insert,
            OwnerHandle = blockB, BlockHeaderHandle = blockA, ColorIndex = 256,
            Insert = new()
            {
                InsertionPoint = new(0, 0, 0), Scale = new(1, 1, 1), Rotation = 0,
                Extrusion = new(0, 0, 1), HasAttributes = false,
            },
        };
        var (dxf, result) = Export(Drawing(
            [array, back, Line(line, 7, 8, owner: blockA)],
            blocks: [Block(Model, "*Model_Space", DwgSpace.Model),
                Block(blockA, "A", DwgSpace.BlockDefinition, array.Handle, line),
                Block(blockB, "B", DwgSpace.BlockDefinition, reverse)],
            layers: [new DwgLayerInfo { Handle = array.LayerHandle!.Value, Name = "ArrayLayer" }]));

        AssertStructure(dxf);
        Assert.Equal(2, result.Written);
        var skipped = Assert.Single(result.Skipped);
        Assert.Equal(invalid ? array.Handle : reverse, skipped.Handle);
        Assert.Equal(DwgDxfSkipReason.InvalidData, skipped.Reason);
        var insert = dxf.Single("INSERT");
        Assert.Equal(invalid ? reverse : array.Handle, insert.Handle);
        Assert.Equal(invalid ? "A" : "B", insert[2]);
        if (invalid)
        {
            Assert.Contains("outside 1 through 32767", skipped.Detail, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(((double)columns, (double)rows), (insert.Number(70), insert.Number(71)));
        }
        Assert.Equal(line, dxf.Single("LINE").Handle);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WriteDrawing_DoesNotTreatZeroScaleReferenceAsCycle(bool zeroScale)
    {
        const ulong first = 0x100, second = 0x101, blockA = 0x61, blockB = 0x62;
        const ulong intoB = 0x110, intoA = 0x120, lineInA = 0x130;
        DwgEntity Reference(ulong handle, ulong block, ulong owner, DwgPoint3D scale) => new()
        {
            Handle = handle, TypeCode = 7, TypeName = "INSERT", Kind = DwgEntityKind.Insert,
            BlockHeaderHandle = block, OwnerHandle = owner, ColorIndex = 256,
            Insert = new()
            {
                InsertionPoint = new(1, 2, 3), Scale = scale, Rotation = 0, Extrusion = new(0, 0, 1), HasAttributes = false,
            },
        };
        var (dxf, result) = Export(Drawing(
            [
                Reference(first, blockA, Model, new(1, 1, 1)),
                Reference(second, blockB, Model, new(1, 1, 1)),
                Reference(intoB, blockB, blockA, zeroScale ? new(0, 2, 3) : new(2, 3, 4)),
                Reference(intoA, blockA, blockB, new(-1, 1, 1)),
                Line(lineInA, 7, 8, owner: blockA),
            ],
            blocks:
            [
                Block(Model, "*Model_Space", DwgSpace.Model, first, second),
                Block(blockA, "A", DwgSpace.BlockDefinition, intoB, lineInA),
                Block(blockB, "B", DwgSpace.BlockDefinition, intoA),
            ]));

        AssertStructure(dxf);
        Assert.Equal(4, result.Written);
        Assert.Equal([(zeroScale ? intoB : intoA, DwgDxfSkipReason.InvalidData)],
            result.Skipped.Select(s => (s.Handle!.Value, s.Reason)));
        Assert.Equal([first, second, zeroScale ? intoA : intoB],
            dxf.Records.Where(r => r.Type == "INSERT").Select(r => r.Handle).Order());
        Assert.Equal(zeroScale ? "A" : "B", dxf.Records.Single(r => r.Type == "INSERT" && r.Handle == (zeroScale ? intoA : intoB))[2]);
        Assert.Equal(lineInA, dxf.Single("LINE").Handle);
    }

    [Fact]
    public void WriteDrawing_WritesTheTextStyleOfTextAndMText()
    {
        var (dxf, _) = Export(Drawing(
            [Text(0x100, "a", NotesStyle.Handle), MText(0x101, "b", NotesStyle.Handle)], styles: [NotesStyle]));

        Assert.Equal("Notes", dxf.Single("TEXT")[7]);
        Assert.Equal("Notes", dxf.Single("MTEXT")[7]);
    }

    [Theory]
    [InlineData(@"\U+00B0", "°")]
    [InlineData(@"\U+D83D\U+DE42", "🙂")]
    public void WriteDrawing_DecodesMTextUnicodeWithoutChangingFormattingOrLiteralBackslashes(string escape, string character)
    {
        var escaped = MText(0x100, @"{\L10" + escape + @"\l}\P10\\U+00B0");
        var literal = MText(0x101, @"{\L10" + character + @"\l}\P10\\U+00B0");
        Assert.Equal("10" + character + Environment.NewLine + @"10\U+00B0", escaped.PlainText!.ReplaceLineEndings());

        var drawing = Drawing([escaped, literal]);
        var (dxf, result) = Export(drawing);
        DxfRoundTripTests.Compare(drawing);

        Assert.Empty(result.Skipped);
        Assert.Equal([literal.Text, literal.Text], dxf.Records.Where(r => r.Type == "MTEXT").Select(r => r[1]));
    }

    [Theory]
    [InlineData(@"10\U+005CP", @"10\P")]
    [InlineData(@"10\U+0025%d", "10%%d")]
    public void WriteDrawing_DoesNotCreateMTextFormattingFromUnicodeEscapes(string text, string plainText)
    {
        var label = MText(0x100, text);
        Assert.Equal(plainText, label.PlainText);

        var (dxf, result) = Export(Drawing([label]));

        Assert.DoesNotContain(dxf.Records, r => r.Type == "MTEXT");
        Assert.Equal(DwgDxfSkipReason.UnsupportedVariant, Assert.Single(result.Skipped).Reason);
    }

    [Fact]
    public void WriteDrawing_DecodesTextEscapesWithoutIntroducingDxfTokens()
    {
        var document = Drawing([Text(0x100, @"10\U+00B0", NotesStyle.Handle), Text(0x101, "10°"),
            Text(0x102, @"\U+0025%d"), Text(0x103, "%%d")], styles: [NotesStyle]);
        var (dxf, result) = Export(document);
        DxfRoundTripTests.Compare(document);
        Assert.Equal(3, result.Written);
        var skipped = Assert.Single(result.Skipped);
        Assert.Equal((0x102UL, DwgDxfSkipReason.InvalidData), (skipped.Handle, skipped.Reason));
        Assert.Equal(["10°", "10°", "%%d"], dxf.Records.Where(r => r.Type == "TEXT").Select(r => r[1]));
        Assert.Equal("Notes", dxf.Records.Single(r => r.Handle == 0x100)[7]);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    public void WriteDrawing_RequiresMeasurablePlanarAndWorldSpanForFittedText(int justification)
    {
        var (dxf, result) = Export(Drawing([
            Label(0x100, new(0, 0, 0)), Label(0x101, new(0, 0, 8)), Label(0x102, new(8, 0, 1e200)),
            Label(0x103, new(8, 0, 0)),
        ], styles: [NotesStyle]));
        Assert.Equal(1, result.Written);
        Assert.Equal([0x100UL, 0x101UL, 0x102UL], result.Skipped.Select(skip => skip.Handle));
        Assert.All(result.Skipped, skip => Assert.Equal(DwgDxfSkipReason.InvalidData, skip.Reason));
        var text = dxf.Single("TEXT");
        Assert.Equal(0x103UL, text.Handle);
        Assert.Equal("Notes", text[7]);
        Assert.Equal(justification, text.Number(72));
        Assert.Equal((8, 0, 0), (text.Number(11) - text.Number(10), text.Number(21) - text.Number(20), text.Number(31) - text.Number(30)));

        DwgEntity Label(ulong handle, DwgPoint3D end) => new()
        {
            Handle = handle, TypeCode = 1, TypeName = "TEXT", Kind = DwgEntityKind.Text,
            Geometry = [0, 0, 0, 2.5, 0, 1, 0, justification, 0], TextPlacement = new(default, end, 0, 0),
            Text = "Fitted", TextStyleHandle = NotesStyle.Handle,
        };
    }

    [Theory]
    [InlineData(DwgEntityKind.Attrib)]
    [InlineData(DwgEntityKind.AttDef)]
    public void WriteDrawing_ChecksAttributeTextAndPlacementLikeText(DwgEntityKind kind)
    {
        const ulong insertHandle = 0x100;
        const int fit = 5, right = 2;
        bool isAttrib = kind == DwgEntityKind.Attrib;
        string type = isAttrib ? "ATTRIB" : "ATTDEF";
        DwgEntity[] entities =
        [
            Insert(insertHandle, Door, owner: Model),
            Attribute(0x101, @"10\U+00B0"), Attribute(0x102, "10°"), Attribute(0x103, @"\U+0025%d"), Attribute(0x104, "%%d"),
            Attribute(0x105, "Fitted", fit, new(0, 0, 0)), Attribute(0x106, "Fitted", fit, new(8, 0, 0)),
            Attribute(0x107, "", fit, new(0, 0, 0)), Attribute(0x108, ""), Attribute(0x109, "a^b", right, new(4, 0, 0)),
        ];
        var (dxf, result) = Export(Drawing(entities, blocks:
            [Block(Model, "*Model_Space", DwgSpace.Model), Block(Door, "Door", DwgSpace.BlockDefinition)], styles: [NotesStyle]));

        AssertStructure(dxf);
        Assert.Equal([(0x103UL, type, DwgDxfSkipReason.InvalidData), (0x105UL, type, DwgDxfSkipReason.InvalidData)],
            result.Skipped.Select(s => (s.Handle!.Value, s.TypeName, s.Reason)));
        var records = dxf.Records.Where(r => r.Type == type).ToDictionary(r => r.Handle);
        Assert.Equal(["10°", "10°", "%%d", "Fitted", "", "", "a^ b"], records.Values.Select(r => r[1]));
        Assert.All(records.Values, r =>
        {
            Assert.Equal("MARK", r[2]);
            Assert.Equal(isAttrib ? [] : ["Enter value"], r.Values(3));
            Assert.Equal(["AcDbEntity", "AcDbText", isAttrib ? "AcDbAttribute" : "AcDbAttributeDefinition"], r.Values(100));
            Assert.Equal("Notes", r[7]);
            Assert.Equal("0", r[74]);
            Assert.False(r.Has(73));
        });
        Assert.Equal(("5", 8.0), (records[0x106][72], records[0x106].Number(11) - records[0x106].Number(10)));
        Assert.Equal(("2", 4.0), (records[0x109][72], records[0x109].Number(11)));
        Assert.False(records[0x108].Has(11));

        DwgEntity Attribute(ulong handle, string text, int justification = 0, DwgPoint3D? alignment = null) => new()
        {
            Handle = handle, TypeCode = (ushort)(isAttrib ? 2 : 3), TypeName = type, Kind = kind, ColorIndex = 256,
            OwnerHandle = isAttrib ? insertHandle : Door, IsModelSpace = false,
            Geometry = [0, 0, 0, 2.5, 0, 1, 0, justification, 0], TextPlacement = new(default, alignment, 0, 0),
            Text = text, TextStyleHandle = NotesStyle.Handle,
            Attrib = new() { Tag = "MARK", Prompt = isAttrib ? null : "Enter value", Flags = 0 },
        };
    }

    [Theory]
    [InlineData(true, @"10\\U+00B0\PLabel", @"10\U+00B0 Label")]
    [InlineData(true, @"10\U+00B0\PLabel", "10° Label")]
    [InlineData(true, @"10°\PLabel", "10° Label")]
    [InlineData(true, "10%{%}dRoom", "10%%%%%%dRoom")] // %%% is one percent sign
    [InlineData(true, "100%{%}%", "100%%%%%%%%%")]
    [InlineData(true, @"10\U+0025\U+0025", "10%%%%%%")]
    [InlineData(true, @"10\U+0025\U+0025q", "10%%%%%%q")]
    [InlineData(true, "10%%d", "10°")]
    [InlineData(true, "10%", "10%")]
    [InlineData(false, @"10\U+00B0 Label", "10° Label")]
    public void WriteDrawing_DoesNotDecodeFlattenedAttributeTextAgain(bool multiline, string value, string expected)
    {
        var entity = MultilineAttributeTests.DecodeAttDef(value, multiline);
        Assert.Equal(expected.Replace("%%%", "%", StringComparison.Ordinal), entity.PlainText!.ReplaceLineEndings(" "));
        var drawing = Drawing([entity], blocks:
            [Block(entity.OwnerHandle!.Value, "Label", DwgSpace.BlockDefinition, entity.Handle)]);
        var (dxf, result) = Export(drawing);
        DxfRoundTripTests.Compare(drawing);

        Assert.Empty(result.Skipped);
        Assert.Equal(expected, dxf.Single("ATTDEF")[1]);
    }

    [Fact]
    public void WriteDrawing_WritesAttDefWithPromptTagAndAngle()
    {
        const ulong Door = 0x60, AttDefHandle = 0x101;
        var attDef = new DwgEntity
        {
            Handle = AttDefHandle,
            TypeCode = 0x03,
            TypeName = "ATTDEF",
            Kind = DwgEntityKind.AttDef,
            Geometry = [1, 2, 3, 2.5, Math.PI / 6, 1, Math.PI / 4, 0, 0],
            TextPlacement = new(new DwgPoint3D(1, 2, 3), null, 0, 0),
            Text = "default value",
            Attrib = new DwgAttribData { Tag = "LEVEL^ZONE", Prompt = "Enter value^", Flags = 4 },
            TextStyleHandle = NotesStyle.Handle,
            ColorIndex = 256,
            OwnerHandle = Door,
            IsModelSpace = false,
        };
        var (dxf, result) = Export(Drawing(
            [attDef],
            blocks:
            [
                Block(Model, "*Model_Space", DwgSpace.Model), Block(Paper, "*Paper_Space", DwgSpace.Paper),
                Block(Door, "Door", DwgSpace.BlockDefinition, AttDefHandle),
            ],
            styles: [NotesStyle]));

        AssertStructure(dxf);
        Assert.Equal(1, result.Written);
        Assert.Empty(result.Skipped);
        var record = dxf.In("BLOCKS").Single(r => r.Type == "ATTDEF");
        Assert.Equal("Notes", record[7]);
        Assert.Equal(["AcDbEntity", "AcDbText", "AcDbAttributeDefinition"], record.Values(100));
        Assert.Equal("default value", record[1]);
        Assert.Equal("LEVEL^ ZONE", record[2]);
        Assert.Equal("Enter value^ ", record[3]);
        Assert.Equal("4", record[70]);
        Assert.Equal((1, 2, 3), (record.Number(10), record.Number(20), record.Number(30)));
        Assert.Equal(2.5, record.Number(40));
        Assert.Equal(30, record.Number(50), 9);
        Assert.Equal(45, record.Number(51), 9);
        Assert.Equal("0", record[74]);
    }

    [Fact]
    public void WriteDrawing_WritesLeaderPathPointsAndAnnotation()
    {
        const ulong TextHandle = 0x110, LeaderHandle = 0x120;
        var text = new DwgEntity
        {
            Handle = TextHandle, TypeCode = 1, TypeName = "TEXT", Kind = DwgEntityKind.Text,
            Geometry = [8, 5, 0, 2.5, 0, 1, 0, 0, 0],
            TextPlacement = new(new DwgPoint3D(8, 5, 0), null, 0, 0), Text = "note", ColorIndex = 256,
        };
        var leader = new DwgEntity
        {
            Handle = LeaderHandle, TypeCode = 0x2D, TypeName = "LEADER", Kind = DwgEntityKind.Leader, ColorIndex = 256,
            Leader = new DwgLeaderData
            {
                Points = [new(0, 0, 0), new(5, 5, 0), new(10, 5, 0)],
                PathType = 1, AnnotationType = 0, AnnotationHandle = TextHandle, HasArrowhead = true,
                IsHookLineOnXDirection = true, TextBoxHeight = 2.5, TextBoxWidth = 4,
                XDirection = new(1, 0, 0), Extrusion = new(0, 0, 1), BlockOffset = new(0, 0, 0),
                AnnotationOffset = new(2, 3, 0),
            },
        };
        var (dxf, result) = Export(Drawing(
            [text, leader],
            blocks: [Block(Model, "*Model_Space", DwgSpace.Model, TextHandle, LeaderHandle)]));

        AssertStructure(dxf);
        Assert.Equal(2, result.Written);
        Assert.Empty(result.Skipped);
        var record = dxf.Single("LEADER");
        Assert.Equal(["AcDbEntity", "AcDbLeader"], record.Values(100));
        Assert.Equal("Standard", record[3]);
        Assert.Equal(("1", "1", "0", "1"), (record[71], record[72], record[73], record[74]));
        Assert.Equal((2.5, 4), (record.Number(40), record.Number(41)));
        Assert.Equal("3", record[76]);
        Assert.Equal(["0", "5", "10"], record.Values(10));
        Assert.Equal(["0", "5", "5"], record.Values(20));
        Assert.Equal(["0", "0", "0"], record.Values(30));
        Assert.Equal("110", record[340]);
        Assert.Equal((1, 0), (record.Number(211), record.Number(221)));
        Assert.Equal((2, 3), (record.Number(213), record.Number(223)));
    }

    [Fact]
    public void WriteDrawing_WritesMultiLeaderContextAndLeaderLines()
    {
        const ulong TextStyle = 0x16, DashHandle = 0x15, ArrowHandle = 0x61, LineArrow = 0x62;
        var leader = new DwgEntity
        {
            Handle = 0x130, TypeCode = 0x77, TypeName = "MULTILEADER", Kind = DwgEntityKind.MultiLeader, ColorIndex = 256,
            MultiLeader = new DwgMultiLeaderData
            {
                Roots =
                [
                    new DwgMultiLeaderRoot
                    {
                        IsContentValid = true, ConnectionPoint = new(1, 1, 0), Direction = new(1, 0, 0), LeaderIndex = 0,
                        LandingDistance = 3,
                        Lines = [new DwgMultiLeaderLine { Points = [new(0, 0, 0), new(1, 1, 0)], LineIndex = 1 }],
                    },
                ],
                ContextScale = 2, ContentBasePoint = new(1, 2, 0), TextHeight = 3.5, ContextArrowheadSize = 2.5,
                LandingGap = 1.25, ContextLeftAttachment = 1, ContextRightAttachment = 2, ContextTextAlignment = 0,
                ContextBlockConnectionType = 1,
                Text = new DwgMultiLeaderText
                {
                    Label = "Note", Normal = new(0, 0, 1), StyleHandle = TextStyle, Location = new(10, 20, 0),
                    Direction = new(1, 0, 0), RotationRadians = 0.5, Width = 30, Height = 8, LineSpacingFactor = 1,
                    LineSpacingStyle = 1, Color = new(7, 0xC3000007, 0), Alignment = 1, FlowDirection = 1,
                    BackgroundColor = new(0, 0, 0), BackgroundScale = 1,
                },
                BasePoint = new(0, 0, 0), BaseDirection = new(1, 0, 0), BaseVertical = new(0, 1, 0),
                OverrideFlags = 0x400, LeaderType = 1, LineColor = new(7, 0xC3000007, 0), LinetypeHandle = DashHandle,
                LineWeight = 25, HasLanding = true, HasDogleg = true, LandingDistance = 4.5,
                ArrowheadHandle = ArrowHandle, ArrowheadSize = 2.5, ContentType = 2, TextStyleHandle = TextStyle,
                Arrowheads = [new() { IsDefault = true }, new() { ArrowheadHandle = LineArrow }, new() { ArrowheadHandle = 0x99 }],
                LeftAttachment = 1, RightAttachment = 2, TextAngleType = 1, TextAlignmentType = 0,
                TextColor = new(7, 0xC3000007, 0), HasTextFrame = true, BlockScale = new(1, 1, 1),
                BlockConnectionType = 1, IsAnnotative = true, TextAttachmentPoint = 1, Scale = 1.5,
            },
        };
        var (dxf, result) = Export(Drawing(
            [leader],
            blocks: [Block(Model, "*Model_Space", DwgSpace.Model, 0x130), Block(ArrowHandle, "Arrow", DwgSpace.BlockDefinition),
                Block(LineArrow, "CustomArrow", DwgSpace.BlockDefinition)],
            linetypes: [new DwgLinetypeInfo { Handle = DashHandle, Name = "Dash" }],
            styles: [new DwgTextStyleInfo { Handle = TextStyle, Name = "Standard", FontFile = "txt", WidthFactor = 1 }]));

        AssertStructure(dxf);
        Assert.Equal(1, result.Written);
        Assert.Empty(result.Skipped);
        var record = dxf.Single("MULTILEADER");
        Assert.Contains("AcDbMLeader", record.Values(100));
        Assert.Equal("CONTEXT_DATA{", record.Values(300)[0]);
        Assert.Equal(["Note", "LEADER_LINE{"], record.Values(304));
        Assert.Equal(["LEADER{"], record.Values(302));
        Assert.Equal(["}"], record.Values(301));
        Assert.Equal(["}"], record.Values(303));
        Assert.Equal(["}"], record.Values(305));
        Assert.Equal(2, record.Values(340).Count);
        Assert.Equal("16", record.Values(340)[0]);
        Assert.Equal("61", record[342]);
        Assert.Equal(["1"], record.Values(94));
        Assert.Equal(["62"], record.Values(345));
        Assert.Equal("16", record[343]);
        Assert.Equal("15", record[341]);
        Assert.Equal("1024", record.Values(90).Last());
        Assert.Equal(["1", "1"], record.Values(170));
        Assert.Equal(["1", "25"], record.Values(171));
        Assert.Equal(["3.5", "4.5"], record.Values(41));
        Assert.Equal(["0.5", "2.5"], record.Values(42));
        Assert.Equal(["1", "1", "1"], record.Values(290));
        Assert.Equal(["0", "1", "1"], record.Values(291));
        Assert.Equal(["1", "2"], record.Values(172));
        Assert.Equal(["0", "1"], record.Values(173));
        Assert.Equal(["1", "1"], record.Values(174));
        Assert.Equal(["2", "0"], record.Values(175));
        Assert.Equal("2", record[95]);
        Assert.Equal(["1", "1.5"], record.Values(45));
        Assert.Equal(["1", "1", "0", "1", "1"], record.Values(10));
        Assert.Equal(["2", "1", "0", "1", "1"], record.Values(20));
    }

    [Fact]
    public void WriteDrawing_WritesArrowheadOverridesOfLeaderLinesByTheirStoredIndex()
    {
        const ulong Overall = 0x61, First = 0x62, Second = 0x63;
        static DwgMultiLeaderLine ArrowLine(int index, uint flags, ulong arrowhead) => new()
        {
            Points = [new(0, index, 0)], LineIndex = index, OverrideFlags = flags, ArrowheadHandle = arrowhead,
        };
        var leader = new DwgEntity
        {
            Handle = 0x130, TypeCode = 0x77, TypeName = "MULTILEADER", Kind = DwgEntityKind.MultiLeader, ColorIndex = 256,
            MultiLeader = new DwgMultiLeaderData
            {
                ArrowheadHandle = Overall,
                Roots =
                [
                    new() { Lines = [ArrowLine(1, 32, First), ArrowLine(0, 31, Second)] }, // line 0 keeps the overall block
                    new() { Lines = [ArrowLine(3, 33, Second), ArrowLine(2, 32, 0x99)] }, // no such block
                ],
            },
        };
        var (dxf, result) = Export(Drawing([leader], blocks:
        [
            Block(Model, "*Model_Space", DwgSpace.Model, 0x130), Block(Overall, "Arrow", DwgSpace.BlockDefinition),
            Block(First, "FirstArrow", DwgSpace.BlockDefinition), Block(Second, "SecondArrow", DwgSpace.BlockDefinition),
        ]));

        Assert.Empty(result.Skipped);
        var record = dxf.Single("MULTILEADER");
        Assert.Equal("61", record[342]);
        Assert.Equal(["1", "3"], record.Values(94));
        Assert.Equal(["62", "63"], record.Values(345));
    }

    [Fact]
    public void WriteDrawing_WritesViewportGeometryTwistAndFrozenLayer()
    {
        const ulong FrozenLayer = 0x12, ViewportHandle = 0x130, RemappedLayer = 1UL << 61;
        var viewport = new DwgEntity
        {
            Handle = ViewportHandle, TypeCode = 0x22, TypeName = "VIEWPORT", Kind = DwgEntityKind.Viewport,
            ColorIndex = 256, OwnerHandle = Paper, IsModelSpace = false,
            Viewport = new DwgViewportData
            {
                Center = new(5, 6, 0), Width = 10, Height = 8, ViewTarget = new(1, 2, 3), ViewDirection = new(0, 0, 1),
                ViewCenter = new(2, 3), ViewHeight = 20, TwistAngleRadians = Math.PI / 2, LensLength = 0, StatusFlags = 0,
                FrozenLayerHandles = [RemappedLayer, 0, 0xDEAD, FrozenLayer],
            },
        };
        var (dxf, result) = Export(Drawing(
            [viewport],
            blocks:
            [
                Block(Model, "*Model_Space", DwgSpace.Model),
                Block(Paper, "*Paper_Space", DwgSpace.Paper, ViewportHandle),
            ],
            layouts: [new() { Handle = 0x24, Name = "Sheet", BlockHeaderHandle = Paper, OverallViewportHandle = ViewportHandle }],
            layers:
            [
                new DwgLayerInfo { Handle = FrozenLayer, Name = "Frozen" },
                new DwgLayerInfo { Handle = RemappedLayer, Name = "Other" },
            ]));

        AssertStructure(dxf);
        Assert.Equal(1, result.Written);
        Assert.Empty(result.Skipped);
        var record = dxf.In("ENTITIES").Single(r => r.Type == "VIEWPORT");
        Assert.Equal(["AcDbEntity", "AcDbViewport"], record.Values(100));
        Assert.Equal("1", record[67]);
        Assert.Equal((5, 6, 0), (record.Number(10), record.Number(20), record.Number(30)));
        Assert.Equal((10, 8), (record.Number(40), record.Number(41)));
        Assert.Equal(("1", "1"), (record[68], record[69]));
        Assert.Equal((2, 3), (record.Number(12), record.Number(22)));
        Assert.Equal((0, 0, 1), (record.Number(16), record.Number(26), record.Number(36)));
        Assert.Equal((1, 2, 3), (record.Number(17), record.Number(27), record.Number(37)));
        Assert.Equal(50, record.Number(42));
        Assert.Equal(20, record.Number(45));
        Assert.Equal(90, record.Number(51));
        var other = dxf.Records.Single(r => r.Type == "LAYER" && r[2] == "Other");
        Assert.NotEqual(RemappedLayer, other.Handle);
        Assert.Equal([other[5], "12"], record.Values(331));
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(false, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, true, false)]
    public void WriteDrawing_OnlyReferencesWrittenClipBoundariesOnTheSameSheet(bool active, bool sameSheet, bool valid)
    {
        const ulong overallHandle = 0x132, viewportHandle = 0x130, boundaryHandle = 0x131, otherPaper = 0x43;
        ulong sheet = active ? Paper : otherPaper;
        ulong owner = sameSheet ? sheet : active ? otherPaper : Paper;
        var overall = new DwgEntity
        {
            Handle = overallHandle, TypeCode = 0x22, TypeName = "VIEWPORT", Kind = DwgEntityKind.Viewport,
            OwnerHandle = sheet, IsModelSpace = false,
            Viewport = new() { Center = new(5, 6, 0), ViewCenter = new(5, 6), Width = 10, Height = 8, ViewHeight = 8 },
        };
        var viewport = new DwgEntity
        {
            Handle = viewportHandle, TypeCode = 0x22, TypeName = "VIEWPORT", Kind = DwgEntityKind.Viewport,
            OwnerHandle = sheet, IsModelSpace = false,
            Viewport = new() { Center = new(5, 6, 0), Width = 10, Height = 8, ViewHeight = 20,
                StatusFlags = 0x10000 | 0x4000, ClipBoundaryHandle = boundaryHandle },
        };
        var boundary = new DwgEntity
        {
            Handle = boundaryHandle, TypeCode = 0x12, TypeName = "CIRCLE", Kind = DwgEntityKind.Circle,
            OwnerHandle = owner, IsModelSpace = false, ColorIndex = 256,
            Geometry = [5, 6, 0, valid ? 2 : 0],
        };
        var (dxf, result) = Export(Drawing([overall, viewport, boundary], blocks:
        [
            Block(Paper, "*Paper_Space", DwgSpace.Paper, active
                ? sameSheet ? [overallHandle, viewportHandle, boundaryHandle] : [overallHandle, viewportHandle]
                : sameSheet ? [] : [boundaryHandle]),
            Block(otherPaper, "*Paper_Space0", DwgSpace.Paper, active
                ? sameSheet ? [] : [boundaryHandle]
                : sameSheet ? [overallHandle, viewportHandle, boundaryHandle] : [overallHandle, viewportHandle]),
        ], layouts:
        [
            new() { Handle = 0x44, Name = "Active", BlockHeaderHandle = Paper,
                OverallViewportHandle = active ? overallHandle : null, SheetViewportHandle = active ? overallHandle : null },
            new() { Handle = 0x45, Name = "Other", BlockHeaderHandle = otherPaper,
                OverallViewportHandle = active ? null : overallHandle, SheetViewportHandle = active ? null : overallHandle },
        ]));

        AssertStructure(dxf);
        var overallView = dxf.Records.Single(r => r.Type == "VIEWPORT" && r.Handle == overallHandle);
        Assert.Equal("1", overallView[69]);
        Assert.Equal(0, (int)overallView.Number(90) & 0x10000);
        Assert.Null(overallView.Values(340).SingleOrDefault());
        var view = dxf.Records.Single(r => r.Type == "VIEWPORT" && r.Handle == viewportHandle);
        Assert.Equal("2", view[69]);
        bool clipped = sameSheet && valid;
        Assert.Equal(clipped ? 0x14000 : 0x4000, view.Number(90));
        Assert.Equal(clipped ? boundaryHandle.ToString("X", CultureInfo.InvariantCulture) : null,
            view.Values(340).SingleOrDefault());
        if (valid)
        {
            var clip = dxf.Records.Single(r => r.Type == "CIRCLE");
            Assert.Equal(boundaryHandle, clip.Handle);
            Assert.Equal(sameSheet, clip[330] == view[330]);
            Assert.Empty(result.Skipped);
        }
        else
        {
            Assert.Single(result.Skipped);
        }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void WriteDrawing_ReservesViewportOneForTheLayoutOverallViewport(bool hasOverall, bool active)
    {
        const ulong overall = 0x40, floating = 0x41, secondFloating = 0x42, otherPaper = 0x43;
        ulong sheet = active ? Paper : otherPaper;
        ulong[] order = hasOverall ? [floating, overall, secondFloating] : [floating, secondFloating];
        var (dxf, result) = Export(Drawing(order.Select(handle => new DwgEntity
        {
            Handle = handle, TypeCode = 0x22, TypeName = "VIEWPORT", Kind = DwgEntityKind.Viewport,
            OwnerHandle = sheet, IsModelSpace = false,
            Viewport = new() { Center = new(5, 6, 0), Width = 10, Height = 8, ViewHeight = 20 },
        }).ToArray(), blocks:
        [
            Block(Paper, "*Paper_Space", DwgSpace.Paper, active ? order : []),
            Block(otherPaper, "*Paper_Space0", DwgSpace.Paper, active ? [] : order),
        ], layouts: [new() { Handle = 0x44, Name = "Sheet", BlockHeaderHandle = sheet, OverallViewportHandle = overall,
            ViewportHandles = [floating, secondFloating], HasActiveViewport = false }]));

        Assert.Empty(result.Skipped);
        var viewports = dxf.In(active ? "ENTITIES" : "BLOCKS").Where(r => r.Type == "VIEWPORT");
        Assert.Equal(hasOverall ? [(overall, "1"), (floating, "2"), (secondFloating, "3")]
            : new[] { (floating, "2"), (secondFloating, "3") }, viewports.Select(v => (v.Handle, v[69])));
    }

    [Theory]
    [InlineData(0x40, true)] // the sheet itself was active last
    [InlineData(0x41, true)] // a floating viewport was
    [InlineData(0x41, true, true)] // the fixed reference is not repeated in the list
    [InlineData(0x41, false)] // the layout does not list its viewports
    [InlineData(0, true)] // no viewport was active
    [InlineData(0x41, true, false, true)] // the explicit sheet reference wins over viewport order
    public void WriteDrawing_TellsTheSheetViewportFromTheLastActiveOne(int active, bool hasList, bool sheetOnly = false,
        bool explicitSheet = false)
    {
        const ulong sheet = 0x40, floating = 0x41, secondFloating = 0x42;
        ulong[] order = hasList ? [floating, sheet, secondFloating] : [sheet, floating, secondFloating];
        ulong[] list = [sheet, floating, secondFloating];
        var (dxf, result) = Export(Drawing(order.Select(handle => new DwgEntity
        {
            Handle = handle, TypeCode = 0x22, TypeName = "VIEWPORT", Kind = DwgEntityKind.Viewport,
            OwnerHandle = Paper, IsModelSpace = false,
            Viewport = new() { Center = new(5, 6, 0), Width = 10, Height = 8, ViewHeight = 20 },
        }).ToArray(), blocks: [Block(Paper, "*Paper_Space", DwgSpace.Paper, order)],
            layouts: [new() { Handle = 0x44, Name = "Sheet", BlockHeaderHandle = Paper,
                OverallViewportHandle = active == 0 ? sheet : (ulong)active, // the reader leaves out an empty reference
                SheetViewportHandle = explicitSheet ? sheet : null,
                ViewportHandles = !hasList ? [] : sheetOnly ? [sheet] : explicitSheet || active == 0 ? list[1..] : list,
                HasActiveViewport = active != 0 }]));

        AssertStructure(dxf);
        Assert.Empty(result.Skipped);
        Assert.Equal([(sheet, "1"), (floating, "2"), (secondFloating, "3")],
            dxf.In("ENTITIES").Where(r => r.Type == "VIEWPORT").Select(v => (v.Handle, v[69])));
        var layout = dxf.Records.Single(r => r.Type == "LAYOUT" && r.Handle == 0x44);
        Assert.Equal(active == 0 ? [] : [active.ToString("X", CultureInfo.InvariantCulture)], layout.Values(331));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WriteDrawing_DoesNotTakeAFloatingViewportForASheetViewportThatWasNotDecoded(bool isDecoded)
    {
        const ulong sheet = 0x40, floating = 0x41;
        var (dxf, _) = Export(Drawing((isDecoded ? new[] { sheet, floating } : [floating]).Select(handle => new DwgEntity
        {
            Handle = handle, TypeCode = 0x22, TypeName = "VIEWPORT", Kind = DwgEntityKind.Viewport,
            OwnerHandle = Paper, IsModelSpace = false,
            Viewport = new() { Center = new(5, 6, 0), Width = 10, Height = 8, ViewHeight = 20 },
        }).ToArray(), blocks: [Block(Paper, "*Paper_Space", DwgSpace.Paper, sheet, floating)],
            layouts: [new() { Handle = 0x44, Name = "Sheet", BlockHeaderHandle = Paper }]));

        Assert.Equal(isDecoded ? [(sheet, "1"), (floating, "2")] : new[] { (floating, "2") },
            dxf.In("ENTITIES").Where(r => r.Type == "VIEWPORT").Select(v => (v.Handle, v[69])));
    }

    [Fact]
    public void WriteDrawing_DoesNotGuessTheSheetViewportFromAmbiguousGeometryAndNoOrder()
    {
        const ulong active = 0x41, other = 0x40;
        var (dxf, result) = Export(Drawing(new[] { active, other }.Select(handle => new DwgEntity
        {
            Handle = handle, TypeCode = 0x22, TypeName = "VIEWPORT", Kind = DwgEntityKind.Viewport,
            OwnerHandle = Paper, IsModelSpace = false,
            Viewport = new() { Center = new(5, 6, 0), ViewCenter = new(5, 6), Width = 10, Height = 8, ViewHeight = 8 },
        }).ToArray(), blocks: [Block(Paper, "*Paper_Space", DwgSpace.Paper)],
            layouts: [new() { Handle = 0x44, Name = "Sheet", BlockHeaderHandle = Paper, OverallViewportHandle = active }]));

        Assert.Empty(result.Skipped);
        Assert.Equal([(active, "2"), (other, "3")],
            dxf.In("ENTITIES").Where(r => r.Type == "VIEWPORT").Select(v => (v.Handle, v[69])));
        Assert.Equal(["41"], dxf.Records.Single(r => r.Handle == 0x44).Values(331));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WriteDrawing_NamesTheOnlyViewportOfALayoutActiveOnlyWhenItWas(bool wasActive)
    {
        var viewport = new DwgEntity
        {
            Handle = 0x40, TypeCode = 0x22, TypeName = "VIEWPORT", Kind = DwgEntityKind.Viewport, OwnerHandle = Paper,
            Viewport = new() { Center = new(5, 6, 0), Width = 10, Height = 8, ViewHeight = 20 },
        };
        var (dxf, _) = Export(Drawing([viewport], blocks: [Block(Paper, "*Paper_Space", DwgSpace.Paper)],
            layouts: [new() { Handle = 0x44, Name = "Sheet", BlockHeaderHandle = Paper, OverallViewportHandle = 0x40, HasActiveViewport = wasActive }]));

        Assert.Equal("1", dxf.Single("VIEWPORT")[69]);
        Assert.Equal(wasActive ? ["40"] : [], dxf.Records.Single(r => r.Handle == 0x44).Values(331));
    }

    [Fact]
    public void WriteDrawing_WritesPolyfaceMeshVerticesAndFaces()
    {
        const ulong MeshHandle = 0x140;
        var mesh = new DwgEntity
        {
            Handle = MeshHandle, TypeCode = 0x1D, TypeName = "POLYLINE_PFACE", Kind = DwgEntityKind.PolyfaceMesh,
            ColorIndex = 256,
            PolyfaceMesh = new DwgPolyfaceMeshData
            {
                Vertices = [new(1, 2, 3), new(4, 5, 6), new(7, 8, 9), new(10, 11, 12)],
                Faces = [new(1, 2, 3, 4), new(1, -2, 3, 0)],
            },
        };
        var (dxf, result) = Export(Drawing([mesh], blocks: [Block(Model, "*Model_Space", DwgSpace.Model, MeshHandle)]));

        AssertStructure(dxf);
        Assert.Equal(1, result.Written);
        Assert.Empty(result.Skipped);
        var polyline = dxf.Single("POLYLINE");
        Assert.Equal(["AcDbEntity", "AcDbPolyFaceMesh"], polyline.Values(100));
        Assert.Equal("1", polyline[66]);
        Assert.Equal(("64", "4", "2"), (polyline[70], polyline[71], polyline[72]));
        var vertices = dxf.Records.Where(r => r.Type == "VERTEX" && r.Values(100).Contains("AcDbPolyFaceMeshVertex")).ToList();
        var faces = dxf.Records.Where(r => r.Type == "VERTEX" && r.Values(100).Contains("AcDbFaceRecord")).ToList();
        Assert.Equal(4, vertices.Count);
        Assert.All(vertices, v =>
        {
            Assert.Equal("192", v[70]);
            Assert.Equal("140", v[330]); // owner is the mesh handle
        });
        Assert.Equal(["1", "4", "7", "10"], vertices.Select(v => v[10]));
        Assert.Equal(["2", "5", "8", "11"], vertices.Select(v => v[20]));
        Assert.Equal(["3", "6", "9", "12"], vertices.Select(v => v[30]));
        Assert.Equal(2, faces.Count);
        Assert.All(faces, f =>
        {
            Assert.Equal("128", f[70]);
            Assert.Equal("140", f[330]);
        });
        Assert.Equal(["1", "2", "3", "4"], new[] { faces[0][71], faces[0][72], faces[0][73], faces[0][74] });
        Assert.Equal(["1", "-2", "3", "0"], new[] { faces[1][71], faces[1][72], faces[1][73], faces[1][74] });
        Assert.Equal("140", dxf.Single("SEQEND")[330]);
    }

    [Fact]
    public void WriteDrawing_WritesPolygonMeshGridAndVertexFlags()
    {
        const ulong MeshHandle = 0x141;
        var mesh = new DwgEntity
        {
            Handle = MeshHandle, TypeCode = 0x1E, TypeName = "POLYLINE_MESH", Kind = DwgEntityKind.PolygonMesh,
            ColorIndex = 256,
            PolygonMesh = new DwgPolygonMeshData
            {
                Flags = 1, CurveType = 6, MVertexCount = 2, NVertexCount = 2, MDensity = 3, NDensity = 4,
                Vertices = [new(1, 1, 0), new(2, 1, 0), new(1, 2, 0), new(2, 2, 0)],
                VertexFlags = [0, 1, 2, 8],
            },
        };
        var (dxf, result) = Export(Drawing([mesh], blocks: [Block(Model, "*Model_Space", DwgSpace.Model, MeshHandle)]));

        AssertStructure(dxf);
        Assert.Equal(1, result.Written);
        Assert.Empty(result.Skipped);
        var polyline = dxf.Single("POLYLINE");
        Assert.Equal(["AcDbEntity", "AcDbPolygonMesh"], polyline.Values(100));
        Assert.Equal(("17", "2", "2", "3", "4", "6"), (polyline[70], polyline[71], polyline[72], polyline[73], polyline[74], polyline[75]));
        var vertices = dxf.Records.Where(r => r.Type == "VERTEX").ToList();
        Assert.Equal(4, vertices.Count);
        Assert.All(vertices, v => Assert.Equal(["AcDbEntity", "AcDbVertex", "AcDbPolygonMeshVertex"], v.Values(100)));
        Assert.Equal(["64", "65", "66", "72"], vertices.Select(v => v[70]));
        Assert.Equal(["1", "2", "1", "2"], vertices.Select(v => v[10]));
        Assert.Equal(["1", "1", "2", "2"], vertices.Select(v => v[20]));
        Assert.All(vertices, v => Assert.Equal("141", v[330]));
        Assert.Equal("141", dxf.Single("SEQEND")[330]);
    }

    [Fact]
    public void WriteDrawing_WritesFitPointSpline()
    {
        const ulong SplineHandle = 0x150;
        var spline = new DwgEntity
        {
            Handle = SplineHandle, TypeCode = 0x24, TypeName = "SPLINE", Kind = DwgEntityKind.Spline,
            Geometry = [1, 0, 0, 0, 1, 2, 0, 3, 1, 0], ColorIndex = 256,
            Spline = new DwgSplineData
            {
                Degree = 3, IsClosed = true, FitPoints = [new(0, 0, 0), new(1, 2, 0), new(3, 1, 0)],
                FitTolerance = 0.25, StartTangent = new(1, 0, 0), EndTangent = new(0, 1, 0),
            },
        };
        var (dxf, result) = Export(Drawing([spline], blocks: [Block(Model, "*Model_Space", DwgSpace.Model, SplineHandle)]));

        AssertStructure(dxf);
        Assert.Equal(1, result.Written);
        Assert.Empty(result.Skipped);
        var record = dxf.Single("SPLINE");
        Assert.Equal(["AcDbEntity", "AcDbSpline"], record.Values(100));
        Assert.Equal(("1", "3", "0", "0", "3"), (record[70], record[71], record[72], record[73], record[74]));
        Assert.Equal(0.25, record.Number(44));
        Assert.False(record.Has(40));
        Assert.False(record.Has(41));
        Assert.False(record.Has(10));
        Assert.Equal(["0", "1", "3"], record.Values(11).Select(v => double.Parse(v, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)));
        Assert.Equal(["0", "2", "1"], record.Values(21));
        Assert.Equal(["0", "0", "0"], record.Values(31));
        Assert.Equal((1, 0, 0), (record.Number(12), record.Number(22), record.Number(32)));
        Assert.Equal((0, 1, 0), (record.Number(13), record.Number(23), record.Number(33)));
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
        Assert.Equal([0x101UL, 0x102UL], dxf.Single("LINE").Reactors);

        static string Rounded(string v) => Math.Round(double.Parse(v, CultureInfo.InvariantCulture), 9).ToString(CultureInfo.InvariantCulture);
    }

    [Theory]
    [InlineData(8, 4, 1, true)]
    [InlineData(8, 4, 0, false)] // empty parameter domain
    [InlineData(4, 4, 1, false)] // too few knots
    [InlineData(0, 0, 1, false)] // fit points only
    public void WriteDrawing_ChecksTheDefinitionOfAHatchSplineEdge(int knots, int controls, double end, bool isWritten)
    {
        DwgPoint2D[] points = [new(0, 0), new(1, 2), new(3, 2), new(4, 0)];
        var loop = new DwgHatchLoop
        {
            Flags = 1,
            Edges =
            [
                new DwgHatchLineEdge(new(4, 0), new(0, 0)),
                new DwgHatchSplineEdge(3, false, false, new double[] { 0, 0, 0, 0, end, end, end, end }[..knots], points[..controls], null,
                    controls == 0 ? points : [], null, null),
            ],
            BoundaryHandles = [0x100],
        };
        var (dxf, result) = Export(Drawing([Hatch(0x101, loop, [new(0, new(0, 0), new(0, 1), [])], 0x100)]));

        Assert.Equal(isWritten ? 1 : 0, dxf.Records.Count(r => r.Type == "HATCH"));
        Assert.Equal(isWritten ? [] : [DwgDxfSkipReason.InvalidData], result.Skipped.Select(s => s.Reason));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void WriteDrawing_RequiresANonemptyControlPointSplineDomain(double end, bool isWritten)
    {
        var spline = new DwgEntity
        {
            Handle = 0x150, TypeCode = 0x24, TypeName = "SPLINE", Kind = DwgEntityKind.Spline, ColorIndex = 256,
            Spline = new() { Degree = 2, Knots = [0, 0, 0, end, end, end], ControlPoints = [new(0, 0, 0), new(1, 2, 0), new(2, 0, 0)] },
        };
        var (dxf, result) = Export(Drawing([spline]));

        Assert.Equal(isWritten ? 1 : 0, result.Written);
        Assert.Equal(isWritten ? [] : [DwgDxfSkipReason.InvalidData], result.Skipped.Select(s => s.Reason));
        if (isWritten)
        {
            Assert.Equal(["0", "0", "0", "1", "1", "1"], dxf.Single("SPLINE").Values(40));
        }
    }

    [Theory]
    [InlineData("point", false)]
    [InlineData("empty", false)]
    [InlineData("collinear", false)]
    [InlineData("collinear edges", false)] // open, so nothing cancels
    [InlineData("point edge", false)]
    [InlineData("not finite", false)]
    [InlineData("retraced", false)]
    [InlineData("retraced corner", false)]
    [InlineData("retraced in parts", false)]
    [InlineData("retraced edges", false)]
    [InlineData("retraced bulges", false)]
    [InlineData("retraced arcs", false)]
    [InlineData("zero circle", false)]
    [InlineData("zero ellipse", false)]
    [InlineData("flat ellipse", false)]
    [InlineData("point spline", false)]
    [InlineData("rectangle", true)]
    [InlineData("triangle", true)]
    [InlineData("sliver", true)] // rounded differences from the far vertex look parallel
    [InlineData("sliver from a near vertex", true)]
    [InlineData("bulges", true)]
    [InlineData("half disk", true)]
    [InlineData("two half circles", true)] // their ends coincide
    [InlineData("circle", true)]
    public void WriteDrawing_RequiresAHatchBoundaryThatCanEncloseArea(string shape, bool isWritten)
    {
        const double far = 9007199254740992; // 2^53
        DwgPoint2D a = new(0, 0), b = new(10, 0), c = new(10, 10);
        DwgHatchLoop loop = shape switch
        {
            "point" => new() { IsClosed = true, Vertices = [new(0, 0, 1)] },
            "empty" => new() { Edges = [] },
            "collinear" => new() { IsClosed = true, Vertices = [new(0, 0, 0), new(2, 0, 0), new(4, 0, 0)] },
            "collinear edges" => new() { Edges = [new DwgHatchLineEdge(a, b), new DwgHatchLineEdge(b, new(20, 0))] },
            "point edge" => new() { Edges = [new DwgHatchLineEdge(a, a)] },
            "not finite" => new() { IsClosed = true, Vertices = [new(double.NaN, 0, 0), new(1, 0, 0), new(1, 1, 0)] },
            "retraced" => new() { IsClosed = true, Vertices = [new(0, 0, 1), new(4, 0, -1)] },
            "retraced corner" => new() { IsClosed = true, Vertices = [new(0, 0, 0), new(10, 0, 0), new(10, 10, 0), new(10, 0, 0)] },
            "retraced in parts" => new()
            {
                IsClosed = true, Vertices = [new(0, 0, 0), new(10, 0, 0), new(10, 10, 0), new(10, 5, 0), new(10, 0, 0)],
            },
            "retraced edges" => new()
            {
                Edges =
                [
                    new DwgHatchLineEdge(a, b), new DwgHatchLineEdge(b, c), new DwgHatchLineEdge(c, b),
                    new DwgHatchLineEdge(b, a),
                ],
            },
            "retraced bulges" => new() { IsClosed = true, Vertices = [new(0, 0, 1), new(4, 0, 0), new(4, 4, 0), new(4, 0, -1)] },
            "retraced arcs" => new()
            {
                Edges =
                [
                    new DwgHatchArcEdge(new(2, 0), 2, 0, Math.PI, IsCounterClockwise: true),
                    new DwgHatchArcEdge(new(2, 0), 2, Math.PI, Math.Tau, IsCounterClockwise: false),
                ],
            },
            "zero circle" => new() { Edges = [new DwgHatchArcEdge(new(2, 0), 0, 0, Math.Tau, IsCounterClockwise: true)] },
            "zero ellipse" => new()
            {
                Edges = [new DwgHatchEllipseEdge(new(2, 0), new(0, 0), 0.5, 0, Math.Tau, IsCounterClockwise: true)],
            },
            "flat ellipse" => new()
            {
                Edges = [new DwgHatchEllipseEdge(new(2, 0), new(2, 0), 0, 0, Math.Tau, IsCounterClockwise: true)],
            },
            "point spline" => new()
            {
                Edges = [new DwgHatchSplineEdge(1, false, false, [0, 0, 1, 1], [new(1, 1), new(1, 1)], null, [], null, null)],
            },
            "rectangle" => new() { IsClosed = true, Vertices = [new(0, 0, 0), new(4, 0, 0), new(4, 2, 0), new(0, 2, 0)] },
            "triangle" => new()
            {
                Edges = [new DwgHatchLineEdge(a, b), new DwgHatchLineEdge(b, c), new DwgHatchLineEdge(c, a)],
            },
            "sliver" => new() { IsClosed = true, Vertices = [new(-far, 0, 0), new(0, 1, 0), new(1, 1, 0)] },
            "sliver from a near vertex" => new() { IsClosed = true, Vertices = [new(0, 1, 0), new(1, 1, 0), new(-far, 0, 0)] },
            "bulges" => new() { IsClosed = true, Vertices = [new(0, 0, 1), new(4, 0, 1)] },
            "half disk" => new()
            {
                Edges =
                [
                    new DwgHatchArcEdge(new(2, 0), 2, 0, Math.PI, IsCounterClockwise: true),
                    new DwgHatchLineEdge(new(0, 0), new(4, 0)),
                ],
            },
            "two half circles" => new()
            {
                Edges =
                [
                    new DwgHatchArcEdge(new(2, 0), 2, 0, Math.PI, IsCounterClockwise: true),
                    new DwgHatchArcEdge(new(2, 0), 2, Math.PI, Math.Tau, IsCounterClockwise: true),
                ],
            },
            _ => new() { Edges = [new DwgHatchArcEdge(new(2, 0), 2, 0, Math.Tau, IsCounterClockwise: true)] },
        };
        var hatch = new DwgEntity
        {
            Handle = 0x100, TypeCode = 0x4E, TypeName = "HATCH", Kind = DwgEntityKind.Hatch, ColorIndex = 256,
            Hatch = new() { PatternName = "SOLID", IsSolidFill = true, Loops = [loop] },
        };
        var (dxf, result) = Export(Drawing([hatch]));

        Assert.Equal(isWritten ? 1 : 0, result.Written);
        Assert.Equal(isWritten ? [] : [DwgDxfSkipReason.InvalidData], result.Skipped.Select(s => s.Reason));
        if (isWritten)
        {
            Assert.Equal(loop.Vertices?.Count ?? loop.Edges!.Count, dxf.Single("HATCH").Number(93));
        }
    }

    [Theory]
    [InlineData("vertices", 1e308, true)]
    [InlineData("vertices", 1.7e308, false)]
    [InlineData("lines", 1e308, true)]
    [InlineData("lines", 1.7e308, false)]
    [InlineData("spline", 1e308, true)]
    [InlineData("spline", 1.7e308, false)]
    public void WriteDrawing_RequiresAFiniteWorldPlacementOfHatchAndInsert(string shape, double far, bool isWritten)
    {
        // World Y is 0.6 elevation - 0.8 local y: 1.4 far for a point at (x, -far) and elevation far.
        var normal = new DwgPoint3D(0, 0.6, 0.8);
        DwgPoint2D a = new(0, 0), b = new(4, -far), c = new(8, 0);
        DwgHatchLoop loop = shape switch
        {
            "vertices" => new() { IsClosed = true, Vertices = [new(a.X, a.Y, 0), new(b.X, b.Y, 0), new(c.X, c.Y, 0)] },
            "lines" => new() { Edges = [new DwgHatchLineEdge(a, b), new DwgHatchLineEdge(b, c), new DwgHatchLineEdge(c, a)] },
            _ => new() { Edges = [new DwgHatchSplineEdge(2, false, false, [0, 0, 0, 1, 1, 1], [a, b, c], null, [], null, null)] },
        };
        var hatch = new DwgEntity
        {
            Handle = 0x100, TypeCode = 0x4E, TypeName = "HATCH", Kind = DwgEntityKind.Hatch, ColorIndex = 256,
            Hatch = new() { PatternName = "SOLID", IsSolidFill = true, Extrusion = normal, Elevation = far, Loops = [loop] },
        };
        var insert = new DwgEntity
        {
            Handle = 0x101, TypeCode = 7, TypeName = "INSERT", Kind = DwgEntityKind.Insert, ColorIndex = 256, BlockHeaderHandle = Door,
            Insert = new() { InsertionPoint = new(4, -far, far), Scale = new(1, 1, 1), Rotation = 0, Extrusion = normal, HasAttributes = false },
        };
        var (dxf, result) = Export(Drawing([hatch, insert, Line(0x102, 0, 0, owner: Door)], blocks:
            [Block(Model, "*Model_Space", DwgSpace.Model), Block(Door, "Door", DwgSpace.BlockDefinition, 0x102)]));

        AssertStructure(dxf);
        Assert.Equal(isWritten ? 3 : 1, result.Written);
        Assert.Equal(isWritten ? [] : [0x100UL, 0x101UL], result.Skipped.Select(s => s.Handle!.Value));
        Assert.All(result.Skipped, s => Assert.Equal(DwgDxfSkipReason.InvalidData, s.Reason));
    }

    [Theory]
    [InlineData("circle", 5e307, true)]
    [InlineData("circle", 1e308, false)]
    [InlineData("ellipse", 5e307, true)]
    [InlineData("ellipse", 1e308, false)]
    [InlineData("bulge", 1e307, true)]
    [InlineData("bulge", 1e308, false)]
    public void WriteDrawing_RequiresACurvedHatchBoundaryToStayFinite(string shape, double far, bool isWritten)
    {
        DwgHatchLoop loop = shape switch
        {
            "circle" => new() { Edges = [new DwgHatchArcEdge(new(far, 0), far, 0, Math.Tau, IsCounterClockwise: true)] },
            "ellipse" => new()
            {
                Edges = [new DwgHatchEllipseEdge(new(far, 0), new(far, 0), 0.5, 0, Math.Tau, IsCounterClockwise: true)],
            },
            // The arc of a bulge of 4 reaches two chord lengths beyond the chord.
            _ => new() { IsClosed = true, Vertices = [new(far, 0, 4), new(far, far, 0)] },
        };
        var hatch = new DwgEntity
        {
            Handle = 0x100, TypeCode = 0x4E, TypeName = "HATCH", Kind = DwgEntityKind.Hatch, ColorIndex = 256,
            Hatch = new() { PatternName = "SOLID", IsSolidFill = true, Loops = [loop] },
        };
        var (dxf, result) = Export(Drawing([hatch]));

        Assert.Equal(isWritten ? 1 : 0, result.Written);
        Assert.Equal(isWritten ? [] : [DwgDxfSkipReason.InvalidData], result.Skipped.Select(s => s.Reason));
    }

    [Theory]
    [InlineData(0.9755340804131857, true)]
    [InlineData(0.9855340804131857, false)]
    [InlineData(0.9955340804131857, true)]
    public void WriteDrawing_RejectsAnUnstableHatchAndInsertBasis(double x, bool isWritten)
    {
        var normal = new DwgPoint3D(x, 0.5744000300254899, 63.06386536263273);
        var hatch = new DwgEntity
        {
            Handle = 0x100, TypeCode = 0x4E, TypeName = "HATCH", Kind = DwgEntityKind.Hatch, ColorIndex = 256,
            Hatch = new()
            {
                PatternName = "SOLID", IsSolidFill = true, Extrusion = normal, Elevation = 3,
                Loops = [new() { IsClosed = true, Vertices = [new(0, 0, 0), new(4, 0, 0), new(4, 2, 0), new(0, 2, 0)] }],
            },
        };
        var insert = new DwgEntity
        {
            Handle = 0x101, TypeCode = 7, TypeName = "INSERT", Kind = DwgEntityKind.Insert, ColorIndex = 256, BlockHeaderHandle = Door,
            Insert = new() { InsertionPoint = new(1, 2, 3), Scale = new(1, 1, 1), Rotation = 0, Extrusion = normal, HasAttributes = false },
        };
        var (dxf, result) = Export(Drawing([hatch, insert, Line(0x102, 0, 0, owner: Door)], blocks:
            [Block(Model, "*Model_Space", DwgSpace.Model), Block(Door, "Door", DwgSpace.BlockDefinition, 0x102)]));

        Assert.Equal(isWritten ? 3 : 1, result.Written);
        Assert.Equal(isWritten ? [] : [0x100UL, 0x101UL], result.Skipped.Select(s => s.Handle!.Value));
        Assert.All(result.Skipped, s => Assert.Equal(DwgDxfSkipReason.InvalidData, s.Reason));
        if (isWritten)
        {
            var stored = dxf.Single("HATCH");
            var placement = dxf.Single("INSERT");
            Assert.Equal((stored.Number(210), stored.Number(220), stored.Number(230)),
                (placement.Number(210), placement.Number(220), placement.Number(230)));
            Assert.Equal(x < 0.98, Math.Abs(stored.Number(210)) < 1.0 / 64);
            Assert.Contains("4", stored.Values(10));
            Assert.Equal((1, 2, 3), (placement.Number(10), placement.Number(20), placement.Number(30)));
        }
    }

    [Theory]
    [InlineData("same block", true)]
    [InlineData("sheet", true)]
    [InlineData("other block", false)]
    [InlineData("skipped", false)]
    [InlineData("split", false)]
    public void WriteDrawing_LinksAssociativeHatchBothWaysOrNotAtAll(string boundary, bool isAssociative)
    {
        ulong owner = boundary == "sheet" ? Paper : Model;
        const ulong first = 0x100, second = 0x101, hatchHandle = 0x102;
        var loop = new DwgHatchLoop
        {
            Flags = 3, IsClosed = true, Vertices = [new(0, 0, 0), new(4, 0, 0), new(4, 2, 0), new(0, 2, 0)], BoundaryHandles = [second],
        };
        DwgEntity source = boundary switch
        {
            "skipped" => Line(second, double.NaN, 0, owner: owner),
            "split" => Entity(second, 0x11, "ARC", DwgEntityKind.Arc, [0, 0, 0, 1, 1e-10, 0], owner: owner),
            _ => Entity(second, 0x4D, "LWPOLYLINE", DwgEntityKind.Polyline, [1, 0, 0, 0, 0, 4, 0, 0, 4, 2, 0, 0, 2, 0],
                owner: boundary == "other block" ? Door : owner),
        };
        var hatch = new DwgEntity
        {
            Handle = hatchHandle, TypeCode = 0x4E, TypeName = "HATCH", Kind = DwgEntityKind.Hatch, ColorIndex = 256, OwnerHandle = owner,
            Hatch = new() { PatternName = "SOLID", IsSolidFill = true, IsAssociative = true, Loops = [loop] },
        };
        var (dxf, _) = Export(Drawing([Line(first, 0, 0, owner: owner), source, hatch], blocks:
        [
            Block(Model, "*Model_Space", DwgSpace.Model), Block(Paper, "*Paper_Space", DwgSpace.Paper),
            Block(Door, "Door", DwgSpace.BlockDefinition),
        ]));

        AssertStructure(dxf);
        var written = dxf.Single("HATCH");
        Assert.Equal(isAssociative ? "1" : "0", written[71]);
        Assert.Equal(isAssociative ? "1" : "0", written[97]);
        Assert.Equal(isAssociative ? [owner.ToString("X", CultureInfo.InvariantCulture), "101"] : ["1F"], written.Values(330));
        Assert.Equal("4", written[93]); // the stored boundary stays
        var linked = dxf.Records.Where(r => r.Reactors.Count > 0).ToList();
        Assert.Equal(isAssociative ? [second] : [], linked.Select(r => r.Handle));
        Assert.All(linked, r => Assert.Equal([hatchHandle], r.Reactors));
        Assert.Equal(boundary == "split" ? 2 : 0, dxf.Records.Count(r => r.Type == "ARC"));
    }

    [Theory]
    [InlineData(0.25, true)]
    [InlineData(0.25, false)]
    [InlineData(1.0, true)]
    public void WriteDrawing_ReopenedHatchEllipseJoinsItsClosingLine(double ratio, bool ccw)
    {
        const double start = 7 * Math.PI / 4, end = Math.PI / 3;
        // An off-axis major vector, with the stored span crossing the zero angle.
        var ellipse = new DwgHatchEllipseEdge(new(3, 7), new(0, 8), ratio, start, end, ccw);
        var line = new DwgHatchLineEdge(At(end), At(start));
        var document = Drawing([Hatch(0x100, new DwgHatchLoop { Edges = [ellipse, line], BoundaryHandles = [0] },
            [new(0, new(0, 0), new(0, 1), [])], 0)]);
        var (dxf, result) = Export(document);
        Assert.Empty(result.Skipped);
        var record = dxf.Single("HATCH");
        Assert.Equal(ccw ? "1" : "0", record.Values(73).Single());

        var reopenedStart = Reopen(50);
        var reopenedEnd = Reopen(51);
        Assert.Equal(record.Number(11, 1), reopenedStart.X, 10);
        Assert.Equal(record.Number(21, 1), reopenedStart.Y, 10);
        Assert.Equal(record.Number(10, 2), reopenedEnd.X, 10);
        Assert.Equal(record.Number(20, 2), reopenedEnd.Y, 10);
        DxfRoundTripTests.Compare(document, expectedEntities: 1);

        DwgPoint2D At(double t) => new(3 - 8 * ratio * Math.Sin(ccw ? t : -t), 7 + 8 * Math.Cos(t));

        DwgPoint2D Reopen(int code)
        {
            double polar = record.Number(code) * Math.PI / 180;
            double axisRatio = record.Number(40);
            double parameter = Math.Atan2(Math.Sin(polar), axisRatio * Math.Cos(polar));
            if (!ccw) parameter = -parameter;
            double c = Math.Cos(parameter), s = Math.Sin(parameter);
            double mx = record.Number(11), my = record.Number(21);
            return new(record.Number(10, 1) + mx * c - my * axisRatio * s,
                record.Number(20, 1) + my * c + mx * axisRatio * s);
        }
    }

    [Theory]
    [InlineData(0, Math.Tau, true)]
    [InlineData(0, Math.Tau, false)]
    [InlineData(Math.PI / 4, Math.PI / 4, true)]
    public void WriteDrawing_UsesExplicitFullTurnForHatchEllipse(double start, double end, bool ccw)
    {
        var ellipse = new DwgHatchEllipseEdge(new(3, 7), new(8, 0), 0.25, start, end, ccw);
        var drawing = Drawing([Hatch(0x100, new DwgHatchLoop { Edges = [ellipse], BoundaryHandles = [0] },
            [new(0, new(0, 0), new(0, 1), [])], 0)]);
        var (dxf, result) = Export(drawing);
        Assert.Empty(result.Skipped);
        var record = dxf.Single("HATCH");
        Assert.Equal(0, record.Number(50));
        Assert.Equal(360, record.Number(51), 10);
        Assert.Equal(ccw ? "1" : "0", record.Values(73).Single());
        DxfRoundTripTests.Compare(drawing, expectedEntities: 1);
    }

    [Theory]
    [InlineData(0.0001, 3)] // the DXF angles are too close, so the curve is split
    [InlineData(0.01, 2)]
    public void WriteDrawing_SplitsAFlatHatchEllipseWhoseDxfAnglesAreClose(double ratio, int edges)
    {
        const double radius = 1e6, start = 0.001, end = 0.0009;
        var drawing = Drawing([Hatch(0x100, new DwgHatchLoop
        {
            Edges = [new DwgHatchEllipseEdge(default, new(radius, 0), ratio, start, end, IsCounterClockwise: true),
                new DwgHatchLineEdge(At(end), At(start))],
            BoundaryHandles = [0],
        }, [new(0, new(0, 0), new(0, 1), [])], 0)]);
        var (dxf, result) = Export(drawing);
        Assert.Empty(result.Skipped);
        Assert.Equal(edges, dxf.Single("HATCH").Number(93));
        DxfRoundTripTests.Compare(drawing, expectedEntities: 1);

        DwgPoint2D At(double t) => new(radius * Math.Cos(t), radius * ratio * Math.Sin(t));
    }

    [Fact]
    public void WriteDrawing_KeepsAdjacentHatchArcsAsDistinctEdges()
    {
        const double radius = 1e6, join = 1e-7;
        var drawing = Drawing([Hatch(0x100, new DwgHatchLoop
        {
            Edges = [new DwgHatchArcEdge(new(0, 0), radius, 0, join, true),
                new DwgHatchArcEdge(new(0, 0), radius, join, Math.PI, true), new DwgHatchLineEdge(new(-radius, 0), new(radius, 0))],
            BoundaryHandles = [0],
        }, [new(0, new(0, 0), new(0, 1), [])], 0)]);
        var (dxf, result) = Export(drawing);
        Assert.Empty(result.Skipped);
        var record = dxf.Single("HATCH");
        Assert.Equal("3", record[93]);
        Assert.Equal(["2", "2", "1"], record.Values(72));
        Assert.Equal(record.Number(51, 0), record.Number(50, 1));
        Assert.Equal(join, record.Number(51, 0) * Math.PI / 180, 15);
        Assert.Equal(180, record.Number(51, 1), 10);
        Assert.Equal((-radius, radius), (record.Number(10, 3), record.Number(11)));
        DxfRoundTripTests.Compare(drawing, expectedEntities: 1);
    }

    [Theory]
    [InlineData(0.25, true)]
    [InlineData(0.25, false)]
    [InlineData(1.0, true)]
    [InlineData(null, true)] // a circular arc edge
    [InlineData(null, false)]
    public void WriteDrawing_SplitsNearlyWholeHatchTurnAndKeepsItsOuterJoins(double? ratio, bool ccw)
    {
        const double radius = 1e6, start = 7 * Math.PI / 4 + 1e-9, end = 7 * Math.PI / 4;
        double minor = ratio ?? 1;
        DwgHatchEdge curve = ratio is null
            ? new DwgHatchArcEdge(new(0, 0), radius, start, end, ccw)
            : new DwgHatchEllipseEdge(new(0, 0), new(radius, 0), minor, start, end, ccw);
        var line = new DwgHatchLineEdge(At(end), At(start));
        var drawing = Drawing([Hatch(0x100, new DwgHatchLoop { Edges = [curve, line], BoundaryHandles = [0] },
            [new(0, new(0, 0), new(0, 1), [])], 0)]);
        var (dxf, result) = Export(drawing);
        DxfRoundTripTests.Compare(drawing);

        Assert.Empty(result.Skipped);
        var record = dxf.Single("HATCH");
        string type = ratio is null ? "2" : "3";
        Assert.Equal("3", record[93]);
        Assert.Equal([type, type, "1"], record.Values(72));
        Assert.Equal(ccw ? ["1", "1"] : ["0", "0"], record.Values(73));
        Assert.Equal(record.Values(51)[0], record.Values(50)[1]); // the seam
        for (int i = 0; i < 2; i++)
        {
            Assert.Equal(180, (record.Number(51, i) - record.Number(50, i) + 360) % 360, 4);
        }

        double chord = Distance(At(start), At(end));
        Assert.InRange(chord, 1e-4, 1e-2);
        Assert.InRange(Distance(At(start), Reopen(record.Number(50, 0))), 0, 0.01 * chord);
        Assert.InRange(Distance(At(end), Reopen(record.Number(51, 1))), 0, 0.01 * chord);

        DwgPoint2D At(double t) => new(radius * Math.Cos(t), (ccw ? 1 : -1) * radius * minor * Math.Sin(t));

        DwgPoint2D Reopen(double degrees) =>
            At(Math.Atan2(Math.Sin(degrees * Math.PI / 180), minor * Math.Cos(degrees * Math.PI / 180)));

        static double Distance(DwgPoint2D a, DwgPoint2D b) => double.Hypot(a.X - b.X, a.Y - b.Y);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void WriteDrawing_SkipsHatchWhoseCurveEndsRoundToOneAngle(bool isNearlyWhole, bool isArc)
    {
        const double angle = 7 * Math.PI / 4;
        double next = Math.BitIncrement(angle);
        var (start, end) = isNearlyWhole ? (next, angle) : (angle, next);
        DwgHatchEdge edge = isArc
            ? new DwgHatchArcEdge(new(0, 0), 1e14, start, end, IsCounterClockwise: true)
            : new DwgHatchEllipseEdge(new(0, 0), new(1e14, 0), 0.25, start, end, IsCounterClockwise: true);
        var (dxf, result) = Export(Drawing([Hatch(0x100, new DwgHatchLoop { Edges = [edge], BoundaryHandles = [0] },
            [new(0, new(0, 0), new(0, 1), [])], 0)]));

        Assert.Equal((0x100UL, DwgDxfSkipReason.InvalidData), Assert.Single(result.Skipped) is var s ? (s.Handle!.Value, s.Reason) : default);
        Assert.DoesNotContain(dxf.Records, r => r.Type == "HATCH");
    }

    [Theory]
    [InlineData(0.3, 0.3 + Math.Tau, false)]
    [InlineData(1.1 + Math.Tau, 1.1, false)]
    [InlineData(0, Math.Tau - 4e-15, false)]
    [InlineData(-1e-15, Math.Tau, false)]
    [InlineData(0, Math.Tau - 4e-15, true)]
    [InlineData(-1e-15, Math.Tau, true)]
    public void WriteDrawing_TakesRoundedWholeTurnOfHatchEdgeAsFull(double start, double end, bool isArc)
    {
        DwgHatchEdge edge = isArc
            ? new DwgHatchArcEdge(new(3, 7), 8, start, end, IsCounterClockwise: true)
            : new DwgHatchEllipseEdge(new(3, 7), new(8, 0), 0.25, start, end, IsCounterClockwise: true);
        var (dxf, result) = Export(Drawing([Hatch(0x100, new DwgHatchLoop { Edges = [edge], BoundaryHandles = [0] },
            [new(0, new(0, 0), new(0, 1), [])], 0)]));

        Assert.Empty(result.Skipped);
        Assert.Equal((0, 360), (dxf.Single("HATCH").Number(50), dxf.Single("HATCH").Number(51)));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void WriteDrawing_DoesNotCloseAHatchOpeningHiddenByAddingATurn(bool isArc, bool ccw)
    {
        const double radius = 1e16, start = 3e-16, end = Math.Tau;
        double ratio = isArc ? 1 : 0.25;
        DwgHatchEdge edge = isArc ? new DwgHatchArcEdge(default, radius, start, end, ccw)
            : new DwgHatchEllipseEdge(default, new(radius, 0), ratio, start, end, ccw);
        var line = new DwgHatchLineEdge(At(end), At(start));
        var (dxf, result) = Export(Drawing([Hatch(0x100, new() { Edges = [edge, line], BoundaryHandles = [0] },
            [new(0, default, new(0, 1), [])], 0)]));

        if (!ccw)
        {
            // A reader reflecting these endpoints about 360° rounds away the opening.
            Assert.Equal(DwgDxfSkipReason.InvalidData, Assert.Single(result.Skipped).Reason);
            Assert.DoesNotContain(dxf.Records, r => r.Type == "HATCH");
            return;
        }

        Assert.Empty(result.Skipped);
        var hatch = dxf.Single("HATCH");
        string kind = isArc ? "2" : "3";
        Assert.Equal([kind, kind, "1"], hatch.Values(72));
        Assert.Equal(hatch.Number(51, 0), hatch.Number(50, 1));
        double budget = 0.01 * Distance(line.Start, line.End);
        Assert.InRange(Distance(line.End, Reopen(hatch.Number(50))), 0, budget);
        Assert.InRange(Distance(line.Start, Reopen(hatch.Number(51, 1))), 0, budget);

        DwgPoint2D At(double parameter)
        {
            parameter = Math.IEEERemainder(parameter, Math.Tau);
            return new(radius * Math.Cos(parameter), (ccw ? 1 : -1) * radius * ratio * Math.Sin(parameter));
        }

        DwgPoint2D Reopen(double degrees) =>
            At(Math.Atan2(Math.Sin(degrees * Math.PI / 180), ratio * Math.Cos(degrees * Math.PI / 180)));

        static double Distance(DwgPoint2D a, DwgPoint2D b) => double.Hypot(a.X - b.X, a.Y - b.Y);
    }

    [Theory]
    [InlineData(1e-10, true, false)]
    [InlineData(1e-10, false, false)]
    [InlineData(1e-4, true, true)]
    [InlineData(1e-4, false, true)]
    public void WriteDrawing_RejectsShortHatchSweepsThatReadersCollapse(double end, bool isArc, bool survives)
    {
        const double radius = 1e12;
        double ratio = isArc ? 1 : 0.25;
        DwgHatchEdge edge = isArc ? new DwgHatchArcEdge(default, radius, 0, end, IsCounterClockwise: true)
            : new DwgHatchEllipseEdge(default, new(radius, 0), ratio, 0, end, IsCounterClockwise: true);
        var line = new DwgHatchLineEdge(new(radius * Math.Cos(end), radius * ratio * Math.Sin(end)), new(radius, 0));
        var (dxf, result) = Export(Drawing([Hatch(0x100, new() { Edges = [edge, line], BoundaryHandles = [0] },
            [new(0, default, new(0, 1), [])], 0)]));

        if (survives)
        {
            Assert.Empty(result.Skipped);
            var hatch = dxf.Single("HATCH");
            Assert.Equal([isArc ? "2" : "3", "1"], hatch.Values(72));
            double polar = hatch.Number(51) * Math.PI / 180;
            double parameter = Math.Atan2(Math.Sin(polar), ratio * Math.Cos(polar));
            Assert.Equal(line.Start.Y, radius * ratio * Math.Sin(parameter), 6);
        }
        else
        {
            Assert.Equal(DwgDxfSkipReason.InvalidData, Assert.Single(result.Skipped).Reason);
            Assert.DoesNotContain(dxf.Records, r => r.Type == "HATCH");
        }
    }

    [Theory]
    [InlineData(7, 8, 7 - Math.Tau, 8 - Math.Tau)]
    [InlineData(6, 7, 6, 7 - Math.Tau)] // crosses the start of the turn
    [InlineData(1, 1 + 2 * Math.Tau, 0, Math.Tau)]
    [InlineData(0.2, 0.2 + Math.Tau, 0, Math.Tau)]
    [InlineData(1.1, 1.1 + Math.Tau, 0, Math.Tau)]
    [InlineData(-1.1, -1.1 - Math.Tau, 0, Math.Tau)]
    [InlineData(1.0000000000000002, 1 + Math.Tau, 0, Math.Tau)] // same stored end as start + Tau
    [InlineData(5.3, 5.3 + Math.Tau, 0, Math.Tau)]
    [InlineData(1, 2, 1, 2)]
    [InlineData(7, 0.5, 7 - Math.Tau, 0.5)] // the end is more than a turn below the start
    [InlineData(-7, -14, Math.Tau - 7, 2 * Math.Tau - 14)]
    [InlineData(0.25, 0.25 - 2 * Math.Tau, 0, Math.Tau)]
    [InlineData(0.4, 0.4 - 2 * Math.Tau, 0, Math.Tau)] // reducing each end alone leaves a tiny gap
    [InlineData(0.2, 0.2 - 2 * Math.Tau, 0, Math.Tau)]
    [InlineData(0.4 + Math.Tau, 0.4, 0, Math.Tau)] // the start is the rounded end
    [InlineData(0.4 + 3 * Math.Tau, 0.4, 0, Math.Tau)]
    [InlineData(0.4 + 1309 * Math.Tau, 0.4, 0, Math.Tau)]
    public void WriteDrawing_KeepsEllipticalArcsStoredBeyondOneTurn(double start, double end, double expectedStart, double expectedEnd)
    {
        var (dxf, result) = Export(Drawing(
            [Entity(0x100, 0x23, "ELLIPSE", DwgEntityKind.Ellipse, [0, 0, 0, 4, 0, 0, 0.5, start, end, 0, 0, 1])]));

        Assert.Empty(result.Skipped);
        Assert.Equal(expectedStart, dxf.Single("ELLIPSE").Number(41), 12);
        Assert.Equal(expectedEnd, dxf.Single("ELLIPSE").Number(42), 12);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void WriteDrawing_KeepsPhysicalEllipseOpeningBeyondOneTurn(bool full, bool reverse)
    {
        const double radius = 1e12, first = 6.4;
        double last = first + Math.Tau - (full ? 0 : 5e-10);
        var (start, end) = reverse ? (last, first) : (first, last);
        var (dxf, result) = Export(Drawing(
            [Entity(0x100, 0x23, "ELLIPSE", DwgEntityKind.Ellipse, [0, 0, 0, radius, 0, 0, 0.5, start, end, 0, 0, 1])]));

        if (reverse)
        {
            Assert.Equal(DwgDxfSkipReason.InvalidData, Assert.Single(result.Skipped).Reason);
            Assert.DoesNotContain(dxf.Records, r => r.Type == "ELLIPSE");
            return;
        }

        Assert.Empty(result.Skipped);
        Assert.Equal(1, result.Written);
        if (full)
        {
            var ellipse = dxf.Single("ELLIPSE");
            Assert.Equal((0, Math.Tau), (ellipse.Number(41), ellipse.Number(42)));
            return;
        }

        var written = dxf.Records.Where(r => r.Type == "ELLIPSE").ToArray();
        Assert.Equal(2, written.Length);
        Assert.Equal(0x100UL, written[0].Handle);
        double chord = Distance(At(start), At(end));
        Assert.InRange(chord, 250, 260);
        Assert.InRange(Distance(At(start), At(written[0].Number(41))), 0, 0.01 * chord);
        Assert.InRange(Distance(At(end), At(written[1].Number(42))), 0, 0.01 * chord);
        Assert.Equal(written[0].Number(42), written[1].Number(41));

        static DwgPoint2D At(double t) => new(radius * Math.Cos(t), 0.5 * radius * Math.Sin(t));
        static double Distance(DwgPoint2D a, DwgPoint2D b) => double.Hypot(a.X - b.X, a.Y - b.Y);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WriteDrawing_PreservesUnicodeSeparatorsInSingleLineText(bool escapeSupplementaryCharacters)
    {
        const string label = "LEFT\u2028MIDDLE\u2029RIGHT 10°";
        var (dxf, result) = Export(Drawing([Text(0x100, label)]), escapeSupplementaryCharacters);
        Assert.Empty(result.Skipped);
        Assert.Equal(label, dxf.Single("TEXT")[1]);
    }

    [Fact]
    public void WriteDrawing_LeavesOutDeletedEntitiesThatTheFileStillHolds()
    {
        // 0x100 is listed by its block, 0x102 by the handle map; nothing lists 0x101.
        var (dxf, result) = Export(Drawing([Line(0x100, 0, 0), Line(0x101, 1, 0), Line(0x102, 2, 0)],
            blocks: [Block(Model, "*Model_Space", DwgSpace.Model, 0x100)], mapped: [Model, 0x102]));

        AssertStructure(dxf);
        Assert.Equal(2, dxf.Records.Count(r => r.Type == "LINE"));
        var skipped = Assert.Single(result.Skipped);
        Assert.Equal((0x101UL, DwgDxfSkipReason.Erased), (skipped.Handle, skipped.Reason));
    }

    [Theory]
    [InlineData(0x13, true)] // a LINE that was not decoded is still a member
    [InlineData(null, true)] // the inventory does not have it either
    [InlineData(0x2A, false)] // a DICTIONARY is not a member
    [InlineData(0x05, false)] // nor is an ENDBLK
    public void WriteDrawing_InfersErasureNextToAListedRecordThatWasNotDecoded(int? undecodedType, bool isErased)
    {
        DwgObjectInfo[] objects = undecodedType is int type
            ? [new() { Handle = 0x101, TypeCode = (ushort)type, StreamOffset = 0, SizeBytes = 1, StreamHandle = new(0, 2, 0x101), BitsStart = 0, BitsLength = 8 }] : [];
        var (_, result) = Export(Drawing([Line(0x100, 0, 0), Line(0x102, 2, 0)],
            blocks: [Block(Model, "*Model_Space", DwgSpace.Model, 0x100, 0x101)], objects: objects, mapped: [Model, 0x100, 0x101]));

        Assert.Equal(isErased, result.Skipped.Any(s => s.Handle == 0x102 && s.Reason == DwgDxfSkipReason.Erased));
        Assert.Equal(isErased ? 1 : 2, result.Written);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void WriteDrawing_RejectsForeignAttributeOwnerEvenWhenBodyIsTruncated(bool foreign, bool truncated)
    {
        var stream = new RecordBitWriter();
        AppendInsert(stream, 3, 1, 0x77);
        AppendAttribute(stream, "deleted");
        int offset = stream.BytesUsed;
        ulong owner = foreign ? 0x75UL : 0x70UL;
        if (truncated)
            new EntityRecordBuilder(2010, 0x02, handle: 0x77, ownerHandle: owner).Build().AppendTo(stream);
        else
            AppendAttribute(stream, "listed", handle: 0x77, owner: owner);
        new EntityRecordBuilder(2010, 0x06, handle: 0x72, ownerHandle: 0x70).Build().AppendTo(stream);
        AppendBlock(Door, "Door");
        AppendBlock(Model, "*Model_Space");
        var drawing = PolylineVertexOrderTests.OpenSyntheticObjectStream(stream, handles:
            [.. HandleMapTests.CheckedBlock((0x70, 0), (7, offset)), .. HandleMapTests.CheckedBlock()], magic: "AC1024");
        Assert.True(drawing.HandleMap!.IsComplete);
        Assert.Contains(drawing.Objects, o => o.Handle == 0x77);
        Assert.Equal(!truncated, drawing.Entities.Any(e => e.Handle == 0x77));

        var (insert, result) = ReopenInsert(drawing);

        (ulong?, string)[] expected = foreign ? [(0x71, "deleted")] : truncated ? [] : [(0x77, "listed")];
        Assert.Equal(expected, insert.Children.Select(e => (e.Handle, e.Value(1))));
        Assert.Equal(!foreign, result.Skipped.Any(s => s.Handle == 0x71 && s.Reason == DwgDxfSkipReason.Erased));

        void AppendBlock(ulong handle, string name)
        {
            byte[] payload = BlockTableTests.BuildBlock(2010, [(5, 0), (3, 0), (3, 0), (5, 0)],
                ownedCount: 0, insertCount: 0, name: name, handle: handle);
            stream.WriteRecord(w =>
            {
                foreach (byte value in payload) w.WriteRawByte(value);
            }, handleSizeBytes: 2);
        }
    }

    [Theory]
    [InlineData((byte)3, 1, 0x71, 0x70, true)]
    [InlineData((byte)7, 1, 0x71, 0x70, true)] // unassigned reference code, not evidence of erasure
    [InlineData((byte)3, 0, 0x71, 0x70, true)] // only the count changes; the claimed SEQEND is an ATTRIB
    [InlineData((byte)3, 1, 0, 0x70, true)] // null slot
    [InlineData((byte)3, 1, 0x72, 0x70, true)] // member slot points to SEQEND
    [InlineData((byte)3, 1, 0x74, 0x70, true)] // target does not exist
    [InlineData((byte)3, 1, 0x73, 0x70, false)] // a different, valid ATTRIB is listed
    [InlineData((byte)3, 2, 0x73, 0x70, true)] // the same valid ATTRIB is listed twice
    [InlineData((byte)3, 1, 0x76, 0x70, true)] // the listed ATTRIB belongs to a different INSERT
    [InlineData((byte)0, 0, 0, 0x75, true)] // this SEQEND belongs to another owner
    [InlineData((byte)0, 0, 0, 0x70, false)] // explicitly empty list with a valid SEQEND
    public void WriteDrawing_RequiresAConsistentAttributeListToInferErasure(byte referenceCode, byte count, ulong target,
        ulong seqEndOwner, bool retained)
    {
        var stream = new RecordBitWriter();
        AppendInsert(stream, referenceCode, count, target);
        AppendAttribute(stream, "value");
        if (target == 0x73)
            AppendAttribute(stream, "listed", handle: target);
        if (target == 0x76)
            AppendAttribute(stream, "other", handle: target, owner: 0x75);
        new EntityRecordBuilder(2010, 0x06, handle: 0x72, ownerHandle: seqEndOwner).Build().AppendTo(stream);
        var drawing = OpenAttributeDrawing(stream, HandleMapTests.CheckedBlock((0x70, 0)));
        var (insert, result) = ReopenInsert(drawing);

        var expected = new List<(ulong?, string)>();
        if (target == 0x73) expected.Add((target, "listed"));
        if (retained) expected.Add((0x71, "value"));
        Assert.Equal(expected, insert.Children.Select(a => (a.Handle, a.Value(1))));
        Assert.Equal(!retained, result.Skipped.Any(s => s.Handle == 0x71 && s.Reason == DwgDxfSkipReason.Erased));
    }

    [Theory]
    [InlineData(true, "first")]
    [InlineData(false, "later")]
    [InlineData(null, "later")] // no usable mapped offset
    public void MappedAttributeCopy_IsLinkedAndWritten(bool? mapFirst, string expected)
    {
        var stream = new RecordBitWriter();
        AppendInsert(stream, 3);
        int first = stream.BytesUsed;
        AppendAttribute(stream, "first");
        int later = stream.BytesUsed;
        AppendAttribute(stream, "later");
        new EntityRecordBuilder(2010, 0x06, handle: 0x72, ownerHandle: 0x70).Build().AppendTo(stream);
        var drawing = OpenAttributeDrawing(stream,
            HandleMapTests.CheckedBlock((0x70, 0), (1, mapFirst switch { true => first, false => later, null => 0 })));
        Assert.Equal(2, drawing.Objects.Count(o => o.Handle == 0x71));
        Assert.Single(drawing.Entities, e => e.Handle == 0x71); // the reader leaves the replaced copy out

        var insert = Assert.Single(drawing.Entities, e => e.Kind == DwgEntityKind.Insert);
        var (reopened, result) = ReopenInsert(drawing);
        Assert.Equal((expected, expected), (Assert.Single(insert.Attributes).Text, Assert.Single(reopened.Children).Value(1)));
        var skipped = Assert.Single(result.Skipped, s => s.Handle == 0x71);
        Assert.Equal(DwgDxfSkipReason.Superseded, skipped.Reason);
        Assert.Equal(drawing.Objects.Count, result.Written + result.Merged + result.Skipped.Count);
        DxfRoundTripTests.Compare(drawing, expectedEntities: 2);
    }

    private static (DxfEntity Insert, DwgDxfDrawingResult Result) ReopenInsert(DwgDocument drawing)
    {
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.WriteDrawing(drawing, stream);
        stream.Position = 0;
        return (Assert.Single(DxfReader.Read(stream).Entities, e => e.Type == "INSERT"), result);
    }

    private static DwgDocument OpenAttributeDrawing(RecordBitWriter stream, byte[] map)
    {
        // Here the DXF writer, not the document reader, decides whether to recover an attribute.
        var decoded = PolylineVertexOrderTests.OpenSyntheticObjectStream(stream,
            handles: [.. map, .. HandleMapTests.CheckedBlock()], magic: "AC1024");
        return Drawing(decoded.Entities.ToArray(), blocks:
            [Block(Model, "*Model_Space", DwgSpace.Model, 0x70), Block(Door, "Door", DwgSpace.BlockDefinition)],
            objects: decoded.Objects.ToArray(), handleMap: decoded.HandleMap);
    }

    internal static void AppendInsert(RecordBitWriter stream, byte referenceCode, byte count = 1, ulong target = 0x71,
        int year = 2010, byte mode = 0)
    {
        var record = new EntityRecordBuilder(year, 0x07, handle: 0x70, ownerHandle: Model, entityMode: mode);
        var body = record.Body;
        for (int i = 0; i < 3; i++) body.WriteTwoBits(2); // insertion at origin
        body.WriteTwoBits(3); // unit scale
        for (int i = 0; i < 3; i++) body.WriteTwoBits(2); // rotation, normal X and Y
        body.WriteTwoBits(1); // normal Z
        body.WriteBit(true); // attributes follow
        body.WriteTwoBits(1);
        body.WriteRawByte(count);
        record.AddHandle(5, Door);
        if (referenceCode != 0)
        {
            record.AddHandle(referenceCode, target);
            if (count == 2) record.AddHandle(referenceCode, target);
        }
        record.AddHandle(3, 0x72).Build().AppendTo(stream);
    }

    internal static void AppendAttribute(RecordBitWriter stream, string value, ulong handle = 0x71, ulong owner = 0x70,
        int year = 2010)
    {
        var record = new EntityRecordBuilder(year, 0x02, handle: handle, ownerHandle: owner);
        var body = record.Body;
        body.WriteRawByte(0xFF); // omit all optional text placement fields
        body.WriteRawDouble(0);
        body.WriteRawDouble(0);
        body.WriteBit(true); // default extrusion
        body.WriteBit(true); // zero thickness
        body.WriteRawDouble(2); // height
        body.WriteRawByte(0); // version
        if (year >= 2018)
            body.WriteRawByte(1); // single line
        body.WriteTwoBits(2); // field length
        body.WriteRawByte(0); // flags
        body.WriteBit(false); // unlocked position
        record.AddString(value).AddString("TAG").AddHandle(5, 0).Build().AppendTo(stream);
    }

    [Theory]
    [InlineData((byte)7)] // unreadable forward reference, but both ATTRIB records name the INSERT
    [InlineData((byte)3)] // the readable reference sets the prefix, even when the other ATTRIB is found first
    public void RecoveredAttribute_ReadsBackWithItsInsert(byte referenceCode)
    {
        var stream = new RecordBitWriter();
        AppendInsert(stream, referenceCode);
        int recoveredOffset = stream.BytesUsed;
        AppendAttribute(stream, "recovered", handle: 0x73);
        AppendAttribute(stream, "value");
        new EntityRecordBuilder(2010, 0x06, handle: 0x72, ownerHandle: 0x70).Build().AppendTo(stream);
        var drawing = OpenAttributeDrawing(stream, referenceCode == 7 ? HandleMapTests.CheckedBlock((0x70, 0))
            : HandleMapTests.CheckedBlock((0x70, 0), (3, recoveredOffset)));
        var insert = Assert.Single(drawing.Entities, e => e.Kind == DwgEntityKind.Insert);
        Assert.Equal(referenceCode == 7 ? [] : [0x71UL], insert.Attributes.Select(a => a.Handle));
        DxfRoundTripTests.Compare(drawing, expectedEntities: 3);
    }

    [Fact]
    public void WriteDrawing_LeavesOutDeletedEntitiesOfSpacesWhoseEntitiesAreAllDeleted()
    {
        // The blocks list nothing and the handle map lists none of the lines.
        var blocks = new[]
        {
            Block(Model, "*Model_Space", DwgSpace.Model), Block(Paper, "*Paper_Space", DwgSpace.Paper),
            Block(Sheet, "*Paper_Space", DwgSpace.Paper), Block(Door, "Door", DwgSpace.BlockDefinition),
        };
        DwgEntity[] lines = [Line(0x100, 0, 0, owner: Model), Line(0x101, 0, 0, owner: Paper),
            Line(0x102, 0, 0, owner: Sheet), Line(0x103, 0, 0, owner: Door)];

        var (dxf, result) = Export(Drawing(lines, blocks: blocks, mapped: [Model, Paper, Sheet, Door]));

        AssertStructure(dxf);
        Assert.Equal(0, result.Written);
        Assert.DoesNotContain(dxf.Records, r => r.Type == "LINE");
        Assert.Equal([0x100UL, 0x101UL, 0x102UL, 0x103UL], result.Skipped.Select(s => s.Handle!.Value));
        Assert.All(result.Skipped, s => Assert.Equal(DwgDxfSkipReason.Erased, s.Reason));

        // Without a handle map nothing tells that they are deleted.
        Assert.Equal(4, Export(Drawing(lines, blocks: blocks)).Result.Written);
    }

    [Fact]
    public void WriteDrawing_KeepsRecoveredEntitiesWithAnIncompleteHandleMap()
    {
        var block = Block(Model, "*Model_Space", DwgSpace.Model);
        DwgEntity[] lines = [Line(0x100, 0, 0, owner: Model), Line(0x101, 2, 0, owner: Model)];
        byte[] first = HandleMapTests.CheckedBlock((Model, 0), (0x100 - Model, 30));
        byte[] second = HandleMapTests.CheckedBlock((0x101, 70));
        byte[] end = HandleMapTests.CheckedBlock();
        var complete = DwgHandleMap.Parse([.. first, .. second, .. end]);
        var (control, _) = Export(Drawing(lines, blocks: [block], handleMap: complete));
        foreach (byte[] data in new byte[][] { [.. first, .. second[..^1]], first, [.. first, .. end[..^1], (byte)(end[^1] ^ 1)] })
        {
            var partial = DwgHandleMap.Parse(data);
            Assert.Contains(partial.Entries, e => e.Handle == 0x100);
            Assert.DoesNotContain(partial.Entries, e => e.Handle == 0x101);
            var (dxf, result) = Export(Drawing(lines, blocks: [block], handleMap: partial));
            Assert.Empty(result.Skipped);
            Assert.Equal(2, result.Written);
            Assert.Equal(control.Records.Where(r => r.Type == "LINE").Select(r => (r.Handle, r.Number(10))),
                dxf.Records.Where(r => r.Type == "LINE").Select(r => (r.Handle, r.Number(10))));
        }
    }

    [Fact]
    public void WriteDrawing_KeepsModelGeometryWhenNoOwnerListWasRead()
    {
        var (dxf, result) = Export(Drawing([Line(0x100, 0, 0), Line(0x101, 2, 0)], mapped: [0x100]));
        Assert.Empty(result.Skipped);
        Assert.Equal(2, result.Written);
        Assert.Equal(2, dxf.Records.Single(r => r.Type == "LINE" && r.Handle == 0x101).Number(10));
    }

    [Fact]
    public void WriteDrawing_WritesTheObliqueAngleWithTheCommonDimensionGroups()
    {
        var (dxf, _) = Export(Drawing([Entity(0x100, 0x15, "DIMENSION_LINEAR", DwgEntityKind.Dimension,
            dimension: new DwgDimensionData { RotationRadians = 0, ExtensionLineAngleRadians = Math.PI / 4 })]));

        var dimension = dxf.Single("DIMENSION");
        Assert.Equal(45, dimension.Number(52), 12);
        // The DXF reader of Autodesk Navisworks does not open a file that has it after the subclass marker of the aligned dimension.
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

    private static (Dxf Dxf, DwgDxfDrawingResult Result) Export(DwgDocument document, bool escapeSupplementaryCharacters = false)
    {
        using var stream = new MemoryStream();
        var result = escapeSupplementaryCharacters ? DwgDxfExporter.WriteDrawing(document, stream, true)
            : DwgDxfExporter.WriteDrawing(document, stream);
        return (new Dxf(new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(stream.ToArray())), result);
    }

    internal static DwgDocument Drawing(DwgEntity[] entities, DwgBlockInfo[]? blocks = null, DwgLayoutInfo[]? layouts = null,
        DwgLayerInfo[]? layers = null, DwgLinetypeInfo[]? linetypes = null, DwgTextStyleInfo[]? styles = null,
        DwgHeaderVariables? header = null, DwgObjectInfo[]? objects = null, ulong[]? mapped = null, DwgHandleMap? handleMap = null) =>
        new("synthetic.dwg", new DwgFileHeader
        {
            Version = new DwgVersionInfo { Magic = "AC1032", Release = "R2018", Year = 2018, Family = DwgContainerFamily.R2004Family },
            MaintenanceVersion = 0,
            PreviewOffset = 0,
            Codepage = 30,
        }, entities, headerVariables: header, layers: layers, blocks: blocks, layouts: layouts, linetypes: linetypes,
            textStyles: styles, objects: objects,
            handleMap: handleMap ?? (mapped is null ? null : new DwgHandleMap
            {
                Entries = [.. mapped.Select(h => new DwgHandleMapEntry(h, 0))], IsComplete = true,
            }));

    internal static DwgBlockInfo Block(ulong handle, string name, DwgSpace space, params ulong[] entities) =>
        new() { Handle = handle, Name = name, Space = space, OwnedEntityHandles = entities, HasOwnedEntityList = true };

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

    private static DwgTextStyleInfo NotesStyle => new() { Handle = 0x17, Name = "Notes", FontFile = "txt", WidthFactor = 1 };

    private static DwgEntity Text(ulong handle, string text, ulong? style = null) => new()
    {
        TextStyleHandle = style,
        Handle = handle,
        TypeCode = 1,
        TypeName = "TEXT",
        Kind = DwgEntityKind.Text,
        Geometry = [0, 0, 0, 2.5, 0, 1, 0, 0, 0],
        TextPlacement = new(new(0, 0, 0), null, 0, 0),
        Text = text,
        ColorIndex = 256,
    };

    private static DwgEntity MText(ulong handle, string text, ulong? style = null) => new()
    {
        TextStyleHandle = style,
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
        private bool _inReactors;

        public string Type { get; } = type;

        public string Section { get; } = section;

        public ulong Handle => _groups.Find(g => g.Code == (Type == "DIMSTYLE" ? 105 : 5)).Value is { } handle && Section != "CLASSES"
            ? ulong.Parse(handle, NumberStyles.HexNumber, CultureInfo.InvariantCulture)
            : 0;

        public string this[int code] => _groups.First(g => g.Code == code).Value;

        public bool Has(int code) => _groups.Exists(g => g.Code == code);

        public List<string> Values(int code) => [.. _groups.Where(g => g.Code == code).Select(g => g.Value)];

        public int IndexOf(int code, string value) => _groups.FindIndex(g => g.Code == code && g.Value.StartsWith(value, StringComparison.Ordinal));

        public double Number(int code, int index = 0) => double.Parse(Values(code)[index], CultureInfo.InvariantCulture);

        /// <summary>The objects that the entity notifies. They have the same group code as the owner, but come before it.</summary>
        public List<ulong> Reactors { get; } = [];

        public void Add(int code, string value)
        {
            if (code == 102)
            {
                Assert.Equal(_inReactors ? "}" : "{ACAD_REACTORS", value);
                _inReactors = !_inReactors;
            }
            else if (_inReactors)
            {
                Assert.Equal(330, code);
                Reactors.Add(ulong.Parse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            }
            else
            {
                _groups.Add((code, value));
            }
        }
    }
}
