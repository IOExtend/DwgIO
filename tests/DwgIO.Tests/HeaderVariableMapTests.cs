using System.Buffers.Binary;
using System.Text.Json;
using DwgIO.Cli;
using DwgIO.Internal.Cipher;
using DwgIO.Internal.Container;
using DwgIO.Internal.Parsing;
using DwgIO.Json;
using DwgIO.Model;
using Xunit;
using static DwgIO.Tests.HeaderLayoutTests;

namespace DwgIO.Tests;

/// <summary>
/// <see cref="DwgHeaderVariables.Variables"/>: release gating, agreement with the typed properties, JSON and
/// inspect output, and damaged sections. The header bytes come from the <see cref="HeaderLayoutTests"/> builder.
/// </summary>
public class HeaderVariableMapTests
{
    private static readonly (string Property, string Name)[] TypedVariables =
    [
        ("InsUnits", "$INSUNITS"), ("Measurement", "$MEASUREMENT"), ("InsBase", "$INSBASE"), ("ExtMin", "$EXTMIN"),
        ("ExtMax", "$EXTMAX"), ("LimMin", "$LIMMIN"), ("LimMax", "$LIMMAX"), ("LimCheck", "$LIMCHECK"),
        ("PInsBase", "$PINSBASE"), ("PExtMin", "$PEXTMIN"), ("PExtMax", "$PEXTMAX"), ("PLimMin", "$PLIMMIN"),
        ("PLimMax", "$PLIMMAX"), ("PLimCheck", "$PLIMCHECK"), ("LUnits", "$LUNITS"), ("LUprec", "$LUPREC"),
        ("AUnits", "$AUNITS"), ("AUprec", "$AUPREC"), ("AngDir", "$ANGDIR"), ("MirrText", "$MIRRTEXT"),
        ("PlineGen", "$PLINEGEN"), ("OrthoMode", "$ORTHOMODE"), ("FillMode", "$FILLMODE"),
        ("QTextMode", "$QTEXTMODE"), ("PsLtScale", "$PSLTSCALE"), ("PdMode", "$PDMODE"), ("PdSize", "$PDSIZE"),
        ("LtScale", "$LTSCALE"), ("TextSize", "$TEXTSIZE"), ("TraceWid", "$TRACEWID"), ("SketchInc", "$SKETCHINC"),
        ("FilletRad", "$FILLETRAD"), ("ChamferA", "$CHAMFERA"), ("ChamferB", "$CHAMFERB"),
        ("ChamferC", "$CHAMFERC"), ("Thickness", "$THICKNESS"), ("PlineWid", "$PLINEWID"),
        ("CeLtScale", "$CELTSCALE"), ("DimScale", "$DIMSCALE"), ("CeColorIndex", "$CECOLOR"),
        ("CeTrueColorRgb", "$CECOLOR_RGB"), ("CeLWeight", "$CELWEIGHT"), ("CreatedUtc", "$TDCREATE"),
        ("ModifiedUtc", "$TDUPDATE"), ("Handseed", "$HANDSEED"), ("MenuName", "$MENUNAME"),
        ("HyperlinkBase", "$HYPERLINKBASE"), ("FingerprintGuid", "$FINGERPRINTGUID"),
        ("VersionGuid", "$VERSIONGUID"),
    ];

    private static readonly (string Property, string Name)[] HandleVariables =
    [
        ("CurrentLayer", "$CLAYER"), ("CurrentTextStyle", "$TEXTSTYLE"), ("CurrentLinetype", "$CELTYPE"),
        ("CurrentMaterial", "$CMATERIAL"), ("CurrentDimStyle", "$DIMSTYLE"), ("CurrentMlineStyle", "$CMLSTYLE"),
        ("BlockControl", "BLOCK_CONTROL"), ("LayerControl", "LAYER_CONTROL"), ("StyleControl", "STYLE_CONTROL"),
        ("LinetypeControl", "LTYPE_CONTROL"), ("ViewControl", "VIEW_CONTROL"), ("UcsControl", "UCS_CONTROL"),
        ("VportControl", "VPORT_CONTROL"), ("AppIdControl", "APPID_CONTROL"),
        ("DimStyleControl", "DIMSTYLE_CONTROL"), ("GroupDictionary", "DICTIONARY_ACAD_GROUP"),
        ("MlineStyleDictionary", "DICTIONARY_ACAD_MLINESTYLE"),
        ("NamedObjectsDictionary", "DICTIONARY_NAMED_OBJECTS"), ("LayoutsDictionary", "DICTIONARY_ACAD_LAYOUT"),
        ("PlotSettingsDictionary", "DICTIONARY_ACAD_PLOTSETTINGS"),
        ("PlotStylesDictionary", "DICTIONARY_ACAD_PLOTSTYLENAME"),
        ("MaterialsDictionary", "DICTIONARY_ACAD_MATERIAL"), ("ColorsDictionary", "DICTIONARY_ACAD_COLOR"),
        ("VisualStyleDictionary", "DICTIONARY_ACAD_VISUALSTYLE"),
        ("PaperSpaceBlockRecord", "BLOCK_RECORD_PAPER_SPACE"), ("ModelSpaceBlockRecord", "BLOCK_RECORD_MODEL_SPACE"),
        ("ByLayerLinetype", "LTYPE_BYLAYER"), ("ByBlockLinetype", "LTYPE_BYBLOCK"),
        ("ContinuousLinetype", "LTYPE_CONTINUOUS"),
    ];

    private static readonly string[] AddedIn2010 =
        ["$DIMALTMZF", "$DIMALTMZS", "$DIMMZF", "$DIMMZS", "$DIMTXTDIRECTION"];

    private static readonly string[] AddedIn2013 = ["$REQUIREDVERSIONS"];

    private static readonly string[] NotVariables = ["Variables", "Handles", "IsMetric"];

    private static readonly int[] SupportedYears = [2004, 2007, 2010, 2013, 2018];

    private static readonly HeaderSample Sample = new();

    private static DwgHeaderVariables Parse(int year, HeaderSample? sample = null) =>
        HeaderParser.Parse(BuildHeader(year, sample ?? Sample), year, codepage: 30, templateMeasurement: 1,
            maintenanceVersion: 6);

    [Fact]
    public void Variables_AddReleaseDependentEntries()
    {
        var names = SupportedYears
            .ToDictionary(year => year, year => Parse(year).Variables.Keys.ToHashSet(StringComparer.Ordinal));

        string[] Added(int older, int newer)
        {
            Assert.Empty(names[older].Except(names[newer]));
            return [.. names[newer].Except(names[older]).Order(StringComparer.Ordinal)];
        }

        string[] added2007 =
        [
            "$3DDWFPREC", "$CAMERADISPLAY", "$CAMERAHEIGHT", "$CMATERIAL", "$CSHADOW", "$DGNFRAME", "$DIMARCSYM",
            "$DIMFXL", "$DIMFXLON", "$DIMJOGANG", "$DIMLTEX1", "$DIMLTEX2", "$DIMLTYPE", "$DIMTFILL", "$DIMTFILLCLR",
            "$DRAGVS", "$DWFFRAME", "$INTERFERECOLOR", "$INTERFERECOLOR_RGB", "$INTERFEREOBJVS", "$INTERFEREVPVS",
            "$LATITUDE", "$LENSLENGTH", "$LIGHTGLYPHDISPLAY", "$LOFTANG1", "$LOFTANG2", "$LOFTMAG1", "$LOFTMAG2",
            "$LOFTNORMALS", "$LOFTPARAM", "$LONGITUDE", "$NORTHDIRECTION", "$PSOLHEIGHT", "$PSOLWIDTH",
            "$SHADOWPLANELOCATION", "$SHOWHIST", "$SOLIDHIST", "$STEPSIZE", "$STEPSPERSEC", "$TILEMODELIGHTSYNCH",
            "$TIMEZONE", "DICTIONARY_ACAD_VISUALSTYLE",
        ];
        Assert.Equal(added2007.Order(StringComparer.Ordinal), Added(2004, 2007));
        Assert.Equal(AddedIn2010, Added(2007, 2010));
        Assert.Equal(AddedIn2013, Added(2010, 2013));
        Assert.Empty(Added(2013, 2018));
    }

    [Theory]
    [InlineData(2004)]
    [InlineData(2007)]
    [InlineData(2010)]
    [InlineData(2013)]
    [InlineData(2018)]
    public void Variables_HoldEveryKindOfValue(int year)
    {
        var variables = Parse(year).Variables;

        Assert.Equal(true, variables["$FILLMODE"]);
        Assert.Equal((short)8, variables["$SPLINESEGS"]);
        Assert.Equal((short)50, variables["$TEXTQLTY"]);
        Assert.Equal(0.4, variables["$CHAMFERD"]);
        Assert.Equal(0.18, variables["$DIMASZ"]);
        Assert.Equal((short)46, variables["$DIMDSEP"]);
        Assert.Equal("<> mm", variables["$DIMPOST"]);
        Assert.Equal((short)256, variables["$DIMCLRD"]);
        Assert.Equal(new DwgPoint3D(1, 0, 0), variables["$PUCSXDIR"]);
        Assert.Equal(new DwgPoint2D(420, 297), variables["$LIMMAX"]);
        Assert.Equal(0x30UL, variables["$PUCSNAME"]);
        Assert.Equal(0x11UL, variables["$DIMTXSTY"]);
        Assert.Equal((short)-2, variables["$DIMLWD"]);
        Assert.Equal(TimeSpan.FromMilliseconds(1000), variables["$TDINDWG"]);
        Assert.Equal(true, variables["$PSTYLEMODE"]);
        Assert.Equal(false, variables["$LWDISPLAY"]);
        Assert.Equal((byte)127, variables["$SORTENTS"]);
        Assert.Equal((short)257, variables["$OBSCUREDCOLOR"]);
        Assert.Equal(0x1FUL, variables["block_record_model_space"]); // keys ignore case
        Assert.False(variables.ContainsKey("$DIMBLK")); // null reference
        Assert.False(variables.ContainsKey("$CEPSNID"));
        if (year >= 2007)
        {
            Assert.Equal(6.5, variables["$STEPSIZE"]);
            Assert.Equal((short)7, variables["$LOFTPARAM"]);
            Assert.Equal(37.795, variables["$LATITUDE"]);
            Assert.Equal(-8000, variables["$TIMEZONE"]);
            Assert.Equal((byte)2, variables["$DWFFRAME"]);
            Assert.Equal((short)7, variables["$INTERFERECOLOR"]);
            Assert.Equal(0x112233u, variables["$INTERFERECOLOR_RGB"]);
            Assert.Equal(0x83UL, variables["$DRAGVS"]);
            Assert.Equal((byte)3, variables["$CSHADOW"]);
            Assert.Equal(12.5, variables["$SHADOWPLANELOCATION"]);
        }
    }

    [Theory]
    [InlineData(2004)]
    [InlineData(2007)]
    [InlineData(2010)]
    [InlineData(2013)]
    [InlineData(2018)]
    public void Variables_AgreeWithTheTypedProperties(int year)
    {
        var parsed = Parse(year, Sample with { CeColor = 0xC2AABBCC });

        Assert.Equal((uint?)0xAABBCC, parsed.CeTrueColorRgb);
        AssertAgree(parsed);
        // The reader must record the same value it assigns, not only have it overwritten by the property.
        foreach (var (name, value) in TypedValues(parsed).Where(pair => pair.Name != "$MEASUREMENT"))
        {
            Assert.Equal(value is not null, parsed.DecodedVariables.ContainsKey(name));
            if (value is not null)
            {
                Assert.Equal(value, parsed.DecodedVariables[name]);
            }
        }
    }

    [Theory]
    [InlineData("primitives-ac1018.dwg")]
    [InlineData("primitives-ac1024.dwg")]
    [InlineData("primitives-ac1027.dwg")]
    [InlineData("primitives-ac1032.dwg")]
    public void PublicDrawings_VariablesAgreeWithTheTypedProperties(string fileName) =>
        AssertAgree(DwgDocument.Open(TestFiles.PublicDrawing(fileName)).HeaderVariables!);

    [Fact]
    public void Variables_OfAnObjectBuiltInCodeFollowItsProperties()
    {
        var header = new DwgHeaderVariables
        {
            InsUnits = DwgInsUnits.Feet,
            LtScale = 4,
            ChamferA = 0,
            Handles = new() { CurrentLayer = 0xAB },
        };

        AssertAgree(header);
        Assert.Equal(DwgInsUnits.Feet, header.Variables["$insunits"]);
        Assert.False(header.Variables.ContainsKey("$TRACEWID"));
        Assert.False(header.Variables.ContainsKey("LAYER_CONTROL"));
        Assert.False(header.Variables.ContainsKey("$LATITUDE"));
    }

    [Fact]
    public void Json_WritesEveryVariable()
    {
        var header = Parse(2018, Sample with { CeColor = 0xC2AABBCC });
        using var json = WriteJson(header, out var diagnostics);
        var written = json.RootElement.GetProperty("headerVariables");
        var variables = written.GetProperty("variables");

        Assert.Empty(diagnostics);
        Assert.Equal(header.Variables.Count, variables.EnumerateObject().Count());
        Assert.Equal("#AABBCC", written.GetProperty("ceTrueColorRgb").GetString());
        Assert.Equal("#AABBCC", variables.GetProperty("$CECOLOR_RGB").GetString());
        Assert.Equal(4, variables.GetProperty("$INSUNITS").GetInt32());
        Assert.Equal("10", variables.GetProperty("$CLAYER").GetString());
        Assert.Equal("1234", variables.GetProperty("$HANDSEED").GetString());
        Assert.Equal(-8000, variables.GetProperty("$TIMEZONE").GetInt32());
        Assert.Equal("00:00:01", variables.GetProperty("$TDINDWG").GetString());
        Assert.Equal("2024-01-01T12:00:00.0000000Z", variables.GetProperty("$TDCREATE").GetString());
        Assert.Equal(1852.25, variables.GetProperty("$EXTMAX").GetProperty("x").GetDouble());
        Assert.Equal(297, variables.GetProperty("$LIMMAX").GetProperty("y").GetDouble());
        Assert.True(variables.GetProperty("$CAMERADISPLAY").GetBoolean());
    }

    [Fact]
    public void Json_NonFiniteVariableWithoutAPropertyIsNullAndReported()
    {
        using var json = WriteJson(Parse(2018, Sample with { Latitude = double.NaN }), out var diagnostics);

        var variables = json.RootElement.GetProperty("headerVariables").GetProperty("variables");
        Assert.Equal(JsonValueKind.Null, variables.GetProperty("$LATITUDE").ValueKind);
        Assert.Equal("headerVariables: 1 non-finite value(s) written as null", Assert.Single(diagnostics));
    }

    [Theory]
    [InlineData(2004)]
    [InlineData(2007)]
    [InlineData(2010)]
    [InlineData(2013)]
    [InlineData(2018)]
    public void Parse_EveryShortenedPayload_Throws(int year)
    {
        byte[] section = BuildHeader(year, Sample);
        int offset = year >= 2010 ? 24 : 20;
        int length = (int)BinaryPrimitives.ReadUInt32LittleEndian(section.AsSpan(16, 4));

        for (int kept = 0; kept < length; kept++)
        {
            byte[] shortened = section[..(offset + kept)];
            BinaryPrimitives.WriteUInt32LittleEndian(shortened.AsSpan(16, 4), (uint)kept);
            Assert.Throws<DwgException>(() => HeaderParser.Parse(shortened, year, codepage: 30, maintenanceVersion: 6));
        }
    }

    [Theory]
    [InlineData(2007)]
    [InlineData(2018)]
    public void Parse_StringStreamWithMissingStrings_Throws(int year)
    {
        var error = Assert.Throws<DwgException>(() => Parse(year, Sample with { StringLimit = 6 }));

        Assert.Contains("exhausted", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Open_ReportsHeaderThroughInspect()
    {
        var document = OpenSynthetic(BuildHeader(2010, Sample));
        using var output = new StringWriter();

        Assert.Empty(document.Diagnostics);
        Assert.Equal(Sample.ExtMax, document.HeaderVariables!.ExtMax);
        Assert.Equal(DwgExitCodes.Ok, Program.InspectDocument(document, output));
        string text = output.ToString();
        Assert.Contains("Header: insunits=Millimeters", text, StringComparison.Ordinal);
        Assert.Contains("Stored model extents: min=(-10, -20, -1)  max=(1852.25, 111.5, 5.25)", text,
            StringComparison.Ordinal);
        Assert.Contains("Current layer: unresolved  (handle=10)", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(40)]
    [InlineData(400)]
    public void Open_TruncatedHeaderSection_ReportsADiagnosticAndNoValues(int length)
    {
        var document = OpenSynthetic(BuildHeader(2010, Sample)[..length]);

        Assert.Null(document.HeaderVariables);
        Assert.StartsWith("AcDb:Header:", Assert.Single(document.Diagnostics), StringComparison.Ordinal);
        using var json = JsonDocument.Parse(document.ToJson());
        Assert.False(json.RootElement.TryGetProperty("headerVariables", out _));
        using var output = new StringWriter();
        Assert.Equal(DwgExitCodes.Ok, Program.InspectDocument(document, output));
        Assert.DoesNotContain("Header: insunits", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("AcDb:Header:", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Inspect_CurrentLayerNotSet()
    {
        var fileHeader = FileHeader();
        var document = new DwgDocument("synthetic.dwg", fileHeader, [], headerVariables: new DwgHeaderVariables());
        using var output = new StringWriter();

        Assert.Equal(DwgExitCodes.Ok, Program.InspectDocument(document, output));
        Assert.Contains("Current layer: not set", output.ToString(), StringComparison.Ordinal);
    }

    private static IEnumerable<(string Name, object? Value)> TypedValues(DwgHeaderVariables header)
    {
        foreach (var (property, name) in TypedVariables)
        {
            yield return (name, typeof(DwgHeaderVariables).GetProperty(property)!.GetValue(header));
        }

        foreach (var (property, name) in HandleVariables)
        {
            ulong handle = (ulong)typeof(DwgHeaderHandles).GetProperty(property)!.GetValue(header.Handles)!;
            yield return (name, handle == 0 ? null : handle);
        }
    }

    private static void AssertAgree(DwgHeaderVariables header)
    {
        // A property added without a map entry fails here.
        Assert.Equal(
            typeof(DwgHeaderVariables).GetProperties().Select(p => p.Name)
                .Except(NotVariables).Order(StringComparer.Ordinal),
            TypedVariables.Select(pair => pair.Property).Order(StringComparer.Ordinal));
        Assert.Equal(
            typeof(DwgHeaderHandles).GetProperties().Select(p => p.Name).Order(StringComparer.Ordinal),
            HandleVariables.Select(pair => pair.Property).Order(StringComparer.Ordinal));

        foreach (var (name, value) in TypedValues(header))
        {
            Assert.Equal(value is not null, header.Variables.ContainsKey(name));
            if (value is not null)
            {
                Assert.Equal(value, header.Variables[name]);
            }
        }
    }

    private static DwgFileHeader FileHeader() => new()
    {
        Version = DwgVersionInfo.FromMagic("AC1024"u8.ToArray()),
        MaintenanceVersion = 6,
        PreviewOffset = 0,
        Codepage = 30,
    };

    private static JsonDocument WriteJson(DwgHeaderVariables header, out List<string> diagnostics)
    {
        var document = new DwgDocument("synthetic.dwg", FileHeader(), [], headerVariables: header);
        var reported = new List<string>();
        using var stream = new MemoryStream();
        DwgJsonExporter.Write(document, stream, new DwgJsonExportOptions { ReportDiagnostic = reported.Add });
        diagnostics = reported;
        return JsonDocument.Parse(stream.ToArray());
    }

    /// <summary>Opens an R2010 container whose only section is an uncompressed <c>AcDb:Header</c>.</summary>
    private static DwgDocument OpenSynthetic(byte[] section)
    {
        var page = new byte[0x20 + section.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(page, DataPageHeader.ExpectedPageType);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(8), (uint)section.Length);
        DwgCipher.UnmaskPageHeader(page.AsSpan(0, 0x20), 0);
        section.CopyTo(page.AsSpan(0x20));

        var fileHeader = FileHeader();
        var container = new R2004Container
        {
            Header = new DwgContainerHeader
            {
                FileHeader = fileHeader,
                SecurityFlags = 0,
                SummaryInfoOffset = 0,
                VbaProjectOffset = 0,
                FileId = "AcFssFcAJMB",
                LastPageNumber = 0,
                LastPageEndOffset = 0,
                BackupHeaderOffset = 0,
                GapCount = 0,
                PageCount = 0,
                PageMapPageNumber = 0,
                PageMapOffset = 0,
                SectionMapPageNumber = 0,
                PageTableLength = 0,
                GapTableLength = 0,
                StoredCrc32 = 0,
                HeaderCrcValid = true,
            },
            PageMap = new PageMap
            {
                Entries = [new PageMapEntry { Number = 1, Size = (uint)page.Length, FileOffset = 0, IsGap = false }],
            },
            SectionMap = new SectionMap
            {
                Sections =
                [
                    new SectionEntry
                    {
                        Name = "AcDb:Header",
                        Size = (ulong)section.Length,
                        PageCount = 1,
                        MaxPageSize = (uint)section.Length,
                        Compression = 1,
                        SectionId = 1,
                        Encryption = 0,
                        Pages = [new PageRef { PageNumber = 1, DataSize = (uint)section.Length, StartOffset = 0 }],
                    },
                ],
            },
            MaxDecompressedBytes = 1L << 30,
        };

        return new DwgDocument(
            "synthetic.dwg",
            container,
            fileHeader,
            new DwgReaderOptions { ReadSummaryInfo = false, ReadObjects = false, ReadMetadata = false, ReadClasses = false },
            page);
    }
}
