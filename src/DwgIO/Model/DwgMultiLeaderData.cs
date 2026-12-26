namespace DwgIO.Model;

/// <summary>
/// Decoded leaders, content and style values of a <c>MULTILEADER</c> entity. Points and vectors are in drawing
/// coordinates (WCS), lengths in drawing units.
/// </summary>
/// <remarks>
/// The record stores some values twice: in the annotation context, which describes the leader as drawn, and in the
/// entity itself. The names of the first ones start with <c>Context</c>. <see cref="OverrideFlags"/> tells which
/// values of the entity override the style in <see cref="StyleHandle"/>. The values of that style are not decoded.
/// </remarks>
public sealed class DwgMultiLeaderData
{
    /// <summary>Leader groups, normally one per side of the content that has leaders.</summary>
    public IReadOnlyList<DwgMultiLeaderRoot> Roots { get; init; } = [];

    /// <summary>Overall scale in the annotation context (DXF context group 40).</summary>
    public double ContextScale { get; init; }

    /// <summary>Base point of the content.</summary>
    public DwgPoint3D ContentBasePoint { get; init; }

    /// <summary>Text height in the annotation context.</summary>
    public double TextHeight { get; init; }

    /// <summary>Arrowhead size in the annotation context.</summary>
    public double ContextArrowheadSize { get; init; }

    /// <summary>Gap between the landing and the content.</summary>
    public double LandingGap { get; init; }

    /// <summary>Attachment code of a leader on the left side, in the annotation context.</summary>
    public int ContextLeftAttachment { get; init; }

    /// <summary>Attachment code of a leader on the right side, in the annotation context.</summary>
    public int ContextRightAttachment { get; init; }

    /// <summary>Text alignment in the annotation context: 0 left, 1 center, 2 right.</summary>
    public int ContextTextAlignment { get; init; }

    /// <summary>How leaders attach to a block, in the annotation context: 0 at its extents, 1 at its insertion point.</summary>
    public int ContextBlockConnectionType { get; init; }

    /// <summary>Text content, or null when the content is a block or missing.</summary>
    public DwgMultiLeaderText? Text { get; init; }

    /// <summary>Block content, or null when the content is text or missing.</summary>
    public DwgMultiLeaderBlock? Block { get; init; }

    /// <summary>Base point of the annotation context.</summary>
    public DwgPoint3D BasePoint { get; init; }

    /// <summary>Horizontal direction of the content plane.</summary>
    public DwgPoint3D BaseDirection { get; init; }

    /// <summary>Vertical direction of the content plane.</summary>
    public DwgPoint3D BaseVertical { get; init; }

    /// <summary>Whether the normal of the content plane is reversed.</summary>
    public bool IsNormalReversed { get; init; }

    /// <summary>Attachment code of a leader at the top, in the annotation context. Null before R2010.</summary>
    public int? ContextTopAttachment { get; init; }

    /// <summary>Attachment code of a leader at the bottom, in the annotation context. Null before R2010.</summary>
    public int? ContextBottomAttachment { get; init; }

    /// <summary>Handle of the <c>MLEADERSTYLE</c> object.</summary>
    public ulong? StyleHandle { get; internal set; }

    /// <summary>Bits that tell which values of the entity override its style (DXF group 90).</summary>
    public uint OverrideFlags { get; init; }

    /// <summary>Leader type: 0 invisible, 1 straight segments, 2 spline.</summary>
    public int LeaderType { get; init; }

    /// <summary>Colour of the leader lines.</summary>
    public DwgStoredColor LineColor { get; init; } = new(0, 0, 0);

    /// <summary>Handle of the linetype of the leader lines.</summary>
    public ulong? LinetypeHandle { get; internal set; }

    /// <summary>Stored lineweight in hundredths of a millimetre; -1 is BYLAYER, -2 BYBLOCK and -3 the default.</summary>
    public int LineWeight { get; init; }

    /// <summary>Whether a landing is drawn.</summary>
    public bool HasLanding { get; init; }

    /// <summary>Whether a dogleg is drawn.</summary>
    public bool HasDogleg { get; init; }

    /// <summary>Landing distance.</summary>
    public double LandingDistance { get; init; }

    /// <summary>Handle of the arrowhead block, or null for the default arrowhead.</summary>
    public ulong? ArrowheadHandle { get; internal set; }

    /// <summary>Arrowhead size.</summary>
    public double ArrowheadSize { get; init; }

    /// <summary>
    /// Content type: 0 none, 1 block, 2 text, 3 tolerance. <see cref="Text"/> and <see cref="Block"/> tell which
    /// content is stored.
    /// </summary>
    public int ContentType { get; init; }

    /// <summary>Handle of the text style.</summary>
    public ulong? TextStyleHandle { get; internal set; }

    /// <summary>Attachment code of a leader on the left side.</summary>
    public int LeftAttachment { get; init; }

    /// <summary>Attachment code of a leader on the right side.</summary>
    public int RightAttachment { get; init; }

    /// <summary>
    /// Text angle type: 0 along the last leader segment, 1 horizontal, 2 along the last segment but kept readable.
    /// </summary>
    public int TextAngleType { get; init; }

    /// <summary>Text alignment type (DXF group 175).</summary>
    public int TextAlignmentType { get; init; }

    /// <summary>Text colour.</summary>
    public DwgStoredColor TextColor { get; init; } = new(0, 0, 0);

    /// <summary>Whether a frame is drawn around the text.</summary>
    public bool HasTextFrame { get; init; }

    /// <summary>Handle of the content block record.</summary>
    public ulong? BlockHandle { get; internal set; }

    /// <summary>Colour of the content block.</summary>
    public DwgStoredColor BlockColor { get; init; } = new(0, 0, 0);

    /// <summary>Scale factors of the content block.</summary>
    public DwgPoint3D BlockScale { get; init; }

    /// <summary>Rotation of the content block in radians.</summary>
    public double BlockRotationRadians { get; init; }

    /// <summary>How leaders attach to the content block: 0 at its extents, 1 at its insertion point.</summary>
    public int BlockConnectionType { get; init; }

    /// <summary>Whether the entity is annotative.</summary>
    public bool IsAnnotative { get; init; }

    /// <summary>Arrowhead list of releases before R2010; null from R2010 on.</summary>
    public IReadOnlyList<DwgMultiLeaderArrowhead>? Arrowheads { get; init; }

    /// <summary>Attribute values of the content block.</summary>
    public IReadOnlyList<DwgMultiLeaderBlockLabel> BlockLabels { get; init; } = [];

    /// <summary>Whether the text direction is negative.</summary>
    public bool IsTextDirectionNegative { get; init; }

    /// <summary>Text alignment for in-place editing (DXF group 178); its codes are not documented.</summary>
    public int TextEditorAlignment { get; init; }

    /// <summary>Text attachment point: 1 left, 2 center, 3 right.</summary>
    public int TextAttachmentPoint { get; init; }

    /// <summary>Scale factor of the entity (DXF group 45).</summary>
    public double Scale { get; init; }

    /// <summary>
    /// Whether leaders attach left and right (0) or at the top and bottom (1) of the content. Null before R2010.
    /// </summary>
    public int? AttachmentDirection { get; init; }

    /// <summary>Attachment code of a leader at the top. Null before R2010.</summary>
    public int? TopAttachment { get; init; }

    /// <summary>Attachment code of a leader at the bottom. Null before R2010.</summary>
    public int? BottomAttachment { get; init; }

    /// <summary>Whether leaders are extended to the text. Null before R2013.</summary>
    public bool? IsExtendedToText { get; init; }
}

/// <summary>The leader lines of a <c>MULTILEADER</c> that share one connection point.</summary>
public sealed class DwgMultiLeaderRoot
{
    /// <summary>Whether the stored content is marked valid.</summary>
    public bool IsContentValid { get; init; }

    /// <summary>Point where the lines meet the landing.</summary>
    public DwgPoint3D ConnectionPoint { get; init; }

    /// <summary>Direction of the landing.</summary>
    public DwgPoint3D Direction { get; init; }

    /// <summary>Gaps in the landing.</summary>
    public IReadOnlyList<DwgMultiLeaderBreak> Breaks { get; init; } = [];

    /// <summary>Stored index of the root.</summary>
    public int LeaderIndex { get; init; }

    /// <summary>Length of the landing.</summary>
    public double LandingDistance { get; init; }

    /// <summary>
    /// Whether the root attaches at the side (0) or at the top or bottom (1) of the content. Null before R2010.
    /// </summary>
    public int? AttachmentDirection { get; init; }

    /// <summary>Leader lines of the root.</summary>
    public IReadOnlyList<DwgMultiLeaderLine> Lines { get; init; } = [];
}

/// <summary>
/// One leader line of a <see cref="DwgMultiLeaderRoot"/>. The values from <see cref="LeaderType"/> on are null before
/// R2010; <see cref="OverrideFlags"/> tells which of them override the values of the entity.
/// </summary>
public sealed class DwgMultiLeaderLine
{
    /// <summary>Stored points, starting at the arrowhead. The connection point of the root is not repeated.</summary>
    public IReadOnlyList<DwgPoint3D> Points { get; init; } = [];

    /// <summary>Gaps in the line, grouped by segment.</summary>
    public IReadOnlyList<DwgMultiLeaderSegmentBreaks> Breaks { get; init; } = [];

    /// <summary>Stored index of the line.</summary>
    public int LineIndex { get; init; }

    /// <summary>Leader type: 0 invisible, 1 straight segments, 2 spline.</summary>
    public int? LeaderType { get; init; }

    /// <summary>Line colour.</summary>
    public DwgStoredColor? Color { get; init; }

    /// <summary>Handle of the linetype.</summary>
    public ulong? LinetypeHandle { get; internal set; }

    /// <summary>Stored lineweight in hundredths of a millimetre; -1 is BYLAYER, -2 BYBLOCK and -3 the default.</summary>
    public int? LineWeight { get; init; }

    /// <summary>Arrowhead size.</summary>
    public double? ArrowheadSize { get; init; }

    /// <summary>Handle of the arrowhead block.</summary>
    public ulong? ArrowheadHandle { get; internal set; }

    /// <summary>
    /// Values that this line overrides: 1 leader type, 2 colour, 4 linetype, 8 lineweight, 16 arrowhead size, 32 arrowhead.
    /// </summary>
    public uint? OverrideFlags { get; init; }
}

/// <summary>A gap in a leader line or landing.</summary>
/// <param name="Start">Start of the gap.</param>
/// <param name="End">End of the gap.</param>
public readonly record struct DwgMultiLeaderBreak(DwgPoint3D Start, DwgPoint3D End);

/// <summary>The gaps in one segment of a leader line.</summary>
/// <param name="SegmentIndex">Stored index of the segment.</param>
/// <param name="Breaks">Gaps in stored order.</param>
public sealed record DwgMultiLeaderSegmentBreaks(int SegmentIndex, IReadOnlyList<DwgMultiLeaderBreak> Breaks);

/// <summary>Text content of a <c>MULTILEADER</c>.</summary>
public sealed class DwgMultiLeaderText
{
    /// <summary>Stored text with MTEXT formatting; <see cref="DwgEntity.PlainText"/> has it without.</summary>
    public string Label { get; init; } = string.Empty;

    /// <summary>Normal of the text plane.</summary>
    public DwgPoint3D Normal { get; init; }

    /// <summary>Handle of the text style.</summary>
    public ulong? StyleHandle { get; internal set; }

    /// <summary>Text position.</summary>
    public DwgPoint3D Location { get; init; }

    /// <summary>Direction of the text baseline.</summary>
    public DwgPoint3D Direction { get; init; }

    /// <summary>Text rotation in radians.</summary>
    public double RotationRadians { get; init; }

    /// <summary>Width of the text boundary.</summary>
    public double Width { get; init; }

    /// <summary>Height of the text boundary.</summary>
    public double Height { get; init; }

    /// <summary>Multiplier of the default line spacing.</summary>
    public double LineSpacingFactor { get; init; }

    /// <summary>Line spacing mode: 1 at least, 2 exact.</summary>
    public int LineSpacingStyle { get; init; }

    /// <summary>Text colour.</summary>
    public DwgStoredColor Color { get; init; } = new(0, 0, 0);

    /// <summary>Alignment: 1 left, 2 center, 3 right.</summary>
    public int Alignment { get; init; }

    /// <summary>Flow direction: 1 horizontal, 3 vertical, 5 by style.</summary>
    public int FlowDirection { get; init; }

    /// <summary>Background fill colour.</summary>
    public DwgStoredColor BackgroundColor { get; init; } = new(0, 0, 0);

    /// <summary>Size of the background relative to the text.</summary>
    public double BackgroundScale { get; init; }

    /// <summary>Stored background transparency.</summary>
    public uint BackgroundTransparency { get; init; }

    /// <summary>Whether the background is filled.</summary>
    public bool HasBackgroundFill { get; init; }

    /// <summary>Whether the background mask is on.</summary>
    public bool HasBackgroundMask { get; init; }

    /// <summary>Stored column type; its codes are not documented for this entity.</summary>
    public int ColumnType { get; init; }

    /// <summary>Whether the text height is automatic.</summary>
    public bool IsHeightAutomatic { get; init; }

    /// <summary>Column width.</summary>
    public double ColumnWidth { get; init; }

    /// <summary>Space between columns.</summary>
    public double ColumnGutter { get; init; }

    /// <summary>Whether columns flow in reverse.</summary>
    public bool IsColumnFlowReversed { get; init; }

    /// <summary>Stored column sizes.</summary>
    public IReadOnlyList<double> ColumnSizes { get; init; } = [];

    /// <summary>Whether words are wrapped.</summary>
    public bool HasWordBreak { get; init; }
}

/// <summary>Block content of a <c>MULTILEADER</c>.</summary>
public sealed class DwgMultiLeaderBlock
{
    /// <summary>Handle of the block record in <see cref="DwgDocument.Blocks"/>.</summary>
    public ulong? BlockHandle { get; internal set; }

    /// <summary>Normal of the block plane.</summary>
    public DwgPoint3D Normal { get; init; }

    /// <summary>Block position.</summary>
    public DwgPoint3D Location { get; init; }

    /// <summary>Scale factors.</summary>
    public DwgPoint3D Scale { get; init; }

    /// <summary>Rotation in radians.</summary>
    public double RotationRadians { get; init; }

    /// <summary>Block colour.</summary>
    public DwgStoredColor Color { get; init; } = new(0, 0, 0);

    /// <summary>The 16 values of the block transformation matrix, in stored order.</summary>
    public IReadOnlyList<double> Transform { get; init; } = [];
}

/// <summary>An entry of the arrowhead list that releases before R2010 store.</summary>
public sealed class DwgMultiLeaderArrowhead
{
    /// <summary>Whether this is the default arrowhead.</summary>
    public bool IsDefault { get; init; }

    /// <summary>Handle of the arrowhead block.</summary>
    public ulong? ArrowheadHandle { get; internal set; }
}

/// <summary>The value of one attribute of the content block.</summary>
public sealed class DwgMultiLeaderBlockLabel
{
    /// <summary>Handle of the <c>ATTDEF</c> in the content block.</summary>
    public ulong? AttributeDefinitionHandle { get; internal set; }

    /// <summary>Label text.</summary>
    public string Text { get; init; } = string.Empty;

    /// <summary>Position of the label in the list shown to the user.</summary>
    public int Index { get; init; }

    /// <summary>Text width.</summary>
    public double Width { get; init; }
}
