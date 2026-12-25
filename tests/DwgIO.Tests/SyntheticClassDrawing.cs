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
    public static byte[] ClassSection(int year, params (string AppName, string CppClassName, string DxfName)[] classes) =>
        ClassSection(year, 0, classes);

    /// <summary>Builds an AcDb:Classes section using the R2010 layout selected by the maintenance version.</summary>
    public static byte[] ClassSection(
        int year,
        int maintenanceVersion,
        params (string AppName, string CppClassName, string DxfName)[] classes)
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
        bool hasSizeHighWord = (year >= 2010 && maintenanceVersion > 3) || year >= 2018;
        int headerSize = hasSizeHighWord ? 24 : 20;
        byte[] section = new byte[headerSize + payload.Length];
        ClassSentinel.CopyTo(section, 0);
        BinaryPrimitives.WriteInt32LittleEndian(section.AsSpan(16), payload.Length);
        payload.CopyTo(section, headerSize);
        return section;
    }

    /// <summary>Builds an R2004-family file whose AcDb:Classes section declares the full
    /// <paramref name="classSection"/> size but stores only <paramref name="storedLength"/> bytes.</summary>
    public static byte[] R2004File(
        byte[] classSection,
        int storedLength,
        string versionMagic = "AC1032",
        byte maintenanceVersion = 0)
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
        Encoding.ASCII.GetBytes(versionMagic).CopyTo(file, 0);
        file[0x0B] = maintenanceVersion;
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x13), 30);
        block.CopyTo(file, 0x80);
        page1.CopyTo(file, 0x100);
        page2.CopyTo(file, 0x100 + page1Size);
        dataPage.CopyTo(file, dataOffset);
        return file;
    }

    /// <summary>Builds an AC1021 file carrying <paramref name="classSection"/> in AcDb:Classes.</summary>
    public static byte[] R2007File(byte[] classSection)
    {
        const int DataBytes = 251;
        const int DataParity = 4;
        const int SystemDataBytes = 239;
        const int SystemParity = 16;
        const int SystemPolynomial = 0x169;
        const int DataPolynomial = 0x11D;

        int dataBlocks = ((classSection.Length + 7) & ~7) + DataBytes - 1;
        dataBlocks /= DataBytes;
        var dataFlat = new byte[dataBlocks * DataBytes];
        classSection.CopyTo(dataFlat, 0);
        byte[] dataPage = EncodePage(dataFlat, dataBlocks, DataBytes, DataParity, DataPolynomial);

        byte[] sectionMap = BuildSectionMap("AcDb:Classes", (ulong)classSection.Length, 1,
            (ulong)classSection.Length, (ulong)classSection.Length);
        byte[] sectionMapPage = EncodePage(Pad(sectionMap, SystemDataBytes), 1, SystemDataBytes, SystemParity, SystemPolynomial);

        int dataLength = dataPage.Length;
        int sectionMapLength = sectionMapPage.Length;
        int pageMapLength = 255;
        var pageMap = new byte[3 * 16];
        WriteUInt64(pageMap, 0, (ulong)dataLength);
        WriteInt64(pageMap, 8, 1);
        WriteUInt64(pageMap, 16, (ulong)sectionMapLength);
        WriteInt64(pageMap, 24, 2);
        WriteUInt64(pageMap, 32, (ulong)pageMapLength);
        WriteInt64(pageMap, 40, 3);
        byte[] pageMapPage = EncodePage(Pad(pageMap, SystemDataBytes), 1, SystemDataBytes, SystemParity, SystemPolynomial);

        int fileLength = 0x480 + dataLength + sectionMapLength + pageMapLength;
        var header = new byte[0x110];
        WriteUInt64(header, 0x08, (ulong)fileLength);
        WriteUInt64(header, 0x18, 1); // page map repeat
        WriteUInt64(header, 0x38, (ulong)(dataLength + sectionMapLength)); // page map offset from 0x480
        WriteUInt64(header, 0x40, 0); // page map id: locate by offset
        WriteUInt64(header, 0x50, (ulong)pageMap.Length);
        WriteUInt64(header, 0x58, (ulong)pageMap.Length);
        WriteUInt64(header, 0x60, 3); // page map entry count
        WriteUInt64(header, 0xb0, (ulong)sectionMap.Length);
        WriteUInt64(header, 0xc0, 2); // section map page id
        WriteUInt64(header, 0xc8, (ulong)sectionMap.Length);
        WriteUInt64(header, 0xd8, 1);

        var envelope = new byte[3 * SystemDataBytes];
        WriteInt32(envelope, 24, -272); // stored uncompressed header size
        header.CopyTo(envelope, 32);
        byte[] headerPage = EncodePage(envelope, 3, SystemDataBytes, SystemParity, SystemPolynomial);

        var file = new byte[fileLength];
        "AC1021"u8.CopyTo(file);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x13), 30);
        headerPage.CopyTo(file, 0x80);
        dataPage.CopyTo(file, 0x480);
        sectionMapPage.CopyTo(file, 0x480 + dataLength);
        pageMapPage.CopyTo(file, 0x480 + dataLength + sectionMapLength);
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
        byte[] page = MapPage(pageType, payload);
        return page.Length == expectedSize
            ? page
            : throw new InvalidOperationException("Synthetic map page length mismatch.");
    }

    /// <summary>Builds a page map or section map page around <paramref name="payload"/>.</summary>
    public static byte[] MapPage(uint pageType, byte[] payload)
    {
        byte[] compressed = Lz77Literals(payload);
        var page = new byte[0x14 + compressed.Length];
        WriteUInt32(page, 0, pageType);
        WriteUInt32(page, 4, (uint)payload.Length);
        WriteUInt32(page, 8, (uint)compressed.Length);
        WriteUInt32(page, 12, 2); // LZ77
        compressed.CopyTo(page, 0x14);
        return page;
    }

    private static byte[] BuildSectionMap(string name, ulong size, long pageId, ulong pageSize, ulong compressedSize)
    {
        byte[] nameBytes = Encoding.Unicode.GetBytes(name + "\0");
        var map = new byte[64 + nameBytes.Length + 56];
        WriteUInt64(map, 0, size);
        WriteUInt64(map, 8, size);
        WriteUInt64(map, 16, 0); // encryption
        WriteUInt64(map, 32, (ulong)nameBytes.Length);
        WriteUInt64(map, 48, 4); // encoding
        WriteUInt64(map, 56, 1); // page count
        nameBytes.CopyTo(map, 64);
        int referenceAt = 64 + nameBytes.Length;
        WriteUInt64(map, referenceAt, 0); // offset within section
        WriteUInt64(map, referenceAt + 8, 0x100);
        WriteInt64(map, referenceAt + 16, pageId);
        WriteUInt64(map, referenceAt + 24, pageSize);
        WriteUInt64(map, referenceAt + 32, compressedSize);
        return map;
    }

    private static byte[] Pad(byte[] data, int length)
    {
        if (data.Length > length)
        {
            throw new InvalidOperationException("Synthetic system page is too large.");
        }

        var padded = new byte[length];
        data.CopyTo(padded, 0);
        return padded;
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

    private static byte[] EncodePage(byte[] data, int lanes, int dataBytes, int parityBytes, int polynomial)
    {
        if (data.Length != lanes * dataBytes)
        {
            throw new ArgumentException("Synthetic page data length does not match its lanes.", nameof(data));
        }

        var output = new byte[lanes * 255];
        for (int lane = 0; lane < lanes; lane++)
        {
            var block = data.AsSpan(lane * dataBytes, dataBytes);
            byte[] parity = ComputeParity(block, parityBytes, polynomial);
            for (int i = 0; i < dataBytes; i++)
            {
                output[(i * lanes) + lane] = block[i];
            }

            for (int i = 0; i < parityBytes; i++)
            {
                output[((dataBytes + i) * lanes) + lane] = parity[i];
            }
        }

        return output;
    }

    private static byte[] ComputeParity(ReadOnlySpan<byte> data, int parityCount, int polynomial)
    {
        var equations = new byte[parityCount][];
        for (int r = 0; r < parityCount; r++)
        {
            var row = new byte[parityCount + 1];
            equations[r] = row;
            byte root = Power(2, r + 1, polynomial);
            byte coefficient = Power(root, data.Length, polynomial);
            byte term = 1;
            for (int i = 0; i < data.Length; i++)
            {
                row[parityCount] ^= Multiply(data[i], term, polynomial);
                term = Multiply(term, root, polynomial);
            }

            for (int j = 0; j < parityCount; j++)
            {
                row[j] = coefficient;
                coefficient = Multiply(coefficient, root, polynomial);
            }
        }

        for (int column = 0; column < parityCount; column++)
        {
            int pivot = column;
            while (equations[pivot][column] == 0)
            {
                pivot++;
            }

            if (pivot != column)
            {
                (equations[column], equations[pivot]) = (equations[pivot], equations[column]);
            }

            var current = equations[column];
            byte scale = Power(current[column], 254, polynomial);
            for (int k = column; k <= parityCount; k++)
            {
                current[k] = Multiply(current[k], scale, polynomial);
            }

            for (int r = 0; r < parityCount; r++)
            {
                if (r == column)
                {
                    continue;
                }

                var target = equations[r];
                byte factor = target[column];
                if (factor == 0)
                {
                    continue;
                }

                for (int k = column; k <= parityCount; k++)
                {
                    target[k] ^= Multiply(factor, current[k], polynomial);
                }
            }
        }

        var parity = new byte[parityCount];
        for (int i = 0; i < parityCount; i++)
        {
            parity[i] = equations[i][parityCount];
        }

        return parity;
    }

    private static byte Multiply(byte value, byte factor, int polynomial)
    {
        int result = 0;
        int left = value;
        int right = factor;
        while (right != 0)
        {
            if ((right & 1) != 0)
            {
                result ^= left;
            }

            left <<= 1;
            if ((left & 256) != 0)
            {
                left ^= polynomial;
            }

            right >>= 1;
        }

        return (byte)result;
    }

    private static byte Power(byte value, int exponent, int polynomial)
    {
        byte result = 1;
        while (exponent > 0)
        {
            if ((exponent & 1) != 0)
            {
                result = Multiply(result, value, polynomial);
            }

            value = Multiply(value, value, polynomial);
            exponent >>= 1;
        }

        return result;
    }

    private static void WriteUInt32(byte[] data, int offset, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);

    private static void WriteInt32(byte[] data, int offset, int value) =>
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset), value);

    private static void WriteUInt64(byte[] data, int offset, ulong value) =>
        BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(offset), value);

    private static void WriteInt64(byte[] data, int offset, long value) =>
        BinaryPrimitives.WriteInt64LittleEndian(data.AsSpan(offset), value);
}
