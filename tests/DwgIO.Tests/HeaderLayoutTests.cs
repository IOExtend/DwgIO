using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using DwgIO.Internal.Parsing;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

/// <summary>
/// <c>AcDb:Header</c> field order, built synthetically: inline strings and handles for R2004, and separate string
/// and handle streams for R2010 and later. Paper-space values come before model-space values, so the tests give
/// the two spaces different extents, a non-zero <c>$PSVPSCALE</c> and a non-zero <c>$PINSBASE</c> Z.
/// </summary>
public class HeaderLayoutTests
{
    private static readonly byte[] HeaderStartSentinel =
        [0xCF, 0x7B, 0x1F, 0x23, 0xFD, 0xDE, 0x38, 0xA9, 0x5F, 0x7C, 0x68, 0xB8, 0x4E, 0x6D, 0x33, 0x5F];

    private static readonly byte[] HeaderEndSentinel =
        [0x30, 0x84, 0xE0, 0xDC, 0x02, 0x21, 0xC7, 0x56, 0xA0, 0x83, 0x97, 0x47, 0xB1, 0x92, 0xCC, 0xA0];

    private static readonly HeaderSample Sample = new();

    [Theory]
    [InlineData(2004)]
    [InlineData(2007)]
    [InlineData(2010)]
    [InlineData(2013)]
    [InlineData(2018)]
    public void SyntheticHeader_ReadsModelAndPaperSpaceSeparately(int year)
    {
        var parsed = HeaderParser.Parse(BuildHeader(year, Sample), year, codepage: 30, templateMeasurement: 1, maintenanceVersion: 6);

        Assert.Equal(Sample.InsBase, parsed.InsBase);
        Assert.Equal(Sample.ExtMin, parsed.ExtMin);
        Assert.Equal(Sample.ExtMax, parsed.ExtMax);
        Assert.Equal(Sample.LimMin, parsed.LimMin);
        Assert.Equal(Sample.LimMax, parsed.LimMax);
        Assert.Equal(Sample.PInsBase, parsed.PInsBase);
        Assert.Equal(Sample.PExtMin, parsed.PExtMin);
        Assert.Equal(Sample.PExtMax, parsed.PExtMax);
        Assert.Equal(Sample.PLimMin, parsed.PLimMin);
        Assert.Equal(Sample.PLimMax, parsed.PLimMax);
    }

    [Theory]
    [InlineData(2004, false, false, false)]
    [InlineData(2007, false, false, true)]
    [InlineData(2010, false, true, false)]
    [InlineData(2013, false, true, true)]
    [InlineData(2018, true, false, false)]
    [InlineData(2004, true, false, true)]
    [InlineData(2010, true, true, false)]
    [InlineData(2018, true, true, true)]
    public void SyntheticHeader_ReadsEditingFlagsIndependently(int year, bool direction, bool mirror, bool generation)
    {
        var sample = Sample with
        {
            AngDir = direction,
            MirrText = mirror,
            PlineGen = generation,
            LimCheck = !generation,
            PLimCheck = !direction,
        };
        var parsed = HeaderParser.Parse(BuildHeader(year, sample), year, codepage: 30, maintenanceVersion: 6);
        Assert.Equal(direction, parsed.AngDir);
        Assert.Equal(mirror, parsed.MirrText);
        Assert.Equal(generation, parsed.PlineGen);
        Assert.Equal(!generation, parsed.LimCheck);
        Assert.Equal(!direction, parsed.PLimCheck);
        Assert.Equal((short)35, parsed.PdMode);
        Assert.Equal(0.625, parsed.PlineWid);
    }

    [Theory]
    [InlineData(2004)]
    [InlineData(2007)]
    [InlineData(2010)]
    [InlineData(2013)]
    [InlineData(2018)]
    public void SyntheticHeader_ReadsDisplayFlagsIndependently(int year)
    {
        for (int bits = 0; bits < 16; bits++)
        {
            var sample = Sample with
            {
                OrthoMode = (bits & 1) != 0,
                FillMode = (bits & 2) != 0,
                QTextMode = (bits & 4) != 0,
                PsLtScale = (bits & 8) != 0,
                PlineGen = (bits & 1) == 0,
                LimCheck = (bits & 8) == 0,
                RegenMode = (bits & 2) == 0,
            };
            var parsed = HeaderParser.Parse(BuildHeader(year, sample), year, codepage: 30, maintenanceVersion: 6);
            Assert.Equal(sample.OrthoMode, parsed.OrthoMode);
            Assert.Equal(sample.FillMode, parsed.FillMode);
            Assert.Equal(sample.QTextMode, parsed.QTextMode);
            Assert.Equal(sample.PsLtScale, parsed.PsLtScale);
            Assert.Equal(sample.PlineGen, parsed.PlineGen);
            Assert.Equal(sample.LimCheck, parsed.LimCheck);
            Assert.Equal((short)35, parsed.PdMode);
        }
    }

    [Theory]
    [InlineData(2004, true, false)]
    [InlineData(2007, false, true)]
    [InlineData(2010, true, true)]
    [InlineData(2013, false, false)]
    [InlineData(2018, true, false)]
    [InlineData(2018, false, true)]
    public void SyntheticHeader_ReadsLimitChecksIndependently(int year, bool model, bool paper)
    {
        var sample = Sample with { LimCheck = model, PLimCheck = paper };
        var parsed = HeaderParser.Parse(BuildHeader(year, sample), year, codepage: 30, maintenanceVersion: 6);
        Assert.Equal(model, parsed.LimCheck);
        Assert.Equal(paper, parsed.PLimCheck);
        Assert.Equal((short)35, parsed.PdMode);
        Assert.Equal(Sample.LimMin, parsed.LimMin);
        Assert.Equal(Sample.PLimMax, parsed.PLimMax);
    }

    [Theory]
    [InlineData(2004)]
    [InlineData(2007)]
    [InlineData(2010)]
    [InlineData(2013)]
    [InlineData(2018)]
    public void SyntheticHeader_ReadsScalarsStringsAndGuids(int year)
    {
        var parsed = HeaderParser.Parse(BuildHeader(year, Sample), year, codepage: 30, templateMeasurement: 1, maintenanceVersion: 6);

        Assert.Equal(DwgInsUnits.Millimeters, parsed.InsUnits);
        Assert.Equal(1, parsed.Measurement);
        Assert.Equal((short)2, parsed.LUnits);
        Assert.Equal((short)3, parsed.LUprec);
        Assert.Equal((short)1, parsed.AUnits);
        Assert.Equal((short)2, parsed.AUprec);
        Assert.Equal((short)35, parsed.PdMode);
        Assert.Equal(1.5, parsed.PdSize);
        Assert.Equal(2.5, parsed.LtScale);
        Assert.Equal(3.5, parsed.TextSize);
        Assert.Equal(0.05, parsed.TraceWid);
        Assert.Equal(0.1, parsed.SketchInc);
        Assert.Equal(0.25, parsed.FilletRad);
        Assert.Equal(0.75, parsed.ChamferA);
        Assert.Equal(1.125, parsed.ChamferB);
        Assert.Equal(2.25, parsed.ChamferC);
        Assert.Equal(-3.75, parsed.Thickness);
        Assert.Equal(0.625, parsed.PlineWid);
        Assert.Equal(0.5, parsed.CeLtScale);
        Assert.Equal(10.0, parsed.DimScale);
        Assert.Equal((short)-1, parsed.CeLWeight);
        Assert.Equal(new DateTime(2024, 1, 1, 12, 0, 0, DateTimeKind.Utc), parsed.CreatedUtc);
        Assert.Equal(new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc), parsed.ModifiedUtc);
        Assert.Equal(0x1234UL, parsed.Handseed);
        Assert.Equal("acad", parsed.MenuName);
        Assert.Equal("https://example.invalid/base/", parsed.HyperlinkBase);
        Assert.Equal("{11111111-2222-3333-4444-555555555555}", parsed.FingerprintGuid);
        Assert.Equal("{AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE}", parsed.VersionGuid);
    }

    [Theory]
    [InlineData(2004)]
    [InlineData(2007)]
    [InlineData(2010)]
    [InlineData(2013)]
    [InlineData(2018)]
    public void SyntheticHeader_ReadsExplicitAndByBlockLineWeight(int year)
    {
        var explicitWeight = HeaderParser.Parse(
            BuildHeader(year, Sample with { CeLWeight = 7 }), year, codepage: 30, maintenanceVersion: 6);
        Assert.Equal((short)25, explicitWeight.CeLWeight);
        Assert.Equal((short)25, explicitWeight.Variables["$CELWEIGHT"]);

        var byBlock = HeaderParser.Parse(
            BuildHeader(year, Sample with { CeLWeight = 30 }), year, codepage: 30, maintenanceVersion: 6);
        Assert.Equal((short)-2, byBlock.CeLWeight);
        Assert.Equal((short)-2, byBlock.Variables["$CELWEIGHT"]);
    }

    [Theory]
    [InlineData(2004)]
    [InlineData(2018)]
    public void SyntheticHeader_ReservedLineWeightCodesFallBackToDefaultAsUndecoded(int year)
    {
        // Codes 24 and 28 are not in the lineweight table; the fallback must not look like a stored DEFAULT.
        foreach (byte reserved in (byte[])[24, 28])
        {
            var parsed = HeaderParser.Parse(
                BuildHeader(year, Sample with { CeLWeight = reserved }), year, codepage: 30, maintenanceVersion: 6);
            Assert.Equal((short)-3, parsed.CeLWeight);
            Assert.Equal((short)-3, parsed.Variables["$CELWEIGHT"]);
            Assert.False(parsed.CeLWeightDecoded);
        }

        var genuine = HeaderParser.Parse(
            BuildHeader(year, Sample with { CeLWeight = 31 }), year, codepage: 30, maintenanceVersion: 6);
        Assert.Equal((short)-3, genuine.CeLWeight);
        Assert.Equal((short)-3, genuine.Variables["$CELWEIGHT"]);
        Assert.True(genuine.CeLWeightDecoded);
    }

    [Theory]
    [InlineData(2004)]
    [InlineData(2007)]
    [InlineData(2010)]
    [InlineData(2013)]
    [InlineData(2018)]
    public void SyntheticHeader_ReadsIndexedAndByBlockCurrentColor(int year)
    {
        // The top byte of the RGB word overrides the stored index; a non-zero stored index shows the override.
        var indexed = HeaderParser.Parse(
            BuildHeader(year, Sample with { CeColor = 0xC3000001 }), year, codepage: 30, maintenanceVersion: 6);
        Assert.Equal((short)1, indexed.CeColorIndex);
        Assert.Null(indexed.CeTrueColorRgb);
        Assert.Equal((short)1, indexed.Variables["$CECOLOR"]);

        var byBlock = HeaderParser.Parse(
            BuildHeader(year, Sample with { CeColor = 0xC1000000, CeColorIndex = 5 }),
            year, codepage: 30, maintenanceVersion: 6);
        Assert.Equal((short)0, byBlock.CeColorIndex);
        Assert.Null(byBlock.CeTrueColorRgb);
        Assert.Equal((short)0, byBlock.Variables["$CECOLOR"]);
    }

    [Theory]
    [InlineData(2004)]
    [InlineData(2007)]
    [InlineData(2010)]
    [InlineData(2013)]
    [InlineData(2018)]
    public void SyntheticHeader_ReadsHandleReferences(int year)
    {
        var parsed = HeaderParser.Parse(BuildHeader(year, Sample), year, codepage: 30, maintenanceVersion: 6);
        var handles = parsed.Handles;

        Assert.Equal(0x10UL, handles.CurrentLayer);
        Assert.Equal(0x11UL, handles.CurrentTextStyle);
        Assert.Equal(0x15UL, handles.CurrentLinetype);
        Assert.Equal(year >= 2007 ? 0x96UL : 0UL, handles.CurrentMaterial);
        Assert.Equal(0x27UL, handles.CurrentDimStyle);
        Assert.Equal(0x18UL, handles.CurrentMlineStyle);
        Assert.Equal(0x1UL, handles.BlockControl);
        Assert.Equal(0x2UL, handles.LayerControl);
        Assert.Equal(0x3UL, handles.StyleControl);
        Assert.Equal(0x5UL, handles.LinetypeControl);
        Assert.Equal(0x6UL, handles.ViewControl);
        Assert.Equal(0x7UL, handles.UcsControl);
        Assert.Equal(0x8UL, handles.VportControl);
        Assert.Equal(0x9UL, handles.AppIdControl);
        Assert.Equal(0xAUL, handles.DimStyleControl);
        Assert.Equal(0xDUL, handles.GroupDictionary);
        Assert.Equal(0x17UL, handles.MlineStyleDictionary);
        Assert.Equal(0xCUL, handles.NamedObjectsDictionary);
        Assert.Equal(0x1AUL, handles.LayoutsDictionary);
        Assert.Equal(0x19UL, handles.PlotSettingsDictionary);
        Assert.Equal(0xEUL, handles.PlotStylesDictionary);
        Assert.Equal(0x72UL, handles.MaterialsDictionary);
        Assert.Equal(0x73UL, handles.ColorsDictionary);
        Assert.Equal(year >= 2007 ? 0x99UL : 0UL, handles.VisualStyleDictionary);
        Assert.Equal(0x1BUL, handles.PaperSpaceBlockRecord);
        Assert.Equal(0x1FUL, handles.ModelSpaceBlockRecord);
        Assert.Equal(0x14UL, handles.ByLayerLinetype);
        Assert.Equal(0x13UL, handles.ByBlockLinetype);
        Assert.Equal(0x16UL, handles.ContinuousLinetype);
    }

    [Fact]
    public void SyntheticHeader_PlotStyleByObjectAddsTheCpsnidHandle()
    {
        var sample = Sample with { CePsnType = 3 };

        var parsed = HeaderParser.Parse(BuildHeader(2018, sample), 2018, codepage: 30);

        Assert.Equal(0x1FUL, parsed.Handles.ModelSpaceBlockRecord);
        Assert.Equal("{AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE}", parsed.VersionGuid);
    }

    [Fact]
    public void SyntheticHeader_R2010WithOldMaintenanceVersionHasNoSecondSizeWord()
    {
        byte[] withWord = BuildHeader(2010, Sample);
        byte[] withoutWord = [.. withWord.AsSpan(0, 20), .. withWord.AsSpan(24)];

        var parsed = HeaderParser.Parse(withoutWord, 2010, codepage: 30, maintenanceVersion: 3);

        Assert.Equal(Sample.ExtMax, parsed.ExtMax);
        Assert.Equal(0x1FUL, parsed.Handles.ModelSpaceBlockRecord);
    }

    [Theory]
    [InlineData(2007, 2200)]
    [InlineData(2007, 4400)]
    [InlineData(2018, 2200)]
    [InlineData(2018, 4400)]
    public void SyntheticHeader_ReadsExtendedStringStream(int year, int pathLength)
    {
        var sample = Sample with { HyperlinkBase = "https://example.invalid/" + new string('a', pathLength) };

        var parsed = HeaderParser.Parse(BuildHeader(year, sample), year, codepage: 30);

        Assert.Equal("acad", parsed.MenuName);
        Assert.Equal(sample.HyperlinkBase, parsed.HyperlinkBase);
        Assert.Equal("{AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE}", parsed.VersionGuid);
        Assert.Equal(0x1FUL, parsed.Handles.ModelSpaceBlockRecord);
    }

    [Fact]
    public void SyntheticHeader_R2007ReadsNonAsciiStrings()
    {
        var sample = Sample with { HyperlinkBase = "Чертежи/図面/\U0001F4D0" };

        var parsed = HeaderParser.Parse(BuildHeader(2007, sample), 2007, codepage: 30);

        Assert.Equal(sample.HyperlinkBase, parsed.HyperlinkBase);
        Assert.Equal("{AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE}", parsed.VersionGuid);
        Assert.Equal(0x1FUL, parsed.Handles.ModelSpaceBlockRecord);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(40u)] // ends inside the first data field
    [InlineData(uint.MaxValue)]
    public void SyntheticHeader_R2007RejectsADamagedBitSize(uint sizeInBits)
    {
        byte[] section = BuildHeader(2007, Sample);
        BinaryPrimitives.WriteUInt32LittleEndian(section.AsSpan(20), sizeInBits);

        Assert.Throws<DwgException>(() => HeaderParser.Parse(section, 2007, codepage: 30));
    }

    [Theory]
    [InlineData(0x7FFF)] // starts before the data
    [InlineData(0xFFFF)] // the second length word is made of text
    public void SyntheticHeader_R2007RejectsADamagedStringLength(int length)
    {
        byte[] section = BuildHeader(2007, Sample);
        var bits = new RecordBitWriter();
        foreach (byte b in section.AsSpan(20))
        {
            bits.WriteRawByte(b);
        }

        int sizeInBits = BinaryPrimitives.ReadInt32LittleEndian(section.AsSpan(20));
        bits.PatchBits(sizeInBits - 17, (ulong)((length & 0xFF) << 8 | length >> 8), 16);
        bits.ToArray().CopyTo(section, 20);

        Assert.Throws<DwgException>(() => HeaderParser.Parse(section, 2007, codepage: 30));
    }

    [Fact]
    public void SyntheticHeader_RejectsTruncatedStringAtEndOfStream()
    {
        var sample = Sample with { TruncatedProjectName = true };

        var error = Assert.Throws<DwgException>(() => HeaderParser.Parse(BuildHeader(2018, sample), 2018, codepage: 30));

        Assert.Contains("UTF-16 string", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2007)]
    [InlineData(2010)]
    public void SyntheticHeader_WithoutStringsReadsEmptyStrings(int year)
    {
        var sample = Sample with { WriteStrings = false };

        var parsed = HeaderParser.Parse(BuildHeader(year, sample), year, codepage: 30, maintenanceVersion: 6);

        Assert.Equal(string.Empty, parsed.MenuName);
        Assert.Equal(string.Empty, parsed.FingerprintGuid);
        Assert.Equal(Sample.ExtMax, parsed.ExtMax);
        Assert.Equal(0x1FUL, parsed.Handles.ModelSpaceBlockRecord);
    }

    [Fact]
    public void Parse_R13R14Header_IsRejected()
    {
        Assert.Throws<DwgException>(() => HeaderParser.Parse(BuildHeader(2004, Sample), 1997, codepage: 30));
    }

    [Theory]
    [InlineData("primitives-ac1018.dwg")]
    [InlineData("primitives-ac1024.dwg")]
    [InlineData("primitives-ac1027.dwg")]
    [InlineData("primitives-ac1032.dwg")]
    public void PublicDrawings_HeaderHandlesPointAtTheirObjects(string fileName)
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing(fileName));
        var handles = Assert.IsType<DwgHeaderVariables>(doc.HeaderVariables).Handles;
        var types = doc.Objects.ToDictionary(o => o.Handle, o => o.TypeName);

        Assert.Equal("BLOCK_CONTROL", types[handles.BlockControl]);
        Assert.Equal("LAYER_CONTROL", types[handles.LayerControl]);
        Assert.Equal("STYLE_CONTROL", types[handles.StyleControl]);
        Assert.Equal("LTYPE_CONTROL", types[handles.LinetypeControl]);
        Assert.Equal("VIEW_CONTROL", types[handles.ViewControl]);
        Assert.Equal("UCS_CONTROL", types[handles.UcsControl]);
        Assert.Equal("VPORT_CONTROL", types[handles.VportControl]);
        Assert.Equal("APPID_CONTROL", types[handles.AppIdControl]);
        Assert.Equal("DIMSTYLE_CONTROL", types[handles.DimStyleControl]);
        Assert.Equal("DICTIONARY", types[handles.NamedObjectsDictionary]);
        Assert.Equal("DICTIONARY", types[handles.GroupDictionary]);
        Assert.Equal("DICTIONARY", types[handles.LayoutsDictionary]);
        Assert.Equal("LTYPE", types[handles.ByLayerLinetype]);
        Assert.Equal("LTYPE", types[handles.ByBlockLinetype]);
        Assert.Equal("LTYPE", types[handles.ContinuousLinetype]);
        Assert.Equal("0", Assert.Single(doc.Layers, layer => layer.Handle == handles.CurrentLayer).Name);
        Assert.Equal("*Model_Space", Assert.Single(doc.Blocks, block => block.Handle == handles.ModelSpaceBlockRecord).Name, ignoreCase: true);
        Assert.Equal("*Paper_Space", Assert.Single(doc.Blocks, block => block.Handle == handles.PaperSpaceBlockRecord).Name, ignoreCase: true);
    }

    [Fact]
    public void Json_WritesPaperSpaceAndHandles()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing("primitives-ac1018.dwg"));
        using var parsed = JsonDocument.Parse(doc.ToJson());
        var hv = parsed.RootElement.GetProperty("headerVariables");

        Assert.True(hv.TryGetProperty("pExtMax", out _));
        Assert.True(hv.TryGetProperty("pLimMin", out _));
        var handles = hv.GetProperty("handles");
        Assert.Equal(doc.HeaderVariables!.Handles.ModelSpaceBlockRecord.ToString("X", System.Globalization.CultureInfo.InvariantCulture), handles.GetProperty("modelSpaceBlockRecord").GetString());
        Assert.Equal("1", handles.GetProperty("blockControl").GetString());
        Assert.False(handles.TryGetProperty("currentMaterial", out _)); // R2004 has no CMATERIAL
    }

    /// <summary>Values the synthetic builder writes; the handle values sit inline (R2004) or in the handle stream.</summary>
    internal sealed record HeaderSample
    {
        public DwgPoint3D InsBase { get; init; } = new(1, 2, 3);
        public DwgPoint3D ExtMin { get; init; } = new(-10, -20, -1);
        public DwgPoint3D ExtMax { get; init; } = new(1852.25, 111.5, 5.25);
        public DwgPoint2D LimMin { get; init; } = new(-5, -6);
        public DwgPoint2D LimMax { get; init; } = new(420, 297);
        public bool LimCheck { get; init; }
        public bool AngDir { get; init; }
        public bool MirrText { get; init; }
        public bool PlineGen { get; init; }
        public bool OrthoMode { get; init; }
        public bool FillMode { get; init; } = true;
        public bool QTextMode { get; init; }
        public bool PsLtScale { get; init; } = true;
        public bool RegenMode { get; init; } = true;
        public DwgPoint3D PInsBase { get; init; } = new(0.25, 0.5, 7);
        public DwgPoint3D PExtMin { get; init; } = new(1.125, 0.75, 0);
        public DwgPoint3D PExtMax { get; init; } = new(10.25, 7.125, 0);
        public DwgPoint2D PLimMin { get; init; } = new(-0.25, -0.5);
        public DwgPoint2D PLimMax { get; init; } = new(11.5, 8.5);
        public bool PLimCheck { get; init; }
        public string HyperlinkBase { get; init; } = "https://example.invalid/base/";
        public short CePsnType { get; init; }
        public bool WriteStrings { get; init; } = true;
        public bool TruncatedProjectName { get; init; }
        public uint CeColor { get; init; } = 0xC3000001;
        public short CeColorIndex { get; init; }
        public ulong ViewportEntityHeader { get; init; } = 0x71;
        public ulong ViewportEntityHeaderControl { get; init; } = 0x70;
        public byte EndCaps { get; init; }
        public byte JoinStyle { get; init; }
        public bool DisplayLineWeight { get; init; }
        public byte CeLWeight { get; init; } = 29;
        public double Latitude { get; init; } = 37.795;
        public int StringLimit { get; init; } = int.MaxValue;
    }

    internal static byte[] BuildHeader(int year, HeaderSample sample)
    {
        bool separate = year >= 2007;
        bool r2004 = year >= 2004;
        var w = new HeaderWriter(separate, year, sample.WriteStrings, sample.StringLimit);

        if (year >= 2013)
        {
            w.B(false, false, false); // REQUIREDVERSIONS: BLL with a byte count of 0
        }

        w.Bd(412148564080.0, 1, 1, 1);
        w.Tv("m", "", "", "");
        w.Bl(24, 0);
        if (!r2004)
        {
            w.H(sample.ViewportEntityHeader);
        }

        w.B(false, true, sample.PlineGen, sample.OrthoMode, sample.RegenMode, sample.FillMode,
            sample.QTextMode, sample.PsLtScale, sample.LimCheck); // DIMASO .. LIMCHECK
        if (r2004)
        {
            w.B(false); // undocumented, R2004+
        }

        w.B(true, false, sample.AngDir, false, sample.MirrText, true, true, sample.PLimCheck, true, true, false); // USRTIMER .. PELLIPSE
        w.Bs(1, 3); // PROXYGRAPHICS, TREEDEPTH
        w.Bs(2, 3, 1, 2); // LUNITS, LUPREC, AUNITS, AUPREC
        w.Bs(1, 35); // ATTMODE, PDMODE
        if (r2004)
        {
            w.Bl(0, 0, 0); // unknown longs, R2004+
        }

        w.Bs(0, 0, 0, 0, 0); // USERI1..5
        w.Bs(8, 6, 6, 6, 6, 6, 6, 3, 70, 0, 64, 4, 0, 50);
        w.Bd(2.5, 3.5, 0.05, 0.1, 0.25, -3.75, 0); // LTSCALE, TEXTSIZE, TRACEWID, SKETCHINC, FILLETRAD, THICKNESS, ANGBASE
        w.Bd(1.5, 0.625); // PDSIZE, PLINEWID
        w.Bd(0, 0, 0, 0, 0); // USERR1..5
        w.Bd(0.75, 1.125, 2.25, 0.4); // CHAMFERA..D
        w.Bd(0.5, 1, 0.5); // FACETRES, CMLSCALE, CELTSCALE
        w.Tv("acad"); // MENUNAME
        w.Bl(2460311, 43_200_000, 2460312, 0); // TDCREATE, TDUPDATE
        if (r2004)
        {
            w.Bl(0, 0, 0); // unknown longs, R2004+
        }

        w.Bl(0, 1000, 0, 0); // TDINDWG, TDUSRTIMER
        w.Cmc(sample.CeColor, "Red", sample.CeColorIndex); // CECOLOR, with a colour name to exercise the string routing
        w.HandleInData(0x1234); // HANDSEED
        w.H(0x10, 0x11, 0x15); // CLAYER, TEXTSTYLE, CELTYPE
        if (separate)
        {
            w.H(0x96); // CMATERIAL
        }

        w.H(0x27, 0x18); // DIMSTYLE, CMLSTYLE
        w.Bd(0.5); // PSVPSCALE

        w.P3(sample.PInsBase, sample.PExtMin, sample.PExtMax);
        w.P2Raw(sample.PLimMin, sample.PLimMax);
        w.Bd(0); // PELEVATION
        w.Ucs(0x30);

        w.P3(sample.InsBase, sample.ExtMin, sample.ExtMax);
        w.P2Raw(sample.LimMin, sample.LimMax);
        w.Bd(0); // ELEVATION
        w.Ucs(0x31);

        w.Tv("<> mm", ""); // DIMPOST, DIMAPOST
        w.Bd(10.0); // DIMSCALE
        w.Bd(0.18, 0.0625, 0.38, 0.18, 0, 0, 0, 0); // DIMASZ .. DIMTM
        if (separate)
        {
            w.Bd(1, 0.785); // DIMFXL, DIMJOGANG
            w.Bs(0); // DIMTFILL
            w.Cmc(0xC1000000, null); // DIMTFILLCLR
        }

        w.B(false, false, true, true, false, false); // DIMTOL .. DIMSE2
        w.Bs(0, 0, 0); // DIMTAD, DIMZIN, DIMAZIN
        if (separate)
        {
            w.Bs(0); // DIMARCSYM
        }

        w.Bd(0.18, 0.09, 0, 25.4, 1, 0, 1, 0.09); // DIMTXT .. DIMGAP
        w.Bd(0); // DIMALTRND
        w.B(false); // DIMALT
        w.Bs(2); // DIMALTD
        w.B(false, false, false, false); // DIMTOFL, DIMSAH, DIMTIX, DIMSOXD
        w.Cmc(0xC0000000, null);
        w.Cmc(0xC0000000, null);
        w.Cmc(0xC0000000, null); // DIMCLRD, DIMCLRE, DIMCLRT
        w.Bs(0, 4, 4, 2, 2, 0, 0, 2, 46, 0, 0); // DIMADEC .. DIMJUST
        w.B(false, false); // DIMSD1, DIMSD2
        w.Bs(1, 0, 0, 0); // DIMTOLJ .. DIMALTTZ
        w.B(false); // DIMUPT
        w.Bs(3); // DIMATFIT
        if (separate)
        {
            w.B(false); // DIMFXLON
        }

        if (year >= 2010)
        {
            w.B(false); // DIMTXTDIRECTION
            w.Bd(100);
            w.Tv(""); // DIMALTMZF, DIMALTMZS
            w.Bd(100);
            w.Tv(""); // DIMMZF, DIMMZS
        }

        w.H(0x11, 0, 0, 0, 0); // DIMTXSTY, DIMLDRBLK, DIMBLK, DIMBLK1, DIMBLK2
        if (separate)
        {
            w.H(0x61, 0x62, 0x63); // DIMLTYPE, DIMLTEX1, DIMLTEX2
        }

        w.Bs(0xFFFE, 0xFFFE); // DIMLWD, DIMLWE (-2)
        w.H(0x1, 0x2, 0x3, 0x5, 0x6, 0x7, 0x8, 0x9, 0xA); // table controls
        if (!r2004)
        {
            w.H(sample.ViewportEntityHeaderControl);
        }

        w.H(0xD, 0x17, 0xC); // ACAD_GROUP, ACAD_MLINESTYLE, named objects
        w.Bs(1, 70); // TSTACKALIGN, TSTACKSIZE
        w.Tv(sample.HyperlinkBase, ""); // HYPERLINKBASE, STYLESHEET
        w.H(0x1A, 0x19, 0xE); // layouts, plot settings, plot styles
        if (r2004)
        {
            w.H(0x72, 0x73); // materials, colors (R2004+)
        }

        if (separate)
        {
            w.H(0x99); // visual styles
        }

        if (year >= 2013)
        {
            w.H(0x9A); // undocumented
        }

        w.Bl(0x2800u | (sample.DisplayLineWeight ? 0u : 0x200u) |
            ((uint)sample.JoinStyle << 7) | ((uint)sample.EndCaps << 5) | sample.CeLWeight);
        w.Bs((ushort)DwgInsUnits.Millimeters);
        w.Bs((ushort)sample.CePsnType);
        if (sample.CePsnType == 3)
        {
            w.H(0x55); // CPSNID
        }

        w.Tv("{11111111-2222-3333-4444-555555555555}", "{AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE}");
        if (r2004)
        {
            w.Rc(0x7F, 0, 1, 2, 2, 0); // SORTENTS .. HALOGAP
            w.Bs(257, 257); // OBSCUREDCOLOR, INTERSECTIONCOLOR
            w.Rc(0, 1); // OBSCUREDLTYPE, INTERSECTIONDISPLAY
            if (sample.TruncatedProjectName)
            {
                w.TruncatedString(); // PROJECTNAME declares a character without storing it
            }
            else
            {
                w.Tv(""); // PROJECTNAME
            }
        }

        w.H(0x1B, 0x1F, 0x14, 0x13, 0x16); // *PAPER_SPACE, *MODEL_SPACE, BYLAYER, BYBLOCK, CONTINUOUS
        if (separate)
        {
            w.B(true); // CAMERADISPLAY
            w.Bl(0, 0); // unknown longs
            w.Bd(0); // unknown double
            w.Bd(2.5, 6.5, 2, 50, 70); // STEPSPERSEC, STEPSIZE, 3DDWFPREC, LENSLENGTH, CAMERAHEIGHT
            w.Rc(1, 1); // SOLIDHIST, SHOWHIST
            w.Bd(0.25, 80, 1.5, 1.625, 0.125, 0.375); // PSOLWIDTH, PSOLHEIGHT, LOFTANG1/2, LOFTMAG1/2
            w.Bs(7); // LOFTPARAM
            w.Rc(1); // LOFTNORMALS
            w.Bd(sample.Latitude, -122.394, 0.3); // LATITUDE, LONGITUDE, NORTHDIRECTION
            w.Bl(unchecked((uint)-8000)); // TIMEZONE
            w.Rc(1, 0, 2, 1); // LIGHTGLYPHDISPLAY, TILEMODELIGHTSYNCH, DWFFRAME, DGNFRAME
            w.B(false); // unknown
            w.Cmc(0xC2112233, null); // INTERFERECOLOR, a true colour
            w.H(0x81, 0x82, 0x83); // INTERFEREOBJVS, INTERFEREVPVS, DRAGVS
            w.Rc(3); // CSHADOW
            w.Bd(12.5); // SHADOWPLANELOCATION
        }

        byte[] payload = w.ToPayload();
        int offset = year >= 2010 ? 24 : 20;
        byte[] section = new byte[offset + payload.Length + 2 + HeaderEndSentinel.Length];
        HeaderStartSentinel.CopyTo(section, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(section.AsSpan(16, 4), (uint)payload.Length);
        payload.CopyTo(section, offset);
        HeaderEndSentinel.CopyTo(section, offset + payload.Length + 2);
        return section;
    }

    /// <summary>Writes header fields to the data stream, routing strings and handles like the R2007+ layout.</summary>
    private sealed class HeaderWriter(bool separate, int year, bool writeStrings, int stringLimit)
    {
        private readonly RecordBitWriter _data = new();
        private readonly RecordBitWriter _handles = new();
        private readonly RecordBitWriter _strings = new();
        private bool _anyString;
        private int _stringCount;

        public void B(params bool[] values)
        {
            foreach (bool value in values)
            {
                _data.WriteBit(value);
            }
        }

        public void Bs(params ushort[] values)
        {
            foreach (ushort value in values)
            {
                WriteBs(_data, value);
            }
        }

        public void Bl(params uint[] values)
        {
            foreach (uint value in values)
            {
                if (value == 0)
                {
                    _data.WriteTwoBits(2);
                }
                else if (value <= 0xFF)
                {
                    _data.WriteTwoBits(1);
                    _data.WriteRawByte((byte)value);
                }
                else
                {
                    _data.WriteTwoBits(0);
                    _data.WriteRawUInt32(value);
                }
            }
        }

        public void Bd(params double[] values)
        {
            foreach (double value in values)
            {
                if (value == 0)
                {
                    _data.WriteTwoBits(2);
                }
                else if (value == 1)
                {
                    _data.WriteTwoBits(1);
                }
                else
                {
                    _data.WriteTwoBits(0);
                    _data.WriteRawDouble(value);
                }
            }
        }

        public void Rc(params byte[] values)
        {
            foreach (byte value in values)
            {
                _data.WriteRawByte(value);
            }
        }

        public void P3(params DwgPoint3D[] points)
        {
            foreach (var p in points)
            {
                Bd(p.X, p.Y, p.Z);
            }
        }

        public void P2Raw(params DwgPoint2D[] points)
        {
            foreach (var p in points)
            {
                _data.WriteRawDouble(p.X);
                _data.WriteRawDouble(p.Y);
            }
        }

        public void TruncatedString() => WriteBs(_strings, 1);

        public void Tv(params string[] values)
        {
            foreach (string value in values)
            {
                if (!separate)
                {
                    byte[] bytes = Encoding.ASCII.GetBytes(value);
                    WriteBs(_data, (ushort)bytes.Length);
                    foreach (byte b in bytes)
                    {
                        _data.WriteRawByte(b);
                    }

                    continue;
                }

                if (!writeStrings || _stringCount++ >= stringLimit)
                {
                    continue;
                }

                _anyString = true;
                WriteBs(_strings, (ushort)value.Length);
                foreach (char c in value)
                {
                    _strings.WriteRawByte((byte)c);
                    _strings.WriteRawByte((byte)(c >> 8));
                }
            }
        }

        public void H(params ulong[] values)
        {
            foreach (ulong value in values)
            {
                WriteHandle(separate ? _handles : _data, value);
            }
        }

        public void HandleInData(ulong value) => WriteHandle(_data, value);

        public void Cmc(uint rgb, string? name, short index = 0)
        {
            if (year < 2004)
            {
                WriteBs(_data, (ushort)(index != 0 ? index : (short)(rgb & 0xFF)));
                return;
            }

            Bs((ushort)index);
            Bl(rgb);
            _data.WriteRawByte(name is null ? (byte)0 : (byte)1);
            if (name is not null)
            {
                Tv(name);
            }
        }

        /// <summary>UCS origin and axes, name, orthographic reference, view and base, and six origins.</summary>
        public void Ucs(ulong nameHandle)
        {
            P3(new DwgPoint3D(0, 0, 0), new DwgPoint3D(1, 0, 0), new DwgPoint3D(0, 1, 0));
            H(nameHandle, 0);
            Bs(0);
            H(0);
            for (int i = 0; i < 6; i++)
            {
                P3(new DwgPoint3D(0, 0, 0));
            }
        }

        public byte[] ToPayload()
        {
            if (!separate)
            {
                return _data.ToArray();
            }

            // R2007+: RL size in bits, data, string stream, its size word(s), the "has strings" flag, then handles.
            var payload = new RecordBitWriter();
            payload.WriteRawUInt32(0);
            CopyBits(_data, payload);
            if (_anyString)
            {
                int stringBits = _strings.BitsUsed;
                CopyBits(_strings, payload);
                if (stringBits >= 0x8000)
                {
                    int highWord = stringBits >> 15;
                    payload.WriteRawByte((byte)highWord);
                    payload.WriteRawByte((byte)(highWord >> 8));
                    stringBits = (stringBits & 0x7FFF) | 0x8000;
                }


                payload.WriteRawByte((byte)stringBits);
                payload.WriteRawByte((byte)(stringBits >> 8));
                payload.WriteBit(true);
            }
            else
            {
                payload.WriteBit(false);
            }

            int sizeInBits = payload.BitsUsed;
            CopyBits(_handles, payload);
            payload.PatchRawUInt32(0, (uint)sizeInBits);
            return payload.ToArray();
        }

        private static void CopyBits(RecordBitWriter from, RecordBitWriter to)
        {
            byte[] bytes = from.ToArray();
            for (int bit = 0; bit < from.BitsUsed; bit++)
            {
                to.WriteBit((bytes[bit / 8] & (0x80 >> (bit % 8))) != 0);
            }
        }

        private static void WriteBs(RecordBitWriter w, ushort value)
        {
            if (value == 0)
            {
                w.WriteTwoBits(2);
            }
            else if (value <= 0xFF)
            {
                w.WriteTwoBits(1);
                w.WriteRawByte((byte)value);
            }
            else
            {
                w.WritePackedShortRaw(value);
            }
        }

        private static void WriteHandle(RecordBitWriter w, ulong value)
        {
            int count = 0;
            for (ulong v = value; v != 0; v >>= 8)
            {
                count++;
            }

            w.WriteTwoBits(0); // code 3 (hard pointer) is 0011
            w.WriteTwoBits(3);
            w.WriteTwoBits((uint)(count >> 2));
            w.WriteTwoBits((uint)(count & 3));
            for (int i = count - 1; i >= 0; i--)
            {
                w.WriteRawByte((byte)(value >> (i * 8)));
            }
        }
    }
}
