using DwgIO.Model;

namespace DwgIO;

internal static class BulgeArc
{
    public const double MinimumSampledBulge = 1e-9;

    public static IEnumerable<DwgPoint2D> SampleInterior(DwgPoint2D start, DwgPoint2D end, double bulge)
    {
        double dx = end.X - start.X, dy = end.Y - start.Y;
        double chord = double.Hypot(dx, dy);
        if (chord <= 1e-12) yield break;

        double theta = 4.0 * Math.Atan(bulge);
        double radius = chord * (1.0 + bulge * bulge) / (4.0 * Math.Abs(bulge));
        double h = chord * (1.0 - bulge * bulge) / (4.0 * bulge);
        double cx = (start.X + end.X) * 0.5 - h * (dy / chord);
        double cy = (start.Y + end.Y) * 0.5 + h * (dx / chord);
        double a0 = Math.Atan2(start.Y - cy, start.X - cx);
        int steps = Math.Clamp((int)Math.Ceiling(Math.Abs(theta) / (Math.PI / 18)), 2, 64);
        for (int s = 1; s < steps; s++)
        {
            double a = a0 + theta * s / steps;
            yield return new DwgPoint2D(cx + radius * Math.Cos(a), cy + radius * Math.Sin(a));
        }
    }
}
