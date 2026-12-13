using DwgIO.Model;
using IOScene;

namespace DwgIO.Scene;

/// <summary>A simple polygon in viewport-local paper coordinates.</summary>
internal sealed class ViewportClip
{
    private const int MaxBoundaryVertices = 128;
    private readonly DwgPoint2D[] _boundary;
    private readonly List<DwgPoint2D> _vertices;
    private readonly List<int> _triangles;

    private ViewportClip(DwgPoint2D[] boundary, List<DwgPoint2D> vertices, List<int> triangles)
    {
        _boundary = boundary;
        _vertices = vertices;
        _triangles = triangles;
        Min = new(boundary.Min(p => p.X), boundary.Min(p => p.Y), 0);
        Max = new(boundary.Max(p => p.X), boundary.Max(p => p.Y), 0);
    }

    public Vector3d Min { get; }
    public Vector3d Max { get; }

    public static ViewportClip? Create(DwgViewportData viewport, DwgEntity entity, double scale)
    {
        if (entity.Kind == DwgEntityKind.Circle)
            return CreateCircle(viewport, entity, scale);

        if (entity.TypeCode != 0x4D || entity.Geometry is not { Length: >= 11 and <= 2 + 3 * (MaxBoundaryVertices + 1) } g || g[0] != 1
            || (g.Length - 2) % 3 != 0)
            return null;

        var normal = entity.PolylineExtrusion ?? new DwgPoint3D(0, 0, 1);
        if (normal.X != 0 || normal.Y != 0 || !double.IsFinite(normal.Z) || normal.Z == 0)
            return null;

        var points = new List<DwgPoint2D>();
        for (int i = 2; i < g.Length; i += 3)
        {
            // The OCS X axis reverses for a downward normal; its Y axis does not.
            var p = new DwgPoint2D((g[i] * Math.Sign(normal.Z) - viewport.Center.X) * scale,
                (g[i + 1] - viewport.Center.Y) * scale);
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y) || g[i + 2] != 0)
                return null;
            if (points.Count == 0 || points[^1] != p) points.Add(p);
        }
        if (points[0] == points[^1]) points.RemoveAt(points.Count - 1);
        if (points.Count is < 3 or > MaxBoundaryVertices || !IsSimple(points)) return null;
        return HatchFill.Triangulate([points]) is { } fill
            ? new ViewportClip(points.ToArray(), fill.Vertices, fill.Indices) : null;
    }

    private static ViewportClip? CreateCircle(DwgViewportData viewport, DwgEntity entity, double scale)
    {
        if (entity.Geometry is not [var x, var y, _, var radius]) return null;
        var normal = entity.CircularExtrusion ?? new DwgPoint3D(0, 0, 1);
        if (normal.X != 0 || normal.Y != 0 || !double.IsFinite(normal.Z) || normal.Z == 0)
            return null;

        // Convert the OCS center before scaling, in viewport-local coordinates.
        var center = new DwgPoint2D((x * Math.Sign(normal.Z) - viewport.Center.X) * scale,
            (y - viewport.Center.Y) * scale);
        radius *= scale;
        if (radius <= 0 || !double.IsFinite(radius)) return null;

        // Use the same sampling as the visible CIRCLE outline. One polygon is shared by
        // points, lines and fills so the window will not leak at different tessellation tolerances.
        const int segments = DwgSceneReader.CircleSegments;
        var boundary = new DwgPoint2D[segments];
        for (int i = 0; i < segments; i++)
        {
            double angle = 2.0 * Math.PI * i / segments;
            var p = new DwgPoint2D(center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle));
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) return null;
            boundary[i] = p;
        }
        if (boundary.Distinct().Count() != segments) return null;

        var vertices = new List<DwgPoint2D>(segments + 1);
        vertices.AddRange(boundary);
        vertices.Add(center);
        var triangles = new List<int>(segments * 3);
        for (int i = 0; i < segments; i++)
        {
            triangles.Add(segments);
            triangles.Add(i);
            triangles.Add((i + 1) % segments);
        }
        return new ViewportClip(boundary, vertices, triangles);
    }

    public bool Contains(Vector3d p)
    {
        var q = new DwgPoint2D(p.X, p.Y);
        bool inside = false;
        for (int i = 0; i < _boundary.Length; i++)
        {
            var a = _boundary[i];
            var b = _boundary[(i + 1) % _boundary.Length];
            if (OnSegment(a, b, q)) return true;
            if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < a.X + (b.X - a.X) * ((p.Y - a.Y) / (b.Y - a.Y)))
                inside = !inside;
        }
        return inside;
    }

    // The segment has already been clipped to the mask's box, so the interpolation never uses very
    // distant model-space endpoints. Split at the boundary and keep the inside intervals.
    public void ClipSegment(Vector3d start, Vector3d end, List<double> cuts, Action<Vector3d, Vector3d> emit)
    {
        cuts.Clear();
        cuts.Add(0);
        cuts.Add(1);
        var d = end - start;
        if (d.X == 0 && d.Y == 0) return;
        for (int i = 0; i < _boundary.Length; i++)
        {
            var a = _boundary[i];
            var b = _boundary[(i + 1) % _boundary.Length];
            double ax = a.X - start.X, ay = a.Y - start.Y;
            double ex = b.X - a.X, ey = b.Y - a.Y;
            double divisor = Cross(d.X, d.Y, ex, ey);
            if (divisor != 0)
            {
                double t = Cross(ax, ay, ex, ey) / divisor;
                double u = Cross(ax, ay, d.X, d.Y) / divisor;
                if (t > 0 && t < 1 && u >= 0 && u <= 1) cuts.Add(t);
            }
            else if (Cross(ax, ay, d.X, d.Y) == 0)
            {
                AddVertex(a);
                AddVertex(b);
            }
        }
        cuts.Sort();
        double? runStart = null;
        for (int i = 0; i + 1 < cuts.Count; i++)
        {
            double from = cuts[i], to = cuts[i + 1];
            if (from == to) continue;
            if (Contains(At(from + (to - from) / 2))) runStart ??= from;
            else if (runStart is double t)
            {
                emit(At(t), At(from));
                runStart = null;
            }
        }
        if (runStart is double rest) emit(At(rest), end);

        Vector3d At(double t) => t == 1 ? end : start + d * t;
        void AddVertex(DwgPoint2D p)
        {
            double t = Math.Abs(d.X) >= Math.Abs(d.Y) ? (p.X - start.X) / d.X : (p.Y - start.Y) / d.Y;
            if (t > 0 && t < 1) cuts.Add(t);
        }
    }

    public void ClipTriangle(Vector3d a, Vector3d b, Vector3d c, List<Vector3d> output)
    {
        // Intersect the subject triangle with the disjoint triangles of the clip polygon.
        Span<Vector3d> polygon = stackalloc Vector3d[6];
        Span<Vector3d> scratch = stackalloc Vector3d[6];
        for (int i = 0; i < _triangles.Count; i += 3)
        {
            polygon[0] = a;
            polygon[1] = b;
            polygon[2] = c;
            var p = _vertices[_triangles[i]];
            var q = _vertices[_triangles[i + 1]];
            var r = _vertices[_triangles[i + 2]];
            int n = ClipEdge(polygon[..3], scratch, p, q);
            n = ClipEdge(scratch[..n], polygon, q, r);
            n = ClipEdge(polygon[..n], scratch, r, p);
            for (int j = 1; j + 1 < n; j++)
            {
                var u = scratch[j] - scratch[0];
                var v = scratch[j + 1] - scratch[0];
                double area = Cross(u.X, u.Y, v.X, v.Y);
                if (!double.IsFinite(area) || area == 0) continue;
                output.Add(scratch[0]);
                output.Add(area > 0 ? scratch[j] : scratch[j + 1]);
                output.Add(area > 0 ? scratch[j + 1] : scratch[j]);
            }
        }
    }

    private static int ClipEdge(ReadOnlySpan<Vector3d> input, Span<Vector3d> output, DwgPoint2D a, DwgPoint2D b)
    {
        if (input.IsEmpty) return 0;
        var previous = input[^1];
        double prior = Distance(previous);
        int n = 0;
        foreach (var point in input)
        {
            double distance = Distance(point);
            if (prior < 0 && distance > 0 || prior > 0 && distance < 0)
                output[n++] = previous + (point - previous) * (prior / (prior - distance));
            if (distance >= 0) output[n++] = point;
            previous = point;
            prior = distance;
        }
        return n;

        double Distance(Vector3d p) => Cross(b.X - a.X, b.Y - a.Y, p.X - a.X, p.Y - a.Y);
    }

    private static bool IsSimple(List<DwgPoint2D> points)
    {
        static bool Opposite(double a, double b) => a < 0 && b > 0 || a > 0 && b < 0;
        for (int i = 0; i < points.Count; i++)
        {
            var a = points[i];
            var b = points[(i + 1) % points.Count];
            var next = points[(i + 2) % points.Count];
            if (OnSegment(a, b, next) || OnSegment(b, next, a)) return false;
            for (int j = i + 2; j < points.Count && (i != 0 || j != points.Count - 1); j++)
            {
                var c = points[j];
                var d = points[(j + 1) % points.Count];
                if (Opposite(Turn(a, b, c), Turn(a, b, d)) && Opposite(Turn(c, d, a), Turn(c, d, b))
                    || OnSegment(a, b, c) || OnSegment(a, b, d) || OnSegment(c, d, a) || OnSegment(c, d, b))
                    return false;
            }
        }
        return true;
    }

    private static double Cross(double ax, double ay, double bx, double by) => ax * by - ay * bx;
    private static double Turn(DwgPoint2D a, DwgPoint2D b, DwgPoint2D p) => Cross(b.X - a.X, b.Y - a.Y, p.X - a.X, p.Y - a.Y);
    private static bool OnSegment(DwgPoint2D a, DwgPoint2D b, DwgPoint2D p) => Turn(a, b, p) == 0
        && Math.Min(a.X, b.X) <= p.X && p.X <= Math.Max(a.X, b.X)
        && Math.Min(a.Y, b.Y) <= p.Y && p.Y <= Math.Max(a.Y, b.Y);
}
