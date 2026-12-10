using Vector3d = IOScene.Vector3d;

namespace DwgIO.Scene;

internal static class OcsAxes
{
    private const double MinimumNormalLength = 1e-12;

    public static bool IsValidNormal(Vector3d normal)
    {
        double length = normal.Length;
        return double.IsFinite(length) && length > MinimumNormalLength;
    }

    public static (Vector3d X, Vector3d Y, Vector3d Z) Basis(Vector3d normal, double twistRad)
    {
        double len = normal.Length;
        Vector3d n = len > MinimumNormalLength ? normal / len : Vector3d.UnitZ;
        Vector3d ax = Math.Abs(n.X) < 1.0 / 64.0 && Math.Abs(n.Y) < 1.0 / 64.0
            ? Vector3d.Cross(Vector3d.UnitY, n).Normalized()
            : Vector3d.Cross(Vector3d.UnitZ, n).Normalized();
        Vector3d ay = Vector3d.Cross(n, ax).Normalized();
        if (Math.Abs(twistRad) > 1e-12)
        {
            double c = Math.Cos(twistRad), s = Math.Sin(twistRad);
            return (ax * c + ay * s, -ax * s + ay * c, n);
        }

        return (ax, ay, n);
    }
}
