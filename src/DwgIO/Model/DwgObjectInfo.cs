namespace DwgIO.Model;

/// <summary>A DWG handle: 4-bit code + 4-bit byte counter + up to 8 bytes of payload.</summary>
/// <param name="Code">Reference type code (upper 4 bits of the first byte).</param>
/// <param name="Counter">Number of payload bytes that follow.</param>
/// <param name="Value">Handle value, big-endian across the payload bytes.</param>
public sealed record DwgHandle(byte Code, byte Counter, ulong Value)
{
    /// <summary>The handle value in hex, as AutoCAD displays handles.</summary>
    public override string ToString() => $"{Value:X}";

    /// <summary>
    /// Resolves this handle reference to an absolute handle relative to <paramref name="ownerHandle"/>
    /// (DWG handle codes 2–5 are absolute; 6 = owner + 1, 8 = owner - 1, 10 = owner + offset, 12 = owner - offset).
    /// </summary>
    /// <param name="ownerHandle">Absolute handle of the owning record.</param>
    /// <returns>The resolved target handle, or <c>0</c> for a null handle.</returns>
    public ulong ResolveTarget(ulong ownerHandle) => Code switch
    {
        6 => ownerHandle + 1,
        8 => ownerHandle > 0 ? ownerHandle - 1 : 0,
        10 => ownerHandle + Value,
        12 => ownerHandle >= Value ? ownerHandle - Value : 0,
        _ => Counter == 0 ? 0UL : Value,
    };
}

/// <summary>
/// Inventory of one record in the <c>AcDb:AcDbObjects</c> stream:
/// framing and identity only; the record body is decoded separately.
/// </summary>
public sealed record DwgObjectInfo
{
    /// <summary>Offset of the record start (its size prefix) within the decompressed stream.</summary>
    public required long StreamOffset { get; init; }

    /// <summary>Record payload size in bytes, as stored in the size prefix; excludes the record's own framing and CRC.</summary>
    public required uint SizeBytes { get; init; }

    /// <summary>Object type code (e.g. LINE, LWPOLYLINE).</summary>
    public required ushort TypeCode { get; init; }

    /// <summary>Optional resolved class name from <c>AcDb:Classes</c> for codes 500 and above.</summary>
    public string? ClassName { get; init; }

    /// <summary>Name for <see cref="TypeCode"/>: the AutoCAD or table name, the resolved class name from
    /// <c>AcDb:Classes</c>, or <c>Object_XX</c>/<c>Class_XX</c> when unresolved (see <see cref="DwgObjectTypes"/>).</summary>
    public string TypeName => ClassName ?? DwgObjectTypes.Name(TypeCode);

    /// <summary>Absolute object handle as read from the record (the value of <see cref="StreamHandle"/>).</summary>
    public required ulong Handle { get; init; }

    /// <summary>The record's own handle field, with its code and byte counter. If the handle map lists
    /// another handle for this offset, the record counts as one that the map does not list.</summary>
    public required DwgHandle StreamHandle { get; init; }

    /// <summary>Absolute stream offset where the bit-level payload begins (right after the size prefix).</summary>
    public required int BitsStart { get; init; }

    /// <summary>Length of the bit-level payload from <see cref="BitsStart"/> to the record CRC.</summary>
    public required int BitsLength { get; init; }
}
