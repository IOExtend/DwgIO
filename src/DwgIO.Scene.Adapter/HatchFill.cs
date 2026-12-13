using DwgIO.Model;

namespace DwgIO.Scene;

internal static class HatchFill
{
    private readonly record struct Edge(DwgPoint2D Lower, DwgPoint2D Upper)
    {
        public double XAt(double y) => Lower.X + (Upper.X - Lower.X) * ((y - Lower.Y) / (Upper.Y - Lower.Y));
    }

    public static (List<DwgPoint2D> Vertices, List<int> Indices)? Triangulate(DwgHatchData hatch)
        => Triangulate(hatch.Loops.Where(loop => HatchBoundaries.Fills(hatch, loop)).Select(loop => loop.Points));

    internal static (List<DwgPoint2D> Vertices, List<int> Indices)? Triangulate(IEnumerable<IReadOnlyList<DwgPoint2D>> loops)
    {
        var edges = new List<Edge>();
        var elevations = new SortedSet<double>();
        foreach (var loop in loops)
        {
            for (int i = 0; i < loop.Count; i++)
            {
                var a = loop[i];
                var b = loop[(i + 1) % loop.Count];
                if (!double.IsFinite(a.X) || !double.IsFinite(a.Y)) return null;
                if (a.Y == b.Y) continue;
                edges.Add(a.Y < b.Y ? new Edge(a, b) : new Edge(b, a));
                elevations.Add(a.Y);
                elevations.Add(b.Y);
            }
        }

        edges.Sort((a, b) => a.Lower.Y.CompareTo(b.Lower.Y));
        var levels = elevations.ToArray();
        var active = new List<Edge>();
        var vertices = new List<DwgPoint2D>();
        var indices = new List<int>();
        int next = 0;
        // Between vertex elevations each pair of consecutive crossings bounds a filled trapezoid.
        for (int level = 0; level + 1 < levels.Length; level++)
        {
            double bottom = levels[level], top = levels[level + 1];
            double mid = bottom + (top - bottom) / 2;
            active.RemoveAll(e => e.Upper.Y <= bottom);
            while (next < edges.Count && edges[next].Lower.Y <= bottom)
            {
                active.Add(edges[next++]);
            }

            active.Sort((a, b) => a.XAt(mid).CompareTo(b.XAt(mid)));
            for (int i = 0; i + 1 < active.Count; i += 2)
            {
                var left = active[i];
                var right = active[i + 1];
                double leftBottom = left.XAt(bottom), rightBottom = right.XAt(bottom);
                double leftTop = left.XAt(top), rightTop = right.XAt(top);
                if (leftBottom >= rightBottom && leftTop >= rightTop) continue;

                int first = vertices.Count;
                vertices.Add(new DwgPoint2D(leftBottom, bottom));
                vertices.Add(new DwgPoint2D(rightBottom, bottom));
                vertices.Add(new DwgPoint2D(rightTop, top));
                vertices.Add(new DwgPoint2D(leftTop, top));
                if (leftBottom < rightBottom)
                {
                    indices.Add(first);
                    indices.Add(first + 1);
                    indices.Add(first + 2);
                }

                if (leftTop < rightTop)
                {
                    indices.Add(first);
                    indices.Add(first + 2);
                    indices.Add(first + 3);
                }
            }
        }

        return indices.Count > 0 ? (vertices, indices) : null;
    }
}
