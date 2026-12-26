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
    private const int HeaderTailBits = 17;
    private const int MaxPaddingBits = 7;

    internal static ReadOnlySpan<byte> StartSentinel =>
        [0x8D, 0xA1, 0xC4, 0xB8, 0xC4, 0xA9, 0xF8, 0xC5, 0xC0, 0xDC, 0xF4, 0x5F, 0xE7, 0xCF, 0xB6, 0x8A];

    public static IReadOnlyList<DwgClassInfo> Parse(byte[] bytes, int year, ushort codepage) =>
        Parse(bytes, year, codepage, bytes.Length, 0);

    /// <summary>
    /// Parses the class table from <paramref name="bytes"/>, treating only the leading
    /// <paramref name="coveredLength"/> bytes as stored section data. The remainder of the
    /// buffer is zero-filled by the container when stored pages cover less than the declared size.
    /// <paramref name="maintenanceVersion"/> selects the R2010 size word layout; R2010 and R2013
    /// files store a second 32-bit size word only when it is above 3. A list that decodes but
    /// contradicts itself is returned and described to <paramref name="reportDiagnostic"/>.
    /// </summary>
    public static IReadOnlyList<DwgClassInfo> Parse(
        byte[] bytes,
        int year,
        ushort codepage,
        int coveredLength,
        int maintenanceVersion,
        Action<string>? reportDiagnostic = null)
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
        if (payloadOffset + (long)dataSize > coveredLength)
        {
            throw new DwgException(
                $"AcDb:Classes declares {dataSize} bytes at offset {payloadOffset}, exceeding the {coveredLength} stored bytes of the {bytes.Length}-byte section.");
        }

        if (dataSize == 0)
        {
            return [];
        }

        byte[] data = bytes[payloadOffset..(payloadOffset + (int)dataSize)];
        return year switch
        {
            >= 2007 => ParseWithSeparateStrings(data, reportDiagnostic),
            >= 2004 => ParseInlineStrings(data, codepage, reportDiagnostic),
            _ => ParseWithoutCount(data, codepage, reportDiagnostic),
        };
    }

    private static List<DwgClassInfo> ParseWithSeparateStrings(byte[] data, Action<string>? reportDiagnostic)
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
        int count = ReadClassCount(reader);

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

        if (stringReader is null && classes.Count > 0)
        {
            reportDiagnostic?.Invoke(
                $"AcDb:Classes: the list has no string stream; the names of its {classes.Count} classes are unavailable.");
        }

        ReportInconsistencies(classes, reader.RemainingBits, reportDiagnostic);
        return classes;
    }

    private static List<DwgClassInfo> ParseInlineStrings(byte[] data, ushort codepage, Action<string>? reportDiagnostic)
    {
        var reader = new BitReaderMsb(data);
        int count = ReadClassCount(reader);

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

        ReportInconsistencies(classes, reader.RemainingBits, reportDiagnostic);
        return classes;
    }

    /// <summary>Reads the R13-R2000 list: entries without a count or usage fields, up to the end of the data.</summary>
    private static List<DwgClassInfo> ParseWithoutCount(byte[] data, ushort codepage, Action<string>? reportDiagnostic)
    {
        var reader = new BitReaderMsb(data);
        Encoding encoding = MetadataByteCursor.GetEncoding(codepage);
        var classes = new List<DwgClassInfo>();
        while (reader.RemainingBits > MaxPaddingBits)
        {
            classes.Add(new DwgClassInfo
            {
                ClassNumber = (ushort)reader.ReadPackedShort(),
                ProxyFlags = (ushort)reader.ReadPackedShort(),
                AppName = ReadCodepageString(reader, encoding),
                CppClassName = ReadCodepageString(reader, encoding),
                DxfName = ReadCodepageString(reader, encoding),
                WasZombie = reader.ReadBit(),
                ItemClassId = (ushort)reader.ReadPackedShort(),
            });
        }

        ReportInconsistencies(classes, reader.RemainingBits, reportDiagnostic);
        return classes;
    }

    /// <summary>Reads the maximum class number and the R2004+ header fields after it, and returns the entry
    /// count. The number is a packed short, which bounds the count and the list allocation.</summary>
    private static int ReadClassCount(BitReaderMsb reader)
    {
        int maxClassNumber = (int)reader.ReadPackedShort();
        // Class numbers start at 500, so 499 (or an unset 0) declares an empty list.
        bool empty = maxClassNumber is 0 or FirstClassNumber - 1;
        if (!empty && maxClassNumber < FirstClassNumber)
        {
            throw new DwgException(
                $"AcDb:Classes declares maximum class number {maxClassNumber}, below the first class number {FirstClassNumber}.");
        }

        // Two bytes and one bit follow; an empty list may stop before them.
        if (!empty || reader.RemainingBits >= HeaderTailBits)
        {
            reader.ReadRawByte();
            reader.ReadRawByte();
            reader.ReadBit();
        }

        return empty ? 0 : maxClassNumber - FirstClassNumber + 1;
    }

    private static void ReportInconsistencies(
        List<DwgClassInfo> classes, int unreadBits, Action<string>? reportDiagnostic)
    {
        if (reportDiagnostic is null)
        {
            return;
        }

        int last = FirstClassNumber + classes.Count - 1;
        var seen = new HashSet<ushort>();
        int invalid = classes.Count(c => c.ClassNumber < FirstClassNumber || c.ClassNumber > last || !seen.Add(c.ClassNumber));
        if (invalid > 0)
        {
            reportDiagnostic(
                $"AcDb:Classes: {invalid} of {classes.Count} class entries repeat a class number or fall outside {FirstClassNumber}-{last}; " +
                "the first entry with a number names its objects.");
        }

        if (unreadBits > MaxPaddingBits)
        {
            reportDiagnostic(
                $"AcDb:Classes: {unreadBits} bits of data follow the last entry (declared count {classes.Count}); " +
                "the maximum class number may be understated.");
        }
    }

    private static string ReadUtf16String(BitReaderMsb reader) =>
        reader.ReadUtf16String("AcDb:Classes");

    private static string ReadCodepageString(BitReaderMsb reader, Encoding encoding) =>
        reader.ReadCodepageString(encoding, "AcDb:Classes");
}
