using DwgIO.Internal.Container;
using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

// DIMENSION bodies.
internal static partial class EntityDecoder
{
    internal static (DwgEntityKind, double[]?, string?) DecodeDimension(
        BitReaderMsb reader,
        RecordStringStream strings,
        ushort typeCode,
        int year,
        out DwgDimensionData data)
    {
        if (year >= 2010)
        {
            _ = reader.ReadRawByte(); // class_version
        }

        var extrusion = ReadPackedPoint3d(reader);
        double textMidX = reader.ReadRawDouble();
        double textMidY = reader.ReadRawDouble();
        double elevation = reader.ReadPackedDouble();
        byte flags = reader.ReadRawByte();
        string userText = strings.Read(reader, "DIMENSION.userText", year);
        _ = reader.ReadPackedDouble(); // text_rotation
        _ = reader.ReadPackedDouble(); // horiz_dir
        _ = ReadPackedPoint3d(reader); // ins_scale
        _ = reader.ReadPackedDouble(); // ins_rotation

        double measurement = 0;
        if (year >= 2000)
        {
            _ = reader.ReadPackedShort(); // attachment
            _ = reader.ReadPackedShort(); // lspace_style
            _ = reader.ReadPackedDouble(); // lspace_factor
            measurement = reader.ReadPackedDouble(); // actual_measurement
        }

        if (year >= 2007)
        {
            _ = reader.ReadBit(); // unknown
            _ = reader.ReadBit(); // flip_arrow1
            _ = reader.ReadBit(); // flip_arrow2
        }

        _ = reader.ReadRawDouble();
        _ = reader.ReadRawDouble(); // clone_ins_pt

        var defPt = default(DwgPoint3D);
        DwgPoint3D? xline1 = null;
        DwgPoint3D? xline2 = null;
        switch (typeCode)
        {
            case 0x14: // DIMENSION_ORDINATE
                defPt = ReadPackedPoint3d(reader);
                xline1 = ReadPackedPoint3d(reader);
                xline2 = ReadPackedPoint3d(reader);
                _ = reader.ReadRawByte();
                break;
            case 0x15: // DIMENSION_LINEAR
                xline1 = ReadPackedPoint3d(reader);
                xline2 = ReadPackedPoint3d(reader);
                defPt = ReadPackedPoint3d(reader);
                _ = reader.ReadPackedDouble(); // oblique_angle
                _ = reader.ReadPackedDouble(); // dim_rotation
                break;
            case 0x16: // DIMENSION_ALIGNED
                xline1 = ReadPackedPoint3d(reader);
                xline2 = ReadPackedPoint3d(reader);
                defPt = ReadPackedPoint3d(reader);
                _ = reader.ReadPackedDouble(); // oblique_angle
                break;
            case 0x17: // DIMENSION_ANG3PT
                defPt = ReadPackedPoint3d(reader);
                xline1 = ReadPackedPoint3d(reader);
                xline2 = ReadPackedPoint3d(reader);
                _ = ReadPackedPoint3d(reader); // center_pt
                break;
            case 0x18: // DIMENSION_ANG2LN
                _ = reader.ReadRawDouble();
                _ = reader.ReadRawDouble(); // xline2end
                xline1 = ReadPackedPoint3d(reader);
                xline2 = ReadPackedPoint3d(reader);
                _ = ReadPackedPoint3d(reader); // xline2start
                defPt = ReadPackedPoint3d(reader);
                break;
            case 0x19: // DIMENSION_RADIUS
                defPt = ReadPackedPoint3d(reader);
                xline1 = ReadPackedPoint3d(reader);
                _ = reader.ReadPackedDouble(); // leader_len
                break;
            case 0x1A: // DIMENSION_DIAMETER
                xline1 = ReadPackedPoint3d(reader);
                defPt = ReadPackedPoint3d(reader);
                _ = reader.ReadPackedDouble(); // leader_len
                break;
        }

        data = new DwgDimensionData
        {
            UserText = userText,
            ActualMeasurement = measurement,
            TextMidPoint = new DwgPoint2D(textMidX, textMidY),
            Elevation = elevation,
            Extrusion = extrusion,
            DefinitionPoint = defPt,
            XLine1Point = xline1,
            XLine2Point = xline2,
            Flags = flags,
        };
        return (DwgEntityKind.Dimension, null, string.IsNullOrEmpty(userText) ? null : userText);
    }

    /// <summary>Reads the dimension style and the block that holds the drawn dimension.</summary>
    private static void ReadDimensionHandles(HandleStreamReader handles, DwgDimensionData dimension,
        ref ulong? blockHeaderHandle)
    {
        _ = handles.Read(HandleReferenceKind.HardPointer); // dimstyle handle
        blockHeaderHandle = handles.Read(HandleReferenceKind.HardPointer).TargetOrNull;
    }
}
