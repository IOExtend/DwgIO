using DwgIO.Internal.Container;
using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

// Field readers shared by the entity groups. The end of a record body is RecordStringStream.BodyEndBit.
internal static partial class EntityDecoder
{
    /// <summary>Reads an element count (BL) and rejects it before anything is allocated for the elements.</summary>
    /// <param name="reader">Reader at the count.</param>
    /// <param name="what">Name of the counted elements for the error message.</param>
    /// <param name="minBitsPerItem">Size of the smallest possible element in bits.</param>
    /// <param name="cap">Largest accepted count.</param>
    /// <param name="bodyEndBit">End of the record body, see <see cref="RecordStringStream.BodyEndBit"/>.</param>
    /// <exception cref="DwgException">The count is above the cap or its elements cannot fit in the body.</exception>
    internal static int ReadCount(BitReaderMsb reader, string what, int minBitsPerItem, int cap, int bodyEndBit) =>
        CheckCount(reader, reader.ReadPackedInt(), what, minBitsPerItem, cap, bodyEndBit);

    /// <summary>The check of <see cref="ReadCount"/> for a count that has been read already, with the reader after it.</summary>
    internal static int CheckCount(BitReaderMsb reader, uint count, string what, int minBitsPerItem, int cap, int bodyEndBit)
    {
        if (count > cap)
        {
            throw new DwgException($"{what} count ({count}) exceeds safety cap.");
        }

        long remainingBits = (long)bodyEndBit - reader.PositionBit;
        if ((long)count * minBitsPerItem > remainingBits)
        {
            throw new DwgException($"{what} count ({count}) does not fit in the record body.");
        }

        return (int)count;
    }

    /// <summary>Throws when the data read so far reaches past the end of the record body.</summary>
    /// <param name="reader">Reader after the data to check.</param>
    /// <param name="bodyEndBit">End of the record body, see <see cref="RecordStringStream.BodyEndBit"/>.</param>
    /// <param name="what">Name of the data for the error message.</param>
    internal static void EnsureWithinBody(BitReaderMsb reader, int bodyEndBit, string what)
    {
        if (reader.PositionBit > bodyEndBit)
        {
            throw new DwgException($"{what} crosses the end of the record body.");
        }
    }

    /// <summary>Reads a CMC colour. R2004 and later store a value and optional names; earlier releases only the index.</summary>
    /// <remarks>
    /// Bit 0 of the colour byte announces a colour name and bit 1 a colour book name. Both are ordinary record
    /// strings, so they must be consumed or every later string of the record is read from the wrong place.
    /// </remarks>
    internal static DwgStoredColor ReadCmc(BitReaderMsb reader, RecordStringStream strings, int year)
    {
        ushort index = (ushort)reader.ReadPackedShort();
        if (year < 2004)
        {
            // Releases before R2004 store the index alone (ODA 2.11). The value gets the colour method that later
            // releases, and DXF, state for that index: by block, by layer or an indexed colour.
            uint method = index switch { 0 => 0xC1000000, 256 => 0xC0000000, _ => 0xC3000000 | index };
            return new DwgStoredColor(index, method, 0);
        }

        uint packedColor = reader.ReadPackedInt();
        byte colorByte = reader.ReadRawByte();
        if ((colorByte & 1) != 0)
        {
            _ = strings.Read(reader, "CMC.colorName", year);
        }

        if ((colorByte & 2) != 0)
        {
            _ = strings.Read(reader, "CMC.bookName", year);
        }

        return new DwgStoredColor(index, packedColor, colorByte);
    }
}
