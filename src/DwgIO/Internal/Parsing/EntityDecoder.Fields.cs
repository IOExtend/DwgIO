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
    internal static int ReadCount(BitReaderMsb reader, string what, int minBitsPerItem, int cap, int bodyEndBit)
    {
        uint count = reader.ReadPackedInt();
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

    /// <summary>Reads a CMC colour in its R2004 and later layout, including the optional names.</summary>
    /// <remarks>
    /// Bit 0 of the colour byte announces a colour name and bit 1 a colour book name. Both are ordinary record
    /// strings, so they must be consumed or every later string of the record is read from the wrong place.
    /// </remarks>
    internal static DwgStoredColor ReadCmc(BitReaderMsb reader, RecordStringStream strings, int year)
    {
        ushort index = (ushort)reader.ReadPackedShort();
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
