using System.Globalization;
using System.Text.Json;
using DwgIO.Model;

namespace DwgIO.Json;

// Value writers for the type-specific entity objects. Numbers are written unrounded; a non-finite one becomes null.
// Each writer returns how many it replaced; an entity adds them up and calls ReportNonFiniteValues once.
public static partial class DwgJsonExporter
{
    /// <summary>Writes a point or vector member as <c>[x,y]</c>.</summary>
    internal static int WritePointArray(Utf8JsonWriter writer, string propertyName, DwgPoint2D point)
    {
        writer.WritePropertyName(propertyName);
        return WriteValues(writer, [point.X, point.Y]);
    }

    /// <summary>Writes a point or vector member as <c>[x,y,z]</c>.</summary>
    internal static int WritePointArray(Utf8JsonWriter writer, string propertyName, DwgPoint3D point)
    {
        writer.WritePropertyName(propertyName);
        return WriteValues(writer, [point.X, point.Y, point.Z]);
    }

    /// <summary>Writes a member with a list of <c>[x,y]</c> points.</summary>
    internal static int WritePointArrays(Utf8JsonWriter writer, string propertyName, IEnumerable<DwgPoint2D> points)
    {
        int nonFinite = 0;
        writer.WriteStartArray(propertyName);
        foreach (var point in points)
        {
            nonFinite += WriteValues(writer, [point.X, point.Y]);
            FlushWhenReady(writer);
        }

        writer.WriteEndArray();
        return nonFinite;
    }

    /// <summary>Writes a member with a list of <c>[x,y,z]</c> points.</summary>
    internal static int WritePointArrays(Utf8JsonWriter writer, string propertyName, IEnumerable<DwgPoint3D> points)
    {
        int nonFinite = 0;
        writer.WriteStartArray(propertyName);
        foreach (var point in points)
        {
            nonFinite += WriteValues(writer, [point.X, point.Y, point.Z]);
            FlushWhenReady(writer);
        }

        writer.WriteEndArray();
        return nonFinite;
    }

    /// <summary>Writes a member with a list of numbers.</summary>
    internal static int WriteNumberArray(Utf8JsonWriter writer, string propertyName, IEnumerable<double> values)
    {
        int nonFinite = 0;
        writer.WriteStartArray(propertyName);
        foreach (double value in values)
        {
            nonFinite += WriteNumberValueOrNull(writer, value);
            FlushWhenReady(writer);
        }

        writer.WriteEndArray();
        return nonFinite;
    }

    /// <summary>Writes a handle member as uppercase hex, or nothing for a null or absent reference.</summary>
    internal static void WriteHandle(Utf8JsonWriter writer, string propertyName, ulong? handle)
    {
        if (handle is ulong value and not 0)
        {
            writer.WriteString(propertyName, value.ToString("X", CultureInfo.InvariantCulture));
        }
    }

    /// <summary>Reports the values of one entity that were written as null, in a single message.</summary>
    internal static void ReportNonFiniteValues(DwgJsonExportOptions options, DwgEntity entity, string member, int count)
    {
        if (count > 0)
        {
            options.ReportDiagnostic?.Invoke(
                $"entity {entity.Handle:X}: {count} non-finite {member} value(s) written as null");
        }
    }

    private static int WriteValues(Utf8JsonWriter writer, ReadOnlySpan<double> values)
    {
        int nonFinite = 0;
        writer.WriteStartArray();
        foreach (double value in values)
        {
            nonFinite += WriteNumberValueOrNull(writer, value);
        }

        writer.WriteEndArray();
        return nonFinite;
    }

    private static int WriteNumberValueOrNull(Utf8JsonWriter writer, double value)
    {
        if (double.IsFinite(value))
        {
            writer.WriteNumberValue(value);
            return 0;
        }

        writer.WriteNullValue();
        return 1;
    }
}
