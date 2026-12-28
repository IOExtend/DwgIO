using System.Buffers.Binary;
using System.Collections;
using DwgIO.Internal.Parsing;
using DwgIO.Model;

namespace DwgIO.Internal.Container;

/// <summary>
/// The container of R13, R14 and R2000 files: a table of section locators after the version prefix that
/// points at plain, contiguous sections (ODA DWG specification, R13-R15 file header).
/// </summary>
/// <remarks>
/// Two sections of the catalog have no locator. The thumbnail is found through the preview offset of the file
/// prefix. The object records lie between the other sections and are found only through the object map, whose
/// offsets are absolute file offsets; the range they span is presented as <c>AcDb:AcDbObjects</c>, and
/// <see cref="ReadHandleMap"/> converts the offsets to positions in that section, as later releases store them.
/// </remarks>
internal sealed class R13R15Container : ISectionContainer
{
    /// <summary><see cref="SectionEntry.SectionId"/> of a section that has no locator record.</summary>
    public const uint NoLocatorId = uint.MaxValue;

    private const int LocatorCountOffset = 0x15;
    private const int LocatorTableOffset = 0x19;
    private const int LocatorSize = 9;
    private const int MaxLocatorCount = byte.MaxValue + 1; // each locator must have a unique byte ID
    private const int CrcSize = 2;
    private const int SentinelSize = 16;
    private const ushort SectionCrcSeed = 0xC0C1;
    private const string ObjectsName = "AcDb:AcDbObjects";
    private const string PreviewName = "AcDb:Preview";
    private const string HandlesName = "AcDb:Handles";

    private readonly Dictionary<SectionEntry, int> _offsets;
    private readonly (int Start, int End)[] _confirmedSectionRanges;
    private readonly (int Start, int End)[] _unconfirmedSectionRanges;
    private readonly List<string> _parseDiagnostics;
    private readonly long _maxSectionBytes;
    private readonly long _maxDecompressedBytes;
    private readonly int _firstDataOffset;
    private readonly HashSet<DwgHandleMapEntry> _inSectionEntries = [];
    private SectionEntry? _handleMapSection;
    private byte[]? _handleMapBytes;
    private DwgHandleMap? _parsedHandleMap;
    private BitArray? _outOfRangeMapRows;
    private int _objectsOffset;
    private long _bytesRead;

    private R13R15Container(
        SectionMap sectionMap,
        Dictionary<SectionEntry, int> offsets,
        IReadOnlyDictionary<SectionEntry, int> confirmedEnds,
        List<string> parseDiagnostics,
        int firstDataOffset,
        long maxDecompressedBytes,
        long maxSectionBytes)
    {
        SectionMap = sectionMap;
        _offsets = offsets;
        // Snapshot the locators and preview before adding the inferred object section. Merge overlaps so
        // each map offset can be checked in logarithmic time even when the table has unknown locator IDs.
        // Bytes up to a confirmed end stay authoritative; the others allow record recovery when a damaged
        // size stretches a section over the object area.
        var confirmed = new List<(int Start, int End)>();
        var unconfirmed = new List<(int Start, int End)>();
        foreach (var (section, start) in offsets.OrderBy(pair => pair.Value))
        {
            int end = start + (int)section.Size;
            if (confirmedEnds.TryGetValue(section, out int confirmedEnd))
            {
                AddRange(confirmed, start, confirmedEnd);
                if (end <= confirmedEnd)
                {
                    continue;
                }
            }

            AddRange(unconfirmed, start, end);
        }
        _confirmedSectionRanges = [.. confirmed];
        _unconfirmedSectionRanges = [.. unconfirmed];
        _parseDiagnostics = parseDiagnostics;
        _firstDataOffset = firstDataOffset;
        _maxDecompressedBytes = maxDecompressedBytes;
        _maxSectionBytes = maxSectionBytes;
    }

    private static ReadOnlySpan<byte> LocatorSentinel =>
        [0x95, 0xA0, 0x4E, 0x28, 0x99, 0x82, 0x1A, 0xE5, 0x5E, 0x41, 0xE0, 0x5F, 0x9D, 0x3A, 0x4D, 0x00];

    private static ReadOnlySpan<byte> PreviewSentinel =>
        [0x1F, 0x25, 0x6D, 0x07, 0xD4, 0x36, 0x28, 0x28, 0x9D, 0x57, 0xCA, 0x3F, 0x9D, 0x44, 0x10, 0x2B];

    private static ReadOnlySpan<byte> PreviewEndSentinel =>
        [0xE0, 0xDA, 0x92, 0xF8, 0x2B, 0xC9, 0xD7, 0xD7, 0x62, 0xA8, 0x35, 0xC0, 0x62, 0xBB, 0xEF, 0xD4];

    /// <inheritdoc/>
    public SectionMap SectionMap { get; }

    /// <inheritdoc/>
    public int? PageCount => null;

    /// <summary>Findings of the parse that do not prevent reading the file.</summary>
    public IReadOnlyList<string> ParseDiagnostics => _parseDiagnostics;

    /// <summary>Whether catalog discovery rejected <c>AcDb:Handles</c> because of a checksum or read limit.
    /// Its offsets are not to be used; <see cref="ParseDiagnostics"/> reports it.</summary>
    public bool IsHandleMapRejected { get; private set; }

    /// <summary>Offset within the object section after the stream marker, or zero if none was included.</summary>
    public int ObjectRecordsStartOffset { get; private set; }

    /// <summary>Parses the locator table and locates the preview and the object area.</summary>
    /// <exception cref="DwgException">The table is truncated, has no end sentinel, repeats a record number or
    /// points outside the file, or its CRC is wrong while <paramref name="verifyChecksums"/> is set.</exception>
    public static R13R15Container Parse(
        byte[] file,
        bool verifyChecksums = false,
        long maxDecompressedBytes = DwgReaderOptions.DefaultMaxDecompressedBytes,
        long maxSectionBytes = DwgReaderOptions.DefaultMaxSectionBytes,
        int maxObjectCount = DwgHandleMap.DefaultMaxEntries) =>
        Parse(new MemoryByteSource(file), verifyChecksums, maxDecompressedBytes, maxSectionBytes, maxObjectCount);

    /// <summary>Parses the locator table and locates the preview and the object area from a random-access source.</summary>
    /// <exception cref="DwgException">The table is truncated, has no end sentinel, repeats a record number or
    /// points outside the file, or its CRC is wrong while <paramref name="verifyChecksums"/> is set.</exception>
    public static R13R15Container Parse(
        ByteSource source,
        bool verifyChecksums = false,
        long maxDecompressedBytes = DwgReaderOptions.DefaultMaxDecompressedBytes,
        long maxSectionBytes = DwgReaderOptions.DefaultMaxSectionBytes,
        int maxObjectCount = DwgHandleMap.DefaultMaxEntries)
    {
        long fileLength = source.Length;
        if (fileLength > Array.MaxLength)
        {
            throw new DwgException($"An R13-R2000 drawing of {fileLength} bytes is too large to read.");
        }

        if (fileLength < LocatorTableOffset + CrcSize + SentinelSize)
        {
            throw new DwgException($"File too short for a section-locator table: {fileLength} bytes.");
        }

        uint count = ReadUInt32(source, LocatorCountOffset);
        if (count > (ulong)(fileLength - LocatorTableOffset - CrcSize - SentinelSize) / LocatorSize)
        {
            throw new DwgException($"Section-locator table declares {count} records, more than the file can hold.");
        }
        if (count > MaxLocatorCount)
        {
            throw new DwgException($"Section-locator table declares {count} records, more than the {MaxLocatorCount} distinct locator IDs.");
        }

        var diagnostics = new List<string>();
        int crcOffset = LocatorTableOffset + (int)count * LocatorSize;
        int tableEnd = crcOffset + CrcSize + SentinelSize;
        byte[] head = source.ReadBytes(0, tableEnd);
        if (!head.AsSpan(crcOffset + CrcSize, SentinelSize).SequenceEqual(LocatorSentinel))
        {
            throw new DwgException("Section-locator table is missing its end sentinel.");
        }

        bool locatorCrcValid = CheckLocatorCrc(head, count, crcOffset, verifyChecksums, diagnostics);

        var sections = new List<SectionEntry>();
        var offsets = new Dictionary<SectionEntry, int>(ReferenceEqualityComparer.Instance);
        var confirmedEnds = new Dictionary<SectionEntry, int>(ReferenceEqualityComparer.Instance);
        var seen = new HashSet<byte>();
        for (int i = 0; i < (int)count; i++)
        {
            var record = head.AsSpan(LocatorTableOffset + i * LocatorSize, LocatorSize);
            byte number = record[0];
            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(record[1..]);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(record[5..]);
            if (!seen.Add(number))
            {
                throw new DwgException($"Section-locator table repeats record {number}.");
            }

            if (size == 0)
            {
                continue; // a section the file does not have
            }

            if (offset < (uint)tableEnd || (ulong)offset + size > (ulong)fileLength)
            {
                throw new DwgException(
                    $"Section locator {number} ({SectionName(number)}) points outside the file data: " +
                    $"offset {offset}, size {size}, file length {fileLength}.");
            }

            var entry = AddSection(sections, offsets, SectionName(number), number, (int)offset, (int)size);
            // The table CRC covers the stored numbers, not the bytes they describe, so a section that frames
            // itself decides where it ends.
            int locatorEnd = (int)offset + (int)size;
            if (FindFramedEnd(source, number, (int)offset) is int framedEnd)
            {
                confirmedEnds.Add(entry, framedEnd);
                if (framedEnd != locatorEnd)
                {
                    diagnostics.Add($"{entry.Name}: the section locator gives {size} bytes, but the section's own size " +
                        $"and end sentinel give {framedEnd - (int)offset}. The latter separate it from the object records.");
                }
            }
            else if (locatorCrcValid)
            {
                confirmedEnds.Add(entry, locatorEnd);
            }
        }

        foreach (byte required in (ReadOnlySpan<byte>)[0, 1, 2])
        {
            if (!sections.Exists(s => s.SectionId == required))
            {
                diagnostics.Add($"Section-locator table has no {SectionName(required)} section (record {required}).");
            }
        }

        LocatePreview(source, head, fileLength, tableEnd, sections, offsets, diagnostics, confirmedEnds);

        var container = new R13R15Container(new SectionMap { Sections = sections }, offsets, confirmedEnds,
            diagnostics, tableEnd, maxDecompressedBytes, maxSectionBytes);
        container.LocateObjects(source, sections, verifyChecksums, maxObjectCount,
            hasObjectSize: head.AsSpan().StartsWith("AC1015"u8));
        return container;
    }

    /// <summary>
    /// Copies one section out of the file. With <paramref name="verifyChecksums"/> the CRC of the header and
    /// class sections and of each object map block is checked as well; the other sections store none here, and
    /// object records carry their own (see <see cref="ObjectStreamWalker.ReadMapped"/>).
    /// </summary>
    public byte[] ReadSection(
        ByteSource source,
        SectionEntry entry,
        bool verifyChecksums = false,
        Action<string>? reportDiagnostic = null,
        List<SectionPageLayout>? pageLayout = null)
    {
        if (!_offsets.TryGetValue(entry, out int offset) || entry.Size > (ulong)Math.Max(0, source.Length - offset))
        {
            throw new DwgException($"Section '{entry.Name}' is outside the file.");
        }

        if (entry.Size > (ulong)_maxSectionBytes)
        {
            throw new DwgException($"Section '{entry.Name}' has {entry.Size} bytes, more than the limit of {_maxSectionBytes}.");
        }

        if (Interlocked.Add(ref _bytesRead, (long)entry.Size) > _maxDecompressedBytes)
        {
            throw new DwgException($"Sections of this file expand to more than {_maxDecompressedBytes} bytes in total.");
        }

        byte[] data = source.ReadBytes(offset, (int)entry.Size);
        if (verifyChecksums)
        {
            VerifySectionCrc(entry, data);
        }

        pageLayout?.Add(new SectionPageLayout(0, data.Length, offset, IsStoredUncompressed: true));
        return data;
    }

    /// <summary>
    /// Returns the <c>AcDb:Handles</c> bytes already read and accounted for while locating the object area.
    /// The result is reused by the document so the section is not read or charged twice.
    /// </summary>
    public bool TryGetHandleMapSection(SectionEntry entry, out byte[] bytes)
    {
        if (_handleMapBytes is { } data && ReferenceEquals(_handleMapSection, entry))
        {
            bytes = data;
            return true;
        }

        bytes = [];
        return false;
    }

    /// <summary>Drops the bytes <see cref="TryGetHandleMapSection"/> hands out. They are a raw section buffer, so
    /// the document releases them once it has read the object map, or has not asked for it.</summary>
    public void ReleaseHandleMapSection()
    {
        _handleMapBytes = null;
        _parsedHandleMap = null;
        _outOfRangeMapRows = null;
    }

    /// <summary>Parses the object map and converts its file offsets to positions in <c>AcDb:AcDbObjects</c>.
    /// Repeated rows are coalesced; out-of-file offsets and conflicting mappings are dropped and reported.
    /// Offsets inside another section that hold no record with the mapped handle are dropped here and reported
    /// during catalog discovery.</summary>
    public DwgHandleMap ReadHandleMap(byte[] section, long fileLength, Action<string>? diagnostic, int maxEntries)
    {
        bool fromDiscovery = _parsedHandleMap is not null && ReferenceEquals(section, _handleMapBytes);
        var stored = fromDiscovery ? _parsedHandleMap! : DwgHandleMap.Parse(section, diagnostic, maxEntries);
        var entries = new List<DwgHandleMapEntry>(stored.Count);
        var offsetsByHandle = new Dictionary<ulong, ulong>(stored.Count);
        HashSet<ulong>? conflicts = null;
        DwgHandleMapEntry? firstInvalid = null;
        int invalidCount = 0;
        for (int i = 0; i < stored.Count; i++)
        {
            var entry = stored.Entries[i];
            if (_inSectionEntries.Contains(entry))
            {
                continue;
            }

            bool first = offsetsByHandle.TryAdd(entry.Handle, entry.Offset);
            if (!first && offsetsByHandle[entry.Handle] != entry.Offset)
            {
                (conflicts ??= []).Add(entry.Handle);
            }

            bool outside = fromDiscovery ? _outOfRangeMapRows?[i] == true : !IsInsideData(entry.Offset, fileLength);
            if (outside)
            {
                if (!fromDiscovery)
                {
                    firstInvalid ??= entry;
                    invalidCount++;
                }
            }
            else if (first)
            {
                entries.Add(entry with { Offset = entry.Offset - (ulong)_objectsOffset });
            }
        }

        if (firstInvalid is not null)
        {
            diagnostic?.Invoke(OutOfRangeMapDiagnostic(invalidCount, stored.Count, firstInvalid));
        }
        if (conflicts is not null)
        {
            entries.RemoveAll(e => conflicts.Contains(e.Handle));
            diagnostic?.Invoke($"handle map: {conflicts.Count} handle(s) with conflicting offsets are dropped; first: {conflicts.First():X}");
        }

        return new DwgHandleMap { Entries = entries };
    }

    private bool IsInsideData(ulong offset, long fileLength) =>
        offset >= (ulong)_firstDataOffset && offset < (ulong)fileLength;

    private static string OutOfRangeMapDiagnostic(int invalidCount, int totalCount, DwgHandleMapEntry firstInvalid) =>
        $"handle map: {invalidCount} of {totalCount} entries point outside the file data and are dropped; " +
        $"first: handle {firstInvalid.Handle:X} at offset {firstInvalid.Offset}";

    private bool IsInsideConfirmedSection(ulong offset) => IsInsideRange(_confirmedSectionRanges, offset);

    private bool IsInsideUnconfirmedSection(ulong offset) => IsInsideRange(_unconfirmedSectionRanges, offset);

    private static bool IsInsideRange((int Start, int End)[] ranges, ulong offset)
    {
        int lo = 0;
        int hi = ranges.Length - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            var (start, end) = ranges[mid];
            if (offset < (ulong)start)
            {
                hi = mid - 1;
            }
            else if (offset >= (ulong)end)
            {
                lo = mid + 1;
            }
            else
            {
                return true;
            }
        }
        return false;
    }

    // The stored CRC is XOR'd with a constant that depends on the number of records.
    private static bool CheckLocatorCrc(byte[] file, uint count, int crcOffset, bool verifyChecksums, List<string> diagnostics)
    {
        int mask = count switch
        {
            3 => 0xA598,
            4 => 0x8101,
            5 => 0x3CC4,
            6 => 0x8461,
            _ => -1,
        };
        string problem;
        if (mask < 0)
        {
            problem = $"Section-locator table has {count} records; its CRC can only be checked for 3 to 6.";
        }
        else
        {
            ushort stored = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(crcOffset));
            int computed = DwgCrc.Crc16(0, file.AsSpan(0, crcOffset)) ^ mask;
            if (computed == stored)
            {
                return true;
            }

            problem = $"Section-locator table failed CRC verification (stored {stored:X4}, computed {computed:X4}).";
            if (verifyChecksums)
            {
                throw new DwgException(problem);
            }
        }

        diagnostics.Add(problem);
        return false;
    }

    private static uint ReadUInt32(ByteSource source, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(source.ReadBytes(offset, 4));

    private static void LocatePreview(ByteSource source, byte[] head, long fileLength, int tableEnd,
        List<SectionEntry> sections, Dictionary<SectionEntry, int> offsets, List<string> diagnostics,
        Dictionary<SectionEntry, int> confirmedEnds)
    {
        uint offset = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(0x0D));
        if (offset == 0)
        {
            return;
        }

        const int headerSize = SentinelSize + 4;
        if (offset < (uint)tableEnd || (long)offset + headerSize > fileLength)
        {
            diagnostics.Add($"{PreviewName}: no thumbnail section at the stored offset {offset}.");
            return;
        }

        byte[] header = source.ReadBytes(offset, headerSize);
        if (!header.AsSpan(0, SentinelSize).SequenceEqual(PreviewSentinel))
        {
            diagnostics.Add($"{PreviewName}: no thumbnail section at the stored offset {offset}.");
            return;
        }

        // The size counts the image directory and the images; the end sentinel follows.
        uint imageSize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(SentinelSize));
        long size = headerSize + (long)imageSize + SentinelSize;
        if ((long)offset + size > fileLength)
        {
            diagnostics.Add($"{PreviewName}: the thumbnail section at {offset} declares {imageSize} bytes and runs past the end of the file.");
            return;
        }

        var entry = AddSection(sections, offsets, PreviewName, NoLocatorId, (int)offset, (int)size);
        long endSentinel = offset + size - SentinelSize;
        if (source.ReadBytes((int)endSentinel, SentinelSize).AsSpan().SequenceEqual(PreviewEndSentinel))
        {
            confirmedEnds.Add(entry, (int)endSentinel + SentinelSize);
        }
    }

    // Header and classes frame themselves with a size field and an end sentinel, so their end can be found
    // without the locator size. Null when the section is of another kind or its frame does not close.
    private static int? FindFramedEnd(ByteSource source, byte number, int offset)
    {
        if (number is not (0 or 1) || source.Length - offset < SentinelSize + 4 + CrcSize + SentinelSize)
        {
            return null;
        }

        byte[] frame = source.ReadBytes(offset, SentinelSize + 4);
        ReadOnlySpan<byte> start = number == 0 ? HeaderParser.StartSentinel : ClassesParser.StartSentinel;
        if (!frame.AsSpan(0, SentinelSize).SequenceEqual(start))
        {
            return null;
        }

        uint dataSize = BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(SentinelSize));
        long framedEnd = offset + SentinelSize + 4L + dataSize + CrcSize + SentinelSize;
        if (framedEnd > source.Length)
        {
            return null;
        }

        ReadOnlySpan<byte> end = source.ReadBytes((int)framedEnd - SentinelSize, SentinelSize);
        for (int i = 0; i < SentinelSize; i++)
        {
            if (end[i] != (byte)~frame[i])
            {
                return null;
            }
        }

        return (int)framedEnd;
    }

    private static void AddRange(List<(int Start, int End)> ranges, int start, int end)
    {
        if (ranges.Count > 0 && start <= ranges[^1].End)
        {
            ranges[^1] = (ranges[^1].Start, Math.Max(ranges[^1].End, end));
        }
        else
        {
            ranges.Add((start, end));
        }
    }

    /// <summary>Adds <c>AcDb:AcDbObjects</c>: the range spanned by the mapped records.</summary>
    private void LocateObjects(ByteSource source, List<SectionEntry> sections, bool verifyChecksums, int maxObjectCount,
        bool hasObjectSize)
    {
        if (SectionMap.FindByName(HandlesName) is not { } handles)
        {
            return;
        }
        if (handles.Size > (ulong)_maxSectionBytes)
        {
            RejectHandleMap($"{HandlesName} has {handles.Size} bytes, more than the limit of {_maxSectionBytes}.");
            return;
        }

        byte[] mapBytes = ReadSection(source, handles);
        if (verifyChecksums && !AreMapBlockCrcsValid(mapBytes))
        {
            RejectHandleMap($"{HandlesName}: the section failed CRC verification.");
            return;
        }

        DwgHandleMap map;
        var mapDiagnostics = new List<string>();
        try
        {
            map = DwgHandleMap.Parse(mapBytes, mapDiagnostics.Add, maxObjectCount);
        }
        catch (DwgException ex)
        {
            RejectHandleMap($"{HandlesName}: {ex.Message}");
            return;
        }
        _parseDiagnostics.AddRange(mapDiagnostics);

        _handleMapSection = handles;
        _handleMapBytes = mapBytes;
        _parsedHandleMap = map;
        long fileLength = source.Length;
        long readLimit = Math.Min(_maxSectionBytes, _maxDecompressedBytes - _bytesRead);
        var checksums = new RecordChecksums(source, readLimit, 2 * Math.Min(readLimit, fileLength - _firstDataOffset));
        var requiredChecksums = verifyChecksums ? checksums : null;
        var inside = new List<DwgHandleMapEntry>();
        DwgHandleMapEntry? firstInSection = null;
        int inSectionCount = 0;
        DwgHandleMapEntry? firstInvalid = null;
        int invalidCount = 0;
        for (int i = 0; i < map.Count; i++)
        {
            var entry = map.Entries[i];
            if (!IsInsideData(entry.Offset, fileLength))
            {
                (_outOfRangeMapRows ??= new BitArray(map.Count))[i] = true;
                firstInvalid ??= entry;
                invalidCount++;
                continue;
            }

            // Bounds confirmed without the map are authoritative. A section with no confirmed end can be
            // stretched over sound records by a damaged size, so a validated record with the mapped handle counts.
            if (IsInsideConfirmedSection(entry.Offset)
                || (IsInsideUnconfirmedSection(entry.Offset)
                    && !IsMappedRecord(source, entry, hasObjectSize, requiredChecksums)))
            {
                _inSectionEntries.Add(entry);
                firstInSection ??= entry;
                inSectionCount++;
            }
            else
            {
                inside.Add(entry);
            }
        }
        if (firstInSection is not null)
        {
            _parseDiagnostics.Add($"handle map: {inSectionCount} of {map.Count} entries point inside a known section and are dropped; " +
                $"first: handle {firstInSection.Handle:X} at offset {firstInSection.Offset}");
        }
        if (firstInvalid is not null)
        {
            _parseDiagnostics.Add(OutOfRangeMapDiagnostic(invalidCount, map.Count, firstInvalid));
        }

        if (inside.Count == 0)
        {
            ReportUncheckedRecord();
            return;
        }

        inside.Sort((a, b) => a.Offset.CompareTo(b.Offset));
        long start = (long)inside[0].Offset;

        // Keep the marker in front of the first record, so the section starts as it does in later releases.
        if (start - 4 >= _firstDataOffset && ObjectStreamWalker.HasStreamPrefix(source.ReadBytes((int)start - 4, 4)))
        {
            ObjectRecordsStartOffset = 4;
            start -= ObjectRecordsStartOffset;
        }

        long matchedEnd = InitialObjectsEnd(source, inside, hasObjectSize, requiredChecksums, out int lastUsable,
            out var damagedTail);
        long confirmedEnd = ExtendObjectsEnd(source, inside, lastUsable, start, matchedEnd, readLimit, hasObjectSize, checksums);
        // Tentative lengths of unusable rows count only where they lie outside the CRC-confirmed enclosure.
        long end = confirmedEnd;
        foreach (var (offset, tailEnd) in damagedTail)
        {
            if (offset >= confirmedEnd)
            {
                end = Math.Max(end, tailEnd);
            }
        }
        ReportUncheckedRecord();
        _objectsOffset = (int)start;
        AddSection(sections, _offsets, ObjectsName, NoLocatorId, (int)start, (int)(end - start));

        void ReportUncheckedRecord()
        {
            if (checksums.FirstUnchecked is { } skipped)
            {
                _parseDiagnostics.Add($"handle map: not every record can be checksum-verified within the read limit of {readLimit} bytes; " +
                    $"first unverified: handle {skipped.Handle:X} at offset {skipped.Offset}");
            }
        }
    }

    private static bool IsMappedRecord(ByteSource source, DwgHandleMapEntry entry, bool hasObjectSize,
        RecordChecksums? checksums)
    {
        var (end, handle) = ObjectStreamWalker.ReadFrame(source, (int)entry.Offset, hasObjectSize);
        return handle == entry.Handle && (checksums is null || checksums.Check(entry, end) == true);
    }

    /// <summary>
    /// The matched frame end. Reading back from the last mapped offset, the first one that frames a record
    /// with the handle the map gives (and a valid CRC when requested) ends it. An unusable offset behind
    /// that record still counts with the size it declares, so damaged bytes are not hidden; one inside the
    /// record says nothing about the area. Its declared end is returned separately in
    /// <paramref name="damagedTail"/> so only offsets outside the sound enclosure keep it.
    /// </summary>
    private static long InitialObjectsEnd(ByteSource source, List<DwgHandleMapEntry> entries, bool hasObjectSize,
        RecordChecksums? checksums, out int lastUsable, out List<(long Offset, long End)> damagedTail)
    {
        var unusable = new List<(long Offset, long End)>();
        long uncheckedEnd = 0;
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            int offset = (int)entries[i].Offset;
            var (end, handle) = ObjectStreamWalker.ReadFrame(source, offset, hasObjectSize);
            if (handle == entries[i].Handle)
            {
                bool? valid = checksums is null ? true : checksums.Check(entries[i], end);
                if (valid == true)
                {
                    lastUsable = i;
                    damagedTail = unusable;
                    return Math.Max(end, uncheckedEnd);
                }
                if (valid is null)
                {
                    // An unchecked candidate cannot shorten the range. Preserve its extent for the walker.
                    uncheckedEnd = Math.Max(uncheckedEnd, end);
                }
            }

            unusable.Add((offset, Math.Min(end, source.Length)));
        }

        lastUsable = 0;
        damagedTail = [];
        return Math.Max(unusable[0].End, uncheckedEnd); // no confirmed record: retain the declared tail
    }

    private long ExtendObjectsEnd(ByteSource source, List<DwgHandleMapEntry> entries, int lastUsable,
        long start, long end, long readLimit, bool hasObjectSize, RecordChecksums checksums)
    {
        // An earlier record can contain or overlap the last usable one. Only a matching record with a valid
        // CRC can move the end, even when VerifyChecksums is off. Bounds confirmed independently of the map
        // still apply, as do the limits for reading the resulting section (including its marker).
        long maxEnd = start + Math.Min(readLimit, source.Length - start);
        long minOffset = start;
        foreach (var range in _confirmedSectionRanges)
        {
            if (range.Start >= end)
            {
                maxEnd = Math.Min(maxEnd, range.Start);
                break;
            }
            minOffset = Math.Max(minOffset, range.End);
        }

        // Probe only the size prefix for records that cannot reach beyond the current end. The payload
        // reads needed to confirm extensions share the existing catalog checksum budget. Nearby prefixes
        // are served from bounded windows so a scan does not seek once per mapped offset.
        var windowed = new WindowedByteSource(source);
        for (int i = lastUsable - 1; i >= 0 && end < maxEnd && entries[i].Offset >= (ulong)minOffset; i--)
        {
            var entry = entries[i];
            var (candidateEnd, handle) = ObjectStreamWalker.ReadFrame(windowed, (int)entry.Offset, hasObjectSize,
                minEndExclusive: end, maxEndInclusive: maxEnd);
            if (handle == entry.Handle && checksums.Check(entry, candidateEnd) == true)
            {
                end = candidateEnd;
            }
        }
        return end;
    }

    private static bool HasRecordCrc(ByteSource source, int offset, long end)
    {
        ushort crc = SectionCrcSeed;
        long crcOffset = end - CrcSize;
        Span<byte> buffer = stackalloc byte[4096];
        for (long pos = offset; pos < crcOffset;)
        {
            var chunk = buffer[..(int)Math.Min(buffer.Length, crcOffset - pos)];
            source.Read(pos, chunk);
            crc = DwgCrc.Crc16(crc, chunk);
            pos += chunk.Length;
        }

        source.Read(crcOffset, buffer[..CrcSize]);
        return crc == BinaryPrimitives.ReadUInt16LittleEndian(buffer);
    }

    private void RejectHandleMap(string reason)
    {
        // Discovery runs even when the inventory is off. Do not retry a rejected map for the inventory.
        IsHandleMapRejected = true;
        _parseDiagnostics.Add($"{reason} The object map is not read and {ObjectsName} is not cataloged.");
    }

    private static void VerifySectionCrc(SectionEntry entry, byte[] data)
    {
        bool valid = entry.SectionId switch
        {
            0 or 1 => IsFramedSectionCrcValid(data),
            2 => AreMapBlockCrcsValid(data),
            _ => true,
        };
        if (!valid)
        {
            throw new DwgException($"Section '{entry.Name}' failed CRC verification.");
        }
    }

    // Header and classes: sentinel, 32-bit data size, data, CRC over size and data, end sentinel.
    private static bool IsFramedSectionCrcValid(byte[] data)
    {
        if (data.Length < SentinelSize + 4)
        {
            return false;
        }

        long crcOffset = SentinelSize + 4L + BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(SentinelSize));
        return crcOffset + CrcSize <= data.Length
            && DwgCrc.Crc16(SectionCrcSeed, data.AsSpan(SentinelSize..(int)crcOffset))
                == BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((int)crcOffset));
    }

    // Object map: each block's big-endian size counts itself and the pairs; its CRC follows, big-endian too.
    private static bool AreMapBlockCrcsValid(byte[] data)
    {
        int pos = 0;
        while (pos + 2 <= data.Length)
        {
            int size = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(pos));
            if (size < 2 || pos + size + CrcSize > data.Length
                || DwgCrc.Crc16(SectionCrcSeed, data.AsSpan(pos, size))
                    != BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(pos + size)))
            {
                return false;
            }

            pos += size + CrcSize;
            if (size == 2)
            {
                return true; // the empty block ends the map
            }
        }

        return false;
    }

    private static string SectionName(byte recordNumber) => recordNumber switch
    {
        0 => "AcDb:Header",
        1 => "AcDb:Classes",
        2 => HandlesName,
        3 => "AcDb:ObjFreeSpace",
        4 => "AcDb:Template",
        5 => "AcDb:AuxHeader",
        _ => $"Locator:{recordNumber}",
    };

    private static SectionEntry AddSection(List<SectionEntry> sections, Dictionary<SectionEntry, int> offsets,
        string name, uint id, int offset, int size)
    {
        var entry = new SectionEntry
        {
            Name = name,
            Size = (ulong)size,
            PageCount = 1,
            MaxPageSize = (uint)size,
            Compression = 1,
            SectionId = id,
            Encryption = 0,
            Pages = [],
        };
        sections.Add(entry);
        offsets.Add(entry, offset);
        return entry;
    }

    /// <summary>Serves small reads from bounded aligned windows, so nearby record prefixes share one read.</summary>
    private sealed class WindowedByteSource(ByteSource inner) : ByteSource
    {
        private const int WindowSize = 4096;
        private const int Overshoot = 64; // a header read can straddle the end of its window
        private readonly byte[] _window = new byte[WindowSize + Overshoot];
        private long _windowStart;
        private int _windowLength;

        public override long Length => inner.Length;

        protected override void ReadCore(long offset, Span<byte> destination)
        {
            long start = offset - offset % WindowSize;
            if (start != _windowStart || _windowLength == 0)
            {
                _windowStart = start;
                _windowLength = (int)Math.Min(_window.Length, Length - start);
                inner.Read(start, _window.AsSpan(0, _windowLength));
            }

            _window.AsSpan((int)(offset - _windowStart), destination.Length).CopyTo(destination);
        }
    }

    /// <summary>
    /// The record checksums of one catalog discovery. Record recovery and the search for the end of the object
    /// area draw on one read budget, and a record named by several map rows is read once.
    /// </summary>
    private sealed class RecordChecksums(ByteSource source, long readLimit, long budget)
    {
        private readonly Dictionary<int, bool> _results = [];
        private long _budget = budget;

        /// <summary>The first row whose record the limits left unchecked.</summary>
        public DwgHandleMapEntry? FirstUnchecked { get; private set; }

        /// <summary>Whether the CRC of the record framed at the row's offset matches, or null when the limits
        /// do not allow reading it.</summary>
        public bool? Check(DwgHandleMapEntry entry, long end)
        {
            int offset = (int)entry.Offset;
            if (_results.TryGetValue(offset, out bool valid))
            {
                return valid;
            }

            long length = end - offset;
            if (length > readLimit || length > _budget)
            {
                FirstUnchecked ??= entry;
                return null;
            }

            _budget -= length;
            valid = HasRecordCrc(source, offset, end);
            _results.Add(offset, valid);
            return valid;
        }
    }
}
