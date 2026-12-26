using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

/// <summary>
/// Parses the decompressed <c>AcDb:Template</c> payload: a counted description string and the unit
/// system word (0 English, 1 metric). The description is 8-bit in the file codepage before R2007
/// and UTF-16 with the count including the NUL from R2007 on.
/// </summary>
internal static class TemplateParser
{
    public static DwgTemplate Parse(byte[] data, int year, int codepage)
    {
        var cursor = new MetadataByteCursor(data, codepage);
        string description = year >= 2007
            ? cursor.ReadUnicodeStringWithNul()
            : cursor.ReadAnsiString16();
        ushort measurement = cursor.ReadU16();
        if (measurement > 1)
        {
            throw new DwgException(
                $"Template measurement is {measurement}; only 0 (English) and 1 (metric) are defined.");
        }

        return new DwgTemplate
        {
            Description = description,
            Measurement = measurement,
        };
    }
}
