using System.Buffers.Binary;
using System.Text;
using DwgIO.Internal.Cipher;
using DwgIO.Internal.Container;

namespace DwgIO.Tests;

/// <summary>Builds minimal synthetic R2004-family and R2007 files carrying an AcDb:Classes section.</summary>
internal static class SyntheticClassDrawing
{
    private static readonly byte[] ClassSentinel =
        Convert.FromHexString("8DA1C4B8C4A9F8C5C0DCF45FE7CFB68A");

    /// <summary>Builds an AcDb:Classes section with separate UTF-16 string streams (R2007+ framing).</summary>
    public static byte[] ClassSection(int year, params (string AppName, string CppClassName, string DxfName)[] classes)
    {
        var data = new RecordBitWriter();
        data.WriteZeros(4); // total data bits, filled below
        data.WritePackedShortRaw((ushort)(499 + classes.Length));
        data.WriteRawByte(0);
        data.WriteRawByte(0);
        data.WriteBit(true);
        for (int i = 0; i < classes.Length; i++)
        {
            data.WritePackedShortRaw((ushort)(500 + i));
            data.WritePackedShortRaw(0);
            data.WriteBit(false);
            data.WritePackedShortRaw(0x1F3);
            for (int field = 0; field < 5; field++)
            {
                data.WriteTwoBits(2); // packed integer zero
            }
        }

        int stringStart = data.BitsUsed;
        foreach (var cls in classes)
        {
            WriteString(data, cls.AppName);
            WriteString(data, cls.CppClassName);
            WriteString(data, cls.DxfName);
        }

        int stringBits = data.BitsUsed - stringStart;
        if (stringBits >= 0x8000)
        {
            int high = stringBits >> 15;
            data.WriteRawByte((byte)high);
            data.WriteRawByte((byte)(high >> 8));
        }

        int low = (stringBits & 0x7FFF) | (stringBits >= 0x8000 ? 0x8000 : 0);
        data.WriteRawByte((byte)low);
        data.WriteRawByte((byte)(low >> 8));
        data.WriteBit(true);

        byte[] payload = data.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(payload, data.BitsUsed);
        int headerSize = year >= 2010 ? 24 : 20;
        byte[] section = new byte[headerSize + payload.Length];
        ClassSentinel.CopyTo(section, 0);
        BinaryPrimitives.WriteInt32LittleEndian(section.AsSpan(16), payload.Length);
        payload.CopyTo(section, headerSize);
        return section;
    }

    /// <summary>Builds an AC1032 file whose AcDb:Classes section declares the full
    /// <paramref name="classSection"/> size but stores only <paramref name="storedLength"/> bytes.</summary>
    public static byte[] R2004File(byte[] classSection, int storedLength)
    {
        if (storedLength < 0 || storedLength > classSection.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(storedLength));
        }

        byte[] stored = classSection[..storedLength];
        int dataPageSize = 0x20 + stored.Length;

        var pageMapPayload = new byte[3 * 8];
        WriteInt32(pageMapPayload, 0, 1);
        WriteInt32(pageMapPayload, 8, 2);
        WriteInt32(pageMapPayload, 16, 3);

        int mapPayloadLength = pageMapPayload.Length;
        int page1Size = 0x14 + Lz77LiteralLength(mapPayloadLength);
        var sectionMapPayload = new byte[0x14 + 0x60 + 16];
        WriteInt32(sectionMapPayload, 0, 1); // one section entry
        int entryAt = 0x14;
        WriteUInt64(sectionMapPayload, entryAt, (ulong)classSection.Length);
        WriteUInt32(sectionMapPayload, entryAt + 8, 1); // page count
        WriteUInt32(sectionMapPayload, entryAt + 12, (uint)Math.Max(classSection.Length, 1)); // max page size
        WriteUInt32(sectionMapPayload, entryAt + 20, 1); // uncompressed
        WriteUInt32(sectionMapPayload, entryAt + 24, 1); // section id
        WriteUInt32(sectionMapPayload, entryAt + 28, 0); // encryption
        Encoding.UTF8.GetBytes("AcDb:Classes").CopyTo(sectionMapPayload, entryAt + 32);
        int pageRefAt = entryAt + 0x60;
        WriteUInt32(sectionMapPayload, pageRefAt, 3); // page number
        WriteUInt32(sectionMapPayload, pageRefAt + 4, (uint)stored.Length);
        WriteUInt64(sectionMapPayload, pageRefAt + 8, 0); // section offset
        int page2Size = 0x14 + Lz77LiteralLength(sectionMapPayload.Length);

        WriteUInt32(pageMapPayload, 4, (uint)page1Size);
        WriteUInt32(pageMapPayload, 12, (uint)page2Size);
        WriteUInt32(pageMapPayload, 20, (uint)dataPageSize);
        byte[] page1 = MapPage(MapPageHeader.PageMapType, pageMapPayload, page1Size);
        byte[] page2 = MapPage(MapPageHeader.SectionMapType, sectionMapPayload, page2Size);

        int dataOffset = 0x100 + page1Size + page2Size;
        var dataPage = new byte[dataPageSize];
        WriteUInt32(dataPage, 0, DataPageHeader.ExpectedPageType);
        WriteUInt32(dataPage, 4, 1); // section number
        WriteUInt32(dataPage, 8, (uint)stored.Length);
        WriteUInt32(dataPage, 12, (uint)dataPage.Length);
        WriteUInt64(dataPage, 16, 0); // section start offset
        DwgCipher.UnmaskPageHeader(dataPage.AsSpan(0, 0x20), (uint)dataOffset);
        stored.CopyTo(dataPage, 0x20);

        var block = new byte[DwgCipher.HeaderBlockLength];
        "AcFssFcAJMB"u8.CopyTo(block);
        WriteUInt32(block, 0x28, 3); // last page number
        WriteUInt64(block, 0x2C, (ulong)(dataOffset + dataPageSize)); // last page end offset
        WriteUInt32(block, 0x40, 3); // page count
        WriteUInt32(block, 0x50, 1); // page map page number
        WriteUInt64(block, 0x54, 0); // page map offset (file offset adds 0x100)
        WriteUInt32(block, 0x5C, 2); // section map page number
        WriteUInt32(block, 0x60, 3); // page table length
        WriteUInt32(block, 0x68, DwgCrc.Crc32(0, (byte[])block.Clone()));
        DwgCipher.XorHeaderBlock(block);

        var file = new byte[0x100 + page1Size + page2Size + dataPageSize];
        "AC1032"u8.CopyTo(file);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x13), 30);
        block.CopyTo(file, 0x80);
        page1.CopyTo(file, 0x100);
        page2.CopyTo(file, 0x100 + page1Size);
        dataPage.CopyTo(file, dataOffset);
        return file;
    }

    public static void WithFile(byte[] bytes, Action<string> test)
    {
        var folder = Directory.CreateTempSubdirectory("dwg-classes-");
        try
        {
            string path = Path.Combine(folder.FullName, "synthetic.dwg");
            File.WriteAllBytes(path, bytes);
            test(path);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static byte[] MapPage(uint pageType, byte[] payload, int expectedSize)
    {
        byte[] compressed = Lz77Literals(payload);
        var page = new byte[0x14 + compressed.Length];
        if (page.Length != expectedSize)
        {
            throw new InvalidOperationException("Synthetic map page length mismatch.");
        }

        WriteUInt32(page, 0, pageType);
        WriteUInt32(page, 4, (uint)payload.Length);
        WriteUInt32(page, 8, (uint)compressed.Length);
        WriteUInt32(page, 12, 2); // LZ77
        compressed.CopyTo(page, 0x14);
        return page;
    }

    private static void WriteString(RecordBitWriter data, string value)
    {
        data.WritePackedShortRaw((ushort)value.Length);
        foreach (byte b in Encoding.Unicode.GetBytes(value))
        {
            data.WriteRawByte(b);
        }
    }

    private static int Lz77LiteralLength(int length)
    {
        if (length is < 4 or > 18)
        {
            if (length < 19)
            {
                throw new InvalidOperationException("Unsupported synthetic literal length.");
            }

            int remainder = length - 18;
            int zeros = (remainder - 1) / 255;
            return 2 + zeros + length + 1;
        }

        return length + 2;
    }

    private static byte[] Lz77Literals(byte[] data)
    {
        var output = new List<byte>();
        if (data.Length <= 18)
        {
            output.Add((byte)(data.Length - 3));
        }
        else
        {
            int remainder = data.Length - 18;
            int zeros = (remainder - 1) / 255;
            int last = remainder - (zeros * 255);
            output.Add(0);
            for (int i = 0; i < zeros; i++)
            {
                output.Add(0);
            }

            output.Add((byte)last);
        }

        output.AddRange(data);
        output.Add(0x11);
        return [.. output];
    }

    private static void WriteUInt16(byte[] data, int offset, ushort value) =>
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), value);

    private static void WriteUInt32(byte[] data, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);

    private static void WriteInt32(byte[] data, int offset, int value) =>
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset), value);

    private static void WriteUInt64(byte[] data, int offset, ulong value) =>
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(offset), value);

    private static void WriteInt64(byte[] data, int offset, long value) =>
        BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(offset), value);
}
