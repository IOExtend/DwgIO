using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using DwgIO.Cli;
using DwgIO.Export;
using DwgIO.Internal.Parsing;
using DwgIO.Model;
using DwgIO.Scene;
using Xunit;

namespace DwgIO.Tests;

public class HeaderVariablesTests
{
    private static readonly byte[] HeaderStartSentinel =
        [0xCF, 0x7B, 0x1F, 0x23, 0xFD, 0xDE, 0x38, 0xA9, 0x5F, 0x7C, 0x68, 0xB8, 0x4E, 0x6D, 0x33, 0x5F];

    [Theory]
    [InlineData("primitives-ac1024.dwg")]
    [InlineData("primitives-ac1027.dwg")]
    [InlineData("primitives-ac1032.dwg")]
    public void PublicDrawings_DecodeHeaderVariablesAccurately(string fileName)
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing(fileName));

        Assert.NotNull(doc.HeaderVariables);
        var hv = doc.HeaderVariables!;

        Assert.Equal(DwgInsUnits.Unitless, hv.InsUnits);
        Assert.Equal(1, hv.Measurement);
        Assert.True(hv.IsMetric);
        Assert.Equal(".", hv.MenuName);
        Assert.Equal((short)2, hv.LUnits);
        Assert.Equal((short)4, hv.LUprec);
        Assert.Equal((short)0, hv.AUnits);
        Assert.Equal((short)0, hv.AUprec);
        Assert.Equal((short)0, hv.PdMode);
        Assert.Equal(0.0, hv.PdSize);
        Assert.Equal(1.0, hv.LtScale);
        Assert.Equal(2.5, hv.TextSize);
        Assert.Equal(1.0, hv.CeLtScale);
        Assert.Equal(1.0, hv.DimScale);
        Assert.Equal((short)0, hv.CeColorIndex);
        Assert.Equal((short)-1, hv.CeLWeight);
        Assert.Equal(0x4CUL, hv.Handseed);
        Assert.NotNull(hv.CreatedUtc);
        Assert.NotNull(hv.ModifiedUtc);
        Assert.Equal(doc.AuxHeader?.CreatedUtc?.Date, hv.CreatedUtc?.Date);
        Assert.True(Guid.TryParse(hv.FingerprintGuid, out _));
        Assert.True(Guid.TryParse(hv.VersionGuid, out _));
    }

    [Fact]
    public void ReadHeader_Disabled_LeavesHeaderVariablesNull()
    {
        var doc = DwgDocument.Open(
            TestFiles.PublicDrawing("primitives-ac1032.dwg"),
            new DwgReaderOptions { ReadHeader = false });

        Assert.Null(doc.HeaderVariables);
    }

    [Fact]
    public void JsonAndCli_IncludeHeaderVariablesAndPdMode()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing("primitives-ac1032.dwg"));
        using var parsed = JsonDocument.Parse(doc.ToJson());

        Assert.True(parsed.RootElement.TryGetProperty("headerVariables", out var hvJson));
        Assert.Equal("Unitless", hvJson.GetProperty("insUnits").GetString());
        Assert.Equal(2, hvJson.GetProperty("lUnits").GetInt32());
        Assert.Equal(0x4C, hvJson.GetProperty("handseed").GetInt64());
        Assert.Equal(".", hvJson.GetProperty("menuName").GetString());

        using var stdout = new StringWriter();
        int exit = Program.InspectDocument(doc, stdout);
        Assert.Equal(DwgExitCodes.Ok, exit);
        Assert.Contains("Header: insunits=Unitless", stdout.ToString(), StringComparison.Ordinal);

        using var ms = new MemoryStream();
        DwgIO.Export.DwgViewerExport.ExportToStream(doc, ms, new DwgViewerOptions { Mode = DwgViewerMode.Cad2D }, "m");
        string html = Encoding.UTF8.GetString(ms.ToArray());
        Assert.Contains("id=\"ioviewer-meta\"", html, StringComparison.Ordinal);
        Assert.Contains("\"initial2DMode\":true", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(DwgInsUnits.Millimeters, true, "mm", 0.001, false)]
    [InlineData(DwgInsUnits.Centimeters, true, "cm", 0.01, false)]
    [InlineData(DwgInsUnits.Meters, true, "m", 1.0, false)]
    [InlineData(DwgInsUnits.Feet, true, "ft", 0.3048, false)]
    [InlineData(DwgInsUnits.Inches, true, "in", 0.0254, false)]
    [InlineData(DwgInsUnits.Unitless, false, "m", 1.0, true)]
    public void SceneReader_UseDrawingUnits_MapsInsUnitsAndFallsBackCleanly(
        DwgInsUnits insUnits,
        bool expectedMapped,
        string expectedUnit,
        double expectedScale,
        bool expectedAssumed)
    {
        var hv = new DwgHeaderVariables { InsUnits = insUnits };
        Assert.Equal(expectedMapped, hv.TryGetSceneUnit(out string mapped));
        if (expectedMapped)
        {
            Assert.Equal(expectedUnit, mapped);
        }

        var doc = new DwgDocument(
            "synthetic.dwg",
            new DwgFileHeader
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
            },
            [],
            headerVariables: hv);

        var result = DwgSceneReader.Read(doc, new DwgSceneOptions { ModelKey = "synthetic", UseDrawingUnits = true });
        Assert.Equal(expectedUnit, result.LengthUnit);
        Assert.Equal(expectedScale, result.MetresPerUnit);
        Assert.Equal(expectedAssumed, result.UnitAssumed);

        // When UseDrawingUnits is false (default), LengthUnit stays as caller configured.
        var defaultResult = DwgSceneReader.Read(doc, new DwgSceneOptions { ModelKey = "synthetic" });
        Assert.Equal("m", defaultResult.LengthUnit);
        Assert.True(defaultResult.UnitAssumed);
    }

    [Fact]
    public void Cli_ObjUsesMetresByDefaultAndHeaderUnitsOnRequest()
    {
        var seed = DwgDocument.Open(TestFiles.PublicDrawing("primitives-ac1032.dwg"));
        var document = new DwgDocument(
            "synthetic.dwg", seed.FileHeader, seed.Entities,
            headerVariables: new DwgHeaderVariables { InsUnits = DwgInsUnits.Millimeters });
        string directory = Directory.CreateTempSubdirectory("dwgio-units-").FullName;
        try
        {
            string defaultPath = Path.Combine(directory, "default.obj");
            string autoPath = Path.Combine(directory, "auto.obj");
            Assert.Equal(DwgExitCodes.Ok, Program.ExportDocument(document, defaultPath, TextWriter.Null, TextWriter.Null));
            Assert.Equal(DwgExitCodes.Ok, Program.ExportDocument(document, autoPath, TextWriter.Null, TextWriter.Null, unit: "auto"));
            Assert.Contains("v 1 2 3", File.ReadLines(defaultPath));
            Assert.Contains("v 0.001 0.002 0.003", File.ReadLines(autoPath));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void SyntheticR2004Header_DecodesInlineStringsAndVariables()
    {
        byte[] section = BuildSyntheticR2004Header(
            insUnits: DwgInsUnits.Millimeters,
            pdMode: 35,
            pdSize: 1.5,
            ltScale: 2.5,
            ceLtScale: 0.5,
            dimScale: 10.0,
            extMin: new DwgPoint3D(-10, -20, -1),
            extMax: new DwgPoint3D(100, 200, 5),
            limMin: new DwgPoint2D(0, 0),
            limMax: new DwgPoint2D(420, 297),
            handseed: 0x123UL,
            fingerprintGuid: "{11111111-2222-3333-4444-555555555555}",
            versionGuid: "{AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE}");

        var parsed = HeaderParser.Parse(section, year: 2004, codepage: 30, templateMeasurement: 1);

        Assert.Equal(DwgInsUnits.Millimeters, parsed.InsUnits);
        Assert.Equal(1, parsed.Measurement);
        Assert.Equal((short)35, parsed.PdMode);
        Assert.Equal(1.5, parsed.PdSize);
        Assert.Equal(2.5, parsed.LtScale);
        Assert.Equal(0.5, parsed.CeLtScale);
        Assert.Equal(10.0, parsed.DimScale);
        Assert.Equal(new DwgPoint3D(-10, -20, -1), parsed.ExtMin);
        Assert.Equal(new DwgPoint3D(100, 200, 5), parsed.ExtMax);
        Assert.Equal(new DwgPoint2D(0, 0), parsed.LimMin);
        Assert.Equal(new DwgPoint2D(420, 297), parsed.LimMax);
        Assert.Equal(0x123UL, parsed.Handseed);
        Assert.Equal("{11111111-2222-3333-4444-555555555555}", parsed.FingerprintGuid);
        Assert.Equal("{AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE}", parsed.VersionGuid);
    }

    [Fact]
    public void Parse_MalformedHeaders_ThrowDwgException()
    {
        Assert.Throws<DwgException>(() => HeaderParser.Parse(new byte[10], year: 2018, codepage: 30));

        byte[] badSentinel = new byte[40];
        Assert.Throws<DwgException>(() => HeaderParser.Parse(badSentinel, year: 2018, codepage: 30));

        byte[] emptyPayload = new byte[24];
        HeaderStartSentinel.CopyTo(emptyPayload, 0);
        Assert.Throws<DwgException>(() => HeaderParser.Parse(emptyPayload, year: 2018, codepage: 30));

        byte[] truncated = new byte[28];
        HeaderStartSentinel.CopyTo(truncated, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(truncated.AsSpan(16, 4), 100);
        Assert.Throws<DwgException>(() => HeaderParser.Parse(truncated, year: 2018, codepage: 30));
    }

    private static byte[] BuildSyntheticR2004Header(
        DwgInsUnits insUnits,
        short pdMode,
        double pdSize,
        double ltScale,
        double ceLtScale,
        double dimScale,
        DwgPoint3D extMin,
        DwgPoint3D extMax,
        DwgPoint2D limMin,
        DwgPoint2D limMax,
        ulong handseed,
        string fingerprintGuid,
        string versionGuid)
    {
        var w = new RecordBitWriter();

        // 4 preamble BDs, 3 preamble BLs, 4 TV strings.
        for (int i = 0; i < 4; i++) w.WriteTwoBits(2);
        for (int i = 0; i < 3; i++) w.WriteTwoBits(2);
        for (int i = 0; i < 4; i++) WriteAsciiString(w, "");

        // 19 bit toggles.
        for (int i = 0; i < 19; i++) w.WriteBit(false);

        w.WriteTwoBits(2); // PROXYGRAPHICS
        w.WriteTwoBits(2); // TREEDEPTH
        WritePackedShort(w, 2); // LUNITS
        WritePackedShort(w, 4); // LUPREC
        WritePackedShort(w, 0); // AUNITS
        WritePackedShort(w, 0); // AUPREC
        WritePackedShort(w, 1); // ATTMODE
        WritePackedShort(w, (ushort)pdMode);
        for (int i = 0; i < 3; i++) w.WriteTwoBits(2);
        for (int i = 0; i < 5; i++) w.WriteTwoBits(2);
        for (int i = 0; i < 14; i++) w.WriteTwoBits(2);

        WritePackedDouble(w, ltScale);
        WritePackedDouble(w, 2.5); // TEXTSIZE
        for (int i = 0; i < 5; i++) w.WriteTwoBits(2);
        WritePackedDouble(w, pdSize);
        w.WriteTwoBits(2); // PLINEWID
        for (int i = 0; i < 5; i++) w.WriteTwoBits(2);
        for (int i = 0; i < 4; i++) w.WriteTwoBits(2);
        w.WriteTwoBits(2); // FACETRES
        w.WriteTwoBits(2); // CMLSCALE
        WritePackedDouble(w, ceLtScale);

        WriteAsciiString(w, "."); // MENUNAME
        for (int i = 0; i < 4; i++) w.WriteTwoBits(2); // TDCREATE, TDUPDATE
        for (int i = 0; i < 3; i++) w.WriteTwoBits(2);
        for (int i = 0; i < 4; i++) w.WriteTwoBits(2); // TDINDWG, TDUSRTIMER

        // CECOLOR (R2004 CMC)
        w.WriteTwoBits(2);
        w.WriteTwoBits(2);
        w.WriteRawByte(0);

        // HANDSEED (4-bit code 0, 4-bit counter 2 -> 0x02 byte, followed by big-endian handle bytes)
        w.WriteRawByte(0x02);
        w.WriteRawByte((byte)((handseed >> 8) & 0xFF));
        w.WriteRawByte((byte)(handseed & 0xFF));

        WritePoint3D(w, new DwgPoint3D(0, 0, 0));
        w.WriteTwoBits(2);
        WritePoint3D(w, extMin);
        WritePoint3D(w, extMax);
        w.WriteRawDouble(limMin.X);
        w.WriteRawDouble(limMin.Y);
        w.WriteRawDouble(limMax.X);
        w.WriteRawDouble(limMax.Y);
        w.WriteTwoBits(2); // ELEVATION

        SkipSyntheticUcsBlock(w);

        for (int i = 0; i < 3; i++) WritePoint3D(w, new DwgPoint3D(0, 0, 0));
        for (int i = 0; i < 4; i++) w.WriteRawDouble(0);
        w.WriteTwoBits(2); // PELEVATION
        SkipSyntheticUcsBlock(w);

        WritePackedDouble(w, dimScale);
        for (int i = 0; i < 8; i++) w.WriteTwoBits(2);
        for (int i = 0; i < 6; i++) w.WriteBit(false);
        for (int i = 0; i < 3; i++) w.WriteTwoBits(2);
        for (int i = 0; i < 9; i++) w.WriteTwoBits(2);
        w.WriteBit(false);
        w.WriteTwoBits(2);
        for (int i = 0; i < 4; i++) w.WriteBit(false);
        for (int i = 0; i < 3; i++)
        {
            w.WriteTwoBits(2);
            w.WriteTwoBits(2);
            w.WriteRawByte(0);
        }

        for (int i = 0; i < 11; i++) w.WriteTwoBits(2);
        w.WriteBit(false);
        w.WriteBit(false);
        for (int i = 0; i < 4; i++) w.WriteTwoBits(2);
        w.WriteBit(false);
        w.WriteTwoBits(2);
        w.WriteTwoBits(2); // DIMLWD
        w.WriteTwoBits(2); // DIMLWE
        w.WriteTwoBits(2);
        w.WriteTwoBits(2);
        WritePackedInt(w, 0x0E1F); // Flags (CELWEIGHT=-1)
        WritePackedShort(w, (ushort)insUnits);
        WriteAsciiString(w, "");
        WriteAsciiString(w, "");
        WriteAsciiString(w, fingerprintGuid);
        WriteAsciiString(w, versionGuid);

        byte[] payload = w.ToArray();
        byte[] section = new byte[20 + payload.Length];
        HeaderStartSentinel.CopyTo(section, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(section.AsSpan(16, 4), (uint)payload.Length);
        payload.CopyTo(section, 20);
        return section;
    }

    private static void WritePackedShort(RecordBitWriter w, ushort value)
    {
        if (value == 0)
        {
            w.WriteTwoBits(2);
        }
        else if (value <= 255)
        {
            w.WriteTwoBits(1);
            w.WriteRawByte((byte)value);
        }
        else
        {
            w.WritePackedShortRaw(value);
        }
    }

    private static void WritePackedInt(RecordBitWriter w, uint value)
    {
        w.WriteTwoBits(0);
        w.WriteRawByte((byte)(value & 0xFF));
        w.WriteRawByte((byte)((value >> 8) & 0xFF));
        w.WriteRawByte((byte)((value >> 16) & 0xFF));
        w.WriteRawByte((byte)((value >> 24) & 0xFF));
    }

    private static void WritePackedDouble(RecordBitWriter w, double value)
    {
        if (value == 0.0)
        {
            w.WriteTwoBits(2);
        }
        else if (value == 1.0)
        {
            w.WriteTwoBits(1);
        }
        else
        {
            w.WriteTwoBits(0);
            w.WriteRawDouble(value);
        }
    }

    private static void WritePoint3D(RecordBitWriter w, DwgPoint3D p)
    {
        WritePackedDouble(w, p.X);
        WritePackedDouble(w, p.Y);
        WritePackedDouble(w, p.Z);
    }

    private static void SkipSyntheticUcsBlock(RecordBitWriter w)
    {
        for (int i = 0; i < 3; i++) WritePoint3D(w, new DwgPoint3D(0, 0, 0));
        w.WriteTwoBits(2);
        for (int i = 0; i < 6; i++) WritePoint3D(w, new DwgPoint3D(0, 0, 0));
    }

    private static void WriteAsciiString(RecordBitWriter w, string value)
    {
        WritePackedShort(w, (ushort)value.Length);
        foreach (byte b in Encoding.ASCII.GetBytes(value))
        {
            w.WriteRawByte(b);
        }
    }
}
