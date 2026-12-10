using DwgIO.Internal.Container;

namespace DwgIO.Internal.Parsing;

/// <summary>
/// Reads the version-dependent start of an <c>AcDb:AcDbObjects</c> record, up to and including the object's
/// own handle, and works out where the trailing handle stream begins.
/// </summary>
internal static class ObjectRecordPreamble
{
    /// <summary>
    /// Reads the handle-stream size (R2010+), the object type, the object size (R2000–R2007) and the handle.
    /// </summary>
    /// <param name="reader">Reader positioned at the start of the record payload (right after the size prefix).</param>
    /// <param name="year">Release year of the drawing.</param>
    /// <param name="recordBits">Length of the record payload in bits.</param>
    /// <returns>
    /// The size of the trailing handle stream in bits, counted from the end of the payload, or 0 when the record
    /// carries no usable size (R13/R14, or a size that does not fit the record).
    /// </returns>
    public static ulong ReadUpToHandle(BitReaderMsb reader, int year, int recordBits)
    {
        ulong handleStreamBits = year >= 2010 ? reader.ReadVarUInt() : 0UL;
        _ = reader.ReadObjectType(year >= 2010);
        if (year is >= 2000 and < 2010)
        {
            // ODA 20.1/20.2: R2000–R2007 store "Obj size" (RL) right after the type. It is the size of the
            // object data in bits, measured from the start of the payload and excluding the trailing handles,
            // so the handle stream runs from that bit to the end of the record.
            uint objectSizeBits = reader.ReadRawUInt32();
            handleStreamBits = objectSizeBits < (uint)recordBits ? (ulong)(recordBits - objectSizeBits) : 0UL;
        }

        _ = reader.ReadHandle();
        return handleStreamBits;
    }

    /// <summary>Whether the records of this release carry a handle-stream position (R2000 and later).</summary>
    public static bool HasHandleStreamPosition(int year) => year >= 2000;
}
