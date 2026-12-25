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
    [InlineData("primitives-ac1018.dwg")]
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
        Assert.Equal((short)256, hv.CeColorIndex); // BYLAYER
        // The fixture writer stores lineweight code 31, which AutoCAD uses for DEFAULT (29 is BYLAYER).
        Assert.Equal((short)-3, hv.CeLWeight);
        Assert.DoesNotContain(doc.Diagnostics, message => message.StartsWith("AcDb:Header", StringComparison.Ordinal));
        Assert.Equal(0x4CUL, hv.Handseed);
        Assert.NotNull(hv.CreatedUtc);
        Assert.NotNull(hv.ModifiedUtc);
        Assert.Equal(doc.AuxHeader?.CreatedUtc?.Date, hv.CreatedUtc?.Date);
        Assert.True(Guid.TryParse(hv.FingerprintGuid, out _));
        Assert.True(Guid.TryParse(hv.VersionGuid, out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Inspect_ReportsStoredExtentsAndCurrentLayer(bool resolveLayer)
    {
        var fileHeader = DwgDocument.Open(TestFiles.PublicDrawing("primitives-ac1032.dwg")).FileHeader;
        var header = new DwgHeaderVariables
        {
            ExtMin = new(-1.25, 2.5, -3),
            ExtMax = new(4, 7.75, 9),
            Handles = new() { CurrentLayer = 0xAB },
        };
        var doc = new DwgDocument("synthetic.dwg", fileHeader, [],
            headerVariables: header, layers: resolveLayer ? [new() { Handle = 0xAB, Name = "Walls" }] : []);
        using var stdout = new StringWriter();

        Assert.Equal(DwgExitCodes.Ok, Program.InspectDocument(doc, stdout));
        Assert.Contains("Stored model extents: min=(-1.25, 2.5, -3)  max=(4, 7.75, 9)", stdout.ToString(), StringComparison.Ordinal);
        Assert.Contains(resolveLayer ? "Current layer: Walls  (handle=AB)" : "Current layer: unresolved  (handle=AB)",
            stdout.ToString(), StringComparison.Ordinal);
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
}
