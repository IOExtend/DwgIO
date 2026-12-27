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

    // The explicit lineweight codes are shared between layer and entity records.
    internal static short? DecodeEntityLineWeight(byte index) => index switch
    {
        < 24 => LineWeightTable[index],
        29 => -1, // BYLAYER
        30 => -2, // BYBLOCK
        31 => -3, // DEFAULT
        _ => null,
    };

    // report receives the problems found in the layer's references, prefixed with the layer's handle.
    public static DwgLayerInfo Parse(DwgObjectInfo info, byte[] stream, int year, ushort codepage, Action<string>? report = null)
    {
        var record = ObjectRecord.Open(info, stream, year, codepage);
        var reader = record.Data;
        string name = record.ReadString();
        bool isXrefDependent = ObjectRecordPreamble.ReadTableEntryXrefFields(reader, year);
        // Before R2000 these four flags are individual bits. Actual legacy
        // drawings store the second bit set for an OFF layer, as in the later
        // packed flags; a negative colour index also indicates OFF.
        ushort flags = year < 2000
            ? (ushort)((reader.ReadBit() ? 1 : 0) | (reader.ReadBit() ? 2 : 0) |
                (reader.ReadBit() ? 4 : 0) | (reader.ReadBit() ? 8 : 0))
            : (ushort)reader.ReadPackedShort();
        bool isFrozen = (flags & 0x0001) != 0;
        bool isOff = (flags & 0x0002) != 0;
        bool isFrozenInNewViewports = (flags & 0x0004) != 0;
        bool isLocked = (flags & 0x0008) != 0;
        bool isPlottable = year < 2000 || (flags & 0x0010) != 0;
        int lwIndex = (flags & 0x03E0) >> 5;
        short lineWeight = year >= 2000 && lwIndex < LineWeightTable.Length ? LineWeightTable[lwIndex] : (short)-3;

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
                _ = record.ReadString();
            }

            if ((colorFlags & 2) != 0)
            {
                _ = record.ReadString();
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
            StreamOffset = info.StreamOffset,
            IsXrefDependent = isXrefDependent,
            References = LayerReferences.Read(record.Handles, year,
                report is null ? null : message => report($"layer {info.Handle:X} @{info.StreamOffset}: {message}")),
        };
    }
}
