using System.Buffers.Binary;
using System.Text;
using DwgIO.Internal.Container;
using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

/// <summary>
/// Parses the <c>AcDb:Header</c> section into <see cref="DwgHeaderVariables"/>.
/// </summary>
internal static class HeaderParser
{
    private const int FlagCeLWeightMask = 0x001F;
    private const short DefaultCeLWeightRaw = 31;

    private static ReadOnlySpan<byte> StartSentinel =>
        [0xCF, 0x7B, 0x1F, 0x23, 0xFD, 0xDE, 0x38, 0xA9, 0x5F, 0x7C, 0x68, 0xB8, 0x4E, 0x6D, 0x33, 0x5F];

    public static DwgHeaderVariables Parse(byte[] bytes, int year, ushort codepage, int? templateMeasurement = null)
    {
        if (bytes.Length < 20)
        {
            throw new DwgException($"AcDb:Header is too short ({bytes.Length} bytes).");
        }

        if (!bytes.AsSpan(0, 16).SequenceEqual(StartSentinel))
        {
            throw new DwgException("AcDb:Header is missing the expected start sentinel.");
        }

        uint dataSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(16, 4));
        int payloadOffset = year >= 2010 && bytes.Length >= 24 ? 24 : 20;
        if (dataSize == 0)
        {
            throw new DwgException("AcDb:Header payload is empty.");
        }

        if (payloadOffset + (long)dataSize > bytes.Length)
        {
            throw new DwgException(
                $"AcDb:Header declares {dataSize} bytes at offset {payloadOffset}, exceeding section length {bytes.Length}.");
        }

        byte[] data = bytes[payloadOffset..(payloadOffset + (int)dataSize)];
        BitReaderMsb reader;
        BitReaderMsb? stringReader = null;
        int stringEndBit = 0;

        if (year >= 2007)
        {
            if (data.Length < 8)
            {
                throw new DwgException("AcDb:Header payload is too short for R2007+ framing.");
            }

            uint totalSizeInBits = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(0, 4));
            long maxBits = (long)data.Length * 8;
            if (totalSizeInBits < 33 || totalSizeInBits > maxBits)
            {
                throw new DwgException($"AcDb:Header bit size {totalSizeInBits} is outside the {maxBits}-bit payload.");
            }

            var tailReader = new BitReaderMsb(data);
            tailReader.SeekBit((int)totalSizeInBits - 1);
            bool hasStrings = tailReader.ReadBit();
            if (hasStrings)
            {
                if (totalSizeInBits < 32 + 17)
                {
                    throw new DwgException("AcDb:Header string stream header is truncated.");
                }

                var lenReader = new BitReaderMsb(data);
                lenReader.SeekBit((int)totalSizeInBits - 17);
                int stringBits = lenReader.ReadRawByte() | (lenReader.ReadRawByte() << 8);
                int stringStart = (int)totalSizeInBits - 17 - stringBits;
                if (stringStart < 32)
                {
                    throw new DwgException($"AcDb:Header string stream start {stringStart} overlaps the header.");
                }

                stringEndBit = (int)totalSizeInBits - 17;
                stringReader = new BitReaderMsb(data);
                stringReader.SeekBit(stringStart);
            }

            reader = new BitReaderMsb(data);
            reader.SeekBit(32);
            if (year >= 2013)
            {
                _ = reader.ReadPackedLong(); // REQUIREDVERSIONS
            }
        }
        else
        {
            reader = new BitReaderMsb(data);
        }

        Encoding encoding = MetadataByteCursor.GetEncoding(codepage);

        // Preamble: 4 packed doubles, 3 packed ints, and 4 string slots (0..3).
        for (int i = 0; i < 4; i++)
        {
            _ = reader.ReadPackedDouble();
        }

        for (int i = 0; i < 3; i++)
        {
            _ = reader.ReadPackedInt();
        }

        for (int i = 0; i < 4; i++)
        {
            _ = ReadString(reader, stringReader, encoding, stringEndBit);
        }

        // 19 single-bit toggles (DIMASO .. DISPSILH).
        for (int i = 0; i < 19; i++)
        {
            _ = reader.ReadBit();
        }

        _ = reader.ReadPackedShort(); // PROXYGRAPHICS
        _ = reader.ReadPackedShort(); // TREEDEPTH
        short lUnits = (short)reader.ReadPackedShort();
        short lUprec = (short)reader.ReadPackedShort();
        short aUnits = (short)reader.ReadPackedShort();
        short aUprec = (short)reader.ReadPackedShort();
        _ = reader.ReadPackedShort(); // ATTMODE
        short pdMode = (short)reader.ReadPackedShort();

        for (int i = 0; i < 3; i++)
        {
            _ = reader.ReadPackedInt();
        }

        for (int i = 0; i < 5; i++)
        {
            _ = reader.ReadPackedShort(); // USERI1..5
        }

        // SPLINESEGS, SURFU, SURFV, SURFTYPE, SURFTAB1, SURFTAB2, SPLINETYPE,
        // SHADEDGE, SHADEDIF, UNITMODE, MAXACTVP, ISOLINES, CMLJUST, TEXTQLTY.
        for (int i = 0; i < 14; i++)
        {
            _ = reader.ReadPackedShort();
        }

        double ltScale = reader.ReadPackedDouble();
        double textSize = reader.ReadPackedDouble();
        _ = reader.ReadPackedDouble(); // TRACEWID
        _ = reader.ReadPackedDouble(); // SKETCHINC
        _ = reader.ReadPackedDouble(); // FILLETRAD
        _ = reader.ReadPackedDouble(); // THICKNESS
        _ = reader.ReadPackedDouble(); // ANGBASE
        double pdSize = reader.ReadPackedDouble();
        _ = reader.ReadPackedDouble(); // PLINEWID

        for (int i = 0; i < 5; i++)
        {
            _ = reader.ReadPackedDouble(); // USERR1..5
        }

        for (int i = 0; i < 4; i++)
        {
            _ = reader.ReadPackedDouble(); // CHAMFERA..D
        }

        _ = reader.ReadPackedDouble(); // FACETRES
        _ = reader.ReadPackedDouble(); // CMLSCALE
        double ceLtScale = reader.ReadPackedDouble();

        string menuName = ReadString(reader, stringReader, encoding, stringEndBit);

        uint tdCreateDay = reader.ReadPackedInt();
        uint tdCreateMs = reader.ReadPackedInt();
        uint tdUpdateDay = reader.ReadPackedInt();
        uint tdUpdateMs = reader.ReadPackedInt();

        for (int i = 0; i < 3; i++)
        {
            _ = reader.ReadPackedInt();
        }

        // TDINDWG and TDUSRTIMER.
        for (int i = 0; i < 4; i++)
        {
            _ = reader.ReadPackedInt();
        }

        short ceColorIndex = ReadCmcColorIndex(reader, stringReader, encoding, year, stringEndBit);
        ulong handseed = reader.ReadHandle().Value;

        // DWG R2000+ header streams include a trailing packed short after HANDSEED/INSBASE before EXTMIN;
        // skipping it after EXTMAX only worked when ExtMax.Z was 0 (2 bits).
        var insBase = ReadPoint3D(reader);
        _ = reader.ReadPackedShort();
        var extMin = ReadPoint3D(reader);
        var extMax = ReadPoint3D(reader);

        var limMin = new DwgPoint2D(reader.ReadRawDouble(), reader.ReadRawDouble());
        var limMax = new DwgPoint2D(reader.ReadRawDouble(), reader.ReadRawDouble());
        _ = reader.ReadPackedDouble(); // ELEVATION

        // UCSORG, UCSXDIR, UCSYDIR, UCSORTHOVIEW, and 6 ortho origins.
        SkipUcsBlock(reader);

        // PINSBASE, PEXTMIN, PEXTMAX.
        for (int i = 0; i < 3; i++)
        {
            _ = ReadPoint3D(reader);
        }

        // PLIMMIN, PLIMMAX (4 raw doubles).
        for (int i = 0; i < 4; i++)
        {
            _ = reader.ReadRawDouble();
        }

        _ = reader.ReadPackedDouble(); // PELEVATION
        SkipUcsBlock(reader);

        double dimScale = reader.ReadPackedDouble();
        for (int i = 0; i < 8; i++)
        {
            _ = reader.ReadPackedDouble(); // DIMASZ .. DIMTM
        }

        if (year >= 2007)
        {
            _ = reader.ReadPackedDouble(); // DIMFXL
            _ = reader.ReadPackedDouble(); // DIMJOGANG
            _ = reader.ReadPackedShort(); // DIMTFILL
            _ = ReadCmcColorIndex(reader, stringReader, encoding, year, stringEndBit); // DIMTFILLCLR
        }

        for (int i = 0; i < 6; i++)
        {
            _ = reader.ReadBit(); // DIMTOL .. DIMSE2
        }

        for (int i = 0; i < 3; i++)
        {
            _ = reader.ReadPackedShort(); // DIMTAD, DIMZIN, DIMAZIN
        }

        if (year >= 2007)
        {
            _ = reader.ReadPackedShort(); // DIMARCSYM
        }

        for (int i = 0; i < 9; i++)
        {
            _ = reader.ReadPackedDouble(); // DIMTXT .. DIMALTRND
        }

        _ = reader.ReadBit(); // DIMALT
        _ = reader.ReadPackedShort(); // DIMALTD
        for (int i = 0; i < 4; i++)
        {
            _ = reader.ReadBit(); // DIMTOFL, DIMSAH, DIMTIX, DIMSOXD
        }

        for (int i = 0; i < 3; i++)
        {
            _ = ReadCmcColorIndex(reader, stringReader, encoding, year, stringEndBit); // DIMCLRD, DIMCLRE, DIMCLRT
        }

        for (int i = 0; i < 11; i++)
        {
            _ = reader.ReadPackedShort(); // DIMADEC .. DIMJUST
        }

        _ = reader.ReadBit(); // DIMSD1
        _ = reader.ReadBit(); // DIMSD2
        for (int i = 0; i < 4; i++)
        {
            _ = reader.ReadPackedShort(); // DIMTOLJ .. DIMALTTZ
        }

        _ = reader.ReadBit(); // DIMUPT
        _ = reader.ReadPackedShort(); // DIMATFIT
        if (year >= 2007)
        {
            _ = reader.ReadBit(); // DIMFXLON
        }

        if (year >= 2010)
        {
            _ = reader.ReadBit(); // DIMTXTDIRECTION
            _ = reader.ReadPackedDouble(); // DIMMZF
            _ = reader.ReadPackedDouble(); // DIMALTMZF
        }

        _ = reader.ReadPackedShort(); // DIMLWD
        _ = reader.ReadPackedShort(); // DIMLWE

        _ = reader.ReadPackedShort();
        _ = reader.ReadPackedInt();

        uint flags = reader.ReadPackedInt();
        short ceLWeight = DecodeLineWeight((int)(flags & FlagCeLWeightMask));
        var insUnits = (DwgInsUnits)reader.ReadPackedShort();

        (string fingerprintGuid, string versionGuid) = year >= 2007
            ? ReadTrailingGuids(stringReader, stringEndBit)
            : ReadInlineGuids(reader, encoding);

        return new DwgHeaderVariables
        {
            InsUnits = insUnits,
            Measurement = templateMeasurement,
            InsBase = insBase,
            ExtMin = extMin,
            ExtMax = extMax,
            LimMin = limMin,
            LimMax = limMax,
            LUnits = lUnits,
            LUprec = lUprec,
            AUnits = aUnits,
            AUprec = aUprec,
            PdMode = pdMode,
            PdSize = pdSize,
            LtScale = ltScale,
            TextSize = textSize,
            CeLtScale = ceLtScale,
            DimScale = dimScale,
            CeColorIndex = ceColorIndex,
            CeLWeight = ceLWeight,
            CreatedUtc = ToUtc(tdCreateDay, tdCreateMs),
            ModifiedUtc = ToUtc(tdUpdateDay, tdUpdateMs),
            Handseed = handseed,
            MenuName = menuName,
            FingerprintGuid = fingerprintGuid,
            VersionGuid = versionGuid,
        };
    }

    private static DwgPoint3D ReadPoint3D(BitReaderMsb reader) =>
        new(reader.ReadPackedDouble(), reader.ReadPackedDouble(), reader.ReadPackedDouble());

    private static void SkipUcsBlock(BitReaderMsb reader)
    {
        for (int i = 0; i < 3; i++)
        {
            _ = ReadPoint3D(reader); // ORG, XDIR, YDIR
        }

        _ = reader.ReadPackedShort(); // ORTHOVIEW
        for (int i = 0; i < 6; i++)
        {
            _ = ReadPoint3D(reader); // TOP, BOTTOM, LEFT, RIGHT, FRONT, BACK
        }
    }

    private static short ReadCmcColorIndex(
        BitReaderMsb reader,
        BitReaderMsb? stringReader,
        Encoding encoding,
        int year,
        int stringEndBit)
    {
        short index = (short)reader.ReadPackedShort();
        if (year >= 2004)
        {
            _ = reader.ReadPackedInt();
            byte flag = reader.ReadRawByte();
            if ((flag & 1) != 0)
            {
                _ = ReadString(reader, stringReader, encoding, stringEndBit);
            }

            if ((flag & 2) != 0)
            {
                _ = ReadString(reader, stringReader, encoding, stringEndBit);
            }
        }

        return index;
    }

    private static string ReadString(BitReaderMsb reader, BitReaderMsb? stringReader, Encoding encoding, int stringEndBit)
    {
        if (stringReader is null)
        {
            return reader.ReadCodepageString(encoding, "AcDb:Header");
        }

        int currentBit = stringReader.PositionBit;
        if (currentBit >= stringEndBit)
        {
            return string.Empty;
        }

        return stringReader.ReadUtf16String("AcDb:Header");
    }

    private static (string Fingerprint, string Version) ReadTrailingGuids(BitReaderMsb? stringReader, int stringEndBit)
    {
        if (stringReader is null)
        {
            return (string.Empty, string.Empty);
        }

        var remaining = new List<string>();
        while (stringReader.PositionBit < stringEndBit && remaining.Count < 32)
        {
            remaining.Add(stringReader.ReadUtf16String("AcDb:Header"));
        }

        if (remaining.Count >= 8 &&
            Guid.TryParse(remaining[6], out _) &&
            Guid.TryParse(remaining[7], out _))
        {
            return (remaining[6], remaining[7]);
        }

        // Fallback across R2007/R2010+ variations where intermediate empty string slots differ.
        var guids = new List<string>(2);
        foreach (string candidate in remaining)
        {
            if (candidate.Length >= 32 && Guid.TryParse(candidate, out _))
            {
                guids.Add(candidate);
                if (guids.Count == 2)
                {
                    break;
                }
            }
        }

        return (guids.Count > 0 ? guids[0] : string.Empty, guids.Count > 1 ? guids[1] : string.Empty);
    }

    private static (string Fingerprint, string Version) ReadInlineGuids(BitReaderMsb reader, Encoding encoding)
    {
        // In R2004 inline mode, HYPERLINKBASE / STYLESHEET / FINGERPRINTGUID / VERSIONGUID follow INSUNITS.
        string first = string.Empty;
        string second = string.Empty;
        for (int i = 0; i < 4 && reader.RemainingBits >= 2; i++)
        {
            string value = reader.ReadCodepageString(encoding, "AcDb:Header");
            if (value.Length >= 32 && Guid.TryParse(value, out _))
            {
                if (first.Length == 0)
                {
                    first = value;
                }
                else
                {
                    second = value;
                    break;
                }
            }
        }

        return (first, second);
    }

    private static short DecodeLineWeight(int encoded) => encoded switch
    {
        29 => -3, // DEFAULT
        30 => -2, // BYBLOCK
        DefaultCeLWeightRaw => -1, // BYLAYER
        _ => (short)encoded,
    };

    private static DateTime? ToUtc(uint julianDay, uint milliseconds) =>
        SummaryInfoParser.ToDateTimeUtc(julianDay, milliseconds) is long ticks
            ? new DateTime(ticks, DateTimeKind.Utc)
            : null;
}
