using System.Numerics;
using DwgIO.Model;

namespace DwgIO.Dxf;

public static partial class DwgDxfExporter
{
    private sealed partial class DrawingWriter
    {
        /// <summary>Whether every part of a boundary path stays finite when a reader places it in the world.</summary>
        private static bool HasSafeBoundaryPlacement(DwgHatchLoop loop, (double X, double Y, double Z) normal, double elevation)
        {
            if (loop.Vertices is { } vertices)
            {
                for (int i = 0; i < vertices.Count; i++)
                {
                    var (vertex, next) = (vertices[i], vertices[(i + 1) % vertices.Count]);
                    double reach = 0;
                    if (vertex.Bulge != 0 && (i + 1 < vertices.Count || loop.IsClosed))
                    {
                        // An arc stays within its chord of its start, or within its diameter past a half circle.
                        double chord = double.Hypot(next.X - vertex.X, next.Y - vertex.Y), bulge = Math.Abs(vertex.Bulge);
                        reach = bulge <= 1 ? chord : chord * (bulge / 2 + 0.5 / bulge);
                    }

                    if (!IsSafe(vertex.X, vertex.Y, reach))
                    {
                        return false;
                    }
                }

                return true;
            }

            return loop.Edges?.All(edge => edge switch
            {
                DwgHatchLineEdge line => IsSafe(line.Start.X, line.Start.Y) && IsSafe(line.End.X, line.End.Y),
                DwgHatchArcEdge arc => IsSafe(arc.Center.X, arc.Center.Y, Math.Abs(arc.Radius)),
                DwgHatchEllipseEdge ellipse => IsSafe(ellipse.Center.X, ellipse.Center.Y,
                    double.Hypot(ellipse.MajorAxisEndPoint.X, ellipse.MajorAxisEndPoint.Y) * Math.Max(1, Math.Abs(ellipse.AxisRatio))),
                DwgHatchSplineEdge spline => spline.ControlPoints.All(p => IsSafe(p.X, p.Y)),
                _ => true,
            }) ?? true;

            bool IsSafe(double x, double y, double reach = 0) => HasSafeWorldPlacement(normal, x, y, elevation, reach);
        }

        private static bool HasNoSize(DwgHatchEdge edge) => edge switch
        {
            DwgHatchArcEdge arc => !(arc.Radius > 0),
            DwgHatchEllipseEdge ellipse => ellipse.MajorAxisEndPoint == default || !(ellipse.AxisRatio > 0),
            DwgHatchSplineEdge { ControlPoints: [var first, ..] } spline => spline.ControlPoints.All(p => p == first),
            _ => false,
        };

        /// <summary>
        /// Whether a boundary path fills anything under the odd-even rule of a hatch. Parts of a line or curve that are
        /// traced twice cancel, and what remains must be more than a piece of one straight line. The points must be
        /// finite, which <see cref="HasSafeBoundaryPlacement"/> checks.
        /// </summary>
        private static bool FillsAnArea(DwgHatchLoop loop)
        {
            // The ends of the segments on each line or curve. An end that two of them share cancels.
            var ends = new HashSet<(object Support, DwgPoint2D End)>();
            if (loop.Vertices is { } vertices)
            {
                for (int i = 0; i < vertices.Count; i++)
                {
                    var (vertex, next) = (vertices[i], vertices[(i + 1) % vertices.Count]);
                    DwgPoint2D from = new(vertex.X, vertex.Y), to = new(next.X, next.Y);
                    // A reader closes an open path with a straight segment.
                    double bulge = i + 1 < vertices.Count || loop.IsClosed ? vertex.Bulge : 0;
                    if (from == to)
                    {
                        continue;
                    }

                    if (bulge == 0)
                    {
                        Line(from, to);
                        continue;
                    }

                    // The same arc traced backwards has the opposite bulge.
                    bool isForward = (from.X, from.Y).CompareTo((to.X, to.Y)) < 0;
                    Toggle(isForward ? (from, to, bulge) : (to, from, -bulge), default);
                }
            }
            else
            {
                foreach (var edge in loop.Edges!)
                {
                    switch (edge)
                    {
                        case DwgHatchLineEdge line when line.Start != line.End:
                            Line(line.Start, line.End);
                            break;
                        case DwgHatchArcEdge arc:
                            Curve(arc.Center, new(arc.Radius, 0), 1, arc.StartAngleRadians, arc.EndAngleRadians,
                                arc.IsCounterClockwise);
                            break;
                        case DwgHatchEllipseEdge ellipse:
                            Curve(ellipse.Center, ellipse.MajorAxisEndPoint, ellipse.AxisRatio, ellipse.StartAngleRadians,
                                ellipse.EndAngleRadians, ellipse.IsCounterClockwise);
                            break;
                        case DwgHatchSplineEdge:
                            Toggle(new object(), default); // splines are not compared with each other
                            break;
                    }
                }
            }

            return ends.Any(e => e.Support is not HatchLine)
                || ends.Select(e => e.Support).Distinct().Skip(1).Any();

            void Toggle(object support, DwgPoint2D end)
            {
                if (!ends.Remove((support, end)))
                {
                    ends.Add((support, end));
                }
            }

            void Line(DwgPoint2D from, DwgPoint2D to)
            {
                object line = LineThrough(from, to);
                Toggle(line, from);
                Toggle(line, to);
            }

            void Curve(DwgPoint2D center, DwgPoint2D major, double ratio, double start, double end, bool isCounterClockwise)
            {
                // Parameters are cut at the half turn, and an arc that passes it also covers the cut.
                var curve = (center, major, ratio);
                var cut = new DwgPoint2D(double.PositiveInfinity, 0);
                if (IsWholeTurn(start, end, double.Hypot(major.X, major.Y), ratio))
                {
                    Toggle(curve, cut);
                    return;
                }

                // A clockwise edge stores mirrored angles.
                double from = Phase(isCounterClockwise ? start : -end), to = Phase(isCounterClockwise ? end : -start);
                Toggle(curve, new(from, 0));
                Toggle(curve, new(to, 0));
                if (from > to)
                {
                    Toggle(curve, cut);
                }

                static double Phase(double angle)
                {
                    angle = Math.IEEERemainder(angle, Math.Tau);
                    return angle <= -Math.PI ? Math.PI : angle;
                }
            }
        }

        /// <summary>A straight line: its direction in lowest terms and its offset as an odd number times a power of two.</summary>
        private readonly record struct HatchLine(BigInteger X, BigInteger Y, BigInteger Offset, int Exponent);

        /// <summary>
        /// The line through two different points in exact integers, so that rounding neither merges nor separates lines.
        /// </summary>
        private static HatchLine LineThrough(DwgPoint2D from, DwgPoint2D to)
        {
            // Every coordinate is an integer multiple of 2 to this power.
            int scale = new[] { from.X, from.Y, to.X, to.Y }.Where(v => v != 0).Min(Math.ILogB) - 52;
            BigInteger x = Scaled(from.X), y = Scaled(from.Y);
            BigInteger dx = Scaled(to.X) - x, dy = Scaled(to.Y) - y;
            var divisor = BigInteger.GreatestCommonDivisor(dx, dy);
            if (dx.Sign < 0 || (dx.IsZero && dy.Sign < 0))
            {
                divisor = -divisor;
            }

            dx /= divisor;
            dy /= divisor;
            var offset = dx * y - dy * x;
            if (offset.IsZero)
            {
                return new(dx, dy, offset, 0);
            }

            int zeros = (int)BigInteger.TrailingZeroCount(offset);
            return new(dx, dy, offset >> zeros, scale + zeros);

            BigInteger Scaled(double value)
            {
                if (value == 0)
                {
                    return BigInteger.Zero;
                }

                int shift = Math.ILogB(value) - 52;
                return new BigInteger(Math.ScaleB(value, -shift)) << (shift - scale);
            }
        }
    }
}
