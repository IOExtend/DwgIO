using System.Text.Json;
using DwgIO.Internal.Parsing;
using DwgIO.Json;
using DwgIO.Model;
using Xunit;

namespace DwgIO.Tests;

public class CurveEntityTests
{
    private const ushort EllipseCode = 0x23;
    private const ushort SplineCode = 0x24;
    private const uint ControlScenario = 1;
    private const uint FitScenario = 2;
    private const uint FitFlag = 1;
    private const uint ClosedFlag = 4;
    private const uint UseKnotParameterFlag = 8;
    private const uint CustomKnots = 15;

    private static readonly double[] Knots = [0, 0, 0, 0.5, 1, 1, 1];
    private static readonly DwgPoint3D[] Controls = [new(10, 1, 2), new(13, 7, 3), new(19, 1, 4), new(21, 5, 6)];
    private static readonly double[] Weights = [1, 0.75, 1.25, 2];
    private static readonly DwgPoint3D[] FitPoints = [new(40, 1, 2), new(43, 8, 3), new(47, 2, 4), new(52, 6, 5)];

    public static TheoryData<int> Years => new() { 2004, 2010, 2013, 2018 };

    public static TheoryData<int> YearsWithSplineFlags => new() { 2013, 2018 };

    [Theory]
    [MemberData(nameof(Years))]
    public void APartialEllipseKeepsItsPlaneAndParameters(int year)
    {
        var builder = new EntityRecordBuilder(year, EllipseCode);
        WriteDoubles(builder.Body, 1, 2, 3, 5, 0, 0, 0, 0.6, 0.8, 0.5, 0.25, 2.5);
        var record = builder.Build();

        var entity = record.Decode();

        Assert.Equal(DwgEntityKind.Ellipse, entity.Kind);
        Assert.Equal([1, 2, 3, 5, 0, 0, 0.5, 0.25, 2.5, 0, 0.6, 0.8], entity.Geometry!);
        Assert.Equal(EntityRecordBuilder.OwnerHandle, entity.OwnerHandle);
        Assert.Equal(EntityRecordBuilder.LayerHandle, entity.LayerHandle);
        var (reader, strings) = record.OpenBody();
        EntityDecoder.DecodeEllipse(reader, strings.BodyEndBit);
        Assert.Equal(record.BodyEndBit, reader.PositionBit);
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void ATruncatedEllipseIsRejected(int year)
    {
        // Without the end parameter the reader runs into the references, which still read as a number.
        var builder = new EntityRecordBuilder(year, EllipseCode);
        WriteDoubles(builder.Body, 1, 2, 3, 5, 0, 0, 0, 0.6, 0.8, 0.5, 0.25);
        var record = builder.Build();

        var error = Assert.Throws<DwgException>(() => record.Decode());

        Assert.Equal("ELLIPSE crosses the end of the record body.", error.Message);
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void AControlPointSplineKeepsItsDefinition(int year)
    {
        var record = ControlSpline(year, rational: true, Weights);

        var entity = record.Decode();

        Assert.Equal(DwgEntityKind.Spline, entity.Kind);
        var spline = Assert.IsType<DwgSplineData>(entity.Spline);
        Assert.Equal(2, spline.Degree);
        Assert.True(spline.IsRational);
        Assert.False(spline.IsClosed);
        Assert.False(spline.IsPeriodic);
        Assert.Equal(Knots, spline.Knots);
        Assert.Equal(Controls, spline.ControlPoints);
        Assert.Equal(Weights, spline.Weights!);
        Assert.Equal(1e-7, spline.KnotTolerance);
        Assert.Equal(2e-7, spline.ControlTolerance);
        Assert.Empty(spline.FitPoints);
        Assert.Null(spline.FitTolerance);
        Assert.Null(spline.StartTangent);
        Assert.Null(spline.EndTangent);
        Assert.Equal(year >= 2013 ? 0u : null, spline.SplineFlags);
        Assert.Equal(year >= 2013 ? CustomKnots : null, spline.KnotParameterization);
        Assert.Equal([0, 10, 1, 2], entity.Geometry![..4]);
        Assert.Equal([21, 5, 6], entity.Geometry![^3..]);
        AssertBodyIsReadToItsEnd(record);
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void TheWeightsBitAloneDecidesWhetherWeightsAreStored(int year)
    {
        var weighted = ControlSpline(year, rational: false, Weights);
        var unweighted = ControlSpline(year, rational: true, weights: null);

        var stored = weighted.Decode().Spline!;
        var omitted = unweighted.Decode().Spline!;

        Assert.False(stored.IsRational);
        Assert.Equal(Weights, stored.Weights!);
        Assert.True(omitted.IsRational);
        Assert.Null(omitted.Weights);
        Assert.Equal(Controls, omitted.ControlPoints);
        AssertBodyIsReadToItsEnd(weighted);
        AssertBodyIsReadToItsEnd(unweighted);
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void AClosedPeriodicSplineClosesItsCurve(int year)
    {
        var entity = ControlSpline(year, rational: false, weights: null, closed: true, periodic: true).Decode();

        Assert.True(entity.Spline!.IsClosed);
        Assert.True(entity.Spline.IsPeriodic);
        Assert.Equal(1, entity.Geometry![0]);
        Assert.Equal(entity.Geometry[1..4], entity.Geometry[^3..]);
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void AFitPointSplineKeepsItsPointsAndTangents(int year)
    {
        var record = FitSpline(year, FitScenario, FitFlag);

        var entity = record.Decode();

        Assert.Equal(DwgEntityKind.Spline, entity.Kind);
        var spline = Assert.IsType<DwgSplineData>(entity.Spline);
        Assert.Equal(3, spline.Degree);
        Assert.False(spline.IsRational);
        Assert.False(spline.IsClosed);
        Assert.False(spline.IsPeriodic);
        Assert.Equal(FitPoints, spline.FitPoints);
        Assert.Equal(0.125, spline.FitTolerance);
        Assert.Equal(new DwgPoint3D(1, 2, 0.5), spline.StartTangent);
        Assert.Equal(new DwgPoint3D(3, -1, 0.25), spline.EndTangent);
        Assert.Empty(spline.Knots);
        Assert.Empty(spline.ControlPoints);
        Assert.Null(spline.Weights);
        Assert.Null(spline.KnotTolerance);
        Assert.Null(spline.ControlTolerance);
        Assert.Equal(year >= 2013 ? FitFlag : null, spline.SplineFlags);
        Assert.Equal(year >= 2013 ? 0u : null, spline.KnotParameterization);
        Assert.Equal([0, 40, 1, 2, 43, 8, 3, 47, 2, 4, 52, 6, 5], entity.Geometry!);
        AssertBodyIsReadToItsEnd(record);
    }

    [Theory]
    [MemberData(nameof(YearsWithSplineFlags))]
    public void TheFitPointFlagOverridesAStoredControlPointScenario(int year)
    {
        var record = FitSpline(year, ControlScenario, FitFlag | UseKnotParameterFlag);

        var spline = record.Decode().Spline!;

        Assert.Equal(FitPoints, spline.FitPoints);
        Assert.False(spline.IsClosed);
        AssertBodyIsReadToItsEnd(record);
    }

    [Theory]
    [MemberData(nameof(YearsWithSplineFlags))]
    public void AClosedFitPointSplineIsClosed(int year)
    {
        var entity = FitSpline(year, FitScenario, FitFlag | ClosedFlag).Decode();

        Assert.True(entity.Spline!.IsClosed);
        Assert.Equal(1, entity.Geometry![0]);
    }

    [Theory]
    [MemberData(nameof(YearsWithSplineFlags))]
    public void CustomKnotsMeanControlPointsWhateverTheFlagsAndScenarioSay(int year)
    {
        var record = ControlSpline(year, rational: false, weights: null, scenario: FitScenario, flags: FitFlag);

        var spline = record.Decode().Spline!;

        Assert.Equal(Controls, spline.ControlPoints);
        Assert.Empty(spline.FitPoints);
        AssertBodyIsReadToItsEnd(record);
    }

    [Theory]
    [MemberData(nameof(YearsWithSplineFlags))]
    public void WithoutTheFitPointFlagTheStoredScenarioCounts(int year)
    {
        var fit = FitSpline(year, FitScenario, flags: 0).Decode().Spline!;
        var control = ControlSpline(year, rational: false, weights: null, knotParameterization: 0).Decode().Spline!;

        Assert.Equal(FitPoints, fit.FitPoints);
        Assert.Equal(Controls, control.ControlPoints);
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void AnUnknownScenarioIsRejected(int year)
    {
        foreach (uint scenario in (uint[])[0, 3])
        {
            var builder = new EntityRecordBuilder(year, SplineCode);
            WriteSplineStart(builder.Body, year, scenario, flags: 0, knotParameterization: 0, degree: 3);
            var record = builder.Build();

            var error = Assert.Throws<DwgException>(() => record.Decode());

            Assert.Equal($"SPLINE scenario {scenario} is not known.", error.Message);
        }
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void ImplausibleCountsAreRejected(int year)
    {
        AssertRejected(w => WriteControlCounts(w, year, 100_000), "SPLINE knot count (100000) does not fit in the record body.");
        AssertRejected(w => WriteControlCounts(w, year, 0, 100_000), "SPLINE control point count (100000) does not fit in the record body.");
        AssertRejected(w => WriteControlCounts(w, year, uint.MaxValue), "SPLINE knot count (4294967295) exceeds safety cap.");
        AssertRejected(w => WriteFitStart(w, year, FitScenario, FitFlag, 100_000), "SPLINE fit point count (100000) does not fit in the record body.");
        AssertRejected(w => WriteFitStart(w, year, FitScenario, FitFlag, uint.MaxValue), "SPLINE fit point count (4294967295) exceeds safety cap.");

        void AssertRejected(Action<RecordBitWriter> write, string message)
        {
            var builder = new EntityRecordBuilder(year, SplineCode);
            write(builder.Body);
            var record = builder.Build();

            Assert.Equal(message, Assert.Throws<DwgException>(() => record.Decode()).Message);
        }
    }

    [Theory]
    [MemberData(nameof(Years))]
    public void ATruncatedSplineIsRejected(int year)
    {
        // Both records miss their last number, so the reader runs into the references.
        var control = new EntityRecordBuilder(year, SplineCode);
        WriteControlCounts(control.Body, year, 0, 1);
        control.Body.WriteBit(false); // no weights
        WriteDoubles(control.Body, 1, 2);
        var fit = new EntityRecordBuilder(year, SplineCode);
        WriteFitStart(fit.Body, year, FitScenario, FitFlag, 1);
        WriteDoubles(fit.Body, 1, 2);

        foreach (var record in (EntityRecord[])[control.Build(), fit.Build()])
        {
            var error = Assert.Throws<DwgException>(() => record.Decode());

            Assert.Equal("SPLINE crosses the end of the record body.", error.Message);
        }
    }

    [Fact]
    public void ADegreeAboveTheSamplingLimitShowsTheControlPolygon()
    {
        int degree = SplineEvaluator.MaxDegree + 1;
        var controls = Enumerable.Range(0, degree + 1).Select(i => ((double)i, (double)(i % 2), 0d, 1d)).ToArray();
        double[] knots = [.. Enumerable.Repeat(0d, degree + 1), .. Enumerable.Repeat(1d, degree + 1)];

        var points = SplineEvaluator.Evaluate(degree, knots, controls, closed: false);

        Assert.Equal(controls.Select(c => (c.Item1, c.Item2, c.Item3)), points);
    }

    [Fact]
    public void JsonWritesTheControlPointDefinition()
    {
        var spline = SplineJson(ControlSpline(2018, rational: true, Weights).Decode());

        Assert.Equal(
            ["degree", "isRational", "isClosed", "isPeriodic", "knots", "controlPoints", "weights", "knotTolerance",
                "controlTolerance", "fitPoints", "splineFlags", "knotParameterization"],
            spline.EnumerateObject().Select(p => p.Name));
        Assert.Equal(2, spline.GetProperty("degree").GetInt32());
        Assert.True(spline.GetProperty("isRational").GetBoolean());
        Assert.Equal("[0,0,0,0.5,1,1,1]", spline.GetProperty("knots").GetRawText());
        Assert.Equal("[[10,1,2],[13,7,3],[19,1,4],[21,5,6]]", spline.GetProperty("controlPoints").GetRawText());
        Assert.Equal("[1,0.75,1.25,2]", spline.GetProperty("weights").GetRawText());
        Assert.Equal(1e-7, spline.GetProperty("knotTolerance").GetDouble());
        Assert.Equal(2e-7, spline.GetProperty("controlTolerance").GetDouble());
        Assert.Equal("[]", spline.GetProperty("fitPoints").GetRawText());
        Assert.Equal(15, spline.GetProperty("knotParameterization").GetInt32());
    }

    [Fact]
    public void JsonOmitsWhatAFitPointSplineDoesNotStore()
    {
        var spline = SplineJson(FitSpline(2010, FitScenario, flags: 0).Decode());

        Assert.Equal(
            ["degree", "isRational", "isClosed", "isPeriodic", "knots", "controlPoints", "fitPoints", "fitTolerance",
                "startTangent", "endTangent"],
            spline.EnumerateObject().Select(p => p.Name));
        Assert.Equal("[[40,1,2],[43,8,3],[47,2,4],[52,6,5]]", spline.GetProperty("fitPoints").GetRawText());
        Assert.Equal(0.125, spline.GetProperty("fitTolerance").GetDouble());
        Assert.Equal("[1,2,0.5]", spline.GetProperty("startTangent").GetRawText());
        Assert.Equal("[3,-1,0.25]", spline.GetProperty("endTangent").GetRawText());
    }

    [Fact]
    public void JsonWritesNonFiniteSplineNumbersAsNullAndReportsThemOnce()
    {
        var entity = new DwgEntity
        {
            Handle = 0x91,
            TypeCode = SplineCode,
            TypeName = "SPLINE",
            Kind = DwgEntityKind.Spline,
            Spline = new DwgSplineData { FitTolerance = double.NaN, StartTangent = new(double.PositiveInfinity, 0, 0) },
        };
        var reports = new List<string>();

        var spline = SplineJson(entity, reports.Add);

        Assert.Equal(JsonValueKind.Null, spline.GetProperty("fitTolerance").ValueKind);
        Assert.Equal("[null,0,0]", spline.GetProperty("startTangent").GetRawText());
        Assert.Equal("entity 91: 2 non-finite spline value(s) written as null", Assert.Single(reports));
    }

    [Theory]
    [InlineData("curves-ac1018.dwg", false)]
    [InlineData("curves-ac1024.dwg", false)]
    [InlineData("curves-ac1027.dwg", true)]
    [InlineData("curves-ac1032.dwg", true)]
    public void PublicDrawingsGiveTheAuthoredCurves(string fileName, bool hasSplineFlags)
    {
        var document = DwgDocument.Open(TestFiles.PublicDrawing(fileName));

        Assert.DoesNotContain(document.Diagnostics, d => d.StartsWith("entity", StringComparison.Ordinal));
        var ellipses = document.Entities.Where(e => e.Kind == DwgEntityKind.Ellipse).ToArray();
        Assert.Equal(2, ellipses.Length);
        AssertNumbers([1, 2, 3, 4, 3, 0, 0.5, 0.25, 2.5, 0, 0, 1], ellipses[0].Geometry!);
        AssertNumbers([11, 12, 13, 7, 0, 0, 0.25, 3.5, 5.5, 0, 0.6, 0.8], ellipses[1].Geometry!);

        var splines = document.Entities.Where(e => e.Kind == DwgEntityKind.Spline).Select(e => e.Spline!).ToArray();
        Assert.Equal(2, splines.Length);
        var control = splines[0];
        Assert.Equal(2, control.Degree);
        Assert.True(control.IsRational);
        Assert.False(control.IsClosed);
        AssertNumbers([0, 0, 0, 0.4, 1, 1, 1], control.Knots);
        Assert.Equal([new(20, 1, 2), new(23, 7, 3), new(29, 1, 4), new DwgPoint3D(31, 5, 6)], control.ControlPoints);
        AssertNumbers([1, 0.75, 1.25, 2], control.Weights!);
        Assert.Equal(1e-7, control.KnotTolerance);
        Assert.Equal(2e-7, control.ControlTolerance);
        Assert.Empty(control.FitPoints);

        var fit = splines[1];
        Assert.Equal(3, fit.Degree);
        Assert.Equal([new(40, 1, 2), new(43, 8, 3), new(47, 2, 4), new DwgPoint3D(52, 6, 5)], fit.FitPoints);
        Assert.Equal(0.125, fit.FitTolerance);
        Assert.Equal(new DwgPoint3D(1, 2, 0.5), fit.StartTangent);
        Assert.Equal(new DwgPoint3D(3, -1, 0.25), fit.EndTangent);
        Assert.Empty(fit.ControlPoints);
        Assert.Equal(hasSplineFlags ? FitFlag | UseKnotParameterFlag : null, fit.SplineFlags);
    }

    private static void AssertNumbers(double[] expected, IReadOnlyList<double> actual)
    {
        Assert.Equal(expected.Length, actual.Count);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.Equal(expected[i], actual[i], 12);
        }
    }

    private static void AssertBodyIsReadToItsEnd(EntityRecord record)
    {
        var (reader, strings) = record.OpenBody();
        EntityDecoder.DecodeSpline(reader, record.Year, strings.BodyEndBit, out _);
        Assert.Equal(record.BodyEndBit, reader.PositionBit);
    }

    private static JsonElement SplineJson(DwgEntity entity, Action<string>? report = null)
    {
        var document = new DwgDocument("synthetic.dwg", new DwgFileHeader
        {
            Version = new DwgVersionInfo { Magic = "AC1032", Release = "R2018", Year = 2018, Family = DwgContainerFamily.R2004Family },
            MaintenanceVersion = 0,
            PreviewOffset = 0,
            Codepage = 30,
        }, [entity]);
        using var output = new MemoryStream();
        DwgJsonExporter.Write(document, output, new DwgJsonExportOptions { Indented = false, ReportDiagnostic = report });
        using var json = JsonDocument.Parse(output.ToArray());
        return json.RootElement.GetProperty("entities")[0].GetProperty("spline").Clone();
    }

    private static EntityRecord ControlSpline(int year, bool rational, double[]? weights, bool closed = false,
        bool periodic = false, uint scenario = ControlScenario, uint flags = 0, uint knotParameterization = CustomKnots)
    {
        var builder = new EntityRecordBuilder(year, SplineCode);
        var w = builder.Body;
        WriteSplineStart(w, year, scenario, flags, knotParameterization, degree: 2);
        w.WriteBit(rational);
        w.WriteBit(closed);
        w.WriteBit(periodic);
        WriteDoubles(w, 1e-7, 2e-7);
        WriteLong(w, (uint)Knots.Length);
        WriteLong(w, (uint)Controls.Length);
        w.WriteBit(weights is not null);
        WriteDoubles(w, Knots);
        for (int i = 0; i < Controls.Length; i++)
        {
            WriteDoubles(w, Controls[i].X, Controls[i].Y, Controls[i].Z);
            if (weights is not null)
            {
                WriteDoubles(w, weights[i]);
            }
        }

        return builder.Build();
    }

    private static EntityRecord FitSpline(int year, uint scenario, uint flags)
    {
        var builder = new EntityRecordBuilder(year, SplineCode);
        WriteFitStart(builder.Body, year, scenario, flags, (uint)FitPoints.Length);
        foreach (var point in FitPoints)
        {
            WriteDoubles(builder.Body, point.X, point.Y, point.Z);
        }

        return builder.Build();
    }

    private static void WriteSplineStart(RecordBitWriter w, int year, uint scenario, uint flags, uint knotParameterization,
        uint degree)
    {
        WriteLong(w, scenario);
        if (year >= 2013)
        {
            WriteLong(w, flags);
            WriteLong(w, knotParameterization);
        }

        WriteLong(w, degree);
    }

    /// <summary>A control point spline up to the given counts.</summary>
    private static void WriteControlCounts(RecordBitWriter w, int year, params uint[] counts)
    {
        WriteSplineStart(w, year, ControlScenario, flags: 0, CustomKnots, degree: 2);
        w.WriteBits(0, 3); // open, nonperiodic, not rational
        WriteDoubles(w, 1e-7, 2e-7);
        foreach (uint count in counts)
        {
            WriteLong(w, count);
        }
    }

    /// <summary>A fit point spline up to and including its point count.</summary>
    private static void WriteFitStart(RecordBitWriter w, int year, uint scenario, uint flags, uint count)
    {
        WriteSplineStart(w, year, scenario, flags, knotParameterization: 0, degree: 3);
        WriteDoubles(w, 0.125, 1, 2, 0.5, 3, -1, 0.25); // tolerance, start and end tangent
        WriteLong(w, count);
    }

    private static void WriteLong(RecordBitWriter w, uint value)
    {
        w.WriteTwoBits(0);
        w.WriteRawUInt32(value);
    }

    private static void WriteDoubles(RecordBitWriter w, params double[] values)
    {
        foreach (double value in values)
        {
            w.WriteTwoBits(0);
            w.WriteRawDouble(value);
        }
    }
}
