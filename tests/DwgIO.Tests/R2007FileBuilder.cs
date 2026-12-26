using System.Buffers.Binary;
using System.Text;
using DwgIO.Internal.Container;

namespace DwgIO.Tests;

/// <summary>Writes synthetic AC1021 containers: coded file header, page map, section map and data pages.</summary>
internal sealed class R2007FileBuilder
{
    public const int SequentialEncoding = 1;
    public const int InterleavedEncoding = 4;
    public const int HeaderOffset = 0x80;
    public const int FirstPageOffset = 0x480;
    public const ulong RandomSeed = 0x0123456789abcdef;

    private readonly List<Section> _sections = [];

    /// <summary>Stored bytes of a page and the bytes they decompress to; equal arrays mean no compression.</summary>
    public sealed record Page(ulong Offset, byte[] Stored, byte[] Plain)
    {
        public Page(ulong offset, byte[] plain) : this(offset, plain, plain)
        {
        }

        public ulong? DeclaredSize { get; init; }

        public ulong? DeclaredStoredSize { get; init; }

        public ulong? Crc { get; init; }

        public ulong? Checksum { get; init; }
    }

    public sealed record Section(string Name, ulong Size, ulong Encoding, params Page[] Pages)
    {
        public ulong Encryption { get; init; }
    }

    /// <summary>Changes a field of the decoded file header before its CRC is computed.</summary>
    public Action<byte[]>? EditHeader { get; init; }

    /// <summary>Replaces the CRC that the decoded file header stores of itself.</summary>
    public ulong? HeaderCrc { get; init; }

    /// <summary>Seed of the CRC and checksum of the data pages.</summary>
    public ulong DataSeed { get; init; }

    /// <summary>Seeds of the map CRCs, 10 bits each.</summary>
    public ulong PageMapSeed { get; init; }

    /// <inheritdoc cref="PageMapSeed"/>
    public ulong SectionMapSeed { get; init; }

    /// <summary>File offset and stored size of the pages by page number: 1 page map, 2 section map, then data.</summary>
    public List<(int Offset, int Size)> Placement { get; } = [];

    public R2007FileBuilder Add(Section section)
    {
        _sections.Add(section);
        return this;
    }

    public byte[] Build()
    {
        var pages = new List<byte[]>();
        var sectionMap = new List<byte>();
        foreach (var section in _sections)
        {
            byte[] name = Encoding.Unicode.GetBytes(section.Name + "\0");
            Append(sectionMap, section.Size, 0xf800, section.Encryption, 0x1234, (ulong)name.Length, 0, section.Encoding, (ulong)section.Pages.Length);
            sectionMap.AddRange(name);
            foreach (var page in section.Pages)
            {
                pages.Add(EncodeDataPage(page.Stored, section.Encoding));
                Append(sectionMap, page.Offset, 0xf800, (ulong)pages.Count + 2,
                    page.DeclaredSize ?? (ulong)page.Plain.Length,
                    page.DeclaredStoredSize ?? (ulong)page.Stored.Length,
                    page.Checksum ?? R2007Checksum.PageChecksum(page.Plain, DataSeed),
                    page.Crc ?? R2007Checksum.PageCrc(page.Stored, DataSeed));
            }
        }

        byte[] sectionMapPage = EncodeSystemPage([.. sectionMap]);

        // The page map lists itself, so its size has to be known first; one block holds 14 entries.
        int pageMapSize = (pages.Count + 2) * 16;
        int pageMapStored = Align32((pageMapSize + 238) / 239 * 255);
        var pageMap = new List<byte>();
        Append(pageMap, (ulong)pageMapStored, 1, (ulong)sectionMapPage.Length, 2);
        for (int i = 0; i < pages.Count; i++)
        {
            Append(pageMap, (ulong)pages[i].Length, (ulong)i + 3);
        }

        byte[] pageMapPage = EncodeSystemPage([.. pageMap]);
        var file = new List<byte>(new byte[FirstPageOffset]);
        Placement.Clear();
        foreach (byte[] page in new[] { pageMapPage, sectionMapPage }.Concat(pages))
        {
            Placement.Add((file.Count, page.Length));
            file.AddRange(page);
        }

        byte[] result = [.. file];
        "AC1021"u8.CopyTo(result);
        WriteHeader(result, [.. pageMap], [.. sectionMap]);
        return result;
    }

    /// <summary>Appends the parity to data that fills whole codewords and interleaves the codewords.</summary>
    public static byte[] EncodeInterleaved(ReadOnlySpan<byte> data, int blocks, int parityBytes)
    {
        int dataBytes = 255 - parityBytes;
        var padded = new byte[blocks * dataBytes];
        data.CopyTo(padded);
        var result = new byte[blocks * 255];
        for (int block = 0; block < blocks; block++)
        {
            byte[] codeword = [.. padded.AsSpan(block * dataBytes, dataBytes), .. Parity(padded.AsSpan(block * dataBytes, dataBytes), parityBytes)];
            for (int i = 0; i < codeword.Length; i++)
            {
                result[(i * blocks) + block] = codeword[i];
            }
        }

        return result;
    }

    /// <summary>Stores the data in order, then the parity of each codeword; the fill of the last one is dropped.</summary>
    public static byte[] EncodeSequential(ReadOnlySpan<byte> data, ReadOnlySpan<byte> fill)
    {
        const int dataBytes = 251;
        int blocks = (data.Length + dataBytes - 1) / dataBytes;
        byte[] padded = [.. data, .. fill[..((blocks * dataBytes) - data.Length)]];
        var result = new List<byte>(data.ToArray());
        for (int block = 0; block < blocks; block++)
        {
            result.AddRange(Parity(padded.AsSpan(block * dataBytes, dataBytes), 4));
        }

        return [.. result];
    }

    // The code is cyclic and its data comes first, so the parity is data * x^parityBytes modulo the generator.
    private static byte[] Parity(ReadOnlySpan<byte> data, int parityBytes)
    {
        int polynomial = parityBytes == 16 ? 0x169 : 0x11d;
        byte[] generator = [1];
        int root = 1;
        for (int r = 0; r < parityBytes; r++)
        {
            root = Multiply(root, 2, polynomial);
            var next = new byte[generator.Length + 1];
            for (int i = 0; i < generator.Length; i++)
            {
                next[i] ^= (byte)Multiply(generator[i], root, polynomial);
                next[i + 1] ^= generator[i];
            }

            generator = next;
        }

        var remainder = new byte[parityBytes];
        for (int i = data.Length - 1; i >= 0; i--)
        {
            int feedback = data[i] ^ remainder[^1];
            for (int j = parityBytes - 1; j >= 0; j--)
            {
                remainder[j] = (byte)((j == 0 ? 0 : remainder[j - 1]) ^ Multiply(feedback, generator[j], polynomial));
            }
        }

        return remainder;
    }

    private static int Multiply(int a, int b, int polynomial)
    {
        int result = 0;
        for (; b != 0; b >>= 1)
        {
            result ^= (b & 1) != 0 ? a : 0;
            a <<= 1;
            a ^= (a & 256) != 0 ? polynomial : 0;
        }

        return result;
    }

    private void WriteHeader(byte[] file, byte[] pageMap, byte[] sectionMap)
    {
        var header = new byte[0x110];
        Set(header, 0x08, (ulong)file.Length);
        Set(header, 0x10, R2007Checksum.PageCrc(pageMap, PageMapSeed));
        Set(header, 0x18, 1);
        Set(header, 0x20, SpreadSeed(PageMapSeed));
        Set(header, 0x40, 1);
        Set(header, 0x50, (ulong)pageMap.Length);
        Set(header, 0x58, (ulong)pageMap.Length);
        Set(header, 0x60, (ulong)pageMap.Length / 16);
        Set(header, 0x80, R2007Checksum.PageCrc(pageMap, PageMapSeed));
        Set(header, 0xa8, R2007Checksum.PageCrc(sectionMap, SectionMapSeed));
        Set(header, 0xb0, (ulong)sectionMap.Length);
        Set(header, 0xc0, 2);
        Set(header, 0xc8, (ulong)sectionMap.Length);
        Set(header, 0xd0, R2007Checksum.PageCrc(sectionMap, SectionMapSeed));
        Set(header, 0xd8, 1);
        Set(header, 0xe0, SpreadSeed(SectionMapSeed));
        Set(header, 0xf0, DataSeed);
        Set(header, 0x100, RandomSeed);
        EditHeader?.Invoke(header);
        Set(header, 0x108, HeaderCrc ?? R2007Checksum.HeaderCrc(header));

        var envelope = new byte[32 + header.Length];
        Set(envelope, 16, R2007Checksum.HeaderCrc(header));
        BinaryPrimitives.WriteInt32LittleEndian(envelope.AsSpan(24), -header.Length);
        header.CopyTo(envelope, 32);
        EncodeInterleaved(envelope, 3, 16).CopyTo(file, HeaderOffset);
    }

    // Bit 9 of the seed goes to bit 5, bit 8 to bit 11 and so on up to bit 59; the other bits are random in real files.
    private static ulong SpreadSeed(ulong seed)
    {
        ulong value = 0;
        for (int bit = 0; bit < 64; bit++)
        {
            bool set = bit % 6 == 5 ? ((seed >> (9 - (bit / 6))) & 1) != 0 : bit % 2 == 0;
            value |= set ? 1UL << bit : 0;
        }

        return value;
    }

    private static byte[] EncodeSystemPage(byte[] data)
    {
        int aligned = (data.Length + 7) & ~7;
        return Pad(EncodeInterleaved(data, (aligned + 238) / 239, 16));
    }

    private static byte[] EncodeDataPage(byte[] stored, ulong encoding)
    {
        var aligned = new byte[(stored.Length + 7) & ~7];
        stored.CopyTo(aligned, 0);
        return Pad(encoding == SequentialEncoding
            ? EncodeSequential(aligned, R2007Checksum.CreateFill(RandomSeed))
            : EncodeInterleaved(aligned, (aligned.Length + 250) / 251, 4));
    }

    private static int Align32(int size) => (size + 31) & ~31;

    private static byte[] Pad(byte[] page) => [.. page, .. new byte[Align32(page.Length) - page.Length]];

    private static void Set(byte[] target, int offset, ulong value) =>
        BinaryPrimitives.WriteUInt64LittleEndian(target.AsSpan(offset), value);

    private static void Append(List<byte> target, params ulong[] values)
    {
        var bytes = new byte[8];
        foreach (ulong value in values)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
            target.AddRange(bytes);
        }
    }
}
