using DwgIO.Internal.Container;
using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

// ELLIPSE and SPLINE bodies.
internal static partial class EntityDecoder
{
    private static (DwgEntityKind, double[]) DecodeEllipse(BitReaderMsb reader)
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
        return (DwgEntityKind.Ellipse, [cx, cy, cz, mx, my, mz, ratio, startAngle, endAngle, nx, ny, nz]);
    }

    private static (DwgEntityKind, double[]) DecodeSpline(BitReaderMsb reader, int year, out DwgSplineDefinition? definition)
    {
        definition = null;
        uint scenario = reader.ReadPackedInt();
        if (year >= 2013)
        {
            _ = reader.ReadPackedInt(); // spline flags 1
            _ = reader.ReadPackedInt(); // knot parameterization
        }

        bool closed = false;
        var pts = new List<(double X, double Y, double Z)>();

        if (scenario == 1)
        {
            int degree = (int)reader.ReadPackedInt();
            bool rational = reader.ReadBit();
            closed = reader.ReadBit();
            bool periodic = reader.ReadBit();
            double knotTolerance = reader.ReadPackedDouble();
            double controlTolerance = reader.ReadPackedDouble();
            uint numKnots = reader.ReadPackedInt();
            uint numCtrl = reader.ReadPackedInt();
            bool weighted = reader.ReadBit();

            if (numKnots > MaxPolylineVertices || numCtrl > MaxPolylineVertices)
            {
                throw new DwgException($"SPLINE element count ({numCtrl}) exceeds safety cap.");
            }

            var knots = new double[numKnots];
            for (int i = 0; i < (int)numKnots; i++)
            {
                knots[i] = reader.ReadPackedDouble();
            }

            var ctrls = new (double X, double Y, double Z, double W)[numCtrl];
            for (int i = 0; i < (int)numCtrl; i++)
            {
                double x = reader.ReadPackedDouble();
                double y = reader.ReadPackedDouble();
                double z = reader.ReadPackedDouble();
                double w = weighted ? reader.ReadPackedDouble() : 1.0;
                ctrls[i] = (x, y, z, w);
            }

            definition = new DwgSplineDefinition(degree, rational, closed, periodic, knotTolerance, controlTolerance, knots, ctrls);
            pts = SplineEvaluator.Evaluate(degree, knots, ctrls, closed);
        }
        else if (scenario == 2)
        {
            _ = reader.ReadPackedDouble(); // fit tolerance
            for (int i = 0; i < 6; i++)
            {
                _ = reader.ReadPackedDouble(); // start + end tangents
            }

            uint numFit = reader.ReadPackedInt();
            if (numFit > MaxPolylineVertices)
            {
                throw new DwgException($"SPLINE fit point count ({numFit}) exceeds safety cap.");
            }

            for (int i = 0; i < (int)numFit; i++)
            {
                pts.Add((reader.ReadPackedDouble(), reader.ReadPackedDouble(), reader.ReadPackedDouble()));
            }
        }

        var payload = new double[1 + pts.Count * 3];
        payload[0] = closed ? 1.0 : 0.0;
        for (int i = 0; i < pts.Count; i++)
        {
            int o = 1 + i * 3;
            payload[o] = pts[i].X;
            payload[o + 1] = pts[i].Y;
            payload[o + 2] = pts[i].Z;
        }

        return (DwgEntityKind.Spline, payload);
    }
}
