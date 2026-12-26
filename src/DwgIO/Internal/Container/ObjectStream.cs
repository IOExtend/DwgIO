using System.Buffers.Binary;
using DwgIO.Model;

namespace DwgIO.Internal.Container;

/// <summary>
/// Enumerates the object records of a decompressed <c>AcDb:AcDbObjects</c> stream.
/// The stream starts with a 4-byte <c>0x0DCA</c> prefix. A record is a size prefix, the handle-stream
/// size in bits (R2010+ only, not counted by the size prefix), type, handle, payload and a 16-bit CRC.
/// Records usually follow each other, but leftover bytes of earlier saves can lie between them and can
/// even look like a record. So the records the <see cref="DwgHandleMap"/> lists are read at their mapped
/// offsets first, and only the bytes between them are read in sequence.
/// </summary>
internal sealed class ObjectStreamWalker
{
    private const int DefaultMaxRecords = 1 << 21;
    private const ushort RecordCrcSeed = 0xC0C1;

    /// <summary>Covers the longest record header: handle-stream size (10 bytes), type (18 bits),
    /// object size (4 bytes) and handle (9 bytes).</summary>
    private const int MaxHeaderBytes = 32;

    /// <summary>A sound stream needs one CRC pass; nested records of a crafted map would need quadratic work.</summary>
    private const int MaxCrcPasses = 4;

    private readonly byte[] _data;
    private readonly bool _r2010Plus;
    private readonly bool _hasObjectSize;
    private readonly IReadOnlyDictionary<ushort, DwgClassInfo>? _classesByCode;
    private readonly Action<string>? _diagnostic;
    private readonly List<DwgObjectInfo> _objects = [];

    private int _uncheckedRecords;
    private int _firstUnchecked;
    private int _wrongCrcRecords;
    private DwgObjectInfo? _firstWrongCrc;

    // The unread range that is open, if any, and the first place in it that holds more than zeros.
    private int _gapStart = -1;
    private string _gapReason = string.Empty;
    private int _brokenAt;
    private string? _brokenReason;

    /// <param name="data">The decompressed AcDb:AcDbObjects stream.</param>
    /// <param name="r2010Plus">R2010 and later carry the handle-stream size in bits.</param>
    /// <param name="diagnostic">Receives the messages about gaps, early stops, limits and damaged records.</param>
    /// <param name="classesByCode">Optional class table keyed by class number (500+) to resolve class names.</param>
    /// <param name="hasObjectSize">R2000–R2007 records store a 32-bit object size between the type and the handle.</param>
    internal ObjectStreamWalker(
        byte[] data,
        bool r2010Plus,
        Action<string>? diagnostic = null,
        IReadOnlyDictionary<ushort, DwgClassInfo>? classesByCode = null,
        bool hasObjectSize = false)
    {
        _data = data;
        _r2010Plus = r2010Plus;
        _diagnostic = diagnostic;
        _classesByCode = classesByCode;
        _hasObjectSize = hasObjectSize;
    }

    /// <summary>Record bytes that went through the CRC check so far; at most four times the stream length.</summary>
    internal long CrcBytesRead { get; private set; }

    /// <summary>
    /// Returns the inventory of the object records in stream order.
    /// <para>With a map, a listed record (its handle matches the map entry for its offset) with a valid CRC is
    /// always kept. A listed record with a wrong CRC is kept and reported, unless a sound record contradicts it.
    /// Between the listed records, a record is kept only if its CRC is valid, its handle is not 0 and it does not
    /// run into a listed one; the rest is reported as a gap.</para>
    /// <para>Without a map the records are read in sequence up to the first unreadable one, and records with
    /// a wrong CRC are kept and reported.</para>
    /// </summary>
    /// <param name="data">The decompressed AcDb:AcDbObjects stream.</param>
    /// <param name="r2010Plus">R2010 and later carry the handle-stream size in bits.</param>
    /// <param name="mapEntries">Handle-map entries in any order, or null when the map is absent.</param>
    /// <param name="diagnostic">Receives the messages about gaps, early stops, limits and damaged records.</param>
    /// <param name="maxRecords">Maximum number of records to collect. It never removes a listed record.</param>
    /// <param name="classesByCode">Optional class table keyed by class number (500+) to resolve class names.</param>
    /// <param name="hasObjectSize">R2000–R2007 records store a 32-bit object size between the type and the handle.</param>
    public static IReadOnlyList<DwgObjectInfo> Walk(
        byte[] data,
        bool r2010Plus,
        IReadOnlyList<DwgHandleMapEntry>? mapEntries = null,
        Action<string>? diagnostic = null,
        int maxRecords = DefaultMaxRecords,
        IReadOnlyDictionary<ushort, DwgClassInfo>? classesByCode = null,
        bool hasObjectSize = false) =>
        new ObjectStreamWalker(data, r2010Plus, diagnostic, classesByCode, hasObjectSize).Run(mapEntries, maxRecords);

    /// <summary>Runs the walk described at <see cref="Walk"/>, once per instance.</summary>
    internal IReadOnlyList<DwgObjectInfo> Run(IReadOnlyList<DwgHandleMapEntry>? mapEntries, int maxRecords = DefaultMaxRecords)
    {
        int start = StartOffset(_data);
        if (mapEntries is { Count: > 0 })
        {
            var (offsets, handles) = SortByOffset(mapEntries, start);
            if (offsets.Length > 0)
            {
                var listed = ReadListedRecords(offsets, handles);
                ReadAroundListedRecords(listed, offsets, start, maxRecords);
            }
            else
            {
                ReadInSequence(start, maxRecords);
            }
        }
        else
        {
            ReadInSequence(start, maxRecords);
        }

        ReportUnchecked();

        if (_firstWrongCrc is { } first)
        {
            Report($"object stream: {_wrongCrcRecords} records have a wrong CRC and are kept; first: handle {first.Handle:X} at {first.StreamOffset}");
        }

        return _objects;
    }

    /// <summary>The map entries whose offset can hold a record, ascending by offset.</summary>
    private (int[] Offsets, ulong[] Handles) SortByOffset(IReadOnlyList<DwgHandleMapEntry> mapEntries, int start)
    {
        var offsets = new List<int>(mapEntries.Count);
        var handles = new List<ulong>(mapEntries.Count);
        ulong end = (ulong)Math.Max(0, _data.Length - 2);
        foreach (var entry in mapEntries)
        {
            if (entry.Offset >= (ulong)start && entry.Offset < end)
            {
                offsets.Add((int)entry.Offset);
                handles.Add(entry.Handle);
            }
        }

        int[] sortedOffsets = [.. offsets];
        ulong[] sortedHandles = [.. handles];
        Array.Sort(sortedOffsets, sortedHandles);
        return (sortedOffsets, sortedHandles);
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
        var walker = new ObjectStreamWalker(data, r2010Plus: false, diagnostic, classesByCode, hasObjectSize);
        var objects = walker._objects;
        int rejected = 0;
        string? firstFailure = null;

        // Check every mapped offset on its own first, so an entry that names no usable record
        // cannot become the boundary that makes a sound neighbouring record look like it overlaps it.
        var groups = new List<(int Start, int End, ulong Offset, Record Record, bool Usable, string? Failure)>();
        for (int i = 0; i < entries.Count;)
        {
            ulong offset = entries[i].Offset;
            int next = i + 1;
            while (next < entries.Count && entries[next].Offset == offset)
            {
                next++;
            }

            Record record = default;
            string? failure = null;
            if (offset >= (ulong)data.Length)
            {
                failure = "the offset is outside the object data";
            }
            else if (!walker.TryFrame((int)offset, out record, out failure))
            {
                failure ??= "the record is empty";
            }

            bool usable = false;
            for (int k = i; failure is null && k < next; k++)
            {
                usable |= entries[k].Handle == record.Handle.Value;
            }

            if (usable && verifyChecksums && !walker.IsCrcValid(record))
            {
                failure = "the record failed CRC verification";
                usable = false;
            }

            groups.Add((i, next, offset, record, usable, failure));
            i = next;
        }

        // Bound each record by the next usable one.
        var limits = new long[groups.Count];
        long nextLimit = data.Length;
        for (int g = groups.Count - 1; g >= 0; g--)
        {
            limits[g] = nextLimit;
            if (groups[g].Usable)
            {
                nextLimit = (long)groups[g].Offset;
            }
        }

        for (int g = 0; g < groups.Count; g++)
        {
            var (start, end, offset, record, usable, failure) = groups[g];
            if (offset < (ulong)data.Length && RecordEnd(data, (int)offset) > limits[g])
            {
                failure = limits[g] < data.Length ? "the record overlaps the next one" : "the record runs past the end of the object data";
            }

            for (int i = start; i < end; i++)
            {
                string? problem = failure
                    ?? (record.Handle.Value == entries[i].Handle ? null : $"the record holds handle {record.Handle.Value:X}");
                if (problem is not null)
                {
                    rejected++;
                    firstFailure ??= $"handle {entries[i].Handle:X} at {offset}: {problem}";
                }
            }

            if (failure is null && usable)
            {
                walker.Add(record, crcValid: true); // a wrong CRC is only looked for, and then rejected above, when asked to verify
            }
        }

        walker.ReportUnchecked();
        if (rejected > 0)
        {
            walker.Report($"object map: {rejected} of {entries.Count} entries have no usable record; first: {firstFailure}");
        }

        return objects;
    }

    /// <summary>Offset after the CRC of the pre-R2010 record at <paramref name="pos"/>, as its size prefix
    /// declares it; it can lie past the end of <paramref name="data"/>.</summary>
    internal static long RecordEnd(byte[] data, int pos)
    {
        var (size, prefixLength) = ReadSizePrefix(data, pos);
        return (long)pos + prefixLength + size + 2;
    }

    /// <summary>
    /// Reads the size prefix, type and handle of the pre-R2010 record at <paramref name="pos"/>, not its body.
    /// Returns the offset after its CRC, as the size declares it (it can lie past the end of
    /// <paramref name="data"/>), and its handle, or null when the bytes there frame no record.
    /// </summary>
    internal static (long End, ulong? Handle) ReadFrame(ByteSource data, int pos, bool hasObjectSize)
    {
        var (size, prefixLength) = ReadSizePrefix(data, pos);
        long end = (long)pos + prefixLength + size + 2;
        if (size == 0 || end > data.Length)
        {
            return (end, null);
        }

        try
        {
            var reader = new BitReaderMsb(data.ReadBytes(pos + prefixLength, (int)Math.Min(size, MaxHeaderBytes)));
            reader.ReadObjectType(r2010Plus: false);
            if (hasObjectSize)
            {
                reader.ReadRawUInt32();
            }

            return (end, reader.ReadHandle().Value);
        }
        catch (DwgException)
        {
            return (end, null);
        }
    }

    /// <summary>Whether <paramref name="data"/> starts with the 4-byte 0x0DCA marker of the object stream.</summary>
    internal static bool HasStreamPrefix(ReadOnlySpan<byte> data) => data.StartsWith((ReadOnlySpan<byte>)[0xCA, 0x0D, 0, 0]);

    /// <summary>
    /// Reads every mapped offset, whatever the bytes before it hold, and returns the listed records to keep.
    /// Those with a valid CRC ("confirmed") are all returned.
    /// </summary>
    private List<(Record Record, bool Confirmed)> ReadListedRecords(int[] offsets, ulong[] handles)
    {
        var matching = new List<(Record Record, bool Confirmed)>(offsets.Length);
        var confirmedHandles = new HashSet<ulong>();
        for (int i = 0; i < offsets.Length;)
        {
            int offset = offsets[i];
            bool framed = TryFrame(offset, out var record, out _);
            bool matches = false;
            for (; i < offsets.Length && offsets[i] == offset; i++)
            {
                matches |= framed && handles[i] == record.Handle.Value;
            }

            if (!matches)
            {
                continue;
            }

            bool confirmed = IsCrcValid(record);
            matching.Add((record, confirmed));
            if (confirmed)
            {
                confirmedHandles.Add(record.Handle.Value);
            }
        }

        // The size of a damaged record cannot be trusted, so the record gives way to any other evidence.
        var kept = new List<(Record Record, bool Confirmed)>(matching.Count);
        int confirmedEnd = 0;
        for (int i = 0; i < matching.Count; i++)
        {
            var (record, confirmed) = matching[i];
            if (confirmed)
            {
                confirmedEnd = Math.Max(confirmedEnd, record.End);
            }
            else if (record.Offset < confirmedEnd
                || (i + 1 < matching.Count && matching[i + 1].Record.Offset < record.End)
                || confirmedHandles.Contains(record.Handle.Value))
            {
                continue;
            }

            kept.Add((record, confirmed));
        }

        return kept;
    }

    /// <summary>
    /// Adds the listed records and the sound unlisted ones between them. A rejected record is skipped up to its
    /// declared end or the next mapped offset, whichever comes first. There is no byte-by-byte search: a 16-bit
    /// CRC passes by chance too often for that.
    /// </summary>
    private void ReadAroundListedRecords(List<(Record Record, bool Confirmed)> listed, int[] offsets, int start, int maxRecords)
    {
        int room = maxRecords - listed.Count;
        int provisional = listed.Count(entry => !entry.Confirmed);
        List<int>? tentative = null;
        bool excluded = false;
        int pos = start;
        int nextOffset = 0;
        for (int i = 0; i <= listed.Count; i++)
        {
            bool tail = i == listed.Count;
            if (!tail && !listed[i].Confirmed && listed[i].Record.Offset < pos)
            {
                continue; // a checksum-valid record already kept over this damaged map match
            }

            int limit = tail ? _data.Length : listed[i].Record.Offset;
            int lastStart = tail ? limit - 2 : limit; // one or two bytes at the stream end hold no record
            bool overridden = false;
            while (pos < lastStart)
            {
                // Once exclusion is final, the remaining listed records need no scan of their gaps.
                if (provisional == 0 && (excluded || (room < 0 && tentative is not null)))
                {
                    break;
                }

                while (nextOffset < offsets.Length && offsets[nextOffset] <= pos)
                {
                    nextOffset++;
                }

                int resume = nextOffset < offsets.Length ? offsets[nextOffset] : limit;
                if (!TryFrame(pos, out var record, out string? failure))
                {
                    Skip(pos, failure);
                    pos = resume;
                    continue;
                }

                if (record.End > limit)
                {
                    // A damaged map match is provisional: a checksum-valid record at the sequential
                    // boundary keeps its place and the damaged match gives way, unless the record runs
                    // into a listed record the map confirms.
                    if (listed[i].Confirmed
                        || !IsCrcValid(record)
                        || record.Handle.Value == 0
                        || RunsIntoConfirmed(listed, i, record.End))
                    {
                        Skip(pos, $"record of {record.SizeBytes} bytes runs into a record of the handle map");
                        pos = resume;
                        continue;
                    }

                    CloseGap(pos);
                    int replaced = 1;
                    while (i + replaced < listed.Count && listed[i + replaced].Record.Offset < record.End)
                    {
                        replaced++;
                    }

                    room += replaced - 1; // it takes one of the freed slots, so the limit never stops it
                    provisional -= replaced;
                    Add(record, crcValid: true);
                    pos = record.End;
                    overridden = true;
                    continue;
                }

                if (!IsCrcValid(record))
                {
                    Skip(pos, "record with a wrong CRC");
                    pos = Math.Min(record.End, resume);
                }
                else if (record.Handle.Value == 0)
                {
                    Skip(pos, "record with handle 0");
                    pos = Math.Min(record.End, resume);
                }
                else
                {
                    CloseGap(pos);
                    if (room > 0 || room + provisional > 0)
                    {
                        if (room <= 0)
                        {
                            // Later replacements may free slots. Keep the earliest candidates in place
                            // until then, without buffering more than the unresolved matches can free.
                            (tentative ??= []).Add(_objects.Count);
                        }

                        room--;
                        Add(record, crcValid: true);
                    }
                    else
                    {
                        excluded = true;
                    }

                    pos = record.End;
                }
            }

            if (!tail && !overridden)
            {
                CloseGap(limit);
                Add(listed[i].Record, listed[i].Confirmed);
                if (!listed[i].Confirmed)
                {
                    provisional--;
                }

                pos = Math.Max(pos, listed[i].Record.End);
            }
        }

        if (room < 0 && tentative is not null)
        {
            DropTentativeTail(tentative, Math.Min(-room, tentative.Count));
            excluded = true;
        }

        if (excluded)
        {
            ReportMaxRecords(maxRecords);
        }

        if (_gapStart >= 0 && _brokenReason is not null) // a zero size behind the last mapped offset counts as padding
        {
            Report($"object stream: stopped at {_brokenAt}: {_brokenReason}");
        }
    }

    /// <summary>Removes the latest tentative records, preserving the stream order of the records between them.</summary>
    private void DropTentativeTail(List<int> tentative, int count)
    {
        int next = tentative.Count - count;
        int write = tentative[next];
        for (int read = write; read < _objects.Count; read++)
        {
            if (next < tentative.Count && read == tentative[next])
            {
                next++;
            }
            else
            {
                _objects[write++] = _objects[read];
            }
        }

        _objects.RemoveRange(write, count);
    }

    /// <summary>Whether a kept record reaching <paramref name="end"/> covers a listed record with a valid CRC.</summary>
    private static bool RunsIntoConfirmed(List<(Record Record, bool Confirmed)> listed, int index, int end)
    {
        for (int j = index + 1; j < listed.Count && listed[j].Record.Offset < end; j++)
        {
            if (listed[j].Confirmed)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Without a map nothing tells a damaged record from leftover bytes, so every readable one is kept.</summary>
    private void ReadInSequence(int start, int maxRecords)
    {
        int pos = start;
        while (pos + 2 < _data.Length)
        {
            if (_objects.Count >= maxRecords)
            {
                ReportMaxRecords(maxRecords);
                return;
            }

            if (!TryFrame(pos, out var record, out string? failure))
            {
                if (failure is not null)
                {
                    Report($"object stream: stopped at {pos}: {failure}");
                }

                return;
            }

            Add(record, IsCrcValid(record));
            pos = record.End;
        }
    }

    /// <summary>Opens a gap at <paramref name="pos"/> or extends the open one. No failure means a zero size.</summary>
    private void Skip(int pos, string? failure)
    {
        if (_gapStart < 0)
        {
            _gapStart = pos;
            _gapReason = failure ?? "zero run (padding or erased bytes)";
            _brokenReason = null;
        }

        if (_brokenReason is null && failure is not null)
        {
            _brokenAt = pos;
            _brokenReason = failure;
        }
    }

    private void CloseGap(int end)
    {
        if (_gapStart >= 0)
        {
            Report($"object stream: gap at {_gapStart}: {_gapReason}; skipped {end - _gapStart} bytes to the next record and resumed");
            _gapStart = -1;
        }
    }

    private void Add(Record record, bool crcValid)
    {
        string? className = record.TypeCode >= 500 && _classesByCode is not null && _classesByCode.TryGetValue(record.TypeCode, out var cls)
            ? cls.DisplayName
            : null;
        var info = new DwgObjectInfo
        {
            StreamOffset = record.Offset,
            SizeBytes = record.SizeBytes,
            TypeCode = record.TypeCode,
            ClassName = className,
            Handle = record.Handle.Value,
            StreamHandle = record.Handle,
            BitsStart = record.BitsStart,
            BitsLength = record.CrcOffset - record.BitsStart,
        };
        _objects.Add(info);
        if (!crcValid)
        {
            _wrongCrcRecords++;
            _firstWrongCrc ??= info;
        }
    }

    /// <summary>Checks the CRC over the record from its size prefix. Past the work limit it returns false.</summary>
    private bool IsCrcValid(Record record)
    {
        int length = record.CrcOffset - record.Offset;
        if (CrcBytesRead + length > (long)MaxCrcPasses * _data.Length)
        {
            if (_uncheckedRecords++ == 0)
            {
                _firstUnchecked = record.Offset;
            }

            return false;
        }

        CrcBytesRead += length;
        return DwgCrc.Crc16(RecordCrcSeed, _data.AsSpan(record.Offset, length))
            == BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(record.CrcOffset));
    }

    /// <summary>
    /// Reads the size, type and handle of the record at <paramref name="pos"/>. When there is none,
    /// <paramref name="failure"/> says why, or is null for a zero size (padding or the stream end).
    /// </summary>
    private bool TryFrame(int pos, out Record record, out string? failure)
    {
        record = default;
        failure = null;
        var (sizeBytes, prefixLength) = ReadSizePrefix(_data, pos);
        if (sizeBytes == 0)
        {
            return false;
        }

        int bitsStart = pos + prefixLength; // the bit-level payload starts right after the size prefix
        int handleBitsWidth = 0;
        if (_r2010Plus)
        {
            int? width = VarUIntWidth(_data, bitsStart);
            if (width is null)
            {
                failure = "no terminating byte in the handle-stream size";
                return false;
            }

            handleBitsWidth = width.Value;
        }

        long payloadEnd = (long)bitsStart + sizeBytes + handleBitsWidth;
        if (payloadEnd + 2 > _data.Length)
        {
            failure = $"record of {sizeBytes} bytes runs past the stream end";
            return false;
        }

        try
        {
            int headerLength = (int)Math.Min(payloadEnd - bitsStart, MaxHeaderBytes);
            var reader = new BitReaderMsb(_data.AsSpan(bitsStart, headerLength).ToArray());
            if (_r2010Plus)
            {
                reader.ReadVarUInt(); // handle-stream size in bits
            }

            ushort typeCode = reader.ReadObjectType(_r2010Plus);
            if (_hasObjectSize)
            {
                reader.ReadRawUInt32(); // R2000–R2007 object size in bits (ODA 20.1)
            }

            record = new Record(pos, sizeBytes, bitsStart, (int)payloadEnd, typeCode, reader.ReadHandle());
            return true;
        }
        catch (DwgException ex)
        {
            failure = $"torn record body ({ex.Message})";
            return false;
        }
    }

    private void ReportUnchecked()
    {
        if (_uncheckedRecords > 0)
        {
            Report($"object stream: the CRC check stopped at its limit after {CrcBytesRead} bytes; {_uncheckedRecords} records were not checked and count as having a wrong CRC; first at {_firstUnchecked}");
        }
    }

    private void ReportMaxRecords(int maxRecords) =>
        Report($"object stream: stopped after reaching MaxObjectCount ({maxRecords})");

    private void Report(string message) => _diagnostic?.Invoke(message);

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

    /// <summary>The framing of one record; the CRC takes the two bytes at <paramref name="CrcOffset"/>.</summary>
    private readonly record struct Record(
        int Offset, uint SizeBytes, int BitsStart, int CrcOffset, ushort TypeCode, DwgHandle Handle)
    {
        public int End => CrcOffset + 2;
    }
}
