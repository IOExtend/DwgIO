using DwgIO.Model;

namespace DwgIO.Scene;

internal static class HatchBoundaries
{
    public static bool Fills(DwgHatchData hatch, DwgHatchLoop loop) =>
        loop.IsClosed && loop.Points.Count >= 3 && (hatch.Style switch
        {
            1 => (loop.Flags & (1 | 16)) != 0, // External or Outermost
            2 => (loop.Flags & 1) != 0, // External
            _ => true,
        });
}
