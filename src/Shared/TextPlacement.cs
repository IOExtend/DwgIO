using DwgIO.Model;

namespace DwgIO.Scene;

internal static class TextPlacement
{
    // Columns run left to right, rows run top to bottom. Row -1 is the text baseline.
    public static (int Column, int Row) Alignment(DwgEntityKind kind, double[] geometry)
    {
        if (kind == DwgEntityKind.MText && geometry.Length >= 7 && geometry[6] is >= 1 and <= 9)
        {
            int attachment = (int)geometry[6] - 1;
            return (attachment % 3, attachment / 3);
        }

        if (kind is not (DwgEntityKind.Text or DwgEntityKind.Attrib or DwgEntityKind.AttDef) || geometry.Length < 9)
        {
            return (0, kind == DwgEntityKind.MText ? 0 : -1);
        }

        int column = geometry[7] switch { 1 or 4 => 1, 2 => 2, _ => 0 };
        int row = geometry[8] switch { 1 => 2, 2 => 1, 3 => 0, _ => geometry[7] == 4 ? 1 : -1 };
        return (column, row);
    }

    public static (double MinX, double MinY, double MaxX, double MaxY) EstimateBounds(
        double x, double y, double height, double rotation, string text, int column, int row, double lineSpacing = 1.25)
    {
        string[] lines = text.Split('\n');
        double width = lines.Max(line => EstimateLineWidth(line, height));
        double blockHeight = height * (1 + lineSpacing * (lines.Length - 1));
        double left = -width * column / 2;
        double top = row < 0 ? -height : -blockHeight * row / 2;
        double cos = Math.Cos(rotation), sin = Math.Sin(rotation);
        double centerX = left + width / 2, centerY = top + blockHeight / 2;
        double projectedX = x + centerX * cos + centerY * sin;
        double projectedY = y - centerX * sin + centerY * cos;
        double halfWidth = (width * Math.Abs(cos) + blockHeight * Math.Abs(sin)) / 2;
        double halfHeight = (width * Math.Abs(sin) + blockHeight * Math.Abs(cos)) / 2;
        return (projectedX - halfWidth, projectedY - halfHeight, projectedX + halfWidth, projectedY + halfHeight);
    }

    private static double EstimateLineWidth(string line, double height)
    {
        // SVG chooses the local sans-serif font. Keep the ordinary estimate, but allow up to
        // an em for wide Latin capitals instead of clipping long runs of them at the viewport.
        int wide = 0;
        foreach (char c in line)
            if (c is 'M' or 'W') wide++;

        return height * Math.Max(1, line.Length) * 0.6 + height * wide * 0.4;
    }
}
