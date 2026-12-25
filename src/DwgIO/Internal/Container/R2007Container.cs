using System.Buffers.Binary;
using System.Text;

namespace DwgIO.Internal.Container;

/// <summary>Reads the AC1021 catalog and supported named data sections (ODA DWG specification §5).</summary>
internal sealed class R2007Container
{
    private const int FirstPageOffset = 0x480;
    private const int HeaderOffset = 0x80;
    private const int DecodedHeaderSize = 0x110;
    private const int EncodedBlockSize = 255;
    private const int SystemBlockSize = 239;
    private const int DataBlockSize = 251;

    private readonly Dictionary<string, Section> _sections;
    private readonly long _maxSectionBytes;
    private readonly long _maxDecompressedBytes;
    private long _decompressedBytes;

    private R2007Container(Dictionary<string, Section> sections, long maxSectionBytes, long maxDecompressedBytes)
    {
        _sections = sections;
        _maxSectionBytes = maxSectionBytes;
        _maxDecompressedBytes = maxDecompressedBytes;
    }

    internal IReadOnlyDictionary<string, Section> Sections => _sections;

    internal readonly record struct Page(long FileOffset, long StoredSize);
    internal readonly record struct SectionPage(Page Storage, ulong Offset, ulong Size, ulong CompressedSize);
    internal sealed record Section(ulong Size, ulong Encryption, ulong Encoding, IReadOnlyList<SectionPage> Pages);

    public static R2007Container Parse(ByteSource file, long maxSectionBytes, long maxDecompressedBytes)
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

        var envelope = Unstripe(file.ReadBytes(HeaderOffset, 3 * EncodedBlockSize), 3, SystemBlockSize);
        var header = new byte[DecodedHeaderSize];
        int stored = BinaryPrimitives.ReadInt32LittleEndian(envelope.AsSpan(24));
        if (stored == -DecodedHeaderSize)
        {
            envelope.AsSpan(32, header.Length).CopyTo(header);
        }
        else if (stored > 0 && stored <= envelope.Length - 32)
        {
            R2007LzDecoder.Decode(envelope.AsSpan(32, (int)stored), header);
        }
        else
        {
            throw new DwgException("R2007 compressed header length is invalid.");
        }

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

        var pageBytes = ReadSystemPage(file, new Page(mapOffset, file.Length - mapOffset), U64(header, 0x50), pageMapSize,
            U64(header, 0x18), maxSectionBytes, out long pageMapEncoded);
        var pageMap = ReadPageMap(pageBytes, file.Length, U64(header, 0x60));
        long pageMapId = I64(header, 0x40);
        if (pageMapId != 0)
        {
            if (!pageMap.TryGetValue(pageMapId, out var pageMapPage)
                || pageMapPage.FileOffset != mapOffset || pageMapPage.StoredSize < pageMapEncoded)
            {
                throw new DwgException("R2007 page map entry does not cover its stored page.");
            }
        }
        else if (!pageMap.Values.Any(page => page.FileOffset == mapOffset && page.StoredSize >= pageMapEncoded))
        {
            throw new DwgException("R2007 page map entry does not cover its stored page.");
        }

        long mapId = I64(header, 0xc0);
        if (!pageMap.TryGetValue(mapId, out var sectionMapPage))
        {
            throw new DwgException("R2007 section map page is missing.");
        }

        var sectionBytes = ReadSystemPage(file, sectionMapPage,
            U64(header, 0xb0), sectionMapSize, U64(header, 0xd8), maxSectionBytes, out _);
        return new R2007Container(ReadSectionMap(sectionBytes, pageMap), maxSectionBytes, maxDecompressedBytes)
        {
            _decompressedBytes = (long)(pageMapSize + sectionMapSize),
        };
    }

    public byte[] ReadSection(ByteSource file, string name)
    {
        if (!_sections.TryGetValue(name, out var section))
        {
            throw new DwgException($"R2007 section '{name}' was not found.");
        }

        if (section.Encryption != 0 || section.Encoding != 4)
        {
            throw new DwgException($"R2007 section '{name}' uses unsupported encryption or page encoding.");
        }

        if (section.Size > (ulong)Math.Min(_maxSectionBytes, Array.MaxLength))
        {
            throw new DwgException($"R2007 section '{name}' exceeds the section size limit.");
        }

        long bytes = (long)section.Size;
        if (Interlocked.Add(ref _decompressedBytes, bytes) > _maxDecompressedBytes)
        {
            throw new DwgException("R2007 sections exceed the decompression budget.");
        }

        var result = new byte[(int)section.Size];
        ulong written = 0;
        foreach (var page in section.Pages.OrderBy(p => p.Offset))
        {
            if (page.Offset != written || page.Size > section.Size - written
                || page.CompressedSize == 0 || page.CompressedSize > page.Size)
            {
                throw new DwgException($"R2007 section '{name}' has a non-contiguous or invalid page.");
            }

            int inputSize = (int)page.CompressedSize;
            int blocks = (int)((Align8(page.CompressedSize) + DataBlockSize - 1) / DataBlockSize);
            var payload = Unstripe(ReadBlocks(file, page.Storage, blocks), blocks, DataBlockSize);
            var destination = result.AsSpan((int)written, (int)page.Size);
            if (inputSize == destination.Length)
            {
                payload.AsSpan(0, inputSize).CopyTo(destination);
            }
            else
            {
                R2007LzDecoder.Decode(payload.AsSpan(0, inputSize), destination);
            }

            written += page.Size;
        }

        if (written != section.Size)
        {
            throw new DwgException($"R2007 section '{name}' is not fully covered by its pages.");
        }

        return result;
    }

    private static byte[] ReadSystemPage(ByteSource file, Page storage, ulong compressed, ulong plain, ulong repeat, long maxBytes, out long encodedBytes)
    {
        if (compressed == 0 || compressed > plain || plain > (ulong)Math.Min(maxBytes, Array.MaxLength)
            || repeat == 0 || repeat > (ulong)storage.StoredSize / Align8(compressed))
        {
            throw new DwgException("R2007 system page size is invalid or exceeds its limit.");
        }

        int blocks = (int)((Align8(compressed) * repeat + SystemBlockSize - 1) / SystemBlockSize);
        encodedBytes = (long)blocks * EncodedBlockSize;
        var payload = Unstripe(ReadBlocks(file, storage, blocks), blocks, SystemBlockSize);
        if (compressed == plain)
        {
            return payload.AsSpan(0, (int)plain).ToArray();
        }

        var output = new byte[(int)plain];
        R2007LzDecoder.Decode(payload.AsSpan(0, (int)compressed), output);
        return output;
    }

    private static Dictionary<long, Page> ReadPageMap(ReadOnlySpan<byte> bytes, long fileSize, ulong count)
    {
        const int entrySize = 16;
        if (bytes.Length % entrySize != 0 || (ulong)(bytes.Length / entrySize) != count)
        {
            throw new DwgException("R2007 page map count does not match its size.");
        }

        var pages = new Dictionary<long, Page>();
        long fileOffset = FirstPageOffset;
        for (int at = 0; at < bytes.Length; at += entrySize)
        {
            ulong length = U64(bytes, at);
            long id = I64(bytes, at + 8);
            if (length == 0 || length > (ulong)(fileSize - fileOffset)
                || !pages.TryAdd(id, new Page(fileOffset, (long)length)))
            {
                throw new DwgException("R2007 page map has an invalid or duplicate entry.");
            }

            fileOffset += (long)length;
        }

        return pages;
    }

    private static Dictionary<string, Section> ReadSectionMap(ReadOnlySpan<byte> bytes, Dictionary<long, Page> pages)
    {
        const int descriptorSize = 64;
        const int referenceSize = 56;
        var sections = new Dictionary<string, Section>(StringComparer.Ordinal);
        while (!bytes.IsEmpty)
        {
            if (bytes.Length < descriptorSize)
            {
                throw new DwgException("R2007 section map descriptor is truncated.");
            }

            ulong length = U64(bytes, 0);
            ulong encryption = U64(bytes, 16);
            ulong nameLength = U64(bytes, 32);
            ulong encoding = U64(bytes, 48);
            ulong count = U64(bytes, 56);
            bytes = bytes[descriptorSize..];
            if (!TryReadSectionEntry(bytes, nameLength, count, pages, referenceSize,
                    out string name, out int consumed, out var references))
            {
                throw new DwgException("R2007 section map name or reference count is invalid.");
            }

            bytes = bytes[consumed..];
            if (name.Length != 0 && !sections.TryAdd(name, new Section(length, encryption, encoding, references)))
            {
                throw new DwgException($"Duplicate R2007 section name '{name}'.");
            }
        }

        return sections;
    }

    private static bool TryReadSectionEntry(
        ReadOnlySpan<byte> bytes,
        ulong nameLength,
        ulong count,
        Dictionary<long, Page> pages,
        int referenceSize,
        out string name,
        out int consumed,
        out List<SectionPage> references)
    {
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
                || count > ((ulong)bytes.Length - nameBytes) / (ulong)referenceSize)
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
                if (!pages.TryGetValue(I64(reference, 16), out var physical))
                {
                    valid = false;
                    break;
                }

                parsed.Add(new SectionPage(physical, U64(reference, 0), U64(reference, 24), U64(reference, 32)));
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

    // Reads the interleaved blocks at the start of a stored page; the rest of the page is padding.
    private static byte[] ReadBlocks(ByteSource file, Page storage, int blocks)
    {
        if (blocks <= 0 || blocks > storage.StoredSize / EncodedBlockSize)
        {
            throw new DwgException("R2007 interleaved page is truncated.");
        }

        return file.ReadBytes(storage.FileOffset, checked(blocks * EncodedBlockSize));
    }

    // Validate parity before returning the systematic data symbols. Error correction is not attempted.
    private static byte[] Unstripe(ReadOnlySpan<byte> source, int blocks, int dataSize)
    {
        if (blocks <= 0 || blocks > source.Length / EncodedBlockSize)
        {
            throw new DwgException("R2007 interleaved page is truncated.");
        }

        R2007PageParity.Verify(source, blocks, dataSize);
        var result = new byte[blocks * dataSize];
        for (int block = 0; block < blocks; block++)
        {
            for (int i = 0; i < dataSize; i++)
            {
                result[(block * dataSize) + i] = source[(i * blocks) + block];
            }
        }

        return result;
    }

    private static ulong Align8(ulong value) => (value + 7) & ~7UL;
    private static ulong U64(ReadOnlySpan<byte> input, int offset) => BinaryPrimitives.ReadUInt64LittleEndian(input[offset..]);
    private static long I64(ReadOnlySpan<byte> input, int offset) => BinaryPrimitives.ReadInt64LittleEndian(input[offset..]);
}
