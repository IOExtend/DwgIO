using System.Text;
using DwgIO.Internal.Container;
using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

/// <summary>
/// Parses <c>LAYER</c> (<c>0x33</c>) table records from <c>AcDb:AcDbObjects</c> into <see cref="DwgLayerInfo"/>.
/// </summary>
internal static class LayerParser
{
    public const ushort LayerTypeCode = 0x33;

    private static readonly short[] LineWeightTable =
    [
        0, 5, 9, 13, 15, 18, 20, 25, 30, 35, 40, 50, 53, 60, 70, 80, 90, 100,
        106, 120, 140, 158, 200, 211, -3, -3, -3, -3, -3, -3, -2, -3,
    ];

    public static DwgLayerInfo Parse(DwgObjectInfo info, byte[] stream, int year, ushort codepage)
    {
        var reader = new BitReaderMsb(stream[info.BitsStart..(info.BitsStart + info.BitsLength)]);
        ulong handleStreamBits = year >= 2010 ? reader.ReadVarUInt() : 0UL;

        _ = reader.ReadObjectType(year >= 2010);
        _ = reader.ReadHandle();

        EntityDecoder.SkipExtendedData(reader);
        _ = reader.ReadPackedInt(); // reactor count
        _ = reader.ReadBit(); // no extension dictionary
        if (year >= 2013)
        {
            _ = reader.ReadBit(); // has AcDs binary data
        }

        Encoding encoding = MetadataByteCursor.GetEncoding(codepage);
        BitReaderMsb? stringReader = null;
        int stringEndBit = 0;
        if (year >= 2007)
        {
            long totalPayloadBits = info.BitsLength * 8L;
            if (handleStreamBits > (ulong)totalPayloadBits || totalPayloadBits - (long)handleStreamBits < 17)
            {
                throw new DwgException($"LAYER {info.Handle:X}: invalid R2007+ string/handle stream framing.");
            }

            int dataEndBit = (int)(totalPayloadBits - (long)handleStreamBits);
            var tailReader = new BitReaderMsb(stream[info.BitsStart..(info.BitsStart + info.BitsLength)]);
            tailReader.SeekBit(dataEndBit - 1);
            bool hasStrings = tailReader.ReadBit();
            if (hasStrings)
            {
                var lenReader = new BitReaderMsb(stream[info.BitsStart..(info.BitsStart + info.BitsLength)]);
                lenReader.SeekBit(dataEndBit - 17);
                int stringBits = lenReader.ReadRawByte() | (lenReader.ReadRawByte() << 8);
                int stringStart = dataEndBit - 17 - stringBits;
                if (stringStart < reader.PositionBit)
                {
                    throw new DwgException($"LAYER {info.Handle:X}: string stream start {stringStart} overlaps data bits.");
                }

                stringEndBit = dataEndBit - 17;
                stringReader = new BitReaderMsb(stream[info.BitsStart..(info.BitsStart + info.BitsLength)]);
                stringReader.SeekBit(stringStart);
            }
        }

        string name = stringReader is not null
            ? (stringReader.PositionBit < stringEndBit ? stringReader.ReadUtf16String("LAYER") : string.Empty)
            : reader.ReadCodepageString(encoding, "LAYER");

        bool hasNoXrefIndex = reader.ReadBit(); // 64-flag
        if (!hasNoXrefIndex)
        {
            _ = reader.ReadPackedShort(); // xrefindex - 1
        }

        _ = reader.ReadBit(); // xref dependent
        ushort flags = (ushort)reader.ReadPackedShort();
        bool isFrozen = (flags & 0x0001) != 0;
        bool isOff = (flags & 0x0002) != 0;
        bool isFrozenInNewViewports = (flags & 0x0004) != 0;
        bool isLocked = (flags & 0x0008) != 0;
        bool isPlottable = (flags & 0x0010) != 0;
        int lwIndex = (flags & 0x03E0) >> 5;
        short lineWeight = lwIndex < LineWeightTable.Length ? LineWeightTable[lwIndex] : (short)-3;

        short bsIndex = (short)reader.ReadPackedShort();
        int colorIndex = Math.Abs((int)bsIndex);
        if (bsIndex < 0)
        {
            isOff = true;
        }

        uint? trueColorRgb = null;
        if (year >= 2004)
        {
            uint rgbAndMethod = reader.ReadPackedInt();
            byte method = (byte)(rgbAndMethod >> 24);
            switch (method)
            {
                case 0xC0:
                    colorIndex = 256;
                    break;
                case 0xC1:
                    colorIndex = 0;
                    break;
                case 0xC2:
                    trueColorRgb = rgbAndMethod & 0x00FFFFFF;
                    if (colorIndex == 0)
                    {
                        colorIndex = 7;
                    }

                    break;
                case 0xC3:
                    colorIndex = (int)(rgbAndMethod & 0xFF);
                    break;
            }

            byte colorFlags = reader.ReadRawByte();
            if ((colorFlags & 1) != 0)
            {
                _ = stringReader is not null
                    ? (stringReader.PositionBit < stringEndBit ? stringReader.ReadUtf16String("LAYER") : string.Empty)
                    : reader.ReadCodepageString(encoding, "LAYER");
            }

            if ((colorFlags & 2) != 0)
            {
                _ = stringReader is not null
                    ? (stringReader.PositionBit < stringEndBit ? stringReader.ReadUtf16String("LAYER") : string.Empty)
                    : reader.ReadCodepageString(encoding, "LAYER");
            }
        }

        if (colorIndex == 0 && trueColorRgb is null)
        {
            colorIndex = 7;
        }

        return new DwgLayerInfo
        {
            Handle = info.Handle,
            Name = name,
            ColorIndex = colorIndex,
            TrueColorRgb = trueColorRgb,
            IsFrozen = isFrozen,
            IsOff = isOff,
            IsFrozenInNewViewports = isFrozenInNewViewports,
            IsLocked = isLocked,
            IsPlottable = isPlottable,
            LineWeight = lineWeight,
        };
    }
}
