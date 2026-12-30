using System.Text.Json;
using DwgIO.Internal.Parsing;
using DwgIO.Json;
using DwgIO.Model;
using DwgIO.Scene;
using IOScene;
using Xunit;

namespace DwgIO.Tests;

/// <summary>HATCH boundaries and pattern data: synthetic records of every supported release, their JSON and authored drawings.</summary>
public class HatchBoundaryTests
{
    private const ushort HatchCode = 0x4E;

    public static TheoryData<int> Years => new() { 2004, 2010, 2013, 2018 };

    public static TheoryData<string> Fixtures => new()
    {
        "hatches-ac1018.dwg", "hatches-ac1024.dwg", "hatches-ac1027.dwg", "hatches-ac1032.dwg",
    };

    [Theory]
    [MemberData(nameof(Years))]
    public void EveryStoredFieldIsDecoded(int year)
    {
        var messages = new List<string>();

        var entity = FullRecord(year).Decode(report: messages.Add);

        Assert.Equal(DwgEntityKind.Hatch, entity.Kind);
        Assert.Null(entity.Geometry);
        Assert.Empty(messages);
        var hatch = Assert.IsType<DwgHatchData>(entity.Hatch);
        Assert.Equal(3, hatch.Loops.Count);
        Assert.Equivalent(ExpectedFull(year, hatch.Loops), hatch, strict: true);
        Assert.Equal(
            [typeof(DwgHatchLineEdge), typeof(DwgHatchArcEdge), typeof(DwgHatchEllipseEdge), typeof(DwgHatchSplineEdge), typeof(DwgHatchSplineEdge)],
            hatch.Loops[0].Edges!.Select(edge => edge.GetType()));
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void TheBodyEndsWhereTheRecordSaysItEnds(int year)
    {
        foreach (var record in (EntityRecord[])[FullRecord(year), Hatch(year, solid: true, w => Square(w, 0, 10, 1)).Build()])
        {
            var (reader, strings) = record.OpenBody();

            EntityDecoder.DecodeHatch(reader, strings, year, report: null, out _);

            Assert.Equal(record.BodyEndBit, strings.BodyEndBit);
            Assert.Equal(record.BodyEndBit, reader.PositionBit);
        }
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void ASolidFillHasNoPattern(int year)
    {
        var hatch = Decode(Hatch(year, solid: true, w => Square(w, 0, 10, 1), pixelSize: null));

        Assert.True(hatch.IsSolidFill);
        Assert.Equal(1, hatch.PatternType);
        Assert.Null(hatch.IsDouble);
        Assert.Null(hatch.PatternLines);
        Assert.Null(hatch.PixelSize);
        Assert.Equal([new(81, 82)], hatch.SeedPoints!);
    }

    // Start, middle and end of a quarter turn. The angles of a clockwise edge are stored mirrored.
    [Theory]
    [InlineData(true, 0, 90, 5, 0, 0, 5)]
    [InlineData(true, 90, 180, 0, 5, -5, 0)]
    [InlineData(true, 270, 360, 0, -5, 5, 0)]
    [InlineData(false, 0, 90, 5, 0, 0, -5)]
    [InlineData(false, 270, 360, 0, 5, 5, 0)]
    public void ArcEdgesAreSampledInTheirDirection(
        bool counterClockwise, double start, double end, double startX, double startY, double endX, double endY)
    {
        double startAngle = double.DegreesToRadians(start), endAngle = double.DegreesToRadians(end);
        foreach (bool ellipse in (bool[])[false, true])
        {
            var hatch = Decode(Hatch(2018, solid: true, w =>
            {
                Int(w, 1);
                Int(w, 1);
                Int(w, 1);
                w.WriteRawByte(ellipse ? (byte)3 : (byte)2);
                Raw(w, 100, 200);
                if (ellipse)
                {
                    // The major axis points up, so parameter 0 is at (0, 10) and a quarter turn at (-5, 0).
                    Raw(w, 0, 10);
                    Doubles(w, 0.5, startAngle, endAngle);
                }
                else
                {
                    Doubles(w, 5, startAngle, endAngle);
                }

                w.WriteBit(counterClockwise);
                Int(w, 0);
            }));

            var points = Assert.Single(hatch.Loops).Points;
            var expected = (DwgPoint2D[])[new(startX, startY), new(endX, endY)];
            if (ellipse)
            {
                expected = Array.ConvertAll(expected, p => new DwgPoint2D(-p.Y, 2 * p.X));
            }

            Near(new(100 + expected[0].X, 200 + expected[0].Y), points[0]);
            Near(new(100 + expected[1].X, 200 + expected[1].Y), points[^1]);

            // Halfway along a quarter turn the parameter is 45 degrees from both ends.
            double half = Math.Sqrt(0.5);
            var middle = points[points.Count / 2];
            if (points.Count % 2 == 1)
            {
                Near(new(100 + half * (expected[0].X + expected[1].X), 200 + half * (expected[0].Y + expected[1].Y)), middle);
            }
            else
            {
                Assert.True((middle.X - 100) * (expected[0].X + expected[1].X) + (middle.Y - 200) * (expected[0].Y + expected[1].Y) > 0);
            }
        }
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void APolylinePathKeepsItsBulges(int year)
    {
        var hatch = Decode(Hatch(year, solid: true, w =>
        {
            Int(w, 2);
            PolylinePath(w, flags: 3, closed: true, handles: 0, new(0, 0, 1), new(10, 0, 0), new(10, 10, 0));
            PolylinePath(w, flags: 2, closed: false, handles: 0, new(1, 1, 0), new(2, 1, -1), new(2, 3, 0));
        }));

        Assert.Equal([new(0, 0, 1), new(10, 0, 0), new(10, 10, 0)], hatch.Loops[0].Vertices!);
        Assert.Null(hatch.Loops[0].Edges);
        Assert.True(hatch.Loops[0].IsClosed);
        Assert.Contains(hatch.Loops[0].Points, p => Math.Abs(p.X - 5) < 1e-9 && Math.Abs(p.Y + 5) < 1e-9); // semicircle below the chord
        Assert.Equal([new(1, 1, 0), new(2, 1, -1), new(2, 3, 0)], hatch.Loops[1].Vertices!);
        Assert.False(hatch.Loops[1].IsClosed);
        Assert.Equal(new DwgPoint2D(1, 1), hatch.Loops[1].Points[0]);
        Assert.Equal(new DwgPoint2D(2, 3), hatch.Loops[1].Points[^1]);
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void NestedLoopsKeepTheirOrderAndFillAlternately(int year)
    {
        var entity = Hatch(year, solid: true, w =>
        {
            Int(w, 3);
            SquarePath(w, 0, 10, 1);
            SquarePath(w, 2, 8, 16);
            SquarePath(w, 4, 6, 0);
        }, style: 0).Build().Decode();

        Assert.Equal([1u, 16u, 0u], entity.Hatch!.Loops.Select(loop => loop.Flags));
        Assert.Equal([new(0, 0), new(2, 2), new(4, 4)], entity.Hatch.Loops.Select(loop => ((DwgHatchLineEdge)loop.Edges![0]).Start));
        var scene = DwgSceneReader.Read(Document(entity), new DwgSceneOptions { LengthUnit = "m", ModelKey = "hatch" });
        var fill = Assert.Single(scene.Document.Geometries, g => g.Topology == SceneTopology.Triangles);
        double area = 0;
        for (int i = 0; i < fill.Indices.Count; i += 3)
        {
            var (a, b, c) = (fill.Vertices[fill.Indices[i]], fill.Vertices[fill.Indices[i + 1]], fill.Vertices[fill.Indices[i + 2]]);
            area += Math.Abs((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) / 2;
        }

        Assert.Equal(100 - 36 + 4, area, precision: 9);
    }

    [Fact]
    public void ATruncatedTailKeepsTheStyleItRead()
    {
        EntityRecordBuilder Nested(Action<RecordBitWriter>? tail) => Hatch(2018, solid: true, w =>
        {
            Int(w, 2);
            SquarePath(w, 0, 10, 1);
            SquarePath(w, 2, 8, 16);
        }, tail: tail, style: 2);

        var control = Nested(null).Build().Decode();
        var messages = new List<string>();
        var truncated = Nested(w => Short(w, 2)).Build().Decode(report: messages.Add);

        Assert.StartsWith("HATCH fields after the boundary were not read completely: ", Assert.Single(messages), StringComparison.Ordinal);
        Assert.Equal(2, truncated.Hatch!.Style);
        Assert.Null(truncated.Hatch.PatternType);
        Assert.Equal(100, HatchFillArea(control), precision: 9);
        Assert.Equal(HatchFillArea(control), HatchFillArea(truncated), precision: 9);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(255)]
    public void AnUnknownEdgeTypeIsRejected(byte type)
    {
        var builder = Hatch(2018, solid: true, w =>
        {
            Int(w, 1);
            Int(w, 1);
            Int(w, 1);
            w.WriteRawByte(type);
            Raw(w, 1, 2, 3, 4);
            Int(w, 0);
        });

        var error = Assert.Throws<DwgException>(() => builder.Build().Decode());

        Assert.Contains($"edge type {type} is unknown", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("HATCH gradient color")]
    [InlineData("HATCH path")]
    [InlineData("HATCH boundary edge")]
    [InlineData("HATCH polyline vertex")]
    [InlineData("HATCH spline knot")]
    [InlineData("HATCH spline control point")]
    [InlineData("HATCH spline fit point")]
    public void ACountThatCannotFitInTheBoundaryIsRejected(string what)
    {
        // The first count is below every cap but too large for the record, the second is above the caps.
        foreach (uint count in (uint[])[900, uint.MaxValue])
        {
            uint Count(string name) => name == what ? count : 0;
            var builder = Hatch(2018, solid: true, w =>
            {
                Int(w, what == "HATCH path" ? count : 1);
                if (what == "HATCH polyline vertex")
                {
                    Int(w, 2);
                    w.WriteBits(0b11, 2);
                    Int(w, count);
                }
                else
                {
                    Int(w, 0);
                    Int(w, what == "HATCH boundary edge" ? count : 1);
                    w.WriteRawByte(4);
                    Int(w, 3);
                    w.WriteBits(0, 2);
                    Int(w, Count("HATCH spline knot"));
                    Int(w, Count("HATCH spline control point"));
                    Int(w, Count("HATCH spline fit point"));
                }

                Int(w, 0);
            }, gradientColors: Count("HATCH gradient color"));

            var error = Assert.Throws<DwgException>(() => builder.Build().Decode());

            Assert.StartsWith($"{what} count ({count})", error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ABoundaryPastTheEndOfTheBodyIsRejected()
    {
        // The last field of the boundary, the reference count, is missing; what follows belongs to the strings.
        var builder = Hatch(2018, solid: true, w =>
        {
            Int(w, 1);
            Int(w, 1);
            Int(w, 1);
            w.WriteRawByte(1);
            Raw(w, 1, 2, 3, 4);
        }, tail: _ => { });

        var error = Assert.Throws<DwgException>(() => builder.Build().Decode());

        Assert.Contains("HATCH boundary crosses the end of the record body", error.Message, StringComparison.Ordinal);
    }

    public static TheoryData<string, int> DamagedTails
    {
        get
        {
            var data = new TheoryData<string, int>();
            foreach (string damage in (string[])["style", "pattern", "lines", "dashes", "pixel", "seeds"])
            {
                foreach (int year in (int[])[2004, 2018])
                {
                    data.Add(damage, year);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(DamagedTails))]
    public void ADamagedTailKeepsTheBoundaryAndTheFieldsBeforeIt(string damage, int year)
    {
        string[] order = ["style", "pattern", "lines", "dashes", "pixel", "seeds"];
        int damaged = Array.IndexOf(order, damage);
        var builder = Hatch(year, solid: false, w =>
        {
            Int(w, 1);
            SquarePath(w, 0, 10, 5, handles: 1);
        }, tail: w =>
        {
            if (damaged == 0) return;
            Short(w, 1);
            Short(w, 2);
            if (damaged == 1) return;
            Doubles(w, 0.25, 3);
            w.WriteBit(true);
            Short(w, damaged == 2 ? (ushort)60000 : (ushort)1);
            if (damaged == 2) return;
            Doubles(w, 0.5, 1, 2, 3, 4);
            Short(w, damaged == 3 ? (ushort)60000 : (ushort)0);
            if (damaged is 3 or 4) return;
            Doubles(w, 0.125);
            Int(w, 7);
            Raw(w, 1, 2);
        }).AddHandle(5, 0x123);
        var messages = new List<string>();

        var entity = builder.Build().Decode(report: messages.Add);

        Assert.StartsWith("HATCH fields after the boundary were not read completely: ", Assert.Single(messages), StringComparison.Ordinal);
        var hatch = entity.Hatch!;
        var loop = Assert.Single(hatch.Loops);
        Assert.Equal([new(0, 0), new(10, 0), new(10, 10), new(0, 10), new(0, 0)], loop.Points);
        Assert.Equal([0x123ul], loop.BoundaryHandles!);
        Assert.Equal(damaged > 0 ? 1 : 0, hatch.Style);
        Assert.Equal(damaged > 0 ? 2 : null, hatch.PatternType);
        Assert.Equal(damaged > 1 ? 0.25 : 0, hatch.AngleRadians);
        Assert.Equal(damaged > 1 ? 3 : 1, hatch.ScaleSpacing);
        Assert.Equal(damaged > 1 ? true : null, hatch.IsDouble);
        Assert.Equal(damaged > 3, hatch.PatternLines is not null);
        Assert.Equal(damaged > 4 ? 0.125 : null, hatch.PixelSize);
        Assert.Null(hatch.SeedPoints);

        using var json = JsonDocument.Parse(HatchJson(entity, out _));
        Assert.Equal(damaged > 1, json.RootElement.TryGetProperty("angleRadians", out _));
        Assert.False(json.RootElement.TryGetProperty("seedPoints", out _));
    }

    [Fact]
    public void ADamagedTailIsReportedByTheDocument()
    {
        var record = Hatch(2018, solid: true, w => Square(w, 0, 10, 1), tail: _ => { }).Build();
        var stream = new RecordBitWriter();
        stream.WriteRecord(payload =>
        {
            foreach (byte b in record.Payload)
            {
                payload.WriteRawByte(b);
            }
        }, handleSizeBytes: 3);

        var doc = PolylineVertexOrderTests.OpenSyntheticObjectStream(stream);

        Assert.Single(Assert.Single(doc.Entities).Hatch!.Loops);
        Assert.Single(doc.Diagnostics, d => d.Contains("HATCH fields after the boundary", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void BoundaryReferencesThatDoNotFitAreReported(int year)
    {
        var builder = Hatch(year, solid: true, w =>
        {
            Int(w, 2);
            SquarePath(w, 0, 10, 1, handles: 2);
            SquarePath(w, 2, 8, 1, handles: 1000);
        }).AddHandle(4, 0x123).AddHandle(4, 0x124).AddHandle(4, 0x125);
        var messages = new List<string>();

        var hatch = builder.Build().Decode(report: messages.Add).Hatch!;

        Assert.Equal([0x123ul, 0x124ul], hatch.Loops[0].BoundaryHandles!);
        Assert.Null(hatch.Loops[1].BoundaryHandles);
        Assert.Equal("HATCH boundary object references were not read completely.", Assert.Single(messages));
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void AnInvalidBoundaryReferenceIsReported(int year)
    {
        static EntityRecord Record(int year, byte code, ulong value) => Hatch(year, solid: true, w =>
        {
            Int(w, 2);
            SquarePath(w, 0, 10, 1, handles: 2);
            SquarePath(w, 2, 8, 1, handles: 1);
        }, associative: true).AddHandle(code, value).AddHandle(5, 0xA2).AddHandle(5, 0xA3).Build();
        var messages = new List<string>();

        var hatch = Record(year, 7, 0xA1).Decode(report: messages.Add).Hatch!; // an unassigned reference code

        Assert.Equal("HATCH boundary object references were not read completely.", Assert.Single(messages));
        Assert.Null(hatch.Loops[0].BoundaryHandles);
        Assert.Equal([0xA3ul], hatch.Loops[1].BoundaryHandles!);
        Assert.All(hatch.Loops, loop => Assert.Equal(5, loop.Points.Count));
        messages.Clear();

        var withNull = Record(year, 5, 0).Decode(report: messages.Add).Hatch!;

        Assert.Empty(messages);
        Assert.Equal([0ul, 0xA2ul], withNull.Loops[0].BoundaryHandles!);
    }

    [Fact]
    public void ADegeneratePathKeepsItsPlaceButIsNotDrawn()
    {
        static void EmptyPath(RecordBitWriter w, uint handles)
        {
            Int(w, 1);
            Int(w, 0); // no edges
            Int(w, handles);
        }

        var mixed = Hatch(2018, solid: true, w =>
        {
            Int(w, 3);
            EmptyPath(w, 1);
            SquarePath(w, 0, 10, 1, handles: 1);
            PolylinePath(w, flags: 3, closed: true, handles: 0, new DwgHatchVertex(5, 5, 0));
        }).AddHandle(4, 0x123).AddHandle(4, 0x124).Build().Decode();
        var plain = Hatch(2018, solid: true, w => Square(w, 0, 10, 1)).Build().Decode();
        var empty = Hatch(2018, solid: true, w =>
        {
            Int(w, 1);
            EmptyPath(w, 0);
        }).Build().Decode();

        Assert.Equal([0, 5, 1], mixed.Hatch!.Loops.Select(loop => loop.Points.Count));
        Assert.Equal([0x123ul], mixed.Hatch.Loops[0].BoundaryHandles!);
        Assert.Equal([0x124ul], mixed.Hatch.Loops[1].BoundaryHandles!);
        Assert.Empty(mixed.Hatch.Loops[2].BoundaryHandles!);
        Assert.Equal(PathData(plain), PathData(mixed));

        var messages = new List<string>();
        using var svg = new MemoryStream();
        DwgSvgExporter.Write(Document(empty), svg, new DwgSvgOptions { ReportDiagnostic = messages.Add });
        Assert.DoesNotContain(messages, m => m.Contains("HATCH", StringComparison.Ordinal));
        Assert.Empty(DwgSceneReader.Read(Document(empty), new DwgSceneOptions { ModelKey = "hatch" }).Document.Geometries);

        static string PathData(DwgEntity entity)
        {
            using var stream = new MemoryStream();
            DwgSvgExporter.Write(Document(entity), stream);
            stream.Position = 0;
            var path = Assert.Single(System.Xml.Linq.XDocument.Load(stream).Descendants(), e => e.Name.LocalName == "path");
            return (string)path.Attribute("d")!;
        }
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void JsonHasEveryStoredField(int year)
    {
        string fit = year >= 2010
            ? """ "fitPoints":[[61,62],[63,64]],"startTangent":[0.65,0.66],"endTangent":[0.67,0.68] """
            : """ "fitPoints":[] """;

        string json = HatchJson(FullRecord(year).Decode(), out var messages);

        Assert.Equal(Compact($$"""
            {"patternName":"TEST","isSolidFill":false,"isAssociative":true,"style":1,"elevation":3.123457,"loopCount":3,
            "extrusion":[0,0.6,0.8],
            "patternType":2,"angleRadians":0.71,"scaleSpacing":2.123456789,"isDouble":true,
            "patternLines":[
              {"angleRadians":0.72,"basePoint":[73,74],"offset":[75,76],"dashLengths":[1.5,-0.5,0]},
              {"angleRadians":0.77,"basePoint":[78,79],"offset":[80,81],"dashLengths":[]}],
            "pixelSize":0.0625,"seedPoints":[[81,82],[83,84]],
            "loops":[
              {"flags":5,"isClosed":true,"edges":[
                {"kind":"line","start":[11,12],"end":[13,14]},
                {"kind":"arc","center":[21,22],"radius":23.123456789,"startAngleRadians":0.24,"endAngleRadians":0.25,"isCounterClockwise":true},
                {"kind":"ellipse","center":[31,32],"majorAxisEndPoint":[33,34],"axisRatio":0.35,"startAngleRadians":0.36,"endAngleRadians":0.37,"isCounterClockwise":false},
                {"kind":"spline","degree":2,"isRational":true,"isPeriodic":false,"knots":[0,0,0,4,4,4],
                 "controlPoints":[[41,42],[43,44],[45,46]],"weights":[1.5,2.5,3.5],{{fit}}},
                {"kind":"spline","degree":1,"isRational":false,"isPeriodic":true,"knots":[0,0,1,1],
                 "controlPoints":[[51,52],[53,54]],"fitPoints":[]}],
               "boundaryHandles":["123","1A2B"]},
              {"flags":18,"isClosed":false,"vertices":[[1,2,0.5],[3,4,0],[5,6,-0.25]],"boundaryHandles":[]},
              {"flags":2,"isClosed":true,"vertices":[[7,8,0],[9,10,0]],"boundaryHandles":["124"]}]}
            """), Compact(json));
        Assert.Empty(messages);
    }

    [Fact]
    public void JsonOfASolidFillHasNoPatternMembers()
    {
        var entity = Hatch(2018, solid: true, w => Square(w, 0, 1, 1)).Build().Decode();

        using var json = JsonDocument.Parse(HatchJson(entity, out _));

        Assert.Equal(
            ["patternName", "isSolidFill", "isAssociative", "style", "elevation", "loopCount", "extrusion", "patternType", "seedPoints", "loops"],
            json.RootElement.EnumerateObject().Select(member => member.Name));
    }

    [Fact]
    public void JsonWritesThePlaneNormal()
    {
        var entity = Hatch(2018, solid: true, w => Square(w, 0, 1, 1), tilted: true).Build().Decode();

        using var json = JsonDocument.Parse(HatchJson(entity, out var messages));

        Assert.Equal("[0,0.6,0.8]", json.RootElement.GetProperty("extrusion").GetRawText());
        Assert.Empty(messages);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(0)]
    [InlineData(-12.3456789)]
    public void JsonDistinguishesNonFiniteElevationFromZero(double elevation)
    {
        var entity = new DwgEntity
        {
            Handle = 0x50, TypeCode = 0x4E, TypeName = "HATCH", Kind = DwgEntityKind.Hatch,
            Hatch = new DwgHatchData { Elevation = elevation, Extrusion = new(0, double.NaN, 1) },
        };

        using var json = JsonDocument.Parse(HatchJson(entity, out var messages));
        var actual = json.RootElement.GetProperty("elevation");
        if (double.IsFinite(elevation))
        {
            Assert.Equal(Math.Round(elevation, 6), actual.GetDouble());
        }
        else
        {
            Assert.Equal(JsonValueKind.Null, actual.ValueKind);
        }

        int count = double.IsFinite(elevation) ? 1 : 2;
        Assert.Equal($"entity 50: {count} non-finite hatch value(s) written as null", Assert.Single(messages));
    }

    [Fact]
    public void JsonReportsNonFiniteValuesOnce()
    {
        var entity = Hatch(2018, solid: true, w =>
        {
            Int(w, 2);
            Int(w, 1);
            Int(w, 1);
            w.WriteRawByte(1);
            Raw(w, double.NaN, 2, 3, double.PositiveInfinity);
            Int(w, 0);
            PolylinePath(w, flags: 2, closed: true, handles: 0, new(1, 1, double.NegativeInfinity), new(2, 2, 0));
        }).Build().Decode();

        using var json = JsonDocument.Parse(HatchJson(entity, out var messages));

        var loops = json.RootElement.GetProperty("loops");
        Assert.Equal("[null,2]", loops[0].GetProperty("edges")[0].GetProperty("start").GetRawText());
        Assert.Equal("[1,1,null]", loops[1].GetProperty("vertices")[0].GetRawText());
        Assert.Equal("entity 50: 3 non-finite hatch value(s) written as null", Assert.Single(messages));
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void AuthoredDrawingsGiveTheAuthoredHatches(string fileName)
    {
        var doc = DwgDocument.Open(TestFiles.PublicDrawing(fileName));
        bool hasFitPoints = doc.Version.Year >= 2010;

        Assert.DoesNotContain(doc.Diagnostics, d => d.StartsWith("entity", StringComparison.Ordinal));
        var hatches = doc.Entities.Where(e => e.Kind == DwgEntityKind.Hatch).Select(e => e.Hatch!).ToArray();
        Assert.Equal(2, hatches.Length);
        ulong Handle(DwgEntityKind kind) => Assert.Single(doc.Entities, e => e.Kind == kind).Handle;

        var edges = hatches[0];
        Assert.Equivalent(new DwgHatchData
        {
            PatternName = "Lines_Test",
            IsAssociative = true,
            Style = 1,
            Elevation = 1.5,
            PatternType = 2,
            AngleRadians = 0.375,
            ScaleSpacing = 2.5,
            IsDouble = true,
            PatternLines =
            [
                new(0.5, new(1.25, 2.25), new(-3.25, 4.25), [1.5, -0.5, 0, -0.75]),
                new(0.625, new(5.25, 6.25), new(7.25, -8.25), []),
            ],
            PixelSize = 0.0625,
            SeedPoints = [new(1, 5), new(3, 4)],
            Loops =
            [
                new()
                {
                    Flags = 5,
                    Points = edges.Loops[0].Points,
                    Edges =
                    [
                        new DwgHatchLineEdge(new(0, 0), new(10, 0)),
                        new DwgHatchArcEdge(new(10, 5), 5, -Math.PI / 2, Math.PI / 2, true),
                        new DwgHatchLineEdge(new(10, 10), new(0, 10)),
                        new DwgHatchEllipseEdge(new(0, 5), new(0, 5), 0.25, 0, Math.PI, false),
                    ],
                    BoundaryHandles = [Handle(DwgEntityKind.Line), Handle(DwgEntityKind.Arc)],
                },
                new()
                {
                    Flags = 16,
                    Points = edges.Loops[1].Points,
                    Edges =
                    [
                        new DwgHatchSplineEdge(
                            2, false, false, [0, 0, 0, 1, 1, 1], [new(4, 4), new(6, 8), new(8, 4)], null,
                            hasFitPoints ? [new(4, 4), new(6, 6), new(8, 4)] : [],
                            hasFitPoints ? new(0.25, 0.5) : null, hasFitPoints ? new(0.75, -0.5) : null),
                        new DwgHatchLineEdge(new(8, 4), new(4, 4)),
                    ],
                    BoundaryHandles = [],
                },
                new()
                {
                    Flags = 0,
                    Points = edges.Loops[2].Points,
                    Edges =
                    [
                        new DwgHatchSplineEdge(
                            2, true, true, [0, 0, 0, 2, 2, 2], [new(5, 2), new(6, 3), new(7, 2)], [1, 0.5, 2], [], null, null),
                        new DwgHatchArcEdge(new(6, 2), 1, 0, Math.PI, false),
                    ],
                    BoundaryHandles = [Handle(DwgEntityKind.Circle)],
                },
            ],
        }, edges, strict: true);

        // The clockwise ellipse closes the outline through the inside, at (1.25, 5).
        Assert.Contains(edges.Loops[0].Points, p => Math.Abs(p.X - 1.25) < 1e-9 && Math.Abs(p.Y - 5) < 1e-9);
        Near(new(0, 0), edges.Loops[0].Points[^1]);

        var nested = hatches[1];
        Assert.True(nested.IsSolidFill);
        Assert.Equal(new DwgPoint3D(0, 0.6, 0.8), nested.Extrusion);
        Assert.Equal(2.5, nested.Elevation);
        Assert.Null(nested.PatternLines);
        Assert.Equal([new(21, 1)], nested.SeedPoints!);
        Assert.Equal([3u, 18u, 2u], nested.Loops.Select(loop => loop.Flags));
        Assert.All(nested.Loops, loop => Assert.Null(loop.Edges));
        Assert.Equal([new(20, 20, 0.5), new(40, 20, 0), new(40, 40, -0.25), new(20, 40, 0)], nested.Loops[0].Vertices!);
        Assert.Equal([new(24, 24, 0), new(36, 24, 0), new(36, 36, 0), new(24, 36, 0)], nested.Loops[1].Vertices!);
        Assert.Equal([new(28, 28, 0), new(32, 28, 0), new(32, 32, 0), new(28, 32, 0)], nested.Loops[2].Vertices!);

        using var stream = new MemoryStream();
        DwgJsonExporter.Write(doc, stream, DwgJsonExportOptions.Default);
        using var json = JsonDocument.Parse(stream.ToArray());
        var written = json.RootElement.GetProperty("entities").EnumerateArray()
            .Where(e => e.TryGetProperty("hatch", out _)).Select(e => e.GetProperty("hatch")).ToArray();
        Assert.Equal(
            ["line", "arc", "line", "ellipse"],
            written[0].GetProperty("loops")[0].GetProperty("edges").EnumerateArray().Select(e => e.GetProperty("kind").GetString()));
        Assert.Equal(3, written[1].GetProperty("loops").GetArrayLength());
        Assert.Equal([0, 0.6, 0.8], written[1].GetProperty("extrusion").EnumerateArray().Select(v => v.GetDouble()));
    }

    /// <summary>A pattern hatch with all edge kinds, two polyline paths and a different value in every field.</summary>
    private static EntityRecord FullRecord(int year) => Hatch(year, solid: false, w =>
    {
        Int(w, 3);
        Int(w, 5); // external, derived
        Int(w, 5);
        w.WriteRawByte(1);
        Raw(w, 11, 12, 13, 14);
        w.WriteRawByte(2);
        Raw(w, 21, 22);
        Doubles(w, 23.123456789, 0.24, 0.25);
        w.WriteBit(true);
        w.WriteRawByte(3);
        Raw(w, 31, 32, 33, 34);
        Doubles(w, 0.35, 0.36, 0.37);
        w.WriteBit(false);

        w.WriteRawByte(4);
        Int(w, 2);
        w.WriteBits(0b10, 2); // rational, not periodic
        Int(w, 6);
        Int(w, 3);
        Doubles(w, 0, 0, 0, 4, 4, 4);
        for (int i = 0; i < 3; i++)
        {
            Raw(w, 41 + 2 * i, 42 + 2 * i);
            Doubles(w, 1.5 + i);
        }

        if (year >= 2010)
        {
            Int(w, 2);
            Raw(w, 61, 62, 63, 64, 0.65, 0.66, 0.67, 0.68);
        }

        w.WriteRawByte(4);
        Int(w, 1);
        w.WriteBits(0b01, 2); // not rational, periodic
        Int(w, 4);
        Int(w, 2);
        Doubles(w, 0, 0, 1, 1);
        Raw(w, 51, 52, 53, 54);
        if (year >= 2010)
        {
            Int(w, 0); // without fit points there are no tangents either
        }

        Int(w, 2); // boundary references
        PolylinePath(w, flags: 18, closed: false, handles: 0, new(1, 2, 0.5), new(3, 4, 0), new(5, 6, -0.25));
        PolylinePath(w, flags: 2, closed: true, handles: 1, new(7, 8, 0), new(9, 10, 0));
    }, tail: w =>
    {
        Short(w, 1);
        Short(w, 2);
        Doubles(w, 0.71, 2.123456789);
        w.WriteBit(true);
        Short(w, 2);
        Doubles(w, 0.72, 73, 74, 75, 76);
        Short(w, 3);
        Doubles(w, 1.5, -0.5, 0);
        Doubles(w, 0.77, 78, 79, 80, 81);
        Short(w, 0);
        Doubles(w, 0.0625);
        Int(w, 2);
        Raw(w, 81, 82, 83, 84);
    }, associative: true, tilted: true).AddHandle(4, 0x123).AddHandle(4, 0x1A2B).AddHandle(4, 0x124).Build();

    private static DwgHatchData ExpectedFull(int year, IReadOnlyList<DwgHatchLoop> actual) => new()
    {
        PatternName = "TEST",
        IsAssociative = true,
        Style = 1,
        Elevation = 3.123456789,
        Extrusion = new(0, 0.6, 0.8),
        PatternType = 2,
        AngleRadians = 0.71,
        ScaleSpacing = 2.123456789,
        IsDouble = true,
        PatternLines =
        [
            new(0.72, new(73, 74), new(75, 76), [1.5, -0.5, 0]),
            new(0.77, new(78, 79), new(80, 81), []),
        ],
        PixelSize = 0.0625,
        SeedPoints = [new(81, 82), new(83, 84)],
        Loops =
        [
            new()
            {
                Flags = 5,
                Points = actual[0].Points,
                Edges =
                [
                    new DwgHatchLineEdge(new(11, 12), new(13, 14)),
                    new DwgHatchArcEdge(new(21, 22), 23.123456789, 0.24, 0.25, true),
                    new DwgHatchEllipseEdge(new(31, 32), new(33, 34), 0.35, 0.36, 0.37, false),
                    new DwgHatchSplineEdge(
                        2, true, false, [0, 0, 0, 4, 4, 4], [new(41, 42), new(43, 44), new(45, 46)], [1.5, 2.5, 3.5],
                        year >= 2010 ? [new(61, 62), new(63, 64)] : [],
                        year >= 2010 ? new(0.65, 0.66) : null, year >= 2010 ? new(0.67, 0.68) : null),
                    new DwgHatchSplineEdge(1, false, true, [0, 0, 1, 1], [new(51, 52), new(53, 54)], null, [], null, null),
                ],
                BoundaryHandles = [0x123, 0x1A2B],
            },
            new()
            {
                Flags = 18,
                IsClosed = false,
                Points = actual[1].Points,
                Vertices = [new(1, 2, 0.5), new(3, 4, 0), new(5, 6, -0.25)],
                BoundaryHandles = [],
            },
            new()
            {
                Flags = 2,
                Points = actual[2].Points,
                Vertices = [new(7, 8, 0), new(9, 10, 0)],
                BoundaryHandles = [0x124],
            },
        ],
    };

    /// <summary>Starts a hatch record.</summary>
    /// <param name="year">Release.</param>
    /// <param name="solid">Whether the solid flag is set.</param>
    /// <param name="paths">Writes the path count and the paths.</param>
    /// <param name="tail">Writes the fields after the paths instead of the default ones of a solid fill.</param>
    /// <param name="style">Style in the default tail.</param>
    /// <param name="pixelSize">Pixel size in the default tail; needs a path with flag 4.</param>
    /// <param name="associative">Whether the associative flag is set.</param>
    /// <param name="tilted">Whether the hatch has its own plane.</param>
    /// <param name="gradientColors">Declared number of gradient colours; none are written.</param>
    private static EntityRecordBuilder Hatch(
        int year,
        bool solid,
        Action<RecordBitWriter> paths,
        Action<RecordBitWriter>? tail = null,
        ushort style = 1,
        double? pixelSize = null,
        bool associative = false,
        bool tilted = false,
        uint gradientColors = 0)
    {
        var builder = new EntityRecordBuilder(year, HatchCode);
        var w = builder.Body;
        Int(w, 0); // no gradient
        Int(w, 0);
        Doubles(w, 0, 0);
        Int(w, 0);
        Doubles(w, 0);
        Int(w, gradientColors);
        builder.AddString("");
        Doubles(w, 3.123456789); // elevation
        Doubles(w, tilted ? [0, 0.6, 0.8] : [0, 0, 1]);
        builder.AddString("TEST");
        w.WriteBit(solid);
        w.WriteBit(associative);
        paths(w);
        if (tail is not null)
        {
            tail(w);
            return builder;
        }

        Short(w, style);
        Short(w, 1);
        if (pixelSize is double size)
        {
            Doubles(w, size);
        }

        Int(w, 1);
        Raw(w, 81, 82);
        return builder;
    }

    private static DwgHatchData Decode(EntityRecordBuilder builder)
    {
        var messages = new List<string>();
        var entity = builder.Build().Decode(report: messages.Add);
        Assert.Empty(messages);
        return Assert.IsType<DwgHatchData>(entity.Hatch);
    }

    private static void Square(RecordBitWriter w, double min, double max, uint flags)
    {
        Int(w, 1);
        SquarePath(w, min, max, flags);
    }

    private static void SquarePath(RecordBitWriter w, double min, double max, uint flags, uint handles = 0)
    {
        Int(w, flags);
        Int(w, 4);
        foreach (double[] line in (double[][])[[min, min, max, min], [max, min, max, max], [max, max, min, max], [min, max, min, min]])
        {
            w.WriteRawByte(1);
            Raw(w, line);
        }

        Int(w, handles);
    }

    private static void PolylinePath(RecordBitWriter w, uint flags, bool closed, uint handles, params DwgHatchVertex[] vertices)
    {
        bool hasBulges = vertices.Any(v => v.Bulge != 0);
        Int(w, flags);
        w.WriteBit(hasBulges);
        w.WriteBit(closed);
        Int(w, (uint)vertices.Length);
        foreach (var vertex in vertices)
        {
            Raw(w, vertex.X, vertex.Y);
            if (hasBulges)
            {
                Doubles(w, vertex.Bulge);
            }
        }

        Int(w, handles);
    }

    private static void Short(RecordBitWriter w, ushort value) => w.WritePackedShortRaw(value);

    private static void Int(RecordBitWriter w, uint value)
    {
        w.WriteTwoBits(0);
        w.WriteRawUInt32(value);
    }

    private static void Raw(RecordBitWriter w, params double[] values)
    {
        foreach (double value in values)
        {
            w.WriteRawDouble(value);
        }
    }

    private static void Doubles(RecordBitWriter w, params double[] values)
    {
        foreach (double value in values)
        {
            w.WriteTwoBits(0);
            w.WriteRawDouble(value);
        }
    }

    private static void Near(DwgPoint2D expected, DwgPoint2D actual)
    {
        Assert.Equal(expected.X, actual.X, tolerance: 1e-9);
        Assert.Equal(expected.Y, actual.Y, tolerance: 1e-9);
    }

    private static double HatchFillArea(DwgEntity entity)
    {
        var scene = DwgSceneReader.Read(Document(entity), new DwgSceneOptions { LengthUnit = "m", ModelKey = "hatch" });
        var fill = Assert.Single(scene.Document.Geometries, g => g.Topology == SceneTopology.Triangles);
        double area = 0;
        for (int i = 0; i < fill.Indices.Count; i += 3)
        {
            var (a, b, c) = (fill.Vertices[fill.Indices[i]], fill.Vertices[fill.Indices[i + 1]], fill.Vertices[fill.Indices[i + 2]]);
            area += Math.Abs((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) / 2;
        }

        return area;
    }

    /// <summary>Puts the decoded hatch into model space; the record itself belongs to a block.</summary>
    private static DwgDocument Document(DwgEntity entity) => new("hatch.dwg", new DwgFileHeader
    {
        Version = DwgVersionInfo.FromMagic("AC1032"u8.ToArray()),
        MaintenanceVersion = 0,
        PreviewOffset = 0,
        Codepage = 30,
    },
    [
        new DwgEntity { Handle = entity.Handle, TypeCode = entity.TypeCode, TypeName = entity.TypeName, Kind = entity.Kind, Hatch = entity.Hatch },
    ]);

    private static string HatchJson(DwgEntity entity, out List<string> messages)
    {
        var received = new List<string>();
        using var stream = new MemoryStream();
        DwgJsonExporter.Write(Document(entity), stream, new DwgJsonExportOptions { Indented = false, ReportDiagnostic = received.Add });
        messages = received;
        using var json = JsonDocument.Parse(stream.ToArray());
        return json.RootElement.GetProperty("entities")[0].GetProperty("hatch").GetRawText();
    }

    private static string Compact(string json)
    {
        using var document = JsonDocument.Parse(json);
        return JsonSerializer.Serialize(document.RootElement);
    }
}
