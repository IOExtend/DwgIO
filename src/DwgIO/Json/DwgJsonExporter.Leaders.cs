using System.Text.Json;
using DwgIO.Model;

namespace DwgIO.Json;

public static partial class DwgJsonExporter
{
    private static void WriteLeader(Utf8JsonWriter writer, DwgEntity entity, DwgJsonExportOptions options)
    {
        if (entity.Leader is not { } leader)
        {
            return;
        }

        int nonFinite = 0;
        writer.WriteStartObject("leader");
        writer.WriteNumber("annotationType", leader.AnnotationType);
        writer.WriteNumber("pathType", leader.PathType);
        nonFinite += WritePointArrays(writer, "points", leader.Points);
        nonFinite += WriteOptionalPoint(writer, "origin", leader.Origin);
        nonFinite += WriteOptionalPoint(writer, "extrusion", leader.Extrusion);
        nonFinite += WriteOptionalPoint(writer, "xDirection", leader.XDirection);
        nonFinite += WriteOptionalPoint(writer, "blockOffset", leader.BlockOffset);
        nonFinite += WriteOptionalPoint(writer, "annotationOffset", leader.AnnotationOffset);
        nonFinite += WriteOptionalNumber(writer, "textBoxHeight", leader.TextBoxHeight);
        nonFinite += WriteOptionalNumber(writer, "textBoxWidth", leader.TextBoxWidth);
        WriteOptionalBoolean(writer, "isHookLineOnXDirection", leader.IsHookLineOnXDirection);
        WriteOptionalBoolean(writer, "hasArrowhead", leader.HasArrowhead);
        WriteHandle(writer, "annotationHandle", leader.AnnotationHandle);
        WriteHandle(writer, "styleHandle", leader.StyleHandle);
        writer.WriteEndObject();
        ReportNonFiniteValues(options, entity, "leader", nonFinite);
    }

    private static void WriteMultiLeader(Utf8JsonWriter writer, DwgEntity entity, DwgJsonExportOptions options)
    {
        if (entity.MultiLeader is not { } leader)
        {
            return;
        }

        int nonFinite = 0;
        writer.WriteStartObject("multiLeader");
        writer.WriteStartArray("roots");
        foreach (var root in leader.Roots)
        {
            nonFinite += WriteLeaderRoot(writer, root);
        }

        writer.WriteEndArray();
        nonFinite += WriteNumberOrNull(writer, "contextScale", leader.ContextScale);
        nonFinite += WritePointArray(writer, "contentBasePoint", leader.ContentBasePoint);
        nonFinite += WriteNumberOrNull(writer, "textHeight", leader.TextHeight);
        nonFinite += WriteNumberOrNull(writer, "contextArrowheadSize", leader.ContextArrowheadSize);
        nonFinite += WriteNumberOrNull(writer, "landingGap", leader.LandingGap);
        writer.WriteNumber("contextLeftAttachment", leader.ContextLeftAttachment);
        writer.WriteNumber("contextRightAttachment", leader.ContextRightAttachment);
        writer.WriteNumber("contextTextAlignment", leader.ContextTextAlignment);
        writer.WriteNumber("contextBlockConnectionType", leader.ContextBlockConnectionType);
        if (leader.Text is { } text)
        {
            nonFinite += WriteMultiLeaderText(writer, text);
        }

        if (leader.Block is { } block)
        {
            nonFinite += WriteMultiLeaderBlock(writer, block);
        }

        nonFinite += WritePointArray(writer, "basePoint", leader.BasePoint);
        nonFinite += WritePointArray(writer, "baseDirection", leader.BaseDirection);
        nonFinite += WritePointArray(writer, "baseVertical", leader.BaseVertical);
        writer.WriteBoolean("isNormalReversed", leader.IsNormalReversed);
        WriteOptionalInteger(writer, "contextTopAttachment", leader.ContextTopAttachment);
        WriteOptionalInteger(writer, "contextBottomAttachment", leader.ContextBottomAttachment);

        WriteHandle(writer, "styleHandle", leader.StyleHandle);
        writer.WriteNumber("overrideFlags", leader.OverrideFlags);
        writer.WriteNumber("leaderType", leader.LeaderType);
        WriteStoredColor(writer, "lineColor", leader.LineColor);
        WriteHandle(writer, "linetypeHandle", leader.LinetypeHandle);
        writer.WriteNumber("lineWeight", leader.LineWeight);
        writer.WriteBoolean("hasLanding", leader.HasLanding);
        writer.WriteBoolean("hasDogleg", leader.HasDogleg);
        nonFinite += WriteNumberOrNull(writer, "landingDistance", leader.LandingDistance);
        WriteHandle(writer, "arrowheadHandle", leader.ArrowheadHandle);
        nonFinite += WriteNumberOrNull(writer, "arrowheadSize", leader.ArrowheadSize);
        writer.WriteNumber("contentType", leader.ContentType);
        WriteHandle(writer, "textStyleHandle", leader.TextStyleHandle);
        writer.WriteNumber("leftAttachment", leader.LeftAttachment);
        writer.WriteNumber("rightAttachment", leader.RightAttachment);
        writer.WriteNumber("textAngleType", leader.TextAngleType);
        writer.WriteNumber("textAlignmentType", leader.TextAlignmentType);
        WriteStoredColor(writer, "textColor", leader.TextColor);
        writer.WriteBoolean("hasTextFrame", leader.HasTextFrame);
        WriteHandle(writer, "blockHandle", leader.BlockHandle);
        WriteStoredColor(writer, "blockColor", leader.BlockColor);
        nonFinite += WritePointArray(writer, "blockScale", leader.BlockScale);
        nonFinite += WriteNumberOrNull(writer, "blockRotationRadians", leader.BlockRotationRadians);
        writer.WriteNumber("blockConnectionType", leader.BlockConnectionType);
        writer.WriteBoolean("isAnnotative", leader.IsAnnotative);
        if (leader.Arrowheads is { } arrowheads)
        {
            writer.WriteStartArray("arrowheads");
            foreach (var arrowhead in arrowheads)
            {
                writer.WriteStartObject();
                writer.WriteBoolean("isDefault", arrowhead.IsDefault);
                WriteHandle(writer, "arrowheadHandle", arrowhead.ArrowheadHandle);
                writer.WriteEndObject();
                FlushWhenReady(writer);
            }

            writer.WriteEndArray();
        }

        writer.WriteStartArray("blockLabels");
        foreach (var label in leader.BlockLabels)
        {
            writer.WriteStartObject();
            WriteHandle(writer, "attributeDefinitionHandle", label.AttributeDefinitionHandle);
            writer.WriteString("text", label.Text);
            writer.WriteNumber("index", label.Index);
            nonFinite += WriteNumberOrNull(writer, "width", label.Width);
            writer.WriteEndObject();
            FlushWhenReady(writer);
        }

        writer.WriteEndArray();
        writer.WriteBoolean("isTextDirectionNegative", leader.IsTextDirectionNegative);
        writer.WriteNumber("textEditorAlignment", leader.TextEditorAlignment);
        writer.WriteNumber("textAttachmentPoint", leader.TextAttachmentPoint);
        nonFinite += WriteNumberOrNull(writer, "scale", leader.Scale);
        WriteOptionalInteger(writer, "attachmentDirection", leader.AttachmentDirection);
        WriteOptionalInteger(writer, "topAttachment", leader.TopAttachment);
        WriteOptionalInteger(writer, "bottomAttachment", leader.BottomAttachment);
        WriteOptionalBoolean(writer, "isExtendedToText", leader.IsExtendedToText);
        writer.WriteEndObject();
        ReportNonFiniteValues(options, entity, "multiLeader", nonFinite);
    }

    private static int WriteLeaderRoot(Utf8JsonWriter writer, DwgMultiLeaderRoot root)
    {
        int nonFinite = 0;
        writer.WriteStartObject();
        writer.WriteBoolean("isContentValid", root.IsContentValid);
        nonFinite += WritePointArray(writer, "connectionPoint", root.ConnectionPoint);
        nonFinite += WritePointArray(writer, "direction", root.Direction);
        nonFinite += WriteBreaks(writer, root.Breaks);
        writer.WriteNumber("leaderIndex", root.LeaderIndex);
        nonFinite += WriteNumberOrNull(writer, "landingDistance", root.LandingDistance);
        WriteOptionalInteger(writer, "attachmentDirection", root.AttachmentDirection);
        writer.WriteStartArray("lines");
        foreach (var line in root.Lines)
        {
            writer.WriteStartObject();
            nonFinite += WritePointArrays(writer, "points", line.Points);
            writer.WriteStartArray("breaks");
            foreach (var segment in line.Breaks)
            {
                writer.WriteStartObject();
                writer.WriteNumber("segmentIndex", segment.SegmentIndex);
                nonFinite += WriteBreaks(writer, segment.Breaks);
                writer.WriteEndObject();
                FlushWhenReady(writer);
            }

            writer.WriteEndArray();
            writer.WriteNumber("lineIndex", line.LineIndex);
            WriteOptionalInteger(writer, "leaderType", line.LeaderType);
            WriteStoredColor(writer, "color", line.Color);
            WriteHandle(writer, "linetypeHandle", line.LinetypeHandle);
            WriteOptionalInteger(writer, "lineWeight", line.LineWeight);
            nonFinite += WriteOptionalNumber(writer, "arrowheadSize", line.ArrowheadSize);
            WriteHandle(writer, "arrowheadHandle", line.ArrowheadHandle);
            WriteOptionalInteger(writer, "overrideFlags", line.OverrideFlags);
            writer.WriteEndObject();
            FlushWhenReady(writer);
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
        FlushWhenReady(writer);
        return nonFinite;
    }

    private static int WriteBreaks(Utf8JsonWriter writer, IReadOnlyList<DwgMultiLeaderBreak> breaks)
    {
        int nonFinite = 0;
        writer.WriteStartArray("breaks");
        foreach (var gap in breaks)
        {
            writer.WriteStartObject();
            nonFinite += WritePointArray(writer, "start", gap.Start);
            nonFinite += WritePointArray(writer, "end", gap.End);
            writer.WriteEndObject();
            FlushWhenReady(writer);
        }

        writer.WriteEndArray();
        return nonFinite;
    }

    private static int WriteMultiLeaderText(Utf8JsonWriter writer, DwgMultiLeaderText text)
    {
        int nonFinite = 0;
        writer.WriteStartObject("text");
        writer.WriteString("label", text.Label);
        nonFinite += WritePointArray(writer, "normal", text.Normal);
        WriteHandle(writer, "styleHandle", text.StyleHandle);
        nonFinite += WritePointArray(writer, "location", text.Location);
        nonFinite += WritePointArray(writer, "direction", text.Direction);
        nonFinite += WriteNumberOrNull(writer, "rotationRadians", text.RotationRadians);
        nonFinite += WriteNumberOrNull(writer, "width", text.Width);
        nonFinite += WriteNumberOrNull(writer, "height", text.Height);
        nonFinite += WriteNumberOrNull(writer, "lineSpacingFactor", text.LineSpacingFactor);
        writer.WriteNumber("lineSpacingStyle", text.LineSpacingStyle);
        WriteStoredColor(writer, "color", text.Color);
        writer.WriteNumber("alignment", text.Alignment);
        writer.WriteNumber("flowDirection", text.FlowDirection);
        WriteStoredColor(writer, "backgroundColor", text.BackgroundColor);
        nonFinite += WriteNumberOrNull(writer, "backgroundScale", text.BackgroundScale);
        writer.WriteNumber("backgroundTransparency", text.BackgroundTransparency);
        writer.WriteBoolean("hasBackgroundFill", text.HasBackgroundFill);
        writer.WriteBoolean("hasBackgroundMask", text.HasBackgroundMask);
        writer.WriteNumber("columnType", text.ColumnType);
        writer.WriteBoolean("isHeightAutomatic", text.IsHeightAutomatic);
        nonFinite += WriteNumberOrNull(writer, "columnWidth", text.ColumnWidth);
        nonFinite += WriteNumberOrNull(writer, "columnGutter", text.ColumnGutter);
        writer.WriteBoolean("isColumnFlowReversed", text.IsColumnFlowReversed);
        nonFinite += WriteNumberArray(writer, "columnSizes", text.ColumnSizes);
        writer.WriteBoolean("hasWordBreak", text.HasWordBreak);
        writer.WriteEndObject();
        return nonFinite;
    }

    private static int WriteMultiLeaderBlock(Utf8JsonWriter writer, DwgMultiLeaderBlock block)
    {
        int nonFinite = 0;
        writer.WriteStartObject("block");
        WriteHandle(writer, "blockHandle", block.BlockHandle);
        nonFinite += WritePointArray(writer, "normal", block.Normal);
        nonFinite += WritePointArray(writer, "location", block.Location);
        nonFinite += WritePointArray(writer, "scale", block.Scale);
        nonFinite += WriteNumberOrNull(writer, "rotationRadians", block.RotationRadians);
        WriteStoredColor(writer, "color", block.Color);
        nonFinite += WriteNumberArray(writer, "transform", block.Transform);
        writer.WriteEndObject();
        return nonFinite;
    }

    private static void WriteStoredColor(Utf8JsonWriter writer, string propertyName, DwgStoredColor? color)
    {
        if (color is null)
        {
            return;
        }

        writer.WriteStartObject(propertyName);
        writer.WriteNumber("colorIndex", color.ColorIndex);
        writer.WriteNumber("packedColor", color.PackedColor);
        writer.WriteNumber("rgb", color.Rgb);
        writer.WriteNumber("colorByte", color.ColorByte);
        writer.WriteEndObject();
    }

    private static int WriteOptionalPoint(Utf8JsonWriter writer, string propertyName, DwgPoint3D? point) =>
        point is { } value ? WritePointArray(writer, propertyName, value) : 0;

    private static int WriteOptionalNumber(Utf8JsonWriter writer, string propertyName, double? value) =>
        value is { } number ? WriteNumberOrNull(writer, propertyName, number) : 0;

    private static void WriteOptionalInteger(Utf8JsonWriter writer, string propertyName, long? value)
    {
        if (value is { } number)
        {
            writer.WriteNumber(propertyName, number);
        }
    }

    private static void WriteOptionalBoolean(Utf8JsonWriter writer, string propertyName, bool? value)
    {
        if (value is { } flag)
        {
            writer.WriteBoolean(propertyName, flag);
        }
    }
}
