using DwgIO.Dxf;
using DwgIO.Internal.Parsing;
using DwgIO.Model;
using DwgIO.Scene;
using Xunit;
using static DwgIO.Tests.PolylineVertexOrderTests;

namespace DwgIO.Tests;

public class ErasedEntityTests
{
    [Theory]
    [InlineData(2013, "AC1027", true)]
    [InlineData(2018, "AC1032", true)]
    [InlineData(2004, "AC1018", false)]
    [InlineData(2010, "AC1024", false)]
    public void CompleteMap_FiltersUnlistedLinesOnlyInSupportedReleases(int year, string magic, bool filters)
    {
        var stream = NewObjectStream();
        var rows = new List<(ulong, int)>();
        if (filters)
            rows.Add((0x40, AppendBlock(stream, 0x40, "*Model_Space", [(3, 0x50), (3, 0x52)], year)));
        int first = Line(stream, year, 0x50, 1);
        Line(stream, year, 0x51, 2);
        int last = Line(stream, year, 0x52, 3);
        var doc = OpenSyntheticObjectStream(stream, strict: true, Map([.. rows, (0x50UL, first), (0x52UL, last)]), magic);

        Assert.True(doc.HandleMap!.IsComplete);
        Assert.Equal(filters ? [0x40UL, 0x50UL, 0x51UL, 0x52UL] : [0x50UL, 0x51UL, 0x52UL], doc.Objects.Select(o => o.Handle));
        Assert.Equal(filters ? [0x50UL, 0x52UL] : [0x50UL, 0x51UL, 0x52UL], doc.Entities.Select(e => e.Handle));
        Assert.Equal(filters ? [1d, 3d] : [1d, 2d, 3d], doc.Entities.Select(e => e.Geometry![0]));
        Assert.Empty(doc.Diagnostics);
        if (filters)
        {
            using var output = new MemoryStream();
            var report = DwgDxfExporter.WriteDrawing(doc, output);
            Assert.Equal(2, report.Written);
            Assert.DoesNotContain(report.Skipped, skip => skip.Handle == 0x51);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CompleteButUnreliableMap_KeepsRecoveredLineAndStillUsesMappedCopy(bool duplicateRow)
    {
        var stream = NewObjectStream();
        int block = AppendBlock(stream, 0x40, "*Model_Space", [(3, 0x50)]);
        int mapped = Line(stream, 2018, 0x50, 1);
        Line(stream, 2018, 0x50, 9);
        Line(stream, 2018, 0x51, 2);
        byte[] handles = Map((0x40, block), (0x50, mapped), duplicateRow ? (0x50UL, mapped) : (0x52UL, 0));

        var doc = OpenSyntheticObjectStream(stream, handles: handles);

        Assert.True(doc.HandleMap!.IsComplete);
        Assert.Equal([0x50UL, 0x51UL], doc.Entities.Select(e => e.Handle));
        Assert.Equal([1d, 2d], doc.Entities.Select(e => e.Geometry![0]));
        Assert.Contains(doc.Diagnostics, message => message.Contains(duplicateRow ? "duplicate" : "unreached", StringComparison.Ordinal));
        Assert.Throws<DwgException>(() => OpenSyntheticObjectStream(stream, strict: true, handles));
        using var output = new MemoryStream();
        var report = DwgDxfExporter.WriteDrawing(doc, output);
        output.Position = 0;
        Assert.Equal([1d, 2d], DxfReader.Read(output).Entities.Where(e => e.Type == "LINE").Select(e => e.Point(10).X));
        Assert.DoesNotContain(report.Skipped, skip => skip.Handle == 0x51);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ListedHandle_UsesMappedCopyOrFallsBackToLastCopy(bool mappedOffsetUsable)
    {
        var stream = NewObjectStream();
        int first = Line(stream, 2018, 0x50, 1);
        Line(stream, 2018, 0x50, 2);
        int last = Line(stream, 2018, 0x51, 3);
        var doc = OpenSyntheticObjectStream(stream, handles: Map((0x50, mappedOffsetUsable ? first : 0), (0x51, last)));

        Assert.Equal([0x50UL, 0x50UL, 0x51UL], doc.Objects.Select(o => o.Handle));
        Assert.Equal(mappedOffsetUsable ? [1d, 3d] : [2d, 3d], doc.Entities.Select(e => e.Geometry![0]));
        Assert.Empty(doc.ErasedEntityHandles);
    }

    [Theory]
    [InlineData("cut off", "truncated")]
    [InlineData("bad CRC", "fails its checksum")]
    [InlineData("unreadable pair", "unreadable delta pair")]
    [InlineData("negative offset", "negative offset")]
    [InlineData("size zero", null)]
    [InlineData("no end block", "without an empty end block")]
    [InlineData("empty", null)]
    public void IncompleteMap_KeepsAllEntitiesAndReportsOneSummary(string damage, string? parseDiagnostic)
    {
        var stream = NewObjectStream();
        int first = Line(stream, 2018, 0x50, 1);
        Line(stream, 2018, 0x51, 2);
        Line(stream, 2018, 0x52, 3);
        byte[] block = HandleMapTests.CheckedBlock((0x50, first));
        byte[] end = HandleMapTests.Block();
        byte[] handles = damage switch
        {
            "cut off" => [.. block, .. end[..^1]],
            "bad CRC" => [.. block, .. end[..^1], (byte)(end[^1] ^ 1)],
            "unreadable pair" => [.. block, .. HandleMapTests.Block(0x81), .. end],
            "negative offset" => [.. block, .. HandleMapTests.CheckedBlock((0x53, -1)), .. end],
            "size zero" => [.. block, 0, 0],
            "no end block" => block,
            "empty" => end,
            _ => throw new ArgumentOutOfRangeException(nameof(damage)),
        };
        var doc = OpenSyntheticObjectStream(stream, handles: handles);

        Assert.False(doc.HandleMap!.IsComplete);
        Assert.Equal([0x50UL, 0x51UL, 0x52UL], doc.Entities.Select(e => e.Handle));
        int unlisted = damage == "empty" ? 3 : 2;
        Assert.Equal($"handle map: incomplete; {unlisted} entities it does not list are kept and may be erased",
            Assert.Single(doc.Diagnostics, d => d.StartsWith("handle map: incomplete;", StringComparison.Ordinal)));
        if (parseDiagnostic is not null)
            Assert.Contains(doc.Diagnostics, d => d.Contains(parseDiagnostic, StringComparison.Ordinal));
        Assert.Throws<DwgException>(() => OpenSyntheticObjectStream(stream, strict: true, handles));
    }

    [Theory]
    [InlineData(false)] // decoding disabled with unlisted entities in the inventory
    [InlineData(true)] // every entity is listed
    public void IncompleteMap_SummaryRequiresEntityDecodingAndAnUnlistedEntity(bool allListed)
    {
        var stream = NewObjectStream();
        int first = Line(stream, 2018, 0x50, 1);
        int last = Line(stream, 2018, 0x51, 2);
        byte[] handles = [.. HandleMapTests.CheckedBlock((0x50, first)),
            .. (allListed ? HandleMapTests.CheckedBlock((0x51, last)) : []), 0, 0];
        var doc = OpenSyntheticObjectStream(stream, strict: true, handles, readEntities: allListed);

        Assert.False(doc.HandleMap!.IsComplete);
        Assert.Equal(2, doc.Objects.Count);
        Assert.Equal(allListed ? 2 : 0, doc.Entities.Count);
        Assert.Empty(doc.Diagnostics);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingOrEncryptedMap_KeepsAllEntitiesWithoutAnErasureSummary(bool encrypted)
    {
        var stream = NewObjectStream();
        int first = Line(stream, 2018, 0x50, 1);
        Line(stream, 2018, 0x51, 2);
        var doc = OpenSyntheticObjectStream(stream, strict: !encrypted,
            handles: encrypted ? Map((0x50, first)) : null, encryptedHandles: encrypted);

        Assert.Null(doc.HandleMap);
        Assert.Equal([0x50UL, 0x51UL], doc.Entities.Select(e => e.Handle));
        if (encrypted)
            Assert.Contains("encrypted", Assert.Single(doc.Diagnostics), StringComparison.Ordinal);
        else
            Assert.Empty(doc.Diagnostics);
    }

    [Fact]
    public void MapOverEntryLimit_KeepsEntitiesAndReportsOnlyTheReadFailure()
    {
        var stream = NewObjectStream();
        Line(stream, 2018, 0x50, 1);
        Line(stream, 2018, 0x51, 2);

        var doc = OpenSyntheticObjectStream(stream, handles: Map((0x60, 0), (0x61, 0), (0x62, 0)), maxObjectCount: 2);

        Assert.Null(doc.HandleMap);
        Assert.Equal([0x50UL, 0x51UL], doc.Entities.Select(e => e.Handle));
        Assert.Contains("exceeds the entry cap", Assert.Single(doc.Diagnostics), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("missing block", false)]
    [InlineData("unlisted block", false)]
    [InlineData("missing member", false)]
    [InlineData("foreign member", false)]
    [InlineData("misplaced member", false)]
    [InlineData("intact", true)]
    [InlineData("empty", true)]
    public void UnlistedLine_IsErasedOnlyWhenItsBlockCanProveOmission(string list, bool erased)
    {
        var stream = NewObjectStream();
        var rows = new List<(ulong, int)>();
        if (list != "missing block")
        {
            var owned = list switch
            {
                "missing member" => new (byte, ulong)[] { (3, 0x50), (3, 0x99) },
                "empty" => [],
                _ => [(3, 0x50)],
            };
            int block = AppendBlock(stream, 0x40, "*Model_Space", owned);
            if (list != "unlisted block")
                rows.Add((0x40, block));
        }
        rows.Add((0x50, Line(stream, 2018, 0x50, 1, owner: 0x41,
            mode: list == "foreign member" ? (byte)0 : list == "misplaced member" ? (byte)1 : (byte)2)));
        Line(stream, 2018, 0x51, 2);

        var doc = OpenSyntheticObjectStream(stream, strict: true, handles: Map([.. rows]));

        Assert.Equal(erased ? [1d] : [1d, 2d], doc.Entities.Select(e => e.Geometry![0]));
        Assert.Equal(erased, doc.ErasedEntityHandles.Contains(0x51));
        using var output = new MemoryStream();
        var result = DwgDxfExporter.WriteDrawing(doc, output);
        output.Position = 0;
        var lines = DxfReader.Read(output).Entities.Where(e => e.Type == "LINE").ToArray();
        Assert.Equal(!erased, lines.Any(e => e.Handle == 0x51 && e.Point(10).X == 2));
        Assert.DoesNotContain(result.Skipped, skip => skip.Handle == 0x51);
    }

    [Theory]
    [InlineData(2013, "AC1027", "intact", true)]
    [InlineData(2018, "AC1032", "intact", true)]
    [InlineData(2018, "AC1032", "listed by the second sheet", false)]
    [InlineData(2018, "AC1032", "incomplete second list", false)]
    [InlineData(2018, "AC1032", "unreadable second sheet", false)]
    [InlineData(2013, "AC1027", "second sheet not in the map", false)]
    [InlineData(2018, "AC1032", "second sheet not in the map", false)]
    [InlineData(2018, "AC1032", "second sheet missing", false)]
    [InlineData(2018, "AC1032", "unreadable second layout", false)]
    [InlineData(2013, "AC1027", "dictionary names unlisted layout", false)]
    [InlineData(2018, "AC1032", "dictionary names unlisted layout", false)]
    [InlineData(2018, "AC1032", "dictionary names missing layout", false)]
    [InlineData(2018, "AC1032", "dictionary names unreadable layout", false)]
    [InlineData(2018, "AC1032", "dictionary omits unlisted layout", true)]
    [InlineData(2013, "AC1027", "Model layout names unlisted paper block", false)]
    [InlineData(2018, "AC1032", "Model layout names unlisted paper block", false)]
    [InlineData(2018, "AC1032", "Model layout names mapped paper block", false)]
    [InlineData(2018, "AC1032", "Model layout has no resolved block", false)]
    [InlineData(2018, "AC1032", "deleted sheet with a layout not in the map", true)]
    [InlineData(2018, "AC1032", "deleted sheet with a replaced layout", true)]
    public void UnlistedPaperLine_IsErasedOnlyWhenTheListsOfAllSheetsOmitIt(int year, string magic, string list, bool erased)
    {
        var stream = NewObjectStream();
        var rows = new List<(ulong, int)> { (0x41, AppendBlock(stream, 0x41, "*Paper_Space", [(3, 0x50)], year)) };
        bool secondBlockUnlisted = list is "second sheet not in the map" or "dictionary names unlisted layout"
            or "dictionary omits unlisted layout" or "Model layout names unlisted paper block";
        bool secondLayoutNamedModel = list is "Model layout names unlisted paper block" or "Model layout names mapped paper block";
        if (list != "second sheet missing")
        {
            int second = AppendBlock(stream, 0x43, "*Paper_Space0", list switch
            {
                "listed by the second sheet" or "second sheet not in the map" or "unreadable second sheet"
                    or "dictionary names unlisted layout" or "dictionary omits unlisted layout"
                    or "Model layout names unlisted paper block"
                    => [(3, 0x52), (3, 0x51)],
                "incomplete second list" => [(3, 0x52), (3, 0x99)],
                _ => [(3, 0x52)],
            }, year, unreadable: list == "unreadable second sheet");
            if (!secondBlockUnlisted)
                rows.Add((0x43, second));
        }
        if (list.StartsWith("deleted sheet", StringComparison.Ordinal))
            AppendBlock(stream, 0x45, "*Paper_Space1", [(3, 0x51)], year);

        if (list != "Model layout has no resolved block")
            rows.Add((0x40, AppendBlock(stream, 0x40, "*Model_Space", [], year)));
        rows.Add((0x60, AppendLayout(stream, year, 0x60, 0x40, "Model")));
        rows.Add((0x61, AppendLayout(stream, year, 0x61, 0x41)));
        if (list == "deleted sheet with a replaced layout")
            AppendLayout(stream, year, 0x62, 0x45);
        if (list != "dictionary names missing layout")
        {
            int secondLayout = AppendLayout(stream, year, 0x62, 0x43, name: secondLayoutNamedModel ? "Model" : "Sheet2",
                unreadable: list is "unreadable second layout" or "dictionary names unreadable layout");
            if (!list.StartsWith("dictionary", StringComparison.Ordinal))
                rows.Add((0x62, secondLayout));
        }
        if (list == "deleted sheet with a layout not in the map")
            AppendLayout(stream, year, 0x63, 0x45);
        if (list.StartsWith("dictionary", StringComparison.Ordinal))
        {
            rows.Add((0x1A, AppendDictionary(stream, year, 0x1A, 0, [("ACAD_LAYOUT", 0x1B)])));
            (string, ulong)[] entries = list == "dictionary omits unlisted layout"
                ? [("Sheet1", 0x61)] : [("Sheet1", 0x61), ("Sheet2", 0x62)];
            rows.Add((0x1B, AppendDictionary(stream, year, 0x1B, 0x1A, entries)));
        }
        rows.Add((0x50, Line(stream, year, 0x50, 1, mode: 1)));
        Line(stream, year, 0x51, 2, mode: 1);
        rows.Add((0x52, Line(stream, year, 0x52, 3, mode: 1)));

        var doc = OpenSyntheticObjectStream(stream, handles: Map([.. rows]), magic: magic);

        if (list.StartsWith("dictionary", StringComparison.Ordinal))
        {
            var dictionary = Assert.IsType<DictionaryRecord>(doc.SymbolTables.FindNamedDictionary("ACAD_LAYOUT"));
            Assert.Equal(list == "dictionary omits unlisted layout" ? null : (ulong?)0x62, dictionary.Find("Sheet2")?.Target);
        }
        Assert.All(doc.Blocks, block => Assert.Equal(block.Handle == 0x40 ? DwgSpace.Model : DwgSpace.Paper, block.Space));
        if (secondLayoutNamedModel)
        {
            var layout = Assert.Single(doc.Layouts, layout => layout.Handle == 0x62);
            Assert.Equal(0x43UL, layout.BlockHeaderHandle);
            Assert.True(layout.IsModelSpace); // The parsed name is not proof of its target's space.
        }
        double[] expected = erased ? [1, 3] : [1, 2, 3];
        Assert.Equal(expected, doc.Entities.Select(e => e.Geometry![0]));
        Assert.Equal(list is "listed by the second sheet" or "unreadable second sheet" or "unreadable second layout"
            or "dictionary names unreadable layout",
            doc.Diagnostics.Count > 0);
        using var output = new MemoryStream();
        Assert.Equal(expected.Length, DwgDxfExporter.WriteDrawing(doc, output).WrittenByType["LINE"]);
        output.Position = 0;
        var dxf = DxfReader.Read(output);
        var lines = dxf.Entities.Concat(dxf.Blocks.Values.SelectMany(b => b.Entities))
            .Where(e => e.Type == "LINE").OrderBy(e => e.Handle).ToList();
        Assert.Equal(expected, lines.Select(e => e.Point(10).X));
        if (list is "listed by the second sheet" or "second sheet not in the map" or "dictionary names unlisted layout"
            or "Model layout names unlisted paper block")
        {
            Assert.Equal(0x43UL, doc.Entities.Single(e => e.Handle == 0x51).OwnerHandle);
            Assert.Equal(0x43UL, lines.Single(e => e.Handle == 0x51).Owner);
        }
    }

    [Theory]
    [InlineData(2018, "AC1032", 0x41UL, 2, 0, true)]
    [InlineData(2018, "AC1032", 0x43UL, 2, 0, false)]
    [InlineData(2018, "AC1032", 0x44UL, 2, 0, false)]
    [InlineData(2018, "AC1032", 0UL, 2, 0, true)]
    [InlineData(2013, "AC1027", 0x41UL, 2, 0x43, false)] // unlisted nonactive sheet
    [InlineData(2018, "AC1032", 0x41UL, 2, 0x43, false)]
    [InlineData(2018, "AC1032", 0x41UL, 2, 0x44, false)] // missing record
    [InlineData(2018, "AC1032", 0x41UL, 2, 0x50, false)] // wrong record type
    [InlineData(2018, "AC1032", 0x41UL, 8, 0, false)] // invalid relative reference from handle 1
    [InlineData(2018, "AC1032", 0x41UL, 2, 0x42, true)] // mapped block definition
    public void UnlistedPaperLine_RequiresTheMappedControlsSheetReferencesToBeResolved(
        int year, string magic, ulong activeSheet, byte code, ulong ordinaryRecord, bool erased)
    {
        var stream = NewObjectStream();
        int control = stream.BytesUsed;
        byte[] payload = BlockTableTests.BuildControl(year, 1, (code, ordinaryRecord), (3, 0x40), (3, activeSheet));
        stream.WriteRecord(writer =>
        {
            foreach (byte value in payload)
                writer.WriteRawByte(value);
        }, handleSizeBytes: 2);
        int model = AppendBlock(stream, 0x40, "*Model_Space", [], year);
        int firstSheet = AppendBlock(stream, 0x41, "*Paper_Space", [(3, 0x50)], year);
        int definition = AppendBlock(stream, 0x42, "Detail", [], year);
        AppendBlock(stream, 0x43, "*Paper_Space0", [(3, 0x51)], year);
        int firstLayout = AppendLayout(stream, year, 0x61, 0x41, "Sheet1");
        AppendLayout(stream, year, 0x62, 0x43, "Sheet2");
        int firstLine = Line(stream, year, 0x50, 1, mode: 1);
        Line(stream, year, 0x51, 2, mode: 1);
        byte[] handles = Map((0x01, control), (0x40, model), (0x41, firstSheet), (0x42, definition),
            (0x50, firstLine), (0x61, firstLayout));

        var doc = OpenSyntheticObjectStream(stream, strict: true, handles, magic);

        Assert.True(doc.HandleMap!.IsComplete);
        Assert.True(doc.BlockTable.Control!.IsComplete);
        Assert.Equal(activeSheet, doc.BlockTable.Control.PaperSpace!.Value.Target);
        Assert.Equal(erased, doc.ErasedEntityHandles.Contains(0x51));
        AssertPaperLines(doc, erased);
    }

    [Theory]
    [InlineData(2013, "AC1027", "readable root", true, false)]
    [InlineData(2018, "AC1032", "readable root", true, false)]
    [InlineData(2013, "AC1027", "readable root", false, false)]
    [InlineData(2018, "AC1032", "readable root", false, false)]
    [InlineData(2013, "AC1027", "unreadable root", true, false)]
    [InlineData(2018, "AC1032", "unreadable root", true, false)]
    [InlineData(2013, "AC1027", "unreadable root", false, false)]
    [InlineData(2018, "AC1032", "unreadable root", false, false)]
    [InlineData(2018, "AC1032", "missing dictionary", true, false)]
    [InlineData(2018, "AC1032", "unreadable dictionary", true, false)]
    [InlineData(2018, "AC1032", "dictionary omits second sheet", true, true)]
    [InlineData(2018, "AC1032", "unreadable header", true, false)]
    public void UnlistedPaperLine_RequiresTheHeaderLayoutDictionaryToBeChecked(
        int year, string magic, string scenario, bool readHeader, bool erased)
    {
        var stream = NewObjectStream();
        bool readableRoot = scenario is "readable root" or "unreadable header";
        int root = AppendDictionary(stream, year, 0x0C, 0, [("ACAD_LAYOUT", 0x1B)], unreadable: !readableRoot);
        var rows = new List<(ulong, int)>
        {
            (0x0C, root),
            (0x1B, AppendDictionary(stream, year, 0x1B, 0x0C, [("Sheet1", 0x61)])),
        };
        if (scenario != "missing dictionary")
        {
            (string, ulong)[] entries = erased ? [("Sheet1", 0x61)] : [("Sheet1", 0x61), ("Sheet2", 0x62)];
            rows.Add((0x1A, AppendDictionary(stream, year, 0x1A, 0x0C, entries, scenario == "unreadable dictionary")));
        }
        rows.Add((0x40, AppendBlock(stream, 0x40, "*Model_Space", [], year)));
        rows.Add((0x41, AppendBlock(stream, 0x41, "*Paper_Space", [(3, 0x50)], year)));
        AppendBlock(stream, 0x43, "*Paper_Space0", [(3, 0x51)], year);
        rows.Add((0x61, AppendLayout(stream, year, 0x61, 0x41, "Sheet1")));
        AppendLayout(stream, year, 0x62, 0x43, "Sheet2");
        rows.Add((0x50, Line(stream, year, 0x50, 1, mode: 1)));
        Line(stream, year, 0x51, 2, mode: 1);
        Line(stream, year, 0x53, 3, mode: 2);

        byte[] header = scenario == "unreadable header" ? [0] : HeaderLayoutTests.BuildHeader(year, new());
        var doc = OpenSyntheticObjectStream(stream, strict: scenario == "readable root", handles: Map([.. rows]),
            magic: magic, header: header, readHeader: readHeader);

        Assert.True(doc.HandleMap!.IsComplete);
        Assert.Equal(readHeader && scenario != "unreadable header" ? (ulong?)0x1A : null,
            doc.HeaderVariables?.Handles.LayoutsDictionary);
        if (!readableRoot)
        {
            Assert.Null(doc.SymbolTables.NamedObjects);
            Assert.Contains(doc.Diagnostics, diagnostic => diagnostic.StartsWith("DICTIONARY C @", StringComparison.Ordinal));
        }
        else
        {
            Assert.Equal(0x1BUL, doc.SymbolTables.NamedObjects!.Find("ACAD_LAYOUT")!.Value.Target);
        }
        Assert.Contains(0x53UL, doc.ErasedEntityHandles); // model-space erasure does not need the layout dictionary
        Assert.Equal(erased, doc.ErasedEntityHandles.Contains(0x51));
        AssertPaperLines(doc, erased);
    }

    private static void AssertPaperLines(DwgDocument doc, bool erased)
    {
        double[] expected = erased ? [1] : [1, 2];
        Assert.Equal(expected, doc.Entities.Select(e => e.Geometry![0]));
        using var output = new MemoryStream();
        Assert.Equal(expected.Length, DwgDxfExporter.WriteDrawing(doc, output).WrittenByType["LINE"]);
        output.Position = 0;
        var dxf = DxfReader.Read(output);
        var lines = dxf.Entities.Concat(dxf.Blocks.Values.SelectMany(b => b.Entities))
            .Where(e => e.Type == "LINE").OrderBy(e => e.Handle);
        Assert.Equal(expected, lines.Select(e => e.Point(10).X));
        if (!erased)
        {
            Assert.Equal(0x43UL, doc.Entities.Single(e => e.Handle == 0x51).OwnerHandle);
            Assert.Equal(0x43UL, lines.Single(e => e.Handle == 0x51).Owner);
        }
    }

    [Theory]
    [InlineData(2004, "AC1018", false)]
    [InlineData(2004, "AC1018", true)]
    [InlineData(2010, "AC1024", false)]
    [InlineData(2010, "AC1024", true)]
    public void IncompleteMap_IsNotSummarizedOutsideR2013AndR2018(int year, string magic, bool zeroSizeBlock)
    {
        var stream = NewObjectStream();
        Line(stream, year, 0x50, 1);
        Line(stream, year, 0x51, 2);
        byte[] handles = zeroSizeBlock ? [0, 0] : HandleMapTests.Block();

        var doc = OpenSyntheticObjectStream(stream, strict: true, handles, magic);

        Assert.False(doc.HandleMap!.IsComplete);
        Assert.Equal([0x50UL, 0x51UL], doc.Entities.Select(e => e.Handle));
    }

    [Theory]
    [InlineData(0x40UL, (byte)0, true)]
    [InlineData(0x40UL, (byte)2, true)]
    [InlineData(0x60UL, (byte)0, false)] // the ENDBLK of another block
    public void UnlistedLine_IsErasedOnlyWhenTheEndOfTheBlockIsItsOwn(ulong endOwner, byte mode, bool erased)
    {
        var stream = NewObjectStream();
        int model = AppendBlock(stream, 0x40, "*Model_Space", [(3, 0x50)], endBlock: 0x5F);
        int live = Line(stream, 2018, 0x50, 1);
        Line(stream, 2018, 0x51, 2);
        int end = stream.BytesUsed;
        new EntityRecordBuilder(2018, 0x05, 0x5F, endOwner, entityMode: mode).Build().AppendTo(stream);

        var doc = OpenSyntheticObjectStream(stream, handles: Map((0x40, model), (0x50, live), (0x5F, end)));

        Assert.Equal(!erased, doc.Entities.Any(e => e.Handle == 0x51));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OwnerlessAttributeAndSeqend_FollowTheInsertThatNamesThem(bool keepInsert)
    {
        var stream = NewObjectStream();
        int model = AppendBlock(stream, 0x40, "*Model_Space", keepInsert ? [(3, 0x50), (3, 0x70)] : [(3, 0x50)]);
        int live = Line(stream, 2018, 0x50, 1);
        int insert = stream.BytesUsed;
        DxfDrawingExportTests.AppendInsert(stream, 3, year: 2018, mode: 2);
        int attribute = stream.BytesUsed;
        DxfDrawingExportTests.AppendAttribute(stream, "label", owner: 0, year: 2018);
        int end = stream.BytesUsed;
        WriteSeqEnd(stream, 0x72, 0);
        (ulong Handle, int Offset)[] rows = [(0x40, model), (0x50, live), (0x70, insert), (0x71, attribute), (0x72, end)];

        var doc = OpenSyntheticObjectStream(stream, handles: Map([.. rows.Where(r => keepInsert || r.Handle != 0x70)]));

        Assert.Equal(keepInsert ? [0x50UL, 0x70UL, 0x71UL, 0x72UL] : [0x50UL], doc.Entities.Select(e => e.Handle));
        Assert.True(doc.ErasedEntityHandles.SetEquals(keepInsert ? [] : [0x70UL, 0x71UL, 0x72UL]));
    }

    [Theory]
    [InlineData("mapped", true)]
    [InlineData("replaced", false)]
    [InlineData("unlisted", false)]
    [InlineData("wrong offset", false)]
    [InlineData("soft reference", false)]
    public void OnlyMappedBlockOwnershipCanVetoErasure(string blockStatus, bool veto)
    {
        const ulong block = 0x40;
        var stream = NewObjectStream();
        int mapped = AppendBlock(stream, block, "*Model_Space", blockStatus == "replaced" ? []
            : [(blockStatus == "soft reference" ? (byte)4 : (byte)3, 0x51UL)]);
        if (blockStatus == "replaced")
            AppendBlock(stream, block, "*Model_Space", [(3, 0x51)]);
        int first = Line(stream, 2018, 0x50, 1);
        Line(stream, 2018, 0x51, 2);
        Line(stream, 2018, 0x52, 3);
        byte[] handles = blockStatus == "unlisted" ? Map((0x50, first))
            : Map((block, blockStatus == "wrong offset" ? 0 : mapped), (0x50, first));
        var doc = OpenSyntheticObjectStream(stream, handles: handles);

        Assert.Equal(block, Assert.Single(doc.Blocks).Handle);
        Assert.Equal(blockStatus == "replaced" ? [0x50UL] : [0x50UL, 0x51UL, 0x52UL], doc.Entities.Select(e => e.Handle));
        if (veto)
        {
            Assert.Equal("handle map: 1 entities it does not list are named by a current block record; all unlisted entities are kept",
                Assert.Single(doc.Diagnostics));
            using var output = new MemoryStream();
            Assert.Equal(3, DwgDxfExporter.WriteDrawing(doc, output).Written);
            Assert.Empty(OpenSyntheticObjectStream(stream, strict: true, handles, readEntities: false).Diagnostics);
        }
        else
        {
            Assert.DoesNotContain(doc.Diagnostics, d => d.Contains("named by a current block record", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UndecodableErasedRecord_DoesNotReportADecodeFailure(bool listedChild)
    {
        var stream = NewObjectStream();
        int model = AppendBlock(stream, 0x40, "*Model_Space", [(3, 0x50)]);
        int live = Line(stream, 2018, 0x50, 1);
        Line(stream, 2018, 0x51, 2, truncated: !listedChild);
        int child = Line(stream, 2018, 0x52, 3, truncated: true, owner: 0x51, mode: 0);
        byte[] handles = listedChild ? Map((0x40, model), (0x50, live), (0x52, child)) : Map((0x40, model), (0x50, live));
        var doc = OpenSyntheticObjectStream(stream, strict: true, handles);

        Assert.Equal(4, doc.Objects.Count);
        Assert.Equal(0x50UL, Assert.Single(doc.Entities).Handle);
        Assert.True(doc.ErasedEntityHandles.SetEquals([0x51UL, 0x52UL]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ListedAttributeAndSeqend_FollowStoredInsertOwner(bool keepInsert)
    {
        const string value = "sequence label";
        var stream = NewObjectStream();
        int model = AppendBlock(stream, 0x40, "*Model_Space", keepInsert ? [(3, 0x50), (3, 0x70)] : [(3, 0x50)]);
        AppendBlock(stream, 0x41, "*Paper_Space", []);
        AppendBlock(stream, 0x60, "Label block", []);
        int live = Line(stream, 2018, 0x50, 1);
        int insert = stream.BytesUsed;
        DxfDrawingExportTests.AppendInsert(stream, 3, year: 2018, mode: 2);
        int attribute = stream.BytesUsed;
        DxfDrawingExportTests.AppendAttribute(stream, value, year: 2018);
        int seqEnd = stream.BytesUsed;
        WriteSeqEnd(stream, 0x72, 0x70);
        byte[] handles = keepInsert ? Map((0x40, model), (0x50, live), (0x70, insert), (0x71, attribute), (0x72, seqEnd))
            : Map((0x40, model), (0x50, live), (0x71, attribute), (0x72, seqEnd));
        var doc = OpenSyntheticObjectStream(stream, strict: true, handles);

        Assert.Equal(7, doc.Objects.Count);
        if (keepInsert)
        {
            var decoded = Assert.Single(doc.Entities, e => e.Kind == DwgEntityKind.Insert);
            Assert.Equal(value, Assert.Single(decoded.Attributes).Text);
            Assert.Contains(doc.Entities, e => e.Handle == 0x72);
            Assert.Equal(value, Assert.Single(Scene(doc.Entities).Annotations).Text);
            // Control: leaving the ATTRIB behind without its INSERT really would put text on the paper sheet.
            var orphan = Assert.Single(Scene([.. doc.Entities.Where(e => e.Handle != 0x70)]).Annotations);
            Assert.Equal((value, "sheet:42"), (orphan.Text, orphan.SheetKey));
        }
        else
        {
            Assert.Equal(0x50UL, Assert.Single(doc.Entities).Handle);
            Assert.True(doc.ErasedEntityHandles.SetEquals([0x70UL, 0x71UL, 0x72UL]));
            Assert.Empty(Scene(doc.Entities).Annotations);
            using var output = new MemoryStream();
            Assert.Empty(DwgDxfExporter.WriteDrawing(doc, output).Skipped);
        }

        DwgSceneResult Scene(IReadOnlyList<DwgEntity> entities) => DwgSceneReader.Read(
            new DwgDocument(doc.Path, doc.FileHeader, entities, blocks: doc.Blocks,
                layouts: [new DwgLayoutInfo { Handle = 0x42, Name = "Sheet", BlockHeaderHandle = 0x41 }]),
            new DwgSceneOptions { ModelKey = "sequence", IncludePaperSpace = true });
    }

    [Theory]
    [InlineData(0x51UL)]
    [InlineData(0x53UL)]
    public void ListedPolyline_KeepsItsUnlistedVertexOrTerminator(ulong omitted)
    {
        var stream = NewObjectStream();
        int block = AppendBlock(stream, 0x40, "*Model_Space", [(3, 0x50)]);
        int polyline = stream.BytesUsed;
        WriteLegacyPolyline2d(stream, 0x50, 0, [0x51, 0x52, 0x53], owner: 0x40, omitOwner: false, declaredCount: 2);
        int first = stream.BytesUsed;
        WriteLegacyVertex2d(stream, 0x51, 0x50, x: 1, y: 2, bulge: 0);
        int last = stream.BytesUsed;
        WriteLegacyVertex2d(stream, 0x52, 0x50, x: 3, y: 4, bulge: 0);
        int end = stream.BytesUsed;
        WriteSeqEnd(stream, 0x53, 0x50);
        (ulong Handle, int Offset)[] rows = [(0x40, block), (0x50, polyline), (0x51, first), (0x52, last), (0x53, end)];
        var control = OpenSyntheticObjectStream(stream, strict: true, handles: Map(rows));
        var doc = OpenSyntheticObjectStream(stream, strict: true, handles: Map([.. rows.Where(r => r.Handle != omitted)]));

        Assert.Contains(doc.Entities, e => e.Handle == omitted);
        Assert.Equal(control.Entities[0].Geometry, doc.Entities[0].Geometry);
        Assert.Equal(new ulong[] { 0x51, 0x52, 0x53 }, doc.Entities[0].Polyline2dChildHandles);
        using var output = new MemoryStream();
        using var expected = new MemoryStream();
        Assert.Equal(1, DwgDxfExporter.WriteDrawing(doc, output).Written);
        DwgDxfExporter.WriteDrawing(control, expected);
        Assert.Equal(expected.ToArray(), output.ToArray());
    }

    [Theory]
    [InlineData(0x71UL)]
    [InlineData(0x72UL)]
    public void ListedInsert_KeepsItsUnlistedAttributeOrTerminator(ulong omitted)
    {
        const string value = "sequence label";
        var stream = NewObjectStream();
        int model = AppendBlock(stream, 0x40, "*Model_Space", [(3, 0x70)]);
        int label = AppendBlock(stream, 0x60, "Label block", []);
        int insert = stream.BytesUsed;
        DxfDrawingExportTests.AppendInsert(stream, 3, year: 2018, mode: 2);
        int attribute = stream.BytesUsed;
        DxfDrawingExportTests.AppendAttribute(stream, value, year: 2018);
        int end = stream.BytesUsed;
        WriteSeqEnd(stream, 0x72, 0x70);
        (ulong Handle, int Offset)[] rows = [(0x40, model), (0x60, label), (0x70, insert), (0x71, attribute), (0x72, end)];
        var control = OpenSyntheticObjectStream(stream, strict: true, handles: Map(rows));
        var doc = OpenSyntheticObjectStream(stream, strict: true, handles: Map([.. rows.Where(r => r.Handle != omitted)]));

        Assert.Contains(doc.Entities, e => e.Handle == omitted);
        Assert.Equal(value, Assert.Single(Assert.Single(doc.Entities, e => e.Kind == DwgEntityKind.Insert).Attributes).Text);
        using var output = new MemoryStream();
        using var expected = new MemoryStream();
        Assert.Empty(DwgDxfExporter.WriteDrawing(doc, output).Skipped);
        DwgDxfExporter.WriteDrawing(control, expected);
        Assert.Equal(expected.ToArray(), output.ToArray());
    }

    [Fact]
    public void ErasedPolyline_LeavesThePreviousPolylineAndItsVerticesUnchanged()
    {
        var stream = NewObjectStream();
        var rows = new List<(ulong, int)> { (0x40, AppendBlock(stream, 0x40, "*Model_Space", [(3, 0x50)])) };
        WriteSequence(0x50, true);
        WriteSequence(0x60, false);
        var baseline = OpenSyntheticObjectStream(stream, strict: true);
        var doc = OpenSyntheticObjectStream(stream, strict: true, handles: Map([.. rows]));

        Assert.Equal(9, doc.Objects.Count);
        Assert.Equal([0x50UL, 0x51UL, 0x52UL, 0x53UL], doc.Entities.Select(e => e.Handle));
        Assert.Equal(baseline.Entities[0].Geometry, doc.Entities[0].Geometry);
        Assert.True(doc.ErasedEntityHandles.SetEquals([0x60UL, 0x61UL, 0x62UL, 0x63UL]));

        void WriteSequence(ulong owner, bool listed)
        {
            if (listed)
                rows.Add((owner, stream.BytesUsed));
            WriteLegacyPolyline2d(stream, owner, 0, [owner + 1, owner + 2, owner + 3], owner: 0x40, omitOwner: false, declaredCount: 2);
            rows.Add((owner + 1, stream.BytesUsed));
            WriteLegacyVertex2d(stream, owner + 1, owner, x: 1, y: 2, bulge: 0);
            rows.Add((owner + 2, stream.BytesUsed));
            WriteLegacyVertex2d(stream, owner + 2, owner, x: 3, y: 4, bulge: 0);
            rows.Add((owner + 3, stream.BytesUsed));
            WriteSeqEnd(stream, owner + 3, owner);
        }
    }

    [Fact]
    public void UnlistedNonEntityRecords_StillDecodeAndResolveSpaces()
    {
        var fixture = DwgDocument.Open(TestFiles.PublicDrawing("symbol-tables-ac1032.dwg"));
        byte[] stream = fixture.ReadSection("AcDb:AcDbObjects");
        var baseline = OpenSyntheticObjectStream(stream, handles: fixture.ReadSection("AcDb:Handles"));
        var nonEntities = baseline.Objects.Where(o => o.TypeCode is BlockRecordParser.BlockRecordTypeCode
            or LayoutParser.LayoutTypeCode or LayerParser.LayerTypeCode or SymbolTableParser.LinetypeTypeCode
            or SymbolTableParser.DictionaryTypeCode).Select(o => o.Handle).ToHashSet();
        byte[] map = Map([.. baseline.HandleMap!.Entries.Where(e => !nonEntities.Contains(e.Handle))
            .Select(e => (e.Handle, checked((int)e.Offset)))]);

        var doc = OpenSyntheticObjectStream(stream, handles: map);

        Assert.True(doc.HandleMap!.IsComplete);
        Assert.Empty(doc.ErasedEntityHandles);
        Assert.Equal(baseline.Diagnostics, doc.Diagnostics);
        Assert.Equal(baseline.Objects, doc.Objects);
        Assert.Equal(baseline.Blocks.Select(b => b.Handle), doc.Blocks.Select(b => b.Handle));
        Assert.Equal(baseline.Layouts.Select(l => l.Handle), doc.Layouts.Select(l => l.Handle));
        Assert.Equal(baseline.Layers.Select(l => l.Handle), doc.Layers.Select(l => l.Handle));
        Assert.Equal(baseline.Linetypes.Select(l => l.Handle), doc.Linetypes.Select(l => l.Handle));
        Assert.NotNull(doc.SymbolTables.NamedObjects);
        Assert.NotEmpty(doc.Blocks);
        Assert.NotEmpty(doc.Layouts);
        Assert.NotEmpty(doc.Layers);
        Assert.NotEmpty(doc.Linetypes);
        Assert.All(doc.Blocks, b => Assert.Contains(b.Handle, nonEntities));
        Assert.Contains(doc.Entities, e => e.OwnerHandle is ulong owner && nonEntities.Contains(owner));
        Assert.Equal(baseline.Entities.Select(e => (e.Handle, e.Space)), doc.Entities.Select(e => (e.Handle, e.Space)));
    }

    private static int AppendBlock(RecordBitWriter stream, ulong handle, string name, (byte Code, ulong Handle)[] owned, int year = 2018,
        ulong endBlock = 0, bool unreadable = false)
    {
        int offset = stream.BytesUsed;
        byte[] payload = BlockTableTests.BuildBlock(year, [(5, 0), (3, 0), .. owned, (3, endBlock), (5, 0)],
            ownedCount: (byte)owned.Length, insertCount: 0, name: name, handle: handle);
        if (unreadable)
            payload = payload[..6];
        stream.WriteRecord(writer =>
        {
            foreach (byte value in payload)
                writer.WriteRawByte(value);
        }, handleSizeBytes: 2);
        return offset;
    }

    private static int AppendLayout(RecordBitWriter stream, int year, ulong handle, ulong block, string name = "Sheet",
        bool unreadable = false)
    {
        int offset = stream.BytesUsed;
        byte[] payload = BlockTableTests.BuildObject(year, LayoutParser.LayoutTypeCode, handle, hasExtensionDictionary: false,
            _ => { }, [string.Empty, string.Empty, string.Empty, string.Empty, name], [(4, 0x1A), (4, block)]);
        if (unreadable)
            payload = payload[..6];
        stream.WriteRecord(writer =>
        {
            foreach (byte value in payload)
                writer.WriteRawByte(value);
        }, handleSizeBytes: 2);
        return offset;
    }

    private static int AppendDictionary(RecordBitWriter stream, int year, ulong handle, ulong owner,
        (string Name, ulong Target)[] entries, bool unreadable = false)
    {
        int offset = stream.BytesUsed;
        byte[] payload = BlockTableTests.BuildObject(year, SymbolTableParser.DictionaryTypeCode, handle,
            hasExtensionDictionary: false, w =>
            {
                w.WriteTwoBits(1); // packed count with a one-byte value
                w.WriteRawByte(unreadable ? byte.MaxValue : (byte)entries.Length);
                w.WritePackedShortRaw(0); // cloning flag
                w.WriteRawByte(0); // soft-owner entries
            }, [.. entries.Select(e => e.Name)], [(4, owner), .. entries.Select(e => ((byte)2, e.Target))]);
        stream.WriteRecord(writer =>
        {
            foreach (byte value in payload)
                writer.WriteRawByte(value);
        }, handleSizeBytes: 2);
        return offset;
    }

    private static int Line(RecordBitWriter stream, int year, ulong handle, double x, bool truncated = false,
        ulong owner = EntityRecordBuilder.OwnerHandle, byte mode = 2)
    {
        var line = new EntityRecordBuilder(year, 0x13, handle, owner, entityMode: mode);
        if (!truncated)
        {
            line.Body.WriteBit(true); // zero Z
            line.Body.WriteRawDouble(x);
            line.Body.WriteTwoBits(0); // same end X
            line.Body.WriteRawDouble(0);
            line.Body.WriteTwoBits(3); // raw end Y
            line.Body.WriteRawDouble(1);
            line.Body.WriteBit(true); // default thickness
            line.Body.WriteBit(true); // default extrusion
        }
        int offset = stream.BytesUsed;
        line.Build().AppendTo(stream);
        return offset;
    }

    private static byte[] Map(params (ulong Handle, int Offset)[] rows) =>
        [.. rows.SelectMany(row => HandleMapTests.CheckedBlock((row.Handle, row.Offset))), .. HandleMapTests.Block()];
}
