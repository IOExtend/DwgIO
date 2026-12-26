using System.Buffers.Binary;
using System.Text;
using DwgIO.Model;

namespace DwgIO.Internal.Container;

/// <summary>
/// The parsed AC1021 container: file header, page map and section map (ODA DWG specification §5).
/// Assembles named sections from their Reed–Solomon coded, optionally compressed pages. Damaged bytes
/// are repaired within the limits of the code, and every repair must be confirmed by the stored CRC.
/// </summary>
internal sealed class R2007Container : ISectionContainer
{
    private const int FirstPageOffset = 0x480;
    private const int HeaderOffset = 0x80;
    private const int HeaderBlocks = 3;
    private const int DecodedHeaderSize = 0x110;
    private const int HeaderCrcOffset = 0x108;
    private const int SequentialEncoding = 1;
    private const int InterleavedEncoding = 4;

    /// <summary>Real drawings have fewer than 20 sections.</summary>
    private const int MaxSections = 1024;

    /// <summary>
    /// Writers omit pages of zeroes, so a section may declare more bytes than its pages cover. This bounds
    /// those bytes over all sections: they cost nothing in the file but have to be allocated.
    /// </summary>
    private const ulong MaxUncoveredBytes = 16 * 1024 * 1024;

    /// <summary>
    /// A page may declare far more bytes than it stores, and a section is allocated before its pages are
    /// decoded. All sections together may declare this much plus a multiple of the file length.
    /// </summary>
    private const ulong MaxDeclaredBytesBase = 16 * 1024 * 1024;

    /// <inheritdoc cref="MaxDeclaredBytesBase"/>
    private const ulong MaxDeclaredBytesPerFileByte = 64;

    private readonly Dictionary<SectionEntry, Section> _sections;
    private readonly long _maxSectionBytes;
    private readonly long _maxDecompressedBytes;
    private readonly ulong _crcSeed;
    private readonly byte[] _fill;
    private long _decompressedBytes;

    private R2007Container(
        PageMap pageMap,
        List<KeyValuePair<SectionEntry, Section>> sections,
        byte[] header,
        long maxSectionBytes,
        long maxDecompressedBytes,
        long decompressedBytes)
    {
        PageMap = pageMap;
        SectionMap = new SectionMap { Sections = [.. sections.Select(s => s.Key)] };
        _sections = new Dictionary<SectionEntry, Section>(sections);
        _crcSeed = U64(header, 0xf0);
        _fill = R2007Checksum.CreateFill(U64(header, 0x100));
        _maxSectionBytes = maxSectionBytes;
        _maxDecompressedBytes = maxDecompressedBytes;
        _decompressedBytes = decompressedBytes;
    }

    /// <summary>Global page map: page number → file offset.</summary>
    public PageMap PageMap { get; }

    /// <inheritdoc/>
    public SectionMap SectionMap { get; }

    /// <inheritdoc/>
    public int? PageCount => PageMap.Count;

    private readonly record struct SectionPage(
        PageMapEntry Storage, ulong Offset, ulong Size, ulong CompressedSize, ulong Checksum, ulong Crc);

    private sealed record Section(ulong Encoding, IReadOnlyList<SectionPage> Pages);

    /// <summary>
    /// Parses the header and both maps. Repairs are reported through <paramref name="reportDiagnostic"/>.
    /// A CRC mismatch without damage is reported too, or thrown when <paramref name="verifyChecksums"/> is set.
    /// </summary>
    public static R2007Container Parse(
        ByteSource file,
        long maxSectionBytes,
        long maxDecompressedBytes,
        bool verifyChecksums = false,
        Action<string>? reportDiagnostic = null)
    {
        Span<byte> magic = stackalloc byte[6];
        if (file.Length >= FirstPageOffset)
        {
            file.Read(0, magic);
        }

        if (!magic.SequenceEqual("AC1021"u8))
        {
            throw new DwgException("R2007 container header is missing or truncated.");
        }

        var header = ReadHeader(file, verifyChecksums, reportDiagnostic);
        if (U64(header, 8) != (ulong)file.Length)
        {
            throw new DwgException("R2007 header length does not match the input.");
        }

        var relativeOffset = U64(header, 0x38);
        if (relativeOffset >= (ulong)(file.Length - FirstPageOffset))
        {
            throw new DwgException("R2007 page map offset is outside the input.");
        }

        long mapOffset = FirstPageOffset + (long)relativeOffset;
        ulong pageMapSize = U64(header, 0x58);
        ulong sectionMapSize = U64(header, 0xc8);
        if (maxSectionBytes <= 0 || maxDecompressedBytes <= 0
            || pageMapSize > (ulong)maxDecompressedBytes
            || sectionMapSize > (ulong)maxDecompressedBytes - pageMapSize)
        {
            throw new DwgException("R2007 system maps exceed the decompression budget.");
        }

        var pageBytes = ReadSystemPage(
            "page map",
            file,
            mapOffset,
            file.Length - mapOffset,
            new SystemPage(U64(header, 0x50), pageMapSize, U64(header, 0x18), U64(header, 0x10), U64(header, 0x80), U64(header, 0x20)),
            maxSectionBytes,
            verifyChecksums,
            reportDiagnostic,
            out long pageMapEncoded);
        var pageMap = ReadPageMap(pageBytes, file.Length, U64(header, 0x60));
        ulong pageMapId = U64(header, 0x40);
        bool covered = pageMapId != 0
            ? FindPage(pageMap, pageMapId) is { } mapPage && Covers(mapPage)
            : pageMap.Entries.Any(Covers);
        if (!covered)
        {
            throw new DwgException("R2007 page map entry does not cover its stored page.");
        }

        var sectionMapPage = FindPage(pageMap, U64(header, 0xc0))
            ?? throw new DwgException("R2007 section map page is missing.");
        var sectionBytes = ReadSystemPage(
            "section map",
            file,
            (long)sectionMapPage.FileOffset,
            sectionMapPage.Size,
            new SystemPage(U64(header, 0xb0), sectionMapSize, U64(header, 0xd8), U64(header, 0xd0), U64(header, 0xa8), U64(header, 0xe0)),
            maxSectionBytes,
            verifyChecksums,
            reportDiagnostic,
            out _);
        return new R2007Container(
            pageMap,
            ReadSectionMap(sectionBytes, pageMap, file.Length),
            header,
            maxSectionBytes,
            maxDecompressedBytes,
            (long)(pageMapSize + sectionMapSize));

        bool Covers(PageMapEntry page) => page.FileOffset == (ulong)mapOffset && page.Size >= pageMapEncoded;
    }

    /// <summary>Reads a section by name; see <see cref="ReadSection(ByteSource, SectionEntry, bool, Action{string}?, List{SectionPageLayout}?)"/>.</summary>
    public byte[] ReadSection(ByteSource file, string name, List<SectionPageLayout>? pageLayout = null)
    {
        var entry = SectionMap.FindByName(name)
            ?? throw new DwgException($"R2007 section '{name}' was not found.");
        return ReadSection(file, entry, pageLayout: pageLayout);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Pages that hold only zeroes are not stored, so ranges no page covers are filled with zeroes.
    /// The parity of interleaved pages is always checked, that of sequential pages only when the CRC of the
    /// stored bytes does not match. The CRC and checksum of a page are compared when
    /// <paramref name="verifyChecksums"/> is set, and always after a repair: with two wrong bytes per
    /// codeword the data code sits at its limit, and worse damage can look repairable.
    /// </remarks>
    public byte[] ReadSection(
        ByteSource source,
        SectionEntry entry,
        bool verifyChecksums = false,
        Action<string>? reportDiagnostic = null,
        List<SectionPageLayout>? pageLayout = null)
    {
        string name = entry.Name;
        if (!_sections.TryGetValue(entry, out var section))
        {
            throw new DwgException($"R2007 section '{name}' does not belong to this container.");
        }

        if (entry.Encryption != 0 || section.Encoding is not (SequentialEncoding or InterleavedEncoding))
        {
            throw new DwgException($"R2007 section '{name}' uses unsupported encryption or page encoding.");
        }

        if (entry.Size > (ulong)Math.Min(_maxSectionBytes, Array.MaxLength))
        {
            throw new DwgException($"R2007 section '{name}' exceeds the section size limit.");
        }

        // Check every page before allocating the result.
        ulong covered = 0;
        foreach (var page in section.Pages)
        {
            if (page.Offset < covered || page.Offset > entry.Size || page.Size > entry.Size - page.Offset
                || page.CompressedSize == 0 || page.CompressedSize > page.Size)
            {
                throw new DwgException($"R2007 section '{name}' has an overlapping or invalid page.");
            }

            covered = page.Offset + page.Size;
        }

        if (Interlocked.Add(ref _decompressedBytes, (long)entry.Size) > _maxDecompressedBytes)
        {
            throw new DwgException("R2007 sections exceed the decompression budget.");
        }

        var result = new byte[(int)entry.Size];
        foreach (var page in section.Pages)
        {
            var destination = result.AsSpan((int)page.Offset, (int)page.Size);
            ReadPage(source, name, section.Encoding, page, destination, verifyChecksums, reportDiagnostic);
            pageLayout?.Add(new SectionPageLayout(
                (int)page.Offset,
                (int)page.Size,
                (long)page.Storage.FileOffset,
                section.Encoding == SequentialEncoding && page.CompressedSize == page.Size));
        }

        return result;
    }

    private void ReadPage(
        ByteSource file,
        string name,
        ulong encoding,
        in SectionPage page,
        Span<byte> destination,
        bool verifyChecksums,
        Action<string>? reportDiagnostic)
    {
        int size = (int)page.CompressedSize;
        long aligned = (long)Align8(page.CompressedSize);
        int dataBytes = R2007ReedSolomon.Data.DataBytes;
        int blocks = (int)((aligned + dataBytes - 1) / dataBytes);
        int parityBytes = R2007ReedSolomon.CodewordBytes - dataBytes;
        ReadOnlySpan<byte> storage = ReadStored(file, (long)page.Storage.FileOffset, page.Storage.Size,
            encoding == InterleavedEncoding ? (long)blocks * R2007ReedSolomon.CodewordBytes : aligned + ((long)blocks * parityBytes));
        int repaired = 0;
        ReadOnlySpan<byte> payload;
        if (encoding == InterleavedEncoding)
        {
            payload = R2007ReedSolomon.Data.DecodeInterleaved(storage, blocks, out repaired);
        }
        else if (aligned > storage.Length)
        {
            throw new DwgException("R2007 sequential page is truncated.");
        }
        else if (R2007Checksum.PageCrc(storage[..size], _crcSeed) == page.Crc)
        {
            // The parity also covers fill bytes that are not in the file, so an intact CRC is enough.
            payload = storage;
        }
        else
        {
            payload = R2007ReedSolomon.Data.DecodeSequential(storage, (int)aligned, _fill, out repaired);
        }

        payload = payload[..size];
        bool verify = verifyChecksums || repaired > 0;
        if (verify && R2007Checksum.PageCrc(payload, _crcSeed) != page.Crc)
        {
            throw new DwgException($"R2007 section '{name}' page {page.Storage.Number} failed CRC verification.");
        }

        Expand(payload, destination);
        if (verify && R2007Checksum.PageChecksum(destination, _crcSeed) != page.Checksum)
        {
            throw new DwgException($"R2007 section '{name}' page {page.Storage.Number} failed checksum verification.");
        }

        if (repaired > 0)
        {
            reportDiagnostic?.Invoke($"{name}: repaired {repaired} damaged byte(s) in page {page.Storage.Number}.");
        }
    }

    private static byte[] ReadHeader(ByteSource file, bool verifyChecksums, Action<string>? reportDiagnostic)
    {
        const int prefixSize = 32;
        var envelope = R2007ReedSolomon.System.DecodeInterleaved(
            file.ReadBytes(HeaderOffset, HeaderBlocks * R2007ReedSolomon.CodewordBytes), HeaderBlocks, out int repaired);
        int stored = BinaryPrimitives.ReadInt32LittleEndian(envelope.AsSpan(24));
        int size = stored == -DecodedHeaderSize ? DecodedHeaderSize : stored;
        if (size <= 0 || size > envelope.Length - prefixSize)
        {
            throw new DwgException("R2007 compressed header length is invalid.");
        }

        var payload = envelope.AsSpan(prefixSize, size);
        var header = new byte[DecodedHeaderSize];
        if (stored < 0)
        {
            payload.CopyTo(header);
        }
        else
        {
            R2007LzDecoder.Decode(payload, header);
        }

        var unsigned = header.AsSpan().ToArray();
        unsigned.AsSpan(HeaderCrcOffset, sizeof(ulong)).Clear();
        bool valid = R2007Checksum.HeaderCrc(payload) == U64(envelope, 16)
            && R2007Checksum.HeaderCrc(unsigned) == U64(header, HeaderCrcOffset);
        CheckSystemData("file header", valid, repaired, verifyChecksums, reportDiagnostic);
        return header;
    }

    private readonly record struct SystemPage(
        ulong CompressedSize, ulong Size, ulong Repeat, ulong CompressedCrc, ulong Crc, ulong EncodedSeed);

    private static byte[] ReadSystemPage(
        string name,
        ByteSource file,
        long offset,
        long storedSize,
        SystemPage page,
        long maxBytes,
        bool verifyChecksums,
        Action<string>? reportDiagnostic,
        out long encodedBytes)
    {
        // The upper bound on the compressed size also keeps the alignment below from overflowing.
        if (page.CompressedSize == 0 || page.CompressedSize > page.Size || page.Size > (ulong)Math.Min(maxBytes, Array.MaxLength)
            || page.Repeat == 0 || page.Repeat > (ulong)storedSize / Align8(page.CompressedSize))
        {
            throw new DwgException("R2007 system page size is invalid or exceeds its limit.");
        }

        ulong dataBytes = (ulong)R2007ReedSolomon.System.DataBytes;
        int blocks = (int)(((Align8(page.CompressedSize) * page.Repeat) + dataBytes - 1) / dataBytes);
        encodedBytes = (long)blocks * R2007ReedSolomon.CodewordBytes;
        var decoded = R2007ReedSolomon.System.DecodeInterleaved(
            ReadStored(file, offset, storedSize, encodedBytes), blocks, out int repaired);
        var payload = decoded.AsSpan(0, (int)page.CompressedSize);
        var output = new byte[(int)page.Size];
        Expand(payload, output);

        ulong seed = R2007Checksum.DecodeSeed(page.EncodedSeed);
        bool valid = R2007Checksum.PageCrc(payload, seed) == page.CompressedCrc
            && R2007Checksum.PageCrc(output, seed) == page.Crc;
        CheckSystemData(name, valid, repaired, verifyChecksums, reportDiagnostic);
        return output;
    }

    private static void CheckSystemData(
        string name, bool crcValid, int repaired, bool verifyChecksums, Action<string>? reportDiagnostic)
    {
        if (!crcValid && (verifyChecksums || repaired > 0))
        {
            throw new DwgException($"R2007 {name} failed CRC verification.");
        }

        if (!crcValid)
        {
            reportDiagnostic?.Invoke($"R2007 {name}: the stored CRC does not match.");
        }

        if (repaired > 0)
        {
            reportDiagnostic?.Invoke($"R2007 {name}: repaired {repaired} damaged byte(s).");
        }
    }

    // Data that compression would not shorten is stored as is.
    private static void Expand(ReadOnlySpan<byte> payload, Span<byte> destination)
    {
        if (payload.Length == destination.Length)
        {
            payload.CopyTo(destination);
        }
        else
        {
            R2007LzDecoder.Decode(payload, destination);
        }
    }

    internal static PageMap ReadPageMap(ReadOnlySpan<byte> bytes, long fileSize, ulong count)
    {
        const int entrySize = 16;
        if (bytes.Length % entrySize != 0 || (ulong)(bytes.Length / entrySize) != count)
        {
            throw new DwgException("R2007 page map count does not match its size.");
        }

        var entries = new List<PageMapEntry>(bytes.Length / entrySize);
        var numbers = new HashSet<long>();
        ulong fileOffset = FirstPageOffset;
        for (int at = 0; at < bytes.Length; at += entrySize)
        {
            ulong length = U64(bytes, at);
            long id = I64(bytes, at + 8);
            if (length == 0 || length > (ulong)fileSize - fileOffset || length > uint.MaxValue
                || id is < -int.MaxValue or > int.MaxValue || !numbers.Add(id))
            {
                throw new DwgException("R2007 page map has an invalid or duplicate entry.");
            }

            entries.Add(new PageMapEntry
            {
                Number = (int)id,
                Size = (uint)length,
                FileOffset = fileOffset,
                IsGap = id < 0,
            });
            fileOffset += length;
        }

        return new PageMap { Entries = entries };
    }

    private static List<KeyValuePair<SectionEntry, Section>> ReadSectionMap(
        ReadOnlySpan<byte> bytes, PageMap pages, long fileLength)
    {
        const int descriptorSize = 64;
        var sections = new List<KeyValuePair<SectionEntry, Section>>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        ulong uncovered = 0;
        ulong declared = 0;
        ulong maxDeclared = MaxDeclaredBytesBase + (MaxDeclaredBytesPerFileByte * (ulong)fileLength);
        while (!bytes.IsEmpty)
        {
            if (sections.Count == MaxSections)
            {
                throw new DwgException($"R2007 section map has more than {MaxSections} sections.");
            }

            if (bytes.Length < descriptorSize)
            {
                throw new DwgException("R2007 section map descriptor is truncated.");
            }

            var descriptor = bytes[..descriptorSize];
            bytes = bytes[descriptorSize..];
            if (!TryReadSectionEntry(bytes, U64(descriptor, 32), U64(descriptor, 56), pages,
                    out string name, out int consumed, out var references))
            {
                throw new DwgException("R2007 section map name or reference count is invalid.");
            }

            bytes = bytes[consumed..];
            if (!names.Add(name))
            {
                throw new DwgException(name.Length == 0
                    ? "R2007 section map has more than one unnamed section."
                    : $"Duplicate R2007 section name '{name}'.");
            }

            // The section catalog of the other releases uses 32-bit fields. Values that do not fit are
            // clamped there; reading a section uses the full values.
            var entry = new SectionEntry
            {
                Name = name,
                Size = U64(descriptor, 0),
                PageCount = (uint)references.Count,
                MaxPageSize = Clamp(U64(descriptor, 8)),
                Compression = references.Any(p => p.CompressedSize != p.Size) ? 2u : 1u,
                SectionId = Clamp(U64(descriptor, 24)),
                Encryption = Clamp(U64(descriptor, 16)),
                Pages = references.ConvertAll(p => new PageRef
                {
                    PageNumber = (uint)p.Storage.Number,
                    DataSize = Clamp(p.CompressedSize),
                    StartOffset = p.Offset,
                }),
            };
            references.Sort((a, b) => a.Offset.CompareTo(b.Offset));
            if (entry.Size > maxDeclared - declared)
            {
                throw new DwgException(
                    $"R2007 sections declare more than {maxDeclared} bytes, the limit for a file of {fileLength} bytes.");
            }

            declared += entry.Size;
            ulong sectionUncovered = UncoveredBytes(entry.Size, references);
            if (sectionUncovered > MaxUncoveredBytes - uncovered)
            {
                throw new DwgException(
                    $"R2007 sections declare more than {MaxUncoveredBytes} bytes that no stored page covers.");
            }

            uncovered += sectionUncovered;
            sections.Add(new(entry, new Section(U64(descriptor, 48), references)));
        }

        return sections;
    }

    // The pages are sorted by offset. Their ranges are checked only when the section is read, so clip them here.
    private static ulong UncoveredBytes(ulong sectionSize, List<SectionPage> pages)
    {
        ulong uncovered = 0;
        ulong end = 0;
        foreach (var page in pages)
        {
            ulong start = Math.Min(page.Offset, sectionSize);
            if (start > end)
            {
                uncovered += start - end;
            }

            end = Math.Max(end, start + Math.Min(page.Size, sectionSize - start));
        }

        return uncovered + (sectionSize - end);
    }

    private static bool TryReadSectionEntry(
        ReadOnlySpan<byte> bytes,
        ulong nameLength,
        ulong count,
        PageMap pages,
        out string name,
        out int consumed,
        out List<SectionPage> references)
    {
        const int referenceSize = 56;
        name = string.Empty;
        consumed = 0;
        references = [];

        // The specification stores a UTF-16 character count followed by a two-byte terminator.
        // Observed files also store the full byte count including the terminator; try that layout
        // first when it is even and require the terminator at the end of either name form.
        Span<ulong> lengths = stackalloc ulong[2];
        int lengthCount = 0;
        if ((nameLength & 1) == 0)
        {
            lengths[lengthCount++] = nameLength;
        }

        if (nameLength > 0 && nameLength <= (ulong)bytes.Length / 2)
        {
            lengths[lengthCount++] = (nameLength * 2) + 2;
        }

        for (int candidate = 0; candidate < lengthCount; candidate++)
        {
            ulong nameBytes = lengths[candidate];
            if (nameBytes > (ulong)bytes.Length
                || count > ((ulong)bytes.Length - nameBytes) / referenceSize)
            {
                continue;
            }

            if (nameBytes > 0
                && (nameBytes < 2 || bytes[(int)nameBytes - 2] != 0 || bytes[(int)nameBytes - 1] != 0))
            {
                continue;
            }

            string sectionName = Encoding.Unicode.GetString(bytes[..(int)nameBytes]).TrimEnd('\0');
            var parsed = new List<SectionPage>();
            int offset = (int)nameBytes;
            int pageCount = (int)count;
            bool valid = true;
            for (int i = 0; i < pageCount; i++)
            {
                var reference = bytes.Slice(offset + (i * referenceSize), referenceSize);
                if (FindPage(pages, U64(reference, 16)) is not { } storage)
                {
                    valid = false;
                    break;
                }

                parsed.Add(new SectionPage(
                    storage,
                    Offset: U64(reference, 0),
                    Size: U64(reference, 24),
                    CompressedSize: U64(reference, 32),
                    Checksum: U64(reference, 40),
                    Crc: U64(reference, 48)));
            }

            if (!valid)
            {
                continue;
            }

            name = sectionName;
            consumed = offset + (pageCount * referenceSize);
            references = parsed;
            return true;
        }

        return false;
    }

    private static PageMapEntry? FindPage(PageMap pages, ulong id) => id <= int.MaxValue ? pages.Find((int)id) : null;

    // Reads the coded bytes at the start of a stored page; the rest of the page is padding.
    private static byte[] ReadStored(ByteSource file, long offset, long storedSize, long codedSize)
    {
        long size = Math.Min(storedSize, codedSize);
        return size <= Array.MaxLength && offset <= file.Length - size
            ? file.ReadBytes(offset, (int)size)
            : throw new DwgException("R2007 page is outside the input.");
    }

    private static uint Clamp(ulong value) => (uint)Math.Min(value, uint.MaxValue);
    private static ulong Align8(ulong value) => (value + 7) & ~7UL;
    private static ulong U64(ReadOnlySpan<byte> input, int offset) => BinaryPrimitives.ReadUInt64LittleEndian(input[offset..]);
    private static long I64(ReadOnlySpan<byte> input, int offset) => BinaryPrimitives.ReadInt64LittleEndian(input[offset..]);
}
