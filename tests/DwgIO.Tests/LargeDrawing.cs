using System.Buffers.Binary;
using System.Text;
using DwgIO.Internal.Cipher;
using DwgIO.Internal.Container;

namespace DwgIO.Tests;

/// <summary>Turns a small public drawing into a large one by replacing its object section with many pages.</summary>
internal static class LargeDrawing
{
    private const int PageBytes = 0x7400;
    private const int EntryBytes = 0x60;

    /// <summary>
    /// Writes <paramref name="fixture"/> to <paramref name="path"/> with an <c>AcDb:AcDbObjects</c> section of
    /// <paramref name="objectPages"/> uncompressed pages. All other sections keep their pages and contents. As in
    /// real drawings, the page map comes last.
    /// </summary>
    public static void Write(string path, byte[] fixture, int objectPages)
    {
        var original = R2004Container.Parse(new MemoryByteSource(fixture));
        var rows = original.PageMap.Entries;
        var last = rows[^1];
        long offset = (long)last.FileOffset + last.Size;
        int number = rows.Where(r => !r.IsGap).Max(r => r.Number) + 1;
        int firstObjectPage = number;

        using var file = File.Create(path);
        file.Write(fixture, 0, (int)offset);

        var pageRows = new MemoryStream();
        foreach (var row in rows)
        {
            WriteInt32(pageRows, row.Number);
            WriteInt32(pageRows, (int)row.Size);
            if (row.IsGap)
            {
                pageRows.Write(new byte[16]);
            }
        }

        var page = new byte[0x20 + PageBytes];
        page.AsSpan(0x20).Fill(0x5A);
        for (int i = 0; i < objectPages; i++)
        {
            var header = page.AsSpan(0, 0x20);
            header.Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(header, DataPageHeader.ExpectedPageType);
            BinaryPrimitives.WriteUInt32LittleEndian(header[8..], PageBytes);
            BinaryPrimitives.WriteUInt32LittleEndian(header[12..], (uint)page.Length);
            BinaryPrimitives.WriteUInt64LittleEndian(header[16..], (ulong)i * PageBytes);
            DwgCipher.UnmaskPageHeader(header, (uint)offset);
            file.Write(page);
            WriteInt32(pageRows, number++);
            WriteInt32(pageRows, page.Length);
            offset += page.Length;
        }

        int sectionMapNumber = number++;
        byte[] sectionMap = SyntheticClassDrawing.MapPage(MapPageHeader.SectionMapType,
            SectionMapPayload(original.SectionMap, firstObjectPage, objectPages));
        file.Write(sectionMap);
        WriteInt32(pageRows, sectionMapNumber);
        WriteInt32(pageRows, sectionMap.Length);
        offset += sectionMap.Length;

        // The row of the page map itself; its size does not matter because no page follows.
        WriteInt32(pageRows, number);
        WriteInt32(pageRows, 0);
        file.Write(SyntheticClassDrawing.MapPage(MapPageHeader.PageMapType, pageRows.ToArray()));

        var block = fixture.AsSpan(0x80, DwgCipher.HeaderBlockLength).ToArray();
        DwgCipher.XorHeaderBlock(block);
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(0x50), (uint)number);
        BinaryPrimitives.WriteUInt64LittleEndian(block.AsSpan(0x54), (ulong)offset - 0x100);
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(0x5C), (uint)sectionMapNumber);
        block.AsSpan(0x68, 4).Clear();
        BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(0x68), DwgCrc.Crc32(0, (byte[])block.Clone()));
        DwgCipher.XorHeaderBlock(block);
        file.Position = 0x80;
        file.Write(block);
    }

    private static byte[] SectionMapPayload(SectionMap map, int firstObjectPage, int objectPages)
    {
        var payload = new MemoryStream();
        payload.Write(new byte[0x14]);
        foreach (var section in map.Sections)
        {
            bool large = section.Name == "AcDb:AcDbObjects";
            int pageCount = large ? objectPages : section.Pages.Count;
            var entry = new byte[EntryBytes];
            BinaryPrimitives.WriteUInt64LittleEndian(entry, large ? (ulong)objectPages * PageBytes : section.Size);
            BinaryPrimitives.WriteInt32LittleEndian(entry.AsSpan(8), pageCount);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(12), large ? PageBytes : section.MaxPageSize);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(20), large ? 1 : section.Compression);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(24), section.SectionId);
            BinaryPrimitives.WriteUInt32LittleEndian(entry.AsSpan(28), section.Encryption);
            Encoding.UTF8.GetBytes(section.Name).CopyTo(entry, 32);
            payload.Write(entry);
            for (int i = 0; i < pageCount; i++)
            {
                var reference = new byte[16];
                BinaryPrimitives.WriteUInt32LittleEndian(reference,
                    large ? (uint)(firstObjectPage + i) : section.Pages[i].PageNumber);
                BinaryPrimitives.WriteUInt32LittleEndian(reference.AsSpan(4), large ? PageBytes : section.Pages[i].DataSize);
                BinaryPrimitives.WriteUInt64LittleEndian(reference.AsSpan(8),
                    large ? (ulong)i * PageBytes : section.Pages[i].StartOffset);
                payload.Write(reference);
            }
        }

        byte[] bytes = payload.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(bytes, map.Sections.Count);
        return bytes;
    }

    private static void WriteInt32(MemoryStream output, int value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        output.Write(bytes);
    }
}
