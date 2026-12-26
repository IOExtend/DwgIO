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
    }
}
