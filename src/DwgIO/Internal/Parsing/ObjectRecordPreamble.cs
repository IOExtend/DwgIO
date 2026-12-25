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
    /// carries no usable size here: R13 and R14 store it further on, in the common data, and a damaged size does
    /// not fit the record.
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
            handleStreamBits = HandleStreamBits(reader.ReadRawUInt32(), recordBits);
        }

        _ = reader.ReadHandle();
        return handleStreamBits;
    }

    /// <summary>
    /// Size of the trailing handle stream for a stored object size (R13 to R2007), or 0 when it does not fit.
    /// </summary>
    /// <param name="objectSizeBits">Size of the object data in bits, from the start of the payload.</param>
    /// <param name="recordBits">Length of the record payload in bits.</param>
    public static ulong HandleStreamBits(uint objectSizeBits, int recordBits) =>
        objectSizeBits < (uint)recordBits ? (ulong)(recordBits - objectSizeBits) : 0UL;

    /// <summary>Whether <see cref="ReadUpToHandle"/> finds the handle-stream position (R2000 and later).</summary>
    public static bool HasHandleStreamPosition(int year) => year >= 2000;

    /// <summary>
    /// Reads the xref fields that follow the entry name of a symbol table record (LAYER, BLOCK_RECORD, ...):
    /// the 64-flag, the xref index and the xref-dependent flag.
    /// </summary>
    /// <remarks>
    /// ODA 20.4 lists "64-flag B, xrefindex+1 BS, Xdep B" for every table record. Drawings before R2007
    /// follow that layout and always store the index. In R2010 and later drawings the index is stored only
    /// when the 64-flag is clear, which is how the reader has decoded those releases so far.
    /// </remarks>
    /// <returns>The xref-dependent flag.</returns>
    public static bool ReadTableEntryXrefFields(BitReaderMsb reader, int year)
    {
        bool flag64 = reader.ReadBit();
        if (year < 2007 || !flag64)
        {
            _ = reader.ReadPackedShort(); // xrefindex + 1
        }

        return reader.ReadBit(); // xref dependent
    }
}
