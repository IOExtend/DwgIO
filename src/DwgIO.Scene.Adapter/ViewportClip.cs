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
    private readonly bool _curved;

    private ViewportClip(DwgPoint2D[] boundary, List<DwgPoint2D> vertices, List<int> triangles,
        bool curved = false, bool keepFillLocal = false)
    {
        _boundary = boundary;
        _vertices = vertices;
        _triangles = triangles;
        _curved = curved;
        KeepFillLocal = keepFillLocal;
        Min = new(boundary.Min(p => p.X), boundary.Min(p => p.Y), 0);
        Max = new(boundary.Max(p => p.X), boundary.Max(p => p.Y), 0);
    }

    public Vector3d Min { get; }
    public Vector3d Max { get; }
    public bool KeepFillLocal { get; }

    public static ViewportClip? Create(DwgViewportData viewport, DwgEntity entity, double scale)
    {
        if (entity.Kind == DwgEntityKind.Circle)
            return CreateCircle(viewport, entity, scale);
        if (entity.Kind == DwgEntityKind.Ellipse)
        {
            return entity.Geometry is { Length: 12 } ellipse &&
                DwgSceneReader.PaperEllipseOutline(ellipse, scale) is { } outline
                ? CreateCurvedOutline(viewport, outline, ellipse[11] < 0, scale)
                : null;
        }

        // The reader assembles legacy POLYLINE_2D into the same OCS triples as LWPOLYLINE.
        if (entity.TypeCode is not (0x4D or 0x0F) || entity.Geometry is not { Length: >= 8 } g || g[0] != 1
            || (g.Length - 2) % 3 != 0)
            return null;

        var normal = entity.PolylineExtrusion ?? new DwgPoint3D(0, 0, 1);
        if (normal.X != 0 || normal.Y != 0 || !double.IsFinite(normal.Z) || normal.Z == 0)
            return null;

        for (int i = 4; i < g.Length; i += 3)
            if (g[i] != 0)
                return OcsAxes.IsValidNormal(new Vector3d(normal.X, normal.Y, normal.Z))
                    ? CreateBulgedPolyline(viewport, entity, g, scale) : null;

        if (g.Length > 2 + 3 * (MaxBoundaryVertices + 1)) return null;

        var points = new List<DwgPoint2D>();
        for (int i = 2; i < g.Length; i += 3)
        {
            // The OCS X axis reverses for a downward normal; its Y axis does not.
            var p = new DwgPoint2D((g[i] * Math.Sign(normal.Z) - viewport.Center.X) * scale,
                (g[i + 1] - viewport.Center.Y) * scale);
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y))
                return null;
            if (points.Count == 0 || points[^1] != p) points.Add(p);
        }
        if (points[0] == points[^1]) points.RemoveAt(points.Count - 1);
        if (points.Count is < 3 or > MaxBoundaryVertices || !IsSimple(points)) return null;
        return HatchFill.Triangulate([points]) is { } fill
            ? new ViewportClip(points.ToArray(), fill.Vertices, fill.Indices) : null;
    }

    private static ViewportClip? CreateBulgedPolyline(DwgViewportData viewport, DwgEntity entity, double[] geometry, double scale)
    {
        // Use the same sampled arcs and rounded paper coordinates as the drawn border.
        var outline = DwgSceneReader.PaperBulgedPolylineOutline(geometry, entity.PolylineExtrusion, scale);
        if (outline is null) return null;
        double paperX = viewport.Center.X * scale, paperY = viewport.Center.Y * scale;
        var points = new List<DwgPoint2D>();
        foreach (var vertex in outline)
        {
            var p = new DwgPoint2D(vertex.X - paperX, vertex.Y - paperY);
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(vertex.Z)) return null;
            if (points.Count == 0 || points[^1] != p) points.Add(p);
            // Allow the final sample to close the outline without using another vertex.
            if (points.Count > MaxBoundaryVertices + 1) return null;
        }
        if (points.Count > 1 && points[0] == points[^1]) points.RemoveAt(points.Count - 1);
        return points.Count is >= 3 and <= MaxBoundaryVertices
            ? TriangulateRoundedOutline(points, paperX, paperY) : null;
    }

    private static ViewportClip? CreateCircle(DwgViewportData viewport, DwgEntity entity, double scale)
    {
        if (entity.Geometry is not { Length: 4 } geometry || !double.IsFinite(geometry[3]) || geometry[3] <= 0)
            return null;
        var normal = entity.CircularExtrusion ?? new DwgPoint3D(0, 0, 1);
        if (normal.X != 0 || normal.Y != 0 || !OcsAxes.IsValidNormal(new Vector3d(normal.X, normal.Y, normal.Z)))
            return null;

        // Start with the rendered vertices, including the OCS reflection and paper rounding.
        var outline = DwgSceneReader.PaperCircleOutline(geometry, entity.CircularExtrusion, scale);
        return CreateCurvedOutline(viewport, outline, normal.Z < 0, scale);
    }

    private static ViewportClip? CreateCurvedOutline(DwgViewportData viewport, Vector3d[] outline, bool clockwise, double scale)
    {
        double paperX = viewport.Center.X * scale, paperY = viewport.Center.Y * scale;
        var points = new List<DwgPoint2D>(outline.Length);
        foreach (var vertex in outline)
        {
            var p = new DwgPoint2D(vertex.X - paperX, vertex.Y - paperY);
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(vertex.Z)) return null;
            if (points.Count == 0 || points[^1] != p) points.Add(p);
        }
        if (points[0] == points[^1]) points.RemoveAt(points.Count - 1);
        if (points.Count < 3) return null;
        if (clockwise) points.Reverse();

        var center = new DwgPoint2D(0.5 * points.Min(p => p.X) + 0.5 * points.Max(p => p.X),
            0.5 * points.Min(p => p.Y) + 0.5 * points.Max(p => p.Y));
        var triangles = new List<int>(points.Count * 3);
        for (int i = 0; i < points.Count; i++)
        {
            int next = (i + 1) % points.Count;
            double turn = Turn(center, points[i], points[next]);
            if (turn < 0)
            {
                // Rounding to paper coordinates can dent a narrow curve. Once the
                // center is outside an edge's interior half-plane, the fan can spill.
                return TriangulateRoundedOutline(points, paperX, paperY);
            }
            if (!(turn > 0)) continue;
            triangles.Add(points.Count);
            triangles.Add(i);
            triangles.Add(next);
        }
        if (triangles.Count == 0) return null;
        var vertices = new List<DwgPoint2D>(points) { center };
        return new ViewportClip(points.ToArray(), vertices, triangles, curved: true);
    }

    private static ViewportClip? TriangulateRoundedOutline(List<DwgPoint2D> points, double paperX, double paperY)
    {
        if (!IsSimple(points)) return null;

        // Sweep across the coarser paper axis: the strip boundaries then use the
        // original coordinates instead of interpolating values that cannot be placed on paper.
        bool transpose = Math.Abs(paperX) > Math.Abs(paperY);
        var loop = transpose ? points.Select(p => new DwgPoint2D(p.Y, p.X)).ToArray() : points.ToArray();
        if (HatchFill.Triangulate([loop]) is not { } fill) return null;
        if (transpose)
        {
            for (int i = 0; i < fill.Vertices.Count; i++)
                fill.Vertices[i] = new DwgPoint2D(fill.Vertices[i].Y, fill.Vertices[i].X);
            for (int i = 0; i < fill.Indices.Count; i += 3)
                (fill.Indices[i + 1], fill.Indices[i + 2]) = (fill.Indices[i + 2], fill.Indices[i + 1]);
        }
        return new ViewportClip(points.ToArray(), fill.Vertices, fill.Indices, curved: true, keepFillLocal: true);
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
        Span<(double From, double To)> boundaryRuns = stackalloc (double, double)[_boundary.Length];
        int boundaryRunCount = 0;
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
                double ta = Parameter(a), tb = Parameter(b);
                double from = Math.Max(0, Math.Min(ta, tb)), to = Math.Min(1, Math.Max(ta, tb));
                if (from < to)
                {
                    cuts.Add(from);
                    cuts.Add(to);
                    boundaryRuns[boundaryRunCount++] = (from, to);
                }
            }
        }
        cuts.Sort();
        double? runStart = null;
        for (int i = 0; i + 1 < cuts.Count; i++)
        {
            double from = cuts[i], to = cuts[i + 1];
            if (from == to) continue;
            // An interpolated midpoint may round to the wrong side of a coincident edge.
            bool onBoundary = false;
            foreach (var run in boundaryRuns[..boundaryRunCount])
            {
                if (from >= run.From && to <= run.To)
                {
                    onBoundary = true;
                    break;
                }
            }
            if (onBoundary || Contains(At(from + (to - from) / 2))) runStart ??= from;
            else if (runStart is double t)
            {
                emit(At(t), At(from));
                runStart = null;
            }
        }
        if (runStart is double rest) emit(At(rest), end);

        Vector3d At(double t) => t == 1 ? end : start + d * t;
        double Parameter(DwgPoint2D p) => Math.Abs(d.X) >= Math.Abs(d.Y)
            ? (p.X - start.X) / d.X : (p.Y - start.Y) / d.Y;
    }

    public bool TryPlaceSegment(Vector3d start, Vector3d end, Vector3d paperCenter, out Vector3d from, out Vector3d to)
    {
        from = paperCenter + start;
        to = paperCenter + end;
        if (!_curved) return true;

        double width = Max.X - Min.X, height = Max.Y - Min.Y;
        double xUlp = Math.BitIncrement(width) - width, yUlp = Math.BitIncrement(height) - height;
        bool startFits = Fits(start, from), endFits = Fits(end, to);
        if (startFits && endFits) return true;

        var interior = startFits ? start : endFits ? end : Midpoint(start, end);
        var paperInterior = paperCenter + interior;
        if (!Fits(interior, paperInterior)) return false;
        if (!startFits) from = RoundInward(start, interior, paperInterior);
        if (!endFits) to = RoundInward(end, interior, paperInterior);
        return true;

        bool Fits(Vector3d local, Vector3d paper)
        {
            var rounded = paper - paperCenter;
            // Ignore roundoff at the mask's own resolution, but check the actual
            // emitted point when translating to paper loses significant local bits.
            return (Math.Abs(rounded.X - local.X) <= xUlp && Math.Abs(rounded.Y - local.Y) <= yUlp)
                || Contains(rounded);
        }

        Vector3d RoundInward(Vector3d outside, Vector3d inside, Vector3d placed)
        {
            while (true)
            {
                var mid = Midpoint(outside, inside);
                if (mid == outside || mid == inside) return placed;
                var paper = paperCenter + mid;
                if (Fits(mid, paper))
                {
                    inside = mid;
                    placed = paper;
                }
                else
                {
                    outside = mid;
                }
            }
        }

        static Vector3d Midpoint(Vector3d a, Vector3d b) => a * 0.5 + b * 0.5;
    }

    public void ClipTriangle(Vector3d a, Vector3d b, Vector3d c, List<Vector3d> output)
    {
        ReadOnlySpan<Vector3d> triangle = [a, b, c];
        ClipConvexPolygon(triangle, output);
    }

    public void ClipConvexPolygon(ReadOnlySpan<Vector3d> subject, List<Vector3d> output)
    {
        if (subject.Length < 3) return;

        // Intersect the convex subject with the disjoint triangles of the clip polygon.
        Span<Vector3d> polygon = stackalloc Vector3d[subject.Length + 3];
        Span<Vector3d> scratch = stackalloc Vector3d[subject.Length + 3];
        for (int i = 0; i < _triangles.Count; i += 3)
        {
            subject.CopyTo(polygon);
            var p = _vertices[_triangles[i]];
            var q = _vertices[_triangles[i + 1]];
            var r = _vertices[_triangles[i + 2]];
            int n = ClipEdge(polygon[..subject.Length], scratch, p, q);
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
