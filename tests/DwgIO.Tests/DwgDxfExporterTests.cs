using System.Globalization;
using System.Text;
using System.Text.Json;
using DwgIO.Cli;
using DwgIO.Dxf;
using DwgIO.Internal.Parsing;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

public class DwgDxfExporterTests
{
    private static readonly string[] PrimitiveKinds = ["LINE", "POINT", "ARC", "CIRCLE"];
    private static readonly int[] PolylineDxfCoordinateCodes = [10, 20, 30];

    [Fact]
    public void Write_ProvidesStandardTablesEvenWithoutText()
    {
        using var stream = new MemoryStream();
        var document = CreateDrawing([Entity(DwgEntityKind.Line, [1, 2, 3, 4, 5, 6])]);
        Assert.Equal(1, DwgDxfExporter.Write(document, stream).Written);
        var records = Records(Encoding.UTF8.GetString(stream.ToArray()), "TABLES");
        var tables = records.Where(r => r[0].Single() == "TABLE").ToDictionary(r => r[2].Single());
        foreach (string name in new[] { "VPORT", "LTYPE", "LAYER", "STYLE", "VIEW", "UCS", "APPID", "DIMSTYLE", "BLOCK_RECORD" })
        {
            Assert.Contains(name, tables.Keys);
        }

        var appId = Assert.Single(records, r => r[0].Single() == "APPID");
        Assert.Equal("ACAD", appId[2].Single());
        Assert.Equal(tables["APPID"][5].Single(), appId[330].Single());
        Assert.Collection(appId[100],
            marker => Assert.Equal("AcDbSymbolTableRecord", marker),
            marker => Assert.Equal("AcDbRegAppTableRecord", marker));
    }

    [Fact]
    public void Write_ResolvesTheNormalPlotStyleForEveryLayer()
    {
        using var stream = new MemoryStream();
        var document = CreateDrawing([Entity(DwgEntityKind.Line, [1, 2, 3, 4, 5, 6], layer: "Geometry")]);
        Assert.Equal(1, DwgDxfExporter.Write(document, stream).Written);
        string text = Encoding.UTF8.GetString(stream.ToArray());
        var objects = Records(text, "OBJECTS");
        var root = objects[0];
        Assert.Equal("DICTIONARY", root[0].Single());
        Assert.Equal("0", root[330].Single());
        var styles = Assert.Single(objects, r => r[5].Single() == DictionaryEntry(root, "ACAD_PLOTSTYLENAME"));
        Assert.Equal("ACDBDICTIONARYWDFLT", styles[0].Single());
        Assert.Equal(root[5].Single(), styles[330].Single());
        Assert.Contains("AcDbDictionaryWithDefault", styles[100]);
        string normalHandle = DictionaryEntry(styles, "Normal");
        Assert.Equal(normalHandle, styles[340].Single());
        var normal = Assert.Single(objects, r => r[5].Single() == normalHandle);
        Assert.Equal("ACDBPLACEHOLDER", normal[0].Single());
        Assert.Equal(styles[5].Single(), normal[330].Single());

        var tables = Records(text, "TABLES");
        var layers = tables.Where(r => r[0].Single() == "LAYER").ToDictionary(r => r[2].Single());
        Assert.Contains("0", layers.Keys);
        Assert.Contains("Geometry", layers.Keys);
        Assert.All(layers.Values, layer => Assert.Equal(normalHandle, layer[390].Single()));

        // A valid link must not also identify a table, block or entity.
        var handles = tables.Concat(Records(text, "BLOCKS")).Concat(Entities(text)).Concat(objects)
            .SelectMany(r => r[5].Concat(r[105])).ToArray();
        Assert.Equal(handles.Length, handles.Distinct(StringComparer.OrdinalIgnoreCase).Count());

        static string DictionaryEntry(ILookup<int, string> dictionary, string name) =>
            Assert.Single(dictionary[3].Zip(dictionary[350]), entry => entry.First == name).Second;
    }

    [Theory]
    [InlineData("editing-flags-ac1024.dwg", true, false, true)]
    [InlineData("editing-flags-ac1032.dwg", false, true, false)]
    public void Write_PublicEditingFlagsDoNotOverrideExistingEntities(string file, bool direction, bool mirror, bool generation)
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing(file));
        var header = Assert.IsType<DwgHeaderVariables>(document.HeaderVariables);
        Assert.Equal(direction, header.AngDir);
        Assert.Equal(mirror, header.MirrText);
        Assert.Equal(generation, header.PlineGen);
        using var stream = new MemoryStream();
        Assert.Equal(4, DwgDxfExporter.Write(document, stream).Written);
        string text = Encoding.UTF8.GetString(stream.ToArray());
        using var json = JsonDocument.Parse(document.ToJson());
        var written = json.RootElement.GetProperty("headerVariables");
        foreach (var (variable, property, expected) in new[]
        {
            ("$ANGDIR", "angDir", direction),
            ("$MIRRTEXT", "mirrText", mirror),
            ("$PLINEGEN", "plineGen", generation),
        })
        {
            Assert.Contains($"9\r\n{variable}\r\n70\r\n{(expected ? 1 : 0)}\r\n", text, StringComparison.Ordinal);
            Assert.Equal(expected, written.TryGetProperty(property, out var flag));
            if (expected) Assert.True(flag.GetBoolean());
        }

        var entities = Entities(text);
        var arc = Assert.Single(entities, e => e[0].Single() == "ARC");
        Assert.Equal(17, double.Parse(arc[50].Single(), CultureInfo.InvariantCulture), 10);
        Assert.Equal(98, double.Parse(arc[51].Single(), CultureInfo.InvariantCulture), 10);
        var label = Assert.Single(entities, e => e[0].Single() == "TEXT");
        Assert.Equal("Existing text", label[1].Single());
        Assert.Equal(25, double.Parse(label[50].Single(), CultureInfo.InvariantCulture), 10);
        Assert.Equal("1.5", label[40].Single());
        var polyline = Assert.Single(entities, e => e[0].Single() == "LWPOLYLINE");
        int flags = polyline.Contains(70) ? int.Parse(polyline[70].Single(), CultureInfo.InvariantCulture) : 0;
        Assert.Equal(generation ? 0 : 128, flags & 128);
    }

    [Theory]
    [InlineData("display-flags-ac1024.dwg", true, false, true, false)]
    [InlineData("display-flags-ac1032.dwg", false, true, false, true)]
    public void Write_PublicDisplayFlagsKeepExistingGeometry(string file, bool ortho, bool fill, bool qtext, bool paperScale)
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing(file));
        var header = Assert.IsType<DwgHeaderVariables>(document.HeaderVariables);
        Assert.Equal(ortho, header.OrthoMode);
        Assert.Equal(fill, header.FillMode);
        Assert.Equal(qtext, header.QTextMode);
        Assert.Equal(paperScale, header.PsLtScale);
        using var stream = new MemoryStream();
        Assert.Equal(4, DwgDxfExporter.Write(document, stream).Written);
        string text = Encoding.UTF8.GetString(stream.ToArray());
        using var json = JsonDocument.Parse(document.ToJson());
        var written = json.RootElement.GetProperty("headerVariables");
        foreach (var (variable, property, expected) in new[]
        {
            ("$ORTHOMODE", "orthoMode", ortho),
            ("$FILLMODE", "fillMode", fill),
            ("$QTEXTMODE", "qTextMode", qtext),
            ("$PSLTSCALE", "psLtScale", paperScale),
        })
        {
            Assert.Contains($"9\r\n{variable}\r\n70\r\n{(expected ? 1 : 0)}\r\n", text, StringComparison.Ordinal);
            Assert.Equal(expected, written.TryGetProperty(property, out var flag));
            if (expected) Assert.True(flag.GetBoolean());
        }

        var entities = Entities(text);
        var line = Assert.Single(entities, e => e[0].Single() == "LINE");
        Assert.Equal("1", line[10].Single());
        Assert.Equal("2", line[20].Single());
        Assert.Equal("3", line[30].Single());
        Assert.Equal("5", line[11].Single());
        Assert.Equal("6", line[21].Single());
        Assert.Equal("7", line[31].Single());
        var solid = Assert.Single(entities, e => e[0].Single() == "SOLID");
        Assert.Equal("1", solid[10].Single());
        Assert.Equal("1", solid[20].Single());
        Assert.Equal("2", solid[13].Single());
        Assert.Equal("3", solid[23].Single());
        var polyline = Assert.Single(entities, e => e[0].Single() == "LWPOLYLINE");
        Assert.Equal("0.3,0.8,1.5", string.Join(",", polyline[40]));
        Assert.Equal("0.8,1.5,0.3", string.Join(",", polyline[41]));
        var label = Assert.Single(entities, e => e[0].Single() == "TEXT");
        Assert.Equal("Display settings", label[1].Single());
        Assert.Equal(25, double.Parse(label[50].Single(), CultureInfo.InvariantCulture), 10);
        Assert.Equal("1.5", label[40].Single());
    }

    [Theory]
    [InlineData(0, -2)]
    [InlineData(256, -1)]
    [InlineData(1, -3)]
    [InlineData(255, 211)]
    [InlineData(142, 25)]
    [InlineData(7, 0)]
    public void Write_CurrentAppearanceDoesNotOverrideByLayerEntities(short color, short weight)
    {
        var header = new DwgHeaderVariables { CeColorIndex = color, CeLWeight = weight };
        var line = Entity(DwgEntityKind.Line, [0, 0, 0, 3, 4, 5]);
        using var stream = new MemoryStream();
        DwgDxfExporter.Write(CreateDrawing([line], header), stream);
        string text = Encoding.UTF8.GetString(stream.ToArray());
        Assert.Contains($"9\r\n$CECOLOR\r\n62\r\n{color}\r\n", text, StringComparison.Ordinal);
        Assert.Contains($"9\r\n$CELWEIGHT\r\n370\r\n{weight}\r\n", text, StringComparison.Ordinal);
        var written = Assert.Single(Entities(text));
        Assert.Empty(written[62]);
        Assert.Empty(written[370]);
    }

    [Theory]
    [InlineData(2004)]
    [InlineData(2018)]
    public void Write_ReaderHeaderOmitsCurrentLineWeightOnlyWhenTheCodeIsReserved(int year)
    {
        // The packed code in the header decodes through the reader, so the exporter sees what the file stores.
        byte[] reserved = HeaderLayoutTests.BuildHeader(year, new HeaderLayoutTests.HeaderSample { CeLWeight = 24 });
        byte[] reservedOther = HeaderLayoutTests.BuildHeader(year, new HeaderLayoutTests.HeaderSample { CeLWeight = 28 });
        byte[] genuineDefault = HeaderLayoutTests.BuildHeader(year, new HeaderLayoutTests.HeaderSample { CeLWeight = 31 });

        foreach (byte[] bytes in (byte[][])[reserved, reservedOther])
        {
            string text = WriteHeaderText(HeaderParser.Parse(bytes, year, codepage: 30, maintenanceVersion: 6));
            Assert.DoesNotContain("$CELWEIGHT", text, StringComparison.Ordinal);
        }

        string defaultText = WriteHeaderText(HeaderParser.Parse(genuineDefault, year, codepage: 30, maintenanceVersion: 6));
        Assert.Contains("9\r\n$CELWEIGHT\r\n370\r\n-3\r\n", defaultText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2004)]
    [InlineData(2018)]
    public void Write_ReaderHeaderOmitsCurrentColorOnlyWhenTheColorMethodIsUnrecognized(int year)
    {
        // An unknown method (foreground 0xC5, 0xFF) stores index 0, which is BYBLOCK; it must not be written as BYBLOCK.
        foreach (uint unknown in (uint[])[0xC5000000, 0xFF000000])
        {
            byte[] bytes = HeaderLayoutTests.BuildHeader(year, new HeaderLayoutTests.HeaderSample { CeColor = unknown, CeColorIndex = 0 });
            string text = WriteHeaderText(HeaderParser.Parse(bytes, year, codepage: 30, maintenanceVersion: 6));
            Assert.DoesNotContain("$CECOLOR", text, StringComparison.Ordinal);
        }

        // Genuine BYBLOCK (0xC1) and an indexed colour (0xC3) keep their group 62 value.
        byte[] byBlock = HeaderLayoutTests.BuildHeader(year, new HeaderLayoutTests.HeaderSample { CeColor = 0xC1000000, CeColorIndex = 0 });
        Assert.Contains("9\r\n$CECOLOR\r\n62\r\n0\r\n", WriteHeaderText(HeaderParser.Parse(byBlock, year, codepage: 30, maintenanceVersion: 6)), StringComparison.Ordinal);

        byte[] indexed = HeaderLayoutTests.BuildHeader(year, new HeaderLayoutTests.HeaderSample { CeColor = 0xC3000001, CeColorIndex = 0 });
        Assert.Contains("9\r\n$CECOLOR\r\n62\r\n1\r\n", WriteHeaderText(HeaderParser.Parse(indexed, year, codepage: 30, maintenanceVersion: 6)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2004, 0, 3, false)]
    [InlineData(2010, 1, 2, true)]
    [InlineData(2013, 2, 1, false)]
    [InlineData(2018, 3, 0, true)]
    public void Write_RetainsPackedLineWeightSettingsEvenWithReservedWeight(int year, byte caps, byte join, bool display)
    {
        var bytes = HeaderLayoutTests.BuildHeader(year, new HeaderLayoutTests.HeaderSample
        {
            CeLWeight = 24, EndCaps = caps, JoinStyle = join, DisplayLineWeight = display,
        });
        string text = WriteHeaderText(HeaderParser.Parse(bytes, year, codepage: 30, maintenanceVersion: 6));
        Assert.DoesNotContain("$CELWEIGHT", text, StringComparison.Ordinal);
        Assert.Contains($"9\r\n$ENDCAPS\r\n280\r\n{caps}\r\n", text, StringComparison.Ordinal);
        Assert.Contains($"9\r\n$JOINSTYLE\r\n280\r\n{join}\r\n", text, StringComparison.Ordinal);
        Assert.Contains($"9\r\n$LWDISPLAY\r\n290\r\n{(display ? 1 : 0)}\r\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_DoesNotInventMissingOrInvalidLineWeightSettings()
    {
        string text = WriteHeaderText(new DwgHeaderVariables
        {
            DecodedVariables = new Dictionary<string, object>
            {
                ["$ENDCAPS"] = (short)-1,
                ["$JOINSTYLE"] = (short)4,
            },
        });
        Assert.DoesNotContain("$ENDCAPS", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$JOINSTYLE", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$LWDISPLAY", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2004)]
    [InlineData(2018)]
    public void Write_PreservesAllDecodedUserVariableSlotsEvenAtZero(int year)
    {
        var bytes = HeaderLayoutTests.BuildHeader(year, new HeaderLayoutTests.HeaderSample());
        string text = WriteHeaderText(HeaderParser.Parse(bytes, year, codepage: 30, maintenanceVersion: 6));
        for (int i = 1; i <= 5; i++)
        {
            Assert.Contains($"9\r\n$USERI{i}\r\n70\r\n0\r\n", text, StringComparison.Ordinal);
            Assert.Contains($"9\r\n$USERR{i}\r\n40\r\n0\r\n", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Write_PreservesSparseSignedAndRealUserVariablesWithoutInventingNeighbors()
    {
        string text = WriteHeaderText(new DwgHeaderVariables
        {
            DecodedVariables = new Dictionary<string, object>
            {
                ["$USERI1"] = short.MinValue,
                ["$USERI5"] = short.MaxValue,
                ["$USERR2"] = -1.2345678901234567,
                ["$USERR3"] = double.NaN,
                ["$USERR4"] = double.PositiveInfinity,
                ["$USERR5"] = 0.125,
            },
        });

        Assert.Contains("9\r\n$USERI1\r\n70\r\n-32768\r\n", text, StringComparison.Ordinal);
        Assert.Contains("9\r\n$USERI5\r\n70\r\n32767\r\n", text, StringComparison.Ordinal);
        Assert.Contains("9\r\n$USERR2\r\n40\r\n-1.2345678901234567\r\n", text, StringComparison.Ordinal);
        Assert.Contains("9\r\n$USERR5\r\n40\r\n0.125\r\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$USERI2", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$USERR1", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$USERR3", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$USERR4", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2004)]
    [InlineData(2018)]
    public void Write_PreservesDecodedSplineAndSurfaceSettings(int year)
    {
        var bytes = HeaderLayoutTests.BuildHeader(year, new HeaderLayoutTests.HeaderSample());
        string text = WriteHeaderText(HeaderParser.Parse(bytes, year, codepage: 30, maintenanceVersion: 6));
        Assert.Contains("9\r\n$SPLINESEGS\r\n70\r\n8\r\n", text, StringComparison.Ordinal);
        foreach (string name in new[] { "$SPLINETYPE", "$SURFU", "$SURFV", "$SURFTYPE", "$SURFTAB1", "$SURFTAB2" })
        {
            Assert.Contains($"9\r\n{name}\r\n70\r\n6\r\n", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Write_KeepsSignedSplineSegmentsAndIndependentSurfaceDensities()
    {
        string text = WriteHeaderText(new DwgHeaderVariables
        {
            DecodedVariables = new Dictionary<string, object>
            {
                ["$SPLFRAME"] = false,
                ["$SPLINESEGS"] = (short)-12,
                ["$SURFU"] = (short)9,
                ["$SURFV"] = (short)17,
            },
        });
        Assert.Contains("9\r\n$SPLFRAME\r\n70\r\n0\r\n", text, StringComparison.Ordinal);
        Assert.Contains("9\r\n$SPLINESEGS\r\n70\r\n-12\r\n", text, StringComparison.Ordinal);
        Assert.Contains("9\r\n$SURFU\r\n70\r\n9\r\n", text, StringComparison.Ordinal);
        Assert.Contains("9\r\n$SURFV\r\n70\r\n17\r\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$SPLINETYPE", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$SURFTAB1", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_OmitsOutOfDomainSplineAndSurfaceSettingsOnly()
    {
        string text = WriteHeaderText(new DwgHeaderVariables
        {
            DecodedVariables = new Dictionary<string, object>
            {
                ["$SPLINESEGS"] = (short)-12,
                ["$SURFTYPE"] = (short)7,
                ["$SURFU"] = (short)9,
                ["$SURFV"] = (short)201,
            },
        });
        Assert.Contains("9\r\n$SPLINESEGS\r\n70\r\n-12\r\n", text, StringComparison.Ordinal);
        Assert.Contains("9\r\n$SURFU\r\n70\r\n9\r\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$SURFTYPE", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$SURFV", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_OmitsZeroSplineSegmentsAndNegativeDensities()
    {
        string text = WriteHeaderText(new DwgHeaderVariables
        {
            DecodedVariables = new Dictionary<string, object>
            {
                ["$SPLINESEGS"] = (short)0,
                ["$SPLINETYPE"] = (short)7,
                ["$SURFTYPE"] = (short)8,
                ["$SURFU"] = (short)-1,
                ["$SURFV"] = (short)200,
            },
        });
        Assert.DoesNotContain("$SPLINESEGS", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$SPLINETYPE", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$SURFU", text, StringComparison.Ordinal);
        Assert.Contains("9\r\n$SURFTYPE\r\n70\r\n8\r\n", text, StringComparison.Ordinal);
        Assert.Contains("9\r\n$SURFV\r\n70\r\n200\r\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_OmitsUnsmoothedSurfaceTypeButKeepsValidDensity()
    {
        string text = WriteHeaderText(new DwgHeaderVariables
        {
            DecodedVariables = new Dictionary<string, object>
            {
                ["$SURFTYPE"] = (short)0,
                ["$SURFU"] = (short)8,
            },
        });
        Assert.DoesNotContain("$SURFTYPE", text, StringComparison.Ordinal);
        Assert.Contains("9\r\n$SURFU\r\n70\r\n8\r\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_OmitsInvalidTabulationCountButKeepsValidNeighbor()
    {
        string text = WriteHeaderText(new DwgHeaderVariables
        {
            DecodedVariables = new Dictionary<string, object>
            {
                ["$SURFTAB1"] = (short)0,
                ["$SURFTAB2"] = (short)6,
            },
        });
        Assert.DoesNotContain("$SURFTAB1", text, StringComparison.Ordinal);
        Assert.Contains("9\r\n$SURFTAB2\r\n70\r\n6\r\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_KeepsTabulationCountBoundsAndOmitsOutOfRangeCounts()
    {
        string text = WriteHeaderText(new DwgHeaderVariables
        {
            DecodedVariables = new Dictionary<string, object>
            {
                ["$SURFTAB1"] = (short)2,
                ["$SURFTAB2"] = (short)32766,
            },
        });
        Assert.Contains("9\r\n$SURFTAB1\r\n70\r\n2\r\n", text, StringComparison.Ordinal);
        Assert.Contains("9\r\n$SURFTAB2\r\n70\r\n32766\r\n", text, StringComparison.Ordinal);

        string low = WriteHeaderText(new DwgHeaderVariables
        {
            DecodedVariables = new Dictionary<string, object>
            {
                ["$SURFTAB1"] = (short)1,
                ["$SURFTAB2"] = (short)3,
            },
        });
        Assert.DoesNotContain("$SURFTAB1", low, StringComparison.Ordinal);
        Assert.Contains("9\r\n$SURFTAB2\r\n70\r\n3\r\n", low, StringComparison.Ordinal);

        string high = WriteHeaderText(new DwgHeaderVariables
        {
            DecodedVariables = new Dictionary<string, object>
            {
                ["$SURFTAB1"] = (short)32767,
                ["$SURFTAB2"] = (short)-1,
            },
        });
        Assert.DoesNotContain("$SURFTAB1", high, StringComparison.Ordinal);
        Assert.DoesNotContain("$SURFTAB2", high, StringComparison.Ordinal);
    }

    private static string WriteHeaderText(DwgHeaderVariables header)
    {
        using var stream = new MemoryStream();
        DwgDxfExporter.Write(CreateDrawing([], header), stream);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    [Theory]
    [InlineData(7, true, 25, false, true)]
    [InlineData(-1, false, -4, false, false)]
    [InlineData(257, false, 0, false, true)]
    [InlineData(42, false, 26, true, false)]
    [InlineData(256, false, 212, true, false)]
    public void Write_OmitsUnrepresentableCurrentAppearanceIndependently(
        short color, bool rgb, short weight, bool writesColor, bool writesWeight)
    {
        var header = new DwgHeaderVariables
        {
            CeColorIndex = color, CeTrueColorRgb = rgb ? 0x172C37u : null, CeLWeight = weight,
        };
        using var stream = new MemoryStream();
        DwgDxfExporter.Write(CreateDrawing([], header), stream);
        string text = Encoding.UTF8.GetString(stream.ToArray());
        Assert.Equal(writesColor, text.Contains("$CECOLOR", StringComparison.Ordinal));
        Assert.Equal(writesWeight, text.Contains("$CELWEIGHT", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0.0, false, 0)]
    [InlineData(Math.PI / 2, true, 90)]
    [InlineData(-Math.PI / 4, false, -45)]
    [InlineData(double.NaN, true, null)]
    [InlineData(double.PositiveInfinity, false, null)]
    [InlineData(1e308, false, null)]
    public void Write_AngleBaseInDegreesDoesNotRotateArcs(double radians, bool clockwise, int? degrees)
    {
        var header = new DwgHeaderVariables
        {
            AngDir = clockwise,
            DecodedVariables = new Dictionary<string, object> { ["$ANGBASE"] = radians },
        };
        var arc = Entity(DwgEntityKind.Arc, [1, 2, 0, 4, Math.PI / 6, Math.PI / 3]);
        using var stream = new MemoryStream();
        DwgDxfExporter.Write(CreateDrawing([arc], header), stream);
        string text = Encoding.UTF8.GetString(stream.ToArray());
        if (degrees.HasValue)
            Assert.Contains($"9\r\n$ANGBASE\r\n50\r\n{degrees.Value.ToString(CultureInfo.InvariantCulture)}\r\n", text, StringComparison.Ordinal);
        else
            Assert.DoesNotContain("$ANGBASE", text, StringComparison.Ordinal);
        var written = Assert.Single(Entities(text), e => e[0].Single() == "ARC");
        Assert.Equal(30, double.Parse(written[50].Single(), CultureInfo.InvariantCulture), 10);
        Assert.Equal(60, double.Parse(written[51].Single(), CultureInfo.InvariantCulture), 10);
    }

    [Theory]
    [InlineData(1, 0, -7.5, true)]
    [InlineData(1, 0, 0, true)]
    [InlineData(1, 0, double.PositiveInfinity, false)]
    [InlineData(1, double.NaN, 0, false)]
    [InlineData(0, 1, 3, false)]
    [InlineData(2, 0, 3, false)]
    [InlineData(0, 0, 3, false)]
    public void Write_WorkPlaneKeepsElevationWithItsAxes(double z, double x, double elevation, bool valid)
    {
        var header = new DwgHeaderVariables
        {
            DecodedVariables = new Dictionary<string, object>
            {
                ["$UCSORG"] = new DwgPoint3D(21, -40, 8),
                ["$UCSXDIR"] = new DwgPoint3D(1, 0, 0),
                ["$UCSYDIR"] = new DwgPoint3D(x, 0, z),
                ["$ELEVATION"] = elevation,
                ["$PELEVATION"] = 101,
            },
        };
        using var stream = new MemoryStream();
        DwgDxfExporter.Write(CreateDrawing([Entity(DwgEntityKind.Line, [1, 2, 3, 4, 5, 6])], header), stream);
        string text = Encoding.UTF8.GetString(stream.ToArray());
        Assert.DoesNotContain("$PELEVATION", text, StringComparison.Ordinal);
        foreach (string name in new[] { "$UCSORG", "$UCSXDIR", "$UCSYDIR", "$ELEVATION" })
            Assert.Equal(valid, text.Contains(name, StringComparison.Ordinal));
        if (valid)
        {
            Assert.Contains("$UCSORG\r\n10\r\n21\r\n20\r\n-40\r\n30\r\n8\r\n", text, StringComparison.Ordinal);
            Assert.Contains("$UCSYDIR\r\n10\r\n0\r\n20\r\n0\r\n30\r\n1\r\n", text, StringComparison.Ordinal);
            Assert.Contains($"$ELEVATION\r\n40\r\n{elevation.ToString("R", CultureInfo.InvariantCulture)}\r\n", text, StringComparison.Ordinal);
        }
        var line = Assert.Single(Entities(text), e => e[0].Single() == "LINE");
        Assert.Equal(("1", "2", "3"), (line[10].Single(), line[20].Single(), line[30].Single()));
    }

    [Theory]
    [InlineData(-1e308, 1e308, false)] // Origin Y + elevation * normal Y overflows to -Infinity.
    [InlineData(-1e308, 1e307, true)]  // The same frame stays finite at -1.1e308.
    public void Write_WorkPlaneRejectsElevatedOriginOverflow(double originY, double elevation, bool valid)
    {
        var header = new DwgHeaderVariables
        {
            DecodedVariables = new Dictionary<string, object>
            {
                ["$UCSORG"] = new DwgPoint3D(21, originY, 8),
                ["$UCSXDIR"] = new DwgPoint3D(1, 0, 0),
                ["$UCSYDIR"] = new DwgPoint3D(0, 0, 1),
                ["$ELEVATION"] = elevation,
            },
        };
        using var stream = new MemoryStream();
        DwgDxfExporter.Write(CreateDrawing([Entity(DwgEntityKind.Line, [1, 2, 3, 4, 5, 6])], header), stream);
        string text = Encoding.UTF8.GetString(stream.ToArray());
        foreach (string name in new[] { "$UCSORG", "$UCSXDIR", "$UCSYDIR", "$ELEVATION" })
            Assert.Equal(valid, text.Contains(name, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(1e308, false)] // Raw Y stays finite, but origin Y + elevation * unit normal Y overflows.
    [InlineData(1e307, true)]
    public void Write_WorkPlaneRejectsNearUnitElevatedOriginOverflow(double elevation, bool valid)
    {
        double nearUnitX = 1 - Math.Pow(2, -36);
        var header = new DwgHeaderVariables
        {
            DecodedVariables = new Dictionary<string, object>
            {
                ["$UCSORG"] = new DwgPoint3D(21, -7.9769313487e307, 8),
                ["$UCSXDIR"] = new DwgPoint3D(nearUnitX, 0, 0),
                ["$UCSYDIR"] = new DwgPoint3D(0, 0, 1),
                ["$ELEVATION"] = elevation,
            },
        };
        using var stream = new MemoryStream();
        DwgDxfExporter.Write(CreateDrawing([Entity(DwgEntityKind.Line, [1, 2, 3, 4, 5, 6])], header), stream);
        string text = Encoding.UTF8.GetString(stream.ToArray());
        foreach (string name in new[] { "$UCSORG", "$UCSXDIR", "$UCSYDIR", "$ELEVATION" })
            Assert.Equal(valid, text.Contains(name, StringComparison.Ordinal));
    }

    [Theory]
    // A reader that multiplies by the reciprocal length rounds the unit normal up, and X overflows.
    [InlineData(1.1076936335331292e308, 0.9139254639240532, 0.40588205958555834, 1.7e308, false)]
    // The offset is at the limit even though the origin of the opposite sign brings the sum back.
    [InlineData(-1e308, 0, 1, double.MaxValue, false)]
    [InlineData(1.1e308, 0.9139254639240532, 0.40588205958555834, 1.7e308, true)]
    public void Write_WorkPlaneLeavesRoomForReaderRounding(double originX, double axisX, double axisY, double elevation, bool valid)
    {
        var header = new DwgHeaderVariables
        {
            DecodedVariables = new Dictionary<string, object>
            {
                ["$UCSORG"] = new DwgPoint3D(originX, 0, 0),
                ["$UCSXDIR"] = new DwgPoint3D(axisX, axisY, 0),
                ["$UCSYDIR"] = new DwgPoint3D(0, 0, 1),
                ["$ELEVATION"] = elevation,
            },
        };
        using var stream = new MemoryStream();
        DwgDxfExporter.Write(CreateDrawing([Entity(DwgEntityKind.Line, [1, 2, 3, 4, 5, 6])], header), stream);
        var written = DxfReader.Parse(Encoding.UTF8.GetString(stream.ToArray())).Header;
        foreach (string name in new[] { "$UCSORG", "$UCSXDIR", "$UCSYDIR", "$ELEVATION" })
            Assert.Equal(valid, written.ContainsKey(name));
        if (valid)
        {
            DxfPoint origin = written["$UCSORG"].Point(), x = written["$UCSXDIR"].Point(), y = written["$UCSYDIR"].Point();
            double nx = x.Y * y.Z - x.Z * y.Y, ny = x.Z * y.X - x.X * y.Z, nz = x.X * y.Y - x.Y * y.X;
            double inverseLength = 1 / Math.Sqrt(nx * nx + ny * ny + nz * nz);
            Assert.True(double.IsFinite(origin.X + written["$ELEVATION"].Double(40) * (nx * inverseLength)));
        }
    }

    [Fact]
    public void Write_WithoutHeaderDoesNotInventEditingFlags()
    {
        using var stream = new MemoryStream();
        DwgDxfExporter.Write(CreateDrawing([]), stream);
        string text = Encoding.UTF8.GetString(stream.ToArray());
        Assert.DoesNotContain("$ANGDIR", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$MIRRTEXT", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$PLINEGEN", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$ORTHOMODE", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$FILLMODE", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$QTEXTMODE", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$PSLTSCALE", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("polyline-edit-defaults-ac1024.dwg", "3.25", "5.5")]
    [InlineData("polyline-edit-defaults-ac1032.dwg", "-2.75", "4.125")]
    public void Write_PublicPolylineEditingDefaultsDoNotOverrideEntityGeometry(string file, string thickness, string width)
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing(file));
        using var stream = new MemoryStream();
        Assert.Equal(3, DwgDxfExporter.Write(document, stream).Written);
        string text = Encoding.UTF8.GetString(stream.ToArray());
        Assert.Contains($"9\r\n$THICKNESS\r\n40\r\n{thickness}\r\n", text, StringComparison.Ordinal);
        Assert.Contains($"9\r\n$PLINEWID\r\n40\r\n{width}\r\n", text, StringComparison.Ordinal);
        var header = Assert.IsType<DwgHeaderVariables>(document.HeaderVariables);
        Assert.Equal(double.Parse(thickness, CultureInfo.InvariantCulture), header.Thickness);
        Assert.Equal(double.Parse(width, CultureInfo.InvariantCulture), header.PlineWid);
        using var json = JsonDocument.Parse(document.ToJson());
        var written = json.RootElement.GetProperty("headerVariables");
        Assert.Equal(header.Thickness, written.GetProperty("thickness").GetDouble());
        Assert.Equal(header.PlineWid, written.GetProperty("plineWid").GetDouble());
        var entities = Entities(text);
        var line = Assert.Single(entities, e => e[0].Single() == "LINE");
        Assert.Equal("1.25", line[39].Single());
        Assert.Equal(("1", "2", "3", "4", "6", "8"), (line[10].Single(), line[20].Single(), line[30].Single(),
            line[11].Single(), line[21].Single(), line[31].Single()));
        var polylines = entities.Where(e => e[0].Single() == "LWPOLYLINE").ToArray();
        Assert.Equal(2, polylines.Length);
        var wide = Assert.Single(polylines, e => e[10].First() == "2");
        Assert.Equal("0.75", wide[43].Single());
        Assert.Equal("-0.5", wide[39].Single());
        var thin = Assert.Single(polylines, e => e[10].First() == "20");
        Assert.False(thin.Contains(39));
        Assert.False(thin.Contains(43));
    }

    [Theory]
    [InlineData(0, 0, null, null)]
    [InlineData(-2.5, 0.5, "-2.5", "0.5")]
    [InlineData(3.125, -1, "3.125", null)]
    [InlineData(double.NaN, double.PositiveInfinity, null, null)]
    [InlineData(double.NegativeInfinity, double.NaN, null, null)]
    public void Write_PolylineEditingDefaultsOmitDefaultAndInvalidValues(double thickness, double width,
        string? thicknessText, string? widthText)
    {
        var document = CreateDrawing([], new DwgHeaderVariables { Thickness = thickness, PlineWid = width });
        using var stream = new MemoryStream();
        DwgDxfExporter.Write(document, stream);
        string text = Encoding.UTF8.GetString(stream.ToArray());
        foreach (var (name, value) in new[] { ("$THICKNESS", thicknessText), ("$PLINEWID", widthText) })
        {
            if (value is null)
                Assert.DoesNotContain(name, text, StringComparison.Ordinal);
            else
                Assert.Contains($"9\r\n{name}\r\n40\r\n{value}\r\n", text, StringComparison.Ordinal);
        }
        using var json = JsonDocument.Parse(document.ToJson());
        var written = json.RootElement.GetProperty("headerVariables");
        foreach (var (name, value) in new[] { ("thickness", thickness), ("plineWid", width) })
        {
            Assert.Equal(value != 0, written.TryGetProperty(name, out var property));
            if (value == 0)
                continue;
            if (!double.IsFinite(value))
                Assert.Equal(JsonValueKind.Null, property.ValueKind);
            else
                Assert.Equal(value, property.GetDouble());
        }
    }

    [Theory]
    [InlineData("length-defaults-ac1024.dwg", 1.25, 0.125, 2.5, 3.75, 4.125, 5.5)]
    [InlineData("length-defaults-ac1032.dwg", 2.25, 0.75, 0, 0, 1.5, 0)]
    public void Write_PublicLengthDefaultsDoNotChangeExistingGeometry(string file, double trace, double sketch,
        double fillet, double chamferA, double chamferB, double chamferC)
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing(file));
        var header = Assert.IsType<DwgHeaderVariables>(document.HeaderVariables);
        Assert.Equal(trace, header.TraceWid);
        Assert.Equal(sketch, header.SketchInc);
        Assert.Equal(fillet, header.FilletRad);
        Assert.Equal(chamferA, header.ChamferA);
        Assert.Equal(chamferB, header.ChamferB);
        Assert.Equal(chamferC, header.ChamferC);
        using var stream = new MemoryStream();
        Assert.Equal(4, DwgDxfExporter.Write(document, stream).Written);
        string text = Encoding.UTF8.GetString(stream.ToArray());
        using var json = JsonDocument.Parse(document.ToJson());
        var written = json.RootElement.GetProperty("headerVariables");
        foreach (var (variable, property, expected) in new[]
        {
            ("$TRACEWID", "traceWid", trace),
            ("$SKETCHINC", "sketchInc", sketch),
            ("$FILLETRAD", "filletRad", fillet),
            ("$CHAMFERA", "chamferA", chamferA),
            ("$CHAMFERB", "chamferB", chamferB),
            ("$CHAMFERC", "chamferC", chamferC),
        })
        {
            Assert.Contains($"9\r\n{variable}\r\n40\r\n{expected.ToString("R", CultureInfo.InvariantCulture)}\r\n", text, StringComparison.Ordinal);
            Assert.Equal(expected, written.GetProperty(property).GetDouble());
        }
        Assert.DoesNotContain("$CHAMFERD", text, StringComparison.Ordinal);
        var entities = Entities(text);
        var line = Assert.Single(entities, e => e[0].Single() == "LINE");
        Assert.Equal(("1", "2", "3", "4", "6", "8"), (line[10].Single(), line[20].Single(), line[30].Single(),
            line[11].Single(), line[21].Single(), line[31].Single()));
        var arc = Assert.Single(entities, e => e[0].Single() == "ARC");
        Assert.Equal("1.5", arc[40].Single());
        Assert.Equal(15, double.Parse(arc[50].Single(), CultureInfo.InvariantCulture), 9);
        Assert.Equal(100, double.Parse(arc[51].Single(), CultureInfo.InvariantCulture), 9);
        var solid = Assert.Single(entities, e => e[0].Single() == "SOLID");
        Assert.Equal("0", solid[10].Single());
        Assert.Equal("1", solid[13].Single());
        Assert.Equal("2", solid[23].Single());
        var poly = Assert.Single(entities, e => e[0].Single() == "LWPOLYLINE");
        Assert.Contains("0.25", poly[42]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0.0)]
    [InlineData(2.5)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Write_LengthDefaultsOnlyEmitValidDxfValues(double? value)
    {
        var document = CreateDrawing([], new DwgHeaderVariables
        {
            TraceWid = value,
            SketchInc = value,
            FilletRad = value,
            ChamferA = value,
            ChamferB = value,
            ChamferC = value,
        });
        using var stream = new MemoryStream();
        DwgDxfExporter.Write(document, stream);
        string text = Encoding.UTF8.GetString(stream.ToArray());
        using var json = JsonDocument.Parse(document.ToJson());
        var written = json.RootElement.GetProperty("headerVariables");
        foreach (var (variable, property, positiveOnly) in new[]
        {
            ("$TRACEWID", "traceWid", true), ("$SKETCHINC", "sketchInc", true),
            ("$FILLETRAD", "filletRad", false), ("$CHAMFERA", "chamferA", false),
            ("$CHAMFERB", "chamferB", false), ("$CHAMFERC", "chamferC", false),
        })
        {
            bool emit = value is double number && double.IsFinite(number) &&
                (positiveOnly ? number > 0 : number >= 0);
            if (emit)
                Assert.Contains($"9\r\n{variable}\r\n40\r\n{value!.Value.ToString("R", CultureInfo.InvariantCulture)}\r\n", text, StringComparison.Ordinal);
            else
                Assert.DoesNotContain(variable, text, StringComparison.Ordinal);
            Assert.Equal(value.HasValue, written.TryGetProperty(property, out var raw));
            if (value is double actual)
            {
                if (double.IsFinite(actual)) Assert.Equal(actual, raw.GetDouble());
                else Assert.Equal(JsonValueKind.Null, raw.ValueKind);
            }
        }
    }

    [Theory]
    [InlineData("model-limits-ac1032.dwg", true)]
    [InlineData("model-limits-ac1024.dwg", false)]
    public void Write_PublicModelLimitsKeepGridAndExistingOutsideGeometry(string file, bool check)
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing(file));
        var header = Assert.IsType<DwgHeaderVariables>(document.HeaderVariables);
        Assert.Equal(new DwgPoint2D(-12.5, -7.25), header.LimMin);
        Assert.Equal(new DwgPoint2D(123.75, 56.5), header.LimMax);
        Assert.Equal(new DwgPoint2D(-2, -3), header.PLimMin);
        Assert.Equal(new DwgPoint2D(20, 30), header.PLimMax);
        Assert.Equal(check, header.LimCheck);
        Assert.Equal(!check, header.PLimCheck);
        using var json = JsonDocument.Parse(document.ToJson());
        var written = json.RootElement.GetProperty("headerVariables");
        Assert.Equal(check, written.TryGetProperty("limCheck", out var modelCheck));
        if (check) Assert.True(modelCheck.GetBoolean());
        Assert.Equal(!check, written.TryGetProperty("pLimCheck", out var paperCheck));
        if (!check) Assert.True(paperCheck.GetBoolean());

        using var stream = new MemoryStream();
        Assert.Equal(2, DwgDxfExporter.Write(document, stream).Written);
        string text = Encoding.UTF8.GetString(stream.ToArray());
        Assert.Contains("9\r\n$LIMMIN\r\n10\r\n-12.5\r\n20\r\n-7.25\r\n", text, StringComparison.Ordinal);
        Assert.Contains("9\r\n$LIMMAX\r\n10\r\n123.75\r\n20\r\n56.5\r\n", text, StringComparison.Ordinal);
        Assert.Contains($"9\r\n$LIMCHECK\r\n70\r\n{(check ? 1 : 0)}\r\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$PLIMMIN", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$PLIMMAX", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$PLIMCHECK", text, StringComparison.Ordinal);
        var line = Assert.Single(Entities(text), e => e[0].Single() == "LINE");
        Assert.Equal(("-20", "1", "3", "150", "6", "8"), (line[10].Single(), line[20].Single(), line[30].Single(),
            line[11].Single(), line[21].Single(), line[31].Single()));
        Assert.Equal("13", line[370].Single());
    }

    [Theory]
    [InlineData(0, 0, 10, 20, true)]
    [InlineData(-8, -9, -3, -1, true)]
    [InlineData(2, 3, 2, 10, false)]
    [InlineData(2, 3, 10, 3, false)]
    [InlineData(2, 3, -1, 10, false)]
    [InlineData(2, 3, 10, -1, false)]
    [InlineData(double.NaN, 0, 10, 20, false)]
    [InlineData(0, double.NegativeInfinity, 10, 20, false)]
    [InlineData(0, 0, double.PositiveInfinity, 20, false)]
    [InlineData(0, 0, 10, double.NaN, false)]
    [InlineData(-double.MaxValue, 0, double.MaxValue, 20, false)]
    [InlineData(0, -double.MaxValue, 10, double.MaxValue, false)]
    public void Write_ModelLimitsRequireAFiniteOrderedRectangle(double xmin, double ymin, double xmax, double ymax, bool valid)
    {
        var document = CreateDrawing([Entity(DwgEntityKind.Line, [1, 2, 3, 4, 5, 6])], new DwgHeaderVariables
        {
            LimMin = new(xmin, ymin),
            LimMax = new(xmax, ymax),
            LimCheck = !valid,
            PLimCheck = true,
        });
        using var stream = new MemoryStream();
        Assert.Equal(1, DwgDxfExporter.Write(document, stream).Written);
        string text = Encoding.UTF8.GetString(stream.ToArray());
        if (valid)
        {
            Assert.Contains(FormattableString.Invariant($"9\r\n$LIMMIN\r\n10\r\n{xmin:R}\r\n20\r\n{ymin:R}\r\n"), text, StringComparison.Ordinal);
            Assert.Contains(FormattableString.Invariant($"9\r\n$LIMMAX\r\n10\r\n{xmax:R}\r\n20\r\n{ymax:R}\r\n"), text, StringComparison.Ordinal);
            Assert.Contains("9\r\n$LIMCHECK\r\n70\r\n0\r\n", text, StringComparison.Ordinal);
        }
        else
        {
            Assert.DoesNotContain("$LIMMIN", text, StringComparison.Ordinal);
            Assert.DoesNotContain("$LIMMAX", text, StringComparison.Ordinal);
            Assert.DoesNotContain("$LIMCHECK", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Write_PublicEditingDefaultsPreserveHeaderWithoutChangingEntities()
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("editing-defaults-ac1032.dwg"));
        var settings = Assert.IsType<DwgHeaderVariables>(document.HeaderVariables);
        Assert.Equal(2.75, settings.LtScale);
        Assert.Equal(0.375, settings.CeLtScale);
        Assert.Equal(7.125, settings.TextSize);
        Assert.NotEqual(0UL, settings.Handles.CurrentLinetype);
        Assert.Equal(settings.Handles.ByBlockLinetype, settings.Handles.CurrentLinetype);
        using var stream = new MemoryStream();
        Assert.Equal(2, DwgDxfExporter.Write(document, stream).Written);
        string text = Encoding.UTF8.GetString(stream.ToArray());
        Assert.Contains("9\r\n$LTSCALE\r\n40\r\n2.75\r\n", text, StringComparison.Ordinal);
        Assert.Contains("9\r\n$CELTSCALE\r\n40\r\n0.375\r\n", text, StringComparison.Ordinal);
        Assert.Contains("9\r\n$TEXTSIZE\r\n40\r\n7.125\r\n", text, StringComparison.Ordinal);
        Assert.Contains("9\r\n$CELTYPE\r\n6\r\nBYBLOCK\r\n", text, StringComparison.Ordinal);
        var entities = Entities(text);
        var line = Assert.Single(entities, e => e[0].Single() == "LINE");
        Assert.Equal(("1", "2", "3", "4", "6", "8"), (line[10].Single(), line[20].Single(), line[30].Single(),
            line[11].Single(), line[21].Single(), line[31].Single()));
        Assert.Equal("1.5", line[48].Single());
        var label = Assert.Single(entities, e => e[0].Single() == "TEXT");
        Assert.Equal("2.5", label[40].Single());
        Assert.Equal("Existing label", label[1].Single());
    }

    [Theory]
    [InlineData(0.25, 2.5, 4.0, "0.25", "2.5", "4")]
    [InlineData(1, 1, 1, "1", "1", "1")]
    [InlineData(0, -2, double.NaN, null, null, null)]
    [InlineData(double.PositiveInfinity, double.NegativeInfinity, 0, null, null, null)]
    [InlineData(5.5, double.NaN, 3.125, "5.5", null, "3.125")]
    public void Write_OnlyFinitePositiveEditingDefaults(double global, double current, double height,
        string? globalText, string? currentText, string? heightText)
    {
        var document = CreateDrawing([], new DwgHeaderVariables
        {
            LtScale = global,
            CeLtScale = current,
            TextSize = height,
        });
        using var stream = new MemoryStream();
        DwgDxfExporter.Write(document, stream);
        string text = Encoding.UTF8.GetString(stream.ToArray());
        foreach (var (name, value) in new[] { ("$LTSCALE", globalText), ("$CELTSCALE", currentText), ("$TEXTSIZE", heightText) })
        {
            if (value is null)
                Assert.DoesNotContain(name, text, StringComparison.Ordinal);
            else
                Assert.Contains($"9\r\n{name}\r\n40\r\n{value}\r\n", text, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(1, 1, 2, 3, "BYLAYER")]
    [InlineData(2, 1, 2, 3, "BYBLOCK")]
    [InlineData(3, 1, 2, 3, "CONTINUOUS")]
    [InlineData(0, 0, 0, 0, null)]
    [InlineData(4, 1, 2, 3, null)]
    [InlineData(2, 2, 2, 3, null)]
    [InlineData(3, 1, 3, 3, null)]
    public void Write_CurrentLinetypeRequiresUnambiguousBuiltInHandle(int current, int byLayer, int byBlock, int continuous,
        string? expected)
    {
        var document = CreateDrawing([], new DwgHeaderVariables
        {
            Handles = new DwgHeaderHandles
            {
                CurrentLinetype = (ulong)current,
                ByLayerLinetype = (ulong)byLayer,
                ByBlockLinetype = (ulong)byBlock,
                ContinuousLinetype = (ulong)continuous,
            },
        });
        using var stream = new MemoryStream();
        DwgDxfExporter.Write(document, stream);
        string text = Encoding.UTF8.GetString(stream.ToArray());
        if (expected is null)
            Assert.DoesNotContain("$CELTYPE", text, StringComparison.Ordinal);
        else
            Assert.Contains($"9\r\n$CELTYPE\r\n6\r\n{expected}\r\n", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("entity-lineweights-ac1024.dwg")]
    [InlineData("entity-lineweights-ac1032.dwg")]
    public void Write_PublicLineweightsPreserveExplicitAndInheritedValues(string file)
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing(file));
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);
        Assert.Equal(27, result.Written);
        Assert.Equal(0, result.Invalid);
        var groups = Entities(Encoding.UTF8.GetString(stream.ToArray()));
        Assert.Equal(27, groups.Count);
        int[] expected = [-3, -2, -1, 0, 5, 9, 13, 15, 18, 20, 25, 30, 35, 40, 50, 53,
            60, 70, 80, 90, 100, 106, 120, 140, 158, 200, 211];
        var actual = groups.Select(g =>
        {
            Assert.Equal("LINE", g[0].Single());
            int y = int.Parse(g[20].Single(), CultureInfo.InvariantCulture);
            Assert.Equal(y, int.Parse(g[21].Single(), CultureInfo.InvariantCulture));
            int weight = g.Contains(370)
                ? int.Parse(g[370].Single(), CultureInfo.InvariantCulture)
                : -1;
            Assert.Equal(y - 10, weight);
            return weight;
        }).Order().ToArray();
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Write_PublicCirclesAndArcsPreserveStoredOcsAndSignedThickness()
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("circular-thickness-ac1032.dwg"));
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);
        Assert.Equal(6, result.Written);
        Assert.Equal(0, result.Invalid);
        var groups = Entities(Encoding.UTF8.GetString(stream.ToArray()));
        var expected = new (string Kind, double X, double Radius, double Thickness, DwgPoint3D Normal)[]
        {
            ("ARC", 1, 4, 2.5, new(0, 0.6, 0.8)),
            ("ARC", 11, 4, -1.5, new(0, 0, -1)),
            ("CIRCLE", 21, 5, 1.25, new(0.6, 0, 0.8)),
            ("CIRCLE", 31, 5, -3.5, new(0, 0, -1)),
            ("ARC", 41, 4, 0, new(0, 0, 1)),
            ("CIRCLE", 51, 5, 0, new(0, 0, 1)),
        };
        using var jsonStream = new MemoryStream();
        DwgIO.Json.DwgJsonExporter.Write(document, jsonStream, DwgIO.Json.DwgJsonExportOptions.Default);
        using var json = System.Text.Json.JsonDocument.Parse(jsonStream.ToArray());
        var entities = json.RootElement.GetProperty("entities").EnumerateArray()
            .Where(e => e.GetProperty("type").GetString() is "ARC" or "CIRCLE").ToArray();
        Assert.Equal(expected.Length, groups.Count);
        Assert.Equal(expected.Length, entities.Length);
        foreach (var value in expected)
        {
            var g = Assert.Single(groups, group => Number(group, 10) == value.X);
            Assert.Equal(value.Kind, g[0].Single());
            Assert.Equal(2, Number(g, 20));
            Assert.Equal(3, Number(g, 30));
            Assert.Equal(value.Radius, Number(g, 40));
            Assert.Equal(value.Thickness, Number(g, 39));
            Assert.Equal(value.Normal.X, Number(g, 210), 12);
            Assert.Equal(value.Normal.Y, Number(g, 220), 12);
            Assert.Equal(value.Normal.Z, Number(g, 230, 1), 12);
            if (value.Kind == "ARC")
            {
                Assert.Equal(value.X == 11 ? 60 : 30, Number(g, 50), 10);
                Assert.Equal(value.X == 11 ? 180 : 90, Number(g, 51), 10);
            }
            var entity = Assert.Single(entities, e => e.GetProperty("geometry")[0].GetDouble() == value.X);
            if (value.Thickness == 0)
            {
                Assert.False(g.Contains(39));
                Assert.False(entity.TryGetProperty("circularThickness", out _));
            }
            else
            {
                Assert.Equal(value.Thickness, entity.GetProperty("circularThickness").GetDouble());
            }
        }

        static double Number(ILookup<int, string> group, int code, double fallback = 0)
            => group.Contains(code) ? double.Parse(group[code].Single(), CultureInfo.InvariantCulture) : fallback;
    }

    [Theory]
    [InlineData(DwgEntityKind.Arc, double.NaN)]
    [InlineData(DwgEntityKind.Arc, double.PositiveInfinity)]
    [InlineData(DwgEntityKind.Arc, double.NegativeInfinity)]
    [InlineData(DwgEntityKind.Circle, double.NaN)]
    [InlineData(DwgEntityKind.Circle, double.PositiveInfinity)]
    [InlineData(DwgEntityKind.Circle, double.NegativeInfinity)]
    public void Write_CircularEntityOmitsNonFiniteThicknessButRetainsTheBaseCurve(DwgEntityKind kind, double thickness)
    {
        bool arc = kind == DwgEntityKind.Arc;
        string type = arc ? "ARC" : "CIRCLE";
        double[] geometry = arc ? [2, 3, 4, 5, 0, Math.PI / 2] : [2, 3, 4, 5];
        var entity = new DwgEntity
        {
            Handle = 0x31, TypeCode = arc ? (ushort)0x11 : (ushort)0x12, TypeName = type,
            Kind = kind, IsModelSpace = true, Geometry = geometry,
            CircularThickness = thickness, CircularExtrusion = new(0, 0.6, 0.8),
        };
        var drawing = CreateDrawing([entity]);
        using var dxf = new MemoryStream();
        var result = DwgDxfExporter.Write(drawing, dxf);
        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);
        var groups = Assert.Single(Entities(Encoding.UTF8.GetString(dxf.ToArray())));
        Assert.Equal(type, groups[0].Single());
        Assert.Equal(("2", "3", "4", "5"), (groups[10].Single(), groups[20].Single(), groups[30].Single(), groups[40].Single()));
        Assert.False(groups.Contains(39));
        Assert.Equal("0", groups[210].Single());
        Assert.Equal(0.6, double.Parse(groups[220].Single(), CultureInfo.InvariantCulture), 12);
        Assert.Equal(0.8, double.Parse(groups[230].Single(), CultureInfo.InvariantCulture), 12);
        if (arc)
        {
            Assert.Equal("0", groups[50].Single());
            Assert.Equal("90", groups[51].Single());
        }

        using var jsonStream = new MemoryStream();
        DwgIO.Json.DwgJsonExporter.Write(drawing, jsonStream, DwgIO.Json.DwgJsonExportOptions.Default);
        using var json = System.Text.Json.JsonDocument.Parse(jsonStream.ToArray());
        var exported = Assert.Single(json.RootElement.GetProperty("entities").EnumerateArray());
        Assert.Equal(type, exported.GetProperty("type").GetString());
        Assert.Equal(geometry.Select(v => Math.Round(v, 6)), exported.GetProperty("geometry").EnumerateArray().Select(v => v.GetDouble()));
        Assert.False(exported.TryGetProperty("circularThickness", out _));
        var normal = exported.GetProperty("circularExtrusion");
        Assert.Equal(0, normal.GetProperty("x").GetDouble());
        Assert.Equal(0.6, normal.GetProperty("y").GetDouble());
        Assert.Equal(0.8, normal.GetProperty("z").GetDouble());
    }

    [Fact]
    public void Write_DefaultPlaneFullTurnArcBecomesCircleWithThickness()
    {
        var entity = new DwgEntity
        {
            Handle = 0x31, TypeCode = 0x11, TypeName = "ARC", Kind = DwgEntityKind.Arc, IsModelSpace = true,
            Geometry = [2, 3, 4, 5, 0, Math.Tau], CircularThickness = -2.5,
        };
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(CreateDrawing([entity]), stream);
        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);
        var groups = Assert.Single(Entities(Encoding.UTF8.GetString(stream.ToArray())));
        Assert.Equal("CIRCLE", groups[0].Single());
        Assert.Equal("-2.5", groups[39].Single());
        Assert.False(groups.Contains(210));
    }

    [Fact]
    public void Write_PublicLinesAndPointsPreserveWcsCoordinatesAndSignedThickness()
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("line-point-thickness-ac1032.dwg"));
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);
        Assert.Equal(6, result.Written);
        Assert.Equal(0, result.Invalid);
        var groups = Entities(Encoding.UTF8.GetString(stream.ToArray()));
        var expected = new (string Kind, double X, double Y, double Z, double Thickness, DwgPoint3D Normal)[]
        {
            ("LINE", 1, 2, 3, 2.5, new(0, 0.6, 0.8)),
            ("LINE", 10, 2, 3, -1.5, new(0, 0, -1)),
            ("POINT", 3, 4, 5, 1.25, new(0.6, 0, 0.8)),
            ("POINT", 13, 4, 5, -3.5, new(0, 0, -1)),
            ("LINE", 20, 2, 3, 0, new(0, 0, 1)),
            ("POINT", 23, 4, 5, 0, new(0, 0, 1)),
        };
        Assert.Equal(expected.Length, groups.Count);
        foreach (var value in expected)
        {
            var g = Assert.Single(groups, group => Number(group, 10) == value.X);
            Assert.Equal(value.Kind, g[0].Single());
            Assert.Equal(value.Y, Number(g, 20));
            Assert.Equal(value.Z, Number(g, 30));
            Assert.Equal(value.Thickness, Number(g, 39));
            Assert.Equal(value.Normal.X, Number(g, 210), 12);
            Assert.Equal(value.Normal.Y, Number(g, 220), 12);
            Assert.Equal(value.Normal.Z, Number(g, 230, 1), 12);
            if (value.Kind == "LINE")
            {
                Assert.Equal(value.X == 1 ? 4 : value.X + 4, Number(g, 11));
                Assert.Equal(6, Number(g, 21));
                Assert.Equal(8, Number(g, 31));
            }
            if (value.Thickness == 0)
            {
                Assert.False(g.Contains(39));
                Assert.False(g.Contains(210));
            }
        }

        static double Number(ILookup<int, string> group, int code, double fallback = 0)
            => group.Contains(code) ? double.Parse(group[code].Single(), CultureInfo.InvariantCulture) : fallback;
    }

    [Theory]
    [InlineData(DwgLinetypeSource.ByBlock, null, "BYBLOCK")]
    [InlineData(DwgLinetypeSource.Continuous, null, "CONTINUOUS")]
    [InlineData(DwgLinetypeSource.Explicit, "Continuous", "CONTINUOUS")]
    [InlineData(DwgLinetypeSource.Explicit, "Dashed_Test", null)]
    [InlineData(DwgLinetypeSource.Explicit, null, null)]
    [InlineData(DwgLinetypeSource.ByLayer, "ByLayer", null)]
    [InlineData(null, null, null)]
    public void Write_PreservesBuiltInEntityLinetypeOverrides(DwgLinetypeSource? source, string? name, string? expected)
    {
        var line = Entity(DwgEntityKind.Line, [1, 2, 3, 4, 5, 6]);
        line.LinetypeSource = source;
        line.Linetype = name is null ? null : new DwgLinetypeInfo { Handle = 42, Name = name };

        using var dxf = new MemoryStream();
        DwgDxfExporter.Write(CreateDrawing([line]), dxf);
        var groups = Assert.Single(Entities(Encoding.UTF8.GetString(dxf.ToArray())));
        Assert.Equal(expected, groups[6].SingleOrDefault());
    }

    [Theory]
    [InlineData(0d)]
    [InlineData(-2d)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Write_OmitsInvalidLinetypeScaleButRetainsLine(double scale)
    {
        var entity = new DwgEntity
        {
            Handle = 0x31, TypeCode = 0x13, TypeName = "LINE",
            Kind = DwgEntityKind.Line, IsModelSpace = true,
            Geometry = [1, 2, 3, 4, 5, 6], LineTypeScale = scale,
        };
        var drawing = CreateDrawing([entity]);
        using var dxf = new MemoryStream();
        var result = DwgDxfExporter.Write(drawing, dxf);
        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);
        var groups = Assert.Single(Entities(Encoding.UTF8.GetString(dxf.ToArray())));
        Assert.Equal("LINE", groups[0].Single());
        Assert.Equal(("1", "2", "3", "4", "5", "6"),
            (groups[10].Single(), groups[20].Single(), groups[30].Single(),
             groups[11].Single(), groups[21].Single(), groups[31].Single()));
        Assert.False(groups.Contains(48));

        using var jsonStream = new MemoryStream();
        DwgIO.Json.DwgJsonExporter.Write(drawing, jsonStream, DwgIO.Json.DwgJsonExportOptions.Default);
        using var json = System.Text.Json.JsonDocument.Parse(jsonStream.ToArray());
        var exported = Assert.Single(json.RootElement.GetProperty("entities").EnumerateArray());
        Assert.Equal("LINE", exported.GetProperty("type").GetString());
        Assert.Equal(entity.Geometry!, exported.GetProperty("geometry").EnumerateArray().Select(v => v.GetDouble()));
        Assert.False(exported.TryGetProperty("lineTypeScale", out _));
    }

    [Fact]
    public void Write_PublicEntityLinetypeScaleUsesCommonGroup48()
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("entity-linetype-scale-ac1032.dwg"));
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);
        Assert.Equal(4, result.Written);
        Assert.Equal(0, result.Invalid);
        var records = Entities(Encoding.UTF8.GetString(stream.ToArray()));
        var scaled = records.Where(g => g.Contains(48)).ToArray();
        Assert.Equal(3, scaled.Length);
        var types = scaled.ToDictionary(g => g[0].Single(),
            g => double.Parse(g[48].Single(), CultureInfo.InvariantCulture));
        Assert.Equal(0.125, types["LINE"]);
        Assert.Equal(3.5, types["CIRCLE"]);
        Assert.Equal(2.25, types["POLYLINE"]);
        Assert.All(records.Where(g => g[0].Single() is "VERTEX" or "SEQEND"),
            child => Assert.False(child.Contains(48)));
    }

    [Fact]
    public void Write_PublicPointRotationUsesDxfDegreesAndLeavesCoordinates()
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("point-rotation-ac1032.dwg"));
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);
        Assert.Equal(4, result.Written);
        Assert.Equal(0, result.Invalid);
        var groups = Entities(Encoding.UTF8.GetString(stream.ToArray()));
        var expected = new (double X, double Angle)[] { (3, 30), (13, 315), (23, 0) };
        foreach (var value in expected)
        {
            var g = Assert.Single(groups, group => Number(group, 10) == value.X);
            Assert.Equal("POINT", g[0].Single());
            Assert.Equal(4, Number(g, 20));
            Assert.Equal(5, Number(g, 30));
            Assert.Equal(value.Angle, Number(g, 50), 12);
            Assert.Equal(value.Angle != 0, g.Contains(50));
        }

        Assert.False(Assert.Single(groups, g => g[0].Single() == "LINE").Contains(50));

        static double Number(ILookup<int, string> g, int code)
            => g.Contains(code) ? double.Parse(g[code].Single(), CultureInfo.InvariantCulture) : 0;
    }

    [Fact]
    public void Write_LineAndPointKeepCoordinatesWhenThicknessOrExtrusionIsUnusable()
    {
        static DwgEntity Line(double thickness, DwgPoint3D? extrusion) => new()
        {
            Handle = 0x31, TypeCode = 0x19, TypeName = "LINE", Kind = DwgEntityKind.Line, IsModelSpace = true,
            Geometry = [1, 2, 3, 4, 5, 6], LinePointThickness = thickness,
            LinePointExtrusion = extrusion, LayerName = "Geometry",
        };
        static DwgEntity Point(double thickness, DwgPoint3D? extrusion) => new()
        {
            Handle = 0x32, TypeCode = 0x1B, TypeName = "POINT", Kind = DwgEntityKind.Point, IsModelSpace = true,
            Geometry = [7, 8, 9], LinePointThickness = thickness,
            LinePointExtrusion = extrusion, LayerName = "Geometry",
        };
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(CreateDrawing([
            Line(2.5, new(0, 0, 0)),
            Line(double.NaN, new(0, 0.6, 0.8)),
            Line(double.PositiveInfinity, null),
            Point(-1.5, new(0, 0, 0)),
            Point(double.NaN, new(0, 0, 0)),
            Point(3, null),
        ]), stream);

        Assert.Equal(6, result.Written);
        Assert.Equal(0, result.Invalid);
        var groups = Entities(Encoding.UTF8.GetString(stream.ToArray()));
        Assert.Equal(6, groups.Count);
        double Number(ILookup<int, string> group, int code, double fallback = 0)
            => group.Contains(code) ? double.Parse(group[code].Single(), CultureInfo.InvariantCulture) : fallback;

        var lines = groups.Where(g => g[0].Single() == "LINE").ToArray();
        Assert.Equal(3, lines.Length);
        Assert.All(lines, g =>
        {
            Assert.Equal(1, Number(g, 10));
            Assert.Equal(2, Number(g, 20));
            Assert.Equal(3, Number(g, 30));
            Assert.Equal(4, Number(g, 11));
            Assert.Equal(5, Number(g, 21));
            Assert.Equal(6, Number(g, 31));
        });
        Assert.False(lines[0].Contains(39));
        Assert.False(lines[0].Contains(210));
        Assert.False(lines[1].Contains(39));
        Assert.Equal(0, Number(lines[1], 210));
        Assert.Equal(0.6, Number(lines[1], 220), 12);
        Assert.Equal(0.8, Number(lines[1], 230), 12);
        Assert.False(lines[2].Contains(39));
        Assert.False(lines[2].Contains(210));

        var points = groups.Where(g => g[0].Single() == "POINT").ToArray();
        Assert.Equal(3, points.Length);
        Assert.All(points, g =>
        {
            Assert.Equal(7, Number(g, 10));
            Assert.Equal(8, Number(g, 20));
            Assert.Equal(9, Number(g, 30));
        });
        Assert.False(points[0].Contains(39));
        Assert.False(points[0].Contains(210));
        Assert.False(points[1].Contains(39));
        Assert.False(points[1].Contains(210));
        Assert.Equal(3, Number(points[2], 39));
        Assert.False(points[2].Contains(210));
    }

    [Fact]
    public void Write_PublicQuadraticSplinePreservesDegreeKnotsAndControlPoints()
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("spline-corner-ac1032.dwg"));
        using var output = new MemoryStream();
        var result = DwgDxfExporter.Write(document, output);
        Assert.Equal(1, result.Written);
        Assert.False(result.UnsupportedByKind.ContainsKey(DwgEntityKind.Spline));
        var spline = Assert.Single(Entities(Encoding.UTF8.GetString(output.ToArray())));
        Assert.Equal("SPLINE", spline[0].Single());
        Assert.Equal("AcDbSpline", spline[100].Last());
        Assert.Equal("2", spline[71].Single());
        Assert.Equal("8", spline[72].Single());
        Assert.Equal("5", spline[73].Single());
        Assert.Equal("0", spline[74].Single());
        Assert.Equal([0d, 0, 0, .13, .13, 1, 1, 1], Numbers(40));
        Assert.Equal([0d, 1, 2, 2, 2], Numbers(10));
        Assert.Equal([0d, 0, 0, 1, 2], Numbers(20));
        Assert.Equal([0d, 0, 0, 0, 0], Numbers(30));

        double[] Numbers(int code) => spline[code].Select(value => double.Parse(value, CultureInfo.InvariantCulture)).ToArray();
    }

    [Fact]
    public void Write_RationalSplinePreservesNativeWeightsAndWorldCoordinates()
    {
        var definition = SplineData(2, true, false, false, 1e-7, 2e-7,
            [0, 0, 0, 1, 1, 1], [(13, 20, 8, 1), (13, 23, 8, Math.Sqrt(0.5)), (10, 23, 8, 1)]);
        using var output = new MemoryStream();
        var result = DwgDxfExporter.Write(CreateDrawing([Spline(definition)]), output);
        Assert.Equal(1, result.Written);
        var groups = Assert.Single(Entities(Encoding.UTF8.GetString(output.ToArray())));
        Assert.Equal("SPLINE", groups[0].Single());
        Assert.Equal("4", groups[70].Single());
        Assert.Equal([1d, Math.Sqrt(0.5), 1], Numbers(41));
        Assert.Equal([13d, 13, 10], Numbers(10));
        Assert.Equal([20d, 23, 23], Numbers(20));
        Assert.Equal([8d, 8, 8], Numbers(30));
        Assert.Equal(1e-7, Numbers(42).Single());
        Assert.Equal(2e-7, Numbers(43).Single());
        Assert.Equal("Curves", groups[8].Single());
        Assert.Equal("3", groups[62].Single());

        double[] Numbers(int code) => groups[code].Select(value => double.Parse(value, CultureInfo.InvariantCulture)).ToArray();
    }

    [Fact]
    public void Write_PublicClosedSplinesKeepClosureAndWeights()
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("closed-clamped-splines-ac1032.dwg"));
        using var output = new MemoryStream();
        var result = DwgDxfExporter.Write(document, output);
        Assert.Equal(2, result.Written);
        var splines = Entities(Encoding.UTF8.GetString(output.ToArray()));
        var lens = Assert.Single(splines, groups => groups[70].Single() == "1");
        var circle = Assert.Single(splines, groups => groups[70].Single() == "5");
        Assert.Equal([13d, 15, 17, 15, 13], Numbers(lens, 10));
        Assert.Equal([20d, 23, 20, 17, 20], Numbers(lens, 20));
        Assert.Equal([8d, 9, 8, 7, 8], Numbers(lens, 30));
        Assert.Equal([0d, 0, 0, .5, .5, 1, 1, 1], Numbers(lens, 40));
        Assert.Equal([33d, 33, 30, 27, 27, 27, 30, 33, 33], Numbers(circle, 10));
        Assert.Equal([20d, 23, 23, 23, 20, 17, 17, 17, 20], Numbers(circle, 20));
        Assert.Equal([0d, 0, 0, .25, .25, .5, .5, .75, .75, 1, 1, 1], Numbers(circle, 40));
        double w = Math.Sqrt(0.5);
        Assert.Equal([1d, w, 1, w, 1, w, 1, w, 1], Numbers(circle, 41));

        static double[] Numbers(ILookup<int, string> groups, int code) =>
            groups[code].Select(value => double.Parse(value, CultureInfo.InvariantCulture)).ToArray();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Write_ClosedClampedSplineKeepsNativeControlPointCurve(bool rational)
    {
        double weight = rational ? Math.Sqrt(0.5) : 1;
        var definition = SplineData(2, rational, true, false, 1e-7, 2e-7,
            [0, 0, 0, .5, .5, 1, 1, 1],
            [(13, 20, 8, 1), (15, 23, 9, weight), (17, 20, 8, 1), (15, 17, 7, weight), (13, 20, 8, 1)]);
        using var output = new MemoryStream();
        var result = DwgDxfExporter.Write(CreateDrawing([Spline(definition)]), output);
        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);
        var groups = Assert.Single(Entities(Encoding.UTF8.GetString(output.ToArray())));
        Assert.Equal("SPLINE", groups[0].Single());
        Assert.Equal(rational ? "5" : "1", groups[70].Single());
        Assert.Equal("2", groups[71].Single());
        Assert.Equal("8", groups[72].Single());
        Assert.Equal("5", groups[73].Single());
        Assert.Equal("0", groups[74].Single());
        Assert.Equal(definition.Knots, Numbers(40));
        Assert.Equal([13d, 15, 17, 15, 13], Numbers(10));
        Assert.Equal([20d, 23, 20, 17, 20], Numbers(20));
        Assert.Equal([8d, 9, 8, 7, 8], Numbers(30));
        if (rational) Assert.Equal([1d, weight, 1, weight, 1], Numbers(41));
        else Assert.False(groups.Contains(41));

        double[] Numbers(int code) => groups[code].Select(value => double.Parse(value, CultureInfo.InvariantCulture)).ToArray();
    }

    [Fact]
    public void Write_UnsupportedSplineFormsDoNotBecomeSampledPolylines()
    {
        static DwgSplineData Definition(bool closed = false, bool periodic = false, double[]? knots = null) =>
            SplineData(2, false, closed, periodic, 1e-7, 1e-7, knots ?? [0, 0, 0, 1, 1, 1],
                [(0, 0, 0, 1), (1, 1, 0, 1), (2, 0, 0, 1)]);

        using var output = new MemoryStream();
        var document = CreateDrawing([
            Spline(null), // Preview without a stored definition.
            Spline(new DwgSplineData { Degree = 3, FitPoints = [new(0, 0, 0), new(1, 1, 0), new(2, 0, 0)] }),
            // A control-point record with no controls or knots is malformed, not a fit-point spline.
            Spline(new DwgSplineData { Degree = 2, KnotTolerance = 1e-7, ControlTolerance = 1e-7 }),
            Spline(Definition(closed: true)),
            Spline(Definition(periodic: true)),
            Spline(Definition(knots: [-2, -1, 0, 1, 2, 3])), // Unclamped.
            Entity(DwgEntityKind.Line, [0, 0, 0, 1, 1, 0]),
        ]);
        var result = DwgDxfExporter.Write(document, output);
        Assert.Equal(1, result.Written);
        Assert.Equal(3, result.UnsupportedByKind[DwgEntityKind.Spline]);
        Assert.Equal(3, result.Invalid);
        Assert.Equal("LINE", Assert.Single(Entities(Encoding.UTF8.GetString(output.ToArray())))[0].Single());
    }

    private static DwgSplineData SplineData(int degree, bool rational, bool closed, bool periodic,
        double knotTolerance, double controlTolerance, double[] knots, (double X, double Y, double Z, double W)[] controls) => new()
    {
        Degree = degree,
        IsRational = rational,
        IsClosed = closed,
        IsPeriodic = periodic,
        KnotTolerance = knotTolerance,
        ControlTolerance = controlTolerance,
        Knots = knots,
        ControlPoints = controls.Select(c => new DwgPoint3D(c.X, c.Y, c.Z)).ToArray(),
        Weights = controls.Select(c => c.W).ToArray(),
    };

    private static DwgEntity Spline(DwgSplineData? definition) => new()
    {
        Handle = 0x91,
        TypeCode = 0x24,
        TypeName = "SPLINE",
        Kind = DwgEntityKind.Spline,
        Spline = definition,
        LayerName = "Curves",
        ColorIndex = 3,
        Geometry = [0, 0, 0, 0, 1, 1, 0], // Preview samples are intentionally not the native controls.
    };

    [Fact]
    public void Write_PreservesNativeTextPlacementAndRejectsUnrepresentableLabels()
    {
        static DwgEntity Label(string text, DwgPoint3D? align) => new()
        {
            Handle = 1, TypeCode = 1, TypeName = "TEXT", Kind = DwgEntityKind.Text, IsModelSpace = true,
            Text = text, Geometry = [3, 5, 7, 2, Math.PI / 4, 1.25, -Math.PI / 12, 5, 0],
            TextExtrusion = new(0, 1, 0),
            TextPlacement = new DwgTextPlacement(new(3, 5, 7), align, -0.5, 6),
        };
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(CreateDrawing([
            Label("Ось %%c", new(13, 15, 7)),
            Label("Missing alignment", null),
            Label("broken\r\nlabel", new(13, 15, 7)),
        ]), stream);

        Assert.Equal(1, result.Written);
        Assert.Equal(2, result.Invalid);
        string output = Encoding.UTF8.GetString(stream.ToArray());
        var groups = Assert.Single(Entities(output));
        Assert.Equal("TEXT", groups[0].Single());
        Assert.Equal("Ось %%c", groups[1].Single());
        Assert.Equal("Standard", groups[7].Single());
        Assert.Equal("3", groups[10].Single());
        Assert.Equal("13", groups[11].Single());
        Assert.Equal("7", groups[31].Single());
        Assert.Equal("-0.5", groups[39].Single());
        Assert.Equal("45", groups[50].Single());
        Assert.Equal(-15, double.Parse(groups[51].Single(), CultureInfo.InvariantCulture), 12);
        Assert.Equal("1.25", groups[41].Single());
        Assert.Equal("6", groups[71].Single());
        Assert.Equal("5", groups[72].Single());
        Assert.Equal("0", groups[73].Single());
        Assert.Equal("1", groups[220].Single());
        Assert.Contains("0\r\nSTYLE\r\n", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, 2, true)]
    [InlineData(true, 2, true)]
    [InlineData(false, 3, false)]
    [InlineData(false, 5, false)]
    public void Write_DecodesImplicitAlignmentAndSignedSlant(bool positiveTurn, ushort justification, bool expected)
    {
        double storedSlant = positiveTurn ? Math.Tau - Math.PI / 12 : -Math.PI / 12;
        const string label = "Room\uFFFD101";
        byte[] stream = TextEntitiesTests.BuildSyntheticTextStream(true, 0x50, 0, 0, 0,
            Math.PI / 4, 2, 1, storedSlant, label, 0x3C, justification);
        var info = new DwgObjectInfo
        {
            StreamOffset = 0, BitsStart = 0, SizeBytes = (uint)stream.Length, TypeCode = 1, Handle = 0x50,
            StreamHandle = new DwgHandle(0, 1, 0x50), BitsLength = stream.Length,
        };

        var layer = new DwgLayerInfo { Handle = 0x3C, Name = "Annotations" };
        var entity = EntityDecoder.Decode(info, stream, year: 2018, layersByHandle: new Dictionary<ulong, DwgLayerInfo> { [layer.Handle] = layer });
        Assert.NotNull(entity);
        Assert.Equal(storedSlant, entity.Geometry![6]);
        Assert.Equal((double)justification, entity.Geometry[7]);
        Assert.Equal(label, entity.Text);
        using var output = new MemoryStream();
        var result = DwgDxfExporter.Write(CreateDrawing([entity]), output);
        Assert.Equal(expected ? 1 : 0, result.Written);
        Assert.Equal(expected ? 0 : 1, result.Invalid);
        if (expected)
        {
            var groups = Assert.Single(Entities(Encoding.UTF8.GetString(output.ToArray())));
            Assert.Equal(label, groups[1].Single());
            Assert.Equal(("0", "0", "0"), (groups[11].Single(), groups[21].Single(), groups[31].Single()));
            Assert.Equal("2", groups[72].Single());
            Assert.Equal(-15, double.Parse(groups[51].Single(), CultureInfo.InvariantCulture), 12);
        }
    }

    [Fact]
    public void Write_UsesSafeTextExtrusionAndRejectsUnrepresentableWorldPlacement()
    {
        static DwgEntity Label(string text, DwgPoint3D insert, DwgPoint3D align, DwgPoint3D normal) => new()
        {
            Handle = 1, TypeCode = 1, TypeName = "TEXT", Kind = DwgEntityKind.Text, IsModelSpace = true,
            Text = text, Geometry = [align.X, align.Y, align.Z, 2, Math.PI / 4, 1, 0, 2, 0],
            TextPlacement = new DwgTextPlacement(insert, align, 0, 0), TextExtrusion = normal,
        };

        using var output = new MemoryStream();
        var result = DwgDxfExporter.Write(CreateDrawing([
            Label("Scaled", new(4, 0, 3), new(5, 0, 3), new(0, 6e199, 8e199)),
            Label("Tiny", new(4, 0, 3), new(5, 0, 3), new(0, 6e-210, 8e-210)),
            Label("Overflow insertion", new(4, 1.7e308, 1.7e308), new(5, 0, 3), new(0, 0.6, 0.8)),
            Label("Overflow alignment", new(4, 0, 3), new(5, 1.7e308, 1.7e308), new(0, 0.6, 0.8)),
            Label("Axis cutoff", new(4, 0, 3), new(5, 0, 3), new(1.0 / 64, 0, Math.Sqrt(1 - 1.0 / 4096))),
            Label("Invalid UTF-16 \uD800", new(4, 0, 3), new(5, 0, 3), new(0, 0.6, 0.8)),
        ]), output);

        Assert.Equal(2, result.Written);
        Assert.Equal(4, result.Invalid);
        var entities = Entities(Encoding.UTF8.GetString(output.ToArray()));
        Assert.Equal(["Scaled", "Tiny"], entities.Select(groups => groups[1].Single()));
        foreach (var groups in entities)
        {
            Assert.Equal("0", groups[210].Single());
            Assert.Equal(0.6, double.Parse(groups[220].Single(), CultureInfo.InvariantCulture), 14);
            Assert.Equal(0.8, double.Parse(groups[230].Single(), CultureInfo.InvariantCulture), 14);
            Assert.Equal("45", groups[50].Single());
        }
    }

    [Fact]
    public void Write_UsesTheStoredAlignmentPointOfPublicRightAlignedText()
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("text-aligned-ac1032.dwg"));
        using var output = new MemoryStream();
        DwgDxfExporter.Write(document, output);
        var groups = Assert.Single(Entities(Encoding.UTF8.GetString(output.ToArray())), entity => entity[0].Single() == "TEXT");

        Assert.Equal("Right aligned", groups[1].Single());
        Assert.Equal("20", groups[11].Single());
        Assert.Equal("10", groups[21].Single());
        Assert.Equal("2", groups[72].Single());
    }

    [Theory]
    [InlineData("10^2", "10^ 2")]
    [InlineData("^I", "^ I")]
    [InlineData("x^", "x^ ")]
    [InlineData("Col A\tCol B", "Col A^ICol B")]
    [InlineData("%%c10^2\t^^", "%%c10^ 2^I^ ^ ")]
    public void Write_EncodesCaretsAndTabsSoTheTextReadsBackUnchanged(string text, string stored)
    {
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(CreateDrawing([PlainLabel(text)]), stream);

        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);
        var groups = Assert.Single(Entities(Encoding.UTF8.GetString(stream.ToArray())));
        Assert.Equal(stored, groups[1].Single());
        Assert.Equal(text, ReadDxfText(groups[1].Single()));
    }

    [Theory]
    [InlineData(@"10\U+00B0Room %%c", "10°Room %%c")]
    [InlineData(@"10\u+00b0Room", "10°Room")]
    [InlineData(@"\U+005E2\U+0009x", "^ 2^Ix")]
    [InlineData(@"%%%\U+0064Room", "%%%dRoom")]
    [InlineData(@"%%\U+0051Room", "%%QRoom")]
    [InlineData("%%%dRoom", "%%%dRoom")]
    [InlineData("%%QRoom", "%%QRoom")]
    public void Write_WritesUnicodeEscapesAsUtf8WithoutStrippingFormatting(string text, string stored)
    {
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(CreateDrawing([PlainLabel(text)]), stream);

        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);
        var groups = Assert.Single(Entities(Encoding.UTF8.GetString(stream.ToArray())));
        Assert.Equal(stored, groups[1].Single());
        Assert.Equal(PlainLabel(text).PlainText, PlainLabel(ReadDxfText(groups[1].Single())).PlainText);
    }

    [Fact]
    public void Write_UnicodeEscapedLabelMatchesLiteralLabelAfterReopening()
    {
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(CreateDrawing([
            PlainLabel(@"10\U+00B0Room"),
            PlainLabel("10°Room"),
        ]), stream);

        Assert.Equal(2, result.Written);
        Assert.Equal(0, result.Invalid);
        var labels = Entities(Encoding.UTF8.GetString(stream.ToArray())).Select(groups => groups[1].Single()).ToArray();
        Assert.Equal(["10°Room", "10°Room"], labels);
    }

    [Theory]
    [InlineData('A', 2049, "", 2049, true)]
    [InlineData('A', 2050, "", 2050, false)]
    [InlineData('^', 1024, "A", 2049, true)]
    [InlineData('^', 1100, "", 2200, false)]
    [InlineData('é', 1025, "", 2050, false)]
    public void Write_LimitsTextGroup1To2049EncodedBytes(char character, int count, string suffix, int bytes, bool expected)
    {
        string label = new string(character, count) + suffix;
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(CreateDrawing([PlainLabel(label)]), stream);

        Assert.Equal(expected ? 1 : 0, result.Written);
        Assert.Equal(expected ? 0 : 1, result.Invalid);
        var entities = Entities(Encoding.UTF8.GetString(stream.ToArray()));
        if (!expected)
        {
            Assert.Empty(entities);
            return;
        }

        string stored = Assert.Single(entities)[1].Single();
        Assert.Equal(bytes, Encoding.UTF8.GetByteCount(stored));
        Assert.Equal(label, ReadDxfText(stored));
    }

    [Theory]
    [InlineData("line\nbreak")]
    [InlineData("line\rbreak")]
    [InlineData(@"line\U+000Abreak")]
    [InlineData(@"line\U+000Dbreak")]
    [InlineData("nul\0char")]
    [InlineData(@"nul\U+0000char")]
    [InlineData("del\u007Fchar")]
    [InlineData(@"del\U+007Fchar")]
    public void Write_CountsTextWithLineBreaksAndOtherControlCharactersAsInvalid(string text)
    {
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(CreateDrawing([PlainLabel(text)]), stream);

        Assert.Equal(0, result.Written);
        Assert.Equal(1, result.Invalid);
        Assert.Empty(Entities(Encoding.UTF8.GetString(stream.ToArray())));
    }

    [Theory]
    [InlineData(3, -4, 4, true)]
    [InlineData(5, -4, 4, true)]
    [InlineData(3, 0, 1e154, true)]
    [InlineData(5, 0, 1e154, true)]
    [InlineData(3, 0, 1e-155, true)] // The squared span 1e-310 is subnormal but still a span.
    [InlineData(5, 0, 1e-155, true)]
    [InlineData(3, 0, 1e-160, true)]
    [InlineData(5, 0, 1e-160, true)]
    [InlineData(3, -1e308, 1e308, false)]
    [InlineData(5, -1e308, 1e308, false)]
    [InlineData(5, -1e200, 1e200, false)]
    [InlineData(3, 0, 1e-170, false)] // The square rounds to zero.
    [InlineData(5, 0, 1e-170, false)]
    [InlineData(3, 0, 1e-200, false)]
    [InlineData(5, 0, double.Epsilon, false)]
    [InlineData(3, 2, 2, false)]
    [InlineData(5, 2, 2, false)]
    public void Write_RequiresAMeasurableBaselineForAlignedAndFitText(int justification, double from, double to, bool expected)
    {
        var label = PlainLabel("Fitted", [from, 0, 0, 2, 0, 1, 0, justification, 0],
            new DwgTextPlacement(new(from, 0, 0), new(to, 0, 0), 0, 0));
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(CreateDrawing([label]), stream);

        Assert.Equal(expected ? 1 : 0, result.Written);
        Assert.Equal(expected ? 0 : 1, result.Invalid);
        var entities = Entities(Encoding.UTF8.GetString(stream.ToArray()));
        if (!expected)
        {
            Assert.Empty(entities);
            return;
        }

        // A reader measures the written span; it must be finite and nonzero.
        var groups = Assert.Single(entities);
        double Group(int code) => double.Parse(groups[code].Single(), CultureInfo.InvariantCulture);
        double dx = Group(11) - Group(10), dy = Group(21) - Group(20), dz = Group(31) - Group(30);
        double squared = dx * dx + dy * dy + dz * dz;
        Assert.True(squared > 0 && double.IsFinite(squared));
    }

    [Theory]
    [InlineData(3, 1e154, 1e-160, 1, 0, false)]
    [InlineData(5, 1e154, 1e-160, 1, 0, false)]
    [InlineData(3, 1e154, 1e-150, 1, 0, true)]
    [InlineData(5, 1e154, 1e-150, 1, 0, true)]
    [InlineData(5, 8, 3e307, 1e-4, 85, false)]
    [InlineData(5, 8, 3e306, 1e-4, 85, true)]
    [InlineData(3, 8, 3e307, 1e-4, 85, true)] // ALIGNED reduces the height; FIT keeps it.
    [InlineData(3, 3e-162, 1e170, 1, 0, false)]
    [InlineData(5, 3e-162, 1e170, 1, 0, false)]
    [InlineData(3, 3e-162, 1e162, 1, 0, false)]
    [InlineData(5, 3e-162, 1e162, 1, 0, false)]
    [InlineData(3, 3e-162, 2, 1, 0, true)]
    [InlineData(5, 3e-162, 2, 1, 0, true)]
    public void Write_RejectsTextWhenFittedOutlineCannotBeRepresented(
        int justification, double span, double height, double widthFactor, double slantDegrees, bool expected)
    {
        var label = PlainLabel("WWWW", [0, 0, 0, height, 0, widthFactor, slantDegrees * (Math.PI / 180), justification, 0],
            new DwgTextPlacement(new(0, 0, 0), new(span, 0, 0), 0, 0));
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(CreateDrawing([label]), stream);

        Assert.Equal(expected ? 1 : 0, result.Written);
        Assert.Equal(expected ? 0 : 1, result.Invalid);
        var entities = Entities(Encoding.UTF8.GetString(stream.ToArray()));
        if (!expected)
        {
            Assert.Empty(entities);
            return;
        }

        var groups = Assert.Single(entities);
        double Group(int code) => double.Parse(groups[code].Single(), CultureInfo.InvariantCulture);
        Assert.Equal("WWWW", groups[1].Single());
        Assert.Equal(span, Group(11) - Group(10));
        Assert.Equal(height, Group(40));
        Assert.Equal(widthFactor, Group(41));
        Assert.Equal(slantDegrees, Group(51), 12);
        Assert.Equal(justification, Group(72));
    }

    [Theory]
    [InlineData(3, 3, 5, 7, 3, 5, 9)] // The anchors differ only along the extrusion.
    [InlineData(5, 3, 5, 7, 3, 5, 9)]
    [InlineData(3, 0, 0, -1e308, 1, 0, 1e308)] // The planar span is 1; the span in space overflows.
    [InlineData(5, 0, 0, -1e308, 1, 0, 1e308)]
    public void Write_CountsAlignedAndFitTextWithoutABaselineInPlaneAndSpaceAsInvalid(
        int justification, double x1, double y1, double z1, double x2, double y2, double z2)
    {
        var label = PlainLabel("Raised", [x1, y1, z1, 2, 0, 1, 0, justification, 0],
            new DwgTextPlacement(new(x1, y1, z1), new(x2, y2, z2), 0, 0));
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(CreateDrawing([label]), stream);

        Assert.Equal(0, result.Written);
        Assert.Equal(1, result.Invalid);
    }

    [Fact]
    public void Write_CountsTextWhoseThicknessDisplacesAnAnchorOutOfRangeAsInvalid()
    {
        static DwgEntity ThickLabel(string text, DwgTextPlacement placement, int justification = 0) =>
            PlainLabel(text, [placement.Insert.X, placement.Insert.Y, placement.Insert.Z, 2, 0, 1, 0, justification, 0], placement);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(CreateDrawing([
            ThickLabel("Insert overflow", new DwgTextPlacement(new(3, 5, 1e308), null, 1e308, 0)),
            ThickLabel("Insert finite", new DwgTextPlacement(new(3, 5, 1e308), null, 1e307, 0)),
            ThickLabel("Alignment overflow", new DwgTextPlacement(new(3, 5, 7), new(3, 5, 1e308), 1e308, 0), justification: 1),
        ]), stream);

        Assert.Equal(1, result.Written);
        Assert.Equal(2, result.Invalid);
        var groups = Assert.Single(Entities(Encoding.UTF8.GetString(stream.ToArray())));
        Assert.Equal("Insert finite", groups[1].Single());
        double worldExtension = double.Parse(groups[30].Single(), CultureInfo.InvariantCulture)
            + double.Parse(groups[39].Single(), CultureInfo.InvariantCulture);
        Assert.True(double.IsFinite(worldExtension));
    }

    [Theory]
    [InlineData(@"10\U+0025\U+0025dRoom")] // Two escaped percent signs would form the degree code %%d.
    [InlineData(@"10%\U+0025dRoom")]
    [InlineData(@"10\U+0025%dRoom")]
    [InlineData(@"10%%\U+0064Room")] // The code letter comes from an escape.
    [InlineData(@"%%\U+004BRoom")] // The DXF strikethrough toggle is also a code.
    [InlineData(@"%%\U+0030\U+0036\U+0035")] // %%065 is a character code.
    [InlineData(@"%%06\U+0035")] // Only the last digit of the code comes from an escape.
    [InlineData(@"\U+0025%%d")] // %%%d is no longer the degree code after the escaped percent sign.
    [InlineData(@"\U+005CU+00B0")] // The escaped backslash would start another escape.
    [InlineData(@"\U+005C\U+0055+00B0")]
    [InlineData(@"%%d \U+0025\U+0025d")] // A real code does not excuse the one an escape forms.
    public void Write_CountsUnicodeEscapesThatWouldFormFormattingCodesAsInvalid(string text)
    {
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(CreateDrawing([PlainLabel(text)]), stream);

        Assert.Equal(0, result.Written);
        Assert.Equal(1, result.Invalid);
        Assert.Empty(Entities(Encoding.UTF8.GetString(stream.ToArray())));
    }

    [Fact]
    public void Write_KeepsARealDegreeCodeButNotOneThatEscapesWouldForm()
    {
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(CreateDrawing([
            PlainLabel("10%%dRoom"),
            PlainLabel(@"10\U+0025\U+0025dRoom"),
        ]), stream);

        Assert.Equal(1, result.Written);
        Assert.Equal(1, result.Invalid);
        var groups = Assert.Single(Entities(Encoding.UTF8.GetString(stream.ToArray())));
        Assert.Equal("10%%dRoom", groups[1].Single());
    }

    [Theory]
    [InlineData(@"10%%d\U+00B0", "10%%d°")] // An escape next to a real code leaves the code alone.
    [InlineData(@"%%c \U+0025 50\U+0025", "%%c % 50%")] // Lone escaped percent signs form no code.
    [InlineData(@"\U+0025 %%d", "% %%d")]
    [InlineData(@"\U+005C \U+00B0", @"\ °")]
    public void Write_KeepsRealFormattingCodesNextToUnicodeEscapes(string text, string stored)
    {
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(CreateDrawing([PlainLabel(text)]), stream);

        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);
        var groups = Assert.Single(Entities(Encoding.UTF8.GetString(stream.ToArray())));
        Assert.Equal(stored, groups[1].Single());
    }

    [Theory]
    [InlineData(2, 1e305, 0, true)]
    [InlineData(2, 1e308, 0, false)] // Four glyphs of this width overflow, even at the origin.
    [InlineData(1e308, 1, 0, false)]
    [InlineData(1e154, 1e154, 0, false)] // Neither factor overflows, but their product does.
    [InlineData(1e308, 1e-300, 0, false)] // The glyphs rise and fall by about two heights.
    [InlineData(1e307, 1e-300, 0, true)]
    [InlineData(2, 1e300, 0, true)]
    [InlineData(2, 1e300, 1.5707963267948963, false)] // The slant leans the glyphs by about 3.6e15 heights.
    [InlineData(2, 1e290, 1.5707963267948963, true)]
    public void Write_CountsTextWhoseScaledExtentOverflowsAsInvalid(double height, double widthFactor, double slant, bool expected)
    {
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(CreateDrawing([
            PlainLabel("WWWW", [0, 0, 0, height, 0, widthFactor, slant, 0, 0], new DwgTextPlacement(new(0, 0, 0), null, 0, 0)),
        ]), stream);

        Assert.Equal(expected ? 1 : 0, result.Written);
        Assert.Equal(expected ? 0 : 1, result.Invalid);
        Assert.Equal(expected ? 1 : 0, Entities(Encoding.UTF8.GetString(stream.ToArray())).Count);
    }

    [Theory]
    [InlineData("A", 1.7e308, 0, 0, true, 1, true)]
    [InlineData("A", 1.7e308, 0, 0, true, 3e306, false)] // The outline passes the largest coordinate in the OCS.
    [InlineData("A", 0, 0, 1.7e308, false, 1, true)]
    [InlineData("A", 0, 0, 1.7e308, false, 3e306, false)] // The outline passes the largest coordinate in the world.
    [InlineData("A", 4e307, 4e307, 4e307, true, 1, true)]
    [InlineData("A", 4e307, 4e307, 4e307, true, 3.25e307, false)] // A reach this large is not small next to the anchor.
    [InlineData("A", 0, 0, 1.1e308, false, 2e306, true)]
    [InlineData("WWWWWWWWWW", 0, 0, 1.1e308, false, 2e306, false)] // Ten glyphs reach ten times as far.
    public void Write_CountsTextWhoseOutlineOverflowsNextToALargeAnchorAsInvalid(
        string text, double x, double y, double z, bool tilted, double widthFactor, bool expected)
    {
        var label = PlainLabel(text, [x, y, z, 2, 0, widthFactor, 0, 0, 0], new DwgTextPlacement(new(x, y, z), null, 0, 0),
            tilted ? new DwgPoint3D(1, 1, 1) : null);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(CreateDrawing([label]), stream);

        Assert.Equal(expected ? 1 : 0, result.Written);
        Assert.Equal(expected ? 0 : 1, result.Invalid);
    }

    [Theory]
    [InlineData(3, true, 1152921504606846976.0, 8, 0, false)] // 2^60: the world anchors of a tilted label merge.
    [InlineData(5, true, 1152921504606846976.0, 8, 0, false)]
    [InlineData(3, true, 0, 8, 0, true)] // The same span at zero elevation survives the tilt.
    [InlineData(5, true, 0, 8, 0, true)]
    [InlineData(3, false, 1152921504606846976.0, 8, 0, true)] // And so does the elevation without the tilt.
    [InlineData(5, false, 1152921504606846976.0, 8, 0, true)]
    [InlineData(3, true, 1099511627776.0, 8, 0, true)] // 2^40 is small enough for the rounding not to matter.
    [InlineData(5, true, 1099511627776.0, 8, 0, true)]
    // At 2^56 the world anchors still differ when a reader adds the terms of each coordinate in the
    // written order, but merge when it adds them in another order.
    [InlineData(3, true, 72057594037927936.0, 4, 3, false)]
    [InlineData(5, true, 72057594037927936.0, 4, 3, false)]
    [InlineData(3, false, 72057594037927936.0, 4, 3, true)]
    public void Write_ChecksTheAlignedAndFitSpanBetweenTheWorldAnchors(
        int justification, bool tilted, double elevation, double dx, double dy, bool expected)
    {
        var label = PlainLabel("Raised", [0, 0, elevation, 2, 0, 1, 0, justification, 0],
            new DwgTextPlacement(new(0, 0, elevation), new(dx, dy, elevation), 0, 0), tilted ? new DwgPoint3D(1, 1, 1) : null);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(CreateDrawing([label]), stream);

        Assert.Equal(expected ? 1 : 0, result.Written);
        Assert.Equal(expected ? 0 : 1, result.Invalid);
    }

    private static DwgEntity PlainLabel(string text, double[]? geometry = null, DwgTextPlacement? placement = null,
        DwgPoint3D? normal = null) => new()
    {
        Handle = 1, TypeCode = 1, TypeName = "TEXT", Kind = DwgEntityKind.Text, IsModelSpace = true,
        Text = text, Geometry = geometry ?? [3, 5, 7, 2, 0, 1, 0, 0, 0],
        TextPlacement = placement ?? new DwgTextPlacement(new(3, 5, 7), null, 0, 0),
        TextExtrusion = normal,
    };

    // Reads a DXF string group like an application: "^ " is a caret and "^X" the control character X ^ 0x40.
    private static string ReadDxfText(string value)
    {
        var text = new StringBuilder();
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] != '^' || i + 1 == value.Length)
            {
                text.Append(value[i]);
                continue;
            }

            char next = value[++i];
            text.Append(next == ' ' ? '^' : (char)(next ^ 0x40));
        }

        return text.ToString();
    }

    [Fact]
    public void Write_PreservesGeometryUnitsAndLayers_InAnInvariantUtf8Stream()
    {
        var document = CreateDrawing(
            [
                Entity(DwgEntityKind.Line, [1.5, -2.125, 3, 4, 5.25, 6], "план_01", invisible: true),
                Entity(DwgEntityKind.Point, [10125.125, -2, 1e-7]),
                Entity(DwgEntityKind.Arc, [2, 3, 4, 5, -Math.PI / 2, Math.Tau + Math.PI / 2], normal: new(0, 1, 0)),
                Entity(DwgEntityKind.Circle, [7, 2, 3, 2.5], normal: new(0, 0, -1), rgb: 0x133759),
            ],
            new DwgHeaderVariables { InsUnits = DwgInsUnits.Millimeters, Measurement = 1 },
            [new DwgLayerInfo
            {
                Handle = 0x7, Name = "План_01", IsOff = true, IsFrozen = true, IsLocked = true,
                IsPlottable = false, ColorIndex = 31, TrueColorRgb = 0x123456, LineWeight = 50,
            }]);

        using var stream = new MemoryStream();
        var old = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var result = DwgDxfExporter.Write(document, stream);
            Assert.Equal(4, result.Written);
            Assert.Equal(0, result.Invalid);
            Assert.Empty(result.UnsupportedByKind);
        }
        finally
        {
            CultureInfo.CurrentCulture = old;
        }

        Assert.True(stream.CanWrite);
        string text = Encoding.UTF8.GetString(stream.ToArray());
        Assert.StartsWith("0\r\nSECTION\r\n2\r\nHEADER\r\n", text, StringComparison.Ordinal);
        Assert.EndsWith("0\r\nEOF\r\n", text, StringComparison.Ordinal);
        Assert.Contains("9\r\n$INSUNITS\r\n70\r\n4\r\n", text, StringComparison.Ordinal);
        Assert.Contains("9\r\n$MEASUREMENT\r\n70\r\n1\r\n", text, StringComparison.Ordinal);
        Assert.Contains("2\r\nПлан_01\r\n70\r\n5\r\n62\r\n-31\r\n", text, StringComparison.Ordinal);
        Assert.Contains("420\r\n1193046\r\n290\r\n0\r\n", text, StringComparison.Ordinal);
        Assert.Contains("420\r\n1193046\r\n290\r\n0\r\n370\r\n50\r\n", text, StringComparison.Ordinal);
        var groups = Entities(text);
        Assert.Equal("50", Assert.Single(Records(text, "TABLES").Concat(groups).SelectMany(record => record[370])));
        Assert.Equal(PrimitiveKinds, groups.Select(g => g[0].Single()));
        Assert.Equal("План_01", groups[0][8].Single());
        Assert.Equal("1", groups[0][60].Single());
        Assert.Equal("1.5", groups[0][10].Single());
        Assert.Equal("-2.125", groups[0][20].Single());
        Assert.Equal("6", groups[0][31].Single());
        Assert.Equal(1e-7, double.Parse(groups[1][30].Single(), CultureInfo.InvariantCulture));
        Assert.Equal("2", groups[2][10].Single()); // ARC center is still in its stored OCS.
        Assert.Equal("1", groups[2][220].Single());
        Assert.Equal("270", groups[2][50].Single());
        Assert.Equal("90", groups[2][51].Single());
        Assert.Equal("-1", groups[3][230].Single());
        Assert.Equal("1259353", groups[3][420].Single());
    }

    [Theory]
    [InlineData(0.0, 1.2, "ARC", 1, true, false)]
    [InlineData(0.0, 1.2, "ARC", 1, true, true)]
    [InlineData(0.0, Math.Tau, "CIRCLE", 1, false, false)]
    [InlineData(0.0, Math.Tau, "CIRCLE", 1, true, false)]
    [InlineData(1.2, 1.199999999, "ARC", 2, true, false)]
    public void Write_CircularGeometryPreservesItsWorldPlacementAtTheOcsCutoff(
        double start, double end, string type, int expectedCount, bool inputArc, bool belowCutoff)
    {
        // Division and reciprocal normalization put X on opposite sides of the cutoff.
        var normal = belowCutoff
            ? new DwgPoint3D(0.05624662514441156, 0.052181142547010166, -3.5989662903004813)
            : new DwgPoint3D(0.022769953392292, 0.002953967919306802, 1.4570961217035103);
        var kind = inputArc ? DwgEntityKind.Arc : DwgEntityKind.Circle;
        var document = CreateDrawing([Entity(kind, [4, -2, 3, 5, start, end], normal: normal)]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);

        Assert.Equal(expectedCount, result.Written);
        Assert.Equal(0, result.Invalid);
        var entities = Entities(Encoding.UTF8.GetString(stream.ToArray()));
        Assert.Equal(expectedCount, entities.Count);
        foreach (var entity in entities)
        {
            Assert.Equal(type, entity[0].Single());
            double Group(int code) => double.Parse(entity[code].Single(), CultureInfo.InvariantCulture);

            foreach (var (nx, ny, nz) in AllReaderNormalizations(Group(210), Group(220), Group(230)))
            {
                ComparePoint(4, -2);
                if (type == "ARC")
                {
                    CompareAngle(Group(50));
                    CompareAngle(Group(51));
                }

                void CompareAngle(double degrees)
                {
                    double radians = degrees * (Math.PI / 180);
                    ComparePoint(4 + 5 * Math.Cos(radians), -2 + 5 * Math.Sin(radians));
                }

                void ComparePoint(double x, double y)
                {
                    var expected = OcsToWorld(normal.X, normal.Y, normal.Z, x, y, 3);
                    var actual = UnitOcsToWorld(nx, ny, nz, x - 4 + Group(10), y + 2 + Group(20), Group(30));
                    AssertClose(expected.X, actual.X);
                    AssertClose(expected.Y, actual.Y);
                    AssertClose(expected.Z, actual.Z);
                }
            }
        }
    }

    [Fact]
    public void Write_RejectsCircularEntityIfStabilizingThePlaneMovesADistantCenter()
    {
        var normal = new DwgPoint3D(0.022769953392292, 0.002953967919306802, 1.4570961217035103);
        var document = CreateDrawing([Entity(DwgEntityKind.Circle, [0, 0, 1e12, 5], normal: normal)]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);

        Assert.Equal(0, result.Written);
        Assert.Equal(1, result.Invalid);
        Assert.Empty(Entities(Encoding.UTF8.GetString(stream.ToArray())));
    }

    [Theory]
    [InlineData(0, 100, 1e-13, 0)]
    [InlineData(1e13, 0, 0.0004, 0)]
    [InlineData(0, 2e10, 1e6, 1e-10)]
    public void Write_RejectsCircularGeometryWhenTheAdjustmentExceedsTheFeatureTolerance(
        double x, double z, double radius, double sweep)
    {
        var normal = new DwgPoint3D(0.015625000000000007, 0.015625, 0.9997558295653994);
        var kind = sweep == 0 ? DwgEntityKind.Circle : DwgEntityKind.Arc;
        var document = CreateDrawing([Entity(kind, [x, 0, z, radius, 0, sweep], normal: normal)]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);

        Assert.Equal(0, result.Written);
        Assert.Equal(1, result.Invalid);
        Assert.Empty(Entities(Encoding.UTF8.GetString(stream.ToArray())));
    }

    [Theory]
    [InlineData(1e-8, 0)]
    [InlineData(1, 1e-8)]
    public void Write_RejectsCircularPlacementWhenReadbackRoundoffCanExceedTheFeatureSize(
        double radius, double sweep)
    {
        // The changed extrusion keeps the original arbitrary axis. With a distant
        // local center, identical rounded WCS positions in the writer do not prove
        // that another reader's normalization leaves the feature in place.
        var normal = new DwgPoint3D(0.015625, 0.00649663750466734, 0.9998568162872786);
        var kind = sweep == 0 ? DwgEntityKind.Circle : DwgEntityKind.Arc;
        var document = CreateDrawing([
            Entity(kind, [2147483648, 0, 0, radius, 0, sweep], normal: normal),
            Entity(DwgEntityKind.Line, [0, 0, 0, 1, 2, 3]),
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);

        Assert.Equal(1, result.Written);
        Assert.Equal(1, result.Invalid);
        Assert.Equal("LINE", Assert.Single(Entities(Encoding.UTF8.GetString(stream.ToArray())))[0].Single());
    }

    [Theory]
    [InlineData(1e6, 1e6, 5, 0, 0, 1, 5e-6)]
    [InlineData(0, 0, 5, 0, 1e-6, 1, 5e-12)]
    [InlineData(0, 0, 1e9, 1e-12, 0, 2, 1e-5)]
    public void Write_KeepsCircularGeometryWhenTheCutoffAdjustmentIsNegligible(
        double x, double y, double radius, double start, double end, int emittedCount, double tolerance)
    {
        var normal = new DwgPoint3D(0.015625, 0, 0.9998779222360098);
        bool circle = start == end;
        var kind = circle ? DwgEntityKind.Circle : DwgEntityKind.Arc;
        var document = CreateDrawing([Entity(kind, [x, y, 0, radius, start, end], normal: normal)]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);

        Assert.Equal(emittedCount, result.Written);
        Assert.Equal(0, result.Invalid);
        var entities = Entities(Encoding.UTF8.GetString(stream.ToArray()));
        Assert.Equal(emittedCount, entities.Count);
        double Group(ILookup<int, string> entity, int code) => double.Parse(entity[code].Single(), CultureInfo.InvariantCulture);
        foreach (var entity in entities)
        {
            Assert.Equal(circle ? "CIRCLE" : "ARC", entity[0].Single());
            Assert.Equal(radius, Group(entity, 40));
            foreach (var (nx, ny, nz) in AllReaderNormalizations(Group(entity, 210), Group(entity, 220), Group(entity, 230)))
            {
                ComparePoint(x, y, Group(entity, 10), Group(entity, 20));
                if (!circle && ReferenceEquals(entity, entities[0]))
                {
                    double angle = Group(entity, 50) * Math.PI / 180;
                    ComparePoint(x + radius * Math.Cos(start), y + radius * Math.Sin(start),
                        Group(entity, 10) + radius * Math.Cos(angle), Group(entity, 20) + radius * Math.Sin(angle));
                }

                if (!circle && ReferenceEquals(entity, entities[^1]))
                {
                    double angle = Group(entity, 51) * Math.PI / 180;
                    ComparePoint(x + radius * Math.Cos(end), y + radius * Math.Sin(end),
                        Group(entity, 10) + radius * Math.Cos(angle), Group(entity, 20) + radius * Math.Sin(angle));
                }

                void ComparePoint(double expectedX, double expectedY, double actualX, double actualY)
                {
                    var expected = OcsToWorld(normal.X, normal.Y, normal.Z, expectedX, expectedY, 0);
                    var actual = UnitOcsToWorld(nx, ny, nz, actualX, actualY, Group(entity, 30));
                    double distance = double.Hypot(expected.X - actual.X, double.Hypot(expected.Y - actual.Y, expected.Z - actual.Z));
                    Assert.InRange(distance, 0, tolerance);
                }
            }
        }

        if (emittedCount == 2)
        {
            Assert.Equal(Group(entities[0], 51), Group(entities[1], 50));
        }
    }

    [Theory]
    [InlineData(true, 1.2, 1.2 - 1e-10)]
    [InlineData(true, 1.2, 1.2 - 1e-9)]
    [InlineData(false, 1.2, 1.2 - 1e-10)]
    public void Write_NearFullArcKeepsOuterJoinsOrReportsItInvalid(bool cutoff, double start, double end)
    {
        var normal = cutoff
            ? new DwgPoint3D(0.015625000000000007, 0.015625, 0.9997558295653994)
            : new DwgPoint3D(0, 0, 1);
        const double radius = 1e8, z = 5e12;
        var a = OcsToWorld(normal.X, normal.Y, normal.Z, radius * Math.Cos(start), radius * Math.Sin(start), z);
        var b = OcsToWorld(normal.X, normal.Y, normal.Z, radius * Math.Cos(end), radius * Math.Sin(end), z);
        var document = CreateDrawing([
            Entity(DwgEntityKind.Arc, [0, 0, z, radius, start, end], normal: normal),
            Entity(DwgEntityKind.Line, [a.X, a.Y, a.Z, b.X, b.Y, b.Z]),
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);

        var entities = Entities(Encoding.UTF8.GetString(stream.ToArray()));
        Assert.Equal(cutoff ? 1 : 3, result.Written);
        Assert.Equal(cutoff ? 1 : 0, result.Invalid);
        Assert.Equal(result.Written, entities.Count);
        Assert.All(entities.Take(entities.Count - 1), g => Assert.Equal("ARC", g[0].Single()));
        Assert.Equal("LINE", entities[^1][0].Single());
        var line = entities[^1];
        double Group(ILookup<int, string> entity, int code) => double.Parse(entity[code].Single(), CultureInfo.InvariantCulture);
        Assert.Equal(a.X, Group(line, 10));
        Assert.Equal(a.Y, Group(line, 20));
        Assert.Equal(a.Z, Group(line, 30));
        Assert.Equal(b.X, Group(line, 11));
        Assert.Equal(b.Y, Group(line, 21));
        Assert.Equal(b.Z, Group(line, 31));
        if (!cutoff)
        {
            AssertClose(start, Group(entities[0], 50) * Math.PI / 180);
            AssertClose(end, Group(entities[1], 51) * Math.PI / 180);
            Assert.Equal(Group(entities[0], 51), Group(entities[1], 50));
        }
    }

    [Theory]
    [InlineData(false, 4e10, 1e8, 1.2, 1.2 - 1e-9, 1e-4, 2)]
    [InlineData(false, 1e8, 100, 0, Math.PI / 2, 1e-7, 1)]
    [InlineData(true, 4e10, 1e8, 1.2, 1.2 - 1e-9, 1e-4, 2)]
    [InlineData(true, 1e8, 100, 0, Math.PI / 2, 1e-7, 1)]
    public void Write_CircularGeometryKeepsJoinsWithShortAdjoiningSegments(bool offCutoff,
        double centerZ, double radius, double start, double end, double shortLength, int arcCount)
    {
        var normal = offCutoff
            ? new DwgPoint3D(0.02, 0.02, 0.9996)
            : new DwgPoint3D(0.015625000000000007, 0.015625, 0.9997558295653994);
        var a = OcsToWorld(normal.X, normal.Y, normal.Z, radius * Math.Cos(start), radius * Math.Sin(start), centerZ);
        var b = OcsToWorld(normal.X, normal.Y, normal.Z, radius * Math.Cos(end), radius * Math.Sin(end), centerZ);
        var xAxis = OcsToWorld(normal.X, normal.Y, normal.Z, 1, 0, 0);
        var c = (X: a.X + shortLength * xAxis.X, Y: a.Y + shortLength * xAxis.Y, Z: a.Z + shortLength * xAxis.Z);
        var document = CreateDrawing([
            Entity(DwgEntityKind.Arc, [0, 0, centerZ, radius, start, end], normal: normal),
            Entity(DwgEntityKind.Line, [a.X, a.Y, a.Z, c.X, c.Y, c.Z]),
            Entity(DwgEntityKind.Line, [c.X, c.Y, c.Z, b.X, b.Y, b.Z]),
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);

        var entities = Entities(Encoding.UTF8.GetString(stream.ToArray()));
        Assert.Equal(result.Written, entities.Count);
        Assert.Equal(arcCount + 2, result.Written);
        Assert.Equal(0, result.Invalid);
        var arcs = entities.Where(g => g[0].Single() == "ARC").ToArray();
        var lines = entities.Where(g => g[0].Single() == "LINE").ToArray();
        Assert.Equal(arcCount, arcs.Length);
        Assert.Equal(2, lines.Length);
        double Group(ILookup<int, string> entity, int code) => double.Parse(entity[code].Single(), CultureInfo.InvariantCulture);
        if (arcCount == 2)
        {
            Assert.Equal(Group(arcs[0], 51), Group(arcs[1], 50));
        }

        var first = arcs[0];
        var last = arcs[^1];
        var startAngle = Group(first, 50) * Math.PI / 180;
        var startWorld = OcsToWorld(Group(first, 210), Group(first, 220), Group(first, 230),
            Group(first, 10) + Group(first, 40) * Math.Cos(startAngle),
            Group(first, 20) + Group(first, 40) * Math.Sin(startAngle), Group(first, 30));
        var endAngle = Group(last, 51) * Math.PI / 180;
        var endWorld = OcsToWorld(Group(last, 210), Group(last, 220), Group(last, 230),
            Group(last, 10) + Group(last, 40) * Math.Cos(endAngle),
            Group(last, 20) + Group(last, 40) * Math.Sin(endAngle), Group(last, 30));
        double startGap = double.Hypot(startWorld.X - Group(lines[0], 10),
            double.Hypot(startWorld.Y - Group(lines[0], 20), startWorld.Z - Group(lines[0], 30)));
        double endGap = double.Hypot(endWorld.X - Group(lines[1], 11),
            double.Hypot(endWorld.Y - Group(lines[1], 21), endWorld.Z - Group(lines[1], 31)));
        Assert.InRange(startGap, 0, shortLength / 2);
        Assert.InRange(endGap, 0, shortLength / 2);
    }

    [Theory]
    [InlineData("LINE")]
    [InlineData("LWPOLYLINE")]
    [InlineData("CIRCLE")]
    [InlineData("ARC")]
    public void Write_ArcThroughTinyAdjoiningFeatureKeepsItsWorldEndpoints(string feature)
    {
        var normal = new DwgPoint3D(0.015625000000000007, 0.015625, 0.9997558295653994);
        const double centerZ = 1e8, radius = 100, size = 2e-7;
        var start = OcsToWorld(normal.X, normal.Y, normal.Z, radius, 0, centerZ);
        var end = OcsToWorld(normal.X, normal.Y, normal.Z, 0, radius, centerZ);
        var xAxis = OcsToWorld(normal.X, normal.Y, normal.Z, 1, 0, 0);
        // Each feature has a world-coordinate plane and passes through the arc start.
        var adjoining = feature switch
        {
            "LINE" => Entity(DwgEntityKind.Line,
                [start.X - size * xAxis.X, start.Y - size * xAxis.Y, start.Z - size * xAxis.Z,
                    start.X + size * xAxis.X, start.Y + size * xAxis.Y, start.Z + size * xAxis.Z]),
            "LWPOLYLINE" => Entity(DwgEntityKind.Polyline,
                [0, start.Z, start.X - size, start.Y - size, 1, start.X - size, start.Y + size, 0]),
            "CIRCLE" => Entity(DwgEntityKind.Circle, [start.X - size, start.Y, start.Z, size]),
            _ => Entity(DwgEntityKind.Arc, [start.X - size, start.Y, start.Z, size, -Math.PI / 2, Math.PI / 2]),
        };
        var document = CreateDrawing([
            Entity(DwgEntityKind.Arc, [0, 0, centerZ, radius, 0, Math.PI / 2], normal: normal),
            adjoining,
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);

        Assert.Equal(2, result.Written);
        Assert.Equal(0, result.Invalid);
        var arc = Entities(Encoding.UTF8.GetString(stream.ToArray()))[0];
        double Group(int code) => double.Parse(arc[code].Single(), CultureInfo.InvariantCulture);
        foreach (var (nx, ny, nz) in AllReaderNormalizations(Group(210), Group(220), Group(230)))
        {
            AssertEndpoint(start, Group(50));
            AssertEndpoint(end, Group(51));

            void AssertEndpoint((double X, double Y, double Z) expected, double degrees)
            {
                double radians = degrees * (Math.PI / 180);
                var actual = UnitOcsToWorld(nx, ny, nz, Group(10) + Group(40) * Math.Cos(radians),
                    Group(20) + Group(40) * Math.Sin(radians), Group(30));
                double distance = double.Hypot(expected.X - actual.X,
                    double.Hypot(expected.Y - actual.Y, expected.Z - actual.Z));
                // A few units in the last place of the 1e8 coordinates.
                Assert.InRange(distance, 0, 6e-8);
            }
        }
    }

    [Theory]
    [InlineData(0.0, Math.Tau)]
    [InlineData(0.0, 0.0)]
    [InlineData(-Math.PI, Math.PI)]
    public void Write_FullEllipseParameterFormsDoNotBlockCutoffArcExport(double from, double to)
    {
        var normal = new DwgPoint3D(0.015625, 0, 0.9998779222360098);
        var document = CreateDrawing([
            Entity(DwgEntityKind.Arc, [0, 0, 0, 100, 0, Math.PI / 2], normal: normal),
            Entity(DwgEntityKind.Ellipse, [-1, 100, 0, 1, 0, 0, 0.5, from, to, 0, 1, 0]),
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);
        var entities = Entities(Encoding.UTF8.GetString(stream.ToArray()));

        Assert.Equal(2, result.Written);
        Assert.Equal(0, result.Invalid);
        Assert.Equal(["ARC", "ELLIPSE"], entities.Select(g => g[0].Single()));
    }

    [Fact]
    public void Write_FullTurnArcsReadBackAsCirclesWhilePartialArcKeepsItsSweep()
    {
        double end = 27.0 / 17;
        var document = CreateDrawing(
            [
                Entity(DwgEntityKind.Arc, [2, 3, 4, 5, 0, Math.Tau], normal: new(0, 1, 0)),
                Entity(DwgEntityKind.Arc, [2, 3, 4, 5, 0.7, 0.7], normal: new(0, 1, 0)),
                Entity(DwgEntityKind.Arc, [2, 3, 4, 5, 0.375, 0.375 + Math.Tau], normal: new(0, 1, 0)),
                Entity(DwgEntityKind.Arc, [2, 3, 4, 5, -Math.PI / 2, 0], normal: new(0, 1, 0)),
                Entity(DwgEntityKind.Arc, [2, 3, 4, 5, Math.BitIncrement(end), end], normal: new(0, 1, 0), rgb: 0x123456),
            ]);

        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);
        Assert.Equal(0, result.Invalid);

        string text = Encoding.UTF8.GetString(stream.ToArray());
        var entities = Entities(text);
        Assert.Equal(entities.Count, result.Written);
        Assert.Equal(["CIRCLE", "CIRCLE", "CIRCLE", "ARC"], entities.Take(4).Select(g => g[0].Single()));
        foreach (var groups in entities)
        {
            Assert.Equal(("2", "3", "4", "5"), (groups[10].Single(), groups[20].Single(), groups[30].Single(), groups[40].Single()));
            Assert.Equal(("0", "1", "0"), (groups[210].Single(), groups[220].Single(), groups[230].Single()));
        }

        foreach (var circle in entities.Take(3))
        {
            Assert.Contains("AcDbCircle", circle[100]);
            Assert.DoesNotContain("AcDbArc", circle[100]);
            Assert.False(circle.Contains(50));
            Assert.False(circle.Contains(51));
        }

        var arc = entities[3];
        Assert.Contains("AcDbArc", arc[100]);
        Assert.Equal("270", arc[50].Single());
        Assert.Equal("0", arc[51].Single());

        var nearFull = entities.Skip(4).ToArray();
        Assert.All(nearFull, groups =>
        {
            Assert.Equal("ARC", groups[0].Single());
            Assert.Equal("1193046", groups[420].Single());
        });
        double[] starts = nearFull.Select(g => double.Parse(g[50].Single(), CultureInfo.InvariantCulture)).ToArray();
        double[] ends = nearFull.Select(g => double.Parse(g[51].Single(), CultureInfo.InvariantCulture)).ToArray();
        var sweeps = starts.Zip(ends, (start, finish) => (finish - start + 360) % 360).ToArray();
        Assert.All(sweeps, sweep => Assert.InRange(sweep, double.Epsilon, Math.BitDecrement(360)));
        Assert.Equal(360, sweeps.Sum(), 10);
        Assert.Equal(end * (180 / Math.PI), starts[0], 10);
        Assert.Equal(starts[0], ends[^1], 10);
        Assert.Equal(starts.Skip(1), ends.SkipLast(1));

        ulong[] handles = entities.Select(g => ulong.Parse(g[5].Single(), NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToArray();
        Assert.Equal(handles.Length, handles.Distinct().Count());
        string[] lines = text.Split("\r\n");
        int handseed = Array.IndexOf(lines, "$HANDSEED");
        Assert.True(ulong.Parse(lines[handseed + 2], NumberStyles.HexNumber, CultureInfo.InvariantCulture) > handles.Max());
    }

    [Theory]
    [InlineData(0, 2.220446049250313e-16)]
    [InlineData(0, 1e-6)]
    [InlineData(8.881784197001252e-16, 1e-15)]
    public void Write_ShortArcAcrossWholeTurnOffsetKeepsDistinctAngles(double phase, double end)
    {
        var document = CreateDrawing([Entity(DwgEntityKind.Arc, [0, 0, 0, 100, Math.Tau + phase, end])]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);
        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);

        var arc = Assert.Single(Entities(Encoding.UTF8.GetString(stream.ToArray())));
        Assert.Equal("ARC", arc[0].Single());
        double startDegrees = double.Parse(arc[50].Single(), CultureInfo.InvariantCulture);
        double endDegrees = double.Parse(arc[51].Single(), CultureInfo.InvariantCulture);
        Assert.Equal(phase * (180 / Math.PI), startDegrees);
        Assert.Equal(end * (180 / Math.PI), endDegrees);
        Assert.True(endDegrees > startDegrees);
    }

    [Theory]
    [InlineData(0, "CIRCLE")]
    [InlineData(2.220446049250313e-16, "ARC")]
    public void Write_DistinguishesShortArcFromExactWholeTurnAwayFromZero(double gap, string kind)
    {
        const double phase = 0.125;
        const double radius = 1e17;
        var document = CreateDrawing([Entity(DwgEntityKind.Arc, [0, 0, 0, radius, Math.Tau + phase, phase + gap])]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);
        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);

        var entity = Assert.Single(Entities(Encoding.UTF8.GetString(stream.ToArray())));
        Assert.Equal(kind, entity[0].Single());
        double readRadius = double.Parse(entity[40].Single(), CultureInfo.InvariantCulture);
        Assert.Equal(radius, readRadius);
        if (gap != 0)
        {
            double start = double.Parse(entity[50].Single(), CultureInfo.InvariantCulture);
            double end = double.Parse(entity[51].Single(), CultureInfo.InvariantCulture);
            double chord = 2 * readRadius * Math.Sin((end - start) * (Math.PI / 360));
            Assert.InRange(chord, 20, 25);
        }
    }

    [Theory]
    [InlineData(45, 1e-12, 2)]
    [InlineData(350, 1e-9, 2)]
    [InlineData(45, 1e-6, 1)]
    public void Write_NearFullArcRetainsItsSweepWhenReopened(double startDegrees, double gap, int expectedArcs)
    {
        double start = startDegrees * (Math.PI / 180);
        var document = CreateDrawing([Entity(DwgEntityKind.Arc, [0, 0, 0, 100, start, start - gap])]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);
        Assert.Equal(0, result.Invalid);

        var arcs = Entities(Encoding.UTF8.GetString(stream.ToArray()));
        double sweep = 0;
        double previousEnd = startDegrees;
        foreach (var arc in arcs)
        {
            Assert.Equal("ARC", arc[0].Single());
            Assert.Equal("100", arc[40].Single());
            double from = double.Parse(arc[50].Single(), CultureInfo.InvariantCulture);
            double to = double.Parse(arc[51].Single(), CultureInfo.InvariantCulture);
            Assert.Equal(previousEnd, from, 12);
            double delta = to - from;
            // Reopen using a reader that treats close angles as equal.
            double tolerance = Math.Max(1e-10, 1e-9 * Math.Max(from, to));
            if (Math.Abs(delta) > tolerance)
            {
                sweep += delta < 0 ? delta + 360 : delta;
            }
            previousEnd = to;
        }

        Assert.Equal(360 - gap * (180 / Math.PI), sweep, 12);
        Assert.Equal((start - gap) * (180 / Math.PI), previousEnd, 12);
        Assert.Equal(expectedArcs, arcs.Count);
        Assert.Equal(expectedArcs, result.Written);
    }

    [Fact]
    public void Write_ReportsShortArcWithCoincidentDxfAnglesAsInvalid()
    {
        double start = 27.0 / 17;
        double end = Math.BitIncrement(start);
        var document = CreateDrawing([Entity(DwgEntityKind.Arc, [0, 0, 0, 1e17, start, end])]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);

        Assert.Equal(1, result.Invalid);
        Assert.Equal(0, result.Written);
        Assert.Empty(Entities(Encoding.UTF8.GetString(stream.ToArray())));
    }

    [Theory]
    [InlineData(0, 7, 0.6, 0.8)]
    [InlineData(1, -3, 0, -1)]
    public void Write_LwPolylinePreservesOcsVerticesAndBulges(int closed, int elevation, double ny, double nz)
    {
        var document = CreateDrawing([
            Entity(DwgEntityKind.Polyline, [closed, elevation, 2, 3, 0.5, 6, 3, 0, 4, 8, -1],
                "Contour", normal: new(0, ny, nz), rgb: 0x345678),
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);

        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);
        Assert.Empty(result.UnsupportedByKind);
        string text = Encoding.UTF8.GetString(stream.ToArray());
        var entity = Assert.Single(Entities(text));
        Assert.Equal("LWPOLYLINE", entity[0].Single());
        Assert.Equal("Contour", entity[8].Single());
        Assert.Equal("3430008", entity[420].Single());
        Assert.Equal("AcDbPolyline", entity[100].Last());
        Assert.Equal("3", entity[90].Single());
        Assert.Equal(closed.ToString(CultureInfo.InvariantCulture), entity[70].Single());
        Assert.Equal(elevation.ToString(CultureInfo.InvariantCulture), entity[38].Single());
        Assert.Equal(["2", "6", "4"], entity[10]);
        Assert.Equal(["3", "3", "8"], entity[20]);
        Assert.Empty(entity[30]);
        Assert.Equal(["0.5", "-1"], entity[42]);
        Assert.Contains("10\r\n2\r\n20\r\n3\r\n42\r\n0.5\r\n10\r\n6\r\n20\r\n3\r\n10\r\n4\r\n20\r\n8\r\n42\r\n-1\r\n",
            text, StringComparison.Ordinal);
        Assert.Equal("0", entity[210].Single());
        Assert.Equal(ny, double.Parse(entity[220].Single(), CultureInfo.InvariantCulture));
        Assert.Equal(nz, double.Parse(entity[230].Single(), CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(0.015625, 0.015, 0.9997654021694291)]
    [InlineData(0.015625, 0.015198828125, 0.9997623992722606)]
    public void Write_LwPolylinePreservesWorldVerticesAcrossReaderNormalizations(double nx, double ny, double nz)
    {
        double[] geometry = [1, 7, 2, 3, 0.5, 6, 3, 0, 4, 8, -1];
        var document = CreateDrawing([
            Entity(DwgEntityKind.Polyline, geometry, normal: new(nx, ny, nz)),
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);

        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);
        var entity = Assert.Single(Entities(Encoding.UTF8.GetString(stream.ToArray())));
        double Parse(string value) => double.Parse(value, CultureInfo.InvariantCulture);
        double Group(int code) => Parse(entity[code].Single());
        Assert.Equal(1, Group(70));
        Assert.Equal(7, Group(38));
        Assert.Equal(["0.5", "-1"], entity[42]);

        var written = (X: Group(210), Y: Group(220), Z: Group(230));
        var xs = entity[10].Select(Parse).ToArray();
        var ys = entity[20].Select(Parse).ToArray();
        foreach (var (x, y, z) in ReaderNormalizations(written.X, written.Y, written.Z).Prepend(written))
        {
            for (int i = 0; i < 3; i++)
            {
                var expected = OcsToWorld(nx, ny, nz, geometry[2 + 3 * i], geometry[3 + 3 * i], geometry[1]);
                var actual = UnitOcsToWorld(x, y, z, xs[i], ys[i], Group(38));
                Assert.Equal(expected.X, actual.X, 10);
                Assert.Equal(expected.Y, actual.Y, 10);
                Assert.Equal(expected.Z, actual.Z, 10);
            }
        }
    }

    [Fact]
    public void Write_LwPolylineKeepsDistantEndpointsCoincidentWithLine()
    {
        const double nx = 0.015625000000002, ny = 0.015, nz = 0.9997654021694291;
        var start = OcsToWorld(nx, ny, nz, 1e12, 0, 0);
        var end = OcsToWorld(nx, ny, nz, 1e12, 0.01, 0);
        var document = CreateDrawing([
            Entity(DwgEntityKind.Polyline, [0, 0, 1e12, 0, 0, 1e12, 0.01, 0], normal: new(nx, ny, nz)),
            Entity(DwgEntityKind.Line, [start.X, start.Y, start.Z, end.X, end.Y, end.Z]),
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);

        Assert.Equal(2, result.Written);
        Assert.Equal(0, result.Invalid);
        var entities = Entities(Encoding.UTF8.GetString(stream.ToArray()));
        var polyline = Assert.Single(entities, g => g[0].Single() == "LWPOLYLINE");
        var line = Assert.Single(entities, g => g[0].Single() == "LINE");
        double Parse(string value) => double.Parse(value, CultureInfo.InvariantCulture);
        double Group(ILookup<int, string> entity, int code) => Parse(entity[code].Single());
        var written = (X: Group(polyline, 210), Y: Group(polyline, 220), Z: Group(polyline, 230));
        double[] xs = polyline[10].Select(Parse).ToArray();
        double[] ys = polyline[20].Select(Parse).ToArray();
        var lineEnds = new[]
        {
            (X: Group(line, 10), Y: Group(line, 20), Z: Group(line, 30)),
            (X: Group(line, 11), Y: Group(line, 21), Z: Group(line, 31)),
        };
        foreach (var (x, y, z) in ReaderNormalizations(written.X, written.Y, written.Z).Prepend(written))
        {
            for (int i = 0; i < 2; i++)
            {
                var actual = UnitOcsToWorld(x, y, z, xs[i], ys[i], Group(polyline, 38));
                Assert.True(Math.Abs(actual.X - lineEnds[i].X) < 1e-6, $"X {actual.X:R} != {lineEnds[i].X:R}");
                Assert.True(Math.Abs(actual.Y - lineEnds[i].Y) < 1e-6, $"Y {actual.Y:R} != {lineEnds[i].Y:R}");
                Assert.True(Math.Abs(actual.Z - lineEnds[i].Z) < 1e-6, $"Z {actual.Z:R} != {lineEnds[i].Z:R}");
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Write_LwPolylineKeepsShortJoinAtAxisCutoff(bool addLongLeg)
    {
        var normal = new DwgPoint3D(0.015625000000000007, 0.015625, 0.9997558295653994);
        double[] vertices = [0, 0, 1e12, 0, 0, 1e12, 0.01, 0];
        var start = OcsToWorld(normal.X, normal.Y, normal.Z, 1e12, 0, 0);
        var end = OcsToWorld(normal.X, normal.Y, normal.Z, 1e12, 0.01, 0);
        var document = CreateDrawing([
            Entity(DwgEntityKind.Polyline, addLongLeg ? [.. vertices, 0, 0.01, 0] : vertices, normal: normal),
            Entity(DwgEntityKind.Line, [start.X, start.Y, start.Z, end.X, end.Y, end.Z]),
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);

        Assert.Equal(2, result.Written);
        Assert.Equal(0, result.Invalid);
        AssertPolylineMatchesLine(Encoding.UTF8.GetString(stream.ToArray()), relativeTolerance: 4e-16);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Write_LwPolylineRejectsNudgeThatMovesDistantVerticesTooFar(bool addLongLeg)
    {
        // A change in tilt moves a distant OCS Y coordinate even when the XY direction is kept.
        var normal = new DwgPoint3D(0.015625, 0.015, 0.9997654021694291);
        double[] vertices = [0, 0, 0, 1e12, 0, 0.01, 1e12, 0];
        var document = CreateDrawing([
            Entity(DwgEntityKind.Polyline, addLongLeg ? [.. vertices, 0.01, 0, 0] : vertices, normal: normal),
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);

        Assert.Equal(0, result.Written);
        Assert.Equal(1, result.Invalid);
        Assert.Empty(Entities(Encoding.UTF8.GetString(stream.ToArray())));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Write_LwPolylineChecksDisplacementAtShortClosingSegment(bool closed)
    {
        var normal = new DwgPoint3D(0.015625000000000007, 0.015625, 0.9997558295653994);
        var document = CreateDrawing([
            Entity(DwgEntityKind.Polyline, [closed ? 1 : 0, 0, 0, 1e12, 0, 0, 0, 0, 0.01, 1e12, 0], normal: normal),
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);

        Assert.Equal(closed ? 0 : 1, result.Written);
        Assert.Equal(closed ? 1 : 0, result.Invalid);
    }

    [Theory]
    [InlineData(-1.7918590843387092e308, false)]
    [InlineData(-1.79185908433e308, true)]
    public void Write_LwPolylineRejectsOrKeepsFiniteWorldVerticesAfterStabilizingNormal(
        double firstY, bool written)
    {
        var normal = new DwgPoint3D(0.078125, 0.07091688283783973, 4.9988866040453015);
        double[] geometry = [0, 0, -7.011003225963031e307, firstY, 0, -7.011003225963031e307, -1.79e308, 0];
        var document = CreateDrawing([
            Entity(DwgEntityKind.Polyline, geometry, normal: normal),
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);

        Assert.Equal(written ? 1 : 0, result.Written);
        Assert.Equal(written ? 0 : 1, result.Invalid);
        if (!written)
        {
            Assert.Empty(Entities(Encoding.UTF8.GetString(stream.ToArray())));
            return;
        }

        var entity = Assert.Single(Entities(Encoding.UTF8.GetString(stream.ToArray())));
        double Parse(string value) => double.Parse(value, CultureInfo.InvariantCulture);
        double Group(int code) => Parse(entity[code].Single());
        var writtenNormal = (X: Group(210), Y: Group(220), Z: Group(230));
        double[] xs = entity[10].Select(Parse).ToArray();
        double[] ys = entity[20].Select(Parse).ToArray();
        foreach (var (x, y, z) in ReaderNormalizations(writtenNormal.X, writtenNormal.Y, writtenNormal.Z).Prepend(writtenNormal))
        {
            for (int i = 0; i < 2; i++)
            {
                var actual = UnitOcsToWorld(x, y, z, xs[i], ys[i], Group(38));
                Assert.True(double.IsFinite(actual.X), $"X {actual.X:R}");
                Assert.True(double.IsFinite(actual.Y), $"Y {actual.Y:R}");
                Assert.True(double.IsFinite(actual.Z), $"Z {actual.Z:R}");
            }
        }
    }

    [Fact]
    public void Write_LwPolylineKeepsSafelyNormalizableStoredExtrusionForDistantVertices()
    {
        // Stored extrusions that readers can normalize keep their original components. Writing
        // an already normalized vector makes a second reader normalization shift distant vertices.
        var normal = new DwgPoint3D(25, 21, 26);
        const double far = 1e14;
        var start = OcsToWorld(normal.X, normal.Y, normal.Z, far, 0, 0);
        var end = OcsToWorld(normal.X, normal.Y, normal.Z, far, 0.003, 0);
        var document = CreateDrawing([
            Entity(DwgEntityKind.Polyline, [0, 0, far, 0, 0, far, 0.003, 0], normal: normal),
            Entity(DwgEntityKind.Line, [start.X, start.Y, start.Z, end.X, end.Y, end.Z]),
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);

        Assert.Equal(2, result.Written);
        Assert.Equal(0, result.Invalid);
        var entities = Entities(Encoding.UTF8.GetString(stream.ToArray()));
        var polyline = Assert.Single(entities, g => g[0].Single() == "LWPOLYLINE");
        var line = Assert.Single(entities, g => g[0].Single() == "LINE");
        double Parse(string value) => double.Parse(value, CultureInfo.InvariantCulture);
        double Group(ILookup<int, string> entity, int code) => Parse(entity[code].Single());
        Assert.Equal(25, Group(polyline, 210));
        Assert.Equal(21, Group(polyline, 220));
        Assert.Equal(26, Group(polyline, 230));
        double[] xs = polyline[10].Select(Parse).ToArray();
        double[] ys = polyline[20].Select(Parse).ToArray();
        double elevation = Group(polyline, 38);
        var lineEnds = new[]
        {
            (X: Group(line, 10), Y: Group(line, 20), Z: Group(line, 30)),
            (X: Group(line, 11), Y: Group(line, 21), Z: Group(line, 31)),
        };
        double gx = Group(polyline, 210), gy = Group(polyline, 220), gz = Group(polyline, 230);
        for (int i = 0; i < 2; i++)
        {
            var actual = OcsToWorld(gx, gy, gz, xs[i], ys[i], elevation);
            Assert.True(Math.Abs(actual.X - lineEnds[i].X) < 1e-6, $"X {actual.X:R} != {lineEnds[i].X:R}");
            Assert.True(Math.Abs(actual.Y - lineEnds[i].Y) < 1e-6, $"Y {actual.Y:R} != {lineEnds[i].Y:R}");
            Assert.True(Math.Abs(actual.Z - lineEnds[i].Z) < 1e-6, $"Z {actual.Z:R} != {lineEnds[i].Z:R}");
        }

        foreach (var (x, y, z) in ReaderNormalizations(gx, gy, gz))
        {
            for (int i = 0; i < 2; i++)
            {
                var actual = UnitOcsToWorld(x, y, z, xs[i], ys[i], elevation);
                Assert.True(Math.Abs(actual.X - lineEnds[i].X) < 1e-6, $"X {actual.X:R} != {lineEnds[i].X:R}");
                Assert.True(Math.Abs(actual.Y - lineEnds[i].Y) < 1e-6, $"Y {actual.Y:R} != {lineEnds[i].Y:R}");
                Assert.True(Math.Abs(actual.Z - lineEnds[i].Z) < 1e-6, $"Z {actual.Z:R} != {lineEnds[i].Z:R}");
            }
        }
    }

    [Fact]
    public void Write_LwPolylineAvoidsAccurateNormalizationAxisFlipAtCutoff()
    {
        // Every double normalization order keeps X exactly on the cutoff, but a correctly
        // rounded norm puts it below and changes the OCS axis. The writing must leave headroom.
        var normal = new DwgPoint3D(0.015625, 0.004020192071725226, 0.9998698402445724);
        double[] geometry = [0, 0, 4, 0, 0, 0, 3, 0];
        var document = CreateDrawing([Entity(DwgEntityKind.Polyline, geometry, normal: normal)]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);

        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);
        var entity = Assert.Single(Entities(Encoding.UTF8.GetString(stream.ToArray())));
        double Parse(string value) => double.Parse(value, CultureInfo.InvariantCulture);
        double Group(int code) => Parse(entity[code].Single());
        double gx = Group(210), gy = Group(220), gz = Group(230);
        Assert.True(Math.Abs(gx) > 1.0 / 64.0, $"Written X {gx:R} has no headroom above the cutoff");
        double[] xs = entity[10].Select(Parse).ToArray();
        double[] ys = entity[20].Select(Parse).ToArray();
        double elevation = Group(38);
        foreach (var (x, y, z) in AccurateReaderNormalizations(gx, gy, gz))
        {
            for (int i = 0; i < 2; i++)
            {
                var expected = OcsToWorld(normal.X, normal.Y, normal.Z, geometry[2 + 3 * i], geometry[3 + 3 * i], geometry[1]);
                var actual = UnitOcsToWorld(x, y, z, xs[i], ys[i], elevation);
                AssertClose(expected.X, actual.X);
                AssertClose(expected.Y, actual.Y);
                AssertClose(expected.Z, actual.Z);
            }
        }
    }

    [Fact]
    public void Write_LwPolylineDoesNotRetainStoredExtrusionWhoseReciprocalNormalizationChangesAxis()
    {
        // Dividing by the length keeps X at the cutoff, but multiplying by the reciprocal puts it
        // below. Keeping the stored triple would let readers choose different OCS bases.
        var normal = new DwgPoint3D(0.03403896004609065, 0.017985548808279718, 2.178153243049792);
        double[] geometry = [0, 3, 4, 0, 0, 0, 3, 0];
        var start = OcsToWorld(normal.X, normal.Y, normal.Z, 4, 0, 3);
        var end = OcsToWorld(normal.X, normal.Y, normal.Z, 0, 3, 3);
        var document = CreateDrawing([
            Entity(DwgEntityKind.Polyline, geometry, normal: normal),
            Entity(DwgEntityKind.Line, [start.X, start.Y, start.Z, end.X, end.Y, end.Z]),
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);

        Assert.Equal(2, result.Written);
        Assert.Equal(0, result.Invalid);
        AssertPolylineMatchesLine(Encoding.UTF8.GetString(stream.ToArray()));
    }

    [Fact]
    public void Write_LwPolylineKeepsExtremeVerticesFiniteWhenStoredExtrusionIsNotRetained()
    {
        // The same extrusion with vertices near the largest double: a different OCS basis from
        // the stored triple would overflow the world X coordinate.
        var normal = new DwgPoint3D(0.03403896004609065, 0.017985548808279718, 2.178153243049792);
        double[] geometry = [0, 0.5 * double.MaxValue, 0.995 * double.MaxValue, 0, 0, 0, 0, 0];
        var document = CreateDrawing([Entity(DwgEntityKind.Polyline, geometry, normal: normal)]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);

        Assert.Equal(1, result.Written + result.Invalid);
        if (result.Written == 0)
        {
            Assert.Empty(Entities(Encoding.UTF8.GetString(stream.ToArray())));
            return;
        }

        var entity = Assert.Single(Entities(Encoding.UTF8.GetString(stream.ToArray())));
        double Parse(string value) => double.Parse(value, CultureInfo.InvariantCulture);
        double Group(int code) => Parse(entity[code].Single());
        double[] xs = entity[10].Select(Parse).ToArray();
        double[] ys = entity[20].Select(Parse).ToArray();
        foreach (var (x, y, z) in AllReaderNormalizations(Group(210), Group(220), Group(230)))
        {
            for (int i = 0; i < 2; i++)
            {
                var actual = UnitOcsToWorld(x, y, z, xs[i], ys[i], Group(38));
                Assert.True(double.IsFinite(actual.X), $"X {actual.X:R}");
                Assert.True(double.IsFinite(actual.Y), $"Y {actual.Y:R}");
                Assert.True(double.IsFinite(actual.Z), $"Z {actual.Z:R}");
            }
        }
    }

    [Fact]
    public void Write_LwPolylineAvoidsScaledNormalizationAxisFlipForUnitExtrusion()
    {
        // The exact ratio and every double normalization order stay below the cutoff, but
        // dividing by the largest component first and then by a correctly rounded norm
        // rounds X up to the cutoff, which selects the other OCS axis.
        var normal = new DwgPoint3D(0.015624999999999998, 0.00437842800891961, 0.9998683357038419);
        double[] geometry = [0, 3, 4, 0, 0, 0, 3, 0];
        var start = OcsToWorld(normal.X, normal.Y, normal.Z, 4, 0, 3);
        var end = OcsToWorld(normal.X, normal.Y, normal.Z, 0, 3, 3);
        var document = CreateDrawing([
            Entity(DwgEntityKind.Polyline, geometry, normal: normal),
            Entity(DwgEntityKind.Line, [start.X, start.Y, start.Z, end.X, end.Y, end.Z]),
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);

        Assert.Equal(2, result.Written);
        Assert.Equal(0, result.Invalid);
        AssertPolylineMatchesLine(Encoding.UTF8.GetString(stream.ToArray()));
    }

    [Fact]
    public void Write_LwPolylineWritesUnitExtrusionWhenStoredTripleLacksAxisHeadroom()
    {
        // The unit direction keeps just enough headroom above the cutoff, but the stored triple,
        // which readers normalize themselves, falls a little short of it. The unit direction is
        // written instead, so no reader normalization can reach the other OCS axis.
        var normal = new DwgPoint3D(0.03488215200146445, 0.018431075641284708, 2.232109100973281);
        double[] geometry = [0, 3, 4, 0, 0, 0, 3, 0];
        var start = OcsToWorld(normal.X, normal.Y, normal.Z, 4, 0, 3);
        var end = OcsToWorld(normal.X, normal.Y, normal.Z, 0, 3, 3);
        var document = CreateDrawing([
            Entity(DwgEntityKind.Polyline, geometry, normal: normal),
            Entity(DwgEntityKind.Line, [start.X, start.Y, start.Z, end.X, end.Y, end.Z]),
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);

        Assert.Equal(2, result.Written);
        Assert.Equal(0, result.Invalid);
        string dxf = Encoding.UTF8.GetString(stream.ToArray());
        var polyline = Assert.Single(Entities(dxf), g => g[0].Single() == "LWPOLYLINE");
        double Group(int code) => double.Parse(polyline[code].Single(), CultureInfo.InvariantCulture);
        double gx = Group(210), gy = Group(220), gz = Group(230);
        Assert.NotEqual(normal.X, gx);
        Assert.True(Math.Abs(gx * gx + gy * gy + gz * gz - 1) < 1e-12);
        AssertPolylineMatchesLine(dxf);
    }

    [Theory]
    [InlineData(1e200)]
    [InlineData(1e-200)]
    public void Write_LwPolylineWritesUnitExtrusionWhenStoredTripleCannotBeSquared(double scale)
    {
        // Readers that square the stored components overflow or underflow to a zero length.
        var normal = new DwgPoint3D(25 * scale, 21 * scale, 26 * scale);
        double[] geometry = [0, 2, 4, 0, 0, 0, 3, 0];
        var start = OcsToWorld(normal.X, normal.Y, normal.Z, 4, 0, 2);
        var end = OcsToWorld(normal.X, normal.Y, normal.Z, 0, 3, 2);
        var document = CreateDrawing([
            Entity(DwgEntityKind.Polyline, geometry, normal: normal),
            Entity(DwgEntityKind.Line, [start.X, start.Y, start.Z, end.X, end.Y, end.Z]),
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);

        Assert.Equal(2, result.Written);
        Assert.Equal(0, result.Invalid);
        string dxf = Encoding.UTF8.GetString(stream.ToArray());
        var polyline = Assert.Single(Entities(dxf), g => g[0].Single() == "LWPOLYLINE");
        double Group(int code) => double.Parse(polyline[code].Single(), CultureInfo.InvariantCulture);
        double gx = Group(210), gy = Group(220), gz = Group(230);
        Assert.True(Math.Abs(gx * gx + gy * gy + gz * gz - 1) < 1e-12);
        AssertPolylineMatchesLine(dxf);
    }

    private static void AssertPolylineMatchesLine(string dxf, double relativeTolerance = 1e-12)
    {
        var entities = Entities(dxf);
        var polyline = Assert.Single(entities, g => g[0].Single() == "LWPOLYLINE");
        var line = Assert.Single(entities, g => g[0].Single() == "LINE");
        double Parse(string value) => double.Parse(value, CultureInfo.InvariantCulture);
        double Group(ILookup<int, string> entity, int code) => Parse(entity[code].Single());
        double[] xs = polyline[10].Select(Parse).ToArray();
        double[] ys = polyline[20].Select(Parse).ToArray();
        var lineEnds = new[]
        {
            (X: Group(line, 10), Y: Group(line, 20), Z: Group(line, 30)),
            (X: Group(line, 11), Y: Group(line, 21), Z: Group(line, 31)),
        };
        foreach (var (x, y, z) in AllReaderNormalizations(Group(polyline, 210), Group(polyline, 220), Group(polyline, 230)))
        {
            for (int i = 0; i < 2; i++)
            {
                var actual = UnitOcsToWorld(x, y, z, xs[i], ys[i], Group(polyline, 38));
                AssertClose(lineEnds[i].X, actual.X, relativeTolerance);
                AssertClose(lineEnds[i].Y, actual.Y, relativeTolerance);
                AssertClose(lineEnds[i].Z, actual.Z, relativeTolerance);
            }
        }
    }

    [Theory]
    [InlineData(0x1F, "SOLID")]
    [InlineData(0x20, "TRACE")]
    public void Write_SolidAndTraceAvoidAccurateNormalizationAxisFlipAtCutoff(ushort typeCode, string type)
    {
        var normal = new DwgPoint3D(0.015625, 0.004020192071725226, 0.9998698402445724);
        double[] corners = [4, 0, 3, 1, 2, 3, -1, 4, 3, 2, -3, 3];
        var document = CreateDrawing([
            new DwgEntity
            {
                Handle = 42, Kind = DwgEntityKind.Solid, TypeCode = typeCode, TypeName = type,
                IsModelSpace = true, Geometry = corners, SolidExtrusion = normal, LayerName = "Fill",
            },
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);

        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);
        var entity = Assert.Single(Entities(Encoding.UTF8.GetString(stream.ToArray())));
        Assert.Equal(type, entity[0].Single());
        double Group(int code) => double.Parse(entity[code].Single(), CultureInfo.InvariantCulture);
        double gx = Group(210), gy = Group(220), gz = Group(230);
        foreach (var (x, y, z) in AccurateReaderNormalizations(gx, gy, gz))
        {
            for (int i = 0; i < 4; i++)
            {
                var expected = OcsToWorld(normal.X, normal.Y, normal.Z,
                    corners[3 * i], corners[3 * i + 1], corners[3 * i + 2]);
                var actual = UnitOcsToWorld(x, y, z, Group(10 + i), Group(20 + i), Group(30 + i));
                AssertClose(expected.X, actual.X);
                AssertClose(expected.Y, actual.Y);
                AssertClose(expected.Z, actual.Z);
            }
        }
    }

    [Fact]
    public void Write_PlainLegacyPolylinesPreservePlaneWidthsAndSequence()
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("plain-legacy-2d-ac1032.dwg"));
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);
        Assert.Equal(2, result.Written);
        Assert.Equal(0, result.Invalid);
        Assert.False(result.UnsupportedByKind.ContainsKey(DwgEntityKind.Polyline));
        Assert.False(result.UnsupportedByKind.ContainsKey(DwgEntityKind.Unknown));
        Assert.False(result.UnsupportedByKind.ContainsKey(DwgEntityKind.SeqEnd));
        string text = Encoding.UTF8.GetString(stream.ToArray());
        var records = Entities(text);
        Assert.Equal(["POLYLINE", "VERTEX", "VERTEX", "VERTEX", "SEQEND",
            "POLYLINE", "VERTEX", "VERTEX", "VERTEX", "SEQEND"], records.Select(r => r[0].Single()));
        for (int i = 0; i < 2; i++)
        {
            var parent = records[i * 5];
            Assert.Equal("AcDb2dPolyline", parent[100].Last());
            Assert.Equal(i == 0 ? 129 : 128, Group(parent, 70));
            Assert.Equal(5, Group(parent, 30));
            Assert.Equal(i == 0 ? 2.5 : -1.5, Group(parent, 39));
            Assert.Equal(0.75, Group(parent, 40));
            Assert.Equal(1.25, Group(parent, 41));
            Assert.Equal(i == 0 ? 0.6 : 0, Group(parent, 220));
            Assert.Equal(i == 0 ? 0.8 : -1, Group(parent, 230));
            var children = records.Skip(i * 5 + 1).Take(4).ToArray();
            Assert.All(children, child => Assert.Equal(parent[5].Single(), child[330].Single()));
            var vertices = children.Take(3).ToArray();
            Assert.All(vertices, v => Assert.Equal("AcDb2dVertex", v[100].Last()));
            Assert.Equal(new double[] { 1, 2, 0, 4, 2, 0, 4, 3, 0 },
                vertices.SelectMany(v => PolylineDxfCoordinateCodes.Select(code => Group(v, code))));
            Assert.Equal(new double[] { 0.5, 0.125, 0 }, vertices.Select(v => Group(v, 40)));
            Assert.Equal(new double[] { 0.5, 0.875, 0 }, vertices.Select(v => Group(v, 41)));
            Assert.Equal(new double[] { 0, 0.25, 0 }, vertices.Select(v => Group(v, 42)));
        }
        ulong[] handles = records.Select(r => ulong.Parse(r[5].Single(), NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToArray();
        Assert.Equal(handles.Length, handles.Distinct().Count());
        string[] lines = text.Split("\r\n");
        int seed = Array.IndexOf(lines, "$HANDSEED");
        Assert.True(ulong.Parse(lines[seed + 2], NumberStyles.HexNumber, CultureInfo.InvariantCulture) > handles.Max());

        static double Group(ILookup<int, string> r, int code) => double.Parse(r[code].Single(), CultureInfo.InvariantCulture);
    }

    [Fact]
    public void Write_LegacyPolylineKeepsPlainAndContinuousButNotFittedVertices()
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("legacy-polyline-flags-ac1032.dwg"));
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);
        Assert.Equal(2, result.Written);
        Assert.Equal(0, result.Invalid);
        Assert.Equal(1, result.UnsupportedByKind[DwgEntityKind.Polyline]);
        var records = Entities(Encoding.UTF8.GetString(stream.ToArray()));
        Assert.Equal(10, records.Count);
        Assert.Equal(["1", "129"], records.Where(r => r[0].Single() == "POLYLINE").Select(r => r[70].Single()));
    }

    [Fact]
    public void Write_ExportsLightweightButNotUnverifiedLegacyPolylines()
    {
        var document = CreateDrawing([
            Entity(DwgEntityKind.Polyline, [0, 0, 0, 0, 0, 8, 0, 0], "Lightweight"),
            new DwgEntity
            {
                Handle = 0x2B, TypeCode = 0x0F, TypeName = "POLYLINE_2D", Kind = DwgEntityKind.Polyline,
                IsModelSpace = true, LayerName = "LegacyFit",
                // Assembled legacy geometry can mix frame points and fitted samples.
                Geometry = [0, 0, 0, 0, 0, 4, 8, 0, 8, 0, 0, 0, 0, 0, 4, 4, 0, 8, 0, 0],
            },
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);

        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);
        Assert.Equal(new KeyValuePair<DwgEntityKind, int>(DwgEntityKind.Polyline, 1),
            Assert.Single(result.UnsupportedByKind));
        string text = Encoding.UTF8.GetString(stream.ToArray());
        var entity = Assert.Single(Entities(text));
        Assert.Equal("LWPOLYLINE", entity[0].Single());
        Assert.Equal("Lightweight", entity[8].Single());
        Assert.Equal(["0", "8"], entity[10]);
        Assert.Equal(["0", "0"], entity[20]);
        Assert.DoesNotContain("LegacyFit", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_LwPolylineRejectsInvalidWidthsThicknessAndWidthPairCount()
    {
        var appearances = new DwgLwPolylineAppearance[]
        {
            new(-0.5, 0, null),
            new(double.NaN, 0, null),
            new(double.PositiveInfinity, 0, null),
            new(0.25, double.NaN, null),
            new(0.25, double.PositiveInfinity, null),
            new(0.25, 0, [new(-0.1, 0.2), new(0, 0)]),
            new(0.25, 0, [new(0.1, double.NaN), new(0, 0)]),
            new(0.25, 0, [new(0.1, 0.2)]),
        };
        var document = CreateDrawing(appearances.Select(appearance =>
            Entity(DwgEntityKind.Polyline, [0, 0, 2, 3, 0, 6, 3, 0], polylineAppearance: appearance)).ToArray());
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);

        Assert.Equal(0, result.Written);
        Assert.Equal(appearances.Length, result.Invalid);
        Assert.Empty(Entities(Encoding.UTF8.GetString(stream.ToArray())));
    }

    [Fact]
    public void Write_LwPolylineSkipsInvalidGeometryBeforeWritingAnyEntityGroups()
    {
        var document = CreateDrawing([
            Entity(DwgEntityKind.Polyline, [1, 7, 2, 3, 0]),
            Entity(DwgEntityKind.Polyline, [1, 7, 2, 3, 0, 4, 8, 0, 99]),
            Entity(DwgEntityKind.Polyline, [1, 7, 2, 3, 0, 4, 8, double.NaN]),
            Entity(DwgEntityKind.Polyline, [1, 7, 2, 3, 0, 4, 8, 0], normal: new(0, 0, 0)),
            Entity(DwgEntityKind.Line, [0, 0, 0, 1, 1, 1]),
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);

        Assert.Equal(4, result.Invalid);
        Assert.Equal(1, result.Written);
        Assert.Empty(result.UnsupportedByKind);
        Assert.Equal("LINE", Assert.Single(Entities(Encoding.UTF8.GetString(stream.ToArray())))[0].Single());
    }

    [Theory]
    [InlineData(0, Math.Tau, 0, Math.Tau)]
    [InlineData(-Math.PI, Math.PI, 0, Math.Tau)]
    [InlineData(0.7, 0.7, 0, Math.Tau)]
    [InlineData(5.75, 0.25, 5.75, 0.25)]
    [InlineData(-1.5, 0.75, -1.5, 0.75)]
    public void Write_EllipsePreservesWorldGeometryAndRadianParameters(double from, double to,
        double expectedFrom, double expectedTo)
    {
        var document = CreateDrawing([
            Entity(DwgEntityKind.Ellipse, [7, 3, -5, 4, 4, -3, 0.5, from, to, 0, 0.6, 0.8], "Contour"),
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);

        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);
        Assert.Empty(result.UnsupportedByKind);
        var entity = Assert.Single(Entities(Encoding.UTF8.GetString(stream.ToArray())));
        Assert.Equal("ELLIPSE", entity[0].Single());
        Assert.Equal("Contour", entity[8].Single());
        Assert.Equal("AcDbEllipse", entity[100].Last());
        foreach (var (code, value) in new (int, double)[]
        {
            (10, 7), (20, 3), (30, -5), (11, 4), (21, 4), (31, -3), (210, 0), (220, 0.6),
            (230, 0.8), (40, 0.5), (41, expectedFrom), (42, expectedTo),
        })
        {
            double actual = double.Parse(entity[code].Single(), CultureInfo.InvariantCulture);
            if (code is 210 or 220 or 230)
                Assert.Equal(value, actual, 14);
            else
                Assert.Equal(value, actual);
        }
    }

    [Theory]
    [InlineData(4 + 2e-9, 4)]
    [InlineData(-Math.PI + 2e-9, Math.PI)]
    public void Write_EllipsePreservesAlmostFullSweepAndRejectsReverseTinySweep(double from, double to)
    {
        var document = CreateDrawing([
            Entity(DwgEntityKind.Ellipse, [0, 0, 0, 100, 0, 0, 0.5, from, to, 0, 0, 1]),
            Entity(DwgEntityKind.Ellipse, [0, 0, 0, 1e12, 0, 0, 0.5, to, from, 0, 0, 1]),
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);
        Assert.Equal(2, result.Written);
        Assert.Equal(1, result.Invalid);
        var parts = Entities(Encoding.UTF8.GetString(stream.ToArray())).ToArray();
        Assert.Equal(2, parts.Length);
        double Param(int i, int code) => double.Parse(parts[i][code].Single(), CultureInfo.InvariantCulture);
        Assert.Equal(from, Param(0, 41));
        Assert.Equal(to, Param(1, 42));
        Assert.Equal(Param(0, 42), Param(1, 41));
        Assert.NotEqual(parts[0][5].Single(), parts[1][5].Single());
        double Sweep(int i) => (Param(i, 42) - Param(i, 41) + Math.Tau) % Math.Tau;
        Assert.InRange(Sweep(0), 3.14, Math.PI);
        Assert.InRange(Sweep(1), 3.14, Math.PI);
        Assert.Equal(Math.Tau - 2e-9, Sweep(0) + Sweep(1), 13);
    }

    [Theory]
    [InlineData(1e-200)]
    [InlineData(1e200)]
    public void Write_EllipseNormalizesScaledExtrusion(double scale)
    {
        var document = CreateDrawing([
            Entity(DwgEntityKind.Ellipse, [0, 0, 0, 0, 0, 100, 0.5, 0, 1, scale, 2 * scale, 0]),
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);
        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);
        var entity = Assert.Single(Entities(Encoding.UTF8.GetString(stream.ToArray())));
        double Normal(int code) => double.Parse(entity[code].Single(), CultureInfo.InvariantCulture);
        Assert.Equal(1 / Math.Sqrt(5), Normal(210), 14);
        Assert.Equal(2 / Math.Sqrt(5), Normal(220), 14);
        Assert.Equal(0, Normal(230));
    }

    [Fact]
    public void Write_EllipseCountsInvalidAxesRatioAndParametersBeforeWriting()
    {
        var document = CreateDrawing([
            Entity(DwgEntityKind.Ellipse, [0, 0, 0, 0, 0, 0, 0.5, 0, 1, 0, 0, 1]),
            Entity(DwgEntityKind.Ellipse, [0, 0, 0, 1, 0, 0, 0.5, 0, 1, 0, 0, 0]),
            Entity(DwgEntityKind.Ellipse, [0, 0, 0, 0, 0, 3, 0.5, 0, 1, 0, 0, 1]),
            Entity(DwgEntityKind.Ellipse, [0, 0, 0, 1, 0, 0, 1.1, 0, 1, 0, 0, 1]),
            Entity(DwgEntityKind.Ellipse, [0, 0, 0, 1, 0, 0, 0.5, double.PositiveInfinity, 1, 0, 0, 1]),
            Entity(DwgEntityKind.Line, [0, 0, 0, 1, 2, 3]),
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);

        Assert.Equal(5, result.Invalid);
        Assert.Equal(1, result.Written);
        Assert.Empty(result.UnsupportedByKind);
        Assert.Equal("LINE", Assert.Single(Entities(Encoding.UTF8.GetString(stream.ToArray())))[0].Single());
    }

    [Theory]
    [InlineData(1e-200)]
    [InlineData(1e200)]
    public void Write_ConstructionLinesPreserveAnchorsAndSignedDirections(double scale)
    {
        var document = CreateDrawing([
            Entity(DwgEntityKind.Ray, [11, -13, 17, -2 * scale, 3 * scale, -6 * scale], "Rays", rgb: 0x123456),
            Entity(DwgEntityKind.XLine, [-19, 23, -29, 2 * scale, -3 * scale, 6 * scale], "Axes", invisible: true),
            Entity(DwgEntityKind.Ray, [0, 0, 0, 0, -0.0, 0]),
            Entity(DwgEntityKind.XLine, [0, 0, 0, 1, double.PositiveInfinity, 0]),
            Entity(DwgEntityKind.Ray, [0, 0, 0, 1, 2]),
            Entity(DwgEntityKind.XLine, [0, 0, 0, 1, 0, 0], modelSpace: false),
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);
        Assert.Equal(2, result.Written);
        Assert.Equal(3, result.Invalid);
        Assert.Equal(1, result.OutsideModelSpace);
        Assert.Empty(result.UnsupportedByKind);

        var entities = Entities(Encoding.UTF8.GetString(stream.ToArray())).ToArray();
        Assert.Equal(2, entities.Length);
        var ray = entities[0];
        var xline = entities[1];
        Assert.Equal("RAY", ray[0].Single());
        Assert.Equal("XLINE", xline[0].Single());
        Assert.Equal("AcDbRay", ray[100].Last());
        Assert.Equal("AcDbXline", xline[100].Last());
        Assert.Equal("Rays", ray[8].Single());
        Assert.Equal("Axes", xline[8].Single());
        Assert.Equal("1193046", ray[420].Single());
        Assert.Equal("1", xline[60].Single());
        foreach (var (code, expectedRay, expectedXline) in new (int, double, double)[]
        {
            (10, 11, -19), (20, -13, 23), (30, 17, -29),
            (11, -2.0 / 7, 2.0 / 7), (21, 3.0 / 7, -3.0 / 7), (31, -6.0 / 7, 6.0 / 7),
        })
        {
            Assert.Equal(expectedRay, double.Parse(ray[code].Single(), CultureInfo.InvariantCulture), 14);
            Assert.Equal(expectedXline, double.Parse(xline[code].Single(), CultureInfo.InvariantCulture), 14);
        }
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 5)]
    [InlineData(true, 10)]
    [InlineData(true, 15)]
    public void Write_3dFacePreservesCornersAndInvisibleEdges(bool triangle, byte flags)
    {
        double[] corners = [1, 2, 0, 5, -7, 3, 11, 13, -17, 19, -23, 29];
        if (triangle)
        {
            Array.Copy(corners, 6, corners, 9, 3);
        }

        var doc = CreateDrawing([
            Entity(DwgEntityKind.Face3d, corners, "Faces", rgb: 0x123456, faceInvisibleEdges: flags),
            Entity(DwgEntityKind.Face3d, [1, 2, 0]),
            Entity(DwgEntityKind.Face3d, [1, 2, 0, 5, -7, 3, 11, 13, -17, 19, -23, double.NaN]),
            Entity(DwgEntityKind.Face3d, corners, modelSpace: false),
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(doc, stream);
        Assert.Equal(1, result.Written);
        Assert.Equal(2, result.Invalid);
        Assert.Equal(1, result.OutsideModelSpace);
        Assert.Empty(result.UnsupportedByKind);
        var face = Assert.Single(Entities(Encoding.UTF8.GetString(stream.ToArray())));
        Assert.Equal("3DFACE", face[0].Single());
        Assert.Equal("AcDbFace", face[100].Last());
        Assert.Equal("Faces", face[8].Single());
        Assert.Equal("1193046", face[420].Single());
        if (flags == 0)
            Assert.Empty(face[70]);
        else
            Assert.Equal(flags.ToString(CultureInfo.InvariantCulture), face[70].Single());
        for (int i = 0; i < 4; i++)
            for (int axis = 0; axis < 3; axis++)
                Assert.Equal(corners[3 * i + axis], double.Parse(face[10 + i + 10 * axis].Single(), CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(0x1F, "SOLID", -2.5)]
    [InlineData(0x20, "TRACE", 3.5)]
    public void Write_SolidAndTracePreserveObjectCoordinatesAndThickness(ushort typeCode, string type, double thickness)
    {
        double[] corners = [1, 2, 5, 8, 3, 5, -1, 9, 5, 11, 7, 5];
        var doc = CreateDrawing([
            new DwgEntity
            {
                Handle = 42, Kind = DwgEntityKind.Solid, TypeCode = typeCode, TypeName = type,
                IsModelSpace = true, Geometry = corners, SolidThickness = thickness,
                SolidExtrusion = new DwgPoint3D(0, -3e-200, 4e-200), LayerName = "Fill",
            },
            new DwgEntity
            {
                Handle = 43, Kind = DwgEntityKind.Solid, TypeCode = typeCode, TypeName = type,
                IsModelSpace = true, Geometry = corners, SolidThickness = double.NaN,
            },
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(doc, stream);
        Assert.Equal(1, result.Written);
        Assert.Equal(1, result.Invalid);
        var entity = Assert.Single(Entities(Encoding.UTF8.GetString(stream.ToArray())));
        Assert.Equal(type, entity[0].Single());
        Assert.Equal("AcDbTrace", entity[100].Last());
        Assert.Equal("Fill", entity[8].Single());
        double Group(int code) => double.Parse(entity[code].Single(), CultureInfo.InvariantCulture);
        Assert.Equal(thickness, Group(39));
        Assert.Equal(-0.6, Group(220), 14);
        Assert.Equal(0.8, Group(230), 14);
        for (int i = 0; i < 4; i++)
            for (int axis = 0; axis < 3; axis++)
                Assert.Equal(corners[3 * i + axis], Group(10 + i + 10 * axis));
    }

    [Theory]
    [InlineData(0x1F, "SOLID", 1.0)]
    [InlineData(0x20, "TRACE", 1.0)]
    [InlineData(0x1F, "SOLID", 3.0)]
    [InlineData(0x20, "TRACE", 3.0)]
    public void Write_SolidAndTracePreserveWorldCornersAtOcsAxisCutoff(ushort typeCode, string type, double scale)
    {
        // X is exactly 1/64, the OCS arbitrary-axis cutoff. Renormalizing the stored unit
        // normal can round X below the cutoff and switch the local X axis from world Z to Y.
        var normal = new DwgPoint3D((1.0 / 64.0) * scale, 0.015 * scale, 0.9997654021694291 * scale);
        double[] corners = [4, 0, 3, 1, 2, 3, -1, 4, 3, 2, -3, 3];
        var doc = CreateDrawing([
            new DwgEntity
            {
                Handle = 42, Kind = DwgEntityKind.Solid, TypeCode = typeCode, TypeName = type,
                IsModelSpace = true, Geometry = corners, SolidExtrusion = normal, LayerName = "Fill",
            },
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(doc, stream);
        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);
        var entity = Assert.Single(Entities(Encoding.UTF8.GetString(stream.ToArray())));
        Assert.Equal(type, entity[0].Single());
        double Group(int code) => double.Parse(entity[code].Single(), CultureInfo.InvariantCulture);
        if (scale == 1.0)
        {
            // A reader that divides by the largest component first can resolve a normal exactly on
            // the cutoff differently, so the writer may move it by about 1e-14.
            Assert.Equal(normal.X, Group(210), 12);
            Assert.Equal(normal.Y, Group(220), 12);
            Assert.Equal(normal.Z, Group(230), 12);
        }

        foreach (var (lx, ly, lz) in ReaderNormalizations(Group(210), Group(220), Group(230)))
        {
            for (int i = 0; i < 4; i++)
            {
                var expected = OcsToWorld(normal.X, normal.Y, normal.Z,
                    corners[3 * i], corners[3 * i + 1], corners[3 * i + 2]);
                var actual = OcsToWorld(lx, ly, lz, Group(10 + i), Group(20 + i), Group(30 + i));
                Assert.Equal(expected.X, actual.X, 12);
                Assert.Equal(expected.Y, actual.Y, 12);
                Assert.Equal(expected.Z, actual.Z, 12);
            }
        }
    }

    [Theory]
    [InlineData(0x1F, "SOLID", 0.0146484375, 0.014062499999999999, 0.9372800645338398)]
    [InlineData(0x20, "TRACE", 0.0146484375, 0.014062499999999999, 0.9372800645338398)]
    // Direct division and reciprocal multiplication agree on the axis; dividing by the largest
    // component first does not.
    [InlineData(0x1F, "SOLID", 0.078125, 0.07091688283783973, 4.9988866040453015)]
    [InlineData(0x20, "TRACE", 0.078125, 0.07091688283783973, 4.9988866040453015)]
    // The usual length calculations agree, but a reader can treat this stored normal as unit.
    [InlineData(0x1F, "SOLID", 0.015625, 0.015198828125, 0.9997623992722606)]
    [InlineData(0x20, "TRACE", 0.015625, 0.015198828125, 0.9997623992722606)]
    public void Write_SolidAndTraceRoundTripNormalWithIndependentReadback(
        ushort typeCode, string type, double normalX, double normalY, double normalZ)
    {
        var normal = new DwgPoint3D(normalX, normalY, normalZ);
        double[] corners = [4, 0, 3, 1, 2, 3, -1, 4, 3, 2, -3, 3];
        var doc = CreateDrawing([
            new DwgEntity
            {
                Handle = 42, Kind = DwgEntityKind.Solid, TypeCode = typeCode, TypeName = type,
                IsModelSpace = true, Geometry = corners, SolidExtrusion = normal, LayerName = "Fill",
            },
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(doc, stream);
        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);
        var entity = Assert.Single(Entities(Encoding.UTF8.GetString(stream.ToArray())));
        Assert.Equal(type, entity[0].Single());
        double Group(int code) => double.Parse(entity[code].Single(), CultureInfo.InvariantCulture);
        double gx = Group(210), gy = Group(220), gz = Group(230);

        // Include readers that use the written unit extrusion directly as well as readers
        // that normalize it. All must select the same OCS axis as the source drawing.
        foreach (var (lx, ly, lz) in ReaderNormalizations(gx, gy, gz).Prepend((gx, gy, gz)))
        {
            for (int i = 0; i < 4; i++)
            {
                var expected = OcsToWorld(normal.X, normal.Y, normal.Z,
                    corners[3 * i], corners[3 * i + 1], corners[3 * i + 2]);
                var actual = UnitOcsToWorld(lx, ly, lz,
                    Group(10 + i), Group(20 + i), Group(30 + i));
                Assert.Equal(expected.X, actual.X, 12);
                Assert.Equal(expected.Y, actual.Y, 12);
                Assert.Equal(expected.Z, actual.Z, 12);
            }
        }
    }

    [Theory]
    [InlineData(0x1F, "SOLID")]
    [InlineData(0x20, "TRACE")]
    public void Write_SolidAndTraceWriteReadableExtrusionForUnsquarableNormalAtExtremeCorner(
        ushort typeCode, string type)
    {
        // The stored extrusion sits on the OCS axis cutoff and is too large to square, and the
        // first corner is the largest finite coordinate. Whatever extrusion is written must
        // be one a reader can normalize, and every reader must reopen the corners in place.
        var normal = new DwgPoint3D(1.5624999999999998e158, 2.7374903633980807e157, 9.998741748447702e159);
        double[] corners = [double.MaxValue, 0, 0, 1, 2, 3, -1, 4, 3, 2, -3, 3];
        var doc = CreateDrawing([
            new DwgEntity
            {
                Handle = 42, Kind = DwgEntityKind.Solid, TypeCode = typeCode, TypeName = type,
                IsModelSpace = true, Geometry = corners, SolidExtrusion = normal, LayerName = "Fill",
            },
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(doc, stream);
        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);
        var entity = Assert.Single(Entities(Encoding.UTF8.GetString(stream.ToArray())));
        Assert.Equal(type, entity[0].Single());
        double Group(int code) => double.Parse(entity[code].Single(), CultureInfo.InvariantCulture);
        foreach (int code in new[] { 10, 20, 30, 11, 21, 31, 12, 22, 32, 13, 23, 33, 210, 220, 230 })
        {
            Assert.True(double.IsFinite(Group(code)), $"Group {code} is not finite: {Group(code)}");
        }

        double gx = Group(210), gy = Group(220), gz = Group(230);
        double squared = gx * gx + gy * gy + gz * gz;
        Assert.True(double.IsNormal(squared), $"The written extrusion cannot be squared: {squared}");
        foreach (var (lx, ly, lz) in ReaderNormalizations(gx, gy, gz))
        {
            for (int i = 0; i < 4; i++)
            {
                var expected = OcsToWorld(normal.X, normal.Y, normal.Z,
                    corners[3 * i], corners[3 * i + 1], corners[3 * i + 2]);
                var actual = OcsToWorld(lx, ly, lz, Group(10 + i), Group(20 + i), Group(30 + i));
                AssertClose(expected.X, actual.X);
                AssertClose(expected.Y, actual.Y);
                AssertClose(expected.Z, actual.Z);
            }
        }
    }

    private static void AssertClose(double expected, double actual, double relativeTolerance = 1e-12) =>
        Assert.True(Math.Abs(actual - expected) <= relativeTolerance * Math.Max(1, Math.Abs(expected)),
            $"{actual:R} is not close to {expected:R}");

    // The normalizations a reader may apply to an extrusion it reads: divide by the length or
    // multiply by its reciprocal, each with and without first dividing by the largest component.
    private static IEnumerable<(double X, double Y, double Z)> ReaderNormalizations(double x, double y, double z)
    {
        foreach (bool scaleFirst in new[] { false, true })
        {
            double sx = x, sy = y, sz = z;
            if (scaleFirst)
            {
                double scale = Math.Max(Math.Abs(x), Math.Max(Math.Abs(y), Math.Abs(z)));
                sx /= scale; sy /= scale; sz /= scale;
            }

            double length = Math.Sqrt(sx * sx + sy * sy + sz * sz);
            yield return (sx / length, sy / length, sz / length);
            double inverse = 1.0 / length;
            yield return (sx * inverse, sy * inverse, sz * inverse);
        }
    }

    // The written triple as it is, plus every ordinary and accurate reader normalization of it.
    private static IEnumerable<(double X, double Y, double Z)> AllReaderNormalizations(double x, double y, double z) =>
        ReaderNormalizations(x, y, z).Concat(AccurateReaderNormalizations(x, y, z)).Prepend((x, y, z));

    // Normalizations from a reader that rounds the length and its products more accurately.
    private static IEnumerable<(double X, double Y, double Z)> AccurateReaderNormalizations(double x, double y, double z)
    {
        var direct = AccurateNormalize(x, y, z);
        yield return direct;
        double scale = Math.Max(Math.Abs(x), Math.Max(Math.Abs(y), Math.Abs(z)));
        if (scale > 0 && double.IsFinite(scale))
        {
            yield return AccurateNormalize(x / scale, y / scale, z / scale);
        }
    }

    private static (double X, double Y, double Z) AccurateNormalize(double x, double y, double z)
    {
        var squared = Add(Add(Square(x), Square(y)), Square(z));
        double length = Math.Sqrt(squared.High);
        length += (Math.FusedMultiplyAdd(-length, length, squared.High) + squared.Low) / (2 * length);
        return (x / length, y / length, z / length);

        static (double High, double Low) Square(double value)
        {
            double high = value * value;
            return (high, Math.FusedMultiplyAdd(value, value, -high));
        }

        static (double High, double Low) Add((double High, double Low) left, (double High, double Low) right)
        {
            double sum = left.High + right.High;
            double virtualRight = sum - left.High;
            double error = (left.High - (sum - virtualRight)) + (right.High - virtualRight);
            double lowSum = left.Low + right.Low + error;
            double high = sum + lowSum;
            return (high, lowSum - (high - sum));
        }
    }

    [Theory]
    [InlineData(0x1F, "SOLID")]
    [InlineData(0x20, "TRACE")]
    public void Write_SolidAndTraceKeepExtremeCornersFiniteAtOcsAxisCutoff(ushort typeCode, string type)
    {
        var normal = new DwgPoint3D((1.0 / 64.0) * 3, 0.015 * 3, 0.9997654021694291 * 3);
        double[] corners = [1.35e308, -1.35e308, 0, 1, 2, 3, -1, 4, 3, 2, -3, 3];
        var doc = CreateDrawing([
            new DwgEntity
            {
                Handle = 42, Kind = DwgEntityKind.Solid, TypeCode = typeCode, TypeName = type,
                IsModelSpace = true, Geometry = corners, SolidExtrusion = normal, LayerName = "Fill",
            },
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(doc, stream);
        Assert.Equal(1, result.Written + result.Invalid);
        if (result.Written == 1)
        {
            var entity = Assert.Single(Entities(Encoding.UTF8.GetString(stream.ToArray())));
            Assert.Equal(type, entity[0].Single());
            foreach (int code in new[] { 10, 20, 30, 11, 21, 31, 12, 22, 32, 13, 23, 33, 210, 220, 230 })
            {
                double value = double.Parse(entity[code].Single(), CultureInfo.InvariantCulture);
                Assert.True(double.IsFinite(value), $"Group {code} is not finite: {value}");
            }
        }
    }

    [Theory]
    [InlineData(0x1F, "SOLID", false)]
    [InlineData(0x20, "TRACE", false)]
    [InlineData(0x1F, "SOLID", true)]
    [InlineData(0x20, "TRACE", true)]
    public void Write_SolidAndTraceSkipUnsafeWorldCornersAfterStabilizingNormal(
        ushort typeCode, string type, bool forceOriginalCornerFallback)
    {
        var normal = new DwgPoint3D(0.078125, 0.07091688283783973, 4.9988866040453015);
        double[] corners = [-7.011003225963031e307, -1.7918590843387092e308, 0, 1, 2, 3, -1, 4, 3, 2, -3, 3];
        Assert.True(double.IsFinite(OcsToWorld(normal.X, normal.Y, normal.Z, corners[0], corners[1], corners[2]).X));
        if (forceOriginalCornerFallback)
        {
            corners[3] = double.MaxValue;
            corners[4] = -1e307;
            corners[5] = 0;
        }

        AssertSolidWithUnsafeCornersIsInvalid(typeCode, type, normal, corners);
    }

    [Theory]
    [InlineData(0x1F, "SOLID")]
    [InlineData(0x20, "TRACE")]
    public void Write_SolidAndTraceSkipUnsafeWorldCornersWithStableNormal(ushort typeCode, string type)
    {
        AssertSolidWithUnsafeCornersIsInvalid(typeCode, type, new DwgPoint3D(1, 1, 0),
            [double.MaxValue, 0, double.MaxValue, 1, 2, 3, -1, 4, 3, 2, -3, 3]);
    }

    private static void AssertSolidWithUnsafeCornersIsInvalid(
        ushort typeCode, string type, DwgPoint3D normal, double[] corners)
    {
        var doc = CreateDrawing([
            new DwgEntity
            {
                Handle = 42, Kind = DwgEntityKind.Solid, TypeCode = typeCode, TypeName = type,
                IsModelSpace = true, Geometry = corners, SolidExtrusion = normal,
            },
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(doc, stream);
        Assert.Equal(0, result.Written);
        Assert.Equal(1, result.Invalid);
        Assert.Empty(Entities(Encoding.UTF8.GetString(stream.ToArray())));
    }

    internal static (double X, double Y, double Z) OcsToWorld(
        double nx, double ny, double nz, double x, double y, double z)
    {
        double length = Math.Sqrt(nx * nx + ny * ny + nz * nz);
        if (!double.IsNormal(length * length))
        {
            // A stored extrusion too large or too small to square is scaled first.
            double scale = Math.Max(Math.Abs(nx), Math.Max(Math.Abs(ny), Math.Abs(nz)));
            nx /= scale; ny /= scale; nz /= scale;
            length = Math.Sqrt(nx * nx + ny * ny + nz * nz);
        }

        nx /= length; ny /= length; nz /= length;
        return UnitOcsToWorld(nx, ny, nz, x, y, z);
    }

    private static (double X, double Y, double Z) UnitOcsToWorld(
        double nx, double ny, double nz, double x, double y, double z)
    {
        double ax, ay, az;
        if (Math.Abs(nx) < 1.0 / 64.0 && Math.Abs(ny) < 1.0 / 64.0)
        {
            ax = nz; ay = 0; az = -nx;
        }
        else
        {
            ax = -ny; ay = nx; az = 0;
        }

        double axisLength = Math.Sqrt(ax * ax + ay * ay + az * az);
        ax /= axisLength; ay /= axisLength; az /= axisLength;
        double bx = ny * az - nz * ay;
        double by = nz * ax - nx * az;
        double bz = nx * ay - ny * ax;
        return (x * ax + y * bx + z * nx, x * ay + y * by + z * ny, x * az + y * bz + z * nz);
    }

    [Fact]
    public void Write_CountsUnsupportedOutsideAndInvalidEntitiesWithoutReplacingTheirGeometry()
    {
        var document = CreateDrawing(
            [
                Entity(DwgEntityKind.Point, [1, 2, 3], "0"),
                Entity(DwgEntityKind.Line, [1, 2], "0"),
                Entity(DwgEntityKind.Line, [1, 2, 3, 4, 5, double.NaN], "0"),
                Entity(DwgEntityKind.Circle, [1, 2, 3, 0]),
                Entity(DwgEntityKind.Circle, [1, 2, 3, 4], normal: new(0, 0, 0)),
                Entity(DwgEntityKind.Point, [1, 2, 3], "bad\n0\nLINE"),
                Entity(DwgEntityKind.Point, [1, 2, 3], "paper", modelSpace: false),
                Entity(DwgEntityKind.Insert, [1, 2, 3]),
                Entity(DwgEntityKind.Insert, [1, 2, 3]),
            ]);

        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);
        Assert.Equal(1, result.Written);
        Assert.Equal(5, result.Invalid);
        Assert.Equal(1, result.OutsideModelSpace);
        Assert.Equal(2, Assert.Single(result.UnsupportedByKind).Value);
        string text = Encoding.UTF8.GetString(stream.ToArray());
        Assert.Single(Entities(text));
        Assert.DoesNotContain("bad", text, StringComparison.Ordinal);
        Assert.Contains("9\r\n$INSUNITS\r\n70\r\n0\r\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$PDMODE", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$PDSIZE", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$LUNITS", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$LUPREC", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$AUNITS", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$AUPREC", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$CLAYER", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(-2.5, "-2.5")]
    [InlineData(double.NaN, null)]
    [InlineData(double.PositiveInfinity, null)]
    public void Write_PreservesHiddenPointDisplayModeAndOnlyFiniteSize(double size, string? expectedSize)
    {
        var document = CreateDrawing([Entity(DwgEntityKind.Point, [1, 2, 3])],
            new DwgHeaderVariables { PdMode = 1, PdSize = size });

        using var stream = new MemoryStream();
        Assert.Equal(1, DwgDxfExporter.Write(document, stream).Written);
        string text = Encoding.UTF8.GetString(stream.ToArray());
        string header = text[..text.IndexOf("0\r\nENDSEC\r\n", StringComparison.Ordinal)];
        Assert.Contains("9\r\n$PDMODE\r\n70\r\n1\r\n", header, StringComparison.Ordinal);
        if (expectedSize is null)
        {
            Assert.DoesNotContain("$PDSIZE", header, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains($"9\r\n$PDSIZE\r\n40\r\n{expectedSize}\r\n", header, StringComparison.Ordinal);
        }

        var point = Assert.Single(Entities(text));
        Assert.Equal("POINT", point[0].Single());
        Assert.False(point.Contains(60)); // Visibility comes from the drawing's point style.
    }

    [Fact]
    public void Write_PublicEditingSettingsPreservesDisplayFormatsAndUnusedCurrentLayer()
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("drawing-edit-settings-ac1032.dwg"));
        var variables = Assert.IsType<DwgHeaderVariables>(document.HeaderVariables);
        Assert.Equal((4, 3, 3, 5), ((int)variables.LUnits, (int)variables.LUprec, (int)variables.AUnits, (int)variables.AUprec));
        Assert.Equal("Active_Čelik", Assert.Single(document.Layers, l => l.Handle == variables.Handles.CurrentLayer).Name);

        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);
        Assert.Equal(2, result.Written);
        Assert.Equal(0, result.Invalid);
        string text = Encoding.UTF8.GetString(stream.ToArray());
        string header = text[..text.IndexOf("0\r\nENDSEC\r\n", StringComparison.Ordinal)];
        Assert.Contains("9\r\n$INSUNITS\r\n70\r\n1\r\n", header, StringComparison.Ordinal);
        Assert.Contains("9\r\n$LUNITS\r\n70\r\n4\r\n", header, StringComparison.Ordinal);
        Assert.Contains("9\r\n$LUPREC\r\n70\r\n3\r\n", header, StringComparison.Ordinal);
        Assert.Contains("9\r\n$AUNITS\r\n70\r\n3\r\n", header, StringComparison.Ordinal);
        Assert.Contains("9\r\n$AUPREC\r\n70\r\n5\r\n", header, StringComparison.Ordinal);
        Assert.Contains("9\r\n$CLAYER\r\n8\r\nActive_Čelik\r\n", header, StringComparison.Ordinal);
        var entities = Entities(text).ToArray();
        Assert.All(entities, entity => Assert.Equal("Čelik", entity[8].Single()));
        var line = Assert.Single(entities, e => e[0].Single() == "LINE");
        Assert.Equal(("11.25", "-7.5", "3.125", "13.25", "-4.5", "7.125"),
            (line[10].Single(), line[20].Single(), line[30].Single(), line[11].Single(), line[21].Single(), line[31].Single()));
        var arc = Assert.Single(entities, e => e[0].Single() == "ARC");
        Assert.Equal(15, double.Parse(arc[50].Single(), CultureInfo.InvariantCulture), 10);
        Assert.Equal(70, double.Parse(arc[51].Single(), CultureInfo.InvariantCulture), 10);
    }

    [Theory]
    [InlineData(1, 0, 0, 0)]
    [InlineData(2, 8, 1, 8)]
    [InlineData(3, 4, 2, 2)]
    [InlineData(4, 5, 3, 6)]
    [InlineData(5, 6, 4, 7)]
    [InlineData(0, -1, -1, -1)]
    [InlineData(6, 9, 5, 9)]
    [InlineData(2, 9, 5, 0)]
    public void Write_OnlyEmitsValidDisplayFormatsAndPrecisions(int linear, int linearPrecision, int angular, int angularPrecision)
    {
        var document = CreateDrawing([], new DwgHeaderVariables
        {
            LUnits = (short)linear,
            LUprec = (short)linearPrecision,
            AUnits = (short)angular,
            AUprec = (short)angularPrecision,
        });
        using var stream = new MemoryStream();
        DwgDxfExporter.Write(document, stream);
        string text = Encoding.UTF8.GetString(stream.ToArray());

        Check("$LUNITS", linear, 1, 5);
        Check("$LUPREC", linearPrecision, 0, 8);
        Check("$AUNITS", angular, 0, 4);
        Check("$AUPREC", angularPrecision, 0, 8);

        void Check(string variable, int value, int minimum, int maximum)
        {
            if (value >= minimum && value <= maximum)
                Assert.Contains($"9\r\n{variable}\r\n70\r\n{value}\r\n", text, StringComparison.Ordinal);
            else
                Assert.DoesNotContain(variable, text, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("Current", false, false, false, true)]
    [InlineData("Current", false, true, true, true)]
    [InlineData("Current", true, false, false, false)]
    [InlineData("External|Layer", false, false, false, false)]
    [InlineData("0", false, false, false, false)]
    public void Write_CurrentLayerMustBeRepresentableAndThawed(string name, bool frozen, bool off, bool locked, bool expected)
    {
        var header = new DwgHeaderVariables { Handles = new DwgHeaderHandles { CurrentLayer = 42 } };
        var document = CreateDrawing([], header, [new DwgLayerInfo
        {
            Handle = 42, Name = name, IsFrozen = frozen, IsOff = off, IsLocked = locked,
        }]);
        using var stream = new MemoryStream();
        DwgDxfExporter.Write(document, stream);
        string text = Encoding.UTF8.GetString(stream.ToArray());
        if (expected)
            Assert.Contains($"9\r\n$CLAYER\r\n8\r\n{name}\r\n", text, StringComparison.Ordinal);
        else
            Assert.DoesNotContain("$CLAYER", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_UnresolvedOrAmbiguousCurrentLayerIsOmitted()
    {
        foreach (ulong handle in new ulong[] { 0, 42, 43 })
        {
            var document = CreateDrawing([], new DwgHeaderVariables
            {
                Handles = new DwgHeaderHandles { CurrentLayer = handle },
            },
            [
                new DwgLayerInfo { Handle = 11, Name = "Current" },
                new DwgLayerInfo { Handle = 43, Name = "current" },
            ]);
            using var stream = new MemoryStream();
            DwgDxfExporter.Write(document, stream);
            Assert.DoesNotContain("$CLAYER", Encoding.UTF8.GetString(stream.ToArray()), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Write_PublicModelInsertionBasePreservesAnchorWithoutMovingEntities()
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("model-insbase-ac1032.dwg"));
        Assert.Equal(new DwgPoint3D(11.25, -7.5, 3.125), document.HeaderVariables!.InsBase);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);
        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);
        string text = Encoding.UTF8.GetString(stream.ToArray());
        string header = text[..text.IndexOf("0\r\nENDSEC\r\n", StringComparison.Ordinal)];
        Assert.Contains("9\r\n$INSBASE\r\n10\r\n11.25\r\n20\r\n-7.5\r\n30\r\n3.125\r\n", header, StringComparison.Ordinal);
        Assert.Contains("9\r\n$INSUNITS\r\n70\r\n4\r\n", header, StringComparison.Ordinal);
        var line = Assert.Single(Entities(text));
        Assert.Equal("LINE", line[0].Single());
        Assert.Equal(("11.25", "-7.5", "3.125", "13.25", "-4.5", "7.125"),
            (line[10].Single(), line[20].Single(), line[30].Single(), line[11].Single(), line[21].Single(), line[31].Single()));
    }

    [Theory]
    [InlineData(0.0, 0.0, 0.0)]
    [InlineData(double.NaN, 1.0, 2.0)]
    [InlineData(1.0, double.PositiveInfinity, 2.0)]
    [InlineData(1.0, 2.0, double.NegativeInfinity)]
    public void Write_OmitsDefaultOrNonFiniteInsertionBaseWithoutMovingEntities(double x, double y, double z)
    {
        var document = CreateDrawing([Entity(DwgEntityKind.Line, [1, 2, 3, 4, 5, 6])],
            new DwgHeaderVariables { InsBase = new(x, y, z), PInsBase = new(7, 8, 9) });
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);
        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);
        string text = Encoding.UTF8.GetString(stream.ToArray());
        Assert.DoesNotContain("$INSBASE", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$PINSBASE", text, StringComparison.Ordinal);
        var line = Assert.Single(Entities(text));
        Assert.Equal(("1", "2", "3", "4", "5", "6"),
            (line[10].Single(), line[20].Single(), line[30].Single(), line[11].Single(), line[21].Single(), line[31].Single()));
    }

    [Fact]
    public void Cli_ExportsKnownPrimitivesAndRejectsInputAsTheOutput()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        string source = Path.Combine(directory, "sample.dxf");
        string path = Path.Combine(directory, "output.dxf");
        try
        {
            string fixture = TestFiles.PublicDrawing("primitives-ac1032.dwg");
            File.Copy(fixture, source);
            using var output = new StringWriter();
            using var error = new StringWriter();
            Assert.Equal(DwgExitCodes.Usage, Program.Run(["dxf", source, source], output, error));
            Assert.Equal(File.ReadAllBytes(fixture), File.ReadAllBytes(source));

            File.Copy(source, path);
            Assert.Equal(DwgExitCodes.Ok, Program.Run(["dxf", source, path], output, error));
            Assert.Equal(File.ReadAllBytes(fixture), File.ReadAllBytes(source));
            Assert.Contains("DXF (model-space primitives)", output.ToString(), StringComparison.Ordinal);
            string[] kinds = Entities(File.ReadAllText(path)).Select(g => g[0].Single()).ToArray();
            Assert.Contains("LINE", kinds);
            Assert.Contains("CIRCLE", kinds);
            Assert.Contains("ARC", kinds);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cli_RejectsVerbatimAliasOfInputWithoutChangingSource(bool aliasAsInput)
    {
        if (!OperatingSystem.IsWindows()) return;

        var directory = Directory.CreateTempSubdirectory();
        try
        {
            string source = Path.Combine(directory.FullName, "source.dxf");
            string alias = @"\\?\" + source;
            byte[] original = File.ReadAllBytes(TestFiles.PublicDrawing("primitives-ac1032.dwg"));
            File.WriteAllBytes(source, original);

            using var output = new StringWriter();
            using var error = new StringWriter();
            int exitCode = Program.Run(["dxf", aliasAsInput ? alias : source, aliasAsInput ? source : alias], output, error);

            Assert.Equal(original, File.ReadAllBytes(source));
            Assert.Equal(DwgExitCodes.Usage, exitCode);
            Assert.Contains("must differ from the input file", error.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cli_PreservesInputStreamWhenDestinationIsItsContainingFile(bool verbatimDestination)
    {
        if (!OperatingSystem.IsWindows()) return;
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            string container = Path.Combine(directory.FullName, "drawing.dxf");
            var drive = new DriveInfo(Path.GetPathRoot(container)!);
            if (drive.DriveFormat != "NTFS") return;

            const string hostContents = "original file";
            File.WriteAllText(container, hostContents);
            string source = container + ":drawing.dwg";
            byte[] original = File.ReadAllBytes(TestFiles.PublicDrawing("primitives-ac1032.dwg"));
            File.WriteAllBytes(source, original);

            using var output = new StringWriter();
            using var error = new StringWriter();
            string other = Path.Combine(directory.FullName, "separate.dxf");
            Assert.Equal(DwgExitCodes.Ok, Program.Run(["dxf", source, other], output, error));
            Assert.Equal(original, File.ReadAllBytes(source));

            string destination = verbatimDestination ? @"\\?\" + container : container;
            int exitCode = Program.Run(["dxf", source, destination], output, error);
            Assert.Equal(DwgExitCodes.Usage, exitCode);
            Assert.Contains("must differ from the input file", error.ToString(), StringComparison.Ordinal);
            Assert.Equal(original, File.ReadAllBytes(source));
            Assert.Equal(hostContents, File.ReadAllText(container));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Write_Polyline3dPreservesWorldVerticesAndSubentityHandles(int closed)
    {
        double[] coordinates = [2.5, -3, 8, 3, 9, -2, -4, 0, 11];
        var document = CreateDrawing([
            Polyline3d([closed, ..coordinates]),
            Entity(DwgEntityKind.Line, [1, 2, 3, 4, 5, 6]),
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);
        Assert.Equal(2, result.Written);
        Assert.Equal(0, result.Invalid);
        Assert.Empty(result.UnsupportedByKind);

        string text = Encoding.UTF8.GetString(stream.ToArray());
        var records = Entities(text);
        Assert.Equal(["POLYLINE", "VERTEX", "VERTEX", "VERTEX", "SEQEND", "LINE"],
            records.Select(r => r[0].Single()));
        var parent = records[0];
        Assert.Equal("AcDb3dPolyline", parent[100].Last());
        Assert.Equal((8 | closed).ToString(CultureInfo.InvariantCulture), parent[70].Single());
        Assert.Equal("Terrain", parent[8].Single());
        Assert.Equal("3", parent[62].Single());
        Assert.Equal("1", parent[60].Single());
        string parentId = parent[5].Single();
        for (int i = 1; i <= 4; i++)
        {
            Assert.Equal(parentId, records[i][330].Single());
            Assert.Equal("Terrain", records[i][8].Single());
        }

        var vertices = records.Skip(1).Take(3);
        Assert.All(vertices, vertex =>
        {
            Assert.Equal("32", vertex[70].Single());
            Assert.Equal("AcDb3dPolylineVertex", vertex[100].Last());
        });
        Assert.Equal(coordinates, vertices.SelectMany(r => PolylineDxfCoordinateCodes
            .Select(code => double.Parse(r[code].Single(), CultureInfo.InvariantCulture))));

        ulong[] handles = records.Select(r => ulong.Parse(r[5].Single(), NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToArray();
        Assert.Equal(handles.Length, handles.Distinct().Count());
        string[] lines = text.Split("\r\n");
        int seed = Array.IndexOf(lines, "$HANDSEED");
        Assert.True(ulong.Parse(lines[seed + 2], NumberStyles.HexNumber, CultureInfo.InvariantCulture) > handles.Max());
    }

    [Fact]
    public void Write_RejectsIncompleteAndNonfinitePolyline3dWithoutStrayRecords()
    {
        var document = CreateDrawing([
            Polyline3d([1]),
            Polyline3d([0, 1, 2, 3, 4, 5, 6, 7]),
            Polyline3d([2, 1, 2, 3, 4, 5, 6]),
            Polyline3d([0, 1, 2, 3, 4, 5, double.NaN]),
            Entity(DwgEntityKind.Line, [1, 2, 3, 4, 5, 6]),
        ]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.Write(document, stream);
        Assert.Equal(1, result.Written);
        Assert.Equal(4, result.Invalid);
        Assert.Empty(result.UnsupportedByKind);
        Assert.Equal("LINE", Assert.Single(Entities(Encoding.UTF8.GetString(stream.ToArray())))[0].Single());
    }

    [Fact]
    public void Write_PublicPlainMTextPreservesWorldPlacementLayoutAndUnicode()
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("mtext-dxf-subset-ac1032.dwg"));
        using var output = new MemoryStream();
        var result = DwgDxfExporter.Write(document, output);
        Assert.Equal(6, result.Written); // Five paragraphs and one line; rich text remains unsupported.
        Assert.Equal(0, result.Invalid);
        Assert.Equal(1, result.UnsupportedByKind[DwgEntityKind.MText]);
        string text = Encoding.UTF8.GetString(output.ToArray());
        var labels = Entities(text).Where(e => e[0].Single() == "MTEXT").ToArray();
        Assert.Equal(5, labels.Length);
        Assert.Contains("0\r\nSTYLE\r\n", text, StringComparison.Ordinal);
        Assert.Equal("Привет мир\\PВторая строка", labels[0][1].Single());
        Assert.Equal("TILTED\\P\\PSECOND", labels[1][1].Single());
        Assert.Equal("MIRRORED", labels[2][1].Single());
        Assert.Equal("EDGE", labels[3][1].Single());
        Assert.Equal(new string('X', 250), labels[4][3].Single());
        Assert.Equal("", labels[4][1].Single());
        var expected = new (double[] Insert, double[] Direction, double[] Normal, double Height, double Width, int Attachment, double Spacing)[]
        {
            ([1, 20, 3], [.6, .8, 0], [0, 0, 1], 2, 42, 5, .75),
            ([51, 20, 3], [0, .8, -.6], [0, .6, .8], 2.5, 27, 9, 1.25),
            ([101, 20, 3], [1, 0, 0], [0, 0, -1], 3, 0, 3, 2),
            ([151, 20, 3], [0, 0, 1], [0, 1, 0], 3.5, 21, 7, 1),
            ([251, 20, 3], [1, 0, 0], [0, 0, 1], 4.5, 0, 1, 1),
        };
        for (int i = 0; i < labels.Length; i++)
        {
            var label = labels[i];
            var e = expected[i];
            for (int j = 0; j < 3; j++)
            {
                Assert.Equal(e.Insert[j], Number(10 + 10 * j), 12);
                Assert.Equal(e.Direction[j], Number(11 + 10 * j), 12);
                Assert.Equal(e.Normal[j], label.Contains(210 + 10 * j) ? Number(210 + 10 * j) : j == 2 ? 1 : 0, 12);
            }
            Assert.Equal(e.Height, Number(40));
            Assert.Equal(e.Width, Number(41));
            Assert.Equal(e.Attachment, Number(71));
            Assert.Equal(1, Number(72));
            Assert.Equal(2, Number(73));
            Assert.Equal(e.Spacing, Number(44));
            Assert.Equal("Standard", label[7].Single());
            double Number(int group) => double.Parse(label[group].Single(), CultureInfo.InvariantCulture);
        }
    }

    [Theory]
    [InlineData("mtext-layout-ac1032.dwg", 4, 0)]
    [InlineData("mtext-exact-spacing-ac1032.dwg", 3, 0)]
    [InlineData("mtext-plane-ac1032.dwg", 0, 3)] // Undocumented spacing style 0 must not be guessed.
    public void Write_PublicMTextLayoutPreservesSupportedRecords(string file, int expected, int unsupported)
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing(file));
        using var output = new MemoryStream();
        var result = DwgDxfExporter.Write(document, output);
        Assert.Equal(0, result.Invalid);
        Assert.Equal(unsupported, result.UnsupportedByKind.GetValueOrDefault(DwgEntityKind.MText));
        var source = document.Entities.Where(e => e.Kind == DwgEntityKind.MText && e.IsModelSpace
            && e.MTextLayout is { LineSpacingStyle: 1 or 2 }).ToArray();
        Assert.Equal(expected, source.Length);
        var labels = Entities(Encoding.UTF8.GetString(output.ToArray())).Where(e => e[0].Single() == "MTEXT").ToArray();
        Assert.Equal(expected, labels.Length);
        for (int i = 0; i < labels.Length; i++)
        {
            Assert.Equal(source[i].Text, labels[i][1].Single());
            var layout = source[i].MTextLayout!.Value;
            Assert.Equal(layout.DrawingDirection, uint.Parse(labels[i][72].Single(), CultureInfo.InvariantCulture));
            Assert.Equal(layout.LineSpacingStyle, uint.Parse(labels[i][73].Single(), CultureInfo.InvariantCulture));
            Assert.Equal(layout.LineSpacingFactor, double.Parse(labels[i][44].Single(), CultureInfo.InvariantCulture));
        }
    }

    [Theory]
    [InlineData("bad\\H2x;format")]
    [InlineData(@"\\H\H2x;format")]
    [InlineData(@"\{raw}")]
    [InlineData(@"column\Xnext")]
    [InlineData("bad\nline")]
    [InlineData("bad\u2028line")]
    [InlineData("bad^I")]
    [InlineData(@"\Kstrike\k")]
    [InlineData(@"\Lunder\l\H2x;size")]
    [InlineData(@"{\Lgroup\l}")]
    [InlineData(@"\O%<field>%\o")]
    [InlineData("{bad}")]
    [InlineData("bad%%d")]
    [InlineData("%<field>%")]
    [InlineData("bad\\U+0041")]
    [InlineData("bad\\")]
    public void Write_UnsupportedMTextTokensAreNotRewritten(string text)
    {
        using var output = new MemoryStream();
        var result = DwgDxfExporter.Write(CreateDrawing([PlainMText(text)]), output);
        Assert.Equal(0, result.Written);
        Assert.Equal(0, result.Invalid);
        Assert.Equal(1, result.UnsupportedByKind[DwgEntityKind.MText]);
    }

    [Theory]
    [InlineData(@"C:\\work\\model")]
    [InlineData(@"\{Кириллица\}")]
    [InlineData(@"A\~B")]
    [InlineData(@"\\P\Pnext")]
    [InlineData(@"\\H2x;word")]
    [InlineData(@"end\\")]
    public void Write_MTextKeepsLiteralEscapesWithoutReinterpretingThem(string text)
    {
        using var output = new MemoryStream();
        var result = DwgDxfExporter.Write(CreateDrawing([PlainMText(text)]), output);
        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);
        Assert.Equal(0, result.UnsupportedByKind.GetValueOrDefault(DwgEntityKind.MText));
        Assert.Equal(text, Assert.Single(Entities(Encoding.UTF8.GetString(output.ToArray())))[1].Single());
    }

    [Theory]
    [InlineData(@"Before \LU\l after")]
    [InlineData(@"Before \OO\o after")]
    [InlineData(@"\Lunder \Oboth\l over\o plain")]
    [InlineData(@"\Lfirst\Psecond\l")]
    [InlineData(@"Before \Lto end")]
    [InlineData(@"\{literal \\L\} \OКириллица\o")]
    public void Write_MTextPreservesR2007LineDecorations(string text)
    {
        using var output = new MemoryStream();
        var result = DwgDxfExporter.Write(CreateDrawing([PlainMText(text)]), output);
        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);
        Assert.Equal(0, result.UnsupportedByKind.GetValueOrDefault(DwgEntityKind.MText));
        Assert.Equal(text, Assert.Single(Entities(Encoding.UTF8.GetString(output.ToArray())))[1].Single());
    }

    [Theory]
    [InlineData(@"\C0;block \C256;layer \C1;red \C255;white")]
    [InlineData(@"Before \C007;white \C42;next")]
    [InlineData(@"\L\C3;green\l\P\O\C5;blue\o")]
    [InlineData(@"\{literal \\C257;\} \C2;Кириллица")]
    [InlineData(@"\C1;\C2;yellow")]
    public void Write_MTextPreservesIndexedColourCommands(string text)
    {
        using var output = new MemoryStream();
        var result = DwgDxfExporter.Write(CreateDrawing([PlainMText(text)]), output);
        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);
        Assert.Equal(0, result.UnsupportedByKind.GetValueOrDefault(DwgEntityKind.MText));
        Assert.Equal(text, Assert.Single(Entities(Encoding.UTF8.GetString(output.ToArray())))[1].Single());
    }

    [Theory]
    [InlineData(@"\c0;black \c16777215;white")]
    [InlineData(@"\c255;red \c65280;green \c16711680;blue")]
    [InlineData(@"\c5649426;mixed \C2;yellow \c00000255;red")]
    [InlineData(@"\L\c255;red\l\P\O\c16711680;blue\o")]
    [InlineData(@"\{literal \\c16777216;\} \c65280;Кириллица")]
    [InlineData(@"\c255;\c65280;green")]
    public void Write_MTextPreservesTrueColourCommands(string text)
    {
        using var output = new MemoryStream();
        var result = DwgDxfExporter.Write(CreateDrawing([PlainMText(text)]), output);
        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);
        Assert.Equal(0, result.UnsupportedByKind.GetValueOrDefault(DwgEntityKind.MText));
        Assert.Equal(text, Assert.Single(Entities(Encoding.UTF8.GetString(output.ToArray())))[1].Single());
    }

    [Theory]
    [InlineData(@"\C257;bad")]
    [InlineData(@"\C1missing")]
    [InlineData(@"\C;bad")]
    [InlineData(@"\C-1;bad")]
    [InlineData(@"\C+1;bad")]
    [InlineData(@"\C0001;bad")]
    [InlineData(@"\C1x;bad")]
    [InlineData(@"\C１;bad")]
    [InlineData(@"\c16777216;bad")]
    [InlineData(@"\c255missing")]
    [InlineData(@"\c;bad")]
    [InlineData(@"\c-1;bad")]
    [InlineData(@"\c+1;bad")]
    [InlineData(@"\c000000001;bad")]
    [InlineData(@"\c255x;bad")]
    [InlineData(@"\c１;bad")]
    [InlineData(@"\c")]
    [InlineData(@"\c255")]
    [InlineData(@"{\c255;red}")]
    [InlineData(@"\c255;red\H2x;size")]
    [InlineData(@"{\C1;red}")]
    [InlineData(@"\C1;red\H2x;size")]
    [InlineData(@"\C")]
    [InlineData(@"\C1")]
    public void Write_MTextRejectsOtherAndIncompleteColourCommands(string text)
    {
        using var output = new MemoryStream();
        var result = DwgDxfExporter.Write(CreateDrawing([PlainMText(new string('A', 600) + @"\C256;ok" + text)]), output);
        Assert.Equal(0, result.Written);
        Assert.Equal(0, result.Invalid);
        Assert.Equal(1, result.UnsupportedByKind[DwgEntityKind.MText]);
    }

    [Fact]
    public void Write_PublicMTextIndexedColoursPreserveTokensAcrossChunksAndObjectLengthBoundaries()
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("mtext-indexed-colours-ac1032.dwg"));
        string[] expected = [
            @"\C0;block \C256;layer \C1;red \C255;white", @"Before \C007;white \C42;next",
            @"\L\C3;green\l\P\O\C5;blue\o", @"\{literal \\C257;\} \C2;Кириллица", @"\C1;\C2;yellow",
            new string('A', 249) + @"\C4;cyan", @"\C2;" + new string('Б', 244) + @"\C255;🙂",
            @"\C1;" + new string('A', 2043), @"\C2;" + new string('Б', 2042) + "🙂",
            @"\C255;" + new string('Ж', 2046) + "🙂" + @"\C0;end", "plain",
        ];
        var source = document.Entities.Where(e => e.Kind == DwgEntityKind.MText).ToArray();
        Assert.Equal(22, source.Length);
        Assert.Equal(expected, source.Take(expected.Length).Select(e => e.Text));
        using var output = new MemoryStream();
        var result = DwgDxfExporter.Write(document, output);
        Assert.Equal(13, result.Written);
        Assert.Equal(0, result.Invalid);
        Assert.Equal(10, result.UnsupportedByKind[DwgEntityKind.MText]);
        var entities = Entities(Encoding.UTF8.GetString(output.ToArray()));
        Assert.Single(entities, e => e[0].Single() == "LINE");
        var labels = entities.Where(e => e[0].Single() == "MTEXT").ToArray();
        Assert.Equal(expected.Length + 1, labels.Length);
        Assert.Equal(@"\c255;rgb", labels[^1][1].Single());
        Assert.Equal(1800, double.Parse(labels[^1][10].Single(), CultureInfo.InvariantCulture));
        for (int i = 0; i < expected.Length; i++)
        {
            var label = labels[i];
            Assert.All(label[3], chunk => Assert.Equal(250, chunk.EnumerateRunes().Count()));
            Assert.InRange(label[1].Single().EnumerateRunes().Count(), 0, 249);
            Assert.Equal(expected[i], string.Concat(label[3]) + label[1].Single());
            Assert.Equal(expected[i].EnumerateRunes().Count() / 250, label[3].Count());
            Assert.Equal(i * 100, double.Parse(label[10].Single(), CultureInfo.InvariantCulture));
            Assert.Equal(10, double.Parse(label[20].Single(), CultureInfo.InvariantCulture));
            Assert.Equal(2, double.Parse(label[40].Single(), CultureInfo.InvariantCulture));
            Assert.Equal(35, double.Parse(label[41].Single(), CultureInfo.InvariantCulture));
            Assert.Equal("2", label[73].Single());
            Assert.Equal("1", label[44].Single());
        }
    }

    [Fact]
    public void Write_PublicMTextDecorationsPreserveTextAcrossChunksAndObjectLengthBoundaries()
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("mtext-decorations-ac1032.dwg"));
        string[] expected = [
            @"Before \LU\l after", @"Before \OO\o after", @"\Lunder \Oboth\l over\o plain",
            @"\Lfirst\Psecond\l", @"Before \Lto end", @"\{literal \\L\} \OКириллица\o",
            new string('A', 249) + @"\LB\l", @"\O" + new string('Б', 247) + @"\o🙂",
            @"\L" + new string('A', 2043) + @"\l", @"\O" + new string('Б', 2042) + "🙂" + @"\o",
            @"\L" + new string('Ж', 2046) + "🙂" + @"\l", "plain",
        ];
        var source = document.Entities.Where(e => e.Kind == DwgEntityKind.MText).ToArray();
        Assert.Equal(18, source.Length);
        Assert.Equal(expected, source.Take(expected.Length).Select(e => e.Text));
        using var output = new MemoryStream();
        var result = DwgDxfExporter.Write(document, output);
        Assert.Equal(13, result.Written);
        Assert.Equal(0, result.Invalid);
        Assert.Equal(6, result.UnsupportedByKind[DwgEntityKind.MText]);
        var entities = Entities(Encoding.UTF8.GetString(output.ToArray()));
        Assert.Single(entities, e => e[0].Single() == "LINE");
        var labels = entities.Where(e => e[0].Single() == "MTEXT").ToArray();
        Assert.Equal(expected.Length, labels.Length);
        for (int i = 0; i < labels.Length; i++)
        {
            var label = labels[i];
            Assert.All(label[3], chunk => Assert.Equal(250, chunk.EnumerateRunes().Count()));
            Assert.InRange(label[1].Single().EnumerateRunes().Count(), 0, 249);
            Assert.Equal(expected[i], string.Concat(label[3]) + label[1].Single());
            Assert.Equal(expected[i].EnumerateRunes().Count() / 250, label[3].Count());
            Assert.Equal(i * 100, double.Parse(label[10].Single(), CultureInfo.InvariantCulture));
            Assert.Equal(10, double.Parse(label[20].Single(), CultureInfo.InvariantCulture));
            Assert.Equal(2, double.Parse(label[40].Single(), CultureInfo.InvariantCulture));
            Assert.Equal(35, double.Parse(label[41].Single(), CultureInfo.InvariantCulture));
            Assert.Equal("2", label[73].Single());
            Assert.Equal("1", label[44].Single());
        }
    }

    [Fact]
    public void Write_PublicMTextLiteralEscapesPreserveTextAndRejectOtherCommands()
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("mtext-literal-escapes-ac1032.dwg"));
        string[] expected = [
            @"C:\\work\\model", @"\{Кириллица\}", @"A\~B", @"\\P\Pnext",
            new string('A', 249) + @"\{B\}", new string('Б', 249) + @"\\P",
            new string('Я', 249) + @"\~🙂", new string('Ж', 2046) + @"\\" + "🙂",
            @"end\\", "plain",
        ];
        var source = document.Entities.Where(e => e.Kind == DwgEntityKind.MText).ToArray();
        Assert.Equal(16, source.Length);
        Assert.Equal(expected, source.Take(expected.Length).Select(e => e.Text));
        using var output = new MemoryStream();
        var result = DwgDxfExporter.Write(document, output);
        Assert.Equal(11, result.Written);
        Assert.Equal(0, result.Invalid);
        Assert.Equal(6, result.UnsupportedByKind[DwgEntityKind.MText]);
        var entities = Entities(Encoding.UTF8.GetString(output.ToArray()));
        Assert.Single(entities, e => e[0].Single() == "LINE");
        var labels = entities.Where(e => e[0].Single() == "MTEXT").ToArray();
        Assert.Equal(expected.Length, labels.Length);
        for (int i = 0; i < labels.Length; i++)
        {
            var label = labels[i];
            Assert.All(label[3], chunk => Assert.Equal(250, chunk.EnumerateRunes().Count()));
            Assert.InRange(label[1].Single().EnumerateRunes().Count(), 0, 249);
            Assert.Equal(expected[i], string.Concat(label[3]) + label[1].Single());
            Assert.Equal(expected[i].EnumerateRunes().Count() / 250, label[3].Count());
            Assert.Equal(i * 100, double.Parse(label[10].Single(), CultureInfo.InvariantCulture));
            Assert.Equal(10, double.Parse(label[20].Single(), CultureInfo.InvariantCulture));
            Assert.Equal(2, double.Parse(label[40].Single(), CultureInfo.InvariantCulture));
            Assert.Equal(35, double.Parse(label[41].Single(), CultureInfo.InvariantCulture));
            Assert.Equal("2", label[73].Single());
            Assert.Equal("1", label[44].Single());
        }
    }

    [Fact]
    public void Write_MTextKeepsShortUtf8BoundaryAndSupplementaryCharacters()
    {
        string text = new string('Я', 122) + "🙂A"; // 244 + 4 + 1 bytes.
        using var output = new MemoryStream();
        var result = DwgDxfExporter.Write(CreateDrawing([PlainMText(text)]), output);
        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Invalid);
        Assert.Equal(text, Assert.Single(Entities(Encoding.UTF8.GetString(output.ToArray())))[1].Single());
    }

    [Fact]
    public void Write_PublicLongMTextPreservesUnicodeAndChunkOrder()
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing("mtext-long-ac1032.dwg"));
        using var output = new MemoryStream();
        var result = DwgDxfExporter.Write(document, output);
        Assert.Equal(10, result.Written);
        Assert.Equal(0, result.Invalid);
        Assert.Equal(0, result.UnsupportedByKind.GetValueOrDefault(DwgEntityKind.MText));
        var entities = Entities(Encoding.UTF8.GetString(output.ToArray()));
        Assert.Single(entities, e => e[0].Single() == "LINE");
        var labels = entities.Where(e => e[0].Single() == "MTEXT").ToArray();
        string[] expected = [
            new string('A', 249), new string('B', 250), new string('C', 251), new string('D', 500),
            new string('E', 249) + "\\P" + new string('F', 249), new string('Я', 250), new string('Ю', 251),
            new string('Ж', 249) + "🙂" + "ZZZZZ", string.Concat(Enumerable.Repeat("🙂", 250)),
        ];
        Assert.Equal(expected.Length, labels.Length);
        for (int i = 0; i < labels.Length; i++)
        {
            var label = labels[i];
            Assert.All(label[3], chunk => Assert.Equal(250, chunk.EnumerateRunes().Count()));
            Assert.InRange(label[1].Single().EnumerateRunes().Count(), 0, 249);
            Assert.Equal(expected[i], string.Concat(label[3]) + label[1].Single());
            Assert.Equal(expected[i].EnumerateRunes().Count() / 250, label[3].Count());
            Assert.Equal(i * 100, double.Parse(label[10].Single(), CultureInfo.InvariantCulture));
            Assert.Equal(10, double.Parse(label[20].Single(), CultureInfo.InvariantCulture));
            Assert.Equal(2, double.Parse(label[40].Single(), CultureInfo.InvariantCulture));
            Assert.Equal(35, double.Parse(label[41].Single(), CultureInfo.InvariantCulture));
            Assert.Equal("2", label[73].Single());
            Assert.Equal("1", label[44].Single());
        }
    }

    [Fact]
    public void Write_LongMTextValidatesWholeStringBeforeEmittingChunks()
    {
        string prefix = new string('A', 249);
        var labels = new[]
        {
            PlainMText(prefix + "%%d"),
            PlainMText(prefix + "%<field>%"),
            PlainMText(prefix + "\\H2x;word"),
            PlainMText(prefix + "\ud800"),
            PlainMText(prefix + "\n"),
            PlainMText(new string('B', 500), geometry: [double.MaxValue, 0, 0, 2, 0, 2, 1]),
        };
        using var output = new MemoryStream();
        var result = DwgDxfExporter.Write(CreateDrawing(labels), output);
        Assert.Equal(0, result.Written);
        Assert.Equal(5, result.UnsupportedByKind[DwgEntityKind.MText]);
        Assert.Equal(1, result.Invalid);
        Assert.Empty(Entities(Encoding.UTF8.GetString(output.ToArray())));
    }

    [Fact]
    public void Write_MTextRejectsInvalidGeometryAndLayout()
    {
        var labels = new[]
        {
            PlainMText("A", baseline: new DwgPoint3D(0, 0, 0)),
            PlainMText("A", baseline: new DwgPoint3D(0, 0, 1)),
            PlainMText("A", normal: new DwgPoint3D(double.NaN, 0, 1)),
            PlainMText("A", layout: new(1, 2, 4.01)),
            PlainMText("A", layout: new(1, 2, double.NaN)),
            PlainMText("A", layout: new(0, 2, 1)),
            PlainMText("A", geometry: [0, 0, 0, 2, 0, 2, 2.5]),
            PlainMText("A", geometry: [0, 0, 0, -2, 0, 2, 1]),
            PlainMText("A", geometry: [0, 0, 0, 2, 0, -2, 1]),
            PlainMText("A", geometry: [double.MaxValue, 0, 0, 2, 0, 2, 1]),
            PlainMText(new string('Я', 250) + "\\H2x;word"),
        };
        using var output = new MemoryStream();
        var result = DwgDxfExporter.Write(CreateDrawing(labels), output);
        Assert.Equal(0, result.Written);
        Assert.Equal(9, result.Invalid);
        Assert.Equal(2, result.UnsupportedByKind[DwgEntityKind.MText]);
        Assert.Empty(Entities(Encoding.UTF8.GetString(output.ToArray())));
    }

    private static DwgEntity PlainMText(string text, DwgPoint3D? baseline = null, DwgPoint3D? normal = null,
        DwgMTextLayout? layout = null, double[]? geometry = null) => new()
        {
            Handle = 0x90,
            TypeCode = 0x2C,
            TypeName = "MTEXT",
            Kind = DwgEntityKind.MText,
            IsModelSpace = true,
            Geometry = geometry ?? [0, 0, 0, 2, 0, 2, 1],
            Text = text,
            MTextLayout = layout ?? new(1, 2, 1),
            MTextXAxis = baseline,
            MTextExtrusion = normal,
            ColorIndex = 256,
        };

    private static DwgEntity Polyline3d(double[] geometry) => new()
    {
        Handle = 0x90, TypeCode = 0x10, TypeName = "POLYLINE_3D", Kind = DwgEntityKind.Polyline3d,
        IsInvisible = true, ColorIndex = 3, LayerName = "Terrain", Geometry = geometry,
    };

    private static List<ILookup<int, string>> Entities(string text) => Records(text, "ENTITIES");

    private static List<ILookup<int, string>> Records(string text, string section)
    {
        string[] lines = text.Split("\r\n");
        int start = 0;
        while (start < lines.Length - 3 && (lines[start] != "0" || lines[start + 1] != "SECTION"
            || lines[start + 2] != "2" || lines[start + 3] != section))
        {
            start += 2;
        }

        Assert.True(start < lines.Length - 3, $"Missing DXF section: {section}");
        start += 4;
        var result = new List<ILookup<int, string>>();
        while (lines[start + 1] != "ENDSEC")
        {
            int end = start + 2;
            while (lines[end] != "0")
            {
                end += 2;
            }

            result.Add(Enumerable.Range(0, (end - start) / 2)
                .Select(i => (Code: int.Parse(lines[start + 2 * i], CultureInfo.InvariantCulture), Value: lines[start + 2 * i + 1]))
                .ToLookup(pair => pair.Code, pair => pair.Value));
            start = end;
        }

        return result;
    }

    private static DwgDocument CreateDrawing(DwgEntity[] entities, DwgHeaderVariables? header = null, DwgLayerInfo[]? layers = null) =>
        new("synthetic.dwg", new DwgFileHeader
        {
            Version = new DwgVersionInfo { Magic = "AC1032", Release = "R2018", Year = 2018, Family = DwgContainerFamily.R2004Family },
            MaintenanceVersion = 0,
            PreviewOffset = 0,
            Codepage = 30,
        }, entities, headerVariables: header, layers: layers);

    private static DwgEntity Entity(DwgEntityKind kind, double[] geometry, string? layer = null,
        DwgPoint3D? normal = null, uint? rgb = null, bool modelSpace = true, bool invisible = false, byte faceInvisibleEdges = 0,
        DwgLwPolylineAppearance? polylineAppearance = null) =>
        new()
        {
            Handle = 0x2A, TypeCode = kind == DwgEntityKind.Polyline ? (ushort)0x4D : (ushort)0,
            TypeName = kind == DwgEntityKind.Polyline ? "LWPOLYLINE" : kind.ToString().ToUpperInvariant(), Kind = kind,
            Geometry = geometry, LayerName = layer, CircularExtrusion = normal, PolylineExtrusion = normal,
            FaceInvisibleEdges = faceInvisibleEdges, IsModelSpace = modelSpace, IsInvisible = invisible, TrueColorRgb = rgb, ColorIndex = 256,
            LwPolylineAppearance = polylineAppearance,
        };
}
