using DwgIO.Internal.Container;
using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

// ELLIPSE and SPLINE bodies.
internal static partial class EntityDecoder
{
    // Spline flags stored since R2013.
    private const uint SplineFlagFitPoints = 1;
    private const uint SplineFlagClosed = 4;

    // Knot parameterization code of a record that holds control points and their knots.
    private const uint CustomKnotParameterization = 15;

    // Smallest encodings of a BD and a 3BD.
    private const int MinDoubleBits = 2;
    private const int MinSplinePointBits = 3 * MinDoubleBits;

    internal static (DwgEntityKind, double[]) DecodeEllipse(BitReaderMsb reader, int bodyEndBit)
    {
        double cx = reader.ReadPackedDouble();
        double cy = reader.ReadPackedDouble();
        double cz = reader.ReadPackedDouble();
        double mx = reader.ReadPackedDouble();
        double my = reader.ReadPackedDouble();
        double mz = reader.ReadPackedDouble();
        double nx = reader.ReadPackedDouble();
        double ny = reader.ReadPackedDouble();
        double nz = reader.ReadPackedDouble();
        double ratio = reader.ReadPackedDouble();
        double startAngle = reader.ReadPackedDouble();
        double endAngle = reader.ReadPackedDouble();
        EnsureWithinBody(reader, bodyEndBit, "ELLIPSE");
        return (DwgEntityKind.Ellipse, [cx, cy, cz, mx, my, mz, ratio, startAngle, endAngle, nx, ny, nz]);
    }

    internal static (DwgEntityKind, double[]) DecodeSpline(BitReaderMsb reader, int year, int bodyEndBit,
        out DwgSplineData spline)
    {
        uint scenario = reader.ReadPackedInt();
        uint? splineFlags = null;
        uint? knotParameterization = null;
        if (year >= 2013)
        {
            splineFlags = reader.ReadPackedInt();
            knotParameterization = reader.ReadPackedInt();

            // The stored scenario alone is not enough: records with fit points can name the control point scenario.
            if (knotParameterization == CustomKnotParameterization)
            {
                scenario = 1;
            }
            else if ((splineFlags & SplineFlagFitPoints) != 0)
            {
                scenario = 2;
            }
        }

        if (scenario is not (1 or 2))
        {
            throw new DwgException($"SPLINE scenario {scenario} is not known.");
        }

        int degree = (int)reader.ReadPackedInt(); // stored ahead of both layouts
        return scenario == 1
            ? DecodeControlPointSpline(reader, degree, bodyEndBit, splineFlags, knotParameterization, out spline)
            : DecodeFitPointSpline(reader, degree, bodyEndBit, splineFlags, knotParameterization, out spline);
    }

    private static (DwgEntityKind, double[]) DecodeControlPointSpline(BitReaderMsb reader, int degree, int bodyEndBit,
        uint? splineFlags, uint? knotParameterization, out DwgSplineData spline)
    {
        bool rational = reader.ReadBit();
        bool closed = reader.ReadBit();
        bool periodic = reader.ReadBit();
        double knotTolerance = reader.ReadPackedDouble();
        double controlTolerance = reader.ReadPackedDouble();
        int knotCount = ReadCount(reader, "SPLINE knot", MinDoubleBits, MaxPolylineVertices, bodyEndBit);
        int controlCount = ReadCount(reader, "SPLINE control point", MinSplinePointBits, MaxPolylineVertices, bodyEndBit);
        bool weighted = reader.ReadBit();

        var knots = new double[knotCount];
        for (int i = 0; i < knotCount; i++)
        {
            knots[i] = reader.ReadPackedDouble();
        }

        var controlPoints = new DwgPoint3D[controlCount];
        double[]? weights = weighted ? new double[controlCount] : null;
        var homogeneous = new (double X, double Y, double Z, double W)[controlCount];
        for (int i = 0; i < controlCount; i++)
        {
            var point = ReadPackedPoint3d(reader);
            double weight = weighted ? reader.ReadPackedDouble() : 1.0;
            controlPoints[i] = point;
            if (weights is not null)
            {
                weights[i] = weight;
            }

            homogeneous[i] = (point.X, point.Y, point.Z, weight);
        }

        EnsureWithinBody(reader, bodyEndBit, "SPLINE");
        spline = new DwgSplineData
        {
            Degree = degree,
            IsRational = rational,
            IsClosed = closed,
            IsPeriodic = periodic,
            Knots = knots,
            ControlPoints = controlPoints,
            Weights = weights,
            KnotTolerance = knotTolerance,
            ControlTolerance = controlTolerance,
            SplineFlags = splineFlags,
            KnotParameterization = knotParameterization,
        };

        var samples = SplineEvaluator.Evaluate(degree, knots, homogeneous, closed);
        var payload = new double[1 + samples.Count * 3];
        payload[0] = closed ? 1.0 : 0.0;
        for (int i = 0; i < samples.Count; i++)
        {
            (payload[1 + i * 3], payload[2 + i * 3], payload[3 + i * 3]) = samples[i];
        }

        return (DwgEntityKind.Spline, payload);
    }

    private static (DwgEntityKind, double[]) DecodeFitPointSpline(BitReaderMsb reader, int degree, int bodyEndBit,
        uint? splineFlags, uint? knotParameterization, out DwgSplineData spline)
    {
        double fitTolerance = reader.ReadPackedDouble();
        var startTangent = ReadPackedPoint3d(reader);
        var endTangent = ReadPackedPoint3d(reader);
        int fitCount = ReadCount(reader, "SPLINE fit point", MinSplinePointBits, MaxPolylineVertices, bodyEndBit);

        // The curve is not rebuilt from fit points; the display geometry connects them.
        bool closed = (splineFlags & SplineFlagClosed) is > 0;
        var fitPoints = new DwgPoint3D[fitCount];
        var payload = new double[1 + fitCount * 3];
        payload[0] = closed ? 1.0 : 0.0;
        for (int i = 0; i < fitCount; i++)
        {
            var point = ReadPackedPoint3d(reader);
            fitPoints[i] = point;
            (payload[1 + i * 3], payload[2 + i * 3], payload[3 + i * 3]) = (point.X, point.Y, point.Z);
        }

        EnsureWithinBody(reader, bodyEndBit, "SPLINE");
        spline = new DwgSplineData
        {
            Degree = degree,
            IsClosed = closed,
            FitPoints = fitPoints,
            FitTolerance = fitTolerance,
            StartTangent = startTangent,
            EndTangent = endTangent,
            SplineFlags = splineFlags,
            KnotParameterization = knotParameterization,
        };

        return (DwgEntityKind.Spline, payload);
    }
}
