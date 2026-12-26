using DwgIO.Internal.Container;
using DwgIO.Model;

namespace DwgIO.Internal.Parsing;

// LEADER and MULTILEADER bodies.
internal static partial class EntityDecoder
{
    private const string MultiLeaderClass = "MULTILEADER";

    // Smallest encodings: a packed number takes 2 bits, a point three of them.
    private const int MinPointBits = 3 * 2;
    private const int MinBreakBits = 2 * MinPointBits;
    private const int MinSegmentBreaksBits = 2 * 2;
    private const int MinLeaderLineBits = 3 * 2;
    private const int MinLeaderRootBits = 2 + 2 * MinPointBits + 4 * 2;
    private const int MinBlockLabelBits = 2 * 2;

    /// <summary>
    /// Decodes a LEADER. Its path is required. The fields after it are left out, with a message to
    /// <paramref name="report"/>, when they do not end exactly at the end of the record body.
    /// </summary>
    internal static (DwgEntityKind, double[]) DecodeLeader(
        BitReaderMsb reader, RecordStringStream strings, int year, Action<string>? report, out DwgLeaderData data)
    {
        _ = reader.ReadBit(); // unknown, always 0
        int annotationType = (int)reader.ReadPackedShort();
        int pathType = (int)reader.ReadPackedShort();
        var points = ReadPoints(reader, "LEADER vertex", strings.BodyEndBit);
        EnsureWithinBody(reader, strings.BodyEndBit, "LEADER path");

        try
        {
            data = ReadLeaderWithTail(reader, year, annotationType, pathType, points);
            EnsureBodyEnd(reader, strings.BodyEndBit, "LEADER");
        }
        catch (DwgException ex)
        {
            report?.Invoke($"LEADER fields after the path were not read: {ex.Message}");
            data = new DwgLeaderData { AnnotationType = annotationType, PathType = pathType, Points = points };
        }

        var geometry = new double[1 + points.Length * 3];
        geometry[0] = pathType;
        for (int i = 0; i < points.Length; i++)
        {
            geometry[1 + i * 3] = points[i].X;
            geometry[2 + i * 3] = points[i].Y;
            geometry[3 + i * 3] = points[i].Z;
        }

        return (DwgEntityKind.Leader, geometry);
    }

    private static DwgLeaderData ReadLeaderWithTail(
        BitReaderMsb reader, int year, int annotationType, int pathType, DwgPoint3D[] points)
    {
        var origin = ReadPackedPoint3d(reader);
        var extrusion = ReadPackedPoint3d(reader);
        var xDirection = ReadPackedPoint3d(reader);
        var blockOffset = ReadPackedPoint3d(reader);
        var annotationOffset = ReadPackedPoint3d(reader);

        // ODA 20.4.47 lists the box size for every release, but records saved by AutoCAD lack it since R2010.
        double? boxHeight = year < 2010 ? reader.ReadPackedDouble() : null;
        double? boxWidth = year < 2010 ? reader.ReadPackedDouble() : null;
        bool hookLineOnXDirection = reader.ReadBit();
        bool hasArrowhead = reader.ReadBit();
        _ = reader.ReadPackedShort(); // unknown
        _ = reader.ReadBit(); // unknown
        _ = reader.ReadBit(); // unknown
        return new DwgLeaderData
        {
            AnnotationType = annotationType,
            PathType = pathType,
            Points = points,
            Origin = origin,
            Extrusion = extrusion,
            XDirection = xDirection,
            BlockOffset = blockOffset,
            AnnotationOffset = annotationOffset,
            TextBoxHeight = boxHeight,
            TextBoxWidth = boxWidth,
            IsHookLineOnXDirection = hookLineOnXDirection,
            HasArrowhead = hasArrowhead,
        };
    }

    /// <summary>Reads the annotation and the dimension style of a LEADER.</summary>
    private static void ReadLeaderHandles(HandleStreamReader handles, DwgLeaderData leader, Action<string>? report)
    {
        var target = LeaderTargets(handles, report);
        leader.AnnotationHandle = target(HandleReferenceKind.HardPointer);
        leader.StyleHandle = target(HandleReferenceKind.HardPointer);
    }

    /// <summary>
    /// Returns a function that reads the next reference of a leader. An invalid reference has no target, so it is
    /// reported, once per leader, to keep it apart from a stored null.
    /// </summary>
    private static Func<HandleReferenceKind, ulong?> LeaderTargets(HandleStreamReader handles, Action<string>? report)
    {
        bool reported = false;
        return kind =>
        {
            var reference = handles.Read(kind);
            if (reference.IsInvalid && !reported)
            {
                reported = true;
                report?.Invoke("The leader has an invalid object reference, which was left out.");
            }

            return reference.TargetOrNull;
        };
    }

    /// <summary>
    /// Decodes a MULTILEADER (ODA 20.4.48 with the embedded context of 20.4.86). The record has no field tags, so
    /// one that does not end exactly at the end of its body was misread and is rejected as a whole.
    /// </summary>
    internal static (DwgEntityKind, double[]?, string?) DecodeMultiLeader(
        BitReaderMsb reader, RecordStringStream strings, int year, out DwgMultiLeaderData data)
    {
        if (year >= 2010)
        {
            _ = reader.ReadPackedShort(); // version
        }

        // The embedded context starts with the root count: no class version or annotation scale reference precedes it.
        int bodyEndBit = strings.BodyEndBit;
        var roots = new DwgMultiLeaderRoot[ReadCount(
            reader, "MULTILEADER root", MinLeaderRootBits, MaxPolylineVertices, bodyEndBit)];
        for (int i = 0; i < roots.Length; i++)
        {
            roots[i] = ReadLeaderRoot(reader, strings, year);
        }

        double contextScale = reader.ReadPackedDouble();
        var contentBasePoint = ReadPackedPoint3d(reader);
        double textHeight = reader.ReadPackedDouble();
        double contextArrowheadSize = reader.ReadPackedDouble();
        double landingGap = reader.ReadPackedDouble();
        int contextLeftAttachment = (int)reader.ReadPackedShort();
        int contextRightAttachment = (int)reader.ReadPackedShort();
        int contextTextAlignment = (int)reader.ReadPackedShort();
        int contextBlockConnectionType = (int)reader.ReadPackedShort();
        DwgMultiLeaderText? text = null;
        DwgMultiLeaderBlock? block = null;
        if (reader.ReadBit())
        {
            text = ReadMultiLeaderText(reader, strings, year);
        }
        else if (reader.ReadBit())
        {
            block = ReadMultiLeaderBlock(reader, strings, year);
        }

        // Object initializers run in written order, which is the stored order from here on.
        data = new DwgMultiLeaderData
        {
            Roots = roots,
            ContextScale = contextScale,
            ContentBasePoint = contentBasePoint,
            TextHeight = textHeight,
            ContextArrowheadSize = contextArrowheadSize,
            LandingGap = landingGap,
            ContextLeftAttachment = contextLeftAttachment,
            ContextRightAttachment = contextRightAttachment,
            ContextTextAlignment = contextTextAlignment,
            ContextBlockConnectionType = contextBlockConnectionType,
            Text = text,
            Block = block,
            BasePoint = ReadPackedPoint3d(reader),
            BaseDirection = ReadPackedPoint3d(reader),
            BaseVertical = ReadPackedPoint3d(reader),
            IsNormalReversed = reader.ReadBit(),
            ContextTopAttachment = year >= 2010 ? (int)reader.ReadPackedShort() : null,
            ContextBottomAttachment = year >= 2010 ? (int)reader.ReadPackedShort() : null,

            // The entity's own fields.
            OverrideFlags = reader.ReadPackedInt(),
            LeaderType = (int)reader.ReadPackedShort(),
            LineColor = ReadCmc(reader, strings, year),
            LineWeight = (int)reader.ReadPackedInt(),
            HasLanding = reader.ReadBit(),
            HasDogleg = reader.ReadBit(),
            LandingDistance = reader.ReadPackedDouble(),
            ArrowheadSize = reader.ReadPackedDouble(),
            ContentType = (int)reader.ReadPackedShort(),
            LeftAttachment = (int)reader.ReadPackedShort(),
            RightAttachment = (int)reader.ReadPackedShort(),
            TextAngleType = (int)reader.ReadPackedShort(),
            TextAlignmentType = (int)reader.ReadPackedShort(),
            TextColor = ReadCmc(reader, strings, year),
            HasTextFrame = reader.ReadBit(),
            BlockColor = ReadCmc(reader, strings, year),
            BlockScale = ReadPackedPoint3d(reader),
            BlockRotationRadians = reader.ReadPackedDouble(),
            BlockConnectionType = (int)reader.ReadPackedShort(),
            IsAnnotative = reader.ReadBit(),
            Arrowheads = year < 2010 ? ReadArrowheads(reader, bodyEndBit) : null,
            BlockLabels = ReadBlockLabels(reader, strings, year),
            IsTextDirectionNegative = reader.ReadBit(),
            TextEditorAlignment = (int)reader.ReadPackedShort(),
            TextAttachmentPoint = (int)reader.ReadPackedShort(),
            Scale = reader.ReadPackedDouble(),
            AttachmentDirection = year >= 2010 ? (int)reader.ReadPackedShort() : null,
            TopAttachment = year >= 2010 ? (int)reader.ReadPackedShort() : null,
            BottomAttachment = year >= 2010 ? (int)reader.ReadPackedShort() : null,
            IsExtendedToText = year >= 2013 ? reader.ReadBit() : null,
        };
        EnsureBodyEnd(reader, bodyEndBit, "MULTILEADER");
        return (DwgEntityKind.MultiLeader, null, text?.Label);
    }

    private static DwgMultiLeaderRoot ReadLeaderRoot(BitReaderMsb reader, RecordStringStream strings, int year)
    {
        bool isContentValid = reader.ReadBit();
        _ = reader.ReadBit(); // unknown
        return new DwgMultiLeaderRoot
        {
            IsContentValid = isContentValid,
            ConnectionPoint = ReadPackedPoint3d(reader),
            Direction = ReadPackedPoint3d(reader),
            Breaks = ReadBreaks(reader, "MULTILEADER landing break", strings.BodyEndBit),
            LeaderIndex = (int)reader.ReadPackedInt(),
            LandingDistance = reader.ReadPackedDouble(),
            Lines = ReadLeaderLines(reader, strings, year),
            AttachmentDirection = year >= 2010 ? (int)reader.ReadPackedShort() : null,
        };
    }

    private static DwgMultiLeaderLine[] ReadLeaderLines(BitReaderMsb reader, RecordStringStream strings, int year)
    {
        var lines = new DwgMultiLeaderLine[ReadCount(
            reader, "MULTILEADER line", MinLeaderLineBits, MaxPolylineVertices, strings.BodyEndBit)];
        for (int i = 0; i < lines.Length; i++)
        {
            lines[i] = new DwgMultiLeaderLine
            {
                Points = ReadPoints(reader, "MULTILEADER point", strings.BodyEndBit),
                Breaks = ReadSegmentBreaks(reader, strings.BodyEndBit),
                LineIndex = (int)reader.ReadPackedInt(),
                LeaderType = year >= 2010 ? (int)reader.ReadPackedShort() : null,
                Color = year >= 2010 ? ReadCmc(reader, strings, year) : null,
                LineWeight = year >= 2010 ? (int)reader.ReadPackedInt() : null,
                ArrowheadSize = year >= 2010 ? reader.ReadPackedDouble() : null,
                OverrideFlags = year >= 2010 ? reader.ReadPackedInt() : null,
            };
        }

        return lines;
    }

    private static DwgMultiLeaderSegmentBreaks[] ReadSegmentBreaks(BitReaderMsb reader, int bodyEndBit)
    {
        var segments = new DwgMultiLeaderSegmentBreaks[ReadCount(
            reader, "MULTILEADER broken segment", MinSegmentBreaksBits, MaxPolylineVertices, bodyEndBit)];
        for (int i = 0; i < segments.Length; i++)
        {
            int segmentIndex = (int)reader.ReadPackedInt();
            segments[i] = new(segmentIndex, ReadBreaks(reader, "MULTILEADER line break", bodyEndBit));
        }

        return segments;
    }

    private static DwgMultiLeaderText ReadMultiLeaderText(BitReaderMsb reader, RecordStringStream strings, int year)
    {
        var text = new DwgMultiLeaderText
        {
            Label = strings.Read(reader, "MULTILEADER.label", year),
            Normal = ReadPackedPoint3d(reader),
            Location = ReadPackedPoint3d(reader),
            Direction = ReadPackedPoint3d(reader),
            RotationRadians = reader.ReadPackedDouble(),
            Width = reader.ReadPackedDouble(),
            Height = reader.ReadPackedDouble(),
            LineSpacingFactor = reader.ReadPackedDouble(),
            LineSpacingStyle = (int)reader.ReadPackedShort(),
            Color = ReadCmc(reader, strings, year),
            Alignment = (int)reader.ReadPackedShort(),
            FlowDirection = (int)reader.ReadPackedShort(),
            BackgroundColor = ReadCmc(reader, strings, year),
            BackgroundScale = reader.ReadPackedDouble(),
            BackgroundTransparency = reader.ReadPackedInt(),
            HasBackgroundFill = reader.ReadBit(),
            HasBackgroundMask = reader.ReadBit(),
            ColumnType = (int)reader.ReadPackedShort(),
            IsHeightAutomatic = reader.ReadBit(),
            ColumnWidth = reader.ReadPackedDouble(),
            ColumnGutter = reader.ReadPackedDouble(),
            IsColumnFlowReversed = reader.ReadBit(),
            ColumnSizes = ReadDoubles(reader, ReadCount(
                reader, "MULTILEADER column", 2, MaxPolylineVertices, strings.BodyEndBit)),
            HasWordBreak = reader.ReadBit(),
        };
        _ = reader.ReadBit(); // unknown
        return text;
    }

    private static DwgMultiLeaderBlock ReadMultiLeaderBlock(BitReaderMsb reader, RecordStringStream strings, int year) => new()
    {
        Normal = ReadPackedPoint3d(reader),
        Location = ReadPackedPoint3d(reader),
        Scale = ReadPackedPoint3d(reader),
        RotationRadians = reader.ReadPackedDouble(),
        Color = ReadCmc(reader, strings, year),
        Transform = ReadDoubles(reader, 16),
    };

    private static DwgMultiLeaderArrowhead[] ReadArrowheads(BitReaderMsb reader, int bodyEndBit)
    {
        var arrowheads = new DwgMultiLeaderArrowhead[ReadCount(
            reader, "MULTILEADER arrowhead", 1, MaxPolylineVertices, bodyEndBit)];
        for (int i = 0; i < arrowheads.Length; i++)
        {
            arrowheads[i] = new DwgMultiLeaderArrowhead { IsDefault = reader.ReadBit() };
        }

        return arrowheads;
    }

    private static DwgMultiLeaderBlockLabel[] ReadBlockLabels(BitReaderMsb reader, RecordStringStream strings, int year)
    {
        var labels = new DwgMultiLeaderBlockLabel[ReadCount(
            reader, "MULTILEADER block label", MinBlockLabelBits, MaxPolylineVertices, strings.BodyEndBit)];
        for (int i = 0; i < labels.Length; i++)
        {
            labels[i] = new DwgMultiLeaderBlockLabel
            {
                Text = strings.Read(reader, "MULTILEADER.blockLabel", year),
                Index = (int)reader.ReadPackedShort(),
                Width = reader.ReadPackedDouble(),
            };
        }

        return labels;
    }

    private static DwgMultiLeaderBreak[] ReadBreaks(BitReaderMsb reader, string what, int bodyEndBit)
    {
        var breaks = new DwgMultiLeaderBreak[ReadCount(reader, what, MinBreakBits, MaxPolylineVertices, bodyEndBit)];
        for (int i = 0; i < breaks.Length; i++)
        {
            breaks[i] = new(ReadPackedPoint3d(reader), ReadPackedPoint3d(reader));
        }

        return breaks;
    }

    private static DwgPoint3D[] ReadPoints(BitReaderMsb reader, string what, int bodyEndBit)
    {
        var points = new DwgPoint3D[ReadCount(reader, what, MinPointBits, MaxPolylineVertices, bodyEndBit)];
        for (int i = 0; i < points.Length; i++)
        {
            points[i] = ReadPackedPoint3d(reader);
        }

        return points;
    }

    private static double[] ReadDoubles(BitReaderMsb reader, int count)
    {
        var values = new double[count];
        for (int i = 0; i < count; i++)
        {
            values[i] = reader.ReadPackedDouble();
        }

        return values;
    }

    private static void EnsureBodyEnd(BitReaderMsb reader, int bodyEndBit, string what)
    {
        int distance = bodyEndBit - reader.PositionBit;
        if (distance != 0)
        {
            throw new DwgException(
                $"{what} data ends {Math.Abs(distance)} bits {(distance > 0 ? "before" : "after")} the end of the record body.");
        }
    }

    /// <summary>Reads the references of a MULTILEADER, which follow the order of their fields in the body.</summary>
    private static void ReadMultiLeaderHandles(
        HandleStreamReader handles, DwgMultiLeaderData leader, int year, Action<string>? report)
    {
        var target = LeaderTargets(handles, report);
        if (year >= 2010)
        {
            foreach (var line in leader.Roots.SelectMany(root => root.Lines))
            {
                line.LinetypeHandle = target(HandleReferenceKind.HardPointer);
                line.ArrowheadHandle = target(HandleReferenceKind.HardPointer);
            }
        }

        if (leader.Text is { } text)
        {
            text.StyleHandle = target(HandleReferenceKind.HardPointer);
        }
        else if (leader.Block is { } block)
        {
            block.BlockHandle = target(HandleReferenceKind.SoftPointer);
        }

        leader.StyleHandle = target(HandleReferenceKind.HardPointer);
        leader.LinetypeHandle = target(HandleReferenceKind.HardPointer);
        leader.ArrowheadHandle = target(HandleReferenceKind.HardPointer);
        leader.TextStyleHandle = target(HandleReferenceKind.HardPointer);
        leader.BlockHandle = target(HandleReferenceKind.HardPointer);
        foreach (var arrowhead in leader.Arrowheads ?? [])
        {
            arrowhead.ArrowheadHandle = target(HandleReferenceKind.HardPointer);
        }

        foreach (var label in leader.BlockLabels)
        {
            label.AttributeDefinitionHandle = target(HandleReferenceKind.SoftPointer);
        }
    }
}
