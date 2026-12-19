using System.Buffers.Binary;
using System.Text;
using DwgIO.Internal.Container;
using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

/// <summary>
/// Parses the <c>AcDb:Classes</c> section into <see cref="DwgClassInfo"/> entries.
/// </summary>
internal static class ClassesParser
{
    private const ushort FirstClassNumber = 500;
    private const int MaxClassCount = 65535;

    private static ReadOnlySpan<byte> StartSentinel =>
        [0x8D, 0xA1, 0xC4, 0xB8, 0xC4, 0xA9, 0xF8, 0xC5, 0xC0, 0xDC, 0xF4, 0x5F, 0xE7, 0xCF, 0xB6, 0x8A];

    public static IReadOnlyList<DwgClassInfo> Parse(byte[] bytes, int year, ushort codepage) =>
        Parse(bytes, year, codepage, bytes.Length, 0);

    /// <summary>
    /// Parses the class table from <paramref name="bytes"/>, treating only the leading
    /// <paramref name="coveredLength"/> bytes as stored section data. The remainder of the
    /// buffer is zero-filled by the container when stored pages cover less than the declared size.
    /// <paramref name="maintenanceVersion"/> selects the R2010 size word layout; R2010 and R2013
    /// files store a second 32-bit size word only when it is above 3.
    /// </summary>
    public static IReadOnlyList<DwgClassInfo> Parse(
        byte[] bytes,
        int year,
        ushort codepage,
        int coveredLength,
        int maintenanceVersion)
    {
        if (bytes.Length < 20)
        {
            throw new DwgException($"AcDb:Classes is too short ({bytes.Length} bytes).");
        }

        coveredLength = Math.Clamp(coveredLength, 0, bytes.Length);
        if (coveredLength < 20)
        {
            throw new DwgException(
                $"AcDb:Classes is truncated: stored pages cover {coveredLength} of {bytes.Length} declared bytes, before the size word.");
        }

        if (!bytes.AsSpan(0, 16).SequenceEqual(StartSentinel))
        {
            throw new DwgException("AcDb:Classes is missing the expected start sentinel.");
        }

        uint dataSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(16, 4));
        bool hasSizeHighWord = (year >= 2010 && maintenanceVersion > 3) || year >= 2018;
        int payloadOffset = hasSizeHighWord ? 24 : 20;
        if (dataSize == 0)
        {
            return [];
        }

        if (payloadOffset + (long)dataSize > coveredLength)
        {
            throw new DwgException(
                $"AcDb:Classes declares {dataSize} bytes at offset {payloadOffset}, exceeding the {coveredLength} stored bytes of the {bytes.Length}-byte section.");
        }

        byte[] data = bytes[payloadOffset..(payloadOffset + (int)dataSize)];
        return year >= 2007
            ? ParseWithSeparateStrings(data)
            : ParseInlineStrings(data, codepage);
    }

    private static List<DwgClassInfo> ParseWithSeparateStrings(byte[] data)
    {
        if (data.Length < 8)
        {
            throw new DwgException("AcDb:Classes payload is too short for R2007+ framing.");
        }

        uint totalSizeInBits = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(0, 4));
        long maxBits = (long)data.Length * 8;
        if (totalSizeInBits < 33 || totalSizeInBits > maxBits)
        {
            throw new DwgException($"AcDb:Classes bit size {totalSizeInBits} is outside the {maxBits}-bit payload.");
        }

        int flagBit = (int)totalSizeInBits - 1;
        int mainEndBit = flagBit;
        var tailReader = new BitReaderMsb(data);
        tailReader.SeekBit(flagBit);
        bool hasStrings = tailReader.ReadBit();

        BitReaderMsb? stringReader = null;
        if (hasStrings)
        {
            if (totalSizeInBits < 32 + 17)
            {
                throw new DwgException("AcDb:Classes string stream header is truncated.");
            }

            var lenReader = new BitReaderMsb(data);
            lenReader.SeekBit((int)totalSizeInBits - 17);
            int lengthEnd = (int)totalSizeInBits - 17;
            long stringBits = lenReader.ReadRawByte() | (lenReader.ReadRawByte() << 8);
            if ((stringBits & 0x8000) != 0)
            {
                // String streams of at least 32768 bits use a second length word.
                lengthEnd -= 16;
                if (lengthEnd < 32)
                {
                    throw new DwgException("AcDb:Classes extended string stream header is truncated.");
                }

                lenReader.SeekBit(lengthEnd);
                long high = lenReader.ReadRawByte() | (lenReader.ReadRawByte() << 8);
                stringBits = (stringBits & 0x7FFF) | (high << 15);
            }

            long stringStart = lengthEnd - stringBits;
            if (stringStart < 32)
            {
                throw new DwgException($"AcDb:Classes string stream start {stringStart} overlaps the header.");
            }

            mainEndBit = (int)stringStart;
            stringReader = new BitReaderMsb(data, endBit: lengthEnd);
            stringReader.SeekBit((int)stringStart);
        }

        var reader = new BitReaderMsb(data, endBit: mainEndBit);
        reader.SeekBit(32);
        uint maxClassNumber = reader.ReadPackedShort();
        if (maxClassNumber < FirstClassNumber)
        {
            return [];
        }

        int count = (int)(maxClassNumber - FirstClassNumber + 1);
        if (count > MaxClassCount)
        {
            throw new DwgException($"AcDb:Classes declares {count} classes, exceeding the safety cap.");
        }

        // R2004+ class header trailing fields: 2 bytes + 1 bit.
        reader.ReadRawByte();
        reader.ReadRawByte();
        reader.ReadBit();

        var classes = new List<DwgClassInfo>(count);
        for (int i = 0; i < count; i++)
        {
            ushort classNumber = (ushort)reader.ReadPackedShort();
            ushort proxyFlags = (ushort)reader.ReadPackedShort();
            bool wasZombie = reader.ReadBit();
            ushort itemClassId = (ushort)reader.ReadPackedShort();
            uint instanceCount = reader.ReadPackedInt();
            uint dwgVersion = reader.ReadPackedInt();
            uint maintVersion = reader.ReadPackedInt();
            _ = reader.ReadPackedInt();
            _ = reader.ReadPackedInt();

            string appName = stringReader is not null ? ReadUtf16String(stringReader) : string.Empty;
            string cppName = stringReader is not null ? ReadUtf16String(stringReader) : string.Empty;
            string dxfName = stringReader is not null ? ReadUtf16String(stringReader) : string.Empty;

            classes.Add(new DwgClassInfo
            {
                ClassNumber = classNumber,
                ProxyFlags = proxyFlags,
                AppName = appName,
                CppClassName = cppName,
                DxfName = dxfName,
                WasZombie = wasZombie,
                ItemClassId = itemClassId,
                InstanceCount = instanceCount,
                DwgVersion = dwgVersion,
                MaintVersion = maintVersion,
            });
        }

        return classes;
    }

    private static List<DwgClassInfo> ParseInlineStrings(byte[] data, ushort codepage)
    {
        var reader = new BitReaderMsb(data);
        uint maxClassNumber = reader.ReadPackedShort();
        if (maxClassNumber < FirstClassNumber)
        {
            return [];
        }

        int count = (int)(maxClassNumber - FirstClassNumber + 1);
        if (count > MaxClassCount)
        {
            throw new DwgException($"AcDb:Classes declares {count} classes, exceeding the safety cap.");
        }

        reader.ReadRawByte();
        reader.ReadRawByte();
        reader.ReadBit();

        Encoding encoding = MetadataByteCursor.GetEncoding(codepage);
        var classes = new List<DwgClassInfo>(count);
        for (int i = 0; i < count; i++)
        {
            ushort classNumber = (ushort)reader.ReadPackedShort();
            ushort proxyFlags = (ushort)reader.ReadPackedShort();
            string appName = ReadCodepageString(reader, encoding);
            string cppName = ReadCodepageString(reader, encoding);
            string dxfName = ReadCodepageString(reader, encoding);
            bool wasZombie = reader.ReadBit();
            ushort itemClassId = (ushort)reader.ReadPackedShort();
            uint instanceCount = reader.ReadPackedInt();
            uint dwgVersion = reader.ReadPackedInt();
            uint maintVersion = reader.ReadPackedInt();
            _ = reader.ReadPackedInt();
            _ = reader.ReadPackedInt();

            classes.Add(new DwgClassInfo
            {
                ClassNumber = classNumber,
                ProxyFlags = proxyFlags,
                AppName = appName,
                CppClassName = cppName,
                DxfName = dxfName,
                WasZombie = wasZombie,
                ItemClassId = itemClassId,
                InstanceCount = instanceCount,
                DwgVersion = dwgVersion,
                MaintVersion = maintVersion,
            });
        }

        return classes;
    }

    private static string ReadUtf16String(BitReaderMsb reader) =>
        reader.ReadUtf16String("AcDb:Classes");

    private static string ReadCodepageString(BitReaderMsb reader, Encoding encoding) =>
        reader.ReadCodepageString(encoding, "AcDb:Classes");
}
