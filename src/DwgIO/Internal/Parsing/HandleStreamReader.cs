using DwgIO.Internal.Container;

namespace DwgIO.Internal.Parsing;

/// <summary>
/// Reads the handle references at the end of an object or entity record, in stored order. The common references
/// come first (<see cref="ObjectHandles"/>, <see cref="EntityHandles"/>); the type-specific ones follow.
/// </summary>
/// <remarks>
/// References have no field tags, so after a failed read the position of the next field is unknown.
/// Every later read then fails too, instead of returning a reference that belongs to another field.
/// </remarks>
/// <param name="reader">Positioned at the first reference, or null when the record has no usable handle stream.</param>
/// <param name="recordHandle">Handle of the record itself, the base of relative references.</param>
internal sealed class HandleStreamReader(BitReaderMsb? reader, ulong recordHandle)
{
    private bool _failed;

    /// <summary>Whether the record has a handle stream that can be located.</summary>
    public bool IsAvailable => reader is not null;

    /// <summary>Most references that can still follow; each takes at least one byte.</summary>
    public int MaxRemaining => reader is null || _failed ? 0 : reader.RemainingBits / 8;

    /// <summary>
    /// Locates the handle stream of a framed record (R2000 and later). The result is not
    /// <see cref="IsAvailable">available</see> when the size does not fit the record.
    /// </summary>
    /// <param name="record">The record payload.</param>
    /// <param name="recordHandle">Handle of the record.</param>
    /// <param name="handleStreamBits">Size from <see cref="ObjectRecordPreamble.ReadUpToHandle"/>.</param>
    /// <param name="minStartBit">First bit the handle stream may start at, normally the end of the data read so far.</param>
    public static HandleStreamReader Open(byte[] record, ulong recordHandle, ulong handleStreamBits, int minStartBit = 0)
    {
        ulong recordBits = (ulong)record.Length * 8;
        if (handleStreamBits == 0 || handleStreamBits > recordBits || recordBits - handleStreamBits < (ulong)minStartBit)
        {
            return new HandleStreamReader(null, recordHandle);
        }

        var reader = new BitReaderMsb(record);
        reader.SeekBit((int)(recordBits - handleStreamBits));
        return new HandleStreamReader(reader, recordHandle);
    }

    /// <summary>Reads the next reference.</summary>
    /// <param name="fieldKind">Kind the field has in the format, used when the stored code does not state one.</param>
    /// <exception cref="DwgException">The stream is missing, ends early or an earlier read failed.</exception>
    public HandleReference Read(HandleReferenceKind fieldKind = HandleReferenceKind.Unspecified)
    {
        if (reader is null || _failed)
        {
            throw new DwgException($"Record {recordHandle:X}: no readable handle reference at this position.");
        }

        try
        {
            return HandleReference.Resolve(reader.ReadHandle(), recordHandle, fieldKind);
        }
        catch (DwgException)
        {
            _failed = true;
            throw;
        }
    }

    /// <summary>Reads a counted list. A count the stream cannot hold is rejected before anything is allocated.</summary>
    /// <exception cref="DwgException">The list does not fit the stream, or a reference cannot be read.</exception>
    public HandleReference[] ReadMany(uint count, HandleReferenceKind fieldKind = HandleReferenceKind.Unspecified)
    {
        int available = MaxRemaining;
        if (count > (uint)available)
        {
            _failed = true;
            throw new DwgException($"Record {recordHandle:X}: {count} handle references declared, at most {available} present.");
        }

        if (count == 0)
        {
            return [];
        }

        var references = new HandleReference[count];
        for (int i = 0; i < references.Length; i++)
        {
            references[i] = Read(fieldKind);
        }

        return references;
    }
}
