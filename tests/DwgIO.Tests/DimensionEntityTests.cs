using System.Text.Json;
using DwgIO.Internal.Parsing;
using DwgIO.Json;
using DwgIO.Model;
using DwgIO.Scene;
using IOScene;
using Xunit;
using static DwgIO.Internal.Parsing.EntityDecoder;

namespace DwgIO.Tests;

/// <summary>DIMENSION variants: synthetic records of every supported release, their JSON and authored drawings.</summary>
public class DimensionEntityTests
{
    private const ulong StyleHandle = 0x3C4;
    private const ulong BlockHandle = 0x1A2B;
    private const string UserText = "about <>";

    private static readonly int[] Years = [2004, 2010, 2013, 2018];

    /// <summary>JSON members every dimension has after the shared ones, by variant.</summary>
    private static readonly Dictionary<DimensionVariant, string> VariantJson = new()
    {
        [DimensionVariant.Ordinate] = """ "isOrdinateX":true """,
        [DimensionVariant.Linear] = """ "extensionLineAngleRadians":0.51,"rotationRadians":0.52 """,
        [DimensionVariant.Aligned] = """ "extensionLineAngleRadians":0.51 """,
        [DimensionVariant.Angular3Point] = """ "vertexPoint":[51,52,53] """,
        [DimensionVariant.Angular2Line] = """ "secondLineStartPoint":[51,52,53],"dimensionArcPoint":[61,62] """,
        [DimensionVariant.Radius] = """ "curvePoint":[51,52,53],"leaderLength":4.5 """,
        [DimensionVariant.Diameter] = """ "curvePoint":[51,52,53],"leaderLength":4.5 """,
        [DimensionVariant.ArcLength] = """
            "vertexPoint":[51,52,53],"isPartialArc":true,"arcStartAngleRadians":0.61,"arcEndAngleRadians":0.62,
            "hasArcLeader":true,"arcLeaderPoint1":[71,72,73],"arcLeaderPoint2":[81,82,83]
            """,
    };

    public static TheoryData<string, int> VariantsAndYears
    {
        get
        {
            var data = new TheoryData<string, int>();
            foreach (string variant in Enum.GetNames<DimensionVariant>())
            {
                foreach (int year in Years)
                {
                    data.Add(variant, year);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(VariantsAndYears))]
    public void EveryStoredFieldIsDecoded(string variantName, int year)
    {
        var variant = Enum.Parse<DimensionVariant>(variantName);

        var entity = Decode(Record(variant, year));

        Assert.Equal(DwgEntityKind.Dimension, entity.Kind);
        Assert.Null(entity.Geometry);
        Assert.Equal(UserText, entity.Text);
        Assert.Equal(BlockHandle, entity.BlockHeaderHandle);
        Assert.Equivalent(Expected(variant, year), entity.Dimension, strict: true);
    }

    [Theory]
    [MemberData(nameof(VariantsAndYears))]
    public void TheBodyEndsWhereTheRecordSaysItEnds(string variantName, int year)
    {
        var variant = Enum.Parse<DimensionVariant>(variantName);
        var record = Record(variant, year);
        var (reader, strings) = record.OpenBody();

        DecodeDimension(reader, strings, variant, year, out _);

        Assert.Equal(record.BodyEndBit, reader.PositionBit);
        Assert.Equal(strings.BodyEndBit, reader.PositionBit);
    }

    [Theory]
    [MemberData(nameof(VariantsAndYears))]
    public void ABodyWithoutItsLastFieldIsRejected(string variantName, int year)
    {
        var record = Record(Enum.Parse<DimensionVariant>(variantName), year, omitLastField: true);

        var error = Assert.Throws<DwgException>(() => Decode(record));

        Assert.Contains("crosses the end of the record body", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(VariantsAndYears))]
    public void JsonHasEveryStoredField(string variantName, int year)
    {
        var variant = Enum.Parse<DimensionVariant>(variantName);
        var expected = Expected(variant, year);
        string points = $""" "xLine1Point":{Json(expected.XLine1Point!.Value)}, """
            + (expected.XLine2Point is { } second ? $""" "xLine2Point":{Json(second)}, """ : "");
        string arrows = year >= 2007 ? """ "flipArrow1":true,"flipArrow2":false, """ : "";

        string json = DimensionJson(Decode(Record(variant, year)), out var messages);

        Assert.Equal(Compact($$"""
            {"userText":"{{UserText}}","actualMeasurement":12.345679,"textMidPoint":[1.5,2.5],
            "definitionPoint":[41,42,43],"flags":9,
            "elevation":3.123456789,"extrusion":[0,0.6,0.8],{{points}}
            "textRotationRadians":0.11,"horizontalDirectionRadians":0.12,"blockScale":[2,3,4],
            "blockRotationRadians":0.13,"blockInsertionPoint":[7.5,8.5],
            "attachmentPoint":5,"lineSpacingStyle":2,"lineSpacingFactor":1.25,{{arrows}}
            "styleHandle":"3C4","blockHandle":"1A2B",{{VariantJson[variant]}}}
            """), Compact(json));
        Assert.Empty(messages);
    }

    [Fact]
    public void JsonWritesZeroAndFalseButNoAbsentHandles()
    {
        var entity = Entity(new DwgDimensionData { IsOrdinateX = false, FlipArrow1 = false, LeaderLength = 0 });

        using var json = JsonDocument.Parse(DimensionJson(entity, out _));

        var dimension = json.RootElement;
        Assert.False(dimension.GetProperty("isOrdinateX").GetBoolean());
        Assert.False(dimension.GetProperty("flipArrow1").GetBoolean());
        Assert.Equal(0, dimension.GetProperty("leaderLength").GetDouble());
        Assert.False(dimension.TryGetProperty("flipArrow2", out _));
        Assert.False(dimension.TryGetProperty("styleHandle", out _));
        Assert.False(dimension.TryGetProperty("blockHandle", out _));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(0)]
    [InlineData(-12.3456789)]
    public void JsonDistinguishesNonFiniteMeasurementsFromZero(double measurement)
    {
        var entity = Entity(new DwgDimensionData
        {
            ActualMeasurement = measurement,
            Elevation = double.NaN,
        });

        using var json = JsonDocument.Parse(DimensionJson(entity, out var messages));
        var actual = json.RootElement.GetProperty("actualMeasurement");
        if (double.IsFinite(measurement))
        {
            Assert.Equal(Math.Round(measurement, 6), actual.GetDouble());
        }
        else
        {
            Assert.Equal(JsonValueKind.Null, actual.ValueKind);
        }

        int count = double.IsFinite(measurement) ? 1 : 2;
        Assert.Equal($"entity 2F: {count} non-finite dimension value(s) written as null", Assert.Single(messages));
    }

    [Fact]
    public void JsonReportsNonFiniteValuesOnce()
    {
        var entity = Entity(new DwgDimensionData
        {
            Elevation = double.NaN,
            VertexPoint = new DwgPoint3D(1, double.PositiveInfinity, 3),
            ArcEndAngleRadians = double.NegativeInfinity,
        });

        using var json = JsonDocument.Parse(DimensionJson(entity, out var messages));

        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("elevation").ValueKind);
        Assert.Equal("[1,null,3]", json.RootElement.GetProperty("vertexPoint").GetRawText());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("arcEndAngleRadians").ValueKind);
        Assert.Equal("entity 2F: 3 non-finite dimension value(s) written as null", Assert.Single(messages));
    }

    [Fact]
    public void OnlyTheArcDimensionClassIsDecoded()
    {
        // The same bytes under another class name, among them the unsupported jogged radius dimension.
        var record = Record(DimensionVariant.ArcLength, 2018);
        foreach (string className in (string[])["LARGE_RADIAL_DIMENSION", "SOME_CLASS"])
        {
            var entity = record.Decode(className);

            Assert.Equal(DwgEntityKind.Unknown, entity.Kind);
            Assert.Null(entity.Dimension);
            Assert.Null(entity.BlockHeaderHandle);
        }
    }

    [Theory]
    [InlineData("dimensions-ac1018.dwg")]
    [InlineData("dimensions-ac1024.dwg")]
    [InlineData("dimensions-ac1027.dwg")]
    [InlineData("dimensions-ac1032.dwg")]
    public void AuthoredDrawingsGiveTheAuthoredDimensions(string fileName)
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing(fileName));
        bool hasArrowFlips = doc.Version.Year >= 2007;

        Assert.DoesNotContain(doc.Diagnostics, d => d.StartsWith("entity", StringComparison.Ordinal));
        var entities = doc.Entities.Where(e => e.Kind == DwgEntityKind.Dimension).ToArray();
        Assert.Equal(
            [
                "DIMENSION_ORDINATE", "DIMENSION_LINEAR", "DIMENSION_ALIGNED", "DIMENSION_ANG3PT",
                "DIMENSION_ANG2LN", "DIMENSION_RADIUS", "DIMENSION_DIAMETER", "ARC_DIMENSION",
            ],
            entities.Select(e => e.TypeName));

        DwgDimensionData[] variants =
        [
            new() { DefinitionPoint = new(1, 2, 3), XLine1Point = new(4, 5, 6), XLine2Point = new(7, 8, 9), IsOrdinateX = true },
            new()
            {
                XLine1Point = new(11, 12, 13), XLine2Point = new(14, 15, 16), DefinitionPoint = new(17, 18, 19),
                ExtensionLineAngleRadians = 0.5, RotationRadians = 0.75,
            },
            new()
            {
                XLine1Point = new(21, 22, 23), XLine2Point = new(24, 25, 26), DefinitionPoint = new(27, 28, 29),
                ExtensionLineAngleRadians = 0.625,
            },
            new()
            {
                DefinitionPoint = new(31, 32, 33), XLine1Point = new(34, 35, 36), XLine2Point = new(37, 38, 39),
                VertexPoint = new(30, 31, 30),
            },
            new()
            {
                DimensionArcPoint = new(41, 42), XLine1Point = new(43, 44, 45), XLine2Point = new(46, 47, 48),
                SecondLineStartPoint = new(49, 50, 51), DefinitionPoint = new(52, 54, 53),
            },
            new() { DefinitionPoint = new(61, 62, 63), XLine1Point = new(64, 65, 66), CurvePoint = new(64, 65, 66), LeaderLength = 2.5 },
            new() { XLine1Point = new(71, 72, 73), CurvePoint = new(71, 72, 73), DefinitionPoint = new(74, 75, 76), LeaderLength = 3.5 },
            new()
            {
                DefinitionPoint = new(81, 82, 83), XLine1Point = new(84, 85, 86), XLine2Point = new(87, 88, 89),
                VertexPoint = new(90, 91, 92), IsPartialArc = true, ArcStartAngleRadians = 0.375, ArcEndAngleRadians = 1.375,
                HasArcLeader = true, ArcLeaderPoint1 = new(93, 94, 95), ArcLeaderPoint2 = new(96, 97, 98),
            },
        ];
        for (int i = 0; i < variants.Length; i++)
        {
            int n = i + 1;
            var actual = Assert.IsType<DwgDimensionData>(entities[i].Dimension);
            var styleHandle = Assert.NotNull(actual.StyleHandle);
            Assert.Equal("DIMSTYLE", Assert.Single(doc.Objects, o => o.Handle == styleHandle).TypeName);
            Assert.True(actual.ActualMeasurement > 0); // computed by the writer

            var expected = WithCommon(variants[i], new DwgDimensionData
            {
                UserText = $"size {n}",
                ActualMeasurement = actual.ActualMeasurement,
                TextMidPoint = new(100 + n, 200 + n),
                Elevation = 0.5,
                Flags = actual.Flags,
                TextRotationRadians = 0.125 * n,
                HorizontalDirectionRadians = 0.0625 * n,
                BlockInsertionPoint = new(300 + n, 400 + n),
                AttachmentPoint = n,
                LineSpacingStyle = 2,
                LineSpacingFactor = 1 + 0.25 * n,
                FlipArrow1 = hasArrowFlips ? n % 2 == 1 : null,
                FlipArrow2 = hasArrowFlips ? n % 2 == 0 : null,
                StyleHandle = styleHandle,
            });
            Assert.Equivalent(expected, actual, strict: true);

            // The block of dimension n holds one line at x = n.
            var block = Assert.Single(doc.Blocks, b => b.Handle == entities[i].BlockHeaderHandle);
            var line = Assert.Single(doc.Entities, e => e.Kind == DwgEntityKind.Line && e.OwnerHandle == block.Handle);
            Assert.Equal([n, 0, 0, n, n, 0], Assert.IsType<double[]>(line.Geometry));
        }

        using var stream = new MemoryStream();
        DwgJsonExporter.Write(doc, stream, DwgJsonExportOptions.Default);
        using var json = JsonDocument.Parse(stream.ToArray());
        var written = json.RootElement.GetProperty("entities").EnumerateArray()
            .Where(e => e.TryGetProperty("dimension", out _)).Select(e => e.GetProperty("dimension")).ToArray();
        Assert.Equal(8, written.Length);
        Assert.Equal([49, 50, 51], written[4].GetProperty("secondLineStartPoint").EnumerateArray().Select(v => v.GetDouble()));
        Assert.Equal(1.375, written[7].GetProperty("arcEndAngleRadians").GetDouble());
    }

    [Fact]
    public void AnArcDimensionIsDrawnFromItsBlock()
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing("dimensions-ac1032.dwg"));

        var scene = DwgSceneReader.Read(doc, new DwgSceneOptions { LengthUnit = "m", ModelKey = "dimensions" });

        // One line per dimension block, at x = 1 to 8; the arc length dimension is the last one.
        double[] positions = [.. scene.Document.Geometries.Where(g => g.Topology == SceneTopology.Lines).Select(g => g.Vertices[0].X).Order()];
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8], positions);
    }

    private static DwgEntity Decode(EntityRecord record) =>
        record.Decode(record.TypeCode >= 500 ? ArcDimensionClass : null);

    /// <summary>Writes a dimension with a different value in every field.</summary>
    private static EntityRecord Record(DimensionVariant variant, int year, bool omitLastField = false)
    {
        var builder = new EntityRecordBuilder(year, variant == DimensionVariant.ArcLength ? (ushort)507 : (ushort)variant);
        var w = builder.Body;
        if (year >= 2010)
        {
            w.WriteRawByte(0); // class version
        }

        Doubles(0, 0.6, 0.8); // extrusion
        w.WriteRawDouble(1.5); // text midpoint
        w.WriteRawDouble(2.5);
        Doubles(3.123456789); // elevation
        w.WriteRawByte(9); // flags
        builder.AddString(UserText);
        Doubles(0.11, 0.12, 2, 3, 4, 0.13); // text rotation, horizontal direction, block scale and rotation
        w.WritePackedShortRaw(5); // attachment point
        w.WritePackedShortRaw(2); // line spacing style
        Doubles(1.25, 12.3456789); // line spacing factor, measurement
        if (year >= 2007)
        {
            w.WriteBits(0b010, 3); // unknown bit, first and second arrow flip
        }

        w.WriteRawDouble(7.5); // block insertion point
        w.WriteRawDouble(8.5);

        // Group 10 is (41, 42, 43), 13 is (21, 22, 23), 14 is (31, 32, 33) and 15 is (51, 52, 53).
        switch (variant)
        {
            case DimensionVariant.Ordinate:
                Doubles(41, 42, 43, 21, 22, 23, 31, 32, 33);
                if (!omitLastField)
                {
                    w.WriteRawByte(1);
                }

                break;
            case DimensionVariant.Linear:
                Last(21, 22, 23, 31, 32, 33, 41, 42, 43, 0.51, 0.52);
                break;
            case DimensionVariant.Aligned:
                Last(21, 22, 23, 31, 32, 33, 41, 42, 43, 0.51);
                break;
            case DimensionVariant.Angular3Point:
                Last(41, 42, 43, 21, 22, 23, 31, 32, 33, 51, 52, 53);
                break;
            case DimensionVariant.Angular2Line:
                w.WriteRawDouble(61);
                w.WriteRawDouble(62);
                Last(21, 22, 23, 31, 32, 33, 51, 52, 53, 41, 42, 43);
                break;
            case DimensionVariant.Radius:
                Last(41, 42, 43, 51, 52, 53, 4.5);
                break;
            case DimensionVariant.Diameter:
                Last(51, 52, 53, 41, 42, 43, 4.5);
                break;
            case DimensionVariant.ArcLength:
                Doubles(41, 42, 43, 21, 22, 23, 31, 32, 33, 51, 52, 53);
                w.WriteBit(true);
                Doubles(0.61, 0.62);
                w.WriteBit(true);
                Last(71, 72, 73, 81, 82, 83);
                break;
        }

        return builder.AddHandle(5, StyleHandle).AddHandle(5, BlockHandle).Build();

        void Last(params double[] values) => Doubles(omitLastField ? values[..^1] : values);

        void Doubles(params double[] values)
        {
            foreach (double value in values)
            {
                w.WriteTwoBits(0);
                w.WriteRawDouble(value);
            }
        }
    }

    private static DwgDimensionData Expected(DimensionVariant variant, int year)
    {
        DwgPoint3D p13 = new(21, 22, 23);
        DwgPoint3D p14 = new(31, 32, 33);
        DwgPoint3D p15 = new(51, 52, 53);
        DwgDimensionData specific = variant switch
        {
            DimensionVariant.Ordinate => new() { XLine1Point = p13, XLine2Point = p14, IsOrdinateX = true },
            DimensionVariant.Linear => new() { XLine1Point = p13, XLine2Point = p14, ExtensionLineAngleRadians = 0.51, RotationRadians = 0.52 },
            DimensionVariant.Aligned => new() { XLine1Point = p13, XLine2Point = p14, ExtensionLineAngleRadians = 0.51 },
            DimensionVariant.Angular3Point => new() { XLine1Point = p13, XLine2Point = p14, VertexPoint = p15 },
            DimensionVariant.Angular2Line => new()
            {
                XLine1Point = p13, XLine2Point = p14, SecondLineStartPoint = p15, DimensionArcPoint = new(61, 62),
            },
            DimensionVariant.Radius or DimensionVariant.Diameter => new() { XLine1Point = p15, CurvePoint = p15, LeaderLength = 4.5 },
            DimensionVariant.ArcLength => new()
            {
                XLine1Point = p13, XLine2Point = p14, VertexPoint = p15, IsPartialArc = true, ArcStartAngleRadians = 0.61,
                ArcEndAngleRadians = 0.62, HasArcLeader = true, ArcLeaderPoint1 = new(71, 72, 73), ArcLeaderPoint2 = new(81, 82, 83),
            },
            _ => throw new ArgumentOutOfRangeException(nameof(variant)),
        };
        return WithCommon(specific, new DwgDimensionData
        {
            UserText = UserText,
            ActualMeasurement = 12.3456789,
            TextMidPoint = new(1.5, 2.5),
            Elevation = 3.123456789,
            Extrusion = new(0, 0.6, 0.8),
            Flags = 9,
            TextRotationRadians = 0.11,
            HorizontalDirectionRadians = 0.12,
            BlockScale = new(2, 3, 4),
            BlockRotationRadians = 0.13,
            BlockInsertionPoint = new(7.5, 8.5),
            AttachmentPoint = 5,
            LineSpacingStyle = 2,
            LineSpacingFactor = 1.25,
            FlipArrow1 = year >= 2007 ? true : null,
            FlipArrow2 = year >= 2007 ? false : null,
            StyleHandle = StyleHandle,
        }, new DwgPoint3D(41, 42, 43));
    }

    /// <summary>Joins the variant-specific fields of one object with the shared fields of another.</summary>
    private static DwgDimensionData WithCommon(DwgDimensionData specific, DwgDimensionData common, DwgPoint3D? definitionPoint = null) => new()
    {
        UserText = common.UserText,
        ActualMeasurement = common.ActualMeasurement,
        TextMidPoint = common.TextMidPoint,
        Elevation = common.Elevation,
        Extrusion = common.Extrusion,
        Flags = common.Flags,
        TextRotationRadians = common.TextRotationRadians,
        HorizontalDirectionRadians = common.HorizontalDirectionRadians,
        BlockScale = common.BlockScale,
        BlockRotationRadians = common.BlockRotationRadians,
        BlockInsertionPoint = common.BlockInsertionPoint,
        AttachmentPoint = common.AttachmentPoint,
        LineSpacingStyle = common.LineSpacingStyle,
        LineSpacingFactor = common.LineSpacingFactor,
        FlipArrow1 = common.FlipArrow1,
        FlipArrow2 = common.FlipArrow2,
        StyleHandle = common.StyleHandle,
        DefinitionPoint = definitionPoint ?? specific.DefinitionPoint,
        XLine1Point = specific.XLine1Point,
        XLine2Point = specific.XLine2Point,
        IsOrdinateX = specific.IsOrdinateX,
        ExtensionLineAngleRadians = specific.ExtensionLineAngleRadians,
        RotationRadians = specific.RotationRadians,
        VertexPoint = specific.VertexPoint,
        SecondLineStartPoint = specific.SecondLineStartPoint,
        DimensionArcPoint = specific.DimensionArcPoint,
        CurvePoint = specific.CurvePoint,
        LeaderLength = specific.LeaderLength,
        IsPartialArc = specific.IsPartialArc,
        ArcStartAngleRadians = specific.ArcStartAngleRadians,
        ArcEndAngleRadians = specific.ArcEndAngleRadians,
        HasArcLeader = specific.HasArcLeader,
        ArcLeaderPoint1 = specific.ArcLeaderPoint1,
        ArcLeaderPoint2 = specific.ArcLeaderPoint2,
    };

    private static DwgEntity Entity(DwgDimensionData dimension) => new()
    {
        Handle = 0x2F, TypeCode = 0x15, TypeName = "DIMENSION_LINEAR", Kind = DwgEntityKind.Dimension, Dimension = dimension,
    };

    private static string DimensionJson(DwgEntity entity, out List<string> messages)
    {
        var header = new DwgFileHeader
        {
            Version = DwgVersionInfo.FromMagic("AC1032"u8.ToArray()),
            MaintenanceVersion = 0,
            PreviewOffset = 0,
            Codepage = 30,
        };
        var received = new List<string>();
        using var stream = new MemoryStream();
        DwgJsonExporter.Write(new DwgDocument("dimension.dwg", header, [entity]), stream,
            new DwgJsonExportOptions { Indented = false, ReportDiagnostic = received.Add });
        messages = received;
        using var json = JsonDocument.Parse(stream.ToArray());
        return json.RootElement.GetProperty("entities")[0].GetProperty("dimension").GetRawText();
    }

    private static string Json(DwgPoint3D point) => JsonSerializer.Serialize((double[])[point.X, point.Y, point.Z]);

    private static string Compact(string json)
    {
        using var document = JsonDocument.Parse(json);
        return JsonSerializer.Serialize(document.RootElement);
    }
}
