using DwgIO.Internal.Container;
using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

// DIMENSION bodies.
internal static partial class EntityDecoder
{
    /// <summary>DXF class name of the arc length dimension, the only decoded variant without a fixed type code.</summary>
    internal const string ArcDimensionClass = "ARC_DIMENSION";

    /// <summary>Layout of the variant-specific fields; the fixed variants have the value of their type code.</summary>
    internal enum DimensionVariant
    {
        ArcLength = 0,
        Ordinate = 0x14,
        Linear = 0x15,
        Aligned = 0x16,
        Angular3Point = 0x17,
        Angular2Line = 0x18,
        Radius = 0x19,
        Diameter = 0x1A,
    }

    internal static (DwgEntityKind, double[]?, string?) DecodeDimension(
        BitReaderMsb reader,
        RecordStringStream strings,
        DimensionVariant variant,
        int year,
        out DwgDimensionData data)
    {
        if (year >= 2010)
        {
            _ = reader.ReadRawByte(); // class_version
        }

        var extrusion = ReadPackedPoint3d(reader);
        var textMidPoint = ReadRawPoint2d(reader);
        double elevation = reader.ReadPackedDouble();
        byte flags = reader.ReadRawByte();
        string userText = strings.Read(reader, "DIMENSION.userText", year);
        double textRotation = reader.ReadPackedDouble();
        double horizontalDirection = reader.ReadPackedDouble();
        var blockScale = ReadPackedPoint3d(reader);
        double blockRotation = reader.ReadPackedDouble();
        int attachmentPoint = (int)reader.ReadPackedShort();
        int lineSpacingStyle = (int)reader.ReadPackedShort();
        double lineSpacingFactor = reader.ReadPackedDouble();
        double measurement = reader.ReadPackedDouble();

        bool? flipArrow1 = null;
        bool? flipArrow2 = null;
        if (year >= 2007)
        {
            _ = reader.ReadBit(); // unknown
            flipArrow1 = reader.ReadBit();
            flipArrow2 = reader.ReadBit();
        }

        var blockInsertionPoint = ReadRawPoint2d(reader);

        var definitionPoint = default(DwgPoint3D);
        DwgPoint3D? xline1 = null;
        DwgPoint3D? xline2 = null;
        bool? isOrdinateX = null;
        double? extensionLineAngle = null;
        double? rotation = null;
        DwgPoint3D? vertex = null;
        DwgPoint3D? secondLineStart = null;
        DwgPoint2D? dimensionArcPoint = null;
        DwgPoint3D? curvePoint = null;
        double? leaderLength = null;
        bool? isPartialArc = null;
        double? arcStartAngle = null;
        double? arcEndAngle = null;
        bool? hasArcLeader = null;
        DwgPoint3D? arcLeaderPoint1 = null;
        DwgPoint3D? arcLeaderPoint2 = null;
        switch (variant)
        {
            case DimensionVariant.Ordinate:
                definitionPoint = ReadPackedPoint3d(reader);
                xline1 = ReadPackedPoint3d(reader);
                xline2 = ReadPackedPoint3d(reader);
                isOrdinateX = (reader.ReadRawByte() & 1) != 0;
                break;
            case DimensionVariant.Linear:
            case DimensionVariant.Aligned:
                xline1 = ReadPackedPoint3d(reader);
                xline2 = ReadPackedPoint3d(reader);
                definitionPoint = ReadPackedPoint3d(reader);
                extensionLineAngle = reader.ReadPackedDouble();
                if (variant == DimensionVariant.Linear)
                {
                    rotation = reader.ReadPackedDouble();
                }

                break;
            case DimensionVariant.Angular3Point:
                definitionPoint = ReadPackedPoint3d(reader);
                xline1 = ReadPackedPoint3d(reader);
                xline2 = ReadPackedPoint3d(reader);
                vertex = ReadPackedPoint3d(reader);
                break;
            case DimensionVariant.Angular2Line:
                dimensionArcPoint = ReadRawPoint2d(reader);
                xline1 = ReadPackedPoint3d(reader);
                xline2 = ReadPackedPoint3d(reader);
                secondLineStart = ReadPackedPoint3d(reader);
                definitionPoint = ReadPackedPoint3d(reader);
                break;
            case DimensionVariant.Radius:
                definitionPoint = ReadPackedPoint3d(reader);
                curvePoint = ReadPackedPoint3d(reader);
                xline1 = curvePoint;
                leaderLength = reader.ReadPackedDouble();
                break;
            case DimensionVariant.Diameter:
                curvePoint = ReadPackedPoint3d(reader);
                xline1 = curvePoint;
                definitionPoint = ReadPackedPoint3d(reader);
                leaderLength = reader.ReadPackedDouble();
                break;
            case DimensionVariant.ArcLength:
                definitionPoint = ReadPackedPoint3d(reader);
                xline1 = ReadPackedPoint3d(reader);
                xline2 = ReadPackedPoint3d(reader);
                vertex = ReadPackedPoint3d(reader);
                isPartialArc = reader.ReadBit();
                arcStartAngle = reader.ReadPackedDouble();
                arcEndAngle = reader.ReadPackedDouble();
                hasArcLeader = reader.ReadBit();
                arcLeaderPoint1 = ReadPackedPoint3d(reader);
                arcLeaderPoint2 = ReadPackedPoint3d(reader);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(variant), variant, null);
        }

        EnsureWithinBody(reader, strings.BodyEndBit, "Dimension data");
        data = new DwgDimensionData
        {
            UserText = userText,
            ActualMeasurement = measurement,
            TextMidPoint = textMidPoint,
            Elevation = elevation,
            Extrusion = extrusion,
            DefinitionPoint = definitionPoint,
            XLine1Point = xline1,
            XLine2Point = xline2,
            Flags = flags,
            TextRotationRadians = textRotation,
            HorizontalDirectionRadians = horizontalDirection,
            BlockScale = blockScale,
            BlockRotationRadians = blockRotation,
            BlockInsertionPoint = blockInsertionPoint,
            AttachmentPoint = attachmentPoint,
            LineSpacingStyle = lineSpacingStyle,
            LineSpacingFactor = lineSpacingFactor,
            FlipArrow1 = flipArrow1,
            FlipArrow2 = flipArrow2,
            IsOrdinateX = isOrdinateX,
            ExtensionLineAngleRadians = extensionLineAngle,
            RotationRadians = rotation,
            VertexPoint = vertex,
            SecondLineStartPoint = secondLineStart,
            DimensionArcPoint = dimensionArcPoint,
            CurvePoint = curvePoint,
            LeaderLength = leaderLength,
            IsPartialArc = isPartialArc,
            ArcStartAngleRadians = arcStartAngle,
            ArcEndAngleRadians = arcEndAngle,
            HasArcLeader = hasArcLeader,
            ArcLeaderPoint1 = arcLeaderPoint1,
            ArcLeaderPoint2 = arcLeaderPoint2,
        };
        return (DwgEntityKind.Dimension, null, string.IsNullOrEmpty(userText) ? null : userText);
    }

    /// <summary>Reads the dimension style and the block that holds the drawn dimension.</summary>
    private static void ReadDimensionHandles(HandleStreamReader handles, DwgDimensionData dimension,
        ref ulong? blockHeaderHandle)
    {
        dimension.StyleHandle = handles.Read(HandleReferenceKind.HardPointer).TargetOrNull;
        blockHeaderHandle = handles.Read(HandleReferenceKind.HardPointer).TargetOrNull;
    }
}
