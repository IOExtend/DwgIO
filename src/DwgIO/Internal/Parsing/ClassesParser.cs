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

    public static IReadOnlyList<DwgClassInfo> Parse(byte[] bytes, int year, ushort codepage)
    {
        if (bytes.Length < 20)
        {
            throw new DwgException($"AcDb:Classes is too short ({bytes.Length} bytes).");
        }

        if (!bytes.AsSpan(0, 16).SequenceEqual(StartSentinel))
        {
            throw new DwgException("AcDb:Classes is missing the expected start sentinel.");
        }

        uint dataSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(16, 4));
        int payloadOffset = year >= 2010 && bytes.Length >= 24 ? 24 : 20;
        if (dataSize == 0)
        {
            return [];
        }

        if (payloadOffset + (long)dataSize > bytes.Length)
        {
            throw new DwgException($"AcDb:Classes declares {dataSize} bytes at offset {payloadOffset}, exceeding section length {bytes.Length}.");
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

        var tailReader = new BitReaderMsb(data);
        tailReader.SeekBit((int)totalSizeInBits - 1);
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
            int stringBits = lenReader.ReadRawByte() | (lenReader.ReadRawByte() << 8);
            int stringStart = (int)totalSizeInBits - 17 - stringBits;
            if (stringStart < 32)
            {
                throw new DwgException($"AcDb:Classes string stream start {stringStart} overlaps the header.");
            }

            stringReader = new BitReaderMsb(data);
            stringReader.SeekBit(stringStart);
        }

        var reader = new BitReaderMsb(data);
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

    private static string ReadUtf16String(BitReaderMsb reader)
    {
        int charCount = (int)reader.ReadPackedShort();
        if (charCount == 0)
        {
            return string.Empty;
        }

        int byteCount = charCount * 2;
        if (byteCount * 8L > reader.RemainingBits)
        {
            throw new DwgException($"AcDb:Classes UTF-16 string of {charCount} chars exceeds remaining bits.");
        }

        var bytes = new byte[byteCount];
        for (int i = 0; i < byteCount; i++)
        {
            bytes[i] = reader.ReadRawByte();
        }

        return Encoding.Unicode.GetString(bytes).TrimEnd('\0');
    }

    private static string ReadCodepageString(BitReaderMsb reader, Encoding encoding)
    {
        int byteCount = (int)reader.ReadPackedShort();
        if (byteCount == 0)
        {
            return string.Empty;
        }

        if (byteCount * 8L > reader.RemainingBits)
        {
            throw new DwgException($"AcDb:Classes string of {byteCount} bytes exceeds remaining bits.");
        }

        var bytes = new byte[byteCount];
        for (int i = 0; i < byteCount; i++)
        {
            bytes[i] = reader.ReadRawByte();
        }

        return encoding.GetString(bytes).TrimEnd('\0');
    }
}
