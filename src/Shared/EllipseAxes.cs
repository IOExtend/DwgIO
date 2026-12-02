namespace DwgIO.Scene;

internal static class EllipseAxes
{
    public static bool TryGetMinor(double[] geometry, out (double X, double Y, double Z) minor)
    {
        minor = default;
        double nx = geometry[9], ny = geometry[10], nz = geometry[11];
        double normalLength = double.Hypot(double.Hypot(nx, ny), nz);
        double ratio = geometry[6];
        if (normalLength == 0 || !double.IsFinite(normalLength) || ratio <= 0 || !double.IsFinite(ratio))
        {
            return false;
        }

        nx /= normalLength;
        ny /= normalLength;
        nz /= normalLength;
        double mx = geometry[3] * ratio, my = geometry[4] * ratio, mz = geometry[5] * ratio;
        minor = (ny * mz - nz * my, nz * mx - nx * mz, nx * my - ny * mx);
        return double.IsFinite(minor.X) && double.IsFinite(minor.Y) && double.IsFinite(minor.Z);
    }
}
