using DwgIO.Model;

namespace DwgIO.Internal.Container;

/// <summary>
/// Enumerates the object records of a decompressed <c>AcDb:AcDbObjects</c> stream.
/// The stream starts with a 4-byte <c>0x0DCA</c> prefix; after it the records are
/// sequential: size prefix, handle-stream size in bits (R2010+ only, not counted by the
/// size prefix), type, handle, payload and a 16-bit CRC tile the whole stream exactly,
/// with no gaps between records. The <see cref="DwgHandleMap"/> stays useful as a
/// handle → offset lookup.
/// </summary>
internal static class ObjectStreamWalker
{
    private const int DefaultMaxRecords = 1 << 21;
    private const ushort RecordCrcSeed = 0xC0C1;

    /// <summary>
    /// Walks the object records sequentially and returns their inventory. The walk assumes records follow each
    /// other without gaps; when it stops at a broken record and <paramref name="mapOffsets"/> names an offset
    /// further on, it reports the gap and resumes at the next handle-map offset, so records after the gap are
    /// still inventoried.
    /// </summary>
    /// <param name="data">The decompressed AcDb:AcDbObjects stream.</param>
    /// <param name="r2010Plus">R2010 and later carry the handle-stream size in bits.</param>
    /// <param name="mapOffsets">Handle-map offsets into the stream, ascending, or null when the map is absent.</param>
    /// <param name="diagnostic">Receives one message per early stop or gap that was skipped.</param>
    /// <param name="maxRecords">Maximum number of object records to collect before stopping with a diagnostic.</param>
    /// <param name="classesByCode">Optional class table keyed by class number (500+) to resolve class names.</param>
    /// <param name="hasObjectSize">R2000–R2007 records store a 32-bit object size between the type and the handle.</param>
    public static IReadOnlyList<DwgObjectInfo> Walk(
        byte[] data,
        bool r2010Plus,
        IReadOnlyList<ulong>? mapOffsets = null,
        Action<string>? diagnostic = null,
        int maxRecords = DefaultMaxRecords,
        IReadOnlyDictionary<ushort, DwgClassInfo>? classesByCode = null,
        bool hasObjectSize = false)
    {
        var objects = new List<DwgObjectInfo>();
        int pos = StartOffset(data);
        while (pos + 2 < data.Length)
        {
            if (objects.Count >= maxRecords)
            {
                Report(diagnostic, $"object stream: stopped after reaching MaxObjectCount ({maxRecords})");
                break;
            }

            var (end, failure, nextPos) = TryReadRecord(data, pos, r2010Plus, hasObjectSize, objects, classesByCode);
            if (!end && failure is null)
            {
                pos = nextPos;
                continue;
            }

            // A zero run (padding, or bytes erased in the file) and a broken record both end the sequential
            // walk; a handle-map offset beyond the stop point resynchronises it.
            int stop = pos;
            string reason = end ? "zero run (padding or erased bytes)" : failure!;
            int resumed = ResumeAfterGap(data, mapOffsets, stop);
            if (resumed > stop)
            {
                Report(diagnostic, $"object stream: gap at {stop}: {reason}; skipped {resumed - stop} bytes to the next handle-map offset and resumed");
                pos = resumed;
                continue;
            }

            if (end)
            {
                break; // trailing padding: the stream ends here
            }

            Report(diagnostic, $"object stream: stopped at {stop}: {reason}");
            break;
        }

        return objects;
    }

    /// <summary>
    /// Reads the records an R13-R2000 object map points at, in stream order. Those releases keep no list of
    /// records other than the map, and bytes between mapped records can hold erased objects, so the area is not
    /// walked sequentially. A record is left out and reported when it does not fit before the next mapped
    /// record, cannot be read, or holds another handle than the map gives for its offset.
    /// </summary>
    /// <param name="data">The object area.</param>
    /// <param name="map">Object map with offsets into <paramref name="data"/>.</param>
    /// <param name="hasObjectSize">R2000 records store a 32-bit object size between the type and the handle.</param>
    /// <param name="verifyChecksums">Also leave out records whose CRC does not match.</param>
    /// <param name="diagnostic">Receives one message that counts the records left out.</param>
    /// <param name="classesByCode">Optional class table keyed by class number (500+) to resolve class names.</param>
    public static IReadOnlyList<DwgObjectInfo> ReadMapped(
        byte[] data,
        DwgHandleMap map,
        bool hasObjectSize,
        bool verifyChecksums = false,
        Action<string>? diagnostic = null,
        IReadOnlyDictionary<ushort, DwgClassInfo>? classesByCode = null)
    {
        var entries = map.Entries.OrderBy(e => e.Offset).ToList();
        var objects = new List<DwgObjectInfo>(entries.Count);
        int rejected = 0;
        string? firstFailure = null;
        for (int i = 0; i < entries.Count;)
        {
            ulong offset = entries[i].Offset;
            int next = i + 1;
            while (next < entries.Count && entries[next].Offset == offset)
            {
                next++;
            }

            // Bounding each record by the next one also keeps the work linear for a map with overlapping records.
            long limit = next < entries.Count ? Math.Min((long)entries[next].Offset, data.Length) : data.Length;
            string? failure = ReadMappedRecord(data, offset, limit, hasObjectSize, verifyChecksums, objects, classesByCode);
            for (; i < next; i++)
            {
                string? problem = failure
                    ?? (objects[^1].Handle == entries[i].Handle ? null : $"the record holds handle {objects[^1].Handle:X}");
                if (problem is not null)
                {
                    rejected++;
                    firstFailure ??= $"handle {entries[i].Handle:X} at {offset}: {problem}";
                }
            }

            if (failure is null && !HasEntry(entries, next, offset, objects[^1].Handle))
            {
                objects.RemoveAt(objects.Count - 1);
            }
        }

        if (rejected > 0)
        {
            Report(diagnostic, $"object map: {rejected} of {entries.Count} entries have no usable record; first: {firstFailure}");
        }

        return objects;
    }

    /// <summary>Whether one of the entries before <paramref name="end"/> with this offset names the handle.</summary>
    private static bool HasEntry(List<DwgHandleMapEntry> entries, int end, ulong offset, ulong handle)
    {
        for (int i = end - 1; i >= 0 && entries[i].Offset == offset; i--)
        {
            if (entries[i].Handle == handle)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Appends the record at <paramref name="offset"/> or returns why it cannot be used.</summary>
    private static string? ReadMappedRecord(byte[] data, ulong offset, long limit, bool hasObjectSize,
        bool verifyChecksums, List<DwgObjectInfo> objects, IReadOnlyDictionary<ushort, DwgClassInfo>? classesByCode)
    {
        if (offset >= (ulong)data.Length)
        {
            return "the offset is outside the object data";
        }

        int pos = (int)offset;
        long end = RecordEnd(data, pos);
        if (end > limit)
        {
            return limit < data.Length ? "the record overlaps the next one" : "the record runs past the end of the object data";
        }

        if (verifyChecksums
            && DwgCrc.Crc16(RecordCrcSeed, data.AsSpan(pos..((int)end - 2))) != (data[(int)end - 2] | (data[(int)end - 1] << 8)))
        {
            return "the record failed CRC verification";
        }

        var (isEmpty, failure, _) = TryReadRecord(data, pos, r2010Plus: false, hasObjectSize, objects, classesByCode);
        return isEmpty ? "the record is empty" : failure;
    }

    /// <summary>Offset after the CRC of the pre-R2010 record at <paramref name="pos"/>, as its size prefix
    /// declares it; it can lie past the end of <paramref name="data"/>.</summary>
    internal static long RecordEnd(byte[] data, int pos)
    {
        var (size, prefixLength) = ReadSizePrefix(data, pos);
        return (long)pos + prefixLength + size + 2;
    }

    /// <summary>Offset after the CRC of the pre-R2010 record at <paramref name="pos"/>, reading only its size
    /// prefix from <paramref name="data"/>; it can lie past the end of the source.</summary>
    internal static long RecordEnd(ByteSource data, int pos)
    {
        var (size, prefixLength) = ReadSizePrefix(data, pos);
        return (long)pos + prefixLength + size + 2;
    }

    /// <summary>Whether <paramref name="data"/> starts with the 4-byte 0x0DCA marker of the object stream.</summary>
    internal static bool HasStreamPrefix(ReadOnlySpan<byte> data) => data.StartsWith((ReadOnlySpan<byte>)[0xCA, 0x0D, 0, 0]);

    /// <summary>
    /// Tries to decode the record at <paramref name="pos"/>; on success appends it to <paramref name="objects"/>.
    /// Returns <c>End</c> true for a clean stream end (zero-length record) and <c>Failure</c> naming a broken
    /// record that a gap resync may recover from.
    /// </summary>
    private static (bool End, string? Failure, int NextPos) TryReadRecord(
        byte[] data,
        int pos,
        bool r2010Plus,
        bool hasObjectSize,
        List<DwgObjectInfo> objects,
        IReadOnlyDictionary<ushort, DwgClassInfo>? classesByCode)
    {
        int nextPos = pos;
        var (sizeBytes, prefixLength) = ReadSizePrefix(data, pos);
        if (sizeBytes == 0)
        {
            return (End: true, Failure: null, NextPos: nextPos); // zero-length record: trailing padding — stream end
        }

        int payloadStart = pos + prefixLength;
        int handleBitsWidth = 0;
        if (r2010Plus)
        {
            int? width = VarUIntWidth(data, payloadStart);
            if (width is null)
            {
                return (End: false, Failure: "no terminating byte in the handle-stream size", NextPos: nextPos);
            }

            handleBitsWidth = width.Value;
        }

        long payloadEndLong = (long)payloadStart + sizeBytes + handleBitsWidth;
        if (payloadEndLong + 2 > data.Length)
        {
            return (End: false, Failure: $"record of {sizeBytes} bytes runs past the stream end", NextPos: nextPos);
        }

        int payloadEnd = (int)payloadEndLong;
        try
        {
            // The bit-level payload starts right after the size prefix.
            int bitsStart = payloadStart;
            var reader = new BitReaderMsb(data[bitsStart..payloadEnd]);
            if (r2010Plus)
            {
                reader.ReadVarUInt(); // handle-stream size in bits
            }

            ushort typeCode = reader.ReadObjectType(r2010Plus);
            if (hasObjectSize)
            {
                reader.ReadRawUInt32(); // R2000–R2007 object size in bits (ODA 20.1)
            }

            var handle = reader.ReadHandle();
            string? className = typeCode >= 500 && classesByCode is not null && classesByCode.TryGetValue(typeCode, out var cls)
                ? cls.DisplayName
                : null;
            objects.Add(new DwgObjectInfo
            {
                StreamOffset = pos,
                SizeBytes = sizeBytes,
                TypeCode = typeCode,
                ClassName = className,
                Handle = handle.Value,
                StreamHandle = handle,
                BitsStart = bitsStart,
                BitsLength = payloadEnd - bitsStart,
            });
        }
        catch (DwgException ex)
        {
            return (End: false, Failure: $"torn record body ({ex.Message})", NextPos: nextPos);
        }

        return (End: false, Failure: null, NextPos: payloadEnd + 2);
    }

    /// <summary>The first handle-map offset strictly after <paramref name="stop"/>, or 0 when there is none.</summary>
    private static int ResumeAfterGap(byte[] data, IReadOnlyList<ulong>? mapOffsets, int stop)
    {
        if (mapOffsets is null)
        {
            return 0;
        }

        int low = 0;
        int high = mapOffsets.Count;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (mapOffsets[mid] <= (ulong)stop)
            {
                low = mid + 1;
            }
            else
            {
                high = mid;
            }
        }

        return low < mapOffsets.Count && mapOffsets[low] < (ulong)(data.Length - 2)
            ? (int)mapOffsets[low]
            : 0;
    }

    private static void Report(Action<string>? diagnostic, string message) => diagnostic?.Invoke(message);

    /// <summary>The 0x0DCA stream prefix occupies 4 bytes; otherwise the stream starts at 0.</summary>
    private static int StartOffset(byte[] data) =>
        HasStreamPrefix(data) ? 4 : 0;

    /// <summary>
    /// Byte-aligned size prefix: 15-bit little-endian words, 0x8000 marks a following word.
    /// Returns the value and the number of bytes consumed.
    /// </summary>
    private static (uint Value, int Consumed) ReadSizePrefix(byte[] data, int pos)
    {
        uint value = 0;
        uint shift = 0;
        int i = 0;
        while (true)
        {
            if (pos + i + 1 >= data.Length)
            {
                return (0, i + 2); // truncated tail: treat as end of stream
            }

            int lo = data[pos + i];
            int hi = data[pos + i + 1];
            i += 2;
            int word = (hi << 8) | lo;
            bool more = (word & 0x8000) != 0;
            value |= (uint)(word & 0x7FFF) << (int)shift;
            shift += 15;
            if (!more || shift >= 32)
            {
                return (value, i);
            }
        }
    }

    private static (uint Value, int Consumed) ReadSizePrefix(ByteSource data, int pos)
    {
        // A size prefix is at most three 15-bit words; read only those bytes, never the record itself.
        long remaining = data.Length - pos;
        int available = remaining <= 0 ? 0 : (int)Math.Min(6, remaining);
        byte[] bytes = available > 0 ? data.ReadBytes(pos, available) : [];
        uint value = 0;
        uint shift = 0;
        int i = 0;
        while (true)
        {
            if (i + 1 >= available)
            {
                return (0, i + 2); // truncated tail: treat as end of stream
            }

            int lo = bytes[i];
            int hi = bytes[i + 1];
            i += 2;
            int word = (hi << 8) | lo;
            bool more = (word & 0x8000) != 0;
            value |= (uint)(word & 0x7FFF) << (int)shift;
            shift += 15;
            if (!more || shift >= 32)
            {
                return (value, i);
            }
        }
    }

    /// <summary>Width of the byte-aligned variable-length integer at <paramref name="pos"/>, or null when unterminated.</summary>
    private static int? VarUIntWidth(byte[] data, int pos)
    {
        for (int i = 0; i < 10 && pos + i < data.Length; i++)
        {
            if ((data[pos + i] & 0x80) == 0)
            {
                return i + 1;
            }
        }

        return null;
    }
}
