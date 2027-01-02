using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DwgIO.Dxf;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

/// <summary>
/// Exports drawings with <see cref="DwgDxfExporter.WriteDrawing(DwgDocument, Stream)"/>, reads the files back with <see cref="DxfReader"/> and
/// compares them with the decoded drawing. Numbers match when they differ by at most <see cref="Tolerance"/>, relative
/// above 1 and absolute below; angles are compared after removing whole turns.
/// </summary>
public class DxfRoundTripTests
{
    /// <summary>The file holds every digit; only angle units and the length of directions are converted.</summary>
    private const double Tolerance = 1e-9;

    public static TheoryData<string> PublicDrawings => DxfDrawingExportTests.PublicDrawings;

    [Theory]
    [MemberData(nameof(PublicDrawings))]
    public void PublicDrawing_ReadsBackAsDecoded(string file) => Compare(DwgDocument.Open(TestFiles.PublicDrawing(file)));

    [Fact]
    public void PrivateDrawings_ReadBackAsDecoded()
    {
        if (Environment.GetEnvironmentVariable(TestFiles.EnvironmentVariable) is not { Length: > 0 } root || !Directory.Exists(root))
            return; // additional drawings only; the public ones above always run

        var failures = new List<string>();
        foreach (string file in Directory.EnumerateFiles(root, "*.dwg", SearchOption.AllDirectories))
        {
            DwgDocument document;
            try
            {
                document = DwgDocument.Open(file);
            }
            catch (DwgException)
            {
                continue; // a release or file that the reader refuses has nothing to export
            }

            try
            {
                Compare(document);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                failures.Add($"{Path.GetFileName(file)}: {exception.Message}");
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HeaderWithUnrepresentableDefaults_ReadsBackWithValidNeighbours(bool fallback)
    {
        Compare(DxfDrawingExportTests.Drawing([], header: new DwgHeaderVariables
        {
            LUnits = 0, LUprec = 9, AUnits = 5, AUprec = 8, Measurement = 2,
            CeColorIndex = fallback ? (short)256 : (short)257,
            CeLWeight = fallback ? (short)-3 : (short)24,
            CeColorDecoded = !fallback, CeLWeightDecoded = !fallback,
            DecodedVariables = new Dictionary<string, object>
            {
                ["$UNITMODE"] = (short)2, ["$SPLINETYPE"] = (short)7, ["$SPLINESEGS"] = (short)0,
                ["$SURFTYPE"] = (short)0, ["$SURFU"] = (short)-1, ["$SURFV"] = (short)200,
                ["$SURFTAB1"] = (short)1, ["$SURFTAB2"] = (short)32767,
                ["$CHAMFERD"] = -0.25, ["$DIMJOGANG"] = 0.0,
            },
        }));
    }

    [Fact]
    public void TrueColourDoesNotRequireAnIndexedFallbackInHeader() =>
        Compare(DxfDrawingExportTests.Drawing([], header: new DwgHeaderVariables
        {
            LUnits = 2, CeTrueColorRgb = 0x123456, CeColorIndex = 7, CeLWeight = 25,
        }));

    [Fact]
    public void ComparisonRejectsWritingAnIndexedFallbackForTrueColour()
    {
        var source = DxfDrawingExportTests.Drawing([], header: new DwgHeaderVariables
        {
            LUnits = 2, CeTrueColorRgb = 0x123456, CeColorIndex = 7,
        });
        var indexed = DxfDrawingExportTests.Drawing([], header: new DwgHeaderVariables { LUnits = 2, CeColorIndex = 7 });
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.WriteDrawing(indexed, stream);
        stream.Position = 0;
        var dxf = DxfReader.Read(stream);
        new RoundTrip(indexed, result, dxf).Compare();
        var error = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => new RoundTrip(source, result, dxf).Compare());
        Assert.Contains("$CECOLOR", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("$DIMJOGANG")]
    [InlineData("$CHAMFERD")]
    [InlineData("$ANGBASE")]
    [InlineData("$PLINEWID")]
    [InlineData("$SKETCHINC")]
    [InlineData("$LUNITS")]
    [InlineData("$AUPREC")]
    [InlineData("$MEASUREMENT")]
    [InlineData("$CECOLOR")]
    [InlineData("$CELWEIGHT")]
    [InlineData("$SURFU")]
    [InlineData("$SURFTAB1")]
    [InlineData("$SPLINESEGS")]
    [InlineData("$CEPSNTYPE")]
    [InlineData("$EXTMIN")]
    [InlineData("$LIMMIN")]
    public void ComparisonRejectsLossOfValidHeaderVariable(string name)
    {
        var document = DxfDrawingExportTests.Drawing([], header: new DwgHeaderVariables
        {
            LUnits = 5, AUprec = 8, Measurement = 0, CeColorIndex = 256, CeLWeight = -3,
            PlineWid = 0, SketchInc = 0.125, ChamferB = -1,
            ExtMin = new(-10, -20, 5), LimMin = new(-5, -4),
            DecodedVariables = new Dictionary<string, object>
            {
                ["$DIMJOGANG"] = Math.PI / 2, ["$CHAMFERD"] = -0.25, ["$ANGBASE"] = 0.25, ["$SURFU"] = (short)0,
                ["$SURFTAB1"] = (short)32766, ["$SPLINESEGS"] = (short)-8, ["$CEPSNTYPE"] = (short)2,
            },
        });
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.WriteDrawing(document, stream);
        stream.Position = 0;
        var dxf = DxfReader.Read(stream);
        new RoundTrip(document, result, dxf).Compare();

        // Remove just one valid variable from the readback, preserving everything else.
        var header = new Dictionary<string, DxfRecord>(dxf.Header);
        Assert.True(header.Remove(name));
        var missing = new DxfDrawing
        {
            Header = header, Sections = dxf.Sections, Tables = dxf.Tables, Blocks = dxf.Blocks, Entities = dxf.Entities,
        };
        var error = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => new RoundTrip(document, result, missing).Compare());
        Assert.Contains(name, error.Message, StringComparison.Ordinal);
        AssertRejectsOtherGroup(document, result, dxf, name);
    }

    // The same variable in another group is a different file, even when that group could carry its value.
    private static void AssertRejectsOtherGroup(DwgDocument document, DwgDxfDrawingResult result, DxfDrawing dxf, string name)
    {
        var record = dxf.Header[name];
        var right = record.Pairs[0];
        var other = right.Code switch
        {
            40 => right with { Code = 50, Value = Scaled(right.Value, 180 / Math.PI) }, // the value as an angle
            50 => right with { Code = 40, Value = Scaled(right.Value, Math.PI / 180) }, // the value in radians
            70 => right with { Code = 280 },
            _ => right with { Code = 70 },
        };

        // In place of the right group, and next to it.
        foreach (List<DxfPair> pairs in (List<DxfPair>[])[[other, .. record.Pairs.Skip(1)], [.. record.Pairs, other]])
        {
            var header = new Dictionary<string, DxfRecord>(dxf.Header) { [name] = new DxfRecord(record.Type, record.Line, pairs) };
            var wrongGroup = new DxfDrawing
            {
                Header = header, Sections = dxf.Sections, Tables = dxf.Tables, Blocks = dxf.Blocks, Entities = dxf.Entities,
            };
            var error = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => new RoundTrip(document, result, wrongGroup).Compare());
            Assert.Contains(name, error.Message, StringComparison.Ordinal);
        }

        static string Scaled(string value, double factor) =>
            (double.Parse(value, CultureInfo.InvariantCulture) * factor).ToString("R", CultureInfo.InvariantCulture);
    }

    [Theory]
    [InlineData((short)-1)]
    [InlineData((short)3)]
    [InlineData((short)4)]
    public void HeaderWithUnsupportedPlotStyleMode_ReadsBackWithoutIt(short mode) =>
        Compare(DxfDrawingExportTests.Drawing([], header: new DwgHeaderVariables
        {
            LUnits = 2,
            DecodedVariables = new Dictionary<string, object> { ["$CEPSNTYPE"] = mode },
        }));

    // Each component of a 2D and a 3D point is non-finite in one of these.
    [Fact]
    public void HeaderWithNonFinitePoints_ReadsBackWithValidNeighbours() =>
        Compare(DxfDrawingExportTests.Drawing([], header: new DwgHeaderVariables
        {
            LUnits = 2,
            ExtMin = new(-10, -20, double.PositiveInfinity), ExtMax = new(double.NaN, 20, 5),
            PExtMin = new(-10, double.NegativeInfinity, 0), PExtMax = new(10, 20, 5),
            LimMin = new(-5, double.NaN), LimMax = new(double.PositiveInfinity, 4),
        }));

    [Fact]
    public void HeaderWithUnrepresentableAngleBase_ReadsBackWithoutIt() =>
        Compare(DxfDrawingExportTests.Drawing([], header: new DwgHeaderVariables
        {
            LUnits = 2,
            DecodedVariables = new Dictionary<string, object> { ["$ANGBASE"] = 1e308 }, // overflows when converted to degrees
        }));

    [Fact]
    public void HeaderWithNonFiniteRealSettings_ReadsBackWithValidNeighbours() =>
        Compare(DxfDrawingExportTests.Drawing([], header: new DwgHeaderVariables
        {
            LUnits = 2,
            Thickness = double.PositiveInfinity,
            DecodedVariables = new Dictionary<string, object>
            {
                ["$USERR1"] = double.NaN, ["$USERR2"] = 1.5,
            },
        }));

    [Theory]
    [InlineData("$THICKNESS")]
    [InlineData("$USERR2")]
    public void ComparisonRejectsLossOfFiniteRealSetting(string name)
    {
        var document = DxfDrawingExportTests.Drawing([], header: new DwgHeaderVariables
        {
            LUnits = 2,
            Thickness = 2.5,
            DecodedVariables = new Dictionary<string, object>
            {
                ["$USERR1"] = double.NaN, ["$USERR2"] = 1.5,
            },
        });
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.WriteDrawing(document, stream);
        stream.Position = 0;
        var dxf = DxfReader.Read(stream);
        new RoundTrip(document, result, dxf).Compare();

        // Remove just one finite setting from the readback; the NaN setting stays omitted.
        var header = new Dictionary<string, DxfRecord>(dxf.Header);
        Assert.True(header.Remove(name));
        var missing = new DxfDrawing
        {
            Header = header, Sections = dxf.Sections, Tables = dxf.Tables, Blocks = dxf.Blocks, Entities = dxf.Entities,
        };
        var error = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => new RoundTrip(document, result, missing).Compare());
        Assert.Contains(name, error.Message, StringComparison.Ordinal);
        AssertRejectsOtherGroup(document, result, dxf, name);
    }

    [Theory]
    [InlineData("$DIMJOGANG", 0.25)]
    [InlineData("$CHAMFERD", -0.25)]
    public void ComparisonRejectsDegreesInPlaceOfRadians(string name, double radians)
    {
        var document = DxfDrawingExportTests.Drawing([], header: new DwgHeaderVariables
        {
            LUnits = 2,
            DecodedVariables = new Dictionary<string, object> { [name] = radians },
        });
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.WriteDrawing(document, stream);
        stream.Position = 0;
        var dxf = DxfReader.Read(stream);
        new RoundTrip(document, result, dxf).Compare();

        // Same setting, but the readback gives the value in degrees in group 50 instead of radians in group 40.
        var record = dxf.Header[name];
        var pairs = record.Pairs.Select(pair => pair.Code == 40
            ? new DxfPair(50, (radians * (180 / Math.PI)).ToString("R", CultureInfo.InvariantCulture), pair.Line)
            : pair).ToList();
        var header = new Dictionary<string, DxfRecord>(dxf.Header) { [name] = new DxfRecord(record.Type, record.Line, pairs) };
        var wrongGroup = new DxfDrawing
        {
            Header = header, Sections = dxf.Sections, Tables = dxf.Tables, Blocks = dxf.Blocks, Entities = dxf.Entities,
        };
        var error = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => new RoundTrip(document, result, wrongGroup).Compare());
        Assert.Contains(name, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ComparisonRejectsRadiansInPlaceOfDegrees()
    {
        const string name = "$ANGBASE";
        const double radians = 0.25;
        var document = DxfDrawingExportTests.Drawing([], header: new DwgHeaderVariables
        {
            LUnits = 2,
            DecodedVariables = new Dictionary<string, object> { [name] = radians },
        });
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.WriteDrawing(document, stream);
        stream.Position = 0;
        var dxf = DxfReader.Read(stream);
        new RoundTrip(document, result, dxf).Compare();

        // Same setting, but the readback gives the value in radians in group 40 instead of degrees in group 50.
        var record = dxf.Header[name];
        var pairs = record.Pairs.Select(pair => pair.Code == 50
            ? new DxfPair(40, radians.ToString("R", CultureInfo.InvariantCulture), pair.Line)
            : pair).ToList();
        var header = new Dictionary<string, DxfRecord>(dxf.Header) { [name] = new DxfRecord(record.Type, record.Line, pairs) };
        var wrongGroup = new DxfDrawing
        {
            Header = header, Sections = dxf.Sections, Tables = dxf.Tables, Blocks = dxf.Blocks, Entities = dxf.Entities,
        };
        var error = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => new RoundTrip(document, result, wrongGroup).Compare());
        Assert.Contains(name, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void HeaderWithOmittedEditingLengths_ReadBackWithValidNeighbours()
    {
        // Invalid lengths are left out; the valid zero width and the valid chamfer in the same header are written and compared.
        var document = DxfDrawingExportTests.Drawing([], header: new DwgHeaderVariables
        {
            LUnits = 2,
            SketchInc = 0,
            FilletRad = -1,
            PlineWid = 0,
            ChamferA = 2.5,
            ChamferB = -3,
            ChamferC = 1.75,
        });

        Compare(document);
    }

    /// <summary>Public drawings hold few of these: a tilted or mirrored plane for each kind that stores one.</summary>
    [Fact]
    public void TiltedAndMirroredEntities_ReadBackWithTheirExtrusion()
    {
        const ulong model = 0x1F, door = 0x60;
        DwgPoint3D tilted = new(0, -0.6, 0.8), mirrored = new(0, 0, -1);
        double[] text = [1, 2, 0, 2.5, 0, 1, 0, 0, 0];
        DwgTextPlacement placement = new(new(1, 2, 0), null, 0, 0);
        DwgAttribData tag = new() { Tag = "TAG", Prompt = "" };
        DwgPoint3D[] path = [new(0, 0, 0), new(5, 5, 0)];
        DwgHatchLoop loop = new() { Flags = 2, IsClosed = true, Vertices = [new(0, 0, 0), new(4, 0, 0), new(4, 4, 0)] };
        DwgEntity[] entities =
        [
            Entity(0x100, 0x07, DwgEntityKind.Insert, "INSERT", block: door, insert: Placement(tilted)),
            new()
            {
                Handle = 0x101, TypeCode = 0x02, TypeName = "ATTRIB", Kind = DwgEntityKind.Attrib, Geometry = text, ColorIndex = 256,
                TextPlacement = placement, Text = "a", Attrib = tag, TextExtrusion = tilted, OwnerHandle = 0x100,
            },
            Entity(0x102, 0x07, DwgEntityKind.Insert, "INSERT", block: door, insert: Placement(mirrored)),
            new()
            {
                Handle = 0x103, TypeCode = 0x01, TypeName = "TEXT", Kind = DwgEntityKind.Text, Geometry = text, ColorIndex = 256,
                TextPlacement = placement, Text = "t", TextExtrusion = mirrored, OwnerHandle = model,
            },
            new()
            {
                Handle = 0x104, TypeCode = 0x03, TypeName = "ATTDEF", Kind = DwgEntityKind.AttDef, Geometry = text, ColorIndex = 256,
                TextPlacement = placement, Text = "d", Attrib = tag, TextExtrusion = tilted, OwnerHandle = model,
            },
            new()
            {
                Handle = 0x105, TypeCode = 0x2C, TypeName = "MTEXT", Kind = DwgEntityKind.MText, Geometry = [0, 0, 0, 2.5, 0, 0, 1],
                ColorIndex = 256, Text = "m", MTextExtrusion = tilted, OwnerHandle = model,
            },
            Entity(0x106, 0x15, DwgEntityKind.Dimension, "DIMENSION_LINEAR",
                dimension: new() { XLine1Point = new(0, 0, 0), XLine2Point = new(3, 0, 0), RotationRadians = 0, Extrusion = tilted }),
            Entity(0x107, 0x2D, DwgEntityKind.Leader, "LEADER", leader: new() { Points = path, Extrusion = tilted }),
            Entity(0x108, 0x4E, DwgEntityKind.Hatch, "HATCH",
                hatch: new() { PatternName = "SOLID", IsSolidFill = true, Loops = [loop], Extrusion = tilted }),
        ];
        entities[0].Attributes = [entities[1]];

        Compare(DxfDrawingExportTests.Drawing(entities, blocks:
        [
            DxfDrawingExportTests.Block(model, "*Model_Space", DwgSpace.Model),
            DxfDrawingExportTests.Block(door, "Door", DwgSpace.BlockDefinition),
        ]), expectedEntities: entities.Length);

        static DwgInsertData Placement(DwgPoint3D extrusion) => new()
        {
            InsertionPoint = new(1, 2, 3), Scale = new(1, 1, 1), Rotation = 0, Extrusion = extrusion, HasAttributes = false,
        };

        static DwgEntity Entity(ulong handle, ushort code, DwgEntityKind kind, string type, ulong? block = null,
            DwgInsertData? insert = null, DwgDimensionData? dimension = null, DwgLeaderData? leader = null, DwgHatchData? hatch = null) => new()
            {
                Handle = handle, TypeCode = code, TypeName = type, Kind = kind, ColorIndex = 256, OwnerHandle = model,
                BlockHeaderHandle = block, Insert = insert, Dimension = dimension, Leader = leader, Hatch = hatch,
            };
    }

    [Fact]
    public void HatchWithCurvedPolylineBoundaries_ReadsBackWithItsBulges()
    {
        const ulong model = 0x1F;
        DwgHatchLoop curved = new() { Flags = 3, IsClosed = true, Vertices = [new(0, 0, 0.5), new(4, 0, 0), new(4, 4, -1)] };
        DwgHatchLoop straight = new() { Flags = 2, IsClosed = true, Vertices = [new(1, 1, 0), new(2, 1, 0), new(2, 2, 0)] };
        DwgHatchLoop circle = new() { Flags = 2, IsClosed = true, Vertices = [new(3, 1, 1), new(3.5, 1, 1)] };
        var hatch = new DwgEntity
        {
            Handle = 0x100, TypeCode = 0x4E, TypeName = "HATCH", Kind = DwgEntityKind.Hatch, ColorIndex = 256, OwnerHandle = model,
            Hatch = new() { PatternName = "SOLID", IsSolidFill = true, Loops = [curved, straight, circle], SeedPoints = [new(1, 1)] },
        };

        Compare(DxfDrawingExportTests.Drawing([hatch],
            blocks: [DxfDrawingExportTests.Block(model, "*Model_Space", DwgSpace.Model)]), expectedEntities: 1);
    }

    [Theory]
    [InlineData(-0.125, 5e-9, 2)] // a roughly 2.56-unit opening on this ellipse
    [InlineData(0.125, 5e-10, 2)] // end outside the first turn; still trimmed
    [InlineData(-0.125, 5e-12, 2)]
    [InlineData(-0.125, 5e-7, 1)]
    [InlineData(-0.125, 0, 1)]
    [InlineData(0.2, 0, 1)] // reducing a rounded full turn can create a tiny positive sweep
    [InlineData(1.1, 0, 1)] // or an apparent near-full trim
    public void EllipticalTrim_ReadsBackWithItsOpening(double start, double gap, int pieces) =>
        AssertEllipseReadsBack(start, start + Math.Tau - gap, pieces);

    [Theory]
    [InlineData(0.4, 0.4 - 2 * Math.Tau)]
    [InlineData(0.2, 0.2 - 2 * Math.Tau)]
    [InlineData(0.4 + 3 * Math.Tau, 0.4)]
    [InlineData(0.4 + 1309 * Math.Tau, 0.4)]
    public void WholeEllipseStoredTurnsApart_ReadsBackWhole(double start, double end) =>
        AssertEllipseReadsBack(start, end, pieces: 1);

    [Fact]
    public void ShortEllipticalArcWithALargeStart_KeepsItsSweep()
    {
        const double start = 314159265.3589793, end = -1.3e-8;
        Assert.Equal(start, end + 5e7 * Math.Tau); // the sum rounds the opening away

        AssertEllipseReadsBack(start, end, pieces: 1, expectedSweep: end - start % Math.Tau);
    }

    [Theory]
    [InlineData((ushort)0x1F, "SOLID")]
    [InlineData((ushort)0x20, "TRACE")]
    public void SolidWithAnAdjustedExtrusion_ReadsBackAtItsWorldCorners(ushort typeCode, string type)
    {
        var solid = new DwgEntity
        {
            Handle = 0x100, TypeCode = typeCode, TypeName = type, Kind = DwgEntityKind.Solid, ColorIndex = 256, OwnerHandle = 0x1F,
            Geometry = [0, 0, 1e8, 100, 0, 1e8, 0, 100, 1e8, 100, 100, 1e8],
            SolidExtrusion = new(0.015625, 0.015198828125, 0.9997623992722606),
        };

        Compare(DxfDrawingExportTests.Drawing([solid],
            blocks: [DxfDrawingExportTests.Block(0x1F, "*Model_Space", DwgSpace.Model)]), expectedEntities: 1);
    }

    /// <summary>Partly decoded records can hold such normals.</summary>
    [Theory]
    [InlineData(0)] // no direction: group 210 is left out
    [InlineData(1.5e-228)] // the square vanishes
    [InlineData(2.7e155)] // the square overflows
    public void LineWithAnExtremeExtrusion_ReadsBack(double y)
    {
        var line = new DwgEntity
        {
            Handle = 0x100, TypeCode = 0x13, TypeName = "LINE", Kind = DwgEntityKind.Line, ColorIndex = 256, OwnerHandle = 0x1F,
            Geometry = [0, 0, 0, 1, 1, 0], LinePointExtrusion = new(0, y, 0),
        };

        Compare(DxfDrawingExportTests.Drawing([line],
            blocks: [DxfDrawingExportTests.Block(0x1F, "*Model_Space", DwgSpace.Model)]), expectedEntities: 1);
    }

    private static void AssertEllipseReadsBack(double start, double end, int pieces, double? expectedSweep = null)
    {
        var source = new DwgEntity
        {
            Handle = 0x100, TypeCode = 0x23, TypeName = "ELLIPSE", Kind = DwgEntityKind.Ellipse,
            Geometry = [0, 0, 0, 1e9, 0, 0, 0.5, start, end, 0, 0, 1], ColorIndex = 256, OwnerHandle = 0x1F,
        };
        var document = DxfDrawingExportTests.Drawing([source],
            blocks: [DxfDrawingExportTests.Block(0x1F, "*Model_Space", DwgSpace.Model, source.Handle)]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.WriteDrawing(document, stream);
        Assert.Empty(result.Skipped);
        Assert.Equal(1, result.Written);
        stream.Position = 0;
        var dxf = DxfReader.Read(stream);
        Assert.Equal(pieces, dxf.Entities.Count(e => e.Type == "ELLIPSE"));
        if (expectedSweep is { } sweep)
        {
            var arc = Assert.Single(dxf.Entities, e => e.Type == "ELLIPSE");
            Assert.InRange(arc.Double(42) - arc.Double(41), sweep - 4e-15, sweep + 4e-15);
        }

        new RoundTrip(document, result, dxf).Compare();
    }

    [Theory]
    [InlineData(0, Math.Tau, 1)]
    [InlineData(0, Math.Tau - 8.881784197001252e-16, 2)] // one ULP short of a whole turn
    [InlineData(Math.Tau - 8.881784197001252e-16, 0, 0)] // the same endpoints in reverse order
    [InlineData(0, Math.PI / 2, 1)]
    [InlineData(1.0000000000000007, 1 + Math.Tau, 2)] // distinct from start + Tau, beyond the first turn
    public void EllipseAtTurnBoundary_KeepsDistinctStoredEndpoints(double start, double end, int pieces)
    {
        var source = new DwgEntity
        {
            Handle = 0x100, TypeCode = 0x23, TypeName = "ELLIPSE", Kind = DwgEntityKind.Ellipse,
            Geometry = [0, 0, 0, 1e15, 0, 0, 0.5, start, end, 0, 0, 1], ColorIndex = 256,
        };
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.WriteDrawing(DxfDrawingExportTests.Drawing([source]), stream);
        stream.Position = 0;
        var curves = DxfReader.Read(stream).Entities.Where(e => e.Type == "ELLIPSE").ToArray();
        Assert.Equal(pieces, curves.Length);
        if (pieces == 0)
        {
            var skipped = Assert.Single(result.Skipped);
            Assert.Equal((source.Handle, DwgDxfSkipReason.InvalidData), (skipped.Handle, skipped.Reason));
            Assert.Equal(0, result.Written);
            return;
        }

        Assert.Equal(1, result.Written);
        Assert.Empty(result.Skipped);
        Assert.Equal(start, curves[0].Double(41));
        Assert.Equal(end > Math.Tau ? end - Math.Tau : end, curves[^1].Double(42));
        if (pieces == 2)
        {
            Assert.Equal(curves[0].Double(42), curves[1].Double(41));
            if (start == 0)
                Assert.InRange(-curves[1].Point(11).X * curves[1].Double(40) * Math.Sin(curves[1].Double(42)), 0.5, 0.6);
        }
    }

    [Theory]
    [InlineData(false, 5e-9)]
    [InlineData(true, 5e-9)]
    [InlineData(true, 5e-10)] // smaller than the checker's general angle tolerance in radians
    [InlineData(null, 5e-9)] // only part of the order could be read
    public void CircularTrim_ReadsBackInSourceOrderWithItsOpening(bool? storedOrder, double gap)
    {
        const ulong model = 0x1F;
        const double start = 0.125;
        var arc = new DwgEntity
        {
            Handle = 0x100, TypeCode = 0x11, TypeName = "ARC", Kind = DwgEntityKind.Arc, OwnerHandle = model,
            Geometry = [1, 2, 3, 1e9, start, start + Math.Tau - gap], ColorIndex = 256,
        };
        var ellipse = new DwgEntity
        {
            Handle = 0x101, TypeCode = 0x23, TypeName = "ELLIPSE", Kind = DwgEntityKind.Ellipse, OwnerHandle = model,
            Geometry = [2, 3, 4, 1e9, 0, 0, 0.5, -start, Math.Tau - start - gap, 0, 0, 1], ColorIndex = 256,
        };
        var line = new DwgEntity
        {
            Handle = 0x102, TypeCode = 0x13, TypeName = "LINE", Kind = DwgEntityKind.Line, OwnerHandle = model,
            Geometry = [0, 0, 0, 1, 1, 0], ColorIndex = 256,
        };
        var block = new DwgBlockInfo
        {
            Handle = model, Name = "*Model_Space", Space = DwgSpace.Model, HasOwnedEntityList = storedOrder is not null,
            OwnedEntityHandles = storedOrder switch { true => [ellipse.Handle, line.Handle, arc.Handle], false => [], null => [ellipse.Handle] },
        };
        var document = DxfDrawingExportTests.Drawing([arc, ellipse, line], blocks: [block]);
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.WriteDrawing(document, stream);
        Assert.Empty(result.Skipped);
        Assert.Equal(3, result.Written);
        stream.Position = 0;
        var dxf = DxfReader.Read(stream);
        Assert.Equal(2, dxf.Entities.Count(e => e.Type == "ARC"));
        Assert.Equal(2, dxf.Entities.Count(e => e.Type == "ELLIPSE"));
        new RoundTrip(document, result, dxf).Compare();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CircularEntities_ReadBackInWorldCoordinates(bool nearCutoff)
    {
        DwgPoint3D? normal = nearCutoff ? new(0.015625000000000007, 0.015625, 0.9997558295653994) : null;
        var arc = new DwgEntity
        {
            Handle = 0x100, TypeCode = 0x11, TypeName = "ARC", Kind = DwgEntityKind.Arc,
            Geometry = [0, 0, 1e8, 100, 0, Math.PI / 2], CircularExtrusion = normal, ColorIndex = 256,
        };
        var circle = new DwgEntity
        {
            Handle = 0x101, TypeCode = 0x12, TypeName = "CIRCLE", Kind = DwgEntityKind.Circle,
            Geometry = [0, 0, 1e8, 100], CircularExtrusion = normal, ColorIndex = 256,
        };
        Compare(DxfDrawingExportTests.Drawing([arc, circle]), expectedEntities: 2);
    }

    [Fact]
    public void OwnerList_ReadsBackAsOrderedPrefixBeforeMapListedGeometry()
    {
        const ulong model = 0x1F;
        var arc = new DwgEntity
        {
            Handle = 0x101, TypeCode = 0x11, TypeName = "ARC", Kind = DwgEntityKind.Arc, OwnerHandle = model,
            Geometry = [0, 0, 0, 2, 0, Math.PI / 2], ColorIndex = 256,
        };
        var line = new DwgEntity
        {
            Handle = 0x100, TypeCode = 0x13, TypeName = "LINE", Kind = DwgEntityKind.Line, OwnerHandle = model,
            Geometry = [0, 0, 0, 1, 1, 0], ColorIndex = 256,
        };
        Compare(DxfDrawingExportTests.Drawing([arc, line],
            blocks: [DxfDrawingExportTests.Block(model, "*Model_Space", DwgSpace.Model, line.Handle)],
            mapped: [model, line.Handle, arc.Handle]), expectedEntities: 2);
    }

    internal static void Compare(DwgDocument document, int? expectedEntities = null)
    {
        using var stream = new MemoryStream();
        var result = DwgDxfExporter.WriteDrawing(document, stream);
        Assert.Equal(expectedEntities ?? result.Written, result.Written);
        stream.Position = 0;
        new RoundTrip(document, result, DxfReader.Read(stream)).Compare();
    }

    private sealed class RoundTrip
    {
        private readonly DwgDocument _document;
        private readonly DwgDxfDrawingResult _result;
        private readonly DxfDrawing _dxf;

        /// <summary>Every entity of the file, with the attributes of block references.</summary>
        private readonly List<DxfEntity> _written;
        private readonly Dictionary<ulong, DxfEntity> _byHandle;
        private readonly Dictionary<ulong, DxfEntity> _secondPieces = [];
        private readonly HashSet<ulong> _skipped;
        private readonly Dictionary<ulong, DwgLayerInfo> _layers;
        private readonly Dictionary<ulong, DwgBlockInfo> _blocks;
        private readonly Lazy<Dictionary<ulong, DxfRecord>> _blockRecords;
        private readonly Dictionary<ulong, DwgEntity> _sourceEntities;
        private readonly ILookup<ulong, ulong> _attributesByOwner;

        public RoundTrip(DwgDocument document, DwgDxfDrawingResult result, DxfDrawing dxf)
        {
            (_document, _result, _dxf) = (document, result, dxf);
            var top = dxf.Blocks.Values.SelectMany(b => b.Entities).Concat(dxf.Entities).ToList();
            _written = [.. top, .. top.Where(e => e.Type == "INSERT").SelectMany(e => e.Children)];
            _byHandle = _written.ToDictionary(e => e.Handle!.Value);
            var sourceHandles = document.Entities.Select(e => e.Handle).ToHashSet();
            for (int i = 1; i < top.Count; i++)
            {
                // The first piece has the source handle; its continuation immediately follows with a new handle.
                var first = top[i - 1];
                var second = top[i];
                if (first.Type is "ARC" or "ELLIPSE" && second.Type == first.Type && second.Owner == first.Owner
                    && sourceHandles.Contains(first.Handle!.Value) && !sourceHandles.Contains(second.Handle!.Value))
                {
                    _secondPieces.Add(first.Handle.Value, second);
                }
            }
            // A superseded copy has the handle of the entity that replaces it, which is written.
            _skipped = [.. result.Skipped.Where(s => s.Handle is not null && s.Reason != DwgDxfSkipReason.Superseded)
                .Select(s => s.Handle!.Value)];
            _layers = document.Layers.DistinctBy(l => l.Handle).ToDictionary(l => l.Handle);
            _blocks = document.Blocks.DistinctBy(b => b.Handle).ToDictionary(b => b.Handle);
            _blockRecords = new(() => ByHandle("BLOCK_RECORD"));
            var offsets = document.HandleMap?.Entries.ToLookup(e => e.Handle, e => e.Offset);
            _sourceEntities = document.Entities.GroupBy(e => e.Handle).ToDictionary(copies => copies.Key, copies =>
                copies.FirstOrDefault(e => e.StreamOffset is long offset && offsets?[e.Handle].Contains((ulong)offset) == true)
                    ?? copies.Last());
            _attributesByOwner = _sourceEntities.Values.Where(e => e.Kind == DwgEntityKind.Attrib && e.OwnerHandle.HasValue)
                .ToLookup(e => e.OwnerHandle!.Value, e => e.Handle);
        }

        public void Compare()
        {
            CompareHeader();
            CompareLayers();
            CompareLinetypes();
            CompareTextStyles();
            CompareBlocks();
            CompareEntities();
        }

        private void CompareEntities()
        {
            // Use the physical inventory, including copies the reader didn't decode. Synthetic documents may have no inventory.
            var classes = _document.Classes.DistinctBy(c => c.ClassNumber).ToDictionary(c => c.ClassNumber);
            int physicalCount = _document.Objects.Count == 0 ? _document.Entities.Count
                : _document.Objects.Count(o => DwgObjectTypes.IsEntityInDrawing(o.TypeCode, classes));
            Assert.Equal(physicalCount, _result.Written + _result.Merged + _result.Skipped.Count);
            var expected = new Dictionary<string, int>();
            var current = _sourceEntities.Values;
            var mapped = _document.HandleMap?.Entries.Select(e => e.Handle).ToHashSet() ?? [];
            Assert.All(_result.Skipped.Where(s => s.Reason == DwgDxfSkipReason.Erased),
                s => Assert.DoesNotContain(s.Handle!.Value, mapped));
            foreach (var entity in current)
            {
                if (IsPartOfAnother(entity) || _skipped.Contains(entity.Handle))
                    continue;

                Assert.True(_byHandle.TryGetValue(entity.Handle, out var written), $"{entity.TypeName} {entity.Handle:X} is missing");
                string type = DxfType(entity);
                var second = _secondPieces.GetValueOrDefault(entity.Handle);
                expected[type] = expected.GetValueOrDefault(type) + (second is null ? 1 : 2);
                try
                {
                    ComparePiece(written!);
                    if (second is not null)
                        ComparePiece(second);
                    if (type is "ARC" or "ELLIPSE")
                        CompareCurveParameters(entity, written!, second);
                }
                catch (Exception exception) when (exception is Xunit.Sdk.XunitException or KeyNotFoundException)
                {
                    Assert.Fail($"{entity.TypeName} {entity.Handle:X}: {exception.Message}");
                }

                void ComparePiece(DxfEntity piece)
                {
                    Assert.Equal(type, piece.Type);
                    CompareCommon(entity, piece);
                    CompareGeometry(entity, piece);
                    if (Extrusion(entity) is not { } extrusion)
                        return;

                    // A zero or non-finite normal, as a partly decoded record can hold, has no direction: 210 is left out.
                    var normal = Unit(Point(extrusion));
                    if (double.IsNaN(normal.X))
                        Assert.False(piece.Has(210));
                    else
                        Near(normal, piece.Has(210) ? piece.Point(210) : new DxfPoint(0, 0, 1));
                }
            }

            Assert.Equal(expected.OrderBy(c => c.Key, StringComparer.Ordinal), _written.CountByType().OrderBy(c => c.Key, StringComparer.Ordinal));
        }

        private static bool IsPartOfAnother(DwgEntity entity) =>
            entity.Kind is DwgEntityKind.Vertex or DwgEntityKind.SeqEnd or DwgEntityKind.Block or DwgEntityKind.EndBlk;

        private static string DxfType(DwgEntity entity) => entity.Kind switch
        {
            DwgEntityKind.Arc when PhaseGap(entity.Geometry![4], entity.Geometry[5]) == 0 => "CIRCLE",
            DwgEntityKind.Polyline => entity.TypeName == "LWPOLYLINE" ? "LWPOLYLINE" : "POLYLINE",
            DwgEntityKind.Polyline3d or DwgEntityKind.PolyfaceMesh or DwgEntityKind.PolygonMesh => "POLYLINE",
            DwgEntityKind.Dimension => entity.TypeName == "ARC_DIMENSION" ? "ARC_DIMENSION" : "DIMENSION",
            DwgEntityKind.Insert => "INSERT",
            DwgEntityKind.Solid => entity.TypeName,
            DwgEntityKind.Face3d => "3DFACE",
            _ => entity.Kind.ToString().ToUpperInvariant(),
        };

        /// <summary>The stored plane normal, (0, 0, 1) by default, or null for a kind that has none.</summary>
        private static DwgPoint3D? Extrusion(DwgEntity entity)
        {
            var normal = new DwgPoint3D(0, 0, 1);
            return entity.Kind switch
            {
                DwgEntityKind.Line or DwgEntityKind.Point => entity.LinePointExtrusion ?? normal,
                DwgEntityKind.Circle or DwgEntityKind.Arc => entity.CircularExtrusion ?? normal,
                DwgEntityKind.Solid => entity.SolidExtrusion ?? normal,
                DwgEntityKind.Polyline => entity.PolylineExtrusion ?? normal,
                DwgEntityKind.Text or DwgEntityKind.Attrib or DwgEntityKind.AttDef => entity.TextExtrusion ?? normal,
                DwgEntityKind.MText => entity.MTextExtrusion ?? normal,
                DwgEntityKind.Insert => entity.Insert!.Extrusion,
                DwgEntityKind.Dimension => entity.Dimension!.Extrusion,
                DwgEntityKind.Leader => entity.Leader!.Extrusion ?? normal,
                DwgEntityKind.Hatch => entity.Hatch!.Extrusion,
                _ => null, // an ellipse always has group 210, which is compared with its geometry
            };
        }

        private void CompareCommon(DwgEntity entity, DxfEntity written)
        {
            var layer = _layers.GetValueOrDefault(entity.LayerHandle ?? 0);
            Assert.Equal((layer?.Name ?? entity.LayerName ?? "0").Trim(), Decode(written.Layer!));
            Assert.Equal(entity.ColorIndex is >= 0 and <= 255 ? entity.ColorIndex : null, (int?)OptionalInt(written, 62));
            Assert.Equal(entity.TrueColorRgb, (uint?)OptionalInt(written, 420));
            Assert.Equal(entity.LineWeight is -1 ? null : entity.LineWeight, (short?)OptionalInt(written, 370));
            Assert.Equal(entity.IsInvisible ? 1 : 0, written.Int(60, 0));
            Near(entity.LineTypeScale > 0 ? entity.LineTypeScale : 1, written.Double(48, 1));
            string? linetype = entity.LinetypeSource switch
            {
                DwgLinetypeSource.ByBlock => "ByBlock",
                DwgLinetypeSource.Continuous => "Continuous",
                DwgLinetypeSource.Explicit => entity.Linetype?.Name,
                _ => null,
            };
            Assert.Equal(linetype, written.ValueOrNull(6), StringComparer.OrdinalIgnoreCase);

            if (entity.Kind == DwgEntityKind.Attrib)
                return; // owned by its block reference, which is compared there

            var space = _blocks.GetValueOrDefault(entity.OwnerHandle ?? 0);
            var spaceKind = space?.Space ?? entity.Space;
            if (space is not null)
                Assert.Equal(space.Handle, written.Owner);
            Assert.Equal(spaceKind == DwgSpace.Paper, written.IsPaperSpace);
        }

        private static void CompareCurveParameters(DwgEntity entity, DxfEntity first, DxfEntity? second)
        {
            double[] g = entity.Geometry!;
            bool ellipse = entity.Kind == DwgEntityKind.Ellipse;
            double sourceStart = g[ellipse ? 7 : 4], sourceEnd = g[ellipse ? 8 : 5];
            double start = Start(first), end = End(first);
            double roundoff = ellipse ? 4e-15 : Tolerance * (Math.PI / 180);
            double offset = Math.Round((sourceEnd - sourceStart) / Math.Tau) * Math.Tau;
            double gap = Math.Abs(PhaseGap(sourceStart, sourceEnd));
            // Bound the phase error by the precision of the stored endpoints and turn product.
            double rounding = (Math.Abs(sourceStart) + Math.Abs(sourceEnd) + Math.Abs(offset) + Math.Tau) * Math.ScaleB(1, -52);
            if (ellipse && (PhaseGap(sourceStart, sourceEnd) == 0
                || (Math.Abs(sourceStart) > Math.Tau || Math.Abs(sourceEnd) > Math.Tau)
                && (sourceEnd - sourceStart > Math.Tau || gap < 1e-8 && gap <= rounding
                    && (sourceEnd == sourceStart + offset || sourceStart == sourceEnd - offset))))
            {
                Assert.Null(second);
                Assert.Equal((0, Math.Tau), (start, end));
                return;
            }

            Assert.InRange(Math.Abs(PhaseGap(sourceStart, start)), 0, roundoff);
            if (!ellipse)
                Near(CircularPoint(Point(g, 0), CircularNormal(entity), g[3], sourceStart), CircularPoint(first, start));
            double actualSweep = Sweep(start, end);
            Assert.True(actualSweep > 0);
            if (second is not null)
            {
                double nextStart = Start(second), nextEnd = End(second);
                Assert.InRange(Math.Abs(PhaseGap(end, nextStart)), 0, roundoff);
                if (!ellipse)
                    Near(CircularPoint(first, end), CircularPoint(second, nextStart));
                double nextSweep = Sweep(nextStart, nextEnd);
                Assert.True(nextSweep > 0);
                actualSweep += nextSweep;
                end = nextEnd;
            }
            Assert.InRange(Math.Abs(PhaseGap(sourceEnd, end)), 0, roundoff);
            if (!ellipse)
                Near(CircularPoint(Point(g, 0), CircularNormal(entity), g[3], sourceEnd), CircularPoint(second ?? first, end));
            Assert.InRange(Math.Abs(Sweep(sourceStart, sourceEnd) - actualSweep), 0, roundoff);

            double Start(DxfEntity piece) => ellipse ? piece.Double(41) : piece.Double(50) * (Math.PI / 180);
            double End(DxfEntity piece) => ellipse ? piece.Double(42) : piece.Double(51) * (Math.PI / 180);

            static double Sweep(double from, double to)
            {
                double span = PhaseGap(from, to);
                return span < 0 ? span + Math.Tau : span;
            }
        }

        private void CompareGeometry(DwgEntity entity, DxfEntity written)
        {
            double[] g = entity.Geometry ?? [];
            switch (entity.Kind)
            {
                case DwgEntityKind.Line:
                    Near(Point(g, 0), written.Point(10));
                    Near(Point(g, 3), written.Point(11));
                    break;
                case DwgEntityKind.Point:
                    Near(Point(g, 0), written.Point(10));
                    break;
                case DwgEntityKind.Circle or DwgEntityKind.Arc:
                    Near(WorldPoint(Point(g, 0), CircularNormal(entity)), WorldPoint(written.Point(10), CircularNormal(written)));
                    Near(g[3], written.Double(40));
                    break;
                case DwgEntityKind.Ellipse:
                    Near(Point(g, 0), written.Point(10));
                    Near(Point(g, 3), written.Point(11));
                    Near(g[6], written.Double(40));
                    Near(Unit(Point(g, 9)), written.Point(210));
                    break;
                case DwgEntityKind.Ray or DwgEntityKind.XLine:
                    Near(Point(g, 0), written.Point(10));
                    Near(Unit(Point(g, 3)), written.Point(11));
                    break;
                case DwgEntityKind.Solid:
                    // The writer may adjust the extrusion and express the corners in the new system.
                    var stored = Point(entity.SolidExtrusion ?? new DwgPoint3D(0, 0, 1));
                    var read = written.Has(210) ? written.Point(210) : new(0, 0, 1);
                    for (int i = 0; i < 4; i++)
                        Near(WorldPoint(Point(g, 3 * i), stored), WorldPoint(written.Point(10 + i), read));
                    break;
                case DwgEntityKind.Face3d:
                    for (int i = 0; i < 4; i++)
                        Near(Point(g, 3 * i), written.Point(10 + i));
                    break;
                case DwgEntityKind.Polyline when written.Type == "LWPOLYLINE":
                    Assert.Equal((g.Length - 2) / 3, written.Int(90));
                    Assert.Equal((long)g[0], written.Int(70) & 1);
                    Near(g[1], written.Double(38, 0));
                    Near(Vertices(g), LightweightVertices(written));
                    break;
                case DwgEntityKind.Polyline:
                    Assert.Equal((long)g[0], written.Int(70) & 1);
                    Near(g[1], written.Point(10).Z);
                    Near(Vertices(g), [.. written.Children.Select(v => (v.Point(10).X, v.Point(10).Y, v.Double(42, 0)))]);
                    break;
                case DwgEntityKind.Polyline3d:
                    Assert.Equal((long)g[0], written.Int(70) & 1);
                    Near([.. Enumerable.Range(0, (g.Length - 1) / 3).Select(i => Point(g, 1 + 3 * i))],
                        [.. written.Children.Select(v => v.Point(10))]);
                    break;
                case DwgEntityKind.PolyfaceMesh:
                    var faces = entity.PolyfaceMesh!;
                    Near([.. faces.Vertices.Select(Point)],
                        [.. written.Children.Take(faces.Vertices.Count).Select(v => v.Point(10))]);
                    Assert.Equal(faces.Faces.Select(f => (f.Vertex1, f.Vertex2, f.Vertex3, f.Vertex4)),
                        written.Children.Skip(faces.Vertices.Count)
                            .Select(f => ((short)f.Int(71), (short)f.Int(72), (short)f.Int(73), (short)f.Int(74))));
                    break;
                case DwgEntityKind.PolygonMesh:
                    var mesh = entity.PolygonMesh!;
                    Assert.Equal((mesh.MVertexCount, mesh.NVertexCount), ((int)written.Int(71), (int)written.Int(72)));
                    Near([.. mesh.Vertices.Select(Point)], [.. written.Children.Select(v => v.Point(10))]);
                    break;
                case DwgEntityKind.Spline:
                    var spline = entity.Spline!;
                    Assert.Equal(spline.Degree, written.Int(71));
                    Near(spline.Knots, written.Doubles(40));
                    Near([.. spline.ControlPoints.Select(Point)], written.Points(10));
                    Near([.. spline.FitPoints.Select(Point)], written.Points(11));
                    if ((written.Int(70) & 4) != 0)
                        Near(spline.Weights ?? [.. spline.ControlPoints.Select(_ => 1.0)], written.Doubles(41));
                    break;
                case DwgEntityKind.Text or DwgEntityKind.Attrib or DwgEntityKind.AttDef:
                    CompareText(entity, written);
                    break;
                case DwgEntityKind.MText:
                    Near(Point(g, 0), written.Point(10));
                    Near(g[3], written.Double(40));
                    Near(g[5], written.Double(41));
                    Assert.Equal((long)g[6], written.Int(71));
                    Near(Unit(entity.MTextXAxis is { } axis ? Point(axis) : new DxfPoint(Math.Cos(g[4]), Math.Sin(g[4]), 0)),
                        written.Point(11));
                    Assert.Equal(DecodeMText(entity.Text ?? ""), DecodeMText(string.Concat(written.Values(3)) + written.Value(1)));
                    break;
                case DwgEntityKind.Insert:
                    CompareInsert(entity, written);
                    break;
                case DwgEntityKind.Dimension:
                    CompareDimension(entity.Dimension!, written);
                    break;
                case DwgEntityKind.Leader:
                    Assert.Equal(entity.Leader!.Points.Count, written.Int(76));
                    Near([.. entity.Leader.Points.Select(Point)], written.Points(10));
                    break;
                case DwgEntityKind.MultiLeader:
                    CompareMultiLeader(entity.MultiLeader!, written);
                    break;
                case DwgEntityKind.Hatch:
                    CompareHatch(entity.Hatch!, written);
                    break;
                case DwgEntityKind.Viewport:
                    var view = entity.Viewport!;
                    Near(Point(view.Center), written.Point(10));
                    Near(view.Width, written.Double(40));
                    Near(view.Height, written.Double(41));
                    Near(Point(view.ViewCenter), written.Point(12));
                    Near(Point(view.ViewTarget), written.Point(17));
                    if (view.ViewDirection != default)
                        Near(Point(view.ViewDirection), written.Point(16));
                    if (view.ViewHeight > 0)
                        Near(view.ViewHeight, written.Double(45));
                    NearAngle(view.TwistAngleRadians, written.Double(51));
                    break;
                default:
                    Assert.Fail($"No coordinate comparison for {entity.Kind}.");
                    break;
            }
        }

        private static DxfPoint CircularNormal(DwgEntity entity) => Point(entity.CircularExtrusion ?? new DwgPoint3D(0, 0, 1));

        private static DxfPoint CircularNormal(DxfEntity entity) => entity.Has(210) ? entity.Point(210) : new(0, 0, 1);

        private static DxfPoint CircularPoint(DxfEntity entity, double angle) =>
            CircularPoint(entity.Point(10), CircularNormal(entity), entity.Double(40), angle);

        private static DxfPoint CircularPoint(DxfPoint center, DxfPoint normal, double radius, double angle) =>
            WorldPoint(new(center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle), center.Z), normal);

        private static DxfPoint WorldPoint(DxfPoint point, DxfPoint normal)
        {
            var (x, y, z) = DwgDxfExporterTests.OcsToWorld(normal.X, normal.Y, normal.Z, point.X, point.Y, point.Z);
            return new(x, y, z);
        }

        private static void CompareText(DwgEntity entity, DxfEntity written)
        {
            double[] g = entity.Geometry!;
            Near(Point(entity.TextInsertionPoint!.Value), written.Point(10));
            if (entity.TextAlignmentPoint is { } alignment)
                Near(Point(alignment), written.Point(11));
            Near(g[3], written.Double(40));
            NearAngle(g[4], written.Double(50));
            Near(g[5] > 0 ? g[5] : 1, written.Double(41));
            Assert.Equal((long)g[7], written.Int(72));
            Assert.Equal((long)g[8], written.Int(entity.Kind == DwgEntityKind.Text ? 73 : 74));
            // An attribute with several lines has MTEXT codes; its single-line value is the plain text, where a run of
            // percent signs is written as %%% for each. Other text keeps its codes, but the writer decodes \U+ escapes.
            string expected = entity.Attrib is { HasMTextValue: true }
                ? Regex.Replace((entity.PlainText ?? "").ReplaceLineEndings(" "), "%{2,}", run => run.Value.Replace("%", "%%%", StringComparison.Ordinal))
                : Regex.Replace(entity.Text ?? "", @"\\[Uu]\+([0-9A-Fa-f]{4})", CodeUnit);
            Assert.Equal(expected, Decode(written.Value(1)));
            if (entity.Kind != DwgEntityKind.Text)
                Assert.Equal(entity.Attrib!.Tag, Decode(written.Value(2)));
        }

        private void CompareInsert(DwgEntity entity, DxfEntity written)
        {
            var insert = entity.Insert!;
            Assert.Equal(BlockName(entity.BlockHeaderHandle), written.Name);
            Near(Point(insert.InsertionPoint), written.Point(10));
            Near(Point(insert.Scale), new DxfPoint(written.Double(41), written.Double(42), written.Double(43)));
            NearAngle(insert.Rotation, written.Double(50));
            Assert.Equal((insert.ColumnCount, insert.RowCount), ((int)written.Int(70, 1), (int)written.Int(71, 1)));
            Near(insert.ColumnSpacing, written.Double(44, 0));
            Near(insert.RowSpacing, written.Double(45, 0));
            var ordered = entity.Attributes.Select(a => a.Handle).Where(h => !_skipped.Contains(h)).ToArray();
            var actual = written.Children.Select(a => a.Handle!.Value).ToArray();
            Assert.Equal(ordered, actual.Take(ordered.Length));
            Assert.Equal(_attributesByOwner[entity.Handle].Where(h => !_skipped.Contains(h)).Except(ordered).Order(),
                actual.Skip(ordered.Length).Order());
            Assert.All(written.Children, a => Assert.Equal(written.Handle, a.Owner));
        }

        private static void CompareDimension(DwgDimensionData dimension, DxfEntity written)
        {
            Near(Point(dimension.DefinitionPoint), written.Point(10));
            Near(new DxfPoint(dimension.TextMidPoint.X, dimension.TextMidPoint.Y, dimension.Elevation), written.Point(11));
            Near(dimension.ActualMeasurement, written.Double(42));
            Assert.Equal(dimension.UserText, Decode(written.ValueOrNull(1) ?? ""));
            if (dimension.CurvePoint is { } curve)
            {
                Near(Point(curve), written.Point(15));
                return;
            }

            Check(13, dimension.XLine1Point);
            Check(14, dimension.XLine2Point);
            Check(15, dimension.VertexPoint ?? dimension.SecondLineStartPoint);
            if (dimension.DimensionArcPoint is { } arc)
                Near(new DxfPoint(arc.X, arc.Y, dimension.Elevation), written.Point(16));

            void Check(int code, DwgPoint3D? point)
            {
                if (point is { } value)
                    Near(Point(value), written.Point(code));
            }
        }

        private static void CompareMultiLeader(DwgMultiLeaderData leader, DxfEntity written)
        {
            // The groups between "LEADER_LINE{" and "}" hold the points of one line.
            var lines = new List<List<DxfPair>>();
            bool isInLine = false;
            foreach (var pair in written.Pairs)
            {
                if (pair.Code == 304 && pair.Value == "LEADER_LINE{")
                {
                    lines.Add([]);
                    isInLine = true;
                }
                else if (pair.Code == 305)
                    isInLine = false;
                else if (isInLine)
                    lines[^1].Add(pair);
            }

            var expected = leader.Roots.SelectMany(r => r.Lines).ToList();
            Assert.Equal(expected.Count, lines.Count);
            for (int i = 0; i < expected.Count; i++)
                Near([.. expected[i].Points.Select(Point)], new DxfRecord("LEADER_LINE", written.Line, lines[i]).Points(10));

            Near(Point(leader.ContentBasePoint), written.Point(10));
            if (leader.Text is { } text)
            {
                Near(Point(text.Location), written.Point(12));
                Assert.Equal(DecodeMText(text.Label), DecodeMText(written.Value(304)));
            }

            if (leader.Block is { } block)
            {
                Near(Point(block.Location), written.Point(15));
                Near(Point(block.Scale), written.Point(16));
            }
        }

        private static void CompareHatch(DwgHatchData hatch, DxfEntity written)
        {
            var starts = new List<DxfPoint> { new(0, 0, hatch.Elevation) };
            var ends = new List<DxfPoint>();
            var radii = new List<double>();
            var writtenLoops = HatchRecords(written.Pairs.TakeWhile(p => p.Code != 75), 92);
            Assert.Equal(hatch.Loops.Count, written.Int(91));
            Assert.Equal(hatch.Loops.Count, writtenLoops.Count);
            foreach (var (loop, writtenLoop) in hatch.Loops.Zip(writtenLoops))
            {
                Assert.Equal(loop.Vertices is not null, (writtenLoop.Int(92) & 2) != 0);
                if (loop.Vertices is { } vertices)
                {
                    starts.AddRange(vertices.Select(v => new DxfPoint(v.X, v.Y, 0)));
                    continue;
                }

                var pieces = HatchRecords(writtenLoop.Pairs, 72);
                Assert.Equal(pieces.Count, writtenLoop.Int(93));
                int next = 0;
                foreach (var edge in loop.Edges ?? [])
                {
                    Assert.InRange(next, 0, pieces.Count - 1);
                    switch (edge)
                    {
                        case DwgHatchLineEdge line:
                            Assert.Equal(1, pieces[next++].Int(72));
                            starts.Add(Point(line.Start));
                            ends.Add(Point(line.End));
                            break;
                        case DwgHatchArcEdge arc:
                            for (int n = CompareCurve(pieces, ref next, arc.StartAngleRadians, arc.EndAngleRadians,
                                arc.Radius, null, arc.IsCounterClockwise); n > 0; n--)
                            {
                                starts.Add(Point(arc.Center));
                                radii.Add(arc.Radius);
                            }

                            break;
                        case DwgHatchEllipseEdge ellipse:
                            double radius = double.Hypot(ellipse.MajorAxisEndPoint.X, ellipse.MajorAxisEndPoint.Y);
                            for (int n = CompareCurve(pieces, ref next, ellipse.StartAngleRadians, ellipse.EndAngleRadians,
                                radius, ellipse.AxisRatio, ellipse.IsCounterClockwise); n > 0; n--)
                            {
                                starts.Add(Point(ellipse.Center));
                                ends.Add(Point(ellipse.MajorAxisEndPoint));
                                radii.Add(ellipse.AxisRatio);
                            }

                            break;
                        case DwgHatchSplineEdge spline:
                            Assert.Equal(4, pieces[next++].Int(72));
                            starts.AddRange(spline.ControlPoints.Select(Point));
                            break;
                    }
                }
                Assert.Equal(pieces.Count, next);
            }
            starts.AddRange((hatch.SeedPoints ?? []).Select(Point));
            Near(starts, written.Points(10));
            Near(ends, written.Points(11));
            Near([.. hatch.Loops.SelectMany(l => l.Vertices ?? []).Select(v => v.Bulge)], PolylineLoopBulges(written));
            if (!hatch.Loops.Any(l => l.Edges?.Any(e => e is DwgHatchSplineEdge) == true))
                Near(radii, written.Doubles(40));

            static int CompareCurve(IReadOnlyList<DxfRecord> pieces, ref int next, double start, double end,
                double radius, double? ratio, bool ccw)
            {
                var first = pieces[next++];
                Assert.Equal(ratio is null ? 2 : 3, first.Int(72));
                Assert.Equal(ccw ? 1 : 0, first.Int(73));
                double from = first.Double(50), to = first.Double(51);
                double gap = PhaseGap(start, end), middle = Math.IEEERemainder(start, Math.Tau) + gap / 2;
                double chord = radius * (2 * Math.Abs(Math.Sin(gap / 2)))
                    * double.Hypot(Math.Sin(middle), (ratio ?? 1) * Math.Cos(middle));
                bool full = gap == 0 || (Math.Abs(gap) <= 1e-12 && (gap < 0 || Math.Abs(end - start) > Math.PI) && chord <= 1e-9);
                if (full)
                {
                    Assert.Equal((0d, 360d), (from, to));
                    return 1;
                }

                Assert.NotEqual((0d, 360d), (from, to));
                NearAngle(start, ParameterDegrees(from, ratio));
                double midpoint = middle + Math.PI;
                // A shared angle alone is also an ordinary join. The next edge in this loop must be
                // the other half of the same curve, including the midpoint and the original outer end. The gap does not
                // limit it: on a flat ellipse the DXF angles can be close where the parameters are not.
                if (gap < 0 && next < pieces.Count
                    && AngleMatches(midpoint, ParameterDegrees(to, ratio)))
                {
                    var continuation = pieces[next];
                    if (continuation.Int(72) == first.Int(72) && continuation.Int(73) == first.Int(73)
                        && continuation.Point(10) == first.Point(10) && continuation.Double(40) == first.Double(40)
                        && (ratio is null || continuation.Point(11) == first.Point(11))
                        && continuation.Double(50) == to && AngleMatches(end, ParameterDegrees(continuation.Double(51), ratio)))
                    {
                        next++;
                        return 2;
                    }
                }

                NearAngle(end, ParameterDegrees(to, ratio));
                return 1;
            }

            static bool AngleMatches(double radians, double degrees) =>
                Math.Abs(Math.IEEERemainder(degrees - radians * (180 / Math.PI), 360)) <= Tolerance;

            static List<DxfRecord> HatchRecords(IEnumerable<DxfPair> pairs, int startCode)
            {
                var records = new List<DxfRecord>();
                List<DxfPair>? groups = null;
                foreach (var pair in pairs)
                {
                    if (pair.Code == startCode)
                    {
                        Finish();
                        groups = [];
                    }

                    groups?.Add(pair);
                }

                Finish();
                return records;

                void Finish()
                {
                    if (groups is { Count: > 0 })
                        records.Add(new DxfRecord("HATCH boundary", groups[0].Line, groups));
                }
            }

            // DXF stores polar angles for elliptical edges; DWG stores ellipse parameters.
            // Both formats use the same reflected convention for clockwise edges.
            static double ParameterDegrees(double degrees, double? ratio)
            {
                if (ratio is not double axisRatio)
                    return degrees;

                double polar = degrees * (Math.PI / 180);
                return Math.Atan2(Math.Sin(polar), axisRatio * Math.Cos(polar)) * (180 / Math.PI);
            }
        }

        /// <summary>The bulge of every vertex of the polyline loops; 0 where the file has none.</summary>
        private static List<double> PolylineLoopBulges(DxfEntity hatch)
        {
            var bulges = new List<double>();
            bool isPolyline = false;
            foreach (var pair in hatch.Pairs)
            {
                if (pair.Code == 92) // the type of the next loop
                    isPolyline = (int.Parse(pair.Value, CultureInfo.InvariantCulture) & 2) != 0;
                else if (pair.Code == 97) // the end of its vertices or edges
                    isPolyline = false;
                else if (isPolyline && pair.Code == 10)
                    bulges.Add(0);
                else if (isPolyline && pair.Code == 42)
                    bulges[^1] = double.Parse(pair.Value, CultureInfo.InvariantCulture);
            }

            return bulges;
        }

        private void CompareHeader()
        {
            Assert.Equal("AC1021", _dxf.Header["$ACADVER"].Value(1));
            ulong seed = ulong.Parse(_dxf.Header["$HANDSEED"].Value(5), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            Assert.All(_byHandle.Keys, handle => Assert.True(handle < seed));
            if (_document.HeaderVariables is not { } header)
                return;

            var compared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, record) in _dxf.Header)
            {
                if (name is "$ACADVER" or "$HANDSEED" or "$DWGCODEPAGE")
                    continue;

                try
                {
                    if (header.Variables.TryGetValue(name, out object? value))
                        Assert.False(ShouldOmitDefault(header, name, value), "unrepresentable default was written");
                    compared.Add(CompareVariable(header, name, record));
                }
                catch (Exception exception) when (exception is Xunit.Sdk.XunitException or KeyNotFoundException)
                {
                    Assert.Fail($"{name}: {exception.Message}");
                }
            }

            // Handles name other objects, file and menu names are private, and these colours have no DXF variable.
            var missing = header.Variables
                .Where(v => !compared.Contains(v.Key) && v.Value is not ulong && !v.Key.EndsWith("_RGB", StringComparison.Ordinal))
                .Where(v => !ShouldOmitDefault(header, v.Key, v.Value))
                .Select(v => v.Key).Order(StringComparer.Ordinal);
            string unexpected = string.Join(' ', missing.Except(NotWritten, StringComparer.OrdinalIgnoreCase));
            Assert.True(unexpected.Length == 0, $"Header variables of the drawing that the file lacks: {unexpected}");
        }

        // The decoder can expose a substitute index/weight alongside a failed decode.
        // Compare only representable settings, independently of the writer's predicates.
        private static bool ShouldOmitDefault(DwgHeaderVariables header, string name, object value) => (name, value) switch
        {
            ("$CECOLOR", short index) => !header.CeColorDecoded || header.CeTrueColorRgb.HasValue || index is < 0 or > 256,
            ("$CELWEIGHT", short weight) => !header.CeLWeightDecoded || weight is not
                (-3 or -2 or -1 or 0 or 5 or 9 or 13 or 15 or 18 or 20 or 25 or 30 or 35 or 40 or 50 or 53 or 60 or 70
                or 80 or 90 or 100 or 106 or 120 or 140 or 158 or 200 or 211),
            ("$LUNITS", short units) => units is < 1 or > 5,
            ("$AUNITS", short units) => units is < 0 or > 4,
            ("$LUPREC" or "$AUPREC", short precision) => precision is < 0 or > 8,
            ("$UNITMODE", short mode) => mode is not (0 or 1),
            ("$MEASUREMENT", int system) => system is not (0 or 1),
            ("$SPLINETYPE", short type) => type is not (5 or 6),
            ("$SPLINESEGS", short segments) => segments == 0,
            ("$SURFTYPE", short type) => type is not (5 or 6 or 8),
            ("$SURFU" or "$SURFV", short density) => density is < 0 or > 200,
            ("$SURFTAB1" or "$SURFTAB2", short count) => count is < 2 or > 32766,
            ("$LTSCALE" or "$CELTSCALE" or "$TEXTSIZE" or "$TRACEWID" or "$SKETCHINC", double size)
                => !double.IsFinite(size) || size <= 0,
            ("$PLINEWID" or "$FILLETRAD" or "$CHAMFERA" or "$CHAMFERB" or "$CHAMFERC", double distance)
                => !double.IsFinite(distance) || distance < 0,
            // CHAMFERD is an angle, not a distance. A negative finite value is still written.
            ("$CHAMFERD", double angle) => !double.IsFinite(angle),
            ("$DIMJOGANG", double angle) => !double.IsFinite(angle) || angle < Math.PI / 36 || angle > Math.PI / 2,
            // $ANGBASE is written in degrees, so a radian value too large for degrees is left out.
            ("$ANGBASE", double angle) => !double.IsFinite(angle * (180 / Math.PI)),
            // Every other real-valued setting is written only when finite; NaN and infinity are left out.
            (_, double number) => !double.IsFinite(number),
            // A point is written only when all of its components are finite.
            (_, DwgPoint2D point) => !double.IsFinite(point.X) || !double.IsFinite(point.Y),
            (_, DwgPoint3D point) => !double.IsFinite(point.X) || !double.IsFinite(point.Y) || !double.IsFinite(point.Z),
            // Plot style modes are 0 to 3; by object (3) needs a variable that the reader does not decode.
            ("$CEPSNTYPE", short mode) => mode is < 0 or > 2,
            _ => false,
        };

        // The group of each setting's value, listed here independently of the writer's table.
        private static int ExpectedGroup(string name, object value) => name switch
        {
            "$ANGBASE" => 50,
            "$CECOLOR" or "$INTERFERECOLOR" => 62,
            "$CELWEIGHT" => 370,
            "$CEPSNTYPE" => 380,
            "$FINGERPRINTGUID" or "$VERSIONGUID" => 2,
            "$OBSLTYPE" or "$ENDCAPS" or "$JOINSTYLE" or "$SORTENTS" or "$INDEXCTL" or "$HIDETEXT" or "$HALOGAP"
                or "$INTERSECTIONDISPLAY" or "$DIMASSOC" or "$LOFTNORMALS" or "$LIGHTGLYPHDISPLAY" or "$TILEMODELIGHTSYNCH"
                or "$SOLIDHIST" or "$SHOWHIST" or "$DWFFRAME" or "$DGNFRAME" or "$CSHADOW" => 280,
            "$LWDISPLAY" or "$XEDIT" or "$PSTYLEMODE" or "$EXTNAMES" or "$OLESTARTUP" or "$CAMERADISPLAY" or "$XCLIPFRAME" => 290,
            _ => value switch
            {
                double or TimeSpan => 40,
                DwgPoint2D or DwgPoint3D => 10,
                string => 1,
                _ => 70,
            },
        };

        /// <summary>Returns the name of the source variable that was compared.</summary>
        private string CompareVariable(DwgHeaderVariables header, string name, DxfRecord record)
        {
            string source = name switch
            {
                "$OBSCOLOR" => "$OBSCUREDCOLOR",
                "$OBSLTYPE" => "$OBSCUREDLTYPE",
                _ => name,
            };
            switch (name)
            {
                case "$CLAYER":
                    Assert.Equal(_document.Layers.FirstOrDefault(l => l.Handle == header.Handles.CurrentLayer)?.Name ?? "0",
                        record.Value(8));
                    return source;
                case "$CELTYPE":
                    Assert.Equal(_document.Linetypes.FirstOrDefault(l => l.Handle == header.Handles.CurrentLinetype)?.Name ?? "ByLayer",
                        record.Value(6), StringComparer.OrdinalIgnoreCase);
                    return source;
                case "$TEXTSTYLE":
                    Assert.Equal(_document.TextStyles.FirstOrDefault(s => s.Handle == header.Handles.CurrentTextStyle)?.Name ?? "Standard",
                        record.Value(7), StringComparer.OrdinalIgnoreCase);
                    return source;
                case "$DIMSTYLE":
                    Assert.Equal("Standard", record.Value(2)); // dimension styles are not decoded
                    return source;
                case "$DIMTXSTY":
                    Assert.Equal(_document.TextStyles.FirstOrDefault(s => s.Handle == header.Variables[source] as ulong?)?.Name ?? "Standard",
                        Decode(record.Value(7)), StringComparer.OrdinalIgnoreCase);
                    return source;
                case "$DIMLDRBLK" or "$DIMBLK" or "$DIMBLK1" or "$DIMBLK2":
                    Assert.Equal(BlockName((ulong)header.Variables[source]), record.Value(1)); // an arrowhead block, by name
                    return source;
                case "$TDCREATE" or "$TDUCREATE" or "$TDUPDATE" or "$TDUUPDATE":
                    bool isCreation = name.EndsWith("CREATE", StringComparison.Ordinal);
                    var time = (isCreation ? header.CreatedUtc : header.ModifiedUtc)!.Value;
                    // AutoCAD counts the fraction of a Julian date from midnight: 1 January 2000 00:00 is 2451545.0.
                    // The OLE date counts days from 30 December 1899, Julian day number 2415019.
                    Near(time.ToOADate() + 2415019, record.Double(40));
                    return isCreation ? "$TDCREATE" : "$TDUPDATE";
            }

            Assert.True(header.Variables.TryGetValue(source, out object? value), "not a variable of the drawing");
            // The file must not choose how its value is read: each setting is written in exactly its own groups.
            int group = ExpectedGroup(name, value);
            int[] groups = value switch
            {
                DwgPoint2D => [group, group + 10],
                DwgPoint3D => [group, group + 10, group + 20],
                _ => [group],
            };
            Assert.Equal(groups, record.Pairs.Select(pair => pair.Code));

            switch (value)
            {
                case double radians when name == "$ANGBASE":
                    NearAngle(radians, record.Double(50));
                    break;
                case double number:
                    Near(number, record.Double(40));
                    break;
                case TimeSpan duration:
                    Near(duration.TotalDays, record.Double(40));
                    break;
                case DwgPoint2D point:
                    Near(Point(point), record.Point(10));
                    break;
                case DwgPoint3D point:
                    Near(Point(point), record.Point(10));
                    break;
                case string text:
                    Assert.Equal(text, Decode(record.Pairs[0].Value));
                    break;
                case DwgInsUnits units:
                    // AC1021 has no US survey units.
                    Assert.Equal(units <= DwgInsUnits.Parsecs ? (long)units : 0, record.Int(70));
                    break;
                default:
                    long stored = Convert.ToInt64(value, CultureInfo.InvariantCulture);
                    // $XCLIPFRAME is a switch in AC1021; 2, shown but not plotted, came later.
                    Assert.Equal(name == "$XCLIPFRAME" ? stored == 1 ? 1 : 0 : stored, record.Int(record.Pairs[0].Code));
                    break;
            }

            return source;
        }

        private void CompareLayers()
        {
            var records = ByHandle("LAYER");
            foreach (var layer in _document.Layers)
            {
                var record = records[layer.Handle];
                AssertName(layer.Name, record);
                Assert.Equal((layer.IsOff, layer.ColorIndex), (record.Int(62) < 0, (int)Math.Abs(record.Int(62))));
                Assert.Equal((layer.IsFrozen, layer.IsFrozenInNewViewports, layer.IsLocked),
                    ((record.Int(70) & 1) != 0, (record.Int(70) & 2) != 0, (record.Int(70) & 4) != 0));
                Assert.Equal(layer.TrueColorRgb, (uint?)OptionalInt(record, 420));
                Assert.Equal(layer.IsPlottable, record.Int(290, 1) == 1);
                Assert.Equal(layer.LineWeight >= 0 ? layer.LineWeight : -3, record.Int(370));
            }

            // A table has layer 0, and every layer of the drawing keeps a record, whatever its name.
            bool hasZero = _document.Layers.Any(l => l.Name.Trim() == "0");
            Assert.Equal(_document.Layers.Count + (hasZero ? 0 : 1), records.Count);
        }

        private void CompareLinetypes()
        {
            var records = ByHandle("LTYPE");
            foreach (var linetype in _document.Linetypes)
            {
                if (!records.TryGetValue(linetype.Handle, out var record))
                {
                    // A table holds each built-in linetype once, so a second record of one is merged with it.
                    Assert.Contains(linetype.Name.ToUpperInvariant(), (string[])["BYBLOCK", "BYLAYER", "CONTINUOUS"]);
                    continue;
                }

                Assert.Equal(linetype.Name.Trim(), Decode(record.Name), StringComparer.OrdinalIgnoreCase);
                Assert.Equal(linetype.Description, Decode(record.Value(3)));
                Assert.Equal(linetype.Dashes.Count, record.Int(73));
                Near(linetype.Dashes.Count == 0 ? 0 : linetype.PatternLength, record.Double(40));
                Near([.. linetype.Dashes.Select(d => d.Length)], record.Doubles(49));
            }

            Assert.Equal(_document.Linetypes.Select(l => l.Name.Trim()).Concat(["ByBlock", "ByLayer", "Continuous"])
                .Distinct(StringComparer.OrdinalIgnoreCase).Count(), records.Count);
        }

        private void CompareTextStyles()
        {
            var records = ByHandle("STYLE");
            foreach (var style in _document.TextStyles)
            {
                var record = records[style.Handle];
                Assert.Equal(style.IsShapeFile ? "" : style.Name.Trim(), Decode(record.Name));
                Near(Math.Max(0, style.FixedHeight), record.Double(40));
                Near(style.WidthFactor > 0 ? style.WidthFactor : 1, record.Double(41));
                NearAngle(style.ObliqueAngleRadians, record.Double(50));
                Assert.Equal((style.IsBackward, style.IsUpsideDown), ((record.Int(71) & 2) != 0, (record.Int(71) & 4) != 0));
                Assert.Equal((style.IsShapeFile, style.IsVertical), ((record.Int(70) & 1) != 0, (record.Int(70) & 4) != 0));
                Assert.Equal(style.FontFile, Decode(record.Value(3)));
                Assert.Equal(style.BigFontFile, Decode(record.Value(4)));
            }

            bool hasStandard = _document.TextStyles.Any(s => !s.IsShapeFile && s.Name.Equals("Standard", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(_document.TextStyles.Count + (hasStandard ? 0 : 1), records.Count);
        }

        private void CompareBlocks()
        {
            var records = _blockRecords.Value;
            var blocks = _blocks.Values;
            int missingSpaces = new[] { DwgSpace.Model, DwgSpace.Paper }.Count(s => blocks.All(b => b.Space != s));
            Assert.Equal(blocks.Count + missingSpaces, records.Count);
            Assert.Equal(records.Values.Select(r => r.Name).Order(StringComparer.Ordinal),
                _dxf.Blocks.Keys.Order(StringComparer.Ordinal));

            var sectionEntities = _dxf.Entities.ToLookup(e => e.Owner);
            var continuations = _secondPieces.Values.ToHashSet();
            foreach (var source in blocks)
            {
                string name = records[source.Handle].Name;
                if (source.Space == DwgSpace.Model)
                    Assert.Equal("*Model_Space", name);
                else if (source.Space == DwgSpace.Paper)
                    Assert.StartsWith("*Paper_Space", name, StringComparison.Ordinal);
                else
                    // The record of an anonymous block has no number; the file needs one.
                    Assert.StartsWith(source.Name.Trim(), Decode(name), StringComparison.OrdinalIgnoreCase);

                var block = _dxf.Blocks[name];
                Assert.Equal(source.Handle, block.Begin.Owner);
                if (source.Space == DwgSpace.BlockDefinition)
                    Near(Point(source.BasePoint), block.Begin.Point(10));

                // The entities of model space and the active sheet are in the ENTITIES section, the rest in the block.
                var content = block.Entities.Count > 0 ? block.Entities : [.. sectionEntities[source.Handle]];
                var owned = source.OwnedEntityHandles
                    .Where(h => !_skipped.Contains(h) && _sourceEntities.TryGetValue(h, out var e) && !IsPartOfAnother(e)
                        && e.Kind != DwgEntityKind.Attrib)
                    .ToList();
                if (owned.Count > 0)
                {
                    var sourceOrder = content.Where(e => !continuations.Contains(e)).Select(e => e.Handle!.Value);
                    // The owner list establishes the prefix; other retained entities are checked separately.
                    Assert.Equal(owned, sourceOrder.Take(owned.Count));
                }
            }
        }

        private string BlockName(ulong? record) => _blockRecords.Value[record!.Value].Name;

        private Dictionary<ulong, DxfRecord> ByHandle(string table) => _dxf.Records(table).ToDictionary(r => r.Handle!.Value);

        private static long? OptionalInt(DxfRecord record, int code) => record.Has(code) ? record.Int(code) : null;

        // DXF names are unique whatever their case, so a second record with a name of the drawing gets a number.
        private static void AssertName(string source, DxfRecord record)
        {
            string written = Decode(record.Name);
            if (!written.Equals(source.Trim(), StringComparison.OrdinalIgnoreCase))
                Assert.Matches($"(?i)^{Regex.Escape(source.Trim())}_[0-9]+$", written);
        }

        private static List<(double X, double Y, double Bulge)> Vertices(double[] geometry) =>
            [.. Enumerable.Range(0, (geometry.Length - 2) / 3).Select(i => (geometry[2 + 3 * i], geometry[3 + 3 * i], geometry[4 + 3 * i]))];

        // Group 10 starts a vertex; the bulge (42) follows only when it is not zero.
        private static List<(double X, double Y, double Bulge)> LightweightVertices(DxfRecord record)
        {
            var points = record.Points(10);
            var vertices = points.Select(p => (p.X, p.Y, Bulge: 0.0)).ToList();
            int vertex = -1;
            foreach (var pair in record.Pairs)
            {
                if (pair.Code == 10)
                    vertex++;
                else if (pair.Code == 42)
                    vertices[vertex] = (vertices[vertex].X, vertices[vertex].Y, double.Parse(pair.Value, CultureInfo.InvariantCulture));
            }

            return vertices;
        }
    }

    // DXF writes a control character as a caret and a letter, and a caret as "^ ".
    private static string Decode(string value)
    {
        var text = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] == '^' && i + 1 < value.Length)
            {
                char next = value[++i];
                text.Append(next == ' ' ? '^' : (char)(next - 0x40));
            }
            else
                text.Append(value[i]);
        }

        return Unescape(text.ToString());
    }

    // A character outside the basic multilingual plane is written as the escapes of its two UTF-16 units.
    private static string Unescape(string value) => Regex.Replace(value, @"\\U\+(D[89A-F][0-9A-F]{2})", CodeUnit);

    // The writer decodes the \U+ escapes of MTEXT; after an escaped backslash the same characters are plain text.
    private static string DecodeMText(string value) => Decode(Regex.Replace(value, @"\\\\|\\[Uu]\+([0-9A-Fa-f]{4})",
        match => match.Groups[1].Success ? CodeUnit(match) : match.Value));

    private static string CodeUnit(Match escape) =>
        ((char)ushort.Parse(escape.Groups[1].ValueSpan, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString();

    private static DxfPoint Point(double[] geometry, int at) => new(geometry[at], geometry[at + 1], geometry[at + 2]);

    private static DxfPoint Point(DwgPoint3D point) => new(point.X, point.Y, point.Z);

    private static DxfPoint Point(DwgPoint2D point) => new(point.X, point.Y, 0);

    private static DxfPoint Unit(DxfPoint v)
    {
        // Scaled first: the squares of very large or very small components overflow or vanish.
        double scale = Math.Max(Math.Abs(v.X), Math.Max(Math.Abs(v.Y), Math.Abs(v.Z)));
        double x = v.X / scale, y = v.Y / scale, z = v.Z / scale;
        double length = Math.Sqrt(x * x + y * y + z * z);
        return new(x / length, y / length, z / length);
    }

    private static double PhaseGap(double from, double to)
    {
        from = Math.IEEERemainder(from, Math.Tau);
        to = Math.IEEERemainder(to, Math.Tau);
        double gap = to - from;
        return gap > Math.PI ? (to - Math.PI) - (from + Math.PI)
            : gap < -Math.PI ? (to + Math.PI) - (from - Math.PI)
            : gap;
    }

    private static void Near(double expected, double actual) =>
        Assert.True(Math.Abs(expected - actual) <= Tolerance * Math.Max(1, Math.Abs(expected)),
            string.Create(CultureInfo.InvariantCulture, $"expected {expected:R}, read {actual:R}"));

    private static void NearAngle(double radians, double degrees) =>
        Near(0, Math.IEEERemainder(degrees - radians * (180 / Math.PI), 360));

    private static void Near(DxfPoint expected, DxfPoint actual)
    {
        Near(expected.X, actual.X);
        Near(expected.Y, actual.Y);
        Near(expected.Z, actual.Z);
    }

    private static void Near(IReadOnlyList<double> expected, IReadOnlyList<double> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (int i = 0; i < expected.Count; i++)
            Near(expected[i], actual[i]);
    }

    private static void Near(IReadOnlyList<DxfPoint> expected, IReadOnlyList<DxfPoint> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (int i = 0; i < expected.Count; i++)
            Near(expected[i], actual[i]);
    }

    private static void Near(List<(double X, double Y, double Bulge)> expected, List<(double X, double Y, double Bulge)> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            Near(expected[i].X, actual[i].X);
            Near(expected[i].Y, actual[i].Y);
            Near(expected[i].Bulge, actual[i].Bulge);
        }
    }

    // Decoded header variables that the file leaves out: menu and plot style file names, variables that AC1021 files do
    // not have, and those of later releases.
    private static readonly string[] NotWritten =
    [
        "$MENUNAME", "$CMLSTYLE",
        "$FACETRES", "$ISOLINES", "$PELLIPSE", "$TEXTQLTY", "$TSTACKALIGN", "$TSTACKSIZE",
        "$DIMTXTDIRECTION", "$DIMMZF", "$DIMMZS", "$DIMALTMZF", "$DIMALTMZS", "$REQUIREDVERSIONS",
    ];
}
