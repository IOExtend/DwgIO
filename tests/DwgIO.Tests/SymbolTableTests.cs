using System.Text;
using DwgIO.Internal.Parsing;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

public class SymbolTableTests
{
    private const ushort Layer = LayerParser.LayerTypeCode;
    private const ushort Linetype = SymbolTableParser.LinetypeTypeCode;
    private const ushort Style = SymbolTableParser.StyleTypeCode;
    private const ushort LinetypeControl = SymbolTableParser.LinetypeControlTypeCode;

    public static TheoryData<string> Drawings =>
    [
        "symbol-tables-ac1018.dwg", "symbol-tables-ac1024.dwg", "symbol-tables-ac1027.dwg", "symbol-tables-ac1032.dwg",
    ];

    public static TheoryData<int> SupportedYears => new() { 2004, 2007, 2010, 2013, 2018 };

    [Theory]
    [MemberData(nameof(Drawings))]
    public void LayersLinkToTheirLinetypes(string fileName)
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing(fileName));
        var tables = document.SymbolTables;

        Assert.Equal(document.HeaderVariables!.Handles.LayerControl, tables.Layers.Control!.Handle);
        Assert.Equal(["0", "Hidden", "Pipes"], tables.Layers.Records.Select(l => l.Name).Order(StringComparer.Ordinal));
        Assert.Empty(tables.Layers.Unlisted);
        Assert.Empty(tables.Layers.MissingHandles);
        Assert.Equal("Continuous", LinetypeName("0"));
        Assert.Equal("Gas_Test", LinetypeName("Pipes"));
        Assert.Equal("Dashed_Test", LinetypeName("Hidden"));

        var pipes = Find("Pipes");
        Assert.Equal(3, pipes.ColorIndex);
        Assert.Equal((short)50, pipes.LineWeight);
        Assert.True(pipes.IsVisible);
        Assert.True(pipes.IsPlottable);
        Assert.False(pipes.IsXrefDependent);
        Assert.True(pipes.References!.XrefBlock!.Value.IsNull);
        Assert.Equal(document.Version.Year >= 2007, pipes.References.Material is not null);
        var hidden = Find("Hidden");
        Assert.True(hidden.IsFrozen);
        Assert.True(hidden.IsLocked);
        Assert.False(hidden.IsPlottable);

        DwgLayerInfo Find(string name) => tables.Layers.Records.Single(l => l.Name == name);
        string? LinetypeName(string layer) => tables.Linetypes.Find(Find(layer).References!.Linetype)?.Name;
    }

    [Theory]
    [MemberData(nameof(Drawings))]
    public void LinetypesKeepTheirPatternAndLinkToTextStyles(string fileName)
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing(fileName));
        var tables = document.SymbolTables;
        var linetypes = tables.Linetypes;

        Assert.Equal(document.HeaderVariables!.Handles.LinetypeControl, linetypes.Control!.Handle);
        Assert.Equal(5, linetypes.Records.Count);
        Assert.Equal(["ByBlock", "ByLayer"], linetypes.Records.TakeLast(2).Select(l => l.Name));
        Assert.Equal("ByBlock", linetypes.Find(linetypes.Control.ByBlock)!.Name);
        Assert.Equal("ByLayer", linetypes.Find(linetypes.Control.ByLayer)!.Name);
        Assert.Empty(linetypes.Unlisted);
        Assert.Empty(linetypes.MissingHandles);

        var dashed = linetypes.Records.Single(l => l.Name == "Dashed_Test");
        Assert.Equal("Dash and gap", dashed.Description);
        Assert.Equal(2.5, dashed.PatternLength);
        Assert.Equal([1.5, -0.75, 0, -0.25], dashed.Dashes.Select(d => d.Length));
        Assert.All(dashed.Dashes, d =>
        {
            Assert.Equal(0, d.Flags);
            Assert.Null(d.Text);
            Assert.True(d.Style!.Value.IsNull);
        });

        var gas = linetypes.Records.Single(l => l.Name == "Gas_Test");
        Assert.Equal(20, gas.PatternLength);
        Assert.Equal([12.0, -5, -3], gas.Dashes.Select(d => d.Length));
        var text = gas.Dashes[1];
        Assert.True(text.HasText);
        Assert.False(text.HasShape);
        Assert.False(text.IsRotationAbsolute);
        Assert.Equal("GAS", text.Text);
        Assert.Equal(new DwgPoint2D(-2.5, -1.25), text.Offset);
        Assert.Equal(2, text.Scale);
        Assert.Equal(0.5, text.RotationRadians);
        Assert.Equal("Notes", tables.TextStyles.Find(text.Style)!.Name);
        var shape = gas.Dashes[2];
        Assert.True(shape.HasShape);
        Assert.False(shape.HasText);
        Assert.True(shape.IsRotationAbsolute);
        Assert.Equal(132, shape.ShapeCode);
        Assert.Null(shape.Text);
        Assert.Equal(new DwgPoint2D(0.5, 0.125), shape.Offset);
        Assert.Equal("Symbols", tables.TextStyles.Find(shape.Style)!.Name);
    }

    [Theory]
    [MemberData(nameof(Drawings))]
    public void TextStylesKeepTheirProperties(string fileName)
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing(fileName));
        var styles = document.SymbolTables.TextStyles;

        Assert.Equal(document.HeaderVariables!.Handles.StyleControl, styles.Control!.Handle);
        Assert.Equal(["Notes", "Standard", "Symbols"], styles.Records.Select(s => s.Name).Order(StringComparer.Ordinal));
        var notes = styles.Records.Single(s => s.Name == "Notes");
        Assert.Equal("arial.ttf", notes.FontFile);
        Assert.Equal("", notes.BigFontFile);
        Assert.Equal(2.5, notes.FixedHeight);
        Assert.Equal(0.8, notes.WidthFactor);
        Assert.Equal(0.25, notes.ObliqueAngleRadians);
        Assert.Equal(3.5, notes.LastHeight);
        Assert.True(notes.IsVertical);
        Assert.False(notes.IsShapeFile);
        Assert.True(notes.IsBackward);
        Assert.False(notes.IsUpsideDown);
        var symbols = styles.Records.Single(s => s.Name == "Symbols");
        Assert.Equal("ltypeshp.shx", symbols.FontFile);
        Assert.Equal("bigfont.shx", symbols.BigFontFile);
        Assert.False(symbols.IsVertical);
        Assert.False(symbols.IsBackward);
    }

    [Theory]
    [MemberData(nameof(Drawings))]
    public void EntityReferencesResolveInTheTables(string fileName)
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing(fileName));
        var tables = document.SymbolTables;

        var circle = document.Entities.Single(e => e.Kind == DwgEntityKind.Circle);
        Assert.Equal("Dashed_Test", tables.Linetypes.Find(circle.CommonHandles!.Linetype)!.Name);
        var lines = document.Entities.Where(e => e.Kind == DwgEntityKind.Line).ToList();
        Assert.Equal(
            [("Pipes", null), ("Hidden", "Gas_Test")],
            lines.Select(e => (tables.Layers.Find(e.CommonHandles!.Layer)?.Name, tables.Linetypes.Find(e.CommonHandles.Linetype)?.Name)));
    }

    [Theory]
    [MemberData(nameof(Drawings))]
    public void NamedDictionariesAreReachedFromTheRoot(string fileName)
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing(fileName));
        var tables = document.SymbolTables;

        Assert.NotNull(tables.NamedObjects);
        var layouts = tables.FindNamedDictionary("acad_layout");
        Assert.NotNull(layouts);
        Assert.Equal(
            document.Layouts.Select(l => l.Handle).Order(), layouts.Entries.Select(e => e.Target.Target).Order());
        Assert.Contains("Model", layouts.Entries.Select(e => e.Name));
        Assert.Null(tables.FindNamedDictionary("NO_SUCH_DICTIONARY"));
    }

    [Theory]
    [MemberData(nameof(Drawings))]
    public void TablesAreFoundWithoutTheHeader(string fileName)
    {
        var (document, source) = Open(fileName);

        var tables = Read(source, document.Layers, roots: null);

        var expected = document.SymbolTables;
        Assert.Equal(expected.Layers.Control!.Handle, tables.Layers.Control!.Handle);
        Assert.Equal(expected.Linetypes.Records.Select(l => l.Handle), tables.Linetypes.Records.Select(l => l.Handle));
        Assert.Equal(expected.TextStyles.Records.Select(s => s.Handle), tables.TextStyles.Records.Select(s => s.Handle));
        Assert.Equal(expected.NamedObjects!.Handle, tables.NamedObjects!.Handle);

        // A header handle that points at an object of another type is not trusted either.
        ulong wrong = tables.NamedObjects.Handle;
        tables = Read(source, document.Layers, new DwgHeaderHandles
        {
            LayerControl = wrong, LinetypeControl = 0xFFFFFF, StyleControl = wrong, NamedObjectsDictionary = expected.Layers.Control.Handle,
        });
        Assert.Equal(expected.Layers.Control.Handle, tables.Layers.Control!.Handle);
        Assert.Equal(expected.Linetypes.Control!.Handle, tables.Linetypes.Control!.Handle);
        Assert.Equal(expected.NamedObjects.Handle, tables.NamedObjects!.Handle);
    }

    [Theory]
    [MemberData(nameof(Drawings))]
    public void DanglingReferencesAreReportedAndResolveToNothing(string fileName)
    {
        var (document, source) = Open(fileName);
        var gas = document.SymbolTables.Linetypes.Records.Single(l => l.Name == "Gas_Test");
        var notes = document.SymbolTables.TextStyles.Records.Single(s => s.Name == "Notes");
        ulong layouts = document.SymbolTables.NamedObjects!.Find("ACAD_LAYOUT")!.Value.Target;

        var tables = Read(
            source with { Objects = [.. source.Objects.Where(o => o.Handle != gas.Handle && o.Handle != notes.Handle && o.Handle != layouts)] },
            document.Layers, document.HeaderVariables!.Handles);

        Assert.Equal([gas.Handle], tables.Linetypes.MissingHandles);
        Assert.Equal([notes.Handle], tables.TextStyles.MissingHandles);
        Assert.Equal(4, tables.Linetypes.Records.Count);
        var pipes = tables.Layers.Records.Single(l => l.Name == "Pipes");
        Assert.Equal(gas.Handle, pipes.References!.Linetype!.Value.Target);
        Assert.Null(tables.Linetypes.Find(pipes.References.Linetype));
        Assert.Null(tables.TextStyles.Find(gas.Dashes[1].Style));
        Assert.Equal(layouts, tables.NamedObjects!.Find("ACAD_LAYOUT")!.Value.Target);
        Assert.Null(tables.FindNamedDictionary("ACAD_LAYOUT"));
    }

    [Theory]
    [MemberData(nameof(Drawings))]
    public void AMissingControlObjectLeavesItsRecords(string fileName)
    {
        var (document, source) = Open(fileName);

        var tables = Read(
            source with { Objects = [.. source.Objects.Where(o => o.TypeCode != LinetypeControl)] },
            document.Layers, document.HeaderVariables!.Handles);

        Assert.Null(tables.Linetypes.Control);
        Assert.Equal(5, tables.Linetypes.Records.Count);
        Assert.Empty(tables.Linetypes.MissingHandles);
    }

    [Theory]
    [MemberData(nameof(Drawings))]
    public void AnUnlistedRecordStaysOutOfTheTableButCanBeFound(string fileName)
    {
        var (document, source) = Open(fileName);
        var gas = source.Objects.First(o => o.TypeCode == Linetype);

        var tables = Read(
            source with { Objects = [.. source.Objects, gas with { Handle = 0xFFFF }] }, document.Layers, document.HeaderVariables!.Handles);

        Assert.Equal(5, tables.Linetypes.Records.Count);
        Assert.Equal(0xFFFFUL, Assert.Single(tables.Linetypes.Unlisted).Handle);
        Assert.NotNull(tables.Linetypes.Find(0xFFFF));
        Assert.Equal(6, tables.Linetypes.All.Count);
    }

    [Theory]
    [MemberData(nameof(Drawings))]
    public void TheCopyTheHandleMapPointsAtIsUsed(string fileName)
    {
        // An incremental save leaves old copies of a record, with the same handle, in the object stream.
        var (document, source) = Open(fileName);
        var records = document.SymbolTables.Linetypes.Records;
        ulong gas = records.Single(l => l.Name == "Gas_Test").Handle;
        ulong dashed = records.Single(l => l.Name == "Dashed_Test").Handle;
        var superseded = source.Objects.Single(o => o.Handle == dashed) with { Handle = gas, StreamOffset = -1 };

        foreach (var objects in new IReadOnlyList<DwgObjectInfo>[] { [superseded, .. source.Objects], [.. source.Objects, superseded] })
        {
            var tables = Read(source with { Objects = objects }, document.Layers, document.HeaderVariables!.Handles);
            Assert.Equal("Gas_Test", tables.Linetypes.Find(gas)!.Name);
            Assert.Equal(5, tables.Linetypes.Records.Count);
            Assert.Equal(document.SymbolTables.Linetypes.All.Select(l => l.Handle), tables.Linetypes.All.Select(l => l.Handle));
        }

        // Without a map the last copy is the newest.
        var unmapped = Read(source with { Objects = [superseded, .. source.Objects], HandleMap = null }, document.Layers, null);
        Assert.Equal("Gas_Test", unmapped.Linetypes.Find(gas)!.Name);
    }

    [Theory]
    [MemberData(nameof(Drawings))]
    public void AReplacedCopyOfALayerIsLeftOut(string fileName)
    {
        var (document, source) = Open(fileName);
        var pipes = source.Objects.Single(o => o.Handle == document.Layers.Single(l => l.Name == "Pipes").Handle);
        var oldInfo = pipes with { StreamOffset = -1 };
        var oldLayer = new DwgLayerInfo { Handle = pipes.Handle, Name = "Old name", StreamOffset = -1 };

        var tables = Read(
            source with { Objects = [oldInfo, .. source.Objects] }, [oldLayer, .. document.Layers], document.HeaderVariables!.Handles);

        Assert.Equal(document.Layers, tables.Layers.All);
        Assert.Equal("Pipes", tables.Layers.Find(pipes.Handle)!.Name);
    }

    [Theory]
    [MemberData(nameof(Drawings))]
    public void DamagedRecordsAreReportedAndSkipped(string fileName)
    {
        var (document, source) = Open(fileName);
        ushort[] damaged = [Linetype, Style, LinetypeControl, SymbolTableParser.DictionaryTypeCode];
        var failures = new List<ushort>();

        var tables = SymbolTables.Read(
            source with { Objects = [.. source.Objects.Select(o => damaged.Contains(o.TypeCode) ? o with { BitsLength = 4 } : o)] },
            document.Layers, document.HeaderVariables!.Handles, (info, _) => failures.Add(info.TypeCode));

        Assert.Equal(damaged.Order(), failures.Distinct().Order());
        Assert.Equal(3, tables.Layers.Records.Count);
        Assert.Empty(tables.Linetypes.Records);
        Assert.Empty(tables.TextStyles.Records);
        Assert.Empty(tables.TextStyles.MissingHandles); // the records exist, they only cannot be read
        Assert.Null(tables.NamedObjects);
    }

    [Theory]
    [MemberData(nameof(SupportedYears))]
    public void DashTextsAreCutFromTheStringArea(int year)
    {
        byte[] area = new byte[year >= 2007 ? 512 : 256];
        (year >= 2007 ? Encoding.Unicode : Encoding.ASCII).GetBytes("AB\0CD").CopyTo(area, 0);
        byte[] payload = BuildLinetype(year, [(2, 0), (2, 3), (2, 0xFFFF), (4, 7)], area, (4, 1), (5, 0), (5, 0x11), (5, 0x12), (5, 0), (12, 0x10));

        var linetype = SymbolTableParser.ParseLinetype(Open(payload, Linetype, year));

        Assert.Equal(["AB", "CD", null, null], linetype.Dashes.Select(d => d.Text));
        Assert.Equal([0x11UL, 0x12, 0, 0x40], linetype.Dashes.Select(d => d.Style!.Value.Target));
    }

    [Theory]
    [MemberData(nameof(SupportedYears))]
    public void MissingDashStylesLeaveThePattern(int year)
    {
        byte[] payload = BuildLinetype(year, [(4, 7), (0, 0)], [], (4, 1), (5, 0), (5, 0x11));

        var linetype = SymbolTableParser.ParseLinetype(Open(payload, Linetype, year));

        Assert.Equal([1.0, 1.0], linetype.Dashes.Select(d => d.Length));
        Assert.All(linetype.Dashes, d => Assert.Null(d.Style));
    }

    [Theory]
    [MemberData(nameof(SupportedYears))]
    public void ControlObjectsKeepNullAndRelativeEntries(int year)
    {
        byte[] payload = BuildCounted(year, LinetypeControl, 3, (4, 0), (2, 0x20), (2, 0), (6, 0), (3, 0x30));

        var control = SymbolTableParser.ParseControl(Open(payload, LinetypeControl, year));

        Assert.Equal([0x20UL, 0, 0x51], control.Entries.Select(e => e.Target));
        Assert.Equal(0x30UL, control.ByBlock!.Value.Target);
        Assert.Null(control.ByLayer); // the stream ends before it
    }

    [Theory]
    [MemberData(nameof(SupportedYears))]
    public void CountsLargerThanTheReferencesAreRejected(int year)
    {
        byte[] control = BuildCounted(year, LinetypeControl, uint.MaxValue, (4, 0), (2, 0x20));
        byte[] dictionary = BuildCounted(year, SymbolTableParser.DictionaryTypeCode, uint.MaxValue, (4, 0), (2, 0x20));

        Assert.Throws<DwgException>(() => SymbolTableParser.ParseControl(Open(control, LinetypeControl, year)));
        Assert.Throws<DwgException>(
            () => SymbolTableParser.ParseDictionary(Open(dictionary, SymbolTableParser.DictionaryTypeCode, year)));
    }

    [Fact]
    public void WithoutLayersTheOtherTablesAreStillRead()
    {
        var document = DwgDocument.Open(
            TestFiles.PublicDrawing("symbol-tables-ac1032.dwg"), new DwgReaderOptions { ReadLayers = false, ReadHeader = false });

        Assert.Empty(document.SymbolTables.Layers.Records);
        Assert.Empty(document.SymbolTables.Layers.MissingHandles);
        Assert.Equal(5, document.SymbolTables.Linetypes.Records.Count);
    }

    /// <summary>Every reference between the tables of a real drawing leads to a decoded record.</summary>
    [SkippableFact]
    public void TablesOfAvailableDrawingsAreLinked()
    {
        var releases = new HashSet<int>();
        foreach (string file in TestFiles.DwgFiles())
        {
            DwgDocument document;
            try
            {
                document = DwgDocument.Open(file, new DwgReaderOptions { ReadEntities = false });
            }
            catch (DwgUnsupportedVersionException)
            {
                continue;
            }

            if (document.Version.Magic is "AC1012" or "AC1014") continue; // table records are not read yet (#30)
            releases.Add(document.Version.Year);
            var tables = document.SymbolTables;
            Assert.NotNull(tables.Layers.Control);
            Assert.NotNull(tables.TextStyles.Control);
            Assert.NotNull(tables.NamedObjects);
            Assert.Equal("ByBlock", tables.Linetypes.Find(tables.Linetypes.Control!.ByBlock)!.Name, ignoreCase: true);
            Assert.Equal("ByLayer", tables.Linetypes.Find(tables.Linetypes.Control.ByLayer)!.Name, ignoreCase: true);
            Assert.Empty(tables.Linetypes.MissingHandles);
            Assert.Empty(tables.TextStyles.MissingHandles);
            Assert.Contains("0", tables.Layers.Records.Select(l => l.Name));
            Assert.All(tables.Layers.Records, l => Assert.NotNull(tables.Linetypes.Find(l.References!.Linetype)));
            Assert.All(
                tables.Linetypes.Records.SelectMany(l => l.Dashes),
                d => Assert.Equal(d.HasText || d.HasShape, tables.TextStyles.Find(d.Style) is not null));
        }

        Assert.Superset(new HashSet<int> { 2004, 2010, 2013, 2018 }, releases);
    }

    private static (DwgDocument Document, SymbolTableSource Source) Open(string fileName)
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing(fileName));
        return (document, new SymbolTableSource(
            document.Objects, document.HandleMap, document.ReadSection("AcDb:AcDbObjects"), document.Version.Year, document.FileHeader.Codepage));
    }

    private static SymbolTables Read(SymbolTableSource source, IReadOnlyList<DwgLayerInfo> layers, DwgHeaderHandles? roots) =>
        SymbolTables.Read(source, layers, roots, (info, ex) => Assert.Fail($"{info.TypeName}: {ex.Message}"));

    private static ObjectRecord Open(byte[] payload, ushort typeCode, int year) =>
        ObjectRecord.Open(RecordHandleTests.Info(payload, typeCode), payload, year, codepage: 30);

    /// <summary>A nameless linetype whose dashes have length 1.</summary>
    private static byte[] BuildLinetype(int year, (ushort Flags, ushort ShapeCode)[] dashes, byte[] area, params (byte, ulong)[] references) =>
        RecordHandleTests.BuildRecord(year, (byte)Linetype, w =>
        {
            WriteCommon(w, year);
            WriteEmptyString(w, year); // name
            w.WriteBit(true); // 64-flag
            if (year < 2007)
            {
                w.WriteTwoBits(2); // xref index
            }

            w.WriteBit(false); // not xref dependent
            WriteEmptyString(w, year); // description
            w.WriteTwoBits(1); // pattern length
            w.WriteRawByte((byte)'A');
            w.WriteRawByte((byte)dashes.Length);
            foreach (var (flags, shapeCode) in dashes)
            {
                w.WriteTwoBits(1); // length
                w.WritePackedShortRaw(shapeCode);
                w.WriteRawDouble(0);
                w.WriteRawDouble(0);
                w.WriteTwoBits(1); // scale
                w.WriteTwoBits(2); // rotation
                w.WritePackedShortRaw(flags);
            }

            foreach (byte b in area)
            {
                w.WriteRawByte(b);
            }

            WriteNoStrings(w, year);
        }, references);

    /// <summary>A control object or dictionary that stores only its entry count.</summary>
    private static byte[] BuildCounted(int year, ushort typeCode, uint count, params (byte, ulong)[] references) =>
        RecordHandleTests.BuildRecord(year, (byte)typeCode, w =>
        {
            WriteCommon(w, year);
            w.WriteTwoBits(0);
            w.WriteRawUInt32(count);
            w.WriteTwoBits(2); // cloning flag of a dictionary
            w.WriteRawByte(0); // ownership flag of a dictionary
            WriteNoStrings(w, year);
        }, references);

    private static void WriteCommon(RecordBitWriter w, int year)
    {
        w.WriteTwoBits(2); // no reactors
        w.WriteBit(true); // no extension dictionary
        if (year >= 2013)
        {
            w.WriteBit(false); // no AcDs data
        }
    }

    private static void WriteEmptyString(RecordBitWriter w, int year)
    {
        if (year < 2007)
        {
            w.WriteTwoBits(2);
        }
    }

    private static void WriteNoStrings(RecordBitWriter w, int year)
    {
        if (year >= 2007)
        {
            w.WriteBit(false);
        }
    }
}
